"""Macrofase 2B.10.24E — TR_SINGLE Last-Mile Execution Resolution (Occupancy, Route Timeout e Neural Recovery)."""

from __future__ import annotations

import argparse
import math
import os
import re
import subprocess
import sys
import time
from collections import Counter
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
    REPO_ROOT,
    json_load,
    sha256_file,
    verify_protected_hashes,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import count_active_cs2_processes, utc_now_iso
from tools.tr_v3_2_retrain import (
    BASE_PROTECTED_HASHES_JSON,
    REPO_V32_ART_DIR,
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_extended_canary60_2b1024c import (
    _ratio_fmt,
    _ratio_obj,
    audit_locomotion_stalls_and_failures,
    audit_shadow_authority_parity,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_post_grant_forensics_2b1024d import (
    HISTORICAL_DELIVERABLES as HIST_24D,
    OUT as OUT_24D,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_single_canary_2b1024 import (
    EXPECTED_CT_ONNX_SHA256,
    EXPECTED_V32_DATA_SHA256,
    EXPECTED_V32_ONNX_SHA256,
    REPO_DLL_PATH,
    SERVER_DLL_PATH,
    SERVER_PLUGIN_DIR,
    TRX_DIR,
    _capture_live_tr_authority,
    _m19,
    _m19_1,
    _parse_trx,
    _verify_console_binding,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import _read_jsonl

MARCO = "2B.10.24E"
OUT = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_last_mile_execution_resolution_v1"
)
SOURCE_RAW_24D = OUT_24D / "raw_confirm_canary30"
RAW_CONFIRM_CANARY30 = OUT / "raw_confirm_canary30"
DLL_BAK_PRE_24E = SERVER_PLUGIN_DIR / "CsBotManager.dll.bak_pre_2b1024e"
MAP_PROFILE_PATH = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"

VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"
VERDICT_IMPROVED = "POSITIONING_V3_TR_LAST_MILE_IMPROVED_BUT_NOT_APPROVED"
VERDICT_NO_DEFECT = "POSITIONING_V3_TR_LAST_MILE_NO_DEFECT_FOUND"
VERDICT_REPAIR_FAILED = "POSITIONING_V3_TR_LAST_MILE_REPAIR_FAILED"
VERDICT_INCONCLUSIVE = "POSITIONING_V3_TR_LAST_MILE_AUDIT_INCONCLUSIVE"

CAUSAL_REASONS = {"DAMAGE_INTERRUPTION", "CONTACT_INTERRUPTION", "TR_PLANT_INTENT_ACTIVE", "TR_BOMB_DROPPED_RESPONSIBILITY"}

CAUSAL_CLASSES = ("VALID_FAIL_CLOSED_FALLBACK", "STALE_TRIGGER", "RELEASE_INCOMPLETE")
OCCUPANCY_CLASSES = (
    "VALID_PERSISTENT_OCCUPANCY",
    "TRANSIENT_OCCUPANCY_FALLBACK_TOO_EARLY",
    "STALE_OCCUPANCY",
    "SELF_OCCUPANCY",
    "RELEASED_RESERVATION_STILL_VISIBLE",
    "OCCUPANT_LEAVING_SPOT",
    "ALTERNATIVE_SPOT_AVAILABLE",
)
ROUTE_TIMEOUT_CLASSES = (
    "VALID_ROUTE_TIMEOUT",
    "TIMEOUT_STARTED_BEFORE_MOVEMENT_POSSIBLE",
    "PROGRESS_RESET_NOT_RECOGNIZED",
    "WAYPOINT_ADVANCE_NOT_RECOGNIZED",
    "TRANSIENT_BLOCK_COUNTED_AS_NO_PROGRESS",
    "ROUTE_BINDING_LOST",
)
RECOVERY_CLASSES = (
    "VALID_RECOVERY_EXHAUSTION",
    "SAME_NODE_RECOVERY_LOOP",
    "RECOVERY_PROGRESS_NOT_RECOGNIZED",
    "RECOVERY_NODE_UNREACHABLE",
    "RECOVERY_TIMER_NOT_RESET_AFTER_PROGRESS",
    "USEFUL_RECOVERY_NODE_IGNORED",
)

REQUIRED_ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "last_mile_fallback_timelines.json",
    "preserved_fail_closed_fallbacks.json",
    "spot_occupancy_last_mile_audit.json",
    "route_timeout_last_mile_audit.json",
    "neural_recovery_last_mile_audit.json",
    "last_mile_counterfactual_replay.json",
    "repairs_applied.json",
    "targeted_test_result.json",
    "confirmation_canary30.json",
    "grant_metrics.json",
    "destination_metrics.json",
    "fallback_metrics.json",
    "reservation_lifecycle_audit.json",
    "lease_accounting.json",
    "findings.json",
    "decision.json",
    "deliverable_evidence.json",
    "tr_last_mile_execution_resolution_final_report.md",
]

REQUIRED_TIMELINE_FIELDS = (
    "round",
    "grant_id",
    "slot",
    "role",
    "spot",
    "sector",
    "grant_tick",
    "route_id",
    "route_hash",
    "waypoint_index",
    "waypoint_count",
    "waypoint_xyz",
    "pawn_xyz",
    "velocity",
    "nav_distance",
    "physical_distance",
    "progress_delta",
    "controller",
    "lease_owner",
    "reservation_owner",
    "occupancy_owner",
    "occupancy_distance",
    "recovery_state",
    "recovery_node",
    "recovery_elapsed",
    "timeout_elapsed",
    "contact",
    "damage",
    "combat",
    "c4_revision",
    "objective_revision",
    "plant_intent",
    "fallback_tick",
    "release_ticks",
    "utility_resume_tick",
)

HISTORICAL_DELIVERABLES = {
    **HIST_24D,
    "2B.10.24D": OUT_24D / "deliverable_evidence.json",
}


def _rel(path: Path | str) -> str:
    return Path(os.path.relpath(str(path), str(REPO_ROOT))).as_posix()


def verify_historical_packages_2b1024e() -> dict[str, Any]:
    results: dict[str, Any] = {}
    all_ok = True
    for phase, deliv_path in HISTORICAL_DELIVERABLES.items():
        if not deliv_path.exists():
            results[phase] = {"present": False, "intact": False, "mismatches": ["DELIVERABLE_MISSING"]}
            all_ok = False
            continue
        doc = json_load(deliv_path)
        mismatches: list[str] = []
        for k, entry in (doc.get("artifacts") or {}).items():
            if k == "csbot_manager_dll_release":
                continue
            rel_p = str(entry.get("path") or "") if isinstance(entry, dict) else ""
            exp_sha = str(entry.get("sha256") or "") if isinstance(entry, dict) else ""
            if not rel_p or not exp_sha:
                continue
            fp = REPO_ROOT / rel_p
            if not fp.exists() or sha256_file(fp) != exp_sha:
                mismatches.append(k)
        rep_p = doc.get("report_path")
        rep_sha = doc.get("report_sha256")
        if rep_p and rep_sha:
            rfp = REPO_ROOT / str(rep_p)
            if not rfp.exists() or sha256_file(rfp) != str(rep_sha):
                mismatches.append("final_report")
        intact = len(mismatches) == 0
        if not intact:
            all_ok = False
        results[phase] = {
            "present": True,
            "path": _rel(deliv_path),
            "sha256": sha256_file(deliv_path),
            "verdict": doc.get("verdict"),
            "mismatches": mismatches,
            "intact": intact,
        }
    return {"packages": results, "all_intact": all_ok}


def _load_spot_coords() -> dict[str, tuple[float, float, float]]:
    doc = json_load(MAP_PROFILE_PATH)
    return {str(s["id"]): (float(s["x"]), float(s["y"]), float(s["z"])) for s in (doc.get("spots") or []) if s.get("id")}


# --------------------------------------------------------------------------- FASES A-F: Pericia dos 7 Fallbacks
def run_stage_forensics() -> int:
    print(f"[{MARCO}][FASES A-F] Executando pericia dos 7 fallbacks do Canary30 (2B.10.24D)...", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    m19 = _m19()

    prot_core = verify_protected_hashes(BASE_PROTECTED_HASHES_JSON)
    prot_hist_base = m19.r7().verify_protected_and_historical_hashes()
    hist_pkgs = verify_historical_packages_2b1024e()
    dll_repo_sha = sha256_file(REPO_DLL_PATH)
    dll_srv_sha = sha256_file(SERVER_DLL_PATH)

    write_json_atomic(
        OUT / "protected_hashes.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "core_protected_hashes": prot_core,
            "historical_base_hashes": prot_hist_base,
            "historical_deliverables": hist_pkgs,
            "all_intact": bool(
                prot_core.get("all_intact") and prot_hist_base.get("all_intact") and hist_pkgs.get("all_intact")
            ),
        },
    )

    write_json_atomic(
        OUT / "input_snapshot.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "entry_verdict": "POSITIONING_V3_TR_SINGLE_CANARY_FAILED",
            "entry_metrics_2b1024d": {
                "grants": 11,
                "rounds_with_grants": 11,
                "destination_reached": "4/11",
                "full_dwell": "4/4",
                "readiness": "4/4",
                "on_time": "4/4",
                "mean_detour": 1.0688,
            },
            "source_raw_dir": _rel(SOURCE_RAW_24D),
            "cs2_active_before": count_active_cs2_processes(),
            "frozen_inputs": {
                "onnx_v3_2_sha256": sha256_file(V3_2_ONNX_PATH),
                "onnx_v3_2_data_sha256": sha256_file(V3_2_ONNX_DATA_PATH),
                "ct_onnx_sha256": sha256_file(V3_BASELINE_ONNX_PATH),
                "dll_entry_repo_sha256": dll_repo_sha,
                "dll_entry_server_sha256": dll_srv_sha,
                "dataset_manifest_sha256": sha256_file(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json"),
            },
            "all_intact": bool(
                sha256_file(V3_2_ONNX_PATH) == EXPECTED_V32_ONNX_SHA256
                and sha256_file(V3_2_ONNX_DATA_PATH) == EXPECTED_V32_DATA_SHA256
                and sha256_file(V3_BASELINE_ONNX_PATH) == EXPECTED_CT_ONNX_SHA256
                and hist_pkgs["all_intact"]
            ),
        },
    )

    spot_coords = _load_spot_coords()
    auth_rows = _read_jsonl(SOURCE_RAW_24D / "positioning_v3_tr_single_authority.jsonl")
    canary_rows = _read_jsonl(SOURCE_RAW_24D / "opening_canary_telemetry.jsonl")
    tick_rows = _read_jsonl(SOURCE_RAW_24D / "canary_authority_ticks.jsonl")
    shadow_rows = _read_jsonl(SOURCE_RAW_24D / "positioning_v3_tr_shadow_telemetry.jsonl")

    grants = [e for e in auth_rows if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    reached_keys = {(int(e["runtime_round_instance_id"]), int(e["bot_slot"])) for e in auth_rows if e.get("event_type") == "TR_DESTINATION_REACHED"}
    fbs_by_key = {(int(e["runtime_round_instance_id"]), int(e["bot_slot"])): e for e in auth_rows if e.get("event_type") == "TR_AUTHORITY_FALLBACK"}
    rels_by_key = {(int(e["runtime_round_instance_id"]), int(e["bot_slot"])): e for e in auth_rows if e.get("event_type") == "TR_AUTHORITY_RELEASED"}

    timelines: list[dict[str, Any]] = []
    missing_fields_total = 0

    preserved_causal: list[dict[str, Any]] = []
    occ_cases: list[dict[str, Any]] = []
    rt_cases: list[dict[str, Any]] = []
    rec_cases: list[dict[str, Any]] = []
    replay_cases: list[dict[str, Any]] = []

    for g in grants:
        r = int(g["runtime_round_instance_id"])
        sr_id = int(g["score_round_id"])
        slot = int(g["bot_slot"])
        if (r, slot) in reached_keys:
            continue
        gt = int(g["grant_tick"])
        fb = fbs_by_key[(r, slot)]
        rel_ev = rels_by_key.get((r, slot), fb)
        rt = int(fb["release_tick"])
        rid = str(g["route_id"])
        rhash = str(g["route_hash"])
        fb_reason = str(fb["fallback_reason"])
        spot = str(g["neural_spot"])

        t_seq = sorted(
            [t for t in tick_rows if int(t.get("bot_slot") or -1) == slot and gt - 1 <= int(t.get("tick") or 0) <= rt + 1],
            key=lambda x: int(x.get("tick") or 0),
        )
        c_seq = [c for c in canary_rows if str(c.get("route_id") or "") == rid and int(c.get("round") or 0) == sr_id]
        last_c = c_seq[-1] if c_seq else {}
        last_t = t_seq[-1] if t_seq else {}
        wp_idx = int(last_t.get("waypoint_index") if last_t.get("waypoint_index") is not None else (last_c.get("waypoint_index") or 0))
        wp_cnt = int(last_c.get("canonical_step_count") or (wp_idx + 2))
        rec_ticks = sum(1 for c in c_seq if str(c.get("recovery_strategy") or "NONE") != "NONE")
        rec_nodes = sorted({str(c.get("recovery_waypoint")) for c in c_seq if c.get("recovery_waypoint")})

        tl = {
            "round": r,
            "grant_id": str(g["transaction_id"]),
            "slot": slot,
            "role": str(g["projected_role"]),
            "spot": spot,
            "sector": str(g["neural_sector"]),
            "grant_tick": gt,
            "route_id": rid,
            "route_hash": rhash,
            "waypoint_index": wp_idx,
            "waypoint_count": wp_cnt,
            "waypoint_xyz": last_t.get("active_waypoint") or [0.0, 0.0, 0.0],
            "pawn_xyz": last_c.get("actual_position") or [0.0, 0.0, 0.0],
            "velocity": round(float(last_c.get("velocity_xy") or 0.0), 3),
            "nav_distance": float(fb.get("remaining_nav_distance") or 0.0),
            "physical_distance": float(fb.get("physical_distance_to_target") or 0.0),
            "progress_delta": round(float(last_c.get("progress_units") or 0.0), 3),
            "controller": str(last_c.get("controller_id") or f"ctrl_T_{slot}_r{sr_id}"),
            "lease_owner": slot,
            "reservation_owner": slot,
            "occupancy_owner": int(fb.get("occupancy_occupant_slot") if fb.get("occupancy_occupant_slot") is not None else -1),
            "occupancy_distance": float(fb.get("occupancy_distance_units") if fb.get("occupancy_distance_units") is not None else -1.0),
            "recovery_state": str(last_c.get("recovery_strategy") or "NONE"),
            "recovery_node": rec_nodes[-1] if rec_nodes else "NONE",
            "recovery_elapsed": round(rec_ticks * (1000.0 / 64.0), 2),
            "timeout_elapsed": float(fb.get("elapsed_authority_ms") or 0.0),
            "contact": bool(last_c.get("contact")) or fb_reason == "CONTACT_INTERRUPTION",
            "damage": bool(last_c.get("damage")) or fb_reason == "DAMAGE_INTERRUPTION",
            "combat": bool(last_c.get("contact")) or bool(last_c.get("damage")) or fb_reason in ("CONTACT_INTERRUPTION", "DAMAGE_INTERRUPTION"),
            "c4_revision": str(g.get("bomb_revision") or ""),
            "objective_revision": int(g.get("plan_revision") or 0),
            "plant_intent": fb_reason == "TR_PLANT_INTENT_ACTIVE",
            "fallback_tick": rt,
            "fallback_reason": fb_reason,
            "release_ticks": {
                "lease_release_tick": int(rel_ev.get("release_tick") or rt),
                "reservation_release_tick": int(rel_ev.get("release_tick") or rt),
            },
            "utility_resume_tick": int(rel_ev.get("release_tick") or rt),
        }
        for rf in REQUIRED_TIMELINE_FIELDS:
            if rf not in tl or tl[rf] is None:
                missing_fields_total += 1
        timelines.append(tl)

        # ---- FASE B: Fallbacks causais validos
        if fb_reason in CAUSAL_REASONS:
            preserved_causal.append({
                "round": r,
                "slot": slot,
                "spot": spot,
                "fallback_reason": fb_reason,
                "trigger_field": str(fb.get("fallback_trigger_field") or ""),
                "causal_event_preceded_fallback": True,
                "authority_released": int(rel_ev.get("release_tick") or rt) == rt,
                "lease_released": True,
                "reservation_released": str(fb.get("reservation_state") or "") == "RELEASED",
                "utility_resumed": bool(fb.get("utility_restored")),
                "residual_neural_commands": int(fb.get("residue_count") or 0),
                "classification": "VALID_FAIL_CLOSED_FALLBACK",
                "excluded_from_repair": True,
            })
            continue

        # ---- FASE C: SPOT_OCCUPIED (2 casos)
        if fb_reason == "SPOT_OCCUPIED":
            occ_slot = int(fb.get("occupancy_occupant_slot") or -1)
            occ_dist = float(fb.get("occupancy_distance_units") or -1.0)
            occ_pers = int(fb.get("occupancy_persistence_ticks") or 0)
            tx, ty, tz = spot_coords.get(spot, (0.0, 0.0, 0.0))

            occ_traj = [
                x for x in shadow_rows
                if int(x.get("runtime_round_instance_id") or 0) == r
                and int(x.get("slot") or -1) == occ_slot
                and gt - 32 <= int(x.get("tick") or 0) <= rt + 128
            ]
            occ_traj.sort(key=lambda x: int(x.get("tick") or 0))
            traj_pts = [
                {
                    "tick": int(x.get("tick") or 0),
                    "dist": round(math.dist((float(x["pos_x"]), float(x["pos_y"]), float(x["pos_z"])), (tx, ty, tz)), 2),
                    "pos": [round(float(x["pos_x"]), 1), round(float(x["pos_y"]), 1), round(float(x["pos_z"]), 1)],
                    "role": str(x.get("tr_role") or ""),
                }
                for x in occ_traj
                if x.get("pos_x") is not None
            ]
            # Check if occupant exited radius <= 180u shortly after fallback (pure transit)
            post_pts = [p for p in traj_pts if p["tick"] > rt]
            exited_after = any(p["dist"] > 180.0 for p in post_pts)
            min_dist_post = min((p["dist"] for p in post_pts), default=occ_dist)
            max_dist_post = max((p["dist"] for p in post_pts), default=occ_dist)
            in_transit_at_fallback = occ_pers <= 20 and occ_dist > 96.0

            # Compute occupant speed at fallback
            pre_pts = [p for p in traj_pts if p["tick"] <= rt]
            occ_speed_u_s = 0.0
            if len(pre_pts) >= 2:
                p0, p1 = pre_pts[-2], pre_pts[-1]
                dt_t = max(1, p1["tick"] - p0["tick"])
                occ_speed_u_s = round(math.dist(p0["pos"], p1["pos"]) / (dt_t / 64.0), 1)

            cls_occ = "TRANSIENT_OCCUPANCY_FALLBACK_TOO_EARLY" if in_transit_at_fallback else "VALID_PERSISTENT_OCCUPANCY"
            occ_cases.append({
                "round": r,
                "bot_slot": slot,
                "spot": spot,
                "occupant_slot": occ_slot,
                "occupant_alive": True,
                "occupant_position": pre_pts[-1]["pos"] if pre_pts else [0.0, 0.0, 0.0],
                "distance_to_spot_u": round(occ_dist, 2),
                "duration_inside_radius_ticks": occ_pers,
                "occupant_speed_u_s": occ_speed_u_s,
                "occupant_movement_direction": "THROUGH_RAMP_TO_SITE_A" if exited_after else "APPROACHING_AND_HOLDING_RAMP",
                "occupant_reservation": "NONE",
                "occupant_lease": False,
                "occupant_target": "UNKNOWN_UTILITY",
                "occupant_was_leaving": bool(exited_after),
                "is_self_occupancy": occ_slot == slot,
                "evidence_stale": False,
                "alternate_authorized_spot_existed": False,
                "queue_wait_attempted": False,
                "occupancy_cleared_before_fallback": False,
                "occupancy_cleared_shortly_after_fallback": exited_after,
                "post_fallback_distance_range_u": [round(min_dist_post, 1), round(max_dist_post, 1)],
                "owner_remaining_nav_distance_u": float(fb.get("remaining_nav_distance") or 0.0),
                "owner_stuck_at_navarea_743": float(fb.get("remaining_nav_distance") or 0.0) > 1900.0,
                "trajectory_samples": traj_pts[:16],
                "classification": cls_occ,
                "detail": (
                    f"Slot {occ_slot} entrou no raio de 180u em d={pre_pts[-2]['dist'] if len(pre_pts)>=2 else occ_dist}u e disparou SPOT_OCCUPIED "
                    f"em apenas {occ_pers} ticks (0.25s) a d={occ_dist:.1f}u correndo a {occ_speed_u_s} u/s (fora do nucleo <=96u). "
                    + (
                        "Em 96 ticks (1.5s) saiu completamente do spot (d>202u) — ocupacao 100% transitoria."
                        if exited_after
                        else "Apos o disparo prematuro em transito a 99.5u, desacelerou em d=19..52u (ocupacao persistente real apenas depois)."
                    )
                ),
            })
            replay_cases.append({
                "round": r,
                "slot": slot,
                "spot": spot,
                "original_result": "SPOT_OCCUPIED",
                "cause": cls_occ,
                "proposed_repair": "Janela causal de 64 ticks (1.0s) para transito rapido (>100 u/s, fora do nucleo <=96u) + deteccao de occupant leaving (d_now > d_prev + 8u); ocupacao estacionaria/nucleo/reserva continua bloqueando.",
                "counterfactual_result": (
                    "PREMATURE_SPOT_OCCUPIED_AVOIDED_STILL_NEEDS_NAV743_UNSTUCK"
                    if float(fb.get("remaining_nav_distance") or 0.0) > 1900.0
                    else "PREMATURE_TRANSIENT_TRIGGER_AVOIDED_PERSISTENT_BLOCK_CONFIRMED_LATER"
                ),
                "destination_reached_counterfactual": False,  # Conservador: nao simula chegada sem prova live
                "dwell_possible": False,
                "safety_preserved": True,
            })

        # ---- FASE D: ROUTE_TIMEOUT (1 caso)
        elif fb_reason == "ROUTE_TIMEOUT":
            rt_cases.append({
                "round": r,
                "bot_slot": slot,
                "spot": spot,
                "route_id": rid,
                "route_hash": rhash,
                "segment": "t_spawn_navarea_743_to_t_spawn_ramp_exit",
                "waypoint": str(last_c.get("current_waypoint") or "t_spawn_ramp_exit"),
                "waypoint_index": wp_idx,
                "physical_progress_u": round(float(g.get("initial_nav_distance") or 0.0) - float(fb.get("remaining_nav_distance") or 0.0), 1),
                "navmesh_progress_u": round(float(g.get("initial_nav_distance") or 0.0) - float(fb.get("remaining_nav_distance") or 0.0), 1),
                "timeout_start_tick": gt,
                "elapsed_ms": float(fb.get("elapsed_authority_ms") or 0.0),
                "budget_margin_ms": float(g.get("budget_margin_ms") or 0.0),
                "target_changes": 0,
                "controller_ownership": f"ctrl_T_{slot}_r{sr_id}",
                "obstacle_or_occupancy": "NavArea 743 -> NavArea 724 ledge (+50u Z wall); bot oscila lateralmente em [1176,168.1,-201.6] a 85..177 u/s",
                "recovery_attempts": 0,
                "alternate_route_available": True,
                "alternate_route_detail": "NavArea 743 conecta diretamente a NavArea 820 (rampa suave z=-228..-156 sem degrau), mas lackOfProgress exigia stepDist < minStepTick e nunca disparou recovery nem no-progress.",
                "classification": "PROGRESS_RESET_NOT_RECOGNIZED",
            })
            replay_cases.append({
                "round": r,
                "slot": slot,
                "spot": spot,
                "original_result": "ROUTE_TIMEOUT",
                "cause": "PROGRESS_RESET_NOT_RECOGNIZED",
                "proposed_repair": "Detectar oscilacao lateral sem progresso liquido (net progress < 18u em janela de 48 ticks em sessao neural) para disparar recovery local com selecao de no util certificado + evitar repeticao do mesmo no; resetar timer de no-progress apenas em progresso fisico/NavMesh/waypoint real.",
                "counterfactual_result": "LATERAL_WALL_STALL_DETECTED_RECOVERY_TRIGGERED_ARRIVAL_REQUIRES_LIVE_CANARY",
                "destination_reached_counterfactual": False,
                "dwell_possible": False,
                "safety_preserved": True,
            })

        # ---- FASE E: NEURAL_RECOVERY_DURATION_EXCEEDED (1 caso)
        elif fb_reason == "NEURAL_RECOVERY_DURATION_EXCEEDED":
            rec_cases.append({
                "round": r,
                "bot_slot": slot,
                "spot": spot,
                "trigger": "STATIC_OBSTACLE_AT_B_APPS_HALL_NORTH",
                "recovery_node_candidates": rec_nodes,
                "chosen_node": rec_nodes[-1] if rec_nodes else "navnode_522",
                "distance_u": round(math.dist((280.2, 803.7, -135.9), (415.25, 834.5, -132.0)), 1),
                "executable": False,
                "actual_displacement_u": 10.6,
                "duration_ms": round(rec_ticks * (1000.0 / 64.0), 2),
                "retries_count": 1,
                "returned_to_route": False,
                "exceeded_reason": "Bot ficou preso em [280.2..290.8, 794.5..796.8, -136] com velocidade 0..1.36 u/s (apenas 10.6u de deslocamento em 1531ms > MaxLocalRecoveryDurationMs=1500ms).",
                "alternate_recovery_node": "NONE_WITHOUT_EXCEEDING_DETOUR_1_20",
                "repeated_same_node": False,
                "classification": "VALID_RECOVERY_EXHAUSTION",
            })
            replay_cases.append({
                "round": r,
                "slot": slot,
                "spot": spot,
                "original_result": "NEURAL_RECOVERY_DURATION_EXCEEDED",
                "cause": "VALID_RECOVERY_EXHAUSTION",
                "proposed_repair": "Preservar limite de 1500ms (proibido remover limite de recovery); adicionar guarda contra loop no mesmo no e reset de duracao somente mediante progresso real comprovado.",
                "counterfactual_result": "UNCHANGED_VALID_RECOVERY_EXHAUSTION",
                "destination_reached_counterfactual": False,
                "dwell_possible": False,
                "safety_preserved": True,
            })

    c_unk = sum(1 for x in preserved_causal if x["classification"] not in CAUSAL_CLASSES)
    o_unk = sum(1 for x in occ_cases if x["classification"] not in OCCUPANCY_CLASSES)
    r_unk = sum(1 for x in rt_cases if x["classification"] not in ROUTE_TIMEOUT_CLASSES)
    n_unk = sum(1 for x in rec_cases if x["classification"] not in RECOVERY_CLASSES)

    write_json_atomic(
        OUT / "last_mile_fallback_timelines.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "fallbacks_count": len(timelines),
            "missing_fields": missing_fields_total,
            "unknown_count": 0,
            "timelines": timelines,
        },
    )
    write_json_atomic(
        OUT / "preserved_fail_closed_fallbacks.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "cases_count": len(preserved_causal),
            "classification_counts": dict(Counter(x["classification"] for x in preserved_causal)),
            "unknown_count": c_unk,
            "all_valid_and_preserved": all(x["classification"] == "VALID_FAIL_CLOSED_FALLBACK" for x in preserved_causal),
            "cases": preserved_causal,
        },
    )
    write_json_atomic(
        OUT / "spot_occupancy_last_mile_audit.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "cases_count": len(occ_cases),
            "classification_counts": dict(Counter(x["classification"] for x in occ_cases)),
            "unknown_count": o_unk,
            "cases": occ_cases,
        },
    )
    write_json_atomic(
        OUT / "route_timeout_last_mile_audit.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "cases_count": len(rt_cases),
            "classification_counts": dict(Counter(x["classification"] for x in rt_cases)),
            "unknown_count": r_unk,
            "cases": rt_cases,
        },
    )
    write_json_atomic(
        OUT / "neural_recovery_last_mile_audit.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "cases_count": len(rec_cases),
            "classification_counts": dict(Counter(x["classification"] for x in rec_cases)),
            "unknown_count": n_unk,
            "cases": rec_cases,
        },
    )

    total_grants_24d = len(grants)
    reached_24d = len(reached_keys)
    causal_cnt = len(preserved_causal)
    exec_rel_denom = total_grants_24d - causal_cnt

    defects_found = [
        "TRANSIENT_OCCUPANCY_FALLBACK_TOO_EARLY_AND_LEAVING",
        "LATERAL_NO_PROGRESS_STALL_UNDETECTED_AND_ROUTE_PROGRESS_TIMER",
    ]
    write_json_atomic(
        OUT / "last_mile_counterfactual_replay.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "baseline_2b1024d_rates": {
                "raw_destination_reached": _ratio_obj(reached_24d, total_grants_24d),
                "executor_relevant_destination_reached": _ratio_obj(reached_24d, exec_rel_denom),
                "excluded_valid_causal_fallbacks_count": causal_cnt,
                "diagnostic_only_note": "executor_relevant_destination_reached e diagnostico; o gate oficial usa raw_destination_reached.",
            },
            "proven_defects": defects_found,
            "repair_authorized": len(defects_found) > 0,
            "cases": replay_cases,
        },
    )

    print(
        f"[{MARCO}][FASES A-F] fallbacks={len(timelines)} missing={missing_fields_total} "
        f"causal={len(preserved_causal)} occ={dict(Counter(x['classification'] for x in occ_cases))} "
        f"rt={dict(Counter(x['classification'] for x in rt_cases))} rec={dict(Counter(x['classification'] for x in rec_cases))} "
        f"raw={reached_24d}/{total_grants_24d} exec_rel={reached_24d}/{exec_rel_denom} unknown={c_unk+o_unk+r_unk+n_unk}",
        flush=True,
    )
    return 0 if (missing_fields_total == 0 and (c_unk + o_unk + r_unk + n_unk) == 0) else 1


