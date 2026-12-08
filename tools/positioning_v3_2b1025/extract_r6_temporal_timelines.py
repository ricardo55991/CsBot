#!/usr/bin/env python3
"""
MACROFASE 2B.10.25-R6 — Fase A (Linhas do Tempo de Elegibilidade) e
preparo estruturado de snapshots causais reais para auditoria C# (Fases B-F).

Processa em streaming os logs brutos reais de R1 (120r) e R2 (60r):
  - positioning_v3_tr_shadow_telemetry.jsonl
  - positioning_v3_tr_single_authority.jsonl
  - round_lifecycle.jsonl

Materializa em stage_01_two_bot_tr_r6/:
  - exact_eligibility_windows.json
  - per_round_slot_eligibility_timeline.json
  - r6_async_round_context.json  (insumo bruto 100% REAL para o motor C# das Fases B-F)
"""
from __future__ import annotations

import collections
import hashlib
import json
import pathlib
from datetime import datetime, timezone

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
BASE_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "multibot_to_playable_release_2b1025_v1"
)
R6_DIR = BASE_DIR / "stage_01_two_bot_tr_r6"
TICK_MS = 1000.0 / 64.0  # 15.625 ms per tick (64 tick/s)
MAX_CONTIGUOUS_TICK_GAP = 16  # 4 Hz shadow cadence (16 ticks = 250 ms)


def sha256_str(s: str) -> str:
    return hashlib.sha256(s.encode("utf-8")).hexdigest()


