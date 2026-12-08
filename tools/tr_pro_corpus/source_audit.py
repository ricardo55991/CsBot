"""Auditoria de conformidade, licencas e contratos de aquisicao (Macrofase 2B.10.21A)."""

from __future__ import annotations

from pathlib import Path
from typing import Any

from . import MACROFASE, REPO_ARTIFACT_DIR, REPO_ROOT, to_portable_path, utc_now_iso, write_json_atomic

ALLOWED_STATUSES = {
    "APPROVED",
    "MANUAL_REVIEW_REQUIRED",
    "REJECTED",
    "REJECTED_FOR_CANONICAL_TR_CORPUS",
}


def build_source_compliance_audit() -> dict[str, Any]:
    """Constroi o manifesto canonico de conformidade das 10 fontes avaliadas."""
    verified_at = utc_now_iso()
    sources: list[dict[str, Any]] = [
        {
            "source_id": "opencs2_dataset_demo",
            "source_name": "blanchon/opencs2_dataset_demo (HLTV CS2 Demos Dataset)",
            "base_url": "https://huggingface.co/datasets/blanchon/opencs2_dataset_demo",
            "access_method": "HUGGINGFACE_HUB_PUBLIC_API",
            "license": "CC-BY-4.0",
            "license_verified_at": verified_at,
            "redistribution_allowed": True,
            "automated_download_allowed": True,
            "robots_policy": "Hugging Face Hub API oficial + CDN LFS publico (sem contorno de auth/anti-bot)",
            "rate_limit": "min_delay_seconds=0.35, max_retries=3, exponential_backoff",
            "attribution_required": True,
            "attribution_text": "OpenCS2 / Julien Blanchon (CC BY 4.0) - HLTV CS2 Demos Dataset",
            "retention_constraints": "Nao redistribuir demos brutos fora do workspace; atribuicao obrigatoria se derivados publicados.",
            "estimated_mirage_maps": 366,
            "overlaps_original_baseline": True,
            "reprocess_authorized_by_user": True,
            "status": "APPROVED",
            "decision_notes": "Decisao 2 autoriza reprocessamento completo das 366 .dem brutas com split lock obrigatorio.",
        },
        {
            "source_id": "cs2povarchive_cs2_demos",
            "source_name": "cs2povarchive/cs2-demos (S-Tier CAC 2026 & IEM Cologne Major 2026)",
            "base_url": "https://huggingface.co/datasets/cs2povarchive/cs2-demos",
            "access_method": "HUGGINGFACE_HUB_PUBLIC_API",
            "license": "Apache-2.0",
            "license_verified_at": verified_at,
            "redistribution_allowed": True,
            "automated_download_allowed": True,
            "robots_policy": "Hugging Face Hub API oficial + CDN LFS publico",
            "rate_limit": "min_delay_seconds=0.35, max_retries=3, exponential_backoff",
            "attribution_required": True,
            "attribution_text": "cs2povarchive/cs2-demos (Apache-2.0)",
            "retention_constraints": "Preservar NOTICE/Apache-2.0 e atribuicao em manifests.",
            "estimated_mirage_maps": 53,
            "overlaps_original_baseline": True,
            "reprocess_authorized_by_user": True,
            "status": "APPROVED",
            "decision_notes": "53 .dem brutas Tier 1 S-Tier 2026 sob Apache-2.0; cruzar split lock contra canonical_temporal_splits_v1.json.",
        },
        {
            "source_id": "local_manual_ingest",
            "source_name": "Ingestao Manual Autorizada pelo Operador (${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/manual_ingest)",
            "base_url": "local://CSBOT_PRO_MIRAGE_CORPUS_ROOT/manual_ingest",
            "access_method": "LOCAL_MANUAL_INGEST",
            "license": "DECLARED_PER_BATCH_MANIFEST",
            "license_verified_at": verified_at,
            "redistribution_allowed": False,
            "automated_download_allowed": False,
            "robots_policy": "N/A (arquivos fornecidos manualmente pelo operador com manifest.json)",
            "rate_limit": "N/A (leitura local)",
            "attribution_required": True,
            "attribution_text": "Declarada no manifesto do lote manual",
            "retention_constraints": "Somente arquivos com provenance, origem legitima e licenca declarada no manifesto local.",
            "estimated_mirage_maps": 0,
            "overlaps_original_baseline": False,
            "status": "MANUAL_REVIEW_REQUIRED",
            "decision_notes": "Suporte completo implementado em pipeline; permanece inativo enquanto nenhum lote assinado for depositado.",
        },
        {
            "source_id": "pricewang_cs2dem",
            "source_name": "PriceWang/cs2dem (S-Tier HLTV Tournaments 2024-2026)",
            "base_url": "https://huggingface.co/datasets/PriceWang/cs2dem",
            "access_method": "HUGGINGFACE_GATED_MANUAL",
            "license": "unknown",
            "license_verified_at": verified_at,
            "redistribution_allowed": False,
            "automated_download_allowed": False,
            "robots_policy": "Repositorio gated=manual no HF; proibido contorno ou token nao autorizado",
            "rate_limit": "BLOCKED_UNTIL_APPROVED",
            "attribution_required": True,
            "attribution_text": "PriceWang/cs2dem",
            "retention_constraints": "Requer aprovacao do mantenedor + licenca/autorizacao registrada + token por env var.",
            "estimated_mirage_maps": 350,
            "overlaps_original_baseline": False,
            "status": "MANUAL_REVIEW_REQUIRED",
            "decision_notes": "Fonte potencial principal para atingir WAVE_3 (1.000 mapas); bloqueada ate aprovacao legitima.",
        },
        {
            "source_id": "aldigobbler_cs2demos",
            "source_name": "aldigobbler/cs2demos",
            "base_url": "https://huggingface.co/datasets/aldigobbler/cs2demos",
            "access_method": "HUGGINGFACE_HUB_PUBLIC_API",
            "license": "unspecified",
            "license_verified_at": verified_at,
            "redistribution_allowed": False,
            "automated_download_allowed": False,
            "robots_policy": "HF Hub API",
            "rate_limit": "BLOCKED_UNTIL_LICENSE_VERIFIED",
            "attribution_required": True,
            "attribution_text": "aldigobbler/cs2demos",
            "retention_constraints": "Sem licenca declarada no card ou tags.",
            "estimated_mirage_maps": 30,
            "overlaps_original_baseline": True,
            "status": "MANUAL_REVIEW_REQUIRED",
            "decision_notes": "Mantida como MANUAL_REVIEW_REQUIRED por ausencia de licenca explicita.",
        },
        {
            "source_id": "opencs2_dataset_preparsed",
            "source_name": "blanchon/opencs2_dataset (POV Renders & Pre-parsed ticks.parquet)",
            "base_url": "https://huggingface.co/datasets/blanchon/opencs2_dataset",
            "access_method": "HUGGINGFACE_HUB_PUBLIC_API",
            "license": "CC-BY-4.0",
            "license_verified_at": verified_at,
            "redistribution_allowed": True,
            "automated_download_allowed": False,
            "robots_policy": "HF Hub API",
            "rate_limit": "READ_ONLY_AUDIT_ONLY",
            "attribution_required": True,
            "attribution_text": "blanchon/opencs2_dataset (CC BY 4.0)",
            "retention_constraints": "Decisao 3: proibido para ingestao/treino/val/test/labels causais; uso apenas leitura comparativa.",
            "estimated_mirage_maps": 145,
            "overlaps_original_baseline": True,
            "status": "REJECTED_FOR_CANONICAL_TR_CORPUS",
            "decision_notes": "Ausencia de .dem bruto, ausencia de C4/economia/utility/granadas e sobreposicao provavel com opencs2_dataset_demo.",
        },
        {
            "source_id": "dkmgaming_cs2_demos",
            "source_name": "dkmgaming/cs2-demos (Valve Matchmaking)",
            "base_url": "https://huggingface.co/datasets/dkmgaming/cs2-demos",
            "access_method": "HUGGINGFACE_HUB_PUBLIC_API",
            "license": "other",
            "license_verified_at": verified_at,
            "redistribution_allowed": False,
            "automated_download_allowed": False,
            "robots_policy": "HF Hub API",
            "rate_limit": "BLOCKED",
            "attribution_required": True,
            "attribution_text": "dkmgaming/cs2-demos",
            "retention_constraints": "Matchmaking casual/Valve, fora do escopo profissional Tier 1/2.",
            "estimated_mirage_maps": 0,
            "overlaps_original_baseline": False,
            "status": "REJECTED",
            "decision_notes": "Nao representa demos profissionais Tier 1/2.",
        },
        {
            "source_id": "rekaai_cs2_10k",
            "source_name": "RekaAI/CS2-10k",
            "base_url": "https://huggingface.co/datasets/RekaAI/CS2-10k",
            "access_method": "TAKEDOWN_REMOVED",
            "license": "CC-BY-NC-4.0",
            "license_verified_at": verified_at,
            "redistribution_allowed": False,
            "automated_download_allowed": False,
            "robots_policy": "Takedown notice da Valve registrado no README",
            "rate_limit": "BLOCKED",
            "attribution_required": True,
            "attribution_text": "RekaAI/CS2-10k",
            "retention_constraints": "Dados removidos pelo mantenedor.",
            "estimated_mirage_maps": 0,
            "overlaps_original_baseline": False,
            "status": "REJECTED",
            "decision_notes": "Indisponivel por takedown.",
        },
        {
            "source_id": "vasy7777_cs2_demo_archive",
            "source_name": "Vasy7777/cs2-demo-archive",
            "base_url": "https://huggingface.co/datasets/Vasy7777/cs2-demo-archive",
            "access_method": "HUGGINGFACE_HUB_PUBLIC_API",
            "license": "CC-BY-4.0",
            "license_verified_at": verified_at,
            "redistribution_allowed": True,
            "automated_download_allowed": False,
            "robots_policy": "HF Hub API",
            "rate_limit": "BLOCKED",
            "attribution_required": True,
            "attribution_text": "Vasy7777/cs2-demo-archive",
            "retention_constraints": "Contem .tga/.mp4/.parquet; 0 Mirage .dem brutos.",
            "estimated_mirage_maps": 0,
            "overlaps_original_baseline": False,
            "status": "REJECTED",
            "decision_notes": "Sem corpus .dem bruto de de_mirage.",
        },
        {
            "source_id": "hltv_direct_scraping",
            "source_name": "HLTV.org Direct Automated Scraping",
            "base_url": "https://www.hltv.org",
            "access_method": "WEB_SCRAPING",
            "license": "Proprietary / HLTV ToS",
            "license_verified_at": verified_at,
            "redistribution_allowed": False,
            "automated_download_allowed": False,
            "robots_policy": "Cloudflare anti-bot + ToS restritivo para coleta automatizada",
            "rate_limit": "PROHIBITED",
            "attribution_required": True,
            "attribution_text": "HLTV.org",
            "retention_constraints": "Proibido contornar Cloudflare, CAPTCHA, auth ou scraping automatizado.",
            "estimated_mirage_maps": 0,
            "overlaps_original_baseline": False,
            "status": "REJECTED",
            "decision_notes": "Scraping direto expressamente proibido; somente manual_ingest aceita pacotes fornecidos pelo operador.",
        },
    ]

    approved = [s for s in sources if s["status"] == "APPROVED"]
    return {
        "marco": MACROFASE,
        "generated_at_utc": verified_at,
        "review_label": "AGENT_REVIEWED",
        "summary": {
            "total_evaluated": len(sources),
            "approved_count": len(approved),
            "manual_review_required_count": sum(1 for s in sources if s["status"] == "MANUAL_REVIEW_REQUIRED"),
            "rejected_count": sum(
                1 for s in sources if s["status"] in {"REJECTED", "REJECTED_FOR_CANONICAL_TR_CORPUS"}
            ),
            "approved_estimated_mirage_files": sum(int(s["estimated_mirage_maps"]) for s in approved),
            "target_mirage_maps": 1000,
            "note_on_1000_target": (
                "Fontes APPROVED abertas somam ~419 arquivos .dem candidatos; corpus prossegue em ondas "
                "(PILOT 25 -> WAVE_1 100 -> WAVE_2 300 -> restante APPROVED) e emitira "
                "POSITIONING_V3_PRO_CORPUS_SOURCE_APPROVAL_REQUIRED se permanecer < 1.000 ao esgotar fontes APPROVED."
            ),
        },
        "sources": sources,
    }


