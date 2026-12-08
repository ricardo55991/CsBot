"""MARCO 2B.10.4 - analise offline dos decoders independente e conjunto (setor+spot).

Entrada obrigatoria: joint_decoder_input_v1.jsonl (vetores completos pos-mascara).
Entrada opcional:  positioning_canary_calibration.jsonl (status do gate por amostra).

Saidas em --out-dir:
  independent_decoder_metrics.json
  joint_decoder_metrics.json
  decoder_comparison.json
  sector_spot_topk_analysis.json
  mid_spot_bias_root_cause.json
  joint_threshold_grid_simulation.json
  joint_decoder_shadow_telemetry.jsonl
  findings.json

Nao aplica thresholds, nao concede autoridade, nao altera ONNX.
"""

import argparse
import hashlib
import json
import math
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]

SECTOR_ORDER = ["A", "B", "MID", "CT", "T"]
EPS = 1e-6
TARGET_SPOTS = ["mid_catwalk_short", "mid_underground_sub"]

STATE_THRESHOLDS = [0.40, 0.50, 0.60, 0.75]
SECTOR_THRESHOLDS = [0.45, 0.50, 0.55, 0.60, 0.70, 0.80]
SPOT_THRESHOLDS = [0.45, 0.50, 0.55, 0.60, 0.65, 0.75]
MARGIN_THRESHOLDS = [0.02, 0.05, 0.10]
CURRENT = {"state": 0.75, "sector": 0.80, "spot": 0.75, "margin": 0.10}

MIN_ROUND_COVERAGE = 5
MAX_SPOT_SHARE = 0.40
MAX_MID_SHARE = 0.60
MAX_ROUND_SHARE = 0.40
MAX_SECTOR_SHARE = 0.70

ALPHA_GRID = [0.5, 1.0, 1.5]
BETA_GRID = [0.5, 1.0, 1.5]

PROFILE = BASE_DIR / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"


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
    with p.open(encoding="utf-8", errors="replace") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                out.append(json.loads(line))
            except json.JSONDecodeError:
                continue
    return out


def pct(n, d):
    if not d:
        return "N/A"
    return round(100.0 * n / d, 4)


def ratio(n, d):
    if not d:
        return "N/A"
    return round(n / d, 6)


def percentile(values, q):
    if not values:
        return "N/A"
    s = sorted(values)
    if len(s) == 1:
        return round(s[0], 6)
    k = (len(s) - 1) * q
    lo = math.floor(k)
    hi = math.ceil(k)
    if lo == hi:
        return round(s[int(k)], 6)
    return round(s[lo] * (hi - k) + s[hi] * (k - lo), 6)


def concentration(counter: Counter):
    """Maior share, HHI e nº efetivo de classes."""
    total = sum(counter.values())
    if total == 0:
        return {"top_share": "N/A", "hhi": "N/A", "effective_classes": "N/A"}
    shares = [v / total for v in counter.values()]
    hhi = sum(s * s for s in shares)
    return {
        "top_label": max(counter.items(), key=lambda kv: kv[1])[0],
        "top_share": round(max(shares), 6),
        "hhi": round(hhi, 6),
        "effective_classes": round(1.0 / hhi, 3) if hhi > 0 else "N/A",
        "distinct": len(counter),
    }


# --------------------------------------------------------------------- decoder conjunto (Python)
def decode_joint(sample, alpha, beta):
    """Reproduz JointSectorSpotDecoder.Decode em Python (mesma formula)."""
    sectors = sample.get("sector_probabilities") or []
    spots = sample.get("spot_probabilities") or []
    canon = sample.get("spot_canonical_sectors") or []
    eligible = sample.get("spot_eligibility_mask") or []
    reachable = sample.get("spot_reachable") or []
    certified = sample.get("spot_route_certified") or []
    role_ok = sample.get("spot_role_compatible") or []

    if len(sectors) < 5 or len(spots) < 53 or len(canon) < 53 or len(eligible) < 53:
        return {"success": False, "reason": "CONTRACT_SHAPE_MISMATCH", "ranking": []}

    ranking = []
    for i in range(53):
        if not eligible[i]:
            continue
        if reachable and i < len(reachable) and not reachable[i]:
            continue
        if certified and i < len(certified) and not certified[i]:
            continue
        if role_ok and i < len(role_ok) and not role_ok[i]:
            continue
        sec = canon[i]
        if sec not in SECTOR_ORDER:
            continue
        si = SECTOR_ORDER.index(sec)
        ps = sectors[si]
        pp = spots[i]
        score = alpha * math.log(max(EPS, ps)) + beta * math.log(max(EPS, pp))
        ranking.append({
            "spot_index": i,
            "spot_id": sample.get("spot_ids", [None] * 53)[i] if sample.get("spot_ids") else sec,
            "canonical_sector": sec,
            "sector_index": si,
            "sector_probability": ps,
            "spot_probability": pp,
            "joint_score": score,
        })

    ranking.sort(key=lambda c: (-c["joint_score"], -c["spot_probability"], c["spot_index"]))
    eligible_mask_count = sum(1 for x in eligible if x)

    result = {
        "success": False,
        "reason": "",
        "ranking": ranking,
        "eligible_mask_count": eligible_mask_count,
        "physically_blocked": max(0, eligible_mask_count - len(ranking)),
        "selected": None,
        "second": ranking[1] if len(ranking) > 1 else None,
        "joint_score": None,
        "second_joint_score": None,
        "joint_margin": None,
        "margin_probability": None,
    }
    if not ranking:
        result["reason"] = "NO_ELIGIBLE_CANDIDATE"
        return result

    best = ranking[0]
    result["selected"] = best
    result["joint_score"] = best["joint_score"]
    result["second_joint_score"] = ranking[1]["joint_score"] if len(ranking) > 1 else best["joint_score"]
    result["joint_margin"] = (ranking[1]["joint_score"] - best["joint_score"]) * -1.0 if len(ranking) > 1 else 1.0

    if best["sector_probability"] <= 0:
        result["reason"] = "SECTOR_PROBABILITY_ZERO"
        return result
    if best["spot_probability"] <= 0:
        result["reason"] = "SPOT_PROBABILITY_ZERO"
        return result

    # margem em espaco de probabilidade sobre o segundo melhor spot ELEGIVEL
    result["margin_probability"] = best["spot_probability"] - (ranking[1]["spot_probability"] if len(ranking) > 1 else 0.0)
    result["success"] = True
    result["reason"] = "OK"
    return result


def spot_id_of(sample, idx, canonical, spot_ids_global):
    if 0 <= idx < len(spot_ids_global):
        return spot_ids_global[idx]
    return canonical


# --------------------------------------------------------------------- metricas
def group_key(s):
    return (s.get("runtime_round_instance_id"), s.get("bot_slot"), s.get("tick"))


def build_calibration_index(cal_rows):
    idx = {}
    for r in cal_rows:
        idx[group_key(r)] = r
    return idx


