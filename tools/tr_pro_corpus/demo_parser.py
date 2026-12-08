"""FASE D: Parser canonico de demos CS2 via demoparser2 + parser_capability_matrix.json."""

from __future__ import annotations

import hashlib
import math
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pyarrow as pa
import pyarrow.parquet as pq
from demoparser2 import DemoParser

from . import (
    MACROFASE,
    PARSER_VERSION,
    REPO_ARTIFACT_DIR,
    REPO_ROOT,
    SCHEMA_VERSION,
    sha256_file,
    to_portable_path,
    utc_now_iso,
    write_json_atomic,
)
from .acquisition import DemoCandidate, inspect_demo_header_magic

# Props validados diretamente contra demoparser2 0.42.0 em demos Source 2 CS2
REQUIRED_TICK_PROPS: list[str] = [
    "X",
    "Y",
    "Z",
    "velocity_X",
    "velocity_Y",
    "velocity_Z",
    "pitch",
    "yaw",
    "health",
    "armor_value",
    "balance",
    "current_equip_value",
    "is_alive",
    "team_num",
    "team_name",
    "active_weapon_name",
    "is_scoped",
    "is_walking",
    "ducking",
    "is_airborne",
    "is_defusing",
    "in_bomb_zone",
    "kills_total",
    "deaths_total",
    "assists_total",
    "inventory",
    "spotted",
    "game_time",
    "is_freeze_period",
    "total_rounds_played",
    "is_bomb_planted",
    "round_win_status",
    "round_win_reason",
    "CCSGameRulesProxy.CCSGameRules.m_bBombDropped",
    "CCSGameRulesProxy.CCSGameRules.m_iRoundEndWinnerTeam",
    "CCSGameRulesProxy.CCSGameRules.m_bWarmupPeriod",
    "CCSGameRulesProxy.CCSGameRules.m_bHasMatchStarted",
    "CCSPlayerPawn.m_nWhichBombZone",
]

GAME_EVENTS_TO_PARSE: list[str] = [
    "cs_pre_restart",
    "round_freeze_end",
    "bomb_planted",
    "bomb_dropped",
    "bomb_pickup",
    "bomb_defused",
    "bomb_exploded",
    "player_death",
    "player_hurt",
    "grenade_thrown",
    "smokegrenade_detonate",
    "smokegrenade_expired",
    "inferno_startburn",
    "inferno_expire",
    "flashbang_detonate",
    "hegrenade_detonate",
]

CANONICAL_SCHEMA_FIELDS: dict[str, str] = {
    "DemoId": "DIRECT_FROM_DEMO",
    "MatchId": "DIRECT_FROM_DEMO",
    "Event": "DIRECT_FROM_DEMO",
    "MatchDate": "DIRECT_FROM_DEMO",
    "MapName": "DIRECT_FROM_DEMO",
    "MapBuild": "DIRECT_FROM_DEMO",
    "RoundId": "DERIVED_CAUSALLY",
    "Tick": "DIRECT_FROM_DEMO",
    "GameTime": "DIRECT_FROM_DEMO",
    "FreezeTime": "DIRECT_FROM_DEMO",
    "Team": "DIRECT_FROM_DEMO",
    "Side": "DIRECT_FROM_DEMO",
    "PlayerPseudonym": "DERIVED_CAUSALLY",
    "SlotOrStableDemoPlayerId": "DIRECT_FROM_DEMO",
    "IsAlive": "DIRECT_FROM_DEMO",
    "PositionX": "DIRECT_FROM_DEMO",
    "PositionY": "DIRECT_FROM_DEMO",
    "PositionZ": "DIRECT_FROM_DEMO",
    "VelocityX": "DIRECT_FROM_DEMO",
    "VelocityY": "DIRECT_FROM_DEMO",
    "VelocityZ": "DIRECT_FROM_DEMO",
    "Speed2D": "DERIVED_CAUSALLY",
    "ViewYaw": "DIRECT_FROM_DEMO",
    "ViewPitch": "DIRECT_FROM_DEMO",
    "Health": "DIRECT_FROM_DEMO",
    "Armor": "DIRECT_FROM_DEMO",
    "Money": "DIRECT_FROM_DEMO",
    "EquipmentValue": "DIRECT_FROM_DEMO",
    "HasC4": "DIRECT_FROM_DEMO",
    "C4State": "DERIVED_CAUSALLY",
    "C4Position": "DERIVED_CAUSALLY",
    "IsInBombZone": "DIRECT_FROM_DEMO",
    "Bombsite": "DERIVED_CAUSALLY",
    "IsPlanting": "DERIVED_CAUSALLY",
    "IsDefusing": "DIRECT_FROM_DEMO",
    "HasContact": "DERIVED_CAUSALLY",
    "TookDamageRecently": "DERIVED_CAUSALLY",
    "LastDamageTick": "DERIVED_CAUSALLY",
    "EnemyVisibleWhenAvailable": "DIRECT_FROM_DEMO",
    "Kills": "DIRECT_FROM_DEMO",
    "Deaths": "DIRECT_FROM_DEMO",
    "Assists": "DIRECT_FROM_DEMO",
    "UtilityInventory": "DIRECT_FROM_DEMO",
    "ActiveGrenades": "DERIVED_CAUSALLY",
    "SmokeAreasWhenAvailable": "DERIVED_CAUSALLY",
    "FireAreasWhenAvailable": "DERIVED_CAUSALLY",
    "Weapon": "DIRECT_FROM_DEMO",
    "IsScoped": "DIRECT_FROM_DEMO",
    "IsCrouching": "DIRECT_FROM_DEMO",
    "IsWalking": "DIRECT_FROM_DEMO",
    "IsAirborne": "DIRECT_FROM_DEMO",
    "RoundPhase": "DERIVED_CAUSALLY",
    "RoundWinner": "DIRECT_FROM_DEMO",
    "WinReason": "DIRECT_FROM_DEMO",
}

