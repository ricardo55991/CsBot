"""MARCO 2B.10.3.1 - auditoria offline da captura Shadow multi-round (esquema v2).

Le <dir>/positioning_canary_calibration.jsonl, <dir>/positioning_one_bot_canary.jsonl e
<dir>/positioning_shadow_telemetry.jsonl; materializa os artefatos do §15 em <dir>.

Reutiliza a grade de thresholds e a politica de diversidade do marco 2B.10.3 SEM
alterar numeros (importa audit_2b103_calibration como modulo e apenas troca os
caminhos de saida/entrada).

Nao aplica thresholds, nao concede autoridade, nao toca ONNX.
"""

import argparse
import json
import sys
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(Path(__file__).resolve().parent))
import audit_2b103_calibration as base  # noqa: E402

PRE_WINDOW_REASONS = {
    "FREEZETIME_OBSERVATION_ONLY",
    "NEURAL_SIDE_MASK_REJECTED",
    "NEURAL_SPOT_NOT_IN_CONTRACT",
    "NEURAL_SPOT_SECTOR_MISMATCH",
    "NEURAL_SPOT_NOT_CT_ALLOWED",
    "ROUND_CORRELATION_UNKNOWN",
    "NEURAL_FREEZE_END_TIME_MISSING",
    "NEURAL_FREEZE_END_TIME_INVALID",
}

NEW_ARTIFACTS = [
    "provisional_round_sequence.json",
    "runtime_round_sequence.json",
    "round_correlation.json",
    "freeze_window_multiround_audit.json",
    "positioning_canary_calibration.jsonl",
    "confidence_calibration_10round.json",
    "non_confidence_eligibility_analysis.json",
    "confidence_only_blocked_analysis.json",
    "threshold_grid_simulation.json",
    "threshold_recommendation.json",
    "sector_spot_mismatch_multiround.json",
    "spot_index_contract_audit.json",
    "protected_hashes.json",
    "targeted_test_result.json",
    "full_suite_baseline_comparison.json",
    "short_identity_verification.json",
    "per_round_accounting.json",
    "findings.json",
    "input_snapshot.json",
    "runtime_round_identity_contract_v2.json",
    "identity_fix_calibration_final_report.md",
    "deliverable_evidence.json",
]


def sha256_file(p: Path) -> str:
    return base.sha256_file(p)


def read_jsonl(p: Path):
    return base.read_jsonl(p)


def write_json(out_dir: Path, name: str, payload) -> Path:
    p = out_dir / name
    p.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return p


def provisional_sequence(canary_events):
    tokens = {}
    for e in canary_events:
        et = e.get("EventType")
        if et not in (
            "POSITIONING_GRANT_WINDOW_OPENED",
            "POSITIONING_ROUND_INSTANCE_ENDED",
            "POSITIONING_PROVISIONAL_STUB_REJECTED",
            "POSITIONING_FREEZE_END_WITHOUT_RUNTIME_ROUND",
            "POSITIONING_GRANT_WINDOW_DUPLICATE_FREEZE_END",
            "POSITIONING_ROUND_IDENTITY_AMBIGUOUS",
            "POSITIONING_RUNTIME_ROUND_RESTART_DETECTED",
        ):
            continue
        key = (e.get("ScoreRoundId"), e.get("RoundStartTick"), e.get("RuntimeRoundInstanceId"))
        rec = tokens.setdefault(key, {
            "score_round_id": e.get("ScoreRoundId"),
            "round_start_tick": e.get("RoundStartTick"),
            "runtime_round_instance_id": e.get("RuntimeRoundInstanceId"),
            "events": [],
            "admission": "UNKNOWN",
        })
        rec["events"].append({"event_type": et, "tick": e.get("Tick"), "reason": e.get("Reason")})
        if et == "POSITIONING_GRANT_WINDOW_OPENED":
            rec["admission"] = "ADMITTED"
        elif et == "POSITIONING_PROVISIONAL_STUB_REJECTED":
            rec["admission"] = "REJECTED_STUB"

    ordered = sorted(tokens.values(), key=lambda r: (
        r["round_start_tick"] if isinstance(r["round_start_tick"], int) else 1 << 30,
        r["score_round_id"] if isinstance(r["score_round_id"], int) else 1 << 30,
    ))
    admitted = [r for r in ordered if r["admission"] == "ADMITTED"]
    stubs = [r for r in ordered if r["admission"] == "REJECTED_STUB"]
    return {
        "artifact": "provisional_round_sequence.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "rule": (
            "RoundStart jogavel cria token PROVISORIO; o primeiro FreezeEnd canonico consome o "
            "RuntimeRoundInstanceId; RoundEnd sem FreezeEnd marca REJECTED_STUB e nao consome ID."
        ),
        "provisional_rounds_seen": len(ordered),
        "admitted_runtime_rounds": len(admitted),
        "rejected_stub_rounds": len(stubs),
        "stubs_do_not_consume_runtime_id": all(r["runtime_round_instance_id"] in (None, 0) for r in stubs),
        "tokens": ordered,
    }


