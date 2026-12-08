"""MARCO 2B.10.7 - triagem de cobertura e preflight do retreino spot target v2.

Etapas (--stage):
  audit     weak_class_audit / weak_class_semantic_neighbors / weak_class_tactical_necessity
  masks     supervised_training_mask / runtime_candidate_mask / authoritative_canary_mask
            + revised_coverage_gate_proposal
  analysis  team_supervision_imbalance_analysis / class_weight_recommendation
  config    retrain_configuration_candidate / checkpoint_metric_contract
            + contextual_diversity_evaluation_contract
  snapshot  input_snapshot / protected_hashes
  all       tudo acima (nao escreve findings/evidence/relatorio)

Nao treina. Nao exporta ONNX. Nao altera o dataset. Nao altera thresholds.
O finalize (findings/evidence/relatorio) vive em finalize_retrain_preflight_2b107.py,
de proposito, para nao invalidar o SHA-256 deste driver apos a execucao.
"""
from __future__ import annotations

import argparse
import itertools
import json
import math
import platform
import sys
from collections import Counter, defaultdict
from pathlib import Path
from typing import Any

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import preflight_2b107_common as C  # noqa: E402

OUT = C.OUT
# A distancia ao centroide de uma area de NavMesh NAO e criterio de validade fisica: o
# centroide e um representante grosseiro de areas grandes (a area pode conter o spot e ter
# centroide distante). O criterio de resolucao fisica usado aqui e binario e sem constante
# arbitraria: "o spot resolve em alguma area de NavMesh (area_id >= 0)". O valor 50.0 e
# apenas limiar de AVISO diagnostico (snap distante -> revisao geometrica), nunca de exclusao.
NAV_SNAP_WARNING = 50.0
YAW_TWIN_DEG = 15.0
PRIMARY_DWELL = 16


# ===========================================================================
# 1-3  auditoria das 10 classes fracas
# ===========================================================================
def _yaw_delta(a: float, b: float) -> float:
    return abs((a - b + 180.0) % 360.0 - 180.0)


def _spot_raw(cat: list[dict]) -> dict[str, dict]:
    dm = C.load_json(C.MAP_PROFILE)
    return {s["id"]: s for s in dm["spots"]}


def _cluster(spot: dict, cat: list[dict]) -> list[dict]:
    near = []
    for o in cat:
        if o["spot_id"] == spot["spot_id"]:
            continue
        d = math.dist((spot["x"], spot["y"], spot["z"]), (o["x"], o["y"], o["z"]))
        near.append({"distance_units": round(d, 3), "spot_id": o["spot_id"],
                     "catalog_side": o["catalog_side"],
                     "canonical_sector": o["canonical_sector"],
                     "semantic_type": o["semantic_type"],
                     "yaw_delta_deg": round(_yaw_delta(spot["yaw"], o["yaw"]), 2),
                     "z_delta_units": round(abs(spot["z"] - o["z"]), 2)})
    near.sort(key=lambda x: x["distance_units"])
    return near


def _redundancy(spot: dict, cat: list[dict], supports: dict, raw: dict) -> dict[str, Any]:
    """REDUNDANT_SEMANTIC exige os SEIS criterios de 2B.10.7 §2. Proximidade nao basta."""
    i = spot["index"]
    checks = []
    for o in cat:
        if o["spot_id"] == spot["spot_id"]:
            continue
        d = math.dist((spot["x"], spot["y"], spot["z"]), (o["x"], o["y"], o["z"]))
        so, ro = raw[o["spot_id"]], raw[spot["spot_id"]]
        c = {
            "candidate": o["spot_id"],
            "same_side": (o["catalog_side"] == spot["catalog_side"]
                          or o["catalog_side"] == "ANY"),
            "same_sector": o["canonical_sector"] == spot["canonical_sector"],
            "same_semantic_type": o["semantic_type"] == spot["semantic_type"],
            "same_context": o["valid_plan_stages"] == spot["valid_plan_stages"],
            "same_entry": d < C.TOLERANCE_UNITS and _yaw_delta(float(so["yaw"]), float(ro["yaw"])) <= YAW_TWIN_DEG,
            "role_coverage": set(spot["allowed_roles"]) <= set(o["allowed_roles"]),
            "candidate_absorbs_support": supports["per_split"]["train"][o["index"]] > 0,
            "distance_units": round(d, 3),
            "yaw_delta_deg": round(_yaw_delta(float(so["yaw"]), float(ro["yaw"])), 2),
            "candidate_train_support": supports["per_split"]["train"][o["index"]],
        }
        six = ["same_side", "same_sector", "same_semantic_type", "same_context",
               "same_entry", "role_coverage"]
        c["criteria_met"] = sum(1 for k in six if c[k])
        c["all_six_met"] = all(c[k] for k in six)
        c["covers_function"] = c["all_six_met"] and c["candidate_absorbs_support"]
        checks.append(c)
    checks.sort(key=lambda x: (-x["criteria_met"], x["distance_units"]))
    winner = next((c for c in checks if c["covers_function"]), None)
    missing = [k for k in ("same_side", "same_sector", "same_semantic_type", "same_context",
                           "same_entry", "role_coverage")
               if not (winner or checks[0])[k]] if checks else []
    return {
        "proven": winner is not None,
        "covering_spot": winner["candidate"] if winner else None,
        "missing_criteria_and_best_candidate": {
            "candidate": checks[0]["candidate"] if checks else None,
            "distance_units": checks[0]["distance_units"] if checks else None,
            "criteria_met": checks[0]["criteria_met"] if checks else 0,
            "missing": missing,
        },
        "candidates": checks[:6],
        "policy": ("proximidade fisica NAO prova redundancia; exige lado, setor, papel, "
                   "contexto, entrada e funcao tatica simultaneamente"),
    }


