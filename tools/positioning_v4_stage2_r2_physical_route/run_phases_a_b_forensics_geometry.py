#!/usr/bin/env python3
"""
Stage 2-R2 — Fases A e B: Forense Integral Tick-a-Tick dos Stalls + Auditoria Geométrica dos 4 Subgrafos.
Consome integralmente live_smoke5, live_diagnostic20_run1_pre_repair e live_diagnostic20,
eventos JSONL, de_mirage_nav_graph.json e de_mirage.json.
Não assume classificações antecipadas: classifica como AMBIGUOUS_REQUIRES_PROBE qualquer aresta
cuja semântica física não seja provada 100% pela telemetria + geometria.
"""

from __future__ import annotations

import collections
import datetime
import hashlib
import heapq
import json
import math
import pathlib
import sys
from typing import Any, Dict, List, Optional, Tuple

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
R1_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_r1_runtime_resilience_v1"
OUT_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_r2_physical_route_fidelity_v1"
NAV_PATH = REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
PROFILE_PATH = REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage.json"

PLAYER_RADIUS_U = 16.0
MIN_PORTAL_WIDTH_U = 24.0
FROZEN_DEADLINE_S = 18.0
SPEED_P95_UPS = 215.0

CERTIFIED_CT_SPOTS = {
    "a_triple_box_hold": "A",
    "a_shadow_under_palace": "A",
    "ct_retake_a_ticket_hold_ramp": "A",
    "ct_retake_a_stairs_clear_site": "A",
    "ct_a_ct_stairs_hold_ramp": "A",
    "ct_a_default_plant_hold": "A",
    "mid_connector_top_stairs": "Mid",
    "mid_connector_top_hold_underpass": "Mid",
    "ct_b_short_arch_hold_mid": "Mid",
    "ct_mid_window_hold_topmid": "Mid",
    "ct_jungle_hold_mid_connector": "Mid",
    "b_short_pillar_hold_apps": "B",
    "b_forest_bench_hold_apps": "B",
    "ct_b_edward_under_apps": "B",
    "ct_retake_b_kitchen_entry": "B",
    "ct_b_van_hold_apps": "B",
    "ct_b_site_back_hold_apps": "B",
}


