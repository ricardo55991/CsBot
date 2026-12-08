"""
MARCO 2B.10.8 - Selecao de checkpoint por validation + comparacao com baseline V2.

Regras:
  - selecao usa APENAS validation e o composite congelado (nunca loss global, nunca test)
  - congela seed/epoca/checkpoint/config antes de qualquer acesso ao test
  - baseline V2: adaptadores separados (10 entradas), dois modos de flags
  - spot V2 = BASELINE_SPOT_NOT_SEMANTICALLY_COMPARABLE (nunca usado para alegar melhoria/regressao)

Uso:
  python tools/phase3a_training/select_and_baseline_2b108.py
"""

from __future__ import annotations

import sys

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import argparse
import json
from pathlib import Path
from typing import Any, Dict, List, Optional

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
import v3_metrics_2b108 as M  # noqa: E402
from evaluate_v3_2b108 import load_model_from_checkpoint  # noqa: E402
from train_v3_2b108 import mask_builder  # noqa: E402
from v3_data_2b108 import CandidateMaskBuilder, SplitData  # noqa: E402

V2_INPUT_NAMES = [
    "self_history",
    "teammates",
    "temporal_mask",
    "teammate_mask",
    "candidate_mask",
    "objective_eligible",
    "retake_eligible",
    "team_idx",
    "role_idx",
    "stage_idx",
]
V2_OUTPUT_NAMES = [
    "final_state_logits",
    "final_state_id",
    "sector_transition_logits",
    "sector_transition_id",
    "next_sector_logits",
    "next_sector_id",
    "spot_logits",
    "selected_spot_id",
    "transition_logits",
    "transition_id",
    "exit_trigger_logits",
    "exit_trigger_id",
    "confidence_by_head",
]


# ---------------------------------------------------------------- selecao


def stage_selection() -> Dict[str, Any]:
    rows: List[Dict[str, Any]] = []
    for seed in C.SEEDS:
        mpath = C.RUN_DIR / f"seed_{seed}" / "seed_manifest.json"
        if not mpath.exists():
            rows.append({"seed": seed, "status": "MISSING"})
            continue
        man = C.json_load(mpath)
        hist = man["history"]
        best_epoch = man["best"]["epoch"]
        rec = next((h for h in hist if h["epoch"] == best_epoch), None)
        rows.append(
            {
                "seed": seed,
                "status": "OK",
                "epochs_completed": man["epochs_completed"],
                "best_epoch": best_epoch,
                "best_composite": man["best"]["composite"],
                "best_checkpoint": man["best_checkpoint"],
                "elapsed_hours": man["elapsed_seconds"] / 3600.0,
                "validation_terms": rec["composite_terms"] if rec else None,
                "gates_all_epochs_pass": all(all(h["gates"].values()) for h in hist),
                "history_composite": [h["composite"] for h in hist],
            }
        )

    ok = [r for r in rows if r.get("status") == "OK" and r.get("best_checkpoint", {}).get("sha256")]
    comp = {
        "artifact": "validation_comparison",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "selection_split": "validation",
        "test_used_for_selection": False,
        "metric": "spot_target_v3_composite (congelado)",
        "weights": C.COMPOSITE_WEIGHTS,
        "candidates": rows,
    }
    sha = C.json_dump(C.RUN_DIR / "validation_comparison.json", comp)

    if not ok:
        verdict = "POSITIONING_V3_NO_VALID_CHECKPOINT"
        sel = {
            "artifact": "selected_checkpoint",
            "marco": C.MARCO,
            "nature": "REAL",
            "review_label": C.REVIEW_LABEL,
            "generated_at_utc": C.utcnow(),
            "verdict": verdict,
            "selected": False,
            "reason": "nenhuma seed produziu checkpoint valido sob os gates congelados",
        }
        sel_sha = C.json_dump(C.RUN_DIR / "selected_checkpoint.json", sel)
        st = C.State()
        st.fail_gate(verdict, {"candidates": rows})
        st.set(status="STOPPED_RED", next_step_authorized=False, stop_reason=verdict)
        st.complete("selection", {"validation_comparison.json": sha, "selected_checkpoint.json": sel_sha})
        C.Ledger().append(
            phase="SELECT", step="selection", gates={"valid_checkpoint": False},
            decision="ABORT", outputs={"selected_checkpoint": sel_sha}, next_action="PARAR",
        )
        print(f"[select] ABORT {verdict}")
        return {"verdict": verdict, "selected": False}

    best = max(ok, key=lambda r: r["best_composite"])
    ck_path = C.REPO / best["best_checkpoint"]["path"]
    ck_sha = C.sha256_file(ck_path)
    if ck_sha != best["best_checkpoint"]["sha256"]:
        raise SystemExit("ABORT: hash do checkpoint selecionado diverge do manifesto")

    sel = {
        "artifact": "selected_checkpoint",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "verdict": "POSITIONING_V3_CHECKPOINT_SELECTED",
        "selected": True,
        "seed": best["seed"],
        "epoch": best["best_epoch"],
        "composite_validation": best["best_composite"],
        "checkpoint": {"path": C.rel(ck_path), "sha256": ck_sha},
        "config_sha256": C.sha256_file(C.RUN_DIR / "class_weights.json"),
        "dataset_contract_sha256": C.sha256_file(C.RUN_DIR / "dataset_contract.json"),
        "checkpoint_selected_before_test": True,
        "test_used_for_selection": False,
        "frozen": {
            "training_configuration": C.TRAINING_CONFIG,
            "composite_weights": C.COMPOSITE_WEIGHTS,
            "class_order_sha256": C.sha256_file(C.CATALOG_PATH),
        },
    }
    sel_sha = C.json_dump(C.RUN_DIR / "selected_checkpoint.json", sel)

    st = C.State()
    st.set(
        selected_seed=best["seed"],
        selected_epoch=best["best_epoch"],
        selected_checkpoint_sha256=ck_sha,
        checkpoint_selected_before_test=True,
        status="CHECKPOINT_FROZEN",
    )
    st.complete(
        "selection",
        {"validation_comparison.json": sha, "selected_checkpoint.json": sel_sha},
    )
    C.Ledger().append(
        phase="SELECT", step="selection",
        gates={"valid_checkpoint": True, "composite": best["best_composite"]},
        decision="PROCEED", outputs={"selected_checkpoint": sel_sha, "checkpoint_sha256": ck_sha},
        next_action="baseline_comparison",
    )
    print(f"[select] seed={best['seed']} epoch={best['best_epoch']} composite={best['best_composite']:.4f}")
    return sel


