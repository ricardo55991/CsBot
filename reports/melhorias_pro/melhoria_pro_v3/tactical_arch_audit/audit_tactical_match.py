import glob
import json
import os
import re
from collections import Counter, defaultdict
from datetime import datetime, timezone

MATCH_DIR = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "tactical_arch_audit", "match_mr12")
PREV_MATCH_DIR = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "flash_latency_closure", "match_mr12")
OUT_PATH = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "tactical_arch_audit", "tactical_audit_summary.json")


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


def parse_debug_match(md_path):
    if not md_path or not os.path.isfile(md_path):
        return {"rounds": [], "score": None, "exceptions_count": 0}
    txt = open(md_path, "r", encoding="utf-8", errors="replace").read()
    round_blocks = re.split(r"(?=## 🎮 Round \d+)", txt)
    rounds = []
    for blk in round_blocks:
        m = re.match(r"## 🎮 Round (\d+) \[Placar: CT (\d+) x (\d+) TR\]", blk)
        if not m:
            continue
        rnum = int(m.group(1))
        ct_sc_pre, tr_sc_pre = int(m.group(2)), int(m.group(3))
        ct_igl_m = re.search(r"#### 🤖 Auditoria IGL CT(.*?)(?=#### 🤖|### ⏱️|$)", blk, re.S)
        tr_igl_m = re.search(r"#### 🤖 Auditoria IGL TR(.*?)(?=#### 🤖|### ⏱️|$)", blk, re.S)
        ct_tactic = None
        ct_comp = None
        tr_tactic = None
        if ct_igl_m:
            s = ct_igl_m.group(1)
            tm = re.search(r"\*\*Tática[^*]*\*\*:?\s*([^\r\n]+)", s)
            if not tm:
                tm = re.search(r"Estratégia[^:\r\n]*:\s*([^\r\n]+)", s)
            if not tm:
                tm = re.search(r"-\s*([^\r\n]{5,120})", s)
            ct_tactic = tm.group(1).strip() if tm else None
            cm = re.search(r"(\d\s*[-xX]\s*\d\s*[-xX]\s*\d|STACK[^\r\n]*)", s)
            ct_comp = cm.group(1).strip() if cm else None
        if tr_igl_m:
            s = tr_igl_m.group(1)
            tm = re.search(r"\*\*Tática[^*]*\*\*:?\s*([^\r\n]+)", s)
            if not tm:
                tm = re.search(r"Estratégia[^:\r\n]*:\s*([^\r\n]+)", s)
            if not tm:
                tm = re.search(r"-\s*([^\r\n]{5,120})", s)
            tr_tactic = tm.group(1).strip() if tm else None

        fim_m = re.search(r"\[FIM_ROUND\][^\r\n]*Vencedor:\s*([^|]+)\|\s*Motivo:\s*`([^`]+)`[^\r\n]*Placar:\s*CT\s*(\d+)\s*[xX-]\s*(\d+)\s*TR", blk)
        winner = fim_m.group(1).strip() if fim_m else None
        reason = fim_m.group(2).strip() if fim_m else None
        ct_sc_post = int(fim_m.group(3)) if fim_m else None
        tr_sc_post = int(fim_m.group(4)) if fim_m else None
        bomb_planted = "[BOMBA]" in blk and ("Plant" in blk or "plantada" in blk.lower())
        defuse_events = len(re.findall(r"\[DEFUSE\]", blk))
        rounds.append({
            "round": rnum,
            "score_pre": f"CT {ct_sc_pre}-{tr_sc_pre} TR",
            "score_post": f"CT {ct_sc_post}-{tr_sc_post} TR" if ct_sc_post is not None else None,
            "winner": winner,
            "reason": reason,
            "ct_igl_line": ct_tactic,
            "ct_comp": ct_comp,
            "tr_igl_line": tr_tactic,
            "bomb_planted_hint": bomb_planted,
            "defuse_log_lines": defuse_events,
        })
    exc = len(re.findall(r"\b(NullReferenceException|Unhandled exception|CRASH|Exception:)\b", txt))
    return {
        "file": os.path.basename(md_path),
        "size_bytes": os.path.getsize(md_path),
        "rounds": rounds,
        "exceptions_in_debug_md": exc,
        "has_match_end_marker": "[FIM_PARTIDA]" in txt,
    }


