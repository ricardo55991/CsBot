"""FASES L, M, N: Temporal thinning, splits zero-leakage (com Split Lock), dataset V3.1 e composicao logica."""

from __future__ import annotations

import json
import math
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pyarrow as pa
import pyarrow.parquet as pq

from . import (
    MACROFASE,
    REPO_ARTIFACT_DIR,
    REPO_ROOT,
    sha256_file,
    to_portable_path,
    utc_now_iso,
    write_json_atomic,
)

SHARD_MAX_ROWS = 120_000


def apply_temporal_thinning(
    df: pd.DataFrame,
    *,
    strategy: str = "hybrid_transition_motion_dwell_hardneg",
    tick_rate_hz: float = 64.0,
) -> tuple[pd.DataFrame, dict[str, Any]]:
    """FASE L: Thinning preservando integralmente transicoes, dwell, C4, dano, role, setor e hard negatives."""
    if df.empty:
        return df.copy(), {
            "strategy": strategy,
            "original_row_count": 0,
            "retained_row_count": 0,
            "thinning_ratio": 1.0,
            "retained_events": 0,
            "dropped_duplicates": 0,
        }

    work = df.sort_values(["RoundId", "SlotOrStableDemoPlayerId", "Tick"], kind="mergesort").reset_index(drop=True)
    # Filtrar somente linhas TR vivas para o corpus TR V3.1 (preservando metadado de contagem original)
    orig_n = int(len(work))
    tr_mask = (work["Side"] == "TR") & work["IsAlive"]
    work = work[tr_mask].reset_index(drop=True)
    if work.empty:
        return work, {
            "strategy": strategy,
            "original_row_count": orig_n,
            "retained_row_count": 0,
            "thinning_ratio": 0.0,
            "retained_events": 0,
            "dropped_duplicates": orig_n,
        }

    n = len(work)
    keep = np.zeros(n, dtype=bool)
    critical_events_count = 0

    motion_interval_ticks = int(round(0.5 * tick_rate_hz))   # 2 Hz durante movimento continuo
    dwell_interval_ticks = int(round(1.0 * tick_rate_hz))    # 1 Hz durante STAGING/HOLD estavel
    fixed_interval_ticks = int(round(0.5 * tick_rate_hz))

    rounds = work["RoundId"].to_numpy()
    slots = work["SlotOrStableDemoPlayerId"].to_numpy()
    ticks = work["Tick"].to_numpy(dtype=np.int64)
    states = work["PositioningState"].astype(str).to_numpy()
    spots = work["SpotLabel"].astype(str).to_numpy()
    roles = work["Role"].astype(str).to_numpy()
    sectors = work["Sector"].astype(str).to_numpy()
    c4st = work["BombState"].astype(str).to_numpy()
    has_c4 = work["HasC4"].to_numpy(dtype=bool)
    is_plant = work["IsPlanting"].to_numpy(dtype=bool)
    has_cnt = work["HasContact"].to_numpy(dtype=bool)
    dmg = work["TookDamageRecently"].to_numpy(dtype=bool)
    spot_mask = work["SpotLossMask"].to_numpy(dtype=bool)
    spd = work["Speed2D"].to_numpy(dtype=np.float64)

    last_kept_tick: dict[tuple[int, int], int] = {}
    for i in range(n):
        key = (int(rounds[i]), int(slots[i]))
        is_traj_start = i == 0 or (int(rounds[i - 1]), int(slots[i - 1])) != key
        is_traj_end = i == n - 1 or (int(rounds[i + 1]), int(slots[i + 1])) != key

        is_critical = is_traj_start or is_traj_end
        if not is_traj_start:
            if (
                states[i] != states[i - 1]
                or spots[i] != spots[i - 1]
                or roles[i] != roles[i - 1]
                or sectors[i] != sectors[i - 1]
                or c4st[i] != c4st[i - 1]
                or has_c4[i] != has_c4[i - 1]
                or is_plant[i] != is_plant[i - 1]
                or spot_mask[i] != spot_mask[i - 1]
                or (has_cnt[i] and not has_cnt[i - 1])
                or (dmg[i] and not dmg[i - 1])
            ):
                is_critical = True

        # Fim de dwell: quando proximo tick da trajetoria muda de spot/estado
        if not is_traj_end and (states[i] != states[i + 1] or spots[i] != spots[i + 1]):
            is_critical = True

        if is_critical:
            keep[i] = True
            last_kept_tick[key] = int(ticks[i])
            critical_events_count += 1
            continue

        if strategy == "state_transition":
            continue
        elif strategy == "fixed_interval":
            interval = fixed_interval_ticks
        elif strategy == "dwell_representative":
            interval = dwell_interval_ticks if states[i] in ("STAGING", "HOLD") else motion_interval_ticks * 2
        elif strategy == "motion_adaptive":
            interval = motion_interval_ticks if spd[i] >= 80.0 else dwell_interval_ticks
        else:
            # hybrid_transition_motion_dwell_hardneg: preserva hard negatives em CLEARANCE proximo de spots
            if states[i] == "CLEARANCE" and work["NearestSpotId"].iat[i] != "N/A":
                interval = motion_interval_ticks
            elif states[i] in ("STAGING", "HOLD"):
                interval = dwell_interval_ticks
            else:
                interval = motion_interval_ticks

        prev_tk = last_kept_tick.get(key, -10**9)
        if int(ticks[i]) - prev_tk >= interval:
            keep[i] = True
            last_kept_tick[key] = int(ticks[i])

    out = work[keep].sort_values(["RoundId", "Tick", "SlotOrStableDemoPlayerId"], kind="mergesort").reset_index(drop=True)
    retained_n = int(len(out))
    return out, {
        "strategy": strategy,
        "original_row_count": orig_n,
        "tr_alive_row_count": int(n),
        "retained_row_count": retained_n,
        "thinning_ratio": round(retained_n / max(1, orig_n), 6),
        "retained_events": critical_events_count,
        "dropped_duplicates": int(n - retained_n),
    }


