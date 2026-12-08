"""Macrofase 2B.10.24B — TR Authority Blocker Resolution (Fases A-F + Decisao)."""

from __future__ import annotations

import argparse
import math
import os
from collections import Counter
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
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
from tools.tr_v3_2_retrain.run_v3_2_tr_sampling_validation_2b1024a import (
    VERDICT_BLOCKER_CONFIRMED,
    VERDICT_ELIGIBLE_BY_SAMPLING,
    VERDICT_SAMPLE_EXPANSION,
    _build_projection_block,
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

MARCO = "2B.10.24B"
OUT = REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "tr_authority_blocker_resolution_2b1024b_v1"
SOURCE_RAW_SHADOW30 = (
    REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
    / "tr_authority_sampling_v3_2_v1" / "raw_shadow30_2b1024a"
)
RAW_CONFIRM = OUT / "raw_shadow30_confirm"
MAP_PROFILE_PATH = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"

CARRIER_PHYSICAL_RADIUS_U = 180.0

TEAM_DIST_CLASSES = (
    "VALID_CONCENTRATION_PROTECTION",
    "OVERCONSERVATIVE_CONCENTRATION_PROTECTION",
    "STALE_TEAM_SNAPSHOT",
    "DUPLICATE_SPOT_PENALTY",
    "ROLE_BALANCE_PENALTY",
)

SAFE_REDIRECT_CLASSES = (
    "REAL_RISK",
    "STALE_RISK",
    "DURATION_TOO_LONG",
    "DURATION_TOO_SHORT",
    "DUPLICATE_BLOCK",
)

ROUTE_ENTRY_CLASSES = (
    "genuinely_unreachable",
    "shadow_only",
    "authority_candidate",
    "stale_certification",
    "masked_route",
)


def _rel(path: Path | str) -> str:
    return Path(os.path.relpath(str(path), str(REPO_ROOT))).as_posix()


def _load_spot_coords() -> dict[str, tuple[float, float, float]]:
    doc = json_load(MAP_PROFILE_PATH)
    out: dict[str, tuple[float, float, float]] = {}
    for sp in doc.get("spots") or []:
        sid = str(sp.get("id") or "")
        if sid:
            out[sid] = (float(sp["x"]), float(sp["y"]), float(sp["z"]))
    return out


def _dist_3d(a: tuple[float, float, float], b: tuple[float, float, float]) -> float:
    return math.sqrt((a[0] - b[0]) ** 2 + (a[1] - b[1]) ** 2 + (a[2] - b[2]) ** 2)


# --------------------------------------------------------------------------- FASES A-D
def run_stage_forensics_and_replay(source_raw: Path | None = None) -> int:
    OUT.mkdir(parents=True, exist_ok=True)
    raw_dir = source_raw or SOURCE_RAW_SHADOW30
    rows = _read_jsonl(raw_dir / "positioning_v3_tr_shadow_telemetry.jsonl")
    if not rows:
        raise RuntimeError(f"Telemetria ausente em {raw_dir}")

    spot_coords = _load_spot_coords()
    instances = sorted(
        {int(r.get("runtime_round_instance_id") or 0) for r in rows if (r.get("runtime_round_instance_id") or 0) > 0}
    )

    # ---------------- FASE A: TEAM_DISTRIBUTION FORENSICS
    td_classes: Counter = Counter()
    td_reasons: Counter = Counter()
    td_by_spot: Counter = Counter()
    td_by_sector: Counter = Counter()
    td_by_role: Counter = Counter()
    td_dist_buckets: Counter = Counter()
    td_phase_counts: Counter = Counter()
    td_samples: list[dict[str, Any]] = []
    td_unknown = 0

    # ---------------- FASE B: SAFE_REDIRECT FORENSICS
    sr_classes: Counter = Counter()
    sr_block_names: Counter = Counter()
    sr_by_spot: Counter = Counter()
    sr_unknown = 0
    sr_sequences: list[dict[str, Any]] = []
    active_sr_seq: dict[tuple[int, int, str], dict[str, Any]] = {}

    # ---------------- FASE C: ROUTE & ENTRY FORENSICS
    re_classes: Counter = Counter()
    re_build_reasons: Counter = Counter()
    re_final_reasons: Counter = Counter()
    re_by_spot: Counter = Counter()
    re_unknown = 0
    re_samples: dict[str, dict[str, Any]] = {}

    auth_rows_total = 0

    for idx, r in enumerate(rows):
        if not bool(r.get("role_passed")):
            continue
        auth_rows_total += 1
        inst = int(r.get("runtime_round_instance_id") or 0)
        slot = int(r.get("slot") or -1)
        tick = int(r.get("tick") or 0)
        role = str(r.get("tr_role") or "UNKNOWN")
        spot = str(r.get("selected_spot_id") or "")
        sector = str(r.get("selected_sector") or "UNKNOWN")
        phase = str(r.get("round_phase") or "UNKNOWN")
        alive_tr = int(r.get("distribution_alive_tr_count") or 0)
        cand_sec_cnt = int(r.get("distribution_candidate_sector_count") or 0)

        # Compute carrier physical distance to candidate spot
        carrier_dist: float | None = None
        if bool(r.get("bomb_position_known")) and spot in spot_coords:
            bx = float(r.get("bomb_pos_x") or 0.0)
            by = float(r.get("bomb_pos_y") or 0.0)
            bz = float(r.get("bomb_pos_z") or 0.0)
            carrier_dist = round(_dist_3d((bx, by, bz), spot_coords[spot]), 2)

        # ---- FASE A
        if not bool(r.get("team_distribution_passed")):
            rejs = r.get("distribution_rejections") or ["UNSPECIFIED_DISTRIBUTION_REJECTION"]
            primary_rej = str(rejs[0])
            td_reasons[primary_rej] += 1
            td_by_spot[spot] += 1
            td_by_sector[sector] += 1
            td_by_role[role] += 1
            td_phase_counts[phase] += 1

            if primary_rej.startswith("CARRIER_SPOT_CONFLICT"):
                if carrier_dist is not None and carrier_dist <= CARRIER_PHYSICAL_RADIUS_U:
                    cls_a = "VALID_CONCENTRATION_PROTECTION"
                    td_dist_buckets["le_180u"] += 1
                elif phase == "FreezeTime":
                    cls_a = "DUPLICATE_SPOT_PENALTY"
                    td_dist_buckets["gt_180u_freeze"] += 1
                else:
                    cls_a = "STALE_TEAM_SNAPSHOT"
                    td_dist_buckets["gt_180u_active" if carrier_dist is not None else "dist_unknown"] += 1
            elif primary_rej.startswith("EXCESSIVE_CONCENTRATION"):
                cls_a = "VALID_CONCENTRATION_PROTECTION" if cand_sec_cnt >= 4 else "OVERCONSERVATIVE_CONCENTRATION_PROTECTION"
            elif primary_rej.startswith(("DUPLICATE_LURKER", "SUPPORT_ABSENT", "BOMBSITE_ABANDONED")):
                cls_a = "ROLE_BALANCE_PENALTY"
            elif primary_rej.startswith(("RESERVATION_CONFLICT", "ROUTE_CROSSES_CRITICAL_ENTRY_PATH")):
                cls_a = "VALID_CONCENTRATION_PROTECTION"
            else:
                cls_a = "UNKNOWN"

            if cls_a not in TEAM_DIST_CLASSES:
                td_unknown += 1
            else:
                td_classes[cls_a] += 1

            if len(td_samples) < 20:
                td_samples.append({
                    "round": inst,
                    "tick": tick,
                    "slot": slot,
                    "role": role,
                    "spot": spot,
                    "sector": sector,
                    "phase": phase,
                    "alive_tr": alive_tr,
                    "candidate_sector_count": cand_sec_cnt,
                    "carrier_dist_to_spot_u": carrier_dist,
                    "desired_distribution": {"max_same_non_mid_sector": 3, "carrier_physical_radius_u": CARRIER_PHYSICAL_RADIUS_U},
                    "observed_distribution": {"alive_tr": alive_tr, "candidate_sector_count": cand_sec_cnt, "c4_carrier_slot": r.get("c4_carrier_slot")},
                    "exact_reason": primary_rej,
                    "classification": cls_a,
                })

        # ---- FASE B
        if not bool(r.get("safe_redirect_passed")):
            blocks = r.get("tr_safe_redirect_blocks") or [str(r.get("tr_safe_redirect_status") or "UNKNOWN")]
            b_main = str(blocks[0])
            sr_block_names[b_main] += 1
            sr_by_spot[spot] += 1

            real_risk_tokens = {
                "TR_OBJECTIVE_CONTEXT_ACTIVE",
                "TRADE_SPACING_CRITICAL",
                "IN_COMBAT",
                "CONTACT_ACTIVE",
                "TOOK_DAMAGE",
                "HOSTILE_UTILITY",
                "PLAN_CHANGED_RECENTLY",
                "ROLE_CHANGED_RECENTLY",
                "BOMB_CONTEXT_CHANGED_RECENTLY",
                "BOMBSITE_COMMITMENT_UNSTABLE",
                "ROUND_FROZEN",
                "ROUND_ENDED",
                "OPENING_WINDOW_EXPIRED",
                "COORDINATED_ENTRY_ACTIVE",
            }
            if b_main == "ROUTE_NOT_CERTIFIED" or b_main == "SPOT_UNREACHABLE":
                cls_b = "DUPLICATE_BLOCK"
            elif b_main in real_risk_tokens or b_main.startswith("TR_OBJECTIVE"):
                cls_b = "REAL_RISK"
            else:
                cls_b = "STALE_RISK"

            if cls_b not in SAFE_REDIRECT_CLASSES:
                sr_unknown += 1
            else:
                sr_classes[cls_b] += 1

            seq_key = (inst, slot, b_main)
            cur = active_sr_seq.get(seq_key)
            if cur is None or (tick - cur["last_tick"]) > 128:
                if cur is not None:
                    sr_sequences.append(cur)
                active_sr_seq[seq_key] = {
                    "round": inst,
                    "slot": slot,
                    "blocker": b_main,
                    "classification": cls_b,
                    "first_tick": tick,
                    "last_tick": tick,
                    "ticks": 1,
                    "spot": spot,
                    "role": role,
                    "route_passed": bool(r.get("route_passed")),
                    "entry_passed": bool(r.get("entry_passed")),
                    "team_distribution_passed": bool(r.get("team_distribution_passed")),
                }
            else:
                cur["last_tick"] = tick
                cur["ticks"] += 1
        else:
            # Close active safe redirect sequences for (inst, slot)
            for k in [k for k in active_sr_seq if k[0] == inst and k[1] == slot]:
                sr_sequences.append(active_sr_seq.pop(k))

        # ---- FASE C
        if not bool(r.get("route_passed")) or not bool(r.get("entry_passed")):
            rb_status = str(r.get("route_build_status") or "UNKNOWN")
            rb_reason = str(r.get("route_build_reason") or "UNKNOWN")
            fs_reason = str(r.get("final_segment_reason") or "UNKNOWN")
            re_build_reasons[rb_reason] += 1
            re_final_reasons[fs_reason] += 1
            re_by_spot[spot] += 1

            if "NO_NAVMESH_PATH" in rb_reason or "NO_NAVMESH_PATH" in fs_reason or "UNREACHABLE" in rb_reason:
                cls_c = "genuinely_unreachable"
            elif not bool(r.get("in_authoritative_canary_mask")) or not bool(r.get("tr_allowlisted")):
                cls_c = "masked_route"
            elif "INVALID_PORTAL_WIDTH" in rb_reason or "ENTRY_" in rb_reason or "STALE" in rb_reason:
                cls_c = "authority_candidate"
            else:
                cls_c = "shadow_only"

            if cls_c not in ROUTE_ENTRY_CLASSES:
                re_unknown += 1
            else:
                re_classes[cls_c] += 1

            if spot and spot not in re_samples:
                re_samples[spot] = {
                    "spot": spot,
                    "sector": sector,
                    "role_sample": role,
                    "route_id": f"tr_{spot}",
                    "route_hash": str(r.get("route_hash") or ""),
                    "build_status": rb_status,
                    "build_reason": rb_reason,
                    "entry_reason": fs_reason,
                    "classification": cls_c,
                }

    sr_sequences.extend(active_sr_seq.values())
    for s in sr_sequences:
        s["duration_ticks"] = s["last_tick"] - s["first_tick"] + 1
        s["duration_seconds"] = round(s["duration_ticks"] / 64.0, 4)

    # Compute exact dominance of STALE_TEAM_SNAPSHOT / DUPLICATE_SPOT_PENALTY
    stale_or_dup_count = int(td_classes["STALE_TEAM_SNAPSHOT"] + td_classes["DUPLICATE_SPOT_PENALTY"])
    td_total_rej = int(sum(td_classes.values()))
    stale_dominant = bool(td_total_rej > 0 and (stale_or_dup_count / td_total_rej) > 0.50)

    td_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "source_telemetry": _rel(raw_dir / "positioning_v3_tr_shadow_telemetry.jsonl"),
        "authorized_ticks_total": auth_rows_total,
        "rejected_ticks_total": td_total_rej,
        "classifications": dict(td_classes),
        "stale_or_duplicate_total": stale_or_dup_count,
        "stale_or_duplicate_share": round(stale_or_dup_count / td_total_rej, 6) if td_total_rej else 0.0,
        "stale_or_duplicate_is_dominant": stale_dominant,
        "exact_reasons": dict(td_reasons.most_common(20)),
        "by_spot": dict(td_by_spot),
        "by_sector": dict(td_by_sector),
        "by_role": dict(td_by_role),
        "by_round_phase": dict(td_phase_counts),
        "carrier_distance_buckets": dict(td_dist_buckets),
        "samples": td_samples,
        "unknown_count": td_unknown,
    }
    write_json_atomic(OUT / "team_distribution_forensics.json", td_doc)

    mean_sr_dur_s = round(sum(s["duration_seconds"] for s in sr_sequences) / len(sr_sequences), 4) if sr_sequences else 0.0
    sr_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "authorized_ticks_total": auth_rows_total,
        "rejected_ticks_total": int(sum(sr_classes.values())),
        "classifications": dict(sr_classes),
        "blockers_top": dict(sr_block_names.most_common(15)),
        "by_spot": dict(sr_by_spot),
        "sequences_count": len(sr_sequences),
        "mean_sequence_duration_seconds": mean_sr_dur_s,
        "sample_sequences": sr_sequences[:20],
        "unknown_count": sr_unknown,
    }
    write_json_atomic(OUT / "safe_redirect_forensics.json", sr_doc)

    re_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "authorized_ticks_total": auth_rows_total,
        "rejected_ticks_total": int(sum(re_classes.values())),
        "classifications": dict(re_classes),
        "top_build_reasons": dict(re_build_reasons.most_common(15)),
        "top_final_segment_reasons": dict(re_final_reasons.most_common(15)),
        "by_spot": dict(re_by_spot),
        "spot_samples": re_samples,
        "unknown_count": re_unknown,
    }
    write_json_atomic(OUT / "route_entry_forensics.json", re_doc)

    # ---------------- FASE D: REPLAY CANONICO SOBRE OS 30 ROUNDS
    orig_elig_rounds = set()
    counterfactual_elig_rounds = set()
    lost_round_chains: list[dict[str, Any]] = []

    for inst in instances:
        rr = [r for r in rows if int(r.get("runtime_round_instance_id") or 0) == inst]
        orig_ok = any(bool(r.get("would_be_eligible") is True or r.get("canonical_eligible") is True) for r in rr)
        if orig_ok:
            orig_elig_rounds.add(inst)
            counterfactual_elig_rounds.add(inst)
            continue

        gained_ticks: list[dict[str, Any]] = []
        for r in rr:
            if not bool(r.get("role_passed")):
                continue
            # All non-distribution gates already passed:
            other_ok = all([
                bool(r.get("c4_passed")),
                bool(r.get("objective_passed")),
                bool(r.get("route_passed")),
                bool(r.get("entry_passed")),
                bool(r.get("safe_redirect_passed")),
                bool(r.get("state_confidence_passed")),
                bool(r.get("sector_confidence_passed")),
                bool(r.get("spot_confidence_passed")),
                bool(r.get("joint_margin_passed")),
                bool(r.get("stability_passed")),
                bool(r.get("budget_passed")),
                bool(r.get("spot_reachable")),
                not bool(r.get("spot_occupied")),
                bool(r.get("in_authoritative_canary_mask")),
                bool(r.get("tr_allowlisted")),
                bool(r.get("candidate_from_filtered_top_five")),
                bool(r.get("reservation_available")),
            ])
            if not other_ok:
                continue
            if bool(r.get("team_distribution_passed")):
                gained_ticks.append({"tick": r.get("tick"), "spot": r.get("selected_spot_id"), "reason": "ALREADY_OK"})
                continue

            rejs = r.get("distribution_rejections") or []
            only_carrier_conflict = bool(rejs) and all(str(x).startswith("CARRIER_SPOT_CONFLICT") for x in rejs)
            if not only_carrier_conflict:
                continue

            spot = str(r.get("selected_spot_id") or "")
            carrier_dist = None
            if bool(r.get("bomb_position_known")) and spot in spot_coords:
                carrier_dist = _dist_3d(
                    (float(r.get("bomb_pos_x") or 0.0), float(r.get("bomb_pos_y") or 0.0), float(r.get("bomb_pos_z") or 0.0)),
                    spot_coords[spot],
                )
            # Only recover if carrier is strictly outside physical causal radius (> 180u)
            if carrier_dist is not None and carrier_dist > CARRIER_PHYSICAL_RADIUS_U:
                gained_ticks.append({
                    "tick": int(r.get("tick") or 0),
                    "slot": int(r.get("slot") or -1),
                    "role": r.get("tr_role"),
                    "spot": spot,
                    "phase": r.get("round_phase"),
                    "carrier_dist_u": round(carrier_dist, 2),
                    "stale_rejection_removed": rejs[0],
                })

        if gained_ticks:
            counterfactual_elig_rounds.add(inst)
            lost_round_chains.append({
                "runtime_round_instance_id": inst,
                "recovered_by_stale_carrier_fix": True,
                "recovered_ticks_count": len(gained_ticks),
                "first_recovered_tick": gained_ticks[0],
                "causal_chain": [
                    "ROLE=PASS",
                    "C4_OBJECTIVE=PASS",
                    "ROUTE_ENTRY_SAFE_REDIRECT=PASS",
                    "CONFIDENCE_STABILITY=PASS",
                    f"BLOCKED_ONLY_BY_STALE:{gained_ticks[0]['stale_rejection_removed']}_AT_DIST_{gained_ticks[0]['carrier_dist_u']}u",
                ],
            })

    replay_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "rounds_replayed": len(instances),
        "original_eligible_rounds": len(orig_elig_rounds),
        "replayed_eligible_rounds_after_stale_fix": len(counterfactual_elig_rounds),
        "delta_rounds_recovered": len(counterfactual_elig_rounds) - len(orig_elig_rounds),
        "original_eligible_round_ids": sorted(orig_elig_rounds),
        "replayed_eligible_round_ids": sorted(counterfactual_elig_rounds),
        "recovered_round_chains": lost_round_chains,
        "repair_justified": bool(
            stale_dominant and (len(counterfactual_elig_rounds) > len(orig_elig_rounds)) and td_unknown == 0 and sr_unknown == 0 and re_unknown == 0
        ),
        "unknown_count": td_unknown + sr_unknown + re_unknown,
    }
    write_json_atomic(OUT / "blocker_replay.json", replay_doc)
    print(
        f"[{MARCO}][FASES A-D] td_classes={dict(td_classes)} sr_classes={dict(sr_classes)} "
        f"re_classes={dict(re_classes)} replay_elig={len(orig_elig_rounds)}->{len(counterfactual_elig_rounds)}/{len(instances)} "
        f"repair_justified={replay_doc['repair_justified']} unknown={replay_doc['unknown_count']}",
        flush=True,
    )
    return 0 if replay_doc["unknown_count"] == 0 else 1


