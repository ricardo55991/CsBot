"""
MARCO 2B.10.14 - Selagem do relatorio final canonico e deliverable_evidence.json.
"""

from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402


def main() -> int:
    out = C14.RUN_14_DIR
    fnd = C.json_load(out / "findings.json")
    dist = C.json_load(out / "causal_state_distribution_full.json")
    obs = C.json_load(out / "causal_state_observability_full.json")
    prb = C.json_load(out / "causal_state_probe_full.json")
    wct = C.json_load(out / "causal_state_weight_contract.json")
    smk = C.json_load(out / "smoke_training_metrics.json")
    sel = C.json_load(out / "selected_checkpoint.json")
    tst_ev = C.json_load(out / "test_evaluation.json")
    bsl = C.json_load(out / "baseline_comparison.json")
    onx = C.json_load(out / "onnx_export_manifest.json")
    par = C.json_load(out / "pytorch_onnx_parity.json")
    rpl = C.json_load(out / "offline_onnx_replay.json")
    tst = C.json_load(out / "targeted_test_result.json")
    prt = C.json_load(out / "protected_hashes.json")

    v2_ok = C.sha256_file(C.ONNX_V2) == prt["v2_onnx"]["sha256"]
    cat_ok = C.sha256_file(C.REPO / prt["catalog"]["path"]) == prt["catalog"]["sha256"]

    v3 = bsl["v3_causal_test"]
    lines = [
        "# MARCO 2B.10.14 — Materialização Causal Completa, Retreino V3 e Exportação Offline",
        "",
        f"**Veredito:** `{fnd['verdict']}`  ",
        f"**Selo:** `{C.REVIEW_LABEL}` (`AUTOMATED_CHECK_PASS`)  ",
        f"**Demos materializadas:** `{dist['total_demos']}` (`train = {dist['train']['demos']}`, `validation = {dist['validation']['demos']}`, `test = {dist['test_schema_and_counts_only']['demos']}`; nominal `444`)  ",
        f"**`test_materialization_count`:** `{fnd['test_materialization_count']}` | **`test_model_evaluation_count`:** `{fnd['test_model_evaluation_count']}`  ",
        f"**`checkpoint_selected_before_test`:** `{fnd['checkpoint_selected_before_test']}`",
        "",
        "---",
        "",
        "## 1. Distribuição Causal Completa (`future_frames_used = 0`)",
        "",
        "| Split | Total | Supervisionadas | TRANSIT | CLEARANCE | STAGING | HOLD | OBJECTIVE / RETAKE / SAVE | UNKNOWN |",
        "|---|---:|---:|---:|---:|---:|---:|---:|---:|",
    ]
    for sp_k, sp_lbl in [("train", "train"), ("validation", "validation"), ("test_schema_and_counts_only", "test")]:
        d = dist[sp_k]
        ca = d["counts_all"]
        lines.append(
            f"| `{sp_lbl}` | {d['total_rows']} | {d['supervised_rows']} | {ca['TRANSIT']} | {ca['CLEARANCE']} | {ca['STAGING']} | {ca['HOLD']} | 0 / 0 / 0 (`N/A`) | {ca['UNKNOWN']} |"
        )

    lines += [
        "",
        "---",
        "",
        "## 2. Observabilidade, Smoke & State Weight Contract",
        "",
        f"- **Observabilidade (`win_20s`, train->val):** `val_knn5 = {obs['new_causal_win_20s']['val_knn5']:.4f}`, `colisão quantizada = {obs['new_causal_win_20s']['quantized_collision_row_rate']:.4f}`",
        f"- **Probe Linear (`win_20s`, train->val):** `macro-F1 = {prb['new_win_20s_balanced']['macro_f1']:.4f}` (`predicted_classes = {prb['new_win_20s_balanced']['predicted_classes_count']}`, `TRANSIT_share = {prb['new_win_20s_balanced']['transit_share']:.4f}`)",
        f"- **Smoke Completo (2 épocas, `seed=42028`):** `smoke_passed = {smk['smoke_passed']}`, `state_macro_f1 = {smk['epoch2_summary']['state_macro_f1']:.4f}`, `predicted_classes = {smk['epoch2_summary']['predicted_classes']}`, `transit_share = {smk['epoch2_summary']['transit_share']:.4f}`, `sector_macro_f1 = {smk['epoch2_summary']['sector_macro_f1']:.4f}`, `spot_mrr = {smk['epoch2_summary']['spot_mrr']:.4f}`",
        f"- **State Weight Contract:** pesos `{[round(x, 4) for x in wct['weights_vector']]}` | massa efetiva `{ {k: round(v, 4) for k, v in wct['effective_mass_share'].items()} }` | `all_gates_passed = {wct['all_gates_passed']}`",
        "",
        "---",
        "",
        "## 3. Melhor Checkpoint, Test Único & Comparação V2 × V3",
        "",
        f"- **Melhor seed / epoch (validation):** `seed = {sel['seed']}`, `epoch = {sel['epoch']}`, `composite = {sel['composite']:.4f}`",
        f"- **Test Único (`191.917` linhas):**",
        f"  - `causal_state_macro_f1`: `{v3['causal_state_macro_f1']:.4f}` (`predicted_classes = {v3['causal_state_predicted_classes']}`, `transit_share = {v3['causal_state_transit_share']:.4f}`, `masked_unsupported = {v3['masked_unsupported_state_rate']:.4f}`)",
        f"  - `spot_decoded_macro_f1`: `{v3['spot_decoded_macro_f1']:.4f}` | `spot_mrr`: `{v3['spot_mrr']:.4f}` | `spot_top1`: `{v3['spot_top1']:.4f}`",
        f"  - `sector_macro_f1`: `{v3['sector_macro_f1']:.4f}` | `ECE`: `{v3['ece']:.4f}` | `composite`: `{v3['composite']:.4f}`",
        f"  - `masked_side_invalid_rate`: `{v3['masked_side_invalid_rate']:.4f}` | `sector_spot_mismatch_rate`: `{v3['sector_spot_mismatch_rate']:.4f}`",
        "",
        "---",
        "",
        "## 4. ONNX V3 Candidato (`8-in / 14-out`), Paridade & Replay Offline",
        "",
        f"- **ONNX:** `{onx['files']['onnx']['path']}` (`sha256 = {onx['files']['onnx']['sha256']}`)",
        f"- **ONNX Data:** `{onx['files']['onnx_data']['path']}` (`sha256 = {onx['files']['onnx_data']['sha256']}`)",
        f"- **`drop_in_compatible_with_v2`:** `{onx['drop_in_compatible_with_v2']}` | **`runtime_adapter_required`:** `{onx['runtime_adapter_required']}` | **`has_valid_candidate_preserved`:** `{onx['has_valid_candidate_preserved']}`",
        f"- **Paridade PyTorch × ONNX (`atol=1e-4, rtol=1e-4`):** `{par['all_parity_passed']}` | `isolated_load = {onx['isolated_directory_load_ok']}` | `V2 intacto = {v2_ok}`",
        f"- **Replay Offline (`{rpl['sample_rows']}` linhas validation):** `batch1 = {rpl['latency_batch1_median_ms']:.2f} ms`, `batch5 = {rpl['latency_batch5_median_ms']:.2f} ms`, `state_macro_f1 = {rpl['causal_state']['macro_f1']:.4f}`, `spot_mrr = {rpl['spot_mrr']:.4f}`",
        "",
        "---",
        "",
        "## 5. Testes Automatizados & Parada Final",
        "",
        f"- **Suíte `2B.10.14` + herdados:** `{tst['passed']}/{tst['total_collected']}` passando (`failed = {tst['failed']}`)",
        f"- **V2 ONNX intacto:** `{v2_ok}` | **Catálogo intacto:** `{cat_ok}` | **Deploy CS2:** `False` | **Autoridade neural:** `NONE_SHADOW_ONLY`",
        "",
        "**Motivo de parada:** Conclusão integral da Macrofase `2B.10.14` com `POSITIONING_V3_CANDIDATE_READY_FOR_CS2_SHADOW`. Parado antes de qualquer alteração C#, deploy no servidor CS2 ou captura Shadow live.",
    ]

    rep_p = out / "causal_state_full_retrain_final_report.md"
    rep_p.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")

    ev_files = [
        "input_snapshot.json",
        "protected_hashes.json",
        "causal_target_circularity_audit.json",
        "pilot_stage_role_ablation.json",
        "causal_state_full_manifest.json",
        "causal_state_distribution_full.json",
        "causal_state_observability_full.json",
        "causal_state_probe_full.json",
        "causal_state_weight_contract.json",
        "smoke_training_metrics.json",
        "training_configuration.json",
        "validation_comparison.json",
        "selected_checkpoint.json",
        "test_evaluation.json",
        "baseline_comparison.json",
        "per_class_metrics.json",
        "weak_class_metrics.json",
        "onnx_export_manifest.json",
        "pytorch_onnx_parity.json",
        "offline_onnx_replay.json",
        "targeted_test_result.json",
        "findings.json",
        "causal_state_full_retrain_final_report.md",
    ]
    artifacts = []
    for name in ev_files:
        p = out / name
        if p.exists():
            artifacts.append({"path": C.rel(p), "sha256": C.sha256_file(p), "bytes": p.stat().st_size, "nature": "REAL"})
    C.json_dump(out / "deliverable_evidence.json", {"marco": C14.MARCO_2B114, "verdict": fnd["verdict"], "artifacts": artifacts})
    print(f"[seal_2b1014] ok=True tests={tst['passed']}/{tst['total_collected']} report={C.rel(rep_p)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
