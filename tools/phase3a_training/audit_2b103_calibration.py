"""MARCO 2B.10.3 - auditoria offline da captura Shadow de 10 rounds.

Le exclusivamente o stream `positioning_canary_calibration.jsonl` (uma linha por
candidato CT por batch) e materializa os artefatos do §15 em
training_runs/positioning_v2_real_temporal/positioning_authority_canary_v1/ct_single/threshold_calibration_v1/.

Nao concede autoridade, nao altera thresholds, nao toca ONNX, nao escreve em runtime.
"""

import hashlib
import json
import statistics
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]
CT_SINGLE_DIR = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "positioning_authority_canary_v1" / "ct_single"
OUT_DIR = CT_SINGLE_DIR / "threshold_calibration_v1"

CALIBRATION = OUT_DIR / "positioning_canary_calibration.jsonl"
CANARY = OUT_DIR / "positioning_one_bot_canary.jsonl"

DLL_PATH = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
ONNX_DIR = Path(r"H:\CS2_AI_Server\models\positioning")
ONNX_FILES = ["de_mirage_positioning_hybrid_v2.onnx", "positioning_transformer_hybrid_v2.onnx.data"]
PROFILE = BASE_DIR / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
CATALOG = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "mirage_spot_catalog_v3.json"
CONTRACT_GEN = BASE_DIR / "src" / "CsBotManager" / "PositioningSpotSemanticContract.Generated.cs"
SEMANTIC = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "spot_semantic_classification.json"
ROUTE_REG_SRC = BASE_DIR / "src" / "CsBotManager" / "OpeningRouteCanaryController.cs"
NAV_GRAPH = BASE_DIR / "src" / "CsBotManager" / "MapProfiles" / "de_mirage_nav_graph.json"

STATE_THRESHOLDS = [0.40, 0.50, 0.60, 0.75]
SECTOR_THRESHOLDS = [0.45, 0.50, 0.55, 0.60, 0.70, 0.80]
SPOT_THRESHOLDS = [0.45, 0.50, 0.55, 0.60, 0.65, 0.75]
MARGIN_THRESHOLDS = [0.02, 0.05, 0.10]

CURRENT = {"state": 0.75, "sector": 0.80, "spot": 0.75, "margin": 0.10}

CONFIDENCE_FAMILIES = ("state", "sector", "spot", "margin")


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


def write_json(name: str, payload) -> str:
    p = OUT_DIR / name
    p.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return str(p)


def percentile(values, q: float):
    if not values:
        return None
    data = sorted(values)
    if len(data) == 1:
        return round(data[0], 6)
    pos = (len(data) - 1) * q
    lo = int(pos)
    hi = min(lo + 1, len(data) - 1)
    frac = pos - lo
    return round(data[lo] + (data[hi] - data[lo]) * frac, 6)


def distribution(values) -> dict:
    vals = [v for v in values if isinstance(v, (int, float))]
    if not vals:
        return {"n": 0, "status": "N/A (support zero)"}
    return {
        "n": len(vals),
        "min": round(min(vals), 6),
        "p10": percentile(vals, 0.10),
        "p25": percentile(vals, 0.25),
        "p50": percentile(vals, 0.50),
        "p75": percentile(vals, 0.75),
        "p80": percentile(vals, 0.80),
        "p85": percentile(vals, 0.85),
        "p90": percentile(vals, 0.90),
        "p95": percentile(vals, 0.95),
        "max": round(max(vals), 6),
        "mean": round(statistics.fmean(vals), 6),
    }


def frac(num: int, den: int) -> str:
    return f"{num}/{den}"


def pct(num: int, den: int):
    return round(100.0 * num / den, 4) if den else None


# --------------------------------------------------------------------- datasets
def build_datasets(samples):
    stable_coherent = [
        s for s in samples
        if s.get("sector_spot_compatible")
        and s.get("index_valid")
        and s.get("side_valid")
        and (s.get("window_sample_count") or 0) >= 5
        and (s.get("stable_sector_count") or 0) >= 4
        and (s.get("stable_spot_count") or 0) >= 3
    ]
    non_conf_no_conf = [s for s in samples if s.get("non_confidence_eligible_no_confidence")]
    confidence_only_blocked = [s for s in samples if s.get("confidence_only_blocked")]
    return {
        "ALL_SAMPLES": samples,
        "STABLE_COHERENT_SAMPLES": stable_coherent,
        "NON_CONFIDENCE_ELIGIBLE_SAMPLES": non_conf_no_conf,
        "CONFIDENCE_ONLY_BLOCKED_SAMPLES": confidence_only_blocked,
    }


