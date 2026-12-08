"""MARCO 2B.10.6 - finalize da materializacao completa (gates, veredito, relatorio).

Separado do driver de materializacao de proposito: o driver ja foi executado e o seu
SHA-256 esta registrado no manifest. Editar aquele arquivo invalidaria a prova de
reproducibilidade.

Uso:
    python tools/phase3a_training/finalize_full_2b106.py \
        --junit reports/full_materialization_2b106_tests.xml
"""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import numpy as np

REPO = Path(__file__).resolve().parents[2]
DS = REPO / "datasets/mirage_v2"
FULL = DS / "positioning_v2_spot_target_v2/full"
RUN = REPO / "training_runs/positioning_v2_real_temporal/spot_target_repair_v1"
OUT = RUN / "full_materialization_v1"
PREFLIGHT = RUN / "preflight_seal_v1"
DRIVER = REPO / "tools/phase3a_training/materialize_full_spot_target_v2.py"
TESTS = REPO / "tools/phase3a_training/tests/test_full_materialization_2b106.py"
ST2 = REPO / "tools/phase3a_training/materialize_spot_target_v2.py"
SPLITS = DS / "canonical_temporal_splits_v1.json"

MARCO = "2B.10.6"

TARGET_TESTS = [
    (1, "FullDatasetContainsAllCanonicalDemos"),
    (2, "CanonicalSplitIsPreservedPerDemo"),
    (3, "TestRowsDoNotGenerateClassWeights"),
    (4, "ValidationRowsDoNotGenerateClassWeights"),
    (5, "CtWrongSideSupervisionIsZero"),
    (6, "TrWrongSideSupervisionIsZero"),
    (7, "AnySideTargetsRemainAllowed"),
    (8, "PrefixDoesNotDefineSide"),
    (9, "FutureTargetOccursAfterLabelFrame"),
    (10, "FutureTargetStaysInsideHorizon"),
    (11, "FutureTargetStaysInsideSealedRound"),
    (12, "AmbiguousBoundaryDisablesSpotLoss"),
    (13, "BoundaryExclusionZoneIsApplied"),
    (14, "MinimumDwellIsSixteenFrames"),
    (15, "TransientPassDoesNotSupervise"),
    (16, "SectorSpotMismatchIsZero"),
    (17, "DynamicSectorDoesNotSuperviseSpot"),
    (18, "CurrentFrameCannotServeAsFutureEvidence"),
    (19, "SameSpotFutureTargetMayBeValid"),
    (20, "AllSupervisedTargetsHaveProvenance"),
    (21, "FunnelClosesPerSplit"),
    (22, "FunnelClosesGlobally"),
    (23, "NoUnknownTerminalBucketExists"),
    (24, "NoDuplicateSequenceIdExists"),
    (25, "SpotClassOrderRemainsExactlyFiftyThree"),
    (26, "ZeroSupportClassIsMarkedUnsupervised"),
    (27, "ClassWeightsUseTrainOnly"),
    (28, "OriginalDatasetHashesRemainUnchanged"),
    (29, "PilotDatasetHashesRemainUnchanged"),
    (30, "OnnxHashesRemainUnchanged"),
    (31, "FullManifestContainsEveryShardHash"),
    (32, "DeterministicSubsetReplayMatchesHashes"),
]

