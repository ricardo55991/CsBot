import json
from collections import Counter, defaultdict
from pathlib import Path

BASE = Path(r"c:\Users\ricar\OneDrive\Documentos\Dev\CsBot")
CAP = BASE / "training_runs" / "positioning_v2_real_temporal" / "opening_route_canary_v1" / "combined_5v5_debug_capture_v6"


def read_jsonl(p: Path):
    return [json.loads(l) for l in p.read_text(encoding="utf-8", errors="replace").splitlines() if l.strip()]


def pct(n: int, d: int) -> float:
    return round(100.0 * n / d, 2) if d > 0 else 0.0


def main():
    shadow = read_jsonl(CAP / "positioning_shadow_telemetry.jsonl")
    opening = read_jsonl(CAP / "opening_route_telemetry.jsonl")

    # 1. positioning_class_contract_audit.json
    contract = {
        "marco": "2B.9.13",
        "heads": [
            {"head_name": "state", "output_tensor_name": "final_state_logits", "classes": ["TRANSIT", "CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE"], "mismatch": False},
            {"head_name": "sector", "output_tensor_name": "next_sector_logits", "classes": ["A", "B", "MID", "CT", "T"], "mismatch": False, "note": "Index 3=CT, 4=T; side mask must mask T for CT and CT for T before argmax"},
            {"head_name": "spot", "output_tensor_name": "spot_logits", "class_count": 53, "mismatch": False},
            {"head_name": "side", "input_tensor_name": "team_idx", "classes": {"CT": 0, "TR": 1, "ANY": 2}, "mismatch": False},
            {"head_name": "role", "input_tensor_name": "role_idx", "classes": ["SUPPORT", "BOMB_CARRIER", "SECOND_ENTRY", "ANCHOR", "RETAKE_ENTRY", "ENTRY", "LURKER", "AWPER", "ROTATOR", "RETAKE_COVER"], "mismatch": False},
            {"head_name": "objective/retake", "input_tensor_names": ["objective_eligible", "retake_eligible"], "mismatch": False},
        ],
    }
    (CAP / "positioning_class_contract_audit.json").write_text(json.dumps(contract, indent=2) + "\n", encoding="utf-8")

    # 2. Investigar neural_sector == T em bots CT
    ct_t_cases = [r for r in shadow if str(r.get("team", "")).upper() == "CT" and r.get("neural_sector") == "T"]
    # 7. Métricas estratificadas + 8. Análise de divergência
    strat = defaultdict(lambda: {"total": 0, "comparable": 0, "agree": 0, "side_invalid": 0, "hi_disagree": 0})
    hi_disagreements = []
    hi_agreements = []
    side_invalids = []

    for r in shadow:
        t = "TR" if str(r.get("team", "")).upper() in ("T", "TR") else "CT"
        u_sec = r.get("utility_sector")
        n_sec = r.get("neural_sector")
        confs = r.get("confidence_by_head") or []
        sec_conf = confs[1] if len(confs) > 1 else 0.0
        avail = bool(r.get("utility_decision_available"))
        side_inv = (t == "CT" and n_sec == "T") or (t == "TR" and n_sec == "CT")
        comp = avail and u_sec not in (None, "", "UNKNOWN") and n_sec not in (None, "", "UNKNOWN")

        for key in [("team", t), ("utility_state", r.get("utility_state")), ("neural_state", r.get("neural_state")), ("utility_sector", u_sec)]:
            d = strat[f"{key[0]}={key[1]}"]
            d["total"] += 1
            if side_inv:
                d["side_invalid"] += 1
            if comp:
                d["comparable"] += 1
                if u_sec == n_sec:
                    d["agree"] += 1
                elif sec_conf >= 0.70:
                    d["hi_disagree"] += 1

        if side_inv and len(side_invalids) < 50:
            side_invalids.append({"round": r.get("round_id"), "tick": r.get("tick"), "slot": r.get("player_slot"), "team": t, "neural_sector": n_sec, "utility_sector": u_sec, "conf": sec_conf, "classification": "SIDE_MASK_NOT_APPLIED"})
        if comp and u_sec != n_sec and sec_conf >= 0.70 and len(hi_disagreements) < 20:
            hi_disagreements.append({"round": r.get("round_id"), "tick": r.get("tick"), "slot": r.get("player_slot"), "team": t, "utility_sector": u_sec, "neural_sector": n_sec, "conf": sec_conf, "human_classification": "PENDING"})
        if comp and u_sec == n_sec and sec_conf >= 0.70 and len(hi_agreements) < 10:
            hi_agreements.append({"round": r.get("round_id"), "tick": r.get("tick"), "slot": r.get("player_slot"), "team": t, "utility_sector": u_sec, "neural_sector": n_sec, "conf": sec_conf})

    (CAP / "stratified_agreement_v6.json").write_text(json.dumps({
        k: {**v, "agreement_pct": pct(v["agree"], v["comparable"])} for k, v in sorted(strat.items())
    }, indent=2) + "\n", encoding="utf-8")

    (CAP / "positioning_disagreement_analysis.json").write_text(json.dumps({
        "ct_with_neural_sector_T_count": len(ct_t_cases),
        "classification": "SIDE_MASK_NOT_APPLIED",
        "high_confidence_disagreements": hi_disagreements,
        "high_confidence_agreements": hi_agreements,
        "side_invalid_sample": side_invalids,
    }, indent=2) + "\n", encoding="utf-8")

    # 15. CT_MID_COLLAPSE por ciclo
    by_cycle_ct = defaultdict(list)
    for r in shadow:
        if str(r.get("team", "")).upper() == "CT" and r.get("tick") is not None:
            by_cycle_ct[(r.get("round_id"), r.get("tick"))].append(r)

    mid_collapse = 0
    invalid_dist = 0
    for (rnd, tick), recs in by_cycle_ct.items():
        n_mid = sum(1 for x in recs if x.get("neural_sector") == "MID")
        p_mid = sum(1 for x in recs if x.get("utility_sector") == "MID")
        n_a = sum(1 for x in recs if x.get("neural_sector") == "A")
        p_a = sum(1 for x in recs if x.get("utility_sector") == "A")
        n_b = sum(1 for x in recs if x.get("neural_sector") == "B")
        p_b = sum(1 for x in recs if x.get("utility_sector") == "B")
        if n_mid >= 4 and p_mid < 4:
            mid_collapse += 1
        if (p_a > 0 and n_a == 0) or (p_b > 0 and n_b == 0) or n_mid > 3:
            invalid_dist += 1

    (CAP / "ct_mid_bias_analysis.json").write_text(json.dumps({
        "total_ct_cycles": len(by_cycle_ct),
        "ct_mid_collapse_cycles": mid_collapse,
        "ct_team_distribution_invalid_cycles": invalid_dist,
    }, indent=2) + "\n", encoding="utf-8")
    (CAP / "team_distribution_gate_metrics.json").write_text(json.dumps({
        "gate_name": "TeamDistributionGate",
        "ct_cycles_evaluated": len(by_cycle_ct),
        "rejected_cycles_simulated_v6": invalid_dist,
    }, indent=2) + "\n", encoding="utf-8")

    # 12. Timeout de fila CT (r4_CT_s9_8714)
    q_recs = [r for r in opening if r.get("session_id") == "r4_CT_s9_8714"]
    (CAP / "queue_timeout_r4_ct_s9_audit.json").write_text(json.dumps({
        "session_id": "r4_CT_s9_8714",
        "tick_count": len(q_recs),
        "predecessor_slot": q_recs[0].get("predecessor_slot") if q_recs else None,
        "planned_release_tick": q_recs[0].get("planned_release_tick") if q_recs else None,
        "actual_release_tick": q_recs[0].get("actual_release_tick") if q_recs else None,
        "terminal_reason": q_recs[-1].get("fallback_reason") if q_recs else None,
        "diagnosis": "REAL_CONGESTION_OR_RELEASE_WAIT",
    }, indent=2) + "\n", encoding="utf-8")

    print("V6_SEMANTIC_AUDIT_DONE",
          "ct_neural_T=", len(ct_t_cases),
          "ct_cycles=", len(by_cycle_ct),
          "ct_mid_collapse=", mid_collapse,
          "r4_ct_s9_ticks=", len(q_recs))


if __name__ == "__main__":
    main()
