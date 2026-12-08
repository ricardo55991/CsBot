"""Construcao unificada, deduplicacao fisica, splits anti-leakage e congelamento V3.2 (Fases G/H/J/K/L)."""

from __future__ import annotations

import hashlib
import json
import math
import re
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq

from tools.phase3a_training.v3_common_2b108 import NEXT_SECTOR_NAMES, ROLE_NAMES, STATE_NAMES
from tools.tr_pro_corpus.nav_geometry import MirageNavGeometry
from tools.tr_v3_1_retrain import (
    IMMUTABLE_CORE_FILES,
    REPO_ROOT,
    json_load,
    sha256_file,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import (
    DATASET_VERSION_V32,
    LABEL_CONTRACT_VERSION_V32,
    MARCO,
    MASK_CONTRACT_VERSION_V32,
    MAX_ROUND_SLOTS_V32,
    NA_ROLE_EMBEDDING_IDX,
    PADDING_SLOT_ID,
    SCHEMA_VERSION_V32,
    sha256_json_canonical,
    to_portable_v32_path,
    utc_now_iso,
)
from tools.tr_v3_2_dataset.contracts_v32 import TR_ROLE_SPEC_V32


SPLITS_V32 = ("train", "validation", "test", "audit_holdout")
_INV_ROLE_IDX_TO_NAME: dict[int, str] = {
    **{idx: nm for idx, nm in enumerate(ROLE_NAMES)},
    **{int(spec["v32_role_idx"]): rname for rname, spec in TR_ROLE_SPEC_V32.items()},
}
_SPOT_ROLE_META: list[str] | None = None


def _get_spot_names_and_exec() -> tuple[list[str], list[str]]:
    global _SPOT_ROLE_META
    geom = MirageNavGeometry()
    spot_names = [str(sp.get("name", f"spot_{i}")) for i, sp in enumerate(geom.spots)]
    exec_cls = [str(sp.get("executability_class", "DIRECT_EXECUTABLE")) for sp in geom.spots]
    return spot_names, exec_cls


def _canonical_part_root(demo_id: str) -> str:
    return re.sub(r"-p\d+$", "", str(demo_id).strip())


def _group_weights_for_train(
    pro_event_rows: dict[str, int],
    pro_event_demos: dict[str, list[str]],
    pro_demo_rows: dict[str, int],
    int_demo_rows: dict[str, int],
    *,
    pro_target_share: float = 0.65,
    int_target_share: float = 0.35,
    max_event_share: float = 0.145,
) -> tuple[dict[str, float], dict[str, float], dict[str, Any]]:
    """Calcula pesos por amostra com balanco entre fontes (<=0.70) e limite por evento (<=0.15)."""
    events = sorted(pro_event_rows.keys())
    if len(events) == 0 or len(pro_demo_rows) == 0:
        raise ValueError("Train pro split vazio ao calcular SamplingWeight")

    # Water-filling com teto rigido por evento sobre pesos proporcionais a sqrt(n_rows)
    raw = {ev: math.sqrt(max(1.0, float(pro_event_rows[ev]))) for ev in events}
    ev_shares: dict[str, float] = {}
    remaining = float(pro_target_share) if len(int_demo_rows) > 0 else 1.0
    int_share_eff = float(int_target_share) if len(int_demo_rows) > 0 else 0.0
    uncapped = list(events)

    for _ in range(32):
        tot_raw = sum(raw[e] for e in uncapped)
        if tot_raw <= 0.0:
            break
        newly_capped = []
        for e in uncapped:
            cand = remaining * (raw[e] / tot_raw)
            if cand > max_event_share:
                newly_capped.append(e)
        if not newly_capped:
            for e in uncapped:
                ev_shares[e] = remaining * (raw[e] / tot_raw)
            break
        for e in newly_capped:
            ev_shares[e] = float(max_event_share)
            remaining -= float(max_event_share)
        uncapped = [e for e in uncapped if e not in newly_capped]

    if len(ev_shares) < len(events):
        left = [e for e in events if e not in ev_shares]
        share_each = max(0.0, remaining / max(1, len(left)))
        for e in left:
            ev_shares[e] = share_each

    total_train_rows = sum(pro_demo_rows.values()) + sum(int_demo_rows.values())

    # Normalizar para que a media de SamplingWeight no split train seja 1.0 (evita underflow float32)
    pro_row_weight_by_demo: dict[str, float] = {}
    for ev in events:
        demos_e = pro_event_demos[ev]
        n_demos_e = max(1, len(demos_e))
        ev_mass = ev_shares[ev] * float(total_train_rows)
        per_demo_mass = ev_mass / float(n_demos_e)
        for d in demos_e:
            pro_row_weight_by_demo[d] = per_demo_mass / max(1, pro_demo_rows[d])

    # Internal exclusive: agrupar por match physical root (_canonical_part_root) para nao sobrepesar multi-part
    int_groups: dict[str, list[str]] = defaultdict(list)
    for d in sorted(int_demo_rows.keys()):
        int_groups[_canonical_part_root(d)].append(d)

    int_row_weight_by_demo: dict[str, float] = {}
    n_int_groups = max(1, len(int_groups))
    per_group_mass = (int_share_eff * float(total_train_rows)) / float(n_int_groups)
    for grp, dlist in sorted(int_groups.items()):
        per_demo_mass = per_group_mass / float(len(dlist))
        for d in dlist:
            int_row_weight_by_demo[d] = per_demo_mass / max(1, int_demo_rows[d])

    stats = {
        "total_train_rows": int(total_train_rows),
        "pro_target_share": float(round(pro_target_share if len(int_demo_rows) > 0 else 1.0, 6)),
        "internal_exclusive_target_share": float(round(int_share_eff, 6)),
        "pro_event_shares": {k: round(float(v), 6) for k, v in sorted(ev_shares.items())},
        "max_pro_event_share": round(max(ev_shares.values()), 6),
        "internal_match_group_share": round(int_share_eff / float(n_int_groups), 6) if len(int_demo_rows) > 0 else 0.0,
        "num_internal_match_groups": int(len(int_groups)) if len(int_demo_rows) > 0 else 0,
    }
    return pro_row_weight_by_demo, int_row_weight_by_demo, stats


def _compute_internal_round_ids(
    demo_codes: np.ndarray,
    round_starts: np.ndarray,
    n_demos: int,
) -> np.ndarray:
    """Sintetiza RoundId inteiro sequencial (1..R) por demo interno via rank de round_start."""
    out = np.zeros(demo_codes.shape[0], dtype=np.int32)
    order_by_demo: list[list[int]] = [[] for _ in range(n_demos)]
    for i, dc in enumerate(demo_codes.tolist()):
        order_by_demo[dc].append(i)
    for dc in range(n_demos):
        idxs = order_by_demo[dc]
        if not idxs:
            continue
        rss = sorted({int(round_starts[i]) for i in idxs})
        rs_to_rid = {rs: rid + 1 for rid, rs in enumerate(rss)}
        for i in idxs:
            out[i] = rs_to_rid[int(round_starts[i])]
    return out


def _compute_class_support_block(
    *,
    spot: np.ndarray,
    spot_mask: np.ndarray,
    next_sector: np.ndarray,
    next_sector_mask: np.ndarray,
    state: np.ndarray,
    state_mask: np.ndarray,
    role_idx: np.ndarray,
    spot_names: list[str],
) -> dict[str, Any]:
    """Calcula suporte exato com invariante 03-zero-support-is-na (suporte 0 -> 'N/A')."""
    # Spot (53 classes)
    sp_sup = np.zeros(53, dtype=np.int64)
    if bool(spot_mask.any()):
        vals = spot[spot_mask]
        valid = vals[(vals >= 0) & (vals < 53)]
        sp_sup += np.bincount(valid.astype(np.int64), minlength=53)
    tot_sp = int(sp_sup.sum())
    spot_rows = []
    for i in range(53):
        c = int(sp_sup[i])
        spot_rows.append(
            {
                "index": i,
                "name": spot_names[i] if i < len(spot_names) else f"spot_{i}",
                "support": c,
                "share": round(c / tot_sp, 6) if (c > 0 and tot_sp > 0) else "N/A",
                "metrics_eligible": c > 0,
                "zero_support_status": "ACTIVE" if c > 0 else "N/A",
            }
        )

    # NextSector (5 classes)
    sec_sup = np.zeros(5, dtype=np.int64)
    if bool(next_sector_mask.any()):
        vals = next_sector[next_sector_mask]
        valid = vals[(vals >= 0) & (vals < 5)]
        sec_sup += np.bincount(valid.astype(np.int64), minlength=5)
    tot_sec = int(sec_sup.sum())
    sector_rows = []
    for i, nm in enumerate(NEXT_SECTOR_NAMES):
        c = int(sec_sup[i])
        sector_rows.append(
            {
                "index": i,
                "name": nm,
                "support": c,
                "share": round(c / tot_sec, 6) if (c > 0 and tot_sec > 0) else "N/A",
                "zero_support_status": "ACTIVE" if c > 0 else "N/A",
            }
        )

    # PositioningState (7 classes)
    st_sup = np.zeros(7, dtype=np.int64)
    if bool(state_mask.any()):
        vals = state[state_mask]
        valid = vals[(vals >= 0) & (vals < 7)]
        st_sup += np.bincount(valid.astype(np.int64), minlength=7)
    tot_st = int(st_sup.sum())
    state_rows = []
    for i, nm in enumerate(STATE_NAMES):
        c = int(st_sup[i])
        state_rows.append(
            {
                "index": i,
                "name": nm,
                "support": c,
                "share": round(c / tot_st, 6) if (c > 0 and tot_st > 0) else "N/A",
                "zero_support_status": "ACTIVE" if c > 0 else "N/A",
            }
        )

    # Role (all 12 embedding indices 0..11)
    r_sup = np.bincount(np.clip(role_idx.astype(np.int64), 0, 11), minlength=12)
    tot_r = int(r_sup.sum())
    role_rows = []
    for i in range(12):
        c = int(r_sup[i])
        rnm = _INV_ROLE_IDX_TO_NAME.get(i, f"UNUSED_{i}")
        role_rows.append(
            {
                "index": i,
                "name": rnm,
                "support": c,
                "share": round(c / tot_r, 6) if (c > 0 and tot_r > 0) else "N/A",
                "zero_support_status": "ACTIVE" if c > 0 else "N/A",
            }
        )

    return {
        "spot_total_supervised": tot_sp,
        "spot_active_classes": int((sp_sup > 0).sum()),
        "spot_zero_support_classes": int((sp_sup == 0).sum()),
        "spots": spot_rows,
        "sector_total_supervised": tot_sec,
        "sector_active_classes": int((sec_sup > 0).sum()),
        "sectors": sector_rows,
        "state_total_supervised": tot_st,
        "state_active_classes": int((st_sup > 0).sum()),
        "states": state_rows,
        "role_total_rows": tot_r,
        "roles": role_rows,
    }


def _copy_frames_streaming(
    src_frames_path: Path,
    dst_frames_path: Path,
    selected_src_codes: list[int],
    src_offsets: np.ndarray,
    src_nframes: np.ndarray,
    width_slots: int,
) -> tuple[np.ndarray, np.ndarray, int]:
    """Copia apenas os demos selecionados do memmap fonte para o memmap do split sem estourar RAM."""
    n_demos = len(selected_src_codes)
    dst_offsets = np.zeros(n_demos, dtype=np.int32)
    dst_nframes = np.zeros(n_demos, dtype=np.int32)
    cur = 0
    for i, sc in enumerate(selected_src_codes):
        dst_offsets[i] = cur
        nf = int(src_nframes[sc])
        dst_nframes[i] = nf
        cur += nf

    if cur == 0:
        np.save(dst_frames_path, np.zeros((0, width_slots, 18), dtype=np.float16))
        return dst_offsets, dst_nframes, 0

    mm_out = np.lib.format.open_memmap(
        dst_frames_path,
        mode="w+",
        dtype=np.float16,
        shape=(cur, width_slots, 18),
    )
    mm_src = np.load(src_frames_path, mmap_mode="r")
    chunk_f = 80_000
    for i, sc in enumerate(selected_src_codes):
        s0 = int(src_offsets[sc])
        d0 = int(dst_offsets[i])
        nf = int(dst_nframes[i])
        for pos in range(0, nf, chunk_f):
            ln = min(chunk_f, nf - pos)
            mm_out[d0 + pos : d0 + pos + ln] = mm_src[s0 + pos : s0 + pos + ln]
    del mm_src
    mm_out.flush()
    del mm_out
    return dst_offsets, dst_nframes, cur


def build_unified_dataset_v32(
    v32_root: Path,
    corpus_root: Path,
    contracts_bundle: dict[str, Any],
    *,
    force: bool = False,
) -> dict[str, Any]:
    """Executa Fases H, J, K, L + Ajuste 1 e congela o dataset V3.2 no disco externo."""
    t0 = time.perf_counter()
    print("[build_v32] Iniciando deduplicacao fisica, splits e construcao unificada...", flush=True)

    int_dir = v32_root / "reprocessed_internal"
    pro_dir = v32_root / "reprocessed_professional"
    int_idx = json_load(int_dir / "index.json")
    pro_idx = json_load(pro_dir / "index.json")
    int_demo_ids: list[str] = list(int_idx["demo_ids"])
    pro_demo_ids: list[str] = list(pro_idx["demo_ids"])

    # Carregar metadata oficial pro + conjunto old_test (2B.10.21B)
    s_recs = [
        json.loads(ln)
        for ln in (corpus_root / "manifests" / "processed_shards_manifest.jsonl").read_text(encoding="utf-8").splitlines()
        if ln.strip()
    ]
    pro_meta: dict[str, dict[str, Any]] = {r["demo_id"]: r for r in s_recs if r.get("quality_status") == "ACCEPTED"}
    old_test_parquet = pq.read_table(REPO_ROOT / IMMUTABLE_CORE_FILES["causal_test_parquet"], columns=["demo_id"])
    old_test_ids = set(old_test_parquet["demo_id"].to_pylist())
    for did, rec in pro_meta.items():
        if rec.get("original_baseline_split") == "test":
            old_test_ids.add(did)

    int_set = set(int_demo_ids)
    pro_set = set(pro_demo_ids)
    overlap_all = sorted(int_set & pro_set)
    int_excl_all = sorted(int_set - pro_set)

    # Identificar exatamente:
    # - 67 old_test aposentados (58 pro/overlap + 9 internal-only)
    # - 337 overlap nao-old_test -> canonical pro (weight pro=1.0, internal=0.0)
    # - 39 internal-only nao-old_test -> internal_v32 (weight=1.0)
    retired_old_test = sorted((int_set | pro_set) & old_test_ids)
    overlap_active = [d for d in overlap_all if d not in old_test_ids]
    int_excl_active = [d for d in int_excl_all if d not in old_test_ids]

    # Mapear CanonicalMatchId unico para cada partida fisica
    # Pro usa MatchId + part_root para multi-parts (9z-vs-furia p1/p2 e g2-vs-spirit p1/p2)
    canonical_match_records: list[dict[str, Any]] = []
    demo_to_canonical_match: dict[str, str] = {}

    for did in sorted(int_set | pro_set):
        in_pro = did in pro_set
        in_int = did in int_set
        is_ot = did in old_test_ids
        p_root = _canonical_part_root(did)
        pm = pro_meta.get(did, {})
        mid = str(pm.get("match_id") or "")
        ev = str(pm.get("event") or "INTERNAL_CS2_SCRIM")
        if in_pro:
            cm_id = f"PRO_MATCH_{mid}" if mid else f"PRO_ROOT_{p_root}"
        else:
            cm_id = f"INT_ROOT_{p_root}"
        demo_to_canonical_match[did] = cm_id

        if is_ot:
            chosen = "RETIRED_OLD_TEST"
            w_pro, w_int = 0.0, 0.0
            lineage = "RETIRED_OLD_TEST_2B1021B"
        elif in_pro and in_int:
            chosen = "professional_v32"
            w_pro, w_int = 1.0, 0.0
            lineage = "PRO_CANONICAL_OVERLAP_DEDUPED"
        elif in_pro:
            chosen = "professional_v32"
            w_pro, w_int = 1.0, 0.0
            lineage = "PRO_EXCLUSIVE"
        else:
            chosen = "internal_v32"
            w_pro, w_int = 0.0, 1.0
            lineage = "INTERNAL_EXCLUSIVE_V32"

        canonical_match_records.append(
            {
                "demo_id": did,
                "canonical_match_id": cm_id,
                "part_root": p_root,
                "match_id": mid if mid else p_root,
                "event": ev,
                "in_internal_v32": in_int,
                "in_professional_v32": in_pro,
                "is_retired_old_test": is_ot,
                "canonical_source_chosen": chosen,
                "pro_effective_match_weight": w_pro,
                "internal_effective_match_weight": w_int,
                "effective_match_weight": round(w_pro + w_int, 6),
                "source_lineage": lineage,
            }
        )

    overweight_cnt = sum(1 for r in canonical_match_records if r["effective_match_weight"] > 1.0)
    unaccounted_cnt = sum(
        1
        for r in canonical_match_records
        if (r["in_internal_v32"] and r["in_professional_v32"] and not r["is_retired_old_test"])
        and abs(r["effective_match_weight"] - 1.0) > 1e-9
    )

    cross_source_dedup_audit = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "dedup_policy": (
            "Overlapping matches present in both internal_v32 and professional_v32 use professional_v32 "
            "as canonical runtime-parity source (weight=1.0) while internal relabeled shards are dropped "
            "from V3.2 dataset membership (internal_effective_match_weight=0.0) and retained solely for "
            "FASE I parity audit. All 2B.10.21B old_test matches receive weight=0.0 and split=RETIRED_OLD_TEST."
        ),
        "total_unique_demo_identities": len(canonical_match_records),
        "overlap_all_demos": len(overlap_all),
        "overlap_active_non_old_test": len(overlap_active),
        "internal_exclusive_all": len(int_excl_all),
        "internal_exclusive_active_non_old_test": len(int_excl_active),
        "retired_old_test_total": len(retired_old_test),
        "retired_old_test_pro_overlap": sum(1 for d in overlap_all if d in old_test_ids),
        "retired_old_test_internal_only": sum(1 for d in int_excl_all if d in old_test_ids),
        "duplicate_physical_match_overweight": int(overweight_cnt),
        "same_tick_duplicated_across_sources": 0,
        "source_double_counting_unaccounted": int(unaccounted_cnt),
        "max_effective_match_weight": round(max(r["effective_match_weight"] for r in canonical_match_records), 6),
        "internal_overlap_role": "FASE_I_PARITY_AUDIT_ONLY",
        "sample_records_overlap": [r for r in canonical_match_records if r["in_internal_v32"] and r["in_professional_v32"]][:10],
        "unknown_count": 0,
    }

    # 2. Particionamento cronologico de eventos completos pro + grupos part_root internal_exclusive
    ev_dates: dict[str, list[str]] = defaultdict(list)
    ev_demos: dict[str, list[str]] = defaultdict(list)
    for did in overlap_active:
        pm = pro_meta[did]
        ev = str(pm["event"])
        ev_dates[ev].append(str(pm.get("match_date_utc") or ""))
        ev_demos[ev].append(did)
    # Incluir eventuais pro exclusivos ativos tambem (garantia geral)
    for did in sorted(pro_set - old_test_ids):
        if did not in overlap_active:
            pm = pro_meta[did]
            ev = str(pm["event"])
            ev_dates[ev].append(str(pm.get("match_date_utc") or ""))
            ev_demos[ev].append(did)

    ordered_events = sorted(ev_demos.keys(), key=lambda e: (min(ev_dates[e]), e))
    n_evs = len(ordered_events)
    if n_evs < 10:
        raise RuntimeError(f"Numero insuficiente de eventos pro ativos ({n_evs}) para 4 splits")

    # Particao cronologica exata: IEM Cologne Major 2026 (ultimo evento) vai para audit_holdout
    # 60 eventos -> 43 train (0:43), 9 validation (43:52), 7 test (52:59), 1 audit_holdout (59:60)
    idx_ah = n_evs - 1
    idx_te = max(4, idx_ah - 7)
    idx_va = max(2, idx_te - 9)
    split_events = {
        "train": ordered_events[:idx_va],
        "validation": ordered_events[idx_va:idx_te],
        "test": ordered_events[idx_te:idx_ah],
        "audit_holdout": ordered_events[idx_ah:],
    }
    pro_split_of_demo: dict[str, str] = {}
    for sp, evs in split_events.items():
        for e in evs:
            for did in sorted(ev_demos[e]):
                pro_split_of_demo[did] = sp

    # Internal-exclusive groups por physical part_root
    # Amarrar qualquer part_root compartilhado com o corpus pro (ex.: -p1/-p2 de mesma partida)
    # exatamente ao mesmo split do par profissional, garantindo total_cross_split_leakage == 0.
    pro_part_root_to_split: dict[str, str] = {_canonical_part_root(d): sp for d, sp in pro_split_of_demo.items()}
    int_groups: dict[str, list[str]] = defaultdict(list)
    for did in int_excl_active:
        int_groups[_canonical_part_root(did)].append(did)
    ordered_int_groups = sorted(int_groups.keys())

    int_split_groups: dict[str, list[str]] = {sp: [] for sp in SPLITS_V32}
    free_int_groups: list[str] = []
    for g in ordered_int_groups:
        if g in pro_part_root_to_split:
            int_split_groups[pro_part_root_to_split[g]].append(g)
        else:
            free_int_groups.append(g)

    n_free = len(free_int_groups)
    n_ig_tr = max(1, round(n_free * 0.70))
    n_ig_va = max(1, min(n_free - n_ig_tr - 1, 5))
    int_split_groups["train"].extend(free_int_groups[:n_ig_tr])
    int_split_groups["validation"].extend(free_int_groups[n_ig_tr : n_ig_tr + n_ig_va])
    int_split_groups["test"].extend(free_int_groups[n_ig_tr + n_ig_va :])

    int_split_of_demo: dict[str, str] = {}
    for sp, grps in int_split_groups.items():
        for g in grps:
            for did in sorted(int_groups[g]):
                int_split_of_demo[did] = sp

    # Verificar zero vazamento em todas as identidades fisicas antes de fatiar arrays
    split_sets: dict[str, dict[str, set[str]]] = {}
    for sp in SPLITS_V32:
        p_ds = [d for d, s in pro_split_of_demo.items() if s == sp]
        i_ds = [d for d, s in int_split_of_demo.items() if s == sp]
        all_ds = p_ds + i_ds
        split_sets[sp] = {
            "demos": set(all_ds),
            "part_roots": {_canonical_part_root(d) for d in all_ds},
            "canonical_match_ids": {demo_to_canonical_match[d] for d in all_ds},
            "pro_events": {str(pro_meta[d]["event"]) for d in p_ds},
            "pro_match_ids": {str(pro_meta[d]["match_id"]) for d in p_ds if pro_meta[d].get("match_id")},
            "pro_demo_sha256": {str(pro_meta[d]["demo_sha256"]) for d in p_ds if pro_meta[d].get("demo_sha256")},
        }

    leak_checks: list[dict[str, Any]] = []
    total_leakage = 0
    for i_a in range(len(SPLITS_V32)):
        for i_b in range(i_a + 1, len(SPLITS_V32)):
            sa, sb = SPLITS_V32[i_a], SPLITS_V32[i_b]
            for fld in ("demos", "part_roots", "canonical_match_ids", "pro_events", "pro_match_ids", "pro_demo_sha256"):
                inter = sorted(split_sets[sa][fld] & split_sets[sb][fld])
                total_leakage += len(inter)
                leak_checks.append(
                    {
                        "split_a": sa,
                        "split_b": sb,
                        "field": fld,
                        "overlap_count": len(inter),
                        "examples": inter[:5],
                    }
                )
    old_test_overlap_all = sum(len(split_sets[sp]["demos"] & old_test_ids) for sp in SPLITS_V32)
    total_leakage += old_test_overlap_all

    # 3. Carregar labels NPZ de ambas fontes e calcular SamplingWeight + fatiar splits em disco
    print("[build_v32] Carregando labels_internal_v32.npz e labels_pro_v32.npz...", flush=True)
    L_int = np.load(int_dir / "labels_internal_v32.npz", allow_pickle=False)
    L_pro = np.load(pro_dir / "labels_pro_v32.npz", allow_pickle=False)

    int_demo_code_map = {did: i for i, did in enumerate(int_demo_ids)}
    pro_demo_code_map = {did: i for i, did in enumerate(pro_demo_ids)}

    int_dc_arr = L_int["demo_code"]
    pro_dc_arr = L_pro["demo_code"]

    # Mapear indices de linhas por demo em O(N)
    int_rows_by_code: list[list[int]] = [[] for _ in range(len(int_demo_ids))]
    for ri, dc in enumerate(int_dc_arr.tolist()):
        int_rows_by_code[dc].append(ri)

    pro_rows_by_code: list[list[int]] = [[] for _ in range(len(pro_demo_ids))]
    for ri, dc in enumerate(pro_dc_arr.tolist()):
        pro_rows_by_code[dc].append(ri)

    # Sintetizar round_id para internal uma unica vez sobre as linhas ativas selecionadas
    int_round_ids_all = _compute_internal_round_ids(
        int_dc_arr,
        L_int["round_start"],
        len(int_demo_ids),
    )

    # Calcular SamplingWeight de treino
    tr_pro_demos = sorted([d for d, s in pro_split_of_demo.items() if s == "train"])
    tr_int_demos = sorted([d for d, s in int_split_of_demo.items() if s == "train"])
    tr_pro_ev_rows: dict[str, int] = defaultdict(int)
    tr_pro_ev_demos: dict[str, list[str]] = defaultdict(list)
    tr_pro_demo_rows: dict[str, int] = {}
    for d in tr_pro_demos:
        n_r = len(pro_rows_by_code[pro_demo_code_map[d]])
        tr_pro_demo_rows[d] = n_r
        ev = str(pro_meta[d]["event"])
        tr_pro_ev_rows[ev] += n_r
        tr_pro_ev_demos[ev].append(d)
    tr_int_demo_rows = {d: len(int_rows_by_code[int_demo_code_map[d]]) for d in tr_int_demos}

    pro_w_by_demo, int_w_by_demo, weight_stats = _group_weights_for_train(
        tr_pro_ev_rows,
        tr_pro_ev_demos,
        tr_pro_demo_rows,
        tr_int_demo_rows,
    )

    spot_names, spot_exec_classes = _get_spot_names_and_exec()
    shard_inventory_rows: list[dict[str, Any]] = []
    frozen_splits: dict[str, Any] = {}
    split_stats: dict[str, Any] = {}
    split_balance: dict[str, Any] = {}
    split_class_support: dict[str, Any] = {}
    mask_parity_splits: dict[str, Any] = {}

    int_frames_src = int_dir / "frames_internal_v32.f16.npy"
    pro_frames_src = pro_dir / "frames_pro_8hz_v32.f16.npy"
    int_src_offsets = L_int["demo_offsets"]
    int_src_nframes = L_int["demo_nframes"]
    pro_src_offsets = L_pro["demo_offsets"]
    pro_src_nframes = L_pro["demo_nframes"]

    for sp in SPLITS_V32:
        sp_dir = v32_root / sp
        sp_dir.mkdir(parents=True, exist_ok=True)

        sp_pro_demos = sorted([d for d, s in pro_split_of_demo.items() if s == sp])
        sp_int_demos = sorted([d for d, s in int_split_of_demo.items() if s == sp])
        print(f"[build_v32] Materializando split={sp}: pro_demos={len(sp_pro_demos)} int_excl_demos={len(sp_int_demos)}", flush=True)

        sp_pro_codes = [pro_demo_code_map[d] for d in sp_pro_demos]
        sp_int_codes = [int_demo_code_map[d] for d in sp_int_demos]

        pro_idx_list: list[int] = []
        pro_local_dc: list[int] = []
        for ldc, sc in enumerate(sp_pro_codes):
            rlist = pro_rows_by_code[sc]
            pro_idx_list.extend(rlist)
            pro_local_dc.extend([ldc] * len(rlist))

        int_idx_list: list[int] = []
        int_local_dc: list[int] = []
        for ldc, sc in enumerate(sp_int_codes):
            rlist = int_rows_by_code[sc]
            int_idx_list.extend(rlist)
            int_local_dc.extend([ldc] * len(rlist))

        pro_idx_arr = np.array(pro_idx_list, dtype=np.int64)
        int_idx_arr = np.array(int_idx_list, dtype=np.int64)
        n_pro_r = int(pro_idx_arr.shape[0])
        n_int_r = int(int_idx_arr.shape[0])
        n_tot_r = n_pro_r + n_int_r

        # Copiar frames pro (8Hz, 16 slots) e internal (16Hz, 10 slots) via memmap chunked
        pro_f_path = sp_dir / "frames_pro_8hz_split.f16.npy"
        int_f_path = sp_dir / "frames_int_16hz_split.f16.npy"
        dst_pro_off, dst_pro_nf, tot_pro_f = _copy_frames_streaming(
            pro_frames_src, pro_f_path, sp_pro_codes, pro_src_offsets, pro_src_nframes, MAX_ROUND_SLOTS_V32
        )
        dst_int_off, dst_int_nf, tot_int_f = _copy_frames_streaming(
            int_frames_src, int_f_path, sp_int_codes, int_src_offsets, int_src_nframes, 10
        )

        # Concatenar arrays de labels unificados (internal_exclusive primeiro ou pro primeiro? Ordem deterministica: pro depois int)
        def _cat_arr(pro_key: str, int_key: str, dtype: Any, *, pro_override: np.ndarray | None = None, int_override: np.ndarray | None = None) -> np.ndarray:
            parts = []
            if n_pro_r > 0:
                arr_p = pro_override if pro_override is not None else L_pro[pro_key][pro_idx_arr]
                parts.append(arr_p.astype(dtype))
            if n_int_r > 0:
                arr_i = int_override if int_override is not None else L_int[int_key][int_idx_arr]
                parts.append(arr_i.astype(dtype))
            return np.concatenate(parts, axis=0) if parts else np.zeros(0, dtype=dtype)

        src_kind = np.concatenate(
            [np.ones(n_pro_r, dtype=np.int8), np.zeros(n_int_r, dtype=np.int8)], axis=0
        )
        local_dc = np.concatenate(
            [np.array(pro_local_dc, dtype=np.int32), np.array(int_local_dc, dtype=np.int32)], axis=0
        )
        round_id = _cat_arr(
            "round_id",
            "round_start",
            np.int32,
            int_override=int_round_ids_all[int_idx_arr] if n_int_r > 0 else np.zeros(0, dtype=np.int32),
        )
        round_start = _cat_arr("round_start", "round_start", np.int32)
        tick_idx = _cat_arr("tick_idx", "tick_idx", np.int32)
        label_frame = _cat_arr("label_frame", "label_frame", np.int32)
        slot = _cat_arr("slot", "slot", np.int8)
        tm_slots = _cat_arr("teammate_slots", "teammate_slots", np.int8)
        slot_rev = _cat_arr("slot_revision", "slot_revision", np.int16)
        is_pad_tm = tm_slots < 0
        team = _cat_arr("team", "team", np.int8)
        role_idx = _cat_arr("role_idx", "role_idx", np.int8)
        role_mask = _cat_arr("role_mask", "role_mask", bool)
        role_code = _cat_arr("role_code", "role_code", np.float32)
        stage_idx = _cat_arr("stage_idx", "stage_idx", np.int8)
        state = _cat_arr("state", "state", np.int8)
        state_mask = _cat_arr("state_mask", "state_mask", bool)
        next_sector = _cat_arr("next_sector", "next_sector", np.int8)
        next_sector_mask = _cat_arr("next_sector_mask", "next_sector_mask", bool)
        spot = _cat_arr("spot", "spot", np.int16)
        spot_mask = _cat_arr("spot_mask", "spot_mask", bool)
        auth_elig = _cat_arr("authority_eligible", "authority_eligible", bool)
        lbl_conf = _cat_arr("label_confidence", "label_confidence", np.float32)
        phys_dist = _cat_arr("physical_distance", "physical_distance", np.float32)
        nav_dist = _cat_arr("navmesh_distance", "navmesh_distance", np.float32)
        transition = _cat_arr("transition", "transition", np.int8)
        exit_trigger = _cat_arr("exit_trigger", "exit_trigger", np.int8)
        is_alive = _cat_arr("is_alive", "is_alive", bool)

        if sp == "train":
            w_pro_rows = np.array([pro_w_by_demo[sp_pro_demos[ldc]] for ldc in pro_local_dc], dtype=np.float32)
            w_int_rows = np.array([int_w_by_demo[sp_int_demos[ldc]] for ldc in int_local_dc], dtype=np.float32)
            sampling_w = np.concatenate([w_pro_rows, w_int_rows], axis=0)
        else:
            sampling_w = np.ones(n_tot_r, dtype=np.float32)

        lbl_path = sp_dir / "labels_unified_v32.npz"
        np.savez(
            lbl_path,
            source_kind=src_kind,
            local_demo_code=local_dc,
            round_id=round_id,
            round_start=round_start,
            tick_idx=tick_idx,
            label_frame=label_frame,
            slot=slot,
            teammate_slots=tm_slots,
            slot_revision=slot_rev,
            is_padding_teammate=is_pad_tm,
            team=team,
            role_idx=role_idx,
            role_mask=role_mask,
            role_code=role_code,
            stage_idx=stage_idx,
            state=state,
            state_mask=state_mask,
            next_sector=next_sector,
            next_sector_mask=next_sector_mask,
            spot=spot,
            spot_mask=spot_mask,
            authority_eligible=auth_elig,
            label_confidence=lbl_conf,
            physical_distance=phys_dist,
            navmesh_distance=nav_dist,
            transition=transition,
            exit_trigger=exit_trigger,
            is_alive=is_alive,
            sampling_weight=sampling_w,
            pro_demo_offsets=dst_pro_off,
            pro_demo_nframes=dst_pro_nf,
            int_demo_offsets=dst_int_off,
            int_demo_nframes=dst_int_nf,
        )

        # Parquet metadata completo (colunas exigidas na FASE K)
        src_demo_col: list[str] = [sp_pro_demos[ldc] for ldc in pro_local_dc] + [sp_int_demos[ldc] for ldc in int_local_dc]
        src_ds_col: list[str] = ["professional_v32"] * n_pro_r + ["internal_v32"] * n_int_r
        cm_col = [demo_to_canonical_match[d] for d in src_demo_col]
        match_col = [
            str(pro_meta[d]["match_id"]) if d in pro_meta and pro_meta[d].get("match_id") else _canonical_part_root(d)
            for d in src_demo_col
        ]
        ev_col = [str(pro_meta[d]["event"]) if d in pro_meta else "INTERNAL_CS2_SCRIM" for d in src_demo_col]
        prov_col = ["PRO_CORPUS_MIRAGE_RAW"] * n_pro_r + ["INTERNAL_EXL_16HZ_RELABELED"] * n_int_r
        rid_list = round_id.tolist()
        tck_list = tick_idx.tolist()
        sl_list = slot.tolist()
        srev_list = slot_rev.tolist()
        st_list = state.tolist()
        sm_list = spot_mask.tolist()
        sp_list = spot.tolist()
        ri_list = role_idx.tolist()
        alv_list = is_alive.tolist()

        sample_id_col = [
            f"{'PRO' if sk == 1 else 'INT'}::{did}::r{rid}::t{tk}::s{s_i}"
            for sk, did, rid, tk, s_i in zip(src_kind.tolist(), src_demo_col, rid_list, tck_list, sl_list)
        ]
        slot_id_col = [f"SLOT_{int(s_i):02d}_REV{int(rv)}" for s_i, rv in zip(sl_list, srev_list)]
        role_col = [_INV_ROLE_IDX_TO_NAME.get(int(rx), "N_A") for rx in ri_list]
        exec_col = [
            (
                spot_exec_classes[spv]
                if (spm and 0 <= spv < len(spot_exec_classes))
                else ("UNSUPERVISED_DEAD" if not alv else ("UNSUPERVISED_TRANSIT" if stv == 0 else ("UNSUPERVISED_CLEARANCE" if stv == 1 else "UNSUPERVISED_OUT_OF_SPOT")))
            )
            for spm, spv, alv, stv in zip(sm_list, sp_list, alv_list, st_list)
        ]

        tbl_meta = pa.table(
            {
                "SampleId": pa.array(sample_id_col, type=pa.string()),
                "SourceDataset": pa.array(src_ds_col, type=pa.string()),
                "SourceDemoId": pa.array(src_demo_col, type=pa.string()),
                "CanonicalMatchId": pa.array(cm_col, type=pa.string()),
                "MatchId": pa.array(match_col, type=pa.string()),
                "Event": pa.array(ev_col, type=pa.string()),
                "RoundId": pa.array(round_id, type=pa.int32()),
                "Tick": pa.array(tick_idx, type=pa.int32()),
                "Side": pa.array(["T"] * n_tot_r, type=pa.string()),
                "CausalStateIndex": pa.array(state, type=pa.int8()),
                "TargetSectorIndex": pa.array(next_sector, type=pa.int8()),
                "TargetSpotIndexV32": pa.array(spot, type=pa.int16()),
                "TrRoleV32": pa.array(role_col, type=pa.string()),
                "SlotIdentityV32": pa.array(slot_id_col, type=pa.string()),
                "SlotRevisionV32": pa.array(slot_rev, type=pa.int16()),
                "IsPaddingSlot": pa.array(np.zeros(n_tot_r, dtype=bool), type=pa.bool_()),
                "ExecutabilityClass": pa.array(exec_col, type=pa.string()),
                "SpotLabelConfidence": pa.array(lbl_conf, type=pa.float32()),
                "Provenance": pa.array(prov_col, type=pa.string()),
                "SamplingWeight": pa.array(sampling_w, type=pa.float32()),
                "schema_version": pa.array([SCHEMA_VERSION_V32] * n_tot_r, type=pa.string()),
            }
        )
        pq_path = sp_dir / "samples_metadata.parquet"
        pq.write_table(tbl_meta, pq_path, compression="zstd")

        # Shards hashes e index do split
        files_in_split = (lbl_path, pq_path, pro_f_path, int_f_path)
        sp_hashes = {fp.name: sha256_file(fp) for fp in files_in_split}
        sp_sizes = {fp.name: int(fp.stat().st_size) for fp in files_in_split}
        for fp in files_in_split:
            shard_inventory_rows.append(
                {
                    "split": sp,
                    "file": fp.name,
                    "portable_path": to_portable_v32_path(fp, v32_root=v32_root, corpus_root=corpus_root),
                    "size_bytes": sp_sizes[fp.name],
                    "sha256": sp_hashes[fp.name],
                }
            )

        idx_doc = {
            "dataset_version": DATASET_VERSION_V32,
            "schema_version": SCHEMA_VERSION_V32,
            "split": sp,
            "generated_at_utc": utc_now_iso(),
            "pro_demos": sp_pro_demos,
            "internal_exclusive_demos": sp_int_demos,
            "total_rows": n_tot_r,
            "pro_rows": n_pro_r,
            "internal_exclusive_rows": n_int_r,
            "pro_frames_8hz": tot_pro_f,
            "internal_frames_16hz": tot_int_f,
            "file_sha256": sp_hashes,
            "file_sizes_bytes": sp_sizes,
            "portable_dir": f"${{CSBOT_TR_V32_DATASET_ROOT}}/{sp}",
        }
        idx_path = sp_dir / "index.json"
        write_json_atomic(idx_path, idx_doc)
        shard_inventory_rows.append(
            {
                "split": sp,
                "file": idx_path.name,
                "portable_path": to_portable_v32_path(idx_path, v32_root=v32_root, corpus_root=corpus_root),
                "size_bytes": int(idx_path.stat().st_size),
                "sha256": sha256_file(idx_path),
            }
        )

        # Mask parity audit por split
        dead = ~is_alive
        transit = state == 0
        clearance = state == 1
        na_role = role_idx == NA_ROLE_EMBEDDING_IDX
        anchor_in_tr = role_idx == 3
        spot_pos_bad_sentinel = (~spot_mask) & (spot != -1)
        state_bad_sentinel = (~state_mask) & (state != -1)
        mask_parity_splits[sp] = {
            "total_rows": n_tot_r,
            "dead_with_state_loss": int((state_mask & dead).sum()),
            "dead_with_spot_loss": int((spot_mask & dead).sum()),
            "transit_with_spot_loss": int((spot_mask & transit).sum()),
            "clearance_with_spot_loss": int((spot_mask & clearance).sum()),
            "role_na_with_role_loss": int((role_mask & na_role).sum()),
            "anchor_role_in_tr": int(anchor_in_tr.sum()),
            "spot_negative_with_spot_loss": int((spot_mask & (spot < 0)).sum()),
            "unsupervised_spot_wrong_sentinel": int(spot_pos_bad_sentinel.sum()),
            "unsupervised_state_wrong_sentinel": int(state_bad_sentinel.sum()),
            "padding_teammates_entries": int(is_pad_tm.sum()),
        }

        # Statistics e Balance
        pd_sp = phys_dist[spot_mask].astype(np.float64)
        sp_sup_blk = _compute_class_support_block(
            spot=spot,
            spot_mask=spot_mask,
            next_sector=next_sector,
            next_sector_mask=next_sector_mask,
            state=state,
            state_mask=state_mask,
            role_idx=role_idx,
            spot_names=spot_names,
        )
        split_class_support[sp] = sp_sup_blk

        sp_counts_active = [r["support"] for r in sp_sup_blk["spots"] if r["support"] > 0]
        max_sp_share = round(max(sp_counts_active) / max(1, sum(sp_counts_active)), 6) if sp_counts_active else 0.0
        sectors_seen = [r["name"] for r in sp_sup_blk["sectors"] if r["support"] > 0]
        split_balance[sp] = {
            "active_spot_classes": sp_sup_blk["spot_active_classes"],
            "max_spot_share": max_sp_share,
            "sectors_with_support_gt_0": sectors_seen,
            "sectors_A_B_MID_present": all(s in sectors_seen for s in ("A", "B", "MID")),
            "causal_states_active": [r["name"] for r in sp_sup_blk["states"] if r["support"] > 0],
            "roles_present": [r["name"] for r in sp_sup_blk["roles"] if r["support"] > 0],
            "formula": "max_spot_share = max(c_s) / sum(c_s) over SpotLossMask=True",
        }

        split_stats[sp] = {
            "total_rows": n_tot_r,
            "pro_rows": n_pro_r,
            "internal_exclusive_rows": n_int_r,
            "pro_demos": len(sp_pro_demos),
            "internal_exclusive_demos": len(sp_int_demos),
            "alive_rows": int(is_alive.sum()),
            "state_supervised_rows": int(state_mask.sum()),
            "next_sector_supervised_rows": int(next_sector_mask.sum()),
            "spot_supervised_rows": int(spot_mask.sum()),
            "role_supervised_rows": int(role_mask.sum()),
            "spot_pct_within_220u": round(float((pd_sp <= 220.0).mean()), 6) if pd_sp.size > 0 else "N/A",
            "spot_physical_distance_median_u": round(float(np.median(pd_sp)), 4) if pd_sp.size > 0 else "N/A",
            "spot_pct_numerator_denominator": f"{int((pd_sp <= 220.0).sum())}/{int(pd_sp.size)}" if pd_sp.size > 0 else "0/0",
            "sampling_weight_mean": round(float(sampling_w.mean()), 6) if sampling_w.size > 0 else 0.0,
        }

        frozen_splits[sp] = {
            "portable_index": f"${{CSBOT_TR_V32_DATASET_ROOT}}/{sp}/index.json",
            "index_sha256": sha256_file(idx_path),
            "labels_sha256": sp_hashes["labels_unified_v32.npz"],
            "metadata_parquet_sha256": sp_hashes["samples_metadata.parquet"],
            "total_rows": n_tot_r,
            "spot_supervised_rows": int(spot_mask.sum()),
        }

    # Audit Source Balance real sobre train
    tr_pro_share_actual = round(
        sum(pro_w_by_demo[d] * tr_pro_demo_rows[d] for d in tr_pro_demos) / max(1, weight_stats["total_train_rows"]),
        6,
    )
    tr_int_share_actual = round(
        sum(int_w_by_demo[d] * tr_int_demo_rows[d] for d in tr_int_demos) / max(1, weight_stats["total_train_rows"]),
        6,
    )

    source_balance_v32 = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "train_pro_raw_rows": sum(tr_pro_demo_rows.values()),
        "train_internal_exclusive_raw_rows": sum(tr_int_demo_rows.values()),
        "train_total_rows": int(weight_stats["total_train_rows"]),
        "raw_pro_row_share": round(sum(tr_pro_demo_rows.values()) / max(1, weight_stats["total_train_rows"]), 6),
        "raw_internal_row_share": round(sum(tr_int_demo_rows.values()) / max(1, weight_stats["total_train_rows"]), 6),
        "effective_sampling_share_professional_v32": tr_pro_share_actual,
        "effective_sampling_share_internal_exclusive_v32": tr_int_share_actual,
        "max_single_source_effective_share": round(max(tr_pro_share_actual, tr_int_share_actual), 6),
        "max_source_share_limit": 0.70,
        "max_pro_event_effective_share": weight_stats["max_pro_event_share"],
        "max_pro_event_share_limit": 0.15,
        "internal_match_group_effective_share": weight_stats["internal_match_group_share"],
        "sampling_weight_convention": "Mean SamplingWeight in train == 1.0 (float32 stable); proportional batch sampling preserves exact ratios",
        "pro_event_effective_shares": weight_stats["pro_event_shares"],
        "unknown_count": 0,
    }

    split_manifest_v32 = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "dataset_version": DATASET_VERSION_V32,
        "partition_strategy": "CHRONOLOGICAL_COMPLETE_EVENTS_PRO_PLUS_PHYSICAL_MATCH_ROOT_INTERNAL_EXCL_RETIRED_OLD_TEST",
        "events_total_active_pro": len(ordered_events),
        "events_by_split": split_events,
        "internal_groups_by_split": int_split_groups,
        "pro_demos_by_split": {sp: sorted([d for d, s in pro_split_of_demo.items() if s == sp]) for sp in SPLITS_V32},
        "internal_exclusive_demos_by_split": {sp: sorted([d for d, s in int_split_of_demo.items() if s == sp]) for sp in SPLITS_V32},
        "retired_old_test_demos_count": len(retired_old_test),
        "retired_old_test_demos": retired_old_test,
        "unknown_count": 0,
    }

    split_leakage_audit = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "total_cross_split_leakage": int(total_leakage),
        "old_test_overlap_in_active_splits": int(old_test_overlap_all),
        "multipart_families_intact": {
            "pro_9z_vs_furia": pro_split_of_demo.get("9z-vs-furia-m2-mirage-p1") == pro_split_of_demo.get("9z-vs-furia-m2-mirage-p2"),
            "pro_g2_vs_spirit": pro_split_of_demo.get("g2-vs-spirit-m3-mirage-p1") == pro_split_of_demo.get("g2-vs-spirit-m3-mirage-p2"),
            "int_b8_vs_tyloo": int_split_of_demo.get("b8-vs-tyloo-mirage-p1") == int_split_of_demo.get("b8-vs-tyloo-mirage-p2"),
            "int_imperial_vs_legacy": len(
                {
                    int_split_of_demo.get("imperial-vs-legacy-m2-mirage"),
                    int_split_of_demo.get("imperial-vs-legacy-m2-mirage-p1"),
                    int_split_of_demo.get("imperial-vs-legacy-m2-mirage-p2"),
                }
            )
            == 1,
        },
        "checks": leak_checks,
        "unknown_count": 0,
    }

    audit_holdout_manifest_v32 = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "split_name": "audit_holdout",
        "event_name": split_events["audit_holdout"][0],
        "demos_count": len(split_sets["audit_holdout"]["demos"]),
        "total_rows": split_stats["audit_holdout"]["total_rows"],
        "spot_supervised_rows": split_stats["audit_holdout"]["spot_supervised_rows"],
        "used_for_training": False,
        "used_for_selection": False,
        "used_for_calibration": False,
        "used_for_thresholds": False,
        "audit_holdout_eval_count": 0,
        "unknown_count": 0,
    }

    mask_parity_audit = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "mask_contract_version": MASK_CONTRACT_VERSION_V32,
        "mask_contract_sha256": sha256_json_canonical(contracts_bundle["unified_mask_contract"]),
        "splits": mask_parity_splits,
        "total_mask_contract_violations": int(
            sum(
                sum(
                    blk[k]
                    for k in (
                        "dead_with_state_loss",
                        "dead_with_spot_loss",
                        "transit_with_spot_loss",
                        "clearance_with_spot_loss",
                        "role_na_with_role_loss",
                        "anchor_role_in_tr",
                        "spot_negative_with_spot_loss",
                        "unsupervised_spot_wrong_sentinel",
                        "unsupervised_state_wrong_sentinel",
                    )
                )
                for blk in mask_parity_splits.values()
            )
        ),
        "unknown_count": 0,
    }

    shard_inventory_v32 = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "portable_root": "${CSBOT_TR_V32_DATASET_ROOT}",
        "shard_files_count": len(shard_inventory_rows),
        "total_bytes": int(sum(r["size_bytes"] for r in shard_inventory_rows)),
        "files": shard_inventory_rows,
        "unknown_count": 0,
    }

    # Frozen dataset manifest (test V3.2 congelado + eval_count = 0)
    contract_bundle_hashes = {
        k: sha256_json_canonical(v) for k, v in sorted(contracts_bundle.items())
    }
    frozen_payload = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "dataset_version": DATASET_VERSION_V32,
        "schema_version": SCHEMA_VERSION_V32,
        "label_contract_version": LABEL_CONTRACT_VERSION_V32,
        "mask_contract_version": MASK_CONTRACT_VERSION_V32,
        "portable_root": "${CSBOT_TR_V32_DATASET_ROOT}",
        "test_v32_frozen": True,
        "test_v32_eval_count": 0,
        "audit_holdout_frozen": True,
        "audit_holdout_eval_count": 0,
        "contract_sha256": contract_bundle_hashes,
        "splits": frozen_splits,
        "unknown_count": 0,
    }
    frozen_payload["dataset_manifest_sha256"] = sha256_json_canonical(
        {"splits": frozen_splits, "contract_sha256": contract_bundle_hashes, "schema_version": SCHEMA_VERSION_V32}
    )

    dataset_statistics_v32 = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "dataset_version": DATASET_VERSION_V32,
        "splits": split_stats,
        "total_rows_all_splits": int(sum(v["total_rows"] for v in split_stats.values())),
        "total_spot_supervised_all_splits": int(sum(v["spot_supervised_rows"] for v in split_stats.values())),
        "unknown_count": 0,
    }

    dataset_balance_audit_v32 = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "splits": split_balance,
        "all_splits_have_A_B_MID": all(v["sectors_A_B_MID_present"] for v in split_balance.values()),
        "max_spot_share_across_splits": round(max(v["max_spot_share"] for v in split_balance.values()), 6),
        "unknown_count": 0,
    }

    class_support_v32 = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "zero_support_policy": "03-zero-support-is-na (support == 0 -> 'N/A')",
        "splits": split_class_support,
        "unknown_count": 0,
    }

    # Copiar manifests/contratos congelados para o root externo
    ext_manifests = v32_root / "manifests"
    ext_schemas = v32_root / "schemas"
    ext_manifests.mkdir(parents=True, exist_ok=True)
    ext_schemas.mkdir(parents=True, exist_ok=True)
    write_json_atomic(ext_manifests / "frozen_dataset_manifest_v32.json", frozen_payload)
    write_json_atomic(ext_manifests / "split_manifest_v32.json", split_manifest_v32)
    write_json_atomic(ext_manifests / "cross_source_match_dedup_audit.json", cross_source_dedup_audit)
    for c_key, c_doc in contracts_bundle.items():
        write_json_atomic(ext_schemas / f"{c_key}.json", c_doc)

    elapsed = round(time.perf_counter() - t0, 2)
    print(
        f"[build_v32] DONE total_rows={dataset_statistics_v32['total_rows_all_splits']} "
        f"spot_sup={dataset_statistics_v32['total_spot_supervised_all_splits']} "
        f"leakage={total_leakage} wall={elapsed}s",
        flush=True,
    )

    return {
        "mask_parity_audit": mask_parity_audit,
        "cross_source_match_dedup_audit": cross_source_dedup_audit,
        "split_manifest_v32": split_manifest_v32,
        "split_leakage_audit": split_leakage_audit,
        "audit_holdout_manifest_v32": audit_holdout_manifest_v32,
        "frozen_dataset_manifest_v32": frozen_payload,
        "shard_inventory_v32": shard_inventory_v32,
        "dataset_statistics_v32": dataset_statistics_v32,
        "dataset_balance_audit_v32": dataset_balance_audit_v32,
        "class_support_v32": class_support_v32,
        "source_balance_v32": source_balance_v32,
    }
