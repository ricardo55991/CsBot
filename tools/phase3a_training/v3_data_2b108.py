"""
MARCO 2B.10.8 - Acesso aos dados do dataset V3 (cache de frames + labels por head).

Fornece:
  - janelas de 32 frames extraidas por slicing do memmap (sem duplicar janelas)
  - mascara de candidatos por amostra: RuntimeCandidateMask AND team_side AND contextual
  - joint decoder setor-spot
  - iterador de lotes deterministico por seed/epoca

Nada aqui escreve arquivos do dataset.
"""

from __future__ import annotations

from pathlib import Path
from typing import Any, Dict, Iterator, List, Optional, Sequence, Tuple

import numpy as np

import v3_common_2b108 as C

SEQ = C.SEQ_LEN
NSPOT = C.NUM_SPOTS


def load_cache_index() -> Dict[str, Any]:
    return C.json_load(C.CACHE_DIR / "index.json")


class SplitData:
    """Labels + metadados de janela de um split, com acesso ao memmap de frames."""

    def __init__(self, split: str, cache_index: Optional[Dict[str, Any]] = None):
        self.split = split
        self.index = cache_index or load_cache_index()
        lp = C.RUN_DIR / "labels" / f"labels_{split}.npz"
        if not lp.exists():
            raise SystemExit(f"ABORT: labels ausentes para {split}: {C.rel(lp)} (rode --stage head_accounting)")
        with np.load(lp, allow_pickle=False) as z:
            L = {k: z[k] for k in z.files}
        self.L = L
        self.n = int(L["state"].shape[0])

        demo_ids = list(self.index["demos"].keys())
        self.demo_ids = demo_ids
        offsets = np.array([self.index["demos"][d]["offset"] for d in demo_ids], dtype=np.int64)
        nframes = np.array([self.index["demos"][d]["n_frames"] for d in demo_ids], dtype=np.int64)
        code = L["demo_code"].astype(np.int64)
        self.offsets = offsets[code]
        self.nframes = nframes[code]

        self.slot = L["slot"].astype(np.int64)
        self.label_frame = L["label_frame"].astype(np.int64)
        self.round_start_column = L["round_start_frame"].astype(np.int64)

        # Fronteira de round CANONICA: detectada por reset de round_time_norm no NPZ
        # (canonical_temporal_dataloader.NPZCacheManager), nao a coluna do dataset.
        bounds_by_code = [
            np.asarray(self.index["demos"][d]["round_bounds"], dtype=np.int64) for d in demo_ids
        ]
        det = np.zeros(self.n, dtype=np.int64)
        for code_val in np.unique(code):
            m = code == code_val
            rb = bounds_by_code[int(code_val)]
            r = np.searchsorted(rb, self.label_frame[m], side="right") - 1
            r = np.clip(r, 0, len(rb) - 2)
            det[m] = rb[r]
        self.round_start = det
        self.round_start_divergence = int((det != self.round_start_column).sum())

        # slots dos 4 aliados reais, por linha
        ts = np.zeros((self.n, 4), dtype=np.int64)
        for i in range(self.n):
            s = int(self.slot[i])
            ts[i] = [x for x in range(5) if x != s] if s < 5 else [x for x in range(5, 10) if x != s]
        self.teammate_slots = ts

        self._frames = None

    # ------------------------------------------------------------ frames
    @property
    def frames(self) -> np.ndarray:
        if self._frames is None:
            self._frames = np.load(self.index["frames_file"]["path"], mmap_mode="r")
        return self._frames

    def windows(self, idx: np.ndarray) -> Tuple[np.ndarray, np.ndarray, np.ndarray]:
        """Retorna history [B,32,18], teammates [B,32,4,18], temporal_mask [B,32]."""
        off = self.offsets[idx]
        nf = self.nframes[idx]
        lf = self.label_frame[idx]
        rs = self.round_start[idx]
        slot = self.slot[idx]
        tslots = self.teammate_slots[idx]

        rel = lf[:, None] - (SEQ - 1) + np.arange(SEQ, dtype=np.int64)[None, :]  # [B,32] relativo ao demo
        valid = rel >= rs[:, None]
        abs_idx = np.clip(off[:, None] + rel, off[:, None], off[:, None] + nf[:, None] - 1)

        fr = self.frames
        hist = np.asarray(fr[abs_idx, slot[:, None], :], dtype=np.float32)
        hist *= valid[:, :, None].astype(np.float32)

        tm = np.asarray(fr[abs_idx[:, :, None], tslots[:, None, :], :], dtype=np.float32)
        tm *= valid[:, :, None, None].astype(np.float32)

        tmask = valid.astype(np.float32)
        return hist, tm, tmask

    # ------------------------------------------------------------ tensores de entrada
    def inputs(self, idx: np.ndarray) -> Dict[str, np.ndarray]:
        import torch

        hist, tm, tmask = self.windows(idx)
        L = self.L
        return {
            "self_history": torch.from_numpy(hist),
            "teammates": torch.from_numpy(tm),
            "temporal_mask": torch.from_numpy(tmask),
            "teammate_mask": torch.from_numpy(np.repeat(tmask[:, :, None], 4, axis=2)),
            "team_idx": torch.from_numpy(L["team"][idx].astype(np.int64)),
            "role_idx": torch.from_numpy(L["role_idx"][idx].astype(np.int64)),
            "stage_idx": torch.from_numpy(L["stage_idx"][idx].astype(np.int64)),
        }

    def targets(self, idx: np.ndarray) -> Dict[str, "object"]:
        import torch

        L = self.L
        return {
            "positioning_state": torch.from_numpy(L["state"][idx].astype(np.int64)),
            "sector_transition_occurs": torch.from_numpy(L["transition_occurs"][idx].astype(np.int64)),
            "next_sector": torch.from_numpy(L["next_sector"][idx].astype(np.int64)),
            "next_sector_loss_mask": torch.from_numpy(L["next_sector_mask"][idx].astype(np.float32)),
            "candidate_spot_idx": torch.from_numpy(L["spot"][idx].astype(np.int64)),
            "spot_loss_mask": torch.from_numpy(L["spot_mask"][idx].astype(np.float32)),
            "transition": torch.from_numpy(L["transition"][idx].astype(np.int64)),
            "exit_trigger": torch.from_numpy(L["exit_trigger"][idx].astype(np.int64)),
        }


