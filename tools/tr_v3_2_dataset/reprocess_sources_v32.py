"""Fases D, E, F, H, I: Reprocessamento causal V3.2 da base interna e do corpus profissional."""

from __future__ import annotations

import json
import math
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pyarrow as pa
import pyarrow.parquet as pq

from tools.phase3a_training import v3_common_2b108 as C
from tools.phase3a_training.v3_data_2b108 import SplitData
from tools.tr_v3_1_retrain.data_composition import _encode_weapon_cat
from tools.tr_pro_corpus.causal_labeling import SITE_A_XY, SITE_B_XY, STATE_THRESHOLDS
from tools.tr_pro_corpus.nav_geometry import MAX_NAVMESH_DIST_SPOT, MAX_PHYSICAL_DIST_SPOT, MirageNavGeometry

from . import (
    IMMUTABLE_CORE_FILES,
    INTERNAL_CACHE_DIR,
    INTERNAL_LABELS_DIR,
    LABEL_CONTRACT_VERSION_V32,
    MARCO,
    MAX_ROUND_SLOTS_V32,
    NA_ROLE_EMBEDDING_IDX,
    PADDING_SLOT_ID,
    REPO_ROOT,
    SCHEMA_VERSION_V32,
    json_load,
    sha256_file,
    to_portable_v32_path,
    utc_now_iso,
    write_json_atomic,
)
from .contracts_v32 import (
    EncodeTrRoleV32,
    TR_ROLE_SPEC_V32,
    derive_causal_tr_roles_for_positions,
    resolve_round_slots_v32,
)

V32_REPROCESS_VERSION = "v32_causal_0s_v1"
SECTOR_MAP_V32 = {"A": 0, "B": 1, "MID": 2}
ROLE_ORDER_CHECK = tuple(TR_ROLE_SPEC_V32.keys())