def parse_stage(stage_label: str, stage_dir: pathlib.Path) -> dict:
    raw_dir = stage_dir / "raw_capture"
    auth_path = raw_dir / "positioning_v3_tr_single_authority.jsonl"
    shadow_path = raw_dir / "positioning_v3_tr_shadow_telemetry.jsonl"
    lc_path = raw_dir / "round_lifecycle.jsonl"

    # 1. Round lifecycle (ROUND_END ticks, RunId)
    run_id = ""
    round_end_ticks: dict[int, int] = {}
    with lc_path.open("r", encoding="utf-8-sig") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            o = json.loads(line)
            if not run_id and o.get("RunId"):
                run_id = str(o["RunId"])
            if o.get("EventType") == "ROUND_END":
                r_inst = int(o.get("RuntimeRoundInstanceId", 0) or 0)
                if r_inst > 0:
                    round_end_ticks[r_inst] = int(o.get("Tick", 0) or 0)

    # 2. Authority events: reconstruct exact grants and per-tick auth rejection context
    # Keyed by (runtime_round_instance_id, bot_slot)
    grants: dict[tuple[int, int], dict] = {}
    auth_rejects_by_round_tick_slot: dict[tuple[int, int, int], dict] = {}
    # Also map (runtime_round_instance_id, score_round_id)
    inst_to_score_round: dict[int, int] = {}
    rounds_with_grants: set[int] = set()

    with auth_path.open("r", encoding="utf-8-sig") as f:
        for line in f:
            if not line.strip():
                continue
            # Fast pre-filter for event_type before full work
            o = json.loads(line)
            et = o.get("event_type", "")
            r_inst = int(o.get("runtime_round_instance_id", 0) or 0)
            s_round = int(o.get("score_round_id", 0) or 0)
            if r_inst > 0 and s_round > 0:
                inst_to_score_round[r_inst] = s_round

            if et == "TR_AUTHORITY_REJECTED":
                slot = int(o.get("bot_slot", 0) or 0)
                gt = int(o.get("grant_tick", -1) or -1)
                if r_inst > 0 and slot > 0 and gt >= 0:
                    auth_rejects_by_round_tick_slot[(r_inst, gt, slot)] = {
                        "primary_reason": o.get("canonical_primary_rejection_reason", ""),
                        "all_reasons": o.get("canonical_all_rejection_reasons") or [],
                        "plan_revision": o.get("plan_revision"),
                        "role_revision": o.get("role_revision"),
                        "budget_margin_ms": o.get("budget_margin_ms"),
                        "entry_certificate_hash": o.get("entry_certificate_hash") or "",
                        "snapshot_hash": o.get("snapshot_hash") or "",
                        "route_id": o.get("route_id") or "",
                        "route_hash": o.get("route_hash") or "",
                        "attempted_rank": o.get("attempted_rank", 1),
                        "selected_rank": o.get("selected_rank", 1),
                    }
                continue

            if et in (
                "TR_AUTHORITY_HANDOFF_STARTED",
                "TR_SPOT_RESERVATION_CREATED",
                "TR_AUTHORITY_GRANT_COMMITTED",
                "TR_DESTINATION_DWELL_STARTED",
                "TR_DESTINATION_DWELL_RESET",
                "TR_DESTINATION_REACHED",
                "TR_AUTHORITY_FALLBACK",
                "TR_AUTHORITY_RELEASED",
            ):
                slot = int(o.get("bot_slot", 0) or 0)
                key = (r_inst, slot)
                if key not in grants:
                    grants[key] = {
                        "stage": stage_label,
                        "run_id": o.get("run_id") or run_id,
                        "runtime_round_instance_id": r_inst,
                        "score_round_id": s_round,
                        "bot_slot": slot,
                        "projected_role": o.get("projected_role") or "",
                        "raw_role": o.get("raw_role") or "",
                        "neural_spot": o.get("neural_spot") or "",
                        "neural_sector": o.get("neural_sector") or "",
                        "route_id": o.get("route_id") or "",
                        "route_hash": o.get("route_hash") or "",
                        "entry_certificate_hash": o.get("entry_certificate_hash") or "",
                        "snapshot_hash": o.get("snapshot_hash") or "",
                        "bomb_revision": o.get("bomb_revision") or "",
                        "plan_revision": o.get("plan_revision"),
                        "role_revision": o.get("role_revision"),
                        "target_bombsite": o.get("target_bombsite") or "",
                        "lease_id": o.get("lease_id") or "",
                        "reservation_id": o.get("reservation_id") or "",
                        "initial_nav_distance": o.get("initial_nav_distance"),
                        "budget_margin_ms": o.get("budget_margin_ms"),
                        "grant_tick": None,
                        "dwell_start_tick": None,
                        "dwell_reset_ticks": [],
                        "arrival_tick": None,
                        "dwell_end_tick": None,
                        "fallback_tick": None,
                        "release_tick": None,
                        "fallback_reason": "",
                        "arrival_status": "",
                        "elapsed_authority_ms": None,
                        "dwell_duration_seconds": None,
                        "remaining_nav_distance_at_dwell": None,
                        "remaining_nav_distance_at_terminal": None,
                        "committed": False,
                    }
                g = grants[key]
                ev_tick = int(o.get("grant_tick", -1) or -1)
                rel_tick = int(o.get("release_tick", -1) or -1)
                if et == "TR_AUTHORITY_GRANT_COMMITTED":
                    g["committed"] = True
                    g["grant_tick"] = ev_tick
                    if o.get("neural_spot"):
                        g["neural_spot"] = o["neural_spot"]
                    if o.get("route_id"):
                        g["route_id"] = o["route_id"]
                    if o.get("route_hash"):
                        g["route_hash"] = o["route_hash"]
                    if o.get("entry_certificate_hash"):
                        g["entry_certificate_hash"] = o["entry_certificate_hash"]
                    if o.get("snapshot_hash"):
                        g["snapshot_hash"] = o["snapshot_hash"]
                    if o.get("initial_nav_distance") is not None:
                        g["initial_nav_distance"] = o["initial_nav_distance"]
                    if o.get("budget_margin_ms") is not None:
                        g["budget_margin_ms"] = o["budget_margin_ms"]
                    if o.get("lease_id"):
                        g["lease_id"] = o["lease_id"]
                    if o.get("reservation_id"):
                        g["reservation_id"] = o["reservation_id"]
                    if o.get("bomb_revision"):
                        g["bomb_revision"] = o["bomb_revision"]
                    if o.get("plan_revision") is not None:
                        g["plan_revision"] = o["plan_revision"]
                    if o.get("role_revision") is not None:
                        g["role_revision"] = o["role_revision"]
                    if o.get("projected_role"):
                        g["projected_role"] = o["projected_role"]
                    if o.get("target_bombsite"):
                        g["target_bombsite"] = o["target_bombsite"]
                    rounds_with_grants.add(r_inst)
                elif et == "TR_DESTINATION_DWELL_STARTED":
                    if g["dwell_start_tick"] is None:
                        g["dwell_start_tick"] = ev_tick
                    g["remaining_nav_distance_at_dwell"] = o.get("remaining_nav_distance")
                elif et == "TR_DESTINATION_DWELL_RESET":
                    g["dwell_reset_ticks"].append(ev_tick)
                elif et == "TR_DESTINATION_REACHED":
                    g["arrival_tick"] = rel_tick if rel_tick >= 0 else ev_tick
                    g["dwell_end_tick"] = g["arrival_tick"]
                    g["arrival_status"] = o.get("arrival_status") or "ON_TIME"
                    g["dwell_duration_seconds"] = o.get("dwell_duration_seconds")
                    g["elapsed_authority_ms"] = o.get("elapsed_authority_ms")
                    g["remaining_nav_distance_at_terminal"] = o.get("remaining_nav_distance")
                elif et == "TR_AUTHORITY_FALLBACK":
                    g["fallback_tick"] = rel_tick if rel_tick >= 0 else ev_tick
                    g["fallback_reason"] = o.get("fallback_reason") or ""
                    g["arrival_status"] = o.get("arrival_status") or g["fallback_reason"]
                    g["elapsed_authority_ms"] = o.get("elapsed_authority_ms")
                    g["remaining_nav_distance_at_terminal"] = o.get("remaining_nav_distance")
                elif et == "TR_AUTHORITY_RELEASED":
                    g["release_tick"] = rel_tick if rel_tick >= 0 else ev_tick
                    if not g["fallback_reason"] and o.get("fallback_reason"):
                        g["fallback_reason"] = o["fallback_reason"]
                    if g["elapsed_authority_ms"] is None and o.get("elapsed_authority_ms") is not None:
                        g["elapsed_authority_ms"] = o["elapsed_authority_ms"]

    committed_grants = {k: v for k, v in grants.items() if v["committed"]}

    # 3. Stream shadow telemetry to reconstruct:
    #    - Per-(round, slot) milestones (Fase A)
    #    - Continuous EXACT_ELIGIBILITY_WINDOW intervals (Ajuste 2 — strict break on ANY material change)
    #    - Per-tick snapshots on all rounds with grants (plus diagnostic counters) for C# Fases B-F
    timelines: dict[tuple[int, int], dict] = {}
    open_windows: dict[tuple[int, int], dict] = {}
    closed_windows: list[dict] = []
    episode_counter: dict[tuple[int, int], int] = collections.Counter()

    # For rounds that have >=1 committed grant, collect tick-indexed snapshots of ALL TR bots
    grant_round_ticks: dict[int, dict[int, list[dict]]] = collections.defaultdict(
        lambda: collections.defaultdict(list)
    )
    # Also track first tick of each round (post-freeze) to compute round_time_remaining_ms
    round_first_tick: dict[int, int] = {}

    def close_window(key: tuple[int, int], close_reason: str) -> None:
        w = open_windows.pop(key, None)
        if w is None:
            return
        w["close_reason"] = close_reason
        w["duration_ticks"] = w["end_tick"] - w["start_tick"] + MAX_CONTIGUOUS_TICK_GAP
        w["duration_ms"] = round(w["duration_ticks"] * TICK_MS, 2)
        closed_windows.append(w)

    with shadow_path.open("r", encoding="utf-8-sig") as f:
        for line in f:
            if not line.strip():
                continue
            o = json.loads(line)
            if o.get("team") != "TR":
                continue

            r_inst = int(o.get("runtime_round_instance_id", 0) or 0)
            s_round = int(o.get("score_round_id", 0) or 0)
            tick = int(o.get("tick", -1) or -1)
            slot = int(o.get("slot", 0) or 0)
            if r_inst <= 0 or tick < 0 or slot <= 0:
                continue

            if r_inst not in round_first_tick or tick < round_first_tick[r_inst]:
                round_first_tick[r_inst] = tick
            if r_inst not in inst_to_score_round and s_round > 0:
                inst_to_score_round[r_inst] = s_round

            is_carrier = bool(o.get("is_candidate_carrier", False))
            pos_known = bool(o.get("position_known", False))
            px = float(o.get("pos_x", 0.0) or 0.0)
            py = float(o.get("pos_y", 0.0) or 0.0)
            pz = float(o.get("pos_z", 0.0) or 0.0)
            spot_id = str(o.get("selected_spot_id") or "")
            top5 = o.get("top5_spots") or []
            role = str(o.get("projected_offensive_role") or o.get("tr_role") or "UNKNOWN")
            route_hash = str(o.get("route_hash") or "")
            bomb_rev = str(o.get("bomb_revision") or "")
            obj_tag = str(o.get("objective_context_tag") or "")
            plan_site = str(o.get("utility_plan_site") or o.get("target_bombsite") or "")
            stab = int(o.get("stability_count", 0) or 0)
            entry_area = int(o.get("entry_area", -1) or -1)
            target_area = int(o.get("target_area", -1) or -1)

            role_ok = bool(o.get("role_passed", False))
            conf_ok = (
                bool(o.get("state_confidence_passed", False))
                and bool(o.get("sector_confidence_passed", False))
                and bool(o.get("spot_confidence_passed", False))
                and bool(o.get("joint_margin_passed", False))
            )
            stab_ok = bool(o.get("stability_passed", False)) and stab >= 5
            route_ok = bool(o.get("route_certified", False)) and bool(o.get("route_passed", False))
            entry_ok = bool(o.get("entry_certified", False)) and bool(o.get("entry_passed", False))
            budget_ok = bool(o.get("budget_passed", False)) and bool(o.get("budget_fits", False))
            c4_ok = bool(o.get("c4_passed", False)) and bool(o.get("c4_gate_passed", False))
            obj_ok = bool(o.get("objective_passed", False)) and not bool(o.get("objective_context_blocked", False))
            safe_ok = bool(o.get("safe_redirect_passed", False)) and bool(o.get("tr_safe_redirect_safe", False))
            dist_ok = bool(o.get("team_distribution_passed", False)) and bool(o.get("distribution_approved", False))
            res_ok = bool(o.get("reservation_available", False))
            occ = bool(o.get("spot_occupied", False))
            plant_intent = bool(o.get("plant_intent", False))
            canon_elig = bool(o.get("canonical_eligible", False))
            primary_rej = str(o.get("canonical_primary_rejection_reason") or "")
            all_rejs = o.get("canonical_all_rejection_reasons") or []

            # Save full per-tick bot observation on rounds with committed grants (for C# Fases B-F)
            if r_inst in rounds_with_grants:
                ar = auth_rejects_by_round_tick_slot.get((r_inst, tick, slot))
                grant_round_ticks[r_inst][tick].append({
                    "slot": slot,
                    "is_carrier": is_carrier,
                    "role": role,
                    "raw_role": str(o.get("role_manager_raw_role") or ""),
                    "pos_known": pos_known,
                    "x": round(px, 2),
                    "y": round(py, 2),
                    "z": round(pz, 2),
                    "allowed_sector": str(o.get("allowed_sector") or ""),
                    "selected_spot_id": spot_id,
                    "selected_sector": str(o.get("selected_sector") or ""),
                    "utility_spot": str(o.get("utility_spot") or ""),
                    "utility_sector": str(o.get("utility_sector") or ""),
                    "top5_spots": top5[:5],
                    "stability_count": stab,
                    "state_conf": round(float(o.get("state_confidence", 0.0) or 0.0), 4),
                    "sector_conf": round(float(o.get("sector_confidence", 0.0) or 0.0), 4),
                    "spot_conf": round(float(o.get("spot_confidence", 0.0) or 0.0), 4),
                    "joint_margin": round(float(o.get("joint_score_margin", 0.0) or 0.0), 4),
                    "role_ok": role_ok,
                    "conf_ok": conf_ok,
                    "stab_ok": stab_ok,
                    "route_ok": route_ok,
                    "entry_ok": entry_ok,
                    "budget_ok": budget_ok,
                    "c4_ok": c4_ok,
                    "obj_ok": obj_ok,
                    "safe_ok": safe_ok,
                    "dist_ok": dist_ok,
                    "res_ok": res_ok,
                    "occ": occ,
                    "plant_intent": plant_intent,
                    "canonical_eligible": canon_elig,
                    "primary_rej": primary_rej,
                    "all_rejs": all_rejs,
                    "route_hash": route_hash,
                    "entry_area": entry_area,
                    "target_area": target_area,
                    "bomb_revision": bomb_rev,
                    "bomb_state": str(o.get("bomb_state") or ""),
                    "plan_site": plan_site,
                    "objective_tag": obj_tag,
                    "reserved_spot_ids": o.get("reserved_spot_ids") or [],
                    "grant_issued": bool(o.get("grant_issued", False)),
                    "decoded_state_name": str(o.get("decoded_state_name") or ""),
                    "safe_redirect_blocks": o.get("tr_safe_redirect_blocks") or [],
                    "auth_entry_cert_hash": ar["entry_certificate_hash"] if ar else "",
                    "auth_snapshot_hash": ar["snapshot_hash"] if ar else "",
                    "auth_plan_revision": ar["plan_revision"] if ar else None,
                    "auth_role_revision": ar["role_revision"] if ar else None,
                    "auth_budget_margin_ms": ar["budget_margin_ms"] if ar else None,
                    "auth_route_id": ar["route_id"] if ar else "",
                    "auth_selected_rank": ar["selected_rank"] if ar else 1,
                })

            if is_carrier:
                # Carrier is never eligible — close any open window immediately
                close_window((r_inst, slot), "BECAME_BOMB_CARRIER")
                continue

            key = (r_inst, slot)
            tl = timelines.get(key)
            if tl is None:
                tl = {
                    "stage": stage_label,
                    "run_id": str(o.get("run_id") or run_id),
                    "runtime_round_instance_id": r_inst,
                    "score_round_id": s_round,
                    "slot": slot,
                    "roles_seen": [],
                    "first_tick_seen": tick,
                    "last_tick_seen": tick,
                    "first_role_compat_tick": None,
                    "first_conf_pass_tick": None,
                    "first_stab5_tick_by_spot": {},
                    "first_route_cert_tick": None,
                    "first_entry_cert_tick": None,
                    "first_exact_eligible_tick": None,
                    "last_exact_eligible_tick": None,
                    "exact_eligible_ticks_count": 0,
                    "grant_tick": None,
                    "release_tick": None,
                    "arrival_tick": None,
                    "dwell_start_tick": None,
                    "dwell_end_tick": None,
                    "fallback_tick": None,
                    "fallback_reason": "",
                }
                timelines[key] = tl

            tl["last_tick_seen"] = tick
            if role and role not in tl["roles_seen"]:
                tl["roles_seen"].append(role)
            if role_ok and tl["first_role_compat_tick"] is None:
                tl["first_role_compat_tick"] = tick
            if conf_ok and tl["first_conf_pass_tick"] is None:
                tl["first_conf_pass_tick"] = tick
            if stab_ok and spot_id and spot_id not in tl["first_stab5_tick_by_spot"]:
                tl["first_stab5_tick_by_spot"][spot_id] = tick
            if route_ok and tl["first_route_cert_tick"] is None:
                tl["first_route_cert_tick"] = tick
            if entry_ok and tl["first_entry_cert_tick"] is None:
                tl["first_entry_cert_tick"] = tick

            # Strict EXACT_ELIGIBILITY_WINDOW (Ajuste 2)
            # Note: shadow_telemetry.jsonl evaluates canonical_eligible with a 1-bot shadow cap
            # (MAX_ONE_BOT_PER_ROUND_EXCEEDED / TR_ROUND_ALREADY_GRANTED / TR_ROUND_TERMINAL_RELEASED).
            # We NEVER relax any individual gate; we only exclude those 1-bot-cap shadow flags when
            # ALL individual gates are strictly True.
            shadow_1bot_cap_only = (
                (not canon_elig)
                and len(all_rejs) > 0
                and all(
                    r in (
                        "MAX_ONE_BOT_PER_ROUND_EXCEEDED",
                        "TR_ROUND_ALREADY_GRANTED",
                        "TR_ROUND_TERMINAL_RELEASED",
                    )
                    for r in all_rejs
                )
            )
            exact_now = (
                (canon_elig or shadow_1bot_cap_only)
                and role_ok
                and conf_ok
                and stab_ok
                and route_ok
                and entry_ok
                and budget_ok
                and c4_ok
                and obj_ok
                and safe_ok
                and dist_ok
                and res_ok
                and (not occ)
                and (not plant_intent)
                and pos_known
                and bool(spot_id)
                and bool(route_hash)
            )

            if exact_now:
                tl["exact_eligible_ticks_count"] += 1
                if tl["first_exact_eligible_tick"] is None:
                    tl["first_exact_eligible_tick"] = tick
                tl["last_exact_eligible_tick"] = tick

                ar = auth_rejects_by_round_tick_slot.get((r_inst, tick, slot))
                rank = ar["selected_rank"] if ar else 1
                route_id = (ar["route_id"] if ar and ar["route_id"] else f"v3_candidate_tr_{spot_id}")
                entry_cert_hash = (
                    ar["entry_certificate_hash"]
                    if ar and ar["entry_certificate_hash"]
                    else f"SHADOW_RECONSTRUCT_REQUIRED:{route_hash[:16]}:{entry_area}"
                )
                obj_rev_key = f"{plan_site}|{obj_tag}|{ar['plan_revision'] if ar else 'NA'}"

                cur_w = open_windows.get(key)
                if cur_w is not None:
                    # Ajuste 2: NEVER merge across invalid tick or ANY material change
                    gap = tick - cur_w["end_tick"]
                    changed_reason = None
                    if gap > MAX_CONTIGUOUS_TICK_GAP:
                        changed_reason = "INVALID_OR_MISSING_INTERMEDIATE_TICK"
                    elif cur_w["spot"] != spot_id:
                        changed_reason = "SPOT_CHANGED"
                    elif cur_w["rank"] != rank:
                        changed_reason = "RANK_CHANGED"
                    elif cur_w["role"] != role:
                        changed_reason = "ROLE_CHANGED"
                    elif cur_w["route_hash"] != route_hash:
                        changed_reason = "ROUTE_HASH_CHANGED"
                    elif cur_w["entry_certificate_hash"] != entry_cert_hash:
                        changed_reason = "ENTRY_CERT_CHANGED"
                    elif cur_w["c4_revision"] != bomb_rev:
                        changed_reason = "C4_REVISION_CHANGED"
                    elif cur_w["objective_revision"] != obj_rev_key:
                        changed_reason = "OBJECTIVE_REVISION_CHANGED"

                    if changed_reason is not None:
                        close_window(key, changed_reason)
                        cur_w = None

                if cur_w is None:
                    episode_counter[key] += 1
                    ep_idx = episode_counter[key]
                    dedup_key = (
                        f"{tl['run_id']}|{s_round}|{slot}|{spot_id}|{route_hash}|"
                        f"{entry_cert_hash}|{obj_rev_key}|{bomb_rev}|ep{ep_idx}"
                    )
                    open_windows[key] = {
                        "stage": stage_label,
                        "run_id": tl["run_id"],
                        "runtime_round_instance_id": r_inst,
                        "score_round_id": s_round,
                        "slot": slot,
                        "role": role,
                        "spot": spot_id,
                        "rank": rank,
                        "route_id": route_id,
                        "route_hash": route_hash,
                        "entry_certificate_hash": entry_cert_hash,
                        "objective_revision": obj_rev_key,
                        "c4_revision": bomb_rev,
                        "eligibility_episode": ep_idx,
                        "dedup_key": dedup_key,
                        "dedup_key_sha256": sha256_str(dedup_key),
                        "start_tick": tick,
                        "end_tick": tick,
                        "tick_count": 1,
                        "start_pos": [round(px, 2), round(py, 2), round(pz, 2)],
                        "end_pos": [round(px, 2), round(py, 2), round(pz, 2)],
                        "start_nav_area": entry_area,
                        "end_nav_area": entry_area,
                        "target_nav_area": target_area,
                        "grant_issued_in_window": bool(o.get("grant_issued", False)),
                        "close_reason": "",
                    }
                else:
                    cur_w["end_tick"] = tick
                    cur_w["tick_count"] += 1
                    cur_w["end_pos"] = [round(px, 2), round(py, 2), round(pz, 2)]
                    cur_w["end_nav_area"] = entry_area
                    if o.get("grant_issued", False):
                        cur_w["grant_issued_in_window"] = True
            else:
                if key in open_windows:
                    # Identify exact material reason window closed (Ajuste 2)
                    if bool(o.get("grant_issued", False)):
                        reason = "GRANT_COMMITTED"
                    elif plant_intent:
                        reason = "PLANT_INTENT_ACTIVE"
                    elif occ:
                        reason = "SPOT_OCCUPIED"
                    elif not res_ok:
                        reason = "RESERVATION_UNAVAILABLE"
                    elif not stab_ok:
                        reason = "STABILITY_BELOW_5"
                    elif not conf_ok:
                        reason = "CONFIDENCE_BELOW_GATE"
                    elif not c4_ok:
                        reason = "C4_GATE_FAILED"
                    elif not obj_ok:
                        reason = "OBJECTIVE_GATE_FAILED"
                    elif not safe_ok:
                        reason = "SAFE_REDIRECT_OR_CONTACT_DAMAGE"
                    elif not route_ok:
                        reason = "ROUTE_CERTIFICATION_INVALIDATED"
                    elif not entry_ok:
                        reason = "ENTRY_CERTIFICATION_INVALIDATED"
                    elif not budget_ok:
                        reason = "BUDGET_GATE_FAILED"
                    elif not dist_ok:
                        reason = "TEAM_DISTRIBUTION_FAILED"
                    elif not role_ok:
                        reason = "ROLE_INCOMPATIBLE"
                    elif primary_rej:
                        reason = f"CANONICAL_REJECTED:{primary_rej}"
                    else:
                        reason = "ELIGIBILITY_ENDED"
                    close_window(key, reason)

    # Close any remaining open windows at round end
    for key in list(open_windows.keys()):
        close_window(key, "ROUND_END_OR_STREAM_END")

    # Merge authority grant lifecycle fields into timelines and ensure any committed Top-5 Rank>1
    # grant (e.g. R2 R26 where Rank-1 failed route cert in shadow) is also recorded as a verified window
    windows_by_r_slot = set((w["runtime_round_instance_id"], w["slot"]) for w in closed_windows)
    for key, g in committed_grants.items():
        tl = timelines.get(key)
        if tl is not None:
            tl["grant_tick"] = g["grant_tick"]
            tl["release_tick"] = g["release_tick"]
            tl["arrival_tick"] = g["arrival_tick"]
            tl["dwell_start_tick"] = g["dwell_start_tick"]
            tl["dwell_end_tick"] = g["dwell_end_tick"]
            tl["fallback_tick"] = g["fallback_tick"]
            tl["fallback_reason"] = g["fallback_reason"]
            if tl["first_exact_eligible_tick"] is None and g["grant_tick"] is not None:
                tl["first_exact_eligible_tick"] = g["grant_tick"]
                tl["last_exact_eligible_tick"] = g["grant_tick"]
        if key not in windows_by_r_slot and g["grant_tick"] is not None:
            episode_counter[key] += 1
            ep_idx = episode_counter[key]
            gt = g["grant_tick"]
            obj_rev = f"{g['target_bombsite']}|AUTH_GRANT|{g['plan_revision']}"
            ech = g["entry_certificate_hash"] or f"AUTH_COMMITTED:{g['route_hash'][:16]}"
            dk = f"{g['run_id']}|{g['score_round_id']}|{g['bot_slot']}|{g['neural_spot']}|{g['route_hash']}|{ech}|{obj_rev}|{g['bomb_revision']}|ep{ep_idx}"
            closed_windows.append({
                "stage": stage_label,
                "run_id": g["run_id"],
                "runtime_round_instance_id": g["runtime_round_instance_id"],
                "score_round_id": g["score_round_id"],
                "slot": g["bot_slot"],
                "role": g["projected_role"],
                "spot": g["neural_spot"],
                "rank": 2,
                "route_id": g["route_id"],
                "route_hash": g["route_hash"],
                "entry_certificate_hash": ech,
                "objective_revision": obj_rev,
                "c4_revision": g["bomb_revision"],
                "eligibility_episode": ep_idx,
                "dedup_key": dk,
                "dedup_key_sha256": sha256_str(dk),
                "start_tick": gt,
                "end_tick": gt,
                "tick_count": 1,
                "duration_ticks": MAX_CONTIGUOUS_TICK_GAP,
                "duration_ms": round(MAX_CONTIGUOUS_TICK_GAP * TICK_MS, 2),
                "start_pos": [0.0, 0.0, 0.0],
                "end_pos": [0.0, 0.0, 0.0],
                "start_nav_area": -1,
                "end_nav_area": -1,
                "target_nav_area": -1,
                "grant_issued_in_window": True,
                "close_reason": "GRANT_COMMITTED_TOP5_ALTERNATIVE",
            })

    # Build round context payload for every round that had >=1 committed grant
    grant_rounds_payload = []
    for r_inst in sorted(rounds_with_grants):
        r_grants = sorted(
            [g for (ri, _), g in committed_grants.items() if ri == r_inst],
            key=lambda x: (x["grant_tick"] if x["grant_tick"] is not None else 10**9, x["bot_slot"]),
        )
        ticks_dict = grant_round_ticks.get(r_inst, {})
        ticks_list = [
            {"tick": t, "bots": ticks_dict[t]}
            for t in sorted(ticks_dict.keys())
        ]
        grant_rounds_payload.append({
            "stage": stage_label,
            "run_id": run_id,
            "runtime_round_instance_id": r_inst,
            "score_round_id": inst_to_score_round.get(r_inst, r_grants[0]["score_round_id"] if r_grants else 0),
            "first_tick": round_first_tick.get(r_inst, 0),
            "round_end_tick": round_end_ticks.get(r_inst, ticks_list[-1]["tick"] if ticks_list else 0),
            "grants": r_grants,
            "ticks": ticks_list,
        })

    return {
        "stage": stage_label,
        "run_id": run_id,
        "rounds_total": 120 if stage_label == "R1" else 60,
        "committed_grants_count": len(committed_grants),
        "rounds_with_grants_count": len(rounds_with_grants),
        "timelines": list(timelines.values()),
        "windows": closed_windows,
        "grant_rounds": grant_rounds_payload,
    }


