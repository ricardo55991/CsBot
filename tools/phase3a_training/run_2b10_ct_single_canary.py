import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import time
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(Path(__file__).resolve().parent))
import run_2b91_two_bot_ct as r91

OUT_DIR = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "positioning_authority_canary_v1" / "ct_single"
OUT_DIR.mkdir(parents=True, exist_ok=True)
CANARY_LOG = r91.CANARY_JSONL.parent / "positioning_one_bot_canary.jsonl"
DLL_PATH = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def run_live(target_rounds: int, max_wait_s: int, diagnostic_no_lease: bool = False):
    r91.kill_cs2()
    debug_dir = Path(r"H:\CS2_AI_Server\debug_logs")
    debug_dir.mkdir(parents=True, exist_ok=True)
    match_flag = debug_dir / "match_completed.flag"
    auto_flag = debug_dir / "auto_debug.flag"
    if match_flag.exists():
        match_flag.unlink()
    auto_flag.write_text(str(target_rounds), encoding="utf-8")

    life_jsonl = r91.CANARY_JSONL.parent / "opening_assignment_lifecycle.jsonl"
    shadow_jsonl = r91.CANARY_JSONL.parent / "positioning_shadow_telemetry.jsonl"
    for p in (r91.CANARY_JSONL, r91.AUTH_TICKS_JSONL, r91.AUTH_ACCT_JSON, life_jsonl, shadow_jsonl, CANARY_LOG):
        if p.exists():
            p.unlink()

    env = os.environ.copy()
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_TEAM_MAX_LEASES"] = "10"
    env["CSBOT_TEAM_MAX_CT_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TR_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TOTAL_LEASES"] = "10"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "true"
    if diagnostic_no_lease:
        env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "true"
    else:
        env.pop("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", None)

    args = [
        str(r91.CS2_EXE),
        "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0",
        "+mp_roundtime", "1.00", "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end",
    ]
    subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    t0 = time.time()
    try:
        while time.time() - t0 < max_wait_s:
            time.sleep(2)
            if match_flag.exists():
                time.sleep(1)
                break
            if int(time.time() - t0) % 18 < 2:
                print(f"[2B.10 CT_SINGLE] elapsed={int(time.time()-t0)}s flag={match_flag.exists()}", flush=True)
    finally:
        r91.kill_cs2()


def audit_canary(phase: str, expected_rounds: int):
    events = [json.loads(l) for l in CANARY_LOG.read_text(encoding="utf-8", errors="replace").splitlines() if l.strip()] if CANARY_LOG.exists() else []
    granted = [e for e in events if e.get("EventType") == "NEURAL_AUTHORITY_GRANTED"]
    released = [e for e in events if e.get("EventType") in ("NEURAL_AUTHORITY_RELEASED", "NEURAL_DESTINATION_REACHED", "NEURAL_FALLBACK")]
    rejected = [e for e in events if e.get("EventType") == "NEURAL_AUTHORITY_REJECTED"]
    reached = [e for e in events if e.get("EventType") == "NEURAL_DESTINATION_REACHED"]
    auth_acct = json.loads(r91.AUTH_ACCT_JSON.read_text(encoding="utf-8")) if r91.AUTH_ACCT_JSON.exists() else {}
    residue = auth_acct.get("accounting_residue", 0) if isinstance(auth_acct, dict) else 0

    grants_per_round = defaultdict(int)
    for g in granted:
        grants_per_round[g.get("RoundId")] += 1
    max_per_round = max(grants_per_round.values(), default=0)
    wrong_side = sum(1 for g in granted if g.get("Team") != "CT" or g.get("NeuralSector") == "T")

    if CANARY_LOG.exists():
        shutil.copy2(CANARY_LOG, OUT_DIR / "positioning_one_bot_canary.jsonl")

    summary = {
        "marco": "2B.10",
        "phase": phase,
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "dll_sha256": sha256_file(DLL_PATH) if DLL_PATH.exists() else "",
        "expected_rounds": expected_rounds,
        "granted_count": len(granted),
        "max_grants_per_round": max_per_round,
        "reached_count": len(reached),
        "rejected_count": len(rejected),
        "released_events_count": len(released),
        "wrong_side_grants": wrong_side,
        "accounting_residue": residue,
        "grants": granted,
    }
    return summary


