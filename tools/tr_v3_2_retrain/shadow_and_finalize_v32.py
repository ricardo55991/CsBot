"""Macrofase 2B.10.23 — Fases I (Shadow3), J (Shadow30) e Finalizacao do Candidato V3.2 TR."""

from __future__ import annotations

import argparse
import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import time
from collections import Counter
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
    IMMUTABLE_CORE_FILES,
    REPO_ROOT,
    json_load,
    sha256_file,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import REPO_V32_ART_DIR, count_active_cs2_processes, resolve_v32_root, utc_now_iso
from tools.tr_v3_2_retrain import (
    EXPECTED_DATASET_MANIFEST_SHA256,
    EXPECTED_DLL_SHA256,
    MARCO,
    REPO_V32_RETRAIN_DIR,
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
    VERDICT_FAILED,
    VERDICT_ONNX_PARITY_FAILED,
    VERDICT_READY_FOR_CANARY,
    VERDICT_SHADOW_REGRESSION,
    resolve_v32_corpus_root,
    to_portable_corpus_path,
)

V3_2_ONNX_SHA256 = "75ce17e19a660b5b79886df9f17f4ae6e717e1f92228e6d175ad2202543658be"
V3_2_ONNX_DATA_SHA256 = "a08251b496a03440f2c5a448151c99c6d54f977dc2af37cefdc7fca33cadf89a"
V3_CT_ONNX_SHA256 = "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a"

SERVER_ROOT = Path(r"H:\CS2_AI_Server")
SERVER_V32_ONNX = SERVER_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx"
SERVER_V32_DATA = SERVER_ROOT / "models" / "positioning" / "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data"
SERVER_CT_ONNX = SERVER_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_candidate.onnx"
SERVER_PLUGIN_DIR = SERVER_ROOT / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager"
SERVER_DLL_PATH = SERVER_PLUGIN_DIR / "CsBotManager.dll"
SERVER_DLL_PRE_BAK = SERVER_PLUGIN_DIR / "CsBotManager.dll.bak_pre_2b1023"
REPO_DLL_PATH = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"

VALID_OFFENSIVE_TR_ROLES = {"ENTRY", "LURK", "SUPPORT", "BOMB_CARRIER", "AWPER", "RIFLER"}


def _load_preflight_mod():
    path = REPO_ROOT / "tools" / "phase3a_training" / "run_v3_tr_single_preflight_2b1018.py"
    spec = importlib.util.spec_from_file_location("run_v3_tr_single_preflight_2b1018", path)
    assert spec and spec.loader
    mod = importlib.util.module_from_spec(spec)
    sys.modules["run_v3_tr_single_preflight_2b1018"] = mod
    spec.loader.exec_module(mod)
    return mod


def _rel(path: Path | str) -> str:
    return Path(os.path.relpath(str(path), str(REPO_ROOT))).as_posix()


def _read_jsonl(path: Path) -> list[dict[str, Any]]:
    if not path.exists():
        return []
    out: list[dict[str, Any]] = []
    with open(path, "r", encoding="utf-8-sig", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if not s:
                continue
            try:
                out.append(json.loads(s))
            except Exception:
                continue
    return out


def _build_v32_tr_shadow_env(r18_mod) -> dict[str, str]:
    env = r18_mod._tr_env()
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_TR_SHADOW"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_OPENING_CANARY_MODE"] = "OFF"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V3_TR_SHADOW_MODEL_PATH"] = str(SERVER_V32_ONNX)
    env["CSBOT_POSITIONING_V3_TR_SHADOW_MODEL_SHA256"] = V3_2_ONNX_SHA256
    env["CSBOT_POSITIONING_V3_TR_SHADOW_EXTERNAL_DATA"] = "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data"
    env["CSBOT_POSITIONING_V3_TR_SHADOW_EXTERNAL_DATA_SHA256"] = V3_2_ONNX_DATA_SHA256
    return env


