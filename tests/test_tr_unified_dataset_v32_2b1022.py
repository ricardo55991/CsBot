"""Suite de 35 testes unitarios e de integracao da Macrofase 2B.10.22 (Dataset TR V3.2 Unificado)."""

from __future__ import annotations

import copy
import json
import re
import unittest
from pathlib import Path

import numpy as np
import pyarrow.parquet as pq
import torch

from tools.phase3a_training.positioning_model_v2 import PositioningTransformerV2RealTemporal
from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file, verify_protected_hashes
from tools.tr_v3_2_dataset import (
    NA_ROLE_EMBEDDING_IDX,
    REPO_V32_ART_DIR,
    SCHEMA_VERSION_V32,
    V32_DELIVERABLE_FILENAMES,
    resolve_v32_root,
)
from tools.tr_v3_2_dataset.contracts_v32 import (
    FORBIDDEN_TR_ROLES_V32,
    TR_ROLE_SPEC_V32,
    EncodeTrRoleV32,
    resolve_round_slots_v32,
)
from tools.tr_v3_2_dataset.smoke_and_readiness_v32 import (
    V32UnifiedSplitStore,
    build_v32_counterfactual_fixtures,
    evaluate_smoke_gates_v32,
    evaluate_v32_dataset_readiness_decision,
)


def _art(name: str) -> dict:
    return json_load(REPO_V32_ART_DIR / f"{name}.json")


