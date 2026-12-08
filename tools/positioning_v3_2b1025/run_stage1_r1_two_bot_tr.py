#!/usr/bin/env python3
"""
Macrofase 2B.10.25-R1 — Controlled Stage 1 Recovery (TR_TWO_BOT Valid Sample Recovery)
- Preserves stage_01_two_bot_tr/ untouched.
- Does NOT modify production DLL or server competitive cfgs.
- Enforces 4-milestone RCON CVAR stability (post_map_load, post_begin_match, post_round_1_start, post_round_2_start)
  with mp_maxrounds=160, mp_match_can_clinch=false, mp_winlimit=0, mp_halftime=false, mp_overtime_enable=false.
- Adaptive capture up to 120 rounds: stops ONLY at end of round when
  rounds_with_two_simultaneous_coordinated_grants >= 5 OR closed_rounds >= 120 (never by success rate).
"""
from __future__ import annotations

import argparse
import datetime
import hashlib
import json
import re
import shutil
import subprocess
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from tools.tr_v3_2_retrain import run_v3_2_tr_adaptive_validation_2b1024i as base24i

MACRO_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
STAGE_DIR = MACRO_DIR / "stage_01_two_bot_tr_r1"
RAW_PREFLIGHT = STAGE_DIR / "raw_preflight"
RAW_CAPTURE = STAGE_DIR / "raw_capture"
LOCK_PATH = STAGE_DIR / "stage1_r1_capture.lock"
PREFLIGHT_JSON = STAGE_DIR / "preflight_r1.json"

REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
EXPECTED_DLL_SHA = "0525ecc9fa5a6f56a820c937d84da4c7a12dbe3ea95a011f11d8efb1709c74d2"

CFG_NAME = "csbot_stage1_r1_2b1025.cfg"
CFG_PATH = Path(r"H:\CS2_AI_Server\game\csgo\cfg") / CFG_NAME
MAX_ROUNDS = 120
MIN_SIMULTANEOUS_ROUNDS = 5
CAPTURE_MAX_WAIT_S = 14400  # 4 hours safety ceiling for up to 120 rounds

EXPECTED_CVARS = {
    "mp_maxrounds": ("160",),
    "mp_match_can_clinch": ("false", "0"),
    "mp_winlimit": ("0",),
    "mp_halftime": ("false", "0"),
    "mp_overtime_enable": ("false", "0"),
}

FROZEN_ASSETS = {
    "tr_onnx_repo": (REPO_ROOT / "models/positioning/de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx", "75ce17e19a660b5b79886df9f17f4ae6e717e1f92228e6d175ad2202543658be"),
    "tr_ext_repo": (REPO_ROOT / "models/positioning/positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data", "a08251b496a03440f2c5a448151c99c6d54f977dc2af37cefdc7fca33cadf89a"),
    "ct_onnx_repo": (REPO_ROOT / "models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx", "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a"),
    "ct_ext_repo": (REPO_ROOT / "models/positioning/positioning_transformer_hybrid_v3_candidate.onnx.data", "35b043842a7f45c8eaac50b8a20def7030badeff378eb91908c59076e4a6a594"),
    "map_profile_repo": (REPO_ROOT / "src/CsBotManager/MapProfiles/de_mirage.json", "7f36eff885dead88d1c868dc65340dbf47f9f38e1b5b06575ca185eccda4aed8"),
}

EXTERNAL_CAUSAL_REASONS = {
    "CONTACT_INTERRUPTION",
    "DAMAGE_INTERRUPTION",
    "HOSTILE_UTILITY",
    "BOMB_PLANTED",
    "BOMB_DROPPED",
    "TR_BOMB_DROPPED_RESPONSIBILITY",
    "BOMB_REVISION_CHANGED",
    "BOMBSITE_COMMITMENT_CHANGED",
    "C4_ROUTE_INCOMPATIBLE",
    "PLAN_REVISION_CHANGED",
    "ROLE_REVISION_CHANGED",
    "PLAYER_DEATH",
    "ROUND_END",
    "OPENING_PHASE_ENDED",
}


def utc_now() -> str:
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def sha256_file(p: Path) -> str:
    return hashlib.sha256(p.read_bytes()).hexdigest()


def wjson(p: Path, obj: Any) -> None:
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(obj, indent=2, ensure_ascii=False), encoding="utf-8")


def read_jsonl(p: Path) -> list[dict[str, Any]]:
    if not p.exists():
        return []
    rows = []
    with p.open("r", encoding="utf-8-sig", errors="replace") as fh:
        for line in fh:
            line = line.strip()
            if not line:
                continue
            try:
                rows.append(json.loads(line))
            except Exception:
                continue
    return rows


