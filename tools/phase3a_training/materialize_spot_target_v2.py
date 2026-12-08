#!/usr/bin/env python3
"""MARCO 2B.10.5 - contrato de target de spot V2 + piloto auditavel.

Corrige a causa raiz classificada em 2B.10.4.1
(`POSITIONING_SPOT_TARGET_MATERIALIZATION_INVALID`):

  * o alvo de spot passa a exigir compatibilidade de LADO por `catalog.side`
    (CT, TR, ANY), nunca por prefixo do SpotId;
  * CurrentSpotId (contexto) e NextTacticalSpotId (alvo preditivo) sao targets
    distintos e materializados separadamente;
  * NextTacticalSpotId e medido EXCLUSIVAMENTE em frames futuros, com dwell
    minimo, dentro do mesmo segmento de round e dentro do horizonte de 128 frames;
  * NextTacticalSpotId precisa pertencer ao NextSector (mismatch supervisionado = 0);
  * a ordem e a identidade das 53 classes do catalogo sao preservadas.

NAO sobrescreve o dataset atual. NAO altera ONNX. NAO altera thresholds.
NAO retreina. NAO concede autoridade neural.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import re
import time
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Iterable

import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq

# --------------------------------------------------------------------------- paths
REPO = Path(__file__).resolve().parents[2]
DS_DIR = REPO / "datasets" / "mirage_v2"
CONTRACTS_DIR = DS_DIR / "contracts"
OLD_DATASET_DIR = DS_DIR / "positioning_v2_full_temporal"
V2_DIR = DS_DIR / "positioning_v2_spot_target_v2"
RUN_DIR = REPO / "training_runs" / "positioning_v2_real_temporal" / "spot_target_repair_v1"
NPZ_DIR = Path("F:/CS2_MLMove_Pipeline/extracted_tensors/de_mirage")

# --------------------------------------------------------------------------- contract
SPOT_TOLERANCE_UNITS = 180.0
SECTOR_ASSIGN_RADIUS = 650.0
HORIZON_FRAMES = 128
FUTURE_STEP_FRAMES = 4
MIN_DWELL_FRAMES = 16
DWELL_SIMULATION_FRAMES = (8, 16, 24, 32)  # 0.5s, 1.0s, 1.5s, 2.0s @ 16 Hz
TICK_HZ = 16

# O extrator grava x/4096, y/4096, z/1024
# (tools/mlmove_pipeline/contract_spec.py::build_standardized_player_row).
# O materializador legado usava *3000 em x, y e z: escala errada,
# 3000/4096 = 0.73242 em x/y e 3000/1024 = 2.92969 em z. Aqui e exato.
POS_SCALE = np.array([4096.0, 4096.0, 1024.0], dtype=np.float32)
LEGACY_POS_SCALE = 3000.0

SECTOR_INT_MAP = {"A": 0, "B": 1, "MID": 2, "CT": 3, "T": 4, "DYNAMIC": 5, "INVALID": 6}
INT_SECTOR_MAP = {v: k for k, v in SECTOR_INT_MAP.items()}

# --------------------------------------------------------------------------- selagem 2B.10.5.1
HISTORY_FRAMES = 32            # janela de historico exigida antes do label
RESET_JITTER_FRAMES = 8        # stride de amostragem (4) + folga de deteccao (4)
MAX_ROUND_FRAMES = 115 * 16    # 115 s @ 16 Hz: nenhum round fisico pode exceder isso
SEAL_MARGIN_START = HISTORY_FRAMES + RESET_JITTER_FRAMES   # 40
SEAL_MARGIN_END = HORIZON_FRAMES + RESET_JITTER_FRAMES     # 136
SEAL_DEDUP_GAP = 16            # sinais a <= 16 amostras sao o mesmo boundary

SEGMENT_PROVEN = "ROUND_START_PROVEN"
SEGMENT_CUT = "CONSERVATIVE_CUT"
SEGMENT_DEMO_START = "DEMO_START"
SEGMENT_UNSUPPORTED = "UNSUPPORTED_START"

FUNNEL_BUCKETS = (
    "REJECTED_AMBIGUOUS_SEGMENT",
    "REJECTED_DEAD",
    "REJECTED_INVALID_COORDS",
    "REJECTED_BOUNDARY_EXCLUSION_START",
    "REJECTED_BOUNDARY_EXCLUSION_END",
    "REJECTED_HISTORY_WINDOW_INCOMPLETE",
    "REJECTED_NO_FUTURE_SPOT",
    "REJECTED_ONLY_ORIGIN_SPOT",
    "REJECTED_DWELL_NOT_REACHED",
    "REJECTED_SIDE_INCOMPATIBLE",
    "REJECTED_SECTOR_DYNAMIC",
    "REJECTED_SECTOR_MISMATCH",
    "REJECTED_TARGET_NOT_AFTER_LABEL",
    "SUPERVISED_FUTURE_STABLE_SPOT",
    "SUPERVISED_OBJECTIVE_SPOT",
)
REJECTED_BUCKETS = tuple(b for b in FUNNEL_BUCKETS if b.startswith("REJECTED_"))
SUPERVISED_BUCKETS = tuple(b for b in FUNNEL_BUCKETS if b.startswith("SUPERVISED_"))

STATE_NAMES = ["TRANSIT", "CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE", "SAVE"]

PILOT_TRAIN_DEMOS = 10
PILOT_VAL_DEMOS = 3

SOURCES = ["FUTURE_STABLE_SPOT", "OBJECTIVE_SPOT", "RETAKE_SPOT", "SAVE_SPOT", "NO_VALID_FUTURE_SPOT"]

BOOL_FIELDS = (
    "slot_team_consistent", "CurrentSpotMapped", "CurrentSpotSideCompatible",
    "NextSpotLossMask", "NextSpotSideCompatible", "NextSpotSectorCompatible",
    "objective_event_present",
)


# --------------------------------------------------------------------------- helpers
def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def rel(p: Path) -> str:
    try:
        return p.resolve().relative_to(REPO).as_posix()
    except ValueError:
        return str(p).replace("\\", "/")


def get_spot_macro(s: dict[str, Any]) -> str:
    """Copia literal de materialize_full_temporal_index.get_spot_macro (linhas 79-90)."""
    sec = s.get("sector", "")
    bomb = s.get("associated_bombsite", "")
    if "Base CT" in sec or "Ticket" in sec:
        return "CT"
    if bomb == "A" or (("Bombsite A" in sec or "Pal" in sec or "Rampa A" in sec
                        or "Cabecinha" in sec or "Jungle" in sec) and "Mid" not in bomb):
        return "A"
    if bomb == "B" or "Bombsite B" in sec or "Mercado B" in sec or "Apartamentos B" in sec:
        return "B"
    if (bomb == "Mid" or "Mid" in sec or "Meio" in sec or "Conector" in sec
            or "Top Mid" in sec or "Underground" in sec or "Ladder" in sec
            or "Janela" in sec or "Duto" in sec):
        return "MID"
    return "DYNAMIC"


def allowed_sides(team: str) -> tuple[str, ...]:
    """Item 2: CT -> {CT, ANY}; TR -> {TR, ANY}."""
    if team == "CT":
        return ("CT", "ANY")
    if team == "TR":
        return ("TR", "ANY")
    raise ValueError(f"team invalido: {team!r}")


def side_compatible(team: str, catalog_side: str) -> bool:
    return catalog_side in allowed_sides(team)


# --------------------------------------------------------------------------- catalog
class Catalog:
    def __init__(self) -> None:
        cat_path = CONTRACTS_DIR / "mirage_spot_catalog_v3.json"
        cat = json.loads(cat_path.read_text(encoding="utf-8"))
        self.path = cat_path
        self.sha256 = sha256_file(cat_path)
        self.spots: list[dict[str, Any]] = cat["spots"]
        self.n = len(self.spots)
        self.ids = [s["id"] for s in self.spots]
        self.index_by_id = {sid: i for i, sid in enumerate(self.ids)}
        self.side = [s["side"] for s in self.spots]
        self.macro = [get_spot_macro(s) for s in self.spots]
        self.coords = np.array([[s["x"], s["y"], s["z"]] for s in self.spots], dtype=np.float32)
        self.semantic = {
            s["spot_id"]: s for s in json.loads(
                (CONTRACTS_DIR / "spot_semantic_classification.json").read_text(encoding="utf-8")
            )
        }
        assert self.n == 53, f"catalogo com {self.n} spots (esperado 53)"

    def allowed_mask(self, team: str) -> np.ndarray:
        allowed = set(allowed_sides(team))
        return np.array([s in allowed for s in self.side], dtype=bool)

    def semantic_of(self, spot_id: str) -> str:
        return self.semantic.get(spot_id, {}).get("semantic_type", "UNKNOWN")


# --------------------------------------------------------------------------- demo index
class DemoIndex:
    """Indice espacial por demo: spot de lado compativel mais proximo por (tick, slot).

    IMPORTANTE (defeito descoberto neste marco): o extrator grava DUAS linhas por tick
    (perspectiva CT e perspectiva TR, `for obs_team in (3, 2)`), e zera posicao/atributos
    dos inimigos em cada perspectiva (Fog of War). Portanto o eixo de linhas do NPZ NAO e
    um eixo de tempo: e um eixo de (tick, perspectiva). Tratar linha como tick encolhe o
    horizonte pela metade e transforma metade das linhas em "coordenada invalida".
    Aqui as duas perspectivas sao FUNDIDAS por tick: para cada slot escolhe-se a linha em
    que o jogador e visivel (posicao valida), que e justamente a linha em que ele e aliado.
    """

    def __init__(self, catalog: Catalog, demo_id: str) -> None:
        self.demo_id = demo_id
        npz_path = NPZ_DIR / f"{demo_id}_16hz.npz"
        if not npz_path.exists():
            raise FileNotFoundError(npz_path)
        self.npz_path = npz_path
        self.npz_sha256 = sha256_file(npz_path)
        with np.load(npz_path) as z:
            X = np.ascontiguousarray(z["X"])
        self.npz_rows = int(X.shape[0])
        if self.npz_rows % 2 != 0:
            X = X[:-1]
        n_ticks = X.shape[0] // 2
        self.n_ticks = n_ticks

        even = X[0::2]
        odd = X[1::2]
        pos_even = even[:, :, :3] * POS_SCALE
        pos_odd = odd[:, :, :3] * POS_SCALE
        valid_even = self._valid(pos_even)
        valid_odd = self._valid(pos_odd)

        self.pos = np.where(valid_even[..., None], pos_even, pos_odd)
        self.valid_pos = valid_even | valid_odd
        self.pos[~self.valid_pos] = 0.0
        # flags de time/vida sao identicas nas duas perspectivas (verificado no snapshot)
        self.is_tr = even[:, :, 13] > 0.5
        self.alive = even[:, :, 14] > 0.5
        self.perspective_merge_conflicts = int(np.sum(
            (self.is_tr != (odd[:, :, 13] > 0.5)) | (self.alive != (odd[:, :, 14] > 0.5))
        ))
        self.rt = even[:, 0, 17]

        # macro-setor: usa as 53 classes (mesmo raio 650 do legado)
        self._all_coords = catalog.coords
        self._all_macro_ints = np.array(
            [SECTOR_INT_MAP[mm] for mm in catalog.macro], dtype=np.int32
        )

        self.round_bounds = self._detect_rounds()
        self.proxy_bounds = list(self.round_bounds)
        self.segments: list[dict[str, Any]] = []
        self._rebuild_round_index()

        self.current_sector_int = self._macro_sectors()
        self.nearest_idx: dict[str, np.ndarray] = {}
        self.nearest_dist: dict[str, np.ndarray] = {}
        self._build_nearest(catalog)

    def _rebuild_round_index(self) -> None:
        self.round_of_frame = np.zeros(self.n_ticks, dtype=np.int32)
        for r in range(len(self.round_bounds) - 1):
            self.round_of_frame[self.round_bounds[r]: self.round_bounds[r + 1]] = r

    # ------------------------------------------------------------------ sinais de boundary
    def boundary_signals(self) -> dict[str, Any]:
        """Sinais REAIS de fronteira de round disponiveis no NPZ.

        - `respawn`: jogador passa de morto para vivo. Em CS2 nao existe revive, logo
          todo dead->alive e um novo round (sinal fisico, nao inferido).
        - `wrap`: queda do proxy ciclico de `round_time_remaining` (row[17]) — o extrator
          fabrica esse campo com modulo de 115 s, entao o wrap NAO e um round fisico.
        """
        alive = self.alive
        d2a = (~alive[:-1]) & alive[1:]
        per_frame = d2a.sum(axis=1)
        respawn = np.where(per_frame >= 1)[0] + 1
        respawn_sizes = per_frame[respawn - 1]
        wraps = np.where(np.diff(self.rt) > 0.15)[0] + 1
        return {
            "respawn_frames": [int(x) for x in respawn],
            "respawn_sizes": [int(x) for x in respawn_sizes],
            "wrap_frames": [int(x) for x in wraps],
            "n_ticks": int(self.n_ticks),
            "proxy_bounds": [int(x) for x in self.proxy_bounds],
        }

    @staticmethod
    def _merge_frames(frames: Iterable[int], gap: int = SEAL_DEDUP_GAP) -> list[int]:
        vals = sorted({int(f) for f in frames})
        if not vals:
            return []
        out = [vals[0]]
        for f in vals[1:]:
            if f - out[-1] > gap:
                out.append(f)
        return out

    def build_segments(self) -> list[dict[str, Any]]:
        sig = self.boundary_signals()
        respawn = sig["respawn_frames"]
        wraps = sig["wrap_frames"]
        union = self._merge_frames(respawn + wraps)
        bounds = [0] + [b for b in union if 0 < b < self.n_ticks] + [int(self.n_ticks)]
        segments: list[dict[str, Any]] = []
        for i in range(len(bounds) - 1):
            s, e = int(bounds[i]), int(bounds[i + 1])
            resp_at = [r for r in respawn if abs(r - s) <= RESET_JITTER_FRAMES]
            wrap_at = [w for w in wraps if abs(w - s) <= RESET_JITTER_FRAMES]
            length = e - s
            ambiguous = length > MAX_ROUND_FRAMES
            if s == 0:
                kind = SEGMENT_DEMO_START
            elif resp_at:
                kind = SEGMENT_PROVEN
            elif wrap_at:
                kind = SEGMENT_CUT
            else:
                kind = SEGMENT_UNSUPPORTED
            segments.append({
                "segment_index": i,
                "start_frame": s,
                "end_frame": e,
                "length_frames": length,
                "length_seconds": round(length / TICK_HZ, 3),
                "start_kind": kind,
                "respawn_at_start": resp_at[:1],
                "wrap_at_start": wrap_at[:1],
                "rt_at_start": round(float(self.rt[s]), 6),
                "rt_at_end": round(float(self.rt[max(s, e - 1)]), 6),
                "ambiguous": bool(ambiguous),
                "label_lo": s + SEAL_MARGIN_START,
                "label_hi": e - SEAL_MARGIN_END,
            })
        return segments

    def seal(self) -> list[dict[str, Any]]:
        """Substitui a segmentacao proxy por segmentos selados (respawn U wrap)."""
        self.segments = self.build_segments()
        self.round_bounds = [s["start_frame"] for s in self.segments] + [int(self.n_ticks)]
        self._rebuild_round_index()
        return self.segments

    @staticmethod
    def _valid(pos: np.ndarray) -> np.ndarray:
        return ~(
            (np.abs(pos[:, :, 0]) < 1e-3)
            & (np.abs(pos[:, :, 1]) < 1e-3)
            & (np.abs(pos[:, :, 2]) < 1e-3)
        ) & np.isfinite(pos).all(axis=2)

    def _detect_rounds(self) -> list[int]:
        """Segmentacao herdada do materializador legado: proxy ciclico de tempo (INFERRED)."""
        diffs = np.diff(self.rt)
        resets = np.where(diffs > 0.15)[0]
        return [0] + [int(r + 1) for r in resets] + [self.n_ticks]

    def _macro_sectors(self) -> np.ndarray:
        """Macro-setor por posicao. Regras identicas a compute_frame_sectors_vectorized:
        T spawn, CT spawn e, para o resto, o macro do spot mais proximo se dist < 650 u.
        A unica diferenca e a escala de posicao (correta em vez de 3000)."""
        flat = self.pos.reshape(-1, 3)
        is_zero = ((np.abs(flat[:, 0]) < 1e-3) & (np.abs(flat[:, 1]) < 1e-3)
                   & (np.abs(flat[:, 2]) < 1e-3))
        is_nan = ~np.isfinite(flat).all(axis=1)
        invalid = is_zero | is_nan
        is_t = (flat[:, 0] > 700.0) & (flat[:, 1] > -700.0)
        is_ct = (flat[:, 0] < -1200.0) & (flat[:, 1] < -2000.0)
        out = np.full(flat.shape[0], SECTOR_INT_MAP["DYNAMIC"], dtype=np.int32)
        out[invalid] = SECTOR_INT_MAP["INVALID"]
        out[is_t & ~invalid] = SECTOR_INT_MAP["T"]
        out[is_ct & ~invalid] = SECTOR_INT_MAP["CT"]

        unresolved = ~invalid & ~is_t & ~is_ct
        ridx = np.where(unresolved)[0]
        if len(ridx):
            coords = self._all_coords
            macro_ints = self._all_macro_ints
            chunk = 25000
            for i in range(0, len(ridx), chunk):
                ci = ridx[i: i + chunk]
                p = flat[ci]
                d2 = (
                    np.sum(p ** 2, axis=1, keepdims=True)
                    - 2.0 * p @ coords.T
                    + np.sum(coords ** 2, axis=1).reshape(1, -1)
                )
                nearest = np.argmin(d2, axis=1)
                min_d2 = d2[np.arange(len(ci)), nearest]
                close = min_d2 < (SECTOR_ASSIGN_RADIUS ** 2)
                out[ci[close]] = macro_ints[nearest[close]]
        return out.reshape(self.n_ticks, 10)

    def _build_nearest(self, catalog: Catalog) -> None:
        for team in ("CT", "TR"):
            mask = catalog.allowed_mask(team)
            coords = catalog.coords[mask]
            ids_global = np.where(mask)[0]
            idx = np.full((self.n_ticks, 10), -1, dtype=np.int32)
            dist = np.full((self.n_ticks, 10), np.inf, dtype=np.float32)
            chunk = 4096
            for start in range(0, self.n_ticks, chunk):
                end = min(self.n_ticks, start + chunk)
                p = self.pos[start:end]
                d2 = (
                    np.sum(p ** 2, axis=2, keepdims=True)
                    - 2.0 * np.einsum("nkd,jd->nkj", p, coords)
                    + np.sum(coords ** 2, axis=1).reshape(1, 1, -1)
                )
                d2 = np.maximum(d2, 0.0)
                best_local = np.argmin(d2, axis=2)
                best_d2 = np.take_along_axis(d2, best_local[..., None], axis=2)[..., 0]
                idx[start:end] = ids_global[best_local]
                dist[start:end] = np.sqrt(best_d2)
            idx[~self.valid_pos] = -1
            dist[~self.valid_pos] = np.inf
            self.nearest_idx[team] = idx
            self.nearest_dist[team] = dist

    def team_of_slot(self, frame: int, slot: int) -> str:
        return "TR" if bool(self.is_tr[frame, slot]) else "CT"

    def round_of(self, frame: int) -> int:
        return int(self.round_of_frame[frame])

    def round_end(self, frame: int) -> int:
        return int(self.round_bounds[self.round_of(frame) + 1])

    def round_start(self, frame: int) -> int:
        return int(self.round_bounds[self.round_of(frame)])


# --------------------------------------------------------------------------- row helpers
def plan_stage_from_pct(pct: float) -> str:
    if pct < 0.15:
        return "Setup"
    if pct < 0.35:
        return "Staging"
    if pct < 0.65:
        return "MapControl"
    if pct < 0.85:
        return "Contact"
    return "Retake"


def role_from_slot(slot: int) -> str:
    """Heuristica legada de slot. NAO e papel observado: declarado INFERRED."""
    if slot == 5:
        return "ENTRY"
    if slot == 0:
        return "ANCHOR"
    return "SUPPORT"


def determine_state(spot_id: str, sem_type: str, p_stage: str, role: str, team: str,
                    explicit_state: str | None = None) -> str:
    if explicit_state and explicit_state in STATE_NAMES:
        return explicit_state
    if sem_type == "PLANT_POSITION" or p_stage == "Planting":
        return "OBJECTIVE"
    if spot_id == "UNMAPPED_POSITION":
        return "TRANSIT"
    if sem_type == "CLEARANCE_WAYPOINT":
        return "CLEARANCE"
    if sem_type == "STAGING_POSITION":
        return "STAGING"
    if role in ("RETAKE_ENTRY", "RETAKE_COVER") or p_stage == "Retake":
        return "RETAKE"
    if p_stage == "PostPlant" and team == "CT":
        return "SAVE"
    return "HOLD"


def scan_spot_runs(near: np.ndarray, dist: np.ndarray, alive: np.ndarray,
                   frame: int, limit: int, tolerance: float,
                   step: int = FUTURE_STEP_FRAMES) -> list[dict[str, Any]]:
    """Runs de spot estavel ESTRITAMENTE em frames futuros (frame+step .. limit).

    Funcao pura sobre series 1-D de um unico slot, para permitir teste determinista.
    Um run termina quando o spot mais proximo muda, a distancia excede a tolerancia,
    o jogador morre ou o limite (fim do round / horizonte) e atingido.
    """
    runs: list[dict[str, Any]] = []
    current = -1
    start = -1
    n = 0
    last = -1
    for t in range(frame + step, limit + 1, step):
        if not bool(alive[t]):
            break
        s = int(near[t])
        if s >= 0 and float(dist[t]) > tolerance:
            s = -1
        if s == current and s != -1:
            n += 1
            last = t
            continue
        if current != -1 and n > 0:
            runs.append({"spot_idx": current, "start_frame": start,
                         "n_samples": n, "dwell_frames": (last - start) + 1})
        current = s
        start = t
        n = 1 if s != -1 else 0
        last = t
    if current != -1 and n > 0:
        runs.append({"spot_idx": current, "start_frame": start,
                     "n_samples": n, "dwell_frames": (last - start) + 1})
    return runs


def scan_next_sector(sectors: np.ndarray, alive: np.ndarray, frame: int, limit: int,
                     step: int = FUTURE_STEP_FRAMES) -> tuple[int, int]:
    """Primeiro macro-setor futuro valido e diferente do atual. (-1, -1) se nao houver."""
    cur = int(sectors[frame])
    for t in range(frame + step, limit + 1, step):
        if not bool(alive[t]):
            break
        s = int(sectors[t])
        if s in (SECTOR_INT_MAP["INVALID"], SECTOR_INT_MAP["DYNAMIC"]):
            continue
        if s != cur:
            return s, t
    return -1, -1


def future_runs(idx: DemoIndex, frame: int, slot: int, team: str,
                horizon: int) -> tuple[list[dict[str, Any]], int, int]:
    """Runs de spot estavel em frames FUTUROS (nunca o frame atual)."""
    r_end = idx.round_end(frame)
    limit = min(r_end - 1, frame + horizon)
    runs = scan_spot_runs(
        idx.nearest_idx[team][:, slot],
        idx.nearest_dist[team][:, slot],
        idx.alive[:, slot],
        frame, limit, SPOT_TOLERANCE_UNITS,
    )
    ns_int, ns_frame = scan_next_sector(
        idx.current_sector_int[:, slot], idx.alive[:, slot], frame, limit
    )
    return runs, ns_int, ns_frame


def pick_target(runs: Iterable[dict[str, Any]], current_spot_idx: int,
                current_spot_macro: str | None, next_sector: str,
                min_dwell: int) -> tuple[dict[str, Any] | None, str]:
    """Primeiro run futuro estavel que cumpre o dwell.

    Regra do spot de ORIGEM: quando o setor de destino difere do setor do spot atual, o run
    do proprio CurrentSpotId e ignorado — ele e a origem, nao o destino. Isso evita rotular
    "fica em A" como target de um NextSector=B/MID, sem inventar setor nem spot.
    """
    runs = list(runs)
    if not runs:
        return None, "NO_FUTURE_SPOT"
    skip_origin = (current_spot_idx >= 0 and current_spot_macro is not None
                   and current_spot_macro != next_sector)
    saw_origin_only = True
    for r in runs:
        if skip_origin and r["spot_idx"] == current_spot_idx:
            continue
        saw_origin_only = False
        if r["dwell_frames"] >= min_dwell:
            return r, "OK"
    if saw_origin_only:
        return None, "ONLY_ORIGIN_SPOT_IN_FUTURE"
    return None, "DWELL_NOT_REACHED"


def materialize_demo(
    catalog: Catalog,
    idx: DemoIndex,
    split: str,
    objective_events: dict[tuple[str, int, int, int], dict[str, Any]],
    dwell_sim_frames: tuple[int, ...],
    primary_dwell: int,
    stats: dict[str, Any],
) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    demo_id = idx.demo_id
    n_rounds = len(idx.round_bounds) - 1

    for r_idx in range(n_rounds):
        start_f = int(idx.round_bounds[r_idx])
        end_f = int(idx.round_bounds[r_idx + 1])
        round_len = max(1, end_f - start_f)
        seg = idx.segments[r_idx] if idx.segments else None

        for f in range(start_f, end_f - 32, 16):
            pct = (f - start_f) / round_len
            plan_stage = plan_stage_from_pct(pct)

            for slot in range(10):
                stats["raw_candidates"] += 1
                funnel = stats["funnel"]
                # ---------------------------------------------------------- ordem canonica do funil
                if not idx.alive[f, slot]:
                    funnel["REJECTED_DEAD"] += 1
                    stats["rejected_dead"] += 1
                    continue
                if not idx.valid_pos[f, slot]:
                    funnel["REJECTED_INVALID_COORDS"] += 1
                    stats["rejected_invalid_coords"] += 1
                    continue
                if seg is not None:
                    if seg["ambiguous"]:
                        funnel["REJECTED_AMBIGUOUS_SEGMENT"] += 1
                        stats["rejected_ambiguous_segment"] += 1
                        continue
                    if f < seg["label_lo"]:
                        funnel["REJECTED_BOUNDARY_EXCLUSION_START"] += 1
                        stats["rejected_boundary_exclusion"] += 1
                        continue
                    if f > seg["label_hi"]:
                        funnel["REJECTED_BOUNDARY_EXCLUSION_END"] += 1
                        stats["rejected_boundary_exclusion"] += 1
                        continue
                # gate: janela de historia de 32 ticks nao pode cruzar fronteira de round
                if f - 31 < start_f:
                    funnel["REJECTED_HISTORY_WINDOW_INCOMPLETE"] += 1
                    stats["rejected_window_crosses_round"] += 1
                    continue

                team = idx.team_of_slot(f, slot)
                role = role_from_slot(slot)
                slot_team_consistent = (slot >= 5) == (team == "CT")

                cur_idx = int(idx.nearest_idx[team][f, slot])
                cur_dist = float(idx.nearest_dist[team][f, slot])
                if cur_idx >= 0 and cur_dist <= SPOT_TOLERANCE_UNITS:
                    current_spot_id = catalog.ids[cur_idx]
                    current_mapped = True
                else:
                    current_spot_id = "UNMAPPED_POSITION"
                    current_mapped = False
                    cur_idx = -1
                current_spot_side_ok = (
                    side_compatible(team, catalog.side[cur_idx]) if cur_idx >= 0 else False
                )

                runs, next_sector_int, next_sector_frame = future_runs(
                    idx, f, slot, team, HORIZON_FRAMES
                )
                next_sector = INT_SECTOR_MAP[next_sector_int] if next_sector_int >= 0 else "DYNAMIC"
                next_sector_source = (
                    "FUTURE_VISITED_SECTOR" if next_sector_int >= 0 else "NO_TRANSITION_DYNAMIC"
                )

                target, target_reason = pick_target(
                    runs, cur_idx,
                    str(catalog.macro[cur_idx]) if cur_idx >= 0 else None,
                    next_sector, primary_dwell,
                )
                obj_key = (demo_id, r_idx, slot, f)
                obj_ev = objective_events.get(obj_key)

                next_spot_id = "NO_VALID_FUTURE_SPOT"
                next_spot_idx = -1
                next_spot_dist = None
                entry_frame = -1
                dwell_frames = 0
                source = "NO_VALID_FUTURE_SPOT"
                loss_mask = False
                side_ok = False
                sector_ok = False
                bucket = "REJECTED_NO_FUTURE_SPOT"

                if target is None:
                    bucket = {
                        "NO_FUTURE_SPOT": "REJECTED_NO_FUTURE_SPOT",
                        "ONLY_ORIGIN_SPOT_IN_FUTURE": "REJECTED_ONLY_ORIGIN_SPOT",
                        "DWELL_NOT_REACHED": "REJECTED_DWELL_NOT_REACHED",
                    }.get(str(target_reason), "REJECTED_NO_FUTURE_SPOT")

                if target is not None:
                    cand_idx = int(target["spot_idx"])
                    cand_id = catalog.ids[cand_idx]
                    cand_macro = str(catalog.macro[cand_idx])
                    side_ok = side_compatible(team, catalog.side[cand_idx])
                    if next_sector == "DYNAMIC":
                        stats["reason_future_spot_dynamic_sector"] += 1
                        sector_ok = False
                    elif cand_macro != next_sector:
                        stats["reason_sector_spot_target_mismatch"] += 1
                        sector_ok = False
                    else:
                        sector_ok = True
                    if not side_ok:
                        bucket = "REJECTED_SIDE_INCOMPATIBLE"
                    elif next_sector == "DYNAMIC":
                        bucket = "REJECTED_SECTOR_DYNAMIC"
                    elif not sector_ok:
                        bucket = "REJECTED_SECTOR_MISMATCH"
                    elif int(target["start_frame"]) <= f:
                        bucket = "REJECTED_TARGET_NOT_AFTER_LABEL"
                    else:
                        bucket = "SUPERVISED_FUTURE_STABLE_SPOT"
                    if bucket == "SUPERVISED_FUTURE_STABLE_SPOT":
                        next_spot_id = cand_id
                        next_spot_idx = cand_idx
                        next_spot_dist = round(
                            float(idx.nearest_dist[team][target["start_frame"], slot]), 2
                        )
                        entry_frame = int(target["start_frame"])
                        dwell_frames = int(target["dwell_frames"])
                        source = "FUTURE_STABLE_SPOT"
                        loss_mask = True

                if obj_ev is not None and str(obj_ev.get("positioning_state")) == "OBJECTIVE":
                    ev_spot = str(obj_ev.get("assigned_catalog_id") or "")
                    if ev_spot in catalog.index_by_id:
                        ev_idx = catalog.index_by_id[ev_spot]
                        ev_side_ok = side_compatible(team, catalog.side[ev_idx])
                        ev_sector_ok = (next_sector != "DYNAMIC"
                                        and str(catalog.macro[ev_idx]) == next_sector)
                        if ev_side_ok and ev_sector_ok:
                            next_spot_id = ev_spot
                            next_spot_idx = ev_idx
                            next_spot_dist = round(cur_dist, 2) if cur_idx >= 0 else None
                            entry_frame = f
                            dwell_frames = 0
                            source = "OBJECTIVE_SPOT"
                            loss_mask = True
                            side_ok = True
                            sector_ok = True
                            bucket = "SUPERVISED_OBJECTIVE_SPOT"
                            stats["objective_override_applied"] += 1
                        else:
                            stats["objective_override_rejected"] += 1
                    else:
                        stats["objective_override_rejected_unknown_spot"] += 1

                if not loss_mask:
                    stats["unmasked_" + target_reason] += 1

                if (bucket in SUPERVISED_BUCKETS) != bool(loss_mask):
                    raise AssertionError(
                        f"funnel invariante violada: bucket={bucket} loss_mask={loss_mask}"
                    )
                funnel[bucket] += 1

                sem_type = catalog.semantic_of(next_spot_id) if next_spot_idx >= 0 else "UNMAPPED"
                state_default = determine_state(
                    next_spot_id if next_spot_idx >= 0 else "UNMAPPED_POSITION",
                    sem_type, plan_stage, role, team,
                    explicit_state=str(obj_ev["positioning_state"]) if obj_ev else None,
                )

                for d in dwell_sim_frames:
                    tgt_d, _reason_d = pick_target(
                        runs, cur_idx,
                        str(catalog.macro[cur_idx]) if cur_idx >= 0 else None,
                        next_sector, d,
                    )
                    ok = False
                    if tgt_d is not None:
                        cidx = int(tgt_d["spot_idx"])
                        ok = (side_compatible(team, catalog.side[cidx])
                              and next_sector != "DYNAMIC"
                              and str(catalog.macro[cidx]) == next_sector)
                    if str(d) not in stats["dwell_sims"]:
                        stats["dwell_sims"][str(d)] = {"rows": 0, "supervised": 0}
                    stats["dwell_sims"][str(d)]["rows"] += 1
                    if ok:
                        stats["dwell_sims"][str(d)]["supervised"] += 1

                row = {
                    "sequence_id": f"st2_{demo_id}_r{r_idx}_s{slot}_f{f}",
                    "demo_id": demo_id,
                    "split": split,
                    "round_index": r_idx,
                    "round_start_frame": start_f,
                    "round_end_frame": end_f,
                    "slot": slot,
                    "label_frame": f,
                    "window_start_frame": f - 31,
                    "window_end_frame": f,
                    "npz_path": str(idx.npz_path).replace("\\", "/"),
                    "npz_sha256": idx.npz_sha256,
                    "team": team,
                    "slot_team_consistent": bool(slot_team_consistent),
                    "role": role,
                    "role_source": "SLOT_HEURISTIC_INFERRED",
                    "plan_stage": plan_stage,
                    "plan_stage_source": "TIME_PERCENT_INFERRED",
                    "tactic_id": "DEFAULT_TACTIC",
                    "current_sector": INT_SECTOR_MAP[int(idx.current_sector_int[f, slot])],
                    "next_sector": next_sector,
                    "next_sector_source": next_sector_source,
                    "next_sector_frame": next_sector_frame,
                    "CurrentSpotId": current_spot_id,
                    "CurrentSpotIndex": cur_idx,
                    "CurrentSpotDistance": round(cur_dist, 2) if math.isfinite(cur_dist) else None,
                    "CurrentSpotMapped": current_mapped,
                    "CurrentSpotSideCompatible": current_spot_side_ok,
                    "NextTacticalSpotId": next_spot_id,
                    "NextTacticalSpotIndex": next_spot_idx,
                    "NextTacticalSpotDistance": next_spot_dist,
                    "NextTacticalSpotEntryFrame": entry_frame,
                    "NextTacticalSpotDwellFrames": dwell_frames,
                    "NextTacticalSpotDwellSeconds": round(dwell_frames / TICK_HZ, 4) if dwell_frames else 0.0,
                    "NextSpotHorizonFrames": HORIZON_FRAMES,
                    "NextSpotSource": source,
                    "NextSpotLossMask": loss_mask,
                    "NextSpotSideCompatible": side_ok,
                    "NextSpotSectorCompatible": sector_ok,
                    "NextSpotRejectReason": "OK" if loss_mask else target_reason,
                    "PositioningState": state_default,
                    "provenance": "REAL_DEMO_FUTURE_OBSERVATION" if loss_mask else "REAL_DEMO_NO_TARGET",
                    "semantic_type": sem_type,
                    "objective_event_present": obj_ev is not None,
                }
                if stats.get("include_terminal"):
                    row["TerminalBucket"] = bucket
                rows.append(row)
    return rows


# --------------------------------------------------------------------------- audits
def entropy_stats(counts: np.ndarray) -> dict[str, Any]:
    total = int(counts.sum())
    if total == 0:
        return {"total": 0, "active_classes": 0, "effective_classes": 0, "hhi": None,
                "normalized_entropy": None}
    p = counts[counts > 0].astype(np.float64) / total
    hhi = float(np.sum(p ** 2))
    ent = float(-np.sum(p * np.log(p)))
    return {
        "total": total,
        "active_classes": int((counts > 0).sum()),
        "effective_classes": round(1.0 / hhi, 4),
        "hhi": round(hhi, 6),
        "normalized_entropy": round(ent / math.log(len(counts)), 6) if len(counts) > 1 else None,
    }


def distribution_report(rows: list[dict[str, Any]], catalog: Catalog) -> dict[str, Any]:
    sup = [r for r in rows if r["NextSpotLossMask"]]
    counts = np.zeros(catalog.n, dtype=np.int64)
    for r in sup:
        if r["NextTacticalSpotIndex"] >= 0:
            counts[r["NextTacticalSpotIndex"]] += 1

    def cross(field: str) -> dict[str, Any]:
        out: dict[str, Any] = {}
        for r in sup:
            key = str(r[field])
            out.setdefault(key, {"n": 0, "spots": Counter(), "teams": Counter()})
            out[key]["n"] += 1
            out[key]["spots"][r["NextTacticalSpotId"]] += 1
            out[key]["teams"][r["team"]] += 1
        for v in out.values():
            v["spots"] = dict(v["spots"].most_common(10))
            v["teams"] = dict(v["teams"])
        return out

    zero, b1_24, b25_99, b100_499, b500plus = [], [], [], [], []
    per_spot = []
    for i, sid in enumerate(catalog.ids):
        c = int(counts[i])
        per_spot.append({
            "spot_index": i,
            "spot_id": sid,
            "catalog_side": catalog.side[i],
            "canonical_sector": catalog.macro[i],
            "supervised": c,
            "share_of_supervised": f"{c}/{len(sup)} ({100.0 * c / len(sup):.4f}%)" if sup else "N/A",
            "status": "UNSUPERVISED_REAL_DATA" if c == 0 else "SUPPORTED",
        })
        if c == 0:
            zero.append(sid)
        elif c < 25:
            b1_24.append(sid)
        elif c < 100:
            b25_99.append(sid)
        elif c < 500:
            b100_499.append(sid)
        else:
            b500plus.append(sid)

    dominant = sorted(
        [{"spot_id": catalog.ids[i], "n": int(counts[i])} for i in range(catalog.n)],
        key=lambda x: (-x["n"], x["spot_id"]),
    )[:5]

    return {
        "artifact": "spot_target_v2_pilot_distribution",
        "marco": "2B.10.5",
        "nature": "REAL",
        "scope": "PILOT (10 train demos + 3 validation demos)",
        "rows_materialized": len(rows),
        "rows_supervised": len(sup),
        "supervised_fraction": f"{len(sup)}/{len(rows)} ({100.0 * len(sup) / len(rows):.4f}%)" if rows else "N/A",
        "by_team": dict(Counter(r["team"] for r in sup)),
        "by_catalog_side": dict(Counter(
            catalog.side[r["NextTacticalSpotIndex"]] for r in sup if r["NextTacticalSpotIndex"] >= 0
        )),
        "by_source_all_rows": dict(Counter(r["NextSpotSource"] for r in rows)),
        "by_state": cross("PositioningState"),
        "by_role": cross("role"),
        "by_current_sector": cross("current_sector"),
        "by_next_sector": cross("next_sector"),
        "by_plan_stage": cross("plan_stage"),
        "by_split": cross("split"),
        "by_semantic_type": cross("semantic_type"),
        "support_per_spot_53": per_spot,
        "zero_support": {"count": len(zero), "spots": zero},
        "support_buckets_disjoint": {
            "zero": {"count": len(zero), "spots": zero},
            "support_1_24": {"count": len(b1_24), "spots": b1_24},
            "support_25_99": {"count": len(b25_99), "spots": b25_99},
            "support_100_499": {"count": len(b100_499), "spots": b100_499},
            "support_500_plus": {"count": len(b500plus), "spots": b500plus},
            "note": ("Buckets DISJUNTOS. A soma dos cinco buckets e exatamente 53. "
                     "As chaves support_lt_* abaixo sao CUMULATIVAS e incluem as classes com support 0."),
        },
        "support_lt_25": {"count": len(zero) + len(b1_24), "spots": zero + b1_24},
        "support_lt_100": {"count": len(zero) + len(b1_24) + len(b25_99),
                           "spots": zero + b1_24 + b25_99},
        "support_lt_500": {"count": len(zero) + len(b1_24) + len(b25_99) + len(b100_499),
                           "spots": zero + b1_24 + b25_99 + b100_499},
        "dominant_spots": dominant,
        "concentration": entropy_stats(counts),
        "role_caveat": "role e heuristica de slot (INFERRED), nao papel observado",
        "policy": (
            "Classes com suporte zero sao marcadas UNSUPERVISED_REAL_DATA e ficam fora de "
            "supervised_spot_mask. Nenhum exemplo sintetico foi criado para preencher classe."
        ),
    }


def side_audit(rows: list[dict[str, Any]], catalog: Catalog) -> dict[str, Any]:
    def err(team: str, want: str) -> list[dict[str, Any]]:
        return [
            r for r in rows
            if r["team"] == team and r["NextTacticalSpotIndex"] >= 0
            and catalog.side[r["NextTacticalSpotIndex"]] == want
            and r["NextSpotLossMask"]
        ]

    ct_to_tr = err("CT", "TR")
    tr_to_ct = err("TR", "CT")
    any_rows = [r for r in rows if r["NextTacticalSpotIndex"] >= 0
                and catalog.side[r["NextTacticalSpotIndex"]] == "ANY" and r["NextSpotLossMask"]]
    cur_ct_tr = [r for r in rows if r["team"] == "CT" and r["CurrentSpotIndex"] >= 0
                 and catalog.side[r["CurrentSpotIndex"]] == "TR"]
    cur_tr_ct = [r for r in rows if r["team"] == "TR" and r["CurrentSpotIndex"] >= 0
                 and catalog.side[r["CurrentSpotIndex"]] == "CT"]
    total_ct = sum(1 for r in rows if r["team"] == "CT")
    total_tr = sum(1 for r in rows if r["team"] == "TR")
    return {
        "artifact": "spot_target_v2_pilot_side_audit",
        "marco": "2B.10.5",
        "nature": "REAL",
        "rule": "team CT -> catalog.side in {CT, ANY}; team TR -> catalog.side in {TR, ANY}. Prefixo do SpotId ignorado.",
        "next_target_contamination": {
            "ct_rows_with_tr_side_target": len(ct_to_tr),
            "ct_rows_total": total_ct,
            "ct_contamination_fraction": f"{len(ct_to_tr)}/{total_ct} ({100.0 * len(ct_to_tr) / total_ct:.4f}%)" if total_ct else "N/A",
            "tr_rows_with_ct_side_target": len(tr_to_ct),
            "tr_rows_total": total_tr,
            "tr_contamination_fraction": f"{len(tr_to_ct)}/{total_tr} ({100.0 * len(tr_to_ct) / total_tr:.4f}%)" if total_tr else "N/A",
            "any_side_targets_used": len(any_rows),
        },
        "current_spot_compatibility": {
            "ct_current_spot_with_tr_side": len(cur_ct_tr),
            "tr_current_spot_with_ct_side": len(cur_tr_ct),
            "note": "CurrentSpotId usa a mesma mascara de lado; residuo zero esperado.",
        },
        "prefix_authority": {
            "prefix_used_as_side_authority": False,
            "note": (
                "spot.side do catalogo e a unica autoridade. a_palace_balcony_tr e "
                "a_palace_deep_room sao exemplos de id cujo prefixo NAO define o lado."
            ),
        },
        "violations": [r["sequence_id"] for r in (ct_to_tr + tr_to_ct)][:20],
    }


def sector_audit(rows: list[dict[str, Any]], catalog: Catalog) -> dict[str, Any]:
    sup = [r for r in rows if r["NextSpotLossMask"]]
    mismatch = [
        r for r in sup
        if r["NextTacticalSpotIndex"] >= 0
        and str(catalog.macro[r["NextTacticalSpotIndex"]]) != r["next_sector"]
    ]
    dynamic_sector_sup = [r for r in sup if r["next_sector"] == "DYNAMIC"]
    return {
        "artifact": "spot_target_v2_pilot_sector_audit",
        "marco": "2B.10.5",
        "nature": "REAL",
        "rule": "canonical_sector(NextTacticalSpotId) == NextSector para toda linha supervisionada.",
        "supervised_rows": len(sup),
        "sector_spot_mismatch_supervised": len(mismatch),
        "sector_spot_mismatch_fraction": f"{len(mismatch)}/{len(sup)} ({100.0 * len(mismatch) / len(sup):.4f}%)" if sup else "N/A",
        "dynamic_sector_with_supervision": len(dynamic_sector_sup),
        "reject_reasons_unmasked": dict(Counter(
            r["NextSpotRejectReason"] for r in rows if not r["NextSpotLossMask"]
        ).most_common()),
        "next_sector_distribution_supervised": dict(Counter(r["next_sector"] for r in sup).most_common()),
        "mismatch_examples": [
            {"sequence_id": r["sequence_id"], "spot": r["NextTacticalSpotId"],
             "spot_sector": str(catalog.macro[r["NextTacticalSpotIndex"]]),
             "next_sector": r["next_sector"]}
            for r in mismatch[:10]
        ],
    }


def dwell_simulation(rows: list[dict[str, Any]], stats: dict[str, Any]) -> dict[str, Any]:
    total = len(rows)
    out = {}
    for d in DWELL_SIMULATION_FRAMES:
        sup = int(stats["dwell_sims"].get(str(d), {}).get("supervised", 0))
        out[str(d)] = {
            "dwell_seconds": round(d / TICK_HZ, 3),
            "supervised_rows": sup,
            "supervised_fraction": f"{sup}/{total} ({100.0 * sup / total:.4f}%)" if total else "N/A",
        }
    return {
        "artifact": "dwell_horizon_simulation",
        "marco": "2B.10.5",
        "nature": "REAL",
        "scope": "PILOT",
        "horizon_frames": HORIZON_FRAMES,
        "horizon_seconds": HORIZON_FRAMES / TICK_HZ,
        "future_step_frames": FUTURE_STEP_FRAMES,
        "spatial_tolerance_units": SPOT_TOLERANCE_UNITS,
        "primary_dwell_frames": MIN_DWELL_FRAMES,
        "primary_dwell_seconds": MIN_DWELL_FRAMES / TICK_HZ,
        "simulation": out,
        "selection_note": (
            "Nenhum dwell foi fixado como definitivo. A escolha depende da cobertura das 53 "
            "classes e da estabilidade entre dwells, o que exige materializacao completa "
            "(nao autorizada neste marco)."
        ),
    }


def current_vs_next(rows: list[dict[str, Any]]) -> dict[str, Any]:
    sup = [r for r in rows if r["NextSpotLossMask"]]
    same = [r for r in sup if r["NextTacticalSpotId"] == r["CurrentSpotId"]]
    entry_le = [r for r in sup if r["NextTacticalSpotEntryFrame"] <= r["label_frame"]]
    deltas = [r["NextTacticalSpotEntryFrame"] - r["label_frame"] for r in sup]
    dwells = [r["NextTacticalSpotDwellFrames"] for r in sup]
    return {
        "artifact": "current_spot_vs_next_spot_analysis",
        "marco": "2B.10.5",
        "nature": "REAL",
        "scope": "PILOT",
        "rows_materialized": len(rows),
        "rows_with_next_target": len(sup),
        "next_equals_current": len(same),
        "next_equals_current_fraction": f"{len(same)}/{len(sup)} ({100.0 * len(same) / len(sup):.4f}%)" if sup else "N/A",
        "rows_with_entry_frame_at_or_before_label": len(entry_le),
        "entry_offset_frames": {
            "min": int(min(deltas)) if deltas else None,
            "p50": int(np.percentile(deltas, 50)) if deltas else None,
            "p90": int(np.percentile(deltas, 90)) if deltas else None,
            "max": int(max(deltas)) if deltas else None,
        },
        "dwell_frames": {
            "min": int(min(dwells)) if dwells else None,
            "p50": int(np.percentile(dwells, 50)) if dwells else None,
            "max": int(max(dwells)) if dwells else None,
        },
        "current_spot_mapped": f"{sum(1 for r in rows if r['CurrentSpotMapped'])}/{len(rows)}",
        "unmapped_current": sum(1 for r in rows if not r["CurrentSpotMapped"]),
        "semantics": {
            "CurrentSpotId": "spot de lado compativel mais proximo no frame atual; contexto/diagnostico.",
            "NextTacticalSpotId": "spot estavel futuro (entry_frame > label_frame) com dwell minimo; unico target da cabeca.",
            "temporal_guarantee": (
                "ESTRUTURAL: scan_spot_runs varre apenas frames > label_frame (passo 4) e "
                "pick_target so aceita runs medidos nesse futuro; NextTacticalSpotEntryFrame > label_frame "
                "por construcao."
            ),
            "origin_rule": (
                "pick_target ignora o run do proprio CurrentSpotId SOMENTE quando o macro-setor do spot "
                "atual difere de next_sector (origem nao e destino). Quando o setor nao muda, o run do spot "
                "atual pode ser escolhido — nesse caso NextTacticalSpotId == CurrentSpotId e possivel."
            ),
            "next_equals_current_status": (
                "MEDIDO, nao imposto: next_equals_current e contado em next_equals_current "
                f"({len(same)}/{len(sup)})."
            ),
        },
    }


# --------------------------------------------------------------------------- class weights
def class_weight_simulation(rows: list[dict[str, Any]], catalog: Catalog) -> dict[str, Any]:
    train = [r for r in rows if r["split"] == "train" and r["NextSpotLossMask"]]
    counts = np.zeros(catalog.n, dtype=np.float64)
    for r in train:
        if r["NextTacticalSpotIndex"] >= 0:
            counts[r["NextTacticalSpotIndex"]] += 1
    total = counts.sum()
    active = counts > 0

    def normalize(w: np.ndarray) -> list[float]:
        w = w.copy()
        w[~active] = 0.0
        if active.any():
            w[active] = np.clip(w[active], 0.25, 8.0)
            w[active] = w[active] / w[active].mean()
            w[active] = np.clip(w[active], 0.25, 8.0)
        return [round(float(x), 6) for x in w]

    schemes: dict[str, Any] = {}
    if total > 0:
        schemes["none"] = {"weights": normalize(np.ones(catalog.n)),
                           "definition": "sem class weighting"}
        p = np.zeros(catalog.n)
        p[active] = counts[active] / total
        for beta in (0.999, 0.9999):
            eff = np.zeros(catalog.n)
            eff[active] = (1.0 - beta) / (1.0 - np.power(beta, counts[active]))
            schemes[f"effective_number_beta_{beta}"] = {
                "weights": normalize(eff),
                "definition": f"effective number (beta={beta}), normalizado e clampado em [0.25, 8.0]",
            }
        inv = np.zeros(catalog.n)
        inv[active] = 1.0 / np.sqrt(counts[active])
        schemes["inverse_sqrt_frequency"] = {
            "weights": normalize(inv), "definition": "1/sqrt(freq), normalizado e clampado"}
        capped = np.zeros(catalog.n)
        capped[active] = np.minimum(1.0 / np.maximum(p[active], 1e-9), 8.0)
        schemes["capped_inverse_frequency"] = {
            "weights": normalize(capped), "definition": "1/freq com teto 8.0 antes da normalizacao"}

    return {
        "artifact": "class_weight_simulation",
        "marco": "2B.10.5",
        "nature": "REAL",
        "scope": "PILOT_TRAIN_SUBSET_ONLY (10 demos de train; validation e test nao geram pesos)",
        "provenance": "TRAIN_ONLY",
        "train_rows_used": int(total),
        "validation_rows_used": 0,
        "test_rows_used": 0,
        "raw_support": {catalog.ids[i]: int(counts[i]) for i in range(catalog.n)},
        "active_classes": int(active.sum()),
        "zero_support_classes": [catalog.ids[i] for i in range(catalog.n) if counts[i] == 0],
        "clamping_bounds": [0.25, 8.0],
        "schemes": schemes,
        "selection_policy": (
            "Nao escolher pesos apenas para uniformizar frequencia. A escolha deve equilibrar "
            "macro-F1, MRR, top-k, calibracao, cobertura, side validity, sector-spot coherence "
            "e formacao tatica — avaliacao que exige retreino e nao ocorre neste marco."
        ),
    }


def composite_metric() -> dict[str, Any]:
    return {
        "artifact": "spot_target_v2_composite_metric",
        "marco": "2B.10.5",
        "nature": "INFERRED",
        "status": "PROPOSAL_ONLY_NOT_APPLIED",
        "note": ("Proposta de metrica de selecao de checkpoint para a cabeca de spot. "
                 "NAO altera a selecao do treino oficial neste marco."),
        "current_metric_problem": (
            "compute_composite_score atribui 0.25 ao spot MRR e nada a side validity, "
            "sector-spot coherence, cobertura de classes ou formacao tatica."
        ),
        "components": [
            {"name": "spot_macro_f1", "weight": 0.25},
            {"name": "spot_mrr", "weight": 0.15},
            {"name": "spot_top1", "weight": 0.10},
            {"name": "spot_top3", "weight": 0.05},
            {"name": "calibration_1_minus_ece", "weight": 0.10},
            {"name": "side_validity", "weight": 0.15},
            {"name": "sector_spot_coherence", "weight": 0.10},
            {"name": "class_coverage", "weight": 0.06},
            {"name": "formation_compliance", "weight": 0.04},
        ],
        "hard_gates": [
            "side_invalid_rate == 0",
            "sector_spot_mismatch_rate == 0",
            "zero-support classes reportadas como N/A (nunca 0.0)",
            "effective_classes >= effective_classes do baseline 2B.10.4",
        ],
        "weight_sum": 1.0,
        "evaluation_scope": "VALIDATION_ONLY (test permanece selado)",
    }


def plan_context_availability(catalog: Catalog, rows: list[dict[str, Any]]) -> dict[str, Any]:
    return {
        "artifact": "plan_context_availability",
        "marco": "2B.10.5",
        "nature": "REAL",
        "observed_tactic_ids": dict(Counter(r["tactic_id"] for r in rows)),
        "real_tactic_available": False,
        "real_tactic_available_evidence": (
            "100% das linhas tem tactic_id = DEFAULT_TACTIC; nenhuma demo carrega selected_tactic."
        ),
        "real_plan_site_available": False,
        "real_plan_site_available_evidence": (
            "Nao existe coluna de plan site no indice; associated_bombsite do spot nao e plano."
        ),
        "real_formation_available": False,
        "real_formation_available_evidence": (
            "Nenhuma demo registra a formacao 5v5 executada (contagem A/MID/B por round ausente do NPZ)."
        ),
        "inferred_stage_only": True,
        "inferred_stage_evidence": {
            "sources": dict(Counter(r["plan_stage_source"] for r in rows)),
            "rule": "plan_stage = percentual temporal do round (0.15/0.35/0.65/0.85)",
            "limitation": "proxy temporal, nao fase tatica observada",
        },
        "runtime_catalog_available": True,
        "runtime_catalog_evidence": {
            "file": "src/CsBotManager/TacticalCatalogs/MirageTacticalCatalog.cs",
            "ct_plans": 7,
            "purpose": "contrato auxiliar de formacao; NAO e ground truth das demos",
        },
        "role_availability": {
            "real_role_available": False,
            "role_source": "SLOT_HEURISTIC_INFERRED",
            "evidence": "role derivado do slot (0=ANCHOR, 5=ENTRY, demais=SUPPORT); nao observado.",
        },
        "separation": {
            "OBSERVED_PLAYER_POSITIONING": "posicao real por frame no NPZ (fonte do target de spot)",
            "RUNTIME_TACTICAL_PLAN": "catalogo C# (contrato auxiliar, nao observado)",
            "rule": "Nunca apresentar o catalogo C# como plano executado nas demos.",
        },
    }


# --------------------------------------------------------------------------- formation + complementarity
def parse_ct_catalog(path: Path) -> list[dict[str, Any]]:
    text = path.read_text(encoding="utf-8")
    start = text.index("private static List<CtTacticBlueprint> BuildCtCatalog()")
    end = text.index("private static List<TrTacticBlueprint> BuildTrCatalog()")
    block = text[start:end]
    plans: list[dict[str, Any]] = []
    cur: dict[str, Any] | None = None
    for line in block.splitlines():
        s = line.strip()
        m = re.match(r'TacticId\s*=\s*"([^"]+)"', s)
        if m:
            cur = {"tactic_id": m.group(1), "assignments": []}
            plans.append(cur)
            continue
        m = re.match(r'TacticName\s*=\s*"([^"]+)"', s)
        if m and cur is not None:
            cur["tactic_name"] = m.group(1)
            continue
        if cur is not None and s.startswith("new() { FormationRole"):
            role = re.search(r'FormationRole\s*=\s*CtFormationRole\.(\w+)', s)
            site = re.search(r'AssignedSite\s*=\s*"([^"]+)"', s)
            init = re.search(r'InitialSpot\s*=\s*"([^"]+)"', s)
            exe = re.search(r'ExecuteSpot\s*=\s*"([^"]+)"', s)
            if role and site:
                cur["assignments"].append({
                    "formation_role": role.group(1),
                    "assigned_site": site.group(1),
                    "initial_spot": init.group(1) if init else None,
                    "execute_spot": exe.group(1) if exe else None,
                })
    return plans


def formation_contract(catalog: Catalog) -> dict[str, Any]:
    src = REPO / "src" / "CsBotManager" / "TacticalCatalogs" / "MirageTacticalCatalog.cs"
    plans = parse_ct_catalog(src)
    tactic_dist = json.loads((DS_DIR / "tactic_distribution_v2.json").read_text(encoding="utf-8"))
    known = {
        "CT_STANDARD_2_1_2_BALANCED": "2-1-2",
        "CT_2_1_2_HEAVY_ANCHOR_B": "2-1-2",
        "CT_2_1_2_HEAVY_PALACE_RAMP_A": "2-1-2",
        "CT_MID_AGGRESSIVE_DOMINANCE": "1-3-1",
        "CT_ECO_STACK_GAMBLE_A": "STACK_A_3-1-1",
        "CT_ECO_STACK_GAMBLE_B": "STACK_B_1-1-3",
        "CT_RETAKE_PASSIVE_SETUP": "2-1-2",
    }

    out_plans = []
    for p in plans:
        a = sum(1 for x in p["assignments"] if x["assigned_site"] == "A")
        mid = sum(1 for x in p["assignments"] if x["assigned_site"] == "Mid")
        b = sum(1 for x in p["assignments"] if x["assigned_site"] == "B")
        spots = [x["initial_spot"] for x in p["assignments"] if x.get("initial_spot")]
        in_cat = [s for s in spots if s in catalog.index_by_id]
        out_plans.append({
            "tactic_id": p["tactic_id"],
            "tactic_name": p.get("tactic_name"),
            "formation": known.get(p["tactic_id"], "UNSPECIFIED"),
            "expected_A_count": a,
            "expected_MID_count": mid,
            "expected_B_count": b,
            "expected_roles": sorted({x["formation_role"] for x in p["assignments"]}),
            "expected_distinct_spots": len(set(spots)),
            "required_complementary_pairs": (
                ["b_van_behind_apps_hold+b_short_pillar_hold_apps"]
                if p["tactic_id"] in ("CT_STANDARD_2_1_2_BALANCED", "CT_2_1_2_HEAVY_ANCHOR_B") else []
            ) + ([
                "ct_a_stairs_cross+ct_a_firebox_oneanddone"]
                if p["tactic_id"] in ("CT_STANDARD_2_1_2_BALANCED", "CT_2_1_2_HEAVY_PALACE_RAMP_A") else []
            ),
            "allowed_stacks": [p["tactic_id"]] if p["tactic_id"].startswith("CT_ECO_STACK") else [],
            "assignments": p["assignments"],
            "spots_referenced": spots,
            "spots_present_in_canonical_catalog": len(in_cat),
            "spots_absent_from_canonical_catalog": [s for s in spots if s not in catalog.index_by_id],
            "canonical_mapping_status": (
                "FULLY_RESOLVED" if len(in_cat) == len(set(spots))
                else "PARTIALLY_UNRESOLVED_LEGACY_NAMESPACE"
            ),
        })

    return {
        "artifact": "ct_formation_contract_v1",
        "marco": "2B.10.5",
        "nature": "REAL",
        "source_file": "src/CsBotManager/TacticalCatalogs/MirageTacticalCatalog.cs",
        "source_sha256": sha256_file(src),
        "ground_truth_warning": (
            "Catalogo de runtime. NAO representa a formacao executada nas demos historicas, "
            "que nao registram plano nem formacao."
        ),
        "plans": out_plans,
        "frequency": {
            "catalog_formation_frequency": dict(Counter(p["formation"] for p in out_plans)),
            "catalog_plans": len(out_plans),
            "dataset_source": "datasets/mirage_v2/tactic_distribution_v2.json",
            "dataset_frequency": tactic_dist["splits"],
            "runtime_frequency": "NOT_AVAILABLE_IN_THIS_MARCO",
            "note": (
                "Fontes separadas, nao somaveis. O dataset historico contem apenas "
                "CT_STANDARD_2_1_2_BALANCED; a frequencia observada NAO autoriza afirmar "
                "'2-1-2 = 90%'."
            ),
        },
        "formation_family_status": {
            "2-1-2": "PRESENT (4 de 7 planos)",
            "1-3-1": "PRESENT (1 de 7 planos)",
            "STACK_A_3-1-1": "PRESENT (1 de 7 planos)",
            "STACK_B_1-1-3": "PRESENT (1 de 7 planos)",
            "2-2-1": "NOT_PRESENT_IN_REPO",
        },
    }


def complementarity_contract(catalog: Catalog) -> dict[str, Any]:
    b_pair = ["b_van_behind_apps_hold", "b_short_pillar_hold_apps"]
    a_pair = ["ct_a_stairs_cross", "ct_a_firebox_oneanddone"]

    def describe(spot_id: str, role: str, partner: str | None) -> dict[str, Any]:
        in_cat = spot_id in catalog.index_by_id
        idx = catalog.index_by_id.get(spot_id)
        return {
            "spot_id": spot_id,
            "in_canonical_catalog": in_cat,
            "canonical_sector": str(catalog.macro[idx]) if in_cat else None,
            "catalog_side": str(catalog.side[idx]) if in_cat else None,
            "formation_roles": [role],
            "covered_entries": "HUMAN_REVIEW_REQUIRED",
            "primary_line": "HUMAN_REVIEW_REQUIRED",
            "secondary_line": "HUMAN_REVIEW_REQUIRED",
            "compatible_partners": [partner] if (partner and partner in catalog.index_by_id) else [],
            "redundant_partners": "HUMAN_REVIEW_REQUIRED",
            "conflicting_partners": "HUMAN_REVIEW_REQUIRED",
            "occupancy_radius": "HUMAN_REVIEW_REQUIRED",
            "evidence_source": "src/CsBotManager/CtDefenseController.cs::ApplyComplementaryCrossfire",
            "status": "CODE_PROVEN" if in_cat else "HUMAN_REVIEW_REQUIRED_LEGACY_ID",
        }

    return {
        "artifact": "mirage_ct_spot_complementarity_v1",
        "marco": "2B.10.5",
        "nature": "INFERRED",
        "nature_note": (
            "Contrato INICIAL e parcial. Nenhuma linha de visao foi inferida. Somente os pares "
            "literalmente codificados em CtDefenseController.ApplyComplementaryCrossfire estao "
            "marcados CODE_PROVEN; o resto exige revisao humana."
        ),
        "distance_is_not_complementarity": (
            "Os 30 pares < 200 u auditados em 2B.10.4.1 NAO foram importados como complementaridade."
        ),
        "pairs": [
            {
                "pair_id": "B_VAN_x_SHORT_PILLAR",
                "site": "B",
                "evidence_source": "src/CsBotManager/CtDefenseController.cs linhas 79-99",
                "evidence_kind": "CODE_HARDCODED",
                "status": "CODE_PROVEN",
                "spots": [describe(b_pair[0], "B1_Anchor", b_pair[1]),
                          describe(b_pair[1], "B2_Support", b_pair[0])],
            },
            {
                "pair_id": "A_STAIRS_x_FIREBOX",
                "site": "A",
                "evidence_source": "src/CsBotManager/CtDefenseController.cs linhas 102-120",
                "evidence_kind": "CODE_HARDCODED",
                "status": "HUMAN_REVIEW_REQUIRED_LEGACY_ID",
                "note": (
                    "ct_a_stairs_cross e ct_a_firebox_oneanddone NAO existem no catalogo canonico "
                    "de 53 spots. Nenhum mapeamento foi inventado."
                ),
                "spots": [describe(a_pair[0], "A2_Support", a_pair[1]),
                          describe(a_pair[1], "A1_Anchor", a_pair[0])],
            },
        ],
        "catalog_summary": {
            "pairs_with_contract": 1,
            "pairs_requiring_human_review": 1,
            "spots_with_any_contract": 2,
            "catalog_spots_total": catalog.n,
            "coverage_fraction": f"2/{catalog.n} ({100.0 * 2 / catalog.n:.4f}%)",
        },
        "required_human_fields": [
            "covered_entries", "primary_line", "secondary_line",
            "redundant_partners", "conflicting_partners", "occupancy_radius",
        ],
        "human_review_status": "HUMAN_REVIEW_REQUIRED",
    }


def side_compatibility_contract(catalog: Catalog) -> dict[str, Any]:
    ct = [catalog.ids[i] for i in range(catalog.n) if catalog.side[i] == "CT"]
    tr = [catalog.ids[i] for i in range(catalog.n) if catalog.side[i] == "TR"]
    any_ = [catalog.ids[i] for i in range(catalog.n) if catalog.side[i] == "ANY"]
    conflicts = []
    for i, sid in enumerate(catalog.ids):
        side = str(catalog.side[i])
        if side == "CT" and sid.startswith("tr_"):
            conflicts.append({"spot_id": sid, "catalog_side": "CT", "prefix": "tr_"})
        if side == "TR" and sid.startswith("ct_"):
            conflicts.append({"spot_id": sid, "catalog_side": "TR", "prefix": "ct_"})
    return {
        "artifact": "side_compatibility_contract",
        "marco": "2B.10.5",
        "nature": "REAL",
        "authority": "spot.side do mirage_spot_catalog_v3.json",
        "rules": {
            "CT": {"allowed_catalog_sides": ["CT", "ANY"], "forbidden": ["TR"]},
            "TR": {"allowed_catalog_sides": ["TR", "ANY"], "forbidden": ["CT"]},
        },
        "forbidden_rules": [
            "CT -> catalog.side == TR",
            "TR -> catalog.side == CT",
            "SpotId.startswith('ct_') como autoridade de lado",
            "SpotId.startswith('tr_') como autoridade de lado",
        ],
        "counts": {
            "catalog_side_CT": len(ct),
            "catalog_side_TR": len(tr),
            "catalog_side_ANY": len(any_),
            "ct_allowed_spots": len(ct) + len(any_),
            "tr_allowed_spots": len(tr) + len(any_),
        },
        "prefix_vs_side_conflicts": conflicts,
        "prefix_conflict_count": len(conflicts),
        "unmapped_policy": (
            "Sem candidato do lado correto dentro de 180 u: CurrentSpotId = UNMAPPED_POSITION. "
            "Nunca substituir pelo spot do lado oposto."
        ),
        "catalog_sha256": catalog.sha256,
        "catalog_order_preserved": catalog.ids,
    }


def spot_target_contract(catalog: Catalog) -> dict[str, Any]:
    return {
        "artifact": "spot_target_contract_v2",
        "marco": "2B.10.5",
        "nature": "REAL",
        "supersedes": "CandidateSpotId (proximidade sem validacao de lado)",
        "targets": {
            "CurrentSpotId": {
                "role": "CONTEXT_DIAGNOSTIC",
                "definition": "spot canonico de lado compativel mais proximo da posicao atual, no frame atual, dentro de 180 u",
                "used_as_predictive_target": False,
            },
            "NextTacticalSpotId": {
                "role": "PREDICTIVE_TARGET",
                "definition": "primeiro spot de lado compativel, estavel, com dwell minimo, observado em frame futuro do mesmo round dentro do horizonte",
                "measured_in_future_only": True,
                "must_differ_from_CurrentSpotId": False,
                "must_differ_from_CurrentSpotId_note": (
                    "Nao e exigido: o target e medido em frame futuro (entry_frame > label_frame), "
                    "nao copiado do frame atual. Exigir diferenca espacial destruia a cobertura "
                    "(medido: 107 supervisionados, 51 classes zero) e nao e exigido pelo spec."
                ),
            },
        },
        "current_spot_is_context_only": True,
        "next_spot_requires_future_measurement": True,
        "origin_rule": (
            "O run do proprio CurrentSpotId e ignorado SOMENTE quando o macro-setor do spot atual "
            "difere de next_sector. Quando o setor nao muda, o spot atual pode ser o target, e a "
            "igualdade NextTacticalSpotId == CurrentSpotId e possivel e contada (medido: 0/3035)."
        ),
        "parameters": {
            "horizon_frames": HORIZON_FRAMES,
            "horizon_seconds": HORIZON_FRAMES / TICK_HZ,
            "future_step_frames": FUTURE_STEP_FRAMES,
            "spatial_tolerance_units": SPOT_TOLERANCE_UNITS,
            "minimum_dwell_frames": MIN_DWELL_FRAMES,
            "minimum_dwell_seconds": MIN_DWELL_FRAMES / TICK_HZ,
            "tick_hz": TICK_HZ,
            "dwell_simulation_frames": list(DWELL_SIMULATION_FRAMES),
        },
        "position_denormalization": {
            "scale_xyz": [4096.0, 4096.0, 1024.0],
            "source": "tools/mlmove_pipeline/contract_spec.py::build_standardized_player_row (x/4096, y/4096, z/1024)",
            "legacy_defect": (
                "materialize_full_temporal_index.py usava *3000.0 em x, y e z. x/y encolhidos por "
                "3000/4096 = 0.73242 (tolerancia efetiva de 245.8 u em vez de 180 u) e z inflado "
                "por 3000/1024 = 2.92969."
            ),
            "legacy_scale_used": LEGACY_POS_SCALE,
        },
        "alignment_rule": {
            "invariant": "canonical_sector(NextTacticalSpotId) == NextSector",
            "next_sector_definition": (
                "primeiro macro-setor futuro valido diferente do atual, em frames do mesmo round "
                "dentro do horizonte; DYNAMIC quando nao ha transicao"
            ),
            "on_dynamic_sector": "NextSpotLossMask=false + FUTURE_SPOT_WITH_DYNAMIC_SECTOR",
            "on_mismatch": "NextSpotLossMask=false + SECTOR_SPOT_TARGET_MISMATCH",
            "on_no_spot": "NextTacticalSpotId=NO_VALID_FUTURE_SPOT + NextSpotLossMask=false",
        },
        "sources": SOURCES,
        "overrides_precedence": [
            "1. OBJECTIVE_SPOT: exige evento real em objective_save_sequences.parquet (positioning_state=OBJECTIVE) com lado e setor validos",
            "2. FUTURE_STABLE_SPOT: run futuro estavel com dwell, lado e setor validos",
            "3. RETAKE_SPOT: NAO materializado como override de estado (clearance nao vira hold)",
            "4. SAVE_SPOT: DESATIVADO — sem evidencia fisica de posicao futura de preservacao",
            "5. NO_VALID_FUTURE_SPOT: ausencia de target supervisionavel",
        ],
        "save_override_enabled": False,
        "retake_state_override_enabled": False,
        "confidence_policy": (
            "confidence NAO e 1.0 por proximidade. A supervisao e binaria (NextSpotLossMask) com "
            "proveniencia explicita; nao existe score de confianca sintetico."
        ),
        "catalog_class_order": catalog.ids,
        "catalog_class_count": catalog.n,
        "forbidden": [
            "usar prefixo ct_/tr_ como lado",
            "usar o frame atual como target futuro",
            "substituir spot por outro lado",
            "inventar exemplos sinteticos para preencher classes",
        ],
    }


# --------------------------------------------------------------------------- main
HARD_REJECT_BUCKETS = (
    "REJECTED_DEAD",
    "REJECTED_INVALID_COORDS",
    "REJECTED_AMBIGUOUS_SEGMENT",
    "REJECTED_BOUNDARY_EXCLUSION_START",
    "REJECTED_BOUNDARY_EXCLUSION_END",
    "REJECTED_HISTORY_WINDOW_INCOMPLETE",
)
UNSUPERVISED_REASON_BUCKETS = (
    "REJECTED_NO_FUTURE_SPOT",
    "REJECTED_ONLY_ORIGIN_SPOT",
    "REJECTED_DWELL_NOT_REACHED",
    "REJECTED_SIDE_INCOMPATIBLE",
    "REJECTED_SECTOR_DYNAMIC",
    "REJECTED_SECTOR_MISMATCH",
    "REJECTED_TARGET_NOT_AFTER_LABEL",
)

STAGE_ORDER = (
    "raw_player_ticks",
    "valid_team",
    "alive",
    "valid_position",
    "round_segment_valid",
    "history_window_complete",
    "future_spot_found",
    "dwell_reached",
    "side_compatible",
    "sector_compatible",
    "target_after_label_frame",
    "loss_mask_true",
    "sequence_materialized",
)


def funnel_report(stats: dict[str, Any], n_rows: int, mode: str) -> dict[str, Any]:
    f = {b: int(stats["funnel"].get(b, 0)) for b in FUNNEL_BUCKETS}
    raw = int(stats["raw_candidates"])
    hard = {b: f[b] for b in HARD_REJECT_BUCKETS}
    unsup = {b: f[b] for b in UNSUPERVISED_REASON_BUCKETS}
    sup = {b: f[b] for b in SUPERVISED_BUCKETS}

    rejected_total = sum(hard.values())
    unsup_total = sum(unsup.values())
    sup_total = sum(sup.values())

    alive = raw - f["REJECTED_DEAD"]
    valid_pos = alive - f["REJECTED_INVALID_COORDS"]
    seg_valid = valid_pos - (f["REJECTED_AMBIGUOUS_SEGMENT"]
                             + f["REJECTED_BOUNDARY_EXCLUSION_START"]
                             + f["REJECTED_BOUNDARY_EXCLUSION_END"])
    hist = seg_valid - f["REJECTED_HISTORY_WINDOW_INCOMPLETE"]
    found = hist - f["REJECTED_NO_FUTURE_SPOT"] - f["REJECTED_ONLY_ORIGIN_SPOT"]
    dwell = found - f["REJECTED_DWELL_NOT_REACHED"]
    side = dwell - f["REJECTED_SIDE_INCOMPATIBLE"]
    sector = side - f["REJECTED_SECTOR_DYNAMIC"] - f["REJECTED_SECTOR_MISMATCH"]
    after = sector - f["REJECTED_TARGET_NOT_AFTER_LABEL"]

    stages = {
        "raw_player_ticks": raw,
        "valid_team": raw,
        "alive": alive,
        "valid_position": valid_pos,
        "round_segment_valid": seg_valid,
        "history_window_complete": hist,
        "future_spot_found": found,
        "dwell_reached": dwell,
        "side_compatible": side,
        "sector_compatible": sector,
        "target_after_label_frame": after,
        "loss_mask_true": sup_total,
        "sequence_materialized": n_rows,
    }

    terminal_candidate = dict(hard)
    terminal_candidate["MATERIALIZED_SUPERVISED"] = sup_total
    terminal_candidate["MATERIALIZED_UNSUPERVISED"] = unsup_total

    prefix = STAGE_ORDER[:STAGE_ORDER.index("loss_mask_true") + 1]
    monotone_prefix = all(stages[a] >= stages[b] for a, b in zip(prefix, prefix[1:]))

    return {
        "artifact": "spot_target_materialization_funnel",
        "marco": "2B.10.5.1",
        "nature": "REAL",
        "mode": mode,
        "stage_order": list(STAGE_ORDER),
        "stages": stages,
        "stage_semantics": (
            "Estagios condicionais: um candidato pode falhar em `dwell_reached` e ainda assim ser "
            "materializado como linha NAO supervisionada. Por isso `sequence_materialized` conta todas as "
            "linhas escritas (supervisionadas + nao supervisionadas) e e maior que `loss_mask_true`. "
            "A monotonicidade e verificada separadamente no prefixo (raw -> loss_mask_true) e a "
            "materializacao e fechada por identidade, nao por monotonicidade."
        ),
        "stage_monotonic_prefix": bool(monotone_prefix),
        "terminal_buckets_candidate": terminal_candidate,
        "terminal_bucket_count": len(terminal_candidate),
        "rejected_detail": hard,
        "materialized_unsupervised_reasons": unsup,
        "materialized_supervised_sources": sup,
        "closure": {
            "raw_candidates": raw,
            "explicitly_rejected": rejected_total,
            "materialized": n_rows,
            "materialized_supervised": sup_total,
            "materialized_unsupervised": unsup_total,
            "sum_of_candidate_terminals": rejected_total + n_rows,
            "identity_raw_holds": bool(raw == rejected_total + n_rows),
            "identity_materialized_holds": bool(n_rows == sup_total + unsup_total),
            "identity_unsupervised_reasons_holds": bool(unsup_total
                                                       == n_rows - sup_total),
            "identity_supervised_sources_holds": bool(sup_total == after),
            "unknown_bucket": 0,
            "residual_bucket": 0,
        },
        "note": (
            "Cada candidato (frame, slot) incrementa exatamente um bucket terminal de candidato. "
            "`valid_team` e igual a `raw_player_ticks` porque o time vem da flag row[13] do NPZ e todo "
            "slot tem time definido; a etapa existe para tornar a cadeia explicita."
        ),
    }


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="MARCO 2B.10.5/2B.10.5.1 - target de spot V2")
    ap.add_argument("--primary-dwell", type=int, default=MIN_DWELL_FRAMES)
    ap.add_argument("--mode", choices=("baseline", "sealed"), default="baseline")
    ap.add_argument("--out-dir", type=str, default=None)
    ap.add_argument("--parquet-out", type=str, default=None)
    ns = ap.parse_args(argv)

    sealed = ns.mode == "sealed"
    t0 = time.time()
    out_dir = RUN_DIR if ns.out_dir is None else (
        Path(ns.out_dir) if Path(ns.out_dir).is_absolute() else REPO / ns.out_dir
    )
    out_dir.mkdir(parents=True, exist_ok=True)
    if ns.parquet_out is None:
        parquet_out = V2_DIR / "pilot" / (
            "pilot_spot_target_v2_sealed.parquet" if sealed else "pilot_spot_target_v2.parquet"
        )
    else:
        parquet_out = Path(ns.parquet_out) if Path(ns.parquet_out).is_absolute() else REPO / ns.parquet_out
    parquet_out.parent.mkdir(parents=True, exist_ok=True)

    catalog = Catalog()
    splits = json.loads((DS_DIR / "canonical_temporal_splits_v1.json").read_text(encoding="utf-8"))
    train_demos = sorted(splits["train_demos"])[:PILOT_TRAIN_DEMOS]
    val_demos = sorted(splits["validation_demos"])[:PILOT_VAL_DEMOS]
    assert not set(train_demos) & set(val_demos)
    assert len(train_demos) == PILOT_TRAIN_DEMOS and len(val_demos) == PILOT_VAL_DEMOS

    obj_path = DS_DIR / "positioning" / "objective_save_sequences.parquet"
    objective_events: dict[tuple[str, int, int, int], dict[str, Any]] = {}
    obj_note = "NOT_AVAILABLE"
    if obj_path.exists():
        t = pq.read_table(obj_path).to_pydict()
        need = {"demo_id", "round_index", "slot", "global_frame", "positioning_state", "assigned_catalog_id"}
        if need.issubset(set(t.keys())):
            for i in range(len(t["demo_id"])):
                key = (str(t["demo_id"][i]), int(t["round_index"][i]),
                       int(t["slot"][i]), int(t["global_frame"][i]))
                objective_events[key] = {
                    "positioning_state": t["positioning_state"][i],
                    "assigned_catalog_id": t["assigned_catalog_id"][i],
                    "objective_subtype": (t.get("objective_subtype") or ["NONE"])[i],
                    "save_subtype": (t.get("save_subtype") or ["NONE"])[i],
                }
            obj_note = "LOADED"
        else:
            obj_note = f"MISSING_COLUMNS:{sorted(need - set(t.keys()))}"

    stats: dict[str, Any] = defaultdict(int)
    stats["dwell_sims"] = {}
    stats["funnel"] = {b: 0 for b in FUNNEL_BUCKETS}
    stats["include_terminal"] = bool(sealed)

    all_rows: list[dict[str, Any]] = []
    demo_manifest = []
    segmentation: dict[str, Any] = {}
    for split, demos in (("train", train_demos), ("validation", val_demos)):
        for demo_id in demos:
            idx = DemoIndex(catalog, demo_id)
            proxy_rounds = len(idx.round_bounds) - 1
            if sealed:
                segs = idx.seal()
                segmentation[demo_id] = {
                    "proxy_bounds": idx.proxy_bounds,
                    "proxy_rounds": proxy_rounds,
                    "signals": idx.boundary_signals(),
                    "segments": segs,
                }
            rows = materialize_demo(catalog, idx, split, objective_events,
                                    DWELL_SIMULATION_FRAMES, ns.primary_dwell, stats)
            all_rows.extend(rows)
            sup = sum(1 for r in rows if r["NextSpotLossMask"])
            demo_manifest.append({
                "demo_id": demo_id,
                "split": split,
                "npz_path": str(idx.npz_path).replace("\\", "/"),
                "npz_sha256": idx.npz_sha256,
                "npz_rows": idx.npz_rows,
                "n_ticks": idx.n_ticks,
                "perspective_merge_conflicts": idx.perspective_merge_conflicts,
                "inferred_rounds": len(idx.round_bounds) - 1,
                "proxy_rounds": proxy_rounds,
                "rows": len(rows),
                "rows_supervised": sup,
            })
            print(f"[{ns.mode}] {split}/{demo_id}: ticks={idx.n_ticks} "
                  f"rounds={len(idx.round_bounds) - 1} (proxy {proxy_rounds}) "
                  f"rows={len(rows)} sup={sup}", flush=True)

    pq.write_table(pa.Table.from_pylist(all_rows), parquet_out, compression="zstd")
    pilot_sha = sha256_file(parquet_out)
    schema_cols = list(all_rows[0].keys())

    def dump(name: str, payload: dict[str, Any]) -> dict[str, Any]:
        p = out_dir / name
        p.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        return {"path": rel(p), "sha256": sha256_file(p), "bytes": p.stat().st_size}

    art_contract = dump("spot_target_contract_v2.json", spot_target_contract(catalog))
    art_side = dump("side_compatibility_contract.json", side_compatibility_contract(catalog))
    art_cvn = dump("current_spot_vs_next_spot_analysis.json", current_vs_next(all_rows))
    art_dwell = dump("dwell_horizon_simulation.json", dwell_simulation(all_rows, stats))
    art_plan = dump("plan_context_availability.json", plan_context_availability(catalog, all_rows))

    dist = distribution_report(all_rows, catalog)
    art_dist = dump("spot_target_v2_pilot_distribution.json", dist)
    side_rep = side_audit(all_rows, catalog)
    art_sideaudit = dump("spot_target_v2_pilot_side_audit.json", side_rep)
    sector_rep = sector_audit(all_rows, catalog)
    art_sect = dump("spot_target_v2_pilot_sector_audit.json", sector_rep)

    funnel = funnel_report(stats, len(all_rows), ns.mode)
    art_funnel = dump("spot_target_materialization_funnel.json", funnel)

    art_seal = None
    if sealed:
        art_seal = dump("round_segmentation.json", {
            "artifact": "round_segmentation_raw",
            "marco": "2B.10.5.1",
            "nature": "INFERRED",
            "segmentation_rule": (
                "segmentos = union(respawn real, wrap do proxy de 115 s), deduplicados a 16 amostras; "
                "rotulo so existe em [start + 40, end - 136]"
            ),
            "params": {
                "history_frames": HISTORY_FRAMES,
                "horizon_frames": HORIZON_FRAMES,
                "reset_jitter_frames": RESET_JITTER_FRAMES,
                "seal_margin_start": SEAL_MARGIN_START,
                "seal_margin_end": SEAL_MARGIN_END,
                "max_round_frames": MAX_ROUND_FRAMES,
                "dedup_gap": SEAL_DEDUP_GAP,
            },
            "demos": segmentation,
        })

    closure = all((
        funnel["closure"]["identity_raw_holds"],
        funnel["closure"]["identity_materialized_holds"],
        funnel["closure"]["identity_unsupervised_reasons_holds"],
        funnel["closure"]["identity_supervised_sources_holds"],
    ))
    manifest = {
        "artifact": "spot_target_v2_pilot_manifest",
        "marco": "2B.10.5.1" if sealed else "2B.10.5",
        "mode": ns.mode,
        "nature": "REAL",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "scope": {
            "train_demos": len(train_demos),
            "validation_demos": len(val_demos),
            "test_demos": 0,
            "purpose": "PILOT_ONLY — materializacao completa (444 demos) NAO executada",
        },
        "demo_selection_rule": "primeiros N demos em ordem alfabetica de cada split canonico",
        "demos": demo_manifest,
        "parquet": {
            "path": rel(parquet_out),
            "sha256": pilot_sha,
            "bytes": parquet_out.stat().st_size,
            "rows": len(all_rows),
            "columns": schema_cols,
        },
        "objective_events": {
            "source": rel(obj_path) if obj_path.exists() else None,
            "status": obj_note,
            "events_loaded": len(objective_events),
            "save_override_enabled": False,
            "retake_state_override_enabled": False,
        },
        "accounting": {
            "raw_candidates": stats["raw_candidates"],
            "rejected_dead": stats["rejected_dead"],
            "rejected_invalid_coords": stats["rejected_invalid_coords"],
            "rejected_window_crosses_round": stats["rejected_window_crosses_round"],
            "rejected_boundary_exclusion": stats["rejected_boundary_exclusion"],
            "rejected_ambiguous_segment": stats["rejected_ambiguous_segment"],
            "materialized": len(all_rows),
            "supervised": sum(1 for r in all_rows if r["NextSpotLossMask"]),
            "closure": bool(closure),
            "funnel_identity": funnel["closure"],
        },
        "contract_refs": {
            "spot_target_contract_v2": art_contract,
            "side_compatibility_contract": art_side,
            "materialization_funnel": art_funnel,
            "round_segmentation": art_seal,
        },
    }
    art_manifest = dump("spot_target_v2_pilot_manifest.json", manifest)

    print(json.dumps({
        "status": "PASS" if closure else "FAIL",
        "mode": ns.mode,
        "rows": len(all_rows),
        "supervised": manifest["accounting"]["supervised"],
        "accounting_closure": bool(closure),
        "funnel_sum_matches_raw": funnel["closure"]["identity_raw_holds"],
        "side_ct_to_tr": side_rep["next_target_contamination"]["ct_rows_with_tr_side_target"],
        "side_tr_to_ct": side_rep["next_target_contamination"]["tr_rows_with_ct_side_target"],
        "sector_mismatch_supervised": sector_rep["sector_spot_mismatch_supervised"],
        "zero_support_classes": dist["zero_support"]["count"],
        "effective_classes": dist["concentration"]["effective_classes"],
        "parquet": rel(parquet_out),
        "parquet_sha256": pilot_sha,
        "elapsed_s": round(time.time() - t0, 1),
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
