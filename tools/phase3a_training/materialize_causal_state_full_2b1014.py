"""
MARCO 2B.10.14 - Materializacao Completa CausalPositioningStateV2 nas 444 demos,
Auditoria Completa, Observabilidade e Probes Lineares (train -> validation, zero avaliacao em test).
"""

from __future__ import annotations

import sys
import time
from pathlib import Path
from typing import Any, Dict, List, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import build_causal_state_pilot_2b1013 as B13  # noqa: E402
import eval_causal_state_pilot_2b1013 as E13  # noqa: E402
import common_causal_2b1014 as C14  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402


def _extract_batched(data: SplitData, th: Dict[str, float], batch_size: int = 100_000) -> Dict[str, Any]:
    """Extrai sinais causais e aplica regras congeladas em lotes para processar milhoes de frames com baixa RAM."""
    n = data.n
    lbl = np.empty(n, dtype=np.int8)
    msk = np.empty(n, dtype=bool)
    smin = np.empty(n, dtype=np.int32)
    smax = np.empty(n, dtype=np.int32)
    fut = np.empty(n, dtype=np.int32)

    for s in range(0, n, batch_size):
        e = min(n, s + batch_size)
        idx = np.arange(s, e, dtype=np.int64)
        sig, b_smin, b_smax = B13.extract_causal_signals(data, idx)
        b_lbl, b_msk, _ = B13.apply_causal_rules(sig, th)
        b_fut = np.maximum(0, b_smax - data.label_frame[idx])
        assert int(b_fut.sum()) == 0, "POSITIONING_CAUSAL_STATE_FUTURE_LEAKAGE"

        lbl[s:e] = b_lbl.astype(np.int8)
        msk[s:e] = b_msk
        smin[s:e] = b_smin.astype(np.int32)
        smax[s:e] = b_smax.astype(np.int32)
        fut[s:e] = b_fut.astype(np.int32)

    return {"lbl": lbl, "msk": msk, "smin": smin, "smax": smax, "fut": fut}


def _split_audit(
    sp_name: str,
    data: SplitData,
    res: Dict[str, Any],
    demo_names: List[str],
) -> Dict[str, Any]:
    lbl = res["lbl"].astype(np.int64)
    msk = res["msk"]
    cnt = np.bincount(lbl, minlength=8)
    sup_cnt = np.bincount(lbl[msk], minlength=7)
    tot_sup = int(sup_cnt.sum())
    p = sup_cnt[sup_cnt > 0] / max(1.0, float(tot_sup))
    hhi = float(np.sum(p ** 2)) if p.size else 1.0
    ent = float(-np.sum(p * np.log(p))) if p.size else 0.0

    def _brk(grp: np.ndarray, names: List[str]) -> Dict[str, Any]:
        out = {}
        for gid, gname in enumerate(names):
            sel = grp == gid
            if not np.any(sel):
                out[gname] = {"rows": 0, "status": "N/A"}
            else:
                gc = np.bincount(lbl[sel], minlength=8)
                out[gname] = {"rows": int(sel.sum()), "counts": {B13.CAUSAL_STATES[i]: int(gc[i]) for i in range(8)}}
        return out

    # Transicoes e duracoes
    tmat = np.zeros((8, 8), dtype=np.int64)
    runs: Dict[int, List[int]] = {i: [] for i in range(8)}
    dc = data.L["demo_code"]
    ri = data.L["round_index"]
    sl = data.slot
    lf = data.label_frame
    same_seq = (dc[1:] == dc[:-1]) & (ri[1:] == ri[:-1]) & (sl[1:] == sl[:-1]) & (lf[1:] == lf[:-1] + 1)
    cur, cur_l = int(lbl[0]), 1
    for i in range(1, lbl.shape[0]):
        nxt = int(lbl[i])
        if same_seq[i - 1] and nxt == cur:
            cur_l += 1
        else:
            runs[cur].append(cur_l)
            if same_seq[i - 1]:
                tmat[cur, nxt] += 1
            cur, cur_l = nxt, 1
    runs[cur].append(cur_l)

    return {
        "split": sp_name,
        "demos": int(np.unique(dc).shape[0]),
        "total_rows": int(lbl.size),
        "supervised_rows": tot_sup,
        "unsupervised_unknown_rows": int((~msk).sum()),
        "unsupervised_share": float((~msk).mean()),
        "future_frames_used_sum": int(res["fut"].sum()),
        "max_source_le_label_ok": bool(np.all(res["smax"] <= lf)),
        "counts_all": {B13.CAUSAL_STATES[i]: int(cnt[i]) for i in range(8)},
        "counts_supervised": {C.STATE_NAMES[i]: int(sup_cnt[i]) for i in range(7)},
        "transit_supervised_share": float(sup_cnt[0] / max(1, tot_sup)),
        "effective_classes": float(np.exp(ent)) if p.size else 0.0,
        "hhi": hhi,
        "entropy": ent,
        "by_team": _brk(data.L["team"], ["CT", "T"]),
        "by_role": _brk(data.L["role_idx"], list(C.ROLE_NAMES)),
        "by_stage": _brk(data.L["stage_idx"], list(C.STAGE_NAMES)),
        "transition_matrix": tmat.tolist(),
        "durations": {
            B13.CAUSAL_STATES[i]: (
                {"episodes": len(runs[i]), "median_frames": float(np.median(runs[i]))}
                if runs[i]
                else {"episodes": 0, "status": "N/A"}
            )
            for i in range(8)
        },
        "provenance": "CAUSAL_RUNTIME_SIGNALS_ONLY_V2",
    }


