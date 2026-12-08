"""
MARCO 2B.10.8 - Treino das 3 seeds candidatas V3.

Regras congeladas:
  COMPUTE_BUDGET_HOURS = 36 (macrofase inteira de treino das 3 seeds)
  seeds = [42028, 42029, 42030]
  torch.set_num_threads(10); float32; AMP bfloat16 PROIBIDO neste host
  treino retomavel por epoca (--resume)
  early stopping natural permitido; truncamento para caber no orcamento nao

Gates duros por epoca (validation):
  masked_decoded_side_invalid_rate == 0
  decoded_joint_sector_spot_mismatch == 0
  NaN/Inf == 0

Selecao de checkpoint: spot_target_v3_composite em validation (nunca loss global,
nunca test).

Uso:
  python tools/phase3a_training/train_v3_2b108.py --stage benchmark
  python tools/phase3a_training/train_v3_2b108.py --seeds 42028 42029 42030 --resume
"""

from __future__ import annotations

import argparse
import contextlib
import json
import math
import os
import sys
import time
from pathlib import Path
from typing import Any, Dict, List, Optional

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
from positioning_loss_v3_2b108 import PositioningV3Loss  # noqa: E402
from positioning_model_v2 import PositioningTransformerV2RealTemporal  # noqa: E402
from v3_data_2b108 import CandidateMaskBuilder, SplitData, iter_batches  # noqa: E402

RUN = C.RUN_DIR
BENCH_BATCHES = 200


# ---------------------------------------------------------------- utilidades


def build_model(seed: int) -> PositioningTransformerV2RealTemporal:
    torch.manual_seed(seed)
    np.random.seed(seed)
    model = PositioningTransformerV2RealTemporal(
        input_dim=C.INPUT_DIM,
        hidden_dim=C.TRAINING_CONFIG["hidden_dim"],
        num_layers=C.TRAINING_CONFIG["num_layers"],
        num_heads=C.TRAINING_CONFIG["num_heads"],
        feedforward_dim=C.TRAINING_CONFIG["feedforward_dim"],
        dropout=C.TRAINING_CONFIG["dropout"],
        seq_len=C.SEQ_LEN,
        num_spots=C.NUM_SPOTS,
        # todas as 53 permanecem no grafo ONNX; a restricao de treino entra na loss
        supervised_spot_mask=torch.ones(C.NUM_SPOTS, dtype=torch.float32),
    )
    return model


def build_loss() -> PositioningV3Loss:
    weights = C.json_load(RUN / "class_weights.json")
    state_w = torch.tensor(weights["state"]["weights_vector"], dtype=torch.float32)
    spot_w = torch.tensor(weights["spot"]["weights_vector"], dtype=torch.float32)
    # SupervisedTrainingMask congelada (51/53): as 2 classes com support 0 nunca sao alvo
    sup_mask = torch.tensor(C.load_masks()["supervised_training"]["mask"], dtype=torch.float32)
    return PositioningV3Loss(
        state_weights=state_w,
        spot_class_weights=spot_w,
        supervised_spot_mask=sup_mask,
        w_state=C.HEAD_LOSS_WEIGHTS["state"],
        w_transition_occurs=C.HEAD_LOSS_WEIGHTS["transition_occurs"],
        w_next_sector=C.HEAD_LOSS_WEIGHTS["next_sector"],
        w_spot=C.HEAD_LOSS_WEIGHTS["spot"],
        w_transition=C.HEAD_LOSS_WEIGHTS["transition"],
        w_trigger=C.HEAD_LOSS_WEIGHTS["trigger"],
        state_focal_gamma=float(weights["state"].get("focal_gamma", 0.0)),
    )


def mask_builder() -> CandidateMaskBuilder:
    cat = C.load_catalog()
    masks = C.load_masks()
    return CandidateMaskBuilder(masks["runtime_candidate"]["mask"], cat["sides"], cat["macros"])


