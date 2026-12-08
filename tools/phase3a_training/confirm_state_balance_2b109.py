"""
MARCO 2B.10.9 - Passo 8: Treino de confirmacao na populacao completa.

Para a variante vencedora em `selected_state_loss.json`:
  - seed = 42028
  - populacao completa de train (843.762) e validation completa (177.632)
  - maximo de 3 epocas
  - mesmos hiperparametros do V3; somente state-loss strategy alterada
  - exige por DUAS epocas consecutivas todos os gates da Secao 8.
  - se passar em uma epoca e regredir imediatamente na seguinte -> POSITIONING_STATE_BALANCING_UNSTABLE.

Nunca acessa o split test.
"""

from __future__ import annotations

import json
import math
import sys
import time
from pathlib import Path
from typing import Any, Dict, List

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
import v3_state_balance_common_2b109 as S  # noqa: E402
from smoke_state_balance_2b109 import SmokeV3Loss  # noqa: E402
from train_v3_2b108 import build_model, lr_lambda_factory, mask_builder  # noqa: E402
from v3_data_2b108 import SplitData, iter_batches  # noqa: E402

CONFIRM_SEED = 42028
CONFIRM_MAX_EPOCHS = 3


def check_confirmation_gates(rec: Dict[str, Any]) -> Dict[str, bool]:
    pc = rec["state_per_class"]
    return {
        "state_macro_f1_gt_0_2106": rec["state_macro_f1"] > S.GATE_MIN_STATE_MACRO_F1,
        "predicted_classes_ge_3": rec["predicted_classes_count"] >= S.GATE_MIN_PREDICTED_CLASSES,
        "transit_share_lt_90pct": rec["transit_prediction_share"] < S.GATE_MAX_TRANSIT_SHARE,
        "clearance_recall_gt_0": (pc["CLEARANCE"]["recall"] or 0.0) > 0.0,
        "staging_recall_gt_0": (pc["STAGING"]["recall"] or 0.0) > 0.0,
        "hold_recall_gt_0": (pc["HOLD"]["recall"] or 0.0) > 0.0,
        "sector_macro_f1_ge_0_1430": rec["sector_macro_f1"] >= S.GATE_MIN_SECTOR_MACRO_F1,
        "masked_decoded_side_invalid_zero": rec["masked_decoded_side_invalid"]["numerator"] == 0,
        "decoded_joint_mismatch_zero": rec["decoded_joint_mismatch"]["numerator"] == 0,
        "nan_inf_zero": rec["nonfinite_batches"] == 0 and bool(np.isfinite(rec["composite"])),
    }


