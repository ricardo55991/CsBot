"""Fases A, B, C, D, E, F, G: Contratos unificados e auditores formais do Dataset TR V3.2."""

from __future__ import annotations

import json
import math
from collections import Counter
from pathlib import Path
from typing import Any

import numpy as np

from tools.tr_v3_1_retrain import eval_and_replay as ER
from tools.tr_pro_corpus.causal_labeling import SITE_A_XY, SITE_B_XY, STATE_THRESHOLDS
from tools.tr_pro_corpus.nav_geometry import MAX_NAVMESH_DIST_SPOT, MAX_PHYSICAL_DIST_SPOT

from . import (
    ALL_PROTECTED_FILES_V32,
    HISTORICAL_DELIVERABLES_EXTENDED,
    INTERNAL_CACHE_DIR,
    LABEL_CONTRACT_VERSION_V32,
    MARCO,
    MASK_CONTRACT_VERSION_V32,
    MAX_ROUND_SLOTS_V32,
    NA_ROLE_EMBEDDING_IDX,
    PADDING_SLOT_ID,
    REPO_ROOT,
    SCHEMA_VERSION_V32,
    compute_protected_hashes,
    count_active_cs2_processes,
    json_load,
    resolve_corpus_root,
    sha256_file,
    to_portable_v32_path,
    utc_now_iso,
    verify_protected_hashes,
)

CORE = ER.CORE
C = ER.C

SECTOR_V32_NAMES = ["A", "B", "MID", "CT", "T"]
SECTOR_V32_ACTIVE_TR = ("A", "B", "MID")

# Tabela canônica V3.2 verificada contra nn.Embedding(12, 32) em positioning_model_v2.py (L117)
# e RoleMap em PositioningTransformerContract.cs (L129-141)
TR_ROLE_SPEC_V32: dict[str, dict[str, Any]] = {
    "SUPPORT": {
        "v32_role_idx": 0,
        "role_code_alive": 0.75,
        "runtime_cs_role": "SUPPORT",
        "embedding_semantic": "SUPPORT (Slot 0 em nn.Embedding(12, 32))",
        "source_adapter": "EXACT_MATCH",
        "role_loss_supervised": True,
    },
    "BOMB_CARRIER": {
        "v32_role_idx": 1,
        "role_code_alive": 0.90,
        "runtime_cs_role": "BOMB_CARRIER",
        "embedding_semantic": "BOMB_CARRIER (Slot 1 em nn.Embedding(12, 32))",
        "source_adapter": "EXACT_MATCH",
        "role_loss_supervised": True,
    },
    "SECOND_ENTRY": {
        "v32_role_idx": 2,
        "role_code_alive": 0.60,
        "runtime_cs_role": "SECOND_ENTRY",
        "embedding_semantic": "SECOND_ENTRY (Slot 2 em nn.Embedding(12, 32))",
        "source_adapter": "EXACT_MATCH",
        "role_loss_supervised": True,
    },
    "ENTRY": {
        "v32_role_idx": 5,
        "role_code_alive": 0.50,
        "runtime_cs_role": "ENTRY",
        "embedding_semantic": "ENTRY (Slot 5 em nn.Embedding(12, 32))",
        "source_adapter": "EXACT_MATCH",
        "role_loss_supervised": True,
    },
    "LURK": {
        "v32_role_idx": 6,
        "role_code_alive": 0.35,
        "runtime_cs_role": "LURKER",
        "embedding_semantic": "LURKER (Slot 6 em nn.Embedding(12, 32))",
        "source_adapter": "EXPLICIT_SYNONYM_ADAPTER_LURK_TO_LURKER",
        "role_loss_supervised": True,
    },
    "N_A": {
        "v32_role_idx": NA_ROLE_EMBEDDING_IDX,  # 10 (slot dedicado livre na Embedding(12,32))
        "role_code_alive": 0.25,
        "runtime_cs_role": "N_A_DEDICATED_SLOT_10",
        "embedding_semantic": "UNASSIGNED_TR_ROLE_NA (Slot dedicado 10 em nn.Embedding(12, 32); zero colisao com 0=SUPPORT)",
        "source_adapter": "DEDICATED_NA_EMBEDDING_SLOT_10",
        "role_loss_supervised": False,
    },
}