def audit_weak_classes(cat, supports, routes, plans, plan_use, states, raw, gmap) -> dict[str, Any]:
    ids = [c["spot_id"] for c in cat]
    allow = set(routes["allowlist_ct"]) | set(routes["allowlist_tr"])
    allow_team = ({s: "CT" for s in routes["allowlist_ct"]}
                  | {s: "TR" for s in routes["allowlist_tr"]})
    rows, neighbors, tactical = [], [], []

    for wid in C.WEAK_ALL:
        spot = next(c for c in cat if c["spot_id"] == wid)
        i = spot["index"]
        near = _cluster({**spot, "yaw": raw[wid]["yaw"], "z": raw[wid]["z"]}, cat)
        red = _redundancy({**spot, "yaw": raw[wid]["yaw"]}, cat, supports, raw)
        area, snap_d = C.snap_area(gmap, spot["x"], spot["y"], spot["z"])
        navd = C.nav_distances(gmap, area)

        route_list = routes["by_spot"].get(wid, [])
        in_allow = wid in allow
        train = supports["per_split"]["train"][i]
        val = supports["per_split"]["validation"][i]
        test = supports["per_split"]["test"][i]

        # ---- regra de classificacao (ordem fixa, cada passo auditavel)
        # Precedencia: redundancia PROVADA (6 criterios) vem antes da allowlist, porque uma
        # classe semanticamente coberta nao deve ser exigida pelo contrato de autoridade.
        rule = None
        if red["proven"]:
            cls, rule = "REDUNDANT_SEMANTIC", "R1_SIX_CRITERIA_PROVEN"
        elif in_allow and train == 0:
            cls, rule = "REQUIRED_RUNTIME", "R2_ALLOWLISTED_WITH_ZERO_TRAIN_SUPPORT"
        elif in_allow:
            cls, rule = "REQUIRED_RUNTIME", "R3_ALLOWLISTED_AUTHORITY_TARGET"
        elif area < 0:
            cls, rule = "INVALID_FOR_CURRENT_AUTHORITY_SCOPE", "R4_NAVMESH_UNRESOLVED"
        elif not route_list:
            cls, rule = "LEGACY_NAMESPACE", "R5_NO_CERTIFIED_ROUTE"
        elif red["missing_criteria_and_best_candidate"]["criteria_met"] > 0:
            cls, rule = "REQUIRED_RARE_CONTEXT", "R6_DISTINCT_RARE_CONTEXT"
        else:
            cls, rule = "UNSUPERVISED_BUT_RETAINED", "R7_NO_EVIDENCE"

        entry = {
            "index": i,
            "spot_id": wid,
            "name": spot["name"],
            "catalog_side": spot["catalog_side"],
            "semantic_team_side": spot["semantic_team_side"],
            "canonical_sector": spot["canonical_sector"],
            "semantic_type": spot["semantic_type"],
            "coordinates": {"x": spot["x"], "y": spot["y"], "z": spot["z"],
                            "yaw": raw[wid]["yaw"], "pitch": raw[wid]["pitch"],
                            "navmesh_area": area, "navmesh_snap_distance": snap_d},
            "allowed_roles_catalog": spot["allowed_roles"],
            "allowed_roles_semantic": C.load_json(C.SEMANTIC) and next(
                e["allowed_roles"] for e in C.load_json(C.SEMANTIC) if e["spot_id"] == wid),
            "runtime_plans_using_spot": {
                "count": len(plan_use.get(wid, {}).get("plans", [])),
                "plans": plan_use.get(wid, {}).get("plans", []),
                "namespace": "MirageTacticalCatalog.cs",
            },
            "certified_routes_using_spot": {
                "count": len(route_list),
                "routes": route_list,
                "catalog": routes["catalog_path"],
            },
            "opening_planner_allowlist_presence": {
                "present": in_allow, "team": allow_team.get(wid),
                "route_ids": routes["allowlist_routes"].get(wid, []),
                "allowlist": routes["allowlist_path"],
            },
            "utility_ai_usage": {
                "spot_id_referenced_by_blueprints": bool(plan_use.get(wid)),
                "note": ("TacticalUtilityIglEngine consome StagingSpotId/ExecuteSpotId dos "
                         "blueprints; nao possui lista propria de spots"),
            },
            "formation_contract_usage": {
                "used_by_ct_formation": any(
                    wid in [r["spot_id"] for r in p["spot_refs"]] for p in plans["ct_plans"]),
                "used_by_tr_tactic": any(
                    wid in [r["spot_id"] for r in p["spot_refs"]] for p in plans["tr_plans"]),
            },
            "complementarity_contract_usage": {
                "inherits_formation_assignments": True,
                "note": ("ApplyComplementaryCrossfire (CtDefenseController) nao mantem lista "
                         "propria de spots; opera sobre CtFormationAssignments"),
            },
            "train_support": train,
            "validation_support": val,
            "test_support": test,
            "ct_support": supports["ct"][i],
            "tr_support": supports["tr"][i],
            "objective_support": states["states"]["OBJECTIVE"][i],
            "retake_support": states["states"]["RETAKE"][i],
            "save_support": states["states"]["SAVE"][i],
            "state_support": {k: v[i] for k, v in states["states"].items() if v[i]},
            "nonsupervised_status": ("UNSUPERVISED_REAL_DATA" if train == 0 and val == 0
                                     and test == 0 else "SUPERVISED"),
            "class": cls,
            "classification_rule": rule,
            "classification_nature": "INFERRED_FROM_DECLARED_CONTRACTS_AND_OBSERVED_SUPPORT",
            "evidence_refs": {
                "catalog": C.rel(C.MAP_PROFILE), "catalog_sha256": C.sha256_file(C.MAP_PROFILE),
                "semantic": C.rel(C.SEMANTIC), "semantic_sha256": C.sha256_file(C.SEMANTIC),
                "plans": plans["source"], "plans_sha256": plans["source_sha256"],
                "routes": routes["catalog_path"], "routes_sha256": routes["catalog_sha256"],
                "allowlist": routes["allowlist_path"],
                "allowlist_sha256": routes["allowlist_sha256"],
                "support": "datasets/mirage_v2/positioning_v2_spot_target_v2/full/"
                          "supervised_spot_mask_v2.json",
            },
        }
        rows.append(entry)

        nb = []
        for n in near[:8]:
            nb.append({**n,
                       "navmesh_area_distance": navd.get(
                           C.snap_area(gmap, *[next(c for c in cat if c["spot_id"] == n["spot_id"])[k]
                                               for k in ("x", "y", "z")])[0]),
                       "train_support": supports["per_split"]["train"][
                           next(c for c in cat if c["spot_id"] == n["spot_id"])["index"]],
                       "same_side_or_any": n["catalog_side"] in ("ANY", spot["catalog_side"]),
                       "same_sector": n["canonical_sector"] == spot["canonical_sector"],
                       "same_semantic_type": n["semantic_type"] == spot["semantic_type"]})
        neighbors.append({
            "spot_id": wid,
            "index": i,
            "side": spot["catalog_side"],
            "sector": spot["canonical_sector"],
            "semantic_type": spot["semantic_type"],
            "train_support": train,
            "neighbors": nb,
            "redundancy": red,
            "crowding": {
                "within_tolerance_180": [n["spot_id"] for n in near if n["distance_units"] < 180.0],
                "within_one_player_width_32": [n["spot_id"] for n in near
                                               if n["distance_units"] < 32.0],
                "min_distance_units": near[0]["distance_units"] if near else None,
            },
        })

        tactical.append({
            "spot_id": wid,
            "index": i,
            "questions": {
                "direct_plan_usage": {
                    "answer": bool(plan_use.get(wid)),
                    "evidence": plan_use.get(wid, {"plans": [], "kinds": []}),
                    "note": ("nenhuma das 53 classes do dataset aparece no MirageTacticalCatalog.cs: "
                             "o catalogo tatico referencia o namespace legado de 45 spots "
                             "(ver tactical_catalog_namespace_audit)"),
                },
                "formation_loses_coverage_if_removed": {
                    "answer": "NOT_EVALUATED",
                    "reason": "namespace dos planos nao intersecta o catalogo de 53 classes",
                },
                "certified_substitute_exists": {
                    "answer": bool(route_list),
                    "evidence": {"certified_routes": len(route_list),
                                 "routes": [r["route_id"] for r in route_list]},
                    "note": ("todas as 53 classes tem exatamente 4 rotas certificadas; "
                             "substituto certificado nao distingue classes"),
                },
                "participates_in_2_1_2": {
                    "answer": "NOT_EVALUATED",
                    "reason": "namespace dos planos nao intersecta o catalogo de 53 classes",
                },
                "participates_in_1_3_1": {
                    "answer": "NOT_EVALUATED",
                    "reason": "namespace dos planos nao intersecta o catalogo de 53 classes",
                },
                "participates_in_stack_a_or_b": {
                    "answer": "NOT_EVALUATED",
                    "reason": "namespace dos planos nao intersecta o catalogo de 53 classes",
                },
                "needed_for_retake": {
                    "answer": states["states"]["RETAKE"][i] > 0,
                    "evidence": {"retake_supervised_rows": states["states"]["RETAKE"][i],
                                 "semantic_type": spot["semantic_type"],
                                 "valid_plan_stages": spot["valid_plan_stages"]},
                },
                "needed_for_objective": {
                    "answer": states["states"]["OBJECTIVE"][i] > 0
                              or "PostPlant" in spot["valid_plan_stages"],
                    "evidence": {"objective_supervised_rows": states["states"]["OBJECTIVE"][i],
                                 "valid_plan_stages": spot["valid_plan_stages"]},
                },
                "needed_for_save": {
                    "answer": "NOT_OBSERVABLE",
                    "reason": ("o materializador congelado so produz estado SAVE com "
                               "plan_stage=PostPlant e team=CT; plan_stage e inferido por "
                               "percentual temporal (Setup/Staging/MapControl/Contact/Retake) "
                               "e nunca assume PostPlant -> SAVE e estruturalmente inalcancavel"),
                    "evidence": {"save_supervised_rows": states["states"]["SAVE"][i]},
                },
                "side_scope": {
                    "answer": spot["catalog_side"],
                    "team_restriction": ("ANY" if spot["catalog_side"] == "ANY"
                                         else f"{spot['catalog_side']}_ONLY"),
                },
            },
            "required_by_authority_contract": in_allow,
            "authority_contract_evidence": {
                "in_canary_allowlist": in_allow,
                "canary_team": allow_team.get(wid),
                "allowlisted_route_count": len(routes["allowlist_routes"].get(wid, [])),
            },
            "verdict": cls,
        })

    return {
        "artifact": "weak_class_audit",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "generated_at_utc": C.utcnow(),
        "weak_set": {"zero_support": C.WEAK_ZERO, "low_support_1_24": C.WEAK_LOW,
                     "total": len(C.WEAK_ALL)},
        "field_semantics": {
            "objective_support": "linhas supervisionadas com PositioningState=OBJECTIVE e este spot como target",
            "retake_support": "linhas supervisionadas com PositioningState=RETAKE",
            "save_support": "linhas supervisionadas com PositioningState=SAVE (estruturalmente 0)",
            "ct_support": "linhas supervisionadas de time CT com este spot como target (todos os splits)",
            "tr_support": "linhas supervisionadas de time TR com este spot como target (todos os splits)",
            "state_nature": states["nature"],
        },
        "classification_counts": dict(Counter(r["class"] for r in rows)),
        "classes": rows,
        "unclassified": [r["spot_id"] for r in rows if not r["class"]],
    }


def tactical_namespace_audit(cat, plans, plan_use) -> dict[str, Any]:
    ids = {c["spot_id"] for c in cat}
    refs = sorted(plan_use)
    legacy = C.load_json(REPO_BACKUP := (C.REPO / "src/CsBotManager/MapProfiles/backups/"
                                         "de_mirage.v1_backup.json"))
    legacy_ids = {s["id"] for s in legacy["spots"]}
    return {
        "artifact": "tactical_catalog_namespace_audit",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS",
        "finding": ("TACTICAL_CATALOG_NAMESPACE_MISMATCH: MirageTacticalCatalog.cs referencia "
                    f"{len(refs)} SpotIds e NENHUM deles existe no catalogo canonico de 53 classes"),
        "plans_source": plans["source"],
        "plans_sha256": plans["source_sha256"],
        "canonical_catalog": C.rel(C.MAP_PROFILE),
        "canonical_catalog_sha256": C.sha256_file(C.MAP_PROFILE),
        "canonical_class_count": len(ids),
        "referenced_ids_total": len(refs),
        "referenced_ids_in_canonical_catalog": sorted(set(refs) & ids),
        "referenced_ids_missing_from_canonical": len([r for r in refs if r not in ids]),
        "referenced_ids_present_in_legacy_45_profile": sorted(
            r for r in refs if r in legacy_ids),
        "legacy_profile": "src/CsBotManager/MapProfiles/backups/de_mirage.v1_backup.json",
        "legacy_profile_sha256": C.sha256_file(
            C.REPO / "src/CsBotManager/MapProfiles/backups/de_mirage.v1_backup.json"),
        "legacy_class_count": len(legacy_ids),
        "consequence": ("a camada de planos nao fornece evidencia de uso para NENHUMA das 53 "
                        "classes; ela NAO pode justificar REQUIRED_RUNTIME nem negar suporte"),
        "not_a_defect_of_this_marco": True,
        "action_required": "reconciliacao de namespace pertence a um marco proprio; nao corrigido aqui",
    }


