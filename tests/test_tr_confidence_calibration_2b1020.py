"""
MACROFASE 2B.10.20 — FASE I: 17 Testes Obrigatorios de Calibracao TR,
Paridade de Mascaras, Separacao Semantica e Seguranca Sem Vazamento.
"""
from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any, Dict

import numpy as np
import pytest

REPO = Path(__file__).resolve().parents[1]
TOOLS_DIR = REPO / "tools" / "phase3a_training"
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import tr_confidence_calibration_core_2b1020 as CORE  # noqa: E402
import v3_common_2b108 as C  # noqa: E402


def _make_synthetic_infer(
    contracts: Dict[str, Any],
    n_ct: int = 40,
    n_tr: int = 60,
    tr_true_spot: int = 38,   # tr_b_apps_house_staging (valido em TR runtime & allowlist)
    tr_pred_spot: int = 38,
    tr_spot_logit_high: float = 2.5,
    ct_true_spot: int = 5,    # b_short_pillar_hold_apps (CT)
) -> Dict[str, np.ndarray]:
    n = n_ct + n_tr
    tr_chain = CORE.build_runtime_mask_chain(contracts, team_is_tr=True)
    ct_chain = CORE.build_runtime_mask_chain(contracts, team_is_tr=False)

    team = np.array([0] * n_ct + [1] * n_tr, dtype=np.int64)
    state_logits = np.full((n, 7), -5.0, dtype=np.float32)
    state_logits[:, 2] = 4.0  # STAGING (conf ~0.99)
    sec_logits = np.full((n, 5), -1.0, dtype=np.float32)
    sec_logits[:, 1] = 2.0    # B

    spot_logits_raw = np.full((n, 53), -2.0, dtype=np.float32)
    spot_logits_raw[:n_ct, ct_true_spot] = 2.5
    spot_logits_raw[n_ct:, tr_pred_spot] = tr_spot_logit_high

    spot_true = np.array([ct_true_spot] * n_ct + [tr_true_spot] * n_tr, dtype=np.int64)
    cand_rt = np.where(team[:, None] == 1, tr_chain["effective_mask"][None, :], ct_chain["effective_mask"][None, :])
    cand_tr = np.where(team[:, None] == 1, tr_chain["train_candidate_mask"][None, :], ct_chain["train_candidate_mask"][None, :])

    return {
        "n": np.array([n], dtype=np.int64),
        "team": team,
        "demo_code": np.zeros(n, dtype=np.int64),
        "round_start": np.zeros(n, dtype=np.int64),
        "slot": np.array([0] * n_ct + [2] * n_tr, dtype=np.int64),
        "label_frame": np.arange(n, dtype=np.int64),
        "role_idx": np.zeros(n, dtype=np.int64),   # SUPPORT
        "stage_idx": np.zeros(n, dtype=np.int64),  # MapControl
        "causal_state": np.full(n, 2, dtype=np.int64),
        "causal_state_mask": np.ones(n, dtype=bool),
        "next_sector": np.ones(n, dtype=np.int64),  # B
        "next_sector_mask": np.ones(n, dtype=bool),
        "spot": spot_true,
        "spot_mask": np.ones(n, dtype=bool),
        "candidate_mask_runtime": cand_rt,
        "candidate_mask_train": cand_tr,
        "state_logits": state_logits,
        "next_sector_logits": sec_logits,
        "spot_logits_raw": spot_logits_raw,
        "spot_logits_masked": spot_logits_raw,
        "has_valid_candidate": np.ones(n, dtype=bool),
    }


def _zero_replay(contracts, thresholds, t_state=1.0, t_sector=1.0, t_spot=1.0):
    return {
        "total_rounds_replayed": 30,
        "projected_eligible_rounds": 0,
        "projected_grants": 0,
        "wilson_95": CORE.wilson_interval(0, 30),
        "total_eligible_ticks_pre_grant": 0,
        "ticks_discarded_after_first_winner": 0,
        "winner_per_round": {},
        "spot_temperature_replay_mode": "SYNTHETIC_UNIT_TEST",
        "unsafe_counts": {k: 0 for k in ("wrong_side_accepted", "wrong_sector_accepted", "role_incompatible_accepted", "carrier_accepted", "objective_accepted", "uncertified_accepted", "unreachable_accepted", "total_unsafe")},
    }


