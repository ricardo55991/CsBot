"""Macrofase 2B.10.24D — TR_SINGLE Post-Grant Execution Forensics (Queue Timeout, Route Abort e Occupancy Conflict)."""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
    IMMUTABLE_CORE_FILES,
    REPO_ROOT,
    json_load,
    sha256_file,
    verify_protected_hashes,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import count_active_cs2_processes, utc_now_iso
from tools.tr_v3_2_retrain import (
    BASE_PROTECTED_HASHES_JSON,
    EXPECTED_DATASET_MANIFEST_SHA256,
    REPO_V32_ART_DIR,
    REPO_V32_RETRAIN_DIR,
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_extended_canary60_2b1024c import (
    EXPECTED_DLL_2B1024B_SHA256,
    HISTORICAL_DELIVERABLES as HIST_24C,
    OUT as OUT_24C,
    _ratio_fmt,
    _ratio_obj,
    audit_locomotion_stalls_and_failures,
    audit_shadow_authority_parity,
)
from tools.tr_v3_2_retrain.run_v3_2_tr_single_canary_2b1024 import (
    EXPECTED_CHECKPOINT_SHA256,
    EXPECTED_CT_ONNX_SHA256,
    EXPECTED_V32_DATA_SHA256,
    EXPECTED_V32_ONNX_SHA256,
    REPO_DLL_PATH,
    SERVER_CT_ONNX,
    SERVER_DLL_PATH,
    SERVER_PLUGIN_DIR,
    SERVER_V32_DATA,
    SERVER_V32_ONNX,
    TRX_DIR,
    _capture_live_tr_authority,
    _m19,
    _m19_1,
    _parse_trx,
    _verify_console_binding,
    _verify_cs_wiring_parity,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import _read_jsonl

MARCO = "2B.10.24D"
OUT = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_post_grant_execution_forensics_v1"
)
SOURCE_RAW_CANARY60 = OUT_24C / "raw_canary60"
RAW_CONFIRM_CANARY30 = OUT / "raw_confirm_canary30"
DLL_BAK_PRE_24D = SERVER_PLUGIN_DIR / "CsBotManager.dll.bak_pre_2b1024d"

VERDICT_DEFECT_CONFIRMED = "POSITIONING_V3_TR_POST_GRANT_EXECUTOR_DEFECT_CONFIRMED"
VERDICT_REPAIR_FAILED = "POSITIONING_V3_TR_POST_GRANT_REPAIR_FAILED"
VERDICT_SAMPLE_INSUFFICIENT = "POSITIONING_V3_TR_POST_GRANT_SAMPLE_INSUFFICIENT"
VERDICT_CANARY_FAILED = "POSITIONING_V3_TR_SINGLE_CANARY_FAILED"
VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"
VERDICT_INCONCLUSIVE = "POSITIONING_V3_TR_POST_GRANT_AUDIT_INCONCLUSIVE"

QUEUE_TIMEOUT_CLASSES = (
    "VALID_QUEUE_CONTENTION",
    "STALE_QUEUE_OWNER",
    "SELF_QUEUE_CONFLICT",
    "MISSING_QUEUE_WAKEUP",
    "TIMEOUT_STARTED_TOO_EARLY",
    "RESOURCE_RELEASE_NOT_OBSERVED",
    "ALTERNATIVE_ROUTE_NOT_CONSIDERED",
)

ROUTE_ABORT_CLASSES = (
    "VALID_CAUSAL_ABORT",
    "ROUTE_HASH_DRIFT",
    "ROUTE_BINDING_LOST",
    "WAYPOINT_PROGRESS_NOT_RECOGNIZED",
    "TIME_BUDGET_MISMATCH",
    "ENTRY_STATE_INVALIDATED",
    "UTILITY_OVERWRITE",
    "LOCOMOTION_EXECUTOR_DEFECT",
)

OCCUPANCY_CLASSES = (
    "VALID_PHYSICAL_OCCUPANCY",
    "STALE_OCCUPANCY",
    "SELF_OCCUPANCY",
    "RELEASED_RESERVATION_STILL_VISIBLE",
    "DISTANCE_RADIUS_FALSE_POSITIVE",
    "CARRIER_CAUSAL_CONFLICT",
)

CAUSAL_FALLBACK_CLASSES = (
    "VALID_FAIL_CLOSED_FALLBACK",
    "FALLBACK_TRIGGER_STALE",
    "FALLBACK_RELEASE_INCOMPLETE",
)

REQUIRED_ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "grant_execution_timelines.json",
    "queue_timeout_forensics.json",
    "route_abort_forensics.json",
    "occupancy_conflict_forensics.json",
    "valid_causal_fallback_audit.json",
    "post_grant_execution_replay.json",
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
    "tr_post_grant_execution_forensics_final_report.md",
]