def classify_ct_track(tr):
    orders_pub = tr.get("OrdersPublishedCount") or 0
    orders_con = tr.get("OrdersConsumedCount") or 0
    moved = tr.get("max_moved_units_2d") or 0.0
    min_dist = tr.get("min_dist_dest_2d")
    readiness = str(tr.get("ReadinessState") or tr.get("readiness_state") or "UNKNOWN")
    term = str(tr.get("TerminalStage") or tr.get("terminal_stage") or "")
    cancel_r = str(tr.get("CancelReason") or tr.get("cancel_reason") or "")
    nav_cls = str(tr.get("NavProgressClassification") or tr.get("nav_progress_classification") or "INSUFFICIENT_EVIDENCE")
    arrived = bool(tr.get("Arrived") or tr.get("arrived") or (min_dist is not None and min_dist <= 95.0))
    if orders_pub == 0:
        return "INSUFFICIENT_EVIDENCE"
    if term == "Held" and arrived:
        return "VALID_HOLD"
    if arrived and orders_con > 0:
        return "TACTIC_FOLLOWED"
    if "ENEMY_VISIBLE" in cancel_r or "DAMAGE" in cancel_r or "ROTAT" in cancel_r:
        return "JUSTIFIED_ROTATION" if "ROTAT" in cancel_r else "AUTHORIZED_REPOSITION"
    if orders_con > 0 and moved >= 150.0 and not arrived:
        return "TACTIC_PARTIALLY_FOLLOWED"
    if not arrived and moved < 80.0 and nav_cls in ("WORLD_BLOCK", "BUDDY_BLOCK"):
        return "FAILED_TO_REACH"
    if not arrived and orders_con > 0:
        return "FAILED_TO_REACH"
    return "INSUFFICIENT_EVIDENCE"


def classify_movement(tr):
    moved = tr.get("max_moved_units_2d") or 0.0
    nav_cls = str(tr.get("NavProgressClassification") or tr.get("nav_progress_classification") or "INSUFFICIENT_EVIDENCE")
    cancel_r = str(tr.get("CancelReason") or tr.get("cancel_reason") or "")
    if nav_cls == "PROGRESSING" or moved >= 200.0:
        return "MOVEMENT_PROGRESS"
    if nav_cls == "LEGITIMATE_HOLD":
        return "TACTICAL_WAIT"
    if nav_cls == "BUDDY_BLOCK":
        return "LEGITIMATE_DELAY"
    if nav_cls == "WORLD_BLOCK":
        return "PATH_FAILURE"
    if "CONFLICT" in cancel_r or "OBJECTIVE_LOCK" in cancel_r:
        return "AUTHORITY_CONFLICT"
    if moved < 25.0 and nav_cls == "INSUFFICIENT_EVIDENCE":
        return "INSUFFICIENT_EVIDENCE"
    return "UNEXPECTED_STALL"


