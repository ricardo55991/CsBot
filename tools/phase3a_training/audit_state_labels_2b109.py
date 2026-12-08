"""
MARCO 2B.10.9 - Passo 2: Auditoria semantica dos labels de state (train e validation apenas).

Materializa:
  state_balance_v1/state_label_semantic_audit.json
  state_balance_v1/state_label_audit_samples.jsonl

Nunca acessa o split test. Nunca altera labels.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any, Dict, List, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

import numpy as np
import pyarrow.parquet as pq

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402
import v3_state_balance_common_2b109 as S  # noqa: E402
from v3_data_2b108 import SplitData  # noqa: E402

AUDIT_SEED = 210902


def _read_split_parquet_meta(split: str) -> Dict[str, List[Any]]:
    """Le colunas de metadados do parquet apenas para train ou validation (nunca test)."""
    if split not in ("train", "validation"):
        raise SystemExit(f"ABORT: StateAuditUsesTrainAndValidationOnly violado com split={split!r}")
    cols = [
        "split",
        "demo_id",
        "round_index",
        "slot",
        "label_frame",
        "plan_stage",
        "current_sector",
        "next_sector",
        "CurrentSpotId",
        "CurrentSpotDistance",
        "CurrentSpotMapped",
        "NextTacticalSpotId",
        "NextTacticalSpotDwellFrames",
        "NextTacticalSpotDwellSeconds",
        "provenance",
        "semantic_type",
        "objective_event_present",
    ]
    shards = sorted(C.DATASET_DIR.glob("shard_*.parquet"))
    acc: Dict[str, List[Any]] = {c: [] for c in cols if c != "split"}
    for shard in shards:
        tbl = pq.read_table(shard, columns=cols)
        sp = tbl.column("split").to_pylist()
        keep = [i for i, v in enumerate(sp) if v == split]
        if not keep:
            continue
        for c in acc:
            vals = tbl.column(c).to_pylist()
            acc[c].extend(vals[i] for i in keep)
    return acc


def _compute_kinematics(data: SplitData, idx: np.ndarray) -> Dict[str, np.ndarray]:
    """Calcula velocidade media/final, deslocamento XY/total, alive e tempo proximo do mesmo spot."""
    hist, _, tmask = data.windows(idx)  # [B, 32, 18], [B, 32]
    # Escala canonica de contract_spec.py: pos*(4096,4096,1024), vel*250, health*100
    px = hist[:, :, 0] * 4096.0
    py = hist[:, :, 1] * 4096.0
    pz = hist[:, :, 2] * 1024.0
    vx = hist[:, :, 3] * 250.0
    vy = hist[:, :, 4] * 250.0
    vz = hist[:, :, 5] * 250.0
    health = hist[:, :, 9] * 100.0

    valid = tmask > 0.5
    speed_xy = np.hypot(vx, vy)
    valid_cnt = np.maximum(valid.sum(axis=1), 1)
    mean_speed = (speed_xy * valid).sum(axis=1) / valid_cnt
    final_speed = speed_xy[:, -1]

    # Primeiro frame valido de cada janela
    first_pos = np.argmax(valid, axis=1)
    rows = np.arange(idx.shape[0])
    dx = px[:, -1] - px[rows, first_pos]
    dy = py[:, -1] - py[rows, first_pos]
    dz = pz[:, -1] - pz[rows, first_pos]
    disp_xy = np.hypot(dx, dy)
    disp_total = np.sqrt(dx * dx + dy * dy + dz * dz)
    alive = health[:, -1] > 0.0

    # Tempo (frames) dentro de 180u da posicao final (proxy de permanencia/dwell local)
    dist_to_end = np.hypot(px - px[:, -1:], py - py[:, -1:])
    frames_near_end = ((dist_to_end <= 180.0) & valid).sum(axis=1)

    return {
        "mean_speed": mean_speed,
        "final_speed": final_speed,
        "disp_xy": disp_xy,
        "disp_total": disp_total,
        "alive": alive,
        "frames_near_end": frames_near_end,
    }


def _classify_transit(
    mean_speed: float,
    final_speed: float,
    disp_xy: float,
    sector_changed: bool,
    plan_stage: str,
    cur_spot_mapped: bool,
    cur_spot_dist: float,
    alive: bool,
) -> str:
    if not alive:
        return "LABEL_REVIEW_INCONCLUSIVE"
    # Evidencia forte de TRANSIT real: movimento claro ou transicao de setor
    if mean_speed >= 80.0 or disp_xy >= 120.0 or sector_changed:
        return "TRANSIT_KINEMATICALLY_SUPPORTED"
    # Evidencia forte e contraditoria: jogador parado/quase parado, sem mudanca de setor, perto de spot
    very_still = (mean_speed < 35.0) and (final_speed < 25.0) and (disp_xy < 45.0) and (not sector_changed)
    if very_still and cur_spot_mapped and cur_spot_dist <= 180.0:
        if plan_stage == "Staging":
            return "POSSIBLE_STAGING_MISLABELED_AS_TRANSIT"
        if plan_stage in ("Contact", "Retake"):
            return "POSSIBLE_CLEARANCE_MISLABELED_AS_TRANSIT"
        return "POSSIBLE_HOLD_MISLABELED_AS_TRANSIT"
    return "LABEL_REVIEW_INCONCLUSIVE"


def main() -> int:
    rng = np.random.default_rng(AUDIT_SEED)
    S.SB_DIR.mkdir(parents=True, exist_ok=True)

    splits_data = {sp: SplitData(sp) for sp in ("train", "validation")}
    splits_meta = {sp: _read_split_parquet_meta(sp) for sp in ("train", "validation")}

    for sp in ("train", "validation"):
        if len(splits_meta[sp]["demo_id"]) != splits_data[sp].n:
            raise SystemExit(f"ABORT: desalinhamento entre parquet e labels_{sp}.npz")

    # Pool combinado train+validation (apenas splits permitidos)
    pool: List[Tuple[str, int]] = []
    # Pre-computar cinematica de TRANSIT em validation e uma amostra grande de train para selecao estratificada
    samples: List[Dict[str, Any]] = []
    selected_keys = set()

    def add_sample(sp: str, local_idx: int, stratum: str, kin: Dict[str, np.ndarray], pos_in_kin: int) -> None:
        key = (sp, int(local_idx))
        selected_keys.add(key)
        d = splits_data[sp]
        m = splits_meta[sp]
        st_idx = int(d.L["state"][local_idx])
        st_name = C.STATE_NAMES[st_idx]
        tr_occ = int(d.L["transition_occurs"][local_idx])
        cur_sec = m["current_sector"][local_idx]
        nxt_sec = m["next_sector"][local_idx]
        sec_chg = bool(tr_occ == 1 or (nxt_sec is not None and cur_sec != nxt_sec))
        ms = float(kin["mean_speed"][pos_in_kin])
        fs = float(kin["final_speed"][pos_in_kin])
        dxy = float(kin["disp_xy"][pos_in_kin])
        dtot = float(kin["disp_total"][pos_in_kin])
        al = bool(kin["alive"][pos_in_kin])
        fne = int(kin["frames_near_end"][pos_in_kin])
        cs_map = bool(m["CurrentSpotMapped"][local_idx])
        cs_dist_raw = m["CurrentSpotDistance"][local_idx]
        cs_dist = float(cs_dist_raw) if cs_dist_raw is not None else 9999.0
        stage = str(m["plan_stage"][local_idx] or "")
        prov = str(m["provenance"][local_idx] or "")
        sem = str(m["semantic_type"][local_idx] or "")
        obj_ev = bool(m["objective_event_present"][local_idx])
        ret_ev = bool(st_name == "RETAKE" or stage == "Retake")

        if st_name == "TRANSIT":
            diag = _classify_transit(ms, fs, dxy, sec_chg, stage, cs_map, cs_dist, al)
        else:
            diag = f"NON_TRANSIT_{st_name}"

        samples.append(
            {
                "stratum": stratum,
                "demo_id": m["demo_id"][local_idx],
                "split": sp,
                "round_index": int(m["round_index"][local_idx]),
                "slot": int(m["slot"][local_idx]),
                "label_frame": int(m["label_frame"][local_idx]),
                "state_label": st_name,
                "mean_speed": round(ms, 3),
                "final_speed": round(fs, 3),
                "displacement_xy": round(dxy, 3),
                "displacement_total": round(dtot, 3),
                "sector_changed": sec_chg,
                "current_sector": cur_sec,
                "next_sector": nxt_sec,
                "CurrentSpotId": m["CurrentSpotId"][local_idx],
                "NextTacticalSpotId": m["NextTacticalSpotId"][local_idx],
                "frames_near_same_spot": fne,
                "dwell_frames": int(m["NextTacticalSpotDwellFrames"][local_idx] or 0),
                "dwell_seconds": float(m["NextTacticalSpotDwellSeconds"][local_idx] or 0.0),
                "alive": al,
                "objective_evidence": obj_ev,
                "retake_evidence": ret_ev,
                "plan_stage": stage,
                "provenance": prov,
                "inferred_versus_real": "REAL" if "INFERRED" not in sem.upper() else "INFERRED",
                "semantic_type": sem,
                "diagnostic_rule": diag,
            }
        )

    # 1. TRANSIT: sorteia 4000 candidatos de train+validation para montar os 4 estratos (200+100+100+100)
    transit_pool: List[Tuple[str, int]] = []
    for sp in ("train", "validation"):
        tr_idx = np.where(splits_data[sp].L["state"] == C.STATE_MAP["TRANSIT"])[0]
        # Amostra 2500 por split de forma deterministica
        pick = rng.choice(tr_idx, size=min(2500, tr_idx.size), replace=False)
        for i in pick:
            transit_pool.append((sp, int(i)))

    # Calcula cinematica do pool de TRANSIT por split
    pool_by_sp: Dict[str, np.ndarray] = {
        sp: np.array([i for s, i in transit_pool if s == sp], dtype=np.int64) for sp in ("train", "validation")
    }
    kin_pool = {sp: _compute_kinematics(splits_data[sp], arr) for sp, arr in pool_by_sp.items()}

    # Constroi lista plana indexada para os 4 estratos de TRANSIT
    flat: List[Tuple[str, int, int, float, float, int]] = []
    for sp, arr in pool_by_sp.items():
        kp = kin_pool[sp]
        for pos, lidx in enumerate(arr):
            flat.append(
                (
                    sp,
                    int(lidx),
                    pos,
                    float(kp["mean_speed"][pos]),
                    float(kp["disp_xy"][pos]),
                    int(kp["frames_near_end"][pos]),
                )
            )
    perm = rng.permutation(len(flat))
    # 200 aleatorios
    for p in perm[:200]:
        sp, lidx, pos, *_ = flat[int(p)]
        add_sample(sp, lidx, "transit_random_200", kin_pool[sp], pos)

    # 100 baixa velocidade (< 40 u/s)
    low_spd = [x for x in flat if x[3] < 40.0 and (x[0], x[1]) not in selected_keys]
    for x in low_spd[:100]:
        add_sample(x[0], x[1], "transit_low_speed_100", kin_pool[x[0]], x[2])

    # 100 baixo deslocamento (< 50 u)
    low_disp = [x for x in flat if x[4] < 50.0 and (x[0], x[1]) not in selected_keys]
    for x in low_disp[:100]:
        add_sample(x[0], x[1], "transit_low_displacement_100", kin_pool[x[0]], x[2])

    # 100 dwell alto perto do mesmo spot (>= 24 frames na janela perto da pos final)
    high_dwell = [x for x in flat if x[5] >= 24 and (x[0], x[1]) not in selected_keys]
    for x in high_dwell[:100]:
        add_sample(x[0], x[1], "transit_high_dwell_100", kin_pool[x[0]], x[2])

    # 2. HOLD (100), CLEARANCE (100), STAGING (100), todos OBJECTIVE, todos RETAKE
    quotas = {"HOLD": 100, "CLEARANCE": 100, "STAGING": 100, "OBJECTIVE": None, "RETAKE": None}
    for cname, q in quotas.items():
        cid = C.STATE_MAP[cname]
        cand_list: List[Tuple[str, int]] = []
        for sp in ("train", "validation"):
            arr = np.where(splits_data[sp].L["state"] == cid)[0]
            for i in arr:
                cand_list.append((sp, int(i)))
        if q is not None and len(cand_list) > q:
            chosen = rng.choice(len(cand_list), size=q, replace=False)
            cand_list = [cand_list[int(c)] for c in chosen]
        by_sp = {
            sp: np.array([i for s, i in cand_list if s == sp], dtype=np.int64) for sp in ("train", "validation")
        }
        for sp, arr in by_sp.items():
            if arr.size == 0:
                continue
            kp = _compute_kinematics(splits_data[sp], arr)
            for pos, lidx in enumerate(arr):
                add_sample(sp, int(lidx), f"class_{cname}", kp, pos)

    # Salva JSONL
    jsonl_path = S.SB_DIR / "state_label_audit_samples.jsonl"
    with open(jsonl_path, "w", encoding="utf-8", newline="\n") as f:
        for row in samples:
            f.write(json.dumps(row, ensure_ascii=False) + "\n")
    jsonl_sha = C.sha256_file(jsonl_path)

    # Agregacoes
    contradict_rules = {
        "POSSIBLE_HOLD_MISLABELED_AS_TRANSIT",
        "POSSIBLE_STAGING_MISLABELED_AS_TRANSIT",
        "POSSIBLE_CLEARANCE_MISLABELED_AS_TRANSIT",
    }

    def summarize_transit(stratum_filter: str | None) -> Dict[str, Any]:
        sub = [r for r in samples if r["state_label"] == "TRANSIT" and (stratum_filter is None or r["stratum"] == stratum_filter)]
        counts: Dict[str, int] = {}
        for r in sub:
            counts[r["diagnostic_rule"]] = counts.get(r["diagnostic_rule"], 0) + 1
        contr = sum(counts.get(k, 0) for k in contradict_rules)
        return {
            "total": len(sub),
            "strong_contradiction_count": contr,
            "strong_contradiction_fraction": C.frac(contr, len(sub)),
            "rule_counts": counts,
        }

    rand200 = summarize_transit("transit_random_200")
    all_transit = summarize_transit(None)
    by_stratum = {
        st_name: summarize_transit(st_name)
        for st_name in (
            "transit_random_200",
            "transit_low_speed_100",
            "transit_low_displacement_100",
            "transit_high_dwell_100",
        )
    }

    # Regra material: > 10% da amostra representativa TRANSIT (transit_random_200) com evidencia forte e contraditoria
    rand_rate = rand200["strong_contradiction_fraction"]["fraction"] or 0.0
    material_contamination = rand_rate > 0.10

    non_transit_counts = {}
    for cname in ("HOLD", "CLEARANCE", "STAGING", "OBJECTIVE", "RETAKE"):
        sub = [r for r in samples if r["state_label"] == cname]
        non_transit_counts[cname] = {
            "sampled": len(sub),
            "by_split": {
                sp: sum(1 for r in sub if r["split"] == sp) for sp in ("train", "validation")
            },
            "mean_speed_avg": round(float(np.mean([r["mean_speed"] for r in sub])), 2) if sub else None,
            "disp_xy_avg": round(float(np.mean([r["displacement_xy"] for r in sub])), 2) if sub else None,
        }

    verdict = (
        "POSITIONING_STATE_TARGET_SEMANTICS_REVIEW_REQUIRED"
        if material_contamination
        else "STATE_LABEL_SEMANTICS_CLEAN_FOR_REBALANCING"
    )

    audit = {
        "artifact": "state_label_semantic_audit",
        "marco": S.MARCO_2B109,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "splits_used": ["train", "validation"],
        "test_used": False,
        "test_access_count": 0,
        "audit_seed": AUDIT_SEED,
        "samples_file": {"path": C.rel(jsonl_path), "sha256": jsonl_sha, "total_rows": len(samples)},
        "save_class": {"support_train": 0, "support_validation": 0, "status": "N/A"},
        "transit_random_200": rand200,
        "transit_all_sampled": all_transit,
        "transit_by_stratum": by_stratum,
        "non_transit_summary": non_transit_counts,
        "material_contamination_threshold": 0.10,
        "material_contamination_detected": material_contamination,
        "verdict": verdict,
    }
    audit_sha = C.json_dump(S.SB_DIR / "state_label_semantic_audit.json", audit)

    st = S.sb_state()
    st.complete("state_label_semantic_audit", {"state_label_semantic_audit.json": audit_sha})
    if material_contamination:
        st.fail_gate(verdict, rand200)
        st.set(status="STOPPED_RED", verdict=verdict, stop_reason=verdict, next_step_authorized=False)
        st.save()
    S.sb_ledger().append(
        phase="AUDIT",
        step="state_label_semantic_audit",
        gates={"material_contamination_le_10pct": not material_contamination},
        decision="ABORT" if material_contamination else "PROCEED",
        outputs={"state_label_semantic_audit": audit_sha, "samples": jsonl_sha},
        next_action="PARAR" if material_contamination else "build_smoke_dataset",
    )
    print(
        f"[audit] verdict={verdict} random200_contradict={rand200['strong_contradiction_fraction']['expression']} "
        f"({100*rand_rate:.2f}%) all_transit={all_transit['strong_contradiction_fraction']['expression']}"
    )
    return 1 if material_contamination else 0


if __name__ == "__main__":
    raise SystemExit(main())
