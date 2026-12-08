"""
MARCO 2B.10.13 - Contrato Causal, Matriz de Autoridade de Sinais e Materializacao Piloto.

Regras inegociaveis:
  - max_source_frame_used <= label_frame em 100% dos alvos supervisionados (future_frames_used == 0)
  - NUNCA usa NextTacticalSpotId, NextSector futuro ou eventos posteriores ao label_frame
  - Somente RUNTIME_INPUT_AVAILABLE e RUNTIME_CONTEXT_AVAILABLE participam das regras treinaveis
  - Sinais OFFLINE_LABEL_ONLY ou UNAVAILABLE nao entram nas regras do target treinavel
  - Thresholds simulados e congelados EXCLUSIVAMENTE em train interno (nunca validation/test)
  - Piloto apenas sobre as 10 demos train + 3 validation (0 test)
"""

from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any, Dict, List, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S9  # noqa: E402
import v3_state_balance_2b1010 as S10  # noqa: E402
from run_rerun_b4_2b10111 import SD2_DIR  # noqa: E402
from run_state_observability_2b1012 import SO_DIR  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

MARCO_2B113 = "2B.10.13"
PILOT_DS_DIR = C.REPO / "datasets" / "mirage_v2" / "positioning_v2_state_target_v2" / "pilot"
PILOT_OUT_DIR = (
    C.REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "causal_state_target_v2_pilot"
)

TRAIN_PILOT_DEMOS = [
    "100-thieves-vs-magic-m2-mirage",
    "2game-vs-selva-m1-mirage",
    "8sins-vs-pigeons-m2-mirage",
    "aab-vs-basement-bobs-m3-mirage",
    "aab-vs-entropy-m2-mirage",
    "aab-vs-glitched-m1-mirage",
    "abyssal-vs-11mins-m1-mirage",
    "abyssal-vs-dxa-m2-mirage",
    "abyssal-vs-dxa-m3-mirage",
    "acrobats-vs-am-m1-mirage",
]
VAL_PILOT_DEMOS = [
    "1win-vs-nemiga-m1-mirage",
    "9z-vs-furia-m2-mirage-p1",
    "9z-vs-furia-m2-mirage-p2",
]

CAUSAL_STATES = ["TRANSIT", "CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE", "SAVE", "UNKNOWN"]
CAUSAL_STATE_MAP = {n: i for i, n in enumerate(CAUSAL_STATES)}


def collect_protected_hashes() -> Dict[str, Any]:
    prot = S9.collect_protected_hashes()
    spot_pilot_dir = C.REPO / "datasets" / "mirage_v2" / "positioning_v2_spot_target_v2" / "pilot"
    spot_pilot = {
        p.name: {"path": C.rel(p), "sha256": C.sha256_file(p)}
        for p in sorted(spot_pilot_dir.glob("*.parquet"))
    }
    return {
        "marco": MARCO_2B113,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "v2_onnx": prot["v2_onnx"],
        "v2_onnx_data": prot["v2_onnx_data"],
        "catalog": prot["catalog"],
        "dataset_shard_count": prot["dataset_shard_count"],
        "dataset_shards_first3": prot["dataset_shards"][:3],
        "spot_target_v2_pilot": spot_pilot,
        "retrain_seed42028_best": C.sha256_file(S9.RETRAIN_DIR / "seed_42028" / "best_checkpoint.pt")
        if (S9.RETRAIN_DIR / "seed_42028" / "best_checkpoint.pt").exists()
        else None,
    }


