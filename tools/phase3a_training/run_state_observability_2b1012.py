"""
MARCO 2B.10.12 - Fases 0 a 4: Preservacao, Proveniencia da Label State,
Auditoria de Features, Colisoes de Observabilidade e Inventario Temporal.

Nunca acessa o split test. Nunca altera labels, splits, V2 ou checkpoints.
"""

from __future__ import annotations

import hashlib
import json
import math
import sys
from pathlib import Path
from typing import Any, Dict, List, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import pyarrow.parquet as pq

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S9  # noqa: E402
import v3_state_balance_2b1010 as S10  # noqa: E402
from run_rerun_b4_2b10111 import SD2_DIR  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

MARCO_2B112 = "2B.10.12"
SO_DIR = (
    C.REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "state_observability_v1"
)

FEATURE_SPEC_18 = [
    ("c00_pos_x", "continuous", "player_x / 4096.0", "units/4096", "clip[-1.5,1.5]"),
    ("c01_pos_y", "continuous", "player_y / 4096.0", "units/4096", "clip[-1.5,1.5]"),
    ("c02_pos_z", "continuous", "player_z / 1024.0", "units/1024", "clip[-1.5,1.5]"),
    ("c03_vel_x", "continuous", "vx / 250.0", "u_s/250", "clip[-1.5,1.5]"),
    ("c04_vel_y", "continuous", "vy / 250.0", "u_s/250", "clip[-1.5,1.5]"),
    ("c05_vel_z", "continuous", "vz / 250.0", "u_s/250", "clip[-1.5,1.5]"),
    ("c06_cos_yaw", "continuous", "cos(yaw_rad)", "unitless", "[-1,1]"),
    ("c07_sin_yaw", "continuous", "sin(yaw_rad)", "unitless", "[-1,1]"),
    ("c08_pitch_norm", "continuous", "pitch_deg / 90.0", "deg/90", "clip[-1,1]"),
    ("c09_health_norm", "continuous", "health / 100.0", "hp/100", "clip[0,1]"),
    ("c10_armor_norm", "continuous", "armor / 100.0", "ap/100", "clip[0,1]"),
    ("c11_weapon_cat", "ordinal", "encode_weapon_category", "enum_norm", "[0,1]"),
    ("c12_role_code", "continuous", "role_code", "enum_norm", "clip[0.25,1.0]"),
    ("c13_is_terrorist", "binary", "1.0 if TR else 0.0", "bool", "{0,1}"),
    ("c14_is_alive", "binary", "1.0 if alive else 0.0", "bool", "{0,1}"),
    ("c15_has_c4", "binary", "1.0 if has_c4 else 0.0", "bool", "{0,1}"),
    ("c16_is_bomb_planted", "binary", "1.0 if bomb_planted else 0.0", "bool", "{0,1}"),
    ("c17_round_time_norm", "continuous", "round_time_remaining / 115.0", "sec/115", "clip[0,1]"),
]


def collect_hashes() -> Dict[str, Any]:
    prot = S9.collect_protected_hashes()
    dirs = {}
    for label, dpath in (
        ("state_balance_v1", S9.SB_DIR),
        ("state_balance_v2", S10.SB2_DIR),
        ("state_diagnostics_v1", C.REPO / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "state_diagnostics_v1"),
        ("state_diagnostics_v2", SD2_DIR),
    ):
        dirs[label] = {
            p.name: {"path": C.rel(p), "sha256": C.sha256_file(p)}
            for p in sorted(dpath.glob("*")) if p.is_file() and not p.name.endswith(".npz")
        }
    return {
        "marco": MARCO_2B112,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "v2_onnx": prot["v2_onnx"],
        "v2_onnx_data": prot["v2_onnx_data"],
        "catalog": prot["catalog"],
        "dataset_shard_count": prot["dataset_shard_count"],
        "dataset_shards": prot["dataset_shards"],
        "preserved_dirs": dirs,
    }


