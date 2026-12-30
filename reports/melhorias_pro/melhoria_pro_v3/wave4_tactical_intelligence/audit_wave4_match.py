import glob
import json
import os
import re
from collections import Counter, defaultdict
from datetime import datetime, timezone

BASE_DIR = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "wave4_tactical_intelligence")
MATCH_DIR = os.path.join(BASE_DIR, "match_mr12")
WAVE3_AUDIT = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "wave3_performance_authority", "wave3_match_audit.json")
OUT_PATH = os.path.join(BASE_DIR, "wave4_match_audit.json")


def latest_by_prefix(folder):
    res = {}
    for p in sorted(glob.glob(os.path.join(folder, "*.json"))):
        pref = re.sub(r"_\d{8}_\d{6}\.json$", ".json", os.path.basename(p))
        res[pref] = p
    return res


def load_json(path):
    if not path or not os.path.isfile(path):
        return None
    with open(path, "r", encoding="utf-8-sig", errors="replace") as f:
        return json.load(f)


def check_jsonl(path):
    if not path or not os.path.isfile(path):
        return {"exists": False, "size_bytes": 0, "lines": 0, "invalid_json_lines": 0}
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
    return {"exists": True, "size_bytes": os.path.getsize(path), "lines": lines, "invalid_json_lines": bad}