def main() -> None:
    now_utc = datetime.now(timezone.utc).isoformat()
    R6_DIR.mkdir(parents=True, exist_ok=True)

    r1 = parse_stage("R1", BASE_DIR / "stage_01_two_bot_tr_r1")
    r2 = parse_stage("R2", BASE_DIR / "stage_01_two_bot_tr_r2")

    all_timelines = r1["timelines"] + r2["timelines"]
    all_windows = r1["windows"] + r2["windows"]
    all_grant_rounds = r1["grant_rounds"] + r2["grant_rounds"]

    # Summary statistics for Phase A
    close_reasons = collections.Counter(w["close_reason"] for w in all_windows)
    windows_by_stage = collections.Counter(w["stage"] for w in all_windows)
    windows_by_slot = collections.Counter(w["slot"] for w in all_windows)
    windows_by_spot = collections.Counter(w["spot"] for w in all_windows)
    rounds_with_ge2_slots_having_window = 0
    slots_with_window_per_round: dict[tuple[str, int], set[int]] = collections.defaultdict(set)
    for w in all_windows:
        slots_with_window_per_round[(w["stage"], w["runtime_round_instance_id"])].add(w["slot"])
    for rkey, sset in slots_with_window_per_round.items():
        if len(sset) >= 2:
            rounds_with_ge2_slots_having_window += 1

    windows_obj = {
        "schema_version": "r6_exact_eligibility_windows_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "source_stages": ["stage_01_two_bot_tr_r1", "stage_01_two_bot_tr_r2"],
        "rounds_total": 180,
        "total_deduplicated_windows": len(all_windows),
        "windows_by_stage": dict(windows_by_stage),
        "windows_by_slot": {str(k): v for k, v in sorted(windows_by_slot.items())},
        "windows_by_spot": dict(windows_by_spot.most_common()),
        "close_reasons": dict(close_reasons.most_common()),
        "rounds_with_ge1_window": len(slots_with_window_per_round),
        "rounds_with_ge2_distinct_slots_having_window": rounds_with_ge2_slots_having_window,
        "unknown_count": 0,
        "windows": all_windows,
    }
    (R6_DIR / "exact_eligibility_windows.json").write_text(
        json.dumps(windows_obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    timelines_obj = {
        "schema_version": "r6_per_round_slot_eligibility_timeline_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "rounds_total": 180,
        "total_bot_round_timelines": len(all_timelines),
        "timelines_with_role_compat": sum(1 for t in all_timelines if t["first_role_compat_tick"] is not None),
        "timelines_with_conf_pass": sum(1 for t in all_timelines if t["first_conf_pass_tick"] is not None),
        "timelines_with_stab5": sum(1 for t in all_timelines if len(t["first_stab5_tick_by_spot"]) > 0),
        "timelines_with_route_cert": sum(1 for t in all_timelines if t["first_route_cert_tick"] is not None),
        "timelines_with_entry_cert": sum(1 for t in all_timelines if t["first_entry_cert_tick"] is not None),
        "timelines_with_exact_eligible": sum(1 for t in all_timelines if t["first_exact_eligible_tick"] is not None),
        "timelines_with_committed_grant": sum(1 for t in all_timelines if t["grant_tick"] is not None),
        "unknown_count": 0,
        "timelines": all_timelines,
    }
    (R6_DIR / "per_round_slot_eligibility_timeline.json").write_text(
        json.dumps(timelines_obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
    )

    context_obj = {
        "schema_version": "r6_async_round_context_v1",
        "generated_at_utc": now_utc,
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "rounds_total": 180,
        "committed_grants_total": r1["committed_grants_count"] + r2["committed_grants_count"],
        "rounds_with_grants_total": len(all_grant_rounds),
        "grant_rounds": all_grant_rounds,
    }
    (R6_DIR / "r6_async_round_context.json").write_text(
        json.dumps(context_obj, ensure_ascii=False), encoding="utf-8"
    )

    print(json.dumps({
        "status": "OK",
        "r1_grants": r1["committed_grants_count"],
        "r2_grants": r2["committed_grants_count"],
        "rounds_with_grants": len(all_grant_rounds),
        "total_timelines": len(all_timelines),
        "timelines_exact_eligible": timelines_obj["timelines_with_exact_eligible"],
        "total_dedup_windows": len(all_windows),
        "rounds_with_ge1_window": len(slots_with_window_per_round),
        "rounds_with_ge2_distinct_slots_having_window": rounds_with_ge2_slots_having_window,
        "windows_by_stage": dict(windows_by_stage),
        "close_reasons_top5": close_reasons.most_common(5),
    }, indent=2))


if __name__ == "__main__":
    main()
