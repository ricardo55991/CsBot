"""
MARCO 2B.10.8 - Base comum do retreino offline Positioning V3 candidato.

Contratos congelados:
- 53 classes de spot, ordem canonica do catalogo mirage_spot_catalog_v3.json
- 6 heads: state(7), transition_occurs(2), next_sector(5), spot(53), transition(7), exit_trigger(8)
- populacao de treino = todas as linhas com ao menos uma head supervisionada
- test lido exatamente uma vez, apos congelamento de checkpoint/config

Nenhum arquivo protegido e escrito por este modulo.
"""

from __future__ import annotations

import hashlib
import json
import os
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, Iterable, List, Optional, Sequence

REPO = Path(__file__).resolve().parents[2]

MARCO = "2B.10.8"
SCHEMA_VERSION = "1.0.0"
REVIEW_LABEL = "AGENT_REVIEWED"

# ---------------------------------------------------------------- paths
DATASET_DIR = REPO / "datasets" / "mirage_v2" / "positioning_v2_spot_target_v2" / "full"
CONTRACTS_DIR = REPO / "datasets" / "mirage_v2" / "contracts"
CATALOG_PATH = CONTRACTS_DIR / "mirage_spot_catalog_v3.json"
PREFLIGHT_DIR = (
    REPO / "training_runs" / "positioning_v2_real_temporal" / "spot_target_repair_v1" / "retrain_preflight_v1"
)
RUN_DIR = (
    REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "retrain_offline_v1"
)
CACHE_DIR = Path(r"F:\CS2_MLMove_Pipeline\derived\v3_frame_cache_2b108")
NPZ_DIR = Path(r"F:\CS2_MLMove_Pipeline\extracted_tensors\de_mirage")
MODELS_DIR = REPO / "models" / "positioning"

ONNX_V2 = MODELS_DIR / "de_mirage_positioning_hybrid_v2.onnx"
ONNX_V2_DATA = MODELS_DIR / "positioning_transformer_hybrid_v2.onnx.data"
ONNX_V2_SHA256 = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4"
ONNX_V2_DATA_SHA256 = "bb2506c49dea2ee2ef6ade332b6ef2675d02325c19ba0644562ef8454f49ec69"

ONNX_V3_CANDIDATE = MODELS_DIR / "de_mirage_positioning_hybrid_v3_candidate.onnx"
ONNX_V3_CANDIDATE_DATA = MODELS_DIR / "positioning_transformer_hybrid_v3_candidate.onnx.data"

# ---------------------------------------------------------------- constantes do contrato
SEEDS: List[int] = [42028, 42029, 42030]
NUM_SPOTS = 53
SEQ_LEN = 32
INPUT_DIM = 18
TEAMMATE_COUNT = 4
ECE_BINS = 15
MATERIAL_REGRESSION_PP = 2.0
COMPUTE_BUDGET_HOURS = 36.0
NUM_THREADS = 10

STATE_NAMES = ["TRANSIT", "CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE", "SAVE"]
STATE_MAP = {n: i for i, n in enumerate(STATE_NAMES)}
# Namespace comparavel V2 (6 classes): prefixo exato do V3 (7 classes)
STATE_NAMES_V2 = STATE_NAMES[:6]

SECTOR_TRANSITION_NAMES = ["NO_TRANSITION", "TRANSITION_OCCURS"]
NEXT_SECTOR_NAMES = ["A", "B", "MID", "CT", "T"]
NEXT_SECTOR_MAP = {n: i for i, n in enumerate(NEXT_SECTOR_NAMES)}
TRANSITION_NAMES = ["ADVANCE", "HOLD", "FALLBACK", "ROTATE", "CONVERGE", "COVER", "LURK"]
TRANSITION_MAP = {n: i for i, n in enumerate(TRANSITION_NAMES)}
EXIT_TRIGGER_NAMES = [
    "TIME",
    "CONTACT",
    "FIRST_KILL",
    "TEAMMATE_DEATH",
    "BOMB_SPOTTED",
    "BOMB_PLANTED",
    "UTILITY_EXPIRED",
    "TACTIC_REVISION",
]
EXIT_TRIGGER_MAP = {n: i for i, n in enumerate(EXIT_TRIGGER_NAMES)}

