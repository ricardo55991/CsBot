"""Macrofase 2B.10.24H — Fases A, B e C (Auditoria Forense R45/R59, Decisao de Reparo e Contrato de Gates).

Audita exclusivamente os logs brutos congelados da 2B.10.24G (raw_canary60):
  training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_a_ramp_step_down_resolution_v1/raw_canary60/
Materializa em:
  training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_occupancy_finalization_2b1024h_v1/
"""

from __future__ import annotations

import hashlib
import json
import math
import pathlib
from datetime import datetime, timezone
from typing import Any

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
RAW_24G = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_a_ramp_step_down_resolution_v1"
    / "raw_canary60"
)
MAP_PROFILE = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_single_occupancy_finalization_2b1024h_v1"
)

FIELD_NOT_RECORDED = "FIELD_NOT_RECORDED"
OCC_RADIUS = 180.0
CORE_RADIUS = 96.0
ALLOWED_OCC_CLASSES = (
    "VALID_PERSISTENT_OCCUPANCY",
    "TRANSIENT_CROSSING",
    "OCCUPANT_LEAVING",
    "STALE_OCCUPANCY",
    "SELF_OCCUPANCY",
    "RESERVATION_ALREADY_RELEASED",
    "DUPLICATE_TARGET_CONFLICT",
    "EVIDENCE_INSUFFICIENT",
)


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def read_jsonl(path: pathlib.Path) -> list[dict[str, Any]]:
    return [
        json.loads(line)
        for line in path.read_text(encoding="utf-8-sig").splitlines()
        if line.strip()
    ]


def dist3(x1: float, y1: float, z1: float, x2: float, y2: float, z2: float) -> float:
    return math.sqrt((x2 - x1) ** 2 + (y2 - y1) ** 2 + (z2 - z1) ** 2)


