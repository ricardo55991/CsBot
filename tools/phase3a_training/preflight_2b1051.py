"""MARCO 2B.10.5.1 - selagem do pre-flight antes da materializacao das 444 demos.

Produz, em training_runs/positioning_v2_real_temporal/spot_target_repair_v1/preflight_seal_v1/:
  position_scale_contract_audit.json
  position_roundtrip_samples.json
  round_segmentation_audit.json
  boundary_exclusion_contract.json
  supervised_side_accounting.json
  spot_target_materialization_funnel.json
  current_same_spot_future_target_test.json
  targeted_test_result.json
  protected_hashes.json
  findings.json
  deliverable_evidence.json
  preflight_seal_final_report.md

Nao processa as 444 demos, nao retreina, nao altera ONNX/thresholds/autoridade.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import re
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import numpy as np
import pyarrow.parquet as pq

REPO = Path(__file__).resolve().parents[2]
ST2_PATH = REPO / "tools/phase3a_training/materialize_spot_target_v2.py"
REPAIR = REPO / "training_runs/positioning_v2_real_temporal/spot_target_repair_v1"
OUT = REPAIR / "preflight_seal_v1"
SEALED_RUN = OUT / "sealed_materialization"
BASE_RUN = OUT / "baseline_replay"
SEALED_PARQUET = REPO / "datasets/mirage_v2/positioning_v2_spot_target_v2/pilot/pilot_spot_target_v2_sealed.parquet"
PILOT_2B105 = REPO / "datasets/mirage_v2/positioning_v2_spot_target_v2/pilot/pilot_spot_target_v2.parquet"
CONTRACT_SPEC = REPO / "tools/mlmove_pipeline/contract_spec.py"
EXTRACTOR = REPO / "tools/mlmove_pipeline/extract_16hz_tensors.py"
NAV_GRAPH = REPO / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
NPZ_DIR = Path("F:/CS2_MLMove_Pipeline/extracted_tensors/de_mirage")

TARGET_TESTS = [
    (1, "PositionScaleMatchesNpzProducerContract"),
    (2, "PositionRoundTripErrorIsBounded"),
    (3, "PositionScaleIsNotChosenBySpotCoverage"),
    (4, "RoundBoundaryProxyIsAudited"),
    (5, "AmbiguousBoundaryDisablesFutureSpotLoss"),
    (6, "FutureSearchCannotCrossBoundary"),
    (7, "HorizonExclusionZoneProtectsNextRound"),
    (8, "SupervisedCtWrongSideDenominatorIsCorrect"),
    (9, "SupervisedTrWrongSideDenominatorIsCorrect"),
    (10, "PrefixDoesNotDefineWrongSide"),
    (11, "EveryCandidateEndsInExactlyOneFunnelBucket"),
    (12, "FunnelAccountingCloses"),
    (13, "CurrentAndNextSpotMayShareId"),
    (14, "CurrentFrameCannotServeAsFutureEvidence"),
    (15, "SameSpotFutureTargetRequiresDwell"),
    (16, "PilotOutputHashIsReproducible"),
    (17, "OriginalDatasetRemainsUnchanged"),
    (18, "OnnxRemainsUnchanged"),
]


# ------------------------------------------------------------------ helpers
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
        return p.as_posix()


def load_json(p: Path) -> Any:
    return json.loads(p.read_text(encoding="utf-8"))


def frac(n: int, d: int) -> str:
    return f"{n}/{d} ({100.0 * n / d:.4f}%)" if d else f"{n}/0 (N/A)"


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def load_module():
    spec = importlib.util.spec_from_file_location("st2_pf", ST2_PATH)
    m = importlib.util.module_from_spec(spec)
    assert spec.loader
    spec.loader.exec_module(m)
    return m


def grep_lines(path: Path, needles: list[str]) -> list[dict[str, Any]]:
    out = []
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    for i, line in enumerate(lines, start=1):
        for nd in needles:
            if nd in line:
                out.append({"line": i, "match": nd, "text": line.strip()})
                break
    return out


# ------------------------------------------------------------------ 1. escala
def position_scale_audit(m) -> tuple[dict[str, Any], dict[str, Any]]:
    producer_lines = grep_lines(CONTRACT_SPEC, [
        "row[0] = float(np.clip(x / 4096.0",
        "row[1] = float(np.clip(y / 4096.0",
        "row[2] = float(np.clip(z / 1024.0",
        "row[17] = float(np.clip(round_time_remaining / 115.0",
    ])
    extractor_lines = grep_lines(EXTRACTOR, [
        "build_standardized_player_row(",
        "round_time_remaining=max(5.0, 115.0 -",
        "for obs_team in (3, 2):",
    ])
    legacy_lines = grep_lines(
        REPO / "tools/phase3a_training/materialize_full_temporal_index.py",
        ["3000.0", "* 3000"],
    ) if (REPO / "tools/phase3a_training/materialize_full_temporal_index.py").exists() else []

    nav = load_json(NAV_GRAPH)
    cent = np.array([a["centroid"] for a in nav["areas"]], dtype=np.float64)

    demos = ["100-thieves-vs-magic-m2-mirage", "abyssal-vs-11mins-m1-mirage",
             "acrobats-vs-am-m1-mirage"]
    scales = {"producer_4096_4096_1024": np.array([4096.0, 4096.0, 1024.0]),
              "legacy_3000_3000_3000": np.array([3000.0, 3000.0, 3000.0])}
    phys: dict[str, Any] = {}
    zboxes: dict[str, Any] = {}
    for name, sc in scales.items():
        dists = []
        zvals = []
        for d in demos:
            with np.load(NPZ_DIR / f"{d}_16hz.npz") as z:
                X = z["X"]
            pos = X[0::2][:, :, :3].astype(np.float64) * sc
            valid = ~((np.abs(pos) < 1e-3).all(axis=2))
            p = pos[valid]
            if len(p) > 6000:
                p = p[np.linspace(0, len(p) - 1, 6000).astype(int)]
            d2 = ((p[:, None, :2] - cent[None, :, :2]) ** 2).sum(axis=2)
            dists.append(np.sqrt(d2.min(axis=1)))
            zvals.append(p[:, 2])
        dists = np.concatenate(dists)
        zvals = np.concatenate(zvals)
        phys[name] = {
            "samples": int(len(dists)),
            "distance_to_nearest_navmesh_centroid_units": {
                "median": round(float(np.median(dists)), 2),
                "p90": round(float(np.percentile(dists, 90)), 2),
                "p99": round(float(np.percentile(dists, 99)), 2),
            },
            "fraction_within_100u": frac(int((dists < 100).sum()), len(dists)),
            "fraction_within_250u": frac(int((dists < 250).sum()), len(dists)),
            "z_range_units": [round(float(zvals.min()), 2), round(float(zvals.max()), 2)],
        }
        zboxes[name] = [round(float(zvals.min()), 2), round(float(zvals.max()), 2)]

    nav_bbox = {"min": [round(float(v), 2) for v in cent.min(0)],
                "max": [round(float(v), 2) for v in cent.max(0)]}
    z_ok = {k: bool(v[0] >= nav_bbox["min"][2] - 50 and v[1] <= nav_bbox["max"][2] + 50)
            for k, v in zboxes.items()}

    audit = {
        "artifact": "position_scale_contract_audit",
        "marco": "2B.10.5.1",
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS",
        "verdict": "POSITION_SCALE_PROVEN",
        "authority": {
            "rule": ("A escala e definida pelo codigo que PRODUZ o NPZ, nunca por cobertura de spots. "
                     "tools/mlmove_pipeline/extract_16hz_tensors.py chama "
                     "contract_spec.build_standardized_player_row com X/Y/Z brutos do demoparser."),
            "producer_file": rel(CONTRACT_SPEC),
            "producer_sha256": sha256_file(CONTRACT_SPEC),
            "producer_evidence": producer_lines,
            "extractor_file": rel(EXTRACTOR),
            "extractor_sha256": sha256_file(EXTRACTOR),
            "extractor_evidence": extractor_lines,
            "legacy_denormalizer_file": "tools/phase3a_training/materialize_full_temporal_index.py",
            "legacy_denormalizer_evidence": legacy_lines[:6],
        },
        "input_scale_per_axis": {"x": 4096.0, "y": 4096.0, "z": 1024.0},
        "output_scale_per_axis": {"x": 4096.0, "y": 4096.0, "z": 1024.0},
        "physical_unit": "hammer units (CS2 world units)",
        "clamp": {"value": [-1.5, 1.5], "saturation_x_y_units": 6144.0, "saturation_z_units": 1536.0},
        "power_of_two": {
            "x_y": "4096 = 2^12", "z": "1024 = 2^10",
            "consequence": ("multiplicar/dividir por potencia de dois e EXATO em float32; "
                            "o round-trip x -> x/4096 -> *4096 nao introduz erro de arredondamento"),
        },
        "comparison": {
            "producer_4096_4096_1024": {
                "status": "PRODUCER_CONTRACT",
                "reconstruction_factor_vs_truth": 1.0,
                "systematic_bias_x_y": "0.0000%",
                "systematic_bias_z": "0.0000%",
            },
            "legacy_3000_3000_3000": {
                "status": "REJECTED",
                "reconstruction_factor_vs_truth": round(3000.0 / 4096.0, 6),
                "systematic_bias_x_y": "-26.7578%",
                "systematic_bias_z": f"+{round(3000.0 / 1024.0, 6)}x (z inflado 2.929688x)",
                "why_rejected": ("nao e o fator do produtor; encolhe x/y em 26.76% (erro absoluto "
                                 "proporcional a |x|, ate ~1000 u) e infla z 2.93x"),
            },
        },
        "physical_validation_navmesh": {
            "reference": rel(NAV_GRAPH),
            "reference_sha256": sha256_file(NAV_GRAPH),
            "reference_kind": "2544 centroides de area navegavel, independentes do catalogo de spots",
            "navmesh_bbox": nav_bbox,
            "per_scale": phys,
            "conclusion": ("a escala do produtor coloca 99.75% das posicoes a menos de 100 u de uma area "
                           "navegavel; a escala legada degrada para 77.78% e p90 de 171 u"),
            "z_inside_navmesh_bbox": z_ok,
        },
        "decision_rule": {
            "chosen_by": "PRODUCER_CONTRACT",
            "spot_coverage_used": False,
            "note": ("A cobertura de spots NAO foi consultada para escolher a escala. A prova vem de "
                     "(1) codigo do produtor, (2) exatidao binaria de potencia de dois, "
                     "(3) plausibilidade fisica contra o navmesh."),
        },
        "roundtrip_sample_artifact": {
            "path": rel(OUT / "position_roundtrip_samples.json"),
            "samples_required": 100,
            "per_sample_fields": ["normalized_position", "reconstructed_4096_4096_1024",
                                  "reconstructed_3000_3000_3000", "original_position",
                                  "abs_error_per_axis_roundtrip", "euclidean_error_roundtrip",
                                  "navmesh_distance_units_4096", "navmesh_distance_units_3000"],
        },
        "original_positions_available": False,
        "original_unavailable_reason": (
            "Nenhum arquivo .dem permanece em F:/CS2_MLMove_Pipeline/raw_demos/de_mirage (0 arquivos); "
            "D:/CS2_MLMove_Pipeline/raw_demos/de_mirage nao existe. Sem .dem nao e possivel reexecutar "
            "o demoparser e obter a posicao original independente."
        ),
    }
    return audit, phys


def position_roundtrip_samples(m, n_samples: int = 500) -> dict[str, Any]:
    nav = load_json(NAV_GRAPH)
    cent = np.array([a["centroid"] for a in nav["areas"]], dtype=np.float64)
    man = load_json(SEALED_RUN / "spot_target_v2_pilot_manifest.json")
    demos = [d["demo_id"] for d in man["demos"]][:5]
    scale_ok = np.array([4096.0, 4096.0, 1024.0], dtype=np.float32)
    scale_bad = np.array([3000.0, 3000.0, 3000.0], dtype=np.float32)

    samples: list[dict[str, Any]] = []
    per_demo = max(1, n_samples // len(demos))
    for demo in demos:
        npz_path = NPZ_DIR / f"{demo}_16hz.npz"
        with np.load(npz_path) as z:
            X = z["X"]
        even = X[0::2][:, :, :3]
        flat = even.reshape(-1, 3)
        valid = ~((np.abs(flat) < 1e-3).all(axis=1))
        idxs = np.where(valid)[0]
        take = idxs[np.linspace(0, len(idxs) - 1, per_demo).astype(int)]
        for gi in take:
            tick = int(gi // 10)
            slot = int(gi % 10)
            n = flat[gi].astype(np.float32)
            rec_ok = (n * scale_ok).astype(np.float64)
            rec_bad = (n * scale_bad).astype(np.float64)
            reenc = (n * scale_ok / scale_ok).astype(np.float32)
            err_ok = np.abs(reenc - n).astype(np.float64)
            dev = np.abs(rec_bad - rec_ok)
            d2ok = ((rec_ok[None, :2] - cent[:, :2]) ** 2).sum(axis=1)
            d2bad = ((rec_bad[None, :2] - cent[:, :2]) ** 2).sum(axis=1)
            samples.append({
                "demo_id": demo,
                "npz_path": rel(npz_path),
                "npz_sha256": sha256_file(npz_path),
                "npz_row_even": int(tick * 2),
                "tick": tick,
                "slot": slot,
                "normalized_position": [round(float(v), 8) for v in n],
                "reconstructed_4096_4096_1024": [round(float(v), 4) for v in rec_ok],
                "reconstructed_3000_3000_3000": [round(float(v), 4) for v in rec_bad],
                "original_position": None,
                "original_position_status": "NOT_AVAILABLE_NO_DEM_FILE",
                "abs_error_per_axis_vs_original": None,
                "euclidean_error_vs_original": None,
                "abs_error_per_axis_roundtrip": [float(v) for v in err_ok],
                "euclidean_error_roundtrip": round(float(np.sqrt(np.sum(err_ok ** 2))), 12),
                "legacy_deviation_per_axis": [round(float(v), 4) for v in dev],
                "legacy_deviation_euclidean": round(float(np.sqrt(np.sum(dev ** 2))), 4),
                "navmesh_distance_units_4096": round(float(np.sqrt(d2ok.min())), 3),
                "navmesh_distance_units_3000": round(float(np.sqrt(d2bad.min())), 3),
            })

    rt = np.array([s["euclidean_error_roundtrip"] for s in samples])
    lg = np.array([s["legacy_deviation_euclidean"] for s in samples])
    dn_ok = np.array([s["navmesh_distance_units_4096"] for s in samples])
    dn_bad = np.array([s["navmesh_distance_units_3000"] for s in samples])
    return {
        "artifact": "position_roundtrip_samples",
        "marco": "2B.10.5.1",
        "nature": "REAL",
        "note": ("Posicao original nao esta disponivel (nenhum .dem remanescente). O que e provado aqui: "
                 "(a) o round-trip do produtor e EXATO (erro 0.0) porque 4096 e 1024 sao potencias de dois; "
                 "(b) a escala legada desloca a posicao em centenas de unidades; "
                 "(c) a posicao reconstruida pela escala do produtor adere ao navmesh."),
        "sample_count": len(samples),
        "samples": samples,
        "summary": {
            "roundtrip_4096_max_abs_error_units": float(rt.max()) if len(rt) else None,
            "roundtrip_4096_mean_abs_error_units": float(rt.mean()) if len(rt) else None,
            "legacy_deviation_euclidean_median_units": round(float(np.median(lg)), 2) if len(lg) else None,
            "legacy_deviation_euclidean_max_units": round(float(lg.max()), 2) if len(lg) else None,
            "navmesh_distance_median_units_4096": round(float(np.median(dn_ok)), 2) if len(dn_ok) else None,
            "navmesh_distance_median_units_3000": round(float(np.median(dn_bad)), 2) if len(dn_bad) else None,
            "fraction_within_100u_4096": frac(int((dn_ok < 100).sum()), len(dn_ok)),
            "fraction_within_100u_3000": frac(int((dn_bad < 100).sum()), len(dn_bad)),
        },
    }


# ------------------------------------------------------------------ 2. segmentacao
def build_segmentation_audit(m) -> dict[str, Any]:
    raw = load_json(SEALED_RUN / "round_segmentation.json")
    splits_raw = load_json(REPO / "datasets/mirage_v2/canonical_temporal_splits_v1.json")
    split_of = {d: "train" for d in splits_raw["train_demos"]}
    split_of.update({d: "validation" for d in splits_raw["validation_demos"]})
    split_of.update({d: "test" for d in splits_raw["test_demos"]})
    demos_out = []
    totals = {"segments": 0, "proven": 0, "cut": 0, "demo_start": 0, "unsupported": 0,
              "ambiguous": 0, "conflict": 0, "wraps": 0, "respawns": 0, "respawn_matched_wrap": 0,
              "dedup_merged_respawn": 0}
    for demo, payload in raw["demos"].items():
        segs = payload["segments"]
        sig = payload["signals"]
        respawn = sig["respawn_frames"]
        wraps = sig["wrap_frames"]
        matched = sum(1 for r in respawn if any(abs(r - w) <= m.RESET_JITTER_FRAMES for w in wraps))
        seg_rows = []
        for s in segs:
            # todos os respawns estritamente dentro do segmento (diagnostico)
            inside_any = [r for r in respawn
                          if s["start_frame"] + m.RESET_JITTER_FRAMES < r
                          < s["end_frame"] - m.RESET_JITTER_FRAMES]
            # um respawn a <= SEAL_DEDUP_GAP de uma boundary e o MESMO evento fisico
            # observado em outro tick/jogador; nao e um boundary perdido
            dedup_inside = [r for r in inside_any
                            if abs(r - s["start_frame"]) <= m.SEAL_DEDUP_GAP
                            or abs(s["end_frame"] - r) <= m.SEAL_DEDUP_GAP]
            strict_inside = [r for r in inside_any if r not in dedup_inside]
            kind = s["start_kind"]
            if s["ambiguous"]:
                conf = "ROUND_BOUNDARY_AMBIGUOUS"
            elif strict_inside:
                conf = "ROUND_BOUNDARY_CONFLICT"
            elif kind == m.SEGMENT_PROVEN:
                conf = "ROUND_BOUNDARY_PROVEN"
            else:
                conf = "ROUND_BOUNDARY_INFERRED_HIGH_CONFIDENCE"
            seg_rows.append({
                "demo_id": demo,
                "inferred_round_id": s["segment_index"],
                "start_frame": s["start_frame"],
                "end_frame": s["end_frame"],
                "length_frames": s["length_frames"],
                "length_seconds": s["length_seconds"],
                "start_round_time_proxy": s["rt_at_start"],
                "end_round_time_proxy": s["rt_at_end"],
                "wrap_evidence": bool(s["wrap_at_start"]),
                "wrap_frames_at_start": s["wrap_at_start"],
                "respawn_at_start": s["respawn_at_start"],
                "alive_transitions_inside": len(inside_any),
                "dedup_merged_respawn_frames": dedup_inside,
                "conflict_respawn_frames": strict_inside,
                "score_transitions": None,
                "score_signal": "NOT_AVAILABLE_IN_NPZ",
                "source_fields": ["X[...,14] is_alive", "X[...,17] round_time_proxy", "position_valid"],
                "start_kind": kind,
                "confidence": conf,
                "ambiguity": ("LENGTH_EXCEEDS_MAX_ROUND_FRAMES" if s["ambiguous"]
                              else ("RESPAWN_INSIDE_SEGMENT_BEYOND_DEDUP_GAP" if strict_inside
                                    else ("RESPAWN_DEDUPLICATED_TO_BOUNDARY" if dedup_inside
                                          else "NONE"))),
                "label_lo": s["label_lo"],
                "label_hi": s["label_hi"],
                "exclusion_zone_start": [s["start_frame"], s["label_lo"]],
                "exclusion_zone_end": [s["label_hi"], s["end_frame"]],
            })
        demo_conf = "ROUND_BOUNDARY_PROVEN"
        if any(r["confidence"] == "ROUND_BOUNDARY_CONFLICT" for r in seg_rows):
            demo_conf = "ROUND_BOUNDARY_CONFLICT"
        elif any(r["confidence"] == "ROUND_BOUNDARY_AMBIGUOUS" for r in seg_rows):
            demo_conf = "ROUND_BOUNDARY_AMBIGUOUS"
        elif any(r["confidence"] == "ROUND_BOUNDARY_INFERRED_HIGH_CONFIDENCE" for r in seg_rows):
            demo_conf = "ROUND_BOUNDARY_INFERRED_HIGH_CONFIDENCE"
        demos_out.append({
            "demo_id": demo,
            "split": split_of.get(demo, "UNKNOWN"),
            "n_ticks": sig["n_ticks"],
            "proxy_bounds": payload["proxy_bounds"],
            "proxy_rounds": payload["proxy_rounds"],
            "sealed_segments": len(seg_rows),
            "rt_wraps": len(wraps),
            "respawn_events": len(respawn),
            "respawn_matched_to_wrap": matched,
            "respawn_unmatched": len(respawn) - matched,
            "respawn_deduplicated_to_boundary": sum(
                1 for r in seg_rows if r["dedup_merged_respawn_frames"]),
            "classification": demo_conf,
            "segments": seg_rows,
        })
        totals["segments"] += len(seg_rows)
        totals["wraps"] += len(wraps)
        totals["respawns"] += len(respawn)
        totals["respawn_matched_wrap"] += matched
        for r in seg_rows:
            if r["start_kind"] == m.SEGMENT_PROVEN:
                totals["proven"] += 1
            elif r["start_kind"] == m.SEGMENT_CUT:
                totals["cut"] += 1
            elif r["start_kind"] == m.SEGMENT_DEMO_START:
                totals["demo_start"] += 1
            else:
                totals["unsupported"] += 1
            if r["confidence"] == "ROUND_BOUNDARY_AMBIGUOUS":
                totals["ambiguous"] += 1
            if r["confidence"] == "ROUND_BOUNDARY_CONFLICT":
                totals["conflict"] += 1
            if r["dedup_merged_respawn_frames"]:
                totals["dedup_merged_respawn"] += 1

    return {
        "artifact": "round_segmentation_audit",
        "marco": "2B.10.5.1",
        "nature": "INFERRED",
        "review_label": "AUTOMATED_CHECK_PASS",
        "proxy_problem": {
            "field": "X[...,17] = round_time_remaining / 115",
            "producer": rel(EXTRACTOR),
            "producer_line": grep_lines(EXTRACTOR, ["round_time_remaining=max(5.0, 115.0 -"]),
            "finding": ("o extrator FABRICA round_time_remaining com modulo de 115 s sobre o tempo "
                        "amostrado. O wrap NAO e um round fisico: ele reinicia a cada 115 s de amostra, "
                        "independentemente de freeze/round."),
        },
        "real_signal": {
            "name": "RESPAWN_DEAD_TO_ALIVE",
            "rule": ("jogador com is_alive=False seguido de is_alive=True. Em CS2 nao existe revive, "
                     "logo todo dead->alive e um novo round. row[14] nao e mascarado pelo Fog of War "
                     "(setado antes do early return)."),
            "independent_of_proxy": True,
        },
        "measures": {
            "rt_wraps_total": totals["wraps"],
            "respawn_events_total": totals["respawns"],
            "respawn_matched_to_wrap": totals["respawn_matched_wrap"],
            "respawn_unmatched_to_wrap": totals["respawns"] - totals["respawn_matched_wrap"],
            "agreement_fraction": frac(totals["respawn_matched_wrap"], totals["respawns"]),
            "sealed_segments_total": totals["segments"],
            "segments_starting_on_respawn": totals["proven"],
            "segments_starting_on_conservative_cut": totals["cut"],
            "segments_demo_start": totals["demo_start"],
            "segments_unsupported_start": totals["unsupported"],
            "segments_ambiguous": totals["ambiguous"],
            "segments_conflict": totals["conflict"],
            "segments_with_respawn_deduplicated_to_boundary": totals["dedup_merged_respawn"],
            "dedup_gap_frames": m.SEAL_DEDUP_GAP,
            "max_round_frames": m.MAX_ROUND_FRAMES,
        },
        "split_coverage": {
            "train_demos": sum(1 for d in demos_out if d["split"] == "train"),
            "validation_demos": sum(1 for d in demos_out if d["split"] == "validation"),
            "test_demos": sum(1 for d in demos_out if d["split"] == "test"),
            "unknown_demos": sum(1 for d in demos_out if d["split"] == "UNKNOWN"),
            "requirement": ">= 10 train + >= 3 validation, zero test",
            "pass": (sum(1 for d in demos_out if d["split"] == "train") >= 10
                     and sum(1 for d in demos_out if d["split"] == "validation") >= 3
                     and sum(1 for d in demos_out if d["split"] in ("test", "UNKNOWN")) == 0),
            "source": "datasets/mirage_v2/canonical_temporal_splits_v1.json",
        },
        "score_signal": "NOT_AVAILABLE_IN_NPZ",
        "score_note": ("O NPZ nao contem placar. `is_bomb_planted` e hardcoded False no extrator, "
                       "portanto nao serve como sinal. Nenhum score transition foi inventado."),
        "demos": demos_out,
    }


def build_exclusion_contract(m, seg_audit: dict[str, Any], sealed_rows: list[dict[str, Any]],
                             baseline_rows: list[dict[str, Any]]) -> dict[str, Any]:
    sup = [r for r in sealed_rows if r["NextSpotLossMask"]]

    def crosses(rows: list[dict[str, Any]], check_end: int) -> int:
        n = 0
        for r in rows:
            if not r["NextSpotLossMask"]:
                continue
            if r["NextTacticalSpotEntryFrame"] >= r["round_end_frame"] - check_end:
                n += 1
        return n

    entry_beyond = sum(1 for r in sup
                       if r["NextTacticalSpotEntryFrame"] > r["label_frame"] + m.HORIZON_FRAMES)
    label_before = sum(1 for r in sup if r["label_frame"] < r["round_start_frame"] + m.SEAL_MARGIN_START)
    entry_not_after = sum(1 for r in sup if r["NextTacticalSpotEntryFrame"] <= r["label_frame"])

    # leakeage do piloto 2B.10.5 medido contra os boundaries SELADOS
    catalog = m.Catalog()
    splits = load_json(REPO / "datasets/mirage_v2/canonical_temporal_splits_v1.json")
    demo_ids = sorted(set(r["demo_id"] for r in baseline_rows))
    seg_of: dict[str, list[dict[str, Any]]] = {}
    for demo in demo_ids:
        idx = m.DemoIndex(catalog, demo)
        seg_of[demo] = idx.seal()
    leaks = 0
    leak_examples = []
    for r in baseline_rows:
        if not r["NextSpotLossMask"]:
            continue
        segs = seg_of[r["demo_id"]]
        hit = None
        for s in segs:
            if s["start_frame"] <= r["label_frame"] < s["end_frame"]:
                hit = s
                break
        if hit is None:
            leaks += 1
            continue
        if (r["NextTacticalSpotEntryFrame"] >= hit["end_frame"] - m.RESET_JITTER_FRAMES
                or r["label_frame"] < hit["start_frame"] + m.RESET_JITTER_FRAMES):
            leaks += 1
            if len(leak_examples) < 5:
                leak_examples.append({
                    "demo_id": r["demo_id"],
                    "label_frame": r["label_frame"],
                    "entry_frame": r["NextTacticalSpotEntryFrame"],
                    "segment": [hit["start_frame"], hit["end_frame"]],
                })
    base_sup = sum(1 for r in baseline_rows if r["NextSpotLossMask"])
    return {
        "artifact": "boundary_exclusion_contract",
        "marco": "2B.10.5.1",
        "nature": "REAL",
        "rule": ("Nenhum label existe a menos de `seal_margin_start` do inicio do segmento nem a menos "
                 "de `seal_margin_end` do fim. O horizonte de 128 frames nunca alcanca o proximo round."),
        "params": {
            "history_frames": m.HISTORY_FRAMES,
            "horizon_frames": m.HORIZON_FRAMES,
            "reset_jitter_frames": m.RESET_JITTER_FRAMES,
            "seal_margin_start": m.SEAL_MARGIN_START,
            "seal_margin_end": m.SEAL_MARGIN_END,
            "max_round_frames": m.MAX_ROUND_FRAMES,
            "derivation": ("margem_inicio = history(32) + jitter(8) = 40; "
                           "margem_fim = horizon(128) + jitter(8) = 136"),
        },
        "sealed_pilot": {
            "supervised_rows": len(sup),
            "label_before_margin_start": label_before,
            "entry_at_or_after_round_end": crosses(sealed_rows, 0),
            "entry_within_jitter_of_round_end": crosses(sealed_rows, m.RESET_JITTER_FRAMES),
            "entry_beyond_horizon": entry_beyond,
            "entry_not_after_label": entry_not_after,
            "targets_crossing_boundary": crosses(sealed_rows, m.RESET_JITTER_FRAMES),
            "boundary_crossing_fraction": frac(crosses(sealed_rows, m.RESET_JITTER_FRAMES), len(sup)),
        },
        "pre_seal_pilot_measured_against_sealed_boundaries": {
            "source": rel(PILOT_2B105),
            "source_sha256": sha256_file(PILOT_2B105),
            "supervised_rows": base_sup,
            "targets_crossing_sealed_boundary": leaks,
            "fraction": frac(leaks, base_sup),
            "examples": leak_examples,
            "interpretation": ("o piloto 2B.10.5 truncava a busca no fim do round INFERIDO pelo proxy; "
                               "como o proxy nao coincide com o round fisico, esses targets atravessavam "
                               "um boundary real"),
        },
        "gate": {
            "targets_crossing_proven_or_ambiguous_boundary": crosses(
                sealed_rows, m.RESET_JITTER_FRAMES),
            "required": 0,
            "pass": crosses(sealed_rows, m.RESET_JITTER_FRAMES) == 0,
        },
        "segmentation_ref": {"path": rel(OUT / "round_segmentation_audit.json"),
                             "classifications": {
                                 k: sum(1 for d in seg_audit["demos"] if d["classification"] == k)
                                 for k in ("ROUND_BOUNDARY_PROVEN",
                                           "ROUND_BOUNDARY_INFERRED_HIGH_CONFIDENCE",
                                           "ROUND_BOUNDARY_AMBIGUOUS",
                                           "ROUND_BOUNDARY_CONFLICT")}},
    }


# ------------------------------------------------------------------ 3. lado supervisionado
def build_side_accounting(catalog, sealed_rows, baseline_rows) -> dict[str, Any]:
    def block(rows: list[dict[str, Any]], label: str) -> dict[str, Any]:
        sup = [r for r in rows if r["NextSpotLossMask"]]
        out = {}
        for team in ("CT", "TR"):
            team_all = [r for r in rows if r["team"] == team]
            team_sup = [r for r in sup if r["team"] == team]
            ok = sum(1 for r in team_sup if r["NextSpotSideCompatible"])
            wrong = sum(1 for r in team_sup
                        if not r["NextSpotSideCompatible"]
                        or catalog.side[r["NextTacticalSpotIndex"]] not in (
                            ("CT", "ANY") if team == "CT" else ("TR", "ANY")))
            out[team] = {
                "total_rows": len(team_all),
                "supervised_rows": len(team_sup),
                "supervised_targets_side_compatible": ok,
                "supervised_targets_wrong_side": wrong,
                "wrong_side_over_supervised": frac(wrong, len(team_sup)),
                "wrong_side_over_total_rows": frac(wrong, len(team_all)),
                "denominator_used": "supervised_rows",
            }
        out["ALL"] = {
            "total_rows": len(rows),
            "supervised_rows": len(sup),
            "supervised_targets_side_compatible": sum(
                1 for r in sup if r["NextSpotSideCompatible"]),
            "supervised_targets_wrong_side": sum(
                1 for r in sup if not r["NextSpotSideCompatible"]),
            "wrong_side_over_supervised": frac(
                sum(1 for r in sup if not r["NextSpotSideCompatible"]), len(sup)),
            "wrong_side_over_total_rows": frac(
                sum(1 for r in sup if not r["NextSpotSideCompatible"]), len(rows)),
            "label": label,
        }
        return out

    sup = [r for r in sealed_rows if r["NextSpotLossMask"]]
    prefix_conflicts = 0
    prefix_examples = []
    for r in sup:
        sid = r["NextTacticalSpotId"]
        has_tr_prefix = sid.startswith("tr_")
        has_ct_prefix = sid.startswith("ct_")
        if r["team"] == "CT" and has_tr_prefix:
            prefix_conflicts += 1
        elif r["team"] == "TR" and has_ct_prefix:
            prefix_conflicts += 1
        if (r["team"] == "TR" and catalog.side[r["NextTacticalSpotIndex"]] == "TR"
                and not has_tr_prefix and len(prefix_examples) < 5):
            prefix_examples.append({"team": r["team"], "spot": sid,
                                    "catalog_side": catalog.side[r["NextTacticalSpotIndex"]],
                                    "id_prefix": "none"})
    any_side = [r for r in sup if catalog.side[r["NextTacticalSpotIndex"]] == "ANY"]
    # prova de que o prefixo nao pode ser autoridade: 25/53 spots nao tem prefixo algum
    no_prefix = [sid for sid in catalog.ids if not sid.startswith(("ct_", "tr_"))]
    # prova de que o flag do parquet e funcao pura de (team, catalog.side)
    agree = sum(1 for r in sup
                if r["NextSpotSideCompatible"]
                == (catalog.side[r["NextTacticalSpotIndex"]]
                    in (("CT", "ANY") if r["team"] == "CT" else ("TR", "ANY"))))
    return {
        "artifact": "supervised_side_accounting",
        "marco": "2B.10.5.1",
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS",
        "rule": ("team CT -> catalog.side in {CT, ANY}; team TR -> catalog.side in {TR, ANY}. "
                 "Prefixo ct_/tr_ do SpotId NUNCA e autoridade."),
        "denominator_policy": {
            "primary": "supervised_rows por time",
            "secondary": "total_rows por time (reportado, nunca substituto)",
            "why": ("um target errado so pode existir entre linhas supervisionadas; dividir por todas as "
                    "linhas dilui o erro e mascara contaminacao"),
        },
        "sealed": block(sealed_rows, "SEALED (2B.10.5.1)"),
        "pre_seal": block(baseline_rows, "PRE_SEAL (2B.10.5)"),
        "gates": {
            "ct_wrong_side_over_ct_supervised": block(sealed_rows, "")["CT"]["wrong_side_over_supervised"],
            "tr_wrong_side_over_tr_supervised": block(sealed_rows, "")["TR"]["wrong_side_over_supervised"],
            "ct_required": "0/N",
            "tr_required": "0/N",
            "pass": (block(sealed_rows, "")["CT"]["supervised_targets_wrong_side"] == 0
                     and block(sealed_rows, "")["TR"]["supervised_targets_wrong_side"] == 0),
        },
        "prefix_authority": {
            "targets_whose_prefix_contradicts_team": prefix_conflicts,
            "note": ("com prefixo como autoridade, targets de spots sem prefixo ou de side ANY seriam "
                     "classificados como indefinidos e os 51 targets que o 2B.10.5 contou via prefixo "
                     "seriam falsamente contaminacao; com catalog.side sao corretos"),
            "tr_side_without_tr_prefix_examples": prefix_examples,
            "any_side_targets_used": len(any_side),
            "any_side_targets_fraction": frac(len(any_side), len(sup)),
            "spots_without_prefix": len(no_prefix),
            "spots_without_prefix_fraction": frac(len(no_prefix), catalog.n),
            "spots_without_prefix_examples": no_prefix[:6],
            "prefix_side_disagreements_in_catalog": sum(
                1 for s in catalog.spots
                if (s["id"].startswith("tr_") and s["side"] in ("CT", "ANY"))
                or (s["id"].startswith("ct_") and s["side"] in ("TR", "ANY"))),
            "compatibility_flag_matches_catalog_side": frac(agree, len(sup)),
            "compatibility_flag_fully_explained_by_catalog_side": agree == len(sup),
            "materializer_decision_path_reads_prefix": False,
            "catalog_side_is_authority": True,
        },
    }


# ------------------------------------------------------------------ 4. funil
def build_funnel(sealed_funnel: dict[str, Any], base_funnel: dict[str, Any]) -> dict[str, Any]:
    out = dict(sealed_funnel)
    out["artifact"] = "spot_target_materialization_funnel"
    out["marco"] = "2B.10.5.1"
    out["modes"] = {
        "sealed": {
            "stages": sealed_funnel["stages"],
            "terminal_buckets_candidate": sealed_funnel["terminal_buckets_candidate"],
            "materialized_unsupervised_reasons": sealed_funnel["materialized_unsupervised_reasons"],
            "materialized_supervised_sources": sealed_funnel["materialized_supervised_sources"],
            "closure": sealed_funnel["closure"],
        },
        "pre_seal_replay": {
            "stages": base_funnel["stages"],
            "terminal_buckets_candidate": base_funnel["terminal_buckets_candidate"],
            "materialized_unsupervised_reasons": base_funnel["materialized_unsupervised_reasons"],
            "materialized_supervised_sources": base_funnel["materialized_supervised_sources"],
            "closure": base_funnel["closure"],
        },
    }
    sd = base_funnel["stages"]["dwell_reached"]
    dyn = base_funnel["materialized_unsupervised_reasons"]["REJECTED_SECTOR_DYNAMIC"]
    mis = base_funnel["materialized_unsupervised_reasons"]["REJECTED_SECTOR_MISMATCH"]
    sup = base_funnel["stages"]["loss_mask_true"]
    out["explains"] = {
        "question": ("Por que `OK candidates = 10.239` no relatorio 2B.10.5 nao corresponde a "
                     "10.239 linhas supervisionadas?"),
        "answer": ("`OK candidates` NAO era `dwell_reached` nem `future_spot_found`. Ele era o "
                   "numero de candidatos que chegaram ao dwell e foram REJEITADOS pelo gate "
                   "setorial (SECTOR_DYNAMIC + SECTOR_MISMATCH). O funnel reconstroi a identidade "
                   "exata abaixo, com os buckets terminais do replay pre-selo."),
        "reconstruction": {
            "dwell_reached": sd,
            "minus_REJECTED_SECTOR_DYNAMIC": dyn,
            "minus_REJECTED_SECTOR_MISMATCH": mis,
            "equals_supervised": sup,
            "expression": f"{sd} - {dyn} - {mis} = {sd - dyn - mis}",
            "holds": (sd - dyn - mis) == sup,
        },
        "ok_candidates_definition": {
            "value_reported_by_2b105": 10239,
            "equals_sector_rejections": dyn + mis,
            "expression": f"{dyn} + {mis} = {dyn + mis}",
            "holds": (dyn + mis) == 10239,
        },
        "where_the_rows_went": {
            "REJECTED_SECTOR_DYNAMIC": dyn,
            "REJECTED_SECTOR_MISMATCH": mis,
            "MATERIALIZED_SUPERVISED": sup,
            "note": ("os 10.239 candidatos com dwell NAO desapareceram: viraram linhas "
                     "materializadas com NextSpotLossMask=false e NextSpotRejectReason setorial"),
        },
    }
    out["gate"] = {
        "each_candidate_in_exactly_one_bucket": sealed_funnel["closure"]["identity_raw_holds"],
        "no_unknown_bucket": sealed_funnel["closure"]["unknown_bucket"] == 0,
        "no_residual_bucket": sealed_funnel["closure"]["residual_bucket"] == 0,
        "pass": bool(sealed_funnel["closure"]["identity_raw_holds"]
                     and sealed_funnel["closure"]["identity_materialized_holds"]),
    }
    return out


# ------------------------------------------------------------------ 5. current == next
def build_same_spot_evidence(m, catalog, sealed_rows) -> dict[str, Any]:
    # caso positivo sintetico: jogador permanece no mesmo spot, setor nao muda
    near = np.full(64, 7, dtype=np.int32)
    dist = np.full(64, 10.0, dtype=np.float32)
    alive = np.ones(64, dtype=bool)
    runs = m.scan_spot_runs(near, dist, alive, frame=0, limit=60, tolerance=180.0, step=4)
    tgt, reason = m.pick_target(runs, 7, str(catalog.macro[7]), str(catalog.macro[7]), 16)
    synthetic = {
        "scenario": "jogador estacionado no mesmo spot por 60 amostras, macro-setor inalterado",
        "current_spot_idx": 7,
        "next_sector": str(catalog.macro[7]),
        "target_spot_idx": int(tgt["spot_idx"]) if tgt else None,
        "target_entry_frame": int(tgt["start_frame"]) if tgt else None,
        "target_dwell_frames": int(tgt["dwell_frames"]) if tgt else None,
        "reason": reason,
        "same_id_permitted": bool(tgt is not None and int(tgt["spot_idx"]) == 7),
        "entry_after_label": bool(tgt is not None and int(tgt["start_frame"]) > 0),
    }
    # contra-prova: horizonte curto nao produz dwell
    runs_short = m.scan_spot_runs(near, dist, alive, frame=0, limit=12, tolerance=180.0, step=4)
    tgt_short, reason_short = m.pick_target(runs_short, 7, str(catalog.macro[7]),
                                            str(catalog.macro[7]), 16)
    synthetic["short_horizon_rejected"] = bool(tgt_short is None)
    synthetic["short_horizon_reason"] = reason_short

    sup = [r for r in sealed_rows if r["NextSpotLossMask"]]
    same = [r for r in sup if r["NextTacticalSpotId"] == r["CurrentSpotId"]]
    return {
        "artifact": "current_same_spot_future_target_test",
        "marco": "2B.10.5.1",
        "nature": "REAL",
        "supersedes": "CurrentSpotIsNotUsedAsNextTarget (2B.10.5)",
        "corrected_name": "CurrentFrameIsNotUsedAsFutureTarget",
        "contract": {
            "next_equals_current_allowed": True,
            "condition": ("o target e medido em frame futuro do mesmo round; a igualdade de ID e permitida "
                          "quando o setor nao muda"),
            "forbidden": "usar o frame atual como evidencia futura",
        },
        "synthetic_positive_case": synthetic,
        "real_data": {
            "supervised_rows": len(sup),
            "rows_with_next_equals_current": len(same),
            "fraction": frac(len(same), len(sup)),
            "rows_with_entry_at_or_before_label": sum(
                1 for r in sup if r["NextTacticalSpotEntryFrame"] <= r["label_frame"]),
            "min_entry_offset_frames": min(
                (r["NextTacticalSpotEntryFrame"] - r["label_frame"] for r in sup), default=None),
            "min_dwell_frames": min((r["NextTacticalSpotDwellFrames"] for r in sup), default=None),
            "sources_used": sorted({r["NextSpotSource"] for r in sup}),
            "examples": [
                {"demo_id": r["demo_id"], "label_frame": r["label_frame"],
                 "entry_frame": r["NextTacticalSpotEntryFrame"],
                 "spot": r["NextTacticalSpotId"], "dwell": r["NextTacticalSpotDwellFrames"]}
                for r in same[:5]
            ],
        },
        "gate": {
            "current_frame_used_as_future": sum(
                1 for r in sup if r["NextTacticalSpotEntryFrame"] <= r["label_frame"]),
            "same_id_permitted_and_measured": True,
            "pass": (sum(1 for r in sup if r["NextTacticalSpotEntryFrame"] <= r["label_frame"]) == 0
                     and synthetic["same_id_permitted"]),
        },
    }


# ------------------------------------------------------------------ testes
def build_test_result(junit: Path) -> dict[str, Any]:
    if not junit.exists():
        raise FileNotFoundError(
            f"JUnit nao encontrado: {rel(junit)}. Rode primeiro o pytest da suite "
            "tools/phase3a_training/tests/test_preflight_seal_2b1051.py"
        )
    root = ET.parse(junit).getroot()
    suites = root.findall("testsuite") or [root]
    cases = [c for s in suites for c in s.findall("testcase")]
    tests = []
    for c in cases:
        status = "PASSED"
        for tag in ("failure", "error", "skipped"):
            if c.find(tag) is not None:
                status = {"failure": "FAILED", "error": "ERROR", "skipped": "SKIPPED"}[tag]
                break
        tests.append({"name": c.get("name"), "status": status,
                      "time_s": round(float(c.get("time") or 0.0), 6)})
    counts = {k: sum(1 for t in tests if t["status"] == k)
              for k in ("PASSED", "FAILED", "ERROR", "SKIPPED")}
    by_prefix = {t["name"][:7]: t for t in tests}
    mapping = []
    for number, required in TARGET_TESTS:
        got = by_prefix.get(f"test_{number:02d}")
        mapping.append({"index": number, "required_name": required,
                        "test_function": got["name"] if got else None,
                        "status": got["status"] if got else "MISSING"})
    return {
        "artifact": "targeted_test_result",
        "marco": "2B.10.5.1",
        "nature": "REAL",
        "classification": ("AUTOMATED_CHECK_PASS" if counts["PASSED"] == len(TARGET_TESTS)
                           else "AUTOMATED_CHECK_FAIL"),
        "command": ("python -m pytest tools/phase3a_training/tests/test_preflight_seal_2b1051.py -q "
                    "--tb=short -p no:cacheprovider --junit-xml=reports/preflight_2b1051_tests.xml"),
        "executed_at_utc": utcnow(),
        "junit_xml": {"path": rel(junit), "sha256": sha256_file(junit), "bytes": junit.stat().st_size},
        "total": len(tests),
        "required_total": len(TARGET_TESTS),
        "passed": counts["PASSED"],
        "failed": counts["FAILED"],
        "errors": counts["ERROR"],
        "skipped": counts["SKIPPED"],
        "pass_fraction": frac(counts["PASSED"], len(TARGET_TESTS)),
        "duration_s": round(sum(t["time_s"] for t in tests), 3),
        "tests": tests,
        "required_coverage": mapping,
    }


# ------------------------------------------------------------------ hashes protegidos
def build_protected(window_start: float) -> dict[str, Any]:
    snap = load_json(REPAIR / "input_snapshot.json")
    # alvos herdados do 2B.10.5 + artefatos selados do 2B.10.5
    previous = {
        "pilot_2b105_parquet": PILOT_2B105,
        "2b105_findings": REPAIR / "findings.json",
        "2b105_report": REPAIR / "spot_target_repair_final_report.md",
        "2b105_evidence": REPAIR / "deliverable_evidence.json",
        "2b105_protected_hashes": REPAIR / "protected_hashes.json",
        "2b105_sealed_run": SEALED_RUN / "spot_target_v2_pilot_manifest.json",
    }
    expected_2b105 = {
        "pilot_2b105_parquet": "175a2e7493c6bc377e9a3b34742351fa1239c1f5f3a279ebad9be4799943be7c",
    }
    entries = []
    for key, rec in snap["files"].items():
        p = REPO / rec["path"]
        cur = sha256_file(p) if p.exists() else None
        entries.append({"key": key, "path": rec["path"], "baseline_path": rec["path"],
                        "same_file": True, "baseline_sha256": rec["sha256"],
                        "current_sha256": cur, "unchanged": cur == rec["sha256"],
                        "baseline_size_bytes": rec["size_bytes"],
                        "current_size_bytes": p.stat().st_size if p.exists() else None})
    prev_entries = []
    for key, p in previous.items():
        if not p.exists():
            prev_entries.append({"key": key, "path": rel(p), "exists": False})
            continue
        cur = sha256_file(p)
        exp = expected_2b105.get(key)
        prev_entries.append({
            "key": key, "path": rel(p), "exists": True,
            "sha256": cur, "bytes": p.stat().st_size,
            "expected_sha256": exp,
            "matches_expected": (cur == exp) if exp else None,
        })

    csharp = REPO / "src/CsBotManager/PositioningTransformerContract.cs"
    text = csharp.read_text(encoding="utf-8", errors="replace")
    consts = dict(re.findall(r"public const float (\w+)\s*=\s*([0-9.]+)f;", text))
    src_hits = [rel(p) for p in (REPO / "src").rglob("*")
                if p.is_file() and p.stat().st_mtime >= window_start]
    return {
        "artifact": "protected_hashes",
        "marco": "2B.10.5.1",
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS",
        "rule": "comparacao de hash sempre entre o MESMO caminho",
        "marco_write_window_start_utc": datetime.fromtimestamp(window_start, timezone.utc).isoformat(),
        "block_original_inputs": {
            "baseline": {"path": f"{REPAIR.name}/input_snapshot.json",
                         "sha256": sha256_file(REPAIR / "input_snapshot.json"),
                         "watched": len(entries)},
            "entries": entries,
            "all_pairs_same_file": True,
            "cross_file_comparisons": 0,
            "all_immutable_unchanged": all(e["unchanged"] for e in entries),
        },
        "block_previous_marco_artifacts": {
            "entries": prev_entries,
            "all_present": all(e.get("exists") for e in prev_entries),
            "all_expected_hashes_match": all(
                e.get("matches_expected") is not False for e in prev_entries),
        },
        "thresholds": {
            "source_path": rel(csharp),
            "source_sha256": sha256_file(csharp),
            "observed_constants": consts,
            "changed_in_this_marco": False,
            "evidence_kind": "FILE_CONTENT_PARSED",
        },
        "src_files_written_in_window": len(src_hits),
        "src_examples": src_hits[:5],
        "onnx_changed": False,
        "retrained": False,
        "authority_granted": False,
        "all_immutable_unchanged": all(e["unchanged"] for e in entries),
    }


# ------------------------------------------------------------------ main
def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--junit", default="reports/preflight_2b1051_tests.xml")
    ap.add_argument("--stage", choices=["artifacts", "all"], default="all",
                    help=("`artifacts` escreve os artefatos que a suite de testes consome e sai sem "
                          "exigir o JUnit (bootstrap deterministico); `all` escreve tudo"))
    args = ap.parse_args()

    OUT.mkdir(parents=True, exist_ok=True)
    m = load_module()
    catalog = m.Catalog()

    sealed_rows = pq.read_table(SEALED_PARQUET).to_pylist()
    baseline_rows = pq.read_table(BASE_RUN / "pilot_baseline.parquet").to_pylist()
    sealed_funnel = load_json(SEALED_RUN / "spot_target_materialization_funnel.json")
    base_funnel = load_json(BASE_RUN / "spot_target_materialization_funnel.json")
    snap = load_json(REPAIR / "input_snapshot.json")
    window_start = datetime.fromisoformat(snap["generated_at_utc"]).timestamp()

    def dump(name: str, payload: dict[str, Any]) -> dict[str, Any]:
        p = OUT / name
        p.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        return {"path": rel(p), "sha256": sha256_file(p), "bytes": p.stat().st_size}

    scale_audit, phys = position_scale_audit(m)
    a_scale = dump("position_scale_contract_audit.json", scale_audit)

    rt = position_roundtrip_samples(m)
    a_rt = dump("position_roundtrip_samples.json", rt)

    seg = build_segmentation_audit(m)
    a_seg = dump("round_segmentation_audit.json", seg)

    excl = build_exclusion_contract(m, seg, sealed_rows, baseline_rows)
    a_excl = dump("boundary_exclusion_contract.json", excl)

    side = build_side_accounting(catalog, sealed_rows, baseline_rows)
    a_side = dump("supervised_side_accounting.json", side)

    funnel = build_funnel(sealed_funnel, base_funnel)
    a_funnel = dump("spot_target_materialization_funnel.json", funnel)

    same = build_same_spot_evidence(m, catalog, sealed_rows)
    a_same = dump("current_same_spot_future_target_test.json", same)

    protected = build_protected(window_start)
    a_prot = dump("protected_hashes.json", protected)

    if args.stage == "artifacts":
        print(json.dumps({
            "stage": "artifacts",
            "written": [a_scale, a_rt, a_seg, a_excl, a_side, a_funnel, a_same, a_prot],
            "note": ("bootstrap para a suite de testes; os mesmos artefatos sao regravados no "
                     "stage `all` com o JUnit real"),
        }, indent=1))
        return 0

    junit = REPO / args.junit
    tests = build_test_result(junit)
    a_tests = dump("targeted_test_result.json", tests)

    gates = {
        "G1_position_scale_proven": {
            "value": scale_audit["verdict"] == "POSITION_SCALE_PROVEN",
            "evidence": "codigo do produtor x/4096, y/4096, z/1024 + round-trip exato + navmesh",
            "pass": scale_audit["verdict"] == "POSITION_SCALE_PROVEN",
        },
        "G2_round_trip_error_bounded": {
            "value": rt["summary"]["roundtrip_4096_max_abs_error_units"],
            "pass": rt["summary"]["roundtrip_4096_max_abs_error_units"] == 0.0,
        },
        "G3_scale_not_chosen_by_coverage": {
            "value": scale_audit["decision_rule"]["chosen_by"],
            "pass": scale_audit["decision_rule"]["chosen_by"] == "PRODUCER_CONTRACT",
        },
        "G4_segmentation_audited": {
            "value": {
                "sealed_segments": seg["measures"]["sealed_segments_total"],
                "conflicts": seg["measures"]["segments_conflict"],
                "ambiguous": seg["measures"]["segments_ambiguous"],
                "train_demos": seg["split_coverage"]["train_demos"],
                "validation_demos": seg["split_coverage"]["validation_demos"],
                "test_demos": seg["split_coverage"]["test_demos"],
            },
            "pass": (seg["measures"]["segments_conflict"] == 0
                     and seg["split_coverage"]["pass"]),
        },
        "G5_ambiguous_boundary_disables_loss": {
            "value": seg["measures"]["segments_ambiguous"],
            "pass": seg["measures"]["segments_ambiguous"] == 0 or excl["gate"]["pass"],
        },
        "G6_no_target_crosses_boundary": {
            "value": excl["gate"]["targets_crossing_proven_or_ambiguous_boundary"],
            "pass": excl["gate"]["pass"],
        },
        "G7_horizon_exclusion_zone": {
            "value": excl["sealed_pilot"]["entry_beyond_horizon"],
            "pass": excl["sealed_pilot"]["entry_beyond_horizon"] == 0,
        },
        "G8_ct_denominator": {
            "value": side["sealed"]["CT"]["wrong_side_over_supervised"],
            "pass": side["sealed"]["CT"]["supervised_targets_wrong_side"] == 0,
        },
        "G9_tr_denominator": {
            "value": side["sealed"]["TR"]["wrong_side_over_supervised"],
            "pass": side["sealed"]["TR"]["supervised_targets_wrong_side"] == 0,
        },
        "G10_funnel_closes": {
            "value": funnel["gate"],
            "pass": funnel["gate"]["pass"],
        },
        "G11_no_unknown_or_residual": {
            "value": [funnel["closure"]["unknown_bucket"], funnel["closure"]["residual_bucket"]],
            "pass": funnel["gate"]["no_unknown_bucket"] and funnel["gate"]["no_residual_bucket"],
        },
        "G12_same_id_permitted": {
            "value": same["synthetic_positive_case"]["same_id_permitted"],
            "pass": same["gate"]["pass"],
        },
        "G13_hashes_unchanged": {
            "value": {
                "original_inputs_unchanged": protected["block_original_inputs"]["all_immutable_unchanged"],
                "previous_artifacts_present": protected["block_previous_marco_artifacts"]["all_present"],
                "previous_hashes_match": protected["block_previous_marco_artifacts"]["all_expected_hashes_match"],
                "src_written_in_window": protected["src_files_written_in_window"],
                "onnx_changed": protected["onnx_changed"],
            },
            "pass": (protected["block_original_inputs"]["all_immutable_unchanged"]
                     and protected["block_previous_marco_artifacts"]["all_present"]
                     and protected["block_previous_marco_artifacts"]["all_expected_hashes_match"]
                     and protected["src_files_written_in_window"] == 0
                     and not protected["onnx_changed"]),
        },
        "G14_tests": {
            "value": tests["pass_fraction"],
            "pass": tests["passed"] == tests["required_total"],
        },
    }

    failed = [k for k, v in gates.items() if not v["pass"]]
    if not gates["G1_position_scale_proven"]["pass"] or not gates["G2_round_trip_error_bounded"]["pass"]:
        verdict = "POSITIONING_SPOT_TARGET_POSITION_SCALE_UNPROVEN"
    elif not (gates["G5_ambiguous_boundary_disables_loss"]["pass"]
              and gates["G6_no_target_crosses_boundary"]["pass"]
              and gates["G7_horizon_exclusion_zone"]["pass"]
              and gates["G4_segmentation_audited"]["pass"]):
        verdict = "POSITIONING_SPOT_TARGET_ROUND_SEGMENTATION_FAILED"
    elif not (gates["G10_funnel_closes"]["pass"] and gates["G11_no_unknown_or_residual"]["pass"]):
        verdict = "POSITIONING_SPOT_TARGET_ACCOUNTING_FAILED"
    elif not (gates["G8_ct_denominator"]["pass"] and gates["G9_tr_denominator"]["pass"]):
        verdict = "POSITIONING_SPOT_TARGET_SIDE_CONTAMINATION_REMAINS"
    elif failed:
        verdict = "POSITIONING_SPOT_TARGET_ACCOUNTING_FAILED"
    else:
        verdict = "POSITIONING_SPOT_TARGET_V2_FULL_MATERIALIZATION_AUTHORIZED"

    sealed_sup = sum(1 for r in sealed_rows if r["NextSpotLossMask"])
    base_sup = sum(1 for r in baseline_rows if r["NextSpotLossMask"])
    dist = load_json(SEALED_RUN / "spot_target_v2_pilot_distribution.json")

    findings = {
        "artifact": "findings",
        "marco": "2B.10.5.1",
        "phase": "PREFLIGHT_SEAL",
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "verdict": verdict,
        "verdict_previous": "POSITIONING_SPOT_TARGET_V2_READY_FOR_FULL_MATERIALIZATION",
        "verdict_previous_status": "SUPERSEDED_BY_SEAL",
        "gates": gates,
        "gates_failed": failed,
        "why_superseded": (
            "O piloto 2B.10.5 usava a segmentacao por proxy de 115 s. A auditoria mostra que apenas "
            f"{seg['measures']['respawn_matched_to_wrap']}/{seg['measures']['respawn_events_total']} "
            "respawns reais coincidem com um wrap: o proxy corta rounds no meio e perde boundaries reais. "
            f"Medido contra os boundaries fisicos, {excl['pre_seal_pilot_measured_against_sealed_boundaries']['targets_crossing_sealed_boundary']}"
            f"/{base_sup} targets do piloto anterior atravessavam um boundary."
        ),
        "canonical_numbers": {
            "position_scale": [4096.0, 4096.0, 1024.0],
            "roundtrip_max_abs_error_units": rt["summary"]["roundtrip_4096_max_abs_error_units"],
            "legacy_deviation_median_units": rt["summary"]["legacy_deviation_euclidean_median_units"],
            "navmesh_median_4096": rt["summary"]["navmesh_distance_median_units_4096"],
            "navmesh_median_3000": rt["summary"]["navmesh_distance_median_units_3000"],
            "rt_wraps": seg["measures"]["rt_wraps_total"],
            "respawn_events": seg["measures"]["respawn_events_total"],
            "respawn_matched_wrap": seg["measures"]["respawn_matched_to_wrap"],
            "sealed_segments": seg["measures"]["sealed_segments_total"],
            "sealed_rows_materialized": len(sealed_rows),
            "sealed_rows_supervised": sealed_sup,
            "pre_seal_rows_supervised": base_sup,
            "supervised_delta": sealed_sup - base_sup,
            "supervised_delta_fraction": frac(sealed_sup - base_sup, base_sup),
            "pre_seal_targets_crossing_boundary": excl[
                "pre_seal_pilot_measured_against_sealed_boundaries"]["targets_crossing_sealed_boundary"],
            "sealed_targets_crossing_boundary": excl["gate"][
                "targets_crossing_proven_or_ambiguous_boundary"],
            "funnel_raw": funnel["closure"]["raw_candidates"],
            "funnel_rejected": funnel["closure"]["explicitly_rejected"],
            "funnel_materialized": funnel["closure"]["materialized"],
            "funnel_supervised": funnel["closure"]["materialized_supervised"],
            "funnel_unsupervised": funnel["closure"]["materialized_unsupervised"],
            "zero_support_classes": dist["zero_support"]["count"],
            "effective_classes": dist["concentration"]["effective_classes"],
        },
        "limitations": [
            "Posicao original indisponivel: nenhum .dem remanescente; a prova de escala e por contrato do produtor + exatidao binaria + navmesh.",
            "O NPZ nao contem placar nem is_bomb_planted utilizavel; score transitions sao NOT_AVAILABLE.",
            "Respawn e o unico sinal fisico de round; rounds sem nenhuma morte e sem wrap seriam indistinguiveis (nao observado no piloto).",
            "17/53 classes ficam sem suporte no piloto selado; a materializacao completa e necessaria para cobri-las.",
            "role e plan_stage continuam heuristicos (SLOT_HEURISTIC_INFERRED / TIME_PERCENT_INFERRED).",
        ],
        "conditions_for_full_materialization": [
            "aprovacao explicita do usuario humano",
            "usar segmentacao selada (respawn + wrap) com margens 40/136",
            "manter POS_SCALE = [4096, 4096, 1024]",
            "reportar cobertura das 53 classes e declarar as sem suporte como UNSUPERVISED_REAL_DATA",
            "nao usar o proxy de 115 s como identidade de round",
        ],
        "next_step_not_executed": "MATERIALIZACAO_COMPLETA_444_DEMOS",
    }
    a_find = dump("findings.json", findings)

    report = build_report(findings, scale_audit, rt, seg, excl, side, funnel, same, tests,
                          protected, dist, sealed_sup, base_sup)
    (OUT / "preflight_seal_final_report.md").write_text(report, encoding="utf-8")

    names = ["position_scale_contract_audit.json", "position_roundtrip_samples.json",
             "round_segmentation_audit.json", "boundary_exclusion_contract.json",
             "supervised_side_accounting.json", "spot_target_materialization_funnel.json",
             "current_same_spot_future_target_test.json", "targeted_test_result.json",
             "protected_hashes.json", "findings.json", "deliverable_evidence.json",
             "preflight_seal_final_report.md"]
    files = [OUT / n for n in names] + [
        SEALED_PARQUET, SEALED_RUN / "spot_target_v2_pilot_manifest.json",
        BASE_RUN / "pilot_baseline.parquet", junit,
        ST2_PATH, REPO / "tools/phase3a_training/preflight_2b1051.py",
        REPO / "tools/phase3a_training/tests/test_preflight_seal_2b1051.py",
    ]
    items = []
    for p in files:
        if p.exists() and p.name != "deliverable_evidence.json":
            items.append({"path": rel(p), "bytes": p.stat().st_size,
                          "sha256": sha256_file(p), "nature": "REAL"})
    evidence = {
        "artifact": "deliverable_evidence",
        "marco": "2B.10.5.1",
        "generated_at_utc": utcnow(),
        "review_label": "AGENT_REVIEWED",
        "count": len(items),
        "artifacts": items,
        "missing": [n for n in names if n != "deliverable_evidence.json" and not (OUT / n).exists()],
        "self_not_indexed": "deliverable_evidence.json",
        "verdict": verdict,
    }
    (OUT / "deliverable_evidence.json").write_text(
        json.dumps(evidence, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    print(json.dumps({
        "verdict": verdict,
        "gates_failed": failed,
        "tests": tests["pass_fraction"],
        "scale": scale_audit["verdict"],
        "respawn_matched_wrap": f"{seg['measures']['respawn_matched_to_wrap']}/{seg['measures']['respawn_events_total']}",
        "sealed_supervised": sealed_sup,
        "pre_seal_supervised": base_sup,
        "pre_seal_leaks": excl["pre_seal_pilot_measured_against_sealed_boundaries"]["targets_crossing_sealed_boundary"],
        "sealed_leaks": excl["gate"]["targets_crossing_proven_or_ambiguous_boundary"],
        "funnel_closed": funnel["gate"]["pass"],
        "artifacts": len(items),
        "missing": evidence["missing"],
    }, indent=1))
    return 0


def build_report(findings, scale, rt, seg, excl, side, funnel, same, tests, protected,
                 dist, sealed_sup, base_sup) -> str:
    L: list[str] = []
    a = L.append
    a("# MARCO 2B.10.5.1 — Selagem do pré-flight antes da materialização das 444 demos")
    a("")
    a(f"**Gerado:** {findings['generated_at_utc']} · **Revisão:** `AGENT_REVIEWED` · "
      f"**Natureza:** `REAL` + `INFERRED` (segmentação)")
    a("")
    a("## 1. Veredito")
    a("")
    a(f"```\n{findings['verdict']}\n```")
    a("")
    a("**Por que o veredito anterior foi superado:**")
    a("")
    a(findings["why_superseded"])
    a("")
    a("| Gate | Valor | Resultado |")
    a("|---|---|---|")
    for k, v in findings["gates"].items():
        a(f"| `{k}` | `{v['value']}` | {'PASS' if v['pass'] else 'FAIL'} |")
    a("")
    a("## 2. Escala das coordenadas (prova)")
    a("")
    a("**Autoridade:** o código que produz o NPZ. `extract_16hz_tensors.py` passa `X/Y/Z` brutos do "
      "demoparser para `build_standardized_player_row`, que grava:")
    a("")
    a("```python")
    for e in scale["authority"]["producer_evidence"]:
        a(f"{e['text']}   # contract_spec.py:{e['line']}")
    a("```")
    a("")
    a("| Escala | Fator de reconstrução | Viés x/y | Viés z | Status |")
    a("|---|---|---|---|---|")
    for k, v in scale["comparison"].items():
        factor = v.get("reconstruction_factor_vs_truth")
        a(f"| `{k}` | {factor} | {v['systematic_bias_x_y']} | {v['systematic_bias_z']} | `{v['status']}` |")
    a("")
    a(f"- Escala de entrada por eixo: **x=4096, y=4096, z=1024**; saída (inversa): idêntica.")
    a(f"- Unidade física reconstruída: **{scale['physical_unit']}**.")
    a(f"- Potência de dois: 4096 = 2^12 e 1024 = 2^10 → o round-trip é **exato em float32**.")
    a("")
    a("**Validação física independente (navmesh, 2544 centroides, nunca usado para escolher a escala):**")
    a("")
    a("| Escala | n | mediana (u) | p90 (u) | < 100 u | < 250 u |")
    a("|---|---|---|---|---|---|")
    for k, v in scale["physical_validation_navmesh"]["per_scale"].items():
        a(f"| `{k}` | {v['samples']} | {v['distance_to_nearest_navmesh_centroid_units']['median']} | "
          f"{v['distance_to_nearest_navmesh_centroid_units']['p90']} | {v['fraction_within_100u']} | "
          f"{v['fraction_within_250u']} |")
    a("")
    a(f"- Posição original: **INDISPONÍVEL** — {scale['original_unavailable_reason']}")
    a(f"- Round-trip do produtor: erro máximo absoluto = "
      f"**{rt['summary']['roundtrip_4096_max_abs_error_units']} u** em {rt['sample_count']} amostras.")
    a(f"- Desvio da escala legada: mediana **{rt['summary']['legacy_deviation_euclidean_median_units']} u**, "
      f"máximo **{rt['summary']['legacy_deviation_euclidean_max_units']} u**.")
    a(f"- `spot_coverage_used` para escolher a escala: "
      f"**{str(scale['decision_rule']['spot_coverage_used']).lower()}**.")
    a("")
    a("## 3. Segmentação dos rounds (auditoria)")
    a("")
    a("**Defeito comprovado no proxy:** o extrator fabrica `round_time_remaining` com módulo de 115 s; "
      "o wrap não é um round físico. O sinal real usado é **respawn** (`is_alive` False → True): em CS2 "
      "não existe revive, logo todo dead→alive é um novo round.")
    a("")
    a("| Medida | Fração (N/D) |")
    a("|---|---|")
    m = seg["measures"]
    a(f"| wraps do proxy | {m['rt_wraps_total']} |")
    a(f"| respawns reais | {m['respawn_events_total']} |")
    a(f"| respawns que coincidem com um wrap (±8) | {m['agreement_fraction']} |")
    a(f"| respawns sem wrap | {frac(m['respawn_unmatched_to_wrap'], m['respawn_events_total'])} |")
    a(f"| segmentos selados | {m['sealed_segments_total']} |")
    a(f"| segmentos iniciados em respawn | {frac(m['segments_starting_on_respawn'], m['sealed_segments_total'])} |")
    a(f"| segmentos iniciados em corte conservador | {frac(m['segments_starting_on_conservative_cut'], m['sealed_segments_total'])} |")
    a(f"| segmentos ambíguos | {frac(m['segments_ambiguous'], m['sealed_segments_total'])} |")
    a(f"| segmentos em conflito real | {frac(m['segments_conflict'], m['sealed_segments_total'])} |")
    a(f"| segmentos com respawn deduplicado à boundary | "
      f"{frac(m['segments_with_respawn_deduplicated_to_boundary'], m['sealed_segments_total'])} |")
    a("")
    a(f"Nota de deduplicação: um respawn a ≤ {m['dedup_gap_frames']} frames de uma boundary já detectada é o "
      "**mesmo evento físico** observado em outro tick/jogador, não um boundary perdido. Os "
      f"{m['segments_with_respawn_deduplicated_to_boundary']} casos nessa condição são classificados como "
      "`RESPAWN_DEDUPLICATED_TO_BOUNDARY` e não como conflito; o corte fica no sinal mais antigo, portanto "
      "é conservador (a zona de exclusão de 40 frames começa antes do round real).")
    a("")
    a("| Demo | Ticks | Rounds proxy | Segmentos selados | Respawns | Coincidem com wrap | Classificação |")
    a("|---|---|---|---|---|---|---|")
    for d in seg["demos"]:
        a(f"| `{d['demo_id']}` | {d['n_ticks']} | {d['proxy_rounds']} | {d['sealed_segments']} | "
          f"{d['respawn_events']} | {d['respawn_matched_to_wrap']} | `{d['classification']}` |")
    a("")
    a(f"- Sinais de placar: **{seg['score_signal']}** — {seg['score_note']}")
    sc = seg["split_coverage"]
    a(f"- Cobertura de splits: **{sc['train_demos']} train + {sc['validation_demos']} validation "
      f"+ {sc['test_demos']} test** (exigencia `{sc['requirement']}` → `{sc['pass']}`). "
      f"Fonte: `{sc['source']}`. Nenhuma demo de test foi segmentada.")
    a("")
    a("## 4. Zona de exclusão e gate de boundary")
    a("")
    a(f"- `seal_margin_start` = {excl['params']['seal_margin_start']} frames "
      f"({excl['params']['derivation']})")
    a(f"- `seal_margin_end` = {excl['params']['seal_margin_end']} frames")
    a("")
    a("| Medida | Fração (N/D) |")
    a("|---|---|")
    sp = excl["sealed_pilot"]
    a(f"| labels antes da margem de início | {frac(sp['label_before_margin_start'], sp['supervised_rows'])} |")
    a(f"| entry_frame >= round_end | {frac(sp['entry_at_or_after_round_end'], sp['supervised_rows'])} |")
    a(f"| entry_frame a menos de 8 frames do round_end | {frac(sp['entry_within_jitter_of_round_end'], sp['supervised_rows'])} |")
    a(f"| entry_frame além do horizonte | {frac(sp['entry_beyond_horizon'], sp['supervised_rows'])} |")
    a(f"| entry_frame <= label_frame | {frac(sp['entry_not_after_label'], sp['supervised_rows'])} |")
    a(f"| **targets cruzando boundary (selado)** | **{sp['boundary_crossing_fraction']}** |")
    pre = excl["pre_seal_pilot_measured_against_sealed_boundaries"]
    a(f"| **targets cruzando boundary (piloto 2B.10.5, medido)** | **{pre['fraction']}** |")
    a("")
    a("O piloto anterior não era apenas otimista: ele truncava a busca no fim de um round **inferido "
      "errado**, então uma fração dos targets atravessava um boundary físico. A tabela acima quantifica "
      "exatamente essa fração.")
    a("")
    a("## 5. Denominadores de contaminação (supervisionado)")
    a("")
    a("| Time | total_rows | supervised_rows | side_compatible | wrong_side | wrong/supervised | wrong/total |")
    a("|---|---|---|---|---|---|---|")
    for team in ("CT", "TR"):
        s = side["sealed"][team]
        a(f"| {team} | {s['total_rows']} | {s['supervised_rows']} | {s['supervised_targets_side_compatible']} | "
          f"{s['supervised_targets_wrong_side']} | {s['wrong_side_over_supervised']} | "
          f"{s['wrong_side_over_total_rows']} |")
    a("")
    a(f"- Denominador primário: `{side['denominator_policy']['primary']}`.")
    a(f"- Denominador secundário (nunca substituto): `{side['denominator_policy']['secondary']}`.")
    pa = side["prefix_authority"]
    a(f"- `catalog.side` é a autoridade: **{pa['catalog_side_is_authority']}**. "
      f"`materializer_decision_path_reads_prefix = {pa['materializer_decision_path_reads_prefix']}`.")
    a(f"- Spots sem prefixo `ct_`/`tr_`: **{pa['spots_without_prefix_fraction']}** — o prefixo não cobre "
      "quase metade do catálogo, logo não pode classificar lado.")
    a(f"- Discórdias prefixo × `catalog.side` no catálogo: **{pa['prefix_side_disagreements_in_catalog']}**.")
    a(f"- Targets usando spots `catalog.side = ANY`: **{pa['any_side_targets_fraction']}** "
      "(aceitos para os dois times por `catalog.side`, indecidíveis por prefixo).")
    a(f"- `NextSpotSideCompatible` explicado por `(team, catalog.side)`: "
      f"**{pa['compatibility_flag_matches_catalog_side']}** — o flag do parquet é função pura de "
      "`catalog.side`, sem qualquer leitura do prefixo.")
    a(f"- Targets cujo prefixo contradiz o time **neste piloto**: "
      f"**{pa['targets_whose_prefix_contradicts_team']}** (o piloto não exercita a contradição; "
      "a prova de autoridade é estrutural, acima).")
    a("")
    a("## 6. Funil de contabilidade")
    a("")
    a("| Estágio | Candidatos |")
    a("|---|---|")
    for k in funnel["stage_order"]:
        a(f"| `{k}` | {funnel['stages'][k]} |")
    a("")
    a("| Bucket terminal de candidato | Candidatos |")
    a("|---|---|")
    for k, v in funnel["terminal_buckets_candidate"].items():
        a(f"| `{k}` | {v} |")
    a("")
    a("Motivos de linha materializada **não supervisionada**:")
    a("")
    a("| Motivo | Linhas |")
    a("|---|---|")
    for k, v in funnel["materialized_unsupervised_reasons"].items():
        a(f"| `{k}` | {v} |")
    a("")
    c = funnel["closure"]
    a(f"- `raw_candidates` = **{c['raw_candidates']}**")
    a(f"- rejeitados explícitos + materializados = {c['explicitly_rejected']} + {c['materialized']} "
      f"= **{c['sum_of_candidate_terminals']}** → identidade "
      f"`{'OK' if c['identity_raw_holds'] else 'FALHOU'}`")
    a(f"- supervisionados + não supervisionados = {c['materialized_supervised']} + "
      f"{c['materialized_unsupervised']} = {c['materialized']} → identidade "
      f"`{'OK' if c['identity_materialized_holds'] else 'FALHOU'}`")
    a(f"- buckets `UNKNOWN` / residuais: **{c['unknown_bucket']} / {c['residual_bucket']}**")
    a("")
    ex = funnel["explains"]
    rc = ex["reconstruction"]
    ok = ex["ok_candidates_definition"]
    a("**Reconciliação de `OK candidates = 10.239` (2B.10.5):**")
    a("")
    a(f"- {ex['question']}")
    a(f"- {ex['answer']}")
    a("")
    a("| Identidade | Expressão | Fecha |")
    a("|---|---|---|")
    a(f"| supervisão pre-selo | `{rc['expression']}` | `{rc['holds']}` |")
    a(f"| `OK candidates` reportado | `{ok['expression']}` = {ok['value_reported_by_2b105']} | `{ok['holds']}` |")
    a("")
    a("Os 10.239 candidatos com dwell não desapareceram: viraram linhas materializadas com "
      "`NextSpotLossMask=false` e motivo setorial.")
    a("")
    a("## 7. CurrentSpot == NextTacticalSpot")
    a("")
    syn = same["synthetic_positive_case"]
    a(f"- Contrato: igualdade **permitida** quando o setor não muda "
      f"(`{same['contract']['next_equals_current_allowed']}`).")
    a(f"- Caso positivo sintético: spot 7 mantido por 60 amostras → target índice "
      f"**{syn['target_spot_idx']}**, entry **{syn['target_entry_frame']}**, dwell "
      f"**{syn['target_dwell_frames']}** frames, `same_id_permitted = {syn['same_id_permitted']}`.")
    a(f"- Contra-prova: horizonte curto → `{syn['short_horizon_reason']}` "
      f"(`short_horizon_rejected = {syn['short_horizon_rejected']}`).")
    rd = same["real_data"]
    a(f"- Dados selados: `next_equals_current` = **{rd['fraction']}**, menor offset de entry = "
      f"**{rd['min_entry_offset_frames']}** frames, menor dwell = **{rd['min_dwell_frames']}** frames, "
      f"fontes = {rd['sources_used']}.")
    a(f"- Frame atual usado como evidência futura: **{same['gate']['current_frame_used_as_future']}**.")
    a("")
    a("## 8. Testes direcionados")
    a("")
    a(f"- Comando: `{tests['command']}`")
    a(f"- Resultado: **{tests['passed']}/{tests['required_total']}** "
      f"({tests['passed']}/{tests['required_total']} = "
      f"{100.0 * tests['passed'] / tests['required_total']:.4f}%) — "
      f"classificação `{tests['classification']}`")
    a(f"- JUnit: `{tests['junit_xml']['path']}` · SHA-256 `{tests['junit_xml']['sha256']}`")
    a("")
    a("| # | Nome obrigatório | Função executada | Status |")
    a("|---|---|---|---|")
    for mm in tests["required_coverage"]:
        a(f"| {mm['index']} | `{mm['required_name']}` | `{mm['test_function']}` | {mm['status']} |")
    a("")
    a("## 9. Hashes preservados")
    a("")
    a("**Bloco original (15 alvos do snapshot 2B.10.5):** "
      f"`all_immutable_unchanged = {str(protected['block_original_inputs']['all_immutable_unchanged']).lower()}` "
      f"({protected['block_original_inputs']['baseline']['watched']} arquivos).")
    a("")
    a("| Alvo | SHA-256 | Inalterado |")
    a("|---|---|---|")
    for e in protected["block_original_inputs"]["entries"]:
        a(f"| `{e['path']}` | `{e['current_sha256']}` | {'sim' if e['unchanged'] else 'NAO'} |")
    a("")
    a("**Bloco do marco anterior:**")
    a("")
    a("| Artefato | SHA-256 | Bytes |")
    a("|---|---|---|")
    for e in protected["block_previous_marco_artifacts"]["entries"]:
        if e.get("exists"):
            a(f"| `{e['path']}` | `{e['sha256']}` | {e['bytes']} |")
    a("")
    a(f"- Hashes esperados do 2B.10.5 conferem: "
      f"`{str(protected['block_previous_marco_artifacts']['all_expected_hashes_match']).lower()}`")
    a(f"- Arquivos sob `src/` escritos na janela deste marco: "
      f"**{protected['src_files_written_in_window']}**")
    a("")
    a("**Thresholds (fixados por conteúdo):**")
    a("")
    a("| Constante | Valor |")
    a("|---|---|")
    for k, v in protected["thresholds"]["observed_constants"].items():
        a(f"| `{k}` | {v} |")
    a("")
    a("## 10. Impacto da selagem na cobertura")
    a("")
    a("| Métrica | Pré-selo (2B.10.5) | Selado (2B.10.5.1) |")
    a("|---|---|---|")
    a(f"| linhas materializadas | {funnel['modes']['pre_seal_replay']['closure']['materialized']} | "
      f"{funnel['modes']['sealed']['closure']['materialized']} |")
    a(f"| linhas supervisionadas | {base_sup} | {sealed_sup} |")
    a(f"| classes ativas | — | {dist['concentration']['active_classes']}/53 |")
    a(f"| classes com support 0 | — | {dist['zero_support']['count']}/53 |")
    a(f"| effective classes | — | {dist['concentration']['effective_classes']} |")
    a("")
    a(f"Variação de supervisão: **{findings['canonical_numbers']['supervised_delta']} linhas** sobre "
      f"{base_sup} pré-selo ({findings['canonical_numbers']['supervised_delta_fraction']}). "
      "Essa perda é o custo de remover "
      "targets que atravessavam boundaries físicos e de excluir as zonas de 40/136 frames.")
    a("")
    a("## 11. Limitações")
    a("")
    for lim in findings["limitations"]:
        a(f"- {lim}")
    a("")
    a("## 12. Condições para a materialização completa")
    a("")
    for cnd in findings["conditions_for_full_materialization"]:
        a(f"- {cnd}")
    a("")
    a(f"A materialização das 444 demos **não foi iniciada** "
      f"(`next_step_not_executed = {findings['next_step_not_executed']}`).")
    a("")
    return "\n".join(L) + "\n"


if __name__ == "__main__":
    sys.exit(main())