def pct(vals, p):
    if not vals:
        return None
    s = sorted(vals)
    idx = min(len(s) - 1, int(round((p / 100.0) * (len(s) - 1))))
    return round(s[idx], 3)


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
    tick_lat = load_json(files.get("server_tick_latency_audit.json")) or {}
    comp_lat = load_json(files.get("csbot_component_latency_audit.json")) or {}
    econ = load_json(files.get("economy_audit.json")) or {}
    w3 = load_json(WAVE3_AUDIT) or {}

    trace_path = os.path.join(MATCH_DIR, "positioning_v4_tick_trace.jsonl")
    tr_trace_integrity = check_jsonl(trace_path)
    mov01_exhausted_traces = []
    if os.path.isfile(trace_path):
        with open(trace_path, "r", encoding="utf-8", errors="replace") as f:
            for line in f:
                if "RECOVERY_EXHAUSTED" in line or "CANCEL_FAIL_CLOSED" in line:
                    try:
                        obj = json.loads(line)
                        mov01_exhausted_traces.append({
                            "round_id": obj.get("round_id"),
                            "plan_id": obj.get("plan_id"),
                            "bot_slot": obj.get("bot_slot"),
                            "tick": obj.get("tick"),
                            "pos": obj.get("current_position"),
                            "nav": obj.get("current_nav_area"),
                            "portal": obj.get("current_portal"),
                            "stuck": obj.get("stuck_classification"),
                            "recovery_node": obj.get("recovery_node"),
                        })
                    except Exception:
                        pass

    mds = sorted(glob.glob(os.path.join(MATCH_DIR, "debug_match_*.md")), key=lambda p: os.path.getsize(p))
    md_path = mds[-1] if mds else None
    round_rows, ct_ids, tr_ids, dup_ct, dup_tr, cheese_rounds, auth_summaries = [], [], [], [], [], [], []
    exc_md = 0
    has_end_marker = False
    target_saved_details = []
    tr_funnel = Counter()
    if md_path and os.path.isfile(md_path):
        txt = open(md_path, "r", encoding="utf-8", errors="replace").read()
        has_end_marker = "[FIM_PARTIDA]" in txt
        exc_md = len(re.findall(r"\b(NullReferenceException|Unhandled exception|AccessViolation|FATAL)\b", txt))
        for m in re.finditer(r"AUTH_SUMMARY[^\r\n]*?(round=\d+[^\r\n`]*)", txt):
            kv = dict(re.findall(r"([a-z_]+)=(\d+)", m.group(1)))
            if kv:
                auth_summaries.append({k: int(v) for k, v in kv.items()})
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
            ct_tac_m = re.search(r"#### 🤖 Auditoria IGL CT[\s\S]*?- \*\*InitialTactic:\*\* `([^`]+)`", blk)
            tr_tac_m = re.search(r"#### 🤖 Auditoria IGL TR[\s\S]*?- \*\*InitialTactic:\*\* `([^`]+)`", blk)
            fim_m = re.search(r"\[FIM_ROUND\][^\r\n]*Vencedor:\s*([^|]+)\|\s*Motivo:\s*`([^`]+)`[^\r\n]*Placar:\s*CT\s*(\d+)\s*[xX-]\s*(\d+)\s*TR", blk)
            ct_id = ct_m.group(1) if ct_m else None
            tr_id = tr_m.group(1) if tr_m else None
            ct_tac = ct_tac_m.group(1) if ct_tac_m else None
            tr_tac = tr_tac_m.group(1) if tr_tac_m else None
            winner = fim_m.group(1).strip() if fim_m else None
            reason = fim_m.group(2).strip() if fim_m else None
            if ct_id:
                ct_ids.append(ct_id)
                if prev_ct == ct_id:
                    dup_ct.append((rnum - 1, rnum, ct_id))
                prev_ct = ct_id
            if tr_id:
                tr_ids.append(tr_id)
                if prev_tr == tr_id:
                    dup_tr.append((rnum - 1, rnum, tr_id))
                prev_tr = tr_id
            if "Tier3_Cheese" in blk or "CHEESE" in blk:
                cheese_rounds.append({"round": rnum, "ct_id": ct_id, "ct_tactic": ct_tac, "tr_id": tr_id})

            # TR funnel reconstruction per round
            tr_funnel["TACTIC_SELECTED"] += 1 if tr_tac else 0
            has_staging = "Staging" in blk or "STAGING" in blk
            has_util = ("Smoke lançada" in blk) or ("Molotov" in blk) or ("FLASH NO AR" in blk) or ("HE lançada" in blk)
            has_entry = "COBERTURA CONFIRMADA" in blk or "ENTRY_WINDOW" in blk or "Execute" in blk
            has_site_clear = "SITE CLEAR" in blk or "SiteClear" in blk
            has_in_zone = "InBombZone_AuthorizedToPlant" in blk or "ActivePlantHold" in blk
            has_plant = "BombPlanted" in blk or "bomba foi plantada" in blk.lower() or reason in ("TargetBombed", "BombDefused")
            if has_staging: tr_funnel["TEAM_STAGING"] += 1
            if has_util: tr_funnel["UTILITY_PREPARED"] += 1
            if has_entry: tr_funnel["ENTRY_WINDOW_OPEN"] += 1
            if has_site_clear: tr_funnel["SITE_CONTESTED_OR_CLEAR"] += 1
            if has_in_zone: tr_funnel["C4_CARRIER_ARRIVED_IN_ZONE"] += 1
            if "ActivePlantHold" in blk: tr_funnel["PLANT_ATTEMPT"] += 1
            if has_plant: tr_funnel["PLANT_CONFIRMED"] += 1
            if reason == "TargetBombed": tr_funnel["POST_PLANT_BOMBED"] += 1

            if reason == "TargetSaved":
                c4_lines = [l.strip() for l in blk.splitlines() if "C4Carrier" in l or "C4Recovery" in l]
                target_saved_details.append({
                    "round": rnum,
                    "tr_tactic": tr_tac,
                    "ct_tactic": ct_tac,
                    "has_in_zone": has_in_zone,
                    "has_active_plant_hold": "ActivePlantHold" in blk,
                    "c4_events_count": len(c4_lines),
                    "last_c4_event": c4_lines[-1][:180] if c4_lines else None,
                    "unstuck_events": len(re.findall(r"UNSTUCK - 2D RECOVERY", blk)),
                })

            round_rows.append({
                "round": rnum,
                "ct_decision_id": ct_id,
                "ct_tactic": ct_tac,
                "tr_decision_id": tr_id,
                "tr_tactic": tr_tac,
                "winner": winner,
                "reason": reason,
            })

    stdout_path = os.path.join(MATCH_DIR, "cs2_live_match_stdout.log")
    exc_out = 0
    v4_ct_deferred_logs = []
    v4_ct_committed_logs = []
    v4_ct_rotation_logs = []
    if os.path.isfile(stdout_path):
        stxt = open(stdout_path, "r", encoding="utf-8", errors="replace").read()
        exc_out = len(re.findall(r"\b(NullReferenceException|Unhandled exception|AccessViolation|FATAL)\b", stxt))
        v4_ct_deferred_logs = re.findall(r"\[V4_CT_DEFERRED_TO_IGL\][^\r\n]*", stxt)
        v4_ct_committed_logs = re.findall(r"\[V4_CT_PLAN_COMMITTED\][^\r\n]*", stxt)
        v4_ct_rotation_logs = re.findall(r"\[V4_CT_ROTATION_EXECUTED\][^\r\n]*", stxt)

    # Tracks & Section 13 arrival telemetry
    tracks = v4_auth.get("bot_tracks") or []
    ct_tracks = [t for t in tracks if str(t.get("Team", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]
    by_role = defaultdict(lambda: {"count": 0, "arrived": 0, "held": 0, "dists": [], "elapsed": [], "spawn_exit": [], "zero_dt": 0, "cancels": Counter(), "statuses": Counter()})
    for t in ct_tracks:
        role = str(t.get("Role") or "UNKNOWN")
        st = by_role[role]
        st["count"] += 1
        mdist = t.get("min_dist_dest_2d")
        if mdist is not None:
            st["dists"].append(float(mdist))
        arr = bool(t.get("arrived"))
        hld = bool(t.get("held"))
        if arr:
            st["arrived"] += 1
            ea = t.get("elapsed_arrival_s")
            if ea is not None:
                st["elapsed"].append(float(ea))
                if float(ea) <= 0.05:
                    st["zero_dt"] += 1
        if hld:
            st["held"] += 1
        se = t.get("spawn_exit_time_s")
        if se is not None:
            st["spawn_exit"].append(float(se))
        cr = t.get("cancel_reason") or ""
        if cr:
            st["cancels"][cr] += 1
        ast = t.get("arrival_status") or "MISSING"
        st["statuses"][ast] += 1

    ct_role_summary = {}
    for role, st in sorted(by_role.items()):
        ct_role_summary[role] = {
            "count": st["count"],
            "arrived": st["arrived"],
            "arrival_ratio": round(st["arrived"] / st["count"], 4) if st["count"] else None,
            "held": st["held"],
            "p50_min_dist_2d": pct(st["dists"], 50),
            "max_min_dist_2d": round(max(st["dists"]), 1) if st["dists"] else None,
            "p50_elapsed_arrival_s": pct(st["elapsed"], 50),
            "p95_elapsed_arrival_s": pct(st["elapsed"], 95),
            "p50_spawn_exit_time_s": pct(st["spawn_exit"], 50),
            "zero_dt_arrivals": st["zero_dt"],
            "cancels": dict(st["cancels"]),
            "arrival_statuses": dict(st["statuses"]),
        }

    # Utilities
    tasks = util_task.get("tasks") or []
    tr_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("T", "TR", "TERRORIST", "2")]
    ct_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]
    max_ally_blind = max(((t.get("MaxAllyBlindDuration") or 0.0) for t in tasks), default=0.0)
    flash_recs = flash_ctx.get("records") or []
    flash_warn_null = sum(1 for r in flash_recs if r.get("WarningSentAt") is None)
    flash_self_blind_ge_075 = sum(1 for r in flash_recs if (r.get("MaxAllyBlindDuration") or 0.0) >= 0.75)

    # Components
    comps = {c["Name"]: c for c in (comp_lat.get("components") or []) if "Name" in c}
    comp_summary = {}
    for k in [
        "OnTick_Total",
        "MovementArbitrator_ResolveAndApply",
        "BotLocomotionDriver_Total",
        "BotLocomotionDriver_NavAndObjectives",
        "PositioningV4_TR",
        "PositioningV4_CT",
        "MicroMoveEngine_OnTick",
        "RadarTelemetryService",
        "CombatAdapter",
        "UtilityTaskCoordinator_OnTick",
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

    sp = tick_lat.get("recent_spikes_over_24ms_or_gc2") or []
    plugin_spikes_gt20 = sum(1 for x in sp if (x.get("PluginOnTickMs") or 0) > 20.0)
    ticks = tick_lat.get("total_ticks_measured") or 1
    gc0 = (tick_lat.get("gc_and_memory") or {}).get("gc_gen0_collections") or 0
    last_auth_sum = auth_summaries[-1] if auth_summaries else None

    audit = {
        "schema": "csbot.wave4_tactical_intelligence.match_audit.v1",
        "v4_authority_audit_schema": v4_auth.get("schema"),
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "build_dll_sha256": tick_lat.get("build_dll_sha256"),
        "match_overview": {
            "official_rounds": manifest.get("official_rounds_observed"),
            "final_score": manifest.get("final_score"),
            "has_match_end_marker": has_end_marker,
            "debug_match_file": os.path.basename(md_path) if md_path else None,
            "by_winner": dict(Counter(r["winner"] for r in round_rows if r["winner"])),
            "by_reason": dict(Counter(r["reason"] for r in round_rows if r["reason"])),
            "exceptions_in_debug_md": exc_md,
            "exceptions_in_stdout": exc_out,
        },
        "tac06_igl_v4_integration": {
            "v4_ct_committed_count": len(v4_ct_committed_logs),
            "v4_ct_deferred_count": len(v4_ct_deferred_logs),
            "v4_ct_rotation_executed_count": len(v4_ct_rotation_logs),
            "ct_rotation_events_summary": v4_ct_sum.get("rotation_events"),
            "ct_intents_committed": v4_ct_sum.get("intents_committed"),
            "v4_ct_committed_samples": v4_ct_committed_logs[:10],
            "v4_ct_deferred_samples": v4_ct_deferred_logs[:10],
            "v4_ct_rotation_samples": v4_ct_rotation_logs[:10],
            "rounds_igl_summary": round_rows,
            "cheese_rounds": cheese_rounds,
        },
        "tac01_tac02_section13_positioning": {
            "arrival_status_counts": v4_auth.get("arrival_status_counts"),
            "ct_by_role": ct_role_summary,
            "ct_arrivals_count": v4_auth.get("arrivals_count"),
            "ct_held_count": v4_auth.get("held_count"),
            "ct_total_zero_dt_arrivals": sum(v["zero_dt_arrivals"] for v in ct_role_summary.values()),
            "ct_egress_hold_ticks": v4_ct_sum.get("egress_hold_ticks"),
            "ct_plans_committed": v4_ct_sum.get("plans_committed"),
            "ct_plans_completed": v4_ct_sum.get("plans_completed"),
            "ct_degraded_completions": v4_ct_sum.get("degraded_completions"),
            "ct_full_team_completions": v4_ct_sum.get("full_team_completions"),
            "ct_member_losses": v4_ct_sum.get("member_losses"),
        },
        "tac03_utilities_and_flash": {
            "tr_tasks": len(tr_tasks),
            "tr_by_kind": dict(Counter(t.get("UtilityKind") for t in tr_tasks)),
            "tr_by_lineup": dict(Counter(str(t.get("LineupId") or "CONTEXTUAL") for t in tr_tasks)),
            "tr_by_caller": dict(Counter(str(t.get("CallerSource") or "") for t in tr_tasks)),
            "tr_thrown": sum(1 for t in tr_tasks if t.get("GrenadeThrownConfirmed")),
            "tr_det": sum(1 for t in tr_tasks if t.get("DetonationConfirmed")),
            "tr_eff": sum(1 for t in tr_tasks if t.get("TacticalEffectVerified")),
            "tr_allies_blinded": sum(1 for t in tr_tasks if (t.get("AlliesBlindedCount") or 0) > 0),
            "ct_tasks": len(ct_tasks),
            "ct_by_kind": dict(Counter(t.get("UtilityKind") for t in ct_tasks)),
            "ct_by_lineup": dict(Counter(str(t.get("LineupId") or "CONTEXTUAL") for t in ct_tasks)),
            "ct_by_caller": dict(Counter(str(t.get("CallerSource") or "") for t in ct_tasks)),
            "ct_thrown": sum(1 for t in ct_tasks if t.get("GrenadeThrownConfirmed")),
            "ct_det": sum(1 for t in ct_tasks if t.get("DetonationConfirmed")),
            "ct_eff": sum(1 for t in ct_tasks if t.get("TacticalEffectVerified")),
            "ct_allies_blinded": sum(1 for t in ct_tasks if (t.get("AlliesBlindedCount") or 0) > 0),
            "max_ally_blind_duration_s": round(max_ally_blind, 3),
            "flash_contextual_count": len(flash_recs),
            "flash_contextual_warning_null_count": flash_warn_null,
            "flash_contextual_ally_blind_ge_075": flash_self_blind_ge_075,
            "flash_contextual_records": flash_recs,
            "flash_safety_policy": flash_ctx.get("flash_safety_policy"),
            "he_contextual_audit": util_task.get("he_contextual_audit"),
            "filtered_inviable_before_plan": util_task.get("filtered_inviable_before_plan"),
            "economy_post_buy_totals": {
                "total_smokes": econ.get("total_smokes_post_buy"),
                "total_flashes": econ.get("total_flashes_post_buy"),
                "total_molotovs": econ.get("total_molotovs_post_buy"),
                "total_he": econ.get("total_he_post_buy"),
            },
            "ct_audio_defense_records": len(ct_audio.get("records") or ct_audio.get("events") or []),
        },
        "tac04_tr_execution_funnel": {
            "target_saved_count": sum(1 for r in round_rows if r["reason"] == "TargetSaved"),
            "target_bombed_count": sum(1 for r in round_rows if r["reason"] == "TargetBombed"),
            "bomb_defused_count": sum(1 for r in round_rows if r["reason"] == "BombDefused"),
            "funnel_counts": dict(tr_funnel),
            "target_saved_details": target_saved_details,
        },
        "mov01_and_recovery": {
            "tr_plans_committed": v4_tr_sum.get("plans_committed"),
            "tr_plans_completed": v4_tr_sum.get("plans_completed"),
            "tr_plans_cancelled": v4_tr_sum.get("plans_cancelled"),
            "tr_cancellations_by_reason": v4_tr_sum.get("cancellations_by_reason"),
            "tr_unrecovered_stuck": v4_tr_sum.get("unrecovered_stuck_count"),
            "recovery_exhausted_trace_events": mov01_exhausted_traces,
            "tr_trace_integrity": tr_trace_integrity,
            "stuck_replay_detected_count": util_throw.get("stuck_replay_detected_count"),
            "physical_inconsistency_count": util_throw.get("physical_inconsistency_count"),
            "max_origin_drift_units": util_throw.get("max_origin_drift_units"),
        },
        "waves_1_to_3_regression_guard": {
            "last_auth_summary": last_auth_sum,
            "auth_summary_count": len(auth_summaries),
            "ct_dual_owner_ticks": v4_ct_sum.get("dual_owner_ticks_total"),
            "ct_concurrent_authority_ticks": v4_ct_sum.get("concurrent_authority_ticks"),
            "ct_active_leases_remaining": v4_ct_sum.get("active_leases_remaining"),
            "tr_active_leases_remaining": v4_tr_sum.get("active_leases_remaining"),
            "tr_suppressed_weapon_writes": v4_tr_sum.get("suppressed_weapon_writes_count"),
            "ct_suppressed_weapon_writes": v4_ct_sum.get("suppressed_weapon_writes_count"),
            "tac05_unique_ct_ids": len(set(ct_ids)),
            "tac05_unique_tr_ids": len(set(tr_ids)),
            "tac05_dup_ct": dup_ct,
            "tac05_dup_tr": dup_tr,
            "effective_tickrate_hz": tick_lat.get("effective_tickrate_hz"),
            "total_ticks_measured": ticks,
            "gc_gen0_per_1k_ticks": round(gc0 * 1000.0 / ticks, 2),
            "plugin_spikes_gt20ms": plugin_spikes_gt20,
            "total_spikes_logged": len(sp),
            "components": comp_summary,
            "mlmove_inferences": (mlmove.get("counters") or mlmove).get("inferences_total") or mlmove.get("total_inferences"),
            "mlmove_nan_or_inf": mlmove.get("nan_or_inf_count", 0),
        },
        "wave3_baseline_comparison": {
            "wave3_score": (w3.get("match_overview") or {}).get("final_score"),
            "wave3_rounds": (w3.get("match_overview") or {}).get("official_rounds"),
            "wave3_ct_by_role": (w3.get("auth_and_leases") or {}).get("ct_by_role"),
            "wave3_target_saved": ((w3.get("match_overview") or {}).get("by_reason") or {}).get("TargetSaved"),
            "wave3_tr_unrecovered_stuck": (w3.get("auth_and_leases") or {}).get("tr_unrecovered_stuck"),
            "wave3_ontick_p99": ((w3.get("mlmove_and_latency") or {}).get("components") or {}).get("OnTick_Total", {}).get("p99_ms"),
            "wave3_arb_p99": ((w3.get("mlmove_and_latency") or {}).get("components") or {}).get("MovementArbitrator_ResolveAndApply", {}).get("p99_ms"),
            "wave3_gc0_per_1k": (w3.get("mlmove_and_latency") or {}).get("gc_gen0_per_1k_ticks"),
        },
    }

    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(audit, f, indent=2, ensure_ascii=False)
    print(f"[DONE] Saved {OUT_PATH}")
    print("  SCORE:", audit["match_overview"]["final_score"], "ROUNDS:", audit["match_overview"]["official_rounds"])
    print("  TAC-06:", f"commit={audit['tac06_igl_v4_integration']['v4_ct_committed_count']} defer={audit['tac06_igl_v4_integration']['v4_ct_deferred_count']} rot={audit['tac06_igl_v4_integration']['v4_ct_rotation_executed_count']}")
    print("  TAC-01/02:", {r: (v['arrived'], v['count'], v['p50_min_dist_2d'], v['p50_elapsed_arrival_s'], v['zero_dt_arrivals']) for r, v in ct_role_summary.items()})
    print("  TAC-03:", f"TR={len(tr_tasks)}({audit['tac03_utilities_and_flash']['tr_by_kind']}) CT={len(ct_tasks)}({audit['tac03_utilities_and_flash']['ct_by_kind']}) warnNull={flash_warn_null} blind>=0.75={flash_self_blind_ge_075}")
    print("  TAC-04:", f"TargetSaved={audit['tac04_tr_execution_funnel']['target_saved_count']} TargetBombed={audit['tac04_tr_execution_funnel']['target_bombed_count']} Defused={audit['tac04_tr_execution_funnel']['bomb_defused_count']}")
    print("  MOV-01:", f"unrec_stuck={audit['mov01_and_recovery']['tr_unrecovered_stuck']} trace_exhausted={len(mov01_exhausted_traces)} stuck_replay={audit['mov01_and_recovery']['stuck_replay_detected_count']} phys_incon={audit['mov01_and_recovery']['physical_inconsistency_count']}")
    print("  REGRESS:", f"hz={audit['waves_1_to_3_regression_guard']['effective_tickrate_hz']} gc0/1k={audit['waves_1_to_3_regression_guard']['gc_gen0_per_1k_ticks']} spk>20={plugin_spikes_gt20} exc={exc_md}/{exc_out}")


if __name__ == "__main__":
    main()
