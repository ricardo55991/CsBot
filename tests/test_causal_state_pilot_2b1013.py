"""
MARCO 2B.10.13 - 24 testes obrigatorios do piloto CausalPositioningStateV2 + correcoes vinculantes.
"""

from __future__ import annotations

import sys
import unittest
from pathlib import Path
from typing import Dict

import numpy as np
import pyarrow.parquet as pq

REPO = Path(__file__).resolve().parents[1]
TOOLS = REPO / "tools" / "phase3a_training"
sys.path.insert(0, str(TOOLS))

import v3_common_2b108 as C  # noqa: E402
import build_causal_state_pilot_2b1013 as B13  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

OUT = B13.PILOT_OUT_DIR
PQ_PATH = B13.PILOT_DS_DIR / "pilot_causal_state_v2.parquet"


def _sig_row(**kw: float) -> Dict[str, np.ndarray]:
    defaults = {
        "anchor_alive": True,
        "valid_05s_ticks": 8,
        "valid_1s_ticks": 16,
        "spd_cur": 0.0,
        "s_05": 0.0,
        "d_05": 0.0,
        "y_05": 0.0,
        "s_1": 0.0,
        "d_1": 0.0,
        "y_1": 0.0,
        "s_2": 0.0,
        "d_2": 0.0,
        "y_2": 0.0,
        "teammates_near_500": 0,
        "is_bomb_planted": False,
        "has_c4": False,
        "team": 1,
        "role": 0,
        "stage": C.STAGE_MAP["MapControl"],
    }
    defaults.update(kw)
    out: Dict[str, np.ndarray] = {}
    for k, v in defaults.items():
        if k in ("anchor_alive", "is_bomb_planted", "has_c4"):
            out[k] = np.array([bool(v)], dtype=bool)
        elif k in ("valid_05s_ticks", "valid_1s_ticks", "teammates_near_500", "team", "role", "stage"):
            out[k] = np.array([int(v)], dtype=np.int64)
        else:
            out[k] = np.array([float(v)], dtype=np.float32)
    return out


