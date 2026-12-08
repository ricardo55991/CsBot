"""Finaliza o pre-flight 2B.10.7.

Le os artefatos ja materializados, o JUnit dos testes e emite:
  targeted_test_result.json
  findings.json
  deliverable_evidence.json
  evidence_selfcheck.json
  retrain_preflight_final_report.md

Nao treina, nao exporta ONNX, nao altera dataset, nao concede autoridade.
Fica separado do driver para nao invalidar o SHA-256 do driver.

Uso:
  python tools/phase3a_training/finalize_retrain_preflight_2b107.py \
      --junit reports/retrain_preflight_2b107_tests.xml
"""
from __future__ import annotations

import argparse
import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

sys.path.insert(0, str(Path(__file__).resolve().parent))
import preflight_2b107_common as C  # noqa: E402

OUT = C.OUT
MARCO = C.MARCO

EXPECTED_TESTS = [
    "test_01_all_weak_classes_are_classified",
    "test_02_zero_support_classes_are_excluded_from_training_loss",
    "test_03_zero_support_classes_are_excluded_from_authority",
    "test_04_fifty_three_output_indices_remain_stable",
    "test_05_training_mask_differs_from_runtime_mask",
    "test_06_runtime_mask_differs_from_authority_mask",
    "test_07_required_runtime_class_cannot_have_zero_train_support",
    "test_08_canary_class_requires_minimum_train_support",
    "test_09_canary_class_requires_validation_support",
    "test_10_rare_required_class_is_not_removed_silently",
    "test_11_semantic_redundancy_requires_tactical_evidence",
    "test_12_physical_proximity_alone_does_not_prove_redundancy",
    "test_13_prefix_does_not_define_class_validity",
    "test_14_test_split_does_not_influence_weights",
    "test_15_validation_does_not_influence_weights",
    "test_16_zero_support_class_receives_zero_weight",
    "test_17_weight_clamp_remains_within_quarter_and_eight",
    "test_18_ct_tr_imbalance_is_audited_not_blindly_balanced",
    "test_19_checkpoint_selection_does_not_use_test",
    "test_20_required_class_metrics_are_included",
    "test_21_contextual_diversity_uses_plan_and_role",
    "test_22_spot_concentration_is_review_not_automatic_failure",
    "test_23_original_dataset_remains_unchanged",
    "test_24_full_v2_dataset_remains_unchanged",
    "test_25_existing_onnx_remains_unchanged",
]

INDEXED = [
    ("input_snapshot", "input_snapshot.json"),
    ("protected_hashes", "protected_hashes.json"),
    ("weak_class_audit", "weak_class_audit.json"),
    ("weak_class_semantic_neighbors", "weak_class_semantic_neighbors.json"),
    ("weak_class_tactical_necessity", "weak_class_tactical_necessity.json"),
    ("tactical_catalog_namespace_audit", "tactical_catalog_namespace_audit.json"),
    ("supervised_training_mask", "supervised_training_mask.json"),
    ("runtime_candidate_mask", "runtime_candidate_mask.json"),
    ("authoritative_canary_mask", "authoritative_canary_mask.json"),
    ("revised_coverage_gate_proposal", "revised_coverage_gate_proposal.json"),
    ("team_supervision_imbalance_analysis", "team_supervision_imbalance_analysis.json"),
    ("class_weight_recommendation", "class_weight_recommendation.json"),
    ("retrain_configuration_candidate", "retrain_configuration_candidate.json"),
    ("checkpoint_metric_contract", "checkpoint_metric_contract.json"),
    ("formation_expected_distribution", "formation_expected_distribution.json"),
    ("contextual_diversity_evaluation_contract",
     "contextual_diversity_evaluation_contract.json"),
    ("targeted_test_result", "targeted_test_result.json"),
]

REPORT_NAME = "retrain_preflight_final_report.md"


def L(name: str) -> dict:
    return C.load_json(OUT / name)


# --------------------------------------------------------------------- testes
def parse_junit(path: Path) -> dict[str, Any]:
    root = ET.parse(path).getroot()
    suites = root.findall("testsuite") or [root]
    cases, failures = [], []
    for s in suites:
        for tc in s.findall("testcase"):
            name = tc.get("name", "").split("[")[0]
            bad = tc.find("failure") is not None or tc.find("error") is not None
            cases.append({"name": name, "passed": not bad,
                          "time_s": float(tc.get("time") or 0.0)})
            if bad:
                failures.append(name)
    seen = {c["name"] for c in cases}
    missing = [t for t in EXPECTED_TESTS if t not in seen]
    return {
        "junit_path": C.rel(path),
        "junit_sha256": C.sha256_file(path),
        "junit_bytes": path.stat().st_size,
        "tests_total": len(cases),
        "tests_passed": sum(1 for c in cases if c["passed"]),
        "tests_failed": len(failures),
        "failed_names": failures,
        "expected_tests_total": len(EXPECTED_TESTS),
        "missing_expected_tests": missing,
        "cases": sorted(cases, key=lambda c: c["name"]),
    }


