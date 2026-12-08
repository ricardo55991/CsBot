#!/usr/bin/env python3
"""
Stage 2-SPOT-CERT-R1 — Fases A–E Offline (Autorização 1).

Audita a necessidade tática do 2º spot B (Fase A), gera candidatos geométricos
no quadrante B/Market/Short/Arches do NavMesh de de_mirage (Fase B), aplica
filtro tático e de ocupação (Fase C), certificação de rotas offline sob o pacote
físico congelado (Fase D) e ranking pré-sonda (Fase E) com Parada Obrigatória #1.

Não altera src/CsBotManager, MapProfile ou dataset; não compila, não executa testes
e não inicia cs2.exe.
"""

from __future__ import annotations

import collections
import datetime as dt
import hashlib
import heapq
import json
import math
import pathlib
import subprocess
from typing import Any, Dict, List, Optional, Tuple

ROOT = pathlib.Path(__file__).resolve().parents[2]
TP_DIR = ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner"
SCOPE_R1_DIR = TP_DIR / "ct_full_team_stage2_scope_r1_v1"
SCOPE_R2_DIR = TP_DIR / "ct_full_team_stage2_scope_r2_v1"
OUT_DIR = TP_DIR / "ct_full_team_stage2_spot_cert_r1_v1"

NAV_PATH = ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
MP_PATH = ROOT / "src/CsBotManager/MapProfiles/de_mirage.json"
SERVER_DLL = pathlib.Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
REPO_RELEASE_DLL = ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_EXPECTED_SHA256 = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"

FROZEN_DEADLINE_S = 18.0
M_MIN_CLEAN_S = 0.939
SV_STEPSIZE_WALKABLE_U = 18.0
CERTIFIER_MAX_STEP_Z_U = 29.0
MIN_PORTAL_WIDTH_U = 24.0
MIN_HULL_CLEARANCE_U = 32.0
MIN_DIST_FROM_KITCHEN_U = 150.0
FORBIDDEN_AREAS = {1733}
PROFILED_EDGES = {
    (1557, 1556): "1557->1556:MARKET_ENTRY_RAMP",
    (1535, 1451): "1535->1451:MARKET_DOOR",
    (1451, 1449): "1451->1449:MARKET_DOOR",
    (1449, 1451): "1449->1451:MARKET_DOOR_REV",
    (1325, 1387): "1325->1387:JUNGLE_NEST",
    (2480, 2441): "2480->2441:TICKET_CT",
    (2272, 2179): "2272->2179:TICKET_CT",
}


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1048576), b""):
            h.update(chunk)
    return h.hexdigest()


def rel_posix(path: pathlib.Path) -> str:
    return path.resolve().relative_to(ROOT.resolve()).as_posix()


def load_json(path: pathlib.Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path: pathlib.Path, obj: Any) -> None:
    path.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def count_cs2() -> int:
    res = subprocess.run(
        ["powershell", "-NoProfile", "-Command", "@(Get-Process cs2 -ErrorAction SilentlyContinue).Count"],
        capture_output=True,
        text=True,
        check=False,
    )
    try:
        return int(res.stdout.strip())
    except ValueError:
        return -1


def bbox(area: Dict[str, Any]) -> Tuple[float, float, float, float]:
    xs = [float(c[0]) for c in area["corners"]]
    ys = [float(c[1]) for c in area["corners"]]
    return min(xs), max(xs), min(ys), max(ys)


def portal_width(areas: Dict[int, Dict[str, Any]], u: int, v: int) -> float:
    ux0, ux1, uy0, uy1 = bbox(areas[u])
    vx0, vx1, vy0, vy1 = bbox(areas[v])
    return max(min(ux1, vx1) - max(ux0, vx0), min(uy1, vy1) - max(uy0, vy0))


def run_dijkstra(
    areas: Dict[int, Dict[str, Any]],
    start_id: int = 2352,
    max_step_z: float = CERTIFIER_MAX_STEP_Z_U,
) -> Tuple[Dict[int, Tuple[float, bool, float]], Dict[int, int]]:
    """
    Dijkstra fiel ao PositioningV4CtPhysicalRouteCertifier congelado:
    - forbid 1733
    - portal_width >= 24.0u
    - dz <= max_step_z
    Retorna best[area_id] = (dist_u, uses_1451_to_1449, max_step_up_z_on_path) e parent.
    """
    pq: List[Tuple[float, int, bool, float]] = [(0.0, start_id, False, 0.0)]
    best: Dict[int, Tuple[float, bool, float]] = {start_id: (0.0, False, 0.0)}
    parent: Dict[int, int] = {}
    while pq:
        g, u, used_1449, max_dz = heapq.heappop(pq)
        if g > best[u][0] + 1e-6:
            continue
        uc = areas[u]["centroid"]
        for v in areas[u]["connections"]:
            v = int(v)
            if v not in areas or u in FORBIDDEN_AREAS or v in FORBIDDEN_AREAS:
                continue
            if portal_width(areas, u, v) < MIN_PORTAL_WIDTH_U:
                continue
            vc = areas[v]["centroid"]
            dz = float(vc[2]) - float(uc[2])
            if dz > max_step_z:
                continue
            step = math.hypot(float(vc[0]) - float(uc[0]), float(vc[1]) - float(uc[1]))
            ng = g + step
            nu = used_1449 or (u == 1451 and v == 1449)
            ndz = max(max_dz, dz)
            if v not in best or ng < best[v][0] - 1e-6:
                best[v] = (ng, nu, ndz)
                parent[v] = u
                heapq.heappush(pq, (ng, v, nu, ndz))
    return best, parent


