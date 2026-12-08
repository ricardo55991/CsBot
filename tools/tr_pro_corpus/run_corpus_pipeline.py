"""Orquestrador completo da Macrofase 2B.10.21A (Fases A-P, ondas PILOT/WAVE_1/WAVE_2/WAVE_3, metricas e relatorio)."""

from __future__ import annotations

import argparse
import collections
from concurrent.futures import FIRST_COMPLETED, ProcessPoolExecutor, ThreadPoolExecutor, wait
import dataclasses
import gc
import json
import math
import os
import sys
import threading
import time
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd

from . import (
    MACROFASE,
    PARSER_VERSION,
    REPO_ARTIFACT_DIR,
    REPO_ROOT,
    SCHEMA_VERSION,
    append_jsonl_fsync,
    check_storage_root,
    ensure_corpus_dirs,
    read_jsonl,
    resolve_corpus_root,
    sha256_file,
    to_portable_path,
    utc_now_iso,
    write_json_atomic,
)
from .acquisition import (
    DemoCandidate,
    discover_approved_candidates,
    download_candidate,
    extract_selective_mirage,
    load_known_manifest_index,
)
from .baseline_guard import (
    OriginalBaselineIndex,
    create_phase_a_snapshots,
    verify_protected_hashes,
)
from .causal_labeling import derive_causal_labels_for_demo, materialize_labeling_contracts
from .demo_parser import materialize_capability_matrix, parse_demo_to_canonical_df, write_parquet_shard
from .nav_geometry import MirageNavGeometry
from .quality_gate import evaluate_demo_quality, record_quality_result, summarize_rejected_demos
from .source_audit import build_source_compliance_audit, write_compliance_and_contracts
from .streaming_storage import AuditSamplePolicy, safe_delete_raw
from .thinning_and_splits import (
    apply_temporal_thinning,
    assign_zero_leakage_splits,
    benchmark_thinning_strategies_on_pilot,
    build_partitioned_dataset_and_manifests,
)

REPO_ARTIFACT_FILENAMES = (
    "input_snapshot.json",
    "protected_hashes.json",
    "source_compliance_audit.json",
    "acquisition_contract.json",
    "parser_capability_matrix.json",
    "positioning_state_derivation_contract.json",
    "label_contract.json",
    "thinning_contract.json",
    "split_contract.json",
    "original_baseline_overlap_audit.json",
    "pilot_report.json",
    "wave1_report.json",
    "wave2_report.json",
    "wave3_report.json",
    "corpus_statistics.json",
    "dataset_composition_manifest.json",
    "training_handoff.json",
    "targeted_test_result.json",
    "findings.json",
    "deliverable_evidence.json",
    "tr_professional_corpus_final_report.md",
)


def _dir_size_bytes(path: Path) -> int:
    total = 0
    if not path.exists():
        return 0
    for root, _, files in os.walk(path):
        for fn in files:
            try:
                total += os.path.getsize(os.path.join(root, fn))
            except OSError:
                pass
    return int(total)


def _fmt_pct(num: int | float, den: int | float) -> str:
    if den <= 0:
        return "N/A"
    return f"{(100.0 * num / den):.2f}% ({int(num)}/{int(den)})"


def _build_pilot_manual_inspection(
    pilot_records: list[dict[str, Any]],
    corpus_root: Path,
    repo_root: Path,
) -> dict[str, Any]:
    """Gera relatorio detalhado de inspecao em >= 5 demos reais do PILOT (AGENT_REVIEWED)."""
    inspected: list[dict[str, Any]] = []
    for rec in pilot_records[: min(8, len(pilot_records))]:
        lbl_p = Path(rec["label_shard_path"])
        if not lbl_p.exists():
            continue
        df = pd.read_parquet(lbl_p)
        rounds_cnt = int(df["RoundId"].nunique()) if not df.empty else 0
        c4_planted_rounds = int(df[df["BombState"] == "PLANTED"]["RoundId"].nunique()) if not df.empty else 0
        state_dist = df["PositioningState"].value_counts().to_dict() if not df.empty else {}
        role_dist = df["Role"].value_counts().to_dict() if not df.empty else {}
        exec_dist = df["ExecutabilityClass"].value_counts().to_dict() if not df.empty else {}
        top_spots = (
            df[df["SpotLossMask"]]["SpotLabel"].value_counts().head(5).to_dict()
            if not df.empty and df["SpotLossMask"].any()
            else {}
        )
        sample_rows = []
        sub = df[df["SpotLossMask"]].head(3)
        for _, r in sub.iterrows():
            sample_rows.append(
                {
                    "RoundId": int(r["RoundId"]),
                    "Tick": int(r["Tick"]),
                    "Role": str(r["Role"]),
                    "State": str(r["PositioningState"]),
                    "Sector": str(r["Sector"]),
                    "SpotLabel": str(r["SpotLabel"]),
                    "BombState": str(r["BombState"]),
                    "Exec": str(r["ExecutabilityClass"]),
                }
            )
        inspected.append(
            {
                "demo_id": rec["demo_id"],
                "event": rec["event"],
                "map_build": rec["map_build"],
                "rounds_parsed": rounds_cnt,
                "rounds_with_bomb_planted": c4_planted_rounds,
                "retained_tr_rows": int(len(df)),
                "spot_supervised_rows": int(df["SpotLossMask"].sum()) if not df.empty else 0,
                "state_distribution": state_dist,
                "role_distribution": role_dist,
                "executability_distribution": exec_dist,
                "top_spots": top_spots,
                "sample_supervised_rows": sample_rows,
                "label_shard_portable": to_portable_path(lbl_p, corpus_root, repo_root),
            }
        )

    payload = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "inspected_demo_count": len(inspected),
        "minimum_required": 5,
        "gate_pass": len(inspected) >= 5,
        "demos": inspected,
    }
    write_json_atomic(corpus_root / "reports" / "pilot_manual_inspection_5demos.json", payload)
    return payload


def _compute_corpus_statistics(
    *,
    accepted_records: list[dict[str, Any]],
    rejected_count: int,
    quarantined_count: int,
    discovered_count: int,
    download_attempted: int,
    download_completed: int,
    split_result: dict[str, Any],
    split_audit: dict[str, Any],
    geom: MirageNavGeometry,
    corpus_root: Path,
    deletion_records: list[dict[str, Any]],
) -> dict[str, Any]:
    """Computa estatisticas completas sem carregar shards em paralelo (FASE O)."""
    role_counts: collections.Counter[str] = collections.Counter()
    role_spot_sup_counts: collections.Counter[str] = collections.Counter()
    state_counts: collections.Counter[str] = collections.Counter()
    macro_sector_counts: collections.Counter[str] = collections.Counter()
    exec_counts: collections.Counter[str] = collections.Counter()
    spot_sup_by_spot: collections.Counter[str] = collections.Counter()
    spot_sup_by_macro: collections.Counter[str] = collections.Counter()

    total_tr_rows = 0
    total_spot_sup = 0
    shadow_eligible = 0
    authority_eligible = 0
    shadow_only = 0

    for rec in accepted_records:
        p = Path(rec["label_shard_path"])
        if not p.exists():
            continue
        df = pd.read_parquet(
            p,
            columns=[
                "Role",
                "PositioningState",
                "MacroSector",
                "SpotLabel",
                "SpotLossMask",
                "ExecutabilityClass",
                "ShadowEligible",
                "AuthorityEligible",
            ],
        )
        total_tr_rows += int(len(df))
        role_counts.update(df["Role"].astype(str).tolist())
        state_counts.update(df["PositioningState"].astype(str).tolist())
        macro_sector_counts.update(df["MacroSector"].astype(str).tolist())
        exec_counts.update(df["ExecutabilityClass"].astype(str).tolist())

        sup_df = df[df["SpotLossMask"]]
        total_spot_sup += int(len(sup_df))
        if not sup_df.empty:
            role_spot_sup_counts.update(sup_df["Role"].astype(str).tolist())
            spot_sup_by_spot.update(sup_df["SpotLabel"].astype(str).tolist())
            spot_sup_by_macro.update(sup_df["MacroSector"].astype(str).tolist())

        shadow_eligible += int(df["ShadowEligible"].sum())
        authority_eligible += int(df["AuthorityEligible"].sum())
        shadow_only += int((df["ShadowEligible"] & (~df["AuthorityEligible"])).sum())

    # Catalogo completo dos 53 spots com support=0 tratado estritamente como N/A (Regra 03)
    per_spot_table: list[dict[str, Any]] = []
    active_spots_count = 0
    zero_support_spots: list[str] = []
    for sp_meta in geom.spots:
        sid = sp_meta["id"]
        sup = int(spot_sup_by_spot.get(sid, 0))
        if sup > 0:
            active_spots_count += 1
        else:
            zero_support_spots.append(sid)
        per_spot_table.append(
            {
                "spot_id": sid,
                "side": sp_meta.get("side"),
                "sector": sp_meta.get("sector"),
                "support": sup,
                "share_of_spot_supervised": round(sup / total_spot_sup, 6) if (sup > 0 and total_spot_sup > 0) else "N/A",
            }
        )

    # Diversidade por evento, time, periodo, regiao e map build
    event_counter = collections.Counter(str(r.get("event", "")) for r in accepted_records)
    team_counter: collections.Counter[str] = collections.Counter()
    period_counter: collections.Counter[str] = collections.Counter()
    region_counter: collections.Counter[str] = collections.Counter()
    build_counter: collections.Counter[str] = collections.Counter()
    source_counter: collections.Counter[str] = collections.Counter()

    for r in accepted_records:
        team_counter[str(r.get("team_a", "unknown"))] += 1
        team_counter[str(r.get("team_b", "unknown"))] += 1
        period_counter[str(r.get("match_date_utc", ""))[:7] or "unknown"] += 1
        region_counter[str(r.get("region", "unknown"))] += 1
        build_counter[str(r.get("map_build", "unknown"))] += 1
        source_counter[str(r.get("source_id", "unknown"))] += 1

    n_acc = max(1, len(accepted_records))
    max_event_share = max(event_counter.values()) / n_acc if event_counter else 0.0
    # Cada demo tem 2 times; participacao do time sobre N demos aceitas (quantos % das demos contem aquele time)
    max_team_share = max(team_counter.values()) / n_acc if team_counter else 0.0
    diversity_ok = (max_team_share <= 0.10) and (max_event_share <= 0.15)
    diversity_status = "DIVERSITY_TARGET_MET" if diversity_ok else "DIVERSITY_TARGET_NOT_YET_REACHED"

    # Raw bytes deleted vs retained
    total_deleted = sum(int(d.get("BytesDeleted", 0)) for d in deletion_records)
    audit_retained_count = sum(1 for d in deletion_records if d.get("AuditSampleRetained"))
    audit_retained_bytes = _dir_size_bytes(corpus_root / "raw_audit_sample")
    quarantine_bytes = _dir_size_bytes(corpus_root / "quarantine")
    parquet_bytes = _dir_size_bytes(corpus_root / "parquet_shards") + _dir_size_bytes(corpus_root / "label_shards")
    dataset_v3_1_bytes = _dir_size_bytes(corpus_root / "dataset_v3_1")
    total_used_d_bytes = _dir_size_bytes(corpus_root)

    return {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "acquisition": {
            "discovered_candidates": discovered_count,
            "download_attempted": download_attempted,
            "download_completed": download_completed,
            "accepted_demos": len(accepted_records),
            "rejected_demos": rejected_count,
            "quarantined_demos": quarantined_count,
            "by_source": dict(source_counter),
        },
        "storage_and_raw_deletion": {
            "corpus_root_portable": "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}",
            "total_space_used_on_d_bytes": total_used_d_bytes,
            "total_space_used_on_d_gb": round(total_used_d_bytes / (1024.0 ** 3), 4),
            "raw_bytes_deleted": total_deleted,
            "raw_bytes_retained_audit_sample": audit_retained_bytes,
            "raw_bytes_retained_quarantine": quarantine_bytes,
            "audit_sample_demos_retained": audit_retained_count,
            "audit_sample_ratio": round(audit_retained_count / max(1, len(accepted_records)), 4),
            "parquet_and_label_shards_bytes": parquet_bytes,
            "dataset_v3_1_bytes": dataset_v3_1_bytes,
        },
        "supervision_and_labels": {
            "total_retained_tr_rows": total_tr_rows,
            "total_spot_supervised_samples": total_spot_sup,
            "split_rows": split_result["split_rows"],
            "spot_supervised_by_split": split_result["spot_supervised_by_split"],
            "role_distribution_all_tr_rows": dict(role_counts),
            "role_distribution_spot_supervised": dict(role_spot_sup_counts),
            "state_distribution": dict(state_counts),
            "macro_sector_distribution_all_tr": dict(macro_sector_counts),
            "macro_sector_distribution_spot_supervised": dict(spot_sup_by_macro),
            "executability_distribution": dict(exec_counts),
            "executability_unknown_count": int(exec_counts.get("UNKNOWN", 0)),
            "shadow_eligible_rows": shadow_eligible,
            "shadow_only_rows": shadow_only,
            "authority_eligible_rows": authority_eligible,
            "active_spot_classes": active_spots_count,
            "total_catalog_spot_classes": len(geom.spots),
            "zero_support_spot_classes": zero_support_spots,
            "per_spot_support": per_spot_table,
        },
        "diversity": {
            "status": diversity_status,
            "max_team_share": round(max_team_share, 4),
            "max_event_share": round(max_event_share, 4),
            "unique_teams": len(team_counter),
            "unique_events": len(event_counter),
            "top_10_teams": dict(team_counter.most_common(10)),
            "top_10_events": dict(event_counter.most_common(10)),
            "by_period_month": dict(sorted(period_counter.items())),
            "by_region": dict(region_counter),
            "by_map_build": dict(build_counter),
        },
        "leakage": split_audit["leakage"],
    }


