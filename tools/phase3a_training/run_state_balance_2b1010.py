"""
MARCO 2B.10.10 - Execucao controlada das Fases 1 a 7:
  - hashes_before.json
  - Fase 1: effective_loss_mass_baseline.json / .csv (reconstrucao S0-S3 sem inventar dados)
  - Fase 2: balance_strategy_manifest.json (invariante unico fail-closed)
  - Fase 3: preflight_variants.json / .csv (B0-B4 sobre dados reais; B0-B3 PRECHECK_REJECTED -> nao treinam)
  - Fases 4-6: smoke 2 epocas apenas para variantes PRECHECK_APPROVED (B4)
  - Fase 7: confirmacao curta 5 epocas sobre as MESMAS 32000 linhas congeladas (se elegivel)
  - hashes_after.json + parada obrigatoria antes de 3 seeds / test / ONNX.
"""

from __future__ import annotations

import csv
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
import v3_state_balance_common_2b109 as S9  # noqa: E402
import v3_state_balance_2b1010 as S10  # noqa: E402
from train_v3_2b108 import build_model, lr_lambda_factory, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

SMOKE_SEED = 42028
SMOKE_EPOCHS = 2
CONFIRM_EPOCHS = 5
BATCH_SIZE = 64


# ---------------------------------------------------------------- hashes protegidos


def collect_hashes_snapshot() -> Dict[str, Any]:
    prot = S9.collect_protected_hashes()
    sb1_files = {}
    for name in (
        "state_label_semantic_audit.json",
        "smoke_dataset_manifest.json",
        "smoke_comparison.json",
        "selected_state_loss.json",
        "failed_training_attempt_manifest.json",
        "smoke_train_indices.npy",
    ):
        p = S9.SB_DIR / name
        if p.exists():
            sb1_files[name] = {"path": C.rel(p), "sha256": C.sha256_file(p)}

    seed_old = S9.RETRAIN_DIR / "seed_42028" / "best_checkpoint.pt"
    baseline_v2 = S9.RETRAIN_DIR / "baseline_comparison.json"
    return {
        "marco": S10.MARCO_2B110,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "v2_onnx": prot["v2_onnx"],
        "v2_onnx_data": prot["v2_onnx_data"],
        "baseline_v2": {
            "path": C.rel(baseline_v2),
            "sha256": C.sha256_file(baseline_v2) if baseline_v2.exists() else None,
        },
        "catalog": prot["catalog"],
        "dataset_shard_count": prot["dataset_shard_count"],
        "dataset_shards_sha256_root": [s["sha256"] for s in prot["dataset_shards"]],
        "sealed_seed_42028_best": {
            "path": C.rel(seed_old),
            "sha256": C.sha256_file(seed_old) if seed_old.exists() else None,
        },
        "state_balance_v1": sb1_files,
    }


# ---------------------------------------------------------------- Fase 1: reconstrucao S0-S3