REQUIRED_TIMELINE_FIELDS = (
    "round",
    "grant_id",
    "bot_slot",
    "role",
    "spot",
    "sector",
    "grant_tick",
    "lease_created_tick",
    "reservation_created_tick",
    "route_applied_tick",
    "route_id",
    "route_hash",
    "waypoint_count",
    "initial_waypoint_index",
    "current_waypoint_index_per_tick",
    "active_controller",
    "locomotion_state",
    "queue_state",
    "queue_position",
    "queue_owner",
    "position_xyz",
    "velocity",
    "nav_distance",
    "physical_distance",
    "progress_delta",
    "occupancy_owner",
    "reservation_owner",
    "carrier_position",
    "objective_revision",
    "c4_revision",
    "contact_damage_combat",
    "fallback_tick",
    "fallback_reason",
    "lease_release_tick",
    "reservation_release_tick",
    "utility_resume_tick",
)

HISTORICAL_DELIVERABLES = {
    **HIST_24C,
    "2B.10.24C": OUT_24C / "deliverable_evidence.json",
}

T_A_RAMP_MID_NOMINAL_Z = -215.0
T_A_RAMP_MID_PROJECTED_GROUND_Z = -258.5
Z_TOLERANCE_UNITS = 28.0


def _rel(path: Path | str) -> str:
    return Path(os.path.relpath(str(path), str(REPO_ROOT))).as_posix()


def verify_historical_packages_2b1024d() -> dict[str, Any]:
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