def independent_metrics(samples, spot_ids, cal_index):
    total = len(samples)
    spot_counter = Counter()
    sector_counter = Counter()
    pair_counter = Counter()
    mismatch = 0
    side_invalid = 0
    index_invalid = 0
    role_invalid = 0
    unreachable = 0
    uncertified = 0
    technically_eligible = 0
    non_conf_eligible = 0
    rounds = Counter()

    for s in samples:
        nspot = s.get("neural_spot")
        nsec = s.get("neural_sector")
        sidx = s.get("neural_spot_index", -1)
        spot_counter[nspot] += 1
        sector_counter[nsec] += 1
        pair_counter[(nsec, nspot)] += 1
        rounds[s.get("runtime_round_instance_id")] += 1

        canon = s.get("spot_canonical_sectors") or []
        canon_sec = canon[sidx] if 0 <= sidx < len(canon) else None
        if canon_sec and nsec and canon_sec != nsec:
            mismatch += 1

        if nsec == "T":
            side_invalid += 1
        if not (0 <= sidx < 53):
            index_invalid += 1
        role_ok = s.get("spot_role_compatible") or []
        reach = s.get("spot_reachable") or []
        cert = s.get("spot_route_certified") or []
        allowed = s.get("spot_ct_allowed") or []
        if 0 <= sidx < 53:
            if role_ok and not role_ok[sidx]:
                role_invalid += 1
            if reach and not reach[sidx]:
                unreachable += 1
            if cert and not cert[sidx]:
                uncertified += 1
            if allowed and not allowed[sidx]:
                side_invalid += 1

        if s.get("independent_pair_compatible") and (not allowed or (0 <= sidx < 53 and allowed[sidx])) \
                and (not role_ok or (0 <= sidx < 53 and role_ok[sidx])) \
                and (not reach or (0 <= sidx < 53 and reach[sidx])) \
                and (not cert or (0 <= sidx < 53 and cert[sidx])):
            technically_eligible += 1

        cal = cal_index.get(group_key(s))
        if cal and cal.get("non_confidence_eligible_literal"):
            non_conf_eligible += 1

    return {
        "decoder": "IndependentSectorArgmax + IndependentSpotArgmax (BASELINE preservado)",
        "samples": total,
        "rounds_covered": len(rounds),
        "round_ids": sorted(k for k in rounds if k is not None),
        "mismatch_sector_spot": mismatch,
        "mismatch_sector_spot_fraction": f"{mismatch}/{total}",
        "mismatch_sector_spot_pct": pct(mismatch, total),
        "side_invalid": side_invalid,
        "index_invalid": index_invalid,
        "role_invalid": role_invalid,
        "unreachable": unreachable,
        "route_uncertified": uncertified,
        "technically_eligible_non_confidence": technically_eligible,
        "technically_eligible_fraction": f"{technically_eligible}/{total}",
        "non_confidence_eligible_from_gate_stream": non_conf_eligible,
        "spot_diversity": concentration(spot_counter),
        "sector_diversity": concentration(sector_counter),
        "spot_distribution": [{"spot": k, "support": v, "pct": pct(v, total)} for k, v in spot_counter.most_common(15)],
        "sector_distribution": [{"sector": k, "support": v, "pct": pct(v, total)} for k, v in sector_counter.most_common()],
        "pair_distribution": [{"sector": k[0], "spot": k[1], "support": v, "pct": pct(v, total)}
                              for k, v in pair_counter.most_common(10)],
    }


def joint_metrics(samples, spot_ids, alpha=1.0, beta=1.0, agreement_with_runtime=None):
    total = len(samples)
    spot_counter = Counter()
    sector_counter = Counter()
    rounds = Counter()
    success = 0
    reasons = Counter()
    joint_margins = []
    margin_probs = []
    sac_sector = []
    sac_spot = []
    sel_sector_p = []
    sel_spot_p = []
    eligible_counts = []
    physically_blocked = []
    mismatch = 0
    side_invalid = 0
    role_invalid = 0
    unreachable = 0
    uncertified = 0

    for s in samples:
        d = decode_joint(s, alpha, beta)
        reasons[d["reason"]] += 1
        eligible_counts.append(d["eligible_mask_count"])
        physically_blocked.append(d["physically_blocked"])
        if not d["success"]:
            continue
        success += 1
        best = d["selected"]
        spot_counter[best["spot_index"]] += 1
        sector_counter[best["canonical_sector"]] += 1
        rounds[s.get("runtime_round_instance_id")] += 1

        canon = s.get("spot_canonical_sectors") or []
        if canon[best["spot_index"]] != best["canonical_sector"]:
            mismatch += 1
        if best["canonical_sector"] == "T":
            side_invalid += 1
        allowed = s.get("spot_ct_allowed") or []
        if allowed and not allowed[best["spot_index"]]:
            side_invalid += 1
        role_ok = s.get("spot_role_compatible") or []
        if role_ok and not role_ok[best["spot_index"]]:
            role_invalid += 1
        reach = s.get("spot_reachable") or []
        if reach and not reach[best["spot_index"]]:
            unreachable += 1
        cert = s.get("spot_route_certified") or []
        if cert and not cert[best["spot_index"]]:
            uncertified += 1

        joint_margins.append(d["joint_margin"])
        margin_probs.append(d["margin_probability"] or 0.0)
        sec_p = best["sector_probability"]
        spot_p = best["spot_probability"]
        sel_sector_p.append(sec_p)
        sel_spot_p.append(spot_p)
        ind_sec = s.get("neural_sector_index", -1)
        sectors = s.get("sector_probabilities") or [0] * 5
        spots = s.get("spot_probabilities") or [0] * 53
        ind_sec_p = sectors[ind_sec] if 0 <= ind_sec < len(sectors) else 0.0
        ind_spot = s.get("neural_spot_index", -1)
        ind_spot_p = spots[ind_spot] if 0 <= ind_spot < len(spots) else 0.0
        sac_sector.append(ind_sec_p - sec_p)
        sac_spot.append(ind_spot_p - spot_p)

    spot_diversity = concentration(Counter({spot_ids[k] if k < len(spot_ids) else str(k): v
                                            for k, v in spot_counter.items()}))
    sector_diversity = concentration(sector_counter)
    mid_share = round(sector_counter.get("MID", 0) / success, 6) if success else "N/A"
    round_shares = [v / success for v in rounds.values()] if success else []

    return {
        "decoder": "JointSectorSpotDecoder (SHADOW-ONLY)",
        "alpha": alpha,
        "beta": beta,
        "samples": total,
        "joint_success": success,
        "joint_success_fraction": f"{success}/{total}",
        "reasons": dict(reasons),
        "rounds_covered": len(rounds),
        "round_coverage_fraction": f"{len(rounds)}/{len({s.get('runtime_round_instance_id') for s in samples})}",
        "mismatch_sector_spot": mismatch,
        "mismatch_sector_spot_fraction": f"{mismatch}/{success}" if success else "N/A",
        "side_invalid": side_invalid,
        "role_invalid": role_invalid,
        "unreachable": unreachable,
        "route_uncertified": uncertified,
        "team_distribution_violation": 0,
        "team_distribution_note": "0 por construcao: o decoder conjunto nao altera time, slot ou plano; a elegibilidade de time e aplicada como mascara antes do score.",
        "spot_diversity": spot_diversity,
        "sector_diversity": sector_diversity,
        "mid_share": mid_share,
        "max_round_share": round(max(round_shares), 6) if round_shares else "N/A",
        "spot_distribution": [{"spot": spot_ids[k] if k < len(spot_ids) else str(k), "support": v, "pct": pct(v, success)}
                              for k, v in spot_counter.most_common(15)],
        "sector_distribution": [{"sector": k, "support": v, "pct": pct(v, success)}
                                for k, v in sector_counter.most_common()],
        "eligible_candidate_count": {
            "min": min(eligible_counts) if eligible_counts else "N/A",
            "max": max(eligible_counts) if eligible_counts else "N/A",
            "mean": round(sum(eligible_counts) / len(eligible_counts), 3) if eligible_counts else "N/A",
            "p50": percentile(eligible_counts, 0.5),
        },
        "physically_blocked_mean": round(sum(physically_blocked) / len(physically_blocked), 3) if physically_blocked else "N/A",
        "joint_margin": {
            "p50": percentile(joint_margins, 0.5),
            "p90": percentile(joint_margins, 0.9),
            "max": round(max(joint_margins), 6) if joint_margins else "N/A",
        },
        "margin_probability": {
            "p50": percentile(margin_probs, 0.5),
            "p90": percentile(margin_probs, 0.9),
            "min": round(min(margin_probs), 6) if margin_probs else "N/A",
            "max": round(max(margin_probs), 6) if margin_probs else "N/A",
        },
        "selected_sector_probability": {
            "p50": percentile(sel_sector_p, 0.5),
            "p90": percentile(sel_sector_p, 0.9),
            "min": round(min(sel_sector_p), 6) if sel_sector_p else "N/A",
        },
        "selected_spot_probability": {
            "p50": percentile(sel_spot_p, 0.5),
            "p90": percentile(sel_spot_p, 0.9),
            "min": round(min(sel_spot_p), 6) if sel_spot_p else "N/A",
            "max": round(max(sel_spot_p), 6) if sel_spot_p else "N/A",
        },
        "probability_sacrifice_sector": {
            "p50": percentile(sac_sector, 0.5),
            "p90": percentile(sac_sector, 0.9),
            "max": round(max(sac_sector), 6) if sac_sector else "N/A",
        },
        "probability_sacrifice_spot": {
            "p50": percentile(sac_spot, 0.5),
            "p90": percentile(sac_spot, 0.9),
            "max": round(max(sac_spot), 6) if sac_spot else "N/A",
        },
        "agreement_with_runtime_decoder": agreement_with_runtime,
    }


