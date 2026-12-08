"""FASE E / F / G: Composição lógica multi-fonte, cache causal 16Hz no D: e samplers controlados TR."""

from __future__ import annotations

import json
import math
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

import numpy as np
import pyarrow.parquet as pq
import torch

from . import (
    CANDIDATE_ROOT,
    DATASET_VERSION,
    MARCO,
    PRO_CORPUS_REPORT_DIR,
    REPO_ARTIFACT_DIR,
    REPO_ROOT,
    json_load,
    resolve_corpus_root,
    sha256_file,
    utc_now_iso,
    write_json_atomic,
)

PHASE3A_DIR = REPO_ROOT / "tools" / "phase3a_training"
if str(PHASE3A_DIR) not in sys.path:
    sys.path.insert(0, str(PHASE3A_DIR))

import v3_common_2b108 as C  # noqa: E402
from v3_data_2b108 import CandidateMaskBuilder, SplitData  # noqa: E402

CACHE_VERSION = "tr_v3_1_cache_16hz_v1"

ROLE_REMAP = {
    "SUPPORT": "SUPPORT",
    "BOMB_CARRIER": "BOMB_CARRIER",
    "SECOND_ENTRY": "SECOND_ENTRY",
    "ANCHOR": "ANCHOR",
    "RETAKE_ENTRY": "RETAKE_ENTRY",
    "ENTRY": "ENTRY",
    "LURK": "LURKER",
    "LURKER": "LURKER",
    "AWPER": "AWPER",
    "ROTATOR": "ROTATOR",
    "RETAKE_COVER": "RETAKE_COVER",
    "N/A": "SUPPORT",
}


def _encode_weapon_cat(w: str) -> float:
    if not w:
        return 0.0
    s = w.lower().replace("-", "").replace(" ", "")
    if "knife" in s or "bayonet" in s or "karambit" in s or "daggers" in s:
        return 0.2
    if "awp" in s or "ssg08" in s or "scar20" in s or "g3sg1" in s:
        return 1.0
    if any(k in s for k in ("ak47", "m4a1", "m4a4", "galil", "famas", "aug", "sg55")):
        return 0.8
    if any(k in s for k in ("mac10", "mp9", "mp7", "mp5", "ump45", "p90", "bizon")):
        return 0.6
    return 0.4


def _load_role_to_idx_lookup() -> dict[str, int]:
    return {k: C.ROLE_MAP[v] for k, v in ROLE_REMAP.items()}


def build_logical_composition_manifest(
    corpus_root: Path | None = None,
    repo_artifact_dir: Path | None = None,
    repo_root: Path | None = None,
) -> dict[str, Any]:
    """FASE E: Cria visao logica multi-fonte sem copiar/alterar datasets de origem."""
    r_root = (repo_root or REPO_ROOT).resolve()
    c_root = resolve_corpus_root(corpus_root)
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()

    frozen = json_load(art_dir / "frozen_dataset_manifest.json")
    label_audit = json_load(art_dir / "spot_supervision_quality_audit.json")
    comp_21a = json_load(PRO_CORPUS_REPORT_DIR / "dataset_composition_manifest.json")

    # Resumir base interna TR (somente leitura de labels_{split}.npz)
    internal_stats: dict[str, Any] = {}
    internal_roles = Counter()
    internal_states = Counter()
    internal_sectors = Counter()
    internal_spots = Counter()
    internal_tr_total = 0
    internal_tr_spot = 0

    for sp in ("train", "validation", "test"):
        lp = r_root / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels" / f"labels_{sp}.npz"
        with np.load(lp, allow_pickle=False) as z:
            tr = z["team"] == 1
            n_tr = int(tr.sum())
            sm = tr & (z["spot_mask"] > 0.5)
            n_sm = int(sm.sum())
            internal_tr_total += n_tr
            internal_tr_spot += n_sm
            internal_stats[sp] = {"tr_rows": n_tr, "spot_supervised_rows": n_sm}
            for idx_r, cnt in zip(*np.unique(z["role_idx"][tr], return_counts=True)):
                internal_roles[C.ROLE_NAMES[int(idx_r)]] += int(cnt)
            for idx_st, cnt in zip(*np.unique(z["state"][tr], return_counts=True)):
                internal_states[C.STATE_NAMES[int(idx_st)]] += int(cnt)
            nm = tr & (z["next_sector_mask"] > 0.5)
            for idx_sec, cnt in zip(*np.unique(z["next_sector"][nm], return_counts=True)):
                internal_sectors[C.NEXT_SECTOR_NAMES[int(idx_sec)]] += int(cnt)
            for idx_sp, cnt in zip(*np.unique(z["spot"][sm], return_counts=True)):
                internal_spots[int(idx_sp)] += int(cnt)

    pro_view_21a = comp_21a["logical_views"][1]
    event_weights = pro_view_21a.get("event_sampling_weights", {})
    spot_sup = label_audit["spot_supervised_audit"]

    doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "physical_mutation_of_sources": False,
        "ct_training_included": False,
        "specialized_tr_architecture": {
            "model_class": "PositioningTransformerV2RealTemporal",
            "side_specialization": "TR_ONLY",
            "interface": "8 inputs / 14 outputs (identica ao V3)",
            "target_onnx_path": "models/positioning/de_mirage_positioning_hybrid_v3_1_tr_candidate.onnx",
            "v3_ct_onnx_frozen": "models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx",
        },
        "sources": [
            {
                "source_id": "internal_old_tr_readonly",
                "location": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels + datasets/mirage_v2/positioning_v2_spot_target_v2/full",
                "data_nature": "REAL",
                "physical_mutation": False,
                "splits": internal_stats,
                "total_tr_rows": internal_tr_total,
                "total_spot_supervised": internal_tr_spot,
                "roles": dict(internal_roles),
                "states": dict(internal_states),
                "next_sectors": dict(internal_sectors),
                "active_spot_classes": len(internal_spots),
                "provenance": "original_mirage_v2_npz_444_demos_16hz",
                "sampling_weight_policy": "1.0 - professional_sampling_share (selected via ablation on validation)",
            },
            {
                "source_id": DATASET_VERSION,
                "location": f"${{CSBOT_PRO_MIRAGE_CORPUS_ROOT}}/{DATASET_VERSION}",
                "dataset_manifest_sha256": frozen["dataset_manifest_sha256"],
                "data_nature": "REAL",
                "physical_mutation": False,
                "splits": {
                    sp: {
                        "tr_rows": frozen["row_counts_by_split"].get(sp, 0),
                        "spot_supervised_rows": frozen["spot_supervised_by_split"].get(sp, 0),
                    }
                    for sp in ("train", "validation", "test", "audit_holdout")
                },
                "total_tr_rows": sum(frozen["row_counts_by_split"].values()),
                "total_spot_supervised": spot_sup["total_spot_supervised_rows"],
                "roles_spot_supervised": spot_sup["role_distribution"],
                "states_spot_supervised": spot_sup["state_distribution"],
                "sectors_spot_supervised": spot_sup["sector_distribution"],
                "active_spot_classes": spot_sup["active_spot_classes"],
                "authority_eligibility": spot_sup["authority_eligible_distribution"],
                "provenance": spot_sup["provenance_distribution"],
                "event_weights_count": len(event_weights),
                "sampling_weight_policy": "professional_sampling_share in {0.25, 0.40, 0.50, 0.60} with role/spot/event balance",
            },
            {
                "source_id": "approved_internal_cs2_captures",
                "location": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_shadow_authority_parity_v1/raw_shadow30 + tr_single_authority_telemetry_fix_v1/raw_canary30",
                "data_nature": "REAL",
                "physical_mutation": False,
                "role_in_phase": "OFFLINE_REPLAY_ONLY (not used in gradient updates)",
                "default_sampling_weight": 0.0,
            },
        ],
    }
    write_json_atomic(art_dir / "dataset_composition_manifest.json", doc)
    return doc


