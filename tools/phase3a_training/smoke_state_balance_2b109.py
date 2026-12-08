"""
MARCO 2B.10.9 - Passos 3 a 7: Smoke train congelado (S0-S3), gates e selecao da state loss.

Variantes:
  S0: effective-number atual (reproduz colapso TRANSIT)
  S1: inverse square root frequency (sem clamp inferior, max <= 8.0)
  S2: equalizacao limitada de massa efetiva (max share < 50%, ratio <= 8, max <= 8.0)
  S3: focal loss moderada (gamma=2.0) + alpha inverse-sqrt (max <= 8.0)

Seleciona exclusivamente em validation. Nunca acessa o split test.
"""

from __future__ import annotations

import json
import math
import sys
import time
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
import v3_state_balance_common_2b109 as S  # noqa: E402
from train_v3_2b108 import build_model, lr_lambda_factory, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

SMOKE_SEED = 42028
SMOKE_EPOCHS = 2
SMOKE_TRAIN_ROWS = 32_000  # 500 batches de 64
BATCH_SIZE = 64


# ---------------------------------------------------------------- pesos S0..S3


def build_state_loss_configs() -> Dict[str, Dict[str, Any]]:
    old_cw = C.json_load(S.RETRAIN_DIR / "class_weights.json")
    st_support = old_cw["state"]["support_train"]
    sup_vec = np.array([int(st_support[n]) for n in C.STATE_NAMES], dtype=np.float64)
    active = sup_vec > 0

    # S0: controle atual
    w_s0 = np.array(old_cw["state"]["weights_vector"], dtype=np.float64)

    # S1: inverse sqrt frequency, normalizado sobre classes ativas, max <= 8.0, SAVE = 0
    raw_s1 = np.zeros_like(sup_vec)
    raw_s1[active] = 1.0 / np.sqrt(sup_vec[active])
    w_s1 = np.zeros_like(sup_vec)
    w_s1[active] = np.clip(raw_s1[active] / np.mean(raw_s1[active]), 0.0, 8.0)

    # S2: equalizacao limitada de massa efetiva: w[c] = min(8.0, (min_sup / sup[c]) ** 0.75 * 8.0)
    min_sup = float(np.min(sup_vec[active]))
    w_s2 = np.zeros_like(sup_vec)
    w_s2[active] = np.clip(((min_sup / sup_vec[active]) ** 0.75) * 8.0, 1e-6, 8.0)

    # S3: focal gamma=2.0 + alpha inverse-sqrt (mesmo vetor S1)
    w_s3 = w_s1.copy()

    def describe(name: str, strategy: str, vec: np.ndarray, gamma: float = 0.0) -> Dict[str, Any]:
        mass = vec * sup_vec
        tot_mass = float(mass.sum())
        share = {C.STATE_NAMES[i]: (float(mass[i] / tot_mass) if tot_mass > 0 else 0.0) for i in range(7)}
        return {
            "variant": name,
            "strategy": strategy,
            "focal_gamma": gamma,
            "weights": {C.STATE_NAMES[i]: float(vec[i]) for i in range(7)},
            "weights_vector": [float(x) for x in vec],
            "effective_mass": {C.STATE_NAMES[i]: float(mass[i]) for i in range(7)},
            "effective_mass_share": share,
            "transit_to_clearance_ratio": float(mass[0] / mass[1]) if mass[1] > 0 else None,
            "transit_to_hold_ratio": float(mass[0] / mass[3]) if mass[3] > 0 else None,
            "max_active_mass_share": max(share[C.STATE_NAMES[i]] for i in range(7) if active[i]),
            "save_weight": float(vec[C.STATE_MAP["SAVE"]]),
        }

    return {
        "S0": describe("S0", "current_effective_number_clamped", w_s0, 0.0),
        "S1": describe("S1", "inverse_sqrt_frequency", w_s1, 0.0),
        "S2": describe("S2", "effective_mass_limited_p075", w_s2, 0.0),
        "S3": describe("S3", "focal_gamma2_inverse_sqrt", w_s3, 2.0),
    }


# ---------------------------------------------------------------- loss parametrizada apenas na head state


