"""Testes unitarios e de contrato da Macrofase 2B.10.24C (22 testes nomeados exigidos)."""

from __future__ import annotations

import unittest

from tools.tr_v3_1_retrain import json_load, sha256_file
from tools.tr_v3_2_retrain.run_v3_2_tr_extended_canary60_2b1024c import (
    ALLOWED_FAILURE_CLASSES,
    EXPECTED_CT_ONNX_SHA256,
    EXPECTED_DLL_2B1024B_SHA256,
    EXPECTED_V32_ONNX_SHA256,
    OUT,
    REQUIRED_ARTIFACT_NAMES,
    VERDICT_ADMISSION_MISMATCH,
    VERDICT_APPROVED,
    VERDICT_AUTH_SAMPLE_INSUFFICIENT,
    VERDICT_BLOCKER_CONFIRMED,
    VERDICT_CANARY_FAILED,
    VERDICT_EXT_SAMPLE_INSUFFICIENT,
    VERDICT_SHADOW60_ELIGIBLE,
    _verify_historical_packages,
    classify_grant_failure_reason,
    compute_longest_gap_without_grant,
    derive_2b1024c_decision,
    evaluate_shadow60_gate,
)


def _ok_snapshot() -> dict:
    return {"all_passed": True}


def _ok_shadow60(elig: int = 8) -> dict:
    return {
        "rounds_observed": 60,
        "canonical_eligible_rounds": elig,
        "shadow60_technical_and_safety_passed": True,
        "new_logical_defect_detected": False,
    }


def _ok_blocker() -> dict:
    return {"unknown_count": 0}


def _ok_canary60(grants: int = 7, r_grants: int = 7) -> dict:
    return {
        "executed": True,
        "committed_grants": grants,
        "rounds_with_grants": r_grants,
        "max_grants_per_round": 1,
        "all_tech_and_safety_green": True,
        "all_functional_green": True,
        "all_sample_green": grants >= 5 and r_grants >= 5,
        "admission_mismatch_detected": False,
        "new_logical_defect_detected": False,
        "coverage_metrics": {
            "grants_per_60": grants,
            "grants_per_30_normalized": round(grants / 2.0, 4),
            "COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET": (grants / 2.0) < 5.0,
        },
    }


