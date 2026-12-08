"""
MARCO 2B.10.15 - Fases 4, 5, 6 e 7:
Auditoria Tatica Completa da Head Spot, Classificacao de Erros, Ranking Top-K,
Simulacao de Filtros Offline do Decoder e Decisao da Head Spot (sem novo treino).
"""

from __future__ import annotations

import json
import sys
import time
from pathlib import Path
from typing import Any, Dict, List, Sequence, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402
from train_v3_2b108 import build_model, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData, joint_decode, macro_index_array  # noqa: E402

MARCO_2B115 = "2B.10.15"
OUT_15 = C.RUN_DIR.parent / "cs2_shadow_validation_v1"

CT_ALLOWLIST = {
    "a_firebox_ninja_hold", "a_triple_box_hold", "a_shadow_under_palace",
    "ct_a_sand_pit_under_palace_hold_caverna", "a_tetris_corner_ramp_palace",
    "b_van_behind_apps_hold", "b_forest_bench_hold_apps", "b_short_pillar_hold_apps",
    "b_short_pillar_bomb_control", "b_site_default_plant_box", "ct_b_edward_under_apps",
    "ct_b_empty_pillar_jail", "mid_window_right_deep", "mid_connector_bottom",
    "mid_catwalk_short", "mid_underground_sub", "mid_chair_delpan_hold",
    "mid_ladder_room_control", "ct_b_short_arch_hold_mid",
}
TR_ALLOWLIST = {
    "tr_a_ramp_staging_wait", "a_palace_deep_room", "a_palace_balcony_tr",
    "a_tetris_corner_ramp_palace", "a_tetris_top_control", "a_default_plant_headshot",
    "mid_top_mid_boxes", "mid_catwalk_short", "mid_underground_sub",
    "mid_connector_bottom", "mid_chair_delpan_hold", "tr_b_apps_house_staging",
    "tr_b_tapete_window_market_awp", "tr_b_tapete_window_bomb_curve",
    "b_site_default_plant_box", "b_van_behind_bomb_hold", "tr_b_forest_hold_short",
    "tr_b_forest_hold_market",
}


def _weighted_f1(cm: np.ndarray) -> float:
    prf = M.per_class_prf(cm)
    sup = prf["support"]
    act = sup > 0
    if not act.any():
        return 0.0
    return float(np.sum(prf["f1"][act] * sup[act]) / max(1.0, float(sup[act].sum())))


def _subset_spot_metrics(
    name: str,
    sel_mask: np.ndarray,
    y_spot: np.ndarray,
    pred_spot: np.ndarray,
    logits: np.ndarray,
    cat_ids: Sequence[str],
    allowed_class_mask: np.ndarray | None = None,
    with_cm: bool = False,
) -> Dict[str, Any]:
    if not np.any(sel_mask):
        return {"subset": name, "n_samples": 0, "status": "N/A"}
    yt = y_spot[sel_mask]
    yp = pred_spot[sel_mask]
    lg = logits[sel_mask]
    if allowed_class_mask is not None:
        keep_y = allowed_class_mask[yt]
        if not np.any(keep_y):
            return {"subset": name, "n_samples": 0, "status": "N/A"}
        yt = yt[keep_y]
        yp = yp[keep_y]
        lg = lg[keep_y]

    cm = M.confusion_matrix(yt, yp, 53)
    prf = M.per_class_prf(cm)
    sup = prf["support"].astype(np.int64)
    if allowed_class_mask is not None:
        valid_classes = (sup > 0) & allowed_class_mask
    else:
        valid_classes = sup > 0
    mf1_val = float(np.mean(prf["f1"][valid_classes])) if valid_classes.any() else None
    wf1_val = _weighted_f1(cm)
    tk = M.topk_accuracy(lg, yt, (1, 3, 5))
    mr = M.mrr(lg, yt)
    probs = M.softmax(lg.astype(np.float64))
    cal = M.ece_and_curves(probs, yt)
    brier = M.brier_multiclass(probs, yt)
    pcnt = cm.sum(axis=0)
    eff = M.effective_classes(pcnt)
    top_share = float(pcnt.max() / max(1, int(pcnt.sum())))
    per_cls = {}
    for i, cid in enumerate(cat_ids):
        s = int(sup[i])
        per_cls[cid] = {
            "support": s,
            "predicted": int(pcnt[i]),
            "precision": None if s == 0 else float(prf["precision"][i]),
            "recall": None if s == 0 else float(prf["recall"][i]),
            "f1": None if s == 0 else float(prf["f1"][i]),
            "status": "N/A" if s == 0 else "ACTIVE",
        }
    out = {
        "subset": name,
        "n_samples": int(yt.size),
        "denominator_active_classes": int(valid_classes.sum()),
        "total_classes": 53,
        "macro_f1": mf1_val,
        "weighted_f1": wf1_val,
        "top1": tk["top1"],
        "top3": tk["top3"],
        "top5": tk["top5"],
        "mrr": mr["value"],
        "ece": cal["ece"],
        "brier": brier,
        "effective_predicted_classes": eff,
        "top_spot_share": top_share,
        "per_class": per_cls,
    }
    if with_cm:
        out["confusion_matrix"] = cm.tolist()
    return out


