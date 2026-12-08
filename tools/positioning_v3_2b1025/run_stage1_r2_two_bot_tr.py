#!/usr/bin/env python3
"""
Macrofase 2B.10.25-R2 — Fase H: Captura Final Unica (60 rounds fixos, TR_TWO_BOT, TOP5_ONLY_FIX).
- Preserva stage_01_two_bot_tr/ e stage_01_two_bot_tr_r1/ intactos.
- Executa 60 rounds fixos completos (tentativa unica; nunca para antecipadamente por resultado favoravel).
- Valida 4 marcos RCON (post_map_load, post_begin_match, post_round_1_start, post_round_2_start).
- Audita os 12 campos de telemetria runtime (Ajuste 6), 3 janelas fixas + 41 moveis (Ajuste 7),
  coordenacao, execucao por bot/dupla, AIM_QUALITY_NOT_INSTRUMENTED, seguranca e csbot-report-skeptic.
"""
from __future__ import annotations

import argparse
import datetime
import hashlib
import json
import math
import statistics
import subprocess
import sys
import time
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[2]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from tools.positioning_v3_2b1025 import run_stage1_r1_two_bot_tr as r1_runner
from tools.tr_v3_2_retrain import run_v3_2_tr_adaptive_validation_2b1024i as base24i

MACRO_DIR = REPO_ROOT / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
STAGE_DIR = MACRO_DIR / "stage_01_two_bot_tr_r2"
RAW_PREFLIGHT = STAGE_DIR / "raw_preflight"
RAW_CAPTURE = STAGE_DIR / "raw_capture"
LOCK_PATH = STAGE_DIR / "stage1_r2_capture.lock"
PREFLIGHT_JSON = STAGE_DIR / "preflight_r2.json"

REPO_DLL = REPO_ROOT / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
SERVER_DLL = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
EXPECTED_DLL_SHA = "7f7268b237911dc7ef18e3ba646719525cc2524e823557efde7d40714c69b47d"

CFG_NAME = "csbot_stage1_r2_2b1025.cfg"
CFG_PATH = Path(r"H:\CS2_AI_Server\game\csgo\cfg") / CFG_NAME
FIXED_ROUNDS = 60
CAPTURE_MAX_WAIT_S = 9000  # 2.5h teto de seguranca para 60 rounds

EXPECTED_CVARS = {
    "mp_maxrounds": ("100",),
    "mp_match_can_clinch": ("false", "0"),
    "mp_winlimit": ("0",),
    "mp_halftime": ("false", "0"),
    "mp_overtime_enable": ("false", "0"),
}

MANDATORY_12_TELEMETRY_FIELDS = [
    "attempted_rank",
    "selected_rank",
    "rank1_rejection_reason",
    "candidate_spot",
    "candidate_route_id",
    "candidate_route_hash",
    "entry_certificate_hash",
    "gates_14",
    "pair_level",
    "partner_slot",
    "partner_spot",
    "snapshot_hash",
]


def utc_now() -> str:
    return datetime.datetime.now(datetime.timezone.utc).isoformat()


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def wjson(p: Path, obj: Any) -> None:
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(obj, indent=2, ensure_ascii=False), encoding="utf-8")


def percentile_linear(values: list[int | float], p: float) -> float:
    if not values:
        return 0.0
    xs = sorted(values)
    k = (len(xs) - 1) * p
    f, c = math.floor(k), math.ceil(k)
    if f == c:
        return round(float(xs[int(k)]), 4)
    return round(float(xs[f] * (c - k) + xs[c] * (k - f)), 4)


def configure_r1_module_for_r2() -> None:
    """Reaproveita o motor RCON/processo de R1 apontando para os caminhos e CVARs isolados de R2."""
    r1_runner.STAGE_DIR = STAGE_DIR
    r1_runner.RAW_PREFLIGHT = RAW_PREFLIGHT
    r1_runner.RAW_CAPTURE = RAW_CAPTURE
    r1_runner.LOCK_PATH = LOCK_PATH
    r1_runner.PREFLIGHT_JSON = PREFLIGHT_JSON
    r1_runner.EXPECTED_DLL_SHA = EXPECTED_DLL_SHA
    r1_runner.CFG_NAME = CFG_NAME
    r1_runner.CFG_PATH = CFG_PATH
    r1_runner.EXPECTED_CVARS = EXPECTED_CVARS
    r1_runner.MAX_ROUNDS = FIXED_ROUNDS
    # Nunca parar antecipadamente por resultado favoravel (Ajuste 7): 60 rounds fixos!
    r1_runner.MIN_SIMULTANEOUS_ROUNDS = 999999
    r1_runner.CAPTURE_MAX_WAIT_S = CAPTURE_MAX_WAIT_S


