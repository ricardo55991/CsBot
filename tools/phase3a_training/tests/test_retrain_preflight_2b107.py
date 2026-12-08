"""Testes do pre-flight 2B.10.7 (triagem de cobertura e mascaras de classe).

Escopo: provar, sem treinar, que (a) as 10 classes fracas foram classificadas,
(b) suporte zero nao entra em loss nem em autoridade, (c) as tres mascaras sao
distintas, (d) pesos usam apenas train, (e) dataset/piloto/ONNX permanecem
inalterados.

Nada aqui treina, exporta ONNX, escreve no dataset ou concede autoridade.
"""
from __future__ import annotations

import hashlib
import json
import sys
from functools import lru_cache
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[3]
TOOLS = REPO / "tools" / "phase3a_training"
if str(TOOLS) not in sys.path:
    sys.path.insert(0, str(TOOLS))

import preflight_2b107_common as C  # noqa: E402
import build_retrain_preflight_2b107 as B  # noqa: E402

OUT = C.OUT
ZERO_CLASSES = ("tr_b_forest_hold_short", "tr_b_forest_hold_market")
SIX_CRITERIA = ("same_side", "same_sector", "same_semantic_type", "same_context",
                "same_entry", "role_coverage")


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


@lru_cache(maxsize=1)
def load(name: str) -> dict:
    return json.loads((OUT / name).read_text(encoding="utf-8"))


@lru_cache(maxsize=1)
def catalog() -> list[dict]:
    return C.load_catalog()


@lru_cache(maxsize=1)
def supports() -> dict:
    return C.load_supports(catalog())


@lru_cache(maxsize=1)
def audit_by_id() -> dict[str, dict]:
    return {e["spot_id"]: e for e in load("weak_class_audit.json")["classes"]}


def mask_of(name: str) -> list[int]:
    return list(load(name)["mask"])


def per_class(name: str) -> dict[str, dict]:
    return {e["spot_id"]: e for e in load(name)["per_class"]}


# ---------------------------------------------------------------- 01
def test_01_all_weak_classes_are_classified():
    a = load("weak_class_audit.json")
    allowed = {"REQUIRED_RUNTIME", "REQUIRED_RARE_CONTEXT", "REDUNDANT_SEMANTIC",
               "LEGACY_NAMESPACE", "UNSUPERVISED_BUT_RETAINED",
               "INVALID_FOR_CURRENT_AUTHORITY_SCOPE"}
    ids = [e["spot_id"] for e in a["classes"]]
    assert a["unclassified"] == []
    assert set(ids) == set(C.WEAK_ALL)
    assert len(ids) == 10
    for e in a["classes"]:
        assert e["class"] in allowed, e["spot_id"]
        assert e["classification_rule"].startswith("R")
    assert sum(a["classification_counts"].values()) == 10


# ---------------------------------------------------------------- 02
def test_02_zero_support_classes_are_excluded_from_training_loss():
    sup = per_class("supervised_training_mask.json")
    weights = load("class_weight_recommendation.json")["schemes"]
    for cid in ZERO_CLASSES:
        e = audit_by_id()[cid]
        assert e["train_support"] == 0
        assert e["validation_support"] == 0
        assert e["test_support"] == 0
        assert sup[cid]["mask"] == 0
        assert sup[cid]["train_support"] == 0
        for scheme, s in weights.items():
            assert s["zero_support_weight"][cid] == 0.0, (scheme, cid)
    # nao ha peso nao-zero em nenhuma das 53 para as classes sem suporte
    idx = {c["spot_id"]: c["index"] for c in catalog()}
    for scheme, s in weights.items():
        for cid in ZERO_CLASSES:
            assert s["weights"][idx[cid]] == 0.0, (scheme, cid)


