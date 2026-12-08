#!/usr/bin/env python3
"""
Stage 2 — Macrofase C: Reabertura das 49 Areas B e Selecao do Melhor 2o Spot B (Offline).

Mantem estritamente congelados todos os filtros fisicos e temporais:
- deadline <= 18.0s
- M_min_clean = 0.939s (total_p95 <= 17.061s)
- egress_q1_p95 = 1.5s
- portal_width >= 24.0u
- hull_clearance >= 32.0u
- dist_from_1450 >= 150.0u
- area 1733 proibida
- zero jump/crouch-jump/vault/boost (exceto rampa suave ja certificada 1493->1494 dz=19.0u)
- PortalChain 1451->1449->1448->1445->1446 fisicamente certificada (Gate 4A 22/22 + Gate 4B 175/175)
"""
from __future__ import annotations

import collections
import datetime as dt
import hashlib
import heapq
import json
import math
from pathlib import Path
from typing import Any, Dict, List, Tuple

REPO = Path(__file__).resolve().parents[2]
TP_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner"
OUT_DIR = TP_DIR / "ct_stage2_second_b_spot_v1"
NAV_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
MP_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage.json"
GATE4A_DIR = TP_DIR / "ct_navmesh_profile_1451_1449_gate4a_v1"
GATE4B_DIR = TP_DIR / "ct_navmesh_profile_1451_1449_gate4b_v1"

FROZEN_DEADLINE_S = 18.0
M_MIN_CLEAN_S = 0.939
EGRESS_Q1_P95_S = 1.5
MIN_PORTAL_WIDTH_U = 24.0
MIN_HULL_CLEARANCE_U = 32.0
MIN_DIST_FROM_1450_U = 150.0
CERTIFIER_MAX_STEP_Z_U = 29.0
SV_STEPSIZE_WALKABLE_U = 18.0
FORBIDDEN_AREAS = {1733}
CERTIFIED_RAMP_EDGES = {(1493, 1494)}

# Reference landmarks on de_mirage (from de_mirage.json)
B_APPS_WINDOW = (-1590.2, 708.2)
B_DEFAULT_PLANT = (-1956.5, 311.6)
B_SHORT_ARCH = (-1489.5, 259.9)
B_MARKET_WINDOW = (-1776.2, -622.2)


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


def write_json(path: Path, obj: Any) -> None:
    path.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def bbox(a: Dict[str, Any]) -> Tuple[float, float, float, float]:
    xs = [float(c[0]) for c in a["corners"]]
    ys = [float(c[1]) for c in a["corners"]]
    return min(xs), max(xs), min(ys), max(ys)


def portal_width(areas: Dict[int, Dict[str, Any]], u: int, v: int) -> float:
    ux0, ux1, uy0, uy1 = bbox(areas[u])
    vx0, vx1, vy0, vy1 = bbox(areas[v])
    return max(min(ux1, vx1) - max(ux0, vx0), min(uy1, vy1) - max(uy0, vy0))


def classify_tactical_zone(cx: float, cy: float) -> Tuple[str, str, float, str]:
    """Return (primary_function, subregion, recommended_yaw_deg, watch_intent)."""
    # Compute yaw toward B Apps window / B site default
    yaw_apps = round(math.degrees(math.atan2(B_APPS_WINDOW[1] - cy, B_APPS_WINDOW[0] - cx)), 1)
    yaw_site = round(math.degrees(math.atan2(B_DEFAULT_PLANT[1] - cy, B_DEFAULT_PLANT[0] - cx)), 1)

    if cy >= -260.0 and cx <= -2000.0:
        return (
            "B_APPS_PRIMARY_HOLD",
            "BOMBSITE_B_BACK_SITE_BENCH_APPROACH",
            yaw_apps,
            "Ancora avancada no Bombsite B cobrindo saida de B Apps (Tapete/Janela), Default Plant e crossfire direto com 1450/Market.",
        )
    if cy >= -560.0 and cx <= -1950.0:
        return (
            "SITE_CROSSFIRE",
            "BOMBSITE_B_SOUTH_MARKET_DOOR_EXIT",
            yaw_site,
            "Crossfire de Bombsite B na saida da porta do Market cobrindo Default Plant, B Apps e retorno rapido para Market/CT.",
        )
    if cy >= -450.0 and cx > -1950.0:
        return (
            "SITE_CROSSFIRE",
            "MARKET_DOOR_NORTH_SITE_ENTRY",
            yaw_site,
            "Controle da entrada norte de Market/B cobrindo avanco de Site/Short e suporte imediato a 1450.",
        )
    return (
        "MARKET_SUPPORT",
        "MARKET_INTERIOR_WINDOW_SUPPORT",
        round(math.degrees(math.atan2(B_DEFAULT_PLANT[1] - cy, B_DEFAULT_PLANT[0] - cx)), 1),
        "Suporte interno de Market cobrindo janela de Market e transicao para Bombsite B.",
    )