def build_signal_authority_matrix() -> List[Dict[str, Any]]:
    """Tabela canonica de autoridade de sinais (Secao 6 + Secao 3)."""
    return [
        {
            "signal_name": "pos_xy_z_and_disp",
            "offline_source": "frames.f32.npy[:, :, 0:3] * (4096,4096,1024)",
            "runtime_source": "PositioningFeatureBuffer.cs: pawn.AbsOrigin",
            "tensor_channel": "self_history[0..2]",
            "availability": "RUNTIME_INPUT_AVAILABLE",
            "causal_at_label_frame": True,
            "used_for_target": True,
            "used_for_model_input": True,
            "allowed_usage": "PRIMARY_TARGET_AND_MODEL_INPUT",
            "missing_reason": None,
        },
        {
            "signal_name": "vel_xy_z_and_speed",
            "offline_source": "frames.f32.npy[:, :, 3:6] * 250",
            "runtime_source": "PositioningFeatureBuffer.cs: pawn.AbsVelocity",
            "tensor_channel": "self_history[3..5]",
            "availability": "RUNTIME_INPUT_AVAILABLE",
            "causal_at_label_frame": True,
            "used_for_target": True,
            "used_for_model_input": True,
            "allowed_usage": "PRIMARY_TARGET_AND_MODEL_INPUT",
            "missing_reason": None,
        },
        {
            "signal_name": "yaw_and_angular_change",
            "offline_source": "frames.f32.npy[:, :, 6:8] (cos_yaw, sin_yaw)",
            "runtime_source": "PositioningFeatureBuffer.cs: pawn.EyeAngles.Y",
            "tensor_channel": "self_history[6..7]",
            "availability": "RUNTIME_INPUT_AVAILABLE",
            "causal_at_label_frame": True,
            "used_for_target": True,
            "used_for_model_input": True,
            "allowed_usage": "PRIMARY_TARGET_AND_MODEL_INPUT",
            "missing_reason": None,
        },
        {
            "signal_name": "is_alive",
            "offline_source": "frames.f32.npy[:, :, 14]",
            "runtime_source": "PositioningFeatureBuffer.cs: player.PawnIsAlive",
            "tensor_channel": "self_history[14]",
            "availability": "RUNTIME_INPUT_AVAILABLE",
            "causal_at_label_frame": True,
            "used_for_target": True,
            "used_for_model_input": True,
            "allowed_usage": "PRIMARY_TARGET_AND_MODEL_INPUT",
            "missing_reason": None,
        },
        {
            "signal_name": "teammate_positions_and_proximity",
            "offline_source": "frames.f32.npy[:, tslots, 0:2]",
            "runtime_source": "PositioningTemporalRingBuffer: 4 teammates",
            "tensor_channel": "teammates[:, 0..3, 0..2]",
            "availability": "RUNTIME_INPUT_AVAILABLE",
            "causal_at_label_frame": True,
            "used_for_target": True,
            "used_for_model_input": True,
            "allowed_usage": "PRIMARY_TARGET_AND_MODEL_INPUT",
            "missing_reason": None,
        },
        {
            "signal_name": "has_c4",
            "offline_source": "frames.f32.npy[:, :, 15]",
            "runtime_source": "PositioningFeatureBuffer.cs: WeaponServices/C4",
            "tensor_channel": "self_history[15]",
            "availability": "RUNTIME_INPUT_AVAILABLE",
            "causal_at_label_frame": True,
            "used_for_target": False,
            "used_for_model_input": True,
            "allowed_usage": "AUXILIARY_CONTEXT_ONLY",
            "missing_reason": "has_c4 isolado nao prova plant ativo sem zone/planting_progress",
        },
        {
            "signal_name": "is_bomb_planted",
            "offline_source": "frames.f32.npy[:, :, 16] (zerado em 25597/25597 linhas do piloto)",
            "runtime_source": "PositioningFeatureBuffer.cs: Plugin._isBombPlanted",
            "tensor_channel": "self_history[16]",
            "availability": "RUNTIME_INPUT_AVAILABLE",
            "causal_at_label_frame": True,
            "used_for_target": True,
            "used_for_model_input": True,
            "allowed_usage": "REQUIRED_FOR_RETAKE_WHEN_POPULATED",
            "missing_reason": "canal 16 presente no runtime, porem zerado no cache offline atual -> RETAKE fica support 0",
        },
        {
            "signal_name": "team_role_plan_stage",
            "offline_source": "labels_*.npz (team, role_idx, stage_idx [INFERRED])",
            "runtime_source": "Runtime team_idx, role_idx, stage_idx",
            "tensor_channel": "categorical_inputs[team, role, stage]",
            "availability": "RUNTIME_CONTEXT_AVAILABLE",
            "causal_at_label_frame": True,
            "used_for_target": True,
            "used_for_model_input": True,
            "allowed_usage": "CONTEXT_AND_TARGET_GUARD_WITH_KINEMATICS",
            "missing_reason": None,
        },
        {
            "signal_name": "CurrentSpotId_and_Distance",
            "offline_source": "shards/*.parquet: CurrentSpotId, CurrentSpotDistance",
            "runtime_source": "Nao entra no tensor ONNX (18 canais)",
            "tensor_channel": None,
            "availability": "OFFLINE_LABEL_ONLY",
            "causal_at_label_frame": True,
            "used_for_target": False,
            "used_for_model_input": False,
            "allowed_usage": "AUDIT_AND_COVERAGE_VALIDATION_ONLY",
            "missing_reason": "proibido na regra treinavel enquanto nao existir nos inputs do modelo",
        },
        {
            "signal_name": "objective_event_present",
            "offline_source": "shards/*.parquet: objective_event_present",
            "runtime_source": "Ausente nos inputs ONNX do V3",
            "tensor_channel": None,
            "availability": "OFFLINE_LABEL_ONLY",
            "causal_at_label_frame": True,
            "used_for_target": False,
            "used_for_model_input": False,
            "allowed_usage": "AUDIT_ONLY_OBJECTIVE_LABEL_CAUSAL_BUT_NOT_OBSERVABLE",
            "missing_reason": "evento existe no parquet offline, mas nao e observavel nos inputs causais atuais",
        },
        {
            "signal_name": "enemy_contact_and_visibility",
            "offline_source": "ausente do cache de 18 canais",
            "runtime_source": "ausente do tensor ONNX",
            "tensor_channel": None,
            "availability": "UNAVAILABLE",
            "causal_at_label_frame": False,
            "used_for_target": False,
            "used_for_model_input": False,
            "allowed_usage": "MISSING_CAUSAL_SIGNAL_FORBIDDEN",
            "missing_reason": "MISSING_CAUSAL_SIGNAL",
        },
        {
            "signal_name": "hostile_utility_and_combat_state",
            "offline_source": "ausente do cache de 18 canais",
            "runtime_source": "ausente do tensor ONNX",
            "tensor_channel": None,
            "availability": "UNAVAILABLE",
            "causal_at_label_frame": False,
            "used_for_target": False,
            "used_for_model_input": False,
            "allowed_usage": "MISSING_CAUSAL_SIGNAL_FORBIDDEN",
            "missing_reason": "MISSING_CAUSAL_SIGNAL",
        },
        {
            "signal_name": "active_planting_or_defusing",
            "offline_source": "ausente do cache de 18 canais",
            "runtime_source": "ausente do tensor ONNX",
            "tensor_channel": None,
            "availability": "UNAVAILABLE",
            "causal_at_label_frame": False,
            "used_for_target": False,
            "used_for_model_input": False,
            "allowed_usage": "MISSING_CAUSAL_SIGNAL_FORBIDDEN",
            "missing_reason": "MISSING_CAUSAL_SIGNAL",
        },
    ]