# ---------------------------------------------------------------- 03
def test_03_zero_support_classes_are_excluded_from_authority():
    can = per_class("authoritative_canary_mask.json")
    for cid in ZERO_CLASSES:
        assert can[cid]["mask"] == 0
        assert "train 0" in can[cid]["reason"]
    prop = load("revised_coverage_gate_proposal.json")
    assert prop["acceptance_checks"]["no_required_runtime_with_zero_support"]["pass"] is False
    assert prop["acceptance_checks"]["no_required_runtime_with_zero_support"]["failing"] == [
        "tr_b_forest_hold_market"]
    assert prop["status"] == "PROPOSED_NOT_ACCEPTED"
    assert prop["applied"] is False


# ---------------------------------------------------------------- 04
def test_04_fifty_three_output_indices_remain_stable():
    order = [c["spot_id"] for c in catalog()]
    assert len(order) == 53
    for name in ("supervised_training_mask.json", "runtime_candidate_mask.json",
                 "authoritative_canary_mask.json"):
        m = load(name)
        assert m["class_order"] == order
        assert m["class_count"] == 53
        assert len(m["mask"]) == 53
        assert [e["index"] for e in m["per_class"]] == list(range(53))
    cfg = load("retrain_configuration_candidate.json")
    assert cfg["dataset"]["class_order"] == order
    assert cfg["dataset"]["shard_count"] == 37


# ---------------------------------------------------------------- 05
def test_05_training_mask_differs_from_runtime_mask():
    sup, run = mask_of("supervised_training_mask.json"), mask_of("runtime_candidate_mask.json")
    assert sup != run
    hamming = sum(1 for a, b in zip(sup, run) if a != b)
    assert hamming == 2
    ind = load("revised_coverage_gate_proposal.json")["mask_independence"]
    assert ind["supervised_not_equal_runtime"] is True
    assert ind["hamming_supervised_vs_runtime"] == hamming
    # as 2 diferencas sao exatamente as classes sem suporte
    order = [c["spot_id"] for c in catalog()]
    diff = {order[i] for i, (a, b) in enumerate(zip(sup, run)) if a != b}
    assert diff == set(ZERO_CLASSES)


# ---------------------------------------------------------------- 06
def test_06_runtime_mask_differs_from_authority_mask():
    run, can = mask_of("runtime_candidate_mask.json"), mask_of("authoritative_canary_mask.json")
    assert run != can
    hamming = sum(1 for a, b in zip(run, can) if a != b)
    assert hamming > 0
    ind = load("revised_coverage_gate_proposal.json")["mask_independence"]
    assert ind["runtime_not_equal_authority"] is True
    assert ind["hamming_runtime_vs_authority"] == hamming
    assert ind["supervised_not_equal_authority"] is True
    # a mascara de runtime nao pode ser mais restritiva que a de autoridade
    assert all(c <= r for c, r in zip(can, run))


# ---------------------------------------------------------------- 07
def test_07_required_runtime_class_cannot_have_zero_train_support():
    prop = load("revised_coverage_gate_proposal.json")
    chk = prop["acceptance_checks"]["no_required_runtime_with_zero_support"]
    assert chk["pass"] is False
    assert chk["value"]["required"] == len(prop["families"]["RequiredClassCoverage"]["classes"])
    assert chk["value"]["zero"] == 1
    assert chk["failing"] == ["tr_b_forest_hold_market"]
    assert prop["blocking_reasons"] == [
        "required_runtime_train_coverage_100pct",
        "required_runtime_validation_coverage_100pct",
        "no_required_runtime_with_zero_support"]
    assert prop["post_hoc_relaxation"] is False
    assert prop["accepted"] is False


# ---------------------------------------------------------------- 08
def test_08_canary_class_requires_minimum_train_support():
    sup = per_class("supervised_training_mask.json")
    can = load("authoritative_canary_mask.json")
    active = [e for e in can["per_class"] if e["mask"] == 1]
    assert active
    for e in active:
        assert e["train_support"] >= C.MIN_TRAIN_SUPPORT_CANARY, e["spot_id"]
        assert sup[e["spot_id"]]["mask"] == 1
    prop = load("revised_coverage_gate_proposal.json")
    assert prop["acceptance_checks"]["canary_train_support_ge_25"]["pass"] is True


