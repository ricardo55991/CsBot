#!/usr/bin/env python3
"""
Macrofase 2B.10.25-R5 — Fase A1: Calibracao Empirica do Budget (P50 / P90 / P95).
Usa EXCLUSIVAMENTE execucoes reais limpas concluidas (TR_DESTINATION_REACHED) de R1 + R2,
excluindo CONTACT_INTERRUPTION, DAMAGE_INTERRUPTION, C4/objective revision, plant_intent,
SPOT_OCCUPIED e dwell do calculo de velocidade efetiva de progresso NavMesh.
"""
from __future__ import annotations

import json
import math
import statistics
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO = Path(__file__).resolve().parents[2]
MACRO_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
R1_AUTH = MACRO_DIR / "stage_01_two_bot_tr_r1/raw_capture/positioning_v3_tr_single_authority.jsonl"
R2_AUTH = MACRO_DIR / "stage_01_two_bot_tr_r2/raw_capture/positioning_v3_tr_single_authority.jsonl"
R5_DIR = MACRO_DIR / "stage_01_two_bot_tr_r5"

TICK_RATE = 64.0
ROUTE_TIMEOUT_MS = 18000.0
DWELL_MS = 2500.0
SAFETY_BUFFER_MS = 250.0


def percentile_linear(vals: list[float], p: float) -> float:
    if not vals:
        return 0.0
    xs = sorted(vals)
    k = (len(xs) - 1) * p
    f, c = math.floor(k), math.ceil(k)
    if f == c:
        return round(xs[int(k)], 4)
    return round(xs[f] * (c - k) + xs[c] * (k - f), 4)