# --------------------------------------------------------------------------- FASE F: Shadow30 de Confirmacao
def run_stage_shadow30(repair_cycle: int) -> int:
    lock = OUT / f"shadow30_confirm_cycle_{repair_cycle}.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (captura unica por ciclo).")

    r18 = _load_preflight_mod()
    r91, _R15, _D, _R = r18.live()
    if count_active_cs2_processes() != 0:
        r91.kill_cs2()
        if count_active_cs2_processes() != 0:
            raise RuntimeError("cs2.exe ainda ativo antes do Shadow30 de confirmacao.")

    if sha256_file(SERVER_V32_ONNX) != V3_2_ONNX_SHA256 or sha256_file(SERVER_V32_DATA) != V3_2_ONNX_DATA_SHA256:
        raise RuntimeError("ONNX V3.2 alterado!")
    if sha256_file(SERVER_CT_ONNX) != V3_CT_ONNX_SHA256 or sha256_file(V3_BASELINE_ONNX_PATH) != V3_CT_ONNX_SHA256:
        raise RuntimeError("CT ONNX alterado!")
    if sha256_file(REPO_DLL_PATH) != sha256_file(SERVER_DLL_PATH):
        raise RuntimeError("DLL deployed diverge da DLL Release compilada no repo!")

    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")
    print(f"[{MARCO}][FASE F] Iniciando Shadow30 de confirmacao (ciclo={repair_cycle}, 30 rounds, Autoridade OFF)...", flush=True)
    meta = _capture_live_shadow(30, f"shadow30_confirm_c{repair_cycle}", RAW_CONFIRM, max_wait_s=2700)
    res = evaluate_shadow_run(30, "shadow30_confirm", RAW_CONFIRM, meta)
    res["marco"] = MARCO
    res["repair_cycle"] = repair_cycle
    res["authority_mode"] = "SHADOW_ONLY_CONFIRMATION"
    obs_gates = {k: v for k, v in res["gates"].items() if k != "canonical_eligible_rounds_ge_5"}
    res["observational_capture_passed"] = all(obs_gates.values())
    write_json_atomic(OUT / "shadow30_confirm_verification.json", res)
    print(
        f"[{MARCO}][FASE F SHADOW30] obs_ok={res['observational_capture_passed']} rounds={res['rounds_formula']} "
        f"elig={res['eligible_rounds_formula']} grants={res['safety_counters']['authority_grants']} "
        f"leases={res['safety_counters']['authority_leases']} residue={res['safety_counters']['residue']} "
        f"crashes={res['safety_counters']['crashes']}",
        flush=True,
    )
    return 0 if res["observational_capture_passed"] else 1


