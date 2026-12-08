"""
MARCO 2B.10.14 - Test Unico, Exportacao ONNX V3 Candidato (8-in/14-out), Paridade, Replay Offline e Selagem.
"""

from __future__ import annotations

import os
import shutil
import sys
import tempfile
import time
from pathlib import Path
from typing import Any, Dict, List, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import onnx
import onnxruntime as ort
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402
import causal_retrain_2b1014 as R14  # noqa: E402
import export_v3_onnx_2b108 as EX  # noqa: E402
from train_v3_2b108 import build_model, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData, joint_decode  # noqa: E402


def _rss_mb() -> float:
    try:
        import psutil  # type: ignore

        return float(psutil.Process(os.getpid()).memory_info().rss) / (1024.0 * 1024.0)
    except Exception:
        return 0.0


def export_and_verify_onnx(model: torch.nn.Module, data_va: SplitData, mb: Any) -> Tuple[Dict[str, Any], Dict[str, Any]]:
    v2_before = {"onnx": C.sha256_file(C.ONNX_V2), "data": C.sha256_file(C.ONNX_V2_DATA)}

    # Garantir supervised_spot_mask congelada
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    model.supervised_spot_mask.copy_(sup_mask)
    wrapper = EX.V3CandidateExport(model)

    def _make_feed(b: int, zero_cand: bool = False) -> Dict[str, np.ndarray]:
        idx = np.arange(b, dtype=np.int64)
        inp = data_va.inputs(idx)
        cand = mb.build(data_va.L["team"][idx].astype(np.int64))
        if zero_cand:
            cand = np.zeros_like(cand)
        return {
            "self_history": inp["self_history"].numpy().astype(np.float32),
            "teammates": inp["teammates"].numpy().astype(np.float32),
            "temporal_mask": inp["temporal_mask"].numpy().astype(np.float32),
            "teammate_mask": inp["teammate_mask"].numpy().astype(np.float32),
            "candidate_mask": cand.astype(bool),
            "team_idx": inp["team_idx"].numpy().astype(np.int64),
            "role_idx": inp["role_idx"].numpy().astype(np.int64),
            "stage_idx": inp["stage_idx"].numpy().astype(np.int64),
        }

    feed1 = _make_feed(1)
    feed5 = _make_feed(5)
    feed_empty = _make_feed(1, zero_cand=True)

    C.MODELS_DIR.mkdir(parents=True, exist_ok=True)
    if C.ONNX_V3_CANDIDATE.exists():
        C.ONNX_V3_CANDIDATE.unlink()
    if C.ONNX_V3_CANDIDATE_DATA.exists():
        C.ONNX_V3_CANDIDATE_DATA.unlink()

    sample_args = tuple(torch.from_numpy(feed5[k]) for k in EX.INPUT_NAMES)
    dyn = {k: {0: "batch"} for k in EX.INPUT_NAMES}
    dyn.update({k: {0: "batch"} for k in EX.OUTPUT_NAMES})

    with tempfile.TemporaryDirectory(prefix="v3_2b1014_export_") as tmp:
        raw_onnx = Path(tmp) / "raw.onnx"
        torch.onnx.export(
            wrapper,
            sample_args,
            str(raw_onnx),
            input_names=EX.INPUT_NAMES,
            output_names=EX.OUTPUT_NAMES,
            dynamic_axes=dyn,
            opset_version=EX.OPSET,
            do_constant_folding=True,
            dynamo=True,
        )
        m_proto = onnx.load(str(raw_onnx), load_external_data=True)
        for tensor in m_proto.graph.initializer:
            del tensor.external_data[:]
            tensor.data_location = onnx.TensorProto.DEFAULT
        onnx.save_model(
            m_proto,
            str(C.ONNX_V3_CANDIDATE),
            save_as_external_data=True,
            all_tensors_to_one_file=True,
            location=EX.EXTERNAL_DATA_NAME,
            size_threshold=EX.EXTERNAL_DATA_SIZE_THRESHOLD,
            convert_attribute=False,
        )

    onnx.checker.check_model(str(C.ONNX_V3_CANDIDATE))

    opts = ort.SessionOptions()
    opts.intra_op_num_threads = C.NUM_THREADS
    sess = ort.InferenceSession(str(C.ONNX_V3_CANDIDATE), opts, providers=["CPUExecutionProvider"])

    def _torch_run(feed: Dict[str, np.ndarray]):
        with torch.no_grad():
            res = wrapper(*(torch.from_numpy(feed[k]) for k in EX.INPUT_NAMES))
        return [r.numpy() for r in res]

    def _ort_run(s: ort.InferenceSession, feed: Dict[str, np.ndarray]):
        return s.run(EX.OUTPUT_NAMES, feed)

    parity_rows = []
    all_parity_ok = True
    for feed in (feed1, feed5):
        tout = _torch_run(feed)
        oout = _ort_run(sess, feed)
        row: Dict[str, Any] = {"batch": int(feed["self_history"].shape[0]), "outputs": {}}
        for name, a, b in zip(EX.OUTPUT_NAMES, tout, oout):
            if a.dtype.kind == "f":
                diff = float(np.max(np.abs(a.astype(np.float64) - b.astype(np.float64))))
                ok = bool(np.allclose(a, b, atol=EX.ATOL, rtol=EX.RTOL)) and bool(np.all(np.isfinite(b)))
                row["outputs"][name] = {"max_abs_diff": diff, "allclose": ok}
                all_parity_ok = all_parity_ok and ok
            else:
                same = bool(np.array_equal(a, b))
                row["outputs"][name] = {"identical": same}
                all_parity_ok = all_parity_ok and same
        parity_rows.append(row)

    # Teste explicito has_valid_candidate == False -> selected_spot_id == -1
    empty_out = _ort_run(sess, feed_empty)
    has_val_idx = EX.OUTPUT_NAMES.index("has_valid_candidate")
    sel_spot_idx = EX.OUTPUT_NAMES.index("selected_spot_id")
    empty_fail_closed = (not bool(empty_out[has_val_idx][0])) and (int(empty_out[sel_spot_idx][0]) == -1)

    # Carga em diretorio isolado
    with tempfile.TemporaryDirectory(prefix="v3_2b1014_iso_") as tmp:
        iso = Path(tmp)
        shutil.copy2(C.ONNX_V3_CANDIDATE, iso / C.ONNX_V3_CANDIDATE.name)
        shutil.copy2(C.ONNX_V3_CANDIDATE_DATA, iso / EX.EXTERNAL_DATA_NAME)
        iso_sess = ort.InferenceSession(str(iso / C.ONNX_V3_CANDIDATE.name), opts, providers=["CPUExecutionProvider"])
        iso_out = _ort_run(iso_sess, feed1)
        iso_ok = bool(np.array_equal(iso_out[sel_spot_idx], _ort_run(sess, feed1)[sel_spot_idx]))

    v2_after = {"onnx": C.sha256_file(C.ONNX_V2), "data": C.sha256_file(C.ONNX_V2_DATA)}
    v2_untouched = v2_before == v2_after

    manifest = {
        "marco": C14.MARCO_2B114,
        "inputs": len(EX.INPUT_NAMES),
        "outputs": len(EX.OUTPUT_NAMES),
        "input_names": EX.INPUT_NAMES,
        "output_names": EX.OUTPUT_NAMES,
        "has_valid_candidate_preserved": "has_valid_candidate" in EX.OUTPUT_NAMES,
        "has_valid_candidate_false_fail_closed": empty_fail_closed,
        "drop_in_compatible_with_v2": False,
        "runtime_adapter_required": True,
        "authority": "NONE_SHADOW_ONLY",
        "deployed_to_cs2": False,
        "v2_untouched": v2_untouched,
        "isolated_directory_load_ok": iso_ok,
        "files": {
            "onnx": {"path": C.rel(C.ONNX_V3_CANDIDATE), "sha256": C.sha256_file(C.ONNX_V3_CANDIDATE), "bytes": C.ONNX_V3_CANDIDATE.stat().st_size},
            "onnx_data": {"path": C.rel(C.ONNX_V3_CANDIDATE_DATA), "sha256": C.sha256_file(C.ONNX_V3_CANDIDATE_DATA), "bytes": C.ONNX_V3_CANDIDATE_DATA.stat().st_size},
        },
    }
    parity = {
        "marco": C14.MARCO_2B114,
        "atol": EX.ATOL,
        "rtol": EX.RTOL,
        "all_parity_passed": all_parity_ok and iso_ok and empty_fail_closed and v2_untouched,
        "batches": parity_rows,
    }
    return manifest, parity