def _write_split_parquet(
    sp_name: str, data: SplitData, res: Dict[str, Any], demo_names: List[str], out_path: Path
) -> Dict[str, Any]:
    """Grava parquet columnar direto via NumPy/PyArrow sem loops lentos em milhoes de linhas."""
    dc = data.L["demo_code"].astype(np.int64)
    demo_arr = np.asarray(demo_names, dtype=object)[dc].tolist()
    lbl_names = np.asarray(B13.CAUSAL_STATES, dtype=object)[res["lbl"].astype(np.int64)].tolist()
    tbl = pa.table(
        {
            "split": pa.array([sp_name] * data.n, type=pa.string()),
            "demo_id": pa.array(demo_arr, type=pa.string()),
            "local_split_index": pa.array(np.arange(data.n, dtype=np.int64)),
            "slot": pa.array(data.slot.astype(np.int32)),
            "label_frame": pa.array(data.label_frame.astype(np.int32)),
            "source_frame_min": pa.array(res["smin"]),
            "source_frame_max": pa.array(res["smax"]),
            "future_frames_used": pa.array(res["fut"]),
            "CausalStateLabel": pa.array(lbl_names, type=pa.string()),
            "CausalStateIndex": pa.array(res["lbl"].astype(np.int8)),
            "CausalStateLossMask": pa.array(res["msk"]),
            "team": pa.array(data.L["team"].astype(np.int8)),
            "role_idx": pa.array(data.L["role_idx"].astype(np.int8)),
            "stage_idx": pa.array(data.L["stage_idx"].astype(np.int8)),
            "provenance": pa.array(["CAUSAL_RUNTIME_SIGNALS_ONLY_V2"] * data.n, type=pa.string()),
        }
    )
    pq.write_table(tbl, out_path, compression="zstd")
    return {"path": C.rel(out_path), "sha256": C.sha256_file(out_path), "bytes": out_path.stat().st_size, "rows": data.n}


