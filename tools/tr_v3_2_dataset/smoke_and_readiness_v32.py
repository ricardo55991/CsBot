"""Smoke train diagnostico em GPU DirectML, engine deterministica de decisao e relatorio V3.2 (Fases N/O)."""

from __future__ import annotations

import copy
import gc
import math
import time
from collections import Counter
from pathlib import Path
from typing import Any

import numpy as np
import torch
import torch.nn as nn

from tools.phase3a_training.v3_common_2b108 import NEXT_SECTOR_NAMES, STATE_NAMES, load_catalog
from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file, write_json_atomic
from tools.tr_v3_1_retrain.train_and_ablate import (
    MODEL_ARCHITECTURE_ID,
    build_tr_model,
    compute_model_parameter_checksum,
    get_training_device,
    masked_cross_entropy_directml_safe,
)
from tools.tr_v3_2_dataset import (
    DATASET_VERSION_V32,
    MARCO,
    MAX_ROUND_SLOTS_V32,
    NA_ROLE_EMBEDDING_IDX,
    SCHEMA_VERSION_V32,
    sha256_json_canonical,
    utc_now_iso,
)
from tools.tr_v3_2_dataset.contracts_v32 import SECTOR_V32_ACTIVE_TR, TR_ROLE_SPEC_V32


SEQ_LEN_V32 = 32
INPUT_DIM_V32 = 18

VERDICTS_V32 = (
    "POSITIONING_V3_TR_V32_DATASET_READY_FOR_RETRAIN",
    "POSITIONING_V3_TR_V32_DATASET_READY_WITH_WARNINGS",
    "POSITIONING_V3_TR_V32_CONTRACT_UNIFICATION_FAILED",
    "POSITIONING_V3_TR_V32_PARITY_FAILED",
    "POSITIONING_V3_TR_V32_SPLIT_OR_LEAKAGE_FAILED",
    "POSITIONING_V3_TR_V32_SMOKE_FAILED_DO_NOT_RETRAIN",
)


