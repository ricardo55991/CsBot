"""Reconstruct the 24F sessions from sealed inputs. All distances use game units."""
import hashlib
import json
import math
from collections import Counter
from pathlib import Path

out = Path(__file__).parent
raw = out.parent / "24f_runtime_resume/raw"
profile = Path("src/CsBotManager/MapProfiles")
missing = "FIELD_NOT_RECORDED"


def load(p):
    return json.loads(p.read_text(encoding="utf-8-sig"))


def lines(name):
    with (raw/name).open(encoding="utf-8-sig") as f:
        for line in f:
            yield json.loads(line)


def save(name, data):
    (out/name).write_text(json.dumps(data,indent=2,allow_nan=False),encoding="utf-8")


def distance_to_segment(pt, a, b):
    edge = [y-x for x,y in zip(a,b)]
    t = max(0,min(1,sum((x-y)*v for x,y,v in zip(pt,a,edge))/sum(v*v for v in edge)))
    return math.dist(pt,[x+t*v for x,v in zip(a,edge)])


grants = {r["runtime_round_instance_id"]:r for r in lines("positioning_v3_tr_single_authority.jsonl") if r["event_type"]=="TR_AUTHORITY_GRANT_COMMITTED" and r["runtime_round_instance_id"] in (5,35,39)}
areas = {r["area_id"]:r for r in load(profile/"de_mirage_nav_graph.json")["areas"]}
edge = [p for p in areas[743]["corners"] if p[1]==170]
ledge = [p for p in areas[724]["corners"] if p[1]==150.5]
frames = {}
for r in lines("canary_authority_ticks.jsonl"):
    if r["round_id"] in grants:
        frames[r["round_id"],r["bot_slot"],r["tick"]] = r
