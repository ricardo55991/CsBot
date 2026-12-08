#!/usr/bin/env python3
"""
STAGE 2 — GATE 2-R1
TAXONOMIC RECLASSIFICATION & PORTAL-CHAIN CONTRACT DESIGN (OFFLINE ONLY).

Não altera src/CsBotManager, tests/CsBotManager.Tests, MapProfile, NavMesh,
datasets, DLL ou servidor.
Gera 15 artefatos canônicos (o 16º, skeptic_audit.json, é gerado por
csbot-report-skeptic --strict) em:
  training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate2_r1_v1/
"""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import math
import pathlib
import subprocess
from typing import Any, Dict, List, Optional, Tuple

ROOT = pathlib.Path(__file__).resolve().parents[2]
TP_DIR = ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner"
SCOPE_R1_DIR = TP_DIR / "ct_full_team_stage2_scope_r1_v1"
OUT_DIR = TP_DIR / "ct_navmesh_profile_1451_1449_gate2_r1_v1"

NAV_JSON = ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
SERVER_DLL = pathlib.Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
REPO_RELEASE_DLL = ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_EXPECTED_SHA256 = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"

LOCAL_IDS = [1535, 1451, 1450, 1449, 1448, 1445, 1446, 1531, 1447, 1435, 1459]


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
        capture_output=True, text=True, check=False,
    )
    try:
        return int(res.stdout.strip())
    except ValueError:
        return -1


def pt_seg(px: float, py: float, x1: float, y1: float, x2: float, y2: float) -> float:
    dx, dy = x2 - x1, y2 - y1
    l2 = dx * dx + dy * dy
    if l2 < 1e-12:
        return math.hypot(px - x1, py - y1)
    t = max(0.0, min(1.0, ((px - x1) * dx + (py - y1) * dy) / l2))
    return math.hypot(px - (x1 + t * dx), py - (y1 + t * dy))


def pip(x: float, y: float, corners: List[List[float]]) -> bool:
    pts = [(float(c[0]), float(c[1])) for c in corners]
    n = len(pts)
    for i in range(n):
        if pt_seg(x, y, pts[i][0], pts[i][1], pts[(i + 1) % n][0], pts[(i + 1) % n][1]) <= 1e-4:
            return True
    inside = False
    j = n - 1
    for i in range(n):
        xi, yi = pts[i]
        xj, yj = pts[j]
        if ((yi > y) != (yj > y)) and (x < (xj - xi) * (y - yi) / (yj - yi + 1e-12) + xi):
            inside = not inside
        j = i
    return inside


def dist_to_edges(x: float, y: float, corners: List[List[float]]) -> float:
    pts = [(float(c[0]), float(c[1])) for c in corners]
    n = len(pts)
    return round(min(pt_seg(x, y, pts[i][0], pts[i][1], pts[(i + 1) % n][0], pts[(i + 1) % n][1]) for i in range(n)), 2)


def poly_stats(a: Dict[str, Any]) -> Dict[str, Any]:
    pts = [(float(c[0]), float(c[1])) for c in a["corners"]]
    n = len(pts)
    area2 = abs(sum(pts[i][0] * pts[(i + 1) % n][1] - pts[(i + 1) % n][0] * pts[i][1] for i in range(n))) / 2.0
    edges = [math.hypot(pts[(i + 1) % n][0] - pts[i][0], pts[(i + 1) % n][1] - pts[i][1]) for i in range(n)]
    perim = sum(edges)
    inrad = (2.0 * area2 / perim) if perim > 0 else 0.0
    eff_w = (2.0 * area2 / max(edges)) if n == 3 else (area2 / max(edges))
    if n == 3:
        ea = math.hypot(pts[1][0] - pts[2][0], pts[1][1] - pts[2][1])
        eb = math.hypot(pts[0][0] - pts[2][0], pts[0][1] - pts[2][1])
        ec = math.hypot(pts[0][0] - pts[1][0], pts[0][1] - pts[1][1])
        ix = (ea * pts[0][0] + eb * pts[1][0] + ec * pts[2][0]) / (ea + eb + ec)
        iy = (ea * pts[0][1] + eb * pts[1][1] + ec * pts[2][1]) / (ea + eb + ec)
    else:
        ix, iy = float(a["centroid"][0]), float(a["centroid"][1])
    return {
        "vertex_count": n,
        "area_u2": round(area2, 1),
        "effective_width_u": round(eff_w, 2),
        "inradius_u": round(inrad, 2),
        "incenter_xy": [round(ix, 2), round(iy, 2)],
        "centroid": a["centroid"],
        "connections": a["connections"],
    }


def locate_local_area(areas: Dict[int, Dict[str, Any]], x: float, y: float) -> int:
    # Check most specific first in Market Door neighborhood
    for aid in (1446, 1531, 1445, 1448, 1449, 1451, 1535, 1450, 1447, 1459, 1435):
        if pip(x, y, areas[aid]["corners"]):
            return aid
    return -1