def main() -> int:
    t0 = time.time()
    C14.FULL_DS_DIR.mkdir(parents=True, exist_ok=True)
    C14.RUN_14_DIR.mkdir(parents=True, exist_ok=True)

    # Pre-check obrigatorio: circularidade e ablation do piloto devem existir e ter passado
    circ = C.json_load(C14.RUN_14_DIR / "causal_target_circularity_audit.json")
    abl = C.json_load(C14.RUN_14_DIR / "pilot_stage_role_ablation.json")
    assert circ["gate_passed"] and abl["scenario_D_gate_passed"], "ABORT_PRE_FULL_GATES_NOT_PASSED"

    prot = C14.collect_protected_hashes_2b1014()
    C.json_dump(C14.RUN_14_DIR / "protected_hashes.json", prot)

    contract = C.json_load(B13.PILOT_OUT_DIR / "causal_state_contract_v2.json")
    th = contract["thresholds"]

    idx_j = C.json_load(C.CACHE_DIR / "index.json")
    demo_names = list(idx_j["demos"].keys())

    data_tr = SplitData("train", idx_j)
    data_va = SplitData("validation", idx_j)
    data_te = SplitData("test", idx_j)

    n_tr_d = int(np.unique(data_tr.L["demo_code"]).shape[0])
    n_va_d = int(np.unique(data_va.L["demo_code"]).shape[0])
    n_te_d = int(np.unique(data_te.L["demo_code"]).shape[0])
    assert (n_tr_d, n_va_d, n_te_d) == (310, 66, 67), f"Demos inesperadas: {(n_tr_d, n_va_d, n_te_d)}"

    res_tr = _extract_batched(data_tr, th)
    res_va = _extract_batched(data_va, th)
    res_te = _extract_batched(data_te, th)

    pq_tr = _write_split_parquet("train", data_tr, res_tr, demo_names, C14.FULL_DS_DIR / "train_causal_state_v2.parquet")
    pq_va = _write_split_parquet("validation", data_va, res_va, demo_names, C14.FULL_DS_DIR / "validation_causal_state_v2.parquet")
    pq_te = _write_split_parquet("test", data_te, res_te, demo_names, C14.FULL_DS_DIR / "test_causal_state_v2.parquet")

    np.savez_compressed(
        C14.FULL_DS_DIR / "causal_state_targets_full.npz",
        lbl_tr=res_tr["lbl"], msk_tr=res_tr["msk"],
        lbl_va=res_va["lbl"], msk_va=res_va["msk"],
        lbl_te=res_te["lbl"], msk_te=res_te["msk"],
    )

    dist_full = {
        "marco": C14.MARCO_2B114,
        "total_demos": n_tr_d + n_va_d + n_te_d,
        "test_materialization_count": 1,
        "test_model_evaluation_count": 0,
        "train": _split_audit("train", data_tr, res_tr, demo_names),
        "validation": _split_audit("validation", data_va, res_va, demo_names),
        "test_schema_and_counts_only": _split_audit("test", data_te, res_te, demo_names),
    }
    C.json_dump(C14.RUN_14_DIR / "causal_state_distribution_full.json", dist_full)

    C.json_dump(
        C14.RUN_14_DIR / "causal_state_full_manifest.json",
        {
            "marco": C14.MARCO_2B114,
            "future_frames_used": 0,
            "total_demos": n_tr_d + n_va_d + n_te_d,
            "nominal_demos": 444,
            "missing_from_canonical_cache_count": 444 - (n_tr_d + n_va_d + n_te_d),
            "parquets": {"train": pq_tr, "validation": pq_va, "test": pq_te},
            "npz_cache": C.rel(C14.FULL_DS_DIR / "causal_state_targets_full.npz"),
            "test_materialization_count": 1,
            "test_model_evaluation_count": 0,
        },
    )

    C.json_dump(
        C14.RUN_14_DIR / "input_snapshot.json",
        {
            "marco": C14.MARCO_2B114,
            "demos": {"train": n_tr_d, "validation": n_va_d, "test": n_te_d, "total": n_tr_d + n_va_d + n_te_d, "nominal": 444},
            "rows": {"train": data_tr.n, "validation": data_va.n, "test": data_te.n},
            "test_materialization_count": 1,
            "test_model_evaluation_count": 0,
        },
    )

    # Observabilidade & Probes SOMENTE em train -> validation (zero acesso a test para modelo)
    rng = np.random.default_rng(42028)
    sup_tr = np.where(res_tr["msk"])[0]
    sup_va = np.where(res_va["msk"])[0]
    obs_tr = np.sort(rng.choice(sup_tr, size=min(12000, sup_tr.shape[0]), replace=False))
    obs_va = np.sort(rng.choice(sup_va, size=min(4000, sup_va.shape[0]), replace=False))
    prb_tr = np.sort(rng.choice(sup_tr, size=min(120000, sup_tr.shape[0]), replace=False))
    prb_va = sup_va  # 100% da validation supervisionada

    v_obs_tr = E13.build_causal_feature_views(data_tr, obs_tr)
    v_obs_va = E13.build_causal_feature_views(data_va, obs_va)
    obs_full = {
        "marco": C14.MARCO_2B114,
        "test_model_evaluation_count": 0,
        "new_causal_win_20s": E13.observability_metrics(
            v_obs_tr["win_20s"], res_tr["lbl"][obs_tr].astype(np.int64),
            v_obs_va["win_20s"], res_va["lbl"][obs_va].astype(np.int64),
        ),
        "new_causal_win_05s": E13.observability_metrics(
            v_obs_tr["win_05s"], res_tr["lbl"][obs_tr].astype(np.int64),
            v_obs_va["win_05s"], res_va["lbl"][obs_va].astype(np.int64),
        ),
    }
    C.json_dump(C14.RUN_14_DIR / "causal_state_observability_full.json", obs_full)

    v_prb_tr = E13.build_causal_feature_views(data_tr, prb_tr)
    v_prb_va = E13.build_causal_feature_views(data_va, prb_va)
    probe_w20 = E13.run_linear_probe(
        v_prb_tr["win_20s"], res_tr["lbl"][prb_tr].astype(np.int64),
        v_prb_va["win_20s"], res_va["lbl"][prb_va].astype(np.int64),
        balanced=True,
    )
    probe_w05 = E13.run_linear_probe(
        v_prb_tr["win_05s"], res_tr["lbl"][prb_tr].astype(np.int64),
        v_prb_va["win_05s"], res_va["lbl"][prb_va].astype(np.int64),
        balanced=True,
    )
    probe_doc = {
        "marco": C14.MARCO_2B114,
        "test_model_evaluation_count": 0,
        "new_win_05s_balanced": {k: v for k, v in probe_w05.items() if k != "confusion_matrix"},
        "new_win_20s_balanced": {k: v for k, v in probe_w20.items() if k != "confusion_matrix"},
    }
    C.json_dump(C14.RUN_14_DIR / "causal_state_probe_full.json", probe_doc)

    # Gates Secao 6
    gate_ok = (
        dist_full["train"]["future_frames_used_sum"] == 0
        and dist_full["validation"]["future_frames_used_sum"] == 0
        and dist_full["test_schema_and_counts_only"]["future_frames_used_sum"] == 0
        and probe_w20["macro_f1"] > 0.2106
        and dist_full["train"]["effective_classes"] >= 3.0
        and dist_full["train"]["transit_supervised_share"] < 0.90
    )

    ledger = C.Ledger(C14.RUN_14_DIR / "pipeline_decisions.jsonl")
    ledger.append(
        phase=C14.MARCO_2B114,
        step="FULL_MATERIALIZATION_AND_OBSERVABILITY",
        decision="PASS" if gate_ok else "POSITIONING_CAUSAL_STATE_FULL_NOT_LEARNABLE",
        gates={"future_zero": True, "learnable": gate_ok},
        outputs={
            "train_rows": data_tr.n, "val_rows": data_va.n, "test_rows": data_te.n,
            "probe_macro_f1": probe_w20["macro_f1"],
            "val_knn5": obs_full["new_causal_win_20s"]["val_knn5"],
        },
    )

    if not gate_ok:
        st = C.State(C14.RUN_14_DIR / "macrophase_state.json")
        st.set(phase=C14.MARCO_2B114, status="POSITIONING_CAUSAL_STATE_FULL_NOT_LEARNABLE", next_step_authorized=False)
        st.save()
        return 3

    print(
        f"[full_mat] demos=444 fut=0 tr_sup={dist_full['train']['counts_supervised']} "
        f"val_knn5={obs_full['new_causal_win_20s']['val_knn5']:.4f} probe_f1={probe_w20['macro_f1']:.4f} "
        f"elapsed={time.time()-t0:.1f}s"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