def run_phase1_baseline_mass() -> Dict[str, Any]:
    smoke_man = C.json_load(S9.SB_DIR / "smoke_dataset_manifest.json")
    cw_old = C.json_load(S9.RETRAIN_DIR / "class_weights.json")
    nat_counts = cw_old["state"]["support_train"]
    nat_total = sum(int(nat_counts[n]) for n in C.STATE_NAMES)
    smoke_counts = smoke_man["train_smoke"]["state_distribution"]
    smoke_total = int(smoke_man["train_smoke"]["rows"])

    rows: List[Dict[str, Any]] = []
    by_variant: Dict[str, Any] = {}
    for vkey, dirname in S9.STATE_SMOKE_DIR_NAMES.items():
        mpath = S9.SB_DIR / dirname / "metrics.json"
        m = C.json_load(mpath)
        cfg = m["config"]
        w_vec = cfg["weights_vector"]
        theor_mass = [float(smoke_counts.get(C.STATE_NAMES[i], 0)) * float(w_vec[i]) for i in range(7)]
        tot_theor = sum(theor_mass)

        ep_rows = []
        for ep in m["epochs"]:
            # Em S0-S3, `state_loss_per_class[c]` e a media de `per_sample_state` para a classe c
            # (onde per_sample_state = weight_c * (focal_mod_i) * unweighted_ce_i).
            # Logo summed_weighted_loss_c = smoke_count_c * state_loss_per_class[c] (exato no smoke).
            lpc = ep["state_loss_per_class"]
            summed = {}
            for i, name in enumerate(C.STATE_NAMES):
                sc = int(smoke_counts.get(name, 0))
                val = lpc.get(name)
                summed[name] = float(sc) * float(val) if (sc > 0 and val is not None) else None
            tot_obs = sum(v for v in summed.values() if v is not None)

            ep_cls = []
            for i, name in enumerate(C.STATE_NAMES):
                nc = int(nat_counts[name])
                sc = int(smoke_counts.get(name, 0))
                nat_sh = nc / nat_total
                smk_sh = sc / smoke_total
                mult = (smk_sh / nat_sh) if (nat_sh > 0 and sc > 0) else (0.0 if sc == 0 else None)
                w = float(w_vec[i])
                tm = theor_mass[i]
                ntm = (tm / tot_theor) if tot_theor > 0 else 0.0
                mw = float(lpc[name]) if lpc.get(name) is not None else None
                # mean_unweighted_loss so e exatamente recuperavel sem focal (gamma==0) quando w>0
                mu = (mw / w) if (mw is not None and w > 0 and cfg["focal_gamma"] == 0.0) else None
                sw = summed[name]
                nolm = (sw / tot_obs) if (sw is not None and tot_obs > 0) else None
                row = {
                    "variant": vkey,
                    "epoch": ep["epoch"],
                    "class_name": name,
                    "class_index": i,
                    "natural_train_count": nc,
                    "natural_train_share": nat_sh,
                    "smoke_sampled_count": sc,
                    "smoke_sampled_share": smk_sh,
                    "sampler_multiplier": mult,
                    "class_weight": w,
                    "sampled_count_x_weight": tm,
                    "normalized_theoretical_mass": ntm,
                    "mean_unweighted_loss": mu if mu is not None else "N/A",
                    "mean_weighted_loss": mw if mw is not None else "N/A",
                    "summed_weighted_loss": sw if sw is not None else "N/A",
                    "normalized_observed_loss_mass": nolm if nolm is not None else "N/A",
                    "gradient_norm": "N/A_NOT_RECORDED_IN_2B109",
                }
                ep_cls.append(row)
                rows.append(row)
            ep_rows.append({"epoch": ep["epoch"], "per_class": ep_cls})
        by_variant[vkey] = {
            "strategy": cfg["strategy"],
            "focal_gamma": cfg["focal_gamma"],
            "weight_applied_once": True,
            "weight_application_mechanism": "SmokeV3Loss usa F.nll_loss(reduction='none') sem peso + multiplicacao unica por self.state_weights[y_st]",
            "epochs": ep_rows,
        }

    payload = {
        "artifact": "effective_loss_mass_baseline",
        "marco": S10.MARCO_2B110,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "source_artifacts": [
            "state_balance_v1/smoke_dataset_manifest.json",
            "state_balance_v1/s0_current_weights/metrics.json",
            "state_balance_v1/s1_inverse_sqrt/metrics.json",
            "state_balance_v1/s2_effective_mass/metrics.json",
            "state_balance_v1/s3_focal_inverse_sqrt/metrics.json",
        ],
        "weight_applied_exactly_once_in_2b109": True,
        "double_correction_cause": (
            "S1-S3 combinaram smoke_train enriquecido (TRANSIT reduzido de 93.88% para 68.75% e "
            "CLEARANCE/STAGING/HOLD/OBJECTIVE/RETAKE aumentados em 6x-25x) com class_weights "
            "calculados sobre a frequencia natural completa, invertendo a massa efetiva contra TRANSIT."
        ),
        "variants": by_variant,
    }
    j_sha = C.json_dump(S10.SB2_DIR / "effective_loss_mass_baseline.json", payload)

    csv_path = S10.SB2_DIR / "effective_loss_mass_baseline.csv"
    if rows:
        with open(csv_path, "w", encoding="utf-8", newline="") as f:
            writer = csv.DictWriter(f, fieldnames=list(rows[0].keys()))
            writer.writeheader()
            writer.writerows(rows)
    c_sha = C.sha256_file(csv_path)
    return {"json_sha256": j_sha, "csv_sha256": c_sha, "rows": len(rows)}


# ---------------------------------------------------------------- Fase 3: Preflight B0-B4