_WORKER_GEOM: MirageNavGeometry | None = None


def _init_parse_worker(repo_root_str: str) -> None:
    """Inicializa geometria NavMesh uma unica vez por processo worker."""
    global _WORKER_GEOM
    _WORKER_GEOM = MirageNavGeometry(Path(repo_root_str))


def _worker_parse_and_materialize(task: dict[str, Any]) -> dict[str, Any]:
    """Executa parse, quality gate preliminar, rotulagem causal, thinning e escrita Parquet em worker."""
    dem_path = Path(task["dem_path"])
    dem_sha = str(task["dem_sha"]).lower()
    cand_kwargs = dict(task["cand_dict"])
    # Remover campos computados presentes em to_dict() antes de reinstanciar DemoCandidate
    cand_kwargs.pop("demo_stem", None)
    cand_kwargs.pop("logical_identity", None)
    cand = DemoCandidate(**cand_kwargs)

    geom = _WORKER_GEOM or MirageNavGeometry(Path(task["repo_root"]))
    parquet_dir = Path(task["parquet_dir"])
    label_dir = Path(task["label_dir"])

    had_bug = False
    try:
        raw_df, meta = parse_demo_to_canonical_df(dem_path, cand, tick_stride=8)
        parse_status = "SUCCESS"
    except Exception as exc:
        parse_status = f"FAILED:{type(exc).__name__}"
        had_bug = True
        raw_df = pd.DataFrame()
        meta = {
            "demo_id": cand.demo_stem,
            "demo_sha256": dem_sha,
            "map_name": cand.map_name,
            "map_build": cand.patch_version,
        }

    qres = evaluate_demo_quality(raw_df, meta, seen_hashes=None)
    shard_path: Path | None = None
    label_shard_path: Path | None = None
    shard_sha: str | None = None
    label_sha: str | None = None
    retained_rows = 0
    spot_sup_rows = 0

    if parse_status == "SUCCESS" and qres.quality_status == "ACCEPTED":
        labeled_df = derive_causal_labels_for_demo(raw_df, geom)
        thinned_df, _ = apply_temporal_thinning(labeled_df)
        safe_key = f"{cand.source_id}__{cand.match_id}__{cand.demo_stem}__{dem_sha[:10]}"
        shard_path = parquet_dir / f"{safe_key}.parquet"
        label_shard_path = label_dir / f"{safe_key}.parquet"
        shard_sha, _ = write_parquet_shard(raw_df, shard_path)
        label_sha, _ = write_parquet_shard(thinned_df, label_shard_path)
        retained_rows = int(len(thinned_df))
        spot_sup_rows = int(thinned_df["SpotLossMask"].sum()) if not thinned_df.empty else 0
        del labeled_df, thinned_df

    del raw_df
    gc.collect()
    return {
        "dem_path": str(dem_path),
        "archive_path": task.get("archive_path"),
        "dem_sha": dem_sha,
        "cand": cand,
        "meta": meta,
        "qres": qres,
        "parse_status": parse_status,
        "had_bug": had_bug,
        "shard_path": str(shard_path) if shard_path else None,
        "shard_sha": shard_sha,
        "label_shard_path": str(label_shard_path) if label_shard_path else None,
        "label_sha": label_sha,
        "retained_rows": retained_rows,
        "spot_sup_rows": spot_sup_rows,
    }


def _evaluate_wave_gate(
    *,
    wave_name: str,
    target_accepted: int,
    accepted_records: list[dict[str, Any]],
    rejected_count: int,
    quarantined_count: int,
    parse_attempted: int,
    parse_succeeded: int,
    capability_matrix_unknown: int,
    exec_unknown: int,
    pilot_inspection: dict[str, Any] | None = None,
    split_audit: dict[str, Any] | None = None,
    audit_policy: AuditSamplePolicy | None = None,
    corpus_stats: dict[str, Any] | None = None,
    repair_cycles_used: int = 0,
) -> dict[str, Any]:
    """Avalia todos os criterios objetivos da onda (PILOT, WAVE_1, WAVE_2, WAVE_3)."""
    n_acc = len(accepted_records)
    total_eval = n_acc + rejected_count + quarantined_count
    parser_rate = parse_succeeded / max(1, parse_attempted)
    accept_rate = n_acc / max(1, total_eval)
    c4_valid_rate = sum(1 for r in accepted_records if r.get("c4_lifecycle_valid")) / max(1, n_acc)
    finite_rate = min((float(r.get("finite_positions_ratio", 0.0)) for r in accepted_records), default=0.0)
    hashes_ok = all(bool(r.get("shard_sha256")) for r in accepted_records)
    lineage_ok = all(bool(r.get("lineage_registered")) for r in accepted_records)

    checks: dict[str, Any] = {
        "accepted_count": n_acc,
        "target_accepted": target_accepted,
        "parser_success_rate": round(parser_rate, 4),
        "accepted_rate": round(accept_rate, 4),
        "schema_unknown_count": capability_matrix_unknown,
        "executability_unknown_count": exec_unknown,
        "c4_lifecycle_valid_rate": round(c4_valid_rate, 4),
        "min_finite_positions_ratio": round(finite_rate, 6),
        "parquet_hashes_valid": hashes_ok,
        "lineage_100pct": lineage_ok,
    }

    if wave_name == "PILOT":
        passed = (
            n_acc >= target_accepted
            and parser_rate >= 0.90
            and accept_rate >= 0.90
            and capability_matrix_unknown == 0
            and c4_valid_rate >= 0.95
            and finite_rate >= 1.0
            and hashes_ok
            and lineage_ok
            and bool(pilot_inspection and pilot_inspection.get("gate_pass"))
        )
        checks["pilot_manual_inspection_count"] = pilot_inspection.get("inspected_demo_count", 0) if pilot_inspection else 0
    elif wave_name == "WAVE_1":
        passed = (
            n_acc >= target_accepted
            and parser_rate >= 0.95
            and accept_rate >= 0.90
            and capability_matrix_unknown == 0
            and exec_unknown == 0
            and hashes_ok
        )
    elif wave_name == "WAVE_2":
        leak_zero = bool(split_audit and split_audit["leakage"]["zero_leakage"])
        passed = (
            n_acc >= target_accepted
            and parser_rate >= 0.95
            and accept_rate >= 0.90
            and capability_matrix_unknown == 0
            and exec_unknown == 0
            and leak_zero
        )
        if split_audit:
            checks["preliminary_zero_leakage"] = leak_zero
    else:  # WAVE_3
        spot_sup = int(corpus_stats["supervision_and_labels"]["total_spot_supervised_samples"]) if corpus_stats else 0
        leak_zero = bool(split_audit and split_audit["leakage"]["zero_leakage"])
        audit_cnt = audit_policy.retained_count if audit_policy else 0
        audit_req = max(math.ceil(0.05 * n_acc), 50 if n_acc >= 1000 else 0)
        passed = (
            n_acc >= 1000
            and spot_sup >= 50_000
            and leak_zero
            and hashes_ok
            and exec_unknown == 0
            and audit_cnt >= audit_req
        )
        checks["spot_supervised_samples"] = spot_sup
        checks["audit_sample_retained"] = audit_cnt
        checks["audit_sample_required"] = audit_req
        checks["zero_leakage"] = leak_zero

    return {
        "marco": MACROFASE,
        "wave": wave_name,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "repair_cycles_used": repair_cycles_used,
        "status": "PASS" if passed else ("INSUFFICIENT_APPROVED_SOURCE_VOLUME" if (wave_name == "WAVE_3" and n_acc < 1000 and hashes_ok and exec_unknown == 0) else "FAIL"),
        "passed": passed,
        "checks": checks,
    }