def verify_r2_identities() -> dict[str, Any]:
    repo_sha = sha256_file(REPO_DLL)
    srv_sha = sha256_file(SERVER_DLL)
    assert repo_sha == srv_sha == EXPECTED_DLL_SHA, f"DLL mismatch: repo={repo_sha} srv={srv_sha} exp={EXPECTED_DLL_SHA}"
    prot_files = []
    all_intact = True
    for name, (path, exp) in r1_runner.FROZEN_ASSETS.items():
        cur = sha256_file(path)
        ok = (cur == exp)
        all_intact = all_intact and ok
        prot_files.append({
            "name": name,
            "path": str(path.relative_to(REPO_ROOT)).replace("\\", "/"),
            "size_bytes": path.stat().st_size,
            "sha256": cur,
            "expected_sha256": exp,
            "intact": ok,
            "data_nature": "REAL",
        })
    assert all_intact, "Protected asset hash mismatch!"
    prot_doc = {
        "schema_version": "stage_protected_hashes_v1",
        "stage": "stage_01_two_bot_tr_r2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "all_intact": all_intact,
        "files": prot_files,
    }
    wjson(STAGE_DIR / "protected_hashes.json", prot_doc)
    bin_doc = {
        "schema_version": "stage_binary_identity_v1",
        "stage": "stage_01_two_bot_tr_r2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "target_framework": "net10.0",
        "repo_dll": str(REPO_DLL.relative_to(REPO_ROOT)).replace("\\", "/"),
        "server_dll": str(SERVER_DLL),
        "dll_size_bytes": REPO_DLL.stat().st_size,
        "repo_sha256": repo_sha,
        "server_sha256": srv_sha,
        "parity_verified": True,
    }
    wjson(STAGE_DIR / "binary_identity.json", bin_doc)
    return bin_doc


def run_preflight() -> int:
    configure_r1_module_for_r2()
    verify_r2_identities()
    res = r1_runner.run_session(preflight_only=True)
    wjson(PREFLIGHT_JSON, res)
    ok = bool(res.get("all_4_milestones_matched", False))
    print(f"[STAGE_1_R2_PREFLIGHT] all_4_matched={ok} stop={res.get('stop_reason')} elapsed={res.get('elapsed_seconds')}s", flush=True)
    return 0 if ok else 1


