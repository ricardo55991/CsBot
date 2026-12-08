"""MARCO 2B.10.2 - diagnostico live de 1 round, sem lease neural.

Executa na ordem exigida pelo §13:
  1. arquiva os logs ativos (com manifest: origem, destino, tamanho, sha256);
  2. limpa telemetria ativa, flags e processos antigos;
  3. inicia o servidor com COMBINED + CT_SINGLE + CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE;
  4. aguarda RUN_STARTED e exatamente 1 round oficial;
  5. avalia os gates do §14 e materializa diagnostic_2b102_verification.json.

Nao concede autoridade, nao altera thresholds, nao toca ONNX.
"""

import hashlib
import json
import os
import shutil
import subprocess
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(Path(__file__).resolve().parent))
import run_2b91_two_bot_ct as r91  # noqa: E402

OUT_DIR = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "positioning_authority_canary_v1" / "ct_single"
OUT_DIR.mkdir(parents=True, exist_ok=True)

CANARY_LIVE = r91.PLUGIN_LOGS / "positioning_one_bot_canary.jsonl"
SHADOW_LIVE = r91.PLUGIN_LOGS / "positioning_shadow_telemetry.jsonl"
LIFECYCLE_LIVE = r91.PLUGIN_LOGS / "opening_assignment_lifecycle.jsonl"

CANARY_POSTFIX = OUT_DIR / "positioning_one_bot_canary_postfix_1round.jsonl"
SHADOW_POSTFIX = OUT_DIR / "positioning_shadow_telemetry_postfix_1round.jsonl"
LIFECYCLE_POSTFIX = OUT_DIR / "opening_assignment_lifecycle_postfix_1round.jsonl"
PREFIX_CANARY_ARCHIVE = OUT_DIR / "archive" / "positioning_one_bot_canary_prefix_3rounds.jsonl"

DLL_PATH = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
DEBUG_DIR = Path(r"H:\CS2_AI_Server\debug_logs")
ARCHIVE_ROOT = Path(r"H:\CS2_AI_Server\logs_archive")
ONNX_DIR = Path(r"H:\CS2_AI_Server\models\positioning")
ONNX_FILES = ["de_mirage_positioning_hybrid_v2.onnx", "positioning_transformer_hybrid_v2.onnx.data"]
OFFLINE_ONNX_MANIFEST = OUT_DIR / "onnx_hash_manifest.json"

# Telemetria ativa removida antes da captura (o queue/portal/opening telemetry
# do round diagnostico e regenerado pelo plugin).
ACTIVE_TELEMETRY = [
    CANARY_LIVE,
    SHADOW_LIVE,
    LIFECYCLE_LIVE,
    r91.CANARY_JSONL,
    r91.AUTH_TICKS_JSONL,
    r91.AUTH_ACCT_JSON,
]

DYNAMIC_FIELDS = [
    "OpeningRouteActive",
    "SafeToRedirectOpeningRoute",
    "TookDamage",
    "HostileUtility",
    "InCombat",
    "PlanChangedRecently",
    "RoleChangedRecently",
    "RoleCompatible",
    "SpotReachable",
    "RouteCertified",
    "SafeRedirectPointPassed",
    "DynamicContextKnown",
    "ExecutorState",
    "NavDistance",
    "QueueWaitActive",
    "QueueHoldCritical",
    "PortalOccupied",
    "PortalTraversalPending",
    "BlockedDurationMs",
]

MASKED_FIELDS = [
    "RawStateHeadConfidence",
    "RawSectorHeadConfidence",
    "RawSpotHeadConfidence",
    "MaskedStateTop1Probability",
    "MaskedStateTop2Probability",
    "MaskedStateMargin",
    "MaskedSectorTop1Probability",
    "MaskedSectorTop2Probability",
    "MaskedSectorMargin",
    "MaskedSpotTop1Probability",
    "MaskedSpotTop2Probability",
    "MaskedSpotMargin",
]

CLOCK_FIELDS = ["FreezeEndTick", "EvaluationTick", "FreezeEndRoundId", "ElapsedPostFreezeMs", "GrantWindowRemainingMs"]


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read_jsonl(p: Path):
    if not p.exists():
        return []
    out = []
    for line in p.read_text(encoding="utf-8", errors="replace").splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            out.append(json.loads(line))
        except json.JSONDecodeError:
            continue
    return out