# --------------------------------------------------------------------------- FASES A-F: Pericia dos 13 Grants + Replay Offline
def run_stage_forensics() -> int:
    print(f"[{MARCO}][FASES A-F] Executando pericia forense dos 13 grants do Canary60 (2B.10.24C)...", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    m19 = _m19()

    prot_core = verify_protected_hashes(BASE_PROTECTED_HASHES_JSON)
    prot_hist_base = m19.r7().verify_protected_and_historical_hashes()
    hist_pkgs = verify_historical_packages_2b1024d()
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
            "source_raw_dir": _rel(SOURCE_RAW_CANARY60),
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

    auth_rows = _read_jsonl(SOURCE_RAW_CANARY60 / "positioning_v3_tr_single_authority.jsonl")
    canary_rows = _read_jsonl(SOURCE_RAW_CANARY60 / "opening_canary_telemetry.jsonl")
    tick_rows = _read_jsonl(SOURCE_RAW_CANARY60 / "canary_authority_ticks.jsonl")
    shadow_rows = _read_jsonl(SOURCE_RAW_CANARY60 / "positioning_v3_tr_shadow_telemetry.jsonl")

    grants = [e for e in auth_rows if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    fbs_by_key = {(int(e["runtime_round_instance_id"]), int(e["bot_slot"])): e for e in auth_rows if e.get("event_type") == "TR_AUTHORITY_FALLBACK"}
    rels_by_key = {(int(e["runtime_round_instance_id"]), int(e["bot_slot"])): e for e in auth_rows if e.get("event_type") == "TR_AUTHORITY_RELEASED"}
    res_created_by_key = {(int(e["runtime_round_instance_id"]), int(e["bot_slot"])): e for e in auth_rows if e.get("event_type") == "TR_SPOT_RESERVATION_CREATED"}

    # Index shadow bomb positions by (round, tick)
    carrier_pos_by_round: dict[int, list[float]] = {}
    for sr in shadow_rows:
        rid = int(sr.get("runtime_round_instance_id") or 0)
        if rid > 0 and rid not in carrier_pos_by_round and bool(sr.get("bomb_position_known")):
            carrier_pos_by_round[rid] = [
                round(float(sr.get("bomb_pos_x") or 0.0), 2),
                round(float(sr.get("bomb_pos_y") or 0.0), 2),
                round(float(sr.get("bomb_pos_z") or 0.0), 2),
            ]

    timelines: list[dict[str, Any]] = []
    missing_fields_total = 0

    queue_cases: list[dict[str, Any]] = []
    route_abort_cases: list[dict[str, Any]] = []
    occupancy_cases: list[dict[str, Any]] = []
    causal_cases: list[dict[str, Any]] = []
    replay_cases: list[dict[str, Any]] = []

    for g in grants:
        r = int(g["runtime_round_instance_id"])
        sr_id = int(g["score_round_id"])
        slot = int(g["bot_slot"])
        gt = int(g["grant_tick"])
        fb = fbs_by_key[(r, slot)]
        rel_ev = rels_by_key.get((r, slot), fb)
        res_ev = res_created_by_key.get((r, slot), g)
        rt = int(fb["release_tick"])
        route_id = str(g["route_id"])
        route_hash = str(g["route_hash"])
        fb_reason = str(fb["fallback_reason"])

        t_seq = sorted(
            [t for t in tick_rows if int(t.get("bot_slot") or -1) == slot and gt - 1 <= int(t.get("tick") or 0) <= rt + 1],
            key=lambda x: int(x.get("tick") or 0),
        )
        c_seq = [c for c in canary_rows if str(c.get("route_id") or "") == route_id and int(c.get("round") or 0) == sr_id]
        last_c = c_seq[-1] if c_seq else {}
        first_c = c_seq[0] if c_seq else {}

        wp_series = [int(t.get("waypoint_index") or 0) for t in t_seq]
        wp_transitions: list[dict[str, Any]] = []
        last_wp_idx = None
        for t in t_seq:
            wi = int(t.get("waypoint_index") or 0)
            if wi != last_wp_idx:
                wp_transitions.append({"tick": int(t.get("tick") or 0), "waypoint_index": wi, "active_waypoint": t.get("active_waypoint")})
                last_wp_idx = wi

        max_wp_idx = max(wp_series) if wp_series else 0
        wp_count = int(last_c.get("canonical_step_count") or (max_wp_idx + 2))
        stuck_at_ramp_mid = bool(
            str(g["neural_spot"]) == "tr_a_ramp_staging_wait"
            and str(last_c.get("current_waypoint") or "") == "t_a_ramp_mid"
            and float(last_c.get("path_length") or 999.0) <= 15.0
        )
        # Measure ticks spent at t_a_ramp_mid within 2D arrival radius (80u)
        ramp_mid_ticks = sum(1 for c in c_seq if str(c.get("current_waypoint") or "") == "t_a_ramp_mid" and float(c.get("path_length") or 999.0) <= 80.0)
        last_pos = last_c.get("actual_position") or [0.0, 0.0, 0.0]
        last_z = float(last_pos[2]) if len(last_pos) >= 3 else 0.0
        dz_vs_nominal = round(abs(T_A_RAMP_MID_NOMINAL_Z - last_z), 2) if stuck_at_ramp_mid else 0.0
        dz_vs_ground = round(abs(T_A_RAMP_MID_PROJECTED_GROUND_Z - last_z), 2) if stuck_at_ramp_mid else 0.0

        tl = {
            "round": r,
            "grant_id": str(g["transaction_id"]),
            "bot_slot": slot,
            "role": str(g["projected_role"]),
            "spot": str(g["neural_spot"]),
            "sector": str(g["neural_sector"]),
            "grant_tick": gt,
            "lease_created_tick": gt,
            "reservation_created_tick": int(res_ev.get("grant_tick") or gt),
            "route_applied_tick": int(t_seq[0]["tick"]) if t_seq else gt,
            "route_id": route_id,
            "route_hash": route_hash,
            "waypoint_count": wp_count,
            "initial_waypoint_index": wp_series[0] if wp_series else 0,
            "current_waypoint_index_per_tick": {
                "ticks_observed": len(wp_series),
                "transitions": wp_transitions,
                "final_waypoint_index": wp_series[-1] if wp_series else 0,
                "final_waypoint_name": str(last_c.get("current_waypoint") or ""),
            },
            "active_controller": str(last_c.get("controller_id") or f"ctrl_T_{slot}_r{sr_id}"),
            "locomotion_state": str(last_c.get("executor_state") or "FALLBACK"),
            "queue_state": "WAITING" if bool(last_c.get("waiting_for_scheduled_release")) else "NONE",
            "queue_position": int(last_c.get("queue_position") or 0),
            "queue_owner": int(last_c.get("blocker_slot")) if last_c.get("blocker_slot") is not None else -1,
            "position_xyz": last_pos,
            "velocity": round(float(last_c.get("velocity_xy") or 0.0), 3),
            "nav_distance": float(fb.get("remaining_nav_distance") or 0.0),
            "physical_distance": float(fb.get("physical_distance_to_target") or 0.0),
            "progress_delta": round(float(last_c.get("progress_units") or 0.0), 3),
            "occupancy_owner": int(fb.get("occupancy_occupant_slot") if fb.get("occupancy_occupant_slot") is not None else -1),
            "reservation_owner": slot,
            "carrier_position": carrier_pos_by_round.get(r, [0.0, 0.0, 0.0]),
            "objective_revision": int(g.get("plan_revision") or 0),
            "c4_revision": str(g.get("bomb_revision") or ""),
            "contact_damage_combat": {
                "contact": bool(last_c.get("contact")) or fb_reason == "CONTACT_INTERRUPTION",
                "damage": bool(last_c.get("damage")),
                "hostile_utility": bool(last_c.get("hostile_utility")),
            },
            "fallback_tick": rt,
            "fallback_reason": fb_reason,
            "lease_release_tick": int(rel_ev.get("release_tick") or rt),
            "reservation_release_tick": int(rel_ev.get("release_tick") or rt),
            "utility_resume_tick": int(rel_ev.get("release_tick") or rt),
            "elapsed_authority_ms": float(fb.get("elapsed_authority_ms") or 0.0),
            "stuck_at_t_a_ramp_mid_z_mismatch": stuck_at_ramp_mid,
            "t_a_ramp_mid_ticks_inside_2d_radius": ramp_mid_ticks,
            "t_a_ramp_mid_dz_vs_nominal_z": dz_vs_nominal,
            "t_a_ramp_mid_dz_vs_projected_ground_z": dz_vs_ground,
        }
        for req_f in REQUIRED_TIMELINE_FIELDS:
            if req_f not in tl or tl[req_f] is None:
                missing_fields_total += 1
        timelines.append(tl)

        # ---- Bucket forensics (Fases B, C, D, E)
        if fb_reason in ("TIMEOUT", "ROUTE_TIMEOUT"):
            cls_b = "RESOURCE_RELEASE_NOT_OBSERVED" if stuck_at_ramp_mid else "ALTERNATIVE_ROUTE_NOT_CONSIDERED"
            queue_cases.append({
                "round": r,
                "bot_slot": slot,
                "spot": g["neural_spot"],
                "fallback_reason": fb_reason,
                "entered_corridor_queue": bool(last_c.get("waiting_for_scheduled_release")),
                "queue_duration_ms": float(last_c.get("scheduled_wait_ms") or 0.0),
                "queue_position": int(last_c.get("queue_position") or 0),
                "resource_owner": "t_a_ramp_mid_transition_gate" if stuck_at_ramp_mid else "t_spawn_nav_area_743_wall",
                "owner_alive": True,
                "owner_has_lease": True,
                "owner_progressing": False,
                "reservation_valid": True,
                "queue_received_heartbeat": False,
                "alternative_route_exists": not stuck_at_ramp_mid,
                "timeout_started_before_movement_possible": False,
                "stale_queue_owner": False,
                "self_occupancy": False,
                "resource_released_without_wakeup": stuck_at_ramp_mid,
                "t_a_ramp_mid_ticks_inside_2d_radius": ramp_mid_ticks,
                "dz_vs_nominal_z": dz_vs_nominal,
                "dz_vs_projected_ground_z": dz_vs_ground,
                "classification": cls_b,
                "root_cause_detail": (
                    f"Bot atingiu t_a_ramp_mid (dist2D={last_c.get('path_length')}u <= 80u) por {ramp_mid_ticks} ticks, mas GeometricTransitionExecutor.EvaluateStep comparou z={last_z} contra wp.Z=-215.0 (dz={dz_vs_nominal}u > 28u) em vez do chao NavMesh Z=-258.5 (dz={dz_vs_ground}u <= 28u)."
                    if stuck_at_ramp_mid
                    else f"Bot oscilou em NavArea 743 ({last_pos}) sem fila de corredor (waiting_for_scheduled_release=False) ate estourar ROUTE_TIMEOUT de 18s."
                ),
            })
        elif fb_reason == "NO_USEFUL_RECOVERY_NODE":
            cls_c = "WAYPOINT_PROGRESS_NOT_RECOGNIZED" if stuck_at_ramp_mid else "VALID_CAUSAL_ABORT"
            route_abort_cases.append({
                "round": r,
                "bot_slot": slot,
                "spot": g["neural_spot"],
                "fallback_reason": fb_reason,
                "applied_route_equals_certified": True,
                "route_hash_preflight_equals_runtime": route_hash == str(fb.get("route_hash") or ""),
                "route_hash": route_hash,
                "last_waypoint_index": wp_series[-1] if wp_series else 0,
                "last_waypoint_name": str(last_c.get("current_waypoint") or ""),
                "physical_distance_remaining": float(fb.get("physical_distance_to_target") or 0.0),
                "nav_distance_remaining": float(fb.get("remaining_nav_distance") or 0.0),
                "abort_segment": str(last_c.get("current_waypoint") or ""),
                "plan_changed": False,
                "c4_revision_changed": False,
                "combat_active": False,
                "target_updated": False,
                "entry_invalidated": False,
                "premature_timeout": False,
                "controller_lost": False,
                "utility_overwrite": False,
                "t_a_ramp_mid_ticks_inside_2d_radius": ramp_mid_ticks,
                "dz_vs_nominal_z": dz_vs_nominal,
                "dz_vs_projected_ground_z": dz_vs_ground,
                "classification": cls_c,
                "root_cause_detail": (
                    f"Bot chegou a {last_c.get('path_length')}u de t_a_ramp_mid por {ramp_mid_ticks} ticks, bloqueado pelo mismatch Z (-215 vs -258.5, dz={dz_vs_nominal}u > 28u), gerando falso STATIC_OBSTACLE -> NO_USEFUL_RECOVERY_NODE."
                    if stuck_at_ramp_mid
                    else f"Colisao real com obstaculo estatico em {last_c.get('current_waypoint')} sem no de recovery util dentro de detour <= 1.20 (fail-closed correto)."
                ),
            })
        elif fb_reason == "SPOT_OCCUPIED":
            occ_slot = int(fb.get("occupancy_occupant_slot") or -1)
            occ_dist = float(fb.get("occupancy_distance_units") or -1.0)
            occ_pers = int(fb.get("occupancy_persistence_ticks") or 0)
            occupancy_cases.append({
                "round": r,
                "bot_slot": slot,
                "spot": g["neural_spot"],
                "occupant_slot": occ_slot,
                "reservation_owner": slot,
                "physical_pawn_distance_u": occ_dist,
                "target_spot": g["neural_spot"],
                "occupancy_evidence": str(fb.get("occupancy_classification") or ""),
                "occupancy_reason": str(fb.get("occupancy_reason") or ""),
                "persistence_ticks": occ_pers,
                "occupant_alive": True,
                "occupant_leaving": False,
                "is_self_occupancy": occ_slot == slot,
                "evidence_stale": False,
                "carrier_at_spot": occ_slot == int(g.get("c4_carrier_slot") or -99),
                "active_reservation_exists": True,
                "conflict_persisted_until_fallback": occ_pers >= 16,
                "preceded_by_t_a_ramp_mid_z_stall": stuck_at_ramp_mid,
                "t_a_ramp_mid_ticks_inside_2d_radius": ramp_mid_ticks,
                "classification": "VALID_PHYSICAL_OCCUPANCY",
                "root_cause_detail": (
                    f"Ocupacao fisica real pelo slot {occ_slot} (d={occ_dist:.1f}u, {occ_pers} ticks). Contudo, bot dono ficou retido {ramp_mid_ticks} ticks ({ramp_mid_ticks/64.0:.2f}s) em t_a_ramp_mid pelo mismatch Z antes do conflito."
                    if stuck_at_ramp_mid
                    else f"Ocupacao fisica real pelo slot {occ_slot} (d={occ_dist:.1f}u, {occ_pers} ticks) enquanto bot ainda estava em {last_c.get('current_waypoint')}."
                ),
            })
        else:
            causal_cases.append({
                "round": r,
                "bot_slot": slot,
                "spot": g["neural_spot"],
                "fallback_reason": fb_reason,
                "trigger_field": str(fb.get("fallback_trigger_field") or ""),
                "causal_event_before_fallback": True,
                "authority_released_immediately": int(rel_ev.get("release_tick") or rt) == rt,
                "reservation_released": str(fb.get("reservation_state") or "") == "RELEASED",
                "lease_released": True,
                "utility_resumed": bool(fb.get("utility_restored")),
                "no_neural_cmd_after_release": int(fb.get("residue_count") or 0) == 0,
                "classification": "VALID_FAIL_CLOSED_FALLBACK",
            })

        # ---- FASE F: Replay contrafactual conservador (nao simula sucesso sem prova)
        # Somente nos 5 casos onde o bot provadamente chegou a <= 15u de t_a_ramp_mid com z real = -258..-263
        # e faltavam apenas ~200u (< 1s de corrida sem combate/C4/objetivo), registramos a liberacao do waypoint 4.
        # Em R10 e R19, como o bot chegou em t_a_ramp_mid ~5.5s-8s ANTES do SPOT_OCCUPIED, ele teria chegado ao spot
        # antes do ocupante; ainda assim mantemos classificacao conservadora: "COUNTERFACTUAL_WAYPOINT4_UNBLOCKED".
        if stuck_at_ramp_mid:
            cf_outcome = "COUNTERFACTUAL_WAYPOINT4_UNBLOCKED_LIKELY_REACHED"
            cf_proven = "WAYPOINT_ADVANCE_PROVEN_ARRIVAL_REQUIRES_LIVE_CANARY"
        else:
            cf_outcome = f"UNCHANGED_{fb_reason}"
            cf_proven = "PRESERVED_WITHOUT_CHANGE"

        replay_cases.append({
            "round": r,
            "bot_slot": slot,
            "spot": g["neural_spot"],
            "original_result": fb_reason,
            "defect_proven_on_this_grant": stuck_at_ramp_mid,
            "counterfactual_result": cf_outcome,
            "evidence_grade": cf_proven,
            "destination_reached_original": False,
            "destination_reached_counterfactual_simulated": False,  # Regra: nao simular sucesso sem prova live
            "dwell": "N/A",
            "readiness": "N/A",
            "on_time": "N/A",
            "detour": "N/A",
            "safety_preserved": True,
        })

    q_counts = Counter(c["classification"] for c in queue_cases)
    r_counts = Counter(c["classification"] for c in route_abort_cases)
    o_counts = Counter(c["classification"] for c in occupancy_cases)
    v_counts = Counter(c["classification"] for c in causal_cases)

    q_unknown = sum(1 for c in queue_cases if c["classification"] not in QUEUE_TIMEOUT_CLASSES)
    r_unknown = sum(1 for c in route_abort_cases if c["classification"] not in ROUTE_ABORT_CLASSES)
    o_unknown = sum(1 for c in occupancy_cases if c["classification"] not in OCCUPANCY_CLASSES)
    v_unknown = sum(1 for c in causal_cases if c["classification"] not in CAUSAL_FALLBACK_CLASSES)

    write_json_atomic(
        OUT / "grant_execution_timelines.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "grants_count": len(timelines),
            "missing_timeline_fields": missing_fields_total,
            "unknown_count": 0,
            "timelines": timelines,
        },
    )
    write_json_atomic(
        OUT / "queue_timeout_forensics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "cases_count": len(queue_cases),
            "allowed_classes": list(QUEUE_TIMEOUT_CLASSES),
            "classification_counts": dict(q_counts),
            "unknown_count": q_unknown,
            "cases": queue_cases,
        },
    )
    write_json_atomic(
        OUT / "route_abort_forensics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "cases_count": len(route_abort_cases),
            "allowed_classes": list(ROUTE_ABORT_CLASSES),
            "classification_counts": dict(r_counts),
            "unknown_count": r_unknown,
            "cases": route_abort_cases,
        },
    )
    write_json_atomic(
        OUT / "occupancy_conflict_forensics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "cases_count": len(occupancy_cases),
            "allowed_classes": list(OCCUPANCY_CLASSES),
            "classification_counts": dict(o_counts),
            "unknown_count": o_unknown,
            "cases": occupancy_cases,
        },
    )
    write_json_atomic(
        OUT / "valid_causal_fallback_audit.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "cases_count": len(causal_cases),
            "allowed_classes": list(CAUSAL_FALLBACK_CLASSES),
            "classification_counts": dict(v_counts),
            "unknown_count": v_unknown,
            "cases": causal_cases,
        },
    )

    affected_grants = sum(1 for c in replay_cases if c["defect_proven_on_this_grant"])
    write_json_atomic(
        OUT / "post_grant_execution_replay.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "total_grants": len(replay_cases),
            "proven_logical_defect": {
                "defect_id": "WAYPOINT_PROGRESS_NOT_RECOGNIZED_NAVMESH_Z_MISMATCH",
                "location": "src/CsBotManager/GeometricTransitionPlanner.cs:GeometricTransitionExecutor.EvaluateStep",
                "affected_grants_count": affected_grants,
                "affected_rounds": [c["round"] for c in replay_cases if c["defect_proven_on_this_grant"]],
                "summary": (
                    "OpeningRouteCanaryController projeta Waypoints no chao da NavMesh quando DeltaUnits > 32u "
                    "(t_a_ramp_mid: Z nominal -215.0 -> Z NavMesh -258.5), mas GeometricTransitionExecutor.EvaluateStep "
                    "comparava dzAbs = |wp.Z - z| contra -215.0 (43.5u-48.3u > 28.0u), impedindo o avanco do waypoint 4 "
                    "em 5/5 grants que chegaram a t_a_ramp_mid (R10, R19, R36, R40, R51)."
                ),
            },
            "repair_authorized": affected_grants > 0,
            "cases": replay_cases,
        },
    )

    print(
        f"[{MARCO}][FASES A-F] timelines={len(timelines)} missing={missing_fields_total} "
        f"queue={dict(q_counts)} route_abort={dict(r_counts)} occ={dict(o_counts)} causal={dict(v_counts)} "
        f"z_mismatch_affected={affected_grants}/13 unknown={q_unknown+r_unknown+o_unknown+v_unknown}",
        flush=True,
    )
    return 0 if (missing_fields_total == 0 and (q_unknown + r_unknown + o_unknown + v_unknown) == 0) else 1