TEAM_MAP = {"CT": 0, "TR": 1, "ANY": 2}
ROLE_NAMES = [
    "SUPPORT",
    "BOMB_CARRIER",
    "SECOND_ENTRY",
    "ANCHOR",
    "RETAKE_ENTRY",
    "ENTRY",
    "LURKER",
    "AWPER",
    "ROTATOR",
    "RETAKE_COVER",
]
ROLE_MAP = {n: i for i, n in enumerate(ROLE_NAMES)}
STAGE_NAMES = ["MapControl", "Staging", "Contact", "Setup", "PostPlant", "Retake"]
STAGE_MAP = {n: i for i, n in enumerate(STAGE_NAMES)}

COMPOSITE_WEIGHTS = {
    "spot_macro_f1": 0.30,
    "spot_mrr": 0.15,
    "spot_top1": 0.10,
    "required_class_recall": 0.15,
    "sector_macro_f1": 0.10,
    "state_macro_f1": 0.10,
    "one_minus_ece": 0.10,
}

HEAD_LOSS_WEIGHTS = {
    "state": 1.0,
    "transition_occurs": 0.5,
    "next_sector": 0.8,
    "spot": 1.5,
    "transition": 0.6,
    "trigger": 0.5,
}

TRAINING_CONFIG = {
    "architecture": "PositioningTransformerV2RealTemporal",
    "hidden_dim": 192,
    "num_layers": 3,
    "num_heads": 6,
    "feedforward_dim": 768,
    "dropout": 0.10,
    "seq_len": SEQ_LEN,
    "input_dim": INPUT_DIM,
    "num_spots": NUM_SPOTS,
    "optimizer": "AdamW",
    "learning_rate": 3e-4,
    "weight_decay": 0.01,
    "gradient_clip_norm": 1.0,
    "scheduler": "cosine_with_warmup",
    "eta_min": 1e-5,
    "warmup_ratio": 0.05,
    "batch_size": 64,
    "max_epochs": 10,
    "early_stopping_patience": 6,
    "seed_base": SEEDS[0],
    "torch_num_threads": NUM_THREADS,
    "amp": "PROHIBITED_ON_THIS_HOST",
}

MASKED_LOGIT_FILL = -1e9

# ---------------------------------------------------------------- utilidades


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def rel(path: Path | str) -> str:
    """Caminho sempre relativo a raiz do repo quando possivel."""
    p = Path(path).resolve()
    try:
        return p.relative_to(REPO).as_posix()
    except ValueError:
        return p.as_posix()