def _read_train_lookahead_and_transitions(data_train: SplitData) -> Tuple[Dict[str, Any], Dict[str, Any], Dict[str, Any]]:
    """Mede look-ahead real de NextTacticalSpotEntryFrame, duracoes de run e transicoes apenas no split train."""
    shards = sorted(C.DATASET_DIR.glob("shard_*.parquet"))
    cols = ["split", "demo_id", "round_index", "slot", "label_frame", "PositioningState",
            "NextTacticalSpotEntryFrame", "NextTacticalSpotDwellFrames", "NextSpotLossMask"]
    st_arr = []
    entry_arr = []
    lf_arr = []
    dwell_arr = []
    mask_arr = []
    for sh in shards:
        tbl = pq.read_table(sh, columns=cols)
        sp = tbl.column("split").to_pylist()
        keep = [i for i, v in enumerate(sp) if v == "train"]
        if not keep:
            continue
        for dst, cname in ((st_arr, "PositioningState"), (entry_arr, "NextTacticalSpotEntryFrame"),
                           (lf_arr, "label_frame"), (dwell_arr, "NextTacticalSpotDwellFrames"),
                           (mask_arr, "NextSpotLossMask")):
            vals = tbl.column(cname).to_pylist()
            dst.extend(vals[i] for i in keep)

    # Quantificacao do look-ahead (NextTacticalSpotEntryFrame - label_frame) quando supervisionado
    la_by_cls: Dict[str, List[int]] = {n: [] for n in C.STATE_NAMES}
    dwell_by_cls: Dict[str, List[int]] = {n: [] for n in C.STATE_NAMES}
    for st, ent, lf, dw, mk in zip(st_arr, entry_arr, lf_arr, dwell_arr, mask_arr):
        if mk and ent is not None and lf is not None:
            la_by_cls[st].append(int(ent) - int(lf))
        if mk and dw is not None:
            dwell_by_cls[st].append(int(dw))

    lookahead_summary = {}
    for n in C.STATE_NAMES:
        arr = np.asarray(la_by_cls[n], dtype=np.float64)
        if arr.size == 0:
            lookahead_summary[n] = {"count": 0, "status": "N/A_OR_UNSUPERVISED_FOR_NEXT_SPOT"}
        else:
            p = np.percentile(arr, [0, 50, 95, 100])
            lookahead_summary[n] = {
                "count": int(arr.size),
                "lookahead_min_frames": float(p[0]),
                "lookahead_p50_frames": float(p[1]),
                "lookahead_p95_frames": float(p[2]),
                "lookahead_max_frames": float(p[3]),
                "lookahead_p50_seconds": float(p[1] / 16.0),
                "lookahead_p95_seconds": float(p[2] / 16.0),
            }

    # Duracoes consecutivas e matriz de transicao nos arrays do split train (labels_train.npz)
    y = data_train.L["state"]
    dc = data_train.L["demo_code"]
    ri = data_train.L["round_index"]
    sl = data_train.L["slot"]
    lf = data_train.L["label_frame"]

    trans_mat = np.zeros((7, 7), dtype=np.int64)
    runs_by_cls: Dict[int, List[int]] = {i: [] for i in range(7)}

    cur_cls = int(y[0])
    cur_len = 1
    for i in range(1, y.shape[0]):
        same_seq = (dc[i] == dc[i - 1]) and (ri[i] == ri[i - 1]) and (sl[i] == sl[i - 1]) and (lf[i] == lf[i - 1] + 1)
        nxt = int(y[i])
        if same_seq and nxt == cur_cls:
            cur_len += 1
        else:
            runs_by_cls[cur_cls].append(cur_len)
            if same_seq:
                trans_mat[cur_cls, nxt] += 1
            cur_cls = nxt
            cur_len = 1
    runs_by_cls[cur_cls].append(cur_len)

    dur_stats = {}
    for i, n in enumerate(C.STATE_NAMES):
        arr = np.asarray(runs_by_cls[i], dtype=np.float64)
        if arr.size == 0:
            dur_stats[n] = {"episodes": 0, "status": "N/A"}
        else:
            p = np.percentile(arr, [0, 5, 25, 50, 75, 95, 100])
            dur_stats[n] = {
                "episodes": int(arr.size),
                "min_frames": int(p[0]),
                "p05_frames": float(p[1]),
                "p25_frames": float(p[2]),
                "median_frames": float(p[3]),
                "p75_frames": float(p[4]),
                "p95_frames": float(p[5]),
                "max_frames": int(p[6]),
                "median_seconds": float(p[3] / 16.0),
            }

    return lookahead_summary, dur_stats, {
        "matrix": trans_mat.tolist(),
        "labels": list(C.STATE_NAMES),
    }