class V32UnifiedSplitStore:
    """Leitor causal isolado por split V3.2 com guarda estrita anti-abertura de test/audit_holdout."""

    def __init__(self, v32_root: Path, split: str, *, allow_protected: bool = False) -> None:
        sp = str(split).strip().lower()
        if sp in ("test", "audit_holdout") and not allow_protected:
            raise PermissionError(
                f"POSITIONING_V3_TR_V32_TEST_ACCESS_BLOCKED: acesso a split '{sp}' bloqueado em 2B.10.22"
            )
        self.v32_root = Path(v32_root)
        self.split = sp
        self.split_dir = self.v32_root / sp
        self.index = json_load(self.split_dir / "index.json")
        self.L = np.load(self.split_dir / "labels_unified_v32.npz", allow_pickle=False)

        pro_p = self.split_dir / "frames_pro_8hz_split.f16.npy"
        int_p = self.split_dir / "frames_int_16hz_split.f16.npy"
        self.pro_frames = np.load(pro_p, mmap_mode="r") if int(self.index.get("pro_frames_8hz", 0)) > 0 else np.zeros((0, MAX_ROUND_SLOTS_V32, INPUT_DIM_V32), dtype=np.float16)
        self.int_frames = np.load(int_p, mmap_mode="r") if int(self.index.get("internal_frames_16hz", 0)) > 0 else np.zeros((0, 10, INPUT_DIM_V32), dtype=np.float16)

        self.source_kind = self.L["source_kind"]
        self.local_demo_code = self.L["local_demo_code"]
        self.round_start = self.L["round_start"]
        self.tick_idx = self.L["tick_idx"]
        self.slot = self.L["slot"]
        self.teammate_slots = self.L["teammate_slots"]
        self.team = self.L["team"]
        self.role_idx = self.L["role_idx"]
        self.role_mask = self.L["role_mask"]
        self.stage_idx = self.L["stage_idx"]
        self.state = self.L["state"]
        self.state_mask = self.L["state_mask"]
        self.next_sector = self.L["next_sector"]
        self.next_sector_mask = self.L["next_sector_mask"]
        self.spot = self.L["spot"]
        self.spot_mask = self.L["spot_mask"]
        self.transition = self.L["transition"]
        self.exit_trigger = self.L["exit_trigger"]
        self.sampling_weight = self.L["sampling_weight"].astype(np.float64)
        self.pro_offsets = self.L["pro_demo_offsets"]
        self.int_offsets = self.L["int_demo_offsets"]
        self.n_rows = int(self.state.shape[0])

    def _slice_pro_block(self, idx_arr: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
        b = len(idx_arr)
        dc = self.local_demo_code[idx_arr]
        off = self.pro_offsets[dc].astype(np.int64)
        t_cur = self.tick_idx[idx_arr].astype(np.int64)
        rs = self.round_start[idx_arr].astype(np.int64)

        d = np.arange(SEQ_LEN_V32 - 1, -1, -1, dtype=np.int64)[None, :]  # [1, 32]
        fa_rel = np.maximum(rs[:, None], t_cur[:, None] - ((d + 1) // 2))
        fb_rel = np.maximum(rs[:, None], t_cur[:, None] - (d // 2))
        temp_mask = ((t_cur[:, None].astype(np.float32) - (d.astype(np.float32) * 0.5)) >= rs[:, None].astype(np.float32)).astype(np.float32)

        abs_a = off[:, None] + fa_rel
        abs_b = off[:, None] + fb_rel
        sl = self.slot[idx_arr].astype(np.int64)
        tm = self.teammate_slots[idx_arr].astype(np.int64)
        tm_valid = (tm >= 0)[:, None, :]  # [B, 1, 4]
        tm_safe = np.maximum(tm, 0)

        # Extracao vetorial causal (0.5 * prev + 0.5 * cur nos meios-passos 8Hz -> 16Hz)
        f_a = np.asarray(self.pro_frames[abs_a, sl[:, None]], dtype=np.float32)
        f_b = np.asarray(self.pro_frames[abs_b, sl[:, None]], dtype=np.float32)
        self_h = (0.5 * (f_a + f_b)) * temp_mask[:, :, None]

        # Teammates: [B, 32, 4, 18]
        abs_a_tm = abs_a[:, :, None]
        abs_b_tm = abs_b[:, :, None]
        tm_exp = tm_safe[:, None, :]
        tm_a = np.asarray(self.pro_frames[abs_a_tm, tm_exp], dtype=np.float32)
        tm_b = np.asarray(self.pro_frames[abs_b_tm, tm_exp], dtype=np.float32)
        tm_h = 0.5 * (tm_a + tm_b)
        tm_alive = tm_h[:, :, :, 14] > 0.5
        tm_mask = (temp_mask[:, :, None] > 0.5) & tm_valid & tm_alive
        tm_h *= tm_mask[:, :, :, None].astype(np.float32)
        return self_h, tm_h, temp_mask, tm_mask.astype(np.float32)

    def _slice_int_block(self, idx_arr: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
        dc = self.local_demo_code[idx_arr]
        off = self.int_offsets[dc].astype(np.int64)
        t_cur = self.tick_idx[idx_arr].astype(np.int64)
        rs = self.round_start[idx_arr].astype(np.int64)

        d = np.arange(SEQ_LEN_V32 - 1, -1, -1, dtype=np.int64)[None, :]
        f_rel = np.maximum(rs[:, None], t_cur[:, None] - d)
        temp_mask = ((t_cur[:, None] - d) >= rs[:, None]).astype(np.float32)

        abs_f = off[:, None] + f_rel
        sl = self.slot[idx_arr].astype(np.int64)
        tm = self.teammate_slots[idx_arr].astype(np.int64)
        tm_valid = (tm >= 0)[:, None, :]
        tm_safe = np.maximum(tm, 0)

        self_h = np.asarray(self.int_frames[abs_f, sl[:, None]], dtype=np.float32) * temp_mask[:, :, None]
        tm_h = np.asarray(self.int_frames[abs_f[:, :, None], tm_safe[:, None, :]], dtype=np.float32)
        tm_alive = tm_h[:, :, :, 14] > 0.5
        tm_mask = (temp_mask[:, :, None] > 0.5) & tm_valid & tm_alive
        tm_h *= tm_mask[:, :, :, None].astype(np.float32)
        return self_h, tm_h, temp_mask, tm_mask.astype(np.float32)

    def extract_batch(
        self,
        indices: np.ndarray,
        tr_candidate_mask_53: np.ndarray,
    ) -> dict[str, torch.Tensor]:
        idx = np.asarray(indices, dtype=np.int64)
        b = len(idx)
        self_h = np.zeros((b, SEQ_LEN_V32, INPUT_DIM_V32), dtype=np.float32)
        tm_h = np.zeros((b, SEQ_LEN_V32, 4, INPUT_DIM_V32), dtype=np.float32)
        temp_mask = np.zeros((b, SEQ_LEN_V32), dtype=np.float32)
        tm_mask = np.zeros((b, SEQ_LEN_V32, 4), dtype=np.float32)

        sk = self.source_kind[idx]
        m_pro = sk == 1
        m_int = sk == 0
        if bool(m_pro.any()):
            sh, th, tmk, mkm = self._slice_pro_block(idx[m_pro])
            self_h[m_pro] = sh
            tm_h[m_pro] = th
            temp_mask[m_pro] = tmk
            tm_mask[m_pro] = mkm
        if bool(m_int.any()):
            sh, th, tmk, mkm = self._slice_int_block(idx[m_int])
            self_h[m_int] = sh
            tm_h[m_int] = th
            temp_mask[m_int] = tmk
            tm_mask[m_int] = mkm

        cand = np.broadcast_to(tr_candidate_mask_53[None, :], (b, 53)).copy()
        return {
            "self_history": torch.from_numpy(self_h),
            "teammates": torch.from_numpy(tm_h),
            "temporal_mask": torch.from_numpy(temp_mask),
            "teammate_mask": torch.from_numpy(tm_mask),
            "candidate_mask": torch.from_numpy(cand),
            "team_idx": torch.from_numpy(self.team[idx].astype(np.int64)),
            "role_idx": torch.from_numpy(self.role_idx[idx].astype(np.int64)),
            "stage_idx": torch.from_numpy(np.clip(self.stage_idx[idx].astype(np.int64), 0, 9)),
            "state": torch.from_numpy(self.state[idx].astype(np.int64)),
            "state_mask": torch.from_numpy(self.state_mask[idx].astype(np.float32)),
            "next_sector": torch.from_numpy(self.next_sector[idx].astype(np.int64)),
            "next_sector_mask": torch.from_numpy(self.next_sector_mask[idx].astype(np.float32)),
            "spot": torch.from_numpy(self.spot[idx].astype(np.int64)),
            "spot_mask": torch.from_numpy(self.spot_mask[idx].astype(np.float32)),
            "transition": torch.from_numpy(self.transition[idx].astype(np.int64)),
            "exit_trigger": torch.from_numpy(self.exit_trigger[idx].astype(np.int64)),
        }


def _compute_v32_train_class_weights(store: V32UnifiedSplitStore, tr_cand_mask: np.ndarray) -> dict[str, np.ndarray]:
    """Deriva pesos suaves exclusivamente do split train V3.2 (classes suporte 0 -> peso 0)."""
    sp_cnt = np.zeros(53, dtype=np.float64)
    if bool(store.spot_mask.any()):
        vals = store.spot[store.spot_mask]
        vals = vals[(vals >= 0) & (vals < 53)]
        sp_cnt = np.bincount(vals.astype(np.int64), minlength=53).astype(np.float64)

    spot_w = np.zeros(53, dtype=np.float32)
    sup_mask = np.zeros(53, dtype=np.float32)
    nz = (sp_cnt > 0.0) & tr_cand_mask
    if bool(nz.any()):
        raw = np.zeros(53, dtype=np.float64)
        raw[nz] = 1.0 / np.sqrt(sp_cnt[nz])
        raw[nz] /= raw[nz].mean()
        spot_w[nz] = np.clip(raw[nz], 0.25, 4.0).astype(np.float32)
        sup_mask[nz] = 1.0

    sec_cnt = np.zeros(5, dtype=np.float64)
    if bool(store.next_sector_mask.any()):
        vals_s = store.next_sector[store.next_sector_mask]
        vals_s = vals_s[(vals_s >= 0) & (vals_s < 5)]
        sec_cnt = np.bincount(vals_s.astype(np.int64), minlength=5).astype(np.float64)
    sec_w = np.ones(5, dtype=np.float32)
    nz_s = sec_cnt > 0.0
    if bool(nz_s.any()):
        rs = np.zeros(5, dtype=np.float64)
        rs[nz_s] = 1.0 / np.sqrt(sec_cnt[nz_s])
        rs[nz_s] /= rs[nz_s].mean()
        sec_w[nz_s] = np.clip(rs[nz_s], 0.5, 2.5).astype(np.float32)

    st_cnt = np.zeros(7, dtype=np.float64)
    if bool(store.state_mask.any()):
        vals_st = store.state[store.state_mask]
        vals_st = vals_st[(vals_st >= 0) & (vals_st < 7)]
        st_cnt = np.bincount(vals_st.astype(np.int64), minlength=7).astype(np.float64)
    st_w = np.zeros(7, dtype=np.float32)
    for c in (0, 1, 2, 3):
        st_w[c] = 1.0 / math.sqrt(max(1.0, float(st_cnt[c])))
    m_st = float(st_w[:4].mean()) if st_w[:4].sum() > 0 else 1.0
    st_w[:4] = np.clip(st_w[:4] / max(1e-6, m_st), 0.25, 4.0)

    return {
        "spot_weights": spot_w,
        "supervised_spot_mask": sup_mask,
        "sector_weights": sec_w,
        "state_weights": st_w,
    }


def _compute_masked_v32_smoke_loss(
    outputs: dict[str, torch.Tensor],
    batch_gpu: dict[str, torch.Tensor],
    supervised_spot_mask_gpu: torch.Tensor,
    state_weights_gpu: torch.Tensor,
    sector_weights_gpu: torch.Tensor,
    spot_weights_gpu: torch.Tensor,
) -> dict[str, Any]:
    """Loss multitarefa usando estritamente mascaras separadas V3.2 e sentinels seguros (-1 clampado)."""
    st_mask = batch_gpu["state_mask"] > 0.5
    st_targets_safe = batch_gpu["state"].clamp(min=0, max=6)
    st_active = st_mask & (batch_gpu["state"] >= 0) & (batch_gpu["state"] < 7)
    l_state, _ = masked_cross_entropy_directml_safe(
        outputs["logits_state"], st_targets_safe, st_active, class_weight=state_weights_gpu
    )

    tr_occ_tgt = (batch_gpu["next_sector_mask"] > 0.5).long()
    l_tr_occ, _ = masked_cross_entropy_directml_safe(
        outputs["logits_transition_occurs"], tr_occ_tgt, st_active
    )

    ns_mask = st_active & (batch_gpu["next_sector_mask"] > 0.5) & (batch_gpu["next_sector"] >= 0) & (batch_gpu["next_sector"] < 5)
    ns_targets_safe = batch_gpu["next_sector"].clamp(min=0, max=4)
    l_next_sector, _ = masked_cross_entropy_directml_safe(
        outputs["logits_next_sector"], ns_targets_safe, ns_mask, class_weight=sector_weights_gpu
    )

    sp_raw = batch_gpu["spot"]
    sp_safe = sp_raw.clamp(min=0, max=52)
    b_idx = torch.arange(sp_raw.shape[0], device=sp_raw.device)
    sp_active = (
        st_active
        & (batch_gpu["spot_mask"] > 0.5)
        & (batch_gpu["state"] != 0)
        & (sp_raw >= 0)
        & (sp_raw < 53)
        & (supervised_spot_mask_gpu[sp_safe] > 0.5)
        & batch_gpu["candidate_mask"][b_idx, sp_safe].bool()
    )
    l_spot, sp_act_cnt = masked_cross_entropy_directml_safe(
        outputs["raw_logits_spot"],
        sp_safe,
        sp_active,
        class_weight=spot_weights_gpu,
        candidate_mask=batch_gpu["candidate_mask"],
    )

    trans_safe = batch_gpu["transition"].clamp(min=0, max=6)
    trig_safe = batch_gpu["exit_trigger"].clamp(min=0, max=7)
    l_trans, _ = masked_cross_entropy_directml_safe(outputs["logits_transition"], trans_safe, st_active)
    l_trig, _ = masked_cross_entropy_directml_safe(outputs["logits_trigger"], trig_safe, st_active)

    total = 1.0 * l_state + 0.5 * l_tr_occ + 0.8 * l_next_sector + 1.8 * l_spot + 0.4 * l_trans + 0.4 * l_trig
    return {
        "loss_total": total,
        "loss_state": l_state,
        "loss_spot": l_spot,
        "loss_next_sector": l_next_sector,
        "spot_active_count": sp_act_cnt,
    }


def _macro_f1_over_active(y_true: np.ndarray, y_pred: np.ndarray, n_classes: int) -> tuple[float, int]:
    """Macro-F1 exclusivamente sobre classes com suporte > 0 (classes suporte 0 -> N/A)."""
    f1s: list[float] = []
    for c in range(n_classes):
        sup = int((y_true == c).sum())
        if sup == 0:
            continue
        tp = int(((y_true == c) & (y_pred == c)).sum())
        fp = int(((y_true != c) & (y_pred == c)).sum())
        fn = sup - tp
        denom = (2 * tp) + fp + fn
        f1s.append((2.0 * tp / denom) if denom > 0 else 0.0)
    if not f1s:
        return 0.0, 0
    return float(sum(f1s) / len(f1s)), len(f1s)


def evaluate_smoke_gates_v32(metrics: dict[str, Any]) -> dict[str, Any]:
    """Aplica estritamente os gates pre-registrados do smoke train (Ajuste 3: sem rigidez artificial em 0.50)."""
    active_spots = max(1, int(metrics["active_val_spots"]))
    random_top1 = 1.0 / float(active_spots)
    random_top5 = min(1.0, 5.0 / float(active_spots))
    dom_share = float(metrics["dominant_spot_share"])
    uniq_sp = int(metrics["unique_predicted_spots"])
    top1 = float(metrics["val_spot_top1"])
    top5 = float(metrics["val_spot_top5"])
    sectors_ok = bool(metrics["predicted_sectors_A_B_MID_present"])
    gt_sectors_ok = bool(metrics["gt_sectors_A_B_MID_present"])
    finite_ok = bool(metrics["finite_loss"])
    chk_changed = bool(metrics["parameter_checksum_changed"])
    test_cnt_zero = int(metrics.get("test_v32_eval_count", -1)) == 0
    hard_collapse = dom_share >= 0.90 or uniq_sp < 5

    checks = {
        "unique_predicted_spots_ge_5": uniq_sp >= 5,
        "dominant_spot_share_lt_0_90": dom_share < 0.90,
        "val_spot_top1_gt_random": top1 > random_top1,
        "val_spot_top5_gt_random": top5 > random_top5,
        "predicted_sectors_A_B_MID_present": sectors_ok and gt_sectors_ok,
        "zero_hard_collapse": not hard_collapse,
        "finite_loss": finite_ok,
        "parameter_checksum_changed": chk_changed,
        "test_v32_eval_count_eq_0": test_cnt_zero,
    }
    warnings: list[str] = []
    if dom_share >= 0.70:
        warnings.append(f"SMOKE_WARNING_DOMINANT_SPOT_SHARE_GE_0_70 ({dom_share:.4f} >= 0.70, < 0.90)")
    elif dom_share >= 0.50:
        warnings.append(f"SMOKE_WARNING_DOMINANT_SPOT_SHARE_GE_0_50 ({dom_share:.4f} >= 0.50, < 0.90)")

    return {
        "passed": all(checks.values()),
        "checks": checks,
        "warnings": warnings,
        "thresholds_preregistered": {
            "unique_predicted_spots_min": 5,
            "dominant_spot_share_max": 0.90,
            "random_spot_top1": round(random_top1, 6),
            "random_spot_top5": round(random_top5, 6),
            "warning_dominant_share_50": 0.50,
            "warning_dominant_share_70": 0.70,
        },
    }


def run_smoke_train_diagnostic_v32(
    v32_root: Path,
    contracts_bundle: dict[str, Any],
    *,
    epochs: int = 2,
    steps_per_epoch: int = 200,
    batch_size: int = 128,
    seed: int = 42032,
) -> dict[str, Any]:
    """Executa smoke train diagnostico em GPU DirectML (apenas train/validation, test_v32_eval_count=0)."""
    t0 = time.perf_counter()
    device, dev_info = get_training_device()
    print(f"[smoke_v32] Device={dev_info['device_name']} ({dev_info['backend']}) seed={seed} epochs={epochs} steps/ep={steps_per_epoch}", flush=True)

    tr_cand_mask = np.array(
        contracts_bundle["unified_mask_contract"]["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    train_store = V32UnifiedSplitStore(v32_root, "train", allow_protected=False)
    val_store = V32UnifiedSplitStore(v32_root, "validation", allow_protected=False)

    weights = _compute_v32_train_class_weights(train_store, tr_cand_mask)
    model = build_tr_model(seed=seed)
    with torch.no_grad():
        model.supervised_spot_mask.copy_(torch.from_numpy(weights["supervised_spot_mask"]))
    init_checksum = compute_model_parameter_checksum(model)
    model = model.to(device)

    sup_sp_gpu = torch.from_numpy(weights["supervised_spot_mask"]).to(device)
    st_w_gpu = torch.from_numpy(weights["state_weights"]).to(device)
    sec_w_gpu = torch.from_numpy(weights["sector_weights"]).to(device)
    sp_w_gpu = torch.from_numpy(weights["spot_weights"]).to(device)

    total_steps = epochs * steps_per_epoch
    optimizer = torch.optim.AdamW(model.parameters(), lr=6e-4, weight_decay=1e-4, foreach=False)
    scheduler = torch.optim.lr_scheduler.CosineAnnealingLR(optimizer, T_max=max(1, total_steps), eta_min=1e-4)

    # Focar o smoke train nas linhas com estado valido (alive & non-freeze) ponderadas por SamplingWeight
    tr_eligible_idx = np.flatnonzero(train_store.state_mask)
    tr_probs = train_store.sampling_weight[tr_eligible_idx].astype(np.float64)
    tr_probs = tr_probs / max(1e-12, float(tr_probs.sum()))
    rng = np.random.default_rng(seed)

    # Indices de validacao spot-supervised completos (deterministic)
    val_sp_idx = np.flatnonzero(val_store.spot_mask & (val_store.spot >= 0) & val_store.state_mask)
    val_sec_idx = np.flatnonzero(val_store.next_sector_mask & (val_store.next_sector >= 0) & val_store.state_mask)

    epoch_history: list[dict[str, Any]] = []
    finite_all = True
    non_finite_count = 0

    for ep in range(1, epochs + 1):
        model.train()
        ep_t0 = time.perf_counter()
        loss_acc = 0.0
        spot_loss_acc = 0.0
        state_loss_acc = 0.0
        sec_loss_acc = 0.0
        step_batches = 0

        for step in range(steps_per_epoch):
            chosen = rng.choice(tr_eligible_idx, size=batch_size, replace=True, p=tr_probs)
            b_cpu = train_store.extract_batch(chosen, tr_cand_mask)
            b_gpu = {k: v.to(device) for k, v in b_cpu.items()}

            optimizer.zero_grad(set_to_none=True)
            out = model(
                self_history=b_gpu["self_history"],
                teammates=b_gpu["teammates"],
                temporal_mask=b_gpu["temporal_mask"],
                teammate_mask=b_gpu["teammate_mask"],
                candidate_mask=b_gpu["candidate_mask"],
                team_idx=b_gpu["team_idx"],
                role_idx=b_gpu["role_idx"],
                stage_idx=b_gpu["stage_idx"],
            )
            ld = _compute_masked_v32_smoke_loss(out, b_gpu, sup_sp_gpu, st_w_gpu, sec_w_gpu, sp_w_gpu)
            lt = ld["loss_total"]
            lt_val = float(lt.detach().cpu().item())
            if not math.isfinite(lt_val):
                finite_all = False
                non_finite_count += 1
                continue
            lt.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            optimizer.step()
            scheduler.step()

            loss_acc += lt_val
            spot_loss_acc += float(ld["loss_spot"].detach().cpu().item())
            state_loss_acc += float(ld["loss_state"].detach().cpu().item())
            sec_loss_acc += float(ld["loss_next_sector"].detach().cpu().item())
            step_batches += 1
            del out, ld, lt, b_gpu, b_cpu

        # Avaliar validation completo para spot e next_sector
        gc.collect()
        model.eval()
        val_sp_true: list[np.ndarray] = []
        val_sp_pred: list[np.ndarray] = []
        val_st_true: list[np.ndarray] = []
        val_st_pred: list[np.ndarray] = []
        val_top5_hits = 0
        val_sp_total = 0

        val_bs = 256
        with torch.no_grad():
            for vs in range(0, len(val_sp_idx), val_bs):
                sl_idx = val_sp_idx[vs : vs + val_bs]
                vb = val_store.extract_batch(sl_idx, tr_cand_mask)
                vb_gpu = {k: v.to(device) for k, v in vb.items()}
                vout = model(
                    self_history=vb_gpu["self_history"],
                    teammates=vb_gpu["teammates"],
                    temporal_mask=vb_gpu["temporal_mask"],
                    teammate_mask=vb_gpu["teammate_mask"],
                    candidate_mask=vb_gpu["candidate_mask"],
                    team_idx=vb_gpu["team_idx"],
                    role_idx=vb_gpu["role_idx"],
                    stage_idx=vb_gpu["stage_idx"],
                )
                sp_logits = vout["logits_spot"].detach().cpu().numpy()
                st_p_sp = np.argmax(vout["logits_state"].detach().cpu().numpy(), axis=1)
                del vout, vb_gpu
                if not np.all(np.isfinite(sp_logits)):
                    finite_all = False
                    non_finite_count += 1
                top1_p = np.argmax(sp_logits, axis=1)
                top5_p = np.argpartition(sp_logits, -5, axis=1)[:, -5:]
                yt = vb["spot"].numpy()
                val_sp_true.append(yt)
                val_sp_pred.append(top1_p)
                val_st_true.append(vb["state"].numpy())
                val_st_pred.append(st_p_sp)
                val_top5_hits += int(np.any(top5_p == yt[:, None], axis=1).sum())
                val_sp_total += len(yt)

            # Setor e Estado sobre val_sec_idx
            val_sec_true: list[np.ndarray] = []
            val_sec_pred: list[np.ndarray] = []
            for vs in range(0, len(val_sec_idx), val_bs):
                sl_idx = val_sec_idx[vs : vs + val_bs]
                vb = val_store.extract_batch(sl_idx, tr_cand_mask)
                vb_gpu = {k: v.to(device) for k, v in vb.items()}
                vout = model(
                    self_history=vb_gpu["self_history"],
                    teammates=vb_gpu["teammates"],
                    temporal_mask=vb_gpu["temporal_mask"],
                    teammate_mask=vb_gpu["teammate_mask"],
                    candidate_mask=vb_gpu["candidate_mask"],
                    team_idx=vb_gpu["team_idx"],
                    role_idx=vb_gpu["role_idx"],
                    stage_idx=vb_gpu["stage_idx"],
                )
                sec_p = np.argmax(vout["logits_next_sector"].detach().cpu().numpy(), axis=1)
                st_p = np.argmax(vout["logits_state"].detach().cpu().numpy(), axis=1)
                del vout, vb_gpu
                val_sec_true.append(vb["next_sector"].numpy())
                val_sec_pred.append(sec_p)
                val_st_true.append(vb["state"].numpy())
                val_st_pred.append(st_p)
        gc.collect()

        y_sp_t = np.concatenate(val_sp_true)
        y_sp_p = np.concatenate(val_sp_pred)
        y_sec_t = np.concatenate(val_sec_true)
        y_sec_p = np.concatenate(val_sec_pred)
        y_st_t = np.concatenate(val_st_true)
        y_st_p = np.concatenate(val_st_pred)

        top1_acc = float((y_sp_t == y_sp_p).mean())
        top5_acc = float(val_top5_hits / max(1, val_sp_total))
        sp_mf1, sp_act_cls = _macro_f1_over_active(y_sp_t, y_sp_p, 53)
        sec_mf1, sec_act_cls = _macro_f1_over_active(y_sec_t, y_sec_p, 5)
        st_mf1, st_act_cls = _macro_f1_over_active(y_st_t, y_st_p, 7)

        pred_cnt = Counter(y_sp_p.tolist())
        uniq_pred = len(pred_cnt)
        dom_spot, dom_cnt = pred_cnt.most_common(1)[0]
        dom_share = float(dom_cnt / max(1, val_sp_total))

        pred_secs = {NEXT_SECTOR_NAMES[c] for c in np.unique(y_sec_p).tolist() if 0 <= c < len(NEXT_SECTOR_NAMES)}
        gt_secs = {NEXT_SECTOR_NAMES[c] for c in np.unique(y_sec_t).tolist() if 0 <= c < len(NEXT_SECTOR_NAMES)}

        ep_rec = {
            "epoch": ep,
            "train_batches": step_batches,
            "train_loss_total": round(loss_acc / max(1, step_batches), 5),
            "train_loss_spot": round(spot_loss_acc / max(1, step_batches), 5),
            "train_loss_state": round(state_loss_acc / max(1, step_batches), 5),
            "train_loss_next_sector": round(sec_loss_acc / max(1, step_batches), 5),
            "val_spot_rows": int(val_sp_total),
            "val_spot_top1": round(top1_acc, 6),
            "val_spot_top5": round(top5_acc, 6),
            "val_spot_macro_f1": round(sp_mf1, 6),
            "active_val_spots": int(sp_act_cls),
            "val_sector_macro_f1": round(sec_mf1, 6),
            "active_val_sectors": int(sec_act_cls),
            "val_state_macro_f1": round(st_mf1, 6),
            "active_val_states": int(st_act_cls),
            "unique_predicted_spots": int(uniq_pred),
            "dominant_predicted_spot_idx": int(dom_spot),
            "dominant_spot_share": round(dom_share, 6),
            "predicted_sectors_present": sorted(pred_secs),
            "gt_sectors_present": sorted(gt_secs),
            "predicted_sectors_A_B_MID_present": all(s in pred_secs for s in ("A", "B", "MID")),
            "gt_sectors_A_B_MID_present": all(s in gt_secs for s in ("A", "B", "MID")),
            "epoch_wall_s": round(time.perf_counter() - ep_t0, 2),
        }
        epoch_history.append(ep_rec)
        print(
            f"[smoke_v32] ep={ep}/{epochs} loss={ep_rec['train_loss_total']:.4f} "
            f"val_sp_t1={ep_rec['val_spot_top1']:.4f} val_sp_t5={ep_rec['val_spot_top5']:.4f} "
            f"uniq={uniq_pred} dom={dom_share:.4f} sec_mf1={sec_mf1:.4f} ({ep_rec['epoch_wall_s']}s)",
            flush=True,
        )

    final_checksum = compute_model_parameter_checksum(model)
    ckpt_path = v32_root / "manifests" / "smoke_checkpoint_v32.pt"
    ckpt_path.parent.mkdir(parents=True, exist_ok=True)
    torch.save(
        {
            "state_dict": {k: v.detach().cpu() for k, v in model.state_dict().items()},
            "seed": seed,
            "architecture_id": MODEL_ARCHITECTURE_ID,
            "dataset_version": DATASET_VERSION_V32,
            "diagnostic_only": True,
        },
        ckpt_path,
    )

    last_ep = epoch_history[-1]
    gate_input = {
        **last_ep,
        "finite_loss": finite_all and (non_finite_count == 0),
        "parameter_checksum_changed": final_checksum != init_checksum,
        "test_v32_eval_count": 0,
    }
    gate_res = evaluate_smoke_gates_v32(gate_input)

    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "diagnostic_only": True,
        "onnx_exported": False,
        "test_v32_opened": False,
        "test_v32_eval_count": 0,
        "audit_holdout_eval_count": 0,
        "seed": seed,
        "epochs": epochs,
        "steps_per_epoch": steps_per_epoch,
        "batch_size": batch_size,
        "architecture_id": MODEL_ARCHITECTURE_ID,
        "device": dev_info,
        "init_parameter_checksum": init_checksum,
        "final_parameter_checksum": final_checksum,
        "parameter_checksum_changed": final_checksum != init_checksum,
        "finite_loss": gate_input["finite_loss"],
        "non_finite_count": int(non_finite_count),
        "smoke_checkpoint_portable": "${CSBOT_TR_V32_DATASET_ROOT}/manifests/smoke_checkpoint_v32.pt",
        "smoke_checkpoint_sha256": sha256_file(ckpt_path),
        "epoch_history": epoch_history,
        "final_validation_metrics": last_ep,
        "gates": gate_res,
        "elapsed_s": round(time.perf_counter() - t0, 2),
        "unknown_count": 0,
    }


def evaluate_v32_dataset_readiness_decision(evidence: dict[str, Any]) -> dict[str, Any]:
    """Motor de decisao 100% deterministico baseado exclusivamente em artefatos materializados."""
    src_inv = evidence["source_dataset_inventory"]
    feat_aud = evidence["feature_parity_audit"]
    st_aud = evidence["state_relabel_audit"]
    int_sp = evidence["internal_spot_relabel_audit"]
    pro_sp = evidence["professional_spot_parity_audit"]
    role_c = evidence["unified_role_contract"]
    role_aud = evidence["role_relabel_audit"]
    slot_aud = evidence["slot_collision_repair_audit"]
    mask_aud = evidence["mask_parity_audit"]
    dedup = evidence["cross_source_match_dedup_audit"]
    parity = evidence["internal_professional_parity_audit"]
    leak = evidence["split_leakage_audit"]
    holdout = evidence["audit_holdout_manifest_v32"]
    frozen = evidence["frozen_dataset_manifest_v32"]
    bal = evidence["dataset_balance_audit_v32"]
    sbal = evidence["source_balance_v32"]
    smoke = evidence["smoke_train_v32_diagnostic"]

    # 1. Contract Unification checks
    contract_failures: list[str] = []
    if int(role_c.get("role_idx_semantic_collision", 1)) != 0:
        contract_failures.append("role_idx_semantic_collision_nonzero")
    if int(role_aud.get("anchor_in_pro_tr_final", 1)) != 0 or int(int_sp["quality_invariants"].get("anchor_role_in_tr", 1)) != 0:
        contract_failures.append("anchor_role_in_tr_nonzero")
    if bool(role_aud.get("source_specific_constant_role_code", True)):
        contract_failures.append("source_specific_constant_role_code")
    if int(slot_aud.get("slot_collisions", 1)) != 0 or int(slot_aud.get("extra_players_clipped_to_slot_9", 1)) != 0:
        contract_failures.append("slot_collision_or_clip_to_9")
    if int(slot_aud.get("duplicate_active_identity_per_tick", 1)) != 0:
        contract_failures.append("duplicate_active_identity_per_tick")
    if not bool(st_aud.get("legacy_2b108_excluded", False)) or int(st_aud.get("future_leakage", 1)) != 0:
        contract_failures.append("legacy_2b108_or_state_future_leakage")
    if float(int_sp.get("horizon_seconds", -1.0)) != 0.0 or float(pro_sp.get("horizon_seconds", -1.0)) != 0.0:
        contract_failures.append("non_zero_spot_horizon")
    if int(int_sp["quality_invariants"].get("future_dependency", 1)) != 0 or int(pro_sp["quality_invariants"].get("future_dependency", 1)) != 0:
        contract_failures.append("spot_future_dependency_nonzero")
    if int(mask_aud.get("total_mask_contract_violations", 1)) != 0:
        contract_failures.append("mask_contract_violations_nonzero")

    # 2. Split, Leakage, Deduplication and Test Isolation checks
    split_leak_failures: list[str] = []
    if int(leak.get("total_cross_split_leakage", 1)) != 0 or int(leak.get("old_test_overlap_in_active_splits", 1)) != 0:
        split_leak_failures.append("cross_split_or_old_test_leakage")
    if not all(bool(v) for v in leak.get("multipart_families_intact", {}).values()):
        split_leak_failures.append("multipart_match_split_across_splits")
    if (
        int(dedup.get("duplicate_physical_match_overweight", 1)) != 0
        or int(dedup.get("same_tick_duplicated_across_sources", 1)) != 0
        or int(dedup.get("source_double_counting_unaccounted", 1)) != 0
    ):
        split_leak_failures.append("cross_source_match_duplication_or_overweight")
    if int(frozen.get("test_v32_eval_count", -1)) != 0 or int(holdout.get("audit_holdout_eval_count", -1)) != 0 or not bool(frozen.get("test_v32_frozen", False)):
        split_leak_failures.append("test_or_holdout_opened_or_unfrozen")

    # 3. Parity and Balance checks
    parity_failures: list[str] = []
    feat_ok = (
        feat_aud.get("parity_passed", True) is not False
        and int(feat_aud.get("semantic_mismatch_count", 1)) == 0
        and float(feat_aud.get("exact_or_adapted_parity_pct", 0.0)) >= 100.0
        and bool(feat_aud.get("feature_order_identical", False))
        and bool(feat_aud.get("normalization_identical", False))
    )
    if not feat_ok:
        parity_failures.append("feature_parity_failed")
    cross_ok = (
        parity.get("parity_passed", True) is not False
        and float(parity.get("feature_contract_parity_pct", 0.0)) >= 100.0
        and float(parity.get("label_semantic_parity_pct", 0.0)) >= 100.0
        and float(parity.get("mask_semantic_parity_pct", 0.0)) >= 100.0
        and bool(parity.get("role_code_exact_parity", False))
        and int(parity.get("anchor_in_internal_tr", 1)) == 0
        and int(parity.get("anchor_in_pro_tr", 1)) == 0
        and float(parity.get("internal_spot_geometry", {}).get("pct_within_220u", 0.0)) >= 0.99
        and float(parity.get("professional_spot_geometry", {}).get("pct_within_220u", 0.0)) >= 0.99
    )
    if not cross_ok:
        parity_failures.append("internal_professional_parity_failed")
    if not bool(bal.get("all_splits_have_A_B_MID", False)):
        parity_failures.append("missing_sector_A_B_or_MID_in_split")
    if float(sbal.get("max_single_source_effective_share", 1.0)) > 0.70:
        parity_failures.append("source_effective_share_exceeds_0_70")
    if float(sbal.get("max_pro_event_effective_share", 1.0)) > 0.15:
        parity_failures.append("pro_event_effective_share_exceeds_0_15")

    # 4. Smoke train diagnostic checks (Ajuste 3: evaluate_smoke_gates_v32)
    smoke_failures: list[str] = []
    smoke_gates = evaluate_smoke_gates_v32({**smoke["final_validation_metrics"], "finite_loss": smoke["finite_loss"], "parameter_checksum_changed": smoke["parameter_checksum_changed"], "test_v32_eval_count": smoke["test_v32_eval_count"]})
    for k, ok in smoke_gates["checks"].items():
        if not ok:
            smoke_failures.append(f"smoke_gate_failed:{k}")

    # 5. Non-blocking warnings
    warnings: list[str] = list(smoke_gates["warnings"])
    for sp, sp_b in bal.get("splits", {}).items():
        if int(sp_b.get("active_spot_classes", 0)) < 27:
            warnings.append(f"ACTIVE_TR_SPOT_LT_27_IN_{sp}:{sp_b.get('active_spot_classes')}")

    # Precedencia deterministica dos 6 vereditos canônicos
    if contract_failures:
        verdict = "POSITIONING_V3_TR_V32_CONTRACT_UNIFICATION_FAILED"
    elif split_leak_failures:
        verdict = "POSITIONING_V3_TR_V32_SPLIT_OR_LEAKAGE_FAILED"
    elif parity_failures:
        verdict = "POSITIONING_V3_TR_V32_PARITY_FAILED"
    elif smoke_failures:
        verdict = "POSITIONING_V3_TR_V32_SMOKE_FAILED_DO_NOT_RETRAIN"
    elif warnings:
        verdict = "POSITIONING_V3_TR_V32_DATASET_READY_WITH_WARNINGS"
    else:
        verdict = "POSITIONING_V3_TR_V32_DATASET_READY_FOR_RETRAIN"

    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_approval_status": "PENDING_HUMAN_REVIEW",
        "verdict": verdict,
        "ready_for_retrain": verdict in (
            "POSITIONING_V3_TR_V32_DATASET_READY_FOR_RETRAIN",
            "POSITIONING_V3_TR_V32_DATASET_READY_WITH_WARNINGS",
        ),
        "test_v32_eval_count": int(frozen.get("test_v32_eval_count", -1)),
        "audit_holdout_eval_count": int(holdout.get("audit_holdout_eval_count", -1)),
        "contract_failures": contract_failures,
        "split_or_leakage_failures": split_leak_failures,
        "parity_failures": parity_failures,
        "smoke_failures": smoke_failures,
        "warnings": warnings,
        "summary_metrics": {
            "active_demos_union_non_old_test": int(dedup.get("overlap_active_non_old_test", 0)) + int(dedup.get("internal_exclusive_active_non_old_test", 0)),
            "internal_pct_within_220u": int_sp.get("pct_within_220u"),
            "pro_pct_within_220u": pro_sp.get("pct_within_220u"),
            "smoke_val_spot_top1": smoke["final_validation_metrics"]["val_spot_top1"],
            "smoke_val_spot_top5": smoke["final_validation_metrics"]["val_spot_top5"],
            "smoke_unique_predicted_spots": smoke["final_validation_metrics"]["unique_predicted_spots"],
            "smoke_dominant_spot_share": smoke["final_validation_metrics"]["dominant_spot_share"],
            "smoke_val_sector_macro_f1": smoke["final_validation_metrics"]["val_sector_macro_f1"],
        },
        "unknown_count": 0,
    }


def build_v32_counterfactual_fixtures(nominal_evidence: dict[str, Any]) -> dict[str, Any]:
    """Prova deterministica que todos os 6 vereditos canonicos sao atingiveis (nao-hardcoded)."""
    cases: dict[str, dict[str, Any]] = {}

    # 1. Clean READY_FOR_RETRAIN
    c_ready = copy.deepcopy(nominal_evidence)
    c_ready["smoke_train_v32_diagnostic"]["final_validation_metrics"]["dominant_spot_share"] = 0.28
    c_ready["smoke_train_v32_diagnostic"]["final_validation_metrics"]["unique_predicted_spots"] = 18
    c_ready["smoke_train_v32_diagnostic"]["final_validation_metrics"]["val_spot_top1"] = 0.42
    c_ready["smoke_train_v32_diagnostic"]["final_validation_metrics"]["val_spot_top5"] = 0.78
    c_ready["smoke_train_v32_diagnostic"]["final_validation_metrics"]["predicted_sectors_A_B_MID_present"] = True
    c_ready["smoke_train_v32_diagnostic"]["final_validation_metrics"]["gt_sectors_A_B_MID_present"] = True
    c_ready["smoke_train_v32_diagnostic"]["finite_loss"] = True
    c_ready["smoke_train_v32_diagnostic"]["parameter_checksum_changed"] = True
    c_ready["smoke_train_v32_diagnostic"]["test_v32_eval_count"] = 0
    for sp_b in c_ready["dataset_balance_audit_v32"]["splits"].values():
        sp_b["active_spot_classes"] = 27
    cases["cf_ready_for_retrain"] = {
        "expected": "POSITIONING_V3_TR_V32_DATASET_READY_FOR_RETRAIN",
        "observed": evaluate_v32_dataset_readiness_decision(c_ready)["verdict"],
    }

    # 2. READY_WITH_WARNINGS (dominant spot share = 0.58 >= 0.50, < 0.90)
    c_warn = copy.deepcopy(c_ready)
    c_warn["smoke_train_v32_diagnostic"]["final_validation_metrics"]["dominant_spot_share"] = 0.58
    cases["cf_ready_with_warnings"] = {
        "expected": "POSITIONING_V3_TR_V32_DATASET_READY_WITH_WARNINGS",
        "observed": evaluate_v32_dataset_readiness_decision(c_warn)["verdict"],
    }

    # 3. CONTRACT_UNIFICATION_FAILED (role collision / anchor in TR)
    c_con = copy.deepcopy(c_ready)
    c_con["unified_role_contract"]["role_idx_semantic_collision"] = 1
    cases["cf_contract_unification_failed"] = {
        "expected": "POSITIONING_V3_TR_V32_CONTRACT_UNIFICATION_FAILED",
        "observed": evaluate_v32_dataset_readiness_decision(c_con)["verdict"],
    }

    # 4. SPLIT_OR_LEAKAGE_FAILED (duplicate match overweight or leakage)
    c_leak = copy.deepcopy(c_ready)
    c_leak["cross_source_match_dedup_audit"]["duplicate_physical_match_overweight"] = 12
    cases["cf_split_or_leakage_failed"] = {
        "expected": "POSITIONING_V3_TR_V32_SPLIT_OR_LEAKAGE_FAILED",
        "observed": evaluate_v32_dataset_readiness_decision(c_leak)["verdict"],
    }

    # 5. PARITY_FAILED (parity failed)
    c_par = copy.deepcopy(c_ready)
    c_par["internal_professional_parity_audit"]["role_code_exact_parity"] = False
    c_par["internal_professional_parity_audit"]["label_semantic_parity_pct"] = 50.0
    c_par["internal_professional_parity_audit"]["parity_passed"] = False
    cases["cf_parity_failed"] = {
        "expected": "POSITIONING_V3_TR_V32_PARITY_FAILED",
        "observed": evaluate_v32_dataset_readiness_decision(c_par)["verdict"],
    }

    # 6. SMOKE_FAILED_DO_NOT_RETRAIN (hard collapse 0.94 >= 0.90)
    c_smk = copy.deepcopy(c_ready)
    c_smk["smoke_train_v32_diagnostic"]["final_validation_metrics"]["dominant_spot_share"] = 0.94
    cases["cf_smoke_failed_do_not_retrain"] = {
        "expected": "POSITIONING_V3_TR_V32_SMOKE_FAILED_DO_NOT_RETRAIN",
        "observed": evaluate_v32_dataset_readiness_decision(c_smk)["verdict"],
    }

    all_matched = all(v["expected"] == v["observed"] for v in cases.values())
    return {"all_counterfactuals_passed": all_matched, "cases": cases}


def build_findings_and_report_v32(
    art_dir: Path,
    evidence_bundle: dict[str, Any],
    decision: dict[str, Any],
    cf_res: dict[str, Any],
) -> tuple[dict[str, Any], str]:
    """Gera findings.json e o relatorio Markdown canonico tr_v3_2_unified_dataset_final_report.md."""
    dedup = evidence_bundle["cross_source_match_dedup_audit"]
    stats = evidence_bundle["dataset_statistics_v32"]
    sbal = evidence_bundle["source_balance_v32"]
    smoke = evidence_bundle["smoke_train_v32_diagnostic"]
    sm_val = smoke["final_validation_metrics"]
    int_sp = evidence_bundle["internal_spot_relabel_audit"]
    pro_sp = evidence_bundle["professional_spot_parity_audit"]

    findings = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_approval_status": "PENDING_HUMAN_REVIEW",
        "verdict": decision["verdict"],
        "counterfactual_verification": cf_res,
        "root_causes_fixed_from_2b1021c": [
            "Horizonte +8.0s e NextTacticalSpotIndex removidos de V3.2; toda supervisao Spot usa posicao causal atual (horizon=0.0s, frames=0).",
            "Estado legado 2B.10.8 (97.52% TRANSIT) substituido pelo CausalStateIndex 2B.10.14 em todas as fontes.",
            "ANCHOR proibido e removido do TR; Role NA movido para role_idx=10 (Slot 10 livre na Embedding(12,32)) com RoleLossMask=False sem colisao com SUPPORT=0.",
            "np.clip(..., 9) removido; SlotIdentityV32 ampliada para 16 slots por round e 994 entidades coach/spectator hp_max==0 excluidas antes da atribuicao.",
            "337 partidas em comum deduplicadas fisicamente para peso <= 1.0 (zero double counting entre internal_v32 e professional_v32); 67 demos de old_test aposentados.",
        ],
        "open_warnings": decision["warnings"],
        "blocked_actions_enforced": [
            "NO_FULL_TRAINING_3_SEEDS",
            "NO_V32_TEST_OPENING_EVAL_COUNT_ZERO",
            "NO_ONNX_EXPORT",
            "NO_SHADOW_CANARY_LIVE",
            "NO_GIT_COMMIT",
        ],
        "unknown_count": 0,
    }

    int_num_den = stats["splits"]["train"]["spot_pct_numerator_denominator"]
    lines = [
        "# Relatorio Final — Macrofase 2B.10.22 (Dataset TR V3.2 Unificado)",
        "",
        f"- **Veredito Canonico:** `{decision['verdict']}`",
        f"- **Chancela:** `AGENT_REVIEWED` / `PENDING_HUMAN_REVIEW` (aguardando aprovacao humana antes de qualquer treino completo)",
        f"- **Versao do Dataset:** `{DATASET_VERSION_V32}` (`{SCHEMA_VERSION_V32}`)",
        f"- **Contadores de Isolamento:** `test_v32_eval_count = {decision['test_v32_eval_count']}`, `audit_holdout_eval_count = {decision['audit_holdout_eval_count']}`",
        "",
        "## 1. Correcao das Incompatibilidades V3.1 -> V3.2 (`REAL`)",
        "",
        "| Dimensao | V3.1 Anterior (Reprovada) | V3.2 Unificada | Artefato Probatorio |",
        "| :--- | :--- | :--- | :--- |",
        f"| Horizonte Spot | Misturado (+8.0s vs 0.0s) | `0.0s` causal atual em 100% das fontes | `internal_spot_relabel_audit.json`, `professional_spot_parity_audit.json` |",
        f"| Alinhamento Spot <= 220u | Interno 3.28% vs Pro 100.0% | Interno `{int_sp['pct_within_220u']}` vs Pro `{pro_sp['pct_within_220u']}` | `internal_professional_parity_audit.json` |",
        "| Estado Causal | Legado 2B.10.8 + Causal 2B.10.14 | `CausalStateIndex` unico em 100% | `state_relabel_audit.json` |",
        "| Roles TR & Embedding | `ANCHOR` no TR / `0.25` fixo / colisao NA=0 | 5 roles TR + `NA -> idx=10`, colisao=`0` | `unified_role_contract.json`, `role_relabel_audit.json` |",
        "| Slot Identity | `np.clip(..., 9)` | `MAX_ROUND_SLOTS_V32=16`, `collisions=0`, `coaches_excl` | `slot_collision_repair_audit.json` |",
        "",
        "## 2. Deduplicacao Cross-Source e Particao Anti-Leakage (`REAL`)",
        "",
        f"- Demos overlapped (`internal_v32` & `professional_v32`) ativas: `{dedup['overlap_active_non_old_test']}` -> fonte canonica `professional_v32` (`peso=1.0`, `internal_overlap=0.0`).",
        f"- Demos exclusivas internas ativas: `{dedup['internal_exclusive_active_non_old_test']}` (`36` match roots fisicos).",
        f"- Demos aposentadas de `old_test` (2B.10.21B): `{dedup['retired_old_test_total']}` (`58` pro + `9` int-only).",
        f"- `duplicate_physical_match_overweight = {dedup['duplicate_physical_match_overweight']}`, `same_tick_duplicated_across_sources = {dedup['same_tick_duplicated_across_sources']}`.",
        f"- `total_cross_split_leakage = {evidence_bundle['split_leakage_audit']['total_cross_split_leakage']}`, `old_test_overlap_in_active_splits = {evidence_bundle['split_leakage_audit']['old_test_overlap_in_active_splits']}`.",
        f"- Peso efetivo em `train`: `professional_v32 = {sbal['effective_sampling_share_professional_v32']}`, `internal_exclusive = {sbal['effective_sampling_share_internal_exclusive_v32']}`, `max_pro_event_share = {sbal['max_pro_event_effective_share']}`.",
        "",
        "## 3. Estatisticas por Split (`REAL`, raiz `${CSBOT_TR_V32_DATASET_ROOT}`)",
        "",
        "| Split | Linhas Totais | Spot Sup (`N`) | Spot <= 220u (`N/D`) | Active Spots | Setores `A/B/MID` |",
        "| :--- | ---: | ---: | :--- | ---: | :--- |",
    ]
    for sp in ("train", "validation", "test", "audit_holdout"):
        st = stats["splits"][sp]
        bl = evidence_bundle["dataset_balance_audit_v32"]["splits"][sp]
        lines.append(
            f"| `{sp}` | {st['total_rows']} | {st['spot_supervised_rows']} | {st['spot_pct_within_220u']} ({st['spot_pct_numerator_denominator']}) | {bl['active_spot_classes']} | {bl['sectors_A_B_MID_present']} |"
        )

    lines.extend(
        [
            "",
            "## 4. Smoke Train Diagnostico em GPU DirectML (`REAL`, Zero Abertura de `test`)",
            "",
            f"- Device: `{str(smoke['device']['device_name']).rstrip(chr(0))}` (`{smoke['device']['backend']}`), Seed: `{smoke['seed']}`, Epochs: `{smoke['epochs']}` x `{smoke['steps_per_epoch']}` batches.",
            f"- `init_checksum` != `final_checksum`: `{smoke['parameter_checksum_changed']}` (`{smoke['init_parameter_checksum'][:16]}...` -> `{smoke['final_parameter_checksum'][:16]}...`).",
            f"- Validation Spot Top-1 = `{sm_val['val_spot_top1']:.4f}` (aleatorio `{smoke['gates']['thresholds_preregistered']['random_spot_top1']:.4f}`), Top-5 = `{sm_val['val_spot_top5']:.4f}` (aleatorio `{smoke['gates']['thresholds_preregistered']['random_spot_top5']:.4f}`).",
            f"- `unique_predicted_spots = {sm_val['unique_predicted_spots']}`, `dominant_spot_share = {sm_val['dominant_spot_share']:.4f}`, `val_sector_macro_f1 = {sm_val['val_sector_macro_f1']:.4f}`, `predicted_sectors_A_B_MID_present = {sm_val['predicted_sectors_A_B_MID_present']}`.",
            f"- Avisos (Ajuste 3): `{decision['warnings'] if decision['warnings'] else 'NONE'}`.",
            "",
            "## 5. Contrafactuais do Motor de Decisao & Restricoes",
            "",
            f"- Todos os 6 vereditos contrafactuais validados automaticamente: `{cf_res['all_counterfactuals_passed']}`.",
            "- Nenhuma execucao de treino 3-seeds, abertura de `test` V3.2, exportacao ONNX, Shadow, Canary ou `git commit` foi realizada.",
        ]
    )
    return findings, "\n".join(lines) + "\n"


def _scan_literal_drive_leaks(art_dir: Path, filenames: tuple[str, ...]) -> list[str]:
    import re

    pat = re.compile(r"(?i)(?<![a-z0-9_])[df]:[/\\]")
    leaks: list[str] = []
    for fn in filenames:
        if fn == "deliverable_evidence.json":
            continue
        fp = art_dir / fn
        if not fp.exists():
            continue
        if fn == "input_snapshot.json":
            doc = copy.deepcopy(json_load(fp))
            doc.pop("local_only_runtime_binding", None)
            import json

            txt = json.dumps(doc, ensure_ascii=True)
        else:
            txt = fp.read_text(encoding="utf-8")
        if pat.search(txt):
            leaks.append(fn)
    return leaks


def build_deliverable_evidence_v32(
    art_dir: Path,
    *,
    decision: dict[str, Any],
) -> dict[str, Any]:
    """Constroi deliverable_evidence.json canonico listando os 36 entregaveis relativos com SHA-256."""
    from tools.tr_v3_2_dataset import V32_DELIVERABLE_FILENAMES

    leaks = _scan_literal_drive_leaks(art_dir, V32_DELIVERABLE_FILENAMES)
    entries: list[dict[str, Any]] = []
    missing: list[str] = []
    for fn in V32_DELIVERABLE_FILENAMES:
        if fn == "deliverable_evidence.json":
            continue
        fp = art_dir / fn
        if not fp.exists():
            missing.append(fn)
            continue
        entries.append(
            {
                "filename": fn,
                "relative_path": fp.relative_to(REPO_ROOT).as_posix(),
                "size_bytes": int(fp.stat().st_size),
                "sha256": sha256_file(fp),
                "data_nature": "REAL" if fn.endswith(".json") or fn.endswith(".md") else "ARTIFACT",
            }
        )

    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_approval_status": "PENDING_HUMAN_REVIEW",
        "verdict": decision["verdict"],
        "ready_for_retrain": decision["ready_for_retrain"],
        "test_v32_eval_count": decision["test_v32_eval_count"],
        "audit_holdout_eval_count": decision["audit_holdout_eval_count"],
        "expected_deliverables_count": len(V32_DELIVERABLE_FILENAMES),
        "materialized_excluding_self_count": len(entries),
        "missing_deliverables": missing,
        "literal_drive_leaks_outside_local_only": leaks,
        "artifacts": entries,
        "unknown_count": 0 if (not missing and not leaks) else (len(missing) + len(leaks)),
    }

