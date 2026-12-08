"""FASE F: Streaming, retencao minima em raw_audit_sample e exclusao segura auditada."""

from __future__ import annotations

import hashlib
import math
import os
import shutil
from pathlib import Path
from typing import Any

from . import append_jsonl_fsync, read_jsonl, sha256_file, utc_now_iso


class AuditSamplePolicy:
    """Seleciona demos para raw_audit_sample (>=5%, >=50 em 1000, >=1/evento, >=1/build, 100% bugs)."""

    def __init__(self, corpus_root: Path, retain_percent: float = 5.0, min_at_1000: int = 50) -> None:
        self.corpus_root = corpus_root
        self.audit_dir = corpus_root / "raw_audit_sample"
        self.audit_dir.mkdir(parents=True, exist_ok=True)
        self.retain_percent = retain_percent
        self.min_at_1000 = min_at_1000
        self.retained_events: set[str] = set()
        self.retained_builds: set[str] = set()
        self.retained_count: int = 0
        self.accepted_seen: int = 0

        # Recuperar estado ja existente em caso de resume
        for row in read_jsonl(corpus_root / "manifests" / "raw_deletion_audit.jsonl"):
            if row.get("AuditSampleRetained"):
                self.retained_count += 1
                if row.get("Event"):
                    self.retained_events.add(str(row["Event"]))
                if row.get("MapBuild"):
                    self.retained_builds.add(str(row["MapBuild"]))
            if row.get("QualityStatus") == "ACCEPTED":
                self.accepted_seen += 1

    def should_retain(
        self,
        *,
        demo_sha256: str,
        event: str,
        map_build: str,
        had_parser_bug: bool = False,
        total_accepted_after: int | None = None,
    ) -> tuple[bool, str]:
        """Decide deterministicamente se a demo bruta deve permanecer em raw_audit_sample."""
        if had_parser_bug:
            return True, "PARSER_BUG_OR_EDGE_CASE"
        if event and event not in self.retained_events:
            return True, "FIRST_SAMPLE_FOR_EVENT"
        if map_build and map_build not in self.retained_builds:
            return True, "FIRST_SAMPLE_FOR_MAP_BUILD"
        target_total = total_accepted_after or (self.accepted_seen + 1)
        needed = max(
            math.ceil(target_total * (self.retain_percent / 100.0)),
            self.min_at_1000 if target_total >= 1000 else 0,
        )
        if self.retained_count < needed:
            return True, "AUDIT_PERCENTAGE_QUOTA"
        # Amostragem deterministica adicional por hash (~5%)
        bucket = int(hashlib.sha256(demo_sha256.encode("utf-8")).hexdigest()[:8], 16) % 20
        if bucket == 0:
            return True, "HASH_BUCKET_5PCT"
        return False, "NOT_REQUIRED"

    def mark_retained(self, event: str, map_build: str, count_accepted: bool = True) -> None:
        if count_accepted:
            self.accepted_seen += 1
        self.retained_count += 1
        if event:
            self.retained_events.add(str(event))
        if map_build:
            self.retained_builds.add(str(map_build))

    def mark_accepted_only(self) -> None:
        self.accepted_seen += 1


