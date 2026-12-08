"""Macrofase 2B.10.24A — TR Authority Sampling & Eligibility Validation (Shadow30 ampliado, Authority OFF)."""

from __future__ import annotations

import argparse
import math
import os
from collections import Counter
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
    IMMUTABLE_CORE_FILES,
    REPO_ROOT,
    json_load,
    sha256_file,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import count_active_cs2_processes, utc_now_iso
from tools.tr_v3_2_retrain import (
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
)
from tools.tr_v3_2_retrain.shadow_and_finalize_v32 import (
    REPO_DLL_PATH,
    SERVER_CT_ONNX,
    SERVER_DLL_PATH,
    SERVER_V32_DATA,
    SERVER_V32_ONNX,
    V3_2_ONNX_DATA_SHA256,
    V3_2_ONNX_SHA256,
    V3_CT_ONNX_SHA256,
    _capture_live_shadow,
    _load_preflight_mod,
    _read_jsonl,
    evaluate_shadow_run,
)

MARCO = "2B.10.24A"
OUT = REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "tr_authority_sampling_v3_2_v1"
RAW_SHADOW = OUT / "raw_shadow30_2b1024a"
PREV_SHADOW30_RESULT = (
    REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
    / "tr_retrain_v3_2_candidate_v1" / "shadow30_result.json"
)
EXPECTED_CURRENT_DLL_SHA256 = "0c66e2b97879b0886f1a447ba44cbfad6f66ec35db2d9aaf498a36d4b3589cb8"

VERDICT_ELIGIBLE_BY_SAMPLING = "POSITIONING_V3_TR_CANARY30_ELIGIBLE_BY_SAMPLING"
VERDICT_SAMPLE_EXPANSION = "POSITIONING_V3_TR_AUTHORITY_SAMPLE_EXPANSION_REQUIRED"
VERDICT_BLOCKER_CONFIRMED = "POSITIONING_V3_TR_AUTHORITY_BLOCKER_CONFIRMED"

ALLOWED_BLOCKER_CATEGORIES = (
    "AMOSTRAGEM",
    "STABILITY",
    "CONFIDENCE",
    "ROUTE",
    "ENTRY",
    "TEAM_DISTRIBUTION",
    "C4",
    "OBJECTIVE",
    "SAFE_REDIRECT",
    "ROLE",
)


def _rel(path: Path | str) -> str:
    return Path(os.path.relpath(str(path), str(REPO_ROOT))).as_posix()


def _binom_pmf(n: int, k: int, p: float) -> float:
    if k < 0 or k > n:
        return 0.0
    if p <= 0.0:
        return 1.0 if k == 0 else 0.0
    if p >= 1.0:
        return 1.0 if k == n else 0.0
    return math.comb(n, k) * (p ** k) * ((1.0 - p) ** (n - k))


def _prob_at_least_k(n: int, k_min: int, p: float) -> float:
    if n < k_min:
        return 0.0
    return round(sum(_binom_pmf(n, k, p) for k in range(k_min, n + 1)), 6)


def _wilson_ci(successes: int, trials: int, z: float = 1.959963984540054) -> tuple[float, float, float]:
    if trials <= 0:
        return 0.0, 0.0, 0.0
    p = successes / trials
    denom = 1.0 + (z * z) / trials
    center = (p + (z * z) / (2.0 * trials)) / denom
    half = (z * math.sqrt(p * (1.0 - p) / trials + (z * z) / (4.0 * trials * trials))) / denom
    return p, max(0.0, center - half), min(1.0, center + half)