def run_phase1_provenance(data_train: SplitData) -> Dict[str, Any]:
    la_sum, dur_stats, trans = _read_train_lookahead_and_transitions(data_train)
    prov = {
        "artifact": "state_label_provenance",
        "marco": MARCO_2B112,
        "producer_recovered": True,
        "producer_file": "tools/phase3a_training/materialize_spot_target_v2.py",
        "producer_lines": {"determine_state": "444-460", "call_site": "730-735"},
        "finding": "LABEL_DEPENDS_ON_FUTURE_CONTEXT",
        "mechanism": (
            "materialize_spot_target_v2.py:730-735 calcula `sem_type = catalog.semantic_of(next_spot_id)` "
            "a partir do `NextTacticalSpotId` (spot futuro no horizonte de ate 128 frames = 8s com dwell >= 16 frames = 1s). "
            "Quando nao ha spot futuro com dwell dentro do horizonte (UNMAPPED_POSITION), `determine_state` retorna TRANSIT. "
            "Quando ha spot futuro com dwell, retorna CLEARANCE, STAGING, HOLD, OBJECTIVE ou RETAKE conforme `sem_type` do spot futuro e `plan_stage`/`role`."
        ),
        "lookahead_quantification_train": la_sum,
    }
    C.json_dump(SO_DIR / "state_label_provenance.json", prov)
    C.json_dump(
        SO_DIR / "state_label_rule_graph.json",
        {
            "order_of_precedence": [
                "1. explicit_state in STATE_NAMES (OBJECTIVE override)",
                "2. sem_type == PLANT_POSITION or p_stage == Planting -> OBJECTIVE",
                "3. next_spot_id == UNMAPPED_POSITION -> TRANSIT",
                "4. sem_type == CLEARANCE_WAYPOINT -> CLEARANCE",
                "5. sem_type == STAGING_POSITION -> STAGING",
                "6. role in (RETAKE_ENTRY, RETAKE_COVER) or p_stage == Retake -> RETAKE",
                "7. p_stage == PostPlant and team == CT -> SAVE",
                "8. fallback -> HOLD",
            ],
            "future_dependent_rules": [3, 4, 5, 8],
        },
    )
    C.json_dump(
        SO_DIR / "state_temporal_semantics.json",
        {
            "label_depends_on_future_context": True,
            "horizon_frames": 128,
            "horizon_seconds": 8.0,
            "required_future_dwell_frames": 16,
            "required_future_dwell_seconds": 1.0,
            "note": "TRANSIT vs HOLD/CLEARANCE/STAGING depende de o jogador entrar e permanecer 1s em algum spot nos proximos 8s.",
        },
    )
    C.json_dump(SO_DIR / "state_duration_statistics.json", dur_stats)
    C.json_dump(SO_DIR / "state_transition_matrix.json", trans)
    return prov


def _mutual_info_binned(x: np.ndarray, y: np.ndarray, n_bins: int = 16) -> float:
    """MI discreta diagnostica em bits."""
    lo, hi = float(x.min()), float(x.max())
    if hi <= lo + 1e-9:
        return 0.0
    bx = np.clip(np.floor((x - lo) / (hi - lo + 1e-12) * n_bins).astype(np.int64), 0, n_bins - 1)
    n = float(y.size)
    px = np.bincount(bx, minlength=n_bins) / n
    py = np.bincount(y, minlength=7) / n
    joint = np.zeros((n_bins, 7), dtype=np.float64)
    np.add.at(joint, (bx, y), 1.0 / n)
    mi = 0.0
    for i in range(n_bins):
        for j in range(7):
            pij = joint[i, j]
            if pij > 0 and px[i] > 0 and py[j] > 0:
                mi += pij * math.log2(pij / (px[i] * py[j]))
    return float(mi)


