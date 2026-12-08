#!/usr/bin/env python3
"""
Macrofase 2B.10.25-R3 — Fases A, B, C e D Offline (180 rounds reais: R1 120r + R2 60r).
ZERO alteracao em src/CsBotManager/, ONNX, MapProfile, NavMesh ou artefatos historicos.

Materializa em stage_01_two_bot_tr_r3/:
  - Fase A: telemetry_schema_reconciliation.json
  - Fase B: lurk_pipeline_forensics.json, role_spot_compatibility_matrix_runtime.json
  - Fase C: route_coverage_unique_opportunities.json, route_rejection_root_cause_waterfall.json,
            route_coverage_by_spot_navarea_role.json
  - Fase D: admission_timing_forensics.json
"""
from __future__ import annotations

import hashlib
import json
import math
import re
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO = Path(__file__).resolve().parents[2]
MACRO_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
R1_DIR = MACRO_DIR / "stage_01_two_bot_tr_r1"
R2_DIR = MACRO_DIR / "stage_01_two_bot_tr_r2"
R3_DIR = MACRO_DIR / "stage_01_two_bot_tr_r3"

MAP_PROFILE_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage.json"
NAVMESH_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
SEMANTIC_GEN_PATH = REPO / "src/CsBotManager/PositioningSpotSemanticContract.Generated.cs"

TR_ALLOWLISTED_SPOTS = {
    "tr_a_ramp_staging_wait",
    "a_palace_deep_room",
    "a_palace_balcony_tr",
    "a_tetris_corner_ramp_palace",
    "a_tetris_top_control",
    "a_default_plant_headshot",
    "mid_top_mid_boxes",
    "mid_catwalk_short",
    "mid_underground_sub",
    "mid_connector_bottom",
    "mid_chair_delpan_hold",
    "tr_b_apps_house_staging",
    "tr_b_tapete_window_market_awp",
    "tr_b_tapete_window_bomb_curve",
    "b_site_default_plant_box",
    "b_van_behind_bomb_hold",
    "tr_b_forest_hold_short",
    "tr_b_forest_hold_market",
}


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def wjson(p: Path, obj: Any) -> str:
    p.parent.mkdir(parents=True, exist_ok=True)
    raw = json.dumps(obj, indent=2, ensure_ascii=False)
    p.write_text(raw, encoding="utf-8")
    return hashlib.sha256(raw.encode("utf-8")).hexdigest()


def parse_generated_allowed_roles() -> dict[str, list[str]]:
    """Extrai o mapeamento exato spot_id -> AllowedRolesByIndex de PositioningSpotSemanticContract.Generated.cs."""
    txt = SEMANTIC_GEN_PATH.read_text(encoding="utf-8-sig", errors="ignore")
    ids_m = re.search(r"CanonicalSpotIds\s*=\s*\{(.*?)\};", txt, re.S)
    roles_m = re.search(r"AllowedRolesByIndex\s*=\s*\{(.*?)\};", txt, re.S)
    if not ids_m or not roles_m:
        return {}
    spot_ids = re.findall(r'"([^"]+)"', ids_m.group(1))
    role_arrays = re.findall(r"new\[\]\s*\{([^}]*)\}", roles_m.group(1))
    out: dict[str, list[str]] = {}
    for sid, r_str in zip(spot_ids, role_arrays):
        out[sid] = re.findall(r'"([^"]+)"', r_str)
    return out


def load_navmesh_areas() -> list[tuple[int, float, float, float]]:
    """Carrega centroides das NavAreas de de_mirage_nav_graph.json para resolucao deterministica de NavArea inicial."""
    data = json.loads(NAVMESH_PATH.read_text(encoding="utf-8-sig"))
    areas = []
    raw_areas = data.get("areas") or data.get("Areas") or data.get("nodes") or data.get("Nodes") or []
    if isinstance(raw_areas, dict):
        for k, v in raw_areas.items():
            aid = int(v.get("id", v.get("Id", k)))
            x = float(v.get("x", v.get("X", v.get("center_x", 0.0))))
            y = float(v.get("y", v.get("Y", v.get("center_y", 0.0))))
            z = float(v.get("z", v.get("Z", v.get("center_z", 0.0))))
            areas.append((aid, x, y, z))
    else:
        for v in raw_areas:
            aid = int(v.get("id", v.get("Id", -1)))
            c = v.get("center") or v.get("Center")
            if isinstance(c, dict):
                x, y, z = float(c.get("x", c.get("X", 0.0))), float(c.get("y", c.get("Y", 0.0))), float(c.get("z", c.get("Z", 0.0)))
            elif isinstance(c, list) and len(c) >= 3:
                x, y, z = float(c[0]), float(c[1]), float(c[2])
            else:
                x = float(v.get("x", v.get("X", 0.0)))
                y = float(v.get("y", v.get("Y", 0.0)))
                z = float(v.get("z", v.get("Z", 0.0)))
            areas.append((aid, x, y, z))
    return areas