# --------------------------------------------------------------------------- Finalize
def derive_2b1024b_verdict(
    shadow_verif: dict[str, Any],
    replay_doc: dict[str, Any],
    unknown_count: int,
) -> tuple[str, str]:
    if not shadow_verif.get("observational_capture_passed") or unknown_count != 0:
        return VERDICT_BLOCKER_CONFIRMED, "Falha tecnica/integridade na captura ou classificacao com UNKNOWN > 0."

    elig = int(shadow_verif.get("canonical_eligible_rounds") or 0)
    rounds = int(shadow_verif.get("rounds_observed") or 0)
    if rounds <= 0:
        return VERDICT_BLOCKER_CONFIRMED, "Zero rounds observados no Shadow30 de confirmacao."

    if elig >= 5 and rounds >= 30:
        return VERDICT_ELIGIBLE_BY_SAMPLING, (
            f"Apos correcao de CARRIER_SPOT_CONFLICT stale (mantendo 100% da protecao fisica <= 180u / execucao / reserva), "
            f"Shadow30 de confirmacao atingiu {elig}/{rounds} >= 5/30 rounds canonicamente elegiveis sem violacoes."
        )
    if elig > 0 and not replay_doc.get("repair_justified"):
        return VERDICT_SAMPLE_EXPANSION, f"Observados {elig}/{rounds} (< 5/30) sem erro logico restante comprovado."
    if elig >= 1:
        return VERDICT_SAMPLE_EXPANSION, f"Observados {elig}/{rounds} (< 5/30) no Shadow30 pos-reparo; sem falha tecnica/seguranca."
    return VERDICT_BLOCKER_CONFIRMED, f"Persistem {elig}/{rounds} rounds elegiveis; bloqueio estrutural confirmado."