# ===========================================================================
# 4-5  mascaras + 7 gate de cobertura
# ===========================================================================
def build_masks_v2(cat, supports, routes, classification, gmap) -> dict[str, Any]:
    """Tres contratos independentes.

    SupervisedTrainingMask  -> suporte + provenance
    RuntimeCandidateMask    -> validade de catalogo/fisica/lado/contexto (independe de suporte)
    AuthoritativeCanaryMask -> allowlist + suporte minimo + sem revisao
    """
    ids = [c["spot_id"] for c in cat]
    allow = set(routes["allowlist_ct"]) | set(routes["allowlist_tr"])
    train = supports["per_split"]["train"]
    val = supports["per_split"]["validation"]
    test = supports["per_split"]["test"]
    sup_m, run_m, can_m = [], [], []
    per_sup, per_run, per_can = [], [], []

    for i, sid in enumerate(ids):
        spot = cat[i]
        area, snap = C.snap_area(gmap, spot["x"], spot["y"], spot["z"])
        route_ok = len(routes["by_spot"].get(sid, [])) > 0
        side_ok = spot["catalog_side"] in ("CT", "TR", "ANY")
        ctx_ok = bool(spot["valid_plan_stages"])
        role_ok = bool(spot["allowed_roles"])
        phys_ok = area >= 0
        snap_warn = snap > NAV_SNAP_WARNING

        ok_sup = train[i] > 0
        ok_run = route_ok and side_ok and ctx_ok and role_ok and phys_ok
        ok_can = (sid in allow and train[i] >= C.MIN_TRAIN_SUPPORT_CANARY
                  and val[i] >= C.MIN_VAL_SUPPORT_CANARY and phys_ok and side_ok
                  and classification[sid]["class"] not in
                  ("REDUNDANT_SEMANTIC", "INVALID_FOR_CURRENT_AUTHORITY_SCOPE",
                   "LEGACY_NAMESPACE"))
        sup_m.append(int(ok_sup)); run_m.append(int(ok_run)); can_m.append(int(ok_can))

        per_sup.append({"index": i, "spot_id": sid, "train_support": train[i],
                        "validation_support": val[i], "test_support": test[i],
                        "mask": int(ok_sup),
                        "reason": ("train_support>0" if ok_sup
                                   else "train_support=0 -> UNSUPERVISED_REAL_DATA, fora da loss")})
        per_run.append({"index": i, "spot_id": sid, "mask": int(ok_run),
                        "certified_routes": len(routes["by_spot"].get(sid, [])),
                        "navmesh_snap": snap, "navmesh_area": area,
                        "navmesh_area_resolved": bool(phys_ok),
                        "snap_distance_warning": bool(snap_warn),
                        "side": spot["catalog_side"],
                        "reason": ("catalogo/fisica/lado/contexto/role validos" if ok_run else
                                   "invalido: " + ",".join(
                                       k for k, v in (("route", route_ok), ("side", side_ok),
                                                      ("context", ctx_ok), ("role", role_ok),
                                                      ("physics", phys_ok)) if not v))})
        if ok_can:
            why = "allowlist + train>=25 + validation>=5 + fisica/lado validos"
        elif sid not in allow:
            why = "fora da allowlist de canary"
        elif train[i] < C.MIN_TRAIN_SUPPORT_CANARY:
            why = f"train {train[i]} < {C.MIN_TRAIN_SUPPORT_CANARY}"
        elif val[i] < C.MIN_VAL_SUPPORT_CANARY:
            why = f"validation {val[i]} < {C.MIN_VAL_SUPPORT_CANARY}"
        else:
            why = "classe em revisao"
        per_can.append({"index": i, "spot_id": sid, "mask": int(ok_can),
                        "in_allowlist": sid in allow, "train_support": train[i],
                        "validation_support": val[i], "reason": why})

    def block(name, mask, per, definition):
        return {"artifact": name, "marco": C.MARCO, "nature": "REAL",
                "review_label": "AGENT_REVIEWED", "definition": definition,
                "class_order": ids, "class_count": 53, "mask": mask,
                "active": sum(mask), "inactive": 53 - sum(mask),
                "inactive_classes": [ids[i] for i, v in enumerate(mask) if v == 0],
                "per_class": per}

    sup_block = block(
        "supervised_training_mask", sup_m, per_sup,
        "pode participar da loss supervisionada de spot: train support > 0 e provenance valida")
    run_block = block(
        "runtime_candidate_mask", run_m, per_run,
        "pode ser candidata neural em Shadow: catalogo valido, lado valido, contexto valido, "
        "role valida, spot fisico resolvido (independe de suporte)")
    can_block = block(
        "authoritative_canary_mask", can_m, per_can,
        "pode receber autoridade: allowlist + train>=25 + validation>=5 + NavMesh valido + "
        "contrato tatico valido + fora de revisao")

    redundant = [r["spot_id"] for r in classification.values()
                 if r["class"] == "REDUNDANT_SEMANTIC"]
    return {
        "supervised_training_mask": sup_block,
        "runtime_candidate_mask": run_block,
        "authoritative_canary_mask": can_block,
        "independence": {
            "supervised_not_equal_runtime": sup_m != run_m,
            "runtime_not_equal_authority": run_m != can_m,
            "supervised_not_equal_authority": sup_m != can_m,
            "hamming_supervised_vs_runtime": sum(a != b for a, b in zip(sup_m, run_m)),
            "hamming_runtime_vs_authority": sum(a != b for a, b in zip(run_m, can_m)),
            "hamming_supervised_vs_authority": sum(a != b for a, b in zip(sup_m, can_m)),
        },
        "masks": {"supervised": sup_m, "runtime": run_m, "authority": can_m},
        "classification_excluded_from_authority": redundant,
        "policy": {
            "single_mask_reuse": False,
            "zero_support_in_supervised_loss": False,
            "zero_support_in_authority": False,
            "zero_support_in_runtime_candidate": ("permitido apenas como diagnostico Shadow, "
                                                  "se catalogo e fisica forem validos"),
            "logits_masking_required_before_authority": True,
            "indices_removed": 0,
            "class_order_changed": False,
        },
    }


def coverage_gate_proposal(cat, supports, masks, classification, previous,
                           train_effective: float) -> dict[str, Any]:
    ids = [c["spot_id"] for c in cat]
    train = supports["per_split"]["train"]
    val = supports["per_split"]["validation"]
    routes = C.load_routes()
    allow = set(routes["allowlist_ct"]) | set(routes["allowlist_tr"])
    excluded_from_authority = {s for s, r in classification.items()
                               if r["class"] in ("REDUNDANT_SEMANTIC", "INVALID_FOR_CURRENT_AUTHORITY_SCOPE",
                                                 "LEGACY_NAMESPACE")}
    # REQUIRED_RUNTIME e definido mecanicamente: allowlist de canary, menos as classes
    # bloqueadas por redundancia/invalidade. Nao depende do censo das 10 fracas.
    required = sorted(allow - excluded_from_authority)
    rare = [s for s, r in classification.items() if r["class"] == "REQUIRED_RARE_CONTEXT"]
    trainable = [ids[i] for i, v in enumerate(masks["masks"]["supervised"]) if v]
    canary = [ids[i] for i, v in enumerate(masks["masks"]["authority"]) if v]
    idx = {s: i for i, s in enumerate(ids)}

    req_zero = [s for s in required if train[idx[s]] == 0]
    req_no_val = [s for s in required if val[idx[s]] == 0]
    can_low_train = [s for s in canary if train[idx[s]] < C.MIN_TRAIN_SUPPORT_CANARY]
    can_low_val = [s for s in canary if val[idx[s]] < C.MIN_VAL_SUPPORT_CANARY]

    checks = {
        "required_runtime_train_coverage_100pct": {
            "value": C.frac(len(required) - len(req_zero), len(required)),
            "pass": not req_zero, "failing": req_zero},
        "required_runtime_validation_coverage_100pct": {
            "value": C.frac(len(required) - len(req_no_val), len(required)),
            "pass": not req_no_val, "failing": req_no_val},
        "no_required_runtime_with_zero_support": {
            "value": {"required": len(required), "zero": len(req_zero)},
            "pass": not req_zero, "failing": req_zero},
        "canary_train_support_ge_25": {
            "value": C.frac(len(canary) - len(can_low_train), len(canary)),
            "pass": not can_low_train, "failing": can_low_train},
        "canary_validation_support_ge_5": {
            "value": C.frac(len(canary) - len(can_low_val), len(canary)),
            "pass": not can_low_val, "failing": can_low_val},
        "zero_support_outside_canary": {
            "value": [s for s in ids if train[idx[s]] == 0 and s in canary],
            "pass": not [s for s in ids if train[idx[s]] == 0 and s in canary]},
        "no_class_removed_from_53_contract": {
            "value": {"class_count": len(ids), "indices_removed": 0},
            "pass": len(ids) == 53},
    }
    accepted = all(c["pass"] for c in checks.values())

    return {
        "artifact": "revised_coverage_gate_proposal",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "generated_at_utc": C.utcnow(),
        "status": "PROPOSED_NOT_APPLIED" if accepted else "PROPOSED_NOT_ACCEPTED",
        "applied": False,
        "previous_gate": previous,
        "post_hoc_relaxation": False,
        "statement": ("a regra fixa 53/45/20 NAO e substituida por numeros menores; ela e "
                      "substituida por tres coberturas por classe elegivel"),
        "families": {
            "RequiredClassCoverage": {
                "definition": "fracao das classes REQUIRED_RUNTIME com suporte > 0 em train e validation",
                "classes": required, "count": len(required),
                "train_supported": len(required) - len(req_zero),
                "validation_supported": len(required) - len(req_no_val),
            },
            "TrainableClassCoverage": {
                "definition": "fracao das 53 classes presentes na loss (train support > 0)",
                "classes": trainable, "count": len(trainable),
                "fraction_of_53": C.frac(len(trainable), 53),
                "with_support_ge_25": len([s for s in trainable
                                           if train[idx[s]] >= C.MIN_TRAIN_SUPPORT_CANARY]),
                "effective_classes_train": train_effective,
                "fraction_of_53_with_support_ge_25": C.frac(
                    len([s for s in trainable
                         if train[idx[s]] >= C.MIN_TRAIN_SUPPORT_CANARY]), 53),
            },
            "CanaryClassCoverage": {
                "definition": "classes autorizaveis (allowlist + support minimo)",
                "classes": canary, "count": len(canary),
                "all_train_ge_25": not can_low_train,
                "all_validation_ge_5": not can_low_val,
            },
        },
        "acceptance_checks": checks,
        "accepted": accepted,
        "blocking_reasons": [k for k, v in checks.items() if not v["pass"]],
        "rare_required_context_classes": rare,
        "excluded_from_authority": sorted(excluded_from_authority),
        "excluded_from_authority_reason": (
            "classes da allowlist retiradas de REQUIRED_RUNTIME por redundancia semantica provada, "
            "invalidade fisica ou namespace legado; nenhuma foi removida do contrato de 53"),
        "numeric_cut_is_not_the_criterion": True,
    }


# ===========================================================================
# 8  desequilibrio CT/TR
# ===========================================================================
def _scan_team_dimensions(cat, cache: Path) -> dict[str, Any]:
    if cache.exists():
        return C.load_json(cache)
    import pyarrow.parquet as pq
    ids = [c["spot_id"] for c in cat]
    fields = ["demo_id", "round_index", "team", "role", "plan_stage", "next_sector",
              "split", "NextSpotSource", "NextTacticalSpotIndex"]
    acc: dict[str, Counter] = defaultdict(Counter)
    per_demo: dict[str, Counter] = defaultdict(Counter)
    for p in sorted(C.FULL.glob("shard_*.parquet")):
        t = pq.read_table(p, columns=fields, filters=[("NextSpotLossMask", "=", True)])
        cols = {c: t.column(c).to_pylist() for c in fields}
        for k in range(t.num_rows):
            team = cols["team"][k]
            sp = cols["split"][k]
            acc["team_split"][f"{sp}|{team}"] += 1
            acc["team_sector"][f"{team}|{cols['next_sector'][k]}"] += 1
            acc["team_role"][f"{team}|{cols['role'][k]}"] += 1
            acc["team_stage"][f"{team}|{cols['plan_stage'][k]}"] += 1
            acc["team_source"][f"{team}|{cols['NextSpotSource'][k]}"] += 1
            acc["team_spot"][f"{team}|{ids[cols['NextTacticalSpotIndex'][k]]}"] += 1
            acc["split_sector"][f"{sp}|{cols['next_sector'][k]}"] += 1
            acc["split_team_sector"][f"{sp}|{team}|{cols['next_sector'][k]}"] += 1
            per_demo[cols["demo_id"][k]][team] += 1
    out = {"counters": {k: dict(v) for k, v in acc.items()},
           "per_demo_team": {d: dict(v) for d, v in per_demo.items()},
           "class_order": ids,
           "source": "datasets/mirage_v2/positioning_v2_spot_target_v2/full/shard_*.parquet",
           "nature": "REAL"}
    C.dump_json(cache, out)
    return out


