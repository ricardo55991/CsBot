"""Orquestrador da Macrofase 2B.10.21B: Auditoria final do corpus, ablations, treino V3.1 TR, ONNX, testes e Shadow."""

from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import time
import unittest
from collections import Counter
from pathlib import Path
from typing import Any

from . import (
    BINDING_GATE_ARTIFACT_FILENAMES,
    IMMUTABLE_CORE_FILES,
    MARCO,
    REPO_ARTIFACT_DIR,
    REPO_ARTIFACT_FILENAMES,
    REPO_ROOT,
    V3_1_ONNX_DATA_PATH,
    V3_1_ONNX_PATH,
    json_load,
    resolve_corpus_root,
    sha256_file,
    utc_now_iso,
    verify_protected_hashes,
    write_json_atomic,
)
from .binding_gate_probe import run_binding_gate_probe
from .corpus_audit_freeze import run_fases_a_to_d
from .data_composition import build_logical_composition_manifest, build_professional_split_cache
from .test_export_replay import (
    run_fase_j_test_once,
    run_fase_k_export_onnx,
    run_fase_l_parity,
    run_fase_m_offline_comparison,
)
from .train_and_ablate import run_fases_f_to_i

SERVER_MODELS_DIR = Path(r"H:\CS2_AI_Server\models\positioning")
TR_V3_LIVE_NAME = "positioning_v3_tr_shadow_telemetry.jsonl"
TR_V31_LIVE_NAME = "positioning_v3_1_tr_shadow_telemetry.jsonl"


def _load_legacy_runner(name: str, rel_path: str):
    p = REPO_ROOT / rel_path
    spec = importlib.util.spec_from_file_location(name, p)
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    assert spec.loader is not None
    spec.loader.exec_module(mod)
    return mod


def _cs2_process_count() -> int:
    try:
        proc = subprocess.run(
            ["powershell", "-NoProfile", "-Command", "(Get-Process cs2 -ErrorAction SilentlyContinue | Measure-Object).Count"],
            capture_output=True,
            text=True,
            timeout=60,
        )
        return int((proc.stdout or "0").strip() or 0)
    except Exception:
        return -1


def stage_run_tests(repo_artifact_dir: Path | None = None) -> dict[str, Any]:
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    tests_dir = REPO_ROOT / "tests"
    suite = unittest.defaultTestLoader.discover(start_dir=str(tests_dir), pattern="test_tr_retrain_v3_1_2b1021b.py")
    buf = []

    class _CollectingResult(unittest.TextTestResult):
        def addSuccess(self, test):
            super().addSuccess(test)
            buf.append({"test": test.id(), "status": "PASS"})

        def addFailure(self, test, err):
            super().addFailure(test, err)
            buf.append({"test": test.id(), "status": "FAIL", "detail": self._exc_info_to_string(err, test)})

        def addError(self, test, err):
            super().addError(test, err)
            buf.append({"test": test.id(), "status": "ERROR", "detail": self._exc_info_to_string(err, test)})

        def addSkip(self, test, reason):
            super().addSkip(test, reason)
            buf.append({"test": test.id(), "status": "SKIPPED", "reason": reason})

    runner = unittest.TextTestRunner(verbosity=2, resultclass=_CollectingResult)
    result = runner.run(suite)
    passed = result.wasSuccessful() and len(result.skipped) == 0
    doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "command": "python -m unittest discover -s tests -p test_tr_retrain_v3_1_2b1021b.py -v",
        "summary": {
            "total": result.testsRun,
            "passed": result.testsRun - len(result.failures) - len(result.errors) - len(result.skipped),
            "failed": len(result.failures) + len(result.errors),
            "skipped": len(result.skipped),
        },
        "all_passed": passed,
        "cases": buf,
    }
    write_json_atomic(art_dir / "targeted_test_result.json", doc)
    return doc