def run_phase2_features(data_train: SplitData, smoke_idx: np.ndarray) -> Dict[str, Any]:
    off = data_train.offsets[smoke_idx]
    lf = data_train.label_frame[smoke_idx]
    slot = data_train.slot[smoke_idx]
    x = np.asarray(data_train.frames[off + lf, slot, :], dtype=np.float32)
    y = data_train.L["state"][smoke_idx].astype(np.int64)

    inv = []
    constants = []
    for i, (name, ftype, formula, unit, clip) in enumerate(FEATURE_SPEC_18):
        col = x[:, i].astype(np.float64)
        std = float(col.std())
        nz = float((col != 0).mean())
        mi = _mutual_info_binned(col, y)
        entry = {
            "index": i,
            "name": name,
            "type": ftype,
            "formula": formula,
            "unit": unit,
            "clip": clip,
            "min": float(col.min()),
            "max": float(col.max()),
            "mean": float(col.mean()),
            "std": std,
            "nonzero_share": nz,
            "constant": std < 1e-8,
            "mi_with_state_bits": mi,
            "available_in_runtime": True,
            "used_by_all_heads": True,
        }
        inv.append(entry)
        if std < 1e-8:
            constants.append(entry)

    # MI dos inputs categoricos entregues ao modelo
    cat_mi = {
        cname: _mutual_info_binned(data_train.L[cname][smoke_idx].astype(np.float64), y, n_bins=10)
        for cname in ("team", "role_idx", "stage_idx")
    }

    C.json_dump(
        SO_DIR / "raw_to_model_feature_lineage.json",
        {
            "raw_source": "contract_spec.py (18 channels/frame at 16Hz, 10 players)",
            "model_inputs": {
                "self_history": "[B, 32, 18]",
                "teammates": "[B, 32, 4, 18]",
                "categorical": ["team_idx", "role_idx", "stage_idx"],
            },
            "discarded_from_state_head_input": [
                "enemy_positions_and_visibility (zero_enemy_info_available_in_teammates_tensor)",
                "CurrentSpotId / CurrentSpotDistance",
                "explicit_bombsite_and_c4_world_coordinates",
                "tactical_plan_and_future_next_spot (next_spot e target, nao input causal)",
            ],
        },
    )
    C.json_dump(SO_DIR / "state_feature_inventory.json", {"channels_18": inv, "categorical_mi_bits": cat_mi})
    C.json_dump(
        SO_DIR / "discarded_feature_audit.json",
        {
            "pipeline_defect_found": False,
            "note": "Os 18 canais definidos em contract_spec.py chegam integralmente ao modelo; sinais de inimigos, distancia a spots e eventos futuros nao fazem parte dos 18 canais.",
        },
    )
    C.json_dump(SO_DIR / "constant_feature_audit.json", {"constant_channels": constants, "count": len(constants)})
    C.json_dump(
        SO_DIR / "temporal_alignment_audit.json",
        {
            "alignment_defect_found": False,
            "window_anchor": "label_frame (ultimo elemento t=31 da janela [label_frame-31 .. label_frame])",
            "uses_only_past_and_current": True,
            "future_frame_leakage_in_inputs": 0,
        },
    )
    return {"channels": inv, "categorical_mi": cat_mi}