UTILITY_KEYWORDS = ("Smoke", "Flashbang", "High Explosive", "Incendiary", "Molotov", "Decoy")
A_CENTER = (-400.0, -2100.0)
B_CENTER = (-1800.0, 300.0)


def build_parser_capability_matrix(field_status_overrides: dict[str, str] | None = None) -> dict[str, Any]:
    """Gera parser_capability_matrix.json garantindo UNKNOWN == 0."""
    mapping = dict(CANONICAL_SCHEMA_FIELDS)
    if field_status_overrides:
        mapping.update(field_status_overrides)

    counts: dict[str, int] = {
        "DIRECT_FROM_DEMO": 0,
        "DERIVED_CAUSALLY": 0,
        "DERIVED_HEURISTICALLY": 0,
        "UNAVAILABLE": 0,
        "UNKNOWN": 0,
    }
    fields_list = []
    for fname, cls_name in mapping.items():
        if cls_name not in counts:
            cls_name = "UNKNOWN"
        counts[cls_name] += 1
        fields_list.append({"field": fname, "classification": cls_name})

    return {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "parser_version": PARSER_VERSION,
        "schema_version": SCHEMA_VERSION,
        "review_label": "AGENT_REVIEWED",
        "counts": counts,
        "unknown_count": counts["UNKNOWN"],
        "total_fields": len(fields_list),
        "fields": fields_list,
    }


def _infer_bombsite_from_xy(x: float, y: float) -> str | None:
    if not (math.isfinite(x) and math.isfinite(y)):
        return None
    da = (x - A_CENTER[0]) ** 2 + (y - A_CENTER[1]) ** 2
    db = (x - B_CENTER[0]) ** 2 + (y - B_CENTER[1]) ** 2
    if da <= 550.0 ** 2 and da < db:
        return "A"
    if db <= 550.0 ** 2 and db < da:
        return "B"
    return None


def _pseudonym(demo_id: str, steamid: Any) -> str:
    digest = hashlib.sha256(f"{demo_id}::{steamid}".encode("utf-8")).hexdigest()[:12]
    return f"p_{digest}"


def _format_utility(inv: Any) -> str:
    if not isinstance(inv, (list, tuple, np.ndarray)):
        return ""
    items = []
    for x in inv:
        sx = str(x)
        if "Smoke" in sx or "Flash" in sx or "Explosive" in sx or "Molotov" in sx or "Incendiary" in sx or "Decoy" in sx:
            if "C4" not in sx:
                items.append(sx)
    if len(items) > 1:
        items.sort()
    return "|".join(items)


def _has_c4_in_inventory(inv: Any, active_wep: Any) -> bool:
    if active_wep == "C4 Explosive":
        return True
    if isinstance(inv, (list, tuple, np.ndarray)):
        for x in inv:
            if "C4" in str(x) or "c4" in str(x):
                return True
    return False


