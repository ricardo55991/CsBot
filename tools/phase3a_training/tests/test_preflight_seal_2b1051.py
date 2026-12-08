"""MARCO 2B.10.5.1 - 18 testes direcionados da selagem do pre-flight.

Todos os testes leem artefatos publicados em
`training_runs/positioning_v2_real_temporal/spot_target_repair_v1/preflight_seal_v1/`
e revalidam os numeros contra o disco (parquet, NPZ, catalogo, hashes).

Ordem de execucao canonica:
    python tools/phase3a_training/preflight_2b1051.py --stage artifacts
    python -m pytest tools/phase3a_training/tests/test_preflight_seal_2b1051.py -q \
        --junit-xml=reports/preflight_2b1051_tests.xml
    python tools/phase3a_training/preflight_2b1051.py --junit reports/preflight_2b1051_tests.xml
"""
from __future__ import annotations

import hashlib
import importlib.util
import inspect
import json
from pathlib import Path

import numpy as np
import pyarrow.parquet as pq
import pytest

REPO = Path(__file__).resolve().parents[3]
REPAIR = REPO / "training_runs/positioning_v2_real_temporal/spot_target_repair_v1"
OUT = REPAIR / "preflight_seal_v1"
SEALED_RUN = OUT / "sealed_materialization"
BASE_RUN = OUT / "baseline_replay"
SEALED_PARQUET = (REPO / "datasets/mirage_v2/positioning_v2_spot_target_v2/pilot"
                  / "pilot_spot_target_v2_sealed.parquet")
PILOT_2B105 = (REPO / "datasets/mirage_v2/positioning_v2_spot_target_v2/pilot"
               / "pilot_spot_target_v2.parquet")
ST2_PATH = REPO / "tools/phase3a_training/materialize_spot_target_v2.py"
CONTRACT_SPEC = REPO / "tools/mlmove_pipeline/contract_spec.py"
EXTRACTOR = REPO / "tools/mlmove_pipeline/extract_16hz_tensors.py"
NAV_GRAPH = REPO / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"

PILOT_SHA = "175a2e7493c6bc377e9a3b34742351fa1239c1f5f3a279ebad9be4799943be7c"

ARTIFACTS = (
    "position_scale_contract_audit.json",
    "position_roundtrip_samples.json",
    "round_segmentation_audit.json",
    "boundary_exclusion_contract.json",
    "supervised_side_accounting.json",
    "spot_target_materialization_funnel.json",
    "current_same_spot_future_target_test.json",
    "protected_hashes.json",
)


# --------------------------------------------------------------------- helpers
def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with Path(path).open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def _load(name: str) -> dict:
    p = OUT / name
    assert p.exists(), f"artefato ausente: {p}. Rode `preflight_2b1051.py --stage artifacts`."
    return json.loads(p.read_text(encoding="utf-8"))


# --------------------------------------------------------------------- fixtures
@pytest.fixture(scope="session")
def m():
    spec = importlib.util.spec_from_file_location("st2_tests_2b1051", ST2_PATH)
    mod = importlib.util.module_from_spec(spec)
    assert spec.loader is not None
    spec.loader.exec_module(mod)
    return mod


@pytest.fixture(scope="session")
def art():
    return _load


@pytest.fixture(scope="session")
def catalog(m):
    return m.Catalog()


@pytest.fixture(scope="session")
def sealed_rows():
    return pq.read_table(SEALED_PARQUET).to_pylist()


@pytest.fixture(scope="session")
def baseline_rows():
    return pq.read_table(BASE_RUN / "pilot_baseline.parquet").to_pylist()


@pytest.fixture(scope="session")
def sealed_supervised(sealed_rows):
    return [r for r in sealed_rows if r["NextSpotLossMask"]]