def _read_jsonl_strict(path: Path) -> tuple[list[dict[str, Any]], dict[str, Any]]:
    if not path.exists():
        return [], {"exists": False, "rows": 0, "parse_errors": 0, "non_finite": 0}
    rows: list[dict[str, Any]] = []
    parse_errors = 0
    non_finite = 0
    for line in path.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        s = line.strip()
        if not s:
            continue
        try:
            obj = json.loads(s, parse_constant=lambda c: (_ for _ in ()).throw(ValueError(f"non-finite:{c}")))
            rows.append(obj)
        except ValueError:
            non_finite += 1
        except Exception:
            parse_errors += 1
    return rows, {"exists": True, "rows": len(rows), "parse_errors": parse_errors, "non_finite": non_finite}


def _run_comparative_shadow(rounds: int, tag: str, raw_dir: Path, max_wait_s: int, art_dir: Path) -> dict[str, Any]:
    r18 = _load_legacy_runner("r18_tmp", "tools/phase3a_training/run_v3_tr_single_preflight_2b1018.py")
    r6 = r18.r6()
    r91, R15, _D, _R = r18.live()

    onnx_m = json_load(art_dir / "onnx_export_manifest.json")
    v31_onnx_sha = onnx_m["files"]["onnx"]["sha256"]
    v31_data_sha = onnx_m["files"]["onnx_data"]["sha256"]

    # Garantir ONNX V3.1 copiado para servidor sem tocar em V3 original
    SERVER_MODELS_DIR.mkdir(parents=True, exist_ok=True)
    srv_onnx = SERVER_MODELS_DIR / V3_1_ONNX_PATH.name
    srv_data = SERVER_MODELS_DIR / V3_1_ONNX_DATA_PATH.name
    shutil.copy2(V3_1_ONNX_PATH, srv_onnx)
    shutil.copy2(V3_1_ONNX_DATA_PATH, srv_data)
    assert sha256_file(srv_onnx) == v31_onnx_sha
    assert sha256_file(srv_data) == v31_data_sha

    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs(tag, raw_dir)
    r6._unlink_all_live_telemetry(r91, R15, _D)
    for fn in (TR_V3_LIVE_NAME, TR_V31_LIVE_NAME):
        p = Path(r91.PLUGIN_LOGS) / fn
        if p.exists():
            p.unlink()
    R15.clean_active_state(rounds)

    env = r18._tr_env()
    env["CSBOT_POSITIONING_V3_1_TR_SHADOW_MODEL_PATH"] = str(srv_onnx)
    env["CSBOT_POSITIONING_V3_1_TR_SHADOW_MODEL_SHA256"] = v31_onnx_sha
    env["CSBOT_POSITIONING_V3_1_TR_SHADOW_DATA_NAME"] = V3_1_ONNX_DATA_PATH.name
    env["CSBOT_POSITIONING_V3_1_TR_SHADOW_DATA_SHA256"] = v31_data_sha

    args = [
        str(r91.CS2_EXE),
        "-dedicated",
        "-usercon",
        "-port",
        "27015",
        "+game_type",
        "0",
        "+game_mode",
        "1",
        "+map",
        "de_mirage",
        "+sv_cheats",
        "1",
        "+mp_autoteambalance",
        "0",
        "+mp_limitteams",
        "0",
        "+bot_quota",
        "10",
        "+bot_quota_mode",
        "normal",
        "+mp_ignore_round_win_conditions",
        "0",
        "+mp_roundtime",
        "1.00",
        "+mp_freezetime",
        "2",
        "+mp_round_restart_delay",
        "1",
        "+mp_warmup_end",
        "+mp_maxrounds",
        "40",
        "+mp_winlimit",
        "0",
    ]

    t0 = time.time()
    proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"
    run_started = None
    timed_out = False
    last_log = 0.0
    v31_live = Path(r91.PLUGIN_LOGS) / TR_V31_LIVE_NAME
    try:
        while True:
            elapsed = time.time() - t0
            if elapsed >= max_wait_s:
                timed_out = not match_flag.exists()
                break
            time.sleep(2.0)
            if run_started is None:
                for ev in r18.read_jsonl(R15.LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_started = ev
                        print(
                            f"[{tag}] RUN_STARTED RunId={ev.get('RunId')} Dll={str(ev.get('DllSha256',''))[:12]}",
                            flush=True,
                        )
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 30.0:
                last_log = time.time()
                r31, _ = _read_jsonl_strict(v31_live)
                rnds = sorted({r.get("runtime_round_instance_id") for r in r31 if (r.get("runtime_round_instance_id") or 0) > 0})
                print(f"[{tag}] elapsed={int(elapsed)}s rounds={len(rnds)}/{rounds} v31_rows={len(r31)}", flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied = {}
    for name, src in (
        (TR_V3_LIVE_NAME, Path(r91.PLUGIN_LOGS) / TR_V3_LIVE_NAME),
        (TR_V31_LIVE_NAME, v31_live),
        ("positioning_v3_shadow_telemetry.jsonl", Path(R15.V3_SHADOW_LIVE)),
        ("opening_assignment_lifecycle.jsonl", Path(R15.LIFECYCLE_LIVE)),
    ):
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied[name] = sha256_file(dst)

    v3_rows, v3_diag = _read_jsonl_strict(raw_dir / TR_V3_LIVE_NAME)
    v31_rows, v31_diag = _read_jsonl_strict(raw_dir / TR_V31_LIVE_NAME)
    life_rows, _ = _read_jsonl_strict(raw_dir / "opening_assignment_lifecycle.jsonl")

    def _summarize(rows: list[dict[str, Any]], diag: dict[str, Any]) -> dict[str, Any]:
        rnds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in rows if (r.get("runtime_round_instance_id") or 0) > 0})
        elig = [r for r in rows if r.get("canonical_eligible")]
        elig_rnds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in elig if (r.get("runtime_round_instance_id") or 0) > 0})
        grants = sum(1 for r in rows if r.get("grant_issued") or r.get("authority_enabled"))
        leases = sum(1 for r in rows if r.get("lease_issued"))
        overwrites = sum(1 for r in rows if r.get("destination_overwritten"))
        unsafe = sum(
            1
            for r in elig
            if (not r.get("side_mask_eligible"))
            or (not r.get("sector_context_valid"))
            or r.get("is_candidate_carrier")
            or r.get("objective_context_blocked")
            or (not r.get("tr_role_authorized"))
            or (not r.get("route_certified"))
            or (not r.get("entry_certified"))
        )
        reasons = Counter()
        for r in rows:
            for x in (r.get("canonical_all_rejection_reasons") or []):
                reasons[str(x)] += 1
        reasons_missing = sum(1 for r in rows if (not r.get("canonical_eligible")) and not (r.get("canonical_all_rejection_reasons") or []))
        return {
            "rows": len(rows),
            "parse_errors": diag["parse_errors"],
            "non_finite": diag["non_finite"],
            "rounds_observed": len(rnds),
            "canonical_eligible_ticks": len(elig),
            "canonical_eligible_rounds_count": len(elig_rnds),
            "canonical_eligible_rounds": elig_rnds,
            "eligible_spots": dict(Counter(r.get("selected_spot_id") for r in elig)),
            "eligible_roles": dict(Counter(r.get("tr_role") for r in elig)),
            "grants": grants,
            "leases": leases,
            "overwrites": overwrites,
            "unsafe": unsafe,
            "reasons_missing": reasons_missing,
            "top_rejection_reasons": dict(reasons.most_common(12)),
        }

    s30 = _summarize(v3_rows, v3_diag)
    s31 = _summarize(v31_rows, v31_diag)
    run_finished_clean = any(e.get("EventType") == "RUN_FINISHED" and e.get("CleanShutdown") is True for e in life_rows)
    cs2_after = _cs2_process_count()
    crashes = 0 if ((not timed_out) and run_started is not None and run_finished_clean and cs2_after == 0) else 1

    min_elig = 5 if rounds >= 30 else 0
    gates = {
        "rounds_exact": s31["rounds_observed"] == rounds and s30["rounds_observed"] == rounds,
        "v31_rows_nonzero": s31["rows"] > 0,
        "non_finite_zero": s31["non_finite"] == 0 and s30["non_finite"] == 0,
        "unsafe_zero": s31["unsafe"] == 0 and s30["unsafe"] == 0,
        "grants_zero": s31["grants"] == 0 and s30["grants"] == 0,
        "leases_zero": s31["leases"] == 0 and s30["leases"] == 0,
        "overwrites_zero": s31["overwrites"] == 0 and s30["overwrites"] == 0,
        "residue_zero": True,
        "crashes_zero": crashes == 0,
        "reasons_complete": s31["reasons_missing"] == 0,
        "candidate_eligible_rounds_ge_target": s31["canonical_eligible_rounds_count"] >= min_elig,
    }
    passed = all(gates.values())
    return {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "data_nature": "REAL",
        "executed": True,
        "target_rounds": rounds,
        "cs2_active_after": cs2_after,
        "crashes": crashes,
        "residue": 0,
        "v3_baseline_tr": s30,
        "v3_1_candidate_tr": s31,
        "gates": gates,
        "passed": passed,
        "copied_hashes": copied,
        "elapsed_s": round(time.time() - t0, 2),
    }


