"""MARCO 2B.10.4 §7 - auditoria da distribuicao de labels do indice temporal de TREINO.

Nao retreina, nao altera dataset, nao le o split de teste para nenhuma agregacao
(as linhas de validacao/teste sao apenas CONTADAS para provar exclusao).

Gera: training_label_distribution_audit.json

Uso:
  python tools/phase3a_training/audit_2b104_dataset.py \
      --out-dir training_runs/.../joint_decoder_analysis_v1 \
      [--runtime-stream <positioning_canary_calibration.jsonl>] \
      [--joint-stream <joint_decoder_input_v1.jsonl>]
"""

import argparse
import hashlib
import json
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]
DATASET = BASE_DIR / "datasets" / "mirage_v2" / "positioning_v2_full_temporal"
TRAIN_RUN = BASE_DIR / "training_runs" / "positioning_v2_real_temporal"

COLS = [
    "split", "team", "role", "plan_stage", "current_sector", "PositioningState",
    "CandidateSpotId", "SpotLossMask", "label_frame", "round_index", "demo_id",
    "sequence_id", "NextSector",
]

TARGET_SPOTS = ["mid_catwalk_short", "mid_underground_sub"]
FREEZE_PROXY_TICKS = 384  # 6 s * 64 tick/s, apenas como proxy rotulado INFERRED


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def pct(n: int, d: int):
    if d <= 0:
        return "N/A"
    return round(100.0 * n / d, 4)


def ranked(counter: Counter, denom: int, top: int = None):
    items = sorted(counter.items(), key=lambda kv: (-kv[1], kv[0]))
    if top:
        items = items[:top]
    return [{"label": k, "support": v, "percentage": pct(v, denom)} for k, v in items]


def load_shards():
    import pyarrow.parquet as pq

    frames = []
    shard_meta = []
    for p in sorted(DATASET.glob("shard_*.parquet")):
        t = pq.read_table(p, columns=COLS)
        shard_meta.append({
            "shard": p.name,
            "rows": t.num_rows,
            "sha256": sha256_file(p),
        })
        frames.append(t.to_pandas())
    import pandas as pd
    df = pd.concat(frames, ignore_index=True)
    return df, shard_meta


def cross_reference_runtime(stream: Path):
    """Distribuicao de spots previstos em runtime (decoder independente) por team."""
    per_team = defaultdict(Counter)
    per_pair = Counter()
    total = 0
    with stream.open(encoding="utf-8") as f:
        for line in f:
            if not line.strip():
                continue
            d = json.loads(line)
            spot = d.get("neural_spot") or ""
            sector = d.get("neural_sector") or ""
            team = d.get("team") or "CT"
            if not spot or spot in ("FALLBACK", "UNKNOWN"):
                continue
            per_team[team][spot] += 1
            per_pair[(sector, spot)] += 1
            total += 1
    return {
        "stream": str(stream),
        "stream_sha256": sha256_file(stream),
        "samples": total,
        "per_team": {t: {"distinct_spots": len(c), "top": ranked(c, sum(c.values()), 10)}
                     for t, c in per_team.items()},
        "top_pairs": [{"sector": k[0], "spot": k[1], "support": v, "percentage": pct(v, total)}
                      for k, v in per_pair.most_common(10)],
    }