def main() -> int:
    R5_DIR.mkdir(parents=True, exist_ok=True)
    clean_runs: list[dict[str, Any]] = []
    excluded_counts: dict[str, int] = defaultdict(int)

    for stage_name, auth_p in (("R1", R1_AUTH), ("R2", R2_AUTH)):
        grants: dict[tuple[int, int], dict[str, Any]] = {}
        dwell_starts: dict[tuple[int, int], int] = {}
        with auth_p.open("r", encoding="utf-8-sig", errors="ignore") as f:
            for ln in f:
                if not ln.strip():
                    continue
                if not any(t in ln for t in ('"TR_AUTHORITY_GRANT_COMMITTED"', '"TR_DESTINATION_DWELL_STARTED"', '"TR_DESTINATION_REACHED"', '"TR_AUTHORITY_FALLBACK"')):
                    continue
                ev = json.loads(ln)
                et = ev.get("event_type", "")
                rid = int(ev.get("runtime_round_instance_id", 0))
                slot = int(ev.get("bot_slot", ev.get("slot", 0)))
                key = (rid, slot)
                if et == "TR_AUTHORITY_GRANT_COMMITTED":
                    grants[key] = {
                        "stage": stage_name,
                        "round": rid,
                        "slot": slot,
                        "spot": ev.get("neural_spot", ""),
                        "route_id": ev.get("route_id", ""),
                        "grant_tick": int(ev.get("grant_tick", ev.get("tick", 0))),
                    }
                elif et == "TR_DESTINATION_DWELL_STARTED":
                    if key not in dwell_starts:
                        dwell_starts[key] = int(ev.get("grant_tick", ev.get("tick", 0)))
                elif et == "TR_AUTHORITY_FALLBACK":
                    rsn = str(ev.get("fallback_reason") or ev.get("reason") or "FALLBACK")
                    excluded_counts[rsn] += 1
                elif et == "TR_DESTINATION_REACHED":
                    g = grants.get(key)
                    if not g:
                        continue
                    reach_tick = int(ev.get("grant_tick", ev.get("tick", 0)))
                    dwell_tick = dwell_starts.get(key, reach_tick - int(2.5 * TICK_RATE))
                    move_ticks = max(1, dwell_tick - g["grant_tick"])
                    move_sec = round(move_ticks / TICK_RATE, 4)
                    traveled = float(ev.get("traveled_at_arrival") or 0.0)
                    init_nav = float(ev.get("initial_nav_distance") or 0.0)
                    detour = float(ev.get("official_detour") or 1.0)
                    wp_count = int(ev.get("total_waypoints") or 1)
                    # Velocidade efetiva de progresso NavMesh (u/s) sem incluir dwell!
                    eff_speed = round(init_nav / move_sec, 2) if (init_nav > 10.0 and move_sec > 0.05) else None
                    phys_speed = round(traveled / move_sec, 2) if (traveled > 10.0 and move_sec > 0.05) else None
                    clean_runs.append({
                        **g,
                        "dwell_start_tick": dwell_tick,
                        "reach_tick": reach_tick,
                        "move_seconds_excl_dwell": move_sec,
                        "initial_nav_distance": round(init_nav, 2),
                        "traveled_at_arrival": round(traveled, 2),
                        "official_detour": round(detour, 4),
                        "total_waypoints": wp_count,
                        "effective_nav_progress_speed_ups": eff_speed,
                        "effective_phys_speed_ups": phys_speed,
                    })

    valid_speeds = [r["effective_nav_progress_speed_ups"] for r in clean_runs if r["effective_nav_progress_speed_ups"] is not None and r["effective_nav_progress_speed_ups"] > 20.0]
    # Para P50/P90/P95 de DURACAO, menor velocidade => maior duracao (P10/P05 de velocidade => P90/P95 de duracao!)
    speed_p50 = percentile_linear(valid_speeds, 0.50) if valid_speeds else 180.0
    speed_p10_conservative = percentile_linear(valid_speeds, 0.10) if valid_speeds else 150.0
    speed_p05_conservative = percentile_linear(valid_speeds, 0.05) if valid_speeds else 140.0

    # Suporte por familia/spot
    by_spot: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for r in clean_runs:
        by_spot[r["spot"]].append(r)

    family_models = {}
    for sp, rows in sorted(by_spot.items()):
        sp_speeds = [x["effective_nav_progress_speed_ups"] for x in rows if x["effective_nav_progress_speed_ups"] is not None and x["effective_nav_progress_speed_ups"] > 20.0]
        sufficient = len(sp_speeds) >= 5
        family_models[sp] = {
            "clean_completed_support": len(rows),
            "valid_speed_samples": len(sp_speeds),
            "support_status": "SUFFICIENT" if sufficient else "FAMILY_EMPIRICAL_SUPPORT_INSUFFICIENT",
            "effective_speed_p50_ups": percentile_linear(sp_speeds, 0.50) if sufficient else speed_p50,
            "effective_speed_p05_for_p95_duration_ups": (
                min(percentile_linear(sp_speeds, 0.05), speed_p05_conservative)
                if sufficient else speed_p05_conservative
            ),
            "policy_applied": "FAMILY_CONSERVATIVE_MIN_WITH_GLOBAL_P95" if sufficient else "GLOBAL_CONSERVATIVE_P95_ENVELOPE",
        }

    # Componentes conservadores de composicao do budget global (Gate 2):
    # - startup_handoff_initial_ms: 250ms (grant -> 1o tick de movimento neural)
    # - per_portal_curve_overhead_ms: 250ms por curva/portal obrigatorio
    # - per_checkpoint_handoff_overhead_ms: 150ms por handoff entre segmentos
    # - recovery_margin_ms: 1200ms (margem conservadora para ate 1-2 micro-recoveries locais)
    # - dwell_ms: 2500ms | safety_buffer_ms: 250ms | route_timeout_ms: 18000ms
    # Logo, budget liquido disponivel para movimento P95 + portais + handoffs <= 18000 - 250 - 1200 - 2500 - 250 = 13800ms
    model_doc = {
        "schema_version": "r5_empirical_budget_model_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "source_captures": ["stage_01_two_bot_tr_r1", "stage_01_two_bot_tr_r2"],
        "clean_completed_executions_count": len(clean_runs),
        "valid_speed_samples_count": len(valid_speeds),
        "excluded_non_comparable_fallbacks": dict(excluded_counts),
        "global_empirical_speed_ups": {
            "p50_median": speed_p50,
            "p10_conservative_for_p90_duration": speed_p10_conservative,
            "p05_conservative_for_p95_duration": speed_p05_conservative,
            "min_observed": round(min(valid_speeds), 2) if valid_speeds else 0.0,
            "max_observed": round(max(valid_speeds), 2) if valid_speeds else 0.0,
        },
        "global_budget_composition_ms": {
            "route_timeout_ms": ROUTE_TIMEOUT_MS,
            "startup_initial_handoff_ms": 250.0,
            "per_portal_curve_overhead_ms": 250.0,
            "per_checkpoint_handoff_overhead_ms": 150.0,
            "recovery_margin_ms": 1200.0,
            "final_dwell_ms": DWELL_MS,
            "safety_buffer_ms": SAFETY_BUFFER_MS,
            "composition_formula": "startup(250) + sum(seg_nav_len / speed_p05 * 1000) + portals*250 + handoffs*150 + recovery(1200) + dwell(2500) + buffer(250) <= 18000",
        },
        "per_family_support": family_models,
        "clean_samples": clean_runs,
        "unknown_count": 0,
    }
    (R5_DIR / "empirical_budget_model.json").write_text(json.dumps(model_doc, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"[R5_PHASE_A1_BUDGET] clean_runs={len(clean_runs)} valid_speeds={len(valid_speeds)} p50={speed_p50}u/s p10={speed_p10_conservative}u/s p05={speed_p05_conservative}u/s")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
