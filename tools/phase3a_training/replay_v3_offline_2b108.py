"""
MARCO 2B.10.8 - Replay offline do ONNX candidato V3 (consumo simulado de runtime).

Objetivo: provar que o artefato exportado, consumido exatamente como o adaptador
C# consumiria (ONNX Runtime, batch pequeno), reproduz as metricas do checkpoint e
respeita os invariantes estruturais do decoder conjunto.

Mede:
  - masked_decoded_side_invalid_rate (deve ser 0)
  - decoded_joint_sector_spot_mismatch (deve ser 0)
  - raw_independent_sector_spot_mismatch (diagnostico)
  - first_coherent_rank, sacrificio de probabilidade de setor e de spot, joint margin
  - top1/top3/top5, MRR, macro-F1 decodificado
  - concentracao por contexto (team/role/stage) e effective classes
  - ECE (15 bins) e Brier de state e spot decodificado
  - latencia p50/p95 em batch 1 e batch 5 (ONNX Runtime, 10 threads)
  - RSS do processo

Nunca le o split test. authority = NONE.

Uso:
  python tools/phase3a_training/replay_v3_offline_2b108.py --split validation
"""

from __future__ import annotations

import sys

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import argparse
import time
from pathlib import Path
from typing import Any, Dict, List

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
from export_v3_onnx_2b108 import OUTPUT_NAMES  # noqa: E402
from train_v3_2b108 import mask_builder  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

RUN = C.RUN_DIR


def rss_mb() -> float | None:
    try:
        import psutil

        return float(psutil.Process().memory_info().rss) / (1024.0 * 1024.0)
    except Exception:
        return None


def collect_onnx(sess, data: SplitData, mb, batch_size: int = 64) -> Dict[str, np.ndarray]:
    n = data.n
    chunks: Dict[str, List[np.ndarray]] = {}

    def push(k: str, v: np.ndarray) -> None:
        chunks.setdefault(k, []).append(v)

    for s in range(0, n, batch_size):
        idx = np.arange(s, min(n, s + batch_size))
        hist, tm, tmask = data.windows(idx)
        team = data.L["team"][idx].astype(np.int64)
        cand = mb.build(team)
        feed = {
            "self_history": hist.astype(np.float32),
            "teammates": tm.astype(np.float32),
            "temporal_mask": tmask.astype(np.float32),
            "teammate_mask": np.repeat(tmask[:, :, None], 4, axis=2).astype(np.float32),
            "candidate_mask": cand.astype(bool),
            "team_idx": team,
            "role_idx": data.L["role_idx"][idx].astype(np.int64),
            "stage_idx": data.L["stage_idx"][idx].astype(np.int64),
        }
        res = sess.run(OUTPUT_NAMES, feed)
        o = dict(zip(OUTPUT_NAMES, res))
        push("state_logits", o["state_logits"])
        # `sector_transition_logits` no V3 = head binaria "ocorre transicao de setor" (2 classes)
        push("tr_occurs_logits", o["sector_transition_logits"])
        push("next_sector_logits", o["next_sector_logits"])
        push("spot_logits", o["spot_logits_raw"])
        push("transition_logits", o["transition_logits"])
        push("trigger_logits", o["exit_trigger_logits"])
        push("cand", cand)
        push("team", team)
        push("has_valid_candidate", o["has_valid_candidate"])
        push("selected_spot_id_onnx", o["selected_spot_id"])

    for k in [
        "state", "transition_occurs", "next_sector", "next_sector_mask", "spot", "spot_mask",
        "transition", "exit_trigger", "role_idx", "stage_idx",
    ]:
        chunks.setdefault(k, []).append(data.L[k][:n])

    out = {k: np.concatenate(v, axis=0) for k, v in chunks.items()}
    # evaluate_predictions espera `sector_logits` = logits da head de setor futuro
    out["sector_logits"] = out.pop("next_sector_logits")
    return out


