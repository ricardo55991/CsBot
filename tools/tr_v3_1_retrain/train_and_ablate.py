"""FASE H (Smoke + 3 Seeds), FASE F/G (Ablations C0-C6 + Weighting + Reparos Validation-Only) e FASE I (Selecao)."""

from __future__ import annotations

import hashlib
import json
import math
import sys
import time
from collections import defaultdict
from pathlib import Path
from typing import Any

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from . import (
    BASELINE_TR_THRESHOLDS_VAL,
    MARCO,
    REPO_ARTIFACT_DIR,
    REPO_ROOT,
    json_load,
    resolve_corpus_root,
    sha256_file,
    to_portable_path,
    utc_now_iso,
    write_json_atomic,
)
from .data_composition import SplitSourceStore, compute_controlled_sampling_probs
from .eval_and_replay import (
    check_phase_i_minimum_criteria,
    evaluate_tr_inference_bundle,
    run_pytorch_model_inference,
)

PHASE3A_DIR = REPO_ROOT / "tools" / "phase3a_training"
if str(PHASE3A_DIR) not in sys.path:
    sys.path.insert(0, str(PHASE3A_DIR))

import tr_confidence_calibration_core_2b1020 as CORE  # noqa: E402
import v3_common_2b108 as C  # noqa: E402
from positioning_model_v2 import PositioningTransformerV2RealTemporal  # noqa: E402

SEEDS = [42028, 42029, 42030]
MODEL_ARCHITECTURE_ID = "PositioningTransformerV2RealTemporal_in18_d192_L3_H6_ff768_seq32_spots53"


def compute_model_parameter_checksum(model: nn.Module) -> str:
    """Computa SHA-256 deterministico de todos os pesos float32 em CPU (FASE B/C)."""
    h = hashlib.sha256()
    for name, p in model.named_parameters():
        h.update(name.encode("utf-8"))
        arr = p.detach().to("cpu", dtype=torch.float32).contiguous().numpy()
        h.update(arr.tobytes())
    return h.hexdigest()


def compute_config_hash(cfg: dict[str, Any]) -> str:
    return hashlib.sha256(json.dumps(cfg, sort_keys=True, ensure_ascii=True).encode("utf-8")).hexdigest()


def compute_evaluation_code_sha256() -> str:
    h = hashlib.sha256()
    for rel in ("tools/tr_v3_1_retrain/eval_and_replay.py", "tools/tr_v3_1_retrain/train_and_ablate.py"):
        h.update(sha256_file(REPO_ROOT / rel).encode("utf-8"))
    return h.hexdigest()


def compute_mask_contract_sha256() -> str:
    h = hashlib.sha256()
    for rel in (
        "datasets/mirage_v2/contracts/mirage_spot_catalog_v3.json",
        "src/CsBotManager/PositioningTransformerContract.cs",
        "src/CsBotManager/PositioningTransformerV3Service.cs",
        "src/CsBotManager/OpeningRouteCanaryController.cs",
    ):
        p = REPO_ROOT / rel
        if p.exists():
            h.update(sha256_file(p).encode("utf-8"))
    return h.hexdigest()


def compute_dataset_manifest_sha256(art_dir: Path | None = None) -> str:
    ad = art_dir or REPO_ARTIFACT_DIR
    p = ad / "frozen_dataset_manifest.json"
    if p.exists():
        doc = json_load(p)
        if isinstance(doc.get("dataset_manifest_sha256"), str) and len(doc["dataset_manifest_sha256"]) == 64:
            return str(doc["dataset_manifest_sha256"])
        return sha256_file(p)
    return "UNFROZEN_MISSING"


class ValidationMetricsCache:
    """Cache de metricas indexado estritamente pela chave composta de 9 campos (FASE D)."""

    REQUIRED_FIELDS = (
        "candidate_id",
        "candidate_config_hash",
        "epoch",
        "seed",
        "checkpoint_sha256",
        "split",
        "dataset_manifest_sha256",
        "mask_contract_sha256",
        "evaluation_code_sha256",
    )

    def __init__(self, cache_dir: Path) -> None:
        self.cache_dir = Path(cache_dir)
        self.cache_dir.mkdir(parents=True, exist_ok=True)
        self.hits = 0
        self.misses = 0

    @classmethod
    def build_key(cls, identity: dict[str, Any]) -> tuple[str, dict[str, Any]]:
        canonical: dict[str, Any] = {}
        for k in cls.REQUIRED_FIELDS:
            if k not in identity or identity[k] is None or str(identity[k]) == "":
                raise ValueError(f"CACHE_KEY_MISSING_REQUIRED_FIELD: {k}")
            canonical[k] = identity[k]
        raw = json.dumps(canonical, sort_keys=True, ensure_ascii=True)
        return hashlib.sha256(raw.encode("utf-8")).hexdigest(), canonical

    def get(self, identity: dict[str, Any]) -> tuple[str, dict[str, Any] | None]:
        key_hash, canonical = self.build_key(identity)
        fp = self.cache_dir / f"{key_hash}.json"
        if not fp.exists():
            self.misses += 1
            return key_hash, None
        doc = json_load(fp)
        if doc.get("cache_key_sha256") != key_hash or doc.get("identity") != canonical:
            self.misses += 1
            return key_hash, None
        self.hits += 1
        return key_hash, doc.get("payload")

    def put(self, identity: dict[str, Any], payload: dict[str, Any]) -> str:
        key_hash, canonical = self.build_key(identity)
        fp = self.cache_dir / f"{key_hash}.json"
        write_json_atomic(
            fp,
            {
                "cache_key_sha256": key_hash,
                "identity": canonical,
                "payload": payload,
            },
        )
        return key_hash


def get_training_device() -> tuple[torch.device, dict[str, Any]]:
    try:
        import torch_directml

        dev = torch_directml.device()
        x = torch.randn((32, 32), device=dev)
        val = float((x @ x.T).sum().cpu().item())
        if not math.isfinite(val):
            raise RuntimeError("DirectML returned non-finite tensor")
        return dev, {
            "backend": "torch_directml",
            "device": str(dev),
            "device_name": torch_directml.device_name(0),
            "torch_version": torch.__version__,
            "amp": "PROHIBITED_ON_THIS_HOST",
            "dtype": "float32",
        }
    except Exception as exc:
        raise RuntimeError(f"POSITIONING_V3_TR_TRAINING_ENVIRONMENT_UNAVAILABLE: {exc}") from exc


def build_tr_model(seed: int) -> PositioningTransformerV2RealTemporal:
    torch.manual_seed(seed)
    np.random.seed(seed)
    return PositioningTransformerV2RealTemporal(
        input_dim=C.INPUT_DIM,
        hidden_dim=192,
        num_layers=3,
        num_heads=6,
        feedforward_dim=768,
        dropout=0.10,
        seq_len=C.SEQ_LEN,
        num_spots=C.NUM_SPOTS,
        supervised_spot_mask=torch.ones(C.NUM_SPOTS, dtype=torch.float32),
    )


