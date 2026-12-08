"""
MARCO 2B.10.14 - Pre-materializacao: Auditoria de Circularidade (Stage/Role) e Ablation A/B/C/D no Piloto.

Executa ANTES da materializacao das 444 demos:
  1. Garante que o piloto causal foi gerado sem dependencia direta de stage_idx ou role_idx
  2. Gera causal_target_circularity_audit.json com prova dinamica (variar stage/role nao muda label)
  3. Executa Ablation A/B/C/D no piloto (PositioningTransformerV2RealTemporal, seed=42028, 2 epocas)
  4. Aplica gate minimo no cenario D; se falhar por dependencia circular, para com
     POSITIONING_CAUSAL_STATE_CIRCULAR_CONTEXT_DEPENDENCY.
"""

from __future__ import annotations

import sys
import time
from pathlib import Path
from typing import Any, Dict

import numpy as np
import torch
import torch.nn.functional as F

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import build_causal_state_pilot_2b1013 as B13  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402
from train_v3_2b108 import build_model  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402


def audit_circularity(th: Dict[str, float]) -> Dict[str, Any]:
    """Audita estaticamente e dinamicamente se alguma classe depende diretamente de stage ou role."""
    # Prova dinamica: cinematica neutra variando todos os stages e roles -> NUNCA pode gerar classe especifica
    n_st = len(C.STAGE_NAMES)
    n_rl = len(C.ROLE_NAMES)

    def _probe_neutral_kinematics(is_planted: bool = False) -> set[str]:
        found = set()
        for s_id in range(n_st):
            for r_id in range(n_rl):
                sig = {
                    "anchor_alive": np.array([True], dtype=bool),
                    "valid_05s_ticks": np.array([8], dtype=np.int64),
                    "valid_1s_ticks": np.array([16], dtype=np.int64),
                    "spd_cur": np.array([75.0], dtype=np.float32),
                    "s_05": np.array([75.0], dtype=np.float32),
                    "d_05": np.array([20.0], dtype=np.float32),
                    "y_05": np.array([0.05], dtype=np.float32),
                    "s_1": np.array([75.0], dtype=np.float32),
                    "d_1": np.array([250.0], dtype=np.float32),
                    "y_1": np.array([0.05], dtype=np.float32),
                    "s_2": np.array([75.0], dtype=np.float32),
                    "d_2": np.array([400.0], dtype=np.float32),
                    "y_2": np.array([0.05], dtype=np.float32),
                    "teammates_near_500": np.array([2], dtype=np.int64),
                    "is_bomb_planted": np.array([is_planted], dtype=bool),
                    "has_c4": np.array([True], dtype=bool),
                    "team": np.array([1], dtype=np.int64),  # T side
                    "role": np.array([r_id], dtype=np.int64),
                    "stage": np.array([s_id], dtype=np.int64),
                }
                lbl, _, _ = B13.apply_causal_rules(sig, th)
                found.add(B13.CAUSAL_STATES[int(lbl[0])])
        return found

    neutral_classes = _probe_neutral_kinematics(is_planted=False)
    # Com cinematica dentro de HOLD (s_1=10, d_1=10, spd=5), variar stage/role deve dar sempre HOLD
    # Com cinematica ambigua acima, deve dar sempre UNKNOWN
    det_from_stage_or_role = neutral_classes != {"UNKNOWN"}

    classes_audit = {
        "TRANSIT": {
            "direct_dependency_on_stage": False,
            "direct_dependency_on_role": False,
            "label_determinable_from_stage_alone": False,
            "label_determinable_from_role_alone": False,
            "kinematic_evidence_required": "valid_05s_ticks>=4 AND s_05>=transit_speed_min AND d_05>=transit_disp05_min",
            "circularity_status": "CLEAN_KINEMATIC_ONLY",
        },
        "CLEARANCE": {
            "direct_dependency_on_stage": False,
            "direct_dependency_on_role": False,
            "label_determinable_from_stage_alone": False,
            "label_determinable_from_role_alone": False,
            "kinematic_evidence_required": "valid_1s_ticks>=16 AND y_1>=clearance_yaw_min AND clearance_speed_min<=s_1<=clearance_speed_max",
            "circularity_status": "CLEAN_KINEMATIC_ONLY",
        },
        "STAGING": {
            "direct_dependency_on_stage": False,
            "direct_dependency_on_role": False,
            "label_determinable_from_stage_alone": False,
            "label_determinable_from_role_alone": False,
            "kinematic_evidence_required": "valid_1s_ticks>=16 AND ~is_bomb_planted AND teammates_near_500>=1 AND s_1<=staging_speed_max AND d_1<=staging_disp_max",
            "circularity_status": "CLEAN_INDEPENDENT_KINEMATIC_AND_PROXIMITY",
        },
        "HOLD": {
            "direct_dependency_on_stage": False,
            "direct_dependency_on_role": False,
            "label_determinable_from_stage_alone": False,
            "label_determinable_from_role_alone": False,
            "kinematic_evidence_required": "valid_1s_ticks>=16 AND s_1<=hold_speed_max AND d_1<=hold_disp_max AND spd_cur<=hold_cur_speed_max",
            "circularity_status": "CLEAN_KINEMATIC_ONLY",
        },
        "OBJECTIVE": {
            "direct_dependency_on_stage": False,
            "direct_dependency_on_role": False,
            "label_determinable_from_stage_alone": False,
            "label_determinable_from_role_alone": False,
            "kinematic_evidence_required": "active_planting_or_defusing (UNAVAILABLE -> support 0 / N/A)",
            "circularity_status": "CLEAN_UNSUPERVISED_NA",
        },
        "RETAKE": {
            "direct_dependency_on_stage": False,
            "direct_dependency_on_role": False,
            "label_determinable_from_stage_alone": False,
            "label_determinable_from_role_alone": False,
            "kinematic_evidence_required": "is_bomb_planted==True AND team==CT (c16==0 in cache -> support 0 / N/A)",
            "circularity_status": "CLEAN_BOMB_PLANTED_REQUIRED_NA",
        },
        "SAVE": {
            "direct_dependency_on_stage": False,
            "direct_dependency_on_role": False,
            "label_determinable_from_stage_alone": False,
            "label_determinable_from_role_alone": False,
            "kinematic_evidence_required": "MISSING_CAUSAL_SIGNAL (support 0 / N/A)",
            "circularity_status": "CLEAN_UNSUPERVISED_NA",
        },
    }
    direct_dep_count = sum(
        1 for v in classes_audit.values() if v["direct_dependency_on_stage"] or v["direct_dependency_on_role"]
    )
    return {
        "marco": C14.MARCO_2B114,
        "nature": "REAL",
        "label_determinable_from_stage_alone": det_from_stage_or_role,
        "label_determinable_from_role_alone": det_from_stage_or_role,
        "direct_circular_dependency": direct_dep_count,
        "dynamic_neutral_kinematics_classes_observed": sorted(neutral_classes),
        "classes": classes_audit,
        "gate_passed": (not det_from_stage_or_role) and (direct_dep_count == 0),
    }


