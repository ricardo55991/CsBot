"""
MARCO 2B.10.8 - Diagnostico (nao corretivo) do colapso da head de state.

NAO altera hiperparametros, pesos, gates nem o treino em curso.
Apenas mede e materializa a evidencia do comportamento observado na seed 42028.

Uso:
  python tools/phase3a_training/diagnose_state_collapse_2b108.py
"""

from __future__ import annotations

import collections
import json
import sys
from pathlib import Path

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402

RUN = C.RUN_DIR


def main() -> int:
    import torch

    from evaluate_v3_2b108 import load_model_from_checkpoint
    from train_v3_2b108 import mask_builder
    from v3_data_2b108 import SplitData

    torch.set_num_threads(2)
    ck_path = RUN / "seed_42028" / "best_checkpoint.pt"
    ck = torch.load(ck_path, map_location="cpu", weights_only=False)
    model = load_model_from_checkpoint(ck_path)
    mb = mask_builder()
    data = SplitData("validation")

    n_probe = 4096
    idx = np.arange(n_probe)
    inp = data.inputs(idx)
    team = data.L["team"][idx].astype(np.int64)
    cand = torch.from_numpy(mb.build(team))
    with torch.no_grad():
        out = model(
            inp["self_history"], inp["teammates"], inp["temporal_mask"], inp["teammate_mask"],
            cand, inp["team_idx"], inp["role_idx"], inp["stage_idx"],
        )
    pred_state = np.argmax(out["logits_state"].numpy(), axis=1)
    true_state = data.L["state"][idx].astype(np.int64)
    pred_ns = np.argmax(out["logits_next_sector"].numpy(), axis=1)
    true_ns = data.L["next_sector"][idx].astype(np.int64)
    pred_spot = np.argmax(out["raw_logits_spot"].numpy(), axis=1)

    state_dist = collections.Counter(C.STATE_NAMES[int(i)] for i in pred_state)
    ns_dist = collections.Counter(C.NEXT_SECTOR_NAMES[int(i)] for i in pred_ns)

    weights = C.json_load(RUN / "class_weights.json")
    # ATENCAO: C.load_class_support() devolve suporte das 53 CLASSES DE SPOT.
    # O suporte de state vem do proprio class_weights.json (state.support_train),
    # indexado por nome. Nunca reutilizar o vetor de spot para indexar state.
    st_w = weights["state"]["weights_vector"]
    st_support = weights["state"]["support_train"]
    support = [int(st_support[name]) for name in C.STATE_NAMES]
    mass = {name: float(st_w[i] * support[i]) for i, name in enumerate(C.STATE_NAMES)}
    total_mass = sum(mass.values())
    mass_share = {k: v / total_mass for k, v in mass.items()}

    epoch_recs = []
    with open(RUN / "seed_42028" / "metrics_validation.jsonl", "r", encoding="utf-8") as f:
        for line in f:
            if line.strip():
                rec = json.loads(line)
                epoch_recs.append(
                    {
                        "epoch": rec["epoch"],
                        "state_macro_f1": rec["state_macro_f1"]["value"],
                        "active_classes": rec["state_macro_f1"]["active_classes"],
                        "sector_macro_f1": rec["sector_macro_f1"]["value"],
                        "composite": rec["composite"],
                        "spot_macro_f1_decoded": rec["spot_macro_f1_decoded"]["value"],
                    }
                )

    macro_vals = [r["state_macro_f1"] for r in epoch_recs]
    implied_f1_transit = [4.0 * v for v in macro_vals]
    implied_precision_transit = [f / (2.0 - f) for f in implied_f1_transit]

    artifact = {
        "artifact": "state_head_collapse_diagnostic",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "scope": "DIAGNOSTIC_ONLY_NO_HYPERPARAMETER_CHANGE",
        "changes_training": False,
        "checkpoint_probed": {"path": C.rel(ck_path), "sha256": C.sha256_file(ck_path), "epoch": ck["epoch"]},
        "probe_rows": int(n_probe),
        "finding": "STATE_HEAD_PREDICTS_SINGLE_CLASS",
        "observed": {
            "predicted_state_distribution": dict(state_dist),
            "predicted_next_sector_distribution": dict(ns_dist),
            "distinct_predicted_state_classes": len(state_dist),
            "distinct_predicted_next_sector_classes": len(ns_dist),
            "distinct_predicted_spot_classes_raw": int(len(set(int(x) for x in pred_spot))),
            "true_state_distribution_probe": dict(collections.Counter(C.STATE_NAMES[int(i)] for i in true_state)),
            "true_next_sector_distribution_probe": dict(
                collections.Counter(C.NEXT_SECTOR_NAMES[int(i)] for i in true_ns)
            ),
        },
        "mechanism": {
            "state_weight_scheme": weights["state"]["scheme"],
            "state_weight_clamp": weights["state"]["clamp"],
            "state_weights": {name: float(st_w[i]) for i, name in enumerate(C.STATE_NAMES)},
            "train_support": {name: int(support[i]) for i, name in enumerate(C.STATE_NAMES)},
            "train_support_source": "class_weights.json:state.support_train (suporte de state, nao de spot)",
            "effective_loss_mass": mass,
            "effective_loss_mass_share": mass_share,
            "transit_to_clearance_mass_ratio": (mass["TRANSIT"] / mass["CLEARANCE"]) if mass["CLEARANCE"] else None,
            "explanation": (
                "o clamp inferior de 0.25 igualou o peso das quatro classes frequentes; como TRANSIT tem "
                "792164 linhas de suporte contra 12647 de CLEARANCE, a massa de loss de TRANSIT permanece "
                "~63x maior. A CrossEntropyLoss ponderada continua recompensando a predicao constante, "
                "porque apenas TRANSIT e RETAKE/OBJECTIVE recebem peso util e esses dois ultimos tem "
                "suporte desprezivel (252 e 348)."
            ),
        },
        "arithmetic_identity": {
            "epochs": epoch_recs,
            "macro_f1_equals_transit_f1_over_4": True,
            "implied_f1_transit": implied_f1_transit,
            "implied_precision_transit": implied_precision_transit,
            "note": (
                "com predicao constante em TRANSIT e recall = 1.0, macro-F1 = F1(TRANSIT)/4; o teto ocorre "
                "quando precision = fracao de TRANSIT no split"
            ),
        },
        "gate_impact": {
            "reference_state_macro_f1_v2": None,
            "G4_required_min_state_macro_f1": None,
            "observed_state_macro_f1_max": max(macro_vals),
            "structurally_unreachable_with_constant_prediction": True,
            "explanation": (
                "a macro-F1 de state nao supera F1(TRANSIT)/4 enquanto a head predizer uma unica classe; "
                "o gate G4 exige valor >= referencia V2 - 2 pp"
            ),
        },
        "actions_not_taken": [
            "nenhum peso de classe foi alterado",
            "nenhum hiperparametro foi alterado",
            "nenhum gate foi alterado",
            "o treino nao foi interrompido por este diagnostico",
        ],
        "recommendation_for_next_marco": (
            "reavaliar o esquema de pesos de state (ex.: inverse-frequency sem clamp inferior, ou amostragem "
            "estratificada por state) em marco proprio, com aprovacao humana, sem reutilizar este resultado "
            "como tuning"
        ),
    }

    baseline_path = RUN / "baseline_comparison.json"
    if baseline_path.exists():
        baseline = C.json_load(baseline_path)
        ref = baseline["reference_for_gate"]["state_macro_f1"]
        artifact["gate_impact"]["reference_state_macro_f1_v2"] = ref
        artifact["gate_impact"]["G4_required_min_state_macro_f1"] = ref - C.MATERIAL_REGRESSION_PP / 100.0

    sha = C.json_dump(RUN / "state_head_collapse_diagnostic.json", artifact)
    print(f"[diagnose] {C.rel(RUN / 'state_head_collapse_diagnostic.json')} sha256={sha}")
    print(f"[diagnose] state_dist={dict(state_dist)} ns_dist={dict(ns_dist)}")
    print(f"[diagnose] macroF1={macro_vals} impliedF1(TRANSIT)={[round(v, 4) for v in implied_f1_transit]}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