def runtime_sequence(samples, canary_events, target_rounds):
    instances = {}
    for s in samples:
        iid = s.get("runtime_round_instance_id")
        if not iid:
            continue
        rec = instances.setdefault(iid, {
            "runtime_round_instance_id": iid,
            "internal_round_id": s.get("internal_round_id"),
            "score_round_id": s.get("score_round_id"),
            "match_phase": s.get("match_phase"),
            "round_start_tick": s.get("round_start_tick"),
            "freeze_end_tick": s.get("freeze_end_tick"),
            "round_end_tick": s.get("round_end_tick"),
            "samples": 0,
            "capture_phases": set(),
            "correlation_ok_rate": [0, 0],
        })
        rec["samples"] += 1
        rec["capture_phases"].add(s.get("capture_phase"))
        rec["correlation_ok_rate"][1] += 1
        rec["correlation_ok_rate"][0] += 1 if s.get("correlation_ok") else 0

    for e in canary_events:
        iid = e.get("RuntimeRoundInstanceId")
        if not iid:
            continue
        rec = instances.setdefault(iid, {
            "runtime_round_instance_id": iid,
            "internal_round_id": None,
            "score_round_id": None,
            "match_phase": None,
            "round_start_tick": e.get("RoundStartTick"),
            "freeze_end_tick": e.get("FreezeEndTick"),
            "round_end_tick": None,
            "samples": 0,
            "capture_phases": set(),
            "correlation_ok_rate": [0, 0],
            "telemetry_only": True,
        })
        # O evento padrao serializa FreezeEndTick/RoundStartTick como -1 quando ausente.
        # Somente valores >= 0 identificam o relogio real da instancia.
        rst = e.get("RoundStartTick")
        if isinstance(rst, int) and rst >= 0 and not isinstance(rec.get("round_start_tick"), int):
            rec["round_start_tick"] = rst
        fet = e.get("FreezeEndTick")
        if isinstance(fet, int) and fet >= 0:
            rec["freeze_end_tick"] = fet
        if e.get("EventType") == "POSITIONING_ROUND_INSTANCE_ENDED":
            rec["round_end_tick"] = e.get("Tick")

    ordered = sorted(instances.values(), key=lambda r: r["runtime_round_instance_id"])
    for rec in ordered:
        rec["capture_phases"] = sorted(p for p in rec["capture_phases"] if p)
        rec["correlation_ok"] = (
            f"{rec['correlation_ok_rate'][0]}/{rec['correlation_ok_rate'][1]}"
            if rec["correlation_ok_rate"][1] else "N/A"
        )
        rec.pop("correlation_ok_rate", None)
        rec["sequence_valid"] = (
            isinstance(rec["round_start_tick"], int) and rec["round_start_tick"] >= 0
            and isinstance(rec["freeze_end_tick"], int) and rec["freeze_end_tick"] > rec["round_start_tick"]
            and isinstance(rec["round_end_tick"], int) and rec["round_end_tick"] > rec["freeze_end_tick"]
        )

    ids = [r["runtime_round_instance_id"] for r in ordered]
    return {
        "artifact": "runtime_round_sequence.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "target_rounds": target_rounds,
        "instance_ids": ids,
        "monotonic_no_gaps": ids == list(range(1, len(ids) + 1)),
        "instances": ordered,
        "instances_with_samples": sum(1 for r in ordered if r["samples"] > 0),
        "instances_without_samples": [r["runtime_round_instance_id"] for r in ordered if r["samples"] == 0],
        "events_freezeless": sum(1 for e in canary_events
                                 if e.get("EventType") == "POSITIONING_FREEZE_END_WITHOUT_RUNTIME_ROUND"),
        "events_freezeless_pre_live": sum(1 for e in canary_events
                                          if e.get("EventType") == "POSITIONING_FREEZE_END_WITHOUT_RUNTIME_ROUND"
                                          and e.get("Reason") == "FREEZE_END_BEFORE_FIRST_ADMISSION"),
        "events_freezeless_after_admission": sum(1 for e in canary_events
                                                  if e.get("EventType") == "POSITIONING_FREEZE_END_WITHOUT_RUNTIME_ROUND"
                                                  and e.get("Reason") != "FREEZE_END_BEFORE_FIRST_ADMISSION"),
        "events_ambiguous": sum(1 for e in canary_events
                                if e.get("EventType") == "POSITIONING_ROUND_IDENTITY_AMBIGUOUS"),
        "events_restart": sum(1 for e in canary_events
                              if e.get("EventType") == "POSITIONING_RUNTIME_ROUND_RESTART_DETECTED"),
        "events_stub_rejected": sum(1 for e in canary_events
                                    if e.get("EventType") == "POSITIONING_PROVISIONAL_STUB_REJECTED"),
        "events_duplicate_freeze_end": sum(1 for e in canary_events
                                           if e.get("EventType") == "POSITIONING_GRANT_WINDOW_DUPLICATE_FREEZE_END"),
    }