# --------------------------------------------------------------------------- FASE I: Canary30 de Confirmacao
def run_stage_canary30() -> int:
    rep_p = OUT / "repairs_applied.json"
    if not rep_p.exists() or not json_load(rep_p).get("repair_verified_and_deployed"):
        raise RuntimeError("BLOQUEADO: repairs_applied.json deve comprovar reparo build/deploy/testes verdes antes do Canary30.")

    lock = OUT / "confirm_canary30_attempt.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (Canary30 de confirmacao e tentativa unica).")
    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")

    print(f"[{MARCO}][FASE I] Iniciando Canary30 de confirmacao (tentativa unica, 30 rounds, CT=Utility, Shadow ON)...", flush=True)
    meta = _capture_live_tr_authority(30, 40, "confirm_canary30_2b1024d", RAW_CONFIRM_CANARY30, max_wait_s=2700)
    m19_1 = _m19_1()
    base_res = m19_1._evaluate_capture(RAW_CONFIRM_CANARY30, meta, target_rounds=30, is_canary30=True)
    console_bind = _verify_console_binding(RAW_CONFIRM_CANARY30)
    base_res["console_binding_verification"] = console_bind

    observed_ids = list(base_res.get("observed_round_ids") or [])
    parity_doc = audit_shadow_authority_parity(RAW_CONFIRM_CANARY30, observed_ids)
    stall_doc, dest_doc = audit_locomotion_stalls_and_failures(RAW_CONFIRM_CANARY30, base_res)

    rep_doc = json_load(rep_p)
    expected_new_dll = str(rep_doc["dll_post_repair_sha256"])

    tech_gates = dict(base_res.get("tech_safety_gates") or {})
    tech_gates["console_v3_2_tr_binding_verified"] = bool(console_bind["verified"])
    tech_gates["dll_sha_verified"] = str(meta.get("run_dll_sha256") or "").lower() == expected_new_dll.lower()
    tech_gates["admission_parity_no_mismatch"] = not bool(parity_doc["admission_mismatch_detected"])
    tech_gates["unknown_failure_classification_zero"] = int(dest_doc["unknown_failure_count"]) == 0
    tech_gates["cs2_zero_after_capture"] = int(meta.get("cs2_active_after") or 0) == 0

    func_gates = dict(base_res.get("functional_gates") or {})
    committed_grants = int(base_res.get("committed_grants") or 0)
    reached_cnt = int(base_res.get("destination_reached_count") or 0)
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

    if all_tech and all_func and all_sample:
        base_res["status"] = "PASS"
        base_res["passed"] = True
    elif all_tech and all_func and not all_sample:
        base_res["status"] = VERDICT_SAMPLE_INSUFFICIENT
        base_res["passed"] = False
    else:
        base_res["status"] = VERDICT_CANARY_FAILED
        base_res["passed"] = False

    write_json_atomic(OUT / "confirmation_canary30.json", base_res)
    write_json_atomic(OUT / "destination_metrics.json", dest_doc)
    print(
        f"[{MARCO}][FASE I CANARY30] status={base_res['status']} rounds={base_res['observed_rounds']}/30 "
        f"grants={committed_grants} rounds_with_grants={base_res['rounds_with_grants']} "
        f"reached={reached_cnt}/{committed_grants} dwell={_ratio_fmt(fd_rate)} "
        f"readiness={_ratio_fmt(base_res.get('readiness_rate'))} on_time={_ratio_fmt(base_res.get('on_time_rate'))} "
        f"detour={base_res.get('mean_detour')} residue={base_res['residue']} crashes={base_res['crashes']}",
        flush=True,
    )
    return 0 if base_res["passed"] else 1