# --------------------------------------------------------------------- 1-3 escala
def test_01_position_scale_matches_npz_producer_contract(art, m):
    src = CONTRACT_SPEC.read_text(encoding="utf-8", errors="replace")
    assert "x / 4096.0" in src
    assert "y / 4096.0" in src
    assert "z / 1024.0" in src

    a = art("position_scale_contract_audit.json")
    assert a["verdict"] == "POSITION_SCALE_PROVEN"
    assert a["input_scale_per_axis"] == {"x": 4096.0, "y": 4096.0, "z": 1024.0}
    assert a["output_scale_per_axis"] == a["input_scale_per_axis"]
    assert [float(v) for v in m.POS_SCALE] == [4096.0, 4096.0, 1024.0]

    # a autoridade e o arquivo que PRODUZ o NPZ, com hash conferido no disco
    assert a["authority"]["producer_sha256"] == sha256_file(CONTRACT_SPEC)
    assert len(a["authority"]["producer_sha256"]) == 64
    assert a["authority"]["producer_evidence"], "evidencia do produtor vazia"
    assert a["authority"]["extractor_sha256"] == sha256_file(EXTRACTOR)
    # o extrator passa XYZ brutos: nenhuma segunda normalizacao no caminho
    assert any("build_standardized_player_row(" in e["text"]
               for e in a["authority"]["extractor_evidence"])


def test_02_position_round_trip_error_is_bounded(art):
    a = art("position_roundtrip_samples.json")
    assert a["sample_count"] >= 100
    assert a["summary"]["roundtrip_4096_max_abs_error_units"] == 0.0
    assert a["summary"]["roundtrip_4096_mean_abs_error_units"] == 0.0
    assert all(s["euclidean_error_roundtrip"] == 0.0 for s in a["samples"])
    assert all(s["abs_error_per_axis_roundtrip"] == [0.0, 0.0, 0.0] for s in a["samples"])
    # a escala legada nao e neutra: desloca a posicao
    assert a["summary"]["legacy_deviation_euclidean_median_units"] > 0.0
    # plausibilidade fisica: o produtor adere melhor ao navmesh que [3000,3000,3000]
    assert a["summary"]["navmesh_distance_median_units_4096"] < 100.0
    assert (a["summary"]["navmesh_distance_median_units_3000"]
            > a["summary"]["navmesh_distance_median_units_4096"])
    assert all(s["original_position"] is None for s in a["samples"])
    assert all(s["original_position_status"] == "NOT_AVAILABLE_NO_DEM_FILE" for s in a["samples"])


def test_03_position_scale_is_not_chosen_by_spot_coverage(art):
    a = art("position_scale_contract_audit.json")
    assert a["decision_rule"]["chosen_by"] == "PRODUCER_CONTRACT"
    assert a["decision_rule"]["spot_coverage_used"] is False
    ref = a["physical_validation_navmesh"]["reference"]
    assert ref.endswith("de_mirage_nav_graph.json")
    assert "catalog" not in ref.lower() and "spot" not in Path(ref).name.lower()
    assert a["physical_validation_navmesh"]["reference_sha256"] == sha256_file(NAV_GRAPH)
    # a validacao fisica existe para os DOIS candidatos, nao so para o escolhido
    per = a["physical_validation_navmesh"]["per_scale"]
    assert set(per) == {"producer_4096_4096_1024", "legacy_3000_3000_3000"}
    assert per["producer_4096_4096_1024"]["samples"] >= 10000


# --------------------------------------------------------------------- 4-7 rounds
def test_04_round_boundary_proxy_is_audited(art):
    a = art("round_segmentation_audit.json")
    assert len(a["demos"]) == 13
    me = a["measures"]
    assert me["rt_wraps_total"] > 0
    assert me["respawn_events_total"] > 0
    assert a["score_signal"] == "NOT_AVAILABLE_IN_NPZ"
    assert a["proxy_problem"]["producer_line"], "linha do produtor do proxy nao registrada"
    assert "FABRICA" in a["proxy_problem"]["finding"].upper() or \
        "fabrica" in a["proxy_problem"]["finding"].lower()
    assert a["real_signal"]["independent_of_proxy"] is True
    # o proxy nao reproduz o sinal fisico: parte dos respawns nao coincide com wrap
    assert 0 < me["respawn_matched_to_wrap"] < me["respawn_events_total"]
    assert me["sealed_segments_total"] > 0
    # respawns a <= dedup_gap de uma boundary ja detectada sao o MESMO evento fisico
    assert me["dedup_gap_frames"] == 16
    assert me["segments_conflict"] == 0, "boundary perdido (respawn longe de qualquer corte)"
    assert me["segments_with_respawn_deduplicated_to_boundary"] >= 0
    assert (me["segments_starting_on_respawn"] + me["segments_starting_on_conservative_cut"]
            + me["segments_demo_start"] + me["segments_unsupported_start"]
            == me["sealed_segments_total"])
    for d in a["demos"]:
        assert d["n_ticks"] > 0
        assert d["sealed_segments"] == len(d["segments"])
        assert d["respawn_events"] >= d["respawn_matched_to_wrap"]
        assert d["classification"] != "ROUND_BOUNDARY_CONFLICT"
    assert me["max_round_frames"] == 1840
    sc = a["split_coverage"]
    assert sc["train_demos"] >= 10
    assert sc["validation_demos"] >= 3
    assert sc["test_demos"] == 0
    assert sc["unknown_demos"] == 0
    assert sc["pass"] is True
    assert {d["split"] for d in a["demos"]} == {"train", "validation"}
    assert sum(1 for d in a["demos"] if d["split"] == "train") == sc["train_demos"]
    assert sum(1 for d in a["demos"] if d["split"] == "validation") == sc["validation_demos"]