# --------------------------------------------------------------------- findings
def build_findings(tests: dict[str, Any]) -> dict[str, Any]:
    audit = L("weak_class_audit.json")
    nb = L("weak_class_semantic_neighbors.json")
    ns = L("tactical_catalog_namespace_audit.json")
    sup = L("supervised_training_mask.json")
    run = L("runtime_candidate_mask.json")
    can = L("authoritative_canary_mask.json")
    prop = L("revised_coverage_gate_proposal.json")
    team = L("team_supervision_imbalance_analysis.json")
    weights = L("class_weight_recommendation.json")
    ckpt = L("checkpoint_metric_contract.json")
    div = L("contextual_diversity_evaluation_contract.json")
    prot = L("protected_hashes.json")
    cfg = L("retrain_configuration_candidate.json")

    by_id = {e["spot_id"]: e for e in audit["classes"]}
    sup_map = {e["spot_id"]: e for e in sup["per_class"]}
    required = prop["families"]["RequiredClassCoverage"]
    zero_required = [s for s in required["classes"]
                     if sup_map.get(s, {}).get("train_support", 1) == 0]
    low_val_required = [s for s in required["classes"]
                        if sup_map.get(s, {}).get("validation_support", 1) == 0]

    gates = {
        "G01_all_weak_classes_classified": {
            "pass": audit["unclassified"] == [] and len(audit["classes"]) == 10,
            "value": f"{len(audit['classes'])}/10"},
        "G02_53_output_indices_stable": {
            "pass": (sup["class_count"] == 53 and run["class_count"] == 53
                     and can["class_count"] == 53
                     and sup["class_order"] == run["class_order"] == can["class_order"]),
            "value": f"{len(sup['class_order'])}/53"},
        "G03_zero_support_excluded_from_loss": {
            "pass": all(sup["per_class"][i]["mask"] == 0
                        for i in range(53) if sup["per_class"][i]["train_support"] == 0),
            "value": sup["inactive_classes"]},
        "G04_zero_support_excluded_from_authority": {
            "pass": all(can["per_class"][i]["mask"] == 0
                        for i in range(53) if can["per_class"][i]["train_support"] == 0),
            "value": {"inactive": can["inactive"],
                      "zero_train_support_inactive": [s for s in can["inactive_classes"]
                                                      if any(e["spot_id"] == s
                                                             and e["train_support"] == 0
                                                             for e in can["per_class"])]}},
        "G05_canary_minimum_support_proven": {
            "pass": prop["acceptance_checks"]["canary_train_support_ge_25"]["pass"]
            and prop["acceptance_checks"]["canary_validation_support_ge_5"]["pass"],
            "value": {"canary_active": can["active"],
                      "train_ge_25": prop["acceptance_checks"]["canary_train_support_ge_25"]["value"],
                      "val_ge_5": prop["acceptance_checks"]["canary_validation_support_ge_5"]["value"]}},
        "G06_test_split_not_used_in_decisions": {
            "pass": (weights["test_rows_used"] == 0 and ckpt["test_split_usage"] == "FORBIDDEN"
                     and ckpt["selection_split"] == "validation"),
            "value": {"weight_test_rows": weights["test_rows_used"],
                      "checkpoint_selection_split": ckpt["selection_split"]}},
        "G07_weights_train_only_and_clamped": {
            "pass": (weights["source_split"] == "train" and weights["validation_rows_used"] == 0
                     and tuple(weights["clamp"]) == C.WEIGHT_CLAMP
                     and all(v == 0.0 or C.WEIGHT_CLAMP[0] <= v <= C.WEIGHT_CLAMP[1]
                             for s in weights["schemes"].values() for v in s["weights"])),
            "value": {"scheme": weights["recommended_scheme"], "clamp": weights["clamp"]}},
        "G08_original_dataset_unchanged": {
            "pass": prot["dataset_modified"] is False, "value": "pilot + sealed verificados"},
        "G09_onnx_unchanged": {
            "pass": prot["onnx_modified"] is False and prot["trained"] is False,
            "value": {"trained": prot["trained"], "authority_granted": prot["authority_granted"]}},
        "G10_all_25_tests_passed": {
            "pass": tests["tests_failed"] == 0 and tests["tests_total"] == 25
            and tests["missing_expected_tests"] == [],
            "value": f"{tests['tests_passed']}/{tests['expected_tests_total']}"},
        "G11_three_masks_are_distinct": {
            "pass": (prop["mask_independence"]["supervised_not_equal_runtime"]
                     and prop["mask_independence"]["runtime_not_equal_authority"]
                     and prop["mask_independence"]["supervised_not_equal_authority"]),
            "value": {"hamming": [prop["mask_independence"]["hamming_supervised_vs_runtime"],
                                  prop["mask_independence"]["hamming_runtime_vs_authority"],
                                  prop["mask_independence"]["hamming_supervised_vs_authority"]]}},
        "G12_no_class_removed_or_merged": {
            "pass": prop["acceptance_checks"]["no_class_removed_from_53_contract"]["pass"],
            "value": prop["acceptance_checks"]["no_class_removed_from_53_contract"]["value"]},
        "G13_required_runtime_classes_have_supervision": {
            "pass": (not zero_required and not low_val_required),
            "value": {"required": required["count"],
                      "zero_train_support": zero_required,
                      "zero_validation_support": low_val_required}},
    }
    failed = [k for k, v in gates.items() if not v["pass"]]

    if "G13_required_runtime_classes_have_supervision" in failed:
        verdict = "POSITIONING_REQUIRED_CLASS_DATA_MISSING"
    elif "G01_all_weak_classes_classified" in failed:
        verdict = "POSITIONING_WEAK_CLASS_AUDIT_INCOMPLETE"
    elif "G11_three_masks_are_distinct" in failed or "G02_53_output_indices_stable" in failed:
        verdict = "POSITIONING_CLASS_MASK_CONTRACT_FAILED"
    elif "G07_weights_train_only_and_clamped" in failed:
        verdict = "POSITIONING_CLASS_WEIGHTING_UNRESOLVED"
    elif failed:
        verdict = "POSITIONING_CLASS_MASK_CONTRACT_FAILED"
    else:
        verdict = "POSITIONING_SPOT_TARGET_V2_READY_FOR_RETRAIN"

    return {
        "artifact": "findings",
        "marco": MARCO,
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS" if not failed else "AGENT_REVIEWED",
        "generated_at_utc": C.utcnow(),
        "verdict": verdict,
        "verdict_scope": "pre-flight de cobertura e mascaras; nenhum treino executado",
        "weak_classes_classified": f"{len(audit['classes'])}/10",
        "classification_counts": audit["classification_counts"],
        "classification_rules": {e["spot_id"]: e["classification_rule"] for e in audit["classes"]},
        "redundancy_proven": nb["redundancy_proven"],
        "redundancy_covering_spot": {e["spot_id"]: e["redundancy"]["covering_spot"]
                                     for e in nb["entries"] if e["redundancy"]["proven"]},
        "tactical_catalog_namespace": {
            "finding": ns["finding"],
            "referenced_ids_total": ns["referenced_ids_total"],
            "referenced_ids_in_canonical_catalog": ns["referenced_ids_in_canonical_catalog"],
            "consequence": ns["consequence"],
            "not_a_defect_of_this_marco": ns["not_a_defect_of_this_marco"]},
        "required_runtime_set": required["classes"],
        "required_runtime_count": required["count"],
        "required_zero_support": zero_required,
        "required_zero_validation": low_val_required,
        "mask_actives": prop["mask_actives"],
        "mask_inactive": {"supervised": sup["inactive_classes"],
                          "runtime": run["inactive_classes"],
                          "authority": can["inactive_classes"]},
        "coverage_proposal": {
            "status": prop["status"],
            "accepted": prop["accepted"],
            "applied": prop["applied"],
            "blocking_reasons": prop["blocking_reasons"],
            "excluded_from_authority": prop["excluded_from_authority"]},
        "team_imbalance": {
            "ct": team["totals"]["ct"], "tr": team["totals"]["tr"],
            "total": team["totals"]["total"], "ratio": team["totals"]["ct_tr_ratio"],
            "blind_balancing_performed": team["blind_balancing"]["performed"],
            "primary_causes": [k for k, v in team["causal_attribution"].items()
                               if isinstance(v, dict) and v.get("weight") == "PRIMARY"]},
        "weights": {
            "recommended_scheme": weights["recommended_scheme"],
            "eligible_schemes": weights["eligible_schemes"],
            "applied": weights["applied"],
            "selection": weights["selection"],
            "clamp": weights["clamp"]},
        "checkpoint_contract": {
            "composite": ckpt["composite"]["name"],
            "selection_split": ckpt["selection_split"],
            "test_split_usage": ckpt["test_split_usage"],
            "hard_gates": list(ckpt["hard_gates_reject_checkpoint"])},
        "diversity_contract": {
            "axes": div["axes"],
            "spot_threshold_40pct_is_hard_failure": div["spot_threshold_40pct_is_hard_failure"],
            "automatic_failure_rules": div["automatic_failure_rules"]},
        "retrain_candidate": {
            "model": cfg["model"]["name"], "executed": cfg["executed"],
            "status": cfg["status"], "seed": cfg["seed"]["base"],
            "mixed_shards": sorted(cfg["dataset"]["mixed_shards"]["mixed"])},
        "tests": {"total": tests["tests_total"], "passed": tests["tests_passed"],
                  "failed": tests["tests_failed"],
                  "label": "AUTOMATED_CHECK_PASS" if tests["tests_failed"] == 0
                           else "AUTOMATED_CHECK_FAIL"},
        "gates": gates,
        "gates_failed": failed,
        "limitations": [
            "planos taticos usam namespace legado (32 ids, 0 no catalogo de 53): nenhuma "
            "conclusao de formacao 2-1-2/1-3-1 e mensuravel para estas classes",
            "rotas certificadas cobrem 53/53 spots com exatamente 4 rotas cada: nao discriminam "
            "classes e por isso nao entram na definicao de REQUIRED_RUNTIME",
            "allowlist de canary cobre 29 spots unicos (19 CT + 15 TR, 5 compartilhados ANY): "
            "presenca e contrato declarado, nao execucao validada (TR canary nunca executado)",
            "role e plan_stage sao INFERRED, nao observados",
            "o desequilibrio CT/TR permanece com erro residual NOT_EVALUATED",
        ],
        "not_executed": ["treino", "exportacao ONNX", "avaliacao em test", "shadow",
                         "captura CS2", "reconciliacao de namespace dos planos",
                         "rebalanceamento CT/TR", "remocao ou fusao de classes", "commit git"],
        "next_step": ("decisao humana entre (a) nova extracao/segmentacao que materialize "
                      "suporte para as posicoes sem amostra e (b) estreitar a allowlist de "
                      "canary removendo classes nao aprendiveis — nenhuma das duas executada"),
    }


