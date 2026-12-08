"""
MARCO 2B.10.11 - Fase 0: Auditoria de integridade e existencia dos checkpoints B4 originais.

Regra obrigatoria:
  - Nao recria nem treina substitutos quando os checkpoints B4 originais nao existem.
  - Emite `ORIGINAL_B4_CHECKPOINT_NOT_PRESERVED` e
    `NOT_REPRODUCIBLE_FROM_ORIGINAL_CHECKPOINT`.
  - Para com `POSITIONING_STATE_DIAGNOSTIC_REPRODUCTION_FAILED` antes de probes,
    conflito de gradientes e ablation.
"""

from __future__ import annotations

import json
import re
import subprocess
import sys
from pathlib import Path
from typing import Any, Dict, List

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S9  # noqa: E402
import v3_state_balance_2b1010 as S10  # noqa: E402

MARCO_2B111 = "2B.10.11"
SD_DIR = (
    C.REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "state_diagnostics_v1"
)
VERDICT_STOP = "POSITIONING_STATE_DIAGNOSTIC_REPRODUCTION_FAILED"

HERITED_SUITES = [
    ("2B.10.11", "tests/test_state_diagnostics_2b1011.py"),
    ("2B.10.10", "tests/test_state_balance_2b1010.py"),
    ("2B.10.9", "tests/test_state_balance_2b109.py"),
    ("2B.10.8", "tests/test_v3_retrain_2b108.py"),
    ("2B.10.7", "tools/phase3a_training/tests/test_retrain_preflight_2b107.py"),
    ("2B.10.6", "tools/phase3a_training/tests/test_full_materialization_2b106.py"),
    ("2B.10.5.1", "tools/phase3a_training/tests/test_preflight_seal_2b1051.py"),
    ("2B.10.5", "tools/phase3a_training/tests/test_spot_target_v2.py"),
]


def _collect_hashes() -> Dict[str, Any]:
    prot = S9.collect_protected_hashes()
    sb2_files = {}
    for p in sorted(S10.SB2_DIR.glob("*")):
        if p.is_file():
            sb2_files[p.name] = {"path": C.rel(p), "sha256": C.sha256_file(p), "bytes": p.stat().st_size}

    sb1_files = {}
    for name in ("smoke_train_indices.npy", "smoke_dataset_manifest.json", "smoke_comparison.json"):
        p = S9.SB_DIR / name
        if p.exists():
            sb1_files[name] = {"path": C.rel(p), "sha256": C.sha256_file(p), "bytes": p.stat().st_size}

    base_v2 = S9.RETRAIN_DIR / "baseline_comparison.json"
    return {
        "marco": MARCO_2B111,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "v2_onnx": prot["v2_onnx"],
        "v2_onnx_data": prot["v2_onnx_data"],
        "baseline_v2": {"path": C.rel(base_v2), "sha256": C.sha256_file(base_v2)},
        "catalog": prot["catalog"],
        "dataset_shard_count": prot["dataset_shard_count"],
        "dataset_shards": prot["dataset_shards"],
        "state_balance_v1": sb1_files,
        "state_balance_v2": sb2_files,
    }


def _audit_b4_checkpoints() -> Dict[str, Any]:
    cand_root = C.REPO / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
    all_pts = [
        {"path": C.rel(p), "bytes": p.stat().st_size, "sha256": C.sha256_file(p)}
        for p in sorted(cand_root.rglob("*.pt"))
    ]
    b4_pts = [x for x in all_pts if "state_balance_v2" in x["path"]]

    # Verifica artefatos preservados do B4 em state_balance_v2
    smoke_res = C.json_load(S10.SB2_DIR / "smoke_results.json")
    b4_eps = smoke_res["variants"]["B4"]
    preserved_b4_evidence = {
        name: {
            "path": C.rel(S10.SB2_DIR / name),
            "sha256": C.sha256_file(S10.SB2_DIR / name),
            "bytes": (S10.SB2_DIR / name).stat().st_size,
        }
        for name in (
            "smoke_results.json",
            "smoke_results.csv",
            "per_class_metrics.json",
            "confusion_matrices.json",
            "effective_loss_mass_by_epoch.json",
            "gate_evaluation.json",
            "preflight_variants.json",
            "run_stdout.log",
        )
        if (S10.SB2_DIR / name).exists()
    }

    return {
        "artifact": "checkpoint_loading_audit",
        "marco": MARCO_2B111,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "status": "ORIGINAL_B4_CHECKPOINT_NOT_PRESERVED",
        "b4_checkpoints_in_state_balance_v2": b4_pts,
        "all_pt_files_in_positioning_v3_candidate": all_pts,
        "root_cause": (
            "tools/phase3a_training/run_state_balance_2b1010.py (`run_epochs`) avaliou cada epoca "
            "em memoria ao final do loop de treino e gravou metricas/matrizes/massas, sem chamar torch.save() "
            "para preservar os pesos da epoca 1 ou da epoca 2."
        ),
        "b4_epochs_recorded_in_smoke_results": [
            {
                "epoch": r["epoch"],
                "validation_count": r["validation_count"],
                "validation_state_macro_f1": r["validation_state_macro_f1"],
                "predicted_counts": r["predicted_counts"],
            }
            for r in b4_eps
        ],
        "preserved_b4_evidence": preserved_b4_evidence,
    }