def test_05_ambiguous_boundary_disables_future_spot_loss(art, sealed_rows):
    a = art("round_segmentation_audit.json")
    ambiguous = {(s["start_frame"], s["end_frame"])
                 for d in a["demos"] for s in d["segments"]
                 if s["confidence"] == "ROUND_BOUNDARY_AMBIGUOUS"}
    assert a["measures"]["segments_ambiguous"] == len(ambiguous)
    funnel = art("spot_target_materialization_funnel.json")["modes"]["sealed"]
    assert funnel["terminal_buckets_candidate"]["REJECTED_AMBIGUOUS_SEGMENT"] == len(
        [r for r in sealed_rows
         if (r["round_start_frame"], r["round_end_frame"]) in ambiguous])
    if ambiguous:
        bad = [r for r in sealed_rows
               if r["NextSpotLossMask"]
               and (r["round_start_frame"], r["round_end_frame"]) in ambiguous]
        assert bad == [], "segmento ambiguo produziu label supervisionado"
    else:
        # nenhum segmento ambiguo: a garantia e a ausencia do caso
        assert a["measures"]["segments_conflict"] == 0


def test_06_future_search_cannot_cross_boundary(art, sealed_supervised):
    assert sealed_supervised
    assert sum(1 for r in sealed_supervised
               if r["NextTacticalSpotEntryFrame"] >= r["round_end_frame"]) == 0
    assert sum(1 for r in sealed_supervised
               if not (r["round_start_frame"] <= r["label_frame"] < r["round_end_frame"])) == 0
    a = art("boundary_exclusion_contract.json")
    assert a["gate"]["targets_crossing_proven_or_ambiguous_boundary"] == 0
    assert a["gate"]["required"] == 0
    assert a["gate"]["pass"] is True
    # o piloto anterior de fato atravessava boundaries: nao e hipotese
    pre = a["pre_seal_pilot_measured_against_sealed_boundaries"]
    assert pre["supervised_rows"] > 0
    assert pre["targets_crossing_sealed_boundary"] > 0


def test_07_horizon_exclusion_zone_protects_next_round(art, sealed_supervised, m):
    a = art("boundary_exclusion_contract.json")
    p = a["params"]
    assert p["seal_margin_start"] == m.HISTORY_FRAMES + m.RESET_JITTER_FRAMES == 40
    assert p["seal_margin_end"] == m.HORIZON_FRAMES + m.RESET_JITTER_FRAMES == 136
    assert p["seal_margin_end"] >= p["horizon_frames"]
    assert p["max_round_frames"] == m.MAX_ROUND_FRAMES

    assert all(r["NextTacticalSpotEntryFrame"] <= r["label_frame"] + p["horizon_frames"]
               for r in sealed_supervised)
    assert all(r["label_frame"] >= r["round_start_frame"] + p["seal_margin_start"]
               for r in sealed_supervised)
    assert all(r["NextTacticalSpotEntryFrame"] <= r["round_end_frame"] - p["reset_jitter_frames"]
               for r in sealed_supervised)
    sp = a["sealed_pilot"]
    assert sp["entry_at_or_after_round_end"] == 0
    assert sp["entry_within_jitter_of_round_end"] == 0
    assert sp["entry_beyond_horizon"] == 0
    assert sp["entry_not_after_label"] == 0
    assert sp["targets_crossing_boundary"] == 0