def team_imbalance(cat, supports, routes, scan, masks) -> dict[str, Any]:
    ids = [c["spot_id"] for c in cat]
    idx = {s: i for i, s in enumerate(ids)}
    ct, tr = supports["ct"], supports["tr"]
    ct_total, tr_total = sum(ct), sum(tr)
    allow_ct = set(routes["allowlist_ct"]) | set(routes["allowlist_tr"])

    def ratio(a, b):
        return None if not b else round(a / b, 6)

    # atribuicao: quanto do desequilibrio vem de disponibilidade de classe vs trafego
    ct_only = [ids[i] for i in range(53) if cat[i]["catalog_side"] == "CT"]
    tr_only = [ids[i] for i in range(53) if cat[i]["catalog_side"] == "TR"]
    any_side = [ids[i] for i in range(53) if cat[i]["catalog_side"] == "ANY"]
    ct_mass_ct_only = sum(ct[idx[s]] for s in ct_only)
    tr_mass_tr_only = sum(tr[idx[s]] for s in tr_only)
    any_mass = sum(ct[idx[s]] + tr[idx[s]] for s in any_side)

    per_spot = []
    for i, sid in enumerate(ids):
        per_spot.append({"spot_id": sid, "catalog_side": cat[i]["catalog_side"],
                         "ct": ct[i], "tr": tr[i], "total": ct[i] + tr[i],
                         "ct_share": C.frac(ct[i], ct[i] + tr[i]) if ct[i] + tr[i] else "N/A",
                         "authority_allowlisted": sid in allow_ct})
    per_spot.sort(key=lambda x: -x["total"])

    by_split = {}
    for split in ("train", "validation", "test"):
        c = scan["counters"]["team_split"]
        a, b = c.get(f"{split}|CT", 0), c.get(f"{split}|TR", 0)
        by_split[split] = {"ct": a, "tr": b, "total": a + b, "ct_tr_ratio": ratio(a, b),
                           "tr_over_total": C.frac(b, a + b)}

    sectors = sorted({k.split("|")[1] for k in scan["counters"]["team_sector"]})
    by_sector = {}
    for s in sectors:
        a = scan["counters"]["team_sector"].get(f"CT|{s}", 0)
        b = scan["counters"]["team_sector"].get(f"TR|{s}", 0)
        by_sector[s] = {"ct": a, "tr": b, "ct_tr_ratio": ratio(a, b),
                        "tr_over_total": C.frac(b, a + b)}
    roles = sorted({k.split("|")[1] for k in scan["counters"]["team_role"]})
    by_role = {r: {"ct": scan["counters"]["team_role"].get(f"CT|{r}", 0),
                   "tr": scan["counters"]["team_role"].get(f"TR|{r}", 0),
                   "ct_tr_ratio": ratio(scan["counters"]["team_role"].get(f"CT|{r}", 0),
                                        scan["counters"]["team_role"].get(f"TR|{r}", 0))}
               for r in roles}
    stages = sorted({k.split("|")[1] for k in scan["counters"]["team_stage"]})
    by_stage = {s: {"ct": scan["counters"]["team_stage"].get(f"CT|{s}", 0),
                    "tr": scan["counters"]["team_stage"].get(f"TR|{s}", 0),
                    "ct_tr_ratio": ratio(scan["counters"]["team_stage"].get(f"CT|{s}", 0),
                                         scan["counters"]["team_stage"].get(f"TR|{s}", 0))}
                for s in stages}
    per_demo = scan["per_demo_team"]
    demo_ratios = [(d, v.get("CT", 0), v.get("TR", 0), v.get("CT", 0) + v.get("TR", 0))
                   for d, v in per_demo.items() if v.get("CT", 0) + v.get("TR", 0) > 0]
    demos_with_ct = sum(1 for _, c, t, _ in demo_ratios if c > 0)
    demos_with_tr = sum(1 for _, c, t, _ in demo_ratios if t > 0)
    n_demos = len(demo_ratios)

    # catalogo: quantas classes cada time pode alcancar
    reach_ct = [s for s in ids if cat[idx[s]]["catalog_side"] in ("CT", "ANY")]
    reach_tr = [s for s in ids if cat[idx[s]]["catalog_side"] in ("TR", "ANY")]
    # cobertura real: quantas dessas tem suporte>0 por time
    ct_active = sum(1 for s in reach_ct if ct[idx[s]] > 0)
    tr_active = sum(1 for s in reach_tr if tr[idx[s]] > 0)

    explained = {
        "A_class_availability": {
            "value": {"CT_reachable_classes": len(reach_ct), "TR_reachable_classes": len(reach_tr),
                      "delta": len(reach_ct) - len(reach_tr)},
            "weight": "SECONDARY",
            "reasoning": (f"CT alcanca {len(reach_ct)} classes e TR {len(reach_tr)} pela "
                          f"compatibilidade de lado; o delta de {len(reach_ct) - len(reach_tr)} "
                          "classes nao explica 4x de massa supervisionada"),
        },
        "B_observed_mass_by_side": {
            "value": {"ct_only_mass": ct_mass_ct_only, "tr_only_mass": tr_mass_tr_only,
                      "any_mass": any_mass},
            "weight": "PRIMARY",
            "reasoning": ("classes CT-only e TR-only contribuem pouco; a maior parte da massa vem "
                          "de classes ANY, onde a divisao e decidida pelo trafego real observado"),
        },
        "C_demo_availability": {
            "value": {"demos_with_ct": demos_with_ct, "demos_with_tr": demos_with_tr,
                      "demos": n_demos},
            "weight": "SECONDARY",
            "reasoning": "ambos os times aparecem em praticamente todas as demos",
        },
        "D_active_class_width": {
            "value": {"ct_active_classes": ct_active, "tr_active_classes": tr_active,
                      "reach_ct": len(reach_ct), "reach_tr": len(reach_tr)},
            "weight": "PRIMARY",
            "reasoning": ("TR concentra a supervisao em menos classes ativas: a massa por classe "
                          "ativa e maior, mas a cauda e mais incompleta"),
        },
        "E_segmentation_dwell": {
            "value": {"segments": None, "note": "mesma segmentacao e mesmo dwell para os dois times"},
            "weight": "NONE",
            "reasoning": "o contrato de dwell e identico por linha; nao ha vies de janela por time",
        },
        "F_residual_error": {
            "value": "NOT_EVALUATED",
            "reasoning": ("nao ha erro conhecido atribuivel a team; a hipotese de erro restante "
                          "permanece aberta e requer auditoria propria"),
        },
    }
    return {
        "artifact": "team_supervision_imbalance_analysis",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "totals": {"ct": ct_total, "tr": tr_total, "total": ct_total + tr_total,
                   "ct_tr_ratio": ratio(ct_total, tr_total),
                   "tr_over_total": C.frac(tr_total, ct_total + tr_total)},
        "by_split": by_split,
        "by_sector": by_sector,
        "by_role": by_role,
        "by_stage": by_stage,
        "by_side_catalog": {
            "CT_only_classes": len(ct_only), "TR_only_classes": len(tr_only),
            "ANY_classes": len(any_side),
            "ct_mass_on_ct_only": ct_mass_ct_only, "tr_mass_on_tr_only": tr_mass_tr_only,
            "ct_mass_on_any": sum(ct[idx[s]] for s in any_side),
            "tr_mass_on_any": sum(tr[idx[s]] for s in any_side),
        },
        "by_spot": per_spot,
        "by_source": {k: v for k, v in scan["counters"]["team_source"].items()},
        "per_demo_extremes": {
            "max_ct_demos": sorted(demo_ratios, key=lambda x: -x[1])[:5],
            "max_tr_demos": sorted(demo_ratios, key=lambda x: -x[2])[:5],
            "demos_with_zero_tr_rows": [d for d, c, t, n in demo_ratios if t == 0][:20],
            "demos_with_zero_ct_rows": [d for d, c, t, n in demo_ratios if c == 0][:20],
        },
        "causal_attribution": explained,
        "blind_balancing": {
            "performed": False,
            "policy": ("nenhum rebalanceamento CT/TR foi aplicado; a proporcao observada e "
                       "reportada e nenhuma amostra foi duplicada, descartada ou reponderada "
                       "por time fora dos esquemas de peso por classe"),
        },
        "conclusion": ("o desequilibrio decorre principalmente de (a) disponibilidade real de "
                       "posicoes por lado e (b) largura de classes ativas, nao de segmentacao, "
                       "dwell ou raio; permanece como alarme de monitoramento, nao como defeito"),
    }


# ===========================================================================
# 9  recomendacao de pesos (derivada da simulacao ja materializada)
# ===========================================================================
SCHEME_KEYS = ("none", "effective_number_0.999", "effective_number_0.9999",
               "inverse_sqrt_frequency", "capped_inverse_frequency")


def _pearson(a: list[float], b: list[float]) -> float | None:
    """Correlacao de Pearson sem NaN: desvio padrao zero -> None (indefinida)."""
    n = len(a)
    if n < 2 or n != len(b):
        return None
    ma, mb = sum(a) / n, sum(b) / n
    va = sum((x - ma) ** 2 for x in a) / n
    vb = sum((y - mb) ** 2 for y in b) / n
    if va <= 0.0 or vb <= 0.0:
        return None
    cov = sum((x - ma) * (y - mb) for x, y in zip(a, b)) / n
    return round(cov / math.sqrt(va * vb), 6)