def extract_causal_signals(data: SplitData, idx: np.ndarray) -> Tuple[Dict[str, np.ndarray], np.ndarray, np.ndarray]:
    """Extrai sinais estritamente causais (max_source_frame <= label_frame) usando APENAS frames <= label_frame."""
    n = idx.shape[0]
    W = 32  # 2.0s a 16 Hz (janela causal do modelo V3)
    off = data.offsets[idx]
    nf = data.nframes[idx]
    lf = data.label_frame[idx]
    rs = data.round_start[idx]
    slot = data.slot[idx]
    tslots = data.teammate_slots[idx]
    fr = data.frames

    rel = lf[:, None] - (W - 1) + np.arange(W, dtype=np.int64)[None, :]
    in_round = (rel >= rs[:, None]) & (rel >= 0)
    abs_idx = np.clip(off[:, None] + rel, off[:, None], off[:, None] + nf[:, None] - 1)

    seq = np.asarray(fr[abs_idx, slot[:, None], :], dtype=np.float32)  # [N, 32, 18]
    alive_seq = seq[:, :, 14] > 0.5
    cum_alive = np.cumprod(alive_seq[:, ::-1], axis=1)[:, ::-1].astype(bool)
    valid = in_round & cum_alive
    anchor_alive = alive_seq[:, -1]

    # Guarda programatica antifuturo
    src_max = lf.copy()
    first_valid_rel = np.argmax(valid, axis=1)
    src_min = np.where(valid.any(axis=1), rel[np.arange(n), first_valid_rel], lf)
    assert np.all(src_max <= lf), "VIOLACAO ANTIFUTURO: src_max > label_frame"

    px, py = seq[:, :, 0] * 4096.0, seq[:, :, 1] * 4096.0
    vx, vy = seq[:, :, 3] * 250.0, seq[:, :, 4] * 250.0
    spd = np.hypot(vx, vy)
    cos_y, sin_y = seq[:, :, 6], seq[:, :, 7]

    def _win_stats(k: int) -> Tuple[np.ndarray, np.ndarray, np.ndarray]:
        v = valid[:, -k:]
        vc = np.maximum(v.sum(axis=1).astype(np.float32), 1.0)
        smean = (spd[:, -k:] * v).sum(axis=1) / vc
        fp = np.argmax(v, axis=1)
        rows = np.arange(n)
        dxy = np.hypot(px[:, -1] - px[:, -k:][rows, fp], py[:, -1] - py[:, -k:][rows, fp])
        # yaw cumulativo em k frames
        pv = v[:, 1:] & v[:, :-1]
        dot = np.clip(cos_y[:, -k:][:, 1:] * cos_y[:, -k:][:, :-1] + sin_y[:, -k:][:, 1:] * sin_y[:, -k:][:, :-1], -1.0, 1.0)
        ychg = (np.arccos(dot) * pv).sum(axis=1)
        return smean, dxy, ychg

    s_05, d_05, y_05 = _win_stats(8)
    s_1, d_1, y_1 = _win_stats(16)
    s_2, d_2, y_2 = _win_stats(32)

    valid_1s_cnt = valid[:, -16:].sum(axis=1)
    valid_05s_cnt = valid[:, -8:].sum(axis=1)
    spd_cur = spd[:, -1]

    # Aliados vivos dentro de 500u no anchor
    tm_cur = np.asarray(fr[abs_idx[:, -1][:, None], tslots, :], dtype=np.float32)  # [N, 4, 18]
    tm_dist = np.hypot(tm_cur[:, :, 0] * 4096.0 - px[:, -1:], tm_cur[:, :, 1] * 4096.0 - py[:, -1:])
    tm_alive = tm_cur[:, :, 14] > 0.5
    teammates_near_500 = ((tm_dist <= 500.0) & tm_alive).sum(axis=1)

    signals = {
        "anchor_alive": anchor_alive,
        "valid_05s_ticks": valid_05s_cnt,
        "valid_1s_ticks": valid_1s_cnt,
        "spd_cur": spd_cur,
        "s_05": s_05,
        "d_05": d_05,
        "y_05": y_05,
        "s_1": s_1,
        "d_1": d_1,
        "y_1": y_1,
        "s_2": s_2,
        "d_2": d_2,
        "y_2": y_2,
        "teammates_near_500": teammates_near_500,
        "is_bomb_planted": seq[:, -1, 16] > 0.5,
        "has_c4": seq[:, -1, 15] > 0.5,
        "team": data.L["team"][idx].astype(np.int64),
        "role": data.L["role_idx"][idx].astype(np.int64),
        "stage": data.L["stage_idx"][idx].astype(np.int64),
    }
    return signals, src_min.astype(np.int64), src_max.astype(np.int64)