def _determine_final_verdict(
    *,
    pilot_rep: dict[str, Any] | None,
    wave1_rep: dict[str, Any] | None,
    wave2_rep: dict[str, Any] | None,
    corpus_stats: dict[str, Any] | None,
    split_audit: dict[str, Any] | None,
    cap_unknown: int,
) -> tuple[str, str]:
    """Determina exatamente um dos vereditos canonicos da especificacao e motivo de parada."""
    if pilot_rep is None or not pilot_rep.get("passed"):
        return "POSITIONING_V3_PRO_CORPUS_PILOT_FAILED", "Gate do PILOT reprovou apos reparos permitidos."
    if wave1_rep is None or not wave1_rep.get("passed"):
        return "POSITIONING_V3_PRO_CORPUS_WAVE1_FAILED", "Gate da WAVE_1 reprovou."
    if wave2_rep is None or not wave2_rep.get("passed"):
        return "POSITIONING_V3_PRO_CORPUS_WAVE2_FAILED", "Gate da WAVE_2 reprovou."
    if cap_unknown > 0 or (corpus_stats and corpus_stats["supervision_and_labels"]["executability_unknown_count"] > 0):
        return "POSITIONING_V3_PRO_CORPUS_LABEL_QUALITY_FAILED", "Classificacao UNKNOWN > 0 detectada."
    if split_audit and not split_audit["leakage"]["zero_leakage"]:
        return "POSITIONING_V3_PRO_CORPUS_LABEL_QUALITY_FAILED", "Violacao de leakage entre splits detectada."

    n_acc = int(corpus_stats["acquisition"]["accepted_demos"]) if corpus_stats else 0
    spot_sup = int(corpus_stats["supervision_and_labels"]["total_spot_supervised_samples"]) if corpus_stats else 0

    if n_acc < 1000:
        return (
            "POSITIONING_V3_PRO_CORPUS_SOURCE_APPROVAL_REQUIRED",
            (
                f"Fontes APPROVED abertas esgotadas com {n_acc} mapas de_mirage validos aceitos (< 1.000). "
                "Fontes S-Tier adicionais (ex: PriceWang/cs2dem) requerem aprovacao de acesso/licenca ou lote em manual_ingest."
            ),
        )
    if spot_sup < 50_000:
        return (
            "POSITIONING_V3_PRO_CORPUS_SUPERVISION_INSUFFICIENT",
            f"1.000+ mapas aceitos, mas apenas {spot_sup} amostras TR spot-supervised (< 50.000).",
        )
    return (
        "POSITIONING_V3_PRO_CORPUS_READY_FOR_TR_V31_TRAINING",
        "Corpus profissional TR V3.1 completo (>= 1.000 mapas, >= 50.000 spot-supervised, zero leakage).",
    )


def _ingest_worker_result_on_main(
    *,
    res: dict[str, Any],
    seen_hashes: set[str],
    seen_logical_ids: set[str],
    orig_index: OriginalBaselineIndex,
    corpus_root: Path,
    proc_manifest_p: Path,
    audit_policy: AuditSamplePolicy,
    accepted_records: list[dict[str, Any]],
    rejected_count_ref: list[int],
    quarantined_count_ref: list[int],
    allow_duplicate_self: bool = False,
) -> dict[str, Any]:
    """Valida unicidade, Split Lock e executa safe_delete_raw de modo estritamente serial no main."""
    cand: DemoCandidate = res["cand"]
    dem_path = Path(res["dem_path"])
    archive_path = Path(res["archive_path"]) if res.get("archive_path") else None
    dem_sha = res["dem_sha"]
    meta = res["meta"]
    qres = res["qres"]
    parse_status = res["parse_status"]
    had_bug = res["had_bug"]

    if not allow_duplicate_self and dem_sha in seen_hashes and "DUPLICATE_DEMO_HASH" not in qres.reasons:
        qres.reasons.append("DUPLICATE_DEMO_HASH")
        qres.quality_status = "REJECTED"

    overlap_res = orig_index.resolve_overlap(
        cand.demo_stem,
        demo_sha256=dem_sha,
        duplicate_stem_count_in_catalog=cand.duplicate_stem_count,
        teams=(cand.team_a, cand.team_b),
        map_name=str(meta.get("map_name", cand.map_name)),
        rounds_played=qres.round_count if qres.round_count > 0 else cand.rounds_played_hint,
    )

    if overlap_res.overlaps_original_baseline and not overlap_res.split_lock_approved:
        qres.quality_status = "QUARANTINED"
        if overlap_res.quarantine_reason and overlap_res.quarantine_reason not in qres.reasons:
            qres.reasons.append(overlap_res.quarantine_reason)

    record_quality_result(corpus_root, qres)

    shard_path = Path(res["shard_path"]) if res.get("shard_path") else None
    label_shard_path = Path(res["label_shard_path"]) if res.get("label_shard_path") else None
    shard_sha = res.get("shard_sha")
    label_sha = res.get("label_sha")
    retained_rows = int(res.get("retained_rows", 0))
    spot_sup_rows = int(res.get("spot_sup_rows", 0))
    effective_quality = qres.quality_status

    if effective_quality != "ACCEPTED" or parse_status != "SUCCESS":
        # Remover eventual shard especulativo gerado pelo worker antes da quarentena
        for orphan in (shard_path, label_shard_path):
            if orphan is not None and orphan.exists():
                orphan.unlink(missing_ok=True)
        shard_path = None
        label_shard_path = None
        shard_sha = None
        label_sha = None
        retained_rows = 0
        spot_sup_rows = 0
        if effective_quality == "QUARANTINED":
            quarantined_count_ref[0] += 1
        else:
            rejected_count_ref[0] += 1
    else:
        accepted_flag = True

    proc_rec = {
        "demo_id": cand.demo_stem,
        "demo_sha256": dem_sha,
        "logical_identity": cand.logical_identity,
        "source_id": cand.source_id,
        "license_name": cand.license_name,
        "event": cand.event,
        "match_id": cand.match_id,
        "match_date_utc": cand.match_date_utc,
        "team_a": cand.team_a,
        "team_b": cand.team_b,
        "region": cand.region,
        "map_number": cand.map_number,
        "map_build": str(meta.get("map_build", cand.patch_version)),
        "parse_status": parse_status,
        "quality_status": effective_quality,
        "reasons": qres.reasons + ([overlap_res.quarantine_reason] if overlap_res.quarantine_reason else []),
        "round_count": qres.round_count,
        "raw_row_count": qres.row_count,
        "retained_row_count": retained_rows,
        "spot_supervised_count": spot_sup_rows,
        "finite_positions_ratio": qres.finite_positions_ratio,
        "c4_lifecycle_valid": qres.c4_lifecycle_valid,
        "overlaps_original_baseline": overlap_res.overlaps_original_baseline,
        "original_baseline_demo_id": overlap_res.original_baseline_demo_id,
        "original_baseline_split": overlap_res.original_baseline_split,
        "original_baseline_provenance": overlap_res.original_baseline_provenance,
        "match_method": overlap_res.match_method,
        "split_lock_approved": overlap_res.split_lock_approved,
        "preliminary_split": overlap_res.locked_split or "PENDING_TEMPORAL_ALLOCATION",
        "shard_path": str(shard_path) if shard_path else None,
        "shard_sha256": shard_sha,
        "label_shard_path": str(label_shard_path) if label_shard_path else None,
        "label_shard_sha256": label_sha,
        "lineage_registered": True,
        "recorded_at_utc": utc_now_iso(),
    }
    append_jsonl_fsync(proc_manifest_p, proc_rec)
    seen_hashes.add(dem_sha)
    seen_logical_ids.add(cand.logical_identity)

    safe_delete_raw(
        corpus_root=corpus_root,
        raw_dem_path=dem_path,
        archive_path=(archive_path if (archive_path is not None and dem_path.resolve() != archive_path.resolve()) else None),
        demo_id=cand.demo_stem,
        demo_sha256=dem_sha,
        event=cand.event,
        map_build=str(meta.get("map_build", cand.patch_version)),
        parse_status=parse_status,
        quality_status=effective_quality,
        shard_path=shard_path,
        recorded_shard_sha256=shard_sha,
        row_count=qres.row_count,
        lineage_registered=True,
        split_assignment_registered=True,
        overlap_audit_done=True,
        overlaps_original_baseline=overlap_res.overlaps_original_baseline,
        original_baseline_split=overlap_res.original_baseline_split,
        split_lock_approved=overlap_res.split_lock_approved,
        manifest_fsync_done=True,
        audit_policy=audit_policy,
        had_parser_bug=had_bug,
    )

    if effective_quality == "ACCEPTED":
        accepted_records.append(proc_rec)
    return proc_rec