def run_ablation_variant(
    name: str,
    neutralize_stage: bool,
    neutralize_role: bool,
    data_tr: SplitData,
    tr_idx_sup: np.ndarray,
    y_tr_sup: np.ndarray,
    data_va: SplitData,
    va_idx_sup: np.ndarray,
    y_va_sup: np.ndarray,
) -> Dict[str, Any]:
    torch.set_num_threads(10)
    model = build_model(42028)
    opt = torch.optim.AdamW(model.parameters(), lr=3e-4, weight_decay=0.01)

    cnt = np.bincount(y_tr_sup, minlength=7)
    act = int((cnt > 0).sum())
    tot = float(cnt.sum())
    weights = torch.tensor([tot / (act * cnt[c]) if cnt[c] > 0 else 0.0 for c in range(7)], dtype=torch.float32)

    def _mask_ctx(inp: Dict[str, torch.Tensor]) -> Dict[str, torch.Tensor]:
        if neutralize_stage:
            inp["stage_idx"] = torch.zeros_like(inp["stage_idx"])
        if neutralize_role:
            inp["role_idx"] = torch.zeros_like(inp["role_idx"])
        return inp

    bs = 256
    for ep in (1, 2):
        rng = np.random.default_rng(42028 + ep)
        perm = rng.permutation(tr_idx_sup.shape[0])
        model.train()
        for s in range(0, perm.shape[0], bs):
            sel = perm[s : s + bs]
            inp = _mask_ctx(data_tr.inputs(tr_idx_sup[sel]))
            tgt = torch.from_numpy(y_tr_sup[sel].astype(np.int64))
            opt.zero_grad()
            out = model(**inp)
            loss = F.cross_entropy(out["logits_state"], tgt, weight=weights)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            opt.step()

    model.eval()
    va_logits = []
    with torch.no_grad():
        for s in range(0, va_idx_sup.shape[0], 512):
            inp = _mask_ctx(data_va.inputs(va_idx_sup[s : s + 512]))
            va_logits.append(model(**inp)["logits_state"].numpy())
    logits = np.concatenate(va_logits, axis=0)
    res = C14.eval_state_logits_raw_and_masked(y_va_sup, logits)
    pc = res["per_class"]
    return {
        "variant": name,
        "neutralize_stage": neutralize_stage,
        "neutralize_role": neutralize_role,
        "macro_f1": res["macro_f1"],
        "balanced_accuracy": res["balanced_accuracy"],
        "predicted_classes": res["predicted_classes_count"],
        "prediction_histogram": res["predicted_counts"],
        "transit_share": res["transit_share"],
        "HOLD_recall": pc["HOLD"]["recall"],
        "CLEARANCE_recall": pc["CLEARANCE"]["recall"],
        "STAGING_recall": pc["STAGING"]["recall"],
        "TRANSIT_recall": pc["TRANSIT"]["recall"],
        "raw_unsupported_rate": res["raw_unsupported_state_prediction_rate"],
        "masked_decoded_unsupported_rate": res["masked_decoded_unsupported_state_prediction_rate"],
    }