# --------------------------------------------------------------------- 8-10 lado
def test_08_supervised_ct_wrong_side_denominator_is_correct(art, catalog, sealed_rows):
    a = art("supervised_side_accounting.json")
    ct = a["sealed"]["CT"]
    assert ct["denominator_used"] == "supervised_rows"
    assert a["denominator_policy"]["primary"] == "supervised_rows por time"
    assert ct["supervised_targets_wrong_side"] == 0
    assert ct["wrong_side_over_supervised"] == f"0/{ct['supervised_rows']} (0.0000%)"
    assert (ct["supervised_targets_side_compatible"] + ct["supervised_targets_wrong_side"]
            == ct["supervised_rows"])

    # recontagem independente no parquet
    ct_rows = [r for r in sealed_rows if r["NextSpotLossMask"] and r["team"] == "CT"]
    wrong = [r for r in ct_rows
             if catalog.side[r["NextTacticalSpotIndex"]] not in ("CT", "ANY")]
    assert len(ct_rows) == ct["supervised_rows"]
    assert wrong == []
    # o denominador secundario existe, mas e explicitamente subordinado
    assert ct["wrong_side_over_total_rows"].startswith("0/")
    assert a["denominator_policy"]["secondary"].startswith("total_rows")


def test_09_supervised_tr_wrong_side_denominator_is_correct(art, catalog, sealed_rows):
    a = art("supervised_side_accounting.json")
    tr = a["sealed"]["TR"]
    assert tr["denominator_used"] == "supervised_rows"
    assert tr["supervised_targets_wrong_side"] == 0
    assert tr["wrong_side_over_supervised"] == f"0/{tr['supervised_rows']} (0.0000%)"
    assert (tr["supervised_targets_side_compatible"] + tr["supervised_targets_wrong_side"]
            == tr["supervised_rows"])

    tr_rows = [r for r in sealed_rows if r["NextSpotLossMask"] and r["team"] == "TR"]
    wrong = [r for r in tr_rows
             if catalog.side[r["NextTacticalSpotIndex"]] not in ("TR", "ANY")]
    assert len(tr_rows) == tr["supervised_rows"]
    assert wrong == []
    assert a["sealed"]["ALL"]["supervised_rows"] == (
        a["sealed"]["CT"]["supervised_rows"] + a["sealed"]["TR"]["supervised_rows"])


def test_10_prefix_does_not_define_wrong_side(art, m, catalog, sealed_rows):
    pa = art("supervised_side_accounting.json")["prefix_authority"]
    assert pa["catalog_side_is_authority"] is True
    assert pa["materializer_decision_path_reads_prefix"] is False
    # o prefixo nao cobre o catalogo: 25/53 spots nao tem ct_/tr_
    assert pa["spots_without_prefix"] == sum(
        1 for sid in catalog.ids if not sid.startswith(("ct_", "tr_")))
    assert pa["spots_without_prefix"] > 0
    # prefixo e side nunca discordam no catalogo -> prefixo nao e capaz de definir lado
    assert pa["prefix_side_disagreements_in_catalog"] == 0
    # o flag do parquet e funcao pura de (team, catalog.side)
    assert pa["compatibility_flag_fully_explained_by_catalog_side"] is True
    sup = [r for r in sealed_rows if r["NextSpotLossMask"]]
    agree = sum(1 for r in sup
                if r["NextSpotSideCompatible"]
                == (catalog.side[r["NextTacticalSpotIndex"]]
                    in (("CT", "ANY") if r["team"] == "CT" else ("TR", "ANY"))))
    assert agree == len(sup)
    assert pa["compatibility_flag_matches_catalog_side"] == f"{agree}/{len(sup)} (100.0000%)"
    # spots ANY sao aceitos pelos dois times; prefixo nao os classifica
    assert pa["any_side_targets_used"] > 0

    # a decisao nao le prefixo
    for fn in (m.side_compatible, m.allowed_sides):
        src = inspect.getsource(fn)
        assert "ct_" not in src and "tr_" not in src, f"{fn.__name__} le prefixo"

    assert m.side_compatible("CT", "ANY") is True
    assert m.side_compatible("TR", "ANY") is True
    assert m.side_compatible("CT", "TR") is False
    assert m.side_compatible("TR", "CT") is False
    sem_prefixo = next(s for s in catalog.spots if not s["id"].startswith(("ct_", "tr_")))
    for team in ("CT", "TR"):
        assert m.side_compatible(team, sem_prefixo["side"]) == (
            sem_prefixo["side"] in (("CT", "ANY") if team == "CT" else ("TR", "ANY")))