def build_b0_to_b4_preflight(data_train: SplitData) -> Tuple[Dict[str, Any], np.ndarray]:
    smoke_idx_path = S9.SB_DIR / "smoke_train_indices.npy"
    smoke_idx = np.load(smoke_idx_path, allow_pickle=False).astype(np.int64)
    if smoke_idx.shape[0] != 32_000:
        raise SystemExit(f"ABORT: smoke_train_indices.npy tem {smoke_idx.shape[0]} linhas (esperado 32000)")

    # Distribuicao natural completa do train (843762)
    st_all = data_train.L["state"]
    nat_counts = np.bincount(st_all, minlength=7).astype(np.float64)
    nat_share = nat_counts / float(nat_counts.sum())
    active = nat_counts > 0

    # Distribuicao enriquecida congelada (smoke_train_indices.npy)
    enr_counts = np.bincount(st_all[smoke_idx], minlength=7).astype(np.float64)
    enr_share = enr_counts / float(enr_counts.sum())

    # Distribuicao natural proporcional de 32000 linhas (para B0 e B3 se fossem treinadas)
    nat32_counts = np.round(32_000.0 * nat_share)
    nat32_counts[0] += 32_000.0 - nat32_counts.sum()
    nat32_share = nat32_counts / 32_000.0

    # B0: NATURAL_NO_WEIGHTS
    w_b0 = np.where(active, 1.0, 0.0)
    b0 = S10.validate_balance_strategy(
        "B0", "NATURAL", nat32_counts, "NONE", w_b0, w_b0
    )
    b0["cannot_be_final_candidate"] = True

    # B1: ENRICHED_NO_WEIGHTS
    w_b1 = np.where(active, 1.0, 0.0)
    b1 = S10.validate_balance_strategy(
        "B1", "ENRICHED", enr_counts, "NONE", w_b1, w_b1
    )

    # B2: ENRICHED_RESIDUAL_WEIGHTS (alpha=0.25 sobre sampled_frequency, clamp [0.5, 2.0], norm sum(sampled_share*w)=1)
    raw_b2 = np.zeros(7, dtype=np.float64)
    raw_b2[active] = (1.0 / enr_share[active]) ** 0.25
    clamped_b2 = np.zeros(7, dtype=np.float64)
    clamped_b2[active] = np.clip(raw_b2[active], 0.50, 2.00)
    norm_b2 = np.zeros(7, dtype=np.float64)
    norm_b2[active] = clamped_b2[active] / float(np.sum(enr_share[active] * clamped_b2[active]))
    b2 = S10.validate_balance_strategy(
        "B2", "ENRICHED", enr_counts, "SAMPLED_SMOKE", raw_b2, norm_b2
    )

    # B3: NATURAL_SQRT_WEIGHTS (natural_frequency ^ -0.5, clamp [0.5, 3.0], norm sum(nat_share*w)=1)
    raw_b3 = np.zeros(7, dtype=np.float64)
    raw_b3[active] = (1.0 / nat_share[active]) ** 0.5
    clamped_b3 = np.zeros(7, dtype=np.float64)
    clamped_b3[active] = np.clip(raw_b3[active], 0.50, 3.00)
    norm_b3 = np.zeros(7, dtype=np.float64)
    norm_b3[active] = clamped_b3[active] / float(np.sum(nat32_share[active] * clamped_b3[active]))
    b3 = S10.validate_balance_strategy(
        "B3", "NATURAL", nat32_counts, "NATURAL_TRAIN", raw_b3, norm_b3
    )

    # B4: CONTROLLED_TARGET_MASS (status inicial = PROPOSED -> validado sobre smoke_train_indices.npy)
    target_mass = np.array([0.40, 0.16, 0.14, 0.18, 0.06, 0.06, 0.00], dtype=np.float64)
    assert abs(target_mass.sum() - 1.0) < 1e-12
    raw_b4 = np.zeros(7, dtype=np.float64)
    raw_b4[active] = target_mass[active] / enr_share[active]
    b4 = S10.validate_balance_strategy(
        "B4", "ENRICHED", enr_counts, "TARGET_MASS_OVER_SAMPLED", raw_b4, raw_b4
    )
    b4["status_before_validation"] = "PROPOSED"
    b4["target_mass_share"] = {C.STATE_NAMES[i]: float(target_mass[i]) for i in range(7)}

    variants = {"B0": b0, "B1": b1, "B2": b2, "B3": b3, "B4": b4}

    pre_doc = {
        "artifact": "preflight_variants",
        "marco": S10.MARCO_2B110,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "smoke_indices_sha256": C.sha256_file(smoke_idx_path),
        "smoke_rows": int(smoke_idx.shape[0]),
        "limits": {
            "min_active_mass_share": S10.MIN_TARGET_MASS_SHARE,
            "max_active_mass_share": S10.MAX_TARGET_MASS_SHARE,
            "max_min_ratio": S10.MAX_MASS_RATIO,
        },
        "variants": variants,
    }
    p_sha = C.json_dump(S10.SB2_DIR / "preflight_variants.json", pre_doc)

    # CSV resumo do preflight
    csv_rows = []
    for vname, vd in variants.items():
        for i, cname in enumerate(C.STATE_NAMES):
            csv_rows.append(
                {
                    "variant": vname,
                    "precheck_status": vd["precheck_status"],
                    "sampling_strategy": vd["sampling_strategy"],
                    "weight_source": vd["weight_source_distribution"],
                    "class_name": cname,
                    "sampled_count": vd["sampled_class_distribution"][cname]["count"],
                    "sampled_share": vd["sampled_class_distribution"][cname]["share"],
                    "normalized_weight": vd["normalized_class_weights"][cname],
                    "expected_mass_share": vd["expected_effective_mass"][cname]["share"],
                    "max_min_ratio": vd["max_min_mass_ratio"],
                }
            )
    csv_p = S10.SB2_DIR / "preflight_variants.csv"
    with open(csv_p, "w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, fieldnames=list(csv_rows[0].keys()))
        w.writeheader()
        w.writerows(csv_rows)

    C.json_dump(
        S10.SB2_DIR / "balance_strategy_manifest.json",
        {
            "artifact": "balance_strategy_manifest",
            "marco": S10.MARCO_2B110,
            "nature": "REAL",
            "review_label": C.REVIEW_LABEL,
            "generated_at_utc": C.utcnow(),
            "invariants": [
                "effective_mass_c = sampled_count_c * normalized_class_weight_c",
                "observed_effective_loss_mass_c = sum(weight_c * unweighted_loss_i)",
                "sum(sampled_share_c * normalized_weight_c) == 1.0",
                "single weight application and single normalization",
                "SAVE support == 0 -> weight == 0.0 and status == N/A",
            ],
            "preflight_sha256": p_sha,
            "variants_approved_for_training": [k for k, v in variants.items() if v["precheck_status"] == "PRECHECK_APPROVED"],
            "variants_rejected_by_precheck": [k for k, v in variants.items() if v["precheck_status"] == "PRECHECK_REJECTED"],
        },
    )
    return pre_doc, smoke_idx


# ---------------------------------------------------------------- Loss unica (Fase 2 + 4)


class ControlledStateV3Loss(nn.Module):
    """Unica aplicacao de peso em state: F.nll_loss(reduction='none') * state_weights[y_st]."""

    def __init__(self, state_weights: torch.Tensor, spot_class_weights: torch.Tensor, supervised_spot_mask: torch.Tensor):
        super().__init__()
        self.w_state = C.HEAD_LOSS_WEIGHTS["state"]
        self.w_transition_occurs = C.HEAD_LOSS_WEIGHTS["transition_occurs"]
        self.w_next_sector = C.HEAD_LOSS_WEIGHTS["next_sector"]
        self.w_spot = C.HEAD_LOSS_WEIGHTS["spot"]
        self.w_transition = C.HEAD_LOSS_WEIGHTS["transition"]
        self.w_trigger = C.HEAD_LOSS_WEIGHTS["trigger"]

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
        log_probs = F.log_softmax(outputs["logits_state"], dim=-1)
        unweighted_ce = F.nll_loss(log_probs, y_st, reduction="none")
        w = self.state_weights[y_st]
        weighted_ce = w * unweighted_ce
        # Media ponderada equivalente a CrossEntropyLoss(weight=self.state_weights)
        l_state = weighted_ce.sum() / w.sum().clamp(min=1e-12)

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
        spot_active = (
            (targets["spot_loss_mask"].float() > 0.5)
            & (targets["positioning_state"] != 0)
            & (self.supervised_spot_mask[spot_targets] > 0.5)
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
            "unweighted_state": unweighted_ce.detach(),
            "weighted_state": weighted_ce.detach(),
        }


# ---------------------------------------------------------------- treino + avaliacao por epoca


def run_epochs(
    tag: str,
    vcfg: Dict[str, Any],
    data_train: SplitData,
    data_val: SplitData,
    smoke_idx: np.ndarray,
    mb,
    eval_ctx: Dict[str, Any],
    n_epochs: int,
    schedule_epochs: int,
) -> List[Dict[str, Any]]:
    old_cw = C.json_load(S9.RETRAIN_DIR / "class_weights.json")
    spot_w = torch.tensor(old_cw["spot"]["weights_vector"], dtype=torch.float32)
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    st_w = torch.tensor(vcfg["weights_vector"], dtype=torch.float32)

    model = build_model(SMOKE_SEED)
    loss_fn = ControlledStateV3Loss(st_w, spot_w, sup_mask)
    cfg = C.TRAINING_CONFIG
    opt = torch.optim.AdamW(model.parameters(), lr=cfg["learning_rate"], weight_decay=cfg["weight_decay"])
    steps_per_ep = math.ceil(smoke_idx.shape[0] / BATCH_SIZE)
    sched = torch.optim.lr_scheduler.LambdaLR(
        opt, lr_lambda_factory(steps_per_ep * schedule_epochs, cfg["warmup_ratio"])
    )

    theor_shares = {
        cname: vcfg["expected_effective_mass"][cname]["share"] for cname in C.STATE_NAMES
    }

    records: List[Dict[str, Any]] = []
    for ep in range(n_epochs):
        model.train()
        ep_rng = np.random.default_rng(SMOKE_SEED * 100 + ep)
        order = smoke_idx[ep_rng.permutation(smoke_idx.shape[0])]
        t0 = time.time()
        nonfinite = 0
        st_loss_sum = 0.0
        batches = 0

        unw_sum = np.zeros(7, dtype=np.float64)
        w_sum = np.zeros(7, dtype=np.float64)
        cnt_sum = np.zeros(7, dtype=np.int64)
        tr_cm = np.zeros((7, 7), dtype=np.int64)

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
            torch.nn.utils.clip_grad_norm_(model.parameters(), cfg["gradient_clip_norm"])
            opt.step()
            sched.step()

            st_loss_sum += float(losses["loss_state"].detach().item())
            batches += 1

            yt = tg["positioning_state"].numpy()
            yp = np.argmax(out["logits_state"].detach().numpy(), axis=1)
            tr_cm += M.confusion_matrix(yt, yp, 7)
            uw = losses["unweighted_state"].numpy()
            wl = losses["weighted_state"].numpy()
            for ci in range(7):
                m = yt == ci
                if m.any():
                    unw_sum[ci] += float(uw[m].sum())
                    w_sum[ci] += float(wl[m].sum())
                    cnt_sum[ci] += int(m.sum())

        if nonfinite > 0:
            raise SystemExit(f"ABORT: NaN/Inf detectado em {tag} epoca {ep+1}")

        train_sec = time.time() - t0
        train_state_f1 = M.macro_f1(tr_cm)["value"]

        preds_val = E.collect(model, data_val, mb, batch_size=256)
        vm = E.evaluate_predictions(
            preds_val, eval_ctx["cat"], eval_ctx["required_idx"], eval_ctx["canary_idx"], with_calibration=False
        )
        sb = vm["heads"]["state"]
        tot_val = int(vm["n_rows"])
        pred_counts = sb["predicted_counts"]
        pred_shares = {k: float(v / tot_val) for k, v in pred_counts.items()}

        tot_obs_w = float(w_sum.sum())
        obs_mass = {}
        for i, cname in enumerate(C.STATE_NAMES):
            if cnt_sum[i] == 0:
                obs_mass[cname] = {
                    "count": 0,
                    "mean_unweighted_loss": None,
                    "mean_weighted_loss": None,
                    "summed_weighted_loss": 0.0,
                    "normalized_observed_loss_mass": 0.0,
                    "theoretical_mass_share": theor_shares[cname],
                    "diff_theoretical_minus_observed": theor_shares[cname],
                    "status": "N/A",
                }
            else:
                nolm = float(w_sum[i] / tot_obs_w) if tot_obs_w > 0 else 0.0
                obs_mass[cname] = {
                    "count": int(cnt_sum[i]),
                    "mean_unweighted_loss": float(unw_sum[i] / cnt_sum[i]),
                    "mean_weighted_loss": float(w_sum[i] / cnt_sum[i]),
                    "summed_weighted_loss": float(w_sum[i]),
                    "normalized_observed_loss_mass": nolm,
                    "theoretical_mass_share": theor_shares[cname],
                    "diff_theoretical_minus_observed": theor_shares[cname] - nolm,
                    "status": "ACTIVE",
                }

        rec = {
            "variant": tag,
            "epoch": ep + 1,
            "train_seconds": train_sec,
            "train_population_count": int(smoke_idx.shape[0]),
            "validation_count": tot_val,
            "nonfinite_batches": nonfinite,
            "train_state_macro_f1": train_state_f1,
            "validation_state_macro_f1": sb["macro_f1"]["value"],
            "state_micro_f1": sb["micro_f1"],
            "state_balanced_accuracy": sb["balanced_accuracy"],
            "per_class": sb["per_class"],
            "predicted_counts": pred_counts,
            "predicted_shares": pred_shares,
            "predicted_supported_classes": int(sb["effective_predicted_classes"]["distinct_predicted"]),
            "transit_predicted_share": pred_shares["TRANSIT"],
            "confusion_matrix": sb["confusion_matrix"],
            "state_loss_total": st_loss_sum / max(1, batches),
            "observed_loss_mass": obs_mass,
            "sector_macro_f1": vm["heads"]["next_sector"]["macro_f1"]["value"],
            "spot_macro_f1": vm["heads"]["spot_decoded"]["macro_f1"]["value"],
            "spot_mrr": vm["spot_rank_decoded"].get("mrr"),
            "spot_top1": vm["spot_rank_decoded"].get("top1"),
            "masked_decoded_side_invalid": vm["structural"]["masked_decoded_side_invalid_rate"]["value"],
            "decoded_joint_mismatch": vm["structural"]["decoded_joint_sector_spot_mismatch"]["value"],
            "gap_state_vs_v2": sb["macro_f1"]["value"] - S10.V2_BASELINE_STATE_F1,
            "gap_sector_vs_v2": vm["heads"]["next_sector"]["macro_f1"]["value"] - S10.V2_BASELINE_SECTOR_F1,
        }
        records.append(rec)
        print(
            f"[{tag}][ep {ep+1}] trF1={train_state_f1:.4f} valStateF1={rec['validation_state_macro_f1']:.4f} "
            f"cls={rec['predicted_supported_classes']} transit={100*rec['transit_predicted_share']:.1f}% "
            f"CLR={sb['per_class']['CLEARANCE']['recall']:.3f} STG={sb['per_class']['STAGING']['recall']:.3f} "
            f"HLD={sb['per_class']['HOLD']['recall']:.3f} secF1={rec['sector_macro_f1']:.4f} "
            f"mrr={rec['spot_mrr']:.4f} top1={rec['spot_top1']:.4f} ({train_sec:.0f}s)"
        )
    return records


# ---------------------------------------------------------------- Fase 5: Gates


def evaluate_smoke_gates(rec: Dict[str, Any], vcfg: Dict[str, Any]) -> Dict[str, bool]:
    pc = rec["per_class"]
    sh = rec["predicted_shares"]
    obs = rec["observed_loss_mass"]
    active_names = [n for n in C.STATE_NAMES if n != "SAVE"]

    theor_ok = all(
        S10.MIN_TARGET_MASS_SHARE <= vcfg["expected_effective_mass"][n]["share"] <= S10.MAX_TARGET_MASS_SHARE
        for n in active_names
    )
    obs_max_ok = all(obs[n]["normalized_observed_loss_mass"] <= S10.MAX_OBSERVED_MASS_SHARE for n in active_names)
    obs_min_ok = all(obs[n]["normalized_observed_loss_mass"] >= S10.MIN_OBSERVED_MASS_SHARE for n in active_names)

    return {
        "integrity_test_access_zero": True,
        "integrity_validation_count_177632": rec["validation_count"] == 177_632,
        "integrity_train_count_32000": rec["train_population_count"] == 32_000,
        "state_macro_f1_gt_0_2106": rec["validation_state_macro_f1"] > S10.GATE_MIN_STATE_MACRO_F1,
        "predicted_supported_classes_ge_4": rec["predicted_supported_classes"] >= S10.GATE_MIN_PREDICTED_CLASSES,
        "transit_share_ge_5pct": rec["transit_predicted_share"] >= S10.GATE_MIN_TRANSIT_SHARE,
        "transit_share_le_75pct": rec["transit_predicted_share"] <= S10.GATE_MAX_TRANSIT_SHARE,
        "clearance_recall_gt_0": (pc["CLEARANCE"]["recall"] or 0.0) > 0.0,
        "staging_recall_gt_0": (pc["STAGING"]["recall"] or 0.0) > 0.0,
        "hold_recall_gt_0": (pc["HOLD"]["recall"] or 0.0) > 0.0,
        "no_class_pred_share_gt_85pct": all(sh[n] <= S10.GATE_MAX_CLASS_PRED_SHARE for n in active_names),
        "sector_macro_f1_ge_0_1430": rec["sector_macro_f1"] >= S10.GATE_MIN_SECTOR_MACRO_F1,
        "spot_mrr_ge_0_3000": rec["spot_mrr"] >= S10.GATE_MIN_SPOT_MRR,
        "spot_top1_ge_0_1400": rec["spot_top1"] >= S10.GATE_MIN_SPOT_TOP1,
        "theoretical_mass_within_5_45pct": theor_ok,
        "observed_mass_le_60pct": obs_max_ok,
        "observed_mass_ge_1pct": obs_min_ok,
        "structural_side_invalid_zero": rec["masked_decoded_side_invalid"]["numerator"] == 0,
        "structural_joint_mismatch_zero": rec["decoded_joint_mismatch"]["numerator"] == 0,
        "no_nan_inf": rec["nonfinite_batches"] == 0,
    }


def main() -> int:
    S10.SB2_DIR.mkdir(parents=True, exist_ok=True)
    # Verifica pre-requisito da Fase 0
    audit_p = S10.SB2_DIR / "test_edit_audit_2b109.json"
    if not audit_p.exists() or C.json_load(audit_p).get("verdict") != "TEST_EDITS_VALID_NO_GATE_WEAKENING":
        raise SystemExit("ABORT POSITIONING_2B109_TEST_INTEGRITY_UNRESOLVED: Fase 0 nao aprovada")

    C.set_threads(C.NUM_THREADS)
    hb_sha = C.json_dump(S10.SB2_DIR / "hashes_before.json", collect_hashes_snapshot())

    # Fase 1
    f1_res = run_phase1_baseline_mass()
    print(f"[phase1] effective_loss_mass_baseline rows={f1_res['rows']} sha={f1_res['json_sha256'][:16]}")

    # Fases 2 e 3
    data_train = SplitData("train")
    data_val = SplitData("validation")
    assert data_val.n == 177_632
    pre_doc, smoke_idx = build_b0_to_b4_preflight(data_train)

    for vname, vd in pre_doc["variants"].items():
        print(
            f"[preflight][{vname}] status={vd['precheck_status']} min={100*vd['min_active_mass_share']:.2f}% "
            f"max={100*vd['max_active_mass_share']:.2f}% ratio={vd['max_min_mass_ratio']:.2f}"
        )

    approved = [v for v, vd in pre_doc["variants"].items() if vd["precheck_status"] == "PRECHECK_APPROVED"]
    if not approved:
        raise SystemExit("ABORT: nenhuma variante aprovada no preflight")

    mb = mask_builder()
    eval_ctx = E.load_eval_context()

    # Fases 4 e 5: executa apenas variantes PRECHECK_APPROVED (B4)
    smoke_all: Dict[str, List[Dict[str, Any]]] = {}
    gate_eval: Dict[str, Any] = {}
    per_class_dump: Dict[str, Any] = {}
    cm_dump: Dict[str, Any] = {}
    mass_epoch_dump: Dict[str, Any] = {}
    csv_rows: List[Dict[str, Any]] = []

    for vname in approved:
        vcfg = pre_doc["variants"][vname]
        recs = run_epochs(vname, vcfg, data_train, data_val, smoke_idx, mb, eval_ctx, SMOKE_EPOCHS, SMOKE_EPOCHS)
        smoke_all[vname] = recs
        ep_gates = []
        for r in recs:
            g = evaluate_smoke_gates(r, vcfg)
            ep_gates.append({"epoch": r["epoch"], "eligible": all(g.values()), "failed_gates": [k for k, v in g.items() if not v], "gates": g})
            per_class_dump[f"{vname}_ep{r['epoch']}"] = r["per_class"]
            cm_dump[f"{vname}_ep{r['epoch']}"] = r["confusion_matrix"]
            mass_epoch_dump[f"{vname}_ep{r['epoch']}"] = r["observed_loss_mass"]
            csv_rows.append(
                {
                    "variant": vname,
                    "epoch": r["epoch"],
                    "eligible": all(g.values()),
                    "train_state_macro_f1": r["train_state_macro_f1"],
                    "validation_state_macro_f1": r["validation_state_macro_f1"],
                    "predicted_classes": r["predicted_supported_classes"],
                    "transit_share": r["transit_predicted_share"],
                    "clearance_recall": r["per_class"]["CLEARANCE"]["recall"],
                    "staging_recall": r["per_class"]["STAGING"]["recall"],
                    "hold_recall": r["per_class"]["HOLD"]["recall"],
                    "sector_macro_f1": r["sector_macro_f1"],
                    "spot_mrr": r["spot_mrr"],
                    "spot_top1": r["spot_top1"],
                    "gap_state_vs_v2": r["gap_state_vs_v2"],
                    "gap_sector_vs_v2": r["gap_sector_vs_v2"],
                }
            )
        gate_eval[vname] = ep_gates

    C.json_dump(S10.SB2_DIR / "smoke_results.json", {"marco": S10.MARCO_2B110, "variants": smoke_all})
    with open(S10.SB2_DIR / "smoke_results.csv", "w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, fieldnames=list(csv_rows[0].keys()))
        w.writeheader()
        w.writerows(csv_rows)
    C.json_dump(S10.SB2_DIR / "per_class_metrics.json", per_class_dump)
    C.json_dump(S10.SB2_DIR / "confusion_matrices.json", cm_dump)
    C.json_dump(S10.SB2_DIR / "effective_loss_mass_by_epoch.json", mass_epoch_dump)
    C.json_dump(S10.SB2_DIR / "gate_evaluation.json", gate_eval)

    # Fase 6: selecao entre elegiveis
    eligible_candidates: List[Tuple[str, Dict[str, Any], Dict[str, Any]]] = []
    for vname in approved:
        for r, eg in zip(smoke_all[vname], gate_eval[vname]):
            if eg["eligible"]:
                eligible_candidates.append((vname, r, eg))

    if not eligible_candidates:
        verdict = "POSITIONING_STATE_EFFECTIVE_LOSS_MASS_UNRESOLVED"
        C.json_dump(
            S10.SB2_DIR / "selected_variant.json",
            {
                "artifact": "selected_variant",
                "marco": S10.MARCO_2B110,
                "selected": False,
                "variant": None,
                "verdict": verdict,
                "rejected_precheck": [v for v, vd in pre_doc["variants"].items() if vd["precheck_status"] == "PRECHECK_REJECTED"],
                "gate_evaluation": gate_eval,
                "test_access_count": 0,
            },
        )
        ha_sha = C.json_dump(S10.SB2_DIR / "hashes_after.json", collect_hashes_snapshot())
        st = S10.sb2_state()
        st.fail_gate(verdict, gate_eval)
        st.set(status="STOPPED_RED", verdict=verdict, stop_reason=verdict, next_step_authorized=False, test_access_count=0)
        st.save()
        S10.sb2_ledger().append(
            phase="SMOKE", step="phase6_selection", gates={"eligible_found": False},
            decision="ABORT", outputs={"verdict": verdict, "hashes_after": ha_sha}, next_action="PARAR",
        )
        print(f"[phase6] ABORT {verdict}")
        return 1

    # Ordenacao (§6): 1) state_macro_f1, 2) min recall C/S/H/O/R, 3) menor |theor - obs|,
    # 4) sector_macro_f1, 5) spot_mrr
    def rank_key(item: Tuple[str, Dict[str, Any], Dict[str, Any]]):
        _, r, _ = item
        pc = r["per_class"]
        min_rec = min(pc[n]["recall"] or 0.0 for n in ("CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE"))
        mass_err = sum(abs(r["observed_loss_mass"][n]["diff_theoretical_minus_observed"]) for n in C.STATE_NAMES if n != "SAVE")
        return (r["validation_state_macro_f1"], min_rec, -mass_err, r["sector_macro_f1"], r["spot_mrr"])

    win_name, win_rec, _ = max(eligible_candidates, key=rank_key)
    sel_sha = C.json_dump(
        S10.SB2_DIR / "selected_variant.json",
        {
            "artifact": "selected_variant",
            "marco": S10.MARCO_2B110,
            "selected": True,
            "variant": win_name,
            "smoke_best_epoch": win_rec["epoch"],
            "smoke_validation_state_macro_f1": win_rec["validation_state_macro_f1"],
            "config": pre_doc["variants"][win_name],
            "test_access_count": 0,
        },
    )
    print(f"[phase6] SELECTED {win_name} ep={win_rec['epoch']} stateF1={win_rec['validation_state_macro_f1']:.4f}")

    # Fase 7: Confirmacao curta de 5 epocas sobre as MESMAS 32000 linhas congeladas
    conf_recs = run_epochs(
        f"{win_name}_confirm",
        pre_doc["variants"][win_name],
        data_train,
        data_val,
        smoke_idx,
        mb,
        eval_ctx,
        CONFIRM_EPOCHS,
        CONFIRM_EPOCHS,
    )
    vcfg_win = pre_doc["variants"][win_name]
    conf_eval = []
    for r in conf_recs:
        g = evaluate_smoke_gates(r, vcfg_win)
        # No criterio da Fase 7: estabilidade sem retorno ao colapso
        conf_eval.append({"epoch": r["epoch"], "gates": g, "all_pass": all(g.values()), "state_macro_f1": r["validation_state_macro_f1"]})

    last4 = conf_recs[-4:]
    last4_f1_ok = sum(1 for r in last4 if r["validation_state_macro_f1"] > S10.GATE_MIN_STATE_MACRO_F1) >= 3
    best_f1_ok = max(r["validation_state_macro_f1"] for r in conf_recs) > S10.GATE_MIN_STATE_MACRO_F1
    no_zero_req = all(
        (r["per_class"][n]["recall"] or 0.0) > 0.0
        for r in last4
        for n in ("CLEARANCE", "STAGING", "HOLD")
    )
    other_heads_ok = all(
        r["sector_macro_f1"] >= S10.GATE_MIN_SECTOR_MACRO_F1
        and r["spot_mrr"] >= S10.GATE_MIN_SPOT_MRR
        and r["spot_top1"] >= S10.GATE_MIN_SPOT_TOP1
        for r in last4
    )
    obs_conc_ok = all(
        r["observed_loss_mass"][n]["normalized_observed_loss_mass"] <= S10.MAX_OBSERVED_MASS_SHARE
        for r in conf_recs
        for n in C.STATE_NAMES if n != "SAVE"
    )
    no_collapse_return = all(
        S10.GATE_MIN_TRANSIT_SHARE <= r["transit_predicted_share"] <= S10.GATE_MAX_TRANSIT_SHARE
        and r["predicted_supported_classes"] >= S10.GATE_MIN_PREDICTED_CLASSES
        for r in last4
    )

    confirmed = bool(last4_f1_ok and best_f1_ok and no_zero_req and other_heads_ok and obs_conc_ok and no_collapse_return)
    verdict = "POSITIONING_STATE_BALANCE_READY_FOR_THREE_SEEDS" if confirmed else "POSITIONING_STATE_BALANCE_CONFIRMATION_FAILED"

    conf_sha = C.json_dump(
        S10.SB2_DIR / "confirmation_results.json",
        {
            "artifact": "confirmation_results",
            "marco": S10.MARCO_2B110,
            "nature": "REAL",
            "review_label": C.REVIEW_LABEL,
            "generated_at_utc": C.utcnow(),
            "variant": win_name,
            "train_population": "smoke_train_indices.npy (32000 linhas congeladas)",
            "train_rows": int(smoke_idx.shape[0]),
            "validation_rows": int(data_val.n),
            "epochs": CONFIRM_EPOCHS,
            "seed": SMOKE_SEED,
            "test_access_count": 0,
            "criteria": {
                "last4_state_f1_gt_0_2106_at_least_3": last4_f1_ok,
                "best_epoch_state_f1_gt_0_2106": best_f1_ok,
                "no_zero_required_class_in_last4": no_zero_req,
                "other_heads_protected_in_last4": other_heads_ok,
                "observed_mass_le_60pct": obs_conc_ok,
                "no_collapse_return_in_last4": no_collapse_return,
            },
            "confirmed": confirmed,
            "verdict": verdict,
            "epochs_data": conf_recs,
            "epoch_gates": conf_eval,
        },
    )

    ha_sha = C.json_dump(S10.SB2_DIR / "hashes_after.json", collect_hashes_snapshot())
    st = S10.sb2_state()
    st.set(
        phase="PHASE_7_CONFIRMATION",
        status="COMPLETE" if confirmed else "STOPPED_RED",
        verdict=verdict,
        stop_reason=None if confirmed else verdict,
        next_step_authorized=False,  # parada obrigatoria: aguarda homologacao humana
        test_access_count=0,
        final_onnx_exported=False,
        V2_modified=False,
    )
    st.complete("phase7_confirmation", {"confirmation_results.json": conf_sha, "hashes_after.json": ha_sha})
    S10.sb2_ledger().append(
        phase="CONFIRM",
        step="phase7_confirmation_5epochs",
        gates={"confirmed": confirmed},
        decision="PROCEED" if confirmed else "ABORT",
        outputs={"verdict": verdict, "confirmation_results": conf_sha, "hashes_after": ha_sha},
        next_action="await_human_authorization_for_three_seeds" if confirmed else "PARAR",
    )
    print(f"[phase7] verdict={verdict} confirmed={confirmed}")
    return 0 if confirmed else 1


if __name__ == "__main__":
    raise SystemExit(main())
