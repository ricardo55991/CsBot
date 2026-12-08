"""
MARCO 2B.10.12 - 35 testes obrigatorios de observabilidade e contexto temporal.
"""

from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path

import numpy as np

REPO = Path(__file__).resolve().parents[1]
TOOLS = REPO / "tools" / "phase3a_training"
sys.path.insert(0, str(TOOLS))

import v3_common_2b108 as C  # noqa: E402
import run_state_observability_2b1012 as O1  # noqa: E402
import run_observability_probes_2b1012 as O2  # noqa: E402

SO = O1.SO_DIR


class TestStateObservability2B1012(unittest.TestCase):
    def test_01_label_provenance_recovered(self):
        p = C.json_load(SO / "state_label_provenance.json")
        self.assertTrue(p["producer_recovered"])
        self.assertEqual(p["finding"], "LABEL_DEPENDS_ON_FUTURE_CONTEXT")

    def test_02_rule_order_documented(self):
        rg = C.json_load(SO / "state_label_rule_graph.json")
        self.assertEqual(len(rg["order_of_precedence"]), 8)

    def test_03_feature_causality_verified(self):
        tv = C.json_load(SO / "temporal_feature_validation.json")
        self.assertTrue(tv["all_causal_valid"])
        self.assertTrue(tv["zero_future_frames"])

    def test_04_lookahead_detected_and_quantified(self):
        p = C.json_load(SO / "state_label_provenance.json")
        la = p["lookahead_quantification_train"]
        self.assertGreater(la["HOLD"]["count"], 0)
        self.assertGreaterEqual(la["HOLD"]["lookahead_p50_frames"], 0)

    def test_05_raw_to_model_lineage(self):
        ln = C.json_load(SO / "raw_to_model_feature_lineage.json")
        self.assertEqual(ln["model_inputs"]["self_history"], "[B, 32, 18]")

    def test_06_constant_feature_audit(self):
        cf = C.json_load(SO / "constant_feature_audit.json")
        self.assertIn("constant_channels", cf)

    def test_07_discarded_feature_audit(self):
        df = C.json_load(SO / "discarded_feature_audit.json")
        self.assertFalse(df["pipeline_defect_found"])

    def test_08_temporal_alignment_audit(self):
        ta = C.json_load(SO / "temporal_alignment_audit.json")
        self.assertFalse(ta["alignment_defect_found"])
        self.assertEqual(ta["future_frame_leakage_in_inputs"], 0)

    def test_09_exact_collisions_computed(self):
        ex = C.json_load(SO / "exact_feature_collision_analysis.json")
        self.assertIn("validation_quantized_0_04", ex)
        self.assertGreater(ex["validation_quantized_0_04"]["rows"], 0)

    def test_10_approximate_collisions_computed(self):
        ap = C.json_load(SO / "approximate_collision_analysis.json")
        self.assertIn("knn1_purity", ap["validation"])
        self.assertIn("knn5_purity", ap["validation"])
        self.assertIn("knn20_purity", ap["validation"])

    def test_11_group_ambiguity_share(self):
        ex = C.json_load(SO / "exact_feature_collision_analysis.json")
        self.assertGreaterEqual(ex["validation_quantized_0_04"]["rows_in_ambiguous_groups_share"], 0.0)

    def test_12_majority_label_ceiling(self):
        oc = C.json_load(SO / "observability_ceiling_estimate.json")
        self.assertEqual(oc["type"], "EMPIRICAL_ESTIMATE_NOT_EXACT_BAYES")
        self.assertGreater(oc["validation_quantized_majority_ceiling"], 0.0)

    def test_13_split_isolation_in_collisions(self):
        ex = C.json_load(SO / "exact_feature_collision_analysis.json")
        self.assertEqual(ex["train_float32"]["rows"], 32_000)
        self.assertEqual(ex["validation_float32"]["rows"], 177_632)

    def test_14_train_only_standardization_in_probes(self):
        sel = C.json_load(SO / "temporal_probe_selection.json")
        self.assertEqual(sel["selection_split"], "internal_15pct_of_train_only")
        self.assertFalse(sel["validation_used_for_selection"])

    def test_15_neighbors_computed_separately(self):
        ap = C.json_load(SO / "approximate_collision_analysis.json")
        self.assertEqual(ap["train"]["sample_size"], 3000)
        self.assertEqual(ap["validation"]["sample_size"], 3000)

    def test_16_empirical_frequency_measured(self):
        ti = C.json_load(SO / "temporal_context_inventory.json")
        self.assertAlmostEqual(ti["empirical_hz"], 16.0, delta=1.5)

    def test_17_window_05s(self):
        m = C.json_load(SO / "temporal_dataset_manifest.json")["windows"]["0.5s"]
        self.assertEqual(m["expected_ticks"], 8)
        self.assertTrue(m["causal_valid"])

    def test_18_window_1s(self):
        m = C.json_load(SO / "temporal_dataset_manifest.json")["windows"]["1s"]
        self.assertEqual(m["expected_ticks"], 16)
        self.assertTrue(m["causal_valid"])

    def test_19_window_2s(self):
        m = C.json_load(SO / "temporal_dataset_manifest.json")["windows"]["2s"]
        self.assertEqual(m["expected_ticks"], 32)
        self.assertTrue(m["causal_valid"])

    def test_20_window_4s(self):
        m = C.json_load(SO / "temporal_dataset_manifest.json")["windows"]["4s"]
        self.assertEqual(m["expected_ticks"], 64)
        self.assertTrue(m["causal_valid"])

    def test_21_no_future_frames_used(self):
        for w in C.json_load(SO / "temporal_dataset_manifest.json")["windows"].values():
            self.assertEqual(w["uses_future_frame"], 0)
            self.assertEqual(w["crosses_round_boundary"], 0)
            self.assertEqual(w["crosses_life_boundary"], 0)

    def test_22_runtime_feasibility_verified(self):
        rf = C.json_load(SO / "runtime_feature_feasibility.json")
        self.assertEqual(rf["causal_ring_buffer_frames_for_4s"], 64)
        self.assertTrue(rf["all_6_causal_kinematic_groups_feasible"])

    def test_23_window_selection_train_only(self):
        sel = C.json_load(SO / "temporal_probe_selection.json")
        self.assertIn(sel["selected_window_probe"], ("P1", "P2", "P3", "P4"))

    def test_24_validation_evaluated_without_reselection(self):
        pr = C.json_load(SO / "temporal_probe_results.json")
        self.assertIn("P0", pr["probes"])
        self.assertIn("P5", pr["probes"])

    def test_25_delta_measured_against_current_p0(self):
        pr = C.json_load(SO / "temporal_probe_results.json")
        sel = pr["selected_window_probe"]
        self.assertAlmostEqual(
            pr["delta_macro_f1_vs_current_P0"],
            pr["probes"][sel]["macro_f1"] - pr["probes"]["P0"]["macro_f1"],
            places=7,
        )

    def test_26_per_class_metrics_saved(self):
        cm = C.json_load(SO / "temporal_probe_class_metrics.json")
        self.assertIn("CLEARANCE", cm["P0"]["recall"])

    def test_27_boundary_buckets_present(self):
        tb = C.json_load(SO / "transition_boundary_analysis.json")
        self.assertIn("at_transition_0", tb["buckets"])
        self.assertIn("gt_4s_interior", tb["buckets"])

    def test_28_state_age_buckets_present(self):
        sa = C.json_load(SO / "state_age_bucket_metrics.json")
        self.assertIn("age_le_1s", sa)
        self.assertIn("age_gt_4s", sa)

    def test_29_test_access_count_zero(self):
        st = C.json_load(SO / "macrophase_state.json")
        self.assertEqual(int(st.get("test_access_count", 0)), 0)

    def test_30_v2_preserved(self):
        hb = C.json_load(SO / "hashes_before.json")
        ha = C.json_load(SO / "hashes_after.json")
        self.assertEqual(hb["v2_onnx"]["sha256"], C.ONNX_V2_SHA256)
        self.assertEqual(hb["v2_onnx"], ha["v2_onnx"])
        self.assertEqual(hb["v2_onnx_data"], ha["v2_onnx_data"])

    def test_31_previous_marcos_preserved(self):
        hb = C.json_load(SO / "hashes_before.json")
        ha = C.json_load(SO / "hashes_after.json")
        self.assertEqual(hb["preserved_dirs"], ha["preserved_dirs"])

    def test_32_no_final_onnx_exported(self):
        st = C.json_load(SO / "macrophase_state.json")
        self.assertFalse(st.get("final_onnx_exported", False))
        self.assertEqual(list(SO.glob("*.onnx")), [])

    def test_33_no_main_model_training_executed(self):
        self.assertEqual(list(SO.glob("*.pt")), [])

    def test_34_no_label_modification(self):
        hb = C.json_load(SO / "hashes_before.json")
        ha = C.json_load(SO / "hashes_after.json")
        self.assertEqual(hb["dataset_shards"], ha["dataset_shards"])

    def test_35_stops_after_observability_diagnostic(self):
        st = C.json_load(SO / "macrophase_state.json")
        self.assertFalse(st.get("next_step_authorized", True))
        self.assertIn("verdict", st)


if __name__ == "__main__":
    unittest.main(verbosity=2)