def _encode_demo_shard_to_8hz(
    shard_path: Path,
    role_code_default: float = 0.25,
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray, dict[int, int], dict[tuple[int, int], tuple[int, np.ndarray]]]:
    """Converte parquet_shard em tensores 8Hz [N_ticks, 10, 18] float16 de forma vetorizada."""
    cols = [
        "RoundId",
        "Tick",
        "GameTime",
        "FreezeTime",
        "Side",
        "SlotOrStableDemoPlayerId",
        "IsAlive",
        "PositionX",
        "PositionY",
        "PositionZ",
        "VelocityX",
        "VelocityY",
        "VelocityZ",
        "ViewYaw",
        "ViewPitch",
        "Health",
        "Armor",
        "Weapon",
        "HasC4",
        "C4State",
    ]
    t = pq.read_table(shard_path, columns=cols)
    df = t.to_pandas().sort_values(["RoundId", "Tick", "SlotOrStableDemoPlayerId"], kind="mergesort").reset_index(drop=True)

    rounds = df["RoundId"].to_numpy(dtype=np.int32)
    ticks = df["Tick"].to_numpy(dtype=np.int32)
    gt = df["GameTime"].to_numpy(dtype=np.float32)
    freeze = df["FreezeTime"].to_numpy(dtype=bool)
    side = df["Side"].astype(str).to_numpy()
    slot_id = df["SlotOrStableDemoPlayerId"].to_numpy(dtype=np.int32)
    alive = df["IsAlive"].to_numpy(dtype=bool)
    px = df["PositionX"].to_numpy(dtype=np.float32)
    py = df["PositionY"].to_numpy(dtype=np.float32)
    pz = df["PositionZ"].to_numpy(dtype=np.float32)
    vx = df["VelocityX"].to_numpy(dtype=np.float32)
    vy = df["VelocityY"].to_numpy(dtype=np.float32)
    vz = df["VelocityZ"].to_numpy(dtype=np.float32)
    yaw = df["ViewYaw"].to_numpy(dtype=np.float32)
    pitch = df["ViewPitch"].to_numpy(dtype=np.float32)
    hp = df["Health"].to_numpy(dtype=np.float32)
    armor = df["Armor"].to_numpy(dtype=np.float32)
    wpn = df["Weapon"].astype(str).to_numpy()
    has_c4 = df["HasC4"].to_numpy(dtype=bool)
    c4st = df["C4State"].astype(str).to_numpy()

    n_rows = len(df)
    rt_keys = rounds.astype(np.int64) * 10_000_000 + ticks.astype(np.int64)
    _, tk_first_idx, tk_inv = np.unique(rt_keys, return_index=True, return_inverse=True)
    n_ticks = len(tk_first_idx)

    frames = np.zeros((n_ticks, 10, 18), dtype=np.float16)
    round_start_t: dict[int, int] = {}
    teammate_map: dict[tuple[int, int], tuple[int, np.ndarray]] = {}

    pos_arr = np.full(n_rows, -1, dtype=np.int8)
    f_end_gt_row = np.zeros(n_rows, dtype=np.float32)
    pl_gt_row = np.full(n_rows, np.nan, dtype=np.float32)

    r_unique, r_starts = np.unique(rounds, return_index=True)
    r_ends = np.append(r_starts[1:], n_rows)
    for r_val, rs_i, re_i in zip(r_unique.tolist(), r_starts.tolist(), r_ends.tolist()):
        r_i = int(r_val)
        sl_slice = slot_id[rs_i:re_i]
        sd_slice = side[rs_i:re_i]
        slots_in_round = sorted({int(s) for s in sl_slice.tolist()})
        slot_pos_lookup = {s: idx for idx, s in enumerate(slots_in_round[:10])}
        tr_slot_ids = sorted({int(s) for s in sl_slice[sd_slice == "TR"].tolist()})
        tr_positions = [slot_pos_lookup[s] for s in tr_slot_ids if s in slot_pos_lookup]
        for s in tr_slot_ids:
            if s not in slot_pos_lookup:
                continue
            p_self = slot_pos_lookup[s]
            mates = [p for p in tr_positions if p != p_self][:4]
            while len(mates) < 4:
                mates.append(-1)
            teammate_map[(r_i, s)] = (p_self, np.array(mates, dtype=np.int8))

        round_start_t[r_i] = int(tk_inv[rs_i])
        fr_sub = freeze[rs_i:re_i]
        gt_sub = gt[rs_i:re_i]
        c4_sub = c4st[rs_i:re_i]
        non_frz = ~fr_sub
        f_end_gt_row[rs_i:re_i] = float(gt_sub[non_frz][0]) if non_frz.any() else float(gt_sub[0])
        pl_m = c4_sub == "PLANTED"
        if pl_m.any():
            pl_gt_row[rs_i:re_i] = float(gt_sub[pl_m][0])

        # Vectorized slot->pos lookup intra-round
        max_sl = max(slot_pos_lookup.keys()) if slot_pos_lookup else 0
        min_sl = min(slot_pos_lookup.keys()) if slot_pos_lookup else 0
        if 0 <= min_sl and max_sl < 4096:
            lut = np.full(max_sl + 1, -1, dtype=np.int8)
            for s, p in slot_pos_lookup.items():
                lut[s] = p
            pos_arr[rs_i:re_i] = lut[np.clip(sl_slice, 0, max_sl)]
        else:
            pos_arr[rs_i:re_i] = np.array([slot_pos_lookup.get(int(s), -1) for s in sl_slice], dtype=np.int8)

    m_valid = pos_arr >= 0
    tk_v = tk_inv[m_valid]
    pos_v = pos_arr[m_valid]
    is_tr_v = side[m_valid] == "TR"
    is_al_v = alive[m_valid]
    planted_v = np.isin(c4st[m_valid], ("PLANTED", "DEFUSING", "EXPLODED", "DEFUSED"))

    gt_v = gt[m_valid]
    frz_v = freeze[m_valid]
    f_end_v = f_end_gt_row[m_valid]
    pl_v = pl_gt_row[m_valid]
    has_pl_gt = planted_v & (~np.isnan(pl_v))
    rt_v = np.where(frz_v, 115.0, np.where(has_pl_gt, np.maximum(0.0, 40.0 - (gt_v - pl_v)), np.maximum(0.0, 115.0 - (gt_v - f_end_v))))

    u_wpn, inv_wpn = np.unique(wpn[m_valid], return_inverse=True)
    wpn_lut = np.array([_encode_weapon_cat(w) for w in u_wpn], dtype=np.float32)
    wpn_cat_v = wpn_lut[inv_wpn]

    yr_v = yaw[m_valid] * np.float32(math.pi / 180.0)
    feat_v = np.zeros((len(tk_v), 18), dtype=np.float32)
    feat_v[:, 13] = is_tr_v.astype(np.float32)
    feat_v[:, 14] = is_al_v.astype(np.float32)
    feat_v[:, 16] = planted_v.astype(np.float32)
    feat_v[:, 17] = np.clip(rt_v / 115.0, 0.0, 1.0)

    al = is_al_v
    feat_v[al, 0] = np.clip(px[m_valid][al] / 4096.0, -1.5, 1.5)
    feat_v[al, 1] = np.clip(py[m_valid][al] / 4096.0, -1.5, 1.5)
    feat_v[al, 2] = np.clip(pz[m_valid][al] / 1024.0, -1.5, 1.5)
    feat_v[al, 3] = np.clip(vx[m_valid][al] / 250.0, -1.5, 1.5)
    feat_v[al, 4] = np.clip(vy[m_valid][al] / 250.0, -1.5, 1.5)
    feat_v[al, 5] = np.clip(vz[m_valid][al] / 250.0, -1.5, 1.5)
    feat_v[al, 6] = np.cos(yr_v[al])
    feat_v[al, 7] = np.sin(yr_v[al])
    feat_v[al, 8] = np.clip(pitch[m_valid][al] / 90.0, -1.0, 1.0)
    feat_v[al, 9] = np.clip(hp[m_valid][al] / 100.0, 0.0, 1.0)
    feat_v[al, 10] = np.clip(armor[m_valid][al] / 100.0, 0.0, 1.0)
    feat_v[al, 11] = wpn_cat_v[al]
    feat_v[al, 12] = np.float32(role_code_default)
    feat_v[al, 15] = has_c4[m_valid][al].astype(np.float32)

    np.nan_to_num(feat_v, copy=False, nan=0.0, posinf=1.5, neginf=-1.5)
    frames[tk_v, pos_v] = feat_v.astype(np.float16)

    # Sorted composite int64 keys para busca O(log N) em NumPy: r*10^12 + tick*10^4 + slot (slot pode ate ~1000)
    tr_sel = m_valid & (side == "TR")
    shard_keys = (
        rounds[tr_sel].astype(np.int64) * 10_000_000_000
        + ticks[tr_sel].astype(np.int64) * 10_000
        + slot_id[tr_sel].astype(np.int64)
    )
    shard_t_idx = tk_inv[tr_sel].astype(np.int32)
    shard_pos = pos_arr[tr_sel].astype(np.int8)
    s_ord = np.argsort(shard_keys, kind="mergesort")
    return frames, shard_keys[s_ord], shard_t_idx[s_ord], shard_pos[s_ord], round_start_t, teammate_map


