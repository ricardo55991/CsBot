"""Testes unitarios e de integridade do Training/Evaluation Binding Gate (2B.10.21B)."""

from __future__ import annotations

import copy
import tempfile
import unittest
from pathlib import Path

import numpy as np
import torch

from tools.tr_v3_1_retrain import (
    BINDING_GATE_ARTIFACT_FILENAMES,
    REPO_ARTIFACT_DIR,
    json_load,
    write_json_atomic,
)
from tools.tr_v3_1_retrain.binding_gate_probe import (
    assert_binding_gate_ready,
    compute_binding_gate_identities,
    verify_gate_a_masked_ce_equivalence,
)
from tools.tr_v3_1_retrain.train_and_ablate import (
    TrSpecializedLoss,
    ValidationMetricsCache,
    build_tr_model,
    compute_model_parameter_checksum,
    get_training_device,
)


class TestTrBindingGate2B1021B(unittest.TestCase):
    """Garante Gates A–D e integridade dos 13 artefatos JSON do Binding Gate."""

    def test_01_GateAMaskedCe10CasesExactOnCpuAndDirectml(self) -> None:
        dml, _ = get_training_device()
        res = verify_gate_a_masked_ce_equivalence(dml)
        self.assertTrue(res["all_passed"], f"Gate A failures: {res}")
        for name in (
            "all_active",
            "partial_active",
            "one_active",
            "zero_active",
            "first_row_active",
            "first_row_inactive",
            "class_weight",
            "sample_weight",
            "label_smoothing",
            "candidate_mask",
        ):
            c = res["cases"][name]
            self.assertTrue(c["passed"], f"Gate A case {name} failed: {c}")
            self.assertLessEqual(c["cpu_fp32_loss_diff"], 1e-7)
            self.assertLessEqual(c["cpu_fp32_grad_diff"], 1e-7)
            self.assertLessEqual(c["dml_vs_cpu_loss_diff"], 1e-5)
            self.assertLessEqual(c["dml_vs_cpu_grad_max_diff"], 1e-4)
            self.assertEqual(c["inactive_row_grad_max"], 0.0)
            self.assertTrue(c["graph_connected"])
            self.assertTrue(c["finite"])

    def test_02_GateBNegativeEnforcerRejectsMissingWrongVerdictOrStaleSha(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            tdir = Path(tmp)
            # 1. Ausente
            with self.assertRaises(RuntimeError) as ctx1:
                assert_binding_gate_ready(art_dir=tdir)
            self.assertIn("TRAINING_BINDING_GATE_STALE_OR_MISSING", str(ctx1.exception))

            # 2. Veredito nao aprovado
            ident = compute_binding_gate_identities(art_dir=tdir)
            write_json_atomic(
                tdir / "training_resume_decision.json",
                {"verdict": "TRAINING_PREDICTION_COLLAPSE", "resume_allowed": False, "identities": ident},
            )
            with self.assertRaises(RuntimeError) as ctx2:
                assert_binding_gate_ready(art_dir=tdir)
            self.assertIn("TRAINING_BINDING_GATE_STALE_OR_MISSING", str(ctx2.exception))

            # 3. code_sha256 divergente
            stale_ident = dict(ident)
            stale_ident["code_sha256"] = "0" * 64
            write_json_atomic(
                tdir / "training_resume_decision.json",
                {"verdict": "TRAINING_PROBE_PASSED_AND_PIPELINE_RESUMED", "resume_allowed": True, "identities": stale_ident},
            )
            with self.assertRaises(RuntimeError) as ctx3:
                assert_binding_gate_ready(art_dir=tdir)
            self.assertIn("TRAINING_BINDING_GATE_STALE_OR_MISSING", str(ctx3.exception))

    def test_03_TrSpecializedLossZeroActiveHeadsRemainConnectedWithoutNaN(self) -> None:
        dml, _ = get_training_device()
        m = build_tr_model(42028).to(dml)
        lf = TrSpecializedLoss(
            state_weights=torch.ones(7, device=dml),
            spot_weights=torch.ones(53, device=dml),
            sector_weights=torch.ones(5, device=dml),
            supervised_spot_mask=torch.ones(53, device=dml),
            use_weighted_spot=True,
            use_weighted_sector=True,
            mask_spot_ce_with_candidate=True,
        )
        b = 8
        x = torch.randn(b, 32, 18, device=dml)
        tm = torch.randn(b, 32, 4, 18, device=dml)
        tmask = torch.ones(b, 32, device=dml)
        tmmask = torch.ones(b, 32, 4, device=dml)
        cand = torch.ones(b, 53, device=dml)
        ti = torch.ones(b, dtype=torch.long, device=dml)
        ri = torch.zeros(b, dtype=torch.long, device=dml)
        si = torch.zeros(b, dtype=torch.long, device=dml)
        out = m(x, tm, tmask, tmmask, cand, ti, ri, si)
        tgt = {
            "positioning_state": torch.ones(b, dtype=torch.long, device=dml),
            "sector_transition_occurs": torch.zeros(b, dtype=torch.long, device=dml),
            "next_sector": torch.zeros(b, dtype=torch.long, device=dml),
            "next_sector_loss_mask": torch.zeros(b, dtype=torch.float32, device=dml),
            "candidate_spot_idx": torch.zeros(b, dtype=torch.long, device=dml),
            "spot_loss_mask": torch.zeros(b, dtype=torch.float32, device=dml),
            "transition": torch.zeros(b, dtype=torch.long, device=dml),
            "exit_trigger": torch.zeros(b, dtype=torch.long, device=dml),
        }
        ls = lf(out, tgt, cand)
        self.assertEqual(ls["active_sector_samples"], 0)
        self.assertEqual(ls["active_spot_samples"], 0)
        self.assertTrue(ls["loss_next_sector"].requires_grad)
        self.assertTrue(ls["loss_spot"].requires_grad)
        self.assertTrue(torch.isfinite(ls["loss_total"]).detach().cpu().item())
        ls["loss_total"].backward()
        sp_gn = sum(float(p.grad.detach().cpu().abs().sum().item()) for p in m.head_spot.parameters() if p.grad is not None)
        sec_gn = sum(float(p.grad.detach().cpu().abs().sum().item()) for p in m.head_next_sector.parameters() if p.grad is not None)
        self.assertEqual(sp_gn, 0.0)
        self.assertEqual(sec_gn, 0.0)

    def test_04_ValidationMetricsCacheRequiresFull9FieldIdentity(self) -> None:
        base_id = {
            "candidate_id": "C4",
            "candidate_config_hash": "a" * 64,
            "epoch": 1,
            "seed": 42028,
            "checkpoint_sha256": "b" * 64,
            "split": "validation",
            "dataset_manifest_sha256": "c" * 64,
            "mask_contract_sha256": "d" * 64,
            "evaluation_code_sha256": "e" * 64,
        }
        with tempfile.TemporaryDirectory() as tmp:
            cache = ValidationMetricsCache(Path(tmp))
            cache.put(base_id, {"spot_top1": 0.25})
            _, hit = cache.get(dict(base_id))
            self.assertIsNotNone(hit)
            for field in ValidationMetricsCache.REQUIRED_FIELDS:
                mutated = copy.deepcopy(base_id)
                mutated[field] = 999 if isinstance(base_id[field], int) else f"changed_{base_id[field]}"
                _, miss = cache.get(mutated)
                self.assertIsNone(miss, f"Cache falsely hit when only {field} changed")

    def test_05_StrictCheckpointReloadAndMutationSensitivity(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp) / "ckpt.pt"
            m1 = build_tr_model(42028)
            chk1 = compute_model_parameter_checksum(m1)
            torch.save({"model_state_dict": m1.state_dict()}, p)
            m2 = build_tr_model(99999)
            self.assertNotEqual(chk1, compute_model_parameter_checksum(m2))
            incompat = m2.load_state_dict(torch.load(p, map_location="cpu", weights_only=True)["model_state_dict"], strict=True)
            self.assertEqual(incompat.missing_keys, [])
            self.assertEqual(incompat.unexpected_keys, [])
            self.assertEqual(chk1, compute_model_parameter_checksum(m2))

    def test_06_All13BindingGateArtifactsExistWithZeroUnknown(self) -> None:
        for fn in BINDING_GATE_ARTIFACT_FILENAMES:
            fp = REPO_ARTIFACT_DIR / fn
            self.assertTrue(fp.exists(), f"Missing Binding Gate artifact: {fn}")
            self.assertGreater(fp.stat().st_size, 0)
        probe = json_load(REPO_ARTIFACT_DIR / "training_binding_probe.json")
        self.assertEqual(probe["unknown_count"], 0)
        self.assertEqual(probe["test_eval_count"], 0)
        self.assertFalse(probe["previous_runs_valid"])
        self.assertTrue(probe["all_gates_passed"])
        ident = assert_binding_gate_ready(art_dir=REPO_ARTIFACT_DIR)
        self.assertEqual(ident["probe_version"], "2b1021b_binding_gate_v1")

    def test_07_InvalidationExcludesPriorC0ToC6FromSelection(self) -> None:
        inv = json_load(REPO_ARTIFACT_DIR / "ablation_invalidation.json")
        self.assertEqual(inv["invalidation_verdict"], "INVALIDATED_DIRECTML_MASKED_CE_BACKWARD_DEFECT")
        self.assertEqual(inv["updated_best_pro_share"], "UNRESOLVED_PENDING_BINDING_PROBE")
        self.assertTrue(inv["preserved_only_as_diagnostic_evidence"])
        names = {r["candidate_name"] for r in inv["invalidated_runs"]}
        self.assertIn("C0_baseline_internal_tr", names)
        self.assertIn("C5_weighted_sector_loss", names)
        self.assertIn("C6_tr_candidate_mask_spot_ce", names)

    def test_08_FixedBatchOverfitAndIndexAuditPassStrictCriteria(self) -> None:
        ovf = json_load(REPO_ARTIFACT_DIR / "fixed_batch_overfit.json")
        idx = json_load(REPO_ARTIFACT_DIR / "label_mask_index_audit.json")
        self.assertTrue(ovf["passed"])
        self.assertGreaterEqual(ovf["final_spot_top1"], 0.80)
        self.assertGreaterEqual(ovf["unique_predicted_classes_final"], 4)
        self.assertTrue(ovf["batch_composition"]["has_pro_sample"])
        self.assertTrue(ovf["batch_composition"]["has_internal_sample"])
        self.assertEqual(idx["violations"], 0)
        self.assertEqual(idx["verdict"], "PASS")

    def test_09_BindingGateArtifactsContainNoRawDDrivePaths(self) -> None:
        for fn in BINDING_GATE_ARTIFACT_FILENAMES:
            txt = (REPO_ARTIFACT_DIR / fn).read_text(encoding="utf-8")
            self.assertNotIn("D:\\", txt, f"Found literal D:\\ in {fn}")
            self.assertNotIn("D:/", txt, f"Found literal D:/ in {fn}")


if __name__ == "__main__":
    unittest.main()