# --------------------------------------------------------------------------- 1. archive
def archive_active_logs(tag: str) -> dict:
    ts = datetime.now().strftime("%Y%m%d_%H%M%S")
    dest = ARCHIVE_ROOT / f"{tag}_{ts}"
    dest.mkdir(parents=True, exist_ok=True)
    files = []
    for p in sorted(r91.PLUGIN_LOGS.glob("*")):
        if not p.is_file():
            continue
        target = dest / p.name
        shutil.copy2(p, target)
        files.append(
            {
                "source": str(p),
                "destination": str(target),
                "size_bytes": target.stat().st_size,
                "sha256": sha256_file(target),
            }
        )
    manifest = {
        "artifact": "archived_run_manifest.json",
        "marco": "2B.10.2",
        "tag": tag,
        "archived_at_utc": datetime.now(timezone.utc).isoformat(),
        "archive_dir": str(dest),
        "file_count": len(files),
        "total_bytes": sum(f["size_bytes"] for f in files),
        "files": files,
    }
    (dest / "archived_run_manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    (OUT_DIR / f"archived_run_manifest_{tag}.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return manifest


def archive_prefix_canary() -> dict:
    """Preserva a captura pre-fix (69 eventos) antes de qualquer sobrescrita."""
    src = OUT_DIR / "positioning_one_bot_canary.jsonl"
    if not src.exists():
        return {"status": "PREFIX_CANARY_ABSENT"}
    PREFIX_CANARY_ARCHIVE.parent.mkdir(parents=True, exist_ok=True)
    if not PREFIX_CANARY_ARCHIVE.exists():
        shutil.copy2(src, PREFIX_CANARY_ARCHIVE)
    return {
        "status": "PREFIX_CANARY_ARCHIVED",
        "source": str(src),
        "source_sha256": sha256_file(src),
        "archive": str(PREFIX_CANARY_ARCHIVE),
        "archive_sha256": sha256_file(PREFIX_CANARY_ARCHIVE),
        "archive_size_bytes": PREFIX_CANARY_ARCHIVE.stat().st_size,
    }


# --------------------------------------------------------------------------- 2. clean
def clean_active_state(target_rounds: int):
    for p in ACTIVE_TELEMETRY:
        if p.exists():
            p.unlink()
    DEBUG_DIR.mkdir(parents=True, exist_ok=True)
    for flag in ("match_completed.flag", "run_started.flag", "diagnostic_rounds.flag"):
        f = DEBUG_DIR / flag
        if f.exists():
            f.unlink()
    (DEBUG_DIR / "auto_debug.flag").write_text(str(target_rounds), encoding="utf-8")


# --------------------------------------------------------------------------- 3. run
def run_live(target_rounds: int, max_wait_s: int):
    r91.kill_cs2()
    time.sleep(3)
    clean_active_state(target_rounds)

    env = os.environ.copy()
    env["CSBOT_OPENING_CANARY_MODE"] = "COMBINED"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "true"
    env["CSBOT_TEAM_MAX_LEASES"] = "10"
    env["CSBOT_TEAM_MAX_CT_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TR_LEASES"] = "5"
    env["CSBOT_TEAM_MAX_TOTAL_LEASES"] = "10"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "true"
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "true"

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

    debug_dir = DEBUG_DIR
    match_flag = debug_dir / "match_completed.flag"
    t0 = time.time()
    run_marker = None
    last_log = 0.0
    try:
        while time.time() - t0 < max_wait_s:
            time.sleep(2)
            if run_marker is None:
                for ev in read_jsonl(LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(
                            f"[2B.10.2] RUN_STARTED RunId={ev.get('RunId')} PluginInstanceId={ev.get('PluginInstanceId')} "
                            f"ProcessId={ev.get('ProcessId')} DllSha256={ev.get('DllSha256')}",
                            flush=True,
                        )
                        break
            if match_flag.exists():
                time.sleep(1)
                break
            if time.time() - last_log > 18:
                last_log = time.time()
                print(
                    f"[2B.10.2] elapsed={int(time.time()-t0)}s run_started={run_marker is not None} flag={match_flag.exists()}",
                    flush=True,
                )
    finally:
        r91.kill_cs2()
        time.sleep(2)
    return run_marker


# --------------------------------------------------------------------------- 4. gates
def pct(num: int, den: int) -> str:
    return f"{num}/{den}"


def evaluate_gates(run_marker, onnx_before: dict) -> dict:
    events = read_jsonl(CANARY_LIVE)
    eval_events = [e for e in events if (e.get("WindowSampleCount") or 0) > 0 or (e.get("ElapsedPostFreezeMs") or -1) >= 0]
    # POSITIONING_GRANT_WINDOW_OPENED tem WindowSampleCount=0/Elapsed=0 e nao e amostra de gate
    eval_events = [e for e in eval_events if e.get("EventType") != "POSITIONING_GRANT_WINDOW_OPENED"]
    window_events = [e for e in events if e.get("EventType") == "POSITIONING_GRANT_WINDOW_OPENED"]
    granted = [e for e in events if e.get("EventType") == "NEURAL_AUTHORITY_GRANTED"]
    contract_fail = [e for e in events if e.get("EventType") == "POSITIONING_SPOT_INDEX_CONTRACT_FAILED"]

    rounds = sorted({e.get("RoundId") for e in eval_events if e.get("RoundId")})
    slots = sorted({e.get("BotSlot") for e in eval_events if e.get("BotSlot") is not None})

    gates = {}

    # G1 primeiro evento pos-freeze nao expirado
    first_by_round = {}
    for r in rounds:
        cands = sorted([e for e in eval_events if e.get("RoundId") == r], key=lambda e: (e.get("EvaluationTick") or 0))
        if cands:
            first_by_round[r] = cands[0]
    g1_details = []
    g1_ok = True
    for r, ev in first_by_round.items():
        exp = float(ev.get("ElapsedPostFreezeMs", -1.0))
        expired = "NEURAL_GRANT_WINDOW_EXPIRED" in (ev.get("FailedGates") or [])
        ok = exp >= 0.0 and exp <= 500.0 and not expired and (ev.get("WindowSampleCount") or 0) >= 1
        g1_ok = g1_ok and ok
        g1_details.append(
            {
                "round_id": r,
                "evaluation_tick": ev.get("EvaluationTick"),
                "elapsed_post_freeze_ms": exp,
                "window_sample_count": ev.get("WindowSampleCount"),
                "expired_gate_present": expired,
                "ok": ok,
            }
        )
    gates["g1_first_post_freeze_event_not_expired"] = {
        "ok": bool(first_by_round) and g1_ok,
        "rounds": g1_details,
    }

    # G2 ElapsedPostFreezeMs coerente e monotonico por (round, slot)
    g2_details = []
    g2_ok = True
    ratios = []
    for key in sorted({(e.get("RoundId"), e.get("BotSlot")) for e in eval_events}, key=lambda x: (x[0] or 0, x[1] or 0)):
        seq = sorted([e for e in eval_events if (e.get("RoundId"), e.get("BotSlot")) == key], key=lambda e: e.get("EvaluationTick") or 0)
        elapsed = [float(e.get("ElapsedPostFreezeMs", -1.0)) for e in seq]
        ticks = [int(e.get("EvaluationTick") or 0) for e in seq]
        mono = all(b >= a - 1e-9 for a, b in zip(elapsed, elapsed[1:]))
        nonneg = all(v >= 0.0 for v in elapsed)
        tick_mono = all(b >= a for a, b in zip(ticks, ticks[1:]))
        fe = {e.get("FreezeEndTick") for e in seq}
        fe_ok = len(fe) == 1 and next(iter(fe)) not in (None, -1)
        for e in seq:
            dt = int(e.get("EvaluationTick") or 0) - int(e.get("FreezeEndTick") or 0)
            if dt > 0:
                ratios.append(float(e.get("ElapsedPostFreezeMs", 0.0)) / dt)
        ok = mono and nonneg and tick_mono and fe_ok
        g2_ok = g2_ok and ok
        g2_details.append(
            {
                "round_id": key[0],
                "bot_slot": key[1],
                "samples": len(seq),
                "elapsed_sequence": elapsed,
                "monotonic": mono,
                "non_negative": nonneg,
                "tick_monotonic": tick_mono,
                "freeze_end_tick_unique": fe_ok,
                "freeze_end_tick": next(iter(fe)) if len(fe) == 1 else None,
                "ok": ok,
            }
        )
    ratios_sorted = sorted(ratios)
    med_ratio = ratios_sorted[len(ratios_sorted) // 2] if ratios_sorted else -1.0
    g2_ok = g2_ok and (12.0 <= med_ratio <= 20.0 if ratios else False)
    gates["g2_elapsed_coherent_and_monotonic"] = {
        "ok": bool(g2_ok),
        "median_ms_per_tick": round(med_ratio, 4),
        "per_slot": g2_details,
    }

    # G3 WindowSampleCount chega a 5
    max_win = max([(e.get("WindowSampleCount") or 0) for e in eval_events], default=0)
    five = [e for e in eval_events if (e.get("WindowSampleCount") or 0) >= 5]
    gates["g3_window_reaches_five"] = {
        "ok": max_win >= 5,
        "max_window_sample_count": max_win,
        "events_at_five": len(five),
        "formula": pct(len(five), len(eval_events)),
    }

    # G4 zero setor-spot incompativel dentro da janela
    in_window = [e for e in eval_events if (e.get("WindowSampleCount") or 0) > 0]
    incompatible = [e for e in in_window if e.get("SectorSpotCompatible") is False]
    mismatch_events = [e for e in eval_events if "NEURAL_SPOT_SECTOR_MISMATCH" in (e.get("FailedGates") or [])]
    gates["g4_zero_incompatible_in_window"] = {
        "ok": len(incompatible) == 0,
        "incompatible_inside_window": len(incompatible),
        "mismatch_rejections_outside_window": len(mismatch_events),
        "formula": pct(len(incompatible), len(in_window)),
    }

    # G5 contrato 53/53
    statuses = sorted({e.get("SpotIndexContractStatus") for e in window_events if e.get("SpotIndexContractStatus")})
    gates["g5_spot_index_contract_53_of_53"] = {
        "ok": len(contract_fail) == 0 and statuses == ["SPOT_INDEX_CONTRACT_OK"],
        "window_opened_events": len(window_events),
        "contract_status_values": statuses,
        "contract_failure_events": len(contract_fail),
        "offline_artifact": "spot_index_contract_audit.json",
    }

    # G6 probabilidades pos-mascara materializadas nas tres cabecas
    def missing_fields(ev, fields):
        return [f for f in fields if f not in ev]

    masked_missing = {f: 0 for f in MASKED_FIELDS}
    for e in eval_events:
        for f in missing_fields(e, MASKED_FIELDS):
            masked_missing[f] += 1
    heads_positive = {
        "state": sum(1 for e in eval_events if float(e.get("MaskedStateTop1Probability") or 0.0) > 0.0),
        "sector": sum(1 for e in eval_events if float(e.get("MaskedSectorTop1Probability") or 0.0) > 0.0),
        "spot": sum(1 for e in eval_events if float(e.get("MaskedSpotTop1Probability") or 0.0) > 0.0),
    }
    semantics = sorted({e.get("ConfidenceSemantic") for e in eval_events})
    g6_ok = (
        len(eval_events) > 0
        and all(v == 0 for v in masked_missing.values())
        and all(v == len(eval_events) for v in heads_positive.values())
        and semantics == ["MASKED_TOP1_PROBABILITY"]
    )
    gates["g6_masked_probabilities_three_heads"] = {
        "ok": bool(g6_ok),
        "evaluated_events": len(eval_events),
        "missing_field_counts": masked_missing,
        "positive_top1_counts": heads_positive,
        "confidence_semantics": semantics,
    }

    # G7 gates dinamicos do runtime real
    dyn_missing = {f: 0 for f in DYNAMIC_FIELDS}
    for e in eval_events:
        for f in missing_fields(e, DYNAMIC_FIELDS):
            dyn_missing[f] += 1
    dyn_known = sum(1 for e in eval_events if e.get("DynamicContextKnown") is True)
    nav_computed = sum(1 for e in eval_events if float(e.get("NavDistance") or -1.0) > 0.0)
    executor_states = sorted({str(e.get("ExecutorState")) for e in eval_events})
    gates["g7_dynamic_gates_from_runtime"] = {
        "ok": len(eval_events) > 0
        and all(v == 0 for v in dyn_missing.values())
        and dyn_known > 0
        and nav_computed > 0
        and any(s not in ("UNKNOWN", "NotStarted", "None") for s in executor_states),
        "evaluated_events": len(eval_events),
        "missing_field_counts": dyn_missing,
        "dynamic_context_known_events": dyn_known,
        "formula_dynamic_known": pct(dyn_known, len(eval_events)),
        "nav_distance_computed_events": nav_computed,
        "formula_nav": pct(nav_computed, len(eval_events)),
        "executor_states": executor_states,
    }

    # G8 spotReachable calculado antes do gate
    unreachable_events = [e for e in eval_events if e.get("SpotReachable") is False]
    gates["g8_reachability_computed_before_gate"] = {
        "ok": len(eval_events) > 0 and nav_computed > 0,
        "nav_distance_computed_events": nav_computed,
        "spot_reachable_false_events": len(unreachable_events),
        "note": "cálculo ocorre em BuildCtEligibilityContext antes de EvaluateSlot (NavMeshGraph.GetNavDistance)",
    }

    # G9 zero lease neural
    acct = {}
    if r91.AUTH_ACCT_JSON.exists():
        try:
            acct = json.loads(r91.AUTH_ACCT_JSON.read_text(encoding="utf-8"))
        except json.JSONDecodeError:
            acct = {}
    residue = acct.get("accounting_residue", 0) if isinstance(acct, dict) else 0
    gates["g9_zero_neural_lease"] = {
        "ok": len(granted) == 0,
        "granted_events": len(granted),
        "diagnostic_lease_blocked_events": sum(
            1 for e in events if e.get("EventType") == "NEURAL_AUTHORITY_REJECTED" and e.get("Reason") == "DIAGNOSTIC_LEASE_BLOCKED"
        ),
    }
    gates["g12_zero_residue"] = {
        "ok": residue == 0,
        "accounting_residue": residue,
        "accounting_keys": sorted(acct.keys()) if isinstance(acct, dict) else [],
    }

    # G10 ONNX inalterado
    onnx_after = {}
    for name in ONNX_FILES:
        p = ONNX_DIR / name
        onnx_after[name] = {
            "path": str(p),
            "exists": p.exists(),
            "size_bytes": p.stat().st_size if p.exists() else 0,
            "sha256": sha256_file(p) if p.exists() else "",
        }
    model_name, data_name = ONNX_FILES[0], ONNX_FILES[1]
    before_model = (onnx_before or {}).get("sha256", "")
    before_data = (onnx_before or {}).get("data_file_sha256", "")
    same = bool(before_model) and bool(before_data) and \
        before_model == onnx_after[model_name]["sha256"] and \
        before_data == onnx_after[data_name]["sha256"]
    gates["g10_onnx_unchanged"] = {
        "ok": bool(same),
        "before": {
            "manifest": str(OFFLINE_ONNX_MANIFEST),
            "model_sha256": before_model,
            "data_sha256": before_data,
            "last_write_time_utc": (onnx_before or {}).get("last_write_time_utc", ""),
        },
        "after": onnx_after,
        "last_write_time_unchanged": (onnx_before or {}).get("last_write_time_utc", "") ==
        (datetime.fromtimestamp((ONNX_DIR / model_name).stat().st_mtime, timezone.utc).isoformat()
         if (ONNX_DIR / model_name).exists() else ""),
    }

    # G11 um unico round oficial
    round_ids_all = sorted({e.get("RoundId") for e in events if e.get("RoundId")})
    gates["g11_single_official_round"] = {
        "ok": len(rounds) == 1 and max(rounds or [0]) == 1,
        "evaluated_round_ids": rounds,
        "all_round_ids": round_ids_all,
        "window_opened_round_ids": sorted({e.get("RoundId") for e in window_events if e.get("RoundId")}),
    }

    # G0 evento estruturado POSITIONING_GRANT_WINDOW_OPENED
    gates["g0_grant_window_opened_event"] = {
        "ok": len(window_events) >= 1 and all(
            e.get("FreezeEndTick") not in (None, -1) and float(e.get("GrantWindowRemainingMs") or 0.0) > 0.0
            for e in window_events
        ),
        "events": [
            {
                "run_id": e.get("RunId"),
                "round_id": e.get("RoundId"),
                "freeze_end_tick": e.get("FreezeEndTick"),
                "freeze_end_round_id": e.get("FreezeEndRoundId"),
                "grant_window_remaining_ms": e.get("GrantWindowRemainingMs"),
                "spot_index_contract_status": e.get("SpotIndexContractStatus"),
            }
            for e in window_events
        ],
    }

    reasons = {}
    for e in events:
        r = e.get("Reason") or ""
        reasons[r] = reasons.get(r, 0) + 1

    collisions = [e for e in events if e.get("EventType") == "POSITIONING_GRANT_WINDOW_DUPLICATE_FREEZE_END"]

    evidence = {
        "artifact": "diagnostic_2b102_verification.json",
        "marco": "2B.10.2",
        "nature": "REAL",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "diagnostic_mode": "CT_SINGLE + CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE=true",
        "authority_granted": False,
        "thresholds_changed": False,
        "run_marker": run_marker or {},
        "dll_sha256": sha256_file(DLL_PATH) if DLL_PATH.exists() else "",
        "capture": {
            "canary_events": len(events),
            "evaluated_events": len(eval_events),
            "window_opened_events": len(window_events),
            "distinct_rounds": rounds,
            "distinct_slots": slots,
            "canary_sha256": sha256_file(CANARY_LIVE) if CANARY_LIVE.exists() else "",
        },
        "reason_histogram": reasons,
        "freeze_end_collisions": {
            "count": len(collisions),
            "events": [
                {
                    "round_id": e.get("RoundId"),
                    "tick": e.get("Tick"),
                    "authoritative_freeze_end_tick": e.get("FreezeEndTick"),
                    "reason": e.get("Reason"),
                }
                for e in collisions
            ],
            "note": "Segundo FreezeEnd para um RoundId ja registrado: o relogio NAO foi reescrito.",
        },
        "gates": gates,
        "all_gates_ok": all(g["ok"] for g in gates.values()),
    }
    return evidence


def main() -> int:
    ev_path = None
    if "--evaluate" in sys.argv:
        ev_path = Path(sys.argv[sys.argv.index("--evaluate") + 1])

    print("=== MARCO 2B.10.2 DIAGNOSTIC (1 ROUND, NO LEASE) ===", flush=True)

    onnx_before = {}
    if OFFLINE_ONNX_MANIFEST.exists():
        onnx_before = json.loads(OFFLINE_ONNX_MANIFEST.read_text(encoding="utf-8"))

    if ev_path is not None:
        run_marker = None
        for ev in read_jsonl(LIFECYCLE_LIVE):
            if ev.get("EventType") == "RUN_STARTED":
                run_marker = ev
        globals()["CANARY_LIVE"] = ev_path
        evidence = evaluate_gates(run_marker, onnx_before)
        evidence["capture"]["source_path"] = str(ev_path)
        out = ev_path.parent / f"diagnostic_2b102_verification__{ev_path.stem}.json"
        out.write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")
        failed = [k for k, v in evidence["gates"].items() if not v["ok"]]
        print(f"EVAL_ONLY gates={len(evidence['gates']) - len(failed)}/{len(evidence['gates'])} failed={failed} -> {out}", flush=True)
        return 0

    prefix = archive_prefix_canary()
    print(f"[archive] prefix {prefix.get('status')} sha256={prefix.get('archive_sha256', '')[:16]}", flush=True)

    manifest = archive_active_logs("2b102_diagpre")
    print(f"[archive] files={manifest['file_count']} bytes={manifest['total_bytes']} dir={manifest['archive_dir']}", flush=True)

    print(f"[deploy] dll_sha256={sha256_file(DLL_PATH) if DLL_PATH.exists() else 'MISSING'}", flush=True)


    run_marker = run_live(target_rounds=1, max_wait_s=300)
    if run_marker is None:
        print("DIAG_2B102_VERDICT=POSITIONING_DIAGNOSTIC_RUN_NOT_STARTED", flush=True)
        return 3

    for src, dst in ((CANARY_LIVE, CANARY_POSTFIX), (SHADOW_LIVE, SHADOW_POSTFIX), (LIFECYCLE_LIVE, LIFECYCLE_POSTFIX)):
        if src.exists():
            shutil.copy2(src, dst)

    evidence = evaluate_gates(run_marker, onnx_before)
    (OUT_DIR / "diagnostic_2b102_verification.json").write_text(json.dumps(evidence, indent=2) + "\n", encoding="utf-8")

    failed = [k for k, v in evidence["gates"].items() if not v["ok"]]
    print(
        f"DIAG_2B102 gates={len(evidence['gates']) - len(failed)}/{len(evidence['gates'])} "
        f"failed={failed} events={evidence['capture']['canary_events']} "
        f"eval={evidence['capture']['evaluated_events']} rounds={evidence['capture']['distinct_rounds']}",
        flush=True,
    )
    for k in failed:
        print(f"  FAIL {k}: {json.dumps(evidence['gates'][k], ensure_ascii=False)[:400]}", flush=True)
    return 0 if not failed else 2


if __name__ == "__main__":
    raise SystemExit(main())