def build_professional_split_cache(
    split: str,
    corpus_root: Path | None = None,
    repo_artifact_dir: Path | None = None,
    *,
    allow_test_eval: bool = False,
) -> dict[str, Any]:
    """Constroi cache compacto 8Hz (interpolado causalmente a 16Hz em lote) no disco D:."""
    if split == "test" and not allow_test_eval:
        raise RuntimeError("TEST_CACHE_BLOCKED_BEFORE_FASE_J")

    c_root = resolve_corpus_root(corpus_root)
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    cache_dir = c_root / "v3_1_train_cache" / split
    idx_json = cache_dir / "index.json"
    frames_npy = cache_dir / "frames_8hz.f16.npy"
    labels_npz = cache_dir / "labels_tr.npz"
    if idx_json.exists() and frames_npy.exists() and labels_npz.exists():
        meta = json_load(idx_json)
        if meta.get("cache_version") == CACHE_VERSION:
            return meta

    cache_dir.mkdir(parents=True, exist_ok=True)
    split_lock = json_load(art_dir / "corpus_split_lock_final.json")
    s_recs = [
        json.loads(l)
        for l in (c_root / "manifests" / "processed_shards_manifest.jsonl").read_text(encoding="utf-8").splitlines()
        if l.strip()
    ]
    shard_by_id = {r["demo_id"]: Path(r["shard_path"]) for r in s_recs if r.get("quality_status") == "ACCEPTED"}

    demo_to_split = split_lock["demo_to_split"]
    demos = sorted(
        did
        for did, info in demo_to_split.items()
        if info["AssignedSplit"] == split and info["Classification"] != "OVERLAP_IDENTITY_AMBIGUOUS"
    )

    t0 = time.perf_counter()
    ds_split_dir = c_root / "dataset_v3_1" / split
    parquets = sorted(ds_split_dir.glob("*.parquet"))
    ds_cols = [
        "DemoId",
        "RoundId",
        "Tick",
        "SlotOrStableDemoPlayerId",
        "Event",
        "PositioningState",
        "MacroSector",
        "Role",
        "SpotIndex",
        "SpotLossMask",
        "RoundPhase",
        "HasContact",
        "AuthorityEligible",
        "LabelConfidence",
    ]
    print(f"[cache:{split}] reading {len(parquets)} parquet parts for {len(demos)} demos...", flush=True)
    demo_set = set(demos)
    rows_by_demo: dict[str, list[Any]] = defaultdict(list)
    for pq_f in parquets:
        tbl = pq.read_table(pq_f, columns=ds_cols)
        dids = tbl["DemoId"].to_pylist()
        local_groups: dict[str, list[int]] = defaultdict(list)
        for row_i, did in enumerate(dids):
            if did in demo_set:
                local_groups[did].append(row_i)
        for did, idx_list in local_groups.items():
            rows_by_demo[did].append(tbl.take(idx_list))

    import pyarrow as pa

    role_lookup = _load_role_to_idx_lookup()
    events_seen: dict[str, int] = {}

    frame_chunks: list[np.ndarray] = []
    out_lists: dict[str, list[np.ndarray]] = defaultdict(list)
    demo_meta: dict[str, Any] = {}
    cur_offset = 0

    for d_code, did in enumerate(demos):
        shard_p = shard_by_id[did]
        frames_d, sh_keys, sh_tidx, sh_pos, rstart_d, tm_map_d = _encode_demo_shard_to_8hz(shard_p)
        n_fr = int(frames_d.shape[0])
        frame_chunks.append(frames_d)

        tbl_d = pa.concat_tables(rows_by_demo[did])
        df_d = tbl_d.to_pandas().sort_values(["RoundId", "SlotOrStableDemoPlayerId", "Tick"], kind="mergesort").reset_index(drop=True)
        nr = len(df_d)

        rids = df_d["RoundId"].to_numpy(dtype=np.int32)
        tks = df_d["Tick"].to_numpy(dtype=np.int32)
        slots_orig = df_d["SlotOrStableDemoPlayerId"].to_numpy(dtype=np.int32)
        states_s = df_d["PositioningState"].astype(str).to_numpy()
        macros_s = df_d["MacroSector"].astype(str).to_numpy()
        roles_s = df_d["Role"].astype(str).to_numpy()
        spots_arr = df_d["SpotIndex"].to_numpy(dtype=np.int16)
        spot_msk_arr = df_d["SpotLossMask"].to_numpy(dtype=bool)
        phases_s = df_d["RoundPhase"].astype(str).to_numpy()
        contact_arr = df_d["HasContact"].to_numpy(dtype=bool)
        auth_arr = df_d["AuthorityEligible"].to_numpy(dtype=bool)
        conf_arr = df_d["LabelConfidence"].to_numpy(dtype=np.float32)
        ev_s = str(df_d["Event"].iat[0]) if nr > 0 else "UNKNOWN"
        ev_id = events_seen.setdefault(ev_s, len(events_seen))

        # Vectorized searchsorted against sorted sh_keys
        q_keys = (
            rids.astype(np.int64) * 10_000_000_000
            + tks.astype(np.int64) * 10_000
            + slots_orig.astype(np.int64)
        )
        pos_s = np.searchsorted(sh_keys, q_keys, side="left")
        in_bounds = pos_s < len(sh_keys)
        pos_safe = np.minimum(pos_s, max(0, len(sh_keys) - 1))
        valid_keep = in_bounds & (sh_keys[pos_safe] == q_keys) if len(sh_keys) > 0 else np.zeros(nr, dtype=bool)
        t_idx_arr = np.where(valid_keep, sh_tidx[pos_safe], 0).astype(np.int32)
        slot_pos_arr = np.where(valid_keep, sh_pos[pos_safe], 0).astype(np.int8)

        # Round start + teammate slots lookup per unique (RoundId, Slot) intra-demo (< 300 pairs/demo)
        rstart_arr = np.array([rstart_d.get(int(r), 0) for r in rids], dtype=np.int32)
        tm_slots_arr = np.full((nr, 4), -1, dtype=np.int8)
        rs_pairs = rids.astype(np.int64) * 100_000 + slots_orig.astype(np.int64)
        u_pairs, inv_pairs = np.unique(rs_pairs, return_inverse=True)
        pair_tms = np.full((len(u_pairs), 4), -1, dtype=np.int8)
        for idx_p, pv in enumerate(u_pairs.tolist()):
            rk, sk = divmod(int(pv), 100_000)
            entry_tm = tm_map_d.get((rk, sk))
            if entry_tm is not None:
                pair_tms[idx_p] = entry_tm[1]
        tm_slots_arr = pair_tms[inv_pairs]

        # Derivar next_sector em O(N) vetorizado por mudanca de macro setor intra-trajetoria
        tr_occ = np.zeros(nr, dtype=np.int8)
        next_sec = np.zeros(nr, dtype=np.int8)
        ns_mask = np.zeros(nr, dtype=np.float32)
        macro_code = np.array([C.NEXT_SECTOR_MAP.get(m, -1) for m in macros_s], dtype=np.int8)
        traj_change = np.empty(nr, dtype=bool)
        traj_change[0] = True
        traj_change[1:] = (rids[1:] != rids[:-1]) | (slots_orig[1:] != slots_orig[:-1])
        sec_change_idx = np.where((~traj_change) & (macro_code != np.roll(macro_code, 1)) & (macro_code >= 0))[0]
        # Para cada segmento de trajetoria, varrer apenas os indices de mudanca (esparsos: ~3 por round!)
        traj_starts = np.where(traj_change)[0]
        traj_ends = np.append(traj_starts[1:], nr)
        sc_pos = 0
        n_sc = len(sec_change_idx)
        for ts_i, te_i in zip(traj_starts.tolist(), traj_ends.tolist()):
            while sc_pos < n_sc and sec_change_idx[sc_pos] <= ts_i:
                sc_pos += 1
            cur_ptr = ts_i
            while sc_pos < n_sc and sec_change_idx[sc_pos] < te_i:
                chg_i = int(sec_change_idx[sc_pos])
                target_sec = int(macro_code[chg_i])
                if chg_i > cur_ptr:
                    tr_occ[cur_ptr:chg_i] = 1
                    next_sec[cur_ptr:chg_i] = target_sec
                    ns_mask[cur_ptr:chg_i] = 1.0
                cur_ptr = chg_i
                sc_pos += 1

        # Mapear labels de state/role/stage/transition/trigger via tabela de tuplas unicas
        u_st, inv_st = np.unique(states_s, return_inverse=True)
        u_rl, inv_rl = np.unique(roles_s, return_inverse=True)
        u_ph, inv_ph = np.unique(phases_s, return_inverse=True)
        # Packed combo key (< 200 combos possiveis por demo)
        combo_key = (inv_st * 1000 + inv_rl * 20 + inv_ph * 2 + contact_arr.astype(np.int32))
        u_cb, inv_cb = np.unique(combo_key, return_inverse=True)
        cb_state = np.zeros(len(u_cb), dtype=np.int8)
        cb_role = np.zeros(len(u_cb), dtype=np.int8)
        cb_stage = np.zeros(len(u_cb), dtype=np.int8)
        cb_trans = np.zeros(len(u_cb), dtype=np.int8)
        cb_trig = np.zeros(len(u_cb), dtype=np.int8)
        for idx_c, ck in enumerate(u_cb.tolist()):
            ist, rem = divmod(int(ck), 1000)
            irl, rem2 = divmod(rem, 20)
            iph, icnt = divmod(rem2, 2)
            st_raw = u_st[ist]
            rl_raw = u_rl[irl]
            ph_raw = u_ph[iph]
            st_nm = st_raw if st_raw in C.STATE_MAP else "TRANSIT"
            rl_nm = ROLE_REMAP.get(rl_raw, "SUPPORT")
            if ph_raw == "BOMB_PLANTED":
                stg_nm = "PostPlant"
            elif icnt == 1:
                stg_nm = "Contact"
            elif st_nm == "STAGING":
                stg_nm = "Staging"
            else:
                stg_nm = "MapControl"
            cb_state[idx_c] = C.STATE_MAP[st_nm]
            cb_role[idx_c] = role_lookup.get(rl_raw, 0)
            cb_stage[idx_c] = C.STAGE_MAP[stg_nm]
            cb_trans[idx_c] = C.TRANSITION_MAP[C.determine_transition(st_nm, rl_nm)]
            cb_trig[idx_c] = C.EXIT_TRIGGER_MAP[C.determine_exit_trigger(st_nm, stg_nm)]

        state_idx = cb_state[inv_cb]
        role_idx_arr = cb_role[inv_cb]
        stage_idx_arr = cb_stage[inv_cb]
        trans_arr = cb_trans[inv_cb]
        trig_arr = cb_trig[inv_cb]

        m = valid_keep
        nk = int(m.sum())
        out_lists["demo_code"].append(np.full(nk, d_code, dtype=np.int32))
        out_lists["round_id"].append(rids[m])
        out_lists["round_start"].append(rstart_arr[m])
        out_lists["tick_idx"].append(t_idx_arr[m])
        out_lists["label_frame"].append(t_idx_arr[m] * 2)
        out_lists["slot"].append(slot_pos_arr[m])
        out_lists["teammate_slots"].append(tm_slots_arr[m])
        out_lists["team"].append(np.ones(nk, dtype=np.int8))
        out_lists["role_idx"].append(role_idx_arr[m])
        out_lists["stage_idx"].append(stage_idx_arr[m])
        out_lists["state"].append(state_idx[m])
        out_lists["transition_occurs"].append(tr_occ[m])
        out_lists["next_sector"].append(next_sec[m])
        out_lists["next_sector_mask"].append(ns_mask[m])
        out_lists["transition"].append(trans_arr[m])
        out_lists["exit_trigger"].append(trig_arr[m])
        out_lists["spot"].append(np.where(spot_msk_arr[m] & (spots_arr[m] >= 0), spots_arr[m], 0).astype(np.int16))
        out_lists["spot_mask"].append(spot_msk_arr[m] & (spots_arr[m] >= 0))
        out_lists["authority_eligible"].append(auth_arr[m])
        out_lists["event_idx"].append(np.full(nk, ev_id, dtype=np.int16))
        out_lists["label_confidence"].append(conf_arr[m])

        demo_meta[did] = {"demo_code": d_code, "offset": cur_offset, "n_frames": n_fr, "rows": nk}
        cur_offset += n_fr
        rows_by_demo[did] = []
        if (d_code + 1) % 25 == 0 or (d_code + 1) == len(demos):
            print(f"[cache:{split}] demos {d_code + 1}/{len(demos)} frames_8hz={cur_offset} elapsed={time.perf_counter()-t0:.1f}s", flush=True)

    all_frames = np.concatenate(frame_chunks, axis=0)
    np.save(frames_npy, all_frames, allow_pickle=False)

    # Concatenar offsets e lengths indexados por sample via demo_code para acesso O(1)
    d_offs = np.array([demo_meta[d]["offset"] for d in demos], dtype=np.int32)
    d_nfrs = np.array([demo_meta[d]["n_frames"] for d in demos], dtype=np.int32)
    arrays = {k: np.concatenate(v, axis=0) for k, v in out_lists.items()}
    arrays["demo_offsets"] = d_offs
    arrays["demo_nframes"] = d_nfrs
    np.savez(labels_npz, **arrays)

    meta = {
        "cache_version": CACHE_VERSION,
        "split": split,
        "generated_at_utc": utc_now_iso(),
        "demo_count": len(demos),
        "total_frames_8hz": cur_offset,
        "total_rows": int(arrays["state"].shape[0]),
        "spot_supervised_rows": int(arrays["spot_mask"].sum()),
        "frames_file": frames_npy.name,
        "frames_sha256": sha256_file(frames_npy),
        "labels_file": labels_npz.name,
        "labels_sha256": sha256_file(labels_npz),
        "events_count": len(events_seen),
        "elapsed_s": round(time.perf_counter() - t0, 2),
    }
    write_json_atomic(idx_json, meta)
    print(f"[cache:{split}] DONE rows={meta['total_rows']} spot_sup={meta['spot_supervised_rows']} wall={meta['elapsed_s']}s", flush=True)
    return meta