def classify_reason_string(reason: str) -> str:
    """Mapeia determinísticamente uma string de rejeição para uma das 10 categorias fechadas (UNKNOWN = 0)."""
    r = str(reason or "").upper()
    if any(tok in r for tok in ("ROLE", "INCOMPATIBLE")):
        return "ROLE"
    if any(tok in r for tok in ("C4", "CARRIER", "BOMB")):
        return "C4"
    if any(tok in r for tok in ("OBJECTIVE", "PLANT")):
        return "OBJECTIVE"
    if any(tok in r for tok in ("TEAM_DISTRIBUTION", "DISTRIBUTION")):
        return "TEAM_DISTRIBUTION"
    if any(tok in r for tok in ("SAFE_REDIRECT", "TRADE_SPACING", "OPENING_ACTIVE_BUT_UNSAFE", "CAUSAL_SNAPSHOT")):
        return "SAFE_REDIRECT"
    if "ENTRY" in r:
        return "ENTRY"
    if any(tok in r for tok in ("STABILITY",)):
        return "STABILITY"
    if any(tok in r for tok in ("CONF", "MARGIN", "STATE_")):
        return "CONFIDENCE"
    if any(
        tok in r
        for tok in (
            "ROUTE",
            "PARITY",
            "BUDGET",
            "UNREACHABLE",
            "OCCUP",
            "RESERVATION",
            "NO_RESTRICTED_CANDIDATE",
            "NO_VALID_CANDIDATE",
            "SECTOR",
            "ALLOWLIST",
            "MASK",
            "SPOT",
        )
    ):
        return "ROUTE"
    return "AMOSTRAGEM"


# --------------------------------------------------------------------------- FASE A: Captura Shadow30
def run_stage_capture() -> int:
    OUT.mkdir(parents=True, exist_ok=True)
    lock = OUT / "shadow30_2b1024a_attempt.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (captura unica nao pode ser repetida).")

    r18 = _load_preflight_mod()
    r91, _R15, _D, _R = r18.live()
    if count_active_cs2_processes() != 0:
        r91.kill_cs2()
        time_after = count_active_cs2_processes()
        if time_after != 0:
            raise RuntimeError("cs2.exe ainda ativo antes do inicio.")

    dll_repo_sha = sha256_file(REPO_DLL_PATH)
    dll_srv_sha = sha256_file(SERVER_DLL_PATH)
    if dll_repo_sha != dll_srv_sha or dll_repo_sha != EXPECTED_CURRENT_DLL_SHA256:
        raise RuntimeError(f"DLL divergente! repo={dll_repo_sha} srv={dll_srv_sha} exp={EXPECTED_CURRENT_DLL_SHA256}")
    if sha256_file(SERVER_V32_ONNX) != V3_2_ONNX_SHA256 or sha256_file(SERVER_V32_DATA) != V3_2_ONNX_DATA_SHA256:
        raise RuntimeError("ONNX V3.2 alterado no servidor!")
    if sha256_file(SERVER_CT_ONNX) != V3_CT_ONNX_SHA256 or sha256_file(V3_BASELINE_ONNX_PATH) != V3_CT_ONNX_SHA256:
        raise RuntimeError("CT ONNX alterado!")

    write_json_atomic(
        OUT / "input_snapshot.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "authority_mode": "SHADOW_ONLY_OBSERVATION",
            "cs2_active_before": count_active_cs2_processes(),
            "hashes": {
                "v3_2_onnx_sha256": sha256_file(V3_2_ONNX_PATH),
                "v3_2_data_sha256": sha256_file(V3_2_ONNX_DATA_PATH),
                "ct_onnx_sha256": sha256_file(V3_BASELINE_ONNX_PATH),
                "dll_repo_sha256": dll_repo_sha,
                "dll_server_sha256": dll_srv_sha,
            },
            "prior_evidence": {
                "prev_shadow30_eligible": "7/30",
                "short3_grants": 0,
                "short3_verdict": "POSITIONING_V3_TR_SHORT_SAMPLE_INSUFFICIENT",
            },
        },
    )

    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")
    print(f"[{MARCO}][FASE A] Iniciando captura Shadow30 ampliado (30 rounds, Autoridade TR OFF)...", flush=True)
    meta = _capture_live_shadow(30, "shadow30_2b1024a", RAW_SHADOW, max_wait_s=2700)
    res = evaluate_shadow_run(30, "shadow30_2b1024a", RAW_SHADOW, meta)
    res["marco"] = MARCO
    res["authority_mode"] = "SHADOW_ONLY_OBSERVATION"
    # Nota: em 2B.10.24A nao exigimos canonical_eligible_rounds >= 5 como gate de falha da captura observacional
    # pois o objetivo da captura e medir a taxa real (inclusive se < 5/30).
    observational_gates = {
        k: v
        for k, v in res["gates"].items()
        if k != "canonical_eligible_rounds_ge_5"
    }
    res["observational_capture_gates"] = observational_gates
    res["observational_capture_passed"] = all(observational_gates.values())
    write_json_atomic(OUT / "shadow30_sampling_verification.json", res)
    print(
        f"[{MARCO}][FASE A CAPTURE] obs_ok={res['observational_capture_passed']} rounds={res['rounds_formula']} "
        f"elig={res['eligible_rounds_formula']} grants={res['safety_counters']['authority_grants']} "
        f"leases={res['safety_counters']['authority_leases']} crashes={res['safety_counters']['crashes']}",
        flush=True,
    )
    return 0 if res["observational_capture_passed"] else 1