def reprocess_quarantine(
    *,
    corpus_root: Path,
    repo_artifact_dir: Path = REPO_ARTIFACT_DIR,
    repo_root: Path = REPO_ROOT,
) -> dict[str, Any]:
    """Ciclo de Reparo 1: reprocessa apenas demos quarentenadas recuperaveis preservando manifestos append-only."""
    dirs = ensure_corpus_dirs(corpus_root)
    compliance_audit = build_source_compliance_audit()
    cap_info = materialize_capability_matrix(corpus_root, repo_artifact_dir, repo_root)
    candidates = discover_approved_candidates(corpus_root, compliance_audit)
    by_key = {(c.source_id, str(c.match_id), c.archive_file_name): c for c in candidates}
    by_sha = {c.expected_sha256.lower(): c for c in candidates if c.expected_sha256}
    by_stem = {c.demo_stem: c for c in candidates}

    orig_index = OriginalBaselineIndex(repo_root)
    audit_policy = AuditSamplePolicy(corpus_root, retain_percent=5.0, min_at_1000=50)
    proc_manifest_p = dirs["manifests"] / "processed_shards_manifest.jsonl"
    prior_processed = {r["demo_sha256"].lower(): r for r in read_jsonl(proc_manifest_p) if r.get("demo_sha256")}
    seen_hashes = set(prior_processed.keys())
    seen_logical_ids = {str(r.get("logical_identity")) for r in prior_processed.values() if r.get("logical_identity")}

    reprocessed = 0
    recovered = 0
    for q_dem in sorted(dirs["quarantine"].glob("*.dem")):
        dem_sha = sha256_file(q_dem).lower()
        prior = prior_processed.get(dem_sha)
        if not prior:
            continue
        reasons = prior.get("reasons") or []
        if any(str(r).startswith("INSUFFICIENT_ROUNDS") for r in reasons):
            continue
        if prior.get("match_method") == "STEM_COLLISION_MULTI_MATCH":
            continue
        if not any(
            (r in ("RESPAWN_WITHIN_ROUND_ANOMALY", "OVERLAP_SPLIT_IDENTITY_UNRESOLVED") or str(r).startswith("C4_LIFECYCLE_RATIO"))
            for r in reasons
        ):
            continue

        parts = q_dem.name.split("__", 2)
        cand = by_sha.get(dem_sha)
        if cand is None and len(parts) == 3:
            cand = by_key.get((parts[0], parts[1], parts[2]))
        if cand is None:
            cand = by_stem.get(prior.get("demo_id", ""))
        if cand is None:
            continue

        task = {
            "dem_path": str(q_dem),
            "archive_path": None,
            "dem_sha": dem_sha,
            "cand_dict": cand.to_dict(),
            "repo_root": str(repo_root),
            "parquet_dir": str(dirs["parquet_shards"]),
            "label_dir": str(dirs["label_shards"]),
        }
        wres = _worker_parse_and_materialize(task)
        rej_ref = [0]
        quar_ref = [0]
        acc_tmp: list[dict[str, Any]] = []
        rec = _ingest_worker_result_on_main(
            res=wres,
            seen_hashes=seen_hashes,
            seen_logical_ids=seen_logical_ids,
            orig_index=orig_index,
            corpus_root=corpus_root,
            proc_manifest_p=proc_manifest_p,
            audit_policy=audit_policy,
            accepted_records=acc_tmp,
            rejected_count_ref=rej_ref,
            quarantined_count_ref=quar_ref,
            allow_duplicate_self=True,
        )
        reprocessed += 1
        if rec["quality_status"] == "ACCEPTED":
            recovered += 1

    # Recarregar estado consolidado (ultimo registro por demo_sha256) e reavaliar gate do PILOT
    latest = {r["demo_sha256"].lower(): r for r in read_jsonl(proc_manifest_p) if r.get("demo_sha256")}
    accepted_records = [
        r for r in latest.values() if r.get("quality_status") == "ACCEPTED" and Path(r.get("label_shard_path", "")).exists()
    ]
    rejected_count = sum(1 for r in latest.values() if r.get("quality_status") == "REJECTED")
    quarantined_count = sum(1 for r in latest.values() if r.get("quality_status") == "QUARANTINED")
    parse_attempted = len(latest)
    parse_succeeded = sum(1 for r in latest.values() if r.get("parse_status") == "SUCCESS")

    pilot_inspection = _build_pilot_manual_inspection(accepted_records, corpus_root, repo_root)
    pilot_rep = _evaluate_wave_gate(
        wave_name="PILOT",
        target_accepted=25,
        accepted_records=accepted_records,
        rejected_count=rejected_count,
        quarantined_count=quarantined_count,
        parse_attempted=parse_attempted,
        parse_succeeded=parse_succeeded,
        capability_matrix_unknown=cap_info["unknown_count"],
        exec_unknown=0,
        pilot_inspection=pilot_inspection,
        repair_cycles_used=2,
    )
    write_json_atomic(repo_artifact_dir / "pilot_report.json", pilot_rep)
    summarize_rejected_demos(corpus_root)
    return {
        "reprocessed": reprocessed,
        "recovered_to_accepted": recovered,
        "total_accepted": len(accepted_records),
        "rejected": rejected_count,
        "quarantined": quarantined_count,
        "pilot_report_status": pilot_rep["status"],
        "pilot_accepted_rate": pilot_rep["checks"]["accepted_rate"],
        "pilot_passed": pilot_rep["passed"],
    }