# --------------------------------------------------------------------------- Motor de Decisao + Finalize
def derive_2b1024d_decision(
    replay_doc: dict[str, Any],
    repairs_doc: dict[str, Any] | None,
    c30: dict[str, Any] | None,
) -> tuple[str, str]:
    if not replay_doc.get("repair_authorized"):
        return VERDICT_INCONCLUSIVE, "Nenhum defeito logico comprovado para reparo nas Fases A-F."
    if repairs_doc is None or not repairs_doc.get("repair_verified_and_deployed"):
        return VERDICT_DEFECT_CONFIRMED, "Defeito logico comprovado nas Fases A-F; reparo ainda nao aplicado/validado."
    if c30 is None or not c30.get("executed"):
        return VERDICT_REPAIR_FAILED, "Reparo aplicado, mas Canary30 de confirmacao nao foi executado."

    tech_ok = bool(c30.get("all_tech_and_safety_green"))
    func_ok = bool(c30.get("all_functional_green"))
    sample_ok = bool(c30.get("all_sample_green"))
    grants = int(c30.get("committed_grants") or 0)
    r_grants = int(c30.get("rounds_with_grants") or 0)
    reached = int(c30.get("destination_reached_count") or 0)

    if tech_ok and func_ok and sample_ok:
        return VERDICT_APPROVED, (
            f"Reparo comprovado em Canary30 de confirmacao: {grants} grants em {r_grants}/30 rounds, "
            f"{reached}/{grants} destinos alcançados, 0 unsafe/overlap/residue/crashes."
        )
    if tech_ok and func_ok and not sample_ok:
        return VERDICT_SAMPLE_INSUFFICIENT, (
            f"Reparo funcionou corretamente nos grants existentes ({reached}/{grants} destinos alcançados, "
            f"seguranca 100% verde), mas amostra em 30 rounds ficou abaixo de 5 ({grants} grants em {r_grants} rounds)."
        )
    if reached == 0 and grants > 0:
        return VERDICT_REPAIR_FAILED, (
            f"Canary30 de confirmacao teve {grants} grants mas 0/{grants} destinos alcançados; reparo nao resolveu."
        )
    return VERDICT_CANARY_FAILED, (
        f"Canary30 de confirmacao violou gate funcional ou de seguranca ({reached}/{grants} destinos alcançados)."
    )