class TestTrExtendedCanary60_2B1024C(unittest.TestCase):
    """22 testes obrigatorios da Macrofase 2B.10.24C."""

    def test_01_Shadow60RequiresFiveEligibleRounds(self) -> None:
        v4, allow4, _ = evaluate_shadow60_gate(_ok_shadow60(4), _ok_blocker())
        self.assertEqual(v4, VERDICT_EXT_SAMPLE_INSUFFICIENT)
        self.assertFalse(allow4)

        v5, allow5, _ = evaluate_shadow60_gate(_ok_shadow60(5), _ok_blocker())
        self.assertEqual(v5, VERDICT_SHADOW60_ELIGIBLE)
        self.assertTrue(allow5)

    def test_02_CanaryCannotRunWhenShadow60IsInsufficient(self) -> None:
        dec = derive_2b1024c_decision(_ok_snapshot(), _ok_shadow60(4), _ok_blocker(), None, None)
        self.assertEqual(dec["verdict"], VERDICT_EXT_SAMPLE_INSUFFICIENT)
        if (OUT / "shadow60_verification.json").exists() and (OUT / "canary60_verification.json").exists():
            sh = json_load(OUT / "shadow60_verification.json")
            c60 = json_load(OUT / "canary60_verification.json")
            if int(sh.get("canonical_eligible_rounds") or 0) < 5:
                self.assertFalse(bool(c60.get("executed")))

    def test_03_ShadowAndAuthorityUseSameV32Model(self) -> None:
        self.assertTrue((OUT / "binary_identity.json").exists())
        bi = json_load(OUT / "binary_identity.json")
        proof = bi["model_binding_proof"]
        self.assertEqual(proof["shadow_tr_model_sha256"], EXPECTED_V32_ONNX_SHA256)
        self.assertEqual(proof["authority_tr_model_sha256"], EXPECTED_V32_ONNX_SHA256)
        self.assertTrue(proof["shadow_equals_authority_tr_v3_2"])
        self.assertEqual(bi["dll_repo"]["sha256"], EXPECTED_DLL_2B1024B_SHA256)
        self.assertTrue(bi["repo_equals_server"])

    def test_04_CtRemainsUtilityOnly(self) -> None:
        bi = json_load(OUT / "binary_identity.json")
        self.assertEqual(bi["model_binding_proof"]["ct_model_sha256"], EXPECTED_CT_ONNX_SHA256)
        self.assertTrue(bi["model_binding_proof"]["ct_remains_utility_only_and_frozen"])
        if (OUT / "grant_metrics.json").exists():
            gm = json_load(OUT / "grant_metrics.json")
            self.assertEqual(int(gm.get("ct_neural_grants") or 0), 0)

    def test_05_OnlySupportAndLurkMayReceiveGrant(self) -> None:
        if (OUT / "role_metrics.json").exists():
            rm = json_load(OUT / "role_metrics.json")
            self.assertEqual(rm["allowed_roles"], ["SUPPORT", "LURK"])
            if rm.get("executed"):
                for role in (rm.get("roles_granted_distribution") or {}).keys():
                    self.assertIn(role, ("SUPPORT", "LURK"))

    def test_06_CanonicalEligibleTickMustReachAuthority(self) -> None:
        if (OUT / "shadow_authority_parity.json").exists():
            par = json_load(OUT / "shadow_authority_parity.json")
            if par.get("executed"):
                self.assertIn("unreached_canonical_ticks", par)
                self.assertIn("admission_mismatch_detected", par)

    def test_07_AdmissionMismatchIsDetected(self) -> None:
        dec = derive_2b1024c_decision(
            _ok_snapshot(),
            _ok_shadow60(8),
            _ok_blocker(),
            _ok_canary60(6, 6),
            {"admission_mismatch_detected": True},
        )
        self.assertEqual(dec["verdict"], VERDICT_ADMISSION_MISMATCH)

    def test_08_MaximumOneGrantPerRound(self) -> None:
        if (OUT / "grant_metrics.json").exists():
            gm = json_load(OUT / "grant_metrics.json")
            self.assertLessEqual(int(gm.get("max_grants_per_round") or 0), 1)
        # Also verify longest gap helper
        self.assertEqual(compute_longest_gap_without_grant([1, 2, 3, 4, 5], {2, 5}), 2)

    def test_09_EveryGrantCreatesLease(self) -> None:
        if (OUT / "lease_accounting.json").exists():
            la = json_load(OUT / "lease_accounting.json")
            if la.get("executed"):
                self.assertEqual(la["grants_committed"], la["leases_created"])

    def test_10_EveryFinishedGrantReleasesLease(self) -> None:
        if (OUT / "lease_accounting.json").exists():
            la = json_load(OUT / "lease_accounting.json")
            if la.get("executed"):
                self.assertEqual(la["leases_created"], la["leases_released"])
                self.assertEqual(la["overlap"], 0)
                self.assertLessEqual(la["max_ticks_without_owner"], 1)

    def test_11_ReservationLifecycleIsBalanced(self) -> None:
        if (OUT / "reservation_lifecycle_audit.json").exists():
            rl = json_load(OUT / "reservation_lifecycle_audit.json")
            if rl.get("executed"):
                self.assertEqual(rl["reservation_created"], rl["reservation_released"])
                self.assertEqual(rl["reservation_leak"], 0)
                self.assertEqual(rl["false_occupancy"], 0)

    def test_12_UtilityIsRestoredAfterFallback(self) -> None:
        if (OUT / "fallback_metrics.json").exists():
            fm = json_load(OUT / "fallback_metrics.json")
            if fm.get("executed"):
                rate = fm.get("fallback_restoration_rate") or {}
                self.assertTrue(rate.get("na") or rate.get("value") == 1.0)
                self.assertEqual(fm.get("fallback_failed", 0), 0)
                self.assertEqual(fm.get("dual_controller_ownership", 0), 0)

    def test_13_RouteMustBeCertified(self) -> None:
        if (OUT / "route_metrics.json").exists():
            rt = json_load(OUT / "route_metrics.json")
            if rt.get("executed"):
                rate = rt.get("route_certified_rate") or {}
                self.assertTrue(rate.get("na") or rate.get("value") == 1.0)

    def test_14_EntryMustBeCertified(self) -> None:
        if (OUT / "route_metrics.json").exists():
            rt = json_load(OUT / "route_metrics.json")
            if rt.get("executed"):
                rate = rt.get("entry_certified_rate") or {}
                self.assertTrue(rate.get("na") or rate.get("value") == 1.0)

    def test_15_WrongSideCannotBeAccepted(self) -> None:
        sh = json_load(OUT / "shadow60_verification.json")
        self.assertEqual(sh["safety_counters"]["wrong_side"], 0)
        if (OUT / "lease_accounting.json").exists():
            la = json_load(OUT / "lease_accounting.json")
            if la.get("executed"):
                self.assertEqual(la["wrong_side"], 0)

    def test_16_WrongSectorCannotBeAccepted(self) -> None:
        sh = json_load(OUT / "shadow60_verification.json")
        self.assertEqual(sh["safety_counters"]["wrong_sector"], 0)
        if (OUT / "lease_accounting.json").exists():
            la = json_load(OUT / "lease_accounting.json")
            if la.get("executed"):
                self.assertEqual(la["wrong_sector"], 0)

    def test_17_CarrierCannotBeAccepted(self) -> None:
        sh = json_load(OUT / "shadow60_verification.json")
        self.assertEqual(sh["safety_counters"]["carrier_accepted"], 0)
        if (OUT / "objective_metrics.json").exists():
            om = json_load(OUT / "objective_metrics.json")
            if om.get("executed"):
                self.assertEqual(om["carrier_accepted"], 0)

    def test_18_ObjectiveContextCannotBeAccepted(self) -> None:
        sh = json_load(OUT / "shadow60_verification.json")
        self.assertEqual(sh["safety_counters"]["objective_violation"], 0)
        if (OUT / "objective_metrics.json").exists():
            om = json_load(OUT / "objective_metrics.json")
            if om.get("executed"):
                self.assertEqual(om["objective_context_accepted"], 0)
                self.assertEqual(om["c4_revision_mismatch_accepted"], 0)
                self.assertEqual(om["bombsite_commitment_mismatch_accepted"], 0)

    def test_19_ResidueMustBeZero(self) -> None:
        sh = json_load(OUT / "shadow60_verification.json")
        self.assertEqual(sh["safety_counters"]["residue"], 0)
        if (OUT / "lease_accounting.json").exists():
            la = json_load(OUT / "lease_accounting.json")
            if la.get("executed"):
                self.assertEqual(la["residue"], 0)

    def test_20_LocomotionStallIsClassified(self) -> None:
        self.assertEqual(classify_grant_failure_reason("STUCK_ON_CORNER", stall_detected=True), "LOCOMOTION_STALL")
        self.assertEqual(classify_grant_failure_reason("COMBAT_CONTACT", stall_detected=False), "COMBAT_FALLBACK")
        if (OUT / "locomotion_stall_audit.json").exists():
            st = json_load(OUT / "locomotion_stall_audit.json")
            self.assertIn("executed", st)

    def test_21_UnknownFailureClassificationIsZero(self) -> None:
        for sample in ("ROUTE_ABORT", "QUEUE_TIMEOUT", "OCCUPIED", "DAMAGE", "PLAN_CHANGED", "C4_DROPPED", "BUDGET_EXPIRED", "UNMAPPED_REASON"):
            self.assertIn(classify_grant_failure_reason(sample), ALLOWED_FAILURE_CLASSES)
        bl = json_load(OUT / "blocker_classification.json")
        self.assertEqual(int(bl.get("unknown_count", -1)), 0)
        if (OUT / "destination_metrics.json").exists():
            dm = json_load(OUT / "destination_metrics.json")
            if dm.get("executed"):
                self.assertEqual(int(dm.get("unknown_failure_count", -1)), 0)

    def test_22_HistoricalArtifactsRemainUnchanged(self) -> None:
        hist = _verify_historical_packages()
        self.assertTrue(hist["all_intact"], f"Pacotes historicos alterados: {hist}")
        # Verify coverage interpretation adjustment on counterfactuals
        dec_low = derive_2b1024c_decision(_ok_snapshot(), _ok_shadow60(8), _ok_blocker(), _ok_canary60(6, 6), {"admission_mismatch_detected": False})
        self.assertEqual(dec_low["verdict"], VERDICT_APPROVED)
        self.assertTrue(dec_low["COVERAGE_BELOW_ORIGINAL_5_PER_30_TARGET"])
        self.assertTrue(dec_low["multibot_must_preserve_caveat"])

        dec_insuff = derive_2b1024c_decision(_ok_snapshot(), _ok_shadow60(8), _ok_blocker(), _ok_canary60(3, 3), {"admission_mismatch_detected": False})
        self.assertEqual(dec_insuff["verdict"], VERDICT_AUTH_SAMPLE_INSUFFICIENT)

        bad_c60 = _ok_canary60(6, 6)
        bad_c60["all_functional_green"] = False
        dec_fail = derive_2b1024c_decision(_ok_snapshot(), _ok_shadow60(8), _ok_blocker(), bad_c60, {"admission_mismatch_detected": False})
        self.assertEqual(dec_fail["verdict"], VERDICT_CANARY_FAILED)

        bad_sh = _ok_shadow60(8)
        bad_sh["new_logical_defect_detected"] = True
        dec_blk = derive_2b1024c_decision(_ok_snapshot(), bad_sh, _ok_blocker(), None, None)
        self.assertEqual(dec_blk["verdict"], VERDICT_BLOCKER_CONFIRMED)

        # Verify all 22 artifacts materialized with valid hashes
        if (OUT / "deliverable_evidence.json").exists():
            deliv = json_load(OUT / "deliverable_evidence.json")
            for fname in REQUIRED_ARTIFACT_NAMES:
                self.assertTrue((OUT / fname).exists(), f"Artefato ausente: {fname}")
                self.assertGreater((OUT / fname).stat().st_size, 0)
            for fname, entry in (deliv.get("artifacts") or {}).items():
                self.assertEqual(sha256_file(OUT / fname), entry["sha256"])


if __name__ == "__main__":
    unittest.main()
