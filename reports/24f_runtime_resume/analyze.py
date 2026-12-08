"""Streaming analysis of the sealed authority stream. Run from repository root."""
import hashlib
import json
from collections import Counter, defaultdict
from pathlib import Path

out = Path(__file__).resolve().parent
base = Path("training_runs/positioning_v2_real_temporal/positioning_v3_candidate")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def ratio(n, d):
    return {"n": n, "d": d, "value": n / d if d else "N/A"}


def analyze(path):
    events = Counter()
    rebind = Counter()
    reasons = Counter()
    attempts = Counter()
    opportunities = set()
    scopes = set()
    rounds = set()
    runs = set()
    txs = defaultdict(list)
    overlaps = Counter()
    residues = Counter()
    unsafe = []
    for line in path.open(encoding="utf-8-sig"):
        row = json.loads(line)
        event = row["event_type"]
        events[event] += 1
        round_id = row["runtime_round_instance_id"]
        rounds.add(round_id)
        runs.add(row["run_id"])
        overlaps[str(row.get("overlapping_movement_owners"))] += 1
        if event in ("TR_AUTHORITY_RELEASED","TR_AUTHORITY_HANDOFF_ROLLED_BACK","TR_DESTINATION_REACHED","TR_AUTHORITY_FALLBACK"):
            residues[str(row.get("residue_count"))] += 1
        if event == "TR_AUTHORITY_GRANT_COMMITTED":
            required = ("canonical_eligible","team_distribution_approved","route_certified","entry_certified","route_parity")
            bad = [k for k in required if row.get(k) is not True]
            bad += [k for k in ("wrong_side","wrong_sector","plant_intent","is_candidate_carrier") if row.get(k) is not False]
            if row.get("bot_slot") in (row.get("c4_carrier_slot"),row.get("objective_authority_owner_slot")):
                bad.append("carrier_or_objective_owner")
            if row.get("team") != "TR":
                bad.append("team")
            if bad:
                unsafe.append([row["transaction_id"],bad])
        if row.get("transaction_id"):
            txs[row["transaction_id"]].append(row)
        if event == "TR_AUTHORITY_REJECTED":
            reasons[row.get("fallback_reason") or "UNKNOWN"] += 1
        route = row.get("route_rebind")
        if route and event in ("TR_AUTHORITY_REJECTED", "TR_AUTHORITY_GRANT_COMMITTED"):
            key = (row["run_id"], round_id, row["grant_tick"], row["bot_slot"], row["neural_spot"], route["original_route"]["route_hash"])
            if key not in opportunities:
                opportunities.add(key)
                rebind[route["decision"]] += 1
                if route.get("ahead_in_corridor") or (route.get("backtrack_delta") or 0) >= 96:
                    scopes.add((round_id, row["bot_slot"], row["neural_spot"]))
                    attempts.update(route.get("attempts", []))
    grants = []
    anomalies = []
    for tx, rows in txs.items():
        grouped = defaultdict(list)
        for row in rows:
            grouped[row["event_type"]].append(row)
        commits = grouped["TR_AUTHORITY_GRANT_COMMITTED"]
        releases = grouped["TR_AUTHORITY_RELEASED"]
        reserve = grouped["TR_SPOT_RESERVATION_CREATED"]
        arrivals = grouped["TR_DESTINATION_REACHED"]
        failures = grouped["TR_AUTHORITY_FALLBACK"]
        if not commits:
            if reserve and not grouped["TR_AUTHORITY_HANDOFF_ROLLED_BACK"]:
                anomalies.append([tx, "reservation without commit or rollback"])
            continue
        g = commits[0]
        if [len(commits),len(reserve),len(releases),len(arrivals)+len(failures)] != [1,1,1,1]:
            anomalies.append([tx, "event cardinality"])
        if any(not g.get(k) or any(r.get(k) != g[k] for r in releases + reserve) for k in ("reservation_id","lease_id")):
            anomalies.append([tx, "identity"])
        end = (arrivals or failures or [{}])[0]
        fields = ("fallback_reason","utility_restored","readiness","arrival_status","dwell_completed","dwell_duration_seconds","physical_distance_to_target","speed_at_target","official_detour","detour_ratio","traveled_at_arrival","movement_during_dwell","total_physical_movement","dwell_reset_count","residue_count","elapsed_authority_ms","remaining_nav_distance","initial_nav_distance","fallback_trigger_field")
        grants.append(dict(round=g["runtime_round_instance_id"], tx=tx, spot=g["neural_spot"], route=g["route_id"], bot_slot=g["bot_slot"], lease=g.get("lease_id"), grant_tick=g["grant_tick"], release_tick=end.get("release_tick"), reached=bool(arrivals), fallback=bool(failures), **{k:end.get(k) for k in fields}))
    arrivals = [g for g in grants if g["reached"]]
    fallbacks = [g for g in grants if g["fallback"]]
    detours = [g["official_detour"] for g in arrivals if isinstance(g["official_detour"], (int,float))]
    by_route = {}
    for route in sorted({g["route"] for g in grants}):
        group = [g for g in grants if g["route"] == route]
        by_route[route] = ratio(sum(g["reached"] for g in group),len(group))
    by_spot = {}
    for spot in sorted({g["spot"] for g in grants} | {"tr_b_apps_house_staging"}):
        group = [g for g in grants if g["spot"] == spot]
        by_spot[spot] = ratio(sum(g["reached"] for g in group), len(group))
    by_session = {f"r{g['round']}_T_s{g['bot_slot']}_{g['grant_tick']}": g for g in grants}
    for line in (path.parent/"opening_canary_telemetry.jsonl").open(encoding="utf-8-sig"):
        row = json.loads(line)
        grant = by_session.get(row.get("session_id"))
        if grant and row.get("event_type") in ("ABORTED","COMPLETED","INTERRUPTED","FALLBACK","WAYPOINT_REACHED"):
            grant["last_executor_event"] = {k:row.get(k) for k in ("event_type","executor_state","completion_reason","current_waypoint","waypoint_index","nav_area","actual_position","block_cause","blocker_slot","progress_units","recovery_attempted","recovery_succeeded","dispatch_reason","transition_type","path_remaining")}
    return dict(data_nature="REAL",sha256=digest(path),runs=sorted(runs),rounds=sorted(rounds),events=events,grants=grants,
                destination=ratio(len(arrivals),len(grants)),by_route=by_route,by_spot=by_spot,
                dwell=ratio(sum(g["dwell_completed"] is True and g["dwell_duration_seconds"]>=2.5 and g["physical_distance_to_target"]<=135 and g["speed_at_target"]<=150 for g in arrivals),len(arrivals)),
                readiness=ratio(sum(g["readiness"]=="READY_ON_SPOT" for g in arrivals),len(arrivals)),
                on_time=ratio(sum(g["arrival_status"]=="ON_TIME" for g in arrivals),len(arrivals)),
                restoration=ratio(sum(g["utility_restored"] is True for g in fallbacks),len(fallbacks)),
                official_detour=ratio(sum(detours),len(detours)),overlap_values=overlaps,terminal_residues=residues,unsafe_or_unverified=unsafe,transaction_anomalies=anomalies,
                rebind_decisions=rebind,distinct_backtrack_round_slot_spot=len(scopes),rebind_attempt_reasons=attempts,
                rejection_reasons=reasons,fallback_reasons=Counter(g["fallback_reason"] for g in fallbacks))


if __name__ == "__main__":
    for label, folder in [("24E",base/"tr_last_mile_execution_resolution_v1/raw_confirm_canary30"),("24F",out/"raw")]:
        result = analyze(folder/"positioning_v3_tr_single_authority.jsonl")
        (out/f"metrics_{label}.json").write_text(json.dumps(result,indent=2),encoding="utf-8")