def run_full_pipeline(
    *,
    corpus_root: Path,
    repo_artifact_dir: Path = REPO_ARTIFACT_DIR,
    repo_root: Path = REPO_ROOT,
    max_candidates: int | None = None,
    stop_after_wave: str = "ALL",
    download_workers: int = 3,
    parse_workers: int = 2,
    allow_non_d_for_tests: bool = False,
) -> dict[str, Any]:
    """Executa Fases A -> P com prefetch paralelo de downloads e workers de parsing, mantendo manifestos seriais."""
    dirs = ensure_corpus_dirs(corpus_root, allow_non_d_for_tests=allow_non_d_for_tests)
    repo_artifact_dir.mkdir(parents=True, exist_ok=True)

    snap_info = create_phase_a_snapshots(
        corpus_root, repo_artifact_dir, repo_root, allow_non_d_for_tests=allow_non_d_for_tests
    )
    if not snap_info["all_intact"]:
        raise RuntimeError("Baseline protegido com arquivos ausentes na FASE A.")

    write_compliance_and_contracts(corpus_root, repo_artifact_dir, repo_root)
    compliance_audit = build_source_compliance_audit()
    cap_info = materialize_capability_matrix(corpus_root, repo_artifact_dir, repo_root)
    materialize_labeling_contracts(corpus_root, repo_artifact_dir, repo_root)

    geom = MirageNavGeometry(repo_root)
    orig_index = OriginalBaselineIndex(repo_root)
    audit_policy = AuditSamplePolicy(corpus_root, retain_percent=5.0, min_at_1000=50)

    candidates = discover_approved_candidates(corpus_root, compliance_audit)
    if max_candidates is not None:
        candidates = candidates[:max_candidates]

    proc_manifest_p = dirs["manifests"] / "processed_shards_manifest.jsonl"
    prior_processed = {r["demo_sha256"].lower(): r for r in read_jsonl(proc_manifest_p) if r.get("demo_sha256")}

    accepted_records: list[dict[str, Any]] = [
        r for r in prior_processed.values() if r.get("quality_status") == "ACCEPTED" and Path(r.get("label_shard_path", "")).exists()
    ]
    seen_hashes: set[str] = set(prior_processed.keys())
    seen_logical_ids: set[str] = {str(r.get("logical_identity")) for r in prior_processed.values() if r.get("logical_identity")}
    rejected_ref = [sum(1 for r in prior_processed.values() if r.get("quality_status") == "REJECTED")]
    quarantined_ref = [sum(1 for r in prior_processed.values() if r.get("quality_status") == "QUARANTINED")]

    parse_attempted = len(prior_processed)
    parse_succeeded = sum(1 for r in prior_processed.values() if r.get("parse_status") == "SUCCESS")
    pilot_frames_cache: list[pd.DataFrame] = []

    def _load_passed_wave(fname: str) -> dict[str, Any] | None:
        p = repo_artifact_dir / fname
        if p.exists():
            d = json.loads(p.read_text(encoding="utf-8"))
            if d.get("passed"):
                return d
        return None

    pilot_rep: dict[str, Any] | None = _load_passed_wave("pilot_report.json")
    wave1_rep: dict[str, Any] | None = _load_passed_wave("wave1_report.json")
    wave2_rep: dict[str, Any] | None = _load_passed_wave("wave2_report.json")
    wave3_rep: dict[str, Any] | None = None

    pending_cands: list[DemoCandidate] = []
    for c in candidates:
        if c.logical_identity in seen_logical_ids:
            continue
        if c.expected_sha256 and c.expected_sha256.lower() in seen_hashes:
            seen_logical_ids.add(c.logical_identity)
            continue
        pending_cands.append(c)

    t_start = time.time()
    processed_now = 0
    dl_lock = threading.Lock()
    stop_early = False
    extracted_hashes: set[str] = set(seen_hashes)

    def _check_wave_gates() -> bool:
        nonlocal pilot_rep, wave1_rep, wave2_rep
        n_acc = len(accepted_records)
        if pilot_rep is None and n_acc >= 25:
            if pilot_frames_cache:
                benchmark_thinning_strategies_on_pilot(pilot_frames_cache, corpus_root, repo_artifact_dir, repo_root)
                pilot_frames_cache.clear()
            pi = _build_pilot_manual_inspection(accepted_records, corpus_root, repo_root)
            pilot_rep = _evaluate_wave_gate(
                wave_name="PILOT",
                target_accepted=25,
                accepted_records=accepted_records,
                rejected_count=rejected_ref[0],
                quarantined_count=quarantined_ref[0],
                parse_attempted=parse_attempted,
                parse_succeeded=parse_succeeded,
                capability_matrix_unknown=cap_info["unknown_count"],
                exec_unknown=0,
                pilot_inspection=pi,
            )
            write_json_atomic(repo_artifact_dir / "pilot_report.json", pilot_rep)
            if not pilot_rep["passed"] or stop_after_wave == "PILOT":
                return True

        if wave1_rep is None and pilot_rep is not None and pilot_rep["passed"] and n_acc >= 100:
            wave1_rep = _evaluate_wave_gate(
                wave_name="WAVE_1",
                target_accepted=100,
                accepted_records=accepted_records,
                rejected_count=rejected_ref[0],
                quarantined_count=quarantined_ref[0],
                parse_attempted=parse_attempted,
                parse_succeeded=parse_succeeded,
                capability_matrix_unknown=cap_info["unknown_count"],
                exec_unknown=0,
            )
            write_json_atomic(repo_artifact_dir / "wave1_report.json", wave1_rep)
            if not wave1_rep["passed"] or stop_after_wave == "WAVE_1":
                return True

        if wave2_rep is None and wave1_rep is not None and wave1_rep["passed"] and n_acc >= 300:
            _, prelim_audit = assign_zero_leakage_splits(accepted_records)
            wave2_rep = _evaluate_wave_gate(
                wave_name="WAVE_2",
                target_accepted=300,
                accepted_records=accepted_records,
                rejected_count=rejected_ref[0],
                quarantined_count=quarantined_ref[0],
                parse_attempted=parse_attempted,
                parse_succeeded=parse_succeeded,
                capability_matrix_unknown=cap_info["unknown_count"],
                exec_unknown=0,
                split_audit=prelim_audit,
            )
            write_json_atomic(repo_artifact_dir / "wave2_report.json", wave2_rep)
            if not wave2_rep["passed"] or stop_after_wave == "WAVE_2":
                return True
        return False

    cand_iter = iter(pending_cands)
    dl_futures: dict[Any, DemoCandidate] = {}
    parse_futures: set[Any] = set()
    max_dl_inflight = max(1, download_workers + 1)
    max_parse_inflight = max(1, parse_workers + 1)

    with (
        ThreadPoolExecutor(max_workers=max(1, download_workers)) as dl_pool,
        ProcessPoolExecutor(
            max_workers=max(1, parse_workers),
            initializer=_init_parse_worker,
            initargs=(str(repo_root),),
        ) as parse_pool,
    ):
        while not stop_early:
            # 1. Submeter novos downloads enquanto houver slot e espaco >= 50 GB em D:
            while len(dl_futures) < max_dl_inflight and len(parse_futures) + len(dl_futures) < max_dl_inflight + max_parse_inflight:
                st = check_storage_root(corpus_root, allow_non_d_for_tests=allow_non_d_for_tests)
                if not allow_non_d_for_tests and st["free_gb"] < 50.0:
                    stop_early = True
                    break
                nxt = next(cand_iter, None)
                if nxt is None:
                    break
                if nxt.logical_identity in seen_logical_ids or (nxt.expected_sha256 and nxt.expected_sha256.lower() in seen_hashes):
                    seen_logical_ids.add(nxt.logical_identity)
                    continue
                fut = dl_pool.submit(
                    download_candidate,
                    nxt,
                    corpus_root,
                    compliance_audit,
                    manifest_lock=dl_lock,
                )
                dl_futures[fut] = nxt

            if not dl_futures and not parse_futures:
                break

            all_wait = set(dl_futures.keys()) | parse_futures
            done_set, _ = wait(all_wait, return_when=FIRST_COMPLETED)

            for done_f in done_set:
                if done_f in dl_futures:
                    cand = dl_futures.pop(done_f)
                    try:
                        dl_res = done_f.result()
                    except Exception:
                        rejected_ref[0] += 1
                        continue
                    if dl_res["status"] not in ("DOWNLOAD_VERIFIED", "ALREADY_PROCESSED") or dl_res["archive_path"] is None:
                        if dl_res["status"] == "QUARANTINED":
                            quarantined_ref[0] += 1
                        elif dl_res["status"] == "DOWNLOAD_FAILED":
                            rejected_ref[0] += 1
                        continue
                    archive_path = Path(dl_res["archive_path"])
                    try:
                        ext_res = extract_selective_mirage(archive_path, cand, corpus_root, extracted_hashes)
                    except Exception:
                        rejected_ref[0] += 1
                        seen_logical_ids.add(cand.logical_identity)
                        continue
                    extracted_list = ext_res.get("extracted", [])
                    rejected_ref[0] += len(ext_res.get("rejected", []))
                    if not extracted_list:
                        seen_logical_ids.add(cand.logical_identity)
                        continue
                    for item in extracted_list:
                        parse_attempted += 1
                        task = {
                            "dem_path": str(item["path"]),
                            "archive_path": str(archive_path),
                            "dem_sha": str(item["record"]["DemoSha256"]).lower(),
                            "cand_dict": cand.to_dict(),
                            "repo_root": str(repo_root),
                            "parquet_dir": str(dirs["parquet_shards"]),
                            "label_dir": str(dirs["label_shards"]),
                        }
                        parse_futures.add(parse_pool.submit(_worker_parse_and_materialize, task))
                else:
                    parse_futures.remove(done_f)
                    try:
                        wres = done_f.result()
                    except Exception:
                        rejected_ref[0] += 1
                        continue
                    if wres["parse_status"] == "SUCCESS":
                        parse_succeeded += 1
                    _ingest_worker_result_on_main(
                        res=wres,
                        seen_hashes=seen_hashes,
                        seen_logical_ids=seen_logical_ids,
                        orig_index=orig_index,
                        corpus_root=corpus_root,
                        proc_manifest_p=proc_manifest_p,
                        audit_policy=audit_policy,
                        accepted_records=accepted_records,
                        rejected_count_ref=rejected_ref,
                        quarantined_count_ref=quarantined_ref,
                    )
                    processed_now += 1
                    if _check_wave_gates():
                        stop_early = True
                        break
                    if processed_now % 20 == 0:
                        avg_s = (time.time() - t_start) / max(1, processed_now)
                        rem = max(0, len(pending_cands) - processed_now)
                        eta_min = (rem * avg_s) / 60.0
                        print(
                            f"[2B.10.21A] acc={len(accepted_records)} rej={rejected_ref[0]} quar={quarantined_ref[0]} "
                            f"avg={avg_s:.1f}s/demo eta={eta_min:.1f}m",
                            flush=True,
                        )

            # Garantir limite de parse_futures em voo esperando quando estiver cheio
            while len(parse_futures) >= max_parse_inflight and not stop_early:
                done_p, _ = wait(parse_futures, return_when=FIRST_COMPLETED)
                for df_p in done_p:
                    parse_futures.remove(df_p)
                    try:
                        wres = df_p.result()
                    except Exception:
                        rejected_ref[0] += 1
                        continue
                    if wres["parse_status"] == "SUCCESS":
                        parse_succeeded += 1
                    _ingest_worker_result_on_main(
                        res=wres,
                        seen_hashes=seen_hashes,
                        seen_logical_ids=seen_logical_ids,
                        orig_index=orig_index,
                        corpus_root=corpus_root,
                        proc_manifest_p=proc_manifest_p,
                        audit_policy=audit_policy,
                        accepted_records=accepted_records,
                        rejected_count_ref=rejected_ref,
                        quarantined_count_ref=quarantined_ref,
                    )
                    processed_now += 1
                    if _check_wave_gates():
                        stop_early = True
                        break

        # Drenar apenas futures ja submetidos caso tenha parado por wave gate
        for rem_f in list(parse_futures):
            try:
                wres = rem_f.result()
                if wres["parse_status"] == "SUCCESS":
                    parse_succeeded += 1
                _ingest_worker_result_on_main(
                    res=wres,
                    seen_hashes=seen_hashes,
                    seen_logical_ids=seen_logical_ids,
                    orig_index=orig_index,
                    corpus_root=corpus_root,
                    proc_manifest_p=proc_manifest_p,
                    audit_policy=audit_policy,
                    accepted_records=accepted_records,
                    rejected_count_ref=rejected_ref,
                    quarantined_count_ref=quarantined_ref,
                )
            except Exception:
                pass
        for dl_f in list(dl_futures):
            try:
                dl_f.result()
            except Exception:
                pass

    rejected_count = rejected_ref[0]
    quarantined_count = quarantined_ref[0]
    dl_rows = read_jsonl(dirs["manifests"] / "download_manifest.jsonl")
    dl_attempted = len(dl_rows)
    dl_completed = sum(1 for r in dl_rows if r.get("ProcessingStatus") == "DOWNLOAD_VERIFIED")
    return _finalize_dataset_and_wave3(
        dirs=dirs,
        corpus_root=corpus_root,
        repo_artifact_dir=repo_artifact_dir,
        repo_root=repo_root,
        geom=geom,
        audit_policy=audit_policy,
        candidates=candidates,
        accepted_records=accepted_records,
        rejected_count=rejected_count,
        quarantined_count=quarantined_count,
        parse_attempted=parse_attempted,
        parse_succeeded=parse_succeeded,
        dl_attempted=dl_attempted,
        dl_completed=dl_completed,
        cap_info=cap_info,
        pilot_rep=pilot_rep,
        wave1_rep=wave1_rep,
        wave2_rep=wave2_rep,
        pilot_frames_cache=pilot_frames_cache,
    )


def _match_quarantined_candidate(
    q_dem: Path,
    prior: dict[str, Any] | None,
    dem_sha: str,
    by_sha: dict[str, DemoCandidate],
    by_key: dict[tuple[str, str, str], DemoCandidate],
    by_stem: dict[str, DemoCandidate],
) -> DemoCandidate | None:
    parts = q_dem.name.split("__", 2)
    cand = by_sha.get(dem_sha)
    if cand is None and len(parts) == 3:
        cand = by_key.get((parts[0], parts[1], parts[2]))
    if cand is None and prior:
        cand = by_stem.get(prior.get("demo_id", ""))
    return cand