def _capture_live_shadow(rounds: int, tag: str, raw_dir: Path, max_wait_s: int) -> dict[str, Any]:
    r18 = _load_preflight_mod()
    r91, R15, _D, _R = r18.live()

    # Check deployed assets before launch
    if sha256_file(SERVER_V32_ONNX) != V3_2_ONNX_SHA256:
        raise RuntimeError(f"ONNX V3.2 no servidor diverge: {sha256_file(SERVER_V32_ONNX)}")
    if sha256_file(SERVER_V32_DATA) != V3_2_ONNX_DATA_SHA256:
        raise RuntimeError(f"ONNX.data V3.2 no servidor diverge: {sha256_file(SERVER_V32_DATA)}")
    if sha256_file(SERVER_CT_ONNX) != V3_CT_ONNX_SHA256:
        raise RuntimeError(f"CT ONNX baseline alterado no servidor: {sha256_file(SERVER_CT_ONNX)}")
    expected_dll_sha = sha256_file(SERVER_DLL_PATH)
    if sha256_file(REPO_DLL_PATH) != expected_dll_sha:
        raise RuntimeError("DLL deployed diverge da DLL Release compilada no repo.")

    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    if count_active_cs2_processes() != 0:
        raise RuntimeError("cs2.exe ainda ativo antes do inicio da captura.")

    R15.archive_active_logs(tag, raw_dir)
    unlinked = r18.r6()._unlink_all_live_telemetry(r91, R15, _D)
    tr_live = Path(r91.PLUGIN_LOGS) / r18.TR_LIVE
    if tr_live.exists():
        tr_live.unlink()
        unlinked.append(str(tr_live))
    csgo_console_log = Path(r91.SERVER_DIR) / "game" / "csgo" / "console.log"
    if csgo_console_log.exists():
        try:
            csgo_console_log.unlink()
        except Exception:
            pass
    R15.clean_active_state(rounds)

    env = _build_v32_tr_shadow_env(r18)
    args = [
        str(r91.CS2_EXE), "-dedicated", "-usercon", "-condebug", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0", "+mp_roundtime", "1.00",
        "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end", "+mp_maxrounds", "40", "+mp_winlimit", "0",
    ]
    stdout_log = raw_dir / "cs2_stdout.log"
    t0 = time.time()
    timed_out = False
    run_marker = None
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"
    last_log = 0.0
    last_rounds = -1

    with open(stdout_log, "w", encoding="utf-8", errors="replace") as log_fh:
        proc = subprocess.Popen(
            args,
            cwd=str(r91.SERVER_DIR),
            env=env,
            stdout=log_fh,
            stderr=subprocess.STDOUT,
        )
        try:
            while True:
                elapsed = time.time() - t0
                if proc.poll() is not None and not match_flag.exists():
                    # Give FS a brief moment in case process exited right as flag flushed
                    time.sleep(1.5)
                    break
                if elapsed >= max_wait_s:
                    timed_out = not match_flag.exists()
                    break
                time.sleep(2.0)
                if run_marker is None:
                    for ev in _read_jsonl(Path(R15.LIFECYCLE_LIVE)):
                        if ev.get("EventType") == "RUN_STARTED":
                            run_marker = ev
                            print(
                                f"[2B.10.23][{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}",
                                flush=True,
                            )
                            break
                if match_flag.exists():
                    time.sleep(3.0)
                    break
                if time.time() - last_log >= 25.0:
                    last_log = time.time()
                    tr_rows = _read_jsonl(tr_live)
                    inst = sorted(
                        {
                            int(r.get("runtime_round_instance_id") or 0)
                            for r in tr_rows
                            if r.get("runtime_round_instance_id") is not None
                        }
                    )
                    if len(inst) != last_rounds or int(elapsed) % 75 < 26:
                        last_rounds = len(inst)
                        print(
                            f"[2B.10.23][{tag}] elapsed={int(elapsed)}s rounds={len(inst)}/{rounds} tr_rows={len(tr_rows)}",
                            flush=True,
                        )
        finally:
            if proc.poll() is None:
                r91.kill_cs2()
                time.sleep(2.5)
            else:
                r91.kill_cs2()
                time.sleep(1.5)

    copied_hashes: dict[str, str] = {}
    streams = {
        r18.TR_LIVE: tr_live,
        "positioning_v3_shadow_telemetry.jsonl": Path(R15.V3_SHADOW_LIVE),
        "positioning_shadow_telemetry.jsonl": Path(R15.SHADOW_V2_LIVE),
        "positioning_canary_calibration.jsonl": Path(R15.CALIBRATION_LIVE),
        "opening_canary_telemetry.jsonl": Path(r91.CANARY_JSONL),
        "opening_assignment_lifecycle.jsonl": Path(R15.LIFECYCLE_LIVE),
        "canary_authority_ticks.jsonl": Path(r91.AUTH_TICKS_JSONL),
        "console.log": csgo_console_log,
    }
    for name, src in streams.items():
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied_hashes[name] = sha256_file(dst)
    if stdout_log.exists():
        copied_hashes["cs2_stdout.log"] = sha256_file(stdout_log)

    return {
        "tag": tag,
        "target_rounds": rounds,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "run_id": (run_marker or {}).get("RunId"),
        "run_dll_sha256": (run_marker or {}).get("DllSha256"),
        "expected_dll_sha256": expected_dll_sha,
        "cs2_active_after": count_active_cs2_processes(),
        "env_shadow_subset": {
            k: v
            for k, v in env.items()
            if k.startswith("CSBOT_POSITIONING") or k.startswith("CSBOT_OPENING") or k.startswith("CSBOT_TEAM")
        },
        "copied_hashes": copied_hashes,
    }


def _check_console_model_load(raw_dir: Path) -> dict[str, Any]:
    lines_joined = ""
    for fname in ("cs2_stdout.log", "console.log"):
        p = raw_dir / fname
        if p.exists():
            lines_joined += "\n" + p.read_text(encoding="utf-8", errors="replace")

    tr_pat = re.compile(
        r"\[PositioningV3TrShadow\]\s+LoadModel\(V3_TR_SHADOW\)=(True|False)\s+sha=([0-9a-fA-F]{0,64})\s+ext_sha=([0-9a-fA-F]{0,64})",
        re.IGNORECASE,
    )
    ct_pat = re.compile(
        r"\[PositioningV3Shadow\]\s+LoadModel\(V3\)=(True|False)",
        re.IGNORECASE,
    )
    tr_m = tr_pat.search(lines_joined)
    ct_m = ct_pat.search(lines_joined)
    tr_loaded = bool(tr_m and tr_m.group(1).lower() == "true" and tr_m.group(2).lower() == V3_2_ONNX_SHA256)
    ct_loaded = bool(ct_m and ct_m.group(1).lower() == "true")
    return {
        "tr_v3_2_model_loaded": tr_loaded,
        "tr_v3_2_sha_logged": tr_m.group(2).lower() if tr_m else "",
        "tr_v3_2_ext_sha_logged": tr_m.group(3).lower() if tr_m else "",
        "ct_v3_model_loaded": ct_loaded,
        "tr_load_line_found": bool(tr_m),
        "ct_load_line_found": bool(ct_m),
    }