def test_CtAndTrMetricsAreSeparated():
    contracts = CORE.load_runtime_contracts()
    inf = _make_synthetic_infer(contracts, tr_true_spot=38, tr_pred_spot=38)
    dec1 = CORE.compute_decoded_and_stability(inf, contracts)
    ct1 = CORE.evaluate_acceptance_on_inference(inf, dec1, contracts, team_code=0, thresholds=CORE.BASELINE_THRESHOLDS)

    # Corrompe exclusivamente linhas TR
    inf2 = dict(inf)
    lg = inf["spot_logits_raw"].copy()
    lg[inf["team"] == 1] = -3.0
    inf2["spot_logits_raw"] = lg
    dec2 = CORE.compute_decoded_and_stability(inf2, contracts)
    ct2 = CORE.evaluate_acceptance_on_inference(inf2, dec2, contracts, team_code=0, thresholds=CORE.BASELINE_THRESHOLDS)
    tr2 = CORE.evaluate_acceptance_on_inference(inf2, dec2, contracts, team_code=1, thresholds=CORE.BASELINE_THRESHOLDS)

    assert ct1 == ct2
    assert tr2["spot_supervised_accepted"] == 0
    assert ct1["team"] == "CT" and tr2["team"] == "TR"


def test_CalibrationUsesValidationOnly():
    rng = np.random.default_rng(7)
    lg = rng.normal(size=(40, 5))
    y = rng.integers(0, 5, size=40)
    res = CORE.fit_temperature_scalar_validation_only(lg, y, "validation")
    assert res["temperature"] > 0.0 and res["argmax_preserved"] is True

    for forbidden in ("test", "canary30", "shadow30", "train"):
        with pytest.raises(ValueError, match="CONTAMINACAO BLOQUEADA"):
            CORE.fit_temperature_scalar_validation_only(lg, y, forbidden)
        with pytest.raises(ValueError, match="CONTAMINACAO BLOQUEADA"):
            CORE.fit_isotonic_pava_auxiliary(np.linspace(0.1, 0.9, 10), np.ones(10), forbidden)
        with pytest.raises(ValueError, match="CONTAMINACAO BLOQUEADA"):
            CORE.fit_platt_1d_auxiliary(np.linspace(0.1, 0.9, 10), np.ones(10), forbidden)


def test_TestSplitRemainsFrozen(tmp_path: Path):
    contracts = CORE.load_runtime_contracts()
    val_inf = _make_synthetic_infer(contracts, tr_true_spot=38, tr_pred_spot=49)
    test_inf = _make_synthetic_infer(contracts, tr_true_spot=38, tr_pred_spot=49)

    state = {"calls": 0, "frozen_existed_before_test": False}

    def _test_once(c):
        state["calls"] += 1
        cand_p = tmp_path / "calibration_candidate.json"
        state["frozen_existed_before_test"] = cand_p.exists()
        assert cand_p.exists() and CORE.json_load(cand_p)["selected_on"] == "VALIDATION_ONLY"
        return test_inf

    dec = CORE.run_full_offline_pipeline_phases_b_to_h(
        out_dir=tmp_path,
        val_infer_override=val_inf,
        test_infer_fn=_test_once,
        replay_fn=_zero_replay,
    )
    assert state["calls"] == 1
    assert state["frozen_existed_before_test"] is True
    assert dec["test_eval_count"] == 1
    assert dec["selected_on"] == "VALIDATION_ONLY"


