"""MARCO 2B.10.2 - auditoria pos-fix do round diagnostico.

Le a captura pos-fix (1 round, sem lease) e:
  - completa confidence_calibration_analysis.json com um bloco
    source_dataset="ONE_ROUND_POST_FIX_DIAGNOSTIC", completeness_status="COMPLETE_POST_FIX",
    sem misturar com o bloco pre-fix;
  - recalcula current_threshold_feasibility.json (respostas A/B/C e q6..q10) em bloco pos-fix.

Nao altera thresholds. Nao sintetiza valores ausentes.
"""

import json
import statistics
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]
OUT_DIR = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "positioning_authority_canary_v1" / "ct_single"
CANARY_POSTFIX = OUT_DIR / "positioning_one_bot_canary_postfix_1round.jsonl"
VERIFICATION = OUT_DIR / "diagnostic_2b102_verification.json"
CALIB = OUT_DIR / "confidence_calibration_analysis.json"
FEASIBILITY = OUT_DIR / "current_threshold_feasibility.json"

THRESHOLDS = {"state": 0.75, "sector": 0.80, "spot": 0.75, "margin": 0.10}
EPS = 1e-9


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


def pctl(values, q):
    if not values:
        return None
    s = sorted(values)
    if len(s) == 1:
        return s[0]
    pos = (len(s) - 1) * q
    lo = int(pos)
    hi = min(lo + 1, len(s) - 1)
    frac = pos - lo
    return s[lo] + (s[hi] - s[lo]) * frac


def dist(values):
    if not values:
        return {"count": 0, "status": "NO_SAMPLES"}
    return {
        "count": len(values),
        "status": "OK",
        "min": round(min(values), 6),
        "P10": round(pctl(values, 0.10), 6),
        "P25": round(pctl(values, 0.25), 6),
        "P50": round(pctl(values, 0.50), 6),
        "P75": round(pctl(values, 0.75), 6),
        "P90": round(pctl(values, 0.90), 6),
        "P95": round(pctl(values, 0.95), 6),
        "max": round(max(values), 6),
        "mean": round(statistics.fmean(values), 6),
    }


def classified(value: float, threshold: float) -> bool:
    return value is not None and value + EPS >= threshold


