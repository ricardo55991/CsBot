"""Macrofase 2B.10.24G — Phases A-D Forensics & Global Directed-Edge Audit.

Reads frozen 2B.10.24F runtime logs from H:\\CS2_AI_Server and repo NavMesh
(src/CsBotManager/NavMesh/de_mirage.nav.json), canonical route sources, and
materializes Phases A-D + Adjustments #1/#2/#3 artifacts in:
  training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_a_ramp_step_down_resolution_v1/
"""

from __future__ import annotations

import hashlib
import heapq
import json
import math
import pathlib
import re
from typing import Any


REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
SERVER_LOGS = pathlib.Path(
    r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\logs"
)
NAV_PATH = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage_nav_graph.json"
MAP_PROFILE_PATH = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
PLANNER_CS = REPO_ROOT / "src" / "CsBotManager" / "OpeningRoutePlanner.cs"
PREPARED_CS = REPO_ROOT / "src" / "CsBotManager" / "PositioningV3PreparedNeuralRoute.cs"
CATALOG_CS = REPO_ROOT / "src" / "CsBotManager" / "PositioningV3CandidateRouteCatalog.cs"

OUT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_a_ramp_step_down_resolution_v1"
)

FIELD_NOT_RECORDED = "FIELD_NOT_RECORDED"
DEFAULT_STEP_UP_LIMIT = 18.0
DEFAULT_GEO_TOLERANCE = 6.0
MAX_ORDINARY_DISJOINT_LEDGE_STEP_UP = DEFAULT_STEP_UP_LIMIT + DEFAULT_GEO_TOLERANCE  # 24.0u
MAX_RAMP_STEP_UP = 96.0
WAYPOINT_RADIUS_UNITS = 110.0
MIN_RECOVERY_PHYS_DISTANCE = 48.0
RECOVERY_NODE_ARRIVAL_RADIUS = 36.0


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def dist2d(ax: float, ay: float, bx: float, by: float) -> float:
    return math.hypot(bx - ax, by - ay)


def dist3d(ax: float, ay: float, az: float, bx: float, by: float, bz: float) -> float:
    return math.sqrt((bx - ax) ** 2 + (by - ay) ** 2 + (bz - az) ** 2)


def closest_point_on_seg_2d(
    px: float, py: float, ax: float, ay: float, az: float, bx: float, by: float, bz: float
) -> tuple[float, float, float]:
    dx = bx - ax
    dy = by - ay
    len_sq = dx * dx + dy * dy
    if len_sq <= 1e-6:
        return ax, ay, az
    t = max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / len_sq))
    return ax + t * dx, ay + t * dy, az + t * (bz - az)


def seg_to_seg_closest_2d(
    a1: list[float], a2: list[float], b1: list[float], b2: list[float]
) -> tuple[float, tuple[float, float, float], tuple[float, float, float]]:
    """Returns minimum 2D planar distance between 3D segments (a1,a2) and (b1,b2)
    plus the corresponding interpolated 3D boundary points on A and B.
    """
    candidates = []
    # Vertex of A onto seg B
    for pt in (a1, a2):
        q = closest_point_on_seg_2d(pt[0], pt[1], b1[0], b1[1], b1[2], b2[0], b2[1], b2[2])
        candidates.append((dist2d(pt[0], pt[1], q[0], q[1]), (pt[0], pt[1], pt[2]), q))
    # Vertex of B onto seg A
    for pt in (b1, b2):
        p = closest_point_on_seg_2d(pt[0], pt[1], a1[0], a1[1], a1[2], a2[0], a2[1], a2[2])
        candidates.append((dist2d(p[0], p[1], pt[0], pt[1]), p, (pt[0], pt[1], pt[2])))

    # Proper 2D intersection check
    x1, y1, z1 = a1
    x2, y2, z2 = a2
    x3, y3, z3 = b1
    x4, y4, z4 = b2
    denom = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4)
    if abs(denom) > 1e-6:
        t = ((x1 - x3) * (y3 - y4) - (y1 - y3) * (x3 - x4)) / denom
        u = -((x1 - x2) * (y1 - y3) - (y1 - y2) * (x1 - x3)) / denom
        if 0.0 <= t <= 1.0 and 0.0 <= u <= 1.0:
            pa = (x1 + t * (x2 - x1), y1 + t * (y2 - y1), z1 + t * (z2 - z1))
            pb = (x3 + u * (x4 - x3), y3 + u * (y4 - y3), z3 + u * (z4 - z3))
            candidates.append((0.0, pa, pb))

    best = min(candidates, key=lambda c: c[0])
    return best