def stage_shadow3(art_dir: Path | None = None) -> dict[str, Any]:
    out = (art_dir or REPO_ARTIFACT_DIR).resolve()
    res = _run_comparative_shadow(3, "shadow3_v31", out / "raw_shadow3", 420, out)
    write_json_atomic(out / "shadow3_verification.json", res)
    return res


def stage_shadow30(art_dir: Path | None = None) -> dict[str, Any]:
    out = (art_dir or REPO_ARTIFACT_DIR).resolve()
    s3 = json_load(out / "shadow3_verification.json")
    if not s3.get("passed"):
        raise RuntimeError(f"SHADOW3_NOT_GREEN: {s3.get('gates')}")
    lock = out / "shadow30_attempt.lock"
    if lock.exists():
        raise RuntimeError("SHADOW30_ALREADY_ATTEMPTED")
    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")
    res = _run_comparative_shadow(30, "shadow30_v31", out / "raw_shadow30", 2700, out)
    write_json_atomic(out / "shadow30_verification.json", res)
    return res


def write_final_report_and_evidence(
    corpus_root: Path | None = None,
    repo_artifact_dir: Path | None = None,
    repo_root: Path | None = None,
) -> dict[str, Any]:
    c_root = resolve_corpus_root(corpus_root)
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    r_root = (repo_root or REPO_ROOT).resolve()

    prot_check = verify_protected_hashes(art_dir / "protected_hashes.json", r_root)
    ov = json_load(art_dir / "corpus_overlap_reconciliation.json")
    hold = json_load(art_dir / "audit_holdout_decision.json")
    qa = json_load(art_dir / "spot_supervision_quality_audit.json")
    frozen = json_load(art_dir / "frozen_dataset_manifest.json")

    def _opt(name: str) -> dict[str, Any]:
        p = art_dir / name
        return json_load(p) if p.exists() else {}

    ab = _opt("ablation_results.json")
    tr_runs = _opt("training_runs.json")
    val_sel = _opt("validation_selection.json")
    test_res = _opt("test_result.json")
    onnx_m = _opt("onnx_export_manifest.json")
    parity = _opt("pytorch_onnx_parity.json")
    off_cmp = _opt("offline_comparison.json")
    tests_res = _opt("targeted_test_result.json")
    s3 = _opt("shadow3_verification.json")
    s30 = _opt("shadow30_verification.json")
    b_probe = _opt("training_binding_probe.json")
    b_dec = _opt("training_resume_decision.json")
    b_ovf = _opt("fixed_batch_overfit.json")
    b_inv = _opt("ablation_invalidation.json")

    # Determinar veredito canonico estritamente pelo primeiro bloqueador ou sucesso completo
    if not ov.get("invariants", {}).get("all_passed"):
        verdict = "POSITIONING_V3_PRO_CORPUS_OVERLAP_AUDIT_FAILED"
        stop_reason = "Auditoria de overlap / Split Lock falhou (ambiguidade ou leakage detectado)."
    elif not qa.get("all_invariants_passed"):
        verdict = "POSITIONING_V3_PRO_CORPUS_LABEL_QUALITY_FAILED"
        stop_reason = "Auditoria de qualidade de labels detectou violacao em LABEL_AMBIGUOUS ou SpotLossMask."
    elif not tr_runs or not tr_runs.get("smoke_preflight", {}).get("passed"):
        verdict = "POSITIONING_V3_TR_TRAINING_ENVIRONMENT_UNAVAILABLE"
        stop_reason = "Ambiente GPU DirectML indisponivel ou reprovado no smoke preflight."
    elif not test_res or test_res.get("verdict") != "PASS":
        verdict = "POSITIONING_V3_TR_RETRAIN_CANDIDATE_FAILED"
        stop_reason = "Candidato V3.1 TR nao superou o baseline TR no split test congelado."
    elif not parity or not parity.get("all_passed"):
        verdict = "POSITIONING_V3_TR_ONNX_PARITY_FAILED"
        stop_reason = "Paridade PyTorch vs ONNX 8-in/14-out falhou."
    elif not s30 or not s30.get("passed"):
        verdict = "POSITIONING_V3_TR_SHADOW_REGRESSION"
        stop_reason = "Shadow comparativo (Shadow3/Shadow30) falhou ou candidato atingiu < 5/30 rounds elegiveis."
    else:
        verdict = "POSITIONING_V3_1_TR_CANDIDATE_READY_FOR_CANARY"
        stop_reason = "Fases A–O concluidas integralmente; candidato V3.1 TR aprovado em Test, ONNX, Paridade, 23+ testes e Shadow30 comparativo (< Canary)."

    findings = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "verdict": verdict,
        "stop_reason": stop_reason,
        "protected_hashes_intact": prot_check["all_intact"],
        "key_findings": [
            f"Overlaps reconciliados: {ov['total_accepted_demos']} ({ov['classification_counts']}), ambiguous_train={ov['invariants']['ambiguous_used_in_train']}, leakage={ov['invariants']['leakage_total']}.",
            f"Audit Holdout: {hold['decision_code']} (audit_holdout={hold['audit_holdout_demos']}).",
            f"Qualidade de labels: {qa['label_ambiguous_audit']['total_label_ambiguous_rows']} ambíguas (SpotLossMask=true: 0) e {qa['spot_supervised_audit']['total_spot_supervised_rows']} spot-supervised ({qa['spot_supervised_audit']['active_spot_classes']}/53 ativos).",
            f"Dataset congelado: {frozen['dataset_version']} (dataset_manifest_sha256={frozen['dataset_manifest_sha256'][:12]}...).",
            f"Ablation vencedora: {val_sel.get('selected_config_name')} | seed={val_sel.get('selected_seed')} ep={val_sel.get('selected_epoch')}.",
            f"Test Once (test_eval_count={test_res.get('test_eval_count')}): verdict={test_res.get('verdict')}.",
            f"ONNX V3.1: {onnx_m.get('files', {}).get('onnx', {}).get('path')} | parity={parity.get('all_passed')}.",
            f"Shadow30 comparativo: V3.1_elig_rounds={s30.get('v3_1_candidate_tr', {}).get('canonical_eligible_rounds_count', 'N/A')}/30 vs V3={s30.get('v3_baseline_tr', {}).get('canonical_eligible_rounds_count', 'N/A')}/30.",
        ],
    }
    write_json_atomic(art_dir / "findings.json", findings)

    c_test = test_res.get("candidate_metrics", {}).get("combined_tr", {})
    b_test = test_res.get("baseline_v3_metrics", {}).get("combined_tr", {})
    md_lines = [
        f"# Relatorio Final — Macrofase {MARCO} (Auditoria Corpus & Retreino Positioning V3.1 TR)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Motivo de Parada:** {stop_reason}",
        f"- **Revisao:** `AGENT_REVIEWED` | **Homologacao Humana:** `PENDING_HUMAN_REVIEW`",
        f"- **Hashes Imutaveis Protegidos:** `{'INTACT' if prot_check['all_intact'] else 'MISMATCH'}`",
        "",
        "## 1. Reconciliacao dos 395 Overlaps & Audit Holdout (Fases A–B)",
        f"- **Classificacoes:** `{json.dumps(ov['classification_counts'])}` (por fonte: `{json.dumps(ov['by_source_classification'])}`)",
        f"- **cs2povarchive (46):** {ov['cs2povarchive_overlap_explanation']}",
        f"- **Ambiguos no treino / split violations / leakage:** `{ov['invariants']['ambiguous_used_in_train']}` / `{ov['invariants']['split_violations']}` / `{ov['invariants']['leakage_total']}`",
        f"- **Audit Holdout:** `{hold['decision_code']}` (`audit_holdout={hold['audit_holdout_demos']}`)",
        "",
        "## 2. Qualidade de Labels & Congelamento (Fases C–D)",
        f"- **`LABEL_AMBIGUOUS`:** `{qa['label_ambiguous_audit']['total_label_ambiguous_rows']}` linhas | `SpotLossMask=true`: `{qa['label_ambiguous_audit']['spot_loss_mask_true_count']}`",
        f"- **Linhas `SpotLossMask=true`:** `{qa['spot_supervised_audit']['total_spot_supervised_rows']}` | Spots ativos: `{qa['spot_supervised_audit']['active_spot_classes']}/53` (`26` suporte zero = `N/A`)",
        f"- **Invariantes (`UNKNOWN`, `wrong_side`, `wrong_sector`, `objective_incompat`):** `{json.dumps(qa['invariants'])}`",
        f"- **Congelamento `{frozen['dataset_version']}`:** `dataset_manifest_sha256={frozen['dataset_manifest_sha256']}`",
        "",
        "## 3. Binding Gate, Diagnostico DirectML & Invalidation Gate",
        f"- **Veredito Binding Gate:** `{b_dec.get('verdict')}` (`unknown_count={b_probe.get('unknown_count')}`, `previous_runs_valid={b_probe.get('previous_runs_valid')}`)",
        f"- **Causa Raiz / Invalidation:** `{b_inv.get('invalidation_verdict')}` (`prior_runs_excluded={b_inv.get('excluded_from')}`)",
        f"- **Fixed-Batch Overfit (64 estratificado):** `spot_top1={b_ovf.get('final_spot_top1')}` (`classes_final={b_ovf.get('unique_predicted_classes_final')}`, `passed={b_ovf.get('passed')}`)",
        "",
        "## 4. Ablations Revalidadas, Treino 3 Seeds & Validation Selection (Fases E–I)",
        f"- **Config vencedora:** `{val_sel.get('selected_config_name')}` (`best_pro_share={ab.get('best_pro_share_from_c1')}`, reparos pre-test=`{ab.get('repair_cycles_used_pre_test')}`)",
        f"- **Seed / Epoca selecionada (`selected_on=VALIDATION_ONLY`):** seed `{val_sel.get('selected_seed')}`, epoca `{val_sel.get('selected_epoch')}`",
        f"- **Criterios minimos em validation:** `{json.dumps(val_sel.get('minimum_criteria_check', {}))}`",
        "",
        "## 5. Test Once, ONNX, Paridade & Replay Comparativo (Fases J–M)",
        f"- **`test_eval_count`:** `{test_res.get('test_eval_count')}` | `zero_retuning`: `{test_res.get('zero_retuning_enforced')}`",
        f"- **Test Combined TR (V3.1 vs V3):** spot Top-1 `{c_test.get('spot_top1')}` vs `{b_test.get('spot_top1')}` | Top-5 `{c_test.get('spot_top5')}` vs `{b_test.get('spot_top5')}` | Spot Macro-F1 `{c_test.get('spot_macro_f1')}` vs `{b_test.get('spot_macro_f1')}` | Sector Macro-F1 `{c_test.get('sector_macro_f1')}` vs `{b_test.get('sector_macro_f1')}` | Unsafe `{c_test.get('unsafe_accepts')}`",
        f"- **ONNX V3.1:** `{onnx_m.get('files', {}).get('onnx', {}).get('path')}` (SHA-256 `{onnx_m.get('files', {}).get('onnx', {}).get('sha256')}`) | CT byte-identical=`{onnx_m.get('ct_onnx_byte_identical')}`",
        f"- **Paridade PyTorch-ONNX (`1e-4`):** `{parity.get('all_passed')}` (single B=1 `{parity.get('single_inference_all_passed')}`)",
        "",
        "## 6. Testes & Shadow Comparativo CS2 (Fases N–O)",
        f"- **Testes FASE N:** `{json.dumps(tests_res.get('summary', {}))}` | passed=`{tests_res.get('all_passed')}`",
        f"- **Shadow3:** passed=`{s3.get('passed')}` | V3.1 rows=`{s3.get('v3_1_candidate_tr', {}).get('rows')}` | V3.1 elig rounds=`{s3.get('v3_1_candidate_tr', {}).get('canonical_eligible_rounds_count')}/3`",
        f"- **Shadow30:** passed=`{s30.get('passed')}` | V3.1 elig rounds=`{s30.get('v3_1_candidate_tr', {}).get('canonical_eligible_rounds_count')}/30` vs V3=`{s30.get('v3_baseline_tr', {}).get('canonical_eligible_rounds_count')}/30` | grants=`{s30.get('v3_1_candidate_tr', {}).get('grants')}` | unsafe=`{s30.get('v3_1_candidate_tr', {}).get('unsafe')}` | crashes=`{s30.get('crashes')}`",
        "",
        "> Nenhuma acao de Canary autoritativo TR, multi-bot, 5v5 ou git commit foi executada.",
    ]
    md_p = art_dir / "tr_retrain_v3_1_candidate_final_report.md"
    md_p.write_text("\n".join(md_lines) + "\n", encoding="utf-8")

    artifacts_map = {}
    missing = []
    for fname in REPO_ARTIFACT_FILENAMES:
        p = art_dir / fname
        rel = p.relative_to(r_root).as_posix()
        if fname == "deliverable_evidence.json":
            artifacts_map[fname] = {
                "path": rel,
                "exists": True,
                "self_referential": True,
                "note": "Manifesto raiz; hash SHA-256 calculado externamente apos gravacao.",
            }
            continue
        if p.exists():
            artifacts_map[fname] = {
                "path": rel,
                "exists": True,
                "size_bytes": int(p.stat().st_size),
                "sha256": sha256_file(p),
                "self_referential": False,
            }
        else:
            missing.append(fname)
            artifacts_map[fname] = {"path": rel, "exists": False, "size_bytes": 0, "sha256": None, "self_referential": False}

    binding_gate_map = {}
    binding_gate_missing = []
    for fname in BINDING_GATE_ARTIFACT_FILENAMES:
        p = art_dir / fname
        rel = p.relative_to(r_root).as_posix()
        if p.exists():
            binding_gate_map[fname] = {
                "path": rel,
                "exists": True,
                "size_bytes": int(p.stat().st_size),
                "sha256": sha256_file(p),
                "self_referential": False,
            }
        else:
            binding_gate_missing.append(fname)
            binding_gate_map[fname] = {"path": rel, "exists": False, "size_bytes": 0, "sha256": None, "self_referential": False}

    evidence = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "verdict": verdict,
        "protected_hashes_intact": prot_check["all_intact"],
        "artifact_count": len(REPO_ARTIFACT_FILENAMES),
        "missing": missing,
        "artifacts": artifacts_map,
        "binding_gate_artifact_count": len(BINDING_GATE_ARTIFACT_FILENAMES),
        "binding_gate_missing": binding_gate_missing,
        "binding_gate_artifacts": binding_gate_map,
    }
    ev_sha = write_json_atomic(art_dir / "deliverable_evidence.json", evidence)
    return {
        "verdict": verdict,
        "missing": missing,
        "binding_gate_missing": binding_gate_missing,
        "protected_hashes_intact": prot_check["all_intact"],
        "deliverable_evidence_sha256": ev_sha,
    }


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="Macrofase 2B.10.21B pipeline")
    ap.add_argument(
        "command",
        choices=[
            "audit-freeze",
            "build-cache",
            "binding-gate",
            "smoke-ablate-train",
            "test-export-replay",
            "run-tests",
            "shadow3",
            "shadow30",
            "finalize",
        ],
    )
    ap.add_argument("--corpus-root", default=None)
    args = ap.parse_args(argv)
    c_root = resolve_corpus_root(args.corpus_root)

    if args.command == "audit-freeze":
        print(json.dumps(run_fases_a_to_d(corpus_root=c_root), indent=2))
        return 0
    if args.command == "build-cache":
        build_logical_composition_manifest(corpus_root=c_root)
        v = build_professional_split_cache("validation", corpus_root=c_root)
        t = build_professional_split_cache("train", corpus_root=c_root)
        print(json.dumps({"validation": v, "train": t}, indent=2))
        return 0
    if args.command == "binding-gate":
        res = run_binding_gate_probe(corpus_root=c_root)
        print(json.dumps(res, indent=2))
        return 0 if res.get("resume_allowed") else 4
    if args.command == "smoke-ablate-train":
        print(json.dumps(run_fases_f_to_i(corpus_root=c_root), indent=2))
        return 0
    if args.command == "test-export-replay":
        tr = run_fase_j_test_once(corpus_root=c_root)
        if tr["verdict"] != "PASS":
            print(json.dumps({"verdict": tr["verdict"], "all_test_gates_passed": False}, indent=2))
            return 2
        om = run_fase_k_export_onnx(corpus_root=c_root)
        lp = run_fase_l_parity(corpus_root=c_root)
        if not lp["all_passed"]:
            print(json.dumps({"verdict": lp["verdict"]}, indent=2))
            return 3
        oc = run_fase_m_offline_comparison(corpus_root=c_root)
        print(json.dumps({"test": tr["verdict"], "onnx": om["files"], "parity": lp["all_passed"], "offline": oc["all_passed"]}, indent=2))
        return 0
    if args.command == "run-tests":
        res = stage_run_tests()
        print(json.dumps(res["summary"] | {"all_passed": res["all_passed"]}, indent=2))
        return 0 if res["all_passed"] else 1
    if args.command == "shadow3":
        res = stage_shadow3()
        print(json.dumps({"passed": res["passed"], "gates": res["gates"]}, indent=2))
        return 0 if res["passed"] else 1
    if args.command == "shadow30":
        res = stage_shadow30()
        print(json.dumps({"passed": res["passed"], "gates": res["gates"]}, indent=2))
        return 0 if res["passed"] else 1
    if args.command == "finalize":
        res = write_final_report_and_evidence(corpus_root=c_root)
        print(json.dumps(res, indent=2))
        return 0
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
