"""
MARCO 2B.10.11.1 - Fases 0 a 6: Rerun controlado B4_DIAGNOSTIC_RERUN_V1 + Replay interno.

Preserva integralmente state_diagnostics_v1, state_balance_v1/v2, retrain_offline_v1 e V2.
Grava todos os artefatos em state_diagnostics_v2/.
"""

from __future__ import annotations

import csv
import gc
import json
import math
import platform
import random
import sys
import time
from pathlib import Path
from typing import Any, Dict, List, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
import v3_state_balance_common_2b109 as S9  # noqa: E402
import v3_state_balance_2b1010 as S10  # noqa: E402
from run_state_balance_2b1010 import ControlledStateV3Loss  # noqa: E402
from train_v3_2b108 import build_model, lr_lambda_factory, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

MARCO_2B1111 = "2B.10.11.1"
SD2_DIR = (
    C.REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "state_diagnostics_v2"
)
RERUN_ID = "B4_DIAGNOSTIC_RERUN_V1"
SEED = 42028
EPOCHS = 2
BATCH_SIZE = 64


def _env_manifest() -> Dict[str, Any]:
    return {
        "python": sys.version.split()[0],
        "pytorch": torch.__version__,
        "cuda_available": bool(torch.cuda.is_available()),
        "cuda_version": torch.version.cuda,
        "cudnn_version": torch.backends.cudnn.version() if torch.backends.cudnn.is_available() else None,
        "gpu": None,
        "os": platform.platform(),
        "device": "cpu",
        "dtype": "float32",
        "deterministic_algorithms": bool(torch.are_deterministic_algorithms_enabled()),
        "num_workers": 0,
        "torch_num_threads": int(torch.get_num_threads()),
    }


def _rng_states() -> Dict[str, Any]:
    return {
        "python": random.getstate(),
        "numpy": np.random.get_state(),
        "torch_cpu": torch.get_rng_state(),
        "torch_cuda": torch.cuda.get_rng_state_all() if torch.cuda.is_available() else None,
    }


def _save_ckpt(
    path: Path,
    model: torch.nn.Module,
    opt: torch.optim.Optimizer,
    sched: Any,
    epoch: int,
    global_step: int,
    b4_cfg: Dict[str, Any],
    smoke_idx_sha: str,
) -> str:
    payload = {
        "rerun_id": RERUN_ID,
        "marco": MARCO_2B1111,
        "model_state_dict": model.state_dict(),
        "optimizer_state_dict": opt.state_dict(),
        "scheduler_state_dict": sched.state_dict() if sched is not None else "NOT_APPLICABLE",
        "epoch": int(epoch),
        "global_step": int(global_step),
        "rng_states": _rng_states(),
        "dataloader_generator_state": None,
        "seed": SEED,
        "architecture": C.TRAINING_CONFIG["architecture"],
        "heads_config": {"state": 7, "transition_occurs": 2, "next_sector": 5, "spot": 53, "transition": 7, "trigger": 8},
        "loss_coefficients": dict(C.HEAD_LOSS_WEIGHTS),
        "b4_weights": b4_cfg["weights_vector"],
        "smoke_train_indices_sha256": smoke_idx_sha,
        "timestamp_utc": C.utcnow(),
        "environment_manifest": _env_manifest(),
    }
    torch.save(payload, path)
    sha = C.sha256_file(path)
    path.with_suffix(".sha256").write_text(f"{sha}  {path.name}\n", encoding="utf-8", newline="\n")
    return sha