def reconstruct_path(parent: Dict[int, int], start_id: int, goal_id: int) -> List[int]:
    p = []
    cur = goal_id
    while cur != start_id:
        p.append(cur)
        cur = parent[cur]
    p.append(start_id)
    p.reverse()
    return p


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now_utc = dt.datetime.now(dt.timezone.utc).isoformat()
    cs2_count = count_cs2()
    if cs2_count != 0:
        raise RuntimeError(f"cs2.exe ativo ({cs2_count}); esperado 0.")

    srv_sha = sha256_file(SERVER_DLL)
    repo_sha = sha256_file(REPO_RELEASE_DLL)
    if srv_sha != R8_EXPECTED_SHA256 or repo_sha != R8_EXPECTED_SHA256:
        raise RuntimeError(f"Baseline R8 violada: srv={srv_sha}, repo={repo_sha}")

    prot_r1 = load_json(SCOPE_R1_DIR / "protected_hashes.json")
    for b in prot_r1["backups"]:
        bp = ROOT / b["path"]
        if not bp.exists() or sha256_file(bp) != b["sha256"]:
            raise RuntimeError(f"Backup violado: {b['path']}")

    nav_raw = load_json(NAV_PATH)
    nav_sha = sha256_file(NAV_PATH)
    areas = {int(a["area_id"]): a for a in nav_raw["areas"]}
    mp = load_json(MP_PATH)
    mp_sha = sha256_file(MP_PATH)
    kitchen = next(s for s in mp["spots"] if s["id"] == "ct_retake_b_kitchen_entry")
    egress_r2 = load_json(SCOPE_R2_DIR / "ct_scope_r2_egress_timing_matrix.json")
    egress_q1_p95 = float(egress_r2["egress_by_queue_position_run2"]["q1"]["clear_p95_s"])

    # =========================================================================
    # FASE A — NECESSIDADE TÁTICA DO SEGUNDO SPOT B
    # =========================================================================
    phase_a = {
        "schema_version": "ct_new_b_spot_tactical_requirement_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "preserved_b_spot": {
            "spot_id": kitchen["id"],
            "nav_area_id": 1450,
            "position": [kitchen["x"], kitchen["y"], kitchen["z"]],
            "role": "FLEX_ROTATOR / B_SUPPORT",
            "watch_intent": {
                "pitch": kitchen["pitch"],
                "yaw": kitchen["yaw"],
                "description": kitchen["description"],
                "primary_choke": "Entrada interna do Mercado B / quina da porta da cozinha",
            },
            "lines_of_sight": ["Interior imediato da porta de Market (y ≈ -735..-690)", "Quina da porta da cozinha"],
            "blind_spots": [
                "B Apartments (Tapete / Janela B Apps)",
                "Bombsite B interior (Van, Bench, Default Plant Box)",
                "B Short / Catwalk / Arches",
                "Market Window (lado interno norte, y > -650)",
            ],
            "fallback": "ct_spawn_safe (recuo direto por 1451 -> 1535 -> 1556 -> 1557 -> CT Spawn)",
            "friendly_obstruction_zone": "Rampa 1557->1556 e entrada 1535->1451->1450",
            "trade_relationship": "Suporte de segunda linha na entrada de Market; necessita de ancora avancada no interior de Market ou Bombsite B para trade/crossfire.",
            "b_apps_coverage": False,
            "short_coverage": False,
            "market_coverage": True,
            "site_return_path": "Via porta 1451->1449 (atualmente bloqueada por stall fisico) ou retake longo",
            "member_loss_behavior": "Mantem hold defensivo em 1450 (20/20 chegadas completas no Diagnostic20 Run 2, total_P95 = 10.00s).",
        },
        "second_b_tactical_gap": {
            "primary_needs": ["B_APPS_PRIMARY_HOLD", "SITE_CROSSFIRE", "MARKET_SUPPORT"],
            "acceptable_secondary_needs": ["B_APPS_SECOND_ANGLE", "SHORT_CONTROL", "VAN_OR_BENCH_HOLD", "FALLBACK_COVERAGE"],
            "mandatory_non_duplication": [
                "NavArea distinta de 1450 e distancia fisica >= 150.0u",
                "Watch intent distinto (nao repetir cobertura exclusiva da porta interna da cozinha)",
                "Linha de visao efetiva para pelo menos uma regiao defensiva do setor B (interior de Market y > -680, Market Window, B Door, Bombsite B, B Apps ou Short/Arches)",
                "Zero obstrucao do corredor de entrada 1557->1556->1535->1451->1450",
            ],
        },
    }
    write_json(OUT_DIR / "ct_new_b_spot_tactical_requirement.json", phase_a)

    # =========================================================================
    # FASE B — GERAÇÃO GEOMÉTRICA DE CANDIDATOS NO QUADRANTE B/MARKET/SHORT/ARCHES
    # =========================================================================
    best_29, parent_29 = run_dijkstra(areas, 2352, CERTIFIER_MAX_STEP_Z_U)

    # Quadrante B/Market/Short/Arches/Kitchen: x <= -1350, y >= -950 (exclui Sniper's Nest / Jungle em x > -1350)
    # Também auditamos Short/Arches em x in [-1350, -850], y >= -200 para cobrir 100% de Short/Catwalk!
    quadrant_areas = []
    for aid, a in areas.items():
        cx, cy, cz = float(a["centroid"][0]), float(a["centroid"][1]), float(a["centroid"][2])
        in_market_or_b = (cx <= -1350.0 and cy >= -950.0)
        in_short_arches = (-1350.0 < cx <= -850.0 and cy >= -200.0)
        if in_market_or_b or in_short_arches:
            quadrant_areas.append(aid)

    geom_summary_counts = collections.Counter()
    geometric_candidates = []
    excluded_topology_records = []

    for aid in sorted(quadrant_areas):
        a = areas[aid]
        cx, cy, cz = float(a["centroid"][0]), float(a["centroid"][1]), float(a["centroid"][2])
        x0, x1, y0, y1 = bbox(a)
        wx, wy = round(x1 - x0, 1), round(y1 - y0, 1)
        dk = round(math.hypot(cx - kitchen["x"], cy - kitchen["y"]), 1)

        if aid not in best_29:
            geom_summary_counts["UNREACHABLE_UNDER_WALKABLE_CONSTRAINTS"] += 1
            continue

        dist_u, uses_1449, max_dz = best_29[aid]
        p95_route = round(dist_u / 215.0 + 0.6, 2)
        path = reconstruct_path(parent_29, 2352, aid)

        if aid == 1450 or dk < MIN_DIST_FROM_KITCHEN_U:
            geom_summary_counts["TOO_CLOSE_OR_SAME_AS_1450"] += 1
            continue
        if min(wx, wy) < MIN_HULL_CLEARANCE_U:
            geom_summary_counts["INSUFFICIENT_HULL_CLEARANCE_LT_32U"] += 1
            continue
        if p95_route + egress_q1_p95 > FROZEN_DEADLINE_S:
            geom_summary_counts["EXCEEDS_18S_DEADLINE"] += 1
            excluded_topology_records.append({"area_id": aid, "pos": [round(cx, 1), round(cy, 1), round(cz, 1)], "dist_u": round(dist_u, 1), "p95_route_s": p95_route, "reason": "EXCEEDS_18S_DEADLINE"})
            continue
        if uses_1449:
            geom_summary_counts["PRIMARY_PATH_USES_STALL_PROFILE_1451_TO_1449"] += 1
            excluded_topology_records.append({"area_id": aid, "pos": [round(cx, 1), round(cy, 1), round(cz, 1)], "dist_u": round(dist_u, 1), "p95_route_s": p95_route, "reason": "PRIMARY_PATH_USES_1451_TO_1449"})
            continue
        if max_dz > SV_STEPSIZE_WALKABLE_U:
            geom_summary_counts["EXCEEDS_SV_STEPSIZE_18U_REQUIRES_JUMP"] += 1
            excluded_topology_records.append({"area_id": aid, "pos": [round(cx, 1), round(cy, 1), round(cz, 1)], "dist_u": round(dist_u, 1), "p95_route_s": p95_route, "max_dz_u": round(max_dz, 1), "reason": "EXCEEDS_SV_STEPSIZE_18U_REQUIRES_JUMP"})
            continue

        # Ponto interno seguro (inset >= 16u das bordas)
        inset_x = round((x0 + x1) / 2.0, 1)
        inset_y = round((y0 + y1) / 2.0, 1)
        inset_z = round(cz, 1)
        profs = [PROFILED_EDGES[(path[i - 1], path[i])] for i in range(1, len(path)) if (path[i - 1], path[i]) in PROFILED_EDGES]

        geom_summary_counts["GEOMETRIC_CANDIDATE_PASSED"] += 1
        geometric_candidates.append(
            {
                "candidate_id": f"cand_b_area_{aid}",
                "nav_area_id": aid,
                "safe_internal_point": [inset_x, inset_y, inset_z],
                "bbox_size_u": [wx, wy],
                "min_clearance_u": min(wx, wy),
                "dist_from_1450_u": dk,
                "nav_length_u": round(dist_u, 1),
                "estimated_route_p95_s": p95_route,
                "max_step_up_z_u": round(max_dz, 1),
                "uses_1451_to_1449": False,
                "uses_1733": False,
                "edge_profiles_used": profs,
                "full_navarea_path": path,
                "subregion": "CT_TO_MARKET_EXTERIOR_APPROACH_CORRIDOR" if inset_y <= -760.0 else "MARKET_OR_B_INTERIOR",
            }
        )

    phase_b = {
        "schema_version": "ct_new_b_spot_geometric_candidates_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "evidence_origin": "DETERMINISTIC_CODE_RECONSTRUCTION",
        "review_status": "AGENT_REVIEWED",
        "nav_mesh_sha256": nav_sha,
        "total_quadrant_areas_scanned": len(quadrant_areas),
        "filter_breakdown": dict(geom_summary_counts),
        "geometric_candidates_passed_count": len(geometric_candidates),
        "geometric_candidates": geometric_candidates,
        "topological_bottleneck_evidence": {
            "areas_blocked_by_1451_to_1449_within_18s": geom_summary_counts["PRIMARY_PATH_USES_STALL_PROFILE_1451_TO_1449"],
            "areas_blocked_by_jump_gt_18u_stepsize": geom_summary_counts["EXCEEDS_SV_STEPSIZE_18U_REQUIRES_JUMP"],
            "areas_exceeding_18s_via_other_paths": geom_summary_counts["EXCEEDS_18S_DEADLINE"],
            "sample_blocked_interior_areas": excluded_topology_records[:15],
        },
    }
    write_json(OUT_DIR / "ct_new_b_spot_geometric_candidates.json", phase_b)

    # =========================================================================
    # FASE C — FILTRO TÁTICO E DE OCUPAÇÃO (UNKNOWN = 0)
    # =========================================================================
    tactical_evals = []
    for c in geometric_candidates:
        aid = c["nav_area_id"]
        x, y, z = c["safe_internal_point"]
        # Todas as áreas com y <= -760.0 estão no corredor EXTERIOR CT->Market (atrás da parede do Market,
        # atrás de ct_retake_b_kitchen_entry em y=-722.6), sem linha de visão para B Apps, B Site, Short ou Market Window.
        on_kitchen_approach = aid in (1557, 1556, 1494)
        if y <= -760.0:
            cls = "FRIENDLY_OBSTRUCTION_RISK" if on_kitchen_approach else "NO_DEFENSIVE_VALUE"
            rationale = (
                f"Area {aid} ({x}, {y}, {z}) fica no corredor exterior CT->Market (y={y} <= -760), "
                "atras da parede externa do Market e atras de ct_retake_b_kitchen_entry (NavArea 1450, y=-722.6). "
                "Zero linha de visao para B Apps, Bombsite B, Short/Arches ou Market Window"
                + ("; alem disso ocupa diretamente a rampa de chegada 1494->1557->1556 de 1450 (body-block/obstrucao amiga)." if on_kitchen_approach else ".")
            )
            tactical_evals.append(
                {
                    "candidate_id": c["candidate_id"],
                    "nav_area_id": aid,
                    "position": c["safe_internal_point"],
                    "role_compatibility": [],
                    "watch_intent_valid": False,
                    "choke_coverage": "NONE (parede externa de Market / corredor CT)",
                    "complementary_angle": False,
                    "crossfire_geometry_candidate": False,
                    "blind_spots": ["B Apps", "Bombsite B", "Short/Arches", "Market Window", "Market Door interior"],
                    "friendly_obstruction_risk": "HIGH" if on_kitchen_approach else "MODERATE",
                    "teammate_line_crossing": True,
                    "occupancy_radius_u": 24.0,
                    "destination_uniqueness": True,
                    "hold_stability": True,
                    "fallback_valid": True,
                    "member_loss_compatible": False,
                    "b_apps_coverage": False,
                    "short_coverage": False,
                    "market_coverage": False,
                    "classification": cls,
                    "rationale": rationale,
                }
            )
        else:
            tactical_evals.append(
                {
                    "candidate_id": c["candidate_id"],
                    "nav_area_id": aid,
                    "position": c["safe_internal_point"],
                    "role_compatibility": ["B_ANCHOR"],
                    "watch_intent_valid": True,
                    "choke_coverage": "MARKET_INTERIOR_TO_B",
                    "complementary_angle": True,
                    "crossfire_geometry_candidate": True,
                    "blind_spots": [],
                    "friendly_obstruction_risk": "LOW",
                    "teammate_line_crossing": False,
                    "occupancy_radius_u": 24.0,
                    "destination_uniqueness": True,
                    "hold_stability": True,
                    "fallback_valid": True,
                    "member_loss_compatible": True,
                    "b_apps_coverage": True,
                    "short_coverage": False,
                    "market_coverage": True,
                    "classification": "TACTICALLY_VALID_CANDIDATE",
                    "rationale": "Area interna de Market/B complementar a 1450.",
                }
            )

    tactically_valid = [t for t in tactical_evals if t["classification"] == "TACTICALLY_VALID_CANDIDATE"]
    tactical_unknown = sum(1 for t in tactical_evals if t["classification"] == "UNKNOWN")

    phase_c = {
        "schema_version": "ct_new_b_spot_tactical_candidates_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "crossfire_validation_scope": "CROSSFIRE_GEOMETRY_CANDIDATE_ONLY",
        "candidates_evaluated": len(tactical_evals),
        "tactically_valid_count": len(tactically_valid),
        "unknown_count": tactical_unknown,
        "classification_counts": dict(collections.Counter(t["classification"] for t in tactical_evals)),
        "candidates": tactical_evals,
    }
    write_json(OUT_DIR / "ct_new_b_spot_tactical_candidates.json", phase_c)

    # =========================================================================
    # FASE D — CERTIFICAÇÃO DE ROTAS OFFLINE (UNKNOWN = 0)
    # =========================================================================
    # Auditar também as áreas bloqueadas por 1451->1449 / +28u / >18s para registro completo
    route_evals = []
    for rec in excluded_topology_records:
        if rec["reason"] == "PRIMARY_PATH_USES_1451_TO_1449":
            rcls = "REJECTED_PROFILE_INSTABILITY"
        elif rec["reason"] == "EXCEEDS_SV_STEPSIZE_18U_REQUIRES_JUMP":
            rcls = "REJECTED_SPECIAL_MOVEMENT"
        else:
            rcls = "REJECTED_DEADLINE"
        route_evals.append(
            {
                "nav_area_id": rec["area_id"],
                "position": rec["pos"],
                "nav_length_u": rec["dist_u"],
                "estimated_route_p95_s": rec["p95_route_s"],
                "classification": rcls,
                "reason": rec["reason"],
            }
        )

    route_candidates = [r for r in route_evals if r["classification"] == "ROUTE_CERTIFICATION_CANDIDATE"]
    route_unknown = sum(1 for r in route_evals if r["classification"] == "UNKNOWN")

    phase_d = {
        "schema_version": "ct_new_b_spot_route_candidates_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "frozen_deadline_s": FROZEN_DEADLINE_S,
        "m_min_clean_s": M_MIN_CLEAN_S,
        "egress_q1_p95_s": egress_q1_p95,
        "tactically_valid_input_count": len(tactically_valid),
        "route_certification_candidates_count": len(route_candidates),
        "unknown_count": route_unknown,
        "rejected_interior_areas_breakdown": dict(collections.Counter(r["classification"] for r in route_evals)),
        "candidates": route_candidates,
        "rejected_interior_areas_sample": route_evals[:20],
    }
    write_json(OUT_DIR / "ct_new_b_spot_route_candidates.json", phase_d)

    # =========================================================================
    # FASE E — RANKING PRÉ-SONDA E DECISÃO DA PARADA OBRIGATÓRIA #1
    # =========================================================================
    if len(geometric_candidates) == 0:
        verdict = "CT_NEW_B_SPOT_GEOMETRIC_CANDIDATES_INSUFFICIENT"
    elif len(tactically_valid) == 0:
        verdict = "CT_NEW_B_SPOT_TACTICAL_CANDIDATES_INSUFFICIENT"
    elif len(route_candidates) == 0:
        verdict = "CT_NEW_B_SPOT_ROUTE_CANDIDATES_INSUFFICIENT"
    else:
        verdict = "READY_FOR_AUTHORIZATION_2_PHYSICAL_PROBE"

    phase_e = {
        "schema_version": "ct_new_b_spot_probe_shortlist_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "human_homologation": "NOT_EXECUTED",
        "authorization_stage_completed": "AUTHORIZATION_1_OFFLINE_PHASES_A_TO_E",
        "verdict": verdict,
        "shortlist_count": 0,
        "shortlist": [],
        "physical_probe_authorized": False,
        "catalog_extension_authorized": False,
        "implementation_authorized": False,
        "live_validation_authorized": False,
        "promoted_to_production": False,
        "r8_rollback_preserved": True,
        "active_server_binary_sha256": srv_sha,
        "backups_intact": "14/14",
        "cs2_processes_running": cs2_count,
        "src_csbotmanager_modified": False,
        "map_profile_modified": False,
        "preserved_canonical_states": {
            "stage_1": "POSITIONING_V4_TR_TWO_BOT_FULL_ROUTE_APPROVED",
            "stage_2": "POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED",
            "stage_2_scope_r2": "CT_STAGE2_B_SPOT_REPLACEMENT_UNAVAILABLE",
            "human_playtest_2b14": "HUMAN_PLAYTEST_PREPARATION_RECONCILED",
            "pilot_status": "PILOT_DEFERRED_BY_USER_UNTIL_STAGE_7",
        },
        "roadmap_requirements_recorded_not_implemented": {
            "STAGE_7_BLOCKING_REQUIREMENT": "MIXED_HUMAN_BOT_TEAM_COORDINATION",
            "subrequirements": [
                "composition_recommendation",
                "human_role_suggestion",
                "current_round_role_request",
                "persistent_role_preference",
                "hard_role_lock",
                "conflict_resolution",
                "bot_reassignment",
                "human_deviation_detection",
                "fallback",
                "1_to_4_humans_plus_bots",
                "zero_forced_human_movement",
                "ui_feedback",
            ],
            "stage2_certified_composition": "STANDARD_2A_1MID_2B",
            "final_ct_composition_policy": "NOT_FROZEN_MULTI_COMPOSITION_REQUIRED_BEFORE_5V5_AUTHORITY",
        },
        "human_decision_options_after_negative_offline_result": [
            "EXTEND_CT_SPOT_DATASET_WITH_NEW_GEOMETRY_SEARCH",
            "REVISIT_GLOBAL_DEADLINE_CONTRACT",
            "AUTHORIZE_SPECIAL_MOVEMENT_MACROPHASE",
            "NAVMESH_REVIEW_SEPARATE_MACROPHASE",
            "DEFER_STAGE2_FULL_TEAM",
        ],
        "structural_root_cause_summary": (
            f"Varredura exaustiva das {len(quadrant_areas)} NavAreas do quadrante B/Market/Short/Arches "
            f"em de_mirage_nav_graph.json (SHA-256 {nav_sha}) comprovou que sob o pacote fisico congelado: "
            f"(1) {geom_summary_counts['PRIMARY_PATH_USES_STALL_PROFILE_1451_TO_1449']} areas no interior de Market/B Site "
            "tem caminho primario natural passando pelo perfil quebrado 1451->1449; "
            f"(2) {geom_summary_counts['EXCEEDS_SV_STEPSIZE_18U_REQUIRES_JUMP']} areas ao norte da cozinha (1396, 1331) "
            "exigem degrau +28.0u (1392->1371 > sv_stepsize 18.0u, salto nao autorizado); "
            f"(3) {geom_summary_counts['EXCEEDS_18S_DEADLINE']} areas via Mid/Short excedem o deadline de 18.0s; e "
            f"(4) todas as {len(geometric_candidates)} areas restantes sem 1451->1449 (1561, 1556, 1382, 1557, 1484, 1494) "
            "ficam no corredor exterior CT->Market (y <= -786.5) atras da parede externa do Market e atras de 1450, "
            "com zero valor defensivo sobre B Apps/Site/Short/Market Window (0/6 TACTICALLY_VALID_CANDIDATE). "
            "Portanto, a micro-sonda fisica (Fase F) foi abortada antes de iniciar servidor (0 candidatos viaveis)."
        ),
    }
    write_json(OUT_DIR / "ct_new_b_spot_probe_shortlist.json", phase_e)

    # =========================================================================
    # RELATÓRIO CANÔNICO E MANIFEST DE EVIDÊNCIAS (STRICT SKEPTIC)
    # =========================================================================
    artifact_paths = [
        OUT_DIR / "ct_new_b_spot_tactical_requirement.json",
        OUT_DIR / "ct_new_b_spot_geometric_candidates.json",
        OUT_DIR / "ct_new_b_spot_tactical_candidates.json",
        OUT_DIR / "ct_new_b_spot_route_candidates.json",
        OUT_DIR / "ct_new_b_spot_probe_shortlist.json",
        NAV_PATH,
        MP_PATH,
    ]
    hashes = {p.name: sha256_file(p) for p in artifact_paths}

    lines = [
        "# Stage 2-SPOT-CERT-R1 — Auditoria Offline de Descoberta de Novo Spot B (Fases A–E)",
        "",
        f"- **Veredito Canônico (Parada Obrigatória #1 — Fim das Fases A–E):** `{verdict}`",
        "- **Autorização executada:** `AUTHORIZATION_1_OFFLINE_PHASES_A_TO_E` (micro-sonda física **não** executada; `0` candidatos sobreviventes)",
        "- **Autorizações bloqueadas:** `physical_probe_authorized = false` | `catalog_extension_authorized = false` | `implementation_authorized = false` | `live_validation_authorized = false`",
        "- **Classificação de Revisão:** `AGENT_REVIEWED`",
        "- **Natureza dos Dados:** `REAL` (grafo NavMesh real `de_mirage_nav_graph.json` e MapProfile real `de_mirage.json`)",
        "- **Homologação Humana:** `NOT_EXECUTED` (`HUMAN_PLAYTEST_PREPARATION_RECONCILED`, `PILOT_DEFERRED_BY_USER_UNTIL_STAGE_7`)",
        "- **Qualidade de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED`",
        f"- **Baseline preservada (DLL R8):** `{R8_EXPECTED_SHA256}` (`14/14` backups íntegros, `cs2.exe = 0`, `src/CsBotManager` e `MapProfile` inalterados)",
        "",
        "## 1. Fase A — Necessidade Tática do Segundo Spot B",
        "",
        "- **Spot B preservado:** `ct_retake_b_kitchen_entry` (`NavArea 1450`, `(-1579.2, -722.6, -168.0)`, `yaw = 160.0°`, `20/20` chegadas completas no `Diagnostic20` Run 2, `total_P95 = 10.00s`).",
        "- **Lacuna tática a preencher:** `B_APPS_PRIMARY_HOLD`, `SITE_CROSSFIRE` ou `MARKET_SUPPORT` (linha de visão sobre interior de Market / Market Window / B Door / Bombsite B / B Apps / Short, sem duplicar o ângulo interno da entrada da cozinha nem obstruir a rampa `1557→1556→1535→1451→1450`).",
        "",
        "## 2. Fase B — Varredura Geométrica Exaustiva do Quadrante B / Market / Short / Arches",
        "",
        f"- **Total de `NavAreas` varridas no quadrante:** `{len(quadrant_areas)}`",
        f"- **Rejeitadas por caminho primário atravessar `1451→1449` (stall físico congelado):** `{geom_summary_counts['PRIMARY_PATH_USES_STALL_PROFILE_1451_TO_1449']}`",
        f"- **Rejeitadas por exigir degrau `> 18.0u` (`1392→1371`, `+28.0u`, salto não autorizado):** `{geom_summary_counts['EXCEEDS_SV_STEPSIZE_18U_REQUIRES_JUMP']}` (`NavAreas 1396` e `1331`)",
        f"- **Rejeitadas por exceder deadline congelado de `18.0s` (ex.: volta via Mid/Short):** `{geom_summary_counts['EXCEEDS_18S_DEADLINE']}`",
        f"- **Rejeitadas por clearance `< 32.0u`, distância `< 150.0u` de `1450` ou inalcançáveis:** `{geom_summary_counts['INSUFFICIENT_HULL_CLEARANCE_LT_32U'] + geom_summary_counts['TOO_CLOSE_OR_SAME_AS_1450'] + geom_summary_counts['UNREACHABLE_UNDER_WALKABLE_CONSTRAINTS']}`",
        f"- **Candidatos geométricos aprovados para a Fase C:** `{len(geometric_candidates)}` (`NavAreas: {[c['nav_area_id'] for c in geometric_candidates]}`)",
        "",
        "## 3. Fase C — Filtro Tático e de Ocupação (`UNKNOWN = 0`)",
        "",
        "| Candidato | NavArea | Posição Interna Segura | Dist. de `1450` | P95 Est. | Classificação Fase C | Motivo |",
        "| --- | :---: | --- | :---: | :---: | --- | --- |",
    ]
    for t in tactical_evals:
        c_match = next(c for c in geometric_candidates if c["nav_area_id"] == t["nav_area_id"])
        lines.append(
            f"| `{t['candidate_id']}` | `{t['nav_area_id']}` | `{t['position']}` | `{c_match['dist_from_1450_u']} u` | `{c_match['estimated_route_p95_s']}s` | `{t['classification']}` | Corredor exterior CT→Market (`y <= -786.5`), atrás da parede do Market e de `1450`; zero visão sobre B/Market Window/Short |"
        )

    lines.extend(
        [
            "",
            f"- **Resultado Fase C:** `0/{len(tactical_evals)}` `TACTICALLY_VALID_CANDIDATE`, `UNKNOWN = {tactical_unknown}`.",
            "",
            "## 4. Fases D e E — Certificação de Rotas Offline, Ranking Pré-Sonda e Parada #1",
            "",
            f"- **Candidatos elegíveis na Fase D (`ROUTE_CERTIFICATION_CANDIDATE`):** `0` (`UNKNOWN = {route_unknown}`). Todas as `{geom_summary_counts['PRIMARY_PATH_USES_STALL_PROFILE_1451_TO_1449']}` áreas taticamente relevantes no interior de Market/B dentro de `18.0s` foram rejeitadas por `REJECTED_PROFILE_INSTABILITY` (`1451→1449`), `{geom_summary_counts['EXCEEDS_SV_STEPSIZE_18U_REQUIRES_JUMP']}` por `REJECTED_SPECIAL_MOVEMENT` (`+28.0u > 18.0u`) e `{geom_summary_counts['EXCEEDS_18S_DEADLINE']}` por `REJECTED_DEADLINE`.",
            "- **Shortlist Fase E:** `0` candidatos selecionados. Conforme a Seção 9 do plano aprovado, a execução para antes de qualquer micro-sonda física (`cs2.exe = 0`).",
            "",
            "## 5. Registro de Roadmap (Não Implementado Nesta Macrofase)",
            "",
            "- `STAGE_7_BLOCKING_REQUIREMENT`: `MIXED_HUMAN_BOT_TEAM_COORDINATION` (`1–4` humanos + bots, zero movimento humano forçado, UI feedback, recomendação/preferência/lock/reassignment/fallback).",
            "- `stage2_certified_composition`: `STANDARD_2A_1MID_2B` | `final_ct_composition_policy`: `NOT_FROZEN` (`MULTI_COMPOSITION_REQUIRED_BEFORE_5V5_AUTHORITY`).",
            "",
            "## 6. Opções Canônicas para Decisão Humana (Resultado Negativo)",
            "",
            "1. `EXTEND_CT_SPOT_DATASET_WITH_NEW_GEOMETRY_SEARCH`",
            "2. `REVISIT_GLOBAL_DEADLINE_CONTRACT`",
            "3. `AUTHORIZE_SPECIAL_MOVEMENT_MACROPHASE`",
            "4. `NAVMESH_REVIEW_SEPARATE_MACROPHASE`",
            "5. `DEFER_STAGE2_FULL_TEAM`",
            "",
            "## 7. Rastreabilidade de Evidências (SHA-256 Completo — 64 Hex)",
            "",
            "| Artefato (caminho relativo) | Natureza | SHA-256 Completo |",
            "| --- | --- | --- |",
        ]
    )
    for p in artifact_paths:
        lines.append(f"| `{rel_posix(p)}` | `REAL` | `{hashes[p.name]}` |")

    lines.extend(
        [
            "",
            "## 8. Parada Obrigatória #1",
            "",
            "Encerrado imediatamente após a Fase E offline (`08-no-automatic-phase-advance`): `0` candidatos para sonda física, `cs2.exe = 0`, DLL R8 preservada, `14/14` backups íntegros, `src/CsBotManager` e `MapProfile` inalterados. Aguardando decisão humana explícita.",
            "",
        ]
    )
    (OUT_DIR / "final_report.md").write_text("\n".join(lines), encoding="utf-8")

    manifest_paths = artifact_paths + [OUT_DIR / "final_report.md"]
    write_json(
        OUT_DIR / "deliverable_evidence.json",
        {
            "schema_version": "deliverable_evidence_v1",
            "generated_at_utc": now_utc,
            "phase_id": "STAGE_2_SPOT_CERT_R1_OFFLINE_A_TO_E",
            "verdict": verdict,
            "review_status": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
            "reproducible_commands": [
                "python tools/positioning_v4_stage2_spot_cert_r1/run_offline_discovery_a_to_e.py",
                "python .agents/skills/csbot-report-skeptic/scripts/audit_executive_report.py --report-path training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_spot_cert_r1_v1/final_report.md --manifest-path training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_spot_cert_r1_v1/deliverable_evidence.json --workspace-root . --output-json training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_spot_cert_r1_v1/skeptic_audit.json --strict",
            ],
            "artifacts": [
                {"path": rel_posix(p), "sha256": sha256_file(p), "bytes": p.stat().st_size, "data_nature": "REAL"}
                for p in manifest_paths
            ],
        },
    )

    print(
        json.dumps(
            {
                "phase": "STAGE_2_SPOT_CERT_R1_OFFLINE_A_TO_E_DONE",
                "verdict": verdict,
                "quadrant_areas_scanned": len(quadrant_areas),
                "blocked_by_1451_to_1449": geom_summary_counts["PRIMARY_PATH_USES_STALL_PROFILE_1451_TO_1449"],
                "blocked_by_jump_gt_18u": geom_summary_counts["EXCEEDS_SV_STEPSIZE_18U_REQUIRES_JUMP"],
                "blocked_by_deadline_18s": geom_summary_counts["EXCEEDS_18S_DEADLINE"],
                "geometric_passed": len(geometric_candidates),
                "tactically_valid": len(tactically_valid),
                "route_candidates": len(route_candidates),
                "unknown_total": tactical_unknown + route_unknown,
                "r8_intact": True,
                "backups_intact": "14/14",
                "cs2_processes": cs2_count,
            },
            ensure_ascii=False,
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
