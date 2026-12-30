import glob
import json
import os
import re
from collections import Counter, defaultdict
from datetime import datetime, timezone

BASE_DIR = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "wave2_performance_equivalence")
MATCH_DIR = os.path.join(BASE_DIR, "match_mr12")
WAVE1_AUDIT = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "wave1_authority_integrity", "wave1_match_audit.json")
OUT_PATH = os.path.join(BASE_DIR, "wave2_match_audit.json")
LIVE_TR_TRACE = r"E:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\logs\positioning_v4_tick_trace.jsonl"


def latest_by_prefix(folder):
    res = {}
    for p in sorted(glob.glob(os.path.join(folder, "*.json"))):
        pref = re.sub(r"_\d{8}_\d{6}\.json$", ".json", os.path.basename(p))
        res[pref] = p
    return res


def load_json(path):
    if not path or not os.path.isfile(path):
        return None
    with open(path, "r", encoding="utf-8", errors="replace") as f:
        return json.load(f)


def check_jsonl(path):
    if not path or not os.path.isfile(path):
        return {"exists": False, "path": path, "size_bytes": 0, "lines": 0, "invalid_json_lines": 0}
    lines = 0
    bad = 0
    with open(path, "r", encoding="utf-8", errors="replace") as f:
        for line in f:
            s = line.strip()
            if not s:
                continue
            lines += 1
            try:
                json.loads(s)
            except Exception:
                bad += 1
    return {
        "exists": True,
        "size_bytes": os.path.getsize(path),
        "lines": lines,
        "invalid_json_lines": bad,
    }