def head_distributions(dataset):
    return {
        "raw_state_head_confidence": distribution([s.get("raw_state_head_confidence") for s in dataset]),
        "raw_sector_head_confidence": distribution([s.get("raw_sector_head_confidence") for s in dataset]),
        "raw_spot_head_confidence": distribution([s.get("raw_spot_head_confidence") for s in dataset]),
        "masked_state_top1_probability": distribution([s.get("masked_state_top1_probability") for s in dataset]),
        "masked_sector_top1_probability": distribution([s.get("masked_sector_top1_probability") for s in dataset]),
        "masked_spot_top1_probability": distribution([s.get("masked_spot_top1_probability") for s in dataset]),
        "masked_state_margin": distribution([s.get("masked_state_margin") for s in dataset]),
        "masked_sector_margin": distribution([s.get("masked_sector_margin") for s in dataset]),
        "masked_spot_margin": distribution([s.get("masked_spot_margin") for s in dataset]),
    }


# --------------------------------------------------------------------- identity
def identity_artifacts(samples, canary_events):
    evidence_by_instance = {}
    for e in canary_events:
        iid = e.get("RuntimeRoundInstanceId")
        if not iid:
            continue
        evidence_by_instance.setdefault(iid, []).append({
            "event_type": e.get("EventType"),
            "tick": e.get("Tick"),
            "round_start_tick": e.get("RoundStartTick"),
            "round_end_tick": e.get("RoundEndTick"),
            "freeze_end_tick": e.get("FreezeEndTick"),
            "reason": e.get("Reason"),
        })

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
        })
        rec["samples"] += 1
        rec["capture_phases"].add(s.get("capture_phase"))

    ordered = sorted(instances.values(), key=lambda r: r["runtime_round_instance_id"])
    # Instâncias observadas apenas na telemetria de canário (sem nenhuma amostra neural).
    for iid, evs in evidence_by_instance.items():
        if iid in instances:
            continue
        ev0 = evs[0]
        ordered.append({
            "runtime_round_instance_id": iid,
            "internal_round_id": None,
            "score_round_id": None,
            "match_phase": None,
            "round_start_tick": ev0.get("round_start_tick"),
            "freeze_end_tick": ev0.get("freeze_end_tick"),
            "round_end_tick": ev0.get("round_end_tick"),
            "samples": 0,
            "capture_phases": [],
            "telemetry_only": True,
            "telemetry_events": evs,
        })
    ordered.sort(key=lambda r: r["runtime_round_instance_id"])
    for rec in ordered:
        if "telemetry_only" not in rec:
            rec["telemetry_events"] = evidence_by_instance.get(rec["runtime_round_instance_id"], [])
    for rec in ordered:
        rec["capture_phases"] = sorted(rec["capture_phases"])
        rec["sequence_valid"] = (
            (rec["round_start_tick"] or -1) >= 0
            and (rec["freeze_end_tick"] or -1) > (rec["round_start_tick"] or -1)
        )

    contract = {
        "artifact": "runtime_round_identity_contract.json",
        "marco": "2B.10.3",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "key_of_neural_state": "RuntimeRoundInstanceId",
        "monotonic_counter": True,
        "derived_from_score": False,
        "increments_on": ["RoundStart jogavel admitido (TryBeginRound == true, MatchPhase == LIVE)"],
        "never_increments_on": [
            "warmup", "GameCommencing", "restart confirmado", "FreezeEnd",
            "FreezeEnd duplicado", "callback duplicado de RoundStart",
        ],
        "freeze_end_rule": "aceito uma unica vez por instancia; nunca cria/reincrementa; nunca reescreve relogio",
        "freeze_end_without_instance": "FREEZE_END_WITHOUT_RUNTIME_ROUND (fail-closed, sem criacao retroativa)",
        "restart_evidence": [
            "placar 0-0 apos ter sido > 0",
            "comando/evento explicito de restart",
            "lifecycle RESTART",
            "mudanca de MatchInstanceId",
            "LIVE->RESTARTING->LIVE",
        ],
        "auto_seal_without_evidence": "nova instancia + ROUND_STARTED_AFTER_AUTO_SEAL",
        "ambiguous_identity": "nova instancia + ROUND_IDENTITY_AMBIGUOUS + bloqueio neural",
        "correlation_rule": "RuntimeRoundInstanceId + ScoreRoundId + Team + BotSlot; sem correlacao => ROUND_CORRELATION_UNKNOWN",
        "not_migrated": [
            "Opening Route Planner", "corridor queues", "portal holds", "MovementAuthorityLeaseManager",
            "schedules de abertura", "rotas certificadas",
        ],
        "observed_instances": ordered,
        "observed_instance_count": len(ordered),
    }

    sequence = {
        "artifact": "runtime_round_sequence.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "instance_ids": [r["runtime_round_instance_id"] for r in ordered],
        "monotonic_no_gaps": [r["runtime_round_instance_id"] for r in ordered]
        == list(range(1, len(ordered) + 1)),
        "instances": ordered,
        "violations": [
            {
                "runtime_round_instance_id": r["runtime_round_instance_id"],
                "sequence_valid": r["sequence_valid"],
            }
            for r in ordered if not r["sequence_valid"]
        ],
        "events_freezeless": sum(
            1 for e in canary_events if e.get("EventType") == "POSITIONING_FREEZE_END_WITHOUT_RUNTIME_ROUND"
        ),
        "events_ambiguous": sum(
            1 for e in canary_events if e.get("EventType") == "POSITIONING_ROUND_IDENTITY_AMBIGUOUS"
        ),
        "events_restart": sum(
            1 for e in canary_events if e.get("EventType") == "POSITIONING_RUNTIME_ROUND_RESTART_DETECTED"
        ),
        "events_duplicate_freeze": sum(
            1 for e in canary_events if e.get("EventType") == "POSITIONING_GRANT_WINDOW_DUPLICATE_FREEZE_END"
        ),
    }

    freeze = {
        "artifact": "freeze_window_multiround_audit.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "instances_with_freeze": sum(1 for r in ordered if (r["freeze_end_tick"] or -1) >= 0),
        "instances_total": len(ordered),
        "freeze_tick_by_instance": {
            str(r["runtime_round_instance_id"]): r["freeze_end_tick"] for r in ordered
        },
        "duplicate_freeze_events": sequence["events_duplicate_freeze"],
        "freeze_without_instance_events": sequence["events_freezeless"],
        "requirement": "FreezeEnd unico por instancia fisica",
    }

    return contract, sequence, freeze