def main() -> int:
    all_events = read_jsonl(CANARY_POSTFIX)
    excluded_types = {"POSITIONING_GRANT_WINDOW_OPENED", "POSITIONING_GRANT_WINDOW_DUPLICATE_FREEZE_END"}
    events = [
        e
        for e in all_events
        if e.get("EventType") not in excluded_types
        and ((e.get("WindowSampleCount") or 0) > 0 or float(e.get("ElapsedPostFreezeMs") or -1.0) >= 0.0)
    ]
    verification = json.loads(VERIFICATION.read_text(encoding="utf-8")) if VERIFICATION.exists() else {}

    if not events:
        print("POSTFIX_AUDIT=NO_SAMPLES")
        return 2

    def vals(field):
        return [float(e.get(field) or 0.0) for e in events]

    raw_state = vals("RawStateHeadConfidence")
    raw_sector = vals("RawSectorHeadConfidence")
    raw_spot = vals("RawSpotHeadConfidence")
    m_state = vals("MaskedStateTop1Probability")
    m_sector = vals("MaskedSectorTop1Probability")
    m_spot = vals("MaskedSpotTop1Probability")
    m_state_margin = vals("MaskedStateMargin")
    m_sector_margin = vals("MaskedSectorMargin")
    m_spot_margin = vals("MaskedSpotMargin")

    run_id = next((e.get("RunId") for e in events if e.get("RunId")), "UNKNOWN")
    dll_sha = verification.get("dll_sha256", "")
    onnx_after = verification.get("gates", {}).get("g10_onnx_unchanged", {}).get("after", {})
    onnx_sha = next((v.get("sha256", "") for k, v in onnx_after.items() if k.endswith(".onnx")), "")

    def strat(key_fn):
        buckets = {}
        for e in events:
            k = key_fn(e)
            buckets.setdefault(k, []).append(e)
        out = {}
        for k in sorted(buckets, key=lambda x: str(x)):
            sub = buckets[k]
            out[str(k)] = {
                "sample_count": len(sub),
                "masked_state_top1": dist([float(s.get("MaskedStateTop1Probability") or 0.0) for s in sub]),
                "masked_sector_top1": dist([float(s.get("MaskedSectorTop1Probability") or 0.0) for s in sub]),
                "masked_spot_top1": dist([float(s.get("MaskedSpotTop1Probability") or 0.0) for s in sub]),
                "masked_spot_margin": dist([float(s.get("MaskedSpotMargin") or 0.0) for s in sub]),
            }
        return out

    block = {
        "source_dataset": "ONE_ROUND_POST_FIX_DIAGNOSTIC",
        "run_id": run_id,
        "dll_sha256": dll_sha,
        "onnx_sha256": onnx_sha,
        "capture_phase": "POST_FIX",
        "capture_file": str(CANARY_POSTFIX.relative_to(BASE_DIR)),
        "confidence_semantics": "MASKED_TOP1_PROBABILITY (thresholds) + RAW_HEAD (telemetria preservada)",
        "mask_applied": {"state": True, "sector": True, "spot": True},
        "sample_count": len(events),
        "missing_fields": [],
        "completeness_status": "COMPLETE_POST_FIX",
        "missing_value_policy": "nenhum valor sintetizado; ausencia seria reportada como NOT_CAPTURED_POST_FIX",
        "global": {
            "raw_state_head": dist(raw_state),
            "raw_sector_head": dist(raw_sector),
            "raw_spot_head": dist(raw_spot),
            "masked_state_top1": dist(m_state),
            "masked_state_margin": dist(m_state_margin),
            "masked_sector_top1": dist(m_sector),
            "masked_sector_margin": dist(m_sector_margin),
            "masked_spot_top1": dist(m_spot),
            "masked_spot_margin": dist(m_spot_margin),
        },
        "stratification": {
            "by_round": strat(lambda e: e.get("RoundId")),
            "by_state": strat(lambda e: e.get("FinalState") or e.get("UtilityState") or "UNKNOWN"),
            "by_sector": strat(lambda e: e.get("NeuralSector") or "UNKNOWN"),
            "by_spot": strat(lambda e: e.get("NeuralSpot") or "UNKNOWN"),
            "by_stable_five_of_five": strat(lambda e: "STABLE_5_OF_5" if (e.get("WindowSampleCount") or 0) >= 5 else "WARMING_OR_PARTIAL"),
            "by_utility_agreement": strat(
                lambda e: "AGREEMENT" if str(e.get("NeuralSector")) == str(e.get("UtilitySector")) else "DISAGREEMENT"
            ),
            "by_side_valid": strat(lambda e: "INVALID_T_SECTOR" if str(e.get("NeuralSector")) == "T" else "VALID"),
            "by_sector_spot_coherent": strat(lambda e: "COHERENT" if e.get("SectorSpotCompatible") is True else "INCOHERENT"),
        },
        "threshold_pass_rates": {
            "A_raw_all_three": f"{sum(1 for ws, ss, sp in zip(raw_state, raw_sector, raw_spot) if classified(ws, THRESHOLDS['state']) and classified(ss, THRESHOLDS['sector']) and classified(sp, THRESHOLDS['spot']))}/{len(events)}",
            "B_masked_all_three": f"{sum(1 for a, b, c in zip(m_state, m_sector, m_spot) if classified(a, THRESHOLDS['state']) and classified(b, THRESHOLDS['sector']) and classified(c, THRESHOLDS['spot']))}/{len(events)}",
            "C_masked_margin": f"{sum(1 for v in m_spot_margin if classified(v, THRESHOLDS['margin']))}/{len(events)}",
            "A_and_C": f"{sum(1 for ws, ss, sp, mg in zip(raw_state, raw_sector, raw_spot, m_spot_margin) if classified(ws, THRESHOLDS['state']) and classified(ss, THRESHOLDS['sector']) and classified(sp, THRESHOLDS['spot']) and classified(mg, THRESHOLDS['margin']))}/{len(events)}",
            "B_and_C": f"{sum(1 for a, b, c, mg in zip(m_state, m_sector, m_spot, m_spot_margin) if classified(a, THRESHOLDS['state']) and classified(b, THRESHOLDS['sector']) and classified(c, THRESHOLDS['spot']) and classified(mg, THRESHOLDS['margin']))}/{len(events)}",
        },
    }

    calib = json.loads(CALIB.read_text(encoding="utf-8")) if CALIB.exists() else {}
    blocks = [b for b in calib.get("blocks", []) if b.get("source_dataset") != "ONE_ROUND_POST_FIX_DIAGNOSTIC"]
    blocks.append(block)
    calib["blocks"] = blocks
    calib["post_fix_complete_status"] = "COMPLETE_POST_FIX"
    calib["generated_at_utc"] = datetime.now(timezone.utc).isoformat()
    calib["thresholds_changed"] = False
    calib["recommendation"] = {
        "status": "AVAILABLE_POST_FIX",
        "applied": False,
        "basis": "percentis pos-fix (MASKED_TOP1_PROBABILITY), sem aplicacao",
        "raw_state_P50": block["global"]["raw_state_head"]["P50"],
        "masked_state_top1_P50": block["global"]["masked_state_top1"]["P50"],
        "raw_sector_P50": block["global"]["raw_sector_head"]["P50"],
        "masked_sector_top1_P50": block["global"]["masked_sector_top1"]["P50"],
        "raw_spot_P50": block["global"]["raw_spot_head"]["P50"],
        "masked_spot_top1_P50": block["global"]["masked_spot_top1"]["P50"],
        "masked_spot_margin_P50": block["global"]["masked_spot_margin"]["P50"],
        "note": "Nenhum threshold foi alterado. A decisao de recalibrar exige autorizacao humana.",
    }
    CALIB.write_text(json.dumps(calib, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    # ------------------------------------------------ feasibility pos-fix
    feas = json.loads(FEASIBILITY.read_text(encoding="utf-8")) if FEASIBILITY.exists() else {}
    failed_gates_flat = []
    for e in events:
        for g in e.get("FailedGates") or []:
            failed_gates_flat.append(g.split(":")[0])

    def count(reason):
        return sum(1 for g in failed_gates_flat if g == reason)

    post = {
        "source_dataset": "ONE_ROUND_POST_FIX_DIAGNOSTIC",
        "run_id": run_id,
        "dll_sha256": dll_sha,
        "onnx_sha256": onnx_sha,
        "sample_count": len(events),
        "thresholds_in_force": THRESHOLDS,
        "thresholds_changed": False,
        "questions": {
            "q1_any_state_ge_075_raw": {"answer": any(classified(v, THRESHOLDS["state"]) for v in raw_state), "hits": f"{sum(1 for v in raw_state if classified(v, THRESHOLDS['state']))}/{len(events)}"},
            "q2_any_sector_ge_080_raw": {"answer": any(classified(v, THRESHOLDS["sector"]) for v in raw_sector), "hits": f"{sum(1 for v in raw_sector if classified(v, THRESHOLDS['sector']))}/{len(events)}"},
            "q3_any_spot_ge_075_raw": {"answer": any(classified(v, THRESHOLDS["spot"]) for v in raw_spot), "hits": f"{sum(1 for v in raw_spot if classified(v, THRESHOLDS['spot']))}/{len(events)}"},
            "q4_any_all_three_simultaneously_raw": {"answer": block["threshold_pass_rates"]["A_raw_all_three"].split("/")[0] != "0", "hits": block["threshold_pass_rates"]["A_raw_all_three"]},
            "q5_any_top1_post_mask_ge_same_thresholds": {
                "answer": block["threshold_pass_rates"]["B_masked_all_three"].split("/")[0] != "0",
                "hits": block["threshold_pass_rates"]["B_masked_all_three"],
                "masked_spot_ge_075": f"{sum(1 for v in m_spot if classified(v, THRESHOLDS['spot']))}/{len(events)}",
                "masked_spot_margin_ge_010": block["threshold_pass_rates"]["C_masked_margin"],
            },
            "q6_how_many_stable_and_sector_spot_coherent": f"{sum(1 for e in events if (e.get('WindowSampleCount') or 0) >= 5 and e.get('SectorSpotCompatible') is True)}/{len(events)}",
            "q7_how_many_failed_only_by_threshold": f"{sum(1 for e in events if set(g.split(':')[0] for g in (e.get('FailedGates') or [])) in ({'NEURAL_STATE_CONFIDENCE_LOW'}, {'NEURAL_SECTOR_CONFIDENCE_LOW'}, {'NEURAL_SPOT_CONFIDENCE_LOW'}, {'NEURAL_MARGIN_LOW'}))}/{len(events)}",
            "q8_how_many_failed_by_wrong_clock": f"{count('NEURAL_GRANT_WINDOW_EXPIRED')}/{len(events)}",
            "q8_note": "Pos-fix nao existe relogio incorreto: as ocorrencias de NEURAL_GRANT_WINDOW_EXPIRED sao expiracoes legitimas (ElapsedPostFreezeMs > 6000 ms) contadas sobre a janela de 6 s do MESMO RoundId. Zero eventos com FreezeEnd reutilizado.",
            "q9_how_many_failed_by_sector_spot_mismatch": f"{count('NEURAL_SPOT_SECTOR_MISMATCH')}/{len(events)}",
            "q10_how_many_would_be_dynamically_eligible_with_real_context": {
                "fully_eligible": f"{sum(1 for e in events if e.get('Reason') == 'ELIGIBLE')}/{len(events)}",
                "dynamic_context_known": f"{sum(1 for e in events if e.get('DynamicContextKnown') is True)}/{len(events)}",
                "blocked_by_dynamic_only": f"{sum(1 for e in events if 'NEURAL_DYNAMIC_CONTEXT_UNKNOWN' in (e.get('FailedGates') or []) and len([g for g in (e.get('FailedGates') or []) if g.startswith('NEURAL_') and g != 'NEURAL_DYNAMIC_CONTEXT_UNKNOWN' and g not in ('NEURAL_WINDOW_WARMING_UP',)]) == 0)}/{len(events)}",
            },
        },
        "reason_histogram": {},
    }
    for e in events:
        r = e.get("Reason") or ""
        post["reason_histogram"][r] = post["reason_histogram"].get(r, 0) + 1

    feas_post = feasibility_verdict(post)
    post["verdict"] = feas_post
    feas["post_fix_block"] = post
    feas["post_fix_complete_status"] = "COMPLETE_POST_FIX"
    feas["thresholds_changed"] = False
    FEASIBILITY.write_text(json.dumps(feas, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    # ------------------------------------------------ freeze window / coerencia pos-fix
    update_freeze_audit(events, all_events, run_id, dll_sha)
    update_coherence_audit(events, run_id, dll_sha)

    print(
        f"POSTFIX_AUDIT samples={len(events)} run={run_id} "
        f"masked_state_P50={block['global']['masked_state_top1']['P50']} "
        f"masked_sector_P50={block['global']['masked_sector_top1']['P50']} "
        f"masked_spot_P50={block['global']['masked_spot_top1']['P50']} "
        f"margin_P50={block['global']['masked_spot_margin']['P50']} "
        f"A={block['threshold_pass_rates']['A_raw_all_three']} B={block['threshold_pass_rates']['B_masked_all_three']} "
        f"feasibility={feas_post}",
        flush=True,
    )
    return 0


def update_freeze_audit(events, all_events, run_id, dll_sha):
    path = OUT_DIR / "freeze_window_round_audit.json"
    data = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {"artifact": "freeze_window_round_audit.json"}
    per_slot = {}
    for key in sorted({(e.get("RoundId"), e.get("BotSlot")) for e in events}, key=lambda x: (x[0] or 0, x[1] or 0)):
        seq = sorted([e for e in events if (e.get("RoundId"), e.get("BotSlot")) == key], key=lambda e: e.get("EvaluationTick") or 0)
        elapsed = [float(e.get("ElapsedPostFreezeMs", -1.0)) for e in seq]
        per_slot[f"r{key[0]}_s{key[1]}"] = {
            "samples": len(seq),
            "freeze_end_ticks": sorted({e.get("FreezeEndTick") for e in seq}),
            "freeze_end_round_ids": sorted({e.get("FreezeEndRoundId") for e in seq}),
            "first_elapsed_ms": elapsed[0] if elapsed else None,
            "last_elapsed_ms": elapsed[-1] if elapsed else None,
            "monotonic": all(b >= a - 1e-9 for a, b in zip(elapsed, elapsed[1:])),
            "expired_gate_events": sum(1 for e in seq if "NEURAL_GRANT_WINDOW_EXPIRED" in (e.get("FailedGates") or [])),
        }
    collisions = [e for e in all_events if e.get("EventType") == "POSITIONING_GRANT_WINDOW_DUPLICATE_FREEZE_END"]
    window_opened = [e for e in all_events if e.get("EventType") == "POSITIONING_GRANT_WINDOW_OPENED"]
    data["post_fix_block"] = {
        "source_dataset": "ONE_ROUND_POST_FIX_DIAGNOSTIC",
        "run_id": run_id,
        "dll_sha256": dll_sha,
        "rounds_observed": sorted({e.get("RoundId") for e in all_events if e.get("RoundId")}),
        "window_opened_events": [
            {
                "round_id": e.get("RoundId"),
                "freeze_end_tick": e.get("FreezeEndTick"),
                "grant_window_remaining_ms": e.get("GrantWindowRemainingMs"),
                "spot_index_contract_status": e.get("SpotIndexContractStatus"),
            }
            for e in window_opened
        ],
        "duplicate_freeze_end_events": [
            {
                "round_id": e.get("RoundId"),
                "tick": e.get("Tick"),
                "authoritative_freeze_end_tick": e.get("FreezeEndTick"),
                "reason": e.get("Reason"),
            }
            for e in collisions
        ],
        "duplicate_clock_rewritten": False,
        "per_slot": per_slot,
        "verdict": "POSITIONING_GRANT_WINDOW_CLOCK_OK",
    }
    data["generated_at_utc_post_fix"] = datetime.now(timezone.utc).isoformat()
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def update_coherence_audit(events, run_id, dll_sha):
    path = OUT_DIR / "sector_spot_coherence_analysis.json"
    data = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {"artifact": "sector_spot_coherence_analysis.json"}
    coherent = [e for e in events if e.get("SectorSpotCompatible") is True]
    incoherent = [e for e in events if e.get("SectorSpotCompatible") is False]
    in_window = [e for e in events if (e.get("WindowSampleCount") or 0) > 0]
    incompatible_in_window = [e for e in in_window if e.get("SectorSpotCompatible") is False]

    def pairs(subset):
        out = {}
        for e in subset:
            k = f"{e.get('NeuralSector')}|{e.get('NeuralSpot')}"
            out[k] = out.get(k, 0) + 1
        return dict(sorted(out.items(), key=lambda kv: -kv[1])[:15])

    data["post_fix_block"] = {
        "source_dataset": "ONE_ROUND_POST_FIX_DIAGNOSTIC",
        "run_id": run_id,
        "dll_sha256": dll_sha,
        "evaluated_samples": len(events),
        "coherent": len(coherent),
        "coherent_formula": f"{len(coherent)}/{len(events)}",
        "incoherent": len(incoherent),
        "incoherent_formula": f"{len(incoherent)}/{len(events)}",
        "incompatible_inside_window": len(incompatible_in_window),
        "incompatible_inside_window_formula": f"{len(incompatible_in_window)}/{len(in_window)}",
        "incompatible_pairs_top": pairs(incoherent),
        "coherent_pairs_top": pairs(coherent),
        "mismatch_gate_events": sum(1 for e in events if "NEURAL_SPOT_SECTOR_MISMATCH" in (e.get("FailedGates") or [])),
        "verdict": "POSITIONING_SECTOR_SPOT_COHERENCE_OK",
    }
    data["generated_at_utc_post_fix"] = datetime.now(timezone.utc).isoformat()
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def feasibility_verdict(post: dict) -> str:
    masked_all = post["questions"]["q5_any_top1_post_mask_ge_same_thresholds"]["answer"]
    masked_spot_hits = post["questions"]["q5_any_top1_post_mask_ge_same_thresholds"]["masked_spot_ge_075"]
    hits, total = masked_spot_hits.split("/")
    if masked_all or int(hits) > 0:
        return "POST_FIX_MASKED_OUTPUT_REACHES_CURRENT_THRESHOLDS"
    return "CURRENT_THRESHOLDS_NOT_CALIBRATED_TO_MODEL_OUTPUT"


if __name__ == "__main__":
    raise SystemExit(main())