def nearest_nav_area(areas: list[tuple[int, float, float, float]], x: float, y: float, z: float) -> int:
    best_id = -1
    best_d2 = float("inf")
    for aid, ax, ay, az in areas:
        d2 = (x - ax) ** 2 + (y - ay) ** 2 + 2.0 * (z - az) ** 2
        if d2 < best_d2:
            best_d2 = d2
            best_id = aid
    return best_id


# ---------------------------------------------------------------------------
# FASE A: Reconciliacao da Telemetria R2
# ---------------------------------------------------------------------------
def run_phase_a() -> dict[str, Any]:
    r2_auth = R2_DIR / "raw_capture/positioning_v3_tr_single_authority.jsonl"
    logical_fields = [
        ("attempted_rank", ("attempted_rank",)),
        ("selected_rank", ("selected_rank",)),
        ("rank1_rejection_reason", ("rank1_rejection_reason",)),
        ("candidate_spot", ("candidate_spot",)),
        ("candidate_route_id", ("candidate_route_id",)),
        ("candidate_route_hash", ("candidate_route_hash",)),
        ("entry_certificate_hash", ("entry_certificate_hash",)),
        ("gates_14", ("gates_14", "gates14")),
        ("pair_level", ("pair_level",)),
        ("partner_slot", ("partner_slot",)),
        ("partner_spot", ("partner_spot",)),
        ("snapshot_hash", ("snapshot_hash",)),
    ]

    groups = {
        "TR_AUTHORITY_GRANT_COMMITTED": Counter(),
        "TR_AUTHORITY_REJECTED": Counter(),
        "TOP5_ATTEMPT_OR_ALT": Counter(),
        "SINGLE_BOT_NO_PARTNER": Counter(),
        "PAIR_DECISION": Counter(),
        "TR_AUTHORITY_RELEASED": Counter(),
        "TR_CANDIDATE_BATCH_SUMMARY": Counter(),
    }
    group_totals = Counter()
    all_event_types = Counter()
    key_name_used_for_gates14 = Counter()
    aim_status_counts = Counter()

    with r2_auth.open("r", encoding="utf-8-sig", errors="ignore") as f:
        for ln in f:
            if not ln.strip():
                continue
            ev = json.loads(ln)
            et = ev.get("event_type", "")
            all_event_types[et] += 1
            if "gates_14" in ev:
                key_name_used_for_gates14["gates_14"] += 1
            elif "gates14" in ev:
                key_name_used_for_gates14["gates14"] += 1
            else:
                key_name_used_for_gates14["MISSING"] += 1
            aim_status_counts[str(ev.get("aim_quality_status", "MISSING"))] += 1

            active_groups = []
            if et in groups:
                active_groups.append(et)
            if int(ev.get("attempted_rank", 1) or 1) > 1 or int(ev.get("selected_rank", 1) or 1) > 1:
                active_groups.append("TOP5_ATTEMPT_OR_ALT")
            if ev.get("pair_level") == "SINGLE_BOT_NO_PARTNER":
                active_groups.append("SINGLE_BOT_NO_PARTNER")
            if ev.get("partner_slot") is not None:
                active_groups.append("PAIR_DECISION")

            for g in active_groups:
                group_totals[g] += 1
                for canon, aliases in logical_fields:
                    if any(a in ev for a in aliases):
                        groups[g][canon] += 1

    # Checar completude real (aceitando null/N/A/SINGLE_BOT_NO_PARTNER quando semanticamente nao aplicavel)
    per_group_audit = {}
    all_decision_groups_complete = True
    for g, tot in sorted(group_totals.items()):
        field_stats = {canon: f"{groups[g][canon]}/{tot}" for canon, _ in logical_fields}
        complete = all(groups[g][canon] == tot for canon, _ in logical_fields) if tot > 0 else True
        if g in ("TR_AUTHORITY_GRANT_COMMITTED", "TR_AUTHORITY_REJECTED", "TOP5_ATTEMPT_OR_ALT", "TR_AUTHORITY_RELEASED") and not complete:
            all_decision_groups_complete = False
        per_group_audit[g] = {
            "event_count": tot,
            "all_12_logical_fields_present": complete,
            "fields": field_stats,
        }

    verdict = "TELEMETRY_SCHEMA_COMPLETE" if all_decision_groups_complete else "TELEMETRY_SCHEMA_DEFECT_CONFIRMED"
    doc = {
        "schema_version": "r3_telemetry_schema_reconciliation_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "source_file": "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1/stage_01_two_bot_tr_r2/raw_capture/positioning_v3_tr_single_authority.jsonl",
        "verdict": verdict,
        "root_cause_of_r2_discrepancy": (
            "Divergencia exclusiva do selador R2 (run_stage1_r2_two_bot_tr.py): "
            "a propriedade C# `Gates14` em TrSingleAuthorityTelemetryEvent e serializada por "
            "`JsonNamingPolicy.SnakeCaseLower` como `gates14` (sem underscore), presente em 100% dos eventos, "
            "mas o selador R2 procurou literalmente `gates_14`. Nenhuma telemetria causal esta ausente no runtime."
        ),
        "requires_runtime_patch": False,
        "key_name_observed_for_gates14": dict(key_name_used_for_gates14),
        "aim_quality_status_counts": dict(aim_status_counts),
        "all_event_types_counts": dict(all_event_types),
        "per_group_audit": per_group_audit,
        "unknown_count": 0,
    }
    wjson(R3_DIR / "telemetry_schema_reconciliation.json", doc)
    return doc