# ---------------------------------------------------------------- 09
def test_09_canary_class_requires_validation_support():
    can = load("authoritative_canary_mask.json")
    active = [e for e in can["per_class"] if e["mask"] == 1]
    for e in active:
        assert e["validation_support"] >= C.MIN_VAL_SUPPORT_CANARY, e["spot_id"]
    prop = load("revised_coverage_gate_proposal.json")
    assert prop["acceptance_checks"]["canary_validation_support_ge_5"]["pass"] is True


# ---------------------------------------------------------------- 10
def test_10_rare_required_class_is_not_removed_silently():
    order = [c["spot_id"] for c in catalog()]
    for cid in C.WEAK_ALL:
        assert cid in order
        for name in ("supervised_training_mask.json", "runtime_candidate_mask.json",
                     "authoritative_canary_mask.json"):
            assert cid in json.dumps(load(name)), (cid, name)
        e = audit_by_id()[cid]
        assert e["train_support"] is not None and e["validation_support"] is not None
        assert e["test_support"] is not None
    tac = load("weak_class_tactical_necessity.json")
    assert tac["no_weak_class_excluded_by_low_support_alone"] is True
    assert len(tac["entries"]) == 10
    prop = load("revised_coverage_gate_proposal.json")
    assert prop["acceptance_checks"]["no_class_removed_from_53_contract"]["value"] == {
        "class_count": 53, "indices_removed": 0}
    # a unica classe da allowlist retirada de REQUIRED_RUNTIME e declarada, nao omitida
    assert prop["excluded_from_authority"] == ["tr_b_forest_hold_short"]
    assert audit_by_id()["tr_b_forest_hold_short"]["class"] == "REDUNDANT_SEMANTIC"


# ---------------------------------------------------------------- 11
def test_11_semantic_redundancy_requires_tactical_evidence():
    nb = load("weak_class_semantic_neighbors.json")
    proven = []
    for e in nb["entries"]:
        red = e["redundancy"]
        if not red["proven"]:
            continue
        proven.append(e["spot_id"])
        winner = next(c for c in red["candidates"] if c["candidate"] == red["covering_spot"])
        assert all(winner[k] is True for k in SIX_CRITERIA), e["spot_id"]
        assert winner["criteria_met"] == 6
        assert winner["all_six_met"] is True
        assert winner["covers_function"] is True
        assert winner["candidate_absorbs_support"] is True
        assert red["missing_criteria_and_best_candidate"]["missing"] == []
    assert proven == nb["redundancy_proven"]
    assert len(proven) == 1
    assert "proximidade fisica isolada nunca produz" in nb["policy"]
    # toda classe provada redundante tambem esta classificada como tal
    for cid in proven:
        assert audit_by_id()[cid]["class"] == "REDUNDANT_SEMANTIC"


# ---------------------------------------------------------------- 12
def test_12_physical_proximity_alone_does_not_prove_redundancy():
    nb = load("weak_class_semantic_neighbors.json")
    cases = []
    for e in nb["entries"]:
        for c in e["redundancy"]["candidates"]:
            if c["distance_units"] <= C.TOLERANCE_UNITS and c["all_six_met"] is False:
                cases.append((e["spot_id"], c["candidate"], c["distance_units"],
                              [k for k in SIX_CRITERIA if not c[k]]))
    assert cases, "nenhum contraexemplo de proximidade isolada encontrado"
    # caso canonico: bench_hold_apps a 75.1 u nao absorve a classe (same_entry False)
    assert any(cid == "tr_b_forest_hold_short" and cand == "b_forest_bench_hold_apps"
               and fails == ["same_entry"] for cid, cand, _d, fails in cases)
    # nenhum contraexemplo pode ter sido promovido a redundante
    for e in nb["entries"]:
        if not e["redundancy"]["proven"]:
            assert e["redundancy"]["covering_spot"] is None
    assert "proximidade" in nb["policy"]


