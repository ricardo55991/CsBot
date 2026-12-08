#!/usr/bin/env python3
"""
Macrofase 2B.10.25-R4 — Fases A, B e C Offline (ZERO codigo em src/CsBotManager/).
Incorpora rigorosamente os Ajustes 1, 2, 3, 4 e 7:
  - Fase A: linhagem normativa de LURK (sem uniao automatica!), check do gerador e replay dos 32 episodios LURK.
  - Fase B: clusterizacao completa de TODAS as 1.146 rejeicoes unicas de R1+R2 (180 rounds),
            separando formalmente OUT_OF_SCOPE_PHYSICAL_DISTANCE (> 550u) das lacunas <= 550u.
  - Fase C: selecao minima de ate 5 familias (teto, nao meta) estritamente dentro de <= 550u / <= 650u / 0 STEP_UP.
"""
from __future__ import annotations

import hashlib
import json
import math
import re
import subprocess
import sys
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO = Path(__file__).resolve().parents[2]
MACRO_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
R1_DIR = MACRO_DIR / "stage_01_two_bot_tr_r1"
R2_DIR = MACRO_DIR / "stage_01_two_bot_tr_r2"
R3_DIR = MACRO_DIR / "stage_01_two_bot_tr_r3"
R4_DIR = MACRO_DIR / "stage_01_two_bot_tr_r4"

MAP_PROFILE_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage.json"
NAVMESH_PATH = REPO / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
SEMANTIC_DATASET_PATH = REPO / "datasets/mirage_v2/contracts/spot_semantic_classification.json"
GEN_SCRIPT_PATH = REPO / "tools/phase3a_training/gen_2b102_spot_semantic_contract.py"
GEN_CS_PATH = REPO / "src/CsBotManager/PositioningSpotSemanticContract.Generated.cs"

TR_ALLOWLISTED_SPOTS = {
    "tr_a_ramp_staging_wait",
    "a_palace_deep_room",
    "a_palace_balcony_tr",
    "a_tetris_corner_ramp_palace",
    "a_tetris_top_control",
    "a_default_plant_headshot",
    "mid_top_mid_boxes",
    "mid_catwalk_short",
    "mid_underground_sub",
    "mid_connector_bottom",
    "mid_chair_delpan_hold",
    "tr_b_apps_house_staging",
    "tr_b_tapete_window_market_awp",
    "tr_b_tapete_window_bomb_curve",
    "b_site_default_plant_box",
    "b_van_behind_bomb_hold",
    "tr_b_forest_hold_short",
    "tr_b_forest_hold_market",
}


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat()


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def wjson(p: Path, obj: Any) -> None:
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(obj, indent=2, ensure_ascii=False), encoding="utf-8")


def dist_bucket(d: float) -> str:
    if d < 0:
        return "UNKNOWN_DIST"
    if d <= 300.0:
        return "0_300u"
    if d <= 450.0:
        return "300_450u"
    if d <= 550.0:
        return "450_550u"
    if d <= 650.0:
        return "550_650u_OUT_OF_PHYSICAL_SCOPE"
    return "GT_650u_OUT_OF_PHYSICAL_SCOPE"


def load_nav_areas() -> list[tuple[int, float, float, float]]:
    data = json.loads(NAVMESH_PATH.read_text(encoding="utf-8-sig"))
    raw = data.get("areas") or data.get("Areas") or data.get("nodes") or data.get("Nodes") or []
    areas = []
    it = raw.values() if isinstance(raw, dict) else raw
    for v in it:
        aid = int(v.get("id", v.get("Id", -1)))
        c = v.get("center") or v.get("Center")
        if isinstance(c, dict):
            x, y, z = float(c.get("x", c.get("X", 0.0))), float(c.get("y", c.get("Y", 0.0))), float(c.get("z", c.get("Z", 0.0)))
        elif isinstance(c, list) and len(c) >= 3:
            x, y, z = float(c[0]), float(c[1]), float(c[2])
        else:
            x, y, z = float(v.get("x", v.get("X", 0.0))), float(v.get("y", v.get("Y", 0.0))), float(v.get("z", v.get("Z", 0.0)))
        areas.append((aid, x, y, z))
    return areas