# ---------------------------------------------------------------- baseline V2


def _v2_inputs(
    preds_inputs: Dict[str, np.ndarray],
    mode: str,
    state: np.ndarray,
) -> Dict[str, np.ndarray]:
    out = {
        "self_history": preds_inputs["self_history"].astype(np.float32),
        "teammates": preds_inputs["teammates"].astype(np.float32),
        "temporal_mask": preds_inputs["temporal_mask"].astype(np.float32),
        "teammate_mask": preds_inputs["teammate_mask"].astype(np.float32),
        "candidate_mask": preds_inputs["candidate_mask"].astype(bool),
        "team_idx": preds_inputs["team_idx"].astype(np.int64),
        "role_idx": preds_inputs["role_idx"].astype(np.int64),
        "stage_idx": preds_inputs["stage_idx"].astype(np.int64),
    }
    if mode == "STRICT_NO_ELIGIBILITY_FLAGS":
        out["objective_eligible"] = np.zeros(state.shape[0], dtype=bool)
        out["retake_eligible"] = np.zeros(state.shape[0], dtype=bool)
    elif mode == "ORACLE_FLAGS_DIAGNOSTIC":
        # O dataset nao carrega a coluna objective_event no cache de labels.
        # O oraculo diagnostico e derivado do label supervisionado de state:
        #   objective_eligible = (state == OBJECTIVE)
        #   retake_eligible    = (state == RETAKE)
        # Declarado como ORACLE_DERIVED_FROM_LABEL; nunca e feature de runtime.
        out["objective_eligible"] = state == C.STATE_MAP["OBJECTIVE"]
        out["retake_eligible"] = state == C.STATE_MAP["RETAKE"]
    else:
        raise SystemExit(f"modo invalido: {mode}")
    return out