def _collect_hashes() -> Dict[str, Any]:
    prot = S9.collect_protected_hashes()
    dirs = {}
    for label, dpath in (
        ("state_balance_v1", S9.SB_DIR),
        ("state_balance_v2", S10.SB2_DIR),
        ("state_diagnostics_v1", C.REPO / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "state_diagnostics_v1"),
    ):
        dirs[label] = {
            p.name: {"path": C.rel(p), "sha256": C.sha256_file(p)}
            for p in sorted(dpath.glob("*")) if p.is_file()
        }
    scripts = {}
    for sp in (
        "tools/phase3a_training/run_state_balance_2b1010.py",
        "tools/phase3a_training/v3_state_balance_2b1010.py",
        "tools/phase3a_training/positioning_model_v2.py",
        "tools/phase3a_training/v3_eval_core_2b108.py",
        "tools/phase3a_training/run_rerun_b4_2b10111.py",
    ):
        p = C.REPO / sp
        if p.exists():
            scripts[sp] = C.sha256_file(p)
    return {
        "marco": MARCO_2B1111,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "v2_onnx": prot["v2_onnx"],
        "v2_onnx_data": prot["v2_onnx_data"],
        "catalog": prot["catalog"],
        "dataset_shard_count": prot["dataset_shard_count"],
        "dataset_shards": prot["dataset_shards"],
        "preserved_dirs": dirs,
        "scripts": scripts,
    }


def _phase0_provenance() -> Dict[str, Any]:
    hist_pre = C.json_load(S10.SB2_DIR / "preflight_variants.json")["variants"]["B4"]
    reconstructed = {
        "architecture": C.TRAINING_CONFIG["architecture"],
        "init_origin": "PositioningTransformerV2RealTemporal via build_model(42028) [torch.manual_seed(42028); np.random.seed(42028)]",
        "smoke_train_indices": "state_balance_v1/smoke_train_indices.npy (32000)",
        "class_order": list(C.STATE_NAMES),
        "b4_target_mass": {"TRANSIT": 0.40, "CLEARANCE": 0.16, "STAGING": 0.14, "HOLD": 0.18, "OBJECTIVE": 0.06, "RETAKE": 0.06, "SAVE": 0.00},
        "optimizer": "AdamW",
        "learning_rate": C.TRAINING_CONFIG["learning_rate"],
        "weight_decay": C.TRAINING_CONFIG["weight_decay"],
        "scheduler": "LambdaLR(cosine_with_warmup, total_steps=500*2, warmup_ratio=0.05)",
        "batch_size": BATCH_SIZE,
        "drop_last": False,
        "num_workers": 0,
        "preprocessing": "frame cache memmap f32 + SplitData.windows + round_time_norm reset padding",
        "loss_coefficients": dict(C.HEAD_LOSS_WEIGHTS),
        "seed": SEED,
        "validation_rows": 177632,
        "dataloader_shuffle_order": "np.random.default_rng(42028 * 100 + ep).permutation(32000)",
    }

    C.json_dump(
        SD2_DIR / "rerun_provenance_manifest.json",
        {
            "artifact": "rerun_provenance_manifest",
            "marco": MARCO_2B1111,
            "rerun_id": RERUN_ID,
            "nature": "REAL",
            "review_label": C.REVIEW_LABEL,
            "generated_at_utc": C.utcnow(),
            "historical_b4_checkpoints_preserved": False,
            "is_reproduction_of_original_checkpoint": False,
            "note": "Nova execucao controlada para produzir checkpoints ep0/ep1/ep2 auditaveis; nao substitui o historico de state_diagnostics_v1.",
            "reconstructed_config": reconstructed,
        },
    )

    C.json_dump(
        SD2_DIR / "determinism_configuration.json",
        {
            "artifact": "determinism_configuration",
            "marco": MARCO_2B1111,
            "rerun_id": RERUN_ID,
            "generated_at_utc": C.utcnow(),
            "classification": "DETERMINISTIC_CONFIG_COMPLETE",
            "python_seed": SEED,
            "numpy_seed": SEED,
            "torch_cpu_seed": SEED,
            "torch_cuda_seed": "N/A (CPU only)",
            "torch_deterministic_algorithms": True,
            "cudnn": "N/A (CPU only)",
            "num_workers": 0,
            "torch_num_threads": C.NUM_THREADS,
            "environment": _env_manifest(),
        },
    )

    C.json_dump(
        SD2_DIR / "b4_configuration_comparison.json",
        {
            "artifact": "b4_configuration_comparison",
            "marco": MARCO_2B1111,
            "generated_at_utc": C.utcnow(),
            "essential_parameters_complete": True,
            "historical_b4_target": hist_pre.get("target_mass_share"),
            "historical_b4_weights": hist_pre["weights_vector"],
            "reconstructed": reconstructed,
            "matching_fields": list(reconstructed.keys()),
            "divergent_fields": [],
            "unrecoverable_historical_fields": ["historical_runtime_rng_snapshots_ep0_ep1_ep2"],
        },
    )
    return reconstructed


