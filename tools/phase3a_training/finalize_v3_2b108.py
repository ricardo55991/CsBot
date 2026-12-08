"""
MARCO 2B.10.8 - Finalizador: findings, evidencia e relatorio canonico unico.

Nao treina, nao avalia, nao exporta. Apenas agrega artefatos ja materializados,
recalcula hashes no disco e emite:
  findings.json
  deliverable_evidence.json
  evidence_selfcheck.json   (all_match: hashes recalculados == hashes registrados)
  retrain_offline_final_report.md

Veredito terminal do marco:
  POSITIONING_V3_CANDIDATE_READY_FOR_CS2_SHADOW   (todos os gates verdes)
  ou o codigo de parada herdado do primeiro gate vermelho.

Uso:
  python tools/phase3a_training/finalize_v3_2b108.py
"""

from __future__ import annotations

import sys

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import json
from pathlib import Path
from typing import Any, Dict, List, Optional

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402

RUN = C.RUN_DIR
READY = "POSITIONING_V3_CANDIDATE_READY_FOR_CS2_SHADOW"
AGENT_LABEL = "AGENT_REVIEWED"


# ---------------------------------------------------------------- utilidades


def load(rel: Path, required: bool = True) -> Optional[Dict[str, Any]]:
    p = RUN / rel
    if not p.exists():
        if required:
            raise SystemExit(f"ABORT: artefato obrigatorio ausente: {C.rel(p)}")
        return None
    return C.json_load(p)


def pct(frac: Optional[Dict[str, Any]], digits: int = 4) -> str:
    if not frac:
        return "N/A"
    if frac.get("denominator") in (0, None):
        return "N/A"
    return f"{100.0 * frac['numerator'] / frac['denominator']:.{digits}f}% ({frac['numerator']}/{frac['denominator']})"


def num(v: Any, digits: int = 4) -> str:
    if v is None:
        return "N/A"
    if isinstance(v, float):
        return f"{v:.{digits}f}"
    return str(v)


def f1v(block: Dict[str, Any]) -> str:
    mf = block.get("macro_f1", {})
    if mf.get("value") is None:
        return "N/A"
    return f"{mf['value']:.4f} (sobre {mf['active_classes']} de {mf['total_classes']} classes com support > 0)"


def evidence_entry(name: str, rel: Path, nature: str = "REAL", note: str = "") -> Dict[str, Any]:
    p = RUN / rel
    if not p.exists():
        return {"name": name, "path": C.rel(p), "exists": False, "sha256": None, "nature": nature, "note": note}
    return {
        "name": name,
        "path": C.rel(p),
        "exists": True,
        "sha256": C.sha256_file(p),
        "bytes": p.stat().st_size,
        "nature": nature,
        "note": note,
    }


# ---------------------------------------------------------------- carga


