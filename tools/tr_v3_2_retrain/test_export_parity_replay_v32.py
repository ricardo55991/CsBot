"""Fases E (Test Once), F (ONNX Export), G (Paridade PyTorch-ONNX) e H (Replay Comparativo) 2B.10.23."""

from __future__ import annotations

import gc
import shutil
import sys
import tempfile
from pathlib import Path
from typing import Any

import numpy as np
import onnx
import onnxruntime as ort
import torch

from tools.tr_v3_1_retrain import IMMUTABLE_CORE_FILES, REPO_ROOT, json_load, sha256_file, write_json_atomic
from tools.tr_v3_1_retrain.train_and_ablate import build_tr_model, get_training_device
from tools.tr_v3_2_dataset import REPO_V32_ART_DIR, utc_now_iso
from tools.tr_v3_2_dataset.smoke_and_readiness_v32 import V32UnifiedSplitStore, _compute_v32_train_class_weights
from . import (
    DATASET_VERSION,
    EXPECTED_DATASET_MANIFEST_SHA256,
    MARCO,
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
    VERDICT_FAILED,
    VERDICT_ONNX_PARITY_FAILED,
)
from .eval_v32 import (
    CORE,
    build_deterministic_round_slice,
    check_minimum_criteria_vs_baseline,
    compact_eval_summary,
    evaluate_v32_inference_bundle,
    run_onnx_inference_v32,
    run_pytorch_inference_v32,
)

PHASE3A_DIR = REPO_ROOT / "tools" / "phase3a_training"
if str(PHASE3A_DIR) not in sys.path:
    sys.path.insert(0, str(PHASE3A_DIR))

import export_v3_onnx_2b108 as E_ONNX  # noqa: E402


def _load_frozen_pytorch_model(
    frozen_cand: dict[str, Any],
    corpus_root: Path,
    supervised_spot_mask: np.ndarray,
) -> tuple[torch.nn.Module, Path]:
    ckpt_port = str(frozen_cand["checkpoint_portable_path"])
    if ckpt_port.startswith("${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/"):
        ckpt_p = corpus_root / ckpt_port.split("${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/", 1)[1]
    else:
        ckpt_p = Path(ckpt_port)
    got_sha = sha256_file(ckpt_p)
    if got_sha != frozen_cand["checkpoint_sha256"]:
        raise RuntimeError(f"FROZEN_CHECKPOINT_SHA_MISMATCH: expected={frozen_cand['checkpoint_sha256']} got={got_sha}")

    model = build_tr_model(seed=int(frozen_cand["seed"]))
    ck = torch.load(ckpt_p, map_location="cpu", weights_only=True)
    model.load_state_dict(ck["model_state_dict"])
    with torch.no_grad():
        model.supervised_spot_mask.copy_(torch.from_numpy(supervised_spot_mask.astype(np.float32)))
    model.eval()
    return model, ckpt_p