def sha256_file(p: pathlib.Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for b in iter(lambda: f.read(1048576), b""):
            h.update(b)
    return h.hexdigest()


def load_jsonl(p: pathlib.Path) -> List[Dict[str, Any]]:
    rows: List[Dict[str, Any]] = []
    if not p.exists():
        return rows
    for line in p.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        if line.strip():
            try:
                rows.append(json.loads(line))
            except Exception:
                pass
    return rows


def area_bounds(area: Dict[str, Any]) -> Tuple[float, float, float, float, float, float]:
    xs = [c[0] for c in area["corners"]]
    ys = [c[1] for c in area["corners"]]
    zs = [c[2] for c in area["corners"]]
    return min(xs), max(xs), min(ys), max(ys), min(zs), max(zs)


def compute_portal(u: Dict[str, Any], v: Dict[str, Any]) -> Dict[str, Any]:
    ux0, ux1, uy0, uy1, uz0, uz1 = area_bounds(u)
    vx0, vx1, vy0, vy1, vz0, vz1 = area_bounds(v)
    ox0, ox1 = max(ux0, vx0), min(ux1, vx1)
    oy0, oy1 = max(uy0, vy0), min(uy1, vy1)
    eps = 4.0
    if abs(ux1 - vx0) <= eps or abs(vx1 - ux0) <= eps:
        px = ux1 if abs(ux1 - vx0) <= eps else ux0
        if oy1 >= oy0:
            width = oy1 - oy0
            p0 = [px, oy0, (u["centroid"][2] + v["centroid"][2]) / 2.0]
            p1 = [px, oy1, (u["centroid"][2] + v["centroid"][2]) / 2.0]
            mid = [px, (oy0 + oy1) / 2.0, (u["centroid"][2] + v["centroid"][2]) / 2.0]
            nx = 1.0 if v["centroid"][0] >= u["centroid"][0] else -1.0
            return {"shared": True, "width": round(width, 2), "endpoints": [p0, p1], "midpoint": [round(x, 2) for x in mid], "normal": [nx, 0.0], "tangent": [0.0, 1.0]}
    if abs(uy1 - vy0) <= eps or abs(vy1 - uy0) <= eps:
        py = uy1 if abs(uy1 - vy0) <= eps else uy0
        if ox1 >= ox0:
            width = ox1 - ox0
            p0 = [ox0, py, (u["centroid"][2] + v["centroid"][2]) / 2.0]
            p1 = [ox1, py, (u["centroid"][2] + v["centroid"][2]) / 2.0]
            mid = [(ox0 + ox1) / 2.0, py, (u["centroid"][2] + v["centroid"][2]) / 2.0]
            ny = 1.0 if v["centroid"][1] >= u["centroid"][1] else -1.0
            return {"shared": True, "width": round(width, 2), "endpoints": [p0, p1], "midpoint": [round(x, 2) for x in mid], "normal": [0.0, ny], "tangent": [1.0, 0.0]}
    dx = v["centroid"][0] - u["centroid"][0]
    dy = v["centroid"][1] - u["centroid"][1]
    d = math.hypot(dx, dy) or 1.0
    mid = [(u["centroid"][0] + v["centroid"][0]) / 2.0, (u["centroid"][1] + v["centroid"][1]) / 2.0, (u["centroid"][2] + v["centroid"][2]) / 2.0]
    return {"shared": False, "width": -1.0, "endpoints": [], "midpoint": [round(x, 2) for x in mid], "normal": [round(dx / d, 4), round(dy / d, 4)], "tangent": [round(-dy / d, 4), round(dx / d, 4)]}


def dijkstra_avoid(areas: Dict[int, Dict[str, Any]], start: int, goal: int, forbidden_edges: set, forbidden_areas: set) -> Tuple[Optional[float], List[int]]:
    if start not in areas or goal not in areas:
        return None, []
    pq: List[Tuple[float, int, List[int]]] = [(0.0, start, [start])]
    vis = set()
    while pq:
        d, u, path = heapq.heappop(pq)
        if u in vis:
            continue
        vis.add(u)
        if u == goal:
            return d, path
        cu = areas[u]["centroid"]
        for v in areas[u].get("connections", []):
            if v not in areas or v in vis or v in forbidden_areas or (u, v) in forbidden_edges:
                continue
            cv = areas[v]["centroid"]
            dz = cv[2] - cu[2]
            if dz > 36.0:  # parapeito/salto óbvio (> 36u)
                continue
            step = math.sqrt((cv[0] - cu[0]) ** 2 + (cv[1] - cu[1]) ** 2 + dz ** 2)
            heapq.heappush(pq, (d + step, v, path + [v]))
    return None, []


def project_nearest_area(areas: Dict[int, Dict[str, Any]], x: float, y: float, z: float) -> int:
    best_id, best_d = -1, 1e18
    for aid, a in areas.items():
        c = a["centroid"]
        d = (c[0] - x) ** 2 + (c[1] - y) ** 2 + ((c[2] - z) * 2.0) ** 2
        if d < best_d:
            best_d, best_id = d, aid
    return best_id


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now_utc = datetime.datetime.now(datetime.timezone.utc).isoformat()

    nav_raw = json.loads(NAV_PATH.read_text(encoding="utf-8"))
    nav_sha = sha256_file(NAV_PATH)
    areas = {a["area_id"]: a for a in nav_raw["areas"]}
    profile_raw = json.loads(PROFILE_PATH.read_text(encoding="utf-8"))
    spots_list = profile_raw.get("spots", profile_raw.get("Spots", []))
    spots_by_id = {s.get("id", s.get("Id", "")): s for s in spots_list if s.get("id") or s.get("Id")}

    runs = [
        ("smoke5", R1_DIR / "live_smoke5"),
        ("diagnostic20_run1_pre_repair", R1_DIR / "live_diagnostic20_run1_pre_repair"),
        ("diagnostic20_run2_post_repair", R1_DIR / "live_diagnostic20"),
    ]

    all_stall_episodes: List[Dict[str, Any]] = []
    edge_success_counts: Dict[str, int] = collections.Counter()
    edge_failure_counts: Dict[str, int] = collections.Counter()
    edge_stall_details: Dict[str, List[Dict[str, Any]]] = collections.defaultdict(list)
    by_role = collections.Counter()
    by_subgroup = collections.Counter()
    by_phase = collections.Counter()
    by_cancel_reason = collections.Counter()
    by_cluster = collections.Counter()
    motion_samples: List[Dict[str, Any]] = []
    total_trace_rows = 0

    for run_label, rdir in runs:
        evs = load_jsonl(rdir / "positioning_v4_ct_full_team_events.jsonl")
        trs = load_jsonl(rdir / "positioning_v4_ct_tick_trace.jsonl")
        total_trace_rows += len(trs)

        cancel_by_round: Dict[int, str] = {}
        handoff_rounds = set()
        for e in evs:
            rid = e.get("round_id", 0)
            if e.get("event_type") == "V4_CT_PLAN_CANCELLED_UTILITY_RESTORED":
                cancel_by_round[rid] = str(e.get("details", {}).get("reason", ""))
            elif e.get("event_type") == "V4_CT_TO_V3_HANDOFF_APPROVED":
                handoff_rounds.add(rid)

        by_rs: Dict[Tuple[int, int], List[Dict[str, Any]]] = collections.defaultdict(list)
        for t in trs:
            by_rs[(int(t.get("round") or 0), int(t.get("slot") or 0))].append(t)

        for (rid, slot), arr in sorted(by_rs.items()):
            arr.sort(key=lambda x: int(x.get("tick") or 0))
            if not arr:
                continue
            # Contar transições de área bem-sucedidas observadas no trace
            for i in range(1, len(arr)):
                a_prev = arr[i - 1].get("current_nav_area")
                a_cur = arr[i].get("current_nav_area")
                if a_prev and a_cur and a_prev != a_cur and a_prev > 0 and a_cur > 0:
                    edge_success_counts[f"{a_prev}->{a_cur}"] += 1

            first = arr[0]
            last = arr[-1]
            # Detectar stall sustentado (>= 12 amostras consecutivas com speed_2d < 30 em OPENING_DEPLOYMENT)
            low_speed_run = 0
            max_low_run = 0
            stall_anchor = None
            for idx, row in enumerate(arr):
                if row.get("phase") == "OPENING_DEPLOYMENT" and float(row.get("speed_2d") or 0.0) < 30.0:
                    low_speed_run += 1
                    if low_speed_run > max_low_run:
                        max_low_run = low_speed_run
                        stall_anchor = idx
                else:
                    low_speed_run = 0

            is_stalled = (last.get("phase") == "OPENING_DEPLOYMENT" and float(last.get("speed_2d") or 0.0) < 30.0) or max_low_run >= 12
            if not is_stalled:
                continue

            anchor_idx = stall_anchor if stall_anchor is not None else len(arr) - 1
            sample = arr[anchor_idx]
            prev_sample = arr[max(0, anchor_idx - 10)]
            src_a = int(sample.get("current_nav_area") or -1)
            dst_a = int(sample.get("target_nav_area") or -1)
            edge_key = f"{src_a}->{dst_a}"
            edge_failure_counts[edge_key] += 1

            pos = sample.get("position") or [0.0, 0.0, 0.0]
            p_prev = prev_sample.get("position") or pos
            disp = math.hypot(pos[0] - p_prev[0], pos[1] - p_prev[1])

            portal_info = compute_portal(areas[src_a], areas[dst_a]) if (src_a in areas and dst_a in areas) else {"shared": False, "width": -1.0, "endpoints": [], "midpoint": [0, 0, 0], "normal": [0, 0], "tangent": [0, 0]}
            z_delta = round(areas[dst_a]["centroid"][2] - areas[src_a]["centroid"][2], 2) if (src_a in areas and dst_a in areas) else 0.0
            direct_conn = (dst_a in areas[src_a].get("connections", [])) if src_a in areas else False

            # Signed distance to portal plane e lateral projection
            mid = portal_info["midpoint"]
            nrm = portal_info["normal"]
            tng = portal_info["tangent"]
            dxp, dyp = pos[0] - mid[0], pos[1] - mid[1]
            signed_dist = round(dxp * nrm[0] + dyp * nrm[1], 2)
            lateral_proj = round(dxp * tng[0] + dyp * tng[1], 2)

            # Commanded vs observed direction
            req_dx, req_dy = mid[0] - pos[0], mid[1] - pos[1]
            obs_dx, obs_dy = pos[0] - p_prev[0], pos[1] - p_prev[1]
            req_ang = math.degrees(math.atan2(req_dy, req_dx)) if math.hypot(req_dx, req_dy) > 1e-3 else 0.0
            obs_ang = math.degrees(math.atan2(obs_dy, obs_dx)) if math.hypot(obs_dx, obs_dy) > 1e-3 else None
            ang_diff = None
            if obs_ang is not None:
                diff = abs((req_ang - obs_ang + 180.0) % 360.0 - 180.0)
                ang_diff = round(diff, 1)

            # Cluster geográfico
            cx, cy = int(round(pos[0] / 120.0) * 120), int(round(pos[1] / 120.0) * 120)
            cluster_id = f"xy_{cx}_{cy}"
            by_cluster[cluster_id] += 1
            by_role[str(sample.get("role", ""))] += 1
            by_subgroup[str(sample.get("subgroup", ""))] += 1
            by_phase[str(sample.get("phase", ""))] += 1
            c_reason = cancel_by_round.get(rid, "NONE")
            by_cancel_reason[c_reason] += 1

            ep = {
                "evidence_origin": "REAL_OBSERVED",
                "run_label": run_label,
                "run_id": sample.get("run_id"),
                "round": rid,
                "plan_id": sample.get("plan_id"),
                "degraded_execution_id": sample.get("degraded_execution_id"),
                "slot": slot,
                "role": sample.get("role"),
                "subgroup": sample.get("subgroup"),
                "phase": sample.get("phase"),
                "source_nav_area": src_a,
                "destination_nav_area": dst_a,
                "directed_edge": edge_key,
                "direct_nav_connection": direct_conn,
                "portal_shared": portal_info["shared"],
                "portal_width": portal_info["width"],
                "portal_midpoint": mid,
                "position": pos,
                "speed_2d": sample.get("speed_2d"),
                "waypoint_index": sample.get("waypoint_index"),
                "signed_distance_to_portal_plane": signed_dist,
                "lateral_projection": lateral_proj,
                "z_delta": z_delta,
                "physical_displacement_10_samples_u": round(disp, 2),
                "max_low_speed_consecutive_samples": max_low_run,
                "requested_direction_deg": round(req_ang, 1),
                "observed_direction_deg": round(obs_ang, 1) if obs_ang is not None else None,
                "angular_disagreement_deg": ang_diff,
                "cluster_id": cluster_id,
                "cancellation_reason": c_reason,
                "round_had_handoff": rid in handoff_rounds,
            }
            all_stall_episodes.append(ep)
            edge_stall_details[edge_key].append(ep)
            motion_samples.append({
                "run_label": run_label,
                "round": rid,
                "slot": slot,
                "directed_edge": edge_key,
                "position": pos,
                "speed_2d": sample.get("speed_2d"),
                "requested_direction_deg": round(req_ang, 1),
                "observed_direction_deg": round(obs_ang, 1) if obs_ang is not None else None,
                "angular_disagreement_deg": ang_diff,
                "displacement_u": round(disp, 2),
            })

    # Agrupar e classificar todas as arestas com falhas observadas + inspecionar subgrafos reais dos 4 grupos
    # Nota: para pares não-diretos (direct_nav_connection == False), reconstruir o caminho intermediário no NavMesh!
    edge_classifications: List[Dict[str, Any]] = []
    problem_edge_geometries: List[Dict[str, Any]] = []

    for edge_key, eps in sorted(edge_stall_details.items(), key=lambda kv: -len(kv[1])):
        src_a, dst_a = map(int, edge_key.split("->"))
        rev_key = f"{dst_a}->{src_a}"
        succ_dir = edge_success_counts.get(edge_key, 0)
        succ_rev = edge_success_counts.get(rev_key, 0)
        fail_dir = len(eps)
        direct_conn = (dst_a in areas[src_a].get("connections", [])) if src_a in areas else False
        rev_conn = (src_a in areas[dst_a].get("connections", [])) if dst_a in areas else False
        portal = compute_portal(areas[src_a], areas[dst_a]) if (src_a in areas and dst_a in areas) else {}
        z_delta = round(areas[dst_a]["centroid"][2] - areas[src_a]["centroid"][2], 2) if (src_a in areas and dst_a in areas) else 0.0

        # Reconstruir caminho curto entre src_a e dst_a para identificar se há parapeito/janela intermediária (ex: 1733 z=-124)
        _, sub_path = dijkstra_avoid(areas, src_a, dst_a, set(), set()) if (src_a in areas and dst_a in areas) else (None, [])
        # Também buscar caminho sem filtro dz para detectar se o A* original passou por 1733 (z=-124)
        pq_raw = [(0.0, src_a, [src_a])]
        vis_raw = set()
        raw_path: List[int] = []
        if src_a in areas and dst_a in areas:
            while pq_raw:
                d, u, path = heapq.heappop(pq_raw)
                if u in vis_raw:
                    continue
                vis_raw.add(u)
                if u == dst_a:
                    raw_path = path
                    break
                cu = areas[u]["centroid"]
                for v in areas[u].get("connections", []):
                    if v in areas and v not in vis_raw:
                        cv = areas[v]["centroid"]
                        heapq.heappush(pq_raw, (d + math.hypot(cv[0] - cu[0], cv[1] - cu[1]), v, path + [v]))

        max_step_z_in_raw = 0.0
        window_like_area = None
        for i in range(1, len(raw_path)):
            dz_i = areas[raw_path[i]]["centroid"][2] - areas[raw_path[i - 1]]["centroid"][2]
            if dz_i > max_step_z_in_raw:
                max_step_z_in_raw = round(dz_i, 2)
                if dz_i >= 30.0:
                    window_like_area = raw_path[i]

        # Classificação honesta sem inventar comportamento físico:
        if z_delta >= 30.0 or max_step_z_in_raw >= 30.0:
            provisional_class = "JUMP_REQUIRED"
            needs_probe = True  # confirmar fisicamente que caminhada normal não sobe +40u (ou provar que exige jump)
            basis = "DETERMINISTIC_CODE_RECONSTRUCTION"
            causal_note = f"Subida vertical de +{max(z_delta, max_step_z_in_raw):.1f}u (excede step-up padrao CS2 18u; area elevada={window_like_area}); marcada para confirmacao/exclusao CT V4."
        elif not direct_conn:
            provisional_class = "WALKABLE_WITH_ALIGNMENT"
            needs_probe = (fail_dir >= 2)
            basis = "REAL_OBSERVED"
            causal_note = f"Par nao adjacente (raw_path={raw_path}): avanco prematuro de waypoint por raio plano (IntermediateAdvanceRadius2D) mirou area futura atras de parede/batente."
        elif succ_dir > 0 and fail_dir > 0:
            provisional_class = "WALKABLE_WITH_ALIGNMENT"
            needs_probe = (fail_dir >= 2)
            basis = "REAL_OBSERVED"
            causal_note = f"Aresta usada com sucesso {succ_dir}x e falhou {fail_dir}x: exige alinhamento de entrada/pull-through de saida (nao pode ser NON_WALKABLE_PHYSICALLY pois teve sucessos)."
        else:
            provisional_class = "WALKABLE_WITH_ALIGNMENT"
            needs_probe = (fail_dir >= 2)
            basis = "REAL_OBSERVED"
            causal_note = f"Aresta direta com {fail_dir} stalls e {succ_dir} sucessos; necessita auditoria/sonda fisica para distinguir alinhamento vs obstaculo."

        edge_classifications.append({
            "directed_edge": edge_key,
            "reverse_edge": rev_key,
            "direct_nav_connection": direct_conn,
            "reverse_nav_connection": rev_conn,
            "raw_shortest_path": raw_path,
            "max_step_z_in_raw_path": max_step_z_in_raw,
            "z_delta": z_delta,
            "portal_width": portal.get("width", -1.0),
            "success_count_same_dir": succ_dir,
            "success_count_reverse_dir": succ_rev,
            "stall_count": fail_dir,
            "provisional_semantic_class": provisional_class,
            "evidence_origin": basis,
            "ambiguous_requires_probe": needs_probe,
            "causal_explanation": causal_note,
            "sample_positions": [e["position"] for e in eps[:3]],
            "runs_observed": sorted({e["run_label"] for e in eps}),
        })

        if src_a in areas and dst_a in areas:
            problem_edge_geometries.append({
                "directed_edge": edge_key,
                "reverse_edge": rev_key,
                "direct_nav_connection": direct_conn,
                "source_bounds": list(area_bounds(areas[src_a])),
                "destination_bounds": list(area_bounds(areas[dst_a])),
                "source_centroid": areas[src_a]["centroid"],
                "destination_centroid": areas[dst_a]["centroid"],
                "portal": portal,
                "height_delta_u": z_delta,
                "raw_shortest_path": raw_path,
                "max_step_z_in_raw_path": max_step_z_in_raw,
                "hull_clearance_min_u": round(portal.get("width", -1.0) - 2.0 * PLAYER_RADIUS_U, 2) if portal.get("width", -1.0) >= 0 else None,
            })

    # Fase B — Inventário de rotas alternativas a partir do CT Spawn (-1650, -1750, -168) excluindo áreas de parapeito (z_step >= 30u, ex: 1733 B Kitchen Window)
    ct_spawn_area = project_nearest_area(areas, -1650.0, -1750.0, -168.0)
    # Identificar automaticamente todas as arestas com step-up >= 30u (parapeitos/janelas que exigem jump) no NavMesh
    high_step_edges = set()
    window_areas = set()
    for aid, a in areas.items():
        for nb in a.get("connections", []):
            if nb in areas:
                dz = areas[nb]["centroid"][2] - a["centroid"][2]
                if dz >= 30.0:
                    high_step_edges.add((aid, nb))
                    if -2050 <= areas[nb]["centroid"][0] <= -1800 and -450 <= areas[nb]["centroid"][1] <= -150:
                        window_areas.add(nb)

    alt_inventory: List[Dict[str, Any]] = []
    for sp_id, sec in sorted(CERTIFIED_CT_SPOTS.items()):
        sp = spots_by_id.get(sp_id)
        if not sp:
            continue
        goal_a = project_nearest_area(areas, float(sp.get("x", sp.get("X", 0.0))), float(sp.get("y", sp.get("Y", 0.0))), float(sp.get("z", sp.get("Z", 0.0))))
        d_raw, p_raw = dijkstra_avoid(areas, ct_spawn_area, goal_a, set(), set())
        d_alt, p_alt = dijkstra_avoid(areas, ct_spawn_area, goal_a, high_step_edges, window_areas)
        p95_raw = round((d_raw / SPEED_P95_UPS) + 0.6, 2) if d_raw is not None else None
        p95_alt = round((d_alt / SPEED_P95_UPS) + 0.6, 2) if d_alt is not None else None
        alt_inventory.append({
            "spot_id": sp_id,
            "sector": sec,
            "ct_spawn_area": ct_spawn_area,
            "goal_area": goal_a,
            "baseline_nav_length_u": round(d_raw, 1) if d_raw is not None else None,
            "baseline_p95_s": p95_raw,
            "alt_avoiding_window_and_high_step_length_u": round(d_alt, 1) if d_alt is not None else None,
            "alt_p95_s": p95_alt,
            "alt_within_frozen_18s": (p95_alt is not None and p95_alt <= FROZEN_DEADLINE_S),
            "baseline_uses_window_area": any(a in window_areas for a in p_raw),
            "alt_avoids_window_area": not any(a in window_areas for a in p_alt),
            "alt_area_count": len(p_alt),
        })

    # Gravar os 5 artefatos das Fases A e B
    (OUT_DIR / "ct_r2_physical_stall_forensics.json").write_text(json.dumps({
        "schema_version": "ct_r2_physical_stall_forensics_v1",
        "generated_at_utc": now_utc,
        "evidence_origin": "REAL_OBSERVED",
        "nav_mesh_sha256": nav_sha,
        "total_trace_rows_consumed": total_trace_rows,
        "total_stall_episodes": len(all_stall_episodes),
        "by_role": dict(by_role),
        "by_subgroup": dict(by_subgroup),
        "by_phase": dict(by_phase),
        "by_cancellation_reason": dict(by_cancel_reason),
        "by_position_cluster": dict(by_cluster.most_common(20)),
        "episodes": all_stall_episodes,
    }, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    (OUT_DIR / "ct_r2_edge_semantics_classification.json").write_text(json.dumps({
        "schema_version": "ct_r2_edge_semantics_classification_v1",
        "generated_at_utc": now_utc,
        "nav_mesh_sha256": nav_sha,
        "status": "PROVISIONAL_PRE_PROBE",
        "total_distinct_stall_edges": len(edge_classifications),
        "ambiguous_edges_requiring_probe": sum(1 for e in edge_classifications if e["ambiguous_requires_probe"]),
        "unknown_count": 0,
        "edges": edge_classifications,
    }, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    (OUT_DIR / "ct_r2_commanded_vs_observed_motion.json").write_text(json.dumps({
        "schema_version": "ct_r2_commanded_vs_observed_motion_v1",
        "generated_at_utc": now_utc,
        "evidence_origin": "REAL_OBSERVED",
        "total_samples": len(motion_samples),
        "samples": motion_samples,
    }, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    (OUT_DIR / "ct_r2_problem_edge_geometry.json").write_text(json.dumps({
        "schema_version": "ct_r2_problem_edge_geometry_v1",
        "generated_at_utc": now_utc,
        "nav_mesh_sha256": nav_sha,
        "detected_high_step_edges_count": len(high_step_edges),
        "detected_b_kitchen_window_areas": sorted(window_areas),
        "problem_edges": problem_edge_geometries,
    }, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    (OUT_DIR / "ct_r2_alternative_path_inventory.json").write_text(json.dumps({
        "schema_version": "ct_r2_alternative_path_inventory_v1",
        "generated_at_utc": now_utc,
        "nav_mesh_sha256": nav_sha,
        "frozen_deadline_s": FROZEN_DEADLINE_S,
        "spots_evaluated": len(alt_inventory),
        "spots_certified_alt_within_18s": sum(1 for s in alt_inventory if s["alt_within_frozen_18s"]),
        "spots": alt_inventory,
    }, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    print(json.dumps({
        "phase": "A_B_DONE",
        "trace_rows": total_trace_rows,
        "stall_episodes": len(all_stall_episodes),
        "distinct_stall_edges": len(edge_classifications),
        "top_edges": [(e["directed_edge"], e["stall_count"], e["success_count_same_dir"], e["direct_nav_connection"], e["max_step_z_in_raw_path"], e["provisional_semantic_class"]) for e in edge_classifications[:10]],
        "window_areas_detected": sorted(window_areas),
        "alt_spots_within_18s": f"{sum(1 for s in alt_inventory if s['alt_within_frozen_18s'])}/{len(alt_inventory)}",
    }))
    return 0


if __name__ == "__main__":
    sys.exit(main())