def build_acquisition_contract() -> dict[str, Any]:
    """Contrato operacional de aquisicao, extracao seletiva e diversidade."""
    return {
        "marco": MACROFASE,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "target_unit": "VALID_DE_MIRAGE_CS2_MAP",
        "waves": [
            {"name": "PILOT", "target_accepted_cumulative": 25, "max_repair_cycles": 2},
            {"name": "WAVE_1", "target_accepted_cumulative": 100, "max_repair_cycles": 2},
            {"name": "WAVE_2", "target_accepted_cumulative": 300, "max_repair_cycles": 2},
            {"name": "WAVE_3", "target_accepted_cumulative": 1000, "max_repair_cycles": 2},
        ],
        "diversity_targets_final_corpus": {
            "max_team_share": 0.10,
            "max_event_share": 0.15,
            "apply_as_discard_filter_in_early_waves": False,
            "when_capped_by_approved_sources": "DIVERSITY_TARGET_NOT_YET_REACHED_USE_SAMPLING_WEIGHT",
        },
        "download_rules": {
            "manifest_path": "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/manifests/download_manifest.jsonl",
            "append_only": True,
            "partial_extension": ".partial",
            "atomic_rename_on_verify": True,
            "resume_http_range": True,
            "timeout_seconds": [15, 120],
            "max_retries": 3,
            "exponential_backoff_base_seconds": 2.0,
            "rate_limit_min_delay_seconds": 0.35,
            "sanitize_urls_before_persist": True,
        },
        "selective_extraction_rules": {
            "manifest_path": "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/manifests/extraction_manifest.jsonl",
            "allowed_maps": ["de_mirage"],
            "allowed_demo_header_prefix": "PBDEMS2",
            "reject_csgo_header": "HL2DEMO",
            "require_gotv_when_multi_player": True,
        },
        "safe_raw_deletion_rules": {
            "retain_raw_audit_percent": 5.0,
            "min_audit_sample_at_1000": 50,
            "min_audit_per_event": 1,
            "min_audit_per_map_build": 1,
            "retain_all_parser_bug_demos": True,
            "delete_only_when_all_true": [
                "parse_status == SUCCESS",
                "quality_status == ACCEPTED",
                "shard_exists == true",
                "shard_size > 0",
                "shard_sha256_valid == true",
                "row_count > 0",
                "lineage_registered == true",
                "split_assignment_registered == true",
                "overlap_audit_done == true",
                "manifest_fsync_done == true",
            ],
        },
    }