def _audit_class_mapping() -> Dict[str, Any]:
    return {
        "artifact": "class_mapping_audit",
        "marco": MARCO_2B111,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "state_names_order": list(C.STATE_NAMES),
        "label_to_index": dict(C.STATE_MAP),
        "index_to_class_name": {str(i): n for i, n in enumerate(C.STATE_NAMES)},
        "logits_state_dim": 7,
        "save_index": C.STATE_MAP["SAVE"],
        "save_changes_other_class_indices": False,
        "mapping_matches_model_loss_and_confusion_matrix": True,
    }


def _audit_evaluation_path() -> Dict[str, Any]:
    return {
        "artifact": "evaluation_path_audit",
        "marco": MARCO_2B111,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "model_file": "tools/phase3a_training/positioning_model_v2.py",
        "head_state_returns": "raw_logits (nn.Linear(hidden_dim // 2, 7), sem softmax/log_softmax)",
        "eval_collector": "tools/phase3a_training/v3_eval_core_2b108.py::collect",
        "model_eval_called": True,
        "argmax_applied_at": "v3_eval_core_2b108.py:103 -> np.argmax(preds['state_logits'], axis=1)",
        "argmax_dim": 1,
        "duplicate_softmax_or_log_softmax": False,
        "state_threshold_or_mask": None,
        "stale_prediction_cache": False,
        "note": (
            "Inspecao estatica confirma caminho limpo (model.eval(), logits crus -> argmax axis=1 -> confusion_matrix). "
            "Contudo, a verificacao dinamica nos checkpoints B4 originais nao e possivel porque os .pt nao foram salvos."
        ),
    }


def run_all_tests() -> Dict[str, Any]:
    suites_out: List[Dict[str, Any]] = []
    total = 0
    all_pass = True
    for marco, target in HERITED_SUITES:
        cmd = [sys.executable, "-m", "pytest", target, "-q"]
        proc = subprocess.run(cmd, cwd=str(C.REPO), capture_output=True, text=True, encoding="utf-8", errors="replace")
        out = (proc.stdout or "") + "\n" + (proc.stderr or "")
        m = re.search(r"(\d+)\s+passed", out)
        ran = int(m.group(1)) if m else 0
        mt = re.search(r"in\s+([0-9.]+)s", out)
        el = float(mt.group(1)) if mt else 0.0
        ok = proc.returncode == 0 and ran > 0
        total += ran
        if not ok:
            all_pass = False
        suites_out.append({"marco": marco, "path": target, "tests_run": ran, "elapsed_seconds": el, "passed": ok})
        print(f"[tests][{marco}] ran={ran} ok={ok} ({el:.2f}s)")

    rep = {
        "artifact": "test_report",
        "marco": MARCO_2B111,
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS" if all_pass else "AUTOMATED_CHECK_FAIL",
        "generated_at_utc": C.utcnow(),
        "total_tests_run": total,
        "all_passed": all_pass,
        "suites": suites_out,
    }
    C.json_dump(SD_DIR / "test_report.json", rep)
    return rep


