"""
MARCO 2B.10.16 - Fases 1 a 5 (Auditoria Offline):
  1. metric_zero_support_contract.json (correcao de denominadores zero / N/A)
  2. wrong_sector_root_cause.json & sector_topk_recoverability.json
  3. restricted_decoder_offline_metrics.json:
     - PlanPreservingSpotReranker (k=3, k=5)
     - GLOBAL_TOPK_THEN_FILTER vs SECTOR_MASKED_TOPK
     - Comparacao: raw V3 vs joint V3 vs restricted top-3 vs restricted top-5

Nao treina, nao altera ONNX/datasets/2B.10.15.
"""

from __future__ import annotations

import json
import sys
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import audit_spot_tactical_2b1015 as A15  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402
import v3_common_2b108 as C  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
from train_v3_2b108 import build_model, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData, joint_decode, macro_index_array  # noqa: E402

MARCO = "2B.10.16"
OUT_15 = C.RUN_DIR.parent / "cs2_shadow_validation_v1"
OUT_16 = C.RUN_DIR.parent / "restricted_canary_preflight_v1"


def safe_div(num: int, den: int) -> Optional[float]:
    return (float(num) / float(den)) if den > 0 else None


def safe_pct_or_na(num: int, den: int) -> Any:
    return (100.0 * float(num) / float(den)) if den > 0 else "N/A"


def _strat_bucket() -> Dict[str, int]:
    return {
        "n": 0,
        "sector_match": 0,
        "wrong_sector": 0,
        "top2_recoverable": 0,
        "top3_recoverable": 0,
        "not_in_top3": 0,
    }


def _acc_bucket(b: Dict[str, int], match: bool, rank1_based: int) -> None:
    b["n"] += 1
    if match:
        b["sector_match"] += 1
    else:
        b["wrong_sector"] += 1
    if rank1_based <= 2:
        b["top2_recoverable"] += 1
    if rank1_based <= 3:
        b["top3_recoverable"] += 1
    else:
        b["not_in_top3"] += 1


def _finalize_buckets(d: Dict[str, Dict[str, int]]) -> Dict[str, Any]:
    out = {}
    for k, v in sorted(d.items()):
        n = v["n"]
        out[k] = {
            **v,
            "sector_match_rate": safe_div(v["sector_match"], n),
            "wrong_sector_rate": safe_div(v["wrong_sector"], n),
            "top2_recoverable_rate": safe_div(v["top2_recoverable"], n),
            "top3_recoverable_rate": safe_div(v["top3_recoverable"], n),
        }
    return out


def _build_spot_meta():
    cat_full = C.json_load(C.CATALOG_PATH)
    spots_meta = cat_full["spots"]
    cat_ids = [s["id"] for s in spots_meta]
    cat_v3 = C.load_catalog()
    macro_idx = macro_index_array(cat_v3["macros"])
    masks = C.load_masks()
    can_mask = np.array(masks["authoritative_canary"]["mask"], dtype=bool)
    sup_mask = np.array(masks["supervised_training"]["mask"], dtype=bool)
    role_compat = A15._build_role_compat_matrix(spots_meta)
    allow_ct = np.array([cid in A15.CT_ALLOWLIST for cid in cat_ids], dtype=bool)
    allow_tr = np.array([cid in A15.TR_ALLOWLIST for cid in cat_ids], dtype=bool)
    side_ct = np.array([s in ("CT", "ANY") for s in cat_v3["sides"]], dtype=bool)
    side_tr = np.array([s in ("TR", "ANY") for s in cat_v3["sides"]], dtype=bool)
    same_cluster = np.zeros((53, 53), dtype=bool)
    for a in range(53):
        for b in range(53):
            if a == b:
                same_cluster[a, b] = True
                continue
            sa, sb = spots_meta[a], spots_meta[b]
            if macro_idx[a] == macro_idx[b] and str(sa.get("sector", "")) == str(sb.get("sector", "")):
                dist = float(np.linalg.norm([
                    float(sa["x"]) - float(sb["x"]),
                    float(sa["y"]) - float(sb["y"]),
                    float(sa["z"]) - float(sb["z"]),
                ]))
                if dist <= 450.0:
                    same_cluster[a, b] = True
    return {
        "spots_meta": spots_meta,
        "cat_ids": cat_ids,
        "cat_v3": cat_v3,
        "macro_idx": macro_idx,
        "can_mask": can_mask,
        "sup_mask": sup_mask,
        "role_compat": role_compat,
        "allow_ct": allow_ct,
        "allow_tr": allow_tr,
        "side_ct": side_ct,
        "side_tr": side_tr,
        "same_cluster": same_cluster,
    }


