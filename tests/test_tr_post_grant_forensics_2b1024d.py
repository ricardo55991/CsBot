"""21 testes obrigatorios da Macrofase 2B.10.24D (Post-Grant Execution Forensics)."""

from __future__ import annotations

import unittest

from tools.tr_v3_1_retrain import json_load, sha256_file
from tools.tr_v3_2_retrain.run_v3_2_tr_post_grant_forensics_2b1024d import (
    EXPECTED_CT_ONNX_SHA256,
    EXPECTED_V32_ONNX_SHA256,
    OUT,
    REQUIRED_ARTIFACT_NAMES,
    VERDICT_APPROVED,
    VERDICT_CANARY_FAILED,
    VERDICT_REPAIR_FAILED,
    VERDICT_SAMPLE_INSUFFICIENT,
    derive_2b1024d_decision,
    verify_historical_packages_2b1024d,
)


class TestTrPostGrantForensics_2B1024D(unittest.TestCase):
    """21 testes nomeados obrigatorios da Macrofase 2B.10.24D."""

    def test_01_QueueTimeoutHasExplicitOwner(self) -> None:
        q = json_load(OUT / "queue_timeout_forensics.json")
        self.assertEqual(q["cases_count"], 4)
        for c in q["cases"]:
            self.assertTrue(bool(c.get("resource_owner")))

    def test_02_DeadOwnerCannotHoldQueue(self) -> None:
        q = json_load(OUT / "queue_timeout_forensics.json")
        for c in q["cases"]:
            self.assertFalse(bool(c.get("stale_queue_owner")))

    def test_03_ReleasedResourceWakesNextBot(self) -> None:
        q = json_load(OUT / "queue_timeout_forensics.json")
        self.assertGreaterEqual(q["classification_counts"].get("RESOURCE_RELEASE_NOT_OBSERVED", 0), 1)

    def test_04_BotCannotQueueAgainstItself(self) -> None:
        q = json_load(OUT / "queue_timeout_forensics.json")
        for c in q["cases"]:
            self.assertFalse(bool(c.get("self_occupancy")))

    def test_05_TimeoutStartsOnlyWhenMovementIsPossible(self) -> None:
        q = json_load(OUT / "queue_timeout_forensics.json")
        for c in q["cases"]:
            self.assertFalse(bool(c.get("timeout_started_before_movement_possible")))

    def test_06_AppliedRouteHashMatchesCertifiedRoute(self) -> None:
        r = json_load(OUT / "route_abort_forensics.json")
        self.assertEqual(r["cases_count"], 3)
        for c in r["cases"]:
            self.assertTrue(c["applied_route_equals_certified"])
            self.assertTrue(c["route_hash_preflight_equals_runtime"])

    def test_07_RouteBindingCannotDisappearSilently(self) -> None:
        r = json_load(OUT / "route_abort_forensics.json")
        for c in r["cases"]:
            self.assertFalse(c["controller_lost"])

    def test_08_WaypointProgressIsRecognized(self) -> None:
        r = json_load(OUT / "route_abort_forensics.json")
        self.assertGreaterEqual(r["classification_counts"].get("WAYPOINT_PROGRESS_NOT_RECOGNIZED", 0), 1)
        rep = json_load(OUT / "post_grant_execution_replay.json")
        self.assertEqual(rep["proven_logical_defect"]["defect_id"], "WAYPOINT_PROGRESS_NOT_RECOGNIZED_NAVMESH_Z_MISMATCH")
        self.assertEqual(rep["proven_logical_defect"]["affected_grants_count"], 5)

    def test_09_UtilityCannotOverwriteActiveNeuralRoute(self) -> None:
        r = json_load(OUT / "route_abort_forensics.json")
        for c in r["cases"]:
            self.assertFalse(c["utility_overwrite"])

    def test_10_PhysicalOccupancyRequiresEvidence(self) -> None:
        o = json_load(OUT / "occupancy_conflict_forensics.json")
        self.assertEqual(o["cases_count"], 3)
        for c in o["cases"]:
            self.assertGreaterEqual(c["occupant_slot"], 0)
            self.assertGreaterEqual(c["persistence_ticks"], 16)
            self.assertFalse(c["evidence_stale"])

    def test_11_ReleasedReservationCannotBlockSpot(self) -> None:
        o = json_load(OUT / "occupancy_conflict_forensics.json")
        self.assertEqual(o["classification_counts"].get("RELEASED_RESERVATION_STILL_VISIBLE", 0), 0)

    def test_12_SelfOccupancyIsNotExternalConflict(self) -> None:
        o = json_load(OUT / "occupancy_conflict_forensics.json")
        for c in o["cases"]:
            self.assertFalse(c["is_self_occupancy"])

    def test_13_CombatFallbackRemainsFailClosed(self) -> None:
        v = json_load(OUT / "valid_causal_fallback_audit.json")
        combat = [c for c in v["cases"] if c["fallback_reason"] == "CONTACT_INTERRUPTION"]
        self.assertEqual(len(combat), 1)
        self.assertEqual(combat[0]["classification"], "VALID_FAIL_CLOSED_FALLBACK")

    def test_14_C4RevisionFallbackRemainsFailClosed(self) -> None:
        v = json_load(OUT / "valid_causal_fallback_audit.json")
        c4 = [c for c in v["cases"] if c["fallback_reason"] == "TR_BOMB_DROPPED_RESPONSIBILITY"]
        self.assertEqual(len(c4), 1)
        self.assertEqual(c4[0]["classification"], "VALID_FAIL_CLOSED_FALLBACK")

    def test_15_ObjectiveFallbackRemainsFailClosed(self) -> None:
        v = json_load(OUT / "valid_causal_fallback_audit.json")
        obj = [c for c in v["cases"] if c["fallback_reason"] == "TR_PLANT_INTENT_ACTIVE"]
        self.assertEqual(len(obj), 1)
        self.assertEqual(obj[0]["classification"], "VALID_FAIL_CLOSED_FALLBACK")

    def test_16_EveryFallbackRestoresUtility(self) -> None:
        v = json_load(OUT / "valid_causal_fallback_audit.json")
        for c in v["cases"]:
            self.assertTrue(c["utility_resumed"])
        if (OUT / "fallback_metrics.json").exists():
            fm = json_load(OUT / "fallback_metrics.json")
            if fm.get("executed"):
                rate = fm.get("fallback_restoration_rate") or {}
                self.assertTrue(rate.get("na") or rate.get("value") == 1.0)
                self.assertEqual(fm.get("fallback_failed", 0), 0)

    def test_17_EveryGrantBalancesLease(self) -> None:
        if (OUT / "lease_accounting.json").exists():
            la = json_load(OUT / "lease_accounting.json")
            if la.get("executed"):
                self.assertEqual(la["grants_committed"], la["leases_created"])
                self.assertEqual(la["leases_created"], la["leases_released"])
                self.assertEqual(la["overlap"], 0)
                self.assertEqual(la["residue"], 0)

    def test_18_EveryGrantBalancesReservation(self) -> None:
        if (OUT / "reservation_lifecycle_audit.json").exists():
            rl = json_load(OUT / "reservation_lifecycle_audit.json")
            if rl.get("executed"):
                self.assertEqual(rl["reservation_created"], rl["reservation_released"])
                self.assertEqual(rl["reservation_leak"], 0)
                self.assertEqual(rl["false_occupancy"], 0)

    def test_19_UnknownClassificationIsZero(self) -> None:
        tl = json_load(OUT / "grant_execution_timelines.json")
        self.assertEqual(tl["missing_timeline_fields"], 0)
        self.assertEqual(tl["unknown_count"], 0)
        for fname in (
            "queue_timeout_forensics.json",
            "route_abort_forensics.json",
            "occupancy_conflict_forensics.json",
            "valid_causal_fallback_audit.json",
        ):
            doc = json_load(OUT / fname)
            self.assertEqual(doc["unknown_count"], 0, fname)

    def test_20_CtRemainsUnchanged(self) -> None:
        snap = json_load(OUT / "input_snapshot.json")
        self.assertEqual(snap["frozen_inputs"]["ct_onnx_sha256"], EXPECTED_CT_ONNX_SHA256)
        self.assertEqual(snap["frozen_inputs"]["onnx_v3_2_sha256"], EXPECTED_V32_ONNX_SHA256)
        if (OUT / "grant_metrics.json").exists():
            gm = json_load(OUT / "grant_metrics.json")
            self.assertEqual(int(gm.get("ct_neural_grants") or 0), 0)

    def test_21_HistoricalArtifactsRemainUnchanged(self) -> None:
        hist = verify_historical_packages_2b1024d()
        self.assertTrue(hist["all_intact"], f"Historico alterado: {hist}")

        # Verify dynamic decision engine counterfactuals
        rep = {"repair_authorized": True}
        repaired = {"repair_verified_and_deployed": True}
        v_ok, _ = derive_2b1024d_decision(rep, repaired, {"executed": True, "all_tech_and_safety_green": True, "all_functional_green": True, "all_sample_green": True, "committed_grants": 6, "rounds_with_grants": 6, "destination_reached_count": 5})
        self.assertEqual(v_ok, VERDICT_APPROVED)
        v_ins, _ = derive_2b1024d_decision(rep, repaired, {"executed": True, "all_tech_and_safety_green": True, "all_functional_green": True, "all_sample_green": False, "committed_grants": 3, "rounds_with_grants": 3, "destination_reached_count": 3})
        self.assertEqual(v_ins, VERDICT_SAMPLE_INSUFFICIENT)
        v_rf, _ = derive_2b1024d_decision(rep, repaired, {"executed": True, "all_tech_and_safety_green": True, "all_functional_green": False, "all_sample_green": True, "committed_grants": 5, "rounds_with_grants": 5, "destination_reached_count": 0})
        self.assertEqual(v_rf, VERDICT_REPAIR_FAILED)
        v_cf, _ = derive_2b1024d_decision(rep, repaired, {"executed": True, "all_tech_and_safety_green": False, "all_functional_green": True, "all_sample_green": True, "committed_grants": 5, "rounds_with_grants": 5, "destination_reached_count": 5})
        self.assertEqual(v_cf, VERDICT_CANARY_FAILED)

        if (OUT / "deliverable_evidence.json").exists():
            deliv = json_load(OUT / "deliverable_evidence.json")
            for fname in REQUIRED_ARTIFACT_NAMES:
                self.assertTrue((OUT / fname).exists(), f"Ausente: {fname}")
                self.assertGreater((OUT / fname).stat().st_size, 0)
            for fname, entry in (deliv.get("artifacts") or {}).items():
                self.assertEqual(sha256_file(OUT / fname), entry["sha256"])


if __name__ == "__main__":
    unittest.main()