def main() -> int:
    C.set_threads(C.NUM_THREADS)
    sel_path = S.SB_DIR / "selected_state_loss.json"
    if not sel_path.exists():
        raise SystemExit("ABORT: selected_state_loss.json ausente")
    sel = C.json_load(sel_path)
    if not sel.get("selected"):
        raise SystemExit(f"ABORT: nenhuma variante selecionada ({sel.get('verdict')})")

    cfg = sel["config"]
    cdir = S.SB_DIR / "confirmation_training"
    cdir.mkdir(parents=True, exist_ok=True)

    data_train = SplitData("train")
    data_val = SplitData("validation")
    assert data_train.n == 843_762
    assert data_val.n == 177_632

    mb = mask_builder()
    eval_ctx = E.load_eval_context()

    old_cw = C.json_load(S.RETRAIN_DIR / "class_weights.json")
    spot_w = torch.tensor(old_cw["spot"]["weights_vector"], dtype=torch.float32)
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    st_w = torch.tensor(cfg["weights_vector"], dtype=torch.float32)

    model = build_model(CONFIRM_SEED)
    loss_fn = SmokeV3Loss(st_w, spot_w, sup_mask, focal_gamma=cfg["focal_gamma"])
    bcfg = C.TRAINING_CONFIG
    opt = torch.optim.AdamW(model.parameters(), lr=bcfg["learning_rate"], weight_decay=bcfg["weight_decay"])
    steps_per_ep = math.ceil(data_train.n / bcfg["batch_size"])
    # Mesmo schedule de 10 epocas do V3 para nao distorcer a taxa de aprendizado nas primeiras 3 epocas
    sched = torch.optim.lr_scheduler.LambdaLR(
        opt, lr_lambda_factory(steps_per_ep * bcfg["max_epochs"], bcfg["warmup_ratio"])
    )

    history: List[Dict[str, Any]] = []
    consecutive_pass = 0
    passed_once_then_regressed = False
    confirmed = False

    for ep in range(CONFIRM_MAX_EPOCHS):
        model.train()
        t0 = time.time()
        nonfinite = 0
        for bi, idx in enumerate(iter_batches(data_train.n, bcfg["batch_size"], CONFIRM_SEED, ep)):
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
            torch.nn.utils.clip_grad_norm_(model.parameters(), bcfg["gradient_clip_norm"])
            opt.step()
            sched.step()
            if (bi + 1) % 2000 == 0:
                print(f"[confirm {sel['variant']}][ep {ep+1}] {bi+1}/{steps_per_ep} ({(time.time()-t0)/60:.1f} min)")

        train_sec = time.time() - t0
        preds_val = E.collect(model, data_val, mb, batch_size=256)
        vm = E.evaluate_predictions(
            preds_val, eval_ctx["cat"], eval_ctx["required_idx"], eval_ctx["canary_idx"], with_calibration=False
        )
        sb = vm["heads"]["state"]
        pred_counts = sb["predicted_counts"]
        transit_share = float(pred_counts["TRANSIT"] / vm["n_rows"])
        pred_classes = int(sb["effective_predicted_classes"]["distinct_predicted"])

        rec = {
            "epoch": ep + 1,
            "train_seconds": train_sec,
            "nonfinite_batches": nonfinite,
            "composite": vm["composite"]["value"],
            "state_macro_f1": sb["macro_f1"]["value"],
            "state_micro_f1": sb["micro_f1"],
            "state_balanced_accuracy": sb["balanced_accuracy"],
            "state_per_class": sb["per_class"],
            "prediction_histogram": pred_counts,
            "predicted_classes_count": pred_classes,
            "transit_prediction_share": transit_share,
            "sector_macro_f1": vm["heads"]["next_sector"]["macro_f1"]["value"],
            "spot_macro_f1": vm["heads"]["spot_decoded"]["macro_f1"]["value"],
            "spot_mrr": vm["spot_rank_decoded"].get("mrr"),
            "spot_top1": vm["spot_rank_decoded"].get("top1"),
            "masked_decoded_side_invalid": vm["structural"]["masked_decoded_side_invalid_rate"]["value"],
            "decoded_joint_mismatch": vm["structural"]["decoded_joint_sector_spot_mismatch"]["value"],
        }
        gates = check_confirmation_gates(rec)
        ep_pass = all(gates.values())
        rec["gates"] = gates
        rec["epoch_pass"] = ep_pass
        history.append(rec)

        if ep_pass:
            consecutive_pass += 1
        else:
            if consecutive_pass == 1:
                passed_once_then_regressed = True
            consecutive_pass = 0

        print(
            f"[confirm {sel['variant']}][ep {ep+1}] pass={ep_pass} consec={consecutive_pass} "
            f"stateF1={rec['state_macro_f1']:.4f} cls={pred_classes} transit={100*transit_share:.1f}% "
            f"secF1={rec['sector_macro_f1']:.4f} mrr={rec['spot_mrr']:.4f}"
        )

        if consecutive_pass >= 2:
            confirmed = True
            break

    if confirmed:
        verdict = "POSITIONING_STATE_BALANCING_CONFIRMED"
    elif passed_once_then_regressed or any(h["epoch_pass"] for h in history):
        verdict = "POSITIONING_STATE_BALANCING_UNSTABLE"
    else:
        verdict = "POSITIONING_STATE_BALANCING_UNRESOLVED"

    art = {
        "artifact": "confirmation_training_result",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "variant": sel["variant"],
        "strategy": cfg["strategy"],
        "seed": CONFIRM_SEED,
        "train_rows": int(data_train.n),
        "validation_rows": int(data_val.n),
        "max_epochs": CONFIRM_MAX_EPOCHS,
        "epochs_executed": len(history),
        "confirmed": confirmed,
        "verdict": verdict,
        "test_used": False,
        "test_access_count": 0,
        "history": history,
    }
    c_sha = C.json_dump(cdir / "confirmation_result.json", art)

    st = S.sb_state()
    st.complete("confirmation_training", {"confirmation_result.json": c_sha})
    if not confirmed:
        st.fail_gate(verdict, {"epochs_executed": len(history), "history": history})
        st.set(status="STOPPED_RED", verdict=verdict, stop_reason=verdict, next_step_authorized=False)
        st.save()
    S.sb_ledger().append(
        phase="CONFIRM",
        step="confirmation_training",
        gates={"two_consecutive_passing_epochs": confirmed},
        decision="PROCEED" if confirmed else "ABORT",
        outputs={"confirmation_result": c_sha, "verdict": verdict},
        next_action="resume_2b108_3_seeds" if confirmed else "PARAR",
    )
    print(f"[confirm] verdict={verdict} confirmed={confirmed}")
    return 0 if confirmed else 1


if __name__ == "__main__":
    raise SystemExit(main())