def lr_lambda_factory(total_steps: int, warmup_ratio: float):
    warmup = max(1, int(total_steps * warmup_ratio))

    def fn(step: int) -> float:
        if step < warmup:
            return float(step + 1) / float(warmup)
        prog = float(step - warmup) / float(max(1, total_steps - warmup))
        return 0.5 * (1.0 + math.cos(math.pi * min(1.0, prog)))

    return fn


def epoch_accounting_template() -> Dict[str, Any]:
    return {
        "examples_processed": 0,
        "supervised_rows": {h: 0 for h, _ in [
            ("state", ""), ("transition_occurs", ""), ("next_sector", ""),
            ("spot", ""), ("transition", ""), ("exit_trigger", ""),
        ]},
        "loss_sum": {h: 0.0 for h in ["state", "transition_occurs", "next_sector", "spot", "transition", "trigger"]},
        "loss_batches_active": {h: 0 for h in ["state", "transition_occurs", "next_sector", "spot", "transition", "trigger"]},
        "empty_batches": {h: 0 for h in ["state", "transition_occurs", "next_sector", "spot", "transition", "trigger"]},
        "spot_effective_weight_sum": 0.0,
        "excluded_rows": 0,
        "nonfinite_batches": 0,
    }


def accumulate_accounting(acc: Dict[str, Any], targets: Dict[str, torch.Tensor], losses: Dict[str, Any], b: int) -> None:
    acc["examples_processed"] += int(b)
    sm = targets["spot_loss_mask"]
    ns_valid = int(losses["valid_next_sector_samples"])
    spot_valid = int(losses["valid_spot_samples"])

    acc["supervised_rows"]["spot"] += int((sm > 0.5).sum())
    acc["supervised_rows"]["next_sector"] += ns_valid
    acc["supervised_rows"]["state"] += int(b)
    acc["supervised_rows"]["transition_occurs"] += int(b)
    acc["supervised_rows"]["transition"] += int(b)
    acc["supervised_rows"]["exit_trigger"] += int(b)

    batch_mean = {
        "state": float(losses["loss_state"].detach().item()),
        "transition_occurs": float(losses["loss_transition_occurs"].detach().item()),
        "next_sector": float(losses["loss_next_sector"].detach().item()),
        "spot": float(losses["loss_spot"].detach().item()),
        "transition": float(losses["loss_transition"].detach().item()),
        "trigger": float(losses["loss_trigger"].detach().item()),
    }
    for h, val in batch_mean.items():
        units = b
        if h == "next_sector":
            units = ns_valid
        elif h == "spot":
            units = spot_valid
        acc["loss_sum"][h] += val * units
        if units > 0:
            acc["loss_batches_active"][h] += 1
        else:
            acc["empty_batches"][h] += 1

    acc["spot_effective_weight_sum"] += float(losses.get("spot_effective_weight_sum", 0.0))


def finalize_accounting(acc: Dict[str, Any]) -> Dict[str, Any]:
    n = max(1, acc["examples_processed"])
    out = dict(acc)
    out["loss_mean_per_head"] = {}
    for h, s in acc["loss_sum"].items():
        denom = n
        if h == "next_sector":
            denom = max(1, acc["supervised_rows"]["next_sector"])
        if h == "spot":
            denom = max(1, acc["supervised_rows"]["spot"])
        out["loss_mean_per_head"][h] = s / denom
    out["supervised_fraction"] = {h: C.frac(v, n) for h, v in acc["supervised_rows"].items()}
    out["spot_effective_weight_mean"] = acc["spot_effective_weight_sum"] / max(
        1, acc["supervised_rows"]["spot"]
    )
    return out


# ---------------------------------------------------------------- benchmark