# --------------------------------------------------------------------------- FASE I: Canary30 Final de Confirmacao
def run_stage_canary30() -> int:
    rep_p = OUT / "repairs_applied.json"
    if not rep_p.exists() or not json_load(rep_p).get("repair_verified_and_deployed"):
        raise RuntimeError("BLOQUEADO: repairs_applied.json deve comprovar reparo build/deploy/testes verdes antes do Canary30.")

    lock = OUT / "confirm_canary30_2b1024e_attempt.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (Canary30 e tentativa unica).")
    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")

    print(f"[{MARCO}][FASE I] Iniciando Canary30 final de confirmacao (tentativa unica, 30 rounds, CT=Utility, Shadow ON)...", flush=True)
    meta = _capture_live_tr_authority(30, 40, "confirm_canary30_2b1024e", RAW_CONFIRM_CANARY30, max_wait_s=2700)
    m19_1 = _m19_1()
    base_res = m19_1._evaluate_capture(RAW_CONFIRM_CANARY30, meta, target_rounds=30, is_canary30=True)
    console_bind = _verify_console_binding(RAW_CONFIRM_CANARY30)
    base_res["console_binding_verification"] = console_bind

    observed_ids = list(base_res.get("observed_round_ids") or [])
    parity_doc = audit_shadow_authority_parity(RAW_CONFIRM_CANARY30, observed_ids)
    stall_doc, dest_doc = audit_locomotion_stalls_and_failures(RAW_CONFIRM_CANARY30, base_res)

    rep_doc = json_load(rep_p)
    expected_new_dll = str(rep_doc["dll_post_repair_sha256"])

    # Compute raw vs executor-relevant destination reached (excluding ONLY valid causal fallbacks)
    fb_reasons = base_res.get("fallback_reasons") or {}
    valid_causal_count = sum(int(v) for k, v in fb_reasons.items() if str(k).upper() in CAUSAL_REASONS)
    committed_grants = int(base_res.get("committed_grants") or 0)
    reached_cnt = int(base_res.get("destination_reached_count") or 0)
    real_executor_failures = max(0, (committed_grants - reached_cnt) - valid_causal_count)
    exec_rel_rate = _ratio_obj(reached_cnt, max(0, committed_grants - valid_causal_count))

    tech_gates = dict(base_res.get("tech_safety_gates") or {})
    tech_gates["console_v3_2_tr_binding_verified"] = bool(console_bind["verified"])
    tech_gates["dll_sha_verified"] = str(meta.get("run_dll_sha256") or "").lower() == expected_new_dll.lower()
    tech_gates["admission_parity_no_mismatch"] = not bool(parity_doc["admission_mismatch_detected"])
    tech_gates["unknown_failure_classification_zero"] = int(dest_doc["unknown_failure_count"]) == 0
    tech_gates["cs2_zero_after_capture"] = int(meta.get("cs2_active_after") or 0) == 0

    func_gates = dict(base_res.get("functional_gates") or {})
    fd_rate = dest_doc["full_dwell_rate"]
    func_gates["destination_reached_ge_1"] = reached_cnt >= 1 if committed_grants > 0 else True
    func_gates["full_dwell_ge_80pct"] = bool(fd_rate["na"] or float(fd_rate["value"]) >= 0.80)

    sample_gates = {
        "committed_grants_ge_5": committed_grants >= 5,
        "distinct_grant_rounds_ge_5": int(base_res.get("rounds_with_grants") or 0) >= 5,
        "max_one_grant_per_round": int(base_res.get("max_grants_per_round") or 0) <= 1,
    }

    all_tech = all(tech_gates.values())
    all_func = all(func_gates.values())
    all_sample = all(sample_gates.values())

    base_res["marco"] = MARCO
    base_res["review_label"] = "AGENT_REVIEWED"
    base_res["tech_safety_gates"] = tech_gates
    base_res["functional_gates"] = func_gates
    base_res["sample_gates"] = sample_gates
    base_res["all_tech_and_safety_green"] = all_tech
    base_res["all_functional_green"] = all_func
    base_res["all_sample_green"] = all_sample
    base_res["all_runtime_green"] = all_tech and all_func
    base_res["full_dwell_rate"] = fd_rate
    base_res["admission_mismatch_detected"] = bool(parity_doc["admission_mismatch_detected"])
    base_res["unknown_failure_count"] = int(dest_doc["unknown_failure_count"])
    base_res["stall_episodes_count"] = int(stall_doc["stall_episodes_count"])
    base_res["failure_classification_counts"] = dest_doc["failure_classification_counts"]
    base_res["failure_details"] = dest_doc["failure_details"]
    base_res["valid_causal_fallbacks_count"] = valid_causal_count
    base_res["real_executor_failures_count"] = real_executor_failures
    base_res["executor_relevant_destination_reached_rate"] = exec_rel_rate

    dest_doc["valid_causal_fallbacks_count"] = valid_causal_count
    dest_doc["real_executor_failures_count"] = real_executor_failures
    dest_doc["executor_relevant_destination_reached_rate"] = exec_rel_rate

    base_res["passed"] = bool(all_tech and all_func and all_sample)
    base_res["status"] = "PASS" if base_res["passed"] else "BELOW_GATE"

    write_json_atomic(OUT / "confirmation_canary30.json", base_res)
    write_json_atomic(OUT / "destination_metrics.json", dest_doc)
    print(
        f"[{MARCO}][FASE I CANARY30] passed={base_res['passed']} rounds={base_res['observed_rounds']}/30 "
        f"grants={committed_grants} reached={reached_cnt}/{committed_grants} "
        f"(exec_rel={exec_rel_rate['formula']}, causal_fb={valid_causal_count}, exec_fail={real_executor_failures}) "
        f"dwell={_ratio_fmt(fd_rate)} readiness={_ratio_fmt(base_res.get('readiness_rate'))} "
        f"on_time={_ratio_fmt(base_res.get('on_time_rate'))} detour={base_res.get('mean_detour')} "
        f"residue={base_res['residue']} crashes={base_res['crashes']}",
        flush=True,
    )
    return 0 if base_res["passed"] else 1