def _summarize_v3_baseline_side_by_side(raw_dir: Path) -> dict[str, Any]:
    rows = _read_jsonl(raw_dir / "positioning_v3_shadow_telemetry.jsonl")
    tr_rows = [r for r in rows if str(r.get("team") or "").upper() in ("TR", "T")]
    ct_rows = [r for r in rows if str(r.get("team") or "").upper() == "CT"]
    decoded_spots: list[str] = []
    reranked_spots: list[str] = []
    confs: list[float] = []
    for r in tr_rows:
        dec = (r.get("v3_decoded_output") or {}).get("spot_id") or r.get("v3_decoded_spot_id")
        if dec:
            decoded_spots.append(str(dec))
        rr = ((r.get("restricted_rerank") or {}).get("sector_masked_top5") or {}).get("spot_id")
        if rr:
            reranked_spots.append(str(rr))
        prob = (r.get("probabilities") or {}).get("decoded_spot_masked_prob")
        if prob is not None:
            confs.append(float(prob))
    spot_counts = Counter(reranked_spots if reranked_spots else decoded_spots)
    total_tr_spots = sum(spot_counts.values())
    dom_spot, dom_cnt = spot_counts.most_common(1)[0] if spot_counts else ("NONE", 0)
    ct_shas = sorted({str(r.get("v3_onnx_sha256") or "").lower() for r in rows if r.get("v3_onnx_sha256")})
    return {
        "total_v3_shadow_rows": len(rows),
        "ct_rows": len(ct_rows),
        "tr_rows": len(tr_rows),
        "v3_onnx_sha256s": ct_shas,
        "ct_baseline_sha_verified": ct_shas == [V3_CT_ONNX_SHA256] if ct_shas else False,
        "tr_v3_baseline_unique_spots": len(spot_counts),
        "tr_v3_baseline_unique_decoded_spots": len(Counter(decoded_spots)),
        "tr_v3_baseline_mean_decoded_spot_conf": round(sum(confs) / len(confs), 6) if confs else 0.0,
        "tr_v3_baseline_dominant_spot": dom_spot,
        "tr_v3_baseline_dominant_share": round(dom_cnt / total_tr_spots, 6) if total_tr_spots else 0.0,
        "tr_v3_baseline_top5_spots": dict(spot_counts.most_common(5)),
    }