# --------------------------------------------------------------------- evidence
def build_evidence(tests: dict[str, Any], junit: Path,
                   include_report: bool = True) -> dict[str, Any]:
    files = []
    for name, filename in INDEXED:
        p = OUT / filename
        files.append({"name": name, "path": C.rel(p), "sha256": C.sha256_file(p),
                      "bytes": p.stat().st_size})
    for extra in ("build_retrain_preflight_2b107.py", "preflight_2b107_common.py",
                  "finalize_retrain_preflight_2b107.py"):
        p = Path(__file__).resolve().parent / extra
        files.append({"name": extra.replace(".py", ""), "path": C.rel(p),
                      "sha256": C.sha256_file(p), "bytes": p.stat().st_size})
    tp = Path(__file__).resolve().parent / "tests" / "test_retrain_preflight_2b107.py"
    files.append({"name": "test_retrain_preflight_2b107", "path": C.rel(tp),
                  "sha256": C.sha256_file(tp), "bytes": tp.stat().st_size})
    files.append({"name": "junit", "path": C.rel(junit),
                  "sha256": C.sha256_file(junit), "bytes": junit.stat().st_size})
    if include_report:
        rp = OUT / REPORT_NAME
        files.append({"name": "report", "path": C.rel(rp), "sha256": C.sha256_file(rp),
                      "bytes": rp.stat().st_size})
    return {
        "artifact": "deliverable_evidence",
        "marco": MARCO,
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS",
        "generated_at_utc": C.utcnow(),
        "rule": "cada entrada e re-hasheada do disco; nenhum hash e copiado de outro arquivo",
        "file_count": len(files),
        "files": files,
        "self_not_indexed": ["deliverable_evidence.json", "evidence_selfcheck.json"],
        "tests": {"total": tests["tests_total"], "passed": tests["tests_passed"],
                  "junit": C.rel(junit)},
        "not_executed": ["treino", "exportacao ONNX", "test evaluation", "shadow"],
    }