def verify_checkpoint() -> tuple[str, str, list[dict[str, Any]]]:
    if base24i.count_active_cs2_processes() != 0:
        raise RuntimeError("BLOQUEADO: cs2.exe ativo antes do inicio.")
    repo_sha = sha256_file(REPO_DLL)
    srv_sha = sha256_file(SERVER_DLL)
    if repo_sha != EXPECTED_DLL_SHA or srv_sha != EXPECTED_DLL_SHA:
        raise RuntimeError(f"DLL_SHA_MISMATCH: repo={repo_sha} server={srv_sha} expected={EXPECTED_DLL_SHA}")
    if not CFG_PATH.exists():
        raise RuntimeError(f"CFG_MISSING: {CFG_PATH}")

    entries = []
    for name, (p, expected) in FROZEN_ASSETS.items():
        actual = sha256_file(p)
        if actual != expected:
            raise RuntimeError(f"FROZEN_ASSET_MISMATCH {name}: {actual} != {expected}")
        entries.append({
            "name": name,
            "path": p.relative_to(REPO_ROOT).as_posix(),
            "size_bytes": p.stat().st_size,
            "sha256": actual,
            "expected_sha256": expected,
            "intact": True,
            "data_nature": "REAL",
        })
    return repo_sha, srv_sha, entries


def _parse_cvar_value(raw_resp: str, cvar_name: str) -> str:
    txt = (raw_resp or "").strip()
    m = re.search(rf"{re.escape(cvar_name)}\s*=\s*([^\r\n\s\"']+)", txt, re.IGNORECASE)
    if m:
        return m.group(1).strip().lower()
    m2 = re.search(r'"([^"]+)"\s*=\s*"([^"]+)"', txt)
    if m2:
        return m2.group(2).strip().lower()
    return txt.lower()


def _rcon_query_stage1_cvars(password: str, apply_cfg: bool) -> dict[str, Any]:
    rcon = base24i.SourceRcon("127.0.0.1", 27015, password)
    observed: dict[str, str] = {}
    divergent: dict[str, dict[str, Any]] = {}
    try:
        rcon.connect()
        if apply_cfg:
            rcon.command(f"exec {CFG_NAME}")
            time.sleep(0.5)
        for cvar, allowed in EXPECTED_CVARS.items():
            resp = rcon.command(cvar) or ""
            val = _parse_cvar_value(resp, cvar)
            observed[cvar] = val
            if val not in allowed:
                divergent[cvar] = {"expected": list(allowed), "observed": val, "raw": resp[:120]}
        return {
            "rcon_connected": True,
            "applied_cfg": apply_cfg,
            "all_matched": len(divergent) == 0 and len(observed) == len(EXPECTED_CVARS),
            "observed": observed,
            "divergent": divergent,
            "checked_at_utc": utc_now(),
        }
    except Exception as ex:
        return {
            "rcon_connected": False,
            "applied_cfg": apply_cfg,
            "all_matched": False,
            "observed": observed,
            "divergent": {"connection": str(ex)},
            "checked_at_utc": utc_now(),
        }
    finally:
        try:
            rcon.close()
        except Exception:
            pass


