"""
MARCO 2B.10.9 - Finalizador do diretorio state_balance_v1/.

Gera:
  state_balance_v1/findings.json
  state_balance_v1/deliverable_evidence.json
  state_balance_v1/state_balance_final_report.md
"""

from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any, Dict, List

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S  # noqa: E402


def _load_opt(p: Path) -> Any:
    return C.json_load(p) if p.exists() else None


def main() -> int:
    prot = C.json_load(S.SB_DIR / "protected_hashes.json")
    fail_man = C.json_load(S.SB_DIR / "failed_training_attempt_manifest.json")
    audit = C.json_load(S.SB_DIR / "state_label_semantic_audit.json")
    smoke_man = _load_opt(S.SB_DIR / "smoke_dataset_manifest.json")
    smoke_comp = _load_opt(S.SB_DIR / "smoke_comparison.json")
    sel = _load_opt(S.SB_DIR / "selected_state_loss.json")
    conf = _load_opt(S.SB_DIR / "confirmation_training" / "confirmation_result.json")
    test_res = _load_opt(S.SB_DIR / "state_balance_test_result.json")
    retrain_findings = _load_opt(S.RETRAIN_DIR / "findings.json")

    if audit["material_contamination_detected"]:
        verdict = "POSITIONING_STATE_TARGET_SEMANTICS_REVIEW_REQUIRED"
    elif smoke_comp and not sel.get("selected"):
        verdict = "POSITIONING_STATE_BALANCING_UNRESOLVED"
    elif conf and not conf.get("confirmed"):
        verdict = conf.get("verdict", "POSITIONING_STATE_BALANCING_UNSTABLE")
    elif retrain_findings:
        verdict = retrain_findings.get("verdict", "UNKNOWN")
    elif conf and conf.get("confirmed"):
        verdict = "POSITIONING_STATE_BALANCING_CONFIRMED"
    else:
        verdict = "IN_PROGRESS"

    findings = {
        "artifact": "state_balance_findings",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "verdict": verdict,
        "failed_attempt": {
            "verdict": fail_man["verdict"],
            "stop_reason": fail_man["stop_reason"],
            "test_access_count": fail_man["test_access_count"],
        },
        "semantic_audit": {
            "verdict": audit["verdict"],
            "random200_contradiction": audit["transit_random_200"]["strong_contradiction_fraction"],
            "all_transit_contradiction": audit["transit_all_sampled"]["strong_contradiction_fraction"],
        },
        "smoke_comparison": smoke_comp,
        "selected_state_loss": sel,
        "confirmation_training": conf,
        "tests_summary": test_res,
        "resumed_2b108": retrain_findings,
        "protected_hashes_verified": {
            "v2_onnx": prot["v2_onnx"]["sha256"],
            "v2_onnx_data": prot["v2_onnx_data"]["sha256"],
            "dataset_shards": prot["dataset_shard_count"],
        },
    }
    f_sha = C.json_dump(S.SB_DIR / "findings.json", findings)

    ev_paths = [
        "protected_hashes.json",
        "input_snapshot.json",
        "failed_training_attempt_manifest.json",
        "state_label_semantic_audit.json",
        "state_label_audit_samples.jsonl",
        "smoke_dataset_manifest.json",
        "smoke_comparison.json",
        "selected_state_loss.json",
        "confirmation_training/confirmation_result.json",
        "state_balance_test_result.json",
        "findings.json",
    ]
    artifacts = []
    for rel_p in ev_paths:
        p = S.SB_DIR / rel_p
        if p.exists():
            artifacts.append(
                {
                    "path": C.rel(p),
                    "sha256": C.sha256_file(p),
                    "bytes": p.stat().st_size,
                    "nature": "REAL",
                }
            )

    deliv = {
        "artifact": "deliverable_evidence",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "verdict": verdict,
        "artifacts": artifacts,
    }
    d_sha = C.json_dump(S.SB_DIR / "deliverable_evidence.json", deliv)

    lines: List[str] = [
        "# MARCO 2B.10.9 — Reparação da Head de Estado e Retomada Condicional do Positioning V3",
        "",
        f"**Veredito:** `{verdict}`",
        f"**Revisão:** `{C.REVIEW_LABEL}` (nenhuma homologação humana alegada)",
        "",
        "## 1. Tentativa anterior selada",
        f"- `verdict`: `{fail_man['verdict']}`; `stop_reason`: `{fail_man['stop_reason']}`",
        f"- `test_access_count`: {fail_man['test_access_count']}; `V2_modified`: {fail_man['V2_modified']}",
        "",
        "## 2. Auditoria semântica de `state`",
        f"- `verdict`: `{audit['verdict']}`",
        f"- TRANSIT aleatório (200): contradição forte = {audit['transit_random_200']['strong_contradiction_fraction']['expression']}",
        "- SAVE: support = 0 → `N/A`",
        "",
    ]
    if smoke_comp:
        lines.extend([
            "## 3. Tabela comparativa S0–S3 (validation)",
            "",
            "| Variante | Época | Elegível | state Macro-F1 | Classes pred. | TRANSIT share | CLEARANCE R | STAGING R | HOLD R | sector F1 | spot MRR | spot top-1 |",
            "|---|---|---|---|---|---|---|---|---|---|---|---|",
        ])
        for r in smoke_comp["variants"]:
            lines.append(
                f"| {r['variant']} | {r['best_epoch']} | {r['eligible']} | {r['state_macro_f1']:.4f} | "
                f"{r['predicted_classes']} | {100*r['transit_share']:.2f}% | "
                f"{r['clearance_recall']:.4f} | {r['staging_recall']:.4f} | {r['hold_recall']:.4f} | "
                f"{r['sector_macro_f1']:.4f} | {r['spot_mrr']:.4f} | {r['spot_top1']:.4f} |"
            )
        lines.append("")
        lines.append(f"**Variante selecionada:** `{sel.get('variant') if sel else None}`")
        lines.append("")
    if conf:
        lines.extend([
            "## 4. Treino de confirmação (população completa)",
            f"- Seed: {conf['seed']}; Épocas executadas: {conf['epochs_executed']}; Veredito: `{conf['verdict']}`",
            "",
        ])
    if retrain_findings:
        rf = retrain_findings
        bs = rf["training"]["best_seed"]
        lines.extend([
            "## 5. Retomada completa 2B.10.8 (3 seeds)",
            f"- Veredito 2B.10.8: `{rf['verdict']}`",
            f"- Melhor seed/epoch: `{bs['seed']}` / época `{bs['epoch']}` (composite {bs['composite_validation']:.4f})" if bs else "- Melhor seed: N/A",
            f"- `test_access_count`: {rf['test']['test_access_count']}",
            f"- ONNX SHA-256: `{rf['onnx']['onnx_sha256']}`",
            f"- ONNX.data SHA-256: `{rf['onnx']['onnx_data_sha256']}`",
            "",
        ])

    rep_path = S.SB_DIR / "state_balance_final_report.md"
    rep_path.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    r_sha = C.sha256_file(rep_path)

    st = S.sb_state()
    st.set(verdict=verdict, status="COMPLETE" if "READY" in verdict or "CONFIRMED" in verdict else "STOPPED_RED")
    st.complete("finalize_2b109", {"findings.json": f_sha, "deliverable_evidence.json": d_sha, "state_balance_final_report.md": r_sha})
    print(f"[finalize_2b109] verdict={verdict} report_sha={r_sha[:16]}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