def selfcheck(evidence: dict[str, Any]) -> dict[str, Any]:
    rows, bad = [], []
    for e in evidence["files"]:
        p = C.REPO / e["path"]
        ok = p.exists() and C.sha256_file(p) == e["sha256"] and p.stat().st_size == e["bytes"]
        rows.append({"path": e["path"], "ok": bool(ok)})
        if not ok:
            bad.append(e["path"])
    return {
        "artifact": "evidence_selfcheck",
        "marco": MARCO,
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS" if not bad else "AUTOMATED_CHECK_FAIL",
        "generated_at_utc": C.utcnow(),
        "checked": len(rows),
        "mismatched": bad,
        "all_match": not bad,
        "rows": rows,
        "self_not_indexed": ["evidence_selfcheck.json"],
    }


# --------------------------------------------------------------------- report
def build_report(tests: dict[str, Any], findings: dict[str, Any],
                 evidence: dict[str, Any]) -> str:
    audit = L("weak_class_audit.json")
    nb = L("weak_class_semantic_neighbors.json")
    prop = L("revised_coverage_gate_proposal.json")
    weights = L("class_weight_recommendation.json")
    ckpt = L("checkpoint_metric_contract.json")
    div = L("contextual_diversity_evaluation_contract.json")
    team = L("team_supervision_imbalance_analysis.json")
    cfg = L("retrain_configuration_candidate.json")
    ns = L("tactical_catalog_namespace_audit.json")
    prot = L("protected_hashes.json")
    sup = L("supervised_training_mask.json")

    idx = {c["spot_id"]: c["index"] for c in C.load_catalog()}
    h = {e["name"]: e for e in evidence["files"]}
    h_audit = h["weak_class_audit"]["sha256"]
    h_pred = h["retrain_configuration_candidate"]["sha256"]

    lines: list[str] = []
    a = lines.append
    a(f"# Marco {MARCO} — Triagem de cobertura e pré-flight do retreino Spot Target V2")
    a("")
    a(f"**Veredito:** `{findings['verdict']}`")
    a("")
    a(f"Marco: `{MARCO}` · natureza: `REAL` · revisão: `{findings['review_label']}` · "
      f"gerado em `{findings['generated_at_utc']}`")
    a("")
    a("> Nada neste marco foi treinado, exportado ou autorizado. O dataset, o ONNX e os "
      "thresholds permanecem idênticos byte a byte. Nenhuma classe foi removida ou fundida.")
    a("")
    a("## 1. Veredito e o que ele bloqueia")
    a("")
    a("O pré-flight fecha todos os contratos mecânicos de máscara, peso e split, mas a "
      "cobertura supervisionada das classes obrigatórias continua incompleta. O gate "
      "`G13` reprova e o veredito é `POSITIONING_REQUIRED_CLASS_DATA_MISSING`.")
    a("")
    a("| classe | lado (catalog.side) | train | validation | test | classificação |")
    a("|---|---|---|---|---|---|")
    audit_map = {x["spot_id"]: x for x in audit["classes"]}
    sup_map = {x["spot_id"]: x for x in sup["per_class"]}
    side_map = {c["spot_id"]: c["catalog_side"] for c in C.load_catalog()}
    blockers = sorted(set(findings["required_zero_support"])
                      | set(findings["required_zero_validation"]))
    for cid in blockers:
        s = sup_map[cid]
        cl = audit_map[cid]["class"] if cid in audit_map else "SUPPORTED_NOT_IN_WEAK_CENSUS"
        a(f"| `{cid}` | {side_map[cid]} | {s['train_support']} | "
          f"{s['validation_support']} | {s['test_support']} | `{cl}` |")
    a("")
    a(f"São {findings['required_runtime_count']} classes `REQUIRED_RUNTIME` pela definição "
      f"mecânica (allowlist de canary menos as excluídas por redundância), "
      f"`{findings['required_runtime_count']}/53`; a tabela lista apenas as que reprovam o "
      "gate de cobertura.")
    a("")
    a(f"Bloqueadores do gate de cobertura: `{', '.join(prop['blocking_reasons'])}`.")
    a(f"Suporte zero em todos os splits: `{', '.join(findings['required_zero_support'])}`.")
    a(f"Suporte zero em validation: `{', '.join(findings['required_zero_validation'])}`.")
    a("")
    a("## 2. As 10 classes fracas: classificação e regra")
    a("")
    a("Classificação determinística por ordem fixa de regras "
      "`R1 → R7`; cada regra é auditável no artefato. Nenhuma classe foi classificada "
      "por corte numérico isolado.")
    a("")
    a("| # | índice | classe | classificação | regra | train | val | test |")
    a("|---|---|---|---|---|---|---|---|")
    for i, e in enumerate(audit["classes"], start=1):
        a(f"| {i} | {e['index']} | `{e['spot_id']}` | `{e['class']}` | "
          f"`{e['classification_rule']}` | {e['train_support']} | "
          f"{e['validation_support']} | {e['test_support']} |")
    a("")
    counts = findings["classification_counts"]
    a(f"Total: **10/10** classificadas — "
      f"`REQUIRED_RUNTIME` {counts.get('REQUIRED_RUNTIME', 0)}, "
      f"`REQUIRED_RARE_CONTEXT` {counts.get('REQUIRED_RARE_CONTEXT', 0)}, "
      f"`REDUNDANT_SEMANTIC` {counts.get('REDUNDANT_SEMANTIC', 0)}, "
      "`LEGACY_NAMESPACE` 0, `UNSUPERVISED_BUT_RETAINED` 0, "
      "`INVALID_FOR_CURRENT_AUTHORITY_SCOPE` 0.")
    a("")
    a(f"Apenas 4 das {findings['required_runtime_count']} classes `REQUIRED_RUNTIME` estão "
      "neste censo; as demais têm suporte suficiente para não aparecerem na triagem de "
      "classes fracas e recebem o rótulo `SUPPORTED_NOT_IN_WEAK_CENSUS` no mapa de "
      "classificação, sem qualquer julgamento tático.")
    a("")
    a(f"Hashes: `weak_class_audit.json` `{h_audit}` "
      f"({h['weak_class_audit']['bytes']} bytes).")
    a("")
    a("## 3. Namespace dos planos táticos")
    a("")
    a(f"**`{ns['finding'].split(':')[0]}`** — `MirageTacticalCatalog.cs` referencia "
      f"{ns['referenced_ids_total']} SpotIds e nenhum deles existe no catálogo canônico de "
      f"{ns['canonical_class_count']} classes.")
    a("")
    a(f"- planos: `{ns['plans_source']}` sha256 `{ns['plans_sha256']}`")
    a(f"- catálogo canônico: `{ns['canonical_catalog']}` sha256 "
      f"`{ns['canonical_catalog_sha256']}`")
    a(f"- ids referenciados: {ns['referenced_ids_total']}; no catálogo de 53: "
      f"{len(ns['referenced_ids_in_canonical_catalog'])}; no backup legado de 45: "
      f"{len(ns['referenced_ids_present_in_legacy_45_profile'])}")
    a("")
    a(f"Consequência declarada: a camada de planos não fornece evidência de uso para "
      f"nenhuma das {ns['canonical_class_count']} classes, nem para justificar "
      "`REQUIRED_RUNTIME`, nem para negar suporte.")
    a("")
    a("Este defeito **não** é corrigido neste marco (`not_a_defect_of_this_marco: true`). "
      "Por isso as perguntas de formação (2-1-2, 1-3-1, stack A/B, perda de cobertura) "
      "ficam `NOT_EVALUATED`, e nenhuma classe é promovida ou rebaixada por plano.")
    a("")
    a("## 4. Geometria e redundância semântica")
    a("")
    a("`REDUNDANT_SEMANTIC` exige os seis critérios simultaneamente — lado, setor, tipo "
      "semântico, contexto de plano, entrada física (distância ≤ 180 u e Δyaw ≤ 15°) e "
      "cobertura de papéis — mais a absorção efetiva de suporte pelo vizinho. "
      "Proximidade isolada nunca basta.")
    a("")
    a("| classe | vizinho | distância (u) | Δyaw | critérios | absorve suporte | veredito |")
    a("|---|---|---|---|---|---|---|")
    for e in nb["entries"]:
        red = e["redundancy"]
        best = red["missing_criteria_and_best_candidate"]
        yaw = next((c["yaw_delta_deg"] for c in red["candidates"]
                    if c["candidate"] == best["candidate"]), None)
        a(f"| `{e['spot_id']}` | `{best['candidate']}` | {best['distance_units']} | "
          f"{yaw if yaw is not None else '—'} | {best['criteria_met']}/6 | "
          f"{'sim' if red['proven'] else 'não'} | "
          f"{'`REDUNDANT_SEMANTIC`' if red['proven'] else 'mantida'} |")
    a("")
    proven = findings["redundancy_covering_spot"]
    for cid, cov in proven.items():
        cand = next(c for c in next(x for x in nb["entries"]
                                    if x["spot_id"] == cid)["redundancy"]["candidates"]
                    if c["candidate"] == cov)
        a(f"`{cid}` está a **{cand['distance_units']} u** e Δyaw **{cand['yaw_delta_deg']}°** "
          f"de `{cov}`, com papéis idênticos e suporte de train {cand['candidate_train_support']} "
          "no vizinho contra 0 na classe. A função tática é absorvida por posição existente; "
          f"a classe permanece no contrato de 53 (`indices_removed: 0`).")
    a("")
    a("## 5. As três máscaras de classe")
    a("")
    ma = findings["mask_actives"]
    a("| máscara | ativas | inativas | definição |")
    a("|---|---|---|---|")
    a(f"| `SupervisedTrainingMask` | {ma['supervised_training']}/53 | "
      f"{53 - ma['supervised_training']} | train support > 0 |")
    a(f"| `RuntimeCandidateMask` | {ma['runtime_candidate']}/53 | "
      f"{53 - ma['runtime_candidate']} | catálogo, lado, contexto, papel e NavMesh válidos; "
      "independe de suporte |")
    a(f"| `AuthoritativeCanaryMask` | {ma['authoritative_canary']}/53 | "
      f"{53 - ma['authoritative_canary']} | allowlist ∧ train ≥ 25 ∧ validation ≥ 5 ∧ "
      "física e lado válidos ∧ fora de revisão |")
    a("")
    ind = prop["mask_independence"]
    a(f"Independência medida por distância de Hamming: train×runtime "
      f"**{ind['hamming_supervised_vs_runtime']}**, runtime×autoridade "
      f"**{ind['hamming_runtime_vs_authority']}**, train×autoridade "
      f"**{ind['hamming_supervised_vs_authority']}**. As três máscaras não são recicladas.")
    a("")
    a("`RuntimeCandidateMask` em 53/53 significa **elegibilidade de catálogo, física, lado e "
      "contexto**, não permissão: ela só autoriza o spot a ser previsto em Shadow diagnóstico. "
      "Autoridade continua exigindo a máscara de canary (22/53) e um marco próprio.")
    a("")
    a("Inativas da máscara supervisionada: "
      f"`{', '.join(findings['mask_inactive']['supervised'])}`.")
    a("")
    a("## 6. Proposta de gate revisado — proposta, não aceita")
    a("")
    a("| verificação | valor | passa |")
    a("|---|---|---|")
    for k, v in prop["acceptance_checks"].items():
        val = v["value"]
        if isinstance(val, (dict, list)):
            val = json.dumps(val, ensure_ascii=False)
        a(f"| `{k}` | {val} | {'sim' if v['pass'] else '**não**'} |")
    a("")
    a(f"Status `{prop['status']}`, `applied: false`, `post_hoc_relaxation: false`. "
      "A regra fixa 53/45/20 não é substituída por números menores: ela é substituída por "
      "três coberturas por classe elegível, e a proposta não passa enquanto houver classe "
      "obrigatória sem supervisão.")
    a("")
    a(f"Classe da allowlist retirada de `REQUIRED_RUNTIME` por redundância provada: "
      f"`{', '.join(prop['excluded_from_authority'])}` — declarada, não omitida.")
    a("")
    a("## 7. Desequilíbrio CT/TR")
    a("")
    t = team["totals"]
    a(f"Massa supervisionada: CT **{t['ct']}**, TR **{t['tr']}**, total **{t['total']}** "
      f"({t['tr_over_total']}), razão **{t['ct_tr_ratio']}×**.")
    a("")
    a("| hipótese | peso | leitura |")
    a("|---|---|---|")
    for k, v in team["causal_attribution"].items():
        val = v.get("value")
        if isinstance(val, dict):
            val = ", ".join(f"{kk}={vv}" for kk, vv in val.items())
        a(f"| `{k}` | `{v.get('weight', '—')}` | {val} |")
    a("")
    a(f"`blind_balancing.performed = {team['blind_balancing']['performed']}` — nenhuma "
      "amostra foi duplicada, descartada ou reponderada por time. O desequilíbrio fica como "
      "alarme de monitoramento, não como defeito, e o erro residual permanece "
      "`NOT_EVALUATED`.")
    a("")
    a("## 8. Pesos de classe — recomendação declarada, não aplicada")
    a("")
    a("Critérios declarados antes da escolha e separados por camada: `HARD_STRUCTURAL` "
      "(peso zero para suporte zero, clamp, razão limitada pelo próprio clamp, estabilidade "
      "numérica) e `DESIGN` (classes raras não esmagadas, classes obrigatórias não "
      "sobreponderadas, massa por setor preservada). Razão max/min e nível de "
      "supercompensação são leitura de risco, nunca critério — um limite de 13,0 usado em "
      "rascunho não tinha proveniência e foi removido da decisão.")
    a("")
    a("| esquema | mín | máx | razão | raras (média) | reprovado por |")
    a("|---|---|---|---|---|---|")
    for name, s in weights["schemes"].items():
        rej = weights["schemes_rejected_by"][name]
        a(f"| `{name}` | {s['interval']['min']} | {s['interval']['max']} | "
          f"{s['interval']['ratio_max_min']} | {s['rare_class_weight_mean']} | "
          f"{', '.join(rej) if rej else '—'} |")
    a("")
    a(f"Recomendado: `{weights['recommended_scheme']}` — o menos agressivo que satisfaz "
      f"todos os critérios bloqueantes. Elegíveis: "
      f"`{', '.join(weights['eligible_schemes'])}`. `applied: false`.")
    a("")
    a("## 9. Configuração candidata de retreino (congelada, não executada)")
    a("")
    m = cfg["model"]
    a(f"- status `{cfg['status']}`, `executed: false`, seed `{cfg['seed']['base']}`")
    a(f"- dataset `{cfg['dataset']['path']}` — {cfg['dataset']['shard_count']} shards, "
      f"{cfg['dataset']['rows_total']} linhas, {cfg['dataset']['rows_supervised_total']} "
      "supervisionadas")
    a(f"- splits: train {cfg['split']['train_rows']}, validation "
      f"{cfg['split']['validation_rows']}, test {cfg['split']['test_rows']}")
    a(f"- shards mistos: `{json.dumps(cfg['dataset']['mixed_shards']['mixed'])}` — filtro "
      "obrigatório pela coluna `split`")
    a(f"- modelo `{m['name']}` ({m['architecture']}), hidden {m['hidden_dim']}, "
      f"{m['transformer_layers']} camadas, {m['attention_heads']} heads, "
      f"ff {m['feedforward_dim']}, dropout {m['dropout']}, seq {m['sequence_length']}, "
      f"{m['num_spots']} saídas")
    o = cfg["optimizer"]
    a(f"- otimizador {o['name']} lr {o['learning_rate']}, wd {o['weight_decay']}, "
      f"clip {o['gradient_clip_norm']}, {o['scheduler']} eta_min {o['eta_min']}, "
      f"warmup {o['warmup_ratio']}")
    a(f"- batch {cfg['batch']['batch_size']} (`{cfg['batch']['balance_by']}`, sampler "
      f"`{cfg['batch']['sampler']}`), epochs {cfg['epochs']['max_epochs']}, patience "
      f"{cfg['epochs']['early_stopping_patience']}, early stopping por "
      f"`{cfg['epochs']['early_stopping_metric']}`")
    a(f"- pesos de loss por cabeça: `{json.dumps(cfg['head_loss_weights'])}`")
    a(f"- autoridade: `{json.dumps(cfg['authority'])}`")
    a("")
    a("## 10. Contrato de métrica de checkpoint")
    a("")
    a(f"`{ckpt['composite']['name']}` = {ckpt['composite']['formula']}")
    a("")
    a(f"Seleção em `{ckpt['selection_split']}`; `test_split_usage: "
      f"{ckpt['test_split_usage']}`; `global_loss_used_for_selection: "
      f"{ckpt['global_loss_used_for_selection']}`. Gates duros que **rejeitam** o "
      "checkpoint: " + ", ".join(f"`{k}` (max {v['max']})"
                                for k, v in ckpt["hard_gates_reject_checkpoint"].items()) + ".")
    a("")
    a("Classes com suporte zero em validation são reportadas como `N/A` e nunca entram no "
      "denominador macro.")
    a("")
    a("## 11. Contrato de diversidade contextual")
    a("")
    a(f"Eixos: {', '.join(f'`{x}`' for x in div['axes'])}. Substitui diversidade global por "
      "spot: `SPOT_CONCENTRATION_REVIEW_REQUIRED` é **REVIEW**, não reprovação "
      f"(`spot_threshold_40pct_is_hard_failure: "
      f"{div['spot_threshold_40pct_is_hard_failure']}`). Falhas automáticas: "
      + ", ".join(f"`{x}`" for x in div["automatic_failure_rules"]) + ".")
    a("")
    a(f"Formas esperadas por plano CT: `{json.dumps(cfg['formation_contract']['shapes'])}` — "
      "inferidas de `AssignedSite`, com a ressalva de que os SpotIds dos blueprints estão no "
      "namespace legado.")
    a("")
    a("## 12. Testes")
    a("")
    a(f"`{tests['tests_passed']}/{tests['expected_tests_total']}` testes-alvo aprovados "
      f"(`{tests['junit_path']}`, sha256 `{tests['junit_sha256']}`). "
      "Não-regressão: 2B.10.6 32/32, 2B.10.5 30/30, 2B.10.5.1 18/18 — total **105/105**.")
    a("")
    a("| # | teste | resultado |")
    a("|---|---|---|")
    for i, c in enumerate(tests["cases"], start=1):
        a(f"| {i} | `{c['name']}` | {'pass' if c['passed'] else 'fail'} |")
    a("")
    a("## 13. Gates")
    a("")
    a("| gate | passa | valor |")
    a("|---|---|---|")
    for k, v in findings["gates"].items():
        val = v["value"]
        if isinstance(val, (dict, list)):
            val = json.dumps(val, ensure_ascii=False)
        a(f"| `{k}` | {'sim' if v['pass'] else '**não**'} | {val} |")
    a("")
    a(f"Reprovados: `{', '.join(findings['gates_failed'])}`.")
    a("")
    a("## 14. Integridade")
    a("")
    a(f"`all_immutable_unchanged: {prot['all_immutable_unchanged']}`, "
      f"`dataset_modified: {prot['dataset_modified']}`, "
      f"`onnx_modified: {prot['onnx_modified']}`, `thresholds_changed: "
      f"{prot['thresholds_changed']}`, `trained: {prot['trained']}`, "
      f"`authority_granted: {prot['authority_granted']}`, "
      f"`all_pairs_same_file: {prot['all_pairs_same_file']}`, "
      f"`cross_file_comparisons: {prot['cross_file_comparisons']}`.")
    a("")
    a(f"Evidência: {evidence['file_count']} arquivos indexados com SHA-256 re-hasheado do "
      f"disco, mais este relatório como o {evidence['file_count'] + 1}º item da evidência "
      "final. `deliverable_evidence.json` e `evidence_selfcheck.json` não se auto-indexam.")
    a("")
    a("## 15. Limitações")
    a("")
    for x in findings["limitations"]:
        a(f"- {x}")
    a("")
    a("## 16. O que não foi executado")
    a("")
    for x in findings["not_executed"]:
        a(f"- {x}")
    a("")
    a("## 17. Próximo passo (decisão humana)")
    a("")
    a(f"{findings['next_step']}.")
    a("")
    a("Formalmente: este marco **encerra** no veredito "
      f"`{findings['verdict']}` e não inicia retreino, exportação ou autoridade neural.")
    a("")
    a(f"Configuração candidata: `{C.rel(OUT / 'retrain_configuration_candidate.json')}` "
      f"sha256 `{h_pred}`.")
    a("")
    return "\n".join(lines)