class SmokeV3Loss(nn.Module):
    """Identica a PositioningV3Loss nas 5 outras heads; parametrizada apenas em state."""

    def __init__(
        self,
        state_weights: torch.Tensor,
        spot_class_weights: torch.Tensor,
        supervised_spot_mask: torch.Tensor,
        focal_gamma: float = 0.0,
    ):
        super().__init__()
        self.w_state = C.HEAD_LOSS_WEIGHTS["state"]
        self.w_transition_occurs = C.HEAD_LOSS_WEIGHTS["transition_occurs"]
        self.w_next_sector = C.HEAD_LOSS_WEIGHTS["next_sector"]
        self.w_spot = C.HEAD_LOSS_WEIGHTS["spot"]
        self.w_transition = C.HEAD_LOSS_WEIGHTS["transition"]
        self.w_trigger = C.HEAD_LOSS_WEIGHTS["trigger"]
        self.focal_gamma = float(focal_gamma)

        self.register_buffer("state_weights", state_weights.clone().detach().float())
        self.register_buffer("spot_class_weights", spot_class_weights.clone().detach().float())
        self.register_buffer("supervised_spot_mask", supervised_spot_mask.clone().detach().float())

        self.loss_trans_occurs_fn = nn.CrossEntropyLoss()
        self.loss_next_sector_fn = nn.CrossEntropyLoss(reduction="none")
        self.loss_spot_fn = nn.CrossEntropyLoss(weight=spot_class_weights, reduction="none")
        self.loss_trans_fn = nn.CrossEntropyLoss()
        self.loss_trig_fn = nn.CrossEntropyLoss()

    def forward(
        self,
        outputs: Dict[str, torch.Tensor],
        targets: Dict[str, torch.Tensor],
        candidate_mask: torch.Tensor,
    ) -> Dict[str, Any]:
        device = outputs["logits_state"].device
        batch_size = outputs["logits_state"].shape[0]
        y_st = targets["positioning_state"]
        logits_st = outputs["logits_state"]

        # 1. State loss (unica variavel entre S0..S3)
        log_probs = F.log_softmax(logits_st, dim=-1)
        ce_per_sample = F.nll_loss(log_probs, y_st, reduction="none")
        alpha = self.state_weights[y_st]
        if self.focal_gamma > 0.0:
            probs = torch.exp(log_probs)
            pt = probs.gather(1, y_st.unsqueeze(1)).squeeze(1).clamp(min=1e-8, max=1.0)
            focal_mod = (1.0 - pt) ** self.focal_gamma
            per_sample_st = alpha * focal_mod * ce_per_sample
            l_state = per_sample_st.mean()
            ce_comp = float(ce_per_sample.detach().mean().item())
            mod_mean = float(focal_mod.detach().mean().item())
        else:
            # Equivalente exato a CrossEntropyLoss(weight=self.state_weights)
            per_sample_st = alpha * ce_per_sample
            denom = alpha.sum().clamp(min=1e-12)
            l_state = per_sample_st.sum() / denom
            ce_comp = float(ce_per_sample.detach().mean().item())
            mod_mean = 1.0

        # 2..6 Demais heads 100% identicas ao V3 original
        l_trans_occurs = self.loss_trans_occurs_fn(
            outputs["logits_transition_occurs"], targets["sector_transition_occurs"]
        )
        unreduced_ns = self.loss_next_sector_fn(outputs["logits_next_sector"], targets["next_sector"])
        ns_mask = (targets["sector_transition_occurs"] == 1) & (targets["next_sector_loss_mask"] > 0.5)
        ns_valid = int(torch.sum(ns_mask).item())
        l_next_sector = (
            torch.sum(unreduced_ns * ns_mask.float()) / float(ns_valid)
            if ns_valid > 0
            else torch.zeros((), device=device, requires_grad=True)
        )

        spot_targets = targets["candidate_spot_idx"]
        unreduced_spot = self.loss_spot_fn(outputs["raw_logits_spot"], spot_targets)
        target_supervised = self.supervised_spot_mask[spot_targets] > 0.5
        spot_active = (
            (targets["spot_loss_mask"].float() > 0.5)
            & (targets["positioning_state"] != 0)
            & target_supervised
            & candidate_mask[torch.arange(batch_size, device=device), spot_targets].bool()
        )
        spot_valid = int(torch.sum(spot_active).item())
        l_spot = (
            torch.sum(unreduced_spot * spot_active.float()) / float(spot_valid)
            if spot_valid > 0
            else torch.zeros((), device=device, requires_grad=True)
        )

        l_trans = self.loss_trans_fn(outputs["logits_transition"], targets["transition"])
        l_trig = self.loss_trig_fn(outputs["logits_trigger"], targets["exit_trigger"])

        l_total = (
            self.w_state * l_state
            + self.w_transition_occurs * l_trans_occurs
            + self.w_next_sector * l_next_sector
            + self.w_spot * l_spot
            + self.w_transition * l_trans
            + self.w_trigger * l_trig
        )
        return {
            "loss_total": l_total,
            "loss_state": l_state,
            "loss_spot": l_spot,
            "loss_next_sector": l_next_sector,
            "per_sample_state": per_sample_st.detach(),
            "alpha_per_sample": alpha.detach(),
            "ce_component": ce_comp,
            "focal_modulation": mod_mean,
        }


