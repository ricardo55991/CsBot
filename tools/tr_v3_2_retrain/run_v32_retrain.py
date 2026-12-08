"""Orquestrador CLI das Fases A-H da Macrofase 2B.10.23 (Retreino Positioning V3.2 TR)."""

from __future__ import annotations

import argparse
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import json_load, write_json_atomic
from tools.tr_v3_2_dataset import resolve_v32_root, utc_now_iso
from . import (
    MARCO,
    REPO_V32_RETRAIN_DIR,
    VERDICT_FAILED,
    VERDICT_ONNX_PARITY_FAILED,
    resolve_v32_corpus_root,
)
from .test_export_parity_replay_v32 import (
    run_phase_e_test_once,
    run_phase_f_export_onnx,
    run_phase_g_pytorch_onnx_parity,
    run_phase_h_offline_replay,
)
from .train_v32 import run_phase_a_pretrain_check, run_phases_b_c_d


def run_fases_a_through_h(
    *,
    v32_root: Path | None = None,
    corpus_root: Path | None = None,
    art_dir: Path | None = None,
    ablation_epochs: int = 4,
    ablation_steps: int = 200,
    seed_epochs: int = 6,
    seed_steps: int = 300,
    batch_size: int = 128,
) -> dict[str, Any]:
    ad = (art_dir or REPO_V32_RETRAIN_DIR).resolve()
    ad.mkdir(parents=True, exist_ok=True)
    v32_r = resolve_v32_root(v32_root)
    corp_r = resolve_v32_corpus_root(corpus_root)

    run_phase_a_pretrain_check(ad, v32_r, corp_r)
    run_phases_b_c_d(
        ad,
        v32_r,
        corp_r,
        ablation_epochs=ablation_epochs,
        ablation_steps=ablation_steps,
        seed_epochs=seed_epochs,
        seed_steps=seed_steps,
        batch_size=batch_size,
    )
    test_res = run_phase_e_test_once(ad, v32_r, corp_r)
    if not bool(test_res.get("passed")):
        dec = {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "verdict": VERDICT_FAILED,
            "stopped_at_phase": "FASE_E_TEST",
            "test_eval_count": int(test_res.get("test_eval_count", 1)),
            "criteria": test_res.get("criteria"),
            "unknown_count": 0,
        }
        write_json_atomic(ad / "decision.json", dec)
        print(f"[2B.10.23] PARADA NA FASE E: verdict={VERDICT_FAILED}", flush=True)
        return dec

    run_phase_f_export_onnx(ad, v32_r, corp_r)
    par = run_phase_g_pytorch_onnx_parity(ad, v32_r, corp_r)
    if not bool(par.get("all_passed")):
        dec = {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "verdict": VERDICT_ONNX_PARITY_FAILED,
            "stopped_at_phase": "FASE_G_PARITY",
            "test_eval_count": int(test_res.get("test_eval_count", 1)),
            "unknown_count": 0,
        }
        write_json_atomic(ad / "decision.json", dec)
        print(f"[2B.10.23] PARADA NA FASE G: verdict={VERDICT_ONNX_PARITY_FAILED}", flush=True)
        return dec

    rep = run_phase_h_offline_replay(ad, v32_r)
    print(f"[2B.10.23] FASES A-H CONCLUIDAS COM SUCESSO (replay all_passed={rep['all_passed']})", flush=True)
    return rep


def main() -> None:
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.23 V3.2 Retrain (Fases A-H)")
    parser.add_argument("--v32-root", default=None)
    parser.add_argument("--corpus-root", default=None)
    parser.add_argument("--ablation-epochs", type=int, default=4)
    parser.add_argument("--ablation-steps", type=int, default=200)
    parser.add_argument("--seed-epochs", type=int, default=6)
    parser.add_argument("--seed-steps", type=int, default=300)
    parser.add_argument("--batch-size", type=int, default=128)
    parser.add_argument("--from-phase-f", action="store_true")
    args = parser.parse_args()

    if args.from_phase_f:
        ad = REPO_V32_RETRAIN_DIR.resolve()
        v32_r = resolve_v32_root(args.v32_root)
        corp_r = resolve_v32_corpus_root(args.corpus_root)
        t_res = json_load(ad / "test_result.json")
        if int(t_res.get("test_eval_count", 0)) != 1 or not bool(t_res.get("passed")):
            raise RuntimeError("ABORT_FROM_PHASE_F: test_result.json invalido ou test_eval_count != 1")
        run_phase_f_export_onnx(ad, v32_r, corp_r)
        par = run_phase_g_pytorch_onnx_parity(ad, v32_r, corp_r)
        if not bool(par.get("all_passed")):
            dec = {
                "marco": MARCO,
                "generated_at_utc": utc_now_iso(),
                "review_label": "AGENT_REVIEWED",
                "verdict": VERDICT_ONNX_PARITY_FAILED,
                "stopped_at_phase": "FASE_G_PARITY",
                "test_eval_count": int(t_res.get("test_eval_count", 1)),
                "unknown_count": 0,
            }
            write_json_atomic(ad / "decision.json", dec)
            print(f"[2B.10.23] PARADA NA FASE G: verdict={VERDICT_ONNX_PARITY_FAILED}", flush=True)
            return
        rep = run_phase_h_offline_replay(ad, v32_r)
        print(f"[2B.10.23] FASES F-H CONCLUIDAS COM SUCESSO (replay all_passed={rep['all_passed']})", flush=True)
        return

    run_fases_a_through_h(
        v32_root=args.v32_root,
        corpus_root=args.corpus_root,
        ablation_epochs=args.ablation_epochs,
        ablation_steps=args.ablation_steps,
        seed_epochs=args.seed_epochs,
        seed_steps=args.seed_steps,
        batch_size=args.batch_size,
    )


if __name__ == "__main__":
    main()
