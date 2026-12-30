"""Auditoria determinística pós-partida MR12 da Onda 4.2 (CsBot)."""

from __future__ import annotations

import glob
import hashlib
import json
import os
import re
import sys
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[4]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from tools.mlmove_audit_parser import parse_mlmove_audit

BASE_DIR = REPO_ROOT / "reports" / "melhorias_pro" / "melhoria_pro_v3" / "wave4_2_functional_closure"
CTRL_DIR = BASE_DIR / "controlled"
MATCH_DIR = BASE_DIR / "match_mr12"
BASELINE_MANIFEST = BASE_DIR / "baseline_manifest.json"
WAVE4_1_AUDIT = REPO_ROOT / "reports" / "melhorias_pro" / "melhoria_pro_v3" / "wave4_1_residual_closure" / "wave4_1_match_audit.json"
LOCAL_DLL = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
SERVER_DIR = Path(r"E:\CS2_AI_Server")
SERVER_DLL = SERVER_DIR / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager" / "CsBotManager.dll"
SERVER_LOGS_DIR = SERVER_DIR / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager" / "logs"
OUT_PATH = BASE_DIR / "wave4_2_match_audit.json"


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def latest_by_prefix(folder: Path) -> dict[str, Path]:
    res: dict[str, Path] = {}
    for p in sorted(folder.glob("*.json")):
        pref = re.sub(r"_\d{8}_\d{6}\.json$", ".json", p.name)
        res[pref] = p
    return res


def load_json(path: Path | None):
    if path is None or not path.is_file():
        return None
    with path.open("r", encoding="utf-8-sig", errors="replace") as f:
        return json.load(f)


def check_jsonl(path: Path) -> dict:
    if not path.is_file():
        return {"exists": False, "size_bytes": 0, "has_bom": False, "lines": 0, "invalid_json_lines": 0}
    raw = path.read_bytes()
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
        "file": path.name,
        "size_bytes": len(raw),
        "has_bom": has_bom,
        "lines": lines,
        "invalid_json_lines": bad,
    }


def pct(vals: list[float], p: float) -> float | None:
    if not vals:
        return None
    s = sorted(vals)
    idx = min(len(s) - 1, int(round((p / 100.0) * (len(s) - 1))))
    return round(s[idx], 3)