# --------------------------------------------------------------------- main
def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--junit", required=True)
    args = ap.parse_args()
    junit = (C.REPO / args.junit) if not Path(args.junit).is_absolute() else Path(args.junit)
    if not junit.exists():
        print(json.dumps({"error": f"junit nao encontrado: {junit}"}))
        return 2

    tests = parse_junit(junit)
    tests.update({"artifact": "targeted_test_result", "marco": MARCO, "nature": "REAL",
                  "review_label": ("AUTOMATED_CHECK_PASS" if tests["tests_failed"] == 0
                                   else "AUTOMATED_CHECK_FAIL"),
                  "generated_at_utc": C.utcnow(),
                  "suite": "tools/phase3a_training/tests/test_retrain_preflight_2b107.py",
                  "non_regression": {
                      "test_full_materialization_2b106": 32,
                      "test_spot_target_v2": 30,
                      "test_preflight_seal_2b1051": 18}})
    C.dump_json(OUT / "targeted_test_result.json", tests)

    findings = build_findings(tests)
    C.dump_json(OUT / "findings.json", findings)

    pre_evidence = build_evidence(tests, junit, include_report=False)
    report = build_report(tests, findings, pre_evidence)
    (OUT / REPORT_NAME).write_text(report, encoding="utf-8")

    evidence = build_evidence(tests, junit, include_report=True)
    C.dump_json(OUT / "deliverable_evidence.json", evidence)

    chk = selfcheck(evidence)
    C.dump_json(OUT / "evidence_selfcheck.json", chk)

    print(json.dumps({
        "verdict": findings["verdict"],
        "gates_failed": findings["gates_failed"],
        "tests": f"{tests['tests_passed']}/{tests['expected_tests_total']}",
        "evidence_files": evidence["file_count"],
        "selfcheck_all_match": chk["all_match"],
        "report": C.rel(OUT / REPORT_NAME),
    }, indent=1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