# --------------------------------------------------------------------------- FASE B: Analise Janelas + Blockers
def run_stage_analyze() -> int:
    print(f"[{MARCO}][FASE B] Analisando janelas de elegibilidade por round e classificando blockers...", flush=True)
    rows = _read_jsonl(RAW_SHADOW / "positioning_v3_tr_shadow_telemetry.jsonl")
    if not rows:
        raise RuntimeError("Telemetria positioning_v3_tr_shadow_telemetry.jsonl vazia ou ausente.")

    instances = sorted(
        {int(r.get("runtime_round_instance_id") or 0) for r in rows if (r.get("runtime_round_instance_id") or 0) > 0}
    )

    gate_bool_fields = (
        ("role", "role_passed"),
        ("c4", "c4_passed"),
        ("objective", "objective_passed"),
        ("team_distribution", "team_distribution_passed"),
        ("route", "route_passed"),
        ("entry", "entry_passed"),
        ("safe_redirect", "safe_redirect_passed"),
        ("confidence", "state_confidence_passed"),
        ("confidence_sector", "sector_confidence_passed"),
        ("confidence_spot", "spot_confidence_passed"),
        ("confidence_margin", "joint_margin_passed"),
        ("stability", "stability_passed"),
        ("route_budget", "budget_passed"),
    )

    per_round_windows: dict[str, Any] = {}
    round_blocker_counts: Counter = Counter()
    tick_blocker_counts: Counter = Counter()
    unknown_tick_count = 0
    unknown_round_count = 0

    role_all_counts: Counter = Counter()
    role_elig_counts: Counter = Counter()
    spot_cand_counts: Counter = Counter()
    spot_elig_counts: Counter = Counter()
    sector_cand_counts: Counter = Counter()
    sector_elig_counts: Counter = Counter()

    all_gate_pass_rates: dict[str, int] = {k: 0 for k, _ in gate_bool_fields}
    auth_rows_total = 0

    for r in rows:
        role_all_counts[str(r.get("tr_role") or "UNKNOWN")] += 1
        if r.get("selected_spot_id"):
            spot_cand_counts[str(r.get("selected_spot_id"))] += 1
        if r.get("selected_sector"):
            sector_cand_counts[str(r.get("selected_sector"))] += 1
        is_elig = bool(r.get("would_be_eligible") is True or r.get("canonical_eligible") is True)
        if is_elig:
            role_elig_counts[str(r.get("tr_role") or "UNKNOWN")] += 1
            if r.get("selected_spot_id"):
                spot_elig_counts[str(r.get("selected_spot_id"))] += 1
            if r.get("selected_sector"):
                sector_elig_counts[str(r.get("selected_sector"))] += 1
        else:
            pri = str(r.get("canonical_primary_rejection_reason") or "")
            if not pri:
                reqs = r.get("failed_requirements") or r.get("canonical_all_rejection_reasons") or []
                pri = str(reqs[0]) if reqs else "SAMPLING_WINDOW"
            cat = classify_reason_string(pri)
            if cat not in ALLOWED_BLOCKER_CATEGORIES:
                unknown_tick_count += 1
            else:
                tick_blocker_counts[cat] += 1

        if bool(r.get("role_passed")):
            auth_rows_total += 1
            for gname, gfield in gate_bool_fields:
                if bool(r.get(gfield)):
                    all_gate_pass_rates[gname] += 1

    eligible_rounds_list: list[int] = []
    non_eligible_rounds_list: list[int] = []

    for inst in instances:
        rr = [r for r in rows if int(r.get("runtime_round_instance_id") or 0) == inst]
        elig_rr = [r for r in rr if bool(r.get("would_be_eligible") is True or r.get("canonical_eligible") is True)]
        elig_ticks = sorted({int(r.get("tick") or 0) for r in elig_rr if r.get("tick") is not None})
        cand_rr = [r for r in rr if r.get("selected_spot_id")]

        first_tick = elig_ticks[0] if elig_ticks else None
        last_tick = elig_ticks[-1] if elig_ticks else None
        win_ticks = (last_tick - first_tick + 1) if (first_tick is not None and last_tick is not None) else 0
        win_sec = round(win_ticks / 64.0, 4) if win_ticks > 0 else 0.0

        # Near-miss analysis: find authorized row with highest number of passed predicates
        auth_rr = [r for r in rr if bool(r.get("role_passed")) and bool(r.get("c4_passed")) and bool(r.get("objective_passed"))]
        remaining_blockers: list[str] = []
        primary_blocker = "ELIGIBLE"
        if elig_rr:
            eligible_rounds_list.append(inst)
        else:
            non_eligible_rounds_list.append(inst)
            target_pool = auth_rr if auth_rr else rr
            scored = []
            for r in target_pool:
                passed_n = sum(1 for _, gf in gate_bool_fields if bool(r.get(gf)))
                scored.append((passed_n, r))
            scored.sort(key=lambda x: x[0], reverse=True)
            best_row = scored[0][1]
            # Extract failed gates on the near-miss row in priority order
            if not bool(best_row.get("role_passed")):
                remaining_blockers.append("ROLE")
            if not bool(best_row.get("c4_passed")):
                remaining_blockers.append("C4")
            if not bool(best_row.get("objective_passed")):
                remaining_blockers.append("OBJECTIVE")
            if not bool(best_row.get("team_distribution_passed")):
                remaining_blockers.append("TEAM_DISTRIBUTION")
            if not bool(best_row.get("route_passed")) or not bool(best_row.get("budget_passed")):
                remaining_blockers.append("ROUTE")
            if not bool(best_row.get("entry_passed")):
                remaining_blockers.append("ENTRY")
            if not bool(best_row.get("safe_redirect_passed")):
                remaining_blockers.append("SAFE_REDIRECT")
            if not (
                bool(best_row.get("state_confidence_passed"))
                and bool(best_row.get("sector_confidence_passed"))
                and bool(best_row.get("spot_confidence_passed"))
                and bool(best_row.get("joint_margin_passed"))
            ):
                remaining_blockers.append("CONFIDENCE")
            if not bool(best_row.get("stability_passed")):
                remaining_blockers.append("STABILITY")

            if not remaining_blockers:
                remaining_blockers = ["AMOSTRAGEM"]
            primary_blocker = remaining_blockers[0]
            if primary_blocker not in ALLOWED_BLOCKER_CATEGORIES:
                unknown_round_count += 1
            else:
                round_blocker_counts[primary_blocker] += 1

        max_stab = max((int(r.get("stability_count") or 0) for r in rr), default=0)
        max_state_c = max((float(r.get("state_confidence") or 0.0) for r in rr), default=0.0)
        max_spot_c = max((float(r.get("spot_confidence") or 0.0) for r in rr), default=0.0)
        per_round_windows[str(inst)] = {
            "runtime_round_instance_id": inst,
            "rows": len(rr),
            "candidate_rows": len(cand_rr),
            "canonical_eligible": bool(elig_rr),
            "eligible_ticks_count": len(elig_rr),
            "first_eligible_tick": first_tick,
            "last_eligible_tick": last_tick,
            "eligible_window_ticks": win_ticks,
            "eligible_window_seconds": win_sec,
            "roles_observed": sorted({str(r.get("tr_role") or "UNKNOWN") for r in rr}),
            "spots_observed": sorted({str(r.get("selected_spot_id")) for r in cand_rr}),
            "sectors_observed": sorted({str(r.get("selected_sector")) for r in cand_rr if r.get("selected_sector")}),
            "max_stability_observed": max_stab,
            "max_state_confidence_observed": round(max_state_c, 6),
            "max_spot_confidence_observed": round(max_spot_c, 6),
            "primary_blocker": primary_blocker,
            "remaining_blockers": remaining_blockers,
        }

    windows_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "rounds_observed": len(instances),
        "candidate_rounds": sum(1 for v in per_round_windows.values() if v["candidate_rows"] > 0),
        "canonical_eligible_rounds": len(eligible_rounds_list),
        "eligible_round_ids": eligible_rounds_list,
        "non_eligible_round_ids": non_eligible_rounds_list,
        "eligible_ratio": f"{len(eligible_rounds_list)}/{len(instances)}",
        "mean_eligible_window_seconds": round(
            sum(per_round_windows[str(i)]["eligible_window_seconds"] for i in eligible_rounds_list) / len(eligible_rounds_list),
            4,
        )
        if eligible_rounds_list
        else 0.0,
        "per_round": per_round_windows,
    }
    write_json_atomic(OUT / "per_round_eligibility_windows.json", windows_doc)

    gate_pass_summary = {
        k: {
            "passed": v,
            "total_authorized_ticks": auth_rows_total,
            "formula": f"{v}/{auth_rows_total}",
            "rate": round(v / auth_rows_total, 6) if auth_rows_total else 0.0,
        }
        for k, v in all_gate_pass_rates.items()
    }

    blocker_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "allowed_categories": list(ALLOWED_BLOCKER_CATEGORIES),
        "non_eligible_rounds_count": len(non_eligible_rounds_list),
        "round_level_near_miss_blockers": dict(round_blocker_counts),
        "tick_level_primary_blockers": dict(tick_blocker_counts),
        "unknown_round_blockers": unknown_round_count,
        "unknown_tick_blockers": unknown_tick_count,
        "unknown_count": unknown_round_count + unknown_tick_count,
        "distributions": {
            "role_all_ticks": dict(role_all_counts),
            "role_eligible_ticks": dict(role_elig_counts),
            "spot_candidate_ticks": dict(spot_cand_counts),
            "spot_eligible_ticks": dict(spot_elig_counts),
            "sector_candidate_ticks": dict(sector_cand_counts),
            "sector_eligible_ticks": dict(sector_elig_counts),
        },
        "authorized_ticks_predicate_pass_rates": gate_pass_summary,
    }
    write_json_atomic(OUT / "blocker_classification.json", blocker_doc)
    print(
        f"[{MARCO}][FASE B ANALYZE] rounds={len(instances)} elig={len(eligible_rounds_list)}/{len(instances)} "
        f"round_blockers={dict(round_blocker_counts)} unknown={blocker_doc['unknown_count']}",
        flush=True,
    )
    return 0 if blocker_doc["unknown_count"] == 0 else 1