# ---------------------------------------------------------------- 13
def test_13_prefix_does_not_define_class_validity():
    cat = catalog()
    prefix_side = {}
    for c in cat:
        sid = c["spot_id"]
        if sid.startswith("ct_"):
            prefix_side[sid] = "CT"
        elif sid.startswith("tr_"):
            prefix_side[sid] = "TR"
        else:
            prefix_side[sid] = None
    no_prefix = sorted(s for s, v in prefix_side.items() if v is None)
    # 25 das 53 classes nao tem prefixo ct_/tr_: um prefixo nao pode definir validade
    assert len(no_prefix) == 25
    assert no_prefix[0].startswith(("a_", "b_", "mid_"))
    # mesmo radical, lados diferentes: b_van_behind_bomb_hold=TR e b_van_behind_apps_hold=CT
    assert prefix_side["b_van_behind_bomb_hold"] is None and c_side("b_van_behind_bomb_hold") == "TR"
    assert prefix_side["b_van_behind_apps_hold"] is None and c_side("b_van_behind_apps_hold") == "CT"
    # a_palace_balcony_tr tem lado TR por catalog.side, nao por prefixo
    assert prefix_side["a_palace_balcony_tr"] is None and c_side("a_palace_balcony_tr") == "TR"
    # os tres lados existem entre as classes sem prefixo
    assert {c_side(s) for s in no_prefix} == {"CT", "TR", "ANY"}
    # nenhuma regra de classificacao usa prefixo e todas as 53 permanecem
    a = load("weak_class_audit.json")
    assert all("PREFIX" not in e["classification_rule"] for e in a["classes"])
    for e in a["classes"]:
        assert e["catalog_side"] in ("CT", "TR", "ANY")
        assert e["semantic_team_side"] in ("CT", "TR", "ANY")
    for name in ("supervised_training_mask.json", "runtime_candidate_mask.json",
                 "authoritative_canary_mask.json"):
        assert load(name)["class_count"] == 53


def c_side(spot_id: str) -> str:
    return next(c["catalog_side"] for c in catalog() if c["spot_id"] == spot_id)


# ---------------------------------------------------------------- 14
def test_14_test_split_does_not_influence_weights():
    w = load("class_weight_recommendation.json")
    assert w["source_split"] == "train"
    assert w["test_rows_used"] == 0
    sim = json.loads((C.FULL_RUN / "class_weight_simulation_full.json").read_text(encoding="utf-8"))
    assert sim["test_rows_used"] == 0
    assert sim["source_split"] == "train"
    assert w["simulation_source"]["sha256"] == sha256(C.FULL_RUN / "class_weight_simulation_full.json")
    cfg = load("retrain_configuration_candidate.json")
    assert cfg["checkpoint_metric"] == "checkpoint_metric_contract.json"
    assert cfg["executed"] is False


# ---------------------------------------------------------------- 15
def test_15_validation_does_not_influence_weights():
    w = load("class_weight_recommendation.json")
    assert w["validation_rows_used"] == 0
    tot = sum(supports()["per_split"]["train"])
    assert w["rows_train_supervised"] == tot == 51598
    sim = json.loads((C.FULL_RUN / "class_weight_simulation_full.json").read_text(encoding="utf-8"))
    assert sim["validation_rows_used"] == 0
    assert sim["rows_used"] == tot


# ---------------------------------------------------------------- 16
def test_16_zero_support_class_receives_zero_weight():
    w = load("class_weight_recommendation.json")
    for scheme, s in w["schemes"].items():
        assert s["zero_support_weight"] == {cid: 0.0 for cid in ZERO_CLASSES}
        assert w["criteria_declared_before_selection"]["zero_support_weight_is_zero"][scheme] is True
        assert s["numerical_stability"]["all_finite"] is True
    assert w["zero_support_policy"]["weight"] == 0.0
    assert w["zero_support_policy"]["loss_mask"] is False


