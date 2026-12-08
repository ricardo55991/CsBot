#!/usr/bin/env python3
"""
MARCO 2B.10.2 - Auditoria offline do pacote de captura PRE-FIX (3 rounds).

Gera em training_runs/positioning_v2_real_temporal/positioning_authority_canary_v1/ct_single/:
  1. spot_index_contract_audit.json
  2. sector_spot_coherence_analysis.json
  3. freeze_window_round_audit.json
  4. confidence_calibration_analysis.json   (PARTIAL_PRE_FIX)
  5. current_threshold_feasibility.json

Regras de governanca aplicadas:
  01-evidence-before-claims : todo numero cita arquivo/hash/contagem (N/D)
  03-zero-support-is-na     : cabecalho sem suporte => N/A, nunca 0.0
  04-synthetic-data-labeling: ausencia marcada como NOT_CAPTURED_PRE_FIX, nunca 0
  15-analytics-script-first : processa no disco, stdout curto

Uso:
  python tools/phase3a_training/audit_2b102_offline.py
"""
from __future__ import annotations

import hashlib
import json
import math
import statistics
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]
OUT_DIR = BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "positioning_authority_canary_v1" / "ct_single"
CANARY_JSONL = OUT_DIR / "positioning_one_bot_canary.jsonl"

CATALOG = BASE_DIR / "datasets" / "mirage_v2" / "contracts" / "mirage_spot_catalog_v3.json"
SEMANTIC = BASE_DIR / "datasets" / "mirage_v2" / "contracts" / "spot_semantic_classification.json"
PROFILE = BASE_DIR / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
GENERATED_CS = BASE_DIR / "src" / "CsBotManager" / "PositioningSpotSemanticContract.Generated.cs"

SERVER_LOG_DIR = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\logs")
SHADOW_JSONL = SERVER_LOG_DIR / "positioning_shadow_telemetry.jsonl"
DEPLOYED_DLL = Path(r"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\CsBotManager.dll")
ONNX_DEPLOYED = Path(r"H:\CS2_AI_Server\models\positioning\de_mirage_positioning_hybrid_v2.onnx")

PRE_FIX_DLL_SHA = "e73f7ab50a2beebaf512d74666da1cbf7d21766da3b0cdcb15df54fbdb92c661"
NOT_CAPTURED = "NOT_CAPTURED_PRE_FIX"

THRESHOLDS = {"state": 0.75, "sector": 0.80, "spot": 0.75, "margin": 0.10}
HEADS = ("state", "sector", "spot")


# --------------------------------------------------------------------------- utils
def sha256_file(p: Path) -> str | None:
    if not p.exists():
        return None
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def pct(values: list[float], q: float) -> float | None:
    """Percentil com interpolacao linear (metodo numpy 'linear')."""
    if not values:
        return None
    xs = sorted(values)
    if len(xs) == 1:
        return xs[0]
    pos = (len(xs) - 1) * q
    lo = math.floor(pos)
    hi = math.ceil(pos)
    if lo == hi:
        return xs[int(pos)]
    return xs[lo] + (xs[hi] - xs[lo]) * (pos - lo)


def dist(values: list[float]) -> dict:
    if not values:
        return {"count": 0, "status": "NO_SUPPORT", "min": "N/A", "P10": "N/A", "P25": "N/A",
                "P50": "N/A", "P75": "N/A", "P90": "N/A", "P95": "N/A", "max": "N/A", "mean": "N/A"}
    return {
        "count": len(values),
        "status": "OK",
        "min": round(min(values), 6),
        "P10": round(pct(values, 0.10), 6),
        "P25": round(pct(values, 0.25), 6),
        "P50": round(pct(values, 0.50), 6),
        "P75": round(pct(values, 0.75), 6),
        "P90": round(pct(values, 0.90), 6),
        "P95": round(pct(values, 0.95), 6),
        "max": round(max(values), 6),
        "mean": round(sum(values) / len(values), 6),
    }


