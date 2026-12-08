"""FASE I / J: Testes obrigatorios da Macrofase 2B.10.21C e provas contrafactuais do motor de decisao."""

from __future__ import annotations

import copy
import unittest
from pathlib import Path

from tools.tr_v3_1_retrain import (
    IMMUTABLE_CORE_FILES,
    REPO_ARTIFACT_DIR,
    REPO_ROOT,
    json_load,
    resolve_corpus_root,
    sha256_file,
    verify_protected_hashes,
)
from tools.tr_v3_1_retrain.comparability_audit_2b1021c import (
    AUDIT_DELIVERABLE_FILENAMES,
    AUDIT_DIR,
    REQUIRED_DECISION_INPUT_KEYS,
    VERDICT_CONFIRMED_FAILED,
    VERDICT_FALSE_NEGATIVE,
    VERDICT_INCONCLUSIVE,
    VERDICT_OVERCONSERVATIVE,
    build_counterfactual_fixtures,
    evaluate_comparability_audit_decision,
)


def _load_real_pre_decision_bundle() -> dict:
    return {k: json_load(AUDIT_DIR / f"{k}.json") for k in REQUIRED_DECISION_INPUT_KEYS}


class TestTrComparabilityAudit2B1021C(unittest.TestCase):
    """Garante integridade read-only, 23 artefatos, zero UNKNOWN e provas contrafactuais."""

    def test_BlockedOnnxStageIsNotReportedAsExecutionFailure(self) -> None:
        h = json_load(AUDIT_DIR / "post_stop_test_harness_audit.json")
        self.assertEqual(h["prior_stop_verdict"], "POSITIONING_V3_TR_RETRAIN_CANDIDATE_FAILED")
        self.assertEqual(h["blocked_stage_status"], "NOT_EXECUTED_BLOCKED_BY_TEST_GATE")
        names = {r["test_name"] for r in h["repaired_test_cases"]}
        self.assertEqual(
            names,
            {
                "test_13_CtModelRemainsFrozen",
                "test_19_V31OnnxUsesNewPath",
                "test_20_PytorchOnnxParityPasses",
                "test_21_CanonicalEligibilityMatches",
            },
        )
        # Ensure downstream blocked manifests do not exist
        for blocked_fn in ("onnx_export_manifest.json", "pytorch_onnx_parity.json", "offline_comparison.json"):
            self.assertFalse((REPO_ARTIFACT_DIR / blocked_fn).exists())

    def test_CtFrozenHashDoesNotDependOnCandidateOnnxManifest(self) -> None:
        self.assertFalse((REPO_ARTIFACT_DIR / "onnx_export_manifest.json").exists())
        prot = json_load(REPO_ARTIFACT_DIR / "protected_hashes.json")
        for key in ("onnx_v3_candidate", "onnx_v3_candidate_data"):
            exp_sha = prot["core_artifacts"][key]["sha256"]
            act_sha = sha256_file(REPO_ROOT / IMMUTABLE_CORE_FILES[key])
            self.assertEqual(act_sha, exp_sha, msg=f"CT/V3 frozen ONNX hash divergente: {key}")

    def test_TestEvalCountRemainsOne(self) -> None:
        tr = json_load(REPO_ARTIFACT_DIR / "test_result.json")
        vs = json_load(REPO_ARTIFACT_DIR / "validation_selection.json")
        snap = json_load(AUDIT_DIR / "audit_input_snapshot.json")
        self.assertEqual(int(tr["test_eval_count"]), 1)
        self.assertEqual(int(vs["test_eval_count"]), 0)
        self.assertEqual(int(snap["frozen_test_state"]["test_eval_count"]), 1)

    def test_NoRetuningAfterTest(self) -> None:
        tr = json_load(REPO_ARTIFACT_DIR / "test_result.json")
        snap = json_load(AUDIT_DIR / "audit_input_snapshot.json")
        deliv_21b = json_load(REPO_ARTIFACT_DIR / "deliverable_evidence.json")
        self.assertTrue(tr["zero_retuning_enforced"])
        self.assertFalse(snap["new_inference_on_test_executed"])
        self.assertFalse(snap["retraining_executed"])
        self.assertFalse(snap["threshold_change_executed"])
        self.assertFalse(snap["onnx_export_executed"])
        self.assertFalse(snap["git_commit_executed"])
        for fn in ("test_result.json", "validation_selection.json", "ablation_results.json", "frozen_candidate.json"):
            self.assertEqual(sha256_file(REPO_ARTIFACT_DIR / fn), deliv_21b["artifacts"][fn]["sha256"])

    def test_FrozenCandidateRemainsUnchanged(self) -> None:
        fc = json_load(REPO_ARTIFACT_DIR / "frozen_candidate.json")
        tr = json_load(REPO_ARTIFACT_DIR / "test_result.json")
        snap = json_load(AUDIT_DIR / "audit_input_snapshot.json")
        exp_sha = "8cabd1b2f51fb4542d5128c2292e71f277224394b8f8d746818a75e3690e11de"
        self.assertEqual(fc["checkpoint_sha256"], exp_sha)
        self.assertEqual(tr["frozen_candidate_sha256"], exp_sha)
        self.assertEqual(snap["frozen_test_state"]["checkpoint_on_disk_sha256"], exp_sha)
        c_root = resolve_corpus_root()
        ckpt_p = c_root / fc["checkpoint_portable_path"].split("${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/", 1)[1]
        self.assertEqual(sha256_file(ckpt_p), exp_sha)

    def test_DecisionEngineIsNotHardcodedAndEmitsAllFourCanonicalVerdicts(self) -> None:
        real_bundle = _load_real_pre_decision_bundle()
        real_out = evaluate_comparability_audit_decision(real_bundle)
        self.assertEqual(real_out["verdict"], VERDICT_CONFIRMED_FAILED)

        dec_saved = json_load(AUDIT_DIR / "decision.json")
        self.assertEqual(dec_saved["verdict"], real_out["verdict"])

        # Test all 3 counterfactual complete fixtures
        fixtures = build_counterfactual_fixtures(real_bundle)
        out_inc = evaluate_comparability_audit_decision(fixtures["COUNTERFACTUAL_INCONCLUSIVE"])
        out_fn = evaluate_comparability_audit_decision(fixtures["COUNTERFACTUAL_FALSE_NEGATIVE"])
        out_oc = evaluate_comparability_audit_decision(fixtures["COUNTERFACTUAL_GATE_OVERCONSERVATIVE"])
        self.assertEqual(out_inc["verdict"], VERDICT_INCONCLUSIVE)
        self.assertEqual(out_fn["verdict"], VERDICT_FALSE_NEGATIVE)
        self.assertEqual(out_oc["verdict"], VERDICT_OVERCONSERVATIVE)

        # Test additional inconclusive triggers (test_eval_count != 1, protected_hashes broken, missing artifact)
        bad_eval = copy.deepcopy(real_bundle)
        bad_eval["audit_input_snapshot"]["frozen_test_state"]["test_eval_count"] = 2
        self.assertEqual(evaluate_comparability_audit_decision(bad_eval)["verdict"], VERDICT_INCONCLUSIVE)

        bad_prot = copy.deepcopy(real_bundle)
        bad_prot["audit_protected_hashes"]["all_intact"] = False
        self.assertEqual(evaluate_comparability_audit_decision(bad_prot)["verdict"], VERDICT_INCONCLUSIVE)

        bad_missing = copy.deepcopy(real_bundle)
        del bad_missing["head_index_parity_audit"]
        self.assertEqual(evaluate_comparability_audit_decision(bad_missing)["verdict"], VERDICT_INCONCLUSIVE)

    def test_All23DeliverableArtifactsExistAndAreValid(self) -> None:
        self.assertEqual(len(AUDIT_DELIVERABLE_FILENAMES), 23)
        deliv = json_load(AUDIT_DIR / "deliverable_evidence.json")
        self.assertEqual(deliv["artifact_count"], 23)
        self.assertEqual(deliv["missing"], [])
        for fn in AUDIT_DELIVERABLE_FILENAMES:
            fp = AUDIT_DIR / fn
            self.assertTrue(fp.exists(), f"Artefato ausente: {fn}")
            self.assertGreater(fp.stat().st_size, 0, f"Artefato vazio: {fn}")
            if fn.endswith(".json"):
                _ = json_load(fp)
            if fn != "deliverable_evidence.json":
                self.assertEqual(deliv["artifacts"][fn]["sha256"], sha256_file(fp), f"SHA-256 divergente: {fn}")

    def test_ZeroUnknownsAndZeroZeroSupportNumericLeakage(self) -> None:
        for fn in AUDIT_DELIVERABLE_FILENAMES:
            if not fn.endswith(".json"):
                continue
            obj = json_load(AUDIT_DIR / fn)
            if "unknown_count" in obj:
                self.assertEqual(int(obj["unknown_count"]), 0, f"UNKNOWN > 0 em {fn}")

        f1d = json_load(AUDIT_DIR / "internal_old_macro_f1_failure_decomposition.json")
        for row in f1d["per_spot_decomposition"]:
            if row["support"] == 0:
                self.assertEqual(row["baseline_recall"], "N/A")
                self.assertEqual(row["baseline_f1"], "N/A")
                self.assertEqual(row["candidate_recall"], "N/A")
                self.assertEqual(row["candidate_f1"], "N/A")
                self.assertEqual(row["delta_f1"], "N/A")

        cs = json_load(AUDIT_DIR / "class_support_shift.json")
        for row in cs["spot_support_comparison"]:
            if row["internal_test_support"] == 0:
                self.assertEqual(row["internal_test_share"], "N/A")
            if row["pro_test_support"] == 0:
                self.assertEqual(row["pro_test_share"], "N/A")

    def test_NoExternalDriveLiteralsOutsideAuditInputSnapshot(self) -> None:
        for fn in AUDIT_DELIVERABLE_FILENAMES:
            if fn == "audit_input_snapshot.json":
                continue
            txt = (AUDIT_DIR / fn).read_text(encoding="utf-8")
            self.assertNotIn("D:\\", txt, f"Encontrado literal D:\\ em {fn}")
            self.assertNotIn("D:/", txt, f"Encontrado literal D:/ em {fn}")
            self.assertNotIn("d:\\", txt, f"Encontrado literal d:\\ em {fn}")
            self.assertNotIn("d:/", txt, f"Encontrado literal d:/ em {fn}")

    def test_ProtectedHashesRemainIntactBeforeAndAfterAudit(self) -> None:
        prot_check = verify_protected_hashes(REPO_ARTIFACT_DIR / "protected_hashes.json", REPO_ROOT)
        self.assertTrue(prot_check["all_intact"], msg=f"Mismatches: {prot_check['mismatches']}")
        aud_prot = json_load(AUDIT_DIR / "audit_protected_hashes.json")
        self.assertTrue(aud_prot["all_intact"])
        self.assertEqual(aud_prot["mismatches"], [])


if __name__ == "__main__":
    unittest.main()