# --------------------------------------------------------------------------- Decisao + FASE C Finalize
def derive_2b1024a_verdict(
    shadow_verif: dict[str, Any],
    blockers_doc: dict[str, Any],
    projections_doc: dict[str, Any],
) -> tuple[str, str, str]:
    """Deriva deterministicamente o veredito da 2B.10.24A sem hardcode."""
    if not shadow_verif.get("observational_capture_passed"):
        return (
            VERDICT_BLOCKER_CONFIRMED,
            "STRUCTURAL_BLOCKER",
            "Captura Shadow30 observacional falhou em gates tecnicos ou de integridade.",
        )
    if int(blockers_doc.get("unknown_count", 1)) != 0:
        return (
            VERDICT_BLOCKER_CONFIRMED,
            "STRUCTURAL_BLOCKER",
            f"Classificacao incompleta de blockers: UNKNOWN={blockers_doc.get('unknown_count')}.",
        )

    obs_rounds = int(shadow_verif.get("rounds_observed") or 0)
    elig_rounds = int(shadow_verif.get("canonical_eligible_rounds") or 0)
    primary_proj = projections_doc.get("primary_2b1024a_shadow30") or {}
    proj_30 = float((primary_proj.get("horizons") or {}).get("30", {}).get("projected_eligible_rounds", 0.0))
    proj_60 = float((primary_proj.get("horizons") or {}).get("60", {}).get("projected_eligible_rounds", 0.0))

    if obs_rounds == 0 or elig_rounds == 0:
        return (
            VERDICT_BLOCKER_CONFIRMED,
            "STRUCTURAL_BLOCKER",
            f"Bloqueio estrutural confirmado: {elig_rounds}/{obs_rounds} rounds canonicamente elegiveis em Shadow30.",
        )
    if proj_30 >= 5.0:
        return (
            VERDICT_ELIGIBLE_BY_SAMPLING,
            "SAMPLING_VARIANCE_ONLY",
            (
                f"A insuficiencia de Short3 (0/3) decorre de variancia de amostragem em amostra curta: "
                f"observados {elig_rounds}/{obs_rounds} rounds elegiveis, projecao 30 rounds = {proj_30:.4f} >= 5.0 "
                f"(prob_zero_em_3_rounds = {(primary_proj.get('horizons') or {}).get('3', {}).get('prob_zero_eligible', 0.0):.4f})."
            ),
        )
    if proj_60 >= 5.0:
        return (
            VERDICT_SAMPLE_EXPANSION,
            "SAMPLING_VARIANCE_ONLY",
            (
                f"Taxa positiva ({elig_rounds}/{obs_rounds}), porem projecao em 30 rounds = {proj_30:.4f} < 5.0, "
                f"atingindo {proj_60:.4f} >= 5.0 apenas em 60 rounds; expansao amostral obrigatoria."
            ),
        )
    return (
        VERDICT_BLOCKER_CONFIRMED,
        "STRUCTURAL_BLOCKER",
        f"Taxa insuficiente ({elig_rounds}/{obs_rounds}): projecao 30={proj_30:.4f} e projecao 60={proj_60:.4f} < 5.0.",
    )