def test_FramesFromSameRoundCannotCrossSplits(tmp_path: Path):
    tr_cov, _, _ = CORE.run_phase_b_dataset_audit(tmp_path)
    leak = tr_cov["leakage_audit"]
    assert leak["demo_overlap_train_val"] == []
    assert leak["demo_overlap_train_test"] == []
    assert leak["demo_overlap_val_test"] == []
    assert leak["round_overlap_train_val"] == 0
    assert leak["round_overlap_train_test"] == 0
    assert leak["round_overlap_val_test"] == 0
    assert leak["zero_leakage_verified"] is True


def test_RawAndMaskedSpotProbabilitiesAreRecorded():
    contracts = CORE.load_runtime_contracts()
    inf = _make_synthetic_infer(contracts, n_ct=5, n_tr=5)
    dec = CORE.compute_decoded_and_stability(inf, contracts)
    tr_eff = CORE.build_runtime_mask_chain(contracts, team_is_tr=True)["effective_mask"]
    assert np.allclose(dec["p_spot_raw"].sum(axis=1), 1.0, atol=1e-5)
    assert np.allclose(dec["p_spot_masked"].sum(axis=1), 1.0, atol=1e-5)
    # Em linhas TR, fora da effectiveMask a probabilidade mascarada deve ser exatamente 0
    assert float(dec["p_spot_masked"][5:, ~tr_eff].max()) == 0.0
    assert float(dec["p_spot_raw"][5:, ~tr_eff].max()) > 0.0


def test_EffectiveMaskCardinalityIsRecorded():
    contracts = CORE.load_runtime_contracts()
    tr_c = CORE.build_runtime_mask_chain(contracts, team_is_tr=True)
    ct_c = CORE.build_runtime_mask_chain(contracts, team_is_tr=False)
    assert int(tr_c["effective_mask"].sum()) == 24
    assert int(ct_c["effective_mask"].sum()) == 18
    assert int(tr_c["train_candidate_mask"].sum()) == 27
    assert int(ct_c["train_candidate_mask"].sum()) == 42
    assert int(tr_c["authoritative_canary_mask"].sum()) == 17
    assert int(ct_c["authoritative_canary_mask"].sum()) == 15


def test_CorrectSpotRemovalByMaskIsDetected():
    contracts = CORE.load_runtime_contracts()
    tr_eff = CORE.build_runtime_mask_chain(contracts, team_is_tr=True)["effective_mask"]
    # Spot 5 (b_short_pillar_hold_apps) eh CT_ONLY -> fora da effectiveMask TR
    assert not tr_eff[5]
    inf = _make_synthetic_infer(contracts, n_ct=4, n_tr=10, tr_true_spot=5, tr_pred_spot=38)
    tr_mask = inf["team"] == 1
    removed = (~tr_eff[inf["spot"][tr_mask]]).sum()
    assert int(removed) == 10


def test_TemperatureScalingDoesNotChangeArgmax():
    rng = np.random.default_rng(123)
    logits = rng.normal(size=(50, 53))
    mask = np.zeros(53, dtype=bool)
    mask[:24] = True
    base_argmax = np.argmax(CORE.softmax_np(logits, mask=mask, temperature=1.0), axis=1)
    for t in (0.25, 0.65, 1.0, 1.5, 4.0):
        cal_argmax = np.argmax(CORE.softmax_np(logits, mask=mask, temperature=t), axis=1)
        assert np.array_equal(base_argmax, cal_argmax)


def test_TrThresholdCandidateDoesNotModifyCtThreshold(tmp_path: Path):
    contracts = CORE.load_runtime_contracts()
    inf = _make_synthetic_infer(contracts)
    dec = CORE.run_full_offline_pipeline_phases_b_to_h(
        out_dir=tmp_path,
        val_infer_override=inf,
        test_infer_fn=lambda _: inf,
        replay_fn=_zero_replay,
    )
    cand_doc = CORE.json_load(tmp_path / "calibration_candidate.json")
    assert cand_doc["ct_thresholds_frozen_unchanged"] == CORE.BASELINE_THRESHOLDS
    assert dec["test_eval_count"] == 1


