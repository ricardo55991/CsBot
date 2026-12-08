"""Testes de auditoria e governanca da Macrofase 2B.10.23 (Retreino Positioning V3.2 TR)."""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path

from tools.tr_v3_1_retrain import IMMUTABLE_CORE_FILES, REPO_ROOT, json_load, sha256_file
from tools.tr_v3_2_dataset import REPO_V32_ART_DIR
from tools.tr_v3_2_retrain import (
    EXPECTED_DATASET_MANIFEST_SHA256,
    REPO_V32_RETRAIN_DIR,
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
    VERDICT_FAILED,
    VERDICT_ONNX_PARITY_FAILED,
    VERDICT_READY_FOR_CANARY,
    VERDICT_SHADOW_REGRESSION,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import (
    V3_2_ONNX_DATA_SHA256,
    V3_2_ONNX_SHA256,
    V3_CT_ONNX_SHA256,
    _derive_verdict_from_artifacts,
)


def _write_json(path: Path, obj: dict) -> None:
    path.write_text(json.dumps(obj), encoding="utf-8")


class TestTrRetrainV32_2B1023(unittest.TestCase):
    art_dir = REPO_V32_RETRAIN_DIR

    def test_pretrain_check_and_unknown_zero(self) -> None:
        pre = json_load(self.art_dir / "pretrain_check.json")
        self.assertTrue(pre["all_passed"])
        self.assertEqual(pre["unknown_count"], 0)
        self.assertEqual(pre["dataset_manifest_sha256"], EXPECTED_DATASET_MANIFEST_SHA256)
        self.assertTrue(pre["checks"]["protected_hashes_intact"])
        self.assertTrue(pre["checks"]["shard_inventory_20_of_20_intact"])
        self.assertTrue(pre["checks"]["all_6_heads_gradient_flow"])

    def test_ablation_and_three_seeds_selection_strictly_on_validation(self) -> None:
        val_sel = json_load(self.art_dir / "validation_selection.json")
        frozen = json_load(self.art_dir / "frozen_candidate.json")
        self.assertEqual(val_sel["selection_split"], "VALIDATION_ONLY")
        self.assertEqual(val_sel["test_eval_count"], 0)
        self.assertEqual(frozen["selection_split"], "VALIDATION_ONLY")
        self.assertEqual(frozen["test_eval_count_before_selection"], 0)
        self.assertIn(frozen["seed"], (42101, 42102, 42103))

    def test_split_opened_exactly_once_and_beats_baseline(self) -> None:
        test_res = json_load(self.art_dir / "test_result.json")
        self.assertEqual(test_res["test_eval_count"], 1)
        self.assertTrue(test_res["passed"])
        cand = test_res["candidate_metrics"]["combined_tr"]
        base = test_res["baseline_v3_metrics"]["combined_tr"]
        self.assertGreater(cand["spot_top1"], base["spot_top1"])
        self.assertGreater(cand["spot_top5"], base["spot_top5"])
        self.assertGreater(cand["spot_macro_f1"], base["spot_macro_f1"])
        self.assertGreater(cand["sector_macro_f1"], base["sector_macro_f1"])
        self.assertGreaterEqual(cand["projected_canonical_eligibility"]["projected_per_30_rounds"], 5.0)
        self.assertEqual(cand["projected_canonical_eligibility"]["unsafe_accepts"], 0)
        self.assertGreater(cand["spot_zero_support_classes"], 0)

    def test_onnx_export_and_ct_baseline_untouched(self) -> None:
        self.assertEqual(sha256_file(V3_BASELINE_ONNX_PATH), V3_CT_ONNX_SHA256)
        self.assertEqual(sha256_file(V3_2_ONNX_PATH), V3_2_ONNX_SHA256)
        self.assertEqual(sha256_file(V3_2_ONNX_DATA_PATH), V3_2_ONNX_DATA_SHA256)
        self.assertEqual(sha256_file(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json"), EXPECTED_DATASET_MANIFEST_SHA256)
        onnx_man = json_load(self.art_dir / "onnx_export_manifest.json")
        self.assertTrue(onnx_man["isolated_directory_load_ok"])
        self.assertTrue(onnx_man["v3_ct_baseline_untouched"])
        self.assertTrue(onnx_man["v2_untouched"])

    def test_pytorch_onnx_parity_and_offline_replay(self) -> None:
        par = json_load(self.art_dir / "pytorch_onnx_parity.json")
        self.assertTrue(par["all_passed"])
        self.assertLessEqual(par["max_abs_diff_pytorch_vs_onnx_batch"], 1e-4)
        self.assertLessEqual(par["max_abs_diff_batch_vs_single"], 1e-4)
        self.assertTrue(par["argmax_state_equal"])
        self.assertTrue(par["argmax_sector_equal"])
        self.assertTrue(par["top5_spot_equal"])
        self.assertTrue(par["canonical_eligibility_equal"])

        rep = json_load(self.art_dir / "offline_replay_comparison.json")
        self.assertTrue(rep["all_passed"])
        self.assertEqual(rep["test_eval_count"], 1)
        self.assertTrue(rep["ct_onnx_byte_identical"])
        self.assertFalse(rep["ct_material_regression"])
        self.assertEqual(rep["invariants"]["unsafe_accepts_total"], 0)

    def test_live_shadow3_and_shadow30_invariants(self) -> None:
        s3 = json_load(self.art_dir / "shadow3_result.json")
        s30 = json_load(self.art_dir / "shadow30_result.json")
        for s, target in ((s3, 3), (s30, 30)):
            self.assertTrue(s["passed"], f"Shadow{target} failed: {s.get('failed_gates')}")
            self.assertTrue(s["gates"]["v3_2_model_loaded"])
            self.assertGreaterEqual(s["rounds_observed"], target)
            self.assertEqual(s["safety_counters"]["unsafe_accepts"], 0)
            self.assertEqual(s["safety_counters"]["authority_grants"], 0)
            self.assertEqual(s["safety_counters"]["authority_leases"], 0)
            self.assertEqual(s["safety_counters"]["overwrites"], 0)
            self.assertEqual(s["safety_counters"]["residue"], 0)
            self.assertEqual(s["safety_counters"]["crashes"], 0)
            self.assertEqual(s["capture_meta"]["cs2_active_after"], 0)
            self.assertEqual(s["invalid_roles_observed"], {})
        self.assertGreaterEqual(s30["canonical_eligible_rounds"], 5)

    def test_deliverable_hashes_and_governance(self) -> None:
        deliv = json_load(self.art_dir / "deliverable_evidence.json")
        dec = json_load(self.art_dir / "decision.json")
        report_text = (REPO_ROOT / deliv["report_path"]).read_text(encoding="utf-8")

        self.assertEqual(dec["verdict"], deliv["verdict"])
        self.assertEqual(dec["verdict"], VERDICT_READY_FOR_CANARY)
        self.assertEqual(deliv["human_approval_status"], "PENDING_HUMAN_REVIEW")
        self.assertEqual(deliv["review_label"], "AGENT_REVIEWED")
        self.assertNotIn("APPROVED_BY_USER", report_text)
        self.assertFalse(dec["canary_executed"])
        self.assertFalse(dec["multibot_executed"])
        self.assertFalse(dec["git_commit_executed"])
        self.assertEqual(deliv["ct_baseline_onnx_sha256"], V3_CT_ONNX_SHA256)
        self.assertEqual(sha256_file(REPO_ROOT / deliv["report_path"]), deliv["report_sha256"])

        for name, entry in deliv["artifacts"].items():
            p = REPO_ROOT / entry["path"]
            self.assertTrue(p.exists(), f"Missing artifact {name}: {p}")
            if name == "csbot_manager_dll_release":
                # Apos Macrofase 2B.10.24 (wiring cirurgico TR_SINGLE), a DLL anterior fica preservada em bak_pre_2b1024
                bak_24 = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll.bak_pre_2b1024")
                actual_candidates = {sha256_file(p)}
                if bak_24.exists():
                    actual_candidates.add(sha256_file(bak_24))
                self.assertIn(entry["sha256"], actual_candidates, f"Hash mismatch for {name}")
            else:
                self.assertEqual(sha256_file(p), entry["sha256"], f"Hash mismatch for {name}")
            self.assertNotIn(":\\", entry["path"], f"Non-relative path in deliverable: {entry['path']}")

    def test_verdict_derivation_counterfactuals(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            td = Path(tmp)
            base_docs = {
                "pretrain_check.json": {"all_passed": True},
                "test_result.json": {"test_eval_count": 1, "passed": True},
                "onnx_export_manifest.json": {"isolated_directory_load_ok": True},
                "pytorch_onnx_parity.json": {"all_passed": True},
                "offline_replay_comparison.json": {"all_passed": True},
                "shadow3_result.json": {"passed": True, "failed_gates": []},
                "shadow30_result.json": {"passed": True, "failed_gates": []},
            }
            for k, v in base_docs.items():
                _write_json(td / k, v)
            self.assertEqual(_derive_verdict_from_artifacts(td)[0], VERDICT_READY_FOR_CANARY)

            _write_json(td / "shadow30_result.json", {"passed": False, "failed_gates": ["canonical_eligible_rounds_ge_5"]})
            self.assertEqual(_derive_verdict_from_artifacts(td)[0], VERDICT_SHADOW_REGRESSION)

            _write_json(td / "shadow30_result.json", {"passed": True, "failed_gates": []})
            _write_json(td / "pytorch_onnx_parity.json", {"all_passed": False})
            self.assertEqual(_derive_verdict_from_artifacts(td)[0], VERDICT_ONNX_PARITY_FAILED)

            _write_json(td / "pytorch_onnx_parity.json", {"all_passed": True})
            _write_json(td / "test_result.json", {"test_eval_count": 1, "passed": False})
            self.assertEqual(_derive_verdict_from_artifacts(td)[0], VERDICT_FAILED)


if __name__ == "__main__":
    unittest.main()