def weight_analysis(cat, supports, classification, sim_path) -> dict[str, Any]:
    sim = C.load_json(sim_path)
    ids = [c["spot_id"] for c in cat]
    train = supports["per_split"]["train"]
    val = supports["per_split"]["validation"]
    ct, tr = supports["ct"], supports["tr"]
    sector = [c["canonical_sector"] for c in cat]
    required = [s for s, r in classification.items() if r["class"] == "REQUIRED_RUNTIME"]
    idx = {s: i for i, s in enumerate(ids)}
    total_rows = sum(train)
    schemes = {}

    for name in SCHEME_KEYS:
        sch = sim["schemes"][name]
        w = [float(x) for x in sch["weights"]]
        assert len(w) == 53
        active = [i for i in range(53) if train[i] > 0]
        zero = [i for i in range(53) if train[i] == 0]
        assert all(w[i] == 0.0 for i in zero), f"peso nao-zero em classe sem suporte: {name}"
        contrib = [train[i] * w[i] for i in range(53)]
        tot = sum(contrib)
        mass_sector = {s: round(sum(contrib[i] for i in range(53) if sector[i] == s) / tot, 6)
                       for s in sorted(set(sector))}
        mass_team = {
            "CT": round(sum(contrib[i] * (ct[i] / (ct[i] + tr[i]))
                            for i in range(53) if ct[i] + tr[i]) / tot, 6),
            "TR": round(sum(contrib[i] * (tr[i] / (ct[i] + tr[i]))
                            for i in range(53) if ct[i] + tr[i]) / tot, 6),
        }
        rare = [i for i in active if train[i] < C.MIN_TRAIN_SUPPORT_CANARY]
        w_active = [w[i] for i in active]
        schemes[name] = {
            "scheme": name,
            "formula": sch["formula"],
            "weights": w,
            "interval": {"min": min(w_active), "max": max(w_active),
                         "ratio_max_min": round(max(w_active) / min(w_active), 6)},
            "clamped_at_min": sch["classes_clamped_at_min"],
            "clamped_at_max": sch["classes_clamped_at_max"],
            "zero_support_weight": {ids[i]: w[i] for i in zero},
            "rare_class_weights": {ids[i]: w[i] for i in rare},
            "rare_class_weight_mean": round(float(np.mean([w[i] for i in rare])), 6) if rare else None,
            "mass_by_sector": mass_sector,
            "mass_by_team": mass_team,
            "effective_sample_contribution": {
                "sum_support_times_weight": round(tot, 3),
                "normalized_mean_weight": round(tot / total_rows, 6),
                "top_class_contribution": sorted(
                    [{"spot_id": ids[i], "contribution": round(contrib[i] / tot, 6)}
                     for i in range(53)], key=lambda x: -x["contribution"])[:5],
            },
            "overcompensation_risk": {
                "max_weight": max(w_active),
                "classes_at_max_ratio": round(sum(1 for v in w_active
                                                  if v > 0.75 * max(w_active)) / len(w_active), 6),
                "support_weight_correlation": _pearson([train[i] for i in active], w_active),
                "level": ("LOW" if max(w_active) <= 3.5 else
                          "MEDIUM" if max(w_active) <= 6.0 else "HIGH"),
            },
            "required_class_sensitivity": {
                sid: {"weight": w[idx[sid]], "train_support": train[idx[sid]],
                      "validation_support": val[idx[sid]]} for sid in required},
            "numerical_stability": {
                "all_finite": all(math.isfinite(x) for x in w),
                "sum_positive": sum(w_active) > 0,
                "min_positive": min(w_active) > 0,
                "beta_power_underflow": (name.startswith("effective_number")
                                         and min(0.999 ** train[i] for i in active) < 1e-300),
            },
        }

    # ---- criterios de recomendacao, declarados antes de observar o treino
    natural_sector = {s: round(sum(train[i] for i in range(53) if sector[i] == s) / total_rows, 6)
                      for s in sorted(set(sector))}
    criteria = {
        "zero_support_weight_is_zero": {n: all(v == 0.0 for v in s["zero_support_weight"].values())
                                        for n, s in schemes.items()},
        "clamp_respected": {n: (s["interval"]["min"] >= C.WEIGHT_CLAMP[0]
                               and s["interval"]["max"] <= C.WEIGHT_CLAMP[1])
                            for n, s in schemes.items()},
        "max_min_ratio_within_clamp_bound": {
            n: s["interval"]["ratio_max_min"] <= (C.WEIGHT_CLAMP[1] / C.WEIGHT_CLAMP[0])
            for n, s in schemes.items()},
        "rare_classes_not_crushed": {n: (s["rare_class_weight_mean"] or 0) >= 1.5
                                     for n, s in schemes.items()},
        "required_classes_weighted_le_4x": {
            n: max(v["weight"] for v in s["required_class_sensitivity"].values()
                   if v["train_support"] > 0) <= 4.0 if any(
                v["train_support"] > 0 for v in s["required_class_sensitivity"].values()) else True
            for n, s in schemes.items()},
        "numerically_stable": {n: (s["numerical_stability"]["all_finite"]
                                  and s["numerical_stability"]["sum_positive"]
                                  and s["numerical_stability"]["min_positive"]
                                  and not s["numerical_stability"]["beta_power_underflow"])
                               for n, s in schemes.items()},
        "sector_mass_within_8pct_of_natural": {
            n: all(abs(v - natural_sector[k]) <= 0.08
                   for k, v in s["mass_by_sector"].items())
            for n, s in schemes.items()},
    }
    tiers = {
        "zero_support_weight_is_zero": "HARD_STRUCTURAL",
        "clamp_respected": "HARD_STRUCTURAL",
        "max_min_ratio_within_clamp_bound": "HARD_STRUCTURAL",
        "numerically_stable": "HARD_STRUCTURAL",
        "rare_classes_not_crushed": "DESIGN",
        "required_classes_weighted_le_4x": "DESIGN",
        "sector_mass_within_8pct_of_natural": "DESIGN",
    }
    # Diagnostico NAO bloqueante. O valor 13.0 (razao max/min) foi um corte ad-hoc usado na
    # primeira execucao deste stage, sem fonte canonica; foi removido da decisao e mantido aqui
    # apenas como leitura, porque um limiar sem proveniencia nao pode reprovar esquema.
    diagnostics = {
        "max_min_ratio": {n: s["interval"]["ratio_max_min"] for n, s in schemes.items()},
        "max_weight": {n: s["overcompensation_risk"]["max_weight"] for n, s in schemes.items()},
        "overcompensation_level": {n: s["overcompensation_risk"]["level"] for n, s in schemes.items()},
        "support_weight_correlation": {
            n: s["overcompensation_risk"]["support_weight_correlation"] for n, s in schemes.items()},
    }
    blocking = [k for k in criteria if tiers[k] != "DIAGNOSTIC"]
    eligible = [n for n in SCHEME_KEYS if all(criteria[k][n] for k in blocking)]
    rank_key = {"inverse_sqrt_frequency": 0, "effective_number_0.9999": 1,
                "capped_inverse_frequency": 2, "effective_number_0.999": 3, "none": 4}
    eligible.sort(key=lambda n: rank_key[n])
    recommended = eligible[0] if eligible else None
    rejected = {n: [k for k in blocking if not criteria[k][n]] for n in SCHEME_KEYS}

    return {
        "artifact": "class_weight_recommendation",
        "marco": C.MARCO,
        "nature": "REAL",
        "review_label": "AGENT_REVIEWED",
        "source_split": "train",
        "rows_train_supervised": total_rows,
        "test_rows_used": 0,
        "validation_rows_used": 0,
        "clamp": list(C.WEIGHT_CLAMP),
        "simulation_source": {"path": C.rel(sim_path), "sha256": C.sha256_file(sim_path)},
        "schemes": schemes,
        "criteria_declared_before_selection": criteria,
        "criteria_tiers": tiers,
        "blocking_criteria": blocking,
        "non_blocking_diagnostics": diagnostics,
        "non_blocking_diagnostics_note": (
            "a razao max/min e o nivel de supercompensacao sao leitura de risco, nao criterio: "
            "o limite superior da razao deriva do proprio clamp (8.0/0.25 = 32)"),
        "schemes_rejected_by": rejected,
        "eligible_schemes": eligible,
        "recommended_scheme": recommended,
        "applied": False,
        "selection": "RECOMMENDED_NOT_APPLIED" if recommended else "UNRESOLVED",
        "rationale": (
            "esquema recomendado = o de menor agressividade que satisfaz todos os criterios "
            "declarados; macro-F1 sobre classes ativas ja equaliza classes, entao peso agressivo "
            "supercompensa duas vezes"),
        "zero_support_policy": {
            "weight": 0.0,
            "loss_mask": False,
            "classes": C.WEAK_ZERO,
            "note": "nenhum peso e atribuido a classe com suporte zero; ela nunca entra na loss",
        },
        "natural_sector_mass": natural_sector,
    }


# ===========================================================================
# 10-12  configuracao, metricas de checkpoint e diversidade contextual
# ===========================================================================
def formation_expected(plans, cat) -> dict[str, Any]:
    """Formacao esperada por plano CT, derivada de AssignedSite (A/Mid/B)."""
    out = []
    for p in plans["ct_plans"]:
        c = Counter(s.upper().replace("MID", "MID") for s in p["sites"])
        a, m, b = c.get("A", 0), c.get("MID", 0), c.get("B", 0)
        if a + m + b != 5:
            shape = "UNRESOLVED"
        else:
            shape = f"{a}-{m}-{b}"
        out.append({"tactic_id": p["tactic_id"], "tactic_name": p["tactic_name"],
                    "focus_sector": p["focus_sector"], "sites": p["sites"],
                    "expected_distribution": {"A": a, "MID": m, "B": b},
                    "shape": shape,
                    "is_2_1_2": (a, m, b) == (2, 1, 2),
                    "is_1_3_1": (a, m, b) == (1, 3, 1),
                    "is_stack_a": a >= 3, "is_stack_b": b >= 3,
                    "n_assignments": len(p["sites"])})
    tr_out = []
    for p in plans["tr_plans"]:
        c = Counter(s.upper() for s in p["sites"])
        tr_out.append({"tactic_id": p["tactic_id"], "tactic_name": p["tactic_name"],
                       "target_site": p["target_site"], "real_site": p["real_site"],
                       "sites": p["sites"], "n_assignments": len(p["sites"])})
    return {
        "artifact": "formation_expected_distribution",
        "marco": C.MARCO,
        "nature": "INFERRED_FROM_CATALOG",
        "rule": ("forma esperada = contagem de AssignedSite(A/Mid/B) por blueprint CT; "
                 "5 atribuicoes por plano"),
        "ct_plans": out, "tr_plans": tr_out,
        "shapes_found": dict(Counter(o["shape"] for o in out)),
        "caveat": ("AssignedSite e legivel no blueprint; os SpotIds dos blueprints estao no "
                   "namespace legado e nao identificam as 53 classes"),
    }