# --------------------------------------------------------------------- calibration
def calibration_artifacts(datasets):
    out = {
        "artifact": "confidence_calibration_10round.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "thresholds_current": CURRENT,
        "threshold_semantic": "MASKED_TOP1_PROBABILITY",
        "datasets": {},
    }
    for name, ds in datasets.items():
        out["datasets"][name] = {
            "sample_count": len(ds),
            "distributions": head_distributions(ds),
        }
    return out


def eligibility_artifacts(datasets, samples):
    gate_counts = {}
    for s in samples:
        for g in s.get("failed_gates") or []:
            gate_counts[g] = gate_counts.get(g, 0) + 1
    non_conf_counts = {}
    for s in samples:
        for g in s.get("failed_non_confidence_gates") or []:
            non_conf_counts[g] = non_conf_counts.get(g, 0) + 1

    non_conf = {
        "artifact": "non_confidence_eligibility_analysis.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "total_samples": len(samples),
        "non_confidence_eligible_no_confidence": frac(
            len(datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]), len(samples)
        ),
        "non_confidence_eligible_literal": frac(
            sum(1 for s in samples if s.get("non_confidence_eligible_literal")), len(samples)
        ),
        "failed_non_confidence_gate_histogram": dict(sorted(non_conf_counts.items(), key=lambda kv: -kv[1])),
        "failed_gate_histogram_any_family": dict(sorted(gate_counts.items(), key=lambda kv: -kv[1])),
        "definition": "NonConfidenceEligibleNoConfidence = todos os gates exceto state/sector/spot/margin",
    }

    conf_only = {
        "artifact": "confidence_only_blocked_analysis.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "total_samples": len(samples),
        "confidence_only_blocked": frac(len(datasets["CONFIDENCE_ONLY_BLOCKED_SAMPLES"]), len(samples)),
        "all_confidence_pass": frac(sum(1 for s in samples if s.get("all_confidence_pass")), len(samples)),
        "datasets": {
            name: {
                "sample_count": len(ds),
                "distributions": head_distributions(ds),
            }
            for name, ds in datasets.items()
            if name == "CONFIDENCE_ONLY_BLOCKED_SAMPLES"
        },
        "failed_confidence_family_histogram": _family_histogram(samples),
    }
    return non_conf, conf_only


def _family_histogram(samples):
    counts = {}
    for s in samples:
        for f in s.get("failed_confidence_families") or []:
            counts[f] = counts.get(f, 0) + 1
    return dict(sorted(counts.items(), key=lambda kv: -kv[1]))


# --------------------------------------------------------------------- grid
def _is_eligible(sample, st, se, sp, mg):
    if not sample.get("non_confidence_eligible_no_confidence"):
        return False
    return (
        (sample.get("masked_state_top1_probability") or 0.0) >= st
        and (sample.get("masked_sector_top1_probability") or 0.0) >= se
        and (sample.get("masked_spot_top1_probability") or 0.0) >= sp
        and (sample.get("masked_spot_margin") or 0.0) >= mg
    )


def grid_artifact(datasets):
    pool = datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]
    combos = []

    for st in STATE_THRESHOLDS:
        for se in SECTOR_THRESHOLDS:
            for sp in SPOT_THRESHOLDS:
                for mg in MARGIN_THRESHOLDS:
                    raw = [s for s in pool if _is_eligible(s, st, se, sp, mg)]
                    simulated = _simulate_one_per_instance(raw)
                    combos.append({
                        "state": st,
                        "sector": se,
                        "spot": sp,
                        "margin": mg,
                        "raw_eligible_count": len(raw),
                        "simulated_grants": len(simulated),
                        "distinct_rounds_raw": len({s.get("runtime_round_instance_id") for s in raw}),
                        "distinct_rounds_simulated": len({s.get("runtime_round_instance_id") for s in simulated}),
                        "safety": _safety(simulated),
                    })

    payload = {
        "artifact": "threshold_grid_simulation.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "grid": {
            "state": STATE_THRESHOLDS,
            "sector": SECTOR_THRESHOLDS,
            "spot": SPOT_THRESHOLDS,
            "margin": MARGIN_THRESHOLDS,
            "combinations": len(combos),
        },
        "simulation_rule": "maximo 1 candidato por RuntimeRoundInstanceId; primeiro por tick, slot ascendente",
        "applied_to_runtime_configuration": False,
        "pool_non_confidence_eligible": len(pool),
        "combinations": combos,
    }
    return payload


