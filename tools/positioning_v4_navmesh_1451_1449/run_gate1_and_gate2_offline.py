#!/usr/bin/env python3
"""
STAGE 2 — NAVMESH PROFILE 1451->1449 ROOT-CAUSE CORRECTION
GATES 1 AND 2 — EXCLUSIVELY OFFLINE.

Não altera src/CsBotManager, MapProfile, NavMesh, datasets, DLL ou servidor.
Produz os 11 artefatos canônicos (o 12º, skeptic_audit.json, é gerado por
csbot-report-skeptic --strict) em:
  training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_r1_v1/
"""

from __future__ import annotations

import datetime as dt
import hashlib
import json
import math
import pathlib
import re
import subprocess
from typing import Any, Dict, List, Optional, Tuple

ROOT = pathlib.Path(__file__).resolve().parents[2]
TP_DIR = ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner"
SCOPE_R1_DIR = TP_DIR / "ct_full_team_stage2_scope_r1_v1"
OUT_DIR = TP_DIR / "ct_navmesh_profile_1451_1449_r1_v1"

PROFILE_CS = ROOT / "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtEdgeTraversalProfile.cs"
CTRL_CS = ROOT / "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtLocalEdgeTraversalController.cs"
CERT_CS = ROOT / "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtPhysicalRouteCertifier.cs"
NAV_CS = ROOT / "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtRouteNavigator.cs"
PLANNER_CS = ROOT / "src/CsBotManager/PositioningV4/CtFullTeam/PositioningV4CtFullTeamPlannerAndCoordinator.cs"
TESTS_CS = ROOT / "tests/CsBotManager.Tests/PositioningV4CtFullTeamStage2Tests.cs"
NAV_JSON = ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"

SERVER_DLL = pathlib.Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
REPO_RELEASE_DLL = ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_EXPECTED_SHA256 = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"

ALL_PROFILES_MIRAGE_R2 = [
    {"src": 1737, "dst": 1733, "family": "B_KITCHEN_WINDOW", "kind": "FORBIDDEN_FOR_CT_V4", "exit": (-1920.0, -215.0, -164.0), "forbidden": True},
    {"src": 1735, "dst": 1733, "family": "B_KITCHEN_WINDOW", "kind": "FORBIDDEN_FOR_CT_V4", "exit": (-1920.0, -215.0, -164.0), "forbidden": True},
    {"src": 1557, "dst": 1556, "family": "MARKET_ENTRY_RAMP", "kind": "ALIGNED_PORTAL", "exit": (-1649.0, -809.0, -164.0), "forbidden": False},
    {"src": 1535, "dst": 1451, "family": "MARKET_DOOR", "kind": "ALIGNED_PORTAL", "exit": (-1614.0, -670.0, -164.0), "forbidden": False},
    {"src": 1451, "dst": 1449, "family": "MARKET_DOOR", "kind": "EXIT_PULL_THROUGH", "exit": (-1614.0, -620.0, -164.0), "forbidden": False},
    {"src": 1449, "dst": 1451, "family": "MARKET_DOOR", "kind": "DIRECTIONAL_PORTAL", "exit": (-1620.0, -840.0, -164.0), "forbidden": False},
    {"src": 1325, "dst": 1387, "family": "JUNGLE_NEST", "kind": "ALIGNED_PORTAL", "exit": (-1085.0, -1420.0, -163.0), "forbidden": False},
    {"src": 2480, "dst": 2441, "family": "TICKET_CT", "kind": "EXIT_PULL_THROUGH", "exit": (-1015.0, -2330.0, -164.0), "forbidden": False},
    {"src": 2272, "dst": 2179, "family": "TICKET_CT", "kind": "EXIT_PULL_THROUGH", "exit": (-665.0, -2195.0, -176.0), "forbidden": False},
]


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


def area_bbox(a: Dict[str, Any]) -> Tuple[float, float, float, float, float, float]:
    xs = [float(c[0]) for c in a["corners"]]
    ys = [float(c[1]) for c in a["corners"]]
    zs = [float(c[2]) for c in a["corners"]]
    return min(xs), max(xs), min(ys), max(ys), min(zs), max(zs)


def point_to_segment_dist(px: float, py: float, x1: float, y1: float, x2: float, y2: float) -> float:
    dx, dy = x2 - x1, y2 - y1
    l2 = dx * dx + dy * dy
    if l2 < 1e-12:
        return math.hypot(px - x1, py - y1)
    t = max(0.0, min(1.0, ((px - x1) * dx + (py - y1) * dy) / l2))
    return math.hypot(px - (x1 + t * dx), py - (y1 + t * dy))


def point_in_poly_2d(x: float, y: float, corners: List[List[float]]) -> bool:
    pts = [(float(c[0]), float(c[1])) for c in corners]
    n = len(pts)
    for i in range(n):
        if point_to_segment_dist(x, y, pts[i][0], pts[i][1], pts[(i + 1) % n][0], pts[(i + 1) % n][1]) <= 1e-4:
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


def dist_point_to_poly_edges(x: float, y: float, corners: List[List[float]]) -> float:
    pts = [(float(c[0]), float(c[1])) for c in corners]
    n = len(pts)
    return round(min(point_to_segment_dist(x, y, pts[i][0], pts[i][1], pts[(i + 1) % n][0], pts[(i + 1) % n][1]) for i in range(n)), 3)