# ---------------------------------------------------------------- dataset smoke congelado


def build_or_load_smoke_indices(data_train: SplitData, data_val: SplitData) -> Tuple[np.ndarray, Dict[str, Any]]:
    rng = np.random.default_rng(SMOKE_SEED)
    st = data_train.L["state"]

    # Inclui todos os exemplos reais de OBJECTIVE e RETAKE + amostragem controlada das demais
    # para garantir suporte de treino suficiente para CLEARANCE/STAGING/HOLD no smoke,
    # preservando exemplos reais e mesma populacao/ordem para todas as variantes.
    chosen: List[np.ndarray] = []
    quotas = {
        "OBJECTIVE": None,  # todos (252)
        "RETAKE": None,     # todos (348)
        "STAGING": 2000,
        "CLEARANCE": 3000,
        "HOLD": 4400,
        "TRANSIT": 22000,
    }
    counts_by_class: Dict[str, int] = {}
    for cname, q in quotas.items():
        idx = np.where(st == C.STATE_MAP[cname])[0]
        if q is not None and idx.size > q:
            idx = rng.choice(idx, size=q, replace=False)
        idx = np.sort(idx)
        chosen.append(idx)
        counts_by_class[cname] = int(idx.size)

    smoke_idx = np.concatenate(chosen)
    # Embaralhamento deterministico unico congelado
    smoke_idx = smoke_idx[rng.permutation(smoke_idx.shape[0])].astype(np.int64)
    assert smoke_idx.shape[0] == SMOKE_TRAIN_ROWS

    # Ordem por epoca congelada
    epoch_orders = []
    for ep in range(SMOKE_EPOCHS):
        ep_rng = np.random.default_rng(SMOKE_SEED * 100 + ep)
        epoch_orders.append(smoke_idx[ep_rng.permutation(smoke_idx.shape[0])])

    idx_path = S.SB_DIR / "smoke_train_indices.npy"
    idx_sha = C.npy_dump(idx_path, smoke_idx)

    manifest = {
        "artifact": "smoke_dataset_manifest",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "seed": SMOKE_SEED,
        "train_smoke": {
            "rows": int(smoke_idx.shape[0]),
            "batches_per_epoch": int(math.ceil(smoke_idx.shape[0] / BATCH_SIZE)),
            "batch_size": BATCH_SIZE,
            "state_distribution": counts_by_class,
            "spot_supervised_rows": int((data_train.L["spot_mask"][smoke_idx] > 0.5).sum()),
            "next_sector_supervised_rows": int((data_train.L["next_sector_mask"][smoke_idx] > 0.5).sum()),
            "indices_file": {"path": C.rel(idx_path), "sha256": idx_sha},
        },
        "validation_smoke": {
            "split": "validation",
            "full_natural_validation": True,
            "rows": int(data_val.n),
            "spot_supervised_rows": int((data_val.L["spot_mask"] > 0.5).sum()),
            "next_sector_supervised_rows": int((data_val.L["next_sector_mask"] > 0.5).sum()),
            "oversampling": False,
        },
        "test_used": False,
        "test_access_count": 0,
    }
    m_sha = C.json_dump(S.SB_DIR / "smoke_dataset_manifest.json", manifest)
    manifest["sha256"] = m_sha
    return epoch_orders, manifest


# ---------------------------------------------------------------- execucao por variante