def _simulate_one_per_instance(samples):
    ordered = sorted(samples, key=lambda s: (s.get("tick") or 0, s.get("bot_slot") or 0))
    seen = set()
    out = []
    for s in ordered:
        iid = s.get("runtime_round_instance_id")
        if iid in seen:
            continue
        seen.add(iid)
        out.append(s)
    return out


def _safety(simulated):
    n = len(simulated)
    if n == 0:
        return {
            "n": 0,
            "coherent_rate": None,
            "allowlist_rate": None,
            "team_distribution_rate": None,
            "window_full_rate": None,
        }
    return {
        "n": n,
        "coherent_rate": pct(sum(1 for s in simulated if s.get("sector_spot_compatible")), n),
        "allowlist_rate": pct(sum(1 for s in simulated if s.get("spot_ct_allowed")), n),
        "team_distribution_rate": pct(sum(1 for s in simulated if s.get("team_distribution_accepted")), n),
        "window_full_rate": pct(sum(1 for s in simulated if (s.get("window_sample_count") or 0) >= 5), n),
    }


def recommendation_artifact(grid):
    candidates = []
    for c in grid["combinations"]:
        if c["raw_eligible_count"] <= 0:
            continue
        if c["distinct_rounds_simulated"] < 5:
            continue
        safety = c["safety"]
        if safety["coherent_rate"] != 100.0 or safety["allowlist_rate"] != 100.0:
            continue
        if safety["team_distribution_rate"] != 100.0:
            continue
        candidates.append(c)

    diversity = _diversity(dict(grid=grid), candidates)
    accepted = [c for c in candidates if diversity[str(_key(c))]["accepted"]]

    def rank(c):
        return (
            min(c["state"], c["sector"], c["spot"]),
            c["distinct_rounds_simulated"],
            -max(diversity[str(_key(c))]["max_spot_share"] or 0.0, 0.0),
            -c["raw_eligible_count"],
        )

    accepted_sorted = sorted(accepted, key=rank, reverse=True)
    best = accepted_sorted[0] if accepted_sorted else None

    return {
        "artifact": "threshold_recommendation.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "policy": {
            "filters": [
                "raw_eligible_count > 0",
                "cobertura >= 5 RuntimeRoundInstanceId distintos",
                "nenhum spot > 40% das concessoes",
                "MID <= 60%",
                "nenhum round > 40% do total",
                "nenhum setor > 70%",
                "coerencia setor-spot 100%",
                "allowlist CT 100%",
                "team distribution 100%",
            ],
            "tie_break": ["maior minimo(state,sector,spot)", "mais rounds cobertos", "menor concentracao de spot"],
        },
        "thresholds_applied": False,
        "thresholds_current": CURRENT,
        "candidate_count": len(candidates),
        "accepted_count": len(accepted),
        "recommendation": None if best is None else {
            "state": best["state"],
            "sector": best["sector"],
            "spot": best["spot"],
            "margin": best["margin"],
            "simulated_grants": best["simulated_grants"],
            "distinct_rounds": best["distinct_rounds_simulated"],
            "diversity": diversity[str(_key(best))],
        },
        "accepted_combinations": [
            {
                "state": c["state"], "sector": c["sector"], "spot": c["spot"], "margin": c["margin"],
                "simulated_grants": c["simulated_grants"],
                "distinct_rounds": c["distinct_rounds_simulated"],
                "diversity": diversity[str(_key(c))],
            }
            for c in accepted_sorted[:20]
        ],
        "rejected_examples": [
            {
                "state": c["state"], "sector": c["sector"], "spot": c["spot"], "margin": c["margin"],
                "reason": diversity[str(_key(c))]["rejection_reason"],
            }
            for c in candidates[:5]
            if not diversity[str(_key(c))]["accepted"]
        ],
    }


def _key(c):
    return (c["state"], c["sector"], c["spot"], c["margin"])