def main():
    files = latest_by_prefix(MATCH_DIR)
    manifest = load_json(files.get("artifacts_manifest.json")) or {}
    v4_auth = load_json(files.get("positioning_v4_authority_audit.json")) or {}
    v4_ct_sum = load_json(files.get("positioning_v4_ct_full_team_summary.json")) or {}
    v4_tr_sum = load_json(files.get("positioning_v4_full_route_summary.json")) or {}
    util_task = load_json(files.get("utility_task_audit.json")) or {}
    util_throw = load_json(files.get("utility_throw_audit.json")) or {}
    flash_ctx = load_json(files.get("flash_safety_contextual_audit.json")) or {}
    ct_audio = load_json(files.get("ct_audio_defense_audit.json")) or {}
    duel = load_json(files.get("duel_telemetry.json")) or {}
    mlmove = load_json(files.get("mlmove_audit_on.json")) or {}
    mlmove_lat = load_json(files.get("mlmove_latency_audit.json")) or {}
    tick_lat = load_json(files.get("server_tick_latency_audit.json")) or {}
    comp_lat = load_json(files.get("csbot_component_latency_audit.json")) or {}
    econ = load_json(files.get("economy_audit.json")) or {}
    wave1 = load_json(WAVE1_AUDIT) or {}

    # Check TR tick trace JSONL (copied to MATCH_DIR or live server)
    local_trace = os.path.join(MATCH_DIR, "positioning_v4_tick_trace.jsonl")
    trace_path = local_trace if os.path.isfile(local_trace) else LIVE_TR_TRACE
    tr_trace_integrity = check_jsonl(trace_path)

    # Parse debug_match for TAC-05 decision_ids, cheese plays, pivots, exceptions
    mds = sorted(glob.glob(os.path.join(MATCH_DIR, "debug_match_*.md")))
    md_path = mds[-1] if mds else None
    round_rows = []
    ct_ids = []
    tr_ids = []
    dup_consecutive_ct = []
    dup_consecutive_tr = []
    cheese_rounds = []
    pivot_lines = []
    exc_md = 0
    has_end_marker = False
    if md_path and os.path.isfile(md_path):
        txt = open(md_path, "r", encoding="utf-8", errors="replace").read()
        has_end_marker = "[FIM_PARTIDA]" in txt
        exc_md = len(re.findall(r"\b(NullReferenceException|Unhandled exception|AccessViolation|FATAL)\b", txt))
        pivot_lines = [l.strip()[:180] for l in txt.splitlines() if "FirstKillMidRoundExploit" in l or "Exploit 5v4" in l]
        blocks = re.split(r"(?=## 🎮 Round \d+)", txt)
        prev_ct = None
        prev_tr = None
        for blk in blocks:
            m = re.match(r"## 🎮 Round (\d+) \[Placar: CT (\d+) x (\d+) TR\]", blk)
            if not m:
                continue
            rnum = int(m.group(1))
            ct_m = re.search(r"#### 🤖 Auditoria IGL CT\s*- \*\*decision_id:\*\* `([^`]+)`", blk)
            tr_m = re.search(r"#### 🤖 Auditoria IGL TR\s*- \*\*decision_id:\*\* `([^`]+)`", blk)
            fim_m = re.search(r"\[FIM_ROUND\][^\r\n]*Vencedor:\s*([^|]+)\|\s*Motivo:\s*`([^`]+)`[^\r\n]*Placar:\s*CT\s*(\d+)\s*[xX-]\s*(\d+)\s*TR", blk)
            ct_id = ct_m.group(1) if ct_m else None
            tr_id = tr_m.group(1) if tr_m else None
            if ct_id:
                ct_ids.append(ct_id)
                if prev_ct == ct_id:
                    dup_consecutive_ct.append((rnum - 1, rnum, ct_id))
                prev_ct = ct_id
            if tr_id:
                tr_ids.append(tr_id)
                if prev_tr == tr_id:
                    dup_consecutive_tr.append((rnum - 1, rnum, tr_id))
                prev_tr = tr_id
            if "Tier3_Cheese" in blk or "CHEESE" in blk:
                cheese_rounds.append({"round": rnum, "ct_id": ct_id, "tr_id": tr_id})
            round_rows.append({
                "round": rnum,
                "ct_decision_id": ct_id,
                "tr_decision_id": tr_id,
                "winner": fim_m.group(1).strip() if fim_m else None,
                "reason": fim_m.group(2).strip() if fim_m else None,
            })

    stdout_path = os.path.join(MATCH_DIR, "cs2_live_match_stdout.log")
    exc_out = 0
    cheese_stdout = []
    if os.path.isfile(stdout_path):
        stxt = open(stdout_path, "r", encoding="utf-8", errors="replace").read()
        exc_out = len(re.findall(r"\b(NullReferenceException|Unhandled exception|AccessViolation|FATAL)\b", stxt))
        cheese_stdout = [l.strip()[:180] for l in stxt.splitlines() if "JOGADA CHEESE" in l]

    # CT tracks by role
    tracks = v4_auth.get("bot_tracks") or []
    ct_tracks = [t for t in tracks if str(t.get("Team", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]
    by_role = defaultdict(lambda: {"count": 0, "followed_or_held": 0, "dists": []})
    for t in ct_tracks:
        role = str(t.get("Role") or "UNKNOWN")
        by_role[role]["count"] += 1
        term = str(t.get("TerminalStage") or t.get("terminal_stage") or "")
        mdist = t.get("min_dist_dest_2d")
        if mdist is not None:
            by_role[role]["dists"].append(float(mdist))
        arrived = bool(t.get("Arrived") or t.get("arrived") or (mdist is not None and float(mdist) <= 95.0))
        if (term == "Held" and arrived) or (arrived and (t.get("OrdersConsumedCount") or 0) > 0):
            by_role[role]["followed_or_held"] += 1

    ct_role_summary = {}
    for role, st in sorted(by_role.items()):
        dists = sorted(st["dists"])
        p50 = dists[len(dists) // 2] if dists else None
        ct_role_summary[role] = {
            "count": st["count"],
            "followed_or_held": st["followed_or_held"],
            "ratio": round(st["followed_or_held"] / st["count"], 4) if st["count"] else None,
            "p50_min_dist_2d": round(p50, 1) if p50 is not None else None,
        }

    # TR/CT utility summary
    tasks = util_task.get("tasks") or []
    tr_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("T", "TR", "TERRORIST", "2")]
    ct_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]

    by_reason = dict(Counter(r["reason"] for r in round_rows if r["reason"]))
    by_winner = dict(Counter(r["winner"] for r in round_rows if r["winner"]))

    # Extract key component stats
    comps = {c["Name"]: c for c in (comp_lat.get("components") or []) if "Name" in c}
    comp_summary = {}
    for k in [
        "OnTick_Total",
        "PositioningV4_TR",
        "PositioningV4_CT",
        "BotLocomotionDriver_Total",
        "BotLocomotionDriver_NavAndObjectives",
        "MovementArbitrator_ResolveAndApply",
        "MicroMoveEngine_OnTick",
        "RadarTelemetryService",
        "OpeningRouteAndShadow",
    ]:
        c = comps.get(k) or {}
        if c:
            comp_summary[k] = {
                "mean_ms": c.get("MeanMs"),
                "p50_ms": c.get("P50Ms"),
                "p95_ms": c.get("P95Ms"),
                "p99_ms": c.get("P99Ms"),
                "max_ms": c.get("MaxMs"),
            }

    audit = {
        "schema": "csbot.wave2_performance_equivalence.match_audit.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "build_dll_sha256": tick_lat.get("build_dll_sha256"),
        "match_overview": {
            "official_rounds": manifest.get("official_rounds_observed"),
            "final_score": manifest.get("final_score"),
            "has_match_end_marker": has_end_marker,
            "debug_match_file": os.path.basename(md_path) if md_path else None,
            "by_winner": by_winner,
            "by_reason": by_reason,
            "exceptions_in_debug_md": exc_md,
            "exceptions_in_stdout": exc_out,
        },
        "auth_and_v4_equivalence": {
            "ct_plans_committed": v4_ct_sum.get("plans_committed"),
            "ct_plans_completed": v4_ct_sum.get("plans_completed"),
            "ct_plans_cancelled": v4_ct_sum.get("plans_cancelled"),
            "ct_cancellations_by_reason": v4_ct_sum.get("cancellations_by_reason"),
            "ct_concurrent_authority_ticks": v4_ct_sum.get("concurrent_authority_ticks"),
            "ct_dual_owner_ticks_total": v4_ct_sum.get("dual_owner_ticks_total"),
            "ct_ownership_gap_ticks_total": v4_ct_sum.get("ownership_gap_ticks_total"),
            "ct_active_leases_remaining": v4_ct_sum.get("active_leases_remaining"),
            "ct_active_weapon_owners_remaining": v4_ct_sum.get("active_weapon_owners_remaining"),
            "ct_active_safetime_owners_remaining": v4_ct_sum.get("active_safetime_owners_remaining"),
            "ct_cleanup_failures": v4_ct_sum.get("cleanup_failures"),
            "tr_plans_committed": v4_tr_sum.get("plans_committed"),
            "tr_plans_completed": v4_tr_sum.get("plans_completed"),
            "tr_plans_cancelled": v4_tr_sum.get("plans_cancelled"),
            "tr_cancellations_by_reason": v4_tr_sum.get("cancellations_by_reason"),
            "tr_concurrent_authority_ticks": v4_tr_sum.get("concurrent_authority_ticks"),
            "tr_suppressed_weapon_writes": v4_tr_sum.get("suppressed_weapon_writes_count"),
            "tr_unrecovered_stuck": v4_tr_sum.get("unrecovered_stuck_count"),
            "tr_tick_trace_records_written": v4_tr_sum.get("tick_trace_records_written"),
            "tr_trace_overflow_count": v4_tr_sum.get("trace_overflow_count"),
            "tr_trace_write_errors": v4_tr_sum.get("trace_write_errors"),
            "tr_trace_integrity": tr_trace_integrity,
            "ct_by_role": ct_role_summary,
        },
        "tac05_decision_ids": {
            "rounds_parsed": len(round_rows),
            "unique_ct_decision_ids": len(set(ct_ids)),
            "total_ct_decision_ids": len(ct_ids),
            "unique_tr_decision_ids": len(set(tr_ids)),
            "total_tr_decision_ids": len(tr_ids),
            "dup_consecutive_ct": dup_consecutive_ct,
            "dup_consecutive_tr": dup_consecutive_tr,
            "cheese_rounds_in_md": cheese_rounds,
            "cheese_in_stdout": cheese_stdout,
        },
        "map01_pivots": {
            "pivot_lines_in_md": pivot_lines,
        },
        "utility_and_physics": {
            "total_requested": util_throw.get("total_requested"),
            "total_confirmed_thrown": util_throw.get("total_confirmed_by_event_grenade_thrown"),
            "stuck_replay_detected_count": util_throw.get("stuck_replay_detected_count"),
            "physical_inconsistency_count": util_throw.get("physical_inconsistency_count"),
            "max_origin_drift_units": util_throw.get("max_origin_drift_units"),
            "tr_tasks": len(tr_tasks),
            "tr_thrown": sum(1 for t in tr_tasks if t.get("GrenadeThrownConfirmed")),
            "tr_det": sum(1 for t in tr_tasks if t.get("DetonationConfirmed")),
            "tr_eff": sum(1 for t in tr_tasks if t.get("TacticalEffectVerified")),
            "tr_allies_blinded": sum(1 for t in tr_tasks if (t.get("AlliesBlindedCount") or 0) > 0),
            "ct_tasks": len(ct_tasks),
            "ct_thrown": sum(1 for t in ct_tasks if t.get("GrenadeThrownConfirmed")),
            "ct_allies_blinded": sum(1 for t in ct_tasks if (t.get("AlliesBlindedCount") or 0) > 0),
            "flash_false_negatives": (flash_ctx.get("flash_safety_policy") or {}).get("false_negatives_total"),
        },
        "mlmove_and_latency": {
            "effective_tickrate_hz": tick_lat.get("effective_tickrate_hz"),
            "total_ticks_measured": tick_lat.get("total_ticks_measured"),
            "active_bots_avg": tick_lat.get("active_bots_avg"),
            "tick_wall_delta_ms": tick_lat.get("tick_wall_delta_ms"),
            "overruns": tick_lat.get("overruns"),
            "gc_and_memory": tick_lat.get("gc_and_memory"),
            "cpu": tick_lat.get("process_cpu_vs_wall"),
            "mlmove_total_inferences": mlmove.get("total_onnx_inferences"),
            "mlmove_nan_in": mlmove.get("input_nan_or_inf_count"),
            "mlmove_nan_out": mlmove.get("output_nan_or_inf_count"),
            "mlmove_latency_ms": mlmove_lat.get("latency_ms"),
            "components": comp_summary,
        },
        "duel_and_audio": {
            "finished_duels": duel.get("finished_duels"),
            "win_rate": duel.get("win_rate"),
            "headshot_kill_ratio": (duel.get("headshot_and_aim_forensics") or {}).get("headshot_kill_ratio"),
            "signed_pitch_err_mean": (duel.get("headshot_and_aim_forensics") or {}).get("signed_pitch_error_vs_head_deg_mean"),
            "hidden_enemy_coords_exposed": ct_audio.get("hidden_enemy_coordinates_exposed"),
            "economy_rounds_recorded": econ.get("rounds_recorded"),
        },
        "wave1_reference": {
            "official_rounds": (wave1.get("match_overview") or {}).get("official_rounds"),
            "final_score": (wave1.get("match_overview") or {}).get("final_score"),
            "tick_wall_delta_ms": (wave1.get("mlmove_and_latency") or {}).get("tick_wall_delta_ms"),
            "overruns": (wave1.get("mlmove_and_latency") or {}).get("overruns"),
            "gc_and_memory": (wave1.get("mlmove_and_latency") or {}).get("gc_and_memory"),
            "mlmove_latency_ms": (wave1.get("mlmove_and_latency") or {}).get("mlmove_latency_ms"),
        },
    }

    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(audit, f, indent=2, ensure_ascii=False)

    print(
        f"WAVE2_AUDIT_OK|rounds={audit['match_overview']['official_rounds']}|score={audit['match_overview']['final_score']}"
        f"|exc={exc_md}/{exc_out}|ct_dual={audit['auth_and_v4_equivalence']['ct_dual_owner_ticks_total']}"
        f"|ct_conc={audit['auth_and_v4_equivalence']['ct_concurrent_authority_ticks']}"
        f"|tac05_dup={len(dup_consecutive_ct)}/{len(dup_consecutive_tr)}|cheese={len(cheese_rounds)}"
        f"|stuck_rep={audit['utility_and_physics']['stuck_replay_detected_count']}"
        f"|phys_inc={audit['utility_and_physics']['physical_inconsistency_count']}"
        f"|allies_blind={audit['utility_and_physics']['tr_allies_blinded']}/{audit['utility_and_physics']['ct_allies_blinded']}"
        f"|nan={audit['mlmove_and_latency']['mlmove_nan_in']}/{audit['mlmove_and_latency']['mlmove_nan_out']}"
        f"|tr_trace_lines={tr_trace_integrity['lines']}|tr_bad={tr_trace_integrity['invalid_json_lines']}"
        f"|tr_ovf={v4_tr_sum.get('trace_overflow_count')}|tr_err={v4_tr_sum.get('trace_write_errors')}"
    )
    print("OUT:", OUT_PATH)


if __name__ == "__main__":
    main()
