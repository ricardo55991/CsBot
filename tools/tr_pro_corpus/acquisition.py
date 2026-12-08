"""FASES B e C: Descoberta licenciada, download idempotente (.partial + Range + SHA-256) e extracao seletiva de Mirage."""

from __future__ import annotations

import bz2
import collections
import gzip
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import tarfile
import time
import zipfile
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

import pandas as pd
import pyarrow as pa
import pyarrow.parquet as pq
import requests
import zstandard as zstd
from huggingface_hub import HfApi

from . import (
    PARSER_VERSION,
    SCHEMA_VERSION,
    append_jsonl_fsync,
    read_jsonl,
    sanitize_url,
    sha256_file,
    utc_now_iso,
    write_json_atomic,
)
from .source_audit import assert_source_approved

PBDEMS2_MAGIC = b"PBDEMS2"
HL2DEMO_MAGIC = b"HL2DEMO"
SUPPORTED_ARCHIVE_EXTS = (".dem", ".zip", ".tar", ".tar.gz", ".tgz", ".zst", ".bz2", ".gz", ".rar")


@dataclass
class DemoCandidate:
    """Entrada canonica descoberta em fonte APPROVED (ou manual_ingest)."""

    source_id: str
    source_name: str
    source_url: str
    download_url: str
    repo_path: str
    event: str
    match_id: str
    match_date_utc: str
    team_a: str
    team_b: str
    tier: str
    region: str
    series_format: str
    map_name: str
    map_number: int
    patch_version: str
    rounds_played_hint: int | None
    archive_file_name: str
    expected_size_bytes: int | None
    expected_sha256: str | None
    license_name: str
    attribution: str
    duplicate_stem_count: int = 1
    manual_local_path: str | None = None

    @property
    def demo_stem(self) -> str:
        name = self.archive_file_name
        for suf in (".tar.gz", ".dem.zst", ".dem.bz2", ".dem.gz", ".dem", ".zip", ".rar", ".zst", ".bz2", ".gz"):
            if name.lower().endswith(suf):
                return name[: -len(suf)]
        return Path(name).stem

    @property
    def logical_identity(self) -> str:
        teams = sorted(
            [
                "".join(c for c in self.team_a.lower() if c.isalnum()),
                "".join(c for c in self.team_b.lower() if c.isalnum()),
            ]
        )
        ev = "".join(c for c in self.event.lower() if c.isalnum())
        dt = (self.match_date_utc or "")[:10]
        return f"{ev}|{self.match_id}|{dt}|{'_vs_'.join(teams)}|{self.map_name.lower()}|m{self.map_number}"

    def to_dict(self) -> dict[str, Any]:
        d = asdict(self)
        d["demo_stem"] = self.demo_stem
        d["logical_identity"] = self.logical_identity
        return d


def _parse_teams_and_map_num(stem: str) -> tuple[str, str, int]:
    m_num = 1
    m = re.search(r"-m([1-9])-mirage", stem.lower())
    if m:
        m_num = int(m.group(1))
    clean = re.sub(r"-m[1-9]-mirage.*$|-mirage.*$", "", stem, flags=re.IGNORECASE)
    if "-vs-" in clean.lower():
        parts = re.split(r"-vs-", clean, maxsplit=1, flags=re.IGNORECASE)
        return parts[0].strip("- "), parts[1].strip("- "), m_num
    return "team_a", "team_b", m_num


def _sync_opencs2_metadata_cache(corpus_root: Path, rate_limit_s: float = 0.25) -> pd.DataFrame:
    cache_path = corpus_root / "manifests" / "opencs2_metadata_cache.parquet"
    if cache_path.exists() and cache_path.stat().st_size > 4_096:
        return pd.read_parquet(cache_path)

    api = HfApi()
    meta_paths = [
        x.path
        for x in api.list_repo_tree("blanchon/opencs2_dataset_demo", path_in_repo="data", repo_type="dataset", recursive=True)
        if getattr(x, "path", "").endswith(".parquet")
    ]
    frames: list[pd.DataFrame] = []
    cols = [
        "file_name",
        "match_id",
        "hltv_demo_id",
        "match_url",
        "event",
        "team1",
        "team2",
        "format",
        "stars",
        "match_date",
        "map_index",
        "map_name",
        "patch_version",
        "rounds_played",
        "demo_bytes",
    ]
    for p in meta_paths:
        url = f"https://huggingface.co/datasets/blanchon/opencs2_dataset_demo/resolve/main/{p}"
        resp = requests.get(url, timeout=(10, 30))
        resp.raise_for_status()
        tbl = pq.read_table(io.BytesIO(resp.content))
        keep = [c for c in cols if c in tbl.column_names]
        df = tbl.select(keep).to_pandas()
        df = df[df["map_name"].astype(str).str.lower() == "de_mirage"].copy()
        if not df.empty:
            frames.append(df)
        time.sleep(min(rate_limit_s, 0.15))

    combined = pd.concat(frames, ignore_index=True) if frames else pd.DataFrame(columns=cols)
    cache_path.parent.mkdir(parents=True, exist_ok=True)
    pq.write_table(pa.Table.from_pandas(combined, preserve_index=False), cache_path, compression="zstd")
    return combined