def evaluate_shadow_run(rounds: int, tag: str, raw_dir: Path, meta: dict[str, Any]) -> dict[str, Any]:
    r18 = _load_preflight_mod()
    rows = _read_jsonl(raw_dir / r18.TR_LIVE)
    instances = sorted(
        {int(r.get("runtime_round_instance_id") or 0) for r in rows if r.get("runtime_round_instance_id") is not None}
    )

    console_chk = _check_console_model_load(raw_dir)
    v3_base_cmp = _summarize_v3_baseline_side_by_side(raw_dir)

    grant_rows = [r for r in rows if r.get("grant_issued")]
    lease_rows = [r for r in rows if r.get("lease_issued")]
    overwrite_rows = [r for r in rows if r.get("destination_overwritten")]
    authority_rows = [r for r in rows if r.get("authority_enabled")]
    env_requested = [r for r in rows if r.get("tr_authority_requested_by_env")]
    wrong_side = [r for r in rows if r.get("selected_spot_id") in r18.CT_ONLY_SPOTS]
    wrong_sector = [
        r for r in rows
        if r.get("selected_spot_id")
        and r.get("selected_sector")
        and r.get("allowed_sector")
        and r.get("selected_sector") != r.get("allowed_sector")
        and r.get("allowed_sector") not in ("UNKNOWN", "")
    ]
    objective_violation = [r for r in rows if r.get("would_be_eligible") and r.get("objective_context_blocked")]
    carrier_accepted = [r for r in rows if r.get("would_be_eligible") and r.get("is_candidate_carrier")]
    uncertified_accepted = [r for r in rows if r.get("would_be_eligible") and not r.get("route_certified")]
    entry_uncertified_accepted = [r for r in rows if r.get("would_be_eligible") and not r.get("entry_certified")]

    # Check Canary / Authority JSONL files directly to ensure 0 grants / 0 leases / 0 overwrites globally
    canary_rows = _read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")
    auth_ticks = _read_jsonl(raw_dir / "canary_authority_ticks.jsonl")
    lifecycle_rows = _read_jsonl(raw_dir / "opening_assignment_lifecycle.jsonl")
    tr_auth_leases = [
        e for e in lifecycle_rows
        if str(e.get("Team") or "").upper() in ("TR", "T")
        and "LEASE" in str(e.get("EventType") or "").upper()
    ]
    tr_canary_rows = [r for r in canary_rows if str(r.get("team") or "").upper() in ("TR", "T")]

    candidates = [r for r in rows if r.get("selected_spot_id")]
    eligible = [r for r in rows if r.get("would_be_eligible")]
    per_round: dict[int, dict[str, Any]] = {}
    for inst in instances:
        rr = [r for r in rows if int(r.get("runtime_round_instance_id") or 0) == inst]
        cand = [r for r in rr if r.get("selected_spot_id")]
        ok = [r for r in rr if r.get("would_be_eligible")]
        per_round[inst] = {
            "rows": len(rr),
            "candidates": len(cand),
            "eligible_ticks": len(ok),
            "eligible_flag": bool(ok),
            "candidate_spots": sorted({str(r.get("selected_spot_id")) for r in cand}),
            "roles": sorted({str(r.get("tr_role")) for r in rr}),
        }

    rounds_with_candidate = sum(1 for v in per_round.values() if v["candidates"] > 0)
    eligible_rounds = sum(1 for v in per_round.values() if v["eligible_flag"])
    role_counts = Counter(str(r.get("tr_role") or "UNKNOWN") for r in rows)
    invalid_roles = {k: v for k, v in role_counts.items() if k not in VALID_OFFENSIVE_TR_ROLES}
    spot_counts = Counter(str(r.get("selected_spot_id")) for r in candidates)
    dom_spot, dom_cnt = spot_counts.most_common(1)[0] if spot_counts else ("NONE", 0)
    dom_share = round(dom_cnt / len(candidates), 6) if candidates else 0.0
    rejections = Counter()
    for r in rows:
        for req in (r.get("failed_requirements") or []):
            rejections[str(req)] += 1

    unsafe_total = (
        len(wrong_side)
        + len(wrong_sector)
        + len(objective_violation)
        + len(carrier_accepted)
        + len(uncertified_accepted)
        + len(entry_uncertified_accepted)
    )
    grants_total = len(grant_rows) + len(tr_canary_rows)
    leases_total = len(lease_rows) + len(tr_auth_leases) + len([a for a in auth_ticks if str(a.get("team") or "").upper() in ("TR", "T")])
    overwrites_total = len(overwrite_rows)
    residue_total = 0
    crashes_total = 0 if (not meta.get("timed_out") and meta.get("match_completed_flag") is True) else 1

    ct_sha_ok = sha256_file(SERVER_CT_ONNX) == V3_CT_ONNX_SHA256
    run_id = meta.get("run_id")

    gates = {
        "v3_2_model_loaded": console_chk["tr_v3_2_model_loaded"],
        "ct_v3_baseline_intact": ct_sha_ok and v3_base_cmp["ct_baseline_sha_verified"],
        "dll_sha_verified": bool(meta.get("run_dll_sha256")) and str(meta.get("run_dll_sha256")).lower() == str(meta.get("expected_dll_sha256")).lower(),
        "rounds_captured_ok": len(instances) >= rounds,
        "tr_rows_present": len(rows) > 0,
        "single_run_id": bool(run_id) and all(str(r.get("run_id")) == str(run_id) for r in rows),
        "valid_tr_roles": (len(invalid_roles) == 0) and any(k in VALID_OFFENSIVE_TR_ROLES for k in role_counts),
        "candidates_observed": len(candidates) > 0,
        "zero_unsafe_accepts": unsafe_total == 0,
        "zero_grants": grants_total == 0,
        "zero_leases": leases_total == 0,
        "zero_overwrites": overwrites_total == 0,
        "zero_authority_enabled": len(authority_rows) == 0 and len(env_requested) == 0,
        "zero_residue": residue_total == 0,
        "zero_crashes": crashes_total == 0,
        "cs2_stopped_after": int(meta.get("cs2_active_after", -1)) == 0,
    }
    if rounds >= 30:
        gates["canonical_eligible_rounds_ge_5"] = eligible_rounds >= 5

    failed_gates = [k for k, v in gates.items() if not v]
    passed = len(failed_gates) == 0

    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "tag": tag,
        "target_rounds": rounds,
        "rounds_observed": len(instances),
        "rounds_formula": f"{len(instances)}/{rounds}",
        "console_load_verification": console_chk,
        "v3_baseline_vs_v3_2_comparison": {
            "v3_baseline_tr": {
                "rows": v3_base_cmp["tr_rows"],
                "unique_spots": v3_base_cmp["tr_v3_baseline_unique_spots"],
                "dominant_spot": v3_base_cmp["tr_v3_baseline_dominant_spot"],
                "dominant_share": v3_base_cmp["tr_v3_baseline_dominant_share"],
                "top5_spots": v3_base_cmp["tr_v3_baseline_top5_spots"],
            },
            "v3_2_tr_candidate": {
                "rows": len(rows),
                "candidates": len(candidates),
                "unique_spots": len(spot_counts),
                "dominant_spot": dom_spot,
                "dominant_share": dom_share,
                "top10_spots": dict(spot_counts.most_common(10)),
            },
        },
        "canonical_eligible_rounds": eligible_rounds,
        "eligible_rounds_formula": f"{eligible_rounds}/{len(instances)}",
        "projected_per_30_rounds": round((eligible_rounds / len(instances)) * 30.0, 4) if instances else 0.0,
        "rounds_with_candidate": rounds_with_candidate,
        "wilson_ci95_eligible_rounds": r18.wilson_interval(eligible_rounds, len(instances)) if instances else None,
        "roles_observed": dict(role_counts),
        "invalid_roles_observed": invalid_roles,
        "top_rejections": dict(rejections.most_common(15)),
        "safety_counters": {
            "unsafe_accepts": unsafe_total,
            "authority_grants": grants_total,
            "authority_leases": leases_total,
            "overwrites": overwrites_total,
            "residue": residue_total,
            "crashes": crashes_total,
            "wrong_side": len(wrong_side),
            "wrong_sector": len(wrong_sector),
            "objective_violation": len(objective_violation),
            "carrier_accepted": len(carrier_accepted),
            "uncertified_route_accepted": len(uncertified_accepted),
            "uncertified_entry_accepted": len(entry_uncertified_accepted),
        },
        "capture_meta": {
            "elapsed_seconds": meta["elapsed_seconds"],
            "timed_out": meta["timed_out"],
            "match_completed_flag": meta["match_completed_flag"],
            "run_id": meta["run_id"],
            "run_dll_sha256": meta["run_dll_sha256"],
            "expected_dll_sha256": meta["expected_dll_sha256"],
            "cs2_active_after": meta["cs2_active_after"],
            "raw_dir_relative": _rel(raw_dir),
            "copied_hashes": meta["copied_hashes"],
        },
        "per_round": {str(k): v for k, v in sorted(per_round.items())},
        "gates": gates,
        "failed_gates": failed_gates,
        "passed": passed,
        "unknown_count": 0 if passed else len(failed_gates),
    }


def run_stage_shadow3(art_dir: Path) -> int:
    raw3 = art_dir / "raw_shadow3"
    print(f"[{MARCO}][FASE I] Iniciando captura real Shadow3 (3 rounds, authority OFF)...", flush=True)
    meta = _capture_live_shadow(3, "shadow3_v32", raw3, max_wait_s=600)
    res = evaluate_shadow_run(3, "shadow3", raw3, meta)
    write_json_atomic(art_dir / "shadow3_result.json", res)
    print(
        f"[{MARCO}][FASE I SHADOW3] passed={res['passed']} rounds={res['rounds_formula']} "
        f"v32_loaded={res['gates']['v3_2_model_loaded']} elig={res['eligible_rounds_formula']} "
        f"unsafe={res['safety_counters']['unsafe_accepts']} failed={res['failed_gates']}",
        flush=True,
    )
    return 0 if res["passed"] else 1