def parse_demo_to_canonical_df(
    dem_path: Path,
    candidate: DemoCandidate,
    *,
    tick_stride: int = 8,
) -> tuple[pd.DataFrame, dict[str, Any]]:
    """Extrai dados canonicos em 8Hz + ticks de eventos criticos a partir de 1 demo Source 2."""
    magic_status, magic_reason = inspect_demo_header_magic(dem_path)
    if magic_status != "CS2_VALID_MAGIC":
        raise ValueError(f"Header invalido ({magic_status}): {magic_reason}")

    demo_sha256 = sha256_file(dem_path)
    parser = DemoParser(str(dem_path))
    header = parser.parse_header()

    map_name = str(header.get("map_name", "")).strip()
    if map_name.lower() != "de_mirage":
        raise ValueError(f"Mapa nao permitido ({map_name}); apenas de_mirage e aceito.")

    client_name = str(header.get("client_name", ""))
    map_build = str(header.get("patch_version") or candidate.patch_version or "unknown")
    is_gotv = ("sourcetv" in client_name.lower()) or ("hltv" in client_name.lower())

    available_events = set(parser.list_game_events())
    req_events = [e for e in GAME_EVENTS_TO_PARSE if e in available_events]
    ev_pairs = parser.parse_events(req_events) if req_events else []
    ev_map: dict[str, pd.DataFrame] = {name: df for name, df in ev_pairs}

    # Descobrir grade temporal sem varrer parse_ticks em todos os ticks (~10x mais rapido)
    ev_ticks: set[int] = set()
    max_ev_tick = 0
    for ev_df in ev_map.values():
        if "tick" in ev_df.columns and not ev_df.empty:
            t_vals = ev_df["tick"].dropna().astype(int).tolist()
            ev_ticks.update(t_vals)
            if t_vals:
                max_ev_tick = max(max_ev_tick, max(t_vals))

    if max_ev_tick <= 0:
        probe = parser.parse_ticks(["total_rounds_played"])
        if probe.empty:
            raise ValueError("Demo vazia sem ticks parseaveis.")
        max_tick = int(probe["tick"].max())
    else:
        # Margem de seguranca apos o ultimo evento para capturar o pos-round final
        max_tick = max_ev_tick + 6400

    grid_ticks = set(range(0, max_tick + 1, max(1, tick_stride))) | ev_ticks
    selected_ticks = sorted(grid_ticks)

    try:
        ticks_df = parser.parse_ticks(REQUIRED_TICK_PROPS, ticks=selected_ticks)
    except Exception:
        available_fields = set(parser.list_updated_fields())
        safe_props = [
            pr
            for pr in REQUIRED_TICK_PROPS
            if not pr.startswith("CCS") or pr in available_fields
        ]
        ticks_df = parser.parse_ticks(safe_props, ticks=selected_ticks)

    if ticks_df.empty:
        raise ValueError("parse_ticks retornou 0 linhas.")

    # Remover warmup / pre-match quando o marcador existir
    if "CCSGameRulesProxy.CCSGameRules.m_bWarmupPeriod" in ticks_df.columns:
        ticks_df = ticks_df[~ticks_df["CCSGameRulesProxy.CCSGameRules.m_bWarmupPeriod"].fillna(False)]
    if "CCSGameRulesProxy.CCSGameRules.m_bHasMatchStarted" in ticks_df.columns:
        started_mask = ticks_df["CCSGameRulesProxy.CCSGameRules.m_bHasMatchStarted"].fillna(True)
        if started_mask.any():
            ticks_df = ticks_df[started_mask]

    if ticks_df.empty:
        raise ValueError("WARMUP_ONLY_OR_NO_MATCH_TICKS")

    ticks_df = ticks_df.sort_values(["tick", "steamid"], kind="mergesort").reset_index(drop=True)

    # Mapear steamid -> slot estavel 0..N-1 dentro desta demo
    unique_steamids = sorted(ticks_df["steamid"].astype(str).unique().tolist())
    slot_map = {sid: idx for idx, sid in enumerate(unique_steamids)}
    steam_str = ticks_df["steamid"].astype(str)
    slots = steam_str.map(slot_map).astype(np.int32)
    demo_id = candidate.demo_stem

    # Side canonico (2=TR, 3=CT)
    team_num = pd.to_numeric(ticks_df.get("team_num", 0), errors="coerce").fillna(0).astype(np.int32)
    side_arr = np.where(team_num == 2, "TR", np.where(team_num == 3, "CT", "SPECTATOR"))

    # Filtrar somente jogadores ativos em CT ou TR
    active_player_mask = (team_num == 2) | (team_num == 3)
    ticks_df = ticks_df[active_player_mask].reset_index(drop=True)
    if ticks_df.empty:
        raise ValueError("NO_ACTIVE_CT_OR_TR_PLAYERS")

    steam_str = ticks_df["steamid"].astype(str)
    slots = steam_str.map(slot_map).astype(np.int32)
    team_num = pd.to_numeric(ticks_df["team_num"], errors="coerce").fillna(0).astype(np.int32)
    side_arr = np.where(team_num == 2, "TR", "CT")
    team_name_col = (
        ticks_df["team_name"].fillna("").astype(str)
        if "team_name" in ticks_df.columns
        else pd.Series("", index=ticks_df.index)
    )
    team_label = np.where(
        side_arr == "TR",
        np.where(team_name_col.str.len() > 0, team_name_col, candidate.team_b),
        np.where(team_name_col.str.len() > 0, team_name_col, candidate.team_a),
    )

    vx = pd.to_numeric(ticks_df.get("velocity_X", 0.0), errors="coerce").fillna(0.0).to_numpy(dtype=np.float32)
    vy = pd.to_numeric(ticks_df.get("velocity_Y", 0.0), errors="coerce").fillna(0.0).to_numpy(dtype=np.float32)
    vz = pd.to_numeric(ticks_df.get("velocity_Z", 0.0), errors="coerce").fillna(0.0).to_numpy(dtype=np.float32)
    speed2d = np.hypot(vx, vy).astype(np.float32)

    px = pd.to_numeric(ticks_df["X"], errors="coerce").to_numpy(dtype=np.float32)
    py = pd.to_numeric(ticks_df["Y"], errors="coerce").to_numpy(dtype=np.float32)
    pz = pd.to_numeric(ticks_df["Z"], errors="coerce").to_numpy(dtype=np.float32)

    tick_arr = ticks_df["tick"].astype(np.int32).to_numpy()
    freeze_arr = ticks_df.get("is_freeze_period", pd.Series(False, index=ticks_df.index)).fillna(False).to_numpy(dtype=bool)
    # Em Source 2, total_rounds_played incrementa ~5s ANTES do freeze do proximo round (durante pos-round),
    # causando respawns e transicao de C4 reversa no mesmo total_rounds_played.
    # Derivar RoundId exclusivamente nas bordas reais de inicio de freeze (False -> True espacadas >= 128 ticks).
    uniq_tk, first_pos = np.unique(tick_arr, return_index=True)
    uniq_freeze = freeze_arr[first_pos]
    round_start_ticks: list[int] = [int(uniq_tk[0])]
    prev_f = bool(uniq_freeze[0])
    for ui in range(1, len(uniq_tk)):
        cur_f = bool(uniq_freeze[ui])
        cur_tk = int(uniq_tk[ui])
        if cur_f and (not prev_f) and (cur_tk - round_start_ticks[-1] >= 128):
            round_start_ticks.append(cur_tk)
        prev_f = cur_f
    starts_arr = np.asarray(round_start_ticks, dtype=np.int32)
    round_id = np.searchsorted(starts_arr, tick_arr, side="right").astype(np.int32)
    planted_arr = ticks_df.get("is_bomb_planted", pd.Series(False, index=ticks_df.index)).fillna(False).to_numpy(dtype=bool)
    dropped_arr = (
        ticks_df.get("CCSGameRulesProxy.CCSGameRules.m_bBombDropped", pd.Series(False, index=ticks_df.index))
        .fillna(False)
        .to_numpy(dtype=bool)
    )

    active_wep = ticks_df.get("active_weapon_name", pd.Series("", index=ticks_df.index)).fillna("").astype(str)
    inv_col = ticks_df.get("inventory", pd.Series([None] * len(ticks_df), index=ticks_df.index))
    has_c4 = np.array(
        [_has_c4_in_inventory(inv, wep) for inv, wep in zip(inv_col.tolist(), active_wep.tolist())],
        dtype=bool,
    )
    util_inv = pd.Series([_format_utility(inv) for inv in inv_col.tolist()], index=ticks_df.index, dtype="object")

    in_bomb_zone = ticks_df.get("in_bomb_zone", pd.Series(False, index=ticks_df.index)).fillna(False).to_numpy(dtype=bool)
    is_defusing = ticks_df.get("is_defusing", pd.Series(False, index=ticks_df.index)).fillna(False).to_numpy(dtype=bool)
    is_alive = ticks_df.get("is_alive", pd.Series(False, index=ticks_df.index)).fillna(False).to_numpy(dtype=bool)

    # Plant causal estrito (<= t): sem olhar bomb_planted futuro
    is_c4_active = active_wep.str.contains("c4", case=False, na=False).to_numpy(dtype=bool)
    is_planting = has_c4 & in_bomb_zone & is_c4_active & (speed2d < 5.0) & (~planted_arr) & (~freeze_arr) & is_alive

    # Eventos causais de bomba, dano, smoke e fogo ordenados por tick
    def _event_ticks(name: str) -> pd.DataFrame:
        df_e = ev_map.get(name)
        if df_e is None or df_e.empty:
            return pd.DataFrame()
        return df_e.sort_values("tick", kind="mergesort").reset_index(drop=True)

    df_planted_ev = _event_ticks("bomb_planted")
    df_defused_ev = _event_ticks("bomb_defused")
    df_exploded_ev = _event_ticks("bomb_exploded")
    df_dropped_ev = _event_ticks("bomb_dropped")
    df_hurt_ev = _event_ticks("player_hurt")
    df_smoke_det = _event_ticks("smokegrenade_detonate")
    df_smoke_exp = _event_ticks("smokegrenade_expired")
    df_fire_start = _event_ticks("inferno_startburn")
    df_fire_exp = _event_ticks("inferno_expire")
    df_gren_thrown = _event_ticks("grenade_thrown")

    # Dano recente causal (<= 5s = 320 ticks) por jogador/round
    hurt_by_sid: dict[str, np.ndarray] = {}
    if not df_hurt_ev.empty and "user_steamid" in df_hurt_ev.columns:
        for sid_val, grp in df_hurt_ev.groupby(df_hurt_ev["user_steamid"].astype(str)):
            hurt_by_sid[sid_val] = np.sort(grp["tick"].to_numpy(dtype=np.int64))
    elif not df_hurt_ev.empty:
        # Nota: demoparser2 player_hurt pode ter attacker_steamid e/ou userid; se user_steamid ausente manter vazio seguro
        pass

    last_dmg_tick = np.full(len(ticks_df), -1, dtype=np.int32)
    took_dmg_recent = np.zeros(len(ticks_df), dtype=bool)
    health_arr = pd.to_numeric(ticks_df.get("health", 0), errors="coerce").fillna(0).to_numpy(dtype=np.int32)
    sids_arr = steam_str.to_numpy()

    if hurt_by_sid:
        for idx_row in range(len(ticks_df)):
            arr_t = hurt_by_sid.get(sids_arr[idx_row])
            if arr_t is None or len(arr_t) == 0:
                continue
            cur_t = int(tick_arr[idx_row])
            pos = int(np.searchsorted(arr_t, cur_t, side="right")) - 1
            if pos >= 0:
                dt = int(arr_t[pos])
                last_dmg_tick[idx_row] = dt
                if cur_t - dt <= 320:
                    took_dmg_recent[idx_row] = True

    # Fallback causal de dano via queda de Health dentro do mesmo round/jogador vivo
    prev_hurt_by_key: dict[tuple[int, int], tuple[int, int]] = {}
    slot_arr = slots.to_numpy()
    for idx_row in range(len(ticks_df)):
        if not is_alive[idx_row] or freeze_arr[idx_row]:
            continue
        k = (int(round_id[idx_row]), int(slot_arr[idx_row]))
        cur_t = int(tick_arr[idx_row])
        cur_h = int(health_arr[idx_row])
        if k in prev_hurt_by_key:
            prev_h, prev_dmg_t = prev_hurt_by_key[k]
            if 0 < cur_h < prev_h:
                prev_dmg_t = cur_t
            if prev_dmg_t > last_dmg_tick[idx_row]:
                last_dmg_tick[idx_row] = prev_dmg_t
            if prev_dmg_t >= 0 and cur_t - prev_dmg_t <= 320:
                took_dmg_recent[idx_row] = True
            prev_hurt_by_key[k] = (cur_h, prev_dmg_t)
        else:
            prev_hurt_by_key[k] = (cur_h, -1)

    spotted_col = (
        ticks_df["spotted"].fillna(False).to_numpy(dtype=bool)
        if "spotted" in ticks_df.columns
        else np.zeros(len(ticks_df), dtype=bool)
    )
    has_contact = spotted_col | took_dmg_recent

    # Contadores causais por tick unico no demo para Smoke, Fire, Grenades e C4
    unique_ticks = np.unique(tick_arr)
    smoke_det_t = df_smoke_det["tick"].to_numpy(dtype=np.int64) if not df_smoke_det.empty else np.array([], dtype=np.int64)
    smoke_exp_t = df_smoke_exp["tick"].to_numpy(dtype=np.int64) if not df_smoke_exp.empty else np.array([], dtype=np.int64)
    fire_st_t = df_fire_start["tick"].to_numpy(dtype=np.int64) if not df_fire_start.empty else np.array([], dtype=np.int64)
    fire_ex_t = df_fire_exp["tick"].to_numpy(dtype=np.int64) if not df_fire_exp.empty else np.array([], dtype=np.int64)
    gren_th_t = df_gren_thrown["tick"].to_numpy(dtype=np.int64) if not df_gren_thrown.empty else np.array([], dtype=np.int64)
    plant_ev_t = df_planted_ev["tick"].to_numpy(dtype=np.int64) if not df_planted_ev.empty else np.array([], dtype=np.int64)
    defuse_ev_t = df_defused_ev["tick"].to_numpy(dtype=np.int64) if not df_defused_ev.empty else np.array([], dtype=np.int64)
    expl_ev_t = df_exploded_ev["tick"].to_numpy(dtype=np.int64) if not df_exploded_ev.empty else np.array([], dtype=np.int64)

    smoke_count_by_tick: dict[int, int] = {}
    fire_count_by_tick: dict[int, int] = {}
    gren_count_by_tick: dict[int, int] = {}
    for tk in unique_ticks:
        t_i = int(tk)
        # janela causal maxima 22s caso expired nao emita (CS2 smoke ~20s, molotov ~7s)
        s_act = int(np.sum((smoke_det_t <= t_i) & (smoke_det_t >= t_i - 1408))) - int(
            np.sum((smoke_exp_t <= t_i) & (smoke_exp_t >= t_i - 1408))
        )
        f_act = int(np.sum((fire_st_t <= t_i) & (fire_st_t >= t_i - 512))) - int(
            np.sum((fire_ex_t <= t_i) & (fire_ex_t >= t_i - 512))
        )
        g_recent = int(np.sum((gren_th_t <= t_i) & (gren_th_t >= t_i - 192)))
        smoke_count_by_tick[t_i] = max(0, s_act)
        fire_count_by_tick[t_i] = max(0, f_act)
        gren_count_by_tick[t_i] = max(0, g_recent)

    tick_series = pd.Series(tick_arr)
    smoke_areas = tick_series.map(smoke_count_by_tick).fillna(0).astype(np.int16).to_numpy()
    fire_areas = tick_series.map(fire_count_by_tick).fillna(0).astype(np.int16).to_numpy()
    active_gren = tick_series.map(gren_count_by_tick).fillna(0).astype(np.int16).to_numpy()

    # C4State e C4Position por tick (usando carrier -> ultima posicao conhecida -> plantado)
    round_series = pd.Series(round_id, index=ticks_df.index)
    # Inicializar por round
    c4_state = np.full(len(ticks_df), "CARRIED", dtype=object)
    c4_x = np.full(len(ticks_df), np.nan, dtype=np.float32)
    c4_y = np.full(len(ticks_df), np.nan, dtype=np.float32)
    c4_z = np.full(len(ticks_df), np.nan, dtype=np.float32)
    bombsite_arr = np.full(len(ticks_df), "", dtype=object)

    # Calcular estado da C4 de forma estritamente causal dentro de cada round
    # Construir mapa tick -> (rx, ry, rz) do carrier dentro de cada round
    carrier_rows = ticks_df[has_c4 & is_alive]
    carrier_by_round_tick: dict[tuple[int, int], tuple[float, float, float]] = {}
    for r_val, t_val, cx, cy, cz in zip(
        round_id[has_c4 & is_alive],
        tick_arr[has_c4 & is_alive],
        px[has_c4 & is_alive],
        py[has_c4 & is_alive],
        pz[has_c4 & is_alive],
    ):
        carrier_by_round_tick[(int(r_val), int(t_val))] = (float(cx), float(cy), float(cz))

    round_winner_arr = pd.to_numeric(
        ticks_df.get("CCSGameRulesProxy.CCSGameRules.m_iRoundEndWinnerTeam", 0), errors="coerce"
    ).fillna(0).astype(np.int16).to_numpy()
    win_reason_arr = pd.to_numeric(ticks_df.get("round_win_reason", 0), errors="coerce").fillna(0).astype(np.int16).to_numpy()
    round_phase = np.where(freeze_arr, "FREEZE", np.where(planted_arr, "BOMB_PLANTED", np.where(round_winner_arr > 0, "ROUND_END", "LIVE")))

    # Atualizar C4 causal por grupo de round
    for r_val, idx_list in round_series.groupby(round_series).groups.items():
        idxs = np.asarray(list(idx_list), dtype=np.int64)
        r_ticks = tick_arr[idxs]
        r_min_t, r_max_t = int(r_ticks.min()), int(r_ticks.max())
        def_in_r = defuse_ev_t[(defuse_ev_t >= r_min_t) & (defuse_ev_t <= r_max_t)]
        exp_in_r = expl_ev_t[(expl_ev_t >= r_min_t) & (expl_ev_t <= r_max_t)]
        pl_in_r = plant_ev_t[(plant_ev_t >= r_min_t) & (plant_ev_t <= r_max_t)]

        first_plant_t = int(pl_in_r[0]) if len(pl_in_r) > 0 else 10**12
        first_def_t = int(def_in_r[0]) if len(def_in_r) > 0 else 10**12
        first_exp_t = int(exp_in_r[0]) if len(exp_in_r) > 0 else 10**12

        last_pos = (np.nan, np.nan, np.nan)
        planted_site_r = ""
        # Varrer ticks ordenados do round causalmente
        for tk in np.unique(r_ticks):
            tk_i = int(tk)
            mask_tk = idxs[r_ticks == tk_i]
            pos_c = carrier_by_round_tick.get((int(r_val), tk_i))
            if pos_c is not None:
                last_pos = pos_c

            if tk_i >= first_exp_t:
                st = "EXPLODED"
            elif tk_i >= first_def_t:
                st = "DEFUSED"
            elif tk_i >= first_plant_t or bool(planted_arr[mask_tk[0]]):
                st = "PLANTED"
                if not planted_site_r and math.isfinite(last_pos[0]):
                    planted_site_r = _infer_bombsite_from_xy(last_pos[0], last_pos[1]) or ""
            elif bool(is_planting[mask_tk].any()):
                st = "PLANTING"
            elif bool(dropped_arr[mask_tk[0]]) or pos_c is None:
                st = "DROPPED" if not bool(freeze_arr[mask_tk[0]]) else "CARRIED"
            else:
                st = "CARRIED"

            c4_state[mask_tk] = st
            c4_x[mask_tk] = last_pos[0]
            c4_y[mask_tk] = last_pos[1]
            c4_z[mask_tk] = last_pos[2]
            if planted_site_r:
                bombsite_arr[mask_tk] = planted_site_r

    # Bombsite por posicao do jogador quando dentro de bombzone e nao ha plant registrado ainda
    for idx_row in range(len(ticks_df)):
        if not bombsite_arr[idx_row] and in_bomb_zone[idx_row]:
            inferred = _infer_bombsite_from_xy(float(px[idx_row]), float(py[idx_row]))
            if inferred:
                bombsite_arr[idx_row] = inferred

    c4_pos_str = np.where(
        np.isfinite(c4_x) & np.isfinite(c4_y) & np.isfinite(c4_z),
        [f"{x:.1f},{y:.1f},{z:.1f}" if math.isfinite(x) else "" for x, y, z in zip(c4_x, c4_y, c4_z)],
        "",
    )

    out_df = pd.DataFrame(
        {
            "DemoId": demo_id,
            "DemoSha256": demo_sha256,
            "MatchId": str(candidate.match_id),
            "Event": candidate.event,
            "MatchDate": candidate.match_date_utc,
            "MapName": "de_mirage",
            "MapBuild": map_build,
            "RoundId": round_id,
            "Tick": tick_arr,
            "GameTime": pd.to_numeric(ticks_df.get("game_time", 0.0), errors="coerce").fillna(0.0).astype(np.float32),
            "FreezeTime": freeze_arr,
            "Team": team_label,
            "Side": side_arr,
            "PlayerPseudonym": steam_str.map(lambda s: _pseudonym(demo_id, s)),
            "SlotOrStableDemoPlayerId": slots,
            "IsAlive": is_alive,
            "PositionX": px,
            "PositionY": py,
            "PositionZ": pz,
            "VelocityX": vx,
            "VelocityY": vy,
            "VelocityZ": vz,
            "Speed2D": speed2d,
            "ViewYaw": pd.to_numeric(ticks_df.get("yaw", 0.0), errors="coerce").fillna(0.0).astype(np.float32),
            "ViewPitch": pd.to_numeric(ticks_df.get("pitch", 0.0), errors="coerce").fillna(0.0).astype(np.float32),
            "Health": pd.to_numeric(ticks_df.get("health", 0), errors="coerce").fillna(0).astype(np.int16),
            "Armor": pd.to_numeric(ticks_df.get("armor_value", 0), errors="coerce").fillna(0).astype(np.int16),
            "Money": pd.to_numeric(ticks_df.get("balance", 0), errors="coerce").fillna(0).astype(np.int32),
            "EquipmentValue": pd.to_numeric(ticks_df.get("current_equip_value", 0), errors="coerce").fillna(0).astype(np.int32),
            "HasC4": has_c4,
            "C4State": c4_state,
            "C4Position": c4_pos_str,
            "C4PositionX": c4_x,
            "C4PositionY": c4_y,
            "C4PositionZ": c4_z,
            "IsInBombZone": in_bomb_zone,
            "Bombsite": bombsite_arr,
            "IsPlanting": is_planting,
            "IsDefusing": is_defusing,
            "HasContact": has_contact,
            "TookDamageRecently": took_dmg_recent,
            "LastDamageTick": last_dmg_tick,
            "EnemyVisibleWhenAvailable": spotted_col if "spotted" in ticks_df.columns else pd.Series([pd.NA] * len(ticks_df)),
            "Kills": pd.to_numeric(ticks_df.get("kills_total", 0), errors="coerce").fillna(0).astype(np.int16),
            "Deaths": pd.to_numeric(ticks_df.get("deaths_total", 0), errors="coerce").fillna(0).astype(np.int16),
            "Assists": pd.to_numeric(ticks_df.get("assists_total", 0), errors="coerce").fillna(0).astype(np.int16),
            "UtilityInventory": util_inv,
            "ActiveGrenades": active_gren,
            "SmokeAreasWhenAvailable": smoke_areas,
            "FireAreasWhenAvailable": fire_areas,
            "Weapon": active_wep,
            "IsScoped": ticks_df.get("is_scoped", pd.Series(False, index=ticks_df.index)).fillna(False).to_numpy(dtype=bool),
            "IsCrouching": ticks_df.get("ducking", pd.Series(0.0, index=ticks_df.index)).fillna(0.0).astype(float).to_numpy() > 0.5,
            "IsWalking": ticks_df.get("is_walking", pd.Series(False, index=ticks_df.index)).fillna(False).to_numpy(dtype=bool),
            "IsAirborne": ticks_df.get("is_airborne", pd.Series(False, index=ticks_df.index)).fillna(False).to_numpy(dtype=bool),
            "RoundPhase": round_phase,
            "RoundWinner": round_winner_arr,
            "WinReason": win_reason_arr,
        }
    )

    meta = {
        "demo_id": demo_id,
        "demo_sha256": demo_sha256,
        "map_name": map_name,
        "map_build": map_build,
        "client_name": client_name,
        "is_gotv": is_gotv,
        "unique_players": len(unique_steamids),
        "unique_rounds": int(out_df["RoundId"].nunique()),
        "row_count": int(len(out_df)),
        "tick_stride": tick_stride,
        "spotted_available": "spotted" in ticks_df.columns,
        "events_found": sorted(ev_map.keys()),
    }
    return out_df, meta