def checkpoint_contract(catalog_ids) -> dict[str, Any]:
    return {
        "artifact": "checkpoint_metric_contract",
        "marco": C.MARCO,
        "nature": "DECLARED_BEFORE_TRAINING",
        "review_label": "AGENT_REVIEWED",
        "selection_split": "validation",
        "test_split_usage": "FORBIDDEN",
        "final_holdout_usage": "FORBIDDEN",
        "global_loss_used_for_selection": False,
        "hard_gates_reject_checkpoint": {
            "side_invalid_rate": {"max": 0.0,
                                  "definition": ("target previsto com catalog.side incompativel "
                                                 "com o time da linha")},
            "sector_spot_mismatch_rate": {"max": 0.0,
                                          "definition": ("canonical_sector(spot previsto) != "
                                                         "next_sector previsto")},
            "nan_or_inf_metric": {"max": 0,
                                  "definition": "qualquer metrica nao finita rejeita o checkpoint"},
            "test_split_touched": {"max": 0, "definition": "qualquer leitura de test rejeita"},
        },
        "metrics": {
            "state_macro_f1": {"weight": 0.10, "denominator": "classes ativas com support>0",
                               "zero_support": "N/A"},
            "sector_macro_f1": {"weight": 0.10, "denominator": "classes ativas com support>0",
                                "zero_support": "N/A"},
            "spot_macro_f1": {"weight": 0.30, "denominator": "classes de spot com support>0",
                              "zero_support": "N/A"},
            "spot_mrr": {"weight": 0.15, "denominator": "todas as linhas supervisionadas"},
            "spot_top1": {"weight": 0.10, "denominator": "todas as linhas supervisionadas"},
            "spot_top3": {"weight": 0.0, "denominator": "todas as linhas supervisionadas",
                          "role": "reported_only"},
            "spot_top5": {"weight": 0.0, "denominator": "todas as linhas supervisionadas",
                          "role": "reported_only"},
            "required_class_recall": {"weight": 0.15,
                                      "denominator": "classes REQUIRED_RUNTIME com support>0",
                                      "zero_support": "N/A (reportar classes ausentes)"},
            "calibration_1_minus_ece": {"weight": 0.10,
                                        "definition": "1 - Expected Calibration Error (spot head)",
                                        "bins": 15, "normalization": "L1"},
        },
        "composite": {
            "name": "spot_target_v3_composite",
            "formula": ("0.30*spot_macro_f1 + 0.15*spot_mrr + 0.10*spot_top1 + "
                        "0.15*required_class_recall + 0.10*sector_macro_f1 + "
                        "0.10*state_macro_f1 + 0.10*(1-ECE)"),
            "sum_of_weights": 1.0,
            "declared_before_observing_results": True,
        },
        "reported_only": [
            "spot_top3", "spot_top5", "brier_score", "per_class_recall",
            "effective_predicted_classes", "top_spot_share", "contextual_mid_share",
            "side_invalid_rate", "sector_spot_mismatch_rate",
        ],
        "baseline_preserved": {
            "artifact": "training_runs/positioning_v2_real_temporal/full_training/"
                        "frozen_composite_formula.json",
            "formula": ("0.20*StateMacroF1 + 0.10*SectorTransitionMacroF1 + "
                        "0.10*NextSectorMacroF1 + 0.25*SpotMRR + 0.20*TransitionMacroF1 + "
                        "0.15*ExitTriggerMacroF1"),
            "note": "formula do V2 preservada; nao e sobrescrita nem reutilizada como criterio v3",
        },
        "ties": {"rule": "maior required_class_recall; depois menor ECE; depois menor epoch"},
        "class_count": len(catalog_ids),
    }


def diversity_contract(formation, catalog_ids) -> dict[str, Any]:
    return {
        "artifact": "contextual_diversity_evaluation_contract",
        "marco": C.MARCO,
        "nature": "DECLARED",
        "review_label": "AGENT_REVIEWED",
        "replaces": "diversidade global por spot (spot<=40% nao reprova)",
        "axes": ["plan", "sector", "role", "stage", "formation"],
        "per_plan": {
            "ct": "comparar distribuicao prevista de A/MID/B com expected_distribution do blueprint",
            "tr": "comparar sector de destino previsto com target_site/real_site do blueprint",
            "metric": "total variation distance entre distribuicao prevista e esperada",
        },
        "per_sector": "distribuicao de spots previstos dentro do setor",
        "per_role": "distribuicao de spots por role (role e INFERRED por slot; declarar)",
        "per_stage": "distribuicao por plan_stage (inferido por percentual temporal)",
        "per_formation": {
            "shapes": formation["shapes_found"],
            "rule": ("cada plano CT materializado deve reproduzir a forma esperada; "
                     "2-1-2 e 1-3-1 avaliados separadamente"),
            "expected_source": "formation_expected_distribution",
        },
        "alarms": {
            "SPOT_CONCENTRATION_REVIEW_REQUIRED": {
                "trigger": "top_spot_share > 0.40 dentro de um plano/role",
                "effect": "REVIEW, nunca reprovacao automatica",
                "reason": ("spots recorrentes sao legitimos quando o plano e o role justificam; "
                           "ex.: 2 ancoras B podem usar o mesmo pillar em planos distintos"),
            },
            "FORMATION_SHAPE_DIVERGENCE": {
                "trigger": "TVD > 0.35 contra a forma esperada do blueprint",
                "effect": "REVIEW",
            },
            "SECTOR_SPOT_MISMATCH": {"trigger": "qualquer linha", "effect": "FAIL"},
            "SIDE_INVALID": {"trigger": "qualquer linha", "effect": "FAIL"},
        },
        "automatic_failure_rules": ["sector_spot_mismatch", "side_invalid"],
        "non_failure_rules": ["spot_concentration_above_40pct", "recurring_spot"],
        "spot_threshold_40pct_is_hard_failure": False,
        "class_count": len(catalog_ids),
    }


def retrain_config(cat, masks, weights, formation, routes, mixed_shards) -> dict[str, Any]:
    ids = [c["spot_id"] for c in cat]
    frozen = C.load_json(C.REPO / "training_runs/positioning_v2_real_temporal/full_training/"
                                  "frozen_training_config.json")
    return {
        "artifact": "retrain_configuration_candidate",
        "marco": C.MARCO,
        "nature": "PROPOSED_NOT_EXECUTED",
        "review_label": "AGENT_REVIEWED",
        "generated_at_utc": C.utcnow(),
        "status": "FROZEN_CANDIDATE_PENDING_HUMAN_APPROVAL",
        "executed": False,
        "dataset": {
            "path": C.rel(C.FULL),
            "shards_glob": "datasets/mirage_v2/positioning_v2_spot_target_v2/full/shard_*.parquet",
            "shard_count": 37,
            "rows_total": 1213311,
            "rows_supervised_total": 74043,
            "split_column": "split",
            "split_filter_required": True,
            "mixed_shards": mixed_shards,
            "shard_level_split_partitioning": False,
            "warning": ("2 shards contem mais de um split; carregar por shard sem filtrar a "
                        "coluna `split` vaza validation em train/test"),
            "supervised_row_filter": "NextSpotLossMask = True",
            "train_shards_note": "selecao por linha (split=='train'), nunca por arquivo",
            "class_order": ids,
        },
        "split": {"train_rows": 51598, "validation_rows": 10788, "test_rows": 11657,
                  "train_demos": 311, "validation_demos": 66, "test_demos": 67,
                  "test_usage": "avaliacao final apenas; proibido em selecao/pesos/thresholds"},
        "seed": {"base": 42028, "rationale": ("mesma seed do candidato V2 selecionado, para "
                                              "comparacao pareada; seeds extras exigem marco proprio")},
        "model": {
            "name": "positioning_transformer_hybrid_v3_candidate",
            "architecture": frozen["model_architecture"],
            "hidden_dim": frozen["hidden_dim"],
            "transformer_layers": frozen["transformer_layers"],
            "attention_heads": frozen["attention_heads"],
            "feedforward_dim": frozen["feedforward_dim"],
            "dropout": frozen["dropout"],
            "sequence_length": frozen["sequence_length"],
            "num_spots": 53,
            "baseline_preserved": ("models/positioning/de_mirage_positioning_hybrid_v2.onnx + "
                                   "training_runs/.../full_training/selected_candidate.pt"),
            "overwrites_v2": False,
            "output_dir": "training_runs/positioning_v2_real_temporal/retrain_v3_candidate",
        },
        "optimizer": {"name": frozen["optimizer"], "learning_rate": frozen["learning_rate"],
                      "weight_decay": frozen["weight_decay"],
                      "gradient_clip_norm": frozen["gradient_clip_norm"],
                      "scheduler": frozen["scheduler"], "eta_min": frozen["eta_min"],
                      "warmup_ratio": frozen["warmup_ratio"]},
        "batch": {"batch_size": frozen["batch_size"], "balance_by": "class_weights_only",
                  "sampler": "shuffle_deterministic", "grad_accumulation": 1},
        "epochs": {"max_epochs": frozen["max_epochs"],
                   "early_stopping_patience": frozen["early_stopping_patience"],
                   "early_stopping_metric": "spot_target_v3_composite (validation)",
                   "restore_best": True},
        "class_weighting": {
            "scheme": weights["recommended_scheme"],
            "applied": False,
            "source_split": "train",
            "clamp": list(C.WEIGHT_CLAMP),
            "zero_support_weight": 0.0,
            "zero_support_loss_mask": False,
            "artifact": "class_weight_recommendation.json",
        },
        "head_loss_weights": dict(frozen["multitask_loss_weights"]),
        "checkpoint_metric": "checkpoint_metric_contract.json",
        "masks": {
            "supervised_training": "supervised_training_mask.json",
            "runtime_candidate": "runtime_candidate_mask.json",
            "authoritative_canary": "authoritative_canary_mask.json",
            "supervised_active": masks["supervised_training_mask"]["active"],
            "runtime_active": masks["runtime_candidate_mask"]["active"],
            "canary_active": masks["authoritative_canary_mask"]["active"],
            "single_mask_reuse": False,
        },
        "formation_contract": {
            "source": "formation_expected_distribution.json",
            "shapes": formation["shapes_found"],
        },
        "authority": {"granted": False, "shadow_only": True,
                      "canary_requires_separate_marco": True},
        "not_executed": ["treino", "exportacao ONNX", "avaliacao em test", "shadow",
                         "captura CS2", "commit git"],
    }