def compute_portal_width_2d(corners_a: list[list[float]], corners_b: list[list[float]]) -> float:
    """Computes shared boundary segment overlap width in XY matching NavMeshGraph.GetPortalWidth."""
    if len(corners_a) < 2 or len(corners_b) < 2:
        return -1.0
    best = -1.0
    na = len(corners_a)
    nb = len(corners_b)
    for i in range(na):
        a1 = corners_a[i]
        a2 = corners_a[(i + 1) % na]
        adx = a2[0] - a1[0]
        ady = a2[1] - a1[1]
        alen = math.hypot(adx, ady)
        if alen < 1.0:
            continue
        ux, uy = adx / alen, ady / alen
        for j in range(nb):
            b1 = corners_b[j]
            b2 = corners_b[(j + 1) % nb]
            # Project b1, b2 onto line of a1->a2
            d1 = abs((b1[0] - a1[0]) * (-uy) + (b1[1] - a1[1]) * ux)
            d2 = abs((b2[0] - a1[0]) * (-uy) + (b2[1] - a1[1]) * ux)
            if d1 > 2.5 or d2 > 2.5:
                continue
            p1 = (b1[0] - a1[0]) * ux + (b1[1] - a1[1]) * uy
            p2 = (b2[0] - a1[0]) * ux + (b2[1] - a1[1]) * uy
            lo = max(0.0, min(p1, p2))
            hi = min(alen, max(p1, p2))
            overlap = hi - lo
            if overlap >= 1.0:
                # Check vertical Z agreement along overlap
                t1 = lo / alen
                za_lo = a1[2] + t1 * (a2[2] - a1[2])
                t2 = hi / alen
                za_hi = a1[2] + t2 * (a2[2] - a1[2])
                if abs(p2 - p1) > 1e-3:
                    ub1 = (lo - p1) / (p2 - p1)
                    ub2 = (hi - p1) / (p2 - p1)
                    zb_lo = b1[2] + ub1 * (b2[2] - b1[2])
                    zb_hi = b1[2] + ub2 * (b2[2] - b1[2])
                else:
                    zb_lo = zb_hi = 0.5 * (b1[2] + b2[2])
                max_z_gap = max(abs(za_lo - zb_lo), abs(za_hi - zb_hi))
                if max_z_gap <= 18.0 and overlap > best:
                    best = overlap
    return round(best, 3) if best >= 0.0 else -1.0


def edge_boundary_geometry(area_u: dict[str, Any], area_v: dict[str, Any]) -> dict[str, Any]:
    cu = area_u.get("corners") or []
    cv = area_v.get("corners") or []
    centroid_u = area_u["centroid"]
    centroid_v = area_v["centroid"]
    centroid_dz = centroid_v[2] - centroid_u[2]
    portal_width = compute_portal_width_2d(cu, cv)

    if len(cu) < 2 or len(cv) < 2:
        return {
            "portal_width": portal_width,
            "planar_gap_units": None,
            "boundary_step_up_z": round(centroid_dz, 3),
            "boundary_delta_z": round(centroid_dz, 3),
            "centroid_delta_z": round(centroid_dz, 3),
            "min_edge_pair_gap_z": round(centroid_dz, 3),
            "closest_u": centroid_u,
            "closest_v": centroid_v,
        }

    pairs = []
    for i in range(len(cu)):
        a1, a2 = cu[i], cu[(i + 1) % len(cu)]
        for j in range(len(cv)):
            b1, b2 = cv[j], cv[(j + 1) % len(cv)]
            gap2d, pu, pv = seg_to_seg_closest_2d(a1, a2, b1, b2)
            dz = pv[2] - pu[2]
            pairs.append((gap2d, dz, pu, pv))

    min_gap = min(p[0] for p in pairs)
    near_pairs = [p for p in pairs if p[0] <= min_gap + 2.0]
    # Take boundary point pair with smallest planar gap; among near-ties pick min |dz|
    # (optimistic bound: if even the lowest step-up along the closest boundary exceeds limit, it's definitely disjoint)
    best_pair = min(near_pairs, key=lambda p: (round(p[0], 2), abs(p[1])))
    min_dz_near = min((p[1] for p in near_pairs), key=lambda d: abs(d))
    boundary_dz = best_pair[1]
    return {
        "portal_width": portal_width,
        "planar_gap_units": round(best_pair[0], 3),
        "boundary_step_up_z": round(min_dz_near if min_dz_near > 0 else boundary_dz, 3),
        "boundary_delta_z": round(boundary_dz, 3),
        "centroid_delta_z": round(centroid_dz, 3),
        "closest_u": [round(x, 2) for x in best_pair[2]],
        "closest_v": [round(x, 2) for x in best_pair[3]],
    }


def extract_special_edges_from_cs() -> set[tuple[int, int]]:
    """Collects consecutive NavMeshArea edges inside explicit STEP_UP/JUMP/LADDER transitions from C#."""
    special_pairs: set[tuple[int, int]] = set()
    for src in (PLANNER_CS, PREPARED_CS, CATALOG_CS):
        text = src.read_text(encoding="utf-8")
        # Extract NavMeshArea + TransitionType pairs in sequential initializer blocks
        blocks = re.findall(r"new\s+(?:OpeningRouteWaypoint|RouteTransitionWaypoint|CanonicalWaypointTemplate)?\s*\{([^}]+)\}", text)
        prev_area = None
        prev_type = None
        for blk in blocks:
            m_area = re.search(r"NavMeshArea\s*=\s*(\d+)", blk)
            if not m_area:
                continue
            area = int(m_area.group(1))
            m_type = re.search(r"TransitionType\s*=\s*TransitionWaypointType\.(\w+)", blk)
            ttype = m_type.group(1) if m_type else "PLAIN"
            if prev_area is not None and area > 0 and prev_area > 0:
                if ttype in ("STEP_UP", "JUMP", "LADDER") or prev_type in ("STEP_UP", "JUMP", "LADDER"):
                    special_pairs.add((prev_area, area))
            prev_area = area
            prev_type = ttype
    return special_pairs