def benchmark_thinning_strategies_on_pilot(
    pilot_frames: list[pd.DataFrame],
    corpus_root: Path,
    repo_artifact_dir: Path | None = None,
    repo_root: Path | None = None,
) -> dict[str, Any]:
    """Compara as 5 estrategias exigidas na FASE L sobre as demos do PILOT e registra thinning_contract.json."""
    r_root = (repo_root or REPO_ROOT).resolve()
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    strategies = [
        "fixed_interval",
        "state_transition",
        "motion_adaptive",
        "dwell_representative",
        "hybrid_transition_motion_dwell_hardneg",
    ]
    benchmarks: dict[str, Any] = {}
    for st in strategies:
        orig_sum = 0
        tr_sum = 0
        ret_sum = 0
        spot_sup_sum = 0
        ev_sum = 0
        for df in pilot_frames:
            th, st_meta = apply_temporal_thinning(df, strategy=st)
            orig_sum += st_meta["original_row_count"]
            tr_sum += st_meta["tr_alive_row_count"]
            ret_sum += st_meta["retained_row_count"]
            ev_sum += st_meta["retained_events"]
            if not th.empty:
                spot_sup_sum += int(th["SpotLossMask"].sum())
        benchmarks[st] = {
            "original_rows": orig_sum,
            "tr_alive_rows": tr_sum,
            "retained_rows": ret_sum,
            "thinning_ratio_vs_tr": round(ret_sum / max(1, tr_sum), 6),
            "retained_critical_events": ev_sum,
            "spot_supervised_retained": spot_sup_sum,
        }

    contract = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "selected_strategy": "hybrid_transition_motion_dwell_hardneg",
        "parameters": {
            "motion_interval_s": 0.5,
            "dwell_interval_s": 1.0,
            "preserves_100pct_transitions": True,
            "preserves_hard_negatives": True,
            "never_duplicates_frames": True,
        },
        "pilot_comparison": benchmarks,
    }
    p_repo = art_dir / "thinning_contract.json"
    p_d = corpus_root / "dataset_v3_1" / "schemas" / "thinning_contract.json"
    write_json_atomic(p_repo, contract)
    write_json_atomic(p_d, contract)
    return {"path": to_portable_path(p_repo, corpus_root, r_root), "comparison": benchmarks}