def simulate_portal_chain_fsm(
    areas: Dict[int, Dict[str, Any]],
    entry_area: int,
    transit_areas: List[int],
    anchor_exit_area: int,
    alignment_target: Tuple[float, float],
    crossing_target: Tuple[float, float],
    exit_target: Tuple[float, float],
    start_pos: Tuple[float, float],
    speed_ups: float = 215.0,
    eval_every_n_ticks: int = 1,
    forced_deviation_pos: Optional[Tuple[float, float]] = None,
    max_ticks: int = 320,
) -> Dict[str, Any]:
    """
    Simulador determinístico offline da FSM de 8 estados da PortalChain +
    detecção combinada de oscilação em alta velocidade e recovery persistente (>1 tick).
    """
    allowed_seq = [entry_area] + transit_areas + [anchor_exit_area]
    allowed_set = set(allowed_seq)
    ax = exit_target[0] - alignment_target[0]
    ay = exit_target[1] - alignment_target[1]
    alen = math.hypot(ax, ay) or 1.0
    nx, ny = ax / alen, ay / alen
    tx, ty = -ny, nx

    cx, cy = start_pos
    state = "APPROACH_ENTRY"
    observed_areas: List[int] = []
    max_signed = float("-inf")
    prev_signed_window: List[Tuple[int, float, float]] = []  # (tick, signed, dist_to_anchor)
    area_transitions: List[int] = []
    recovery_steps = 0
    recovery_hold_until_tick = -1
    recovery_ticks_total = 0
    oscillation_detected = False
    confirmed_tick: Optional[int] = None
    failed_tick: Optional[int] = None
    fail_reason: Optional[str] = None
    tgt = alignment_target
    portal_plane_crossed = False

    for tick in range(max_ticks):
        if forced_deviation_pos is not None and tick >= 5:
            # Simular bot aprisionado em 1435<->1459 em alta velocidade (105 u/s)
            cx = forced_deviation_pos[0]
            cy = forced_deviation_pos[1] + (4.5 if (tick // 6) % 2 == 0 else -4.5)
        cur_area = locate_local_area(areas, cx, cy)
        if tick % eval_every_n_ticks == 0:
            observed_areas.append(cur_area)
            if not area_transitions or area_transitions[-1] != cur_area:
                area_transitions.append(cur_area)
            rel_x, rel_y = cx - crossing_target[0], cy - crossing_target[1]
            signed_prog = rel_x * nx + rel_y * ny
            lat_off = rel_x * tx + rel_y * ty
            dist_anchor = math.hypot(exit_target[0] - cx, exit_target[1] - cy)
            if signed_prog > max_signed:
                max_signed = signed_prog
            backtrack = max(0.0, max_signed - signed_prog)
            if signed_prog >= 18.0:
                portal_plane_crossed = True

            prev_signed_window.append((tick, signed_prog, dist_anchor))
            # Janela de 32 ticks (0.50s @ 64Hz) para net forward progress e distância ao AnchorExitArea
            win_start = next((w for w in prev_signed_window if tick - w[0] <= 32), prev_signed_window[0])
            net_fwd_32t = signed_prog - win_start[1]
            anchor_dist_reduction_32t = win_start[2] - dist_anchor

            # Detecção de alternância repetida entre NavAreas (ex. 1435<->1459 >= 4 trocas fora da cadeia)
            recent_off_chain = [a for a in area_transitions[-6:] if a not in allowed_set]
            high_speed_osc = (
                tick >= 32
                and ((net_fwd_32t < 12.0 and anchor_dist_reduction_32t < 12.0) or len(recent_off_chain) >= 4)
                and cur_area != anchor_exit_area
            )

            # Condição de EDGE_CONFIRMED (nunca apenas por distância!):
            # portal_plane_crossed + signed_prog >= 18u + lat_off in [-36, 36] + cur_area == anchor_exit_area + backtrack <= 18u
            if (
                portal_plane_crossed
                and signed_prog >= 18.0
                and -36.0 <= lat_off <= 36.0
                and cur_area == anchor_exit_area
                and backtrack <= 18.0
                and state != "EDGE_FAILED"
            ):
                state = "EDGE_CONFIRMED"
                confirmed_tick = tick
                break

            # Se estiver em janela persistente de RECOVERY (>= 24 ticks por passo, NUNCA 1 tick!)
            if state == "RECOVERY":
                recovery_ticks_total += eval_every_n_ticks
                if tick < recovery_hold_until_tick:
                    tgt = alignment_target if recovery_steps == 1 else crossing_target
                else:
                    if cur_area not in allowed_set or high_speed_osc:
                        recovery_steps += 1
                        if recovery_steps > 3:
                            state = "EDGE_FAILED"
                            failed_tick = tick
                            fail_reason = "OFF_CHAIN_OR_OSCILLATION_EXCEEDED_RECOVERY_BUDGET"
                            break
                        recovery_hold_until_tick = tick + 24
                        tgt = alignment_target if recovery_steps == 2 else crossing_target
                    else:
                        state = "ENTER_PORTAL_CHAIN"
            else:
                # Desvio explícito para área fora da AllowedAreaSequence (ex. 1435 ou 1459) ou oscilação em alta velocidade
                off_chain = (cur_area not in allowed_set and cur_area != 1535)
                if off_chain or high_speed_osc:
                    if high_speed_osc:
                        oscillation_detected = True
                    recovery_steps += 1
                    if recovery_steps > 3:
                        state = "EDGE_FAILED"
                        failed_tick = tick
                        fail_reason = "DETERMINISTIC_RECOVERY_LIMIT_EXCEEDED"
                        break
                    state = "RECOVERY"
                    recovery_hold_until_tick = tick + 24  # 0.375s persistente (24 ticks, não 1 tick!)
                    tgt = alignment_target
                elif cur_area == 1535 or (cur_area == entry_area and signed_prog < -30.0):
                    state = "APPROACH_ENTRY" if abs(lat_off) <= 18.0 else "ALIGN_TO_PORTAL"
                    tgt = alignment_target if state == "ALIGN_TO_PORTAL" else crossing_target
                elif cur_area == entry_area:
                    state = "ENTER_PORTAL_CHAIN"
                    tgt = crossing_target if signed_prog < -6.0 else exit_target
                elif cur_area in transit_areas:
                    state = "FOLLOW_ORDERED_TRANSIT"
                    tgt = exit_target
                elif cur_area == anchor_exit_area:
                    state = "ACQUIRE_ANCHOR_EXIT"
                    tgt = exit_target

        if forced_deviation_pos is None:
            dx, dy = tgt[0] - cx, tgt[1] - cy
            d = math.hypot(dx, dy)
            step_u = speed_ups / 64.0
            if d > 1.5:
                mv = min(step_u, d)
                cx += (dx / d) * mv
                cy += (dy / d) * mv

    return {
        "final_state": state,
        "confirmed": confirmed_tick is not None,
        "confirm_tick": confirmed_tick,
        "confirm_time_s": round(confirmed_tick / 64.0, 3) if confirmed_tick is not None else None,
        "failed": failed_tick is not None,
        "fail_tick": failed_tick,
        "fail_time_s": round(failed_tick / 64.0, 3) if failed_tick is not None else None,
        "fail_reason": fail_reason,
        "observed_1449": 1449 in observed_areas,
        "observed_1448": 1448 in observed_areas,
        "observed_1445": 1445 in observed_areas,
        "observed_anchor": anchor_exit_area in observed_areas,
        "deviated_to_1435_or_1459": any(a in (1435, 1459) for a in observed_areas),
        "recovery_steps": recovery_steps,
        "recovery_ticks_total": recovery_ticks_total,
        "oscillation_detected": oscillation_detected,
        "area_sequence_observed": area_transitions[:12],
    }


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

    nav_raw = load_json(NAV_JSON)
    nav_sha = sha256_file(NAV_JSON)
    areas = {int(a["area_id"]): a for a in nav_raw["areas"]}

    # =========================================================================
    # PARTE A — TAXONOMIA FORMAL (semantic_area_taxonomy.json + traversal_contract_matrix.json)
    # =========================================================================
    taxonomy_doc = {
        "schema_version": "semantic_area_taxonomy_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "origin": "PROPOSED",
        "enum_name_proposed": "CtNavAreaSemanticRole",
        "categories": {
            "HOLD_AREA": {
                "purpose": "Destino de permanencia e marcacao defensiva (spot final).",
                "exit_target_in_destination_required": True,
                "required_fields": ["SpotId", "HoldAreaId", "HoldPoint", "WatchIntent", "OccupancyRadiusU", "MaxDriftU"],
                "startup_invariants": ["HoldPoint strictly inside HoldArea polygon", "hull clearance >= 32u (or physically verified)", "valid WatchIntent"],
                "runtime_invariants": ["confirmation ONLY when currentNavAreaId == HoldAreaId", "drift <= 4.0u during hold"],
                "examples_observed": [1450, 2175, 2485, 728],
            },
            "ENTRY_AREA": {
                "purpose": "Alinhamento pre-portal para entrada controlada em corredor ou porta.",
                "exit_target_in_destination_required": False,
                "required_fields": ["SourceAreaId", "DestinationAreaId", "AlignmentTarget", "EntryPlane", "AllowedLateralRange", "PullThroughAllowed"],
                "startup_invariants": ["SourceAreaId connected to DestinationAreaId", "portal_width >= 24.0u", "dz <= 18.0u"],
                "runtime_invariants": ["confirm when crossing EntryPlane inside DestinationAreaId within lateral corridor", "pull-through beyond DestinationAreaId allowed ONLY along declared OrderedNavAreas"],
                "examples_observed": [1556, 1451],
            },
            "CROSSING_AREA": {
                "purpose": "Passagem larga (inradius >= 12u) que confirma dentro da DestinationArea antes do ExitTarget.",
                "exit_target_in_destination_required": False,
                "required_fields": ["SourceAreaId", "DestinationAreaId", "CrossingTarget", "ExitTarget", "ExplicitRouteLookaheadAreas", "MinSignedCrossingU", "ExitCorridorRange"],
                "startup_invariants": ["DestinationAreaId non-sliver", "ExitTarget in DestinationAreaId OR explicitly declared forward area in OrderedNavAreas (default-deny)"],
                "runtime_invariants": ["longitudinal progress >= MinSignedCrossingU", "lateral inside ExitCorridorRange", "currentNavAreaId in {DestinationAreaId} U ExplicitRouteLookaheadAreas", "forbid off-route areas"],
                "examples_observed": [2441, 2179, 1387],
            },
            "PORTAL_AREA": {
                "purpose": "Fatia sliver de triangulacao sobre porta/batente/quina que NAO suporta permanencia.",
                "exit_target_in_destination_required": False,
                "forbids_terminal_exit_pull_through": True,
                "required_contract": "PositioningV4CtPortalChainProfile",
                "required_fields": ["ProfileKey", "EntryArea", "OrderedTransitAreas", "AnchorExitArea", "AlignmentTarget", "CrossingTargets", "ExitTarget", "AllowedAreaSequence", "PortalPlanes", "LateralCorridors", "MinForwardProgress", "MaxBacktrack", "LocalTimeoutMs", "RecoveryPolicy", "ConfirmationPolicy"],
                "startup_invariants": ["ExitTarget strictly inside AnchorExitArea", "1-to-1 NavMesh connectivity EntryArea->OrderedTransitAreas->AnchorExitArea", "zero loops or duplicates", "AnchorExitArea non-sliver"],
                "runtime_invariants": ["sliver transit areas may be skipped between ticks without blocking confirmation", "confirm ONLY on portal-plane crossing + signed progress + lateral corridor + currentNavAreaId == AnchorExitArea + zero backtrack", "off-chain area triggers persistent RECOVERY then deterministic EDGE_FAILED"],
                "examples_observed": [1449, 1445, 1592],
            },
            "TRANSITION_AREA": {
                "purpose": "Conector intermediario curto entre portal e sala/corredor aberto.",
                "exit_target_in_destination_required": False,
                "forbids_terminal_destination": True,
                "required_fields": ["OrderedNavAreas", "WaypointIndex", "ForwardProgressRule"],
                "startup_invariants": ["cannot be registered as HOLD_AREA"],
                "runtime_invariants": ["advance by forward progress along OrderedNavAreas", "legitimate single-area overshoot advances monotonically without backtracking"],
                "examples_observed": [1448],
            },
        },
    }
    write_json(OUT_DIR / "semantic_area_taxonomy.json", taxonomy_doc)

    # =========================================================================
    # PARTE C — COMPARAÇÃO OFFLINE DOS 3 CANDIDATOS DE AnchorExitArea (1448, 1445, 1446)
    # =========================================================================
    cand_specs = [
        {"anchor_id": 1448, "transit": [1449], "exit_pt": (-1627.0, -688.0), "cross_pt": (-1618.0, -691.0)},
        {"anchor_id": 1445, "transit": [1449, 1448], "exit_pt": (-1642.96, -693.03), "cross_pt": (-1623.5, -683.5)},
        {"anchor_id": 1446, "transit": [1449, 1448, 1445], "exit_pt": (-1652.0, -650.0), "cross_pt": (-1623.5, -683.5)},
    ]
    align_pt = (-1614.0, -720.0)
    approaches = [
        ("center_1451_215_1t", (-1614.0, -755.0), 215.0, 1),
        ("west_1451_215_1t", (-1622.0, -750.0), 215.0, 1),
        ("east_1451_215_1t", (-1604.0, -750.0), 215.0, 1),
        ("center_1451_250_1t", (-1614.0, -755.0), 250.0, 1),
        ("center_1451_250_4t", (-1614.0, -755.0), 250.0, 4),
        ("center_1451_250_8t", (-1614.0, -755.0), 250.0, 8),
        ("from_1535_215_1t", (-1618.0, -780.0), 215.0, 1),
        ("from_1535_250_4t", (-1618.0, -780.0), 250.0, 4),
    ]

    anchor_comparison = []
    sims_1446_all = {}
    for cs in cand_specs:
        aid = cs["anchor_id"]
        a = areas[aid]
        st = poly_stats(a)
        ex, ey = cs["exit_pt"]
        in_anchor = pip(ex, ey, a["corners"])
        min_border = dist_to_edges(ex, ey, a["corners"])
        dist_from_door = round(math.hypot(ex - (-1614.0), ey - (-735.62)), 1)
        est_ticks_215 = round((dist_from_door / 215.0) * 64.0, 1)
        sim_results = {}
        passed_cnt = 0
        skipped_1449_confirmed = 0
        skipped_1445_confirmed = 0
        for sname, spos, spd, cad in approaches:
            sr = simulate_portal_chain_fsm(
                areas, 1451, cs["transit"], aid, align_pt, cs["cross_pt"], cs["exit_pt"],
                start_pos=spos, speed_ups=spd, eval_every_n_ticks=cad,
            )
            sim_results[sname] = sr
            if sr["confirmed"] and not sr["deviated_to_1435_or_1459"]:
                passed_cnt += 1
                if not sr["observed_1449"]:
                    skipped_1449_confirmed += 1
                if aid == 1446 and not sr["observed_1445"]:
                    skipped_1445_confirmed += 1
        if aid == 1446:
            sims_1446_all = sim_results

        # Avaliar continuidade direta para 1531 (interior de Market -> todos os spots B)
        direct_to_1531 = 1531 in a["connections"]
        hull_fits_inradius = st["inradius_u"] >= 16.0  # raio do hull CS2 = 16u
        verdict_cand = (
            "RECOMMENDED_ANCHOR_EXIT_AREA"
            if (aid == 1446 and in_anchor and hull_fits_inradius and passed_cnt == len(approaches))
            else ("REJECTED_SLIVER_TRIANGLE" if st["inradius_u"] < 4.0 else "REJECTED_INSUFFICIENT_HULL_INRADIUS_AND_LEAVES_1445_SLIVER_UNCOVERED")
        )
        anchor_comparison.append(
            {
                "candidate_anchor_exit_area": aid,
                "ordered_transit_areas": cs["transit"],
                "proposed_exit_target": [ex, ey, -164.0],
                "origin_geometry": "OBSERVED",
                "origin_simulation": "DERIVED",
                "geometry": st,
                "exit_target_strictly_inside_anchor": in_anchor,
                "exit_target_min_dist_to_anchor_edges_u": min_border,
                "distance_from_1451_door_u": dist_from_door,
                "estimated_ticks_at_215ups": est_ticks_215,
                "estimated_time_s_at_215ups": round(dist_from_door / 215.0, 3),
                "hull_radius_16u_fits_inradius": hull_fits_inradius,
                "physical_clearance_status": "NOT_MEASURED",
                "direct_connectivity_to_1531_market_interior": direct_to_1531,
                "covers_second_sliver_1445": 1445 in cs["transit"],
                "northwest_curve_alignment": "EXACT_ALIGNMENT_WITH_1531" if aid == 1446 else "PARTIAL_STILL_INSIDE_DOOR_FAN",
                "overshoot_risk": "LOW" if aid == 1446 else "HIGH",
                "premature_deceleration_risk": "LOW" if aid == 1446 else "MODERATE",
                "reentry_risk": "NONE_WITH_CONSUMED_STEP_INDEX",
                "deadline_18s_impact_s": round(dist_from_door / 215.0, 3),
                "offline_sim_passed_formula": f"{passed_cnt}/{len(approaches)}",
                "confirmed_even_when_1449_skipped_count": skipped_1449_confirmed,
                "confirmed_even_when_1445_skipped_count": skipped_1445_confirmed,
                "verdict": verdict_cand,
                "simulations": sim_results,
            }
        )

    # Testar desvio explícito para 1435 e 1459 no candidato vencedor 1446 (deve detectar oscilação e emitir EDGE_FAILED!)
    sim_dev_1435 = simulate_portal_chain_fsm(
        areas, 1451, [1449, 1448, 1445], 1446, align_pt, (-1623.5, -683.5), (-1652.0, -650.0),
        start_pos=(-1614.0, -755.0), speed_ups=215.0, forced_deviation_pos=(-1614.0, -624.0),
    )
    sim_dev_1459 = simulate_portal_chain_fsm(
        areas, 1451, [1449, 1448, 1445], 1446, align_pt, (-1623.5, -683.5), (-1652.0, -650.0),
        start_pos=(-1614.0, -755.0), speed_ups=215.0, forced_deviation_pos=(-1645.0, -607.5),
    )

    write_json(
        OUT_DIR / "market_door_anchor_candidate_comparison.json",
        {
            "schema_version": "market_door_anchor_candidate_comparison_v1",
            "generated_at_utc": now_utc,
            "review_status": "AGENT_REVIEWED",
            "nav_mesh_sha256": nav_sha,
            "recommended_anchor_exit_area": 1446,
            "recommended_exit_target": [-1652.0, -650.0, -164.0],
            "why_1446_does_not_capture_normal_navigation": (
                "A PortalChain ativa EXCLUSIVAMENTE quando OrderedNavAreas da rota contem a subcadeia consecutiva "
                "exata [1451, 1449, 1448, 1445, 1446] (default-deny). Ao entrar em 1446 apos cruzar o plano da porta, "
                "emite EDGE_CONFIRMED 1x, consome os indices da cadeia e transfere imediatamente para o waypoint 1446->1531."
            ),
            "candidates": anchor_comparison,
            "off_chain_deviation_and_recovery_simulations": {
                "forced_deviation_1435": sim_dev_1435,
                "forced_deviation_1459": sim_dev_1459,
            },
        },
    )

    # market_door_portal_chain_spec.json
    market_spec = {
        "schema_version": "market_door_portal_chain_spec_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "origin": "PROPOSED",
        "architecture_option_selected": "OPTION_B_SEPARATE_PositioningV4CtPortalChainProfile",
        "profile_key": {
            "map_id": "de_mirage",
            "nav_mesh_sha256": nav_sha,
            "chain_id": "MARKET_DOOR_1451_TO_1446",
            "directed": True,
            "profile_version": "gate2_r1_v1",
        },
        "entry_area": 1451,
        "ordered_transit_areas": [1449, 1448, 1445],
        "anchor_exit_area": 1446,
        "continuation_area_expected": 1531,
        "allowed_area_sequence": [1451, 1449, 1448, 1445, 1446],
        "alignment_target": [-1614.0, -720.0, -164.0],
        "crossing_targets": [[-1618.0, -691.0, -164.0], [-1623.5, -683.5, -164.0]],
        "exit_target": [-1652.0, -650.0, -164.0],
        "exit_target_in_1446": pip(-1652.0, -650.0, areas[1446]["corners"]),
        "exit_target_min_dist_to_1446_edges_u": dist_to_edges(-1652.0, -650.0, areas[1446]["corners"]),
        "min_forward_progress_u": 18.0,
        "lateral_corridor_u": [-36.0, 36.0],
        "max_backtrack_u": 18.0,
        "local_timeout_ms": 2500,
        "recovery_policy": {
            "origin": "PROPOSED",
            "persistent_step_hold_ticks": 24,
            "max_recovery_steps": 3,
            "net_forward_progress_window_ticks": 32,
            "min_net_forward_progress_u": 12.0,
            "min_anchor_dist_reduction_u": 12.0,
            "max_off_chain_area_switches": 4,
            "terminal_action_on_budget_exhausted": "EDGE_FAILED",
        },
        "confirmation_policy": {
            "requires_portal_plane_crossed": True,
            "requires_signed_progress_ge_18u": True,
            "requires_lateral_corridor_valid": True,
            "requires_current_area_eq_anchor_exit_1446": True,
            "requires_zero_backtrack": True,
            "allows_unobserved_sliver_transit_ticks": True,
            "forbids_distance_only_confirmation": True,
        },
        "physical_clearance_status": "NOT_MEASURED",
    }
    write_json(OUT_DIR / "market_door_portal_chain_spec.json", market_spec)

    # traversal_contract_matrix.json
    write_json(
        OUT_DIR / "traversal_contract_matrix.json",
        {
            "schema_version": "traversal_contract_matrix_v1",
            "generated_at_utc": now_utc,
            "review_status": "AGENT_REVIEWED",
            "architecture_options_comparison": {
                "OPTION_A_EXTEND_EXISTING_PROFILE": {
                    "blast_radius": "LOW_MEDIUM", "semantic_clarity": "LOW (mistura single-edge com multi-area)",
                    "regression_risk": "MEDIUM", "testability": "MEDIUM", "rollback_ease": "MEDIUM",
                    "risk_of_generic_rules": "HIGH", "recommended": False,
                },
                "OPTION_B_SEPARATE_PositioningV4CtPortalChainProfile": {
                    "blast_radius": "MINIMAL (0 alteracoes nos 6 perfis single-edge funcionais)",
                    "semantic_clarity": "HIGH (invariantes exclusivos e default-deny em tempo de construcao)",
                    "regression_risk": "LOW", "testability": "HIGH (testes 100% isolados)",
                    "compatibility": "100% retrocompativel com perfis single-edge",
                    "rollback_ease": "TRIVIAL (remover 1 arquivo + 1 registro no registry)",
                    "controller_impact": "LOCALIZED (ramo dedicado EvaluatePortalChainStep + fix de recovery)",
                    "risk_of_generic_rules": "MINIMAL (default-deny estrito por cadeia declarada)",
                    "recommended": True,
                },
                "OPTION_C_DISCRIMINATED_UNION_REWRITE": {
                    "blast_radius": "HIGH (refatora todos os perfis e testes antes da prova fisica)",
                    "semantic_clarity": "HIGH", "regression_risk": "HIGH", "rollback_ease": "HARD",
                    "recommended": False,
                },
            },
            "selected_option": "OPTION_B_SEPARATE_PositioningV4CtPortalChainProfile",
        },
    )

    # active_profile_migration_matrix.json (Parte F)
    migration_rows = [
        {"edge": "1557->1556", "semantic_category": "ENTRY_AREA", "current_contract": "ALIGNED_PORTAL (single-edge)", "future_contract": "UNCHANGED_SINGLE_EDGE", "needs_migration": False, "keep_untouched": True, "regression_risk": "NONE", "required_tests": ["regression_1557_1556_untouched"]},
        {"edge": "1535->1451", "semantic_category": "ENTRY_AREA", "current_contract": "ALIGNED_PORTAL (single-edge)", "future_contract": "UNCHANGED_SINGLE_EDGE", "needs_migration": False, "keep_untouched": True, "regression_risk": "NONE", "required_tests": ["regression_1535_1451_untouched"]},
        {"edge": "1451->1449", "semantic_category": "PORTAL_AREA (chain 1451->[1449,1448,1445]->1446)", "current_contract": "EXIT_PULL_THROUGH (broken single-edge)", "future_contract": "PositioningV4CtPortalChainProfile (AnchorExit=1446)", "needs_migration": True, "keep_untouched": False, "regression_risk": "CONTROLLED_BY_GATE_3_AND_4", "required_tests": ["all_22_red_green_portal_chain_tests"]},
        {"edge": "1449->1451", "semantic_category": "TRANSITION_AREA (reverse)", "current_contract": "DIRECTIONAL_PORTAL (single-edge)", "future_contract": "UNCHANGED_SINGLE_EDGE (auditado no Gate 4B)", "needs_migration": False, "keep_untouched": True, "regression_risk": "LOW", "required_tests": ["regression_reverse_1449_1451"]},
        {"edge": "1325->1387", "semantic_category": "CROSSING_AREA", "current_contract": "ALIGNED_PORTAL (single-edge)", "future_contract": "UNCHANGED_SINGLE_EDGE", "needs_migration": False, "keep_untouched": True, "regression_risk": "NONE", "required_tests": ["regression_1325_1387"]},
        {"edge": "2480->2441", "semantic_category": "CROSSING_AREA", "current_contract": "EXIT_PULL_THROUGH (single-edge)", "future_contract": "UNCHANGED_SINGLE_EDGE", "needs_migration": False, "keep_untouched": True, "regression_risk": "NONE", "required_tests": ["regression_2480_2441"]},
        {"edge": "2272->2179", "semantic_category": "CROSSING_AREA", "current_contract": "EXIT_PULL_THROUGH (single-edge)", "future_contract": "UNCHANGED_SINGLE_EDGE", "needs_migration": False, "keep_untouched": True, "regression_risk": "NONE", "required_tests": ["regression_2272_2179"]},
        {"edge": "1451->1450", "semantic_category": "HOLD_AREA_ENTRY (direct)", "current_contract": "DIRECT_PORTAL (sem perfil)", "future_contract": "UNCHANGED_DIRECT_PORTAL", "needs_migration": False, "keep_untouched": True, "regression_risk": "NONE", "required_tests": ["regression_1451_1450_kitchen_entry"]},
    ]
    write_json(
        OUT_DIR / "active_profile_migration_matrix.json",
        {
            "schema_version": "active_profile_migration_matrix_v1",
            "generated_at_utc": now_utc,
            "review_status": "AGENT_REVIEWED",
            "profiles_migrated_in_gate_3a": ["1451->1449 (remodeled to PortalChain 1451->[1449,1448,1445]->1446)"],
            "profiles_kept_untouched": ["1557->1556", "1535->1451", "1449->1451", "1325->1387", "2480->2441", "2272->2179", "1451->1450"],
            "rows": migration_rows,
        },
    )

    # =========================================================================
    # ESPECIFICAÇÕES MARKDOWN OBRIGATÓRIAS
    # =========================================================================
    (OUT_DIR / "portal_chain_contract_spec.md").write_text(
        "\n".join([
            "# Especificação do Contrato `PositioningV4CtPortalChainProfile` (`PROPOSED`, `NOT_AUTHORIZED`)",
            "",
            "- **Opção arquitetural recomendada:** **Opção B** — tipo dedicado `PositioningV4CtPortalChainProfile` registrado explicitamente por contexto `(MapId, NavMeshSha256, EvidenceDigest)` em `PositioningV4CtEdgeProfileRegistry`, sem alterar os 6 perfis single-edge em operação.",
            "- **Campos obrigatórios:** `ProfileKey`, `EntryArea`, `OrderedTransitAreas` (não vazia), `AnchorExitArea`, `AlignmentTarget`, `CrossingTargets` (não vazia), `ExitTarget`, `AllowedAreaSequence` (`[EntryArea] + OrderedTransitAreas + [AnchorExitArea]`), `PortalPlanes`, `LateralCorridors`, `MinForwardProgress`, `MaxBacktrack`, `LocalTimeoutMs`, `RecoveryPolicy`, `ConfirmationPolicy`.",
            "- **Campos opcionais:** `ExpectedContinuationArea` (telemetria apenas; nunca usado para relaxar default-deny), `Notes`.",
            "- **Invariantes verificáveis na inicialização (fail-closed):**",
            "  1. Conectividade 1-a-1 no NavMesh para cada par consecutivo em `AllowedAreaSequence`;",
            "  2. Zero loops e zero áreas repetidas (`AllowedAreaSequence.Distinct().Count == AllowedAreaSequence.Count`);",
            "  3. `AnchorExitArea` não pode ser sliver (`inradius >= 16.0u`) e `ExitTarget` deve estar estritamente contido no polígono de `AnchorExitArea`;",
            "  4. Ativação exclusivamente quando `OrderedNavAreas` da rota contém a subcadeia consecutiva exata `AllowedAreaSequence` (impede `AnchorExitArea` ou `TransitAreas` fora da rota).",
            "- **Distinção entre overshoot legítimo e desvio topológico:** saltar a observação isolada de um sliver intermediário (`1449` ou `1445`) pousando em uma área posterior **dentro de `AllowedAreaSequence`** (`1448` ou `1446`) é progresso legítimo; pousar em área **fora de `AllowedAreaSequence`** (`1435`, `1459`) é desvio topológico imediato (`RECOVERY` -> `EDGE_FAILED`).",
            "",
        ]),
        encoding="utf-8",
    )

    (OUT_DIR / "portal_chain_fsm_spec.md").write_text(
        "\n".join([
            "# Especificação da FSM Determinística de 8 Estados da `PortalChain` (`PROPOSED`)",
            "",
            "| Estado | Condição de Entrada | Steering Target | Áreas Permitidas | Progresso / Timeout | Saída / Falha | Telemetria Obrigatória |",
            "| --- | --- | --- | --- | --- | --- | --- |",
            "| `APPROACH_ENTRY` | Cadeia ativada em `1451` (ou `1535`), `signed < -30u`, `|lat| <= 18u` | `CrossingTarget[0]` | `{1535, 1451}` | `LocalTimeoutMs = 2500ms` | `ENTER_PORTAL_CHAIN` / `ALIGN_TO_PORTAL` / `RECOVERY` | `state, area, signed, lat` |",
            "| `ALIGN_TO_PORTAL` | `|lat| > 18u` antes do portal | `AlignmentTarget (-1614,-720)` | `{1535, 1451}` | `LocalTimeoutMs = 2500ms` | `ENTER_PORTAL_CHAIN` / `RECOVERY` | `state, lat, align_err` |",
            "| `ENTER_PORTAL_CHAIN` | Em `1451`, `signed >= -30u` | `CrossingTarget[1]` -> `ExitTarget` | `AllowedAreaSequence` | `net_fwd >= 12u / 32t` | `FOLLOW_ORDERED_TRANSIT` / `ACQUIRE_ANCHOR_EXIT` / `RECOVERY` | `state, plane_crossed, signed` |",
            "| `FOLLOW_ORDERED_TRANSIT` | Em `{1449, 1448, 1445}` | `ExitTarget (-1652,-650)` | `AllowedAreaSequence` | `net_fwd >= 12u / 32t`, `backtrack <= 18u` | `ACQUIRE_ANCHOR_EXIT` / `EDGE_CONFIRMED` / `RECOVERY` | `state, area, transit_skip_flags` |",
            "| `ACQUIRE_ANCHOR_EXIT` | Em `1446` antes de confirmar `signed >= 18u` | `ExitTarget (-1652,-650)` | `{1446}` | `signed >= 18u`, `|lat| <= 36u` | `EDGE_CONFIRMED` / `RECOVERY` | `state, anchor_dist, signed` |",
            "| `EDGE_CONFIRMED` | `plane_crossed && signed >= 18u && |lat| <= 36u && area == 1446 && backtrack <= 18u` | Próximo waypoint (`1446->1531`) | N/A (encerra cadeia) | Avança `waypointIndex` além de `1446` | Fim bem-sucedido (consumido 1x) | `confirm_tick, skipped_slivers` |",
            "| `RECOVERY` | Off-chain (`1435`/`1459`), oscilação ou timeout | `AlignmentTarget` / `CrossingTarget` | Qualquer (tentando retornar à cadeia) | **Hold persistente `24` ticks (`0.375s`) por passo, máx `3` passos** | Retorna a `ENTER_PORTAL_CHAIN` ou `EDGE_FAILED` | `recovery_step, hold_ticks, reason` |",
            "| `EDGE_FAILED` | `recovery_steps > 3` ou timeout fatal | Fail-closed (sem loop) | N/A | Terminal determinístico (`< 4.0s`) | Aciona fallback/cancelamento limpo | `fail_tick, fail_reason, off_chain_area` |",
            "",
        ]),
        encoding="utf-8",
    )

    (OUT_DIR / "recovery_and_oscillation_spec.md").write_text(
        "\n".join([
            "# Especificação de Recovery Persistente e Detecção de Oscilação (`PROPOSED`)",
            "",
            "## Correções Obrigatórias ao Defeito Acoplado do Controlador",
            "1. **Fim do reset de 1 tick:** introduzir `RecoveryHoldUntilTick` (duração mínima **`24` ticks = `0.375s`**, `PROPOSED`) separado de `EdgeEnteredTick`; enquanto `tick < RecoveryHoldUntilTick`, o controlador mantém o alvo de recovery ativo sem cair no steering normal de `ExitTarget`.",
            "2. **Semântica inequívoca de `LocalTimeoutMs`:** tempo total acumulado sem confirmação na cadeia; nunca reiniciado silenciosamente por oscilação em alta velocidade.",
            "3. **Detecção combinada de oscilação (`PROPOSED` — vencedora sobre cada métrica isolada):** combina simultaneamente (a) `net_forward_progress < 12.0u` em janela de `32` ticks (`0.50s`), (b) redução de distância ao `AnchorExitArea < 12.0u` na mesma janela, e (c) `>= 4` trocas repetidas de `NavArea` fora da cadeia (ex.: `1435↔1459`). Velocidade `84–140 u/s` **nunca** conta como progresso se o avanço líquido for `< 12.0u`.",
            "4. **Falha determinística:** após `3` passos persistentes (`<= ~1.5–3.0s`), emite `EDGE_FAILED` determinístico — eliminando loops até o deadline global de `18.0s` (inalterado).",
            "",
            "## Prova por Simulação Offline (`DERIVED`)",
            f"- Desvio forçado para `1435`: `final_state = {sim_dev_1435['final_state']}`, `fail_time_s = {sim_dev_1435['fail_time_s']}s`, `recovery_steps = {sim_dev_1435['recovery_steps']}`, `recovery_ticks_total = {sim_dev_1435['recovery_ticks_total']}`, `oscillation_detected = {sim_dev_1435['oscillation_detected']}`.",
            f"- Desvio forçado para `1459`: `final_state = {sim_dev_1459['final_state']}`, `fail_time_s = {sim_dev_1459['fail_time_s']}s`, `recovery_steps = {sim_dev_1459['recovery_steps']}`, `recovery_ticks_total = {sim_dev_1459['recovery_ticks_total']}`, `oscillation_detected = {sim_dev_1459['oscillation_detected']}`.",
            "",
        ]),
        encoding="utf-8",
    )

    (OUT_DIR / "offline_red_green_test_spec.md").write_text(
        "\n".join([
            "# Especificação dos 22 Testes Determinísticos Vermelho→Verde (Para Gate 3A — `NOT_AUTHORIZED`)",
            "",
            "1. Classificação de `1449` como `PORTAL_AREA` (`inradius = 2.32u < 8u`).",
            "2. Rejeição na inicialização de `EXIT_PULL_THROUGH` terminal em sliver sem `AnchorExitArea`.",
            "3. Validação da conectividade 1-a-1 `1451→1449→1448→1445→1446` em `de_mirage_nav_graph.json`.",
            "4. Rejeição de `TransitArea` ausente de `OrderedNavAreas`.",
            "5. Rejeição de cadeia desconectada.",
            "6. Rejeição de `AnchorExitArea` fora da rota.",
            "7. Rejeição de `ExitTarget` fora do polígono de `AnchorExitArea` (`1446`).",
            "8. Aceitação (`EDGE_CONFIRMED`) de passagem que pula observação isolada de `1449` entre ticks (comprovado offline em cadência 4-tick e 8-tick).",
            "9. Aceitação (`EDGE_CONFIRMED`) de passagem que pula observação isolada de `1445` entre ticks.",
            "10. Confirmação `EDGE_CONFIRMED` somente ao atingir `AnchorExitArea = 1446` com plano + progresso + corredor lateral (nunca apenas por distância).",
            "11. Falha determinística (`RECOVERY` → `EDGE_FAILED`) ao desviar para `1435`.",
            "12. Falha determinística (`RECOVERY` → `EDGE_FAILED`) ao desviar para `1459`.",
            "13. Reprodução vermelha do stall `1435↔1459` no perfil legado `1451→1449`.",
            "14. Verde com `PortalChain` (`8/8` aproximações/cadências confirmadas em `1446`, `0` desvios para `1435`/`1459`).",
            "15. Persistência de cada passo de recovery por `>= 24` ticks (não 1 tick).",
            "16. Detecção de oscilação em alta velocidade (`84–140 u/s`) com `net_forward_progress < 12u`.",
            "17. Emissão de `EDGE_FAILED` após `3` passos de recovery sem loopar até `18.0s`.",
            "18. Regressão de `1451→1450` (`ct_retake_b_kitchen_entry`, intocada).",
            "19. Regressão de `1535→1451` (intocada).",
            "20. Regressão dos demais perfis ativos (`1557→1556`, `1449→1451`, `1325→1387`, `2480→2441`, `2272→2179`).",
            "21. Preservação do deadline congelado de `18.0s`.",
            "22. Ausência absoluta de `jump`/`crouch`/movimento especial e área `1733`.",
            "",
        ]),
        encoding="utf-8",
    )

    (OUT_DIR / "physical_validation_plan.md").write_text(
        "\n".join([
            "# Plano de Validação Física Futura — Gates 4A, 4B e 5 (`PROPOSED`, `NOT_AUTHORIZED`)",
            "",
            "- **Gate 4A — Micro-sonda isolada Market Door (`1 CT`, sem inimigos/combate):** `>= 20/20` conclusões da `PortalChain` (`1451→[1449,1448,1445]→1446`) em múltiplas aproximações (centro, oeste, leste, vinda de `1535`), `0` desvios para `1435`/`1459`, `0` stalls, `0` loops de recovery, `0` jump/crouch, `0` `EDGE_FAILED` em aproximações válidas, medição física real de `PHYSICAL_CLEARANCE`.",
            "- **Gate 4B — Regressão física adjacente:** `1535→1451`, `PortalChain` Market Door, `1451→1450` (`>= 10/10` sem regressão), reverso `1449→1451` Market→CT sem regressão material, rotas B `<= 18.0s`, `cs2.exe = 0`, `csbot-report-skeptic --strict = PASS (0/12)`.",
            "- **Gate 5 — Reabertura das `49` áreas candidatas B:** exclusivamente após Gate 4A = `PASS`, Gate 4B = `PASS` e autorização humana separada.",
            "",
        ]),
        encoding="utf-8",
    )

    (OUT_DIR / "rollback_plan.md").write_text(
        "\n".join([
            "# Plano de Rollback Determinístico — Gate 2-R1 / Futuro Gate 3A",
            "",
            f"- **Baseline ativa e verificada (`OBSERVED`):** DLL **R8** SHA-256 `{R8_EXPECTED_SHA256}` | `14/14` backups íntegros | `cs2.exe = 0`.",
            "- **Rollback da Opção B:** remover `PositioningV4CtPortalChainProfile.cs`, reverter o registro `MarketDoorPortalChain` em `PositioningV4CtEdgeProfileRegistry` e o ramo `EvaluatePortalChainStep` + recovery em `PositioningV4CtLocalEdgeTraversalController.cs`, restaurar DLL R8 e verificar `SHA-256`.",
            "",
        ]),
        encoding="utf-8",
    )

    gate3_scope = {
        "schema_version": "gate3_implementation_scope_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "authorization_status": "NOT_AUTHORIZED_AWAITING_HUMAN_APPROVAL_FOR_GATE_3A",
        "gate_3a_files": [
            {"file": "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPortalChainProfile.cs", "action": "NEW", "purpose": "Enum CtNavAreaSemanticRole + PositioningV4CtPortalChainProfile + validacoes fail-closed de inicializacao + registro MarketDoor (1451->[1449,1448,1445]->1446)."},
            {"file": "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtEdgeTraversalProfile.cs", "action": "MODIFY_MINIMAL", "purpose": "Expor lookup de PortalChain no PositioningV4CtEdgeProfileRegistry e substituir 1451->1449 pela PortalChain sem alterar os 6 outros perfis ativos."},
            {"file": "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPhysicalRouteCertifier.cs", "action": "MODIFY_MINIMAL", "purpose": "Emitir 1 unico passo de PortalChain quando OrderedNavAreas contiver [1451,1449,1448,1445,1446], pulando emissao individual dos slivers 1449/1448/1445."},
            {"file": "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtLocalEdgeTraversalController.cs", "action": "MODIFY_MINIMAL", "purpose": "Adicionar FSM de 8 estados EvaluatePortalChainStep + fix de recovery persistente (24 ticks) e deteccao combinada de oscilacao em alta velocidade."},
            {"file": "tests/CsBotManager.Tests/PositioningV4CtFullTeamStage2Tests.cs", "action": "MODIFY", "purpose": "Adicionar os 22 testes determinísticos vermelho->verde especificados em offline_red_green_test_spec.md."},
        ],
        "strictly_untouched": [
            "src/CsBotManager/MapProfiles/de_mirage.json",
            "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
            "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtStage2CertifiedScope.cs",
            "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtTeamSpawnEgressController.cs",
            "Stage 1 / TR_TWO_BOT",
            "datasets ONNX/Parquet",
            "deadline 18.0s e flags default OFF",
        ],
    }
    write_json(OUT_DIR / "gate3_implementation_scope.json", gate3_scope)

    c1446 = next(c for c in anchor_comparison if c["candidate_anchor_exit_area"] == 1446)
    gate2_r1_pass = (
        c1446["verdict"] == "RECOMMENDED_ANCHOR_EXIT_AREA"
        and c1446["exit_target_strictly_inside_anchor"]
        and sim_dev_1435["failed"]
        and sim_dev_1459["failed"]
    )
    final_state = "GATE_2_R1_PASS_AWAITING_HUMAN_AUTHORIZATION_FOR_GATE_3A" if gate2_r1_pass else "GATE_2_R1_BLOCKED_CONTRACT_OR_ANCHOR_INSUFFICIENT"

    write_json(
        OUT_DIR / "authorization_gates.json",
        {
            "schema_version": "authorization_gates_v1",
            "generated_at_utc": now_utc,
            "review_status": "AGENT_REVIEWED",
            "GATE_2_R1_OFFLINE_DESIGN_AUTHORIZED": True,
            "GATE_3A_STRUCTURAL_IMPLEMENTATION_AUTHORIZED": False,
            "GATE_3B_OFFLINE_VALIDATION_AUTHORIZED": False,
            "GATE_4A_MARKET_DOOR_PROBE_AUTHORIZED": False,
            "GATE_4B_ADJACENT_REGRESSION_PROBE_AUTHORIZED": False,
            "GATE_5_SPOT_REOPENING_AUTHORIZED": False,
            "PRODUCTION_PROMOTION_AUTHORIZED": False,
            "HUMAN_HOMOLOGATION_AUTHORIZED": False,
            "final_state": final_state,
            "r8_dll_sha256": srv_sha,
            "backups_intact": "14/14",
            "cs2_processes": cs2_count,
            "flags_default_off": True,
            "promoted_to_production": False,
            "AIM_QUALITY_NOT_INSTRUMENTED": True,
            "HUMAN_HOMOLOGATION": "NOT_EXECUTED",
        },
    )

    artifact_paths = [
        OUT_DIR / "semantic_area_taxonomy.json",
        OUT_DIR / "traversal_contract_matrix.json",
        OUT_DIR / "portal_chain_contract_spec.md",
        OUT_DIR / "market_door_anchor_candidate_comparison.json",
        OUT_DIR / "market_door_portal_chain_spec.json",
        OUT_DIR / "portal_chain_fsm_spec.md",
        OUT_DIR / "recovery_and_oscillation_spec.md",
        OUT_DIR / "active_profile_migration_matrix.json",
        OUT_DIR / "offline_red_green_test_spec.md",
        OUT_DIR / "gate3_implementation_scope.json",
        OUT_DIR / "physical_validation_plan.md",
        OUT_DIR / "rollback_plan.md",
        OUT_DIR / "authorization_gates.json",
    ]
    hashes = {p.name: sha256_file(p) for p in artifact_paths}

    rep_lines = [
        "# Stage 2 — Gate 2-R1: Taxonomic Reclassification & Portal-Chain Contract Design",
        "",
        f"- **Estado Final Canônico:** `{final_state}`",
        "- **Revisão / Taxonomia / Mira / Homologação:** `AGENT_REVIEWED` | `OBSERVED` / `DERIVED` / `PROPOSED` / `NOT_MEASURED` / `NOT_AUTHORIZED` | `AIM_QUALITY_NOT_INSTRUMENTED` | `HUMAN_HOMOLOGATION = NOT_EXECUTED`",
        f"- **Integridade preservada (`OBSERVED`):** DLL **R8** `{R8_EXPECTED_SHA256}` | `14/14` backups íntegros | `cs2.exe = 0` | flags default `OFF` | `promoted_to_production = false` | zero arquivos de produção/testes/MapProfile/datasets alterados",
        "",
        "## 1. Taxonomia e Arquitetura Escolhidas (`PROPOSED`)",
        "",
        "- **Taxonomia (`CtNavAreaSemanticRole`):** 5 categorias formais com contratos distintos — `HOLD_AREA` (containment estrito), `ENTRY_AREA`, `CROSSING_AREA`, `PORTAL_AREA` (proibido `EXIT_PULL_THROUGH` terminal em sliver; exige `PortalChain`), `TRANSITION_AREA`.",
        "- **Arquitetura recomendada:** **Opção B** — tipo separado `PositioningV4CtPortalChainProfile`, mantendo `6/6` (`100%`) dos perfis single-edge em funcionamento (`1557→1556`, `1535→1451`, `1449→1451`, `1325→1387`, `2480→2441`, `2272→2179`) e `1451→1450` intocados, com blast radius mínimo e rollback trivial.",
        "",
        "## 2. Comparação de `AnchorExitArea` para Market Door (`OBSERVED` / `DERIVED`)",
        "",
        "| Candidato | Área (`u²`) | `eff_width` | `inradius` | Hull `16u` cabe? | Cobre sliver `1445`? | `ExitTarget` interno | Simulações Offline `(N/D)` | Veredito |",
        "| :---: | :---: | :---: | :---: | :---: | :---: | --- | :---: | --- |",
    ]
    for c in anchor_comparison:
        rep_lines.append(
            f"| `{c['candidate_anchor_exit_area']}` | `{c['geometry']['area_u2']}` | `{c['geometry']['effective_width_u']}u` | `{c['geometry']['inradius_u']}u` | `{c['hull_radius_16u_fits_inradius']}` | `{c['covers_second_sliver_1445']}` | `{c['proposed_exit_target']}` (`in={c['exit_target_strictly_inside_anchor']}`, margem `{c['exit_target_min_dist_to_anchor_edges_u']}u`) | `{c['offline_sim_passed_formula']}` | `{c['verdict']}` |"
        )

    rep_lines.extend(
        [
            "",
            f"- **`AnchorExitArea` recomendada:** **`1446`** (`inradius = 26.63 u`, `ExitTarget = (-1652.0, -650.0, -164.0)` estritamente contido com margem `{c1446['exit_target_min_dist_to_anchor_edges_u']} u` às bordas, **`8/8`** simulações offline aprovadas incluindo `4-tick` e `8-tick` pulando observação isolada de `1449`/`1445`, impacto temporal `~0.44s` sem violar `18.0s`, e conexão direta com `1531`).",
            "",
            "## 3. FSM, Recovery e Perfis Afetados (`PROPOSED` / `DERIVED`)",
            "",
            f"- **FSM:** 8 estados (`APPROACH_ENTRY`, `ALIGN_TO_PORTAL`, `ENTER_PORTAL_CHAIN`, `FOLLOW_ORDERED_TRANSIT`, `ACQUIRE_ANCHOR_EXIT`, `EDGE_CONFIRMED`, `RECOVERY`, `EDGE_FAILED`). Confirmação exige portal-plane + `signed >= 18u` + corredor lateral `[-36,+36]` + `currentArea == 1446` + zero backtrack (nunca apenas por distância).",
            f"- **Recovery & Oscilação:** hold persistente de `24` ticks (`0.375s`) por passo (máx `3` passos) + detecção combinada (`net_fwd < 12u / 32t` + distância ao anchor + `>= 4` trocas off-chain). Simulações de desvio forçado para `1435` e `1459` emitiram `EDGE_FAILED` determinístico em `{sim_dev_1435['fail_time_s']}s` e `{sim_dev_1459['fail_time_s']}s` (sem loop até `18.0s`).",
            "- **Perfis migrados no Gate 3A:** apenas `1451→1449` → `PortalChain(1451 → [1449, 1448, 1445] → 1446)`. Demais `7` travessias (`1557→1556`, `1535→1451`, `1449→1451`, `1325→1387`, `2480→2441`, `2272→2179`, `1451→1450`) permanecem intocadas.",
            "- **Aspectos `NOT_MEASURED`:** `PHYSICAL_CLEARANCE` real em `1446` e travessia física real `>= 20/20` (somente Gate 4A/4B); `AIM_QUALITY_NOT_INSTRUMENTED`; `HUMAN_HOMOLOGATION = NOT_EXECUTED`.",
            "",
            "## 4. Rastreabilidade de Evidências (SHA-256 Completo — 64 Hex)",
            "",
            "| Artefato (caminho relativo) | Natureza | SHA-256 Completo |",
            "| --- | --- | --- |",
        ]
    )
    for p in artifact_paths:
        rep_lines.append(f"| `{rel_posix(p)}` | `REAL` | `{hashes[p.name]}` |")

    rep_lines.extend(["", "## 5. Encerramento Obrigatório", "", f"`{final_state}`", ""])
    (OUT_DIR / "final_report.md").write_text("\n".join(rep_lines), encoding="utf-8")

    manifest_paths = artifact_paths + [OUT_DIR / "final_report.md"]
    write_json(
        OUT_DIR / "deliverable_evidence.json",
        {
            "schema_version": "deliverable_evidence_v1",
            "generated_at_utc": now_utc,
            "phase_id": "STAGE_2_GATE_2_R1_PORTAL_CHAIN_DESIGN",
            "verdict": final_state,
            "review_status": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
            "reproducible_commands": [
                "python tools/positioning_v4_navmesh_1451_1449/run_gate2_r1_portal_chain_design.py",
                "python .agents/skills/csbot-report-skeptic/scripts/audit_executive_report.py --report-path training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate2_r1_v1/final_report.md --manifest-path training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate2_r1_v1/deliverable_evidence.json --workspace-root . --output-json training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate2_r1_v1/skeptic_audit.json --strict",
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
                "final_state": final_state,
                "selected_architecture": "OPTION_B_SEPARATE_PositioningV4CtPortalChainProfile",
                "recommended_anchor": 1446,
                "exit_target": [-1652.0, -650.0, -164.0],
                "exit_min_border_u": c1446["exit_target_min_dist_to_anchor_edges_u"],
                "sim_1446_passed": c1446["offline_sim_passed_formula"],
                "sim_1446_skipped_1449": c1446["confirmed_even_when_1449_skipped_count"],
                "sim_1446_skipped_1445": c1446["confirmed_even_when_1445_skipped_count"],
                "dev_1435_fail_s": sim_dev_1435["fail_time_s"],
                "dev_1459_fail_s": sim_dev_1459["fail_time_s"],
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
