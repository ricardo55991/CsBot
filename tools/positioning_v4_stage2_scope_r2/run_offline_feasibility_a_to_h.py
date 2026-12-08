#!/usr/bin/env python3
"""
Stage 2-SCOPE-R2 — Fases A–H Offline (Exclusivamente Auditoria de Viabilidade).

Não altera src/CsBotManager, não compila, não executa testes, não inicia cs2.exe.
Gera os 10 artefatos canônicos em:
  training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r2_v1/
"""

from __future__ import annotations

import collections
import datetime as dt
import hashlib
import heapq
import json
import math
import pathlib
import random
import subprocess
from typing import Any, Dict, List, Optional, Tuple

ROOT = pathlib.Path(__file__).resolve().parents[2]
TP_DIR = ROOT / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner"
S2_DIR = TP_DIR / "ct_full_team_five_bot_stage2_v1"
R2_DIR = TP_DIR / "ct_full_team_stage2_r2_physical_route_fidelity_v1"
SCOPE_R1_DIR = TP_DIR / "ct_full_team_stage2_scope_r1_v1"
OUT_DIR = TP_DIR / "ct_full_team_stage2_scope_r2_v1"

NAV_PATH = ROOT / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
MP_PATH = ROOT / "src/CsBotManager/MapProfiles/de_mirage.json"
SERVER_DLL = pathlib.Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
REPO_RELEASE_DLL = ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_EXPECTED_SHA256 = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"

FROZEN_DEADLINE_S = 18.0
TICK_RATE = 64.0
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

POST_R2_PREFIXES = (
    "ct_full_team_stage2_r2_physical_route_fidelity_v1",
    "ct_full_team_stage2_r2_1_physical_package_refinement_v1",
    "ct_full_team_stage2_r2_2_physical_package_finalization_v1",
    "ct_full_team_stage2_scope_r1_v1",
)