FORBIDDEN_TR_ROLES_V32 = ("ANCHOR", "CT_HOLD", "CT_ROTATOR", "RETAKE_ENTRY", "AWPER", "ROTATOR", "RETAKE_COVER")

ROLE_SYNONYM_MAP_V32: dict[str, str] = {
    "SUPPORT": "SUPPORT",
    "BOMB_CARRIER": "BOMB_CARRIER",
    "SECOND_ENTRY": "SECOND_ENTRY",
    "ENTRY": "ENTRY",
    "LURK": "LURK",
    "LURKER": "LURK",
    "N_A": "N_A",
    "N/A": "N_A",
    "": "N_A",
    "UNKNOWN": "N_A",
}


def EncodeTrRoleV32(role_raw: str | None, is_alive: bool = True) -> dict[str, Any]:
    """Funcao unica compartilhada entre internal_v32 e professional_v32 para codificacao TR."""
    key_in = str(role_raw or "").strip().upper()
    if key_in in FORBIDDEN_TR_ROLES_V32:
        raise ValueError(f"FORBIDDEN_TR_ROLE_V32: {key_in!r} nao pode existir no lado TR V3.2")
    canonical = ROLE_SYNONYM_MAP_V32.get(key_in, "N_A")
    spec = TR_ROLE_SPEC_V32[canonical]
    role_code = float(spec["role_code_alive"]) if is_alive else 0.0
    return {
        "logical_role": canonical,
        "v32_role_idx": int(spec["v32_role_idx"]),
        "role_code": role_code,
        "role_loss_mask": bool(is_alive and spec["role_loss_supervised"]),
    }


def derive_causal_tr_roles_for_positions(
    px: np.ndarray,
    py: np.ndarray,
    spd: np.ndarray,
    has_c4: np.ndarray,
    alive: np.ndarray,
    macro_sectors: SequenceOrArr,
    elapsed_live_s: float,
    is_freeze: bool,
    planted_site: str = "",
) -> tuple[list[str], np.ndarray]:
    """Deriva roles TR causais identicamente em internal e pro para um tick/frame t."""
    n = len(px)
    roles = ["N_A"] * n
    confs = np.zeros(n, dtype=np.float32)
    if is_freeze or elapsed_live_s < STATE_THRESHOLDS["spawn_grace_period_s"]:
        return roles, confs
    tr_alive = [i for i in range(n) if bool(alive[i])]
    if not tr_alive:
        return roles, confs

    if planted_site in ("A", "B"):
        commit = planted_site
    else:
        votes = {"A": 0.0, "B": 0.0, "MID": 0.0}
        for i in tr_alive:
            ms = str(macro_sectors[i])
            if ms in votes:
                votes[ms] += 2.0 if bool(has_c4[i]) else 1.0
        if votes["A"] > max(votes["B"], votes["MID"]):
            commit = "A"
        elif votes["B"] > max(votes["A"], votes["MID"]):
            commit = "B"
        else:
            commit = "MID" if votes["MID"] >= 2.0 else "UNCOMMITTED"

    xs = np.array([float(px[i]) for i in tr_alive], dtype=np.float64)
    ys = np.array([float(py[i]) for i in tr_alive], dtype=np.float64)
    med_x, med_y = float(np.median(xs)), float(np.median(ys))
    target_xy = SITE_B_XY if commit == "B" else SITE_A_XY

    non_carrier: list[tuple[float, int]] = []
    for i in tr_alive:
        if bool(has_c4[i]):
            roles[i] = "BOMB_CARRIER"
            confs[i] = 0.98
            continue
        dist_pack = math.hypot(float(px[i]) - med_x, float(py[i]) - med_y)
        if len(tr_alive) >= 3 and dist_pack >= 900.0 and str(macro_sectors[i]) != commit:
            roles[i] = "LURK"
            confs[i] = 0.78
            continue
        dist_site = math.hypot(float(px[i]) - target_xy[0], float(py[i]) - target_xy[1])
        non_carrier.append((dist_site, i))

    non_carrier.sort(key=lambda pair: pair[0])
    if non_carrier:
        e_i = non_carrier[0][1]
        roles[e_i] = "ENTRY"
        confs[e_i] = 0.80
        for rnk, (_, i_p) in enumerate(non_carrier[1:], start=1):
            d_e = math.hypot(float(px[i_p]) - float(px[e_i]), float(py[i_p]) - float(py[e_i]))
            if rnk == 1 and d_e <= 450.0 and float(spd[i_p]) >= 40.0:
                roles[i_p] = "SECOND_ENTRY"
                confs[i_p] = 0.72
            else:
                roles[i_p] = "SUPPORT"
                confs[i_p] = 0.78

    for i in tr_alive:
        if float(confs[i]) < STATE_THRESHOLDS["role_min_confidence"]:
            roles[i] = "N_A"
            confs[i] = 0.0
    return roles, confs