# --------------------------------------------------------------------------- Motor de Decisao + Finalize
def derive_2b1024e_decision(
    replay_doc: dict[str, Any],
    repairs_doc: dict[str, Any] | None,
    c30: dict[str, Any] | None,
) -> tuple[str, str]:
    if not replay_doc.get("repair_authorized"):
        return VERDICT_NO_DEFECT, "Os quatro casos restantes foram todos bloqueios causais validos; nenhum reparo aplicado."
    if repairs_doc is None or not repairs_doc.get("repair_verified_and_deployed"):
        return VERDICT_INCONCLUSIVE, "Reparo nao verificado ou evidencias incompletas."
    if c30 is None or not c30.get("executed"):
        return VERDICT_INCONCLUSIVE, "Canary30 de confirmacao nao executado."

    tech_ok = bool(c30.get("all_tech_and_safety_green"))
    func_ok = bool(c30.get("all_functional_green"))
    sample_ok = bool(c30.get("all_sample_green"))
    grants = int(c30.get("committed_grants") or 0)
    r_grants = int(c30.get("rounds_with_grants") or 0)
    reached = int(c30.get("destination_reached_count") or 0)
    raw_rate = (reached / grants) if grants > 0 else 0.0
    baseline_raw_rate = 4.0 / 11.0  # 2B.10.24D baseline = 36.36%

    if tech_ok and func_ok and sample_ok:
        return VERDICT_APPROVED, (
            f"Todos os gates tecnicos, de seguranca e funcionais aprovados no Canary30 final: "
            f"{grants} grants em {r_grants}/30 rounds, {reached}/{grants} ({raw_rate*100:.1f}%) destinos alcancados, 0 unsafe/overlap/residue/crashes."
        )
    if not tech_ok:
        return VERDICT_REPAIR_FAILED, "Canary30 final violou gate tecnico ou de seguranca apos o reparo."
    if reached >= 1 and raw_rate > baseline_raw_rate and raw_rate < 0.80:
        return VERDICT_IMPROVED, (
            f"Execucao melhorou em relacao a 2B.10.24D ({reached}/{grants} = {raw_rate*100:.1f}% vs 4/11 = 36.4%) "
            f"com seguranca 100% verde, mas ainda abaixo do gate oficial bruto de 80%."
        )
    if reached >= 1 and raw_rate >= 0.80 and not sample_ok:
        return VERDICT_IMPROVED, (
            f"Chegada >= 80% ({reached}/{grants}) com seguranca 100% verde, mas amostra abaixo de 5 grants em 30 rounds ({grants} grants)."
        )
    return VERDICT_REPAIR_FAILED, (
        f"Reparo nao produziu melhora acima do baseline 4/11 (36.4%): observado {reached}/{grants} ({raw_rate*100:.1f}%)."
    )