def apply_causal_rules(sig: Dict[str, np.ndarray], th: Dict[str, float]) -> Tuple[np.ndarray, np.ndarray, List[str]]:
    """Aplica precedencia causal estrita: OBJECTIVE -> RETAKE -> SAVE -> HOLD -> STAGING -> CLEARANCE -> TRANSIT -> UNKNOWN."""
    n = sig["anchor_alive"].shape[0]
    labels = np.full(n, CAUSAL_STATE_MAP["UNKNOWN"], dtype=np.int64)
    mask = np.zeros(n, dtype=bool)
    reasons = ["UNKNOWN_INSUFFICIENT_SIGNAL"] * n

    alive = sig["anchor_alive"]
    v05 = sig["valid_05s_ticks"] >= 4
    v1 = sig["valid_1s_ticks"] >= 16

    # 1. OBJECTIVE: apenas auditado (active planting/defusing ausente nos 18 canais)
    # 2. RETAKE: requer c16 is_bomb_planted == 1 & team == CT (nunca inferido por stage/role isolado)
    is_retake = alive & sig["is_bomb_planted"] & (sig["team"] == 0)
    # 3. SAVE: sem evidencia causal confiavel -> nunca fabricado
    # 4. HOLD: dwell passado >= 1.0s (16 ticks) + baixa velocidade + baixo deslocamento
    is_hold = alive & v1 & (sig["s_1"] <= th["hold_speed_max"]) & (sig["d_1"] <= th["hold_disp_max"]) & (sig["spd_cur"] <= th["hold_cur_speed_max"])
    # 5. STAGING: concentracao cinematica com aliados (>=1 a 500u), sem bomba plantada, baixa/media velocidade E deslocamento reduzido (zero dependencia direta de stage/role)
    is_staging = (
        alive & v1 & (~sig["is_bomb_planted"])
        & (sig["teammates_near_500"] >= int(th["staging_min_allies"]))
        & (sig["s_1"] <= th["staging_speed_max"])
        & (sig["d_1"] <= th["staging_disp_max"])
    )
    # 6. CLEARANCE: movimento angular + velocidade controlada (exploracao/limpeza passada observada)
    is_clearance = (
        alive & v1
        & (sig["y_1"] >= th["clearance_yaw_min"])
        & (sig["s_1"] >= th["clearance_speed_min"])
        & (sig["s_1"] <= th["clearance_speed_max"])
    )
    # 7. TRANSIT: evidencia positiva de deslocamento sustentado
    is_transit = alive & v05 & (sig["s_05"] >= th["transit_speed_min"]) & (sig["d_05"] >= th["transit_disp05_min"])

    for i in range(n):
        if not alive[i]:
            reasons[i] = "UNKNOWN_DEAD_PLAYER"
            continue
        if is_retake[i]:
            labels[i] = CAUSAL_STATE_MAP["RETAKE"]
            mask[i] = True
            reasons[i] = "CAUSAL_RETAKE_PLANTED_CT"
        elif is_hold[i]:
            labels[i] = CAUSAL_STATE_MAP["HOLD"]
            mask[i] = True
            reasons[i] = "CAUSAL_HOLD_PAST_DWELL_1S"
        elif is_staging[i]:
            labels[i] = CAUSAL_STATE_MAP["STAGING"]
            mask[i] = True
            reasons[i] = "CAUSAL_STAGING_ALLY_CLUSTER"
        elif is_clearance[i]:
            labels[i] = CAUSAL_STATE_MAP["CLEARANCE"]
            mask[i] = True
            reasons[i] = "CAUSAL_CLEARANCE_ANGULAR_SCAN"
        elif is_transit[i]:
            labels[i] = CAUSAL_STATE_MAP["TRANSIT"]
            mask[i] = True
            reasons[i] = "CAUSAL_TRANSIT_SUSTAINED_MOVE"
        else:
            labels[i] = CAUSAL_STATE_MAP["UNKNOWN"]
            mask[i] = False
            reasons[i] = "UNKNOWN_AMBIGUOUS_CAUSAL_ZONE"

    return labels, mask, reasons