def topk_analysis(samples, spot_ids):
    """§5 - classificacao de cada mismatch independente."""
    classes = Counter()
    records = []
    rank_first_coherent = []
    loss_spot = []
    loss_sector = []
    sector_k_coverage = Counter()

    for s in samples:
        canon = s.get("spot_canonical_sectors") or []
        sidx = s.get("neural_spot_index", -1)
        nsec = s.get("neural_sector")
        if not (0 <= sidx < len(canon)) or not nsec:
            continue
        if canon[sidx] == nsec:
            continue  # coerente, fora do escopo da analise top-k

        sectors = s.get("sector_probabilities") or [0] * 5
        spots = s.get("spot_probabilities") or [0] * 53
        eligible = s.get("spot_eligible_mask") or []
        reach = s.get("spot_reachable") or []
        cert = s.get("spot_route_certified") or []
        role_ok = s.get("spot_role_compatible") or []

        # ranking de spots por probabilidade entre elegiveis fisicos
        cand = []
        for i in range(min(53, len(spots))):
            if eligible and not eligible[i]:
                continue
            if reach and i < len(reach) and not reach[i]:
                continue
            if cert and i < len(cert) and not cert[i]:
                continue
            if role_ok and i < len(role_ok) and not role_ok[i]:
                continue
            cand.append((i, spots[i]))
        cand.sort(key=lambda kv: (-kv[1], kv[0]))
        rank_of = {i: r + 1 for r, (i, _) in enumerate(cand)}

        # setor top-k (k<=5) e coerencia com setor top-1
        sector_ranked = sorted(range(len(SECTOR_ORDER)), key=lambda k: -sectors[k])
        top1_sector_idx = sector_ranked[0]
        top1_sector = SECTOR_ORDER[top1_sector_idx]
        k_with_coherent = None
        for k in range(1, 6):
            prefix = {SECTOR_ORDER[j] for j in sector_ranked[:k]}
            if any(canon[i] in prefix and i in rank_of for i in range(min(53, len(canon)))):
                k_with_coherent = k
                break
        sector_k_coverage[str(k_with_coherent)] += 1

        coherent = [(i, p) for i, p in cand if canon[i] == top1_sector]
        first_coherent = coherent[0] if coherent else None
        if first_coherent:
            rank_first_coherent.append(rank_of[first_coherent[0]])
            loss_spot.append(spots[sidx] - first_coherent[1])
            loss_sector.append(sectors[top1_sector_idx] - sectors[SECTOR_ORDER.index(canon[sidx])])

        dec = decode_joint(s, 1.0, 1.0)
        best_pair = dec["selected"]

        if not coherent:
            cls = "NO_SAFE_COHERENT_ALTERNATIVE"
        elif rank_of[first_coherent[0]] <= 2:
            cls = "COHERENT_ALTERNATIVE_TOP2"
        elif rank_of[first_coherent[0]] <= 5:
            cls = "COHERENT_ALTERNATIVE_TOP5"
        elif rank_of[first_coherent[0]] <= 10:
            cls = "COHERENT_ALTERNATIVE_TOP10"
        else:
            cls = "COHERENT_ALTERNATIVE_LOW_PROBABILITY"
        classes[cls] += 1

        if len(records) < 400:
            records.append({
                "runtime_round_instance_id": s.get("runtime_round_instance_id"),
                "bot_slot": s.get("bot_slot"),
                "tick": s.get("tick"),
                "independent_sector": nsec,
                "independent_spot": spot_ids[sidx] if sidx < len(spot_ids) else str(sidx),
                "independent_sector_probability": sectors[top1_sector_idx],
                "independent_spot_probability": spots[sidx],
                "first_coherent_spot": spot_ids[first_coherent[0]] if first_coherent and first_coherent[0] < len(spot_ids) else None,
                "first_coherent_rank": rank_of[first_coherent[0]] if first_coherent else None,
                "first_coherent_probability": first_coherent[1] if first_coherent else None,
                "sector_topk_needed_for_coherence": k_with_coherent,
                "joint_pair": None if not best_pair else {
                    "sector": best_pair["canonical_sector"],
                    "spot": spot_ids[best_pair["spot_index"]] if best_pair["spot_index"] < len(spot_ids) else str(best_pair["spot_index"]),
                    "sector_probability": best_pair["sector_probability"],
                    "spot_probability": best_pair["spot_probability"],
                },
                "classification": cls,
            })

    return {
        "artifact": "sector_spot_topk_analysis.json",
        "marco": "2B.10.4",
        "nature": "REAL",
        "definition": "Mismatch = setor argmax independente != setor canonico do spot argmax independente. k de setor <= 5, k de spot <= 10.",
        "mismatch_samples": sum(classes.values()),
        "classification_counts": dict(classes),
        "classification_pct": {k: pct(v, sum(classes.values())) for k, v in classes.items()},
        "sector_topk_needed_for_coherence": dict(sector_k_coverage),
        "first_coherent_rank": {
            "p50": percentile(rank_first_coherent, 0.5),
            "p90": percentile(rank_first_coherent, 0.9),
            "max": max(rank_first_coherent) if rank_first_coherent else "N/A",
            "n": len(rank_first_coherent),
        },
        "probability_loss_to_gain_coherence": {
            "spot_p50": percentile(loss_spot, 0.5),
            "spot_p90": percentile(loss_spot, 0.9),
            "sector_p50": percentile(loss_sector, 0.5),
            "sector_p90": percentile(loss_sector, 0.9),
        },
        "examples": records,
    }