def compute_tr_train_only_class_weights(store: SplitSourceStore) -> dict[str, Any]:
    """Deriva pesos exclusivamente do split train (zero acesso a val/test; suporte 0 -> peso 0)."""
    # Combinacao ponderada de train internal_old_tr + train pro_tr
    sp_cnt = np.zeros(53, dtype=np.float64)
    sec_cnt = np.zeros(5, dtype=np.float64)
    st_cnt = np.zeros(7, dtype=np.float64)

    for arr, frac_w in ((store.int_data, 0.5), (store.pro_data, 0.5)):
        sm = arr["spot_mask"].astype(bool)
        if sm.any():
            c_sp = np.bincount(arr["spot"][sm].astype(np.int64), minlength=53).astype(np.float64)
            sp_cnt += frac_w * (c_sp / max(1.0, c_sp.sum())) * 10000.0
        nm = arr["next_sector_mask"] > 0.5
        if nm.any():
            c_sc = np.bincount(arr["next_sector"][nm].astype(np.int64), minlength=5).astype(np.float64)
            sec_cnt += frac_w * (c_sc / max(1.0, c_sc.sum())) * 10000.0
        c_st = np.bincount(arr["state"].astype(np.int64), minlength=7).astype(np.float64)
        st_cnt += frac_w * (c_st / max(1.0, c_st.sum())) * 10000.0

    # Spot weights suaves inverse_sqrt com zero em classes sem suporte
    spot_w = np.zeros(53, dtype=np.float32)
    sup_mask = np.zeros(53, dtype=np.float32)
    nz = sp_cnt > 0.0
    if nz.any():
        raw = np.zeros(53, dtype=np.float64)
        raw[nz] = 1.0 / np.sqrt(sp_cnt[nz])
        raw[nz] /= raw[nz].mean()
        spot_w[nz] = np.clip(raw[nz], 0.25, 4.0).astype(np.float32)
        sup_mask[nz] = 1.0

    # Sector weights suaves
    sec_w = np.ones(5, dtype=np.float32)
    nz_s = sec_cnt > 0.0
    if nz_s.any():
        raw_s = np.zeros(5, dtype=np.float64)
        raw_s[nz_s] = 1.0 / np.sqrt(sec_cnt[nz_s])
        raw_s[nz_s] /= raw_s[nz_s].mean()
        sec_w[nz_s] = np.clip(raw_s[nz_s], 0.5, 2.5).astype(np.float32)

    # State weights nas 4 classes causais ativas (TRANSIT, CLEARANCE, STAGING, HOLD)
    st_w = np.zeros(7, dtype=np.float32)
    for c in (0, 1, 2, 3):
        st_w[c] = 1.0 / math.sqrt(max(1.0, float(st_cnt[c])))
    m_st = float(st_w[:4].mean())
    st_w[:4] = np.clip(st_w[:4] / max(1e-6, m_st), 0.25, 4.0)

    return {
        "spot_weights": spot_w,
        "supervised_spot_mask": sup_mask,
        "sector_weights": sec_w,
        "state_weights": st_w,
    }


def masked_cross_entropy_directml_safe(
    logits: torch.Tensor,
    targets: torch.Tensor,
    active_mask: torch.Tensor,
    *,
    class_weight: torch.Tensor | None = None,
    sample_weight: torch.Tensor | None = None,
    label_smoothing: float = 0.0,
    candidate_mask: torch.Tensor | None = None,
) -> tuple[torch.Tensor, int]:
    """Cross-entropy mascarada segura em CPU e DirectML.

    Evita ``F.cross_entropy(..., reduction='none') * mask``, cujo kernel backward no
    ``torch-directml`` realiza broadcast escalar de ``grad_output[0]`` para todo o lote.
    Preserva exatamente ``sum(per_row_loss * active_mask) / active_count`` quando
    ``active_count > 0``, e retorna zero conectado ao grafo quando ``active_count == 0``.
    """
    act = active_mask.bool()
    act_count = int(act.sum().detach().cpu().item())
    if act_count == 0:
        return logits.sum() * 0.0, 0

    xa = logits[act]
    ya = targets[act]
    cma: torch.Tensor | None = None
    if candidate_mask is not None:
        cma = candidate_mask[act].bool()
        xa = torch.where(cma, xa, torch.full_like(xa, -1e9))

    logp = F.log_softmax(xa, dim=-1)
    nll = -logp.gather(1, ya.unsqueeze(1)).squeeze(1)
    if class_weight is not None:
        nll = nll * class_weight[ya]

    ls = float(label_smoothing)
    if ls > 0.0:
        if cma is not None:
            valid_c = cma.to(xa.dtype).sum(dim=-1).clamp_min(1.0)
            safe_logp = torch.where(cma, logp, torch.zeros_like(logp))
            if class_weight is not None:
                smooth_loss = -(safe_logp * class_weight.unsqueeze(0)).sum(dim=-1) / valid_c
            else:
                smooth_loss = -safe_logp.sum(dim=-1) / valid_c
        else:
            c_dim = float(xa.shape[-1])
            if class_weight is not None:
                smooth_loss = -(logp * class_weight.unsqueeze(0)).sum(dim=-1) / c_dim
            else:
                smooth_loss = -logp.sum(dim=-1) / c_dim
        per_row = (1.0 - ls) * nll + ls * smooth_loss
    else:
        per_row = nll

    if sample_weight is not None:
        per_row = per_row * sample_weight[act]
    return per_row.sum() / float(act_count), act_count


class TrSpecializedLoss(nn.Module):
    """Loss multitarefa TR-especializada preservando todas as 6 heads e regras zero-support."""

    def __init__(
        self,
        *,
        state_weights: torch.Tensor,
        spot_weights: torch.Tensor,
        sector_weights: torch.Tensor,
        supervised_spot_mask: torch.Tensor,
        w_state: float = 1.0,
        w_transition_occurs: float = 0.5,
        w_next_sector: float = 0.8,
        w_spot: float = 1.5,
        w_transition: float = 0.4,
        w_trigger: float = 0.4,
        use_weighted_spot: bool = False,
        use_weighted_sector: bool = False,
        mask_spot_ce_with_candidate: bool = False,
        spot_label_smoothing: float = 0.0,
    ) -> None:
        super().__init__()
        self.register_buffer("state_weights", state_weights.clone().detach().float())
        self.register_buffer("spot_weights", spot_weights.clone().detach().float())
        self.register_buffer("sector_weights", sector_weights.clone().detach().float())
        self.register_buffer("supervised_spot_mask", supervised_spot_mask.clone().detach().float())

        self.w_state = float(w_state)
        self.w_transition_occurs = float(w_transition_occurs)
        self.w_next_sector = float(w_next_sector)
        self.w_spot = float(w_spot)
        self.w_transition = float(w_transition)
        self.w_trigger = float(w_trigger)
        self.use_weighted_spot = bool(use_weighted_spot)
        self.use_weighted_sector = bool(use_weighted_sector)
        self.mask_spot_ce_with_candidate = bool(mask_spot_ce_with_candidate)
        self.spot_label_smoothing = float(spot_label_smoothing)

    def forward(
        self,
        outputs: dict[str, torch.Tensor],
        targets: dict[str, torch.Tensor],
        candidate_mask: torch.Tensor,
    ) -> dict[str, Any]:
        batch_n = int(outputs["logits_state"].shape[0])

        l_state = F.cross_entropy(outputs["logits_state"], targets["positioning_state"], weight=self.state_weights)
        l_tr_occ = F.cross_entropy(outputs["logits_transition_occurs"], targets["sector_transition_occurs"])

        sec_w = self.sector_weights if self.use_weighted_sector else None
        ns_mask = (targets["sector_transition_occurs"] == 1) & (targets["next_sector_loss_mask"] > 0.5)
        l_next_sector, ns_active_cnt = masked_cross_entropy_directml_safe(
            outputs["logits_next_sector"],
            targets["next_sector"],
            ns_mask,
            class_weight=sec_w,
        )

        sp_targets = targets["candidate_spot_idx"]
        sp_logits = outputs["raw_logits_spot"]
        sp_w = self.spot_weights if self.use_weighted_spot else None
        tgt_sup = self.supervised_spot_mask[sp_targets] > 0.5
        batch_idx = torch.arange(batch_n, device=sp_logits.device)
        sp_active = (
            (targets["spot_loss_mask"].float() > 0.5)
            & (targets["positioning_state"] != 0)
            & tgt_sup
            & candidate_mask[batch_idx, sp_targets].bool()
        )
        l_spot, sp_active_cnt = masked_cross_entropy_directml_safe(
            sp_logits,
            sp_targets,
            sp_active,
            class_weight=sp_w,
            label_smoothing=self.spot_label_smoothing,
            candidate_mask=candidate_mask if self.mask_spot_ce_with_candidate else None,
        )

        l_trans = F.cross_entropy(outputs["logits_transition"], targets["transition"])
        l_trig = F.cross_entropy(outputs["logits_trigger"], targets["exit_trigger"])

        total = (
            self.w_state * l_state
            + self.w_transition_occurs * l_tr_occ
            + self.w_next_sector * l_next_sector
            + self.w_spot * l_spot
            + self.w_transition * l_trans
            + self.w_trigger * l_trig
        )
        return {
            "loss_total": total,
            "loss_state": l_state,
            "loss_transition_occurs": l_tr_occ,
            "loss_next_sector": l_next_sector,
            "loss_spot": l_spot,
            "loss_transition": l_trans,
            "loss_trigger": l_trig,
            "active_sector_samples": ns_active_cnt,
            "active_spot_samples": sp_active_cnt,
            "valid_spot_samples": float(sp_active_cnt),
            "batch_size": batch_n,
        }