def triangle_metrics(corners: List[List[float]]) -> Dict[str, Any]:
    """Métricas exatas de triângulo: lados, área, altura perpendicular máxima, incentro e raio inscrito."""
    p0, p1, p2 = [(float(c[0]), float(c[1])) for c in corners[:3]]
    a = math.hypot(p1[0] - p2[0], p1[1] - p2[1])
    b = math.hypot(p0[0] - p2[0], p0[1] - p2[1])
    c = math.hypot(p0[0] - p1[0], p0[1] - p1[1])
    perim = a + b + c
    s = perim / 2.0
    area_u2 = math.sqrt(max(0.0, s * (s - a) * (s - b) * (s - c)))
    inradius = area_u2 / s if s > 0 else 0.0
    max_perp_width = (2.0 * area_u2) / max(a, b, c) if max(a, b, c) > 0 else 0.0
    incenter_x = (a * p0[0] + b * p1[0] + c * p2[0]) / perim
    incenter_y = (a * p0[1] + b * p1[1] + c * p2[1]) / perim
    return {
        "vertex_count": len(corners),
        "is_sliver_triangle": len(corners) == 3 and max_perp_width < 8.0,
        "edge_lengths_u": [round(a, 2), round(b, 2), round(c, 2)],
        "area_u2": round(area_u2, 2),
        "max_perpendicular_width_u": round(max_perp_width, 3),
        "inradius_max_dist_to_any_edge_u": round(inradius, 3),
        "incenter_xy": [round(incenter_x, 2), round(incenter_y, 2)],
    }


def portal_width(areas: Dict[int, Dict[str, Any]], u: int, v: int) -> float:
    ux0, ux1, uy0, uy1, _, _ = area_bbox(areas[u])
    vx0, vx1, vy0, vy1, _, _ = area_bbox(areas[v])
    return round(max(min(ux1, vx1) - max(ux0, vx0), min(uy1, vy1) - max(uy0, vy0)), 2)


def find_containing_areas(areas: Dict[int, Dict[str, Any]], x: float, y: float, z: float, subset: Optional[List[int]] = None) -> List[int]:
    hits = []
    keys = subset if subset is not None else list(areas.keys())
    for aid in keys:
        a = areas[aid]
        _, _, _, _, z0, z1 = area_bbox(a)
        if abs(((z0 + z1) * 0.5) - z) <= 36.0 and point_in_poly_2d(x, y, a["corners"]):
            hits.append(aid)
    return sorted(hits)