def stage_benchmark() -> Dict[str, Any]:
    C.set_threads(C.NUM_THREADS)
    data = SplitData("train")
    mb = mask_builder()
    model = build_model(C.SEEDS[0])
    loss_fn = build_loss()

    rng = np.random.default_rng(2_108)
    probe = rng.choice(data.n, size=min(BENCH_BATCHES * 64, data.n), replace=False)

    t0 = time.time()
    batches = 0
    for bi in range(BENCH_BATCHES):
        idx = probe[bi * 64 : (bi + 1) * 64]
        if idx.size == 0:
            break
        inp = data.inputs(idx)
        team = data.L["team"][idx].astype(np.int64)
        cand = torch.from_numpy(mb.build(team))
        out = model(
            inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
            cand, inp["team_idx"], inp["role_idx"], inp["stage_idx"],
        )
        tg = data.targets(idx)
        loss = loss_fn(out, tg, candidate_mask=cand)
        if not torch.isfinite(loss["loss_total"]):
            raise SystemExit("ABORT: loss nao finita no benchmark")
        loss["loss_total"].backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), C.TRAINING_CONFIG["gradient_clip_norm"])
        batches += 1
    elapsed = time.time() - t0
    samples = batches * 64
    ms_per_batch = 1000.0 * elapsed / batches
    samples_per_s = samples / elapsed

    train_rows = data.n
    batches_per_epoch = math.ceil(train_rows / 64)
    epoch_sec = batches_per_epoch * (elapsed / batches)
    val_rows = SplitData("validation").n
    val_sec = math.ceil(val_rows / 256) * (ms_per_batch * 0.12 / 1000.0)
    total_h = (epoch_sec * C.TRAINING_CONFIG["max_epochs"] + val_sec * C.TRAINING_CONFIG["max_epochs"]) * len(C.SEEDS) / 3600.0

    pre = {
        "artifact": "compute_preflight",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "torch_version": torch.__version__,
        "torch_num_threads": torch.get_num_threads(),
        "amp": "PROHIBITED_ON_THIS_HOST",
        "dtype": "float32",
        "batch_size": 64,
        "batches_measured": int(batches),
        "samples_measured": int(samples),
        "elapsed_seconds": elapsed,
        "ms_per_batch": ms_per_batch,
        "samples_per_second": samples_per_s,
        "train_rows": int(train_rows),
        "batches_per_epoch": int(batches_per_epoch),
        "estimated_epoch_minutes": epoch_sec / 60.0,
        "estimated_validation_minutes": val_sec / 60.0,
        "seeds": C.SEEDS,
        "max_epochs": C.TRAINING_CONFIG["max_epochs"],
        "estimated_total_hours": total_h,
        "compute_budget_hours": C.COMPUTE_BUDGET_HOURS,
        "budget_ok": total_h <= C.COMPUTE_BUDGET_HOURS,
        "abort_code": "POSITIONING_V3_COMPUTE_BUDGET_EXCEEDED",
    }
    sha = C.json_dump(RUN / "compute_preflight.json", pre)
    C.Ledger().append(
        phase="TRAIN", step="benchmark",
        gates={"budget_ok": pre["budget_ok"], "estimated_total_hours": total_h},
        decision="PROCEED" if pre["budget_ok"] else "ABORT",
        outputs={"compute_preflight": sha}, next_action="train_3_seeds",
    )
    print(
        f"[benchmark] {ms_per_batch:.1f} ms/lote | {samples_per_s:.1f} amostras/s | "
        f"epoca {epoch_sec/60:.1f} min | total estimado {total_h:.1f} h | budget_ok={pre['budget_ok']}"
    )
    if not pre["budget_ok"]:
        st = C.State()
        st.fail_gate("POSITIONING_V3_COMPUTE_BUDGET_EXCEEDED", {"estimated_total_hours": total_h})
        st.set(status="STOPPED_YELLOW", next_step_authorized=False, stop_reason="POSITIONING_V3_COMPUTE_BUDGET_EXCEEDED")
        st.save()
        raise SystemExit("ABORT POSITIONING_V3_COMPUTE_BUDGET_EXCEEDED")
    return pre