def main():
    files = latest_by_prefix(MATCH_DIR)
    prev_files = latest_by_prefix(PREV_MATCH_DIR)
    mds = sorted(glob.glob(os.path.join(MATCH_DIR, "debug_match_*.md")))
    md_path = mds[-1] if mds else None

    manifest = load_json(files.get("artifacts_manifest.json")) or {}
    dbg = parse_debug_match(md_path)
    v4_auth = load_json(files.get("positioning_v4_authority_audit.json")) or {}
    v4_ct_sum = load_json(files.get("positioning_v4_ct_full_team_summary.json")) or {}
    v4_tr_sum = load_json(files.get("positioning_v4_full_route_summary.json")) or {}
    util_task = load_json(files.get("utility_task_audit.json")) or {}
    util_throw = load_json(files.get("utility_throw_audit.json")) or {}
    flash_ctx = load_json(files.get("flash_safety_contextual_audit.json")) or {}
    ct_audio = load_json(files.get("ct_audio_defense_audit.json")) or {}
    econ = load_json(files.get("economy_audit.json")) or {}
    duel = load_json(files.get("duel_telemetry.json")) or {}
    mlmove = load_json(files.get("mlmove_audit_on.json")) or {}
    mlmove_lat = load_json(files.get("mlmove_latency_audit.json")) or {}
    tick_lat = load_json(files.get("server_tick_latency_audit.json")) or {}
    comp_lat = load_json(files.get("csbot_component_latency_audit.json")) or {}
    prev_tick_lat = load_json(prev_files.get("server_tick_latency_audit.json")) or {}

    # Also check stdout/stderr for plugin exceptions
    stdout_exc = 0
    stdout_path = os.path.join(MATCH_DIR, "cs2_live_match_stdout.log")
    if os.path.isfile(stdout_path):
        stxt = open(stdout_path, "r", encoding="utf-8", errors="replace").read()
        stdout_exc = len(re.findall(r"\b(NullReferenceException|Unhandled exception|AccessViolation|FATAL)\b", stxt))

    # A1: CT Positioning per round
    tracks = v4_auth.get("bot_tracks") or []
    events = v4_auth.get("events") or []
    events_by_key = defaultdict(list)
    for ev in events:
        k = (ev.get("RoundId"), ev.get("Team"), ev.get("BotSlot"))
        events_by_key[k].append(ev)

    ct_tracks = [t for t in tracks if str(t.get("Team", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]
    tr_tracks = [t for t in tracks if str(t.get("Team", "")).upper() in ("T", "TR", "TERRORIST", "2")]

    ct_tag_counts = Counter()
    mv_tag_counts = Counter()
    ct_by_round = defaultdict(list)
    ct_by_role = defaultdict(lambda: {"count": 0, "arrived": 0, "moved_sum": 0.0, "dist_vals": [], "tags": Counter()})
    track_keys_sample = list(tracks[0].keys()) if tracks else []

    for t in ct_tracks:
        k = (t.get("RoundId"), t.get("Team"), t.get("BotSlot"))
        evs = sorted(events_by_key.get(k, []), key=lambda e: e.get("ServerTime") or 0)
        first_pub_t = next((e.get("ServerTime") for e in evs if "Publish" in str(e.get("Stage", ""))), None)
        arr_t = next((e.get("ServerTime") for e in evs if "Arriv" in str(e.get("Stage", ""))), None)
        held_t = next((e.get("ServerTime") for e in evs if "Held" in str(e.get("Stage", ""))), None)
        last_t = evs[-1].get("ServerTime") if evs else None
        last_stage = evs[-1].get("Stage") if evs else None
        last_reason = evs[-1].get("Reason") if evs else None

        tag = classify_ct_track(t)
        mtag = classify_movement(t)
        ct_tag_counts[tag] += 1
        mv_tag_counts[mtag] += 1

        role = str(t.get("Role") or "UNKNOWN")
        ct_by_role[role]["count"] += 1
        ct_by_role[role]["moved_sum"] += float(t.get("max_moved_units_2d") or 0.0)
        if t.get("min_dist_dest_2d") is not None:
            ct_by_role[role]["dist_vals"].append(float(t.get("min_dist_dest_2d")))
        if tag in ("TACTIC_FOLLOWED", "VALID_HOLD"):
            ct_by_role[role]["arrived"] += 1
        ct_by_role[role]["tags"][tag] += 1

        arr_dt = round(arr_t - first_pub_t, 2) if (arr_t is not None and first_pub_t is not None and arr_t >= first_pub_t) else None
        hold_dt = round(last_t - (held_t or arr_t), 2) if (last_t is not None and (held_t or arr_t) is not None and last_t >= (held_t or arr_t)) else None
        ct_by_round[t.get("RoundId")].append({
            "slot": t.get("BotSlot"),
            "role": role,
            "plan_id": t.get("PlanId"),
            "dest_spot": t.get("DestinationSpotId"),
            "covered_sector": t.get("CoveredSectorId"),
            "orders_pub": t.get("OrdersPublishedCount"),
            "orders_con": t.get("OrdersConsumedCount"),
            "moved_2d": round(float(t.get("max_moved_units_2d") or 0.0), 1),
            "min_dist_dest_2d": round(float(t.get("min_dist_dest_2d")), 1) if t.get("min_dist_dest_2d") is not None else None,
            "arrival_s": arr_dt,
            "hold_s": hold_dt,
            "terminal_stage": last_stage,
            "terminal_reason": last_reason,
            "readiness": t.get("ReadinessState") or t.get("readiness_state"),
            "nav_progress_cls": t.get("NavProgressClassification") or t.get("nav_progress_classification"),
            "tag": tag,
            "movement_tag": mtag,
        })

    # Movement summary for TR tracks too
    tr_mv_tag_counts = Counter()
    tr_moved_vals = []
    for t in tr_tracks:
        tr_mv_tag_counts[classify_movement(t)] += 1
        tr_moved_vals.append(float(t.get("max_moved_units_2d") or 0.0))

    # A2: TR Utilities
    tasks = util_task.get("tasks") or []
    tr_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("T", "TR", "TERRORIST", "2")]
    ct_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]

    tr_by_kind = Counter(str(t.get("UtilityKind")) for t in tr_tasks)
    tr_by_stage = Counter(str(t.get("FinalStage")) for t in tr_tasks)
    tr_by_reject = Counter(str(t.get("CancelOrRejectCategory")) for t in tr_tasks if t.get("CancelOrRejectCategory"))
    tr_confirmed = [t for t in tr_tasks if t.get("GrenadeThrownConfirmed")]
    tr_detonated = [t for t in tr_tasks if t.get("DetonationConfirmed")]
    tr_effective = [t for t in tr_tasks if t.get("TacticalEffectVerified")]
    tr_blinded_allies = sum(1 for t in tr_tasks if (t.get("AlliesBlindedCount") or 0) > 0)
    tr_task_rows = []
    for t in tr_tasks:
        tr_task_rows.append({
            "task_id": t.get("TaskId"),
            "round": t.get("RoundId"),
            "slot": t.get("Slot"),
            "bot": t.get("BotName"),
            "kind": t.get("UtilityKind"),
            "lineup": t.get("LineupId"),
            "sector": t.get("TargetSectorId"),
            "site": t.get("TargetSite"),
            "caller": t.get("CallerSource"),
            "arrived": t.get("ArrivedAtStandSpot"),
            "arr_err_2d": round(float(t.get("ArrivalError2D") or 0.0), 1),
            "thrown": t.get("GrenadeThrownConfirmed"),
            "detonated": t.get("DetonationConfirmed"),
            "effect_ok": t.get("TacticalEffectVerified"),
            "effect_status": t.get("TacticalEffectStatus"),
            "allies_blinded": t.get("AlliesBlindedCount"),
            "max_ally_blind_s": t.get("MaxAllyBlindDuration"),
            "anti_flash_turn": t.get("AntiFlashTurnObserved"),
            "final_stage": t.get("FinalStage"),
            "reject_cat": t.get("CancelOrRejectCategory"),
            "continuity_cls": t.get("ContinuityClassification"),
            "moved_after": round(float(t.get("ContinuityMovedUnits") or 0.0), 1),
            "authority_restored": t.get("AuthorityRestored"),
            "weapon_restored": t.get("WeaponRestored"),
        })

    # Post-plant molotov decisions
    pp_molo = util_task.get("post_plant_molotov_decisions") or []
    pp_molo_thrown = sum(1 for d in pp_molo if d.get("ShouldThrow"))
    pp_molo_reasons = Counter(str(d.get("SchedulerReason")) for d in pp_molo)

    # Utility opportunity samples (why skipped / infeasible)
    opp_samples = util_task.get("utility_opportunity_samples") or []
    opp_by_cat = Counter(str(o.get("Category")) for o in opp_samples)
    opp_by_kind_dec = Counter(f"{o.get('Side')}:{o.get('UtilityKind')}:{o.get('Decision')}" for o in opp_samples)

    # A3: Movement latencies from tracks
    ct_arr_times = sorted([r["arrival_s"] for rows in ct_by_round.values() for r in rows if r["arrival_s"] is not None])
    ct_hold_times = sorted([r["hold_s"] for rows in ct_by_round.values() for r in rows if r["hold_s"] is not None])

    def pct(arr, q):
        if not arr:
            return None
        idx = min(len(arr) - 1, max(0, int(round((len(arr) - 1) * q))))
        return arr[idx]

    # Build round overview combining debug_match + A1 CT counts
    rounds_overview = []
    for r in dbg["rounds"]:
        rid = r["round"]
        ct_rows = ct_by_round.get(rid, [])
        tags_c = Counter(x["tag"] for x in ct_rows)
        rounds_overview.append({
            **r,
            "ct_v4_tracks": len(ct_rows),
            "ct_v4_tags": dict(tags_c),
        })

    ct_role_summary = {}
    for role, st in sorted(ct_by_role.items()):
        dists = sorted(st["dist_vals"])
        ct_role_summary[role] = {
            "count": st["count"],
            "followed_or_held": st["arrived"],
            "followed_or_held_ratio": round(st["arrived"] / st["count"], 4) if st["count"] else None,
            "avg_moved_2d": round(st["moved_sum"] / st["count"], 1) if st["count"] else None,
            "p50_min_dist_2d": round(pct(dists, 0.5), 1) if dists else None,
            "tags": dict(st["tags"]),
        }

    # Component top costs in MR12
    mr12_comps = sorted((comp_lat.get("components") or []), key=lambda x: -(x.get("TotalMs") or 0))[:14]

    summary = {
        "schema": "csbot.tactical_arch_audit.match_summary.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "match_overview": {
            "official_rounds": manifest.get("official_rounds_observed"),
            "final_score": manifest.get("final_score"),
            "tv_enable": manifest.get("tv_enable"),
            "temp_cfg_deleted": manifest.get("temp_cfg_deleted"),
            "client_cs2_count": manifest.get("client_cs2_count"),
            "client_latency_status": manifest.get("client_latency_status"),
            "debug_match_file": dbg.get("file"),
            "has_match_end_marker": dbg.get("has_match_end_marker"),
            "exceptions_in_debug_md": dbg.get("exceptions_in_debug_md"),
            "exceptions_in_stdout": stdout_exc,
            "os_summary": manifest.get("os_summary"),
            "build_dll_sha256": tick_lat.get("build_dll_sha256"),
        },
        "latency_and_comparison_vs_prev_tv1": {
            "mr12_notv": {
                "effective_tickrate_hz": tick_lat.get("effective_tickrate_hz"),
                "total_ticks_measured": tick_lat.get("total_ticks_measured"),
                "active_bots_avg": tick_lat.get("active_bots_avg"),
                "tick_wall_delta_ms": tick_lat.get("tick_wall_delta_ms"),
                "overruns": tick_lat.get("overruns"),
                "gc_and_memory": tick_lat.get("gc_and_memory"),
                "process_cpu_vs_wall": tick_lat.get("process_cpu_vs_wall"),
                "mlmove_latency_ms": mlmove_lat.get("latency_ms"),
                "mlmove_total_inferences": mlmove.get("total_onnx_inferences"),
                "mlmove_nan_or_inf_in": mlmove.get("input_nan_or_inf_count"),
                "mlmove_nan_or_inf_out": mlmove.get("output_nan_or_inf_count"),
                "mlmove_standstill": mlmove.get("standstill_classifications"),
                "mlmove_reconciliation": mlmove.get("micromove_reconciliation"),
                "top_components": mr12_comps,
            },
            "prev_mr12_tv1_reference": {
                "effective_tickrate_hz": prev_tick_lat.get("effective_tickrate_hz"),
                "total_ticks_measured": prev_tick_lat.get("total_ticks_measured"),
                "active_bots_avg": prev_tick_lat.get("active_bots_avg"),
                "tick_wall_delta_ms": prev_tick_lat.get("tick_wall_delta_ms"),
                "overruns": prev_tick_lat.get("overruns"),
                "gc_and_memory": prev_tick_lat.get("gc_and_memory"),
                "process_cpu_vs_wall": prev_tick_lat.get("process_cpu_vs_wall"),
            },
        },
        "a1_ct_positioning": {
            "v4_ct_summary": v4_ct_sum,
            "v4_authority_stage_counts_by_team": v4_auth.get("stage_counts_by_team"),
            "v4_authority_terminal_stages": v4_auth.get("terminal_stage_counts"),
            "v4_authority_cancel_reasons": v4_auth.get("cancel_reasons"),
            "v4_authority_readiness_counts": v4_auth.get("readiness_state_counts"),
            "track_keys_sample": track_keys_sample,
            "ct_tracks_total": len(ct_tracks),
            "ct_canonical_tag_counts": dict(ct_tag_counts),
            "ct_by_role": ct_role_summary,
            "rounds_overview": rounds_overview,
            "ct_tracks_by_round": {str(k): v for k, v in sorted(ct_by_round.items(), key=lambda kv: (kv[0] or 0))},
        },
        "a2_tr_utilities": {
            "total_tasks_all_sides": len(tasks),
            "tr_tasks_total": len(tr_tasks),
            "ct_tasks_total": len(ct_tasks),
            "tr_by_kind": dict(tr_by_kind),
            "tr_by_final_stage": dict(tr_by_stage),
            "tr_by_reject_category": dict(tr_by_reject),
            "tr_thrown_confirmed": len(tr_confirmed),
            "tr_detonation_confirmed": len(tr_detonated),
            "tr_tactical_effect_verified": len(tr_effective),
            "tr_allies_blinded_tasks": tr_blinded_allies,
            "global_throw_audit": {
                k: util_throw.get(k) for k in (
                    "total_requested", "total_started", "total_rejected_precondition",
                    "rejections_by_reason", "total_confirmed_by_event_grenade_thrown",
                    "total_cancelled_by_enemy_visible", "total_cancelled_by_damage",
                    "total_cancelled_by_death", "total_cancelled_by_round_end",
                    "total_cancelled_by_timeout", "total_cancelled_by_replay_ended_without_throw",
                    "stuck_replay_detected_count", "physical_inconsistency_count",
                    "max_origin_drift_units"
                )
            },
            "he_contextual_audit": {k: v for k, v in (util_task.get("he_contextual_audit") or {}).items() if k != "recent_evaluations"},
            "flash_safety_contextual_audit": {
                "records_count": flash_ctx.get("records_count"),
                "flash_safety_policy": flash_ctx.get("flash_safety_policy"),
            },
            "post_plant_molotov": {
                "total_evals": len(pp_molo),
                "should_throw_count": pp_molo_thrown,
                "reasons": dict(pp_molo_reasons),
            },
            "opportunity_samples_by_category": dict(opp_by_cat),
            "opportunity_samples_by_side_kind_decision": dict(opp_by_kind_dec),
            "round_summaries": util_task.get("round_summaries"),
            "tr_task_rows": tr_task_rows,
        },
        "a3_movement": {
            "v4_tr_summary": v4_tr_sum,
            "nav_progress_classification_counts": v4_auth.get("nav_progress_classification_counts"),
            "ct_movement_tag_counts": dict(mv_tag_counts),
            "tr_movement_tag_counts": dict(tr_mv_tag_counts),
            "tr_tracks_total": len(tr_tracks),
            "tr_avg_moved_2d": round(sum(tr_moved_vals) / len(tr_moved_vals), 1) if tr_moved_vals else None,
            "ct_arrival_time_s": {"n": len(ct_arr_times), "p50": pct(ct_arr_times, 0.5), "p95": pct(ct_arr_times, 0.95), "max": max(ct_arr_times) if ct_arr_times else None},
            "ct_hold_time_s": {"n": len(ct_hold_times), "p50": pct(ct_hold_times, 0.5), "p95": pct(ct_hold_times, 0.95), "max": max(ct_hold_times) if ct_hold_times else None},
            "continuity_classifications": util_task.get("continuity_classifications"),
            "reassignment_attempts_count": len(util_task.get("reassignment_attempts") or []),
            "unattributed_detonations_count": len(util_task.get("unattributed_detonations") or []),
        },
        "supporting_audits": {
            "ct_audio_defense": {
                "total_evaluations": ct_audio.get("total_evaluations"),
                "hidden_enemy_coordinates_exposed": ct_audio.get("hidden_enemy_coordinates_exposed"),
                "counts_by_pressure_level": ct_audio.get("counts_by_pressure_level"),
                "counts_by_decision_action": ct_audio.get("counts_by_decision_action"),
                "counts_by_classification": ct_audio.get("counts_by_classification"),
            },
            "economy": {
                "rounds_recorded": econ.get("rounds_recorded"),
                "total_smokes_post_buy": econ.get("total_smokes_post_buy"),
                "total_flashes_post_buy": econ.get("total_flashes_post_buy"),
                "total_molotovs_post_buy": econ.get("total_molotovs_post_buy"),
                "total_he_post_buy": econ.get("total_he_post_buy"),
                "post_buy_downgrades_count": econ.get("post_buy_downgrades_count"),
            },
            "duel_telemetry": {
                "total_encounters": duel.get("total_encounters"),
                "finished_duels": duel.get("finished_duels"),
                "wins": duel.get("wins"),
                "losses": duel.get("losses"),
                "win_rate": duel.get("win_rate"),
                "counter_strafe_braked_ratio": duel.get("counter_strafe_braked_ratio"),
                "p50_acquisition_ms": duel.get("p50_acquisition_ms"),
                "mean_initial_angular_error_deg": duel.get("mean_initial_angular_error_deg"),
                "headshot_and_aim_forensics": duel.get("headshot_and_aim_forensics"),
            },
        },
    }

    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(summary, f, indent=2, ensure_ascii=False)

    print(f"TACTICAL_AUDIT_OK|rounds={summary['match_overview']['official_rounds']}|score={summary['match_overview']['final_score']}|ct_tracks={len(ct_tracks)}|tr_tracks={len(tr_tracks)}|tr_tasks={len(tr_tasks)}|tr_thrown={len(tr_confirmed)}|tr_det={len(tr_detonated)}|tr_eff={len(tr_effective)}|exc_md={dbg.get('exceptions_in_debug_md')}|exc_out={stdout_exc}")
    print("CT_TAGS:", dict(ct_tag_counts))
    print("CT_MV_TAGS:", dict(mv_tag_counts))
    print("TR_MV_TAGS:", dict(tr_mv_tag_counts))
    print("OUT:", OUT_PATH)


if __name__ == "__main__":
    main()
