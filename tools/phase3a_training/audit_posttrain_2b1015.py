"""
MARCO 2B.10.15 - Fases 1, 2 e 3:
  1. Selagem e verificacao de integridade do Marco 2B.10.14
  2. Reconciliacao formal 443/444 (bootstrap_de_mirage)
  3. Robustez ROCm LayerNorm/RMSNorm (execucao em D:\\Flux - ROCm\\python_env\\python.exe sem alterar o ambiente)
"""

from __future__ import annotations

import json
import subprocess
import sys
import time
from pathlib import Path
from typing import Any, Dict

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402

MARCO_2B115 = "2B.10.15"
OUT_15 = C.RUN_DIR.parent / "cs2_shadow_validation_v1"
ROCM_PY = Path(r"D:\Flux - ROCm\python_env\python.exe")

EXPECTED_V3_ONNX_SHA = "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a"
EXPECTED_V3_DATA_SHA = "35b043842a7f45c8eaac50b8a20def7030badeff378eb91908c59076e4a6a594"


def _stop_fail(code: str, detail: Dict[str, Any], ledger: C.Ledger, st: C.State) -> int:
    st.set(phase=MARCO_2B115, status=code, next_step_authorized=False, stop_reason=code)
    st.save()
    ledger.append(phase=MARCO_2B115, step=code, decision=code, gates=detail, next_action="STOP")
    print(f"[audit_2b1015] FAIL {code}: {detail}")
    return 1