timeline = {}
progress = {}
recovery = {}
for n,g in grants.items():
    route = g["route_rebind"]["original_route"]
    wp = route["waypoints"][0]
    target = [wp[k] for k in "xyz"]
    slot,t0 = g["bot_slot"],g["grant_tick"]
    session = f"r{n}_T_s{slot}_{t0}"
    rows = [r for r in lines("opening_canary_telemetry.jsonl") if r["session_id"]==session]
    result = []
    for r in rows:
        tick = t0+round(64*r["elapsed_seconds"])
        f = frames.get((n,slot,tick),{})
        pos = r["actual_position"]
        sub = f.get("subpath_goal_end_of_tick")
        prior = result[-1]["pawn_xyz"] if result else pos
        sample = dict(tick=tick,tick_basis="grant + round(elapsed_seconds * 64)",event=r["event_type"],pawn_xyz=pos,
                      waypoint=wp["name"],waypoint_xyz=target,waypoint_area=route["transitions"][0]["portal_area_id"],nav_area=r["nav_area"] or missing,
                      effective_target=f.get("goal_end_of_tick",missing),subgoal=sub or missing,
                      distance_to_waypoint=math.dist(pos,target),horizontal_delta=math.dist(pos[:2],target[:2]),vertical_delta=target[2]-pos[2],
                      distance_to_launch_edge=distance_to_segment(pos,*edge),distance_to_next_area_center=math.dist(pos,areas[724]["centroid"]),
                      distance_to_subgoal=math.dist(pos,sub) if sub else missing,
                      displacement=[a-b for a,b in zip(pos,prior)],velocity_xy=r["velocity_xy"],movement_command=r["movement_command"],
                      locomotion_state=f.get("native_state",r["native_state"]),controller=f.get("movement_source_applied",missing),
                      waypoint_index=r["waypoint_index"],transition=r["transition_type"] or missing,portal_crossed=r["portal_crossed"],
                      nav_distance_logged=r["nav_distance"],progress_delta=r["progress_units"],recovery_node=r["recovery_waypoint"] or missing,
                      dispatch=r["dispatch_reason"],recovery_strategy=r["recovery_strategy"],recovery_attempted=r["recovery_attempted"],
                      recovery_succeeded=r["recovery_succeeded"],execution_state=r["executor_state"],block_cause=r["block_cause"],
                      weapon=r["active_weapon"],contact=r["contact"],damage=r["damage"],hostile_utility=r["hostile_utility"])
        result.append(sample)
    ts=[r["tick"] for r in result]
    assert ts==list(range(t0,t0+len(rows))), (n,ts)
    alternate=[i for i,row in enumerate(result) if isinstance(row["effective_target"],list) and row["effective_target"]!=target and row["effective_target"]]
    diagnoses=[]
    for i in alternate:
        s=result[i]; after=result[i+1]; node=s["effective_target"]
        diagnoses.append(dict(tick=s["tick"],position=s["pawn_xyz"],node=node,nav_area_at_dispatch=s["nav_area"],distance=math.dist(s["pawn_xyz"],node),
                              next_distance=math.dist(after["pawn_xyz"],node),radius=rows[i]["waypoint_radius_used"],main_goal_restored=after["effective_target"]==target))
    recovery[n]=dict(observations=diagnoses,classification="RECOVERY_NODE_ALREADY_REACHED" if diagnoses and all(d["distance"]<=d["radius"] for d in diagnoses) else "EVIDENCE_INSUFFICIENT",
                     reason="physical distance within radius on dispatch; main goal observed next tick",internal_transition=missing,alternate_certified_node=missing)
    timeline[n]=dict(round=n,grant=g["transaction_id"],slot=slot,route=route,authority_occupancy_at_commit={k:v for k,v in g.items() if k.startswith("occupancy_")},initial_role=rows[1]["role"],
                     scheduled_ms=rows[1]["planned_stagger_ms"],tick_count=len(result),rows=result)
    tail=result[-32:]
    progress[n]=dict(window=[tail[0]["tick"],tail[-1]["tick"]],path_length=sum(math.dist(a["pawn_xyz"],b["pawn_xyz"]) for a,b in zip(tail,tail[1:])),
                     net_displacement=math.dist(tail[0]["pawn_xyz"],tail[-1]["pawn_xyz"]),waypoint_gain=tail[0]["distance_to_waypoint"]-tail[-1]["distance_to_waypoint"],
                     next_centroid_gain=tail[0]["distance_to_next_area_center"]-tail[-1]["distance_to_next_area_center"],launch_edge_gain=tail[0]["distance_to_launch_edge"]-tail[-1]["distance_to_launch_edge"],
                     nav_areas=dict(Counter(str(r["nav_area"]) for r in tail)),waypoint_indices=sorted(set(r["waypoint_index"] for r in result)),
                     crossed=any(r["portal_crossed"] for r in result),terminal_position=result[-1]["pawn_xyz"],terminal_subgoal=result[-2]["subgoal"])
save("a_ramp_step_down_timelines.json",dict(data_nature="REAL",derived_fields="tick, distances, XYZ displacement are INFERRED from recorded samples",field_status_all_ticks={k:missing for k in
     ("velocity_xyz","raw_forward_side_up_input","view_heading","historical_projection_xyz","grounded","trace_hull_result","best_dist_to_current_waypoint","ticks_without_net_progress","internal_recovery_state_before_after","physical_step_down_start_end")},rounds=timeline))
save("a_ramp_progress_measurement_audit.json",dict(data_nature="INFERRED",window_definition="last 32 observations including terminal",rounds=progress))
save("a_ramp_recovery_audit.json",dict(data_nature="INFERRED",rounds=recovery))
save("a_ramp_geometry_audit.json",dict(data_nature="INFERRED",areas=[areas[a] for a in (743,724,1154)],entry=next(iter(grants.values()))["route_rebind"]["original_route"]["entry"],
     launch_edge=edge,landing_edge=ledge,horizontal_separation_y=19.5,vertical_gain_on_overlapping_x=[50,52],wall_trace=missing,hull_clearance=missing,
     classification="TELEMETRY_INSUFFICIENT",finding="Directed adjacency with separated polygon edges; STEP_DOWN metadata describes the distant waypoint in 1154."))