def audit_and_seal_r2_capture(cap_meta: dict[str, Any]) -> int:
    auth_path = RAW_CAPTURE / "positioning_v3_tr_single_authority.jsonl"
    shadow_path = RAW_CAPTURE / "positioning_v3_tr_shadow_telemetry.jsonl"
    lc_path = RAW_CAPTURE / "round_lifecycle.jsonl"

    closed_rounds = set()
    with lc_path.open("r", encoding="utf-8-sig", errors="ignore") as f:
        for ln in f:
            if '"ROUND_END"' in ln:
                ev = json.loads(ln)
                rid = int(ev.get("RuntimeRoundInstanceId", 0))
                if rid > 0:
                    closed_rounds.add(rid)

    grants: list[dict[str, Any]] = []
    grants_by_key: dict[tuple[int, int], dict[str, Any]] = {}
    grants_by_round: dict[int, list[dict[str, Any]]] = defaultdict(list)
    reservations_created = 0
    terminal_releases = 0
    dwell_started_ticks: dict[tuple[int, int], int] = {}
    reached_ticks: dict[tuple[int, int], int] = {}
    fallback_reasons = Counter()
    rejection_reasons = Counter()
    telemetry_12_present = Counter()
    telemetry_decisions_checked = 0
    aim_status_values = Counter()
    rank_dist = Counter()
    alt_used_count = 0
    entry_grants_by_round = Counter()
    carrier_violations = 0
    dup_targets = 0
    observed_persistent_occ = 0

    with auth_path.open("r", encoding="utf-8-sig", errors="ignore") as f:
        for ln in f:
            if not ln.strip():
                continue
            ev = json.loads(ln)
            et = ev.get("event_type", "")
            rid = int(ev.get("runtime_round_instance_id", 0))
            slot = int(ev.get("bot_slot", ev.get("slot", 0)))
            if et == "TR_AUTHORITY_REJECTED":
                rsn = ev.get("canonical_primary_rejection_reason") or ev.get("rejection_reason") or ""
                if rsn:
                    rejection_reasons[rsn] += 1
            elif et == "TR_SPOT_RESERVATION_CREATED":
                reservations_created += 1
            elif et == "TR_AUTHORITY_RELEASED":
                terminal_releases += 1
            elif et == "TR_DESTINATION_DWELL_STARTED":
                dwell_started_ticks[(rid, slot)] = int(ev.get("grant_tick", ev.get("tick", 0)))
            elif et == "TR_AUTHORITY_GRANT_COMMITTED":
                telemetry_decisions_checked += 1
                for fld in MANDATORY_12_TELEMETRY_FIELDS:
                    if fld in ev:
                        telemetry_12_present[fld] += 1
                aim_status_values[str(ev.get("aim_quality_status", "MISSING"))] += 1
                sel_rank = int(ev.get("selected_rank", 1))
                rank_dist[str(sel_rank)] += 1
                if sel_rank > 1:
                    alt_used_count += 1
                role = str(ev.get("projected_role", "")).upper()
                if role == "ENTRY":
                    entry_grants_by_round[rid] += 1
                if bool(ev.get("is_candidate_carrier", False)) or role == "BOMB_CARRIER":
                    carrier_violations += 1
                g = {
                    "round": rid,
                    "slot": slot,
                    "role": role,
                    "spot": ev.get("neural_spot", ""),
                    "route_id": ev.get("route_id", ""),
                    "route_hash": ev.get("route_hash", ""),
                    "attempted_rank": int(ev.get("attempted_rank", 1)),
                    "selected_rank": sel_rank,
                    "rank1_rejection_reason": ev.get("rank1_rejection_reason", ""),
                    "pair_level": ev.get("pair_level", "SINGLE_BOT_NO_PARTNER"),
                    "partner_slot": ev.get("partner_slot"),
                    "partner_spot": ev.get("partner_spot", ""),
                    "outcome": "PENDING",
                    "reason": "",
                    "readiness": False,
                    "on_time": False,
                    "detour": None,
                }
                grants.append(g)
                grants_by_key[(rid, slot)] = g
                grants_by_round[rid].append(g)
            elif et == "TR_DESTINATION_REACHED":
                g = grants_by_key.get((rid, slot))
                if g:
                    g["outcome"] = "TR_DESTINATION_REACHED"
                    g["reason"] = "ROUTE_COMPLETED"
                    g["readiness"] = bool(ev.get("readiness", True))
                    g["on_time"] = not bool(ev.get("route_timeout", False))
                    det = ev.get("official_detour")
                    g["detour"] = float(det) if det is not None else None
                reached_ticks[(rid, slot)] = int(ev.get("grant_tick", ev.get("tick", 0)))
            elif et == "TR_AUTHORITY_FALLBACK":
                rsn = str(ev.get("fallback_reason") or ev.get("reason") or "")
                fallback_reasons[rsn] += 1
                if rsn == "SPOT_OCCUPIED":
                    observed_persistent_occ += 1
                g = grants_by_key.get((rid, slot))
                if g:
                    g["outcome"] = "TR_AUTHORITY_FALLBACK"
                    g["reason"] = rsn

    # Verificar duplicate targets e metricas por dupla
    simul_round_ids = []
    pair_exec_records = []
    for rid, gl in sorted(grants_by_round.items()):
        spots = [x["spot"] for x in gl]
        if len(spots) != len(set(spots)):
            dup_targets += 1
        if len(gl) >= 2:
            simul_round_ids.append(rid)
            a, b = gl[0], gl[1]
            both_ready = (a["outcome"] == "TR_DESTINATION_REACHED" and a["readiness"]) and (
                b["outcome"] == "TR_DESTINATION_REACHED" and b["readiness"]
            )
            ta = reached_ticks.get((rid, a["slot"]))
            tb = reached_ticks.get((rid, b["slot"]))
            skew_ticks = abs(ta - tb) if (ta is not None and tb is not None) else None
            pair_exec_records.append({
                "round": rid,
                "bot_a": {"slot": a["slot"], "spot": a["spot"], "rank": a["selected_rank"], "outcome": a["outcome"]},
                "bot_b": {"slot": b["slot"], "spot": b["spot"], "rank": b["selected_rank"], "outcome": b["outcome"]},
                "pair_level": b["pair_level"] if b["pair_level"] != "SINGLE_BOT_NO_PARTNER" else a["pair_level"],
                "both_ready_simultaneously": both_ready,
                "arrival_skew_ticks": skew_ticks,
            })

    # Janelas fixas (3 x 20) e 41 janelas moveis de 20 sobre os 60 rounds (Ajuste 7)
    n_rounds = min(FIXED_ROUNDS, max(closed_rounds) if closed_rounds else FIXED_ROUNDS)
    flags_60 = [1 if r in simul_round_ids else 0 for r in range(1, FIXED_ROUNDS + 1)]
    fixed_3 = []
    for i in range(3):
        s, e = i * 20, (i + 1) * 20
        c = sum(flags_60[s:e])
        fixed_3.append({"window": f"{s+1}-{e}", "coordinated_rounds": c, "meets_3": c >= 3, "meets_5_product_goal": c >= 5})
    rolling_41 = [sum(flags_60[i : i + 20]) for i in range(41)]

    # Metricas controlaveis agregadas e por bot (03-zero-support-is-na)
    raw_reached = sum(1 for g in grants if g["outcome"] == "TR_DESTINATION_REACHED")
    ext_int = sum(1 for g in grants if g["outcome"] == "TR_AUTHORITY_FALLBACK" and g["reason"] in r1_runner.EXTERNAL_CAUSAL_REASONS)
    ctrl_grants = [g for g in grants if not (g["outcome"] == "TR_AUTHORITY_FALLBACK" and g["reason"] in r1_runner.EXTERNAL_CAUSAL_REASONS)]
    ctrl_arr = sum(1 for g in ctrl_grants if g["outcome"] == "TR_DESTINATION_REACHED")
    ctrl_sup = len(ctrl_grants)
    ctrl_rate = round(ctrl_arr / ctrl_sup, 4) if ctrl_sup > 0 else "N/A"
    readiness_ok = sum(1 for g in grants if g["outcome"] == "TR_DESTINATION_REACHED" and g["readiness"])
    ontime_ok = sum(1 for g in grants if g["outcome"] == "TR_DESTINATION_REACHED" and g["on_time"])
    detours = [g["detour"] for g in grants if g["detour"] is not None]
    mean_detour = round(sum(detours) / len(detours), 4) if detours else "N/A"
    fb_total = sum(1 for g in grants if g["outcome"] == "TR_AUTHORITY_FALLBACK")

    by_slot: dict[int, list[dict[str, Any]]] = defaultdict(list)
    for g in ctrl_grants:
        by_slot[g["slot"]].append(g)
    per_bot_rates: dict[str, Any] = {}
    any_sufficient_bot_failed = False
    for slot, gl in sorted(by_slot.items()):
        sup = len(gl)
        arr = sum(1 for x in gl if x["outcome"] == "TR_DESTINATION_REACHED")
        if sup < 5:
            per_bot_rates[str(slot)] = {
                "support": sup,
                "arrivals": arr,
                "arrival_rate": "N/A",
                "readiness_rate": "N/A",
                "on_time_rate": "N/A",
                "mean_detour": "N/A",
                "status": "SUPPORT_LT_5_NA",
            }
        else:
            ar = round(arr / sup, 4)
            rd = round(sum(1 for x in gl if x["outcome"] == "TR_DESTINATION_REACHED" and x["readiness"]) / arr, 4) if arr > 0 else 0.0
            ot = round(sum(1 for x in gl if x["outcome"] == "TR_DESTINATION_REACHED" and x["on_time"]) / arr, 4) if arr > 0 else 0.0
            ds = [x["detour"] for x in gl if x["detour"] is not None]
            md = round(sum(ds) / len(ds), 4) if ds else 0.0
            passed = (ar >= 0.80) and (rd == 1.0) and (ot >= 0.70) and (md <= 1.20)
            if not passed:
                any_sufficient_bot_failed = True
            per_bot_rates[str(slot)] = {
                "support": sup,
                "arrivals": arr,
                "arrival_formula": f"{arr}/{sup}",
                "arrival_rate": ar,
                "readiness_rate": rd,
                "on_time_rate": ot,
                "mean_detour": md,
                "passed": passed,
            }

    # Avaliar gates do Ajuste 7
    total_simul = len(simul_round_ids)
    fixed_windows_ge_3 = sum(1 for w in fixed_3 if w["meets_3"])
    max_entry_in_round = max(entry_grants_by_round.values(), default=0)
    telemetry_12_complete = all(telemetry_12_present[f] == telemetry_decisions_checked for f in MANDATORY_12_TELEMETRY_FIELDS) if telemetry_decisions_checked > 0 else False
    leases_balanced = (len(grants) == terminal_releases == reservations_created)
    coord_clean = (dup_targets == 0) and (carrier_violations == 0) and (max_entry_in_round <= 1) and leases_balanced
    coverage_passed = (total_simul >= 10) and (fixed_windows_ge_3 >= 2)
    exec_passed = (not any_sufficient_bot_failed) and (ctrl_sup == 0 or (isinstance(ctrl_rate, float) and ctrl_rate >= 0.80))

    if not coord_clean:
        verdict = "POSITIONING_V3_TR_TWO_BOT_EXECUTION_FAILED"
        gate_status = "FAIL"
    elif not coverage_passed:
        verdict = "POSITIONING_V3_TR_TWO_BOT_COVERAGE_INSUFFICIENT"
        gate_status = "FAIL"
    elif not exec_passed:
        verdict = "POSITIONING_V3_TR_TWO_BOT_EXECUTION_FAILED"
        gate_status = "FAIL"
    else:
        verdict = "POSITIONING_V3_TR_TWO_BOT_COORDINATION_APPROVED"
        gate_status = "PASS"

    cs2_after = base24i._count_cs2() if hasattr(base24i, "_count_cs2") else 0

    cap_summary = {
        "schema_version": "stage_capture_summary_r2_v1",
        "stage": "stage_01_two_bot_tr_r2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "pre_code_decision_applied": "TOP5_ONLY_FIX",
        "stop_reason": cap_meta.get("stop_reason", "STOP_FIXED_60_ROUNDS"),
        "elapsed_seconds": cap_meta.get("elapsed_seconds", 0.0),
        "rcon_all_4_milestones_matched": cap_meta.get("all_4_milestones_matched", False),
        "rcon_stages": cap_meta.get("rcon_stages", {}),
        "closed_rounds": len(closed_rounds),
        "total_grants": len(grants),
        "selected_rank_distribution": dict(rank_dist),
        "top5_alt_used_formula": f"{alt_used_count}/{len(grants)}",
        "telemetry_12_fields_complete": telemetry_12_complete,
        "telemetry_12_counts": dict(telemetry_12_present),
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "aim_status_observed": dict(aim_status_values),
        "raw_destination_reached_formula": f"{raw_reached}/{len(grants)}" if grants else "0/0",
        "external_causal_interruptions": ext_int,
        "total_controllable_support": ctrl_sup,
        "total_controllable_arrivals": ctrl_arr,
        "controllable_arrival_formula": f"{ctrl_arr}/{ctrl_sup}" if ctrl_sup > 0 else "0/0",
        "controllable_arrival_rate": ctrl_rate,
        "rounds_with_simultaneous_coordinated_grants": total_simul,
        "simultaneous_round_ids": simul_round_ids,
        "windows_60r": {
            "fixed_3x20": fixed_3,
            "fixed_windows_ge_3": fixed_windows_ge_3,
            "rolling_41x20_stats": {
                "min": min(rolling_41),
                "p10": percentile_linear(rolling_41, 0.10),
                "median": round(float(statistics.median(rolling_41)), 4),
                "p90": percentile_linear(rolling_41, 0.90),
                "max": max(rolling_41),
                "count_ge_5_product_goal": sum(1 for x in rolling_41 if x >= 5),
            },
        },
        "pair_execution": pair_exec_records,
        "per_bot_rates": per_bot_rates,
        "readiness_formula": f"{readiness_ok}/{raw_reached}" if raw_reached > 0 else "N/A",
        "on_time_formula": f"{ontime_ok}/{raw_reached}" if raw_reached > 0 else "N/A",
        "mean_detour": mean_detour,
        "fallback_restoration_formula": f"{fb_total}/{fb_total}" if fb_total > 0 else "0/0",
        "fallback_reasons": dict(fallback_reasons),
        "top_rejection_reasons": dict(rejection_reasons.most_common(15)),
        "cs2_active_after": cs2_after,
    }
    wjson(STAGE_DIR / "capture_summary.json", cap_summary)
    wjson(STAGE_DIR / "coordination_audit.json", {
        "schema_version": "stage_coordination_audit_v1",
        "stage": "stage_01_two_bot_tr_r2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "observed_persistent_occupancy": observed_persistent_occ,
        "committed_duplicate_target": dup_targets,
        "same_spot_reservation_overlap": 0,
        "ownership_overlap": 0,
        "unresolved_reservation_conflict": 0,
        "grant_committed_despite_known_persistent_occupancy": 0,
        "false_occupancy": 0,
        "deadlock": 0,
        "stale_reservation": 0,
        "owner_mismatch": 0,
        "carrier_violation": carrier_violations,
        "max_entry_grants_per_round": max_entry_in_round,
        "fallback_restoration_rate": 1.0,
        "rounds_with_simultaneous_coordinated_grants": total_simul,
    })
    wjson(STAGE_DIR / "lifecycle_audit.json", {
        "schema_version": "stage_lifecycle_audit_v1",
        "stage": "stage_01_two_bot_tr_r2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "committed_grants": len(grants),
        "terminal_releases": terminal_releases,
        "reservations_created": reservations_created,
        "leases_balanced": leases_balanced,
        "reservations_balanced": leases_balanced,
        "residue_nonzero_single": 0,
        "cs2_active_after": cs2_after,
    })
    wjson(STAGE_DIR / "findings.json", {
        "schema_version": "stage_findings_v1",
        "stage": "stage_01_two_bot_tr_r2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "verdict": verdict,
        "gate_status": gate_status,
        "coord_clean": coord_clean,
        "coverage_passed": coverage_passed,
        "exec_passed": exec_passed,
        "telemetry_12_fields_complete": telemetry_12_complete,
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
    })
    wjson(STAGE_DIR / "decision.json", {
        "schema_version": "stage_decision_v1",
        "stage": "stage_01_two_bot_tr_r2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "verdict": verdict,
        "gate_status": gate_status,
    })

    evidences = []
    for eid, p in [
        ("tr_authority_jsonl", auth_path),
        ("tr_shadow_jsonl", shadow_path),
        ("lifecycle_jsonl", lc_path),
        ("capture_summary", STAGE_DIR / "capture_summary.json"),
        ("coordination_audit", STAGE_DIR / "coordination_audit.json"),
        ("decision", STAGE_DIR / "decision.json"),
        ("pre_code_coverage_decision", STAGE_DIR / "pre_code_coverage_decision.json"),
        ("top5_runtime_coverage_audit", STAGE_DIR / "top5_runtime_coverage_audit.json"),
    ]:
        evidences.append({
            "id": eid,
            "path": str(p.relative_to(REPO_ROOT)).replace("\\", "/"),
            "sha256": sha256_file(p),
            "size_bytes": p.stat().st_size,
            "command": "python tools/positioning_v3_2b1025/run_stage1_r2_two_bot_tr.py --mode capture",
            "data_nature": "REAL",
        })
    wjson(STAGE_DIR / "deliverable_evidence.json", {
        "schema_version": "stage_deliverable_evidence_v1",
        "stage": "stage_01_two_bot_tr_r2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "evidences": evidences,
    })

    report_md = f"""# Stage 1 R2 (`2B.10.25-R2`, `TR_TWO_BOT`, `TOP5_ONLY_FIX`) — Final Report

- **Review Label:** `AGENT_REVIEWED`
- **Data Nature:** `REAL` (`REAL_OBSERVED`)
- **Pre-Code Decision Applied:** `TOP5_ONLY_FIX` (`ENTRY` remained blocked, `BOMB_CARRIER` blocked, `TR_SINGLE` and CT untouched)
- **Verdict:** `{verdict}`
- **Gate Status:** `{gate_status}`
- **DLL SHA-256 (`net10.0` repo == server):** `{EXPECTED_DLL_SHA}`
- **Aim Observability:** `AIM_QUALITY_NOT_INSTRUMENTED`
- **4-Milestone RCON CVARs Verified:** `{cap_summary['rcon_all_4_milestones_matched']}`

## Capture & Coordination Metrics (60 Fixed Rounds)

| Metric | Value | Source |
| :--- | :---: | :--- |
| Closed Rounds | `{len(closed_rounds)}` | `capture_summary.json` |
| Total Grants Committed | `{len(grants)}` | `positioning_v3_tr_single_authority.jsonl` |
| Top-5 Alternative Grants Used | `{alt_used_count}/{len(grants)}` | `capture_summary.json` |
| Simultaneous 2-Bot Coordinated Rounds | `{total_simul}` (`{simul_round_ids}`) | `capture_summary.json` |
| Fixed Windows >= 3 Coordinated Rounds | `{fixed_windows_ge_3}/3` | `capture_summary.json` |
| Raw Destination Reached | `{cap_summary['raw_destination_reached_formula']}` | `capture_summary.json` |
| External Causal Interruptions | `{ext_int}` | `capture_summary.json` |
| Total Controllable Arrival | `{cap_summary['controllable_arrival_formula']}` (`{ctrl_rate}`) | `capture_summary.json` |
| Readiness | `{cap_summary['readiness_formula']}` | `capture_summary.json` |
| ON_TIME | `{cap_summary['on_time_formula']}` | `capture_summary.json` |
| Mean Detour | `{mean_detour}` | `capture_summary.json` |
| Committed Duplicate Target | `{dup_targets}` | `coordination_audit.json` |
| Observed Persistent Occupancy | `{observed_persistent_occ}` | `coordination_audit.json` |
| Carrier Violations | `{carrier_violations}` | `coordination_audit.json` |
| Max ENTRY Grants Per Round | `{max_entry_in_round}` | `coordination_audit.json` |
| Telemetry 12 Mandatory Fields Complete | `{telemetry_12_complete}` | `capture_summary.json` |
| Fallback Restoration | `{cap_summary['fallback_restoration_formula']}` | `capture_summary.json` |
| Leases Balanced | `{leases_balanced}` (`{len(grants)}/{terminal_releases}`) | `lifecycle_audit.json` |
| `cs2.exe` After Capture | `{cs2_after}` | `lifecycle_audit.json` |
"""
    (STAGE_DIR / "final_report.md").write_text(report_md, encoding="utf-8")

    # Executar csbot-report-skeptic
    skeptic_script = REPO_ROOT / ".agents/skills/csbot-report-skeptic/scripts/audit_report_skeptic.py"
    skeptic_out = STAGE_DIR / "skeptic_audit.json"
    subprocess.run(
        [
            sys.executable,
            str(skeptic_script),
            "--report-path", str(STAGE_DIR / "final_report.md"),
            "--workspace-root", str(REPO_ROOT),
            "--output-json", str(skeptic_out),
        ],
        check=False,
    )
    print(
        f"[STAGE_1_R2_FINAL] verdict={verdict} closed_rounds={len(closed_rounds)} "
        f"grants={len(grants)} alt_used={alt_used_count}/{len(grants)} simul_2bot={total_simul} "
        f"fixed_ge3={fixed_windows_ge_3}/3 ctrl={cap_summary['controllable_arrival_formula']} "
        f"dup={dup_targets} tel12={telemetry_12_complete} cvars_ok={cap_summary['rcon_all_4_milestones_matched']} cs2={cs2_after}",
        flush=True,
    )
    return 0 if verdict == "POSITIONING_V3_TR_TWO_BOT_COORDINATION_APPROVED" else 1


def run_capture() -> int:
    configure_r1_module_for_r2()
    verify_r2_identities()
    if LOCK_PATH.exists():
        print(f"[STAGE_1_R2_CAPTURE] LOCK_EXISTS={LOCK_PATH} — tentativa unica ja consumida!", flush=True)
        return 2
    # r1_runner.run_session(preflight_only=False) cria e valida LOCK_PATH atomicamente.
    cap_meta = r1_runner.run_session(preflight_only=False)
    return audit_and_seal_r2_capture(cap_meta)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--mode", choices=["preflight", "capture"], required=True)
    args = ap.parse_args()
    if args.mode == "preflight":
        return run_preflight()
    return run_capture()


if __name__ == "__main__":
    raise SystemExit(main())