def safe_delete_raw(
    *,
    corpus_root: Path,
    raw_dem_path: Path | None,
    archive_path: Path | None,
    demo_id: str,
    demo_sha256: str,
    event: str,
    map_build: str,
    parse_status: str,
    quality_status: str,
    shard_path: Path | None,
    recorded_shard_sha256: str | None,
    row_count: int,
    lineage_registered: bool,
    split_assignment_registered: bool,
    overlap_audit_done: bool,
    overlaps_original_baseline: bool,
    original_baseline_split: str | None,
    split_lock_approved: bool,
    manifest_fsync_done: bool,
    audit_policy: AuditSamplePolicy,
    had_parser_bug: bool = False,
) -> dict[str, Any]:
    """Apaga bruto somente quando TODAS as invariantes de verificacao e split lock sao verdadeiras."""
    audit_log = corpus_root / "manifests" / "raw_deletion_audit.jsonl"
    quarantine_dir = corpus_root / "quarantine"
    quarantine_dir.mkdir(parents=True, exist_ok=True)

    shard_ok = (
        shard_path is not None
        and shard_path.exists()
        and shard_path.stat().st_size > 0
        and recorded_shard_sha256 is not None
        and sha256_file(shard_path) == recorded_shard_sha256
    )
    overlap_lock_ok = (not overlaps_original_baseline) or (
        original_baseline_split in {"train", "validation", "test"} and split_lock_approved
    )

    conditions = {
        "parse_success": parse_status == "SUCCESS",
        "quality_accepted": quality_status == "ACCEPTED",
        "shard_valid_and_hash_match": shard_ok,
        "row_count_positive": row_count > 0,
        "lineage_registered": lineage_registered,
        "split_assignment_registered": split_assignment_registered,
        "overlap_audit_done": overlap_audit_done,
        "overlap_split_lock_ok": overlap_lock_ok,
        "manifest_fsync_done": manifest_fsync_done,
    }
    can_delete = all(conditions.values())

    bytes_deleted = 0
    bytes_retained = 0
    audit_retained = False
    audit_reason = "NOT_APPLICABLE"
    action = "KEPT_IN_QUARANTINE"

    if not can_delete:
        # Mover bruto para quarentena se existir e jamais apagar
        for src in (raw_dem_path, archive_path):
            if src is not None and src.exists():
                dst = quarantine_dir / src.name
                if src.resolve() != dst.resolve():
                    os.replace(src, dst)
                bytes_retained += int(dst.stat().st_size)
        record = {
            "DemoId": demo_id,
            "DemoSha256": demo_sha256,
            "Event": event,
            "MapBuild": map_build,
            "QualityStatus": quality_status,
            "Action": action,
            "Conditions": conditions,
            "AuditSampleRetained": False,
            "AuditRetentionReason": "FAILED_SAFE_DELETION_PRECONDITION",
            "BytesDeleted": 0,
            "BytesRetained": bytes_retained,
            "RecordedAtUtc": utc_now_iso(),
        }
        append_jsonl_fsync(audit_log, record)
        return record

    retain, retain_reason = audit_policy.should_retain(
        demo_sha256=demo_sha256,
        event=event,
        map_build=map_build,
        had_parser_bug=had_parser_bug,
    )

    if retain and raw_dem_path is not None and raw_dem_path.exists():
        audit_dest = corpus_root / "raw_audit_sample" / raw_dem_path.name
        if raw_dem_path.resolve() != audit_dest.resolve():
            shutil.copy2(raw_dem_path, audit_dest)
        if sha256_file(audit_dest) != demo_sha256:
            raise IOError(f"Falha ao verificar copia em raw_audit_sample: {audit_dest}")
        bytes_retained = int(audit_dest.stat().st_size)
        audit_retained = True
        audit_reason = retain_reason
        audit_policy.mark_retained(event, map_build, count_accepted=True)
    else:
        audit_policy.mark_accepted_only()

    # Remover .dem temporario de extracted_pending e archive correspondente somente apos copia/verificacao
    seen_paths: set[Path] = set()
    for src in (raw_dem_path, archive_path):
        if src is not None and src.exists():
            res_p = src.resolve()
            if res_p not in seen_paths:
                seen_paths.add(res_p)
                bytes_deleted += int(res_p.stat().st_size)
                res_p.unlink()

    action = "DELETED_AFTER_VERIFIED_SHARD_AND_AUDIT_COPY" if audit_retained else "DELETED_AFTER_VERIFIED_SHARD"
    record = {
        "DemoId": demo_id,
        "DemoSha256": demo_sha256,
        "Event": event,
        "MapBuild": map_build,
        "QualityStatus": quality_status,
        "Action": action,
        "Conditions": conditions,
        "AuditSampleRetained": audit_retained,
        "AuditRetentionReason": audit_reason,
        "BytesDeleted": bytes_deleted,
        "BytesRetained": bytes_retained,
        "RecordedAtUtc": utc_now_iso(),
    }
    append_jsonl_fsync(audit_log, record)
    return record
