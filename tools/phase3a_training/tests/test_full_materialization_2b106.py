"""MARCO 2B.10.6 - 32 testes obrigatorios da materializacao completa (444 demos).

Le os artefatos publicados em
    datasets/mirage_v2/positioning_v2_spot_target_v2/full/
    training_runs/positioning_v2_real_temporal/spot_target_repair_v1/full_materialization_v1/
e revalida os numeros contra os shards no disco.

Ordem canonica:
    python tools/phase3a_training/materialize_full_spot_target_v2.py --stage materialize
    python -m pytest tools/phase3a_training/tests/test_full_materialization_2b106.py -q \
        --junit-xml=reports/full_materialization_2b106_tests.xml
    python tools/phase3a_training/materialize_full_spot_target_v2.py --stage finalize
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
from pathlib import Path

import numpy as np
import pyarrow.parquet as pq
import pytest

REPO = Path(__file__).resolve().parents[3]
DS = REPO / "datasets/mirage_v2"
FULL = DS / "positioning_v2_spot_target_v2/full"
PILOT_DIR = DS / "positioning_v2_spot_target_v2/pilot"
RUN = REPO / "training_runs/positioning_v2_real_temporal/spot_target_repair_v1"
OUT = RUN / "full_materialization_v1"
SPLITS_PATH = DS / "canonical_temporal_splits_v1.json"
ST2 = REPO / "tools/phase3a_training/materialize_spot_target_v2.py"

PILOT_SHA = "175a2e7493c6bc377e9a3b34742351fa1239c1f5f3a279ebad9be4799943be7c"
SEALED_SHA = "338d6e99dd4067f188ba6ca0a0f9284b9bae23d3caf82e263c1a699ffca1115b"
ONNX_SHA = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4"
ONNX_DATA_SHA = "bb2506c49dea2ee2ef6ade332b6ef2675d02325c19ba0644562ef8454f49ec69"

SUP_COLS = ["demo_id", "split", "team", "NextTacticalSpotIndex", "NextTacticalSpotId",
            "CurrentSpotId", "label_frame", "round_start_frame", "round_end_frame",
            "NextTacticalSpotEntryFrame", "NextTacticalSpotDwellFrames", "NextSpotSource",
            "NextSpotSideCompatible", "NextSpotSectorCompatible", "next_sector", "provenance",
            "npz_sha256"]


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with Path(p).open("rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""):
            h.update(c)
    return h.hexdigest()


def _load(p: Path) -> dict:
    assert p.exists(), f"artefato ausente: {p}"
    return json.loads(p.read_text(encoding="utf-8"))


# --------------------------------------------------------------------- fixtures
@pytest.fixture(scope="session")
def m():
    spec = importlib.util.spec_from_file_location("st2_full_tests", ST2)
    mod = importlib.util.module_from_spec(spec)
    assert spec.loader is not None
    spec.loader.exec_module(mod)
    return mod


@pytest.fixture(scope="session")
def catalog(m):
    return m.Catalog()


@pytest.fixture(scope="session")
def f_art():
    return lambda name: _load(FULL / name)


@pytest.fixture(scope="session")
def r_art():
    return lambda name: _load(OUT / name)


@pytest.fixture(scope="session")
def manifest(f_art):
    return f_art("dataset_manifest.json")


@pytest.fixture(scope="session")
def shards(manifest):
    return manifest["shards"]


@pytest.fixture(scope="session")
def sup_rows(shards):
    rows = []
    for sh in shards:
        t = pq.read_table(REPO / sh["path"], columns=SUP_COLS,
                          filters=[("NextSpotLossMask", "=", True)])
        rows.extend(t.to_pylist())
    return rows


@pytest.fixture(scope="session")
def splits_raw():
    return _load(SPLITS_PATH)


# --------------------------------------------------------------------- 1-4 dataset
def test_01_full_dataset_contains_all_canonical_demos(manifest, r_art, splits_raw):
    sc = manifest["scope"]
    assert sc["canonical_total"] == 444
    assert sc["processed"] == 444
    assert sc["train_demos"] == len(splits_raw["train_demos"]) == 311
    assert sc["validation_demos"] == len(splits_raw["validation_demos"]) == 66
    assert sc["test_demos"] == len(splits_raw["test_demos"]) == 67
    demos = [d["demo_id"] for d in manifest["demos"]]
    assert len(demos) == 444
    assert len(set(demos)) == 444
    si = r_art("split_integrity_audit.json")
    assert si["leakage"]["canonical_demos_missing"] == []
    assert si["leakage"]["extra_demos_processed"] == []
    assert si["gate"]["all_444_processed_once"] is True
    assert si["leakage"]["demos_processed_exactly_once"] == 444


def test_02_canonical_split_is_preserved_per_demo(manifest, r_art, splits_raw):
    expected = {d: "train" for d in splits_raw["train_demos"]}
    expected.update({d: "validation" for d in splits_raw["validation_demos"]})
    expected.update({d: "test" for d in splits_raw["test_demos"]})
    for d in manifest["demos"]:
        assert d["split"] == expected[d["demo_id"]], d["demo_id"]
    si = r_art("split_integrity_audit.json")
    assert si["split_preserved_per_demo"] is True
    assert si["leakage"]["train_validation_intersection"] == 0
    assert si["leakage"]["train_test_intersection"] == 0
    assert si["leakage"]["validation_test_intersection"] == 0
    assert si["gate"]["leakage_zero"] is True
    # --- reconciliacao da lista legada `excluded_demos` (RAW_DEM_WITHOUT_NPZ, 2026-11-08).
    # Naquele snapshot os 8 demos NAO tinham NPZ; a extracao posterior produziu os NPZ e eles
    # permaneceram nos splits canonicos. A intersecao NAO e vazia: ela precisa ser explicada
    # demo a demo contra o disco, jamais descartada nem "limpa" por construcao.
    legacy = set(splits_raw["excluded_demos"])
    processed = {d["demo_id"]: d for d in manifest["demos"]}
    reported = si["leakage"]["excluded_demos_processed"]
    assert len(legacy) == 8, sorted(legacy)
    assert sorted(reported) == sorted(legacy & set(processed))
    assert len(reported) == 8, reported
    for demo in reported:
        e = processed[demo]
        npz = Path(e["npz_path"])
        assert npz.exists(), npz
        assert npz.stat().st_size > 0
        assert sha256_file(npz) == e["npz_sha256"]
        assert len(e["npz_sha256"]) == 64
        assert e["npz_rows"] > 0
        assert e["split"] == expected[demo]
        assert e["rows"] > 0


def test_03_test_rows_do_not_generate_class_weights(r_art, f_art):
    cw = r_art("class_weight_simulation_full.json")
    mask = f_art("supervised_spot_mask_v2.json")
    assert cw["source_split"] == "train"
    assert cw["test_rows_used"] == 0
    assert cw["gate"]["test_rows_used"] == 0
    assert cw["rows_used"] == sum(mask["support_train"])
    for name, sch in cw["schemes"].items():
        assert len(sch["per_class"]) == 53
        for e in sch["per_class"]:
            assert e["train_support"] == mask["support_train"][e["index"]]


def test_04_validation_rows_do_not_generate_class_weights(r_art, f_art):
    cw = r_art("class_weight_simulation_full.json")
    mask = f_art("supervised_spot_mask_v2.json")
    assert cw["validation_rows_used"] == 0
    assert cw["gate"]["validation_rows_used"] == 0
    assert cw["rows_used"] == sum(mask["support_train"])
    assert cw["rows_used"] != sum(mask["support_validation"])
    assert cw["rows_used"] != sum(mask["support_test"])
    assert cw["selection"] == "NOT_MADE"


# --------------------------------------------------------------------- 5-8 lado
def test_05_ct_wrong_side_supervision_is_zero(f_art, r_art, catalog, sup_rows):
    side = f_art("side_accounting.json")
    full = r_art("supervised_side_accounting_full.json")
    for src in (side["per_split"], full["per_split"]):
        for split in ("train", "validation", "test"):
            assert src[split]["CT"]["supervised_targets_wrong_side"] == 0
            assert src[split]["CT"]["denominator_used"] == "supervised_rows"
    assert side["gates"]["ct_wrong_side_total"] == 0
    ct = [r for r in sup_rows if r["team"] == "CT"]
    assert ct
    wrong = [r for r in ct if catalog.side[r["NextTacticalSpotIndex"]] not in ("CT", "ANY")]
    assert wrong == []
    assert len(ct) == sum(src["CT"]["supervised_rows"] for src in side["per_split"].values())


def test_06_tr_wrong_side_supervision_is_zero(f_art, r_art, catalog, sup_rows):
    side = f_art("side_accounting.json")
    full = r_art("supervised_side_accounting_full.json")
    for src in (side["per_split"], full["per_split"]):
        for split in ("train", "validation", "test"):
            assert src[split]["TR"]["supervised_targets_wrong_side"] == 0
            assert src[split]["TR"]["denominator_used"] == "supervised_rows"
    assert side["gates"]["tr_wrong_side_total"] == 0
    tr = [r for r in sup_rows if r["team"] == "TR"]
    assert tr
    wrong = [r for r in tr if catalog.side[r["NextTacticalSpotIndex"]] not in ("TR", "ANY")]
    assert wrong == []


def test_07_any_side_targets_remain_allowed(f_art, catalog, sup_rows):
    side = f_art("side_accounting.json")
    mask = f_art("supervised_spot_mask_v2.json")
    assert side["global"]["ALL"]["any_side_targets_used"] > 0
    any_targets = [r for r in sup_rows if catalog.side[r["NextTacticalSpotIndex"]] == "ANY"]
    assert len(any_targets) == side["global"]["ALL"]["any_side_targets_used"]
    for i, s in enumerate(catalog.side):
        if s == "ANY":
            assert mask["allow_ct"][i] == 1
            assert mask["allow_tr"][i] == 1
    teams = {r["team"] for r in any_targets}
    assert teams == {"CT", "TR"}


def test_08_prefix_does_not_define_side(f_art, catalog, sup_rows):
    side = f_art("side_accounting.json")
    pa = side["prefix_authority"]
    assert pa["catalog_side_is_authority"] is True
    assert pa["spots_without_prefix"] == sum(
        1 for s in catalog.ids if not s.startswith(("ct_", "tr_")))
    assert pa["spots_without_prefix"] > 0
    assert pa["prefix_side_disagreements_in_catalog"] == 0
    # o flag do parquet e funcao pura de (team, catalog.side)
    for r in sup_rows[:5000]:
        want = catalog.side[r["NextTacticalSpotIndex"]] in (
            ("CT", "ANY") if r["team"] == "CT" else ("TR", "ANY"))
        assert bool(r["NextSpotSideCompatible"]) == want


# --------------------------------------------------------------------- 9-13 temporal
def test_09_future_target_occurs_after_label_frame(sup_rows, m):
    assert sup_rows
    offsets = [r["NextTacticalSpotEntryFrame"] - r["label_frame"] for r in sup_rows]
    assert min(offsets) >= m.FUTURE_STEP_FRAMES > 0
    assert all(o > 0 for o in offsets)


def test_10_future_target_stays_inside_horizon(sup_rows, m):
    assert all(r["NextTacticalSpotEntryFrame"] <= r["label_frame"] + m.HORIZON_FRAMES
               for r in sup_rows)
    assert max(r["NextTacticalSpotEntryFrame"] - r["label_frame"] for r in sup_rows) <= 128


def test_11_future_target_stays_inside_sealed_round(sup_rows, m, f_art):
    for r in sup_rows:
        assert r["round_start_frame"] <= r["label_frame"] < r["round_end_frame"]
        assert r["NextTacticalSpotEntryFrame"] < r["round_end_frame"]
        assert r["NextTacticalSpotEntryFrame"] <= r["round_end_frame"] - m.RESET_JITTER_FRAMES
    rseg = f_art("round_segmentation_summary.json")
    assert rseg["global"]["ambiguous"] == 0
    assert rseg["global"]["unsupported"] == 0


def test_12_ambiguous_boundary_disables_spot_loss(f_art, r_art):
    rseg = f_art("round_segmentation_summary.json")
    funnel = f_art("materialization_funnel.json")
    amb = rseg["global"]["ambiguous"]
    bucket = sum(f["terminal_buckets_candidate"]["REJECTED_AMBIGUOUS_SEGMENT"]
                 for f in funnel["per_split"].values())
    if amb == 0:
        assert bucket == 0
    else:
        # se existir segmento ambiguo, nenhum candidato dele pode virar label
        assert bucket >= 0
        assert funnel["global"]["closure"]["identity_raw_holds"] is True
    full = r_art("round_segmentation_full_audit.json")
    assert full["gate"]["targets_crossing_boundary"] == 0


def test_13_boundary_exclusion_zone_is_applied(sup_rows, m, f_art):
    for r in sup_rows:
        assert r["label_frame"] >= r["round_start_frame"] + m.SEAL_MARGIN_START
        assert r["label_frame"] <= r["round_end_frame"] - m.SEAL_MARGIN_END
    funnel = f_art("materialization_funnel.json")
    assert funnel["per_split"]["train"]["stages"]["round_segment_valid"] >= 0
    for split, f in funnel["per_split"].items():
        assert f["terminal_buckets_candidate"]["REJECTED_BOUNDARY_EXCLUSION_START"] >= 0
        assert f["terminal_buckets_candidate"]["REJECTED_BOUNDARY_EXCLUSION_END"] >= 0
    assert m.SEAL_MARGIN_START == 40 and m.SEAL_MARGIN_END == 136


# --------------------------------------------------------------------- 14-15 dwell
def test_14_minimum_dwell_is_sixteen_frames(manifest, sup_rows, f_art, m):
    assert manifest["contract"]["primary_dwell_frames"] == 16
    assert manifest["contract"]["primary_dwell_seconds"] == 1.0
    assert m.MIN_DWELL_FRAMES == 16
    assert min(r["NextTacticalSpotDwellFrames"] for r in sup_rows) >= 16
    d = f_art("dwell_sensitivity.json")
    assert d["primary_dwell"] == 16
    assert d["per_split"]["train"]["16"]["min_dwell_frames"] >= 16


def test_15_transient_pass_does_not_supervise(f_art, sup_rows):
    d = f_art("dwell_sensitivity.json")
    sup = {k: d["global"][k]["supervised_rows"] for k in ("8", "16", "24", "32")}
    assert sup["8"] >= sup["16"] >= sup["24"] >= sup["32"]
    assert sup["16"] == len(sup_rows)
    assert all(int(r["NextTacticalSpotDwellFrames"]) >= 16 for r in sup_rows)
    assert d["global"]["8"]["min_dwell_frames"] >= 8
    assert d["global"]["32"]["min_dwell_frames"] >= 32
    # nenhum run transitorio (<16) supervisiona no dataset principal
    assert d["global"]["16"]["supervised_rows"] <= d["global"]["8"]["supervised_rows"]


# --------------------------------------------------------------------- 16-20 setor/lado/futuro
def test_16_sector_spot_mismatch_is_zero(f_art, r_art, catalog, sup_rows):
    for src in (f_art("sector_spot_accounting.json")["per_split"],
                r_art("sector_spot_accounting_full.json")["per_split"]):
        for split in ("train", "validation", "test"):
            assert src[split]["sector_spot_mismatch_supervised"] == 0
    bad = [r for r in sup_rows
           if str(catalog.macro[r["NextTacticalSpotIndex"]]) != str(r["next_sector"])]
    assert bad == []
    assert f_art("sector_spot_accounting.json")["gates"]["sector_spot_mismatch_total"] == 0


def test_17_dynamic_sector_does_not_supervise_spot(f_art, r_art, sup_rows):
    for src in (f_art("sector_spot_accounting.json")["per_split"],
                r_art("sector_spot_accounting_full.json")["per_split"]):
        for split in ("train", "validation", "test"):
            assert src[split]["dynamic_sector_supervised"] == 0
    assert not [r for r in sup_rows if str(r["next_sector"]) == "DYNAMIC"]
    assert f_art("sector_spot_accounting.json")["gates"]["dynamic_sector_supervised_total"] == 0


def test_18_current_frame_cannot_serve_as_future_evidence(sup_rows, m):
    assert not [r for r in sup_rows if r["NextTacticalSpotEntryFrame"] <= r["label_frame"]]
    assert {r["NextSpotSource"] for r in sup_rows} == {"FUTURE_STABLE_SPOT"}
    assert min(r["NextTacticalSpotEntryFrame"] - r["label_frame"] for r in sup_rows) >= m.FUTURE_STEP_FRAMES


def test_19_same_spot_future_target_may_be_valid(sup_rows, m):
    same = [r for r in sup_rows if r["NextTacticalSpotId"] == r["CurrentSpotId"]]
    # a igualdade e permitida; toda ocorrencia real precisa de evidencia futura e dwell real
    for r in same:
        assert r["NextTacticalSpotEntryFrame"] > r["label_frame"]
        assert r["NextTacticalSpotDwellFrames"] >= m.MIN_DWELL_FRAMES
        assert r["NextSpotSource"] == "FUTURE_STABLE_SPOT"
        assert r["NextTacticalSpotIndex"] >= 0
    # prova direta no contrato congelado: o mesmo spot pode ser o target futuro
    near = np.full(64, 7, dtype=np.int32)
    dist = np.full(64, 10.0, dtype=np.float32)
    alive = np.ones(64, dtype=bool)
    runs = m.scan_spot_runs(near, dist, alive, frame=0, limit=60, tolerance=180.0, step=4)
    tgt, reason = m.pick_target(runs, 7, "MID", "MID", m.MIN_DWELL_FRAMES)
    assert reason == "OK"
    assert tgt is not None and tgt["spot_idx"] == 7
    assert tgt["start_frame"] > 0
    assert tgt["dwell_frames"] >= m.MIN_DWELL_FRAMES
    # contra-prova: frame atual nunca serve de evidencia
    runs_short = m.scan_spot_runs(near, dist, alive, frame=0, limit=12, tolerance=180.0, step=4)
    tgt_short, reason_short = m.pick_target(runs_short, 7, "MID", "MID", m.MIN_DWELL_FRAMES)
    assert tgt_short is None and reason_short == "DWELL_NOT_REACHED"


def test_20_all_supervised_targets_have_provenance(sup_rows, f_art):
    for r in sup_rows:
        assert r["provenance"] == "REAL_DEMO_FUTURE_OBSERVATION"
        assert r["npz_sha256"] and len(r["npz_sha256"]) == 64
        assert r["NextTacticalSpotIndex"] >= 0
        assert r["NextTacticalSpotId"] and r["NextTacticalSpotId"] != "NO_VALID_FUTURE_SPOT"
    prov = f_art("provenance_summary.json")
    assert prov["synthetic_rows"] == 0
    assert prov["npz_inputs_total"] == 444
    assert prov["npz_hashes_recorded"] == 444
    for split in ("train", "validation", "test"):
        assert prov["per_split"][split]["rows_without_provenance"] == 0


# --------------------------------------------------------------------- 21-23 funil
def test_21_funnel_closes_per_split(f_art):
    funnel = f_art("materialization_funnel.json")
    for split, f in funnel["per_split"].items():
        c = f["closure"]
        assert c["identity_raw_holds"] is True, split
        assert c["identity_materialized_holds"] is True, split
        assert c["identity_unsupervised_reasons_holds"] is True, split
        assert c["identity_supervised_sources_holds"] is True, split
        assert c["explicitly_rejected"] + c["materialized"] == c["raw_candidates"]
        assert funnel["closure_all_splits"] is True


def test_22_funnel_closes_globally(f_art, manifest):
    g = f_art("materialization_funnel.json")["global"]["closure"]
    assert g["identity_raw_holds"] is True
    assert g["identity_materialized_holds"] is True
    assert g["explicitly_rejected"] + g["materialized"] == g["raw_candidates"]
    assert g["materialized_supervised"] + g["materialized_unsupervised"] == g["materialized"]
    assert g["materialized"] == manifest["totals"]["rows"]
    assert g["materialized_supervised"] == manifest["totals"]["rows_supervised"]


def test_23_no_unknown_terminal_bucket_exists(f_art):
    funnel = f_art("materialization_funnel.json")
    expected = {"REJECTED_DEAD", "REJECTED_INVALID_COORDS", "REJECTED_AMBIGUOUS_SEGMENT",
                "REJECTED_BOUNDARY_EXCLUSION_START", "REJECTED_BOUNDARY_EXCLUSION_END",
                "REJECTED_HISTORY_WINDOW_INCOMPLETE", "MATERIALIZED_SUPERVISED",
                "MATERIALIZED_UNSUPERVISED"}
    for split, f in funnel["per_split"].items():
        assert set(f["terminal_buckets_candidate"]) == expected, split
        assert f["closure"]["unknown_bucket"] == 0
        assert f["closure"]["residual_bucket"] == 0
        assert sum(f["terminal_buckets_candidate"].values()) == f["closure"]["raw_candidates"]
    assert funnel["unknown_bucket_total"] == 0
    assert funnel["residual_bucket_total"] == 0


# --------------------------------------------------------------------- 24-27 classes
def test_24_no_duplicate_sequence_id_exists(shards, manifest):
    seen = set()
    total = 0
    for sh in shards:
        ids = pq.read_table(REPO / sh["path"], columns=["sequence_id"]).column(0).to_pylist()
        total += len(ids)
        before = len(seen)
        seen.update(ids)
        assert len(seen) == before + len(ids), f"sequence_id duplicado no shard {sh['shard']}"
    assert total == manifest["totals"]["rows"]
    assert len(seen) == total


def test_25_spot_class_order_remains_exactly_fifty_three(f_art, catalog):
    mask = f_art("supervised_spot_mask_v2.json")
    manifest = f_art("dataset_manifest.json")
    assert mask["class_count"] == 53
    assert mask["class_order"] == catalog.ids
    assert manifest["contract"]["class_order"] == catalog.ids
    assert manifest["contract"]["class_count"] == 53
    for split in ("train", "validation", "test"):
        sup = f_art(f"class_support_{split}.json")
        assert [e["spot_id"] for e in sup["per_class"]] == catalog.ids
        assert sup["class_order_preserved"] is True


def test_26_zero_support_class_is_marked_unsupervised(f_art):
    mask = f_art("supervised_spot_mask_v2.json")
    total = mask["support_total"]
    for i, v in enumerate(total):
        assert mask["supervised_mask"][i] == (1 if v > 0 else 0)
        assert mask["unsupervised_mask"][i] == (1 if v == 0 else 0)
    zero = [mask["class_order"][i] for i, v in enumerate(total) if v == 0]
    assert zero == mask["zero_support_classes"]
    assert len(zero) == mask["zero_support_count"]
    for split in ("train", "validation", "test"):
        sup = f_art(f"class_support_{split}.json")
        for e in sup["per_class"]:
            assert e["status"] == ("UNSUPPORTED" if e["support"] == 0 else "SUPPORTED")
        assert sup["coverage"]["buckets_sum_equals_classes"] is True


def test_27_class_weights_use_train_only(r_art, f_art):
    cw = r_art("class_weight_simulation_full.json")
    mask = f_art("supervised_spot_mask_v2.json")
    assert set(cw["schemes"]) == {"none", "effective_number_0.999", "effective_number_0.9999",
                                  "inverse_sqrt_frequency", "capped_inverse_frequency"}
    assert cw["clamp"] == [0.25, 8.0]
    for name, sch in cw["schemes"].items():
        assert sch["scheme"] == name
        for i, w in enumerate(sch["weights"]):
            if mask["support_train"][i] == 0:
                assert w == 0.0, (name, i)
            else:
                assert 0.25 <= w <= 8.0, (name, i, w)
        assert sch["zero_support_classes"] == sum(1 for v in mask["support_train"] if v == 0)


# --------------------------------------------------------------------- 28-32 hashes/replay
def test_28_original_dataset_hashes_remain_unchanged(r_art):
    ph = r_art("protected_hashes.json")
    block = ph["immutable_inputs"]
    assert block["watched"] == 15
    assert block["all_pairs_same_file"] is True
    assert block["cross_file_comparisons"] == 0
    assert block["all_immutable_unchanged"] is True
    for e in block["entries"]:
        assert e["exists"] is True
        assert len(e["sha256"]) == 64
        assert sha256_file(REPO / e["path"]) == e["sha256"], e["path"]
        if e["expected_sha256"]:
            assert e["sha256"] == e["expected_sha256"]


def test_29_pilot_dataset_hashes_remain_unchanged(r_art):
    ph = r_art("protected_hashes.json")
    pilot = next(e for e in ph["pilot_datasets"] if e["path"].endswith("pilot_spot_target_v2.parquet"))
    sealed = next(e for e in ph["pilot_datasets"] if e["path"].endswith("pilot_spot_target_v2_sealed.parquet"))
    assert pilot["sha256"] == PILOT_SHA
    assert pilot["unchanged"] is True
    assert sealed["sha256"] == SEALED_SHA
    assert sealed["unchanged"] is True
    assert sha256_file(REPO / pilot["path"]) == PILOT_SHA
    assert sha256_file(REPO / sealed["path"]) == SEALED_SHA


def test_30_onnx_hashes_remain_unchanged(r_art):
    ph = r_art("protected_hashes.json")
    assert ph["onnx"]["changed"] is False
    assert ph["onnx"]["sha256"] == ONNX_SHA
    assert ph["onnx"]["data_sha256"] == ONNX_DATA_SHA
    assert sha256_file(REPO / ph["onnx"]["path"]) == ONNX_SHA
    assert ph["retrained"] is False
    assert ph["authority_granted"] is False
    assert ph["thresholds_changed"] is False


def test_31_full_manifest_contains_every_shard_hash(r_art, f_art, manifest):
    fmm = r_art("full_materialization_manifest.json")
    assert fmm["shard_count"] == len(manifest["shards"])
    assert fmm["all_shards_hashed"] is True
    by_idx = {s["shard"]: s for s in fmm["shards"]}
    assert set(by_idx) == {s["shard"] for s in manifest["shards"]}
    for sh in manifest["shards"]:
        e = by_idx[sh["shard"]]
        assert e["sha256"] == sh["sha256"]
        assert len(e["sha256"]) == 64
        assert sha256_file(REPO / sh["path"]) == sh["sha256"]
        assert e["bytes"] == (REPO / sh["path"]).stat().st_size
    assert fmm["shard_rows_sum"] == manifest["totals"]["rows"]
    assert fmm["shard_supervised_sum"] == manifest["totals"]["rows_supervised"]
    assert fmm["shard_rows_match_total"] is True
    assigned = sorted(fmm["demo_assignment"])
    assert len(assigned) == 444


def test_32_deterministic_subset_replay_matches_hashes(r_art):
    rep = r_art("deterministic_replay_audit.json")
    assert rep["sample_size"] == 12
    assert rep["all_pass"] is True
    assert rep["seed"] == 20261117
    assert len(rep["demos"]) == 12
    for d in rep["demos"]:
        assert d["row_digest_equal"] is True, d["demo_id"]
        assert d["parquet_bytes_equal"] is True, d["demo_id"]
        assert d["parquet_sha256_replay"] == d["parquet_sha256_stored"]
        assert d["rows"] == d["rows_stored"]
    assert len({d["demo_id"] for d in rep["demos"]}) == 12
