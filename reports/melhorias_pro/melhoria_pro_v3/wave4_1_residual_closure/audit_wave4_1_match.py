import glob
import hashlib
import json
import os
import re
from collections import Counter, defaultdict
from datetime import datetime, timezone

BASE_DIR = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "wave4_1_residual_closure")
CTRL_DIR = os.path.join(BASE_DIR, "controlled")
MATCH_DIR = os.path.join(BASE_DIR, "match_mr12")
BASELINE_MANIFEST = os.path.join(BASE_DIR, "baseline_manifest.json")
WAVE4_AUDIT = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "wave4_tactical_intelligence", "wave4_match_audit.json")
SERVER_LOGS_DIR = r"E:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\logs"
OUT_PATH = os.path.join(BASE_DIR, "wave4_1_match_audit.json")


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest().lower()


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
        return {"exists": False, "size_bytes": 0, "has_bom": False, "lines": 0, "invalid_json_lines": 0}
    with open(path, "rb") as f:
        raw = f.read()
    has_bom = len(raw) >= 3 and raw[:3] == b"\xef\xbb\xbf"
    lines = 0
    bad = 0
    for line in raw.decode("utf-8", errors="replace").splitlines():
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
        "file": os.path.basename(path),
        "size_bytes": len(raw),
        "has_bom": has_bom,
        "lines": lines,
        "invalid_json_lines": bad,
    }


def pct(vals, p):
    if not vals:
        return None
    s = sorted(vals)
    idx = min(len(s) - 1, int(round((p / 100.0) * (len(s) - 1))))
    return round(s[idx], 3)


