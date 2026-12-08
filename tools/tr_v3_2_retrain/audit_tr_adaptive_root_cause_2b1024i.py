"""Macrofase 2B.10.24I — Fase D: Pericia Causal Condicional (somente no Caso C)."""

from __future__ import annotations

import json
import pathlib
from typing import Any

from tools.tr_v3_1_retrain import REPO_ROOT, json_load, sha256_file, write_json_atomic
from tools.tr_v3_2_dataset import utc_now_iso
from tools.tr_v3_2_retrain.audit_tr_occupancy_2b1024h import audit_case
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import _read_jsonl

MARCO = "2B.10.24I"
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_single_adaptive_validation_2b1024i_v1"
)
RAW_INITIAL = OUT_DIR / "raw_initial"
MAP_PROFILE = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"

ALLOWED_TAXONOMY = frozenset({
    "VALID_PERSISTENT_OCCUPANCY",
    "TRANSIENT_OCCUPANCY_REGRESSION",
    "ROUTE_CERTIFICATION_DEFECT",
    "ROUTE_EXECUTION_DEFECT",
    "PROGRESS_MEASUREMENT_DEFECT",
    "RECOVERY_DEFECT",
    "QUEUE_DEFECT",
    "LOCOMOTION_STALL",
    "LEASE_DEFECT",
    "RESERVATION_DEFECT",
    "UNKNOWN",
})