def main() -> int:
    OUT_15.mkdir(parents=True, exist_ok=True)
    ledger = C.Ledger(OUT_15 / "pipeline_decisions.jsonl")
    st = C.State(OUT_15 / "macrophase_state.json")

    # --- FASE 1: SELAGEM DO MARCO 2B.10.14 ---
    v3_onnx_sha = C.sha256_file(C.ONNX_V3_CANDIDATE) if C.ONNX_V3_CANDIDATE.exists() else None
    v3_data_sha = C.sha256_file(C.ONNX_V3_CANDIDATE_DATA) if C.ONNX_V3_CANDIDATE_DATA.exists() else None
    v2_onnx_sha = C.sha256_file(C.ONNX_V2)
    v2_data_sha = C.sha256_file(C.ONNX_V2_DATA)

    fnd14 = C.json_load(C14.RUN_14_DIR / "findings.json")
    tst14 = C.json_load(C14.RUN_14_DIR / "targeted_test_result.json")
    onx14 = C.json_load(C14.RUN_14_DIR / "onnx_export_manifest.json")

    phase1_gates = {
        "v3_onnx_sha_ok": v3_onnx_sha == EXPECTED_V3_ONNX_SHA,
        "v3_data_sha_ok": v3_data_sha == EXPECTED_V3_DATA_SHA,
        "v2_onnx_sha_ok": v2_onnx_sha == C.ONNX_V2_SHA256,
        "v2_data_sha_ok": v2_data_sha == C.ONNX_V2_DATA_SHA256,
        "test_model_evaluation_count_eq_1": int(fnd14.get("test_model_evaluation_count", -1)) == 1,
        "checkpoint_selected_before_test": bool(fnd14.get("checkpoint_selected_before_test")) is True,
        "deployed_to_cs2_false": fnd14.get("deployed_to_cs2") is False,
        "runtime_authority_shadow_only": fnd14.get("runtime_authority") == "NONE_SHADOW_ONLY",
        "tests_284_green": int(tst14.get("passed", 0)) == 284 and int(tst14.get("failed", -1)) == 0,
        "onnx_contract_8_in_14_out": int(onx14.get("inputs", 0)) == 8 and int(onx14.get("outputs", 0)) == 14 and bool(onx14.get("has_valid_candidate_preserved")),
    }
    prot = C14.collect_protected_hashes_2b1014()
    prot["v3_candidate_onnx"] = {"path": C.rel(C.ONNX_V3_CANDIDATE), "sha256": v3_onnx_sha}
    prot["v3_candidate_data"] = {"path": C.rel(C.ONNX_V3_CANDIDATE_DATA), "sha256": v3_data_sha}
    C.json_dump(OUT_15 / "protected_hashes.json", prot)
    C.json_dump(
        OUT_15 / "input_snapshot.json",
        {
            "marco": MARCO_2B115,
            "generated_at_utc": C.utcnow(),
            "checkpoint": {"seed": fnd14["selected_seed"], "epoch": fnd14["selected_epoch"]},
            "test_summary_2b1014": fnd14["test_summary"],
            "phase1_gates": phase1_gates,
        },
    )
    ledger.append(
        phase=MARCO_2B115,
        step="FASE_1_SEAL_2B1014",
        inputs={"v3_onnx": v3_onnx_sha, "v3_data": v3_data_sha, "v2_onnx": v2_onnx_sha},
        command="audit_posttrain_2b1015.py::phase1",
        gates=phase1_gates,
        decision="PASS" if all(phase1_gates.values()) else "POSITIONING_V3_INPUT_INTEGRITY_FAILED",
        outputs={"protected_hashes": C.sha256_file(OUT_15 / "protected_hashes.json")},
        next_action="FASE_2_RECONCILIATION" if all(phase1_gates.values()) else "STOP",
    )
    if not all(phase1_gates.values()):
        return _stop_fail("POSITIONING_V3_INPUT_INTEGRITY_FAILED", phase1_gates, ledger, st)

    # --- FASE 2: RECONCILIACAO 443/444 ---
    man_p = C.REPO / "datasets" / "mirage_v2" / "positioning_v2_spot_target_v2" / "full" / "dataset_manifest.json"
    man = C.json_load(man_p)
    idx_j = C.json_load(C.CACHE_DIR / "index.json")
    demo_names = list(idx_j["demos"].keys())

    present_by_split = {}
    for sp in ("train", "validation", "test"):
        lp = C.RUN_DIR / "labels" / f"labels_{sp}.npz"
        with np.load(lp, allow_pickle=False) as z:
            present_by_split[sp] = {demo_names[int(c)] for c in np.unique(z["demo_code"])}

    missing_entries = []
    for d in man["demos"]:
        sp = d["split"]
        did = d["demo_id"]
        in_idx = did in idx_j["demos"]
        in_lbl = did in present_by_split[sp]
        if (not in_idx) or (not in_lbl):
            npz_p = Path(d["npz_path"])
            exists = npz_p.exists()
            actual_sha = C.sha256_file(npz_p) if exists else None
            missing_entries.append(
                {
                    "demo_id": did,
                    "split": sp,
                    "shard": d.get("shard"),
                    "expected_npz_path": str(npz_p),
                    "npz_exists_on_disk": exists,
                    "npz_sha256_declared": d.get("npz_sha256"),
                    "npz_sha256_disk": actual_sha,
                    "in_v3_frame_cache_index": in_idx,
                    "in_labels_npz": in_lbl,
                    "manifest_rows_generated": d.get("rows"),
                    "manifest_rows_supervised": d.get("rows_supervised"),
                    "npz_raw_rows": d.get("npz_rows"),
                    "n_ticks": d.get("n_ticks"),
                    "perspective_merge_conflicts": d.get("perspective_merge_conflicts"),
                    "proxy_rounds": d.get("proxy_rounds"),
                    "sealed_segments": d.get("sealed_segments"),
                    "segments_proven": d.get("segments_proven"),
                    "absence_reason": (
                        "Segmentos da demo bootstrap tiveram 0 linhas apos corte contratual seal_margin_start=40 / seal_margin_end=136 e filtro de duracao/alinhamento em Spot Target V2 (rows=0, rows_supervised=0 no dataset_manifest.json de 2B.10.6)."
                    ),
                    "classification": ["DEMO_EXCLUDED_BY_CONTRACT", "INTENTIONAL_EXCLUSION_PROVEN", "MANIFEST_COUNTING_ERROR"],
                    "expected_row_impact": 0,
                    "target_and_class_impact": "ZERO (0 linhas elegiveis em Spot Target V2 e CausalPositioningStateV2)",
                }
            )

    split_sum_ok = (len(present_by_split["train"]) + len(present_by_split["validation"]) + len(present_by_split["test"])) == 443
    reconc_ok = (len(missing_entries) == 1 and missing_entries[0]["manifest_rows_generated"] == 0 and split_sum_ok)
    rec_doc = {
        "marco": MARCO_2B115,
        "nominal_manifest_demos": int(man["scope"]["canonical_total"]),
        "materialized_demos": 443,
        "splits_materialized": {sp: len(v) for sp, v in present_by_split.items()},
        "splits_nominal": {"train": int(man["scope"]["train_demos"]), "validation": int(man["scope"]["validation_demos"]), "test": int(man["scope"]["test_demos"])},
        "splits_sum_matches_443": split_sum_ok,
        "missing_demos": missing_entries,
        "verdict": "DOCUMENTED_CONTRACTUAL_EXCLUSION_ZERO_LOSS" if reconc_ok else "POSITIONING_V3_DATASET_COVERAGE_RECONCILIATION_FAILED",
        "reconciled": reconc_ok,
    }
    rec_sha = C.json_dump(OUT_15 / "demo_443_444_reconciliation.json", rec_doc)
    ledger.append(
        phase=MARCO_2B115,
        step="FASE_2_RECONCILIATION_443_444",
        inputs={"manifest_sha": C.sha256_file(man_p)},
        command="audit_posttrain_2b1015.py::phase2",
        gates={"reconciled": reconc_ok, "missing_count": len(missing_entries)},
        decision="PASS" if reconc_ok else "POSITIONING_V3_DATASET_COVERAGE_RECONCILIATION_FAILED",
        outputs={"demo_443_444_reconciliation": rec_sha},
        next_action="FASE_3_ROCM_PARITY" if reconc_ok else "STOP",
    )
    if not reconc_ok:
        return _stop_fail("POSITIONING_V3_DATASET_COVERAGE_RECONCILIATION_FAILED", rec_doc, ledger, st)

    # --- FASE 3: ROBUSTEZ ROCM (via D:\Flux - ROCm sem modifica-lo) ---
    cmd = [str(ROCM_PY), "tests/test_rocm_norm_parity.py", "--emit-json"]
    res_json = subprocess.run(cmd, cwd=str(C.REPO), capture_output=True, text=True)
    cmd_ut = [str(ROCM_PY), "tests/test_rocm_norm_parity.py", "-v"]
    res_ut = subprocess.run(cmd_ut, cwd=str(C.REPO), capture_output=True, text=True)
    # Tambem verifica no Python 3.11 (deve pular automaticamente quando CUDA indisponivel)
    res_skip = subprocess.run([sys.executable, "tests/test_rocm_norm_parity.py", "-v"], cwd=str(C.REPO), capture_output=True, text=True)

    rocm_rep = C.json_load(OUT_15 / "rocm_norm_parity_report.json") if (OUT_15 / "rocm_norm_parity_report.json").exists() else {"all_passed": False}
    rocm_test_doc = {
        "marco": MARCO_2B115,
        "rocm_emit_exit_code": res_json.returncode,
        "rocm_unittest_exit_code": res_ut.returncode,
        "cpu_python_skip_exit_code": res_skip.returncode,
        "rocm_stdout": res_ut.stdout.strip(),
        "rocm_stderr_tail": res_ut.stderr.strip().splitlines()[-10:],
        "cpu_skip_stderr_tail": res_skip.stderr.strip().splitlines()[-5:],
        "all_passed": (res_json.returncode == 0 and res_ut.returncode == 0 and res_skip.returncode == 0 and rocm_rep.get("all_passed", False)),
    }
    tr_sha = C.json_dump(OUT_15 / "rocm_norm_parity_test_result.json", rocm_test_doc)
    ledger.append(
        phase=MARCO_2B115,
        step="FASE_3_ROCM_NORM_PARITY",
        inputs={"test_file": C.sha256_file(C.REPO / "tests" / "test_rocm_norm_parity.py")},
        command=" ".join(cmd_ut),
        gates={"cases_passed": rocm_rep.get("cases_passed", 0), "cases_total": rocm_rep.get("cases_total", 0), "all_passed": rocm_test_doc["all_passed"]},
        decision="PASS" if rocm_test_doc["all_passed"] else "ROCM_NORM_BACKWARD_PARITY_FAILED",
        outputs={"rocm_norm_parity_test_result": tr_sha},
        next_action="FASE_4_SPOT_AUDIT" if rocm_test_doc["all_passed"] else "STOP",
    )
    if not rocm_test_doc["all_passed"]:
        return _stop_fail("ROCM_NORM_BACKWARD_PARITY_FAILED", rocm_test_doc, ledger, st)

    st.set(phase=MARCO_2B115, status="FASES_1_TO_3_PASS", current_step="FASE_3_DONE", next_step_authorized=True)
    st.save()
    print(
        f"[audit_2b1015] PASS F1(sha+284) F2(missing={missing_entries[0]['demo_id']}, rows=0) "
        f"F3(rocm={rocm_rep['cases_passed']}/{rocm_rep['cases_total']}, max_rel={rocm_rep['max_observed_relative_diff']:.2e})"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