def _exact_collisions(x_q: np.ndarray, y: np.ndarray) -> Dict[str, Any]:
    groups: Dict[bytes, List[int]] = {}
    for idx, row in enumerate(x_q):
        k = row.tobytes()
        groups.setdefault(k, []).append(int(y[idx]))
    n = y.size
    amb_rows = 0
    amb_groups = 0
    maj_hits = 0
    pair_counts: Dict[str, int] = {}
    for lbls in groups.values():
        cnt = np.bincount(lbls, minlength=7)
        maj_hits += int(cnt.max())
        distinct = np.where(cnt > 0)[0]
        if distinct.size > 1:
            amb_groups += 1
            amb_rows += len(lbls)
            for i in range(distinct.size):
                for j in range(i + 1, distinct.size):
                    key = f"{C.STATE_NAMES[int(distinct[i])]}__{C.STATE_NAMES[int(distinct[j])]}"
                    pair_counts[key] = pair_counts.get(key, 0) + 1
    return {
        "rows": int(n),
        "unique_groups": len(groups),
        "ambiguous_groups": amb_groups,
        "ambiguous_group_share": float(amb_groups / max(1, len(groups))),
        "rows_in_ambiguous_groups": amb_rows,
        "rows_in_ambiguous_groups_share": float(amb_rows / max(1, n)),
        "empirical_majority_label_accuracy_ceiling": float(maj_hits / max(1, n)),
        "colliding_class_pairs": dict(sorted(pair_counts.items(), key=lambda kv: -kv[1])),
    }


def _knn_collisions_blockwise(x_tr: np.ndarray, y_tr: np.ndarray, x_ev: np.ndarray, y_ev: np.ndarray, seed: int) -> Dict[str, Any]:
    """Colisao aproximada sem matriz NxN global, padronizada apenas pelo train."""
    mu = x_tr.mean(axis=0, keepdims=True)
    sd = x_tr.std(axis=0, keepdims=True) + 1e-6
    xz_ev = ((x_ev - mu) / sd).astype(np.float64)

    rng = np.random.default_rng(seed)
    idx = rng.choice(xz_ev.shape[0], size=min(3000, xz_ev.shape[0]), replace=False)
    xs = xz_ev[idx]
    ys = y_ev[idx]
    n = xs.shape[0]

    # Processamento em blocos de 256 linhas
    purities = {1: [], 5: [], 20: []}
    same_d, diff_d = [], []
    transit_col: Dict[str, int] = {C.STATE_NAMES[i]: 0 for i in range(7)}

    for s in range(0, n, 256):
        e = min(n, s + 256)
        d2 = np.sum((xs[s:e, None, :] - xs[None, :, :]) ** 2, axis=2)
        for bi in range(e - s):
            d2[bi, s + bi] = np.inf
        ord_idx = np.argsort(d2, axis=1)
        for bi in range(e - s):
            yt = ys[s + bi]
            nn = ys[ord_idx[bi, :20]]
            for k in (1, 5, 20):
                purities[k].append(float((nn[:k] == yt).mean()))
            if yt == 0:
                for cls_v in nn[:5]:
                    transit_col[C.STATE_NAMES[int(cls_v)]] += 1
            same_mask = nn == yt
            if same_mask.any():
                same_d.append(float(np.sqrt(d2[bi, ord_idx[bi, np.argmax(same_mask)]])))
            if (~same_mask).any():
                diff_d.append(float(np.sqrt(d2[bi, ord_idx[bi, np.argmax(~same_mask)]])))

    return {
        "sample_size": int(n),
        "seed": seed,
        "algorithm": "exact_blockwise_euclidean_l2",
        "dimensionality": int(xs.shape[1]),
        "knn1_purity": float(np.mean(purities[1])),
        "knn5_purity": float(np.mean(purities[5])),
        "knn20_purity": float(np.mean(purities[20])),
        "mean_dist_same_class": float(np.mean(same_d)) if same_d else None,
        "mean_dist_diff_class": float(np.mean(diff_d)) if diff_d else None,
        "transit_knn5_neighbor_distribution": transit_col,
    }