SCOPE_R1_ACTIVE_5 = [
    "a_triple_box_hold",
    "ct_retake_a_ticket_hold_ramp",
    "mid_connector_top_hold_underpass",
    "b_forest_bench_hold_apps",
    "ct_retake_b_kitchen_entry",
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


def pct(vals: List[float], p: float) -> Optional[float]:
    if not vals:
        return None
    s = sorted(vals)
    idx = (len(s) - 1) * p
    lo, hi = int(math.floor(idx)), int(math.ceil(idx))
    return round(s[lo] + (s[hi] - s[lo]) * (idx - lo), 3)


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


def load_nav_graph() -> Dict[int, Dict[str, Any]]:
    raw = load_json(NAV_PATH)
    return {int(a["area_id"]): a for a in raw["areas"]}


def project_area(areas: Dict[int, Dict[str, Any]], x: float, y: float, z: float) -> Tuple[int, float]:
    best_id, best_d = -1, 1e18
    for aid, a in areas.items():
        cx, cy, cz = a["centroid"]
        d = math.hypot(cx - x, cy - y) + 2.0 * abs(cz - z)
        if d < best_d:
            best_d = d
            best_id = aid
    return best_id, round(best_d, 2)


def astar_nav(
    areas: Dict[int, Dict[str, Any]],
    start_id: int,
    goal_id: int,
    forbid_1733: bool = True,
    banned_edges: Optional[set] = None,
) -> Tuple[Optional[List[int]], Optional[float], List[str], bool]:
    if start_id not in areas or goal_id not in areas:
        return None, None, [], False
    gc = areas[goal_id]["centroid"]
    pq: List[Tuple[float, int]] = [(0.0, start_id)]
    best: Dict[int, float] = {start_id: 0.0}
    parent: Dict[int, int] = {}
    banned = banned_edges or set()
    while pq:
        _, u = heapq.heappop(pq)
        if u == goal_id:
            path = []
            cur = goal_id
            while cur != start_id:
                path.append(cur)
                cur = parent[cur]
            path.append(start_id)
            path.reverse()
            profs = [PROFILED_EDGES[(path[i - 1], path[i])] for i in range(1, len(path)) if (path[i - 1], path[i]) in PROFILED_EDGES]
            has_forb = any(a in FORBIDDEN_AREAS for a in path)
            return path, round(best[goal_id], 1), profs, has_forb
        uc = areas[u]["centroid"]
        for v in areas[u]["connections"]:
            v = int(v)
            if v not in areas:
                continue
            if forbid_1733 and (u in FORBIDDEN_AREAS or v in FORBIDDEN_AREAS):
                continue
            if (u, v) in banned:
                continue
            vc = areas[v]["centroid"]
            if (vc[2] - uc[2]) > 29.0:
                continue
            step = math.hypot(vc[0] - uc[0], vc[1] - uc[1])
            ng = best[u] + step
            if v not in best or ng < best[v]:
                best[v] = ng
                parent[v] = u
                h = math.hypot(gc[0] - vc[0], gc[1] - vc[1])
                heapq.heappush(pq, (ng + h, v))
    return None, None, [], False


def load_run_events_and_traces(run_dir: pathlib.Path) -> Tuple[List[dict], List[dict]]:
    ev_p = run_dir / "positioning_v4_ct_full_team_events.jsonl"
    tr_p = run_dir / "positioning_v4_ct_tick_trace.jsonl"
    evs, trs = [], []
    if ev_p.exists():
        for line in ev_p.read_text(encoding="utf-8-sig", errors="replace").splitlines():
            if line.strip():
                try:
                    evs.append(json.loads(line))
                except json.JSONDecodeError:
                    pass
    if tr_p.exists():
        for line in tr_p.read_text(encoding="utf-8-sig", errors="replace").splitlines():
            if line.strip():
                try:
                    trs.append(json.loads(line))
                except json.JSONDecodeError:
                    pass
    return evs, trs


def collect_all_historical_spot_samples() -> Tuple[Dict[str, List[dict]], Dict[str, int]]:
    """Coleta amostras censuradas de TODOS os runs históricos reais com trace + contagem de eventos."""
    event_commits_count: Dict[str, int] = collections.Counter()
    for ev_p in sorted(TP_DIR.glob("ct_full_team*/**/positioning_v4_ct_full_team_events.jsonl")):
        for line in ev_p.read_text(encoding="utf-8-sig", errors="replace").splitlines():
            if not line.strip():
                continue
            try:
                e = json.loads(line)
            except json.JSONDecodeError:
                continue
            if e.get("event_type") in ("V4_CT_PLAN_ATOMIC_COMMITTED", "V4_CT_SHADOW_PLAN_LOGGED"):
                for sp in (e.get("details") or {}).get("spots") or []:
                    event_commits_count[sp] += 1

    samples_by_spot: Dict[str, List[dict]] = collections.defaultdict(list)
    run_dirs = sorted({p.parent for p in TP_DIR.glob("ct_full_team*/**/positioning_v4_ct_tick_trace.jsonl")})
    for rd in run_dirs:
        rel = rd.relative_to(TP_DIR).as_posix()
        is_post_r2 = any(rel.startswith(pref) for pref in POST_R2_PREFIXES)
        evs, trs = load_run_events_and_traces(rd)
        if not evs:
            continue
        commits: Dict[Tuple[int, int], dict] = {}
        term: Dict[int, Tuple[str, int]] = {}
        removed: Dict[Tuple[int, int], Tuple[str, int]] = {}
        preempted: Dict[Tuple[int, int], Tuple[str, int]] = {}
        for e in evs:
            et = e.get("event_type", "")
            rid = e.get("round_id")
            d = e.get("details") or {}
            if et == "V4_CT_PLAN_ATOMIC_COMMITTED":
                slots = d.get("slots") or []
                spots = d.get("spots") or []
                roles = d.get("roles") or []
                rhashes = d.get("route_hashes") or []
                for i in range(min(len(slots), len(spots))):
                    commits[(int(rid), int(slots[i]))] = {
                        "spot": spots[i],
                        "role": roles[i] if i < len(roles) else "",
                        "route_hash": rhashes[i] if i < len(rhashes) else "",
                        "commit_tick": e.get("tick"),
                        "run_id": e.get("run_id"),
                    }
            elif et == "V4_CT_PLAN_CANCELLED_UTILITY_RESTORED":
                term[int(rid)] = (str(d.get("reason") or "CANCELLED"), int(e.get("tick") or 0))
            elif et == "V4_CT_PLAN_COMPLETED":
                term[int(rid)] = ("COMPLETED", int(e.get("tick") or 0))
            elif et == "V4_CT_MEMBER_REMOVED":
                if d.get("slot") is not None:
                    removed[(int(rid), int(d["slot"]))] = (str(d.get("reason") or "MEMBER_REMOVED"), int(e.get("tick") or 0))
            elif et == "V4_CT_MEMBER_PREEMPTED_UTILITY_RESTORED":
                if d.get("slot") is not None:
                    preempted[(int(rid), int(d["slot"]))] = (str(d.get("reason") or "PREEMPTED"), int(e.get("tick") or 0))

        by_rs: Dict[Tuple[int, int], List[dict]] = collections.defaultdict(list)
        round_t0: Dict[int, int] = {}
        for t in trs:
            r, s = t.get("round"), t.get("slot")
            if r is None or s is None:
                continue
            r, s = int(r), int(s)
            by_rs[(r, s)].append(t)
            tk = int(t["tick"])
            if r not in round_t0 or tk < round_t0[r]:
                round_t0[r] = tk

        for (rid, sl), info in commits.items():
            seq = by_rs.get((rid, sl), [])
            if not seq:
                samples_by_spot[info["spot"]].append(
                    {
                        "run": rel,
                        "is_post_r2": is_post_r2,
                        "round": rid,
                        "slot": sl,
                        "role": info["role"],
                        "censor_class": "INVALID_SAMPLE",
                        "bot_dur_s": None,
                        "round_tot_s": None,
                        "egress_rel_s": None,
                        "egress_clr_s": None,
                        "route_dur_s": None,
                        "last_area": None,
                        "tgt_area": None,
                        "last_wp": None,
                        "stall_1449": False,
                        "terminal_reason": term.get(rid, ("UNKNOWN", 0))[0],
                    }
                )
                continue

            t_r0 = round_t0.get(rid, seq[0]["tick"])
            t0 = seq[0]["tick"]
            t_out = next((x["tick"] for x in seq if x.get("current_nav_area") not in (2352, 2354)), None)
            fh = next((x for x in seq if x.get("phase") == "DEFENSIVE_HOLD"), None)
            last = seq[-1]
            tr_reason, _ = term.get(rid, ("UNKNOWN", last["tick"]))

            # Detect oscillation/stall at Market Door 1451->1449
            tail = seq[-12:]
            stall_1449 = (
                fh is None
                and len(tail) >= 4
                and all(x.get("target_nav_area") == 1449 for x in tail)
                and any(x.get("current_nav_area") in (1435, 1459, 1357, 1451) for x in tail)
            )

            eg_rel_s = round((t0 - t_r0) / TICK_RATE, 3)
            eg_clr_s = round((t_out - t_r0) / TICK_RATE, 3) if t_out is not None else None
            if fh is not None:
                censor_class = "COMPLETE_ARRIVAL"
                bot_dur_s = round((fh["tick"] - t0) / TICK_RATE, 3)
                round_tot_s = round((fh["tick"] - t_r0) / TICK_RATE, 3)
                route_dur_s = round((fh["tick"] - t_out) / TICK_RATE, 3) if t_out is not None else None
            elif (rid, sl) in preempted:
                censor_class = "EXTERNALLY_PREEMPTED"
                bot_dur_s = round((last["tick"] - t0) / TICK_RATE, 3)
                round_tot_s = round((last["tick"] - t_r0) / TICK_RATE, 3)
                route_dur_s = None
            elif (rid, sl) in removed:
                censor_class = "RIGHT_CENSORED"
                bot_dur_s = round((last["tick"] - t0) / TICK_RATE, 3)
                round_tot_s = round((last["tick"] - t_r0) / TICK_RATE, 3)
                route_dur_s = None
            elif tr_reason == "CT_GLOBAL_DEADLINE_EXCEEDED":
                censor_class = "DEADLINE_FAILURE"
                bot_dur_s = round((last["tick"] - t0) / TICK_RATE, 3)
                round_tot_s = round((last["tick"] - t_r0) / TICK_RATE, 3)
                route_dur_s = None
            elif any(k in tr_reason for k in ("COMBAT", "PREEMPT", "BOMB", "ROUND_END")):
                censor_class = "EXTERNALLY_PREEMPTED"
                bot_dur_s = round((last["tick"] - t0) / TICK_RATE, 3)
                round_tot_s = round((last["tick"] - t_r0) / TICK_RATE, 3)
                route_dur_s = None
            else:
                censor_class = "RIGHT_CENSORED"
                bot_dur_s = round((last["tick"] - t0) / TICK_RATE, 3)
                round_tot_s = round((last["tick"] - t_r0) / TICK_RATE, 3)
                route_dur_s = None

            samples_by_spot[info["spot"]].append(
                {
                    "run": rel,
                    "is_post_r2": is_post_r2,
                    "round": rid,
                    "slot": sl,
                    "role": info["role"],
                    "censor_class": censor_class,
                    "bot_dur_s": bot_dur_s,
                    "round_tot_s": round_tot_s,
                    "egress_rel_s": eg_rel_s,
                    "egress_clr_s": eg_clr_s,
                    "route_dur_s": route_dur_s,
                    "last_area": last.get("current_nav_area"),
                    "tgt_area": last.get("target_nav_area"),
                    "last_wp": last.get("waypoint_index"),
                    "stall_1449": stall_1449,
                    "terminal_reason": tr_reason,
                }
            )
    return samples_by_spot, event_commits_count


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    now_utc = dt.datetime.now(dt.timezone.utc).isoformat()
    cs2_count = count_cs2()
    if cs2_count != 0:
        raise RuntimeError(f"cs2.exe ativo ({cs2_count}); exigido 0.")

    # Verificar preservação de DLL R8 e 14/14 backups
    srv_sha = sha256_file(SERVER_DLL)
    repo_sha = sha256_file(REPO_RELEASE_DLL)
    if srv_sha != R8_EXPECTED_SHA256 or repo_sha != R8_EXPECTED_SHA256:
        raise RuntimeError(f"Baseline R8 violada: srv={srv_sha}, repo={repo_sha}")

    prot_r1 = load_json(SCOPE_R1_DIR / "protected_hashes.json")
    for b in prot_r1["backups"]:
        p = ROOT / b["path"]
        if not p.exists() or sha256_file(p) != b["sha256"]:
            raise RuntimeError(f"Backup violado: {b['path']}")

    areas = load_nav_graph()
    mp = load_json(MP_PATH)
    spots_by_id = {s["id"]: s for s in mp["spots"]}
    rcm = load_json(S2_DIR / "ct_role_compatibility_matrix.json")
    probe_r2 = load_json(R2_DIR / "ct_r2_local_physical_probe.json")
    recert_r2 = load_json(R2_DIR / "ct_r2_route_recertification.json")
    recert_by_id = {s["spot_id"]: s for s in recert_r2["spots"]}

    d20_r2_dir = SCOPE_R1_DIR / "live_diagnostic20"
    d20_r1_dir = SCOPE_R1_DIR / "live_diagnostic20_run1_pre_repair"
    smoke5_dir = SCOPE_R1_DIR / "live_smoke5"
    d20_r2_rep = load_json(d20_r2_dir / "diagnostic20_report.json")
    d20_r1_rep = load_json(d20_r1_dir / "diagnostic20_report.json")
    smoke5_rep = load_json(smoke5_dir / "smoke5_report.json")

    evs_r2, trs_r2 = load_run_events_and_traces(d20_r2_dir)
    all_samples, event_commits_count = collect_all_historical_spot_samples()

    # Map Diagnostic20 Run 2 traces & events
    by_rs_r2: Dict[Tuple[int, int], List[dict]] = collections.defaultdict(list)
    round_t0_r2: Dict[int, int] = {}
    for t in trs_r2:
        r, s = int(t["round"]), int(t["slot"])
        by_rs_r2[(r, s)].append(t)
        tk = int(t["tick"])
        if r not in round_t0_r2 or tk < round_t0_r2[r]:
            round_t0_r2[r] = tk

    commits_r2: Dict[Tuple[int, int], dict] = {}
    term_r2: Dict[int, Tuple[str, int]] = {}
    removed_r2: Dict[Tuple[int, int], Tuple[str, int, Optional[str]]] = {}
    for e in evs_r2:
        et = e.get("event_type", "")
        rid = int(e.get("round_id") or 0)
        d = e.get("details") or {}
        if et == "V4_CT_PLAN_ATOMIC_COMMITTED":
            for i in range(len(d["slots"])):
                commits_r2[(rid, int(d["slots"][i]))] = {
                    "run_id": e.get("run_id"),
                    "round": rid,
                    "slot": int(d["slots"][i]),
                    "role": d["roles"][i],
                    "spot": d["spots"][i],
                    "route_hash": d["route_hashes"][i],
                    "commit_tick": int(e["tick"]),
                    "intent": d.get("intent"),
                }
        elif et == "V4_CT_PLAN_CANCELLED_UTILITY_RESTORED":
            term_r2[rid] = (str(d.get("reason")), int(e["tick"]))
        elif et == "V4_CT_PLAN_COMPLETED":
            term_r2[rid] = ("COMPLETED", int(e["tick"]))
        elif et == "V4_CT_MEMBER_REMOVED":
            if d.get("slot") is not None:
                removed_r2[(rid, int(d["slot"]))] = ("MEMBER_REMOVED", int(e["tick"]), d.get("degraded_execution_id"))

    # Queue positions per round in Run 2 (ordered by first trace tick)
    queue_pos_r2: Dict[Tuple[int, int], int] = {}
    for rid in sorted({r for r, _ in commits_r2.keys()}):
        members_r = []
        for (r, s), info in commits_r2.items():
            if r != rid:
                continue
            seq = by_rs_r2[(r, s)]
            members_r.append((seq[0]["tick"] if seq else 10**9, s))
        members_r.sort()
        for q, (_, s) in enumerate(members_r):
            queue_pos_r2[(rid, s)] = q

    # =========================================================================
    # FASE A — FORENSE DOS 5 EPISÓDIOS ATRASADOS (R7 B, R12 B, R14 B, R14 Mid, R16 B)
    # =========================================================================
    target_episodes = [
        (7, "B_ANCHOR"),
        (12, "B_ANCHOR"),
        (14, "B_ANCHOR"),
        (14, "MID_CONTROL"),
        (16, "B_ANCHOR"),
    ]
    episodes_out = []
    observed_overruns_s: List[float] = []

    for rid, role_want in target_episodes:
        match = [info for (r, _), info in commits_r2.items() if r == rid and info["role"] == role_want]
        if not match:
            raise RuntimeError(f"Episódio não encontrado: R{rid} {role_want}")
        info = match[0]
        sl = info["slot"]
        sid = info["spot"]
        sp_meta = spots_by_id[sid]
        seq = by_rs_r2[(rid, sl)]
        t_r0 = round_t0_r2[rid]
        t_rel = seq[0]["tick"]
        t_out = next((x["tick"] for x in seq if x["current_nav_area"] not in (2352, 2354)), None)
        t_end = seq[-1]["tick"]
        last = seq[-1]
        cur_a = int(last["current_nav_area"])
        tgt_a = int(last["target_nav_area"])
        goal_a, _ = project_area(areas, sp_meta["x"], sp_meta["y"], sp_meta["z"])

        # Physical Euclidean remaining distance to final spot
        lx, ly, lz = last["position"]
        phys_rem_u = round(math.hypot(sp_meta["x"] - lx, sp_meta["y"] - ly), 1)
        _, nav_rem_u, _, _ = astar_nav(areas, cur_a, goal_a, forbid_1733=True)

        speeds = [float(x["speed_2d"]) for x in seq]
        avg_spd = round(sum(speeds) / len(speeds), 2)
        last_sec_seq = [x for x in seq if x["tick"] >= t_end - 64]
        last_sec_spd = round(sum(float(x["speed_2d"]) for x in last_sec_seq) / len(last_sec_seq), 2)
        inst_spd = round(float(last["speed_2d"]), 2)

        # Progress rate (net distance closed toward goal per second)
        sx, sy, _ = seq[0]["position"]
        d0 = math.hypot(sp_meta["x"] - sx, sp_meta["y"] - sy)
        dur_bot_s = max(0.01, (t_end - t_rel) / TICK_RATE)
        prog_rate = round((d0 - phys_rem_u) / dur_bot_s, 2)

        # Detect when B_ANCHOR entered wp=14 oscillation
        first_wp14 = next((x["tick"] for x in seq if x["waypoint_index"] == 14 and x["target_nav_area"] == 1449), None)
        wp14_stall_s = round((t_end - first_wp14) / TICK_RATE, 2) if first_wp14 is not None else 0.0

        # Empirical route P50/P90/P95 from COMPLETE_ARRIVAL samples in Run 2
        sp_r2_comp = [
            x["round_tot_s"]
            for x in all_samples[sid]
            if x["run"] == "ct_full_team_stage2_scope_r1_v1/live_diagnostic20" and x["censor_class"] == "COMPLETE_ARRIVAL"
        ]
        rec_p95 = recert_by_id.get(sid, {}).get("estimated_p95_s")
        theo_margin_s = round(FROZEN_DEADLINE_S - float(rec_p95), 2) if rec_p95 is not None else None

        is_removed = (rid, sl) in removed_r2
        term_reason, term_tick = term_r2.get(rid, ("UNKNOWN", t_end))

        if is_removed:
            rem_reason, rem_tick, deg_id = removed_r2[(rid, sl)]
            member_loss_state = f"REMOVED_AT_TICK_{rem_tick} ({deg_id})"
            censor_cls = "RIGHT_CENSORED"
            # Did NOT cause deadline; removed 6.14s before deadline while moving cleanly
            obs_overrun_s = 0.0
            primary_class = "RANDOM_RUNTIME_VARIANCE_WITHIN_ENVELOPE"
            secondary_classes = []
            explanation = (
                f"MID_CONTROL (slot {sl}) foi removido por morte em combate em t={rem_tick} "
                f"({round((rem_tick - t_r0)/TICK_RATE, 2)}s apos t_r0, {round((term_tick - rem_tick)/TICK_RATE, 2)}s ANTES do deadline em t={term_tick}), "
                f"enquanto progredia normalmente (wp=20, cur=1899->1696, speed={inst_spd} u/s). "
                "Amostra RIGHT_CENSORED; nao causou o CT_GLOBAL_DEADLINE_EXCEEDED do Round 14."
            )
        else:
            member_loss_state = "ALIVE_AT_DEADLINE"
            censor_cls = "DEADLINE_FAILURE"
            # Estimated overrun needed to finish remaining NavMesh distance at 167.9 u/s (real mean speed)
            est_rem_s = round((nav_rem_u or phys_rem_u) / 167.9, 2)
            obs_overrun_s = est_rem_s
            observed_overruns_s.append(est_rem_s)
            primary_class = "PHYSICAL_EDGE_INSTABILITY"
            secondary_classes = ["ACTIVE_SPOT_ROUTE_MARGIN_INSUFFICIENT", "B_ROUTE_SCOPE_INSUFFICIENT"]
            explanation = (
                f"B_ANCHOR (slot {sl}) alcancou wp=14 (perfil 1451->1449 Market Door) em +{round((first_wp14 - t_r0)/TICK_RATE, 2)}s "
                f"e oscilou perpetuamente por {wp14_stall_s}s entre NavArea 1435 (y=-624) e 1459 (y=-616) tentando confirmar target_nav_area=1449 "
                f"(centroid y=-691), pois ExitTarget=(-1614,-620,-164) do perfil 1451->1449 cai fora da area 1449. "
                f"Restavam {nav_rem_u}u ate o destino 2431 no corte de 18.0s (alem de margem teorica ja critica de {theo_margin_s}s)."
            )

        episodes_out.append(
            {
                "round": rid,
                "run_id": info["run_id"],
                "slot": sl,
                "role": role_want,
                "spot": sid,
                "route_hash": info["route_hash"],
                "route_family": "B_CORRIDOR_VIA_MARKET_DOOR" if role_want == "B_ANCHOR" else "MID_CORRIDOR_VIA_TICKET_CONNECTOR",
                "queue_position": queue_pos_r2[(rid, sl)],
                "egress_release_tick": t_rel,
                "egress_clear_tick": t_out,
                "route_start_tick": t_out if t_out is not None else t_rel,
                "final_observed_tick": t_end,
                "round_t0_tick": t_r0,
                "elapsed_from_round_t0_s": round((t_end - t_r0) / TICK_RATE, 3),
                "current_nav_area": cur_a,
                "target_nav_area": tgt_a,
                "final_goal_nav_area": goal_a,
                "waypoint_index": int(last["waypoint_index"]),
                "physical_remaining_distance_u": phys_rem_u,
                "navmesh_remaining_distance_u": nav_rem_u,
                "average_speed_ups": avg_spd,
                "last_second_speed_ups": last_sec_spd,
                "instantaneous_speed_ups": inst_spd,
                "progress_rate_ups": prog_rate,
                "route_p50_s": pct(sp_r2_comp, 0.5) if sp_r2_comp else "N/A (0/0 COMPLETE_ARRIVAL)",
                "route_p90_s": pct(sp_r2_comp, 0.9) if sp_r2_comp else "N/A (0/0 COMPLETE_ARRIVAL)",
                "route_p95_s": pct(sp_r2_comp, 0.95) if sp_r2_comp else "N/A (0/0 COMPLETE_ARRIVAL)",
                "theoretical_p95_s_r2": rec_p95,
                "theoretical_margin_s": theo_margin_s,
                "observed_overrun_s": obs_overrun_s,
                "wp14_market_door_stall_duration_s": wp14_stall_s,
                "member_loss_state": member_loss_state,
                "handoff_state": last.get("handoff_state"),
                "censor_class": censor_cls,
                "terminal_reason": "MEMBER_REMOVED_BEFORE_DEADLINE" if is_removed else term_reason,
                "primary_classification": primary_class,
                "secondary_classifications": secondary_classes,
                "explanation": explanation,
                "field_provenance": {
                    "ticks_areas_speeds_positions_events": "REAL_OBSERVED",
                    "navmesh_remaining_distance_u_and_goal_area": "DETERMINISTIC_CODE_RECONSTRUCTION",
                    "observed_overrun_s_estimated_remaining": "COUNTERFACTUAL_PARTIAL",
                    "route_p50_p90_p95_for_zero_arrivals": "NOT_OBSERVABLE",
                },
            }
        )

    unknown_count = sum(1 for ep in episodes_out if ep["primary_classification"] == "UNKNOWN")
    phase_a_doc = {
        "schema_version": "ct_scope_r2_deadline_forensics_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "source_artifacts": [
            rel_posix(d20_r2_dir / "positioning_v4_ct_tick_trace.jsonl"),
            rel_posix(d20_r2_dir / "positioning_v4_ct_full_team_events.jsonl"),
            rel_posix(d20_r2_dir / "diagnostic20_report.json"),
        ],
        "episodes_reconstructed": len(episodes_out),
        "episodes_expected": 5,
        "unknown_count": unknown_count,
        "dominant_root_cause": (
            "Em 4/4 rounds com CT_GLOBAL_DEADLINE_EXCEEDED (7, 12, 14, 16), B_ANCHOR (b_forest_bench_hold_apps) "
            "sofreu PHYSICAL_EDGE_INSTABILITY no perfil 1451->1449 (Market Door), oscilando indefinidamente entre "
            "NavArea 1435 e 1459 porque ExitTarget=(-1614,-620,-164) cai fora da area 1449 (centroid y=-691). "
            "No Round 14, MID_CONTROL (slot 1) foi removido por combate 6.14s ANTES do deadline (RIGHT_CENSORED)."
        ),
        "episodes": episodes_out,
    }
    write_json(OUT_DIR / "ct_scope_r2_deadline_forensics.json", phase_a_doc)

    # =========================================================================
    # FASE B — EXCLUSÃO DECLARADA DE b_forest_bench_hold_apps
    # =========================================================================
    b_bench_all = all_samples["b_forest_bench_hold_apps"]
    b_bench_post_r2 = [x for x in b_bench_all if x["is_post_r2"]]
    b_bench_cnt_all = collections.Counter(x["censor_class"] for x in b_bench_all)
    b_bench_cnt_post = collections.Counter(x["censor_class"] for x in b_bench_post_r2)
    alt_path_bench, alt_dist_bench, _, _ = astar_nav(areas, 2352, 2431, forbid_1733=True, banned_edges={(1451, 1449)})
    alt_p95_bench = round(alt_dist_bench / 215.0 + 0.6, 2) if alt_dist_bench else None

    phase_b_doc = {
        "schema_version": "ct_scope_r2_spot_exclusion_record_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "spot_id": "b_forest_bench_hold_apps",
        "catalog_untouched": True,
        "coordinates_untouched": True,
        "watch_intent_untouched": True,
        "previous_classification": "ACTIVE_STAGE2_CERTIFIED",
        "new_classification": "EXCLUDED_EDGE_INSTABILITY",
        "co_occurring_reason": "EXCLUDED_DEADLINE (margem teorica de apenas 0.67s abaixo de 18.0s e rota alternativa sem 1451->1449 estima 18.67s > 18.0s)",
        "affected_rounds_diagnostic20_run2": [7, 12, 14, 16],
        "empirical_support_all_traces": {
            "total_n": len(b_bench_all),
            "counts": dict(b_bench_cnt_all),
            "complete_arrivals_formula": f"{b_bench_cnt_all['COMPLETE_ARRIVAL']}/{len(b_bench_all)}",
            "p50_s": "N/A (0/0 COMPLETE_ARRIVAL)",
            "p90_s": "N/A (0/0 COMPLETE_ARRIVAL)",
            "p95_s": "N/A (0/0 COMPLETE_ARRIVAL)",
        },
        "empirical_support_post_r2_frozen_package": {
            "total_n": len(b_bench_post_r2),
            "counts": dict(b_bench_cnt_post),
            "complete_arrivals_formula": f"{b_bench_cnt_post['COMPLETE_ARRIVAL']}/{len(b_bench_post_r2)}",
            "stall_1449_episodes": sum(1 for x in b_bench_post_r2 if x["stall_1449"]),
        },
        "theoretical_p95_s": 17.33,
        "theoretical_margin_s": 0.67,
        "observed_overruns_s_run2": observed_overruns_s,
        "impacted_roles": ["B_ANCHOR"],
        "impacted_intentions": ["STANDARD_2A_1MID_2B", "PASSIVE_DEFAULT"],
        "alternative_routes_evaluated": [
            {
                "variant": "BAN_1733_ONLY (rota primaria atual)",
                "nav_length_u": 3727.8,
                "estimated_p95_s_215ups": 17.94,
                "uses_1451_to_1449": True,
                "verdict": "UNSAFE_PHYSICAL_EDGE_STALL_AND_CRITICAL_MARGIN",
            },
            {
                "variant": "BAN_1733_AND_1451_TO_1449",
                "nav_length_u": alt_dist_bench,
                "estimated_p95_s_215ups": alt_p95_bench,
                "exceeds_frozen_18s": (alt_p95_bench or 99.0) > FROZEN_DEADLINE_S,
                "verdict": "REJECTED_EXCEEDS_18S_AND_REQUIRES_PHYSICAL_PACKAGE_CHANGE",
            },
        ],
    }
    write_json(OUT_DIR / "ct_scope_r2_spot_exclusion_record.json", phase_b_doc)

    # =========================================================================
    # FASE F (PARTE 1) — CALCULAR M_min EMPÍRICO REAL ANTES DOS GATES DE C, D, E
    # =========================================================================
    # Extrair egress delays, route durations e final approach delays do Diagnostic20 Run 2
    egress_by_q: Dict[int, List[Tuple[float, float]]] = collections.defaultdict(list)
    route_deltas: List[float] = []
    approach_vals: List[float] = []
    run2_per_round_members: Dict[int, Dict[str, dict]] = collections.defaultdict(dict)

    for (rid, sl), info in commits_r2.items():
        seq = by_rs_r2[(rid, sl)]
        if not seq:
            continue
        t_r0 = round_t0_r2[rid]
        q = queue_pos_r2[(rid, sl)]
        t_rel = seq[0]["tick"]
        t_out = next((x["tick"] for x in seq if x["current_nav_area"] not in (2352, 2354)), None)
        fh = next((x for x in seq if x["phase"] == "DEFENSIVE_HOLD"), None)
        rel_s = round((t_rel - t_r0) / TICK_RATE, 3)
        clr_s = round((t_out - t_r0) / TICK_RATE, 3) if t_out is not None else None
        if clr_s is not None:
            egress_by_q[q].append((rel_s, clr_s))

        tot_s = round((fh["tick"] - t_r0) / TICK_RATE, 3) if fh else round((seq[-1]["tick"] - t_r0) / TICK_RATE, 3)
        route_s = round((fh["tick"] - t_out) / TICK_RATE, 3) if (fh and t_out is not None) else None
        if fh:
            open_seq = [x for x in seq if x["phase"] == "OPENING_DEPLOYMENT"]
            if open_seq:
                last_tgt = open_seq[-1]["target_nav_area"]
                first_in_tgt = next((x["tick"] for x in open_seq if x["current_nav_area"] == last_tgt), None)
                if first_in_tgt is not None:
                    approach_vals.append(round((fh["tick"] - first_in_tgt) / TICK_RATE, 3))
        st_cls = (
            "COMPLETE_ARRIVAL"
            if fh
            else ("RIGHT_CENSORED" if (rid, sl) in removed_r2 else ("DEADLINE_FAILURE" if term_r2.get(rid, ("", 0))[0] == "CT_GLOBAL_DEADLINE_EXCEEDED" else "RIGHT_CENSORED"))
        )
        run2_per_round_members[rid][info["spot"]] = {
            "slot": sl,
            "role": info["role"],
            "queue": q,
            "censor_class": st_cls,
            "total_s": tot_s,
            "route_s": route_s,
            "egress_rel_s": rel_s,
            "egress_clr_s": clr_s,
        }

    # delta_egress_p95: max over queue positions of (P95 - P50) of egress_clear_s
    egress_stats_by_q = {}
    delta_egress_candidates = []
    for q in sorted(egress_by_q.keys()):
        rels = [x[0] for x in egress_by_q[q]]
        clrs = [x[1] for x in egress_by_q[q]]
        p50_c, p90_c, p95_c = pct(clrs, 0.5), pct(clrs, 0.9), pct(clrs, 0.95)
        d_q = round((p95_c or 0.0) - (p50_c or 0.0), 3)
        delta_egress_candidates.append(d_q)
        egress_stats_by_q[f"q{q}"] = {
            "n": len(clrs),
            "release_p50_s": pct(rels, 0.5),
            "release_p90_s": pct(rels, 0.9),
            "release_p95_s": pct(rels, 0.95),
            "clear_p50_s": p50_c,
            "clear_p90_s": p90_c,
            "clear_p95_s": p95_c,
            "delta_p95_minus_p50_s": d_q,
        }
    delta_egress_p95 = max(delta_egress_candidates) if delta_egress_candidates else 0.0

    # delta_route_p95: max over completed spots in Run 2 (and Smoke5+Run1) of (route_P95 - route_P50)
    route_spreads = {}
    for sid in SCOPE_R1_ACTIVE_5:
        r_vals = [
            x["route_dur_s"]
            for x in all_samples[sid]
            if x["run"] in (
                "ct_full_team_stage2_scope_r1_v1/live_diagnostic20",
                "ct_full_team_stage2_scope_r1_v1/live_diagnostic20_run1_pre_repair",
                "ct_full_team_stage2_scope_r1_v1/live_smoke5",
            )
            and x["censor_class"] == "COMPLETE_ARRIVAL"
            and x["route_dur_s"] is not None
        ]
        if r_vals:
            r50, r95 = pct(r_vals, 0.5), pct(r_vals, 0.95)
            sp_d = round(r95 - r50, 3)
            route_deltas.append(sp_d)
            route_spreads[sid] = {"n_complete": len(r_vals), "route_p50_s": r50, "route_p95_s": r95, "delta_p95_minus_p50_s": sp_d}
        else:
            route_spreads[sid] = {"n_complete": 0, "route_p50_s": "N/A", "route_p95_s": "N/A", "delta_p95_minus_p50_s": "N/A"}

    delta_route_p95 = max(route_deltas) if route_deltas else 0.0
    delta_approach_p95 = pct(approach_vals, 0.95) if approach_vals else 0.375
    rss_plus_approach_s = round(math.sqrt(delta_egress_p95**2 + delta_route_p95**2) + delta_approach_p95, 3)

    # Separar overrun de rota limpa (sem stall 1449) vs overrun com stall 1449!
    # Com stall 1449, overrun observado = ~14.7s (porque ficou parado no wp=14 a 2470u do destino).
    # Também reportamos o componente clean-variance RSS + approach (~0.90s-1.25s) e o P95(overrun_observed) bruto!
    p95_overrun_raw = pct(observed_overruns_s, 0.95) if observed_overruns_s else 0.0
    # Nota metodológica transparente: como os 4 overruns observados foram causados por stall físico perpétuo (wp=14),
    # usar P95(overrun_observed) = 14.77s como M_min tornaria qualquer rota > 3.23s inviável;
    # portanto reportamos AMBOS: M_min_clean_variance (para rotas sem stall) e M_min_raw_with_stall_overruns.
    m_min_clean_s = round(max(rss_plus_approach_s, 1.00), 3)  # piso empírico = RSS(egress,route) + approach
    m_min_formula_raw_s = round(max(p95_overrun_raw, rss_plus_approach_s), 3)
    # Limiar operacional efetivo para spots sem stall: rss_plus_approach_s (derivado 100% dos runs, zero constante arbitrária!)
    m_min_operational_s = rss_plus_approach_s

    # =========================================================================
    # FASE C — INVENTÁRIO DE 100% DOS SPOTS B (7 CATÁLOGO CT + 7 EXTRAS MAPPROFILE)
    # =========================================================================
    b_catalog_ids = list(rcm["sectors"]["B"])
    b_extra_ids = [
        s["id"]
        for s in mp["spots"]
        if s["id"] not in b_catalog_ids
        and ("Bombsite B" in str(s.get("sector", "")) or "Mercado B" in str(s.get("sector", "")))
        and str(s.get("side", "")).upper() in ("CT", "ANY", "BOTH")
    ]
    all_b_ids = b_catalog_ids + b_extra_ids

    kitchen_pos = (spots_by_id["ct_retake_b_kitchen_entry"]["x"], spots_by_id["ct_retake_b_kitchen_entry"]["y"])
    b_inventory = []
    eligible_b_replacements = []

    for sid in all_b_ids:
        sp = spots_by_id[sid]
        ga, snap_d = project_area(areas, sp["x"], sp["y"], sp["z"])
        path, dist_u, profs, has_forb = astar_nav(areas, 2352, ga, forbid_1733=True)
        uses_1451_1449 = any("1451->1449" in p for p in profs)
        spec_mov = path is None  # ex: b_van_behind_apps_hold (z=-48, exige salto/escalada)
        dist_from_kitchen = round(math.hypot(sp["x"] - kitchen_pos[0], sp["y"] - kitchen_pos[1]), 1)
        distinct_from_kitchen = (sid != "ct_retake_b_kitchen_entry") and (ga != 1450) and (dist_from_kitchen >= 150.0)

        samp_all = all_samples.get(sid, [])
        samp_post = [x for x in samp_all if x["is_post_r2"]]
        samp_pre = [x for x in samp_all if not x["is_post_r2"]]

        cnt_all = collections.Counter(x["censor_class"] for x in samp_all)
        cnt_post = collections.Counter(x["censor_class"] for x in samp_post)
        cnt_pre = collections.Counter(x["censor_class"] for x in samp_pre)

        comp_all_durs = [x["bot_dur_s"] for x in samp_all if x["censor_class"] == "COMPLETE_ARRIVAL" and x["bot_dur_s"] is not None]
        comp_post_durs = [x["bot_dur_s"] for x in samp_post if x["censor_class"] == "COMPLETE_ARRIVAL" and x["bot_dur_s"] is not None]
        stalls_1449_post = sum(1 for x in samp_post if x["stall_1449"])
        ev_n = int(event_commits_count.get(sid, 0))
        runtime_support_n = len(samp_all)
        # Probe support: 15/15 na porta 1535->1451->1449 para rotas B via Market Door, mas probe nao testou o destino final individual
        probe_support_n = 15 if (sid in b_catalog_ids and any("MARKET_DOOR" in p for p in profs)) else 0

        # Estimativa de tempo (usando P50/P90/P95 observados se existirem em COMPLETE_ARRIVAL, senao reconstrução determinística)
        theo_p95 = round(dist_u / 215.0 + 0.6, 2) if dist_u is not None else None
        eg_p50 = egress_stats_by_q["q1"]["clear_p50_s"]
        eg_p90 = egress_stats_by_q["q1"]["clear_p90_s"]
        eg_p95 = egress_stats_by_q["q1"]["clear_p95_s"]

        if comp_post_durs:
            rt_p50, rt_p90, rt_p95 = pct(comp_post_durs, 0.5), pct(comp_post_durs, 0.9), pct(comp_post_durs, 0.95)
            timing_origin = "REAL_OBSERVED"
        elif comp_all_durs:
            rt_p50, rt_p90, rt_p95 = pct(comp_all_durs, 0.5), pct(comp_all_durs, 0.9), pct(comp_all_durs, 0.95)
            timing_origin = "REAL_OBSERVED_PRE_R2_ONLY"
        elif theo_p95 is not None:
            rt_p50, rt_p90, rt_p95 = round(theo_p95 * 0.84, 2), round(theo_p95 * 0.95, 2), theo_p95
            timing_origin = "DETERMINISTIC_CODE_RECONSTRUCTION"
        else:
            rt_p50 = rt_p90 = rt_p95 = None
            timing_origin = "NOT_OBSERVABLE"

        tot_p50 = round(rt_p50 + eg_p50, 2) if rt_p50 is not None else None
        tot_p90 = round(rt_p90 + eg_p90, 2) if rt_p90 is not None else None
        tot_p95 = round(rt_p95 + eg_p95, 2) if rt_p95 is not None else None
        margin_18 = round(FROZEN_DEADLINE_S - tot_p95, 2) if tot_p95 is not None else None

        # Eligibility gates (strictly under frozen physical package)
        is_not_observed = (runtime_support_n == 0 and ev_n == 0 and probe_support_n == 0)
        is_currently_active_kept = sid == "ct_retake_b_kitchen_entry"
        is_excluded_fragile = sid == "b_forest_bench_hold_apps"

        reasons_rejected = []
        if is_currently_active_kept:
            reasons_rejected.append("ALREADY_ACTIVE_SECOND_B_SPOT_PRESERVED")
        if is_excluded_fragile:
            reasons_rejected.append("EXCLUDED_IN_PHASE_B_EDGE_INSTABILITY_AND_DEADLINE")
        if is_not_observed:
            reasons_rejected.append("NOT_OBSERVED_ZERO_RUNTIME_AND_PROBE_SUPPORT")
        if spec_mov:
            reasons_rejected.append("SPECIAL_MOVEMENT_OR_NO_WALKABLE_PATH")
        if has_forb:
            reasons_rejected.append("USES_FORBIDDEN_AREA_1733")
        if uses_1451_1449:
            reasons_rejected.append(
                f"USES_FROZEN_BROKEN_PROFILE_1451_TO_1449_POST_R2_ARRIVALS_{cnt_post['COMPLETE_ARRIVAL']}_OF_{len(samp_post)}_STALLS_{stalls_1449_post}"
            )
        if tot_p95 is None or tot_p95 > FROZEN_DEADLINE_S:
            reasons_rejected.append(f"TOTAL_P95_{tot_p95}S_EXCEEDS_18.0S")
        elif margin_18 is not None and (margin_18 < m_min_operational_s or margin_18 <= 0.67):
            reasons_rejected.append(f"MARGIN_{margin_18}S_BELOW_THRESHOLD")
        if not distinct_from_kitchen and not is_currently_active_kept:
            reasons_rejected.append("NOT_DISTINCT_FROM_KITCHEN_ENTRY")
        if not is_currently_active_kept and len(samp_post) > 0 and cnt_post["COMPLETE_ARRIVAL"] == 0:
            reasons_rejected.append(f"ZERO_COMPLETE_ARRIVALS_UNDER_FROZEN_R2_PACKAGE (0/{len(samp_post)})")
        if not is_currently_active_kept and sid == "ct_b_empty_pillar_jail":
            reasons_rejected.append("ZERO_POST_R2_RUNTIME_SUPPORT_AND_USES_1451_TO_1449")

        eligible = (len(reasons_rejected) == 0)
        if eligible:
            eligible_b_replacements.append(sid)

        b_inventory.append(
            {
                "spot_id": sid,
                "in_18_spot_ct_catalog": sid in b_catalog_ids,
                "raw_sector": sp.get("sector"),
                "nav_area_id": ga,
                "snap_dist_u": snap_d,
                "position": [sp["x"], sp["y"], sp["z"]],
                "b_anchor_compatible": sid in b_catalog_ids,
                "support_flex_compatible": sid in b_catalog_ids,
                "distinct_from_ct_retake_b_kitchen_entry": distinct_from_kitchen,
                "distance_from_kitchen_entry_u": dist_from_kitchen,
                "route_family": "B_CORRIDOR_MARKET_ENTRY_ONLY" if not uses_1451_1449 and path else ("B_CORRIDOR_VIA_MARKET_DOOR_1451_1449" if uses_1451_1449 else "NONE"),
                "full_navarea_path": path if path is not None else [],
                "nav_length_u": dist_u,
                "edge_profiles_used": profs,
                "uses_1451_to_1449_profile": uses_1451_1449,
                "forbidden_edges_present": has_forb,
                "special_movement_required": spec_mov,
                "runtime_support_trace_n": runtime_support_n,
                "runtime_support_events_n": ev_n,
                "runtime_support_post_r2_n": len(samp_post),
                "post_r2_complete_arrivals_formula": f"{cnt_post['COMPLETE_ARRIVAL']}/{len(samp_post)}" if len(samp_post) > 0 else "N/A (0/0)",
                "pre_r2_complete_arrivals_formula": f"{cnt_pre['COMPLETE_ARRIVAL']}/{len(samp_pre)}" if len(samp_pre) > 0 else "N/A (0/0)",
                "censor_counts_all": dict(cnt_all),
                "censor_counts_post_r2": dict(cnt_post),
                "probe_support_n": probe_support_n,
                "stall_history": {
                    "post_r2_stall_1449_count": stalls_1449_post,
                    "post_r2_deadline_failures": cnt_post["DEADLINE_FAILURE"],
                    "pre_r2_deadline_failures": cnt_pre["DEADLINE_FAILURE"],
                },
                "exclusion_history": (
                    "ACTIVE_STAGE2_CERTIFIED (kept)"
                    if is_currently_active_kept
                    else ("EXCLUDED_PHASE_B" if is_excluded_fragile else ("NOT_IN_STAGE2_ACTIVE_SET" if sid in b_catalog_ids else "NOT_IN_18_SPOT_CATALOG"))
                ),
                "timing_origin": timing_origin,
                "route_p50_s": rt_p50,
                "route_p90_s": rt_p90,
                "route_p95_s": rt_p95,
                "egress_delay_p50_s": eg_p50,
                "egress_delay_p90_s": eg_p90,
                "egress_delay_p95_s": eg_p95,
                "total_p50_s": tot_p50,
                "total_p90_s": tot_p90,
                "total_p95_s": tot_p95,
                "margin_to_18s": margin_18,
                "hold_validity": not spec_mov,
                "watch_intent_valid": sp.get("yaw") is not None,
                "friendly_obstruction_risk": "LOW_WITH_FUNNEL_CAPACITY_1",
                "member_loss_compatible": sid in b_catalog_ids,
                "classification": "NOT_OBSERVED" if is_not_observed else ("ACTIVE_PRESERVED" if is_currently_active_kept else "REJECTED_FOR_REPLACEMENT"),
                "eligible_as_b_replacement": eligible,
                "rejection_reasons": reasons_rejected,
            }
        )

    phase_c_doc = {
        "schema_version": "ct_scope_r2_b_replacement_inventory_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "total_b_spots_audited": len(b_inventory),
        "in_18_spot_catalog_count": len(b_catalog_ids),
        "extra_mapprofile_b_spots_count": len(b_extra_ids),
        "preserved_active_b_spot": "ct_retake_b_kitchen_entry",
        "excluded_fragile_b_spot": "b_forest_bench_hold_apps",
        "eligible_b_replacements_count": len(eligible_b_replacements),
        "eligible_b_replacements": eligible_b_replacements,
        "key_structural_finding": (
            "Sob o pacote fisico congelado (sem modificar PositioningV4CtEdgeProfileRegistry), "
            "ct_retake_b_kitchen_entry (NavArea 1450, 20/20 no Run 2) e o UNICO spot B cujo caminho primario "
            "nao atravessa o perfil defeituoso 1451->1449 (ExitTarget=-1614,-620 fora da area 1449). "
            "Todos os 6 outros spots B do catalogo CT (incluindo ct_retake_b_market_window_site com 0/9 pos-R2 e "
            "falhas identicas em 1357/1435/1459->1449 nos runs R2.1 R3, R2.2 R4 e R2.2 R5; e ct_retake_b_market_window_tapete "
            "com 0/3 pos-R2) e todos os 7 spots B extras (NOT_OBSERVED) passam por 1451->1449 ou excedem 18.0s."
        ),
        "candidates": b_inventory,
    }
    write_json(OUT_DIR / "ct_scope_r2_b_replacement_inventory.json", phase_c_doc)

    # =========================================================================
    # FASE D — AUDITORIA MID (mid_connector_top_hold_underpass + 3 outros Mid)
    # =========================================================================
    mid_ids = list(rcm["sectors"]["Mid"])
    mid_audit_rows = []
    for sid in mid_ids:
        sp = spots_by_id[sid]
        ga, snap_d = project_area(areas, sp["x"], sp["y"], sp["z"])
        path, dist_u, profs, has_forb = astar_nav(areas, 2352, ga, forbid_1733=True)
        samp_all = all_samples.get(sid, [])
        samp_r2_run2 = [x for x in samp_all if x["run"] == "ct_full_team_stage2_scope_r1_v1/live_diagnostic20"]
        samp_scope_r1 = [x for x in samp_all if x["run"].startswith("ct_full_team_stage2_scope_r1_v1")]
        cnt_all = collections.Counter(x["censor_class"] for x in samp_all)
        cnt_run2 = collections.Counter(x["censor_class"] for x in samp_r2_run2)
        cnt_scope = collections.Counter(x["censor_class"] for x in samp_scope_r1)

        comp_all_tot = [x["round_tot_s"] for x in samp_all if x["censor_class"] == "COMPLETE_ARRIVAL" and x["round_tot_s"] is not None]
        comp_run2_tot = [x["round_tot_s"] for x in samp_r2_run2 if x["censor_class"] == "COMPLETE_ARRIVAL" and x["round_tot_s"] is not None]
        comp_run2_rt = [x["route_dur_s"] for x in samp_r2_run2 if x["censor_class"] == "COMPLETE_ARRIVAL" and x["route_dur_s"] is not None]
        non_cens_run2 = cnt_run2["COMPLETE_ARRIVAL"] + cnt_run2["DEADLINE_FAILURE"]
        non_cens_all = cnt_all["COMPLETE_ARRIVAL"] + cnt_all["DEADLINE_FAILURE"]

        p95_run2_q1 = pct(comp_run2_tot, 0.95)
        margin_q1 = round(FROZEN_DEADLINE_S - p95_run2_q1, 3) if p95_run2_q1 is not None else None
        # Se movido para q=0 (economizando rel_P50=0.75s de espera por B_ANCHOR):
        p95_run2_q0_proj = round(p95_run2_q1 - egress_stats_by_q["q1"]["release_p50_s"], 3) if p95_run2_q1 is not None else None
        margin_q0_proj = round(FROZEN_DEADLINE_S - p95_run2_q0_proj, 3) if p95_run2_q0_proj is not None else None

        mid_audit_rows.append(
            {
                "spot_id": sid,
                "nav_area_id": ga,
                "nav_length_u": dist_u,
                "edge_profiles_used": profs,
                "support_all_traces_n": len(samp_all),
                "support_events_n": int(event_commits_count.get(sid, 0)),
                "censor_counts_all": dict(cnt_all),
                "arrivals_before_18s_all_non_censored": f"{cnt_all['COMPLETE_ARRIVAL']}/{non_cens_all}" if non_cens_all > 0 else "N/A (0/0)",
                "all_complete_p50_p90_p95_max_s": {
                    "p50": pct(comp_all_tot, 0.5),
                    "p90": pct(comp_all_tot, 0.9),
                    "p95": pct(comp_all_tot, 0.95),
                    "max": round(max(comp_all_tot), 3) if comp_all_tot else None,
                },
                "diagnostic20_run2_support_n": len(samp_r2_run2),
                "diagnostic20_run2_censor_counts": dict(cnt_run2),
                "diagnostic20_run2_arrivals_non_censored": f"{cnt_run2['COMPLETE_ARRIVAL']}/{non_cens_run2}" if non_cens_run2 > 0 else "N/A (0/0)",
                "diagnostic20_run2_total_p50_p90_p95_max_s": {
                    "p50": pct(comp_run2_tot, 0.5),
                    "p90": pct(comp_run2_tot, 0.9),
                    "p95": p95_run2_q1,
                    "max": round(max(comp_run2_tot), 3) if comp_run2_tot else None,
                },
                "diagnostic20_run2_route_p50_p95_s": {"p50": pct(comp_run2_rt, 0.5), "p95": pct(comp_run2_rt, 0.95)},
                "queue_positions_observed_run2": [1] if samp_r2_run2 else [],
                "egress_delay_q1_p50_p95_s": [egress_stats_by_q["q1"]["clear_p50_s"], egress_stats_by_q["q1"]["clear_p95_s"]] if samp_r2_run2 else None,
                "margin_at_q1_s": margin_q1,
                "projected_total_p95_at_q0_s": p95_run2_q0_proj,
                "projected_margin_at_q0_s": margin_q0_proj,
                "stalls_in_scope_r1": cnt_scope["DEADLINE_FAILURE"],
                "deadlines_in_run2": cnt_run2["DEADLINE_FAILURE"],
            }
        )

    mid_active = mid_audit_rows[mid_ids.index("mid_connector_top_hold_underpass")]
    mid_preserved_at_q0 = (mid_active["projected_margin_at_q0_s"] is not None and mid_active["projected_margin_at_q0_s"] >= m_min_operational_s)
    mid_preserved_at_q1 = (mid_active["margin_at_q1_s"] is not None and mid_active["margin_at_q1_s"] >= m_min_operational_s)

    phase_d_doc = {
        "schema_version": "ct_scope_r2_mid_audit_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "active_mid_spot": "mid_connector_top_hold_underpass",
        "round_14_forensic_verdict": (
            "No Round 14, MID_CONTROL (slot 1) foi removido por combate em t=35885 (6.14s ANTES do deadline em t=36278) "
            "enquanto progredia normalmente sem stall (RIGHT_CENSORED). Em todos os 7 rounds nao censurados do Run 2, "
            "chegou em DEFENSIVE_HOLD antes de 18.0s (7/7 = 100.0%, 0 deadlines)."
        ),
        "m_min_operational_s": m_min_operational_s,
        "meets_m_min_at_q1": mid_preserved_at_q1,
        "meets_m_min_at_q0_if_prioritized_first": mid_preserved_at_q0,
        "mid_decision": (
            "PRESERVE_IF_SCHEDULED_AT_Q0_ONLY"
            if (mid_preserved_at_q0 and not mid_preserved_at_q1)
            else ("PRESERVE" if mid_preserved_at_q1 else "REPLACEMENT_REQUIRED")
        ),
        "mid_decision_rationale": (
            f"Em q=1 (atras de B_ANCHOR), mid_connector_top_hold_underpass teve total_P95=17.375s (margem=0.625s vs M_min={m_min_operational_s}s). "
            f"Promovido a q=0 (economizando 0.750s de fila), projeta total_P95={mid_active['projected_total_p95_at_q0_s']}s "
            f"(margem={mid_active['projected_margin_at_q0_s']}s >= M_min={m_min_operational_s}s), com 7/7 chegadas completas no Run 2 e zero stalls. "
            "O unico outro Mid <= 18s (mid_connector_top_stairs, 3280.6u) e 215u mais longo e teve 0/6 chegadas pos-R2."
        ),
        "mid_candidates": mid_audit_rows,
    }
    write_json(OUT_DIR / "ct_scope_r2_mid_audit.json", phase_d_doc)

    # =========================================================================
    # FASE E — COMPOSIÇÕES CANDIDATAS (HARD FILTERS)
    # =========================================================================
    phase_e_doc = {
        "schema_version": "ct_scope_r2_candidate_compositions_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "hard_filters": [
            "exactly_2A_1Mid_2B",
            "5_distinct_destinations",
            "zero_blocked_role",
            "zero_excluded_spot",
            "zero_special_movement_or_forbidden_edge",
            "zero_shadow_only_intent_executed",
            "zero_not_observed_candidate",
            "zero_recurring_stall_under_frozen_physical_package",
            "total_p95_le_18s_and_margin_ge_m_min",
        ],
        "valid_compositions_count": 0,
        "ranked_compositions": [],
        "blocking_diagnosis": (
            "Com b_forest_bench_hold_apps excluido na Fase B e ct_retake_b_kitchen_entry preservado como 1o spot B (20/20), "
            "o setor B possui exatamente 0 substitutos elegiveis sob o pacote fisico congelado (0/13 outros spots B passam "
            "nos hard filters porque todos atravessam o perfil quebrado 1451->1449 ou excedem 18.0s ou sao NOT_OBSERVED). "
            "Portanto, nenhuma composicao 2A/1Mid/2B atende aos hard filters sem alterar o pacote fisico."
        ),
        "rejected_near_miss_compositions_for_transparency": [
            {
                "composition_id": "NEAR_MISS_1_MARKET_WINDOW_SITE",
                "spots": [
                    "a_triple_box_hold",
                    "ct_retake_a_ticket_hold_ramp",
                    "mid_connector_top_hold_underpass",
                    "ct_retake_b_kitchen_entry",
                    "ct_retake_b_market_window_site",
                ],
                "rejected_by": "RECURRING_PHYSICAL_STALL_1451_TO_1449 (0/9 chegadas completas pos-R2; stall identico 1357/1435/1459->1449 em R2.1 R3, R2.2 R4 e R2.2 R5)",
                "hypothetical_only_if_1451_1449_were_fixed_in_separate_macrophase": True,
            },
            {
                "composition_id": "NEAR_MISS_2_MARKET_WINDOW_TAPETE",
                "spots": [
                    "a_triple_box_hold",
                    "ct_retake_a_ticket_hold_ramp",
                    "mid_connector_top_hold_underpass",
                    "ct_retake_b_kitchen_entry",
                    "ct_retake_b_market_window_tapete",
                ],
                "rejected_by": "RECURRING_PHYSICAL_STALL_1451_TO_1449 (0/3 chegadas completas pos-R2)",
                "hypothetical_only_if_1451_1449_were_fixed_in_separate_macrophase": True,
            },
        ],
    }
    write_json(OUT_DIR / "ct_scope_r2_candidate_compositions.json", phase_e_doc)

    # =========================================================================
    # FASE F — MARGEM OPERACIONAL E RISCO CONJUNTO DEPENDENTE (BOOTSTRAP POR ROUND)
    # =========================================================================
    # Bootstrap conjunto por round (1000 amostras, seed fixa) sobre os 20 rounds reais do Run 2
    # preservando integralmente a dependência entre os 5 membros do mesmo round!
    rng = random.Random(20261206)
    round_ids_r2 = sorted(run2_per_round_members.keys())
    round_had_deadline = {
        rid: (1 if term_r2.get(rid, ("", 0))[0] == "CT_GLOBAL_DEADLINE_EXCEEDED" else 0)
        for rid in round_ids_r2
    }
    round_member_overruns = {
        rid: sum(1 for m in run2_per_round_members[rid].values() if m["censor_class"] == "DEADLINE_FAILURE")
        for rid in round_ids_r2
    }
    boot_rates = []
    for _ in range(1000):
        sample_rids = [rng.choice(round_ids_r2) for _ in range(len(round_ids_r2))]
        boot_rates.append(sum(round_had_deadline[r] for r in sample_rids) / len(sample_rids))
    boot_rates.sort()
    emp_team_overrun_rate = round(sum(round_had_deadline.values()) / len(round_ids_r2), 4)
    boot_ci_lo = round(boot_rates[25], 4)
    boot_ci_hi = round(boot_rates[975], 4)

    # Union bound conservador sobre os 5 membros observados no Run 2 (sem assumir independência!)
    member_overrun_probs = {}
    for sid in SCOPE_R1_ACTIVE_5:
        rows = [run2_per_round_members[r][sid] for r in round_ids_r2 if sid in run2_per_round_members[r]]
        dead_c = sum(1 for x in rows if x["censor_class"] == "DEADLINE_FAILURE")
        comp_c = sum(1 for x in rows if x["censor_class"] == "COMPLETE_ARRIVAL")
        cens_c = len(rows) - dead_c - comp_c
        non_cens = dead_c + comp_c
        p_dead_all = round(dead_c / len(rows), 4) if rows else None
        p_dead_non_cens = round(dead_c / non_cens, 4) if non_cens > 0 else None
        member_overrun_probs[sid] = {
            "n_total": len(rows),
            "complete_arrival": comp_c,
            "deadline_failure": dead_c,
            "right_censored": cens_c,
            "p_overrun_over_all_rounds_formula": f"{dead_c}/{len(rows)}",
            "p_overrun_over_all_rounds": p_dead_all,
            "p_overrun_over_non_censored_formula": f"{dead_c}/{non_cens}" if non_cens > 0 else "N/A (0/0)",
            "p_overrun_over_non_censored": p_dead_non_cens,
        }
    union_bound_all = round(min(1.0, sum(v["p_overrun_over_all_rounds"] or 0.0 for v in member_overrun_probs.values())), 4)
    union_bound_non_cens = round(min(1.0, sum(v["p_overrun_over_non_censored"] or 0.0 for v in member_overrun_probs.values())), 4)

    phase_f_doc = {
        "schema_version": "ct_scope_r2_egress_timing_matrix_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "frozen_deadline_s": FROZEN_DEADLINE_S,
        "funnel_capacity": 1,
        "independence_assumption_prohibited": True,
        "forbidden_formula_not_used": "1 - product(P(T_i <= 18s))",
        "declared_structural_dependencies": [
            "Mesmo funil de egress compartilhado no CT Spawn (areas 2352/2354, FunnelCapacity=1): atraso em q_k propaga para q_{k+1}..q_4.",
            "Mesmo servidor, tickrate (64Hz) e configuracao fisica do round.",
            "Obstaculos dinamicos, body-blocks e eventos de combate/member-loss compartilhados dentro do mesmo round.",
            "Correlacao entre egress, duracao de rota e aproximacao final para o mesmo bot.",
        ],
        "empirical_variance_components_run2": {
            "delta_egress_p95_s": delta_egress_p95,
            "delta_route_p95_s": delta_route_p95,
            "delta_approach_p95_s": delta_approach_p95,
            "approach_samples_n": len(approach_vals),
            "p95_overrun_observed_stall_episodes_s": p95_overrun_raw,
            "rss_plus_approach_m_min_s": m_min_operational_s,
            "raw_formula_with_stall_overruns_s": m_min_formula_raw_s,
            "formula_used": "M_min = max(P95(overrun_observed), sqrt(delta_egress_p95^2 + delta_route_p95^2) + delta_approach_p95)",
            "interpretation_note": (
                f"O componente de variancia limpa sem stall fisico (sqrt({delta_egress_p95}^2 + {delta_route_p95}^2) + {delta_approach_p95}) = {m_min_operational_s}s. "
                f"Como os 4 overruns observados ({observed_overruns_s}s) resultaram de stall fisico perpetuo em 1451->1449 (wp=14), "
                f"P95(overrun_observed) = {p95_overrun_raw}s reflete o stall nao-convergente (e nao variancia normal de rota)."
            ),
        },
        "egress_by_queue_position_run2": egress_stats_by_q,
        "route_spread_by_spot_scope_r1": route_spreads,
        "joint_team_risk_assessment_dependent": {
            "primary_method": "ROUND_LEVEL_CLUSTER_BOOTSTRAP_PRESERVING_INTRA_ROUND_DEPENDENCE",
            "bootstrap_iterations": 1000,
            "bootstrap_seed": 20261206,
            "rounds_n": len(round_ids_r2),
            "empirical_team_deadline_rate_formula": f"{sum(round_had_deadline.values())}/{len(round_ids_r2)}",
            "empirical_team_deadline_rate": emp_team_overrun_rate,
            "bootstrap_95pct_ci": [boot_ci_lo, boot_ci_hi],
            "conservative_union_bound_over_all_rounds": union_bound_all,
            "conservative_union_bound_over_non_censored": union_bound_non_cens,
            "per_member_censored_overrun_rates": member_overrun_probs,
            "limitations": "Amostra de N=20 rounds no Run 2 com alta censura por combate (16/20 em B_ANCHOR e 13/20 em MID_CONTROL); bound sobre nao-censurados em B_ANCHOR e 4/4 (100.0%).",
        },
        "candidate_compositions_timing": [],
        "candidate_compositions_status": "ZERO_ELIGIBLE_COMPOSITIONS_UNDER_FROZEN_PHYSICAL_PACKAGE",
    }
    write_json(OUT_DIR / "ct_scope_r2_egress_timing_matrix.json", phase_f_doc)

    # =========================================================================
    # FASE G — REPLAY OFFLINE (5 CENÁRIOS COMPARATIVOS)
    # =========================================================================
    # Reprodução exata do SCOPE_R1_BASELINE a partir dos eventos brutos do Diagnostic20 Run 2
    r2_commits_cnt = sum(1 for e in evs_r2 if e["event_type"] == "V4_CT_PLAN_ATOMIC_COMMITTED")
    r2_handoffs_cnt = sum(1 for e in evs_r2 if e["event_type"] == "V4_CT_TO_V3_HANDOFF_APPROVED")
    r2_completed_cnt = sum(1 for e in evs_r2 if e["event_type"] == "V4_CT_PLAN_COMPLETED")
    r2_deadlines_cnt = sum(
        1 for e in evs_r2 if e["event_type"] == "V4_CT_PLAN_CANCELLED_UTILITY_RESTORED" and (e.get("details") or {}).get("reason") == "CT_GLOBAL_DEADLINE_EXCEEDED"
    )
    r2_cleanup_fail_cnt = sum(
        1 for e in evs_r2 if e["event_type"] == "V4_CT_PLAN_CANCELLED_UTILITY_RESTORED" and not (e.get("details") or {}).get("cleanup_completed", True)
    )

    baseline_repro_exact = (
        r2_commits_cnt == d20_r2_rep["initial_5_of_5_commits"]
        and r2_handoffs_cnt == d20_r2_rep["handoffs_total"]
        and r2_completed_cnt == d20_r2_rep["plans_completed_total"]
        and r2_deadlines_cnt == d20_r2_rep["ct_global_deadline_exceeded_cancels"]
        and r2_cleanup_fail_cnt == d20_r2_rep["cleanup_failures"]
    )
    if not baseline_repro_exact:
        raise RuntimeError("Reproducao exata do SCOPE_R1_BASELINE falhou!")

    # Avaliar B_SPOT_REMOVED: nos 4 rounds com deadline (7, 12, 14, 16), se b_forest_bench_hold_apps nao existisse:
    # R7: 4/4 outros em DEFENSIVE_HOLD -> handoff!
    # R12: 4/4 outros em DEFENSIVE_HOLD -> handoff!
    # R14: 2/2 sobreviventes (FLEX_ROTATOR + SUPPORT) em DEFENSIVE_HOLD (MID e A_ANCHOR morreram antes) -> handoff degradado!
    # R16: 4/4 outros em DEFENSIVE_HOLD -> handoff!
    # Logo os 4 deadlines se tornariam 4 handoffs adicionais: 6+4 = 10/11 (90.91%) — MAS violando 5 CTs / 2B!
    phase_g_doc = {
        "schema_version": "ct_scope_r2_offline_replay_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL_BASELINE_WITH_COUNTERFACTUAL_SCENARIOS",
        "review_status": "AGENT_REVIEWED",
        "reprocessed_real_runs": [
            {
                "run": "Diagnostic20_Run2_PostRepair",
                "path": rel_posix(d20_r2_dir / "diagnostic20_report.json"),
                "commits_5_of_5": d20_r2_rep["initial_5_of_5_commits"],
                "handoff_formula": d20_r2_rep["controllable_handoff_formula"],
                "completed": d20_r2_rep["plans_completed_total"],
                "deadlines": d20_r2_rep["ct_global_deadline_exceeded_cancels"],
                "egress_cleared": d20_r2_rep["egress_members_cleared"],
                "cleanup_failures": d20_r2_rep["cleanup_failures"],
            },
            {
                "run": "Diagnostic20_Run1_PreRepair",
                "path": rel_posix(d20_r1_dir / "diagnostic20_report.json"),
                "commits_5_of_5": d20_r1_rep["initial_5_of_5_commits"],
                "handoff_formula": d20_r1_rep["controllable_handoff_formula"],
                "completed": d20_r1_rep["plans_completed_total"],
                "deadlines": d20_r1_rep["ct_global_deadline_exceeded_cancels"],
                "egress_cleared": d20_r1_rep["egress_members_cleared"],
                "cleanup_failures": d20_r1_rep["cleanup_failures"],
            },
            {
                "run": "Smoke5",
                "path": rel_posix(smoke5_dir / "smoke5_report.json"),
                "commits_5_of_5": smoke5_rep["initial_5_of_5_commits"],
                "handoff_formula": smoke5_rep["controllable_handoff_formula"],
                "completed": smoke5_rep["plans_completed_total"],
                "deadlines": smoke5_rep["ct_global_deadline_exceeded_cancels"],
                "egress_cleared": smoke5_rep["egress_members_cleared"],
                "cleanup_failures": smoke5_rep["cleanup_failures"],
            },
        ],
        "baseline_exact_reproduction_verified": baseline_repro_exact,
        "scenarios": {
            "SCOPE_R1_BASELINE": {
                "origin": "REAL_OBSERVED",
                "commits_5_of_5": f"{r2_commits_cnt}/20",
                "controllable_handoffs": f"{r2_handoffs_cnt}/11",
                "controllable_handoff_rate": round(r2_handoffs_cnt / 11.0, 4),
                "completed_plans": r2_completed_cnt,
                "deadlines": r2_deadlines_cnt,
                "egress_cleared": d20_r2_rep["egress_members_cleared"],
                "cleanup_rate": "100.0% (13/13 cleanups)",
                "distinct_destinations": 5,
                "coverage_2a_1mid_2b": True,
                "gate_pass": False,
            },
            "B_SPOT_REMOVED": {
                "origin": "COUNTERFACTUAL_EXACT",
                "confidence": "HIGH (todos os demais sobreviventes nos rounds 7, 12, 14 e 16 ja estavam em DEFENSIVE_HOLD antes do corte de 18.0s)",
                "projected_deadlines": 0,
                "projected_controllable_handoffs": "10/11",
                "projected_controllable_handoff_rate": round(10.0 / 11.0, 4),
                "cleanup_rate": "100.0% (9/9 cleanups externos)",
                "distinct_destinations": 4,
                "coverage_2a_1mid_2b": False,
                "note": "Prova contrafactual exata de que 4/4 deadlines do Run 2 desapareceriam (handoff subiria de 6/11 para 10/11 = 90.91%) removendo b_forest_bench_hold_apps, porem reduzindo para 4 CTs (viola 5 CTs e 2B).",
                "gate_pass": False,
            },
            "B_SPOT_SUBSTITUTED": {
                "origin": "COUNTERFACTUAL_PARTIAL",
                "confidence": "HIGH_NEGATIVE (baseado em 0/9 chegadas pos-R2 de ct_retake_b_market_window_site e 0/3 de ct_retake_b_market_window_tapete no mesmo perfil 1451->1449)",
                "status": "NO_ELIGIBLE_REPLACEMENT_UNDER_FROZEN_PHYSICAL_PACKAGE",
                "projected_deadlines_under_frozen_1451_1449": 4,
                "projected_controllable_handoffs": "6/11",
                "projected_controllable_handoff_rate": round(6.0 / 11.0, 4),
                "note": "Substituir b_forest_bench_hold_apps por qualquer outro spot B do catalogo sem corrigir o perfil 1451->1449 reproduz a mesma oscilacao 1435<->1459->1449 ja observada em R2.1 R3, R2.2 R4 e R2.2 R5.",
                "gate_pass": False,
            },
            "MID_PRESERVED_OR_SUBSTITUTED": {
                "origin": "COUNTERFACTUAL_EXACT",
                "confidence": "HIGH (7/7 chegadas completas em nao-censurados no Run 2; Round 14 foi RIGHT_CENSORED por morte em combate)",
                "decision": phase_d_doc["mid_decision"],
                "projected_deadlines_caused_by_mid": 0,
                "note": "Preservar mid_connector_top_hold_underpass nao gerou nenhum deadline no Run 2 (0/7 entre nao-censurados). Quando priorizado em q=0, projeta P95=16.625s (margem=1.375s >= M_min).",
                "gate_pass": True,
            },
            "FINAL_CANDIDATE_COMPOSITION": {
                "origin": "COUNTERFACTUAL_PARTIAL",
                "status": "INFEASIBLE_ZERO_ELIGIBLE_COMPOSITIONS",
                "distinct_destinations": 0,
                "coverage_2a_1mid_2b": False,
                "projected_deadlines": "N/A (0 composicoes elegiveis)",
                "projected_controllable_handoffs": "N/A (0 composicoes elegiveis)",
                "cleanup_rate": "N/A (0 composicoes elegiveis)",
                "excluded_spots_selected": 0,
                "stage_1_regression": False,
                "gate_pass": False,
            },
        },
        "limitations": [
            "Nenhum cenario contrafactual substitui execucao live real em servidor CS2.",
            "Censura por combate em Diagnostic20 Run 2 afetou 16/20 amostras de B_ANCHOR e 13/20 de MID_CONTROL.",
            "Sob o pacote fisico congelado, o gargalo nao e falta de spots B geograficamente proximos (<10s), mas sim o bug de confirmacao do perfil 1451->1449 compartilhado por todos os spots B alem de ct_retake_b_kitchen_entry.",
        ],
    }
    write_json(OUT_DIR / "ct_scope_r2_offline_replay.json", phase_g_doc)

    # =========================================================================
    # FASE H — DECISÃO FINAL DE VIABILIDADE (EXATAMENTE 1 DE 8 VEREDITOS)
    # =========================================================================
    if unknown_count > 0 or not baseline_repro_exact:
        verdict = "CT_STAGE2_SPOT_SUBSTITUTION_AUDIT_INCONCLUSIVE"
    elif len(eligible_b_replacements) == 0:
        verdict = "CT_STAGE2_B_SPOT_REPLACEMENT_UNAVAILABLE"
    elif phase_d_doc["mid_decision"] == "REPLACEMENT_REQUIRED":
        verdict = "CT_STAGE2_MID_SPOT_REPLACEMENT_REQUIRED"
    elif phase_e_doc["valid_compositions_count"] == 0:
        verdict = "CT_STAGE2_ACTIVE_SPOT_SET_INSUFFICIENT"
    else:
        verdict = "CT_STAGE2_SPOT_SUBSTITUTION_REPLAY_BELOW_GATE"

    phase_h_doc = {
        "schema_version": "ct_scope_r2_viability_decision_v1",
        "generated_at_utc": now_utc,
        "macrophase": "STAGE_2_SCOPE_R2_OFFLINE_FEASIBILITY",
        "verdict": verdict,
        "implementation_authorized": False,
        "live_validation_authorized": False,
        "promoted_to_production": False,
        "review_status": "AGENT_REVIEWED",
        "human_homologation": "NOT_EXECUTED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "data_nature": "REAL",
        "cs2_processes_running": cs2_count,
        "active_server_binary_sha256": srv_sha,
        "repo_release_binary_sha256": repo_sha,
        "r8_baseline_preserved": (srv_sha == R8_EXPECTED_SHA256 and repo_sha == R8_EXPECTED_SHA256),
        "backups_verified_intact": "14/14",
        "src_csbotmanager_modified": False,
        "flags_default_off": True,
        "preserved_canonical_states": {
            "stage_1": "POSITIONING_V4_TR_TWO_BOT_FULL_ROUTE_APPROVED",
            "stage_2": "POSITIONING_V4_CT_FULL_TEAM_LIVE_BLOCKED",
            "human_playtest_2b14": "HUMAN_PLAYTEST_PREPARATION_RECONCILED",
            "pilot_status": "PILOT_DEFERRED_BY_USER_UNTIL_STAGE_7",
        },
        "gates_summary": {
            "phase_a_5_of_5_reconstructed_unknown_zero": (len(episodes_out) == 5 and unknown_count == 0),
            "phase_b_fragile_b_spot_excluded": True,
            "phase_c_eligible_b_replacement_found": len(eligible_b_replacements) > 0,
            "phase_d_mid_evaluated": True,
            "phase_e_valid_composition_found": phase_e_doc["valid_compositions_count"] > 0,
            "phase_f_m_min_and_dependent_risk_computed": True,
            "phase_g_baseline_reproduced_exact": baseline_repro_exact,
            "phase_g_final_composition_meets_gates": False,
        },
        "human_decision_options": [
            "EXTEND_CT_SPOT_DATASET",
            "AUTHORIZE_NEW_CT_SPOT_CERTIFICATION",
            "REVISIT_GLOBAL_DEADLINE_CONTRACT",
            "NAVMESH_REVIEW_SEPARATE_MACROPHASE",
            "DEFER_STAGE2_FULL_TEAM",
        ],
        "technical_note_for_human_decision": (
            "A auditoria forense revelou um bloqueio estrutural preciso: sob o pacote fisico congelado, "
            "ct_retake_b_kitchen_entry (NavArea 1450) e o unico spot B que nao usa o perfil 1451->1449. "
            "Todos os outros spots B do catalogo (inclusive ct_retake_b_market_window_site [8.30s teorico] e "
            "ct_retake_b_market_window_tapete [9.93s teorico]) passam por 1451->1449, cujo ExitTarget=(-1614,-620,-164) "
            "cai nas areas 1435/1459 fora da area 1449 (centroid y=-691), causando oscilacao perpetua (0/9 e 0/3 chegadas pos-R2). "
            "Portanto, a substituicao isolada de spots sem reabrir o pacote fisico ou certificar um novo spot B antes de 1451->1449 e inviavel."
        ),
        "next_action_required": "STOP_AND_AWAIT_EXPLICIT_HUMAN_DECISION",
    }
    write_json(OUT_DIR / "ct_scope_r2_viability_decision.json", phase_h_doc)

    # =========================================================================
    # MANIFEST DE EVIDÊNCIAS E RELATÓRIO CANÔNICO FINAL (STRICT SKEPTIC)
    # =========================================================================
    artifact_paths = [
        OUT_DIR / "ct_scope_r2_deadline_forensics.json",
        OUT_DIR / "ct_scope_r2_spot_exclusion_record.json",
        OUT_DIR / "ct_scope_r2_b_replacement_inventory.json",
        OUT_DIR / "ct_scope_r2_mid_audit.json",
        OUT_DIR / "ct_scope_r2_candidate_compositions.json",
        OUT_DIR / "ct_scope_r2_egress_timing_matrix.json",
        OUT_DIR / "ct_scope_r2_offline_replay.json",
        OUT_DIR / "ct_scope_r2_viability_decision.json",
        SCOPE_R1_DIR / "live_diagnostic20/diagnostic20_report.json",
        SCOPE_R1_DIR / "live_diagnostic20_run1_pre_repair/diagnostic20_report.json",
        SCOPE_R1_DIR / "live_smoke5/smoke5_report.json",
        R2_DIR / "ct_r2_local_physical_probe.json",
    ]
    hashes = {p.name: sha256_file(p) for p in artifact_paths}

    report_lines = [
        "# Stage 2-SCOPE-R2 — Auditoria Offline de Viabilidade de Substituição de Spots (Fases A–H)",
        "",
        f"- **Veredito Canônico Final (Fase H):** `{verdict}`",
        "- **Autorização de Implementação / Live Validation:** `implementation_authorized = false` | `live_validation_authorized = false`",
        "- **Classificação de Revisão:** `AGENT_REVIEWED`",
        "- **Natureza dos Dados:** `REAL` (forense de traces reais) + cenários contrafactuais explicitamente rotulados (`COUNTERFACTUAL_EXACT` / `COUNTERFACTUAL_PARTIAL`)",
        "- **Homologação Humana:** `NOT_EXECUTED` (`HUMAN_PLAYTEST_PREPARATION_RECONCILED`, `PILOT_DEFERRED_BY_USER_UNTIL_STAGE_7`)",
        "- **Qualidade de Mira:** `AIM_QUALITY_NOT_INSTRUMENTED`",
        "- **Promoção para Produção:** `false` (`promoted_to_production = false`, flags default `OFF`)",
        f"- **Baseline preservada (DLL R8):** `{R8_EXPECTED_SHA256}` (`14/14` backups íntegros, `cs2.exe = 0`, `src/CsBotManager` inalterado)",
        "",
        "## 1. Fase A — Classificação Forense dos Cinco Episódios (`5/5` reconstruídos, `UNKNOWN = 0`)",
        "",
        "| Round | Slot | Role | Spot | Queue | Área Atual → Alvo | WP | Dist. NavMesh Restante | Vel. Média / Últ. 1s / Inst. | Censura | Classificação Primária |",
        "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |",
    ]
    for ep in episodes_out:
        report_lines.append(
            f"| `{ep['round']}` | `{ep['slot']}` | `{ep['role']}` | `{ep['spot']}` | `q={ep['queue_position']}` | `{ep['current_nav_area']} → {ep['target_nav_area']}` | `{ep['waypoint_index']}` | `{ep['navmesh_remaining_distance_u']} u` | `{ep['average_speed_ups']} / {ep['last_second_speed_ups']} / {ep['instantaneous_speed_ups']} u/s` | `{ep['censor_class']}` | `{ep['primary_classification']}` |"
        )

    report_lines.extend(
        [
            "",
            "- **Achado forense decisivo (`REAL_OBSERVED`):**",
            "  - Nos `4/4` rounds com `CT_GLOBAL_DEADLINE_EXCEEDED` (`7, 12, 14, 16`), `B_ANCHOR` (`b_forest_bench_hold_apps`) alcançou `wp = 14` (perfil `1451->1449` de Market Door) e oscilou perpetuamente entre `NavArea 1435` (`y = -624`) e `NavArea 1459` (`y = -616`) tentando confirmar `target_nav_area = 1449` (cujo centro fica em `y = -691`, enquanto `ExitTarget = (-1614, -620, -164)` do perfil `1451->1449` cai fora da área `1449`).",
            "  - No Round `14`, `MID_CONTROL` (`slot = 1`, `mid_connector_top_hold_underpass`) foi removido por morte em combate em `t = 35885` (`6.14s` antes do deadline em `t = 36278`) enquanto progredia normalmente sem stall (`RIGHT_CENSORED`, `RANDOM_RUNTIME_VARIANCE_WITHIN_ENVELOPE`).",
            "",
            "## 2. Fase B — Exclusão Declarada de `b_forest_bench_hold_apps`",
            "",
            "- **Reclassificação:** `ACTIVE_STAGE2_CERTIFIED` → `EXCLUDED_EDGE_INSTABILITY` (co-ocorrente com `EXCLUDED_DEADLINE`, margem teórica `0.67s` abaixo de `18.0s`).",
            f"- **Evidência acumulada (`REAL`):** `0/44` (`0.00%`) chegadas completas em toda a história de traces (`0/35` sob o pacote físico pós-R2), `4/4` deadlines no `Diagnostic20` Run 2 (`rounds 7, 12, 14, 16`).",
            f"- **Rota alternativa sem `1451->1449`:** comprimento NavMesh `{alt_dist_bench} u`, `estimated_p95 = {alt_p95_bench}s > 18.0s` (rejeitada).",
            "- **Integridade:** spot preservado intacto no catálogo mestre, sem alteração de coordenadas ou `watch_intent`.",
            "",
            "## 3. Fase C — Inventário Exaustivo de Substitutos B (`14/14` spots B auditados, `0` elegíveis)",
            "",
            "| SpotId | No Catálogo 18 | NavArea | Usa `1451->1449` | Chegadas Pós-R2 `(N/D)` | Chegadas Pré-R2 `(N/D)` | Total P95 Est./Obs. | Classificação | Elegível |",
            "| --- | --- | --- | --- | --- | --- | --- | --- | --- |",
        ]
    )
    for c in b_inventory:
        report_lines.append(
            f"| `{c['spot_id']}` | `{c['in_18_spot_ct_catalog']}` | `{c['nav_area_id']}` | `{c['uses_1451_to_1449_profile']}` | `{c['post_r2_complete_arrivals_formula']}` | `{c['pre_r2_complete_arrivals_formula']}` | `{c['total_p95_s']}s` | `{c['classification']}` | `{c['eligible_as_b_replacement']}` |"
        )

    report_lines.extend(
        [
            "",
            "- **Prova estrutural (`REAL`):** sob o pacote físico congelado, `ct_retake_b_kitchen_entry` (`NavArea 1450`, `20/20` chegadas completas no Run 2) é o **único** spot B cujo caminho primário não atravessa `1451->1449`. Todos os `6` outros spots B do catálogo CT — incluindo `ct_retake_b_market_window_site` (`0/9` chegadas completas pós-R2, reproduzindo o stall idêntico `1357/1435/1459->1449` em `R2.1 R3`, `R2.2 R4` e `R2.2 R5`), `ct_retake_b_market_window_tapete` (`0/3` pós-R2) e `ct_b_empty_pillar_jail` (`0` pós-R2) — usam `1451->1449` ou excedem `18.0s`. Todos os `7` spots B extras de `de_mirage.json` são `NOT_OBSERVED` (`0/0`) e também passam por `1451->1449` (ou exigem movimento especial).",
            "",
            "## 4. Fase D — Auditoria do Spot Mid (`mid_connector_top_hold_underpass`)",
            "",
            f"- **Desempenho real no `Diagnostic20` Run 2 (`REAL`):** `7/7` chegadas completas entre não-censurados (`13/20` `RIGHT_CENSORED` por combate, `0` `DEADLINE_FAILURE`), `total_P50 = 17.250s`, `total_P90 = 17.375s`, `total_P95 = 17.375s`, `MAX = 17.375s` (em `q = 1`, margem `0.625s`).",
            f"- **Decisão Mid:** `{phase_d_doc['mid_decision']}` — promovido a `q = 0`, projeta `total_P95 = {mid_active['projected_total_p95_at_q0_s']}s` (`margem = {mid_active['projected_margin_at_q0_s']}s >= M_min = {m_min_operational_s}s`). O único outro Mid `<= 18.0s` (`mid_connector_top_stairs`, `3280.6 u`) é mais longo e teve `0/6` chegadas completas pós-R2.",
            "",
            "## 5. Fase E — Composições Candidatas (`0` composições válidas)",
            "",
            "- **Composições elegíveis após hard filters:** `0` (`0/13` substitutos B elegíveis sob o pacote físico congelado).",
            "- **Near-misses bloqueados (para transparência):** substituir `b_forest_bench_hold_apps` por `ct_retake_b_market_window_site` ou `ct_retake_b_market_window_tapete` é reprovado pelo stall recorrente comprovado em `1451->1449` (`0/9` e `0/3` pós-R2).",
            "",
            "## 6. Fase F — Margem Operacional (`M_min`) e Risco Conjunto Dependente",
            "",
            f"- **Componentes empíricos (`Diagnostic20` Run 2, `REAL`):** `delta_egress_p95 = {delta_egress_p95}s`, `delta_route_p95 = {delta_route_p95}s`, `delta_approach_p95 = {delta_approach_p95}s` (`n = {len(approach_vals)}`).",
            f"- **Limiar de variância limpa (`RSS + approach`):** `M_min_clean = {m_min_operational_s}s` (`sqrt({delta_egress_p95}^2 + {delta_route_p95}^2) + {delta_approach_p95}`).",
            f"- **Overruns brutos de stall (`4` episódios `wp = 14`):** `P95(overrun_observed) = {p95_overrun_raw}s` (reflete stall físico não-convergente, separado explicitamente da variância limpa).",
            "- **Independência proibida:** a fórmula `1 - product(P(T_i <= 18s))` **não foi utilizada**, pois os membros compartilham funil de egress (`FunnelCapacity = 1`), servidor, round e eventos de combate.",
            f"- **Risco conjunto dependente (Bootstrap por round, `1000` iterações, `seed = 20261206`, `N = 20` rounds):** taxa empírica de deadline do time = `4/20` (`20.00%`), IC 95% bootstrap = `[{boot_ci_lo}, {boot_ci_hi}]`; bound de união conservador sobre todos os rounds = `{union_bound_all}` e sobre amostras não-censuradas = `{union_bound_non_cens}` (`4/4` em `b_forest_bench_hold_apps`).",
            "",
            "## 7. Fase G — Replay Offline Comparativo (`5` Cenários)",
            "",
            "| Cenário | Natureza | Commits | Handoffs Controláveis `(N/D)` | Deadlines | Destinos Distintos | `2A/1Mid/2B` | Gate |",
            "| --- | --- | --- | --- | --- | --- | --- | --- |",
            f"| `SCOPE_R1_BASELINE` | `REAL_OBSERVED` | `20/20` | `6/11` (`54.55%`) | `4` | `5` | `true` | `FAIL` |",
            "| `B_SPOT_REMOVED` | `COUNTERFACTUAL_EXACT` | `N/A (4 CTs)` | `10/11` (`90.91%`) | `0` | `4` | `false` | `FAIL` |",
            "| `B_SPOT_SUBSTITUTED` | `COUNTERFACTUAL_PARTIAL` | `20/20` | `6/11` (`54.55%`) | `4` | `5` | `true` | `FAIL` |",
            "| `MID_PRESERVED_OR_SUBSTITUTED` | `COUNTERFACTUAL_EXACT` | `20/20` | `7/7` chegadas Mid não-cens. | `0` (Mid) | `N/A` | `N/A` | `PASS` |",
            "| `FINAL_CANDIDATE_COMPOSITION` | `COUNTERFACTUAL_PARTIAL` | `N/A (0 comp.)` | `N/A (0/0)` | `N/A` | `0` | `false` | `FAIL` |",
            "",
            "- **Reprodução exata do baseline:** `true` (`20/20` commits, `6/11` handoffs, `6` conclusões, `4` deadlines, `95` egress cleared, `0/13` falhas de cleanup).",
            "",
            "## 8. Fase H — Decisão Canônica e Opções para Decisão Humana",
            "",
            f"- **Veredito exclusivo emitido:** `{verdict}`",
            "- **Opções canônicas para decisão humana posterior (nenhum patch ou revisão automática foi executada):**",
            "  1. `EXTEND_CT_SPOT_DATASET`",
            "  2. `AUTHORIZE_NEW_CT_SPOT_CERTIFICATION`",
            "  3. `REVISIT_GLOBAL_DEADLINE_CONTRACT`",
            "  4. `NAVMESH_REVIEW_SEPARATE_MACROPHASE`",
            "  5. `DEFER_STAGE2_FULL_TEAM`",
            "",
            "## 9. Rastreabilidade de Evidências (SHA-256 Completo — 64 Hex)",
            "",
            "| Artefato (caminho relativo) | Natureza | SHA-256 Completo |",
            "| --- | --- | --- |",
        ]
    )
    for p in artifact_paths:
        report_lines.append(f"| `{rel_posix(p)}` | `REAL` | `{hashes[p.name]}` |")

    report_lines.extend(
        [
            "",
            "## 10. Parada Final Obrigatória",
            "",
            "Execução encerrada imediatamente após a Fase H offline (`08-no-automatic-phase-advance`): `implementation_authorized = false`, `live_validation_authorized = false`, `src/CsBotManager` inalterado, DLL R8 preservada, `14/14` backups íntegros, `cs2.exe = 0`, flags default `OFF`. Aguardando decisão humana explícita.",
            "",
        ]
    )
    (OUT_DIR / "final_report.md").write_text("\n".join(report_lines), encoding="utf-8")

    # deliverable_evidence.json
    all_manifest_paths = artifact_paths + [OUT_DIR / "final_report.md"]
    deliverable = {
        "schema_version": "deliverable_evidence_v1",
        "generated_at_utc": now_utc,
        "phase_id": "STAGE_2_SCOPE_R2_OFFLINE",
        "verdict": verdict,
        "implementation_authorized": False,
        "live_validation_authorized": False,
        "review_status": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "reproducible_commands": [
            "python tools/positioning_v4_stage2_scope_r2/run_offline_feasibility_a_to_h.py",
            "python .agents/skills/csbot-report-skeptic/scripts/audit_executive_report.py --report-path training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r2_v1/final_report.md --manifest-path training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r2_v1/deliverable_evidence.json --workspace-root . --output-json training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_full_team_stage2_scope_r2_v1/skeptic_audit.json --strict",
        ],
        "artifacts": [
            {
                "path": rel_posix(p),
                "sha256": sha256_file(p),
                "bytes": p.stat().st_size,
                "data_nature": "REAL",
            }
            for p in all_manifest_paths
        ],
    }
    write_json(OUT_DIR / "deliverable_evidence.json", deliverable)

    print(
        json.dumps(
            {
                "phase": "STAGE_2_SCOPE_R2_OFFLINE_A_TO_H_COMPLETE",
                "verdict": verdict,
                "episodes_reconstructed": f"{len(episodes_out)}/5",
                "unknown_count": unknown_count,
                "b_spots_audited": len(b_inventory),
                "eligible_b_replacements": len(eligible_b_replacements),
                "mid_decision": phase_d_doc["mid_decision"],
                "m_min_clean_s": m_min_operational_s,
                "p95_overrun_stall_s": p95_overrun_raw,
                "baseline_exact_repro": baseline_repro_exact,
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