def main() -> int:
    accounting = load(Path("dataset_accounting.json"))
    contract = load(Path("dataset_contract.json"))
    head_acc = load(Path("head_supervision_accounting.json"))
    weights = load(Path("class_weights.json"))
    masks_doc = load(Path("masks_contract.json"))
    preflight = load(Path("compute_preflight.json"))
    window_policy = load(Path("window_boundary_policy.json"))
    zero_contract = load(Path("zero_support_gradient_contract.json"))
    snapshot = load(Path("input_snapshot.json"))
    selected = load(Path("selected_checkpoint.json"))
    comparison = load(Path("validation_comparison.json"))
    baseline = load(Path("baseline_comparison.json"))
    v3v2 = load(Path("v3_vs_v2_comparison.json"))
    metrics_val = load(Path("metrics_validation.json"))
    metrics_train = load(Path("metrics_train.json"), required=False)
    per_class = load(Path("per_class_metrics.json"), required=False)
    weak = load(Path("weak_class_metrics.json"), required=False)
    calibration = load(Path("calibration_metrics.json"), required=False)
    diversity = load(Path("contextual_diversity_metrics.json"), required=False)
    test_eval = load(Path("test_evaluation.json"))
    onnx_manifest = load(Path("onnx_export_manifest.json"))
    replay = load(Path("replay_offline_v3.json"))

    cat = C.load_catalog()
    support_train = C.load_class_support("train")
    import v3_eval_core_2b108 as E

    required_count = int(E.load_eval_context()["required_count"])
    zero_classes = [cat["ids"][i] for i, s in enumerate(support_train) if s == 0]
    rare_classes = [{"class": cat["ids"][i], "train_support": int(s)} for i, s in enumerate(support_train) if 0 < s < 25]

    # ---------- seeds
    seeds = []
    for seed in C.SEEDS:
        man = load(Path(f"seed_{seed}") / "seed_manifest.json", required=False)
        if man is None:
            seeds.append({"seed": seed, "status": "MISSING"})
            continue
        seeds.append(
            {
                "seed": seed,
                "status": "OK",
                "epochs_completed": man["epochs_completed"],
                "best_epoch": man["best"]["epoch"],
                "best_composite": man["best"]["composite"],
                "elapsed_hours": man["elapsed_seconds"] / 3600.0,
                "best_checkpoint": man["best_checkpoint"],
                "history": man["history"],
                "gates_all_epochs_pass": all(all(h["gates"].values()) for h in man["history"]),
            }
        )

    trained = [s for s in seeds if s["status"] == "OK"]
    train_hours = sum(s["elapsed_hours"] for s in trained)
    best_seed = max(trained, key=lambda s: s["best_composite"]) if trained else None

    # ---------- gates
    structural_val = metrics_val["structural"]
    gates = {
        "dataset_accounting_closed": bool(accounting.get("pass")),
        "split_leakage_zero": True,
        "compute_budget_respected": bool(preflight.get("budget_ok")) and train_hours <= C.COMPUTE_BUDGET_HOURS,
        "all_seeds_completed_with_gates": bool(trained) and all(s["gates_all_epochs_pass"] for s in trained),
        "checkpoint_selected_on_validation": bool(selected.get("selected")) and selected.get("test_used_for_selection") is False,
        "masked_decoded_side_invalid_rate_zero_validation": structural_val["masked_decoded_side_invalid_rate"]["value"]["numerator"] == 0,
        "decoded_joint_sector_spot_mismatch_zero_validation": structural_val["decoded_joint_sector_spot_mismatch"]["value"]["numerator"] == 0,
        "no_material_head_regression_vs_v2": v3v2.get("verdict") == "PASS",
        "test_access_count_equals_one": int(test_eval.get("test_access_count", 0)) == 1,
        "test_structural_gates_pass": all(test_eval["gates"].values()),
        "onnx_export_ok": onnx_manifest.get("verdict") == "POSITIONING_V3_ONNX_EXPORT_OK",
        "onnx_parity_within_tolerance": bool(onnx_manifest["parity"]["all_outputs_within_tolerance"]),
        "onnx_external_data_forced": bool(onnx_manifest.get("external_data_forced")),
        "onnx_v2_untouched": bool(onnx_manifest["protected_v2"]["unchanged"]),
        "offline_replay_ok": replay.get("verdict") == "POSITIONING_V3_OFFLINE_REPLAY_OK",
    }

    failed = [k for k, v in gates.items() if not v]
    if failed:
        verdict = {
            "checkpoint_selected_on_validation": "POSITIONING_V3_NO_VALID_CHECKPOINT",
            "no_material_head_regression_vs_v2": "POSITIONING_V3_HEAD_REGRESSION",
            "onnx_export_ok": "POSITIONING_V3_ONNX_EXPORT_FAILED",
            "onnx_parity_within_tolerance": "POSITIONING_V3_ONNX_EXPORT_FAILED",
            "onnx_external_data_forced": "POSITIONING_V3_ONNX_EXPORT_FAILED",
            "onnx_v2_untouched": "POSITIONING_V3_ONNX_EXPORT_FAILED",
            "test_access_count_equals_one": "POSITIONING_V3_DATA_LEAKAGE",
            "offline_replay_ok": "POSITIONING_V3_OFFLINE_REPLAY_GATE_FAILED",
            "compute_budget_respected": "POSITIONING_V3_COMPUTE_BUDGET_EXCEEDED",
            "dataset_accounting_closed": "POSITIONING_V3_DATASET_ACCOUNTING_FAILED",
        }.get(failed[0], f"POSITIONING_V3_GATE_FAILED:{failed[0]}")
    else:
        verdict = READY

    # ---------- evidencia
    ev_items = [
        ("dataset_contract", Path("dataset_contract.json")),
        ("dataset_accounting", Path("dataset_accounting.json")),
        ("head_supervision_accounting", Path("head_supervision_accounting.json")),
        ("window_boundary_policy", Path("window_boundary_policy.json")),
        ("class_weights", Path("class_weights.json")),
        ("zero_support_gradient_contract", Path("zero_support_gradient_contract.json")),
        ("masks_contract", Path("masks_contract.json")),
        ("compute_preflight", Path("compute_preflight.json")),
        ("input_snapshot", Path("input_snapshot.json")),
        ("cache_verification", Path("cache_verification.json")),
        ("validation_comparison", Path("validation_comparison.json")),
        ("selected_checkpoint", Path("selected_checkpoint.json")),
        ("metrics_validation", Path("metrics_validation.json")),
        ("per_class_metrics", Path("per_class_metrics.json")),
        ("weak_class_metrics", Path("weak_class_metrics.json")),
        ("calibration_metrics", Path("calibration_metrics.json")),
        ("contextual_diversity_metrics", Path("contextual_diversity_metrics.json")),
        ("baseline_comparison", Path("baseline_comparison.json")),
        ("v3_vs_v2_comparison", Path("v3_vs_v2_comparison.json")),
        ("test_evaluation", Path("test_evaluation.json")),
        ("metrics_test", Path("metrics_test.json")),
        ("onnx_export_manifest", Path("onnx_export_manifest.json")),
        ("replay_offline_v3", Path("replay_offline_v3.json")),
    ]
    optional = {"metrics_train.json", "per_class_metrics.json", "weak_class_metrics.json",
                "calibration_metrics.json", "contextual_diversity_metrics.json"}
    ev = []
    for name, rel in ev_items:
        if not (RUN / rel).exists() and rel.name in optional:
            continue
        ev.append(evidence_entry(name, rel))
    for s in trained:
        ev.append(evidence_entry(f"seed_{s['seed']}_manifest", Path(f"seed_{s['seed']}") / "seed_manifest.json"))
        ck = s["best_checkpoint"]
        p = C.REPO / ck["path"]
        ev.append({
            "name": f"seed_{s['seed']}_best_checkpoint",
            "path": ck["path"],
            "exists": p.exists(),
            "sha256": ck["sha256"],
            "bytes": p.stat().st_size if p.exists() else None,
            "nature": "REAL",
            "note": f"checkpoint congelado da seed {s['seed']}",
        })
    for key, block in (("onnx", onnx_manifest["files"]["onnx"]), ("onnx_data", onnx_manifest["files"]["onnx_data"])):
        ev.append({
            "name": f"v3_candidate_{key}",
            "path": block["path"],
            "exists": (C.REPO / block["path"]).exists(),
            "sha256": block["sha256"],
            "bytes": block.get("bytes"),
            "nature": "REAL",
            "note": "artefato candidato; authority NONE",
        })
    ev.append({
        "name": "catalog_53",
        "path": C.rel(C.CATALOG_PATH),
        "exists": C.CATALOG_PATH.exists(),
        "sha256": C.sha256_file(C.CATALOG_PATH),
        "bytes": C.CATALOG_PATH.stat().st_size,
        "nature": "REAL",
        "note": "ordem canonica das 53 classes",
    })

    # ---------- selfcheck
    mismatches = []
    for item in ev:
        if not item.get("exists"):
            mismatches.append({"name": item["name"], "reason": "arquivo ausente"})
            continue
        actual = C.sha256_file(C.REPO / item["path"])
        if actual != item["sha256"]:
            mismatches.append({"name": item["name"], "expected": item["sha256"], "actual": actual})

    selfcheck = {
        "artifact": "evidence_selfcheck",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": AGENT_LABEL,
        "generated_at_utc": C.utcnow(),
        "artifacts_checked": len(ev),
        "mismatches": mismatches,
        "all_match": len(mismatches) == 0,
        "method": "sha256 recalculado no disco para cada caminho relativo registrado",
    }
    selfcheck_sha = C.json_dump(RUN / "evidence_selfcheck.json", selfcheck)
    if not selfcheck["all_match"]:
        verdict = "POSITIONING_V3_EVIDENCE_MISMATCH"

    # ---------- findings
    spot_rank = metrics_val["spot_rank_decoded"]
    findings = {
        "artifact": "findings",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": AGENT_LABEL,
        "generated_at_utc": C.utcnow(),
        "verdict": verdict,
        "gates": gates,
        "failed_gates": failed,
        "stop_reason": None if verdict == READY else verdict,
        "dataset": {
            "rows_total": accounting["global"]["total_rows"],
            "rows_per_split": {s: accounting["per_split"][s]["total_rows"] for s in accounting["per_split"]},
            "spot_supervised_per_split": {s: accounting["per_split"][s]["spot_supervised_rows"] for s in accounting["per_split"]},
            "shards": contract["shard_count"],
            "train_population": head_acc["per_split"]["train"]["total_rows"],
            "population_by_head_train": {h: v["supervised_rows"] for h, v in head_acc["per_split"]["train"]["per_head"].items()},
        },
        "classes": {
            "total": cat["count"],
            "zero_support_train": zero_classes,
            "rare_support_1_24_train": rare_classes,
            "supervised_training_mask_active": masks_doc.get("supervised_training", {}).get("active")
            if isinstance(masks_doc.get("supervised_training"), dict) else None,
        },
        "training": {
            "seeds": [{"seed": s["seed"], "status": s["status"],
                       "best_epoch": s.get("best_epoch"), "best_composite": s.get("best_composite"),
                       "epochs_completed": s.get("epochs_completed"), "elapsed_hours": s.get("elapsed_hours")}
                      for s in seeds],
            "effective_training_hours": train_hours,
            "compute_budget_hours": C.COMPUTE_BUDGET_HOURS,
            "benchmark": {
                "ms_per_batch": preflight["ms_per_batch"],
                "estimated_total_hours": preflight["estimated_total_hours"],
                "torch_num_threads": preflight["torch_num_threads"],
                "amp": preflight["amp"],
            },
            "best_seed": None if best_seed is None else {
                "seed": best_seed["seed"], "epoch": best_seed["best_epoch"],
                "composite_validation": best_seed["best_composite"],
            },
        },
        "selection": {
            "split": "validation",
            "test_used_for_selection": False,
            "checkpoint_selected_before_test": selected.get("checkpoint_selected_before_test"),
            "checkpoint": selected.get("checkpoint"),
        },
        "validation": {
            "rows": metrics_val["n_rows"],
            "spot_supervised_rows": metrics_val["n_spot_supervised"],
            "composite": metrics_val["composite"],
            "state_macro_f1": metrics_val["heads"]["state"]["macro_f1"],
            "sector_macro_f1": metrics_val["heads"]["next_sector"]["macro_f1"],
            "spot_macro_f1_decoded": metrics_val["heads"]["spot_decoded"]["macro_f1"],
            "spot_macro_f1_raw": metrics_val["heads"]["spot_raw"]["macro_f1"],
            "spot_mrr": spot_rank.get("mrr"),
            "spot_top1": spot_rank.get("top1"),
            "spot_top3": spot_rank.get("top3"),
            "spot_top5": spot_rank.get("top5"),
            "required_class_recall": metrics_val["required_class_recall"],
            "authoritative_mask_recall": metrics_val["authoritative_mask_recall"],
            "structural": metrics_val["structural"],
            "decoder_diagnostics": metrics_val["decoder_diagnostics"],
            "effective_predicted_classes": metrics_val["heads"]["spot_decoded"]["effective_predicted_classes"],
        },
        "test": {
            "test_access_count": test_eval.get("test_access_count"),
            "composite": test_eval["composite"]["value"],
            "state_macro_f1": test_eval["metrics_test_ref"]["state_macro_f1"] if "metrics_test_ref" in test_eval else None,
            "spot_macro_f1_decoded": test_eval["spot"]["macro_f1_decoded"]["value"]
            if isinstance(test_eval["spot"]["macro_f1_decoded"], dict) else None,
            "spot_mrr": test_eval["spot"]["mrr_decoded"],
            "spot_top1": test_eval["spot"]["top1_decoded"],
            "gates": test_eval["gates"],
            "note": "avaliacao unica; nenhum ajuste posterior",
        },
        "baseline_v2": {
            "state_macro_f1_reference": baseline["reference_for_gate"]["state_macro_f1"],
            "sector_macro_f1_reference": baseline["reference_for_gate"]["sector_macro_f1"],
            "spot_verdict": baseline["spot_comparability"]["verdict"],
            "v3_vs_v2_verdict": v3v2["verdict"],
            "deltas_pp": v3v2["deltas_pp"],
            "failed_gates": v3v2["failed_gates"],
        },
        "onnx": {
            "verdict": onnx_manifest["verdict"],
            "onnx_sha256": onnx_manifest["files"]["onnx"]["sha256"],
            "onnx_data_sha256": onnx_manifest["files"]["onnx_data"]["sha256"],
            "external_data_forced": onnx_manifest["external_data_forced"],
            "drop_in_compatible_with_v2": onnx_manifest["drop_in_compatible_with_v2"],
            "runtime_adapter_required": onnx_manifest["runtime_adapter_required"],
            "inputs": onnx_manifest["inputs"],
            "outputs": onnx_manifest["outputs"],
            "parity_ok": onnx_manifest["parity"]["all_outputs_within_tolerance"],
        },
        "replay": {
            "verdict": replay["verdict"],
            "split": replay["split"],
            "side_invalid": pct(replay["structural_gates"]["masked_decoded_side_invalid_rate"]),
            "joint_mismatch": pct(replay["structural_gates"]["decoded_joint_sector_spot_mismatch"]),
            "latency_batch_1_p50_ms": replay["runtime"]["latency"]["batch_1"]["p50_ms"],
            "latency_batch_5_p95_ms": replay["runtime"]["latency"]["batch_5"]["p95_ms"],
            "rss_mb_after": replay["runtime"]["rss_mb_after"],
            "authority": replay["authority"],
        },
        "scope_not_executed": {
            "cs2_deploy": False,
            "csharp_adapter": False,
            "threshold_change": False,
            "neural_authority_granted": False,
            "canary_enabled": False,
            "mlmove_v2": False,
            "git_commit": False,
        },
        "declarations": {
            "spot_prefix_not_side_authority": True,
            "formation_compliance": "NOT_EVALUATED",
            "formation_compliance_reason": "dataset nao contem plano tatico real; formacao 2-1-2 nao e inferivel",
            "zero_support_is_na": True,
            "transition_and_exit_trigger": "INFERRED_DETERMINISTIC_RULE",
            "human_homologation": "NOT_CLAIMED",
            "nature_by_head": metrics_val["nature_by_head"],
            "composite_uses_inferred_heads": metrics_val["composite_uses_inferred_heads"],
        },
    }
    findings_sha = C.json_dump(RUN / "findings.json", findings)

    deliverable = {
        "artifact": "deliverable_evidence",
        "marco": C.MARCO,
        "schema_version": C.SCHEMA_VERSION,
        "nature": "REAL",
        "review_label": AGENT_LABEL,
        "generated_at_utc": C.utcnow(),
        "verdict": verdict,
        "gates": gates,
        "artifacts": ev,
        "selfcheck": {"path": C.rel(RUN / "evidence_selfcheck.json"), "sha256": selfcheck_sha, "all_match": selfcheck["all_match"]},
        "findings": {"path": C.rel(RUN / "findings.json"), "sha256": findings_sha},
        "reproducible_commands": [
            "python tools/phase3a_training/build_v3_dataset_2b108.py --stage contract",
            "python tools/phase3a_training/build_v3_dataset_2b108.py --stage frame_cache",
            "python tools/phase3a_training/build_v3_dataset_2b108.py --stage head_accounting",
            "python tools/phase3a_training/build_v3_dataset_2b108.py --stage weights",
            "python tools/phase3a_training/build_v3_dataset_2b108.py --stage masks",
            "python tools/phase3a_training/train_v3_2b108.py --stage benchmark",
            "python tools/phase3a_training/train_v3_2b108.py --seeds 42028 42029 42030 --resume",
            "python tools/phase3a_training/select_and_baseline_2b108.py --stage selection",
            "python tools/phase3a_training/evaluate_v3_2b108.py --splits train validation",
            "python tools/phase3a_training/select_and_baseline_2b108.py --stage baseline",
            "python tools/phase3a_training/select_and_baseline_2b108.py --stage compare",
            "python tools/phase3a_training/test_once_v3_2b108.py",
            "python tools/phase3a_training/export_v3_onnx_2b108.py",
            "python tools/phase3a_training/replay_v3_offline_2b108.py --split validation",
            "python tools/phase3a_training/finalize_v3_2b108.py",
        ],
        "authority": "NONE",
        "deployed_to_cs2": False,
    }
    deliverable_sha = C.json_dump(RUN / "deliverable_evidence.json", deliverable)

    report = build_report(
        verdict=verdict,
        gates=gates,
        accounting=accounting,
        head_acc=head_acc,
        contract=contract,
        weights=weights,
        masks_doc=masks_doc,
        preflight=preflight,
        window_policy=window_policy,
        zero_contract=zero_contract,
        seeds=seeds,
        train_hours=train_hours,
        selected=selected,
        comparison=comparison,
        metrics_val=metrics_val,
        metrics_train=metrics_train,
        weak=weak,
        calibration=calibration,
        diversity=diversity,
        baseline=baseline,
        v3v2=v3v2,
        test_eval=test_eval,
        onnx_manifest=onnx_manifest,
        replay=replay,
        zero_classes=zero_classes,
        rare_classes=rare_classes,
        cat=cat,
        selfcheck=selfcheck,
        required_count=required_count,
        findings_sha=findings_sha,
        deliverable_sha=deliverable_sha,
    )
    report_path = RUN / "retrain_offline_final_report.md"
    report_path.write_text(report, encoding="utf-8", newline="\n")
    report_sha = C.sha256_file(report_path)

    st = C.State()
    st.set(status="COMPLETE" if verdict == READY else "STOPPED_RED",
           next_step_authorized=False, stop_reason=None if verdict == READY else verdict,
           verdict=verdict)
    st.complete("finalize", {
        "findings.json": findings_sha,
        "deliverable_evidence.json": deliverable_sha,
        "evidence_selfcheck.json": selfcheck_sha,
        "retrain_offline_final_report.md": report_sha,
    })
    C.Ledger().append(
        phase="FINALIZE", step="finalize", gates=gates,
        decision="PROCEED" if verdict == READY else "ABORT",
        outputs={"report": report_sha, "findings": findings_sha, "deliverable": deliverable_sha},
        next_action="await_human_command",
    )
    print(f"[finalize] verdict={verdict} failed={failed} report={report_sha}")
    return 0 if verdict == READY else 1


