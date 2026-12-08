"""Testes de auditoria, governanca e contrafactuais da Macrofase 2B.10.24A."""

from __future__ import annotations

import unittest

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file
from tools.tr_v3_2_retrain.run_v3_2_tr_sampling_validation_2b1024a import (
    ALLOWED_BLOCKER_CATEGORIES,
    EXPECTED_CURRENT_DLL_SHA256,
    OUT,
    VERDICT_BLOCKER_CONFIRMED,
    VERDICT_ELIGIBLE_BY_SAMPLING,
    VERDICT_SAMPLE_EXPANSION,
    classify_reason_string,
    derive_2b1024a_verdict,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import (
    V3_2_ONNX_SHA256,
    V3_CT_ONNX_SHA256,
)


class TestTrSamplingValidation2B1024A(unittest.TestCase):
    def test_01_all_artifacts_exist_and_hashes_match(self) -> None:
        deliv = json_load(OUT / "deliverable_evidence.json")
        dec = json_load(OUT / "decision.json")
        self.assertEqual(deliv["verdict"], dec["verdict"])
        self.assertEqual(deliv["human_approval_status"], "PENDING_HUMAN_REVIEW")
        self.assertEqual(deliv["review_label"], "AGENT_REVIEWED")
        self.assertEqual(dec["authority_mode"], "SHADOW_ONLY_PROJECTION")
        self.assertEqual(dec["real_grants_executed"], 0)
        self.assertEqual(sha256_file(REPO_ROOT / deliv["report_path"]), deliv["report_sha256"])

        report_txt = (REPO_ROOT / deliv["report_path"]).read_text(encoding="utf-8")
        self.assertNotIn("APPROVED_BY_USER", report_txt)

        self.assertEqual(deliv["untouched_hashes"]["v3_2_onnx_sha256"], V3_2_ONNX_SHA256)
        self.assertEqual(deliv["untouched_hashes"]["ct_onnx_sha256"], V3_CT_ONNX_SHA256)
        self.assertEqual(deliv["untouched_hashes"]["dll_sha256"], EXPECTED_CURRENT_DLL_SHA256)

        for name, entry in deliv["artifacts"].items():
            fp = REPO_ROOT / entry["path"]
            self.assertTrue(fp.exists(), f"Missing artifact {name}: {fp}")
            self.assertEqual(sha256_file(fp), entry["sha256"], f"Hash mismatch for {name}")
            self.assertNotIn(":\\", entry["path"])

    def test_02_shadow30_safety_and_unknown_zero(self) -> None:
        s30 = json_load(OUT / "shadow30_sampling_verification.json")
        blk = json_load(OUT / "blocker_classification.json")
        win = json_load(OUT / "per_round_eligibility_windows.json")
        dec = json_load(OUT / "decision.json")

        self.assertTrue(s30["observational_capture_passed"])
        self.assertGreaterEqual(s30["rounds_observed"], 30)
        self.assertEqual(s30["safety_counters"]["authority_grants"], 0)
        self.assertEqual(s30["safety_counters"]["authority_leases"], 0)
        self.assertEqual(s30["safety_counters"]["overwrites"], 0)
        self.assertEqual(s30["safety_counters"]["crashes"], 0)
        self.assertEqual(s30["capture_meta"]["cs2_active_after"], 0)

        self.assertEqual(blk["unknown_count"], 0)
        self.assertEqual(blk["unknown_round_blockers"], 0)
        self.assertEqual(blk["unknown_tick_blockers"], 0)
        for cat in blk["round_level_near_miss_blockers"].keys():
            self.assertIn(cat, ALLOWED_BLOCKER_CATEGORIES)
        self.assertEqual(sum(blk["round_level_near_miss_blockers"].values()), blk["non_eligible_rounds_count"])
        self.assertEqual(win["rounds_observed"], s30["rounds_observed"])

        g = dec["guardrails"]
        self.assertFalse(g["retrained"])
        self.assertFalse(g["onnx_exported"])
        self.assertFalse(g["dll_modified"])
        self.assertFalse(g["canary_executed"])
        self.assertFalse(g["multibot_executed"])
        self.assertFalse(g["git_commit_executed"])
        self.assertEqual(g["cs2_active_processes_final"], 0)

    def test_03_classifier_never_emits_unknown_and_projections_consistent(self) -> None:
        samples = [
            "TR_ROUTE_NOT_CERTIFIED",
            "TR_ENTRY_NOT_CERTIFIED",
            "STABILITY_BELOW_5_CYCLES",
            "STATE_CONF_BELOW_THRESHOLD",
            "SPOT_CONF_BELOW_THRESHOLD",
            "JOINT_MARGIN_BELOW_THRESHOLD",
            "ROLE_NOT_AUTHORIZED:BOMB_CARRIER",
            "NEURAL_ROLE_INCOMPATIBLE",
            "TR_TEAM_DISTRIBUTION_REJECTED",
            "TR_SAFE_REDIRECT_BLOCKED:TR_OPENING_ACTIVE_BUT_UNSAFE",
            "C4_CONTEXT_INCOMPLETE",
            "OBJECTIVE_CONTEXT_BLOCKED",
            "POSITIONING_V3_TR_BUDGET_INSUFFICIENT",
            "SAMPLING_SHORT_WINDOW",
        ]
        for s in samples:
            self.assertIn(classify_reason_string(s), ALLOWED_BLOCKER_CATEGORIES)

        proj = json_load(OUT / "sampling_projections.json")["primary_2b1024a_shadow30"]
        p_hat = proj["observed_eligible"] / proj["observed_rounds"]
        for m in ("3", "10", "30", "60"):
            expected = round(int(m) * p_hat, 4)
            self.assertAlmostEqual(proj["horizons"][m]["projected_eligible_rounds"], expected, places=3)

    def test_04_decision_engine_counterfactual_all_3_verdicts(self) -> None:
        s30_ok = {"observational_capture_passed": True, "rounds_observed": 30, "canonical_eligible_rounds": 7}
        blk_ok = {"unknown_count": 0}
        proj_eligible = {"primary_2b1024a_shadow30": {"horizons": {"3": {"prob_zero_eligible": 0.45}, "30": {"projected_eligible_rounds": 7.0}, "60": {"projected_eligible_rounds": 14.0}}}}
        self.assertEqual(derive_2b1024a_verdict(s30_ok, blk_ok, proj_eligible)[0], VERDICT_ELIGIBLE_BY_SAMPLING)

        s30_low = {"observational_capture_passed": True, "rounds_observed": 30, "canonical_eligible_rounds": 3}
        proj_expand = {"primary_2b1024a_shadow30": {"horizons": {"3": {"prob_zero_eligible": 0.72}, "30": {"projected_eligible_rounds": 3.0}, "60": {"projected_eligible_rounds": 6.0}}}}
        self.assertEqual(derive_2b1024a_verdict(s30_low, blk_ok, proj_expand)[0], VERDICT_SAMPLE_EXPANSION)

        s30_zero = {"observational_capture_passed": True, "rounds_observed": 30, "canonical_eligible_rounds": 0}
        proj_zero = {"primary_2b1024a_shadow30": {"horizons": {"3": {"prob_zero_eligible": 1.0}, "30": {"projected_eligible_rounds": 0.0}, "60": {"projected_eligible_rounds": 0.0}}}}
        self.assertEqual(derive_2b1024a_verdict(s30_zero, blk_ok, proj_zero)[0], VERDICT_BLOCKER_CONFIRMED)


if __name__ == "__main__":
    unittest.main()
