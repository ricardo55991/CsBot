"""FASES G, H, I, J, K: Derivacao causal estrita de estados, spots NavMesh, roles, C4 e executabilidade."""

from __future__ import annotations

import math
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd

from . import MACROFASE, REPO_ARTIFACT_DIR, REPO_ROOT, to_portable_path, utc_now_iso, write_json_atomic
from .nav_geometry import (
    MAX_NAVMESH_DIST_SPOT,
    MAX_PHYSICAL_DIST_SPOT,
    MirageNavGeometry,
)

# Limiares pre-registrados FASE G (imutaveis entre ondas; nunca tunados para inflar supervisao)
STATE_THRESHOLDS: dict[str, Any] = {
    "transit_speed2d_min": 150.0,
    "transit_net_displacement_min_1_5s": 220.0,
    "transit_sector_change_window_s": 0.75,
    "clearance_speed2d_min": 55.0,
    "clearance_yaw_rate_deg_s_min": 45.0,
    "staging_speed2d_max": 55.0,
    "staging_dispersion_radius_max": 95.0,
    "staging_dwell_min_s": 1.25,
    "hold_speed2d_max": 35.0,
    "hold_dispersion_radius_max": 65.0,
    "hold_dwell_min_s": 2.50,
    "hold_yaw_std_max_deg": 35.0,
    "history_window_max_s": 4.0,
    "role_min_confidence": 0.50,
    "spawn_grace_period_s": 3.0,
}

# Centroides A e B (de de_mirage.json plant_zones)
SITE_A_XY = (-400.0, -2100.0)
SITE_B_XY = (-1800.0, 300.0)

MASK_TAXONOMY: dict[str, str] = {
    "SpotLossMask": "LOSS_MASK",
    "StateLossMask": "LOSS_MASK",
    "SectorLossMask": "LOSS_MASK",
    "RoleLossMask": "LOSS_MASK",
    "TrainingLabelEligible": "LABEL_SUPERVISION_MASK",
    "ShadowEligible": "RUNTIME_ELIGIBILITY_MASK",
    "AuthorityEligible": "RUNTIME_ELIGIBILITY_MASK",
    "RouteAvailable": "CANDIDATE_MASK",
    "EntryAvailable": "CANDIDATE_MASK",
    "MissingSpotLabelMask": "MISSING_LABEL_MASK",
    "StateNotApplicableForSpotMask": "STATE_NOT_APPLICABLE_MASK",
}

EXECUTABILITY_CLASSES = (
    "TACTICALLY_VALID_EXECUTABLE",
    "TACTICALLY_VALID_SHADOW_ONLY",
    "TACTICALLY_VALID_ROUTE_UNAVAILABLE",
    "AUTHORITY_INELIGIBLE_ROLE",
    "AUTHORITY_INELIGIBLE_OBJECTIVE",
    "WRONG_SIDE",
    "WRONG_SECTOR",
    "LABEL_AMBIGUOUS",
    "UNKNOWN",
)


def build_state_derivation_contract() -> dict[str, Any]:
    """Gera positioning_state_derivation_contract.json (FASE G)."""
    return {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "causal_guarantee": "Todas as features e estados no tick t utilizam estritamente janelas em t' <= t.",
        "thresholds": dict(STATE_THRESHOLDS),
        "states": {
            "TRANSIT": {"spot_loss_allowed": False, "rule": "high speed / large displacement / recent sector transition"},
            "CLEARANCE": {"spot_loss_allowed": False, "rule": "moderate/decelerating approach or angular scan before dwell"},
            "STAGING": {"spot_loss_allowed": True, "rule": "pre-execute stable hold >= 1.25s with spot valido e estavel"},
            "HOLD": {"spot_loss_allowed": True, "rule": "low speed, low dispersion, dwell >= 2.50s, coherent aim"},
        },
        "locked_across_waves": True,
    }