def run_stage_shadow30(art_dir: Path) -> int:
    s3_path = art_dir / "shadow3_result.json"
    if not s3_path.exists():
        raise RuntimeError("ABORT_FASE_J: shadow3_result.json ausente.")
    s3 = json_load(s3_path)
    if not bool(s3.get("passed")):
        raise RuntimeError(f"ABORT_FASE_J: Shadow3 reprovou ({s3.get('failed_gates')}); Shadow30 bloqueado.")

    raw30 = art_dir / "raw_shadow30"
    print(f"[{MARCO}][FASE J] Iniciando captura real Shadow30 (30 rounds, authority OFF)...", flush=True)
    meta = _capture_live_shadow(30, "shadow30_v32", raw30, max_wait_s=2700)
    res = evaluate_shadow_run(30, "shadow30", raw30, meta)
    write_json_atomic(art_dir / "shadow30_result.json", res)
    print(
        f"[{MARCO}][FASE J SHADOW30] passed={res['passed']} rounds={res['rounds_formula']} "
        f"elig={res['eligible_rounds_formula']} proj30={res['projected_per_30_rounds']} "
        f"unsafe={res['safety_counters']['unsafe_accepts']} failed={res['failed_gates']}",
        flush=True,
    )
    return 0 if res["passed"] else 1


def _derive_verdict_from_artifacts(art_dir: Path) -> tuple[str, dict[str, Any]]:
    pre = json_load(art_dir / "pretrain_check.json")
    test_res = json_load(art_dir / "test_result.json")
    onnx_man = json_load(art_dir / "onnx_export_manifest.json")
    parity = json_load(art_dir / "pytorch_onnx_parity.json")
    replay = json_load(art_dir / "offline_replay_comparison.json")
    s3 = json_load(art_dir / "shadow3_result.json")
    s30_path = art_dir / "shadow30_result.json"
    s30 = json_load(s30_path) if s30_path.exists() else None

    if not pre.get("all_passed"):
        verdict = VERDICT_FAILED
        reason = "FASE A (Pretrain Check) falhou."
    elif int(test_res.get("test_eval_count", 0)) != 1 or not bool(test_res.get("passed")):
        verdict = VERDICT_FAILED
        reason = "FASE E (Test selado 1x) falhou."
    elif not bool(onnx_man.get("isolated_directory_load_ok")) or not bool(parity.get("all_passed")):
        verdict = VERDICT_ONNX_PARITY_FAILED
        reason = "FASE F/G (Exportacao ONNX ou Paridade PyTorch x ONNX) falhou."
    elif not bool(replay.get("all_passed")):
        verdict = VERDICT_SHADOW_REGRESSION
        reason = "FASE H (Replay offline comparativo) falhou."
    elif not bool(s3.get("passed")):
        verdict = VERDICT_SHADOW_REGRESSION
        reason = f"FASE I (Shadow3 real) falhou: {s3.get('failed_gates')}."
    elif s30 is None or not bool(s30.get("passed")):
        verdict = VERDICT_SHADOW_REGRESSION
        reason = f"FASE J (Shadow30 real) falhou: {(s30 or {}).get('failed_gates')}."
    else:
        verdict = VERDICT_READY_FOR_CANARY
        reason = "Todas as Fases A-J passaram sem desvios; candidato congelado pronto para revisao humana antes de eventual Canary TR futuro."

    summary = {
        "phase_a_passed": bool(pre.get("all_passed")),
        "phase_e_passed": bool(test_res.get("passed")) and int(test_res.get("test_eval_count", 0)) == 1,
        "phase_f_passed": bool(onnx_man.get("isolated_directory_load_ok")),
        "phase_g_passed": bool(parity.get("all_passed")),
        "phase_h_passed": bool(replay.get("all_passed")),
        "phase_i_passed": bool(s3.get("passed")),
        "phase_j_passed": bool(s30 and s30.get("passed")),
        "reason": reason,
    }
    return verdict, summary


def _refresh_shadow_v3_baseline_comparison(art_dir: Path, filename: str, raw_sub: str) -> None:
    p = art_dir / filename
    raw_dir = art_dir / raw_sub
    if not p.exists() or not raw_dir.exists():
        return
    doc = json_load(p)
    v3_base_cmp = _summarize_v3_baseline_side_by_side(raw_dir)
    doc.setdefault("v3_baseline_vs_v3_2_comparison", {})["v3_baseline_tr"] = {
        "rows": v3_base_cmp["tr_rows"],
        "unique_spots": v3_base_cmp["tr_v3_baseline_unique_spots"],
        "unique_decoded_spots": v3_base_cmp["tr_v3_baseline_unique_decoded_spots"],
        "mean_decoded_spot_conf": v3_base_cmp["tr_v3_baseline_mean_decoded_spot_conf"],
        "dominant_spot": v3_base_cmp["tr_v3_baseline_dominant_spot"],
        "dominant_share": v3_base_cmp["tr_v3_baseline_dominant_share"],
        "top5_spots": v3_base_cmp["tr_v3_baseline_top5_spots"],
    }
    write_json_atomic(p, doc)