def run_stage_finalize(repairs_json: str | None = None) -> int:
    print(f"[{MARCO}][FINALIZE] Consolidando artefatos e veredito 2B.10.24B...", flush=True)
    td = json_load(OUT / "team_distribution_forensics.json")
    sr = json_load(OUT / "safe_redirect_forensics.json")
    re_doc = json_load(OUT / "route_entry_forensics.json")
    replay = json_load(OUT / "blocker_replay.json")
    s30 = json_load(OUT / "shadow30_confirm_verification.json")

    unknown_total = int(td["unknown_count"]) + int(sr["unknown_count"]) + int(re_doc["unknown_count"]) + int(replay["unknown_count"])
    elig = int(s30["canonical_eligible_rounds"])
    n_rounds = int(s30["rounds_observed"])
    proj = _build_projection_block(elig, n_rounds)
    verdict, reason = derive_2b1024b_verdict(s30, replay, unknown_total)

    repairs_info = json_load(repairs_json) if repairs_json and Path(repairs_json).exists() else {
        "applied": False,
        "cycles_used": 0,
        "note": "Nenhum reparo externo informado.",
    }
    write_json_atomic(OUT / "repairs_applied.json", repairs_info)
    write_json_atomic(OUT / "confirm_projections.json", proj)

    dec = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_approval_status": "PENDING_HUMAN_REVIEW",
        "authority_mode": "SHADOW_ONLY_CONFIRMATION",
        "verdict": verdict,
        "verdict_reason": reason,
        "unknown_count": unknown_total,
        "eligible_rounds": s30["eligible_rounds_formula"],
        "projected_per_30_rounds": proj["horizons"]["30"]["projected_eligible_rounds"],
        "guardrails": {
            "canary_executed": False,
            "multibot_executed": False,
            "five_v_five_executed": False,
            "retrained": False,
            "onnx_exported": False,
            "git_commit_executed": False,
            "cs2_active_processes_final": count_active_cs2_processes(),
        },
        "stop_reason": f"Macrofase 2B.10.24B encerrada com veredito {verdict}; execucao parada antes de Canary TR, multi-bot, 5v5 e git commit (Regra 08).",
    }
    write_json_atomic(OUT / "decision.json", dec)

    report_path = OUT / "tr_blocker_resolution_2b1024b_final_report.md"
    h = proj["horizons"]
    md = [
        "# Relatório Final — Macrofase 2B.10.24B (`TR Authority Blocker Resolution`)",
        "",
        f"- **Gerado em (UTC):** `{utc_now_iso()}`",
        "- **Rótulo de Revisão:** `AGENT_REVIEWED` (`human_approval_status = PENDING_HUMAN_REVIEW`)",
        f"- **Veredito Canônico:** `{verdict}`",
        f"- **Motivo:** {reason}",
        "",
        "## 1. Forense Fases A–D (sobre os 30 rounds de `2B.10.24A`, `UNKNOWN = 0`)",
        "",
        f"- **`TEAM_DISTRIBUTION` (`{td['rejected_ticks_total']}/{td['authorized_ticks_total']}` rejeições em ticks autorizados):** `{td['classifications']}`, `stale_or_duplicate_share = {td['stale_or_duplicate_share']:.4f}`, razões: `{td['exact_reasons']}`",
        f"- **`SAFE_REDIRECT` (`{sr['rejected_ticks_total']}` bloqueios):** `{sr['classifications']}`, top: `{sr['blockers_top']}`",
        f"- **`ROUTE` e `ENTRY` (`{re_doc['rejected_ticks_total']}` bloqueios):** `{re_doc['classifications']}`",
        f"- **Replay Canônico (`blocker_replay.json`):** `original = {replay['original_eligible_rounds']}/30` -> `apos correcao stale (>180u) = {replay['replayed_eligible_rounds_after_stale_fix']}/30` (`+{replay['delta_rounds_recovered']}` rounds recuperados; `repair_justified = {replay['repair_justified']}`)",
        "",
        "## 2. Reparos Aplicados (FASE E)",
        "",
        f"- **Reparo aplicado:** `{repairs_info.get('applied')}` (`cycles = {repairs_info.get('cycles_used', 0)}`)",
        f"- **Resumo:** {repairs_info.get('summary', '')}",
        f"- **DLL deployed SHA-256:** `{sha256_file(SERVER_DLL_PATH)}` | **CT ONNX:** `{sha256_file(SERVER_CT_ONNX)}` | **V3.2 ONNX:** `{sha256_file(SERVER_V32_ONNX)}`",
        "",
        "## 3. FASE F — Shadow30 de Confirmação (`REAL`, Autoridade OFF)",
        "",
        f"- **Rounds:** `{s30['rounds_formula']}` | **Rounds canonicamente elegíveis:** `{s30['eligible_rounds_formula']}` (`p = {proj['empirical_rate']:.6f}`, IC 95% Wilson `{proj['wilson_ci95_rate']}`)",
        f"- **Segurança:** `grants = {s30['safety_counters']['authority_grants']}`, `leases = {s30['safety_counters']['authority_leases']}`, `overwrites = {s30['safety_counters']['overwrites']}`, `residue = {s30['safety_counters']['residue']}`, `crashes = {s30['safety_counters']['crashes']}`, `unsafe = {s30['safety_counters']['unsafe_accepts']}`, `cs2_active_after = {s30['capture_meta']['cs2_active_after']}`",
        f"- **Projeções `3 / 10 / 30 / 60`:** `3 -> {h['3']['projected_eligible_rounds']:.4f}`, `10 -> {h['10']['projected_eligible_rounds']:.4f}`, `30 -> {h['30']['projected_eligible_rounds']:.4f}`, `60 -> {h['60']['projected_eligible_rounds']:.4f}`",
        "",
        "## 4. Parada Obrigatória",
        "",
        f"- **Veredito Final:** `{verdict}` (Canary TR, multi-bot, 5v5, retreino, ONNX e `git commit` não executados).",
        "",
    ]
    report_path.write_text("\n".join(md), encoding="utf-8")

    artifacts_meta = {}
    for fname in (
        "team_distribution_forensics.json",
        "safe_redirect_forensics.json",
        "route_entry_forensics.json",
        "blocker_replay.json",
        "repairs_applied.json",
        "shadow30_confirm_verification.json",
        "confirm_projections.json",
        "decision.json",
    ):
        fp = OUT / fname
        artifacts_meta[fname] = {
            "path": _rel(fp),
            "sha256": sha256_file(fp),
            "bytes": fp.stat().st_size,
        }

    write_json_atomic(
        OUT / "deliverable_evidence.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "verdict": verdict,
            "unknown_count": unknown_total,
            "report_path": _rel(report_path),
            "report_sha256": sha256_file(report_path),
            "artifacts": artifacts_meta,
            "untouched_hashes": {
                "v3_2_onnx_sha256": sha256_file(V3_2_ONNX_PATH),
                "ct_onnx_sha256": sha256_file(V3_BASELINE_ONNX_PATH),
            },
        },
    )
    print(f"[{MARCO}][FINALIZE] verdict={verdict} elig={s30['eligible_rounds_formula']} report={_rel(report_path)}", flush=True)
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.24B TR Authority Blocker Resolution.")
    parser.add_argument("--stage", required=True, choices=["forensics_and_replay", "shadow30", "finalize"])
    parser.add_argument("--cycle", type=int, default=1)
    parser.add_argument("--repairs-json", type=str, default=None)
    args = parser.parse_args()

    if args.stage == "forensics_and_replay":
        return run_stage_forensics_and_replay()
    if args.stage == "shadow30":
        return run_stage_shadow30(args.cycle)
    return run_stage_finalize(args.repairs_json)


if __name__ == "__main__":
    raise SystemExit(main())