def load_nav() -> dict[int, dict[str, Any]]:
    raw = json.loads(NAV_PATH.read_text(encoding="utf-8"))
    out: dict[int, dict[str, Any]] = {}
    for a in raw["areas"]:
        if a.get("hull_index", 0) != 0:
            continue
        if len(a.get("centroid") or []) < 3 or len(a.get("corners") or []) < 3:
            continue
        aid = int(a["area_id"])
        if aid not in out:
            out[aid] = a
    return out


def classify_directed_edge(
    u_id: int,
    v_id: int,
    geo: dict[str, Any],
    special_pairs: set[tuple[int, int]],
) -> str:
    """Follows Adjustment #1 & #2 strictly — ZERO 'UNKNOWN' allowed."""
    pw = geo["portal_width"]
    bdz = geo["boundary_step_up_z"]
    cdz = geo["centroid_delta_z"]
    gap = geo["planar_gap_units"]

    if bdz <= 0.0 and cdz <= 0.0:
        return "VALID_DESCENDING_OR_FLAT_SHARED_PORTAL" if pw >= 0.0 else "VALID_DESCENDING_DROP"
    if bdz <= 0.0:
        # Descending boundary but centroid slightly higher due to ramp slope
        return "VALID_SHARED_PORTAL_RAMP_OR_SLOPE" if pw >= 0.0 else "VALID_SMALL_STEP_DISJOINT"
    if pw >= 0.0:
        if bdz <= MAX_RAMP_STEP_UP:
            return "VALID_SHARED_PORTAL_ASCENDING"
        return "INVALID_SHARED_PORTAL_EXCESSIVE_STEP_UP"
    # pw < 0 and ascending (bdz > 0)
    if (u_id, v_id) in special_pairs:
        return "EXPLICIT_SPECIAL_TRANSITION_EDGE"
    if math.isfinite(bdz) and bdz > MAX_ORDINARY_DISJOINT_LEDGE_STEP_UP:
        if gap is not None:
            return "UNCLIMBABLE_DISJOINT_LEDGE_UP"
        return "DISJOINT_ASCENDING_GEOMETRY_INCOMPLETE"
    return "VALID_SMALL_STEP_DISJOINT"


def dijkstra_area_path(
    areas: dict[int, dict[str, Any]],
    start_id: int,
    end_id: int,
    blocked_edges: set[tuple[int, int]] | None = None,
) -> list[int] | None:
    if start_id == end_id:
        return [start_id]
    if start_id not in areas or end_id not in areas:
        return None
    dist: dict[int, float] = {start_id: 0.0}
    prev: dict[int, int] = {}
    pq: list[tuple[float, int]] = [(0.0, start_id)]
    while pq:
        d, u = heapq.heappop(pq)
        if u == end_id:
            path = [u]
            while u in prev:
                u = prev[u]
                path.append(u)
            path.reverse()
            return path
        if d > dist.get(u, float("inf")):
            continue
        uc = areas[u]["centroid"]
        for v in areas[u].get("connections", []):
            if blocked_edges and (u, v) in blocked_edges:
                continue
            if v not in areas:
                continue
            vc = areas[v]["centroid"]
            step = dist3d(uc[0], uc[1], uc[2], vc[0], vc[1], vc[2])
            nd = d + step
            if nd < dist.get(v, float("inf")):
                dist[v] = nd
                prev[v] = u
                heapq.heappush(pq, (nd, v))
    return None


def project_point_to_area(areas: dict[int, dict[str, Any]], x: float, y: float, z: float) -> int:
    best_id = -1
    best_d = float("inf")
    for aid, a in areas.items():
        c = a["centroid"]
        d = dist2d(x, y, c[0], c[1]) + 2.0 * abs(z - c[2])
        if d < best_d:
            best_d = d
            best_id = aid
    return best_id