# --------------------------------------------------------------------- 11-12 funil
def test_11_every_candidate_ends_in_exactly_one_funnel_bucket(art, m):
    f = art("spot_target_materialization_funnel.json")
    sealed = f["modes"]["sealed"]
    tb = sealed["terminal_buckets_candidate"]
    expected = set(m.HARD_REJECT_BUCKETS) | {"MATERIALIZED_SUPERVISED", "MATERIALIZED_UNSUPERVISED"}
    assert set(tb) == expected, f"buckets divergentes: {set(tb) ^ expected}"
    assert len(tb) == 8
    assert f["terminal_bucket_count"] == 8
    assert sum(tb.values()) == sealed["closure"]["raw_candidates"]
    # os buckets de rejeicao dura somam o total rejeitado
    hard = sum(tb[b] for b in m.HARD_REJECT_BUCKETS)
    assert hard == sealed["closure"]["explicitly_rejected"]
    assert tb["MATERIALIZED_SUPERVISED"] == sealed["closure"]["materialized_supervised"]
    assert tb["MATERIALIZED_UNSUPERVISED"] == sealed["closure"]["materialized_unsupervised"]


def test_12_funnel_accounting_closes(art):
    f = art("spot_target_materialization_funnel.json")
    sealed = f["modes"]["sealed"]
    c = sealed["closure"]
    assert c["identity_raw_holds"] is True
    assert c["identity_materialized_holds"] is True
    assert c["identity_unsupervised_reasons_holds"] is True
    assert c["identity_supervised_sources_holds"] is True
    assert c["unknown_bucket"] == 0
    assert c["residual_bucket"] == 0
    assert c["explicitly_rejected"] + c["materialized"] == c["raw_candidates"]
    assert c["materialized_supervised"] + c["materialized_unsupervised"] == c["materialized"]
    assert sum(sealed["materialized_unsupervised_reasons"].values()) == c["materialized_unsupervised"]
    assert sum(sealed["materialized_supervised_sources"].values()) == c["materialized_supervised"]
    assert f["stage_monotonic_prefix"] is True
    assert f["gate"]["pass"] is True

    # o replay pre-selo tambem fecha e a identidade 13.274 - 8.028 - 2.211 = 3.035 se sustenta
    pre = f["modes"]["pre_seal_replay"]["closure"]
    assert pre["identity_raw_holds"] is True
    assert pre["unknown_bucket"] == 0 and pre["residual_bucket"] == 0
    rec = f["explains"]["reconstruction"]
    assert rec["holds"] is True
    assert rec["equals_supervised"] == pre["materialized_supervised"]
    assert f["explains"]["ok_candidates_definition"]["holds"] is True


# --------------------------------------------------------------------- 13-15 current/next
def test_13_current_and_next_spot_may_share_id(art):
    a = art("current_same_spot_future_target_test.json")
    assert a["corrected_name"] == "CurrentFrameIsNotUsedAsFutureTarget"
    assert "CurrentSpotIsNotUsedAsNextTarget" in a["supersedes"]
    assert a["contract"]["next_equals_current_allowed"] is True
    syn = a["synthetic_positive_case"]
    assert syn["current_spot_idx"] == 7
    assert syn["target_spot_idx"] == 7, "caso positivo deveria manter o mesmo spot"
    assert syn["same_id_permitted"] is True
    assert syn["reason"] == "OK"
    assert syn["entry_after_label"] is True
    assert syn["target_entry_frame"] > 0
    assert a["gate"]["same_id_permitted_and_measured"] is True


def test_14_current_frame_cannot_serve_as_future_evidence(art, sealed_supervised, m):
    a = art("current_same_spot_future_target_test.json")
    assert a["real_data"]["rows_with_entry_at_or_before_label"] == 0
    assert a["gate"]["current_frame_used_as_future"] == 0
    assert a["real_data"]["min_entry_offset_frames"] > 0
    assert a["real_data"]["sources_used"] == ["FUTURE_STABLE_SPOT"]

    offsets = [r["NextTacticalSpotEntryFrame"] - r["label_frame"] for r in sealed_supervised]
    assert min(offsets) == a["real_data"]["min_entry_offset_frames"]
    assert min(offsets) >= m.FUTURE_STEP_FRAMES

    # varredura pura: nenhum run pode comecar no frame atual (frame + step)
    near = np.full(64, 7, dtype=np.int32)
    dist = np.full(64, 10.0, dtype=np.float32)
    alive = np.ones(64, dtype=bool)
    runs = m.scan_spot_runs(near, dist, alive, frame=0, limit=60, tolerance=180.0, step=4)
    assert runs and runs[0]["start_frame"] > 0