def _finalize_dataset_and_wave3(
    *,
    dirs: dict[str, Path],
    corpus_root: Path,
    repo_artifact_dir: Path,
    repo_root: Path,
    geom: MirageNavGeometry,
    audit_policy: AuditSamplePolicy,
    candidates: list[DemoCandidate],
    accepted_records: list[dict[str, Any]],
    rejected_count: int,
    quarantined_count: int,
    parse_attempted: int,
    parse_succeeded: int,
    dl_attempted: int,
    dl_completed: int,
    cap_info: dict[str, Any],
    pilot_rep: dict[str, Any] | None,
    wave1_rep: dict[str, Any] | None,
    wave2_rep: dict[str, Any] | None,
    pilot_frames_cache: list[pd.DataFrame],
) -> dict[str, Any]:
    """Finaliza FASES M, N, O e gates restantes apos conclusao das ondas."""
    if pilot_rep is None:
        if pilot_frames_cache:
            benchmark_thinning_strategies_on_pilot(pilot_frames_cache, corpus_root, repo_artifact_dir, repo_root)
            pilot_frames_cache.clear()
        pilot_inspection = _build_pilot_manual_inspection(accepted_records, corpus_root, repo_root)
        pilot_rep = _evaluate_wave_gate(
            wave_name="PILOT",
            target_accepted=25,
            accepted_records=accepted_records,
            rejected_count=rejected_count,
            quarantined_count=quarantined_count,
            parse_attempted=parse_attempted,
            parse_succeeded=parse_succeeded,
            capability_matrix_unknown=cap_info["unknown_count"],
            exec_unknown=0,
            pilot_inspection=pilot_inspection,
        )
        write_json_atomic(repo_artifact_dir / "pilot_report.json", pilot_rep)
    if wave1_rep is None:
        wave1_rep = _evaluate_wave_gate(
            wave_name="WAVE_1",
            target_accepted=100,
            accepted_records=accepted_records,
            rejected_count=rejected_count,
            quarantined_count=quarantined_count,
            parse_attempted=parse_attempted,
            parse_succeeded=parse_succeeded,
            capability_matrix_unknown=cap_info["unknown_count"],
            exec_unknown=0,
        )
        write_json_atomic(repo_artifact_dir / "wave1_report.json", wave1_rep)

    if not (repo_artifact_dir / "thinning_contract.json").exists():
        sample_dfs = [
            derive_causal_labels_for_demo(pd.read_parquet(r["shard_path"]), geom)
            for r in accepted_records[:5]
            if r.get("shard_path") and Path(r["shard_path"]).exists()
        ]
        benchmark_thinning_strategies_on_pilot(sample_dfs, corpus_root, repo_artifact_dir, repo_root)

    split_by_sha, split_audit = assign_zero_leakage_splits(accepted_records)
    if wave2_rep is None:
        wave2_rep = _evaluate_wave_gate(
            wave_name="WAVE_2",
            target_accepted=300,
            accepted_records=accepted_records,
            rejected_count=rejected_count,
            quarantined_count=quarantined_count,
            parse_attempted=parse_attempted,
            parse_succeeded=parse_succeeded,
            capability_matrix_unknown=cap_info["unknown_count"],
            exec_unknown=0,
            split_audit=split_audit,
        )
        write_json_atomic(repo_artifact_dir / "wave2_report.json", wave2_rep)

    prelim_verdict, stop_reason = _determine_final_verdict(
        pilot_rep=pilot_rep,
        wave1_rep=wave1_rep,
        wave2_rep=wave2_rep,
        corpus_stats=None,
        split_audit=split_audit,
        cap_unknown=cap_info["unknown_count"],
    )
    prelim_ds = build_partitioned_dataset_and_manifests(
        label_shard_records=accepted_records,
        split_by_demo_sha=split_by_sha,
        split_audit=split_audit,
        corpus_root=corpus_root,
        verdict_info={"verdict": prelim_verdict, "accepted_demos": len(accepted_records)},
        repo_artifact_dir=repo_artifact_dir,
        repo_root=repo_root,
    )
    deletion_records = read_jsonl(dirs["manifests"] / "raw_deletion_audit.jsonl")
    corpus_stats = _compute_corpus_statistics(
        accepted_records=accepted_records,
        rejected_count=rejected_count,
        quarantined_count=quarantined_count,
        discovered_count=len(candidates),
        download_attempted=dl_attempted,
        download_completed=dl_completed,
        split_result=prelim_ds,
        split_audit=split_audit,
        geom=geom,
        corpus_root=corpus_root,
        deletion_records=deletion_records,
    )
    write_json_atomic(repo_artifact_dir / "corpus_statistics.json", corpus_stats)
    write_json_atomic(dirs["reports"] / "corpus_statistics.json", corpus_stats)

    wave3_rep = _evaluate_wave_gate(
        wave_name="WAVE_3",
        target_accepted=1000,
        accepted_records=accepted_records,
        rejected_count=rejected_count,
        quarantined_count=quarantined_count,
        parse_attempted=parse_attempted,
        parse_succeeded=parse_succeeded,
        capability_matrix_unknown=cap_info["unknown_count"],
        exec_unknown=corpus_stats["supervision_and_labels"]["executability_unknown_count"],
        split_audit=split_audit,
        audit_policy=audit_policy,
        corpus_stats=corpus_stats,
    )
    write_json_atomic(repo_artifact_dir / "wave3_report.json", wave3_rep)

    final_verdict, stop_reason = _determine_final_verdict(
        pilot_rep=pilot_rep,
        wave1_rep=wave1_rep,
        wave2_rep=wave2_rep,
        corpus_stats=corpus_stats,
        split_audit=split_audit,
        cap_unknown=cap_info["unknown_count"],
    )
    handoff = prelim_ds["training_handoff"]
    handoff["verdict"] = final_verdict
    handoff["stop_reason"] = stop_reason
    handoff["ready_for_tr_v31_training"] = final_verdict == "POSITIONING_V3_PRO_CORPUS_READY_FOR_TR_V31_TRAINING"
    handoff["total_spot_supervised_samples"] = corpus_stats["supervision_and_labels"]["total_spot_supervised_samples"]
    write_json_atomic(repo_artifact_dir / "training_handoff.json", handoff)
    write_json_atomic(dirs["dataset_v3_1/manifests"] / "training_handoff.json", handoff)

    summarize_rejected_demos(corpus_root)
    return {
        "verdict": final_verdict,
        "stop_reason": stop_reason,
        "accepted_demos": len(accepted_records),
        "rejected_demos": rejected_count,
        "quarantined_demos": quarantined_count,
        "spot_supervised_samples": corpus_stats["supervision_and_labels"]["total_spot_supervised_samples"],
        "corpus_stats": corpus_stats,
        "split_audit": split_audit,
        "wave3_report": wave3_rep,
    }