class SplitSourceStore:
    """Fornece janelas [B,32,18] em PyTorch/DirectML para internal_old_tr OU professional_tr."""

    def __init__(
        self,
        split: str,
        *,
        corpus_root: Path | None = None,
        allow_test_eval: bool = False,
        preload_gpu_device: torch.device | None = None,
    ) -> None:
        if split == "test" and not allow_test_eval:
            raise RuntimeError("TEST_SPLIT_LOCKED_BEFORE_FASE_J")
        self.split = split
        c_root = resolve_corpus_root(corpus_root)

        # 1. Internal Old TR (team == 1 de SplitData)
        sd_int = SplitData(split)
        tr_idx = np.where(sd_int.L["team"] == 1)[0]
        self.int_data = {
            "demo_code": sd_int.L["demo_code"][tr_idx].astype(np.int32),
            "round_start": sd_int.round_start[tr_idx].astype(np.int32),
            "label_frame": sd_int.label_frame[tr_idx].astype(np.int32),
            "slot": sd_int.slot[tr_idx].astype(np.int8),
            "teammate_slots": sd_int.teammate_slots[tr_idx].astype(np.int8),
            "offsets": sd_int.offsets[tr_idx].astype(np.int32),
            "nframes": sd_int.nframes[tr_idx].astype(np.int32),
            "team": np.ones(len(tr_idx), dtype=np.int8),
            "role_idx": sd_int.L["role_idx"][tr_idx].astype(np.int8),
            "stage_idx": sd_int.L["stage_idx"][tr_idx].astype(np.int8),
            "state": sd_int.L["state"][tr_idx].astype(np.int8),
            "transition_occurs": sd_int.L["transition_occurs"][tr_idx].astype(np.int8),
            "next_sector": sd_int.L["next_sector"][tr_idx].astype(np.int8),
            "next_sector_mask": sd_int.L["next_sector_mask"][tr_idx].astype(np.float32),
            "transition": sd_int.L["transition"][tr_idx].astype(np.int8),
            "exit_trigger": sd_int.L["exit_trigger"][tr_idx].astype(np.int8),
            "spot": sd_int.L["spot"][tr_idx].astype(np.int16),
            "spot_mask": sd_int.L["spot_mask"][tr_idx].astype(bool),
        }
        self._int_frames_np = np.load(sd_int.index["frames_file"]["path"], mmap_mode="r")
        self.n_int = len(tr_idx)

        # 2. Professional TR corpus v3.1 v1
        cache_dir = c_root / "v3_1_train_cache" / split
        with np.load(cache_dir / "labels_tr.npz", allow_pickle=False) as z:
            pro_raw = {k: z[k] for k in z.files}
        d_offs = pro_raw.pop("demo_offsets")
        d_nfrs = pro_raw.pop("demo_nframes")
        dc = pro_raw["demo_code"]
        pro_raw["offsets"] = d_offs[dc]
        pro_raw["nframes"] = d_nfrs[dc]
        self.pro_data = pro_raw
        self._pro_frames_np = np.load(cache_dir / "frames_8hz.f16.npy", mmap_mode="r")
        self.n_pro = int(pro_raw["state"].shape[0])

        # Candidate mask table para TR (team == 1)
        cat = C.load_catalog()
        masks = C.load_masks()
        mb = CandidateMaskBuilder(masks["runtime_candidate"]["mask"], cat["sides"], cat["macros"])
        self.tr_cand_row_np = mb.build(np.array([1], dtype=np.int64))[0]
        self._dev = preload_gpu_device

        # Se pre-carregar frames na RAM para fatiamento rapido (train f16 ~260MB, int train ~800MB? f16? keep mmap or RAM)
        self._pro_frames_ram = np.asarray(self._pro_frames_np)
        # Reconstrucao causal de 17 frames 8Hz -> 32 frames 16Hz usando somente <= tick atual:
        # idx_a[s], idx_b[s] pertencentes a 0..16, peso 0.5*(a+b) quando s par (half-step), a exato quando s impar!
        idx_a = []
        idx_b = []
        # s=0..31 representa offsets de -15.5 a 0.0 passos 8Hz em relacao a k (que esta em posicao 16 de 0..16):
        # Step k-15.5 (s=0) usa avg(0,1); s=1 usa 1 (k-15.0); ... s=30 usa avg(15,16); s=31 usa 16 (k).
        for s in range(32):
            base = (s + 1) // 2
            if s % 2 == 0:
                idx_a.append(base)
                idx_b.append(base + 1)
            else:
                idx_a.append(base)
                idx_b.append(base)
        self._interp_a = np.array(idx_a, dtype=np.int64)
        self._interp_b = np.array(idx_b, dtype=np.int64)

    def fetch_internal_batch(self, idx: np.ndarray, device: torch.device) -> tuple[dict[str, torch.Tensor], dict[str, torch.Tensor], torch.Tensor]:
        d = self.int_data
        b = len(idx)
        off = d["offsets"][idx]
        nf = d["nframes"][idx]
        lf = d["label_frame"][idx]
        rs = d["round_start"][idx]
        slot = d["slot"][idx]
        tslots = d["teammate_slots"][idx]

        rel = lf[:, None] - (C.SEQ_LEN - 1) + np.arange(C.SEQ_LEN, dtype=np.int32)[None, :]
        valid = rel >= rs[:, None]
        abs_i = np.clip(off[:, None] + rel, off[:, None], off[:, None] + nf[:, None] - 1)

        fr = self._int_frames_np
        hist = np.asarray(fr[abs_i, slot[:, None], :], dtype=np.float32) * valid[:, :, None].astype(np.float32)
        tm = np.asarray(fr[abs_i[:, :, None], tslots[:, None, :], :], dtype=np.float32) * valid[:, :, None, None].astype(np.float32)
        tmask = valid.astype(np.float32)
        tmmask = np.repeat(tmask[:, :, None], C.TEAMMATE_COUNT, axis=2)

        return self._to_tensors(hist, tm, tmask, tmmask, d, idx, b, device)

    def fetch_pro_batch(self, idx: np.ndarray, device: torch.device) -> tuple[dict[str, torch.Tensor], dict[str, torch.Tensor], torch.Tensor]:
        d = self.pro_data
        b = len(idx)
        off = d["offsets"][idx]
        nf = d["nframes"][idx]
        tk = d["tick_idx"][idx]
        rs = d["round_start"][idx]
        slot = d["slot"][idx]
        tslots = d["teammate_slots"][idx]

        # 17 ticks 8Hz: tk - 16 .. tk (se < rs, invalido!)
        offsets17 = np.arange(-16, 1, dtype=np.int32)[None, :]
        rel17 = tk[:, None] + offsets17
        valid17 = rel17 >= rs[:, None]
        abs17 = np.clip(off[:, None] + rel17, off[:, None], off[:, None] + nf[:, None] - 1)

        fr = self._pro_frames_ram
        h17 = fr[abs17, slot[:, None], :].astype(np.float32)
        h17 *= valid17[:, :, None].astype(np.float32)
        hist = 0.5 * (h17[:, self._interp_a, :] + h17[:, self._interp_b, :])

        # Teammates: lidar com -1 padding cleanly
        tm_valid_slot = tslots >= 0
        tslots_safe = np.maximum(tslots, 0)
        tm17 = fr[abs17[:, :, None], tslots_safe[:, None, :], :].astype(np.float32)
        tm17 *= tm_valid_slot[:, None, :, None].astype(np.float32)
        tm17 *= valid17[:, :, None, None].astype(np.float32)
        tm = 0.5 * (tm17[:, self._interp_a, :, :] + tm17[:, self._interp_b, :, :])

        v_a = valid17[:, self._interp_a]
        v_b = valid17[:, self._interp_b]
        # Half-step causal entre a e b e valido apenas se b ja existe (e s>=1 quando a=b ou a existe)
        valid32 = (v_a & v_b).astype(np.float32)
        tmmask = valid32[:, :, None] * tm_valid_slot[:, None, :].astype(np.float32)
        hist *= valid32[:, :, None]
        tm *= tmmask[:, :, :, None]

        return self._to_tensors(hist, tm, valid32, tmmask, d, idx, b, device)

    def _to_tensors(
        self,
        hist: np.ndarray,
        tm: np.ndarray,
        tmask: np.ndarray,
        tmmask: np.ndarray,
        d: dict[str, np.ndarray],
        idx: np.ndarray,
        b: int,
        device: torch.device,
    ) -> tuple[dict[str, torch.Tensor], dict[str, torch.Tensor], torch.Tensor]:
        inp = {
            "self_history": torch.from_numpy(hist).to(device),
            "teammates": torch.from_numpy(tm).to(device),
            "temporal_mask": torch.from_numpy(tmask).to(device),
            "teammate_mask": torch.from_numpy(tmmask).to(device),
            "team_idx": torch.ones((b,), dtype=torch.int64, device=device),
            "role_idx": torch.from_numpy(d["role_idx"][idx].astype(np.int64)).to(device),
            "stage_idx": torch.from_numpy(d["stage_idx"][idx].astype(np.int64)).to(device),
        }
        tgt = {
            "positioning_state": torch.from_numpy(d["state"][idx].astype(np.int64)).to(device),
            "sector_transition_occurs": torch.from_numpy(d["transition_occurs"][idx].astype(np.int64)).to(device),
            "next_sector": torch.from_numpy(d["next_sector"][idx].astype(np.int64)).to(device),
            "next_sector_loss_mask": torch.from_numpy(d["next_sector_mask"][idx].astype(np.float32)).to(device),
            "candidate_spot_idx": torch.from_numpy(d["spot"][idx].astype(np.int64)).to(device),
            "spot_loss_mask": torch.from_numpy(d["spot_mask"][idx].astype(np.float32)).to(device),
            "transition": torch.from_numpy(d["transition"][idx].astype(np.int64)).to(device),
            "exit_trigger": torch.from_numpy(d["exit_trigger"][idx].astype(np.int64)).to(device),
        }
        cand = torch.from_numpy(np.broadcast_to(self.tr_cand_row_np, (b, 53)).copy()).to(device)
        return inp, tgt, cand

    def make_pro_window_fn(self):
        def _fn(idx: np.ndarray, dev: torch.device):
            inp, _, cand = self.fetch_pro_batch(idx, dev)
            return inp, cand
        return _fn

    def make_internal_window_fn(self):
        def _fn(idx: np.ndarray, dev: torch.device):
            inp, _, cand = self.fetch_internal_batch(idx, dev)
            return inp, cand
        return _fn