# ---------------------------------------------------------------- 17
def test_17_weight_clamp_remains_within_quarter_and_eight():
    w = load("class_weight_recommendation.json")
    assert tuple(w["clamp"]) == (0.25, 8.0) == tuple(C.WEIGHT_CLAMP)
    for scheme, s in w["schemes"].items():
        for v in s["weights"]:
            assert v == 0.0 or 0.25 <= v <= 8.0, (scheme, v)
        assert s["interval"]["min"] >= 0.25
        assert s["interval"]["max"] <= 8.0
        assert w["criteria_declared_before_selection"]["clamp_respected"][scheme] is True
    assert w["recommended_scheme"] == "inverse_sqrt_frequency"
    assert w["applied"] is False
    assert w["selection"] == "RECOMMENDED_NOT_APPLIED"


# ---------------------------------------------------------------- 18
def test_18_ct_tr_imbalance_is_audited_not_blindly_balanced():
    t = load("team_supervision_imbalance_analysis.json")
    assert t["totals"]["ct"] == 59239
    assert t["totals"]["tr"] == 14804
    assert t["totals"]["ct"] + t["totals"]["tr"] == 74043
    assert t["totals"]["total"] == 74043
    assert t["blind_balancing"]["performed"] is False
    for key in ("A_class_availability", "B_observed_mass_by_side", "C_demo_availability",
                "D_active_class_width", "E_segmentation_dwell", "F_residual_error"):
        assert key in t["causal_attribution"]
    assert t["causal_attribution"]["F_residual_error"]["value"] == "NOT_EVALUATED"
    assert t["causal_attribution"]["B_observed_mass_by_side"]["weight"] == "PRIMARY"
    # massas por lado fecham com o total
    bs = t["by_side_catalog"]
    assert bs["ct_mass_on_ct_only"] + bs["ct_mass_on_any"] == 59239
    assert bs["tr_mass_on_tr_only"] + bs["tr_mass_on_any"] == 14804
    assert bs["ct_mass_on_any"] + bs["tr_mass_on_any"] == t["causal_attribution"][
        "B_observed_mass_by_side"]["value"]["any_mass"]
    assert "duplicada" in t["blind_balancing"]["policy"]


# ---------------------------------------------------------------- 19
def test_19_checkpoint_selection_does_not_use_test():
    c = load("checkpoint_metric_contract.json")
    assert c["selection_split"] == "validation"
    assert c["test_split_usage"] == "FORBIDDEN"
    assert c["final_holdout_usage"] == "FORBIDDEN"
    assert c["global_loss_used_for_selection"] is False
    assert c["hard_gates_reject_checkpoint"]["test_split_touched"]["max"] == 0
    assert c["hard_gates_reject_checkpoint"]["side_invalid_rate"]["max"] == 0.0
    assert c["hard_gates_reject_checkpoint"]["sector_spot_mismatch_rate"]["max"] == 0.0
    assert c["composite"]["declared_before_observing_results"] is True


# ---------------------------------------------------------------- 20
def test_20_required_class_metrics_are_included():
    c = load("checkpoint_metric_contract.json")
    m = c["metrics"]
    assert "required_class_recall" in m
    assert m["required_class_recall"]["weight"] > 0
    assert "required_class_recall" in c["composite"]["formula"]
    assert m["spot_mrr"]["denominator"] == "todas as linhas supervisionadas"
    total = sum(v["weight"] for v in m.values())
    assert abs(total - 1.0) < 1e-9
    assert c["composite"]["sum_of_weights"] == 1.0
    assert m["spot_macro_f1"]["zero_support"] == "N/A"