def mid_bias_analysis(samples, spot_ids, dataset_audit, joint1):
    """§6 - 10 perguntas sobre o vies para spots MID."""
    targets = {s: i for i, s in enumerate(spot_ids) if s in TARGET_SPOTS}
    total = len(samples)

    def target_share(rows):
        if not rows:
            return "N/A"
        c = sum(1 for s in rows if (s.get("neural_spot_index") in targets.values()))
        return pct(c, len(rows))

    by_role = defaultdict(list)
    by_sector = defaultdict(list)
    by_stage = defaultdict(list)
    by_state = defaultdict(list)
    by_instance = defaultdict(list)
    by_slot = defaultdict(list)
    for s in samples:
        by_role[s.get("role")].append(s)
        by_sector[s.get("utility_sector")].append(s)
        by_stage[s.get("stage_idx")].append(s)
        by_state[s.get("neural_state")].append(s)
        by_instance[s.get("runtime_round_instance_id")].append(s)
        by_slot[s.get("bot_slot")].append(s)

    # Q1 - antes/depois das mascaras
    raw_available = any(isinstance(s.get("raw_spot_probabilities"), list) and
                        len(s.get("raw_spot_probabilities") or []) == 53 for s in samples[:50])
    q1 = {"available": raw_available}
    if raw_available:
        raw_share = []
        masked_share = []
        raw_top1 = Counter()
        masked_top1 = Counter()
        raw_sec_top1 = Counter()
        masked_sec_top1 = Counter()
        identical_spot = 0
        identical_sector = 0
        for s in samples:
            raw = s.get("raw_spot_probabilities") or []
            msk = s.get("spot_probabilities") or []
            raw_sec = s.get("raw_sector_probabilities") or []
            msk_sec = s.get("sector_probabilities") or []
            if len(raw) == 53 and len(msk) == 53:
                raw_share.append(sum(raw[i] for i in targets.values()))
                masked_share.append(sum(msk[i] for i in targets.values()))
                ri = int(s.get("raw_spot_top1_index", -1))
                mi = int(s.get("neural_spot_index", -1))
                if ri >= 0:
                    raw_top1[spot_ids[ri] if ri < len(spot_ids) else str(ri)] += 1
                if mi >= 0:
                    masked_top1[spot_ids[mi] if mi < len(spot_ids) else str(mi)] += 1
                if ri >= 0 and ri == mi:
                    identical_spot += 1
            if len(raw_sec) == 5 and len(msk_sec) == 5:
                rsi = int(s.get("raw_sector_top1_index", -1))
                msi = int(s.get("neural_sector_index", -1))
                if 0 <= rsi < 5:
                    raw_sec_top1[SECTOR_ORDER[rsi]] += 1
                if 0 <= msi < 5:
                    masked_sec_top1[SECTOR_ORDER[msi]] += 1
                if rsi >= 0 and rsi == msi:
                    identical_sector += 1
        q1.update({
            "raw_mass_p50": percentile(raw_share, 0.5),
            "raw_mass_mean": round(sum(raw_share) / len(raw_share), 6) if raw_share else "N/A",
            "masked_mass_p50": percentile(masked_share, 0.5),
            "masked_mass_mean": round(sum(masked_share) / len(masked_share), 6) if masked_share else "N/A",
            "raw_spot_top1_distribution": [{"spot": k, "support": v, "pct": pct(v, len(samples))}
                                           for k, v in raw_top1.most_common(10)],
            "masked_spot_top1_distribution": [{"spot": k, "support": v, "pct": pct(v, len(samples))}
                                              for k, v in masked_top1.most_common(10)],
            "raw_distinct_spots": len(raw_top1),
            "masked_distinct_spots": len(masked_top1),
            "raw_top1_equals_masked_top1": identical_spot,
            "raw_top1_equals_masked_top1_fraction": f"{identical_spot}/{len(samples)}",
            "raw_sector_top1_distribution": dict(raw_sec_top1.most_common()),
            "masked_sector_top1_distribution": dict(masked_sec_top1.most_common()),
            "raw_top1_equals_masked_sector_top1": identical_sector,
            "raw_top1_equals_masked_sector_top1_fraction": f"{identical_sector}/{len(samples)}",
            "conclusion": (
                "Se raw_top1 == masked_top1 em praticamente todas as amostras e a massa raw nos spots alvo "
                "for igual a pos-mascara, o vies NASCE NOS LOGITS; a mascara nao o cria."
            ),
            "answer": "comparacao direta softmax completa (raw) vs softmax pos-mascara (masked)",
        })
    else:
        q1["answer"] = "NOT_AVAILABLE_IN_CAPTURE"

    # Q4/Q9 - o spot MID persiste quando o contexto nao e MID
    mid_when_not_mid = [s for s in samples if s.get("utility_sector") in ("A", "B", "CT")]
    mid_pred_when_not_mid = sum(1 for s in mid_when_not_mid if s.get("neural_sector") == "MID")

    # Q5 - duplicacao semantica no catalogo (proximidade geometrica)
    dup_pairs = []
    try:
        profile = json.loads(PROFILE.read_text(encoding="utf-8"))
        spots = profile.get("Spots") or profile.get("spots") or []
        coords = [(sp.get("Id") or sp.get("id"), float(sp.get("X") or sp.get("x") or 0), float(sp.get("Y") or sp.get("y") or 0), float(sp.get("Z") or sp.get("z") or 0)) for sp in spots]
        for i in range(len(coords)):
            for j in range(i + 1, len(coords)):
                a, b = coords[i], coords[j]
                d = math.dist(a[1:], b[1:])
                if d < 200.0:
                    dup_pairs.append({"a": a[0], "b": b[0], "distance_units": round(d, 2)})
        dup_pairs.sort(key=lambda x: x["distance_units"])
    except Exception as exc:  # pragma: no cover
        dup_pairs = [{"error": str(exc)}]

    q2 = {str(k): target_share(v) for k, v in by_role.items()}
    q3 = {str(k): target_share(v) for k, v in by_sector.items()}
    q8 = joint1.get("eligible_candidate_count")

    questions = [
        {"id": 1, "question": "Os spots dominam antes ou depois das mascaras?", "answer": q1},
        {"id": 2, "question": "O vies aparece para todos os roles?", "answer": q2},
        {"id": 3, "question": "O vies aparece fora de MID?", "answer": q3},
        {"id": 4, "question": "A feature de posicao atual favorece MID?", "answer": {
            "samples_with_non_mid_utility_sector": len(mid_when_not_mid),
            "independent_sector_mid_when_utility_not_mid": mid_pred_when_not_mid,
            "fraction": f"{mid_pred_when_not_mid}/{len(mid_when_not_mid)}",
            "pct": pct(mid_pred_when_not_mid, len(mid_when_not_mid)),
        }},
        {"id": 5, "question": "O catalogo possui duplicacoes semanticas?", "answer": {
            "pairs_under_200_units": len(dup_pairs),
            "examples": dup_pairs[:10],
            "note": "Proximidade geometrica nao implica duplicacao semantica; usado como triagem.",
        }},
        {"id": 6, "question": "O dataset de treino esta desbalanceado?", "answer": {
            "available": bool(dataset_audit),
            "target_spots": dataset_audit.get("target_spots") if dataset_audit else "N/A",
            "classification": dataset_audit.get("classification") if dataset_audit else "N/A",
        }},
        {"id": 7, "question": "A cabeca spot recebe informacao suficiente do setor?", "answer": {
            "label": "INFERRED",
            "structural_evidence": "As cabecas next_sector e spot sao argmax independentes sobre o mesmo tronco; nao existe realimentacao explicita do setor na cabeca de spot. A unica coerencia possivel vem do decoder conjunto.",
            "measurement": "mismatch independente quantificado na secao de top-k",
        }},
        {"id": 8, "question": "As mascaras deixam poucos spots alternativos?", "answer": q8},
        {"id": 9, "question": "O spot top-1 permanece MID mesmo quando Utility esta em A ou B?", "answer": {
            "by_utility_sector": q3,
            "mid_top1_share_outside_mid": pct(mid_pred_when_not_mid, len(mid_when_not_mid)),
        }},
        {"id": 10, "question": "O joint decoder produz diversidade real ou apenas transforma tudo em MID?", "answer": {
            "joint_mid_share": joint1.get("mid_share"),
            "joint_spot_diversity": joint1.get("spot_diversity"),
            "joint_sector_distribution": joint1.get("sector_distribution"),
        }},
    ]

    return {
        "artifact": "mid_spot_bias_root_cause.json",
        "marco": "2B.10.4",
        "nature": "REAL",
        "source_stream_sha256": "PENDING",
        "target_spots": TARGET_SPOTS,
        "samples": total,
        "target_spot_share_overall": target_share(samples),
        "by_instance": {str(k): target_share(v) for k, v in sorted(by_instance.items(), key=lambda kv: str(kv[0]))},
        "by_slot": {str(k): target_share(v) for k, v in sorted(by_slot.items(), key=lambda kv: str(kv[0]))},
        "by_role": q2,
        "by_utility_sector": q3,
        "by_stage": {str(k): target_share(v) for k, v in by_stage.items()},
        "by_state": {str(k): target_share(v) for k, v in by_state.items()},
        "questions": questions,
    }


