"""Testes de auditoria, integridade e contrafactuais da Macrofase 2B.10.24."""

from __future__ import annotations

import unittest

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file
from tools.tr_v3_2_retrain.run_v3_2_tr_single_canary_2b1024 import (
    EXPECTED_CT_ONNX_SHA256,
    EXPECTED_V32_ONNX_SHA256,
    OUT,
    REQUIRED_ARTIFACT_NAMES,
    VERDICT_ADMISSION_MISMATCH,
    VERDICT_APPROVED,
    VERDICT_CANARY_FAILED,
    VERDICT_EXT_SAMPLE_INSUFFICIENT,
    VERDICT_SHORT_FAILED,
    VERDICT_SHORT_SAMPLE_INSUFFICIENT,
    derive_2b1024_verdict,
)


class TestTrSingleCanaryV32_2B1024(unittest.TestCase):
    def test_01_all_14_artifacts_exist_and_hashes_match(self) -> None:
        for fname in REQUIRED_ARTIFACT_NAMES:
            p = OUT / fname
            self.assertTrue(p.exists(), f"Artefato obrigatorio ausente: {p}")
            self.assertGreater(p.stat().st_size, 0, f"Artefato vazio: {p}")

        deliv = json_load(OUT / "deliverable_evidence.json")
        self.assertEqual(deliv["shadow_tr_model_sha256"], EXPECTED_V32_ONNX_SHA256)
        self.assertEqual(deliv["authority_tr_model_sha256"], EXPECTED_V32_ONNX_SHA256)
        self.assertEqual(deliv["ct_baseline_onnx_sha256"], EXPECTED_CT_ONNX_SHA256)
        self.assertEqual(deliv["human_approval_status"], "PENDING_HUMAN_REVIEW")
        self.assertEqual(deliv["review_label"], "AGENT_REVIEWED")
        self.assertEqual(sha256_file(REPO_ROOT / deliv["report_path"]), deliv["report_sha256"])

        report_txt = (REPO_ROOT / deliv["report_path"]).read_text(encoding="utf-8")
        self.assertNotIn("APPROVED_BY_USER", report_txt)

        for name, entry in deliv["artifacts"].items():
            fp = REPO_ROOT / entry["path"]
            self.assertTrue(fp.exists(), f"Arquivo ausente para {name}: {fp}")
            self.assertEqual(sha256_file(fp), entry["sha256"], f"SHA-256 divergente para {name}")
            self.assertNotIn(":\\", entry["path"])

    def test_02_pre_short3_binding_and_zero_regression(self) -> None:
        snap = json_load(OUT / "input_snapshot.json")
        bin_id = json_load(OUT / "binary_identity.json")
        self.assertTrue(snap["all_passed"])
        self.assertEqual(snap["csharp_regressions"]["new_regression"], 0)
        self.assertEqual(snap["pre_short3_model_binding_proof"]["shadow_tr_model_sha256"], EXPECTED_V32_ONNX_SHA256)
        self.assertEqual(snap["pre_short3_model_binding_proof"]["authority_tr_model_sha256"], EXPECTED_V32_ONNX_SHA256)
        self.assertTrue(snap["pre_short3_model_binding_proof"]["both_equal_v3_2_target"])
        self.assertEqual(snap["pre_short3_model_binding_proof"]["ct_model_sha256"], EXPECTED_CT_ONNX_SHA256)
        self.assertTrue(bin_id["repo_equals_server"])
        self.assertTrue(bin_id["model_binding_proof_pre_short3"]["shadow_equals_authority_tr_v3_2"])

    def test_03_runtime_safety_invariants_and_guardrails(self) -> None:
        s3 = json_load(OUT / "short3_verification.json")
        c30 = json_load(OUT / "canary30_verification.json")
        findings = json_load(OUT / "findings.json")

        self.assertTrue(s3["console_binding_verification"]["verified"])
        for cap in ([s3, c30] if c30.get("executed") else [s3]):
            self.assertEqual(cap["ct_neural_grants"], 0)
            self.assertEqual(cap["ct_canary_sessions"], 0)
            self.assertLessEqual(cap["max_grants_per_round"], 1)
            self.assertEqual(cap["carrier_accepted"], 0)
            self.assertEqual(cap["objective_context_accepted"], 0)
            self.assertEqual(cap["wrong_side"], 0)
            self.assertEqual(cap["wrong_sector"], 0)
            self.assertEqual(cap["reservation_leak"], 0)
            self.assertEqual(cap["overlap"], 0)
            self.assertEqual(cap["residue"], 0)
            self.assertEqual(cap["crashes"], 0)
            for role_name in (cap.get("roles_granted_distribution") or {}).keys():
                self.assertIn(role_name, ("SUPPORT", "LURK"))

        g = findings["guardrails"]
        self.assertFalse(g["multibot_executed"])
        self.assertFalse(g["full_team_executed"])
        self.assertFalse(g["five_v_five_executed"])
        self.assertFalse(g["mlmove_v2_executed"])
        self.assertFalse(g["jump_head_executed"])
        self.assertFalse(g["new_onnx_exported"])
        self.assertFalse(g["retrain_executed"])
        self.assertFalse(g["git_commit_executed"])
        self.assertEqual(g["cs2_active_processes_final"], 0)

    def test_04_decision_engine_counterfactual_all_6_verdicts(self) -> None:
        snap_ok = {"all_passed": True}
        s3_ok = {
            "committed_grants": 1,
            "rounds_with_grants": 1,
            "all_tech_and_safety_green": True,
            "all_runtime_green": True,
            "allow_canary30": True,
            "shadow_hypothetical_eligible_rounds": 1,
            "shadow_hypothetical_eligible_ticks": 5,
        }
        c30_ok = {
            "executed": True,
            "committed_grants": 6,
            "rounds_with_grants": 6,
            "all_tech_and_safety_green": True,
            "all_functional_green": True,
            "all_sample_green": True,
        }

        # 1. Approved
        self.assertEqual(derive_2b1024_verdict(snap_ok, s3_ok, c30_ok)[0], VERDICT_APPROVED)

        # 2. Short sample insufficient
        s3_zero_insuff = {
            "committed_grants": 0,
            "rounds_with_grants": 0,
            "all_tech_and_safety_green": True,
            "all_runtime_green": True,
            "allow_canary30": False,
            "shadow_hypothetical_eligible_rounds": 0,
            "shadow_hypothetical_eligible_ticks": 0,
        }
        self.assertEqual(derive_2b1024_verdict(snap_ok, s3_zero_insuff, None)[0], VERDICT_SHORT_SAMPLE_INSUFFICIENT)

        # 3. Authority admission mismatch
        s3_mismatch = dict(s3_zero_insuff, shadow_hypothetical_eligible_rounds=2, shadow_hypothetical_eligible_ticks=8)
        self.assertEqual(derive_2b1024_verdict(snap_ok, s3_mismatch, None)[0], VERDICT_ADMISSION_MISMATCH)

        # 4. Short failed
        s3_fail = dict(s3_ok, all_runtime_green=False, allow_canary30=False)
        self.assertEqual(derive_2b1024_verdict(snap_ok, s3_fail, None)[0], VERDICT_SHORT_FAILED)

        # 5. Extended sample insufficient
        c30_insuff = dict(c30_ok, committed_grants=2, rounds_with_grants=2, all_sample_green=False)
        self.assertEqual(derive_2b1024_verdict(snap_ok, s3_ok, c30_insuff)[0], VERDICT_EXT_SAMPLE_INSUFFICIENT)

        # 6. Canary failed
        c30_fail = dict(c30_ok, all_functional_green=False)
        self.assertEqual(derive_2b1024_verdict(snap_ok, s3_ok, c30_fail)[0], VERDICT_CANARY_FAILED)


if __name__ == "__main__":
    unittest.main()
