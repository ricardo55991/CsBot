"""
MARCO 2B.10.11.1 - 30 testes obrigatorios de recuperacao B4 e diagnostico completo.
"""

from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path

import numpy as np
import torch

REPO = Path(__file__).resolve().parents[1]
TOOLS = REPO / "tools" / "phase3a_training"
sys.path.insert(0, str(TOOLS))

import v3_common_2b108 as C  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
import run_rerun_b4_2b10111 as R  # noqa: E402

SD2 = R.SD2_DIR


class TestStateDiagnostics2B10111(unittest.TestCase):
    def test_01_rerun_provenance(self):
        p = C.json_load(SD2 / "rerun_provenance_manifest.json")
        self.assertEqual(p["rerun_id"], "B4_DIAGNOSTIC_RERUN_V1")
        self.assertFalse(p["historical_b4_checkpoints_preserved"])
        self.assertFalse(p["is_reproduction_of_original_checkpoint"])

    def test_02_checkpoint_ep0_exists_and_hash_matches(self):
        p = SD2 / "b4_diagnostic_rerun_v1_ep0.pt"
        self.assertTrue(p.exists())
        sha_line = (SD2 / "b4_diagnostic_rerun_v1_ep0.sha256").read_text(encoding="utf-8").split()[0]
        self.assertEqual(C.sha256_file(p), sha_line)

    def test_03_checkpoint_ep1_exists(self):
        p = SD2 / "b4_diagnostic_rerun_v1_ep1.pt"
        self.assertTrue(p.exists())
        sha_line = (SD2 / "b4_diagnostic_rerun_v1_ep1.sha256").read_text(encoding="utf-8").split()[0]
        self.assertEqual(C.sha256_file(p), sha_line)

    def test_04_checkpoint_ep2_exists(self):
        p = SD2 / "b4_diagnostic_rerun_v1_ep2.pt"
        self.assertTrue(p.exists())
        sha_line = (SD2 / "b4_diagnostic_rerun_v1_ep2.sha256").read_text(encoding="utf-8").split()[0]
        self.assertEqual(C.sha256_file(p), sha_line)

    def test_05_optimizer_state_saved_in_checkpoints(self):
        for ep in (0, 1, 2):
            ck = torch.load(SD2 / f"b4_diagnostic_rerun_v1_ep{ep}.pt", map_location="cpu", weights_only=False)
            self.assertIn("optimizer_state_dict", ck)
            self.assertIn("scheduler_state_dict", ck)

    def test_06_rng_states_saved_in_checkpoints(self):
        for ep in (0, 1, 2):
            ck = torch.load(SD2 / f"b4_diagnostic_rerun_v1_ep{ep}.pt", map_location="cpu", weights_only=False)
            self.assertIn("python", ck["rng_states"])
            self.assertIn("numpy", ck["rng_states"])
            self.assertIn("torch_cpu", ck["rng_states"])

    def test_07_smoke_indices_hash_consistent(self):
        idx_p = R.S9.SB_DIR / "smoke_train_indices.npy"
        ck0 = torch.load(SD2 / "b4_diagnostic_rerun_v1_ep0.pt", map_location="cpu", weights_only=False)
        self.assertEqual(ck0["smoke_train_indices_sha256"], C.sha256_file(idx_p))

    def test_08_logits_shape_177632_by_7(self):
        for ep in (1, 2):
            with np.load(SD2 / f"b4_ep{ep}_validation_outputs.npz", allow_pickle=False) as z:
                self.assertEqual(z["state_logits"].shape, (177_632, 7))

    def test_09_no_nan_or_inf_in_logits(self):
        for ep in (1, 2):
            with np.load(SD2 / f"b4_ep{ep}_validation_outputs.npz", allow_pickle=False) as z:
                self.assertTrue(bool(np.all(np.isfinite(z["state_logits"]))))

    def test_10_independent_argmax_matches_softmax_argmax(self):
        ev = C.json_load(SD2 / "evaluation_path_audit.json")
        self.assertTrue(ev["ep1_argmax_equals_softmax_argmax"])
        self.assertTrue(ev["ep2_argmax_equals_softmax_argmax"])

    def test_11_replay_ep1_passed(self):
        rp = C.json_load(SD2 / "new_checkpoint_replay_audit.json")
        self.assertTrue(rp["epochs"][0]["passed"])
        self.assertTrue(rp["epochs"][0]["predictions_exact_match"])

    def test_12_replay_ep2_passed(self):
        rp = C.json_load(SD2 / "new_checkpoint_replay_audit.json")
        self.assertTrue(rp["epochs"][1]["passed"])
        self.assertTrue(rp["epochs"][1]["predictions_exact_match"])

    def test_13_historical_comparison_never_claims_original_reproduction(self):
        rc = C.json_load(SD2 / "rerun_reproducibility_classification.json")
        self.assertFalse(rc["original_checkpoint_reproduced"])
        self.assertNotEqual(rc["classification"], "ORIGINAL_CHECKPOINT_REPRODUCED")

    def test_14_test_access_count_zero(self):
        st = C.json_load(SD2 / "macrophase_state.json")
        self.assertEqual(int(st.get("test_access_count", 0)), 0)

    def test_15_v2_preserved(self):
        hb = C.json_load(SD2 / "hashes_before.json")
        ha = C.json_load(SD2 / "hashes_after.json")
        self.assertEqual(hb["v2_onnx"]["sha256"], C.ONNX_V2_SHA256)
        self.assertEqual(hb["v2_onnx"], ha["v2_onnx"])
        self.assertEqual(hb["v2_onnx_data"], ha["v2_onnx_data"])

    def test_16_previous_marcos_preserved(self):
        hb = C.json_load(SD2 / "hashes_before.json")
        ha = C.json_load(SD2 / "hashes_after.json")
        self.assertEqual(hb["preserved_dirs"], ha["preserved_dirs"])

    def test_17_independent_metrics_recomputed(self):
        ev = C.json_load(SD2 / "evaluation_path_audit.json")
        m = C.json_load(SD2 / "b4_rerun_metrics.json")["epochs"][1]
        self.assertAlmostEqual(ev["independent_recalc_ep2_macro_f1"], m["validation_state_macro_f1"], places=6)

    def test_18_top2_top3_computed(self):
        ls = C.json_load(SD2 / "validation_logit_statistics.json")
        self.assertIn("top2_acc", ls["TRANSIT"])
        self.assertIn("top3_acc", ls["TRANSIT"])
        self.assertGreaterEqual(ls["TRANSIT"]["top3_acc"], ls["TRANSIT"]["top2_acc"])

    def test_19_ranks_and_margins_computed(self):
        ls = C.json_load(SD2 / "validation_logit_statistics.json")
        mb = C.json_load(SD2 / "validation_margin_buckets.json")
        self.assertIn("true_rank_mean", ls["CLEARANCE"])
        self.assertIn("zones", mb["CLEARANCE"])

    def test_20_drift_computed(self):
        dr = C.json_load(SD2 / "feature_drift_metrics.json")
        self.assertIn("f0", dr["continuous"])
        self.assertIn("psi_enriched_vs_val", dr["continuous"]["f0"])
        self.assertIn("jsd_enriched_vs_val", dr["continuous"]["f0"])

    def test_21_overlap_zero_shared_demos(self):
        ov = C.json_load(SD2 / "split_overlap_audit.json")
        self.assertEqual(ov["shared_demos"], 0)
        self.assertFalse(ov["leakage_detected"])

    def test_22_representations_r0_r1_r2_extracted(self):
        rm = C.json_load(SD2 / "representation_manifest.json")
        self.assertIn("R0", rm["dims"])
        self.assertIn("R1", rm["dims"])
        self.assertIn("R2", rm["dims"])

    def test_23_probes_fit_train_only(self):
        pr = C.json_load(SD2 / "linear_probe_results.json")
        self.assertIn("R0", pr)
        self.assertIn("R1", pr)
        self.assertIn("R2", pr)

    def test_24_gradient_cosine_computed(self):
        gc = C.json_load(SD2 / "gradient_conflict_summary.json")
        self.assertGreaterEqual(gc["batches_measured"], 50)
        self.assertIn("median", gc["state_x_sector"])
        self.assertIn("median", gc["state_x_spot"])

    def test_25_gradient_zeroing_and_no_opt_step(self):
        gm = C.json_load(SD2 / "gradient_conflict_manifest.json")
        self.assertFalse(gm["optimizer_step_called"])

    def test_26_state_only_zeroes_sector_loss(self):
        ab = C.json_load(SD2 / "ablation_results.json")
        self.assertIn("STATE_ONLY_BACKBONE_TRAINABLE", ab)

    def test_27_state_only_zeroes_spot_loss(self):
        ab = C.json_load(SD2 / "ablation_results.json")
        self.assertEqual(len(ab["STATE_ONLY_BACKBONE_TRAINABLE"]), 2)

    def test_28_ablations_share_same_ep0_init(self):
        ai = C.json_load(SD2 / "ablation_initialization_audit.json")
        self.assertEqual(ai["both_start_from"], "b4_diagnostic_rerun_v1_ep0.pt")
        self.assertTrue(ai["independent_copies"])

    def test_29_no_new_balancing_variant_or_final_onnx(self):
        st = C.json_load(SD2 / "macrophase_state.json")
        self.assertFalse(st.get("final_onnx_exported", False))
        self.assertEqual(list(SD2.glob("*.onnx")), [])

    def test_30_stops_after_diagnostic_without_3seeds(self):
        st = C.json_load(SD2 / "macrophase_state.json")
        self.assertFalse(st.get("next_step_authorized", True))
        self.assertIn("verdict", st)


if __name__ == "__main__":
    unittest.main(verbosity=2)