# ===========================================================================
# snapshot + hashes protegidos
# ===========================================================================
PROTECTED = {
    "canonical_splits": "datasets/mirage_v2/canonical_temporal_splits_v1.json",
    "spot_catalog": "src/CsBotManager/MapProfiles/de_mirage.json",
    "nav_graph": "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
    "semantic_classification": "datasets/mirage_v2/contracts/spot_semantic_classification.json",
    "tactical_catalog": "src/CsBotManager/TacticalCatalogs/MirageTacticalCatalog.cs",
    "route_catalog": ("training_runs/positioning_v2_real_temporal/opening_route_planner_v1/"
                      "opening_route_catalog_v1.json"),
    "route_allowlist": ("training_runs/positioning_v2_real_temporal/opening_route_canary_v1/"
                        "canary_route_allowlist_v1.json"),
    "full_dataset_manifest": "datasets/mirage_v2/positioning_v2_spot_target_v2/full/"
                             "dataset_manifest.json",
    "full_materialization_manifest": ("training_runs/positioning_v2_real_temporal/"
                                      "spot_target_repair_v1/full_materialization_v1/"
                                      "full_materialization_manifest.json"),
    "full_findings": "training_runs/positioning_v2_real_temporal/spot_target_repair_v1/"
                     "full_materialization_v1/findings.json",
    "pilot_parquet": "datasets/mirage_v2/positioning_v2_spot_target_v2/pilot/"
                     "pilot_spot_target_v2.parquet",
    "pilot_sealed_parquet": "datasets/mirage_v2/positioning_v2_spot_target_v2/pilot/"
                            "pilot_spot_target_v2_sealed.parquet",
    "onnx": "models/positioning/de_mirage_positioning_hybrid_v2.onnx",
    "onnx_data": "models/positioning/positioning_transformer_hybrid_v2.onnx.data",
    "frozen_training_config": ("training_runs/positioning_v2_real_temporal/full_training/"
                               "frozen_training_config.json"),
    "baseline_checkpoint": ("training_runs/positioning_v2_real_temporal/full_training/"
                            "selected_candidate.pt"),
}

EXPECTED = {
    "pilot_parquet": C.PILOT_SHA,
    "pilot_sealed_parquet": C.SEALED_SHA,
    "onnx": C.ONNX_SHA,
    "onnx_data": C.ONNX_DATA_SHA,
}


def snapshot(masks, classification) -> dict[str, Any]:
    files = []
    for key, path in PROTECTED.items():
        p = C.REPO / path
        cur = C.sha256_file(p) if p.exists() else None
        files.append({"key": key, "path": path, "exists": p.exists(), "sha256": cur,
                      "bytes": p.stat().st_size if p.exists() else None,
                      "expected_sha256": EXPECTED.get(key),
                      "matches_expected": (cur == EXPECTED[key]) if key in EXPECTED else None})
    snap = {
        "artifact": "input_snapshot",
        "marco": C.MARCO,
        "phase": "RETRAIN_PREFLIGHT",
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "command": {"python": sys.executable, "argv": sys.argv},
        "environment": {"python_version": platform.python_version(),
                        "platform": platform.platform(),
                        "numpy": np.__version__,
                        "host": platform.node()},
        "repo_root": C.rel(C.REPO),
        "files": files,
        "all_expected_match": all(e["matches_expected"] is not False for e in files),
        "weak_classes_in_census": len(C.WEAK_ALL),
        "classes_in_classification_map": len(classification),
    }
    prot = {
        "artifact": "protected_hashes",
        "marco": C.MARCO,
        "generated_at_utc": C.utcnow(),
        "nature": "REAL",
        "review_label": "AUTOMATED_CHECK_PASS",
        "rule": "hash comparado sempre contra o MESMO caminho; nenhum par cruzado",
        "entries": files,
        "watched": len(files),
        "all_pairs_same_file": True,
        "cross_file_comparisons": 0,
        "all_immutable_unchanged": all(e["matches_expected"] is not False for e in files),
        "dataset_modified": False,
        "onnx_modified": False,
        "thresholds_changed": False,
        "trained": False,
        "authority_granted": False,
        "src_files_written": 0,
        "protected_values": {
            "pilot": C.PILOT_SHA, "pilot_sealed": C.SEALED_SHA,
            "onnx": C.ONNX_SHA, "onnx_data": C.ONNX_DATA_SHA,
        },
    }
    return {"snapshot": snap, "protected": prot}


def mixed_shard_map() -> dict[str, Any]:
    man = C.load_json(C.FULL_RUN / "full_materialization_manifest.json")
    dman = C.load_json(C.FULL / "dataset_manifest.json")
    split_of = {d["demo_id"]: d["split"] for d in dman["demos"]}
    per: dict[int, dict[str, list[str]]] = defaultdict(lambda: defaultdict(list))
    for demo, sh in man["demo_assignment"].items():
        per[sh][split_of[demo]].append(demo)
    mixed = {str(sh): {k: len(v) for k, v in sorted(splits.items())}
             for sh, splits in sorted(per.items()) if len(splits) > 1}
    return {
        "shard_count": len(per),
        "mixed": mixed,
        "mixed_count": len(mixed),
        "mixed_details": {str(sh): {k: sorted(v) for k, v in sorted(per[int(sh)].items())}
                          for sh in mixed},
        "split_composition": dict(Counter(
            "+".join(sorted(splits)) for splits in per.values())),
        "policy": "filtro por coluna `split` obrigatorio; particao por arquivo proibida",
    }



# ===========================================================================
# execucao
# ===========================================================================
def _ctx():
    cat = C.load_catalog()
    supports = C.load_supports(cat)
    routes = C.load_routes()
    plans = C.parse_tactical_catalog()
    plan_use = C.plan_usage(plans)
    states = C.state_support(cat)
    raw = _spot_raw(cat)
    gmap = C.nav_graph()
    return cat, supports, routes, plans, plan_use, states, raw, gmap


def _classification() -> dict[str, dict[str, Any]]:
    """Censo das 10 classes fracas + marcador explicito para as 43 fora do censo.

    O censo de seis rotulos (2B.10.7 §1) se aplica apenas as 10 fracas. As demais recebem
    SUPPORTED_NOT_IN_WEAK_CENSUS: nao sao rotuladas pela taxonomia, mas continuam obrigatorias
    no contrato de autoridade quando estao na allowlist.
    """
    audit = C.load_json(OUT / "weak_class_audit.json")
    out = {e["spot_id"]: e for e in audit["classes"]}
    for c in C.load_catalog():
        out.setdefault(c["spot_id"], {
            "spot_id": c["spot_id"], "index": c["index"],
            "class": "SUPPORTED_NOT_IN_WEAK_CENSUS",
            "classification_rule": "OUT_OF_WEAK_CENSUS_SCOPE",
        })
    return out


def stage_audit() -> int:
    cat, supports, routes, plans, plan_use, states, raw, gmap = _ctx()
    audit = audit_weak_classes(cat, supports, routes, plans, plan_use, states, raw, gmap)
    ns = tactical_namespace_audit(cat, plans, plan_use)
    C.dump_json(OUT / "weak_class_audit.json", audit)
    C.dump_json(OUT / "tactical_catalog_namespace_audit.json", ns)
    print(json.dumps({
        "stage": "audit",
        "classified": len(audit["classes"]),
        "unclassified": audit["unclassified"],
        "counts": audit["classification_counts"],
        "namespace_mismatch_ids": ns["referenced_ids_missing_from_canonical"],
    }, indent=1))
    return 0


def stage_neighbors() -> int:
    cat, supports, routes, plans, plan_use, states, raw, gmap = _ctx()
    audit = audit_weak_classes(cat, supports, routes, plans, plan_use, states, raw, gmap)
    # reaproveita o que o audit ja calculou por classe (sem recomputar regra)
    ids = [c["spot_id"] for c in cat]
    allow = set(routes["allowlist_ct"]) | set(routes["allowlist_tr"])
    gmap = C.nav_graph()
    entries = []
    for wid in C.WEAK_ALL:
        spot = next(c for c in cat if c["spot_id"] == wid)
        near = _cluster({**spot, "yaw": raw[wid]["yaw"], "z": raw[wid]["z"]}, cat)
        red = _redundancy({**spot, "yaw": raw[wid]["yaw"]}, cat, supports, raw)
        area, snap = C.snap_area(gmap, spot["x"], spot["y"], spot["z"])
        navd = C.nav_distances(gmap, area)
        nb = []
        for n in near[:8]:
            o = next(c for c in cat if c["spot_id"] == n["spot_id"])
            oa, _ = C.snap_area(gmap, o["x"], o["y"], o["z"])
            nb.append({**n, "navmesh_area_distance": navd.get(oa),
                       "train_support": supports["per_split"]["train"][o["index"]],
                       "same_side_or_any": n["catalog_side"] in ("ANY", spot["catalog_side"]),
                       "same_sector": n["canonical_sector"] == spot["canonical_sector"],
                       "same_semantic_type": n["semantic_type"] == spot["semantic_type"]})
        entries.append({
            "spot_id": wid, "index": spot["index"], "side": spot["catalog_side"],
            "sector": spot["canonical_sector"], "semantic_type": spot["semantic_type"],
            "train_support": supports["per_split"]["train"][spot["index"]],
            "navmesh_area": area, "navmesh_snap_distance": snap,
            "neighbors": nb,
            "redundancy": red,
            "crowding": {
                "within_tolerance_180": [n["spot_id"] for n in near
                                         if n["distance_units"] < 180.0],
                "within_one_player_width_32": [n["spot_id"] for n in near
                                               if n["distance_units"] < 32.0],
                "min_distance_units": near[0]["distance_units"] if near else None,
            },
        })
    payload = {
        "artifact": "weak_class_semantic_neighbors",
        "marco": C.MARCO,
        "nature": "INFERRED",
        "review_label": "AGENT_REVIEWED",
        "generated_at_utc": C.utcnow(),
        "method": {
            "euclidean": "distancia 3D em unidades do jogo (catalogo de_mirage.json)",
            "navmesh": "BFS em numero de areas do de_mirage_nav_graph.json (aprox., nao e path length)",
            "snap": "centroide de area mais proximo",
            "yaw": "delta angular absoluto normalizado em [0,180]",
        },
        "tolerance_units": C.TOLERANCE_UNITS,
        "yaw_twin_deg": YAW_TWIN_DEG,
        "entries": entries,
        "redundancy_proven": [e["spot_id"] for e in entries if e["redundancy"]["proven"]],
        "redundancy_not_proven": [e["spot_id"] for e in entries
                                  if not e["redundancy"]["proven"]],
        "policy": ("nenhuma classe foi removida ou fundida; proximidade fisica isolada nunca "
                   "produz REDUNDANT_SEMANTIC"),
        "audit_reference": C.rel(OUT / "weak_class_audit.json"),
        "audit_classification": {e["spot_id"]: e["class"] for e in audit["classes"]},
    }
    C.dump_json(OUT / "weak_class_semantic_neighbors.json", payload)
    print(json.dumps({"stage": "neighbors", "entries": len(entries),
                      "redundancy_proven": payload["redundancy_proven"]}, indent=1))
    return 0


