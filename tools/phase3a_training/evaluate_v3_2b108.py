"""
MARCO 2B.10.8 - Avaliacao offline completa (validation e train) do checkpoint escolhido.

Gera:
  metrics_validation.json / metrics_train.json  (6 heads, raw + decoded, N/A zero-support)
  per_class_metrics.json
  weak_class_metrics.json
  calibration_metrics.json
  confusion_matrices/

Nunca le o split test.
"""

from __future__ import annotations

import sys

# force UTF-8 stdout
try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import argparse
import json
from pathlib import Path
from typing import Any, Dict

import numpy as np
import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_eval_core_2b108 as E  # noqa: E402
from positioning_model_v2 import PositioningTransformerV2RealTemporal  # noqa: E402
from v3_data_2b108 import CandidateMaskBuilder, SplitData  # noqa: E402
from train_v3_2b108 import build_model, mask_builder  # noqa: E402


def load_model_from_checkpoint(path: Path) -> torch.nn.Module:
    ck = torch.load(path, map_location="cpu", weights_only=False)
    model = build_model(int(ck.get("seed", C.SEEDS[0])))
    model.load_state_dict(ck["model"])
    model.eval()
    return model


def evaluate_split(model, split: str, mb: CandidateMaskBuilder, ctx: Dict[str, Any]) -> Dict[str, Any]:
    data = SplitData(split)
    preds = E.collect(model, data, mb, batch_size=256)
    metrics = E.evaluate_predictions(
        preds, ctx["cat"], ctx["required_idx"], ctx["canary_idx"], with_calibration=True
    )
    metrics.update(
        {
            "artifact": f"metrics_{split}",
            "marco": C.MARCO,
            "nature": "REAL",
            "review_label": C.REVIEW_LABEL,
            "generated_at_utc": C.utcnow(),
            "split": split,
            "rows": int(data.n),
        }
    )
    return metrics