# ---------------------------------------------------------------- treino de uma seed


def seed_dir(seed: int) -> Path:
    return RUN / f"seed_{seed}"


def train_seed(
    seed: int,
    data_train: SplitData,
    data_val: SplitData,
    mb: CandidateMaskBuilder,
    eval_ctx: Dict[str, Any],
    resume: bool = True,
) -> Dict[str, Any]:
    sd = seed_dir(seed)
    sd.mkdir(parents=True, exist_ok=True)
    state_path = sd / "training_state.json"
    best_path = sd / "best_checkpoint.pt"
    last_path = sd / "last_checkpoint.pt"

    cfg = C.TRAINING_CONFIG
    model = build_model(seed)
    loss_fn = build_loss()
    opt = torch.optim.AdamW(model.parameters(), lr=cfg["learning_rate"], weight_decay=cfg["weight_decay"])

    steps_per_epoch = math.ceil(data_train.n / cfg["batch_size"])
    total_steps = steps_per_epoch * cfg["max_epochs"]
    sched = torch.optim.lr_scheduler.LambdaLR(opt, lr_lambda_factory(total_steps, cfg["warmup_ratio"]))

    start_epoch = 0
    best = {"composite": -1.0, "epoch": -1}
    history: List[Dict[str, Any]] = []
    elapsed_prior = 0.0

    if resume and state_path.exists() and last_path.exists():
        stt = C.json_load(state_path)
        ck = torch.load(last_path, map_location="cpu", weights_only=False)
        model.load_state_dict(ck["model"])
        opt.load_state_dict(ck["optimizer"])
        sched.load_state_dict(ck["scheduler"])
        start_epoch = int(stt["epochs_completed"])
        best = stt.get("best", best)
        history = stt.get("history", [])
        elapsed_prior = float(stt.get("elapsed_seconds", 0.0))
        if best_path.exists():
            print(f"[seed {seed}] retomando da epoca {start_epoch}, best={best}")
        else:
            best = {"composite": -1.0, "epoch": -1}

    log_path = sd / "training_log.txt"
    log_fh = open(log_path, "a", encoding="utf-8", newline="\n")

    def log(msg: str) -> None:
        print(msg)
        log_fh.write(msg + "\n")
        log_fh.flush()
        os.fsync(log_fh.fileno())

    log(f"=== SEED {seed} epoch_start={start_epoch} steps_per_epoch={steps_per_epoch} ===")
    t_seed = time.time()

    for epoch in range(start_epoch, cfg["max_epochs"]):
        model.train()
        acc = epoch_accounting_template()
        t0 = time.time()

        for bi, idx in enumerate(iter_batches(data_train.n, cfg["batch_size"], seed, epoch)):
            inp = data_train.inputs(idx)
            team = data_train.L["team"][idx].astype(np.int64)
            cand_np = mb.build(team)
            cand = torch.from_numpy(cand_np)
            out = model(
                inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
                cand, inp["team_idx"], inp["role_idx"], inp["stage_idx"],
            )
            tg = data_train.targets(idx)
            losses = loss_fn(out, tg, candidate_mask=cand)
            if not torch.isfinite(losses["loss_total"]):
                acc["nonfinite_batches"] += 1
                opt.zero_grad(set_to_none=True)
                continue
            opt.zero_grad(set_to_none=True)
            losses["loss_total"].backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), cfg["gradient_clip_norm"])
            opt.step()
            sched.step()
            accumulate_accounting(acc, tg, losses, int(idx.size))

            if (bi + 1) % 500 == 0:
                log(
                    f"[seed {seed}][ep {epoch+1}] {bi+1}/{steps_per_epoch} "
                    f"loss={float(losses['loss_total'].item()):.4f} "
                    f"({(time.time()-t0)/60:.1f} min)"
                )

        train_sec = time.time() - t0
        accf = finalize_accounting(acc)

        # ---------------- validacao (selecao) ----------------
        t1 = time.time()
        preds_val = E.collect(model, data_val, mb, batch_size=256)
        val_metrics = E.evaluate_predictions(
            preds_val, eval_ctx["cat"], eval_ctx["required_idx"], eval_ctx["canary_idx"], with_calibration=True
        )
        val_sec = time.time() - t1

        gates = {
            "masked_decoded_side_invalid_rate_zero": val_metrics["structural"]["masked_decoded_side_invalid_rate"]["value"]["numerator"] == 0,
            "decoded_joint_sector_spot_mismatch_zero": val_metrics["structural"]["decoded_joint_sector_spot_mismatch"]["value"]["numerator"] == 0,
            "nonfinite_batches_zero": acc["nonfinite_batches"] == 0,
        }
        composite = val_metrics["composite"]["value"]
        nan_inf = not np.isfinite(composite)

        rec = {
            "epoch": epoch + 1,
            "train_seconds": train_sec,
            "validation_seconds": val_sec,
            "accounting": accf,
            "gates": gates,
            "composite": composite,
            "composite_terms": val_metrics["composite"]["terms"],
            "state_macro_f1": val_metrics["heads"]["state"]["macro_f1"],
            "sector_macro_f1": val_metrics["heads"]["next_sector"]["macro_f1"],
            "spot_macro_f1_decoded": val_metrics["heads"]["spot_decoded"]["macro_f1"],
            "spot_mrr_decoded": val_metrics["spot_rank_decoded"].get("mrr"),
            "spot_top1_decoded": val_metrics["spot_rank_decoded"].get("top1"),
            "raw_independent_sector_spot_mismatch": val_metrics["structural"]["raw_independent_sector_spot_mismatch"],
            "masked_decoded_side_invalid_rate": val_metrics["structural"]["masked_decoded_side_invalid_rate"]["value"],
            "neural_no_valid_candidate": val_metrics["structural"]["neural_no_valid_candidate"]["count"],
            "lr_last": float(sched.get_last_lr()[0]),
            "nan_inf": bool(nan_inf),
        }
        history.append(rec)
        improved = False
        if all(gates.values()) and not nan_inf and composite > best["composite"]:
            best = {"composite": float(composite), "epoch": epoch + 1}
            torch.save(
                {
                    "model": model.state_dict(),
                    "seed": seed,
                    "epoch": epoch + 1,
                    "composite": float(composite),
                    "config": cfg,
                    "class_order": eval_ctx["cat"]["ids"],
                },
                best_path,
            )
            improved = True

        elapsed_total = elapsed_prior + (time.time() - t_seed)
        torch.save(
            {"model": model.state_dict(), "optimizer": opt.state_dict(), "scheduler": sched.state_dict(), "epoch": epoch + 1},
            last_path,
        )
        stt = {
            "seed": seed,
            "epochs_completed": epoch + 1,
            "best": best,
            "elapsed_seconds": elapsed_total,
            "history": history,
        }
        C.json_dump(state_path, stt)

        with open(sd / "metrics_validation.jsonl", "a", encoding="utf-8") as f:
            f.write(json.dumps(rec, ensure_ascii=False) + "\n")
        with open(sd / "metrics_train.jsonl", "a", encoding="utf-8") as f:
            f.write(json.dumps({"epoch": epoch + 1, "accounting": accf, "train_seconds": train_sec}, ensure_ascii=False) + "\n")

        log(
            f"[seed {seed}][ep {epoch+1}/{cfg['max_epochs']}] "
            f"loss={accf['loss_mean_per_head']} composite={composite:.4f} "
            f"spotF1={val_metrics['heads']['spot_decoded']['macro_f1']['value']} "
            f"mrr={val_metrics['spot_rank_decoded'].get('mrr')} "
            f"train={train_sec/60:.1f}min val={val_sec/60:.1f}min "
            f"gates={gates}{' *BEST*' if improved else ''}"
        )

        if not all(gates.values()):
            log(f"[seed {seed}] GATE DURO FALHOU na epoca {epoch+1}: {gates}")
            st = C.State()
            st.fail_gate("POSITIONING_V3_EPOCH_GATE_FAILED", {"seed": seed, "epoch": epoch + 1, "gates": gates})
            st.set(status="STOPPED_RED", next_step_authorized=False, stop_reason="POSITIONING_V3_EPOCH_GATE_FAILED")
            st.save()
            log_fh.close()
            raise SystemExit("ABORT POSITIONING_V3_EPOCH_GATE_FAILED")

        # early stopping natural
        if best["epoch"] > 0 and (epoch + 1) - best["epoch"] >= cfg["early_stopping_patience"]:
            log(f"[seed {seed}] early stopping em {epoch+1} (best={best})")
            break

    elapsed_total = elapsed_prior + (time.time() - t_seed)
    log_fh.close()

    manifest = {
        "artifact": "seed_manifest",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "seed": seed,
        "epochs_completed": len(history),
        "best": best,
        "elapsed_seconds": elapsed_total,
        "best_checkpoint": {
            "path": C.rel(best_path),
            "sha256": C.sha256_file(best_path) if best_path.exists() else None,
        },
        "last_checkpoint": {"path": C.rel(last_path), "sha256": C.sha256_file(last_path)},
        "training_configuration": cfg,
        "training_log": {"path": C.rel(log_path), "sha256": C.sha256_file(log_path)},
        "history": history,
    }
    sha = C.json_dump(sd / "seed_manifest.json", manifest)
    manifest["sha256"] = sha
    return manifest