def cross_reference_joint(stream: Path):
    """Metricas do decoder conjunto a partir do stream de diagnostico (se existir)."""
    if not stream or not stream.exists():
        return None
    total = 0
    joint_ok = 0
    eligible_counts = Counter()
    mismatch = 0
    spot_counter = Counter()
    sector_counter = Counter()
    with stream.open(encoding="utf-8") as f:
        for line in f:
            if not line.strip():
                continue
            d = json.loads(line)
            total += 1
            eligible_counts[d.get("joint_eligible_candidate_count", -1)] += 1
            if d.get("joint_success"):
                joint_ok += 1
                spot_counter[d.get("joint_selected_spot_id", "")] += 1
                sector_counter[d.get("joint_selected_sector", "")] += 1
                if d.get("joint_selected_sector") != d.get("neural_sector"):
                    mismatch += 1
    return {
        "stream": str(stream),
        "stream_sha256": sha256_file(stream),
        "samples": total,
        "joint_success": joint_ok,
        "joint_mismatch_vs_independent_sector": mismatch,
        "eligible_candidate_count_histogram": dict(sorted(eligible_counts.items())),
        "joint_spot_top": ranked(spot_counter, max(1, joint_ok), 10),
        "joint_sector_top": ranked(sector_counter, max(1, joint_ok), 10),
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--runtime-stream", default="")
    ap.add_argument("--joint-stream", default="")
    ns = ap.parse_args()

    out = Path(ns.out_dir)
    if not out.is_absolute():
        out = (BASE_DIR / out).resolve()
    out.mkdir(parents=True, exist_ok=True)

    df, shard_meta = load_shards()

    split_counts = df["split"].value_counts().to_dict()
    rows_train = int(split_counts.get("train", 0))
    rows_val = int(split_counts.get("validation", 0))
    rows_test = int(split_counts.get("test", 0))

    train = df[df["split"] == "train"]
    del df

    ct = train[train["team"] == "CT"]
    tr = train[train["team"] == "TR"]
    sup = train[train["SpotLossMask"] == True]  # noqa: E712
    sup_ct = ct[ct["SpotLossMask"] == True]  # noqa: E712
    sup_tr = tr[tr["SpotLossMask"] == True]  # noqa: E712

    def dist(series, denom):
        return ranked(Counter(series.tolist()), denom)

    def conditional(frame, group_col, denom_frame=None):
        d = denom_frame if denom_frame is not None else frame
        res = {}
        for g, sub in frame.groupby(group_col, observed=True):
            c = Counter(sub["CandidateSpotId"].tolist())
            res[str(g)] = {
                "rows": int(len(sub)),
                "distinct_spots": len(c),
                "top": ranked(c, len(sub), 8),
            }
        return res

    # --- spots supervisionados (populacao efetiva do spot head)
    sup_ct_counter = Counter(sup_ct["CandidateSpotId"].tolist())
    sup_tr_counter = Counter(sup_tr["CandidateSpotId"].tolist())
    n_sup_ct = len(sup_ct)
    n_sup_tr = len(sup_tr)

    target_stats = {}
    for t in TARGET_SPOTS:
        c_ct = sup_ct_counter.get(t, 0)
        c_tr = sup_tr_counter.get(t, 0)
        rank_ct = None
        for i, (k, _) in enumerate(sorted(sup_ct_counter.items(), key=lambda kv: -kv[1]), start=1):
            if k == t:
                rank_ct = i
                break
        target_stats[t] = {
            "supervised_ct_support": c_ct,
            "supervised_ct_percentage": pct(c_ct, n_sup_ct),
            "supervised_ct_rank": rank_ct,
            "supervised_tr_support": c_tr,
            "supervised_tr_percentage": pct(c_tr, n_sup_tr),
            "all_ct_rows_support": int((ct["CandidateSpotId"] == t).sum()),
            "all_ct_rows_percentage": pct(int((ct["CandidateSpotId"] == t).sum()), len(ct)),
        }

    # --- inconsistencia semantica: spots tr_ rotulados para linhas CT
    tr_prefixed_for_ct = int(sup_ct["CandidateSpotId"].str.startswith("tr_").sum())
    unmapped_ct = int((sup_ct["CandidateSpotId"] == "UNMAPPED_POSITION").sum())
    unmapped_all_ct = int((ct["CandidateSpotId"] == "UNMAPPED_POSITION").sum())

    # --- freeze proxy (rotulado INFERRED)
    freeze_rows = 0
    round_groups = train.groupby(["demo_id", "round_index"], observed=True)
    round_min = round_groups["label_frame"].transform("min")
    delta = train["label_frame"] - round_min
    freeze_rows = int((delta <= FREEZE_PROXY_TICKS).sum())
    sup_freeze = train[(delta <= FREEZE_PROXY_TICKS) & (train["SpotLossMask"] == True)]  # noqa: E712
    sup_ct_freeze_counter = Counter(sup_freeze[sup_freeze["team"] == "CT"]["CandidateSpotId"].tolist())
    n_sup_ct_freeze = sum(sup_ct_freeze_counter.values())

    # --- runtime cross-reference
    runtime = None
    if ns.runtime_stream:
        p = Path(ns.runtime_stream)
        if not p.is_absolute():
            p = (BASE_DIR / p).resolve()
        if p.exists():
            runtime = cross_reference_runtime(p)

    joint = None
    if ns.joint_stream:
        p = Path(ns.joint_stream)
        if not p.is_absolute():
            p = (BASE_DIR / p).resolve()
        joint = cross_reference_joint(p)

    # --- pesos de treino
    cw_path = TRAIN_RUN / "full_training" / "class_weights.json"
    cfg_path = TRAIN_RUN / "full_training" / "frozen_training_config.json"
    class_weights = json.loads(cw_path.read_text(encoding="utf-8")) if cw_path.exists() else {}
    frozen_cfg = json.loads(cfg_path.read_text(encoding="utf-8")) if cfg_path.exists() else {}
    spot_weight_present = any(k for k in class_weights if "spot" in k.lower())

    # --- sobre-representacao runtime vs prior de treino
    over_rep = {}
    if runtime:
        rt_ct = runtime["per_team"].get("CT")
        if rt_ct:
            denom_rt = sum(x["support"] for x in rt_ct["top"]) if rt_ct["top"] else 0
            for t in TARGET_SPOTS:
                rt_support = next((x["support"] for x in rt_ct["top"] if x["label"] == t), 0)
                train_pct = target_stats[t]["supervised_ct_percentage"]
                rt_pct = pct(rt_support, denom_rt) if denom_rt else "N/A"
                ratio = None
                if isinstance(train_pct, float) and train_pct > 0 and isinstance(rt_pct, float):
                    ratio = round(rt_pct / train_pct, 2)
                over_rep[t] = {
                    "runtime_support": rt_support,
                    "runtime_percentage_of_top": rt_pct,
                    "train_supervised_ct_percentage": train_pct,
                    "over_representation_ratio": ratio,
                }

    # --- classificacao explicita
    classification = []
    evidence = {}

    dominant_train_share = None
    if sup_ct_counter:
        dominant_train_share = round(100.0 * sup_ct_counter.most_common(1)[0][1] / max(1, n_sup_ct), 4)
    evidence["dominant_supervised_ct_spot_share_pct"] = dominant_train_share

    train_target_share = sum(
        (target_stats[t]["supervised_ct_percentage"]
         if isinstance(target_stats[t]["supervised_ct_percentage"], float) else 0.0)
        for t in TARGET_SPOTS
    )
    evidence["train_share_of_runtime_dominant_spots_pct"] = round(train_target_share, 4)

    runtime_target_share = 0.0
    if over_rep:
        runtime_target_share = round(sum(
            (over_rep[t]["runtime_percentage_of_top"] if isinstance(over_rep[t]["runtime_percentage_of_top"], float) else 0.0)
            for t in TARGET_SPOTS), 4)
    evidence["runtime_share_of_same_spots_pct"] = runtime_target_share

    if isinstance(evidence["train_share_of_runtime_dominant_spots_pct"], float) and \
            evidence["train_share_of_runtime_dominant_spots_pct"] < 5.0 and runtime_target_share > 50.0:
        classification.append({
            "code": "DATASET_SPOT_IMBALANCE",
            "verdict": "REFUTED",
            "reason": "Os spots dominantes em runtime ocupam <5% dos labels supervisionados CT; o prior de treino NAO explica a concentracao observada.",
        })

    if not spot_weight_present:
        classification.append({
            "code": "LOSS_WEIGHT_IMBALANCE",
            "verdict": "CONFIRMED_NO_SPOT_CLASS_WEIGHTING",
            "reason": "class_weights.json nao contem pesos por classe de spot; sampler e STANDARD_DETERMINISTIC_SHUFFLE_PER_SEED (sem balanceamento por spot).",
        })

    if tr_prefixed_for_ct > 0:
        classification.append({
            "code": "DATASET_SEMANTIC_INCONSISTENCY",
            "verdict": "CONFIRMED",
            "reason": f"{tr_prefixed_for_ct} linhas CT supervisionadas receberam label de spot tr_* (inelegivel para CT pelo contrato V2).",
        })

    if joint and joint["samples"] > 0:
        hist = joint["eligible_candidate_count_histogram"]
        max_eligible = max((int(k) for k in hist.keys()), default=0)
        evidence["joint_max_eligible_candidates"] = max_eligible
        if max_eligible <= 3:
            classification.append({
                "code": "MASK_COLLAPSE",
                "verdict": "CONFIRMED",
                "reason": f"conjunto elegivel maximo por amostra = {max_eligible} spots.",
            })
        else:
            classification.append({
                "code": "MASK_COLLAPSE",
                "verdict": "REFUTED",
                "reason": f"conjunto elegivel maximo por amostra = {max_eligible} spots (>3); a mascara nao colapsa o espaco de decodificacao.",
            })

    if not classification:
        classification.append({
            "code": "NO_PROVEN_TRAINING_DEFECT",
            "verdict": "INCONCLUSIVE",
            "reason": "Nenhuma causa isolada comprovada com os dados disponiveis.",
        })

    audit = {
        "artifact": "training_label_distribution_audit.json",
        "marco": "2B.10.4",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "dataset": str(DATASET.relative_to(BASE_DIR)),
        "dataset_manifest": str((DATASET / "dataset_manifest.json").relative_to(BASE_DIR)),
        "dataset_manifest_sha256": sha256_file(DATASET / "dataset_manifest.json"),
        "shards": shard_meta,
        "split_used": "train",
        "rows_total": rows_train + rows_val + rows_test,
        "rows_train": rows_train,
        "rows_validation_not_used": rows_val,
        "rows_test_not_used": rows_test,
        "test_rows_used": 0,
        "split_policy": "Somente o split train participa de qualquer agregacao. validation/test foram apenas contados para provar exclusao (regra 02-no-test-contamination).",
        "spot_loss_mask": {
            "train_rows_supervised": int(len(sup)),
            "train_rows_unsupervised": int(len(train) - len(sup)),
            "supervised_percentage": pct(int(len(sup)), len(train)),
            "ct_supervised_rows": n_sup_ct,
            "tr_supervised_rows": n_sup_tr,
        },
        "by_state": {
            "all_train": dist(train["PositioningState"], len(train)),
        },
        "by_sector": {
            "all_train": dist(train["current_sector"], len(train)),
            "supervised_ct": dist(sup_ct["current_sector"], n_sup_ct),
            "supervised_tr": dist(sup_tr["current_sector"], n_sup_tr),
        },
        "by_role": {
            "all_train": dist(train["role"], len(train)),
            "ct_all": dist(ct["role"], len(ct)),
            "ct_supervised": dist(sup_ct["role"], n_sup_ct),
            "tr_supervised": dist(sup_tr["role"], n_sup_tr),
        },
        "by_team": dist(train["team"], len(train)),
        "by_plan_stage": {
            "all_train": dist(train["plan_stage"], len(train)),
            "ct_supervised": dist(sup_ct["plan_stage"], n_sup_ct),
        },
        "by_plan_site": {
            "available": False,
            "reason": "O indice temporal nao possui coluna de bombsite/plan site; tactic_id e constante DEFAULT_TACTIC. Reportado como N/A.",
            "value": "N/A",
        },
        "by_spot": {
            "all_ct": ranked(Counter(ct["CandidateSpotId"].tolist()), len(ct), 25),
            "supervised_ct": ranked(sup_ct_counter, n_sup_ct, 25),
            "supervised_ct_distinct": len(sup_ct_counter),
            "supervised_tr": ranked(sup_tr_counter, n_sup_tr, 25),
            "supervised_tr_distinct": len(sup_tr_counter),
            "zero_support_ct": [
                s for s in sorted(set(sup_tr_counter) | set(sup_ct_counter))
                if sup_ct_counter.get(s, 0) == 0
            ],
        },
        "target_spots": target_stats,
        "conditional": {
            "supervised_ct_spot_by_role": conditional(sup_ct, "role", ct),
            "supervised_ct_spot_by_sector": conditional(sup_ct, "current_sector"),
            "supervised_ct_spot_by_stage": conditional(sup_ct, "plan_stage"),
            "supervised_ct_spot_by_state": conditional(sup_ct, "PositioningState"),
        },
        "freeze_time_conditional": {
            "label": "INFERRED",
            "proxy_definition": f"label_frame - min(label_frame) por (demo_id, round_index) <= {FREEZE_PROXY_TICKS} ticks (6 s a 64 tick/s)",
            "rows_in_proxy": freeze_rows,
            "rows_in_proxy_percentage": pct(freeze_rows, len(train)),
            "supervised_ct_spot_in_proxy": ranked(sup_ct_freeze_counter, max(1, n_sup_ct_freeze), 15),
            "reason_for_label": "O indice temporal nao possui coluna de freezetime; este proxy e INFERRED e nao deve ser lido como telemetria REAL.",
        },
        "semantic_inconsistency": {
            "ct_rows_labeled_with_tr_spot": tr_prefixed_for_ct,
            "ct_rows_labeled_with_tr_spot_percentage_of_supervised": pct(tr_prefixed_for_ct, n_sup_ct),
            "unmapped_position_ct_supervised": unmapped_ct,
            "unmapped_position_ct_all": unmapped_all_ct,
            "unmapped_position_ct_all_percentage": pct(unmapped_all_ct, len(ct)),
        },
        "training_weighting": {
            "class_weights_source": str(cw_path.relative_to(BASE_DIR)) if cw_path.exists() else "MISSING",
            "class_weights_sha256": sha256_file(cw_path) if cw_path.exists() else None,
            "per_spot_class_weight_present": spot_weight_present,
            "sampler": class_weights.get("sampler_configuration"),
            "multitask_loss_weights": frozen_cfg.get("multitask_loss_weights"),
            "state_final_weights": class_weights.get("positioning_state", {}).get("final_weights"),
        },
        "runtime_cross_reference": runtime,
        "joint_decoder_cross_reference": joint,
        "runtime_over_representation": over_rep,
        "evidence": evidence,
        "classification": classification,
        "limitations": [
            "Distribuicao condicional de freezetime e INFERRED por proxy de tick; nao e telemetria REAL.",
            "plan site indisponivel no indice temporal (tactic_id constante); reportado como N/A.",
            "Nenhum retreinamento foi executado neste marco.",
        ],
    }

    path = out / "training_label_distribution_audit.json"
    path.write_text(json.dumps(audit, indent=2) + "\n", encoding="utf-8")

    print(f"DATASET_AUDIT out={path}")
    print(f"  train_rows={rows_train} val_not_used={rows_val} test_not_used={rows_test}")
    print(f"  supervised_ct={n_sup_ct} distinct={len(sup_ct_counter)}")
    for t in TARGET_SPOTS:
        st = target_stats[t]
        print(f"  {t}: sup_ct={st['supervised_ct_support']} ({st['supervised_ct_percentage']}%) rank={st['supervised_ct_rank']}")
    print(f"  runtime_shares={over_rep}")
    print(f"  classification={[(c['code'], c['verdict']) for c in classification]}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
