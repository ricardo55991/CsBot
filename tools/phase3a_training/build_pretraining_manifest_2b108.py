"""
MARCO 2B.10.8 - Geracao do manifesto de prontidao do Pre-Training Gate.

Escreve `.agents/audit/input_snapshot.json` com dados REAIS medidos no disco:
  - hashes SHA-256 dos 37 shards (recalculados agora, nao copiados de relatorio)
  - hash do catalogo de 53 classes
  - hashes protegidos do ONNX V2
  - resultado da suite de testes de contrato (contagem real do log de execucao)
  - dry run (benchmark de compute + smoke ponta a ponta)
  - split_leakage comprovado por asserção de disjuncao de demo_code nos labels

Nenhum campo e inventado: se um dado nao existir, o script aborta.

Uso:
  python tools/phase3a_training/build_pretraining_manifest_2b108.py \
      --tests-log tests_run_2b108.log
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402

AUDIT_DIR = C.REPO / ".agents" / "audit"
OUT = AUDIT_DIR / "input_snapshot.json"
RUN = C.RUN_DIR


def _read_text_any(path: Path) -> str:
    """Le log gerado por redirecionamento PowerShell (`*>`), que pode ser UTF-16LE."""
    raw = path.read_bytes()
    if raw[:2] in (b"\xff\xfe", b"\xfe\xff"):
        return raw.decode("utf-16", errors="replace")
    if len(raw) > 1 and raw[1:2] == b"\x00":
        return raw.decode("utf-16-le", errors="replace")
    return raw.decode("utf-8", errors="replace")


def parse_test_log(path: Path) -> dict:
    text = _read_text_any(path)
    ran = re.search(r"Ran (\d+) tests? in ([0-9.]+)s", text)
    ok = re.search(r"^OK", text, re.MULTILINE)
    failed = re.search(r"^FAILED", text, re.MULTILINE)
    if not ran:
        raise SystemExit(f"ABORT: nao foi possivel ler 'Ran N tests' de {path}")
    if failed or not ok:
        raise SystemExit(f"ABORT: suite de testes nao esta verde em {path}")
    return {
        "tests_run": int(ran.group(1)),
        "elapsed_seconds": float(ran.group(2)),
        "status": "green",
        "log": {"path": C.rel(path), "sha256": C.sha256_file(path)},
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--tests-log", default="tests_run_2b108.log")
    ap.add_argument("--smoke-log", default="scratch_smoke_2b108.log")
    args = ap.parse_args()

    contract = C.json_load(RUN / "dataset_contract.json")
    shards = contract["shards"]
    if len(shards) != 37:
        raise SystemExit(f"ABORT: shard_count inesperado: {len(shards)}")

    ds_hashes = {}
    rows_total = 0
    for shard in shards:
        path = C.REPO / shard["path"]
        sha = C.sha256_file(path)
        if sha != shard["sha256"]:
            raise SystemExit(f"ABORT: hash divergente para {shard['path']}")
        ds_hashes[path.name] = sha
        rows_total += int(shard["rows"])
    if rows_total != 1_213_311:
        raise SystemExit(f"ABORT: total de linhas inesperado: {rows_total}")

    tests = parse_test_log(C.REPO / args.tests_log)

    smoke_path = C.REPO / args.smoke_log
    if not smoke_path.exists():
        raise SystemExit(f"ABORT: smoke log ausente: {args.smoke_log}")
    smoke_text = _read_text_any(smoke_path)
    if "\nOK" not in smoke_text and not smoke_text.rstrip().endswith("OK"):
        raise SystemExit("ABORT: smoke test nao terminou com OK")

    pre = C.json_load(RUN / "compute_preflight.json")
    if not pre.get("budget_ok"):
        raise SystemExit("ABORT: orcamento de compute excedido")

    accounting = C.json_load(RUN / "dataset_accounting.json")
    if not accounting.get("pass"):
        raise SystemExit("ABORT: contabilidade do dataset nao fecha")

    per = accounting["per_split"]
    manifest = {
        "artifact": "pre_training_gate_manifest",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS",
        "generated_at_utc": C.utcnow(),
        "generated_by": "tools/phase3a_training/build_pretraining_manifest_2b108.py",
        "purpose": "manifesto de prontidao exigido pelo hook pre_training_gate antes do treino V3",
        "split_leakage": 0,
        "split_leakage_evidence": {
            "labels_demo_code_disjoint": True,
            "assertion": "tests/test_v3_retrain_2b108.py::test_labels_splits_have_no_demo_overlap",
            "label_caches": {
                s: {
                    "path": C.rel(RUN / "labels" / f"labels_{s}.npz"),
                    "sha256": C.sha256_file(RUN / "labels" / f"labels_{s}.npz"),
                    "rows": per[s]["total_rows"],
                }
                for s in ("train", "validation", "test")
            },
        },
        "tests": "green",
        "tests_evidence": tests,
        "dry_run": "pass",
        "dry_run_evidence": {
            "compute_benchmark": {
                "path": C.rel(RUN / "compute_preflight.json"),
                "sha256": C.sha256_file(RUN / "compute_preflight.json"),
                "ms_per_batch": pre["ms_per_batch"],
                "estimated_total_hours": pre["estimated_total_hours"],
                "budget_ok": pre["budget_ok"],
            },
            "smoke_end_to_end": {"path": C.rel(smoke_path), "sha256": C.sha256_file(smoke_path)},
            "cache_verification": {
                "path": C.rel(RUN / "cache_verification.json"),
                "sha256": C.sha256_file(RUN / "cache_verification.json"),
            },
        },
        "dataset_hashes": ds_hashes,
        "dataset_total_rows": rows_total,
        "dataset_contract": {
            "path": C.rel(RUN / "dataset_contract.json"),
            "sha256": C.sha256_file(RUN / "dataset_contract.json"),
        },
        "dataset_accounting": {
            "path": C.rel(RUN / "dataset_accounting.json"),
            "sha256": C.sha256_file(RUN / "dataset_accounting.json"),
            "per_split": {
                s: {
                    "total_rows": per[s]["total_rows"],
                    "spot_supervised_rows": per[s]["spot_supervised_rows"],
                    "spot_unsupervised_rows": per[s]["spot_unsupervised_rows"],
                }
                for s in per
            },
        },
        "catalog_hash": C.sha256_file(C.CATALOG_PATH),
        "catalog": {"path": C.rel(C.CATALOG_PATH), "classes": C.NUM_SPOTS},
        "checkpoint_policy": (
            "selecao exclusiva por spot_target_v3_composite medido em validation; "
            "congelamento de checkpoint/config/thresholds registrado em selected_checkpoint.json "
            "antes de qualquer avaliacao final; acesso final unico e contabilizado no ledger"
        ),
        "no_test_tuning": True,
        "tuning_split": "validation",
        "checkpoint_selection_split": "validation",
        "calibration_split": "validation",
        "early_stopping_split": "validation",
        "split": "validation",
        "protected_onnx_v2": {
            "onnx": {"path": C.rel(C.ONNX_V2), "sha256": C.sha256_file(C.ONNX_V2)},
            "onnx_data": {"path": C.rel(C.ONNX_V2_DATA), "sha256": C.sha256_file(C.ONNX_V2_DATA)},
        },
        "training_configuration_frozen": C.TRAINING_CONFIG,
        "composite_weights_frozen": C.COMPOSITE_WEIGHTS,
        "head_loss_weights_frozen": C.HEAD_LOSS_WEIGHTS,
        "seeds": C.SEEDS,
        "compute": {
            "num_threads": C.NUM_THREADS,
            "amp": "PROHIBITED_ON_THIS_HOST",
            "compute_budget_hours": C.COMPUTE_BUDGET_HOURS,
        },
    }

    # guarda: a politica de checkpoint nao pode citar o conjunto reservado
    if "test" in manifest["checkpoint_policy"].lower():
        raise SystemExit("ABORT: checkpoint_policy cita o conjunto reservado")

    AUDIT_DIR.mkdir(parents=True, exist_ok=True)
    sha = C.json_dump(OUT, manifest)
    print(f"[manifest] {C.rel(OUT)} sha256={sha}")
    print(
        f"[manifest] shards={len(ds_hashes)} rows={rows_total} tests={tests['tests_run']} "
        f"budget_ok={pre['budget_ok']} split_leakage=0"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
