"""FASE A: Protecao de baseline (CT/ONNX/historico) e resolucao de overlap + split lock."""

from __future__ import annotations

import json
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

from . import (
    MACROFASE,
    REPO_ARTIFACT_DIR,
    REPO_ROOT,
    check_storage_root,
    ensure_corpus_dirs,
    sha256_file,
    to_portable_path,
    utc_now_iso,
    write_json_atomic,
)

BASELINE_CORE_FILES: dict[str, str] = {
    "onnx_v3_candidate": "models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx",
    "onnx_v3_candidate_data": "models/positioning/positioning_transformer_hybrid_v3_candidate.onnx.data",
    "onnx_v2": "models/positioning/de_mirage_positioning_hybrid_v2.onnx",
    "onnx_v2_data": "models/positioning/positioning_transformer_hybrid_v2.onnx.data",
    "onnx_v1_candidate": "models/positioning/de_mirage_positioning_hybrid_v1_candidate.onnx",
    "map_profile_de_mirage": "src/CsBotManager/MapProfiles/de_mirage.json",
    "nav_graph_de_mirage": "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
    "dll_repo": "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
    "original_canonical_splits": "datasets/mirage_v2/canonical_temporal_splits_v1.json",
    "original_train_split_v2": "datasets/mirage_v2/train_split_v2.json",
    "original_validation_split_v2": "datasets/mirage_v2/validation_split_v2.json",
    "original_test_split_v2": "datasets/mirage_v2/test_split_v2.json",
    "original_dataset_manifest_v2": "datasets/mirage_v2/dataset_manifest_v2.json",
    "original_demo_inventory_v2": "datasets/mirage_v2/manifests/demo_inventory_v2.json",
    "original_spot_catalog_v3": "datasets/mirage_v2/contracts/mirage_spot_catalog_v3.json",
    "causal_train_parquet": "datasets/mirage_v2/positioning_v2_state_target_v2/full/train_causal_state_v2.parquet",
    "causal_validation_parquet": "datasets/mirage_v2/positioning_v2_state_target_v2/full/validation_causal_state_v2.parquet",
    "causal_test_parquet": "datasets/mirage_v2/positioning_v2_state_target_v2/full/test_causal_state_v2.parquet",
    "labels_train_npz": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels/labels_train.npz",
    "labels_validation_npz": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels/labels_validation.npz",
    "labels_test_npz": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels/labels_test.npz",
}

HISTORICAL_DELIVERABLES: dict[str, str] = {
    "2B.10.17.10": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_extended_canary30_v1/deliverable_evidence.json",
    "2B.10.18": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_preflight_v1/deliverable_evidence.json",
    "2B.10.18.1": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_same_area_fix_v1/deliverable_evidence.json",
    "2B.10.18.2": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_extended_shadow30_v1/deliverable_evidence.json",
    "2B.10.19": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_authority_v1/deliverable_evidence.json",
    "2B.10.19.1": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_authority_telemetry_fix_v1/deliverable_evidence.json",
    "2B.10.19.2": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_shadow_authority_parity_v1/deliverable_evidence.json",
    "2B.10.20": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_confidence_calibration_v1/deliverable_evidence.json",
}

OPTIONAL_EXTERNAL_BASELINE_POINTERS: dict[str, Path] = {
    "v3_frame_cache_index": Path(r"F:\CS2_MLMove_Pipeline\derived\v3_frame_cache_2b108\index.json"),
    "massive_miner_state": Path(r"F:\CS2_MLMove_Pipeline\massive_miner_state.json"),
}


def _collect_spot_target_shards(repo_root: Path) -> dict[str, str]:
    shard_dir = repo_root / "datasets" / "mirage_v2" / "positioning_v2_spot_target_v2" / "full"
    out: dict[str, str] = {}
    if shard_dir.exists():
        for p in sorted(shard_dir.glob("shard_*.parquet")):
            rel = p.relative_to(repo_root).as_posix()
            out[f"spot_target_v2_{p.stem}"] = rel
    return out