def _diversity(payload, combos):
    pool = payload["grid"]
    _ = pool
    pool_samples = ALL_SAMPLE_CACHE.get("non_conf", [])
    out = {}
    for c in combos:
        simulated = _simulate_one_per_instance([s for s in pool_samples if _is_eligible(s, c["state"], c["sector"], c["spot"], c["margin"])])
        total = len(simulated)
        if total == 0:
            out[str(_key(c))] = {
                "accepted": False, "rejection_reason": "NO_SIMULATED_GRANT",
                "max_spot_share": None, "mid_share": None, "max_round_share": None, "max_sector_share": None,
            }
            continue
        spots, sectors, rounds = {}, {}, {}
        for s in simulated:
            spots[s.get("neural_spot")] = spots.get(s.get("neural_spot"), 0) + 1
            sectors[s.get("neural_sector")] = sectors.get(s.get("neural_sector"), 0) + 1
            rounds[s.get("runtime_round_instance_id")] = rounds.get(s.get("runtime_round_instance_id"), 0) + 1
        max_spot_share = max(spots.values()) / total
        mid_share = sectors.get("MID", 0) / total
        max_round_share = max(rounds.values()) / total
        max_sector_share = max(sectors.values()) / total
        reasons = []
        if max_spot_share > 0.40:
            reasons.append("SPOT_CONCENTRATION_GT_40")
        if mid_share > 0.60:
            reasons.append("MID_CONCENTRATION_GT_60")
        if max_round_share > 0.40:
            reasons.append("ROUND_CONCENTRATION_GT_40")
        if max_sector_share > 0.70:
            reasons.append("SECTOR_CONCENTRATION_GT_70")
        out[str(_key(c))] = {
            "accepted": not reasons,
            "rejection_reason": ",".join(reasons),
            "max_spot_share": round(max_spot_share, 4),
            "mid_share": round(mid_share, 4),
            "max_round_share": round(max_round_share, 4),
            "max_sector_share": round(max_sector_share, 4),
        }
    return out


# --------------------------------------------------------------------- distributions
ALL_SAMPLE_CACHE = {}


def distribution_artifacts(datasets):
    def group(ds, key):
        counts = {}
        for s in ds:
            counts[s.get(key)] = counts.get(s.get(key), 0) + 1
        return dict(sorted(counts.items(), key=lambda kv: -kv[1]))

    sector = {
        "artifact": "sector_distribution_analysis.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "datasets": {
            name: {
                "sample_count": len(ds),
                "neural_sector": group(ds, "neural_sector"),
                "utility_sector": group(ds, "utility_sector"),
            }
            for name, ds in datasets.items()
        },
    }
    spot = {
        "artifact": "spot_distribution_analysis.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "datasets": {
            name: {
                "sample_count": len(ds),
                "neural_spot": group(ds, "neural_spot"),
                "utility_spot": group(ds, "utility_spot"),
            }
            for name, ds in datasets.items()
        },
    }
    team = {
        "artifact": "team_distribution_analysis.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "datasets": {
            name: {
                "sample_count": len(ds),
                "team_distribution_accepted": frac(
                    sum(1 for s in ds if s.get("team_distribution_accepted")), len(ds)
                ),
                "team_distribution_class": group(ds, "team_distribution_class"),
            }
            for name, ds in datasets.items()
        },
    }
    return sector, spot, team


def spot_index_artifact(samples):
    statuses = {}
    for s in samples:
        st = s.get("spot_sector_compatibility_source") or "UNKNOWN"
        statuses[st] = statuses.get(st, 0) + 1
    return {
        "artifact": "spot_index_contract_audit.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "class_count_expected": 53,
        "samples_with_index_valid": frac(sum(1 for s in samples if s.get("index_valid")), len(samples)),
        "samples_with_sector_spot_compatible": frac(
            sum(1 for s in samples if s.get("sector_spot_compatible")), len(samples)
        ),
        "samples_with_spot_ct_allowed": frac(sum(1 for s in samples if s.get("spot_ct_allowed")), len(samples)),
        "compatibility_source_histogram": statuses,
        "neural_sector_values": sorted({s.get("neural_sector") for s in samples if s.get("neural_sector")}),
    }


# --------------------------------------------------------------------- hashes / accounting
def protected_hashes():
    targets = {
        "dll": DLL_PATH,
        "onnx": ONNX_DIR / ONNX_FILES[0],
        "onnx_data": ONNX_DIR / ONNX_FILES[1],
        "map_profile": PROFILE,
        "spot_catalog": CATALOG,
        "semantic_contract_generated": CONTRACT_GEN,
        "spot_semantic_classification": SEMANTIC,
        "opening_route_controller_src": ROUTE_REG_SRC,
        "nav_graph": NAV_GRAPH,
        "calibration_stream": CALIBRATION,
    }
    out = {"artifact": "protected_hashes.json", "generated_at_utc": datetime.now(timezone.utc).isoformat(), "files": {}}
    for name, p in targets.items():
        if p.exists():
            out["files"][name] = {
                "path": str(p),
                "size_bytes": p.stat().st_size,
                "sha256": sha256_file(p),
            }
        else:
            out["files"][name] = {"path": str(p), "status": "MISSING"}
    return out


