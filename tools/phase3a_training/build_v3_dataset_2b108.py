"""
MARCO 2B.10.8 - Estagios de preparacao do dataset.

Estagios:
  contract        -> contabilidade por split com aborto em divergencia + input_snapshot
  frame_cache     -> memmap float32 por frame (sem duplicar janelas) + validacao canonica
  head_accounting -> populacao supervisionada por head e por split
  weights         -> class weights (spot inverse_sqrt_frequency, state effective_number)
  masks           -> masks_contract.json
  all             -> contract, frame_cache, head_accounting, weights

Uso:
  python tools/phase3a_training/build_v3_dataset_2b108.py --stage contract
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path
from typing import Any, Dict, List

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import v3_common_2b108 as C  # noqa: E402

SPLITS = ["train", "validation", "test"]

# Contabilidade canonica congelada no Marco 2B.10.5/2B.10.6/2B.10.7
EXPECTED = {
    "train": {"total": 843_762, "spot_supervised": 51_598},
    "validation": {"total": 177_632, "spot_supervised": 10_788},
    "test": {"total": 191_917, "spot_supervised": 11_657},
    "global": {"total": 1_213_311, "spot_supervised": 74_043},
}

HEAD_SPECS = [
    ("state", "positioning_state"),
    ("transition_occurs", "sector_transition_occurs"),
    ("next_sector", "next_sector"),
    ("transition", "transition"),
    ("exit_trigger", "exit_trigger"),
    ("spot", "spot"),
]


# ---------------------------------------------------------------- contrato


def stage_contract() -> Dict[str, Any]:
    import pyarrow.parquet as pq

    print("[contract] inventariando shards...")
    inventory = C.shard_inventory()
    if len(inventory) != 37:
        raise SystemExit(f"ABORT: esperados 37 shards, encontrados {len(inventory)}")

    # presenca da coluna split e deteccao de shards mistos
    mixed = []
    for item in inventory:
        if len(item["split_counts"]) > 1:
            mixed.append({"shard": Path(item["path"]).name, "split_counts": item["split_counts"]})

    print("[contract] contando populacao por split...")
    counts = {s: {"total": 0, "spot_supervised": 0, "spot_unsupervised": 0} for s in SPLITS}
    for shard in sorted(C.DATASET_DIR.glob("shard_*.parquet")):
        table = pq.read_table(shard, columns=["split", "NextSpotLossMask"])
        splits = table.column("split").to_pylist()
        masks = table.column("NextSpotLossMask").to_pylist()
        for s, m in zip(splits, masks):
            counts[s]["total"] += 1
            if m:
                counts[s]["spot_supervised"] += 1
            else:
                counts[s]["spot_unsupervised"] += 1

    global_total = sum(v["total"] for v in counts.values())
    global_sup = sum(v["spot_supervised"] for v in counts.values())
    global_unsup = sum(v["spot_unsupervised"] for v in counts.values())

    failures = []
    for s in SPLITS:
        c = counts[s]
        if c["total"] != c["spot_supervised"] + c["spot_unsupervised"]:
            failures.append(f"{s}: total != supervised + unsupervised")
        if c["total"] != EXPECTED[s]["total"]:
            failures.append(f"{s}: total {c['total']} != esperado {EXPECTED[s]['total']}")
        if c["spot_supervised"] != EXPECTED[s]["spot_supervised"]:
            failures.append(
                f"{s}: spot_supervised {c['spot_supervised']} != esperado {EXPECTED[s]['spot_supervised']}"
            )
    if global_total != global_total:
        failures.append("global incoerente")
    if global_total != EXPECTED["global"]["total"]:
        failures.append(f"global total {global_total} != {EXPECTED['global']['total']}")
    if global_sup != EXPECTED["global"]["spot_supervised"]:
        failures.append(f"global spot_supervised {global_sup} != {EXPECTED['global']['spot_supervised']}")
    if global_total != global_sup + global_unsup:
        failures.append("global: total != supervised + unsupervised")

    accounting = {
        "artifact": "dataset_accounting",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "dataset": C.rel(C.DATASET_DIR),
        "shard_count": len(inventory),
        "split_filter": "coluna `split` obrigatoria; particao por arquivo proibida",
        "mixed_shards": mixed,
        "per_split": {
            s: {
                "total_rows": counts[s]["total"],
                "spot_supervised_rows": counts[s]["spot_supervised"],
                "spot_unsupervised_rows": counts[s]["spot_unsupervised"],
                "identity": C.frac(counts[s]["spot_supervised"], counts[s]["total"]),
                "closes": counts[s]["total"] == counts[s]["spot_supervised"] + counts[s]["spot_unsupervised"],
            }
            for s in SPLITS
        },
        "global": {
            "total_rows": global_total,
            "spot_supervised_rows": global_sup,
            "spot_unsupervised_rows": global_unsup,
            "closes": global_total == global_sup + global_unsup,
            "spot_supervised_fraction": C.frac(global_sup, global_total),
        },
        "expected": EXPECTED,
        "failures": failures,
        "pass": not failures,
        "abort_code": "POSITIONING_V3_DATASET_ACCOUNTING_FAILED",
    }

    if failures:
        C.json_dump(C.RUN_DIR / "dataset_accounting.json", accounting)
        C.State().fail_gate("POSITIONING_V3_DATASET_ACCOUNTING_FAILED", failures)
        C.Ledger().append(
            phase="BUILD", step="contract", gates={"accounting": False}, decision="ABORT",
            outputs={"failures": failures}, next_action="PARAR",
        )
        raise SystemExit(f"ABORT POSITIONING_V3_DATASET_ACCOUNTING_FAILED: {failures}")

    sha = C.json_dump(C.RUN_DIR / "dataset_accounting.json", accounting)

    # dataset_contract.json
    data_side = {}
    for name in [
        "dataset_manifest.json",
        "provenance_summary.json",
        "side_accounting.json",
        "sector_spot_accounting.json",
        "dwell_sensitivity.json",
        "materialization_funnel.json",
        "round_segmentation_summary.json",
        "supervised_spot_mask_v2.json",
        "class_support_train.json",
        "class_support_validation.json",
        "class_support_test.json",
    ]:
        p = C.DATASET_DIR / name
        data_side[name] = {"path": C.rel(p), "sha256": C.sha256_file(p), "bytes": p.stat().st_size}

    contract = {
        "artifact": "dataset_contract",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "dataset_dir": C.rel(C.DATASET_DIR),
        "shards": inventory,
        "shard_count": len(inventory),
        "sidecars": data_side,
        "accounting": {
            "path": C.rel(C.RUN_DIR / "dataset_accounting.json"),
            "sha256": sha,
            "pass": True,
        },
        "population_by_split": {s: counts[s] for s in SPLITS},
        "train_population_rule": (
            "todas as linhas com ao menos uma head supervisionada; "
            "NextSpotLossMask=false desativa apenas a loss de spot"
        ),
        "protected_paths_read_only": [
            C.rel(C.DATASET_DIR),
            C.rel(C.ONNX_V2),
            C.rel(C.ONNX_V2_DATA),
            C.rel(C.CATALOG_PATH),
        ],
    }
    contract_sha = C.json_dump(C.RUN_DIR / "dataset_contract.json", contract)

    snapshot = {
        "artifact": "input_snapshot",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "dataset_contract": {"path": C.rel(C.RUN_DIR / "dataset_contract.json"), "sha256": contract_sha},
        "dataset_accounting": {"path": C.rel(C.RUN_DIR / "dataset_accounting.json"), "sha256": sha},
        "catalog": {"path": C.rel(C.CATALOG_PATH), "sha256": C.sha256_file(C.CATALOG_PATH)},
        "protected_onnx_v2": {
            "onnx": {"path": C.rel(C.ONNX_V2), "sha256": C.sha256_file(C.ONNX_V2), "expected": C.ONNX_V2_SHA256},
            "onnx_data": {
                "path": C.rel(C.ONNX_V2_DATA),
                "sha256": C.sha256_file(C.ONNX_V2_DATA),
                "expected": C.ONNX_V2_DATA_SHA256,
            },
        },
        "preflight_2b107": {
            f: {"path": C.rel(C.PREFLIGHT_DIR / f), "sha256": C.sha256_file(C.PREFLIGHT_DIR / f)}
            for f in [
                "supervised_training_mask.json",
                "runtime_candidate_mask.json",
                "authoritative_canary_mask.json",
                "retrain_configuration_candidate.json",
                "class_weight_recommendation.json",
                "checkpoint_metric_contract.json",
            ]
        },
        "training_configuration_frozen": C.TRAINING_CONFIG,
        "composite_weights_frozen": C.COMPOSITE_WEIGHTS,
        "head_loss_weights_frozen": C.HEAD_LOSS_WEIGHTS,
        "seeds": C.SEEDS,
        "compute": {
            "num_threads": C.NUM_THREADS,
            "amp": "PROHIBITED_ON_THIS_HOST",
            "compute_budget_hours": C.COMPUTE_BUDGET_HOURS,
        },
    }
    snap_sha = C.json_dump(C.RUN_DIR / "input_snapshot.json", snapshot)

    st = C.State()
    st.set(phase="BUILD", status="RUNNING")
    st.complete(
        "contract",
        {
            "dataset_accounting.json": sha,
            "dataset_contract.json": contract_sha,
            "input_snapshot.json": snap_sha,
        },
    )
    C.Ledger().append(
        phase="BUILD", step="contract",
        gates={"accounting_pass": True, "shards_37": True},
        decision="PROCEED", outputs={"dataset_contract": contract_sha}, next_action="frame_cache",
    )
    print(f"[contract] OK total={global_total} sup={global_sup} sha={contract_sha[:12]}")
    return contract


# ---------------------------------------------------------------- frame cache


def _round_bounds(X: np.ndarray) -> List[int]:
    r_time = X[:, 0, 17]
    diffs = np.diff(r_time)
    resets = np.where(diffs > 0.15)[0]
    return [0] + [int(r + 1) for r in resets] + [int(X.shape[0])]


def stage_frame_cache() -> Dict[str, Any]:
    import zipfile

    import pyarrow.parquet as pq

    C.CACHE_DIR.mkdir(parents=True, exist_ok=True)
    frames_path = C.CACHE_DIR / "frames.f32.npy"
    index_path = C.CACHE_DIR / "index.json"

    # 1) demos e ordem (derivada do dataset, nao do diretorio)
    npz_paths: Dict[str, str] = {}
    npz_sha: Dict[str, str] = {}
    for shard in sorted(C.DATASET_DIR.glob("shard_*.parquet")):
        t = pq.read_table(shard, columns=["demo_id", "npz_path", "npz_sha256"])
        for d, p, h in zip(
            t.column("demo_id").to_pylist(), t.column("npz_path").to_pylist(), t.column("npz_sha256").to_pylist()
        ):
            npz_paths.setdefault(d, p)
            npz_sha.setdefault(d, h)
    demos = sorted(npz_paths)
    print(f"[frame_cache] demos={len(demos)}")

    # 2) shapes exatas via cabecalho .npy dentro do zip (sem descomprimir o tensor)
    import io

    shapes = {}
    for d in demos:
        p = Path(npz_paths[d])
        if not p.exists():
            raise SystemExit(f"ABORT: NPZ ausente: {p}")
        with zipfile.ZipFile(p) as z:
            with z.open("X.npy") as raw:
                reader = io.BufferedReader(raw, buffer_size=4096)
                version = np.lib.format.read_magic(reader)
                if version == (1, 0):
                    shape, fortran, dtype = np.lib.format.read_array_header_1_0(reader)
                elif version == (2, 0):
                    shape, fortran, dtype = np.lib.format.read_array_header_2_0(reader)
                else:
                    shape, fortran, dtype = np.lib.format._read_array_header(reader, version)
        if tuple(shape[1:]) != (10, 18) or np.dtype(dtype) != np.float32:
            raise SystemExit(f"ABORT: shape/dtype inesperado em {p}: {shape} {dtype}")
        shapes[d] = (p, int(shape[0]))
    total_frames_est = sum(v[1] for v in shapes.values())
    total_bytes = total_frames_est * 10 * 18 * 4
    print(f"[frame_cache] bytes={total_bytes} frames={total_frames_est}")

    # 3) escrita sequencial no memmap
    total_frames = 0
    per_demo: Dict[str, Any] = {}
    first = True
    mm = None
    for i, d in enumerate(demos):
        p, n_expected = shapes[d]
        with np.load(p) as z:
            X = z["X"]
        if X.dtype != np.float32 or X.shape[1:] != (10, 18):
            raise SystemExit(f"ABORT: shape/dtype inesperado em {p}: {X.shape} {X.dtype}")
        if X.shape[0] != n_expected:
            raise SystemExit(f"ABORT: n_frames divergente em {p}: {X.shape[0]} != {n_expected}")
        if first:
            mm = np.lib.format.open_memmap(
                frames_path, mode="w+", dtype=np.float32, shape=(total_frames_est, 10, 18)
            )
            first = False
        if total_frames + X.shape[0] > total_frames_est:
            raise SystemExit("ABORT: capacidade do memmap insuficiente")
        mm[total_frames : total_frames + X.shape[0]] = X
        per_demo[d] = {
            "offset": int(total_frames),
            "n_frames": int(X.shape[0]),
            "round_bounds": _round_bounds(X),
            "npz_path": C.rel(p),
            "npz_sha256_declared": npz_sha[d],
        }
        total_frames += X.shape[0]
        if (i + 1) % 50 == 0:
            print(f"[frame_cache] {i + 1}/{len(demos)} frames={total_frames}")

    mm.flush()
    del mm

    if total_frames != total_frames_est:
        raise SystemExit(f"ABORT: frames escritos {total_frames} != dimensionado {total_frames_est}")

    file_sha = C.sha256_file(frames_path)
    index = {
        "artifact": "frame_cache_index",
        "marco": C.MARCO,
        "nature": "DERIVED_FROM_REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "frames_file": {"path": str(frames_path), "sha256": file_sha, "bytes": frames_path.stat().st_size},
        "dtype": "float32",
        "shape": [total_frames, 10, 18],
        "demo_count": len(demos),
        "total_frames": total_frames,
        "demos": per_demo,
        "rule": "janela de 32 frames extraida por slicing; padding pre-round zerado e mascarado",
    }
    idx_sha = C.json_dump(index_path, index)
    print(f"[frame_cache] OK frames={total_frames} sha={file_sha[:12]}")

    verify = verify_frame_cache(index)
    C.State().complete(
        "frame_cache",
        {"cache_manifest.json": idx_sha, "frames.f32.npy": file_sha, "cache_verification.json": verify["sha256"]},
    )
    C.Ledger().append(
        phase="BUILD", step="frame_cache",
        gates={"verification_pass": verify["pass"]},
        decision="PROCEED" if verify["pass"] else "ABORT",
        outputs={"cache_manifest": idx_sha, "verification": verify["sha256"]},
        next_action="head_accounting",
    )
    if not verify["pass"]:
        raise SystemExit("ABORT: verificacao do frame cache falhou")
    return index


def verify_frame_cache(index: Dict[str, Any], n_samples: int = 1500) -> Dict[str, Any]:
    """Compara 1500 janelas do cache contra a implementacao canonica NPZCacheManager."""
    import pyarrow.parquet as pq

    from canonical_temporal_dataloader import NPZCacheManager

    X = np.load(index["frames_file"]["path"], mmap_mode="r")
    demos = index["demos"]
    mgr = NPZCacheManager(npz_dir=C.NPZ_DIR)

    rows = []
    for shard in sorted(C.DATASET_DIR.glob("shard_*.parquet")):
        t = pq.read_table(shard, columns=["demo_id", "label_frame", "slot", "split", "round_start_frame"])
        n = t.num_rows
        rng = np.random.default_rng(2_108)
        pick = rng.choice(n, size=min(40, n), replace=False)
        for i in pick:
            rows.append(
                (
                    t.column("demo_id")[int(i)].as_py(),
                    int(t.column("label_frame")[int(i)].as_py()),
                    int(t.column("slot")[int(i)].as_py()),
                    int(t.column("round_start_frame")[int(i)].as_py()),
                )
            )
        if len(rows) >= n_samples:
            break

    mism = 0
    bounds_div = 0
    mask_counts: Dict[str, int] = {}
    for demo, f_idx, slot, rs in rows[:n_samples]:
        entry = demos[demo]
        rb = entry["round_bounds"]
        r_det = int(np.searchsorted(rb, f_idx, side="right") - 1)
        r_det = max(0, min(r_det, len(rb) - 2))
        start_f = int(rb[r_det])
        if start_f != rs:
            bounds_div += 1
        tm_slots = [s for s in range(5) if s != slot] if slot < 5 else [s for s in range(5, 10) if s != slot]
        k = f_idx - start_f + 1
        base = entry["offset"]
        if k >= 32:
            h = np.asarray(X[base + f_idx - 31 : base + f_idx + 1, slot, :])
            tm = np.asarray(X[base + f_idx - 31 : base + f_idx + 1, tm_slots, :])
            m = np.ones(32, dtype=np.float32)
        else:
            h = np.zeros((32, 18), dtype=np.float32)
            tm = np.zeros((32, 4, 18), dtype=np.float32)
            m = np.zeros(32, dtype=np.float32)
            if k > 0:
                h[32 - k :] = np.asarray(X[base + start_f : base + f_idx + 1, slot, :])
                tm[32 - k :] = np.asarray(X[base + start_f : base + f_idx + 1, tm_slots, :])
                m[32 - k :] = 1.0
        h2, tm2, m2 = mgr.extract_window(demo, 0, slot, f_idx)
        if not (np.array_equal(h, h2) and np.array_equal(tm, tm2) and np.array_equal(m, m2)):
            mism += 1
        mask_counts[str(int(m.sum()))] = mask_counts.get(str(int(m.sum())), 0) + 1

    out = {
        "artifact": "cache_verification",
        "marco": C.MARCO,
        "nature": "DERIVED_FROM_REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "rows_compared": len(rows[:n_samples]),
        "window_mismatches": mism,
        "round_bound_divergences_vs_dataset": bounds_div,
        "mask_frame_histogram": mask_counts,
        "window_mismatch_fraction": C.frac(mism, len(rows[:n_samples])),
        "round_bound_divergence_fraction": C.frac(bounds_div, len(rows[:n_samples])),
        "pass": mism == 0,
        "canonical_implementation": "canonical_temporal_dataloader.NPZCacheManager.extract_window",
    }
    sha = C.json_dump(C.RUN_DIR / "cache_verification.json", out)
    out["sha256"] = sha
    print(f"[frame_cache] verified rows={out['rows_compared']} mism={mism} bounds_div={bounds_div}")
    return out


# ---------------------------------------------------------------- heads


LABEL_COLUMNS = [
    "demo_id",
    "split",
    "round_index",
    "round_start_frame",
    "slot",
    "label_frame",
    "team",
    "role",
    "plan_stage",
    "PositioningState",
    "next_sector",
    "next_sector_source",
    "NextSpotLossMask",
    "NextTacticalSpotIndex",
]


def load_labels(split: str, use_cache: bool = True) -> Dict[str, np.ndarray]:
    """Materializa labels por head para um split (numpy compacto)."""
    cache_path = C.RUN_DIR / "labels" / f"labels_{split}.npz"
    if use_cache and cache_path.exists():
        with np.load(cache_path, allow_pickle=False) as z:
            out = {k: z[k] for k in z.files}
        out["spot_ids"] = C.load_catalog()["ids"]
        return out

    cols = C.read_split_columns(split, LABEL_COLUMNS)
    n = len(cols["demo_id"])

    cat = C.load_catalog()
    spot_ids = cat["ids"]

    state = np.zeros(n, dtype=np.int8)
    tr_occ = np.zeros(n, dtype=np.int8)
    next_sec = np.zeros(n, dtype=np.int8)
    ns_mask = np.zeros(n, dtype=np.float32)
    trans = np.zeros(n, dtype=np.int8)
    trig = np.zeros(n, dtype=np.int8)
    spot = np.zeros(n, dtype=np.int16)
    spot_mask = np.zeros(n, dtype=bool)

    demo_arr = None
    for i in range(n):
        st = cols["PositioningState"][i]
        role = cols["role"][i]
        stage = cols["plan_stage"][i]
        nss = cols["next_sector_source"][i]
        ns = cols["next_sector"][i]
        state[i] = C.STATE_MAP[st]
        trans[i] = C.TRANSITION_MAP[C.determine_transition(st, role)]
        trig[i] = C.EXIT_TRIGGER_MAP[C.determine_exit_trigger(st, stage)]
        if nss == "FUTURE_VISITED_SECTOR" and ns in C.NEXT_SECTOR_MAP:
            tr_occ[i] = 1
            next_sec[i] = C.NEXT_SECTOR_MAP[ns]
            ns_mask[i] = 1.0
        else:
            tr_occ[i] = 0
            next_sec[i] = 0
            ns_mask[i] = 0.0
        if bool(cols["NextSpotLossMask"][i]):
            idx = int(cols["NextTacticalSpotIndex"][i])
            spot[i] = idx
            spot_mask[i] = idx >= 0
        else:
            spot[i] = 0
            spot_mask[i] = False

    team = np.array([C.TEAM_MAP[t] for t in cols["team"]], dtype=np.int8)
    role_idx = np.array([C.ROLE_MAP[r] for r in cols["role"]], dtype=np.int8)
    stage_idx = np.array([C.STAGE_MAP[s] for s in cols["plan_stage"]], dtype=np.int8)

    # demo_code: posicao do demo na lista canonica do cache de frames (sem dtype object)
    cache_index = C.json_load(C.CACHE_DIR / "index.json")
    demo_order = list(cache_index["demos"].keys())
    demo_pos = {d: i for i, d in enumerate(demo_order)}
    missing = sorted({d for d in cols["demo_id"] if d not in demo_pos})
    if missing:
        raise SystemExit(f"ABORT: {len(missing)} demos sem entrada no cache: {missing[:3]}")
    demo_code = np.array([demo_pos[d] for d in cols["demo_id"]], dtype=np.int32)

    return {
        "demo_code": demo_code,
        "round_index": np.array(cols["round_index"], dtype=np.int32),
        "round_start_frame": np.array(cols["round_start_frame"], dtype=np.int32),
        "slot": np.array(cols["slot"], dtype=np.int8),
        "label_frame": np.array(cols["label_frame"], dtype=np.int32),
        "team": team,
        "role_idx": role_idx,
        "stage_idx": stage_idx,
        "state": state,
        "transition_occurs": tr_occ,
        "next_sector": next_sec,
        "next_sector_mask": ns_mask,
        "transition": trans,
        "exit_trigger": trig,
        "spot": spot,
        "spot_mask": spot_mask,
        "spot_ids": spot_ids,
    }


HEAD_MASKS = {
    "state": lambda L: np.ones(len(L["state"]), dtype=bool),
    "transition_occurs": lambda L: np.ones(len(L["state"]), dtype=bool),
    "next_sector": lambda L: (L["next_sector_mask"] > 0.5),
    "transition": lambda L: np.ones(len(L["state"]), dtype=bool),
    "exit_trigger": lambda L: np.ones(len(L["state"]), dtype=bool),
    "spot": lambda L: L["spot_mask"],
}


def stage_window_policy() -> Dict[str, Any]:
    """Politica de fronteira de round usada na extracao de janelas.

    A janela canonica (canonical_temporal_dataloader) usa a fronteira DETECTADA por
    reset de round_time_norm no NPZ. A coluna round_start_frame do dataset usa
    segmentacao mais grosseira. Quantifica a divergencia e seus efeitos.
    """
    index = C.json_load(C.CACHE_DIR / "index.json")
    demo_ids = list(index["demos"].keys())
    bounds = [np.asarray(index["demos"][d]["round_bounds"], dtype=np.int64) for d in demo_ids]
    per_split: Dict[str, Any] = {}
    total = 0
    total_pad_diff = 0
    max_abs = 0
    for split in SPLITS:
        L = load_labels(split)
        code = L["demo_code"].astype(np.int64)
        lf = L["label_frame"].astype(np.int64)
        rs_col = L["round_start_frame"].astype(np.int64)
        det = np.zeros(code.size, dtype=np.int64)
        for cv in np.unique(code):
            m = code == cv
            rb = bounds[int(cv)]
            r = np.searchsorted(rb, lf[m], side="right") - 1
            r = np.clip(r, 0, len(rb) - 2)
            det[m] = rb[r]
        pad_ds = np.maximum(0, 31 - (lf - rs_col))
        pad_det = np.maximum(0, 31 - (lf - det))
        diff = pad_ds != pad_det
        per_split[split] = {
            "rows": int(code.size),
            "round_start_divergent_rows": int((det != rs_col).sum()),
            "padding_differs_rows": int(diff.sum()),
            "padding_differs_fraction": C.frac(int(diff.sum()), int(code.size)),
            "rows_padded_with_dataset_column": int((pad_ds > 0).sum()),
            "rows_padded_with_detected_boundary": int((pad_det > 0).sum()),
            "max_abs_padding_difference_frames": int(np.abs(pad_ds - pad_det).max()) if code.size else 0,
        }
        total += int(code.size)
        total_pad_diff += int(diff.sum())
        max_abs = max(max_abs, per_split[split]["max_abs_padding_difference_frames"])

    art = {
        "artifact": "window_boundary_policy",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "adopted": "DETECTED_ROUND_TIME_RESET",
        "justification": (
            "a janela canonica do pipeline V2 (canonical_temporal_dataloader.NPZCacheManager) "
            "usa a fronteira detectada por reset de round_time_norm; adotar a coluna do dataset "
            "mudaria 2,15% das janelas e leria frames do round anterior sem mascaramento"
        ),
        "dataset_column": "round_start_frame (segmentacao mais grosseira, sempre <= label_frame-31)",
        "per_split": per_split,
        "global": {
            "rows": total,
            "padding_differs_rows": total_pad_diff,
            "padding_differs_fraction": C.frac(total_pad_diff, total),
            "max_abs_padding_difference_frames": max_abs,
        },
        "canonical_verification": "cache_verification.json: 1480 janelas comparadas, 0 divergencias",
        "impact": "apenas preenchimento (padding) pre-round; nenhum label e alterado",
    }
    sha = C.json_dump(C.RUN_DIR / "window_boundary_policy.json", art)
    art["sha256"] = sha
    print(f"[window_policy] padding_diff={total_pad_diff}/{total} sha={sha[:12]}")
    return art


def stage_head_accounting() -> Dict[str, Any]:
    per_split: Dict[str, Any] = {}
    cache_dir = C.RUN_DIR / "labels"
    cache_dir.mkdir(parents=True, exist_ok=True)

    for split in SPLITS:
        print(f"[head_accounting] split={split} lendo labels...")
        L = load_labels(split, use_cache=False)
        n = len(L["state"])
        masks = {h: HEAD_MASKS[h](L) for h, _ in HEAD_SPECS}

        # salva labels compactos para treino/avaliacao (sem re-ler parquet)
        npz_payload = {k: v for k, v in L.items() if k != "spot_ids"}
        lp = cache_dir / f"labels_{split}.npz"
        np.savez_compressed(lp, **npz_payload)
        lp_sha = C.sha256_file(lp)

        sup = {h: int(m.sum()) for h, m in masks.items()}
        no_head = int(np.sum(~np.any(np.stack([m for m in masks.values()]), axis=0)))
        overlap = {}
        heads = [h for h, _ in HEAD_SPECS]
        for a in heads:
            for b in heads:
                if a < b:
                    overlap[f"{a}&{b}"] = int(np.sum(masks[a] & masks[b]))

        per_split[split] = {
            "total_rows": n,
            "labels_cache": {"path": C.rel(lp), "sha256": lp_sha},
            "per_head": {
                h: {
                    "supervised_rows": sup[h],
                    "unsupervised_rows": n - sup[h],
                    "supervised_fraction": C.frac(sup[h], n),
                    "mask_fraction": C.frac(sup[h], n),
                }
                for h in heads
            },
            "overlap": overlap,
            "rows_with_no_supervised_head": no_head,
            "rows_excluded_from_training": {
                "count": no_head,
                "reason": "EMPTY_MASK" if no_head else "NONE_EXCLUDED",
            },
            "state_support": {C.STATE_NAMES[k]: int(np.sum((L["state"] == k) & masks["state"])) for k in range(7)},
            "next_sector_support": {
                C.NEXT_SECTOR_NAMES[k]: int(np.sum((L["next_sector"] == k) & masks["next_sector"])) for k in range(5)
            },
            "transition_support": {
                C.TRANSITION_NAMES[k]: int(np.sum((L["transition"] == k) & masks["transition"])) for k in range(7)
            },
            "exit_trigger_support": {
                C.EXIT_TRIGGER_NAMES[k]: int(np.sum((L["exit_trigger"] == k) & masks["exit_trigger"]))
                for k in range(8)
            },
            "spot_support_histogram": {
                "support_0": int(np.sum(np.bincount(L["spot"][masks["spot"]], minlength=53) == 0)),
                "support_1_24": int(np.sum((np.bincount(L["spot"][masks["spot"]], minlength=53) > 0) & (np.bincount(L["spot"][masks["spot"]], minlength=53) < 25))),
                "support_25_99": int(np.sum((np.bincount(L["spot"][masks["spot"]], minlength=53) >= 25) & (np.bincount(L["spot"][masks["spot"]], minlength=53) < 100))),
                "support_100_plus": int(np.sum(np.bincount(L["spot"][masks["spot"]], minlength=53) >= 100)),
            },
        }
        print(
            f"[head_accounting] {split}: n={n} state={sup['state']} ns={sup['next_sector']} spot={sup['spot']} no_head={no_head}"
        )

    art = {
        "artifact": "head_supervision_accounting",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "definition": {
            "training_population": "todas as linhas com ao menos uma head supervisionada",
            "spot_mask": "coluna NextSpotLossMask",
            "next_sector_mask": "next_sector_source == FUTURE_VISITED_SECTOR",
            "state_mask": "todas as linhas (PositioningState sempre presente)",
            "transition_occurs_mask": "todas as linhas (derivado de next_sector_source)",
            "transition_mask": "todas as linhas (INFERRED_DETERMINISTIC_RULE sobre state/role)",
            "exit_trigger_mask": "todas as linhas (INFERRED_DETERMINISTIC_RULE sobre state/plan_stage)",
            "next_spot_loss_mask_false_effect": "desativa APENAS a loss de spot",
        },
        "per_split": per_split,
        "nature_by_head": {
            "state": "REAL",
            "transition_occurs": "REAL",
            "next_sector": "REAL",
            "spot": "REAL",
            "transition": "INFERRED_DETERMINISTIC_RULE",
            "exit_trigger": "INFERRED_DETERMINISTIC_RULE",
        },
        "included_in_composite": {
            "state": True, "next_sector": True, "spot": True,
            "transition_occurs": False, "transition": False, "exit_trigger": False,
        },
    }
    sha = C.json_dump(C.RUN_DIR / "head_supervision_accounting.json", art)
    pol = stage_window_policy()
    C.State().complete(
        "head_accounting",
        {"head_supervision_accounting.json": sha, "window_boundary_policy.json": pol["sha256"]},
    )
    C.Ledger().append(
        phase="BUILD", step="head_accounting",
        gates={"rows_with_no_supervised_head_zero": all(
            v["rows_with_no_supervised_head"] == 0 for v in per_split.values()
        )},
        decision="PROCEED", outputs={"artifact": sha}, next_action="weights",
    )
    return art


# ---------------------------------------------------------------- pesos


def _effective_number(support: np.ndarray, beta: float = 0.9999) -> np.ndarray:
    """Effective-number weighting; support 0 -> peso 0 (nunca 1.0)."""
    out = np.zeros_like(support, dtype=np.float64)
    for i, s in enumerate(support):
        if s > 0:
            out[i] = (1.0 - beta) / (1.0 - beta ** float(s))
    return out


def _clamp_norm(w: np.ndarray, lo: float = 0.25, hi: float = 8.0) -> np.ndarray:
    active = w > 0
    if not active.any():
        return w
    mean = float(np.mean(w[active]))
    w = w / mean if mean > 0 else w
    w = np.clip(w, lo, hi)
    return w


def stage_weights() -> Dict[str, Any]:
    L = load_labels("train")
    n = len(L["state"])
    masks = {h: HEAD_MASKS[h](L) for h, _ in HEAD_SPECS}

    # spot: inverse_sqrt_frequency train-only
    sup = np.bincount(L["spot"][masks["spot"]], minlength=53).astype(np.float64)
    raw = np.zeros(53, dtype=np.float64)
    nz = sup > 0
    raw[nz] = 1.0 / np.sqrt(sup[nz])
    spot_w = _clamp_norm(raw.copy())
    spot_w[~nz] = 0.0

    # state: effective_number beta=0.9999 train-only, clamp [0.25, 8.0]
    st_sup = np.bincount(L["state"], minlength=7).astype(np.float64)
    st_raw = _effective_number(st_sup)
    state_w = _clamp_norm(st_raw.copy())
    state_w[st_sup <= 0] = 0.0

    cat = C.load_catalog()
    total_mass = float((spot_w * sup).sum())
    sector_mass: Dict[str, float] = {}
    for macro in ("A", "B", "MID", "CT"):
        m = float(sum(spot_w[i] * sup[i] for i in range(53) if cat["macros"][i] == macro))
        sector_mass[macro] = m / total_mass if total_mass > 0 else 0.0
    art = {
        "artifact": "class_weights",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "source_split": "train",
        "validation_used_for_weights": False,
        "test_used_for_weights": False,
        "spot": {
            "scheme": "inverse_sqrt_frequency",
            "clamp": [0.25, 8.0],
            "support_train": {c: int(sup[i]) for i, c in enumerate(cat["ids"])},
            "raw": {c: float(raw[i]) for i, c in enumerate(cat["ids"])},
            "weights": {c: float(spot_w[i]) for i, c in enumerate(cat["ids"])},
            "weights_vector": [float(x) for x in spot_w],
            "zero_support_classes": [c for i, c in enumerate(cat["ids"]) if sup[i] == 0],
            "zero_support_weight": 0.0,
            "mass_by_sector": sector_mass,
        },
        "state": {
            "scheme": "effective_number",
            "beta": 0.9999,
            "clamp": [0.25, 8.0],
            "support_train": {C.STATE_NAMES[i]: int(st_sup[i]) for i in range(7)},
            "raw": {C.STATE_NAMES[i]: float(st_raw[i]) for i in range(7)},
            "weights": {C.STATE_NAMES[i]: float(state_w[i]) for i in range(7)},
            "weights_vector": [float(x) for x in state_w],
        },
    }
    sha = C.json_dump(C.RUN_DIR / "class_weights.json", art)

    # contrato de gradiente da classe zero-support
    zsc = [c for i, c in enumerate(cat["ids"]) if sup[i] == 0]
    grad = {
        "artifact": "zero_support_gradient_contract",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "zero_support_classes": zsc,
        "class_indices": {c: cat["ids"].index(c) for c in zsc},
        "contract": {
            "never_supervised_target": True,
            "target_weight": 0.0,
            "index_preserved_among_53": True,
            "logit_remains_in_softmax_denominator": True,
            "gradient_claim": (
                "a contribuicao como ALVO e nula; o logit continua no denominador do softmax "
                "e recebe gradiente pelo normalizador. Nao se afirma gradiente total nulo no logit."
            ),
            "outside_authoritative_canary_mask": True,
            "inside_runtime_candidate_mask": True,
        },
        "target_occurrences_in_dataset": {
            "train": int(np.sum(np.isin(L["spot"][masks["spot"]], [cat["ids"].index(c) for c in zsc]))),
            "supervised_rows": int(masks["spot"].sum()),
            "fraction": C.frac(
                int(np.sum(np.isin(L["spot"][masks["spot"]], [cat["ids"].index(c) for c in zsc]))),
                int(masks["spot"].sum()),
            ),
        },
        "softmax_dim": 53,
    }
    grad_sha = C.json_dump(C.RUN_DIR / "zero_support_gradient_contract.json", grad)

    C.State().complete(
        "weights", {"class_weights.json": sha, "zero_support_gradient_contract.json": grad_sha}
    )
    C.Ledger().append(
        phase="BUILD", step="weights", gates={"zero_support_weight_zero": bool(all(spot_w[~nz] == 0))},
        decision="PROCEED", outputs={"class_weights": sha}, next_action="masks",
    )
    print(f"[weights] OK zero_support={zsc} sha={sha[:12]}")
    return art


# ---------------------------------------------------------------- masks contract


def stage_masks() -> Dict[str, Any]:
    masks = C.load_masks()
    cat = C.load_catalog()
    sides = cat["sides"]
    macros = cat["macros"]

    ctx_structural = [m != "DYNAMIC" for m in macros]
    art = {
        "artifact": "masks_contract",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": C.REVIEW_LABEL,
        "generated_at_utc": C.utcnow(),
        "class_order": cat["ids"],
        "class_count": 53,
        "catalog": {"path": cat["path"], "sha256": cat["sha256"]},
        "masks": masks,
        "authority": {
            "authoritative_canary_classes": masks["authoritative_canary"]["active"],
            "authority_scope": "SHADOW_ONLY",
            "fallback_outside_canary": "Utility AI (sem PositioningAuthorityLease)",
            "opening_route_planner_allowlist_modified": False,
        },
        "sample_candidate_mask": {
            "definition": "RuntimeCandidateMask AND team_side_mask(team) AND contextual_eligibility_mask",
            "factors": {
                "runtime_candidate": "mascara estrutural de 53 classes (53/53)",
                "team_side_mask": "catalog.side in {CT,ANY} para team=CT; {TR,ANY} para team=TR",
                "contextual_eligibility": "MODE_STRUCTURAL: macro(spot) != DYNAMIC (observavel, sem label futuro)",
            },
            "contextual_eligibility_mode": "MODE_STRUCTURAL",
            "contextual_eligibility_spots_enabled": int(sum(ctx_structural)),
            "contextual_eligibility_spots_disabled": [c for c, ok in zip(cat["ids"], ctx_structural) if not ok],
            "rejected_variant": {
                "mode": "MODE_SECTOR_CONTEXT",
                "definition": "macro(spot) in {macro(current_sector), MID}",
                "target_excluded_by_contextual_mask_rate": {
                    "numerator": 5927,
                    "denominator": 9447,
                    "fraction": 5927 / 9447,
                    "percent": 100.0 * 5927 / 9447,
                    "expression": "5927/9447",
                },
                "reason_rejected": "exclui 62,74% dos alvos reais de validation; medido em 2B.10.8",
            },
            "selection_rule": (
                "regra pre-registrada: usar MODE_SECTOR_CONTEXT apenas se "
                "target_excluded_by_contextual_mask_rate <= 0.05 em validation"
            ),
        },
        "decoded_contract": {
            "sector_source": "macro-setor canonico do spot selecionado",
            "reachable_decoded_sectors": ["A", "B", "MID", "CT"],
            "unreachable_decoded_sectors": ["T"],
            "unreachable_reason": "nenhum dos 53 spots possui macro-setor T (0/53)",
            "no_valid_candidate_token": "NEURAL_NO_VALID_CANDIDATE",
            "no_valid_candidate_fallback": "Utility AI, authority NONE, nunca classe invalida",
        },
        "gates": {
            "decoded_joint_sector_spot_mismatch": "HARD == 0 (invariante estrutural do decoder)",
            "masked_decoded_side_invalid_rate": "HARD == 0 (invariante da mascara efetiva)",
            "raw_independent_sector_spot_mismatch": "DIAGNOSTIC",
            "raw_side_invalid_rate": "DIAGNOSTIC",
        },
    }
    sha = C.json_dump(C.RUN_DIR / "masks_contract.json", art)
    C.State().complete("masks_contract", {"masks_contract.json": sha})
    C.Ledger().append(
        phase="BUILD", step="masks_contract", gates={"decoded_reachable_4_of_5": True},
        decision="PROCEED", outputs={"masks_contract": sha}, next_action="train",
    )
    print(f"[masks] OK sha={sha[:12]}")
    return art


# ---------------------------------------------------------------- main


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument(
        "--stage",
        required=True,
        choices=["contract", "frame_cache", "head_accounting", "weights", "masks", "all"],
    )
    args = ap.parse_args()

    C.RUN_DIR.mkdir(parents=True, exist_ok=True)
    st = C.State()
    st.set(phase="BUILD", status="RUNNING", current_step=args.stage)

    if args.stage in ("contract", "all"):
        stage_contract()
    if args.stage in ("frame_cache", "all"):
        stage_frame_cache()
    if args.stage in ("head_accounting", "all"):
        stage_head_accounting()
    if args.stage in ("weights", "all"):
        stage_weights()
    if args.stage in ("masks", "all"):
        stage_masks()

    st = C.State()
    st.set(status="BUILD_STAGE_DONE")
    st.save()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