def run_smoke_preflight(
    store_tr: SplitSourceStore,
    class_weights: dict[str, Any],
    device: torch.device,
    dev_info: dict[str, Any],
) -> dict[str, Any]:
    """FASE H preflight: minibatch overfit, gradientes finitos nas 6 heads, save/load e determinismo."""
    t0 = time.perf_counter()
    model = build_tr_model(42028).to(device)
    loss_fn = TrSpecializedLoss(
        state_weights=torch.tensor(class_weights["state_weights"], device=device),
        spot_weights=torch.tensor(class_weights["spot_weights"], device=device),
        sector_weights=torch.tensor(class_weights["sector_weights"], device=device),
        supervised_spot_mask=torch.tensor(class_weights["supervised_spot_mask"], device=device),
        use_weighted_spot=True,
        use_weighted_sector=True,
        mask_spot_ce_with_candidate=True,
    )
    opt = torch.optim.AdamW(model.parameters(), lr=3e-4, weight_decay=0.01, foreach=False)

    # Pegar 64 amostras onde pelo menos metade tem spot_mask=True para garantir gradiente em todas as 6 heads
    sm_idx = np.where(store_tr.pro_data["spot_mask"])[0]
    ns_idx = np.where(store_tr.pro_data["next_sector_mask"] > 0.5)[0]
    rng = np.random.default_rng(42028)
    pick = np.concatenate([rng.choice(sm_idx, size=32, replace=False), rng.choice(ns_idx, size=32, replace=False)])
    inp, tgt, cand = store_tr.fetch_pro_batch(pick, device)

    losses = []
    grad_finite_heads = True
    grad_nonzero_heads: dict[str, bool] = {}
    for step in range(8):
        opt.zero_grad(set_to_none=True)
        out = model(
            inp["self_history"],
            inp["teammates"],
            inp["temporal_mask"],
            inp["teammate_mask"],
            cand,
            inp["team_idx"],
            inp["role_idx"],
            inp["stage_idx"],
        )
        ls = loss_fn(out, tgt, cand)
        l_tot = ls["loss_total"]
        if not torch.isfinite(l_tot):
            raise RuntimeError("SMOKE_NONFINITE_LOSS")
        l_tot.backward()
        if step == 0:
            for head_name, attr in (
                ("state", "head_state"),
                ("transition_occurs", "head_transition_occurs"),
                ("next_sector", "head_next_sector"),
                ("spot", "head_spot"),
                ("transition", "head_transition"),
                ("exit_trigger", "head_exit_trigger"),
            ):
                mod = getattr(model, attr)
                norms = [float(p.grad.detach().abs().sum().cpu().item()) for p in mod.parameters() if p.grad is not None]
                all_fin = all(
                    bool(torch.isfinite(p.grad).all().cpu().item()) for p in mod.parameters() if p.grad is not None
                )
                if not all_fin:
                    grad_finite_heads = False
                grad_nonzero_heads[head_name] = sum(norms) > 0.0
        torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
        opt.step()
        losses.append(float(l_tot.detach().cpu().item()))

    # Paridade save/load & determinismo
    model.eval()
    with torch.no_grad():
        ref_out = model(
            inp["self_history"],
            inp["teammates"],
            inp["temporal_mask"],
            inp["teammate_mask"],
            cand,
            inp["team_idx"],
            inp["role_idx"],
            inp["stage_idx"],
        )["raw_logits_spot"].detach().cpu()

    tmp_ckpt = store_tr._pro_frames_np.filename if hasattr(store_tr._pro_frames_np, "filename") else None
    tmp_path = resolve_corpus_root() / "v3_1_training" / "_smoke_save_load.pt"
    tmp_path.parent.mkdir(parents=True, exist_ok=True)
    torch.save({"model_state_dict": {k: v.detach().cpu() for k, v in model.state_dict().items()}}, tmp_path)
    m2 = build_tr_model(42028)
    m2.load_state_dict(torch.load(tmp_path, map_location="cpu", weights_only=True)["model_state_dict"])
    m2.to(device).eval()
    with torch.no_grad():
        out2 = m2(
            inp["self_history"],
            inp["teammates"],
            inp["temporal_mask"],
            inp["teammate_mask"],
            cand,
            inp["team_idx"],
            inp["role_idx"],
            inp["stage_idx"],
        )["raw_logits_spot"].detach().cpu()
    save_load_diff = float((ref_out - out2).abs().max().item())
    tmp_path.unlink(missing_ok=True)

    # Determinismo entre 2 execucoes da mesma seed no step 0
    m_det1 = build_tr_model(99).to(device)
    m_det2 = build_tr_model(99).to(device)
    det_diff = max(
        float((p1.detach().cpu() - p2.detach().cpu()).abs().max().item())
        for p1, p2 in zip(m_det1.parameters(), m_det2.parameters())
    )

    dt = time.perf_counter() - t0
    passed = (
        losses[-1] < losses[0]
        and grad_finite_heads
        and all(grad_nonzero_heads.values())
        and save_load_diff <= 1e-5
        and det_diff == 0.0
    )
    return {
        "passed": passed,
        "device_info": dev_info,
        "minibatch_overfit_losses": [round(x, 5) for x in losses],
        "loss_dropped": losses[-1] < losses[0],
        "grad_finite_all_heads": grad_finite_heads,
        "grad_nonzero_per_head": grad_nonzero_heads,
        "save_load_max_diff": save_load_diff,
        "seed_determinism_max_diff": det_diff,
        "throughput_probe_samples_per_s": round((64 * 8) / max(1e-3, dt), 1),
        "elapsed_s": round(dt, 2),
    }


def _select_validation_eval_slice(store_val: SplitSourceStore, *, max_pro_demos: int = 24) -> dict[str, Any]:
    """Seleciona slice deterministico em validation com 100% da base interna + demos inteiras do corpus pro."""
    # Para manter rounds contiguos sem fragmentacao, selecionar demos completas de pro validation
    demo_codes = np.unique(store_val.pro_data["demo_code"])
    pick_demos = set(demo_codes[: min(max_pro_demos, len(demo_codes))].tolist())
    # Garantir que todas as linhas spot-supervised dessas demos (e no maximo max_pro_demos demos inteiras) sejam avaliadas
    pro_idx = np.where(np.isin(store_val.pro_data["demo_code"], list(pick_demos)))[0]
    return {
        "int_full": store_val.int_data,
        "pro_slice_idx": pro_idx,
        "pro_slice_arrays": {k: v[pro_idx] for k, v in store_val.pro_data.items() if k not in ("offsets", "nframes")},
    }


def _combine_infer_dicts(d1: dict[str, np.ndarray], d2: dict[str, np.ndarray]) -> dict[str, np.ndarray]:
    out = {}
    # Deslocar demo_code de d2 para nao colidir com d1 nos calculos de round
    off_demo = int(d1["demo_code"].max()) + 1 if len(d1["demo_code"]) else 0
    for k in d1:
        if k in d2:
            if k == "demo_code":
                out[k] = np.concatenate([d1[k], d2[k] + off_demo], axis=0)
            else:
                out[k] = np.concatenate([d1[k], d2[k]], axis=0)
    return out