class TestCausalStatePilot2B1013(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.tbl = pq.read_table(PQ_PATH)
        cls.contract = C.json_load(OUT / "causal_state_contract_v2.json")
        cls.th = cls.contract["thresholds"]
        cls.matrix = C.json_load(OUT / "causal_signal_authority_matrix.json")["signals"]
        cls.findings = C.json_load(OUT / "findings.json")

    def test_01_CausalStateNeverUsesFutureFrame(self):
        fut = np.asarray(self.tbl["future_frames_used"].to_pylist(), dtype=np.int64)
        self.assertEqual(fut.shape[0], 27258)
        self.assertEqual(int(fut.sum()), 0)

    def test_02_CausalStateNeverReadsNextTacticalSpot(self):
        src_build = (TOOLS / "build_causal_state_pilot_2b1013.py").read_text(encoding="utf-8")
        # Nenhuma referencia funcional a data.L["spot"] / next_spot na extracao de sinais
        extract_part = src_build.split("def extract_causal_signals")[1].split("def apply_causal_rules")[0]
        self.assertNotIn("next_spot", extract_part.lower())
        self.assertNotIn("next_sector", extract_part.lower())
        self.assertNotIn('L["spot"]', extract_part)

    def test_03_CausalStateInvariantToFutureAlterations(self):
        # Mock de SplitData com frames modificados APOS label_frame (frames futuros corrompidos)
        class _FakeData:
            def __init__(self, frames: np.ndarray, lf: int):
                self.frames = frames
                self.offsets = np.array([0], dtype=np.int64)
                self.nframes = np.array([frames.shape[0]], dtype=np.int64)
                self.label_frame = np.array([lf], dtype=np.int64)
                self.round_start = np.array([0], dtype=np.int64)
                self.slot = np.array([0], dtype=np.int64)
                self.teammate_slots = np.array([[1, 2, 3, 4]], dtype=np.int64)
                self.L = {
                    "team": np.array([1], dtype=np.int64),
                    "role_idx": np.array([0], dtype=np.int64),
                    "stage_idx": np.array([0], dtype=np.int64),
                }

        base_frames = np.zeros((80, 10, 18), dtype=np.float32)
        base_frames[:40, 0, 14] = 1.0  # alive ate frame 39
        base_frames[:40, 0, 3] = 0.8   # vx = 200 u/s
        base_frames[:40, 0, 0] = np.linspace(0.0, 0.2, 40, dtype=np.float32)
        lf = 35
        alt_frames = base_frames.copy()
        alt_frames[lf + 1 :, :, :] = 999.0

        s1, _, max1 = B13.extract_causal_signals(_FakeData(base_frames, lf), np.array([0], dtype=np.int64))
        s2, _, max2 = B13.extract_causal_signals(_FakeData(alt_frames, lf), np.array([0], dtype=np.int64))
        l1, m1, _ = B13.apply_causal_rules(s1, self.th)
        l2, m2, _ = B13.apply_causal_rules(s2, self.th)
        self.assertEqual(int(max1[0]), lf)
        self.assertEqual(int(max2[0]), lf)
        self.assertEqual(int(l1[0]), int(l2[0]))
        self.assertEqual(bool(m1[0]), bool(m2[0]))

    def test_04_MaxSourceFrameLessOrEqualLabelFrame(self):
        smax = np.asarray(self.tbl["source_frame_max"].to_pylist(), dtype=np.int64)
        lf = np.asarray(self.tbl["label_frame"].to_pylist(), dtype=np.int64)
        self.assertTrue(np.all(smax <= lf))

    def test_05_ThresholdSelectionUsesTrainOnly(self):
        sim = C.json_load(OUT / "causal_rule_simulation.json")
        self.assertEqual(sim["threshold_selection_split"], "TRAIN_INTERNAL")
        self.assertFalse(sim["validation_used_for_rule_selection"])
        self.assertEqual(sim["test_access_count"], 0)
        self.assertEqual(self.contract["threshold_selection_split"], "TRAIN_INTERNAL")
        self.assertFalse(self.contract["validation_used_for_rule_selection"])

    def test_06_ZeroRuntimeOnlyLeakage(self):
        for entry in self.matrix:
            if not entry["availability"].startswith("RUNTIME_"):
                self.assertFalse(entry["used_for_target"], f"Leakage em {entry['signal_name']}")
                self.assertFalse(entry["used_for_model_input"], f"Leakage model input em {entry['signal_name']}")

    def test_07_OfflineOnlySignalsMarkedAndAuditOnly(self):
        by_name = {s["signal_name"]: s for s in self.matrix}
        for name in ("CurrentSpotId_and_Distance", "objective_event_present"):
            self.assertEqual(by_name[name]["availability"], "OFFLINE_LABEL_ONLY")
            self.assertFalse(by_name[name]["used_for_target"])
            self.assertIn("AUDIT", by_name[name]["allowed_usage"])

    def test_08_ObjectiveEventWithoutObservableSignalIsAuditOnly(self):
        dist = C.json_load(OUT / "causal_state_distribution.json")
        self.assertEqual(dist["train"]["counts_supervised"]["OBJECTIVE"], 0)
        self.assertEqual(dist["validation"]["counts_supervised"]["OBJECTIVE"], 0)
        by_name = {s["signal_name"]: s for s in self.matrix}
        self.assertIn("OBJECTIVE_LABEL_CAUSAL_BUT_NOT_OBSERVABLE", by_name["objective_event_present"]["allowed_usage"])

    def test_09_UnavailableSignalsRemainMissingCausalSignal(self):
        unavail = C.json_load(OUT / "unavailable_signal_audit.json")
        unav_map = {u["signal_name"]: u for u in unavail if u["availability"] == "UNAVAILABLE"}
        self.assertGreaterEqual(len(unav_map), 3)
        for u in unav_map.values():
            self.assertEqual(u["missing_reason"], "MISSING_CAUSAL_SIGNAL")
            self.assertFalse(u["used_for_target"])

    def test_10_HoldRequiresPositivePastDwell(self):
        # Com apenas 8 ticks (< 16 ticks = 1.0s), mesmo velocidade zero nao vira HOLD -> UNKNOWN
        s_short = _sig_row(valid_1s_ticks=8, s_1=0.0, d_1=0.0, spd_cur=0.0)
        lbl, msk, _ = B13.apply_causal_rules(s_short, self.th)
        self.assertEqual(B13.CAUSAL_STATES[int(lbl[0])], "UNKNOWN")
        self.assertFalse(bool(msk[0]))
        # Com >= 16 ticks e velocidade/deslocamento baixos -> HOLD
        s_ok = _sig_row(valid_1s_ticks=16, s_1=10.0, d_1=15.0, spd_cur=5.0)
        lbl2, msk2, _ = B13.apply_causal_rules(s_ok, self.th)
        self.assertEqual(B13.CAUSAL_STATES[int(lbl2[0])], "HOLD")
        self.assertTrue(bool(msk2[0]))

    def test_11_TransitRequiresPositiveSustainedMotion(self):
        # Movimento abaixo do threshold nao vira TRANSIT
        s_slow = _sig_row(valid_1s_ticks=8, valid_05s_ticks=8, s_05=10.0, d_05=5.0)
        lbl, msk, _ = B13.apply_causal_rules(s_slow, self.th)
        self.assertNotEqual(B13.CAUSAL_STATES[int(lbl[0])], "TRANSIT")
        # Deslocamento sustentado positivo -> TRANSIT
        s_fast = _sig_row(valid_1s_ticks=8, valid_05s_ticks=8, s_05=200.0, d_05=90.0)
        lbl2, msk2, _ = B13.apply_causal_rules(s_fast, self.th)
        self.assertEqual(B13.CAUSAL_STATES[int(lbl2[0])], "TRANSIT")
        self.assertTrue(bool(msk2[0]))

    def test_12_ClearanceSeparatesFromTransitAndHold(self):
        # Velocidade controlada + varredura angular alta -> CLEARANCE (nao TRANSIT nem HOLD)
        s_clr = _sig_row(s_1=80.0, d_1=100.0, spd_cur=80.0, y_1=1.2, s_05=80.0, d_05=30.0)
        lbl, msk, _ = B13.apply_causal_rules(s_clr, self.th)
        self.assertEqual(B13.CAUSAL_STATES[int(lbl[0])], "CLEARANCE")
        self.assertTrue(bool(msk[0]))

    def test_13_StagingPrecedesTransitAndClearance(self):
        # Condicoes simultaneas de STAGING, CLEARANCE e TRANSIT -> STAGING vence pela precedencia
        s_both = _sig_row(
            teammates_near_500=2,
            is_bomb_planted=False,
            s_1=90.0,
            d_1=100.0,
            spd_cur=90.0,
            y_1=1.2,
            s_05=150.0,
            d_05=60.0,
        )
        lbl, msk, _ = B13.apply_causal_rules(s_both, self.th)
        self.assertEqual(B13.CAUSAL_STATES[int(lbl[0])], "STAGING")
        self.assertTrue(bool(msk[0]))

    def test_14_RetakeRequiresPlantedAndCtContext(self):
        s_ct = _sig_row(is_bomb_planted=True, team=0, stage=C.STAGE_MAP["Retake"])
        lbl, msk, _ = B13.apply_causal_rules(s_ct, self.th)
        self.assertEqual(B13.CAUSAL_STATES[int(lbl[0])], "RETAKE")
        self.assertTrue(bool(msk[0]))
        # T side nao recebe RETAKE mesmo com bomba plantada
        s_t = _sig_row(is_bomb_planted=True, team=1, stage=C.STAGE_MAP["Retake"])
        lbl_t, _, _ = B13.apply_causal_rules(s_t, self.th)
        self.assertNotEqual(B13.CAUSAL_STATES[int(lbl_t[0])], "RETAKE")

    def test_15_PrecedenceTableDeterministic(self):
        prec = self.contract["precedence"]
        self.assertEqual(prec, ["OBJECTIVE", "RETAKE", "SAVE", "HOLD", "STAGING", "CLEARANCE", "TRANSIT", "UNKNOWN"])
        s = _sig_row(s_1=80.0, d_1=100.0, spd_cur=80.0, y_1=1.2)
        l1, m1, r1 = B13.apply_causal_rules(s, self.th)
        l2, m2, r2 = B13.apply_causal_rules(s, self.th)
        self.assertEqual(int(l1[0]), int(l2[0]))
        self.assertEqual(bool(m1[0]), bool(m2[0]))
        self.assertEqual(r1[0], r2[0])

    def test_16_UnknownMaskedFromSupervisedLoss(self):
        lbls = np.asarray(self.tbl["CausalStateLabel"].to_pylist())
        msks = np.asarray(self.tbl["CausalStateLossMask"].to_pylist(), dtype=bool)
        unk = lbls == "UNKNOWN"
        self.assertTrue(np.any(unk))
        self.assertFalse(bool(np.any(msks[unk])))
        self.assertTrue(bool(np.all(msks[~unk])))

    def test_17_ZeroSupportClassRemainsNA(self):
        smoke = C.json_load(OUT / "smoke_training_metrics.json")
        pc = smoke["best_epoch"]["val_metrics"]["per_class"]
        for rare in ("OBJECTIVE", "RETAKE", "SAVE"):
            self.assertEqual(pc[rare]["support"], 0)
            self.assertEqual(pc[rare]["status"], "N/A")
            self.assertIsNone(pc[rare]["precision"])
            self.assertIsNone(pc[rare]["recall"])
            self.assertIsNone(pc[rare]["f1"])

    def test_18_SmokeTrainingReadsPilotSplitOnly(self):
        smoke = C.json_load(OUT / "smoke_training_metrics.json")
        self.assertEqual(smoke["train_split"], "PILOT_10_DEMOS_MASKED_ONLY")
        self.assertEqual(smoke["validation_split"], "PILOT_3_DEMOS_MASKED_ONLY")
        man = C.json_load(OUT / "causal_state_pilot_manifest.json")
        self.assertEqual(man["train_rows"], 25597)
        self.assertEqual(man["validation_rows"], 1661)

    def test_19_SmokeTrainingNoTestSplitAccess(self):
        self.assertEqual(self.findings["test_access_count"], 0)
        smoke = C.json_load(OUT / "smoke_training_metrics.json")
        self.assertEqual(smoke["test_access_count"], 0)
        self.assertNotIn("test", set(self.tbl["split"].to_pylist()))

    def test_20_PreviousPilotArtifactsPreserved(self):
        spot_dir = C.REPO / "datasets" / "mirage_v2" / "positioning_v2_spot_target_v2" / "pilot"
        prot = C.json_load(OUT / "protected_hashes.json")
        for fname, info in prot["spot_target_v2_pilot"].items():
            p = spot_dir / fname
            self.assertTrue(p.exists())
            self.assertEqual(C.sha256_file(p), info["sha256"])

    def test_21_OnnxV2UntouchedAndV2NotModified(self):
        prot = C.json_load(OUT / "protected_hashes.json")
        onnx_p = C.REPO / prot["v2_onnx"]["path"]
        self.assertEqual(C.sha256_file(onnx_p), prot["v2_onnx"]["sha256"])
        self.assertFalse(self.findings["final_onnx_exported"])
        self.assertFalse(self.findings["V2_modified"])

    def test_22_NoNeuralAuthorityGranted(self):
        prot = C.json_load(OUT / "protected_hashes.json")
        cat_p = C.REPO / prot["catalog"]["path"]
        cat = C.json_load(cat_p)
        self.assertEqual(C.sha256_file(cat_p), prot["catalog"]["sha256"])
        self.assertIsNotNone(cat)

    def test_23_NoFull444DemoMaterialization(self):
        parquets = [p.name for p in B13.PILOT_DS_DIR.glob("*.parquet")]
        self.assertEqual(parquets, ["pilot_causal_state_v2.parquet"])
        self.assertFalse(self.findings["final_onnx_exported"])

    def test_24_PreviousFailedTrainingAttemptIsPreserved(self):
        self.assertTrue((C.RUN_DIR.parent / "state_balance_v1" / "failed_training_attempt_manifest.json").exists())
        self.assertTrue((C.RUN_DIR.parent / "state_observability_v1" / "state_label_provenance.json").exists())
        self.assertTrue((C.RUN_DIR.parent / "state_diagnostics_v2" / "root_cause_ranking.json").exists())
        self.assertTrue((C.RUN_DIR.parent / "state_balance_v2" / "gate_evaluation.json").exists())


if __name__ == "__main__":
    unittest.main()