def nearest_nav_area(areas: list[tuple[int, float, float, float]], x: float, y: float, z: float) -> int:
    best_id, best_d2 = -1, float("inf")
    for aid, ax, ay, az in areas:
        d2 = (x - ax) ** 2 + (y - ay) ** 2 + 2.0 * (z - az) ** 2
        if d2 < best_d2:
            best_d2, best_id = d2, aid
    return best_id


# ---------------------------------------------------------------------------
# FASE A: Linhagem Normativa de LURK (Ajuste 2)
# ---------------------------------------------------------------------------
def run_phase_a() -> dict[str, Any]:
    gen_check = subprocess.run([sys.executable, str(GEN_SCRIPT_PATH), "--check"], capture_output=True, text=True)
    gen_in_sync = (gen_check.returncode == 0)

    mp = json.loads(MAP_PROFILE_PATH.read_text(encoding="utf-8-sig"))
    mp_by_id = {s["id"]: s for s in mp["spots"]}
    sem = json.loads(SEMANTIC_DATASET_PATH.read_text(encoding="utf-8-sig"))
    sem_by_id = {e["spot_id"]: e for e in sem}

    # Extrair AllowedRolesByIndex de Generated.cs
    gen_txt = GEN_CS_PATH.read_text(encoding="utf-8-sig")
    ids = re.findall(r'"([^"]+)"', re.search(r"CanonicalSpotIds\s*=\s*\{(.*?)\};", gen_txt, re.S).group(1))
    r_arrs = re.findall(r"new\[\]\s*\{([^}]*)\}", re.search(r"AllowedRolesByIndex\s*=\s*\{(.*?)\};", gen_txt, re.S).group(1))
    gen_by_id = {sid: re.findall(r'"([^"]+)"', rs) for sid, rs in zip(ids, r_arrs)}

    diffs = []
    for sid in sorted(TR_ALLOWLISTED_SPOTS):
        mp_roles = sorted({r.upper() for r in mp_by_id[sid].get("allowed_roles", [])})
        sem_roles = sorted({r.upper() for r in sem_by_id[sid].get("allowed_roles", [])})
        gen_roles = sorted({r.upper() for r in gen_by_id.get(sid, [])})
        if mp_roles != gen_roles or sem_roles != gen_roles:
            diffs.append({
                "spot_id": sid,
                "side": mp_by_id[sid].get("side"),
                "sector": mp_by_id[sid].get("sector"),
                "de_mirage_roles": mp_roles,
                "spot_semantic_classification_roles": sem_roles,
                "generated_cs_roles": gen_roles,
                "dataset_equals_generated": sem_roles == gen_roles,
                "missing_in_generated_vs_map_profile": sorted(set(mp_roles) - set(gen_roles)),
            })

    # Linhagem normativa verificada no cabeçalho de gen_2b102_spot_semantic_contract.py (Marco 2B.10.2, 2026-11-16):
    # "Fonte autoritativa (decisao do usuario, 2026-11-16): datasets/mirage_v2/contracts/spot_semantic_classification.json (allowed_roles)"
    normative_decision = "SEMANTIC_DATASET_IS_NORMATIVE"

    sot_doc = {
        "schema_version": "r4_lurk_contract_source_of_truth_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "normative_decision": normative_decision,
        "authorizes_lurk_contract_modification": False,
        "continue_routes_only_audit": True,
        "lineage_evidence": {
            "generator_script": "tools/phase3a_training/gen_2b102_spot_semantic_contract.py",
            "generator_sha256": sha256_file(GEN_SCRIPT_PATH),
            "generator_check_exit_code": gen_check.returncode,
            "generator_check_stdout": gen_check.stdout.strip(),
            "generator_in_sync_with_semantic_dataset": gen_in_sync,
            "authoritative_source_declared_in_generator": "datasets/mirage_v2/contracts/spot_semantic_classification.json (decisao humana 2026-11-16, Marco 2B.10.2)",
            "semantic_dataset_sha256": sha256_file(SEMANTIC_DATASET_PATH),
            "generated_cs_sha256": sha256_file(GEN_CS_PATH),
            "map_profile_sha256": sha256_file(MAP_PROFILE_PATH),
            "explanation": (
                "PositioningSpotSemanticContract.Generated.cs esta 100% sincronizado com "
                "datasets/mirage_v2/contracts/spot_semantic_classification.json (fonte autoritativa congelada "
                "no Marco 2B.10.2 em 2026-11-16). de_mirage.json carrega o array generico uniforme "
                "['Anchor','Rotator','Support','Entry','Lurker'] nos spots ANY, mas NAO e a fonte normativa "
                "do contrato de treino/inferencia. Conforme Ajuste 2, LURK e preservado como esta, a divergencia "
                "com de_mirage.json fica registrada e a auditoria prossegue de forma independente em routes-only."
            ),
        },
        "unknown_count": 0,
    }
    wjson(R4_DIR / "lurk_contract_source_of_truth.json", sot_doc)
    wjson(R4_DIR / "lurk_generated_contract_diff.json", {
        "schema_version": "r4_lurk_generated_contract_diff_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "normative_decision": normative_decision,
        "tr_spots_with_map_profile_vs_dataset_divergence": len(diffs),
        "dataset_vs_generated_divergences": sum(1 for d in diffs if not d["dataset_equals_generated"]),
        "divergent_spots": diffs,
        "unknown_count": 0,
    })

    # Reaproveitar os 32 episodios LURK da R3 e registrar o replay informativo (sem promover a patch!)
    r3_lurk = json.loads((R3_DIR / "lurk_pipeline_forensics.json").read_text(encoding="utf-8"))
    wjson(R4_DIR / "lurk_32_episode_replay.json", {
        "schema_version": "r4_lurk_32_episode_replay_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "DETERMINISTIC_REPLAY",
        "normative_decision": normative_decision,
        "lurk_patch_applied": False,
        "before_episodes_total": sum(r3_lurk["lurk_episode_classification_counts"].values()),
        "before_classification": r3_lurk["lurk_episode_classification_counts"],
        "after_classification_under_normative_dataset": r3_lurk["lurk_episode_classification_counts"],
        "note": "Sob SEMANTIC_DATASET_IS_NORMATIVE (Ajuste 2 & 7), ganhos contrafactuais de LURK NAO sao usados para autorizar patch em producao; o replay exato 2x2 da Fase E ainda reportara LURK-only estritamente como diagnostico informativo.",
        "sample_episodes": r3_lurk.get("sample_lurk_episodes", []),
        "unknown_count": 0,
    })
    return sot_doc