# ---------------------------------------------------------------- mascaras efetivas


class CandidateMaskBuilder:
    """RuntimeCandidateMask AND team_side_mask AND contextual_eligibility_mask."""

    def __init__(self, runtime_mask: Sequence[bool], sides: Sequence[str], macros: Sequence[str]):
        self.runtime = np.array(runtime_mask, dtype=bool)
        self.sides = list(sides)
        self.macros = list(macros)
        self.side_ct = np.array([s in ("CT", "ANY") for s in self.sides], dtype=bool)
        self.side_tr = np.array([s in ("TR", "ANY") for s in self.sides], dtype=bool)
        self.structural = np.array([m != "DYNAMIC" for m in self.macros], dtype=bool)

    def build(self, team: np.ndarray) -> np.ndarray:
        """team: [B] int (0=CT, 1=TR, 2=ANY) -> mask [B,53] bool."""
        base = self.runtime & self.structural
        out = np.zeros((team.shape[0], NSPOT), dtype=bool)
        ct = team == 0
        tr = team == 1
        if ct.any():
            out[ct] = base & self.side_ct
        if tr.any():
            out[tr] = base & self.side_tr
        other = ~(ct | tr)
        if other.any():
            out[other] = base
        return out


# ---------------------------------------------------------------- joint decoder