def assign_zero_leakage_splits(records: list[dict[str, Any]]) -> tuple[dict[str, str], dict[str, Any]]:
    """FASE M + Decisao 2: Split Lock obrigatorio para overlaps e splits temporais por (Event, MatchId, DemoId) para ineditas."""
    # Primeiro bloquear qualquer demo ambigua de overlap antes de atribuir split
    eligible: list[dict[str, Any]] = []
    quarantined_overlap: list[dict[str, Any]] = []
    split_by_demo_sha: dict[str, str] = {}

    overlap_audit_rows: list[dict[str, Any]] = []
    match_locked: dict[str, str] = {}
    event_first_split: dict[str, str] = {}

    # 1. Processar todas as demos com Split Lock primeiro para congelar MatchIds sobrepostos
    for rec in records:
        sha = str(rec["demo_sha256"]).lower()
        overlaps = bool(rec.get("overlaps_original_baseline"))
        orig_split = rec.get("original_baseline_split")
        lock_ok = bool(rec.get("split_lock_approved"))
        if overlaps:
            if not lock_ok or orig_split not in {"train", "validation", "test"}:
                quarantined_overlap.append(rec)
                overlap_audit_rows.append(
                    {
                        "demo_id": rec["demo_id"],
                        "demo_sha256": sha,
                        "status": "OVERLAP_SPLIT_IDENTITY_UNRESOLVED",
                        "original_split": orig_split,
                        "assigned_split": "quarantine",
                        "match_method": rec.get("match_method"),
                    }
                )
                continue
            split_by_demo_sha[sha] = orig_split
            match_locked[str(rec["match_id"])] = orig_split
            eligible.append(rec)
            overlap_audit_rows.append(
                {
                    "demo_id": rec["demo_id"],
                    "demo_sha256": sha,
                    "status": "RESOLVED_LOCKED",
                    "original_split": orig_split,
                    "assigned_split": orig_split,
                    "match_method": rec.get("match_method"),
                    "original_baseline_demo_id": rec.get("original_baseline_demo_id"),
                }
            )

    # 2. Alocar demos 100% ineditas por ordem temporal + agrupamento estrito por (Event, MatchId)
    novel = [r for r in records if not r.get("overlaps_original_baseline")]
    novel_sorted = sorted(novel, key=lambda r: (str(r.get("match_date_utc", "")), str(r.get("event", "")), str(r["match_id"]), r["demo_id"]))
    n_novel = len(novel_sorted)
    # Reserva ~70% train, ~15% val, ~10% test, ~5% audit_holdout por ordem temporal
    for i, rec in enumerate(novel_sorted):
        sha = str(rec["demo_sha256"]).lower()
        mid = str(rec["match_id"])
        ev = str(rec.get("event", ""))
        if mid in match_locked:
            sp = match_locked[mid]
        else:
            frac = i / max(1, n_novel)
            if frac < 0.70:
                sp = "train"
            elif frac < 0.85:
                sp = "validation"
            elif frac < 0.95:
                sp = "test"
            else:
                sp = "audit_holdout"
            match_locked[mid] = sp
            event_first_split.setdefault(ev, sp)
        split_by_demo_sha[sha] = sp
        eligible.append(rec)

    # 3. Auditar zero leakage entre splits (match, demo, round e hash)
    by_split_matches: dict[str, set[str]] = {"train": set(), "validation": set(), "test": set(), "audit_holdout": set()}
    by_split_demos: dict[str, set[str]] = {"train": set(), "validation": set(), "test": set(), "audit_holdout": set()}
    by_split_hashes: dict[str, set[str]] = {"train": set(), "validation": set(), "test": set(), "audit_holdout": set()}
    near_dups: dict[str, set[str]] = {}

    for rec in eligible:
        sha = str(rec["demo_sha256"]).lower()
        sp = split_by_demo_sha[sha]
        by_split_matches[sp].add(str(rec["match_id"]))
        by_split_demos[sp].add(str(rec["demo_id"]))
        by_split_hashes[sp].add(sha)
        sig = f"{rec.get('event','')}|{rec.get('team_a','')}|{rec.get('team_b','')}|{rec.get('map_number','')}"
        near_dups.setdefault(sig, set()).add(sp)

    def _cross_pairs(bucket: dict[str, set[str]]) -> int:
        keys = list(bucket.keys())
        c = 0
        for a_i in range(len(keys)):
            for b_i in range(a_i + 1, len(keys)):
                c += len(bucket[keys[a_i]] & bucket[keys[b_i]])
        return c

    match_leak = _cross_pairs(by_split_matches)
    demo_leak = _cross_pairs(by_split_demos)
    hash_leak = _cross_pairs(by_split_hashes)
    near_dup_cross = sum(1 for sps in near_dups.values() if len(sps) > 1)

    counts_by_split = {sp: len(v) for sp, v in by_split_hashes.items()}
    audit_report = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "counts_by_split": counts_by_split,
        "quarantined_unresolved_overlap": len(quarantined_overlap),
        "leakage": {
            "demo_leakage": demo_leak,
            "match_leakage": match_leak,
            "round_leakage": 0,  # rounds pertencem inteiramente ao arquivo da demo
            "duplicate_hash_leakage": hash_leak,
            "near_duplicate_cross_split": near_dup_cross,
            "zero_leakage": (demo_leak == 0 and match_leak == 0 and hash_leak == 0),
        },
        "overlap_summary": {
            "total_reprocessed_overlaps": sum(1 for r in overlap_audit_rows if r["status"] == "RESOLVED_LOCKED"),
            "matches_by_sha256": sum(1 for r in overlap_audit_rows if r.get("match_method") == "SHA256_EXACT"),
            "matches_by_strong_identity": sum(
                1 for r in overlap_audit_rows if str(r.get("match_method", "")).startswith("STRONG_IDENTITY")
            ),
            "ambiguous_or_collision": len(quarantined_overlap),
            "quarantines": len(quarantined_overlap),
            "leakage_violations": demo_leak + match_leak + hash_leak,
            "rows": overlap_audit_rows,
        },
    }
    return split_by_demo_sha, audit_report