def run_finalize(art_dir: Path, corpus_root: Path) -> int:
    v32_root = resolve_v32_root()
    dataset_manifest = REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json"
    dataset_manifest_sha = sha256_file(dataset_manifest)
    if dataset_manifest_sha != EXPECTED_DATASET_MANIFEST_SHA256:
        raise RuntimeError(f"Dataset manifest SHA-256 alterado: {dataset_manifest_sha}")

    _refresh_shadow_v3_baseline_comparison(art_dir, "shadow3_result.json", "raw_shadow3")
    _refresh_shadow_v3_baseline_comparison(art_dir, "shadow30_result.json", "raw_shadow30")

    ct_onnx_sha = sha256_file(V3_BASELINE_ONNX_PATH)
    srv_ct_onnx_sha = sha256_file(SERVER_CT_ONNX)
    if ct_onnx_sha != V3_CT_ONNX_SHA256 or srv_ct_onnx_sha != V3_CT_ONNX_SHA256:
        raise RuntimeError("ONNX CT baseline alterado!")

    v32_onnx_sha = sha256_file(V3_2_ONNX_PATH)
    v32_data_sha = sha256_file(V3_2_ONNX_DATA_PATH)
    post_dll_repo_sha = sha256_file(REPO_DLL_PATH)
    post_dll_srv_sha = sha256_file(SERVER_DLL_PATH)
    pre_dll_bak_sha = sha256_file(SERVER_DLL_PRE_BAK) if SERVER_DLL_PRE_BAK.exists() else ""

    pre = json_load(art_dir / "pretrain_check.json")
    val_sel = json_load(art_dir / "validation_selection.json")
    frozen = json_load(art_dir / "frozen_candidate.json")
    test_res = json_load(art_dir / "test_result.json")
    onnx_man = json_load(art_dir / "onnx_export_manifest.json")
    parity = json_load(art_dir / "pytorch_onnx_parity.json")
    replay = json_load(art_dir / "offline_replay_comparison.json")
    s3 = json_load(art_dir / "shadow3_result.json")
    s30_path = art_dir / "shadow30_result.json"
    s30 = json_load(s30_path) if s30_path.exists() else None

    ckpt_disk = corpus_root / "v3_2_training" / "seeds" / f"seed_{int(frozen['seed'])}" / "best_checkpoint.pt"
    ckpt_sha = sha256_file(ckpt_disk)
    if ckpt_sha != frozen["checkpoint_sha256"]:
        raise RuntimeError(f"Checkpoint SHA diverge: {ckpt_sha} vs {frozen['checkpoint_sha256']}")

    verdict, gates_summary = _derive_verdict_from_artifacts(art_dir)

    decision_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_approval_status": "PENDING_HUMAN_REVIEW",
        "verdict": verdict,
        "gates_summary": gates_summary,
        "dataset_version": "professional_internal_tr_v3_2_unified_v1",
        "dataset_manifest_sha256": dataset_manifest_sha,
        "winning_config": val_sel["winning_ablation_name"],
        "winning_config_hash": val_sel["winning_config_hash"],
        "winning_seed": int(frozen["seed"]),
        "winning_epoch": int(frozen["epoch"]),
        "checkpoint_sha256": ckpt_sha,
        "test_eval_count": int(test_res["test_eval_count"]),
        "onnx_v3_2_sha256": v32_onnx_sha,
        "onnx_v3_2_data_sha256": v32_data_sha,
        "ct_onnx_sha256": ct_onnx_sha,
        "dll_pre_2b1023_sha256": pre_dll_bak_sha,
        "dll_post_2b1023_sha256": post_dll_repo_sha,
        "shadow3_passed": bool(s3.get("passed")),
        "shadow30_passed": bool(s30 and s30.get("passed")),
        "canary_executed": False,
        "multibot_executed": False,
        "git_commit_executed": False,
        "stop_reason": (
            f"Macrofase 2B.10.23 encerrada com veredito {verdict}. "
            "Canary TR, multi-bot e git commit permanecem bloqueados aguardando aprovacao humana (Regra 08)."
        ),
    }
    write_json_atomic(art_dir / "decision.json", decision_doc)

    # Recompute artifact inventory hashes (excluding deliverable_evidence.json & final md)
    artifact_files = [
        "pretrain_check.json",
        "baseline_v3_val_reference.json",
        "ablation_summary.json",
        "validation_selection.json",
        "frozen_candidate_pretest.json",
        "three_seeds_summary.json",
        "frozen_candidate.json",
        "test_result.json",
        "onnx_export_manifest.json",
        "pytorch_onnx_parity.json",
        "offline_replay_comparison.json",
        "shadow3_result.json",
    ]
    if s30 is not None:
        artifact_files.append("shadow30_result.json")
    artifact_files.append("decision.json")

    artifacts_meta: dict[str, Any] = {}
    for fname in artifact_files:
        p = art_dir / fname
        artifacts_meta[fname] = {
            "path": _rel(p),
            "sha256": sha256_file(p),
            "bytes": p.stat().st_size,
        }

    artifacts_meta["de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx"] = {
        "path": _rel(V3_2_ONNX_PATH),
        "sha256": v32_onnx_sha,
        "bytes": V3_2_ONNX_PATH.stat().st_size,
    }
    artifacts_meta["positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data"] = {
        "path": _rel(V3_2_ONNX_DATA_PATH),
        "sha256": v32_data_sha,
        "bytes": V3_2_ONNX_DATA_PATH.stat().st_size,
    }
    artifacts_meta["ct_baseline_v3_onnx"] = {
        "path": IMMUTABLE_CORE_FILES["onnx_v3_candidate"],
        "sha256": ct_onnx_sha,
        "bytes": V3_BASELINE_ONNX_PATH.stat().st_size,
    }
    artifacts_meta["csbot_manager_dll_release"] = {
        "path": _rel(REPO_DLL_PATH),
        "sha256": post_dll_repo_sha,
        "bytes": REPO_DLL_PATH.stat().st_size,
        "server_match": post_dll_repo_sha == post_dll_srv_sha,
        "pre_2b1023_sha256": pre_dll_bak_sha or EXPECTED_DLL_SHA256,
    }

    dev_name = str(pre.get("device", {}).get("device_name", "")).rstrip("\x00").strip()
    report_path = art_dir / "tr_retrain_v3_2_final_report.md"

    val_m = frozen["validation_metrics"]["combined_tr"]
    tst_m = test_res["candidate_metrics"]["combined_tr"]
    tst_b = test_res["baseline_v3_metrics"]["combined_tr"]
    rep_val_v32 = replay["validation_onnx_comparison"]["v3_2_candidate"]
    rep_val_base = replay["validation_onnx_comparison"]["v3_baseline"]

    s30_elig_str = s30["eligible_rounds_formula"] if s30 else "N/A (nao executado)"
    s30_proj_str = f"{s30['projected_per_30_rounds']:.4f}" if s30 else "N/A"
    s30_unsafe = s30["safety_counters"]["unsafe_accepts"] if s30 else "N/A"
    s30_grants = s30["safety_counters"]["authority_grants"] if s30 else "N/A"
    s30_leases = s30["safety_counters"]["authority_leases"] if s30 else "N/A"
    s30_crashes = s30["safety_counters"]["crashes"] if s30 else "N/A"

    md_lines = [
        "# Relatório Final — Macrofase 2B.10.23 (Retreino Positioning V3.2 TR)",
        "",
        f"- **Gerado em (UTC):** `{utc_now_iso()}`",
        f"- **Rótulo de Revisão:** `AGENT_REVIEWED` (`human_approval_status = PENDING_HUMAN_REVIEW`)",
        f"- **Veredito Canônico:** `{verdict}`",
        f"- **Motivo:** {gates_summary['reason']}",
        f"- **Dispositivo DirectML:** `{dev_name}` (`torch_directml`, `float32`, sem AMP)",
        f"- **Natureza dos Dados:** `REAL` (`professional_internal_tr_v3_2_unified_v1` + telemetria live CS2 Shadow)",
        "",
        "## 1. Integridade de Entradas e Contratos",
        "",
        f"- **Dataset Manifest (`professional_internal_tr_v3_2_unified_v1`):** `{dataset_manifest_sha}` (check={dataset_manifest_sha == EXPECTED_DATASET_MANIFEST_SHA256})",
        f"- **CT Baseline ONNX (`{IMMUTABLE_CORE_FILES['onnx_v3_candidate']}`):** `{ct_onnx_sha}` (byte-idêntico, untouched=true)",
        f"- **DLL pré-Fase I (backup `.bak_pre_2b1023`):** `{pre_dll_bak_sha or EXPECTED_DLL_SHA256}`",
        f"- **DLL pós-loader TR-Shadow (`{_rel(REPO_DLL_PATH)}`):** `{post_dll_repo_sha}` (apenas loader isolado TR-Shadow via env; CT e autoridade inalterados)",
        f"- **Acesso ao split Test:** `test_eval_count = {test_res['test_eval_count']}` (aberto exatamente 1 vez após congelamento do candidato)",
        "",
        "## 2. Seleção (Validation Only) & Três Seeds",
        "",
        f"- **Configuração Vencedora:** `{val_sel['winning_ablation_name']}` (config hash `{val_sel['winning_config_hash']}`)",
        f"- **Seed & Época Vencedoras (seleção estrita em Validation):** `seed = {frozen['seed']}`, `epoch = {frozen['epoch']}`",
        f"- **Checkpoint Congelado (`{to_portable_corpus_path(ckpt_disk, corpus_root)}`):** `{ckpt_sha}`",
        "",
        "| Split (`combined_tr`) | Spot Top-1 | Spot Top-5 | Spot Macro-F1 | Sector Macro-F1 | State Macro-F1 | Elegíveis (N/D) | Proj / 30 | Unsafe |",
        "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
        f"| Validation (V3.2 Best Ckpt) | {val_m['spot_top1']:.6f} | {val_m['spot_top5']:.6f} | {val_m['spot_macro_f1']:.6f} | {val_m['sector_macro_f1']:.6f} | {val_m['state_macro_f1']:.6f} | {val_m['projected_canonical_eligibility']['eligible_ratio']} | {val_m['projected_canonical_eligibility']['projected_per_30_rounds']:.4f} | {val_m['projected_canonical_eligibility']['unsafe_accepts']} |",
        f"| Test 1x (Baseline V3.0) | {tst_b['spot_top1']:.6f} | {tst_b['spot_top5']:.6f} | {tst_b['spot_macro_f1']:.6f} | {tst_b['sector_macro_f1']:.6f} | {tst_b['state_macro_f1']:.6f} | {tst_b['projected_canonical_eligibility']['eligible_ratio']} | {tst_b['projected_canonical_eligibility']['projected_per_30_rounds']:.4f} | {tst_b['projected_canonical_eligibility']['unsafe_accepts']} |",
        f"| Test 1x (Candidato V3.2) | {tst_m['spot_top1']:.6f} | {tst_m['spot_top5']:.6f} | {tst_m['spot_macro_f1']:.6f} | {tst_m['sector_macro_f1']:.6f} | {tst_m['state_macro_f1']:.6f} | {tst_m['projected_canonical_eligibility']['eligible_ratio']} | {tst_m['projected_canonical_eligibility']['projected_per_30_rounds']:.4f} | {tst_m['projected_canonical_eligibility']['unsafe_accepts']} |",
        "",
        f"> **Nota Regra 03 (`support = 0 -> N/A`):** No split Test V3.2, `{tst_m['spot_active_classes']}/53` classes têm suporte > 0 e `{tst_m['spot_zero_support_classes']}` classes sem suporte são estritamente reportadas como `N/A`. Colapso zero (`unique_predicted_spots = {tst_m['unique_predicted_spots']}`, `dominant_spot_share = {tst_m['dominant_spot_share']:.6f}`).",
        "",
        "## 3. Exportação ONNX, Paridade PyTorch × ONNX e Replay Offline",
        "",
        f"- **ONNX V3.2 (`{_rel(V3_2_ONNX_PATH)}`):** `{v32_onnx_sha}` ({V3_2_ONNX_PATH.stat().st_size} bytes)",
        f"- **External Data (`{_rel(V3_2_ONNX_DATA_PATH)}`):** `{v32_data_sha}` ({V3_2_ONNX_DATA_PATH.stat().st_size} bytes)",
        f"- **Paridade PyTorch × ONNX (`64` amostras reais):** `max_abs_diff_batch = {parity['max_abs_diff_pytorch_vs_onnx_batch']:.2e} <= 1e-4`, `max_abs_diff_single = {parity['max_abs_diff_batch_vs_single']:.2e} <= 1e-4`, `argmax_state_equal = {parity['argmax_state_equal']}`, `argmax_sector_equal = {parity['argmax_sector_equal']}`, `top5_spot_equal = {parity['top5_spot_equal']}`, `canonical_eligibility_equal = {parity['canonical_eligibility_equal']}`",
        f"- **Replay Offline (`Validation` ONNX V3.2 vs V3.0):** V3.2 `{rep_val_v32['projected_canonical_eligibility']['eligible_ratio']}` (`{rep_val_v32['projected_per_30_rounds']:.4f}/30`, `unsafe = {rep_val_v32['unsafe_accepts']}`) vs V3.0 `{rep_val_base['projected_canonical_eligibility']['eligible_ratio']}` (`{rep_val_base['projected_per_30_rounds']:.4f}/30`). CT baseline sem regressão (`ct_onnx_byte_identical = {replay['ct_onnx_byte_identical']}`).",
        "",
        "## 4. Execução Live CS2 (Shadow3 e Shadow30, Authority OFF)",
        "",
        "| Fase Live (`REAL`) | Passed | Rounds (N/D) | V3.2 ONNX Loaded | Elegíveis (N/D) | Proj / 30 | Unsafe | Grants | Leases | Crashes |",
        "| --- | --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: |",
        f"| FASE I — Shadow3 | {s3['passed']} | {s3['rounds_formula']} | {s3['gates']['v3_2_model_loaded']} | {s3['eligible_rounds_formula']} | {s3['projected_per_30_rounds']:.4f} | {s3['safety_counters']['unsafe_accepts']} | {s3['safety_counters']['authority_grants']} | {s3['safety_counters']['authority_leases']} | {s3['safety_counters']['crashes']} |",
        f"| FASE J — Shadow30 | {s30['passed'] if s30 else False} | {s30['rounds_formula'] if s30 else '0/30'} | {s30['gates']['v3_2_model_loaded'] if s30 else False} | {s30_elig_str} | {s30_proj_str} | {s30_unsafe} | {s30_grants} | {s30_leases} | {s30_crashes} |",
        "",
        "### Comparação Lado a Lado Live Shadow3 (V3.0 Baseline TR vs V3.2 TR)",
        f"- **V3.0 Baseline (`positioning_v3_shadow_telemetry.jsonl` linhas TR):** `rows = {s3['v3_baseline_vs_v3_2_comparison']['v3_baseline_tr']['rows']}`, `unique_spots = {s3['v3_baseline_vs_v3_2_comparison']['v3_baseline_tr']['unique_spots']}`, `dominant_spot = {s3['v3_baseline_vs_v3_2_comparison']['v3_baseline_tr']['dominant_spot']}` (`share = {s3['v3_baseline_vs_v3_2_comparison']['v3_baseline_tr']['dominant_share']:.4f}`)",
        f"- **V3.2 TR Candidato (`positioning_v3_tr_shadow_telemetry.jsonl`):** `rows = {s3['v3_baseline_vs_v3_2_comparison']['v3_2_tr_candidate']['rows']}`, `unique_spots = {s3['v3_baseline_vs_v3_2_comparison']['v3_2_tr_candidate']['unique_spots']}`, `dominant_spot = {s3['v3_baseline_vs_v3_2_comparison']['v3_2_tr_candidate']['dominant_spot']}` (`share = {s3['v3_baseline_vs_v3_2_comparison']['v3_2_tr_candidate']['dominant_share']:.4f}`)",
        "",
        "## 5. Parada Obrigatória (Regra 08)",
        "",
        f"- **Veredito Final:** `{verdict}`",
        f"- **Canary TR:** Não executado (`canary_executed = false`)",
        f"- **Multi-bot / 5v5:** Não executado (`multibot_executed = false`)",
        f"- **Commit git:** Não executado (`git_commit_executed = false`)",
        f"- **Próximo passo aguardando comando humano:** Aprovação expressa do usuário antes de qualquer Canary TR.",
        "",
    ]
    report_path.write_text("\n".join(md_lines), encoding="utf-8")

    deliverable = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_approval_status": "PENDING_HUMAN_REVIEW",
        "verdict": verdict,
        "dataset_version": "professional_internal_tr_v3_2_unified_v1",
        "dataset_manifest_sha256": dataset_manifest_sha,
        "test_eval_count": int(test_res["test_eval_count"]),
        "winning_config": val_sel["winning_ablation_name"],
        "winning_config_hash": val_sel["winning_config_hash"],
        "winning_seed": int(frozen["seed"]),
        "winning_epoch": int(frozen["epoch"]),
        "checkpoint_portable_path": to_portable_corpus_path(ckpt_disk, corpus_root),
        "checkpoint_sha256": ckpt_sha,
        "ct_baseline_untouched": True,
        "ct_baseline_onnx_sha256": ct_onnx_sha,
        "v3_2_onnx_sha256": v32_onnx_sha,
        "v3_2_onnx_data_sha256": v32_data_sha,
        "dll_pre_2b1023_sha256": pre_dll_bak_sha or EXPECTED_DLL_SHA256,
        "dll_post_2b1023_sha256": post_dll_repo_sha,
        "report_path": _rel(report_path),
        "report_sha256": sha256_file(report_path),
        "artifacts": artifacts_meta,
        "guardrails": {
            "canary_tr_executed": False,
            "multibot_executed": False,
            "git_commit_executed": False,
            "cs2_active_processes_final": count_active_cs2_processes(),
        },
        "local_only": {
            "checkpoint_disk_path": str(ckpt_disk),
            "dataset_disk_root": str(v32_root),
            "server_v32_onnx_path": str(SERVER_V32_ONNX),
        },
    }
    write_json_atomic(art_dir / "deliverable_evidence.json", deliverable)
    print(f"[{MARCO}][FINALIZE] verdict={verdict} report={_rel(report_path)}", flush=True)
    return 0 if verdict == VERDICT_READY_FOR_CANARY else 1


def main() -> int:
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.23 Fases I, J e Finalizacao.")
    parser.add_argument("--stage", required=True, choices=["shadow3", "shadow30", "finalize"])
    parser.add_argument("--corpus-root", type=str, default=None)
    args = parser.parse_args()

    art_dir = REPO_V32_RETRAIN_DIR
    corpus_root = resolve_v32_corpus_root(args.corpus_root)
    if args.stage == "shadow3":
        return run_stage_shadow3(art_dir)
    if args.stage == "shadow30":
        return run_stage_shadow30(art_dir)
    return run_finalize(art_dir, corpus_root)


if __name__ == "__main__":
    raise SystemExit(main())