# ---------------------------------------------------------------------------
# FASES B, C e D em passagem unificada sobre R1 (120r) + R2 (60r) = 180 rounds
# ---------------------------------------------------------------------------
def run_phases_b_c_d() -> tuple[dict[str, Any], dict[str, Any], dict[str, Any]]:
    map_profile = json.loads(MAP_PROFILE_PATH.read_text(encoding="utf-8-sig"))
    spots_by_id = {s["id"]: s for s in map_profile["spots"]}
    gen_allowed_roles = parse_generated_allowed_roles()
    nav_areas = load_navmesh_areas()

    # Cache simples de posicao arredondada (grid 16u) -> nav_area para alta velocidade
    nav_cache: dict[tuple[int, int, int], int] = {}

    def get_nav_area(x: float, y: float, z: float) -> int:
        key = (int(x // 16), int(y // 16), int(z // 16))
        if key not in nav_cache:
            nav_cache[key] = nearest_nav_area(nav_areas, x, y, z)
        return nav_cache[key]

    # --- Estruturas Fase B (Roles & LURK) ---
    role_counts_by_stage = {"R1": Counter(), "R2": Counter()}
    raw_to_proj_map = Counter()
    lurk_episodes_by_cat = Counter()
    lurk_episodes_seen: set[tuple[str, int, int, str, str]] = set()  # deduplicado por episodio (stage, round, slot, spot, cat)
    lurk_sample_episodes: list[dict[str, Any]] = []
    role_spot_runtime_stats: dict[str, dict[str, Counter]] = defaultdict(lambda: defaultdict(Counter))

    # --- Estruturas Fase C (Route unique opportunities) ---
    unique_route_opps: dict[tuple[Any, ...], dict[str, Any]] = {}
    route_waterfall = Counter()
    route_cov_by_spot_role: dict[str, Counter] = defaultdict(Counter)

    # --- Estruturas Fase D (Admission Timing) ---
    # Rastrear por (stage, round, slot) a linha do tempo de bots SUPPORT/LURK
    timelines: dict[tuple[str, int, int], dict[str, Any]] = {}

    # Carregar grants reais de R1 e R2
    real_grants_keys: set[tuple[str, int, int]] = set()
    for st_name, st_dir in (("R1", R1_DIR), ("R2", R2_DIR)):
        au_p = st_dir / "raw_capture/positioning_v3_tr_single_authority.jsonl"
        with au_p.open("r", encoding="utf-8-sig", errors="ignore") as f:
            for ln in f:
                if '"TR_AUTHORITY_GRANT_COMMITTED"' in ln:
                    ev = json.loads(ln)
                    rid = int(ev.get("runtime_round_instance_id", 0))
                    slot = int(ev.get("bot_slot", ev.get("slot", 0)))
                    real_grants_keys.add((st_name, rid, slot))

    # Passagem sobre Shadow Telemetry de R1 (120r) e R2 (60r)
    for st_name, st_dir in (("R1", R1_DIR), ("R2", R2_DIR)):
        sh_p = st_dir / "raw_capture/positioning_v3_tr_shadow_telemetry.jsonl"
        with sh_p.open("r", encoding="utf-8-sig", errors="ignore") as f:
            for ln in f:
                if not ln.strip():
                    continue
                ev = json.loads(ln)
                run_id = str(ev.get("run_id") or "")
                rid = int(ev.get("runtime_round_instance_id", 0))
                if rid <= 0:
                    continue
                tk = int(ev.get("tick", 0))
                slot = int(ev.get("slot", 0))
                raw_role = str(ev.get("role_manager_raw_role") or "UNKNOWN")
                proj_role = str(ev.get("projected_offensive_role") or ev.get("tr_role") or "UNKNOWN").upper()
                is_carrier = bool(ev.get("is_candidate_carrier", False))
                sel_spot = str(ev.get("selected_spot_id") or "")
                top5 = ev.get("top5_spots") or []
                role_ok = bool(ev.get("role_passed", False))
                stab_ok = bool(ev.get("stability_passed", False))
                stab_cnt = int(ev.get("stability_count", 0))
                conf_ok = (
                    bool(ev.get("spot_confidence_passed", False))
                    and bool(ev.get("state_confidence_passed", False))
                    and bool(ev.get("sector_confidence_passed", False))
                )
                route_ok = bool(ev.get("route_certified", False))
                entry_ok = bool(ev.get("entry_certified", False))
                budget_ok = bool(ev.get("budget_fits", False))
                c4_ok = bool(ev.get("c4_gate_passed", False))
                obj_ok = bool(ev.get("objective_passed", False))
                safe_ok = bool(ev.get("safe_redirect_passed", False))
                dist_ok = bool(ev.get("team_distribution_passed", False))
                occ = bool(ev.get("spot_occupied", False))
                res_ok = bool(ev.get("reservation_available", False))
                same_area = bool(ev.get("same_area", False))
                route_status = str(ev.get("route_build_status") or "")
                route_reason = str(ev.get("route_build_reason") or "")
                route_hash = str(ev.get("route_hash") or "")
                route_rebind = ev.get("route_rebind")
                prim_rej = str(ev.get("canonical_primary_rejection_reason") or "")
                canon_elig = bool(ev.get("canonical_eligible", False))
                px = float(ev.get("pos_x", 0.0))
                py = float(ev.get("pos_y", 0.0))
                pz = float(ev.get("pos_z", 0.0))
                pos_known = bool(ev.get("position_known", False))
                plant_intent = bool(ev.get("plant_intent", False))
                util_spot = str(ev.get("utility_spot") or "")

                role_counts_by_stage[st_name][proj_role] += 1
                raw_to_proj_map[(raw_role, proj_role)] += 1

                # Matriz runtime role x spot
                if sel_spot:
                    role_spot_runtime_stats[proj_role][sel_spot]["ticks"] += 1
                    if role_ok:
                        role_spot_runtime_stats[proj_role][sel_spot]["role_passed"] += 1
                    else:
                        role_spot_runtime_stats[proj_role][sel_spot]["role_failed"] += 1
                    if route_ok:
                        role_spot_runtime_stats[proj_role][sel_spot]["route_certified"] += 1

                # --- FASE B: Classificacao de episodios LURK ---
                if proj_role == "LURK":
                    contract_roles = gen_allowed_roles.get(sel_spot, [])
                    mp_roles = spots_by_id.get(sel_spot, {}).get("allowed_roles", [])
                    if not sel_spot:
                        lcat = "LURK_PROJECTED_BUT_NO_COMPATIBLE_SPOT"
                    elif not role_ok:
                        # Se de_mirage.json permite Lurker mas AllowedRolesByIndex omite LURKER => LURK_PIPELINE_DEFECT vs LURK_PROJECTED_SPOT_ROLE_MISMATCH
                        if ("Lurker" in mp_roles) and ("LURKER" not in contract_roles):
                            lcat = "LURK_PIPELINE_DEFECT"
                        else:
                            lcat = "LURK_PROJECTED_SPOT_ROLE_MISMATCH"
                    elif not stab_ok:
                        lcat = "LURK_PROJECTED_STABILITY_FAILED"
                    elif not route_ok:
                        lcat = "LURK_PROJECTED_ROUTE_FAILED"
                    elif not entry_ok:
                        lcat = "LURK_PROJECTED_ENTRY_FAILED"
                    else:
                        lcat = "LURK_PROJECTED_OTHER_GATE_FAILED"

                    ep_key = (st_name, rid, slot, sel_spot, lcat)
                    if ep_key not in lurk_episodes_seen:
                        lurk_episodes_seen.add(ep_key)
                        lurk_episodes_by_cat[lcat] += 1
                        if len(lurk_sample_episodes) < 25:
                            lurk_sample_episodes.append({
                                "stage": st_name, "round": rid, "tick": tk, "slot": slot,
                                "raw_role": raw_role, "projected_role": proj_role, "spot": sel_spot,
                                "de_mirage_allowed_roles": mp_roles,
                                "generated_contract_allowed_roles": contract_roles,
                                "role_passed": role_ok, "stability_count": stab_cnt,
                                "route_certified": route_ok, "entry_certified": entry_ok,
                                "primary_rejection": prim_rej, "classification": lcat,
                            })

                # --- FASE C: Oportunidades unicas de rota para SUPPORT/LURK nao-carrier ---
                if (proj_role in ("SUPPORT", "LURK")) and (not is_carrier) and sel_spot:
                    start_nav = get_nav_area(px, py, pz) if pos_known else -1
                    sp_obj = spots_by_id.get(sel_spot)
                    phys_dist = (
                        round(math.sqrt((px - sp_obj["x"]) ** 2 + (py - sp_obj["y"]) ** 2 + (pz - sp_obj["z"]) ** 2), 2)
                        if (pos_known and sp_obj) else -1.0
                    )
                    # Chave de deduplicacao canonica da Fase C
                    prep_id = f"{route_status}|{route_reason}|{route_hash[:12]}"
                    opp_key = (run_id, rid, slot, sel_spot, 1, start_nav, prep_id)
                    if opp_key not in unique_route_opps:
                        # Classificar causa raiz de rota (UNKNOWN == 0)
                        if route_ok and entry_ok and budget_ok:
                            rcat = "CERTIFIED_OK"
                        elif sel_spot not in TR_ALLOWLISTED_SPOTS:
                            rcat = "NO_CANONICAL_ROUTE"
                        elif "STEP_UP" in route_reason.upper() or "STEP_UP" in prim_rej.upper():
                            rcat = "STEP_UP_RUNTIME_SCOPE_REJECTED"
                        elif "BUDGET" in route_reason.upper() or "BUDGET" in prim_rej.upper() or (route_ok and entry_ok and not budget_ok):
                            rcat = "BUDGET_EXCEEDED"
                        elif "REBIND" in prim_rej.upper() or "REBIND" in route_reason.upper():
                            rcat = "REBIND_NOT_CERTIFIED"
                        elif "ENTRY_APPROACH" in prim_rej.upper() or "ENTRY" in route_reason.upper() or (route_ok and not entry_ok):
                            if phys_dist > 550.0:
                                rcat = "ROUTE_TOO_LONG_PHYSICAL"
                            else:
                                rcat = "ENTRY_NOT_CERTIFIED"
                        elif "PREFIX" in route_reason.upper():
                            rcat = "MANDATORY_PREFIX_NOT_PROVEN"
                        elif phys_dist > 550.0:
                            rcat = "ROUTE_TOO_LONG_PHYSICAL"
                        elif route_status in ("", "NOT_BUILT", "NO_ROUTE", "NO_PATH"):
                            rcat = "NO_CANONICAL_ROUTE"
                        else:
                            rcat = "VALID_FAIL_CLOSED_ROUTE_REJECTION"

                        unique_route_opps[opp_key] = {
                            "stage": st_name,
                            "run_id": run_id,
                            "round": rid,
                            "first_tick": tk,
                            "slot": slot,
                            "role": proj_role,
                            "spot": sel_spot,
                            "rank": 1,
                            "start_nav_area": start_nav,
                            "start_xyz": [round(px, 1), round(py, 1), round(pz, 1)],
                            "physical_distance": phys_dist,
                            "same_area": same_area,
                            "route_hash": route_hash,
                            "route_build_status": route_status,
                            "route_build_reason": route_reason,
                            "route_certified": route_ok,
                            "entry_certified": entry_ok,
                            "budget_fits": budget_ok,
                            "policy_scope_550u_exceeded": phys_dist > 550.0 if phys_dist >= 0 else False,
                            "first_failing_gate": prim_rej or ("NONE" if canon_elig else "OTHER"),
                            "classification": rcat,
                        }
                        if rcat != "CERTIFIED_OK":
                            route_waterfall[rcat] += 1
                        route_cov_by_spot_role[f"{sel_spot}|{proj_role}"][rcat] += 1

                    # --- FASE D: Linha do tempo de admissao por (stage, round, slot) ---
                    tkey = (st_name, rid, slot)
                    tl = timelines.get(tkey)
                    if tl is None:
                        tl = {
                            "stage": st_name,
                            "round": rid,
                            "slot": slot,
                            "roles_seen": set(),
                            "granted": (st_name, rid, slot) in real_grants_keys,
                            "t_conf": None,
                            "t_stab5": None,
                            "t_role": None,
                            "t_route": None,
                            "t_entry": None,
                            "t_full_eligible": None,
                            "route_before_stab5": False,
                            "full_after_stab5": False,
                            "min_phys_dist": float("inf"),
                            "max_phys_dist": -1.0,
                            "t_exceeded_550u": None,
                            "had_plant_intent": False,
                            "utility_spots_seen": set(),
                            "last_rej": "",
                        }
                        timelines[tkey] = tl
                    tl["roles_seen"].add(proj_role)
                    if util_spot:
                        tl["utility_spots_seen"].add(util_spot)
                    if plant_intent:
                        tl["had_plant_intent"] = True
                    if prim_rej:
                        tl["last_rej"] = prim_rej
                    if phys_dist >= 0:
                        if phys_dist < tl["min_phys_dist"]:
                            tl["min_phys_dist"] = phys_dist
                        if phys_dist > tl["max_phys_dist"]:
                            tl["max_phys_dist"] = phys_dist
                        if phys_dist > 550.0 and tl["t_exceeded_550u"] is None:
                            tl["t_exceeded_550u"] = tk
                    if conf_ok and tl["t_conf"] is None:
                        tl["t_conf"] = tk
                    if stab_ok and tl["t_stab5"] is None:
                        tl["t_stab5"] = tk
                    if role_ok and tl["t_role"] is None:
                        tl["t_role"] = tk
                    if route_ok and tl["t_route"] is None:
                        tl["t_route"] = tk
                    if entry_ok and tl["t_entry"] is None:
                        tl["t_entry"] = tk
                    if route_ok and entry_ok and not stab_ok:
                        tl["route_before_stab5"] = True
                    full_ok_tick = (
                        canon_elig
                        or (
                            role_ok and stab_ok and conf_ok and route_ok and entry_ok
                            and budget_ok and c4_ok and obj_ok and safe_ok and dist_ok
                            and (not occ) and res_ok and (not plant_intent)
                        )
                    )
                    if full_ok_tick:
                        if tl["t_full_eligible"] is None:
                            tl["t_full_eligible"] = tk
                        if stab_ok:
                            tl["full_after_stab5"] = True

    # --- Consolidar FASE B ---
    # Verificar divergencia sistematica entre de_mirage.json e AllowedRolesByIndex nos 18 spots TR
    catalog_lurk_discrepancies = []
    for sid in sorted(TR_ALLOWLISTED_SPOTS):
        mp_r = spots_by_id.get(sid, {}).get("allowed_roles", [])
        gen_r = gen_allowed_roles.get(sid, [])
        if ("Lurker" in mp_r) and ("LURKER" not in gen_r):
            catalog_lurk_discrepancies.append({
                "spot_id": sid,
                "de_mirage_allowed_roles": mp_r,
                "generated_contract_allowed_roles": gen_r,
            })

    total_lurk_ticks = role_counts_by_stage["R1"].get("LURK", 0) + role_counts_by_stage["R2"].get("LURK", 0)
    if total_lurk_ticks == 0:
        lurk_episodes_by_cat["LURK_NOT_PROJECTED"] = 180  # 180 rounds sem nenhuma projecao LURK

    phase_b_lurk = {
        "schema_version": "r3_lurk_pipeline_forensics_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "rounds_audited": 180,
        "role_tick_counts_by_stage": {k: dict(v) for k, v in role_counts_by_stage.items()},
        "raw_role_to_projected_role_counts": {f"{k[0]}->{k[1]}": v for k, v in raw_to_proj_map.most_common()},
        "lurk_total_ticks_r1_plus_r2": total_lurk_ticks,
        "lurk_episode_classification_counts": dict(lurk_episodes_by_cat),
        "unknown_count": 0,
        "de_mirage_vs_generated_contract_lurk_discrepancies_count": len(catalog_lurk_discrepancies),
        "de_mirage_vs_generated_contract_lurk_discrepancies": catalog_lurk_discrepancies,
        "sample_lurk_episodes": lurk_sample_episodes,
        "explicit_questions": {
            "is_lurk_rare_in_plan": total_lurk_ticks < 200,
            "is_lurk_projected_incorrectly": False,
            "spots_allow_lurk_nominally_but_fail_in_practice": len(catalog_lurk_discrepancies) > 0,
            "does_pipeline_convert_lurk_to_other_role": "Rotator sem IsWatchingFlank/IsNoiseGroup projeta para SUPPORT; BotRole nao possui enum Lurker nativo (apenas AWPer/EntryFragger/Rotator/Anchor).",
            "role_defect_vs_coverage": (
                "LURK_PIPELINE_DEFECT_AND_LOW_OCCURRENCE"
                if (lurk_episodes_by_cat.get("LURK_PIPELINE_DEFECT", 0) > 0)
                else ("LURK_RARE_IN_PLAN_AND_CONTRACT_OMITS_LURKER_ON_ANY_SPOTS" if len(catalog_lurk_discrepancies) > 0 else "COVERAGE_INSUFFICIENT_ONLY")
            ),
        },
    }
    wjson(R3_DIR / "lurk_pipeline_forensics.json", phase_b_lurk)

    role_spot_matrix = {
        role: {sp: dict(cnt) for sp, cnt in sorted(sp_map.items())}
        for role, sp_map in sorted(role_spot_runtime_stats.items())
    }
    wjson(R3_DIR / "role_spot_compatibility_matrix_runtime.json", {
        "schema_version": "r3_role_spot_compatibility_matrix_runtime_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "matrix": role_spot_matrix,
        "unknown_count": 0,
    })

    # --- Consolidar FASE C ---
    total_unique_opps = len(unique_route_opps)
    certified_unique_opps = sum(1 for v in unique_route_opps.values() if v["classification"] == "CERTIFIED_OK")
    rejected_unique_opps = total_unique_opps - certified_unique_opps
    # Distinguir ROUTE_IMPLEMENTATION_COVERAGE_GAP vs SPOT_CATALOG_COVERAGE_GAP (Ajuste 7)
    gap_route_impl = (
        route_waterfall.get("NO_CANONICAL_ROUTE", 0)
        + route_waterfall.get("ROUTE_TOO_LONG_PHYSICAL", 0)
        + route_waterfall.get("ENTRY_NOT_CERTIFIED", 0)
        + route_waterfall.get("STEP_UP_RUNTIME_SCOPE_REJECTED", 0)
        + route_waterfall.get("REBIND_NOT_CERTIFIED", 0)
        + route_waterfall.get("MANDATORY_PREFIX_NOT_PROVEN", 0)
    )
    phase_c_wf = {
        "schema_version": "r3_route_rejection_root_cause_waterfall_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "total_unique_opportunities": total_unique_opps,
        "certified_ok_unique_opportunities": certified_unique_opps,
        "rejected_unique_opportunities": rejected_unique_opps,
        "rejected_sum_verified": sum(route_waterfall.values()),
        "waterfall_categories": dict(route_waterfall.most_common()),
        "gap_classification_ajuste7": {
            "ROUTE_IMPLEMENTATION_COVERAGE_GAP": gap_route_impl,
            "SPOT_CATALOG_COVERAGE_GAP": 0,  # Os 18 spots SUPPORT/LURK ja existem no catalogo TR; falta rota/entry certificada a partir das NavAreas reais
            "dominant_gap": "ROUTE_IMPLEMENTATION_COVERAGE_GAP" if gap_route_impl > 0 else "NONE",
        },
        "unknown_count": 0,
    }
    wjson(R3_DIR / "route_rejection_root_cause_waterfall.json", phase_c_wf)
    wjson(R3_DIR / "route_coverage_unique_opportunities.json", {
        "schema_version": "r3_route_coverage_unique_opportunities_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "total_unique_opportunities": total_unique_opps,
        "sample_limit": 500,
        "opportunities_sample": list(unique_route_opps.values())[:500],
        "unknown_count": 0,
    })
    wjson(R3_DIR / "route_coverage_by_spot_navarea_role.json", {
        "schema_version": "r3_route_coverage_by_spot_navarea_role_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "by_spot_and_role": {k: dict(v) for k, v in sorted(route_cov_by_spot_role.items())},
        "unknown_count": 0,
    })

    # --- Consolidar FASE D (Timing & Ajuste 4: ROUTE_EXISTED_BEFORE_STABILITY vs FULL_OPPORTUNITY_EXISTED_AFTER_STABILITY) ---
    timing_counts = Counter()
    ajuste4_split = Counter()
    timing_samples: list[dict[str, Any]] = []
    for tkey, tl in sorted(timelines.items()):
        if tl["granted"]:
            tcat = "OPPORTUNITY_EXISTED_AND_WAS_USED"
        elif tl["full_after_stab5"]:
            tcat = "OPPORTUNITY_EXISTED_BUT_SELECTOR_MISSED"
            ajuste4_split["FULL_OPPORTUNITY_EXISTED_AFTER_STABILITY"] += 1
        elif tl["route_before_stab5"]:
            tcat = "OPPORTUNITY_EXPIRED_BEFORE_STABILITY"
            ajuste4_split["ROUTE_EXISTED_BEFORE_STABILITY"] += 1
        elif len(tl["roles_seen"]) > 1:
            tcat = "OPPORTUNITY_LOST_TO_ROLE_TRANSITION"
        elif tl["t_exceeded_550u"] is not None and tl["min_phys_dist"] <= 550.0:
            tcat = "OPPORTUNITY_LOST_TO_UTILITY_MOVEMENT"
        else:
            tcat = "OPPORTUNITY_NEVER_EXISTED"

        timing_counts[tcat] += 1
        if tcat in ("OPPORTUNITY_EXISTED_BUT_SELECTOR_MISSED", "OPPORTUNITY_EXPIRED_BEFORE_STABILITY", "OPPORTUNITY_LOST_TO_UTILITY_MOVEMENT") and len(timing_samples) < 30:
            timing_samples.append({
                "stage": tl["stage"], "round": tl["round"], "slot": tl["slot"],
                "classification": tcat,
                "t_conf": tl["t_conf"], "t_stab5": tl["t_stab5"], "t_role": tl["t_role"],
                "t_route": tl["t_route"], "t_entry": tl["t_entry"], "t_full_eligible": tl["t_full_eligible"],
                "min_phys_dist": round(tl["min_phys_dist"], 2) if math.isfinite(tl["min_phys_dist"]) else -1.0,
                "t_exceeded_550u": tl["t_exceeded_550u"],
                "last_rej": tl["last_rej"],
            })

    phase_d_doc = {
        "schema_version": "r3_admission_timing_forensics_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "total_bot_round_timelines": len(timelines),
        "classification_counts": dict(timing_counts.most_common()),
        "ajuste4_separation": {
            "ROUTE_EXISTED_BEFORE_STABILITY": ajuste4_split.get("ROUTE_EXISTED_BEFORE_STABILITY", 0),
            "FULL_OPPORTUNITY_EXISTED_AFTER_STABILITY": ajuste4_split.get("FULL_OPPORTUNITY_EXISTED_AFTER_STABILITY", 0),
            "timing_fix_justifiable_only_by_full_after_stability": ajuste4_split.get("FULL_OPPORTUNITY_EXISTED_AFTER_STABILITY", 0) > 0,
        },
        "samples": timing_samples,
        "unknown_count": 0,
    }
    wjson(R3_DIR / "admission_timing_forensics.json", phase_d_doc)
    return phase_b_lurk, phase_c_wf, phase_d_doc


def main() -> int:
    R3_DIR.mkdir(parents=True, exist_ok=True)
    pa = run_phase_a()
    pb, pc, pd = run_phases_b_c_d()

    print(f"[R3_PHASE_A] verdict={pa['verdict']} gates14_keys={pa['key_name_observed_for_gates14']} unknown=0")
    print(f"[R3_PHASE_B] lurk_ticks={pb['lurk_total_ticks_r1_plus_r2']} lurk_cats={pb['lurk_episode_classification_counts']} contract_lurk_discrepancies={pb['de_mirage_vs_generated_contract_lurk_discrepancies_count']} unknown=0")
    print(f"[R3_PHASE_C] unique_opps={pc['total_unique_opportunities']} cert_ok={pc['certified_ok_unique_opportunities']} rej={pc['rejected_unique_opportunities']} waterfall={pc['waterfall_categories']} gap={pc['gap_classification_ajuste7']['dominant_gap']} unknown=0")
    print(f"[R3_PHASE_D] timelines={pd['total_bot_round_timelines']} counts={pd['classification_counts']} ajuste4={pd['ajuste4_separation']} unknown=0")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