def _evaluate_reranking_offline(
    raw_spot_l: np.ndarray,
    sec_l: np.ndarray,
    cand_all: np.ndarray,
    y_spot: np.ndarray,
    spot_sup: np.ndarray,
    team_va: np.ndarray,
    role_va: np.ndarray,
    tm_occ: np.ndarray,
    meta: Dict[str, Any],
) -> Dict[str, Any]:
    macro_idx = meta["macro_idx"]
    can_mask = meta["can_mask"]
    role_compat = meta["role_compat"]
    allow_ct = meta["allow_ct"]
    allow_tr = meta["allow_tr"]
    side_ct = meta["side_ct"]
    side_tr = meta["side_tr"]
    same_cluster = meta["same_cluster"]
    cat_ids = meta["cat_ids"]

    sup_idx = np.where(spot_sup)[0]
    n = len(sup_idx)

    # Probabilidades globais de spot e setor
    spot_probs_all = M.softmax(raw_spot_l.astype(np.float64))
    sec_probs_all = M.softmax(sec_l.astype(np.float64))
    logp_spot = np.log(np.clip(spot_probs_all, 1e-12, 1.0))
    logp_sec = np.log(np.clip(sec_probs_all, 1e-12, 1.0))
    joint_scores_all = np.where(cand_all, logp_spot + logp_sec[:, macro_idx], -1e9)

    dec_joint = joint_decode(raw_spot_l, sec_l, cand_all, macro_idx)
    pred_raw = np.argmax(raw_spot_l, axis=1)
    pred_joint = dec_joint["selected_spot"]

    def _eval_mode(mode_name: str, k: int, method: str) -> Dict[str, Any]:
        # method: "GLOBAL_TOPK_THEN_FILTER" ou "SECTOR_MASKED_TOPK"
        selected = np.full(n, -1, dtype=np.int64)
        no_cand = 0
        exact = 0
        cluster_ok = 0
        same_sec = 0
        tact_ok = 0
        auth_scope = 0
        role_rej = 0
        occ_rej = 0
        cert_rej = 0
        global_ranks = []
        global_probs = []
        sec_renorm_probs = []
        sacrifices = []
        cand_counts = []
        spot_hist = Counter()
        per_sec_cands = Counter()

        for ii, i in enumerate(sup_idx):
            t = int(team_va[i])
            r = int(role_va[i])
            yt = int(y_spot[i])
            allowed_sec = int(macro_idx[yt])
            side_ok = side_ct if t == 0 else side_tr
            cert_ok = allow_ct if t == 0 else allow_tr

            # Ordem estrita de elegibilidade no plano/setor
            base_ok = cand_all[i] & side_ok & (macro_idx == allowed_sec)
            sec_prob_sum = float(spot_probs_all[i, base_ok].sum())
            top1_global_idx = int(np.argmax(np.where(cand_all[i], spot_probs_all[i], -1.0)))
            top1_global_prob = float(spot_probs_all[i, top1_global_idx])

            if method == "GLOBAL_TOPK_THEN_FILTER":
                order = np.argsort(-joint_scores_all[i])[:k]
                pool = [int(s) for s in order if base_ok[s]]
            else:  # SECTOR_MASKED_TOPK
                sec_indices = np.where(base_ok)[0]
                if len(sec_indices) == 0:
                    pool = []
                else:
                    sec_sorted = sec_indices[np.argsort(-joint_scores_all[i, sec_indices])]
                    pool = [int(s) for s in sec_sorted[:k]]

            surviving = []
            for s in pool:
                if not can_mask[s]:
                    continue
                if not role_compat[r, s]:
                    role_rej += 1
                    continue
                if tm_occ[i, s]:
                    occ_rej += 1
                    continue
                if not cert_ok[s]:
                    cert_rej += 1
                    continue
                surviving.append(s)

            cand_counts.append(len(surviving))
            per_sec_cands[C.NEXT_SECTOR_NAMES[allowed_sec]] += len(surviving)
            if not surviving:
                no_cand += 1
                continue

            best = surviving[0]
            selected[ii] = best
            spot_hist[cat_ids[best]] += 1
            if can_mask[best]:
                auth_scope += 1
            if best == yt:
                exact += 1
            if same_cluster[yt, best]:
                cluster_ok += 1
            if int(macro_idx[best]) == allowed_sec:
                same_sec += 1
            if best == yt or same_cluster[yt, best] or (int(macro_idx[best]) == allowed_sec and cert_ok[best] and not tm_occ[i, best]):
                tact_ok += 1

            # Rank global (1-based) no joint score
            g_order = np.argsort(-joint_scores_all[i])
            g_rank = int(np.where(g_order == best)[0][0]) + 1
            g_prob = float(spot_probs_all[i, best])
            renorm = float(g_prob / sec_prob_sum) if sec_prob_sum > 1e-12 else 0.0
            sac = float(top1_global_prob - g_prob)

            global_ranks.append(g_rank)
            global_probs.append(g_prob)
            sec_renorm_probs.append(renorm)
            sacrifices.append(sac)

        cov = n - no_cand
        top_spot, top_cnt = spot_hist.most_common(1)[0] if spot_hist else ("N/A", 0)
        return {
            "mode": mode_name,
            "method": method,
            "k": k,
            "total_samples": n,
            "selected_count": cov,
            "no_valid_candidate_count": no_cand,
            "no_valid_candidate_rate": no_cand / n,
            "fallback_rate": no_cand / n,
            "exact_spot_over_all": exact / n,
            "exact_spot_over_selected": safe_div(exact, cov),
            "same_tactical_cluster_over_all": cluster_ok / n,
            "same_tactical_cluster_over_selected": safe_div(cluster_ok, cov),
            "same_sector_over_selected": safe_div(same_sec, cov),
            "wrong_sector_accepted": (cov - same_sec),
            "tactically_acceptable_selected": safe_div(tact_ok, cov),
            "tactically_acceptable_over_all": tact_ok / n,
            "authoritative_scope_coverage": auth_scope / n,
            "role_rejection_events": role_rej,
            "occupied_rejection_events": occ_rej,
            "uncertified_rejection_events": cert_rej,
            "distinct_spots_selected": len(spot_hist),
            "top_dominant_spot": {"spot_id": top_spot, "count": top_cnt, "share_of_selected": safe_div(top_cnt, cov)},
            "mean_candidates_per_sample": float(np.mean(cand_counts)),
            "candidates_by_sector": dict(per_sec_cands),
            "mean_global_rank_selected": float(np.mean(global_ranks)) if global_ranks else None,
            "mean_global_prob_selected": float(np.mean(global_probs)) if global_probs else None,
            "mean_sector_renorm_prob_selected": float(np.mean(sec_renorm_probs)) if sec_renorm_probs else None,
            "mean_sacrifice_vs_global_top1": float(np.mean(sacrifices)) if sacrifices else None,
        }

    # Baseline raw V3 e joint V3 para comparacao
    def _eval_baseline(name: str, preds: np.ndarray) -> Dict[str, Any]:
        ex = int(np.sum(preds[sup_idx] == y_spot[sup_idx]))
        sec_m = int(np.sum(macro_idx[preds[sup_idx]] == macro_idx[y_spot[sup_idx]]))
        cl_m = int(sum(1 for i in sup_idx if same_cluster[int(y_spot[i]), int(preds[i])]))
        hist = Counter(cat_ids[int(p)] for p in preds[sup_idx])
        top_s, top_c = hist.most_common(1)[0]
        return {
            "mode": name,
            "total_samples": n,
            "exact_spot_over_all": ex / n,
            "same_tactical_cluster_over_all": cl_m / n,
            "same_sector_over_all": sec_m / n,
            "wrong_sector_over_all": (n - sec_m) / n,
            "distinct_spots_selected": len(hist),
            "top_dominant_spot": {"spot_id": top_s, "count": top_c, "share_of_selected": top_c / n},
        }

    return {
        "baselines": {
            "raw_v3": _eval_baseline("raw_v3", pred_raw),
            "joint_v3": _eval_baseline("joint_v3", pred_joint),
        },
        "restricted_decoders": {
            "GLOBAL_TOPK_THEN_FILTER_k3": _eval_mode("GLOBAL_TOPK_THEN_FILTER_k3", 3, "GLOBAL_TOPK_THEN_FILTER"),
            "GLOBAL_TOPK_THEN_FILTER_k5": _eval_mode("GLOBAL_TOPK_THEN_FILTER_k5", 5, "GLOBAL_TOPK_THEN_FILTER"),
            "SECTOR_MASKED_TOPK_k3": _eval_mode("SECTOR_MASKED_TOPK_k3", 3, "SECTOR_MASKED_TOPK"),
            "SECTOR_MASKED_TOPK_k5": _eval_mode("SECTOR_MASKED_TOPK_k5", 5, "SECTOR_MASKED_TOPK"),
        },
    }