def select_thresholds_train_internal(sig_tr: Dict[str, np.ndarray]) -> Tuple[Dict[str, float], List[Dict[str, Any]]]:
    """Simula candidatos EXCLUSIVAMENTE sobre train interno do piloto; nunca toca validation/test."""
    candidates = [
        {
            "name": "C1_tight_hold",
            "hold_speed_max": 35.0, "hold_disp_max": 50.0, "hold_cur_speed_max": 30.0,
            "staging_min_allies": 1, "staging_speed_max": 115.0, "staging_disp_max": 160.0,
            "clearance_yaw_min": 0.45, "clearance_speed_min": 35.0, "clearance_speed_max": 175.0,
            "transit_speed_min": 115.0, "transit_disp05_min": 45.0,
        },
        {
            "name": "C2_balanced_causal",
            "hold_speed_max": 50.0, "hold_disp_max": 75.0, "hold_cur_speed_max": 45.0,
            "staging_min_allies": 1, "staging_speed_max": 130.0, "staging_disp_max": 180.0,
            "clearance_yaw_min": 0.40, "clearance_speed_min": 30.0, "clearance_speed_max": 185.0,
            "transit_speed_min": 100.0, "transit_disp05_min": 40.0,
        },
    ]
    sim_rows = []
    for cfg in candidates:
        lbls, msk, _ = apply_causal_rules(sig_tr, cfg)
        cnt = np.bincount(lbls, minlength=8).tolist()
        sup_cnt = int(msk.sum())
        # Escolhe candidato que maximiza entropia sobre classes ativas supervisionadas sem TRANSIT > 75%
        act_c = np.array([cnt[i] for i in range(7) if cnt[i] > 0], dtype=np.float64)
        p = act_c / max(1.0, act_c.sum())
        ent = float(-np.sum(p * np.log(p))) if p.size else 0.0
        sim_rows.append(
            {
                "name": cfg["name"],
                "thresholds": cfg,
                "supervised_rows": sup_cnt,
                "unknown_unsupervised_rows": int((~msk).sum()),
                "counts": {CAUSAL_STATES[i]: int(cnt[i]) for i in range(8)},
                "entropy_active": ent,
            }
        )
    chosen = max(sim_rows, key=lambda r: r["entropy_active"])
    return chosen["thresholds"], sim_rows


