"""Testes de auditoria, protecao de carrier e contrafactuais da Macrofase 2B.10.24B."""

from __future__ import annotations

import unittest

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file
from tools.tr_v3_2_retrain.run_v3_2_tr_blocker_resolution_2b1024b import (
    OUT,
    derive_2b1024b_verdict,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_sampling_validation_2b1024a import (
    VERDICT_BLOCKER_CONFIRMED,
    VERDICT_ELIGIBLE_BY_SAMPLING,
    VERDICT_SAMPLE_EXPANSION,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import (
    V3_2_ONNX_SHA256,
    V3_CT_ONNX_SHA256,
)


class TestTrBlockerResolution2B1024B(unittest.TestCase):
    def test_01_forensics_unknown_zero_and_replay_proof(self) -> None:
        td = json_load(OUT / "team_distribution_forensics.json")
        sr = json_load(OUT / "safe_redirect_forensics.json")
        re_doc = json_load(OUT / "route_entry_forensics.json")
        rep = json_load(OUT / "blocker_replay.json")

        self.assertEqual(td["unknown_count"], 0)
        self.assertEqual(sr["unknown_count"], 0)
        self.assertEqual(re_doc["unknown_count"], 0)
        self.assertEqual(rep["unknown_count"], 0)
        self.assertTrue(td["stale_or_duplicate_is_dominant"])
        self.assertTrue(rep["repair_justified"])
        self.assertGreater(rep["replayed_eligible_rounds_after_stale_fix"], rep["original_eligible_rounds"])

    def test_02_confirmation_shadow30_safety_and_hashes(self) -> None:
        deliv = json_load(OUT / "deliverable_evidence.json")
        dec = json_load(OUT / "decision.json")
        s30 = json_load(OUT / "shadow30_confirm_verification.json")
        repairs = json_load(OUT / "repairs_applied.json")

        self.assertEqual(deliv["verdict"], dec["verdict"])
        self.assertEqual(deliv["unknown_count"], 0)
        self.assertEqual(deliv["human_approval_status"], "PENDING_HUMAN_REVIEW")
        self.assertEqual(deliv["review_label"], "AGENT_REVIEWED")
        self.assertEqual(sha256_file(REPO_ROOT / deliv["report_path"]), deliv["report_sha256"])

        self.assertEqual(deliv["untouched_hashes"]["v3_2_onnx_sha256"], V3_2_ONNX_SHA256)
        self.assertEqual(deliv["untouched_hashes"]["ct_onnx_sha256"], V3_CT_ONNX_SHA256)

        for name, entry in deliv["artifacts"].items():
            fp = REPO_ROOT / entry["path"]
            self.assertTrue(fp.exists(), f"Missing artifact {name}: {fp}")
            self.assertEqual(sha256_file(fp), entry["sha256"], f"Hash mismatch for {name}")
            self.assertNotIn(":\\", entry["path"])

        self.assertTrue(s30["observational_capture_passed"])
        self.assertGreaterEqual(s30["rounds_observed"], 30)
        self.assertEqual(s30["safety_counters"]["authority_grants"], 0)
        self.assertEqual(s30["safety_counters"]["authority_leases"], 0)
        self.assertEqual(s30["safety_counters"]["overwrites"], 0)
        self.assertEqual(s30["safety_counters"]["residue"], 0)
        self.assertEqual(s30["safety_counters"]["crashes"], 0)
        self.assertEqual(s30["capture_meta"]["cs2_active_after"], 0)

        self.assertLessEqual(int(repairs.get("cycles_used", 0)), 2)
        g = dec["guardrails"]
        self.assertFalse(g["canary_executed"])
        self.assertFalse(g["multibot_executed"])
        self.assertFalse(g["retrained"])
        self.assertFalse(g["onnx_exported"])
        self.assertFalse(g["git_commit_executed"])

    def test_03_decision_engine_counterfactual_all_3_verdicts(self) -> None:
        s30_base = {"observational_capture_passed": True, "rounds_observed": 30}
        rep_yes = {"repair_justified": True}
        rep_no = {"repair_justified": False}

        self.assertEqual(
            derive_2b1024b_verdict(dict(s30_base, canonical_eligible_rounds=6), rep_yes, 0)[0],
            VERDICT_ELIGIBLE_BY_SAMPLING,
        )
        self.assertEqual(
            derive_2b1024b_verdict(dict(s30_base, canonical_eligible_rounds=3), rep_no, 0)[0],
            VERDICT_SAMPLE_EXPANSION,
        )
        self.assertEqual(
            derive_2b1024b_verdict(dict(s30_base, canonical_eligible_rounds=0), rep_yes, 0)[0],
            VERDICT_BLOCKER_CONFIRMED,
        )


if __name__ == "__main__":
    unittest.main()