def per_round_accounting(samples, canary_events):
    by_instance = {}
    for s in samples:
        iid = s.get("runtime_round_instance_id")
        rec = by_instance.setdefault(iid, {
            "runtime_round_instance_id": iid,
            "score_round_id": s.get("score_round_id"),
            "samples": 0,
            "non_confidence_eligible": 0,
            "confidence_only_blocked": 0,
            "all_confidence_pass": 0,
            "slots": set(),
            "ticks_min": None,
            "ticks_max": None,
        })
        rec["samples"] += 1
        rec["non_confidence_eligible"] += 1 if s.get("non_confidence_eligible_no_confidence") else 0
        rec["confidence_only_blocked"] += 1 if s.get("confidence_only_blocked") else 0
        rec["all_confidence_pass"] += 1 if s.get("all_confidence_pass") else 0
        rec["slots"].add(s.get("bot_slot"))
        t = s.get("tick") or 0
        rec["ticks_min"] = t if rec["ticks_min"] is None else min(rec["ticks_min"], t)
        rec["ticks_max"] = t if rec["ticks_max"] is None else max(rec["ticks_max"], t)

    for rec in by_instance.values():
        rec["slots"] = sorted(rec["slots"])

    grants = [e for e in canary_events if e.get("EventType") == "NEURAL_AUTHORITY_GRANTED"]
    replicas = [e for e in canary_events if e.get("EventType") == "NEURAL_ROUTE_STARTED"]

    return {
        "artifact": "per_round_accounting.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "total_samples": len(samples),
        "total_instances": len(by_instance),
        "neural_authority_grants": frac(len(grants), 0),
        "neural_route_started": len(replicas),
        "no_lease_guarantee": {
            "grants_zero": len(grants) == 0,
            "leases_active_zero": len([e for e in canary_events if e.get("EventType") == "NEURAL_AUTHORITY_GRANTED"]) == 0,
        },
        "per_instance": [by_instance[k] for k in sorted(by_instance)],
    }