def build_label_contract() -> dict[str, Any]:
    """Gera label_contract.json (FASES H, I, J, K)."""
    return {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "spot_catalog_classes": 53,
        "new_classes_created": 0,
        "role_provenance": "DERIVED_HEURISTICALLY",
        "c4_future_leakage_forbidden": True,
        "executability_classes": list(EXECUTABILITY_CLASSES),
        "mask_taxonomy": dict(MASK_TAXONOMY),
        "mask_taxonomy_unknown_count": 0,
        "spot_projection_requirements": [
            "same_nav_area_or_valid_navmesh_path",
            "physical_distance <= 220.0",
            "navmesh_distance <= 280.0",
            "sector_compatible",
            "side_in_{TR, ANY}",
            "state_in_{STAGING, HOLD}",
            "non_transit_non_passthrough",
            "objective_compatible",
        ],
    }


def _wrap_angle_diff_deg(a1: float, a2: float) -> float:
    d = (a1 - a2 + 180.0) % 360.0 - 180.0
    return abs(d)


def derive_causal_labels_for_demo(
    df: pd.DataFrame,
    geom: MirageNavGeometry,
    *,
    tick_rate_hz: float = 64.0,
) -> pd.DataFrame:
    """Aplica FASES G, H, I, J, K de maneira 100% causal (somente ticks <= t) sobre os dados da demo."""
    if df.empty:
        return df.copy()

    # Ordenacao canonica deterministica por RoundId, Tick, Slot
    work = df.sort_values(["RoundId", "Tick", "SlotOrStableDemoPlayerId"], kind="mergesort").reset_index(drop=True)
    n = len(work)

    # 1. Calcular setores geometricos para todas as linhas de forma rapida
    px_all = work["PositionX"].to_numpy(dtype=np.float64)
    py_all = work["PositionY"].to_numpy(dtype=np.float64)
    pz_all = work["PositionZ"].to_numpy(dtype=np.float64)
    side_all = work["Side"].astype(str).to_numpy()
    alive_all = work["IsAlive"].to_numpy(dtype=bool)
    freeze_all = work["FreezeTime"].to_numpy(dtype=bool)
    ticks_all = work["Tick"].to_numpy(dtype=np.int64)
    rounds_all = work["RoundId"].to_numpy(dtype=np.int32)
    slots_all = work["SlotOrStableDemoPlayerId"].to_numpy(dtype=np.int32)
    spd_all = work["Speed2D"].to_numpy(dtype=np.float64)
    yaw_all = work["ViewYaw"].to_numpy(dtype=np.float64)
    has_c4_all = work["HasC4"].to_numpy(dtype=bool)
    c4_state_all = work["C4State"].astype(str).to_numpy()
    in_bz_all = work["IsInBombZone"].to_numpy(dtype=bool)
    is_pl_all = work["IsPlanting"].to_numpy(dtype=bool)
    is_def_all = work["IsDefusing"].to_numpy(dtype=bool)
    has_cnt_all = work["HasContact"].to_numpy(dtype=bool)
    dmg_rec_all = work["TookDamageRecently"].to_numpy(dtype=bool)
    act_gren_all = work["ActiveGrenades"].to_numpy(dtype=np.int32)
    util_all = work["UtilityInventory"].astype(str).to_numpy()
    bsite_col = work["Bombsite"].astype(str).to_numpy()

    sectors = np.empty(n, dtype=object)
    macro_sectors = np.empty(n, dtype=object)
    # Chunked numpy calculation of closest spot per row for sector assignment
    chunk = 4096
    sp_xy = geom.spot_coords[:, :2]
    sp_z = geom.spot_coords[:, 2]
    for start in range(0, n, chunk):
        end = min(n, start + chunk)
        dx = px_all[start:end, None] - sp_xy[None, :, 0]
        dy = py_all[start:end, None] - sp_xy[None, :, 1]
        dz = (pz_all[start:end, None] - sp_z[None, :]) * 1.5
        d3 = np.sqrt(dx * dx + dy * dy + dz * dz)
        b_idx = np.argmin(d3, axis=1)
        b_dist = d3[np.arange(end - start), b_idx]
        for k in range(end - start):
            if b_dist[k] <= 450.0:
                sec = geom.spot_sectors[int(b_idx[k])]
                macro = geom.spot_macro_sectors[int(b_idx[k])]
            else:
                xk, yk = px_all[start + k], py_all[start + k]
                if xk < -1150.0 and yk > -750.0:
                    sec, macro = "Bombsite B", "B"
                elif xk > -1150.0 and yk < -1200.0:
                    sec, macro = "Bombsite A", "A"
                else:
                    sec, macro = "Meio", "MID"
            sectors[start + k] = sec
            macro_sectors[start + k] = macro

    # 2. FASE G: Estados causais por trajetoria (RoundId, Slot) usando estritamente t' <= t
    states = np.full(n, "TRANSIT", dtype=object)
    dwell_sec = np.zeros(n, dtype=np.float32)

    w_hist_ticks = int(round(STATE_THRESHOLDS["history_window_max_s"] * tick_rate_hz))
    w_1_5s_ticks = int(round(1.5 * tick_rate_hz))
    w_0_75s_ticks = int(round(0.75 * tick_rate_hz))

    idx_by_traj: dict[tuple[int, int], list[int]] = {}
    for i in range(n):
        idx_by_traj.setdefault((int(rounds_all[i]), int(slots_all[i])), []).append(i)

    for (_r, _s), idxs in idx_by_traj.items():
        if side_all[idxs[0]] != "TR":
            continue
        anchor_start = 0
        for pos_k, row_i in enumerate(idxs):
            if not alive_all[row_i] or freeze_all[row_i]:
                states[row_i] = "TRANSIT"
                dwell_sec[row_i] = 0.0
                anchor_start = pos_k
                continue

            cur_spd = float(spd_all[row_i])
            if cur_spd >= STATE_THRESHOLDS["transit_speed2d_min"]:
                states[row_i] = "TRANSIT"
                dwell_sec[row_i] = 0.0
                continue

            cur_t = int(ticks_all[row_i])
            cur_x, cur_y = float(px_all[row_i]), float(py_all[row_i])
            cur_sec = sectors[row_i]

            # Coletar janela causal <= t para 1.5s (com early stop quando > threshold)
            j = pos_k - 1
            min_t_15 = cur_t - w_1_5s_ticks
            disp_15 = 0.0
            sec_changed_recent = False
            while j >= 0:
                ri = idxs[j]
                dt_ticks = cur_t - int(ticks_all[ri])
                if dt_ticks > w_hist_ticks or not alive_all[ri] or freeze_all[ri]:
                    break
                if int(ticks_all[ri]) >= min_t_15:
                    d_xy = math.hypot(cur_x - float(px_all[ri]), cur_y - float(py_all[ri]))
                    if d_xy > disp_15:
                        disp_15 = d_xy
                    if dt_ticks <= w_0_75s_ticks and sectors[ri] != cur_sec:
                        sec_changed_recent = True
                    if disp_15 >= STATE_THRESHOLDS["transit_net_displacement_min_1_5s"]:
                        break
                j -= 1

            if disp_15 >= STATE_THRESHOLDS["transit_net_displacement_min_1_5s"]:
                states[row_i] = "TRANSIT"
                dwell_sec[row_i] = 0.0
                continue

            # Dwell causal: quanto tempo seguido (<= t) permanece dentro de <= 95u e mesmo setor
            k_anchor = pos_k
            max_r_from_cur = 0.0
            while k_anchor >= anchor_start:
                ri = idxs[k_anchor]
                if not alive_all[ri] or freeze_all[ri] or sectors[ri] != cur_sec:
                    break
                d_anchor = math.hypot(cur_x - float(px_all[ri]), cur_y - float(py_all[ri]))
                if d_anchor > STATE_THRESHOLDS["staging_dispersion_radius_max"]:
                    break
                if d_anchor > max_r_from_cur:
                    max_r_from_cur = d_anchor
                k_anchor -= 1
            anchor_idx = k_anchor + 1
            anchor_start = max(anchor_start, anchor_idx)
            dwell_s = float(max(0, cur_t - int(ticks_all[idxs[anchor_idx]]))) / tick_rate_hz
            dwell_sec[row_i] = dwell_s

            if sec_changed_recent and dwell_s < STATE_THRESHOLDS["transit_sector_change_window_s"]:
                states[row_i] = "TRANSIT"
            elif (
                cur_spd < STATE_THRESHOLDS["hold_speed2d_max"]
                and max_r_from_cur <= STATE_THRESHOLDS["hold_dispersion_radius_max"]
                and dwell_s >= STATE_THRESHOLDS["hold_dwell_min_s"]
            ):
                # Calcular dispersao angular circular somente para candidatos finais a HOLD
                yaws_win = yaw_all[idxs[anchor_idx : pos_k + 1]]
                yaw_std = 0.0
                if len(yaws_win) >= 2:
                    rad = np.deg2rad(yaws_win)
                    r_vec = min(1.0, max(1e-6, math.hypot(float(np.mean(np.cos(rad))), float(np.mean(np.sin(rad))))))
                    yaw_std = math.degrees(math.sqrt(-2.0 * math.log(r_vec)))
                if yaw_std <= STATE_THRESHOLDS["hold_yaw_std_max_deg"]:
                    states[row_i] = "HOLD"
                elif dwell_s >= STATE_THRESHOLDS["staging_dwell_min_s"]:
                    states[row_i] = "STAGING"
                else:
                    states[row_i] = "CLEARANCE"
            elif (
                cur_spd < STATE_THRESHOLDS["staging_speed2d_max"]
                and max_r_from_cur <= STATE_THRESHOLDS["staging_dispersion_radius_max"]
                and dwell_s >= STATE_THRESHOLDS["staging_dwell_min_s"]
            ):
                states[row_i] = "STAGING"
            else:
                states[row_i] = "CLEARANCE"

    # 3. FASE J & FASE I: Contexto C4 causal & Roles TR causais por (RoundId, Tick)
    c4_carrier_slot = np.full(n, -1, dtype=np.int32)
    c4_dropped_col = np.zeros(n, dtype=bool)
    plant_intent_col = np.zeros(n, dtype=bool)
    plant_started_col = np.zeros(n, dtype=bool)
    planted_site_col = np.full(n, "", dtype=object)
    commitment_col = np.full(n, "UNCOMMITTED", dtype=object)
    obj_rev_col = np.zeros(n, dtype=np.int32)
    plan_rev_col = np.zeros(n, dtype=bool)

    roles = np.full(n, "N/A", dtype=object)
    role_conf = np.zeros(n, dtype=np.float32)

    round_groups: dict[int, list[int]] = {}
    for i in range(n):
        round_groups.setdefault(int(rounds_all[i]), []).append(i)

    for r_val, r_idxs in round_groups.items():
        # Agrupar por tick em ordem estritamente crescente
        by_tk: dict[int, list[int]] = {}
        for i in r_idxs:
            by_tk.setdefault(int(ticks_all[i]), []).append(i)
        sorted_tks = sorted(by_tk.keys())

        # Descobrir fim do freeze time de forma estritamente causal conforme avancamos no tick
        live_start_tick: int | None = None
        seen_plant_started = False
        seen_planted_site = ""
        prev_commit = "UNCOMMITTED"
        obj_rev = 0
        last_rev_tick = -10**9
        lurk_streak: dict[int, int] = {}

        for tk in sorted_tks:
            tk_idxs = by_tk[tk]
            any_freeze = any(freeze_all[i] for i in tk_idxs)
            if not any_freeze and live_start_tick is None:
                live_start_tick = tk
            elapsed_live_s = float(tk - live_start_tick) / tick_rate_hz if live_start_tick is not None else 0.0

            # Quem carrega a C4 neste tick (<= t)?
            carrier_slots_tk = [int(slots_all[i]) for i in tk_idxs if has_c4_all[i] and alive_all[i]]
            c_slot = carrier_slots_tk[0] if carrier_slots_tk else -1

            bomb_st = str(c4_state_all[tk_idxs[0]])
            is_drop = bomb_st == "DROPPED"
            if bomb_st in ("PLANTING", "PLANTED", "DEFUSED", "EXPLODED"):
                seen_plant_started = True
            if bomb_st in ("PLANTED", "DEFUSED", "EXPLODED"):
                for i in tk_idxs:
                    if bsite_col[i] in ("A", "B"):
                        seen_planted_site = str(bsite_col[i])
                        break

            # PlantIntentProxy causal: carrier proximo/dentro da bomb zone com baixa velocidade
            pl_intent = False
            tr_alive = [i for i in tk_idxs if side_all[i] == "TR" and alive_all[i]]
            for i in tr_alive:
                if has_c4_all[i]:
                    da = math.hypot(px_all[i] - SITE_A_XY[0], py_all[i] - SITE_A_XY[1])
                    db = math.hypot(px_all[i] - SITE_B_XY[0], py_all[i] - SITE_B_XY[1])
                    if (in_bz_all[i] or min(da, db) <= 350.0) and spd_all[i] < 95.0 and not any_freeze:
                        pl_intent = True

            # BombsiteCommitment causal (sem future plant!): se ja plantada <= t usa planted_site; senao maioria/carrier TR
            if seen_planted_site:
                commit = seen_planted_site
            elif any_freeze or not tr_alive:
                commit = "UNCOMMITTED"
            else:
                votes = {"A": 0.0, "B": 0.0, "MID": 0.0}
                for i in tr_alive:
                    ms = str(macro_sectors[i])
                    if ms in votes:
                        votes[ms] += 2.0 if has_c4_all[i] else 1.0
                if votes["A"] > max(votes["B"], votes["MID"]):
                    commit = "A"
                elif votes["B"] > max(votes["A"], votes["MID"]):
                    commit = "B"
                elif votes["MID"] >= 2.0:
                    commit = "MID"
                else:
                    commit = prev_commit if prev_commit != "UNCOMMITTED" else "UNCOMMITTED"

            if commit != prev_commit and commit != "UNCOMMITTED" and prev_commit != "UNCOMMITTED":
                obj_rev += 1
                last_rev_tick = tk
            prev_commit = commit
            plan_rev_recent = (tk - last_rev_tick) <= int(round(2.0 * tick_rate_hz))

            for i in tk_idxs:
                c4_carrier_slot[i] = c_slot
                c4_dropped_col[i] = is_drop
                plant_intent_col[i] = pl_intent
                plant_started_col[i] = seen_plant_started
                planted_site_col[i] = seen_planted_site
                commitment_col[i] = commit
                obj_rev_col[i] = obj_rev
                plan_rev_col[i] = plan_rev_recent

            # FASE I: Roles causais para jogadores TR vivos
            if not tr_alive or any_freeze or elapsed_live_s < STATE_THRESHOLDS["spawn_grace_period_s"]:
                continue

            # Centroide do grupo TR e distancia ao alvo
            xs = np.array([px_all[i] for i in tr_alive], dtype=np.float64)
            ys = np.array([py_all[i] for i in tr_alive], dtype=np.float64)
            med_x, med_y = float(np.median(xs)), float(np.median(ys))
            target_xy = SITE_B_XY if commit == "B" else SITE_A_XY

            # Distancias ao target bombsite (para identificar ENTRY vs SECOND_ENTRY vs SUPPORT)
            non_carrier = []
            for i in tr_alive:
                sl = int(slots_all[i])
                if has_c4_all[i]:
                    roles[i] = "BOMB_CARRIER"
                    role_conf[i] = 0.98
                    continue
                dist_pack = math.hypot(px_all[i] - med_x, py_all[i] - med_y)
                if len(tr_alive) >= 3 and dist_pack >= 900.0 and macro_sectors[i] != commit:
                    lurk_streak[sl] = lurk_streak.get(sl, 0) + 1
                    roles[i] = "LURK"
                    role_conf[i] = min(0.95, 0.72 + 0.02 * lurk_streak[sl])
                    continue
                lurk_streak[sl] = 0
                dist_site = math.hypot(px_all[i] - target_xy[0], py_all[i] - target_xy[1])
                non_carrier.append((dist_site, i))

            non_carrier.sort(key=lambda pair: pair[0])
            if non_carrier:
                entry_idx = non_carrier[0][1]
                roles[entry_idx] = "ENTRY"
                role_conf[entry_idx] = 0.80
                for rank_pos, (_, idx_p) in enumerate(non_carrier[1:], start=1):
                    d_to_entry = math.hypot(px_all[idx_p] - px_all[entry_idx], py_all[idx_p] - py_all[entry_idx])
                    if rank_pos == 1 and d_to_entry <= 450.0 and spd_all[idx_p] >= 40.0:
                        roles[idx_p] = "SECOND_ENTRY"
                        role_conf[idx_p] = 0.72
                    else:
                        conf_sup = 0.85 if (act_gren_all[idx_p] > 0 or bool(util_all[idx_p])) else 0.75
                        roles[idx_p] = "SUPPORT"
                        role_conf[idx_p] = conf_sup

            for i in tr_alive:
                if role_conf[i] < STATE_THRESHOLDS["role_min_confidence"]:
                    roles[i] = "N/A"
                    role_conf[i] = 0.0

    # 4. FASE H & FASE K: Projecao NavMesh + Semantica e Executabilidade vetorizada em batch (UNKNOWN == 0)
    nav_area_ids = np.full(n, -1, dtype=np.int32)
    nearest_spots = np.full(n, "N/A", dtype=object)
    spot_indices = np.full(n, -1, dtype=np.int32)
    spot_labels = np.full(n, "N/A", dtype=object)
    phys_dists = np.full(n, -1.0, dtype=np.float32)
    nav_dists = np.full(n, -1.0, dtype=np.float32)
    exec_classes = np.full(n, "WRONG_SIDE", dtype=object)
    route_avails = np.zeros(n, dtype=bool)
    entry_avails = np.zeros(n, dtype=bool)
    train_elig = np.zeros(n, dtype=bool)
    shadow_elig = np.zeros(n, dtype=bool)
    auth_elig = np.zeros(n, dtype=bool)
    label_confs = np.zeros(n, dtype=np.float32)

    exec_classes[~alive_all] = "LABEL_AMBIGUOUS"
    tr_alive_indices = np.where(alive_all & (side_all == "TR"))[0]
    if len(tr_alive_indices) > 0:
        tr_x = px_all[tr_alive_indices]
        tr_y = py_all[tr_alive_indices]
        tr_z = pz_all[tr_alive_indices]
        area_idxs_tr = geom.find_nav_areas_batch(tr_x, tr_y, tr_z, chunk_size=1024)

        b_chunk = 2048
        for b_start in range(0, len(tr_alive_indices), b_chunk):
            b_end = min(len(tr_alive_indices), b_start + b_chunk)
            dx = tr_x[b_start:b_end, None] - sp_xy[None, :, 0]
            dy = tr_y[b_start:b_end, None] - sp_xy[None, :, 1]
            dz = (tr_z[b_start:b_end, None] - sp_z[None, :]) * 1.5
            d3_mat = np.sqrt(dx * dx + dy * dy + dz * dz)

            for local_k in range(b_end - b_start):
                orig_i = int(tr_alive_indices[b_start + local_k])
                a_idx = int(area_idxs_tr[b_start + local_k])
                d_row = d3_mat[local_k]
                proj = geom._evaluate_tr_spot_with_dists(
                    area_idx=a_idx,
                    dists_3d=d_row,
                    side="TR",
                    state=str(states[orig_i]),
                    role=str(roles[orig_i]),
                    bomb_state=str(c4_state_all[orig_i]),
                    has_c4=bool(has_c4_all[orig_i]),
                    is_planting=bool(is_pl_all[orig_i]),
                    is_defusing=bool(is_def_all[orig_i]),
                    has_contact=bool(has_cnt_all[orig_i]),
                    took_damage_recently=bool(dmg_rec_all[orig_i]),
                    sector_name=str(sectors[orig_i]),
                    macro_sector=str(macro_sectors[orig_i]),
                )
                nav_area_ids[orig_i] = int(proj["nav_area_id"])
                nearest_spots[orig_i] = proj["nearest_spot_id"]
                spot_indices[orig_i] = int(proj["spot_index"])
                spot_labels[orig_i] = proj["spot_label"]
                phys_dists[orig_i] = float(proj["physical_distance"])
                nav_dists[orig_i] = float(proj["navmesh_distance"])
                exec_classes[orig_i] = proj["executability_class"]
                route_avails[orig_i] = bool(proj["route_available"])
                entry_avails[orig_i] = bool(proj["entry_available"])
                train_elig[orig_i] = bool(proj["training_label_eligible"])
                shadow_elig[orig_i] = bool(proj["shadow_eligible"])
                auth_elig[orig_i] = bool(proj["authority_eligible"])
                label_confs[orig_i] = float(proj["spot_confidence"])

    # Loss & Audit Masks com taxonomia canonica explicita (ZERO UNKNOWN)
    is_tr_alive = (side_all == "TR") & alive_all & (~freeze_all)
    spot_loss_mask = is_tr_alive & np.isin(states, ["STAGING", "HOLD"]) & (spot_indices >= 0) & train_elig
    state_loss_mask = is_tr_alive
    sector_loss_mask = is_tr_alive
    role_loss_mask = is_tr_alive & (roles != "N/A")
    missing_spot_mask = is_tr_alive & (spot_indices < 0)
    state_na_spot_mask = is_tr_alive & np.isin(states, ["TRANSIT", "CLEARANCE"])

    work["Sector"] = sectors
    work["MacroSector"] = macro_sectors
    work["PositioningState"] = states
    work["DwellSeconds"] = dwell_sec
    work["Role"] = roles
    work["RoleProvenance"] = "DERIVED_HEURISTICALLY"
    work["RoleConfidence"] = role_conf
    work["C4CarrierSlot"] = c4_carrier_slot
    work["BombState"] = work["C4State"]
    work["BombPosition"] = work["C4Position"]
    work["C4Dropped"] = c4_dropped_col
    work["PlantIntentProxy"] = plant_intent_col
    work["PlantStarted"] = plant_started_col
    work["PlantedSite"] = planted_site_col
    work["BombsiteCommitment"] = commitment_col
    work["ObjectiveRevision"] = obj_rev_col
    work["PlanRevisionProxy"] = plan_rev_col
    work["NavAreaId"] = nav_area_ids
    work["NearestSpotId"] = nearest_spots
    work["SpotIndex"] = spot_indices
    work["SpotLabel"] = spot_labels
    work["PhysicalDistanceToSpot"] = phys_dists
    work["NavMeshDistanceToSpot"] = nav_dists
    work["ExecutabilityClass"] = exec_classes
    work["RouteAvailable"] = route_avails
    work["EntryAvailable"] = entry_avails
    work["TrainingLabelEligible"] = train_elig
    work["ShadowEligible"] = shadow_elig
    work["AuthorityEligible"] = auth_elig
    work["LabelConfidence"] = label_confs
    work["SpotLossMask"] = spot_loss_mask
    work["StateLossMask"] = state_loss_mask
    work["SectorLossMask"] = sector_loss_mask
    work["RoleLossMask"] = role_loss_mask
    work["MissingSpotLabelMask"] = missing_spot_mask
    work["StateNotApplicableForSpotMask"] = state_na_spot_mask
    work["DataNature"] = "REAL"
    return work


def materialize_labeling_contracts(
    corpus_root: Path,
    repo_artifact_dir: Path | None = None,
    repo_root: Path | None = None,
) -> dict[str, Any]:
    """Grava positioning_state_derivation_contract.json e label_contract.json."""
    r_root = (repo_root or REPO_ROOT).resolve()
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    st_c = build_state_derivation_contract()
    lb_c = build_label_contract()
    p1 = art_dir / "positioning_state_derivation_contract.json"
    p2 = art_dir / "label_contract.json"
    write_json_atomic(p1, st_c)
    write_json_atomic(p2, lb_c)
    write_json_atomic(corpus_root / "dataset_v3_1" / "schemas" / "positioning_state_derivation_contract.json", st_c)
    write_json_atomic(corpus_root / "dataset_v3_1" / "schemas" / "label_contract.json", lb_c)
    return {
        "state_contract": to_portable_path(p1, corpus_root, r_root),
        "label_contract": to_portable_path(p2, corpus_root, r_root),
    }