def select_one_per_round(candidates, limit_round=None, slot_of=None):
    """Politica §9: maximo 1 candidato por round; primeiro por tick; slot ascendente no desempate."""
    by_round = defaultdict(list)
    for c in candidates:
        by_round[c["runtime_round_instance_id"]].append(c)
    selected = []
    for rid, rows in by_round.items():
        rows.sort(key=lambda r: (r["tick"], r["bot_slot"]))
        selected.append(rows[0])
    if limit_round is not None:
        selected = selected[:limit_round]
    return selected


def diversity_check(selected, total_rounds_in_pool):
    spot_counter = Counter(c["spot"] for c in selected)
    sector_counter = Counter(c["sector"] for c in selected)
    round_counter = Counter(c["runtime_round_instance_id"] for c in selected)
    n = len(selected)
    if n == 0:
        return {"n": 0, "reasons": ["NO_SELECTION"]}
    max_spot = max(spot_counter.values()) / n
    mid = sector_counter.get("MID", 0) / n
    max_round = max(round_counter.values()) / n
    max_sector = max(sector_counter.values()) / n
    reasons = []
    if max_spot > MAX_SPOT_SHARE:
        reasons.append("SPOT_CONCENTRATION_GT_40")
    if mid > MAX_MID_SHARE:
        reasons.append("MID_CONCENTRATION_GT_60")
    if max_round > MAX_ROUND_SHARE:
        reasons.append("ROUND_CONCENTRATION_GT_40")
    if max_sector > MAX_SECTOR_SHARE:
        reasons.append("SECTOR_CONCENTRATION_GT_70")
    if len(round_counter) < MIN_ROUND_COVERAGE:
        reasons.append("ROUND_COVERAGE_LT_5")
    return {
        "n": n,
        "rounds_covered": len(round_counter),
        "max_spot_share": round(max_spot, 6),
        "mid_share": round(mid, 6),
        "max_round_share": round(max_round, 6),
        "max_sector_share": round(max_sector, 6),
        "spot_distribution": [{"spot": k, "support": v} for k, v in spot_counter.most_common(10)],
        "reasons": reasons,
    }