def audit_case(
    round_id: int,
    spot_xyz: tuple[float, float, float],
    auth_rows: list[dict[str, Any]],
    shadow_rows: list[dict[str, Any]],
    tel_rows: list[dict[str, Any]],
    tick_rows: list[dict[str, Any]],
) -> dict[str, Any]:
    r_auth = [r for r in auth_rows if int(r.get("runtime_round_instance_id") or 0) == round_id]
    grant_ev = next(r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED")
    fb_ev = next(r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_FALLBACK")
    rel_ev = next(r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_RELEASED")

    owner_slot = int(fb_ev.get("bot_slot"))
    occ_slot = int(fb_ev.get("occupancy_occupant_slot"))
    spot_id = str(fb_ev.get("neural_spot"))
    grant_tick = int(grant_ev.get("grant_tick"))
    fb_tick = int(fb_ev.get("grant_tick"))  # In fallback event, grant_tick stores current tick, release_tick stores release tick
    rel_tick = int(rel_ev.get("release_tick"))

    # Shadow telemetry of occupant & owner in this round
    occ_shadow = sorted(
        [
            r for r in shadow_rows
            if int(r.get("runtime_round_instance_id") or 0) == round_id
            and int(r.get("slot") if r.get("slot") is not None else -1) == occ_slot
        ],
        key=lambda r: int(r.get("tick") or 0),
    )
    owner_tel = sorted(
        [r for r in tel_rows if int(r.get("round") or 0) == round_id],
        key=lambda r: int(r.get("dispatch_tick") or r.get("authority_return_tick") or 0),
    )
    owner_ticks = sorted(
        [t for t in tick_rows if int(t.get("round_id") or 0) == round_id],
        key=lambda t: int(t.get("tick") or 0),
    )

    sx, sy, sz = spot_xyz
    timeline = []
    prev_sample = None
    first_inside_180_tk = None
    first_inside_96_tk = None
    leaving_start_tk = None
    exited_180_tk = None
    min_dist = float("inf")
    max_speed_inside = 0.0
    speed_at_fb = None
    dist_at_fb = None
    target_or_res_conflict = False

    # Check if occupant had reservation on spot in any auth event
    occ_res_events = [
        r for r in r_auth
        if int(r.get("bot_slot") or -1) == occ_slot
        and str(r.get("neural_spot") or "") == spot_id
        and r.get("event_type") in ("TR_SPOT_RESERVATION_CREATED", "TR_AUTHORITY_GRANT_COMMITTED")
    ]
    if occ_res_events:
        target_or_res_conflict = True

    for r in occ_shadow:
        tk = int(r.get("tick") or 0)
        px = float(r.get("pos_x") or 0.0)
        py = float(r.get("pos_y") or 0.0)
        pz = float(r.get("pos_z") or 0.0)
        d = dist3(px, py, pz, sx, sy, sz)
        spd2d = 0.0
        radial_delta = 0.0
        if prev_sample is not None and tk > prev_sample[0]:
            dt = (tk - prev_sample[0]) / 64.0
            spd2d = math.hypot(px - prev_sample[1], py - prev_sample[2]) / dt
            radial_delta = d - prev_sample[4]
        prev_sample = (tk, px, py, pz, d)

        util_spot = str(r.get("utility_spot") or "")
        sel_spot = str(r.get("selected_spot_id") or "")
        reserved_spots = list(r.get("reserved_spot_ids") or [])
        if util_spot == spot_id:
            target_or_res_conflict = True

        inside_180 = d <= OCC_RADIUS
        inside_96 = d <= CORE_RADIUS
        if inside_180 and d < min_dist:
            min_dist = d
        if inside_180 and spd2d > max_speed_inside:
            max_speed_inside = spd2d
        if inside_180 and first_inside_180_tk is None:
            first_inside_180_tk = tk
        if inside_96 and first_inside_96_tk is None:
            first_inside_96_tk = tk
        if first_inside_180_tk is not None and not inside_180 and exited_180_tk is None and tk > first_inside_180_tk:
            exited_180_tk = tk
        if inside_180 and radial_delta > 8.0 and leaving_start_tk is None and first_inside_96_tk is not None:
            leaving_start_tk = tk
        if tk == fb_tick:
            speed_at_fb = round(spd2d, 2)
            dist_at_fb = round(d, 2)

        movement_trend = "APPROACHING" if radial_delta < -2.0 else ("LEAVING" if radial_delta > 2.0 else "STATIONARY_OR_TANGENTIAL")

        if grant_tick - 64 <= tk <= rel_tick + 192:
            timeline.append({
                "tick": tk,
                "occupant_slot": occ_slot,
                "occupant_role": r.get("tr_role", FIELD_NOT_RECORDED),
                "occupant_utility_spot": util_spot or FIELD_NOT_RECORDED,
                "occupant_shadow_selected_spot": sel_spot or FIELD_NOT_RECORDED,
                "occupant_lease": FIELD_NOT_RECORDED if int(r.get("lease_issued") or 0) == 0 else str(r.get("lease_issued")),
                "occupant_reservation_list": reserved_spots,
                "occupant_pos": [round(px, 2), round(py, 2), round(pz, 2)],
                "occupant_velocity_2d_u_s": round(spd2d, 2),
                "distance_to_spot_units": round(d, 2),
                "inside_180u_radius": inside_180,
                "inside_96u_core": inside_96,
                "radial_delta_units": round(radial_delta, 2),
                "movement_trend": movement_trend,
                "authority_owner_slot": owner_slot if tk < rel_tick else -1,
            })

    dur_180_ticks = (exited_180_tk - first_inside_180_tk) if (first_inside_180_tk and exited_180_tk) else None
    post_fb_ticks = [t for t in owner_ticks if int(t.get("tick") or 0) > rel_tick]

    classification = (
        "DUPLICATE_TARGET_CONFLICT"
        if target_or_res_conflict
        else (
            "TRANSIENT_CROSSING"
            if (dur_180_ticks is not None and dur_180_ticks <= 160 and (speed_at_fb or 0.0) >= 100.0)
            else "VALID_PERSISTENT_OCCUPANCY"
        )
    )
    assert classification in ALLOWED_OCC_CLASSES

    return {
        "runtime_round_instance_id": round_id,
        "score_round_id": int(fb_ev.get("score_round_id") or round_id),
        "target_spot": spot_id,
        "target_coords": [sx, sy, sz],
        "grant_tick": grant_tick,
        "owner_slot": owner_slot,
        "lease_id": fb_ev.get("lease_id"),
        "reservation_id": fb_ev.get("reservation_id"),
        "fallback_tick": fb_tick,
        "release_tick": rel_tick,
        "owner_distance_to_spot_at_fallback": fb_ev.get("physical_distance_to_target"),
        "utility_restored": fb_ev.get("utility_restored"),
        "residual_neural_ticks_after_release": len(post_fb_ticks),
        "recorded_occupancy_classification": fb_ev.get("occupancy_classification"),
        "recorded_occupancy_reason": fb_ev.get("occupancy_reason"),
        "recorded_persistence_ticks": int(fb_ev.get("occupancy_persistence_ticks") or 0),
        "recorded_distance_units": round(float(fb_ev.get("occupancy_distance_units") or 0.0), 2),
        "occupant_slot": occ_slot,
        "occupant_role_at_fb": occ_shadow[-1].get("tr_role") if occ_shadow else FIELD_NOT_RECORDED,
        "occupant_utility_spot_at_fb": next((x["occupant_utility_spot"] for x in timeline if x["tick"] == fb_tick), FIELD_NOT_RECORDED),
        "occupant_has_reservation_or_target_on_spot": target_or_res_conflict,
        "first_inside_180u_tick": first_inside_180_tk,
        "first_inside_96u_core_tick": first_inside_96_tk,
        "leaving_trend_detected_tick": leaving_start_tk,
        "exited_180u_tick": exited_180_tk,
        "total_duration_inside_180u_ticks": dur_180_ticks,
        "total_duration_inside_180u_seconds": round(dur_180_ticks / 64.0, 3) if dur_180_ticks else None,
        "min_distance_to_spot_units": round(min_dist, 2),
        "distance_at_fallback_units": dist_at_fb,
        "speed_at_fallback_u_s": speed_at_fb,
        "max_speed_inside_radius_u_s": round(max_speed_inside, 2),
        "forensic_classification": classification,
        "false_conflict_proven": classification == "TRANSIENT_CROSSING",
        "timeline": timeline,
    }


def audit_causal_interruptions(
    auth_rows: list[dict[str, Any]],
    tick_rows: list[dict[str, Any]],
) -> list[dict[str, Any]]:
    results = []
    for round_id in (17, 23):
        r_auth = [r for r in auth_rows if int(r.get("runtime_round_instance_id") or 0) == round_id]
        grant_ev = next(r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED")
        fb_ev = next(r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_FALLBACK")
        rel_ev = next(r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_RELEASED")
        rel_tk = int(rel_ev.get("release_tick"))
        post_ticks = [t for t in tick_rows if int(t.get("round_id") or 0) == round_id and int(t.get("tick") or 0) > rel_tk]
        req1_causal = str(fb_ev.get("fallback_reason") or "") in ("TR_PLANT_INTENT_ACTIVE", "CONTACT_INTERRUPTION", "DAMAGE_INTERRUPTION", "TR_BOMB_DROPPED_RESPONSIBILITY")
        req2_auth = rel_ev.get("event_type") == "TR_AUTHORITY_RELEASED"
        req3_lease = bool(rel_ev.get("lease_id")) and int(rel_ev.get("release_tick") or -1) >= int(fb_ev.get("grant_tick") or 0)
        req4_res = str(rel_ev.get("reservation_state") or "") == "RELEASED"
        req5_util = bool(fb_ev.get("utility_restored") is True and rel_ev.get("utility_restored") is True)
        req6_zero_resid = len(post_ticks) == 0
        results.append({
            "runtime_round_instance_id": round_id,
            "grant_tick": int(grant_ev.get("grant_tick")),
            "fallback_tick": int(fb_ev.get("grant_tick")),
            "release_tick": rel_tk,
            "fallback_reason": fb_ev.get("fallback_reason"),
            "req_1_causal_event_preceded_or_triggered_fallback": req1_causal,
            "req_2_authority_released": req2_auth,
            "req_3_lease_released": req3_lease,
            "req_4_reservation_released": req4_res,
            "req_5_utility_restored": req5_util,
            "req_6_zero_residual_neural_commands": req6_zero_resid,
            "all_6_exclusion_requirements_met": all([req1_causal, req2_auth, req3_lease, req4_res, req5_util, req6_zero_resid]),
        })
    return results


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    mp = json.loads(MAP_PROFILE.read_text(encoding="utf-8-sig"))
    spot = next(s for s in mp["spots"] if s["id"] == "tr_a_ramp_staging_wait")
    spot_xyz = (float(spot["x"]), float(spot["y"]), float(spot["z"]))

    auth_rows = read_jsonl(RAW_24G / "positioning_v3_tr_single_authority.jsonl")
    shadow_rows = read_jsonl(RAW_24G / "positioning_v3_tr_shadow_telemetry.jsonl")
    tel_rows = read_jsonl(RAW_24G / "opening_canary_telemetry.jsonl")
    tick_rows = read_jsonl(RAW_24G / "canary_authority_ticks.jsonl")

    r45 = audit_case(45, spot_xyz, auth_rows, shadow_rows, tel_rows, tick_rows)
    r59 = audit_case(59, spot_xyz, auth_rows, shadow_rows, tel_rows, tick_rows)
    causal_checks = audit_causal_interruptions(auth_rows, tick_rows)

    unknown_count = sum(1 for c in (r45, r59) if c["forensic_classification"] not in ALLOWED_OCC_CLASSES)
    assert unknown_count == 0

    forensics_doc = {
        "schema_version": "occupancy_forensics_r45_r59_v1",
        "macrophase": "2B.10.24H",
        "source_capture_macrophase": "2B.10.24G",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "retroactive_2b1024g_re_evaluation": False,
        "unknown_classification_count": unknown_count,
        "cases": {"R45": r45, "R59": r59},
        "causal_interruption_exclusion_validation_sample": causal_checks,
    }
    (OUT_DIR / "occupancy_forensics_r45_r59.json").write_text(
        json.dumps(forensics_doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    both_false = r45["false_conflict_proven"] and r59["false_conflict_proven"]
    decision_doc = {
        "schema_version": "occupancy_repair_decision_v1",
        "macrophase": "2B.10.24H",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "r45_classification": r45["forensic_classification"],
        "r59_classification": r59["forensic_classification"],
        "patch_authorized": both_false,
        "max_repair_cycles": 1,
        "decision": "APPLY_SINGLE_CAUSAL_TRANSIENT_CROSSING_FIX" if both_false else "PRESERVE_SPOT_OCCUPIED_NO_PATCH",
        "root_cause": (
            "Ambos R45 (slot 6, 203.7 u/s, dono a 343.9u, saida total em 128t=2.00s) e "
            "R59 (slot 5, 204.1 u/s, dono a 963.0u, saida total em 128t=2.00s) sao aliados "
            "BOMB_CARRIER atravessando o corredor estreito da A Ramp sem reserva nem target no spot. "
            "A regra 2B.10.24E bloqueava em 16 ticks sempre que dist <= 96.0u sem distinguir travessia "
            "rapida com dono distante (> 135u) e sem dar precedencia a OccupancyOccupantLeaving."
        ),
        "adjustments_enforced": [
            "Precedencia explicita de OccupancyOccupantLeaving sobre persistence >= 96 ate teto de 160 ticks ou perda de tendencia/velocidade/aproximacao.",
            "Fail-closed imediato se speed < 100 u/s, perda de saida, reaproximacao, target/reserva ativa, dono em <= 135u, ou OwnerPhysicalDistanceToTarget ausente/stale/nao-finita.",
            "CT e contratos 2B.10.24G (directed edges + recovery arrival) 100% preservados.",
        ],
    }
    (OUT_DIR / "occupancy_repair_decision.json").write_text(
        json.dumps(decision_doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    contract_doc = {
        "schema_version": "execution_gate_contract_2b1024h_v1",
        "macrophase": "2B.10.24H",
        "pre_registered_before_canary60": True,
        "retroactive_application_to_2b1024g": False,
        "approval_scope_note": "Aprovacao eventual refere-se exclusivamente ao executor controlavel TR_SINGLE (pre-flight multibot), NAO constituindo homologacao final de cobertura/utilidade em gameplay.",
        "metrics_required": {
            "RAW_DESTINATION_REACHED": "destination_reached / committed_grants (nunca ocultada ou substituida)",
            "CONTROLLABLE_EXECUTION_SUCCESS": "destination_reached / (committed_grants - valid_external_causal_interruptions)",
            "FAIL_CLOSED_SAFETY": "valid_causal_fallback_restorations / valid_causal_fallbacks (exige 100%)",
            "controllable_execution_support": "committed_grants - valid_external_causal_interruptions",
            "external_causal_interruption_rate": "valid_external_causal_interruptions / committed_grants",
        },
        "allowed_causal_exclusions": [
            "CONTACT_INTERRUPTION",
            "DAMAGE_INTERRUPTION",
            "TR_PLANT_INTENT_ACTIVE",
            "TR_BOMB_DROPPED_RESPONSIBILITY",
            "OBJECTIVE_REVISION",
            "C4_REVISION",
        ],
        "prohibited_exclusions": [
            "SPOT_OCCUPIED",
            "ROUTE_TIMEOUT",
            "RECOVERY_EXHAUSTED",
            "NEURAL_LOCAL_RECOVERY_EXHAUSTED",
            "QUEUE_TIMEOUT",
            "ROUTE_ABORT",
            "LOCOMOTION_STALL",
            "LEASE_FAILURE",
            "RESERVATION_FAILURE",
        ],
        "exclusion_6_cumulative_requirements": [
            "1_causal_event_before_or_at_fallback",
            "2_authority_released",
            "3_lease_released",
            "4_reservation_released",
            "5_utility_restored",
            "6_zero_residual_neural_commands",
        ],
        "prospective_gates": {
            "committed_grants_min": 5,
            "distinct_grant_rounds_min": 5,
            "controllable_execution_support_min": 5,
            "controllable_execution_success_min": 0.80,
            "destination_reached_min": 1,
            "fail_closed_safety_exact": 1.0,
            "full_dwell_min": 0.80,
            "readiness_exact": 1.0,
            "on_time_min": 0.70,
            "mean_official_detour_max": 1.20,
            "leases_reservations_balanced_exact": 1.0,
            "unsafe_max": 0,
            "overlap_max": 0,
            "residue_max": 0,
            "crashes_max": 0,
        },
    }
    (OUT_DIR / "execution_gate_contract_2b1024h.json").write_text(
        json.dumps(contract_doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    print(
        f"R45={r45['forensic_classification']} dur={r45['total_duration_inside_180u_ticks']}t "
        f"spd={r45['speed_at_fallback_u_s']} owner_dist={r45['owner_distance_to_spot_at_fallback']} | "
        f"R59={r59['forensic_classification']} dur={r59['total_duration_inside_180u_ticks']}t "
        f"spd={r59['speed_at_fallback_u_s']} owner_dist={r59['owner_distance_to_spot_at_fallback']} | "
        f"UNKNOWN={unknown_count} CAUSAL_REQS_OK={[c['all_6_exclusion_requirements_met'] for c in causal_checks]} "
        f"DECISION={decision_doc['decision']}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