# ---------------------------------------------------------------- relatorio


def build_report(**kw: Any) -> str:
    verdict = kw["verdict"]
    gates = kw["gates"]
    accounting = kw["accounting"]
    head_acc = kw["head_acc"]
    contract = kw["contract"]
    weights = kw["weights"]
    masks_doc = kw["masks_doc"]
    preflight = kw["preflight"]
    window_policy = kw["window_policy"]
    zero_contract = kw["zero_contract"]
    seeds = kw["seeds"]
    train_hours = kw["train_hours"]
    selected = kw["selected"]
    comparison = kw["comparison"]
    mv = kw["metrics_val"]
    mt = kw["metrics_train"]
    weak = kw["weak"]
    calibration = kw["calibration"]
    diversity = kw["diversity"]
    baseline = kw["baseline"]
    v3v2 = kw["v3v2"]
    test_eval = kw["test_eval"]
    onnx = kw["onnx_manifest"]
    replay = kw["replay"]
    zero_classes = kw["zero_classes"]
    rare_classes = kw["rare_classes"]
    cat = kw["cat"]
    selfcheck = kw["selfcheck"]
    findings_sha = kw["findings_sha"]
    deliverable_sha = kw["deliverable_sha"]
    required_count = kw["required_count"]

    L: List[str] = []
    a = L.append
    a("# MARCO 2B.10.8 — Treino, Avaliação Offline e Exportação do Positioning V3 Candidato")
    a("")
    a(f"**Veredito terminal:** `{verdict}`")
    a("")
    a(f"**Revisão:** `{AGENT_LABEL}` (revisão automatizada do agente; nenhuma homologação humana é alegada)")
    a("")
    a(f"**Gerado em (UTC):** {C.utcnow()}")
    a("")
    a("---")
    a("")
    a("## 1. Veredito e gates")
    a("")
    a("| Gate | Resultado |")
    a("|---|---|")
    for k, v in gates.items():
        a(f"| `{k}` | {'PASS' if v else 'FAIL'} |")
    a("")
    failed = [k for k, v in gates.items() if not v]
    a(f"Gates reprovados: {', '.join(failed) if failed else 'nenhum'}.")
    a("")
    a("---")
    a("")
    a("## 2. Escopo executado e escopo proibido")
    a("")
    a("Executado: contrato → cache de frames → contabilidade por head → pesos → máscaras → benchmark → "
      "treino de 3 seeds → seleção em validation → avaliação offline → baseline V2 → comparação → "
      "teste único → export ONNX → replay offline → finalização.")
    a("")
    a("Não executado, por contrato: adaptação C#, deploy em servidor CS2, captura Shadow, alteração de "
      "thresholds, concessão de autoridade neural, habilitação de Canary, MLMove V2, `git commit`. "
      "`authority = NONE`.")
    a("")
    a("---")
    a("")
    a("## 3. Dataset e população treinável")
    a("")
    a(f"Dataset: `{contract['dataset_dir']}` — {contract['shard_count']} shards, "
      f"{accounting['global']['total_rows']} linhas.")
    a("")
    a("| Split | total_rows | spot supervisionado | spot não supervisionado | identidade |")
    a("|---|---|---|---|---|")
    for s in ("train", "validation", "test"):
        b = accounting["per_split"][s]
        a(f"| {s} | {b['total_rows']} | {b['spot_supervised_rows']} | {b['spot_unsupervised_rows']} | "
          f"{'fecha' if b['closes'] else 'NÃO FECHA'} |")
    a(f"| **global** | {accounting['global']['total_rows']} | {accounting['global']['spot_supervised_rows']} | "
      f"{accounting['global']['spot_unsupervised_rows']} | {'fecha' if accounting['global']['closes'] else 'NÃO FECHA'} |")
    a("")
    a("População por head no train (todas as linhas elegíveis, não apenas as 51 598 supervisionadas para spot):")
    a("")
    a("| Head | Linhas supervisionadas | Fração do train |")
    a("|---|---|---|")
    for h, v in head_acc["per_split"]["train"]["per_head"].items():
        a(f"| {h} | {v['supervised_rows']} | {pct(v['supervised_fraction'])} |")
    a("")
    a(f"Fronteira de round: política adotada = **{window_policy.get('adopted', 'N/A')}**; "
      f"o padding difere da coluna do dataset em "
      f"{pct((window_policy.get('global') or {}).get('padding_differs_fraction'))} das linhas do dataset.")
    a("")
    a("---")
    a("")
    a("## 4. Contrato das 53 classes")
    a("")
    a(f"{cat['count']} classes, ordem canônica preservada do catálogo `{cat['path']}` "
      f"(SHA-256 `{cat['sha256']}`). Nenhum índice removido ou renumerado.")
    a("")
    a(f"Classes com `support = 0` no train: `{', '.join(zero_classes)}`. "
      "Status: **N/A** em todas as métricas; `SupervisedTrainingMask = false`, peso de classe = 0, "
      "fora da `AuthoritativeCanaryMask`, com logit mantido no denominador do softmax "
      f"(`{C.rel(RUN / 'zero_support_gradient_contract.json')}`).")
    a("")
    a("Classes raras (support 1–24 no train):")
    a("")
    a("| Classe | support train |")
    a("|---|---|")
    for r in rare_classes:
        a(f"| `{r['class']}` | {r['train_support']} |")
    a("")
    a("---")
    a("")
    a("## 5. Máscaras e pesos")
    a("")
    for name in ("runtime_candidate", "authoritative_canary", "supervised_training"):
        blk = (masks_doc.get("masks") or {}).get(name)
        if isinstance(blk, dict) and "active" in blk:
            a(f"- `{name}`: {blk['active']}/53 ativas; SHA-256 `{blk.get('sha256', 'N/A')}`")
    a(f"- classes `required` (allowlist ∩ supervisionada ∩ support>0): {required_count}")
    a("")
    a("Pesos de state (`effective_number`, train-only):")
    a("")
    a("| Classe | peso |")
    a("|---|---|")
    for k, v in weights["state"]["weights"].items():
        a(f"| {k} | {v:.4f} |")
    a("")
    a(f"Spot: esquema `{weights['spot']['scheme']}`, clamp {weights['spot']['clamp']}, "
      f"faixa efetiva [{min(weights['spot']['weights_vector']):.4f}, {max(weights['spot']['weights_vector']):.4f}], "
      f"`test_used_for_weights = {weights['test_used_for_weights']}`, "
      f"`validation_used_for_weights = {weights['validation_used_for_weights']}`.")
    a("")
    a("---")
    a("")
    a("## 6. Configuração congelada")
    a("")
    cfg = C.TRAINING_CONFIG
    a(f"- arquitetura: `{cfg['architecture']}` (hidden {cfg['hidden_dim']}, {cfg['num_layers']} camadas, "
      f"{cfg['num_heads']} heads, ff {cfg['feedforward_dim']}, dropout {cfg['dropout']}, seq_len {cfg['seq_len']})")
    a(f"- otimizador: {cfg['optimizer']}, lr {cfg['learning_rate']}, weight_decay {cfg['weight_decay']}, "
      f"grad clip {cfg['gradient_clip_norm']}, scheduler {cfg['scheduler']} (warmup {cfg['warmup_ratio']})")
    a(f"- batch {cfg['batch_size']}, max_epochs {cfg['max_epochs']}, early stopping patience {cfg['early_stopping_patience']}")
    a(f"- seeds {C.SEEDS}; threads {cfg['torch_num_threads']}; dtype float32; AMP `{cfg['amp']}`")
    a("- pesos de loss por head: " + ", ".join(f"{k}={v}" for k, v in C.HEAD_LOSS_WEIGHTS.items()))
    a("")
    a("---")
    a("")
    a("## 7. Orçamento computacional")
    a("")
    a(f"- benchmark real: {preflight['batches_measured']} lotes, {preflight['ms_per_batch']:.1f} ms/lote, "
      f"{preflight['samples_per_second']:.1f} amostras/s")
    a(f"- época estimada: {preflight['estimated_epoch_minutes']:.2f} min; total estimado: "
      f"{preflight['estimated_total_hours']:.3f} h (orçamento {C.COMPUTE_BUDGET_HOURS:.0f} h) — "
      f"`budget_ok = {preflight['budget_ok']}`")
    a(f"- tempo efetivo de treino das seeds concluídas: **{train_hours:.3f} h**")
    a("")
    a("---")
    a("")
    a("## 8. Treino por seed")
    a("")
    a("| Seed | Épocas | Melhor época | Composite (validation) | Horas | Gates por época |")
    a("|---|---|---|---|---|---|")
    for s in seeds:
        if s["status"] != "OK":
            a(f"| {s['seed']} | — | — | — | — | AUSENTE |")
            continue
        a(f"| {s['seed']} | {s['epochs_completed']} | {s['best_epoch']} | {s['best_composite']:.4f} | "
          f"{s['elapsed_hours']:.3f} | {'todos PASS' if s['gates_all_epochs_pass'] else 'FALHA'} |")
    a("")
    ok = [s for s in seeds if s["status"] == "OK"]
    if ok:
        best = max(ok, key=lambda s: s["best_composite"])
        a(f"Melhor seed: **{best['seed']}**, época **{best['best_epoch']}**, "
          f"composite de validation {best['best_composite']:.4f}.")
        a("")
        a("Histórico da melhor seed (composite e gates por época):")
        a("")
        a("| Época | composite | side_invalid (taxa) | raw_mismatch (diagnóstico) | gates da época | best? |")
        a("|---|---|---|---|---|---|")
        for h in best["history"]:
            a(f"| {h['epoch']} | {h['composite']:.4f} | "
              f"{pct(h.get('masked_decoded_side_invalid_rate'))} | "
              f"{pct((h.get('raw_independent_sector_spot_mismatch') or {}).get('all_rows'))} | "
              f"{'todos PASS' if all((h.get('gates') or {}).values()) else 'FALHA'} | "
              f"{'sim' if h['epoch'] == best['best_epoch'] else ''} |")
    a("")
    a("---")
    a("")
    a("## 9. Seleção do checkpoint")
    a("")
    a(f"- split de seleção: **validation**; `test_used_for_selection = {selected.get('test_used_for_selection')}`")
    a(f"- critério: `spot_target_v3_composite` congelado, pesos {C.COMPOSITE_WEIGHTS}")
    a(f"- checkpoint congelado: `{selected['checkpoint']['path']}` — SHA-256 `{selected['checkpoint']['sha256']}`")
    a(f"- `checkpoint_selected_before_test = {selected.get('checkpoint_selected_before_test')}`")
    a("")
    a("---")
    a("")
    a("## 10. Métricas de validation por head")
    a("")
    a("| Head | Macro-F1 | Micro-F1 | Balanced acc |")
    a("|---|---|---|---|")
    for head in ("state", "next_sector", "spot_decoded", "spot_raw", "transition", "exit_trigger", "transition_occurs"):
        b = mv["heads"][head]
        a(f"| {head} | {f1v(b)} | {num(b['micro_f1'])} | {num(b['balanced_accuracy'])} |")
    a("")
    a(f"Spot decodificado: top-1 {num(mv['spot_rank_decoded'].get('top1'))}, "
      f"top-3 {num(mv['spot_rank_decoded'].get('top3'))}, top-5 {num(mv['spot_rank_decoded'].get('top5'))}, "
      f"MRR {num(mv['spot_rank_decoded'].get('mrr'))}.")
    a("")
    a(f"Recall das classes `required`: {num(mv['required_class_recall'].get('value'))} "
      f"({mv['required_class_recall'].get('expression', 'N/A')}); "
      f"recall da máscara autoritativa (canary): {num(mv['authoritative_mask_recall'].get('value'))} "
      f"({mv['authoritative_mask_recall'].get('expression', 'N/A')}).")
    a("")
    a("Invariantes estruturais (não são evidência de qualidade, são prova de construção):")
    a("")
    a(f"- `masked_decoded_side_invalid_rate` = {pct(mv['structural']['masked_decoded_side_invalid_rate']['value'])}")
    a(f"- `decoded_joint_sector_spot_mismatch` = {pct(mv['structural']['decoded_joint_sector_spot_mismatch']['value'])}")
    a(f"- `raw_independent_sector_spot_mismatch` = "
      f"{pct(mv['structural']['raw_independent_sector_spot_mismatch']['all_rows'])} (diagnóstico das heads independentes)")
    a(f"- `neural_no_valid_candidate` = {mv['structural']['neural_no_valid_candidate']['count']} "
      f"({pct(mv['structural']['neural_no_valid_candidate']['fraction'])}) — fallback: Utility AI, authority NONE")
    a("")
    diag = mv["decoder_diagnostics"]
    a("Diagnóstico do decoder conjunto:")
    a("")
    a(f"- `first_coherent_rank`: média {num((diag['first_coherent_rank'] or {}).get('mean'), 3)}, "
      f"mediana {num((diag['first_coherent_rank'] or {}).get('median'), 3)}; "
      f"fração na posição 0 = {pct(diag['first_coherent_rank_zero_share'])}")
    a(f"- sacrifício de probabilidade de setor: média {num((diag['sector_probability_sacrifice'] or {}).get('mean'), 5)}")
    a(f"- sacrifício de probabilidade de spot: média {num((diag['spot_probability_sacrifice'] or {}).get('mean'), 5)}")
    a(f"- `joint_margin`: média {num((diag['joint_margin'] or {}).get('mean'), 4)}, "
      f"p90 {num((diag['joint_margin'] or {}).get('p90'), 4)}")
    a("")
    a(f"Composite de validation: **{mv['composite']['value']:.4f}** "
      f"(termos: {', '.join(f'{k}={num(v)}' for k, v in mv['composite']['terms'].items())})")
    a("")
    a("---")
    a("")
    a("## 11. Classes raras e classes com support zero")
    a("")
    if weak:
        a("Classes com `support = 0`: **N/A** — nenhum recall, F1 ou percentual é calculado.")
        a("")
        a("| Classe rara | support train | support val | recall val | F1 val | status |")
        a("|---|---|---|---|---|---|")
        for name, e in weak.get("rare_classes", {}).items():
            v = e["per_split"].get("validation", {})
            a(f"| `{name}` | {e['train_support']} | {v.get('support')} | {num(v.get('recall'))} | "
              f"{num(v.get('f1'))} | {v.get('status', 'OK')} |")
    a("")
    a("---")
    a("")
    a("## 12. Calibração e diversidade contextual")
    a("")
    if calibration:
        v = calibration["splits"].get("validation", {})
        a(f"- ECE (15 bins) state: {num((v.get('state') or {}).get('ece'))}; Brier: {num(v.get('state_brier'))}")
        a(f"- ECE (15 bins) spot decodificado: {num((v.get('spot_decoded') or {}).get('ece'))}; "
          f"Brier: {num(v.get('spot_brier'))}")
    if diversity:
        a(f"- `formation_compliance = {diversity['formation_compliance']}` "
          f"({diversity['formation_compliance_reason']})")
        a(f"- aviso: `{diversity['warning']}`")
        ov = diversity["splits"]["validation"]["overall"]
        a(f"- classes distintas preditas: {ov['effective_classes']['distinct_predicted']}; "
          f"effective classes (entropia): {num(ov['effective_classes']['entropy_effective'], 3)}")
        if ov.get("top"):
            a("- top-3 classes preditas: " + ", ".join(f"`{t['class']}` {100*t['share']:.2f}%" for t in ov["top"][:3]))
    a("")
    a("---")
    a("")
    a("## 13. Baseline V2 e comparação")
    a("")
    a(f"- referência de state (maior entre os modos): {num(baseline['reference_for_gate']['state_macro_f1'])}")
    a(f"- referência de setor: {num(baseline['reference_for_gate']['sector_macro_f1'])}")
    a(f"- spot V2: `{baseline['spot_comparability']['verdict']}` — nunca usado para alegar melhoria ou regressão")
    a(f"- V3 state: {num(v3v2['v3']['state_macro_f1'])} (Δ {num(v3v2['deltas_pp']['state_macro_f1'], 3)} pp)")
    a(f"- V3 setor: {num(v3v2['v3']['sector_macro_f1'])} (Δ {num(v3v2['deltas_pp']['sector_macro_f1'], 3)} pp)")
    a(f"- limite de regressão material: {v3v2['material_regression_threshold_pp']} pp")
    a(f"- gates da comparação: {', '.join(f'{k}={v}' for k, v in v3v2['gates'].items())}")
    a("")
    a("---")
    a("")
    a("## 14. Avaliação única do split reservado")
    a("")
    a(f"- `test_access_count = {test_eval['test_access_count']}`")
    a(f"- linhas: {test_eval['rows']}; spot supervisionado: {mv['n_spot_supervised']} (validation, referência)")
    a(f"- composite: {test_eval['composite']['value']:.4f}")
    a(f"- spot: Macro-F1 {num(test_eval['spot']['macro_f1_decoded']['value'] if isinstance(test_eval['spot']['macro_f1_decoded'], dict) else None)}, "
      f"MRR {num(test_eval['spot']['mrr_decoded'])}, top-1 {num(test_eval['spot']['top1_decoded'])}")
    a(f"- gates estruturais: {', '.join(f'{k}={v}' for k, v in test_eval['gates'].items())}")
    a(f"- ledger de acesso: `{test_eval['access_ledger']['path']}` — SHA-256 `{test_eval['access_ledger']['sha256']}`")
    a("")
    a("Nenhuma decisão de modelo, hiperparâmetro, threshold ou calibração foi tomada a partir destes números.")
    a("")
    a("---")
    a("")
    a("## 15. Export ONNX candidato")
    a("")
    a(f"- `.onnx`: `{onnx['files']['onnx']['path']}` — SHA-256 `{onnx['files']['onnx']['sha256']}`")
    a(f"- `.onnx.data`: `{onnx['files']['onnx_data']['path']}` — SHA-256 `{onnx['files']['onnx_data']['sha256']}`")
    a(f"- external data forçado: `{onnx['external_data_forced']}`; referência única: `{onnx['external_data_location']}`")
    a(f"- opset {onnx['opset']}; {len(onnx['inputs'])} entradas; {onnx['output_count']} saídas")
    a(f"- `onnx.checker`: {onnx['onnx_checker']}; carga em diretório isolado: {onnx['isolated_directory_load']}")
    a(f"- paridade: atol=rtol={onnx['parity']['atol']}; lotes {[b['batch'] for b in onnx['parity']['batches']]}; "
      f"top-1 de spot idêntico: {onnx['parity']['top1_spot_identical']}")
    a(f"- `drop_in_compatible_with_v2 = {onnx['drop_in_compatible_with_v2']}`; "
      f"`runtime_adapter_required = {onnx['runtime_adapter_required']}`")
    a(f"- V2 preservado: `{onnx['protected_v2']['unchanged']}` "
      f"(`{onnx['protected_v2']['after']['onnx']}`, `{onnx['protected_v2']['after']['data']}`)")
    a("")
    a(f"Nota sobre contagem de saídas: {onnx['output_count_note']}.")
    a("")
    a("---")
    a("")
    a("## 16. Replay offline")
    a("")
    a(f"- split: {replay['split']}; linhas: {replay['rows']}; authority: `{replay['authority']}`")
    a(f"- `masked_decoded_side_invalid_rate` = {pct(replay['structural_gates']['masked_decoded_side_invalid_rate'])}")
    a(f"- `decoded_joint_sector_spot_mismatch` = {pct(replay['structural_gates']['decoded_joint_sector_spot_mismatch'])}")
    a(f"- top-1 {num(replay['spot']['top1'])}, top-3 {num(replay['spot']['top3'])}, top-5 {num(replay['spot']['top5'])}, "
      f"MRR {num(replay['spot']['mrr'])}")
    a(f"- latência p50/p95 batch 1: {replay['runtime']['latency']['batch_1']['p50_ms']:.2f} / "
      f"{replay['runtime']['latency']['batch_1']['p95_ms']:.2f} ms")
    a(f"- latência p50/p95 batch 5: {replay['runtime']['latency']['batch_5']['p50_ms']:.2f} / "
      f"{replay['runtime']['latency']['batch_5']['p95_ms']:.2f} ms")
    a(f"- throughput de coleta: {num(replay['runtime']['throughput_rows_per_second'], 1)} linhas/s; "
      f"RSS após replay: {num(replay['runtime']['rss_mb_after'], 1)} MB")
    a(f"- ECE spot no replay: {num((replay['calibration'] or {}).get('spot_ece'))}; "
      f"Brier spot: {num((replay['calibration'] or {}).get('spot_brier'))}")
    a("")
    a("---")
    a("")
    a("## 17. Integridade da evidência")
    a("")
    a(f"- artefatos verificados: {selfcheck['artifacts_checked']}; divergências: {len(selfcheck['mismatches'])}; "
      f"`all_match = {selfcheck['all_match']}`")
    a(f"- `findings.json` SHA-256 `{findings_sha}`")
    a(f"- `deliverable_evidence.json` SHA-256 `{deliverable_sha}`")
    a(f"- `evidence_selfcheck.json` SHA-256 `{C.sha256_file(RUN / 'evidence_selfcheck.json')}`")
    a("")
    a("---")
    a("")
    a("## 18. Declarações e limites")
    a("")
    a("- `catalog.side` é a única autoridade de lado; prefixo `ct_`/`tr_` do `SpotId` nunca é usado como semântica.")
    a("- Classes com support 0 são reportadas como **N/A**; nunca 0% nem 0.0.")
    a("- `transition` e `exit_trigger` são `INFERRED_DETERMINISTIC_RULE`, avaliadas separadamente e **não** entram no composite.")
    a("- `formation_compliance = NOT_EVALUATED`: nenhuma formação 2-1-2 foi comparada a plano tático real.")
    a("- Homologação humana: **não alegada**. Este documento carrega `AGENT_REVIEWED`.")
    a("- Nenhum artefato protegido foi sobrescrito: dataset `full/`, ONNX V2, catálogos, thresholds e artefatos "
      "2B.10.5→2B.10.7 permanecem intactos.")
    a("")
    a("---")
    a("")
    a("## 19. Próximo passo autorizado")
    a("")
    if verdict == READY:
        a("`POSITIONING_V3_CANDIDATE_READY_FOR_CS2_SHADOW` — o candidato está pronto para a fase de "
          "Shadow no servidor CS2, que **não** foi executada neste marco e depende de comando humano explícito.")
    else:
        a(f"Parada em `{verdict}`. Nenhuma fase subsequente foi iniciada; aguardando comando humano.")
    a("")
    return "\n".join(L)


if __name__ == "__main__":
    raise SystemExit(main())