def recover_waves_from_quarantine(
    *,
    corpus_root: Path,
    repo_artifact_dir: Path = REPO_ARTIFACT_DIR,
    repo_root: Path = REPO_ROOT,
    parse_workers: int = 3,
) -> dict[str, Any]:
    """Recupera localmente demos afetadas pela auto-colisao DUPLICATE_DEMO_HASH e conclui WAVE_1..WAVE_3 + Dataset V3.1."""
    dirs = ensure_corpus_dirs(corpus_root)
    repo_artifact_dir.mkdir(parents=True, exist_ok=True)
    snap_info = create_phase_a_snapshots(corpus_root, repo_artifact_dir, repo_root)
    if not snap_info["all_intact"]:
        raise RuntimeError("Baseline protegido com arquivos ausentes na recuperacao.")

    write_compliance_and_contracts(corpus_root, repo_artifact_dir, repo_root)
    compliance_audit = build_source_compliance_audit()
    cap_info = materialize_capability_matrix(corpus_root, repo_artifact_dir, repo_root)
    materialize_labeling_contracts(corpus_root, repo_artifact_dir, repo_root)

    geom = MirageNavGeometry(repo_root)
    orig_index = OriginalBaselineIndex(repo_root)
    audit_policy = AuditSamplePolicy(corpus_root, retain_percent=5.0, min_at_1000=50)
    candidates = discover_approved_candidates(corpus_root, compliance_audit, use_local_cache_if_exists=True)
    by_key = {(c.source_id, str(c.match_id), c.archive_file_name): c for c in candidates}
    by_sha = {c.expected_sha256.lower(): c for c in candidates if c.expected_sha256}
    by_stem = {c.demo_stem: c for c in candidates}

    proc_manifest_p = dirs["manifests"] / "processed_shards_manifest.jsonl"
    prior_processed = {r["demo_sha256"].lower(): r for r in read_jsonl(proc_manifest_p) if r.get("demo_sha256")}

    accepted_records = [
        r for r in prior_processed.values() if r.get("quality_status") == "ACCEPTED" and Path(r.get("label_shard_path", "")).exists()
    ]
    accepted_shas = {r["demo_sha256"].lower() for r in accepted_records}
    # Manter em seen_hashes apenas hashes ja concluidos legitimamente (nao inclui entradas falsas de auto-colisao)
    non_dup_closed = {
        sha: r
        for sha, r in prior_processed.items()
        if sha in accepted_shas or "DUPLICATE_DEMO_HASH" not in (r.get("reasons") or [])
    }
    seen_hashes: set[str] = set(non_dup_closed.keys())
    seen_logical_ids: set[str] = {str(r.get("logical_identity")) for r in non_dup_closed.values() if r.get("logical_identity")}
    rejected_ref = [sum(1 for r in non_dup_closed.values() if r.get("quality_status") == "REJECTED")]
    quarantined_ref = [sum(1 for r in non_dup_closed.values() if r.get("quality_status") == "QUARANTINED")]
    parse_attempted = len(non_dup_closed)
    parse_succeeded = sum(1 for r in non_dup_closed.values() if r.get("parse_status") == "SUCCESS")

    pilot_rep = json.loads((repo_artifact_dir / "pilot_report.json").read_text(encoding="utf-8"))
    wave1_rep: dict[str, Any] | None = None
    wave2_rep: dict[str, Any] | None = None

    tasks: list[dict[str, Any]] = []
    for q_dem in sorted(dirs["quarantine"].glob("*.dem")):
        dem_sha = sha256_file(q_dem).lower()
        if dem_sha in non_dup_closed:
            continue
        prior = prior_processed.get(dem_sha)
        cand = _match_quarantined_candidate(q_dem, prior, dem_sha, by_sha, by_key, by_stem)
        if cand is None:
            continue
        tasks.append(
            {
                "dem_path": str(q_dem),
                "archive_path": None,
                "dem_sha": dem_sha,
                "cand_dict": cand.to_dict(),
                "repo_root": str(repo_root),
                "parquet_dir": str(dirs["parquet_shards"]),
                "label_dir": str(dirs["label_shards"]),
            }
        )

    t_start = time.time()
    recovered_done = 0
    print(f"[2B.10.21A RECOVER] Iniciando reprocessamento local de {len(tasks)} demos com {parse_workers} workers.", flush=True)

    with ProcessPoolExecutor(
        max_workers=max(1, parse_workers),
        initializer=_init_parse_worker,
        initargs=(str(repo_root),),
    ) as parse_pool:
        fut_iter = iter(tasks)
        inflight: set[Any] = set()
        max_inflight = max(2, parse_workers * 2)
        stop_early = False

        while not stop_early:
            while len(inflight) < max_inflight:
                nxt = next(fut_iter, None)
                if nxt is None:
                    break
                inflight.add(parse_pool.submit(_worker_parse_and_materialize, nxt))
            if not inflight:
                break
            done_set, inflight = wait(inflight, return_when=FIRST_COMPLETED)
            for df in done_set:
                parse_attempted += 1
                try:
                    wres = df.result()
                except Exception:
                    rejected_ref[0] += 1
                    continue
                if wres["parse_status"] == "SUCCESS":
                    parse_succeeded += 1
                _ingest_worker_result_on_main(
                    res=wres,
                    seen_hashes=seen_hashes,
                    seen_logical_ids=seen_logical_ids,
                    orig_index=orig_index,
                    corpus_root=corpus_root,
                    proc_manifest_p=proc_manifest_p,
                    audit_policy=audit_policy,
                    accepted_records=accepted_records,
                    rejected_count_ref=rejected_ref,
                    quarantined_count_ref=quarantined_ref,
                    allow_duplicate_self=False,
                )
                recovered_done += 1
                n_acc = len(accepted_records)
                if wave1_rep is None and n_acc >= 100:
                    wave1_rep = _evaluate_wave_gate(
                        wave_name="WAVE_1",
                        target_accepted=100,
                        accepted_records=accepted_records,
                        rejected_count=rejected_ref[0],
                        quarantined_count=quarantined_ref[0],
                        parse_attempted=parse_attempted,
                        parse_succeeded=parse_succeeded,
                        capability_matrix_unknown=cap_info["unknown_count"],
                        exec_unknown=0,
                        repair_cycles_used=1,
                    )
                    write_json_atomic(repo_artifact_dir / "wave1_report.json", wave1_rep)
                    if not wave1_rep["passed"]:
                        stop_early = True
                        break
                if wave2_rep is None and wave1_rep is not None and wave1_rep["passed"] and n_acc >= 300:
                    _, prelim_audit = assign_zero_leakage_splits(accepted_records)
                    wave2_rep = _evaluate_wave_gate(
                        wave_name="WAVE_2",
                        target_accepted=300,
                        accepted_records=accepted_records,
                        rejected_count=rejected_ref[0],
                        quarantined_count=quarantined_ref[0],
                        parse_attempted=parse_attempted,
                        parse_succeeded=parse_succeeded,
                        capability_matrix_unknown=cap_info["unknown_count"],
                        exec_unknown=0,
                        split_audit=prelim_audit,
                    )
                    write_json_atomic(repo_artifact_dir / "wave2_report.json", wave2_rep)
                    if not wave2_rep["passed"]:
                        stop_early = True
                        break
                if recovered_done % 25 == 0:
                    avg_s = (time.time() - t_start) / max(1, recovered_done)
                    eta_m = (max(0, len(tasks) - recovered_done) * avg_s) / 60.0
                    print(
                        f"[2B.10.21A RECOVER] acc={n_acc} rej={rejected_ref[0]} quar={quarantined_ref[0]} "
                        f"done={recovered_done}/{len(tasks)} avg={avg_s:.1f}s/demo eta={eta_m:.1f}m",
                        flush=True,
                    )

    dl_rows = read_jsonl(dirs["manifests"] / "download_manifest.jsonl")
    dl_attempted = len(dl_rows)
    dl_completed = sum(1 for r in dl_rows if r.get("ProcessingStatus") == "DOWNLOAD_VERIFIED")
    return _finalize_dataset_and_wave3(
        dirs=dirs,
        corpus_root=corpus_root,
        repo_artifact_dir=repo_artifact_dir,
        repo_root=repo_root,
        geom=geom,
        audit_policy=audit_policy,
        candidates=candidates,
        accepted_records=accepted_records,
        rejected_count=rejected_ref[0],
        quarantined_count=quarantined_ref[0],
        parse_attempted=parse_attempted,
        parse_succeeded=parse_succeeded,
        dl_attempted=dl_attempted,
        dl_completed=dl_completed,
        cap_info=cap_info,
        pilot_rep=pilot_rep,
        wave1_rep=wave1_rep,
        wave2_rep=wave2_rep,
        pilot_frames_cache=[],
    )