def run_diagnostic():
    print("=== MARCO 2B.10.1 DIAGNOSTIC (1 ROUND SHADOW BLOCKED, NO LEASE) ===", flush=True)
    run_live(target_rounds=1, max_wait_s=240, diagnostic_no_lease=True)
    events = [json.loads(l) for l in CANARY_LOG.read_text(encoding="utf-8", errors="replace").splitlines() if l.strip()] if CANARY_LOG.exists() else []
    auth_acct = json.loads(r91.AUTH_ACCT_JSON.read_text(encoding="utf-8")) if r91.AUTH_ACCT_JSON.exists() else {}
    residue = auth_acct.get("accounting_residue", 0) if isinstance(auth_acct, dict) else 0
    if CANARY_LOG.exists():
        shutil.copy2(CANARY_LOG, OUT_DIR / "positioning_one_bot_canary.jsonl")

    win5 = [e for e in events if e.get("WindowSampleCount") == 5]
    sec_pos = [e for e in events if (e.get("StableSectorCount") or 0) > 0]
    spot_pos = [e for e in events if (e.get("StableSpotCount") or 0) > 0]
    tr_spots_ct = [e for e in events if str(e.get("NeuralSpot", "")).startswith("tr_")]
    margins = sorted({round(float(e.get("Margin") or 0.0), 6) for e in events})
    rounds = sorted({e.get("RoundId") for e in events if e.get("RoundId")})
    granted = [e for e in events if e.get("EventType") == "NEURAL_AUTHORITY_GRANTED"]

    from collections import Counter
    reasons = dict(Counter(e.get("Reason") for e in events))

    (OUT_DIR / "stability_window_diagnostic.json").write_text(json.dumps({"total_events": len(events), "window_5_samples_count": len(win5), "stable_sector_pos_count": len(sec_pos), "stable_spot_pos_count": len(spot_pos)}, indent=2) + "\n", encoding="utf-8")
    (OUT_DIR / "rejection_taxonomy_diagnostic.json").write_text(json.dumps({"reasons": reasons}, indent=2) + "\n", encoding="utf-8")
    (OUT_DIR / "masked_margin_diagnostic.json").write_text(json.dumps({"distinct_margins_count": len(margins), "sample_margins": margins[:10], "margin_sources": list({e.get("MarginSource") for e in events})}, indent=2) + "\n", encoding="utf-8")
    (OUT_DIR / "ct_spot_mask_diagnostic.json").write_text(json.dumps({"tr_spots_in_ct_events": len(tr_spots_ct)}, indent=2) + "\n", encoding="utf-8")
    (OUT_DIR / "short_round_boundary_diagnostic.json").write_text(json.dumps({"captured_round_ids": rounds, "distinct_rounds": len(rounds), "granted_count": len(granted), "residue": residue}, indent=2) + "\n", encoding="utf-8")

    passed = len(win5) > 0 and len(sec_pos) > 0 and len(spot_pos) > 0 and len(tr_spots_ct) == 0 and len(rounds) == 1 and len(granted) == 0 and residue == 0
    verdict = "POSITIONING_STABILITY_GATE_DIAGNOSTIC_PASSED" if passed else "POSITIONING_STABILITY_GATE_DIAGNOSTIC_FAILED"
    print(f"DIAG_2B101_VERDICT={verdict} events={len(events)} win5={len(win5)} sec_pos={len(sec_pos)} spot_pos={len(spot_pos)} tr_spots_ct={len(tr_spots_ct)} margins={len(margins)} rounds={rounds} granted={len(granted)} residue={residue}", flush=True)
    if not passed:
        sys.exit(2)


def run_short():
    print("=== MARCO 2B.10.1 SHORT VERIFICATION (3 ROUNDS CT_SINGLE) ===", flush=True)
    run_live(target_rounds=3, max_wait_s=420, diagnostic_no_lease=False)
    s = audit_canary("short_live_verification", 3)
    events = [json.loads(l) for l in CANARY_LOG.read_text(encoding="utf-8", errors="replace").splitlines() if l.strip()] if CANARY_LOG.exists() else []
    rounds = sorted({e.get("RoundId") for e in events if e.get("RoundId")})
    s["captured_round_ids"] = rounds
    s["first_round_id"] = rounds[0] if rounds else None
    s["last_round_id"] = rounds[-1] if rounds else None
    passed = s["max_grants_per_round"] <= 1 and s["wrong_side_grants"] == 0 and s["accounting_residue"] == 0 and len(rounds) == 3 and max(rounds or [0]) <= 3
    if not passed:
        verdict = "POSITIONING_ONE_BOT_SHORT_CANARY_FAILED"
    elif s["granted_count"] == 0:
        verdict = "POSITIONING_CANARY_INSUFFICIENT_ELIGIBLE_SAMPLES"
    else:
        verdict = "POSITIONING_ONE_BOT_SHORT_CANARY_APPROVED"
    s["verdict"] = verdict
    (OUT_DIR / "short_live_verification.json").write_text(json.dumps(s, indent=2) + "\n", encoding="utf-8")
    print(f"SHORT_2B10_VERDICT={verdict} granted={s['granted_count']} max_per_rnd={s['max_grants_per_round']} rounds={rounds} rejected={s['rejected_count']} wrong_side={s['wrong_side_grants']} residue={s['accounting_residue']}", flush=True)
    if verdict == "POSITIONING_ONE_BOT_SHORT_CANARY_FAILED":
        sys.exit(2)


def run_canary():
    print("=== MARCO 2B.10 FULL CANARY (10 ROUNDS CT_SINGLE) ===", flush=True)
    run_live(target_rounds=10, max_wait_s=1200)
    s = audit_canary("ct_single_10_rounds", 10)
    verdict = "POSITIONING_ONE_BOT_CT_CANARY_APPROVED_FOR_TR" if (s["granted_count"] >= 5 and s["max_grants_per_round"] <= 1 and s["wrong_side_grants"] == 0 and s["accounting_residue"] == 0) else (
        "POSITIONING_CANARY_INSUFFICIENT_ELIGIBLE_SAMPLES" if s["granted_count"] < 5 else "POSITIONING_ONE_BOT_CT_CANARY_FAILED"
    )
    s["verdict"] = verdict
    (OUT_DIR / "neural_authority_metrics.json").write_text(json.dumps(s, indent=2) + "\n", encoding="utf-8")
    (OUT_DIR / "findings.json").write_text(json.dumps({"marco": "2B.10", "verdict": verdict, "granted": s["granted_count"], "residue": s["accounting_residue"]}, indent=2) + "\n", encoding="utf-8")
    print(f"CANARY_2B10_VERDICT={verdict} granted={s['granted_count']} reached={s['reached_count']} rejected={s['rejected_count']} residue={s['accounting_residue']}", flush=True)


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--diagnostic", action="store_true")
    p.add_argument("--short", action="store_true")
    p.add_argument("--canary", action="store_true")
    a = p.parse_args()
    if a.diagnostic:
        run_diagnostic()
    elif a.short:
        run_short()
    elif a.canary:
        run_canary()