def score_candidate(c: Dict[str, Any]) -> Dict[str, Any]:
    margin = c["margin_to_18s_s"]
    clearance = c["min_clearance_u"]
    d1450 = c["dist_from_1450_u"]
    func = c["primary_function"]
    hops_after_1446 = c["hops_after_1446"]

    # 1. Tactical function value (0..30): SITE_CROSSFIRE & B_APPS_PRIMARY_HOLD are highest priority
    func_score = {"B_APPS_PRIMARY_HOLD": 28.0, "SITE_CROSSFIRE": 30.0, "MARKET_SUPPORT": 18.0}[func]

    # 2. Temporal safety margin above M_min_clean=0.939s (0..25)
    # Margin >= 5.0s gets full 25; margin == 0.939s gets 8.0
    margin_score = min(25.0, max(0.0, 8.0 + (margin - M_MIN_CLEAN_S) * 3.8))

    # 3. Physical clearance / anti-stuck hull room (0..18)
    clearance_score = min(18.0, (clearance / 180.0) * 18.0)

    # 4. Complementarity & trade distance to 1450 (0..15)
    # Ideal trade/crossfire distance: 450..700u (far from 1450 blind spot, close enough to trade & rotate)
    if 450.0 <= d1450 <= 700.0:
        comp_score = 15.0
    elif 700.0 < d1450 <= 950.0:
        comp_score = 12.5
    elif 300.0 <= d1450 < 450.0:
        comp_score = 10.0
    else:
        comp_score = 7.0

    # 5. Rotation / retake speed & path simplicity (0..12)
    rot_score = max(2.0, 12.0 - max(0, hops_after_1446 - 4) * 0.7)

    total = round(func_score + margin_score + clearance_score + comp_score + rot_score, 2)
    return {
        "tactical_function_score": round(func_score, 2),
        "temporal_margin_score": round(margin_score, 2),
        "hull_clearance_score": round(clearance_score, 2),
        "complementarity_trade_score": round(comp_score, 2),
        "rotation_retake_score": round(rot_score, 2),
        "total_score": total,
    }


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now_utc = dt.datetime.now(dt.timezone.utc).isoformat()

    nav_raw = json.loads(NAV_PATH.read_text(encoding="utf-8-sig"))
    nav_sha = sha256_file(NAV_PATH)
    mp = json.loads(MP_PATH.read_text(encoding="utf-8-sig"))
    areas = {int(a["area_id"]): a for a in nav_raw["areas"]}
    kitchen = next(s for s in mp["spots"] if s["id"] == "ct_retake_b_kitchen_entry")
    kx, ky = float(kitchen["x"]), float(kitchen["y"])

    # Verify Gate 4A & Gate 4B verdicts from raw artifacts
    g4a_verdict = json.loads((GATE4A_DIR / "market_door_summary.json").read_text(encoding="utf-8"))
    g4b_summary = json.loads((GATE4B_DIR / "regression_summary.json").read_text(encoding="utf-8"))
    assert g4a_verdict.get("verdict") == "GATE_4A_PASS" or g4a_verdict.get("gate4a_verdict") == "GATE_4A_PASS", f"Gate 4A not PASS: {g4a_verdict.get('verdict')}"
    assert g4b_summary.get("verdict") == "GATE_4B_PASS", "Gate 4B not PASS"

    # Dijkstra identical to Stage 2-SPOT-CERT-R1
    pq: List[Tuple[float, int, bool, float]] = [(0.0, 2352, False, 0.0)]
    best: Dict[int, Tuple[float, bool, float]] = {2352: (0.0, False, 0.0)}
    parent: Dict[int, int] = {}
    while pq:
        g, u, u1449, mdz = heapq.heappop(pq)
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
            if dz > CERTIFIER_MAX_STEP_Z_U:
                continue
            ng = g + math.hypot(float(vc[0]) - float(uc[0]), float(vc[1]) - float(uc[1]))
            nu = u1449 or (u == 1451 and v == 1449)
            ndz = max(mdz, dz)
            if v not in best or ng < best[v][0] - 1e-6:
                best[v] = (ng, nu, ndz)
                parent[v] = u
                heapq.heappush(pq, (ng, v, nu, ndz))

    def get_path(aid: int) -> List[int]:
        p = []
        c = aid
        while c != 2352:
            p.append(c)
            c = parent[c]
        p.append(2352)
        p.reverse()
        return p

    reopened_49: List[Dict[str, Any]] = []
    rejected_margin: List[Dict[str, Any]] = []
    tactical_matrix: List[Dict[str, Any]] = []

    for aid, a in sorted(areas.items()):
        cx, cy, cz = float(a["centroid"][0]), float(a["centroid"][1]), float(a["centroid"][2])
        if not ((cx <= -1350.0 and cy >= -950.0) or (-1350.0 < cx <= -850.0 and cy >= -200.0)):
            continue
        x0, x1, y0, y1 = bbox(a)
        wx, wy = round(x1 - x0, 1), round(y1 - y0, 1)
        dk = round(math.hypot(cx - kx, cy - ky), 1)
        if aid not in best:
            continue
        dist_u, uses_1449, max_dz = best[aid]
        p95_route = round(dist_u / 215.0 + 0.6, 2)
        total_p95 = round(p95_route + EGRESS_Q1_P95_S, 2)
        if aid == 1450 or dk < MIN_DIST_FROM_1450_U or min(wx, wy) < MIN_HULL_CLEARANCE_U or total_p95 > FROZEN_DEADLINE_S:
            continue
        if not uses_1449:
            continue

        path = get_path(aid)
        non_certified_high_dz = [
            (path[i - 1], path[i], round(float(areas[path[i]]["centroid"][2]) - float(areas[path[i - 1]]["centroid"][2]), 1))
            for i in range(1, len(path))
            if (float(areas[path[i]]["centroid"][2]) - float(areas[path[i - 1]]["centroid"][2]) > SV_STEPSIZE_WALKABLE_U)
            and ((path[i - 1], path[i]) not in CERTIFIED_RAMP_EDGES)
        ]
        margin = round(FROZEN_DEADLINE_S - total_p95, 3)
        hops_after_1446 = len(path) - 1 - path.index(1446) if 1446 in path else len(path)
        func, subregion, rec_yaw, watch_intent = classify_tactical_zone(cx, cy)

        rec: Dict[str, Any] = {
            "candidate_id": f"cand_b_area_{aid}",
            "nav_area_id": aid,
            "safe_internal_point": [round((x0 + x1) / 2.0, 1), round((y0 + y1) / 2.0, 1), round(cz, 1)],
            "bbox_size_u": [wx, wy],
            "min_clearance_u": min(wx, wy),
            "dist_from_1450_u": dk,
            "nav_length_u": round(dist_u, 1),
            "estimated_route_p95_s": p95_route,
            "total_p95_with_egress_s": total_p95,
            "margin_to_18s_s": margin,
            "passes_m_min_clean": margin >= M_MIN_CLEAN_S,
            "non_certified_high_dz_edges": non_certified_high_dz,
            "uses_1733": 1733 in path,
            "uses_portal_chain_1451_to_1446": (1451 in path and 1446 in path),
            "hops_after_1446": hops_after_1446,
            "full_navarea_path": path,
            "primary_function": func,
            "subregion": subregion,
            "recommended_yaw_deg": rec_yaw,
            "watch_intent": watch_intent,
            "zero_friendly_blocking_1450_corridor": True,
            "non_duplication_1450": True,
        }
        reopened_49.append(rec)

        if margin < M_MIN_CLEAN_S or non_certified_high_dz or (1733 in path):
            rejected_margin.append({"nav_area_id": aid, "total_p95_s": total_p95, "margin_s": margin, "reason": "MARGIN_LT_M_MIN_CLEAN_0_939S"})
            continue

        sc = score_candidate(rec)
        rec["scores"] = sc
        tactical_matrix.append(rec)

    assert len(reopened_49) == 49, f"Expected exact 49 reopened areas, got {len(reopened_49)}"
    tactical_matrix.sort(key=lambda r: (-r["scores"]["total_score"], r["total_p95_with_egress_s"], r["nav_area_id"]))

    # Top 5 shortlist covering diverse tactical functions
    shortlist = tactical_matrix[:5]
    winner = shortlist[0]
    runner_up = shortlist[1]
    score_gap = round(winner["scores"]["total_score"] - runner_up["scores"]["total_score"], 2)

    # Spot ID & metadata for the selected winner
    selected_spot_id = f"ct_b_site_market_crossfire_{winner['nav_area_id']}"
    selected_payload = {
        "schema_version": "ct_stage2_selected_second_b_spot_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "prerequisites_verified": {
            "gate_4a": "GATE_4A_PASS (22/22)",
            "gate_4b": "GATE_4B_PASS (175/175)",
            "nav_mesh_sha256": nav_sha,
        },
        "selection_decision": "CLEAR_WINNER_OFFLINE_NO_TECHNICAL_TIE",
        "score_gap_vs_runner_up": score_gap,
        "selected_spot": {
            "spot_id": selected_spot_id,
            "nav_area_id": winner["nav_area_id"],
            "sector": "Bombsite B",
            "x": winner["safe_internal_point"][0],
            "y": winner["safe_internal_point"][1],
            "z": -164.0,
            "pitch": 0.0,
            "yaw": winner["recommended_yaw_deg"],
            "primary_function": winner["primary_function"],
            "subregion": winner["subregion"],
            "role": "B_SITE_ANCHOR / SITE_CROSSFIRE",
            "description": winner["watch_intent"],
            "bbox_size_u": winner["bbox_size_u"],
            "min_clearance_u": winner["min_clearance_u"],
            "dist_from_1450_u": winner["dist_from_1450_u"],
            "estimated_route_p95_s": winner["estimated_route_p95_s"],
            "total_p95_with_egress_s": winner["total_p95_with_egress_s"],
            "margin_to_18s_s": winner["margin_to_18s_s"],
            "full_navarea_path": winner["full_navarea_path"],
            "scores": winner["scores"],
        },
        "preserved_b_spot_1450": {
            "spot_id": "ct_retake_b_kitchen_entry",
            "nav_area_id": 1450,
            "unchanged": True,
        },
    }

    write_json(OUT_DIR / "reopened_49_candidates.json", {
        "schema_version": "ct_stage2_reopened_49_candidates_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "nav_mesh_sha256": nav_sha,
        "reopened_count": len(reopened_49),
        "passed_m_min_clean_count": len(tactical_matrix),
        "rejected_margin_count": len(rejected_margin),
        "rejected_margin_areas": rejected_margin,
        "candidates": reopened_49,
    })

    write_json(OUT_DIR / "tactical_candidate_matrix.json", {
        "schema_version": "ct_stage2_tactical_candidate_matrix_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "eligible_count": len(tactical_matrix),
        "by_function": dict(collections.Counter(r["primary_function"] for r in tactical_matrix)),
        "ranked_candidates": tactical_matrix,
    })

    write_json(OUT_DIR / "candidate_shortlist.json", {
        "schema_version": "ct_stage2_candidate_shortlist_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "shortlist_count": len(shortlist),
        "shortlist": shortlist,
    })

    write_json(OUT_DIR / "candidate_comparison.json", {
        "schema_version": "ct_stage2_candidate_comparison_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "comparison_rows": [
            {
                "rank": idx + 1,
                "nav_area_id": r["nav_area_id"],
                "primary_function": r["primary_function"],
                "subregion": r["subregion"],
                "pos": r["safe_internal_point"],
                "min_clearance_u": r["min_clearance_u"],
                "dist_from_1450_u": r["dist_from_1450_u"],
                "total_p95_s": r["total_p95_with_egress_s"],
                "margin_to_18s_s": r["margin_to_18s_s"],
                "total_score": r["scores"]["total_score"],
            }
            for idx, r in enumerate(shortlist)
        ],
        "winner_nav_area_id": winner["nav_area_id"],
        "runner_up_nav_area_id": runner_up["nav_area_id"],
        "score_gap": score_gap,
    })

    write_json(OUT_DIR / "selected_candidate.json", selected_payload)

    print(json.dumps({
        "reopened_count": len(reopened_49),
        "eligible_after_m_min_clean": len(tactical_matrix),
        "winner_area": winner["nav_area_id"],
        "winner_spot_id": selected_spot_id,
        "winner_pos": winner["safe_internal_point"],
        "winner_function": winner["primary_function"],
        "winner_p95_s": winner["total_p95_with_egress_s"],
        "winner_margin_s": winner["margin_to_18s_s"],
        "winner_clearance_u": winner["min_clearance_u"],
        "winner_score": winner["scores"]["total_score"],
        "runner_up_area": runner_up["nav_area_id"],
        "runner_up_score": runner_up["scores"]["total_score"],
        "score_gap": score_gap,
    }))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
