"""MARCO 2B.10.3.1 §11 - verificacao curta da identidade de round (2 rounds admitidos, SEM lease).

Le:
  <dir>/positioning_canary_calibration.jsonl
  <dir>/positioning_one_bot_canary.jsonl
  <dir>/positioning_shadow_telemetry.jsonl (opcional)

Escreve:
  <dir>/short_identity_verification.json

Veredito: PASSED | POSITIONING_RUNTIME_ROUND_IDENTITY_FAILED
Nao concede autoridade, nao altera nada.
"""

import argparse
import hashlib
import json
import sys
from pathlib import Path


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


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--expected-rounds", type=int, default=2)
    ap.add_argument("--out-name", default="short_identity_verification.json")
    ns = ap.parse_args()

    d = Path(ns.dir)
    if not d.is_absolute():
        d = (Path(__file__).resolve().parents[2] / d).resolve()

    cal_path = d / "positioning_canary_calibration.jsonl"
    canary_path = d / "positioning_one_bot_canary.jsonl"
    shadow_path = d / "positioning_shadow_telemetry.jsonl"

    for p in (cal_path, canary_path):
        if not p.exists():
            payload = {
                "artifact": ns.out_name,
                "marco": "2B.10.3.1",
                "verdict": "POSITIONING_RUNTIME_ROUND_IDENTITY_FAILED",
                "blockers": [f"MISSING_INPUT:{p.name}"],
            }
            (d / ns.out_name).write_text(
                json.dumps(payload, indent=2) + "\n", encoding="utf-8")
            print("SHORT_VERIFY verdict=POSITIONING_RUNTIME_ROUND_IDENTITY_FAILED missing=" + p.name)
            return 1

    samples = read_jsonl(cal_path)
    canary = read_jsonl(canary_path)
    shadow = read_jsonl(shadow_path)

    granted = [e for e in canary if e.get("EventType") == "POSITIONING_GRANT_WINDOW_OPENED"]
    ended = [e for e in canary if e.get("EventType") == "POSITIONING_ROUND_INSTANCE_ENDED"]
    stubs = [e for e in canary if e.get("EventType") == "POSITIONING_PROVISIONAL_STUB_REJECTED"]
    duplicate_freeze = [e for e in canary if e.get("EventType") == "POSITIONING_GRANT_WINDOW_DUPLICATE_FREEZE_END"]
    freeze_without_token = [e for e in canary
                            if e.get("EventType") == "POSITIONING_FREEZE_END_WITHOUT_RUNTIME_ROUND"]
    grants = [e for e in canary if e.get("EventType") == "NEURAL_AUTHORITY_GRANTED"]
    routes = [e for e in canary if e.get("EventType") == "NEURAL_ROUTE_STARTED"]
    pre_live = [e for e in freeze_without_token
                if e.get("Reason") == "FREEZE_END_BEFORE_FIRST_ADMISSION"]
    post_admission_orphan = [e for e in freeze_without_token
                             if e.get("Reason") != "FREEZE_END_BEFORE_FIRST_ADMISSION"]

    committed_ids = sorted({e.get("RuntimeRoundInstanceId") for e in granted if e.get("RuntimeRoundInstanceId")})
    ended_ids = sorted({e.get("RuntimeRoundInstanceId") for e in ended if e.get("RuntimeRoundInstanceId")})
    sample_ids = sorted({s.get("runtime_round_instance_id") for s in samples if s.get("runtime_round_instance_id")})

    instance_meta = {}
    for e in granted:
        iid = e.get("RuntimeRoundInstanceId")
        if not iid:
            continue
        instance_meta.setdefault(iid, {})["freeze_end_tick"] = e.get("FreezeEndTick")
        instance_meta[iid]["round_start_tick"] = e.get("RoundStartTick")
        instance_meta[iid]["score_round_id"] = e.get("ScoreRoundId")
        instance_meta[iid]["internal_round_id"] = e.get("InternalRoundId")
    for e in ended:
        iid = e.get("RuntimeRoundInstanceId")
        if iid in instance_meta:
            instance_meta[iid]["round_end_tick"] = e.get("Tick")

    samples_by_instance = {}
    for s in samples:
        samples_by_instance.setdefault(s.get("runtime_round_instance_id"), 0)
        samples_by_instance[s.get("runtime_round_instance_id")] += 1

    blockers = []
    warnings = []

    if committed_ids != list(range(1, ns.expected_rounds + 1)):
        blockers.append(f"COMMITTED_IDS_NOT_MONOTONIC_1..{ns.expected_rounds}:{committed_ids}")
    if ended_ids != committed_ids:
        blockers.append(f"NOT_ALL_ADMITTED_INSTANCES_ENDED:ended={ended_ids} committed={committed_ids}")
    if sample_ids != committed_ids:
        blockers.append(f"SAMPLE_IDS_DIFFER_FROM_ADMITTED: samples={sample_ids} committed={committed_ids}")
    for iid in committed_ids:
        if samples_by_instance.get(iid, 0) < 1:
            blockers.append(f"INSTANCE_WITHOUT_SAMPLES:{iid}")
        meta = instance_meta.get(iid, {})
        if meta.get("freeze_end_tick") is None:
            blockers.append(f"INSTANCE_WITHOUT_FREEZE_END:{iid}")
        if meta.get("round_end_tick") is None:
            blockers.append(f"INSTANCE_WITHOUT_ROUND_END:{iid}")

    freeze_clock_missing = sum(
        1 for s in samples
        if "NEURAL_FREEZE_END_TIME_MISSING" in (s.get("failed_gates") or [])
        or s.get("gate_reason") == "NEURAL_FREEZE_END_TIME_MISSING"
    )
    if freeze_clock_missing:
        blockers.append(f"NEURAL_FREEZE_END_TIME_MISSING:{freeze_clock_missing}/{len(samples)}")

    state_leaks = []
    for s in samples:
        iid = s.get("runtime_round_instance_id")
        meta = instance_meta.get(iid, {})
        if not s.get("correlation_ok"):
            state_leaks.append({"bot_slot": s.get("bot_slot"), "tick": s.get("tick"),
                                "reason": "CORRELATION_NOT_OK", "instance": iid})
            continue
        if meta.get("freeze_end_tick") is not None and s.get("freeze_end_tick") != meta["freeze_end_tick"]:
            state_leaks.append({"bot_slot": s.get("bot_slot"), "tick": s.get("tick"),
                                "reason": "FREEZE_END_TICK_MISMATCH", "instance": iid,
                                "sample": s.get("freeze_end_tick"), "instance_value": meta["freeze_end_tick"]})
            continue
        if meta.get("round_start_tick") is not None and s.get("round_start_tick") != meta["round_start_tick"]:
            state_leaks.append({"bot_slot": s.get("bot_slot"), "tick": s.get("tick"),
                                "reason": "ROUND_START_TICK_MISMATCH", "instance": iid})
    if state_leaks:
        blockers.append(f"STATE_LEAK_DETECTED:{len(state_leaks)}/{len(samples)}")

    if grants:
        blockers.append(f"NEURAL_AUTHORITY_GRANTED_NOT_ZERO:{len(grants)}")
    if routes:
        blockers.append(f"NEURAL_ROUTE_STARTED_NOT_ZERO:{len(routes)}")
    if post_admission_orphan:
        blockers.append(f"FREEZE_END_WITHOUT_PROVISIONAL_AFTER_ADMISSION:{len(post_admission_orphan)}")

    provisional_seen = len(committed_ids) + len(stubs)
    if stubs:
        warnings.append(f"REJECTED_STUBS:{len(stubs)} (nao consomem ID canonico)")
    if duplicate_freeze:
        warnings.append(f"DUPLICATE_FREEZE_END_EVENTS:{len(duplicate_freeze)}")

    residue = len(samples) - sum(samples_by_instance.values())
    if residue:
        blockers.append(f"ACCOUNTING_RESIDUE:{residue}")

    verdict = "PASSED" if not blockers else "POSITIONING_RUNTIME_ROUND_IDENTITY_FAILED"

    payload = {
        "artifact": ns.out_name,
        "marco": "2B.10.3.1",
        "section": "11",
        "nature": "REAL",
        "inputs": {
            "calibration": {"path": str(cal_path), "sha256": sha256_file(cal_path), "samples": len(samples)},
            "canary": {"path": str(canary_path), "sha256": sha256_file(canary_path), "events": len(canary)},
            "shadow": ({"path": str(shadow_path), "sha256": sha256_file(shadow_path), "events": len(shadow)}
                       if shadow_path.exists() else None),
        },
        "expected_rounds": ns.expected_rounds,
        "committed_instance_ids": committed_ids,
        "ended_instance_ids": ended_ids,
        "sample_instance_ids": sample_ids,
        "instance_meta": {str(k): v for k, v in instance_meta.items()},
        "samples_per_instance": {str(k): v for k, v in sorted(samples_by_instance.items(), key=lambda kv: (kv[0] is None, kv[0]))},
        "provisional_rounds_seen": provisional_seen,
        "admitted_runtime_rounds": len(committed_ids),
        "rejected_stub_rounds": len(stubs),
        "denominators": {
            "samples": len(samples),
            "freeze_clock_missing": f"{freeze_clock_missing}/{len(samples)}",
            "state_leak": f"{len(state_leaks)}/{len(samples)}",
            "grants": f"{len(grants)}/{len(samples)}",
            "routes_started": f"{len(routes)}/{len(samples)}",
        },
        "freeze_end_without_provisional_pre_live": len(pre_live),
        "freeze_end_without_provisional_after_admission": len(post_admission_orphan),
        "state_leaks": state_leaks[:50],
        "blockers": blockers,
        "warnings": warnings,
        "verdict": verdict,
    }
    (d / ns.out_name).write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")

    print(
        f"SHORT_VERIFY verdict={verdict} committed={committed_ids} ended={ended_ids} "
        f"samples={len(samples)} freeze_missing={freeze_clock_missing} leaks={len(state_leaks)} "
        f"grants={len(grants)} routes={len(routes)} stubs={len(stubs)}"
    )
    for b in blockers:
        print("  BLOCKER:", b)
    return 0 if verdict == "PASSED" else 1


if __name__ == "__main__":
    raise SystemExit(main())