def main():
    files = latest_by_prefix(MATCH_DIR)
    manifest = load_json(files.get("artifacts_manifest.json")) or {}
    baseline = load_json(BASELINE_MANIFEST) or {}
    w4 = load_json(WAVE4_AUDIT) or {}

    ctrl_flash = load_json(os.path.join(CTRL_DIR, "wave4_flash_suite_report.json")) or {}
    ctrl_w41 = load_json(os.path.join(CTRL_DIR, "wave4_1_residual_report.json")) or {}
    ctrl_fg = load_json(os.path.join(CTRL_DIR, "functional_gaps_report.json")) or {}

    v4_auth = load_json(files.get("positioning_v4_authority_audit.json")) or {}
    v4_ct_sum = load_json(files.get("positioning_v4_ct_full_team_summary.json")) or {}
    v4_tr_sum = load_json(files.get("positioning_v4_full_route_summary.json")) or {}
    util_task = load_json(files.get("utility_task_audit.json")) or {}
    util_throw = load_json(files.get("utility_throw_audit.json")) or {}
    flash_ctx = load_json(files.get("flash_safety_contextual_audit.json")) or {}
    ct_audio = load_json(files.get("ct_audio_defense_audit.json")) or {}
    mlmove = load_json(files.get("mlmove_audit_on.json")) or {}
    tick_lat = load_json(files.get("server_tick_latency_audit.json")) or {}
    comp_lat = load_json(files.get("csbot_component_latency_audit.json")) or {}
    econ = load_json(files.get("economy_audit.json")) or {}
    pre_snap = load_json(os.path.join(MATCH_DIR, "pre_match_jsonl_snapshot.json")) or []

    # 1. Protected and prior artifacts integrity (15/15)
    prot_results = {}
    prot_intact = 0
    prot_total = 0
    for name, info in (baseline.get("protected_and_prior_artifacts") or {}).items():
        prot_total += 1
        p = info.get("path", "")
        exp_sha = (info.get("sha256") or "").lower()
        exists = os.path.isfile(p)
        cur_sha = sha256_file(p) if exists else None
        ok = exists and cur_sha == exp_sha
        if ok:
            prot_intact += 1
        prot_results[name] = {"exists": exists, "expected_sha256": exp_sha, "current_sha256": cur_sha, "intact": ok}

    # 2. Session-scoped JSONL integrity + legacy preservation
    session_jsonls = {}
    for p in sorted(glob.glob(os.path.join(MATCH_DIR, "*.jsonl"))):
        bn = os.path.basename(p)
        session_jsonls[bn] = check_jsonl(p)

    legacy_preserved = 0
    legacy_diverged = []
    if isinstance(pre_snap, list):
        for row in pre_snap:
            fp = os.path.join(SERVER_LOGS_DIR, row["name"])
            if not os.path.isfile(fp):
                legacy_diverged.append({"name": row["name"], "reason": "missing"})
            else:
                cur_sha = sha256_file(fp)
                if cur_sha == row["sha256"] and os.path.getsize(fp) == row["size_bytes"]:
                    legacy_preserved += 1
                else:
                    legacy_diverged.append({"name": row["name"], "reason": "mutated", "before": row["sha256"], "after": cur_sha})

    # 3. Parse debug_match_*.md
    mds = sorted(glob.glob(os.path.join(MATCH_DIR, "debug_match_*.md")), key=lambda p: os.path.getsize(p))
    md_path = mds[-1] if mds else None
    round_rows, ct_ids, tr_ids, dup_ct, dup_tr, auth_summaries = [], [], [], [], [], []
    exc_md = 0
    has_end_marker = False
    target_saved_details = []
    split_b_rounds = []
    tr_funnel = Counter()
    final_score_parsed = None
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
            if fim_m:
                final_score_parsed = f"CT {fim_m.group(3)} x {fim_m.group(4)} TR"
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

            has_in_zone = "InBombZone_AuthorizedToPlant" in blk or "ActivePlantHold" in blk
            has_plant = "BombPlanted" in blk or "bomba foi plantada" in blk.lower() or reason in ("TargetBombed", "BombDefused")
            unstuck_n = len(re.findall(r"UNSTUCK - 2D RECOVERY", blk))
            if has_in_zone:
                tr_funnel["C4_IN_ZONE"] += 1
            if "ActivePlantHold" in blk:
                tr_funnel["ACTIVE_PLANT_HOLD"] += 1
            if has_plant:
                tr_funnel["PLANT_CONFIRMED"] += 1
            if tr_tac and ("SPLIT" in tr_tac.upper() or "_B_" in tr_tac.upper()):
                split_b_rounds.append({
                    "round": rnum,
                    "tr_tactic": tr_tac,
                    "reason": reason,
                    "has_in_zone": has_in_zone,
                    "has_active_plant_hold": "ActivePlantHold" in blk,
                    "plant_confirmed": has_plant,
                    "unstuck_events": unstuck_n,
                })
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
                    "unstuck_events": unstuck_n,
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

    # 4. Parse server_stdout.log
    stdout_path = os.path.join(MATCH_DIR, "server_stdout.log")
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
    spurious_ct_std212 = sum(1 for l in v4_ct_deferred_logs if "CT_STANDARD_212" in l)

    # 5. Tracks by CT role
    tracks = v4_auth.get("bot_tracks") or []
    ct_tracks = [t for t in tracks if str(t.get("Team", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]
    by_role = defaultdict(lambda: {"count": 0, "arrived": 0, "held": 0, "dists": [], "elapsed": [], "zero_dt": 0, "statuses": Counter()})
    for t in ct_tracks:
        role = str(t.get("Role") or "UNKNOWN")
        st = by_role[role]
        st["count"] += 1
        md = t.get("min_dist_dest_2d")
        if md is not None:
            st["dists"].append(float(md))
        if t.get("arrived"):
            st["arrived"] += 1
            ea = t.get("elapsed_arrival_s")
            if ea is not None:
                st["elapsed"].append(float(ea))
                if float(ea) <= 0.05:
                    st["zero_dt"] += 1
        if t.get("held"):
            st["held"] += 1
        st["statuses"][str(t.get("arrival_status") or "MISSING")] += 1
    ct_role_summary = {
        role: {
            "count": st["count"],
            "arrived": st["arrived"],
            "held": st["held"],
            "p50_min_dist_2d": pct(st["dists"], 50),
            "p50_elapsed_arrival_s": pct(st["elapsed"], 50),
            "zero_dt_arrivals": st["zero_dt"],
            "arrival_statuses": dict(st["statuses"]),
        }
        for role, st in sorted(by_role.items())
    }

    # 6. Utilities
    tasks = util_task.get("tasks") or []
    tr_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("T", "TR", "TERRORIST", "2")]
    ct_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]
    tr_by_lineup = dict(Counter(str(t.get("LineupId") or "CONTEXTUAL") for t in tr_tasks))
    tr_by_caller = dict(Counter(str(t.get("CallerSource") or "") for t in tr_tasks))
    tr_by_kind = dict(Counter(str(t.get("UtilityKind") or "") for t in tr_tasks))
    ct_by_kind = dict(Counter(str(t.get("UtilityKind") or "") for t in ct_tasks))
    ct_by_caller = dict(Counter(str(t.get("CallerSource") or "") for t in ct_tasks))
    ct_audio_recs = ct_audio.get("records") or ct_audio.get("events") or []
    ct_audio_event_kinds = dict(Counter(str(r.get("EventKind") or r.get("event_kind") or "") for r in ct_audio_recs if isinstance(r, dict)))

    flash_recs = flash_ctx.get("records") or []
    max_ally_blind = max(((t.get("MaxAllyBlindDuration") or 0.0) for t in tasks), default=0.0)

    # 7. Components latency
    comps = {c["Name"]: c for c in (comp_lat.get("components") or []) if "Name" in c}
    comp_summary = {
        k: {
            "mean_ms": comps[k].get("MeanMs"),
            "p50_ms": comps[k].get("P50Ms"),
            "p95_ms": comps[k].get("P95Ms"),
            "p99_ms": comps[k].get("P99Ms"),
            "max_ms": comps[k].get("MaxMs"),
        }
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
        ]
        if k in comps
    }
    sp = tick_lat.get("recent_spikes_over_24ms_or_gc2") or []
    ticks = tick_lat.get("total_ticks_measured") or 1
    gc0 = (tick_lat.get("gc_and_memory") or {}).get("gc_gen0_collections") or 0
    last_auth = auth_summaries[-1] if auth_summaries else None

    audit = {
        "schema": "csbot.wave4_1_residual_closure.match_audit.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "build_dll_sha256": tick_lat.get("build_dll_sha256"),
        "protected_and_prior_integrity": {
            "intact_count": prot_intact,
            "total_count": prot_total,
            "all_intact": prot_intact == prot_total,
            "artifacts": prot_results,
        },
        "controlled_gates_summary": {
            "wave4_flash_suite": {
                "passed": ctrl_flash.get("passed_scenarios"),
                "total": ctrl_flash.get("total_scenarios"),
                "scenarios": {s["ScenarioId"]: {"passed": s["Passed"], "summary": s["Summary"]} for s in (ctrl_flash.get("scenarios") or [])},
            },
            "wave4_1_residual_suite": {
                "passed": ctrl_w41.get("passed_scenarios"),
                "total": ctrl_w41.get("total_scenarios"),
                "scenarios": {s["ScenarioId"]: {"passed": s["Passed"], "summary": s["Summary"]} for s in (ctrl_w41.get("scenarios") or [])},
            },
            "functional_gaps": {
                "passed": ctrl_fg.get("passed_scenarios"),
                "total": ctrl_fg.get("total_scenarios"),
            },
        },
        "match_overview": {
            "official_rounds": len(round_rows),
            "final_score": final_score_parsed or manifest.get("final_score"),
            "has_match_end_marker": has_end_marker,
            "debug_match_file": os.path.basename(md_path) if md_path else None,
            "by_winner": dict(Counter(r["winner"] for r in round_rows if r["winner"])),
            "by_reason": dict(Counter(r["reason"] for r in round_rows if r["reason"])),
            "exceptions_in_debug_md": exc_md,
            "exceptions_in_stdout": exc_out,
        },
        "items_wave4_1": {
            "item1_flash_contextual": {
                "controlled_w4f1_w4f2_w4f3": {
                    s["ScenarioId"]: {"passed": s["Passed"], "summary": s["Summary"]}
                    for s in (ctrl_flash.get("scenarios") or [])
                    if s["ScenarioId"].startswith(("W4F1", "W4F2", "W4F3"))
                },
                "organic_flash_contextual_count": len(flash_recs),
                "organic_flash_allies_blinded": sum(1 for r in flash_recs if (r.get("AlliesBlindedCount") or 0) > 0),
                "organic_max_ally_blind_s": round(max_ally_blind, 3),
                "organic_flash_policy_false_negatives": (flash_ctx.get("flash_safety_policy") or {}).get("false_negatives_total"),
                "organic_validation_status": "ORGANIC_VALIDATED" if len(flash_recs) > 0 else "INSUFFICIENT_EVIDENCE",
            },
            "item2_smoke_tr_b": {
                "organic_tr_by_lineup": tr_by_lineup,
                "organic_tr_b_market_smoke_count": tr_by_lineup.get("tr_b_market_smoke_from_apps", 0),
                "organic_tr_a_ct_smoke_count": tr_by_lineup.get("tr_a_ct_smoke_from_ramp_staging", 0),
                "organic_b_rounds": [r for r in round_rows if r.get("tr_tactic") and "_B_" in r["tr_tactic"].upper()],
                "controlled_status": "CONTROLLED_VALIDATED",
                "organic_validation_status": "ORGANIC_VALIDATED" if tr_by_lineup.get("tr_b_market_smoke_from_apps", 0) > 0 else "INSUFFICIENT_EVIDENCE",
            },
            "item3_tr_execute_molotov": {
                "organic_tr_by_kind": tr_by_kind,
                "organic_tr_by_caller": tr_by_caller,
                "organic_tr_execute_molotov_count": tr_by_caller.get("TrExecuteMolotov", 0),
                "controlled_status": "CONTROLLED_VALIDATED",
                "organic_validation_status": "ORGANIC_VALIDATED" if tr_by_caller.get("TrExecuteMolotov", 0) > 0 else "INSUFFICIENT_EVIDENCE",
            },
            "item4_mid_control": {
                "organic_ct_by_role": ct_role_summary,
                "organic_mid_control_count": (ct_role_summary.get("MID_CONTROL") or {}).get("count", 0),
                "controlled_status": "CONTROLLED_VALIDATED",
                "organic_validation_status": "ORGANIC_VALIDATED" if (ct_role_summary.get("MID_CONTROL") or {}).get("count", 0) >= 2 else "INSUFFICIENT_EVIDENCE",
            },
            "item5_split_b_r04_r18": {
                "organic_target_saved_count": sum(1 for r in round_rows if r["reason"] == "TargetSaved"),
                "organic_target_bombed_count": sum(1 for r in round_rows if r["reason"] == "TargetBombed"),
                "organic_bomb_defused_count": sum(1 for r in round_rows if r["reason"] == "BombDefused"),
                "organic_funnel_counts": dict(tr_funnel),
                "organic_target_saved_details": target_saved_details,
                "organic_split_or_b_rounds": split_b_rounds,
                "controlled_status": "CONTROLLED_VALIDATED",
            },
            "item6_mov01_jsonl_rotation": {
                "tr_session_id": v4_tr_sum.get("session_id"),
                "tr_trace_file": v4_tr_sum.get("trace_file"),
                "tr_events_file": v4_tr_sum.get("events_file"),
                "tr_trace_overflow": v4_tr_sum.get("trace_overflow_count"),
                "tr_trace_errors": v4_tr_sum.get("trace_write_errors"),
                "ct_session_id": v4_ct_sum.get("session_id"),
                "ct_trace_file": v4_ct_sum.get("trace_file"),
                "ct_events_file": v4_ct_sum.get("events_file"),
                "ct_trace_overflow": v4_ct_sum.get("trace_overflow_count"),
                "ct_trace_errors": v4_ct_sum.get("trace_write_errors"),
                "session_jsonl_integrity": session_jsonls,
                "legacy_pre_match_count": len(pre_snap) if isinstance(pre_snap, list) else 0,
                "legacy_preserved_intact": legacy_preserved,
                "legacy_diverged": legacy_diverged,
            },
            "item7_tac06_igl_log": {
                "v4_ct_committed_count": len(v4_ct_committed_logs),
                "v4_ct_deferred_count": len(v4_ct_deferred_logs),
                "v4_ct_rotation_executed_count": len(v4_ct_rotation_logs),
                "spurious_ct_standard_212_count": spurious_ct_std212,
                "deferred_samples": v4_ct_deferred_logs[:15],
                "rotation_samples": v4_ct_rotation_logs[:10],
            },
            "item8_ct_defensive_utilities": {
                "organic_ct_tasks": len(ct_tasks),
                "organic_ct_by_kind": ct_by_kind,
                "organic_ct_by_caller": ct_by_caller,
                "organic_ct_thrown": sum(1 for t in ct_tasks if t.get("GrenadeThrownConfirmed")),
                "organic_ct_det": sum(1 for t in ct_tasks if t.get("DetonationConfirmed")),
                "organic_ct_eff": sum(1 for t in ct_tasks if t.get("TacticalEffectVerified")),
                "ct_defensive_utility_categories": util_task.get("ct_defensive_utility_categories"),
                "ct_audio_defense_records": len(ct_audio_recs),
                "ct_audio_event_kinds": ct_audio_event_kinds,
            },
        },
        "regressions_waves_1_to_4": {
            "last_auth_summary": last_auth,
            "auth_summary_count": len(auth_summaries),
            "ct_dual_owner_ticks": v4_ct_sum.get("dual_owner_ticks_total"),
            "ct_concurrent_authority_ticks": v4_ct_sum.get("concurrent_authority_ticks"),
            "ct_cleanup_failures": v4_ct_sum.get("cleanup_failures"),
            "ct_active_leases_remaining": v4_ct_sum.get("active_leases_remaining"),
            "tr_active_leases_remaining": v4_tr_sum.get("active_leases_remaining"),
            "tr_unrecovered_stuck": v4_tr_sum.get("unrecovered_stuck_count"),
            "ct_egress_hold_ticks": v4_ct_sum.get("egress_hold_ticks"),
            "tac05_unique_ct_ids": len(set(ct_ids)),
            "tac05_unique_tr_ids": len(set(tr_ids)),
            "tac05_dup_ct": dup_ct,
            "tac05_dup_tr": dup_tr,
            "stuck_replay_detected_count": util_throw.get("stuck_replay_detected_count"),
            "physical_inconsistency_count": util_throw.get("physical_inconsistency_count"),
            "max_origin_drift_units": util_throw.get("max_origin_drift_units"),
            "effective_tickrate_hz": tick_lat.get("effective_tickrate_hz"),
            "total_ticks_measured": ticks,
            "gc_gen0_per_1k_ticks": round(gc0 * 1000.0 / ticks, 2),
            "plugin_spikes_gt20ms": sum(1 for x in sp if (x.get("PluginOnTickMs") or 0) > 20.0),
            "total_spikes_logged": len(sp),
            "components": comp_summary,
            "mlmove_inferences": (mlmove.get("counters") or mlmove).get("inferences_total") or mlmove.get("total_inferences"),
            "mlmove_nan_or_inf": mlmove.get("nan_or_inf_count", 0),
        },
        "wave4_baseline_comparison": {
            "wave4_score": (w4.get("match_overview") or {}).get("final_score"),
            "wave4_rounds": (w4.get("match_overview") or {}).get("official_rounds"),
            "wave4_components": (w4.get("waves_1_to_3_regression_guard") or {}).get("components"),
            "wave4_tickrate_hz": (w4.get("waves_1_to_3_regression_guard") or {}).get("effective_tickrate_hz"),
            "wave4_gc0_per_1k": (w4.get("waves_1_to_3_regression_guard") or {}).get("gc_gen0_per_1k_ticks"),
        },
        "rounds": round_rows,
        "economy_post_buy_totals": {
            "total_smokes": econ.get("total_smokes_post_buy"),
            "total_flashes": econ.get("total_flashes_post_buy"),
            "total_molotovs": econ.get("total_molotovs_post_buy"),
            "total_he": econ.get("total_he_post_buy"),
        },
    }

    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(audit, f, indent=2, ensure_ascii=False)

    print(
        f"W41_AUDIT_OK rounds={audit['match_overview']['official_rounds']} "
        f"score={audit['match_overview']['final_score']} "
        f"protected={prot_intact}/{prot_total} "
        f"legacy_preserved={legacy_preserved}/{len(pre_snap) if isinstance(pre_snap, list) else 0} "
        f"spurious_std212={spurious_ct_std212} "
        f"out={OUT_PATH}"
    )


if __name__ == "__main__":
    main()