def stage_baseline(sel: Dict[str, Any]) -> Dict[str, Any]:
    import onnxruntime as ort

    # integridade do V2 (nunca sobrescrito)
    v2_now = C.sha256_file(C.ONNX_V2)
    v2d_now = C.sha256_file(C.ONNX_V2_DATA)
    if v2_now != C.ONNX_V2_SHA256 or v2d_now != C.ONNX_V2_DATA_SHA256:
        raise SystemExit("ABORT: ONNX V2 alterado")

    data = SplitData("validation")
    mb = mask_builder()
    ctx = E.load_eval_context()

    # inputs por lote (tambem reutilizados para a mesma populacao do V3)
    n = data.n
    bs = 512
    collected: Dict[str, List[np.ndarray]] = {}

    def push(k, v):
        collected.setdefault(k, []).append(v)

    for s in range(0, n, bs):
        idx = np.arange(s, min(n, s + bs))
        hist, tm, tmask = data.windows(idx)
        team = data.L["team"][idx].astype(np.int64)
        cand = mb.build(team)
        push("self_history", hist)
        push("teammates", tm)
        push("temporal_mask", tmask)
        push("teammate_mask", np.repeat(tmask[:, :, None], 4, axis=2))
        push("candidate_mask", cand)
        push("team_idx", data.L["team"][idx])
        push("role_idx", data.L["role_idx"][idx])
        push("stage_idx", data.L["stage_idx"][idx])
        push("state", data.L["state"][idx])

    inputs_all = {k: np.concatenate(v, axis=0) for k, v in collected.items()}
    state = inputs_all.pop("state")
    y_spot = data.L["spot"].astype(np.int64)
    spot_rows = data.L["spot_mask"] > 0.5
    ns_rows = data.L["next_sector_mask"] > 0.5
    y_ns = data.L["next_sector"].astype(np.int64)
    y_state = state.astype(np.int64)

    sess_opts = ort.SessionOptions()
    sess_opts.intra_op_num_threads = C.NUM_THREADS
    sess = ort.InferenceSession(str(C.ONNX_V2), sess_opts, providers=["CPUExecutionProvider"])

    modes: Dict[str, Any] = {}
    for mode in ["STRICT_NO_ELIGIBILITY_FLAGS", "ORACLE_FLAGS_DIAGNOSTIC"]:
        feed = _v2_inputs(inputs_all, mode, state)
        outs: Dict[str, List[np.ndarray]] = {}
        for s in range(0, n, bs):
            e = min(n, s + bs)
            batch = {k: v[s:e] for k, v in feed.items()}
            res = sess.run(V2_OUTPUT_NAMES, batch)
            for name, arr in zip(V2_OUTPUT_NAMES, res):
                outs.setdefault(name, []).append(arr)
        o = {k: np.concatenate(v, axis=0) for k, v in outs.items()}

        # state: namespace comparavel 0..5. Linhas com state fora do namespace V2 (SAVE)
        # nao entram na matriz 6x6; a contagem e reportada explicitamente.
        p_state6 = np.argmax(o["final_state_logits"], axis=1)
        outside_v2 = int((y_state >= len(C.STATE_NAMES_V2)).sum())
        state_block = M.classification_block(
            y_state, p_state6, o["final_state_logits"], 6, C.STATE_NAMES_V2
        )
        # next_sector nas mesmas linhas supervisionadas
        p_ns = np.argmax(o["next_sector_logits"], axis=1)
        sector_block = M.classification_block(
            y_ns[ns_rows], p_ns[ns_rows], o["next_sector_logits"][ns_rows], 5, C.NEXT_SECTOR_NAMES
        )
        # spot: medido apenas como referencia historica (semantica diferente)
        spot_block = M.classification_block(
            y_spot[spot_rows], np.argmax(o["spot_logits"], axis=1)[spot_rows],
            o["spot_logits"][spot_rows], 53, ctx["cat"]["ids"],
        )
        sel_v2 = o["selected_spot_id"].astype(np.int64)
        side_ok = np.where(
            data.L["team"] == 0,
            np.array([sd in ("CT", "ANY") for sd in ctx["cat"]["sides"]])[sel_v2],
            np.array([sd in ("TR", "ANY") for sd in ctx["cat"]["sides"]])[sel_v2],
        )
        modes[mode] = {
            "state": state_block,
            "sector": sector_block,
            "spot_reference_only": spot_block,
            "side_valid_rate": C.frac(int(side_ok.sum()), int(n)),
            "rows_outside_v2_state_namespace": C.frac(outside_v2, int(n)),
            "v2_state_namespace_note": (
                "linhas com state=SAVE (fora do namespace V2 de 6 classes) nao entram na matriz 6x6; "
                "contagem reportada em rows_outside_v2_state_namespace"
            ),
            "eligibility_flags": "STRICT=todos false; ORACLE=derivado do label de state (objective/retake)",
        }

    state_f1 = {m: v["state"]["macro_f1"]["value"] for m, v in modes.items()}
    sector_f1 = {m: v["sector"]["macro_f1"]["value"] for m, v in modes.items()}
    best_state = max((v for v in state_f1.values() if v is not None), default=None)
    best_sector = max((v for v in sector_f1.values() if v is not None), default=None)

    art = {
        "artifact": "baseline_comparison",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "evaluated_on": "mesmas linhas de validation do V3",
        "rows": int(n),
        "same_rows": True,
        "same_effective_masks": True,
        "v2_onnx": {"path": C.rel(C.ONNX_V2), "sha256": v2_now},
        "v2_onnx_data": {"path": C.rel(C.ONNX_V2_DATA), "sha256": v2d_now},
        "v2_adapter": {
            "inputs": V2_INPUT_NAMES,
            "outputs": V2_OUTPUT_NAMES,
            "team_idx_map": C.TEAM_MAP,
            "role_idx_map": C.ROLE_MAP,
            "stage_idx_map": C.STAGE_MAP,
            "modes": list(modes.keys()),
        },
        "spot_comparability": {
            "verdict": "BASELINE_SPOT_NOT_SEMANTICALLY_COMPARABLE",
            "reason": (
                "alvo de spot do V2 = CandidateSpotId (spot mais proximo da posicao atual); "
                "alvo do V3 = NextTacticalSpotIndex (spot tatico futuro, horizonte 8 s). "
                "populacao e semantica de label distintas; metricas de spot do V2 sao referencia historica"
            ),
            "used_for_improvement_or_regression": False,
        },
        "modes": modes,
        "reference_for_gate": {
            "state_macro_f1": best_state,
            "sector_macro_f1": best_sector,
            "rule": "maior valor entre os modos (criterio mais duro para o V3)",
        },
        "state_namespace": {
            "v3": C.STATE_NAMES,
            "v2": C.STATE_NAMES_V2,
            "mapping": "prefixo exato 0..5; SAVE (indice 6) conta como erro no namespace V2",
        },
    }
    sha = C.json_dump(C.RUN_DIR / "baseline_comparison.json", art)
    C.State().complete("baseline_comparison", {"baseline_comparison.json": sha})
    C.Ledger().append(
        phase="SELECT", step="baseline_comparison",
        gates={"v2_sha_unchanged": True, "spot_comparable": False},
        decision="PROCEED", outputs={"baseline_comparison": sha}, next_action="v3_vs_v2",
    )
    print(f"[baseline] state_f1={state_f1} sector_f1={sector_f1}")
    return art