def evaluate_model_on_validation(
    model: nn.Module,
    store_val: SplitSourceStore,
    val_slice: dict[str, Any],
    contracts: dict[str, Any],
    device: torch.device,
    *,
    candidate_id: str = "UNSPECIFIED_CANDIDATE",
    candidate_config_hash: str = "UNSPECIFIED_CFG",
    epoch: int = 0,
    seed: int = 0,
    checkpoint_sha256: str = "",
    metric_nature: str = "CANDIDATE_VALIDATION_METRICS",
    model_source: str = "PYTORCH_CANDIDATE_CHECKPOINT",
    dataset_manifest_sha256: str | None = None,
    mask_contract_sha256: str | None = None,
    eval_code_sha256: str | None = None,
    loss_weights: dict[str, float] | None = None,
    metrics_cache: ValidationMetricsCache | None = None,
    split_name: str = "validation",
) -> dict[str, Any]:
    ds_sha = dataset_manifest_sha256 or compute_dataset_manifest_sha256()
    mk_sha = mask_contract_sha256 or compute_mask_contract_sha256()
    ec_sha = eval_code_sha256 or compute_evaluation_code_sha256()
    param_checksum = compute_model_parameter_checksum(model)
    ckpt_sha_eff = checkpoint_sha256 or f"IN_MEMORY_{param_checksum}"

    cache_identity = {
        "candidate_id": candidate_id,
        "candidate_config_hash": candidate_config_hash,
        "epoch": int(epoch),
        "seed": int(seed),
        "checkpoint_sha256": ckpt_sha_eff,
        "split": split_name,
        "dataset_manifest_sha256": ds_sha,
        "mask_contract_sha256": mk_sha,
        "evaluation_code_sha256": ec_sha,
    }

    cache_key_sha = ""
    cache_hit = False
    if metrics_cache is not None:
        cache_key_sha, cached = metrics_cache.get(cache_identity)
        if cached is not None:
            cached_out = dict(cached)
            cached_out["provenance"] = dict(cached_out.get("provenance", {}))
            cached_out["provenance"]["cache_hit"] = True
            return cached_out
    else:
        cache_key_sha, _ = ValidationMetricsCache.build_key(cache_identity)

    inf_int = run_pytorch_model_inference(
        model, val_slice["int_full"], store_val.make_internal_window_fn(), batch_size=2048, device=device
    )

    def _pro_slice_win(local_idx: np.ndarray, dev: torch.device):
        orig_idx = val_slice["pro_slice_idx"][local_idx]
        inp, _, cand = store_val.fetch_pro_batch(orig_idx, dev)
        return inp, cand

    inf_pro = run_pytorch_model_inference(
        model, val_slice["pro_slice_arrays"], _pro_slice_win, batch_size=2048, device=device
    )
    inf_comb = _combine_infer_dicts(inf_int, inf_pro)

    m_int = evaluate_tr_inference_bundle(inf_int, contracts, loss_weights=loss_weights)
    m_pro = evaluate_tr_inference_bundle(inf_pro, contracts, loss_weights=loss_weights)
    m_comb = evaluate_tr_inference_bundle(inf_comb, contracts, loss_weights=loss_weights)
    crit = check_phase_i_minimum_criteria(m_int)
    crit_comb = check_phase_i_minimum_criteria(m_comb)

    provenance = {
        "metric_nature": metric_nature,
        "model_source": model_source,
        "candidate_id": candidate_id,
        "seed": int(seed),
        "epoch": int(epoch),
        "checkpoint_sha256": ckpt_sha_eff,
        "split": split_name,
        "dataset_manifest_sha256": ds_sha,
        "mask_contract_sha256": mk_sha,
        "evaluation_code_sha256": ec_sha,
        "candidate_config_hash": candidate_config_hash,
        "evaluation_source": "PYTORCH_CANDIDATE_CHECKPOINT",
        "baseline_onnx_loaded": False,
        "candidate_model_object_id": int(id(model)),
        "candidate_model_parameter_checksum": param_checksum,
        "cache_key_sha256": cache_key_sha,
        "cache_hit": cache_hit,
    }
    res = {
        "provenance": provenance,
        "internal_old_tr": m_int,
        "professional_pro_tr": m_pro,
        "combined_tr": m_comb,
        "phase_i_check_internal": crit,
        "phase_i_check_combined": crit_comb,
    }
    if metrics_cache is not None:
        metrics_cache.put(cache_identity, res)
    return res