def compute_protected_hashes(repo_root: Path | None = None) -> dict[str, Any]:
    """Calcula SHA-256 completos de todos os artefatos protegidos no repo."""
    r_root = (repo_root or REPO_ROOT).resolve()
    files: dict[str, str] = dict(BASELINE_CORE_FILES)
    files.update(_collect_spot_target_shards(r_root))

    core_records: dict[str, dict[str, Any]] = {}
    missing_core: list[str] = []
    for key, rel in sorted(files.items()):
        p = r_root / rel
        if p.exists():
            core_records[key] = {
                "path": rel,
                "exists": True,
                "size_bytes": int(p.stat().st_size),
                "sha256": sha256_file(p),
            }
        else:
            missing_core.append(key)
            core_records[key] = {
                "path": rel,
                "exists": False,
                "size_bytes": 0,
                "sha256": None,
            }

    hist_records: dict[str, dict[str, Any]] = {}
    missing_hist: list[str] = []
    for marco, rel in sorted(HISTORICAL_DELIVERABLES.items()):
        p = r_root / rel
        if p.exists():
            hist_records[marco] = {
                "path": rel,
                "exists": True,
                "size_bytes": int(p.stat().st_size),
                "sha256": sha256_file(p),
            }
        else:
            missing_hist.append(marco)
            hist_records[marco] = {"path": rel, "exists": False, "size_bytes": 0, "sha256": None}

    return {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "core_artifacts": core_records,
        "historical_deliverables": hist_records,
        "missing_core": missing_core,
        "missing_historical": missing_hist,
        "all_present": len(missing_core) == 0 and len(missing_hist) == 0,
        "all_intact": len(missing_core) == 0 and len(missing_hist) == 0,
    }


def verify_protected_hashes(protected_json_path: Path, repo_root: Path | None = None) -> dict[str, Any]:
    """Revalida todos os hashes gravados no snapshot contra o disco atual."""
    r_root = (repo_root or REPO_ROOT).resolve()
    baseline = json.loads(protected_json_path.read_text(encoding="utf-8"))
    mismatches: list[dict[str, Any]] = []
    checked = 0
    for section in ("core_artifacts", "historical_deliverables"):
        for key, rec in baseline.get(section, {}).items():
            p = r_root / rec["path"]
            checked += 1
            if not rec.get("exists"):
                continue
            if not p.exists():
                mismatches.append({"section": section, "key": key, "path": rec["path"], "reason": "MISSING"})
                continue
            actual = sha256_file(p)
            if actual != rec.get("sha256"):
                mismatches.append(
                    {
                        "section": section,
                        "key": key,
                        "path": rec["path"],
                        "expected_sha256": rec.get("sha256"),
                        "actual_sha256": actual,
                        "reason": "SHA256_MISMATCH",
                    }
                )
    return {
        "checked_count": checked,
        "mismatches": mismatches,
        "all_intact": len(mismatches) == 0,
        "verified_at_utc": utc_now_iso(),
    }


def create_phase_a_snapshots(
    corpus_root: Path,
    repo_artifact_dir: Path | None = None,
    repo_root: Path | None = None,
    *,
    allow_non_d_for_tests: bool = False,
) -> dict[str, Any]:
    """Executa FASE A gerando snapshots no repo (portavel) e em D:\\CsBot_Mirage_Pro_Corpus\\manifests."""
    r_root = (repo_root or REPO_ROOT).resolve()
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    dirs = ensure_corpus_dirs(corpus_root, allow_non_d_for_tests=allow_non_d_for_tests)
    storage_info = check_storage_root(corpus_root, allow_non_d_for_tests=allow_non_d_for_tests)

    protected = compute_protected_hashes(r_root)
    ext_refs: dict[str, Any] = {}
    for k, ext_p in OPTIONAL_EXTERNAL_BASELINE_POINTERS.items():
        if ext_p.exists():
            ext_refs[k] = {
                "reference_id": k,
                "exists": True,
                "size_bytes": int(ext_p.stat().st_size),
                "sha256": sha256_file(ext_p),
            }
        else:
            ext_refs[k] = {"reference_id": k, "exists": False, "sha256": None}

    splits_path = r_root / "datasets" / "mirage_v2" / "canonical_temporal_splits_v1.json"
    splits_data = json.loads(splits_path.read_text(encoding="utf-8")) if splits_path.exists() else {}
    orig_snapshot = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "baseline_frozen": True,
        "original_corpus_summary": {
            "map": splits_data.get("map", "de_mirage"),
            "train_count": splits_data.get("train_count", 0),
            "validation_count": splits_data.get("validation_count", 0),
            "test_count": splits_data.get("test_count", 0),
            "excluded_count": splits_data.get("excluded_count", 0),
            "total_npz_demos": splits_data.get("total_npz_demos", 0),
        },
        "external_readonly_references": ext_refs,
    }

    input_snapshot = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "corpus_root_env_var": "CSBOT_PRO_MIRAGE_CORPUS_ROOT",
        "portable_dataset_root": "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/dataset_v3_1",
        "portable_manifests_root": "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/manifests",
        "LOCAL_ONLY": {
            "physical_corpus_root": str(corpus_root.resolve()),
            "storage_check": storage_info,
        },
        "baseline_frozen_contracts": {
            "ct_single_approved_verdict": "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
            "tr_calibration_verdict": "POSITIONING_V3_TR_RETRAIN_REQUIRED",
            "protected_artifacts_count": len(protected["core_artifacts"]) + len(protected["historical_deliverables"]),
            "all_intact": protected["all_intact"],
        },
    }

    art_dir.mkdir(parents=True, exist_ok=True)
    p_prot_repo = art_dir / "protected_hashes.json"
    p_in_repo = art_dir / "input_snapshot.json"
    p_prot_d = dirs["manifests"] / "baseline_protected_hashes.json"
    p_orig_d = dirs["manifests"] / "original_dataset_snapshot.json"

    write_json_atomic(p_prot_repo, protected)
    write_json_atomic(p_in_repo, input_snapshot)
    write_json_atomic(p_prot_d, protected)
    write_json_atomic(p_orig_d, orig_snapshot)

    return {
        "protected_hashes_repo": to_portable_path(p_prot_repo, corpus_root, r_root),
        "input_snapshot_repo": to_portable_path(p_in_repo, corpus_root, r_root),
        "baseline_protected_hashes_d": to_portable_path(p_prot_d, corpus_root, r_root),
        "original_dataset_snapshot_d": to_portable_path(p_orig_d, corpus_root, r_root),
        "all_intact": protected["all_intact"],
        "free_gb": storage_info["free_gb"],
    }