# ---------------------------------------------------------------- comparacao final de gates


def stage_compare(sel: Dict[str, Any], baseline: Dict[str, Any]) -> Dict[str, Any]:
    vm = C.json_load(C.RUN_DIR / "metrics_validation.json")
    ref_state = baseline["reference_for_gate"]["state_macro_f1"]
    ref_sector = baseline["reference_for_gate"]["sector_macro_f1"]

    v3_state = vm["heads"]["state"]["macro_f1"]["value"]
    v3_sector = vm["heads"]["next_sector"]["macro_f1"]["value"]

    def delta(new, old):
        if new is None or old is None:
            return None
        return (float(new) - float(old)) * 100.0

    d_state = delta(v3_state, ref_state)
    d_sector = delta(v3_sector, ref_sector)

    effective_v3 = vm["heads"]["spot_decoded"]["effective_predicted_classes"]
    v2_eff = baseline["modes"]["STRICT_NO_ELIGIBILITY_FLAGS"]["state"]["effective_predicted_classes"]

    gates = {
        "G1_masked_decoded_side_invalid_rate_zero": vm["structural"]["masked_decoded_side_invalid_rate"]["value"]["numerator"] == 0,
        "G2_decoded_joint_sector_spot_mismatch_zero": vm["structural"]["decoded_joint_sector_spot_mismatch"]["value"]["numerator"] == 0,
        "G3_no_nan_inf": bool(np.isfinite(vm["composite"]["value"])),
        "G4_state_no_material_regression": (d_state is not None and d_state >= -C.MATERIAL_REGRESSION_PP),
        "G5_sector_no_material_regression": (d_sector is not None and d_sector >= -C.MATERIAL_REGRESSION_PP),
        "G6_spot_comparison_not_applicable": True,
    }

    # Diversidade NAO e gate: o contrato do marco exige reporte obrigatorio, nao limiar.
    # Comparar `distinct_predicted` de spot (53 classes) com o de state do V2 (6 classes)
    # seria uma comparacao invalida; os dois numeros sao apenas reportados lado a lado.
    reported_diversity = {
        "v3_spot_decoded_distinct_predicted": effective_v3.get("distinct_predicted"),
        "v3_spot_decoded_effective_classes": effective_v3.get("entropy_effective"),
        "v3_required_class_recall": vm["required_class_recall"].get("value"),
        "v3_authoritative_mask_recall": vm["authoritative_mask_recall"].get("value"),
        "v2_state_distinct_predicted": v2_eff.get("distinct_predicted"),
        "v2_state_effective_classes": v2_eff.get("entropy_effective"),
        "note": (
            "diversidade do V2 e medida em state (6 classes) e do V3 em spot decodificado (53 classes): "
            "semantica distinta, sem gate e sem inferencia de melhoria/regressao"
        ),
        "gate": False,
    }

    failed = [k for k, v in gates.items() if not v]
    if not (gates["G4_state_no_material_regression"] and gates["G5_sector_no_material_regression"]):
        verdict = "POSITIONING_V3_HEAD_REGRESSION"
    elif failed:
        verdict = f"POSITIONING_V3_COMPARISON_GATE_FAILED:{failed[0]}"
    else:
        verdict = "PASS"

    art = {
        "artifact": "v3_vs_v2_comparison",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "split": "validation",
        "v3": {
            "seed": sel.get("seed"),
            "epoch": sel.get("epoch"),
            "state_macro_f1": v3_state,
            "sector_macro_f1": v3_sector,
            "spot_decoded_macro_f1": vm["heads"]["spot_decoded"]["macro_f1"],
            "spot_mrr": vm["spot_rank_decoded"].get("mrr"),
            "spot_top1": vm["spot_rank_decoded"].get("top1"),
            "spot_top3": vm["spot_rank_decoded"].get("top3"),
            "spot_top5": vm["spot_rank_decoded"].get("top5"),
            "required_class_recall": vm["required_class_recall"],
            "authoritative_mask_recall": vm["authoritative_mask_recall"],
            "effective_predicted_classes": effective_v3,
            "composite": vm["composite"],
            "ece_spot": vm["heads"]["spot_decoded"]["calibration"]["ece"],
        },
        "v2": {
            "state_macro_f1": ref_state,
            "sector_macro_f1": ref_sector,
            "spot": "BASELINE_SPOT_NOT_SEMANTICALLY_COMPARABLE",
            "effective_predicted_classes_state": v2_eff,
        },
        "deltas_pp": {"state_macro_f1": d_state, "sector_macro_f1": d_sector},
        "material_regression_threshold_pp": C.MATERIAL_REGRESSION_PP,
        "gates": gates,
        "failed_gates": failed,
        "reported_diversity": reported_diversity,
        "verdict": verdict,
    }
    sha = C.json_dump(C.RUN_DIR / "v3_vs_v2_comparison.json", art)
    C.State().complete("v3_vs_v2_comparison", {"v3_vs_v2_comparison.json": sha})

    if art["verdict"] != "PASS":
        st = C.State()
        st.fail_gate(art["verdict"], art["failed_gates"])
        st.set(status="STOPPED_RED", next_step_authorized=False, stop_reason=art["verdict"])
        st.save()
        C.Ledger().append(
            phase="SELECT", step="v3_vs_v2", gates=gates, decision="ABORT",
            outputs={"comparison": sha}, next_action="PARAR",
        )
        print(f"[compare] ABORT {art['verdict']} failed={art['failed_gates']}")
        return art

    C.Ledger().append(
        phase="SELECT", step="v3_vs_v2", gates=gates, decision="PROCEED",
        outputs={"comparison": sha}, next_action="test_once",
    )
    print(f"[compare] PASS d_state={d_state} d_sector={d_sector}")
    return art


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", default="all", choices=["selection", "baseline", "compare", "all"])
    args = ap.parse_args()

    C.set_threads(C.NUM_THREADS)

    if args.stage in ("selection", "all"):
        sel = stage_selection()
        if not sel.get("selected"):
            return 0
        if args.stage == "selection":
            return 0
    else:
        sel = C.json_load(C.RUN_DIR / "selected_checkpoint.json")
        if not sel.get("selected"):
            print("[select] nenhum checkpoint selecionado; nada a fazer")
            return 0

    if args.stage in ("baseline", "all"):
        baseline = stage_baseline(sel)
        if args.stage == "baseline":
            return 0
    else:
        baseline = C.json_load(C.RUN_DIR / "baseline_comparison.json")

    if args.stage in ("compare", "all"):
        stage_compare(sel, baseline)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