def round_correlation(samples, sequence):
    meta = {r["runtime_round_instance_id"]: r for r in sequence["instances"]}
    rows = []
    for s in samples:
        iid = s.get("runtime_round_instance_id")
        m = meta.get(iid, {})
        fields = {
            "freeze_end_tick": (s.get("freeze_end_tick"), m.get("freeze_end_tick")),
            "round_start_tick": (s.get("round_start_tick"), m.get("round_start_tick")),
            "score_round_id": (s.get("score_round_id"), m.get("score_round_id")),
            "internal_round_id": (s.get("internal_round_id"), m.get("internal_round_id")),
        }
        mismatched = []
        for k, (a, b) in fields.items():
            if b is None:
                continue
            if k in ("freeze_end_tick", "round_start_tick") and (not isinstance(b, int) or b < 0):
                continue
            if a != b:
                mismatched.append(k)
        rows.append({
            "runtime_round_instance_id": iid,
            "internal_round_id": s.get("internal_round_id"),
            "score_round_id": s.get("score_round_id"),
            "bot_slot": s.get("bot_slot"),
            "tick": s.get("tick"),
            "correlation_ok": bool(s.get("correlation_ok")),
            "mismatched_fields": mismatched,
        })
    bad = [r for r in rows if r["mismatched_fields"] or not r["correlation_ok"]]
    return {
        "artifact": "round_correlation.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "rule": (
            "RoundCorrelation = RunId + RuntimeRoundInstanceId + InternalRoundId + ScoreRoundId + Team + BotSlot; "
            "ausente/ambigua => ROUND_CORRELATION_UNKNOWN (fail-closed)."
        ),
        "samples": len(rows),
        "correlation_ok": base.frac(sum(1 for r in rows if r["correlation_ok"]), len(rows)),
        "samples_with_mismatched_fields": len(bad),
        "mismatch_histogram": _hist([f for r in bad for f in (r["mismatched_fields"] or ["CORRELATION_NOT_OK"])]),
        "violations": bad[:100],
    }