def run_variant(
    vname: str,
    cfg: Dict[str, Any],
    data_train: SplitData,
    data_val: SplitData,
    epoch_orders: List[np.ndarray],
    mb,
    eval_ctx: Dict[str, Any],
) -> Dict[str, Any]:
    vdir = S.SB_DIR / S.STATE_SMOKE_DIR_NAMES[vname]
    vdir.mkdir(parents=True, exist_ok=True)

    old_cw = C.json_load(S.RETRAIN_DIR / "class_weights.json")
    spot_w = torch.tensor(old_cw["spot"]["weights_vector"], dtype=torch.float32)
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    st_w = torch.tensor(cfg["weights_vector"], dtype=torch.float32)

    model = build_model(SMOKE_SEED)
    loss_fn = SmokeV3Loss(st_w, spot_w, sup_mask, focal_gamma=cfg["focal_gamma"])
    opt = torch.optim.AdamW(
        model.parameters(),
        lr=C.TRAINING_CONFIG["learning_rate"],
        weight_decay=C.TRAINING_CONFIG["weight_decay"],
    )
    steps_per_ep = math.ceil(SMOKE_TRAIN_ROWS / BATCH_SIZE)
    sched = torch.optim.lr_scheduler.LambdaLR(
        opt, lr_lambda_factory(steps_per_ep * SMOKE_EPOCHS, C.TRAINING_CONFIG["warmup_ratio"])
    )

    epochs_out: List[Dict[str, Any]] = []
    for ep in range(SMOKE_EPOCHS):
        model.train()
        order = epoch_orders[ep]
        t0 = time.time()
        nonfinite = 0
        st_loss_sum = 0.0
        ce_sum = 0.0
        fmod_sum = 0.0
        batches = 0
        class_loss_sum = np.zeros(7, dtype=np.float64)
        class_loss_cnt = np.zeros(7, dtype=np.int64)
        class_eff_mass = np.zeros(7, dtype=np.float64)

        for s in range(0, order.shape[0], BATCH_SIZE):
            idx = order[s : s + BATCH_SIZE]
            inp = data_train.inputs(idx)
            team = data_train.L["team"][idx].astype(np.int64)
            cand = torch.from_numpy(mb.build(team))
            out = model(
                inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
                cand, inp["team_idx"], inp["role_idx"], inp["stage_idx"],
            )
            tg = data_train.targets(idx)
            losses = loss_fn(out, tg, cand)
            if not torch.isfinite(losses["loss_total"]):
                nonfinite += 1
                opt.zero_grad(set_to_none=True)
                continue
            opt.zero_grad(set_to_none=True)
            losses["loss_total"].backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), C.TRAINING_CONFIG["gradient_clip_norm"])
            opt.step()
            sched.step()

            st_loss_sum += float(losses["loss_state"].detach().item())
            ce_sum += losses["ce_component"]
            fmod_sum += losses["focal_modulation"]
            batches += 1

            ps = losses["per_sample_state"].numpy()
            al = losses["alpha_per_sample"].numpy()
            yt = tg["positioning_state"].numpy()
            for c_i in range(7):
                m = yt == c_i
                if m.any():
                    class_loss_sum[c_i] += float(ps[m].sum())
                    class_loss_cnt[c_i] += int(m.sum())
                    class_eff_mass[c_i] += float(al[m].sum())

        train_sec = time.time() - t0
        preds_val = E.collect(model, data_val, mb, batch_size=256)
        vm = E.evaluate_predictions(
            preds_val, eval_ctx["cat"], eval_ctx["required_idx"], eval_ctx["canary_idx"], with_calibration=False
        )
        sb = vm["heads"]["state"]
        pred_counts = sb["predicted_counts"]
        tot_val = int(vm["n_rows"])
        transit_share = float(pred_counts["TRANSIT"] / tot_val)
        pred_classes = int(sb["effective_predicted_classes"]["distinct_predicted"])

        rec = {
            "epoch": ep + 1,
            "train_seconds": train_sec,
            "nonfinite_batches": nonfinite,
            "state_loss_mean": st_loss_sum / max(1, batches),
            "ce_component_mean": ce_sum / max(1, batches),
            "focal_modulation_mean": fmod_sum / max(1, batches),
            "state_loss_per_class": {
                C.STATE_NAMES[i]: (float(class_loss_sum[i] / class_loss_cnt[i]) if class_loss_cnt[i] > 0 else None)
                for i in range(7)
            },
            "effective_loss_mass_observed": {C.STATE_NAMES[i]: float(class_eff_mass[i]) for i in range(7)},
            "state_macro_f1": sb["macro_f1"]["value"],
            "state_micro_f1": sb["micro_f1"],
            "state_balanced_accuracy": sb["balanced_accuracy"],
            "state_per_class": sb["per_class"],
            "prediction_histogram": pred_counts,
            "predicted_classes_count": pred_classes,
            "transit_prediction_share": transit_share,
            "confusion_matrix": sb["confusion_matrix"],
            "sector_macro_f1": vm["heads"]["next_sector"]["macro_f1"]["value"],
            "spot_macro_f1": vm["heads"]["spot_decoded"]["macro_f1"]["value"],
            "spot_mrr": vm["spot_rank_decoded"].get("mrr"),
            "spot_top1": vm["spot_rank_decoded"].get("top1"),
            "raw_side_invalid": vm["structural"]["raw_side_invalid_rate"]["all_rows"],
            "masked_decoded_side_invalid": vm["structural"]["masked_decoded_side_invalid_rate"]["value"],
            "raw_sector_spot_mismatch": vm["structural"]["raw_independent_sector_spot_mismatch"]["all_rows"],
            "decoded_joint_mismatch": vm["structural"]["decoded_joint_sector_spot_mismatch"]["value"],
        }
        epochs_out.append(rec)
        print(
            f"[{vname}][ep {ep+1}] stateF1={rec['state_macro_f1']:.4f} "
            f"cls={pred_classes} transit={100*transit_share:.1f}% "
            f"CLR={rec['state_per_class']['CLEARANCE']['recall']:.3f} "
            f"STG={rec['state_per_class']['STAGING']['recall']:.3f} "
            f"HLD={rec['state_per_class']['HOLD']['recall']:.3f} "
            f"secF1={rec['sector_macro_f1']:.4f} mrr={rec['spot_mrr']:.4f} ({train_sec:.0f}s)"
        )

    art = {
        "artifact": f"smoke_variant_{vname}",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "config": cfg,
        "epochs": epochs_out,
    }
    sha = C.json_dump(vdir / "metrics.json", art)
    art["sha256"] = sha
    return art