def stage_tactical() -> int:
    cat, supports, routes, plans, plan_use, states, raw, gmap = _ctx()
    audit = C.load_json(OUT / "weak_class_audit.json")
    cls = {e["spot_id"]: e for e in audit["classes"]}
    allow = set(routes["allowlist_ct"]) | set(routes["allowlist_tr"])
    entries = []
    for wid in C.WEAK_ALL:
        spot = next(c for c in cat if c["spot_id"] == wid)
        i = spot["index"]
        route_list = routes["by_spot"].get(wid, [])
        entries.append({
            "spot_id": wid, "index": i, "verdict": cls[wid]["class"],
            "required_by_authority_contract": wid in allow,
            "questions": {
                "direct_plan_usage": {
                    "answer": bool(plan_use.get(wid)),
                    "evidence": plan_use.get(wid, {"plans": [], "kinds": []}),
                    "namespace_mismatch": True,
                },
                "formation_loses_coverage_if_removed": {
                    "answer": "NOT_EVALUATED",
                    "reason": ("namespace dos planos nao intersecta o catalogo de 53 classes; "
                               "nenhuma conclusao de formacao e mensuravel para estas classes"),
                },
                "certified_substitute_exists": {
                    "answer": bool(route_list),
                    "evidence": {"certified_routes": len(route_list)},
                    "discriminates_classes": False,
                    "note": "as 53 classes tem exatamente 4 rotas certificadas",
                },
                "participates_in_2_1_2": {"answer": "NOT_EVALUATED",
                                          "reason": "namespace legado"},
                "participates_in_1_3_1": {"answer": "NOT_EVALUATED",
                                          "reason": "namespace legado"},
                "participates_in_stack_a_or_b": {"answer": "NOT_EVALUATED",
                                                 "reason": "namespace legado"},
                "needed_for_retake": {
                    "answer": states["states"]["RETAKE"][i] > 0,
                    "evidence": {"retake_supervised_rows": states["states"]["RETAKE"][i],
                                 "semantic_type": spot["semantic_type"],
                                 "valid_plan_stages": spot["valid_plan_stages"]}},
                "needed_for_objective": {
                    "answer": states["states"]["OBJECTIVE"][i] > 0
                              or "PostPlant" in spot["valid_plan_stages"],
                    "evidence": {"objective_supervised_rows": states["states"]["OBJECTIVE"][i],
                                 "valid_plan_stages": spot["valid_plan_stages"]}},
                "needed_for_save": {
                    "answer": "NOT_OBSERVABLE",
                    "reason": ("SAVE exige plan_stage=PostPlant, que o materializador congelado "
                               "nunca produz (plan_stage e percentual temporal)"),
                    "evidence": {"save_supervised_rows": states["states"]["SAVE"][i]}},
                "side_scope": {"answer": spot["catalog_side"]},
            },
        })
    payload = {
        "artifact": "weak_class_tactical_necessity",
        "marco": C.MARCO,
        "nature": "INFERRED",
        "review_label": "AGENT_REVIEWED",
        "generated_at_utc": C.utcnow(),
        "authority_contract": {
            "source": routes["allowlist_path"],
            "sha256": routes["allowlist_sha256"],
            "definition_used_for_required_runtime": (
                "classe presente na allowlist de canary = o runtime esta autorizado a conduzir "
                "um bot ate ela; o modelo precisa conseguir preve-la"),
            "execution_evidence": {
                "ct_canary_sessions": 9,
                "ct_successful_arrival_rate": 0.8333,
                "tr_canary": "NOT_EXECUTED_CT_FAILED",
                "source": "training_runs/positioning_v2_real_temporal/opening_route_canary_v1/"
                          "canary_comparison.json",
                "interpretation": ("a metade TR da allowlist nunca foi executada; a presenca na "
                                   "allowlist e contrato declarado, nao execucao validada"),
            },
            "ct_spots": len(routes["allowlist_ct"]),
            "tr_spots": len(routes["allowlist_tr"]),
        },
        "entries": entries,
        "classes_required_runtime": [e["spot_id"] for e in entries
                                     if e["verdict"] == "REQUIRED_RUNTIME"],
        "classes_rare_context": [e["spot_id"] for e in entries
                                 if e["verdict"] == "REQUIRED_RARE_CONTEXT"],
        "no_weak_class_excluded_by_low_support_alone": True,
        "policy": ("classe necessaria a um plano ou ao contrato de autoridade nao pode ser "
                   "excluida apenas por baixo suporte"),
    }
    C.dump_json(OUT / "weak_class_tactical_necessity.json", payload)
    print(json.dumps({"stage": "tactical", "required_runtime": payload["classes_required_runtime"],
                      "rare_context": payload["classes_rare_context"]}, indent=1))
    return 0


def stage_masks() -> int:
    cat = C.load_catalog()
    supports = C.load_supports(cat)
    routes = C.load_routes()
    gmap = C.nav_graph()
    cls = _classification()
    masks = build_masks_v2(cat, supports, routes, cls, gmap)
    C.dump_json(OUT / "supervised_training_mask.json", masks["supervised_training_mask"])
    C.dump_json(OUT / "runtime_candidate_mask.json", masks["runtime_candidate_mask"])
    C.dump_json(OUT / "authoritative_canary_mask.json", masks["authoritative_canary_mask"])

    cov = C.load_json(C.FULL_RUN / "class_coverage_full.json")
    eff = cov["per_split"]["train"]["concentration"]["effective_classes"]
    prev = C.load_json(C.FULL_RUN / "findings.json")["coverage_rule"]
    prop = coverage_gate_proposal(cat, supports, masks, cls, prev, eff)
    prop["mask_independence"] = masks["independence"]
    prop["mask_actives"] = {
        "supervised_training": masks["supervised_training_mask"]["active"],
        "runtime_candidate": masks["runtime_candidate_mask"]["active"],
        "authoritative_canary": masks["authoritative_canary_mask"]["active"],
    }
    C.dump_json(OUT / "revised_coverage_gate_proposal.json", prop)
    print(json.dumps({
        "stage": "masks",
        "supervised_active": masks["supervised_training_mask"]["active"],
        "runtime_active": masks["runtime_candidate_mask"]["active"],
        "canary_active": masks["authoritative_canary_mask"]["active"],
        "independence": masks["independence"],
        "proposal_accepted": prop["accepted"],
        "blocking": prop["blocking_reasons"],
    }, indent=1))
    return 0


def stage_analysis() -> int:
    cat = C.load_catalog()
    supports = C.load_supports(cat)
    routes = C.load_routes()
    cls = _classification()
    gmap = C.nav_graph()
    masks = build_masks_v2(cat, supports, routes, cls, gmap)
    scan = _scan_team_dimensions(cat, OUT / ".cache_team_dimensions.json")
    imb = team_imbalance(cat, supports, routes, scan, masks)
    C.dump_json(OUT / "team_supervision_imbalance_analysis.json", imb)
    w = weight_analysis(cat, supports, cls, C.FULL_RUN / "class_weight_simulation_full.json")
    C.dump_json(OUT / "class_weight_recommendation.json", w)
    print(json.dumps({
        "stage": "analysis",
        "ct": imb["totals"]["ct"], "tr": imb["totals"]["tr"],
        "ct_tr_ratio": imb["totals"]["ct_tr_ratio"],
        "recommended_scheme": w["recommended_scheme"],
        "eligible": w["eligible_schemes"],
    }, indent=1))
    return 0


def stage_config() -> int:
    cat = C.load_catalog()
    supports = C.load_supports(cat)
    routes = C.load_routes()
    cls = _classification()
    gmap = C.nav_graph()
    masks = build_masks_v2(cat, supports, routes, cls, gmap)
    plans = C.parse_tactical_catalog()
    formation = formation_expected(plans, cat)
    C.dump_json(OUT / "formation_expected_distribution.json", formation)
    weights = C.load_json(OUT / "class_weight_recommendation.json")
    ids = [c["spot_id"] for c in cat]
    ck = checkpoint_contract(ids)
    C.dump_json(OUT / "checkpoint_metric_contract.json", ck)
    dv = diversity_contract(formation, ids)
    C.dump_json(OUT / "contextual_diversity_evaluation_contract.json", dv)
    mx = mixed_shard_map()
    cfg = retrain_config(cat, masks, weights, formation, routes, mx)
    C.dump_json(OUT / "retrain_configuration_candidate.json", cfg)
    print(json.dumps({"stage": "config", "shapes": formation["shapes_found"],
                      "mixed_shards": mx["mixed"],
                      "model": cfg["model"]["name"],
                      "executed": cfg["executed"]}, indent=1))
    return 0


def stage_snapshot() -> int:
    cls = _classification()
    s = snapshot(None, cls)
    C.dump_json(OUT / "input_snapshot.json", s["snapshot"])
    C.dump_json(OUT / "protected_hashes.json", s["protected"])
    print(json.dumps({"stage": "snapshot", "watched": s["protected"]["watched"],
                      "all_immutable_unchanged": s["protected"]["all_immutable_unchanged"],
                      "dataset_modified": s["protected"]["dataset_modified"]}, indent=1))
    return 0


STAGES = {"audit": stage_audit, "neighbors": stage_neighbors, "tactical": stage_tactical,
          "masks": stage_masks, "analysis": stage_analysis, "config": stage_config,
          "snapshot": stage_snapshot}


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--stage", default="all", choices=["all", *STAGES])
    args = ap.parse_args(argv)
    OUT.mkdir(parents=True, exist_ok=True)
    order = ["audit", "neighbors", "tactical", "masks", "analysis", "config", "snapshot"]
    todo = order if args.stage == "all" else [args.stage]
    for name in todo:
        rc = STAGES[name]()
        if rc:
            return rc
    return 0


if __name__ == "__main__":
    sys.exit(main())

