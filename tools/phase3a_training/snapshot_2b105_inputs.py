#!/usr/bin/env python3
"""MARCO 2B.10.5 - snapshot imutavel dos insumos (item 1).

Materializa hashes SHA-256 ANTES de qualquer escrita, para provar que o dataset
atual, os seis shards, o manifest, o catalogo de 53 spots, o contrato semantico,
o perfil de mapa e os ONNX permanecem intocados pelo marco.
"""
from __future__ import annotations

import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
RUN_DIR = REPO / "training_runs" / "positioning_v2_real_temporal" / "spot_target_repair_v1"
OUT = RUN_DIR / "input_snapshot.json"

WATCHED = [
    ("dataset_dir_manifest", "datasets/mirage_v2/positioning_v2_full_temporal/dataset_manifest.json"),
    ("shard_000", "datasets/mirage_v2/positioning_v2_full_temporal/shard_000.parquet"),
    ("shard_001", "datasets/mirage_v2/positioning_v2_full_temporal/shard_001.parquet"),
    ("shard_002", "datasets/mirage_v2/positioning_v2_full_temporal/shard_002.parquet"),
    ("shard_003", "datasets/mirage_v2/positioning_v2_full_temporal/shard_003.parquet"),
    ("shard_004", "datasets/mirage_v2/positioning_v2_full_temporal/shard_004.parquet"),
    ("shard_005", "datasets/mirage_v2/positioning_v2_full_temporal/shard_005.parquet"),
    ("supervised_spot_mask_v1", "datasets/mirage_v2/positioning_v2_full_temporal/supervised_spot_mask_v1.json"),
    ("spot_catalog_v3", "datasets/mirage_v2/contracts/mirage_spot_catalog_v3.json"),
    ("spot_semantic_classification", "datasets/mirage_v2/contracts/spot_semantic_classification.json"),
    ("map_profile_de_mirage", "src/CsBotManager/MapProfiles/de_mirage.json"),
    ("nav_graph_de_mirage", "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"),
    ("canonical_temporal_splits_v1", "datasets/mirage_v2/canonical_temporal_splits_v1.json"),
    ("onnx", "models/positioning/de_mirage_positioning_hybrid_v2.onnx"),
    ("onnx_data", "models/positioning/positioning_transformer_hybrid_v2.onnx.data"),
]


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    RUN_DIR.mkdir(parents=True, exist_ok=True)
    files = {}
    for key, rel in WATCHED:
        p = REPO / rel
        if not p.exists():
            files[key] = {"path": rel, "exists": False, "sha256": None, "size_bytes": None}
            continue
        files[key] = {
            "path": rel,
            "exists": True,
            "sha256": sha256_file(p),
            "size_bytes": p.stat().st_size,
        }
    payload = {
        "artifact": "input_snapshot.json",
        "marco": "2B.10.5",
        "phase": "PRE_IMPLEMENTATION",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "command": "python tools/phase3a_training/snapshot_2b105_inputs.py",
        "note": (
            "Hashes lidos diretamente do disco antes de qualquer escrita do marco. "
            "Nenhum destes alvos pode mudar; protected_hashes.json recomputa e compara "
            "apenas o MESMO caminho (regra C2 do 2B.10.4.1)."
        ),
        "files": files,
    }
    OUT.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    missing = [k for k, v in files.items() if not v["exists"]]
    print(json.dumps({
        "status": "PASS" if not missing else "MISSING_FILES",
        "snapshot": str(OUT.relative_to(REPO)).replace("\\", "/"),
        "watched": len(files),
        "missing": missing,
        "sha256": sha256_file(OUT),
    }, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