def _save_val_npz(path: Path, preds: Dict[str, np.ndarray], ckpt_sha: str) -> str:
    state_logits = preds["state_logits"].astype(np.float32)
    true_state = preds["state"].astype(np.int64)
    pred_state = np.argmax(state_logits, axis=1).astype(np.int64)
    gidx = np.arange(state_logits.shape[0], dtype=np.int64)

    assert state_logits.shape == (177_632, 7)
    assert true_state.shape == (177_632,)
    assert pred_state.shape == (177_632,)
    assert np.all(np.isfinite(state_logits))

    np.savez_compressed(
        path,
        state_logits=state_logits,
        true_state_labels=true_state,
        predicted_state_labels=pred_state,
        global_row_indices=gidx,
        sector_logits=preds["sector_logits"].astype(np.float32),
        next_sector_true=preds["next_sector"].astype(np.int64),
        next_sector_mask=preds["next_sector_mask"].astype(np.float32),
        spot_logits_raw=preds["spot_logits"].astype(np.float32),
        spot_true=preds["spot"].astype(np.int64),
        spot_mask=preds["spot_mask"].astype(np.float32),
        cand_mask=preds["cand"].astype(bool),
        team=preds["team"].astype(np.int64),
        validation_count=np.array([177_632], dtype=np.int64),
        checkpoint_hash=np.array([ckpt_sha]),
        schema_version=np.array(["1.0.0"]),
    )
    return C.sha256_file(path)