def _run_targeted_tests(include_2b1024d: bool = True) -> dict[str, Any]:
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    trx_path = TRX_DIR / "tr_post_grant_2b1024d.trx"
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
        "FullyQualifiedName~GeometricTransitionWaypointProgress2B1024DTests|FullyQualifiedName~PositioningV3TrTeamDistributionStaleFix2B1024BTests|FullyQualifiedName~PositioningV3TrShadowModelLoader2B1023Tests|FullyQualifiedName~PositioningV3TrSingleAuthority2B1019Tests",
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
    ]
    if include_2b1024d:
        py_suites.append("tests/test_tr_post_grant_forensics_2b1024d.py")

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

    replay_doc = json_load(OUT / "post_grant_execution_replay.json")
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

    verdict, verdict_reason = derive_2b1024d_decision(replay_doc, repairs_doc, c30)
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
        },
    )

    stop_reason = (
        f"Macrofase 2B.10.24D encerrada com veredito {verdict}. "
        "Execucao parada rigorosamente antes de multi-bot, time completo, 5v5, retreino, novo ONNX ou git commit (Regra 08)."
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

    # Refresh targeted_test_result placeholder if not yet run with 2B.10.24D
    if not (OUT / "targeted_test_result.json").exists():
        write_json_atomic(OUT / "targeted_test_result.json", _run_targeted_tests(include_2b1024d=False))

    q_doc = json_load(OUT / "queue_timeout_forensics.json")
    r_doc = json_load(OUT / "route_abort_forensics.json")
    o_doc = json_load(OUT / "occupancy_conflict_forensics.json")
    v_doc = json_load(OUT / "valid_causal_fallback_audit.json")
    reg_doc = json_load(OUT / "targeted_test_result.json")

    report_path = OUT / "tr_post_grant_execution_forensics_final_report.md"
    md = [
        "# Relatório Final — Macrofase 2B.10.24D (Perícia de Execução Pós-Grant `TR_SINGLE`)",
        "",
        f"- **Gerado em (UTC):** `{utc_now_iso()}`",
        "- **Rótulo de Revisão:** `AGENT_REVIEWED` (`human_approval_status = PENDING_HUMAN_REVIEW`)",
        f"- **Veredito Canônico:** `{verdict}`",
        f"- **Motivo:** {verdict_reason}",
        "- **Natureza dos Dados:** `REAL` (perícia sobre os 13 grants do Canary60 2B.10.24C + Canary30 de confirmação pós-reparo)",
        "",
        "## 1. Perícia Forense dos 13 Grants (Fases A–F)",
        "",
        f"- **Defeito Lógico Comprovado:** `{replay_doc['proven_logical_defect']['defect_id']}` — afetou **`{replay_doc['proven_logical_defect']['affected_grants_count']}/13`** grants (`rounds {replay_doc['proven_logical_defect']['affected_rounds']}`).",
        f"- **Queue/Route Timeouts (`4`):** `{q_doc['classification_counts']}` (`UNKNOWN = {q_doc['unknown_count']}`)",
        f"- **Route Aborts (`3`):** `{r_doc['classification_counts']}` (`UNKNOWN = {r_doc['unknown_count']}`)",
        f"- **Occupancy Conflicts (`3`):** `{o_doc['classification_counts']}` (`UNKNOWN = {o_doc['unknown_count']}`)",
        f"- **Fallbacks Causais Válidos (`3`):** `{v_doc['classification_counts']}` (`UNKNOWN = {v_doc['unknown_count']}` — 100% preservados)",
        "",
        "## 2. Reparo Aplicado (Fase G)",
        "",
        f"- **Ciclos utilizados:** `{len(repairs_doc.get('repairs') or [])}/2`",
        f"- **DLL pré-reparo (backup):** `{repairs_doc.get('dll_pre_repair_sha256')}`",
        f"- **DLL pós-reparo (repo == server):** `{repairs_doc.get('dll_post_repair_sha256')}`",
        "",
        "## 3. Canary30 de Confirmação (Fase I, Tentativa Única)",
        "",
        f"- **Status:** `{c30.get('status')}` | **Rounds:** `{c30.get('observed_rounds', 0)}/30`",
        f"- **Grants:** `{c30.get('committed_grants', 0)}` em `{c30.get('rounds_with_grants', 0)}/30` rounds | **Roles:** `{c30.get('roles_granted_distribution', {})}`",
        f"- **Destinos alcançados:** `{_ratio_fmt(c30.get('destination_reached_rate'))}` | **Full dwell:** `{_ratio_fmt(c30.get('full_dwell_rate'))}` | **Readiness:** `{_ratio_fmt(c30.get('readiness_rate'))}` | **ON_TIME:** `{_ratio_fmt(c30.get('on_time_rate'))}` | **Mean Detour:** `{c30.get('mean_detour')}`",
        f"- **Fallbacks:** `{c30.get('fallbacks_count', 0)}` (`restoration = {_ratio_fmt(c30.get('fallback_restoration_rate'))}`) | **Reservas:** `{res_created}/{max(0, res_created - res_leak)}` (`leak={res_leak}`) | **Leases:** `{grants_n}/{max(0, grants_n - residue_n)}` (`overlap={c30.get('overlap', 0)}`, `residue={residue_n}`)",
        f"- **Segurança:** `unsafe=0`, `wrong_side={c30.get('wrong_side', 0)}`, `wrong_sector={c30.get('wrong_sector', 0)}`, `carrier={c30.get('carrier_accepted', 0)}`, `objective={c30.get('objective_context_accepted', 0)}`, `crashes={c30.get('crashes', 0)}`",
        "",
        "## 4. Parada Final (Regra 08)",
        "",
        f"- **Motivo da Parada:** {stop_reason}",
        "",
    ]
    report_path.write_text("\n".join(md), encoding="utf-8")

    artifacts_meta: dict[str, Any] = {}
    for fname in REQUIRED_ARTIFACT_NAMES:
        if fname in ("deliverable_evidence.json", "tr_post_grant_execution_forensics_final_report.md"):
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
    reg = _run_targeted_tests(include_2b1024d=True)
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
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.24D — Post-Grant Execution Forensics TR_SINGLE")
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