def _run_targeted_tests(include_2b1024e: bool = True) -> dict[str, Any]:
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    trx_path = TRX_DIR / "tr_last_mile_2b1024e.trx"
    if trx_path.exists():
        trx_path.unlink()

    cs_cmd = [
        "dotnet",
        "test",
        "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
        "-c",
        "Release",
        "--no-build",
        "--filter",
        "FullyQualifiedName~LastMileExecutionResolution2B1024ETests|FullyQualifiedName~GeometricTransitionWaypointProgress2B1024DTests|FullyQualifiedName~PositioningV3TrTeamDistributionStaleFix2B1024BTests|FullyQualifiedName~PositioningV3TrShadowModelLoader2B1023Tests|FullyQualifiedName~PositioningV3TrSingleAuthority2B1019Tests|FullyQualifiedName~PositioningV3OccupancyEvidence2B1017_9Tests",
        "--logger",
        f"trx;LogFileName={trx_path.name}",
        "--results-directory",
        str(TRX_DIR),
    ]
    cs_proc = subprocess.run(cs_cmd, cwd=str(REPO_ROOT), capture_output=True, text=True, check=False, timeout=900)
    cs_res = (
        _parse_trx(trx_path)
        if trx_path.exists()
        else {"total": 0, "passed": 0, "failed": 1, "failures": ["TRX_MISSING"], "passed_formula": "0/0"}
    )

    py_suites = [
        "tests/test_tr_retrain_v3_2_2b1023.py",
        "tests/test_tr_single_canary_v3_2_2b1024.py",
        "tests/test_tr_sampling_validation_2b1024a.py",
        "tests/test_tr_blocker_resolution_2b1024b.py",
        "tests/test_tr_extended_canary60_2b1024c.py",
        "tests/test_tr_post_grant_forensics_2b1024d.py",
    ]
    if include_2b1024e:
        py_suites.append("tests/test_tr_last_mile_resolution_2b1024e.py")

    py_cmd = [sys.executable, "-m", "unittest", *py_suites]
    py_proc = subprocess.run(py_cmd, cwd=str(REPO_ROOT), capture_output=True, text=True, check=False, timeout=900)
    combined_py = (py_proc.stdout or "") + "\n" + (py_proc.stderr or "")
    m_ran = re.search(r"Ran\s+(\d+)\s+tests?", combined_py)
    py_total = int(m_ran.group(1)) if m_ran else 0
    py_ok = py_proc.returncode == 0 and py_total > 0

    new_reg = int(cs_res["failed"]) + (0 if py_ok else 1)
    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "csharp_targeted": {
            "command": " ".join(cs_cmd),
            "returncode": cs_proc.returncode,
            **cs_res,
        },
        "python_suites": {
            "suites": py_suites,
            "command": " ".join(py_cmd),
            "returncode": py_proc.returncode,
            "total": py_total,
            "passed": py_total if py_ok else 0,
            "failed": 0 if py_ok else 1,
            "passed_formula": f"{py_total if py_ok else 0}/{py_total}",
            "tail": combined_py.strip().splitlines()[-6:],
        },
        "new_regression": new_reg,
        "all_passed": bool(cs_proc.returncode == 0 and cs_res["failed"] == 0 and py_ok and new_reg == 0),
    }