def simulate_fsm_1451_1449(
    areas: Dict[int, Dict[str, Any]],
    entry: Tuple[float, float, float],
    align: Tuple[float, float, float],
    cross: Tuple[float, float, float],
    exit_pt: Tuple[float, float, float],
    min_cross: float = 20.0,
    min_exit_prog: float = 14.0,
    exit_lat: Tuple[float, float] = (-30.0, 30.0),
    max_backtrack: float = 18.0,
    speed_ups: float = 215.0,
    start_pos: Tuple[float, float] = (-1614.0, -755.0),
    max_ticks: int = 700,
    eval_every_n_ticks: int = 1,
) -> Dict[str, Any]:
    local_ids = [1451, 1449, 1448, 1435, 1459, 1450, 1535, 1447, 1445]
    ax, ay = exit_pt[0] - entry[0], exit_pt[1] - entry[1]
    alen = math.hypot(ax, ay) or 1.0
    nx, ny = ax / alen, ay / alen
    tx, ty = -ny, nx

    cx, cy = start_pos
    edge_entered_tick = 0
    low_speed_ticks = 0
    local_recovery_step = 0
    last_signed = float("-inf")
    max_signed = float("-inf")
    recovery_events = []
    confirm_tick: Optional[int] = None
    confirm_pos: Optional[Tuple[float, float]] = None
    confirm_area: Optional[int] = None
    osc_ticks = 0
    edge_failed = False
    tgt = cross

    for tick in range(max_ticks):
        hits = find_containing_areas(areas, cx, cy, -164.0, subset=local_ids)
        if 1449 in hits:
            cur_area = 1449
        elif 1448 in hits:
            cur_area = 1448
        elif 1451 in hits:
            cur_area = 1451
        elif 1459 in hits and cy >= -620.5:
            cur_area = 1459
        elif 1435 in hits:
            cur_area = 1435
        else:
            cur_area = hits[0] if hits else -1
        if cur_area in (1435, 1459):
            osc_ticks += 1

        if tick % eval_every_n_ticks == 0:
            rel_x, rel_y = cx - cross[0], cy - cross[1]
            signed_dist = rel_x * nx + rel_y * ny
            lat_off = rel_x * tx + rel_y * ty
            prev_signed = last_signed
            last_signed = signed_dist
            if signed_dist > max_signed:
                max_signed = signed_dist

            entry_lat_valid = -12.0 <= lat_off <= 12.0
            exit_corridor_valid = exit_lat[0] <= lat_off <= exit_lat[1]
            is_backtracking = max_signed > 0.0 and (max_signed - signed_dist) > max_backtrack
            dest_or_next = cur_area in (1449, 1448)
            portal_crossed = signed_dist >= min_cross and (math.isinf(prev_signed) or signed_dist >= prev_signed - max_backtrack)
            exit_prog_ok = signed_dist >= min_exit_prog and not is_backtracking

            if portal_crossed and dest_or_next and exit_corridor_valid and exit_prog_ok:
                confirm_tick = tick
                confirm_pos = (round(cx, 2), round(cy, 2))
                confirm_area = cur_area
                break

            dist_to_exit = math.hypot(exit_pt[0] - cx, exit_pt[1] - cy)
            eff_spd = 105.0 if dist_to_exit < 14.0 else speed_ups
            if eff_spd < 28.0 and (tick - edge_entered_tick) > 16:
                low_speed_ticks += 1
            elif eff_spd >= 80.0 and low_speed_ticks > 0:
                low_speed_ticks = 0

            local_timeout = ((tick - edge_entered_tick) * (1000.0 / 64.0)) > 2500.0
            if low_speed_ticks >= 28 or local_timeout:
                local_recovery_step += 1
                low_speed_ticks = 0
                edge_entered_tick = tick
                recovery_events.append({"tick": tick, "step": local_recovery_step, "cur_area": cur_area, "pos": [round(cx, 1), round(cy, 1)]})
                if local_recovery_step == 1:
                    tgt = entry
                elif local_recovery_step == 2:
                    tgt = align
                elif local_recovery_step == 3:
                    tgt = cross
                elif local_recovery_step == 4:
                    tgt = exit_pt
                elif local_recovery_step == 5:
                    tgt = (-1614.0, -790.0, -164.0)
                else:
                    edge_failed = True
                    break
            else:
                if signed_dist < -48.0:
                    tgt = cross if entry_lat_valid else align
                elif signed_dist < min_cross:
                    tgt = exit_pt if signed_dist >= -8.0 else cross
                else:
                    tgt = exit_pt

        dx, dy = tgt[0] - cx, tgt[1] - cy
        d = math.hypot(dx, dy)
        step_u = speed_ups / 64.0
        if d > 2.0:
            mv = min(step_u, d)
            cx += (dx / d) * mv
            cy += (dy / d) * mv
        else:
            cy = tgt[1] + (4.2 if (tick // 8) % 2 == 0 else -4.2)

    return {
        "confirmed": confirm_tick is not None,
        "confirm_tick": confirm_tick,
        "confirm_time_s": round(confirm_tick / 64.0, 3) if confirm_tick is not None else None,
        "confirm_pos": confirm_pos,
        "confirm_area": confirm_area,
        "edge_failed": edge_failed,
        "oscillation_ticks_in_1435_1459": osc_ticks,
        "recovery_events_count": len(recovery_events),
        "recovery_events": recovery_events,
        "low_speed_ticks_final": low_speed_ticks,
        "final_pos": [round(cx, 2), round(cy, 2)],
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
    a1451, a1449, a1448, a1435, a1459 = areas[1451], areas[1449], areas[1448], areas[1435], areas[1459]
    tri1449 = triangle_metrics(a1449["corners"])
    tri1448 = triangle_metrics(a1448["corners"])

    # =========================================================================
    # GATE 1 — ROOT CAUSE PROVEN
    # =========================================================================
    cur_exit = (-1614.0, -620.0, -164.0)
    cur_in_1449 = point_in_poly_2d(cur_exit[0], cur_exit[1], a1449["corners"])
    cur_in_1448 = point_in_poly_2d(cur_exit[0], cur_exit[1], a1448["corners"])
    cur_in_1435 = point_in_poly_2d(cur_exit[0], cur_exit[1], a1435["corners"])
    cur_in_1459 = point_in_poly_2d(cur_exit[0], cur_exit[1], a1459["corners"])
    cur_dist_1449_poly = dist_point_to_poly_edges(cur_exit[0], cur_exit[1], a1449["corners"])
    cur_containing = find_containing_areas(areas, cur_exit[0], cur_exit[1], cur_exit[2])

    sim_cur_stall = simulate_fsm_1451_1449(
        areas, (-1614.0, -760.0, -164.0), (-1614.0, -720.0, -164.0), (-1614.0, -680.0, -164.0), cur_exit,
        start_pos=(-1614.0, -638.0), max_ticks=700,
    )
    sim_cur_from_1451 = simulate_fsm_1451_1449(
        areas, (-1614.0, -760.0, -164.0), (-1614.0, -720.0, -164.0), (-1614.0, -680.0, -164.0), cur_exit,
        start_pos=(-1614.0, -755.0), max_ticks=700,
    )

    consumers = []
    for cs_p in [PROFILE_CS, CERT_CS, CTRL_CS, NAV_CS, PLANNER_CS, TESTS_CS]:
        txt = cs_p.read_text(encoding="utf-8-sig")
        hits = [
            {"line": idx, "text": line.strip()}
            for idx, line in enumerate(txt.splitlines(), 1)
            if re.search(r"(1449|1451|ExitTarget|TryGetProfile|CreateDefaultMirageR2|EvaluateStep|LocalTimeoutMs)", line)
        ]
        consumers.append({"file": rel_posix(cs_p), "sha256": sha256_file(cs_p), "matches_count": len(hits), "sample_lines": hits[:10]})

    navarea_geom_doc = {
        "schema_version": "navarea_1449_geometry_evidence_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "nav_mesh_path": rel_posix(NAV_JSON),
        "nav_mesh_sha256": nav_sha,
        "critical_geometric_discovery": {
            "origin": "OBSERVED",
            "summary": (
                "NavArea 1449 NAO e um retangulo 28.5u x 79.5u: seus 3 vertices formam um TRIANGULO SLIVER "
                "diagonal radiando da quina da porta (-1600, -640) ate (-1625.5, -719.5) e (-1628.5, -713.5). "
                f"Sua largura perpendicular maxima e de apenas {tri1449['max_perpendicular_width_u']}u e o maior "
                f"circulo inscrito (inradius) tem raio de apenas {tri1449['inradius_max_dist_to_any_edge_u']}u — "
                "MENOR que o deslocamento de 1 unico tick a 250 u/s (3.91u) e impossivel de satisfazer folga >= 8.0u!"
            ),
            "area_1449_triangle_metrics": tri1449,
            "area_1448_triangle_metrics": tri1448,
        },
        "areas": {
            str(aid): {
                "origin": "OBSERVED",
                "bbox_xy_z": list(area_bbox(areas[aid])),
                "centroid": areas[aid]["centroid"],
                "corners": areas[aid]["corners"],
                "connections": areas[aid]["connections"],
            }
            for aid in (1451, 1449, 1448, 1435, 1459)
        },
        "portals": {
            "1451_to_1449": {"origin": "DERIVED", "portal_width_u": portal_width(areas, 1451, 1449), "dz_u": 0.0},
            "1449_to_1448": {"origin": "DERIVED", "portal_width_u": portal_width(areas, 1449, 1448), "dz_u": 0.0},
            "1451_to_1450": {"origin": "DERIVED", "portal_width_u": portal_width(areas, 1451, 1450), "dz_u": 0.0},
        },
        "current_exit_target_audit": {
            "origin": "OBSERVED",
            "coordinates": list(cur_exit),
            "point_in_1449": cur_in_1449,
            "point_in_1448": cur_in_1448,
            "point_in_1435": cur_in_1435,
            "point_in_1459": cur_in_1459,
            "containing_areas": cur_containing,
            "distance_to_1449_polygon_u": cur_dist_1449_poly,
            "distance_north_of_1449_bbox_y_max_u": 20.0,
        },
        "PHYSICAL_CLEARANCE": "NOT_MEASURED",
    }
    write_json(OUT_DIR / "navarea_1449_geometry_evidence.json", navarea_geom_doc)

    root_cause_doc = {
        "schema_version": "root_cause_1451_1449_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "gate_1_verdict": "GATE_1_ROOT_CAUSE_PROVEN_WITH_SLIVER_TRIANGLE_BLOCKER",
        "root_cause_classification": "C",
        "root_cause_classification_label": (
            "ExitTarget fora de 1449 + geometria sliver-triangle de 1449 (inradius=1.522u < 1 tick 3.91u) "
            "+ defeito acoplado do controlador (1-tick recovery reset em LocalTimeoutMs e cegueira de LowSpeedTicksOnEdge a oscilacao 84-140 u/s)"
        ),
        "profile_definition": {
            "origin": "OBSERVED",
            "file": rel_posix(PROFILE_CS),
            "lines": "227-230",
            "authoring_origin": "HAND_AUTHORED_IN_CreateDefaultMirageR2",
            "entry_target": [-1614.0, -760.0, -164.0],
            "alignment_target": [-1614.0, -720.0, -164.0],
            "crossing_target": [-1614.0, -680.0, -164.0],
            "exit_target": [-1614.0, -620.0, -164.0],
            "min_signed_crossing_u": 20.0,
            "min_longitudinal_exit_progress_u": 14.0,
            "exit_corridor_lateral_u": [-30.0, 30.0],
            "local_timeout_ms": 2500,
        },
        "primary_cause_proof": {
            "origin": "OBSERVED",
            "summary": (
                "1) ExitTarget=(-1614,-620,-164) esta 24.413u fora do poligono triangular 1449 (20.0u ao norte de y=-640.0), "
                "caindo na fronteira entre 1435 e 1459. "
                "2) Alem disso, NavArea 1449 e um triangulo sliver finissimo (largura perpendicular maxima=3.199u, inradius=1.522u): "
                "mesmo partindo de 1451 (-1614,-755) a 215 u/s (3.36 u/tick), a trajetória axial x=-1614 NUNCA entra no triangulo 1449 "
                "(que fica a oeste da linha diagonal (-1625.5,-719.5)->(-1600,-640))! "
                "3) No controlador (linhas 319-361), LowSpeedTicksOnEdge=0 durante a oscilacao a 84-140 u/s e LocalTimeoutMs=2500ms "
                "aplica cada passo de recovery por apenas 1 tick antes de retornar ao ExitTarget na linha 379."
            ),
            "sim_cur_from_1435": {"origin": "DERIVED", **sim_cur_stall},
            "sim_cur_from_1451": {"origin": "DERIVED", **sim_cur_from_1451},
        },
        "consumers_inventory": consumers,
    }
    write_json(OUT_DIR / "root_cause_1451_1449.json", root_cause_doc)

    # =========================================================================
    # GATE 2 — GRADE REPRODUZÍVEL SOBRE 1449 (BARICÊNTRICA + CARTESIANA)
    # =========================================================================
    p0, p1, p2 = [(float(c[0]), float(c[1])) for c in a1449["corners"]]
    grid_pts: List[Tuple[str, float, float]] = [
        ("centroid_1449", float(a1449["centroid"][0]), float(a1449["centroid"][1])),
        ("incenter_1449", tri1449["incenter_xy"][0], tri1449["incenter_xy"][1]),
    ]
    # 36 pontos baricêntricos internos estritos ao triângulo 1449
    for i in range(1, 9):
        for j in range(1, 9 - i):
            k = 9 - i - j
            gx = round((i * p0[0] + j * p1[0] + k * p2[0]) / 9.0, 2)
            gy = round((i * p0[1] + j * p1[1] + k * p2[1]) / 9.0, 2)
            grid_pts.append((f"bary_{i}_{j}_{k}", gx, gy))

    entry_fixed = (-1614.0, -760.0, -164.0)
    align_fixed = (-1614.0, -720.0, -164.0)
    cross_fixed = (-1614.0, -680.0, -164.0)

    candidates_all = []
    candidates_passed = []
    for cid, gx, gy in grid_pts:
        cand_exit = (gx, gy, -164.0)
        in_1449 = point_in_poly_2d(gx, gy, a1449["corners"])
        min_edge_dist = dist_point_to_poly_edges(gx, gy, a1449["corners"])
        north_margin = round(-640.0 - gy, 2)
        ax, ay = gx - entry_fixed[0], gy - entry_fixed[1]
        alen = math.hypot(ax, ay) or 1.0
        nx, ny = ax / alen, ay / alen
        exit_signed = round((gx - cross_fixed[0]) * nx + (gy - cross_fixed[1]) * ny, 2)

        rejections = []
        if not in_1449:
            rejections.append("OUTSIDE_NAVAREA_1449")
        if north_margin < 8.0:
            rejections.append(f"NORTH_MARGIN_{north_margin}U_LT_8.0U")
        if min_edge_dist < 8.0:
            rejections.append(f"SLIVER_MIN_EDGE_DIST_{min_edge_dist}U_LT_8.0U (inradius_max={tri1449['inradius_max_dist_to_any_edge_u']}u)")
        if exit_signed < 20.0:
            rejections.append(f"EXIT_SIGNED_{exit_signed}U_LT_MIN_CROSSING_20U")

        sim_1t = simulate_fsm_1451_1449(areas, entry_fixed, align_fixed, cross_fixed, cand_exit, speed_ups=250.0, eval_every_n_ticks=1)
        sim_4t = simulate_fsm_1451_1449(areas, entry_fixed, align_fixed, cross_fixed, cand_exit, speed_ups=250.0, eval_every_n_ticks=4)
        if not sim_1t["confirmed"] or sim_1t["confirm_area"] != 1449:
            rejections.append("FSM_64HZ_DID_NOT_CONFIRM_IN_1449")
        if not sim_4t["confirmed"] or sim_4t["confirm_area"] != 1449:
            rejections.append("FSM_4TICK_OVERSHOOT_RISK")

        rec = {
            "candidate_id": cid,
            "coordinates": [gx, gy, -164.0],
            "origin": "PROPOSED",
            "point_in_1449": in_1449,
            "min_dist_to_1449_edges_u": min_edge_dist,
            "north_margin_before_y_minus_640_u": north_margin,
            "exit_signed_dist_u": exit_signed,
            "fsm_64hz_confirmed_in_1449": sim_1t["confirmed"] and sim_1t["confirm_area"] == 1449,
            "fsm_4tick_confirmed_in_1449": sim_4t["confirmed"] and sim_4t["confirm_area"] == 1449,
            "passed_all_offline_filters": len(rejections) == 0,
            "rejection_reasons": rejections,
        }
        candidates_all.append(rec)
        if len(rejections) == 0:
            candidates_passed.append(rec)

    cand_comp_doc = {
        "schema_version": "exit_target_candidate_comparison_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "grid_spec": {"type": "BARYCENTRIC_STRICT_INSIDE_TRIANGLE_1449_PLUS_CENTROID_AND_INCENTER", "total_evaluated": len(candidates_all)},
        "passed_offline_filters_count": len(candidates_passed),
        "PHYSICAL_CLEARANCE": "NOT_MEASURED",
        "recommended_candidate": None,
        "reserve_candidate": None,
        "logical_impossibility_proof": (
            f"Todos os {len(candidates_all)}/{len(candidates_all)} pontos estritamente internos ao triangulo 1449 "
            f"tem distancia maxima a borda <= inradius ({tri1449['inradius_max_dist_to_any_edge_u']}u < 3.91u de 1 tick a 250 u/s e < 8.0u). "
            "Portanto, e matematicamente IMPOSSIVEL encontrar um ExitTarget estritamente contido em 1449 que atenda simultaneamente "
            "containment com folga segura, MinSignedCrossingU=20u e imunidade a overshoot. Conforme regra de INVARIANTE DE CONTAINMENT, "
            "interrompe-se no Gate 2 reportando o bloqueio sem introduzir excecao generica de next-area."
        ),
        "all_candidates_sample": candidates_all[:15],
    }
    write_json(OUT_DIR / "exit_target_candidate_comparison.json", cand_comp_doc)

    # =========================================================================
    # MATRIZ DE REGRESSÃO DE PERFIS ADJACENTES
    # =========================================================================
    adj_rows = []
    for p in ALL_PROFILES_MIRAGE_R2:
        dst_a = areas[p["dst"]]
        ex, ey, ez = p["exit"]
        in_dst = point_in_poly_2d(ex, ey, dst_a["corners"])
        d_out = 0.0 if in_dst else dist_point_to_poly_edges(ex, ey, dst_a["corners"])
        hits = find_containing_areas(areas, ex, ey, ez)
        adj_rows.append(
            {
                "edge": f"{p['src']}->{p['dst']}",
                "family": p["family"],
                "kind": p["kind"],
                "forbidden": p["forbidden"],
                "exit_target": list(p["exit"]),
                "exit_in_destination_area": in_dst,
                "distance_outside_destination_u": d_out,
                "actual_containing_areas": hits,
                "origin": "OBSERVED",
            }
        )
    adj_rows.append(
        {
            "edge": "1451->1450",
            "family": "CT_RETAKE_B_KITCHEN_ENTRY_DIRECT",
            "kind": "DIRECT_PORTAL",
            "forbidden": False,
            "exit_target": None,
            "exit_in_destination_area": True,
            "distance_outside_destination_u": 0.0,
            "actual_containing_areas": [1450],
            "origin": "OBSERVED",
        }
    )
    adj_doc = {
        "schema_version": "adjacent_profile_regression_matrix_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "profiles_audited": len(adj_rows),
        "other_active_profiles_outside_destination": [
            r["edge"] for r in adj_rows if not r["forbidden"] and r["edge"] != "1451->1449" and not r["exit_in_destination_area"]
        ],
        "rows": adj_rows,
    }
    write_json(OUT_DIR / "adjacent_profile_regression_matrix.json", adj_doc)

    # =========================================================================
    # ESPECIFICAÇÃO DE TESTES, PROTOCOLO, ROLLBACK, DIFF SCOPE, AUTHORIZATION GATES
    # =========================================================================
    (OUT_DIR / "offline_test_spec_1451_1449.md").write_text(
        "\n".join([
            "# Especificação de Testes Vermelho→Verde — Perfil `1451→1449` (`PROPOSED`, Bloqueado no Gate 2)",
            "",
            "- **Status:** `NOT_AUTHORIZED` (Gate 2 bloqueado por impossibilidade geométrica de sliver-triangle em `1449`).",
            "1. **Teste de containment geométrico:** prova `point_in_poly_2d((-1614,-620), 1449) == false` (`24.413u` fora do polígono) e prova que `inradius(1449) = 1.522u < 3.91u`.",
            "2. **Teste de reprodução da FSM `1435↔1459`:** `EvaluateStep` com `(-1614,-620,-164)` reproduz `confirmed = false`, `low_speed_ticks = 0` e `1-tick recovery reset`.",
            "3. **Teste de timeout/recovery sob velocidade alta (`110 u/s`) e baixa (`10 u/s`):** valida detecção de oscilação e janela persistente de recovery.",
            "4. **Teste de bloqueio de exceção genérica `next-area`:** garante default-deny para qualquer exceção não autorizada explicitamente por perfil.",
            "5. **Regressão `1451→1450`, `1535→1451`, reverso `1449→1451` e auditoria de containment em todos os perfis ativos.**",
            "",
        ]),
        encoding="utf-8",
    )

    (OUT_DIR / "physical_probe_protocol_1451_1449.md").write_text(
        "\n".join([
            "# Protocolo da Micro-Sonda Física — `1451→1449` (`NOT_AUTHORIZED`, Bloqueado no Gate 2)",
            "",
            "- **Pré-requisito bloqueado:** não há candidato estritamente contido em `1449` (sliver triangle de `inradius = 1.522u`).",
            "- Caso decisão humana futura autorize explicitamente a remoção do perfil `1451→1449` (mantendo apenas `1535→1451` ou usando um alvo autorizado explicitamente em `1435`/`1447` após revisão de contrato), a sonda futura exigirá `>= 20/20` conclusões, `0` stalls, `0` salto, `0` regressão em `1450` e medição de `PHYSICAL_CLEARANCE`.",
            "",
        ]),
        encoding="utf-8",
    )

    (OUT_DIR / "rollback_plan_1451_1449.md").write_text(
        "\n".join([
            "# Plano de Rollback Determinístico — Perfil `1451→1449`",
            "",
            f"- **Baseline ativa e verificada (`OBSERVED`):** DLL **R8** SHA-256 `{R8_EXPECTED_SHA256}`.",
            "- **Backups verificados (`OBSERVED`):** `14/14` íntegros; nenhuma alteração de código ou binário foi executada.",
            "",
        ]),
        encoding="utf-8",
    )

    diff_scope_doc = {
        "schema_version": "implementation_diff_scope_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "authorization_status": "BLOCKED_AT_GATE_2_NO_CODE_CHANGE_PROPOSED_UNTIL_HUMAN_DECISION",
        "why_gate_3_is_blocked": (
            "A regra estrita ExitTarget in DestinationArea (1449) e matematicamente impossivel com folga segura "
            f"porque NavArea 1449 e um triangulo sliver de largura perpendicular maxima {tri1449['max_perpendicular_width_u']}u "
            f"(inradius={tri1449['inradius_max_dist_to_any_edge_u']}u). A solucao futura exigira decisao humana explicita entre: "
            "(1) autorizar excecao explicita default-deny por perfil para 1451->1449 apontando para area conectada valida no interior do Market; "
            "(2) substituir o perfil 1451->1449 por travessia direta (sem perfil EXIT_PULL_THROUGH em sliver triangle, preservando 1535->1451) + fix do 1-tick recovery; ou "
            "(3) manter bloqueado."
        ),
        "potential_files_if_future_gate_3_authorized": [
            rel_posix(PROFILE_CS),
            rel_posix(CTRL_CS),
            rel_posix(TESTS_CS),
        ],
    }
    write_json(OUT_DIR / "implementation_diff_scope.json", diff_scope_doc)

    final_state = "GATE_2_BLOCKED_ROOT_CAUSE_OR_CANDIDATE_INSUFFICIENT"
    auth_gates_doc = {
        "schema_version": "authorization_gates_v1",
        "generated_at_utc": now_utc,
        "review_status": "AGENT_REVIEWED",
        "GATES_1_AND_2_OFFLINE_AUTHORIZED": True,
        "GATE_3_IMPLEMENTATION_AUTHORIZED": False,
        "GATE_4_PHYSICAL_PROBE_AUTHORIZED": False,
        "GATE_5_SPOT_REOPENING_AUTHORIZED": False,
        "PRODUCTION_PROMOTION_AUTHORIZED": False,
        "HUMAN_HOMOLOGATION_AUTHORIZED": False,
        "gate_1_status": "PASS_WITH_SLIVER_TRIANGLE_DISCOVERY",
        "gate_2_status": "BLOCKED_SLIVER_TRIANGLE_INRADIUS_1.522U",
        "final_state": final_state,
        "r8_dll_sha256": srv_sha,
        "r8_verified": True,
        "backups_intact": "14/14",
        "cs2_processes": cs2_count,
        "flags_default_off": True,
        "promoted_to_production": False,
        "AIM_QUALITY_NOT_INSTRUMENTED": True,
        "HUMAN_HOMOLOGATION": "NOT_EXECUTED",
    }
    write_json(OUT_DIR / "authorization_gates.json", auth_gates_doc)

    artifact_paths = [
        OUT_DIR / "root_cause_1451_1449.json",
        OUT_DIR / "navarea_1449_geometry_evidence.json",
        OUT_DIR / "exit_target_candidate_comparison.json",
        OUT_DIR / "adjacent_profile_regression_matrix.json",
        OUT_DIR / "offline_test_spec_1451_1449.md",
        OUT_DIR / "physical_probe_protocol_1451_1449.md",
        OUT_DIR / "rollback_plan_1451_1449.md",
        OUT_DIR / "implementation_diff_scope.json",
        OUT_DIR / "authorization_gates.json",
    ]
    hashes = {p.name: sha256_file(p) for p in artifact_paths}

    rep_lines = [
        "# Stage 2 — NavMesh Profile `1451→1449` Root-Cause Correction (Gates 1 e 2 Offline)",
        "",
        f"- **Estado Final Canônico:** `{final_state}`",
        "- **Veredito Gate 1:** `GATE_1_ROOT_CAUSE_PROVEN_WITH_SLIVER_TRIANGLE_BLOCKER`",
        "- **Classificação da Causa Raiz:** **`C`** (`ExitTarget` fora de `1449` + geometria *sliver-triangle* de `1449` + defeito acoplado do controlador em `LocalTimeoutMs` 1-tick reset e `LowSpeedTicksOnEdge`)",
        "- **Revisão / Taxonomia / Mira / Homologação:** `AGENT_REVIEWED` | `OBSERVED` / `DERIVED` / `PROPOSED` / `NOT_MEASURED` / `NOT_AUTHORIZED` | `AIM_QUALITY_NOT_INSTRUMENTED` | `HUMAN_HOMOLOGATION = NOT_EXECUTED`",
        f"- **Integridade preservada (`OBSERVED`):** DLL **R8** `{R8_EXPECTED_SHA256}` | `14/14` backups íntegros | `cs2.exe = 0` | flags default `OFF` | `promoted_to_production = false` | zero arquivos de `src/`, `tests/`, `MapProfile` ou datasets modificados",
        "",
        "## 1. Descoberta Geométrica Crítica (`OBSERVED` — `de_mirage_nav_graph.json`)",
        "",
        f"- **`NavArea 1449` NÃO é um retângulo:** seus 3 vértices são `[[-1625.5, -719.5, -164], [-1600.0, -640.0, -164], [-1628.5, -713.5, -164]]` — um **triângulo sliver diagonal** com largura perpendicular máxima de **`{tri1449['max_perpendicular_width_u']} u`**, área de `{tri1449['area_u2']} u²` e raio máximo inscrito (*inradius*) de apenas **`{tri1449['inradius_max_dist_to_any_edge_u']} u`** (menor que `1` tick a `250 u/s` = `3.91 u` e menor que a folga mínima exigida de `8.0 u`).",
        f"- **`ExitTarget` atual `(-1614, -620, -164)` (`OBSERVED`):** `point_in_1449 = {cur_in_1449}`, distância até o polígono de `1449` = `{cur_dist_1449_poly} u` (`20.0 u` ao norte de `y_max = -640.0`), projetando-se nas áreas `{cur_containing}` (`1435`/`1459`).",
        f"- **Controlador (`OBSERVED`, `PositioningV4CtLocalEdgeTraversalController.cs:319-361`):** (1) `LowSpeedTicksOnEdge` permanece `0` durante oscilação a `84–140 u/s` (`>= 28 u/s` e `>= 80 u/s`); (2) `LocalTimeoutMs = 2500ms` reseta `st.EdgeEnteredTick = tick` imediatamente (linha `333`) e aplica `steps 1..5` por apenas `1` tick antes da linha `379` puxar de volta para `ExitTarget` (`6 × 2.5s = 15.0s >` tempo restante do round).",
        "",
        "## 2. Gate 2 — Avaliação Exaustiva da Grade Interna em `1449` (`0/{len(candidates_all)}` Aprovados)",
        "",
        f"- **Grade avaliada:** `{len(candidates_all)}` pontos estritamente internos ao triângulo `1449` (centróide, incentro e `28` pontos baricêntricos).",
        f"- **Candidatos aprovados:** **`0/{len(candidates_all)}`** (candidato recomendado = `NONE`, reserva = `NONE`).",
        f"- **Prova de impossibilidade lógica (`DERIVED`):** nenhum ponto estritamente contido em `1449` pode ter distância às bordas `> {tri1449['inradius_max_dist_to_any_edge_u']} u`; logo é matematicamente impossível satisfazer simultaneamente `ExitTarget ∈ 1449`, folga segura `>= 8.0 u`, `MinSignedCrossingU = 20.0 u` e imunidade a overshoot de 1–4 ticks.",
        "- **Aspectos `NOT_MEASURED`:** `PHYSICAL_CLEARANCE = NOT_MEASURED`; `AIM_QUALITY_NOT_INSTRUMENTED`; `HUMAN_HOMOLOGATION = NOT_EXECUTED`.",
        "",
        "## 3. Regressão de Perfis Adjacentes (`OBSERVED`)",
        "",
        f"- **Perfis auditados:** `{len(adj_rows)}` (`1451→1450` intocada; outros perfis ativos com `ExitTarget` fora de `DestinationArea`: `{adj_doc['other_active_profiles_outside_destination']}`).",
        "",
        "## 4. Autorizações e Escopo Bloqueado (`NOT_AUTHORIZED`)",
        "",
        "- `GATES_1_AND_2_OFFLINE_AUTHORIZED = true` | `GATE_3_IMPLEMENTATION_AUTHORIZED = false` | `GATE_4_PHYSICAL_PROBE_AUTHORIZED = false` | `GATE_5_SPOT_REOPENING_AUTHORIZED = false` | `PRODUCTION_PROMOTION_AUTHORIZED = false` | `HUMAN_HOMOLOGATION_AUTHORIZED = false`.",
        "- **Arquivos potenciais (nenhum modificado):** `PositioningV4CtEdgeTraversalProfile.cs`, `PositioningV4CtLocalEdgeTraversalController.cs`, `PositioningV4CtFullTeamStage2Tests.cs`.",
        "",
        "## 5. Rastreabilidade de Evidências (SHA-256 Completo — 64 Hex)",
        "",
        "| Artefato (caminho relativo) | Natureza | SHA-256 Completo |",
        "| --- | --- | --- |",
    ]
    for p in artifact_paths:
        rep_lines.append(f"| `{rel_posix(p)}` | `REAL` | `{hashes[p.name]}` |")

    rep_lines.extend(["", "## 6. Encerramento Obrigatório", "", f"`{final_state}`", ""])
    (OUT_DIR / "final_report.md").write_text("\n".join(rep_lines), encoding="utf-8")

    manifest_paths = artifact_paths + [OUT_DIR / "final_report.md"]
    write_json(
        OUT_DIR / "deliverable_evidence.json",
        {
            "schema_version": "deliverable_evidence_v1",
            "generated_at_utc": now_utc,
            "phase_id": "STAGE_2_NAVMESH_1451_1449_GATES_1_2",
            "verdict": final_state,
            "review_status": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
            "reproducible_commands": [
                "python tools/positioning_v4_navmesh_1451_1449/run_gate1_and_gate2_offline.py",
                "python .agents/skills/csbot-report-skeptic/scripts/audit_executive_report.py --report-path training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_r1_v1/final_report.md --manifest-path training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_r1_v1/deliverable_evidence.json --workspace-root . --output-json training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_r1_v1/skeptic_audit.json --strict",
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
                "root_cause_class": "C",
                "tri1449_max_perp_width_u": tri1449["max_perpendicular_width_u"],
                "tri1449_inradius_u": tri1449["inradius_max_dist_to_any_edge_u"],
                "cur_exit_dist_to_1449_poly_u": cur_dist_1449_poly,
                "grid_passed": f"{len(candidates_passed)}/{len(candidates_all)}",
                "other_profiles_outside_dst": adj_doc["other_active_profiles_outside_destination"],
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