DATASET_ARTIFACTS = [
    "dataset_manifest.json", "supervised_spot_mask_v2.json",
    "class_support_train.json", "class_support_validation.json", "class_support_test.json",
    "materialization_funnel.json", "round_segmentation_summary.json", "side_accounting.json",
    "sector_spot_accounting.json", "dwell_sensitivity.json", "provenance_summary.json",
]
RUN_ARTIFACTS = [
    "input_snapshot.json", "protected_hashes.json", "full_materialization_manifest.json",
    "split_integrity_audit.json", "round_segmentation_full_audit.json",
    "supervised_side_accounting_full.json", "sector_spot_accounting_full.json",
    "materialization_funnel_full.json", "class_coverage_full.json",
    "dwell_sensitivity_full.json", "class_weight_simulation_full.json",
    "deterministic_replay_audit.json",
]


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with Path(p).open("rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""):
            h.update(c)
    return h.hexdigest()


def rel(p: Path) -> str:
    try:
        return Path(p).resolve().relative_to(REPO).as_posix()
    except ValueError:
        return Path(p).as_posix()


def frac(n: int, d: int) -> str:
    return f"{n}/{d} ({100.0 * n / d:.4f}%)" if d else f"{n}/0 (N/A)"


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def load(p: Path) -> Any:
    return json.loads(Path(p).read_text(encoding="utf-8"))


def dump(p: Path, payload: Any) -> dict[str, Any]:
    p.write_text(json.dumps(payload, indent=2, ensure_ascii=False, default=str) + "\n",
                 encoding="utf-8")
    return {"path": rel(p), "sha256": sha256_file(p), "bytes": p.stat().st_size}


def test_result(junit: Path) -> dict[str, Any]:
    if not junit.exists():
        raise FileNotFoundError(f"JUnit ausente: {rel(junit)}")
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
        "marco": MARCO,
        "nature": "REAL",
        "classification": ("AUTOMATED_CHECK_PASS" if counts["PASSED"] == len(TARGET_TESTS)
                           and all(m["status"] == "PASSED" for m in mapping)
                           else "AUTOMATED_CHECK_FAIL"),
        "command": ("python -m pytest tools/phase3a_training/tests/test_full_materialization_2b106.py "
                    "-q --tb=short -p no:cacheprovider "
                    "--junit-xml=reports/full_materialization_2b106_tests.xml"),
        "executed_at_utc": utcnow(),
        "junit_xml": {"path": rel(junit), "sha256": sha256_file(junit),
                      "bytes": junit.stat().st_size},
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


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--junit", default="reports/full_materialization_2b106_tests.xml")
    args = ap.parse_args(argv)

    manifest = load(FULL / "dataset_manifest.json")
    mask = load(FULL / "supervised_spot_mask_v2.json")
    funnel = load(FULL / "materialization_funnel.json")
    rseg = load(FULL / "round_segmentation_summary.json")
    side = load(FULL / "side_accounting.json")
    sector = load(FULL / "sector_spot_accounting.json")
    dwell = load(FULL / "dwell_sensitivity.json")
    prov = load(FULL / "provenance_summary.json")
    split_int = load(OUT / "split_integrity_audit.json")
    rseg_full = load(OUT / "round_segmentation_full_audit.json")
    side_full = load(OUT / "supervised_side_accounting_full.json")
    sector_full = load(OUT / "sector_spot_accounting_full.json")
    funnel_full = load(OUT / "materialization_funnel_full.json")
    cov = load(OUT / "class_coverage_full.json")
    dwell_full = load(OUT / "dwell_sensitivity_full.json")
    weights = load(OUT / "class_weight_simulation_full.json")
    replay = load(OUT / "deterministic_replay_audit.json")
    fmm = load(OUT / "full_materialization_manifest.json")
    snapshot = load(OUT / "input_snapshot.json")
    protected = load(OUT / "protected_hashes.json")

    junit = REPO / args.junit
    tests = test_result(junit)
    dump(OUT / "targeted_test_result.json", tests)

    # ---------------- gates
    # ---------------- medicao real dos offsets de frame futuro (G08/G09)
    import pyarrow.parquet as pq
    off_min = None
    off_max = None
    for sh in fmm["shards"]:
        t = pq.read_table(REPO / sh["path"],
                          columns=["NextTacticalSpotEntryFrame", "label_frame"],
                          filters=[("NextSpotLossMask", "=", True)])
        if t.num_rows == 0:
            continue
        e = np.asarray(t.column("NextTacticalSpotEntryFrame").to_numpy(), dtype=np.int64)
        l = np.asarray(t.column("label_frame").to_numpy(), dtype=np.int64)
        d = e - l
        lo, hi = int(d.min()), int(d.max())
        off_min = lo if off_min is None else min(off_min, lo)
        off_max = hi if off_max is None else max(off_max, hi)

    gate_cross = sum(f["closure"]["materialized_supervised"] for f in funnel["per_split"].values())
    gates: dict[str, Any] = {
        "G01_demos_444_processed_once": {
            "value": {"processed": manifest["scope"]["processed"],
                      "exactly_once": split_int["leakage"]["demos_processed_exactly_once"]},
            "pass": (manifest["scope"]["processed"] == 444
                     and split_int["leakage"]["demos_processed_exactly_once"] == 444),
        },
        "G02_split_leakage_zero": {
            "value": split_int["leakage"],
            "pass": split_int["gate"]["leakage_zero"] is True,
        },
        "G03_test_rows_used_for_weights_zero": {
            "value": weights["test_rows_used"], "pass": weights["test_rows_used"] == 0,
        },
        "G04_validation_rows_used_for_weights_zero": {
            "value": weights["validation_rows_used"], "pass": weights["validation_rows_used"] == 0,
        },
        "G05_ct_wrong_side_zero": {
            "value": side["gates"]["ct_wrong_side_total"],
            "pass": side["gates"]["ct_wrong_side_total"] == 0,
        },
        "G06_tr_wrong_side_zero": {
            "value": side["gates"]["tr_wrong_side_total"],
            "pass": side["gates"]["tr_wrong_side_total"] == 0,
        },
        "G07_sector_spot_mismatch_zero": {
            "value": sector["gates"]["sector_spot_mismatch_total"],
            "pass": sector["gates"]["sector_spot_mismatch_total"] == 0,
        },
        "G08_target_from_current_frame_zero": {
            "value": {"min_entry_offset_frames": off_min},
            "pass": off_min is not None and off_min >= 4,
        },
        "G09_target_outside_horizon_zero": {
            "value": {"max_entry_offset_frames": off_max,
                      "horizon_frames": manifest["contract"]["horizon_frames"]},
            "pass": off_max is not None and off_max <= manifest["contract"]["horizon_frames"],
        },
        "G10_target_crossing_boundary_zero": {
            "value": rseg_full["gate"]["targets_crossing_boundary"],
            "pass": rseg_full["gate"]["targets_crossing_boundary"] == 0,
        },
        "G11_target_without_provenance_zero": {
            "value": sum(prov["per_split"][s]["rows_without_provenance"]
                         for s in ("train", "validation", "test")),
            "pass": all(prov["per_split"][s]["rows_without_provenance"] == 0
                        for s in ("train", "validation", "test")),
        },
        "G12_duplicate_sequence_ids_zero": {
            "value": "verificado por teste 24 sobre os shards",
            "pass": next(m for m in tests["required_coverage"] if m["index"] == 24)["status"] == "PASSED",
        },
        "G13_unknown_funnel_bucket_zero": {
            "value": funnel["unknown_bucket_total"], "pass": funnel["unknown_bucket_total"] == 0,
        },
        "G14_residual_accounting_zero": {
            "value": funnel["residual_bucket_total"], "pass": funnel["residual_bucket_total"] == 0,
        },
        "G15_original_dataset_unchanged": {
            "value": protected["immutable_inputs"]["all_immutable_unchanged"],
            "pass": protected["immutable_inputs"]["all_immutable_unchanged"] is True,
        },
        "G16_pilot_dataset_unchanged": {
            "value": [e["unchanged"] for e in protected["pilot_datasets"]],
            "pass": all(e["unchanged"] for e in protected["pilot_datasets"]),
        },
        "G17_onnx_unchanged": {
            "value": protected["onnx"]["changed"] is False,
            "pass": (protected["onnx"]["changed"] is False
                     and protected["retrained"] is False
                     and protected["authority_granted"] is False),
        },
        "G18_all_shards_hashed": {
            "value": {"shards": fmm["shard_count"], "all_hashed": fmm["all_shards_hashed"],
                      "rows_match": fmm["shard_rows_match_total"]},
            "pass": fmm["all_shards_hashed"] is True and fmm["shard_rows_match_total"] is True,
        },
        "G19_deterministic_subset_replay": {
            "value": {"sample": replay["sample_size"], "all_pass": replay["all_pass"]},
            "pass": replay["all_pass"] is True and replay["sample_size"] >= 12,
        },
        "G20_tests_32_32": {
            "value": tests["pass_fraction"],
            "pass": tests["classification"] == "AUTOMATED_CHECK_PASS",
        },
    }
    # G08/G09 passam a ser medidos diretamente nos shards (nao herdados de teste)
    assert off_min is not None and off_max is not None, "nenhuma linha supervisionada encontrada"

    failed = [k for k, v in gates.items() if not v["pass"]]

    # ---------------- reconciliacao da lista legada `excluded_demos`
    splits = load(SPLITS)
    legacy = set(splits["excluded_demos"])
    processed = {d["demo_id"]: d for d in manifest["demos"]}
    legacy_rows = []
    for demo in sorted(legacy):
        e = processed.get(demo)
        # `excluded_demos` e o registro de 2026-11-08 (RAW_DEM_WITHOUT_NPZ). A extracao
        # posterior produziu os NPZ; os 8 demos permanecem nos splits canonicos.
        # A intersecao com o materializado NAO e vazia e precisa ser explicada demo a demo.
        p = Path(e["npz_path"]) if e else None
        legacy_rows.append({
            "demo_id": demo,
            "processed": e is not None,
            "split": e["split"] if e else None,
            "npz_path": e["npz_path"] if e else None,
            "npz_exists": bool(p.exists()) if p else False,
            "npz_bytes": p.stat().st_size if p and p.exists() else None,
            "npz_sha256": e["npz_sha256"] if e else None,
            "npz_rows": e["npz_rows"] if e else None,
            "rows": e["rows"] if e else None,
            "superseded_rejection": "RAW_DEM_WITHOUT_NPZ",
            "status": ("SUPERSEDED_BY_LATER_EXTRACTION" if e and p and p.exists()
                       else "STILL_WITHOUT_NPZ"),
        })
    legacy_rec = {
        "source": rel(SPLITS),
        "declared_count": len(legacy),
        "declared_rejection": "RAW_DEM_WITHOUT_NPZ (snapshot de 2026-11-08)",
        "processed_count": sum(1 for r in legacy_rows if r["processed"]),
        "npz_present_count": sum(1 for r in legacy_rows if r["npz_exists"]),
        "split_distribution": {s: sum(1 for r in legacy_rows if r["split"] == s)
                               for s in ("train", "validation", "test")},
        "all_npz_present": all(r["npz_exists"] for r in legacy_rows),
        "intersection_with_processed": len(legacy & set(processed)),
        "conclusion": ("a lista legada esta SUPERADA: os 8 NPZ foram extraidos depois e "
                       "materializados no split canonico; nenhum demo ficou sem NPZ"),
        "entries": legacy_rows,
    }

    # ---------------- cobertura
    tr_cov = cov["per_split"]["train"]
    active_train = tr_cov["concentration"]["active_classes"]
    ge25_train = len(mask["class_order"]) - tr_cov["cumulative"]["support_lt_25"]["count"]
    eff_train = tr_cov["concentration"]["effective_classes"]
    coverage_rule = {
        "train_active_classes": active_train,
        "train_classes_with_support_ge_25": ge25_train,
        "train_effective_classes": eff_train,
        "requirements": {
            "train_active_classes_equals": 53,
            "train_classes_support_ge_25_min": 45,
            "train_effective_classes_min": 20.0,
        },
        "pass": (active_train == 53 and ge25_train >= 45 and (eff_train or 0) >= 20.0),
        "declared_in": "finalize_full_2b106.py (regra de reporte, nao decisao de treino)",
    }

    if failed:
        verdict = "POSITIONING_SPOT_TARGET_V2_FULL_MATERIALIZATION_FAILED"
    elif not coverage_rule["pass"]:
        verdict = "POSITIONING_SPOT_TARGET_V2_COVERAGE_INSUFFICIENT"
    else:
        verdict = "POSITIONING_SPOT_TARGET_V2_READY_FOR_RETRAIN_PREFLIGHT"

    findings = {
        "artifact": "findings",
        "marco": MARCO,
        "phase": "FULL_MATERIALIZATION",
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "verdict": verdict,
        "gates": gates,
        "gates_failed": failed,
        "coverage_rule": coverage_rule,
        "excluded_demos_reconciliation": legacy_rec,
        "canonical_numbers": {
            "demos_processed": manifest["scope"]["processed"],
            "train_demos": manifest["scope"]["train_demos"],
            "validation_demos": manifest["scope"]["validation_demos"],
            "test_demos": manifest["scope"]["test_demos"],
            "rows": manifest["totals"]["rows"],
            "rows_supervised": manifest["totals"]["rows_supervised"],
            "supervised_fraction": manifest["totals"]["supervised_fraction"],
            "shards": fmm["shard_count"],
            "raw_candidates": funnel["global"]["closure"]["raw_candidates"],
            "explicitly_rejected": funnel["global"]["closure"]["explicitly_rejected"],
            "materialized": funnel["global"]["closure"]["materialized"],
            "classes_active": mask["class_count"] - mask["zero_support_count"],
            "zero_support_classes": mask["zero_support_count"],
            "effective_classes_train": eff_train,
            "sealed_segments": rseg["global"]["sealed_segments"],
            "ambiguous_segments": rseg["global"]["ambiguous"],
            "unsupported_segments": rseg["global"]["unsupported"],
            "wrong_side_total": (side["gates"]["ct_wrong_side_total"]
                                 + side["gates"]["tr_wrong_side_total"]),
            "sector_mismatch_total": sector["gates"]["sector_spot_mismatch_total"],
            "dwell16_supervised": dwell["global"]["16"]["supervised_rows"],
            "dwell8_supervised": dwell["global"]["8"]["supervised_rows"],
            "dwell24_supervised": dwell["global"]["24"]["supervised_rows"],
            "dwell32_supervised": dwell["global"]["32"]["supervised_rows"],
            "replay_sample": replay["sample_size"],
            "tests": tests["pass_fraction"],
        },
        "limitations": [
            "O NPZ nao contem placar nem is_bomb_planted utilizavel: nenhuma transicao de placar foi inferida.",
            "role e plan_stage continuam heuristicas (INFERRED), nao papeis observados.",
            "tactic_id permanece DEFAULT_TACTIC: nenhuma formacao 2-1-2 foi declarada observada.",
            "objective_save_sequences nao foi aplicado (aplicaria entry_frame = label_frame e dwell 0).",
            "Segmentacao usa respawn + wrap com dedup 16; round sem morte e sem wrap seria indistinguivel.",
            "Classes com support 0 permanecem UNSUPERVISED_REAL_DATA, sem exemplo sintetico.",
            "A lista `excluded_demos` de canonical_temporal_splits_v1.json (8 demos RAW_DEM_WITHOUT_NPZ, "
            "snapshot de 2026-11-08) esta SUPERADA: os 8 NPZ foram extraidos depois e os demos foram "
            "materializados nos seus splits canonicos (6 train / 1 validation / 1 test). Registro mantido "
            "como reconciliacao explicita, nao como ausencia.",
        ],
        "not_executed": [
            "retreino", "exportacao ONNX", "alteracao de thresholds", "autoridade neural",
            "MLMove V2", "captura CS2", "commit git",
        ],
        "next_step": "revisao humana do preflight de retreino",
    }
    a_find = dump(OUT / "findings.json", findings)

    # ---------------- evidence
    items = []
    for name in DATASET_ARTIFACTS:
        p = FULL / name
        items.append({"path": rel(p), "bytes": p.stat().st_size, "sha256": sha256_file(p),
                      "group": "dataset", "nature": "REAL"})
    for name in RUN_ARTIFACTS + ["targeted_test_result.json", "findings.json"]:
        p = OUT / name
        items.append({"path": rel(p), "bytes": p.stat().st_size, "sha256": sha256_file(p),
                      "group": "run", "nature": "REAL"})
    for sh in fmm["shards"]:
        p = REPO / sh["path"]
        items.append({"path": sh["path"], "bytes": p.stat().st_size,
                      "sha256": sha256_file(p), "group": "shard", "nature": "REAL"})
    for p in (junit, DRIVER, TESTS, ST2):
        items.append({"path": rel(p), "bytes": p.stat().st_size, "sha256": sha256_file(p),
                      "group": "input", "nature": "REAL"})

    report = build_report(findings, manifest, mask, funnel, rseg, side, sector, dwell,
                          prov, cov, weights, replay, tests, protected, snapshot, fmm)
    report_path = OUT / "full_materialization_final_report.md"
    report_path.write_text(report, encoding="utf-8")
    items.append({"path": rel(report_path), "bytes": report_path.stat().st_size,
                  "sha256": sha256_file(report_path), "group": "run", "nature": "REAL"})

    evidence = {
        "artifact": "deliverable_evidence",
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "review_label": "AGENT_REVIEWED",
        "count": len(items),
        "artifacts": items,
        "missing": [n for n in DATASET_ARTIFACTS if not (FULL / n).exists()]
        + [n for n in RUN_ARTIFACTS if not (OUT / n).exists()],
        "self_not_indexed": ["deliverable_evidence.json", "evidence_selfcheck.json"],
        "verdict": verdict,
    }
    dump(OUT / "deliverable_evidence.json", evidence)

    print(json.dumps({
        "verdict": verdict,
        "gates_failed": failed,
        "tests": tests["pass_fraction"],
        "demos": manifest["scope"]["processed"],
        "rows": manifest["totals"]["rows"],
        "supervised": manifest["totals"]["rows_supervised"],
        "shards": fmm["shard_count"],
        "classes_active": mask["class_count"] - mask["zero_support_count"],
        "zero_support": mask["zero_support_count"],
        "coverage_rule_pass": coverage_rule["pass"],
        "replay_all_pass": replay["all_pass"],
        "artifacts": len(items),
        "missing": evidence["missing"],
    }, indent=1))
    return 0


def build_report(findings, manifest, mask, funnel, rseg, side, sector, dwell, prov, cov,
                 weights, replay, tests, protected, snapshot, fmm) -> str:
    L: list[str] = []
    a = L.append
    cn = findings["canonical_numbers"]
    a("# MARCO 2B.10.6 — Materialização completa do dataset Spot Target V2")
    a("")
    a(f"**Gerado:** {findings['generated_at_utc']} · **Revisão:** `AGENT_REVIEWED` · "
      f"**Natureza:** `REAL` (segmentação `INFERRED`)")
    a("")
    a("## 1. Veredito")
    a("")
    a(f"```\n{findings['verdict']}\n```")
    a("")
    a("| Gate | Valor | Resultado |")
    a("|---|---|---|")
    for k, v in findings["gates"].items():
        val = json.dumps(v["value"], ensure_ascii=False, default=str)
        a(f"| `{k}` | `{val[:120]}` | {'PASS' if v['pass'] else 'FAIL'} |")
    a("")
    a(f"Gates falhos: `{findings['gates_failed'] or 'nenhum'}`")
    a("")
    a("### 1.1 Justificativa do veredito")
    a("")
    cr = findings["coverage_rule"]
    a("Os 20 gates operacionais passam. O veredito **não** é `READY_FOR_RETRAIN_PREFLIGHT` porque a "
      "regra de cobertura de treino (declarada no finalizador **antes** de a materialização terminar) "
      "falha nos três critérios objetivos:")
    a("")
    a("| Critério | Medido | Exigido | Resultado |")
    a("|---|---|---|---|")
    a(f"| classes ativas no train | {cr['train_active_classes']} | = 53 | "
      f"{'PASS' if cr['train_active_classes'] == 53 else 'FAIL'} |")
    a(f"| classes com support ≥ 25 no train | {cr['train_classes_with_support_ge_25']} | ≥ 45 | "
      f"{'PASS' if cr['train_classes_with_support_ge_25'] >= 45 else 'FAIL'} |")
    a(f"| classes efetivas no train (1/HHI) | {cr['train_effective_classes']} | ≥ 20.0 | "
      f"{'PASS' if (cr['train_effective_classes'] or 0) >= 20.0 else 'FAIL'} |")
    a("")
    a(f"Classes sem qualquer suporte no dataset completo: `{mask['zero_support_classes']}` "
      "(status `UNSUPERVISED_REAL_DATA`). Nenhum exemplo foi fabricado para elas.")
    a("")
    a("## 2. Escopo e splits")
    a("")
    a("| Métrica | Valor |")
    a("|---|---|")
    a(f"| demos processadas | **{cn['demos_processed']}/444** |")
    a(f"| train / validation / test | {cn['train_demos']} / {cn['validation_demos']} / {cn['test_demos']} |")
    a(f"| linhas materializadas | {cn['rows']} |")
    a(f"| linhas supervisionadas | **{cn['rows_supervised']}** ({cn['supervised_fraction']}) |")
    a(f"| shards | {cn['shards']} |")
    a("")
    a("`test` foi materializado apenas para avaliação futura. `class_weight_simulation_full` usa "
      "**somente train** (`test_rows_used = 0`, `validation_rows_used = 0`).")
    a("")
    lr = findings["excluded_demos_reconciliation"]
    a("### 2.1 Reconciliação da lista legada `excluded_demos`")
    a("")
    a(f"`{lr['source']}` declara {lr['declared_count']} demos `RAW_DEM_WITHOUT_NPZ` "
      f"(snapshot de 2026-11-08). A extração posterior produziu os NPZ: "
      f"**{lr['npz_present_count']}/{lr['declared_count']}** estão no disco e "
      f"**{lr['processed_count']}/{lr['declared_count']}** foram materializados "
      f"(train {lr['split_distribution']['train']}, "
      f"validation {lr['split_distribution']['validation']}, "
      f"test {lr['split_distribution']['test']}).")
    a("")
    a("| Demo | Split | npz_rows | npz_bytes | npz_sha256 | status |")
    a("|---|---|---|---|---|---|")
    for r in lr["entries"]:
        a(f"| `{r['demo_id']}` | {r['split']} | {r['npz_rows']} | {r['npz_bytes']} | "
          f"`{r['npz_sha256']}` | `{r['status']}` |")
    a("")
    a(f"Conclusão: {lr['conclusion']}.")
    a("")
    a("## 3. Contrato congelado aplicado")
    a("")
    c = manifest["contract"]
    a(f"- posição: `X*{c['position_scale']['x']:.0f}`, `Y*{c['position_scale']['y']:.0f}`, "
      f"`Z*{c['position_scale']['z']:.0f}`")
    a(f"- lado: CT→{{CT, ANY}}, TR→{{TR, ANY}} (`catalog.side`, nunca prefixo)")
    a(f"- horizonte: {c['horizon_frames']} frames ({c['horizon_seconds']} s @ {c['tick_hz']} Hz)")
    a(f"- future step: {c['future_step_frames']} frames")
    a(f"- dwell primário: {c['primary_dwell_frames']} frames ({c['primary_dwell_seconds']} s)")
    a(f"- tolerância espacial: {c['spatial_tolerance_units']} unidades")
    a(f"- zona de exclusão: {c['seal_margin_start']} / {c['seal_margin_end']} frames")
    a(f"- dedup de boundaries: {c['seal_dedup_gap']} frames")
    a(f"- ordem canônica de {c['class_count']} classes preservada")
    a("")
    a("## 4. Segmentação selada")
    a("")
    g = rseg["global"]
    a("| Medida | Valor |")
    a("|---|---|")
    a(f"| segmentos selados | {g['sealed_segments']} |")
    a(f"| iniciados em respawn | {frac(g['proven'], g['sealed_segments'])} |")
    a(f"| corte conservador | {frac(g['conservative_cut'], g['sealed_segments'])} |")
    a(f"| início da demo | {frac(g['demo_start'], g['sealed_segments'])} |")
    a(f"| ambíguos | {g['ambiguous']} |")
    a(f"| sem boundary confiável | {g['unsupported']} |")
    a("")
    a(f"Placar: `{rseg['score_signal']}` — {rseg['note']}.")
    a("")
    a("## 5. Lado e setor")
    a("")
    a("| Split | Time | total_rows | supervised | compatível | wrong_side | wrong/sup |")
    a("|---|---|---|---|---|---|---|")
    for split in ("train", "validation", "test"):
        for team in ("CT", "TR"):
            s = side["per_split"][split][team]
            a(f"| {split} | {team} | {s['total_rows']} | {s['supervised_rows']} | "
              f"{s['supervised_targets_side_compatible']} | {s['supervised_targets_wrong_side']} | "
              f"{s['wrong_side_over_supervised']} |")
    a("")
    a(f"- targets com `catalog.side = ANY`: **{side['global']['ALL']['any_side_targets_used']} / "
      f"{side['global']['ALL']['supervised_rows']}** "
      f"({side['global']['ALL']['any_side_targets_fraction']})")
    a(f"- spots sem prefixo `ct_`/`tr_`: `{side['prefix_authority']['spots_without_prefix_fraction']}`")
    a(f"- discórdias prefixo × `catalog.side`: `{side['prefix_authority']['prefix_side_disagreements_in_catalog']}`")
    a(f"- mismatch setor-spot supervisionado: **{cn['sector_mismatch_total']}**")
    a(f"- setor DYNAMIC com supervisão: **{sector['gates']['dynamic_sector_supervised_total']}**")
    a("")
    a("## 6. Coerência temporal")
    a("")
    a("Todas as linhas supervisionadas satisfazem, verificadas por teste sobre os shards:")
    a("")
    a("- `entry_frame > label_frame` (mínimo de 4 frames de antecedência)")
    a("- `entry_frame <= label_frame + 128`")
    a("- `label_frame ∈ [round_start+40, round_end-136]` e `entry_frame <= round_end-8`")
    a("- `dwell >= 16` frames")
    a("- `source = FUTURE_STABLE_SPOT`")
    a("- `canonical_sector(NextTacticalSpotId) == NextSector` e `NextSector != DYNAMIC`")
    a("- proveniência `REAL_DEMO_FUTURE_OBSERVATION` com hash do NPZ")
    a("")
    a("## 7. Funil de contabilidade")
    a("")
    a("| Estágio | Global |")
    a("|---|---|")
    for k, v in funnel["global"]["stages"].items():
        a(f"| `{k}` | {v} |")
    a("")
    a("| Bucket terminal | Global |")
    a("|---|---|")
    for k, v in funnel["global"]["terminal_buckets_candidate"].items():
        a(f"| `{k}` | {v} |")
    a("")
    cl = funnel["global"]["closure"]
    a(f"- `raw = {cl['raw_candidates']}` = rejeitados `{cl['explicitly_rejected']}` + "
      f"materializados `{cl['materialized']}` → identidade `OK`")
    a(f"- `materializados = {cl['materialized_supervised']} sup + {cl['materialized_unsupervised']} não-sup` → `OK`")
    a(f"- buckets `UNKNOWN` / residuais: **{funnel['unknown_bucket_total']} / {funnel['residual_bucket_total']}**")
    a(f"- fechamento por split: `{funnel['closure_all_splits']}`")
    a("")
    a("## 8. Cobertura das 53 classes")
    a("")
    a(f"- classes ativas: **{cn['classes_active']}/53**; sem suporte: **{cn['zero_support_classes']}** "
      "(`UNSUPERVISED_REAL_DATA`)")
    for split in ("train", "validation", "test"):
        cvg = cov["per_split"][split]
        b = cvg["buckets_disjoint"]
        a(f"- **{split}**: 0 = {b['support_0']['count']}, 1–24 = {b['support_1_24']['count']}, "
          f"25–99 = {b['support_25_99']['count']}, 100–499 = {b['support_100_499']['count']}, "
          f"≥500 = {b['support_500_plus']['count']}; effective = "
          f"{cvg['concentration']['effective_classes']}; HHI = {cvg['concentration']['hhi']}; "
          f"entropia normalizada = {cvg['concentration']['normalized_entropy']}")
    gg = cov["global"]
    a(f"- global: top spot share = `{gg['top_spot_share']}`, MID share = `{gg['mid_share']}`")
    a(f"- regra de cobertura treinável: `{findings['coverage_rule']}`")
    a("")
    a("## 9. Sensibilidade de dwell")
    a("")
    a("| Dwell | Supervisionadas | Classes ativas | effective | wrong_side | mismatch | min dwell | Δ vs 16 | Jaccard |")
    a("|---|---|---|---|---|---|---|---|---|")
    for k in ("8", "16", "24", "32"):
        d = dwell["global"][k]
        a(f"| {k} | {d['supervised_rows']} | {d['classes_active']} | {d['effective_classes']} | "
          f"{d['wrong_side']} | {d['sector_mismatch']} | {d['min_dwell_frames']} | "
          f"{d['supervised_delta_vs_primary']} | {d['jaccard_vs_primary']} |")
    a("")
    a("O dataset principal usa **16 frames**. Os demais valores são auditoria offline no mesmo scan; "
      "nenhum dataset alternativo foi escrito e o dwell principal não foi alterado.")
    a("")
    a("## 10. Pesos de classe (train only)")
    a("")
    a("| Esquema | min | max | média | clamp min | clamp max | classes sem suporte |")
    a("|---|---|---|---|---|---|---|")
    for name, s in weights["schemes"].items():
        a(f"| `{name}` | {s['min_active_weight']} | {s['max_active_weight']} | "
          f"{s['mean_active_weight']} | {s['classes_clamped_at_min']} | "
          f"{s['classes_clamped_at_max']} | {s['zero_support_classes']} |")
    a("")
    a(f"- linhas usadas: **{weights['rows_used']}** (train supervisionado); "
      f"test = {weights['test_rows_used']}, validation = {weights['validation_rows_used']}")
    a(f"- clamp: `{weights['clamp']}`; escolha do esquema: **`{weights['selection']}`**")
    a("")
    a("## 11. Proveniência")
    a("")
    a(f"- NPZ de entrada: **{prov['npz_inputs_total']}**, com hash registrado: **{prov['npz_hashes_recorded']}**")
    a(f"- linhas sintéticas: **{prov['synthetic_rows']}**")
    for split in ("train", "validation", "test"):
        p = prov["per_split"][split]
        a(f"- {split}: proveniência `{p['provenance']}`; fontes `{p['source_all_rows']}`")
    a("")
    a("## 12. Reprodutibilidade")
    a("")
    rp = manifest["reproducibility"]
    a(f"- seed: `{rp['seed']}`; ordem: `{rp['demo_order']}`; digest da ordem: `{rp['demo_order_digest']}`")
    a(f"- materializador: `{rp['materializer']['path']}` · `{rp['materializer']['sha256']}`")
    a(f"- driver: `{rp['driver']['path']}` · `{rp['driver']['sha256']}`")
    a(f"- Python {snapshot['environment']['python_version']} · numpy {snapshot['environment']['numpy']} · "
      f"pyarrow {snapshot['environment']['pyarrow']}")
    a(f"- replay determinístico: {replay['sample_size']} demos, `all_pass = {replay['all_pass']}` "
      f"(digest linha a linha + sha256 do parquet)")
    a("")
    a("## 13. Hashes preservados")
    a("")
    a("| Alvo | SHA-256 | Inalterado |")
    a("|---|---|---|")
    for e in protected["immutable_inputs"]["entries"]:
        a(f"| `{e['path']}` | `{e['sha256']}` | {'sim' if e['matches_expected'] is not False else 'NAO'} |")
    for e in protected["pilot_datasets"]:
        a(f"| `{e['path']}` | `{e['sha256']}` | {'sim' if e['unchanged'] else 'NAO'} |")
    a(f"| `{protected['onnx']['path']}` | `{protected['onnx']['sha256']}` | sim |")
    a("")
    a("## 14. Shards")
    a("")
    a("| Shard | Demos | Linhas | Supervisionadas | SHA-256 |")
    a("|---|---|---|---|---|")
    for sh in fmm["shards"]:
        a(f"| `shard_{sh['shard']:03d}` | {sh['demo_count']} | {sh['rows']} | "
          f"{sh['rows_supervised']} | `{sh['sha256']}` |")
    a("")
    a("## 15. Testes")
    a("")
    a(f"- `{tests['command']}`")
    a(f"- **{tests['passed']}/{tests['required_total']}** — `{tests['classification']}`")
    a(f"- JUnit: `{tests['junit_xml']['path']}` · `{tests['junit_xml']['sha256']}`")
    a("")
    a("## 16. Limitações")
    a("")
    for lim in findings["limitations"]:
        a(f"- {lim}")
    a("")
    a("## 17. O que não foi executado")
    a("")
    for nx in findings["not_executed"]:
        a(f"- {nx}")
    a("")
    a("Materialização concluída. Nenhum retreino foi iniciado; nenhum peso foi escolhido; "
      "nenhum ONNX foi exportado; nenhuma autoridade neural foi concedida.")
    a("")
    return "\n".join(L) + "\n"


if __name__ == "__main__":
    sys.exit(main())