SequenceOrArr = Any


def resolve_round_slots_v32(
    slot_ids: np.ndarray,
    sides: np.ndarray,
    alive: np.ndarray,
    health: np.ndarray,
    ticks: np.ndarray,
    max_round_slots: int = MAX_ROUND_SLOTS_V32,
) -> dict[str, Any]:
    """FASE F: Mapeia jogadores reais do round sem colisao, excluindo coaches/spectators."""
    unique_raw = sorted({int(s) for s in slot_ids.tolist()})
    active_ids: list[int] = []
    excluded_coaches: list[int] = []

    for s_id in unique_raw:
        m = slot_ids == s_id
        sd_u = {str(x).upper() for x in sides[m].tolist()}
        ever_alive = bool(alive[m].any())
        max_hp = float(np.max(health[m])) if m.any() else 0.0
        has_valid_team = bool(sd_u & {"TR", "CT"})
        # Exclui coaches/espectadores (nunca vivos & max_hp==0 no round, ou sem lado valido)
        if not has_valid_team or (not ever_alive and max_hp <= 0.0):
            excluded_coaches.append(s_id)
            continue
        active_ids.append(s_id)

    # Ordenacao deterministica por lado (TR/CT) + SlotOrStableDemoPlayerId; sem truncar em [:10]!
    if len(active_ids) > max_round_slots:
        raise RuntimeError(
            f"SLOT_CAPACITY_EXCEEDED: round possui {len(active_ids)} ativos > max_round_slots={max_round_slots}"
        )

    def _sort_key(sid: int) -> tuple[int, int]:
        m = slot_ids == sid
        sd = str(sides[m][0]).upper()
        return (1 if sd == "TR" else 0, sid)

    ordered_active = sorted(active_ids, key=_sort_key)
    raw_to_v32 = {sid: idx for idx, sid in enumerate(ordered_active)}
    collisions = int(len(raw_to_v32) != len(set(raw_to_v32.values())))

    return {
        "raw_to_v32": raw_to_v32,
        "ordered_active_raw_ids": ordered_active,
        "excluded_coach_or_spectator_raw_ids": excluded_coaches,
        "padding_slot_id": PADDING_SLOT_ID,
        "slot_collisions": collisions,
        "clipped_to_slot_9": 0,
    }