def freeze_window_audit(samples, sequence, sequence_canary):
    per_instance = {}
    for s in samples:
        iid = s.get("runtime_round_instance_id")
        rec = per_instance.setdefault(iid, {
            "runtime_round_instance_id": iid,
            "freeze_end_tick": s.get("freeze_end_tick"),
            "first_evaluation_tick": None,
            "last_evaluation_tick": None,
            "post_freeze_span_ms": [None, None],
            "expired_samples": 0,
            "samples": 0,
            "window_full_samples": 0,
        })
        rec["samples"] += 1
        t = s.get("tick") or 0
        rec["first_evaluation_tick"] = t if rec["first_evaluation_tick"] is None else min(rec["first_evaluation_tick"], t)
        rec["last_evaluation_tick"] = t if rec["last_evaluation_tick"] is None else max(rec["last_evaluation_tick"], t)
        e = s.get("elapsed_post_freeze_ms")
        if isinstance(e, (int, float)):
            lo, hi = rec["post_freeze_span_ms"]
            rec["post_freeze_span_ms"] = [e if lo is None else min(lo, e), e if hi is None else max(hi, e)]
        if "NEURAL_GRANT_WINDOW_EXPIRED" in (s.get("failed_gates") or []):
            rec["expired_samples"] += 1
        if (s.get("window_sample_count") or 0) >= 5:
            rec["window_full_samples"] += 1

    return {
        "artifact": "freeze_window_multiround_audit.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "grant_window_seconds": 6.0,
        "clock_key": "RuntimeRoundInstanceId",
        "duplicate_freeze_end_events": sequence_canary["events_duplicate_freeze_end"],
        "freeze_end_without_provisional_events": sequence_canary["events_freezeless"],
        "freeze_end_without_provisional_pre_live": sequence_canary["events_freezeless_pre_live"],
        "freeze_end_without_provisional_after_admission": sequence_canary["events_freezeless_after_admission"],
        "expected_window_semantics": (
            "A janela de 6 s cobre apenas a abertura do round; amostras apos o limite sao "
            "NEURAL_GRANT_WINDOW_EXPIRED por desenho, nao por defeito de relogio."
        ),
        "per_instance": [per_instance[k] for k in sorted(per_instance)],
    }


def sector_spot_mismatch(samples, datasets):
    def rec(s):
        return {
            "sector": s.get("neural_sector"),
            "spot": s.get("neural_spot"),
            "canonical_sector": s.get("canonical_spot_sector"),
            "role": s.get("role"),
            "score_round_id": s.get("score_round_id"),
            "bot_slot": s.get("bot_slot"),
            "capture_phase": s.get("capture_phase"),
            "window_sample_count": s.get("window_sample_count"),
            "stable_sector_count": s.get("stable_sector_count"),
            "stable_spot_count": s.get("stable_spot_count"),
            "masked_spot_top1_index": s.get("masked_spot_top1_index"),
            "raw_top1_probability": s.get("masked_spot_top1_probability"),
            "gate_reason": s.get("gate_reason"),
            "excluded_before_window": (s.get("gate_reason") in PRE_WINDOW_REASONS),
        }

    mism = [s for s in samples if s.get("sector_spot_compatible") is False]
    coherent = [s for s in samples if s.get("sector_spot_compatible") is True]
    in_window = [s for s in mism if (s.get("window_sample_count") or 0) >= 5]
    non_conf_mismatch = [s for s in datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]
                         if s.get("sector_spot_compatible") is False]

    by_key = {}
    for s in mism:
        for dim, val in (
            ("sector", s.get("neural_sector")),
            ("spot", s.get("neural_spot")),
            ("role", s.get("role")),
            ("capture_phase", s.get("capture_phase")),
            ("score_round_id", s.get("score_round_id")),
            ("bot_slot", s.get("bot_slot")),
        ):
            by_key.setdefault(dim, {}).setdefault(str(val), 0)
            by_key[dim][str(val)] += 1

    return {
        "artifact": "sector_spot_mismatch_multiround.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "contract": "PositioningSpotSemanticContract (53 classes)",
        "definition": {
            "mismatch": "neural_sector != canonical sector do NeuralSpot (sector_spot_compatible == false)",
            "raw_top1_vs_masked_top1": (
                "o spot neural amostrado e o argmax POS-MASCARA (masked_spot_top1_index); "
                "a coerencia e medida entre esse spot e o setor neural"
            ),
            "excluded_before_stability_window": sorted(PRE_WINDOW_REASONS),
        },
        "totals": {
            "samples": len(samples),
            "mismatch": len(mism),
            "mismatch_fraction": base.frac(len(mism), len(samples)),
            "coherent": len(coherent),
            "coherent_fraction": base.frac(len(coherent), len(samples)),
        },
        "invariants": {
            "mismatch_in_stability_window": len(in_window),
            "mismatch_in_non_confidence_eligible": len(non_conf_mismatch),
            "mismatch_excluded_before_window": len([s for s in mism if s.get("gate_reason") in PRE_WINDOW_REASONS]),
            "mismatch_inside_window_after_gate": len(in_window),
        },
        "histogram_by_dimension": by_key,
        "examples": [rec(s) for s in mism[:40]],
    }