def test_15_same_spot_future_target_requires_dwell(art, sealed_supervised, m):
    a = art("current_same_spot_future_target_test.json")
    syn = a["synthetic_positive_case"]
    assert syn["short_horizon_rejected"] is True
    assert syn["short_horizon_reason"] == "DWELL_NOT_REACHED"
    assert syn["target_dwell_frames"] >= m.MIN_DWELL_FRAMES
    assert a["real_data"]["min_dwell_frames"] >= m.MIN_DWELL_FRAMES
    assert min(r["NextTacticalSpotDwellFrames"] for r in sealed_supervised) >= m.MIN_DWELL_FRAMES

    near = np.full(64, 7, dtype=np.int32)
    dist = np.full(64, 10.0, dtype=np.float32)
    alive = np.ones(64, dtype=bool)
    runs_short = m.scan_spot_runs(near, dist, alive, frame=0, limit=12,
                                  tolerance=180.0, step=4)
    tgt, reason = m.pick_target(runs_short, 7, "MID", "MID", m.MIN_DWELL_FRAMES)
    assert tgt is None
    assert reason == "DWELL_NOT_REACHED"
    runs_ok = m.scan_spot_runs(near, dist, alive, frame=0, limit=60,
                               tolerance=180.0, step=4)
    tgt_ok, reason_ok = m.pick_target(runs_ok, 7, "MID", "MID", m.MIN_DWELL_FRAMES)
    assert tgt_ok is not None and reason_ok == "OK"
    assert tgt_ok["spot_idx"] == 7 and tgt_ok["dwell_frames"] >= m.MIN_DWELL_FRAMES


# --------------------------------------------------------------------- 16-18 hashes
def test_16_pilot_output_hash_is_reproducible(art):
    assert sha256_file(PILOT_2B105) == PILOT_SHA
    base = BASE_RUN / "pilot_baseline.parquet"
    assert base.exists(), "replay baseline ausente no caminho canonico"
    assert sha256_file(base) == PILOT_SHA, "o replay baseline nao reproduz o piloto 2B.10.5"

    entries = art("protected_hashes.json")["block_previous_marco_artifacts"]["entries"]
    pilot = next(e for e in entries if e["key"] == "pilot_2b105_parquet")
    assert pilot["exists"] is True
    assert pilot["sha256"] == PILOT_SHA
    assert pilot["expected_sha256"] == PILOT_SHA
    assert pilot["matches_expected"] is True


def test_17_original_dataset_remains_unchanged(art):
    b = art("protected_hashes.json")["block_original_inputs"]
    assert b["baseline"]["watched"] == 15
    assert len(b["entries"]) == b["baseline"]["watched"]
    assert b["all_pairs_same_file"] is True
    assert b["cross_file_comparisons"] == 0
    assert b["all_immutable_unchanged"] is True
    for e in b["entries"]:
        assert e["same_file"] is True
        assert e["path"] == e["baseline_path"], "hash comparado entre arquivos diferentes"
        assert e["unchanged"] is True
        assert len(e["baseline_sha256"]) == 64
        assert sha256_file(REPO / e["path"]) == e["baseline_sha256"], e["path"]


def test_18_onnx_remains_unchanged(art):
    p = art("protected_hashes.json")
    assert p["onnx_changed"] is False
    assert p["retrained"] is False
    assert p["authority_granted"] is False
    assert p["src_files_written_in_window"] == 0
    assert p["thresholds"]["changed_in_this_marco"] is False
    assert p["thresholds"]["observed_constants"], "thresholds nao lidos do contrato"

    snap = json.loads((REPAIR / "input_snapshot.json").read_text(encoding="utf-8"))
    for key, rec in snap["files"].items():
        if not key.startswith("onnx"):
            continue
        assert sha256_file(REPO / rec["path"]) == rec["sha256"], f"{key} alterado"
        ent = next(e for e in p["block_original_inputs"]["entries"] if e["key"] == key)
        assert ent["unchanged"] is True
        assert ent["current_sha256"] == rec["sha256"]