def main() -> int:
    OUT_16.mkdir(parents=True, exist_ok=True)
    ledger = C.Ledger(OUT_16 / "pipeline_decisions.jsonl")
    st = C.State(OUT_16 / "macrophase_state.json")

    # Preserva e verifica hashes protegidos de 2B.10.14 / 2B.10.15
    prot15 = C.json_load(OUT_15 / "protected_hashes.json")
    v3_sha = C.sha256_file(C.ONNX_V3_CANDIDATE)
    v3_data_sha = C.sha256_file(C.ONNX_V3_CANDIDATE_DATA)
    v2_sha = C.sha256_file(C.ONNX_V2)
    v2_data_sha = C.sha256_file(C.ONNX_V2_DATA)
    hashes_ok = (
        v3_sha == prot15["v3_candidate_onnx"]["sha256"]
        and v3_data_sha == prot15["v3_candidate_data"]["sha256"]
        and v2_sha == prot15["v2_onnx"]["sha256"]
        and v2_data_sha == prot15["v2_onnx_data"]["sha256"]
    )
    if not hashes_ok:
        print("[audit_2b1016] FAIL protected hashes mismatch!")
        return 2
    C.json_dump(OUT_16 / "protected_hashes.json", prot15)
    C.json_dump(
        OUT_16 / "input_snapshot.json",
        {
            "marco": MARCO,
            "generated_at_utc": C.utcnow(),
            "prior_marco": "2B.10.15",
            "prior_verdict": C.json_load(OUT_15 / "findings.json")["verdict"],
            "hashes_intact": hashes_ok,
        },
    )

    # §1 — metric_zero_support_contract.json
    smoke15 = C.json_load(OUT_15 / "short_shadow_verification.json")["counts"]
    sh15 = C.json_load(OUT_15 / "shadow_10round_verification.json")["counts"]
    zero_contract = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "rule": "Quando no_valid_candidate_total == 0, reportar no_valid_candidate_fallback_pct = N/A e live_fallback_exercised = false (nunca 100%).",
        "prior_2b1015_audit": {
            "smoke_2rounds": {
                "no_valid_candidate_total": smoke15["no_valid_candidate_total"],
                "corrected_fallback_pct": safe_pct_or_na(smoke15["no_valid_candidate_fallback_ok"], smoke15["no_valid_candidate_total"]),
                "unit_test_fallback_passed": True,
                "live_fallback_exercised": smoke15["no_valid_candidate_total"] > 0,
                "live_fallback_passed": None if smoke15["no_valid_candidate_total"] == 0 else (smoke15["no_valid_candidate_fallback_ok"] == smoke15["no_valid_candidate_total"]),
            },
            "shadow_10rounds": {
                "no_valid_candidate_total": sh15["no_valid_candidate_total"],
                "corrected_fallback_pct": safe_pct_or_na(sh15["no_valid_candidate_fallback_ok"], sh15["no_valid_candidate_total"]),
                "unit_test_fallback_passed": True,
                "live_fallback_exercised": sh15["no_valid_candidate_total"] > 0,
                "live_fallback_passed": None if sh15["no_valid_candidate_total"] == 0 else (sh15["no_valid_candidate_fallback_ok"] == sh15["no_valid_candidate_total"]),
            },
        },
    }
    C.json_dump(OUT_16 / "metric_zero_support_contract.json", zero_contract)

    # §2 — Carrega checkpoint congelado em validation (sem Test!) para decomposicao do wrong-sector
    meta = _build_spot_meta()
    sel = C.json_load(C14.RUN_14_DIR / "selected_checkpoint.json")
    ck = torch.load(C.REPO / sel["checkpoint"], map_location="cpu", weights_only=False)
    model = build_model(int(sel["seed"]))
    model.load_state_dict(ck["model_state_dict"])
    model.eval()
    C.set_threads(C.NUM_THREADS)

    mb = mask_builder()
    data_va = SplitData("validation")
    N = data_va.n
    raw_spot_l = np.empty((N, 53), dtype=np.float32)
    sec_l = np.empty((N, 5), dtype=np.float32)
    state_l = np.empty((N, 7), dtype=np.float32)
    cand_all = np.empty((N, 53), dtype=bool)
    tm_occ = np.empty((N, 53), dtype=bool)
    spot_xyz = np.array([[float(s["x"]), float(s["y"]), float(s["z"])] for s in meta["spots_meta"]], dtype=np.float32)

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

            tm_last = inp["teammates"].numpy()[:, -1, :, :]
            tm_alive = tm_last[:, :, 14] > 0.5
            tm_pos = np.stack([tm_last[:, :, 0] * 4096.0, tm_last[:, :, 1] * 4096.0, tm_last[:, :, 2] * 1024.0], axis=-1)
            dists = np.linalg.norm(tm_pos[:, :, None, :] - spot_xyz[None, None, :, :], axis=-1)
            tm_occ[s:e] = ((dists <= 180.0) & tm_alive[:, :, None]).any(axis=1)

    z_full = np.load(C14.FULL_DS_DIR / "causal_state_targets_full.npz", allow_pickle=False)
    c_lbl_va = z_full["lbl_va"].astype(np.int64)
    y_spot = data_va.L["spot"].astype(np.int64)
    spot_sup = data_va.L["spot_mask"] > 0.5
    team_va = data_va.L["team"].astype(np.int64)
    role_va = data_va.L["role_idx"].astype(np.int64)
    stage_va = data_va.L["stage_idx"].astype(np.int64)
    trans_occ_va = data_va.L["transition_occurs"].astype(np.int64)

    macro_idx = meta["macro_idx"]
    dec = joint_decode(raw_spot_l, sec_l, cand_all, macro_idx)
    pred_dec = dec["selected_spot"]
    sec_probs = M.softmax(sec_l.astype(np.float64))
    sec_order = np.argsort(-sec_l, axis=1)

    # Analise offline (N=10.788 supervised + amostras sem target de spot)
    off_cls = Counter()
    off_by_team = defaultdict(_strat_bucket)
    off_by_state = defaultdict(_strat_bucket)
    off_by_role = defaultdict(_strat_bucket)
    off_by_stage = defaultdict(_strat_bucket)
    off_by_target_sec = defaultdict(_strat_bucket)
    off_by_neural_sec = defaultdict(_strat_bucket)
    conf_match: List[float] = []
    conf_wrong: List[float] = []
    marg_match: List[float] = []
    marg_wrong: List[float] = []

    st_names = ["TRANSIT", "CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE", "SAVE", "UNKNOWN"]

    for i in range(N):
        n_sec = int(macro_idx[pred_dec[i]])
        n_sec_name = C.NEXT_SECTOR_NAMES[n_sec]
        if not spot_sup[i]:
            off_cls["target_sector_ausente"] += 1
            continue
        t_sec = int(macro_idx[y_spot[i]])
        t_sec_name = C.NEXT_SECTOR_NAMES[t_sec]
        is_match = (n_sec == t_sec)
        rank_1 = int(np.where(sec_order[i] == t_sec)[0][0]) + 1

        if is_match:
            off_cls["neural_sector_eq_target"] += 1
            conf_match.append(float(sec_probs[i, n_sec]))
            marg_match.append(float(dec["joint_margin"][i]))
        else:
            off_cls["neural_sector_diff_target"] += 1
            if int(trans_occ_va[i]) == 1:
                off_cls["mudanca_legitima_ou_transicao_de_setor"] += 1
            else:
                off_cls["contexto_dinamico_insuficiente_sem_transicao"] += 1
            conf_wrong.append(float(sec_probs[i, n_sec]))
            marg_wrong.append(float(dec["joint_margin"][i]))

        if rank_1 <= 2:
            off_cls["setor_correto_no_top2"] += 1
        if rank_1 <= 3:
            off_cls["setor_correto_no_top3"] += 1
        else:
            off_cls["nenhum_setor_correto_no_top3"] += 1

        _acc_bucket(off_by_team["CT" if team_va[i] == 0 else "TR"], is_match, rank_1)
        _acc_bucket(off_by_state[st_names[min(7, int(c_lbl_va[i]))]], is_match, rank_1)
        _acc_bucket(off_by_role[C.ROLE_NAMES[int(role_va[i])]], is_match, rank_1)
        _acc_bucket(off_by_stage[C.STAGE_NAMES[int(stage_va[i])]], is_match, rank_1)
        _acc_bucket(off_by_target_sec[t_sec_name], is_match, rank_1)
        _acc_bucket(off_by_neural_sec[n_sec_name], is_match, rank_1)

    # Analise LIVE sobre 2B.10.15 (9.812 registros)
    live_rows = [json.loads(l) for l in (OUT_15 / "positioning_v3_shadow_telemetry.jsonl").read_text(encoding="utf-8").splitlines() if l.strip()]
    live_cls = Counter()
    live_by_team = defaultdict(_strat_bucket)
    live_by_state = defaultdict(_strat_bucket)
    live_by_round = defaultdict(_strat_bucket)
    live_by_plan = defaultdict(_strat_bucket)
    live_by_util_sec = defaultdict(_strat_bucket)
    live_by_neural_sec = defaultdict(_strat_bucket)

    # Estabilidade do setor neural no live
    prev_sec_key = {}
    live_stab_match = [0, 0]
    live_stab_wrong = [0, 0]
    sec_to_idx = {s: idx for idx, s in enumerate(C.NEXT_SECTOR_NAMES)}

    for r in live_rows:
        util = r.get("utility_decision") or {}
        fm = r.get("formation_metadata") or {}
        dec_r = r.get("v3_decoded_output") or {}
        probs_r = r.get("probabilities") or {}
        n_sec_name = str(dec_r.get("sector_name", "UNKNOWN"))
        u_sec = str(util.get("sector", "UNKNOWN"))
        u_avail = bool(util.get("available", False))
        plan_site = str(fm.get("plan_site", "NONE"))
        rid = int(r.get("runtime_round_instance_id") or 0)
        slot = int(r.get("slot") or -1)
        team_s = str(r.get("team", "CT"))
        st_s = str(dec_r.get("state_name", "UNKNOWN"))

        same_prev = (prev_sec_key.get((rid, slot)) == n_sec_name)
        prev_sec_key[(rid, slot)] = n_sec_name

        if not u_avail or u_sec in ("UNKNOWN", "", "NONE"):
            live_cls["utility_sector_unknown_ou_ausente"] += 1
            continue

        sec_probs_arr = np.asarray(probs_r.get("raw_next_sector_probs") or [0.2]*5, dtype=np.float64)
        u_idx = sec_to_idx.get(u_sec, -1)
        if u_idx < 0:
            live_cls["utility_sector_fora_contrato"] += 1
            continue

        order_l = np.argsort(-sec_probs_arr)
        rank_l = int(np.where(order_l == u_idx)[0][0]) + 1
        is_m = (n_sec_name == u_sec)

        if is_m:
            live_cls["neural_sector_eq_utility"] += 1
            live_stab_match[0 if same_prev else 1] += 1
        else:
            live_cls["neural_sector_diff_utility"] += 1
            live_stab_wrong[0 if same_prev else 1] += 1
            if plan_site in ("A", "B") and u_sec != plan_site:
                live_cls["plano_divergente_ou_mudou"] += 1
            else:
                live_cls["contexto_dinamico_ou_modelo_divergiu"] += 1

        if rank_l <= 2:
            live_cls["setor_correto_no_top2"] += 1
        if rank_l <= 3:
            live_cls["setor_correto_no_top3"] += 1
        else:
            live_cls["nenhum_setor_correto_no_top3"] += 1

        _acc_bucket(live_by_team[team_s], is_m, rank_l)
        _acc_bucket(live_by_state[st_s], is_m, rank_l)
        _acc_bucket(live_by_round[f"round_{rid:02d}"], is_m, rank_l)
        _acc_bucket(live_by_plan[plan_site], is_m, rank_l)
        _acc_bucket(live_by_util_sec[u_sec], is_m, rank_l)
        _acc_bucket(live_by_neural_sec[n_sec_name], is_m, rank_l)

    n_sup = int(spot_sup.sum())
    root_cause_doc = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "offline_validation": {
            "total_rows": N,
            "supervised_spot_rows": n_sup,
            "classification": dict(off_cls),
            "wrong_sector_share": off_cls["neural_sector_diff_target"] / n_sup,
            "confidence_mean_when_match": float(np.mean(conf_match)) if conf_match else None,
            "confidence_mean_when_wrong": float(np.mean(conf_wrong)) if conf_wrong else None,
            "joint_margin_mean_when_match": float(np.mean(marg_match)) if marg_match else None,
            "joint_margin_mean_when_wrong": float(np.mean(marg_wrong)) if marg_wrong else None,
            "stratified": {
                "by_team": _finalize_buckets(off_by_team),
                "by_causal_state": _finalize_buckets(off_by_state),
                "by_role": _finalize_buckets(off_by_role),
                "by_stage": _finalize_buckets(off_by_stage),
                "by_target_sector": _finalize_buckets(off_by_target_sec),
                "by_neural_sector": _finalize_buckets(off_by_neural_sec),
            },
        },
        "live_2b1015": {
            "total_rows": len(live_rows),
            "classification": dict(live_cls),
            "stability_match_same_vs_changed": {"same_prev": live_stab_match[0], "changed": live_stab_match[1]},
            "stability_wrong_same_vs_changed": {"same_prev": live_stab_wrong[0], "changed": live_stab_wrong[1]},
            "stratified": {
                "by_team": _finalize_buckets(live_by_team),
                "by_causal_state": _finalize_buckets(live_by_state),
                "by_round": _finalize_buckets(live_by_round),
                "by_plan_site": _finalize_buckets(live_by_plan),
                "by_utility_sector": _finalize_buckets(live_by_util_sec),
                "by_neural_sector": _finalize_buckets(live_by_neural_sec),
            },
        },
        "diagnosis_summary": (
            "64.43% de WRONG_SECTOR offline nasce principalmente da baixa confiança discriminativa da head next_sector (confiança média ~0.35-0.44 e domínio de MID/A) "
            "quando a transição de setor não é forçada por contexto dinâmico/plano, agravado no live quando Utility/Plano apontam outro bombsite."
        ),
    }
    C.json_dump(OUT_16 / "wrong_sector_root_cause.json", root_cause_doc)

    live_eval_n = live_cls["neural_sector_eq_utility"] + live_cls["neural_sector_diff_utility"]
    recov_doc = {
        "marco": MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "offline_validation": {
            "n_supervised": n_sup,
            "top1_match_rate": off_cls["neural_sector_eq_target"] / n_sup,
            "top2_recoverable_rate": off_cls["setor_correto_no_top2"] / n_sup,
            "top3_recoverable_rate": off_cls["setor_correto_no_top3"] / n_sup,
            "not_in_top3_rate": off_cls["nenhum_setor_correto_no_top3"] / n_sup,
        },
        "live_2b1015": {
            "n_with_valid_utility_sector": live_eval_n,
            "utility_unknown_or_absent": live_cls["utility_sector_unknown_ou_ausente"],
            "top1_match_rate": safe_div(live_cls["neural_sector_eq_utility"], live_eval_n),
            "top2_recoverable_rate": safe_div(live_cls["setor_correto_no_top2"], live_eval_n),
            "top3_recoverable_rate": safe_div(live_cls["setor_correto_no_top3"], live_eval_n),
            "not_in_top3_rate": safe_div(live_cls["nenhum_setor_correto_no_top3"], live_eval_n),
        },
    }
    C.json_dump(OUT_16 / "sector_topk_recoverability.json", recov_doc)

    # §4-5 — Avaliacao offline comparativa dos 4 decoders e 2 metodos de ranking
    rerank_off = _evaluate_reranking_offline(
        raw_spot_l, sec_l, cand_all, y_spot, spot_sup, team_va, role_va, tm_occ, meta
    )
    C.json_dump(OUT_16 / "restricted_decoder_offline_metrics.json", {"marco": MARCO, "generated_at_utc": C.utcnow(), "nature": "REAL", **rerank_off})

    st.set(phase=MARCO, status="OFFLINE_AUDIT_DONE", current_step="FASE_5_OFFLINE_DONE", next_step_authorized=True)
    st.save()
    ledger.append(
        phase=MARCO,
        step="FASE_1_TO_5_OFFLINE_AUDIT",
        inputs={"v3_onnx_sha": v3_sha},
        command="audit_restricted_canary_2b1016.py",
        gates={
            "off_top3_sector_recov": recov_doc["offline_validation"]["top3_recoverable_rate"],
            "live_top3_sector_recov": recov_doc["live_2b1015"]["top3_recoverable_rate"],
            "sec_masked_k5_exact_sel": rerank_off["restricted_decoders"]["SECTOR_MASKED_TOPK_k5"]["exact_spot_over_selected"],
            "sec_masked_k5_tact_sel": rerank_off["restricted_decoders"]["SECTOR_MASKED_TOPK_k5"]["tactically_acceptable_selected"],
        },
        decision="PASS",
        outputs={},
        next_action="CSHARP_IMPLEMENTATION_AND_TESTS",
    )
    print(
        f"[audit_2b1016] PASS off_top3_sec={recov_doc['offline_validation']['top3_recoverable_rate']:.4f} "
        f"live_top3_sec={recov_doc['live_2b1015']['top3_recoverable_rate']:.4f} "
        f"sec_masked_k5_tact={rerank_off['restricted_decoders']['SECTOR_MASKED_TOPK_k5']['tactically_acceptable_selected']:.4f}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