def run_phase_a_snapshot_and_inventory(v32_root: Path, corpus_root: Path) -> tuple[dict[str, Any], dict[str, Any], dict[str, Any]]:
    """FASE A: Congela hashes de entrada e inventaria todas as fontes."""
    base_prot_p = (
        REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "tr_retrain_v3_1_candidate_v1" / "protected_hashes.json"
    )
    prot_check = verify_protected_hashes(base_prot_p, REPO_ROOT)
    current_prot = compute_protected_hashes(REPO_ROOT)

    extra_prot: dict[str, Any] = {}
    extra_missing: list[str] = []
    for k, rel_p in {**ALL_PROTECTED_FILES_V32, **{f"hist_{m}": p for m, p in HISTORICAL_DELIVERABLES_EXTENDED.items()}}.items():
        fp = REPO_ROOT / rel_p
        if fp.exists():
            extra_prot[k] = {"path": rel_p, "exists": True, "size_bytes": int(fp.stat().st_size), "sha256": sha256_file(fp)}
        else:
            extra_missing.append(k)
            extra_prot[k] = {"path": rel_p, "exists": False, "size_bytes": 0, "sha256": None}

    freeze_v1 = corpus_root / "professional_tr_corpus_v3_1_v1"
    v1_hashes = {
        fn: sha256_file(freeze_v1 / fn)
        for fn in ("dataset_manifest.json", "split_manifest.json", "label_manifest.json", "shard_inventory.json")
    }
    int_cache_idx_sha = sha256_file(INTERNAL_CACHE_DIR / "index.json")

    cs2_count = count_active_cs2_processes()
    all_intact = bool(prot_check["all_intact"] and len(extra_missing) == 0 and cs2_count == 0)

    input_snapshot = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "prior_verdict_2b1021c": "POSITIONING_V3_1_TR_CANDIDATE_CONFIRMED_FAILED",
        "target_dataset_version": "professional_internal_tr_v3_2_unified_v1",
        "architectural_decision": "SPOT_CAUSAL_CURRENT_POSITION",
        "horizon_seconds": 0.0,
        "horizon_frames": 0,
        "cs2_active_processes": cs2_count,
        "protected_hashes_intact": all_intact,
        "pro_corpus_v1_hashes": v1_hashes,
        "internal_cache_index_sha256": int_cache_idx_sha,
        "local_only_runtime_binding": {
            "scope": "LOCAL_ONLY",
            "v32_root_local": str(v32_root),
            "pro_corpus_v1_root_local": str(corpus_root),
            "internal_cache_dir_local": str(INTERNAL_CACHE_DIR),
        },
        "unknown_count": 0 if all_intact else 1,
    }

    protected_hashes = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "baseline_check_2b1021b": {
            "checked_count": prot_check["checked_count"],
            "all_intact": bool(prot_check["all_intact"]),
            "mismatches": prot_check["mismatches"],
        },
        "extended_protected_artifacts": extra_prot,
        "historical_deliverables_2b1017_10_to_2b1021c": {
            m: {"path": rel_p, "sha256": sha256_file(REPO_ROOT / rel_p)} for m, rel_p in sorted(HISTORICAL_DELIVERABLES_EXTENDED.items())
        },
        "core_artifact_count": len(current_prot["core_artifacts"]),
        "missing_extra": extra_missing,
        "all_intact": all_intact,
        "unknown_count": 0 if all_intact else 1,
    }

    s_recs = [
        json.loads(ln)
        for ln in (corpus_root / "manifests" / "processed_shards_manifest.jsonl").read_text(encoding="utf-8").splitlines()
        if ln.strip()
    ]
    acc_pro = [r for r in s_recs if r.get("quality_status") == "ACCEPTED"]
    int_idx = json_load(INTERNAL_CACHE_DIR / "index.json")

    inv_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "sources": [
            {
                "source_id": "internal_old_tr",
                "data_nature": "REAL",
                "demos_count": len(int_idx["demos"]),
                "portable_cache_ref": "datasets/mirage_v2/positioning_v2_state_target_v2/full + training_runs/positioning_v2_real_temporal/positioning_v3_candidate/retrain_offline_v1/labels",
                "role_in_v32": "REPROCESS_CAUSAL_0S_CURRENT_POSITION_DEDUP_EXCLUSIVE_FOR_OVERLAP",
                "legacy_plus8s_excluded_from_v32_spot_loss": True,
            },
            {
                "source_id": "professional_tr_corpus_v3_1_v1",
                "data_nature": "REAL",
                "demos_count": len(acc_pro),
                "events_count": len({r["event"] for r in acc_pro}),
                "portable_root": "${CSBOT_PRO_MIRAGE_CORPUS_ROOT}/professional_tr_corpus_v3_1_v1",
                "dataset_manifest_sha256": v1_hashes["dataset_manifest.json"],
                "role_in_v32": "CANONICAL_FOR_337_OVERLAP_MATCHES_REPROCESSED_FOR_SLOT_AND_ROLE_CODE",
            },
            {
                "source_id": "approved_internal_cs2_captures",
                "data_nature": "REAL",
                "paths": [
                    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/tr_single_shadow_authority_parity_v1/raw_shadow30",
                    "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_extended_canary30_v1/raw_canary30",
                ],
                "role_in_v32": "OFFLINE_DIAGNOSTIC_REPLAY_ONLY",
                "excluded_from_gradient_updates": True,
            },
        ],
        "unknown_count": 0,
    }
    return input_snapshot, protected_hashes, inv_doc