@dataclass
class OverlapResolution:
    """Resultado deterministico da resolucao de sobreposicao e split lock (Decisao 2)."""

    demo_stem: str
    overlaps_original_baseline: bool
    original_baseline_demo_id: str | None
    original_baseline_split: str | None
    original_baseline_provenance: str | None
    match_method: str
    locked_split: str | None
    quarantine_reason: str | None
    split_lock_approved: bool

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)


class OriginalBaselineIndex:
    """Indice autoritativo do corpus original de 444 demos + 8 raw para Split Lock sem leakage."""

    def __init__(self, repo_root: Path | None = None, external_miner_state: Path | None = None) -> None:
        r_root = (repo_root or REPO_ROOT).resolve()
        splits_p = r_root / "datasets" / "mirage_v2" / "canonical_temporal_splits_v1.json"
        inv_p = r_root / "datasets" / "mirage_v2" / "manifests" / "demo_inventory_v2.json"

        self.split_by_stem: dict[str, str] = {}
        self.excluded_stems: set[str] = set()
        if splits_p.exists():
            sp = json.loads(splits_p.read_text(encoding="utf-8"))
            for split_name, key in (("train", "train_demos"), ("validation", "validation_demos"), ("test", "test_demos")):
                for stem in sp.get(key, []):
                    self.split_by_stem[stem] = split_name
            self.excluded_stems = set(sp.get("excluded_demos", []))

        self.inventory_by_stem: dict[str, list[dict[str, Any]]] = {}
        self.raw_sha256_to_stem: dict[str, str] = {}
        if inv_p.exists():
            inv = json.loads(inv_p.read_text(encoding="utf-8"))
            for row in inv:
                stem = row["demo_id"]
                self.inventory_by_stem.setdefault(stem, []).append(row)
                if row.get("source_format") == "RAW_DEM_SOURCE2" and row.get("file_sha256"):
                    self.raw_sha256_to_stem[row["file_sha256"].lower()] = stem

        self.miner_done_stems: set[str] = set()
        ms_path = external_miner_state if external_miner_state is not None else OPTIONAL_EXTERNAL_BASELINE_POINTERS["massive_miner_state"]
        if ms_path.exists():
            ms = json.loads(ms_path.read_text(encoding="utf-8"))
            self.miner_done_stems = set(ms.get("done_demos", []))

    @staticmethod
    def _norm_team(name: str) -> str:
        return "".join(ch for ch in (name or "").lower() if ch.isalnum())

    def resolve_overlap(
        self,
        demo_stem: str,
        *,
        demo_sha256: str | None = None,
        duplicate_stem_count_in_catalog: int = 1,
        teams: tuple[str, str] | None = None,
        map_name: str = "de_mirage",
        rounds_played: int | None = None,
    ) -> OverlapResolution:
        """Resolve se uma demo sobrepoe o baseline e aplica Split Lock obrigatorio."""
        if demo_sha256 and demo_sha256.lower() in self.raw_sha256_to_stem:
            matched_stem = self.raw_sha256_to_stem[demo_sha256.lower()]
            orig_split = self.split_by_stem.get(matched_stem)
            if orig_split in {"train", "validation", "test"}:
                return OverlapResolution(
                    demo_stem=demo_stem,
                    overlaps_original_baseline=True,
                    original_baseline_demo_id=matched_stem,
                    original_baseline_split=orig_split,
                    original_baseline_provenance="datasets/mirage_v2/manifests/demo_inventory_v2.json#RAW_DEM_SOURCE2",
                    match_method="SHA256_EXACT",
                    locked_split=orig_split,
                    quarantine_reason=None,
                    split_lock_approved=True,
                )

        in_splits = demo_stem in self.split_by_stem
        in_miner = demo_stem in self.miner_done_stems
        in_inv = demo_stem in self.inventory_by_stem

        if not in_splits and not in_miner and not in_inv:
            return OverlapResolution(
                demo_stem=demo_stem,
                overlaps_original_baseline=False,
                original_baseline_demo_id=None,
                original_baseline_split=None,
                original_baseline_provenance=None,
                match_method="NO_OVERLAP_NOVEL",
                locked_split=None,
                quarantine_reason=None,
                split_lock_approved=True,
            )

        # Ha sobreposicao conhecida ou colisao de nome com o baseline original.
        if duplicate_stem_count_in_catalog > 1:
            # Multiplos match_ids compartilham o mesmo nome de arquivo; sem SHA-256 original
            # da .dem no manifesto V2, verificar se round_count desambigua univocamente.
            return OverlapResolution(
                demo_stem=demo_stem,
                overlaps_original_baseline=True,
                original_baseline_demo_id=demo_stem if in_splits else None,
                original_baseline_split=self.split_by_stem.get(demo_stem),
                original_baseline_provenance="datasets/mirage_v2/canonical_temporal_splits_v1.json",
                match_method="STEM_COLLISION_MULTI_MATCH",
                locked_split=None,
                quarantine_reason="OVERLAP_SPLIT_IDENTITY_UNRESOLVED",
                split_lock_approved=False,
            )

        orig_split = self.split_by_stem.get(demo_stem)
        if orig_split not in {"train", "validation", "test"}:
            # Apareceu em massive_miner_state ou inventory sem mapeamento no split canonico.
            return OverlapResolution(
                demo_stem=demo_stem,
                overlaps_original_baseline=True,
                original_baseline_demo_id=demo_stem if in_inv else None,
                original_baseline_split=None,
                original_baseline_provenance="massive_miner_state_without_canonical_split",
                match_method="IDENTITY_WITHOUT_CANONICAL_SPLIT",
                locked_split=None,
                quarantine_reason="OVERLAP_SPLIT_IDENTITY_UNRESOLVED",
                split_lock_approved=False,
            )

        if map_name.lower() != "de_mirage":
            return OverlapResolution(
                demo_stem=demo_stem,
                overlaps_original_baseline=True,
                original_baseline_demo_id=demo_stem,
                original_baseline_split=orig_split,
                original_baseline_provenance="canonical_temporal_splits_v1.json",
                match_method="MAP_MISMATCH",
                locked_split=None,
                quarantine_reason="OVERLAP_SPLIT_IDENTITY_UNRESOLVED",
                split_lock_approved=False,
            )

        inv_entries = self.inventory_by_stem.get(demo_stem, [])
        identity_signals = ["demo_stem_exact", "map=de_mirage", "canonical_split_unique"]
        if inv_entries and teams:
            t1, t2 = self._norm_team(teams[0]), self._norm_team(teams[1])
            inv_teams = {
                self._norm_team(inv_entries[0].get("ct_team", "")),
                self._norm_team(inv_entries[0].get("tr_team", "")),
            }
            if t1 and t2 and not ({t1, t2} & inv_teams):
                return OverlapResolution(
                    demo_stem=demo_stem,
                    overlaps_original_baseline=True,
                    original_baseline_demo_id=demo_stem,
                    original_baseline_split=orig_split,
                    original_baseline_provenance="canonical_temporal_splits_v1.json",
                    match_method="TEAM_MISMATCH",
                    locked_split=None,
                    quarantine_reason="OVERLAP_SPLIT_IDENTITY_UNRESOLVED",
                    split_lock_approved=False,
                )
            identity_signals.append("teams_consistent")
        if rounds_played is not None:
            identity_signals.append(f"rounds_played={rounds_played}")

        return OverlapResolution(
            demo_stem=demo_stem,
            overlaps_original_baseline=True,
            original_baseline_demo_id=demo_stem,
            original_baseline_split=orig_split,
            original_baseline_provenance="datasets/mirage_v2/canonical_temporal_splits_v1.json",
            match_method="STRONG_IDENTITY:" + "+".join(identity_signals),
            locked_split=orig_split,
            quarantine_reason=None,
            split_lock_approved=True,
        )