def train_single_run(
    *,
    cfg: dict[str, Any],
    seed: int,
    store_tr: SplitSourceStore,
    store_val: SplitSourceStore,
    val_slice: dict[str, Any],
    contracts: dict[str, Any],
    class_weights: dict[str, Any],
    device: torch.device,
    out_dir: Path,
    epochs: int,
    steps_per_epoch: int,
    batch_size: int = 256,
    patience: int = 4,
    metric_nature: str = "C1_C6_ABLATION",
    metrics_cache: ValidationMetricsCache | None = None,
    dataset_manifest_sha256: str | None = None,
    mask_contract_sha256: str | None = None,
    eval_code_sha256: str | None = None,
) -> dict[str, Any]:
    out_dir.mkdir(parents=True, exist_ok=True)
    ds_sha = dataset_manifest_sha256 or compute_dataset_manifest_sha256()
    mk_sha = mask_contract_sha256 or compute_mask_contract_sha256()
    ec_sha = eval_code_sha256 or compute_evaluation_code_sha256()
    cfg_hash = compute_config_hash(cfg)

    p_int, p_pro, samp_diag = compute_controlled_sampling_probs(
        store_tr,
        role_balanced=bool(cfg.get("role_balanced", False)),
        spot_class_balanced=bool(cfg.get("spot_class_balanced", False)),
        spot_oversample_ratio=float(cfg.get("spot_oversample_ratio", 0.0)),
    )
    pro_share = float(cfg.get("pro_share", 0.0))

    model = build_tr_model(seed).to(device)
    loss_weights_cfg = {
        "w_state": float(cfg.get("w_state", 1.0)),
        "w_next_sector": float(cfg.get("w_next_sector", 0.8)),
        "w_spot": float(cfg.get("w_spot", 1.5)),
    }
    loss_fn = TrSpecializedLoss(
        state_weights=torch.tensor(class_weights["state_weights"], device=device),
        spot_weights=torch.tensor(class_weights["spot_weights"], device=device),
        sector_weights=torch.tensor(class_weights["sector_weights"], device=device),
        supervised_spot_mask=torch.tensor(class_weights["supervised_spot_mask"], device=device),
        w_state=loss_weights_cfg["w_state"],
        w_transition_occurs=float(cfg.get("w_transition_occurs", 0.5)),
        w_next_sector=loss_weights_cfg["w_next_sector"],
        w_spot=loss_weights_cfg["w_spot"],
        w_transition=float(cfg.get("w_transition", 0.4)),
        w_trigger=float(cfg.get("w_trigger", 0.4)),
        use_weighted_spot=bool(cfg.get("use_weighted_spot", False)),
        use_weighted_sector=bool(cfg.get("use_weighted_sector", False)),
        mask_spot_ce_with_candidate=bool(cfg.get("mask_spot_ce_with_candidate", False)),
        spot_label_smoothing=float(cfg.get("spot_label_smoothing", 0.0)),
    )

    opt = torch.optim.AdamW(model.parameters(), lr=float(cfg.get("lr", 4e-4)), weight_decay=0.01, foreach=False)
    total_steps = epochs * steps_per_epoch
    warmup = max(5, int(0.08 * total_steps))

    def lr_fn(st: int) -> float:
        if st < warmup:
            return float(st + 1) / float(warmup)
        prog = float(st - warmup) / float(max(1, total_steps - warmup))
        return max(0.03, 0.5 * (1.0 + math.cos(math.pi * min(1.0, prog))))

    sched = torch.optim.lr_scheduler.LambdaLR(opt, lr_fn)
    rng = np.random.default_rng(seed * 1009 + 7)

    best_score = -1.0
    best_ep = 0
    best_eval: dict[str, Any] = {}
    best_ckpt_sha = ""
    best_param_checksum = ""
    no_imp = 0
    history = []
    ckpt_path = out_dir / "best_checkpoint.pt"
    t0 = time.perf_counter()

    b_pro = int(round(batch_size * pro_share))
    b_int = batch_size - b_pro

    for ep in range(1, epochs + 1):
        model.train()
        ep_t0 = time.perf_counter()
        loss_sums = defaultdict(float)
        active_sums = {"sector": 0, "spot": 0, "state": 0}
        valid_steps = 0
        nonfinite = 0
        for _ in range(steps_per_epoch):
            parts_inp: list[dict[str, torch.Tensor]] = []
            parts_tgt: list[dict[str, torch.Tensor]] = []
            parts_cand: list[torch.Tensor] = []

            if b_int > 0:
                idx_i = rng.choice(store_tr.n_int, size=b_int, replace=True, p=p_int)
                ii, ti, ci = store_tr.fetch_internal_batch(idx_i, device)
                parts_inp.append(ii)
                parts_tgt.append(ti)
                parts_cand.append(ci)
            if b_pro > 0:
                idx_p = rng.choice(store_tr.n_pro, size=b_pro, replace=True, p=p_pro)
                ip, tp, cp = store_tr.fetch_pro_batch(idx_p, device)
                parts_inp.append(ip)
                parts_tgt.append(tp)
                parts_cand.append(cp)

            if len(parts_inp) == 1:
                inp, tgt, cand = parts_inp[0], parts_tgt[0], parts_cand[0]
            else:
                inp = {k: torch.cat([parts_inp[0][k], parts_inp[1][k]], dim=0) for k in parts_inp[0]}
                tgt = {k: torch.cat([parts_tgt[0][k], parts_tgt[1][k]], dim=0) for k in parts_tgt[0]}
                cand = torch.cat([parts_cand[0], parts_cand[1]], dim=0)

            opt.zero_grad(set_to_none=True)
            out = model(
                inp["self_history"],
                inp["teammates"],
                inp["temporal_mask"],
                inp["teammate_mask"],
                cand,
                inp["team_idx"],
                inp["role_idx"],
                inp["stage_idx"],
            )
            ls = loss_fn(out, tgt, cand)
            l_tot = ls["loss_total"]
            if not torch.isfinite(l_tot):
                nonfinite += 1
                opt.zero_grad(set_to_none=True)
                continue
            l_tot.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            opt.step()
            sched.step()
            valid_steps += 1
            active_sums["state"] += int(ls["batch_size"])
            active_sums["sector"] += int(ls["active_sector_samples"])
            active_sums["spot"] += int(ls["active_spot_samples"])
            for lk in ("loss_total", "loss_state", "loss_next_sector", "loss_spot"):
                loss_sums[lk] += float(ls[lk].detach().cpu().item())

        # Materializa checkpoint da epoca antes da avaliacao para SHA-256 exato em FASE C/D e Gate C
        ep_ckpt_path = out_dir / f"_epoch_{ep}.pt"
        torch.save(
            {
                "marco": MARCO,
                "model_architecture_id": MODEL_ARCHITECTURE_ID,
                "dataset_manifest_sha256": ds_sha,
                "config": cfg,
                "seed": seed,
                "epoch": ep,
                "model_state_dict": {k: v.detach().cpu() for k, v in model.state_dict().items()},
            },
            ep_ckpt_path,
        )
        ep_ckpt_sha = sha256_file(ep_ckpt_path)

        val_res = evaluate_model_on_validation(
            model,
            store_val,
            val_slice,
            contracts,
            device,
            candidate_id=cfg["name"],
            candidate_config_hash=cfg_hash,
            epoch=ep,
            seed=seed,
            checkpoint_sha256=ep_ckpt_sha,
            metric_nature=metric_nature,
            model_source="PYTORCH_CANDIDATE_CHECKPOINT",
            dataset_manifest_sha256=ds_sha,
            mask_contract_sha256=mk_sha,
            eval_code_sha256=ec_sha,
            loss_weights=loss_weights_cfg,
            metrics_cache=metrics_cache,
            split_name="validation",
        )
        chk = val_res["phase_i_check_internal"]
        # Combina score em internal + pro + bonus se passar todos criterios
        score_int = float(val_res["phase_i_check_internal"]["selection_score"])
        score_pro = float(val_res["phase_i_check_combined"]["selection_score"])
        sel_score = 0.65 * score_int + 0.35 * score_pro + (0.25 if chk["all_passed"] else 0.0)

        v_losses = val_res["internal_old_tr"]["validation_losses"]
        sp_col = val_res["internal_old_tr"]["prediction_collapse"]["spot"]
        denom_steps = max(1, valid_steps)
        ep_rec = {
            "metric_nature": metric_nature,
            "model_source": "PYTORCH_CANDIDATE_CHECKPOINT",
            "candidate_id": cfg["name"],
            "seed": seed,
            "epoch": ep,
            "checkpoint_sha256": ep_ckpt_sha,
            "parameter_checksum": val_res["provenance"]["candidate_model_parameter_checksum"],
            "split": "validation",
            "dataset_manifest_sha256": ds_sha,
            "mask_contract_sha256": mk_sha,
            "train_total_loss": round(loss_sums["loss_total"] / denom_steps, 5),
            "train_state_loss": round(loss_sums["loss_state"] / denom_steps, 5),
            "train_sector_loss": round(loss_sums["loss_next_sector"] / denom_steps, 5),
            "train_spot_loss": round(loss_sums["loss_spot"] / denom_steps, 5),
            "train_active_supervision_rows": dict(active_sums),
            "validation_total_loss": v_losses["validation_total_loss"],
            "validation_state_loss": v_losses["validation_state_loss"],
            "validation_sector_loss": v_losses["validation_sector_loss"],
            "validation_spot_loss": v_losses["validation_spot_loss"],
            "validation_denominators": v_losses["denominators"],
            "nonfinite_steps": nonfinite,
            "val_int_spot_top1": chk["values"]["spot_top1"],
            "val_int_spot_top5": chk["values"]["spot_top5"],
            "val_int_spot_macro_f1": chk["values"]["spot_macro_f1"],
            "val_int_sector_macro_f1": chk["values"]["sector_macro_f1"],
            "val_int_proj_30": chk["values"]["projected_per_30_rounds"],
            "val_pro_spot_top1": val_res["professional_pro_tr"]["spot_top1"],
            "val_pro_spot_macro_f1": val_res["professional_pro_tr"]["spot_macro_f1"],
            "val_pro_proj_30": val_res["professional_pro_tr"]["projected_canonical_eligibility"]["projected_per_30_rounds"],
            "unique_predicted_spots": sp_col["unique_predicted_classes"],
            "dominant_spot_share": sp_col["dominant_class_share"],
            "spot_collapsed": sp_col["collapsed"],
            "all_min_criteria_passed": chk["all_passed"],
            "selection_score": round(sel_score, 6),
            "wall_s": round(time.perf_counter() - ep_t0, 2),
        }
        history.append(ep_rec)
        print(
            f"[{metric_nature} src=PYTORCH_CKPT cand={cfg['name']} s={seed} ep={ep} ckpt={ep_ckpt_sha[:12]} split=val "
            f"ds={ds_sha[:8]} mk={mk_sha[:8]}] "
            f"tr_loss={ep_rec['train_total_loss']:.3f}(sp={ep_rec['train_spot_loss']:.3f},sec={ep_rec['train_sector_loss']:.3f}) "
            f"val_loss={ep_rec['validation_total_loss']:.3f}(sp={ep_rec['validation_spot_loss']:.3f},sec={ep_rec['validation_sector_loss']:.3f}) "
            f"sp_t1={ep_rec['val_int_spot_top1']:.4f} sp_mf1={ep_rec['val_int_spot_macro_f1']:.4f} "
            f"sec_mf1={ep_rec['val_int_sector_macro_f1']:.4f} uniq_sp={ep_rec['unique_predicted_spots']} "
            f"dom={ep_rec['dominant_spot_share']:.3f} proj30={ep_rec['val_int_proj_30']:.1f} "
            f"pro_proj30={ep_rec['val_pro_proj_30']:.1f} pass={chk['all_passed']} ({ep_rec['wall_s']:.1f}s)",
            flush=True,
        )

        if sel_score > best_score and nonfinite == 0:
            best_score = sel_score
            best_ep = ep
            best_eval = val_res
            best_param_checksum = val_res["provenance"]["candidate_model_parameter_checksum"]
            no_imp = 0
            torch.save(
                {
                    "marco": MARCO,
                    "model_architecture_id": MODEL_ARCHITECTURE_ID,
                    "dataset_manifest_sha256": ds_sha,
                    "config": cfg,
                    "seed": seed,
                    "epoch": ep,
                    "selection_score": round(sel_score, 6),
                    "model_state_dict": {k: v.detach().cpu() for k, v in model.state_dict().items()},
                },
                ckpt_path,
            )
            best_ckpt_sha = sha256_file(ckpt_path)
            ep_ckpt_path.unlink(missing_ok=True)
        else:
            ep_ckpt_path.unlink(missing_ok=True)
            no_imp += 1
            if no_imp >= patience and ep >= max(3, epochs // 2):
                print(f"[{cfg['name']} s={seed}] early stopping at epoch {ep}", flush=True)
                break

    # FASE C: destruir instancia em treinamento, criar nova instancia e validar reload strict=True
    del model
    reloaded = build_tr_model(seed)
    blob = torch.load(ckpt_path, map_location="cpu", weights_only=True)
    incompat = reloaded.load_state_dict(blob["model_state_dict"], strict=True)
    if incompat.missing_keys or incompat.unexpected_keys:
        raise RuntimeError(
            f"CHECKPOINT_PARTIAL_LOAD: missing={incompat.missing_keys} unexpected={incompat.unexpected_keys}"
        )
    reload_sha = sha256_file(ckpt_path)
    reload_param_checksum = compute_model_parameter_checksum(reloaded)
    if reload_sha != best_ckpt_sha or reload_param_checksum != best_param_checksum:
        raise RuntimeError(
            f"EVALUATION_BOUND_TO_WRONG_CHECKPOINT: sha_match={reload_sha == best_ckpt_sha}, "
            f"param_match={reload_param_checksum == best_param_checksum}"
        )

    return {
        "config_name": cfg["name"],
        "metric_nature": metric_nature,
        "config": cfg,
        "config_hash": cfg_hash,
        "seed": seed,
        "sampling_diagnostics": samp_diag,
        "epochs_run": len(history),
        "best_epoch": best_ep,
        "best_selection_score": round(best_score, 6),
        "checkpoint_local_path": str(ckpt_path),
        "checkpoint_sha256": reload_sha,
        "parameter_checksum": reload_param_checksum,
        "checkpoint_reload_audit": {
            "strict": True,
            "missing_keys": list(incompat.missing_keys),
            "unexpected_keys": list(incompat.unexpected_keys),
            "model_architecture_id": MODEL_ARCHITECTURE_ID,
            "dataset_manifest_sha256": ds_sha,
            "evaluation_source": "PYTORCH_CANDIDATE_CHECKPOINT",
            "baseline_onnx_loaded": False,
        },
        "best_validation_eval": best_eval,
        "history": history,
        "elapsed_s": round(time.perf_counter() - t0, 2),
    }


def _baseline_reference_on_validation(
    store_val: SplitSourceStore,
    val_slice: dict[str, Any],
    contracts: dict[str, Any],
    device: torch.device,
    *,
    metrics_cache: ValidationMetricsCache | None = None,
    dataset_manifest_sha256: str | None = None,
    mask_contract_sha256: str | None = None,
    eval_code_sha256: str | None = None,
) -> dict[str, Any]:
    """Avalia o ONNX V3 baseline congelado sobre validation TR apenas uma vez como referencia."""
    import onnxruntime as ort

    onnx_path = REPO_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_candidate.onnx"
    onnx_sha = sha256_file(onnx_path)
    ds_sha = dataset_manifest_sha256 or compute_dataset_manifest_sha256()
    mk_sha = mask_contract_sha256 or compute_mask_contract_sha256()
    ec_sha = eval_code_sha256 or compute_evaluation_code_sha256()

    cache_id = {
        "candidate_id": "V3_BASELINE_ONNX",
        "candidate_config_hash": onnx_sha,
        "epoch": 0,
        "seed": 0,
        "checkpoint_sha256": onnx_sha,
        "split": "validation",
        "dataset_manifest_sha256": ds_sha,
        "mask_contract_sha256": mk_sha,
        "evaluation_code_sha256": ec_sha,
    }
    if metrics_cache is not None:
        _, cached = metrics_cache.get(cache_id)
        if cached is not None:
            b_int = cached["internal_old_tr"]
            print(
                f"[BASELINE_ONNX_REFERENCE src={onnx_path.name} cand=V3_BASELINE_ONNX s=0 ep=0 ckpt={onnx_sha[:12]} "
                f"split=val ds={ds_sha[:8]} mk={mk_sha[:8]} cache_hit=True] "
                f"sp_t1={b_int['spot_top1']:.4f} sp_mf1={b_int['spot_macro_f1']:.4f} sec_mf1={b_int['sector_macro_f1']:.4f} "
                f"proj30={b_int['projected_canonical_eligibility']['projected_per_30_rounds']:.1f}",
                flush=True,
            )
            return cached

    sess = ort.InferenceSession(str(onnx_path), providers=["CPUExecutionProvider"])
    in_names = [i.name for i in sess.get_inputs()]
    out_names = [o.name for o in sess.get_outputs()]

    def _run_ort(arrs: dict[str, np.ndarray], win_fn):
        n_t = int(arrs["state"].shape[0])
        out_c = defaultdict(list)
        for st in range(0, n_t, 512):
            idx = np.arange(st, min(n_t, st + 512), dtype=np.int64)
            inp, cand = win_fn(idx, torch.device("cpu"))
            feed = {
                "self_history": inp["self_history"].numpy(),
                "teammates": inp["teammates"].numpy(),
                "temporal_mask": inp["temporal_mask"].numpy(),
                "teammate_mask": inp["teammate_mask"].numpy(),
                "candidate_mask": cand.numpy(),
                "team_idx": inp["team_idx"].numpy(),
                "role_idx": inp["role_idx"].numpy(),
                "stage_idx": inp["stage_idx"].numpy(),
            }
            res_o = dict(zip(out_names, sess.run(None, {k: feed[k] for k in in_names})))
            out_c["state_logits"].append(res_o["state_logits"])
            out_c["next_sector_logits"].append(res_o["next_sector_logits"])
            out_c["spot_logits_raw"].append(res_o["spot_logits_raw"])
            out_c["candidate_mask"].append(cand.numpy())
        out_d = {k: np.concatenate(v, axis=0) for k, v in out_c.items()}
        for key in ("team", "role_idx", "stage_idx", "state", "next_sector", "next_sector_mask", "spot", "spot_mask", "demo_code", "round_start", "slot", "label_frame"):
            out_d[key] = arrs[key]
        return out_d

    def _pro_win(local_idx: np.ndarray, dev: torch.device):
        inp, _, cand = store_val.fetch_pro_batch(val_slice["pro_slice_idx"][local_idx], dev)
        return inp, cand

    inf_int = _run_ort(val_slice["int_full"], store_val.make_internal_window_fn())
    inf_pro = _run_ort(val_slice["pro_slice_arrays"], _pro_win)
    inf_comb = _combine_infer_dicts(inf_int, inf_pro)
    b_int = evaluate_tr_inference_bundle(inf_int, contracts)
    b_pro = evaluate_tr_inference_bundle(inf_pro, contracts)
    b_comb = evaluate_tr_inference_bundle(inf_comb, contracts)
    res = {
        "provenance": {
            "metric_nature": "BASELINE_ONNX_REFERENCE",
            "model_source": "de_mirage_positioning_hybrid_v3_candidate.onnx",
            "candidate_id": "V3_BASELINE_ONNX",
            "seed": 0,
            "epoch": 0,
            "checkpoint_sha256": onnx_sha,
            "split": "validation",
            "dataset_manifest_sha256": ds_sha,
            "mask_contract_sha256": mk_sha,
            "baseline_onnx_loaded": True,
        },
        "internal_old_tr": b_int,
        "professional_pro_tr": b_pro,
        "combined_tr": b_comb,
    }
    if metrics_cache is not None:
        metrics_cache.put(cache_id, res)
    print(
        f"[BASELINE_ONNX_REFERENCE src={onnx_path.name} cand=V3_BASELINE_ONNX s=0 ep=0 ckpt={onnx_sha[:12]} "
        f"split=val ds={ds_sha[:8]} mk={mk_sha[:8]} cache_hit=False] "
        f"sp_t1={b_int['spot_top1']:.4f} sp_mf1={b_int['spot_macro_f1']:.4f} sec_mf1={b_int['sector_macro_f1']:.4f} "
        f"proj30={b_int['projected_canonical_eligibility']['projected_per_30_rounds']:.1f}",
        flush=True,
    )
    return res


def run_fases_f_to_i(
    corpus_root: Path | None = None,
    repo_artifact_dir: Path | None = None,
    *,
    ablation_epochs: int = 4,
    ablation_steps_per_epoch: int = 160,
    finalist_epochs: int = 8,
    finalist_steps_per_epoch: int = 280,
) -> dict[str, Any]:
    """Executa Smoke Preflight -> Ablations C0-C6 -> Reparos (<=2) -> Finalistas 3 Seeds -> Selecao Validation-Only."""
    c_root = resolve_corpus_root(corpus_root)
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    from .binding_gate_probe import assert_binding_gate_ready

    gate_info = assert_binding_gate_ready(c_root, art_dir)
    train_root = c_root / "v3_1_training"
    train_root.mkdir(parents=True, exist_ok=True)
    ablation_root = train_root / "ablations_revalidated_v2"
    finalist_root = train_root / "finalists_revalidated_v2"
    metrics_cache = ValidationMetricsCache(train_root / "metrics_cache_v2")
    ds_sha = str(gate_info["dataset_manifest_sha256"])
    mk_sha = str(gate_info["label_mask_contract_sha256"])
    ec_sha = compute_evaluation_code_sha256()

    dev, dev_info = get_training_device()
    contracts = CORE.load_runtime_contracts()
    store_tr = SplitSourceStore("train", corpus_root=c_root)
    store_val = SplitSourceStore("validation", corpus_root=c_root)
    val_slice_fast = _select_validation_eval_slice(store_val, max_pro_demos=10)
    val_slice_full = _select_validation_eval_slice(store_val, max_pro_demos=24)
    class_weights = compute_tr_train_only_class_weights(store_tr)

    print("=== FASE H: SMOKE PREFLIGHT ===", flush=True)
    smoke = run_smoke_preflight(store_tr, class_weights, dev, dev_info)
    if not smoke["passed"]:
        raise RuntimeError(f"POSITIONING_V3_TR_TRAINING_ENVIRONMENT_UNAVAILABLE: smoke={smoke}")

    print("=== BASELINE_ONNX_REFERENCE (VALIDATION TR) ===", flush=True)
    baseline_val = _baseline_reference_on_validation(
        store_val,
        val_slice_full,
        contracts,
        dev,
        metrics_cache=metrics_cache,
        dataset_manifest_sha256=ds_sha,
        mask_contract_sha256=mk_sha,
        eval_code_sha256=ec_sha,
    )

    # FASE F & G: C0..C1_shares
    ablation_records = []
    c0_cfg = {
        "name": "C0_baseline_internal_tr",
        "pro_share": 0.0,
        "role_balanced": False,
        "spot_class_balanced": False,
        "spot_oversample_ratio": 0.0,
        "use_weighted_spot": False,
        "use_weighted_sector": False,
        "mask_spot_ce_with_candidate": False,
        "w_state": 1.0,
        "w_next_sector": 0.8,
        "w_spot": 1.5,
        "lr": 3e-4,
    }
    print("=== CANDIDATE_VALIDATION_METRICS (C0_REPRODUCTION) ===", flush=True)
    ablation_records.append(
        train_single_run(
            cfg=c0_cfg,
            seed=42028,
            store_tr=store_tr,
            store_val=store_val,
            val_slice=val_slice_fast,
            contracts=contracts,
            class_weights=class_weights,
            device=dev,
            out_dir=ablation_root / c0_cfg["name"],
            epochs=ablation_epochs,
            steps_per_epoch=ablation_steps_per_epoch,
            metric_nature="C0_REPRODUCTION",
            metrics_cache=metrics_cache,
            dataset_manifest_sha256=ds_sha,
            mask_contract_sha256=mk_sha,
            eval_code_sha256=ec_sha,
        )
    )

    print("=== CANDIDATE_VALIDATION_METRICS (C1-C6 ABLATIONS) ===", flush=True)
    c1_results = []
    for share in (0.25, 0.40, 0.50, 0.60):
        cfg = {
            "name": f"C1_share_{int(round(share*100))}",
            "pro_share": share,
            "role_balanced": False,
            "spot_class_balanced": False,
            "spot_oversample_ratio": 0.0,
            "use_weighted_spot": False,
            "use_weighted_sector": False,
            "mask_spot_ce_with_candidate": False,
            "w_state": 1.0,
            "w_next_sector": 0.8,
            "w_spot": 1.5,
            "lr": 3e-4,
        }
        rec = train_single_run(
            cfg=cfg,
            seed=42028,
            store_tr=store_tr,
            store_val=store_val,
            val_slice=val_slice_fast,
            contracts=contracts,
            class_weights=class_weights,
            device=dev,
            out_dir=ablation_root / cfg["name"],
            epochs=ablation_epochs,
            steps_per_epoch=ablation_steps_per_epoch,
            metric_nature="C1_C6_ABLATION",
            metrics_cache=metrics_cache,
            dataset_manifest_sha256=ds_sha,
            mask_contract_sha256=mk_sha,
            eval_code_sha256=ec_sha,
        )
        c1_results.append(rec)
        ablation_records.append(rec)

    best_c1 = max(c1_results, key=lambda r: r["best_selection_score"])
    best_share = float(best_c1["config"]["pro_share"])
    print(f"[FASE G] Melhor pro_share recalculado em validation: {best_share} (score={best_c1['best_selection_score']})", flush=True)

    # C2..C6 progressivos sobre best_share
    progressive_cfgs = [
        {
            "name": "C2_role_balanced",
            "pro_share": best_share,
            "role_balanced": True,
            "spot_class_balanced": False,
            "spot_oversample_ratio": 0.0,
            "use_weighted_spot": False,
            "use_weighted_sector": False,
            "mask_spot_ce_with_candidate": False,
            "w_state": 1.0,
            "w_next_sector": 0.8,
            "w_spot": 1.5,
            "lr": 3e-4,
        },
        {
            "name": "C3_class_balanced_spot_sampling",
            "pro_share": best_share,
            "role_balanced": True,
            "spot_class_balanced": True,
            "spot_oversample_ratio": 0.35,
            "use_weighted_spot": False,
            "use_weighted_sector": False,
            "mask_spot_ce_with_candidate": False,
            "w_state": 1.0,
            "w_next_sector": 0.8,
            "w_spot": 1.5,
            "lr": 3e-4,
        },
        {
            "name": "C4_weighted_spot_loss",
            "pro_share": best_share,
            "role_balanced": True,
            "spot_class_balanced": True,
            "spot_oversample_ratio": 0.35,
            "use_weighted_spot": True,
            "use_weighted_sector": False,
            "mask_spot_ce_with_candidate": False,
            "w_state": 1.0,
            "w_next_sector": 0.8,
            "w_spot": 2.4,
            "lr": 3.5e-4,
        },
        {
            "name": "C5_weighted_sector_loss",
            "pro_share": best_share,
            "role_balanced": True,
            "spot_class_balanced": True,
            "spot_oversample_ratio": 0.35,
            "use_weighted_spot": True,
            "use_weighted_sector": True,
            "mask_spot_ce_with_candidate": False,
            "w_state": 1.0,
            "w_next_sector": 1.4,
            "w_spot": 2.4,
            "lr": 3.5e-4,
        },
        {
            "name": "C6_tr_candidate_mask_spot_ce",
            "pro_share": best_share,
            "role_balanced": True,
            "spot_class_balanced": True,
            "spot_oversample_ratio": 0.40,
            "use_weighted_spot": True,
            "use_weighted_sector": True,
            "mask_spot_ce_with_candidate": True,
            "w_state": 1.0,
            "w_next_sector": 1.4,
            "w_spot": 2.6,
            "lr": 4e-4,
        },
    ]

    for cfg in progressive_cfgs:
        rec = train_single_run(
            cfg=cfg,
            seed=42028,
            store_tr=store_tr,
            store_val=store_val,
            val_slice=val_slice_fast,
            contracts=contracts,
            class_weights=class_weights,
            device=dev,
            out_dir=ablation_root / cfg["name"],
            epochs=ablation_epochs,
            steps_per_epoch=ablation_steps_per_epoch,
            metric_nature="C1_C6_ABLATION",
            metrics_cache=metrics_cache,
            dataset_manifest_sha256=ds_sha,
            mask_contract_sha256=mk_sha,
            eval_code_sha256=ec_sha,
        )
        ablation_records.append(rec)

    # Ate 2 ciclos de reparo pre-test em VALIDATION_ONLY se melhor ablacao nao passar os 6 criterios
    best_ab = max(ablation_records, key=lambda r: r["best_selection_score"])
    repair_cycles = 0
    if not best_ab["best_validation_eval"]["phase_i_check_internal"]["all_passed"]:
        repair_cfgs = [
            {
                **best_ab["config"],
                "name": "R1_repair_higher_spot_focus_and_oversample",
                "spot_oversample_ratio": 0.50,
                "w_spot": 3.2,
                "w_next_sector": 1.6,
                "w_state": 1.2,
                "mask_spot_ce_with_candidate": True,
                "lr": 4.5e-4,
            },
            {
                **best_ab["config"],
                "name": "R2_repair_balanced_pro_40_sharp_spot",
                "pro_share": 0.40,
                "spot_oversample_ratio": 0.45,
                "w_spot": 3.5,
                "w_next_sector": 1.8,
                "w_state": 1.2,
                "use_weighted_spot": True,
                "use_weighted_sector": True,
                "mask_spot_ce_with_candidate": True,
                "lr": 4e-4,
            },
        ]
        for r_cfg in repair_cfgs:
            repair_cycles += 1
            rec = train_single_run(
                cfg=r_cfg,
                seed=42028,
                store_tr=store_tr,
                store_val=store_val,
                val_slice=val_slice_fast,
                contracts=contracts,
                class_weights=class_weights,
                device=dev,
                out_dir=ablation_root / r_cfg["name"],
                epochs=ablation_epochs + 1,
                steps_per_epoch=ablation_steps_per_epoch,
                metric_nature="C1_C6_ABLATION",
                metrics_cache=metrics_cache,
                dataset_manifest_sha256=ds_sha,
                mask_contract_sha256=mk_sha,
                eval_code_sha256=ec_sha,
            )
            ablation_records.append(rec)
            if rec["best_selection_score"] > best_ab["best_selection_score"]:
                best_ab = rec
            if best_ab["best_validation_eval"]["phase_i_check_internal"]["all_passed"]:
                break

    # Resumir ablations em ablation_results.json
    ablation_summary_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "selected_on": "VALIDATION_ONLY",
        "test_eval_count": 0,
        "binding_gate_identities": gate_info,
        "prior_invalidated_ablation_verdict": "INVALIDATED_DIRECTML_MASKED_CE_BACKWARD_DEFECT",
        "baseline_v3_onnx_validation": {
            "provenance": baseline_val["provenance"],
            "internal_spot_top1": baseline_val["internal_old_tr"]["spot_top1"],
            "internal_spot_top5": baseline_val["internal_old_tr"]["spot_top5"],
            "internal_spot_macro_f1": baseline_val["internal_old_tr"]["spot_macro_f1"],
            "internal_sector_macro_f1": baseline_val["internal_old_tr"]["sector_macro_f1"],
            "internal_proj30": baseline_val["internal_old_tr"]["projected_canonical_eligibility"]["projected_per_30_rounds"],
            "pro_spot_top1": baseline_val["professional_pro_tr"]["spot_top1"],
            "pro_spot_macro_f1": baseline_val["professional_pro_tr"]["spot_macro_f1"],
            "pro_proj30": baseline_val["professional_pro_tr"]["projected_canonical_eligibility"]["projected_per_30_rounds"],
        },
        "best_pro_share_from_c1": best_share,
        "repair_cycles_used_pre_test": repair_cycles,
        "winner_ablation_config": best_ab["config"],
        "runs": [
            {
                "config_name": r["config_name"],
                "metric_nature": r["metric_nature"],
                "provenance": r["best_validation_eval"]["provenance"],
                "checkpoint_sha256": r["checkpoint_sha256"],
                "parameter_checksum": r["parameter_checksum"],
                "checkpoint_reload_audit": r["checkpoint_reload_audit"],
                "config": r["config"],
                "sampling_diagnostics": r["sampling_diagnostics"],
                "best_epoch": r["best_epoch"],
                "best_selection_score": r["best_selection_score"],
                "phase_i_check_internal": r["best_validation_eval"]["phase_i_check_internal"],
                "phase_i_check_combined": r["best_validation_eval"]["phase_i_check_combined"],
                "metrics_internal": {
                    k: r["best_validation_eval"]["internal_old_tr"][k]
                    for k in ("spot_top1", "spot_top3", "spot_top5", "spot_macro_f1", "spot_weighted_f1", "sector_macro_f1", "state_accuracy", "spot_ece", "unsafe_accepts", "validation_losses", "prediction_collapse")
                },
                "metrics_pro": {
                    k: r["best_validation_eval"]["professional_pro_tr"][k]
                    for k in ("spot_top1", "spot_top3", "spot_top5", "spot_macro_f1", "sector_macro_f1", "projected_canonical_eligibility")
                },
                "history": r["history"],
                "elapsed_s": r["elapsed_s"],
            }
            for r in ablation_records
        ],
    }
    write_json_atomic(art_dir / "ablation_results.json", ablation_summary_doc)

    # FASE H: Treinar finalistas com no minimo 3 seeds (42028, 42029, 42030), mesmo budget
    print(f"=== CANDIDATE_VALIDATION_METRICS (FINALIST SEEDS: {best_ab['config_name']}) ===", flush=True)
    winning_cfg = dict(best_ab["config"])
    winning_cfg["name"] = f"FINALIST_{best_ab['config_name']}"
    finalist_runs = []
    for sd in SEEDS:
        f_rec = train_single_run(
            cfg=winning_cfg,
            seed=sd,
            store_tr=store_tr,
            store_val=store_val,
            val_slice=val_slice_full,
            contracts=contracts,
            class_weights=class_weights,
            device=dev,
            out_dir=finalist_root / f"seed_{sd}",
            epochs=finalist_epochs,
            steps_per_epoch=finalist_steps_per_epoch,
            metric_nature="FINALIST_SEED",
            metrics_cache=metrics_cache,
            dataset_manifest_sha256=ds_sha,
            mask_contract_sha256=mk_sha,
            eval_code_sha256=ec_sha,
        )
        finalist_runs.append(f_rec)

    training_runs_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "test_eval_count": 0,
        "binding_gate_identities": gate_info,
        "smoke_preflight": smoke,
        "finalist_config": winning_cfg,
        "seeds": SEEDS,
        "budget_per_seed": {
            "max_epochs": finalist_epochs,
            "steps_per_epoch": finalist_steps_per_epoch,
            "batch_size": 256,
            "samples_per_epoch": finalist_steps_per_epoch * 256,
            "early_stopping_patience": 4,
            "selected_on": "VALIDATION_ONLY",
        },
        "runs": [
            {
                "seed": r["seed"],
                "metric_nature": r["metric_nature"],
                "epochs_run": r["epochs_run"],
                "best_epoch": r["best_epoch"],
                "best_selection_score": r["best_selection_score"],
                "checkpoint_sha256": r["checkpoint_sha256"],
                "parameter_checksum": r["parameter_checksum"],
                "checkpoint_reload_audit": r["checkpoint_reload_audit"],
                "history": r["history"],
                "elapsed_s": r["elapsed_s"],
            }
            for r in finalist_runs
        ],
    }
    write_json_atomic(art_dir / "training_runs.json", training_runs_doc)

    # FASE I: Selecao final em validation
    best_final = max(finalist_runs, key=lambda r: r["best_selection_score"])
    val_eval_sel = best_final["best_validation_eval"]
    min_crit = val_eval_sel["phase_i_check_internal"]

    val_selection_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "selected_on": "VALIDATION_ONLY",
        "test_eval_count": 0,
        "baseline_thresholds": BASELINE_TR_THRESHOLDS_VAL,
        "selected_seed": best_final["seed"],
        "selected_epoch": best_final["best_epoch"],
        "selected_config_name": winning_cfg["name"],
        "selected_checkpoint_sha256": best_final["checkpoint_sha256"],
        "minimum_criteria_check": min_crit,
        "minimum_criteria_passed": min_crit["all_passed"],
        "seed_comparison": [
            {
                "seed": r["seed"],
                "best_epoch": r["best_epoch"],
                "selection_score": r["best_selection_score"],
                "phase_i_check_internal": r["best_validation_eval"]["phase_i_check_internal"],
                "checkpoint_sha256": r["checkpoint_sha256"],
                "parameter_checksum": r["parameter_checksum"],
            }
            for r in finalist_runs
        ],
        "selected_validation_metrics": val_eval_sel,
    }
    write_json_atomic(art_dir / "validation_selection.json", val_selection_doc)

    frozen_cand_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "selected_on": "VALIDATION_ONLY",
        "test_eval_count": 0,
        "config_name": winning_cfg["name"],
        "config": winning_cfg,
        "seed": best_final["seed"],
        "epoch": best_final["best_epoch"],
        "checkpoint_portable_path": to_portable_path(Path(best_final["checkpoint_local_path"]), c_root),
        "checkpoint_sha256": best_final["checkpoint_sha256"],
        "validation_minimum_criteria_passed": min_crit["all_passed"],
        "frozen_for_single_test_evaluation": True,
    }
    write_json_atomic(art_dir / "frozen_candidate.json", frozen_cand_doc)

    return {
        "smoke_passed": smoke["passed"],
        "repair_cycles_used": repair_cycles,
        "selected_seed": best_final["seed"],
        "selected_epoch": best_final["best_epoch"],
        "checkpoint_sha256": best_final["checkpoint_sha256"],
        "validation_minimum_criteria_passed": min_crit["all_passed"],
        "validation_values": min_crit["values"],
    }