def run_offline_replay(
    data_va: SplitData, lbl_va: np.ndarray, msk_va: np.ndarray, mb: Any, cat: Dict[str, Any], req_idx: List[int], can_idx: List[int]
) -> Dict[str, Any]:
    opts = ort.SessionOptions()
    opts.intra_op_num_threads = C.NUM_THREADS
    sess = ort.InferenceSession(str(C.ONNX_V3_CANDIDATE), opts, providers=["CPUExecutionProvider"])

    # Amostra congelada deterministica de validation (N=2048)
    rng = np.random.default_rng(42028)
    idx = np.sort(rng.choice(data_va.n, size=min(2048, data_va.n), replace=False))

    # Latencia batch 1 e batch 5
    def _bench(b: int, reps: int = 30) -> float:
        sub = idx[:b]
        inp = data_va.inputs(sub)
        cand = mb.build(data_va.L["team"][sub].astype(np.int64))
        feed = {
            "self_history": inp["self_history"].numpy().astype(np.float32),
            "teammates": inp["teammates"].numpy().astype(np.float32),
            "temporal_mask": inp["temporal_mask"].numpy().astype(np.float32),
            "teammate_mask": inp["teammate_mask"].numpy().astype(np.float32),
            "candidate_mask": cand.astype(bool),
            "team_idx": inp["team_idx"].numpy().astype(np.int64),
            "role_idx": inp["role_idx"].numpy().astype(np.int64),
            "stage_idx": inp["stage_idx"].numpy().astype(np.int64),
        }
        times = []
        for _ in range(reps):
            t0 = time.perf_counter()
            sess.run(EX.OUTPUT_NAMES, feed)
            times.append((time.perf_counter() - t0) * 1000.0)
        return float(np.median(times))

    lat1_ms = _bench(1)
    lat5_ms = _bench(5)

    # Executa replay completo na amostra congelada
    chunks: Dict[str, List[np.ndarray]] = {}
    for s in range(0, idx.shape[0], 256):
        sub = idx[s : s + 256]
        inp = data_va.inputs(sub)
        cand = mb.build(data_va.L["team"][sub].astype(np.int64))
        feed = {
            "self_history": inp["self_history"].numpy().astype(np.float32),
            "teammates": inp["teammates"].numpy().astype(np.float32),
            "temporal_mask": inp["temporal_mask"].numpy().astype(np.float32),
            "teammate_mask": inp["teammate_mask"].numpy().astype(np.float32),
            "candidate_mask": cand.astype(bool),
            "team_idx": inp["team_idx"].numpy().astype(np.int64),
            "role_idx": inp["role_idx"].numpy().astype(np.int64),
            "stage_idx": inp["stage_idx"].numpy().astype(np.int64),
        }
        out = sess.run(EX.OUTPUT_NAMES, feed)
        omap = dict(zip(EX.OUTPUT_NAMES, out))
        chunks.setdefault("state_logits", []).append(omap["state_logits"])
        chunks.setdefault("sector_logits", []).append(omap["next_sector_logits"])
        chunks.setdefault("spot_logits", []).append(omap["spot_logits_raw"])
        chunks.setdefault("tr_occurs_logits", []).append(omap["sector_transition_logits"])
        chunks.setdefault("transition_logits", []).append(omap["transition_logits"])
        chunks.setdefault("trigger_logits", []).append(omap["exit_trigger_logits"])
        chunks.setdefault("cand", []).append(cand)
        chunks.setdefault("team", []).append(data_va.L["team"][sub].astype(np.int64))

    for k in ["state", "transition_occurs", "next_sector", "next_sector_mask", "spot", "spot_mask", "transition", "exit_trigger", "role_idx", "stage_idx"]:
        chunks[k] = [data_va.L[k][idx]]
    preds = {k: np.concatenate(v, axis=0) for k, v in chunks.items()}
    ev = E.evaluate_predictions(preds, cat, req_idx, can_idx, with_calibration=True)
    sup = msk_va[idx].astype(bool)
    cstate = C14.eval_state_logits_raw_and_masked(lbl_va[idx][sup].astype(np.int64), preds["state_logits"][sup])

    return {
        "marco": C14.MARCO_2B114,
        "sample_rows": int(idx.shape[0]),
        "latency_batch1_median_ms": lat1_ms,
        "latency_batch5_median_ms": lat5_ms,
        "rss_mb": _rss_mb(),
        "causal_state": {k: v for k, v in cstate.items() if k != "confusion_matrix"},
        "sector_macro_f1": ev["heads"]["next_sector"]["macro_f1"]["value"],
        "spot_decoded_macro_f1": ev["heads"]["spot_decoded"]["macro_f1"]["value"],
        "spot_mrr": ev["spot_rank_decoded"]["mrr"],
        "spot_top1": ev["spot_rank_decoded"]["top1"],
        "ece": ev["heads"]["spot_decoded"]["calibration"]["ece"],
        "brier": ev["heads"]["spot_decoded"].get("brier"),
        "structural": ev["structural"],
        "contextual_diversity": ev["contextual_diversity"],
    }