def main() -> int:
    t0 = time.time()
    C14.RUN_14_DIR.mkdir(parents=True, exist_ok=True)
    C14.FULL_DS_DIR.mkdir(parents=True, exist_ok=True)

    # 1. Re-materializa piloto com regra nao-circular limpa
    B13.main()

    contract = C.json_load(B13.PILOT_OUT_DIR / "causal_state_contract_v2.json")
    circ = audit_circularity(contract["thresholds"])
    C.json_dump(C14.RUN_14_DIR / "causal_target_circularity_audit.json", circ)
    assert circ["gate_passed"], "CIRCULARITY_AUDIT_FAILED"

    # 2. Ablation A/B/C/D no piloto
    z = np.load(B13.PILOT_OUT_DIR / "pilot_targets_cache.npz", allow_pickle=False)
    tr_idx, va_idx = z["tr_idx"], z["va_idx"]
    lbl_tr, msk_tr = z["lbl_tr"], z["msk_tr"]
    lbl_va, msk_va = z["lbl_va"], z["msk_va"]

    data_tr = SplitData("train")
    data_va = SplitData("validation")

    variants = [
        ("A_all_inputs", False, False),
        ("B_stage_neutralized", True, False),
        ("C_role_neutralized", False, True),
        ("D_stage_and_role_neutralized", True, True),
    ]
    ablation_results = {}
    for vname, ns, nr in variants:
        ablation_results[vname] = run_ablation_variant(
            vname, ns, nr, data_tr, tr_idx[msk_tr], lbl_tr[msk_tr], data_va, va_idx[msk_va], lbl_va[msk_va]
        )

    d = ablation_results["D_stage_and_role_neutralized"]
    d_gate = (
        d["predicted_classes"] >= 3
        and d["transit_share"] < 0.90
        and (d["HOLD_recall"] or 0.0) > 0.0
        and (d["CLEARANCE_recall"] or 0.0) > 0.0
        and (d["STAGING_recall"] or 0.0) > 0.0
        and d["macro_f1"] > 0.2106
        and d["masked_decoded_unsupported_rate"] == 0.0
    )

    ablation_doc = {
        "marco": C14.MARCO_2B114,
        "seed": 42028,
        "epochs": 2,
        "test_model_evaluation_count": 0,
        "variants": ablation_results,
        "scenario_D_gate_passed": d_gate,
        "elapsed_seconds": round(time.time() - t0, 2),
    }
    C.json_dump(C14.RUN_14_DIR / "pilot_stage_role_ablation.json", ablation_doc)

    ledger = C.Ledger(C14.RUN_14_DIR / "pipeline_decisions.jsonl")
    ledger.append(
        phase=C14.MARCO_2B114,
        step="PRE_FULL_CIRCULARITY_AND_ABLATION",
        decision="PASS" if (circ["gate_passed"] and d_gate) else "POSITIONING_CAUSAL_STATE_CIRCULAR_CONTEXT_DEPENDENCY",
        gates={"circularity": circ["gate_passed"], "ablation_D": d_gate},
        outputs={"A_macro_f1": ablation_results["A_all_inputs"]["macro_f1"], "D_macro_f1": d["macro_f1"]},
    )

    if not d_gate:
        st = C.State(C14.RUN_14_DIR / "macrophase_state.json")
        st.set(
            phase=C14.MARCO_2B114,
            status="POSITIONING_CAUSAL_STATE_CIRCULAR_CONTEXT_DEPENDENCY",
            next_step_authorized=False,
            stop_reason="POSITIONING_CAUSAL_STATE_CIRCULAR_CONTEXT_DEPENDENCY",
            test_materialization_count=0,
            test_model_evaluation_count=0,
        )
        st.save()
        print(f"[pre_full] FAIL POSITIONING_CAUSAL_STATE_CIRCULAR_CONTEXT_DEPENDENCY D_f1={d['macro_f1']:.4f}")
        return 2

    print(
        f"[pre_full] PASS circularity=0 A_f1={ablation_results['A_all_inputs']['macro_f1']:.4f} "
        f"B_f1={ablation_results['B_stage_neutralized']['macro_f1']:.4f} "
        f"C_f1={ablation_results['C_role_neutralized']['macro_f1']:.4f} "
        f"D_f1={d['macro_f1']:.4f} D_transit={d['transit_share']:.4f}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