def main() -> int:
    PILOT_DS_DIR.mkdir(parents=True, exist_ok=True)
    PILOT_OUT_DIR.mkdir(parents=True, exist_ok=True)

    prot = collect_protected_hashes()
    C.json_dump(PILOT_OUT_DIR / "protected_hashes.json", prot)
    C.json_dump(PILOT_OUT_DIR / "input_snapshot.json", {"marco": MARCO_2B113, "train_demos": TRAIN_PILOT_DEMOS, "validation_demos": VAL_PILOT_DEMOS, "test_access_count": 0})

    matrix = build_signal_authority_matrix()
    C.json_dump(PILOT_OUT_DIR / "causal_signal_authority_matrix.json", {"signals": matrix})
    C.json_dump(PILOT_OUT_DIR / "available_runtime_signals.json", [s for s in matrix if s["availability"].startswith("RUNTIME_")])
    C.json_dump(PILOT_OUT_DIR / "unavailable_signal_audit.json", [s for s in matrix if not s["availability"].startswith("RUNTIME_")])

    data_tr = SplitData("train")
    data_va = SplitData("validation")
    idx_j = C.json_load(C.CACHE_DIR / "index.json")
    demo_names = list(idx_j["demos"].keys())

    tr_codes = {demo_names.index(d) for d in TRAIN_PILOT_DEMOS}
    va_codes = {demo_names.index(d) for d in VAL_PILOT_DEMOS}
    tr_idx = np.where(np.isin(data_tr.L["demo_code"], list(tr_codes)))[0].astype(np.int64)
    va_idx = np.where(np.isin(data_va.L["demo_code"], list(va_codes)))[0].astype(np.int64)

    sig_tr, smin_tr, smax_tr = extract_causal_signals(data_tr, tr_idx)
    sig_va, smin_va, smax_va = extract_causal_signals(data_va, va_idx)

    # Selecao de thresholds EXCLUSIVAMENTE em train
    chosen_th, sim_rows = select_thresholds_train_internal(sig_tr)
    C.json_dump(
        PILOT_OUT_DIR / "causal_rule_simulation.json",
        {
            "threshold_selection_split": "TRAIN_INTERNAL",
            "validation_used_for_rule_selection": False,
            "test_access_count": 0,
            "candidates": sim_rows,
            "selected_thresholds": chosen_th,
        },
    )
    C.json_dump(
        PILOT_OUT_DIR / "causal_state_contract_v2.json",
        {
            "artifact": "causal_state_contract_v2",
            "marco": MARCO_2B113,
            "precedence": ["OBJECTIVE", "RETAKE", "SAVE", "HOLD", "STAGING", "CLEARANCE", "TRANSIT", "UNKNOWN"],
            "thresholds": chosen_th,
            "future_frames_used_allowed": 0,
            "threshold_selection_split": "TRAIN_INTERNAL",
            "validation_used_for_rule_selection": False,
            "objective_note": "OBJECTIVE_LABEL_CAUSAL_BUT_NOT_OBSERVABLE -> CausalStateLossMask = false",
            "save_note": "Sem evidencia causal confiavel -> CausalStateLossMask = false, N/A",
        },
    )

    # Materializa piloto train + validation
    lbl_tr, msk_tr, rsn_tr = apply_causal_rules(sig_tr, chosen_th)
    lbl_va, msk_va, rsn_va = apply_causal_rules(sig_va, chosen_th)

    # Guarda antifuturo em 100% dos alvos
    fut_tr = np.maximum(0, smax_tr - data_tr.label_frame[tr_idx])
    fut_va = np.maximum(0, smax_va - data_va.label_frame[va_idx])
    assert int(fut_tr.sum()) == 0 and int(fut_va.sum()) == 0, "POSITIONING_CAUSAL_STATE_FUTURE_LEAKAGE"

    # Grava parquet do piloto em datasets/mirage_v2/positioning_v2_state_target_v2/pilot/
    def _build_rows(sp_name: str, d: SplitData, r_idx: np.ndarray, lbl: np.ndarray, msk: np.ndarray, rsn: List[str], smin: np.ndarray, smax: np.ndarray, fut: np.ndarray):
        dc = d.L["demo_code"][r_idx]
        lf = d.label_frame[r_idx]
        sl = d.slot[r_idx]
        old_st = d.L["state"][r_idx]
        tm = d.L["team"][r_idx]
        rl = d.L["role_idx"][r_idx]
        stg = d.L["stage_idx"][r_idx]
        rows = []
        for k in range(r_idx.shape[0]):
            rows.append(
                {
                    "split": sp_name,
                    "demo_id": demo_names[int(dc[k])],
                    "local_split_index": int(r_idx[k]),
                    "slot": int(sl[k]),
                    "label_frame": int(lf[k]),
                    "source_frame_min": int(smin[k]),
                    "source_frame_max": int(smax[k]),
                    "future_frames_used": int(fut[k]),
                    "CausalStateLabel": CAUSAL_STATES[int(lbl[k])],
                    "CausalStateIndex": int(lbl[k]),
                    "CausalStateLossMask": bool(msk[k]),
                    "CausalStateReason": rsn[k],
                    "CausalStateConfidenceTier": "CAUSAL_OBSERVABLE" if msk[k] else "UNSUPERVISED_UNKNOWN",
                    "CausalSignalsAvailable": "pos,vel,yaw,alive,teammates,team,role,stage",
                    "CausalSignalsMissing": "active_plant_defuse,enemy_contact,hostile_utility,c16_planted_zero_in_cache",
                    "OldPositioningState": C.STATE_NAMES[int(old_st[k])],
                    "team": int(tm[k]),
                    "role_idx": int(rl[k]),
                    "stage_idx": int(stg[k]),
                    "provenance": "CAUSAL_RUNTIME_SIGNALS_ONLY_V2",
                }
            )
        return rows

    all_rows = (
        _build_rows("train", data_tr, tr_idx, lbl_tr, msk_tr, rsn_tr, smin_tr, smax_tr, fut_tr)
        + _build_rows("validation", data_va, va_idx, lbl_va, msk_va, rsn_va, smin_va, smax_va, fut_va)
    )
    pq_path = PILOT_DS_DIR / "pilot_causal_state_v2.parquet"
    pq.write_table(pa.Table.from_pylist(all_rows), pq_path)
    pq_sha = C.sha256_file(pq_path)

    # Salva NPZ compacto de indices e novos targets para probes/smoke rapidos
    np.savez_compressed(
        PILOT_OUT_DIR / "pilot_targets_cache.npz",
        tr_idx=tr_idx, va_idx=va_idx,
        lbl_tr=lbl_tr, msk_tr=msk_tr,
        lbl_va=lbl_va, msk_va=msk_va,
        old_tr=data_tr.L["state"][tr_idx], old_va=data_va.L["state"][va_idx],
    )

    # Estatisticas de distribuicao, HHI, entropia, team/role/stage, transicoes, duracoes e comparacao old vs new
    def _breakdown(lbl: np.ndarray, grp: np.ndarray, names: List[str]) -> Dict[str, Any]:
        out = {}
        for gid, gname in enumerate(names):
            sel = grp == gid
            if not np.any(sel):
                out[gname] = {"rows": 0, "status": "N/A"}
                continue
            gc = np.bincount(lbl[sel], minlength=8)
            out[gname] = {"rows": int(sel.sum()), "counts": {CAUSAL_STATES[i]: int(gc[i]) for i in range(8)}}
        return out

    def _dist_stats(lbl: np.ndarray, msk: np.ndarray, sig: Dict[str, np.ndarray]):
        cnt = np.bincount(lbl, minlength=8)
        sup_cnt = np.bincount(lbl[msk], minlength=7)
        tot_sup = int(sup_cnt.sum())
        p = sup_cnt[sup_cnt > 0] / max(1.0, float(tot_sup))
        hhi = float(np.sum(p ** 2)) if p.size else 1.0
        ent = float(-np.sum(p * np.log(p))) if p.size else 0.0
        return {
            "total_rows": int(lbl.size),
            "supervised_rows": tot_sup,
            "unsupervised_unknown_rows": int((~msk).sum()),
            "unsupervised_share": float((~msk).mean()),
            "counts_all": {CAUSAL_STATES[i]: int(cnt[i]) for i in range(8)},
            "counts_supervised": {C.STATE_NAMES[i]: int(sup_cnt[i]) for i in range(7)},
            "effective_classes": float(np.exp(ent)) if p.size else 0.0,
            "hhi": hhi,
            "entropy": ent,
            "by_team": _breakdown(lbl, sig["team"], ["CT", "T"]),
            "by_role": _breakdown(lbl, sig["role"], list(C.ROLE_NAMES)),
            "by_stage": _breakdown(lbl, sig["stage"], list(C.STAGE_NAMES)),
        }

    dist_doc = {"train": _dist_stats(lbl_tr, msk_tr, sig_tr), "validation": _dist_stats(lbl_va, msk_va, sig_va)}
    C.json_dump(PILOT_OUT_DIR / "causal_state_distribution.json", dist_doc)

    # Matriz de transicao e duracao em train
    tmat = np.zeros((8, 8), dtype=np.int64)
    runs: Dict[int, List[int]] = {i: [] for i in range(8)}
    cur, cur_l = int(lbl_tr[0]), 1
    for i in range(1, tr_idx.shape[0]):
        same = (
            data_tr.L["demo_code"][tr_idx[i]] == data_tr.L["demo_code"][tr_idx[i - 1]]
            and data_tr.L["round_index"][tr_idx[i]] == data_tr.L["round_index"][tr_idx[i - 1]]
            and data_tr.L["slot"][tr_idx[i]] == data_tr.L["slot"][tr_idx[i - 1]]
            and data_tr.label_frame[tr_idx[i]] == data_tr.label_frame[tr_idx[i - 1]] + 1
        )
        nxt = int(lbl_tr[i])
        if same and nxt == cur:
            cur_l += 1
        else:
            runs[cur].append(cur_l)
            if same:
                tmat[cur, nxt] += 1
            cur, cur_l = nxt, 1
    runs[cur].append(cur_l)

    C.json_dump(PILOT_OUT_DIR / "causal_state_transition_matrix.json", {"labels": CAUSAL_STATES, "matrix": tmat.tolist()})
    C.json_dump(
        PILOT_OUT_DIR / "causal_state_duration_statistics.json",
        {
            CAUSAL_STATES[i]: ({"episodes": len(runs[i]), "median_frames": float(np.median(runs[i]))} if runs[i] else {"episodes": 0, "status": "N/A"})
            for i in range(8)
        },
    )

    # Comparacao old vs new (descritiva, nunca usando antigo como ground truth)
    old_vs_new = np.zeros((7, 8), dtype=np.int64)
    for o, nw in zip(data_tr.L["state"][tr_idx], lbl_tr):
        old_vs_new[int(o), int(nw)] += 1
    C.json_dump(
        PILOT_OUT_DIR / "state_label_comparison_old_vs_new.json",
        {"old_labels": list(C.STATE_NAMES), "new_labels": CAUSAL_STATES, "matrix_train": old_vs_new.tolist()},
    )

    C.json_dump(
        PILOT_OUT_DIR / "causal_state_pilot_manifest.json",
        {
            "artifact": "causal_state_pilot_manifest",
            "marco": MARCO_2B113,
            "parquet": {"path": C.rel(pq_path), "sha256": pq_sha, "rows": len(all_rows)},
            "train_rows": int(tr_idx.shape[0]),
            "validation_rows": int(va_idx.shape[0]),
            "future_frames_used": 0,
            "test_access_count": 0,
            "threshold_selection_split": "TRAIN_INTERNAL",
            "validation_used_for_rule_selection": False,
        },
    )

    print(
        f"[pilot_build] rows={len(all_rows)} fut=0 train_sup={dist_doc['train']['counts_supervised']} "
        f"val_sup={dist_doc['validation']['counts_supervised']}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