def main() -> int:
    sel = C.json_load(C14.RUN_14_DIR / "selected_checkpoint.json")
    assert sel["checkpoint_selected_before_test"] is True
    assert sel["test_model_evaluation_count"] == 0

    ck_path = C.REPO / sel["checkpoint"]
    ck = torch.load(ck_path, map_location="cpu", weights_only=False)
    model = build_model(int(sel["seed"]))
    model.load_state_dict(ck["model_state_dict"])
    model.eval()

    z = np.load(C14.FULL_DS_DIR / "causal_state_targets_full.npz", allow_pickle=False)
    lbl_va, msk_va = z["lbl_va"], z["msk_va"]
    lbl_te, msk_te = z["lbl_te"], z["msk_te"]

    mb = mask_builder()
    ctx = E.load_eval_context()
    cat, req_idx, can_idx = ctx["cat"], ctx["required_idx"], ctx["canary_idx"]

    # 1. TEST UNICO (exatamente 1 avaliacao apos checkpoint congelado)
    test_eval_p = C14.RUN_14_DIR / "test_evaluation.json"
    if test_eval_p.exists() and C.json_load(test_eval_p).get("checkpoint") == sel["checkpoint"]:
        test_doc = C.json_load(test_eval_p)
        test_ev = test_doc["metrics"]
        print("[eval_export] reusing already-executed single test evaluation (test_model_evaluation_count=1)", flush=True)
    else:
        data_te = SplitData("test")
        test_ev = R14.evaluate_full_split(model, data_te, lbl_te, msk_te, mb, cat, req_idx, can_idx)
        test_doc = {
            "marco": C14.MARCO_2B114,
            "checkpoint": sel["checkpoint"],
            "checkpoint_sha256": sel["checkpoint_sha256"],
            "checkpoint_selected_before_test": True,
            "test_materialization_count": 1,
            "test_model_evaluation_count": 1,
            "metrics": test_ev,
        }
        C.json_dump(test_eval_p, test_doc)

    # Per-class e weak-class metrics
    C.json_dump(
        C14.RUN_14_DIR / "per_class_metrics.json",
        {
            "marco": C14.MARCO_2B114,
            "causal_state_per_class": test_ev["causal_state"]["per_class"],
            "spot_decoded_per_class": test_ev["heads"]["spot_decoded"]["per_class"],
            "sector_per_class": test_ev["heads"]["next_sector"]["per_class"],
        },
    )
    train_sup = C.load_class_support("train")
    weak_spots = {
        cat["ids"][i]: test_ev["heads"]["spot_decoded"]["per_class"][cat["ids"][i]]
        for i, s in enumerate(train_sup)
        if 0 < s < 25
    }
    C.json_dump(
        C14.RUN_14_DIR / "weak_class_metrics.json",
        {
            "marco": C14.MARCO_2B114,
            "unsupported_causal_states": test_ev["causal_state"]["unsupported_classes_audit"],
            "weak_spots": weak_spots,
        },
    )

    # Baseline comparison vs V2 (se existir em retrain_offline_v1/baseline_comparison.json)
    v2_ref = None
    ref_p = C.RUN_DIR / "baseline_comparison.json"
    if ref_p.exists():
        v2_ref = C.json_load(ref_p)
    side_inv, sec_mis = R14.structural_rates(test_ev)
    v3_sum = {
        "causal_state_macro_f1": test_ev["causal_state"]["macro_f1"],
        "causal_state_predicted_classes": test_ev["causal_state"]["predicted_classes_count"],
        "causal_state_transit_share": test_ev["causal_state"]["transit_share"],
        "spot_decoded_macro_f1": test_ev["heads"]["spot_decoded"]["macro_f1"]["value"],
        "spot_mrr": test_ev["spot_rank_decoded"]["mrr"],
        "spot_top1": test_ev["spot_rank_decoded"]["top1"],
        "sector_macro_f1": test_ev["heads"]["next_sector"]["macro_f1"]["value"],
        "ece": test_ev["heads"]["spot_decoded"]["calibration"]["ece"],
        "composite": test_ev["composite"]["value"],
        "masked_side_invalid_rate": side_inv,
        "sector_spot_mismatch_rate": sec_mis,
        "masked_unsupported_state_rate": test_ev["causal_state"]["masked_decoded_unsupported_state_prediction_rate"],
    }
    C.json_dump(
        C14.RUN_14_DIR / "baseline_comparison.json",
        {"marco": C14.MARCO_2B114, "v3_causal_test": v3_sum, "historical_v2_ref_file": C.rel(ref_p) if ref_p.exists() else None, "historical_v2_ref": v2_ref},
    )

    # 2. EXPORTACAO ONNX + PARIDADE + REPLAY
    data_va = SplitData("validation")
    manifest, parity = export_and_verify_onnx(model, data_va, mb)
    C.json_dump(C14.RUN_14_DIR / "onnx_export_manifest.json", manifest)
    C.json_dump(C14.RUN_14_DIR / "pytorch_onnx_parity.json", parity)

    replay = run_offline_replay(data_va, lbl_va, msk_va, mb, cat, req_idx, can_idx)
    C.json_dump(C14.RUN_14_DIR / "offline_onnx_replay.json", replay)

    # Veredito final
    cs = test_ev["causal_state"]
    pc = cs["per_class"]
    ok_state = (
        cs["macro_f1"] > 0.2106
        and cs["predicted_classes_count"] >= 3
        and cs["transit_share"] < 0.90
        and all((pc[c]["recall"] or 0.0) > 0.0 for c in C14.ACTIVE_STATE_NAMES)
        and cs["masked_decoded_unsupported_state_prediction_rate"] == 0.0
    )
    ok_struct = (side_inv == 0.0 and sec_mis == 0.0)
    ok_onnx = parity["all_parity_passed"]

    if not ok_onnx:
        verdict = "POSITIONING_V3_ONNX_EXPORT_FAILED"
    elif not ok_state:
        verdict = "POSITIONING_V3_STATE_COLLAPSE_RECURRED"
    elif not ok_struct:
        verdict = "POSITIONING_V3_HEAD_REGRESSION"
    else:
        verdict = "POSITIONING_V3_CANDIDATE_READY_FOR_CS2_SHADOW"

    findings = {
        "marco": C14.MARCO_2B114,
        "verdict": verdict,
        "test_materialization_count": 1,
        "test_model_evaluation_count": 1,
        "checkpoint_selected_before_test": True,
        "selected_seed": sel["seed"],
        "selected_epoch": sel["epoch"],
        "test_summary": v3_sum,
        "onnx_hashes": manifest["files"],
        "onnx_parity_ok": ok_onnx,
        "replay_summary": {
            "sample_rows": replay["sample_rows"],
            "latency_batch1_ms": replay["latency_batch1_median_ms"],
            "latency_batch5_ms": replay["latency_batch5_median_ms"],
            "state_macro_f1": replay["causal_state"]["macro_f1"],
        },
        "deployed_to_cs2": False,
        "runtime_authority": "NONE_SHADOW_ONLY",
    }
    C.json_dump(C14.RUN_14_DIR / "findings.json", findings)

    ledger = C.Ledger(C14.RUN_14_DIR / "pipeline_decisions.jsonl")
    ledger.append(
        phase=C14.MARCO_2B114,
        step="TEST_EXPORT_PARITY_REPLAY",
        decision=verdict,
        gates={"state": ok_state, "struct": ok_struct, "onnx": ok_onnx},
        outputs={"test_model_evaluation_count": 1, "onnx_sha": manifest["files"]["onnx"]["sha256"]},
        next_action="AWAIT_HUMAN_DECISION",
    )
    st = C.State(C14.RUN_14_DIR / "macrophase_state.json")
    st.set(
        phase=C14.MARCO_2B114,
        status=verdict,
        current_step="FINAL_STOP_SHADOW_READY",
        next_step_authorized=False,
        test_materialization_count=1,
        test_model_evaluation_count=1,
        checkpoint_selected_before_test=True,
    )
    st.save()

    print(
        f"[eval_export] verdict={verdict} test_state_f1={v3_sum['causal_state_macro_f1']:.4f} "
        f"spot_mrr={v3_sum['spot_mrr']:.4f} onnx_ok={ok_onnx} replay_b1_ms={replay['latency_batch1_median_ms']:.2f}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