# ---------------------------------------------------------------- 21
def test_21_contextual_diversity_uses_plan_and_role():
    d = load("contextual_diversity_evaluation_contract.json")
    for axis in ("plan", "sector", "role", "stage", "formation"):
        assert axis in d["axes"]
    assert "expected_distribution" in d["per_plan"]["ct"]
    assert "target_site" in d["per_plan"]["tr"]
    assert d["per_formation"]["shapes"]
    assert sum(d["per_formation"]["shapes"].values()) == 7
    f = load("formation_expected_distribution.json")
    assert f["shapes_found"] == d["per_formation"]["shapes"]
    assert len(f["ct_plans"]) == 7
    assert "namespace legado" in f["caveat"]


# ---------------------------------------------------------------- 22
def test_22_spot_concentration_is_review_not_automatic_failure():
    d = load("contextual_diversity_evaluation_contract.json")
    assert d["spot_threshold_40pct_is_hard_failure"] is False
    assert d["alarms"]["SPOT_CONCENTRATION_REVIEW_REQUIRED"]["effect"].startswith("REVIEW")
    assert d["automatic_failure_rules"] == ["sector_spot_mismatch", "side_invalid"]
    assert "spot_concentration_above_40pct" in d["non_failure_rules"]
    assert d["alarms"]["SECTOR_SPOT_MISMATCH"]["effect"] == "FAIL"
    assert d["alarms"]["SIDE_INVALID"]["effect"] == "FAIL"


# ---------------------------------------------------------------- 23
def test_23_original_dataset_remains_unchanged():
    prot = load("protected_hashes.json")
    by_key = {e["key"]: e for e in prot["entries"]}
    assert by_key["pilot_parquet"]["sha256"] == C.PILOT_SHA
    assert by_key["pilot_sealed_parquet"]["sha256"] == C.SEALED_SHA
    assert by_key["pilot_parquet"]["matches_expected"] is True
    assert by_key["pilot_sealed_parquet"]["matches_expected"] is True
    assert sha256(REPO / by_key["pilot_parquet"]["path"]) == C.PILOT_SHA
    assert sha256(REPO / by_key["pilot_sealed_parquet"]["path"]) == C.SEALED_SHA
    assert prot["dataset_modified"] is False
    assert prot["all_pairs_same_file"] is True
    assert prot["cross_file_comparisons"] == 0


# ---------------------------------------------------------------- 24
def test_24_full_v2_dataset_remains_unchanged():
    prot = load("protected_hashes.json")
    by_key = {e["key"]: e for e in prot["entries"]}
    man_entry = by_key["full_materialization_manifest"]
    assert man_entry["matches_expected"] is True or man_entry["exists"] is True
    man = json.loads((C.FULL_RUN / "full_materialization_manifest.json").read_text(encoding="utf-8"))
    assert man["shard_count"] == 37
    assert man["shard_rows_sum"] == 1213311
    assert man["shard_supervised_sum"] == 74043
    assert man["all_shards_hashed"] is True
    assert len(list(C.FULL.glob("shard_*.parquet"))) == 37
    for s in man["shards"]:
        p = REPO / s["path"]
        assert p.exists(), s["path"]
        assert p.stat().st_size == s["bytes"], s["path"]
        assert sha256(p) == s["sha256"], s["path"]
    assert prot["all_immutable_unchanged"] is True


# ---------------------------------------------------------------- 25
def test_25_existing_onnx_remains_unchanged():
    prot = load("protected_hashes.json")
    by_key = {e["key"]: e for e in prot["entries"]}
    assert by_key["onnx"]["sha256"] == C.ONNX_SHA
    assert by_key["onnx_data"]["sha256"] == C.ONNX_DATA_SHA
    assert by_key["onnx"]["matches_expected"] is True
    assert by_key["onnx_data"]["matches_expected"] is True
    assert sha256(C.ONNX) == C.ONNX_SHA
    assert sha256(C.ONNX_DATA) == C.ONNX_DATA_SHA
    assert prot["onnx_modified"] is False
    assert prot["trained"] is False
    assert prot["authority_granted"] is False
    assert prot["thresholds_changed"] is False