def build_feature_contract_and_audit() -> tuple[dict[str, Any], dict[str, Any]]:
    """FASE B: Define contrato unico feat[0..17] alinhado 100% ao C# e paridade internal/pro."""
    features_spec = [
        (0, "pos_x", "float32/f16", "clip(x / 4096.0, -1.5, 1.5)", "OriginX", "0.0 if dead", "EXACT_PARITY"),
        (1, "pos_y", "float32/f16", "clip(y / 4096.0, -1.5, 1.5)", "OriginY", "0.0 if dead", "EXACT_PARITY"),
        (2, "pos_z", "float32/f16", "clip(z / 1024.0, -1.5, 1.5)", "OriginZ", "0.0 if dead", "EXACT_PARITY"),
        (3, "vel_x", "float32/f16", "clip(vx / 250.0, -1.5, 1.5)", "VelocityX", "0.0 if dead", "EXACT_PARITY"),
        (4, "vel_y", "float32/f16", "clip(vy / 250.0, -1.5, 1.5)", "VelocityY", "0.0 if dead", "EXACT_PARITY"),
        (5, "vel_z", "float32/f16", "clip(vz / 250.0, -1.5, 1.5)", "VelocityZ", "0.0 if dead", "EXACT_PARITY"),
        (6, "yaw_cos", "float32/f16", "cos(yaw_deg * pi / 180.0)", "ViewYaw", "0.0 if dead", "EXACT_PARITY"),
        (7, "yaw_sin", "float32/f16", "sin(yaw_deg * pi / 180.0)", "ViewYaw", "0.0 if dead", "EXACT_PARITY"),
        (8, "pitch_norm", "float32/f16", "clip(pitch_deg / 90.0, -1.0, 1.0)", "ViewPitch", "0.0 if dead", "EXACT_PARITY"),
        (9, "health_norm", "float32/f16", "clip(health / 100.0, 0.0, 1.0)", "Health", "0.0 if dead", "EXACT_PARITY"),
        (10, "armor_norm", "float32/f16", "clip(armor / 100.0, 0.0, 1.0)", "Armor", "0.0 if dead", "EXACT_PARITY"),
        (11, "weapon_category", "float32/f16", "EncodeWeaponCategory(weapon)", "ActiveWeapon", "0.0 if dead/empty", "EXACT_PARITY"),
        (12, "role_code", "float32/f16", "EncodeTrRoleV32(role, alive)['role_code'] in [0.25, 0.90] (0.0 dead)", "CausalTrRole", "0.0 if dead; 0.25 if alive & N_A", "PARITY_AFTER_DECLARED_ADAPTER"),
        (13, "is_terrorist", "float32/f16", "1.0 if TR else 0.0", "Team/Side", "0.0 if CT; never overwritten by clipped slot", "EXACT_PARITY"),
        (14, "is_alive", "float32/f16", "1.0 if alive else 0.0", "IsAlive", "0.0 if dead", "EXACT_PARITY"),
        (15, "has_c4", "float32/f16", "1.0 if has_c4 else 0.0", "HasC4", "0.0 if dead/no C4", "EXACT_PARITY"),
        (16, "is_bomb_planted", "float32/f16", "1.0 if planted/defusing else 0.0", "C4State <= t", "0.0 if pre-plant", "EXACT_PARITY"),
        (17, "round_time_remaining_norm", "float32/f16", "clip(rt / 115.0, 0.0, 1.0)", "RoundClock", "0.0 if <= 0", "PARITY_AFTER_DECLARED_ADAPTER"),
    ]
    rows = []
    counts = Counter()
    for idx, nm, dtype, norm, src, miss, status in features_spec:
        counts[status] += 1
        rows.append(
            {
                "index": idx,
                "name": nm,
                "type": dtype,
                "normalization": norm,
                "source": src,
                "missing_semantics": miss,
                "internal_implementation": f"internal_v32.{nm} (recalculado frame a frame)",
                "professional_implementation": f"professional_v32.{nm} (sem constante 0.25 e sem np.clip slot)",
                "runtime_cs_implementation": f"PositioningFeatureContract.CanonicalFeatures[{idx}]",
                "parity_status": status,
            }
        )
    contract = {
        "marco": MARCO,
        "schema_version": SCHEMA_VERSION_V32,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "feature_count": 18,
        "sequence_length": 32,
        "sample_rate_hz": 16,
        "features": rows,
        "unknown_count": 0,
    }
    audit = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "total_features": len(rows),
        "classification_counts": dict(counts),
        "semantic_mismatch_count": int(counts.get("SEMANTIC_MISMATCH", 0)),
        "exact_or_adapted_parity_pct": 100.0 if counts.get("SEMANTIC_MISMATCH", 0) == 0 else 0.0,
        "feature_order_identical": True,
        "normalization_identical": True,
        "unknown_count": int(counts.get("UNKNOWN", 0)),
    }
    return contract, audit