def evaluate_gates(rec: Dict[str, Any], s0_best_mrr: float, s0_best_top1: float) -> Dict[str, bool]:
    pc = rec["state_per_class"]
    return {
        "predicted_classes_ge_3": rec["predicted_classes_count"] >= S.GATE_MIN_PREDICTED_CLASSES,
        "transit_share_lt_90pct": rec["transit_prediction_share"] < S.GATE_MAX_TRANSIT_SHARE,
        "state_macro_f1_gt_0_2106": rec["state_macro_f1"] > S.GATE_MIN_STATE_MACRO_F1,
        "clearance_recall_gt_0": (pc["CLEARANCE"]["recall"] or 0.0) > 0.0,
        "staging_recall_gt_0": (pc["STAGING"]["recall"] or 0.0) > 0.0,
        "hold_recall_gt_0": (pc["HOLD"]["recall"] or 0.0) > 0.0,
        "nan_inf_zero": rec["nonfinite_batches"] == 0,
        "masked_decoded_side_invalid_zero": rec["masked_decoded_side_invalid"]["numerator"] == 0,
        "decoded_joint_mismatch_zero": rec["decoded_joint_mismatch"]["numerator"] == 0,
        "sector_macro_f1_ge_0_1430": rec["sector_macro_f1"] >= S.GATE_MIN_SECTOR_MACRO_F1,
        "spot_mrr_no_material_regression": (rec["spot_mrr"] - s0_best_mrr) * 100.0 >= -S.SPOT_MATERIAL_REGRESSION_PP,
        "spot_top1_no_material_regression": (rec["spot_top1"] - s0_best_top1) * 100.0 >= -S.SPOT_MATERIAL_REGRESSION_PP,
    }


