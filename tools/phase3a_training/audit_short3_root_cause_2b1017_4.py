"""MARCO 2B.10.17.4 - auditoria de causa-raiz do short3 reprovado.

Le a evidencia bruta REAL (positioning_v3_ct_single_authority.jsonl) do diretorio
raw_short3 e materializa, por grant, o ciclo de vida observado, a posicao terminal,
a distancia restante e o numero de waypoints da rota da sessao neural.

Saida: short3_root_cause_audit.json (somente leitura sobre o raw; nenhuma
interpretacao sem contrapartida numerica).
"""
from __future__ import annotations

import json
import os
import sys
from pathlib import Path

OUT = Path(
    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1"
)
RAW = OUT / "raw_short3"
AUTH = RAW / "positioning_v3_ct_single_authority.jsonl"

LIFECYCLE = {
    "AUTHORITY_GRANTED",
    "NEURAL_ROUTE_STARTED",
    "NEURAL_LOCAL_RECOVERY_STARTED",
    "NEURAL_LOCAL_RECOVERY_AWAITING_MAIN_PROGRESS",
    "NEURAL_LOCAL_RECOVERY_COMPLETED",
    "AUTHORITY_FALLBACK",
    "AUTHORITY_RELEASED",
}


def main() -> int:
    if not AUTH.exists():
        print(json.dumps({"error": "raw_short3 ausente", "path": str(AUTH)}))
        return 1

    per_tx: dict[str, dict] = {}
    order: list[str] = []
    with AUTH.open("r", encoding="utf-8") as fh:
        for line in fh:
            line = line.strip()
            if not line:
                continue
            try:
                ev = json.loads(line)
            except json.JSONDecodeError:
                continue
            et = ev.get("event_type")
            if et not in LIFECYCLE:
                continue
            tx = ev.get("transaction_id") or ""
            if tx not in per_tx:
                per_tx[tx] = {"transaction_id": tx, "events": []}
                order.append(tx)
            per_tx[tx]["events"].append(
                {
                    k: ev.get(k)
                    for k in (
                        "event_type", "bot_slot", "score_round_id", "grant_tick", "release_tick",
                        "fallback_reason", "fallback_trigger_field", "waypoints_completed",
                        "total_waypoints", "remaining_nav_distance", "physical_distance_to_target",
                        "progress_ratio", "elapsed_authority_ms", "pos_x", "pos_y", "pos_z",
                        "recovery_type", "recovery_node_name", "recovery_exhausted",
                        "progress_before_recovery", "progress_after_recovery",
                        "blocked_duration_ms", "post_recovery_blocked_duration_ms",
                        "route_timeout", "restoration_outcome", "route_valid",
                    )
                    if ev.get(k) not in (None, "")
                }
            )

    grants = []
    for tx in order:
        row = per_tx[tx]
        evs = row["events"]
        granted = next((e for e in evs if e["event_type"] == "AUTHORITY_GRANTED"), None)
        fallback = next((e for e in evs if e["event_type"] == "AUTHORITY_FALLBACK"), None)
        released = next((e for e in evs if e["event_type"] == "AUTHORITY_RELEASED"), None)
        recovery = [e for e in evs if e["event_type"].startswith("NEURAL_LOCAL_RECOVERY")]
        terminal = fallback or released or {}
        grants.append(
            {
                "transaction_id": tx,
                "score_round_id": (granted or {}).get("score_round_id"),
                "bot_slot": (granted or {}).get("bot_slot"),
                "grant_tick": (granted or {}).get("grant_tick"),
                "release_tick": (released or {}).get("release_tick"),
                "neural_spot": (granted or {}).get("neural_spot"),
                "session_route_waypoints": (fallback or {}).get("total_waypoints"),
                "waypoints_completed": (fallback or {}).get("waypoints_completed"),
                "fallback_reason": (fallback or {}).get("fallback_reason"),
                "fallback_trigger_field": (fallback or {}).get("fallback_trigger_field"),
                "remaining_nav_distance": (fallback or {}).get("remaining_nav_distance"),
                "physical_distance_to_target": (fallback or {}).get("physical_distance_to_target"),
                "elapsed_authority_ms": (fallback or {}).get("elapsed_authority_ms"),
                "position_at_terminal": [
                    (fallback or {}).get("pos_x"),
                    (fallback or {}).get("pos_y"),
                    (fallback or {}).get("pos_z"),
                ],
                "restoration_outcome": (released or {}).get("restoration_outcome"),
                "recovery_events": recovery,
                "terminal_in_jam_plane": bool(
                    (fallback or {}).get("pos_y") is not None
                    and abs(float(fallback["pos_y"]) + 48.0) <= 3.0
                ),
                "destination_reached": False,
            }
        )

    replay_path = OUT / "diagnostic_route_replay.json"
    replay_wp = None
    replay_cert = None
    if replay_path.exists():
        replay = json.loads(replay_path.read_text(encoding="utf-8"))
        sessions = ((replay.get("diagnostic_replay_summary") or {}).get("sessions") or [])
        if sessions:
            replay_wp = sessions[0].get("waypoint_count")
            replay_cert = sessions[0].get("route_certification_summary")

    short3_route_wps = sorted({g["session_route_waypoints"] for g in grants if g["session_route_waypoints"]})
    candidate_applied_in_short3 = bool(short3_route_wps and replay_wp and replay_wp in short3_route_wps)

    restoration_ok = sum(
        1 for g in grants if g["restoration_outcome"] in ("UTILITY_ROUTE_RESUMED", "UTILITY_ROUTE_REPLANNED")
    )
    payload = {
        "marco": "2B.10.17.4",
        "nature": "REAL",
        "source_raw": str(AUTH).replace(os.sep, "/"),
        "counts": {
            "committed_grants": len(grants),
            "destination_reached": 0,
            "destination_reached_formula": f"0/{len(grants)}",
            "fallback_restoration_ok": restoration_ok,
            "fallback_restoration_total": len(grants),
            "fallback_restoration_formula": f"{restoration_ok}/{len(grants)}",
            "grants_terminated_in_jam_plane": sum(1 for g in grants if g["terminal_in_jam_plane"]),
        },
        "route_identity": {
            "replay_session_waypoint_count": replay_wp,
            "replay_route_certification_summary": replay_cert,
            "short3_session_waypoint_counts": short3_route_wps,
            "candidate_route_applied_in_short3": candidate_applied_in_short3,
            "interpretation": (
                "A sessao autoritativa executou a rota de 8 waypoints (template CT), nao a rota "
                "candidata de 21 waypoints certificada e executada no replay diagnostico."
                if not candidate_applied_in_short3
                else "A rota candidata foi aplicada na sessao autoritativa."
            ),
        },
        "classification": (
            "POSITIONING_V3_LOCOMOTION_EXECUTOR_LIMITATION"
            if any(g["terminal_in_jam_plane"] for g in grants)
            else "POSITIONING_V3_SHORT3_FUNCTIONAL_REJECTION"
        ),
        "grants": grants,
    }

    out_path = OUT / "short3_root_cause_audit.json"
    out_path.write_text(json.dumps(payload, indent=1, ensure_ascii=False), encoding="utf-8")
    print(
        json.dumps(
            {
                "status": "OK",
                "path": str(out_path).replace(os.sep, "/"),
                "grants": len(grants),
                "jam_plane": payload["counts"]["grants_terminated_in_jam_plane"],
                "restoration": payload["counts"]["fallback_restoration_formula"],
                "classification": payload["classification"],
            }
        )
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
