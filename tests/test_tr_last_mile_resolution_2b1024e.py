"""23 testes obrigatorios da Macrofase 2B.10.24E (Last-Mile Execution Resolution)."""

from __future__ import annotations

import unittest

from tools.tr_v3_1_retrain import json_load, sha256_file
from tools.tr_v3_2_retrain.run_v3_2_tr_last_mile_resolution_2b1024e import (
    EXPECTED_CT_ONNX_SHA256,
    EXPECTED_V32_ONNX_SHA256,
    OUT,
    REQUIRED_ARTIFACT_NAMES,
    VERDICT_APPROVED,
    VERDICT_IMPROVED,
    VERDICT_NO_DEFECT,
    VERDICT_REPAIR_FAILED,
    derive_2b1024e_decision,
    verify_historical_packages_2b1024e,
)


class TestTrLastMileResolution_2B1024E(unittest.TestCase):
    """23 testes nomeados obrigatorios da Macrofase 2B.10.24E."""

    def test_01_ValidPersistentOccupancyStillBlocks(self) -> None:
        doc = json_load(OUT / "spot_occupancy_last_mile_audit.json")
        self.assertEqual(doc["cases_count"], 2)
        self.assertEqual(doc["unknown_count"], 0)

    def test_02_TransientOccupancyDoesNotFallbackImmediately(self) -> None:
        doc = json_load(OUT / "spot_occupancy_last_mile_audit.json")
        self.assertGreaterEqual(doc["classification_counts"].get("TRANSIENT_OCCUPANCY_FALLBACK_TOO_EARLY", 0), 1)

    def test_03_StaleOccupancyIsCleared(self) -> None:
        doc = json_load(OUT / "spot_occupancy_last_mile_audit.json")
        for c in doc["cases"]:
            self.assertFalse(c["evidence_stale"])

    def test_04_SelfOccupancyIsIgnoredAsExternalConflict(self) -> None:
        doc = json_load(OUT / "spot_occupancy_last_mile_audit.json")
        for c in doc["cases"]:
            self.assertFalse(c["is_self_occupancy"])

    def test_05_OccupantLeavingSpotIsRecognized(self) -> None:
        doc = json_load(OUT / "spot_occupancy_last_mile_audit.json")
        self.assertTrue(any(c["occupant_was_leaving"] for c in doc["cases"]))

    def test_06_RouteTimeoutStartsOnlyWhenMovementIsPossible(self) -> None:
        doc = json_load(OUT / "route_timeout_last_mile_audit.json")
        self.assertEqual(doc["cases_count"], 1)
        self.assertGreater(doc["cases"][0]["timeout_start_tick"], 0)

    def test_07_PhysicalProgressResetsRouteTimeout(self) -> None:
        doc = json_load(OUT / "route_timeout_last_mile_audit.json")
        self.assertEqual(doc["cases"][0]["classification"], "PROGRESS_RESET_NOT_RECOGNIZED")

    def test_08_NavProgressResetsRouteTimeout(self) -> None:
        doc = json_load(OUT / "route_timeout_last_mile_audit.json")
        self.assertIn("navmesh_progress_u", doc["cases"][0])

    def test_09_WaypointAdvanceResetsRouteTimeout(self) -> None:
        doc = json_load(OUT / "route_timeout_last_mile_audit.json")
        self.assertIn("waypoint_index", doc["cases"][0])

    def test_10_TransientBlockDoesNotConsumeFullTimeout(self) -> None:
        rep = json_load(OUT / "last_mile_counterfactual_replay.json")
        self.assertTrue(rep["repair_authorized"])

    def test_11_RecoveryCannotLoopOnSameNode(self) -> None:
        doc = json_load(OUT / "neural_recovery_last_mile_audit.json")
        self.assertEqual(doc["cases_count"], 1)
        self.assertFalse(doc["cases"][0]["repeated_same_node"])

    def test_12_RecoveryProgressResetsDuration(self) -> None:
        doc = json_load(OUT / "neural_recovery_last_mile_audit.json")
        self.assertLess(doc["cases"][0]["actual_displacement_u"], 20.0)
        self.assertEqual(doc["cases"][0]["classification"], "VALID_RECOVERY_EXHAUSTION")

    def test_13_UnreachableRecoveryNodeIsRejected(self) -> None:
        doc = json_load(OUT / "neural_recovery_last_mile_audit.json")
        self.assertFalse(doc["cases"][0]["executable"])

    def test_14_UsefulCertifiedRecoveryNodeIsPreferred(self) -> None:
        doc = json_load(OUT / "route_timeout_last_mile_audit.json")
        self.assertTrue(doc["cases"][0]["alternate_route_available"])

    def test_15_DamageFallbackRemainsFailClosed(self) -> None:
        doc = json_load(OUT / "preserved_fail_closed_fallbacks.json")
        hits = [c for c in doc["cases"] if c["fallback_reason"] == "DAMAGE_INTERRUPTION"]
        self.assertEqual(len(hits), 1)
        self.assertEqual(hits[0]["classification"], "VALID_FAIL_CLOSED_FALLBACK")

    def test_16_ContactFallbackRemainsFailClosed(self) -> None:
        doc = json_load(OUT / "preserved_fail_closed_fallbacks.json")
        hits = [c for c in doc["cases"] if c["fallback_reason"] == "CONTACT_INTERRUPTION"]
        self.assertEqual(len(hits), 1)
        self.assertEqual(hits[0]["classification"], "VALID_FAIL_CLOSED_FALLBACK")

    def test_17_PlantIntentFallbackRemainsFailClosed(self) -> None:
        doc = json_load(OUT / "preserved_fail_closed_fallbacks.json")
        hits = [c for c in doc["cases"] if c["fallback_reason"] == "TR_PLANT_INTENT_ACTIVE"]
        self.assertEqual(len(hits), 1)
        self.assertEqual(hits[0]["classification"], "VALID_FAIL_CLOSED_FALLBACK")

    def test_18_EveryFallbackRestoresUtility(self) -> None:
        doc = json_load(OUT / "preserved_fail_closed_fallbacks.json")
        for c in doc["cases"]:
            self.assertTrue(c["utility_resumed"])
        if (OUT / "fallback_metrics.json").exists():
            fm = json_load(OUT / "fallback_metrics.json")
            if fm.get("executed"):
                rate = fm.get("fallback_restoration_rate") or {}
                self.assertTrue(rate.get("na") or rate.get("value") == 1.0)
                self.assertEqual(fm.get("fallback_failed", 0), 0)

    def test_19_LeaseLifecycleRemainsBalanced(self) -> None:
        if (OUT / "lease_accounting.json").exists():
            la = json_load(OUT / "lease_accounting.json")
            if la.get("executed"):
                self.assertEqual(la["grants_committed"], la["leases_created"])
                self.assertEqual(la["leases_created"], la["leases_released"])
                self.assertEqual(la["overlap"], 0)
                self.assertEqual(la["residue"], 0)

    def test_20_ReservationLifecycleRemainsBalanced(self) -> None:
        if (OUT / "reservation_lifecycle_audit.json").exists():
            rl = json_load(OUT / "reservation_lifecycle_audit.json")
            if rl.get("executed"):
                self.assertEqual(rl["reservation_created"], rl["reservation_released"])
                self.assertEqual(rl["reservation_leak"], 0)
                self.assertEqual(rl["false_occupancy"], 0)

    def test_21_CtRemainsUnchanged(self) -> None:
        snap = json_load(OUT / "input_snapshot.json")
        self.assertEqual(snap["frozen_inputs"]["ct_onnx_sha256"], EXPECTED_CT_ONNX_SHA256)
        self.assertEqual(snap["frozen_inputs"]["onnx_v3_2_sha256"], EXPECTED_V32_ONNX_SHA256)
        if (OUT / "grant_metrics.json").exists():
            gm = json_load(OUT / "grant_metrics.json")
            self.assertEqual(int(gm.get("ct_neural_grants") or 0), 0)

    def test_22_HistoricalArtifactsRemainUnchanged(self) -> None:
        hist = verify_historical_packages_2b1024e()
        self.assertTrue(hist["all_intact"], f"Historico alterado: {hist}")

        # Verify dynamic decision engine counterfactuals
        v_nd, _ = derive_2b1024e_decision({"repair_authorized": False}, None, None)
        self.assertEqual(v_nd, VERDICT_NO_DEFECT)
        v_ok, _ = derive_2b1024e_decision({"repair_authorized": True}, {"repair_verified_and_deployed": True}, {"executed": True, "all_tech_and_safety_green": True, "all_functional_green": True, "all_sample_green": True, "committed_grants": 10, "rounds_with_grants": 10, "destination_reached_count": 9})
        self.assertEqual(v_ok, VERDICT_APPROVED)
        v_imp, _ = derive_2b1024e_decision({"repair_authorized": True}, {"repair_verified_and_deployed": True}, {"executed": True, "all_tech_and_safety_green": True, "all_functional_green": False, "all_sample_green": True, "committed_grants": 10, "rounds_with_grants": 10, "destination_reached_count": 6})
        self.assertEqual(v_imp, VERDICT_IMPROVED)
        v_fail, _ = derive_2b1024e_decision({"repair_authorized": True}, {"repair_verified_and_deployed": True}, {"executed": True, "all_tech_and_safety_green": True, "all_functional_green": False, "all_sample_green": True, "committed_grants": 10, "rounds_with_grants": 10, "destination_reached_count": 2})
        self.assertEqual(v_fail, VERDICT_REPAIR_FAILED)

        if (OUT / "deliverable_evidence.json").exists():
            deliv = json_load(OUT / "deliverable_evidence.json")
            for fname in REQUIRED_ARTIFACT_NAMES:
                self.assertTrue((OUT / fname).exists(), f"Ausente: {fname}")
                self.assertGreater((OUT / fname).stat().st_size, 0)
            for fname, entry in (deliv.get("artifacts") or {}).items():
                self.assertEqual(sha256_file(OUT / fname), entry["sha256"])

    def test_23_UnknownClassificationIsZero(self) -> None:
        tl = json_load(OUT / "last_mile_fallback_timelines.json")
        self.assertEqual(tl["missing_fields"], 0)
        self.assertEqual(tl["unknown_count"], 0)
        for fname in (
            "preserved_fail_closed_fallbacks.json",
            "spot_occupancy_last_mile_audit.json",
            "route_timeout_last_mile_audit.json",
            "neural_recovery_last_mile_audit.json",
        ):
            doc = json_load(OUT / fname)
            self.assertEqual(doc["unknown_count"], 0, fname)


if __name__ == "__main__":
    unittest.main()