def discover_approved_candidates(
    corpus_root: Path,
    compliance_audit: dict[str, Any],
    *,
    rate_limit_s: float = 0.25,
    include_manual_ingest: bool = True,
    use_local_cache_if_exists: bool = False,
) -> list[DemoCandidate]:
    """Descobre apenas demos Mirage de fontes APPROVED (e manual_ingest se assinado pelo operador)."""
    catalog_cache = corpus_root / "manifests" / "discovered_candidates_cache.json"
    if use_local_cache_if_exists and catalog_cache.exists() and catalog_cache.stat().st_size > 1024:
        cached = json.loads(catalog_cache.read_text(encoding="utf-8"))
        raw_cands = cached.get("candidates", [])
        if raw_cands:
            out: list[DemoCandidate] = []
            for d in raw_cands:
                kw = dict(d)
                kw.pop("demo_stem", None)
                kw.pop("logical_identity", None)
                out.append(DemoCandidate(**kw))
            return out
    by_id = {s["source_id"]: s for s in compliance_audit.get("sources", [])}
    candidates: list[DemoCandidate] = []

    api = HfApi()

    # 1. cs2povarchive/cs2-demos (Apache-2.0, Tier 1 S-Tier 2026)
    if by_id.get("cs2povarchive_cs2_demos", {}).get("status") == "APPROVED":
        src = assert_source_approved("cs2povarchive_cs2_demos", compliance_audit)
        tree = list(api.list_repo_tree("cs2povarchive/cs2-demos", repo_type="dataset", recursive=True))
        for item in tree:
            rp = getattr(item, "path", "")
            sz = getattr(item, "size", None)
            if sz is None or not rp.lower().endswith(".dem") or "mirage" not in rp.lower():
                continue
            parts = rp.split("/")
            ev_slug = parts[0] if len(parts) > 1 else "cs2povarchive_2026"
            match_folder = parts[1] if len(parts) > 2 else ""
            m_id = match_folder.split("-", 1)[0] if match_folder and match_folder[0].isdigit() else Path(rp).stem
            fname = os.path.basename(rp)
            t_a, t_b, m_num = _parse_teams_and_map_num(Path(fname).stem)
            lfs_sha = getattr(getattr(item, "lfs", None), "sha256", None)
            ev_pretty = (
                "CS Asia Championships 2026"
                if "cac2026" in ev_slug.lower()
                else ("IEM Cologne Major 2026" if "cologne" in ev_slug.lower() else ev_slug)
            )
            dl_url = f"https://huggingface.co/datasets/cs2povarchive/cs2-demos/resolve/main/{rp}"
            candidates.append(
                DemoCandidate(
                    source_id="cs2povarchive_cs2_demos",
                    source_name=src["source_name"],
                    source_url=src["base_url"],
                    download_url=sanitize_url(dl_url),
                    repo_path=rp,
                    event=ev_pretty,
                    match_id=str(m_id),
                    match_date_utc="2026-06-01T00:00:00+00:00" if "cologne" in ev_slug.lower() else "2026-04-01T00:00:00+00:00",
                    team_a=t_a,
                    team_b=t_b,
                    tier="TIER_1",
                    region="INTL",
                    series_format="bo3",
                    map_name="de_mirage",
                    map_number=m_num,
                    patch_version="unknown",
                    rounds_played_hint=None,
                    archive_file_name=fname,
                    expected_size_bytes=int(sz),
                    expected_sha256=lfs_sha,
                    license_name=src["license"],
                    attribution=src["attribution_text"],
                )
            )

    # 2. blanchon/opencs2_dataset_demo (CC-BY-4.0)
    if by_id.get("opencs2_dataset_demo", {}).get("status") == "APPROVED":
        src = assert_source_approved("opencs2_dataset_demo", compliance_audit)
        meta_df = _sync_opencs2_metadata_cache(corpus_root, rate_limit_s=rate_limit_s)
        meta_by_key: dict[tuple[str, str], dict[str, Any]] = {}
        meta_by_file: dict[str, dict[str, Any]] = {}
        for rec in meta_df.to_dict(orient="records"):
            fn = os.path.basename(str(rec.get("file_name", "")))
            mid = str(rec.get("match_id", ""))
            meta_by_key[(mid, fn)] = rec
            meta_by_file.setdefault(fn, rec)

        tree = list(
            api.list_repo_tree("blanchon/opencs2_dataset_demo", path_in_repo="demos", repo_type="dataset", recursive=True)
        )
        for item in tree:
            rp = getattr(item, "path", "")
            sz = getattr(item, "size", None)
            if sz is None or not rp.lower().endswith(".dem") or "mirage" not in rp.lower():
                continue
            parts = rp.split("/")
            # Expected: demos/shard-<region>-<hex>/<match_id>/<file>.dem
            shard_tag = parts[1] if len(parts) > 1 else ""
            m_id = parts[2] if len(parts) > 2 else Path(rp).stem
            fname = os.path.basename(rp)
            region = shard_tag.split("-")[1].upper() if shard_tag.startswith("shard-") and len(shard_tag.split("-")) > 1 else "EUROPE"
            meta = meta_by_key.get((str(m_id), fname)) or meta_by_file.get(fname) or {}

            t_a, t_b, m_num = _parse_teams_and_map_num(Path(fname).stem)
            team1 = str(meta.get("team1") or t_a)
            team2 = str(meta.get("team2") or t_b)
            stars = meta.get("stars")
            tier = "TIER_1" if (pd.notna(stars) and float(stars) >= 1) else "TIER_2"
            m_date = meta.get("match_date")
            date_iso = pd.Timestamp(m_date).isoformat() if pd.notna(m_date) else "2026-04-01T00:00:00+00:00"
            m_idx = int(meta["map_index"]) if pd.notna(meta.get("map_index")) else m_num
            rp_hint = int(meta["rounds_played"]) if pd.notna(meta.get("rounds_played")) else None
            lfs_sha = getattr(getattr(item, "lfs", None), "sha256", None)
            dl_url = f"https://huggingface.co/datasets/blanchon/opencs2_dataset_demo/resolve/main/{rp}"
            candidates.append(
                DemoCandidate(
                    source_id="opencs2_dataset_demo",
                    source_name=src["source_name"],
                    source_url=src["base_url"],
                    download_url=sanitize_url(dl_url),
                    repo_path=rp,
                    event=str(meta.get("event") or "OpenCS2 HLTV Event"),
                    match_id=str(m_id),
                    match_date_utc=date_iso,
                    team_a=team1,
                    team_b=team2,
                    tier=tier,
                    region=region,
                    series_format=str(meta.get("format") or "bo3"),
                    map_name="de_mirage",
                    map_number=m_idx,
                    patch_version=str(meta.get("patch_version") or "unknown"),
                    rounds_played_hint=rp_hint,
                    archive_file_name=fname,
                    expected_size_bytes=int(sz),
                    expected_sha256=lfs_sha,
                    license_name=src["license"],
                    attribution=src["attribution_text"],
                )
            )

    # 3. manual_ingest/ local autorizado por manifest.json assinado pelo operador
    if include_manual_ingest:
        manual_dir = corpus_root / "manual_ingest"
        manifest_file = manual_dir / "manifest.json"
        if manifest_file.exists():
            m_data = json.loads(manifest_file.read_text(encoding="utf-8"))
            if m_data.get("approved_manually") is True and m_data.get("license"):
                for item in m_data.get("files", []):
                    local_f = manual_dir / item["file_name"]
                    if not local_f.exists():
                        continue
                    t_a, t_b, m_num = _parse_teams_and_map_num(local_f.stem)
                    candidates.append(
                        DemoCandidate(
                            source_id="local_manual_ingest",
                            source_name="Local Manual Ingest",
                            source_url="local://CSBOT_PRO_MIRAGE_CORPUS_ROOT/manual_ingest",
                            download_url=f"local://manual_ingest/{local_f.name}",
                            repo_path=local_f.name,
                            event=str(item.get("event") or m_data.get("event") or "Manual_Ingest_Event"),
                            match_id=str(item.get("match_id") or local_f.stem),
                            match_date_utc=str(item.get("match_date_utc") or utc_now_iso()),
                            team_a=str(item.get("team_a") or t_a),
                            team_b=str(item.get("team_b") or t_b),
                            tier=str(item.get("tier") or "TIER_1"),
                            region=str(item.get("region") or "INTL"),
                            series_format=str(item.get("series_format") or "bo3"),
                            map_name="de_mirage",
                            map_number=int(item.get("map_number") or m_num),
                            patch_version=str(item.get("patch_version") or "unknown"),
                            rounds_played_hint=item.get("rounds_played"),
                            archive_file_name=local_f.name,
                            expected_size_bytes=int(local_f.stat().st_size),
                            expected_sha256=item.get("sha256"),
                            license_name=str(item.get("license") or m_data["license"]),
                            attribution=str(item.get("attribution") or m_data.get("attribution", "Manual Operator Batch")),
                            manual_local_path=str(local_f),
                        )
                    )

    # Contar colisoes de matchs distintos compartilhando o mesmo demo_stem para Split Lock rigoroso
    unique_matches_per_stem: dict[str, set[str]] = collections.defaultdict(set)
    for c in candidates:
        m_sig = str(c.expected_sha256 or c.match_id)
        unique_matches_per_stem[c.demo_stem].add(m_sig)
    for c in candidates:
        c.duplicate_stem_count = len(unique_matches_per_stem[c.demo_stem])

    # Ordenar em round-robin por (source_id, event) para maximizar diversidade ja no PILOT e WAVE_1
    buckets: dict[str, list[DemoCandidate]] = collections.defaultdict(list)
    for c in sorted(candidates, key=lambda x: (x.event.lower(), x.match_id, x.archive_file_name)):
        buckets[f"{c.source_id}::{c.event}"].append(c)
    ordered_keys = sorted(buckets.keys())
    interleaved: list[DemoCandidate] = []
    idx = 0
    while True:
        added = False
        for k in ordered_keys:
            lst = buckets[k]
            if idx < len(lst):
                interleaved.append(lst[idx])
                added = True
        if not added:
            break
        idx += 1

    write_json_atomic(
        catalog_cache,
        {
            "generated_at_utc": utc_now_iso(),
            "total_candidates": len(interleaved),
            "candidates": [c.to_dict() for c in interleaved],
        },
    )
    return interleaved