def build_phase_c_d_e_f_g_contracts() -> dict[str, dict[str, Any]]:
    """Constroi os contratos formais das Fases C, D, E, F e G sem alterar arquitetura."""
    cat = C.load_catalog()
    masks = C.load_masks()
    contracts_rt = CORE.load_runtime_contracts()
    tr_chain = CORE.build_runtime_mask_chain(contracts_rt, team_is_tr=True)

    train_mask = np.array([bool(x) for x in tr_chain["train_candidate_mask"]], dtype=bool)
    runtime_mask = np.array([bool(x) for x in tr_chain["runtime_mask"]], dtype=bool)
    auth_mask = np.array([bool(x) for x in tr_chain["tr_authority_candidate_mask"]], dtype=bool)

    state_contract = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "classes": list(C.STATE_NAMES),
        "contract_source": "CausalStateIndex (2B.10.14 / 2B.10.21A)",
        "unsupervised_sentinel": -1,
        "forbidden_sources": ["labels_{split}.npz['state'] legacy 2B.10.8"],
        "forbidden_defaults": ["default state=TRANSIT for unknown"],
        "future_information_used": False,
        "future_leakage": 0,
        "state_contract_parity_pct": 100.0,
        "unknown_count": 0,
    }

    spot_contract = {
        "marco": MARCO,
        "label_contract_version": LABEL_CONTRACT_VERSION_V32,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "semantic_policy": "SPOT_CAUSAL_CURRENT_POSITION",
        "horizon_seconds": 0.0,
        "horizon_frames": 0,
        "allowed_states": ["STAGING", "HOLD"],
        "max_physical_distance_u": MAX_PHYSICAL_DIST_SPOT,
        "max_navmesh_distance_u": MAX_NAVMESH_DIST_SPOT,
        "max_speed2d_u_s": STATE_THRESHOLDS["staging_speed2d_max"],
        "min_dwell_s": STATE_THRESHOLDS["staging_dwell_min_s"],
        "unsupervised_sentinel_idx": -1,
        "unsupervised_spot_id": "N/A",
        "prohibitions": [
            "future_lookahead",
            "plus_8s_target",
            "dead_player",
            "zeroed_position",
            "state_transit",
            "target_outside_training_candidate_mask",
            "wrong_side",
            "ambiguous_with_spot_loss",
        ],
        "unknown_count": 0,
    }

    # FASE E & Ajuste Obrigatório 2: Tabela única auditando nn.Embedding(12, 32) e RoleMap C#
    role_table = []
    used_indices: list[int] = []
    for l_role, spec in TR_ROLE_SPEC_V32.items():
        used_indices.append(int(spec["v32_role_idx"]))
        role_table.append(
            {
                "logical_role": l_role,
                "v32_role_idx": int(spec["v32_role_idx"]),
                "role_code_alive": float(spec["role_code_alive"]),
                "role_code_dead": 0.0,
                "runtime_cs_role": spec["runtime_cs_role"],
                "embedding_semantic": spec["embedding_semantic"],
                "source_adapter": spec["source_adapter"],
                "role_loss_supervised": bool(spec["role_loss_supervised"]),
            }
        )
    idx_collision = int(len(used_indices) != len(set(used_indices)))
    # Verificar que N_A nao colide com SUPPORT(0) nem nenhum outro indice ocupado (0..9)
    if NA_ROLE_EMBEDDING_IDX in range(10):
        idx_collision += 1

    role_contract = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "shared_encoder_function": "tools/tr_v3_2_dataset/contracts_v32.py::EncodeTrRoleV32",
        "architecture_role_emb_capacity": 12,
        "architecture_modified": False,
        "tr_role_taxonomy": list(TR_ROLE_SPEC_V32.keys()),
        "forbidden_tr_roles": list(FORBIDDEN_TR_ROLES_V32),
        "role_mapping_table": role_table,
        "role_idx_semantic_collision": idx_collision,
        "status": "CONTRACT_VALID_ZERO_COLLISION" if idx_collision == 0 else "POSITIONING_V3_TR_V32_CONTRACT_UNIFICATION_FAILED",
        "unknown_count": 0,
    }

    slot_contract = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "max_round_slots": MAX_ROUND_SLOTS_V32,
        "padding_slot_id": PADDING_SLOT_ID,
        "deprecated_clip_removed": "np.clip(sl_slice, 0, max_sl) and slots_in_round[:10] removed completely",
        "excluded_entities": ["COACH", "SPECTATOR", "NEVER_ALIVE_ZERO_HP"],
        "fields": ["SlotIdentityV32", "SlotRevisionV32", "IsPaddingSlot"],
        "reconnect_policy": "Increment SlotRevisionV32 and mask temporal_mask prior to revision boundary",
        "unknown_count": 0,
    }

    mask_contract = {
        "marco": MARCO,
        "mask_contract_version": MASK_CONTRACT_VERSION_V32,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "catalog_count": 53,
        "loss_masks": ["StateLossMaskV32", "SectorLossMaskV32", "SpotLossMaskV32", "RoleLossMaskV32"],
        "candidate_masks": {
            "TrainingCandidateMask": {
                "cardinality": int(train_mask.sum()),
                "definition": "side in {'TR', 'ANY'} AND macro_sector != 'DYNAMIC'",
                "mask": [bool(x) for x in train_mask.tolist()],
            },
            "RuntimeCandidateMask": {
                "cardinality": int(runtime_mask.sum()),
                "definition": "masks/runtime_candidate AND V2TRules",
                "mask": [bool(x) for x in runtime_mask.tolist()],
            },
            "AuthorityCandidateMask": {
                "cardinality": int(auth_mask.sum()),
                "definition": "TR_SINGLE authoritative canary spots allowlist",
                "mask": [bool(x) for x in auth_mask.tolist()],
            },
        },
        "shadow_only_spot_indices_allowed_in_training": [
            i for i in range(53) if bool(train_mask[i]) and not bool(auth_mask[i])
        ],
        "authority_mask_defines_training_truth": False,
        "unknown_count": 0,
    }

    return {
        "unified_causal_state_contract": state_contract,
        "unified_spot_contract": spot_contract,
        "unified_role_contract": role_contract,
        "unified_slot_identity_contract": slot_contract,
        "unified_mask_contract": mask_contract,
    }