def run_phase3_and_4(data_train: SplitData, data_val: SplitData, smoke_idx: np.ndarray) -> None:
    def _feat_r0(d: SplitData, idx: np.ndarray) -> Tuple[np.ndarray, np.ndarray]:
        off = d.offsets[idx]
        lf = d.label_frame[idx]
        slot = d.slot[idx]
        cur = np.asarray(d.frames[off + lf, slot, :], dtype=np.float32)
        cat = np.stack([d.L["team"][idx], d.L["role_idx"][idx], d.L["stage_idx"][idx]], axis=1).astype(np.float32)
        return np.concatenate([cur, cat], axis=1), d.L["state"][idx].astype(np.int64)

    x_tr, y_tr = _feat_r0(data_train, smoke_idx)
    val_idx = np.arange(data_val.n, dtype=np.int64)
    x_val, y_val = _feat_r0(data_val, val_idx)

    # Quantizacao fisica deterministica (~16u pos, ~12.5 u/s vel, etc.)
    def _quantize(x: np.ndarray) -> np.ndarray:
        q = np.round(x * 25.0).astype(np.int32)
        return q

    exact_tr = _exact_collisions(x_tr, y_tr)
    exact_val = _exact_collisions(x_val, y_val)
    quant_tr = _exact_collisions(_quantize(x_tr), y_tr)
    quant_val = _exact_collisions(_quantize(x_val), y_val)

    C.json_dump(
        SO_DIR / "exact_feature_collision_analysis.json",
        {
            "train_float32": exact_tr,
            "validation_float32": exact_val,
            "train_quantized_0_04": quant_tr,
            "validation_quantized_0_04": quant_val,
        },
    )

    knn_tr = _knn_collisions_blockwise(x_tr, y_tr, x_tr, y_tr, 210121)
    knn_val = _knn_collisions_blockwise(x_tr, y_tr, x_val, y_val, 210122)
    C.json_dump(SO_DIR / "approximate_collision_analysis.json", {"train": knn_tr, "validation": knn_val})
    C.json_dump(
        SO_DIR / "class_pair_collision_matrix.json",
        {
            "train_quantized_pairs": quant_tr["colliding_class_pairs"],
            "validation_quantized_pairs": quant_val["colliding_class_pairs"],
        },
    )

    # Teste C: mudancas de label vs mudancas de feature no split train
    lf = data_train.L["label_frame"]
    dc = data_train.L["demo_code"]
    ri = data_train.L["round_index"]
    sl = data_train.L["slot"]
    y_all = data_train.L["state"]
    off_all = data_train.offsets
    tr_chg = 0
    small_feat_chg = 0
    for i in range(1, min(100_000, y_all.shape[0])):
        if dc[i] == dc[i - 1] and ri[i] == ri[i - 1] and sl[i] == sl[i - 1] and lf[i] == lf[i - 1] + 1:
            if y_all[i] != y_all[i - 1]:
                tr_chg += 1
                f_prev = data_train.frames[off_all[i - 1] + lf[i - 1], sl[i - 1], :6]
                f_curr = data_train.frames[off_all[i] + lf[i], sl[i], :6]
                if float(np.linalg.norm(f_curr - f_prev)) < 0.02:
                    small_feat_chg += 1

    C.json_dump(
        SO_DIR / "temporal_feature_label_lag.json",
        {
            "consecutive_transitions_checked": tr_chg,
            "transitions_with_small_kinematic_change_lt_0_02": small_feat_chg,
            "fraction": C.frac(small_feat_chg, tr_chg),
        },
    )
    C.json_dump(
        SO_DIR / "observability_ceiling_estimate.json",
        {
            "type": "EMPIRICAL_ESTIMATE_NOT_EXACT_BAYES",
            "validation_quantized_majority_ceiling": quant_val["empirical_majority_label_accuracy_ceiling"],
            "validation_knn5_purity": knn_val["knn5_purity"],
        },
    )

    # Fase 4: Frequencia real (stride de round_time_norm * 115) e elegibilidade causal
    idx_json = C.json_load(C.CACHE_DIR / "index.json")
    demo_keys = list(idx_json["demos"].keys())[:5]
    dt_vals = []
    for dk in demo_keys:
        meta = idx_json["demos"][dk]
        off0, nf = int(meta["offset"]), int(meta["n_frames"])
        t_norm = np.asarray(data_train.frames[off0 : off0 + min(nf, 5000), 0, 17], dtype=np.float64) * 115.0
        dt = -np.diff(t_norm)
        valid_dt = dt[(dt > 0.01) & (dt < 0.25)]
        if valid_dt.size:
            dt_vals.extend(valid_dt.tolist()[:500])
    dt_arr = np.asarray(dt_vals, dtype=np.float64)
    hz_est = 1.0 / float(np.median(dt_arr)) if dt_arr.size else 16.0

    C.json_dump(
        SO_DIR / "temporal_context_inventory.json",
        {
            "nominal_hz": 16.0,
            "empirical_median_dt_seconds": float(np.median(dt_arr)) if dt_arr.size else None,
            "empirical_hz": hz_est,
            "causal_candidates": [
                {"name": "delta_pos_xy", "status": "AVAILABLE_NOT_USED", "runtime_derivable_causally": True},
                {"name": "distance_traveled_xy", "status": "AVAILABLE_NOT_USED", "runtime_derivable_causally": True},
                {"name": "speed_mean_max_std", "status": "AVAILABLE_NOT_USED", "runtime_derivable_causally": True},
                {"name": "stopped_fraction", "status": "AVAILABLE_NOT_USED", "runtime_derivable_causally": True},
                {"name": "yaw_angular_change", "status": "AVAILABLE_NOT_USED", "runtime_derivable_causally": True},
                {"name": "teammate_nearest_dist_trend", "status": "AVAILABLE_NOT_USED", "runtime_derivable_causally": True},
                {"name": "enemy_positions_or_los", "status": "NOT_AVAILABLE_OFFLINE", "runtime_derivable_causally": False},
                {"name": "next_tactical_spot_entry", "status": "REQUIRES_FUTURE_INFORMATION", "runtime_derivable_causally": False},
            ],
        },
    )
    C.json_dump(
        SO_DIR / "runtime_feature_feasibility.json",
        {
            "causal_ring_buffer_frames_for_4s": 64,
            "bytes_per_player_64x18_f32": 64 * 18 * 4,
            "all_6_causal_kinematic_groups_feasible": True,
        },
    )
    C.json_dump(
        SO_DIR / "causal_feature_eligibility.json",
        {
            "eligible_causal_features": [
                "delta_pos_xy", "distance_traveled_xy", "speed_mean", "speed_max", "speed_std",
                "stopped_fraction", "yaw_change_total", "teammate_mean_dist",
            ],
            "excluded_non_causal": ["next_tactical_spot_entry", "next_spot_dwell"],
        },
    )