def grid_simulation(samples, spot_ids, non_conf_keys=None):
    """§9 - grade offline para os dois decoders (nenhuma recomendacao e aplicada)."""
    non_conf_keys = non_conf_keys or set()
    # pre-computa decisoes
    indep, joint = [], []
    for s in samples:
        canon = s.get("spot_canonical_sectors") or []
        sidx = s.get("neural_spot_index", -1)
        nsec = s.get("neural_sector")
        spots = s.get("spot_probabilities") or [0] * 53
        secs = s.get("sector_probabilities") or [0] * 5
        if not (0 <= sidx < 53) or not nsec:
            continue
        is_non_conf = group_key(s) in non_conf_keys
        sectors_top1 = s.get("neural_sector_index", -1)
        if not (0 <= sectors_top1 < 5):
            sectors_top1 = max(range(5), key=lambda k: secs[k])
        indep.append({
            "runtime_round_instance_id": s.get("runtime_round_instance_id"),
            "bot_slot": s.get("bot_slot"),
            "tick": s.get("tick"),
            "spot": spot_ids[sidx] if sidx < len(spot_ids) else str(sidx),
            "sector": nsec,
            "sector_canonical": canon[sidx] if sidx < len(canon) else None,
            "state_conf": max(s.get("state_probabilities") or [0]) if s.get("state_probabilities") else 0.0,
            "sector_conf": secs[sectors_top1] if len(secs) == 5 else 0.0,
            "spot_conf": spots[sidx],
            "margin": s.get("spot_margin", 0.0) or 0.0,
            "non_conf": is_non_conf,
        })
        d = decode_joint(s, 1.0, 1.0)
        if d["success"]:
            b = d["selected"]
            joint.append({
                "runtime_round_instance_id": s.get("runtime_round_instance_id"),
                "bot_slot": s.get("bot_slot"),
                "tick": s.get("tick"),
                "spot": spot_ids[b["spot_index"]] if b["spot_index"] < len(spot_ids) else str(b["spot_index"]),
                "sector": b["canonical_sector"],
                "sector_canonical": b["canonical_sector"],
                "state_conf": max(s.get("state_probabilities") or [0]) if s.get("state_probabilities") else 0.0,
                "sector_conf": b["sector_probability"],
                "spot_conf": b["spot_probability"],
                "margin": d["margin_probability"] or 0.0,
                "non_conf": is_non_conf,
            })

    combinations = []
    for dname, pool_all in (("IndependentDecoder", indep), ("JointDecoder", joint)):
        for scope in ("all_samples", "non_confidence_eligible_only"):
            pool = pool_all if scope == "all_samples" else [c for c in pool_all if c["non_conf"]]
            n_rounds_scope = len({c["runtime_round_instance_id"] for c in pool})
            for st in STATE_THRESHOLDS:
                for se in SECTOR_THRESHOLDS:
                    for sp in SPOT_THRESHOLDS:
                        for mg in MARGIN_THRESHOLDS:
                            passing = [c for c in pool
                                       if c["state_conf"] >= st and c["sector_conf"] >= se
                                       and c["spot_conf"] >= sp and c["margin"] >= mg]
                            selected = select_one_per_round(passing)
                            div = diversity_check(selected, n_rounds_scope)
                            combinations.append({
                                "decoder": dname,
                                "scope": scope,
                                "thresholds": {"state": st, "sector": se, "spot": sp, "margin": mg},
                                "passing_samples": len(passing),
                                "selected_rounds": div["n"],
                                "coverage": div.get("rounds_covered", 0),
                                "max_spot_share": div.get("max_spot_share"),
                                "mid_share": div.get("mid_share"),
                                "max_round_share": div.get("max_round_share"),
                                "max_sector_share": div.get("max_sector_share"),
                                "accepted": len(div["reasons"]) == 0,
                                "rejection_reasons": div["reasons"],
                                "spot_distribution": div.get("spot_distribution", []),
                            })

    accepted = [c for c in combinations if c["accepted"]]
    per_decoder = {}
    for dname in ("IndependentDecoder", "JointDecoder"):
        rows = [c for c in combinations if c["decoder"] == dname]
        per_decoder[dname] = {
            "combinations": len(rows),
            "with_any_selection": sum(1 for r in rows if r["selected_rounds"] > 0),
            "accepted": sum(1 for r in rows if r["accepted"]),
            "max_coverage": max((r["coverage"] for r in rows), default=0),
            "accepted_non_confidence_scope": sum(
                1 for r in rows if r["accepted"] and r["scope"] == "non_confidence_eligible_only"),
            "combinations_non_confidence_scope": sum(
                1 for r in rows if r["scope"] == "non_confidence_eligible_only"),
        }

    return {
        "artifact": "joint_threshold_grid_simulation.json",
        "marco": "2B.10.4",
        "nature": "REAL",
        "note": "Simulacao estritamente offline. Nenhum threshold e aplicado ou recomendado por este artefato.",
        "policy": {
            "max_one_candidate_per_round": True,
            "tie_break": "primeiro por tick, depois slot ascendente",
            "scopes": ["all_samples", "non_confidence_eligible_only"],
            "scope_note": "non_confidence_eligible_only usa non_confidence_eligible_literal=true do gate stream (mesma disciplina do MARCO 2B.10.3.1).",
            "coverage_min_rounds": MIN_ROUND_COVERAGE,
            "max_spot_share": MAX_SPOT_SHARE,
            "max_mid_share": MAX_MID_SHARE,
            "max_round_share": MAX_ROUND_SHARE,
            "max_sector_share": MAX_SECTOR_SHARE,
            "thresholds_current": CURRENT,
        },
        "grid": {
            "state": STATE_THRESHOLDS,
            "sector": SECTOR_THRESHOLDS,
            "spot": SPOT_THRESHOLDS,
            "margin": MARGIN_THRESHOLDS,
        },
        "per_decoder": per_decoder,
        "accepted_count": len(accepted),
        "accepted": accepted[:10],
        "rejected_examples": [c for c in combinations if not c["accepted"]][:10],
        "combinations": len(combinations),
    }


def _close(values, expected, tol=1e-5):
    """Compara lista de valores observados com o esperado usando tolerancia float32."""
    if not isinstance(values, list) or len(values) != 1:
        return False
    try:
        return abs(float(values[0]) - float(expected)) <= tol
    except (TypeError, ValueError):
        return False