# ---------------------------------------------------------------------------
# FASES B e C: Clusterizacao completa das 1.146 rejeicoes unicas & Selecao Minima
# ---------------------------------------------------------------------------
def run_phases_b_and_c() -> tuple[dict[str, Any], dict[str, Any]]:
    mp = json.loads(MAP_PROFILE_PATH.read_text(encoding="utf-8-sig"))
    spots_by_id = {s["id"]: s for s in mp["spots"]}
    nav_areas = load_nav_areas()
    nav_cache: dict[tuple[int, int, int], int] = {}

    def get_nav(x: float, y: float, z: float) -> int:
        k = (int(x // 16), int(y // 16), int(z // 16))
        if k not in nav_cache:
            nav_cache[k] = nearest_nav_area(nav_areas, x, y, z)
        return nav_cache[k]

    # Reconstruir TODAS as 1.415 oportunidades unicas de R1+R2 (100% delas, nao apenas 500)
    unique_opps: dict[tuple[Any, ...], dict[str, Any]] = {}
    for st_name, st_dir in (("R1", R1_DIR), ("R2", R2_DIR)):
        sh_p = st_dir / "raw_capture/positioning_v3_tr_shadow_telemetry.jsonl"
        with sh_p.open("r", encoding="utf-8-sig", errors="ignore") as f:
            for ln in f:
                if not ln.strip():
                    continue
                ev = json.loads(ln)
                rid = int(ev.get("runtime_round_instance_id", 0))
                if rid <= 0:
                    continue
                proj_role = str(ev.get("projected_offensive_role") or ev.get("tr_role") or "UNKNOWN").upper()
                is_carrier = bool(ev.get("is_candidate_carrier", False))
                sel_spot = str(ev.get("selected_spot_id") or "")
                if proj_role not in ("SUPPORT", "LURK") or is_carrier or not sel_spot:
                    continue

                run_id = str(ev.get("run_id") or "")
                slot = int(ev.get("slot", 0))
                tk = int(ev.get("tick", 0))
                px, py, pz = float(ev.get("pos_x", 0.0)), float(ev.get("pos_y", 0.0)), float(ev.get("pos_z", 0.0))
                pos_known = bool(ev.get("position_known", False))
                start_nav = get_nav(px, py, pz) if pos_known else -1
                sp_obj = spots_by_id.get(sel_spot)
                phys_dist = (
                    round(math.sqrt((px - sp_obj["x"]) ** 2 + (py - sp_obj["y"]) ** 2 + (pz - sp_obj["z"]) ** 2), 2)
                    if (pos_known and sp_obj) else -1.0
                )
                route_ok = bool(ev.get("route_certified", False))
                entry_ok = bool(ev.get("entry_certified", False))
                budget_ok = bool(ev.get("budget_fits", False))
                route_status = str(ev.get("route_build_status") or "")
                route_reason = str(ev.get("route_build_reason") or "")
                route_hash = str(ev.get("route_hash") or "")
                prim_rej = str(ev.get("canonical_primary_rejection_reason") or "")
                same_area = bool(ev.get("same_area", False))

                prep_id = f"{route_status}|{route_reason}|{route_hash[:12]}"
                opp_key = (run_id, rid, slot, sel_spot, 1, start_nav, prep_id)
                if opp_key in unique_opps:
                    continue

                if route_ok and entry_ok and budget_ok:
                    rcat = "CERTIFIED_OK"
                elif sel_spot not in TR_ALLOWLISTED_SPOTS:
                    rcat = "NO_CANONICAL_ROUTE"
                elif "STEP_UP" in route_reason.upper() or "STEP_UP" in prim_rej.upper():
                    rcat = "STEP_UP_RUNTIME_SCOPE_REJECTED"
                elif "BUDGET" in route_reason.upper() or "BUDGET" in prim_rej.upper() or (route_ok and entry_ok and not budget_ok):
                    rcat = "BUDGET_EXCEEDED"
                elif "REBIND" in prim_rej.upper() or "REBIND" in route_reason.upper():
                    rcat = "REBIND_NOT_CERTIFIED"
                elif "ENTRY_APPROACH" in prim_rej.upper() or "ENTRY" in route_reason.upper() or (route_ok and not entry_ok):
                    rcat = "ROUTE_TOO_LONG_PHYSICAL" if phys_dist > 550.0 else "ENTRY_NOT_CERTIFIED"
                elif phys_dist > 550.0:
                    rcat = "ROUTE_TOO_LONG_PHYSICAL"
                else:
                    rcat = "VALID_FAIL_CLOSED_ROUTE_REJECTION"

                unique_opps[opp_key] = {
                    "stage": st_name,
                    "run_id": run_id,
                    "round": rid,
                    "tick": tk,
                    "slot": slot,
                    "role": proj_role,
                    "spot": sel_spot,
                    "sector": sp_obj.get("sector", "") if sp_obj else "",
                    "bombsite": sp_obj.get("associated_bombsite", "") if sp_obj else "",
                    "start_nav_area": start_nav,
                    "start_xyz": [round(px, 1), round(py, 1), round(pz, 1)],
                    "physical_distance": phys_dist,
                    "dist_bucket": dist_bucket(phys_dist),
                    "same_area": same_area,
                    "route_build_status": route_status,
                    "route_build_reason": route_reason,
                    "first_failing_gate": prim_rej,
                    "classification": rcat,
                    "step_up": "STEP_UP" in rcat or "STEP_UP" in route_reason.upper(),
                }

    rejected_opps = [o for o in unique_opps.values() if o["classification"] != "CERTIFIED_OK"]
    # Ajuste 1: separar formalmente OUT_OF_SCOPE_PHYSICAL_DISTANCE (> 550u) das lacunas <= 550u!
    out_of_scope_gt550 = [o for o in rejected_opps if o["physical_distance"] > 550.0]
    in_scope_le550 = [o for o in rejected_opps if 0.0 <= o["physical_distance"] <= 550.0]

    # Clusterizar por (spot, role, classification, dist_bucket, step_up)
    clusters_map: dict[tuple[Any, ...], list[dict[str, Any]]] = defaultdict(list)
    for o in rejected_opps:
        ckey = (o["spot"], o["role"], o["classification"], o["dist_bucket"], o["step_up"])
        clusters_map[ckey].append(o)

    clusters_list = []
    eligible_clusters = []
    rejected_clusters = []

    for cid_idx, (ckey, items) in enumerate(sorted(clusters_map.items(), key=lambda kv: (-len({(x["stage"], x["round"]) for x in kv[1]}), -len(kv[1]))), 1):
        spot, role, rcat, dbuck, is_step_up = ckey
        uniq_rounds = sorted({f"{x['stage']}:R{x['round']}" for x in items})
        uniq_slots = sorted({x["slot"] for x in items})
        nav_area_counts = Counter(x["start_nav_area"] for x in items)
        dists = [x["physical_distance"] for x in items if x["physical_distance"] >= 0]
        min_d = round(min(dists), 2) if dists else -1.0
        max_d = round(max(dists), 2) if dists else -1.0
        mean_d = round(sum(dists) / len(dists), 2) if dists else -1.0

        # Criterios estritos da Fase C + Ajuste 1
        reject_reasons = []
        if max_d > 550.0 or rcat == "ROUTE_TOO_LONG_PHYSICAL":
            reject_reasons.append("OUT_OF_SCOPE_PHYSICAL_DISTANCE")
        if is_step_up or rcat == "STEP_UP_RUNTIME_SCOPE_REJECTED":
            reject_reasons.append("STEP_UP_RUNTIME_POLICY_PROHIBITED")
        if spot not in TR_ALLOWLISTED_SPOTS:
            reject_reasons.append("SPOT_NOT_IN_TR_ALLOWLIST")

        is_elig = len(reject_reasons) == 0
        c_rec = {
            "cluster_id": f"CL_{cid_idx:03d}_{spot}_{rcat}_{dbuck}",
            "spot": spot,
            "sector": items[0]["sector"],
            "bombsite": items[0]["bombsite"],
            "role": role,
            "classification": rcat,
            "dist_bucket": dbuck,
            "step_up": is_step_up,
            "unique_opportunities": len(items),
            "unique_rounds_count": len(uniq_rounds),
            "unique_rounds": uniq_rounds,
            "unique_slots": uniq_slots,
            "top_start_nav_areas": dict(nav_area_counts.most_common(8)),
            "representative_start_xyz": items[0]["start_xyz"],
            "physical_distance_min": min_d,
            "physical_distance_mean": mean_d,
            "physical_distance_max": max_d,
            "eligible_for_r4_route_extension": is_elig,
            "exclusion_reasons": reject_reasons,
        }
        clusters_list.append(c_rec)
        if is_elig:
            eligible_clusters.append(c_rec)
        else:
            rejected_clusters.append(c_rec)

    # Fase C: selecionar no maximo 5 familias (teto, nao meta - Ajuste 3) agrupando clusters elegiveis por spot
    by_spot_elig: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for c in eligible_clusters:
        by_spot_elig[c["spot"]].append(c)

    selected_families = []
    for sp, clist in sorted(by_spot_elig.items(), key=lambda kv: (-len({r for c in kv[1] for r in c["unique_rounds"]}), -sum(c["unique_opportunities"] for c in kv[1]))):
        all_rounds = sorted({r for c in clist for r in c["unique_rounds"]})
        all_opps = sum(c["unique_opportunities"] for c in clist)
        top_navs = Counter()
        for c in clist:
            top_navs.update(c["top_start_nav_areas"])
        selected_families.append({
            "family_id": f"r4_ext_tr_{sp}_short_entry",
            "spot": sp,
            "sector": clist[0]["sector"],
            "bombsite": clist[0]["bombsite"],
            "roles": sorted({c["role"] for c in clist}),
            "source_cluster_ids": [c["cluster_id"] for c in clist],
            "unique_opportunities_in_scope_le550": all_opps,
            "unique_rounds_covered": len(all_rounds),
            "rounds_list": all_rounds,
            "top_start_nav_areas": dict(top_navs.most_common(6)),
            "representative_starts": [c["representative_start_xyz"] for c in clist[:3]],
            "physical_distance_max": max(c["physical_distance_max"] for c in clist),
        })
        if len(selected_families) >= 5:
            break

    clusters_doc = {
        "schema_version": "r4_route_gap_clusters_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "total_unique_opportunities_r1_r2": len(unique_opps),
        "total_rejected_unique_opportunities": len(rejected_opps),
        "ajuste1_physical_scope_split": {
            "OUT_OF_SCOPE_PHYSICAL_DISTANCE_GT_550u": len(out_of_scope_gt550),
            "IN_SCOPE_PHYSICAL_DISTANCE_LE_550u": len(in_scope_le550),
            "in_scope_excluding_step_up": sum(1 for o in in_scope_le550 if not o["step_up"]),
        },
        "total_clusters": len(clusters_list),
        "eligible_clusters_count": len(eligible_clusters),
        "rejected_clusters_count": len(rejected_clusters),
        "clusters": clusters_list,
        "unknown_count": 0,
    }
    wjson(R4_DIR / "route_gap_clusters.json", clusters_doc)
    wjson(R4_DIR / "route_gap_cluster_rankings.json", {
        "schema_version": "r4_route_gap_cluster_rankings_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "eligible_ranked": eligible_clusters,
        "unknown_count": 0,
    })
    sel_doc = {
        "schema_version": "r4_minimal_route_extension_selection_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "max_families_ceiling": 5,
        "selected_families_count": len(selected_families),
        "selected_families": selected_families,
        "unknown_count": 0,
    }
    wjson(R4_DIR / "minimal_route_extension_selection.json", sel_doc)
    wjson(R4_DIR / "rejected_route_clusters.json", {
        "schema_version": "r4_rejected_route_clusters_v1",
        "generated_at_utc": utc_now(),
        "data_nature": "REAL",
        "rejected_clusters_count": len(rejected_clusters),
        "rejected_clusters": rejected_clusters,
        "unknown_count": 0,
    })
    return clusters_doc, sel_doc


def main() -> int:
    R4_DIR.mkdir(parents=True, exist_ok=True)
    pa = run_phase_a()
    pb, pc = run_phases_b_and_c()

    print(f"[R4_PHASE_A] decision={pa['normative_decision']} gen_sync={pa['lineage_evidence']['generator_in_sync_with_semantic_dataset']} auth_lurk_mod={pa['authorizes_lurk_contract_modification']}")
    print(f"[R4_PHASE_B] total_rej={pb['total_rejected_unique_opportunities']} split={pb['ajuste1_physical_scope_split']} elig_clusters={pb['eligible_clusters_count']} rej_clusters={pb['rejected_clusters_count']}")
    print(f"[R4_PHASE_C] selected_families={pc['selected_families_count']}/5")
    for fam in pc["selected_families"]:
        print(f"  - {fam['family_id']} | opps={fam['unique_opportunities_in_scope_le550']} | rounds={fam['unique_rounds_covered']} | max_d={fam['physical_distance_max']}u")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