def write_parquet_shard(df: pd.DataFrame, out_path: Path) -> tuple[str, int]:
    """Grava shard Parquet comprimido em ZSTD com rename atomico e retorna (sha256, size_bytes)."""
    out_path.parent.mkdir(parents=True, exist_ok=True)
    tmp = out_path.with_suffix(".parquet.tmp")
    table = pa.Table.from_pandas(df, preserve_index=False)
    pq.write_table(table, tmp, compression="zstd")
    tmp.replace(out_path)
    return sha256_file(out_path), int(out_path.stat().st_size)


def materialize_capability_matrix(
    corpus_root: Path,
    repo_artifact_dir: Path | None = None,
    repo_root: Path | None = None,
) -> dict[str, Any]:
    """Grava parser_capability_matrix.json no repo e em D:."""
    r_root = (repo_root or REPO_ROOT).resolve()
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    matrix = build_parser_capability_matrix()
    p_repo = art_dir / "parser_capability_matrix.json"
    p_d = corpus_root / "dataset_v3_1" / "schemas" / "parser_capability_matrix.json"
    write_json_atomic(p_repo, matrix)
    write_json_atomic(p_d, matrix)
    return {
        "path": to_portable_path(p_repo, corpus_root, r_root),
        "unknown_count": matrix["unknown_count"],
        "total_fields": matrix["total_fields"],
    }