class TestTrUnifiedDatasetV32(unittest.TestCase):
    """35 testes nominais em bijecao 1-para-1 com REQUIREMENT_TO_TEST_MAP_V32."""

    def test_unified_feature_contract_18_channels_exact(self) -> None:
        fc = _art("unified_feature_contract")
        fa = _art("feature_parity_audit")
        self.assertEqual(fc["feature_count"], 18)
        self.assertEqual(len(fc["features"]), 18)
        self.assertEqual([c["index"] for c in fc["features"]], list(range(18)))
        self.assertEqual(fc["features"][12]["name"], "role_code")
        self.assertEqual(fc["features"][13]["name"], "is_terrorist")
        self.assertEqual(fc["features"][14]["name"], "is_alive")
        self.assertEqual(fa["semantic_mismatch_count"], 0)
        self.assertGreaterEqual(fa["exact_or_adapted_parity_pct"], 100.0)
        self.assertTrue(fa["feature_order_identical"])
        self.assertTrue(fa["normalization_identical"])

    def test_causal_state_relabel_no_legacy_2b108_in_v32(self) -> None:
        st_c = _art("unified_causal_state_contract")
        st_a = _art("state_relabel_audit")
        self.assertFalse(st_c["future_information_used"])
        self.assertEqual(st_c["future_leakage"], 0)
        self.assertTrue(any("2B.10.8" in s for s in st_c["forbidden_sources"]))
        self.assertEqual(st_a["future_leakage"], 0)
        self.assertTrue(st_a["legacy_2b108_excluded"])
        self.assertEqual(st_a["causal_state_contract"], "2B.10.14_CausalStateIndex_NO_LEGACY_2B108")

    def test_spot_relabel_horizon_zero_current_position(self) -> None:
        sp_c = _art("unified_spot_contract")
        int_sp = _art("internal_spot_relabel_audit")
        pro_sp = _art("professional_spot_parity_audit")
        self.assertEqual(sp_c["semantic_policy"], "SPOT_CAUSAL_CURRENT_POSITION")
        self.assertEqual(sp_c["horizon_seconds"], 0.0)
        self.assertEqual(sp_c["horizon_frames"], 0)
        self.assertIn("plus_8s_target", sp_c["prohibitions"])
        self.assertEqual(int_sp["horizon_seconds"], 0.0)
        self.assertEqual(int_sp["horizon_frames"], 0)
        self.assertEqual(int_sp["quality_invariants"]["future_dependency"], 0)
        self.assertEqual(pro_sp["horizon_seconds"], 0.0)
        self.assertEqual(pro_sp["horizon_frames"], 0)
        self.assertEqual(pro_sp["quality_invariants"]["future_dependency"], 0)

    def test_spot_mask_excludes_dead_and_transit(self) -> None:
        int_sp = _art("internal_spot_relabel_audit")
        pro_sp = _art("professional_spot_parity_audit")
        for blk in (int_sp, pro_sp):
            qi = blk["quality_invariants"]
            self.assertEqual(qi["dead_with_spot_loss"], 0)
            self.assertEqual(qi["transit_with_spot_loss"], 0)
            self.assertEqual(qi["ambiguous_with_spot_loss"], 0)
            self.assertEqual(qi["mask_excludes_target"], 0)

    def test_tr_role_excludes_anchor(self) -> None:
        for rname in FORBIDDEN_TR_ROLES_V32:
            with self.assertRaises(ValueError):
                EncodeTrRoleV32(rname, is_alive=True)
        rc = _art("unified_role_contract")
        ra = _art("role_relabel_audit")
        int_sp = _art("internal_spot_relabel_audit")
        self.assertIn("ANCHOR", rc["forbidden_tr_roles"])
        self.assertEqual(ra["anchor_in_pro_tr_final"], 0)
        self.assertEqual(int_sp["quality_invariants"]["anchor_role_in_tr"], 0)
        self.assertNotIn("ANCHOR", int_sp["role_histogram_all_tr_rows"])

    def test_role_na_sets_role_loss_mask_false_and_no_default_support(self) -> None:
        na_alive = EncodeTrRoleV32("N_A", is_alive=True)
        na_dead = EncodeTrRoleV32("N/A", is_alive=False)
        sup = EncodeTrRoleV32("SUPPORT", is_alive=True)
        self.assertEqual(na_alive["v32_role_idx"], NA_ROLE_EMBEDDING_IDX)
        self.assertEqual(na_alive["v32_role_idx"], 10)
        self.assertNotEqual(na_alive["v32_role_idx"], sup["v32_role_idx"])
        self.assertFalse(na_alive["role_loss_mask"])
        self.assertFalse(na_dead["role_loss_mask"])
        self.assertEqual(na_dead["role_code"], 0.0)

    def test_role_code_does_not_inject_fixed_025_in_internal(self) -> None:
        codes_alive = {
            EncodeTrRoleV32(r, is_alive=True)["role_code"]
            for r in ("SUPPORT", "BOMB_CARRIER", "SECOND_ENTRY", "ENTRY", "LURK")
        }
        self.assertEqual(len(codes_alive), 5)
        ra = _art("role_relabel_audit")
        self.assertFalse(ra["source_specific_constant_role_code"])
        v32_root = resolve_v32_root()
        L = np.load(v32_root / "train" / "labels_unified_v32.npz", allow_pickle=False)
        int_alive = (L["source_kind"] == 0) & L["is_alive"]
        self.assertTrue(bool(int_alive.any()))
        uniq_rc = np.unique(np.round(L["role_code"][int_alive], 2))
        self.assertGreaterEqual(len(uniq_rc), 4)

    def test_role_idx_no_semantic_collision_with_embedding_table(self) -> None:
        rc = _art("unified_role_contract")
        self.assertEqual(rc["role_idx_semantic_collision"], 0)
        self.assertEqual(rc["architecture_role_emb_capacity"], 12)
        used_indices = {spec["v32_role_idx"] for spec in TR_ROLE_SPEC_V32.values()}
        self.assertEqual(len(used_indices), len(TR_ROLE_SPEC_V32))
        self.assertNotIn(NA_ROLE_EMBEDDING_IDX, set(range(10)))
        model = PositioningTransformerV2RealTemporal(num_spots=53)
        self.assertEqual(model.role_emb.num_embeddings, 12)
        x = torch.zeros((2, 32, 18), dtype=torch.float32)
        tm = torch.zeros((2, 32, 4, 18), dtype=torch.float32)
        out = model(x, tm, role_idx=torch.tensor([10, 1], dtype=torch.long))
        self.assertTrue(bool(torch.all(torch.isfinite(out["logits_spot"]))))

    def test_slot_identity_no_clip_to_slot_9_and_excludes_coaches(self) -> None:
        slot_ids = np.array([101, 102, 103, 104, 105, 201, 202, 203, 204, 205, 999, 106], dtype=np.int32)
        sides = np.array(["CT"] * 5 + ["TR"] * 5 + ["SPECTATOR", "TR"])
        alive = np.array([True] * 10 + [False, True])
        health = np.array([100.0] * 10 + [0.0, 100.0], dtype=np.float32)
        ticks = np.arange(12, dtype=np.int32)
        res = resolve_round_slots_v32(slot_ids, sides, alive, health, ticks, max_round_slots=16)
        self.assertIn(999, res["excluded_coach_or_spectator_raw_ids"])
        self.assertIn(106, res["raw_to_v32"])
        self.assertEqual(max(res["raw_to_v32"].values()), 10)
        self.assertEqual(res["slot_collisions"], 0)
        self.assertEqual(res["clipped_to_slot_9"], 0)

        sa = _art("slot_collision_repair_audit")
        self.assertEqual(sa["max_round_slots"], 16)
        self.assertEqual(sa["slot_collisions"], 0)
        self.assertEqual(sa["extra_players_clipped_to_slot_9"], 0)
        self.assertEqual(sa["tr_spot_rows_with_feat13_ct_mismatch"], 0)

    def test_padding_teammate_slot_minus_1_is_masked(self) -> None:
        v32_root = resolve_v32_root()
        store = V32UnifiedSplitStore(v32_root, "validation", allow_protected=False)
        has_pad = np.flatnonzero(np.any(store.teammate_slots < 0, axis=1))
        self.assertGreater(len(has_pad), 0)
        sel = has_pad[: min(8, len(has_pad))]
        cand = np.ones(53, dtype=bool)
        batch = store.extract_batch(sel, cand)
        tm_slots = store.teammate_slots[sel]
        tm_mask = batch["teammate_mask"].numpy()
        tm_feat = batch["teammates"].numpy()
        pad_positions = tm_slots < 0
        for b in range(len(sel)):
            for s in range(4):
                if pad_positions[b, s]:
                    self.assertTrue(bool(np.all(tm_mask[b, :, s] == 0.0)))
                    self.assertTrue(bool(np.all(tm_feat[b, :, s, :] == 0.0)))

    def test_slot_reconnection_does_not_overwrite_earlier_ticks(self) -> None:
        slot_ids = np.array([101, 201, 202, 203, 204, 205, 206], dtype=np.int32)
        sides = np.array(["CT", "TR", "TR", "TR", "TR", "TR", "TR"])
        alive = np.array([True] * 7)
        health = np.array([100.0] * 7, dtype=np.float32)
        ticks = np.array([1, 1, 1, 1, 1, 1, 20], dtype=np.int32)
        res = resolve_round_slots_v32(slot_ids, sides, alive, health, ticks, max_round_slots=16)
        self.assertNotEqual(res["raw_to_v32"][202], res["raw_to_v32"][206])
        self.assertEqual(len(set(res["raw_to_v32"].values())), 7)
        sa = _art("slot_collision_repair_audit")
        self.assertEqual(sa["duplicate_active_identity_per_tick"], 0)

    def test_internal_v32_relabel_removes_plus_8s_horizon(self) -> None:
        int_sp = _art("internal_spot_relabel_audit")
        par = _art("internal_professional_parity_audit")
        self.assertGreater(int_sp["pct_within_220u"], 0.99)
        self.assertLess(float(int_sp["physical_distance_median_u"]), 150.0)
        self.assertGreaterEqual(par["label_semantic_parity_pct"], 100.0)

    def test_pro_v32_conversion_does_not_mutate_v1_corpus(self) -> None:
        inp = _art("input_snapshot")
        pm = _art("professional_v32_conversion_manifest")
        self.assertFalse(pm["original_v1_corpus_mutated"])
        self.assertEqual(len(inp["pro_corpus_v1_hashes"]), 4)
        for _, h in inp["pro_corpus_v1_hashes"].items():
            self.assertEqual(len(h), 64)

    def test_cross_source_match_dedup_no_double_counting(self) -> None:
        dd = _art("cross_source_match_dedup_audit")
        self.assertEqual(dd["overlap_active_non_old_test"], 337)
        self.assertEqual(dd["internal_exclusive_active_non_old_test"], 39)
        self.assertEqual(dd["retired_old_test_total"], 67)
        self.assertEqual(dd["duplicate_physical_match_overweight"], 0)
        self.assertEqual(dd["same_tick_duplicated_across_sources"], 0)
        self.assertEqual(dd["source_double_counting_unaccounted"], 0)
        self.assertLessEqual(dd["max_effective_match_weight"], 1.0)

    def test_v32_split_has_zero_demo_match_event_and_old_test_leakage(self) -> None:
        lk = _art("split_leakage_audit")
        sm = _art("split_manifest_v32")
        self.assertEqual(lk["total_cross_split_leakage"], 0)
        self.assertEqual(lk["old_test_overlap_in_active_splits"], 0)
        self.assertEqual(sm["retired_old_test_demos_count"], 67)
        for chk in lk["checks"]:
            self.assertEqual(chk["overlap_count"], 0)

    def test_multipart_maps_stay_together_in_single_split(self) -> None:
        lk = _art("split_leakage_audit")
        mp = lk["multipart_families_intact"]
        self.assertTrue(all(bool(v) for v in mp.values()))
        sm = _art("split_manifest_v32")
        self.assertGreaterEqual(len(mp), 4)
        for _, ds in sm["pro_demos_by_split"].items():
            if "9z-vs-furia-m2-mirage-p1" in ds:
                self.assertIn("9z-vs-furia-m2-mirage-p2", ds)
            if "g2-vs-spirit-m3-mirage-p1" in ds:
                self.assertIn("g2-vs-spirit-m3-mirage-p2", ds)

    def test_internal_and_professional_spot_distance_parity(self) -> None:
        par = _art("internal_professional_parity_audit")
        self.assertGreaterEqual(par["feature_contract_parity_pct"], 100.0)
        self.assertGreaterEqual(par["label_semantic_parity_pct"], 100.0)
        self.assertGreaterEqual(par["mask_semantic_parity_pct"], 100.0)
        self.assertTrue(par["role_code_exact_parity"])
        self.assertGreaterEqual(float(par["internal_spot_geometry"]["pct_within_220u"]), 0.99)
        self.assertGreaterEqual(float(par["professional_spot_geometry"]["pct_within_220u"]), 0.99)

    def test_separated_masks_state_spot_sector_role_invariant(self) -> None:
        mp = _art("mask_parity_audit")
        self.assertEqual(mp["total_mask_contract_violations"], 0)
        v32_root = resolve_v32_root()
        for sp in ("train", "validation", "test", "audit_holdout"):
            L = np.load(v32_root / sp / "labels_unified_v32.npz", allow_pickle=False)
            dead = ~L["is_alive"]
            self.assertFalse(bool(np.any(L["state_mask"] & dead)))
            self.assertFalse(bool(np.any(L["spot_mask"] & dead)))
            self.assertFalse(bool(np.any(L["spot_mask"] & (L["state"] == 0))))
            self.assertFalse(bool(np.any(L["spot_mask"] & (L["spot"] < 0))))
            self.assertFalse(bool(np.any(L["role_mask"] & (L["role_idx"] == NA_ROLE_EMBEDDING_IDX))))
            self.assertFalse(bool(np.any(L["role_idx"] == 3)))

    def test_source_and_event_balance_within_bounds(self) -> None:
        sb = _art("source_balance_v32")
        bal = _art("dataset_balance_audit_v32")
        self.assertLessEqual(float(sb["max_single_source_effective_share"]), 0.70)
        self.assertLessEqual(float(sb["max_pro_event_effective_share"]), 0.15)
        self.assertTrue(bal["all_splits_have_A_B_MID"])

    def test_audit_holdout_not_used_for_training_or_selection(self) -> None:
        ah = _art("audit_holdout_manifest_v32")
        sm = _art("split_manifest_v32")
        self.assertFalse(ah["used_for_training"])
        self.assertFalse(ah["used_for_selection"])
        self.assertFalse(ah["used_for_calibration"])
        self.assertFalse(ah["used_for_thresholds"])
        self.assertEqual(ah["audit_holdout_eval_count"], 0)
        self.assertEqual(len(sm["events_by_split"]["audit_holdout"]), 1)

    def test_test_v32_eval_count_is_zero(self) -> None:
        fm = _art("frozen_dataset_manifest_v32")
        dec = _art("decision")
        smk = _art("smoke_train_v32_diagnostic")
        self.assertTrue(fm["test_v32_frozen"])
        self.assertEqual(fm["test_v32_eval_count"], 0)
        self.assertEqual(dec["test_v32_eval_count"], 0)
        self.assertEqual(smk["test_v32_eval_count"], 0)
        self.assertFalse(smk["test_v32_opened"])

    def test_smoke_gates_preserve_preregistered_thresholds_and_warnings(self) -> None:
        base = {
            "active_val_spots": 27,
            "unique_predicted_spots": 10,
            "dominant_spot_share": 0.55,
            "val_spot_top1": 0.30,
            "val_spot_top5": 0.70,
            "predicted_sectors_A_B_MID_present": True,
            "gt_sectors_A_B_MID_present": True,
            "finite_loss": True,
            "parameter_checksum_changed": True,
            "test_v32_eval_count": 0,
        }
        res_warn50 = evaluate_smoke_gates_v32(base)
        self.assertTrue(res_warn50["passed"])
        self.assertTrue(any("0_50" in w for w in res_warn50["warnings"]))

        high75 = {**base, "dominant_spot_share": 0.75}
        res_warn70 = evaluate_smoke_gates_v32(high75)
        self.assertTrue(res_warn70["passed"])
        self.assertTrue(any("0_70" in w for w in res_warn70["warnings"]))

        bad92 = {**base, "dominant_spot_share": 0.92}
        res_fail = evaluate_smoke_gates_v32(bad92)
        self.assertFalse(res_fail["passed"])

    def test_smoke_train_v32_no_hard_collapse_and_checksum_changes(self) -> None:
        smk = _art("smoke_train_v32_diagnostic")
        self.assertTrue(smk["finite_loss"])
        self.assertEqual(smk["non_finite_count"], 0)
        self.assertTrue(smk["parameter_checksum_changed"])
        self.assertNotEqual(smk["init_parameter_checksum"], smk["final_parameter_checksum"])
        self.assertFalse(smk["onnx_exported"])
        self.assertTrue(smk["gates"]["passed"])
        vm = smk["final_validation_metrics"]
        self.assertGreaterEqual(vm["unique_predicted_spots"], 5)
        self.assertLess(vm["dominant_spot_share"], 0.90)
        self.assertTrue(vm["predicted_sectors_A_B_MID_present"])

    def test_readiness_decision_engine_counterfactual_all_6_verdicts(self) -> None:
        fnd = _art("findings")
        self.assertTrue(fnd["counterfactual_verification"]["all_counterfactuals_passed"])
        cases = fnd["counterfactual_verification"]["cases"]
        observed_verdicts = {v["observed"] for v in cases.values()}
        self.assertEqual(len(observed_verdicts), 6)
        ev_bundle = {
            name: _art(name)
            for name in (
                "source_dataset_inventory",
                "feature_parity_audit",
                "state_relabel_audit",
                "internal_spot_relabel_audit",
                "professional_spot_parity_audit",
                "unified_role_contract",
                "role_relabel_audit",
                "slot_collision_repair_audit",
                "mask_parity_audit",
                "cross_source_match_dedup_audit",
                "internal_professional_parity_audit",
                "split_leakage_audit",
                "audit_holdout_manifest_v32",
                "frozen_dataset_manifest_v32",
                "dataset_balance_audit_v32",
                "source_balance_v32",
                "smoke_train_v32_diagnostic",
            )
        }
        cf_live = build_v32_counterfactual_fixtures(ev_bundle)
        self.assertTrue(cf_live["all_counterfactuals_passed"])
        dec_live = evaluate_v32_dataset_readiness_decision(ev_bundle)
        self.assertEqual(dec_live["verdict"], _art("decision")["verdict"])

    def test_zero_support_classes_strictly_na(self) -> None:
        cs = _art("class_support_v32")
        for _, blk in cs["splits"].items():
            for sp_row in blk["spots"]:
                if sp_row["support"] == 0:
                    self.assertEqual(sp_row["share"], "N/A")
                    self.assertEqual(sp_row["zero_support_status"], "N/A")
                    self.assertFalse(sp_row["metrics_eligible"])
            for sec_row in blk["sectors"]:
                if sec_row["support"] == 0:
                    self.assertEqual(sec_row["share"], "N/A")
                    self.assertEqual(sec_row["zero_support_status"], "N/A")

    def test_zero_literal_drive_paths_outside_local_only(self) -> None:
        pat = re.compile(r"(?i)(?<![a-z0-9_])[df]:[/\\]")
        for fn in V32_DELIVERABLE_FILENAMES:
            fp = REPO_V32_ART_DIR / fn
            self.assertTrue(fp.exists(), f"Deliverable ausente: {fn}")
            if fn == "input_snapshot.json":
                doc = copy.deepcopy(json_load(fp))
                doc.pop("local_only_runtime_binding", None)
                txt = json.dumps(doc, ensure_ascii=True)
            else:
                txt = fp.read_text(encoding="utf-8")
            self.assertIsNone(pat.search(txt), f"Literal drive path detectado em {fn}")

    def test_all_36_deliverables_present_and_sha256_verified(self) -> None:
        de = _art("deliverable_evidence")
        self.assertEqual(de["expected_deliverables_count"], 36)
        self.assertEqual(de["materialized_excluding_self_count"], 35)
        self.assertEqual(de["missing_deliverables"], [])
        self.assertEqual(de["literal_drive_leaks_outside_local_only"], [])
        for entry in de["artifacts"]:
            rel_p = Path(entry["relative_path"])
            self.assertFalse(rel_p.is_absolute())
            fp = REPO_V32_ART_DIR / entry["filename"]
            self.assertTrue(fp.exists())
            self.assertEqual(fp.stat().st_size, entry["size_bytes"])
            self.assertEqual(sha256_file(fp), entry["sha256"])
            self.assertEqual(len(entry["sha256"]), 64)

    def test_protected_historical_artifacts_unchanged(self) -> None:
        ph = _art("protected_hashes")
        self.assertTrue(ph["all_intact"])
        self.assertEqual(ph["missing_extra"], [])
        base_prot_json = (
            REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "tr_retrain_v3_1_candidate_v1" / "protected_hashes.json"
        )
        chk = verify_protected_hashes(base_prot_json, REPO_ROOT)
        self.assertTrue(chk["all_intact"])
        self.assertEqual(chk["mismatches"], [])

    def test_no_legacy_2b108_or_plus8s_contamination_in_unified_npz(self) -> None:
        v32_root = resolve_v32_root()
        for sp in ("train", "validation", "test", "audit_holdout"):
            L = np.load(v32_root / sp / "labels_unified_v32.npz", allow_pickle=False)
            sm = L["spot_mask"]
            if sm.any():
                self.assertLessEqual(float(np.max(L["physical_distance"][sm])), 220.0 + 1e-3)
                self.assertLessEqual(float(np.max(L["navmesh_distance"][sm])), 280.0 + 1e-3)
            stm = L["state_mask"]
            if stm.any():
                self.assertGreaterEqual(int(np.min(L["state"][stm])), 0)

    def test_role_loss_mask_false_on_all_na_rows(self) -> None:
        v32_root = resolve_v32_root()
        for sp in ("train", "validation", "test", "audit_holdout"):
            L = np.load(v32_root / sp / "labels_unified_v32.npz", allow_pickle=False)
            na_rows = L["role_idx"] == NA_ROLE_EMBEDDING_IDX
            if na_rows.any():
                self.assertFalse(bool(np.any(L["role_mask"][na_rows])))

    def test_samples_metadata_parquet_required_columns_and_types(self) -> None:
        required_cols = {
            "SampleId",
            "SourceDataset",
            "SourceDemoId",
            "CanonicalMatchId",
            "MatchId",
            "Event",
            "RoundId",
            "Tick",
            "Side",
            "CausalStateIndex",
            "TargetSectorIndex",
            "TargetSpotIndexV32",
            "TrRoleV32",
            "SlotIdentityV32",
            "SlotRevisionV32",
            "IsPaddingSlot",
            "ExecutabilityClass",
            "SpotLabelConfidence",
            "Provenance",
            "SamplingWeight",
            "schema_version",
        }
        v32_root = resolve_v32_root()
        for sp in ("train", "validation", "test", "audit_holdout"):
            tbl = pq.read_table(v32_root / sp / "samples_metadata.parquet")
            self.assertTrue(required_cols.issubset(set(tbl.column_names)))
            self.assertGreater(tbl.num_rows, 0)
            self.assertEqual(set(tbl["schema_version"].slice(0, min(10, tbl.num_rows)).to_pylist()), {SCHEMA_VERSION_V32})

    def test_v32_split_store_blocks_test_and_audit_holdout(self) -> None:
        v32_root = resolve_v32_root()
        with self.assertRaisesRegex(PermissionError, "TEST_ACCESS_BLOCKED"):
            V32UnifiedSplitStore(v32_root, "test", allow_protected=False)
        with self.assertRaisesRegex(PermissionError, "TEST_ACCESS_BLOCKED"):
            V32UnifiedSplitStore(v32_root, "audit_holdout", allow_protected=False)

    def test_v32_split_store_temporal_mask_and_causal_interp(self) -> None:
        v32_root = resolve_v32_root()
        store = V32UnifiedSplitStore(v32_root, "train", allow_protected=False)
        pro_early = np.flatnonzero((store.source_kind == 1) & (store.tick_idx == store.round_start))
        self.assertGreater(len(pro_early), 0)
        cand = np.ones(53, dtype=bool)
        b = store.extract_batch(pro_early[:2], cand)
        tmk = b["temporal_mask"].numpy()
        self.assertTrue(bool(np.all(tmk[:, 31] == 1.0)))
        self.assertTrue(bool(np.all(tmk[:, :31] == 0.0)))

    def test_legacy_internal_categorized_diagnostic_only(self) -> None:
        lg = _art("legacy_exclusion_manifest")
        self.assertEqual(lg["legacy_category"], "INTERNAL_LEGACY_DIAGNOSTIC_ONLY")
        self.assertTrue(lg["excluded_from_v32_training_and_spot_loss"])
        self.assertGreater(lg["plus_8s_horizon_labels_excluded"], 0)
        self.assertGreater(lg["legacy_2b108_state_labels_excluded"], 0)

    def test_no_human_approval_fabrication_in_deliverables(self) -> None:
        dec = _art("decision")
        de = _art("deliverable_evidence")
        rep = (REPO_V32_ART_DIR / "tr_v3_2_unified_dataset_final_report.md").read_text(encoding="utf-8")
        self.assertEqual(dec["review_label"], "AGENT_REVIEWED")
        self.assertEqual(dec["human_approval_status"], "PENDING_HUMAN_REVIEW")
        self.assertEqual(de["human_approval_status"], "PENDING_HUMAN_REVIEW")
        self.assertNotIn("APPROVED_BY_USER", rep)
        self.assertNotIn("HUMAN_CAPTURE_IN_GAME", rep)


if __name__ == "__main__":
    unittest.main()
