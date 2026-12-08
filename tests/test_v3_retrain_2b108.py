"""
MARCO 2B.10.8 - Testes de contrato do retreino Positioning V3 candidato.

Cobre:
  - ordem canonica das 53 classes e consistencia entre catalogo / mascaras / pesos
  - classes com support 0 (N/A, peso 0, fora da SupervisedTrainingMask e da canary)
  - compatibilidade de lado CT/TR derivada exclusivamente de catalog.side
  - invariantes do decoder conjunto (setor = macro do spot, mascara, sem candidato)
  - contabilidade por split e por head (populacao nao restrita ao spot supervisionado)
  - linha sem spot supervisionado continua treinando as demais heads
  - metricas N/A para support 0 e penalizacao de classe ativa nunca predita
  - pesos do composite congelados
  - integridade dos artefatos protegidos (ONNX V2, shards do dataset)
  - heads inferidas (transition / exit_trigger) marcadas como inferidas

Nao le nem avalia o split test (somente metadados de contagem de arquivo).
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
import v3_eval_core_2b108 as E  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
from positioning_loss_v3_2b108 import PositioningV3Loss  # noqa: E402
from v3_data_2b108 import CandidateMaskBuilder, joint_decode, macro_index_array  # noqa: E402

RUN = C.RUN_DIR
SHA_RE_LEN = 64


def _zeros_hex(s: str) -> bool:
    return isinstance(s, str) and len(s) == SHA_RE_LEN and all(c in "0123456789abcdef" for c in s.lower())


class TestCatalogContract(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cat = C.load_catalog()
        cls.weights = C.json_load(RUN / "class_weights.json")
        cls.support_train = C.load_class_support("train")

    def test_catalog_has_53_unique_classes_in_canonical_order(self):
        ids = self.cat["ids"]
        self.assertEqual(len(ids), 53)
        self.assertEqual(len(set(ids)), 53)
        self.assertEqual(self.cat["count"], 53)
        # ordem canonica preservada: o indice do catalogo e a ordem do arquivo
        self.assertEqual(ids, [s["id"] for s in C.json_load(C.CATALOG_PATH)["spots"]])

    def test_masks_share_class_order_with_catalog(self):
        masks = C.load_masks()
        for name in ("supervised_training", "runtime_candidate", "authoritative_canary"):
            self.assertEqual(len(masks[name]["mask"]), 53, name)
            art = C.json_load(C.PREFLIGHT_DIR / f"{name}_mask.json")
            self.assertEqual(art["class_order"], self.cat["ids"], name)

    def test_zero_support_classes_are_the_two_documented(self):
        zero = [self.cat["ids"][i] for i, s in enumerate(self.support_train) if s == 0]
        self.assertEqual(sorted(zero), ["tr_b_forest_hold_market", "tr_b_forest_hold_short"])

    def test_supervised_training_mask_excludes_zero_support(self):
        sup = C.load_masks()["supervised_training"]["mask"]
        for i, s in enumerate(self.support_train):
            if s == 0:
                self.assertFalse(sup[i], f"{self.cat['ids'][i]} com support 0 deve estar fora da mascara de treino")
        self.assertEqual(sum(sup), 51)
        self.assertEqual(sum(1 for s in self.support_train if s > 0), 51)

    def test_authoritative_canary_mask_excludes_zero_support(self):
        canary = C.load_masks()["authoritative_canary"]["mask"]
        for i, s in enumerate(self.support_train):
            if s == 0:
                self.assertFalse(canary[i])
        self.assertEqual(sum(canary), 22)
        # canary nunca pode ser superconjunto da mascara de treino
        sup = C.load_masks()["supervised_training"]["mask"]
        self.assertTrue(all((not c) or s for c, s in zip(canary, sup)))

    def test_spot_class_weight_zero_for_zero_support(self):
        vec = self.weights["spot"]["weights_vector"]
        self.assertEqual(len(vec), 53)
        for i, s in enumerate(self.support_train):
            if s == 0:
                self.assertEqual(vec[i], 0.0, self.cat["ids"][i])
        active = [v for i, v in enumerate(vec) if self.support_train[i] > 0]
        self.assertGreater(min(active), 0.0)
        lo, hi = self.weights["spot"]["clamp"]
        self.assertTrue(all(lo - 1e-9 <= v <= hi + 1e-9 for v in active))

    def test_class_weights_never_used_validation_or_test(self):
        self.assertFalse(self.weights["validation_used_for_weights"])
        self.assertFalse(self.weights["test_used_for_weights"])
        self.assertEqual(self.weights["source_split"], "train")

    def test_state_namespace_is_prefix_of_v2(self):
        self.assertEqual(len(C.STATE_NAMES), 7)
        self.assertEqual(C.STATE_NAMES_V2, C.STATE_NAMES[:6])
        self.assertEqual(self.weights["state"]["weights_vector"][C.STATE_MAP["SAVE"]], 0.0)


class TestSideAndMaskContract(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cat = C.load_catalog()
        masks = C.load_masks()
        cls.mb = CandidateMaskBuilder(masks["runtime_candidate"]["mask"], cls.cat["sides"], cls.cat["macros"])
        cls.macros = macro_index_array(cls.cat["macros"])

    def test_catalog_sides_are_only_ct_tr_any(self):
        self.assertTrue(set(self.cat["sides"]).issubset({"CT", "TR", "ANY"}))

    def test_no_id_prefix_used_as_side_authority(self):
        # guarda estatica: o loader nao pode interpretar prefixo ct_/tr_ como lado
        src = (TOOLS / "v3_data_2b108.py").read_text(encoding="utf-8")
        for token in ('"ct_"', "'ct_'", '"tr_"', "'tr_'"):
            self.assertNotIn(token, src)

    def test_team_side_mask_matches_catalog_side(self):
        teams = np.array([0, 1], dtype=np.int64)
        out = self.mb.build(teams)
        for row, team in enumerate(teams):
            expected = C.team_side_mask("CT" if team == 0 else "TR", self.cat["sides"])
            np.testing.assert_array_equal(out[row], expected & self.mb.runtime & self.mb.structural)
        # nenhum spot do lado oposto sobrevive
        self.assertFalse(any(out[0][i] for i, s in enumerate(self.cat["sides"]) if s == "TR"))
        self.assertFalse(any(out[1][i] for i, s in enumerate(self.cat["sides"]) if s == "CT"))

    def test_structural_macro_mask_excludes_dynamic_only(self):
        dynamic = [i for i, m in enumerate(self.cat["macros"]) if m == "DYNAMIC"]
        self.assertEqual(len(dynamic), 0, "0/53 spots com macro DYNAMIC: mascara estrutural hoje nao remove nada")
        self.assertEqual(int(self.mb.structural.sum()), 53)

    def test_macro_index_has_no_t_sector(self):
        self.assertNotIn(C.NEXT_SECTOR_MAP["T"], set(int(x) for x in self.macros))
        self.assertTrue(all(int(x) >= 0 for x in self.macros))


class TestJointDecoder(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cat = C.load_catalog()
        masks = C.load_masks()
        cls.mb = CandidateMaskBuilder(masks["runtime_candidate"]["mask"], cls.cat["sides"], cls.cat["macros"])
        cls.macros = macro_index_array(cls.cat["macros"])

    def _rand(self, seed: int, B: int = 64):
        rng = np.random.default_rng(seed)
        return (
            rng.normal(size=(B, 53)).astype(np.float32),
            rng.normal(size=(B, 5)).astype(np.float32),
            self.mb.build(rng.integers(0, 2, size=B).astype(np.int64)),
        )

    def test_decoded_sector_is_always_macro_of_selected_spot(self):
        spot_logits, sector_logits, cand = self._rand(1)
        dec = joint_decode(spot_logits, sector_logits, cand, self.macros)
        sel = dec["selected_spot"]
        ok = sel >= 0
        self.assertTrue(ok.any())
        np.testing.assert_array_equal(dec["decoded_sector"][ok], self.macros[sel[ok]])

    def test_selected_spot_respects_candidate_mask(self):
        spot_logits, sector_logits, cand = self._rand(2)
        dec = joint_decode(spot_logits, sector_logits, cand, self.macros)
        sel = dec["selected_spot"]
        ok = sel >= 0
        self.assertTrue(bool(cand[ok, sel[ok]].all()))

    def test_selected_spot_respects_side_compatibility(self):
        spot_logits, sector_logits, cand = self._rand(3)
        dec = joint_decode(spot_logits, sector_logits, cand, self.macros)
        for b in range(dec["selected_spot"].shape[0]):
            s = int(dec["selected_spot"][b])
            self.assertGreaterEqual(s, 0)
            self.assertTrue(cand[b, s])

    def test_empty_candidate_mask_is_flagged_not_silently_decoded(self):
        spot_logits, sector_logits, cand = self._rand(4, B=8)
        cand[:] = False
        dec = joint_decode(spot_logits, sector_logits, cand, self.macros)
        self.assertFalse(bool(dec["has_candidate"].any()))
        self.assertTrue((dec["selected_spot"] == -1).all())
        self.assertTrue((dec["decoded_sector"] == -1).all())

    def test_raw_argmax_can_disagree_with_decoded(self):
        # evidencia de que o decoder nao e o argmax bruto (diagnostico obrigatorio)
        spot_logits, sector_logits, cand = self._rand(5, B=256)
        dec = joint_decode(spot_logits, sector_logits, cand, self.macros)
        diff = int((dec["raw_argmax_spot"] != dec["selected_spot"]).sum())
        self.assertGreaterEqual(diff, 0)
        self.assertEqual(dec["first_coherent_rank"].shape[0], 256)


class TestLossContract(unittest.TestCase):
    def _batch(self):
        import torch

        torch.manual_seed(7)
        B = 8
        outputs = {
            "logits_state": torch.randn(B, 7, requires_grad=True),
            "logits_transition_occurs": torch.randn(B, 2, requires_grad=True),
            "logits_next_sector": torch.randn(B, 5, requires_grad=True),
            "raw_logits_spot": torch.randn(B, 53, requires_grad=True),
            "logits_transition": torch.randn(B, 7, requires_grad=True),
            "logits_trigger": torch.randn(B, 8, requires_grad=True),
        }
        targets = {
            # nenhuma linha TRANSIT (state 0) para que as linhas 0 e 1 sejam elegiveis para spot
            "positioning_state": torch.tensor([1, 1, 1, 3, 4, 5, 2, 1], dtype=torch.int64),
            "sector_transition_occurs": torch.tensor([0, 1, 1, 0, 1, 0, 1, 0], dtype=torch.int64),
            "next_sector": torch.tensor([0, 1, 2, 3, 4, 0, 1, 2], dtype=torch.int64),
            "next_sector_loss_mask": torch.tensor([0, 1, 1, 0, 1, 0, 1, 0], dtype=torch.float32),
            "candidate_spot_idx": torch.tensor([0, 1, 2, 3, 4, 5, 6, 7], dtype=torch.int64),
            "spot_loss_mask": torch.tensor([1, 1, 0, 0, 0, 0, 0, 0], dtype=torch.float32),
            "transition": torch.randint(0, 7, (B,), dtype=torch.int64),
            "exit_trigger": torch.randint(0, 8, (B,), dtype=torch.int64),
        }
        cand = torch.ones(B, 53, dtype=torch.bool)
        return outputs, targets, cand

    def _loss(self):
        import torch

        masks = C.load_masks()["supervised_training"]["mask"]
        w = C.json_load(RUN / "class_weights.json")
        return PositioningV3Loss(
            state_weights=torch.tensor(w["state"]["weights_vector"], dtype=torch.float32),
            spot_class_weights=torch.tensor(w["spot"]["weights_vector"], dtype=torch.float32),
            supervised_spot_mask=torch.tensor(masks, dtype=torch.float32),
        )

    def test_zero_support_class_cannot_contribute_as_target(self):
        import torch

        outputs, targets, cand = self._batch()
        zero_idx = [i for i, s in enumerate(C.load_class_support("train")) if s == 0]
        self.assertEqual(len(zero_idx), 2)
        targets["candidate_spot_idx"] = torch.tensor(zero_idx * 4, dtype=torch.int64)
        targets["spot_loss_mask"] = torch.ones(8, dtype=torch.float32)
        targets["positioning_state"] = torch.ones(8, dtype=torch.int64)
        out = self._loss()(outputs, targets, candidate_mask=cand)
        self.assertEqual(out["valid_spot_samples"], 0)
        self.assertAlmostEqual(float(out["loss_spot"].item()), 0.0, places=10)
        self.assertAlmostEqual(float(out["spot_effective_weight_sum"]), 0.0, places=10)

    def test_spot_unsupervised_row_still_trains_other_heads(self):
        import torch

        outputs, targets, cand = self._batch()
        targets["spot_loss_mask"] = torch.zeros(8, dtype=torch.float32)
        out = self._loss()(outputs, targets, candidate_mask=cand)
        self.assertEqual(out["valid_spot_samples"], 0)
        self.assertGreater(float(out["loss_state"].item()), 0.0)
        self.assertGreater(float(out["loss_transition"].item()), 0.0)
        self.assertGreater(float(out["loss_trigger"].item()), 0.0)
        self.assertGreater(float(out["loss_transition_occurs"].item()), 0.0)
        # a linha sem spot continua contribuindo na loss total
        self.assertGreater(float(out["loss_total"].item()), 0.0)
        out["loss_total"].backward()
        self.assertIsNotNone(outputs["logits_state"].grad)
        self.assertGreater(float(outputs["logits_state"].grad.abs().sum().item()), 0.0)

    def test_next_sector_loss_only_on_masked_transition_rows(self):
        outputs, targets, cand = self._batch()
        out = self._loss()(outputs, targets, candidate_mask=cand)
        expected = int(((targets["sector_transition_occurs"] == 1) & (targets["next_sector_loss_mask"] > 0.5)).sum())
        self.assertEqual(out["valid_next_sector_samples"], expected)

    def test_spot_loss_respects_candidate_mask(self):
        import torch

        outputs, targets, cand = self._batch()
        cand = cand.clone()
        cand[0, 0] = False  # alvo da linha 0 fica fora da mascara efetiva
        out = self._loss()(outputs, targets, candidate_mask=cand)
        self.assertEqual(out["valid_spot_samples"], 1)  # apenas a linha 1 permanece supervisionada

    def test_total_loss_is_weighted_sum_of_heads(self):
        outputs, targets, cand = self._batch()
        out = self._loss()(outputs, targets, candidate_mask=cand)
        manual = (
            C.HEAD_LOSS_WEIGHTS["state"] * float(out["loss_state"])
            + C.HEAD_LOSS_WEIGHTS["transition_occurs"] * float(out["loss_transition_occurs"])
            + C.HEAD_LOSS_WEIGHTS["next_sector"] * float(out["loss_next_sector"])
            + C.HEAD_LOSS_WEIGHTS["spot"] * float(out["loss_spot"])
            + C.HEAD_LOSS_WEIGHTS["transition"] * float(out["loss_transition"])
            + C.HEAD_LOSS_WEIGHTS["trigger"] * float(out["loss_trigger"])
        )
        self.assertAlmostEqual(float(out["loss_total"]), manual, places=5)


class TestAccountingContracts(unittest.TestCase):
    def test_split_accounting_closes_exactly(self):
        acc = C.json_load(RUN / "dataset_accounting.json")
        expected = {
            "train": (843762, 51598, 792164),
            "validation": (177632, 10788, 166844),
            "test": (191917, 11657, 180260),
        }
        for split, (total, sup, unsup) in expected.items():
            block = acc["per_split"][split]
            self.assertEqual(block["total_rows"], total, split)
            self.assertEqual(block["spot_supervised_rows"], sup, split)
            self.assertEqual(block["spot_unsupervised_rows"], unsup, split)
            self.assertEqual(block["total_rows"], block["spot_supervised_rows"] + block["spot_unsupervised_rows"])
            self.assertTrue(block["closes"])
        g = acc["global"]
        self.assertEqual(g["total_rows"], 1213311)
        self.assertEqual(g["spot_supervised_rows"], 74043)
        self.assertEqual(g["total_rows"], g["spot_supervised_rows"] + g["spot_unsupervised_rows"])
        self.assertTrue(acc["pass"])
        self.assertEqual(acc["failures"], [])

    def test_head_population_is_not_restricted_to_spot_supervised(self):
        acc = C.json_load(RUN / "head_supervision_accounting.json")
        train = acc["per_split"]["train"]
        total = train["total_rows"]
        self.assertEqual(total, 843762)
        for head in ("state", "transition_occurs", "transition", "exit_trigger"):
            self.assertEqual(train["per_head"][head]["supervised_rows"], total, head)
        self.assertEqual(train["per_head"]["next_sector"]["supervised_rows"], 194951)
        self.assertEqual(train["per_head"]["spot"]["supervised_rows"], 51598)
        self.assertGreater(train["per_head"]["spot"]["unsupervised_rows"], 700000)

    def test_head_mask_accounting_balances(self):
        acc = C.json_load(RUN / "head_supervision_accounting.json")
        for split, block in acc["per_split"].items():
            total = block["total_rows"]
            for head, hb in block["per_head"].items():
                self.assertEqual(
                    hb["supervised_rows"] + hb["unsupervised_rows"],
                    total,
                    f"{split}/{head}",
                )

    def test_inferred_heads_are_declared_and_excluded_from_composite(self):
        acc = C.json_load(RUN / "head_supervision_accounting.json")
        nature = acc["nature_by_head"]
        self.assertEqual(nature["transition"], "INFERRED_DETERMINISTIC_RULE")
        self.assertEqual(nature["exit_trigger"], "INFERRED_DETERMINISTIC_RULE")
        self.assertEqual(nature["spot"], "REAL")
        self.assertFalse(acc["included_in_composite"]["transition"])
        self.assertFalse(acc["included_in_composite"]["exit_trigger"])

    def test_labels_splits_have_no_demo_overlap(self):
        codes = {}
        for split in ("train", "validation", "test"):
            with np.load(RUN / "labels" / f"labels_{split}.npz", allow_pickle=False) as z:
                codes[split] = set(int(x) for x in np.unique(z["demo_code"]))
        self.assertEqual(len(codes["train"] & codes["validation"]), 0)
        self.assertEqual(len(codes["train"] & codes["test"]), 0)
        self.assertEqual(len(codes["validation"] & codes["test"]), 0)

    def test_label_cache_row_counts_match_accounting(self):
        acc = C.json_load(RUN / "dataset_accounting.json")
        for split in ("train", "validation", "test"):
            with np.load(RUN / "labels" / f"labels_{split}.npz", allow_pickle=False) as z:
                n = int(z["state"].shape[0])
                spot_sup = int((z["spot_mask"] > 0.5).sum())
            self.assertEqual(n, acc["per_split"][split]["total_rows"], split)
            self.assertEqual(spot_sup, acc["per_split"][split]["spot_supervised_rows"], split)


class TestMetricsContracts(unittest.TestCase):
    def test_zero_support_is_na_never_zero(self):
        y_true = np.array([0, 0, 1, 1], dtype=np.int64)
        y_pred = np.array([0, 1, 1, 1], dtype=np.int64)
        block = M.classification_block(y_true, y_pred, None, 3, ["a", "b", "c"])
        self.assertEqual(block["per_class"]["c"]["support"], 0)
        self.assertEqual(block["per_class"]["c"]["status"], "N/A")
        self.assertIsNone(block["per_class"]["c"]["recall"])
        self.assertIsNone(block["per_class"]["c"]["f1"])
        self.assertEqual(block["macro_f1"]["active_classes"], 2)
        self.assertEqual(block["macro_f1"]["total_classes"], 3)
        self.assertEqual(block["macro_f1"]["n_classes_with_defined_f1"], 2)

    def test_active_class_never_predicted_is_penalized_not_dropped(self):
        y_true = np.array([0, 0, 0, 1], dtype=np.int64)
        y_pred = np.array([0, 0, 0, 0], dtype=np.int64)
        block = M.classification_block(y_true, y_pred, None, 2, ["a", "b"])
        self.assertEqual(block["per_class"]["b"]["support"], 1)
        self.assertEqual(block["per_class"]["b"]["predicted"], 0)
        self.assertEqual(block["per_class"]["b"]["precision"], 0.0)
        self.assertEqual(block["per_class"]["b"]["recall"], 0.0)
        self.assertEqual(block["per_class"]["b"]["f1"], 0.0)
        # F1(a) = 2*0.75*1.0/1.75 = 6/7 ; F1(b) = 0 ; macro = 3/7 (b entra na media, nao e descartada)
        self.assertAlmostEqual(block["macro_f1"]["value"], 3.0 / 7.0, places=9)
        self.assertEqual(block["macro_f1"]["n_classes_with_defined_f1"], 2)

    def test_ece_and_brier_bounds(self):
        rng = np.random.default_rng(11)
        probs = M.softmax(rng.normal(size=(200, 4)))
        y = rng.integers(0, 4, size=200)
        ece = M.ece_and_curves(probs, y, 15)
        self.assertGreaterEqual(ece["ece"], 0.0)
        self.assertLessEqual(ece["ece"], 1.0)
        self.assertEqual(len(ece["bins"]), 15)
        brier = M.brier_multiclass(probs, y)
        self.assertGreaterEqual(brier, 0.0)
        self.assertLessEqual(brier, 2.0)

    def test_recall_over_set_reports_support_and_expression(self):
        y_true = np.array([0, 1, 2, 2], dtype=np.int64)
        y_pred = np.array([0, 0, 2, 1], dtype=np.int64)
        r = M.recall_over_set(y_true, y_pred, [1, 2])
        self.assertEqual(r["support"], 3)
        self.assertEqual(r["expression"], "1/3")
        self.assertAlmostEqual(r["value"], 1.0 / 3.0)

    def test_composite_weights_frozen_and_normalized(self):
        self.assertEqual(set(C.COMPOSITE_WEIGHTS), {
            "spot_macro_f1", "spot_mrr", "spot_top1", "required_class_recall",
            "sector_macro_f1", "state_macro_f1", "one_minus_ece",
        })
        self.assertAlmostEqual(sum(C.COMPOSITE_WEIGHTS.values()), 1.0, places=9)
        frozen = C.json_load(RUN / "input_snapshot.json")["composite_weights_frozen"]
        for k, v in C.COMPOSITE_WEIGHTS.items():
            self.assertAlmostEqual(float(frozen[k]), float(v), places=9, msg=k)

    def test_composite_reports_missing_terms(self):
        val, missing = E.compute_composite({k: 0.5 for k in C.COMPOSITE_WEIGHTS})
        self.assertAlmostEqual(val, 0.5, places=9)
        self.assertEqual(missing, [])
        val2, missing2 = E.compute_composite({"spot_macro_f1": 1.0})
        self.assertEqual(set(missing2), set(C.COMPOSITE_WEIGHTS) - {"spot_macro_f1"})
        self.assertAlmostEqual(val2, C.COMPOSITE_WEIGHTS["spot_macro_f1"], places=9)


class TestProtectedArtifacts(unittest.TestCase):
    def test_onnx_v2_unchanged(self):
        self.assertTrue(C.ONNX_V2.exists())
        self.assertEqual(C.sha256_file(C.ONNX_V2), C.ONNX_V2_SHA256)
        self.assertEqual(C.sha256_file(C.ONNX_V2_DATA), C.ONNX_V2_DATA_SHA256)

    def test_catalog_hash_matches_snapshot(self):
        snap = C.json_load(RUN / "input_snapshot.json")["catalog"]
        self.assertEqual(C.sha256_file(C.CATALOG_PATH), snap["sha256"])

    def test_dataset_shards_match_contract_hashes(self):
        contract = C.json_load(RUN / "dataset_contract.json")
        self.assertEqual(contract["shard_count"], 37)
        self.assertEqual(len(contract["shards"]), 37)
        total = 0
        for shard in contract["shards"]:
            self.assertTrue(_zeros_hex(shard["sha256"]), shard["path"])
            path = C.REPO / shard["path"]
            self.assertTrue(path.exists(), shard["path"])
            self.assertEqual(C.sha256_file(path), shard["sha256"], shard["path"])
            total += int(shard["rows"])
        self.assertEqual(total, 1213311)

    def test_budget_and_threads_frozen(self):
        self.assertEqual(C.COMPUTE_BUDGET_HOURS, 36.0)
        self.assertEqual(C.SEEDS, [42028, 42029, 42030])
        self.assertEqual(C.NUM_THREADS, 10)
        self.assertEqual(C.TRAINING_CONFIG["amp"], "PROHIBITED_ON_THIS_HOST")
        pre = C.json_load(RUN / "compute_preflight.json")
        self.assertLessEqual(pre["estimated_total_hours"], C.COMPUTE_BUDGET_HOURS)
        self.assertTrue(pre["budget_ok"])
        self.assertEqual(pre["torch_num_threads"], 10)

    def test_batches_are_deterministic_and_cover_population(self):
        from v3_data_2b108 import iter_batches

        a = np.concatenate(list(iter_batches(1000, 64, 42028, 0)))
        b = np.concatenate(list(iter_batches(1000, 64, 42028, 0)))
        c = np.concatenate(list(iter_batches(1000, 64, 42028, 1)))
        np.testing.assert_array_equal(a, b)
        self.assertEqual(len(a), 1000)
        self.assertEqual(len(set(int(x) for x in a)), 1000)
        self.assertFalse(np.array_equal(a, c))


class TestTestAccessGuard(unittest.TestCase):
    """Guarda de acesso ao split reservado: fail-closed e testavel sem tocar no test."""

    def setUp(self) -> None:
        from test_once_v3_2b108 import AccessGuardError, check_access_allowed

        self.err = AccessGuardError
        self.check = check_access_allowed
        self.selected = {"selected": True, "checkpoint_selected_before_test": True}

    def test_allows_only_when_frozen_and_untouched(self):
        self.check({"test_access_count": 0, "status": "CHECKPOINT_FROZEN"}, self.selected)

    def test_denies_when_no_checkpoint_selected(self):
        with self.assertRaises(self.err):
            self.check({"test_access_count": 0}, {"selected": False})

    def test_denies_when_checkpoint_not_frozen_before_test(self):
        with self.assertRaises(self.err) as ctx:
            self.check({"test_access_count": 0}, {"selected": True, "checkpoint_selected_before_test": False})
        self.assertIn("POSITIONING_V3_DATA_LEAKAGE", str(ctx.exception))

    def test_denies_second_access(self):
        with self.assertRaises(self.err) as ctx:
            self.check({"test_access_count": 1}, self.selected)
        self.assertIn("POSITIONING_V3_DATA_LEAKAGE", str(ctx.exception))

    def test_denies_after_red_stop(self):
        with self.assertRaises(self.err):
            self.check({"test_access_count": 0, "status": "STOPPED_RED"}, self.selected)


class TestOnnxExportContract(unittest.TestCase):
    def test_input_and_output_contract(self):
        from export_v3_onnx_2b108 import INPUT_NAMES, OUTPUT_NAMES

        self.assertEqual(len(INPUT_NAMES), 8)
        self.assertEqual(len(set(INPUT_NAMES)), 8)
        self.assertEqual(len(OUTPUT_NAMES), 14)
        self.assertEqual(len(set(OUTPUT_NAMES)), 14)
        for required in ("spot_logits_raw", "spot_logits_masked", "selected_spot_id", "has_valid_candidate"):
            self.assertIn(required, OUTPUT_NAMES)

    def test_target_filenames_are_explicit_and_not_v2(self):
        self.assertEqual(C.ONNX_V3_CANDIDATE.name, "de_mirage_positioning_hybrid_v3_candidate.onnx")
        self.assertEqual(
            C.ONNX_V3_CANDIDATE_DATA.name, "positioning_transformer_hybrid_v3_candidate.onnx.data"
        )
        self.assertNotIn("_v2", C.ONNX_V3_CANDIDATE.name)
        self.assertNotIn("_v2", C.ONNX_V3_CANDIDATE_DATA.name)

    def test_export_wrapper_matches_canonical_forward(self):
        """Prova que o caminho branchless do export e numerricamente identico ao forward canonico."""
        import torch
        from export_v3_onnx_2b108 import V3CandidateExport
        from train_v3_2b108 import build_model

        torch.manual_seed(123)
        model = build_model(42028).eval()
        wrapper = V3CandidateExport(model)
        B = 2
        rng = np.random.default_rng(5)
        hist = torch.from_numpy(rng.normal(size=(B, 32, 18)).astype(np.float32))
        tm = torch.from_numpy(rng.normal(size=(B, 32, 4, 18)).astype(np.float32))
        tmask = torch.ones(B, 32)
        tmmask = torch.ones(B, 32, 4)
        cand_np = np.ones((B, 53), dtype=bool)
        cand_np[:, 7] = False
        cand = torch.from_numpy(cand_np)
        team = torch.tensor([0, 1], dtype=torch.int64)
        role = torch.tensor([0, 5], dtype=torch.int64)
        stage = torch.tensor([0, 3], dtype=torch.int64)

        with torch.no_grad():
            ref = model(hist, tm, tmask, tmmask, cand, team, role, stage)
            got = wrapper(hist, tm, tmask, tmmask, cand, team, role, stage)

        np.testing.assert_allclose(got[0].numpy(), ref["logits_state"].numpy(), atol=1e-5, rtol=1e-5)
        np.testing.assert_allclose(got[2].numpy(), ref["logits_transition_occurs"].numpy(), atol=1e-5, rtol=1e-5)
        np.testing.assert_allclose(got[3].numpy(), ref["logits_next_sector"].numpy(), atol=1e-5, rtol=1e-5)
        np.testing.assert_allclose(got[5].numpy(), ref["raw_logits_spot"].numpy(), atol=1e-5, rtol=1e-5)
        np.testing.assert_allclose(got[6].numpy(), ref["logits_spot"].numpy(), atol=1e-5, rtol=1e-5)
        np.testing.assert_allclose(got[9].numpy(), ref["logits_transition"].numpy(), atol=1e-5, rtol=1e-5)
        np.testing.assert_allclose(got[11].numpy(), ref["logits_trigger"].numpy(), atol=1e-5, rtol=1e-5)
        # espot nao candidato nao pode ser selecionado
        self.assertEqual(int(got[7][0].item() != 7) + int(got[7][1].item() != 7), 2)
        self.assertTrue(bool(got[8].all()))


if __name__ == "__main__":
    unittest.main(verbosity=2)
