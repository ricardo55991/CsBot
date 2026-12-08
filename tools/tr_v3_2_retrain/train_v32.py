"""Fases A (Pretrain Check), B (Ablations C0-C6), C (Selecao) e D (3 Seeds) da Macrofase 2B.10.23."""

from __future__ import annotations

import gc
import math
import tempfile
import time
from pathlib import Path
from typing import Any

import numpy as np
import onnxruntime as ort
import torch

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file, verify_protected_hashes, write_json_atomic
from tools.tr_v3_1_retrain.train_and_ablate import (
    MODEL_ARCHITECTURE_ID,
    build_tr_model,
    compute_config_hash,
    compute_model_parameter_checksum,
    get_training_device,
    masked_cross_entropy_directml_safe,
)
from tools.tr_v3_2_dataset import (
    NA_ROLE_EMBEDDING_IDX,
    REPO_V32_ART_DIR,
    count_active_cs2_processes,
    resolve_v32_root,
    sha256_json_canonical,
    utc_now_iso,
)
from tools.tr_v3_2_dataset.smoke_and_readiness_v32 import V32UnifiedSplitStore, _compute_v32_train_class_weights
from . import (
    BASE_PROTECTED_HASHES_JSON,
    DATASET_VERSION,
    DLL_RELEASE_PATH,
    EXPECTED_DATASET_MANIFEST_SHA256,
    EXPECTED_DLL_SHA256,
    MARCO,
    SEEDS_V32,
    V3_BASELINE_ONNX_PATH,
    resolve_v32_corpus_root,
    resolve_v32_train_out_root,
    to_portable_corpus_path,
)
from .eval_v32 import (
    CORE,
    build_cached_eval_slice,
    build_deterministic_round_slice,
    check_minimum_criteria_vs_baseline,
    compact_eval_summary,
    compute_selection_score_v32,
    evaluate_v32_inference_bundle,
    run_onnx_inference_v32,
    run_pytorch_inference_v32,
)