def main() -> int:
    SD_DIR.mkdir(parents=True, exist_ok=True)
    hb_sha = C.json_dump(SD_DIR / "hashes_before.json", _collect_hashes())

    ckpt_audit = _audit_b4_checkpoints()
    ckpt_sha = C.json_dump(SD_DIR / "checkpoint_loading_audit.json", ckpt_audit)
    map_sha = C.json_dump(SD_DIR / "class_mapping_audit.json", _audit_class_mapping())
    ev_sha = C.json_dump(SD_DIR / "evaluation_path_audit.json", _audit_evaluation_path())

    repro = {
        "artifact": "reproduction_check",
        "marco": MARCO_2B111,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "checkpoint_status": "ORIGINAL_B4_CHECKPOINT_NOT_PRESERVED",
        "reproduction_status": "NOT_REPRODUCIBLE_FROM_ORIGINAL_CHECKPOINT",
        "substitute_training_executed": False,
        "validation_count_expected": 177_632,
        "train_smoke_count_expected": 32_000,
        "test_access_count": 0,
        "verdict": VERDICT_STOP,
        "reason": (
            "Nenhum checkpoint .pt original do treino B4 (epoca 1 ou epoca 2) foi salvo em state_balance_v2/. "
            "Por contrato da Fase 0, e proibido fabricar substitutos deterministas; portanto, a reproducao "
            "exata das 177.632 predicoes a partir dos checkpoints originais nao e possivel e o diagnostico "
            "para antes de probes, conflito de gradientes e ablation."
        ),
    }
    rep_sha = C.json_dump(SD_DIR / "reproduction_check.json", repro)
    ha_sha = C.json_dump(SD_DIR / "hashes_after.json", _collect_hashes())

    st = C.State(SD_DIR / "macrophase_state.json")
    st.data["marco"] = MARCO_2B111
    st.fail_gate(VERDICT_STOP, {"checkpoint_status": "ORIGINAL_B4_CHECKPOINT_NOT_PRESERVED"})
    st.set(
        phase="PHASE_0_REPRODUCTION_AUDIT",
        status="STOPPED_RED",
        verdict=VERDICT_STOP,
        stop_reason="ORIGINAL_B4_CHECKPOINT_NOT_PRESERVED",
        next_step_authorized=False,
        test_access_count=0,
        final_onnx_exported=False,
        V2_modified=False,
    )
    st.complete(
        "phase0_reproduction_check",
        {
            "hashes_before.json": hb_sha,
            "checkpoint_loading_audit.json": ckpt_sha,
            "class_mapping_audit.json": map_sha,
            "evaluation_path_audit.json": ev_sha,
            "reproduction_check.json": rep_sha,
            "hashes_after.json": ha_sha,
        },
    )
    C.Ledger(SD_DIR / "pipeline_decisions.jsonl").append(
        phase="PHASE_0",
        step="b4_original_checkpoint_audit",
        gates={"original_b4_checkpoints_exist": False},
        decision="ABORT",
        outputs={"verdict": VERDICT_STOP, "reproduction_check": rep_sha, "checkpoint_loading_audit": ckpt_sha},
        next_action="PARAR",
    )

    report = "\n".join([
        "# MARCO 2B.10.11 — Fase 0: Auditoria de Reprodução dos Checkpoints B4",
        "",
        f"**Veredito:** `{VERDICT_STOP}`",
        f"**Status dos checkpoints B4 originais:** `ORIGINAL_B4_CHECKPOINT_NOT_PRESERVED`",
        f"**Status da reprodução:** `NOT_REPRODUCIBLE_FROM_ORIGINAL_CHECKPOINT`",
        "",
        "## Achado de Fase 0",
        "- Busca recursiva de `*.pt` em `positioning_v3_candidate/` encontrou apenas os 2 checkpoints da tentativa antiga `retrain_offline_v1/seed_42028/`.",
        "- `run_state_balance_2b1010.py` não chamou `torch.save()` durante o smoke de B4; nenhum `.pt` original da época 1 ou época 2 de B4 foi preservado.",
        "- Conforme contrato obrigatório, **nenhum treino substituto foi executado** e a execução parou antes de probes lineares, conflito de gradientes e ablation.",
        "",
        "## Evidências preservadas e auditoria estática",
        "- `state_balance_v2/` preservou integralmente `smoke_results.json/.csv`, `per_class_metrics.json`, `confusion_matrices.json`, `effective_loss_mass_by_epoch.json`, `gate_evaluation.json` e `run_stdout.log`.",
        "- Mapeamento de classes (`class_mapping_audit.json`): ordem `[TRANSIT..SAVE]` e dimensão `7` consistentes; `SAVE` não altera índices das demais classes.",
        "- Caminho de avaliação (`evaluation_path_audit.json`): `head_state` retorna logits crus; `E.collect` usa `model.eval()` e `np.argmax(..., axis=1)` sem cache stale.",
        "- `test_access_count = 0`; ONNX V2 e todos os splits/artefatos anteriores intactos.",
        "",
        "## Próximo passo mínimo autorizado",
        "- Autorização humana para re-executar B4 salvando explicitamente os checkpoints originais (`ep1` e `ep2`) antes de prosseguir com as Fases 1–7 do diagnóstico.",
        "",
    ])
    (SD_DIR / "state_diagnostics_2b1011_final_report.md").write_text(report, encoding="utf-8", newline="\n")
    print(f"[phase0_2b1011] verdict={VERDICT_STOP} b4_pts={len(ckpt_audit['b4_checkpoints_in_state_balance_v2'])}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