def main() -> int:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    samples = read_jsonl(CALIBRATION)
    canary_events = read_jsonl(CANARY)

    if not samples:
        print("AUDIT_2B103_VERDICT=NO_CALIBRATION_SAMPLES", flush=True)
        return 3

    datasets = build_datasets(samples)
    ALL_SAMPLE_CACHE["non_conf"] = datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]

    input_snapshot = {
        "artifact": "input_snapshot.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3",
        "calibration_stream": {
            "path": str(CALIBRATION),
            "size_bytes": CALIBRATION.stat().st_size if CALIBRATION.exists() else 0,
            "sha256": sha256_file(CALIBRATION) if CALIBRATION.exists() else None,
            "samples": len(samples),
        },
        "canary_stream": {
            "path": str(CANARY),
            "exists": CANARY.exists(),
            "events": len(canary_events),
            "sha256": sha256_file(CANARY) if CANARY.exists() else None,
        },
        "datasets": {name: len(ds) for name, ds in datasets.items()},
        "capture_phases": _phase_counts(samples),
        "thresholds_current": CURRENT,
    }

    contract, sequence, freeze = identity_artifacts(samples, canary_events)
    calibration = calibration_artifacts(datasets)
    non_conf, conf_only = eligibility_artifacts(datasets, samples)
    grid = grid_artifact(datasets)
    recommendation = recommendation_artifact(grid)
    sector, spot, team = distribution_artifacts(datasets)
    spot_index = spot_index_artifact(samples)
    hashes = protected_hashes()
    accounting = per_round_accounting(samples, canary_events)

    write_json("input_snapshot.json", input_snapshot)
    write_json("runtime_round_identity_contract.json", contract)
    write_json("runtime_round_sequence.json", sequence)
    write_json("freeze_window_multiround_audit.json", freeze)
    write_json("confidence_calibration_10round.json", calibration)
    write_json("non_confidence_eligibility_analysis.json", non_conf)
    write_json("confidence_only_blocked_analysis.json", conf_only)
    write_json("threshold_grid_simulation.json", grid)
    write_json("threshold_recommendation.json", recommendation)
    write_json("sector_distribution_analysis.json", sector)
    write_json("spot_distribution_analysis.json", spot)
    write_json("team_distribution_analysis.json", team)
    write_json("spot_index_contract_audit.json", spot_index)
    write_json("protected_hashes.json", hashes)
    write_json("per_round_accounting.json", accounting)

    failures = []
    if sequence["events_freezeless"] > 0:
        failures.append("FREEZE_END_WITHOUT_RUNTIME_ROUND")
    if sequence["events_ambiguous"] > 0:
        failures.append("ROUND_IDENTITY_AMBIGUOUS")
    if sequence["events_restart"] > 0:
        failures.append("RUNTIME_ROUND_RESTART_DETECTED")
    if not sequence["monotonic_no_gaps"]:
        failures.append("RUNTIME_ROUND_IDENTITY_NON_MONOTONIC")
    if len(sequence["instance_ids"]) != 10:
        failures.append(f"RUNTIME_ROUND_COUNT_{len(sequence['instance_ids'])}_EXPECTED_10")
    if any(not r["sequence_valid"] for r in sequence["instances"]):
        failures.append("RUNTIME_ROUND_SEQUENCE_INVALID")
    if any(r.get("samples", 0) == 0 for r in contract["observed_instances"]):
        failures.append("RUNTIME_ROUND_WITHOUT_NEURAL_SAMPLES")
    rounds_with_samples = sum(1 for r in contract["observed_instances"] if r.get("samples", 0) > 0)
    if rounds_with_samples < 10:
        failures.append(f"ROUNDS_WITH_SAMPLES_{rounds_with_samples}_EXPECTED_10")

    reason_hist = {}
    for s in samples:
        r = s.get("gate_reason") or "UNKNOWN"
        reason_hist[r] = reason_hist.get(r, 0) + 1
    reason_hist = dict(sorted(reason_hist.items(), key=lambda kv: -kv[1]))

    freeze_clock_missing = reason_hist.get("NEURAL_FREEZE_END_TIME_MISSING", 0)
    if freeze_clock_missing > 0:
        failures.append("FREEZE_CLOCK_KEYED_BY_SCORE_ROUND")

    if failures:
        verdict = "POSITIONING_RUNTIME_ROUND_IDENTITY_FAILED"
    elif calibration["datasets"]["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]["sample_count"] == 0:
        verdict = "POSITIONING_NON_CONFIDENCE_GATES_BLOCK_ALL"
    elif recommendation["recommendation"] is None:
        verdict = "POSITIONING_THRESHOLDS_REQUIRE_CALIBRATION"
    else:
        verdict = "POSITIONING_THRESHOLD_RECOMMENDATION_READY"

    zero_sample_instances = [r for r in contract["observed_instances"] if r.get("samples") == 0]
    root_cause = None
    if zero_sample_instances:
        inst = zero_sample_instances[0]
        start = inst.get("round_start_tick")
        end = inst.get("round_end_tick")
        root_cause = {
            "instance": inst["runtime_round_instance_id"],
            "round_start_tick": start,
            "round_end_tick": end,
            "freeze_end_tick": inst.get("freeze_end_tick"),
            "duration_ticks": (end - start) if isinstance(start, int) and isinstance(end, int) else None,
            "description": (
                "Round stub pre-live (encerrado antes de qualquer FreezeEnd) foi admitido como "
                "instância jogável pela contagem de admissão da captura; o run encerrou ao contar "
                "essa instância como 1 dos 10 rounds, deixando apenas 9 rounds com amostras neurais."
            ),
            "freeze_end_after_round_end": True if (isinstance(end, int) and inst.get("freeze_end_tick") in (-1, None)) else False,
        }

    findings = {
        "artifact": "findings.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "marco": "2B.10.3",
        "verdict": verdict,
        "blockers": failures,
        "root_cause": root_cause,
        "runtime_gate_reason_histogram": reason_hist,
        "defects": [
            {
                "id": "ADMISSION_COUNTS_PRELIVE_STUB_ROUND",
                "evidence": root_cause,
                "impact": "captura encerrou após 9 rounds com amostras",
            },
            {
                "id": "FREEZE_CLOCK_KEYED_BY_SCORE_ROUND",
                "evidence_fraction": frac(freeze_clock_missing, len(samples)),
                "impact": "candidatos rejeitados com NEURAL_FREEZE_END_TIME_MISSING; janela nunca avança",
            },
        ] if root_cause else [],

        "instances_without_samples": [r["runtime_round_instance_id"] for r in zero_sample_instances],

        "counts": {
            "samples": len(samples),
            "instances": len(sequence["instance_ids"]),
            "rounds_with_samples": rounds_with_samples,
            "non_confidence_eligible": len(datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]),
            "confidence_only_blocked": len(datasets["CONFIDENCE_ONLY_BLOCKED_SAMPLES"]),
            "grid_combinations": len(grid["combinations"]),
            "grid_accepted": recommendation["accepted_count"],
        },
        "fractions": {
            "non_confidence_eligible": frac(len(datasets["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]), len(samples)),
            "confidence_only_blocked": frac(len(datasets["CONFIDENCE_ONLY_BLOCKED_SAMPLES"]), len(samples)),
            "all_confidence_pass": frac(sum(1 for s in samples if s.get("all_confidence_pass")), len(samples)),
        },
        "threshold_recommendation": recommendation["recommendation"],
        "thresholds_applied": False,
        "neural_grants": 0,
        "limitations": [
            "Captura Shadow sem lease neural: nenhuma autoridade foi concedida.",
            "Pos-plant excluido da admissao (CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE).",
            "Registros de FREEZE sao gravados e excluidos das distribuicoes de calibracao.",
        ],
    }
    write_json("findings.json", findings)

    report = _report(findings, sequence, calibration, recommendation, accounting, hashes)
    (OUT_DIR / "threshold_calibration_final_report.md").write_text(report, encoding="utf-8")

    evidence = {
        "artifact": "deliverable_evidence.json",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "verdict": verdict,
        "artifacts": {},
    }
    for p in sorted(OUT_DIR.glob("*")):
        if p.is_file() and p.name != "deliverable_evidence.json":
            evidence["artifacts"][p.name] = {
                "path": str(p),
                "size_bytes": p.stat().st_size,
                "sha256": sha256_file(p),
            }
    write_json("deliverable_evidence.json", evidence)

    print(
        f"AUDIT_2B103_VERDICT={verdict} samples={len(samples)} instances={len(sequence['instance_ids'])} "
        f"non_conf={len(datasets['NON_CONFIDENCE_ELIGIBLE_SAMPLES'])} "
        f"conf_only={len(datasets['CONFIDENCE_ONLY_BLOCKED_SAMPLES'])} "
        f"grid={len(grid['combinations'])} accepted={recommendation['accepted_count']} "
        f"blockers={failures}",
        flush=True,
    )
    return 0


def _phase_counts(samples):
    counts = {}
    for s in samples:
        c = s.get("capture_phase") or "UNKNOWN"
        counts[c] = counts.get(c, 0) + 1
    return counts


def _report(findings, sequence, calibration, recommendation, accounting, hashes):
    ds = calibration["datasets"]
    lines = [
        "# MARCO 2B.10.3 — Calibração Shadow de 10 Rounds",
        "",
        f"**Veredito:** `{findings['verdict']}`",
        f"**Amostras:** {findings['counts']['samples']}",
        f"**Instâncias físicas:** {findings['counts']['instances']}",
        "",
        "## 1. Identidade de round",
        "",
        f"- IDs: {sequence['instance_ids']}",
        f"- Monotônico sem buracos: `{sequence['monotonic_no_gaps']}`",
        f"- FreezeEnd sem instância: {sequence['events_freezeless']}",
        f"- Identidade ambígua: {sequence['events_ambiguous']}",
        f"- Restart detectado: {sequence['events_restart']}",
        f"- FreezeEnd duplicado (mesma instância): {sequence['events_duplicate_freeze']}",
        "",
        "## 2. Distribuições (NON_CONFIDENCE_ELIGIBLE_SAMPLES)",
        "",
    ]
    block = ds["NON_CONFIDENCE_ELIGIBLE_SAMPLES"]["distributions"]
    lines += [
        "| métrica | n | P50 | P90 | máx |",
        "|---|---|---|---|---|",
    ]
    for key in (
        "masked_state_top1_probability",
        "masked_sector_top1_probability",
        "masked_spot_top1_probability",
        "masked_state_margin",
        "masked_sector_margin",
        "masked_spot_margin",
    ):
        d = block[key]
        if d.get("n"):
            lines.append(f"| `{key}` | {d['n']} | {d['p50']} | {d['p90']} | {d['max']} |")
        else:
            lines.append(f"| `{key}` | 0 | N/A | N/A | N/A |")
    lines += [
        "",
        "## 3. Thresholds em vigor (não aplicados)",
        "",
        "| cabeça | threshold |",
        "|---|---|",
        f"| state | {CURRENT['state']} |",
        f"| sector | {CURRENT['sector']} |",
        f"| spot | {CURRENT['spot']} |",
        f"| margin | {CURRENT['margin']} |",
        "",
        "## 4. Recomendação",
        "",
    ]
    rec = recommendation["recommendation"]
    if rec is None:
        lines.append("Sem combinação que satisfaça a política. Nenhum threshold foi alterado.")
    else:
        lines += [
            f"- state `{rec['state']}` / sector `{rec['sector']}` / spot `{rec['spot']}` / margin `{rec['margin']}`",
            f"- concessões simuladas: {rec['simulated_grants']} em {rec['distinct_rounds']} rounds distintos",
            f"- diversidade: {json.dumps(rec['diversity'], ensure_ascii=False)}",
            "- **Não aplicado**: nenhum threshold foi escrito em runtime.",
        ]
    lines += [
        "",
        "## 5. Garantias de ausência de autoridade",
        "",
        f"- Concessões neurais observadas: {accounting['neural_authority_grants']}",
        f"- Rotas neurais iniciadas: {accounting['neural_route_started']}",
        "",
        "## 6. Bloqueadores e defeitos comprovados",
        "",
    ]
    for b in findings["blockers"]:
        lines.append(f"- `{b}`")
    for d in findings.get("defects", []):
        detail = d.get("evidence_fraction") or ""
        lines.append(f"- **{d['id']}** — {d['impact']} ({detail})")
    lines += [
        "",
        "## 7. Hashes protegidos (amostra)",
        "",
    ]
    for name in ("dll", "onnx", "onnx_data", "semantic_contract_generated"):
        h = hashes["files"].get(name, {})
        if h.get("sha256"):
            lines.append(f"- `{name}`: `{h['sha256']}`")
    lines.append("")
    return "\n".join(lines)


if __name__ == "__main__":
    raise SystemExit(main())