def _compute_masked_v32_loss(
    outputs: dict[str, torch.Tensor],
    batch_gpu: dict[str, torch.Tensor],
    supervised_spot_mask_gpu: torch.Tensor,
    state_weights_gpu: torch.Tensor,
    sector_weights_gpu: torch.Tensor,
    spot_weights_gpu: torch.Tensor,
    cfg: dict[str, Any],
) -> dict[str, torch.Tensor]:
    """Loss multitarefa TR-especializada V3.2 com mascaras separadas e DirectML-safe."""
    st_active = (batch_gpu["state_mask"] > 0.5) & (batch_gpu["state"] >= 0) & (batch_gpu["state"] < 7)
    st_tgt = batch_gpu["state"].clamp(min=0, max=6)
    l_state, _ = masked_cross_entropy_directml_safe(
        outputs["logits_state"], st_tgt, st_active, class_weight=state_weights_gpu
    )

    tr_occ_tgt = (batch_gpu["next_sector_mask"] > 0.5).long()
    l_tr_occ, _ = masked_cross_entropy_directml_safe(
        outputs["logits_transition_occurs"], tr_occ_tgt, st_active
    )

    ns_active = st_active & (batch_gpu["next_sector_mask"] > 0.5) & (batch_gpu["next_sector"] >= 0) & (batch_gpu["next_sector"] < 5)
    ns_tgt = batch_gpu["next_sector"].clamp(min=0, max=4)
    sec_w = sector_weights_gpu if bool(cfg.get("use_weighted_sector", False)) else None
    l_next_sector, _ = masked_cross_entropy_directml_safe(
        outputs["logits_next_sector"], ns_tgt, ns_active, class_weight=sec_w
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
    sp_w = spot_weights_gpu if bool(cfg.get("use_weighted_spot", False)) else None
    l_spot, sp_act_cnt = masked_cross_entropy_directml_safe(
        outputs["raw_logits_spot"],
        sp_safe,
        sp_active,
        class_weight=sp_w,
        label_smoothing=float(cfg.get("spot_label_smoothing", 0.0)),
        candidate_mask=batch_gpu["candidate_mask"] if bool(cfg.get("mask_spot_ce_with_candidate", False)) else None,
    )

    l_trans, _ = masked_cross_entropy_directml_safe(
        outputs["logits_transition"], batch_gpu["transition"].clamp(min=0, max=6), st_active
    )
    l_trig, _ = masked_cross_entropy_directml_safe(
        outputs["logits_trigger"], batch_gpu["exit_trigger"].clamp(min=0, max=7), st_active
    )

    total = (
        float(cfg.get("w_state", 1.0)) * l_state
        + float(cfg.get("w_transition_occurs", 0.5)) * l_tr_occ
        + float(cfg.get("w_next_sector", 0.8)) * l_next_sector
        + float(cfg.get("w_spot", 1.5)) * l_spot
        + float(cfg.get("w_transition", 0.4)) * l_trans
        + float(cfg.get("w_trigger", 0.4)) * l_trig
    )
    return {
        "loss_total": total,
        "loss_state": l_state,
        "loss_next_sector": l_next_sector,
        "loss_spot": l_spot,
        "spot_active_count": sp_act_cnt,
    }


def _compute_train_sampling_weights_v32(
    store_tr: V32UnifiedSplitStore,
    *,
    role_balanced: bool = False,
    spot_class_balanced: bool = False,
    spot_oversample_ratio: float = 0.0,
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Calcula distribuicoes separadas pro/int exclusivamente no train respeitando SamplingWeight e masks."""
    eligible = np.flatnonzero(store_tr.state_mask)
    base_w = store_tr.sampling_weight[eligible].astype(np.float64).copy()

    if role_balanced:
        r_idx = np.clip(store_tr.role_idx[eligible].astype(np.int64), 0, 11)
        r_counts = np.bincount(r_idx, minlength=12).astype(np.float64)
        r_mult = np.ones(12, dtype=np.float64)
        for ri in range(12):
            if r_counts[ri] > 0.0 and ri != NA_ROLE_EMBEDDING_IDX:
                r_mult[ri] = 1.0 / math.sqrt(r_counts[ri])
        nz_r = (r_counts > 0.0) & (np.arange(12) != NA_ROLE_EMBEDDING_IDX)
        if bool(nz_r.any()):
            r_mult[nz_r] /= r_mult[nz_r].mean()
            r_mult = np.clip(r_mult, 0.35, 3.0)
        base_w *= r_mult[r_idx]

    if spot_class_balanced or spot_oversample_ratio > 0.0:
        sp_m = store_tr.spot_mask[eligible] & (store_tr.spot[eligible] >= 0) & (store_tr.spot[eligible] < 53)
        sp_vals = store_tr.spot[eligible][sp_m].astype(np.int64)
        sp_cnt = np.bincount(sp_vals, minlength=53).astype(np.float64)
        sp_mult = np.ones(len(eligible), dtype=np.float64)
        if spot_class_balanced and bool(sp_m.any()):
            cls_mult = np.ones(53, dtype=np.float64)
            nz = sp_cnt > 0.0
            cls_mult[nz] = 1.0 / np.sqrt(sp_cnt[nz])
            cls_mult[nz] /= cls_mult[nz].mean()
            cls_mult[nz] = np.clip(cls_mult[nz], 0.35, 3.5)
            sp_mult[sp_m] *= cls_mult[sp_vals]
        if spot_oversample_ratio > 0.0 and bool(sp_m.any()):
            cur_sp_share = float(base_w[sp_m].sum() / max(1e-12, float(base_w.sum())))
            if cur_sp_share < spot_oversample_ratio:
                scale = (spot_oversample_ratio / (1.0 - spot_oversample_ratio)) * ((1.0 - cur_sp_share) / max(1e-6, cur_sp_share))
                sp_mult[sp_m] *= min(scale, 12.0)
        base_w *= sp_mult

    is_pro = store_tr.source_kind[eligible] == 1
    pro_idx = eligible[is_pro]
    int_idx = eligible[~is_pro]
    p_pro = base_w[is_pro]
    p_int = base_w[~is_pro]
    p_pro = p_pro / max(1e-12, float(p_pro.sum()))
    p_int = p_int / max(1e-12, float(p_int.sum()))
    return pro_idx, p_pro, int_idx, p_int


def run_phase_a_pretrain_check(
    art_dir: Path,
    v32_root: Path,
    corpus_root: Path,
) -> dict[str, Any]:
    """FASE A: Valida hashes congelados, cs2=0, DirectML grad/save/load/optimizer e losses mascaradas."""
    print("[2B.10.23][FASE A] Executando pretrain check completo...", flush=True)
    prot_res = verify_protected_hashes(BASE_PROTECTED_HASHES_JSON, REPO_ROOT)
    dll_sha = sha256_file(DLL_RELEASE_PATH)
    dll_ok = dll_sha == EXPECTED_DLL_SHA256
    cs2_procs = count_active_cs2_processes()

    # Verificar manifest dataset V3.2 e todos os shards no disco
    fm_path = REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json"
    fm_sha = sha256_file(fm_path)
    fm_doc = json_load(fm_path)
    fm_sha_ok = fm_sha == EXPECTED_DATASET_MANIFEST_SHA256
    test_cnt_zero = int(fm_doc.get("test_v32_eval_count", -1)) == 0

    inv_doc = json_load(REPO_V32_ART_DIR / "shard_inventory_v32.json")
    shard_mismatches: list[str] = []
    for rec in inv_doc["files"]:
        fp = v32_root / rec["split"] / rec["file"]
        if (not fp.exists()) or (sha256_file(fp) != rec["sha256"]):
            shard_mismatches.append(f"{rec['split']}/{rec['file']}")

    schema_mismatches: list[str] = []
    for cname, exp_h in fm_doc["contract_sha256"].items():
        got_h = sha256_json_canonical(json_load(REPO_V32_ART_DIR / f"{cname}.json"))
        if got_h != exp_h:
            schema_mismatches.append(cname)

    # Smoke DirectML: parity CPU vs DirectML em loss mascarada, active_count=0, grad flow, optimizer step e save/load
    device, dev_info = get_training_device()
    torch.manual_seed(42099)
    logits_cpu = torch.randn((16, 53), dtype=torch.float32, requires_grad=True)
    tgt_cpu = torch.randint(0, 53, (16,), dtype=torch.long)
    mask_partial = torch.tensor([True, False] * 8, dtype=torch.bool)
    mask_zero = torch.zeros(16, dtype=torch.bool)
    cw_cpu = torch.linspace(0.5, 1.5, 53, dtype=torch.float32)

    l_cpu, cnt_cpu = masked_cross_entropy_directml_safe(logits_cpu, tgt_cpu, mask_partial, class_weight=cw_cpu)
    l_cpu.backward()
    g_cpu = logits_cpu.grad.detach().clone()

    logits_dml = logits_cpu.detach().to(device).requires_grad_(True)
    l_dml, cnt_dml = masked_cross_entropy_directml_safe(
        logits_dml, tgt_cpu.to(device), mask_partial.to(device), class_weight=cw_cpu.to(device)
    )
    l_dml.backward()
    g_dml = logits_dml.grad.detach().cpu()

    loss_diff = float(abs(float(l_cpu.detach().item()) - float(l_dml.detach().cpu().item())))
    grad_diff = float(torch.max(torch.abs(g_cpu - g_dml)).item())
    inactive_grad_max = float(torch.max(torch.abs(g_dml[~mask_partial])).item())

    l_zero_dml, cnt_zero_dml = masked_cross_entropy_directml_safe(
        logits_dml, tgt_cpu.to(device), mask_zero.to(device), class_weight=cw_cpu.to(device)
    )
    zero_connected_ok = bool(torch.isfinite(l_zero_dml.detach().cpu()).item()) and cnt_zero_dml == 0 and l_zero_dml.requires_grad

    # Grad flow + save/load + optimizer update em batch real de train
    tr_cand_mask = np.array(
        json_load(REPO_V32_ART_DIR / "unified_mask_contract.json")["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    tr_store = V32UnifiedSplitStore(v32_root, "train", allow_protected=False)
    cw_tr = _compute_v32_train_class_weights(tr_store, tr_cand_mask)

    model = build_tr_model(seed=42099)
    with torch.no_grad():
        model.supervised_spot_mask.copy_(torch.from_numpy(cw_tr["supervised_spot_mask"]))
    chk_init = compute_model_parameter_checksum(model)
    model = model.to(device)
    opt = torch.optim.AdamW(model.parameters(), lr=4e-4, weight_decay=0.01, foreach=False)

    sp_idx = np.flatnonzero(tr_store.spot_mask & tr_store.state_mask & (tr_store.spot >= 0))
    ns_idx = np.flatnonzero(tr_store.next_sector_mask & tr_store.state_mask)
    batch_sel = np.concatenate([sp_idx[:64], ns_idx[:64]])
    b_cpu = tr_store.extract_batch(batch_sel, tr_cand_mask)
    b_gpu = {k: v.to(device) for k, v in b_cpu.items()}

    opt.zero_grad(set_to_none=True)
    out = model(
        b_gpu["self_history"],
        b_gpu["teammates"],
        b_gpu["temporal_mask"],
        b_gpu["teammate_mask"],
        b_gpu["candidate_mask"],
        b_gpu["team_idx"],
        b_gpu["role_idx"],
        b_gpu["stage_idx"],
    )
    ls = _compute_masked_v32_loss(
        out,
        b_gpu,
        torch.from_numpy(cw_tr["supervised_spot_mask"]).to(device),
        torch.from_numpy(cw_tr["state_weights"]).to(device),
        torch.from_numpy(cw_tr["sector_weights"]).to(device),
        torch.from_numpy(cw_tr["spot_weights"]).to(device),
        {"w_state": 1.0, "w_next_sector": 1.0, "w_spot": 2.0, "use_weighted_spot": True},
    )
    lt_val = float(ls["loss_total"].detach().cpu().item())
    ls["loss_total"].backward()

    head_grad_norms = {}
    for nm, param in model.named_parameters():
        if nm.startswith("head_") and param.grad is not None:
            head_grad_norms[nm.split(".")[0]] = max(
                head_grad_norms.get(nm.split(".")[0], 0.0),
                float(param.grad.detach().cpu().norm().item()),
            )
    all_heads_have_grad = len(head_grad_norms) == 6 and all(v > 0.0 and math.isfinite(v) for v in head_grad_norms.values())

    opt.step()
    chk_after = compute_model_parameter_checksum(model)
    opt_mutated = chk_after != chk_init

    with tempfile.TemporaryDirectory() as tmpd:
        ckpt_tmp = Path(tmpd) / "smoke_rt.pt"
        torch.save({"model_state_dict": {k: v.detach().cpu() for k, v in model.state_dict().items()}}, ckpt_tmp)
        m2 = build_tr_model(seed=42099)
        m2.load_state_dict(torch.load(ckpt_tmp, map_location="cpu", weights_only=True)["model_state_dict"])
        save_load_exact = compute_model_parameter_checksum(m2) == chk_after

    del model, m2, b_gpu, out, ls
    gc.collect()

    checks = {
        "protected_hashes_intact": bool(prot_res["all_intact"]),
        "dataset_manifest_sha256_match": fm_sha_ok,
        "shard_inventory_20_of_20_intact": len(shard_mismatches) == 0,
        "schema_contracts_intact": len(schema_mismatches) == 0,
        "dll_sha256_match": dll_ok,
        "cs2_active_processes_eq_0": cs2_procs == 0,
        "test_v32_eval_count_eq_0": test_cnt_zero,
        "masked_ce_loss_diff_le_1e4": loss_diff <= 1e-4 and cnt_cpu == cnt_dml,
        "masked_ce_grad_diff_le_1e4": grad_diff <= 1e-4 and inactive_grad_max == 0.0,
        "masked_ce_zero_active_connected": zero_connected_ok,
        "finite_real_batch_loss": math.isfinite(lt_val),
        "all_6_heads_gradient_flow": all_heads_have_grad,
        "optimizer_mutated_params": opt_mutated,
        "checkpoint_save_load_exact": save_load_exact,
    }
    all_ok = all(checks.values())
    doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "dataset_version": DATASET_VERSION,
        "dataset_manifest_sha256": fm_sha,
        "dll_sha256": dll_sha,
        "cs2_active_processes": cs2_procs,
        "device": dev_info,
        "checks": checks,
        "masked_ce_smoke": {
            "loss_diff": loss_diff,
            "grad_diff": grad_diff,
            "inactive_grad_max": inactive_grad_max,
            "zero_active_connected_ok": zero_connected_ok,
        },
        "head_grad_norms": {k: round(v, 6) for k, v in sorted(head_grad_norms.items())},
        "shard_mismatches": shard_mismatches,
        "schema_mismatches": schema_mismatches,
        "all_passed": all_ok,
        "unknown_count": 0 if all_ok else 1,
    }
    write_json_atomic(art_dir / "pretrain_check.json", doc)
    print(f"[2B.10.23][FASE A] all_passed={all_ok} unknown={doc['unknown_count']} loss_diff={loss_diff:.2e} grad_diff={grad_diff:.2e}", flush=True)
    if not all_ok:
        raise RuntimeError(f"PRETRAIN_CHECK_FAILED: {checks}")
    return doc


def _train_single_run_v32(
    *,
    cfg: dict[str, Any],
    seed: int,
    store_tr: V32UnifiedSplitStore,
    store_val: V32UnifiedSplitStore,
    val_fast_idx: np.ndarray,
    val_fast_cache: dict[str, Any],
    val_off_idx: np.ndarray,
    val_off_cache: dict[str, Any],
    base_val_fast: dict[str, Any],
    base_val_off: dict[str, Any],
    tr_cand_mask: np.ndarray,
    contracts: dict[str, Any],
    class_weights: dict[str, np.ndarray],
    device: torch.device,
    out_dir: Path,
    corpus_root: Path,
    epochs: int,
    steps_per_epoch: int,
    batch_size: int = 128,
) -> dict[str, Any]:
    out_dir.mkdir(parents=True, exist_ok=True)
    summary_p = out_dir / "summary.json"
    ckpt_p = out_dir / "best_checkpoint.pt"
    if summary_p.exists() and ckpt_p.exists():
        prev = json_load(summary_p)
        if prev.get("checkpoint_sha256") == sha256_file(ckpt_p) and prev.get("seed") == seed and prev.get("epochs_completed") == epochs:
            print(f"[skip] Reaproveitando run ja concluido e verificado: {out_dir.name} (seed={seed})", flush=True)
            return prev

    pro_idx, p_pro, int_idx, p_int = _compute_train_sampling_weights_v32(
        store_tr,
        role_balanced=bool(cfg.get("role_balanced", False)),
        spot_class_balanced=bool(cfg.get("spot_class_balanced", False)),
        spot_oversample_ratio=float(cfg.get("spot_oversample_ratio", 0.0)),
    )
    pro_share = float(cfg.get("pro_share", 0.65))
    b_pro = int(round(batch_size * pro_share))
    b_int = batch_size - b_pro

    model = build_tr_model(seed=seed)
    with torch.no_grad():
        model.supervised_spot_mask.copy_(torch.from_numpy(class_weights["supervised_spot_mask"]))
    init_checksum = compute_model_parameter_checksum(model)
    model = model.to(device)

    sup_sp_gpu = torch.from_numpy(class_weights["supervised_spot_mask"]).to(device)
    st_w_gpu = torch.from_numpy(class_weights["state_weights"]).to(device)
    sec_w_gpu = torch.from_numpy(class_weights["sector_weights"]).to(device)
    sp_w_gpu = torch.from_numpy(class_weights["spot_weights"]).to(device)

    opt = torch.optim.AdamW(model.parameters(), lr=float(cfg.get("lr", 4e-4)), weight_decay=0.01, foreach=False)
    total_steps = epochs * steps_per_epoch
    warmup = max(5, int(0.08 * total_steps))

    def _lr_fn(st: int) -> float:
        if st < warmup:
            return float(st + 1) / float(warmup)
        prog = float(st - warmup) / float(max(1, total_steps - warmup))
        return max(0.05, 0.5 * (1.0 + math.cos(math.pi * min(1.0, prog))))

    sched = torch.optim.lr_scheduler.LambdaLR(opt, _lr_fn)
    rng = np.random.default_rng(seed * 1009 + 17)

    best_score = -1e9
    best_ep = 0
    best_val_fast: dict[str, Any] = {}
    history: list[dict[str, Any]] = []
    nonfinite_cnt = 0
    t0 = time.perf_counter()

    for ep in range(1, epochs + 1):
        model.train()
        ep_t0 = time.perf_counter()
        loss_tot_acc = 0.0
        loss_sp_acc = 0.0
        valid_steps = 0

        for _ in range(steps_per_epoch):
            sel_parts = []
            if b_pro > 0:
                sel_parts.append(rng.choice(pro_idx, size=b_pro, replace=True, p=p_pro))
            if b_int > 0:
                sel_parts.append(rng.choice(int_idx, size=b_int, replace=True, p=p_int))
            chosen = np.concatenate(sel_parts, axis=0) if len(sel_parts) > 1 else sel_parts[0]
            rng.shuffle(chosen)

            b_cpu = store_tr.extract_batch(chosen, tr_cand_mask)
            b_gpu = {k: v.to(device) for k, v in b_cpu.items()}
            opt.zero_grad(set_to_none=True)
            out = model(
                b_gpu["self_history"],
                b_gpu["teammates"],
                b_gpu["temporal_mask"],
                b_gpu["teammate_mask"],
                b_gpu["candidate_mask"],
                b_gpu["team_idx"],
                b_gpu["role_idx"],
                b_gpu["stage_idx"],
            )
            ls = _compute_masked_v32_loss(out, b_gpu, sup_sp_gpu, st_w_gpu, sec_w_gpu, sp_w_gpu, cfg)
            lt = ls["loss_total"]
            lt_val = float(lt.detach().cpu().item())
            if not math.isfinite(lt_val):
                nonfinite_cnt += 1
                opt.zero_grad(set_to_none=True)
                del out, ls, lt, b_gpu, b_cpu
                continue
            lt.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            opt.step()
            sched.step()
            loss_tot_acc += lt_val
            loss_sp_acc += float(ls["loss_spot"].detach().cpu().item())
            valid_steps += 1
            del out, ls, lt, b_gpu, b_cpu

        gc.collect()
        inf_fast = run_pytorch_inference_v32(
            model, store_val, val_fast_idx, tr_cand_mask, device, batch_size=256, cached_slice=val_fast_cache
        )
        ev_fast = evaluate_v32_inference_bundle(inf_fast, contracts)
        sc = compute_selection_score_v32(ev_fast, base_val_fast)
        c_comb = ev_fast["combined_tr"]
        ep_row = {
            "epoch": ep,
            "train_loss_total": round(loss_tot_acc / max(1, valid_steps), 5),
            "train_loss_spot": round(loss_sp_acc / max(1, valid_steps), 5),
            "val_fast_score": sc,
            "val_fast_spot_top1": c_comb["spot_top1"],
            "val_fast_spot_top5": c_comb["spot_top5"],
            "val_fast_spot_macro_f1": c_comb["spot_macro_f1"],
            "val_fast_sector_macro_f1": c_comb["sector_macro_f1"],
            "val_fast_proj30": c_comb["projected_per_30_rounds"],
            "val_fast_dom_share": c_comb["dominant_spot_share"],
            "epoch_wall_s": round(time.perf_counter() - ep_t0, 2),
        }
        history.append(ep_row)
        print(
            f"[{cfg['name']}][s={seed}] ep={ep}/{epochs} loss={ep_row['train_loss_total']:.4f} "
            f"sp_t1={c_comb['spot_top1']:.4f} sp_mf1={c_comb['spot_macro_f1']:.4f} "
            f"sec_mf1={c_comb['sector_macro_f1']:.4f} proj30={c_comb['projected_per_30_rounds']:.2f} "
            f"score={sc:.4f} ({ep_row['epoch_wall_s']}s)",
            flush=True,
        )

        # Selecao estritamente por melhor validation score (proibe last-epoch blind selection)
        if sc > best_score:
            best_score = sc
            best_ep = ep
            best_val_fast = compact_eval_summary(ev_fast)
            torch.save(
                {
                    "marco": MARCO,
                    "dataset_version": DATASET_VERSION,
                    "architecture_id": MODEL_ARCHITECTURE_ID,
                    "config": cfg,
                    "seed": seed,
                    "epoch": ep,
                    "supervised_spot_mask": [float(x) for x in class_weights["supervised_spot_mask"].tolist()],
                    "model_state_dict": {k: v.detach().cpu() for k, v in model.state_dict().items()},
                },
                ckpt_p,
            )

    # Recarregar melhor checkpoint congelado em validation oficial (150 pro rounds + int_excl)
    del model
    gc.collect()
    m_best = build_tr_model(seed=seed)
    ck = torch.load(ckpt_p, map_location="cpu", weights_only=True)
    m_best.load_state_dict(ck["model_state_dict"])
    with torch.no_grad():
        m_best.supervised_spot_mask.copy_(torch.from_numpy(class_weights["supervised_spot_mask"]))
    best_param_checksum = compute_model_parameter_checksum(m_best)
    m_best = m_best.to(device)
    inf_off = run_pytorch_inference_v32(
        m_best, store_val, val_off_idx, tr_cand_mask, device, batch_size=256, cached_slice=val_off_cache
    )
    ev_off = evaluate_v32_inference_bundle(inf_off, contracts)
    crit_off = check_minimum_criteria_vs_baseline(ev_off, base_val_off)
    score_off = compute_selection_score_v32(ev_off, base_val_off)
    del m_best
    gc.collect()

    summary = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "config": cfg,
        "config_hash": compute_config_hash(cfg),
        "seed": seed,
        "epochs_completed": epochs,
        "steps_per_epoch": steps_per_epoch,
        "batch_size": batch_size,
        "best_epoch": best_ep,
        "selection_policy": "BEST_VALIDATION_SCORE_STRICT_NO_LAST_EPOCH",
        "init_parameter_checksum": init_checksum,
        "best_parameter_checksum": best_param_checksum,
        "parameter_checksum_changed": best_param_checksum != init_checksum,
        "nonfinite_count": nonfinite_cnt,
        "checkpoint_portable_path": to_portable_corpus_path(ckpt_p, corpus_root),
        "checkpoint_sha256": sha256_file(ckpt_p),
        "val_fast_best": best_val_fast,
        "val_official_best": compact_eval_summary(ev_off),
        "val_official_score": score_off,
        "val_official_criteria_vs_baseline": crit_off,
        "epoch_history": history,
        "wall_s": round(time.perf_counter() - t0, 2),
    }
    write_json_atomic(summary_p, summary)
    return summary


def run_phases_b_c_d(
    art_dir: Path,
    v32_root: Path,
    corpus_root: Path,
    *,
    ablation_epochs: int = 4,
    ablation_steps: int = 200,
    seed_epochs: int = 6,
    seed_steps: int = 300,
    batch_size: int = 128,
) -> dict[str, Any]:
    """Executa FASES B (C0-C6 ablations), C (selecao validation) e D (3 seeds) com zero acesso ao test."""
    train_root = resolve_v32_train_out_root(corpus_root)
    tr_cand_mask = np.array(
        json_load(REPO_V32_ART_DIR / "unified_mask_contract.json")["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    contracts = CORE.load_runtime_contracts()
    store_tr = V32UnifiedSplitStore(v32_root, "train", allow_protected=False)
    store_val = V32UnifiedSplitStore(v32_root, "validation", allow_protected=False)
    class_weights = _compute_v32_train_class_weights(store_tr, tr_cand_mask)

    val_fast_idx = build_deterministic_round_slice(store_val, max_pro_rounds=30, include_all_int=True)
    val_off_idx = build_deterministic_round_slice(store_val, max_pro_rounds=150, include_all_int=True)
    print(f"[2B.10.23] Cacheando val_fast ({len(val_fast_idx)} rows) e val_official ({len(val_off_idx)} rows)...", flush=True)
    val_fast_cache = build_cached_eval_slice(store_val, val_fast_idx, tr_cand_mask)
    val_off_cache = build_cached_eval_slice(store_val, val_off_idx, tr_cand_mask)

    # FASE B Step 0: V3 baseline ONNX reference sobre validation
    base_sess = ort.InferenceSession(str(V3_BASELINE_ONNX_PATH), providers=["CPUExecutionProvider"])
    base_fast_inf = run_onnx_inference_v32(base_sess, store_val, val_fast_idx, tr_cand_mask, cached_slice=val_fast_cache)
    base_off_inf = run_onnx_inference_v32(base_sess, store_val, val_off_idx, tr_cand_mask, cached_slice=val_off_cache)
    base_val_fast = compact_eval_summary(evaluate_v32_inference_bundle(base_fast_inf, contracts))
    base_val_off = compact_eval_summary(evaluate_v32_inference_bundle(base_off_inf, contracts))
    del base_sess, base_fast_inf, base_off_inf
    gc.collect()

    base_ref_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "baseline_onnx": V3_BASELINE_ONNX_PATH.relative_to(REPO_ROOT).as_posix(),
        "baseline_onnx_sha256": sha256_file(V3_BASELINE_ONNX_PATH),
        "val_fast_rows": int(len(val_fast_idx)),
        "val_official_rows": int(len(val_off_idx)),
        "val_fast_metrics": base_val_fast,
        "val_official_metrics": base_val_off,
        "unknown_count": 0,
    }
    write_json_atomic(art_dir / "baseline_v3_val_reference.json", base_ref_doc)
    bc = base_val_off["combined_tr"]
    print(
        f"[2B.10.23][BASELINE V3 ONNX val_official] sp_t1={bc['spot_top1']:.4f} sp_t5={bc['spot_top5']:.4f} "
        f"sp_mf1={bc['spot_macro_f1']:.4f} sec_mf1={bc['sector_macro_f1']:.4f} proj30={bc['projected_per_30_rounds']:.2f}",
        flush=True,
    )

    device, _ = get_training_device()
    ablation_cfgs = [
        {"name": "C0_baseline_uniform_tr", "pro_share": 0.65, "role_balanced": False, "spot_class_balanced": False, "spot_oversample_ratio": 0.0, "use_weighted_spot": False, "use_weighted_sector": False, "mask_spot_ce_with_candidate": False, "w_state": 1.0, "w_next_sector": 0.8, "w_spot": 1.5, "lr": 3.0e-4},
        {"name": "C1_pro_share_75", "pro_share": 0.75, "role_balanced": False, "spot_class_balanced": False, "spot_oversample_ratio": 0.0, "use_weighted_spot": False, "use_weighted_sector": False, "mask_spot_ce_with_candidate": False, "w_state": 1.0, "w_next_sector": 0.8, "w_spot": 1.5, "lr": 3.0e-4},
        {"name": "C2_role_balanced", "pro_share": 0.65, "role_balanced": True, "spot_class_balanced": False, "spot_oversample_ratio": 0.0, "use_weighted_spot": False, "use_weighted_sector": False, "mask_spot_ce_with_candidate": False, "w_state": 1.0, "w_next_sector": 0.8, "w_spot": 1.5, "lr": 3.0e-4},
        {"name": "C3_class_balanced_spot_sampling", "pro_share": 0.65, "role_balanced": True, "spot_class_balanced": True, "spot_oversample_ratio": 0.35, "use_weighted_spot": False, "use_weighted_sector": False, "mask_spot_ce_with_candidate": False, "w_state": 1.0, "w_next_sector": 0.8, "w_spot": 1.5, "lr": 3.0e-4},
        {"name": "C4_weighted_spot_loss", "pro_share": 0.65, "role_balanced": True, "spot_class_balanced": True, "spot_oversample_ratio": 0.35, "use_weighted_spot": True, "use_weighted_sector": False, "mask_spot_ce_with_candidate": False, "w_state": 1.0, "w_next_sector": 0.8, "w_spot": 2.4, "lr": 3.5e-4},
        {"name": "C5_weighted_sector_loss", "pro_share": 0.65, "role_balanced": True, "spot_class_balanced": True, "spot_oversample_ratio": 0.35, "use_weighted_spot": True, "use_weighted_sector": True, "mask_spot_ce_with_candidate": False, "w_state": 1.0, "w_next_sector": 1.4, "w_spot": 2.4, "lr": 3.5e-4},
        {"name": "C6_tr_candidate_mask_spot_ce", "pro_share": 0.65, "role_balanced": True, "spot_class_balanced": True, "spot_oversample_ratio": 0.40, "use_weighted_spot": True, "use_weighted_sector": True, "mask_spot_ce_with_candidate": True, "w_state": 1.0, "w_next_sector": 1.4, "w_spot": 2.6, "lr": 4.0e-4},
    ]

    ab_runs: list[dict[str, Any]] = []
    for cfg in ablation_cfgs:
        rec = _train_single_run_v32(
            cfg=cfg,
            seed=42100,
            store_tr=store_tr,
            store_val=store_val,
            val_fast_idx=val_fast_idx,
            val_fast_cache=val_fast_cache,
            val_off_idx=val_off_idx,
            val_off_cache=val_off_cache,
            base_val_fast=base_val_fast,
            base_val_off=base_val_off,
            tr_cand_mask=tr_cand_mask,
            contracts=contracts,
            class_weights=class_weights,
            device=device,
            out_dir=train_root / "ablations" / cfg["name"],
            corpus_root=corpus_root,
            epochs=ablation_epochs,
            steps_per_epoch=ablation_steps,
            batch_size=batch_size,
        )
        ab_runs.append(rec)

    ab_summary = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "selection_split": "VALIDATION_ONLY",
        "test_accessed": False,
        "ablation_epochs": ablation_epochs,
        "steps_per_epoch": ablation_steps,
        "batch_size": batch_size,
        "candidates": [
            {
                "name": r["config"]["name"],
                "best_epoch": r["best_epoch"],
                "val_official_score": r["val_official_score"],
                "criteria_passed": r["val_official_criteria_vs_baseline"]["all_passed"],
                "combined_tr": r["val_official_best"]["combined_tr"],
                "config": r["config"],
                "checkpoint_sha256": r["checkpoint_sha256"],
            }
            for r in ab_runs
        ],
        "unknown_count": 0,
    }
    write_json_atomic(art_dir / "ablation_summary.json", ab_summary)

    # FASE C: Selecao de 1 configuracao estritamente em validation
    win_ab = max(ab_runs, key=lambda r: r["val_official_score"])
    win_cfg = win_ab["config"]
    val_sel = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "selection_split": "VALIDATION_ONLY",
        "test_eval_count": 0,
        "winning_ablation_name": win_cfg["name"],
        "winning_config": win_cfg,
        "winning_config_hash": compute_config_hash(win_cfg),
        "val_official_score": win_ab["val_official_score"],
        "val_official_metrics": win_ab["val_official_best"],
        "criteria_vs_baseline": win_ab["val_official_criteria_vs_baseline"],
        "seed_candidates": list(SEEDS_V32),
        "unknown_count": 0,
    }
    write_json_atomic(art_dir / "validation_selection.json", val_sel)

    frozen_pretest = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "test_eval_count": 0,
        "winning_config": win_cfg,
        "config_hash": compute_config_hash(win_cfg),
        "seed_candidates": list(SEEDS_V32),
        "sampling_strategy": {
            "pro_share": win_cfg["pro_share"],
            "role_balanced": win_cfg["role_balanced"],
            "spot_class_balanced": win_cfg["spot_class_balanced"],
            "spot_oversample_ratio": win_cfg["spot_oversample_ratio"],
        },
        "loss_weights": {
            "w_state": win_cfg["w_state"],
            "w_next_sector": win_cfg["w_next_sector"],
            "w_spot": win_cfg["w_spot"],
            "use_weighted_spot": win_cfg["use_weighted_spot"],
            "use_weighted_sector": win_cfg["use_weighted_sector"],
            "mask_spot_ce_with_candidate": win_cfg["mask_spot_ce_with_candidate"],
        },
        "unknown_count": 0,
    }
    write_json_atomic(art_dir / "frozen_candidate_pretest.json", frozen_pretest)
    print(f"[2B.10.23][FASE C] Config selecionada em validation: {win_cfg['name']} (score={win_ab['val_official_score']})", flush=True)

    # FASE D: Tres seeds com mesmo budget, selecao pela melhor epoca em validation
    seed_runs: list[dict[str, Any]] = []
    for sd_val in SEEDS_V32:
        s_cfg = {**win_cfg, "name": f"FINALIST_{win_cfg['name']}_seed_{sd_val}"}
        rec_s = _train_single_run_v32(
            cfg=s_cfg,
            seed=sd_val,
            store_tr=store_tr,
            store_val=store_val,
            val_fast_idx=val_fast_idx,
            val_fast_cache=val_fast_cache,
            val_off_idx=val_off_idx,
            val_off_cache=val_off_cache,
            base_val_fast=base_val_fast,
            base_val_off=base_val_off,
            tr_cand_mask=tr_cand_mask,
            contracts=contracts,
            class_weights=class_weights,
            device=device,
            out_dir=train_root / "seeds" / f"seed_{sd_val}",
            corpus_root=corpus_root,
            epochs=seed_epochs,
            steps_per_epoch=seed_steps,
            batch_size=batch_size,
        )
        seed_runs.append(rec_s)

    win_seed = max(seed_runs, key=lambda r: r["val_official_score"])
    three_seeds_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "selection_split": "VALIDATION_ONLY",
        "last_epoch_selection_prohibited": True,
        "test_eval_count": 0,
        "winning_config_name": win_cfg["name"],
        "seeds": [
            {
                "seed": r["seed"],
                "best_epoch": r["best_epoch"],
                "val_official_score": r["val_official_score"],
                "criteria_passed": r["val_official_criteria_vs_baseline"]["all_passed"],
                "combined_tr": r["val_official_best"]["combined_tr"],
                "checkpoint_portable_path": r["checkpoint_portable_path"],
                "checkpoint_sha256": r["checkpoint_sha256"],
            }
            for r in seed_runs
        ],
        "winning_seed": win_seed["seed"],
        "unknown_count": 0,
    }
    write_json_atomic(art_dir / "three_seeds_summary.json", three_seeds_doc)

    frozen_cand = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "selection_split": "VALIDATION_ONLY",
        "test_eval_count_before_selection": 0,
        "dataset_version": DATASET_VERSION,
        "dataset_manifest_sha256": EXPECTED_DATASET_MANIFEST_SHA256,
        "architecture_id": MODEL_ARCHITECTURE_ID,
        "config": win_cfg,
        "config_hash": compute_config_hash(win_cfg),
        "seed": win_seed["seed"],
        "epoch": win_seed["best_epoch"],
        "checkpoint_portable_path": win_seed["checkpoint_portable_path"],
        "checkpoint_sha256": win_seed["checkpoint_sha256"],
        "parameter_checksum": win_seed["best_parameter_checksum"],
        "validation_metrics": win_seed["val_official_best"],
        "validation_criteria_vs_baseline": win_seed["val_official_criteria_vs_baseline"],
        "unknown_count": 0,
    }
    write_json_atomic(art_dir / "frozen_candidate.json", frozen_cand)
    print(
        f"[2B.10.23][FASE D] Seed vencedora congelada: seed={win_seed['seed']} ep={win_seed['best_epoch']} "
        f"sha={win_seed['checkpoint_sha256'][:16]}...",
        flush=True,
    )
    return {"baseline_ref": base_ref_doc, "ablation_summary": ab_summary, "validation_selection": val_sel, "three_seeds": three_seeds_doc, "frozen_candidate": frozen_cand}