def _hist(values):
    out = {}
    for v in values:
        out[str(v)] = out.get(str(v), 0) + 1
    return dict(sorted(out.items(), key=lambda kv: -kv[1]))


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dir", required=True)
    ap.add_argument("--target-rounds", type=int, default=10)
    ns = ap.parse_args()

    out_dir = Path(ns.dir)
    if not out_dir.is_absolute():
        out_dir = (BASE_DIR / out_dir).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    cal = out_dir / "positioning_canary_calibration.jsonl"
    canary = out_dir / "positioning_one_bot_canary.jsonl"
    shadow = out_dir / "positioning_shadow_telemetry.jsonl"

    # Redireciona o modulo base para os caminhos desta tentativa.
    base.OUT_DIR = out_dir
    base.CALIBRATION = cal
    base.CANARY = canary

    samples = read_jsonl(cal)
    canary_events = read_jsonl(canary)
    if not samples:
        print("AUDIT_2B1031_VERDICT=NO_CALIBRATION_SAMPLES", flush=True)
        return 3

    datasets = base.build_datasets(samples)
    base.ALL_SAMPLE_CACHE["non_conf"] = datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]

    prov = provisional_sequence(canary_events)
    seq = runtime_sequence(samples, canary_events, ns.target_rounds)
    corr = round_correlation(samples, seq)
    freeze = freeze_window_audit(samples, seq, seq)
    calibration = base.calibration_artifacts(datasets)
    non_conf, conf_only = base.eligibility_artifacts(datasets, samples)
    grid = base.grid_artifact(datasets)
    recommendation = base.recommendation_artifact(grid)
    mismatch = sector_spot_mismatch(samples, datasets)
    spot_index = base.spot_index_artifact(samples)
    hashes = base.protected_hashes()
    accounting = base.per_round_accounting(samples, canary_events)

    write_json(out_dir, "provisional_round_sequence.json", prov)
    write_json(out_dir, "runtime_round_sequence.json", seq)
    write_json(out_dir, "round_correlation.json", corr)
    write_json(out_dir, "freeze_window_multiround_audit.json", freeze)
    write_json(out_dir, "confidence_calibration_10round.json", calibration)
    write_json(out_dir, "non_confidence_eligibility_analysis.json", non_conf)
    write_json(out_dir, "confidence_only_blocked_analysis.json", conf_only)
    write_json(out_dir, "threshold_grid_simulation.json", grid)
    write_json(out_dir, "threshold_recommendation.json", recommendation)
    write_json(out_dir, "sector_spot_mismatch_multiround.json", mismatch)
    write_json(out_dir, "spot_index_contract_audit.json", spot_index)
    write_json(out_dir, "protected_hashes.json", hashes)
    write_json(out_dir, "per_round_accounting.json", accounting)

    # ------------------------------------------------------------------ veredito
    blockers = []
    identity_blockers = []
    key_blockers = []

    ids = seq["instance_ids"]
    if ids != list(range(1, len(ids) + 1)):
        identity_blockers.append(f"RUNTIME_ROUND_IDENTITY_NON_MONOTONIC:{ids}")
    if len(ids) != ns.target_rounds:
        identity_blockers.append(f"ADMITTED_ROUNDS_{len(ids)}_EXPECTED_{ns.target_rounds}")
    if seq["instances_without_samples"]:
        identity_blockers.append(f"RUNTIME_ROUND_WITHOUT_NEURAL_SAMPLES:{seq['instances_without_samples']}")
    if any(not r["sequence_valid"] for r in seq["instances"] if r["samples"] > 0):
        identity_blockers.append("RUNTIME_ROUND_SEQUENCE_INVALID")
    if seq["events_freezeless_after_admission"] > 0:
        identity_blockers.append(
            f"FREEZE_END_WITHOUT_PROVISIONAL_AFTER_ADMISSION:{seq['events_freezeless_after_admission']}")
    if seq["events_ambiguous"] > 0:
        identity_blockers.append(f"ROUND_IDENTITY_AMBIGUOUS:{seq['events_ambiguous']}")
    if seq["events_restart"] > 0:
        identity_blockers.append(f"RUNTIME_ROUND_RESTART_DETECTED:{seq['events_restart']}")

    reason_hist = _hist([s.get("gate_reason") or "UNKNOWN" for s in samples])
    freeze_clock_missing = reason_hist.get("NEURAL_FREEZE_END_TIME_MISSING", 0)
    if freeze_clock_missing > 0:
        key_blockers.append(f"FREEZE_CLOCK_KEYED_BY_SCORE_ROUND:{freeze_clock_missing}/{len(samples)}")
    if corr["samples_with_mismatched_fields"] > 0:
        key_blockers.append(
            f"ROUND_CORRELATION_FIELD_MISMATCH:{corr['samples_with_mismatched_fields']}/{len(samples)}")
    if mismatch["invariants"]["mismatch_in_stability_window"] > 0:
        key_blockers.append(
            f"SECTOR_SPOT_MISMATCH_IN_STABILITY_WINDOW:{mismatch['invariants']['mismatch_in_stability_window']}")

    grants = [e for e in canary_events if e.get("EventType") == "NEURAL_AUTHORITY_GRANTED"]
    routes = [e for e in canary_events if e.get("EventType") == "NEURAL_ROUTE_STARTED"]
    if grants or routes:
        blockers.append(f"NO_LEASE_VIOLATED:grants={len(grants)} routes={len(routes)}")

    if identity_blockers:
        verdict = "POSITIONING_RUNTIME_ROUND_IDENTITY_FAILED"
    elif key_blockers:
        verdict = "POSITIONING_ROUND_KEY_SEPARATION_FAILED"
    elif seq["instances_with_samples"] < ns.target_rounds:
        verdict = "POSITIONING_CALIBRATION_COVERAGE_INSUFFICIENT"
    elif len(datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]) == 0:
        verdict = "POSITIONING_NON_CONFIDENCE_GATES_BLOCK_ALL"
    elif recommendation["recommendation"] is None:
        verdict = "POSITIONING_THRESHOLDS_REQUIRE_CALIBRATION"
    else:
        verdict = "POSITIONING_THRESHOLD_RECOMMENDATION_READY"

    findings = {
        "artifact": "findings.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "verdict": verdict,
        "identity_blockers": identity_blockers,
        "key_separation_blockers": key_blockers,
        "no_lease_blockers": blockers,
        "runtime_gate_reason_histogram": reason_hist,
        "runtime_gate_reason_denominator": len(samples),
        "identity": {
            "provisional_rounds_seen": prov["provisional_rounds_seen"],
            "admitted_runtime_rounds": prov["admitted_runtime_rounds"],
            "rejected_stub_rounds": prov["rejected_stub_rounds"],
            "stubs_do_not_consume_runtime_id": prov["stubs_do_not_consume_runtime_id"],
            "instance_ids": ids,
            "freeze_end_without_provisional_pre_live": seq["events_freezeless_pre_live"],
            "freeze_end_without_provisional_after_admission": seq["events_freezeless_after_admission"],
        },
        "counts": {
            "samples": len(samples),
            "instances": len(ids),
            "rounds_with_samples": seq["instances_with_samples"],
            "non_confidence_eligible": len(datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]),
            "confidence_only_blocked": len(datasets["CONFIDENCE_ONLY_BLOCKED_SAMPLES"]),
            "grid_combinations": len(grid["combinations"]),
            "grid_accepted": recommendation["accepted_count"],
        },
        "fractions": {
            "non_confidence_eligible": base.frac(len(datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]), len(samples)),
            "confidence_only_blocked": base.frac(len(datasets["CONFIDENCE_ONLY_BLOCKED_SAMPLES"]), len(samples)),
            "all_confidence_pass": base.frac(sum(1 for s in samples if s.get("all_confidence_pass")), len(samples)),
            "sector_spot_mismatch": base.frac(mismatch["totals"]["mismatch"], len(samples)),
        },
        "sector_spot_mismatch": mismatch["invariants"],
        "threshold_recommendation": recommendation["recommendation"],
        "thresholds_applied": False,
        "thresholds_current": base.CURRENT,
        "neural_grants": 0,
        "limitations": [
            "Captura Shadow sem lease neural: nenhuma autoridade foi concedida.",
            "Registros de FREEZE permanecem na telemetria e sao excluidos das distribuicoes de calibracao.",
            "Stubs (RoundEnd sem FreezeEnd) sao registrados e nao contam para a admissao.",
        ],
    }
    write_json(out_dir, "findings.json", findings)

    report = _report(findings, seq, calibration, recommendation, accounting, hashes, mismatch)
    (out_dir / "identity_fix_calibration_final_report.md").write_text(report, encoding="utf-8")

    print(
        f"AUDIT_2B1031_VERDICT={verdict} samples={len(samples)} instances={ids} "
        f"stubs={prov['rejected_stub_rounds']} non_conf={len(datasets['NON_CONFIDENCE_ELIGIBLE_SAMPLES'])} "
        f"conf_only={len(datasets['CONFIDENCE_ONLY_BLOCKED_SAMPLES'])} mismatch={mismatch['totals']['mismatch_fraction']} "
        f"accepted={recommendation['accepted_count']}",
        flush=True,
    )
    for b in identity_blockers + key_blockers + blockers:
        print("  BLOCKER:", b)
    return 0