def test_CarrierAndObjectiveGatesRemainUnchanged():
    contracts = CORE.load_runtime_contracts()
    # Replay causal com thresholds relaxados nao pode aceitar nenhum carrier nem objective-blocked
    relaxed = {"state": 0.0, "sector": 0.0, "spot": 0.0, "joint_margin": -10.0, "stability": 1}
    rep = CORE.replay_shadow30_causal(contracts, relaxed)
    assert rep["unsafe_counts"]["carrier_accepted"] == 0
    assert rep["unsafe_counts"]["objective_accepted"] == 0
    assert rep["unsafe_counts"]["role_incompatible_accepted"] == 0

    # Offline: BOMB_CARRIER e PostPlant bloqueados mesmo com confianca alta
    inf = _make_synthetic_infer(contracts, n_ct=2, n_tr=10, tr_true_spot=38, tr_pred_spot=38, tr_spot_logit_high=4.0)
    inf["role_idx"][2:7] = C.ROLE_MAP["BOMB_CARRIER"]
    inf["stage_idx"][7:] = C.STAGE_MAP["PostPlant"]
    dec = CORE.compute_decoded_and_stability(inf, contracts)
    ev = CORE.evaluate_acceptance_on_inference(inf, dec, contracts, team_code=1, thresholds=CORE.BASELINE_THRESHOLDS)
    assert ev["accepted_all_rows"] == 0
    assert ev["unsafe"]["role_incompatible_accepted"] == 0
    assert ev["unsafe"]["objective_context_accepted"] == 0


def test_SafetyPrecisionIsComputed():
    contracts = CORE.load_runtime_contracts()
    # 10 linhas TR com estabilidade >= 5: 6 corretas + 4 erradas apos estabilidade -> prec conhecida
    inf = _make_synthetic_infer(contracts, n_ct=2, n_tr=10, tr_true_spot=38, tr_pred_spot=38, tr_spot_logit_high=4.0)
    inf["spot"][8:12] = 49  # 4 ultimas linhas apontam para outro target mantendo pred=38
    dec = CORE.compute_decoded_and_stability(inf, contracts)
    ev = CORE.evaluate_acceptance_on_inference(inf, dec, contracts, team_code=1, thresholds=CORE.BASELINE_THRESHOLDS)
    # Primeiras 4 linhas TR tem stability 1..4 (<5), ultimas 6 tem stability 5..10: 2 corretas (idx 6,7) + 4 erradas (8..11) -> 2/6
    assert ev["spot_precision"]["formula"] == "2/6"
    assert abs(float(ev["spot_precision"]["value"]) - (2.0 / 6.0)) < 1e-6


def test_CoverageIsComputed():
    contracts = CORE.load_runtime_contracts()
    inf = _make_synthetic_infer(contracts, n_ct=2, n_tr=10, tr_true_spot=38, tr_pred_spot=38, tr_spot_logit_high=4.0)
    dec = CORE.compute_decoded_and_stability(inf, contracts)
    ev = CORE.evaluate_acceptance_on_inference(inf, dec, contracts, team_code=1, thresholds=CORE.BASELINE_THRESHOLDS)
    assert ev["spot_acceptance_coverage"]["formula"] == "6/10"
    assert ev["spot_recall_coverage"]["formula"] == "6/10"
    assert CORE.wilson_interval(0, 0)["na"] is True


def test_CalibrationCandidateRequiresZeroUnsafeAccepts(tmp_path: Path):
    contracts = CORE.load_runtime_contracts()
    inf = _make_synthetic_infer(contracts, n_ct=10, n_tr=30, tr_true_spot=38, tr_pred_spot=38, tr_spot_logit_high=4.0)

    def _unsafe_replay(c, thr, t_state=1.0, t_sector=1.0, t_spot=1.0):
        rep = _zero_replay(c, thr, t_state, t_sector, t_spot)
        rep["projected_eligible_rounds"] = 10
        rep["projected_grants"] = 10
        rep["unsafe_counts"]["wrong_sector_accepted"] = 2
        rep["unsafe_counts"]["total_unsafe"] = 2
        return rep

    dec = CORE.run_full_offline_pipeline_phases_b_to_h(
        out_dir=tmp_path,
        val_infer_override=inf,
        test_infer_fn=lambda _: inf,
        replay_fn=_unsafe_replay,
    )
    assert dec["ready_conditions"]["candidate_tr_unsafe_accepts_zero"] is False
    assert dec["verdict"] != CORE.VERDICT_CALIBRATION_READY