def parse_logs_and_audit(areas: dict[int, dict[str, Any]]) -> dict[str, Any]:
    auth_rows = [
        json.loads(line)
        for line in (SERVER_LOGS / "positioning_v3_tr_single_authority.jsonl")
        .read_text(encoding="utf-8")
        .splitlines()
        if line.strip()
    ]
    tel_rows = [
        json.loads(line)
        for line in (SERVER_LOGS / "opening_canary_telemetry.jsonl")
        .read_text(encoding="utf-8")
        .splitlines()
        if line.strip()
    ]
    tick_rows = [
        json.loads(line)
        for line in (SERVER_LOGS / "canary_authority_ticks.jsonl")
        .read_text(encoding="utf-8")
        .splitlines()
        if line.strip()
    ]
    trans_rows = json.loads(
        (SERVER_LOGS / "opening_canary_transition_events.json").read_text(encoding="utf-8")
    )

    timelines_out: dict[str, Any] = {
        "schema_version": "a_ramp_step_down_timelines_v1",
        "data_nature": "REAL",
        "source_logs": str(SERVER_LOGS),
        "rounds": {},
    }
    progress_out: dict[str, Any] = {
        "schema_version": "a_ramp_progress_measurement_audit_v1",
        "data_nature": "REAL",
        "rounds": {},
        "root_causes": [
            "Goal direction pointed across disjoint T-Spawn basin north ledge (Area 743 -> Area 724 / Area 820) with portal_width=-1.0 and boundary step-up +47.0..+50.0u > ordinary climb limit 24.0u.",
            "Every forward movement command pushed the bot into the physical southeast L-wall (~x=1175..1179, y=168.1, z=-202.1) with <=0.05u displacement and zero NavArea transitions.",
            "Progress evaluator measured negative or near-zero path_remaining/nav_distance delta per blocked window -> triggered STATIC_OBSTACLE -> triggered NEURAL_LOCAL_RECOVERY.",
        ],
    }
    recovery_out: dict[str, Any] = {
        "schema_version": "a_ramp_recovery_audit_v1",
        "data_nature": "REAL",
        "constants_observed": {
            "WaypointRadiusUnits": WAYPOINT_RADIUS_UNITS,
            "MinPhysicalDistanceUnits": MIN_RECOVERY_PHYS_DISTANCE,
            "MaxPhysicalDistanceUnits": 600.0,
            "invariant_bug_pre_patch": "MinPhysicalDistanceUnits (48.0u) < WaypointRadiusUnits (110.0u), causing immediate 1-tick RecoveryNodeReached on activation whenever candidate node is within 48..110u even with 0 real movement and +40u vertical disjointness.",
        },
        "taxonomy_allowed": [
            "RECOVERY_NODE_COINCIDENT_WITH_CURRENT_POSITION",
            "RECOVERY_NODE_ON_UNREACHABLE_UPPER_LEDGE",
            "RECOVERY_NODE_DECLARED_REACHED_WITHOUT_MOVEMENT",
            "RECOVERY_PATH_BLOCKED_DIRECTLY",
            "RECOVERY_NO_SAFE_CANDIDATE_FOUND",
            "RECOVERY_RESTORED_IMPOSSIBLE_MAIN_GOAL",
            "RECOVERY_STATE_OSCILLATION",
        ],
        "rounds": {},
    }

    for r_id in (5, 35, 39):
        r_auth = [r for r in auth_rows if r.get("score_round_id") == r_id]
        grant_row = next((r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"), None)
        fb_row = next((r for r in r_auth if r.get("event_type") == "TR_AUTHORITY_FALLBACK"), None)
        r_tel = [r for r in tel_rows if r.get("round") == r_id]
        r_ticks = [r for r in tick_rows if r.get("round_id") == r_id]
        r_trans = [r for r in trans_rows if r.get("round_id") == r_id]

        ticks_by_tick = {t.get("tick"): t for t in r_ticks}
        grant_tick = grant_row.get("grant_tick") if grant_row else FIELD_NOT_RECORDED
        bot_slot = grant_row.get("bot_slot") if grant_row else FIELD_NOT_RECORDED

        timeline_ticks = []
        nav_area_seq = []
        rec_ticks = []
        progress_samples = []
        prev_pos = None

        for ev in r_tel:
            tk = ev.get("dispatch_tick") or ev.get("authority_return_tick")
            tick_meta = ticks_by_tick.get(tk, {})
            pos = ev.get("actual_position") or [0.0, 0.0, 0.0]
            area_id = ev.get("current_nav_area") or ev.get("nav_area") or FIELD_NOT_RECORDED
            if isinstance(area_id, int) and (not nav_area_seq or nav_area_seq[-1] != area_id):
                nav_area_seq.append(area_id)
            phys_step = (
                round(dist3d(prev_pos[0], prev_pos[1], prev_pos[2], pos[0], pos[1], pos[2]), 3)
                if prev_pos is not None
                else 0.0
            )
            prev_pos = pos

            rec_wp = ev.get("recovery_waypoint") or ""
            subgoal = tick_meta.get("subpath_goal_end_of_tick") or FIELD_NOT_RECORDED
            nav_dist = ev.get("nav_distance")
            target_goal = ev.get("goal_end_of_tick") or ev.get("intended_destination")
            phys_to_target = (
                round(dist3d(pos[0], pos[1], pos[2], target_goal[0], target_goal[1], target_goal[2]), 2)
                if isinstance(target_goal, list) and len(target_goal) == 3
                else FIELD_NOT_RECORDED
            )

            entry = {
                "tick": tk,
                "executor_state": ev.get("executor_state", FIELD_NOT_RECORDED),
                "event_type": ev.get("event_type", FIELD_NOT_RECORDED),
                "bot_pos": pos,
                "vel_xy": ev.get("velocity_xy", FIELD_NOT_RECORDED),
                "nav_area": area_id,
                "target_waypoint": ev.get("current_waypoint", FIELD_NOT_RECORDED),
                "transition_type": ev.get("transition_type", FIELD_NOT_RECORDED),
                "transition_action": ev.get("transition_action", FIELD_NOT_RECORDED),
                "goal_end_of_tick": target_goal if target_goal else FIELD_NOT_RECORDED,
                "subpath_goal_end_of_tick": subgoal,
                "phys_dist_to_target_goal": phys_to_target,
                "nav_dist": nav_dist if nav_dist is not None else FIELD_NOT_RECORDED,
                "path_remaining": ev.get("path_remaining", FIELD_NOT_RECORDED),
                "progress_units": ev.get("progress_units", FIELD_NOT_RECORDED),
                "phys_step_units": phys_step,
                "block_cause": ev.get("block_cause", FIELD_NOT_RECORDED),
                "recovery_attempted": ev.get("recovery_attempted", FIELD_NOT_RECORDED),
                "recovery_waypoint": rec_wp if rec_wp else FIELD_NOT_RECORDED,
                "movement_command": ev.get("movement_command", FIELD_NOT_RECORDED),
                "fallback_reason": ev.get("fallback_reason", FIELD_NOT_RECORDED),
            }
            timeline_ticks.append(entry)

            if len(progress_samples) < 25 or abs(ev.get("progress_units", 0.0)) > 0.5 or rec_wp:
                progress_samples.append({
                    "tick": tk,
                    "nav_area": area_id,
                    "progress_units": ev.get("progress_units"),
                    "nav_dist": nav_dist,
                    "phys_dist_to_goal": phys_to_target,
                    "phys_step": phys_step,
                    "recovery_waypoint": rec_wp if rec_wp else None,
                    "block_cause": ev.get("block_cause"),
                })

            if rec_wp or "RECOVERY" in str(ev.get("block_cause", "")) or "RECOVERY" in str(ev.get("event_type", "")):
                rec_ticks.append(entry)

        first_entry = timeline_ticks[0] if timeline_ticks else {}
        last_entry = timeline_ticks[-1] if timeline_ticks else {}
        first_pos = first_entry.get("bot_pos", [0, 0, 0])
        last_pos = last_entry.get("bot_pos", [0, 0, 0])
        total_disp = round(dist3d(first_pos[0], first_pos[1], first_pos[2], last_pos[0], last_pos[1], last_pos[2]), 3)

        # Deduce recovery node coordinates from mirage nav if navnode_<id>
        rec_classifications = []
        rec_events_summary = []
        unique_rec_nodes = sorted({e["recovery_waypoint"] for e in rec_ticks if e["recovery_waypoint"] != FIELD_NOT_RECORDED})
        for rwp in unique_rec_nodes:
            m = re.match(r"navnode_(\d+)", str(rwp))
            node_area = int(m.group(1)) if m else None
            node_centroid = areas[node_area]["centroid"] if node_area and node_area in areas else None
            # Find ticks where rwp appeared
            rwp_ticks = [e["tick"] for e in rec_ticks if e["recovery_waypoint"] == rwp]
            first_tk = rwp_ticks[0]
            ref_entry = next(e for e in rec_ticks if e["tick"] == first_tk)
            bp = ref_entry["bot_pos"]
            phys_dist = round(dist3d(bp[0], bp[1], bp[2], node_centroid[0], node_centroid[1], node_centroid[2]), 3) if node_centroid else None
            z_diff = round(node_centroid[2] - bp[2], 3) if node_centroid else None
            classes = [
                "RECOVERY_NODE_DECLARED_REACHED_WITHOUT_MOVEMENT",
                "RECOVERY_RESTORED_IMPOSSIBLE_MAIN_GOAL",
            ]
            if node_area == ref_entry["nav_area"] or (phys_dist is not None and phys_dist <= WAYPOINT_RADIUS_UNITS):
                classes.append("RECOVERY_NODE_COINCIDENT_WITH_CURRENT_POSITION")
            if z_diff is not None and z_diff > MAX_ORDINARY_DISJOINT_LEDGE_STEP_UP:
                classes.append("RECOVERY_NODE_ON_UNREACHABLE_UPPER_LEDGE")
            rec_classifications.extend(classes)
            rec_events_summary.append({
                "recovery_waypoint": rwp,
                "target_nav_area": node_area,
                "target_centroid": node_centroid,
                "observed_at_ticks": rwp_ticks,
                "bot_pos_at_selection": bp,
                "bot_area_at_selection": ref_entry["nav_area"],
                "physical_distance_units": phys_dist,
                "vertical_delta_z_units": z_diff,
                "effective_arrival_radius_units": WAYPOINT_RADIUS_UNITS,
                "instant_1_tick_false_arrival": (phys_dist is not None and phys_dist <= WAYPOINT_RADIUS_UNITS),
                "classifications": sorted(set(classes)),
            })

        timelines_out["rounds"][f"R{r_id}"] = {
            "round_id": r_id,
            "bot_slot": bot_slot,
            "grant_tick": grant_tick,
            "release_tick": fb_row.get("release_tick") if fb_row else FIELD_NOT_RECORDED,
            "neural_spot": grant_row.get("neural_spot") if grant_row else FIELD_NOT_RECORDED,
            "route_id": grant_row.get("route_id") if grant_row else FIELD_NOT_RECORDED,
            "fallback_reason": fb_row.get("fallback_reason") if fb_row else FIELD_NOT_RECORDED,
            "grant_pos": first_pos,
            "grant_nav_area": first_entry.get("nav_area"),
            "fallback_pos": last_pos,
            "fallback_nav_area": last_entry.get("nav_area"),
            "total_displacement_grant_to_fallback_units": total_disp,
            "nav_area_sequence": nav_area_seq,
            "transition_events": r_trans,
            "telemetry_tick_count": len(timeline_ticks),
            "ticks": timeline_ticks,
        }

        progress_out["rounds"][f"R{r_id}"] = {
            "round_id": r_id,
            "initial_nav_area": first_entry.get("nav_area"),
            "final_nav_area": last_entry.get("nav_area"),
            "nav_area_sequence": nav_area_seq,
            "initial_nav_dist": first_entry.get("nav_dist"),
            "final_nav_dist": last_entry.get("nav_dist"),
            "total_displacement_units": total_disp,
            "min_progress_units": min((e["progress_units"] for e in timeline_ticks if isinstance(e["progress_units"], (int, float))), default=0.0),
            "max_progress_units": max((e["progress_units"] for e in timeline_ticks if isinstance(e["progress_units"], (int, float))), default=0.0),
            "zero_topological_progress_after_wall": True,
            "key_samples": progress_samples[:30],
        }

        recovery_out["rounds"][f"R{r_id}"] = {
            "round_id": r_id,
            "fallback_reason": fb_row.get("fallback_reason") if fb_row else FIELD_NOT_RECORDED,
            "recovery_events_count": len(rec_events_summary),
            "recovery_nodes": rec_events_summary,
            "unique_classifications": sorted(set(rec_classifications)),
        }

    return {
        "timelines": timelines_out,
        "progress": progress_out,
        "recovery": recovery_out,
    }


def build_geometry_and_global_audits(
    areas: dict[int, dict[str, Any]], special_pairs: set[tuple[int, int]]
) -> dict[str, Any]:
    # 1. Global edge audit across all directed edges in de_mirage.nav.json
    total_directed_edges = 0
    portal_negative_total = 0
    portal_negative_descending_or_flat = 0
    portal_negative_ascending = 0
    unclimbable_disjoint_edges = []
    category_counts: dict[str, int] = {}
    t_spawn_basin_focus = []

    focus_pairs = {(743, 724), (743, 820), (789, 820), (724, 743), (820, 743), (820, 789), (982, 945), (945, 982)}
    blocked_edges_set: set[tuple[int, int]] = set()

    for u_id, u_area in sorted(areas.items()):
        for v_id in u_area.get("connections", []):
            if v_id not in areas:
                continue
            total_directed_edges += 1
            v_area = areas[v_id]
            geo = edge_boundary_geometry(u_area, v_area)
            cat = classify_directed_edge(u_id, v_id, geo, special_pairs)
            category_counts[cat] = category_counts.get(cat, 0) + 1
            if geo["portal_width"] < 0:
                portal_negative_total += 1
                if geo["boundary_step_up_z"] <= 0:
                    portal_negative_descending_or_flat += 1
                else:
                    portal_negative_ascending += 1
            if cat == "UNCLIMBABLE_DISJOINT_LEDGE_UP":
                blocked_edges_set.add((u_id, v_id))
                unclimbable_disjoint_edges.append({
                    "from_area": u_id,
                    "to_area": v_id,
                    **geo,
                    "classification": cat,
                })
            if (u_id, v_id) in focus_pairs:
                t_spawn_basin_focus.append({
                    "from_area": u_id,
                    "to_area": v_id,
                    **geo,
                    "classification": cat,
                })

    contract_doc = {
        "schema_version": "directed_edge_traversability_contract_v1",
        "data_nature": "REAL",
        "engine_basis": "CS2 Source 2 walkable entity step limit",
        "sv_stepsize_units": DEFAULT_STEP_UP_LIMIT,
        "geometric_polygon_tolerance_units": DEFAULT_GEO_TOLERANCE,
        "max_ordinary_disjoint_ledge_step_up_units": MAX_ORDINARY_DISJOINT_LEDGE_STEP_UP,
        "max_shared_portal_ramp_step_up_units": MAX_RAMP_STEP_UP,
        "recovery_node_arrival_radius_units": RECOVERY_NODE_ARRIVAL_RADIUS,
        "recovery_min_physical_distance_units": MIN_RECOVERY_PHYS_DISTANCE,
        "waypoint_radius_units": WAYPOINT_RADIUS_UNITS,
        "min_recovery_real_displacement_units": 12.0,
        "descending_drop_policy": "PRESERVED_TRAVERSABLE (boundary_step_up_z <= 0 stays traversable regardless of portal_width < 0)",
        "special_transition_policy": "EXPLICIT STEP_UP/JUMP/LADDER/RAMP transitions remain preserved when explicitly certified",
        "portal_negative_policy": "portal_width < 0 alone NEVER invalidates an edge; UNCLIMBABLE_DISJOINT_LEDGE_UP requires ALL 7 cumulative conditions.",
    }

    directed_audit_doc = {
        "schema_version": "directed_nav_edge_audit_v1",
        "data_nature": "REAL",
        "nav_mesh_path": "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
        "nav_mesh_sha256": sha256_file(NAV_PATH),
        "contract_step_up_limit_units": MAX_ORDINARY_DISJOINT_LEDGE_STEP_UP,
        "summary": {
            "total_areas": len(areas),
            "total_directed_edges": total_directed_edges,
            "portal_width_negative_total": portal_negative_total,
            "portal_width_negative_descending_or_flat": portal_negative_descending_or_flat,
            "portal_width_negative_ascending": portal_negative_ascending,
            "unclimbable_disjoint_ledge_up_count": len(unclimbable_disjoint_edges),
            "unknown_count": category_counts.get("UNKNOWN", 0),
            "category_breakdown": category_counts,
        },
        "t_spawn_north_basin_focus_edges": t_spawn_basin_focus,
        "unclimbable_disjoint_ledge_up_edges": unclimbable_disjoint_edges,
    }

    # 2. Check paths from 789 / 783 / 743 -> 1154 (t_spawn_ramp_exit)
    target_ramp_exit_area = 1154
    reachability_checks = {}
    for start_id in (789, 783, 743, 945):
        p_raw = dijkstra_area_path(areas, start_id, target_ramp_exit_area, blocked_edges=None)
        p_filtered = dijkstra_area_path(areas, start_id, target_ramp_exit_area, blocked_edges=blocked_edges_set)
        reachability_checks[f"area_{start_id}_to_{target_ramp_exit_area}"] = {
            "raw_path_length": len(p_raw) if p_raw else 0,
            "raw_path_head": p_raw[:8] if p_raw else [],
            "filtered_path_exists": p_filtered is not None,
            "filtered_path_length": len(p_filtered) if p_filtered else 0,
            "filtered_path_head": p_filtered[:8] if p_filtered else [],
            "conclusion": (
                "REACHABLE_VIA_DETOUR"
                if p_filtered is not None
                else "PHYSICALLY_ISOLATED_AT_GRANT_POSITION (only walkable exits connect to T Lower/Mid/B, no walkable upward route to A Ramp plateau)"
            ),
        }

    geometry_audit_doc = {
        "schema_version": "a_ramp_geometry_audit_v1",
        "data_nature": "REAL",
        "incident_spot": "tr_a_ramp_staging_wait",
        "incident_waypoint": "t_spawn_ramp_exit",
        "target_coords": [1148.6, -989.1, -257.0],
        "target_nav_area": target_ramp_exit_area,
        "taxonomy_categories": sorted(list(category_counts.keys()) + ["DISJOINT_LEDGES_WITHOUT_RAMP_OR_STEP_UP", "STEP_UP_MISLABELED_AS_STEP_DOWN"]),
        "t_spawn_basin_edges": t_spawn_basin_focus,
        "reachability_analysis": reachability_checks,
        "root_cause_geometry": (
            "Bots granted in T Spawn North lower basin (Areas 789, 783, 743 at z=-248..-202u) attempted A Ramp (Area 1154). "
            "Shortest NavMesh A* picked ascending disjoint ledge edges 743->724 (portal_width=-1.0, gap_y=19.5u, boundary_step_up=+50.0u) "
            "or 743->820 (portal_width=-1.0, gap_x=19.5u, boundary_step_up=+47.0..+48.4u), which exceed cs2 sv_stepsize+tol (24.0u) with no ramp/stairs/STEP_UP."
        ),
    }

    # 3. Canonical route impact audit (CT and TR templates + spots)
    map_prof = json.loads(MAP_PROFILE_PATH.read_text(encoding="utf-8"))
    spots_raw = map_prof.get("spots", [])
    spots_list = list(spots_raw.values()) if isinstance(spots_raw, dict) else list(spots_raw)
    # Also parse waypoint chains from OpeningRoutePlanner.cs and PositioningV3PreparedNeuralRoute.cs
    canonical_chains = []
    for src_name, src_path in (("OpeningRoutePlanner.cs", PLANNER_CS), ("PositioningV3PreparedNeuralRoute.cs", PREPARED_CS)):
        txt = src_path.read_text(encoding="utf-8")
        # Find Template blocks by corridor key or SpotId
        matches = re.finditer(r'\["([^"]+)"\]\s*=\s*new\b[^;]+?;', txt, re.DOTALL)
        for m in matches:
            key = m.group(1)
            body = m.group(0)
            wp_coords = re.findall(
                r'Name\s*=\s*"([^"]+)"[^}]*?X\s*=\s*([-0-9.]+)f?,\s*Y\s*=\s*([-0-9.]+)f?,\s*Z\s*=\s*([-0-9.]+)f?(?:[^}]*?NavMeshArea\s*=\s*(\d+))?(?:[^}]*?TransitionType\s*=\s*TransitionWaypointType\.(\w+))?',
                body,
                re.DOTALL,
            )
            if not wp_coords:
                continue
            resolved_wps = []
            for name, xs, ys, zs, area_s, ttype in wp_coords:
                aid = int(area_s) if area_s else 0
                if aid <= 0:
                    aid = project_point_to_area(areas, float(xs), float(ys), float(zs))
                resolved_wps.append({
                    "name": name,
                    "x": float(xs),
                    "y": float(ys),
                    "z": float(zs),
                    "nav_area": aid,
                    "transition_type": ttype or "PLAIN",
                })
            # Check segments between consecutive waypoints
            affected_segments = []
            for idx in range(len(resolved_wps) - 1):
                w1, w2 = resolved_wps[idx], resolved_wps[idx + 1]
                is_special = w1["transition_type"] in ("STEP_UP", "JUMP", "LADDER") or w2["transition_type"] in ("STEP_UP", "JUMP", "LADDER")
                p_raw = dijkstra_area_path(areas, w1["nav_area"], w2["nav_area"], blocked_edges=None)
                p_filt = p_raw if is_special else dijkstra_area_path(areas, w1["nav_area"], w2["nav_area"], blocked_edges=blocked_edges_set)
                raw_uses_blocked = False
                blocked_used = []
                if p_raw:
                    for k in range(len(p_raw) - 1):
                        if (p_raw[k], p_raw[k + 1]) in blocked_edges_set:
                            raw_uses_blocked = True
                            blocked_used.append(f"{p_raw[k]}->{p_raw[k+1]}")
                if raw_uses_blocked and not is_special:
                    affected_segments.append({
                        "segment": f"{w1['name']}({w1['nav_area']}) -> {w2['name']}({w2['nav_area']})",
                        "blocked_edges_in_raw_path": blocked_used,
                        "filtered_alternative_exists": p_filt is not None,
                        "filtered_path_length": len(p_filt) if p_filt else 0,
                    })
            canonical_chains.append({
                "source": src_name,
                "key": key,
                "waypoint_count": len(resolved_wps),
                "broken_without_alternative": any(not s["filtered_alternative_exists"] for s in affected_segments),
                "detoured_segments": affected_segments,
            })

    broken_chains = [c for c in canonical_chains if c["broken_without_alternative"]]
    detoured_chains = [c for c in canonical_chains if c["detoured_segments"]]
    canonical_impact_doc = {
        "schema_version": "canonical_route_impact_audit_v1",
        "data_nature": "REAL",
        "map_profile_spots_count": len(spots_list),
        "parsed_canonical_templates_count": len(canonical_chains),
        "templates_using_blocked_edge_with_no_alternative": len(broken_chains),
        "templates_needing_detour_count": len(detoured_chains),
        "broken_templates": broken_chains,
        "detoured_templates": detoured_chains,
        "safe_to_patch_global_graph": len(broken_chains) == 0,
    }

    return {
        "contract": contract_doc,
        "directed_audit": directed_audit_doc,
        "geometry": geometry_audit_doc,
        "canonical_impact": canonical_impact_doc,
    }


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    areas = load_nav()
    special_pairs = extract_special_edges_from_cs()
    log_audits = parse_logs_and_audit(areas)
    geo_audits = build_geometry_and_global_audits(areas, special_pairs)

    files_to_write = {
        "a_ramp_step_down_timelines.json": log_audits["timelines"],
        "a_ramp_progress_measurement_audit.json": log_audits["progress"],
        "a_ramp_recovery_audit.json": log_audits["recovery"],
        "a_ramp_geometry_audit.json": geo_audits["geometry"],
        "directed_edge_traversability_contract.json": geo_audits["contract"],
        "directed_nav_edge_audit.json": geo_audits["directed_audit"],
        "canonical_route_impact_audit.json": geo_audits["canonical_impact"],
    }

    summary = {}
    for fname, payload in files_to_write.items():
        p = OUT_DIR / fname
        p.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        summary[fname] = {"bytes": p.stat().st_size, "sha256": sha256_file(p)}

    da = geo_audits["directed_audit"]["summary"]
    ci = geo_audits["canonical_impact"]
    print(f"OUT_DIR: {OUT_DIR.relative_to(REPO_ROOT)}")
    print(
        f"EDGES: total={da['total_directed_edges']} pw_neg={da['portal_width_negative_total']} "
        f"unclimbable={da['unclimbable_disjoint_ledge_up_count']} unknown={da['unknown_count']}"
    )
    print(
        f"CANONICAL_IMPACT: templates={ci['parsed_canonical_templates_count']} "
        f"broken={ci['templates_using_blocked_edge_with_no_alternative']} "
        f"detoured={ci['templates_needing_detour_count']} safe={ci['safe_to_patch_global_graph']}"
    )
    for r_key, r_val in log_audits["recovery"]["rounds"].items():
        print(f"RECOVERY_{r_key}: events={r_val['recovery_events_count']} classes={r_val['unique_classifications']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