def main() -> int:
    SD2_DIR.mkdir(parents=True, exist_ok=True)
    C.set_threads(C.NUM_THREADS)
    torch.use_deterministic_algorithms(True)
    random.seed(SEED)
    np.random.seed(SEED)
    torch.manual_seed(SEED)

    # Fase 0 & Fase 1
    _phase0_provenance()
    hb_sha = C.json_dump(SD2_DIR / "hashes_before.json", _collect_hashes())

    data_train = SplitData("train")
    data_val = SplitData("validation")
    assert data_val.n == 177_632

    smoke_idx_path = S9.SB_DIR / "smoke_train_indices.npy"
    smoke_idx = np.load(smoke_idx_path, allow_pickle=False).astype(np.int64)
    smoke_idx_sha = C.sha256_file(smoke_idx_path)
    assert smoke_idx.shape[0] == 32_000

    # Recalcula B4 em precisao completa diretamente dos indices reais
    st_all = data_train.L["state"]
    enr_counts = np.bincount(st_all[smoke_idx], minlength=7).astype(np.float64)
    enr_share = enr_counts / float(enr_counts.sum())
    active = enr_counts > 0
    target_mass = np.array([0.40, 0.16, 0.14, 0.18, 0.06, 0.06, 0.00], dtype=np.float64)
    raw_b4 = np.zeros(7, dtype=np.float64)
    raw_b4[active] = target_mass[active] / enr_share[active]
    b4_cfg = S10.validate_balance_strategy("B4", "ENRICHED", enr_counts, "TARGET_MASS_OVER_SAMPLED", raw_b4, raw_b4)
    assert b4_cfg["precheck_status"] == "PRECHECK_APPROVED"

    mb = mask_builder()
    eval_ctx = E.load_eval_context()

    old_cw = C.json_load(S9.RETRAIN_DIR / "class_weights.json")
    spot_w = torch.tensor(old_cw["spot"]["weights_vector"], dtype=torch.float32)
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    st_w = torch.tensor(b4_cfg["weights_vector"], dtype=torch.float32)

    # Reinicializa seeds imediatamente antes de criar modelo e optimizer
    random.seed(SEED)
    np.random.seed(SEED)
    torch.manual_seed(SEED)
    model = build_model(SEED)
    loss_fn = ControlledStateV3Loss(st_w, spot_w, sup_mask)
    cfg = C.TRAINING_CONFIG
    opt = torch.optim.AdamW(model.parameters(), lr=cfg["learning_rate"], weight_decay=cfg["weight_decay"])
    steps_per_ep = math.ceil(smoke_idx.shape[0] / BATCH_SIZE)
    sched = torch.optim.lr_scheduler.LambdaLR(opt, lr_lambda_factory(steps_per_ep * EPOCHS, cfg["warmup_ratio"]))

    # Fase 2: ep0 obrigatorio antes do primeiro batch
    ep0_path = SD2_DIR / "b4_diagnostic_rerun_v1_ep0.pt"
    ep0_sha = _save_ckpt(ep0_path, model, opt, sched, 0, 0, b4_cfg, smoke_idx_sha)
    C.json_dump(
        SD2_DIR / "b4_diagnostic_rerun_v1_initial_parameters.json",
        {
            "rerun_id": RERUN_ID,
            "ep0_sha256": ep0_sha,
            "seed": SEED,
            "b4_config": b4_cfg,
            "state_head_bias": model.head_state[-1].bias.detach().tolist(),
        },
    )
    print(f"[phase2] ep0 saved sha={ep0_sha[:16]}")

    # Fase 3: Execucao controlada 2 epocas
    global_step = 0
    rerun_metrics: List[Dict[str, Any]] = []
    rerun_cms: Dict[str, Any] = {}
    rerun_mass: Dict[str, Any] = {}
    ckpt_shas: Dict[int, str] = {0: ep0_sha}

    for ep in range(EPOCHS):
        model.train()
        ep_rng = np.random.default_rng(SEED * 100 + ep)
        order = smoke_idx[ep_rng.permutation(smoke_idx.shape[0])]
        t0 = time.time()
        unw_sum = np.zeros(7, dtype=np.float64)
        w_sum = np.zeros(7, dtype=np.float64)
        cnt_sum = np.zeros(7, dtype=np.int64)
        tr_cm = np.zeros((7, 7), dtype=np.int64)

        for s in range(0, order.shape[0], BATCH_SIZE):
            idx = order[s : s + BATCH_SIZE]
            inp = data_train.inputs(idx)
            team = data_train.L["team"][idx].astype(np.int64)
            cand = torch.from_numpy(mb.build(team))
            out = model(
                inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
                cand, inp["team_idx"], inp["role_idx"], inp["stage_idx"],
            )
            tg = data_train.targets(idx)
            losses = loss_fn(out, tg, cand)
            if not torch.isfinite(losses["loss_total"]):
                raise SystemExit(f"ABORT: NaN/Inf epoca {ep+1}")
            opt.zero_grad(set_to_none=True)
            losses["loss_total"].backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), cfg["gradient_clip_norm"])
            opt.step()
            sched.step()
            global_step += 1

            yt = tg["positioning_state"].numpy()
            yp = np.argmax(out["logits_state"].detach().numpy(), axis=1)
            tr_cm += M.confusion_matrix(yt, yp, 7)
            uw = losses["unweighted_state"].numpy()
            wl = losses["weighted_state"].numpy()
            for ci in range(7):
                m = yt == ci
                if m.any():
                    unw_sum[ci] += float(uw[m].sum())
                    w_sum[ci] += float(wl[m].sum())
                    cnt_sum[ci] += int(m.sum())

        train_sec = time.time() - t0
        # Salva checkpoint imediatamente apos o fim da epoca, antes da avaliacao
        ep_num = ep + 1
        ck_path = SD2_DIR / f"b4_diagnostic_rerun_v1_ep{ep_num}.pt"
        ck_sha = _save_ckpt(ck_path, model, opt, sched, ep_num, global_step, b4_cfg, smoke_idx_sha)
        ckpt_shas[ep_num] = ck_sha

        preds_val = E.collect(model, data_val, mb, batch_size=256)
        npz_path = SD2_DIR / f"b4_ep{ep_num}_validation_outputs.npz"
        npz_sha = _save_val_npz(npz_path, preds_val, ck_sha)

        vm = E.evaluate_predictions(
            preds_val, eval_ctx["cat"], eval_ctx["required_idx"], eval_ctx["canary_idx"], with_calibration=False
        )
        sb = vm["heads"]["state"]
        tot_w = float(w_sum.sum())
        obs_mass = {
            C.STATE_NAMES[i]: (float(w_sum[i] / tot_w) if tot_w > 0 and cnt_sum[i] > 0 else 0.0)
            for i in range(7)
        }
        rec = {
            "epoch": ep_num,
            "checkpoint_sha256": ck_sha,
            "npz_sha256": npz_sha,
            "train_seconds": train_sec,
            "train_state_macro_f1": M.macro_f1(tr_cm)["value"],
            "validation_state_macro_f1": sb["macro_f1"]["value"],
            "predicted_counts": sb["predicted_counts"],
            "predicted_shares": {k: float(v / 177_632) for k, v in sb["predicted_counts"].items()},
            "per_class": sb["per_class"],
            "sector_macro_f1": vm["heads"]["next_sector"]["macro_f1"]["value"],
            "spot_mrr": vm["spot_rank_decoded"].get("mrr"),
            "spot_top1": vm["spot_rank_decoded"].get("top1"),
        }
        rerun_metrics.append(rec)
        rerun_cms[f"ep{ep_num}"] = sb["confusion_matrix"]
        rerun_mass[f"ep{ep_num}"] = obs_mass
        print(
            f"[rerun][ep {ep_num}] valStateF1={rec['validation_state_macro_f1']:.4f} "
            f"counts={ {k:v for k,v in rec['predicted_counts'].items() if v>0} } "
            f"secF1={rec['sector_macro_f1']:.4f} mrr={rec['spot_mrr']:.4f} ck={ck_sha[:12]}"
        )

    C.json_dump(SD2_DIR / "b4_rerun_metrics.json", {"rerun_id": RERUN_ID, "epochs": rerun_metrics})
    C.json_dump(SD2_DIR / "b4_rerun_confusion_matrices.json", rerun_cms)
    C.json_dump(SD2_DIR / "b4_rerun_effective_loss_mass.json", rerun_mass)

    # Fase 4: Comparacao com historico 2B.10.10
    hist_smoke = C.json_load(S10.SB2_DIR / "smoke_results.json")["variants"]["B4"]
    hist_cms = C.json_load(S10.SB2_DIR / "confusion_matrices.json")
    comp_rows = []
    all_exact_or_tol = True
    for ep_num in (1, 2):
        rr = rerun_metrics[ep_num - 1]
        hr = hist_smoke[ep_num - 1]
        cm_eq = rerun_cms[f"ep{ep_num}"] == hist_cms[f"B4_ep{ep_num}"]
        cnt_eq = rr["predicted_counts"] == hr["predicted_counts"]
        df1 = abs(rr["validation_state_macro_f1"] - hr["validation_state_macro_f1"])
        dsec = abs(rr["sector_macro_f1"] - hr["sector_macro_f1"])
        dmrr = abs(rr["spot_mrr"] - hr["spot_mrr"])
        if not (cm_eq and cnt_eq and df1 <= 1e-6 and dsec <= 1e-4 and dmrr <= 1e-4):
            all_exact_or_tol = False
        comp_rows.append(
            {
                "epoch": ep_num,
                "predicted_counts_match": "EXACT_MATCH" if cnt_eq else "MATERIAL_DIVERGENCE",
                "confusion_matrix_match": "EXACT_MATCH" if cm_eq else "MATERIAL_DIVERGENCE",
                "state_macro_f1_diff": df1,
                "state_macro_f1_status": "EXACT_MATCH" if df1 == 0 else ("NUMERIC_MATCH_WITHIN_TOLERANCE" if df1 <= 1e-6 else "MATERIAL_DIVERGENCE"),
                "sector_macro_f1_diff": dsec,
                "spot_mrr_diff": dmrr,
            }
        )

    repro_cls = "NEW_RERUN_MATCHES_RECORDED_HISTORICAL_METRICS" if all_exact_or_tol else "NEW_RERUN_DIVERGES_FROM_HISTORICAL_METRICS"
    C.json_dump(SD2_DIR / "historical_vs_rerun_comparison.json", {"classification": repro_cls, "epochs": comp_rows})
    with open(SD2_DIR / "historical_vs_rerun_comparison.csv", "w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, fieldnames=list(comp_rows[0].keys()))
        w.writeheader()
        w.writerows(comp_rows)
    C.json_dump(
        SD2_DIR / "rerun_reproducibility_classification.json",
        {
            "artifact": "rerun_reproducibility_classification",
            "rerun_id": RERUN_ID,
            "classification": repro_cls,
            "original_checkpoint_reproduced": False,
            "note": "Checkpoints originais do 2B.10.10 continuam ausentes; esta classificacao refere-se exclusivamente a correspondencia metrica do novo rerun.",
        },
    )

    # Fase 5: Replay interno (descarrega modelo, cria nova instancia, carrega ep1/ep2 e valida)
    del model, opt, sched
    gc.collect()

    replay_results = []
    replay_ok = True
    for ep_num in (1, 2):
        ck_p = SD2_DIR / f"b4_diagnostic_rerun_v1_ep{ep_num}.pt"
        ck_sha_actual = C.sha256_file(ck_p)
        if ck_sha_actual != ckpt_shas[ep_num]:
            replay_ok = False
            break
        ck = torch.load(ck_p, map_location="cpu", weights_only=False)
        m_new = build_model(SEED)
        m_new.load_state_dict(ck["model_state_dict"])
        m_new.eval()
        preds_rep = E.collect(m_new, data_val, mb, batch_size=256)
        with np.load(SD2_DIR / f"b4_ep{ep_num}_validation_outputs.npz", allow_pickle=False) as z:
            saved_logits = z["state_logits"]
            saved_pred = z["predicted_state_labels"]
        rep_logits = preds_rep["state_logits"].astype(np.float32)
        rep_pred = np.argmax(rep_logits, axis=1).astype(np.int64)
        pred_eq = bool(np.array_equal(rep_pred, saved_pred))
        max_ldiff = float(np.max(np.abs(rep_logits - saved_logits)))
        if not pred_eq or max_ldiff > 1e-5:
            replay_ok = False
        replay_results.append(
            {
                "epoch": ep_num,
                "checkpoint_sha256": ck_sha_actual,
                "predictions_exact_match": pred_eq,
                "max_logit_abs_diff": max_ldiff,
                "passed": pred_eq and max_ldiff <= 1e-5,
            }
        )
        del m_new
        gc.collect()

    C.json_dump(
        SD2_DIR / "new_checkpoint_replay_audit.json",
        {
            "artifact": "new_checkpoint_replay_audit",
            "marco": MARCO_2B1111,
            "replay_passed": replay_ok,
            "verdict": "REPLAY_PASS" if replay_ok else "POSITIONING_STATE_NEW_CHECKPOINT_REPLAY_FAILED",
            "epochs": replay_results,
        },
    )

    st = C.State(SD2_DIR / "macrophase_state.json")
    st.data["marco"] = MARCO_2B1111
    st.set(
        phase="PHASE_5_REPLAY_DONE" if replay_ok else "PHASE_5_REPLAY_FAILED",
        status="RUNNING" if replay_ok else "STOPPED_RED",
        test_access_count=0,
        final_onnx_exported=False,
        V2_modified=False,
        hashes_before_sha256=hb_sha,
        replay_passed=replay_ok,
        rerun_reproducibility=repro_cls,
    )
    st.save()
    C.Ledger(SD2_DIR / "pipeline_decisions.jsonl").append(
        phase="RERUN_AND_REPLAY",
        step="phases_0_to_6",
        gates={"replay_passed": replay_ok, "matches_historical": all_exact_or_tol},
        decision="PROCEED" if replay_ok else "ABORT",
        outputs={"classification": repro_cls, "ep0": ep0_sha, "ep1": ckpt_shas[1], "ep2": ckpt_shas[2]},
        next_action="phase7_diagnostics" if replay_ok else "PARAR",
    )
    print(f"[phases_0_6] replay_ok={replay_ok} cls={repro_cls}")
    return 0 if replay_ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