def joint_decode(
    spot_logits: np.ndarray,
    sector_logits: np.ndarray,
    cand_mask: np.ndarray,
    macro_index: np.ndarray,
) -> Dict[str, np.ndarray]:
    """Decodificacao conjunta setor-spot (vetorizada).

    score(s) = log p_spot(s) + log p_sector(macro(s)), restrito a cand_mask.
    O setor emitido e SEMPRE o macro-setor canonico do spot selecionado.
    Amostra sem candidato -> selected_spot = -1 (NEURAL_NO_VALID_CANDIDATE).
    """
    B = spot_logits.shape[0]
    eps = 1e-12

    def _log_softmax(x: np.ndarray) -> np.ndarray:
        m = np.max(x, axis=1, keepdims=True)
        z = x - m
        return z - np.log(np.sum(np.exp(z), axis=1, keepdims=True) + eps)

    logp_spot = _log_softmax(spot_logits.astype(np.float64))
    logp_sec = _log_softmax(sector_logits.astype(np.float64))

    rows = np.arange(B)
    raw_arg = np.argmax(logp_spot, axis=1)
    raw_valid = cand_mask[rows, raw_arg]
    has_cand = cand_mask.any(axis=1)

    sec_of_spot = logp_sec[:, macro_index]  # [B,53]
    score = np.where(cand_mask, logp_spot + sec_of_spot, -np.inf)

    sel = np.argmax(score, axis=1)
    sel = np.where(has_cand, sel, -1)
    decoded_sector = np.where(has_cand, macro_index[np.clip(sel, 0, NSPOT - 1)], -1)

    # ranking bruto: posicao do primeiro spot elegivel pela mascara
    order = np.argsort(-logp_spot, axis=1)
    ranks = np.empty_like(order)
    np.put_along_axis(ranks, order, np.broadcast_to(np.arange(NSPOT), (B, NSPOT)), axis=1)
    first_coherent = np.where(cand_mask, ranks, NSPOT).min(axis=1)

    # sacrificio de probabilidade de spot (argmax bruto -> escolhido)
    p_spot = np.exp(logp_spot)
    p_sec = np.exp(logp_sec)
    sac_spot = np.where(
        has_cand,
        p_spot[rows, raw_arg] - p_spot[rows, np.clip(sel, 0, NSPOT - 1)],
        0.0,
    )

    # sacrificio de probabilidade de setor (argmax do setor -> macro do spot escolhido)
    raw_sector = np.argmax(sector_logits.astype(np.float64), axis=1)
    sec_sel = np.where(has_cand, macro_index[np.clip(sel, 0, NSPOT - 1)], raw_sector)
    sac_sec = p_sec[rows, raw_sector] - p_sec[rows, sec_sel]

    # margem conjunta: top1 - top2 entre candidatos
    sorted_score = np.sort(np.where(cand_mask, score, -np.inf), axis=1)[:, ::-1]
    joint_margin = np.full(B, np.nan, dtype=np.float64)
    n_cand = cand_mask.sum(axis=1)
    one = n_cand == 1
    multi = n_cand > 1
    joint_margin[one] = np.inf
    joint_margin[multi] = sorted_score[multi, 0] - sorted_score[multi, 1]

    return {
        "selected_spot": sel,
        "decoded_sector": decoded_sector,
        "has_candidate": has_cand,
        "raw_argmax_spot": raw_arg,
        "raw_argmax_valid": raw_valid,
        "first_coherent_rank": first_coherent,
        "sector_prob_sacrifice": sac_sec,
        "spot_prob_sacrifice": sac_spot,
        "joint_margin": joint_margin,
        "logp_spot": logp_spot,
        "logp_sector": logp_sec,
        "score": score,
    }


def macro_index_array(macros: Sequence[str]) -> np.ndarray:
    """macro de cada spot -> indice no vetor de 5 setores (A,B,MID,CT,T)."""
    idx = np.zeros(len(macros), dtype=np.int64)
    for i, m in enumerate(macros):
        idx[i] = C.NEXT_SECTOR_MAP.get(m, -1)
    if (idx < 0).any():
        raise SystemExit("ABORT: macro-setor mapeado para T/desconhecido; joint decoder invalido")
    return idx


def iter_batches(n: int, batch_size: int, seed: int, epoch: int = 0) -> Iterator[np.ndarray]:
    rng = np.random.default_rng(seed * 100_003 + epoch)
    perm = rng.permutation(n)
    for s in range(0, n, batch_size):
        yield perm[s : s + batch_size]