# ---------------------------------------------------------------- main


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", default="train", choices=["benchmark", "train", "all"])
    ap.add_argument("--seeds", nargs="*", type=int, default=C.SEEDS)
    ap.add_argument("--resume", action="store_true")
    args = ap.parse_args()

    C.set_threads(C.NUM_THREADS)
    RUN.mkdir(parents=True, exist_ok=True)
    st = C.State()
    st.set(phase="TRAIN", status="RUNNING", current_step=args.stage)
    st.save()

    if args.stage in ("benchmark", "all"):
        stage_benchmark()
        st = C.State()
        st.complete("benchmark", {"compute_preflight.json": C.sha256_file(RUN / "compute_preflight.json")})

    if args.stage == "benchmark":
        return 0

    data_train = SplitData("train")
    data_val = SplitData("validation")
    mb = mask_builder()
    eval_ctx = E.load_eval_context()

    # guarda de populacao: nunca restringir ao subconjunto supervisionado de spot
    assert data_train.n == 843_762, f"populacao de treino inesperada: {data_train.n}"
    assert int(data_train.L["spot_mask"].sum()) == 51_598, "spot supervisionado inesperado"

    manifests = {}
    t_all = time.time()
    for seed in args.seeds:
        manifests[seed] = train_seed(seed, data_train, data_val, mb, eval_ctx, resume=args.resume)
        C.Ledger().append(
            phase="TRAIN", step=f"seed_{seed}",
            gates={"best_composite": manifests[seed]["best"]["composite"]},
            decision="PROCEED",
            outputs={"seed_manifest": manifests[seed]["sha256"]},
            next_action=f"seed_{args.seeds[args.seeds.index(seed)+1]}" if seed != args.seeds[-1] else "validation_comparison",
        )

    total_h = (time.time() - t_all) / 3600.0
    st = C.State()
    st.complete("train_3_seeds", {f"seed_{s}/seed_manifest.json": m["sha256"] for s, m in manifests.items()})
    st.set(training_wall_clock_hours=total_h, status="TRAIN_DONE")
    st.save()
    print(f"[train] concluido em {total_h:.2f} h")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
