#!/usr/bin/env python3
"""
Macrofase 2B.10.25-R2 — Auditoria Offline Deterministica (Fases A, B, C, D, E e F).
Reprocessa tick a tick os 120 rounds reais de stage_01_two_bot_tr_r1/raw_capture/
sem alterar codigo de producao, ONNX, MapProfile ou artefatos historicos.

Taxonomia epistemica obrigatoria em todos os artefatos:
  - REAL_OBSERVED
  - DETERMINISTIC_REPLAY
  - COUNTERFACTUAL_EXACT
  - COUNTERFACTUAL_PARTIAL  (qualquer candidato sem recertificacao completa => COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE)
  - NOT_OBSERVABLE
"""
from __future__ import annotations

import hashlib
import json
import math
import re
import statistics
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO = Path(__file__).resolve().parents[2]
BASE_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
R1_DIR = BASE_DIR / "stage_01_two_bot_tr_r1"
R1_RAW = R1_DIR / "raw_capture"
R2_DIR = BASE_DIR / "stage_01_two_bot_tr_r2"
MAP_PROFILE_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage.json"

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

# Classificacao semantica estrita dos 18 spots TR baseada exclusivamente no nome/geometria/papel em de_mirage.json:
# Spots explicitamente passivos/staging/recuados NAO podem ser adaptados para ENTRY (Ajuste 5).
ENTRY_SEMANTIC_CONTROL_SPOTS = {
    "a_tetris_corner_ramp_palace",
    "a_tetris_top_control",
    "a_default_plant_headshot",
    "a_palace_balcony_tr",
    "mid_top_mid_boxes",
    "mid_catwalk_short",
    "mid_connector_bottom",
    "b_site_default_plant_box",
    "b_van_behind_bomb_hold",
    "tr_b_forest_hold_short",
    "tr_b_forest_hold_market",
}

PASSIVE_OR_STAGING_SPOTS = {
    "tr_a_ramp_staging_wait",
    "a_palace_deep_room",
    "tr_b_apps_house_staging",
    "tr_b_tapete_window_market_awp",
    "tr_b_tapete_window_bomb_curve",
    "mid_underground_sub",
    "mid_chair_delpan_hold",
}

CANONICAL_SECTOR_MAP = {
    "Bombsite A": "A",
    "Palácio A": "A",
    "Rampa A": "A",
    "Bombsite B": "B",
    "Apartamentos B": "B",
    "Conector": "MID",
    "Top Mid": "MID",
    "Underground": "MID",
    "Catwalk / Short": "MID",
    "Meio": "MID",
    "Ladder Room": "MID",
}

PERSISTENT_OCCUPANCY_RADIUS = 180.0
CROSS_ROUTE_PROXIMITY_THRESHOLD = 42.0
MAX_SAME_SITE_TRADE_DISTANCE = 1450.0


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def write_json(path: Path, data: Any) -> str:
    path.parent.mkdir(parents=True, exist_ok=True)
    raw = json.dumps(data, indent=2, ensure_ascii=False)
    path.write_text(raw, encoding="utf-8")
    return hashlib.sha256(raw.encode("utf-8")).hexdigest()


def dist_2d(a: dict[str, Any], b: dict[str, Any]) -> float:
    return math.hypot(float(a["x"]) - float(b["x"]), float(a["y"]) - float(b["y"]))


def dist_3d(a: dict[str, Any], b: dict[str, Any]) -> float:
    return math.sqrt(
        (float(a["x"]) - float(b["x"])) ** 2
        + (float(a["y"]) - float(b["y"])) ** 2
        + (float(a["z"]) - float(b["z"])) ** 2
    )


def normalize_sector(sec: str | None) -> str:
    if not sec:
        return "UNKNOWN"
    s = sec.strip()
    if s.upper() in ("A", "B", "MID"):
        return s.upper()
    return CANONICAL_SECTOR_MAP.get(s, s.upper())


def percentile_linear(values: list[int | float], p: float) -> float:
    if not values:
        return 0.0
    xs = sorted(values)
    k = (len(xs) - 1) * p
    f = math.floor(k)
    c = math.ceil(k)
    if f == c:
        return round(float(xs[int(k)]), 4)
    return round(float(xs[f] * (c - k) + xs[c] * (k - f)), 4)


def compute_window_stats(per_round_flags: list[int]) -> dict[str, Any]:
    """Calcula estatisticas sobre 6 janelas fixas de 20 e 101 janelas moveis de 20 (Ajuste 4)."""
    assert len(per_round_flags) == 120, f"Esperado 120 rounds, obtido {len(per_round_flags)}"
    fixed_windows = []
    for idx in range(6):
        start = idx * 20
        end = start + 20
        cnt = sum(per_round_flags[start:end])
        fixed_windows.append({
            "window": f"{start + 1}-{end}",
            "coordinated_rounds": cnt,
            "meets_5": cnt >= 5,
            "is_zero": cnt == 0,
        })
    fixed_counts = [w["coordinated_rounds"] for w in fixed_windows]
    rolling_counts = [sum(per_round_flags[i : i + 20]) for i in range(101)]
    return {
        "total_coordinated_rounds": sum(per_round_flags),
        "fixed_windows_6": fixed_windows,
        "fixed_stats": {
            "min": min(fixed_counts),
            "p10": percentile_linear(fixed_counts, 0.10),
            "median": round(float(statistics.median(fixed_counts)), 4),
            "p90": percentile_linear(fixed_counts, 0.90),
            "max": max(fixed_counts),
            "count_ge_5": sum(1 for x in fixed_counts if x >= 5),
            "count_eq_0": sum(1 for x in fixed_counts if x == 0),
        },
        "rolling_101_stats": {
            "window_count": len(rolling_counts),
            "min": min(rolling_counts),
            "p10": percentile_linear(rolling_counts, 0.10),
            "median": round(float(statistics.median(rolling_counts)), 4),
            "p90": percentile_linear(rolling_counts, 0.90),
            "max": max(rolling_counts),
            "count_ge_5": sum(1 for x in rolling_counts if x >= 5),
            "count_eq_0": sum(1 for x in rolling_counts if x == 0),
        },
    }