def _build_manifest_row(
    c: DemoCandidate,
    *,
    archive_sha256: str | None,
    archive_size_bytes: int | None,
    started_utc: str,
    completed_utc: str,
    http_status: int | None,
    retry_count: int,
    processing_status: str,
    rejection_reason: str | None,
    raw_retained: bool,
) -> dict[str, Any]:
    """Constroi linha com os 26 campos minimos obrigatorios da FASE B."""
    return {
        "SourceId": c.source_id,
        "SourceName": c.source_name,
        "SourceUrl": sanitize_url(c.source_url),
        "DownloadUrl": sanitize_url(c.download_url),
        "Event": c.event,
        "MatchId": c.match_id,
        "MatchDateUtc": c.match_date_utc,
        "TeamA": c.team_a,
        "TeamB": c.team_b,
        "Tier": c.tier,
        "Region": c.region,
        "SeriesFormat": c.series_format,
        "ArchiveFileName": c.archive_file_name,
        "ArchiveSha256": archive_sha256,
        "ArchiveSizeBytes": archive_size_bytes,
        "DownloadStartedUtc": started_utc,
        "DownloadCompletedUtc": completed_utc,
        "HttpStatus": http_status,
        "RetryCount": retry_count,
        "License": c.license_name,
        "Attribution": c.attribution,
        "ProcessingStatus": processing_status,
        "RejectionReason": rejection_reason,
        "RawRetained": raw_retained,
        "ParserVersion": PARSER_VERSION,
        "SchemaVersion": SCHEMA_VERSION,
        "LogicalIdentity": c.logical_identity,
        "DemoStem": c.demo_stem,
        "MapName": c.map_name,
        "MapNumber": c.map_number,
        "RecordedAtUtc": utc_now_iso(),
    }


