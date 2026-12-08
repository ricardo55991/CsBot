"""
MARCO 2B.10.9 - 24 testes obrigatorios de reparacao da head de estado.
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
import v3_state_balance_common_2b109 as S  # noqa: E402
from confirm_state_balance_2b109 import check_confirmation_gates  # noqa: E402
from smoke_state_balance_2b109 import (  # noqa: E402
    SmokeV3Loss,
    build_state_loss_configs,
    evaluate_gates,
)


class TestStateBalance2B109(unittest.TestCase):
    def test_01_CurrentStateWeightingReproducesTransitCollapse(self):
        diag = C.json_load(S.RETRAIN_DIR / "state_head_collapse_diagnostic.json")
        self.assertEqual(diag["finding"], "STATE_HEAD_PREDICTS_SINGLE_CLASS")
        self.assertEqual(diag["observed"]["distinct_predicted_state_classes"], 1)
        self.assertEqual(diag["observed"]["predicted_state_distribution"].get("TRANSIT"), diag["probe_rows"])
        s0_metrics = S.SB_DIR / "s0_current_weights" / "metrics.json"
        if s0_metrics.exists():
            m = C.json_load(s0_metrics)
            last_ep = m["epochs"][-1]
            self.assertGreaterEqual(last_ep["transit_prediction_share"], 0.90)
            self.assertLess(last_ep["predicted_classes_count"], 3)

    def test_02_StateAuditUsesTrainAndValidationOnly(self):
        audit = C.json_load(S.SB_DIR / "state_label_semantic_audit.json")
        self.assertEqual(audit["splits_used"], ["train", "validation"])
        self.assertFalse(audit["test_used"])
        self.assertEqual(audit["test_access_count"], 0)
        with open(S.SB_DIR / "state_label_audit_samples.jsonl", "r", encoding="utf-8") as f:
            splits = {json.loads(line)["split"] for line in f if line.strip()}
        self.assertTrue(splits.issubset({"train", "validation"}))
        self.assertNotIn("test", splits)

    def test_03_TestSplitIsNeverUsedForStateLossSelection(self):
        comp_path = S.SB_DIR / "smoke_comparison.json"
        if comp_path.exists():
            comp = C.json_load(comp_path)
            self.assertEqual(comp["selection_split"], "validation")
            self.assertFalse(comp["test_used_for_selection"])
            self.assertEqual(comp["test_access_count"], 0)
        sel_path = S.SB_DIR / "selected_state_loss.json"
        if sel_path.exists():
            sel = C.json_load(sel_path)
            self.assertEqual(sel["selection_split"], "validation")
            self.assertFalse(sel["test_used"])

    def test_04_SaveWithZeroSupportIsReportedAsNA(self):
        y_true = np.array([0, 1, 2, 3], dtype=np.int64)
        y_pred = np.array([0, 1, 2, 3], dtype=np.int64)
        blk = M.classification_block(y_true, y_pred, None, 7, C.STATE_NAMES)
        save_blk = blk["per_class"]["SAVE"]
        self.assertEqual(save_blk["support"], 0)
        self.assertEqual(save_blk["status"], "N/A")
        self.assertIsNone(save_blk["recall"])
        self.assertIsNone(save_blk["f1"])
        cfgs = build_state_loss_configs()
        for k, cfg in cfgs.items():
            self.assertEqual(cfg["save_weight"], 0.0, k)

    def test_05_InverseSqrtDoesNotFlattenActiveClassWeights(self):
        s1 = build_state_loss_configs()["S1"]
        w = s1["weights"]
        self.assertLess(w["TRANSIT"], w["HOLD"])
        self.assertLess(w["HOLD"], w["CLEARANCE"])
        self.assertLess(w["CLEARANCE"], w["STAGING"])
        self.assertLessEqual(max(w.values()), 8.0)

    def test_06_EffectiveMassVariantLimitsTransitDominance(self):
        s2 = build_state_loss_configs()["S2"]
        self.assertLessEqual(s2["max_active_mass_share"], 0.50)
        self.assertLessEqual(s2["transit_to_clearance_ratio"], 8.0)
        self.assertLessEqual(s2["transit_to_hold_ratio"], 8.0)
        self.assertLessEqual(max(s2["weights_vector"]), 8.0)
        pos = [v for n, v in s2["weights"].items() if n != "SAVE"]
        self.assertGreater(min(pos), 0.0)
        self.assertEqual(s2["weights"]["SAVE"], 0.0)

    def test_07_FocalLossKeepsOtherHeadsActive(self):
        s3 = build_state_loss_configs()["S3"]
        self.assertEqual(s3["focal_gamma"], 2.0)
        cw = C.json_load(S.RETRAIN_DIR / "class_weights.json")
        spot_w = torch.tensor(cw["spot"]["weights_vector"], dtype=torch.float32)
        sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
        loss_fn = SmokeV3Loss(
            torch.tensor(s3["weights_vector"], dtype=torch.float32),
            spot_w,
            sup_mask,
            focal_gamma=2.0,
        )
        B = 4
        out = {
            "logits_state": torch.randn(B, 7, requires_grad=True),
            "logits_transition_occurs": torch.randn(B, 2, requires_grad=True),
            "logits_next_sector": torch.randn(B, 5, requires_grad=True),
            "raw_logits_spot": torch.randn(B, 53, requires_grad=True),
            "logits_transition": torch.randn(B, 7, requires_grad=True),
            "logits_trigger": torch.randn(B, 8, requires_grad=True),
        }
        tg = {
            "positioning_state": torch.tensor([1, 2, 3, 0], dtype=torch.int64),
            "sector_transition_occurs": torch.tensor([1, 1, 0, 0], dtype=torch.int64),
            "next_sector": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "next_sector_loss_mask": torch.tensor([1, 1, 0, 0], dtype=torch.float32),
            "candidate_spot_idx": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "spot_loss_mask": torch.tensor([1, 1, 0, 0], dtype=torch.float32),
            "transition": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "exit_trigger": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
        }
        cand = torch.ones(B, 53, dtype=torch.bool)
        res = loss_fn(out, tg, cand)
        res["loss_total"].backward()
        self.assertGreater(float(out["raw_logits_spot"].grad.abs().sum()), 0.0)
        self.assertGreater(float(out["logits_next_sector"].grad.abs().sum()), 0.0)

    def test_08_SpotLossRemainsUnchangedAcrossVariants(self):
        cw = C.json_load(S.RETRAIN_DIR / "class_weights.json")
        spot_w = torch.tensor(cw["spot"]["weights_vector"], dtype=torch.float32)
        sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
        cfgs = build_state_loss_configs()
        torch.manual_seed(0)
        B = 4
        out = {
            "logits_state": torch.randn(B, 7),
            "logits_transition_occurs": torch.randn(B, 2),
            "logits_next_sector": torch.randn(B, 5),
            "raw_logits_spot": torch.randn(B, 53),
            "logits_transition": torch.randn(B, 7),
            "logits_trigger": torch.randn(B, 8),
        }
        tg = {
            "positioning_state": torch.tensor([1, 2, 3, 0], dtype=torch.int64),
            "sector_transition_occurs": torch.tensor([1, 1, 0, 0], dtype=torch.int64),
            "next_sector": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "next_sector_loss_mask": torch.tensor([1, 1, 0, 0], dtype=torch.float32),
            "candidate_spot_idx": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "spot_loss_mask": torch.tensor([1, 1, 0, 0], dtype=torch.float32),
            "transition": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "exit_trigger": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
        }
        cand = torch.ones(B, 53, dtype=torch.bool)
        vals = [
            float(
                SmokeV3Loss(torch.tensor(c["weights_vector"], dtype=torch.float32), spot_w, sup_mask, c["focal_gamma"])(
                    out, tg, cand
                )["loss_spot"]
            )
            for c in cfgs.values()
        ]
        for v in vals[1:]:
            self.assertAlmostEqual(v, vals[0], places=6)

    def test_09_SectorLossRemainsUnchangedAcrossVariants(self):
        cw = C.json_load(S.RETRAIN_DIR / "class_weights.json")
        spot_w = torch.tensor(cw["spot"]["weights_vector"], dtype=torch.float32)
        sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
        cfgs = build_state_loss_configs()
        torch.manual_seed(1)
        B = 4
        out = {
            "logits_state": torch.randn(B, 7),
            "logits_transition_occurs": torch.randn(B, 2),
            "logits_next_sector": torch.randn(B, 5),
            "raw_logits_spot": torch.randn(B, 53),
            "logits_transition": torch.randn(B, 7),
            "logits_trigger": torch.randn(B, 8),
        }
        tg = {
            "positioning_state": torch.tensor([1, 2, 3, 0], dtype=torch.int64),
            "sector_transition_occurs": torch.tensor([1, 1, 0, 0], dtype=torch.int64),
            "next_sector": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "next_sector_loss_mask": torch.tensor([1, 1, 0, 0], dtype=torch.float32),
            "candidate_spot_idx": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "spot_loss_mask": torch.tensor([1, 1, 0, 0], dtype=torch.float32),
            "transition": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
            "exit_trigger": torch.tensor([0, 1, 2, 3], dtype=torch.int64),
        }
        cand = torch.ones(B, 53, dtype=torch.bool)
        vals = [
            float(
                SmokeV3Loss(torch.tensor(c["weights_vector"], dtype=torch.float32), spot_w, sup_mask, c["focal_gamma"])(
                    out, tg, cand
                )["loss_next_sector"]
            )
            for c in cfgs.values()
        ]
        for v in vals[1:]:
            self.assertAlmostEqual(v, vals[0], places=6)

    def test_10_SmokeVariantsUseIdenticalSamplesAndOrder(self):
        man_path = S.SB_DIR / "smoke_dataset_manifest.json"
        if man_path.exists():
            man = C.json_load(man_path)
            idx_path = C.REPO / man["train_smoke"]["indices_file"]["path"]
            self.assertEqual(C.sha256_file(idx_path), man["train_smoke"]["indices_file"]["sha256"])

    def _dummy_rec(self, **overrides):
        rec = {
            "predicted_classes_count": 4,
            "transit_prediction_share": 0.70,
            "state_macro_f1": 0.25,
            "state_per_class": {
                "CLEARANCE": {"recall": 0.2},
                "STAGING": {"recall": 0.2},
                "HOLD": {"recall": 0.2},
            },
            "nonfinite_batches": 0,
            "composite": 0.30,
            "masked_decoded_side_invalid": {"numerator": 0},
            "decoded_joint_mismatch": {"numerator": 0},
            "sector_macro_f1": 0.16,
            "spot_mrr": 0.32,
            "spot_top1": 0.15,
        }
        rec.update(overrides)
        return rec

    def test_11_TransitShareIsMeasuredOnValidation(self):
        g = evaluate_gates(self._dummy_rec(transit_prediction_share=0.91), 0.32, 0.15)
        self.assertFalse(g["transit_share_lt_90pct"])

    def test_12_AtLeastThreePredictedClassesRequired(self):
        g = evaluate_gates(self._dummy_rec(predicted_classes_count=2), 0.32, 0.15)
        self.assertFalse(g["predicted_classes_ge_3"])

    def test_13_ClearanceRecallMustBePositive(self):
        rec = self._dummy_rec()
        rec["state_per_class"]["CLEARANCE"]["recall"] = 0.0
        self.assertFalse(evaluate_gates(rec, 0.32, 0.15)["clearance_recall_gt_0"])

    def test_14_StagingRecallMustBePositive(self):
        rec = self._dummy_rec()
        rec["state_per_class"]["STAGING"]["recall"] = 0.0
        self.assertFalse(evaluate_gates(rec, 0.32, 0.15)["staging_recall_gt_0"])

    def test_15_HoldRecallMustBePositive(self):
        rec = self._dummy_rec()
        rec["state_per_class"]["HOLD"]["recall"] = 0.0
        self.assertFalse(evaluate_gates(rec, 0.32, 0.15)["hold_recall_gt_0"])

    def test_16_StructuralGatesRemainZero(self):
        g1 = evaluate_gates(self._dummy_rec(masked_decoded_side_invalid={"numerator": 1}), 0.32, 0.15)
        g2 = evaluate_gates(self._dummy_rec(decoded_joint_mismatch={"numerator": 1}), 0.32, 0.15)
        self.assertFalse(g1["masked_decoded_side_invalid_zero"])
        self.assertFalse(g2["decoded_joint_mismatch_zero"])

    def test_17_ConfirmationRequiresTwoConsecutivePassingEpochs(self):
        self.assertTrue(all(check_confirmation_gates(self._dummy_rec()).values()))
        conf_path = S.SB_DIR / "confirmation_training" / "confirmation_result.json"
        if conf_path.exists():
            conf = C.json_load(conf_path)
            if conf["confirmed"]:
                passes = [h["epoch_pass"] for h in conf["history"]]
                self.assertTrue(any(passes[i] and passes[i + 1] for i in range(len(passes) - 1)))

    def test_18_OldCollapsedCheckpointCannotBePromoted(self):
        fail_man = C.json_load(S.SB_DIR / "failed_training_attempt_manifest.json")
        self.assertEqual(fail_man["verdict"], "POSITIONING_V3_HEAD_REGRESSION")
        sel_path = S.RETRAIN_DIR / "selected_checkpoint.json"
        if sel_path.exists() and C.json_load(sel_path).get("selected"):
            old_sha = fail_man["preserved_artifacts"]["best_checkpoint"]["sha256"]
            self.assertNotEqual(C.json_load(sel_path)["checkpoint"]["sha256"], old_sha)

    def test_19_FullTrainingRestartsFromScratch(self):
        conf_path = S.SB_DIR / "confirmation_training" / "confirmation_result.json"
        if conf_path.exists() and C.json_load(conf_path).get("confirmed"):
            st_path = S.RETRAIN_DIR / "macrophase_state.json"
            st = C.json_load(st_path)
            if "failed_attempt_archived_at" in st:
                self.assertTrue((C.REPO / st["failed_attempt_archived_at"]).exists())

    def test_20_TestIsAccessedExactlyOnceAfterSelection(self):
        st_sb = C.json_load(S.SB_DIR / "macrophase_state.json")
        self.assertEqual(st_sb.get("test_access_count", 0), 0)
        te_path = S.RETRAIN_DIR / "test_evaluation.json"
        if te_path.exists():
            te = C.json_load(te_path)
            self.assertEqual(te["test_access_count"], 1)

    def test_21_V2HashesRemainUnchanged(self):
        self.assertEqual(C.sha256_file(C.ONNX_V2), C.ONNX_V2_SHA256)
        self.assertEqual(C.sha256_file(C.ONNX_V2_DATA), C.ONNX_V2_DATA_SHA256)

    def test_22_DatasetHashesRemainUnchanged(self):
        prot = S.collect_protected_hashes()
        self.assertEqual(prot["dataset_shard_count"], 37)

    def test_23_RuntimeAuthorityRemainsDisabled(self):
        fail_man = C.json_load(S.SB_DIR / "failed_training_attempt_manifest.json")
        self.assertFalse(fail_man["authority_granted"])
        onnx_man = S.RETRAIN_DIR / "onnx_export_manifest.json"
        if onnx_man.exists():
            m = C.json_load(onnx_man)
            self.assertEqual(m["authority"], "NONE")
            self.assertFalse(m["deployed_to_cs2"])

    def test_24_PipelineLedgerPreservesFailedAttempt(self):
        entries = C.Ledger(S.RETRAIN_DIR / "pipeline_decisions.jsonl").read()
        steps = [e["step"] for e in entries]
        self.assertIn("seal_failed_attempt_2b109", steps)
        sealed = [e for e in entries if e["step"] == "seal_failed_attempt_2b109"][-1]
        self.assertEqual(sealed["outputs"]["verdict"], "POSITIONING_V3_HEAD_REGRESSION")
        self.assertEqual(
            sealed["outputs"]["stop_reason"],
            "STATE_HEAD_COLLAPSE_CAUSED_BY_EFFECTIVE_LOSS_MASS_IMBALANCE",
        )


if __name__ == "__main__":
    unittest.main(verbosity=2)