def dump_confusions(metrics: Dict[str, Any], split: str) -> Dict[str, str]:
    out_dir = C.RUN_DIR / "confusion_matrices"
    out_dir.mkdir(parents=True, exist_ok=True)
    written = {}
    mapping = {
        "state": (C.STATE_NAMES, "state"),
        "next_sector": (C.NEXT_SECTOR_NAMES, "next_sector"),
        "spot_decoded": (C.load_catalog()["ids"], "spot_decoded"),
        "spot_raw": (C.load_catalog()["ids"], "spot_raw"),
        "transition": (C.TRANSITION_NAMES, "transition"),
        "exit_trigger": (C.EXIT_TRIGGER_NAMES, "exit_trigger"),
        "transition_occurs": (C.SECTOR_TRANSITION_NAMES, "transition_occurs"),
    }
    for head, (names, fname) in mapping.items():
        block = metrics["heads"][head]
        cm = np.asarray(block["confusion_matrix"], dtype=np.int64)
        p = out_dir / f"{split}_{fname}_confusion.csv"
        with open(p, "w", encoding="utf-8", newline="\n") as f:
            f.write("true\\pred," + ",".join(f'"{n}"' for n in names) + "\n")
            for i, n in enumerate(names):
                f.write(f'"{n}",' + ",".join(str(int(v)) for v in cm[i]) + "\n")
        written[f"{split}_{fname}_confusion.csv"] = C.sha256_file(p)
    return written


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--checkpoint", default=None)
    ap.add_argument("--splits", nargs="*", default=["train", "validation"])
    args = ap.parse_args()

    C.set_threads(C.NUM_THREADS)
    ck_path = Path(args.checkpoint) if args.checkpoint else None
    if ck_path is None:
        sel = C.RUN_DIR / "selected_checkpoint.json"
        if not sel.exists():
            raise SystemExit("ABORT: selected_checkpoint.json ausente; informe --checkpoint")
        ck_path = C.REPO / C.json_load(sel)["checkpoint"]["path"]

    model = load_model_from_checkpoint(ck_path)
    mb = mask_builder()
    ctx = E.load_eval_context()

    artifacts: Dict[str, str] = {}
    all_metrics = {}
    confusions: Dict[str, str] = {}
    for split in args.splits:
        print(f"[evaluate] split={split}")
        m = evaluate_split(model, split, mb, ctx)
        sha = C.json_dump(C.RUN_DIR / f"metrics_{split}.json", m)
        artifacts[f"metrics_{split}.json"] = sha
        confusions.update(dump_confusions(m, split))
        all_metrics[split] = m

    # per_class_metrics.json (consolidado)
    per_class = {
        "artifact": "per_class_metrics",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "checkpoint": {"path": C.rel(ck_path), "sha256": C.sha256_file(ck_path)},
        "splits": {
            s: {
                head: {
                    "macro_f1": m["heads"][head]["macro_f1"],
                    "micro_f1": m["heads"][head]["micro_f1"],
                    "balanced_accuracy": m["heads"][head]["balanced_accuracy"],
                    "per_class": m["heads"][head]["per_class"],
                }
                for head in ["state", "next_sector", "spot_decoded", "transition", "exit_trigger", "transition_occurs"]
            }
            for s, m in all_metrics.items()
        },
    }
    artifacts["per_class_metrics.json"] = C.json_dump(C.RUN_DIR / "per_class_metrics.json", per_class)

    # weak_class_metrics.json: 2 classes sem suporte + 8 com support 1..24
    train_sup = C.load_class_support("train")
    cat = ctx["cat"]
    weak_idx = [i for i, s in enumerate(train_sup) if 0 < s < 25]
    zero_idx = [i for i, s in enumerate(train_sup) if s == 0]
    weak = {
        "artifact": "weak_class_metrics",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "zero_support_classes": {cat["ids"][i]: {"train_support": 0, "status": "N/A"} for i in zero_idx},
        "rare_classes": {},
    }
    for i in weak_idx:
        name = cat["ids"][i]
        entry = {"train_support": int(train_sup[i]), "per_split": {}}
        for s, m in all_metrics.items():
            pc = m["heads"]["spot_decoded"]["per_class"][name]
            raw = m["heads"]["spot_raw"]["per_class"][name]
            entry["per_split"][s] = {
                "support": pc["support"],
                "precision": pc["precision"],
                "recall": pc["recall"],
                "f1": pc["f1"],
                "status": pc.get("status", "OK"),
                "raw_recall": raw["recall"],
            }
        weak["rare_classes"][name] = entry
    weak["conventions"] = {
        "zero_support": "N/A - nunca 0% nem 0.0",
        "rare": "metricas individuais obrigatorias; nunca escondidas em micro-media",
    }
    artifacts["weak_class_metrics.json"] = C.json_dump(C.RUN_DIR / "weak_class_metrics.json", weak)

    # calibration_metrics.json
    cal = {
        "artifact": "calibration_metrics",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "bins": C.ECE_BINS,
        "splits": {
            s: {
                "state": m["heads"]["state"].get("calibration"),
                "state_brier": m["heads"]["state"].get("brier"),
                "spot_decoded": m["heads"]["spot_decoded"].get("calibration"),
                "spot_brier": m["heads"]["spot_decoded"].get("brier"),
            }
            for s, m in all_metrics.items()
        },
    }
    artifacts["calibration_metrics.json"] = C.json_dump(C.RUN_DIR / "calibration_metrics.json", cal)

    # contextual_diversity_metrics.json
    div = {
        "artifact": "contextual_diversity_metrics",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "warning": "SPOT_CONCENTRATION_REVIEW_REQUIRED",
        "formation_compliance": "NOT_EVALUATED",
        "formation_compliance_reason": "dataset nao contem plano tatico real; formacao 2-1-2 nao e inferivel",
        "splits": {s: m["contextual_diversity"] for s, m in all_metrics.items()},
    }
    artifacts["contextual_diversity_metrics.json"] = C.json_dump(C.RUN_DIR / "contextual_diversity_metrics.json", div)

    st = C.State()
    st.complete("evaluation", artifacts)
    C.Ledger().append(
        phase="EVAL", step="evaluate_splits", gates={"splits": args.splits},
        decision="PROCEED", outputs=artifacts, next_action="selection",
    )
    print(f"[evaluate] OK splits={args.splits}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
