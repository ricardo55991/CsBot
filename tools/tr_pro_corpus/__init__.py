"""Pipeline do Corpus Profissional Mirage TR V3.1 (Macrofase 2B.10.21A)."""

from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
from datetime import datetime, timezone
from pathlib import Path
from typing import Any
from urllib.parse import urlsplit, urlunsplit

MACROFASE = "2B.10.21A"
PARSER_VERSION = "tr_pro_corpus_demoparser2_v1.0.0"
SCHEMA_VERSION = "tr_pro_corpus_schema_v1.0.0"
DEFAULT_CORPUS_ROOT = r"D:\CsBot_Mirage_Pro_Corpus"
REPO_ROOT = Path(__file__).resolve().parents[2]
REPO_ARTIFACT_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "tr_professional_corpus_v1"
)

CORPUS_SUBDIRS = (
    "manifests",
    "downloads_in_progress",
    "archives",
    "extracted_pending",
    "raw_audit_sample",
    "quarantine",
    "parsed_intermediate",
    "parquet_shards",
    "label_shards",
    "dataset_v3_1",
    "dataset_v3_1/train",
    "dataset_v3_1/validation",
    "dataset_v3_1/test",
    "dataset_v3_1/audit_holdout",
    "dataset_v3_1/manifests",
    "dataset_v3_1/schemas",
    "manual_ingest",
    "reports",
    "temp",
    "logs",
)

MIN_FREE_GB_PRODUCTION = 20.0
MIN_FREE_BYTES_TEST = 50 * 1024 * 1024


def utc_now_iso() -> str:
    """Retorna timestamp ISO-8601 UTC."""
    return datetime.now(timezone.utc).isoformat()


def resolve_corpus_root(cli_root: str | Path | None = None) -> Path:
    """Resolve a raiz do corpus a partir de CLI, env CSBOT_PRO_MIRAGE_CORPUS_ROOT ou D:."""
    raw = str(cli_root) if cli_root else os.environ.get("CSBOT_PRO_MIRAGE_CORPUS_ROOT", DEFAULT_CORPUS_ROOT)
    return Path(raw).resolve()


def check_storage_root(
    corpus_root: Path,
    *,
    allow_non_d_for_tests: bool = False,
    min_free_gb: float = MIN_FREE_GB_PRODUCTION,
) -> dict[str, Any]:
    """Valida que a raiz do corpus aponta para D: (em producao) e possui espaco livre suficiente."""
    resolved = corpus_root.resolve()
    drive = resolved.drive.upper()
    if not allow_non_d_for_tests and drive != "D:":
        raise ValueError(
            f"POSITIONING_V3_PRO_CORPUS_STORAGE_INVALID: corpus root {resolved} deve residir no drive D:."
        )
    anchor = Path(resolved.anchor) if resolved.anchor else resolved
    probe_target = resolved if resolved.exists() else anchor
    usage = shutil.disk_usage(probe_target)
    free_gb = usage.free / (1024.0 ** 3)
    sufficient = free_gb >= min_free_gb if not allow_non_d_for_tests else usage.free >= MIN_FREE_BYTES_TEST
    if not sufficient:
        raise RuntimeError(
            f"POSITIONING_V3_PRO_CORPUS_STORAGE_INSUFFICIENT: {free_gb:.2f} GB livres < {min_free_gb:.2f} GB."
        )
    return {
        "drive": drive or "LOCAL",
        "total_bytes": int(usage.total),
        "used_bytes": int(usage.used),
        "free_bytes": int(usage.free),
        "free_gb": round(free_gb, 3),
        "sufficient": True,
    }


def ensure_corpus_dirs(
    corpus_root: Path,
    *,
    allow_non_d_for_tests: bool = False,
    min_free_gb: float = MIN_FREE_GB_PRODUCTION,
) -> dict[str, Path]:
    """Cria toda a hierarquia obrigatoria em D:\\CsBot_Mirage_Pro_Corpus e valida espaco livre."""
    check_storage_root(corpus_root, allow_non_d_for_tests=allow_non_d_for_tests, min_free_gb=min_free_gb)
    corpus_root.mkdir(parents=True, exist_ok=True)
    dirs: dict[str, Path] = {"root": corpus_root}
    for sub in CORPUS_SUBDIRS:
        p = corpus_root / sub
        p.mkdir(parents=True, exist_ok=True)
        dirs[sub] = p
    return dirs


def sha256_file(path: Path, chunk_size: int = 8 * 1024 * 1024) -> str:
    """Calcula SHA-256 completo (64 hex) por streaming em blocos."""
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            chunk = f.read(chunk_size)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def sanitize_url(url: str) -> str:
    """Remove credenciais embutidas, query tokens e fragmentos de qualquer URL."""
    if not url:
        return ""
    if url.startswith("manual://") or url.startswith("local://"):
        return re.sub(r"\?.*$", "", url)
    parts = urlsplit(url)
    netloc = parts.netloc
    if "@" in netloc:
        netloc = netloc.split("@", 1)[-1]
    clean_query = ""
    if parts.query:
        kept = []
        for pair in parts.query.split("&"):
            k = pair.split("=", 1)[0].lower()
            if any(sec in k for sec in ("token", "key", "auth", "sig", "pass", "secret", "cred")):
                continue
            kept.append(pair)
        clean_query = "&".join(kept)
    return urlunsplit((parts.scheme, netloc, parts.path, clean_query, ""))


def to_portable_path(path: Path | str, corpus_root: Path | None = None, repo_root: Path | None = None) -> str:
    """Converte Path fisico para referencia portavel relativa ao repo ou ${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/..."""
    p = Path(path).resolve()
    r_repo = (repo_root or REPO_ROOT).resolve()
    try:
        rel = p.relative_to(r_repo)
        return rel.as_posix()
    except ValueError:
        pass
    if corpus_root is not None:
        r_corp = corpus_root.resolve()
        try:
            rel_c = p.relative_to(r_corp)
            return "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/" + rel_c.as_posix()
        except ValueError:
            pass
    # Fallback seguro: evita vazar letra de drive fixa em manifests portaveis.
    return p.name


def write_json_atomic(path: Path, payload: Any) -> str:
    """Grava JSON formatado com escrita atomica + fsync e retorna SHA-256 completo."""
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".tmp")
    raw = json.dumps(payload, indent=2, ensure_ascii=False).encode("utf-8")
    with tmp.open("wb") as f:
        f.write(raw)
        f.flush()
        os.fsync(f.fileno())
    os.replace(tmp, path)
    return hashlib.sha256(raw).hexdigest()


def append_jsonl_fsync(path: Path, record: dict[str, Any]) -> None:
    """Anexa uma linha JSONL com flush + fsync obrigatorio (append-only)."""
    path.parent.mkdir(parents=True, exist_ok=True)
    line = (json.dumps(record, ensure_ascii=False) + "\n").encode("utf-8")
    with path.open("ab") as f:
        f.write(line)
        f.flush()
        os.fsync(f.fileno())


def read_jsonl(path: Path) -> list[dict[str, Any]]:
    """Carrega registros de um JSONL se existir."""
    if not path.exists():
        return []
    rows: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if line:
                rows.append(json.loads(line))
    return rows