def load_known_manifest_index(manifest_path: Path) -> tuple[set[str], set[str], dict[str, dict[str, Any]]]:
    """Carrega hashes SHA-256, identidades logicas e ultimo estado conhecido por candidato."""
    known_hashes: set[str] = set()
    known_identities: set[str] = set()
    latest_by_identity: dict[str, dict[str, Any]] = {}
    for row in read_jsonl(manifest_path):
        sha = row.get("ArchiveSha256")
        if sha:
            known_hashes.add(str(sha).lower())
        ident = row.get("LogicalIdentity")
        if ident:
            latest_by_identity[ident] = row
            if row.get("ProcessingStatus") in {
                "DOWNLOAD_VERIFIED",
                "EXTRACTED_MIRAGE",
                "SHARD_VERIFIED_ACCEPTED",
                "DUPLICATE_SKIPPED",
                "QUARANTINED",
                "REJECTED",
            }:
                known_identities.add(ident)
    return known_hashes, known_identities, latest_by_identity


def download_candidate(
    candidate: DemoCandidate,
    corpus_root: Path,
    compliance_audit: dict[str, Any],
    *,
    rate_limit_delay: float = 0.35,
    max_retries: int = 3,
    timeout_sec: tuple[int, int] = (15, 120),
    force_redownload: bool = False,
    manifest_lock: Any | None = None,
) -> dict[str, Any]:
    """Baixa 1 archive/demo de fonte APPROVED com .partial, Range resume, retry exponencial e checksum."""
    manifest_path = corpus_root / "manifests" / "download_manifest.jsonl"
    dl_dir = corpus_root / "downloads_in_progress"
    arch_dir = corpus_root / "archives"
    dl_dir.mkdir(parents=True, exist_ok=True)
    arch_dir.mkdir(parents=True, exist_ok=True)

    def _safe_append(row: dict[str, Any]) -> None:
        if manifest_lock is not None:
            with manifest_lock:
                append_jsonl_fsync(manifest_path, row)
        else:
            append_jsonl_fsync(manifest_path, row)

    if candidate.source_id != "local_manual_ingest":
        assert_source_approved(candidate.source_id, compliance_audit)

    if manifest_lock is not None:
        with manifest_lock:
            known_hashes, known_identities, latest_by_ident = load_known_manifest_index(manifest_path)
    else:
        known_hashes, known_identities, latest_by_ident = load_known_manifest_index(manifest_path)

    # Deduplicacao idempotente antes de baixar
    safe_prefix = f"{candidate.source_id}__{candidate.match_id}"
    archive_path = arch_dir / f"{safe_prefix}__{candidate.archive_file_name}"
    if not force_redownload:
        if candidate.expected_sha256 and candidate.expected_sha256.lower() in known_hashes:
            prev = latest_by_ident.get(candidate.logical_identity)
            if prev and prev.get("LogicalIdentity") != candidate.logical_identity:
                row = _build_manifest_row(
                    candidate,
                    archive_sha256=candidate.expected_sha256.lower(),
                    archive_size_bytes=candidate.expected_size_bytes,
                    started_utc=utc_now_iso(),
                    completed_utc=utc_now_iso(),
                    http_status=None,
                    retry_count=0,
                    processing_status="DUPLICATE_SKIPPED",
                    rejection_reason="DUPLICATE_ARCHIVE_SHA256",
                    raw_retained=False,
                )
                _safe_append(row)
                return {"status": "DUPLICATE_SKIPPED", "manifest_row": row, "archive_path": None}
        if candidate.logical_identity in known_identities:
            return {
                "status": "ALREADY_PROCESSED",
                "manifest_row": latest_by_ident[candidate.logical_identity],
                "archive_path": archive_path if archive_path.exists() else None,
            }

    # Ingestao manual local (sem HTTP)
    if candidate.manual_local_path is not None:
        src_p = Path(candidate.manual_local_path)
        started = utc_now_iso()
        if not src_p.exists():
            row = _build_manifest_row(
                candidate,
                archive_sha256=None,
                archive_size_bytes=0,
                started_utc=started,
                completed_utc=utc_now_iso(),
                http_status=None,
                retry_count=0,
                processing_status="REJECTED",
                rejection_reason="MANUAL_FILE_MISSING",
                raw_retained=False,
            )
            _safe_append(row)
            return {"status": "FAILED", "manifest_row": row, "archive_path": None}
        shutil.copy2(src_p, archive_path)
        sha = sha256_file(archive_path)
        sz = int(archive_path.stat().st_size)
        if candidate.expected_sha256 and sha.lower() != candidate.expected_sha256.lower():
            q_path = corpus_root / "quarantine" / archive_path.name
            shutil.move(str(archive_path), str(q_path))
            row = _build_manifest_row(
                candidate,
                archive_sha256=sha,
                archive_size_bytes=sz,
                started_utc=started,
                completed_utc=utc_now_iso(),
                http_status=None,
                retry_count=0,
                processing_status="QUARANTINED",
                rejection_reason="CHECKSUM_MISMATCH",
                raw_retained=True,
            )
            _safe_append(row)
            return {"status": "QUARANTINED", "manifest_row": row, "archive_path": q_path}
        row = _build_manifest_row(
            candidate,
            archive_sha256=sha,
            archive_size_bytes=sz,
            started_utc=started,
            completed_utc=utc_now_iso(),
            http_status=200,
            retry_count=0,
            processing_status="DOWNLOAD_VERIFIED",
            rejection_reason=None,
            raw_retained=True,
        )
        _safe_append(row)
        return {"status": "DOWNLOAD_VERIFIED", "manifest_row": row, "archive_path": archive_path}

    partial_path = dl_dir / f"{safe_prefix}__{candidate.archive_file_name}.partial"
    started = utc_now_iso()
    last_status: int | None = None
    last_err: str | None = None
    retries_used = 0

    for attempt in range(max_retries + 1):
        retries_used = attempt
        try:
            time.sleep(rate_limit_delay)
            existing_bytes = partial_path.stat().st_size if partial_path.exists() else 0
            headers = {"User-Agent": "CsBot-CorpusPipeline/1.0"}
            mode = "wb"
            if existing_bytes > 0:
                if candidate.expected_size_bytes and existing_bytes == candidate.expected_size_bytes:
                    break
                headers["Range"] = f"bytes={existing_bytes}-"
                mode = "ab"

            with requests.get(candidate.download_url, headers=headers, stream=True, timeout=timeout_sec) as resp:
                last_status = resp.status_code
                if resp.status_code == 416 and existing_bytes > 0:
                    # Range unsatisfiable: file may already be complete; verify size below
                    break
                if resp.status_code == 200 and existing_bytes > 0:
                    mode = "wb"
                    existing_bytes = 0
                elif resp.status_code not in (200, 206):
                    resp.raise_for_status()

                with partial_path.open(mode) as f:
                    for chunk in resp.iter_content(chunk_size=1024 * 1024):
                        if chunk:
                            f.write(chunk)
                    f.flush()
                    os.fsync(f.fileno())
            last_err = None
            break
        except Exception as exc:
            last_err = f"{type(exc).__name__}:{str(exc)[:180]}"
            if attempt < max_retries:
                time.sleep(2.0 ** (attempt + 1))

    completed = utc_now_iso()
    if last_err is not None or not partial_path.exists():
        row = _build_manifest_row(
            candidate,
            archive_sha256=None,
            archive_size_bytes=partial_path.stat().st_size if partial_path.exists() else 0,
            started_utc=started,
            completed_utc=completed,
            http_status=last_status,
            retry_count=retries_used,
            processing_status="DOWNLOAD_FAILED",
            rejection_reason=last_err or "MISSING_PARTIAL",
            raw_retained=partial_path.exists(),
        )
        _safe_append(row)
        return {"status": "DOWNLOAD_FAILED", "manifest_row": row, "archive_path": None}

    actual_size = int(partial_path.stat().st_size)
    if candidate.expected_size_bytes is not None and actual_size != candidate.expected_size_bytes:
        # Nao apagar nem parsear partial inconsistente; move para quarantine se completo falhou
        row = _build_manifest_row(
            candidate,
            archive_sha256=None,
            archive_size_bytes=actual_size,
            started_utc=started,
            completed_utc=completed,
            http_status=last_status,
            retry_count=retries_used,
            processing_status="DOWNLOAD_SIZE_MISMATCH",
            rejection_reason=f"EXPECTED_{candidate.expected_size_bytes}_GOT_{actual_size}",
            raw_retained=True,
        )
        _safe_append(row)
        return {"status": "DOWNLOAD_FAILED", "manifest_row": row, "archive_path": None}

    actual_sha = sha256_file(partial_path)
    if candidate.expected_sha256 and actual_sha.lower() != candidate.expected_sha256.lower():
        q_dest = corpus_root / "quarantine" / archive_path.name
        os.replace(partial_path, q_dest)
        row = _build_manifest_row(
            candidate,
            archive_sha256=actual_sha,
            archive_size_bytes=actual_size,
            started_utc=started,
            completed_utc=completed,
            http_status=last_status,
            retry_count=retries_used,
            processing_status="QUARANTINED",
            rejection_reason="ARCHIVE_SHA256_MISMATCH",
            raw_retained=True,
        )
        _safe_append(row)
        return {"status": "QUARANTINED", "manifest_row": row, "archive_path": q_dest}

    # Rename atomico .partial -> archives/ somente apos verificacao integral
    os.replace(partial_path, archive_path)
    row = _build_manifest_row(
        candidate,
        archive_sha256=actual_sha,
        archive_size_bytes=actual_size,
        started_utc=started,
        completed_utc=completed,
        http_status=last_status,
        retry_count=retries_used,
        processing_status="DOWNLOAD_VERIFIED",
        rejection_reason=None,
        raw_retained=True,
    )
    _safe_append(row)
    return {"status": "DOWNLOAD_VERIFIED", "manifest_row": row, "archive_path": archive_path}