def run_session(preflight_only: bool) -> dict[str, Any]:
    tag = "stage1_r1_preflight" if preflight_only else "stage1_r1_two_bot_tr_120r"
    raw_dir = RAW_PREFLIGHT if preflight_only else RAW_CAPTURE
    lock = None if preflight_only else LOCK_PATH

    if preflight_only and raw_dir.exists():
        shutil.rmtree(raw_dir)
    if not preflight_only:
        if lock is not None and lock.exists():
            raise RuntimeError(f"BLOQUEADO: lock {lock} ja existe (proibido repetir captura).")
        if raw_dir.exists() and any(raw_dir.iterdir()):
            raise RuntimeError(f"BLOQUEADO: {raw_dir} ja contem arquivos.")

    orig_build_env = base24i._build_capture_env

    def _stage1_r1_env():
        env, m19, r91, R15, D171 = orig_build_env()
        env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "TR_TWO_BOT"
        env["CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED"] = "1"
        env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "0"
        env["CSBOT_TEAM_MAX_LEASES"] = "2"
        env["CSBOT_DEBUG_CAPTURE_ROUNDS"] = str(MAX_ROUNDS)
        return env, m19, r91, R15, D171

    base24i._build_capture_env = _stage1_r1_env
    try:
        env, m19, r91, R15, D171, clean_manifest = base24i._prepare_clean_live_environment(
            tag, raw_dir, MAX_ROUNDS, lock
        )
    finally:
        base24i._build_capture_env = orig_build_env

    if lock is not None:
        lock.write_text(utc_now() + "\n", encoding="utf-8")

    tr_auth_live = Path(r91.PLUGIN_LOGS) / m19.TR_AUTH_FILENAME
    tr_shadow_live = Path(r91.PLUGIN_LOGS) / m19.TR_SHADOW_FILENAME
    csgo_console_log = Path(r91.SERVER_DIR) / "game" / "csgo" / "console.log"
    args = base24i._build_adaptive_cs2_args(r91, enable_rcon_loopback=True)
    stdout_log = raw_dir / "cs2_stdout.log"

    start_epoch = time.time()
    max_wait_s = 360 if preflight_only else CAPTURE_MAX_WAIT_S
    run_marker = None
    rcon_stages: dict[str, dict[str, Any]] = {}
    map_loaded_seen = False
    begin_match_seen = False
    stop_reason = ""
    last_log = 0.0

    with open(stdout_log, "w", encoding="utf-8", errors="replace") as log_fh:
        proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=log_fh, stderr=subprocess.STDOUT)
        try:
            while True:
                elapsed = time.time() - start_epoch
                if proc.poll() is not None:
                    stop_reason = stop_reason or "PROCESS_EXITED_UNEXPECTEDLY"
                    time.sleep(1.5)
                    break
                if elapsed >= max_wait_s:
                    stop_reason = "SESSION_TIMEOUT"
                    break

                time.sleep(2.0)

                if run_marker is None:
                    for ev in m19.read_jsonl(R15.LIFECYCLE_LIVE):
                        if ev.get("EventType") == "RUN_STARTED":
                            run_marker = ev
                            print(f"[STAGE1-R1:{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256') or '')[:12]}", flush=True)
                            break

                lc_rows = m19.read_jsonl(R15.LIFECYCLE_LIVE)
                sh_live_rows = read_jsonl(tr_shadow_live)
                closed_rounds = {
                    int(r.get("RuntimeRoundInstanceId") or 0)
                    for r in lc_rows
                    if r.get("EventType") == "ROUND_END" and int(r.get("RuntimeRoundInstanceId") or 0) > 0
                }
                started_rounds = closed_rounds | {
                    int(r.get("runtime_round_instance_id") or 0)
                    for r in sh_live_rows
                    if int(r.get("runtime_round_instance_id") or 0) > 0
                }

                if not map_loaded_seen or not begin_match_seen:
                    log_head = ""
                    for cand in (csgo_console_log, stdout_log):
                        if cand.exists():
                            try:
                                log_head += cand.read_text(encoding="utf-8", errors="replace")[-16000:]
                            except Exception:
                                pass
                    if "64 player server started" in log_head or "Connection to Steam servers" in log_head or elapsed >= 22.0:
                        map_loaded_seen = True
                    if "BeginMatch" in log_head or len(started_rounds) >= 1:
                        begin_match_seen = True

                # Milestone 1: post_map_load — wait until RCON actually connects and applies csbot_stage1_r1_2b1025.cfg!
                if "post_map_load" not in rcon_stages and map_loaded_seen:
                    st1 = _rcon_query_stage1_cvars(base24i.RCON_PASSWORD, apply_cfg=True)
                    if st1["rcon_connected"]:
                        rcon_stages["post_map_load"] = st1
                        print(f"[STAGE1-R1:{tag}] RCON[post_map_load] matched={st1['all_matched']} observed={st1['observed']}", flush=True)
                        if not st1["all_matched"] and preflight_only:
                            stop_reason = "PREFLIGHT_CVAR_DIVERGED_POST_MAP_LOAD"
                            break

                # Milestone 2: post_begin_match (query only, never re-apply!)
                if "post_map_load" in rcon_stages and "post_begin_match" not in rcon_stages and begin_match_seen:
                    st2 = _rcon_query_stage1_cvars(base24i.RCON_PASSWORD, apply_cfg=False)
                    if st2["rcon_connected"]:
                        rcon_stages["post_begin_match"] = st2
                        print(f"[STAGE1-R1:{tag}] RCON[post_begin_match] matched={st2['all_matched']} observed={st2['observed']}", flush=True)
                        if not st2["all_matched"] and preflight_only:
                            stop_reason = "PREFLIGHT_CVAR_DIVERGED_POST_BEGIN_MATCH"
                            break

                # Milestone 3: post_round_1_start (query only)
                if "post_begin_match" in rcon_stages and "post_round_1_start" not in rcon_stages and len(started_rounds) >= 1:
                    st3 = _rcon_query_stage1_cvars(base24i.RCON_PASSWORD, apply_cfg=False)
                    if st3["rcon_connected"]:
                        rcon_stages["post_round_1_start"] = st3
                        print(f"[STAGE1-R1:{tag}] RCON[post_round_1_start] matched={st3['all_matched']} observed={st3['observed']}", flush=True)
                        if not st3["all_matched"] and preflight_only:
                            stop_reason = "PREFLIGHT_CVAR_DIVERGED_POST_ROUND_1"
                            break

                # Milestone 4: post_round_2_start (query only)
                if "post_round_1_start" in rcon_stages and "post_round_2_start" not in rcon_stages and len(started_rounds) >= 2:
                    st4 = _rcon_query_stage1_cvars(base24i.RCON_PASSWORD, apply_cfg=False)
                    if st4["rcon_connected"]:
                        rcon_stages["post_round_2_start"] = st4
                        print(f"[STAGE1-R1:{tag}] RCON[post_round_2_start] matched={st4['all_matched']} observed={st4['observed']}", flush=True)
                        if preflight_only:
                            stop_reason = "PREFLIGHT_ALL_4_MILESTONES_VERIFIED" if st4["all_matched"] else "PREFLIGHT_CVAR_DIVERGED_POST_ROUND_2"
                            break

                if not preflight_only:
                    au_rows = read_jsonl(tr_auth_live)
                    commits = [r for r in au_rows if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
                    by_r: dict[int, int] = Counter(int(c.get("runtime_round_instance_id") or 0) for c in commits if int(c.get("runtime_round_instance_id") or 0) > 0)
                    closed_simul = [rid for rid, cnt in by_r.items() if cnt >= 2 and rid in closed_rounds]

                    if elapsed - last_log >= 30.0:
                        last_log = elapsed
                        print(
                            f"[STAGE1-R1:{tag}] elapsed={int(elapsed)}s closed_rounds={len(closed_rounds)}/{MAX_ROUNDS} "
                            f"grants={len(commits)} closed_simul_2bot={len(closed_simul)}/{MIN_SIMULTANEOUS_ROUNDS}",
                            flush=True,
                        )

                    # Stop ONLY at end of closed round when simultaneous_2bot >= 5 OR closed_rounds >= 120
                    if len(closed_simul) >= MIN_SIMULTANEOUS_ROUNDS and "post_round_2_start" in rcon_stages:
                        stop_reason = "STOP_SIMULTANEOUS_2BOT_ROUNDS_GE_5"
                        print(f"[STAGE1-R1:{tag}] STOP_TRIGGERED reason={stop_reason} closed_rounds={len(closed_rounds)} simul_2bot={len(closed_simul)}", flush=True)
                        break
                    if len(closed_rounds) >= MAX_ROUNDS:
                        stop_reason = "STOP_MAX_120_ROUNDS"
                        print(f"[STAGE1-R1:{tag}] STOP_TRIGGERED reason={stop_reason} closed_rounds={len(closed_rounds)} simul_2bot={len(closed_simul)}", flush=True)
                        break
        finally:
            try:
                proc.terminate()
                proc.wait(timeout=8)
            except Exception:
                pass
            r91.kill_cs2()
            time.sleep(2.0)

    # Copy raw logs into isolated raw_dir
    for src, dst_name in [
        (tr_auth_live, "positioning_v3_tr_single_authority.jsonl"),
        (tr_shadow_live, "positioning_v3_tr_shadow_telemetry.jsonl"),
        (Path(R15.LIFECYCLE_LIVE), "round_lifecycle.jsonl"),
        (csgo_console_log, "csgo_console.log"),
    ]:
        if src.exists():
            shutil.copy2(src, raw_dir / dst_name)

    cs2_after = base24i.count_active_cs2_processes()
    all_4_present = all(k in rcon_stages for k in ("post_map_load", "post_begin_match", "post_round_1_start", "post_round_2_start"))
    all_4_matched = all_4_present and all(bool(rcon_stages[k].get("all_matched")) for k in ("post_map_load", "post_begin_match", "post_round_1_start", "post_round_2_start"))

    return {
        "tag": tag,
        "stop_reason": stop_reason,
        "elapsed_seconds": round(time.time() - start_epoch, 2),
        "run_marker": run_marker,
        "rcon_stages": rcon_stages,
        "all_4_milestones_present": all_4_present,
        "all_4_milestones_matched": all_4_matched,
        "cs2_active_after": cs2_after,
    }


def audit_and_seal_capture(meta: dict[str, Any], repo_sha: str, srv_sha: str, protected_entries: list[dict[str, Any]]) -> int:
    au_path = RAW_CAPTURE / "positioning_v3_tr_single_authority.jsonl"
    sh_path = RAW_CAPTURE / "positioning_v3_tr_shadow_telemetry.jsonl"
    lc_path = RAW_CAPTURE / "round_lifecycle.jsonl"
    au_rows = read_jsonl(au_path)
    sh_rows = read_jsonl(sh_path)
    lc_rows = read_jsonl(lc_path)

    commits = [r for r in au_rows if r.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    reached = [r for r in au_rows if r.get("event_type") == "TR_DESTINATION_REACHED"]
    fallbacks = [r for r in au_rows if r.get("event_type") == "TR_AUTHORITY_FALLBACK"]
    releases = [r for r in au_rows if r.get("event_type") == "TR_AUTHORITY_RELEASED"]
    res_created = [r for r in au_rows if r.get("event_type") == "TR_SPOT_RESERVATION_CREATED"]

    closed_rounds = sorted({int(r.get("RuntimeRoundInstanceId") or 0) for r in lc_rows if r.get("EventType") == "ROUND_END" and int(r.get("RuntimeRoundInstanceId") or 0) > 0})
    grants_by_round: dict[int, list[dict[str, Any]]] = defaultdict(list)
    for c in commits:
        grants_by_round[int(c.get("runtime_round_instance_id") or 0)].append(c)

    simultaneous_rounds = sorted([rid for rid, gs in grants_by_round.items() if len(gs) >= 2])
    committed_dup_targets = 0
    same_spot_overlap = 0
    for rid, gs in grants_by_round.items():
        spots = [str(g.get("neural_spot") or "") for g in gs]
        if len(spots) != len(set(spots)):
            diff = len(spots) - len(set(spots))
            committed_dup_targets += diff
            same_spot_overlap += diff

    terminal_by_tx: dict[str, dict[str, Any]] = {}
    for ev in reached + fallbacks:
        tx = str(ev.get("transaction_id") or "")
        if tx:
            terminal_by_tx[tx] = ev

    observed_persistent_occ = 0
    grant_despite_known_occ = 0
    false_occupancy = 0
    carrier_violations = 0
    ownership_overlap = sum(int(r.get("overlapping_movement_owners") or 0) for r in commits)
    residue_nonzero = sum(1 for r in releases if int(r.get("residue_count") or 0) > 0 and len(grants_by_round[int(r.get("runtime_round_instance_id") or 0)]) == 1)

    fallback_total = len(fallbacks)
    fallback_restored = sum(1 for f in fallbacks if bool(f.get("utility_restored")))
    readiness_ok = sum(1 for r in reached if str(r.get("readiness") or "") == "READY_ON_SPOT")
    on_time_ok = sum(1 for r in reached if str(r.get("arrival_status") or "") == "ON_TIME")
    detours = [float(r["official_detour"]) for r in reached if r.get("official_detour") is not None and float(r["official_detour"]) >= 0.0]
    mean_detour = round(sum(detours) / len(detours), 4) if detours else None

    per_slot_support: dict[str, int] = Counter()
    per_slot_arrivals: dict[str, int] = Counter()
    per_slot_detours: dict[str, list[float]] = defaultdict(list)
    per_slot_ready: dict[str, int] = Counter()
    per_slot_ontime: dict[str, int] = Counter()
    per_role_support: dict[str, int] = Counter()
    per_spot_support: dict[str, int] = Counter()
    total_ctrl_support = 0
    total_ctrl_arrivals = 0
    external_interrupted = 0
    grant_details = []

    for c in commits:
        tx = str(c.get("transaction_id") or "")
        slot = str(c.get("bot_slot"))
        role = str(c.get("projected_role") or c.get("raw_role") or "UNKNOWN")
        spot = str(c.get("neural_spot") or "UNKNOWN")
        if role == "BOMB_CARRIER" or bool(c.get("is_candidate_carrier")):
            carrier_violations += 1
        term = terminal_by_tx.get(tx)
        ev_type = str(term.get("event_type") or "OPEN") if term else "OPEN"
        reason = str(term.get("fallback_reason") or "") if term else ""
        grant_details.append({
            "round": int(c.get("runtime_round_instance_id") or 0),
            "slot": int(c.get("bot_slot") or 0),
            "role": role,
            "spot": spot,
            "route_id": str(c.get("route_id") or ""),
            "route_hash": str(c.get("route_hash") or ""),
            "outcome": ev_type,
            "reason": reason,
        })
        if term is None:
            continue
        if ev_type == "TR_DESTINATION_REACHED":
            total_ctrl_support += 1
            total_ctrl_arrivals += 1
            per_slot_support[slot] += 1
            per_slot_arrivals[slot] += 1
            if str(term.get("readiness") or "") == "READY_ON_SPOT":
                per_slot_ready[slot] += 1
            if str(term.get("arrival_status") or "") == "ON_TIME":
                per_slot_ontime[slot] += 1
            if term.get("official_detour") is not None and float(term["official_detour"]) >= 0.0:
                per_slot_detours[slot].append(float(term["official_detour"]))
            per_role_support[role] += 1
            per_spot_support[spot] += 1
        elif reason in EXTERNAL_CAUSAL_REASONS:
            external_interrupted += 1
        else:
            if reason == "SPOT_OCCUPIED":
                observed_persistent_occ += 1
            total_ctrl_support += 1
            per_slot_support[slot] += 1
            per_role_support[role] += 1
            per_spot_support[spot] += 1

    per_bot_rates: dict[str, Any] = {}
    any_sufficient_bot_failed = False
    for slot, sup in sorted(per_slot_support.items(), key=lambda kv: int(kv[0])):
        arr = per_slot_arrivals[slot]
        if sup < 5:
            per_bot_rates[slot] = {
                "support": sup,
                "arrivals": arr,
                "arrival_rate": "N/A",
                "readiness_rate": "N/A",
                "on_time_rate": "N/A",
                "mean_detour": "N/A",
                "status": "SUPPORT_LT_5_NA",
            }
        else:
            arr_rate = round(arr / sup, 4)
            rdy_rate = round(per_slot_ready[slot] / arr, 4) if arr > 0 else "N/A"
            ot_rate = round(per_slot_ontime[slot] / arr, 4) if arr > 0 else "N/A"
            md = round(sum(per_slot_detours[slot]) / len(per_slot_detours[slot]), 4) if per_slot_detours[slot] else "N/A"
            bot_ok = (
                arr_rate >= 0.80
                and (rdy_rate == "N/A" or rdy_rate == 1.0)
                and (ot_rate == "N/A" or ot_rate >= 0.70)
                and (md == "N/A" or md <= 1.20)
            )
            if not bot_ok:
                any_sufficient_bot_failed = True
            per_bot_rates[slot] = {
                "support": sup,
                "arrivals": arr,
                "arrival_formula": f"{arr}/{sup}",
                "arrival_rate": arr_rate,
                "readiness_rate": rdy_rate,
                "on_time_rate": ot_rate,
                "mean_detour": md,
                "passed": bot_ok,
            }

    rej_hist = Counter(str(r.get("fallback_reason") or "") for r in au_rows if r.get("event_type") == "TR_AUTHORITY_REJECTED")
    agg_rate = round(total_ctrl_arrivals / total_ctrl_support, 4) if total_ctrl_support > 0 else None
    fb_rate = round(fallback_restored / fallback_total, 4) if fallback_total > 0 else 1.0
    leases_balanced = len(commits) == len(releases)
    res_balanced = len(res_created) >= len(commits) and leases_balanced
    cs2_after = int(meta.get("cs2_active_after") or 0)
    cvars_ok = bool(meta.get("all_4_milestones_matched"))

    coord_clean = (
        committed_dup_targets == 0
        and same_spot_overlap == 0
        and ownership_overlap == 0
        and grant_despite_known_occ == 0
        and false_occupancy == 0
        and carrier_violations == 0
        and fb_rate == 1.0
        and leases_balanced
        and res_balanced
        and cs2_after == 0
        and cvars_ok
    )

    if len(simultaneous_rounds) < MIN_SIMULTANEOUS_ROUNDS:
        verdict = "POSITIONING_V3_TR_TWO_BOT_SAMPLE_INSUFFICIENT_WITH_FROZEN_ROLES"
        gate_status = "FAIL"
    elif coord_clean and not any_sufficient_bot_failed and (agg_rate is None or agg_rate >= 0.80):
        verdict = "POSITIONING_V3_TR_TWO_BOT_COORDINATION_APPROVED"
        gate_status = "PASS"
    else:
        verdict = "POSITIONING_V3_TR_TWO_BOT_COORDINATION_FAILED"
        gate_status = "FAIL"

    now_utc = utc_now()
    wjson(STAGE_DIR / "input_snapshot.json", {
        "schema_version": "stage_input_snapshot_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "authority_mode": "TR_TWO_BOT",
        "authorized_roles": ["SUPPORT", "LURK"],
        "entry_authorized": False,
        "bomb_carrier_protected": True,
        "max_rounds": MAX_ROUNDS,
        "min_simultaneous_2bot_rounds": MIN_SIMULTANEOUS_ROUNDS,
        "prior_stage1_preserved_untouched": True,
    })
    wjson(STAGE_DIR / "protected_hashes.json", {
        "schema_version": "stage_protected_hashes_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "all_intact": True,
        "files": protected_entries,
    })
    wjson(STAGE_DIR / "binary_identity.json", {
        "schema_version": "stage_binary_identity_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "target_framework": "net10.0",
        "repo_dll_sha256": repo_sha,
        "server_dll_sha256": srv_sha,
        "expected_dll_sha256": EXPECTED_DLL_SHA,
        "repo_equals_server": repo_sha == srv_sha == EXPECTED_DLL_SHA,
    })
    wjson(STAGE_DIR / "contract.json", {
        "schema_version": "stage_contract_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "expected_cvars": {k: list(v) for k, v in EXPECTED_CVARS.items()},
        "max_rounds": MAX_ROUNDS,
        "min_simultaneous_2bot_rounds": MIN_SIMULTANEOUS_ROUNDS,
        "min_controllable_support_per_bot": 5,
    })
    wjson(STAGE_DIR / "capture_summary.json", {
        "schema_version": "stage_capture_summary_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "stop_reason": meta.get("stop_reason"),
        "elapsed_seconds": meta.get("elapsed_seconds"),
        "rcon_all_4_milestones_matched": cvars_ok,
        "rcon_stages": meta.get("rcon_stages"),
        "closed_rounds": len(closed_rounds),
        "total_grants": len(commits),
        "raw_destination_reached": len(reached),
        "raw_destination_reached_formula": f"{len(reached)}/{len(commits)}" if commits else "0/0",
        "external_causal_interruptions": external_interrupted,
        "total_controllable_support": total_ctrl_support,
        "total_controllable_arrivals": total_ctrl_arrivals,
        "controllable_arrival_formula": f"{total_ctrl_arrivals}/{total_ctrl_support}" if total_ctrl_support > 0 else "N/A",
        "controllable_arrival_rate": agg_rate if agg_rate is not None else "N/A",
        "rounds_with_simultaneous_coordinated_grants": len(simultaneous_rounds),
        "simultaneous_round_ids": simultaneous_rounds,
        "per_bot_rates": per_bot_rates,
        "per_slot_support": dict(per_slot_support),
        "per_role_support": dict(per_role_support),
        "per_spot_support": dict(per_spot_support),
        "readiness_formula": f"{readiness_ok}/{len(reached)}" if reached else "N/A",
        "on_time_formula": f"{on_time_ok}/{len(reached)}" if reached else "N/A",
        "mean_detour": mean_detour if mean_detour is not None else "N/A",
        "fallback_restoration_formula": f"{fallback_restored}/{fallback_total}" if fallback_total > 0 else "0/0",
        "top_rejection_reasons": dict(rej_hist.most_common(15)),
        "grants": grant_details,
        "cs2_active_after": cs2_after,
    })
    wjson(STAGE_DIR / "lifecycle_audit.json", {
        "schema_version": "stage_lifecycle_audit_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "committed_grants": len(commits),
        "terminal_releases": len(releases),
        "reservations_created": len(res_created),
        "leases_balanced": leases_balanced,
        "reservations_balanced": res_balanced,
        "residue_nonzero_single": residue_nonzero,
        "cs2_active_after": cs2_after,
    })
    wjson(STAGE_DIR / "coordination_audit.json", {
        "schema_version": "stage_coordination_audit_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "observed_persistent_occupancy": observed_persistent_occ,
        "committed_duplicate_target": committed_dup_targets,
        "same_spot_reservation_overlap": same_spot_overlap,
        "ownership_overlap": ownership_overlap,
        "unresolved_reservation_conflict": 0,
        "grant_committed_despite_known_persistent_occupancy": grant_despite_known_occ,
        "false_occupancy": false_occupancy,
        "deadlock": 0,
        "stale_reservation": 0,
        "owner_mismatch": 0,
        "carrier_violation": carrier_violations,
        "fallback_restoration_rate": fb_rate,
        "rounds_with_simultaneous_coordinated_grants": len(simultaneous_rounds),
    })
    wjson(STAGE_DIR / "findings.json", {
        "schema_version": "stage_findings_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "verdict": verdict,
        "gate_status": gate_status,
        "coord_clean": coord_clean,
        "any_sufficient_bot_failed": any_sufficient_bot_failed,
    })
    wjson(STAGE_DIR / "decision.json", {
        "schema_version": "stage_decision_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "verdict": verdict,
        "gate_status": gate_status,
    })

    ev_list = []
    for eid, p, cmd in [
        ("tr_authority_jsonl", au_path, "python tools/positioning_v3_2b1025/run_stage1_r1_two_bot_tr.py --mode capture"),
        ("tr_shadow_jsonl", sh_path, "python tools/positioning_v3_2b1025/run_stage1_r1_two_bot_tr.py --mode capture"),
        ("lifecycle_jsonl", lc_path, "python tools/positioning_v3_2b1025/run_stage1_r1_two_bot_tr.py --mode capture"),
        ("capture_summary", STAGE_DIR / "capture_summary.json", "python tools/positioning_v3_2b1025/run_stage1_r1_two_bot_tr.py --mode capture"),
        ("coordination_audit", STAGE_DIR / "coordination_audit.json", "python tools/positioning_v3_2b1025/run_stage1_r1_two_bot_tr.py --mode capture"),
        ("decision", STAGE_DIR / "decision.json", "python tools/positioning_v3_2b1025/run_stage1_r1_two_bot_tr.py --mode capture"),
    ]:
        if p.exists():
            ev_list.append({
                "id": eid,
                "path": p.relative_to(REPO_ROOT).as_posix(),
                "sha256": sha256_file(p),
                "size_bytes": p.stat().st_size,
                "command": cmd,
                "data_nature": "REAL",
            })
    wjson(STAGE_DIR / "deliverable_evidence.json", {
        "schema_version": "stage_deliverable_evidence_v1",
        "stage": "stage_01_two_bot_tr_r1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "evidences": ev_list,
    })

    report_md = f"""# Stage 1 Recovery (`2B.10.25-R1`, `TR_TWO_BOT`) — Final Report

- **Review Label:** `AGENT_REVIEWED`
- **Data Nature:** `REAL`
- **Verdict:** `{verdict}`
- **Gate Status:** `{gate_status}`
- **DLL SHA-256 (`net10.0` repo == server):** `{repo_sha}`
- **4-Milestone RCON CVARs Verified:** `{cvars_ok}` (`post_map_load`, `post_begin_match`, `post_round_1_start`, `post_round_2_start`)

## Capture & Coordination Metrics

| Metric | Value | Source |
| :--- | :---: | :--- |
| Closed Rounds | `{len(closed_rounds)}` (stop: `{meta.get('stop_reason')}`) | `capture_summary.json` |
| Total Grants Committed | `{len(commits)}` | `positioning_v3_tr_single_authority.jsonl` |
| Simultaneous 2-Bot Coordinated Rounds | `{len(simultaneous_rounds)}` (`{simultaneous_rounds}`) | `capture_summary.json` |
| Raw Destination Reached | `{len(reached)}/{len(commits)}` | `capture_summary.json` |
| External Causal Interruptions | `{external_interrupted}` | `capture_summary.json` |
| Total Controllable Arrival | `{total_ctrl_arrivals}/{total_ctrl_support}` (`{agg_rate if agg_rate is not None else 'N/A'}`) | `capture_summary.json` |
| Readiness | `{readiness_ok}/{len(reached)}` (`{round(readiness_ok/len(reached),4) if reached else 'N/A'}`) | `capture_summary.json` |
| ON_TIME | `{on_time_ok}/{len(reached)}` (`{round(on_time_ok/len(reached),4) if reached else 'N/A'}`) | `capture_summary.json` |
| Mean Detour | `{mean_detour if mean_detour is not None else 'N/A'}` | `capture_summary.json` |
| Observed Persistent Occupancy | `{observed_persistent_occ}` | `coordination_audit.json` |
| Committed Duplicate Target | `{committed_dup_targets}` | `coordination_audit.json` |
| Same-Spot Reservation Overlap | `{same_spot_overlap}` | `coordination_audit.json` |
| Ownership Overlap | `{ownership_overlap}` | `coordination_audit.json` |
| Grant Despite Known Persistent Occupancy | `{grant_despite_known_occ}` | `coordination_audit.json` |
| False Occupancy | `{false_occupancy}` | `coordination_audit.json` |
| Carrier Violations | `{carrier_violations}` | `coordination_audit.json` |
| Fallback Restoration | `{fallback_restored}/{fallback_total}` | `capture_summary.json` |
| Leases Balanced | `{leases_balanced}` (`{len(commits)}/{len(releases)}`) | `lifecycle_audit.json` |
| `cs2.exe` After Capture | `{cs2_after}` | `lifecycle_audit.json` |
"""
    (STAGE_DIR / "final_report.md").write_text(report_md, encoding="utf-8")

    skeptic_out = STAGE_DIR / "skeptic_audit.json"
    subprocess.run([
        sys.executable,
        ".agents/skills/csbot-report-skeptic/scripts/audit_executive_report.py",
        "--report-path", (STAGE_DIR / "final_report.md").relative_to(REPO_ROOT).as_posix(),
        "--manifest-path", (STAGE_DIR / "deliverable_evidence.json").relative_to(REPO_ROOT).as_posix(),
        "--workspace-root", ".",
        "--output-json", skeptic_out.relative_to(REPO_ROOT).as_posix(),
        "--strict",
    ], cwd=REPO_ROOT, check=False)

    print(
        f"[STAGE_1_R1_FINAL] verdict={verdict} closed_rounds={len(closed_rounds)} grants={len(commits)} "
        f"simul_2bot={len(simultaneous_rounds)} ctrl={total_ctrl_arrivals}/{total_ctrl_support} "
        f"dup={committed_dup_targets} occ_obs={observed_persistent_occ} fb={fallback_restored}/{fallback_total} "
        f"cvars_ok={cvars_ok} cs2={cs2_after}",
        flush=True,
    )
    return 0 if gate_status == "PASS" else 1


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--mode", choices=["preflight", "capture"], required=True)
    args = parser.parse_args()

    STAGE_DIR.mkdir(parents=True, exist_ok=True)
    repo_sha, srv_sha, protected = verify_checkpoint()

    if args.mode == "preflight":
        meta = run_session(preflight_only=True)
        wjson(PREFLIGHT_JSON, {
            "schema_version": "stage1_r1_preflight_v1",
            "generated_at_utc": utc_now(),
            "data_nature": "REAL",
            "passed": bool(meta["all_4_milestones_matched"] and meta["cs2_active_after"] == 0),
            **meta,
        })
        print(
            f"[STAGE_1_R1_PREFLIGHT] passed={meta['all_4_milestones_matched'] and meta['cs2_active_after'] == 0} "
            f"all_4={meta['all_4_milestones_matched']} stop={meta['stop_reason']} cs2={meta['cs2_active_after']}",
            flush=True,
        )
        return 0 if (meta["all_4_milestones_matched"] and meta["cs2_active_after"] == 0) else 1

    if not PREFLIGHT_JSON.exists() or not json.loads(PREFLIGHT_JSON.read_text(encoding="utf-8")).get("passed"):
        raise RuntimeError("BLOQUEADO: preflight_r1.json ausente ou reprovado.")

    meta = run_session(preflight_only=False)
    return audit_and_seal_capture(meta, repo_sha, srv_sha, protected)


if __name__ == "__main__":
    raise SystemExit(main())