def main() -> int:
    files = latest_by_prefix(MATCH_DIR)
    manifest = load_json(files.get("artifacts_manifest.json")) or {}
    runner_term = load_json(files.get("runner_termination_report.json")) or {}
    baseline = load_json(BASELINE_MANIFEST) or {}
    w41 = load_json(WAVE4_1_AUDIT) or {}

    ctrl_w42 = load_json(CTRL_DIR / "wave4_2_functional_report.json") or {}
    ctrl_flash_r1 = load_json(CTRL_DIR / "wave4_flash_suite_run1_report.json") or {}
    ctrl_flash_r2 = load_json(CTRL_DIR / "wave4_flash_suite_report.json") or {}
    ctrl_fg = load_json(CTRL_DIR / "functional_gaps_report.json") or {}

    v4_auth = load_json(files.get("positioning_v4_authority_audit.json")) or {}
    v4_ct_sum = load_json(files.get("positioning_v4_ct_full_team_summary.json")) or {}
    v4_tr_sum = load_json(files.get("positioning_v4_full_route_summary.json")) or {}
    util_task = load_json(files.get("utility_task_audit.json")) or {}
    util_throw = load_json(files.get("utility_throw_audit.json")) or {}
    flash_ctx = load_json(files.get("flash_safety_contextual_audit.json")) or {}
    ct_audio = load_json(files.get("ct_audio_defense_audit.json")) or {}
    weap_auth = load_json(files.get("weapon_authority_audit.json")) or {}
    mlmove_raw = load_json(files.get("mlmove_audit_on.json"))
    if mlmove_raw is None:
        mlmove_raw = load_json(files.get("mlmove_latency_audit.json"))
    mlmove_parsed = parse_mlmove_audit(mlmove_raw)
    tick_lat = load_json(files.get("server_tick_latency_audit.json")) or {}
    comp_lat = load_json(files.get("csbot_component_latency_audit.json")) or {}
    econ = load_json(files.get("economy_audit.json")) or {}
    pre_snap = load_json(MATCH_DIR / "pre_match_jsonl_snapshot.json") or []

    # 1. Protected and prior artifacts integrity (16/16)
    prot_results = {}
    prot_intact = 0
    prot_total = 0
    for name, info in (baseline.get("protected_and_prior_artifacts") or {}).items():
        prot_total += 1
        p = Path(info.get("path", ""))
        exp_sha = (info.get("sha256") or "").lower()
        exists = p.is_file()
        cur_sha = sha256_file(p) if exists else None
        ok = exists and cur_sha == exp_sha
        if ok:
            prot_intact += 1
        prot_results[name] = {
            "exists": exists,
            "expected_sha256": exp_sha,
            "current_sha256": cur_sha,
            "intact": ok,
        }

    # 2. DLL parity
    local_dll_sha = sha256_file(LOCAL_DLL) if LOCAL_DLL.is_file() else None
    server_dll_sha = sha256_file(SERVER_DLL) if SERVER_DLL.is_file() else None
    deploy_parity = bool(local_dll_sha and server_dll_sha and local_dll_sha == server_dll_sha)

    # 3. Session-scoped JSONL integrity + legacy preservation
    session_jsonls = {p.name: check_jsonl(p) for p in sorted(MATCH_DIR.glob("*.jsonl"))}
    legacy_preserved = 0
    legacy_diverged = []
    if isinstance(pre_snap, list):
        for row in pre_snap:
            fp = SERVER_LOGS_DIR / row["name"]
            if not fp.is_file():
                legacy_diverged.append({"name": row["name"], "reason": "missing"})
            else:
                cur_sha = sha256_file(fp)
                if cur_sha == row["sha256"] and fp.stat().st_size == row["size_bytes"]:
                    legacy_preserved += 1
                else:
                    legacy_diverged.append({
                        "name": row["name"],
                        "reason": "mutated",
                        "before": row["sha256"],
                        "after": cur_sha,
                    })

    # 4. Parse debug_match_*.md
    mds = sorted(MATCH_DIR.glob("debug_match_*.md"), key=lambda p: p.stat().st_size)
    md_path = mds[-1] if mds else None
    round_rows, ct_ids, tr_ids, dup_ct, dup_tr, auth_summaries = [], [], [], [], [], []
    exc_md = 0
    has_end_marker = False
    final_score_parsed = None
    tr_recovery_exhausted_lines = []
    if md_path and md_path.is_file():
        txt = md_path.read_text(encoding="utf-8", errors="replace")
        has_end_marker = "[FIM_PARTIDA]" in txt
        exc_md = len(re.findall(r"\b(NullReferenceException|Unhandled exception|AccessViolation|FATAL)\b", txt))
        tr_recovery_exhausted_lines = re.findall(r"[^\r\n]*V4_RECOVERY_BUDGET_EXHAUSTED[^\r\n]*", txt)
        for m in re.finditer(r"AUTH_SUMMARY[^\r\n]*?(round=\d+[^\r\n`]*)", txt):
            kv = dict(re.findall(r"([a-z_]+)=(\d+)", m.group(1)))
            if kv:
                parsed = {k: int(v) for k, v in kv.items()}
                sw = re.search(r"sup_writers=\[([^\]]*)\]", m.group(1))
                if sw:
                    parsed["sup_writers"] = sw.group(1)
                auth_summaries.append(parsed)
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
            round_rows.append({
                "round": rnum,
                "ct_decision_id": ct_id,
                "ct_tactic": ct_tac_m.group(1) if ct_tac_m else None,
                "tr_decision_id": tr_id,
                "tr_tactic": tr_tac_m.group(1) if tr_tac_m else None,
                "winner": fim_m.group(1).strip() if fim_m else None,
                "reason": fim_m.group(2).strip() if fim_m else None,
            })

    # 5. Parse server_stdout.log
    stdout_path = MATCH_DIR / "server_stdout.log"
    exc_out = 0
    v4_ct_deferred_logs = []
    v4_ct_committed_logs = []
    v4_ct_rotation_logs = []
    match_flag_stdout = []
    if stdout_path.is_file():
        stxt = stdout_path.read_text(encoding="utf-8", errors="replace")
        exc_out = len(re.findall(r"\b(NullReferenceException|Unhandled exception|AccessViolation|FATAL)\b", stxt))
        v4_ct_deferred_logs = re.findall(r"\[V4_CT_DEFERRED_TO_IGL\][^\r\n]*", stxt)
        v4_ct_committed_logs = re.findall(r"\[V4_CT_PLAN_COMMITTED\][^\r\n]*", stxt)
        v4_ct_rotation_logs = re.findall(r"\[V4_CT_ROTATION_EXECUTED\][^\r\n]*", stxt)
        match_flag_stdout = re.findall(r"\[MATCH_COMPLETED_FLAG\][^\r\n]*", stxt)

    # 6. Tracks by CT role (MID_CONTROL focus)
    tracks = v4_auth.get("bot_tracks") or []
    ct_tracks = [t for t in tracks if str(t.get("Team", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]
    by_role = defaultdict(lambda: {"count": 0, "arrived": 0, "held": 0, "dists": [], "elapsed": [], "statuses": Counter()})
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
            "arrival_statuses": dict(st["statuses"]),
        }
        for role, st in sorted(by_role.items())
    }

    # 7. Utilities & CT audio diagnostics
    tasks = util_task.get("tasks") or []
    tr_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("T", "TR", "TERRORIST", "2")]
    ct_tasks = [t for t in tasks if str(t.get("Side", "")).upper() in ("CT", "COUNTERTERRORIST", "3")]
    flash_recs = flash_ctx.get("records") or []
    max_ally_blind = max(((t.get("MaxAllyBlindDuration") or 0.0) for t in tasks), default=0.0)

    ct_audio_recs = ct_audio.get("records") or ct_audio.get("events") or []
    ct_audio_event_kinds = dict(Counter(str(r.get("EventKind") or r.get("event_kind") or "") for r in ct_audio_recs if isinstance(r, dict)))
    grenade_diag_by_status = ct_audio.get("grenade_audio_diagnostics_by_status") or {}
    grenade_diag_records = ct_audio.get("grenade_audio_records") or []

    # 8. Hidden enemy coordinate leak check on CT audio cues (static anchors only)
    hidden_enemy_coords_exposed = bool(ct_audio.get("hidden_enemy_coordinates_exposed", False))

    # 9. Latency comparison vs Wave 4.1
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
    w41_comps = (w41.get("regressions_waves_1_to_4") or {}).get("components") or {}
    ontick_p99 = (comp_summary.get("OnTick_Total") or {}).get("p99_ms")
    arb_p99 = (comp_summary.get("MovementArbitrator_ResolveAndApply") or {}).get("p99_ms")
    w41_ontick_p99 = (w41_comps.get("OnTick_Total") or {}).get("p99_ms")
    w41_arb_p99 = (w41_comps.get("MovementArbitrator_ResolveAndApply") or {}).get("p99_ms")
    sp = tick_lat.get("recent_spikes_over_24ms_or_gc2") or []
    ticks = tick_lat.get("total_ticks_measured") or 0
    gc0 = (tick_lat.get("gc_and_memory") or {}).get("gc_gen0_collections") or 0
    last_auth = auth_summaries[-1] if auth_summaries else None

    # 10. Extract 5 TR V4 recovery exhausted records + combine MID_CONTROL/WINDOW_CONTROL
    tr_ev_files = sorted(MATCH_DIR.glob("positioning_v4_full_route_events_*.jsonl"))
    tr_trace_files = sorted(MATCH_DIR.glob("positioning_v4_tick_trace_*.jsonl"))
    tr_exhausted_events = []
    exhausted_lookup: dict[tuple[int, int], dict] = {}
    if tr_ev_files:
        for line in tr_ev_files[-1].read_text(encoding="utf-8", errors="replace").splitlines():
            try:
                d = json.loads(line)
            except Exception:
                continue
            det = d.get("details") or {}
            if det.get("reason") == "V4_RECOVERY_BUDGET_EXHAUSTED":
                r_id = d.get("round_id")
                tk = d.get("tick")
                rec = {
                    "round": r_id,
                    "tick": tk,
                    "plan_id": det.get("plan_id"),
                    "cleanup_completed": det.get("cleanup_completed"),
                    "suppression_leases_remaining": det.get("suppression_leases_remaining"),
                }
                tr_exhausted_events.append(rec)
                if r_id is not None and tk is not None:
                    exhausted_lookup[(int(r_id), int(tk))] = rec
    if tr_trace_files and exhausted_lookup:
        for line in tr_trace_files[-1].read_text(encoding="utf-8", errors="replace").splitlines():
            try:
                d = json.loads(line)
            except Exception:
                continue
            key = (d.get("round_id"), d.get("tick"))
            if key in exhausted_lookup:
                rec = exhausted_lookup[key]
                rec["bot_slot"] = d.get("bot_slot")
                rec["phase"] = d.get("phase")
                rec["area"] = d.get("current_nav_area")
                rec["portal"] = d.get("current_portal")
                rec["position"] = d.get("current_position")
                rec["stuck_classification"] = d.get("stuck_classification")

    # Classify rotated V4 legacy files vs append-only non-rotated streams
    rotated_v4_diverged = [x for x in legacy_diverged if "_match_" in x["name"]]
    append_only_non_rotated_grew = [x for x in legacy_diverged if "_match_" not in x["name"]]
    rotated_v4_legacy_preserved = sum(
        1 for row in (pre_snap if isinstance(pre_snap, list) else [])
        if "_match_" in row["name"] and row["name"] not in {x["name"] for x in rotated_v4_diverged}
    )
    rotated_v4_legacy_total = sum(
        1 for row in (pre_snap if isinstance(pre_snap, list) else [])
        if "_match_" in row["name"]
    )

    mid_role_keys = [k for k in ("MID_CONTROL", "WINDOW_CONTROL") if k in ct_role_summary]
    mid_or_window_summary = {
        "roles_observed": mid_role_keys,
        "count": sum(ct_role_summary[k]["count"] for k in mid_role_keys),
        "arrived": sum(ct_role_summary[k]["arrived"] for k in mid_role_keys),
        "held": sum(ct_role_summary[k]["held"] for k in mid_role_keys),
        "by_role": {k: ct_role_summary[k] for k in mid_role_keys},
    }

    # 11. Gates 1..9 evaluation
    init_flags = v4_auth.get("initial_flags") or {}
    v4_flags_ok = bool(
        init_flags.get("TR_IsFullRouteTrTwoBotActive")
        and init_flags.get("CT_IsCtFullTeamActive")
        and init_flags.get("CT_IsCtPhysicalControlActive")
    )
    mlmove_ok = (
        mlmove_parsed.get("inferences_status") == "OK"
        and (mlmove_parsed.get("total_inferences") or 0) > 0
        and mlmove_parsed.get("nan_status") == "OK"
        and mlmove_parsed.get("nan_or_inf_count") == 0
    )
    match_term_ok = bool(
        runner_term.get("terminated_naturally")
        and runner_term.get("match_completed_flag_present")
        and not runner_term.get("second_match_started")
        and runner_term.get("running_dedicated_after_stop") == 0
    )
    jsonl_ok = (
        all(v.get("invalid_json_lines", 0) == 0 and not v.get("has_bom", False) for v in session_jsonls.values())
        and len(legacy_diverged) == 0
    )
    ct_audio_ok = (
        not hidden_enemy_coords_exposed
        and (ct_audio_event_kinds.get("GrenadeDetonation", 0) > 0 or len(grenade_diag_records) > 0)
    )
    tr_stuck_val = v4_tr_sum.get("unrecovered_stuck_count")
    gates = {
        "gate1_protected_and_deploy_parity": (prot_intact == prot_total and prot_total == 16 and deploy_parity),
        "gate2_controlled_w42_12_of_12": (ctrl_w42.get("passed_scenarios") == 12 and ctrl_w42.get("total_scenarios") == 12),
        "gate3_controlled_flash_repeatability_2x_4_of_4": (
            ctrl_flash_r1.get("passed_scenarios") == 4 and ctrl_flash_r1.get("total_scenarios") == 4
            and ctrl_flash_r2.get("passed_scenarios") == 4 and ctrl_flash_r2.get("total_scenarios") == 4
        ),
        "gate4_controlled_functional_gaps_24_of_24": (ctrl_fg.get("passed_scenarios") == 24 and ctrl_fg.get("total_scenarios") == 24),
        "gate5_mr12_v4_flags_and_natural_termination": (v4_flags_ok and match_term_ok and exc_md == 0 and exc_out == 0),
        "gate6_mlmove_strict_audit_no_nan": mlmove_ok,
        "gate7_tr_v4_unrecovered_stuck_zero": (tr_stuck_val == 0),
        "gate8_ct_audio_grenade_diagnostics_and_no_leak": ct_audio_ok,
        "gate9_jsonl_rotation_and_legacy_preserved": jsonl_ok,
    }
    all_gates_pass = all(gates.values())
    auth03_ok = bool(weap_auth) and v4_ct_sum.get("suppressed_weapon_writes_count") == 0
    latency_present = ontick_p99 is not None and arb_p99 is not None

    # Honest verdict determination
    if all_gates_pass:
        verdict = "WAVE4_2_AUTOMATED_PASS"
    elif (
        gates["gate1_protected_and_deploy_parity"]
        and gates["gate2_controlled_w42_12_of_12"]
        and gates["gate3_controlled_flash_repeatability_2x_4_of_4"]
        and gates["gate4_controlled_functional_gaps_24_of_24"]
        and gates["gate6_mlmove_strict_audit_no_nan"]
        and gates["gate8_ct_audio_grenade_diagnostics_and_no_leak"]
        and auth03_ok
        and latency_present
        and v4_flags_ok
        and exc_md == 0
        and exc_out == 0
        and len(rotated_v4_diverged) == 0
    ):
        verdict = "WAVE4_2_PARTIAL"
    else:
        verdict = "WAVE4_2_BLOCKED"

    audit = {
        "schema": "csbot.wave4_2_functional_closure.match_audit.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "human_approved": False,
        "verdict": verdict,
        "gates": gates,
        "build_and_deploy": {
            "local_dll_sha256": local_dll_sha,
            "server_dll_sha256": server_dll_sha,
            "tick_audit_build_dll_sha256": tick_lat.get("build_dll_sha256"),
            "deploy_parity": deploy_parity,
        },
        "protected_and_prior_integrity": {
            "intact_count": prot_intact,
            "total_count": prot_total,
            "all_intact": prot_intact == prot_total,
            "artifacts": prot_results,
        },
        "controlled_suites": {
            "wave4_2_functional_suite": {
                "passed": ctrl_w42.get("passed_scenarios"),
                "total": ctrl_w42.get("total_scenarios"),
                "sha256": sha256_file(CTRL_DIR / "wave4_2_functional_report.json") if (CTRL_DIR / "wave4_2_functional_report.json").is_file() else None,
            },
            "wave4_flash_suite_run1": {
                "passed": ctrl_flash_r1.get("passed_scenarios"),
                "total": ctrl_flash_r1.get("total_scenarios"),
                "sha256": sha256_file(CTRL_DIR / "wave4_flash_suite_run1_report.json") if (CTRL_DIR / "wave4_flash_suite_run1_report.json").is_file() else None,
            },
            "wave4_flash_suite_run2": {
                "passed": ctrl_flash_r2.get("passed_scenarios"),
                "total": ctrl_flash_r2.get("total_scenarios"),
                "sha256": sha256_file(CTRL_DIR / "wave4_flash_suite_report.json") if (CTRL_DIR / "wave4_flash_suite_report.json").is_file() else None,
            },
            "functional_gaps": {
                "passed": ctrl_fg.get("passed_scenarios"),
                "total": ctrl_fg.get("total_scenarios"),
                "sha256": sha256_file(CTRL_DIR / "functional_gaps_report.json") if (CTRL_DIR / "functional_gaps_report.json").is_file() else None,
            },
        },
        "match_overview": {
            "match_id": runner_term.get("match_id") or manifest.get("match_id"),
            "official_rounds": len(round_rows),
            "runner_official_rounds": runner_term.get("official_rounds"),
            "final_score": final_score_parsed or manifest.get("final_score"),
            "has_match_end_marker": has_end_marker,
            "match_completed_flag_present": runner_term.get("match_completed_flag_present"),
            "termination_signal": runner_term.get("termination_signal"),
            "terminated_naturally": runner_term.get("terminated_naturally"),
            "second_match_started": runner_term.get("second_match_started"),
            "running_dedicated_after_stop": runner_term.get("running_dedicated_after_stop"),
            "elapsed_sec": runner_term.get("elapsed_sec"),
            "v4_env_flags": runner_term.get("v4_env_flags"),
            "v4_initial_flags": init_flags,
            "debug_match_file": md_path.name if md_path else None,
            "match_flag_stdout_lines": match_flag_stdout,
            "by_winner": dict(Counter(r["winner"] for r in round_rows if r["winner"])),
            "by_reason": dict(Counter(r["reason"] for r in round_rows if r["reason"])),
            "exceptions_in_debug_md": exc_md,
            "exceptions_in_stdout": exc_out,
        },
        "wave4_2_items": {
            "item1_w4f2_antiflash": {
                "run1_detail": next((s.get("Summary") for s in (ctrl_flash_r1.get("scenarios") or []) if s.get("ScenarioId", "").startswith("W4F2")), None),
                "run2_detail": next((s.get("Summary") for s in (ctrl_flash_r2.get("scenarios") or []) if s.get("ScenarioId", "").startswith("W4F2")), None),
                "organic_flash_contextual_count": len(flash_recs),
                "organic_max_ally_blind_s": round(max_ally_blind, 3),
                "organic_policy_false_negatives": (flash_ctx.get("flash_safety_policy") or {}).get("false_negatives_total"),
            },
            "item2_mov01_tr_v4": {
                "tr_plans_committed": v4_tr_sum.get("plans_committed"),
                "tr_plans_completed": v4_tr_sum.get("plans_completed"),
                "tr_plans_cancelled": v4_tr_sum.get("plans_cancelled"),
                "tr_unrecovered_stuck_count": tr_stuck_val,
                "tr_recovery_exhausted_lines_count": len(tr_recovery_exhausted_lines),
                "tr_recovery_exhausted_events": tr_exhausted_events,
                "tr_active_leases_remaining": v4_tr_sum.get("active_leases_remaining"),
                "tr_suppressed_weapon_writes_count": v4_tr_sum.get("suppressed_weapon_writes_count"),
            },
            "item3_tac01_mid_control": {
                "ct_plans_committed": v4_ct_sum.get("plans_committed"),
                "ct_plans_completed": v4_ct_sum.get("plans_completed"),
                "ct_v4_committed_stdout_count": len(v4_ct_committed_logs),
                "ct_v4_deferred_stdout_count": len(v4_ct_deferred_logs),
                "ct_v4_rotation_stdout_count": len(v4_ct_rotation_logs),
                "ct_by_role": ct_role_summary,
                "mid_control_summary": ct_role_summary.get("MID_CONTROL"),
                "mid_or_window_control_summary": mid_or_window_summary,
                "ct_dual_owner_ticks": v4_ct_sum.get("dual_owner_ticks_total"),
                "ct_active_leases_remaining": v4_ct_sum.get("active_leases_remaining"),
                "ct_cleanup_failures": v4_ct_sum.get("cleanup_failures"),
            },
            "item4_ct_audio_grenade_detonation": {
                "ct_audio_records_count": len(ct_audio_recs),
                "ct_audio_event_kinds": ct_audio_event_kinds,
                "grenade_audio_diagnostics_by_status": grenade_diag_by_status,
                "grenade_audio_records_count": len(grenade_diag_records),
                "hidden_enemy_coordinates_exposed": hidden_enemy_coords_exposed,
            },
            "item5_auth03_weapon_authority": {
                "last_auth_summary": last_auth,
                "weapon_authority_audit_present": bool(weap_auth),
                "write_attempts_authorized": weap_auth.get("write_attempts_authorized"),
                "write_attempts_suppressed": weap_auth.get("write_attempts_suppressed"),
                "combat_emergencies_authorized": weap_auth.get("combat_emergencies_authorized"),
                "recent_suppressions_count": len(weap_auth.get("recent_suppressions") or []),
                "recent_suppressions_sample": (weap_auth.get("recent_suppressions") or [])[:10],
                "ct_suppressed_weapon_writes_count": v4_ct_sum.get("suppressed_weapon_writes_count"),
            },
            "item6_match_termination": {
                "terminated_naturally": runner_term.get("terminated_naturally"),
                "termination_signal": runner_term.get("termination_signal"),
                "match_completed_flag_present": runner_term.get("match_completed_flag_present"),
                "match_completed_flag_payload": runner_term.get("match_completed_flag_payload"),
                "second_match_started": runner_term.get("second_match_started"),
                "running_dedicated_after_stop": runner_term.get("running_dedicated_after_stop"),
            },
            "item7_mlmove_strict_parser": mlmove_parsed,
        },
        "jsonl_rotation_and_legacy": {
            "tr_session_id": v4_tr_sum.get("session_id"),
            "tr_trace_file": v4_tr_sum.get("trace_file"),
            "ct_session_id": v4_ct_sum.get("session_id"),
            "ct_trace_file": v4_ct_sum.get("trace_file"),
            "tr_trace_overflow": v4_tr_sum.get("trace_overflow_count"),
            "ct_trace_overflow": v4_ct_sum.get("trace_overflow_count"),
            "session_jsonls": session_jsonls,
            "legacy_pre_match_count": len(pre_snap) if isinstance(pre_snap, list) else 0,
            "legacy_preserved_intact": legacy_preserved,
            "rotated_v4_legacy_preserved": rotated_v4_legacy_preserved,
            "rotated_v4_legacy_total": rotated_v4_legacy_total,
            "rotated_v4_diverged": rotated_v4_diverged,
            "append_only_non_rotated_streams_grew": append_only_non_rotated_grew,
            "legacy_diverged": legacy_diverged,
        },
        "utilities_and_economy": {
            "tr_tasks": len(tr_tasks),
            "ct_tasks": len(ct_tasks),
            "tr_by_kind": dict(Counter(str(t.get("UtilityKind") or "") for t in tr_tasks)),
            "ct_by_kind": dict(Counter(str(t.get("UtilityKind") or "") for t in ct_tasks)),
            "stuck_replay_detected_count": util_throw.get("stuck_replay_detected_count"),
            "physical_inconsistency_count": util_throw.get("physical_inconsistency_count"),
            "max_origin_drift_units": util_throw.get("max_origin_drift_units"),
            "total_smokes_post_buy": econ.get("total_smokes_post_buy"),
            "total_flashes_post_buy": econ.get("total_flashes_post_buy"),
            "total_molotovs_post_buy": econ.get("total_molotovs_post_buy"),
            "total_he_post_buy": econ.get("total_he_post_buy"),
        },
        "tac05_and_latency": {
            "tac05_unique_ct_ids": len(set(ct_ids)),
            "tac05_unique_tr_ids": len(set(tr_ids)),
            "tac05_dup_ct": dup_ct,
            "tac05_dup_tr": dup_tr,
            "effective_tickrate_hz": tick_lat.get("effective_tickrate_hz"),
            "total_ticks_measured": ticks,
            "gc_gen0_per_1k_ticks": round(gc0 * 1000.0 / ticks, 2) if ticks > 0 else None,
            "plugin_spikes_gt20ms": sum(1 for x in sp if (x.get("PluginOnTickMs") or 0) > 20.0),
            "total_spikes_logged": len(sp),
            "components": comp_summary,
            "vs_wave4_1_baseline": {
                "ontick_p99_ms": ontick_p99,
                "wave4_1_ontick_p99_ms": w41_ontick_p99,
                "arb_p99_ms": arb_p99,
                "wave4_1_arb_p99_ms": w41_arb_p99,
            },
        },
        "rounds": round_rows,
    }

    OUT_PATH.write_text(json.dumps(audit, indent=2, ensure_ascii=False), encoding="utf-8")
    print(
        f"W42_AUDIT_OK verdict={verdict} rounds={len(round_rows)} score={audit['match_overview']['final_score']} "
        f"protected={prot_intact}/{prot_total} parity={deploy_parity} "
        f"mlmove={mlmove_parsed.get('total_inferences')}({mlmove_parsed.get('inferences_status')}) "
        f"tr_stuck={tr_stuck_val} ct_plans={v4_ct_sum.get('plans_committed')} "
        f"gren_det={ct_audio_event_kinds.get('GrenadeDetonation', 0)} flag={runner_term.get('match_completed_flag_present')} "
        f"legacy={legacy_preserved}/{len(pre_snap) if isinstance(pre_snap, list) else 0} "
        f"out={OUT_PATH.relative_to(REPO_ROOT).as_posix()}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