def test_RetrainRequiredWhenTopFiveIsWrong(tmp_path: Path):
    contracts = CORE.load_runtime_contracts()
    # Target 38 (valido em TR effectiveMask), mas predicao coloca score minimo em 38 e concentra tudo em 49 -> Top-5 errado
    val_inf = _make_synthetic_infer(contracts, n_ct=10, n_tr=30, tr_true_spot=38, tr_pred_spot=49, tr_spot_logit_high=4.0)
    val_inf["spot_logits_raw"][10:, 38] = -25.0
    test_inf = _make_synthetic_infer(contracts, n_ct=10, n_tr=30, tr_true_spot=38, tr_pred_spot=49, tr_spot_logit_high=4.0)
    test_inf["spot_logits_raw"][10:, 38] = -25.0

    dec = CORE.run_full_offline_pipeline_phases_b_to_h(
        out_dir=tmp_path,
        val_infer_override=val_inf,
        test_infer_fn=lambda _: test_inf,
        replay_fn=_zero_replay,
    )
    assert dec["verdict"] == CORE.VERDICT_RETRAIN_REQUIRED
    assert dec["allow_conditional_shadow_phase_j"] is False


def test_PipelineDefectDetectedWhenConfidenceSemanticsDiverge(tmp_path: Path):
    contracts = CORE.load_runtime_contracts()
    # Target 5 (CT_ONLY) removido em 100% pela effectiveMask TR (>25% removidos) -> PIPELINE_DEFECT
    val_inf = _make_synthetic_infer(contracts, n_ct=10, n_tr=30, tr_true_spot=5, tr_pred_spot=38, tr_spot_logit_high=2.5)
    test_inf = _make_synthetic_infer(contracts, n_ct=10, n_tr=30, tr_true_spot=5, tr_pred_spot=38, tr_spot_logit_high=2.5)

    dec = CORE.run_full_offline_pipeline_phases_b_to_h(
        out_dir=tmp_path,
        val_infer_override=val_inf,
        test_infer_fn=lambda _: test_inf,
        replay_fn=_zero_replay,
    )
    assert dec["verdict"] == CORE.VERDICT_PIPELINE_DEFECT
    assert dec["allow_conditional_shadow_phase_j"] is False


def test_ExistingCtSingleBehaviorRemainsUnchanged():
    ct_coord = (REPO / "src" / "CsBotManager" / "PositioningV3CtSingleAuthorityCoordinator.cs").read_text(encoding="utf-8")
    assert "MinStateConfidence = 0.80f" in ct_coord
    assert "MinSectorConfidence = 0.35f" in ct_coord
    assert "MinSpotConfidence = 0.35f" in ct_coord
    assert "MinJointMargin = 0.30f" in ct_coord
    assert "RequiredStabilityCycles = 5" in ct_coord

    ct_deliv = CORE.json_load(CORE.SEALED_PACKAGE_PATHS["2B.10.17.10"])
    assert ct_deliv["verdict"] == "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT"


def test_HistoricalArtifactsRemainUnchanged(tmp_path: Path):
    snap, prot = CORE.run_phase_a_integrity(tmp_path)
    assert snap["all_core_intact"] is True
    assert snap["all_sealed_packages_intact"] is True
    assert prot["all_intact"] is True
    assert snap["baseline_dll_sha256"] == CORE.EXPECTED_BASELINE_DLL_SHA256
    assert any(a["code"] == "HISTORICAL_MANIFEST_SELF_REFERENCE_BUG" for a in snap["historical_manifest_anomalies"])