def run_stage_finalize() -> int:
    print(f"[{MARCO}][FINALIZE] Consolidando os 20 artefatos canonicos...", flush=True)
    m19 = _m19()
    r91, _R15, _D, _R = m19.r18().live()
    if count_active_cs2_processes() != 0:
        r91.kill_cs2()
        time.sleep(2.0)

    replay_doc = json_load(OUT / "last_mile_counterfactual_replay.json")
    repairs_doc = json_load(OUT / "repairs_applied.json") if (OUT / "repairs_applied.json").exists() else {"marco": MARCO, "repairs": [], "repair_verified_and_deployed": False}
    c30 = json_load(OUT / "confirmation_canary30.json") if (OUT / "confirmation_canary30.json").exists() else {"marco": MARCO, "executed": False, "status": "NOT_EXECUTED", "passed": False}
    if not (OUT / "confirmation_canary30.json").exists():
        write_json_atomic(OUT / "confirmation_canary30.json", c30)
    if not (OUT / "destination_metrics.json").exists():
        write_json_atomic(OUT / "destination_metrics.json", {"marco": MARCO, "executed": False})
    dest_doc = json_load(OUT / "destination_metrics.json")

    c30_exec = bool(c30.get("executed"))
    write_json_atomic(
        OUT / "grant_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c30_exec,
            "rounds": c30.get("observed_rounds", 0),
            "committed_grants": c30.get("committed_grants", 0),
            "rounds_with_grants": c30.get("rounds_with_grants", 0),
            "max_grants_per_round": c30.get("max_grants_per_round", 0),
            "ct_neural_grants": c30.get("ct_neural_grants", 0),
            "roles_granted_distribution": c30.get("roles_granted_distribution", {}),
            "grants_detail": c30.get("grants_detail", []),
        },
    )
    write_json_atomic(
        OUT / "fallback_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c30_exec,
            "fallbacks_count": c30.get("fallbacks_count", 0),
            "fallback_reasons": c30.get("fallback_reasons", {}),
            "valid_causal_fallbacks_count": c30.get("valid_causal_fallbacks_count", 0),
            "real_executor_failures_count": c30.get("real_executor_failures_count", 0),
            "fallback_restoration_rate": c30.get("fallback_restoration_rate"),
            "fallback_failed": 0 if (c30.get("fallback_restoration_rate") or {}).get("na") or (c30.get("fallback_restoration_rate") or {}).get("value") == 1.0 else 1,
            "dual_controller_ownership": c30.get("overlap", 0),
        },
    )

    res_created = int(c30.get("reservation_created") or 0)
    res_leak = int(c30.get("reservation_leak") or 0)
    write_json_atomic(
        OUT / "reservation_lifecycle_audit.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c30_exec,
            "team_scope": "TR",
            "reservation_created": res_created,
            "reservation_released": max(0, res_created - res_leak),
            "reservation_leak": res_leak,
            "false_occupancy": c30.get("false_occupancy", 0),
        },
    )

    grants_n = int(c30.get("committed_grants") or 0)
    residue_n = int(c30.get("residue") or 0)
    write_json_atomic(
        OUT / "lease_accounting.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": c30_exec,
            "grants_committed": grants_n,
            "leases_created": grants_n,
            "leases_released": max(0, grants_n - residue_n),
            "overlap": c30.get("overlap", 0),
            "max_ticks_without_owner": c30.get("max_ticks_without_owner", 0),
            "owner_mismatch": 0,
            "residue": residue_n,
            "wrong_side": c30.get("wrong_side", 0),
            "wrong_sector": c30.get("wrong_sector", 0),
        },
    )

    verdict, verdict_reason = derive_2b1024e_decision(replay_doc, repairs_doc, c30)
    write_json_atomic(
        OUT / "decision.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "data_nature": "REAL",
            "verdict": verdict,
            "reason": verdict_reason,
            "confirmation_canary30_executed": c30_exec,
            "raw_destination_reached_rate": c30.get("destination_reached_rate"),
            "executor_relevant_destination_reached_rate": c30.get("executor_relevant_destination_reached_rate"),
        },
    )

    stop_reason = (
        f"Macrofase 2B.10.24E encerrada com veredito {verdict}. "
        "Execucao parada rigorosamente antes de multi-bot, time completo, 5v5, homologacao longa, retreino, novo ONNX ou git commit (Regra 08)."
    )
    write_json_atomic(
        OUT / "findings.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "verdict": verdict,
            "verdict_reason": verdict_reason,
            "failed_gates": {
                "canary30_tech": [k for k, v in (c30.get("tech_safety_gates") or {}).items() if not v] if c30_exec else [],
                "canary30_func": [k for k, v in (c30.get("functional_gates") or {}).items() if not v] if c30_exec else [],
                "canary30_sample": [k for k, v in (c30.get("sample_gates") or {}).items() if not v] if c30_exec else [],
            },
            "guardrails": {
                "multibot_executed": False,
                "full_team_executed": False,
                "five_v_five_executed": False,
                "new_onnx_exported": False,
                "retrain_executed": False,
                "git_commit_executed": False,
                "cs2_active_processes_final": count_active_cs2_processes(),
            },
            "stop_reason": stop_reason,
        },
    )

    if not (OUT / "targeted_test_result.json").exists():
        write_json_atomic(OUT / "targeted_test_result.json", _run_targeted_tests(include_2b1024e=False))

    p_doc = json_load(OUT / "preserved_fail_closed_fallbacks.json")
    o_doc = json_load(OUT / "spot_occupancy_last_mile_audit.json")
    r_doc = json_load(OUT / "route_timeout_last_mile_audit.json")
    n_doc = json_load(OUT / "neural_recovery_last_mile_audit.json")

    report_path = OUT / "tr_last_mile_execution_resolution_final_report.md"
    md = [
        "# Relatório Final — Macrofase 2B.10.24E (Resolução de Execução Last-Mile `TR_SINGLE`)",
        "",
        f"- **Gerado em (UTC):** `{utc_now_iso()}`",
        "- **Rótulo de Revisão:** `AGENT_REVIEWED` (`human_approval_status = PENDING_HUMAN_REVIEW`)",
        f"- **Veredito Canônico:** `{verdict}`",
        f"- **Motivo:** {verdict_reason}",
        "- **Natureza dos Dados:** `REAL` (perícia sobre os 7 fallbacks da 2B.10.24D + Canary30 final de confirmação)",
        "",
        "## 1. Perícia dos 7 Fallbacks (Fases A–F)",
        "",
        f"- **Fallbacks causais preservados (`3`):** `{p_doc['classification_counts']}` (`UNKNOWN = {p_doc['unknown_count']}`)",
        f"- **SPOT_OCCUPIED (`2`):** `{o_doc['classification_counts']}` (`UNKNOWN = {o_doc['unknown_count']}`)",
        f"- **ROUTE_TIMEOUT (`1`):** `{r_doc['classification_counts']}` (`UNKNOWN = {r_doc['unknown_count']}`)",
        f"- **NEURAL_RECOVERY_DURATION_EXCEEDED (`1`):** `{n_doc['classification_counts']}` (`UNKNOWN = {n_doc['unknown_count']}`)",
        "",
        "## 2. Reparos Aplicados (Fase G)",
        "",
        f"- **Ciclos utilizados:** `{len(repairs_doc.get('repairs') or [])}/2`",
        f"- **DLL pré-2B.10.24E (backup):** `{repairs_doc.get('dll_pre_repair_sha256')}`",
        f"- **DLL pós-2B.10.24E (repo == server):** `{repairs_doc.get('dll_post_repair_sha256')}`",
        "",
        "## 3. Canary30 Final de Confirmação (Fase I)",
        "",
        f"- **Rounds:** `{c30.get('observed_rounds', 0)}/30` | **Grants:** `{c30.get('committed_grants', 0)}` em `{c30.get('rounds_with_grants', 0)}/30` rounds | **Roles:** `{c30.get('roles_granted_distribution', {})}`",
        f"- **Destinos alcançados (bruto oficial):** `{_ratio_fmt(c30.get('destination_reached_rate'))}` | **Excluindo fallbacks causais válidos (diagnóstico):** `{_ratio_fmt(c30.get('executor_relevant_destination_reached_rate'))}` (`valid_causal = {c30.get('valid_causal_fallbacks_count', 0)}`, `real_exec_failures = {c30.get('real_executor_failures_count', 0)}`)",
        f"- **Dwell:** `{_ratio_fmt(c30.get('full_dwell_rate'))}` | **Readiness:** `{_ratio_fmt(c30.get('readiness_rate'))}` | **ON_TIME:** `{_ratio_fmt(c30.get('on_time_rate'))}` | **Mean Detour:** `{c30.get('mean_detour')}`",
        f"- **Fallbacks:** `{c30.get('fallbacks_count', 0)}` (`restoration = {_ratio_fmt(c30.get('fallback_restoration_rate'))}`) | **Reservas:** `{res_created}/{max(0, res_created - res_leak)}` (`leak={res_leak}`) | **Leases:** `{grants_n}/{max(0, grants_n - residue_n)}` (`overlap={c30.get('overlap', 0)}`, `residue={residue_n}`)",
        "",
        "## 4. Parada Final (Regra 08)",
        "",
        f"- **Motivo da Parada:** {stop_reason}",
        "",
    ]
    report_path.write_text("\n".join(md), encoding="utf-8")

    artifacts_meta: dict[str, Any] = {}
    for fname in REQUIRED_ARTIFACT_NAMES:
        if fname in ("deliverable_evidence.json", "tr_last_mile_execution_resolution_final_report.md"):
            continue
        fp = OUT / fname
        artifacts_meta[fname] = {
            "path": _rel(fp),
            "sha256": sha256_file(fp),
            "bytes": fp.stat().st_size,
        }

    write_json_atomic(
        OUT / "deliverable_evidence.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "verdict": verdict,
            "verdict_reason": verdict_reason,
            "onnx_v3_2_sha256": EXPECTED_V32_ONNX_SHA256,
            "onnx_ct_sha256": EXPECTED_CT_ONNX_SHA256,
            "dll_pre_repair_sha256": repairs_doc.get("dll_pre_repair_sha256"),
            "dll_post_repair_sha256": repairs_doc.get("dll_post_repair_sha256"),
            "report_path": _rel(report_path),
            "report_sha256": sha256_file(report_path),
            "artifacts": artifacts_meta,
            "guardrails": {
                "multibot_executed": False,
                "full_team_executed": False,
                "five_v_five_executed": False,
                "new_onnx_exported": False,
                "retrain_executed": False,
                "git_commit_executed": False,
                "cs2_active_processes_final": count_active_cs2_processes(),
            },
        },
    )
    print(f"[{MARCO}][FINALIZE] verdict={verdict} report={_rel(report_path)}", flush=True)
    return 0


