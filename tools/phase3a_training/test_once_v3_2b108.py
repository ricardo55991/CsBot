"""
MARCO 2B.10.8 - Avaliacao unica e canonica do checkpoint congelado no split test.

Contrato de acesso (congelado na aprovacao do marco):
  test_access_count = numero de avaliacoes do checkpoint congelado sobre as
  features e labels do split test. Contam apenas inference/metricas/distribuicoes.
  NAO contam: leitura de metadados, contagem de linhas, verificacao de hash,
  auditoria de split, materializacao de cache, verificacao de schema.

Regras fail-closed:
  - exige selected_checkpoint.json com checkpoint_selected_before_test = true
  - recusa se test_access_count > 0 (POSITIONING_V3_DATA_LEAKAGE)
  - recusa se test_evaluation.json ja existir (acesso unico)
  - registra ACCESS_STARTED antes de qualquer forward e ACCESS_COMPLETED depois;
    um crash no meio deixa o acesso contabilizado (nao ha segunda chance)
  - grava test_access_count = 1 no estado da macrofase

Uso:
  python tools/phase3a_training/test_once_v3_2b108.py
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
from typing import Any, Dict

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
from evaluate_v3_2b108 import dump_confusions, load_model_from_checkpoint  # noqa: E402
from train_v3_2b108 import mask_builder  # noqa: E402

RUN = C.RUN_DIR
ACCESS_LEDGER = RUN / "test_access_ledger.jsonl"
TEST_EVAL = RUN / "test_evaluation.json"


class AccessGuardError(Exception):
    """Violacao de contrato de acesso ao conjunto reservado."""


def _append_access(event: str, **extra: Any) -> Dict[str, Any]:
    entry = {
        "timestamp_utc": C.utcnow(),
        "marco": C.MARCO,
        "event": event,
        "nature": "REAL",
        "split": "test",
    }
    entry.update(extra)
    RUN.mkdir(parents=True, exist_ok=True)
    with open(ACCESS_LEDGER, "a", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(entry, ensure_ascii=False) + "\n")
        f.flush()
    return entry


def check_access_allowed(state: Dict[str, Any], selected: Dict[str, Any]) -> None:
    """Guarda pura (testavel sem tocar no split reservado)."""
    if not selected.get("selected"):
        raise AccessGuardError("POSITIONING_V3_TEST_ACCESS_DENIED: nenhum checkpoint congelado")
    if selected.get("checkpoint_selected_before_test") is not True:
        raise AccessGuardError(
            "POSITIONING_V3_DATA_LEAKAGE: checkpoint nao foi congelado antes do acesso ao conjunto reservado"
        )
    if int(state.get("test_access_count", 0)) > 0:
        raise AccessGuardError(
            f"POSITIONING_V3_DATA_LEAKAGE: test_access_count={state.get('test_access_count')} (avaliacao unica permitida)"
        )
    if str(state.get("status", "")).upper().startswith("STOPPED_RED"):
        raise AccessGuardError(f"POSITIONING_V3_TEST_ACCESS_DENIED: estado {state.get('status')}")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--force-rerun", action="store_true", help="ignorado: nunca autorizado neste marco")
    args = ap.parse_args()
    if args.force_rerun:
        print("[test_once] RECUSADO: reavaliacao do conjunto reservado nao e autorizada neste marco")
        return 2

    C.set_threads(C.NUM_THREADS)
    st = C.State()
    sel_path = RUN / "selected_checkpoint.json"
    if not sel_path.exists():
        raise SystemExit("ABORT: selected_checkpoint.json ausente (rode --stage selection antes)")
    selected = C.json_load(sel_path)

    try:
        check_access_allowed(st.data, selected)
    except AccessGuardError as exc:
        print(f"[test_once] ABORT {exc}")
        st.fail_gate("POSITIONING_V3_TEST_ACCESS_DENIED", {"reason": str(exc)})
        st.set(status="STOPPED_RED", next_step_authorized=False, stop_reason=str(exc).split(":")[0])
        st.save()
        return 1

    if TEST_EVAL.exists():
        print("[test_once] ABORT: test_evaluation.json ja existe; acesso unico ja consumido")
        return 1

    ck_path = C.REPO / selected["checkpoint"]["path"]
    ck_sha = C.sha256_file(ck_path)
    if ck_sha != selected["checkpoint"]["sha256"]:
        raise SystemExit("ABORT: hash do checkpoint congelado mudou apos a selecao")

    # ---- a partir daqui o split reservado esta sendo consumido (contabilizado antes do forward)
    _append_access(
        "ACCESS_STARTED",
        checkpoint={"path": C.rel(ck_path), "sha256": ck_sha},
        seed=selected.get("seed"),
        epoch=selected.get("epoch"),
        frozen=selected.get("frozen", {}),
    )
    st.set(test_access_count=1, test_access_started_at_utc=C.utcnow())
    st.save()

    model = load_model_from_checkpoint(ck_path)
    mb = mask_builder()
    ctx = E.load_eval_context()

    from v3_data_2b108 import SplitData

    data = SplitData("test")
    preds = E.collect(model, data, mb, batch_size=256)
    metrics = E.evaluate_predictions(
        preds, ctx["cat"], ctx["required_idx"], ctx["canary_idx"], with_calibration=True
    )
    metrics.update(
        {
            "artifact": "test_evaluation",
            "marco": C.MARCO,
            "nature": "REAL",
            "review_label": C.REVIEW_LABEL,
            "generated_at_utc": C.utcnow(),
            "split": "test",
            "rows": int(data.n),
            "test_access_count": 1,
            "checkpoint_selected_before_test": True,
            "checkpoint": {"path": C.rel(ck_path), "sha256": ck_sha},
            "selection_split": "validation",
            "composite_validation_at_selection": selected.get("composite_validation"),
            "thresholds_frozen": True,
            "threshold_contract": "nenhum threshold aprendido: argmax + joint decode com pesos congelados",
            "calibration_applied_to_test": False,
            "note": (
                "avaliacao unica; nenhuma decisao de modelo, hiperparametro, threshold ou calibracao "
                "foi tomada a partir destes numeros"
            ),
        }
    )
    sha = C.json_dump(RUN / "metrics_test.json", metrics)

    confusions = dump_confusions(metrics, "test")

    structural = metrics["structural"]
    gates = {
        "masked_decoded_side_invalid_rate_zero": structural["masked_decoded_side_invalid_rate"]["value"]["numerator"] == 0,
        "decoded_joint_sector_spot_mismatch_zero": structural["decoded_joint_sector_spot_mismatch"]["value"]["numerator"] == 0,
        "no_nan_inf": bool(np.isfinite(metrics["composite"]["value"])),
        "test_access_count_equals_one": True,
    }

    evaluation = {
        "artifact": "test_evaluation_manifest",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "split": "test",
        "test_access_count": 1,
        "access_ledger": {"path": C.rel(ACCESS_LEDGER), "sha256": C.sha256_file(ACCESS_LEDGER)},
        "metrics_test": {"path": C.rel(RUN / "metrics_test.json"), "sha256": sha},
        "confusion_matrices": confusions,
        "gates": gates,
        "composite": metrics["composite"],
        "spot": {
            "macro_f1_decoded": metrics["heads"]["spot_decoded"]["macro_f1"],
            "macro_f1_raw": metrics["heads"]["spot_raw"]["macro_f1"],
            "mrr_decoded": metrics["spot_rank_decoded"].get("mrr"),
            "top1_decoded": metrics["spot_rank_decoded"].get("top1"),
            "top3_decoded": metrics["spot_rank_decoded"].get("top3"),
            "top5_decoded": metrics["spot_rank_decoded"].get("top5"),
            "effective_predicted_classes": metrics["heads"]["spot_decoded"]["effective_predicted_classes"],
        },
        "structural": structural,
        "decoder_diagnostics": metrics["decoder_diagnostics"],
        "required_class_recall": metrics["required_class_recall"],
        "authoritative_mask_recall": metrics["authoritative_mask_recall"],
        "not_used_for_selection": True,
        "verdict": "POSITIONING_V3_TEST_EVALUATION_COMPLETE"
        if all(gates.values())
        else "POSITIONING_V3_TEST_EVALUATION_GATE_FAILED",
    }
    eval_sha = C.json_dump(TEST_EVAL, evaluation)

    _append_access(
        "ACCESS_COMPLETED",
        metrics_sha256=sha,
        evaluation_sha256=eval_sha,
        gates=gates,
        composite=metrics["composite"]["value"],
    )

    st = C.State()
    st.set(
        test_access_count=1,
        status="TEST_EVALUATED",
        test_evaluation_sha256=eval_sha,
        test_completed_at_utc=C.utcnow(),
    )
    st.complete("test_once", {"test_evaluation.json": eval_sha, "metrics_test.json": sha})
    C.Ledger().append(
        phase="TEST",
        step="test_once",
        gates=gates,
        decision="PROCEED" if all(gates.values()) else "ABORT",
        outputs={"test_evaluation": eval_sha, "metrics_test": sha},
        next_action="onnx_export",
    )

    print(
        "[test_once] test_access_count=1 "
        f"composite={metrics['composite']['value']:.4f} gates={gates} "
        f"spotF1={metrics['heads']['spot_decoded']['macro_f1']['value']}"
    )
    if not all(gates.values()):
        print("[test_once] GATE FALHOU no split reservado")
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