def _build_role_compat_matrix(spots_meta: List[Dict[str, Any]]) -> np.ndarray:
    """[10 runtime roles x 53 spots] bool."""
    mat = np.ones((len(C.ROLE_NAMES), 53), dtype=bool)
    for r_i, r_name in enumerate(C.ROLE_NAMES):
        for s_i, sp in enumerate(spots_meta):
            ar = {x.upper() for x in sp.get("allowed_roles", [])}
            if not ar:
                continue
            rn = r_name.upper()
            if rn in ("RETAKE_ENTRY", "SECOND_ENTRY"):
                ok = ("ENTRY" in ar) or ("ROTATOR" in ar) or ("SUPPORT" in ar)
            elif rn == "RETAKE_COVER":
                ok = ("SUPPORT" in ar) or ("ROTATOR" in ar) or ("ANCHOR" in ar)
            elif rn == "BOMB_CARRIER":
                ok = ("ENTRY" in ar) or ("SUPPORT" in ar) or ("LURKER" in ar)
            elif rn == "AWPER":
                ok = ("AWPER" in ar) or ("ANCHOR" in ar) or ("ROTATOR" in ar)
            else:
                ok = rn in ar
            mat[r_i, s_i] = ok
    return mat


def main() -> int:
    t0 = time.time()
    OUT_15.mkdir(parents=True, exist_ok=True)
    ledger = C.Ledger(OUT_15 / "pipeline_decisions.jsonl")
    st = C.State(OUT_15 / "macrophase_state.json")

    sel = C.json_load(C14.RUN_14_DIR / "selected_checkpoint.json")
    ck = torch.load(C.REPO / sel["checkpoint"], map_location="cpu", weights_only=False)
    model = build_model(int(sel["seed"]))
    model.load_state_dict(ck["model_state_dict"])
    model.eval()
    C.set_threads(C.NUM_THREADS)

    cat_full = C.json_load(C.CATALOG_PATH)
    spots_meta = cat_full["spots"]
    cat_ids = [s["id"] for s in spots_meta]
    cat_v3 = C.load_catalog()
    macro_idx = macro_index_array(cat_v3["macros"])

    masks = C.load_masks()
    sup_mask = np.array(masks["supervised_training"]["mask"], dtype=bool)
    can_mask = np.array(masks["authoritative_canary"]["mask"], dtype=bool)

    mb = mask_builder()
    data_va = SplitData("validation")

    # Coleta logits em validation (checkpoint congelado, 0 novo treino, 0 test)
    N = data_va.n
    raw_spot_l = np.empty((N, 53), dtype=np.float32)
    sec_l = np.empty((N, 5), dtype=np.float32)
    state_l = np.empty((N, 7), dtype=np.float32)
    cand_all = np.empty((N, 53), dtype=bool)
    tm_occ = np.empty((N, 53), dtype=bool)  # True se aliado vivo esta <= 180u do centro do spot

    spot_xyz = np.array([[float(s["x"]), float(s["y"]), float(s["z"])] for s in spots_meta], dtype=np.float32)  # [53,3]

    with torch.no_grad():
        for s in range(0, N, 512):
            e = min(N, s + 512)
            idx = np.arange(s, e, dtype=np.int64)
            inp = data_va.inputs(idx)
            team = data_va.L["team"][idx].astype(np.int64)
            cand = mb.build(team)
            out = model(
                inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
                torch.from_numpy(cand), inp["team_idx"], inp["role_idx"], inp["stage_idx"],
            )
            raw_spot_l[s:e] = out["raw_logits_spot"].numpy()
            sec_l[s:e] = out["logits_next_sector"].numpy()
            state_l[s:e] = out["logits_state"].numpy()
            cand_all[s:e] = cand

            # Verifica ocupacao fisica pelos 4 aliados no anchor frame (dist 3D <= 180u)
            tm_last = inp["teammates"].numpy()[:, -1, :, :]  # [B,4,18]
            tm_alive = tm_last[:, :, 14] > 0.5  # [B,4]
            tm_pos = np.stack([tm_last[:, :, 0] * 4096.0, tm_last[:, :, 1] * 4096.0, tm_last[:, :, 2] * 1024.0], axis=-1)  # [B,4,3]
            dists = np.linalg.norm(tm_pos[:, :, None, :] - spot_xyz[None, None, :, :], axis=-1)  # [B,4,53]
            tm_occ[s:e] = ((dists <= 180.0) & tm_alive[:, :, None]).any(axis=1)

    z_full = np.load(C14.FULL_DS_DIR / "causal_state_targets_full.npz", allow_pickle=False)
    c_lbl_va = z_full["lbl_va"].astype(np.int64)

    y_spot = data_va.L["spot"].astype(np.int64)
    spot_sup = data_va.L["spot_mask"] > 0.5
    team_va = data_va.L["team"].astype(np.int64)
    role_va = data_va.L["role_idx"].astype(np.int64)

    dec = joint_decode(raw_spot_l, sec_l, cand_all, macro_idx)
    pred_dec = dec["selected_spot"]
    masked_logits = np.where(cand_all, raw_spot_l, -1e9)
    # Scores filtrados por cand_mask + log p_sector para top-k do decoder conjunto
    dec_scores = dec["score"]
    dec_scores_finite = np.where(np.isfinite(dec_scores), dec_scores, -1e9)

    # --- FASE 4: AUDITORIA DE DENOMINADOR E RECORTES A..I ---
    sup_idx = np.where(spot_sup)[0]
    m_A = _subset_spot_metrics("A_all_53_canonical", spot_sup, y_spot, pred_dec, dec_scores_finite, cat_ids, with_cm=True)
    m_C = _subset_spot_metrics("C_supervised_training_mask_51", spot_sup, y_spot, pred_dec, dec_scores_finite, cat_ids, allowed_class_mask=sup_mask)
    m_D = _subset_spot_metrics("D_authoritative_canary_22", spot_sup, y_spot, pred_dec, dec_scores_finite, cat_ids, allowed_class_mask=can_mask, with_cm=True)

    # B: classes com support > 0 em validation
    val_sup_counts = np.bincount(y_spot[spot_sup], minlength=53)
    val_active_mask = val_sup_counts > 0
    m_B = _subset_spot_metrics("B_classes_with_support_in_val", spot_sup, y_spot, pred_dec, dec_scores_finite, cat_ids, allowed_class_mask=val_active_mask)

    by_team = {
        tname: _subset_spot_metrics(f"E_team_{tname}", spot_sup & (team_va == tid), y_spot, pred_dec, dec_scores_finite, cat_ids)
        for tid, tname in [(0, "CT"), (1, "TR")]
    }
    by_sector = {
        sname: _subset_spot_metrics(f"F_sector_{sname}", spot_sup & (macro_idx[y_spot] == sid), y_spot, pred_dec, dec_scores_finite, cat_ids)
        for sid, sname in enumerate(C.NEXT_SECTOR_NAMES)
    }
    by_role = {
        rname: _subset_spot_metrics(f"G_role_{rname}", spot_sup & (role_va == rid), y_spot, pred_dec, dec_scores_finite, cat_ids)
        for rid, rname in enumerate(C.ROLE_NAMES)
    }
    by_state = {
        st_name: _subset_spot_metrics(f"H_causal_state_{st_name}", spot_sup & (c_lbl_va == st_id), y_spot, pred_dec, dec_scores_finite, cat_ids)
        for st_id, st_name in enumerate(["TRANSIT", "CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE", "SAVE", "UNKNOWN"])
    }
    # Faixas de support em train
    tr_sup = C.load_class_support("train")
    tr_sup_arr = np.asarray(tr_sup, dtype=np.int64)
    bands = {
        "zero_support_0": tr_sup_arr == 0,
        "rare_1_to_24": (tr_sup_arr >= 1) & (tr_sup_arr <= 24),
        "low_25_to_99": (tr_sup_arr >= 25) & (tr_sup_arr <= 99),
        "mid_100_to_499": (tr_sup_arr >= 100) & (tr_sup_arr <= 499),
        "high_ge_500": tr_sup_arr >= 500,
    }
    by_band = {
        bname: _subset_spot_metrics(f"I_band_{bname}", spot_sup, y_spot, pred_dec, dec_scores_finite, cat_ids, allowed_class_mask=bmask)
        for bname, bmask in bands.items()
    }

    tst14 = C.json_load(C14.RUN_14_DIR / "test_evaluation.json")["metrics"]
    te_spot_sup = tst14["heads"]["spot_decoded"]["support"]
    te_active_cnt = sum(1 for v in te_spot_sup.values() if v > 0)

    denom_doc = {
        "marco": MARCO_2B115,
        "checkpoint": sel["checkpoint"],
        "universe_of_test_spot_decoded_macro_f1_00289": {
            "test_spot_macro_f1_2b1014": tst14["heads"]["spot_decoded"]["macro_f1"]["value"],
            "active_classes_in_test_denominator": te_active_cnt,
            "total_canonical_classes": 53,
            "test_spot_weighted_f1": _weighted_f1(np.asarray(tst14["heads"]["spot_decoded"]["confusion_matrix"])),
            "test_spot_top1": tst14["spot_rank_decoded"]["top1"],
            "test_spot_top3": tst14["spot_rank_decoded"]["top3"],
            "test_spot_top5": tst14["spot_rank_decoded"]["top5"],
            "test_spot_mrr": tst14["spot_rank_decoded"]["mrr"],
            "explanation": "macro-F1 da peso identico a classes raras com support 1..24 em 53 saidas; ranking top-k e MRR medem melhor a utilidade tatica.",
        },
        "validation_slices": {
            "A_all_53_canonical": {k: v for k, v in m_A.items() if k not in ("per_class", "confusion_matrix")},
            "B_support_gt_0_val": {k: v for k, v in m_B.items() if k != "per_class"},
            "C_supervised_51": {k: v for k, v in m_C.items() if k != "per_class"},
            "D_authoritative_canary_22": {k: v for k, v in m_D.items() if k not in ("per_class", "confusion_matrix")},
            "E_by_team": {k: {kk: vv for kk, vv in d.items() if kk != "per_class"} for k, d in by_team.items()},
            "F_by_sector": {k: {kk: vv for kk, vv in d.items() if kk != "per_class"} for k, d in by_sector.items()},
            "G_by_role": {k: {kk: vv for kk, vv in d.items() if kk != "per_class"} for k, d in by_role.items()},
            "H_by_causal_state": {k: {kk: vv for kk, vv in d.items() if kk != "per_class"} for k, d in by_state.items()},
            "I_by_train_support_band": {k: {kk: vv for kk, vv in d.items() if kk != "per_class"} for k, d in by_band.items()},
        },
    }
    C.json_dump(OUT_15 / "spot_metric_denominator_audit.json", denom_doc)
    C.json_dump(
        OUT_15 / "spot_support_audit.json",
        {
            "marco": MARCO_2B115,
            "validation_n_spot_supervised": int(spot_sup.sum()),
            "A_per_class": m_A["per_class"],
            "D_authoritative_canary_per_class": m_D["per_class"],
            "confusion_matrix_53x53_validation": m_A["confusion_matrix"],
        },
    )

    # --- FASE 5: CLASSIFICACAO DOS ERROS DE SPOT ---
    side_ct_ok = np.array([s in ("CT", "ANY") for s in cat_v3["sides"]], dtype=bool)
    side_tr_ok = np.array([s in ("TR", "ANY") for s in cat_v3["sides"]], dtype=bool)
    allow_ct = np.array([cid in CT_ALLOWLIST for cid in cat_ids], dtype=bool)
    allow_tr = np.array([cid in TR_ALLOWLIST for cid in cat_ids], dtype=bool)
    role_compat = _build_role_compat_matrix(spots_meta)
    usage_arr = [str(sp.get("usage", "")) for sp in spots_meta]
    bsite_arr = [str(sp.get("associated_bombsite", "")) for sp in spots_meta]
    sec_str_arr = [str(sp.get("sector", "")) for sp in spots_meta]

    # Pre-calcula compatibilidade [53 x 53] para cluster e complementaridade
    same_cluster = np.zeros((53, 53), dtype=bool)
    complementary = np.zeros((53, 53), dtype=bool)
    for a in range(53):
        for b in range(53):
            same_macro = macro_idx[a] == macro_idx[b]
            same_sec_str = sec_str_arr[a] == sec_str_arr[b]
            same_use = usage_arr[a] == usage_arr[b]
            same_bs = bsite_arr[a] == bsite_arr[b]
            same_cluster[a, b] = same_sec_str and same_use and same_bs
            complementary[a, b] = same_macro and (bsite_arr[a] == bsite_arr[b]) and (usage_arr[a] != usage_arr[b])

    TAX_KEYS = [
        "EXACT_SPOT_MATCH",
        "SAME_TACTICAL_CLUSTER",
        "SAME_SECTOR_COMPATIBLE",
        "TACTICALLY_ACCEPTABLE_ALTERNATIVE",
        "COMPLEMENTARY_SPOT",
        "ROLE_INCOMPATIBLE",
        "WRONG_SECTOR",
        "WRONG_SIDE",
        "UNREACHABLE",
        "ROUTE_UNCERTIFIED",
        "SPOT_OCCUPIED",
        "FORMATION_VIOLATION",
        "UNKNOWN_TACTICAL_EQUIVALENCE",
    ]
    tax_counts = {k: 0 for k in TAX_KEYS}

    def _classify_pair(i_row: int, pred_id: int, true_id: int) -> str:
        if pred_id < 0:
            return "UNREACHABLE"
        if pred_id == true_id:
            return "EXACT_SPOT_MATCH"
        tm_i = int(team_va[i_row])
        rl_i = int(role_va[i_row])
        side_ok = bool(side_ct_ok[pred_id]) if tm_i == 0 else (bool(side_tr_ok[pred_id]) if tm_i == 1 else True)
        if not side_ok:
            return "WRONG_SIDE"
        route_ok = bool(allow_ct[pred_id]) if tm_i == 0 else (bool(allow_tr[pred_id]) if tm_i == 1 else True)
        if macro_idx[pred_id] != macro_idx[true_id]:
            return "WRONG_SECTOR"
        if tm_occ[i_row, pred_id]:
            return "SPOT_OCCUPIED"
        if not role_compat[rl_i, pred_id]:
            return "ROLE_INCOMPATIBLE"
        if not route_ok:
            return "ROUTE_UNCERTIFIED"
        if same_cluster[pred_id, true_id]:
            return "SAME_TACTICAL_CLUSTER"
        if complementary[pred_id, true_id]:
            return "COMPLEMENTARY_SPOT"
        return "SAME_SECTOR_COMPATIBLE"

    # Avalia em todas as linhas spot-supervisionadas de validation
    tact_acc_top1 = 0
    tact_acc_top3 = 0
    tact_acc_top5 = 0
    same_sec_top1 = 0
    same_sec_top3 = 0
    ranks_list = np.empty(sup_idx.shape[0], dtype=np.int64)
    target_probs = np.empty(sup_idx.shape[0], dtype=np.float64)
    margins_list = np.empty(sup_idx.shape[0], dtype=np.float64)

    ACCEPTABLE_SET = {"EXACT_SPOT_MATCH", "SAME_TACTICAL_CLUSTER", "SAME_SECTOR_COMPATIBLE", "TACTICALLY_ACCEPTABLE_ALTERNATIVE", "COMPLEMENTARY_SPOT"}

    order_all = np.argsort(-dec_scores_finite[sup_idx], axis=1)
    probs_dec = M.softmax(np.where(cand_all[sup_idx], raw_spot_l[sup_idx], -1e9).astype(np.float64))

    for k, r_i in enumerate(sup_idx):
        yt_i = int(y_spot[r_i])
        yp_i = int(pred_dec[r_i])
        cat_lbl = _classify_pair(r_i, yp_i, yt_i)
        tax_counts[cat_lbl] += 1

        ord_row = order_all[k]
        pos = int(np.where(ord_row == yt_i)[0][0])
        ranks_list[k] = pos
        target_probs[k] = float(probs_dec[k, yt_i])
        s_row = dec_scores_finite[r_i, ord_row[:2]]
        margins_list[k] = float(s_row[0] - s_row[1]) if s_row.size > 1 else 0.0

        c_top5 = [_classify_pair(r_i, int(pid), yt_i) for pid in ord_row[:5]]
        s_top3 = [macro_idx[int(pid)] == macro_idx[yt_i] for pid in ord_row[:3]]
        if cat_lbl in ACCEPTABLE_SET:
            tact_acc_top1 += 1
        if any(c in ACCEPTABLE_SET for c in c_top5[:3]):
            tact_acc_top3 += 1
        if any(c in ACCEPTABLE_SET for c in c_top5[:5]):
            tact_acc_top5 += 1
        if yp_i >= 0 and macro_idx[yp_i] == macro_idx[yt_i]:
            same_sec_top1 += 1
        if any(s_top3):
            same_sec_top3 += 1

    # Popula TACTICALLY_ACCEPTABLE_ALTERNATIVE agregado para clareza sem alterar contagem exclusiva
    n_sup = int(sup_idx.shape[0])
    tax_doc = {
        "marco": MARCO_2B115,
        "n_spot_supervised_validation": n_sup,
        "formation_compliance": "NOT_EVALUATED",
        "formation_compliance_reason": "formacao 2-1-2 real nao observavel no dataset offline",
        "counts": tax_counts,
        "shares": {k: float(v / max(1, n_sup)) for k, v in tax_counts.items()},
        "exact_plus_cluster_plus_compatible_share": float(sum(tax_counts[k] for k in ACCEPTABLE_SET) / max(1, n_sup)),
        "grave_errors_wrong_side_plus_unreachable": int(tax_counts["WRONG_SIDE"] + tax_counts["UNREACHABLE"]),
    }
    C.json_dump(OUT_15 / "spot_error_taxonomy.json", tax_doc)

    # --- FASE 6: RANKING E SIMULACAO DE FILTROS OFFLINE ---
    topk_doc = {
        "marco": MARCO_2B115,
        "n_samples": n_sup,
        "target_in_top1": float(np.mean(ranks_list == 0)),
        "target_in_top2": float(np.mean(ranks_list < 2)),
        "target_in_top3": float(np.mean(ranks_list < 3)),
        "target_in_top5": float(np.mean(ranks_list < 5)),
        "target_outside_top5": float(np.mean(ranks_list >= 5)),
        "same_sector_top1": float(same_sec_top1 / max(1, n_sup)),
        "same_sector_top3": float(same_sec_top3 / max(1, n_sup)),
        "tactically_acceptable_top1": float(tact_acc_top1 / max(1, n_sup)),
        "tactically_acceptable_top3": float(tact_acc_top3 / max(1, n_sup)),
        "tactically_acceptable_top5": float(tact_acc_top5 / max(1, n_sup)),
        "mean_target_rank": float(np.mean(ranks_list) + 1.0),
        "median_target_rank": float(np.median(ranks_list) + 1.0),
        "mean_target_probability": float(np.mean(target_probs)),
        "mean_top1_top2_joint_margin": float(np.mean(margins_list)),
        "mean_joint_decoder_spot_prob_sacrifice": float(np.mean(dec["spot_prob_sacrifice"][sup_idx])),
    }
    C.json_dump(OUT_15 / "spot_topk_tactical_analysis.json", topk_doc)

    # Simulacao offline de filtros (raw vs masked vs decoded vs authoritative_filtered)
    raw_top1_preds = np.argmax(raw_spot_l[sup_idx], axis=1)
    masked_top1_preds = np.argmax(masked_logits[sup_idx], axis=1)
    # Filtro composto offline sobre top-5 do decoder: exclui ocupados, roles incompativeis e rotas nao certificadas se restar candidato
    filtered_preds = np.empty(n_sup, dtype=np.int64)
    filtered_tact_ok = 0
    for k, r_i in enumerate(sup_idx):
        tm_i = int(team_va[r_i])
        rl_i = int(role_va[r_i])
        ord_row = order_all[k]
        chosen = int(ord_row[0])
        for pid in ord_row[:5]:
            p = int(pid)
            route_ok = bool(allow_ct[p]) if tm_i == 0 else (bool(allow_tr[p]) if tm_i == 1 else True)
            if cand_all[r_i, p] and (not tm_occ[r_i, p]) and role_compat[rl_i, p] and route_ok:
                chosen = p
                break
        filtered_preds[k] = chosen
        if _classify_pair(r_i, chosen, int(y_spot[r_i])) in ACCEPTABLE_SET:
            filtered_tact_ok += 1

    canary_scope_mask = spot_sup & can_mask[y_spot] & np.isin(c_lbl_va, [0, 1, 2, 3])
    m_scope = _subset_spot_metrics("authoritative_scope_canary22_and_causal4", canary_scope_mask, y_spot, pred_dec, dec_scores_finite, cat_ids)
    scope_doc = {
        "marco": MARCO_2B115,
        "raw_model_top1": float(np.mean(raw_top1_preds == y_spot[sup_idx])),
        "masked_top1": float(np.mean(masked_top1_preds == y_spot[sup_idx])),
        "decoded_top1": topk_doc["target_in_top1"],
        "decoded_tactically_acceptable_top1": topk_doc["tactically_acceptable_top1"],
        "offline_filtered_top1": float(np.mean(filtered_preds == y_spot[sup_idx])),
        "offline_filtered_tactically_acceptable": float(filtered_tact_ok / max(1, n_sup)),
        "authoritative_scope_metrics": {k: v for k, v in m_scope.items() if k != "per_class"},
    }
    C.json_dump(OUT_15 / "spot_authoritative_scope_metrics.json", scope_doc)

    # --- FASE 7: DECISAO DA HEAD SPOT ---
    dec_opp = (scope_doc["offline_filtered_tactically_acceptable"] > scope_doc["decoded_tactically_acceptable_top1"]) or (topk_doc["tactically_acceptable_top3"] > topk_doc["tactically_acceptable_top1"])
    if tax_doc["grave_errors_wrong_side_plus_unreachable"] == 0 and topk_doc["tactically_acceptable_top3"] >= 0.45 and topk_doc["target_in_top5"] >= 0.45:
        spot_decision = "POSITIONING_SPOT_RANKING_TACTICALLY_USEFUL"
        ready_for_shadow = True
    elif topk_doc["target_in_top3"] >= 0.30 and (tax_counts["SAME_TACTICAL_CLUSTER"] + tax_counts["SAME_SECTOR_COMPATIBLE"]) > tax_counts["WRONG_SECTOR"]:
        spot_decision = "POSITIONING_SPOT_TARGET_TOO_FINE_GRAINED"
        ready_for_shadow = True
    elif topk_doc["target_in_top5"] >= 0.35:
        spot_decision = "POSITIONING_SPOT_FEATURE_CONTEXT_LIMITED"
        ready_for_shadow = True
    else:
        spot_decision = "POSITIONING_SPOT_HEAD_NOT_READY_FOR_AUTHORITY"
        ready_for_shadow = False

    opp_doc = {
        "marco": MARCO_2B115,
        "decoder_opportunity": "DECODER_OPPORTUNITY" if dec_opp else "NONE",
        "note": "Simulacao offline sobre top-5 nao altera checkpoint nem representa ganho intrinseco do modelo.",
        "phase7_decision": spot_decision,
        "ready_for_cs2_shadow": ready_for_shadow,
        "elapsed_seconds": round(time.time() - t0, 2),
    }
    C.json_dump(OUT_15 / "spot_decoder_opportunity.json", opp_doc)

    ledger.append(
        phase=MARCO_2B115,
        step="FASES_4_TO_7_SPOT_TACTICAL_AUDIT",
        inputs={"checkpoint": sel["checkpoint"]},
        command="audit_spot_tactical_2b1015.py",
        gates={"ready_for_cs2_shadow": ready_for_shadow, "grave_errors": tax_doc["grave_errors_wrong_side_plus_unreachable"]},
        decision=spot_decision,
        outputs={
            "top1": topk_doc["target_in_top1"],
            "top3": topk_doc["target_in_top3"],
            "top5": topk_doc["target_in_top5"],
            "tact_acc_top1": topk_doc["tactically_acceptable_top1"],
            "tact_acc_top3": topk_doc["tactically_acceptable_top3"],
        },
        next_action="FASE_8_CSHARP_V3_ADAPTER" if ready_for_shadow else "STOP",
    )
    st.set(phase=MARCO_2B115, status=spot_decision, current_step="FASE_7_DONE", next_step_authorized=ready_for_shadow)
    st.save()
    print(
        f"[spot_audit] decision={spot_decision} top1={topk_doc['target_in_top1']:.4f} "
        f"top3={topk_doc['target_in_top3']:.4f} top5={topk_doc['target_in_top5']:.4f} "
        f"tact1={topk_doc['tactically_acceptable_top1']:.4f} tact3={topk_doc['tactically_acceptable_top3']:.4f} "
        f"canary_top1={m_D['top1']:.4f} canary_mrr={m_D['mrr']:.4f}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
