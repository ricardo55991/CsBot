"""
MARCO 2B.10.11 - Testes da Fase 0 (auditoria de checkpoints originais B4 e preservacao).
"""

from __future__ import annotations

import sys
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
TOOLS = REPO / "tools" / "phase3a_training"
sys.path.insert(0, str(TOOLS))

import v3_common_2b108 as C  # noqa: E402
import run_state_diagnostics_2b1011 as D  # noqa: E402


class TestStateDiagnostics2B1011(unittest.TestCase):
    def test_01_b4_original_checkpoint_absence_recorded_honestly(self):
        audit = C.json_load(D.SD_DIR / "checkpoint_loading_audit.json")
        self.assertEqual(audit["status"], "ORIGINAL_B4_CHECKPOINT_NOT_PRESERVED")
        self.assertEqual(audit["b4_checkpoints_in_state_balance_v2"], [])

    def test_02_no_substitute_checkpoints_created_in_state_diagnostics(self):
        pts = list(D.SD_DIR.glob("*.pt"))
        self.assertEqual(pts, [])

    def test_03_reproduction_check_stops_without_fabricating(self):
        rep = C.json_load(D.SD_DIR / "reproduction_check.json")
        self.assertEqual(rep["checkpoint_status"], "ORIGINAL_B4_CHECKPOINT_NOT_PRESERVED")
        self.assertEqual(rep["reproduction_status"], "NOT_REPRODUCIBLE_FROM_ORIGINAL_CHECKPOINT")
        self.assertFalse(rep["substitute_training_executed"])
        self.assertEqual(rep["verdict"], "POSITIONING_STATE_DIAGNOSTIC_REPRODUCTION_FAILED")

    def test_04_class_mapping_audit_order_and_dim(self):
        cm = C.json_load(D.SD_DIR / "class_mapping_audit.json")
        self.assertEqual(cm["state_names_order"], list(C.STATE_NAMES))
        self.assertEqual(cm["logits_state_dim"], 7)
        self.assertFalse(cm["save_changes_other_class_indices"])
        self.assertTrue(cm["mapping_matches_model_loss_and_confusion_matrix"])

    def test_05_evaluation_path_audit_clean(self):
        ev = C.json_load(D.SD_DIR / "evaluation_path_audit.json")
        self.assertTrue(ev["model_eval_called"])
        self.assertEqual(ev["argmax_dim"], 1)
        self.assertFalse(ev["duplicate_softmax_or_log_softmax"])
        self.assertFalse(ev["stale_prediction_cache"])

    def test_06_test_access_count_zero_and_no_onnx(self):
        st = C.json_load(D.SD_DIR / "macrophase_state.json")
        self.assertEqual(int(st.get("test_access_count", 0)), 0)
        self.assertFalse(st.get("final_onnx_exported", False))
        self.assertFalse(st.get("next_step_authorized", True))
        self.assertEqual(list(D.SD_DIR.glob("*.onnx")), [])

    def test_07_v2_and_previous_artifacts_unchanged(self):
        hb = C.json_load(D.SD_DIR / "hashes_before.json")
        ha = C.json_load(D.SD_DIR / "hashes_after.json")
        self.assertEqual(hb["v2_onnx"]["sha256"], C.ONNX_V2_SHA256)
        self.assertEqual(hb["v2_onnx"], ha["v2_onnx"])
        self.assertEqual(hb["v2_onnx_data"], ha["v2_onnx_data"])
        self.assertEqual(hb["state_balance_v2"], ha["state_balance_v2"])
        self.assertEqual(hb["state_balance_v1"], ha["state_balance_v1"])


if __name__ == "__main__":
    unittest.main(verbosity=2)