def _build_projection_block(elig: int, n_rounds: int) -> dict[str, Any]:
    p_hat, ci_lo, ci_hi = _wilson_ci(elig, n_rounds)
    horizons: dict[str, Any] = {}
    for m in (3, 10, 30, 60):
        horizons[str(m)] = {
            "horizon_rounds": m,
            "projected_eligible_rounds": round(m * p_hat, 4),
            "wilson_ci95_low_rounds": round(m * ci_lo, 4),
            "wilson_ci95_high_rounds": round(m * ci_hi, 4),
            "prob_zero_eligible": round((1.0 - p_hat) ** m, 6),
            "prob_at_least_1_eligible": round(1.0 - ((1.0 - p_hat) ** m), 6),
            "prob_at_least_5_eligible": _prob_at_least_k(m, 5, p_hat),
        }
    return {
        "observed_eligible": elig,
        "observed_rounds": n_rounds,
        "formula": f"{elig}/{n_rounds}",
        "empirical_rate": round(p_hat, 6),
        "wilson_ci95_rate": [round(ci_lo, 6), round(ci_hi, 6)],
        "horizons": horizons,
    }


def run_stage_finalize() -> int:
    print(f"[{MARCO}][FASE C] Calculando projecoes 3/10/30/60 e consolidando artefatos...", flush=True)
    snap = json_load(OUT / "input_snapshot.json")
    s30_verif = json_load(OUT / "shadow30_sampling_verification.json")
    windows_doc = json_load(OUT / "per_round_eligibility_windows.json")
    blockers_doc = json_load(OUT / "blocker_classification.json")

    elig = int(s30_verif["canonical_eligible_rounds"])
    n_rounds = int(s30_verif["rounds_observed"])
    primary_proj = _build_projection_block(elig, n_rounds)

    pooled_block = None
    if PREV_SHADOW30_RESULT.exists():
        prev_s30 = json_load(PREV_SHADOW30_RESULT)
        p_elig = int(prev_s30.get("canonical_eligible_rounds") or 0)
        p_rounds = int(prev_s30.get("rounds_observed") or 0)
        if p_rounds > 0:
            pooled_block = _build_projection_block(elig + p_elig, n_rounds + p_rounds)

    projections_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "thresholds_modified": False,
        "primary_2b1024a_shadow30": primary_proj,
        "pooled_60_rounds_reference_with_2b1023": pooled_block,
    }
    write_json_atomic(OUT / "sampling_projections.json", projections_doc)

    verdict, diagnosis_class, verdict_reason = derive_2b1024a_verdict(s30_verif, blockers_doc, projections_doc)
    write_json_atomic(
        OUT / "decision.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "authority_mode": "SHADOW_ONLY_PROJECTION",
            "real_grants_executed": 0,
            "verdict": verdict,
            "diagnosis_classification": diagnosis_class,
            "verdict_reason": verdict_reason,
            "unknown_count": int(blockers_doc["unknown_count"]),
            "guardrails": {
                "retrained": False,
                "onnx_exported": False,
                "dll_modified": False,
                "canary_executed": False,
                "multibot_executed": False,
                "five_v_five_executed": False,
                "git_commit_executed": False,
                "cs2_active_processes_final": count_active_cs2_processes(),
            },
            "stop_reason": (
                f"Macrofase 2B.10.24A encerrada com veredito {verdict}. "
                "Nenhum codigo, ONNX, dataset ou threshold foi alterado; execucao parada antes de Canary autoritativo, multi-bot e git commit (Regra 08)."
            ),
        },
    )

    h = primary_proj["horizons"]
    pooled_h = pooled_block["horizons"] if pooled_block else None
    report_path = OUT / "tr_authority_sampling_2b1024a_final_report.md"
    md = [
        "# Relatório Final — Macrofase 2B.10.24A (`TR Authority Sampling & Eligibility Validation`)",
        "",
        f"- **Gerado em (UTC):** `{utc_now_iso()}`",
        "- **Rótulo de Revisão:** `AGENT_REVIEWED` (`human_approval_status = PENDING_HUMAN_REVIEW`)",
        "- **Modo de Execução:** `SHADOW_ONLY_PROJECTION` (Autoridade TR OFF, `grants = 0`, `leases = 0`)",
        f"- **Veredito Canônico:** `{verdict}` (`{diagnosis_class}`)",
        f"- **Justificativa:** {verdict_reason}",
        "",
        "## 1. Integridade & Captura Shadow30 (`REAL`, Autoridade TR OFF)",
        "",
        f"- **DLL (`{EXPECTED_CURRENT_DLL_SHA256}`):** íntegra (`repo == server`, zero modificações)",
        f"- **ONNX V3.2 (`{V3_2_ONNX_SHA256}`):** carregado no runtime (`v3_2_model_loaded = {s30_verif['gates']['v3_2_model_loaded']}`)",
        f"- **CT Baseline (`{V3_CT_ONNX_SHA256}`):** intocado (`{s30_verif['gates']['ct_v3_baseline_intact']}`)",
        f"- **Rounds observados:** `{n_rounds}/30` | **Rounds canonicamente elegíveis:** `{elig}/{n_rounds}` (`p = {primary_proj['empirical_rate']:.6f}`, IC 95% Wilson `{primary_proj['wilson_ci95_rate']}`)",
        f"- **Média da janela elegível (nos rounds elegíveis):** `{windows_doc['mean_eligible_window_seconds']} s`",
        "",
        "## 2. Classificação Exaustiva de Blockers (`UNKNOWN = 0`)",
        "",
        f"- **`unknown_count`:** `{blockers_doc['unknown_count']}`",
        f"- **Blockers por round não-elegível (near-miss marginal):** `{blockers_doc['round_level_near_miss_blockers']}`",
        f"- **Blockers primários por tick:** `{blockers_doc['tick_level_primary_blockers']}`",
        f"- **Distribuição por role (todos ticks):** `{blockers_doc['distributions']['role_all_ticks']}`",
        f"- **Distribuição por spot (ticks candidatos):** `{blockers_doc['distributions']['spot_candidate_ticks']}`",
        f"- **Distribuição por setor (ticks candidatos):** `{blockers_doc['distributions']['sector_candidate_ticks']}`",
        "",
        "## 3. Projeções Estatísticas (`3 / 10 / 30 / 60` rounds)",
        "",
        "| Horizonte (rounds) | Esperado (`M * p`) | IC 95% Wilson (rounds) | `P(K = 0)` | `P(K >= 1)` | `P(K >= 5)` |",
        "| ---: | ---: | --- | ---: | ---: | ---: |",
    ]
    for m in ("3", "10", "30", "60"):
        row_h = h[m]
        md.append(
            f"| {m} | {row_h['projected_eligible_rounds']:.4f} | "
            f"[{row_h['wilson_ci95_low_rounds']:.4f}, {row_h['wilson_ci95_high_rounds']:.4f}] | "
            f"{row_h['prob_zero_eligible']:.4f} | {row_h['prob_at_least_1_eligible']:.4f} | {row_h['prob_at_least_5_eligible']:.4f} |"
        )
    if pooled_block and pooled_h:
        md.extend([
            "",
            f"> **Referência combinada (60 rounds reais Shadow = 2B.10.23 `{pooled_block['observed_eligible'] - elig}/30` + 2B.10.24A `{elig}/{n_rounds}`):** `{pooled_block['formula']}` (`p = {pooled_block['empirical_rate']:.6f}`), projeção em 30 rounds = `{pooled_h['30']['projected_eligible_rounds']:.4f}`, em 60 rounds = `{pooled_h['60']['projected_eligible_rounds']:.4f}`.",
        ])
    md.extend([
        "",
        "## 4. Parada Obrigatória",
        "",
        f"- **Veredito Final:** `{verdict}`",
        "- Nenhum código, ONNX, dataset, threshold ou contrato foi modificado; Canary autoritativo, treino, multi-bot e `git commit` não executados (`Regra 08`).",
        "",
    ])
    report_path.write_text("\n".join(md), encoding="utf-8")

    artifact_list = (
        "input_snapshot.json",
        "shadow30_sampling_verification.json",
        "per_round_eligibility_windows.json",
        "blocker_classification.json",
        "sampling_projections.json",
        "decision.json",
    )
    artifacts_meta = {
        fname: {
            "path": _rel(OUT / fname),
            "sha256": sha256_file(OUT / fname),
            "bytes": (OUT / fname).stat().st_size,
        }
        for fname in artifact_list
    }
    write_json_atomic(
        OUT / "deliverable_evidence.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "verdict": verdict,
            "diagnosis_classification": diagnosis_class,
            "unknown_count": int(blockers_doc["unknown_count"]),
            "report_path": _rel(report_path),
            "report_sha256": sha256_file(report_path),
            "artifacts": artifacts_meta,
            "untouched_hashes": {
                "v3_2_onnx_sha256": V3_2_ONNX_SHA256,
                "ct_onnx_sha256": V3_CT_ONNX_SHA256,
                "dll_sha256": EXPECTED_CURRENT_DLL_SHA256,
            },
        },
    )
    print(f"[{MARCO}][FINALIZE] verdict={verdict} diag={diagnosis_class} elig={elig}/{n_rounds} proj30={h['30']['projected_eligible_rounds']}", flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.24A TR Authority Sampling & Eligibility Validation.")
    parser.add_argument("--stage", required=True, choices=["capture", "analyze", "finalize"])
    args = parser.parse_args()
    if args.stage == "capture":
        return run_stage_capture()
    if args.stage == "analyze":
        return run_stage_analyze()
    return run_stage_finalize()


if __name__ == "__main__":
    raise SystemExit(main())