def compute_controlled_sampling_probs(
    store: SplitSourceStore,
    *,
    role_balanced: bool = False,
    spot_class_balanced: bool = False,
    spot_oversample_ratio: float = 0.0,
    cluster_cap_quantile: float = 0.95,
) -> tuple[np.ndarray, np.ndarray, dict[str, Any]]:
    """Calcula distribuicoes de probabilidade finitas com cap anti-monopolio para internal_old_tr e pro."""
    # Internal weights
    d_i = store.int_data
    w_int = np.ones(store.n_int, dtype=np.float64)
    if spot_oversample_ratio > 0.0:
        sm_i = d_i["spot_mask"]
        if sm_i.any() and (~sm_i).any():
            # Garantir fracao spot_oversample_ratio dos exemplos com SpotLossMask=True
            n_s = float(sm_i.sum())
            n_u = float((~sm_i).sum())
            w_int[sm_i] *= (spot_oversample_ratio / max(1.0, n_s))
            w_int[~sm_i] *= ((1.0 - spot_oversample_ratio) / max(1.0, n_u))
    if spot_class_balanced:
        sm_i = d_i["spot_mask"]
        cnt_sp = np.bincount(d_i["spot"][sm_i].astype(np.int64), minlength=53)
        for c in range(53):
            if cnt_sp[c] > 0:
                m = sm_i & (d_i["spot"] == c)
                w_int[m] *= min(8.0, 1.0 / math.sqrt(float(cnt_sp[c])))
    p_int = w_int / w_int.sum()

    # Pro weights com controle anti-monopolio por (demo, round, spot) e evento
    d_p = store.pro_data
    w_pro = np.ones(store.n_pro, dtype=np.float64)

    # 1. Controle por evento + demo (nenhuma demo domina batches)
    ev_cnt = np.bincount(d_p["event_idx"].astype(np.int64))
    ev_w = np.where(ev_cnt > 0, 1.0 / np.sqrt(np.maximum(1.0, ev_cnt)), 0.0)
    w_pro *= ev_w[d_p["event_idx"]]

    demo_cnt = np.bincount(d_p["demo_code"].astype(np.int64))
    demo_w = np.where(demo_cnt > 0, np.minimum(5.0, np.median(demo_cnt[demo_cnt > 0]) / np.maximum(1.0, demo_cnt)), 0.0)
    w_pro *= demo_w[d_p["demo_code"]]

    # 2. Cap de clusters (demo_code, round_id, spot) para evitar repeticao excessiva em hold/staging
    sm_p = d_p["spot_mask"]
    if role_balanced:
        rc = np.bincount(d_p["role_idx"].astype(np.int64), minlength=10)
        rw = np.where(rc > 0, 1.0 / np.sqrt(np.maximum(1.0, rc)), 0.0)
        rw = np.clip(rw / max(1e-12, rw[rw > 0].mean()), 0.25, 4.0)
        w_pro *= rw[d_p["role_idx"]]

    if spot_oversample_ratio > 0.0 and sm_p.any() and (~sm_p).any():
        sum_s = float(w_pro[sm_p].sum())
        sum_u = float(w_pro[~sm_p].sum())
        w_pro[sm_p] *= (spot_oversample_ratio / max(1e-12, sum_s))
        w_pro[~sm_p] *= ((1.0 - spot_oversample_ratio) / max(1e-12, sum_u))

    if spot_class_balanced and sm_p.any():
        sp_cnt = np.bincount(d_p["spot"][sm_p].astype(np.int64), minlength=53)
        sp_w = np.ones(53, dtype=np.float64)
        nz = sp_cnt > 0
        if nz.any():
            raw = np.zeros(53, dtype=np.float64)
            raw[nz] = 1.0 / np.sqrt(sp_cnt[nz].astype(np.float64))
            raw[nz] = raw[nz] / raw[nz].mean()
            sp_w[nz] = np.clip(raw[nz], 0.20, 6.0)
        w_pro[sm_p] *= sp_w[d_p["spot"][sm_p]]

    # Cap temporal cluster weight (demo, round, spot)
    if sm_p.any():
        # Penaliza inversamente multiplas aparicoes do mesmo (demo, round, spot)
        keys = (
            d_p["demo_code"][sm_p].astype(np.int64) * 100_000
            + d_p["round_id"][sm_p].astype(np.int64) * 100
            + d_p["spot"][sm_p].astype(np.int64)
        )
        _, inv_k, cnt_k = np.unique(keys, return_inverse=True, return_counts=True)
        # Limita contribuicao de um mesmo cluster (demo,round,spot) a no maximo ~4 equivalentes
        cluster_scale = np.minimum(1.0, 4.0 / np.maximum(1.0, cnt_k[inv_k].astype(np.float64)))
        w_pro[sm_p] *= cluster_scale

    # Clip final e normalizacao finita
    hi = float(np.quantile(w_pro, cluster_cap_quantile)) * 4.0 if len(w_pro) > 0 else 1.0
    w_pro = np.clip(w_pro, 1e-12, max(1e-12, hi))
    p_pro = w_pro / w_pro.sum()

    # Verificar limites de dominancia por demo e spot
    max_demo_share = float(np.bincount(d_p["demo_code"], weights=p_pro).max())
    sp_mass = np.bincount(d_p["spot"][sm_p], weights=p_pro[sm_p], minlength=53) if sm_p.any() else np.zeros(53)
    max_spot_share_sup = float(sp_mass.max() / max(1e-12, sp_mass.sum())) if sp_mass.sum() > 0 else 0.0

    diag = {
        "int_weights_all_finite": bool(np.isfinite(p_int).all() and (p_int > 0).all()),
        "pro_weights_all_finite": bool(np.isfinite(p_pro).all() and (p_pro > 0).all()),
        "max_demo_sampling_share": round(max_demo_share, 6),
        "max_spot_supervised_share": round(max_spot_share_sup, 6),
        "effective_spot_supervised_fraction_pro": round(float(p_pro[sm_p].sum()), 4) if sm_p.any() else 0.0,
    }
    return p_int, p_pro, diag