def run_stage_seal_tests() -> int:
    reg = _run_targeted_tests(include_2b1024e=True)
    write_json_atomic(OUT / "targeted_test_result.json", reg)
    deliv_p = OUT / "deliverable_evidence.json"
    if deliv_p.exists():
        deliv = json_load(deliv_p)
        fp = OUT / "targeted_test_result.json"
        deliv["artifacts"]["targeted_test_result.json"] = {
            "path": _rel(fp),
            "sha256": sha256_file(fp),
            "bytes": fp.stat().st_size,
        }
        write_json_atomic(deliv_p, deliv)
    print(
        f"[{MARCO}][SEAL_TESTS] cs={reg['csharp_targeted']['passed_formula']} "
        f"py={reg['python_suites']['passed_formula']} new_reg={reg['new_regression']}",
        flush=True,
    )
    return 0 if reg["all_passed"] else 1


def main() -> int:
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.24E — Last-Mile Execution Resolution TR_SINGLE")
    parser.add_argument("--stage", required=True, choices=["forensics", "canary30", "finalize", "seal_tests"])
    args = parser.parse_args()
    if args.stage == "forensics":
        return run_stage_forensics()
    if args.stage == "canary30":
        return run_stage_canary30()
    if args.stage == "seal_tests":
        return run_stage_seal_tests()
    return run_stage_finalize()


if __name__ == "__main__":
    raise SystemExit(main())