def latency_probe(sess, data: SplitData, mb, batch: int, rounds: int = 60) -> Dict[str, Any]:
    lat = []
    for r in range(rounds):
        idx = np.arange(r * batch, r * batch + batch)
        hist, tm, tmask = data.windows(idx)
        team = data.L["team"][idx].astype(np.int64)
        feed = {
            "self_history": hist.astype(np.float32),
            "teammates": tm.astype(np.float32),
            "temporal_mask": tmask.astype(np.float32),
            "teammate_mask": np.repeat(tmask[:, :, None], 4, axis=2).astype(np.float32),
            "candidate_mask": mb.build(team).astype(bool),
            "team_idx": team,
            "role_idx": data.L["role_idx"][idx].astype(np.int64),
            "stage_idx": data.L["stage_idx"][idx].astype(np.int64),
        }
        t0 = time.perf_counter()
        sess.run(OUTPUT_NAMES, feed)
        lat.append((time.perf_counter() - t0) * 1000.0)
    a = np.array(lat)
    return {
        "batch": int(batch),
        "rounds": int(rounds),
        "p50_ms": float(np.percentile(a, 50)),
        "p95_ms": float(np.percentile(a, 95)),
        "mean_ms": float(a.mean()),
        "min_ms": float(a.min()),
        "max_ms": float(a.max()),
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--split", default="validation", choices=["validation", "train"])
    args = ap.parse_args()
    if args.split == "test":
        raise SystemExit("ABORT: replay nunca consome o split reservado")

    C.set_threads(C.NUM_THREADS)

    manifest_path = RUN / "onnx_export_manifest.json"
    if not manifest_path.exists():
        raise SystemExit("ABORT: onnx_export_manifest.json ausente")
    man = C.json_load(manifest_path)

    onnx_path = C.REPO / man["files"]["onnx"]["path"]
    data_path = C.REPO / man["files"]["onnx_data"]["path"]
    onnx_sha = C.sha256_file(onnx_path)
    data_sha = C.sha256_file(data_path)
    if onnx_sha != man["files"]["onnx"]["sha256"] or data_sha != man["files"]["onnx_data"]["sha256"]:
        raise SystemExit("ABORT: hashes do ONNX candidato divergem do manifesto")

    import onnxruntime as ort

    opts = ort.SessionOptions()
    opts.intra_op_num_threads = C.NUM_THREADS
    opts.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL
    rss_before = rss_mb()
    sess = ort.InferenceSession(str(onnx_path), opts, providers=["CPUExecutionProvider"])

    data = SplitData(args.split)
    mb = mask_builder()
    ctx = E.load_eval_context()

    t0 = time.perf_counter()
    preds = collect_onnx(sess, data, mb, batch_size=64)
    collect_sec = time.perf_counter() - t0

    metrics = E.evaluate_predictions(
        preds, ctx["cat"], ctx["required_idx"], ctx["canary_idx"], with_calibration=True
    )

    # coerencia ONNX x metricas: selected_spot_id do grafo deve casar com o decoder conjunto
    from v3_data_2b108 import joint_decode, macro_index_array

    macro_idx = macro_index_array(ctx["cat"]["macros"])
    dec = joint_decode(preds["spot_logits"], preds["sector_logits"], preds["cand"], macro_idx)
    sel_graph = preds["selected_spot_id_onnx"]
    rows_consistent = int((dec["selected_spot"] == sel_graph).sum())
    graph_vs_decoder = C.frac(rows_consistent, int(sel_graph.shape[0]))

    side_invalid = metrics["structural"]["masked_decoded_side_invalid_rate"]["value"]
    mismatch = metrics["structural"]["decoded_joint_sector_spot_mismatch"]["value"]

    latency = {
        "batch_1": latency_probe(sess, data, mb, 1, rounds=80),
        "batch_5": latency_probe(sess, data, mb, 5, rounds=60),
    }

    rss_after = rss_mb()
    spot_block = metrics["heads"]["spot_decoded"]
    overall = metrics["contextual_diversity"]["overall"]

    replayed = {
        "artifact": "replay_offline_v3",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "split": args.split,
        "rows": int(data.n),
        "authority": "NONE",
        "deployed_to_cs2": False,
        "inputs": {"onnx": {"path": C.rel(onnx_path), "sha256": onnx_sha},
                   "onnx_data": {"path": C.rel(data_path), "sha256": data_sha}},
        "runtime": {
            "provider": "CPUExecutionProvider",
            "intra_op_num_threads": C.NUM_THREADS,
            "graph_optimization": "ORT_ENABLE_ALL",
            "collect_seconds": collect_sec,
            "throughput_rows_per_second": float(data.n) / collect_sec if collect_sec > 0 else None,
            "latency": latency,
            "rss_mb_before": rss_before,
            "rss_mb_after": rss_after,
        },
        "structural_gates": {
            "masked_decoded_side_invalid_rate": side_invalid,
            "decoded_joint_sector_spot_mismatch": mismatch,
            "raw_independent_sector_spot_mismatch": metrics["structural"]["raw_independent_sector_spot_mismatch"],
            "raw_side_invalid_rate": metrics["structural"]["raw_side_invalid_rate"],
            "neural_no_valid_candidate": metrics["structural"]["neural_no_valid_candidate"],
        },
        "decoder_diagnostics": metrics["decoder_diagnostics"],
        "spot": {
            "macro_f1_decoded": spot_block["macro_f1"],
            "macro_f1_raw": metrics["heads"]["spot_raw"]["macro_f1"],
            "top1": metrics["spot_rank_decoded"].get("top1"),
            "top3": metrics["spot_rank_decoded"].get("top3"),
            "top5": metrics["spot_rank_decoded"].get("top5"),
            "mrr": metrics["spot_rank_decoded"].get("mrr"),
            "mean_rank": metrics["spot_rank_decoded"].get("mean_rank"),
            "effective_predicted_classes": spot_block["effective_predicted_classes"],
            "concentration_top_class": overall.get("top", [{}])[0] if overall.get("top") else None,
        },
        "other_heads": {
            "state_macro_f1": metrics["heads"]["state"]["macro_f1"],
            "next_sector_macro_f1": metrics["heads"]["next_sector"]["macro_f1"],
            "transition_macro_f1": metrics["heads"]["transition"]["macro_f1"],
            "exit_trigger_macro_f1": metrics["heads"]["exit_trigger"]["macro_f1"],
            "transition_occurs_macro_f1": metrics["heads"]["transition_occurs"]["macro_f1"],
        },
        "calibration": {
            "ece_bins": C.ECE_BINS,
            "state_ece": metrics["heads"]["state"].get("calibration", {}).get("ece"),
            "state_brier": metrics["heads"]["state"].get("brier"),
            "spot_ece": spot_block.get("calibration", {}).get("ece"),
            "spot_brier": spot_block.get("brier"),
        },
        "contextual_diversity": metrics["contextual_diversity"],
        "composite": metrics["composite"],
        "required_class_recall": metrics["required_class_recall"],
        "authoritative_mask_recall": metrics["authoritative_mask_recall"],
        "onnx_graph_vs_python_decoder_agreement": graph_vs_decoder,
        "onnx_graph_vs_python_decoder_note": (
            "selected_spot_id do grafo = argmax da head de spot mascarada; "
            "o decoder conjunto combina log p_spot + log p_setor e pode divergir por construcao"
        ),
        "gates": {
            "side_invalid_zero": side_invalid["numerator"] == 0,
            "joint_mismatch_zero": mismatch["numerator"] == 0,
            "hashes_match_manifest": True,
        },
        "verdict": "POSITIONING_V3_OFFLINE_REPLAY_OK"
        if (side_invalid["numerator"] == 0 and mismatch["numerator"] == 0)
        else "POSITIONING_V3_OFFLINE_REPLAY_GATE_FAILED",
    }

    sha = C.json_dump(RUN / "replay_offline_v3.json", replayed)
    st = C.State()
    st.set(status="REPLAY_DONE", replay_offline_sha256=sha)
    st.complete("offline_replay", {"replay_offline_v3.json": sha})
    C.Ledger().append(
        phase="REPLAY", step="offline_v3",
        gates=replayed["gates"],
        decision="PROCEED" if replayed["verdict"].endswith("OK") else "ABORT",
        outputs={"replay_offline_v3": sha},
        next_action="finalize",
    )
    print(
        f"[replay] split={args.split} side_invalid={side_invalid['expression']} "
        f"mismatch={mismatch['expression']} mrr={replayed['spot']['mrr']:.4f} "
        f"p50(b1)={latency['batch_1']['p50_ms']:.2f}ms p95(b5)={latency['batch_5']['p95_ms']:.2f}ms"
    )
    return 0 if replayed["verdict"].endswith("OK") else 1


if __name__ == "__main__":
    raise SystemExit(main())