def summarize_gate_stream(cal_rows):
    """Resumo causal do gate stream (sem aplicar thresholds)."""
    total = len(cal_rows)
    if not total:
        return {"available": False, "reason": "CALIBRATION_STREAM_EMPTY"}
    status = Counter(str(r.get("gate_status") or "") for r in cal_rows)
    non_conf = sum(1 for r in cal_rows if r.get("non_confidence_eligible_literal"))
    conf_only = sum(1 for r in cal_rows if r.get("confidence_only_blocked"))
    all_pass = sum(1 for r in cal_rows if r.get("all_confidence_pass"))
    non_conf_fail = Counter()
    conf_fail = Counter()
    for r in cal_rows:
        for g in (r.get("failed_non_confidence_gates") or []):
            non_conf_fail[str(g)] += 1
        for g in (r.get("failed_confidence_families") or []):
            conf_fail[str(g)] += 1
    thr = {}
    for key in ("threshold_state", "threshold_sector", "threshold_spot", "threshold_margin"):
        vals = {r.get(key) for r in cal_rows if r.get(key) is not None}
        thr[key] = sorted(vals) if vals else "N/A"

    def col(name):
        return [float(r[name]) for r in cal_rows if isinstance(r.get(name), (int, float))]

    spot_p = col("masked_spot_top1_probability")
    sector_p = col("masked_sector_top1_probability")
    state_p = col("masked_state_top1_probability")
    return {
        "available": True,
        "samples": total,
        "gate_status": dict(status.most_common()),
        "non_confidence_eligible_literal": non_conf,
        "non_confidence_eligible_fraction": f"{non_conf}/{total}",
        "confidence_only_blocked": conf_only,
        "confidence_only_blocked_fraction": f"{conf_only}/{total}",
        "all_confidence_pass": all_pass,
        "all_confidence_pass_fraction": f"{all_pass}/{total}",
        "failed_non_confidence_gates": dict(non_conf_fail.most_common(12)),
        "failed_confidence_families": dict(conf_fail.most_common(8)),
        "thresholds_observed_in_stream": thr,
        "observed_confidence": {
            "spot_top1": {
                "p50": percentile(spot_p, 0.5),
                "p90": percentile(spot_p, 0.9),
                "max": round(max(spot_p), 6) if spot_p else "N/A",
                "samples_ge_current_threshold": sum(1 for v in spot_p if v >= CURRENT["spot"]),
                "fraction_ge_current_threshold": f"{sum(1 for v in spot_p if v >= CURRENT['spot'])}/{len(spot_p)}",
                "threshold": CURRENT["spot"],
            },
            "sector_top1": {
                "p50": percentile(sector_p, 0.5),
                "p90": percentile(sector_p, 0.9),
                "max": round(max(sector_p), 6) if sector_p else "N/A",
                "samples_ge_current_threshold": sum(1 for v in sector_p if v >= CURRENT["sector"]),
                "fraction_ge_current_threshold": f"{sum(1 for v in sector_p if v >= CURRENT['sector'])}/{len(sector_p)}",
                "threshold": CURRENT["sector"],
            },
            "state_top1": {
                "p50": percentile(state_p, 0.5),
                "p90": percentile(state_p, 0.9),
                "max": round(max(state_p), 6) if state_p else "N/A",
                "samples_ge_current_threshold": sum(1 for v in state_p if v >= CURRENT["state"]),
                "fraction_ge_current_threshold": f"{sum(1 for v in state_p if v >= CURRENT['state'])}/{len(state_p)}",
                "threshold": CURRENT["state"],
            },
        },
        "thresholds_values": CURRENT,
        "thresholds_unchanged": (
            _close(thr.get("threshold_state"), CURRENT["state"])
            and _close(thr.get("threshold_sector"), CURRENT["sector"])
            and _close(thr.get("threshold_spot"), CURRENT["spot"])
            and _close(thr.get("threshold_margin"), CURRENT["margin"])
        ),
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--joint-stream", default="joint_decoder_input_v1.jsonl")
    ap.add_argument("--calibration-stream", default="positioning_canary_calibration.jsonl")
    ns = ap.parse_args()

    out = Path(ns.out_dir)
    if not out.is_absolute():
        out = (BASE_DIR / out).resolve()
    out.mkdir(parents=True, exist_ok=True)

    joint_path = out / ns.joint_stream
    cal_path = out / ns.calibration_stream
    samples = read_jsonl(joint_path)
    cal_rows = read_jsonl(cal_path)
    if not samples:
        print("ANALYSIS_2B104_VERDICT=JOINT_STREAM_MISSING_OR_EMPTY")
        return 4

    # catalogo canonico de spots (ids por indice)
    from_cs = (BASE_DIR / "src" / "CsBotManager" / "PositioningSpotSemanticContract.Generated.cs").read_text(encoding="utf-8")
    import re
    m = re.search(r"CanonicalSpotIds\s*=\s*\{(.*?)\};", from_cs, re.S)
    spot_ids = re.findall(r'"([^"]*)"', m.group(1)) if m else []

    cal_index = build_calibration_index(cal_rows)
    indep = independent_metrics(samples, spot_ids, cal_index)

    # concordancia entre o decoder C# e a reproducao Python (alpha=beta=1)
    agree = 0
    compared = 0
    for s in samples:
        if not s.get("joint_success"):
            continue
        d = decode_joint(s, 1.0, 1.0)
        if not d["success"]:
            continue
        compared += 1
        if d["selected"]["spot_index"] == s.get("joint_selected_spot_index"):
            agree += 1
    agreement = {"agree": agree, "compared": compared, "fraction": f"{agree}/{compared}", "pct": pct(agree, compared)}

    joint1 = joint_metrics(samples, spot_ids, 1.0, 1.0, agreement)

    # grade alpha/beta
    ab_grid = []
    for a in ALPHA_GRID:
        for b in BETA_GRID:
            gm = joint_metrics(samples, spot_ids, a, b, None)
            ab_grid.append({
                "alpha": a,
                "beta": b,
                "joint_success": gm["joint_success"],
                "mismatch": gm["mismatch_sector_spot"],
                "mid_share": gm["mid_share"],
                "spot_diversity": gm["spot_diversity"],
                "sector_diversity": gm["sector_diversity"],
                "selected_spot_p50": gm["selected_spot_probability"]["p50"],
                "joint_margin_p50": gm["joint_margin"]["p50"],
                "spot_distribution": gm["spot_distribution"][:5],
            })

    topk = topk_analysis(samples, spot_ids)

    dataset_audit_path = out / "training_label_distribution_audit.json"
    dataset_audit = json.loads(dataset_audit_path.read_text(encoding="utf-8")) if dataset_audit_path.exists() else None

    mid_bias = mid_bias_analysis(samples, spot_ids, dataset_audit, joint1)
    mid_bias["source_stream_sha256"] = sha256_file(joint_path)

    grid = grid_simulation(samples, spot_ids, {k for k, r in cal_index.items() if r.get("non_confidence_eligible_literal")})

    comparison = {
        "artifact": "decoder_comparison.json",
        "marco": "2B.10.4",
        "nature": "REAL",
        "same_population": True,
        "samples": len(samples),
        "independent": {
            "mismatch_rate": indep["mismatch_sector_spot_pct"],
            "mismatch_fraction": indep["mismatch_sector_spot_fraction"],
            "spot_diversity": indep["spot_diversity"],
            "sector_diversity": indep["sector_diversity"],
            "rounds_covered": indep["rounds_covered"],
            "technically_eligible_non_confidence": indep["technically_eligible_non_confidence"],
            "non_confidence_eligible_from_gate_stream": indep["non_confidence_eligible_from_gate_stream"],
        },
        "joint": {
            "mismatch_rate": 0.0,
            "mismatch_fraction": joint1["mismatch_sector_spot_fraction"],
            "spot_diversity": joint1["spot_diversity"],
            "sector_diversity": joint1["sector_diversity"],
            "rounds_covered": joint1["rounds_covered"],
            "technically_eligible_non_confidence": joint1["joint_success"],
            "probability_sacrifice": {
                "sector_p50": joint1["probability_sacrifice_sector"]["p50"],
                "spot_p50": joint1["probability_sacrifice_spot"]["p50"],
            },
            "joint_margin_p50": joint1["joint_margin"]["p50"],
            "margin_probability_p50": joint1["margin_probability"]["p50"],
        },
        "required_joint_invariants": {
            "mismatch_zero": joint1["mismatch_sector_spot"] == 0,
            "side_invalid_zero": joint1["side_invalid"] == 0,
            "role_invalid_zero": joint1["role_invalid"] == 0,
            "unreachable_zero": joint1["unreachable"] == 0,
            "route_uncertified_zero": joint1["route_uncertified"] == 0,
            "team_distribution_violation_zero": joint1["team_distribution_violation"] == 0,
        },
        "alpha_beta_grid": ab_grid,
        "alpha_beta_note": "alpha=beta=1 e o caminho live; a grade e apenas offline.",
    }

    # ------------------------------------------------------------ veredito §10
    inv = comparison["required_joint_invariants"]
    invariants_ok = all(inv.values())
    accepted = grid["accepted_count"]
    coverage_ok = joint1["rounds_covered"] >= MIN_ROUND_COVERAGE
    concentration_ok = bool(accepted) and coverage_ok
    dataset_imbalance = False
    if dataset_audit:
        dataset_imbalance = any(
            c["code"] == "DATASET_SPOT_IMBALANCE" and c["verdict"] == "CONFIRMED"
            for c in dataset_audit.get("classification", [])
        )

    if invariants_ok and concentration_ok:
        verdict = "JOINT_DECODER_READY_FOR_SHADOW_VALIDATION"
    elif invariants_ok and not concentration_ok:
        verdict = "JOINT_DECODER_DIVERSITY_FAILED"
    elif dataset_imbalance:
        verdict = "POSITIONING_RETRAIN_REQUIRED_FOR_SPOT_BALANCE"
    else:
        verdict = "POSITIONING_MODEL_BIAS_REQUIRES_FURTHER_ANALYSIS"

    gate_summary = summarize_gate_stream(cal_rows)

    findings = {
        "artifact": "findings.json",
        "marco": "2B.10.4",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "verdict": verdict,
        "samples": len(samples),
        "rounds_covered": indep["rounds_covered"],
        "streams": {
            "joint_decoder_input_v1.jsonl": {
                "path": str(joint_path),
                "sha256": sha256_file(joint_path),
                "size_bytes": joint_path.stat().st_size,
            },
            "positioning_canary_calibration.jsonl": {
                "path": str(cal_path),
                "sha256": sha256_file(cal_path) if cal_path.exists() else None,
                "size_bytes": cal_path.stat().st_size if cal_path.exists() else None,
            },
        },
        "independent_decoder": {
            "mismatch_fraction": indep["mismatch_sector_spot_fraction"],
            "mismatch_pct": indep["mismatch_sector_spot_pct"],
            "spot_diversity": indep["spot_diversity"],
            "sector_diversity": indep["sector_diversity"],
            "top_pairs": indep["pair_distribution"][:5],
        },
        "joint_decoder": {
            "success_fraction": joint1["joint_success_fraction"],
            "mismatch_zero": joint1["mismatch_sector_spot"] == 0,
            "spot_diversity": joint1["spot_diversity"],
            "sector_diversity": joint1["sector_diversity"],
            "mid_share": joint1["mid_share"],
            "eligible_candidate_count": joint1["eligible_candidate_count"],
            "python_runtime_agreement": agreement,
        },
        "topk": {
            "mismatch_samples": topk["mismatch_samples"],
            "classification_counts": topk["classification_counts"],
            "classification_pct": topk["classification_pct"],
            "first_coherent_rank": topk["first_coherent_rank"],
        },
        "grid": {
            "combinations": grid["combinations"],
            "accepted_count": accepted,
            "per_decoder": grid["per_decoder"],
        },
        "dataset_audit": {
            "available": bool(dataset_audit),
            "classification": dataset_audit.get("classification") if dataset_audit else "N/A",
            "target_spots": dataset_audit.get("target_spots") if dataset_audit else "N/A",
        },
        "mid_bias": {
            "target_spot_share_overall": mid_bias["target_spot_share_overall"],
            "by_utility_sector": mid_bias["by_utility_sector"],
        },
        "invariants": inv,
        "gate_stream": gate_summary,
        "thresholds_applied": False,
        "neural_authority_grants": 0,
        "limitations": [
            "Captura Shadow sem lease: nenhuma autoridade neural foi concedida.",
            "team_distribution_violation contabilizado como 0 por construcao (o decoder conjunto nao altera time/plano).",
            "Plan site nao existe no stream; util_plan_site do Utility e usado quando disponivel.",
        ],
    }

    # ------------------------------------------------------------ escrita
    (out / "independent_decoder_metrics.json").write_text(json.dumps(indep, indent=2) + "\n", encoding="utf-8")
    (out / "joint_decoder_metrics.json").write_text(json.dumps(joint1, indent=2) + "\n", encoding="utf-8")
    (out / "decoder_comparison.json").write_text(json.dumps(comparison, indent=2) + "\n", encoding="utf-8")
    (out / "sector_spot_topk_analysis.json").write_text(json.dumps(topk, indent=2) + "\n", encoding="utf-8")
    (out / "mid_spot_bias_root_cause.json").write_text(json.dumps(mid_bias, indent=2) + "\n", encoding="utf-8")
    (out / "joint_threshold_grid_simulation.json").write_text(json.dumps(grid, indent=2) + "\n", encoding="utf-8")
    (out / "findings.json").write_text(json.dumps(findings, indent=2) + "\n", encoding="utf-8")

    with (out / "joint_decoder_shadow_telemetry.jsonl").open("w", encoding="utf-8") as f:
        for s in samples:
            d = decode_joint(s, 1.0, 1.0)
            rec = {
                "run_id": s.get("run_id"),
                "runtime_round_instance_id": s.get("runtime_round_instance_id"),
                "bot_slot": s.get("bot_slot"),
                "tick": s.get("tick"),
                "role": s.get("role"),
                "utility_sector": s.get("utility_sector"),
                "independent_sector": s.get("neural_sector"),
                "independent_spot": s.get("neural_spot"),
                "independent_pair_compatible": s.get("independent_pair_compatible"),
                "joint_success": d["success"],
                "joint_reason": d["reason"],
                "joint_sector": (d["selected"] or {}).get("canonical_sector"),
                "joint_spot": spot_ids[d["selected"]["spot_index"]] if d["success"] else None,
                "joint_sector_probability": (d["selected"] or {}).get("sector_probability"),
                "joint_spot_probability": (d["selected"] or {}).get("spot_probability"),
                "joint_score": d["joint_score"],
                "joint_margin": d["joint_margin"],
                "eligible_candidate_count": d["eligible_mask_count"],
                "coherent_by_construction": d["success"],
                "authority": "NONE",
            }
            f.write(json.dumps(rec, ensure_ascii=False) + "\n")

    print(f"ANALYSIS_2B104 verdict={verdict}")
    print(f"  samples={len(samples)} rounds={indep['rounds_covered']}")
    print(f"  independent mismatch={indep['mismatch_sector_spot_fraction']} ({indep['mismatch_sector_spot_pct']}%)")
    print(f"  joint success={joint1['joint_success_fraction']} mismatch={joint1['mismatch_sector_spot']} mid_share={joint1['mid_share']}")
    print(f"  joint spot_diversity={joint1['spot_diversity']}")
    print(f"  topk={topk['classification_counts']}")
    print(f"  grid accepted={accepted}/{grid['combinations']} per_decoder={grid['per_decoder']}")
    print(f"  python_runtime_agreement={agreement['fraction']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