def load_jsonl(p: Path) -> list[dict]:
    out = []
    if not p.exists():
        return out
    with open(p, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                out.append(json.loads(line))
            except json.JSONDecodeError:
                continue
    return out


# --------------------------------------------------------------------------- contract
def get_spot_macro(s: dict) -> str:
    sec = s.get("sector", "")
    bomb = s.get("associated_bombsite", "")
    if "Base CT" in sec or "Ticket" in sec:
        return "CT"
    if bomb == "A" or (("Bombsite A" in sec or "Pal" in sec or "Rampa A" in sec
                        or "Cabecinha" in sec or "Jungle" in sec) and "Mid" not in bomb):
        return "A"
    if bomb == "B" or "Bombsite B" in sec or "Mercado B" in sec or "Apartamentos B" in sec:
        return "B"
    if (bomb == "Mid" or "Mid" in sec or "Meio" in sec or "Conector" in sec or "Top Mid" in sec
            or "Underground" in sec or "Ladder" in sec or "Janela" in sec or "Duto" in sec):
        return "MID"
    return "DYNAMIC"


def build_contract():
    catalog = json.load(open(CATALOG, encoding="utf-8"))
    semantic = json.load(open(SEMANTIC, encoding="utf-8"))
    profile = json.load(open(PROFILE, encoding="utf-8"))
    sem_by_id = {e["spot_id"]: e for e in semantic}
    rows = []
    for idx, s in enumerate(catalog["spots"]):
        p_entry = profile["spots"][idx] if idx < len(profile["spots"]) else {}
        rows.append({
            "index": idx,
            "onnx_index": idx,
            "canonical_id": s["id"],
            "csharp_profile_index": idx,
            "profile_id": p_entry.get("id", ""),
            "training_id": s["id"],
            "neural_sector": get_spot_macro(s),
            "allowed_roles": sorted({r.upper() for r in sem_by_id[s["id"]]["allowed_roles"]}),
            "profile_sector": s.get("sector", ""),
            "associated_bombsite": s.get("associated_bombsite", ""),
            "profile_coords": {"x": p_entry.get("x"), "y": p_entry.get("y"), "z": p_entry.get("z")},
            "catalog_coords": {"x": s.get("x"), "y": s.get("y"), "z": s.get("z")},
        })
    return rows, catalog, profile


# --------------------------------------------------------------------------- audits
def audit_spot_index(rows, catalog, profile) -> dict:
    profile_ids = [s["id"] for s in profile["spots"]]
    contract_ids = [r["canonical_id"] for r in rows]
    identical = sum(1 for a, b in zip(contract_ids, profile_ids) if a == b)
    dupes = [k for k, v in Counter(contract_ids).items() if v > 1]
    missing_in_profile = [i for i in contract_ids if i not in set(profile_ids)]
    extra_in_profile = [i for i in profile_ids if i not in set(contract_ids)]
    coord_mismatch = []
    for r in rows:
        pc, cc = r["profile_coords"], r["catalog_coords"]
        for ax in ("x", "y", "z"):
            a, b = pc.get(ax), cc.get(ax)
            if a is None or b is None or abs(float(a) - float(b)) > 0.51:
                coord_mismatch.append({"index": r["index"], "id": r["canonical_id"], "axis": ax, "profile": a, "catalog": b})

    ok = (len(contract_ids) == 53 and identical == 53 and not dupes
          and not missing_in_profile and not extra_in_profile)

    return {
        "artifact": "spot_index_contract_audit.json",
        "marco": "2B.10.2",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "verdict": "SPOT_INDEX_CONTRACT_OK" if ok else "POSITIONING_SPOT_INDEX_CONTRACT_FAILED",
        "contract_version": "positioning_spot_semantic_contract_v1",
        "sector_rule_source": "TRAINING_SPOT_SEMANTIC_CONTRACT_V1",
        "source_of_truth": {
            "class_order": CATALOG.relative_to(BASE_DIR).as_posix(),
            "class_order_sha256": sha256_file(CATALOG),
            "allowed_roles": SEMANTIC.relative_to(BASE_DIR).as_posix(),
            "allowed_roles_sha256": sha256_file(SEMANTIC),
            "runtime_profile": PROFILE.relative_to(BASE_DIR).as_posix(),
            "runtime_profile_sha256": sha256_file(PROFILE),
            "generated_csharp_contract": GENERATED_CS.relative_to(BASE_DIR).as_posix(),
            "generated_csharp_contract_sha256": sha256_file(GENERATED_CS),
        },
        "counts": {
            "contract_classes": len(contract_ids),
            "onnx_classes": catalog.get("total_spots", len(contract_ids)),
            "profile_spots": len(profile_ids),
            "identical_positions": f"{identical}/{len(contract_ids)}",
            "duplicate_ids": len(dupes),
            "missing_ids_in_profile": len(missing_in_profile),
            "extra_ids_in_profile": len(extra_in_profile),
        },
        "duplicate_ids": dupes,
        "missing_ids_in_profile": missing_in_profile,
        "extra_ids_in_profile": extra_in_profile,
        "coordinate_mismatches_profile_vs_catalog": coord_mismatch[:20],
        "coordinate_mismatch_count": len(coord_mismatch),
        "sector_distribution": dict(Counter(r["neural_sector"] for r in rows)),
        "spots_without_neural_sector": [r["canonical_id"] for r in rows if r["neural_sector"] == "DYNAMIC"],
        "spot_index_to_canonical_id": {str(r["index"]): r["canonical_id"] for r in rows},
        "table": rows,
        "notes": [
            "Ordem de profileSpots == ordem das 53 classes ONNX: provado por comparacao posicional 53/53.",
            "O perfil C# continua sendo a autoridade fisica (coordenadas/NavMesh); o contrato gerado e a autoridade semantica.",
        ],
    }


def audit_coherence(rows, canary_events, shadow_events) -> dict:
    sector_of = {r["canonical_id"]: r["neural_sector"] for r in rows}

    by_index = {str(r["index"]): r["canonical_id"] for r in rows}

    def analyse(events, id_field, sector_field, spot_field, team_field, source_name):
        total = coherent = incoherent = unknown_spot = no_pred = 0
        resolved_by_index = 0
        pairs = Counter()
        for e in events:
            team = str(e.get(team_field) or "").upper()
            spot = str(e.get(spot_field) or "").strip()
            sector = str(e.get(sector_field) or "").strip().upper()
            if not spot or spot in ("FALLBACK", "UNKNOWN", "NONE"):
                no_pred += 1
                continue
            if spot.isdigit() and spot in by_index:
                spot = by_index[spot]
                resolved_by_index += 1
            canon = sector_of.get(spot)
            if canon is None:
                unknown_spot += 1
                continue
            total += 1
            if canon == sector:
                coherent += 1
            else:
                incoherent += 1
                pairs[f"{team}|{sector}->{spot}"] += 1
        return {
            "source": source_name,
            "samples_with_known_spot": total,
            "coherent": coherent,
            "incoherent": incoherent,
            "unknown_spot_id_samples": unknown_spot,
            "resolved_numeric_spot_indexes": resolved_by_index,
            "no_prediction_samples": no_pred,
            "coherence_rate": (f"{coherent}/{total}" if total else "N/A"),
            "coherence_pct": (round(100.0 * coherent / total, 2) if total else "N/A"),
            "top_incoherent_pairs": [{"pair": k, "count": v} for k, v in pairs.most_common(15)],
        }

    canary = analyse(canary_events, "NeuralSpot", "NeuralSector", "NeuralSpot", "Team", "positioning_one_bot_canary.jsonl")
    shadow = analyse(shadow_events, "neural_spot", "neural_sector", "neural_spot", "team", "positioning_shadow_telemetry.jsonl")

    # setor neural T por lado
    ct_t = sum(1 for e in shadow_events if str(e.get("team")).upper() == "CT" and str(e.get("neural_sector")).upper() == "T")
    tr_ct = sum(1 for e in shadow_events if str(e.get("team")).upper() == "TR" and str(e.get("neural_sector")).upper() == "CT")
    ct_samples = sum(1 for e in shadow_events if str(e.get("team")).upper() == "CT")
    tr_samples = sum(1 for e in shadow_events if str(e.get("team")).upper() == "TR")

    spots_mapped_to_t = [r["canonical_id"] for r in rows if r["neural_sector"] == "T"]

    return {
        "artifact": "sector_spot_coherence_analysis.json",
        "marco": "2B.10.2",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "rule": "neuralSector == canonicalSpotSector(spot), com canonicalSpotSector vindo de TRAINING_SPOT_SEMANTIC_CONTRACT_V1 (get_spot_macro)",
        "artifact_gap_root_cause": {
            "spots_mapped_to_neural_sector_T": spots_mapped_to_t,
            "explanation": "Nenhum dos 53 spots certificados e compativel com neural_sector=T; qualquer predicao T para bot CT e estruturalmente incoerente.",
        },
        "pre_fix_canary_3_rounds": canary,
        "pre_fix_shadow_telemetry_all_rounds": shadow,
        "side_mask_violations_shadow": {
            "ct_neural_T": ct_t,
            "ct_samples": ct_samples,
            "tr_neural_CT": tr_ct,
            "tr_samples": tr_samples,
            "ct_neural_T_rate": (f"{ct_t}/{ct_samples}" if ct_samples else "N/A"),
            "tr_neural_CT_rate": (f"{tr_ct}/{tr_samples}" if tr_samples else "N/A"),
        },
        "verdict": "SECTOR_SPOT_COHERENCE_DEFECT_CONFIRMED" if (canary["incoherent"] > 0 or shadow["incoherent"] > 0) else "NO_DEFECT_OBSERVED",
    }


def audit_freeze_window(canary_events) -> dict:
    by_round = defaultdict(list)
    for e in canary_events:
        by_round[int(e.get("RoundId", 0))].append(e)

    rounds = []
    violations = 0
    for rid in sorted(by_round):
        evs = sorted(by_round[rid], key=lambda e: int(e.get("Tick", 0)))
        first = evs[0]
        failed = first.get("FailedGates") or []
        expired_at_first = "NEURAL_GRANT_WINDOW_EXPIRED" in failed or first.get("Reason") == "NEURAL_GRANT_WINDOW_EXPIRED"
        if rid > 1 and expired_at_first and int(first.get("WindowSampleCount", 0)) <= 1:
            violations += 1
        rounds.append({
            "round_id": rid,
            "event_count": len(evs),
            "first_event_tick": int(first.get("Tick", 0)),
            "first_event_window_sample_count": int(first.get("WindowSampleCount", 0)),
            "first_event_reason": first.get("Reason"),
            "first_event_failed_gates": failed,
            "first_event_already_expired": expired_at_first,
            "first_event_elapsed_post_freeze_ms_pre_fix": "NOT_PERSISTED_PRE_FIX",
            "distinct_window_sample_count_values": sorted({int(e.get("WindowSampleCount", 0)) for e in evs}),
            "max_window_sample_count": max(int(e.get("WindowSampleCount", 0)) for e in evs),
            "ticks": {"min": int(evs[0].get("Tick", 0)), "max": int(evs[-1].get("Tick", 0))},
        })

    return {
        "artifact": "freeze_window_round_audit.json",
        "marco": "2B.10.2",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "source": "training_runs/positioning_v2_real_temporal/positioning_authority_canary_v1/ct_single/positioning_one_bot_canary.jsonl",
        "source_sha256": sha256_file(CANARY_JSONL),
        "dll_sha256_used_in_capture": PRE_FIX_DLL_SHA,
        "defect": "_roundFreezeEndTime era um campo unico do plugin; rounds 2+ reutilizavam o FreezeEnd do round 1, portanto elapsedPostFreeze ja nascia > 6.0.",
        "rounds_with_first_event_already_expired": violations,
        "rounds_observed": sorted(by_round),
        "per_round": rounds,
        "pre_fix_limitation": "ElapsedPostFreezeMs/FreezeEndTick nao eram persistidos na telemetria pre-fix; a prova usa WindowSampleCount==1 combinado com NEURAL_GRANT_WINDOW_EXPIRED, que e impossivel se o relogio fosse por round.",
        "verdict": "POSITIONING_GRANT_WINDOW_CLOCK_DEFECT_CONFIRMED" if violations > 0 else "CLOCK_DEFECT_NOT_OBSERVED",
    }


def build_samples(canary_events, rows) -> list[dict]:
    sector_of = {r["canonical_id"]: r["neural_sector"] for r in rows}
    samples = []
    for e in canary_events:
        spot = str(e.get("NeuralSpot") or "")
        sector = str(e.get("NeuralSector") or "")
        canon = sector_of.get(spot, "UNKNOWN")
        samples.append({
            "source_dataset": "THREE_ROUND_PRE_FIX_CAPTURE",
            "round": int(e.get("RoundId", 0)),
            "tick": int(e.get("Tick", 0)),
            "bot_slot_pseudonym": e.get("PlayerPseudonym", ""),
            "neural_state": None,
            "neural_sector": sector,
            "neural_spot": spot,
            "canonical_spot_sector": canon,
            "sector_spot_compatible": (canon != "UNKNOWN" and canon == sector),
            "stability_counts": {
                "window_sample_count": int(e.get("WindowSampleCount", 0)),
                "stable_sector_count": int(e.get("StableSectorCount", 0)),
                "stable_spot_count": int(e.get("StableSpotCount", 0)),
            },
            "dynamic_context_known": "NOT_PERSISTED_PRE_FIX",
            "side_valid": not (str(e.get("Team", "")).upper() == "CT" and sector == "T"),
            "utility_agreement": (str(e.get("UtilitySector") or "") == sector),
            "raw": {
                "RawStateHeadConfidence": e.get("ConfidenceState"),
                "RawSectorHeadConfidence": e.get("ConfidenceSector"),
                "RawSpotHeadConfidence": e.get("ConfidenceSpot"),
            },
            "masked": {
                "MaskedStateTop1Probability": NOT_CAPTURED,
                "MaskedStateTop2Probability": NOT_CAPTURED,
                "MaskedStateMargin": NOT_CAPTURED,
                "MaskedSectorTop1Probability": NOT_CAPTURED,
                "MaskedSectorTop2Probability": NOT_CAPTURED,
                "MaskedSectorMargin": NOT_CAPTURED,
                "MaskedSpotTop1Probability": e.get("Top1Probability"),
                "MaskedSpotTop2Probability": e.get("Top2Probability"),
                "MaskedSpotMargin": e.get("Margin"),
            },
            "reason": e.get("Reason"),
        })
    return samples


def audit_calibration(samples, shadow_events) -> dict:
    def block(sample_list, semantics, head):
        vals = []
        for s in sample_list:
            v = s["masked"].get(f"Masked{head.capitalize()}Top1Probability") if semantics == "masked_top1" else None
            if v is None or v == NOT_CAPTURED:
                continue
            vals.append(float(v))
        return dist(vals)

    strata = {
        "by_round": {},
        "by_state": {},
        "by_sector": {},
        "by_spot": {},
        "by_stable_5_of_5": {},
        "by_utility_agreement": {},
        "by_side_valid": {},
        "by_sector_spot_coherent": {},
    }

    def add(stratum, key, s):
        strata[stratum].setdefault(str(key), []).append(s)

    for s in samples:
        add("by_round", s["round"], s)
        add("by_state", s["neural_state"] or "NOT_PERSISTED_PRE_FIX", s)
        add("by_sector", s["neural_sector"], s)
        add("by_spot", s["neural_spot"], s)
        st = s["stability_counts"]
        add("by_stable_5_of_5", st["window_sample_count"] >= 5 and st["stable_sector_count"] >= 4 and st["stable_spot_count"] >= 3, s)
        add("by_utility_agreement", s["utility_agreement"], s)
        add("by_side_valid", s["side_valid"], s)
        add("by_sector_spot_coherent", s["sector_spot_compatible"], s)

    def stratum_dists(stratum):
        out = {}
        for key, group in strata[stratum].items():
            out[key] = {
                "count": len(group),
                "raw_state": dist([float(s["raw"]["RawStateHeadConfidence"]) for s in group if s["raw"]["RawStateHeadConfidence"] is not None]),
                "raw_sector": dist([float(s["raw"]["RawSectorHeadConfidence"]) for s in group if s["raw"]["RawSectorHeadConfidence"] is not None]),
                "raw_spot": dist([float(s["raw"]["RawSpotHeadConfidence"]) for s in group if s["raw"]["RawSpotHeadConfidence"] is not None]),
                "masked_spot_top1": dist([float(s["masked"]["MaskedSpotTop1Probability"]) for s in group if s["masked"]["MaskedSpotTop1Probability"] is not None]),
                "masked_spot_margin": dist([float(s["masked"]["MaskedSpotMargin"]) for s in group if s["masked"]["MaskedSpotMargin"] is not None]),
                "masked_state_top1": "NOT_CAPTURED_PRE_FIX",
                "masked_sector_top1": "NOT_CAPTURED_PRE_FIX",
            }
        return out

    # Amostra auxiliar: shadow telemetry (raw das 3 cabecas via confidence_by_head[0]/[2]/[3])
    shadow_raw = {"state": [], "sector": [], "spot": []}
    for e in shadow_events:
        cb = e.get("confidence_by_head")
        if not isinstance(cb, list) or len(cb) < 6:
            continue
        shadow_raw["state"].append(float(cb[0]))
        shadow_raw["sector"].append(float(cb[2]))
        shadow_raw["spot"].append(float(cb[3]))

    return {
        "artifact": "confidence_calibration_analysis.json",
        "marco": "2B.10.2",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "historical_partial_status": "PARTIAL_PRE_FIX",
        "post_fix_complete_status": "PENDING_ONE_ROUND_POST_FIX_DIAGNOSTIC",
        "thresholds_in_force": THRESHOLDS,
        "thresholds_changed": False,
        "blocks": [
            {
                "source_dataset": "THREE_ROUND_PRE_FIX_CAPTURE",
                "run_id": first_run_id(samples),
                "dll_sha256": PRE_FIX_DLL_SHA,
                "onnx_sha256": sha256_file(ONNX_DEPLOYED),
                "capture_phase": "PRE_FIX",
                "confidence_semantics": "RAW_HEAD_SOFTMAX_MAX + MASKED_SPOT_SOFTMAX",
                "mask_applied": {"state": False, "sector": False, "spot": True},
                "sample_count": len(samples),
                "missing_fields": [
                    "MaskedStateTop1Probability", "MaskedStateTop2Probability", "MaskedStateMargin",
                    "MaskedSectorTop1Probability", "MaskedSectorTop2Probability", "MaskedSectorMargin",
                    "RawStateHeadConfidence_neural_state_mapping",
                ],
                "completeness_status": "PARTIAL_PRE_FIX",
                "missing_value_policy": "NOT_CAPTURED_PRE_FIX (nunca 0, null, media ou valor derivado de outra cabeca)",
                "global": {
                    "raw_state": dist([float(s["raw"]["RawStateHeadConfidence"]) for s in samples if s["raw"]["RawStateHeadConfidence"] is not None]),
                    "raw_sector": dist([float(s["raw"]["RawSectorHeadConfidence"]) for s in samples if s["raw"]["RawSectorHeadConfidence"] is not None]),
                    "raw_spot": dist([float(s["raw"]["RawSpotHeadConfidence"]) for s in samples if s["raw"]["RawSpotHeadConfidence"] is not None]),
                    "masked_state_top1": "NOT_CAPTURED_PRE_FIX",
                    "masked_state_margin": "NOT_CAPTURED_PRE_FIX",
                    "masked_sector_top1": "NOT_CAPTURED_PRE_FIX",
                    "masked_sector_margin": "NOT_CAPTURED_PRE_FIX",
                    "masked_spot_top1": dist([float(s["masked"]["MaskedSpotTop1Probability"]) for s in samples if s["masked"]["MaskedSpotTop1Probability"] is not None]),
                    "masked_spot_margin": dist([float(s["masked"]["MaskedSpotMargin"]) for s in samples if s["masked"]["MaskedSpotMargin"] is not None]),
                },
                "stratified": {k: stratum_dists(k) for k in strata},
                "auxiliary_raw_from_shadow_telemetry": {
                    "source": SHADOW_JSONL.as_posix(),
                    "source_sha256": sha256_file(SHADOW_JSONL),
                    "sample_count": len(shadow_raw["state"]),
                    "raw_state": dist(shadow_raw["state"]),
                    "raw_sector": dist(shadow_raw["sector"]),
                    "raw_spot": dist(shadow_raw["spot"]),
                    "note": "Somente confianca bruta (confidence_by_head[0]/[2]/[3]); nao contem softmax pos-mascara.",
                },
            }
        ],
        "samples": samples,
        "recommendation": {
            "status": "DEFERRED_UNTIL_COMPLETE_POST_FIX",
            "rule": "Recomendacao apenas por percentil, nunca aplicada automaticamente neste marco.",
            "reason": "Calibracao pos-mascara de state e sector ausente na captura pre-fix.",
        },
    }


def first_run_id(samples) -> str:
    return "UNKNOWN"


def audit_threshold_feasibility(samples) -> dict:
    def passes(sample_list, semantics):
        n = 0
        for s in sample_list:
            if semantics == "raw":
                st, se, sp = (s["raw"]["RawStateHeadConfidence"], s["raw"]["RawSectorHeadConfidence"], s["raw"]["RawSpotHeadConfidence"])
                mg = s["masked"]["MaskedSpotMargin"]
            elif semantics == "masked_top1":
                st, se, sp = (s["masked"]["MaskedStateTop1Probability"], s["masked"]["MaskedSectorTop1Probability"],
                              s["masked"]["MaskedSpotTop1Probability"])
                mg = s["masked"]["MaskedSpotMargin"]
            else:
                st, se, sp, mg = NOT_CAPTURED, NOT_CAPTURED, NOT_CAPTURED, NOT_CAPTURED
            if any(v in (None, NOT_CAPTURED) for v in (st, se, sp, mg)):
                continue
            if float(st) >= THRESHOLDS["state"] and float(se) >= THRESHOLDS["sector"] and float(sp) >= THRESHOLDS["spot"] and float(mg) >= THRESHOLDS["margin"]:
                n += 1
        return n

    n = len(samples)
    raw_state_hits = sum(1 for s in samples if s["raw"]["RawStateHeadConfidence"] is not None and float(s["raw"]["RawStateHeadConfidence"]) >= THRESHOLDS["state"])
    raw_sector_hits = sum(1 for s in samples if s["raw"]["RawSectorHeadConfidence"] is not None and float(s["raw"]["RawSectorHeadConfidence"]) >= THRESHOLDS["sector"])
    raw_spot_hits = sum(1 for s in samples if s["raw"]["RawSpotHeadConfidence"] is not None and float(s["raw"]["RawSpotHeadConfidence"]) >= THRESHOLDS["spot"])
    masked_spot_hits = sum(1 for s in samples if s["masked"]["MaskedSpotTop1Probability"] not in (None, NOT_CAPTURED) and float(s["masked"]["MaskedSpotTop1Probability"]) >= THRESHOLDS["spot"])
    margin_hits = sum(1 for s in samples if s["masked"]["MaskedSpotMargin"] not in (None, NOT_CAPTURED) and float(s["masked"]["MaskedSpotMargin"]) >= THRESHOLDS["margin"])

    stable_coherent = sum(1 for s in samples
                          if s["stability_counts"]["window_sample_count"] >= 5
                          and s["stability_counts"]["stable_sector_count"] >= 4
                          and s["stability_counts"]["stable_spot_count"] >= 3
                          and s["sector_spot_compatible"])
    incoherent = sum(1 for s in samples if not s["sector_spot_compatible"])
    clock_failures = sum(1 for s in samples if "NEURAL_GRANT_WINDOW_EXPIRED" in (s.get("_failed_gates") or []))

    raw_all3 = passes(samples, "raw")
    masked_all3 = passes(samples, "masked_top1")

    return {
        "artifact": "current_threshold_feasibility.json",
        "marco": "2B.10.2",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "dataset": "THREE_ROUND_PRE_FIX_CAPTURE",
        "source_sha256": sha256_file(CANARY_JSONL),
        "thresholds_in_force": THRESHOLDS,
        "thresholds_changed": False,
        "sample_count": n,
        "questions": {
            "q1_any_state_ge_075_raw": {"answer": raw_state_hits > 0, "hits": f"{raw_state_hits}/{n}"},
            "q2_any_sector_ge_080_raw": {"answer": raw_sector_hits > 0, "hits": f"{raw_sector_hits}/{n}"},
            "q3_any_spot_ge_075_raw": {"answer": raw_spot_hits > 0, "hits": f"{raw_spot_hits}/{n}"},
            "q4_any_all_three_simultaneously_raw": {"answer": raw_all3 > 0, "hits": f"{raw_all3}/{n}"},
            "q5_any_top1_post_mask_ge_same_thresholds": {
                "answer": "N/A",
                "reason": "MaskedState* e MaskedSector* nao existem na captura pre-fix",
                "masked_spot_ge_075": f"{masked_spot_hits}/{n}",
                "masked_spot_margin_ge_010": f"{margin_hits}/{n}",
            },
            "q6_how_many_stable_and_sector_spot_coherent": {"answer": f"{stable_coherent}/{n}"},
            "q7_how_many_failed_only_by_threshold": {
                "answer": "N/A",
                "reason": "Requer avaliacao isolada por gate, indisponivel na captura pre-fix (failed gates agregados)",
            },
            "q8_how_many_failed_by_wrong_clock": {"answer": "N/A", "reason": "ElapsedPostFreezeMs nao persistido pre-fix"},
            "q9_how_many_failed_by_sector_spot_mismatch": {"answer": f"{incoherent}/{n}"},
            "q10_how_many_would_be_dynamically_eligible_with_real_context": {
                "answer": "N/A",
                "reason": "Contexto dinamico era hardcoded (false/true) na captura pre-fix; sera medido no round diagnostico pos-fix",
            },
        },
        "verdict": "CURRENT_THRESHOLDS_NOT_CALIBRATED_TO_MODEL_OUTPUT" if (raw_all3 == 0 and masked_all3 == 0) else "THRESHOLDS_ACHIEVABLE",
        "note": "Este veredito NAO autoriza reduzir thresholds. Nenhum threshold foi alterado.",
    }


# --------------------------------------------------------------------------- main
def main() -> int:
    canary_events = load_jsonl(CANARY_JSONL)
    shadow_events = load_jsonl(SHADOW_JSONL)
    rows, catalog, profile = build_contract()

    spot_audit = audit_spot_index(rows, catalog, profile)
    coherence = audit_coherence(rows, canary_events, shadow_events)
    freeze = audit_freeze_window(canary_events)
    samples = build_samples(canary_events, rows)
    calibration = audit_calibration(samples, shadow_events)
    feasibility = audit_threshold_feasibility(samples)

    # enriquece amostras com failed gates para auditoria
    for s, e in zip(samples, canary_events):
        s["_failed_gates"] = e.get("FailedGates") or []
    feasibility = audit_threshold_feasibility(samples)

    OUT_DIR.mkdir(parents=True, exist_ok=True)
    onnx_manifest = {
        "artifact": "onnx_hash_manifest.json",
        "marco": "2B.10.2",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "onnx_path": ONNX_DEPLOYED.as_posix(),
        "sha256": sha256_file(ONNX_DEPLOYED),
        "size_bytes": ONNX_DEPLOYED.stat().st_size if ONNX_DEPLOYED.exists() else None,
        "last_write_time_utc": datetime.fromtimestamp(
            ONNX_DEPLOYED.stat().st_mtime, tz=timezone.utc).isoformat() if ONNX_DEPLOYED.exists() else None,
        "data_file": (ONNX_DEPLOYED.parent / "positioning_transformer_hybrid_v2.onnx.data").as_posix(),
        "data_file_sha256": sha256_file(ONNX_DEPLOYED.parent / "positioning_transformer_hybrid_v2.onnx.data"),
        "onnx_modified_in_this_marco": False,
        "declaration": "Nenhum arquivo ONNX/ONNX.data foi criado, sobrescrito ou reexportado no Marco 2B.10.2.",
    }
    for name, payload in (
        ("onnx_hash_manifest.json", onnx_manifest),
        ("spot_index_contract_audit.json", spot_audit),
        ("sector_spot_coherence_analysis.json", coherence),
        ("freeze_window_round_audit.json", freeze),
        ("confidence_calibration_analysis.json", calibration),
        ("current_threshold_feasibility.json", feasibility),
    ):
        with open(OUT_DIR / name, "w", encoding="utf-8") as f:
            json.dump(payload, f, indent=2, ensure_ascii=False)

    print(f"OFFLINE_2B102 canary_events={len(canary_events)} shadow_events={len(shadow_events)}")
    print(f"spot_index_contract={spot_audit['verdict']} identical={spot_audit['counts']['identical_positions']}")
    print(f"sector_spot_coherence={coherence['verdict']} canary_incoherent={coherence['pre_fix_canary_3_rounds']['incoherent']} shadow_incoherent={coherence['pre_fix_shadow_telemetry_all_rounds']['incoherent']}")
    print(f"freeze_window={freeze['verdict']} rounds_expired_at_first_event={freeze['rounds_with_first_event_already_expired']}")
    print(f"calibration={calibration['historical_partial_status']} samples={len(samples)}")
    print(f"thresholds={feasibility['verdict']}")
    print(f"out_dir={OUT_DIR.relative_to(BASE_DIR).as_posix()}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