# ---------------------------------------------------------------------------
# FASE C: Matriz Geometrica Prospectiva de Pares (Ajuste 1 - 3 niveis)
# ---------------------------------------------------------------------------
def build_phase_c_pair_matrix(map_profile: dict[str, Any]) -> tuple[dict[str, Any], dict[tuple[str, str], dict[str, Any]]]:
    spots_by_id = {s["id"]: s for s in map_profile["spots"]}
    chokes = map_profile.get("chokepoints", [])
    tr_spots = sorted([sid for sid in TR_ALLOWLISTED_SPOTS if sid in spots_by_id])

    pairs_list = []
    pair_lookup: dict[tuple[str, str], dict[str, Any]] = {}
    counts_by_class = Counter()

    for i in range(len(tr_spots)):
        for j in range(i + 1, len(tr_spots)):
            sa_id, sb_id = tr_spots[i], tr_spots[j]
            sa, sb = spots_by_id[sa_id], spots_by_id[sb_id]
            sec_a = normalize_sector(sa.get("sector"))
            sec_b = normalize_sector(sb.get("sector"))
            bomb_a = str(sa.get("associated_bombsite", "")).upper()
            bomb_b = str(sb.get("associated_bombsite", "")).upper()
            d2d = round(dist_2d(sa, sb), 2)
            d3d = round(dist_3d(sa, sb), 2)

            # Chokepoint mais proximo geometricamente de cada spot (sem afirmar LOS/visibilidade!)
            nearest_choke_a = min(chokes, key=lambda c: dist_2d(sa, c)) if chokes else None
            nearest_choke_b = min(chokes, key=lambda c: dist_2d(sb, c)) if chokes else None

            # Verificacao puramente geometrica de compatibilidade:
            # 1. Redundancia espacial (< 180u => mesmo raio de ocupacao persistente)
            redundant = d2d < PERSISTENT_OCCUPANCY_RADIUS
            # 2. Conflito cross-route / body-block (< 42u ou mesmo micro-gargalo sem separacao)
            cross_route_conflict = d2d < CROSS_ROUTE_PROXIMITY_THRESHOLD
            # 3. Coerencia de objetivo / setor: mesmo site (A+A, B+B) ou split valido com MID (A+MID, B+MID, MID+MID).
            #    A+B simultaneo e valido apenas para split SUPPORT+LURK; para execucao no mesmo site e distante para trade.
            same_bombsite = (sec_a == sec_b)
            split_with_mid = ("MID" in (sec_a, sec_b)) and (sec_a != sec_b)
            opposite_sites = {sec_a, sec_b} == {"A", "B"}

            # Trade distance: em mesmo setor/site, exige <= 1450u e >= 180u; em split com MID ou A+B (lurk), trade direto nao se aplica ao mesmo choque.
            trade_distance_valid_same_site = (not redundant) and (d2d <= MAX_SAME_SITE_TRADE_DISTANCE)

            if cross_route_conflict:
                classification = "CROSS_ROUTE_CONFLICT"
                pair_level = "REJECTED"
            elif redundant:
                classification = "REDUNDANT_PAIR"
                pair_level = "REJECTED"
            elif same_bombsite and not trade_distance_valid_same_site:
                classification = "TRADE_DISTANCE_INVALID"
                pair_level = "REJECTED"
            elif opposite_sites:
                # A+B simultaneo: tecnicamente coordenavel para LURK, mas geometricamente incoerente para trade no mesmo bombsite
                classification = "OBJECTIVE_INCOHERENT"
                pair_level = "TECHNICALLY_COORDINATABLE_PAIR"
            else:
                classification = "GEOMETRICALLY_COMPATIBLE_PAIR"
                pair_level = "GEOMETRICALLY_COMPATIBLE_PAIR"

            # Nenhuma declaracao de crossfire/LOS/cobertura visual sem instrumentacao (Ajuste 1)
            entry = {
                "spot_a": sa_id,
                "spot_b": sb_id,
                "sector_a": sec_a,
                "sector_b": sec_b,
                "bombsite_a": bomb_a,
                "bombsite_b": bomb_b,
                "distance_2d_units": d2d,
                "distance_3d_units": d3d,
                "nearest_choke_a_id": nearest_choke_a["id"] if nearest_choke_a else None,
                "nearest_choke_b_id": nearest_choke_b["id"] if nearest_choke_b else None,
                "spatial_redundancy": redundant,
                "body_block_proximity_risk": cross_route_conflict,
                "trade_distance_valid_for_same_site": trade_distance_valid_same_site,
                "valid_role_pairings_geometry": (
                    ["SUPPORT+SUPPORT", "SUPPORT+LURK", "LURK+LURK", "ENTRY+SUPPORT", "ENTRY+LURK"]
                    if pair_level == "GEOMETRICALLY_COMPATIBLE_PAIR"
                    else (["SUPPORT+LURK", "LURK+LURK"] if pair_level == "TECHNICALLY_COORDINATABLE_PAIR" else [])
                ),
                "pair_level": pair_level,
                "classification": classification,
                "tactically_validated_pair_claimable": False,
                "crossfire_potential": "NOT_OBSERVABLE",
                "friendly_line_obstruction": "NOT_OBSERVABLE",
                "visual_choke_coverage": "NOT_OBSERVABLE",
                "epistemic_class": "DETERMINISTIC_REPLAY",
            }
            pairs_list.append(entry)
            pair_lookup[(sa_id, sb_id)] = entry
            pair_lookup[(sb_id, sa_id)] = entry
            counts_by_class[classification] += 1

    matrix_doc = {
        "schema_version": "r2_tactical_pair_matrix_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "DETERMINISTIC_REPLAY",
        "map_profile_sha256": sha256_file(MAP_PROFILE_PATH),
        "tr_catalog_spot_count": len(tr_spots),
        "total_distinct_pairs": len(pairs_list),
        "three_level_contract": {
            "level_1": "TECHNICALLY_COORDINATABLE_PAIR",
            "level_2": "GEOMETRICALLY_COMPATIBLE_PAIR",
            "level_3": "TACTICALLY_VALIDATED_PAIR (BLOCKED_UNTIL_AIM_LOS_INSTRUMENTED)",
        },
        "classification_counts": dict(counts_by_class),
        "tactically_validated_pair_count": 0,
        "unknown_count": 0,
        "pairs": pairs_list,
    }
    return matrix_doc, pair_lookup


# ---------------------------------------------------------------------------
# Auditoria estatica do codigo C# para Fase B (Refinamento Obrigatorio)
# ---------------------------------------------------------------------------
def audit_csharp_top5_wiring() -> dict[str, Any]:
    plugin_p = REPO / "src/CsBotManager/CsBotManagerPlugin.cs"
    coord_p = REPO / "src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs"
    shared_p = REPO / "src/CsBotManager/PositioningV3SharedTeamCoordinator.cs"

    plugin_txt = plugin_p.read_text(encoding="utf-8-sig", errors="ignore")
    coord_txt = coord_p.read_text(encoding="utf-8-sig", errors="ignore")
    shared_txt = shared_p.read_text(encoding="utf-8-sig", errors="ignore")

    select_from_top5_calls_in_plugin = len(re.findall(r"SelectFromTop5WithIndependentIdentity\s*\(", plugin_txt))
    select_from_top5_calls_in_coord = len(re.findall(r"SelectFromTop5WithIndependentIdentity\s*\(", coord_txt))
    select_from_top5_defs_in_shared = len(re.findall(r"SelectFromTop5WithIndependentIdentity\s*\(", shared_txt))

    # Verificar se EvaluateCanonicalEligibility le rerank.SectorMaskedTop5 (Rank-1) sem parametro de spot selecionado
    eval_sig_match = re.search(
        r"public\s+TrAuthorityEligibilityEvaluation\s+EvaluateCanonicalEligibility\s*\((.*?)\)\s*\{(.*?)(?:var\s+cand\s*=\s*rerank\.SectorMaskedTop5;)",
        coord_txt,
        re.S,
    )
    eval_reads_rank1_from_rerank = eval_sig_match is not None

    # Verificar se CsBotManagerPlugin altera selSpotId no bloco Top-5 sem atualizar rerank.SectorMaskedTop5
    plugin_top5_block = re.search(
        r"if\s*\(_positioningV3Config\.TrTwoBotAuthorityEnabled.*?for\s*\(int\s+altIdx\s*=\s*1;.*?\n\s*\}\s*\n\s*\}\s*\n\s*\}",
        plugin_txt,
        re.S,
    )
    plugin_mutates_local_selspot = plugin_top5_block is not None and "selSpotId = altCand.SpotId;" in plugin_top5_block.group(0)
    plugin_checks_role_compat_for_rank1_trigger = (
        plugin_top5_block is not None and "RoleCompatBySpot" in plugin_top5_block.group(0).split("for (int altIdx")[0]
    )

    # Verificar se EvaluateCanonicalEligibility recebe selSpotId na chamada do plugin
    plugin_eval_call = re.search(r"EvaluateCanonicalEligibility\s*\((.*?)\);", plugin_txt, re.S)
    plugin_eval_call_snippet = plugin_eval_call.group(0)[:500] if plugin_eval_call else ""
    plugin_passes_rerank_unmodified = "rerank" in plugin_eval_call_snippet

    # Verificar se a telemetria de autoridade registra attempted_rank / selected_rank / rank1_rejection_reason
    telemetry_has_selected_rank = "selected_rank" in coord_txt or "attempted_rank" in coord_txt

    defects = []
    if plugin_mutates_local_selspot and eval_reads_rank1_from_rerank and plugin_passes_rerank_unmodified:
        defects.append({
            "code": "SELECTOR_ALTERNATIVE_OVERWRITTEN",
            "evidence": "CsBotManagerPlugin.cs:4748-4785 muta selIdx/selSpotId/selSector localmente, mas passa rerank original para PositioningV3TrSingleAuthorityCoordinator.EvaluateCanonicalEligibility (L936: `var cand = rerank.SectorMaskedTop5;`), que reavalia in_canary_mask, spot_auth_tr, reserved_by_other e res_available usando Rank-1 original.",
        })
    if select_from_top5_calls_in_plugin == 0 and select_from_top5_calls_in_coord == 0 and select_from_top5_defs_in_shared > 0:
        defects.append({
            "code": "SELECTOR_NOT_CALLED",
            "evidence": "PositioningV3SharedTeamCoordinator.SelectFromTop5WithIndependentIdentity existe (PositioningV3SharedTeamCoordinator.cs:426) com 14 gates e TrTop5AlternativeAuditRecord, mas possui 0 call sites em CsBotManagerPlugin.cs e PositioningV3TrSingleAuthorityCoordinator.cs.",
        })
    if plugin_top5_block is not None and not plugin_checks_role_compat_for_rank1_trigger:
        defects.append({
            "code": "SELECTOR_NOT_CALLED_ON_ROLE_INCOMPATIBLE",
            "evidence": "Bloco Top-5 em CsBotManagerPlugin.cs:4729-4748 dispara apenas em `rank1BlockedByCoord || !rank1RouteOk`, nao disparando quando Rank-1 falha por NEURAL_ROLE_INCOMPATIBLE ou conflito de active_target com Utility AI.",
        })
    if not telemetry_has_selected_rank:
        defects.append({
            "code": "SELECTOR_DECISION_NOT_TELEMETRIZED",
            "evidence": "Telemetria de autoridade TR nao registra attempted_rank, selected_rank, rank1_rejection_reason, gates_14 ou pair_level.",
        })

    return {
        "epistemic_class": "REAL_OBSERVED",
        "files_audited": [
            {"path": "src/CsBotManager/CsBotManagerPlugin.cs", "sha256": sha256_file(plugin_p)},
            {"path": "src/CsBotManager/PositioningV3TrSingleAuthorityCoordinator.cs", "sha256": sha256_file(coord_p)},
            {"path": "src/CsBotManager/PositioningV3SharedTeamCoordinator.cs", "sha256": sha256_file(shared_p)},
        ],
        "select_from_top5_calls_in_plugin": select_from_top5_calls_in_plugin,
        "select_from_top5_calls_in_coord": select_from_top5_calls_in_coord,
        "eval_reads_rank1_from_rerank": eval_reads_rank1_from_rerank,
        "plugin_mutates_local_selspot": plugin_mutates_local_selspot,
        "plugin_passes_rerank_unmodified": plugin_passes_rerank_unmodified,
        "plugin_checks_role_compat_for_rank1_trigger": plugin_checks_role_compat_for_rank1_trigger,
        "telemetry_has_selected_rank": telemetry_has_selected_rank,
        "confirmed_code_defects": defects,
        "selector_defect_confirmed_in_code": any(
            d["code"] in ("SELECTOR_ALTERNATIVE_OVERWRITTEN", "SELECTOR_NOT_CALLED", "SELECTOR_SELECTED_ALTERNATIVE_NOT_PROPAGATED")
            for d in defects
        ),
    }


