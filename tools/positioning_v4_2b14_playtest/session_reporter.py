#!/usr/bin/env python3
"""
Gerador de relatório e manifesto de sessão da Macrofase 2B.14.
Regras inegociáveis:
- Nunca inventar eventos ou declarar leases zeradas sem fonte bruta.
- Preservar NOT_OBSERVED sem converter em APPROVED.
- Reportar support == 0 estritamente como N/A.
- Caminhos relativos à raiz do repositório e hashes/bytes recalculados.
"""

from __future__ import annotations

import json
import pathlib
from typing import Any, Dict, List, Optional

from preflight_checks import ClockAdapter, FileSystemAdapter, _to_rel_posix

VALID_OBSERVATION_STATUSES = (
    "APPROVED",
    "ACCEPTABLE_WITH_OBSERVATION",
    "DEFECT",
    "BLOCKING_DEFECT",
    "NOT_OBSERVED",
)


def summarize_homologation_matrix(matrix: Dict[str, Dict[str, str]]) -> Dict[str, Any]:
    """Calcula métricas por domínio preservando NOT_OBSERVED e tratando support=0 como N/A."""
    summary: Dict[str, Any] = {}
    for domain, items in matrix.items():
        counts = {k: 0 for k in VALID_OBSERVATION_STATUSES}
        for _, status in items.items():
            norm = status if status in counts else "NOT_OBSERVED"
            counts[norm] += 1
        observed_support = sum(counts[k] for k in ("APPROVED", "ACCEPTABLE_WITH_OBSERVATION", "DEFECT", "BLOCKING_DEFECT"))
        acceptable = counts["APPROVED"] + counts["ACCEPTABLE_WITH_OBSERVATION"]
        if observed_support == 0:
            acceptance_rate: Any = "N/A"
            formula = "0/0 (support=0 -> N/A)"
        else:
            acceptance_rate = round(acceptable / observed_support, 4)
            formula = f"{acceptable}/{observed_support}"
        summary[domain] = {
            "total_items": len(items),
            "observed_support": observed_support,
            "not_observed": counts["NOT_OBSERVED"],
            "counts": counts,
            "acceptance_rate": acceptance_rate,
            "formula": formula,
        }
    return summary


def build_session_report(
    attempt_dir: pathlib.Path,
    workspace_root: pathlib.Path,
    fs: FileSystemAdapter,
    clock: ClockAdapter,
    data_nature: str = "REAL",
) -> Dict[str, Any]:
    manifest_path = attempt_dir / "session_manifest.json"
    if not fs.is_file(manifest_path):
        raise FileNotFoundError(f"session_manifest.json ausente em {attempt_dir}")

    manifest = json.loads(fs.read_text(manifest_path))
    required_identity = ("CampaignId", "SessionId", "AttemptId", "RunId", "DllSha256")
    missing_fields = [k for k in required_identity if not manifest.get(k)]

    # Recalcular hashes e bytes de artefatos preservados em raw/ e no diretório da tentativa
    recomputed_artifacts: List[Dict[str, Any]] = []
    for fname in fs.list_dir(attempt_dir):
        fpath = attempt_dir / fname
        if fs.is_file(fpath) and fname != "session_report.md":
            recomputed_artifacts.append(
                {
                    "path": _to_rel_posix(fpath, workspace_root),
                    "bytes": fs.file_size(fpath),
                    "sha256": fs.sha256(fpath),
                }
            )
    raw_dir = attempt_dir / "raw"
    if fs.is_dir(raw_dir):
        for fname in fs.list_dir(raw_dir):
            fpath = raw_dir / fname
            if fs.is_file(fpath):
                recomputed_artifacts.append(
                    {
                        "path": _to_rel_posix(fpath, workspace_root),
                        "bytes": fs.file_size(fpath),
                        "sha256": fs.sha256(fpath),
                    }
                )

    matrix_path = attempt_dir / "homologation_matrix.json"
    matrix_summary: Optional[Dict[str, Any]] = None
    if fs.is_file(matrix_path):
        raw_matrix = json.loads(fs.read_text(matrix_path))
        matrix_summary = summarize_homologation_matrix(raw_matrix.get("domains", {}))

    cleanup_path = attempt_dir / "cleanup_verification.json"
    cleanup_data = json.loads(fs.read_text(cleanup_path)) if fs.is_file(cleanup_path) else {"passed": False, "status": "NOT_RECORDED"}

    report_payload = {
        "schema_version": "2b14_session_report_v1",
        "generated_at_utc": clock.now_utc_iso(),
        "data_nature": data_nature,
        "review_label": "AGENT_REVIEWED",
        "identity": {k: manifest.get(k, "NOT_RECORDED") for k in required_identity},
        "missing_fields": missing_fields,
        "session_status": manifest.get("Result", "NOT_RECORDED"),
        "cleanup_verified": bool(cleanup_data.get("passed", False)),
        "homologation_summary": matrix_summary if matrix_summary is not None else "NOT_OBSERVED",
        "artifacts": recomputed_artifacts,
        "historical_wording_note": "HuntState histórico = NOT_MEASURED; Validation60 = 5 stuck detections (3 TRANSIENT_STUCK_RECOVERED, 2 STUCK_AFTER_HANDOFF_V3), zero stuck não recuperado comprovado; Plano 40 = NON_BLOCKING_HISTORICAL_REPORTING_GAP.",
    }

    md_lines = [
        f"# Relatório de Sessão — {report_payload['identity']['CampaignId']} / {report_payload['identity']['SessionId']} / {report_payload['identity']['AttemptId']}",
        "",
        f"- **Data UTC:** `{report_payload['generated_at_utc']}`",
        f"- **Natureza do Dado:** `{data_nature}`",
        f"- **Rótulo de Revisão:** `AGENT_REVIEWED`",
        f"- **Status da Sessão:** `{report_payload['session_status']}`",
        f"- **Cleanup Verificado:** `{report_payload['cleanup_verified']}`",
        f"- **Campos Ausentes:** `{missing_fields if missing_fields else 'NONE'}`",
        "",
        "## Artefatos Recalculados (Caminhos Relativos)",
        "",
    ]
    for art in recomputed_artifacts:
        md_lines.append(f"- `{art['path']}` (`{art['bytes']}` bytes, SHA-256: `{art['sha256']}`)")

    fs.write_text(attempt_dir / "session_report.md", "\n".join(md_lines) + "\n")
    fs.write_text(attempt_dir / "session_report.json", json.dumps(report_payload, indent=2, ensure_ascii=False) + "\n")
    return report_payload
