"""MARCO 2B.10.5 — 30 testes obrigatorios do contrato de target de spot V2.

Os testes marcados SINTETICO usam series artificiais para provar a logica de
extracao; os marcados PILOTO leem o parquet do piloto e os artefatos de contrato.
Nenhum teste le ou escreve no split de test.
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
from pathlib import Path

import numpy as np
import pytest

REPO = Path(__file__).resolve().parents[3]
MODULE_PATH = REPO / "tools" / "phase3a_training" / "materialize_spot_target_v2.py"
RUN_DIR = REPO / "training_runs" / "positioning_v2_real_temporal" / "spot_target_repair_v1"
PILOT_PARQUET = (REPO / "datasets" / "mirage_v2" / "positioning_v2_spot_target_v2" / "pilot"
                 / "pilot_spot_target_v2.parquet")


def _load_module():
    spec = importlib.util.spec_from_file_location("st2", MODULE_PATH)
    mod = importlib.util.module_from_spec(spec)
    assert spec.loader is not None
    spec.loader.exec_module(mod)
    return mod


@pytest.fixture(scope="session")
def m():
    return _load_module()


@pytest.fixture(scope="session")
def catalog(m):
    return m.Catalog()


@pytest.fixture(scope="session")
def rows():
    import pyarrow.parquet as pq
    return pq.read_table(PILOT_PARQUET).to_pylist()


@pytest.fixture(scope="session")
def art():
    def load(name):
        return json.loads((RUN_DIR / name).read_text(encoding="utf-8"))
    return load


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


# ---------------------------------------------------------------- 1..4 side rules
def test_01_ct_cannot_receive_tr_side_spot_target(m, rows, catalog):
    assert m.side_compatible("CT", "TR") is False
    bad = [
        r for r in rows
        if r["team"] == "CT" and r["NextSpotLossMask"] and r["NextTacticalSpotIndex"] >= 0
        and catalog.side[r["NextTacticalSpotIndex"]] == "TR"
    ]
    assert bad == [], f"{len(bad)} linhas CT com target TR"


def test_02_tr_cannot_receive_ct_side_spot_target(m, rows, catalog):
    assert m.side_compatible("TR", "CT") is False
    bad = [
        r for r in rows
        if r["team"] == "TR" and r["NextSpotLossMask"] and r["NextTacticalSpotIndex"] >= 0
        and catalog.side[r["NextTacticalSpotIndex"]] == "CT"
    ]
    assert bad == [], f"{len(bad)} linhas TR com target CT"


def test_03_any_side_spot_may_serve_either_team(m, catalog):
    assert m.side_compatible("CT", "ANY") is True
    assert m.side_compatible("TR", "ANY") is True
    any_spots = [catalog.ids[i] for i in range(catalog.n) if catalog.side[i] == "ANY"]
    assert len(any_spots) > 0
    used_by_ct = set()
    used_by_tr = set()
    import pyarrow.parquet as pq
    for r in pq.read_table(PILOT_PARQUET).to_pylist():
        if not r["NextSpotLossMask"] or r["NextTacticalSpotIndex"] < 0:
            continue
        if catalog.side[r["NextTacticalSpotIndex"]] != "ANY":
            continue
        (used_by_ct if r["team"] == "CT" else used_by_tr).add(r["NextTacticalSpotId"])
    assert used_by_ct & used_by_tr, "nenhum spot ANY serviu aos dois times no piloto"


def test_04_prefix_does_not_define_spot_side(m, catalog):
    # a_palace_deep_room tem catalog.side = TR e NAO tem prefixo tr_
    idx = catalog.index_by_id["a_palace_deep_room"]
    assert catalog.side[idx] == "TR"
    assert not catalog.ids[idx].startswith("tr_")
    assert m.side_compatible("TR", catalog.side[idx]) is True
    assert m.side_compatible("CT", catalog.side[idx]) is False
    # a_palace_balcony_tr idem
    idx2 = catalog.index_by_id["a_palace_balcony_tr"]
    assert catalog.side[idx2] == "TR"
    # e ct_retake_* tem side CT apesar do prefixo
    idx3 = catalog.index_by_id["ct_retake_a_vents_entry_jungle"]
    assert catalog.side[idx3] == "CT"
    # o contrato declara explicitamente que prefixo nao e autoridade
    side_contract = json.loads((RUN_DIR / "side_compatibility_contract.json").read_text(encoding="utf-8"))
    assert any("startswith" in x for x in side_contract["forbidden_rules"])


# ---------------------------------------------------------------- 5 current spot unmapped
def test_05_no_compatible_current_spot_produces_unmapped(m, catalog):
    # posicao exatamente sobre um spot TR, avaliada por um CT: nenhum candidato do lado
    # CT/ANY esta dentro de 180 u => UNMAPPED_POSITION (nunca substitui pelo lado oposto).
    # mid_top_mid_boxes (catalog.side = TR) e o spot TR mais isolado do mapa:
    # 1203.2 u do spot CT/ANY mais proximo, muito acima da tolerancia de 180 u.
    tr_idx = catalog.index_by_id["mid_top_mid_boxes"]
    assert catalog.side[tr_idx] == "TR"
    p = catalog.coords[tr_idx].reshape(1, 3)
    mask_ct = catalog.allowed_mask("CT")
    d2 = np.sum((catalog.coords[mask_ct] - p) ** 2, axis=1)
    best = float(np.sqrt(d2.min()))
    assert best > 180.0, (
        f"o spot TR escolhido tem vizinho CT/ANY a {best:.1f} u; escolha outro spot TR isolado"
    )
    # o oposto tambem vale: um spot CT isolado nao serve de CurrentSpot para TR
    assert m.side_compatible("CT", catalog.side[tr_idx]) is False
    rows = __import__("pyarrow.parquet", fromlist=["x"]).read_table(PILOT_PARQUET).to_pylist()
    # e no piloto, toda linha com CurrentSpot nao mapeado tem CurrentSpotId == UNMAPPED_POSITION
    bad = [r for r in rows if not r["CurrentSpotMapped"]
           and r["CurrentSpotId"] != "UNMAPPED_POSITION"]
    assert bad == []
    # e toda linha mapeada tem distancia <= tolerancia
    far = [r for r in rows if r["CurrentSpotMapped"]
           and r["CurrentSpotDistance"] > m.SPOT_TOLERANCE_UNITS]
    assert far == []


# ---------------------------------------------------------------- 6..8 temporal semantics
def test_06_current_spot_is_not_used_as_next_target(rows, art):
    sup = [r for r in rows if r["NextSpotLossMask"]]
    assert sup
    # garantia estrutural: o target e sempre MEDIDO em frame futuro, nunca copiado do frame atual
    assert all(r["NextTacticalSpotEntryFrame"] > r["label_frame"] for r in sup)
    # e o numero de casos em que o id coincide com o CurrentSpotId e medido, nao imposto
    ana = art("current_spot_vs_next_spot_analysis.json")
    assert ana["rows_with_next_target"] == len(sup)
    assert ana["rows_with_entry_frame_at_or_before_label"] == 0
    same = sum(1 for r in sup if r["NextTacticalSpotId"] == r["CurrentSpotId"])
    assert ana["next_equals_current"] == same
    assert same == 0 and ana["next_equals_current_fraction"] == "0/3035 (0.0000%)"
    # o contrato declara explicitamente a regra de origem (nao mascara o caso setor igual)
    contract = json.loads((RUN_DIR / "spot_target_contract_v2.json").read_text(encoding="utf-8"))
    assert contract["current_spot_is_context_only"] is True


def test_07_next_spot_comes_from_future_frame(m, rows):
    sup = [r for r in rows if r["NextSpotLossMask"]]
    min_offset = min(r["NextTacticalSpotEntryFrame"] - r["label_frame"] for r in sup)
    assert min_offset >= m.FUTURE_STEP_FRAMES
    assert all(r["NextTacticalSpotEntryFrame"] <= r["round_end_frame"] for r in sup)


def test_08_next_spot_remains_inside_same_round(rows):
    sup = [r for r in rows if r["NextSpotLossMask"]]
    assert all(r["round_start_frame"] <= r["NextTacticalSpotEntryFrame"] < r["round_end_frame"]
               for r in sup)
    # o scanner nunca ultrapassa o limite do round por construcao
    assert all(r["round_start_frame"] <= r["label_frame"] < r["round_end_frame"] for r in rows)


# ---------------------------------------------------------------- 9..11 synthetic scanner
def test_09_dead_player_stops_future_search(m):
    near = np.array([1, 1, 1, 2, 2, 2, 2, 2], dtype=np.int32)
    dist = np.full(8, 10.0, dtype=np.float32)
    alive = np.array([True, True, True, False, True, True, True, True])
    runs = m.scan_spot_runs(near, dist, alive, frame=0, limit=7, tolerance=180.0, step=1)
    assert [r["spot_idx"] for r in runs] == [1], runs


def test_10_minimum_dwell_is_required(m):
    near = np.array([5, 5, 5, 5, 5], dtype=np.int32)
    dist = np.full(5, 10.0, dtype=np.float32)
    alive = np.ones(5, dtype=bool)
    runs = m.scan_spot_runs(near, dist, alive, frame=0, limit=4, tolerance=180.0, step=1)
    assert len(runs) == 1
    # amostras em t = 1,2,3,4 -> 4 amostras, dwell = (4 - 1) + 1 = 4 frames
    assert runs[0]["n_samples"] == 4
    assert runs[0]["dwell_frames"] == 4
    tgt, reason = m.pick_target(runs, -1, None, "A", 10)
    assert tgt is None and reason == "DWELL_NOT_REACHED"


def test_11_transient_pass_does_not_create_target(m, catalog):
    # 1 amostra no spot 1 (passagem transitoria) e depois estabiliza no spot 2
    near = np.array([1, 1, 2, 2, 2, 2, 2, 2, 2], dtype=np.int32)
    dist = np.full(9, 10.0, dtype=np.float32)
    alive = np.ones(9, dtype=bool)
    runs = m.scan_spot_runs(near, dist, alive, frame=0, limit=8, tolerance=180.0, step=1)
    tgt, reason = m.pick_target(runs, -1, None, "A", 4)
    assert tgt is not None and tgt["spot_idx"] == 2
    assert tgt["dwell_frames"] == 7


# ---------------------------------------------------------------- 12..14 alignment
def test_12_next_spot_sector_matches_next_sector(rows, catalog):
    sup = [r for r in rows if r["NextSpotLossMask"]]
    mism = [r["sequence_id"] for r in sup
            if catalog.macro[r["NextTacticalSpotIndex"]] != r["next_sector"]]
    assert mism == [], f"{len(mism)} mismatches"


def test_13_dynamic_sector_cannot_supervise_future_spot(rows):
    assert [r for r in rows if r["NextSpotLossMask"] and r["next_sector"] == "DYNAMIC"] == []


def test_14_missing_future_spot_disables_loss(rows):
    bad = [r for r in rows
           if r["NextSpotSource"] == "NO_VALID_FUTURE_SPOT" and r["NextSpotLossMask"]]
    assert bad == []
    assert all(r["NextTacticalSpotId"] == "NO_VALID_FUTURE_SPOT"
               for r in rows if r["NextSpotSource"] == "NO_VALID_FUTURE_SPOT")


# ---------------------------------------------------------------- 15..17 overrides
def test_15_objective_override_requires_real_event(rows):
    obj = [r for r in rows if r["NextSpotSource"] == "OBJECTIVE_SPOT"]
    assert all(r["objective_event_present"] for r in obj), obj[:3]


def test_16_retake_clearance_is_not_generic_hold(rows):
    contract = json.loads((RUN_DIR / "spot_target_contract_v2.json").read_text(encoding="utf-8"))
    assert contract["retake_state_override_enabled"] is False
    bad = [r for r in rows
           if r["semantic_type"] == "CLEARANCE_WAYPOINT" and r["PositioningState"] == "HOLD"]
    assert bad == [], f"{len(bad)} clearance rotulado como HOLD"


def test_17_save_target_requires_physical_evidence(rows):
    contract = json.loads((RUN_DIR / "spot_target_contract_v2.json").read_text(encoding="utf-8"))
    assert contract["save_override_enabled"] is False
    assert [r for r in rows if r["NextSpotSource"] == "SAVE_SPOT"] == []


# ---------------------------------------------------------------- 18..21 weights / supports
def test_18_train_only_produces_class_weights(rows, art):
    w = art("class_weight_simulation.json")
    train_sup = sum(1 for r in rows if r["split"] == "train" and r["NextSpotLossMask"])
    assert w["provenance"] == "TRAIN_ONLY"
    assert w["train_rows_used"] == train_sup


def test_19_validation_does_not_produce_weights(art):
    w = art("class_weight_simulation.json")
    assert w["validation_rows_used"] == 0
    assert w["scope"].startswith("PILOT_TRAIN_SUBSET_ONLY")


def test_20_test_does_not_produce_weights(art, rows):
    w = art("class_weight_simulation.json")
    assert w["test_rows_used"] == 0
    assert [r for r in rows if r["split"] == "test"] == []
    manifest = art("spot_target_v2_pilot_manifest.json")
    assert manifest["scope"]["test_demos"] == 0


def test_21_zero_support_class_remains_unsupervised(art, rows, catalog):
    dist = art("spot_target_v2_pilot_distribution.json")
    zero = set(dist["zero_support"]["spots"])
    assert zero
    supervised = {r["NextTacticalSpotId"] for r in rows if r["NextSpotLossMask"]}
    assert not (zero & supervised)
    entries = {e["spot_id"]: e for e in dist["support_per_spot_53"]}
    assert all(entries[s]["status"] == "UNSUPERVISED_REAL_DATA" for s in zero)
    # buckets disjuntos somam exatamente as 53 classes
    b = dist["support_buckets_disjoint"]
    keys = ("zero", "support_1_24", "support_25_99", "support_100_499", "support_500_plus")
    assert sum(b[k]["count"] for k in keys) == 53
    assert b["zero"]["count"] == len(zero)
    # e as chaves support_lt_* sao cumulativas (incluem as classes com support 0)
    assert dist["support_lt_25"]["count"] == b["zero"]["count"] + b["support_1_24"]["count"]
    assert dist["support_lt_100"]["count"] == dist["support_lt_25"]["count"] + b["support_25_99"]["count"]
    assert dist["support_lt_500"]["count"] == (dist["support_lt_100"]["count"]
                                               + b["support_100_499"]["count"])
    assert all(entries[s]["supervised"] > 0 for s in entries if entries[s]["status"] == "SUPPORTED")


# ---------------------------------------------------------------- 22..24 immutable
def test_22_spot_order_remains_exactly_fifty_three(catalog, art):
    assert catalog.n == 53
    contract = art("spot_target_contract_v2.json")
    assert contract["catalog_class_count"] == 53
    assert contract["catalog_class_order"] == catalog.ids
    side = art("side_compatibility_contract.json")
    assert side["catalog_order_preserved"] == catalog.ids


def test_23_original_dataset_hashes_remain_unchanged(art):
    snap = art("input_snapshot.json")["files"]
    for key in ("shard_000", "shard_001", "shard_002", "shard_003", "shard_004", "shard_005",
                "dataset_dir_manifest", "supervised_spot_mask_v1", "spot_catalog_v3",
                "spot_semantic_classification", "map_profile_de_mirage",
                "canonical_temporal_splits_v1"):
        p = REPO / snap[key]["path"]
        assert p.exists(), key
        assert sha256_file(p) == snap[key]["sha256"], f"{key} mudou"
        assert snap[key]["size_bytes"] == p.stat().st_size


def test_24_onnx_hashes_remain_unchanged(art):
    snap = art("input_snapshot.json")["files"]
    for key in ("onnx", "onnx_data"):
        p = REPO / snap[key]["path"]
        assert sha256_file(p) == snap[key]["sha256"]


# ---------------------------------------------------------------- 25..28 accounting / leakage
def test_25_pilot_accounting_closes(art, rows):
    acc = art("spot_target_v2_pilot_manifest.json")["accounting"]
    assert acc["closure"] is True
    assert (acc["raw_candidates"]
            == acc["rejected_dead"] + acc["rejected_invalid_coords"]
            + acc["rejected_window_crosses_round"] + acc["materialized"])
    assert acc["materialized"] == len(rows)
    assert acc["supervised"] == sum(1 for r in rows if r["NextSpotLossMask"])
    # as linhas nao supervisionadas sao exatamente as declaradas sem target futuro
    unsupervised = [r for r in rows if not r["NextSpotLossMask"]]
    assert len(unsupervised) == acc["materialized"] - acc["supervised"]
    assert all(r["NextSpotSource"] == "NO_VALID_FUTURE_SPOT" for r in unsupervised)
    assert all(r["NextTacticalSpotId"] == "NO_VALID_FUTURE_SPOT" for r in unsupervised)
    assert all(r["NextTacticalSpotIndex"] == -1 for r in unsupervised)


def test_26_no_cross_split_leakage(art, rows):
    manifest = art("spot_target_v2_pilot_manifest.json")
    demo_split = {d["demo_id"]: d["split"] for d in manifest["demos"]}
    train = {d for d, s in demo_split.items() if s == "train"}
    val = {d for d, s in demo_split.items() if s == "validation"}
    assert not (train & val)
    assert all(demo_split[r["demo_id"]] == r["split"] for r in rows)
    assert all(r["demo_id"] in demo_split for r in rows)


def test_27_no_round_boundary_leakage(rows):
    # a janela de historia de 32 ticks nunca cruza a fronteira do round
    assert all(r["window_start_frame"] >= r["round_start_frame"] for r in rows)
    assert all(r["window_end_frame"] == r["label_frame"] for r in rows)
    assert all(r["window_end_frame"] < r["round_end_frame"] for r in rows)
    # e o target futuro nunca sai do round
    assert all(r["NextTacticalSpotEntryFrame"] < r["round_end_frame"]
               for r in rows if r["NextSpotLossMask"])


def test_28_provenance_exists_for_every_supervised_target(rows):
    sup = [r for r in rows if r["NextSpotLossMask"]]
    assert all(r["provenance"] == "REAL_DEMO_FUTURE_OBSERVATION" for r in sup)
    assert all(r["npz_sha256"] and len(r["npz_sha256"]) == 64 for r in sup)
    assert all(r["NextSpotSource"] in (
        "FUTURE_STABLE_SPOT", "OBJECTIVE_SPOT", "RETAKE_SPOT", "SAVE_SPOT",
        "NO_VALID_FUTURE_SPOT") for r in rows)


# ---------------------------------------------------------------- 29..30 honesty
def test_29_formation_catalog_does_not_pretend_to_be_demo_ground_truth(art):
    form = art("ct_formation_contract_v1.json")
    plan = art("plan_context_availability.json")
    assert "ground_truth_warning" in form and form["ground_truth_warning"]
    assert plan["real_formation_available"] is False
    assert plan["real_tactic_available"] is False
    assert plan["real_plan_site_available"] is False
    assert plan["inferred_stage_only"] is True
    assert plan["observed_tactic_ids"] == {"DEFAULT_TACTIC": 37938}
    # a frequencia do catalogo e a do dataset sao fontes separadas e nunca somadas
    assert form["frequency"]["runtime_frequency"] == "NOT_AVAILABLE_IN_THIS_MARCO"
    assert form["frequency"]["catalog_plans"] == 7
    assert "NAO autoriza afirmar" in form["frequency"]["note"]
    assert sum(form["frequency"]["dataset_frequency"]["train"].values()) == 532
    # os spots do catalogo C# nao resolvem para o catalogo canonico de 53 classes
    assert all("canonical_mapping_status" in p for p in form["plans"])
    assert form["plans"][0]["spots_present_in_canonical_catalog"] == 0
    assert form["plans"][0]["canonical_mapping_status"] == "PARTIALLY_UNRESOLVED_LEGACY_NAMESPACE"


def test_30_complementarity_requires_explicit_evidence(art):
    comp = art("mirage_ct_spot_complementarity_v1.json")
    assert comp["distance_is_not_complementarity"]
    assert comp["human_review_status"] == "HUMAN_REVIEW_REQUIRED"
    for pair in comp["pairs"]:
        assert pair["evidence_source"], pair
        assert pair["evidence_kind"] == "CODE_HARDCODED"
        for spot in pair["spots"]:
            assert spot["evidence_source"]
            assert spot["status"] in ("CODE_PROVEN", "HUMAN_REVIEW_REQUIRED_LEGACY_ID")
            for field in ("covered_entries", "primary_line", "secondary_line",
                          "redundant_partners", "conflicting_partners", "occupancy_radius"):
                assert field in spot
    legacy = [s for p in comp["pairs"] for s in p["spots"] if not s["in_canonical_catalog"]]
    assert all(s["canonical_sector"] is None for s in legacy)
    assert any(s["status"] == "HUMAN_REVIEW_REQUIRED_LEGACY_ID" for s in legacy)
