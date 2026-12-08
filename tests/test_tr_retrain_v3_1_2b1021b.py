"""FASE N: 23 testes obrigatorios da Macrofase 2B.10.21B (Auditoria Final & Treino Positioning V3.1 TR)."""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path
from typing import Any

import numpy as np

from tools.tr_v3_1_retrain import (
    IMMUTABLE_CORE_FILES,
    REPO_ARTIFACT_DIR,
    REPO_ROOT,
    V3_1_ONNX_DATA_PATH,
    V3_1_ONNX_PATH,
    compute_protected_hashes,
    json_load,
    resolve_corpus_root,
    sha256_file,
    verify_protected_hashes,
)
from tools.tr_v3_1_retrain.corpus_audit_freeze import run_phase_b_audit_holdout
from tools.tr_v3_1_retrain.data_composition import SplitSourceStore, compute_controlled_sampling_probs


class TestTrRetrainV31_2B1021B(unittest.TestCase):
    """23 testes obrigatorios especificados na FASE N da Macrofase 2B.10.21B."""

    def test_01_CorpusOverlapClassificationIsExclusive(self) -> None:
        rec = json_load(REPO_ARTIFACT_DIR / "corpus_overlap_reconciliation.json")
        allowed = {
            "BASELINE_MATCH_BY_SHA256",
            "BASELINE_MATCH_BY_STRONG_IDENTITY",
            "NOVEL_DEMO",
            "OVERLAP_IDENTITY_AMBIGUOUS",
        }
        required_fields = {
            "DemoId",
            "DemoSha256",
            "Source",
            "Event",
            "MatchId",
            "MatchDate",
            "TeamA",
            "TeamB",
            "MapName",
            "MapNumber",
            "RoundCount",
            "Duration",
            "OriginalBaselineDemoId",
            "OriginalBaselineSplit",
            "MatchMethod",
            "MatchConfidence",
            "AssignedSplit",
            "SplitLockReason",
        }
        rows = rec["rows"]
        self.assertEqual(len(rows), 395)
        self.assertEqual(sum(rec["classification_counts"].values()), 395)
        for row in rows:
            self.assertIn(row["Classification"], allowed)
            self.assertTrue(required_fields.issubset(row.keys()))

    def test_02_AmbiguousOverlapCannotEnterTraining(self) -> None:
        rec = json_load(REPO_ARTIFACT_DIR / "corpus_overlap_reconciliation.json")
        lock = json_load(REPO_ARTIFACT_DIR / "corpus_split_lock_final.json")
        self.assertEqual(rec["invariants"]["ambiguous_used_in_train"], 0)
        self.assertEqual(lock["ambiguous_used_in_train"], 0)
        for row in rec["rows"]:
            if row["Classification"] == "OVERLAP_IDENTITY_AMBIGUOUS":
                self.assertEqual(row["AssignedSplit"], "QUARANTINE")

    def test_03_OriginalSplitLockIsPreserved(self) -> None:
        rec = json_load(REPO_ARTIFACT_DIR / "corpus_overlap_reconciliation.json")
        self.assertEqual(rec["invariants"]["split_violations"], 0)
        self.assertEqual(rec["invariants"]["leakage_total"], 0)
        for row in rec["rows"]:
            if row["Classification"] in ("BASELINE_MATCH_BY_SHA256", "BASELINE_MATCH_BY_STRONG_IDENTITY"):
                self.assertEqual(row["AssignedSplit"], row["OriginalBaselineSplit"])

    def test_04_NovelDemoMayEnterAuditHoldout(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            dec = run_phase_b_audit_holdout(
                {"classification_counts": {"NOVEL_DEMO": 40}, "total_accepted_demos": 40},
                repo_artifact_dir=Path(tmp),
            )
            self.assertEqual(dec["decision_code"], "AUDIT_HOLDOUT_RESERVED_FROM_NOVEL")
            self.assertGreaterEqual(dec["audit_holdout_demos"], 10)
            self.assertGreaterEqual(dec["audit_holdout_demos"], int(0.05 * 40))

    def test_05_AuditHoldoutDecisionIsExplicit(self) -> None:
        dec = json_load(REPO_ARTIFACT_DIR / "audit_holdout_decision.json")
        self.assertEqual(dec["decision_code"], "AUDIT_HOLDOUT_UNAVAILABLE_DUE_TO_BASELINE_SPLIT_LOCK")
        self.assertEqual(dec["audit_holdout_demos"], 0)
        self.assertFalse(dec["synthetic_or_fabricated_holdout"])

    def test_06_AmbiguousLabelsCannotSuperviseSpot(self) -> None:
        qa = json_load(REPO_ARTIFACT_DIR / "spot_supervision_quality_audit.json")
        self.assertEqual(qa["label_ambiguous_audit"]["spot_loss_mask_true_count"], 0)
        self.assertEqual(qa["label_ambiguous_audit"]["spot_loss_effective_weight_for_ambiguous"], 0.0)
        self.assertEqual(qa["label_ambiguous_audit"]["spot_sampling_weight_when_spot_loss"], 0)
        self.assertEqual(qa["invariants"]["ambiguous_with_spot_loss_active"], 0)

    def test_07_WrongSideCannotSuperviseSpot(self) -> None:
        qa = json_load(REPO_ARTIFACT_DIR / "spot_supervision_quality_audit.json")
        self.assertEqual(qa["invariants"]["wrong_side_with_spot_loss_active"], 0)
        self.assertEqual(list(qa["spot_supervised_audit"]["side_distribution"].keys()), ["TR"])

    def test_08_WrongSectorCannotSuperviseSpot(self) -> None:
        qa = json_load(REPO_ARTIFACT_DIR / "spot_supervision_quality_audit.json")
        self.assertEqual(qa["invariants"]["wrong_sector_with_spot_loss_active"], 0)
        self.assertEqual(qa["invariants"]["objective_incompatible_authority_label"], 0)
        self.assertEqual(qa["invariants"]["unknown"], 0)

    def test_09_EverySpotSupervisedSampleHasProvenance(self) -> None:
        qa = json_load(REPO_ARTIFACT_DIR / "spot_supervision_quality_audit.json")
        sup = qa["spot_supervised_audit"]
        self.assertEqual(sup["total_spot_supervised_rows"], 445878)
        self.assertEqual(sum(sup["provenance_distribution"].values()), 445878)
        self.assertEqual(sup["active_spot_classes"], 27)
        for row in sup["per_spot_support"]:
            if row["support"] == 0:
                self.assertEqual(row["share"], "N/A")

    def test_10_DatasetManifestIsImmutable(self) -> None:
        seal = json_load(REPO_ARTIFACT_DIR / "frozen_dataset_manifest.json")
        c_root = resolve_corpus_root()
        freeze_dir = c_root / "professional_tr_corpus_v3_1_v1"
        self.assertTrue(seal["immutable"])
        self.assertEqual(sha256_file(freeze_dir / "dataset_manifest.json"), seal["dataset_manifest_sha256"])
        self.assertEqual(sha256_file(freeze_dir / "split_manifest.json"), seal["split_manifest_sha256"])
        self.assertEqual(sha256_file(freeze_dir / "label_manifest.json"), seal["label_manifest_sha256"])
        self.assertEqual(sha256_file(freeze_dir / "shard_inventory.json"), seal["shard_inventory_sha256"])

    def test_11_OriginalCorpusRemainsUnchanged(self) -> None:
        prot_check = verify_protected_hashes(REPO_ARTIFACT_DIR / "protected_hashes.json", REPO_ROOT)
        self.assertTrue(prot_check["all_intact"], msg=f"Mismatches: {prot_check['mismatches']}")

    def test_12_OriginalOnnxRemainsUnchanged(self) -> None:
        prot = json_load(REPO_ARTIFACT_DIR / "protected_hashes.json")
        for key in ("onnx_v3_candidate", "onnx_v3_candidate_data", "onnx_v2", "onnx_v2_data"):
            exp = prot["core_artifacts"][key]["sha256"]
            act = sha256_file(REPO_ROOT / IMMUTABLE_CORE_FILES[key])
            self.assertEqual(act, exp, msg=f"ONNX mutado: {key}")

    def _blocked_by_test_gate_status(self) -> tuple[bool, str, dict[str, Any]]:
        tr = json_load(REPO_ARTIFACT_DIR / "test_result.json")
        if tr.get("verdict") != "PASS":
            return True, "NOT_EXECUTED_BLOCKED_BY_TEST_GATE", tr
        return False, "EXECUTED", tr

    def test_13_CtModelRemainsFrozen(self) -> None:
        comp = json_load(REPO_ARTIFACT_DIR / "dataset_composition_manifest.json")
        self.assertFalse(comp["ct_training_included"])
        self.assertFalse(comp["physical_mutation_of_sources"])
        prot = json_load(REPO_ARTIFACT_DIR / "protected_hashes.json")
        for key in ("onnx_v3_candidate", "onnx_v3_candidate_data"):
            exp_sha = prot["core_artifacts"][key]["sha256"]
            act_sha = sha256_file(REPO_ROOT / IMMUTABLE_CORE_FILES[key])
            self.assertEqual(act_sha, exp_sha, msg=f"Modelo CT/V3 mutado em disco: {key}")
        exp_p = REPO_ARTIFACT_DIR / "onnx_export_manifest.json"
        if exp_p.exists():
            exp_m = json_load(exp_p)
            self.assertTrue(exp_m["ct_onnx_byte_identical"])
        else:
            blocked, status, _ = self._blocked_by_test_gate_status()
            self.assertTrue(blocked, msg="onnx_export_manifest.json ausente mesmo com FASE J=PASS")
            self.assertEqual(status, "NOT_EXECUTED_BLOCKED_BY_TEST_GATE")

    def test_14_TrainingViewUsesFiniteWeights(self) -> None:
        store_val = SplitSourceStore("validation", corpus_root=resolve_corpus_root())
        p_int, p_pro, diag = compute_controlled_sampling_probs(
            store_val, role_balanced=True, spot_class_balanced=True, spot_oversample_ratio=0.40
        )
        self.assertTrue(diag["int_weights_all_finite"])
        self.assertTrue(diag["pro_weights_all_finite"])
        self.assertAlmostEqual(float(p_int.sum()), 1.0, places=5)
        self.assertAlmostEqual(float(p_pro.sum()), 1.0, places=5)

    def test_15_ProfessionalCorpusCannotDominateUnbounded(self) -> None:
        store_val = SplitSourceStore("validation", corpus_root=resolve_corpus_root())
        _, _, diag = compute_controlled_sampling_probs(
            store_val, role_balanced=True, spot_class_balanced=True, spot_oversample_ratio=0.40
        )
        self.assertLess(diag["max_demo_sampling_share"], 0.15)
        self.assertLess(diag["max_spot_supervised_share"], 0.25)

    def test_16_TestIsEvaluatedExactlyOnce(self) -> None:
        tr = json_load(REPO_ARTIFACT_DIR / "test_result.json")
        vs = json_load(REPO_ARTIFACT_DIR / "validation_selection.json")
        self.assertEqual(tr["test_eval_count"], 1)
        self.assertTrue(tr["zero_retuning_enforced"])
        self.assertEqual(vs["test_eval_count"], 0)

    def test_17_CandidateIsSelectedBeforeTest(self) -> None:
        fc = json_load(REPO_ARTIFACT_DIR / "frozen_candidate.json")
        tr = json_load(REPO_ARTIFACT_DIR / "test_result.json")
        self.assertEqual(fc["selected_on"], "VALIDATION_ONLY")
        self.assertEqual(fc["checkpoint_sha256"], tr["frozen_candidate_sha256"])

    def test_18_ThreeSeedsAreTracked(self) -> None:
        runs = json_load(REPO_ARTIFACT_DIR / "training_runs.json")
        self.assertGreaterEqual(len(runs["runs"]), 3)
        self.assertEqual({r["seed"] for r in runs["runs"]}, {42028, 42029, 42030})
        self.assertTrue(runs["smoke_preflight"]["passed"])

    def test_19_V31OnnxUsesNewPath(self) -> None:
        blocked, status, tr = self._blocked_by_test_gate_status()
        exp_p = REPO_ARTIFACT_DIR / "onnx_export_manifest.json"
        if blocked:
            self.assertEqual(status, "NOT_EXECUTED_BLOCKED_BY_TEST_GATE")
            self.assertFalse(tr.get("all_test_gates_passed"))
            self.assertFalse(exp_p.exists(), msg="onnx_export_manifest.json nao deveria existir com FASE J bloqueada")
            self.assertFalse(V3_1_ONNX_PATH.exists(), msg="ONNX V3.1 nao deveria ter sido exportado apos STOP da FASE J")
            return
        m = json_load(exp_p)
        self.assertTrue(V3_1_ONNX_PATH.exists())
        self.assertTrue(V3_1_ONNX_DATA_PATH.exists())
        self.assertNotEqual(
            V3_1_ONNX_PATH.resolve(),
            (REPO_ROOT / IMMUTABLE_CORE_FILES["onnx_v3_candidate"]).resolve(),
        )
        self.assertTrue(m["isolated_directory_load_ok"])
        self.assertEqual(m["inputs"], 8)
        self.assertEqual(m["outputs"], 14)

    def test_20_PytorchOnnxParityPasses(self) -> None:
        blocked, status, _ = self._blocked_by_test_gate_status()
        par_p = REPO_ARTIFACT_DIR / "pytorch_onnx_parity.json"
        if blocked:
            self.assertEqual(status, "NOT_EXECUTED_BLOCKED_BY_TEST_GATE")
            self.assertFalse(par_p.exists(), msg="pytorch_onnx_parity.json nao deveria existir com FASE J bloqueada")
            return
        p = json_load(par_p)
        self.assertTrue(p["all_passed"])
        self.assertTrue(p["single_inference_all_passed"])

    def test_21_CanonicalEligibilityMatches(self) -> None:
        blocked, status, _ = self._blocked_by_test_gate_status()
        par_p = REPO_ARTIFACT_DIR / "pytorch_onnx_parity.json"
        oc_p = REPO_ARTIFACT_DIR / "offline_comparison.json"
        if blocked:
            self.assertEqual(status, "NOT_EXECUTED_BLOCKED_BY_TEST_GATE")
            self.assertFalse(par_p.exists())
            self.assertFalse(oc_p.exists())
            return
        p = json_load(par_p)
        oc = json_load(oc_p)
        self.assertTrue(p["batch_inference_b16"]["canonical_eligibility_identical"])
        self.assertTrue(oc["invariants"]["shadow_authority_parity_preserved"])

    def test_22_UnsafeAcceptsRemainZero(self) -> None:
        tr = json_load(REPO_ARTIFACT_DIR / "test_result.json")
        for k in ("internal_old_tr", "professional_pro_tr", "combined_tr"):
            self.assertEqual(tr["candidate_metrics"][k]["unsafe_accepts"], 0)

    def test_23_HistoricalArtifactsRemainUnchanged(self) -> None:
        prot = compute_protected_hashes(REPO_ROOT)
        saved = json_load(REPO_ARTIFACT_DIR / "protected_hashes.json")
        for marco, rec in saved["historical_deliverables"].items():
            self.assertEqual(prot["historical_deliverables"][marco]["sha256"], rec["sha256"])


if __name__ == "__main__":
    unittest.main()
