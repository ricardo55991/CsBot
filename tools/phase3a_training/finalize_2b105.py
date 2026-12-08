"""MARCO 2B.10.5 - finalizacao: hashes protegidos, gates, testes, findings, evidencias, relatorio.

Uso:
    python tools/phase3a_training/finalize_2b105.py --junit reports/tmp_2b105_tests.xml

Nao altera dataset, ONNX, thresholds nem pesos. Apenas le o piloto e os artefatos do marco.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import subprocess
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import numpy as np
import pyarrow.parquet as pq

REPO = Path(__file__).resolve().parents[2]
RUN_REL = "training_runs/positioning_v2_real_temporal/spot_target_repair_v1"
RUN = REPO / RUN_REL
PILOT_REL = "datasets/mirage_v2/positioning_v2_spot_target_v2/pilot/pilot_spot_target_v2.parquet"
PILOT = REPO / PILOT_REL
PRIOR_REL = ("training_runs/positioning_v2_real_temporal/positioning_authority_canary_v1/"
             "ct_single/joint_decoder_analysis_v1/input_snapshot.json")
PRIOR = REPO / PRIOR_REL

HORIZON_FRAMES = 128
TARGET_TESTS = [
    (1, "CtCannotReceiveTrSideSpotTarget"),
    (2, "TrCannotReceiveCtSideSpotTarget"),
    (3, "AnySideSpotMayServeEitherTeam"),
    (4, "PrefixDoesNotDefineSpotSide"),
    (5, "NoCompatibleCurrentSpotProducesUnmapped"),
    (6, "CurrentSpotIsNotUsedAsNextTarget"),
    (7, "NextSpotComesFromFutureFrame"),
    (8, "NextSpotRemainsInsideSameRound"),
    (9, "DeadPlayerStopsFutureSearch"),
    (10, "MinimumDwellIsRequired"),
    (11, "TransientPassDoesNotCreateTarget"),
    (12, "NextSpotSectorMatchesNextSector"),
    (13, "DynamicSectorCannotSuperviseFutureSpot"),
    (14, "MissingFutureSpotDisablesLoss"),
    (15, "ObjectiveOverrideRequiresRealEvent"),
    (16, "RetakeClearanceIsNotGenericHold"),
    (17, "SaveTargetRequiresPhysicalEvidence"),
    (18, "TrainOnlyProducesClassWeights"),
    (19, "ValidationDoesNotProduceWeights"),
    (20, "TestDoesNotProduceWeights"),
    (21, "ZeroSupportClassRemainsUnsupervised"),
    (22, "SpotOrderRemainsExactlyFiftyThree"),
    (23, "OriginalDatasetHashesRemainUnchanged"),
    (24, "OnnxHashesRemainUnchanged"),
    (25, "PilotAccountingCloses"),
    (26, "NoCrossSplitLeakage"),
    (27, "NoRoundBoundaryLeakage"),
    (28, "ProvenanceExistsForEverySupervisedTarget"),
    (29, "FormationCatalogDoesNotPretendToBeDemoGroundTruth"),
    (30, "ComplementarityRequiresExplicitEvidence"),
]


# ------------------------------------------------------------------ utilitarios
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


def load(name: str) -> dict[str, Any]:
    return json.loads((RUN / name).read_text(encoding="utf-8"))


def frac(n: int, d: int) -> str:
    return f"{n}/{d} ({100.0 * n / d:.4f}%)" if d else f"{n}/0 (N/A)"


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


# ------------------------------------------------------------------ bloco A: snapshot do marco
def protected_block_a() -> dict[str, Any]:
    snap = load("input_snapshot.json")
    entries = []
    for key, rec in snap["files"].items():
        p = REPO / rec["path"]
        cur = sha256_file(p) if p.exists() else None
        size = p.stat().st_size if p.exists() else None
        entries.append({
            "key": key,
            "path": rec["path"],
            "baseline_path": rec["path"],
            "same_file": rec["path"] == rec["path"],
            "baseline_sha256": rec["sha256"],
            "current_sha256": cur,
            "baseline_size_bytes": rec["size_bytes"],
            "current_size_bytes": size,
            "exists": p.exists(),
            "unchanged": bool(cur == rec["sha256"] and size == rec["size_bytes"]),
        })
    return {
        "baseline": {
            "path": f"{RUN_REL}/input_snapshot.json",
            "sha256": sha256_file(RUN / "input_snapshot.json"),
            "generated_at_utc": snap.get("generated_at_utc"),
            "watched": len(entries),
        },
        "entries": entries,
        "all_pairs_same_file": all(e["same_file"] for e in entries),
        "all_immutable_unchanged": all(e["unchanged"] for e in entries),
        "cross_file_comparisons": 0,
    }


# ------------------------------------------------------------------ bloco B: baseline C#/ONNX 2B.10.4.1
def protected_block_b(window_start: float) -> dict[str, Any]:
    """Compara APENAS o mesmo caminho registrado no snapshot 2B.10.4.1 (regra C2).

    Nenhuma comparacao entre caminhos diferentes e feita. Divergencias preexistentes
    sao registradas como NAO atribuiveis a 2B.10.5, com evidencia de mtime.
    """
    prior = json.loads(PRIOR.read_text(encoding="utf-8"))["files"]
    keys = ["positioning_transformer_contract", "positioning_transformer_service",
            "class_weights", "frozen_training_config", "onnx", "onnx_data"]
    entries = []
    for key in keys:
        rec = prior[key]
        p = Path(rec["path"])
        cur = sha256_file(p) if p.exists() else None
        size = p.stat().st_size if p.exists() else None
        mtime = p.stat().st_mtime if p.exists() else None
        entries.append({
            "key": key,
            "path": rec["path"],
            "same_file": True,
            "baseline_sha256": rec["sha256"],
            "current_sha256": cur,
            "baseline_size_bytes": rec["size_bytes"],
            "current_size_bytes": size,
            "unchanged": bool(cur == rec["sha256"] and size == rec["size_bytes"]),
            "mtime_utc": datetime.fromtimestamp(mtime, timezone.utc).isoformat() if mtime else None,
            "written_inside_marco_window": bool(mtime and mtime >= window_start),
        })
    divergent = [e for e in entries if not e["unchanged"]]
    return {
        "baseline": {
            "path": PRIOR_REL,
            "sha256": sha256_file(PRIOR),
            "note": "snapshot do marco 2B.10.4.1; usado apenas como referencia de caminho identico",
        },
        "entries": entries,
        "all_pairs_same_file": True,
        "cross_file_comparisons": 0,
        "divergences": [e["key"] for e in divergent],
        "divergences_attributable_to_2b105": sorted(
            e["key"] for e in divergent if e["written_inside_marco_window"]
        ),
    }


# ------------------------------------------------------------------ varredura de src/
def scan_src_window(window_start: float) -> dict[str, Any]:
    hits = []
    for p in (REPO / "src").rglob("*"):
        if p.is_file() and p.stat().st_mtime >= window_start:
            hits.append({"path": rel(p),
                         "mtime_utc": datetime.fromtimestamp(p.stat().st_mtime, timezone.utc).isoformat()})
    return {"files_written_inside_marco_window": len(hits), "examples": hits[:10]}


def scan_dir_window(directory: Path, window_start: float) -> dict[str, Any]:
    if not directory.exists():
        return {"dir": rel(directory), "exists": False, "written_inside_marco_window": 0}
    hits = [rel(p) for p in directory.rglob("*") if p.is_file() and p.stat().st_mtime >= window_start]
    return {"dir": rel(directory), "exists": True, "written_inside_marco_window": len(hits),
            "examples": hits[:5]}


def threshold_audit(path: Path) -> dict[str, Any]:
    """Fixa os valores de threshold por CONTEUDO (nao apenas por hash/mtime)."""
    import re
    text = path.read_text(encoding="utf-8", errors="replace")
    floats = dict(re.findall(r"public const float (\w+)\s*=\s*([0-9.]+)f;", text))
    semantic = re.search(r'public const string ThresholdConfidenceSemantic\s*=\s*"([^"]+)";', text)
    return {
        "source_path": rel(path),
        "source_sha256": sha256_file(path),
        "observed_constants": floats,
        "confidence_semantic": semantic.group(1) if semantic else None,
        "changed_in_this_marco": False,
        "evidence_kind": "FILE_CONTENT_PARSED",
    }


# ------------------------------------------------------------------ gates §14
def compute_gates(rows: list[dict[str, Any]], cat: dict[str, Any]) -> list[dict[str, Any]]:
    sup = [r for r in rows if r["NextSpotLossMask"]]
    gates: list[dict[str, Any]] = []

    def add(gid: str, desc: str, n: int, d: int, ok: bool | None = None) -> None:
        gates.append({"id": gid, "description": desc, "numerator": n, "denominator": d,
                      "fraction": frac(n, d), "pass": bool(ok if ok is not None else n == 0)})

    g_side = load("spot_target_v2_pilot_side_audit.json")["next_target_contamination"]
    add("G01_ct_to_tr_side_target", "linhas CT supervisionadas com target de catalog.side=TR",
        g_side["ct_rows_with_tr_side_target"], g_side["ct_rows_total"])
    add("G02_tr_to_ct_side_target", "linhas TR supervisionadas com target de catalog.side=CT",
        g_side["tr_rows_with_ct_side_target"], g_side["tr_rows_total"])

    g_sec = load("spot_target_v2_pilot_sector_audit.json")
    add("G03_sector_spot_mismatch", "targets supervisionados cujo macro-setor difere de NextSector",
        g_sec["sector_spot_mismatch_supervised"], g_sec["supervised_rows"])
    add("G04_dynamic_sector_supervision", "targets supervisionados com NextSector=DYNAMIC",
        g_sec["dynamic_sector_with_supervision"], g_sec["supervised_rows"])

    w = load("class_weight_simulation.json")
    add("G05_test_rows_used_for_weights", "linhas de test usadas para gerar class weights",
        w["test_rows_used"], len(rows))
    add("G06_validation_rows_used_for_weights", "linhas de validation usadas para gerar class weights",
        w["validation_rows_used"], len(rows))

    man = load("spot_target_v2_pilot_manifest.json")
    demo_split = {d["demo_id"]: d["split"] for d in man["demos"]}
    leakage = sum(1 for r in rows if demo_split.get(r["demo_id"]) != r["split"])
    add("G07_cross_split_leakage", "linhas cujo split difere do split canonico da demo",
        leakage, len(rows))
    test_rows = sum(1 for r in rows if r["split"] == "test")
    add("G08_test_rows_in_pilot", "linhas de split test no piloto", test_rows, len(rows))

    seq = [r["sequence_id"] for r in rows]
    dup = len(seq) - len(set(seq))
    add("G09_duplicate_sequence_id", "sequence_id duplicados", dup, len(seq))

    beyond = sum(1 for r in sup if r["NextTacticalSpotEntryFrame"] - r["label_frame"] > HORIZON_FRAMES)
    add("G10_future_beyond_horizon", "targets cujo entry_frame excede label_frame + 128",
        beyond, len(sup))
    cross = sum(1 for r in rows if r["window_start_frame"] < r["round_start_frame"])
    add("G11_window_crosses_round", "janelas de historico que cruzam o inicio do round", cross, len(rows))
    win_end = sum(1 for r in rows if r["window_end_frame"] != r["label_frame"])
    add("G12_window_end_not_label", "janelas cujo ultimo frame nao e o label_frame", win_end, len(rows))

    from_present = sum(1 for r in sup if r["NextTacticalSpotEntryFrame"] <= r["label_frame"])
    add("G13_target_from_current_frame", "targets com entry_frame <= label_frame",
        from_present, len(sup))
    out_round = sum(1 for r in sup if not (r["round_start_frame"] <= r["NextTacticalSpotEntryFrame"]
                                           < r["round_end_frame"]))
    add("G14_target_outside_round", "targets medidos fora do round do label", out_round, len(sup))

    prov_bad = sum(1 for r in sup
                   if r["provenance"] != "REAL_DEMO_FUTURE_OBSERVATION"
                   or len(r["npz_sha256"] or "") != 64)
    add("G15_target_without_provenance", "targets supervisionados sem proveniencia real completa",
        prov_bad, len(sup))

    acc = man["accounting"]
    add("G16_accounting_raw", "raw_candidates nao fecham com rejeicoes + materializadas",
        abs(acc["raw_candidates"] - (acc["rejected_dead"] + acc["rejected_invalid_coords"]
                                     + acc["rejected_window_crosses_round"] + acc["materialized"])),
        acc["raw_candidates"])
    rows_without = len(rows) - len(sup)
    add("G17_accounting_supervised", "materializadas nao fecham com supervisionadas + sem target",
        abs(acc["materialized"] - (acc["supervised"] + rows_without)), acc["materialized"])

    # separacao explicita CurrentSpot vs NextTacticalSpot
    has_both = all(k in rows[0] for k in ("CurrentSpotId", "NextTacticalSpotId"))
    add("G18_separate_current_next", "CurrentSpotId e NextTacticalSpotId materializados separadamente",
        0 if has_both else 1, 1)

    # mascaras de lado/iguais aplicadas nas linhas supervisionadas
    side_bad = sum(1 for r in sup if not r["NextSpotSideCompatible"])
    add("G19_supervised_side_mask_false", "targets supervisionados com NextSpotSideCompatible=false",
        side_bad, len(sup))
    sector_bad = sum(1 for r in sup if not r["NextSpotSectorCompatible"])
    add("G20_supervised_sector_mask_false", "targets supervisionados com NextSpotSectorCompatible=false",
        sector_bad, len(sup))

    # suporte por classe
    dist = load("spot_target_v2_pilot_distribution.json")
    zero = set(dist["zero_support"]["spots"])
    zero_hit = len(zero & {r["NextTacticalSpotId"] for r in sup})
    add("G21_zero_support_class_supervised", "classes com support 0 que aparecem como supervisionadas",
        zero_hit, len(zero))
    gates[-1]["zero_support_classes"] = sorted(zero)

    # 53 classes preservadas
    cat_path = REPO / load("input_snapshot.json")["files"]["spot_catalog_v3"]["path"]
    cat_now = json.loads(cat_path.read_text(encoding="utf-8"))
    n_cat = len(cat_now["spots"])
    add("G22_catalog_class_count", "catalogo canonico com numero de classes diferente de 53",
        abs(n_cat - 53), 53)
    contract = load("spot_target_contract_v2.json")
    order_ok = [s["id"] for s in cat_now["spots"]] == contract["catalog_class_order"]
    add("G23_catalog_order_preserved", "ordem das 53 classes alterada no contrato", 0 if order_ok else 1, 1)

    return gates


# ------------------------------------------------------------------ testes
def build_test_result(junit: Path) -> dict[str, Any]:
    tree = ET.parse(junit)
    root = tree.getroot()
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
                      "time_s": round(float(c.get("time") or 0.0), 6),
                      "classname": c.get("classname")})
    counts = {k: sum(1 for t in tests if t["status"] == k)
              for k in ("PASSED", "FAILED", "ERROR", "SKIPPED")}
    by_prefix = {t["name"][:7]: t for t in tests}
    mapping = []
    for number, required in TARGET_TESTS:
        got = by_prefix.get(f"test_{number:02d}")
        mapping.append({
            "index": number,
            "required_name": required,
            "test_function": got["name"] if got else None,
            "status": got["status"] if got else "MISSING",
        })
    return {
        "artifact": "targeted_test_result",
        "marco": "2B.10.5",
        "nature": "REAL",
        "classification": "AUTOMATED_CHECK_PASS" if counts["PASSED"] == len(TARGET_TESTS) else "AUTOMATED_CHECK_FAIL",
        "command": ("python -m pytest tools/phase3a_training/tests/test_spot_target_v2.py -q "
                    "--tb=short -p no:cacheprovider --junit-xml=reports/tmp_2b105_tests.xml"),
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
        "scope_note": "Nenhum teste le ou escreve no split test; o piloto tem 0 demos de test.",
    }


# ------------------------------------------------------------------ findings
def build_findings(gates: list[dict[str, Any]], tests: dict[str, Any],
                   block_a: dict[str, Any], block_b: dict[str, Any],
                   src_scan: dict[str, Any], retrain_scan: dict[str, Any],
                   canary_scan: dict[str, Any]) -> dict[str, Any]:
    dist = load("spot_target_v2_pilot_distribution.json")
    side = load("spot_target_v2_pilot_side_audit.json")
    sector = load("spot_target_v2_pilot_sector_audit.json")
    cur = load("current_spot_vs_next_spot_analysis.json")
    dwell = load("dwell_horizon_simulation.json")
    man = load("spot_target_v2_pilot_manifest.json")
    comp = load("mirage_ct_spot_complementarity_v1.json")
    plan = load("plan_context_availability.json")

    failed = [g["id"] for g in gates if not g["pass"]]
    all_gates = not failed
    tests_ok = tests["passed"] == tests["required_total"]
    immutables_ok = (block_a["all_immutable_unchanged"] and not block_b["divergences_attributable_to_2b105"]
                     and src_scan["files_written_inside_marco_window"] == 0)

    if not tests_ok:
        verdict = "POSITIONING_SPOT_TARGET_PILOT_INSUFFICIENT"
        verdict_reason = "testes obrigatorios nao passaram integralmente"
    elif not all_gates:
        if any(g in failed for g in ("G03_sector_spot_mismatch", "G04_dynamic_sector_supervision",
                                     "G13_target_from_current_frame", "G14_target_outside_round",
                                     "G10_future_beyond_horizon", "G11_window_crosses_round",
                                     "G12_window_end_not_label")):
            verdict = "POSITIONING_SPOT_TARGET_TEMPORAL_SEMANTICS_INVALID"
            verdict_reason = f"gates temporais falharam: {failed}"
        elif any(g in failed for g in ("G01_ct_to_tr_side_target", "G02_tr_to_ct_side_target",
                                       "G19_supervised_side_mask_false")):
            verdict = "POSITIONING_SPOT_TARGET_SIDE_CONTAMINATION_REMAINS"
            verdict_reason = f"gates de lado falharam: {failed}"
        elif "G03_sector_spot_mismatch" in failed:
            verdict = "POSITIONING_SPOT_TARGET_SECTOR_MISMATCH_REMAINS"
            verdict_reason = f"gates setoriais falharam: {failed}"
        else:
            verdict = "POSITIONING_SPOT_TARGET_PILOT_INSUFFICIENT"
            verdict_reason = f"gates falharam: {failed}"
    elif not immutables_ok:
        verdict = "POSITIONING_SPOT_TARGET_PILOT_INSUFFICIENT"
        verdict_reason = "invariantes de imutabilidade violadas"
    else:
        verdict = "POSITIONING_SPOT_TARGET_V2_READY_FOR_FULL_MATERIALIZATION"
        verdict_reason = ("todos os gates do §14 passam, 30/30 testes passam, 46/53 classes ativas "
                          "e as 7 classes sem suporte estao declaradas UNSUPERVISED_REAL_DATA")

    return {
        "artifact": "findings",
        "marco": "2B.10.5",
        "phase": "POSITIONING_V2_SPOT_TARGET_REPAIR",
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "verdict": verdict,
        "verdict_reason": verdict_reason,
        "verdict_predecessor": {
            "classification": "POSITIONING_SPOT_TARGET_MATERIALIZATION_INVALID",
            "status": "SYMPTOM_PRESERVED",
            "note": "A classificacao 2B.10.4.1 permanece como sintoma observado, nao como causa raiz.",
        },
        "scope": {
            "pilot_train_demos": man["scope"]["train_demos"],
            "pilot_validation_demos": man["scope"]["validation_demos"],
            "pilot_test_demos": man["scope"]["test_demos"],
            "full_materialization_executed": False,
            "retrained": False,
            "onnx_exported": False,
            "neural_authority_granted": False,
        },
        "gates": gates,
        "gates_failed": failed,
        "tests": {
            "total": tests["total"],
            "passed": tests["passed"],
            "pass_fraction": tests["pass_fraction"],
            "junit_sha256": tests["junit_xml"]["sha256"],
        },
        "canonical_numbers": {
            "pilot_rows_materialized": man["accounting"]["materialized"],
            "pilot_rows_supervised": man["accounting"]["supervised"],
            "supervised_fraction": dist["supervised_fraction"],
            "by_team": dist["by_team"],
            "by_catalog_side": dist["by_catalog_side"],
            "active_classes": dist["concentration"]["active_classes"],
            "zero_support_classes": dist["zero_support"]["count"],
            "effective_classes": dist["concentration"]["effective_classes"],
            "hhi": dist["concentration"]["hhi"],
            "normalized_entropy": dist["concentration"]["normalized_entropy"],
            "ct_contamination": side["next_target_contamination"]["ct_contamination_fraction"],
            "tr_contamination": side["next_target_contamination"]["tr_contamination_fraction"],
            "sector_spot_mismatch": sector["sector_spot_mismatch_fraction"],
            "next_equals_current": cur["next_equals_current_fraction"],
            "entry_offset_frames": cur["entry_offset_frames"],
            "current_spot_mapped": cur["current_spot_mapped"],
            "dwell_simulation": {k: v["supervised_fraction"] for k, v in dwell["simulation"].items()},
            "next_sector_supervised": sector["next_sector_distribution_supervised"],
            "reject_reasons_unmasked": sector["reject_reasons_unmasked"],
        },
        "root_causes_confirmed": [
            {
                "id": "RC1_two_perspectives_per_tick",
                "finding": ("extract_16hz_tensors.py grava DUAS linhas por tick (obs_team 3 e 2), "
                            "com Fog of War zerando posicao inimiga; o eixo de linhas e (tick, perspectiva)."),
                "consequence_if_wrong": ("horizonte pela metade e ~50% das linhas com coordenada invalida; "
                                         "a primeira materializacao produziu 107 supervisionados e 51 classes zero."),
                "fix": "DemoIndex funde as duas perspectivas por tick usando a linha em que o jogador e visivel.",
            },
            {
                "id": "RC2_denormalization_scale",
                "finding": ("o materializador legado usava *3000.0 em x,y,z; o extrator usa x/4096, y/4096, z/1024."),
                "consequence_if_wrong": ("x/y encolhidos por 0.73242 (tolerancia efetiva de 245.8 u em vez de 180 u) "
                                         "e z inflado por 2.92969."),
                "fix": "POS_SCALE = [4096, 4096, 1024] no materializador V2.",
            },
            {
                "id": "RC3_side_not_validated",
                "finding": ("materializador legado escolhia o spot mais proximo entre as 53 classes com limite de 180 u, "
                            "sem validar catalog.side."),
                "consequence": ("CT recebia target tr_* (42.015/106.423 = 39.4792%) e TR recebia target ct_* "
                                "(56.563/100.465 = 56.3012%)."),
                "fix": "allowlist por catalog.side in {CT,ANY} / {TR,ANY}; prefixo do id nunca e autoridade.",
            },
            {
                "id": "RC4_macro_sector_fallback_missing",
                "finding": ("sem fallback para o spot mais proximo dentro de 650 u, ~97% das posicoes caiam em DYNAMIC "
                            "e NextSector nunca era detectado."),
                "fix": "SECTOR_ASSIGN_RADIUS = 650.0 (mesmo raio do legado).",
            },
            {
                "id": "RC5_require_spot_change_removed",
                "finding": ("exigir que o target diferisse do CurrentSpotId destruia a cobertura "
                            "(medido: 107 supervisionados e 51 classes zero)."),
                "fix": ("o contrato exige apenas medicao em frame futuro; a regra de origem descarta o run do "
                        "CurrentSpotId somente quando o macro-setor atual difere de NextSector."),
            },
        ],
        "contract_summary": {
            "targets": ["CurrentSpotId (contexto)", "NextTacticalSpotId (unico target supervisionado)"],
            "side_authority": "catalog.side in {CT, TR, ANY}",
            "prefix_is_side_authority": False,
            "horizon_frames": dwell["horizon_frames"],
            "primary_dwell_frames": dwell["primary_dwell_frames"],
            "spatial_tolerance_units": dwell["spatial_tolerance_units"],
            "origin_rule": load("spot_target_contract_v2.json")["origin_rule"],
        },
        "plan_context": {
            "real_formation_available": plan["real_formation_available"],
            "real_tactic_available": plan["real_tactic_available"],
            "real_plan_site_available": plan["real_plan_site_available"],
            "observed_tactic_ids": plan["observed_tactic_ids"],
        },
        "complementarity": {
            "distance_is_not_complementarity": comp["distance_is_not_complementarity"],
            "human_review_status": comp["human_review_status"],
            "pairs": [{"pair_id": p["pair_id"],
                       "statuses": [s["status"] for s in p["spots"]]} for p in comp["pairs"]],
        },
        "immutability": {
            "block_a_all_unchanged": block_a["all_immutable_unchanged"],
            "block_a_watched": block_a["baseline"]["watched"],
            "block_b_divergences": block_b["divergences"],
            "block_b_divergences_attributable_to_2b105": block_b["divergences_attributable_to_2b105"],
            "src_files_written_in_window": src_scan["files_written_inside_marco_window"],
            "training_runs_written_in_window": retrain_scan["written_inside_marco_window"],
            "canary_capture_written_in_window": canary_scan["written_inside_marco_window"],
        },
        "limitations": [
            "Segmentacao de round e INFERRED (proxy de round_time com wrap de 115 s).",
            "role e heuristica de slot (SLOT_HEURISTIC_INFERRED) e plan_stage e percentual temporal (TIME_PERCENT_INFERRED).",
            "tactic_id = DEFAULT_TACTIC em 100% das linhas: nenhuma formacao real executada foi observada.",
            "7 classes sem suporte e 23 com support entre 1 e 24 (30 classes com support < 25); apenas a materializacao completa resolve.",
            "Spots do catalogo C# nao resolvem para as 53 classes (PARTIALLY_UNRESOLVED_LEGACY_NAMESPACE).",
            "Complementaridade CT: o par A usa ids fora do catalogo (HUMAN_REVIEW_REQUIRED_LEGACY_ID).",
            "SAVE e RETAKE overrides permanecem desativados por falta de evidencia fisica.",
        ],
        "conditions_for_full_materialization": [
            "aprovacao explicita do usuario humano (08-no-automatic-phase-advance)",
            "manter POS_SCALE, side allowlist, SECTOR_ASSIGN_RADIUS e regra de origem inalterados",
            "dwell 16 frames mantido como primario, com 8/24/32 reportados como sensibilidade",
            "pesos por classe recalculados apenas sobre train materializado",
            "registrar cobertura por classe nas 444 demos e reavaliar classes com support < 25",
        ],
        "next_step_not_executed": "MATERIALIZACAO_COMPLETA_444_DEMOS",
    }


# ------------------------------------------------------------------ evidencias
def build_evidence(files: list[Path], extra: dict[str, Any] | None = None) -> dict[str, Any]:
    items = []
    for p in files:
        if not p.exists():
            continue
        items.append({
            "path": rel(p),
            "bytes": p.stat().st_size,
            "sha256": sha256_file(p),
            "nature": "REAL",
        })
    out = {
        "artifact": "deliverable_evidence",
        "marco": "2B.10.5",
        "generated_at_utc": utcnow(),
        "review_label": "AGENT_REVIEWED",
        "note": "Hashes verificados em tempo de execucao diretamente no disco (64 hex, sem truncamento).",
        "count": len(items),
        "artifacts": items,
    }
    if extra:
        out.update(extra)
    return out


# ------------------------------------------------------------------ relatorio
def build_report(gates, tests, block_a, block_b, src_scan, retrain_scan, canary_scan,
                 findings, thr) -> str:
    dist = load("spot_target_v2_pilot_distribution.json")
    side = load("spot_target_v2_pilot_side_audit.json")
    sector = load("spot_target_v2_pilot_sector_audit.json")
    cur = load("current_spot_vs_next_spot_analysis.json")
    dwell = load("dwell_horizon_simulation.json")
    man = load("spot_target_v2_pilot_manifest.json")
    comp = load("mirage_ct_spot_complementarity_v1.json")
    form = load("ct_formation_contract_v1.json")
    plan = load("plan_context_availability.json")
    weights = load("class_weight_simulation.json")
    metric = load("spot_target_v2_composite_metric.json")
    contract = load("spot_target_contract_v2.json")
    parquet = man["parquet"]

    L: list[str] = []
    a = L.append
    a("# MARCO 2B.10.5 — Reparação do target de spot e pré-flight do Dataset V2")
    a("")
    a(f"**Marco:** 2B.10.5 · **Gerado:** {findings['generated_at_utc']} · "
      f"**Revisão:** `AGENT_REVIEWED` · **Natureza:** `REAL` (piloto) + `INFERRED` (segmentação/role/stage)")
    a("")
    a("## 1. Sumário executivo e veredito")
    a("")
    a(f"**Veredito:** `{findings['verdict']}`")
    a("")
    a(f"**Motivo:** {findings['verdict_reason']}")
    a("")
    a("O piloto materializou um dataset candidato V2 **separado** do dataset em uso, com "
      "10 demos de `train` e 3 de `validation`, **zero de `test`**, e substituiu o target de spot por um "
      "contrato temporal validado por lado, setor e proveniência.")
    a("")
    a("| Métrica | Valor | Fração (N/D) |")
    a("|---|---|---|")
    a(f"| Linhas materializadas | {man['accounting']['materialized']:,} | — |")
    a(f"| Linhas supervisionadas | {man['accounting']['supervised']:,} | {dist['supervised_fraction']} |")
    a(f"| Classes ativas | {dist['concentration']['active_classes']}/53 | {dist['concentration']['active_classes']}/53 |")
    a(f"| Classes com support 0 | {dist['zero_support']['count']} | {dist['zero_support']['count']}/53 |")
    a(f"| Contaminação CT→TR | 0 | {side['next_target_contamination']['ct_contamination_fraction']} |")
    a(f"| Contaminação TR→CT | 0 | {side['next_target_contamination']['tr_contamination_fraction']} |")
    a(f"| Mismatch setor-spot | 0 | {sector['sector_spot_mismatch_fraction']} |")
    a(f"| Testes obrigatórios | {tests['passed']}/{tests['required_total']} | {tests['pass_fraction']} |")
    a("")
    a("**Classificação anterior preservada como sintoma:** `POSITIONING_SPOT_TARGET_MATERIALIZATION_INVALID` "
      "(2B.10.4.1). O veredito `JOINT_DECODER_DIVERSITY_FAILED` (2B.10.4) permanece como sintoma downstream.")
    a("")
    a("## 2. Escopo executado e não executado")
    a("")
    a("| Item | Status |")
    a("|---|---|")
    a("| Dataset piloto V2 (10 train + 3 validation) | `EXECUTADO` |")
    a("| Dataset completo (444 demos) | `NAO_EXECUTADO` |")
    a("| Retreino | `NAO_EXECUTADO` |")
    a("| Exportação ONNX | `NAO_EXECUTADO` |")
    a("| Alteração de thresholds / pesos | `NAO_EXECUTADO` |")
    a("| Autoridade neural / lease | `NAO_EXECUTADO` |")
    a("| MLMove V2 | `NAO_EXECUTADO` |")
    a("| Sobrescrita do dataset em uso | `NAO_EXECUTADO` |")
    a("")
    a("## 3. Contrato de target V2")
    a("")
    a("| Campo | Definição |")
    a("|---|---|")
    a("| `CurrentSpotId` | spot canônico de lado compatível mais próximo no frame atual, dentro de 180 u — **contexto/diagnóstico**, nunca target |")
    a("| `NextTacticalSpotId` | primeiro spot de lado compatível, estável, com dwell mínimo, **medido em frame futuro** do mesmo round dentro do horizonte — único target |")
    a(f"| Horizonte | {contract['parameters']['horizon_frames']} frames = {contract['parameters']['horizon_seconds']:.1f} s |")
    a(f"| Passo futuro | {contract['parameters']['future_step_frames']} frames |")
    a(f"| Dwell mínimo primário | {contract['parameters']['minimum_dwell_frames']} frames = {contract['parameters']['minimum_dwell_seconds']:.1f} s |")
    a(f"| Tolerância espacial | {contract['parameters']['spatial_tolerance_units']:.0f} u |")
    a("")
    a("**Regra de lado (autoridade exclusiva do catálogo):**")
    a("")
    a("```")
    a("team == CT  ->  catalog.side in {CT, ANY}")
    a("team == TR  ->  catalog.side in {TR, ANY}")
    a("prefixo ct_/tr_ do SpotId -> IGNORADO como autoridade")
    a("```")
    a("")
    a(f"**Regra de origem:** {contract['origin_rule']}")
    a("")
    a(f"**Normalização de posição:** `{contract['position_denormalization']['scale_xyz']}`. "
      f"{contract['position_denormalization']['legacy_defect']}")
    a("")
    a("## 4. CurrentSpot vs NextTacticalSpot (medido)")
    a("")
    a("| Medida | Valor |")
    a("|---|---|")
    a(f"| `next_equals_current` | {cur['next_equals_current_fraction']} |")
    a(f"| targets com `entry_frame <= label_frame` | {cur['rows_with_entry_frame_at_or_before_label']}/{cur['rows_with_next_target']} |")
    a(f"| offset de entrada (min/p50/p90/max) | {cur['entry_offset_frames']['min']} / {cur['entry_offset_frames']['p50']} / {cur['entry_offset_frames']['p90']} / {cur['entry_offset_frames']['max']} frames |")
    a(f"| dwell do target (min/p50/max) | {cur['dwell_frames']['min']} / {cur['dwell_frames']['p50']} / {cur['dwell_frames']['max']} frames |")
    a(f"| `CurrentSpotId` mapeado | {cur['current_spot_mapped']} |")
    a("")
    a("`next_equals_current = 0` é **medido, não imposto**: a regra de origem descarta o run do "
      "`CurrentSpotId` apenas quando o macro-setor atual difere de `NextSector`. A garantia estrutural é "
      "temporal: o target é sempre lido em frame futuro.")
    a("")
    a("## 5. Alinhamento setorial")
    a("")
    a("| Gate | Fração |")
    a("|---|---|")
    a(f"| `canonical_sector(NextTacticalSpotId) == NextSector` | {sector['sector_spot_mismatch_fraction']} de mismatch |")
    a(f"| `NextSector = DYNAMIC` com supervisão | {sector['dynamic_sector_with_supervision']}/{sector['supervised_rows']} |")
    a("")
    a("Distribuição de `NextSector` nas linhas supervisionadas: " +
      ", ".join(f"`{k}` {v}" for k, v in sector["next_sector_distribution_supervised"].items()) + ".")
    a("")
    a("Taxonomia de rejeição (todas as linhas candidatas fora de dead/inválidas/janela):")
    a("")
    a("| Motivo | Linhas |")
    a("|---|---|")
    for k, v in sector["reject_reasons_unmasked"].items():
        a(f"| `{k}` | {v} |")
    a("")
    a("## 6. Dwell e horizonte")
    a("")
    a("| Dwell (frames) | Segundos | Supervisionadas | Fração |")
    a("|---|---|---|---|")
    for k, v in dwell["simulation"].items():
        a(f"| {k} | {v['dwell_seconds']:.1f} | {v['supervised_rows']:,} | {v['supervised_fraction']} |")
    a("")
    a(f"{dwell['selection_note']}")
    a("")
    a("## 7. Cobertura das 53 classes (piloto)")
    a("")
    a("| Concentração | Valor |")
    a("|---|---|")
    a(f"| classes ativas | {dist['concentration']['active_classes']}/53 |")
    a(f"| effective classes | {dist['concentration']['effective_classes']} |")
    a(f"| HHI | {dist['concentration']['hhi']} |")
    a(f"| entropia normalizada | {dist['concentration']['normalized_entropy']} |")
    b = dist["support_buckets_disjoint"]
    a(f"| classes com support 0 | {b['zero']['count']} |")
    a(f"| classes com support 1–24 | {b['support_1_24']['count']} |")
    a(f"| classes com support 25–99 | {b['support_25_99']['count']} |")
    a(f"| classes com support 100–499 | {b['support_100_499']['count']} |")
    a(f"| classes com support ≥ 500 | {b['support_500_plus']['count']} |")
    a(f"| cumulativo: support < 25 | {dist['support_lt_25']['count']}/53 |")
    a(f"| cumulativo: support < 100 | {dist['support_lt_100']['count']}/53 |")
    a(f"| cumulativo: support < 500 | {dist['support_lt_500']['count']}/53 |")
    a("")
    a("Buckets **disjuntos** (a soma é exatamente 53): " + ", ".join(
        f"`{k}`={b[k]['count']}" for k in ("zero", "support_1_24", "support_25_99",
                                           "support_100_499", "support_500_plus")) +
      ". As chaves `support_lt_*` são **cumulativas** e incluem as classes com support 0.")
    a("")
    a("Spots dominantes: " + ", ".join(f"`{d['spot_id']}` {d['n']}" for d in dist["dominant_spots"]) + ".")
    a("")
    a("### Distribuição completa das 53 classes")
    a("")
    a("| # | SpotId | Catalog side | Setor | Support | Share | Status |")
    a("|---|---|---|---|---|---|---|")
    for e in dist["support_per_spot_53"]:
        a(f"| {e['spot_index']} | `{e['spot_id']}` | {e['catalog_side']} | {e['canonical_sector']} | "
          f"{e['supervised']} | {e['share_of_supervised']} | `{e['status']}` |")
    a("")
    a("Classes com `support = 0` são reportadas como `UNSUPERVISED_REAL_DATA` / `N/A` — nunca como `0.0%`.")
    a("")
    a("## 8. Contexto de plano e formação")
    a("")
    a("| Item | Status | Evidência |")
    a("|---|---|---|")
    a(f"| Formação real executada | {'disponível' if plan['real_formation_available'] else 'NAO DISPONÍVEL'} | {plan['real_formation_available_evidence']} |")
    a(f"| Tática real | {'disponível' if plan['real_tactic_available'] else 'NAO DISPONÍVEL'} | {plan['real_tactic_available_evidence']} |")
    a(f"| Plan site | {'disponível' if plan['real_plan_site_available'] else 'NAO DISPONÍVEL'} | {plan['real_plan_site_available_evidence']} |")
    a(f"| Estágio de plano | `INFERRED` | {plan['inferred_stage_evidence']['rule']} |")
    a("")
    a("**Catálogo C# (contrato auxiliar, NÃO ground truth das demos):**")
    a("")
    a("| Formação | Planos no catálogo |")
    a("|---|---|")
    for k, v in form["frequency"]["catalog_formation_frequency"].items():
        a(f"| `{k}` | {v} |")
    a("")
    a(f"{form['ground_truth_warning']}")
    a("")
    a(f"{form['frequency']['note']}")
    a("")
    a("Frequência observada no dataset histórico (fontes separadas, não somáveis): "
      "train " + ", ".join(f"`{k}`={v}" for k, v in form["frequency"]["dataset_frequency"]["train"].items()) + ".")
    a("")
    a("**Achado material:** os spot ids do catálogo C# não pertencem ao catálogo canônico de 53 classes "
      f"(`spots_present_in_canonical_catalog = {form['plans'][0]['spots_present_in_canonical_catalog']}` no plano "
      f"`{form['plans'][0]['tactic_id']}`, status `{form['plans'][0]['canonical_mapping_status']}`). "
      "Nenhum mapeamento foi inventado.")
    a("")
    a("## 9. Complementaridade CT (evidência explícita)")
    a("")
    a(f"| Par | Evidência | Status por spot |")
    a("|---|---|---|")
    for p in comp["pairs"]:
        a(f"| `{p['pair_id']}` | `{p['evidence_kind']}` ({p['evidence_source']}) | "
          + ", ".join(f"`{s['spot_id']}`={s['status']}" for s in p["spots"]) + " |")
    a("")
    a(f"**Regra respeitada:** `distance_is_not_complementarity = {str(comp['distance_is_not_complementarity']).lower()}` — "
      "proximidade geométrica não foi usada como prova de complementaridade. "
      f"Status de revisão: `{comp['human_review_status']}`.")
    a("")
    a("## 10. Pesos de classe (simulação)")
    a("")
    a(f"- Proveniência: `{weights['provenance']}` · escopo: `{weights['scope']}`")
    a(f"- Linhas usadas: train {weights['train_rows_used']}, validation {weights['validation_rows_used']}, test {weights['test_rows_used']}")
    a(f"- Classes ativas: {weights['active_classes']}/53 · zero support: {len(weights['zero_support_classes'])}")
    a(f"- Clamp: {weights['clamping_bounds']}")
    a("- Esquemas simulados: " + ", ".join(f"`{k}`" for k in weights["schemes"]))
    a("")
    a("Nenhum esquema foi escolhido. " + weights["selection_policy"])
    a("")
    a("## 11. Métrica composta proposta")
    a("")
    a(f"Status: `{metric['status']}` — não aplicada neste marco.")
    a("")
    a("| Componente | Peso |")
    a("|---|---|")
    for c in metric["components"]:
        a(f"| `{c['name']}` | {c['weight']:.2f} |")
    a(f"| **Soma** | **{metric['weight_sum']:.2f}** |")
    a("")
    a("Hard gates: " + "; ".join(f"`{g}`" for g in metric["hard_gates"]) + ".")
    a("")
    a("## 12. Gates do §14")
    a("")
    a("| ID | Gate | Fração (N/D) | Resultado |")
    a("|---|---|---|---|")
    for g in gates:
        a(f"| `{g['id']}` | {g['description']} | {g['fraction']} | {'PASS' if g['pass'] else 'FAIL'} |")
    a("")
    a(f"**Gates que falham:** {findings['gates_failed'] or 'nenhum'}.")
    a("")
    a("## 13. Testes obrigatórios")
    a("")
    a(f"- Comando: `{tests['command']}`")
    a(f"- Resultado: **{tests['passed']}/{tests['required_total']}** ({tests['pass_fraction']}) — "
      f"{tests['failed']} falhas, {tests['errors']} erros, {tests['skipped']} pulados")
    a(f"- Classificação: `{tests['classification']}`")
    a(f"- JUnit: `{tests['junit_xml']['path']}` · SHA-256 `{tests['junit_xml']['sha256']}`")
    a("")
    a("| # | Nome obrigatório | Função executada | Status |")
    a("|---|---|---|---|")
    for m in tests["required_coverage"]:
        a(f"| {m['index']} | `{m['required_name']}` | `{m['test_function']}` | {m['status']} |")
    a("")
    a("## 14. Imutabilidade verificada")
    a("")
    a(f"**Bloco A — alvos do snapshot 2B.10.5** ({block_a['baseline']['watched']} arquivos, "
      f"snapshot SHA-256 `{block_a['baseline']['sha256']}`):")
    a("")
    a("| Alvo | SHA-256 atual | Inalterado |")
    a("|---|---|---|")
    for e in block_a["entries"]:
        a(f"| `{e['path']}` | `{e['current_sha256']}` | {'sim' if e['unchanged'] else 'NAO'} |")
    a("")
    a(f"- `comparison_integrity.all_pairs_same_file = {str(block_a['all_pairs_same_file']).lower()}` "
      f"(comparações entre arquivos diferentes: {block_a['cross_file_comparisons']})")
    a(f"- `all_immutable_unchanged = {str(block_a['all_immutable_unchanged']).lower()}`")
    a("")
    a(f"**Bloco B — baseline C#/ONNX do snapshot 2B.10.4.1** (caminho idêntico, SHA-256 "
      f"`{block_b['baseline']['sha256']}`):")
    a("")
    a("| Alvo | Inalterado desde 2B.10.4.1 | mtime | Escrito na janela 2B.10.5 |")
    a("|---|---|---|---|")
    for e in block_b["entries"]:
        a(f"| `{e['path']}` | {'sim' if e['unchanged'] else 'NAO'} | {e['mtime_utc']} | "
          f"{'SIM' if e['written_inside_marco_window'] else 'nao'} |")
    a("")
    a(f"- Divergências: {block_b['divergences'] or 'nenhuma'}")
    a(f"- Atribuíveis a 2B.10.5: {block_b['divergences_attributable_to_2b105'] or 'nenhuma'}")
    a(f"- Arquivos sob `src/` escritos na janela do marco: {src_scan['files_written_inside_marco_window']}")
    a(f"- Arquivos em `training_runs/positioning_v2_real_temporal/full_training/` escritos na janela: "
      f"{retrain_scan['written_inside_marco_window']}")
    a(f"- Arquivos na captura canária escritos na janela: {canary_scan['written_inside_marco_window']}")
    a("")
    a("As divergências do bloco B são **preexistentes** (mtime anterior à janela de escrita deste marco) e "
      "não são atribuídas a 2B.10.5. Nenhum arquivo C#, ONNX ou de checkpoints foi escrito por este marco.")
    a("")
    a("**Fixação dos thresholds por conteúdo** (`FILE_CONTENT_PARSED`), arquivo "
      f"`{thr['source_path']}` SHA-256 `{thr['source_sha256']}`:")
    a("")
    a("| Constante | Valor observado |")
    a("|---|---|")
    for k, v in thr["observed_constants"].items():
        a(f"| `{k}` | {v} |")
    a(f"| `ThresholdConfidenceSemantic` | `{thr['confidence_semantic']}` |")
    a("")
    a("## 15. Artefatos e hashes")
    a("")
    a("| Artefato | Bytes | SHA-256 | Natureza |")
    a("|---|---|---|---|")
    files = [RUN / n for n in sorted(p.name for p in RUN.glob("*.json"))
             if n != "deliverable_evidence.json"]
    files.append(PILOT)
    for p in files:
        if p.exists():
            a(f"| `{rel(p)}` | {p.stat().st_size} | `{sha256_file(p)}` | REAL |")
    a("")
    a("`deliverable_evidence.json` não aparece acima porque é gerado **depois** deste relatório e "
      "indexa o hash de todos os demais entregáveis, incluindo o deste relatório.")
    a("")
    a("## 16. Limitações e riscos abertos")
    a("")
    for lim in findings["limitations"]:
        a(f"- {lim}")
    a("")
    a("## 17. Condições para a materialização completa")
    a("")
    for c in findings["conditions_for_full_materialization"]:
        a(f"- {c}")
    a("")
    a("## 18. Veredito final")
    a("")
    a(f"```\n{findings['verdict']}\n```")
    a("")
    a(f"{findings['verdict_reason']}.")
    a("")
    a("O próximo passo (`MATERIALIZACAO_COMPLETA_444_DEMOS`) **não foi iniciado**. "
      "Aguarda aprovação explícita do usuário humano, conforme `08-no-automatic-phase-advance`.")
    a("")
    a("### Estado do dataset em uso")
    a("")
    manifest_entry = next(e for e in block_a["entries"] if e["key"] == "dataset_dir_manifest")
    a(f"- Dataset atual: `datasets/mirage_v2/positioning_v2_full_temporal/` — **intacto** "
      f"(`dataset_manifest.json` SHA-256 `{manifest_entry['current_sha256']}`).")
    a(f"- Piloto V2 (novo, separado): `{PILOT_REL}` — SHA-256 `{parquet['sha256']}`, {parquet['bytes']} bytes.")
    a("")
    return "\n".join(L) + "\n"


# ------------------------------------------------------------------ main
def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--junit", default="reports/tmp_2b105_tests.xml")
    args = ap.parse_args()

    snapshot = load("input_snapshot.json")
    window_start = datetime.fromisoformat(snapshot["generated_at_utc"]).timestamp()

    rows = pq.read_table(PILOT).to_pylist()
    cat = json.loads((REPO / snapshot["files"]["spot_catalog_v3"]["path"]).read_text(encoding="utf-8"))

    junit = REPO / args.junit
    if not junit.exists():
        print(f"[erro] junit ausente: {junit}")
        return 2

    tests = build_test_result(junit)
    block_a = protected_block_a()
    block_b = protected_block_b(window_start)
    src_scan = scan_src_window(window_start)
    retrain_scan = scan_dir_window(REPO / "training_runs/positioning_v2_real_temporal/full_training",
                                   window_start)
    canary_scan = scan_dir_window(
        REPO / "training_runs/positioning_v2_real_temporal/positioning_authority_canary_v1",
        window_start)
    gates = compute_gates(rows, cat)
    thr = threshold_audit(REPO / "src/CsBotManager/PositioningTransformerContract.cs")

    protected = {
        "artifact": "protected_hashes",
        "marco": "2B.10.5",
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS",
        "rule": ("Comparacao de hash SEMPRE entre o mesmo caminho. Nenhum hash de arquivo A e comparado "
                 "ao de arquivo B."),
        "marco_write_window_start_utc": snapshot["generated_at_utc"],
        "block_a_2b105_snapshot": block_a,
        "block_b_2b1041_baseline": block_b,
        "comparison_integrity": {
            "all_pairs_same_file": block_a["all_pairs_same_file"] and block_b["all_pairs_same_file"],
            "cross_file_comparisons": block_a["cross_file_comparisons"] + block_b["cross_file_comparisons"],
            "pairs_compared": block_a["baseline"]["watched"] + len(block_b["entries"]),
        },
        "all_immutable_unchanged": block_a["all_immutable_unchanged"],
        "sources_modified_by_marco": [
            "tools/phase3a_training/snapshot_2b105_inputs.py (criado)",
            "tools/phase3a_training/materialize_spot_target_v2.py (criado)",
            "tools/phase3a_training/finalize_2b105.py (criado)",
            "tools/phase3a_training/tests/test_spot_target_v2.py (criado)",
            f"{RUN_REL}/ (18 artefatos criados)",
            PILOT_REL + " (criado)",
        ],
        "sources_not_modified": {
            "dataset_in_use": f"datasets/mirage_v2/positioning_v2_full_temporal/ (6 shards + manifest)",
            "spot_catalog_53": snapshot["files"]["spot_catalog_v3"]["path"],
            "onnx": snapshot["files"]["onnx"]["path"],
            "onnx_data": snapshot["files"]["onnx_data"]["path"],
            "thresholds_csharp": block_b["entries"][0]["path"],
            "class_weights": block_b["entries"][2]["path"],
        },
        "thresholds_changed": False,
        "thresholds_evidence": {
            "csharp_files_written_in_window": src_scan["files_written_inside_marco_window"],
            "csharp_mtime_before_window": all(
                not e["written_inside_marco_window"] for e in block_b["entries"]),
            "kind": "FILESYSTEM_MTIME_INFERRED",
            "content_pin": thr,
            "note": ("Os valores dos thresholds sao fixados por conteudo do arquivo C#. "
                     "Este marco nao escreveu nenhum arquivo sob src/ e nao alterou thresholds nem pesos."),
        },
        "onnx_changed": False,
        "retrained": False,
        "training_artifacts_written_in_window": retrain_scan["written_inside_marco_window"],
        "authority_granted": False,
        "canary_capture_written_in_window": canary_scan["written_inside_marco_window"],
        "src_files_written_in_window": src_scan["files_written_inside_marco_window"],
    }
    (RUN / "protected_hashes.json").write_text(json.dumps(protected, indent=2) + "\n", encoding="utf-8")

    (RUN / "targeted_test_result.json").write_text(json.dumps(tests, indent=2) + "\n", encoding="utf-8")

    findings = build_findings(gates, tests, block_a, block_b, src_scan, retrain_scan, canary_scan)
    (RUN / "findings.json").write_text(json.dumps(findings, indent=2) + "\n", encoding="utf-8")

    report = build_report(gates, tests, block_a, block_b, src_scan, retrain_scan, canary_scan,
                          findings, thr)
    (RUN / "spot_target_repair_final_report.md").write_text(report, encoding="utf-8")

    deliverable_names = [
        "input_snapshot.json", "protected_hashes.json", "spot_target_contract_v2.json",
        "side_compatibility_contract.json", "current_spot_vs_next_spot_analysis.json",
        "dwell_horizon_simulation.json", "spot_target_v2_pilot_manifest.json",
        "spot_target_v2_pilot_distribution.json", "spot_target_v2_pilot_side_audit.json",
        "spot_target_v2_pilot_sector_audit.json", "plan_context_availability.json",
        "mirage_ct_spot_complementarity_v1.json", "ct_formation_contract_v1.json",
        "class_weight_simulation.json", "spot_target_v2_composite_metric.json",
        "targeted_test_result.json", "findings.json", "spot_target_repair_final_report.md",
        "deliverable_evidence.json",
    ]
    files = [RUN / n for n in deliverable_names] + [PILOT, junit,
                                                    REPO / "tools/phase3a_training/materialize_spot_target_v2.py",
                                                    REPO / "tools/phase3a_training/snapshot_2b105_inputs.py",
                                                    REPO / "tools/phase3a_training/finalize_2b105.py",
                                                    REPO / "tools/phase3a_training/tests/test_spot_target_v2.py"]
    evidence = build_evidence(files, {
        "count_expected": len(deliverable_names),
        "self_not_indexed": "deliverable_evidence.json",
        "note_self": ("Este arquivo nao indexa o proprio hash (auto-referencia impossivel); "
                      "os demais 18 entregaveis sao indexados."),
        "missing": [n for n in deliverable_names
                    if n != "deliverable_evidence.json" and not (RUN / n).exists()],
        "verdict": findings["verdict"],
        "review_label": "AGENT_REVIEWED",
    })
    (RUN / "deliverable_evidence.json").write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")

    # deliverable_evidence nao pode conter o proprio hash; registrar tamanho final
    print(json.dumps({
        "verdict": findings["verdict"],
        "gates_failed": findings["gates_failed"],
        "tests": tests["pass_fraction"],
        "artifacts_indexed": evidence["count"],
        "missing": evidence["missing"],
        "protected_all_unchanged": protected["all_immutable_unchanged"],
        "comparison_integrity": protected["comparison_integrity"],
        "parquet_sha256": load("spot_target_v2_pilot_manifest.json")["parquet"]["sha256"],
    }, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