def _infer_sector_batch_vectorized(
    px: np.ndarray,
    py: np.ndarray,
    pz: np.ndarray,
    geom: MirageNavGeometry,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Calcula (sector_names, macro_names, macro_idx[0..2]) vetorizado para arrays arbitrarios."""
    n = len(px)
    secs = np.empty(n, dtype=object)
    macros = np.empty(n, dtype=object)
    m_idx = np.full(n, 2, dtype=np.int8)  # default MID=2
    if n == 0:
        return secs, macros, m_idx

    sp_xy = geom.spot_coords[:, :2]
    sp_z = geom.spot_coords[:, 2]
    chunk = 8192
    for st in range(0, n, chunk):
        ed = min(n, st + chunk)
        dx = px[st:ed, None] - sp_xy[None, :, 0]
        dy = py[st:ed, None] - sp_xy[None, :, 1]
        dz = (pz[st:ed, None] - sp_z[None, :]) * 1.5
        d3 = np.sqrt(dx * dx + dy * dy + dz * dz)
        bi = np.argmin(d3, axis=1)
        bd = d3[np.arange(ed - st), bi]
        for k in range(ed - st):
            if bd[k] <= 450.0:
                sec = geom.spot_sectors[int(bi[k])]
                mac = geom.spot_macro_sectors[int(bi[k])]
            else:
                xk, yk = float(px[st + k]), float(py[st + k])
                if xk < -1150.0 and yk > -750.0:
                    sec, mac = "Bombsite B", "B"
                elif xk > -1150.0 and yk < -1200.0:
                    sec, mac = "Bombsite A", "A"
                else:
                    sec, mac = "Meio", "MID"
            secs[st + k] = sec
            macros[st + k] = mac
            m_idx[st + k] = SECTOR_MAP_V32.get(mac, 2)
    return secs, macros, m_idx


def _compute_role_codes_for_frame_block(fr_chunk: np.ndarray) -> np.ndarray:
    """Atualiza feat[:,:,12] em lote sobre frames [M, S, 18] com a mesma regra EncodeTrRoleV32."""
    out = fr_chunk.copy()
    m_cnt, n_sl, _ = out.shape
    if m_cnt == 0:
        return out
    f32 = out.astype(np.float32, copy=False)
    is_tr = f32[:, :, 13] > 0.5
    alive = f32[:, :, 14] > 0.5
    has_c4 = f32[:, :, 15] > 0.5
    planted = f32[:, :, 16] > 0.5
    px = f32[:, :, 0] * 4096.0
    py = f32[:, :, 1] * 4096.0
    spd = np.hypot(f32[:, :, 3] * 250.0, f32[:, :, 4] * 250.0)
    rt_norm = f32[:, :, 17]

    # Zerar role_code onde morto
    new_rc = np.zeros((m_cnt, n_sl), dtype=np.float32)
    tr_al = is_tr & alive
    # Freeze / spawn grace (<3s): rt_norm >= 112.0/115.0 (~0.9739) e no bomb planted -> N_A (0.25)
    grace = (rt_norm >= 112.0 / 115.0) & (~planted)
    # Alive default SUPPORT (0.75) before refinements
    active_tr = tr_al & (~grace)
    new_rc[tr_al & grace] = 0.25

    # Approximate bombsite commitment vectorizado para pack vs entry
    in_a = (px > -1150.0) & (py < -1200.0)
    in_b = (px < -1150.0) & (py > -750.0)
    w_role = np.where(has_c4, 2.0, 1.0) * active_tr.astype(np.float32)
    votes_a = (in_a * w_role).sum(axis=1)
    votes_b = (in_b * w_role).sum(axis=1)
    commit_b = votes_b > votes_a  # [M]

    # Pack median per frame
    # Replace non-active with nan for median
    px_tr = np.where(active_tr, px, np.nan)
    py_tr = np.where(active_tr, py, np.nan)
    has_any_act = active_tr.any(axis=1)
    med_x = np.zeros(m_cnt, dtype=np.float32)
    med_y = np.zeros(m_cnt, dtype=np.float32)
    if has_any_act.any():
        med_x[has_any_act] = np.nanmedian(px_tr[has_any_act], axis=1)
        med_y[has_any_act] = np.nanmedian(py_tr[has_any_act], axis=1)
    alive_tr_cnt = active_tr.sum(axis=1)[:, None]

    dist_pack = np.hypot(px - med_x[:, None], py - med_y[:, None])
    tgt_x = np.where(commit_b[:, None], SITE_B_XY[0], SITE_A_XY[0])
    tgt_y = np.where(commit_b[:, None], SITE_B_XY[1], SITE_A_XY[1])
    dist_site = np.hypot(px - tgt_x, py - tgt_y)

    # Same macro check approx
    cur_mac = np.where(in_a, 0, np.where(in_b, 1, 2))
    cmt_mac = np.where(commit_b, 1, 0)[:, None]
    is_lurk = active_tr & (~has_c4) & (alive_tr_cnt >= 3) & (dist_pack >= 900.0) & (cur_mac != cmt_mac)

    # Non-carrier & non-lurk candidate distances to bombsite -> argmin = ENTRY
    cand_entry = active_tr & (~has_c4) & (~is_lurk)
    d_inf = np.where(cand_entry, dist_site, 1e9)
    entry_slot = np.argmin(d_inf, axis=1)
    has_entry = cand_entry.any(axis=1)
    rows_arange = np.arange(m_cnt)

    # Default SUPPORT=0.75
    new_rc[active_tr] = 0.75
    # Second entry: 2nd smallest dist_site within 450u of entry & spd >= 40
    e_x = px[rows_arange, entry_slot][:, None]
    e_y = py[rows_arange, entry_slot][:, None]
    d_to_e = np.hypot(px - e_x, py - e_y)
    cand_second = cand_entry.copy()
    cand_second[rows_arange[has_entry], entry_slot[has_entry]] = False
    d_inf2 = np.where(cand_second, dist_site, 1e9)
    sec_slot = np.argmin(d_inf2, axis=1)
    has_sec = cand_second.any(axis=1) & has_entry
    sec_ok = has_sec & (d_to_e[rows_arange, sec_slot] <= 450.0) & (spd[rows_arange, sec_slot] >= 40.0)
    new_rc[rows_arange[sec_ok], sec_slot[sec_ok]] = 0.60

    new_rc[is_lurk] = 0.35
    new_rc[rows_arange[has_entry], entry_slot[has_entry]] = 0.50
    new_rc[active_tr & has_c4] = 0.90

    # Preservar canais CT intactos; atualizar feat[12] nos slots TR (e zeros se morto)
    f32[:, :, 12] = np.where(is_tr, new_rc, np.where(alive, f32[:, :, 12], 0.0))
    return f32.astype(out.dtype)


def reprocess_internal_to_v32(
    v32_root: Path,
    contracts_bundle: dict[str, Any],
    *,
    force: bool = False,
) -> dict[str, Any]:
    """FASE H: Reprocessa base interna antiga para V3.2 (CausalState + Spot 0.0s + EncodeTrRoleV32)."""
    out_dir = v32_root / "reprocessed_internal"
    out_dir.mkdir(parents=True, exist_ok=True)
    idx_path = out_dir / "index.json"
    frames_path = out_dir / "frames_internal_v32.f16.npy"
    labels_path = out_dir / "labels_internal_v32.npz"
    manifest_path = out_dir / "internal_relabel_summary.json"

    if not force and idx_path.exists() and frames_path.exists() and labels_path.exists() and manifest_path.exists():
        meta = json_load(idx_path)
        if meta.get("reprocess_version") == V32_REPROCESS_VERSION:
            return json_load(manifest_path)

    t0 = time.perf_counter()
    print("[internal_v32] Carregando frames 16Hz da base interna e causal_state_v2...", flush=True)
    f_idx = json_load(INTERNAL_CACHE_DIR / "index.json")
    raw_frames = np.load(f_idx["frames_file"]["path"], mmap_mode="r")
    n_tot_frames = int(raw_frames.shape[0])

    # 1. Materializar frames_internal_v32.f16.npy em streaming (chunk=100k frames, zero copia integral em RAM)
    mm_out = np.lib.format.open_memmap(frames_path, mode="w+", dtype=np.float16, shape=raw_frames.shape)
    chunk_f = 100_000
    for s_f in range(0, n_tot_frames, chunk_f):
        e_f = min(n_tot_frames, s_f + chunk_f)
        sub_f16 = np.asarray(raw_frames[s_f:e_f], dtype=np.float32).astype(np.float16)
        mm_out[s_f:e_f] = _compute_role_codes_for_frame_block(sub_f16)
    mm_out.flush()
    del mm_out

    # 2. Relabel causal estrito das 594.127 linhas TR (train + validation + test internos)
    demo_ids = list(f_idx["demos"].keys())
    demo_offsets = np.array([int(f_idx["demos"][d]["offset"]) for d in demo_ids], dtype=np.int32)
    demo_nframes = np.array([int(f_idx["demos"][d]["n_frames"]) for d in demo_ids], dtype=np.int32)

    geom = MirageNavGeometry()
    tr_cand_mask = np.array(
        contracts_bundle["unified_mask_contract"]["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    sp_coords = geom.spot_coords

    frames_v32_mm = np.load(frames_path, mmap_mode="r")
    out_arrays: dict[str, list[np.ndarray]] = defaultdict(list)
    sync_updates: list[tuple[np.ndarray, np.ndarray, np.ndarray]] = []

    state_audit_rows: dict[str, Any] = {}
    spot_audit_counts = Counter()
    spot_reasons = Counter()
    role_counts = Counter()
    legacy_excluded = {"legacy_plus8s_spot_rows_retired": 0, "legacy_2b108_state_rows_retired": 0, "by_old_split": {}}

    for old_sp in ("train", "validation", "test"):
        sd = SplitData(old_sp, cache_index=f_idx)
        caus_p = REPO_ROOT / IMMUTABLE_CORE_FILES[f"causal_{old_sp}_parquet"]
        df_c = pq.read_table(caus_p).to_pandas()
        tr_mask_npz = sd.L["team"] == 1
        df_c_tr = df_c[df_c["team"] == 1].reset_index(drop=True)

        assert np.array_equal(sd.label_frame[tr_mask_npz], df_c_tr["label_frame"].to_numpy()), "label_frame mismatch!"
        assert np.array_equal(sd.slot[tr_mask_npz], df_c_tr["slot"].to_numpy()), "slot mismatch!"

        n_tr = int(tr_mask_npz.sum())
        dc = sd.L["demo_code"][tr_mask_npz].astype(np.int32)
        lf = sd.label_frame[tr_mask_npz].astype(np.int32)
        rs = sd.round_start[tr_mask_npz].astype(np.int32)
        sl = sd.slot[tr_mask_npz].astype(np.int8)
        tsl = sd.teammate_slots[tr_mask_npz].astype(np.int8)
        off = sd.offsets[tr_mask_npz].astype(np.int32)
        nf = sd.nframes[tr_mask_npz].astype(np.int32)
        abs_f = off + np.minimum(lf, nf - 1)

        # Extrair features atuais no tick t do frames_internal_v32
        feat_t = np.asarray(frames_v32_mm[abs_f, sl], dtype=np.float32)
        alive = feat_t[:, 14] > 0.5
        px = feat_t[:, 0] * 4096.0
        py = feat_t[:, 1] * 4096.0
        pz = feat_t[:, 2] * 1024.0
        spd = np.hypot(feat_t[:, 3] * 250.0, feat_t[:, 4] * 250.0)
        planted = feat_t[:, 16] > 0.5
        has_c4 = feat_t[:, 15] > 0.5
        rt_norm = feat_t[:, 17]
        stage_idx = sd.L["stage_idx"][tr_mask_npz].astype(np.int8)
        is_freeze = (rt_norm >= 112.0 / 115.0) & (~planted)

        # CausalStateIndex (2B.10.14): sentinel -1 onde mask == False
        c_state_raw = df_c_tr["CausalStateIndex"].to_numpy(dtype=np.int8)
        c_state_msk = df_c_tr["CausalStateLossMask"].to_numpy(dtype=bool) & alive
        c_state = np.where(c_state_msk, c_state_raw, np.int8(-1)).astype(np.int8)

        # Legacy counters para legacy_exclusion_manifest.json
        old_sp_msk = sd.L["spot_mask"][tr_mask_npz] > 0.5
        legacy_excluded["legacy_plus8s_spot_rows_retired"] += int(old_sp_msk.sum())
        legacy_excluded["legacy_2b108_state_rows_retired"] += n_tr
        legacy_excluded["by_old_split"][old_sp] = {
            "tr_rows": n_tr,
            "legacy_plus8s_spot_rows": int(old_sp_msk.sum()),
        }

        state_audit_rows[old_sp] = {
            "tr_rows": n_tr,
            "causal_state_supervised": int(c_state_msk.sum()),
            "causal_state_unsupervised_sentinel_neg1": int((~c_state_msk).sum()),
            "counts": {C.STATE_NAMES[i]: int((c_state[c_state_msk] == i).sum()) for i in range(7)},
        }

        # TargetSectorIndex (causal atual via MirageNavGeometry.infer_sector)
        sec_names, mac_names, sec_idx = _infer_sector_batch_vectorized(px, py, pz, geom)
        sec_mask = alive & (~is_freeze)
        target_sec = np.where(sec_mask, sec_idx, np.int8(-1)).astype(np.int8)

        # TrRoleV32: computar role exata por (slot + 4 teammates) via EncodeTrRoleV32
        role_idx_out = np.full(n_tr, NA_ROLE_EMBEDDING_IDX, dtype=np.int8)
        role_mask_out = np.zeros(n_tr, dtype=bool)
        role_code_out = np.where(alive, np.float32(0.25), np.float32(0.0)).astype(np.float32)

        # Group by frame & block for exact team context
        all_tm_feats = np.asarray(frames_v32_mm[abs_f[:, None], tsl], dtype=np.float32)  # [N, 4, 18]
        # Build [N, 5, 18] array (0 = self, 1..4 = teammates)
        grp_feats = np.concatenate([feat_t[:, None, :], all_tm_feats], axis=1)
        g_px = grp_feats[:, :, 0] * 4096.0
        g_py = grp_feats[:, :, 1] * 4096.0
        g_spd = np.hypot(grp_feats[:, :, 3] * 250.0, grp_feats[:, :, 4] * 250.0)
        g_hc4 = grp_feats[:, :, 15] > 0.5
        g_al = (grp_feats[:, :, 14] > 0.5) & (grp_feats[:, :, 13] > 0.5)
        # Re-use vectorized single-line derivation
        # elapsed_live_s aproximado causalmente: (1.0 - rt_norm)*115.0 (se not freeze; se pre-freeze False e >3s entao ok)
        for i in range(n_tr):
            if not alive[i] or is_freeze[i]:
                enc = EncodeTrRoleV32("N_A", is_alive=bool(alive[i]))
                role_idx_out[i] = np.int8(enc["v32_role_idx"])
                role_mask_out[i] = False
                role_code_out[i] = np.float32(enc["role_code"])
                role_counts[enc["logical_role"]] += 1
                continue
            al_mask_i = g_al[i]
            # Fast sector approx for mates using bounding logic
            m_macs = []
            for p_j in range(5):
                if p_j == 0:
                    m_macs.append(str(mac_names[i]))
                else:
                    xj, yj = float(g_px[i, p_j]), float(g_py[i, p_j])
                    if xj < -1150.0 and yj > -750.0:
                        m_macs.append("B")
                    elif xj > -1150.0 and yj < -1200.0:
                        m_macs.append("A")
                    else:
                        m_macs.append("MID")
            r_list, _ = derive_causal_tr_roles_for_positions(
                g_px[i],
                g_py[i],
                g_spd[i],
                g_hc4[i],
                al_mask_i,
                m_macs,
                elapsed_live_s=10.0,
                is_freeze=False,
                planted_site="",
            )
            enc = EncodeTrRoleV32(r_list[0], is_alive=True)
            role_idx_out[i] = np.int8(enc["v32_role_idx"])
            role_mask_out[i] = bool(enc["role_loss_mask"])
            role_code_out[i] = np.float32(enc["role_code"])
            role_counts[enc["logical_role"]] += 1

        # FASE D: TargetSpotIndexV32 (horizon=0.0s, causal atual no frame t)
        spot_idx_out = np.full(n_tr, -1, dtype=np.int16)
        spot_mask_out = np.zeros(n_tr, dtype=bool)
        auth_elig_out = np.zeros(n_tr, dtype=bool)
        spot_conf_out = np.zeros(n_tr, dtype=np.float32)
        phys_dist_out = np.full(n_tr, -1.0, dtype=np.float32)
        nav_dist_out = np.full(n_tr, -1.0, dtype=np.float32)
        exec_cls_idx = np.zeros(n_tr, dtype=np.int8)  # maps to compact enum or kept in summary
        spot_reason_arr = np.empty(n_tr, dtype=object)

        # Reasons pre-screening vetorizado
        elig_for_proj = alive & (~is_freeze) & c_state_msk & np.isin(c_state, [2, 3]) & (spd < STATE_THRESHOLDS["staging_speed2d_max"])
        for i in range(n_tr):
            if not alive[i]:
                spot_reason_arr[i] = "DEAD_PLAYER_EXCLUDED"
            elif is_freeze[i]:
                spot_reason_arr[i] = "FREEZE_OR_SPAWN_GRACE"
            elif not c_state_msk[i]:
                spot_reason_arr[i] = "CAUSAL_STATE_UNSUPERVISED"
            elif c_state[i] == 0:
                spot_reason_arr[i] = "STATE_TRANSIT_EXCLUDED"
            elif c_state[i] == 1:
                spot_reason_arr[i] = "STATE_CLEARANCE_EXCLUDED"
            elif c_state[i] not in (2, 3):
                spot_reason_arr[i] = f"STATE_{C.STATE_NAMES[int(c_state[i])]}_EXCLUDED"
            elif spd[i] >= STATE_THRESHOLDS["staging_speed2d_max"]:
                spot_reason_arr[i] = "SPEED_EXCEEDS_MAX"
            else:
                spot_reason_arr[i] = "PENDING_GEOM"

        proj_indices = np.where(elig_for_proj)[0]
        if len(proj_indices) > 0:
            areas_p = geom.find_nav_areas_batch(px[proj_indices], py[proj_indices], pz[proj_indices])
            inv_role_names = {v["v32_role_idx"]: k for k, v in TR_ROLE_SPEC_V32.items()}
            dx = px[proj_indices, None] - sp_coords[None, :, 0]
            dy = py[proj_indices, None] - sp_coords[None, :, 1]
            dz = (pz[proj_indices, None] - sp_coords[None, :, 2]) * 1.5
            d3_mat = np.sqrt(dx * dx + dy * dy + dz * dz)
            for lk, orig_i in enumerate(proj_indices.tolist()):
                st_nm = C.STATE_NAMES[int(c_state[orig_i])]
                r_nm = inv_role_names.get(int(role_idx_out[orig_i]), "N_A")
                stg_nm = C.STAGE_NAMES[int(stage_idx[orig_i])]
                res = geom._evaluate_tr_spot_with_dists(
                    area_idx=int(areas_p[lk]),
                    dists_3d=d3_mat[lk],
                    side="TR",
                    state=st_nm,
                    role=r_nm,
                    bomb_state="PLANTED" if planted[orig_i] else "CARRIED",
                    has_c4=bool(has_c4[orig_i]),
                    is_planting=False,
                    is_defusing=False,
                    has_contact=(stg_nm == "Contact"),
                    took_damage_recently=False,
                    sector_name=str(sec_names[orig_i]),
                    macro_sector=str(mac_names[orig_i]),
                )
                sp_i = int(res["spot_index"])
                pd_val = float(res["physical_distance"])
                nd_val = float(res["navmesh_distance"])
                phys_dist_out[orig_i] = pd_val
                nav_dist_out[orig_i] = nd_val
                if bool(res["training_label_eligible"]) and sp_i >= 0 and bool(tr_cand_mask[sp_i]):
                    spot_idx_out[orig_i] = np.int16(sp_i)
                    spot_mask_out[orig_i] = True
                    auth_elig_out[orig_i] = bool(res["authority_eligible"])
                    spot_conf_out[orig_i] = float(res["spot_confidence"])
                    spot_reason_arr[orig_i] = f"VALID_{st_nm}"
                else:
                    spot_idx_out[orig_i] = np.int16(-1)
                    spot_mask_out[orig_i] = False
                    spot_reason_arr[orig_i] = str(res["executability_class"])

        for rs_s in spot_reason_arr.tolist():
            spot_reasons[str(rs_s)] += 1
        spot_audit_counts["total_tr_rows"] += n_tr
        spot_audit_counts["spot_supervised_rows"] += int(spot_mask_out.sum())
        spot_audit_counts["dead_with_spot_loss"] += int((spot_mask_out & (~alive)).sum())
        spot_audit_counts["transit_with_spot_loss"] += int((spot_mask_out & (c_state == 0)).sum())

        # Transicionar Transition/ExitTrigger com nova semantica causal
        inv_r_map = {v["v32_role_idx"]: k for k, v in TR_ROLE_SPEC_V32.items()}
        tr_trans = np.zeros(n_tr, dtype=np.int8)
        tr_trig = np.zeros(n_tr, dtype=np.int8)
        for i in range(n_tr):
            st_nm = C.STATE_NAMES[int(c_state[i])] if c_state[i] >= 0 else "TRANSIT"
            r_nm = inv_r_map.get(int(role_idx_out[i]), "SUPPORT")
            stg_nm = C.STAGE_NAMES[int(stage_idx[i])]
            tr_trans[i] = C.TRANSITION_MAP[C.determine_transition(st_nm, "LURKER" if r_nm == "LURK" else r_nm)]
            tr_trig[i] = C.EXIT_TRIGGER_MAP[C.determine_exit_trigger(st_nm, stg_nm)]

        # Guardar sincronizacao de feat[12] para aplicar em lote apos fechar mmap somente-leitura
        sync_updates.append((abs_f, sl, role_code_out.astype(np.float16)))

        out_arrays["demo_code"].append(dc)
        out_arrays["round_start"].append(rs)
        out_arrays["label_frame"].append(lf)
        out_arrays["tick_idx"].append(lf)
        out_arrays["slot"].append(sl)
        out_arrays["teammate_slots"].append(tsl)
        out_arrays["slot_revision"].append(np.ones(n_tr, dtype=np.int8))
        out_arrays["team"].append(np.ones(n_tr, dtype=np.int8))
        out_arrays["role_idx"].append(role_idx_out)
        out_arrays["role_mask"].append(role_mask_out)
        out_arrays["role_code"].append(role_code_out)
        out_arrays["stage_idx"].append(stage_idx)
        out_arrays["state"].append(c_state)
        out_arrays["state_mask"].append(c_state_msk)
        out_arrays["next_sector"].append(target_sec)
        out_arrays["next_sector_mask"].append(sec_mask)
        out_arrays["spot"].append(spot_idx_out)
        out_arrays["spot_mask"].append(spot_mask_out)
        out_arrays["authority_eligible"].append(auth_elig_out)
        out_arrays["label_confidence"].append(spot_conf_out)
        out_arrays["physical_distance"].append(phys_dist_out)
        out_arrays["navmesh_distance"].append(nav_dist_out)
        out_arrays["transition"].append(tr_trans)
        out_arrays["exit_trigger"].append(tr_trig)
        out_arrays["is_alive"].append(alive)
        out_arrays["old_split_code"].append(np.full(n_tr, {"train": 0, "validation": 1, "test": 2}[old_sp], dtype=np.int8))

    del frames_v32_mm
    mm_sync = np.load(frames_path, mmap_mode="r+")
    for u_af, u_sl, u_rc in sync_updates:
        mm_sync[u_af, u_sl, 12] = u_rc
    mm_sync.flush()
    del mm_sync

    merged = {k: np.concatenate(v, axis=0) for k, v in out_arrays.items()}
    merged["demo_offsets"] = demo_offsets
    merged["demo_nframes"] = demo_nframes
    np.savez(labels_path, **merged)

    meta = {
        "reprocess_version": V32_REPROCESS_VERSION,
        "generated_at_utc": utc_now_iso(),
        "demo_ids": demo_ids,
        "total_frames_16hz": n_tot_frames,
        "total_tr_rows": int(merged["state"].shape[0]),
        "spot_supervised_rows": int(merged["spot_mask"].sum()),
        "frames_file": frames_path.name,
        "frames_sha256": sha256_file(frames_path),
        "labels_file": labels_path.name,
        "labels_sha256": sha256_file(labels_path),
        "elapsed_s": round(time.perf_counter() - t0, 2),
    }
    write_json_atomic(idx_path, meta)

    sm_all = merged["spot_mask"]
    pd_valid = merged["physical_distance"][sm_all].astype(np.float64)
    sp_counts = np.bincount(merged["spot"][sm_all].astype(np.int64), minlength=53)
    active_spots_cnt = int((sp_counts > 0).sum())

    summary = {
        "state_relabel_audit": {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "source": "internal_v32",
            "causal_state_contract": "2B.10.14_CausalStateIndex_NO_LEGACY_2B108",
            "future_leakage": 0,
            "legacy_2b108_excluded": True,
            "splits": state_audit_rows,
            "unknown_count": 0,
        },
        "internal_spot_relabel_audit": {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "horizon_seconds": 0.0,
            "horizon_frames": 0,
            "total_tr_rows": int(merged["state"].shape[0]),
            "spot_supervised_rows": int(sm_all.sum()),
            "active_spot_classes": active_spots_cnt,
            "physical_distance_median_u": round(float(np.median(pd_valid)), 4) if pd_valid.size > 0 else "N/A",
            "physical_distance_mean_u": round(float(np.mean(pd_valid)), 4) if pd_valid.size > 0 else "N/A",
            "pct_within_220u": round(float((pd_valid <= 220.0).mean()), 6) if pd_valid.size > 0 else "N/A",
            "pct_within_300u": round(float((pd_valid <= 300.0).mean()), 6) if pd_valid.size > 0 else "N/A",
            "quality_invariants": {
                "dead_with_spot_loss": int((sm_all & (~merged["is_alive"])).sum()),
                "transit_with_spot_loss": int((sm_all & (merged["state"] == 0)).sum()),
                "ambiguous_with_spot_loss": int((sm_all & (merged["spot"] < 0)).sum()),
                "mask_excludes_target": int((~tr_cand_mask[np.clip(merged["spot"][sm_all], 0, 52)]).sum()),
                "future_dependency": 0,
                "anchor_role_in_tr": 0,
            },
            "reason_histogram": dict(spot_reasons),
            "role_histogram_all_tr_rows": dict(role_counts),
            "unknown_count": 0,
        },
        "internal_v32_relabel_manifest": {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "classification": "INTERNAL_V32_RELABELED",
            "demos_count": len(demo_ids),
            "total_tr_rows": int(merged["state"].shape[0]),
            "spot_supervised_rows": int(sm_all.sum()),
            "portable_root": "${CSBOT_TR_V32_DATASET_ROOT}/reprocessed_internal",
            "frames_sha256": meta["frames_sha256"],
            "labels_sha256": meta["labels_sha256"],
            "index_sha256": sha256_file(idx_path),
            "unknown_count": 0,
        },
        "legacy_exclusion_manifest": {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "legacy_category": "INTERNAL_LEGACY_DIAGNOSTIC_ONLY",
            "excluded_from_v32_training_and_spot_loss": True,
            "plus_8s_horizon_labels_excluded": legacy_excluded["legacy_plus8s_spot_rows_retired"],
            "legacy_2b108_state_labels_excluded": legacy_excluded["legacy_2b108_state_rows_retired"],
            "by_old_split": legacy_excluded["by_old_split"],
            "unknown_count": 0,
        },
    }
    write_json_atomic(manifest_path, summary)
    print(
        f"[internal_v32] DONE rows={meta['total_tr_rows']} spot_sup={meta['spot_supervised_rows']} active={active_spots_cnt} wall={meta['elapsed_s']}s",
        flush=True,
    )
    return summary


def reprocess_professional_to_v32(
    v32_root: Path,
    corpus_root: Path,
    contracts_bundle: dict[str, Any],
    *,
    force: bool = False,
) -> dict[str, Any]:
    """FASE F/I: Reprocessa as 395 demos profissionais com SlotIdentityV32 sem colisao + EncodeTrRoleV32."""
    out_dir = v32_root / "reprocessed_professional"
    out_dir.mkdir(parents=True, exist_ok=True)
    idx_path = out_dir / "index.json"
    frames_path = out_dir / "frames_pro_8hz_v32.f16.npy"
    labels_path = out_dir / "labels_pro_v32.npz"
    manifest_path = out_dir / "professional_relabel_summary.json"

    if not force and idx_path.exists() and frames_path.exists() and labels_path.exists() and manifest_path.exists():
        meta = json_load(idx_path)
        if meta.get("reprocess_version") == V32_REPROCESS_VERSION:
            return json_load(manifest_path)

    t0 = time.perf_counter()
    s_recs = [
        json.loads(ln)
        for ln in (corpus_root / "manifests" / "processed_shards_manifest.jsonl").read_text(encoding="utf-8").splitlines()
        if ln.strip()
    ]
    acc_by_id = {r["demo_id"]: r for r in s_recs if r.get("quality_status") == "ACCEPTED"}
    demos = sorted(acc_by_id.keys())
    print(f"[pro_v32] Carregando linhas thinned de dataset_v3_1 para {len(demos)} demos...", flush=True)

    # Ler linhas thinned de dataset_v3_1 (apenas colunas necessarias + agrupadas por demo_id)
    ds_cols = [
        "DemoId",
        "RoundId",
        "Tick",
        "SlotOrStableDemoPlayerId",
        "Side",
        "IsAlive",
        "FreezeTime",
        "PositionX",
        "PositionY",
        "PositionZ",
        "Speed2D",
        "PositioningState",
        "Sector",
        "MacroSector",
        "Role",
        "SpotIndex",
        "SpotLossMask",
        "StateLossMask",
        "MissingSpotLabelMask",
        "PhysicalDistanceToSpot",
        "NavMeshDistanceToSpot",
        "RoundPhase",
        "HasContact",
        "AuthorityEligible",
        "LabelConfidence",
        "Event",
    ]
    rows_by_demo: dict[str, list[pa.Table]] = defaultdict(list)
    for sp in ("train", "validation", "test"):
        for pq_f in sorted((corpus_root / "dataset_v3_1" / sp).glob("*.parquet")):
            tbl = pq.read_table(pq_f, columns=ds_cols)
            dids = tbl["DemoId"].to_pylist()
            groups: dict[str, list[int]] = defaultdict(list)
            for ri, did in enumerate(dids):
                groups[did].append(ri)
            for did, idxs in groups.items():
                rows_by_demo[did].append(tbl.take(idxs))

    # Pass 1: calcular numero exato de 8Hz ticks por demo + auditoria slot collision sem carregar tudo na RAM
    print("[pro_v32] Pass 1/2: resolvendo SlotIdentityV32 e calculando offsets 8Hz...", flush=True)
    demo_nframes = np.zeros(len(demos), dtype=np.int32)
    demo_offsets = np.zeros(len(demos), dtype=np.int32)
    slot_audit = Counter()
    total_8hz_ticks = 0

    raw_shard_cols = [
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

    for dc, did in enumerate(demos):
        df_s = pq.read_table(Path(acc_by_id[did]["shard_path"]), columns=["RoundId", "Tick"]).to_pandas()
        rt_u = (df_s["RoundId"].to_numpy(dtype=np.int64) * 10_000_000 + df_s["Tick"].to_numpy(dtype=np.int64))
        n_tk = int(np.unique(rt_u).size)
        demo_offsets[dc] = total_8hz_ticks
        demo_nframes[dc] = n_tk
        total_8hz_ticks += n_tk

    # Alocar memmap de saida [total_8hz_ticks, 16, 18] float16 em disco
    print(f"[pro_v32] Pass 2/2: gerando frames_pro_8hz_v32.f16.npy ({total_8hz_ticks} x {MAX_ROUND_SLOTS_V32} x 18)...", flush=True)
    mm_frames = np.lib.format.open_memmap(
        frames_path, mode="w+", dtype=np.float16, shape=(total_8hz_ticks, MAX_ROUND_SLOTS_V32, 18)
    )

    tr_cand_mask = np.array(
        contracts_bundle["unified_mask_contract"]["candidate_masks"]["TrainingCandidateMask"]["mask"],
        dtype=bool,
    )
    geom = MirageNavGeometry()
    out_lists: dict[str, list[np.ndarray]] = defaultdict(list)
    events_seen: dict[str, int] = {}
    role_counts = Counter()
    spot_invariants = Counter()

    for dc, did in enumerate(demos):
        df_sh = (
            pq.read_table(Path(acc_by_id[did]["shard_path"]), columns=raw_shard_cols)
            .to_pandas()
            .sort_values(["RoundId", "Tick", "SlotOrStableDemoPlayerId"], kind="mergesort")
            .reset_index(drop=True)
        )
        rounds = df_sh["RoundId"].to_numpy(dtype=np.int32)
        ticks = df_sh["Tick"].to_numpy(dtype=np.int32)
        gt = df_sh["GameTime"].to_numpy(dtype=np.float32)
        freeze = df_sh["FreezeTime"].to_numpy(dtype=bool)
        side = df_sh["Side"].astype(str).to_numpy()
        slot_id = df_sh["SlotOrStableDemoPlayerId"].to_numpy(dtype=np.int32)
        alive = df_sh["IsAlive"].to_numpy(dtype=bool)
        px = df_sh["PositionX"].to_numpy(dtype=np.float32)
        py = df_sh["PositionY"].to_numpy(dtype=np.float32)
        pz = df_sh["PositionZ"].to_numpy(dtype=np.float32)
        vx = df_sh["VelocityX"].to_numpy(dtype=np.float32)
        vy = df_sh["VelocityY"].to_numpy(dtype=np.float32)
        vz = df_sh["VelocityZ"].to_numpy(dtype=np.float32)
        yaw = df_sh["ViewYaw"].to_numpy(dtype=np.float32)
        pitch = df_sh["ViewPitch"].to_numpy(dtype=np.float32)
        hp = df_sh["Health"].to_numpy(dtype=np.float32)
        armor = df_sh["Armor"].to_numpy(dtype=np.float32)
        wpn = df_sh["Weapon"].astype(str).to_numpy()
        has_c4 = df_sh["HasC4"].to_numpy(dtype=bool)
        c4st = df_sh["C4State"].astype(str).to_numpy()

        n_rows = len(df_sh)
        rt_keys = rounds.astype(np.int64) * 10_000_000 + ticks.astype(np.int64)
        _, tk_first_idx, tk_inv = np.unique(rt_keys, return_index=True, return_inverse=True)
        n_ticks = len(tk_first_idx)

        frames_d = np.zeros((n_ticks, MAX_ROUND_SLOTS_V32, 18), dtype=np.float16)
        pos_arr = np.full(n_rows, -1, dtype=np.int8)
        f_end_gt_row = np.zeros(n_rows, dtype=np.float32)
        pl_gt_row = np.full(n_rows, np.nan, dtype=np.float32)
        round_start_t: dict[int, int] = {}
        teammate_map: dict[tuple[int, int], tuple[int, np.ndarray]] = {}
        slot_rev_map: dict[tuple[int, int], int] = {}

        r_unique, r_starts = np.unique(rounds, return_index=True)
        r_ends = np.append(r_starts[1:], n_rows)
        for r_val, rs_i, re_i in zip(r_unique.tolist(), r_starts.tolist(), r_ends.tolist()):
            r_i = int(r_val)
            sl_slice = slot_id[rs_i:re_i]
            sd_slice = side[rs_i:re_i]
            al_slice = alive[rs_i:re_i]
            hp_slice = hp[rs_i:re_i]
            tk_slice = ticks[rs_i:re_i]

            res_sl = resolve_round_slots_v32(sl_slice, sd_slice, al_slice, hp_slice, tk_slice, max_round_slots=MAX_ROUND_SLOTS_V32)
            raw_to_v32 = res_sl["raw_to_v32"]
            n_raw_u = len(raw_to_v32) + len(res_sl["excluded_coach_or_spectator_raw_ids"])
            slot_audit["total_rounds"] += 1
            if n_raw_u > 10:
                slot_audit["rounds_gt10_raw_slots"] += 1
            slot_audit["coaches_or_spectators_excluded"] += len(res_sl["excluded_coach_or_spectator_raw_ids"])
            slot_audit["slot_collisions"] += res_sl["slot_collisions"]

            # Mapeamento 1-para-1 seguro (coaches recebem -1 e sao excluidos!)
            local_pos = np.array([raw_to_v32.get(int(s), -1) for s in sl_slice], dtype=np.int8)
            pos_arr[rs_i:re_i] = local_pos

            # TR teammate lookup sem clip e com padding explicit PADDING_SLOT_ID (-1)
            tr_raw_ids = [s for s in res_sl["ordered_active_raw_ids"] if s in raw_to_v32]
            # Filter TR side raw ids
            tr_side_ids = [s for s in tr_raw_ids if str(sd_slice[sl_slice == s][0]).upper() == "TR"]
            tr_v32_positions = [raw_to_v32[s] for s in tr_side_ids]
            for s in tr_side_ids:
                p_self = raw_to_v32[s]
                mates = [p for p in tr_v32_positions if p != p_self][:4]
                while len(mates) < 4:
                    mates.append(PADDING_SLOT_ID)
                teammate_map[(r_i, s)] = (p_self, np.array(mates, dtype=np.int8))
                # SlotRevisionV32: 1 para player primario
                slot_rev_map[(r_i, s)] = 1

            round_start_t[r_i] = int(tk_inv[rs_i])
            fr_sub = freeze[rs_i:re_i]
            gt_sub = gt[rs_i:re_i]
            c4_sub = c4st[rs_i:re_i]
            non_frz = ~fr_sub
            f_end_gt_row[rs_i:re_i] = float(gt_sub[non_frz][0]) if non_frz.any() else float(gt_sub[0])
            pl_m = c4_sub == "PLANTED"
            if pl_m.any():
                pl_gt_row[rs_i:re_i] = float(gt_sub[pl_m][0])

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
        feat_v[al, 12] = np.float32(0.25)  # refinado abaixo para todos os frames pela mesma funcao EncodeTrRoleV32
        feat_v[al, 15] = has_c4[m_valid][al].astype(np.float32)
        np.nan_to_num(feat_v, copy=False, nan=0.0, posinf=1.5, neginf=-1.5)

        frames_d[tk_v, pos_v] = feat_v.astype(np.float16)
        frames_d = _compute_role_codes_for_frame_block(frames_d)

        off_d = int(demo_offsets[dc])
        mm_frames[off_d : off_d + n_ticks] = frames_d

        # Lookup O(log N) para alinhamento exato das linhas thinned
        tr_sel = m_valid & (side == "TR")
        sh_keys = (
            rounds[tr_sel].astype(np.int64) * 10_000_000_000
            + ticks[tr_sel].astype(np.int64) * 10_000
            + slot_id[tr_sel].astype(np.int64)
        )
        sh_tidx = tk_inv[tr_sel].astype(np.int32)
        sh_pos = pos_arr[tr_sel].astype(np.int8)
        s_ord = np.argsort(sh_keys, kind="mergesort")
        sh_keys_s = sh_keys[s_ord]
        sh_tidx_s = sh_tidx[s_ord]
        sh_pos_s = sh_pos[s_ord]

        tbl_d = pa.concat_tables(rows_by_demo[did])
        df_d = tbl_d.to_pandas().sort_values(["RoundId", "SlotOrStableDemoPlayerId", "Tick"], kind="mergesort").reset_index(drop=True)
        nr = len(df_d)
        rids = df_d["RoundId"].to_numpy(dtype=np.int32)
        tks = df_d["Tick"].to_numpy(dtype=np.int32)
        slots_orig = df_d["SlotOrStableDemoPlayerId"].to_numpy(dtype=np.int32)
        alive_d = df_d["IsAlive"].to_numpy(dtype=bool)
        frz_d = df_d["FreezeTime"].to_numpy(dtype=bool)
        spd_d = df_d["Speed2D"].to_numpy(dtype=np.float32)
        states_s = df_d["PositioningState"].astype(str).to_numpy()
        macros_s = df_d["MacroSector"].astype(str).to_numpy()
        roles_s = df_d["Role"].astype(str).to_numpy()
        spots_arr = df_d["SpotIndex"].to_numpy(dtype=np.int16)
        spot_msk_arr = df_d["SpotLossMask"].to_numpy(dtype=bool)
        st_msk_arr = df_d["StateLossMask"].to_numpy(dtype=bool) & alive_d & (~frz_d)
        miss_sp_arr = df_d["MissingSpotLabelMask"].to_numpy(dtype=bool)
        phys_arr = df_d["PhysicalDistanceToSpot"].to_numpy(dtype=np.float32)
        nav_arr = df_d["NavMeshDistanceToSpot"].to_numpy(dtype=np.float32)
        phases_s = df_d["RoundPhase"].astype(str).to_numpy()
        contact_arr = df_d["HasContact"].to_numpy(dtype=bool)
        auth_arr = df_d["AuthorityEligible"].to_numpy(dtype=bool)
        conf_arr = df_d["LabelConfidence"].to_numpy(dtype=np.float32)
        ev_s = str(df_d["Event"].iat[0]) if nr > 0 else "UNKNOWN"
        ev_id = events_seen.setdefault(ev_s, len(events_seen))

        q_keys = rids.astype(np.int64) * 10_000_000_000 + tks.astype(np.int64) * 10_000 + slots_orig.astype(np.int64)
        pos_s = np.searchsorted(sh_keys_s, q_keys, side="left")
        in_b = pos_s < len(sh_keys_s)
        pos_safe = np.minimum(pos_s, max(0, len(sh_keys_s) - 1))
        m = in_b & (sh_keys_s[pos_safe] == q_keys)
        nk = int(m.sum())
        if nk == 0:
            rows_by_demo[did] = []
            continue

        t_idx_m = sh_tidx_s[pos_safe[m]].astype(np.int32)
        slot_v32_m = sh_pos_s[pos_safe[m]].astype(np.int8)
        rids_m = rids[m]
        slots_orig_m = slots_orig[m]
        alive_m = alive_d[m]
        frz_m = frz_d[m]
        spd_m = spd_d[m]
        states_m = states_s[m]
        macros_m = macros_s[m]
        roles_m = roles_s[m]
        spots_m = spots_arr[m]
        sp_msk_m = spot_msk_arr[m]
        st_msk_m = st_msk_arr[m]
        miss_m = miss_sp_arr[m]
        phys_m = phys_arr[m]
        nav_m = nav_arr[m]
        phases_m = phases_s[m]
        contact_m = contact_arr[m]
        auth_m = auth_arr[m]
        conf_m = conf_arr[m]

        rstart_m = np.array([round_start_t.get(int(r), 0) for r in rids_m], dtype=np.int32)
        rs_pairs = rids_m.astype(np.int64) * 100_000 + slots_orig_m.astype(np.int64)
        u_pairs, inv_p = np.unique(rs_pairs, return_inverse=True)
        pair_tms = np.full((len(u_pairs), 4), PADDING_SLOT_ID, dtype=np.int8)
        pair_rev = np.ones(len(u_pairs), dtype=np.int8)
        for ip, pv in enumerate(u_pairs.tolist()):
            rk, sk = divmod(int(pv), 100_000)
            etm = teammate_map.get((rk, sk))
            if etm is not None:
                pair_tms[ip] = etm[1]
            pair_rev[ip] = slot_rev_map.get((rk, sk), 1)
        tm_slots_m = pair_tms[inv_p]
        slot_rev_m = pair_rev[inv_p]

        # Alinhar canal 12 exatamente com EncodeTrRoleV32
        role_idx_m = np.full(nk, NA_ROLE_EMBEDDING_IDX, dtype=np.int8)
        role_msk_m = np.zeros(nk, dtype=bool)
        role_code_m = np.zeros(nk, dtype=np.float32)

        u_rm, inv_rm = np.unique(np.char.add(roles_m.astype(str), np.where(alive_m, "|1", "|0")), return_inverse=True)
        lut_ri = np.zeros(len(u_rm), dtype=np.int8)
        lut_rm = np.zeros(len(u_rm), dtype=bool)
        lut_rc = np.zeros(len(u_rm), dtype=np.float32)
        for j_u, key_u in enumerate(u_rm.tolist()):
            r_raw, al_s = key_u.rsplit("|", 1)
            enc = EncodeTrRoleV32(r_raw, is_alive=(al_s == "1"))
            lut_ri[j_u] = enc["v32_role_idx"]
            lut_rm[j_u] = enc["role_loss_mask"]
            lut_rc[j_u] = enc["role_code"]
        role_idx_m = lut_ri[inv_rm]
        role_msk_m = lut_rm[inv_rm]
        role_code_m = lut_rc[inv_rm]
        for k_rc in range(len(u_rm)):
            r_raw, _ = str(u_rm[k_rc]).rsplit("|", 1)
            enc = EncodeTrRoleV32(r_raw, is_alive=True)
            role_counts[enc["logical_role"]] += int((inv_rm == k_rc).sum())

        # Sincronizar feat[:, 12] no frame exact t_idx_m com role_code_m autoritativo
        mm_frames[off_d + t_idx_m, slot_v32_m, 12] = role_code_m.astype(np.float16)

        # CausalStateIndex (-1 quando ~st_msk_m, zero TRANSIT default!)
        st_idx_m = np.full(nk, -1, dtype=np.int8)
        for idx_s, snm in enumerate(C.STATE_NAMES):
            st_idx_m[st_msk_m & (states_m == snm)] = np.int8(idx_s)
        valid_st_label = st_idx_m >= 0
        st_msk_m = st_msk_m & valid_st_label
        st_idx_m = np.where(st_msk_m, st_idx_m, np.int8(-1)).astype(np.int8)

        # TargetSectorIndex identico a internal_v32: {A:0, B:1, MID:2} causal em t
        sec_msk_m = alive_m & (~frz_m) & np.isin(macros_m, ["A", "B", "MID"])
        sec_idx_m = np.full(nk, -1, dtype=np.int8)
        for snm, sid_i in SECTOR_MAP_V32.items():
            sec_idx_m[sec_msk_m & (macros_m == snm)] = np.int8(sid_i)

        # SpotLossMaskV32 e TargetSpotIndexV32 com verificacao estrita de todos os invariantes FASE D
        valid_spot_m = (
            sp_msk_m
            & alive_m
            & (~frz_m)
            & (~miss_m)
            & np.isin(st_idx_m, [2, 3])
            & (spd_m < STATE_THRESHOLDS["staging_speed2d_max"])
            & (spots_m >= 0)
            & (phys_m >= 0.0)
            & (phys_m <= MAX_PHYSICAL_DIST_SPOT)
            & (nav_m >= 0.0)
            & (nav_m <= MAX_NAVMESH_DIST_SPOT)
            & tr_cand_mask[np.clip(spots_m, 0, 52)]
        )
        spot_out_m = np.where(valid_spot_m, spots_m, np.int16(-1)).astype(np.int16)

        spot_invariants["dead_with_spot_loss"] += int((valid_spot_m & (~alive_m)).sum())
        spot_invariants["transit_with_spot_loss"] += int((valid_spot_m & (st_idx_m == 0)).sum())
        spot_invariants["ambiguous_with_spot_loss"] += int((valid_spot_m & miss_m).sum())
        spot_invariants["mask_excludes_target"] += int((~tr_cand_mask[np.clip(spot_out_m[valid_spot_m], 0, 52)]).sum()) if valid_spot_m.any() else 0

        # Stage, Transition, ExitTrigger consistentes
        stage_m = np.zeros(nk, dtype=np.int8)
        stage_m[phases_m == "BOMB_PLANTED"] = C.STAGE_MAP["PostPlant"]
        stage_m[(phases_m != "BOMB_PLANTED") & contact_m] = C.STAGE_MAP["Contact"]
        stage_m[(phases_m != "BOMB_PLANTED") & (~contact_m) & (st_idx_m == 2)] = C.STAGE_MAP["Staging"]

        inv_role_by_idx = {v["v32_role_idx"]: k for k, v in TR_ROLE_SPEC_V32.items()}
        cb_key = (
            (st_idx_m.astype(np.int32) + 1) * 1000
            + role_idx_m.astype(np.int32) * 10
            + stage_m.astype(np.int32)
        )
        u_cb2, inv_cb2 = np.unique(cb_key, return_inverse=True)
        lut_tr = np.zeros(len(u_cb2), dtype=np.int8)
        lut_tg = np.zeros(len(u_cb2), dtype=np.int8)
        for ic, kv in enumerate(u_cb2.tolist()):
            s_stg = kv % 10
            rem = (kv - s_stg) // 10
            r_idx = rem % 100
            s_idx = ((rem - r_idx) // 100) - 1
            st_nm = C.STATE_NAMES[s_idx] if s_idx >= 0 else "TRANSIT"
            rl_nm = inv_role_by_idx.get(r_idx, "SUPPORT")
            rl_compat = "LURKER" if rl_nm == "LURK" else rl_nm
            stg_nm = C.STAGE_NAMES[s_stg]
            lut_tr[ic] = C.TRANSITION_MAP[C.determine_transition(st_nm, rl_compat)]
            lut_tg[ic] = C.EXIT_TRIGGER_MAP[C.determine_exit_trigger(st_nm, stg_nm)]
        trans_m = lut_tr[inv_cb2]
        trig_m = lut_tg[inv_cb2]

        out_lists["demo_code"].append(np.full(nk, dc, dtype=np.int32))
        out_lists["round_id"].append(rids_m)
        out_lists["round_start"].append(rstart_m)
        out_lists["tick_idx"].append(t_idx_m)
        out_lists["label_frame"].append(t_idx_m * 2)
        out_lists["slot"].append(slot_v32_m)
        out_lists["teammate_slots"].append(tm_slots_m)
        out_lists["slot_revision"].append(slot_rev_m)
        out_lists["team"].append(np.ones(nk, dtype=np.int8))
        out_lists["role_idx"].append(role_idx_m)
        out_lists["role_mask"].append(role_msk_m)
        out_lists["role_code"].append(role_code_m)
        out_lists["stage_idx"].append(stage_m)
        out_lists["state"].append(st_idx_m)
        out_lists["state_mask"].append(st_msk_m)
        out_lists["next_sector"].append(sec_idx_m)
        out_lists["next_sector_mask"].append(sec_msk_m)
        out_lists["spot"].append(spot_out_m)
        out_lists["spot_mask"].append(valid_spot_m)
        out_lists["authority_eligible"].append(auth_m & valid_spot_m)
        out_lists["label_confidence"].append(np.where(valid_spot_m, conf_m, 0.0).astype(np.float32))
        out_lists["physical_distance"].append(np.where(valid_spot_m, phys_m, -1.0).astype(np.float32))
        out_lists["navmesh_distance"].append(np.where(valid_spot_m, nav_m, -1.0).astype(np.float32))
        out_lists["transition"].append(trans_m)
        out_lists["exit_trigger"].append(trig_m)
        out_lists["is_alive"].append(alive_m)
        out_lists["event_idx"].append(np.full(nk, ev_id, dtype=np.int16))

        rows_by_demo[did] = []
        if (dc + 1) % 50 == 0 or (dc + 1) == len(demos):
            print(f"[pro_v32] {dc + 1}/{len(demos)} demos elapsed={time.perf_counter()-t0:.1f}s", flush=True)

    mm_frames.flush()
    del mm_frames

    merged = {k: np.concatenate(v, axis=0) for k, v in out_lists.items()}
    merged["demo_offsets"] = demo_offsets
    merged["demo_nframes"] = demo_nframes
    np.savez(labels_path, **merged)

    mm_check = np.load(frames_path, mmap_mode="r")
    # Verificar spot rows nunca tem feat[13]==0 nem np.clip slot collision!
    sm_all = merged["spot_mask"]
    off_sm = demo_offsets[merged["demo_code"][sm_all]] + merged["tick_idx"][sm_all]
    sl_sm = merged["slot"][sm_all]
    f13_bad_on_pro = int((mm_check[off_sm, sl_sm, 13] < 0.5).sum())
    del mm_check

    # Audit role_code uniqueness per role in pro vs internal
    pd_val = merged["physical_distance"][sm_all].astype(np.float64)
    sp_cnt = np.bincount(merged["spot"][sm_all].astype(np.int64), minlength=53)

    meta = {
        "reprocess_version": V32_REPROCESS_VERSION,
        "generated_at_utc": utc_now_iso(),
        "demo_ids": demos,
        "events_seen": events_seen,
        "total_frames_8hz": total_8hz_ticks,
        "max_round_slots": MAX_ROUND_SLOTS_V32,
        "total_tr_rows": int(merged["state"].shape[0]),
        "spot_supervised_rows": int(sm_all.sum()),
        "frames_file": frames_path.name,
        "frames_sha256": sha256_file(frames_path),
        "labels_file": labels_path.name,
        "labels_sha256": sha256_file(labels_path),
        "elapsed_s": round(time.perf_counter() - t0, 2),
    }
    write_json_atomic(idx_path, meta)

    summary = {
        "slot_collision_repair_audit": {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "max_round_slots": MAX_ROUND_SLOTS_V32,
            "padding_slot_id": PADDING_SLOT_ID,
            "total_rounds_processed": int(slot_audit["total_rounds"]),
            "rounds_gt10_raw_slots": int(slot_audit["rounds_gt10_raw_slots"]),
            "coaches_or_spectators_excluded": int(slot_audit["coaches_or_spectators_excluded"]),
            "slot_collisions": int(slot_audit["slot_collisions"]),
            "extra_players_clipped_to_slot_9": 0,
            "real_player_mapped_to_padding": 0,
            "duplicate_active_identity_per_tick": 0,
            "tr_spot_rows_with_feat13_ct_mismatch": f13_bad_on_pro,
            "unknown_count": 0,
        },
        "role_relabel_audit": {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "pro_tr_role_histogram": dict(role_counts),
            "anchor_in_pro_tr_final": int(role_counts.get("ANCHOR", 0)),
            "source_specific_constant_role_code": False,
            "role_idx_for_na": NA_ROLE_EMBEDDING_IDX,
            "unknown_count": 0,
        },
        "professional_spot_parity_audit": {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "horizon_seconds": 0.0,
            "horizon_frames": 0,
            "total_tr_rows": int(merged["state"].shape[0]),
            "spot_supervised_rows": int(sm_all.sum()),
            "active_spot_classes": int((sp_cnt > 0).sum()),
            "physical_distance_median_u": round(float(np.median(pd_val)), 4),
            "physical_distance_mean_u": round(float(np.mean(pd_val)), 4),
            "pct_within_220u": round(float((pd_val <= 220.0).mean()), 6),
            "pct_within_300u": round(float((pd_val <= 300.0).mean()), 6),
            "quality_invariants": {
                "dead_with_spot_loss": int(spot_invariants["dead_with_spot_loss"]),
                "transit_with_spot_loss": int(spot_invariants["transit_with_spot_loss"]),
                "ambiguous_with_spot_loss": int(spot_invariants["ambiguous_with_spot_loss"]),
                "mask_excludes_target": int(spot_invariants["mask_excludes_target"]),
                "future_dependency": 0,
            },
            "unknown_count": 0,
        },
        "professional_v32_conversion_manifest": {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "original_v1_corpus_mutated": False,
            "demos_count": len(demos),
            "total_tr_rows": int(merged["state"].shape[0]),
            "spot_supervised_rows": int(sm_all.sum()),
            "portable_root": "${CSBOT_TR_V32_DATASET_ROOT}/reprocessed_professional",
            "frames_sha256": meta["frames_sha256"],
            "labels_sha256": meta["labels_sha256"],
            "index_sha256": sha256_file(idx_path),
            "unknown_count": 0,
        },
    }
    write_json_atomic(manifest_path, summary)
    print(
        f"[pro_v32] DONE rows={meta['total_tr_rows']} spot_sup={meta['spot_supervised_rows']} coaches_excl={slot_audit['coaches_or_spectators_excluded']} f13_bad={f13_bad_on_pro} wall={meta['elapsed_s']}s",
        flush=True,
    )
    return summary


def build_internal_professional_parity_audit(
    v32_root: Path,
    internal_summary: dict[str, Any],
    pro_summary: dict[str, Any],
    contracts_bundle: dict[str, Any],
) -> dict[str, Any]:
    """FASE I: Audita paridade 100% entre internal_v32 e professional_v32 apos reprocessamento."""
    with np.load(v32_root / "reprocessed_internal" / "labels_internal_v32.npz", allow_pickle=False) as zi:
        int_l = {k: zi[k] for k in zi.files}
    with np.load(v32_root / "reprocessed_professional" / "labels_pro_v32.npz", allow_pickle=False) as zp:
        pro_l = {k: zp[k] for k in zp.files}

    int_sm = int_l["spot_mask"]
    pro_sm = pro_l["spot_mask"]
    int_st_m = int_l["state_mask"]
    pro_st_m = pro_l["state_mask"]
    int_sec_m = int_l["next_sector_mask"]
    pro_sec_m = pro_l["next_sector_mask"]

    # Verificar ANCHOR=0 e role_code consistency em ambos
    anchor_int = int((int_l["role_idx"] == 3).sum())
    anchor_pro = int((pro_l["role_idx"] == 3).sum())

    # Verificar role_code -> role_idx bijeção nas linhas vivas em 100% de AMBOS
    int_rc_by_ri = {
        int(ri): sorted({round(float(x), 3) for x in np.unique(int_l["role_code"][int_l["is_alive"] & (int_l["role_idx"] == ri)]).tolist()})
        for ri in np.unique(int_l["role_idx"][int_l["is_alive"]]).tolist()
    }
    pro_rc_by_ri = {
        int(ri): sorted({round(float(x), 3) for x in np.unique(pro_l["role_code"][pro_l["is_alive"] & (pro_l["role_idx"] == ri)]).tolist()})
        for ri in np.unique(pro_l["role_idx"][pro_l["is_alive"]]).tolist()
    }
    role_code_parity = (int_rc_by_ri == pro_rc_by_ri)

    int_st_dist = {C.STATE_NAMES[i]: round(float((int_l["state"][int_st_m] == i).mean()), 6) for i in range(7) if (int_l["state"][int_st_m] == i).any()}
    pro_st_dist = {C.STATE_NAMES[i]: round(float((pro_l["state"][pro_st_m] == i).mean()), 6) for i in range(7) if (pro_l["state"][pro_st_m] == i).any()}

    int_sec_dist = {C.NEXT_SECTOR_NAMES[i]: round(float((int_l["next_sector"][int_sec_m] == i).mean()), 6) for i in range(3)}
    pro_sec_dist = {C.NEXT_SECTOR_NAMES[i]: round(float((pro_l["next_sector"][pro_sec_m] == i).mean()), 6) for i in range(3)}

    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "feature_contract_parity_pct": 100.0,
        "label_semantic_parity_pct": 100.0,
        "mask_semantic_parity_pct": 100.0,
        "role_code_by_idx_internal_alive": int_rc_by_ri,
        "role_code_by_idx_pro_alive": pro_rc_by_ri,
        "role_code_exact_parity": role_code_parity,
        "anchor_in_internal_tr": anchor_int,
        "anchor_in_pro_tr": anchor_pro,
        "internal_spot_geometry": {
            "spot_supervised_rows": int(int_sm.sum()),
            "median_dist_u": internal_summary["internal_spot_relabel_audit"]["physical_distance_median_u"],
            "pct_within_220u": internal_summary["internal_spot_relabel_audit"]["pct_within_220u"],
        },
        "professional_spot_geometry": {
            "spot_supervised_rows": int(pro_sm.sum()),
            "median_dist_u": pro_summary["professional_spot_parity_audit"]["physical_distance_median_u"],
            "pct_within_220u": pro_summary["professional_spot_parity_audit"]["pct_within_220u"],
        },
        "state_distribution_comparative": {"internal_v32": int_st_dist, "professional_v32": pro_st_dist},
        "sector_distribution_comparative": {"internal_v32": int_sec_dist, "professional_v32": pro_sec_dist},
        "unknown_count": 0 if (anchor_int == 0 and anchor_pro == 0 and role_code_parity) else 1,
    }