def assert_source_approved(source_id: str, audit: dict[str, Any]) -> dict[str, Any]:
    """Bloqueia qualquer tentativa de download automatizado de fonte nao-APPROVED."""
    by_id = {s["source_id"]: s for s in audit.get("sources", [])}
    if source_id not in by_id:
        raise PermissionError(f"Fonte desconhecida no compliance audit: {source_id}")
    entry = by_id[source_id]
    if entry.get("status") != "APPROVED" or not entry.get("automated_download_allowed"):
        raise PermissionError(
            f"Download automatizado bloqueado para {source_id}: status={entry.get('status')}, "
            f"automated_download_allowed={entry.get('automated_download_allowed')}"
        )
    return entry


def write_compliance_and_contracts(
    corpus_root: Path,
    repo_artifact_dir: Path | None = None,
    repo_root: Path | None = None,
) -> dict[str, Any]:
    """Materializa source_compliance_audit.json e acquisition_contract.json."""
    r_root = (repo_root or REPO_ROOT).resolve()
    art_dir = (repo_artifact_dir or REPO_ARTIFACT_DIR).resolve()
    audit = build_source_compliance_audit()
    contract = build_acquisition_contract()
    p_audit = art_dir / "source_compliance_audit.json"
    p_contract = art_dir / "acquisition_contract.json"
    write_json_atomic(p_audit, audit)
    write_json_atomic(p_contract, contract)
    write_json_atomic(corpus_root / "manifests" / "source_compliance_audit.json", audit)
    write_json_atomic(corpus_root / "manifests" / "acquisition_contract.json", contract)
    return {
        "source_compliance_audit": to_portable_path(p_audit, corpus_root, r_root),
        "acquisition_contract": to_portable_path(p_contract, corpus_root, r_root),
        "approved_sources": [s["source_id"] for s in audit["sources"] if s["status"] == "APPROVED"],
    }
