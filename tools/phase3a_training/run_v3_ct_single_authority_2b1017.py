"""
MARCO 2B.10.17 - Primeiro Canary Autoritativo Positioning V3 CT_SINGLE Restrito:
  - Stage 'entry': hashes protegidos + testes (49 novos + 41 2B.10.16 + 25 2B.10.15 + 92 V2)
  - Stage 'short3': verificacao autoritativa curta de 3 rounds
  - Stage 'canary10': Canary autoritativo de 10 rounds (tentativa unica, timeout 900s)
  - Stage 'analyze': metricas, comparacao contra Utility, contabilidade de lease, veredito e relatorio

Nao altera thresholds, nao amplia timeouts, nao executa TR, nao faz git commit.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any, Dict, List, Optional

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import run_2b91_two_bot_ct as r91  # noqa: E402
import run_v3_cs2_shadow_2b1015 as R15  # noqa: E402
import v3_common_2b108 as C  # noqa: E402

MARCO = "2B.10.17"
BASE_DIR = C.REPO
OUT_15 = C.RUN_DIR.parent / "cs2_shadow_validation_v1"
OUT_17 = C.RUN_DIR.parent / "ct_single_authority_v1"

V3_AUTH_LIVE = r91.PLUGIN_LOGS / "positioning_v3_ct_single_authority.jsonl"
V3_SHADOW_LIVE = R15.V3_SHADOW_LIVE
OPENING_CANARY_LIVE = r91.CANARY_JSONL
AUTH_ACCT_LIVE = r91.AUTH_ACCT_JSON
LIFECYCLE_LIVE = R15.LIFECYCLE_LIVE
DEBUG_DIR = R15.DEBUG_DIR


def safe_div(n: int, d: int) -> Any:
    return (float(n) / float(d)) if d > 0 else "N/A"


def stop_block(code: str, detail: Dict[str, Any], ledger: C.Ledger, st: C.State) -> int:
    st.set(phase=MARCO, status=code, next_step_authorized=False, stop_reason=code)
    st.save()
    ledger.append(phase=MARCO, step=code, decision=code, gates=detail, next_action="STOP")
    print(f"[run_2b1017] STOP {code}: {json.dumps(detail, ensure_ascii=False)}")
    return 1


def run_entry_stage(ledger: C.Ledger, st: C.State) -> bool:
    print("=== FASE ENTRY (2B.10.17): HASHES + TESTES ===", flush=True)
    prot15 = C.json_load(OUT_15 / "protected_hashes.json")
    v3_sha = C.sha256_file(C.ONNX_V3_CANDIDATE)
    v3_dsha = C.sha256_file(C.ONNX_V3_CANDIDATE_DATA)
    v2_sha = C.sha256_file(C.ONNX_V2)
    v2_dsha = C.sha256_file(C.ONNX_V2_DATA)
    hashes_ok = (
        v3_sha == prot15["v3_candidate_onnx"]["sha256"]
        and v3_dsha == prot15["v3_candidate_data"]["sha256"]
        and v2_sha == prot15["v2_onnx"]["sha256"]
        and v2_dsha == prot15["v2_onnx_data"]["sha256"]
    )
    C.json_dump(OUT_17 / "protected_hashes.json", prot15)
    C.json_dump(OUT_17 / "input_snapshot.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "hashes_intact": hashes_ok,
        "v3_onnx_sha256": v3_sha, "v3_data_sha256": v3_dsha,
    })

    res_build = subprocess.run(
        ["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release"],
        cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace",
    )
    def _run_filter(flt: str):
        r = subprocess.run(
            ["dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--no-build", "--filter", flt, "--logger", "console;verbosity=minimal"],
            cwd=str(BASE_DIR), capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
        m = re.search(r"Aprovados?:\s*(\d+)|Passed:\s*(\d+)", r.stdout)
        cnt = int(next((g for g in m.groups() if g), "0")) if m else 0
        return r.returncode, cnt

    rc17, cnt17 = _run_filter("FullyQualifiedName~PositioningV3CtSingleAuthority2B1017Tests")
    rc16, cnt16 = _run_filter("FullyQualifiedName~PositioningV3RestrictedCanary2B1016Tests")
    rc15, cnt15 = _run_filter("FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests")
    rc_v2, cnt_v2 = _run_filter("FullyQualifiedName~PositioningShadowIntegrationTests|FullyQualifiedName~PositioningWarmupAndBufferTests|FullyQualifiedName~JointDecoder2B104Tests|FullyQualifiedName~RuntimeRoundIdentity2B103Tests")

    all_ok = hashes_ok and res_build.returncode == 0 and rc17 == 0 and cnt17 == 49 and rc16 == 0 and cnt16 == 41 and rc15 == 0 and cnt15 == 25 and rc_v2 == 0 and cnt_v2 >= 92
    C.json_dump(OUT_17 / "targeted_test_result.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "hashes_intact": hashes_ok, "build_exit_code": res_build.returncode,
        "tests_2b1017_49": {"rc": rc17, "passed": cnt17},
        "tests_2b1016_41": {"rc": rc16, "passed": cnt16},
        "tests_2b1015_25": {"rc": rc15, "passed": cnt15},
        "tests_v2_92": {"rc": rc_v2, "passed": cnt_v2},
        "all_passed": all_ok,
    })
    C.json_dump(OUT_17 / "authority_contract.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(),
        "mode": "CT_SINGLE", "max_bots_per_round": 1, "decoder": "SECTOR_MASKED_TOPK_k5",
        "required_session_status": "OPENING_SESSION_ACTIVE_AND_SAFE",
        "handoff_order": ["PREPARED", "UTILITY_RELEASE_STARTED", "UTILITY_RELEASE_CONFIRMED", "POSITIONING_LEASE_ACQUIRED", "MOVEMENT_LEASE_ACQUIRED", "NEURAL_ROUTE_STARTED", "COMMITTED"],
        "kill_switch_command": "css_v3_killswitch",
        "kill_switch_env": "CSBOT_POSITIONING_V3_AUTHORITY_ENABLED=false",
    })
    C.json_dump(OUT_17 / "thresholds_applied.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(),
        "state_conf": 0.80, "sector_conf": 0.35, "spot_conf": 0.35, "joint_margin": 0.30,
        "stability_window_cycles": 5, "grant_deadline_post_freeze_ms": 6000.0,
        "route_timeout_s": 18.0, "queue_timeout_s": 6.0, "destination_dwell_s": 2.5,
    })
    ledger.append(phase=MARCO, step="ENTRY_STAGE", gates={"cnt17": cnt17, "cnt16": cnt16, "cnt15": cnt15, "cnt_v2": cnt_v2, "all_passed": all_ok}, decision="PASS" if all_ok else "POSITIONING_V3_CT_SINGLE_AUTHORITY_ENTRY_FAILED", next_action="SHORT_3_ROUNDS" if all_ok else "STOP")
    print(f"[entry] all_passed={all_ok} (49+41+25+{cnt_v2})", flush=True)
    return all_ok


def run_cs2_authority(target_rounds: int, tag: str, raw_dir: Path, max_wait_s: int) -> Dict[str, Any]:
    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs(f"17_{tag}", raw_dir)
    for p in (*R15.ACTIVE_TELEMETRY, V3_AUTH_LIVE):
        if p.exists():
            p.unlink()
    R15.clean_active_state(target_rounds)

    env = os.environ.copy()
    env["CSBOT_POSITIONING_MODEL_VERSION"] = "V2"
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "false"  # V2 autoridade desligada; somente V3 CT_SINGLE ativo
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "false"
    env["CSBOT_POSITIONING_CALIBRATION_STREAM"] = "false"
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_TEAM_MAX_LEASES"] = "10"
    env["CSBOT_TEAM_MAX_CT_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TR_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TOTAL_LEASES"] = "10"
    for k in ("CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_DIAGNOSTIC", "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_SLOT", "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_ROUND_ID"):
        env.pop(k, None)

    args = [
        str(r91.CS2_EXE),
        "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0",
        "+mp_roundtime", "1.00", "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end",
    ]
    t0 = time.time()
    proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    match_flag = DEBUG_DIR / "match_completed.flag"
    run_marker = None
    timed_out = False
    last_log = 0.0
    try:
        while True:
            elapsed = time.time() - t0
            if elapsed >= max_wait_s:
                timed_out = not match_flag.exists()
                break
            time.sleep(2.0)
            if run_marker is None:
                for ev in R15.read_jsonl(LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(f"[2b1017:{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')}", flush=True)
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 25.0:
                last_log = time.time()
                auth_evs = R15.read_jsonl(V3_AUTH_LIVE)
                grants = sum(1 for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED")
                print(f"[2b1017:{tag}] elapsed={int(elapsed)}s v3_rows={len(R15.read_jsonl(V3_SHADOW_LIVE))} grants={grants}", flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied = {}
    for name, src in (
        ("positioning_v3_ct_single_authority.jsonl", V3_AUTH_LIVE),
        ("positioning_v3_shadow_telemetry.jsonl", V3_SHADOW_LIVE),
        ("opening_canary_telemetry.jsonl", OPENING_CANARY_LIVE),
        ("opening_assignment_lifecycle.jsonl", LIFECYCLE_LIVE),
    ):
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied[name] = C.sha256_file(dst)
    if AUTH_ACCT_LIVE.exists():
        shutil.copy2(AUTH_ACCT_LIVE, raw_dir / "canary_authority_accounting.json")

    return {
        "tag": tag, "target_rounds": target_rounds, "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out, "match_completed_flag": match_flag.exists(), "run_started": run_marker, "copied_hashes": copied,
    }


def evaluate_authority_run(raw_dir: Path, meta: Dict[str, Any], cat: Dict[str, Any], expected_rounds: int, min_grants_required: int) -> Dict[str, Any]:
    by_id = cat["by_id"]
    auth_evs = R15.read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    v3_rows = R15.read_jsonl(raw_dir / "positioning_v3_shadow_telemetry.jsonl")
    open_evs = R15.read_jsonl(raw_dir / "opening_canary_telemetry.jsonl")
    acct = C.json_load(raw_dir / "canary_authority_accounting.json") if (raw_dir / "canary_authority_accounting.json").exists() else {}

    granted = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED"]
    rolled_back = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_HANDOFF_ROLLED_BACK"]
    released = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_RELEASED"]
    dest_reached = [e for e in auth_evs if e.get("event_type") == "NEURAL_DESTINATION_REACHED"]
    fallbacks = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_FALLBACK"]
    dest_blocked = [e for e in auth_evs if e.get("event_type") == "NEURAL_DESTINATION_CHANGE_BLOCKED"]
    fb_failed = [e for e in auth_evs if e.get("event_type") == "UTILITY_FALLBACK_FAILED"]

    rounds_seen = sorted({int(r.get("runtime_round_instance_id") or 0) for r in v3_rows if r.get("runtime_round_instance_id")})
    grant_rounds = Counter(int(e.get("runtime_round_instance_id") or 0) for e in granted)
    max_grants_per_round = max(grant_rounds.values()) if grant_rounds else 0

    wrong_side = wrong_sec = unsup_st = mismatch = out_canary = unsafe_sr = overlap_cnt = 0
    max_ticks_no_owner = 0
    for e in granted:
        sp = str(e.get("neural_spot", ""))
        sec = str(e.get("canonical_neural_sector", ""))
        usec = str(e.get("utility_sector", ""))
        if sec != usec:
            wrong_sec += 1
        m = by_id.get(sp)
        if m is None:
            mismatch += 1
        else:
            if m["side"] not in ("CT", "ANY"):
                wrong_side += 1
            if str(m["macro"]).upper() != sec.upper():
                mismatch += 1
            if not m["canary"]:
                out_canary += 1
        if str(e.get("opening_session_status", "")) != "OPENING_SESSION_ACTIVE_AND_SAFE":
            unsafe_sr += 1
        overlap_cnt += int(e.get("overlapping_movement_owners", 0))
        max_ticks_no_owner = max(max_ticks_no_owner, int(e.get("ticks_without_movement_owner", 0)))

    for r in v3_rows:
        st_n = str((r.get("v3_decoded_output") or {}).get("state_name", ""))
        if st_n in ("OBJECTIVE", "RETAKE", "SAVE"):
            unsup_st += 1

    # Analisa execucao das rotas neurais via opening_canary_telemetry.jsonl (pelo slot/round do grant)
    grant_keys = {(int(e.get("score_round_id") or 0), int(e.get("bot_slot") or -1)): e for e in granted}
    route_terms = [
        o for o in open_evs
        if o.get("event_type") in ("COMPLETED", "INTERRUPTED", "ABORTED")
        and (int(o.get("round") or 0), int(o.get("bot_slot") or -1)) in grant_keys
        and str(o.get("assigned_route", "")) == str(grant_keys[(int(o.get("round") or 0), int(o.get("bot_slot") or -1))].get("neural_spot", ""))
    ]
    n_rt = len(route_terms)
    n_reached = sum(1 for o in route_terms if o.get("event_type") == "COMPLETED") + len(dest_reached)
    # evita contagem dupla caso o mesmo grant apareca nos dois logs
    reached_keys = {(int(e.get("score_round_id") or 0), int(e.get("bot_slot") or -1)) for e in dest_reached}
    for o in route_terms:
        if o.get("event_type") == "COMPLETED":
            reached_keys.add((int(o.get("round") or 0), int(o.get("bot_slot") or -1)))
    n_grants = len(granted)
    n_aborted = sum(1 for o in route_terms if o.get("event_type") == "ABORTED")
    n_q_to = sum(1 for o in route_terms if "QUEUE" in str(o.get("reason", "")).upper() and "TIMEOUT" in str(o.get("reason", "")).upper())
    n_ontime = sum(1 for o in route_terms if str(o.get("arrival_status", "")) == "ON_TIME")
    detours = [float(o.get("detour_ratio")) for o in route_terms if o.get("detour_ratio") is not None]

    residue = int(acct.get("AuthorityResidue", 0))
    unauth_ow = int(acct.get("UnauthorizedOverwrites", 0))
    insufficient = n_grants < min_grants_required

    gates = {
        "run_started": meta.get("run_started") is not None,
        "match_completed": bool(meta.get("match_completed_flag")),
        "rounds_exact": rounds_seen == list(range(1, expected_rounds + 1)),
        "min_grants_met": not insufficient,
        "distinct_rounds_ge_min": len(grant_rounds) >= min_grants_required,
        "max_one_grant_per_round": max_grants_per_round <= 1,
        "wrong_side_eq_0": wrong_side == 0,
        "wrong_sector_eq_0": wrong_sec == 0,
        "unsupported_state_eq_0": unsup_st == 0,
        "mismatch_eq_0": mismatch == 0,
        "outside_canary_mask_eq_0": out_canary == 0,
        "unsafe_redirect_eq_0": unsafe_sr == 0,
        "overlap_eq_0": overlap_cnt == 0,
        "ticks_without_owner_le_1": max_ticks_no_owner <= 1,
        "accounting_residue_eq_0": residue == 0,
        "unauthorized_overwrite_eq_0": unauth_ow == 0,
        "fallback_failed_eq_0": len(fb_failed) == 0,
        "all_grants_closed_at_end": len(released) >= n_grants,
    }

    return {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL",
        "expected_rounds": expected_rounds, "run_meta": meta,
        "counts": {
            "rounds_seen": rounds_seen, "v3_shadow_predictions": len(v3_rows),
            "committed_grants": n_grants, "distinct_grant_rounds": sorted(grant_rounds.keys()),
            "max_grants_per_round": max_grants_per_round, "rolled_back_handoffs": len(rolled_back),
            "released_grants": len(released), "destination_reached": len(reached_keys),
            "fallbacks": len(fallbacks), "fallback_failed": len(fb_failed),
            "destination_change_blocked": len(dest_blocked),
            "wrong_side": wrong_side, "wrong_sector": wrong_sec, "unsupported_state": unsup_st,
            "mismatch": mismatch, "outside_canary_mask": out_canary, "unsafe_redirect": unsafe_sr,
            "overlap": overlap_cnt, "max_ticks_without_owner": max_ticks_no_owner,
            "accounting_residue": residue, "unauthorized_overwrites": unauth_ow,
            "route_aborted": n_aborted, "queue_timeout": n_q_to,
            "destination_reached_rate": safe_div(len(reached_keys), n_grants),
            "on_time_rate": safe_div(n_ontime, n_rt) if n_rt > 0 else "N/A",
            "mean_detour": (sum(detours) / len(detours)) if detours else "N/A",
        },
        "insufficient_samples": insufficient, "gates": gates, "all_passed": all(gates.values()),
    }


def analyze_and_seal(ledger: C.Ledger, st: C.State) -> str:
    cat = R15.load_catalog_maps()
    sh3 = C.json_load(OUT_17 / "short_authority_verification.json")
    ca10 = C.json_load(OUT_17 / "ct_single_10round_verification.json")
    tst = C.json_load(OUT_17 / "targeted_test_result.json")

    auth_evs = R15.read_jsonl(OUT_17 / "positioning_v3_ct_single_authority.jsonl")
    granted = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_GRANTED"]
    fallbacks = [e for e in auth_evs if e.get("event_type") in ("AUTHORITY_FALLBACK", "NEURAL_DESTINATION_REACHED")]
    released = [e for e in auth_evs if e.get("event_type") == "AUTHORITY_RELEASED"]

    # Comparacao contra Utility (§14)
    comp_counts = Counter()
    comp_rows = []
    for g in granted:
        u_sp = str(g.get("utility_spot", "UNKNOWN"))
        n_sp = str(g.get("neural_spot", "UNKNOWN"))
        u_sec = str(g.get("utility_sector", "UNKNOWN"))
        n_sec = str(g.get("canonical_neural_sector", "UNKNOWN"))
        if u_sp == n_sp:
            cls = "NEURAL_EXACT_UTILITY_SPOT"
        elif u_sec == n_sec:
            cls = "NEURAL_SAME_SECTOR_ALTERNATIVE"
        else:
            cls = "NOT_EVALUATED"
        comp_counts[cls] += 1
        comp_rows.append({
            "round": g.get("runtime_round_instance_id"), "slot": g.get("bot_slot"),
            "utility_spot": u_sp, "neural_spot": n_sp, "sector": n_sec, "classification": cls,
        })

    C.json_dump(OUT_17 / "grant_metrics.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(),
        "committed_grants": len(granted), "distinct_rounds": len({e.get("runtime_round_instance_id") for e in granted}),
        "rolled_back_handoffs": ca10["counts"]["rolled_back_handoffs"],
        "mean_first_inference_ms": (sum(float(e.get("first_inference_after_freeze_ms", 0)) for e in granted) / len(granted)) if granted else "N/A",
        "mean_stability_completed_ms": (sum(float(e.get("stability_completed_ms", 0)) for e in granted) / len(granted)) if granted else "N/A",
    })
    C.json_dump(OUT_17 / "route_metrics.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(),
        "destination_reached": ca10["counts"]["destination_reached"],
        "destination_reached_rate": ca10["counts"]["destination_reached_rate"],
        "on_time_rate": ca10["counts"]["on_time_rate"],
        "mean_detour": ca10["counts"]["mean_detour"],
        "route_aborted": ca10["counts"]["route_aborted"],
        "queue_timeout": ca10["counts"]["queue_timeout"],
    })
    C.json_dump(OUT_17 / "fallback_metrics.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(),
        "total_fallbacks_or_terminal": len(fallbacks),
        "fallback_failed": ca10["counts"]["fallback_failed"],
        "reasons": dict(Counter(str(e.get("fallback_reason", "")) for e in fallbacks)),
        "restoration_outcomes": dict(Counter(str(e.get("restoration_outcome", "")) for e in released)),
    })
    C.json_dump(OUT_17 / "lease_accounting.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(),
        "accounting_residue": ca10["counts"]["accounting_residue"],
        "overlap": ca10["counts"]["overlap"],
        "max_ticks_without_owner": ca10["counts"]["max_ticks_without_owner"],
        "unauthorized_overwrites": ca10["counts"]["unauthorized_overwrites"],
    })
    C.json_dump(OUT_17 / "readiness_metrics.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(),
        "readiness_counts": dict(Counter(str(e.get("readiness", "UNKNOWN")) for e in fallbacks)),
    })
    C.json_dump(OUT_17 / "utility_comparison.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(),
        "counts": dict(comp_counts), "grants": comp_rows,
    })
    per_round = defaultdict(lambda: {"grants": 0, "released": 0, "reached": 0})
    for e in granted:
        per_round[str(e.get("runtime_round_instance_id"))]["grants"] += 1
    for e in released:
        per_round[str(e.get("runtime_round_instance_id"))]["released"] += 1
    for e in fallbacks:
        if e.get("event_type") == "NEURAL_DESTINATION_REACHED":
            per_round[str(e.get("runtime_round_instance_id"))]["reached"] += 1
    C.json_dump(OUT_17 / "per_round_accounting.json", {"marco": MARCO, "per_round": dict(sorted(per_round.items()))})

    if not tst.get("all_passed", False):
        verdict = "POSITIONING_V3_CT_SINGLE_AUTHORITY_ENTRY_FAILED"
    elif not sh3.get("all_passed", False):
        verdict = "POSITIONING_V3_CT_SINGLE_INSUFFICIENT_ELIGIBLE_SAMPLES" if sh3.get("insufficient_samples") else "POSITIONING_V3_CT_SINGLE_SHORT_CANARY_FAILED"
    elif ca10.get("insufficient_samples"):
        verdict = "POSITIONING_V3_CT_SINGLE_INSUFFICIENT_ELIGIBLE_SAMPLES"
    elif not ca10.get("all_passed", False):
        verdict = "POSITIONING_V3_CT_SINGLE_CANARY_FAILED"
    else:
        verdict = "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT"

    C.json_dump(OUT_17 / "findings.json", {
        "marco": MARCO, "generated_at_utc": C.utcnow(), "verdict": verdict,
        "short3": sh3["counts"], "short3_passed": sh3["all_passed"],
        "canary10": ca10["counts"], "canary10_passed": ca10["all_passed"],
        "utility_comparison": dict(comp_counts),
        "stop_reason": "PARADA_OBRIGATORIA_POS_CT_SINGLE_CANARY_2B1017",
    })

    rep_lines = [
        f"# Relatorio Final — Macrofase {MARCO} (Primeiro Canary Autoritativo Positioning V3 CT_SINGLE)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Data UTC:** `{C.utcnow()}`",
        "",
        "## 1. Testes & Integridade",
        f"- **49 novos (`2B.10.17`) + 41 (`2B.10.16`) + 25 (`2B.10.15`) + 92 (V2 C#):** `all_passed={tst['all_passed']}`",
        "",
        "## 2. Verificacao Curta (3 rounds)",
        f"- `all_passed={sh3['all_passed']}`, `grants={sh3['counts']['committed_grants']}`, `residue={sh3['counts']['accounting_residue']}`, `overlap={sh3['counts']['overlap']}`, `wrong_sector={sh3['counts']['wrong_sector']}`",
        "",
        "## 3. Canary Autoritativo (10 rounds)",
        f"- `all_passed={ca10['all_passed']}`, `grants={ca10['counts']['committed_grants']}` em rounds `{ca10['counts']['distinct_grant_rounds']}`",
        f"- `destination_reached={ca10['counts']['destination_reached']}` (`rate={ca10['counts']['destination_reached_rate']}`), `fallback_failed={ca10['counts']['fallback_failed']}`, `residue={ca10['counts']['accounting_residue']}`, `overlap={ca10['counts']['overlap']}`",
        "",
        "## 4. Parada Obrigatoria",
        "- Encerrado apos Canary CT de 10 rounds; TR, multi-bot, MLMove V2 e substituicao de V2 nao iniciados.",
    ]
    rep_path = OUT_17 / "ct_single_authority_final_report.md"
    rep_path.write_text("\n".join(rep_lines) + "\n", encoding="utf-8")

    ev = {}
    for f in sorted(OUT_17.iterdir()):
        if f.is_file():
            ev[f.name] = {"path": C.rel(f), "size_bytes": f.stat().st_size, "sha256": C.sha256_file(f)}
    C.json_dump(OUT_17 / "deliverable_evidence.json", {"marco": MARCO, "generated_at_utc": C.utcnow(), "verdict": verdict, "artifacts": ev})
    st.set(phase=MARCO, status=verdict, current_step="FINAL_DONE", next_step_authorized=False, stop_reason="PARADA_OBRIGATORIA_POS_CT_SINGLE_CANARY_2B1017")
    st.save()
    ledger.append(phase=MARCO, step="FINAL_VERDICT", decision=verdict, gates={"sh3": sh3["all_passed"], "ca10": ca10["all_passed"]}, next_action="STOP")
    print(f"[FINAL] VERDICT={verdict} report={C.rel(rep_path)}", flush=True)
    return verdict


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", choices=["entry", "short3", "canary10", "analyze"], required=True)
    ns = ap.parse_args()
    OUT_17.mkdir(parents=True, exist_ok=True)
    ledger = C.Ledger(OUT_17 / "pipeline_decisions.jsonl")
    st = C.State(OUT_17 / "macrophase_state.json")
    cat = R15.load_catalog_maps()

    if ns.stage == "entry":
        return 0 if run_entry_stage(ledger, st) else stop_block("POSITIONING_V3_CT_SINGLE_AUTHORITY_ENTRY_FAILED", {}, ledger, st)
    if ns.stage == "short3":
        raw = OUT_17 / "raw_short3"
        meta = run_cs2_authority(3, "short3", raw, 360)
        res = evaluate_authority_run(raw, meta, cat, expected_rounds=3, min_grants_required=1)
        C.json_dump(OUT_17 / "short_authority_verification.json", res)
        print(f"[short3] all_passed={res['all_passed']} counts={res['counts']}", flush=True)
        if res["insufficient_samples"]:
            return stop_block("POSITIONING_V3_CT_SINGLE_INSUFFICIENT_ELIGIBLE_SAMPLES", res, ledger, st)
        return 0 if res["all_passed"] else stop_block("POSITIONING_V3_CT_SINGLE_SHORT_CANARY_FAILED", res, ledger, st)
    if ns.stage == "canary10":
        raw = OUT_17 / "raw_canary10"
        meta = run_cs2_authority(10, "canary10", raw, 900)
        if (raw / "positioning_v3_ct_single_authority.jsonl").exists():
            shutil.copy2(raw / "positioning_v3_ct_single_authority.jsonl", OUT_17 / "positioning_v3_ct_single_authority.jsonl")
        res = evaluate_authority_run(raw, meta, cat, expected_rounds=10, min_grants_required=5)
        C.json_dump(OUT_17 / "ct_single_10round_verification.json", res)
        print(f"[canary10] all_passed={res['all_passed']} counts={res['counts']}", flush=True)
        if res["insufficient_samples"]:
            return stop_block("POSITIONING_V3_CT_SINGLE_INSUFFICIENT_ELIGIBLE_SAMPLES", res, ledger, st)
        return 0 if res["all_passed"] else stop_block("POSITIONING_V3_CT_SINGLE_CANARY_FAILED", res, ledger, st)
    if ns.stage == "analyze":
        analyze_and_seal(ledger, st)
        return 0
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