def _report(findings, seq, calibration, recommendation, accounting, hashes, mismatch) -> str:
    rec = recommendation["recommendation"]
    lines = [
        "# MARCO 2B.10.3.1 - Identidade monotônica de round e calibração Shadow multi-round",
        "",
        f"**Veredito:** `{findings['verdict']}`",
        f"**Natureza do dado:** `REAL` (captura de runtime CS2, sem lease neural)",
        "",
        "## Identidade",
        "",
        f"- `provisional_rounds_seen` = {findings['identity']['provisional_rounds_seen']}",
        f"- `admitted_runtime_rounds` = {findings['identity']['admitted_runtime_rounds']}",
        f"- `rejected_stub_rounds` = {findings['identity']['rejected_stub_rounds']}",
        f"- `RuntimeRoundInstanceId` = {findings['identity']['instance_ids']}",
        f"- FreezeEnd sem token (pré-live / pós-admissão) = "
        f"{findings['identity']['freeze_end_without_provisional_pre_live']} / "
        f"{findings['identity']['freeze_end_without_provisional_after_admission']}",
        "",
        "## Cobertura",
        "",
        f"- amostras = {findings['counts']['samples']}",
        f"- rounds com amostras = {findings['counts']['rounds_with_samples']}",
        f"- `NEURAL_FREEZE_END_TIME_MISSING` = "
        f"{findings['runtime_gate_reason_histogram'].get('NEURAL_FREEZE_END_TIME_MISSING', 0)}/"
        f"{findings['runtime_gate_reason_denominator']}",
        f"- não-confiança elegível = {findings['fractions']['non_confidence_eligible']}",
        f"- bloqueados apenas por confiança = {findings['fractions']['confidence_only_blocked']}",
        f"- mismatch setor↔spot = {findings['fractions']['sector_spot_mismatch']}",
        "",
        "## Invariantes de mismatch",
        "",
        f"- em StabilityWindow = {mismatch['invariants']['mismatch_in_stability_window']}",
        f"- em NonConfidenceEligible = {mismatch['invariants']['mismatch_in_non_confidence_eligible']}",
        f"- excluídos antes da janela = {mismatch['invariants']['mismatch_excluded_before_window']}",
        "",
        "## Recomendação de thresholds",
        "",
        f"- `thresholds_applied` = false",
        f"- combinações de grade aceitas = {recommendation['accepted_count']}",
    ]
    if rec is None:
        lines.append("- recomendação = `None` (calibração insuficiente)")
    else:
        lines.append(
            f"- recomendação = state {rec['state']}, sector {rec['sector']}, "
            f"spot {rec['spot']}, margin {rec['margin']} "
            f"(rounds simulados = {rec['distinct_rounds_simulated']})"
        )
    lines += [
        "",
        "## Contabilidade",
        "",
        f"- instâncias = {accounting['total_instances']}",
        f"- grants neurais = {accounting['neural_authority_grants']}",
        f"- rotas neurais iniciadas = {accounting['neural_route_started']}",
        "",
        "## Hashes protegidos",
        "",
    ]
    for name, meta in sorted(hashes.get("files", {}).items()):
        h = meta.get("sha256")
        lines.append(f"- `{name}`: `{h}`" if h else f"- `{name}`: MISSING")
    lines += [
        "",
        "## Bloqueadores",
        "",
    ]
    all_blockers = findings["identity_blockers"] + findings["key_separation_blockers"] + findings["no_lease_blockers"]
    lines += [f"- `{b}`" for b in all_blockers] if all_blockers else ["- nenhum"]
    lines += [
        "",
        "> Nenhum threshold foi aplicado. Nenhuma autoridade neural foi concedida.",
        "",
    ]
    return "\n".join(lines)


if __name__ == "__main__":
    raise SystemExit(main())