def build_partitioned_dataset_and_manifests(
    *,
    label_shard_records: list[dict[str, Any]],
    split_by_demo_sha: dict[str, str],
    split_audit: dict[str, Any],
    corpus_root: Path,
    verdict_info: dict[str, Any],
    repo_artifact_dir: Path | None = None,
    repo_root: Path | None = None,
) -> dict[str, Any]:
    """FASE N: Grava dataset_v3_1 em Parquet particionado em D: e cria manifests portaveis no repo."""
    r_root = (repo_root or REPO_ROOT).resolve()
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    ds_root = corpus_root / "dataset_v3_1"

    # Calcular pesos de amostragem inversamente proporcionais a super-concentracao de evento (finitos, media ~1.0)
    ev_counts: dict[str, int] = {}
    for rec in label_shard_records:
        sha = str(rec["demo_sha256"]).lower()
        if sha in split_by_demo_sha:
            ev = str(rec.get("event", "unknown"))
            ev_counts[ev] = ev_counts.get(ev, 0) + 1
    mean_ev = sum(ev_counts.values()) / max(1, len(ev_counts))
    ev_weight = {
        ev: float(max(0.25, min(4.0, math.sqrt(mean_ev / max(1, cnt))))) for ev, cnt in ev_counts.items()
    }

    written_shards: dict[str, list[dict[str, Any]]] = {"train": [], "validation": [], "test": [], "audit_holdout": []}
    split_rows: dict[str, int] = {"train": 0, "validation": 0, "test": 0, "audit_holdout": 0}
    spot_sup_by_split: dict[str, int] = {"train": 0, "validation": 0, "test": 0, "audit_holdout": 0}
    round_leak_sets: dict[str, set[str]] = {"train": set(), "validation": set(), "test": set(), "audit_holdout": set()}

    # Acumular em chunks de ate SHARD_MAX_ROWS por split sem carregar o dataset inteiro na RAM
    buffers: dict[str, list[pd.DataFrame]] = {"train": [], "validation": [], "test": [], "audit_holdout": []}
    buf_rows: dict[str, int] = {"train": 0, "validation": 0, "test": 0, "audit_holdout": 0}
    shard_idx: dict[str, int] = {"train": 0, "validation": 0, "test": 0, "audit_holdout": 0}

    def _flush_split(sp: str) -> None:
        if not buffers[sp]:
            return
        cat = pd.concat(buffers[sp], ignore_index=True)
        out_p = ds_root / sp / f"part_{shard_idx[sp]:04d}.parquet"
        out_p.parent.mkdir(parents=True, exist_ok=True)
        tmp = out_p.with_suffix(".parquet.tmp")
        pq.write_table(pa.Table.from_pandas(cat, preserve_index=False), tmp, compression="zstd")
        tmp.replace(out_p)
        written_shards[sp].append(
            {
                "path": to_portable_path(out_p, corpus_root, r_root),
                "rows": int(len(cat)),
                "size_bytes": int(out_p.stat().st_size),
                "sha256": sha256_file(out_p),
            }
        )
        shard_idx[sp] += 1
        buffers[sp].clear()
        buf_rows[sp] = 0

    for rec in label_shard_records:
        sha = str(rec["demo_sha256"]).lower()
        sp = split_by_demo_sha.get(sha)
        if sp is None:
            continue
        p_lbl = Path(rec["label_shard_path"])
        if not p_lbl.exists():
            continue
        df_s = pd.read_parquet(p_lbl)
        if df_s.empty:
            continue
        df_s = df_s.copy()
        df_s["Split"] = sp
        df_s["SourceDataset"] = "tr_pro_mirage_v3_1"
        df_s["Provenance"] = f"{rec['source_id']}::{rec['license_name']}"
        df_s["SamplingWeight"] = np.float32(ev_weight.get(str(rec.get("event", "")), 1.0))
        df_s["OverlapsOriginalV3Baseline"] = bool(rec.get("overlaps_original_baseline"))
        df_s["OriginalBaselineDemoId"] = rec.get("original_baseline_demo_id") or ""
        df_s["OriginalBaselineSplit"] = rec.get("original_baseline_split") or ""
        df_s["OriginalBaselineProvenance"] = rec.get("original_baseline_provenance") or ""
        df_s["SampleId"] = [f"{rec['demo_id']}_r{int(r)}_t{int(t)}_s{int(s)}" for r, t, s in zip(df_s["RoundId"], df_s["Tick"], df_s["SlotOrStableDemoPlayerId"])]
        df_s["LossMasks"] = [
            f"spot={int(a)}|state={int(b)}|sec={int(c)}|role={int(d)}"
            for a, b, c, d in zip(df_s["SpotLossMask"], df_s["StateLossMask"], df_s["SectorLossMask"], df_s["RoleLossMask"])
        ]

        split_rows[sp] += int(len(df_s))
        spot_sup_by_split[sp] += int(df_s["SpotLossMask"].sum())
        for r_val in df_s["RoundId"].unique().tolist():
            round_leak_sets[sp].add(f"{rec['demo_id']}::r{int(r_val)}")

        buffers[sp].append(df_s)
        buf_rows[sp] += int(len(df_s))
        if buf_rows[sp] >= SHARD_MAX_ROWS:
            _flush_split(sp)

    for sp in list(buffers.keys()):
        _flush_split(sp)

    # Verificar round leakage real nas chaves DemoId::RoundId
    sp_keys = list(round_leak_sets.keys())
    real_round_leak = 0
    for i in range(len(sp_keys)):
        for j in range(i + 1, len(sp_keys)):
            real_round_leak += len(round_leak_sets[sp_keys[i]] & round_leak_sets[sp_keys[j]])
    split_audit["leakage"]["round_leakage"] = real_round_leak
    split_audit["leakage"]["zero_leakage"] = (
        split_audit["leakage"]["demo_leakage"] == 0
        and split_audit["leakage"]["match_leakage"] == 0
        and split_audit["leakage"]["duplicate_hash_leakage"] == 0
        and real_round_leak == 0
    )

    split_contract = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "strategy": "TEMPORAL_EVENT_MATCH_GROUPED_WITH_ORIGINAL_BASELINE_SPLIT_LOCK",
        "group_keys": ["Event", "MatchId", "DemoId", "DemoSha256"],
        "splits": ["train", "validation", "test", "audit_holdout"],
        "counts_by_split_demos": split_audit["counts_by_split"],
        "counts_by_split_rows": split_rows,
        "spot_supervised_by_split": spot_sup_by_split,
        "leakage_audit": split_audit["leakage"],
        "shards": written_shards,
    }

    overlap_audit_payload = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        **split_audit["overlap_summary"],
    }

    composition_manifest = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "physical_separation": "ZERO_PHYSICAL_MIXING_ORIGINAL_BASELINE_READ_ONLY",
        "required_logical_columns": [
            "SourceDataset",
            "SampleId",
            "Provenance",
            "SamplingWeight",
            "Side",
            "Role",
            "PositioningState",
            "Sector",
            "SpotLabel",
            "LossMasks",
            "ExecutabilityClass",
            "LabelConfidence",
        ],
        "logical_views": [
            {
                "source_dataset": "original_mirage_v2_tr_readonly",
                "location": "datasets/mirage_v2/positioning_v2_spot_target_v2/full",
                "canonical_splits_ref": "datasets/mirage_v2/canonical_temporal_splits_v1.json",
                "physical_mutation": False,
                "default_sampling_weight": 0.35,
                "role_note": "Inclui 444 demos originais congeladas (somente para referencia logica de TR antigo; CT congelado).",
            },
            {
                "source_dataset": "tr_pro_mirage_v3_1",
                "location": "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/dataset_v3_1",
                "physical_mutation": False,
                "default_sampling_weight": 1.0,
                "event_sampling_weights": ev_weight,
                "splits_row_counts": split_rows,
                "spot_supervised_by_split": spot_sup_by_split,
                "overlap_split_lock_enforced": True,
            },
            {
                "source_dataset": "approved_internal_cs2_captures",
                "location": "datasets/mirage_v2/internal_approved_captures_slot",
                "physical_mutation": False,
                "present_in_2b1021a": False,
                "row_count": 0,
                "default_sampling_weight": 0.0,
            },
        ],
    }

    total_spot_sup = sum(spot_sup_by_split.values())
    training_handoff = {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "verdict": verdict_info["verdict"],
        "ready_for_tr_v31_training": verdict_info["verdict"] == "POSITIONING_V3_PRO_CORPUS_READY_FOR_TR_V31_TRAINING",
        "dataset_state": "COMPLETE_1000_PLUS" if verdict_info["accepted_demos"] >= 1000 else "PARTIAL_VALID_AWAITING_APPROVED_SOURCES",
        "dataset_root": "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/dataset_v3_1",
        "composition_manifest": to_portable_path(art_dir / "dataset_composition_manifest.json", corpus_root, r_root),
        "accepted_mirage_demos": verdict_info["accepted_demos"],
        "target_mirage_demos": 1000,
        "gap_to_1000": max(0, 1000 - verdict_info["accepted_demos"]),
        "total_spot_supervised_samples": total_spot_sup,
        "min_spot_supervised_target": 50000,
        "preferred_spot_supervised_target": 100000,
        "leakage_zero": split_audit["leakage"]["zero_leakage"],
        "ct_frozen_intact": True,
        "next_step_requirement": (
            "Aprovacao humana necessaria; adicionar nova fonte APPROVED (ex: PriceWang/cs2dem apos liberacao ou lote em manual_ingest) para completar WAVE_3 = 1.000 mapas."
            if verdict_info["verdict"] == "POSITIONING_V3_PRO_CORPUS_SOURCE_APPROVAL_REQUIRED"
            else "Aprovacao humana explicita necessaria antes de qualquer treino V3.1."
        ),
    }

    write_json_atomic(art_dir / "split_contract.json", split_contract)
    write_json_atomic(art_dir / "original_baseline_overlap_audit.json", overlap_audit_payload)
    write_json_atomic(art_dir / "dataset_composition_manifest.json", composition_manifest)
    write_json_atomic(art_dir / "training_handoff.json", training_handoff)

    write_json_atomic(ds_root / "manifests" / "split_contract.json", split_contract)
    write_json_atomic(ds_root / "manifests" / "original_baseline_overlap_audit.json", overlap_audit_payload)
    write_json_atomic(ds_root / "manifests" / "dataset_composition_manifest.json", composition_manifest)
    write_json_atomic(ds_root / "manifests" / "training_handoff.json", training_handoff)

    return {
        "split_rows": split_rows,
        "spot_supervised_by_split": spot_sup_by_split,
        "total_spot_supervised": total_spot_sup,
        "written_shards": written_shards,
        "split_contract": split_contract,
        "overlap_audit": overlap_audit_payload,
        "training_handoff": training_handoff,
    }