def reconstruct_grant_forensics(
    round_id: int,
    slot: int,
    auth_rows: list[dict[str, Any]],
    shadow_rows: list[dict[str, Any]],
    tel_rows: list[dict[str, Any]],
    tick_rows: list[dict[str, Any]],
    spots_by_id: dict[str, tuple[float, float, float]],
) -> dict[str, Any]:
    r_auth = [r for r in auth_rows if int(r.get("runtime_round_instance_id") or 0) == round_id and int(r.get("bot_slot") or -1) == slot]
    g_ev = next((r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"), {})
    fb_ev = next((r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_FALLBACK"), {})
    rel_ev = next((r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_RELEASED"), {})
    score_r = int(g_ev.get("score_round_id") or 0)

    spot = str(g_ev.get("neural_spot") or "")
    fb_reason = str(fb_ev.get("fallback_reason") or "UNKNOWN")

    bot_shadow = sorted(
        [r for r in shadow_rows if int(r.get("runtime_round_instance_id") or 0) == round_id and int(r.get("slot") or -1) == slot],
        key=lambda x: int(x.get("tick") or 0),
    )
    r_tel = sorted([t for t in tel_rows if int(t.get("round") or 0) == score_r], key=lambda x: int(x.get("dispatch_tick") or 0))
    r_ticks = sorted([t for t in tick_rows if int(t.get("round_id") or 0) == round_id], key=lambda x: int(x.get("tick") or 0))

    rel_tk = int(rel_ev.get("release_tick") or -1)
    residual = [t for t in r_ticks if rel_tk >= 0 and int(t.get("tick") or 0) > rel_tk]

    positions = [
        [int(r.get("tick") or 0), round(float(r.get("pos_x") or 0.0), 2), round(float(r.get("pos_y") or 0.0), 2), round(float(r.get("pos_z") or 0.0), 2)]
        for r in bot_shadow
    ]
    nav_areas = [int(t.get("current_nav_area") or t.get("nav_area") or -1) for t in r_tel if (t.get("current_nav_area") or t.get("nav_area"))]

    occ_audit = None
    root_class = "UNKNOWN"
    component = "UNKNOWN"
    if fb_reason == "SPOT_OCCUPIED":
        s_xyz = spots_by_id.get(spot)
        if s_xyz is not None:
            occ_audit = audit_case(round_id, s_xyz, auth_rows, shadow_rows, tel_rows, tick_rows)
            oc = occ_audit["forensic_classification"]
            if oc == "VALID_PERSISTENT_OCCUPANCY":
                root_class = "VALID_PERSISTENT_OCCUPANCY"
                component = "PositioningV3TrSingleAuthorityCoordinator"
            elif oc in ("TRANSIENT_CROSSING", "OCCUPANT_LEAVING", "SELF_OCCUPANCY", "STALE_OCCUPANCY"):
                root_class = "TRANSIENT_OCCUPANCY_REGRESSION"
                component = "PositioningV3RuntimeOccupancySnapshot_And_Coordinator"
            elif oc in ("DUPLICATE_TARGET_CONFLICT", "RESERVATION_ALREADY_RELEASED"):
                root_class = "RESERVATION_DEFECT"
                component = "SpotReservationRegistry"
    elif fb_reason in ("NEURAL_LOCAL_RECOVERY_EXHAUSTED", "RECOVERY_EXHAUSTED"):
        root_class = "RECOVERY_DEFECT"
        component = "LocomotionRecoveryController"
    elif fb_reason == "ROUTE_TIMEOUT":
        root_class = "ROUTE_EXECUTION_DEFECT"
        component = "OpeningRouteExecutor_TrSingle"
    elif fb_reason in ("ROUTE_OR_ENTRY_INVALIDATED", "PORTAL_INCONSISTENT", "ROUTE_ABORT"):
        root_class = "ROUTE_CERTIFICATION_DEFECT"
        component = "RouteCertificationAndRebindGuard"
    elif fb_reason == "QUEUE_TIMEOUT":
        root_class = "QUEUE_DEFECT"
        component = "TrAuthorityBatchQueue"
    elif fb_reason == "LOCOMOTION_STALL":
        root_class = "LOCOMOTION_STALL"
        component = "LocomotionDriver"

    assert root_class in ALLOWED_TAXONOMY

    return {
        "round": round_id,
        "score_round_id": score_r,
        "grant_id": g_ev.get("transaction_id"),
        "slot": slot,
        "role": g_ev.get("projected_role"),
        "spot": spot,
        "rota": g_ev.get("route_id"),
        "route_hash": g_ev.get("route_hash"),
        "waypoints_count": len(r_tel),
        "nav_areas": nav_areas,
        "positions_sample": positions[:10],
        "velocity_at_target": fb_ev.get("speed_at_target"),
        "physical_progress": fb_ev.get("total_physical_movement"),
        "navmesh_progress": {
            "initial_nav_distance": g_ev.get("initial_nav_distance"),
            "remaining_nav_distance": fb_ev.get("remaining_nav_distance"),
        },
        "controller": "TR_SINGLE",
        "lease": {
            "lease_id": g_ev.get("lease_id"),
            "released_tick": rel_ev.get("release_tick"),
        },
        "reserva": {
            "reservation_id": g_ev.get("reservation_id"),
            "reservation_state": rel_ev.get("reservation_state"),
        },
        "occupancy": {
            "classification": fb_ev.get("occupancy_classification"),
            "reason": fb_ev.get("occupancy_reason"),
            "persistence_ticks": fb_ev.get("occupancy_persistence_ticks"),
            "distance_units": fb_ev.get("occupancy_distance_units"),
            "occupant_slot": fb_ev.get("occupancy_occupant_slot"),
            "forensic_audit": occ_audit,
        },
        "objective": {
            "target_bombsite": g_ev.get("target_bombsite"),
            "objective_passed": g_ev.get("objective_passed"),
        },
        "C4": {
            "bomb_revision": g_ev.get("bomb_revision"),
            "c4_carrier_slot": g_ev.get("c4_carrier_slot"),
            "plant_intent": fb_ev.get("plant_intent"),
        },
        "contato": fb_reason == "CONTACT_INTERRUPTION",
        "dano": fb_reason == "DAMAGE_INTERRUPTION",
        "recovery": [t.get("recovery_state") or t.get("block_cause") for t in r_tel if t.get("block_cause") or t.get("recovery_state")][:15],
        "fallback": {
            "reason": fb_reason,
            "trigger_field": fb_ev.get("fallback_trigger_field"),
            "fallback_tick": fb_ev.get("grant_tick"),
        },
        "releases": {
            "release_tick": rel_ev.get("release_tick"),
            "residual_ticks": len(residual),
        },
        "utility_resume": bool(fb_ev.get("utility_restored") and rel_ev.get("utility_restored")),
        "root_cause_classification": root_class,
        "responsible_component": component,
    }


def main() -> int:
    phase_c = json_load(OUT_DIR / "phase_c_decision.json")
    if phase_c.get("decision_case") != "CASO_C_REPEATABLE_DEFECT":
        raise RuntimeError(f"Fase D so executa no Caso C! Caso atual: {phase_c.get('decision_case')}")

    summary = json_load(OUT_DIR / "initial_capture_summary.json")
    auth_rows = _read_jsonl(RAW_INITIAL / "positioning_v3_tr_single_authority.jsonl")
    shadow_rows = _read_jsonl(RAW_INITIAL / "positioning_v3_tr_shadow_telemetry.jsonl")
    tel_rows = _read_jsonl(RAW_INITIAL / "opening_canary_telemetry.jsonl")
    tick_rows = _read_jsonl(RAW_INITIAL / "canary_authority_ticks.jsonl")
    spots_by_id = {
        str(s["id"]): (float(s["x"]), float(s["y"]), float(s["z"]))
        for s in json_load(MAP_PROFILE).get("spots", [])
    }

    reconstructions = []
    for rep in summary.get("repeatable_defects") or []:
        for rid in rep.get("rounds") or []:
            g = next(e for e in auth_rows if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED" and int(e.get("runtime_round_instance_id") or 0) == int(rid))
            slot = int(g.get("bot_slot") or -1)
            reconstructions.append(reconstruct_grant_forensics(int(rid), slot, auth_rows, shadow_rows, tel_rows, tick_rows, spots_by_id))

    unknown_count = sum(1 for r in reconstructions if r["root_cause_classification"] == "UNKNOWN")
    classes = sorted({r["root_cause_classification"] for r in reconstructions})
    doc = {
        "schema_version": "phase_d_root_cause_forensics_2b1024i_v1",
        "macrophase": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "occurrences_audited": len(reconstructions),
        "unknown_count": unknown_count,
        "root_cause_classes": classes,
        "ready_for_phase_e_repro": (len(reconstructions) >= 2 and unknown_count == 0),
        "cases": reconstructions,
    }
    p = OUT_DIR / "phase_d_root_cause_forensics.json"
    write_json_atomic(p, doc)
    print(
        f"[{MARCO}][FASE D] cases={len(reconstructions)} unknown={unknown_count} classes={classes}",
        flush=True,
    )
    return 0 if doc["ready_for_phase_e_repro"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