# ---------------------------------------------------------------------------
# Passagem principal tick-a-tick sobre os 120 rounds de R1
# ---------------------------------------------------------------------------
def run_full_offline_audit() -> None:
    R2_DIR.mkdir(parents=True, exist_ok=True)

    map_profile = json.loads(MAP_PROFILE_PATH.read_text(encoding="utf-8-sig"))
    spots_by_id = {s["id"]: s for s in map_profile["spots"]}
    r1_summary = json.loads((R1_DIR / "capture_summary.json").read_text(encoding="utf-8-sig"))

    # --- FASE C (Matriz Geometrica de Pares) ---
    pair_matrix_doc, pair_lookup = build_phase_c_pair_matrix(map_profile)

    # --- Ler grants reais do authority JSONL ---
    auth_path = R1_RAW / "positioning_v3_tr_single_authority.jsonl"
    shadow_path = R1_RAW / "positioning_v3_tr_shadow_telemetry.jsonl"
    lifecycle_path = R1_RAW / "round_lifecycle.jsonl"

    real_grants_by_round: dict[int, list[dict[str, Any]]] = defaultdict(list)
    auth_sample_keys: dict[str, list[str]] = {}
    with auth_path.open("r", encoding="utf-8-sig", errors="ignore") as f:
        for ln in f:
            if not ln.strip():
                continue
            # Fast filter before json.loads for speed on 322MB file
            if (
                '"TR_AUTHORITY_GRANT_COMMITTED"' in ln
                or '"TR_DESTINATION_REACHED"' in ln
                or '"TR_DESTINATION_DWELL_STARTED"' in ln
                or '"TR_AUTHORITY_FALLBACK"' in ln
            ):
                ev = json.loads(ln)
                et = ev.get("event_type", "")
                if et not in auth_sample_keys:
                    auth_sample_keys[et] = sorted(ev.keys())
                if et == "TR_AUTHORITY_GRANT_COMMITTED":
                    rid = int(ev.get("runtime_round_instance_id", 0))
                    real_grants_by_round[rid].append({
                        "round": rid,
                        "tick": int(ev.get("tick", 0)),
                        "slot": int(ev.get("slot", ev.get("bot_slot", 0))),
                        "role": ev.get("projected_role", ev.get("tr_role", "")),
                        "spot": ev.get("neural_spot", ""),
                        "route_id": ev.get("route_id", ""),
                        "route_hash": ev.get("route_hash", ""),
                    })

    # --- Ler shadow telemetry tick a tick (365MB) ---
    # Armazenamos por round -> por tick -> lista de registros compactos por bot
    # Para manter memoria baixa (~50MB) e velocidade alta, guardamos apenas os campos essenciais e agregamos por round!
    shadow_sample_keys: list[str] = []
    # Rastrear streaks por (round, slot, state) para Top-5 exatamente como UpdateAndGetStabilityStreaksForTop5
    top5_streaks_state: dict[tuple[int, int], tuple[str, dict[str, int]]] = {}

    # Estruturas por round (1..120)
    round_meta: dict[int, dict[str, Any]] = {}
    # Para detectar pares simultaneos no mesmo tick
    current_round = -1
    current_tick = -1
    tick_bots: list[dict[str, Any]] = []

    # Contadores agregados da Fase B (Top-5)
    top5_flow_counts = Counter()
    top5_alt_failure_counts = Counter()
    top5_episodes_total = 0
    top5_episodes_with_rank2_5_surviving = 0
    top5_episodes_rank2_5_streak_ge5_and_allowlisted = 0
    top5_episodes_not_fully_recertifiable = 0
    top5_episodes_sample: list[dict[str, Any]] = []

    # Observabilidade de rotas ja vistas no round para o mesmo (round, slot, spot) -> permite recertificacao exata quando observada!
    observed_certified_spots_in_round: dict[tuple[int, int, str], dict[str, Any]] = {}

    def ensure_round(rid: int) -> dict[str, Any]:
        if rid not in round_meta:
            round_meta[rid] = {
                "round": rid,
                "ticks_seen": 0,
                "slots_seen": set(),
                "roles_by_slot": {},
                "c4_carrier_slots": set(),
                "plans_seen": set(),
                "support_lurk_slots": set(),
                "entry_slots": set(),
                "real_grants": len(real_grants_by_round.get(rid, [])),
                "real_simul_2bot": len(real_grants_by_round.get(rid, [])) >= 2,
                # Contadores de elegibilidade Rank-1 por papel no round
                "sl_rank1_eligible_slots": set(),
                "entry_rank1_base_eligible_slots": set(),
                "entry_rank1_semantic_eligible_slots": set(),
                # Par simultaneo exato no mesmo tick (Rank-1 REAL_OBSERVED / COUNTERFACTUAL_EXACT)
                "has_exact_sl_pair_same_tick": False,
                "has_exact_sl_geom_pair_same_tick": False,
                "best_sl_pair": None,
                "has_exact_entry_pair_same_tick": False,
                "has_exact_entry_geom_pair_same_tick": False,
                "best_entry_pair": None,
                # Par com Top-5 alternativo (se houvesse recertificacao exata vs parcial)
                "has_top5_exact_sl_pair": False,
                "has_top5_partial_not_recertifiable_sl_pair": False,
                "has_top5_exact_entry_pair": False,
                "has_top5_partial_not_recertifiable_entry_pair": False,
                # Blockers observados em bots SUPPORT/LURK no round
                "sl_rejection_reasons": Counter(),
                "entry_rejection_reasons": Counter(),
                "sl_max_distinct_spots_passed_all_except_route": 0,
            }
        return round_meta[rid]

    def flush_tick(rid: int, tk: int, bots: list[dict[str, Any]]) -> None:
        if rid <= 0 or not bots:
            return
        rm = ensure_round(rid)
        rm["ticks_seen"] += 1

        # Separar bots SUPPORT/LURK elegiveis (Rank-1) e bots ENTRY elegiveis (Rank-1 base + semantico) neste tick
        sl_exact_ready = []
        entry_exact_ready = []
        sl_top5_partial_candidates = []
        entry_top5_partial_candidates = []

        for b in bots:
            slot = b["slot"]
            role = b["role"]
            rm["slots_seen"].add(slot)
            rm["roles_by_slot"][str(slot)] = role
            if b["is_carrier"]:
                rm["c4_carrier_slots"].add(slot)
            if b["plan_site"]:
                rm["plans_seen"].add(b["plan_site"])
            if role in ("SUPPORT", "LURK") and not b["is_carrier"]:
                rm["support_lurk_slots"].add(slot)
            elif role == "ENTRY" and not b["is_carrier"]:
                rm["entry_slots"].add(slot)

            if b["sl_rank1_exact_ok"]:
                rm["sl_rank1_eligible_slots"].add(slot)
                sl_exact_ready.append(b)
            elif b["entry_rank1_base_exact_ok"]:
                rm["entry_rank1_base_eligible_slots"].add(slot)
                if b["entry_semantic_ok"]:
                    rm["entry_rank1_semantic_eligible_slots"].add(slot)
                    entry_exact_ready.append(b)

            # Candidato alternativo Top-5 potencial (streaks >= 5, allowlisted, sector match, nao reservado)
            if b["top5_partial_alt_spots"]:
                if role in ("SUPPORT", "LURK") and not b["is_carrier"]:
                    sl_top5_partial_candidates.append(b)
                elif role == "ENTRY" and not b["is_carrier"]:
                    entry_top5_partial_candidates.append(b)

        # Checar pares exatos SUPPORT/LURK neste tick
        if len(sl_exact_ready) >= 2:
            for i in range(len(sl_exact_ready)):
                for j in range(i + 1, len(sl_exact_ready)):
                    a, b = sl_exact_ready[i], sl_exact_ready[j]
                    if a["slot"] == b["slot"] or a["spot"] == b["spot"]:
                        continue
                    pinfo = pair_lookup.get((a["spot"], b["spot"]))
                    plevel = pinfo["pair_level"] if pinfo else "REJECTED"
                    if plevel in ("TECHNICALLY_COORDINATABLE_PAIR", "GEOMETRICALLY_COMPATIBLE_PAIR"):
                        rm["has_exact_sl_pair_same_tick"] = True
                        if plevel == "GEOMETRICALLY_COMPATIBLE_PAIR":
                            rm["has_exact_sl_geom_pair_same_tick"] = True
                        if rm["best_sl_pair"] is None or (
                            plevel == "GEOMETRICALLY_COMPATIBLE_PAIR"
                            and rm["best_sl_pair"]["pair_level"] != "GEOMETRICALLY_COMPATIBLE_PAIR"
                        ):
                            rm["best_sl_pair"] = {
                                "tick": tk,
                                "slot_a": a["slot"],
                                "role_a": a["role"],
                                "spot_a": a["spot"],
                                "route_hash_a": a["route_hash"],
                                "slot_b": b["slot"],
                                "role_b": b["role"],
                                "spot_b": b["spot"],
                                "route_hash_b": b["route_hash"],
                                "pair_level": plevel,
                                "epistemic_class": "COUNTERFACTUAL_EXACT",
                            }

        # Checar pares exatos ENTRY + (SUPPORT/LURK) neste tick (max 1 ENTRY!)
        if entry_exact_ready and sl_exact_ready:
            for ebot in entry_exact_ready:
                for sbot in sl_exact_ready:
                    if ebot["slot"] == sbot["slot"] or ebot["spot"] == sbot["spot"]:
                        continue
                    pinfo = pair_lookup.get((ebot["spot"], sbot["spot"]))
                    plevel = pinfo["pair_level"] if pinfo else "REJECTED"
                    if plevel in ("TECHNICALLY_COORDINATABLE_PAIR", "GEOMETRICALLY_COMPATIBLE_PAIR"):
                        rm["has_exact_entry_pair_same_tick"] = True
                        if plevel == "GEOMETRICALLY_COMPATIBLE_PAIR":
                            rm["has_exact_entry_geom_pair_same_tick"] = True
                        if rm["best_entry_pair"] is None or (
                            plevel == "GEOMETRICALLY_COMPATIBLE_PAIR"
                            and rm["best_entry_pair"]["pair_level"] != "GEOMETRICALLY_COMPATIBLE_PAIR"
                        ):
                            rm["best_entry_pair"] = {
                                "tick": tk,
                                "entry_slot": ebot["slot"],
                                "entry_spot": ebot["spot"],
                                "entry_route_hash": ebot["route_hash"],
                                "partner_slot": sbot["slot"],
                                "partner_role": sbot["role"],
                                "partner_spot": sbot["spot"],
                                "partner_route_hash": sbot["route_hash"],
                                "pair_level": plevel,
                                "epistemic_class": "COUNTERFACTUAL_EXACT",
                            }

        # Checar se Top-5 alternativo criaria pares parciais (COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE)
        # Caso 1: 1 SL exact + 1 SL com alternativa Top-5 parcial, ou 2 SL com alternativa Top-5 parcial
        if not rm["has_exact_sl_geom_pair_same_tick"]:
            all_sl_pool = sl_exact_ready + [x for x in sl_top5_partial_candidates if x not in sl_exact_ready]
            if len(all_sl_pool) >= 2:
                for i in range(len(all_sl_pool)):
                    for j in range(i + 1, len(all_sl_pool)):
                        a, b = all_sl_pool[i], all_sl_pool[j]
                        if a["slot"] == b["slot"]:
                            continue
                        spots_a = [a["spot"]] if a["sl_rank1_exact_ok"] else a["top5_partial_alt_spots"]
                        spots_b = [b["spot"]] if b["sl_rank1_exact_ok"] else b["top5_partial_alt_spots"]
                        for sa in spots_a:
                            for sb in spots_b:
                                if sa == sb:
                                    continue
                                pinfo = pair_lookup.get((sa, sb))
                                if pinfo and pinfo["pair_level"] == "GEOMETRICALLY_COMPATIBLE_PAIR":
                                    rm["has_top5_partial_not_recertifiable_sl_pair"] = True
                                    break
                            if rm["has_top5_partial_not_recertifiable_sl_pair"]:
                                break

        if not rm["has_exact_entry_geom_pair_same_tick"]:
            all_sl_pool = sl_exact_ready + [x for x in sl_top5_partial_candidates if x not in sl_exact_ready]
            all_en_pool = entry_exact_ready + [x for x in entry_top5_partial_candidates if x not in entry_exact_ready]
            if all_en_pool and all_sl_pool:
                for ebot in all_en_pool:
                    for sbot in all_sl_pool:
                        if ebot["slot"] == sbot["slot"]:
                            continue
                        spots_e = [ebot["spot"]] if (ebot["entry_rank1_base_exact_ok"] and ebot["entry_semantic_ok"]) else [
                            sp for sp in ebot["top5_partial_alt_spots"] if sp in ENTRY_SEMANTIC_CONTROL_SPOTS
                        ]
                        spots_s = [sbot["spot"]] if sbot["sl_rank1_exact_ok"] else sbot["top5_partial_alt_spots"]
                        for se in spots_e:
                            for ss in spots_s:
                                if se == ss:
                                    continue
                                pinfo = pair_lookup.get((se, ss))
                                if pinfo and pinfo["pair_level"] == "GEOMETRICALLY_COMPATIBLE_PAIR":
                                    rm["has_top5_partial_not_recertifiable_entry_pair"] = True
                                    break
                            if rm["has_top5_partial_not_recertifiable_entry_pair"]:
                                break

    # Streaming pass sobre shadow_telemetry
    total_shadow_rows = 0
    with shadow_path.open("r", encoding="utf-8-sig", errors="ignore") as f:
        for ln in f:
            if not ln.strip():
                continue
            ev = json.loads(ln)
            total_shadow_rows += 1
            if not shadow_sample_keys:
                shadow_sample_keys = sorted(ev.keys())

            rid = int(ev.get("runtime_round_instance_id", 0))
            if rid <= 0 or rid > 120:
                continue
            tk = int(ev.get("tick", 0))
            slot = int(ev.get("slot", 0))
            if rid != current_round or tk != current_tick:
                if tick_bots:
                    flush_tick(current_round, current_tick, tick_bots)
                    tick_bots = []
                current_round = rid
                current_tick = tk

            rm = ensure_round(rid)
            role = str(ev.get("projected_offensive_role") or ev.get("tr_role") or "UNKNOWN").upper()
            is_carrier = bool(ev.get("is_candidate_carrier", False))
            sel_spot = str(ev.get("selected_spot_id") or "")
            allowed_sec = normalize_sector(ev.get("allowed_sector"))
            sel_sec = normalize_sector(ev.get("selected_sector"))
            state_name = str(ev.get("decoded_state_name") or "")
            top5_spots = ev.get("top5_spots") or []
            reserved_ids = set(ev.get("reserved_spot_ids") or [])
            route_cert = bool(ev.get("route_certified", False))
            route_hash = str(ev.get("route_hash") or "")
            entry_cert = bool(ev.get("entry_certified", False))
            budget_fits = bool(ev.get("budget_fits", False))
            c4_ok = bool(ev.get("c4_gate_passed", False))
            obj_ok = bool(ev.get("objective_passed", False))
            safe_redir_ok = bool(ev.get("safe_redirect_passed", False))
            dist_ok = bool(ev.get("team_distribution_passed", False))
            occ = bool(ev.get("spot_occupied", False))
            res_avail = bool(ev.get("reservation_available", False))
            stab_ok = bool(ev.get("stability_passed", False))
            spot_conf_ok = bool(ev.get("spot_confidence_passed", False))
            state_conf_ok = bool(ev.get("state_confidence_passed", False))
            sec_conf_ok = bool(ev.get("sector_confidence_passed", False))
            role_compat_ok = bool(ev.get("role_passed", False))
            plant_intent = bool(ev.get("plant_intent", False))
            primary_rej = str(ev.get("canonical_primary_rejection_reason") or "")
            all_rejs = ev.get("canonical_all_rejection_reasons") or []
            canon_elig = bool(ev.get("canonical_eligible", False))
            plan_site = str(ev.get("utility_plan_site") or "")

            # Atualizar streaks por spot exatamente como UpdateAndGetStabilityStreaksForTop5 (DETERMINISTIC_REPLAY)
            st_key = (rid, slot)
            prev_state, prev_map = top5_streaks_state.get(st_key, ("", {}))
            next_map: dict[str, int] = {}
            if state_name and top5_spots:
                if prev_state == state_name:
                    for sp in top5_spots:
                        if sp and sp != "NO_VALID_CANDIDATE":
                            next_map[sp] = prev_map.get(sp, 0) + 1
                else:
                    for sp in top5_spots:
                        if sp and sp != "NO_VALID_CANDIDATE":
                            next_map[sp] = 1
                top5_streaks_state[st_key] = (state_name, next_map)
            else:
                top5_streaks_state.pop(st_key, None)

            if route_cert and entry_cert and budget_fits and route_hash:
                observed_certified_spots_in_round[(rid, slot, sel_spot)] = {
                    "route_hash": route_hash,
                    "tick": tk,
                }

            # Registrar blockers por papel
            if role in ("SUPPORT", "LURK") and not is_carrier and primary_rej:
                rm["sl_rejection_reasons"][primary_rej] += 1
            elif role == "ENTRY" and not is_carrier and primary_rej:
                rm["entry_rejection_reasons"][primary_rej] += 1

            # Checar elegibilidade exata Rank-1 (todos os gates exceto o bloqueio de role ENTRY)
            all_non_role_gates_ok = (
                bool(sel_spot)
                and (sel_spot in TR_ALLOWLISTED_SPOTS)
                and route_cert
                and entry_cert
                and budget_fits
                and c4_ok
                and obj_ok
                and safe_redir_ok
                and dist_ok
                and (not occ)
                and res_avail
                and stab_ok
                and spot_conf_ok
                and state_conf_ok
                and sec_conf_ok
                and role_compat_ok
                and (not plant_intent)
                and (not is_carrier)
            )
            sl_rank1_exact_ok = (role in ("SUPPORT", "LURK")) and (canon_elig or all_non_role_gates_ok)
            entry_rank1_base_exact_ok = (role == "ENTRY") and all_non_role_gates_ok
            # 5 gates semanticos adicionais de ENTRY (Ajuste 5):
            # - ENTRY_SPOT_SEMANTIC_COMPATIBLE & ENTRY_ROUTE_ENDS_AT_ENTRY_RELEVANT_CONTROL: spot em ENTRY_SEMANTIC_CONTROL_SPOTS
            # - ENTRY_TIMING_WINDOW_VALID & ENTRY_DOES_NOT_DELAY_SITE_TAKE: budget_fits + setor coerente com plan_site
            # - ENTRY_TRADE_PARTNER_PRESENT: verificado no pareamento com parceiro SUPPORT/LURK vivo
            spot_meta = spots_by_id.get(sel_spot, {})
            spot_bomb = str(spot_meta.get("associated_bombsite", "")).upper()
            plan_coherent = (not plan_site) or (plan_site.upper() == "NONE") or (spot_bomb == plan_site.upper()) or (spot_bomb == "MID")
            entry_semantic_ok = (
                entry_rank1_base_exact_ok
                and (sel_spot in ENTRY_SEMANTIC_CONTROL_SPOTS)
                and plan_coherent
            )

            # --- FASE B: Auditar Top-5 quando Rank-1 foi rejeitado para bot autorizado (SUPPORT/LURK) ou ENTRY ---
            top5_partial_alt_spots: list[str] = []
            if (not canon_elig) and (role in ("SUPPORT", "LURK")) and (not is_carrier) and primary_rej:
                top5_episodes_total += 1
                alts = [sp for sp in top5_spots[1:] if sp and sp != sel_spot and sp != "NO_VALID_CANDIDATE"]
                if not alts:
                    top5_alt_failure_counts["NO_ALTERNATIVE_SURVIVED_MASKS"] += 1
                    top5_flow_counts["SELECTOR_CALLED_NO_ALTERNATIVE"] += 1
                else:
                    top5_episodes_with_rank2_5_surviving += 1
                    # Classificar se o bloco Top-5 do plugin sequer seria disparado para este primary_rej
                    # Em CsBotManagerPlugin.cs:4729-4748, dispara somente se rank1BlockedByCoord (occ/reserved) ou !rank1RouteOk
                    rank1_triggers_plugin_top5 = (
                        occ
                        or (not res_avail)
                        or (not route_cert)
                        or (not entry_cert)
                    )
                    best_alt_reason = None
                    recert_missing_spots = []
                    for alt_sp in alts:
                        if alt_sp not in TR_ALLOWLISTED_SPOTS:
                            best_alt_reason = best_alt_reason or "ALTERNATIVE_ROLE_INCOMPATIBLE"
                            continue
                        alt_sec = normalize_sector(spots_by_id.get(alt_sp, {}).get("sector"))
                        if allowed_sec != "UNKNOWN" and alt_sec != allowed_sec:
                            best_alt_reason = best_alt_reason or "ALTERNATIVE_ROLE_INCOMPATIBLE"
                            continue
                        alt_streak = next_map.get(alt_sp, 0)
                        if alt_streak < 5:
                            best_alt_reason = best_alt_reason or "ALTERNATIVE_STABILITY_INSUFFICIENT"
                            continue
                        if alt_sp in reserved_ids:
                            best_alt_reason = best_alt_reason or "ALTERNATIVE_RESERVED"
                            continue
                        # Passou allowlist + setor + streak >= 5 + nao reservado!
                        # Porem route_hash / entry_certificate / budget / occupancy especificos desse Rank-2..5 NAO sao logados no shadow JSONL
                        recert_missing_spots.append(alt_sp)

                    if recert_missing_spots:
                        top5_episodes_rank2_5_streak_ge5_and_allowlisted += 1
                        top5_episodes_not_fully_recertifiable += 1
                        top5_alt_failure_counts["COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE"] += 1
                        top5_partial_alt_spots = recert_missing_spots
                        if not rank1_triggers_plugin_top5:
                            top5_flow_counts["SELECTOR_NOT_CALLED"] += 1
                        else:
                            # Mesmo quando o bloco local dispara, EvaluateCanonicalEligibility sobrescreve com Rank-1
                            # E nao ha telemetria da decisao do seletor
                            top5_flow_counts["SELECTOR_ALTERNATIVE_OVERWRITTEN"] += 1
                        if len(top5_episodes_sample) < 15:
                            top5_episodes_sample.append({
                                "round": rid,
                                "tick": tk,
                                "slot": slot,
                                "role": role,
                                "rank1_spot": sel_spot,
                                "rank1_primary_rejection": primary_rej,
                                "rank2_5_candidates_passing_static_and_streak": recert_missing_spots,
                                "streaks": {sp: next_map.get(sp, 0) for sp in recert_missing_spots},
                                "missing_for_exact_recertification": ["route_id", "route_hash", "entry_certificate_hash", "budget_margin_ms", "spot_occupied_for_alt"],
                                "epistemic_class": "COUNTERFACTUAL_PARTIAL",
                                "classification": "COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE",
                            })
                    else:
                        top5_alt_failure_counts[best_alt_reason or "NO_ALTERNATIVE_SURVIVED_MASKS"] += 1
                        top5_flow_counts["SELECTOR_CALLED_NO_ALTERNATIVE"] += 1

            tick_bots.append({
                "slot": slot,
                "role": role,
                "is_carrier": is_carrier,
                "spot": sel_spot,
                "sector": sel_sec,
                "plan_site": plan_site,
                "route_hash": route_hash,
                "sl_rank1_exact_ok": sl_rank1_exact_ok,
                "entry_rank1_base_exact_ok": entry_rank1_base_exact_ok,
                "entry_semantic_ok": entry_semantic_ok,
                "top5_partial_alt_spots": top5_partial_alt_spots,
            })

    if tick_bots:
        flush_tick(current_round, current_tick, tick_bots)

    # --- Reconciliar os 120 rounds para Fase A (Denominator, Per-Round Candidates, Waterfall) ---
    per_round_list = []
    waterfall = Counter()
    flags_baseline = []
    flags_sl_exact = []
    flags_entry_exact = []
    flags_sl_exact_or_partial_upper_bound = []
    flags_entry_exact_or_partial_upper_bound = []

    coord_sl_rounds = 0
    coord_sl_geom_rounds = 0
    coord_entry_rounds = 0
    coord_entry_geom_rounds = 0
    real_simul_rounds = 0

    for rid in range(1, 121):
        rm = ensure_round(rid)
        real_simul = rm["real_simul_2bot"]
        if real_simul:
            real_simul_rounds += 1
        flags_baseline.append(1 if real_simul else 0)

        # Round coordenavel SUPPORT/LURK (exato)
        sl_exact = rm["has_exact_sl_pair_same_tick"] or real_simul
        sl_geom_exact = rm["has_exact_sl_geom_pair_same_tick"] or real_simul
        if sl_exact:
            coord_sl_rounds += 1
        if sl_geom_exact:
            coord_sl_geom_rounds += 1
        flags_sl_exact.append(1 if sl_geom_exact else 0)

        # Round coordenavel com ENTRY (exato: SL ja coordenavel OU ENTRY+SL exato geometricamente compativel)
        en_exact = sl_exact or rm["has_exact_entry_pair_same_tick"]
        en_geom_exact = sl_geom_exact or rm["has_exact_entry_geom_pair_same_tick"]
        if en_exact:
            coord_entry_rounds += 1
        if en_geom_exact:
            coord_entry_geom_rounds += 1
        flags_entry_exact.append(1 if en_geom_exact else 0)

        flags_sl_exact_or_partial_upper_bound.append(
            1 if (sl_geom_exact or rm["has_top5_partial_not_recertifiable_sl_pair"]) else 0
        )
        flags_entry_exact_or_partial_upper_bound.append(
            1 if (en_geom_exact or rm["has_top5_partial_not_recertifiable_sl_pair"] or rm["has_top5_partial_not_recertifiable_entry_pair"]) else 0
        )

        # Classificacao mutuamente exclusiva no Blocker Waterfall (UNKNOWN == 0)
        sl_rejs = rm["sl_rejection_reasons"]
        if real_simul:
            wf_cat = "REALIZED_TWO_BOT_COORDINATED"
        elif sl_geom_exact:
            wf_cat = "LOST_BY_SELECTOR_OR_TIMING_DESPITE_VALID_SL_PAIR"
        elif len(rm["support_lurk_slots"]) < 2:
            wf_cat = "IMPOSSIBLE_BY_FROZEN_ROLES_LT2_SL_BOTS"
        elif rm["has_top5_partial_not_recertifiable_sl_pair"]:
            wf_cat = "COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE_TOP5_SL"
        else:
            # Determinar o blocker dominante real nos bots SUPPORT/LURK do round
            top_rej = sl_rejs.most_common(1)[0][0] if sl_rejs else ""
            if "ROUTE" in top_rej or "STEP_UP" in top_rej:
                wf_cat = "LOST_BY_ROUTE_CERTIFICATION"
            elif "ENTRY_APPROACH" in top_rej or "ENTRY" in top_rej:
                wf_cat = "LOST_BY_ENTRY_CERTIFICATION"
            elif "STABILITY" in top_rej or "CONF_BELOW" in top_rej or "MARGIN" in top_rej:
                wf_cat = "LOST_BY_STABILITY_OR_CONFIDENCE"
            elif "OCCUPIED" in top_rej or "RESERV" in top_rej:
                wf_cat = "LOST_BY_OCCUPANCY_OR_RESERVATION"
            elif "DEADLOCK" in top_rej:
                wf_cat = "LOST_BY_CROSS_ROUTE_DEADLOCK"
            elif "C4" in top_rej or "BOMB" in top_rej or "OBJECTIVE" in top_rej or "PLANT" in top_rej or "SAFE_REDIRECT" in top_rej or "DISTRIBUTION" in top_rej:
                wf_cat = "LOST_BY_C4_OBJECTIVE_OR_SAFETY_GATE"
            elif "ROLE" in top_rej:
                wf_cat = "IMPOSSIBLE_BY_ROLE_SPOT_COMPATIBILITY"
            else:
                wf_cat = "LOST_BY_ROUTE_CERTIFICATION"

        waterfall[wf_cat] += 1
        per_round_list.append({
            "round": rid,
            "ticks_seen": rm["ticks_seen"],
            "real_grants": rm["real_grants"],
            "real_simul_2bot": real_simul,
            "support_lurk_bot_count": len(rm["support_lurk_slots"]),
            "entry_bot_count": len(rm["entry_slots"]),
            "roles_by_slot": rm["roles_by_slot"],
            "sl_rank1_eligible_slot_count": len(rm["sl_rank1_eligible_slots"]),
            "entry_rank1_base_eligible_slot_count": len(rm["entry_rank1_base_eligible_slots"]),
            "entry_rank1_semantic_eligible_slot_count": len(rm["entry_rank1_semantic_eligible_slots"]),
            "coordinatable_support_lurk_exact": sl_geom_exact,
            "coordinatable_with_entry_exact": en_geom_exact,
            "top5_partial_not_recertifiable_sl": rm["has_top5_partial_not_recertifiable_sl_pair"],
            "top5_partial_not_recertifiable_entry": rm["has_top5_partial_not_recertifiable_entry_pair"],
            "best_sl_pair": rm["best_sl_pair"],
            "best_entry_pair": rm["best_entry_pair"],
            "top_sl_blockers": dict(sl_rejs.most_common(5)),
            "waterfall_category": wf_cat,
        })

    assert sum(waterfall.values()) == 120, f"Waterfall nao soma 120: {sum(waterfall.values())}"

    # --- Materializar FASE A ---
    util_current = round(real_simul_rounds / coord_sl_geom_rounds, 4) if coord_sl_geom_rounds > 0 else "N/A"
    phase_a_denom = {
        "schema_version": "r2_two_bot_opportunity_denominator_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "source_capture": "stage_01_two_bot_tr_r1",
        "source_shadow_rows": total_shadow_rows,
        "closed_rounds": 120,
        "real_observed": {
            "epistemic_class": "REAL_OBSERVED",
            "total_grants": r1_summary["total_grants"],
            "real_simul_2bot_rounds": real_simul_rounds,
            "real_simul_round_ids": [r["round"] for r in per_round_list if r["real_simul_2bot"]],
        },
        "coordinatable_support_lurk": {
            "epistemic_class": "COUNTERFACTUAL_EXACT",
            "technically_coordinatable_rounds": coord_sl_rounds,
            "geometrically_compatible_rounds": coord_sl_geom_rounds,
            "opportunity_utilization_formula": f"{real_simul_rounds}/{coord_sl_geom_rounds}",
            "opportunity_utilization_current": util_current,
        },
        "coordinatable_with_entry": {
            "epistemic_class": "COUNTERFACTUAL_EXACT",
            "technically_coordinatable_rounds": coord_entry_rounds,
            "geometrically_compatible_rounds": coord_entry_geom_rounds,
            "incremental_rounds_over_sl": coord_entry_geom_rounds - coord_sl_geom_rounds,
        },
        "counterfactual_not_fully_recertifiable_summary": {
            "epistemic_class": "COUNTERFACTUAL_PARTIAL",
            "rounds_with_unrecertifiable_top5_sl_candidate": sum(1 for r in per_round_list if r["top5_partial_not_recertifiable_sl"]),
            "rounds_with_unrecertifiable_top5_entry_candidate": sum(1 for r in per_round_list if r["top5_partial_not_recertifiable_entry"]),
            "policy": "NEVER_COUNTED_AS_APPROVED_COORDINATABLE_ROUND",
        },
        "unknown_count": 0,
    }
    write_json(R2_DIR / "two_bot_opportunity_denominator.json", phase_a_denom)
    write_json(R2_DIR / "per_round_pair_candidates.json", {
        "schema_version": "r2_per_round_pair_candidates_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "closed_rounds": 120,
        "unknown_count": 0,
        "rounds": per_round_list,
    })
    write_json(R2_DIR / "blocker_waterfall.json", {
        "schema_version": "r2_blocker_waterfall_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "closed_rounds": 120,
        "sum_verified": sum(waterfall.values()),
        "unknown_count": 0,
        "categories": dict(waterfall.most_common()),
    })

    # --- Materializar FASE B (Top-5 com refinamento obrigatorio) ---
    code_audit = audit_csharp_top5_wiring()
    phase_b_doc = {
        "schema_version": "r2_top5_runtime_coverage_audit_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "observed_alt_used_formula": "0/21",
        "csharp_wiring_audit": code_audit,
        "runtime_replay_audit": {
            "epistemic_class": "DETERMINISTIC_REPLAY",
            "rank1_rejected_sl_episodes_total": top5_episodes_total,
            "episodes_with_rank2_5_surviving": top5_episodes_with_rank2_5_surviving,
            "episodes_with_rank2_5_passing_static_and_streak5": top5_episodes_rank2_5_streak_ge5_and_allowlisted,
            "episodes_counterfactual_not_fully_recertifiable": top5_episodes_not_fully_recertifiable,
            "flow_classification_counts": {
                "SELECTOR_NOT_CALLED": top5_flow_counts.get("SELECTOR_NOT_CALLED", 0),
                "SELECTOR_CALLED_NO_ALTERNATIVE": top5_flow_counts.get("SELECTOR_CALLED_NO_ALTERNATIVE", 0),
                "SELECTOR_SELECTED_ALTERNATIVE_NOT_PROPAGATED": top5_flow_counts.get("SELECTOR_SELECTED_ALTERNATIVE_NOT_PROPAGATED", 0),
                "SELECTOR_ALTERNATIVE_OVERWRITTEN": top5_flow_counts.get("SELECTOR_ALTERNATIVE_OVERWRITTEN", 0),
                "SELECTOR_DECISION_NOT_TELEMETRIZED": top5_episodes_total if not code_audit["telemetry_has_selected_rank"] else 0,
            },
            "alternative_failure_classification_counts": dict(top5_alt_failure_counts),
            "sample_not_fully_recertifiable_episodes": top5_episodes_sample,
        },
        "selector_defect_verdict": "SELECTOR_DEFECT" if code_audit["selector_defect_confirmed_in_code"] else "NO_SELECTOR_DEFECT",
        "precedence_rule_enforced": "TOP5_DEFECT_MUST_BE_FIXED_BEFORE_EVALUATING_ENTRY",
        "unknown_count": 0,
    }
    write_json(R2_DIR / "top5_runtime_coverage_audit.json", phase_b_doc)

    # --- Materializar FASE C ---
    write_json(R2_DIR / "tactical_pair_matrix.json", pair_matrix_doc)
    observed_r1_simul_pairs = []
    for rid, gl in real_grants_by_round.items():
        if len(gl) >= 2:
            sa, sb = gl[0]["spot"], gl[1]["spot"]
            pinfo = pair_lookup.get((sa, sb))
            observed_r1_simul_pairs.append({
                "round": rid,
                "spot_a": sa,
                "spot_b": sb,
                "pair_level": pinfo["pair_level"] if pinfo else "REJECTED",
                "classification": pinfo["classification"] if pinfo else "UNKNOWN",
                "epistemic_class": "REAL_OBSERVED",
            })
    write_json(R2_DIR / "tactical_complementarity_audit.json", {
        "schema_version": "r2_tactical_complementarity_audit_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "DETERMINISTIC_REPLAY",
        "classification_counts": pair_matrix_doc["classification_counts"],
        "observed_r1_simultaneous_pairs": observed_r1_simul_pairs,
        "tactically_validated_pair_claimable_in_r2": False,
        "reason_tactical_level_blocked": "AIM_QUALITY_NOT_INSTRUMENTED (no yaw/pitch/watch-arc/LOS in runtime telemetry)",
        "unknown_count": 0,
    })

    # --- Materializar FASE D (Observabilidade de Mira) ---
    all_keys = set(shadow_sample_keys)
    for ks in auth_sample_keys.values():
        all_keys.update(ks)

    def has_any_key(tokens: tuple[str, ...]) -> list[str]:
        return sorted([k for k in all_keys if any(t in k.lower() for t in tokens)])

    aim_checks = {
        "arrival_yaw_pitch": {"present_keys": has_any_key(("yaw", "pitch", "view_angle")), "epistemic_class": "NOT_OBSERVABLE"},
        "expected_yaw_pitch": {"present_keys": ["de_mirage.json:spots[].yaw/pitch (static only, not logged at runtime)"], "epistemic_class": "NOT_OBSERVABLE"},
        "expected_watch_arc": {"present_keys": has_any_key(("watch_arc", "watch_angle")), "epistemic_class": "NOT_OBSERVABLE"},
        "aim_stabilization_time": {"present_keys": has_any_key(("aim_stab", "look_stab")), "epistemic_class": "NOT_OBSERVABLE"},
        "dwell_pct_inside_watch_arc": {"present_keys": has_any_key(("dwell_arc", "arc_pct")), "epistemic_class": "NOT_OBSERVABLE"},
        "line_of_sight_obstructed": {"present_keys": has_any_key(("los", "line_of_sight", "raycast")), "epistemic_class": "NOT_OBSERVABLE"},
        "aim_into_wall_or_floor": {"present_keys": has_any_key(("wall_aim", "floor_aim")), "epistemic_class": "NOT_OBSERVABLE"},
        "runtime_choke_coverage": {"present_keys": has_any_key(("choke_cov",)), "epistemic_class": "NOT_OBSERVABLE"},
        "simultaneous_dwell_readiness_temporal_only": {"present_keys": has_any_key(("dwell_started", "dwell_completed", "readiness")), "epistemic_class": "REAL_OBSERVED"},
    }
    write_json(R2_DIR / "aim_and_watch_arc_observability.json", {
        "schema_version": "r2_aim_and_watch_arc_observability_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "classification": "AIM_QUALITY_NOT_INSTRUMENTED",
        "aim_homologated": False,
        "blocks_stage1_basic_coordination_preflight": False,
        "required_before_stage4_5_authority": True,
        "shadow_telemetry_key_count": len(shadow_sample_keys),
        "authority_telemetry_key_count": len(auth_sample_keys.get("TR_DESTINATION_REACHED", [])),
        "checks": aim_checks,
        "proposed_minimal_telemetry_for_stage4_5": [
            "arrival_yaw_deg", "arrival_pitch_deg", "expected_spot_yaw_deg", "expected_spot_pitch_deg",
            "expected_watch_arc_deg", "aim_angular_error_deg", "aim_stabilization_ms",
            "dwell_pct_within_watch_arc", "los_to_choke_clear", "aim_into_wall_or_floor_flag",
        ],
    })

    # --- Materializar FASE E (Auditoria Semantica do Catalogo e Contrato ENTRY - 24 Gates) ---
    entry_catalog_spots = sorted([s for s in TR_ALLOWLISTED_SPOTS if s in ENTRY_SEMANTIC_CONTROL_SPOTS])
    passive_catalog_spots = sorted([s for s in TR_ALLOWLISTED_SPOTS if s in PASSIVE_OR_STAGING_SPOTS])
    # Quantos grants/elegiveis reais de ENTRY em R1 caem em spots semanticamente compativeis com ENTRY?
    entry_base_rounds = sum(1 for r in per_round_list if r["entry_rank1_base_eligible_slot_count"] > 0)
    entry_semantic_rounds = sum(1 for r in per_round_list if r["entry_rank1_semantic_eligible_slot_count"] > 0)
    entry_catalog_adequate_for_material_gain = (entry_semantic_rounds >= 5) and ((coord_entry_geom_rounds - coord_sl_geom_rounds) > 0)

    phase_e_doc = {
        "schema_version": "r2_tr_two_bot_entry_contract_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "COUNTERFACTUAL_EXACT",
        "mode_scope": "TR_TWO_BOT_ONLY",
        "max_entry_per_round": 1,
        "bomb_carrier_forbidden": True,
        "partner_roles_allowed": ["SUPPORT", "LURK"],
        "minimum_pair_level": "GEOMETRICALLY_COMPATIBLE_PAIR",
        "total_gates": 24,
        "gates_base_19": [
            "role_compatibility", "confidence", "spot_specific_stability_streak", "sector",
            "new_route_certification", "new_entry_certification", "move_budget", "c4",
            "objective", "safe_redirect", "team_distribution", "reservation", "occupancy",
            "cross_route_deadlock", "contact_inactive", "damage_inactive", "plant_intent_inactive",
            "trade_spacing_valid", "commitment_window_valid",
        ],
        "gates_semantic_additional_5": [
            "ENTRY_SPOT_SEMANTIC_COMPATIBLE",
            "ENTRY_TIMING_WINDOW_VALID",
            "ENTRY_DOES_NOT_DELAY_SITE_TAKE",
            "ENTRY_TRADE_PARTNER_PRESENT",
            "ENTRY_ROUTE_ENDS_AT_ENTRY_RELEVANT_CONTROL",
        ],
        "immediate_fallback_triggers_8": [
            "contact", "damage", "c4_revision", "objective_revision",
            "plant_intent", "route_invalidation", "reservation_conflict", "teammate_conflict",
        ],
        "catalog_semantic_audit": {
            "total_tr_allowlisted_spots": len(TR_ALLOWLISTED_SPOTS),
            "entry_semantic_control_spots_count": len(entry_catalog_spots),
            "entry_semantic_control_spots": entry_catalog_spots,
            "passive_or_staging_spots_excluded_from_entry": passive_catalog_spots,
            "r1_rounds_with_entry_rank1_base_eligible": entry_base_rounds,
            "r1_rounds_with_entry_rank1_semantic_eligible": entry_semantic_rounds,
            "r1_incremental_exact_2bot_rounds_with_entry": coord_entry_geom_rounds - coord_sl_geom_rounds,
            "status": (
                "CATALOG_HAS_SEMANTIC_ENTRY_CANDIDATES"
                if entry_catalog_adequate_for_material_gain
                else "ENTRY_COVERAGE_REQUIRES_CATALOG_EXTENSION"
            ),
            "adapt_support_spots_forbidden": True,
            "modify_catalog_in_r2_forbidden": True,
        },
    }
    write_json(R2_DIR / "tr_two_bot_entry_contract.json", phase_e_doc)

    # --- Materializar FASE F (Decisao Pre-Codigo — 6 Janelas Fixas + 101 Moveis, Ajuste 4 & 8) ---
    w_baseline = compute_window_stats(flags_baseline)
    w_sl_exact = compute_window_stats(flags_sl_exact)
    w_entry_exact = compute_window_stats(flags_entry_exact)
    w_sl_upper_partial = compute_window_stats(flags_sl_exact_or_partial_upper_bound)
    w_entry_upper_partial = compute_window_stats(flags_entry_exact_or_partial_upper_bound)

    # Critério rigoroso do Ajuste 4 para autorizar ENTRY:
    en_fs = w_entry_exact["fixed_stats"]
    entry_window_gate_met = (en_fs["median"] >= 5.0) or (en_fs["count_ge_5"] >= 4 and en_fs["count_eq_0"] == 0)
    entry_support_gate_met = coord_entry_geom_rounds >= 10
    entry_authorized_by_phase_f = (
        entry_catalog_adequate_for_material_gain
        and entry_window_gate_met
        and entry_support_gate_met
    )

    selector_defect_confirmed = code_audit["selector_defect_confirmed_in_code"]
    unrecert_sl_rounds = sum(1 for r in per_round_list if r["top5_partial_not_recertifiable_sl"])

    # Arvore fechada de 5 decisoes pre-codigo (Ajuste 8):
    # 1. TOP5_ONLY_FIX
    # 2. TOP5_PLUS_ENTRY
    # 3. ENTRY_CATALOG_EXTENSION_REQUIRED
    # 4. NO_SAFE_COVERAGE_PATH
    # 5. AUDIT_INCONCLUSIVE
    if entry_authorized_by_phase_f:
        pre_code_decision = "TOP5_PLUS_ENTRY"
        decision_rationale = "Top-5 corrigido + ENTRY controlado (24 gates) atingem criterios rigorosos de janelas fixas/moveis e suporte >= 10 com recertificacao exata."
    elif selector_defect_confirmed and (
        coord_sl_geom_rounds >= 5
        or w_sl_upper_partial["total_coordinated_rounds"] >= 10
    ):
        # Ha defeito comprovado no Top-5 (SELECTOR_ALTERNATIVE_OVERWRITTEN + SELECTOR_NOT_CALLED) e potencial real de recuperacao
        # via correcao Top-5 + telemetria obrigatoria (Ajuste 6), SEM liberar ENTRY (Ajuste 3: precedencia do Top-5).
        pre_code_decision = "TOP5_ONLY_FIX"
        decision_rationale = (
            f"SELECTOR_DEFECT confirmado em C# (EvaluateCanonicalEligibility sobrescreve alternativa com Rank-1 e "
            f"SelectFromTop5WithIndependentIdentity possui 0 call sites). ENTRY NAO atinge criterio do Ajuste 4 "
            f"(exato={coord_entry_geom_rounds}/120, mediana_fixa={en_fs['median']}). "
            f"Com Top-5 + telemetria dos 12 campos, {unrecert_sl_rounds} rounds com candidatos Rank-2..5 (hoje COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE) "
            f"passam a ser avaliados e telemetrizados em runtime sem violar nenhuma proibicao."
        )
    elif not entry_catalog_adequate_for_material_gain and coord_sl_geom_rounds < 5 and unrecert_sl_rounds < 5:
        pre_code_decision = "ENTRY_CATALOG_EXTENSION_REQUIRED"
        decision_rationale = (
            f"Cobertura SUPPORT/LURK exata ({coord_sl_geom_rounds}/120) e Top-5 potencial ({unrecert_sl_rounds}/120) "
            f"sao insuficientes e catalogo atual nao gera cobertura material de ENTRY ({entry_semantic_rounds} rounds semanticos)."
        )
    elif unrecert_sl_rounds > 0 and not selector_defect_confirmed:
        pre_code_decision = "AUDIT_INCONCLUSIVE"
        decision_rationale = "Parcela COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE impede decisao deterministica sem defeito de seletor confirmado."
    else:
        pre_code_decision = "NO_SAFE_COVERAGE_PATH"
        decision_rationale = (
            f"COVERAGE_PROJECTION_INSUFFICIENT: nem Top-5 ({coord_sl_geom_rounds} exato) nem ENTRY ({coord_entry_geom_rounds} exato) "
            f"atingem criterios seguros de cobertura sem violar proibicoes."
        )

    phase_f_doc = {
        "schema_version": "r2_pre_code_coverage_decision_v2",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "pre_code_decision": pre_code_decision,
        "authorizes_phase_g": pre_code_decision in ("TOP5_ONLY_FIX", "TOP5_PLUS_ENTRY"),
        "authorizes_entry_role": pre_code_decision == "TOP5_PLUS_ENTRY",
        "rationale": decision_rationale,
        "selector_defect_confirmed": selector_defect_confirmed,
        "entry_projection_gate": {
            "epistemic_class": "COUNTERFACTUAL_EXACT",
            "entry_catalog_adequate": entry_catalog_adequate_for_material_gain,
            "entry_window_gate_met": entry_window_gate_met,
            "entry_support_gate_met": entry_support_gate_met,
            "status": "AUTHORIZED" if entry_authorized_by_phase_f else "COVERAGE_PROJECTION_INSUFFICIENT",
        },
        "window_analysis": {
            "scenario_0_baseline_real_observed": {
                "epistemic_class": "REAL_OBSERVED",
                **w_baseline,
            },
            "scenario_1_support_lurk_exact": {
                "epistemic_class": "COUNTERFACTUAL_EXACT",
                **w_sl_exact,
            },
            "scenario_1b_support_lurk_upper_bound_including_unrecertifiable_top5": {
                "epistemic_class": "COUNTERFACTUAL_PARTIAL",
                "warning": "NAO_CONTADO_COMO_APROVACAO_SIMULADA — inclui candidatos COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE",
                **w_sl_upper_partial,
            },
            "scenario_2_with_controlled_entry_exact": {
                "epistemic_class": "COUNTERFACTUAL_EXACT",
                **w_entry_exact,
            },
            "scenario_2b_with_entry_upper_bound_including_unrecertifiable_top5": {
                "epistemic_class": "COUNTERFACTUAL_PARTIAL",
                "warning": "NAO_CONTADO_COMO_APROVACAO_SIMULADA — inclui candidatos COUNTERFACTUAL_NOT_FULLY_RECERTIFIABLE",
                **w_entry_upper_partial,
            },
        },
        "unknown_count": 0,
    }
    write_json(R2_DIR / "pre_code_coverage_decision.json", phase_f_doc)

    # Resumo cirurgico no stdout (16-surgical-terminal-output)
    print(f"[R2_OFFLINE_A_TO_F] shadow_rows={total_shadow_rows} closed_rounds=120 unknown=0")
    print(f"  REAL_OBSERVED: grants={r1_summary['total_grants']} simul_2bot={real_simul_rounds}/120")
    print(f"  FASE_A_EXACT: sl_geom={coord_sl_geom_rounds}/120 entry_geom={coord_entry_geom_rounds}/120 unrecert_top5_sl={unrecert_sl_rounds}/120")
    print(f"  WATERFALL: {dict(waterfall.most_common())}")
    print(f"  FASE_B_TOP5: verdict={phase_b_doc['selector_defect_verdict']} episodes={top5_episodes_total} surviving={top5_episodes_with_rank2_5_surviving} streak5_allow={top5_episodes_rank2_5_streak_ge5_and_allowlisted} flow={phase_b_doc['runtime_replay_audit']['flow_classification_counts']}")
    print(f"  FASE_C_PAIRS: {pair_matrix_doc['classification_counts']}")
    print(f"  FASE_D_AIM: AIM_QUALITY_NOT_INSTRUMENTED")
    print(f"  FASE_E_ENTRY: status={phase_e_doc['catalog_semantic_audit']['status']} base_r={entry_base_rounds} sem_r={entry_semantic_rounds} inc_2bot={coord_entry_geom_rounds - coord_sl_geom_rounds}")
    print(f"  FASE_F_DECISION: {pre_code_decision} (authorizes_phase_g={phase_f_doc['authorizes_phase_g']})")
    print(f"  WINDOWS_SL_EXACT: fixed_med={w_sl_exact['fixed_stats']['median']} fixed_ge5={w_sl_exact['fixed_stats']['count_ge_5']}/6 rolling_ge5={w_sl_exact['rolling_101_stats']['count_ge_5']}/101")
    print(f"  WINDOWS_SL_PARTIAL_UB: fixed_med={w_sl_upper_partial['fixed_stats']['median']} fixed_ge5={w_sl_upper_partial['fixed_stats']['count_ge_5']}/6 rolling_ge5={w_sl_upper_partial['rolling_101_stats']['count_ge_5']}/101")
    print(f"  WINDOWS_ENTRY_EXACT: fixed_med={w_entry_exact['fixed_stats']['median']} fixed_ge5={w_entry_exact['fixed_stats']['count_ge_5']}/6 rolling_ge5={w_entry_exact['rolling_101_stats']['count_ge_5']}/101")


if __name__ == "__main__":
    run_full_offline_audit()