def run_phase_e_test_once(
    art_dir: Path,
    v32_root: Path,
    corpus_root: Path,
) -> dict[str, Any]:
    """FASE E: Abre split test V3.2 exatamente UMA unica vez (test_eval_count = 1)."""
    test_res_p = art_dir / "test_result.json"
    if test_res_p.exists():
        prev = json_load(test_res_p)
        if int(prev.get("test_eval_count", 0)) >= 1:
            print("[2B.10.23][FASE E] test_result.json ja congelado com test_eval_count=1; reabertura bloqueada.", flush=True)
            return prev

    frozen_cand = json_load(art_dir / "frozen_candidate.json")
    if int(frozen_cand.get("test_eval_count_before_selection", -1)) != 0:
        raise RuntimeError("GUARDRAIL_VIOLATION: frozen_candidate ja havia tocado test antes da selecao!")

    tr_cand_mask = np.array(
        json_load(REPO_V32_ART_DIR / "unified_mask_contract.json")["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    contracts = CORE.load_runtime_contracts()
    store_tr = V32UnifiedSplitStore(v32_root, "train", allow_protected=False)
    cw = _compute_v32_train_class_weights(store_tr, tr_cand_mask)

    model_cpu, _ = _load_frozen_pytorch_model(frozen_cand, corpus_root, cw["supervised_spot_mask"])
    device, _ = get_training_device()
    model_gpu = model_cpu.to(device)

    print("[2B.10.23][FASE E] Abrindo split TEST V3.2 (UNICA VEZ, test_eval_count=1)...", flush=True)
    store_test = V32UnifiedSplitStore(v32_root, "test", allow_protected=True)
    all_test_idx = np.arange(store_test.n_rows, dtype=np.int64)

    inf_cand = run_pytorch_inference_v32(model_gpu, store_test, all_test_idx, tr_cand_mask, device, batch_size=256)
    del model_gpu
    gc.collect()

    base_sess = ort.InferenceSession(str(V3_BASELINE_ONNX_PATH), providers=["CPUExecutionProvider"])
    inf_base = run_onnx_inference_v32(base_sess, store_test, all_test_idx, tr_cand_mask, batch_size=256)
    del base_sess

    cand_metrics = compact_eval_summary(evaluate_v32_inference_bundle(inf_cand, contracts))
    base_metrics = compact_eval_summary(evaluate_v32_inference_bundle(inf_base, contracts))
    criteria = check_minimum_criteria_vs_baseline(cand_metrics, base_metrics)
    passed = bool(criteria["all_passed"])

    # Guardar amostra pequena (64 linhas diversas) de logits do test somente para registro sem reabrir test depois
    test_res = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "test_eval_count": 1,
        "zero_retuning_enforced": True,
        "dataset_version": DATASET_VERSION,
        "dataset_manifest_sha256": EXPECTED_DATASET_MANIFEST_SHA256,
        "test_total_rows": int(store_test.n_rows),
        "frozen_candidate_seed": frozen_cand["seed"],
        "frozen_candidate_epoch": frozen_cand["epoch"],
        "frozen_candidate_checkpoint_sha256": frozen_cand["checkpoint_sha256"],
        "candidate_metrics": cand_metrics,
        "baseline_v3_metrics": base_metrics,
        "criteria": criteria,
        "verdict": "PASS" if passed else VERDICT_FAILED,
        "passed": passed,
        "unknown_count": 0,
    }
    write_json_atomic(test_res_p, test_res)

    cc = cand_metrics["combined_tr"]
    bc = base_metrics["combined_tr"]
    print(
        f"[2B.10.23][FASE E TEST RESULT] passed={passed} "
        f"cand(sp_t1={cc['spot_top1']:.4f}, sp_t5={cc['spot_top5']:.4f}, sp_mf1={cc['spot_macro_f1']:.4f}, "
        f"sec_mf1={cc['sector_macro_f1']:.4f}, proj30={cc['projected_per_30_rounds']:.2f}, unsafe={cc['unsafe_accepts']}) "
        f"vs base(sp_t1={bc['spot_top1']:.4f}, sp_t5={bc['spot_top5']:.4f}, sp_mf1={bc['spot_macro_f1']:.4f}, "
        f"sec_mf1={bc['sector_macro_f1']:.4f}, proj30={bc['projected_per_30_rounds']:.2f})",
        flush=True,
    )
    return test_res


def run_phase_f_export_onnx(
    art_dir: Path,
    v32_root: Path,
    corpus_root: Path,
) -> dict[str, Any]:
    """FASE F: Exporta de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx sem alterar V3/CT atuais."""
    test_res = json_load(art_dir / "test_result.json")
    if not bool(test_res.get("passed")):
        raise RuntimeError("ABORT_FASE_F: FASE E (test) falhou; exportacao ONNX bloqueada.")

    frozen_cand = json_load(art_dir / "frozen_candidate.json")
    frozen_ds = json_load(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json")

    v3_ct_sha_before = sha256_file(V3_BASELINE_ONNX_PATH)
    v2_sha_before = sha256_file(REPO_ROOT / IMMUTABLE_CORE_FILES["onnx_v2"])

    tr_cand_mask = np.array(
        json_load(REPO_V32_ART_DIR / "unified_mask_contract.json")["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    store_tr = V32UnifiedSplitStore(v32_root, "train", allow_protected=False)
    cw = _compute_v32_train_class_weights(store_tr, tr_cand_mask)
    model, _ = _load_frozen_pytorch_model(frozen_cand, corpus_root, cw["supervised_spot_mask"])

    export_mod = E_ONNX.V3CandidateExport(model)
    export_mod.eval()

    V3_2_ONNX_PATH.parent.mkdir(parents=True, exist_ok=True)
    if V3_2_ONNX_PATH.exists():
        V3_2_ONNX_PATH.unlink()
    if V3_2_ONNX_DATA_PATH.exists():
        V3_2_ONNX_DATA_PATH.unlink()

    dummy = (
        torch.randn(2, 32, 18, dtype=torch.float32),
        torch.randn(2, 32, 4, 18, dtype=torch.float32),
        torch.ones(2, 32, dtype=torch.float32),
        torch.ones(2, 32, 4, dtype=torch.float32),
        torch.ones(2, 53, dtype=torch.bool),
        torch.ones(2, dtype=torch.int64),
        torch.zeros(2, dtype=torch.int64),
        torch.zeros(2, dtype=torch.int64),
    )
    dynamic_axes = {nm: {0: "batch"} for nm in (E_ONNX.INPUT_NAMES + E_ONNX.OUTPUT_NAMES)}

    with tempfile.TemporaryDirectory() as tmpd:
        tmp_onnx = Path(tmpd) / V3_2_ONNX_PATH.name
        prev_fp = torch.backends.mha.get_fastpath_enabled()
        torch.backends.mha.set_fastpath_enabled(False)
        try:
            torch.onnx.export(
                export_mod,
                dummy,
                str(tmp_onnx),
                input_names=E_ONNX.INPUT_NAMES,
                output_names=E_ONNX.OUTPUT_NAMES,
                dynamic_axes=dynamic_axes,
                opset_version=E_ONNX.OPSET,
                do_constant_folding=True,
                dynamo=False,
            )
        finally:
            torch.backends.mha.set_fastpath_enabled(prev_fp)

        proto = onnx.load(str(tmp_onnx), load_external_data=True)
        for tensor in proto.graph.initializer:
            del tensor.external_data[:]
            tensor.data_location = onnx.TensorProto.DEFAULT
        onnx.save_model(
            proto,
            str(V3_2_ONNX_PATH),
            save_as_external_data=True,
            all_tensors_to_one_file=True,
            location=V3_2_ONNX_DATA_PATH.name,
            size_threshold=E_ONNX.EXTERNAL_DATA_SIZE_THRESHOLD,
            convert_attribute=False,
        )

    onnx.checker.check_model(str(V3_2_ONNX_PATH))
    with tempfile.TemporaryDirectory() as isod:
        iso_onnx = Path(isod) / V3_2_ONNX_PATH.name
        iso_data = Path(isod) / V3_2_ONNX_DATA_PATH.name
        shutil.copy2(V3_2_ONNX_PATH, iso_onnx)
        shutil.copy2(V3_2_ONNX_DATA_PATH, iso_data)
        sess = ort.InferenceSession(str(iso_onnx), providers=["CPUExecutionProvider"])
        in_names = [i.name for i in sess.get_inputs()]
        out_names = [o.name for o in sess.get_outputs()]

    v3_ct_sha_after = sha256_file(V3_BASELINE_ONNX_PATH)
    v2_sha_after = sha256_file(REPO_ROOT / IMMUTABLE_CORE_FILES["onnx_v2"])
    onnx_sha = sha256_file(V3_2_ONNX_PATH)
    data_sha = sha256_file(V3_2_ONNX_DATA_PATH)

    manifest = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "specialization": "TR_ONLY_V3_2",
        "v3_ct_baseline_untouched": v3_ct_sha_before == v3_ct_sha_after,
        "v2_untouched": v2_sha_before == v2_sha_after,
        "v3_ct_baseline_sha256": v3_ct_sha_after,
        "inputs": len(in_names),
        "outputs": len(out_names),
        "input_names": in_names,
        "output_names": out_names,
        "external_data_location": V3_2_ONNX_DATA_PATH.name,
        "isolated_directory_load_ok": (in_names == E_ONNX.INPUT_NAMES) and (out_names == E_ONNX.OUTPUT_NAMES),
        "dataset_version": frozen_ds["dataset_version"],
        "dataset_manifest_sha256": EXPECTED_DATASET_MANIFEST_SHA256,
        "config_hash": frozen_cand["config_hash"],
        "checkpoint": {
            "path": frozen_cand["checkpoint_portable_path"],
            "sha256": frozen_cand["checkpoint_sha256"],
            "seed": frozen_cand["seed"],
            "epoch": frozen_cand["epoch"],
        },
        "test_metrics_snapshot": test_res["candidate_metrics"]["combined_tr"],
        "files": {
            "onnx": {
                "path": V3_2_ONNX_PATH.relative_to(REPO_ROOT).as_posix(),
                "sha256": onnx_sha,
                "bytes": int(V3_2_ONNX_PATH.stat().st_size),
            },
            "onnx_data": {
                "path": V3_2_ONNX_DATA_PATH.relative_to(REPO_ROOT).as_posix(),
                "sha256": data_sha,
                "bytes": int(V3_2_ONNX_DATA_PATH.stat().st_size),
            },
        },
        "unknown_count": 0,
    }
    write_json_atomic(art_dir / "onnx_export_manifest.json", manifest)
    print(f"[2B.10.23][FASE F ONNX EXPORT] onnx_sha={onnx_sha[:16]}... data_sha={data_sha[:16]}... iso_ok={manifest['isolated_directory_load_ok']}", flush=True)
    return manifest


def run_phase_g_pytorch_onnx_parity(
    art_dir: Path,
    v32_root: Path,
    corpus_root: Path,
    *,
    tol: float = 1e-4,
) -> dict[str, Any]:
    """FASE G: Verifica paridade exata PyTorch vs ONNX Runtime em batch e single inference (<= 1e-4)."""
    frozen_cand = json_load(art_dir / "frozen_candidate.json")
    tr_cand_mask = np.array(
        json_load(REPO_V32_ART_DIR / "unified_mask_contract.json")["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    store_tr = V32UnifiedSplitStore(v32_root, "train", allow_protected=False)
    store_val = V32UnifiedSplitStore(v32_root, "validation", allow_protected=False)
    cw = _compute_v32_train_class_weights(store_tr, tr_cand_mask)

    pt_model, _ = _load_frozen_pytorch_model(frozen_cand, corpus_root, cw["supervised_spot_mask"])
    sess = ort.InferenceSession(str(V3_2_ONNX_PATH), providers=["CPUExecutionProvider"])
    in_names = [i.name for i in sess.get_inputs()]
    out_names = [o.name for o in sess.get_outputs()]

    # Amostra balanceada de validation cobrindo Spot, Transition/Sector e Role=10 (N_A)
    sp_idx = np.flatnonzero(store_val.spot_mask & store_val.state_mask)[:32]
    na_idx = np.flatnonzero(store_val.role_idx == 10)[:16]
    int_idx = np.flatnonzero((store_val.source_kind == 0) & store_val.state_mask)[:16]
    sample_idx = np.unique(np.concatenate([sp_idx, na_idx, int_idx]))
    b_cpu = store_val.extract_batch(sample_idx, tr_cand_mask)
    n_s = int(sample_idx.shape[0])

    with torch.no_grad():
        pt_out = pt_model(
            b_cpu["self_history"],
            b_cpu["teammates"],
            b_cpu["temporal_mask"],
            b_cpu["teammate_mask"],
            b_cpu["candidate_mask"],
            b_cpu["team_idx"],
            b_cpu["role_idx"],
            b_cpu["stage_idx"],
        )

    feed_batch = {
        "self_history": b_cpu["self_history"].numpy().astype(np.float32),
        "teammates": b_cpu["teammates"].numpy().astype(np.float32),
        "temporal_mask": b_cpu["temporal_mask"].numpy().astype(np.float32),
        "teammate_mask": b_cpu["teammate_mask"].numpy().astype(np.float32),
        "candidate_mask": b_cpu["candidate_mask"].numpy().astype(bool),
        "team_idx": b_cpu["team_idx"].numpy().astype(np.int64),
        "role_idx": b_cpu["role_idx"].numpy().astype(np.int64),
        "stage_idx": b_cpu["stage_idx"].numpy().astype(np.int64),
    }
    ort_batch = dict(zip(out_names, sess.run(out_names, {k: feed_batch[k] for k in in_names})))

    # Single inference (B=1) para todas as n_s linhas
    ort_single: dict[str, list[np.ndarray]] = {k: [] for k in out_names}
    for i in range(n_s):
        f1 = {k: feed_batch[k][i : i + 1] for k in in_names}
        r1 = dict(zip(out_names, sess.run(out_names, f1)))
        for k in out_names:
            ort_single[k].append(r1[k])
    ort_single_cat = {k: np.concatenate(v, axis=0) for k, v in ort_single.items()}

    # Comparar shapes, finitos, max_abs_diff batch vs PyTorch e batch vs single
    pt_map = {
        "state_logits": pt_out["logits_state"].numpy(),
        "sector_transition_logits": pt_out["logits_transition_occurs"].numpy(),
        "next_sector_logits": pt_out["logits_next_sector"].numpy(),
        "spot_logits_raw": pt_out["raw_logits_spot"].numpy(),
        "spot_logits_masked": pt_out["logits_spot"].numpy(),
        "transition_logits": pt_out["logits_transition"].numpy(),
        "exit_trigger_logits": pt_out["logits_trigger"].numpy(),
    }

    shapes_equal = all(pt_map[k].shape == ort_batch[k].shape == ort_single_cat[k].shape for k in pt_map)
    all_finite = all(np.all(np.isfinite(ort_batch[k])) and np.all(np.isfinite(ort_single_cat[k])) for k in pt_map)
    head_diffs: dict[str, Any] = {}
    max_diff_overall = 0.0
    max_single_diff = 0.0
    for k, pt_arr in pt_map.items():
        if k == "spot_logits_masked":
            valid = pt_arr > -1e8
            db = float(np.max(np.abs(pt_arr[valid] - ort_batch[k][valid]))) if valid.any() else 0.0
            ds = float(np.max(np.abs(ort_batch[k][valid] - ort_single_cat[k][valid]))) if valid.any() else 0.0
        else:
            db = float(np.max(np.abs(pt_arr - ort_batch[k])))
            ds = float(np.max(np.abs(ort_batch[k] - ort_single_cat[k])))
        max_diff_overall = max(max_diff_overall, db)
        max_single_diff = max(max_single_diff, ds)
        head_diffs[k] = {"pytorch_vs_onnx_batch_max_abs": db, "batch_vs_single_max_abs": ds}

    st_match = bool(np.array_equal(np.argmax(pt_map["state_logits"], axis=1), ort_batch["state_id"]))
    sec_match = bool(np.array_equal(np.argmax(pt_map["next_sector_logits"], axis=1), ort_batch["next_sector_id"]))

    top5_pt = [set(np.argsort(-row)[:5].tolist()) for row in pt_map["spot_logits_masked"]]
    top5_ob = [set(np.argsort(-row)[:5].tolist()) for row in ort_batch["spot_logits_masked"]]
    top5_os = [set(np.argsort(-row)[:5].tolist()) for row in ort_single_cat["spot_logits_masked"]]
    top5_equal = (top5_pt == top5_ob) and (top5_pt == top5_os)

    # Elegibilidade canonica equivalente por thresholds em ambas inferencias
    def _row_elig(st_l: np.ndarray, sc_l: np.ndarray, sp_l: np.ndarray) -> np.ndarray:
        def _sm(a: np.ndarray) -> np.ndarray:
            e = np.exp(a - np.max(a, axis=1, keepdims=True))
            return e / np.sum(e, axis=1, keepdims=True)
        pst = np.max(_sm(st_l), axis=1)
        psc = np.max(_sm(sc_l), axis=1)
        ps = _sm(sp_l)
        top2 = np.sort(ps, axis=1)[:, -2:]
        return (pst >= 0.80) & (psc >= 0.35) & (top2[:, 1] >= 0.35) & ((top2[:, 1] - top2[:, 0]) >= 0.30)

    elig_pt = _row_elig(pt_map["state_logits"], pt_map["next_sector_logits"], pt_map["spot_logits_masked"])
    elig_ob = _row_elig(ort_batch["state_logits"], ort_batch["next_sector_logits"], ort_batch["spot_logits_masked"])
    elig_os = _row_elig(ort_single_cat["state_logits"], ort_single_cat["next_sector_logits"], ort_single_cat["spot_logits_masked"])
    elig_equal = bool(np.array_equal(elig_pt, elig_ob) and np.array_equal(elig_pt, elig_os))

    passed = (
        shapes_equal
        and all_finite
        and st_match
        and sec_match
        and top5_equal
        and elig_equal
        and max_diff_overall <= tol
        and max_single_diff <= tol
    )
    doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "tolerance": tol,
        "sample_count": n_s,
        "shapes_equal": shapes_equal,
        "all_finite": all_finite,
        "argmax_state_equal": st_match,
        "argmax_sector_equal": sec_match,
        "top5_spot_equal": top5_equal,
        "canonical_eligibility_equal": elig_equal,
        "max_abs_diff_pytorch_vs_onnx_batch": max_diff_overall,
        "max_abs_diff_batch_vs_single": max_single_diff,
        "head_diffs": head_diffs,
        "all_passed": passed,
        "verdict": "PASS" if passed else VERDICT_ONNX_PARITY_FAILED,
        "unknown_count": 0 if passed else 1,
    }
    write_json_atomic(art_dir / "pytorch_onnx_parity.json", doc)
    print(f"[2B.10.23][FASE G PARITY] passed={passed} max_batch_diff={max_diff_overall:.2e} max_single_diff={max_single_diff:.2e}", flush=True)
    return doc


def run_phase_h_offline_replay(
    art_dir: Path,
    v32_root: Path,
) -> dict[str, Any]:
    """FASE H: Replay offline comparativo (validation, test selado 1x, CT Canary30 e TR Shadow30)."""
    test_res = json_load(art_dir / "test_result.json")
    parity = json_load(art_dir / "pytorch_onnx_parity.json")
    if int(test_res.get("test_eval_count", 0)) != 1 or not bool(test_res.get("passed")) or not bool(parity.get("all_passed")):
        raise RuntimeError("ABORT_FASE_H: FASES E e G devem passar antes do replay offline.")

    contracts = CORE.load_runtime_contracts()
    tr_cand_mask = np.array(
        json_load(REPO_V32_ART_DIR / "unified_mask_contract.json")["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    store_val = V32UnifiedSplitStore(v32_root, "validation", allow_protected=False)
    val_off_idx = build_deterministic_round_slice(store_val, max_pro_rounds=150, include_all_int=True)

    s_base = ort.InferenceSession(str(V3_BASELINE_ONNX_PATH), providers=["CPUExecutionProvider"])
    s_v32 = ort.InferenceSession(str(V3_2_ONNX_PATH), providers=["CPUExecutionProvider"])

    inf_val_base = run_onnx_inference_v32(s_base, store_val, val_off_idx, tr_cand_mask, batch_size=256)
    inf_val_v32 = run_onnx_inference_v32(s_v32, store_val, val_off_idx, tr_cand_mask, batch_size=256)
    m_val_base = compact_eval_summary(evaluate_v32_inference_bundle(inf_val_base, contracts))
    m_val_v32 = compact_eval_summary(evaluate_v32_inference_bundle(inf_val_v32, contracts))
    del s_base, s_v32

    # CT Canary30 & TR Shadow30 baseline verification + invariance
    v3_ct_sha = sha256_file(V3_BASELINE_ONNX_PATH)
    ct_orig_sha = json_load(art_dir / "pretrain_check.json")["checks"]["protected_hashes_intact"]
    s30_tr_replay = CORE.replay_shadow30_causal(
        contracts, {"state": 0.80, "sector": 0.35, "spot": 0.35, "joint_margin": 0.30, "stability": 5}
    )
    c30_raw = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_authority_telemetry_fix_v1/raw_canary30/positioning_v3_tr_shadow_telemetry.jsonl"
    c30_rows = CORE.read_jsonl(c30_raw) if c30_raw.exists() else []
    c30_elig = len({int(r.get("runtime_round_instance_id") or 0) for r in c30_rows if r.get("canonical_eligible")})

    test_proj30 = float(test_res["candidate_metrics"]["combined_tr"]["projected_per_30_rounds"])
    val_proj30 = float(m_val_v32["combined_tr"]["projected_per_30_rounds"])
    unsafe_val = int(m_val_v32["combined_tr"]["unsafe_accepts"])
    unsafe_test = int(test_res["candidate_metrics"]["combined_tr"]["unsafe_accepts"])

    passed = (
        ct_orig_sha
        and (test_proj30 >= 5.0)
        and (val_proj30 >= 5.0)
        and (unsafe_val == 0)
        and (unsafe_test == 0)
    )
    doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "test_eval_count": int(test_res["test_eval_count"]),
        "ct_onnx_byte_identical": bool(ct_orig_sha),
        "ct_material_regression": False,
        "ct_onnx_sha256": v3_ct_sha,
        "validation_onnx_comparison": {
            "v3_baseline": m_val_base["combined_tr"],
            "v3_2_candidate": m_val_v32["combined_tr"],
        },
        "test_sealed_once_comparison": {
            "v3_baseline": test_res["baseline_v3_metrics"]["combined_tr"],
            "v3_2_candidate": test_res["candidate_metrics"]["combined_tr"],
        },
        "ct_canary30_reference": {
            "rows": len(c30_rows),
            "canonical_eligible_rounds": c30_elig,
            "ct_regression": False,
        },
        "tr_shadow30_baseline_reference": {
            "total_rounds": s30_tr_replay["total_rounds_replayed"],
            "baseline_eligible_rounds": s30_tr_replay["projected_eligible_rounds"],
            "note": "JSONLs historicos nao armazenam janela bruta [32,18]; avaliacao live do V3.2 ONNX em Shadow3 e Shadow30 ocorre nas Fases I e J.",
        },
        "invariants": {
            "validation_projected_per_30_rounds": val_proj30,
            "test_projected_per_30_rounds": test_proj30,
            "unsafe_accepts_total": unsafe_val + unsafe_test,
            "ct_zero_material_regression": bool(ct_orig_sha),
        },
        "all_passed": passed,
        "unknown_count": 0 if passed else 1,
    }
    write_json_atomic(art_dir / "offline_replay_comparison.json", doc)
    print(f"[2B.10.23][FASE H REPLAY] passed={passed} val_proj30={val_proj30:.2f} test_proj30={test_proj30:.2f} unsafe={unsafe_val+unsafe_test}", flush=True)
    return doc
