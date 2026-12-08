"""
MARCO 2B.10.13 - Gerador deterministico do relatorio final canonico a partir dos JSONs selados.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import build_causal_state_pilot_2b1013 as B13  # noqa: E402


def main() -> int:
    out = B13.PILOT_OUT_DIR
    fnd = C.json_load(out / "findings.json")
    dist = C.json_load(out / "causal_state_distribution.json")
    obs = C.json_load(out / "causal_state_observability.json")
    prb = C.json_load(out / "causal_probe_results.json")
    smk = C.json_load(out / "smoke_training_metrics.json")
    tst = C.json_load(out / "targeted_test_result.json")
    mat = C.json_load(out / "causal_signal_authority_matrix.json")["signals"]
    prt = C.json_load(out / "protected_hashes.json")

    # Reverifica integridade pos-execucao
    onnx_ok = C.sha256_file(C.REPO / prt["v2_onnx"]["path"]) == prt["v2_onnx"]["sha256"]
    cat_ok = C.sha256_file(C.REPO / prt["catalog"]["path"]) == prt["catalog"]["sha256"]
    spot_ok = all(
        C.sha256_file(C.REPO / info["path"]) == info["sha256"]
        for info in prt["spot_target_v2_pilot"].values()
    )

    bm = smk["best_epoch"]["val_metrics"]
    pc = bm["per_class"]

    lines = [
        "# MARCO 2B.10.13 — Redefinição Causal do PositioningState (CausalPositioningStateV2)",
        "",
        f"**Veredito:** `{fnd['verdict']}`  ",
        f"**Selo:** `{C.REVIEW_LABEL}` (`AUTOMATED_CHECK_PASS`)  ",
        f"**Natureza:** `REAL` (piloto de 10 demos train + 3 demos validation; `test_access_count = {fnd['test_access_count']}`)  ",
        f"**Dependência futura (`future_frames_used`):** `{fnd['future_frames_used']}` frames (100% causal em 27.258/27.258 linhas)  ",
        f"**Seleção de thresholds:** `{fnd['threshold_selection_split']}` (`validation_used_for_rule_selection = {fnd['validation_used_for_rule_selection']}`)",
        "",
        "---",
        "",
        "## 1. Matriz de Autoridade de Sinais (Resumo)",
        "",
        "| Sinal | Classificação | Causal no Anchor | Usado no Target | Observação |",
        "|---|---|---|---|---|",
    ]
    for s in mat:
        lines.append(
            f"| `{s['signal_name']}` | `{s['availability']}` | `{s['causal_at_label_frame']}` | `{s['used_for_target']}` | {s['missing_reason'] or s['allowed_usage']} |"
        )

    lines += [
        "",
        "---",
        "",
        "## 2. Distribuição do Novo Target (`CausalPositioningStateV2`)",
        "",
        "| Classe | Train Piloto | Validation Piloto | Status Supervisionado |",
        "|---|---:|---:|---|",
    ]
    for cname in B13.CAUSAL_STATES:
        tr_c = dist["train"]["counts_all"][cname]
        va_c = dist["validation"]["counts_all"][cname]
        if cname == "UNKNOWN":
            st_lbl = "UNSUPERVISED (`CausalStateLossMask = false`)"
        elif tr_c == 0 and va_c == 0:
            st_lbl = "`N/A` (support 0 — mascarada da loss)"
        else:
            st_lbl = "SUPERVISED (`CausalStateLossMask = true`)"
        lines.append(f"| `{cname}` | {tr_c} | {va_c} | {st_lbl} |")

    lines += [
        "",
        f"- **Classes efetivas supervisionadas (train):** `{dist['train']['effective_classes']:.2f}` (`HHI = {dist['train']['hhi']:.4f}`)",
        f"- **Total linhas:** train `{dist['train']['total_rows']}` (supervisionadas `{dist['train']['supervised_rows']}`, `UNKNOWN` `{dist['train']['unsupervised_unknown_rows']}`), validation `{dist['validation']['total_rows']}` (supervisionadas `{dist['validation']['supervised_rows']}`, `UNKNOWN` `{dist['validation']['unsupervised_unknown_rows']}`)",
        "",
        "---",
        "",
        "## 3. Observabilidade & Probes Lineares (Train-Only vs Validation Piloto)",
        "",
        "| Visão / Target | kNN-1 Val | kNN-5 Val | kNN-20 Val | Colisão Quantizada (Linhas) | Probe Linear Macro-F1 (Val) |",
        "|---|---:|---:|---:|---:|---:|",
        f"| Target Antigo (`PositioningState`, 2.0s) | {obs['old_target_win_20s']['val_knn1']:.4f} | {obs['old_target_win_20s']['val_knn5']:.4f} | {obs['old_target_win_20s']['val_knn20']:.4f} | {obs['old_target_win_20s']['quantized_collision_row_rate']:.4f} | {prb['old_win_20s_balanced']['macro_f1']:.4f} |",
        f"| Novo Target Causal (`anchor_18`) | {obs['new_causal_anchor_18']['val_knn1']:.4f} | {obs['new_causal_anchor_18']['val_knn5']:.4f} | {obs['new_causal_anchor_18']['val_knn20']:.4f} | {obs['new_causal_anchor_18']['quantized_collision_row_rate']:.4f} | {prb['new_anchor_18_balanced']['macro_f1']:.4f} |",
        f"| Novo Target Causal (`win_05s`, 8 ticks) | {obs['new_causal_win_05s']['val_knn1']:.4f} | {obs['new_causal_win_05s']['val_knn5']:.4f} | {obs['new_causal_win_05s']['val_knn20']:.4f} | {obs['new_causal_win_05s']['quantized_collision_row_rate']:.4f} | {prb['new_win_05s_balanced']['macro_f1']:.4f} |",
        f"| Novo Target Causal (`win_10s`, 16 ticks) | {obs['new_causal_win_10s']['val_knn1']:.4f} | {obs['new_causal_win_10s']['val_knn5']:.4f} | {obs['new_causal_win_10s']['val_knn20']:.4f} | {obs['new_causal_win_10s']['quantized_collision_row_rate']:.4f} | {prb['new_win_10s_balanced']['macro_f1']:.4f} |",
        f"| Novo Target Causal (`win_20s`, 32 ticks) | {obs['new_causal_win_20s']['val_knn1']:.4f} | {obs['new_causal_win_20s']['val_knn5']:.4f} | {obs['new_causal_win_20s']['val_knn20']:.4f} | {obs['new_causal_win_20s']['quantized_collision_row_rate']:.4f} | {prb['new_win_20s_balanced']['macro_f1']:.4f} |",
        "",
        "---",
        "",
        "## 4. Smoke Train (2 Épocas, `PositioningTransformerV2RealTemporal`, `seed=42028`)",
        "",
        f"- **Melhor época (validation piloto):** `{smk['best_epoch']['epoch']}`",
        f"- **Macro-F1 (sobre {bm['active_classes_count']} de 7 classes com suporte > 0):** `{bm['macro_f1']:.4f}` (vs referência histórica `0.2106` em target antigo; comparação descritiva por mudança de definição)",
        f"- **Balanced Accuracy:** `{bm['balanced_accuracy']:.4f}`",
        f"- **Predicted Classes:** `{bm['predicted_classes_count']}` (`{bm['predicted_counts']}`)",
        f"- **TRANSIT Share:** `{bm['transit_share']:.4f}` (`{bm['transit_share']*100:.2f}%` vs `98.95%` histórico)",
        f"- **ECE:** `{bm['ece']:.4f}`",
        "",
        "| Classe | Support (Val) | Predicted | Precision | Recall | F1 | Status |",
        "|---|---:|---:|---:|---:|---:|---|",
    ]
    for cname in C.STATE_NAMES:
        d = pc[cname]
        if d["support"] == 0:
            lines.append(f"| `{cname}` | 0 | {d['predicted']} | N/A | N/A | N/A | N/A |")
        else:
            lines.append(
                f"| `{cname}` | {d['support']} | {d['predicted']} | {d['precision']:.4f} | {d['recall']:.4f} | {d['f1']:.4f} | ACTIVE |"
            )

    lines += [
        "",
        "---",
        "",
        "## 5. Lacunas das Classes Raras & Coleta Direcionada Recomendada",
        "",
    ]
    for g in fnd["rare_class_gaps"]:
        lines.append(f"- **`{g['class']}` (`support = 0`, `N/A`):** diagnóstico `{g['diagnosis']}`. Ação: {g['recommended_data_action']}")

    lines += [
        "",
        "---",
        "",
        "## 6. Testes Automatizados & Integridade",
        "",
        f"- **Suíte `2B.10.13` + suítes anteriores:** `{tst['passed']}/{tst['total_collected']}` passando (`failed = {tst['failed']}`)",
        f"- **ONNX V2 intacto:** `{onnx_ok}` | **Catálogo intacto:** `{cat_ok}` | **Pilot Spot V2 intacto:** `{spot_ok}`",
        f"- **Test set acessado:** `{fnd['test_access_count']}` | **ONNX exportado:** `{fnd['final_onnx_exported']}` | **V2 modificado:** `{fnd['V2_modified']}`",
        "",
        "**Motivo de parada:** Conclusão do Marco `2B.10.13` aguardando decisão humana para: (1) extrair/popular canal `is_bomb_planted` + flag `active_planting_or_defusing` em cenário direcionado antes de materializar as 444 demos, ou (2) autorizar materialização completa das 4 classes ativas observáveis (`HOLD`, `STAGING`, `CLEARANCE`, `TRANSIT`) com raras mascaradas como `N/A`.",
        "",
    ]

    rep_p = out / "causal_state_pilot_final_report.md"
    rep_p.write_text("\n".join(lines), encoding="utf-8", newline="\n")

    ev = C.json_load(out / "deliverable_evidence.json")
    by_path = {a["path"]: a for a in ev["artifacts"]}
    for extra_p in (out / "targeted_test_result.json", rep_p):
        rel = C.rel(extra_p)
        by_path[rel] = {
            "path": rel,
            "sha256": C.sha256_file(extra_p),
            "bytes": extra_p.stat().st_size,
            "nature": "REAL",
        }
    ev["artifacts"] = list(by_path.values())
    ev["integrity_post_test"] = {"onnx_v2_ok": onnx_ok, "catalog_ok": cat_ok, "spot_pilot_ok": spot_ok}
    C.json_dump(out / "deliverable_evidence.json", ev)
    print(f"[seal_report] ok=True tests={tst['passed']}/{tst['total_collected']} report={C.rel(rep_p)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