def inspect_demo_header_magic(path: Path) -> tuple[str, str | None]:
    """Verifica header binario antes de invocar demoparser2 (rejeita CS:GO, partials e truncados)."""
    if path.name.endswith(".partial"):
        return "PARTIAL_FORBIDDEN", "PARTIAL_DOWNLOAD_NOT_ALLOWED"
    if not path.exists() or path.stat().st_size < 1024:
        return "TRUNCATED", "FILE_TOO_SMALL_OR_MISSING"
    with path.open("rb") as f:
        head = f.read(16)
    if head.startswith(HL2DEMO_MAGIC):
        return "CSGO_REJECTED", "CSGO_HL2DEMO_HEADER"
    if not head.startswith(PBDEMS2_MAGIC):
        return "INVALID_HEADER", f"UNKNOWN_MAGIC_{head[:8].hex()}"
    return "CS2_VALID_MAGIC", None


def _is_mirage_entry(member_name: str) -> bool:
    low = member_name.lower()
    return low.endswith(".dem") and "mirage" in low


def extract_selective_mirage(
    archive_path: Path,
    candidate: DemoCandidate,
    corpus_root: Path,
    known_demo_hashes: set[str],
) -> dict[str, Any]:
    """FASE C: Extrai somente de_mirage CS2 valido para extracted_pending/ e registra extraction_manifest.jsonl."""
    if archive_path.name.endswith(".partial"):
        raise ValueError(f"Arquivo .partial nunca pode ser extraido ou parseado: {archive_path}")

    ext_manifest = corpus_root / "manifests" / "extraction_manifest.jsonl"
    pending_dir = corpus_root / "extracted_pending"
    pending_dir.mkdir(parents=True, exist_ok=True)
    quarantine_dir = corpus_root / "quarantine"
    quarantine_dir.mkdir(parents=True, exist_ok=True)

    lower = archive_path.name.lower()
    extracted: list[dict[str, Any]] = []
    rejected: list[dict[str, Any]] = []

    def _finalize_candidate_dem(dem_path: Path, member_name: str) -> None:
        magic_status, magic_reason = inspect_demo_header_magic(dem_path)
        sha = sha256_file(dem_path) if dem_path.exists() else None
        sz = int(dem_path.stat().st_size) if dem_path.exists() else 0
        if magic_status != "CS2_VALID_MAGIC":
            q_dest = quarantine_dir / dem_path.name
            if dem_path.exists() and dem_path != q_dest:
                os.replace(dem_path, q_dest)
            rec = {
                "ArchiveFile": archive_path.name,
                "MemberName": member_name,
                "DemoFileName": dem_path.name,
                "DemoSha256": sha,
                "SizeBytes": sz,
                "Status": "REJECTED",
                "RejectionReason": magic_reason,
                "RecordedAtUtc": utc_now_iso(),
            }
            append_jsonl_fsync(ext_manifest, rec)
            rejected.append(rec)
            return

        if sha and sha.lower() in known_demo_hashes:
            dem_path.unlink(missing_ok=True)
            rec = {
                "ArchiveFile": archive_path.name,
                "MemberName": member_name,
                "DemoFileName": dem_path.name,
                "DemoSha256": sha,
                "SizeBytes": sz,
                "Status": "REJECTED",
                "RejectionReason": "DUPLICATE_DEMO_SHA256",
                "RecordedAtUtc": utc_now_iso(),
            }
            append_jsonl_fsync(ext_manifest, rec)
            rejected.append(rec)
            return

        if "mirage" not in member_name.lower() and candidate.map_name.lower() != "de_mirage":
            dem_path.unlink(missing_ok=True)
            rec = {
                "ArchiveFile": archive_path.name,
                "MemberName": member_name,
                "DemoFileName": dem_path.name,
                "DemoSha256": sha,
                "SizeBytes": sz,
                "Status": "REJECTED",
                "RejectionReason": "NON_MIRAGE_MAP_EXCLUDED",
                "RecordedAtUtc": utc_now_iso(),
            }
            append_jsonl_fsync(ext_manifest, rec)
            rejected.append(rec)
            return

        known_demo_hashes.add(sha.lower())
        rec = {
            "ArchiveFile": archive_path.name,
            "MemberName": member_name,
            "DemoFileName": dem_path.name,
            "DemoSha256": sha,
            "SizeBytes": sz,
            "Status": "EXTRACTED_MIRAGE",
            "RejectionReason": None,
            "SourceId": candidate.source_id,
            "MatchId": candidate.match_id,
            "LogicalIdentity": candidate.logical_identity,
            "RecordedAtUtc": utc_now_iso(),
        }
        append_jsonl_fsync(ext_manifest, rec)
        extracted.append({"path": dem_path, "record": rec})

    if lower.endswith(".dem"):
        dest = pending_dir / archive_path.name
        if dest != archive_path:
            shutil.copy2(archive_path, dest)
        _finalize_candidate_dem(dest, archive_path.name)

    elif lower.endswith(".zip"):
        with zipfile.ZipFile(archive_path, "r") as zf:
            for info in zf.infolist():
                if info.is_dir():
                    continue
                if not _is_mirage_entry(info.filename):
                    append_jsonl_fsync(
                        ext_manifest,
                        {
                            "ArchiveFile": archive_path.name,
                            "MemberName": info.filename,
                            "Status": "SKIPPED_NON_MIRAGE",
                            "RejectionReason": "NON_MIRAGE_MAP_EXCLUDED",
                            "RecordedAtUtc": utc_now_iso(),
                        },
                    )
                    continue
                out_name = f"{candidate.source_id}__{candidate.match_id}__{os.path.basename(info.filename)}"
                dest = pending_dir / out_name
                with zf.open(info, "r") as src_f, dest.open("wb") as dst_f:
                    shutil.copyfileobj(src_f, dst_f, length=4 * 1024 * 1024)
                _finalize_candidate_dem(dest, info.filename)

    elif lower.endswith(".tar") or lower.endswith(".tar.gz") or lower.endswith(".tgz"):
        with tarfile.open(archive_path, "r:*") as tf:
            for member in tf.getmembers():
                if not member.isfile():
                    continue
                if not _is_mirage_entry(member.name):
                    append_jsonl_fsync(
                        ext_manifest,
                        {
                            "ArchiveFile": archive_path.name,
                            "MemberName": member.name,
                            "Status": "SKIPPED_NON_MIRAGE",
                            "RejectionReason": "NON_MIRAGE_MAP_EXCLUDED",
                            "RecordedAtUtc": utc_now_iso(),
                        },
                    )
                    continue
                out_name = f"{candidate.source_id}__{candidate.match_id}__{os.path.basename(member.name)}"
                dest = pending_dir / out_name
                extracted_f = tf.extractfile(member)
                if extracted_f is not None:
                    with extracted_f, dest.open("wb") as dst_f:
                        shutil.copyfileobj(extracted_f, dst_f, length=4 * 1024 * 1024)
                    _finalize_candidate_dem(dest, member.name)

    elif lower.endswith(".dem.zst") or lower.endswith(".zst"):
        stem_name = archive_path.name[:-4] if lower.endswith(".zst") else archive_path.stem
        if not stem_name.lower().endswith(".dem"):
            stem_name += ".dem"
        if "mirage" not in stem_name.lower():
            rejected.append({"ArchiveFile": archive_path.name, "Status": "REJECTED", "RejectionReason": "NON_MIRAGE"})
        else:
            dest = pending_dir / stem_name
            dctx = zstd.ZstdDecompressor()
            with archive_path.open("rb") as ifh, dest.open("wb") as ofh:
                dctx.copy_stream(ifh, ofh)
            _finalize_candidate_dem(dest, stem_name)

    elif lower.endswith(".dem.bz2") or lower.endswith(".bz2"):
        stem_name = archive_path.name[:-4] if lower.endswith(".bz2") else archive_path.stem
        if not stem_name.lower().endswith(".dem"):
            stem_name += ".dem"
        dest = pending_dir / stem_name
        with bz2.open(archive_path, "rb") as ifh, dest.open("wb") as ofh:
            shutil.copyfileobj(ifh, ofh, length=4 * 1024 * 1024)
        _finalize_candidate_dem(dest, stem_name)

    elif lower.endswith(".dem.gz") or lower.endswith(".gz"):
        stem_name = archive_path.name[:-3] if lower.endswith(".gz") else archive_path.stem
        if not stem_name.lower().endswith(".dem"):
            stem_name += ".dem"
        dest = pending_dir / stem_name
        with gzip.open(archive_path, "rb") as ifh, dest.open("wb") as ofh:
            shutil.copyfileobj(ifh, ofh, length=4 * 1024 * 1024)
        _finalize_candidate_dem(dest, stem_name)

    elif lower.endswith(".rar"):
        tar_bin = shutil.which("tar")
        if not tar_bin:
            raise RuntimeError("Extrator .rar (bsdtar) indisponivel no host.")
        list_res = subprocess.run([tar_bin, "-tf", str(archive_path)], capture_output=True, text=True, check=False)
        if list_res.returncode != 0:
            raise RuntimeError(f"Falha ao inspecionar RAR {archive_path.name}: {list_res.stderr[:120]}")
        mirage_members = [m.strip() for m in list_res.stdout.splitlines() if _is_mirage_entry(m.strip())]
        temp_sub = corpus_root / "temp" / f"rar_{hashlib.md5(archive_path.name.encode()).hexdigest()[:10]}"
        temp_sub.mkdir(parents=True, exist_ok=True)
        try:
            for mem in mirage_members:
                subprocess.run([tar_bin, "-xf", str(archive_path), "-C", str(temp_sub), mem], check=True)
                ext_f = temp_sub / mem
                dest = pending_dir / f"{candidate.source_id}__{candidate.match_id}__{os.path.basename(mem)}"
                if ext_f.exists():
                    os.replace(ext_f, dest)
                    _finalize_candidate_dem(dest, mem)
        finally:
            shutil.rmtree(temp_sub, ignore_errors=True)
    else:
        raise ValueError(f"Formato de archive nao suportado: {archive_path.suffix}")

    return {"extracted": extracted, "rejected": rejected}