def sha256_file(path: Path | str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def frac(num: int, den: int) -> Dict[str, Any]:
    if den <= 0:
        return {"numerator": int(num), "denominator": int(den), "fraction": None, "expression": f"{num}/{den}"}
    return {
        "numerator": int(num),
        "denominator": int(den),
        "fraction": float(num) / float(den),
        "expression": f"{num}/{den}",
        "percent": 100.0 * float(num) / float(den),
    }


def json_dump(path: Path | str, payload: Any) -> str:
    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        json.dump(payload, f, indent=2, ensure_ascii=False, sort_keys=False)
        f.write("\n")
        f.flush()
        os.fsync(f.fileno())
    return sha256_file(p)


def json_load(path: Path | str) -> Any:
    with open(path, "r", encoding="utf-8") as f:
        return json.load(f)


def npy_dump(path: Path | str, array) -> str:
    import numpy as np

    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    with open(p, "wb") as f:
        np.save(f, array, allow_pickle=False)
        f.flush()
        os.fsync(f.fileno())
    return sha256_file(p)


# ---------------------------------------------------------------- catalogo


def load_catalog() -> Dict[str, Any]:
    cat = json_load(CATALOG_PATH)
    spots = cat["spots"]
    ids = [s["id"] for s in spots]
    sides = [s["side"] for s in spots]
    macros = [get_spot_macro(s) for s in spots]
    return {
        "path": rel(CATALOG_PATH),
        "sha256": sha256_file(CATALOG_PATH),
        "ids": ids,
        "index": {k: i for i, k in enumerate(ids)},
        "sides": sides,
        "macros": macros,
        "count": len(ids),
    }


def get_spot_macro(s: Dict[str, Any]) -> str:
    """Copia literal de materialize_spot_target_v2.get_spot_macro.

    Macro-setor canonico do spot: CT | A | B | MID | DYNAMIC.
    """
    sec = s.get("sector", "") or ""
    bomb = s.get("associated_bombsite", "") or ""
    if "Base CT" in sec or "Ticket" in sec:
        return "CT"
    if bomb == "A" or (
        ("Bombsite A" in sec or "Pal" in sec or "Rampa A" in sec or "Cabecinha" in sec or "Jungle" in sec)
        and "Mid" not in bomb
    ):
        return "A"
    if bomb == "B" or "Bombsite B" in sec or "Mercado B" in sec or "Apartamentos B" in sec:
        return "B"
    if (
        bomb == "Mid"
        or "Mid" in sec
        or "Meio" in sec
        or "Conector" in sec
        or "Top Mid" in sec
        or "Underground" in sec
        or "Ladder" in sec
        or "Janela" in sec
        or "Duto" in sec
    ):
        return "MID"
    return "DYNAMIC"


def determine_transition(state: str, role: str) -> str:
    """Copia literal de canonical_temporal_dataloader.determine_transition (INFERRED)."""
    if state == "TRANSIT":
        if role in ["ENTRY", "RETAKE_ENTRY"]:
            return "ADVANCE"
        if role in ["ROTATOR", "SUPPORT"]:
            return "ROTATE"
        if role == "LURKER":
            return "LURK"
        return "CONVERGE"
    if state in ["HOLD", "OBJECTIVE"]:
        return "HOLD"
    if state == "SAVE":
        return "FALLBACK"
    if state == "CLEARANCE":
        return "COVER"
    return "ADVANCE"


def determine_exit_trigger(state: str, p_stage: str) -> str:
    """Copia literal de canonical_temporal_dataloader.determine_exit_trigger (INFERRED)."""
    if p_stage == "PostPlant":
        return "BOMB_PLANTED"
    if state == "CLEARANCE":
        return "CONTACT"
    if state == "HOLD":
        return "FIRST_KILL"
    if state == "SAVE":
        return "TEAMMATE_DEATH"
    if state == "STAGING":
        return "UTILITY_EXPIRED"
    return "TIME"


def allowed_sides(team: str) -> Sequence[str]:
    if team == "CT":
        return ("CT", "ANY")
    if team == "TR":
        return ("TR", "ANY")
    raise ValueError(f"team invalido: {team!r}")


def team_side_mask(team: str, sides: Sequence[str]):
    import numpy as np

    ok = set(allowed_sides(team))
    return np.array([s in ok for s in sides], dtype=bool)


# ---------------------------------------------------------------- mascaras 2B.10.7


def load_masks() -> Dict[str, Any]:
    files = {
        "supervised_training": "supervised_training_mask.json",
        "runtime_candidate": "runtime_candidate_mask.json",
        "authoritative_canary": "authoritative_canary_mask.json",
    }
    cat = load_catalog()
    out: Dict[str, Any] = {}
    for name, filename in files.items():
        path = PREFLIGHT_DIR / filename
        art = json_load(path)
        order = art["class_order"]
        if order != cat["ids"]:
            raise SystemExit(f"ABORT: class_order divergente entre {name} e catalogo")
        out[name] = {
            "path": rel(path),
            "sha256": sha256_file(path),
            "mask": [bool(x) for x in art["mask"]],
            "active": int(sum(bool(x) for x in art["mask"])),
            "inactive_classes": [c for c, m in zip(order, art["mask"]) if not m],
        }
    return out


def load_class_support(split: str) -> List[int]:
    art = json_load(DATASET_DIR / f"class_support_{split}.json")
    per_class = art.get("per_class")
    if not isinstance(per_class, list):
        raise SystemExit(f"ABORT: class_support_{split}.json sem campo per_class")
    cat = load_catalog()
    by = {r["spot_id"]: int(r["support"]) for r in per_class}
    missing = [c for c in cat["ids"] if c not in by]
    if missing:
        raise SystemExit(f"ABORT: class_support_{split}.json sem {len(missing)} classes")
    return [int(by[c]) for c in cat["ids"]]


def load_class_support_meta(split: str) -> Dict[str, Any]:
    art = json_load(DATASET_DIR / f"class_support_{split}.json")
    return {
        "path": rel(DATASET_DIR / f"class_support_{split}.json"),
        "sha256": sha256_file(DATASET_DIR / f"class_support_{split}.json"),
        "rows": art.get("rows"),
        "supervised_rows": art.get("supervised_rows"),
    }


# ---------------------------------------------------------------- ledger / state


class Ledger:
    """pipeline_decisions.jsonl append-only. Nunca apaga entradas anteriores."""

    def __init__(self, path: Path | None = None):
        self.path = Path(path) if path else (RUN_DIR / "pipeline_decisions.jsonl")
        self.path.parent.mkdir(parents=True, exist_ok=True)

    def append(
        self,
        phase: str,
        step: str,
        inputs: Optional[Dict[str, Any]] = None,
        command: Optional[str] = None,
        gates: Optional[Dict[str, Any]] = None,
        decision: Optional[str] = None,
        outputs: Optional[Dict[str, Any]] = None,
        next_action: Optional[str] = None,
    ) -> Dict[str, Any]:
        entry = {
            "timestamp_utc": utcnow(),
            "marco": MARCO,
            "phase": phase,
            "step": step,
            "inputs": inputs or {},
            "command": command,
            "gates": gates or {},
            "decision": decision,
            "outputs": outputs or {},
            "next_action": next_action,
        }
        with open(self.path, "a", encoding="utf-8", newline="\n") as f:
            f.write(json.dumps(entry, ensure_ascii=False, sort_keys=False) + "\n")
            f.flush()
            os.fsync(f.fileno())
        return entry

    def read(self) -> List[Dict[str, Any]]:
        if not self.path.exists():
            return []
        out = []
        with open(self.path, "r", encoding="utf-8") as f:
            for line in f:
                line = line.strip()
                if line:
                    out.append(json.loads(line))
        return out


class State:
    """macrophase_state.json - estado corrente, historico preservado."""

    def __init__(self, path: Path | None = None):
        self.path = Path(path) if path else (RUN_DIR / "macrophase_state.json")
        self.path.parent.mkdir(parents=True, exist_ok=True)
        if self.path.exists():
            self.data = json_load(self.path)
        else:
            self.data = {
                "marco": MARCO,
                "schema_version": SCHEMA_VERSION,
                "created_at_utc": utcnow(),
                "phase": "INIT",
                "status": "PENDING",
                "completed_steps": [],
                "current_step": None,
                "failed_gates": [],
                "artifacts": {},
                "next_step_authorized": True,
                "stop_reason": None,
                "test_access_count": 0,
                "checkpoint_selected_before_test": False,
                "history": [],
            }

    def set(self, **kwargs: Any) -> None:
        self.data.update(kwargs)
        self.data["updated_at_utc"] = utcnow()

    def complete(self, step: str, artifacts: Optional[Dict[str, str]] = None) -> None:
        if step not in self.data["completed_steps"]:
            self.data["completed_steps"].append(step)
        if artifacts:
            self.data["artifacts"].update(artifacts)
        self.data["current_step"] = step
        self.data["updated_at_utc"] = utcnow()
        self.save()

    def fail_gate(self, gate: str, detail: Any) -> None:
        self.data["failed_gates"].append({"gate": gate, "detail": detail, "timestamp_utc": utcnow()})

    def save(self) -> str:
        self.data["history"].append(
            {
                "timestamp_utc": utcnow(),
                "phase": self.data.get("phase"),
                "status": self.data.get("status"),
                "current_step": self.data.get("current_step"),
                "next_step_authorized": self.data.get("next_step_authorized"),
            }
        )
        return json_dump(self.path, self.data)


def set_threads(n: int = NUM_THREADS) -> None:
    import torch

    torch.set_num_threads(n)


def read_split_columns(split: str, columns: Sequence[str]) -> Dict[str, list]:
    """Le apenas as colunas pedidas dos 37 shards, filtrando pela coluna `split`."""
    import pyarrow.parquet as pq

    shards = sorted(DATASET_DIR.glob("shard_*.parquet"))
    if not shards:
        raise SystemExit(f"ABORT: nenhum shard em {rel(DATASET_DIR)}")
    if "split" not in columns:
        columns = ["split", *columns]
    acc: Dict[str, list] = {c: [] for c in columns if c != "split"}
    for shard in shards:
        table = pq.read_table(shard, columns=list(columns))
        split_col = table.column("split").to_pylist()
        keep = [i for i, s in enumerate(split_col) if s == split]
        if not keep:
            continue
        for c in acc:
            values = table.column(c).to_pylist()
            acc[c].extend(values[i] for i in keep)
    return acc


def shard_inventory() -> List[Dict[str, Any]]:
    import pyarrow.parquet as pq

    out = []
    for shard in sorted(DATASET_DIR.glob("shard_*.parquet")):
        t = pq.read_table(shard, columns=["split"])
        vals = t.column("split").to_pylist()
        counts: Dict[str, int] = {}
        for v in vals:
            counts[v] = counts.get(v, 0) + 1
        out.append(
            {
                "path": rel(shard),
                "sha256": sha256_file(shard),
                "bytes": shard.stat().st_size,
                "rows": len(vals),
                "split_counts": counts,
            }
        )
    return out