def main() -> int:
    C.set_threads(C.NUM_THREADS)
    data_train = SplitData("train")
    data_val = SplitData("validation")
    mb = mask_builder()
    eval_ctx = E.load_eval_context()

    epoch_orders, smoke_man = build_or_load_smoke_indices(data_train, data_val)
    configs = build_state_loss_configs()

    results: Dict[str, Any] = {}
    for vname in ("S0", "S1", "S2", "S3"):
        results[vname] = run_variant(vname, configs[vname], data_train, data_val, epoch_orders, mb, eval_ctx)

    # Referencia de spot de S0 (melhor epoca de S0)
    s0_mrr = max(e["spot_mrr"] for e in results["S0"]["epochs"])
    s0_top1 = max(e["spot_top1"] for e in results["S0"]["epochs"])

    summary: List[Dict[str, Any]] = []
    for vname in ("S0", "S1", "S2", "S3"):
        eps = results[vname]["epochs"]
        # Avalia gates por epoca e escolhe a melhor epoca elegivel (ou melhor state_macro_f1)
        ep_eval = []
        for e in eps:
            g = evaluate_gates(e, s0_mrr, s0_top1)
            pc = e["state_per_class"]
            min_rec = min(pc["CLEARANCE"]["recall"] or 0.0, pc["STAGING"]["recall"] or 0.0, pc["HOLD"]["recall"] or 0.0)
            ep_eval.append((e, g, all(g.values()), min_rec))
        eligible_eps = [x for x in ep_eval if x[2]]
        best_e, best_g, is_elig, min_rec = (
            max(eligible_eps, key=lambda x: x[0]["state_macro_f1"])
            if eligible_eps
            else max(ep_eval, key=lambda x: x[0]["state_macro_f1"])
        )
        summary.append(
            {
                "variant": vname,
                "strategy": configs[vname]["strategy"],
                "best_epoch": best_e["epoch"],
                "eligible": is_elig,
                "gates": best_g,
                "failed_gates": [k for k, v in best_g.items() if not v],
                "state_macro_f1": best_e["state_macro_f1"],
                "predicted_classes": best_e["predicted_classes_count"],
                "transit_share": best_e["transit_prediction_share"],
                "clearance_recall": best_e["state_per_class"]["CLEARANCE"]["recall"],
                "staging_recall": best_e["state_per_class"]["STAGING"]["recall"],
                "hold_recall": best_e["state_per_class"]["HOLD"]["recall"],
                "min_csh_recall": min_rec,
                "objective_recall": best_e["state_per_class"]["OBJECTIVE"]["recall"],
                "retake_recall": best_e["state_per_class"]["RETAKE"]["recall"],
                "save_status": best_e["state_per_class"]["SAVE"].get("status", "N/A"),
                "sector_macro_f1": best_e["sector_macro_f1"],
                "spot_mrr": best_e["spot_mrr"],
                "spot_top1": best_e["spot_top1"],
                "spot_mrr_delta_vs_s0_pp": (best_e["spot_mrr"] - s0_mrr) * 100.0,
                "spot_top1_delta_vs_s0_pp": (best_e["spot_top1"] - s0_top1) * 100.0,
                "metrics_sha256": results[vname]["sha256"],
            }
        )

    eligible = [r for r in summary if r["eligible"]]
    if not eligible:
        verdict = "POSITIONING_STATE_BALANCING_UNRESOLVED"
        selected = None
    else:
        # Ordem de decisao (§7): 1) gates, 2) state_macro_f1, 3) min_csh_recall,
        # 4) menor transit_share, 5) maior sector_macro_f1, 6) menor regressao de spot
        winner = max(
            eligible,
            key=lambda r: (
                r["state_macro_f1"],
                r["min_csh_recall"],
                -r["transit_share"],
                r["sector_macro_f1"],
                r["spot_mrr_delta_vs_s0_pp"],
            ),
        )
        verdict = "POSITIONING_STATE_LOSS_SELECTED"
        selected = winner["variant"]

    comp = {
        "artifact": "smoke_comparison",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "selection_split": "validation",
        "test_used_for_selection": False,
        "test_access_count": 0,
        "s0_reference": {"spot_mrr": s0_mrr, "spot_top1": s0_top1},
        "variants": summary,
        "selected_variant": selected,
        "verdict": verdict,
    }
    comp_sha = C.json_dump(S.SB_DIR / "smoke_comparison.json", comp)

    sel_doc = {
        "artifact": "selected_state_loss",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "selected": selected is not None,
        "variant": selected,
        "verdict": verdict,
        "config": configs[selected] if selected else None,
        "smoke_comparison_sha256": comp_sha,
        "selection_split": "validation",
        "test_used": False,
    }
    sel_sha = C.json_dump(S.SB_DIR / "selected_state_loss.json", sel_doc)

    st = S.sb_state()
    st.complete("smoke_selection", {"smoke_comparison.json": comp_sha, "selected_state_loss.json": sel_sha})
    if selected is None:
        st.fail_gate(verdict, summary)
        st.set(status="STOPPED_RED", verdict=verdict, stop_reason=verdict, next_step_authorized=False)
        st.save()
    S.sb_ledger().append(
        phase="SMOKE",
        step="smoke_s0_s3_and_selection",
        gates={"s0_reproduced_collapse": summary[0]["predicted_classes"] == 1, "winner_found": selected is not None},
        decision="PROCEED" if selected else "ABORT",
        outputs={"smoke_comparison": comp_sha, "selected_state_loss": sel_sha, "winner": selected},
        next_action="confirmation_training" if selected else "PARAR",
    )
    print(f"[smoke] verdict={verdict} winner={selected}")
    return 0 if selected else 1


if __name__ == "__main__":
    raise SystemExit(main())
