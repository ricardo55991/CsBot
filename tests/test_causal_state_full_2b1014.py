"""
MARCO 2B.10.14 - 25 testes obrigatorios (15 Secao 15 + 10 Correcao 7).
"""

from __future__ import annotations

import sys
import unittest
from pathlib import Path

import numpy as np
import pyarrow.parquet as pq

REPO = Path(__file__).resolve().parents[1]
TOOLS = REPO / "tools" / "phase3a_training"
sys.path.insert(0, str(TOOLS))

import v3_common_2b108 as C  # noqa: E402
import build_causal_state_pilot_2b1013 as B13  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402
import pre_full_circularity_ablation_2b1014 as PRE14  # noqa: E402

OUT = C14.RUN_14_DIR


class TestCausalStateFull2B1014(unittest.TestCase):
    # --- 10 Testes Adicionais (Correcao 7) ---
    def test_01_StageCannotDirectlyDefineCausalState(self):
        circ = C.json_load(OUT / "causal_target_circularity_audit.json")
        self.assertFalse(circ["label_determinable_from_stage_alone"])
        self.assertEqual(circ["direct_circular_dependency"], 0)
        for cls_d in circ["classes"].values():
            self.assertFalse(cls_d["direct_dependency_on_stage"])

    def test_02_RoleCannotDirectlyDefineCausalState(self):
        circ = C.json_load(OUT / "causal_target_circularity_audit.json")
        self.assertFalse(circ["label_determinable_from_role_alone"])
        for cls_d in circ["classes"].values():
            self.assertFalse(cls_d["direct_dependency_on_role"])

    def test_03_StagingRequiresIndependentKinematicEvidence(self):
        th = C.json_load(B13.PILOT_OUT_DIR / "causal_state_contract_v2.json")["thresholds"]
        # stage == Staging mas deslocamento alto (> staging_disp_max) NAO pode virar STAGING
        sig = {
            "anchor_alive": np.array([True], dtype=bool),
            "valid_05s_ticks": np.array([8], dtype=np.int64),
            "valid_1s_ticks": np.array([16], dtype=np.int64),
            "spd_cur": np.array([80.0], dtype=np.float32),
            "s_05": np.array([80.0], dtype=np.float32),
            "d_05": np.array([20.0], dtype=np.float32),
            "y_05": np.array([0.0], dtype=np.float32),
            "s_1": np.array([80.0], dtype=np.float32),
            "d_1": np.array([th["staging_disp_max"] + 100.0], dtype=np.float32),
            "y_1": np.array([0.0], dtype=np.float32),
            "s_2": np.array([80.0], dtype=np.float32),
            "d_2": np.array([400.0], dtype=np.float32),
            "y_2": np.array([0.0], dtype=np.float32),
            "teammates_near_500": np.array([3], dtype=np.int64),
            "is_bomb_planted": np.array([False], dtype=bool),
            "has_c4": np.array([False], dtype=bool),
            "team": np.array([1], dtype=np.int64),
            "role": np.array([0], dtype=np.int64),
            "stage": np.array([C.STAGE_MAP["Staging"]], dtype=np.int64),
        }
        lbl, _, _ = B13.apply_causal_rules(sig, th)
        self.assertNotEqual(B13.CAUSAL_STATES[int(lbl[0])], "STAGING")

    def test_04_RetakeCannotUseInferredStageWithoutBombPlantedSignal(self):
        th = C.json_load(B13.PILOT_OUT_DIR / "causal_state_contract_v2.json")["thresholds"]
        sig = {
            "anchor_alive": np.array([True], dtype=bool),
            "valid_05s_ticks": np.array([8], dtype=np.int64),
            "valid_1s_ticks": np.array([16], dtype=np.int64),
            "spd_cur": np.array([120.0], dtype=np.float32),
            "s_05": np.array([120.0], dtype=np.float32),
            "d_05": np.array([50.0], dtype=np.float32),
            "y_05": np.array([0.0], dtype=np.float32),
            "s_1": np.array([120.0], dtype=np.float32),
            "d_1": np.array([120.0], dtype=np.float32),
            "y_1": np.array([0.0], dtype=np.float32),
            "s_2": np.array([120.0], dtype=np.float32),
            "d_2": np.array([200.0], dtype=np.float32),
            "y_2": np.array([0.0], dtype=np.float32),
            "teammates_near_500": np.array([0], dtype=np.int64),
            "is_bomb_planted": np.array([False], dtype=bool),
            "has_c4": np.array([False], dtype=bool),
            "team": np.array([0], dtype=np.int64),
            "role": np.array([C.ROLE_MAP["RETAKE_ENTRY"]], dtype=np.int64),
            "stage": np.array([C.STAGE_MAP["Retake"]], dtype=np.int64),
        }
        lbl, _, _ = B13.apply_causal_rules(sig, th)
        self.assertNotEqual(B13.CAUSAL_STATES[int(lbl[0])], "RETAKE")

    def test_05_StageRoleNeutralizedProbeRemainsLearnable(self):
        abl = C.json_load(OUT / "pilot_stage_role_ablation.json")
        self.assertTrue(abl["scenario_D_gate_passed"])
        d = abl["variants"]["D_stage_and_role_neutralized"]
        self.assertGreater(d["macro_f1"], 0.2106)
        self.assertGreaterEqual(d["predicted_classes"], 3)
        self.assertLess(d["transit_share"], 0.90)

    def test_06_UnsupportedStatesRemainInSevenOutputContract(self):
        self.assertEqual(len(C.STATE_NAMES), 7)
        self.assertEqual(C.STATE_NAMES, ["TRANSIT", "CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE", "SAVE"])
        wct = C.json_load(OUT / "causal_state_weight_contract.json")
        self.assertEqual(len(wct["weights_vector"]), 7)
        self.assertEqual(wct["weights_vector"][4:], [0.0, 0.0, 0.0])

    def test_07_UnsupportedStatesAreMaskedBeforeDecodedArgmax(self):
        logits = np.array([[0.1, 0.2, 0.3, 0.4, 10.0, 9.0, 8.0]], dtype=np.float32)
        y = np.array([3], dtype=np.int64)
        res = C14.eval_state_logits_raw_and_masked(y, logits)
        self.assertEqual(res["masked_decoded_unsupported_state_prediction_rate"], 0.0)
        self.assertEqual(res["predicted_counts"]["HOLD"], 1)
        self.assertEqual(res["predicted_counts"]["OBJECTIVE"], 0)

    def test_08_RawUnsupportedProbabilityIsStillReported(self):
        logits = np.array([[0.1, 0.2, 0.3, 0.4, 10.0, 0.0, 0.0]], dtype=np.float32)
        y = np.array([3], dtype=np.int64)
        res = C14.eval_state_logits_raw_and_masked(y, logits)
        self.assertEqual(res["raw_unsupported_state_prediction_rate"], 1.0)
        self.assertEqual(res["unsupported_classes_audit"]["OBJECTIVE"]["raw_prediction_count"], 1)
        self.assertGreater(res["unsupported_classes_audit"]["OBJECTIVE"]["mean_probability_mass"], 0.9)

    def test_09_TestMaterializationIsNotTestModelEvaluation(self):
        dist = C.json_load(OUT / "causal_state_distribution_full.json")
        self.assertEqual(dist["test_materialization_count"], 1)
        self.assertEqual(dist["test_model_evaluation_count"], 0)
        sel = C.json_load(OUT / "selected_checkpoint.json")
        self.assertEqual(sel["test_model_evaluation_count"], 0)

    def test_10_HasValidCandidateIsPreservedAsFourteenthOutput(self):
        onx = C.json_load(OUT / "onnx_export_manifest.json")
        self.assertEqual(onx["inputs"], 8)
        self.assertEqual(onx["outputs"], 14)
        self.assertTrue(onx["has_valid_candidate_preserved"])
        self.assertTrue(onx["has_valid_candidate_false_fail_closed"])
        self.assertFalse(onx["drop_in_compatible_with_v2"])
        self.assertTrue(onx["runtime_adapter_required"])

    # --- 15 Testes da Secao 15 ---
    def test_11_full_causal_target_uses_no_future(self):
        dist = C.json_load(OUT / "causal_state_distribution_full.json")
        for sp in ("train", "validation", "test_schema_and_counts_only"):
            self.assertEqual(dist[sp]["future_frames_used_sum"], 0)
            self.assertTrue(dist[sp]["max_source_le_label_ok"])

    def test_12_four_active_classes_preserved(self):
        dist = C.json_load(OUT / "causal_state_distribution_full.json")
        for c in ("TRANSIT", "CLEARANCE", "STAGING", "HOLD"):
            self.assertGreater(dist["train"]["counts_supervised"][c], 0)
            self.assertGreater(dist["validation"]["counts_supervised"][c], 0)

    def test_13_rare_states_are_na(self):
        tst = C.json_load(OUT / "test_evaluation.json")
        pc = tst["metrics"]["causal_state"]["per_class"]
        for c in ("OBJECTIVE", "RETAKE", "SAVE"):
            self.assertEqual(pc[c]["support"], 0)
            self.assertEqual(pc[c]["status"], "N/A")
            self.assertIsNone(pc[c]["f1"])

    def test_14_unknown_disables_loss(self):
        z = np.load(C14.FULL_DS_DIR / "causal_state_targets_full.npz", allow_pickle=False)
        for sp in ("tr", "va", "te"):
            lbl, msk = z[f"lbl_{sp}"], z[f"msk_{sp}"]
            unk = lbl == 7
            self.assertTrue(np.any(unk))
            self.assertFalse(bool(np.any(msk[unk])))
            self.assertTrue(bool(np.all(msk[~unk])))

    def test_15_state_weights_do_not_reproduce_transit_collapse(self):
        tst = C.json_load(OUT / "test_evaluation.json")
        cs = tst["metrics"]["causal_state"]
        self.assertLess(cs["transit_share"], 0.90)
        self.assertGreaterEqual(cs["predicted_classes_count"], 3)
        self.assertGreater(cs["macro_f1"], 0.2106)

    def test_16_state_effective_mass_gates(self):
        wct = C.json_load(OUT / "causal_state_weight_contract.json")
        self.assertTrue(wct["all_gates_passed"])
        self.assertLessEqual(wct["max_effective_mass_share"], 0.50)
        self.assertLessEqual(wct["transit_clearance_effective_mass_ratio"], 8.0)
        self.assertLessEqual(wct["transit_hold_effective_mass_ratio"], 8.0)
        self.assertLessEqual(wct["max_active_weight"], 8.0)

    def test_17_smoke_uses_zero_test(self):
        smk = C.json_load(OUT / "smoke_training_metrics.json")
        self.assertTrue(smk["smoke_passed"])
        self.assertEqual(smk["test_model_evaluation_count"], 0)

    def test_18_three_seeds_start_from_scratch(self):
        val = C.json_load(OUT / "validation_comparison.json")
        for s in ("42028", "42029", "42030"):
            self.assertIn(s, val["by_seed"])
            self.assertTrue((OUT / f"seed_{s}" / "best_checkpoint.pt").exists())

    def test_19_checkpoint_selected_before_test(self):
        sel = C.json_load(OUT / "selected_checkpoint.json")
        self.assertTrue(sel["checkpoint_selected_before_test"])
        self.assertEqual(sel["selection_split"], "validation")

    def test_20_test_accessed_once(self):
        fnd = C.json_load(OUT / "findings.json")
        self.assertEqual(fnd["test_model_evaluation_count"], 1)
        tst = C.json_load(OUT / "test_evaluation.json")
        self.assertEqual(tst["test_model_evaluation_count"], 1)

    def test_21_v2_unchanged(self):
        prt = C.json_load(OUT / "protected_hashes.json")
        self.assertEqual(C.sha256_file(C.ONNX_V2), prt["v2_onnx"]["sha256"])
        self.assertEqual(C.sha256_file(C.ONNX_V2_DATA), prt["v2_onnx_data"]["sha256"])

    def test_22_spot_target_v2_unchanged(self):
        prt = C.json_load(OUT / "protected_hashes.json")
        self.assertEqual(C.sha256_file(C.REPO / prt["catalog"]["path"]), prt["catalog"]["sha256"])
        for info in prt["spot_target_v2_pilot"].values():
            self.assertEqual(C.sha256_file(C.REPO / info["path"]), info["sha256"])

    def test_23_onnx_parity(self):
        par = C.json_load(OUT / "pytorch_onnx_parity.json")
        self.assertTrue(par["all_parity_passed"])

    def test_24_runtime_authority_disabled(self):
        fnd = C.json_load(OUT / "findings.json")
        self.assertFalse(fnd["deployed_to_cs2"])
        self.assertEqual(fnd["runtime_authority"], "NONE_SHADOW_ONLY")

    def test_25_failed_attempts_preserved(self):
        prt = C.json_load(OUT / "protected_hashes.json")
        for k, v in prt["previous_v3_attempts"].items():
            self.assertTrue(v, f"Tentativa anterior ausente: {k}")


if __name__ == "__main__":
    unittest.main()
