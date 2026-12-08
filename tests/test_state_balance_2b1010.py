"""
MARCO 2B.10.10 - 21 testes especificos do reparo controlado da massa efetiva de loss.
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
import v3_state_balance_2b1010 as S10  # noqa: E402
from run_state_balance_2b1010 import ControlledStateV3Loss  # noqa: E402


class TestStateBalance2B1010(unittest.TestCase):
    def _enr(self) -> np.ndarray:
        return np.array([22000, 3000, 2000, 4400, 252, 348, 0], dtype=np.float64)

    def test_01_sampled_distribution_calculation(self):
        pre = C.json_load(S10.SB2_DIR / "preflight_variants.json")
        b4 = pre["variants"]["B4"]
        tot = sum(v["count"] for v in b4["sampled_class_distribution"].values())
        self.assertEqual(tot, 32000)
        self.assertAlmostEqual(
            sum(v["share"] for v in b4["sampled_class_distribution"].values()), 1.0, places=9
        )

    def test_02_weights_calculation_b1_to_b4(self):
        pre = C.json_load(S10.SB2_DIR / "preflight_variants.json")["variants"]
        self.assertEqual(pre["B1"]["normalized_class_weights"]["TRANSIT"], 1.0)
        self.assertEqual(pre["B4"]["status_before_validation"], "PROPOSED")
        self.assertEqual(pre["B4"]["precheck_status"], "PRECHECK_APPROVED")
        for k in ("B0", "B1", "B2", "B3"):
            self.assertEqual(pre[k]["precheck_status"], "PRECHECK_REJECTED", k)

    def test_03_weights_normalization_weighted_mean_one(self):
        pre = C.json_load(S10.SB2_DIR / "preflight_variants.json")["variants"]
        for k, vd in pre.items():
            self.assertAlmostEqual(vd["weighted_mean_check"], 1.0, places=4, msg=k)

    def test_04_normalized_masses_sum_to_one(self):
        pre = C.json_load(S10.SB2_DIR / "preflight_variants.json")["variants"]
        for k, vd in pre.items():
            s = sum(v["share"] for v in vd["expected_effective_mass"].values())
            self.assertAlmostEqual(s, 1.0, places=9, msg=k)

    def test_05_save_zero_support_no_nan_inf(self):
        pre = C.json_load(S10.SB2_DIR / "preflight_variants.json")["variants"]
        for k, vd in pre.items():
            w = vd["normalized_class_weights"]["SAVE"]
            self.assertEqual(w, 0.0, k)
            self.assertTrue(np.isfinite(w))
            self.assertEqual(vd["expected_effective_mass"]["SAVE"]["status"], "N/A")

    def test_06_rejects_mass_below_5pct(self):
        cnt = self._enr()
        w = np.array([1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 0.0])
        res = S10.validate_balance_strategy("TEST_LOW", "ENRICHED", cnt, "NONE", w, w)
        self.assertEqual(res["precheck_status"], "PRECHECK_REJECTED")
        self.assertTrue(any("min_mass_share" in r for r in res["precheck_rejection_reasons"]))

    def test_07_rejects_mass_above_45pct(self):
        cnt = self._enr()
        w = np.array([1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 0.0])
        res = S10.validate_balance_strategy("TEST_HIGH", "ENRICHED", cnt, "NONE", w, w)
        self.assertEqual(res["precheck_status"], "PRECHECK_REJECTED")
        self.assertTrue(any("max_mass_share" in r for r in res["precheck_rejection_reasons"]))

    def test_08_rejects_max_min_ratio_above_9(self):
        cnt = self._enr()
        # Cria massa onde min=0.055 e max=0.52 (ratio > 9) -> tambem rejeita
        target = np.array([0.52, 0.12, 0.12, 0.13, 0.055, 0.055, 0.0])
        w = target / (cnt / cnt.sum())
        w[6] = 0.0
        res = S10.validate_balance_strategy("TEST_RATIO", "ENRICHED", cnt, "TARGET_MASS", w, w)
        self.assertEqual(res["precheck_status"], "PRECHECK_REJECTED")
        self.assertTrue(any("max_min_ratio" in r for r in res["precheck_rejection_reasons"]))

    def test_09_detects_natural_weights_with_enriched_sampler(self):
        cnt = self._enr()
        w = np.ones(7)
        w[6] = 0.0
        with self.assertRaises(S10.BalanceInvariantError):
            S10.validate_balance_strategy("BAD_DOUBLE", "ENRICHED", cnt, "NATURAL_TRAIN", w, w)

    def test_10_detects_double_weight_application(self):
        cnt = self._enr()
        w = np.ones(7)
        w[6] = 0.0
        with self.assertRaises(S10.BalanceInvariantError):
            S10.validate_balance_strategy("BAD_APP", "ENRICHED", cnt, "NONE", w, w, weight_application_count=2)
        with self.assertRaises(S10.BalanceInvariantError):
            S10.validate_balance_strategy("BAD_NORM", "ENRICHED", cnt, "NONE", w, w, normalization_count=2)

    def test_11_label_index_weight_alignment(self):
        cw = C.json_load(S10.S9.RETRAIN_DIR / "class_weights.json")
        spot_w = torch.tensor(cw["spot"]["weights_vector"], dtype=torch.float32)
        sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
        st_w = torch.tensor([0.5, 1.0, 1.5, 2.0, 3.0, 4.0, 0.0], dtype=torch.float32)
        loss_fn = ControlledStateV3Loss(st_w, spot_w, sup_mask)
        self.assertEqual(float(loss_fn.state_weights[C.STATE_MAP["SAVE"]]), 0.0)
        self.assertAlmostEqual(float(loss_fn.state_weights[C.STATE_MAP["TRANSIT"]]), 0.5, places=6)

    def test_12_loss_per_class_recorded(self):
        p = S10.SB2_DIR / "effective_loss_mass_by_epoch.json"
        if p.exists():
            d = C.json_load(p)
            first = next(iter(d.values()))
            self.assertIn("TRANSIT", first)
            self.assertIn("mean_unweighted_loss", first["TRANSIT"])
            self.assertIn("normalized_observed_loss_mass", first["TRANSIT"])

    def test_13_predicted_share_recorded(self):
        p = S10.SB2_DIR / "smoke_results.json"
        if p.exists():
            d = C.json_load(p)
            ep1 = d["variants"]["B4"][0]
            self.assertIn("predicted_shares", ep1)
            self.assertAlmostEqual(sum(ep1["predicted_shares"].values()), 1.0, places=6)

    def test_14_confusion_matrix_complete(self):
        p = S10.SB2_DIR / "confusion_matrices.json"
        if p.exists():
            d = C.json_load(p)
            cm = np.array(next(iter(d.values())))
            self.assertEqual(cm.shape, (7, 7))
            self.assertEqual(int(cm.sum()), 177632)

    def test_15_test_access_count_zero(self):
        st = C.json_load(S10.SB2_DIR / "macrophase_state.json")
        self.assertEqual(int(st.get("test_access_count", 0)), 0)

    def test_16_no_final_onnx_exported(self):
        st = C.json_load(S10.SB2_DIR / "macrophase_state.json")
        self.assertFalse(st.get("final_onnx_exported", False))
        self.assertEqual(list(S10.SB2_DIR.glob("*.onnx")), [])

    def test_17_v2_preserved(self):
        self.assertEqual(C.sha256_file(C.ONNX_V2), C.ONNX_V2_SHA256)
        self.assertEqual(C.sha256_file(C.ONNX_V2_DATA), C.ONNX_V2_DATA_SHA256)

    def test_18_selection_only_among_eligible(self):
        ge_p = S10.SB2_DIR / "gate_evaluation.json"
        sel_p = S10.SB2_DIR / "selected_variant.json"
        if ge_p.exists() and sel_p.exists():
            sel = C.json_load(sel_p)
            ge = C.json_load(ge_p)
            if sel.get("selected"):
                v = sel["variant"]
                self.assertTrue(any(e["eligible"] for e in ge[v]))

    def test_19_stops_if_no_variant_passes(self):
        sel_p = S10.SB2_DIR / "selected_variant.json"
        if sel_p.exists() and not C.json_load(sel_p).get("selected"):
            self.assertEqual(
                C.json_load(sel_p)["verdict"],
                "POSITIONING_STATE_EFFECTIVE_LOSS_MASS_UNRESOLVED",
            )
            self.assertFalse((S10.SB2_DIR / "confirmation_results.json").exists())

    def test_20_stops_after_confirmation_approved(self):
        conf_p = S10.SB2_DIR / "confirmation_results.json"
        if conf_p.exists():
            conf = C.json_load(conf_p)
            st = C.json_load(S10.SB2_DIR / "macrophase_state.json")
            self.assertFalse(st.get("next_step_authorized", True))
            self.assertEqual(int(st.get("test_access_count", 0)), 0)
            self.assertIn(
                conf["verdict"],
                {
                    "POSITIONING_STATE_BALANCE_READY_FOR_THREE_SEEDS",
                    "POSITIONING_STATE_BALANCE_CONFIRMATION_FAILED",
                },
            )

    def test_21_audit_of_2b109_test_edits(self):
        audit = C.json_load(S10.SB2_DIR / "test_edit_audit_2b109.json")
        self.assertEqual(audit["verdict"], "TEST_EDITS_VALID_NO_GATE_WEAKENING")
        self.assertEqual(audit["diff_reconstruction"], "FULL")
        self.assertEqual(audit["weakened_checks"], [])


if __name__ == "__main__":
    unittest.main(verbosity=2)