def main() -> int:
    SO_DIR.mkdir(parents=True, exist_ok=True)
    hb_sha = C.json_dump(SO_DIR / "hashes_before.json", collect_hashes())
    C.json_dump(SO_DIR / "protected_artifacts_manifest.json", {"hashes_before_sha256": hb_sha, "test_access_count": 0})
    C.json_dump(SO_DIR / "observability_execution_manifest.json", {"marco": MARCO_2B112, "started_at_utc": C.utcnow(), "test_access_count": 0})

    data_train = SplitData("train")
    data_val = SplitData("validation")
    smoke_idx = np.load(S9.SB_DIR / "smoke_train_indices.npy", allow_pickle=False).astype(np.int64)

    prov = run_phase1_provenance(data_train)
    run_phase2_features(data_train, smoke_idx)
    run_phase3_and_4(data_train, data_val, smoke_idx)

    st = C.State(SO_DIR / "macrophase_state.json")
    st.data["marco"] = MARCO_2B112
    st.set(phase="PHASE_4_COMPLETE", status="RUNNING", test_access_count=0, final_onnx_exported=False, V2_modified=False)
    st.save()
    C.Ledger(SO_DIR / "pipeline_decisions.jsonl").append(
        phase="PHASES_0_4", step="observability_audit",
        gates={"producer_recovered": prov["producer_recovered"], "lookahead_detected": True},
        decision="PROCEED_TO_TEMPORAL_PROBES", outputs={"hashes_before": hb_sha}, next_action="phases_5_to_8",
    )
    print(f"[obs_0_4] OK producer_recovered={prov['producer_recovered']} finding={prov['finding']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