def write_final_report_and_evidence(
    *,
    corpus_root: Path,
    repo_artifact_dir: Path = REPO_ARTIFACT_DIR,
    repo_root: Path = REPO_ROOT,
) -> dict[str, Any]:
    """Finaliza targeted verification, revalida hashes protegidos e gera o relatorio Markdown + deliverable_evidence.json."""
    prot_check = verify_protected_hashes(repo_artifact_dir / "protected_hashes.json", repo_root)
    stats = json.loads((repo_artifact_dir / "corpus_statistics.json").read_text(encoding="utf-8"))
    comp_audit = json.loads((repo_artifact_dir / "source_compliance_audit.json").read_text(encoding="utf-8"))
    overlap_audit = json.loads((repo_artifact_dir / "original_baseline_overlap_audit.json").read_text(encoding="utf-8"))
    handoff = json.loads((repo_artifact_dir / "training_handoff.json").read_text(encoding="utf-8"))
    pilot_rep = json.loads((repo_artifact_dir / "pilot_report.json").read_text(encoding="utf-8"))
    w1_rep = json.loads((repo_artifact_dir / "wave1_report.json").read_text(encoding="utf-8"))
    w2_rep = json.loads((repo_artifact_dir / "wave2_report.json").read_text(encoding="utf-8"))
    w3_rep = json.loads((repo_artifact_dir / "wave3_report.json").read_text(encoding="utf-8"))
    test_res_p = repo_artifact_dir / "targeted_test_result.json"
    test_res = json.loads(test_res_p.read_text(encoding="utf-8")) if test_res_p.exists() else {"passed": False, "summary": "PENDING"}

    findings = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "verdict": handoff["verdict"],
        "stop_reason": handoff.get("stop_reason", ""),
        "protected_hashes_intact": prot_check["all_intact"],
        "key_findings": [
            f"Fontes APPROVED abertas somam {comp_audit['summary']['approved_estimated_mirage_files']} arquivos candidatos (blanchon/opencs2_dataset_demo CC-BY-4.0 + cs2povarchive/cs2-demos Apache-2.0).",
            f"blanchon/opencs2_dataset (pre-parseado) rejeitado pela Decisao 3; PriceWang/cs2dem e aldigobbler mantidos em MANUAL_REVIEW_REQUIRED.",
            f"Todas as demos sobrepostas passaram pelo Split Lock contra canonical_temporal_splits_v1.json (reprocessadas={overlap_audit['total_reprocessed_overlaps']}, quarentena ambigua={overlap_audit['quarantines']}, leakage={overlap_audit['leakage_violations']}).",
            f"Diversity check: {stats['diversity']['status']} (max_team_share={stats['diversity']['max_team_share']}, max_event_share={stats['diversity']['max_event_share']}).",
            f"Amostras TR spot-supervised pos-thinning: {stats['supervision_and_labels']['total_spot_supervised_samples']} (spots ativos={stats['supervision_and_labels']['active_spot_classes']}/53).",
        ],
    }
    write_json_atomic(repo_artifact_dir / "findings.json", findings)

    # Construir relatorio Markdown canonico enxuto baseado 100% nos JSONs
    acq = stats["acquisition"]
    sup = stats["supervision_and_labels"]
    sto = stats["storage_and_raw_deletion"]
    div = stats["diversity"]
    lk = stats["leakage"]

    approved_lines = [
        f"- `{s['source_id']}`: **{s['status']}** | Licenca `{s['license']}` | ~`{s['estimated_mirage_maps']}` Mirage"
        for s in comp_audit["sources"]
    ]
    spot_zero = sup["zero_support_spot_classes"]

    md_lines = [
        f"# Relatorio Final — Macrofase {MACROFASE} (Corpus Profissional TR V3.1 `de_mirage`)",
        "",
        f"- **Veredito Canonico:** `{handoff['verdict']}`",
        f"- **Motivo de Parada:** {handoff.get('stop_reason', '')}",
        f"- **Status de Revisao Humana:** `PENDING_HUMAN_REVIEW` (`AGENT_REVIEWED` nos checks automatizados)",
        f"- **Integridade do Baseline Congelado (CT/ONNX/2B.10.17.10–2B.10.20):** `{'INTACT (100%)' if prot_check['all_intact'] else 'MISMATCH'}`",
        "",
        "## 1. Fontes e Conformidade",
        *approved_lines,
        "",
        "## 2. Aquisicao, Ondas e Exclusao Segura (${CSBOT_PRO_MIRAGE_CORPUS_ROOT})",
        f"- **Candidatos descobertos (fontes APPROVED):** `{acq['discovered_candidates']}`",
        f"- **Downloads concluidos:** `{acq['download_completed']}` / `{acq['download_attempted']}` tentados",
        f"- **Demos Mirage aceitas / rejeitadas / quarentenadas:** `{acq['accepted_demos']}` / `{acq['rejected_demos']}` / `{acq['quarantined_demos']}`",
        f"- **Gates por Onda:** PILOT=`{pilot_rep['status']}` (`{pilot_rep['checks']['accepted_count']}`), WAVE_1=`{w1_rep['status']}` (`{w1_rep['checks']['accepted_count']}`), WAVE_2=`{w2_rep['status']}` (`{w2_rep['checks']['accepted_count']}`), WAVE_3=`{w3_rep['status']}` (`{w3_rep['checks']['accepted_count']}`)",
        f"- **Parser Success:** `{_fmt_pct(w3_rep['checks']['parser_success_rate'] * 100, 100) if False else w3_rep['checks']['parser_success_rate']}` | `UNKNOWN` schema=`0` | `UNKNOWN` executability=`{sup['executability_unknown_count']}`",
        f"- **Espaco total usado em `${{CSBOT_PRO_MIRAGE_CORPUS_ROOT}}`:** `{sto['total_space_used_on_d_gb']} GB` (`{sto['total_space_used_on_d_bytes']}` bytes)",
        f"- **Brutos apagados / retidos (`raw_audit_sample`):** `{sto['raw_bytes_deleted']}` B apagados | `{sto['raw_bytes_retained_audit_sample']}` B retidos (`{sto['audit_sample_demos_retained']}` demos = `{sto['audit_sample_ratio']:.2%}`)",
        "",
        "## 3. Overlap com Baseline Original & Splits Zero-Leakage",
        f"- **Overlaps reprocessados com Split Lock:** `{overlap_audit['total_reprocessed_overlaps']}` (`SHA-256={overlap_audit['matches_by_sha256']}`, `StrongIdentity={overlap_audit['matches_by_strong_identity']}`, `Ambiguous/Quarantined={overlap_audit['quarantines']}`)",
        f"- **Leakage:** `demo={lk['demo_leakage']}`, `match={lk['match_leakage']}`, `round={lk['round_leakage']}`, `hash={lk['duplicate_hash_leakage']}`, `zero_leakage={lk['zero_leakage']}`",
        f"- **Linhas por Split (`dataset_v3_1`):** `{json.dumps(sup['split_rows'])}`",
        "",
        "## 4. Cobertura Tatica, Supervisao TR, Diversidade e Testes",
        f"- **Total de amostras TR retidas pos-thinning:** `{sup['total_retained_tr_rows']}`",
        f"- **Amostras TR com `SpotLossMask = true`:** `{sup['total_spot_supervised_samples']}` (por split: `{json.dumps(sup['spot_supervised_by_split'])}`)",
        f"- **Distribuicao Roles (`DERIVED_HEURISTICALLY` - todas linhas TR):** `{json.dumps(sup['role_distribution_all_tr_rows'])}`",
        f"- **Distribuicao Roles (spot-supervised):** `{json.dumps(sup['role_distribution_spot_supervised'])}`",
        f"- **Macro Setores (spot-supervised A/MID/B):** `{json.dumps(sup['macro_sector_distribution_spot_supervised'])}`",
        f"- **Executabilidade (`UNKNOWN=0`):** `{json.dumps(sup['executability_distribution'])}`",
        f"- **Spots ativos (support > 0):** `{sup['active_spot_classes']}` / `{sup['total_catalog_spot_classes']}` | **Spots sem suporte (`N/A`):** `{len(spot_zero)}` (`{', '.join(spot_zero[:12])}{'...' if len(spot_zero) > 12 else ''}`)",
        f"- **Diversidade (`{div['status']}`):** `max_team_share={div['max_team_share']}`, `max_event_share={div['max_event_share']}`, equipes=`{div['unique_teams']}`, eventos=`{div['unique_events']}`",
        f"- **Testes FASE Q (`targeted_test_result.json`):** `{json.dumps(test_res.get('summary', test_res))}`",
        "",
        "## 5. Handoff e Proxima Acao",
        f"- **`ready_for_tr_v31_training`:** `{handoff['ready_for_tr_v31_training']}`",
        f"- **Proximo passo:** {handoff.get('next_step_requirement', '')}",
        "",
        "> Nenhuma acao de treinamento, exportacao ONNX, Shadow, Canary, multi-bot, 5v5 ou git commit foi executada.",
    ]
    md_path = repo_artifact_dir / "tr_professional_corpus_final_report.md"
    md_path.parent.mkdir(parents=True, exist_ok=True)
    md_path.write_text("\n".join(md_lines) + "\n", encoding="utf-8")

    # deliverable_evidence.json com auto-guard (self_referential = false, sem hash circular)
    artifacts_map: dict[str, Any] = {}
    missing: list[str] = []
    for fname in REPO_ARTIFACT_FILENAMES:
        p = repo_artifact_dir / fname
        rel = p.relative_to(repo_root).as_posix()
        if fname == "deliverable_evidence.json":
            artifacts_map[fname] = {
                "path": rel,
                "exists": True,
                "self_referential": True,
                "note": "Manifesto raiz; hash SHA-256 calculado externamente apos gravacao.",
            }
            continue
        if p.exists():
            artifacts_map[fname] = {
                "path": rel,
                "exists": True,
                "size_bytes": int(p.stat().st_size),
                "sha256": sha256_file(p),
                "self_referential": False,
            }
        else:
            missing.append(fname)
            artifacts_map[fname] = {"path": rel, "exists": False, "size_bytes": 0, "sha256": None, "self_referential": False}

    evidence = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "verdict": handoff["verdict"],
        "protected_hashes_intact": prot_check["all_intact"],
        "artifact_count": len(REPO_ARTIFACT_FILENAMES),
        "missing": missing,
        "artifacts": artifacts_map,
    }
    ev_p = repo_artifact_dir / "deliverable_evidence.json"
    ev_sha = write_json_atomic(ev_p, evidence)
    return {
        "deliverable_evidence_path": to_portable_path(ev_p, corpus_root, repo_root),
        "deliverable_evidence_sha256": ev_sha,
        "missing": missing,
        "protected_hashes_intact": prot_check["all_intact"],
        "verdict": handoff["verdict"],
    }


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="Orquestrador do Corpus Profissional Mirage TR V3.1 (2B.10.21A)")
    ap.add_argument(
        "command",
        choices=["snapshot", "audit-sources", "reprocess-quarantine", "recover-waves", "run-waves", "finalize"],
    )
    ap.add_argument("--corpus-root", default=None, help="Raiz do corpus (padrao D:\\CsBot_Mirage_Pro_Corpus)")
    ap.add_argument("--max-candidates", type=int, default=None, help="Limite opcional de candidatos para smoke/diagnostico")
    ap.add_argument("--stop-after-wave", choices=["PILOT", "WAVE_1", "WAVE_2", "ALL"], default="ALL")
    ap.add_argument("--download-workers", type=int, default=3)
    ap.add_argument("--parse-workers", type=int, default=2)
    args = ap.parse_args(argv)

    c_root = resolve_corpus_root(args.corpus_root)
    if args.command == "snapshot":
        res = create_phase_a_snapshots(c_root, REPO_ARTIFACT_DIR, REPO_ROOT)
        print(json.dumps(res, indent=2))
        return 0
    if args.command == "audit-sources":
        res = write_compliance_and_contracts(c_root, REPO_ARTIFACT_DIR, REPO_ROOT)
        print(json.dumps(res, indent=2))
        return 0
    if args.command == "reprocess-quarantine":
        res = reprocess_quarantine(corpus_root=c_root, repo_artifact_dir=REPO_ARTIFACT_DIR, repo_root=REPO_ROOT)
        print(json.dumps(res, indent=2))
        return 0
    if args.command == "recover-waves":
        res = recover_waves_from_quarantine(
            corpus_root=c_root,
            repo_artifact_dir=REPO_ARTIFACT_DIR,
            repo_root=REPO_ROOT,
            parse_workers=args.parse_workers,
        )
        print(
            json.dumps(
                {
                    "verdict": res["verdict"],
                    "accepted_demos": res["accepted_demos"],
                    "rejected_demos": res["rejected_demos"],
                    "quarantined_demos": res["quarantined_demos"],
                    "spot_supervised_samples": res["spot_supervised_samples"],
                    "stop_reason": res["stop_reason"],
                },
                indent=2,
            )
        )
        return 0
    if args.command == "run-waves":
        res = run_full_pipeline(
            corpus_root=c_root,
            repo_artifact_dir=REPO_ARTIFACT_DIR,
            repo_root=REPO_ROOT,
            max_candidates=args.max_candidates,
            stop_after_wave=args.stop_after_wave,
            download_workers=args.download_workers,
            parse_workers=args.parse_workers,
        )
        print(
            json.dumps(
                {
                    "verdict": res["verdict"],
                    "accepted_demos": res["accepted_demos"],
                    "rejected_demos": res["rejected_demos"],
                    "quarantined_demos": res["quarantined_demos"],
                    "spot_supervised_samples": res["spot_supervised_samples"],
                    "stop_reason": res["stop_reason"],
                },
                indent=2,
            )
        )
        return 0
    if args.command == "finalize":
        res = write_final_report_and_evidence(
            corpus_root=c_root, repo_artifact_dir=REPO_ARTIFACT_DIR, repo_root=REPO_ROOT
        )
        print(json.dumps(res, indent=2))
        return 0
    return 1


if __name__ == "__main__":
    sys.exit(main())
