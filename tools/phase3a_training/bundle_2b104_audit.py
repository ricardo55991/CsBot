#!/usr/bin/env python3
"""
Agrega os itens 9 e 10 a partir dos shards Parquet (split == 'train' apenas)
e empacota os 15 itens solicitados em um único arquivo TXT auditável:
training_runs/positioning_v2_real_temporal/positioning_authority_canary_v1/ct_single/joint_decoder_analysis_v1/bundle_2b104_audit_v1.txt
"""
from __future__ import annotations

import hashlib
import json
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

import pyarrow.compute as pc
import pyarrow.parquet as pq

REPO_ROOT = Path(__file__).resolve().parents[2]
ANALYSIS_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_authority_canary_v1"
    / "ct_single"
    / "joint_decoder_analysis_v1"
)
PARQUET_DIR = REPO_ROOT / "datasets" / "mirage_v2" / "positioning_v2_full_temporal"
CATALOG_PATH = REPO_ROOT / "datasets" / "mirage_v2" / "contracts" / "mirage_spot_catalog_v3.json"
PROFILE_PATH = REPO_ROOT / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"

OUT_MATRIX_JSON = ANALYSIS_DIR / "spot_label_matrix_2b104.json"
OUT_CT_TR_JSON = ANALYSIS_DIR / "ct_tr_spot_42015_aggregation.json"
OUT_TXT = ANALYSIS_DIR / "bundle_2b104_audit_v1.txt"


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def file_meta(path: Path, nature: str) -> dict[str, Any]:
    rel = path.relative_to(REPO_ROOT).as_posix()
    return {
        "relative_path": rel,
        "bytes": path.stat().st_size,
        "sha256": sha256_file(path),
        "nature": nature,
    }


def load_53_spots() -> list[dict[str, Any]]:
    cat = json.loads(CATALOG_PATH.read_text(encoding="utf-8"))
    return cat["spots"]


def aggregate_parquet_train(spots: list[dict[str, Any]]) -> tuple[dict[str, Any], dict[str, Any]]:
    spot_ids = [s["id"] for s in spots]
    spot_meta_by_id = {s["id"]: s for s in spots}
    shards = sorted(PARQUET_DIR.glob("shard_*.parquet"))
    cols = [
        "split",
        "team",
        "CandidateSpotId",
        "SpotLossMask",
        "spot_loss_mask",
        "role",
        "current_sector",
        "NextSector",
        "plan_stage",
        "tactic_id",
        "PositioningState",
        "provenance_type",
        "semantic_type",
        "next_sector_source",
        "assigned_catalog_id",
        "confidence",
        "expected_dwell_bucket",
    ]

    # Counters for Item 9
    train_rows = 0
    unmapped_train = 0
    per_spot: dict[str, dict[str, Any]] = {
        sid: {
            "spot_id": sid,
            "catalog_side": spot_meta_by_id[sid]["side"],
            "catalog_sector": spot_meta_by_id[sid]["sector"],
            "catalog_bombsite": spot_meta_by_id[sid]["associated_bombsite"],
            "train_total": 0,
            "ct_all": 0,
            "tr_all": 0,
            "ct_supervised": 0,
            "tr_supervised": 0,
            "ct_supervised_by_role": Counter(),
            "ct_supervised_by_current_sector": Counter(),
            "ct_supervised_by_next_sector": Counter(),
            "ct_supervised_by_plan_stage": Counter(),
            "ct_supervised_by_tactic_id": Counter(),
            "tr_supervised_by_role": Counter(),
            "tr_supervised_by_current_sector": Counter(),
            "tr_supervised_by_plan_stage": Counter(),
        }
        for sid in spot_ids
    }
    extra_spots = Counter()

    global_ct_sup_role = Counter()
    global_ct_sup_sector = Counter()
    global_ct_sup_next_sector = Counter()
    global_ct_sup_stage = Counter()
    global_ct_sup_tactic = Counter()
    global_tr_sup_role = Counter()
    global_tr_sup_sector = Counter()
    global_tr_sup_stage = Counter()
    ct_sup_total = 0
    tr_sup_total = 0

    # Counters for Item 10 (CT rows with tr_* spot)
    ct_tr_all_count = 0
    ct_tr_sup_count = 0
    ct_tr_nonsup_count = 0
    ct_tr_by_spot = Counter()
    ct_tr_by_role = Counter()
    ct_tr_by_stage = Counter()
    ct_tr_by_sector = Counter()
    ct_tr_by_next_sector = Counter()
    ct_tr_by_provenance = Counter()
    ct_tr_by_semantic = Counter()
    ct_tr_by_next_sector_source = Counter()
    ct_tr_by_assigned_catalog = Counter()
    ct_tr_by_tactic_id = Counter()
    ct_tr_by_state = Counter()
    ct_tr_by_spot_loss_mask = Counter()
    ct_tr_by_confidence = Counter()
    ct_tr_by_dwell = Counter()
    ct_tr_spot_x_role = Counter()
    ct_tr_spot_x_sector = Counter()

    shard_metas = []
    for sp in shards:
        shard_metas.append(file_meta(sp, "REAL"))
        pf = pq.ParquetFile(sp)
        for batch in pf.iter_batches(batch_size=131072, columns=cols):
            tbl = batch
            mask_train = pc.equal(tbl.column("split"), "train")
            sub = tbl.filter(mask_train)
            if sub.num_rows == 0:
                continue
            train_rows += sub.num_rows

            d = sub.to_pydict()
            n = sub.num_rows
            teams = d["team"]
            cspots = d["CandidateSpotId"]
            slms = d["SpotLossMask"]
            roles = d["role"]
            csecs = d["current_sector"]
            nsecs = d["NextSector"]
            stages = d["plan_stage"]
            tactics = d["tactic_id"]
            states = d["PositioningState"]
            provs = d["provenance_type"]
            sems = d["semantic_type"]
            nssrcs = d["next_sector_source"]
            acats = d["assigned_catalog_id"]
            confs = d["confidence"]
            dwells = d["expected_dwell_bucket"]

            for i in range(n):
                sid = cspots[i]
                team = teams[i]
                slm = bool(slms[i])
                role = roles[i]
                csec = csecs[i]
                nsec = nsecs[i]
                stage = stages[i]
                tac = tactics[i]

                if sid == "UNMAPPED_POSITION":
                    unmapped_train += 1
                elif sid not in per_spot:
                    extra_spots[sid] += 1
                else:
                    rec = per_spot[sid]
                    rec["train_total"] += 1
                    if team == "CT":
                        rec["ct_all"] += 1
                        if slm:
                            ct_sup_total += 1
                            rec["ct_supervised"] += 1
                            rec["ct_supervised_by_role"][role] += 1
                            rec["ct_supervised_by_current_sector"][csec] += 1
                            rec["ct_supervised_by_next_sector"][nsec] += 1
                            rec["ct_supervised_by_plan_stage"][stage] += 1
                            rec["ct_supervised_by_tactic_id"][tac] += 1
                            global_ct_sup_role[role] += 1
                            global_ct_sup_sector[csec] += 1
                            global_ct_sup_next_sector[nsec] += 1
                            global_ct_sup_stage[stage] += 1
                            global_ct_sup_tactic[tac] += 1
                    elif team == "TR":
                        rec["tr_all"] += 1
                        if slm:
                            tr_sup_total += 1
                            rec["tr_supervised"] += 1
                            rec["tr_supervised_by_role"][role] += 1
                            rec["tr_supervised_by_current_sector"][csec] += 1
                            rec["tr_supervised_by_plan_stage"][stage] += 1
                            global_tr_sup_role[role] += 1
                            global_tr_sup_sector[csec] += 1
                            global_tr_sup_stage[stage] += 1

                if team == "CT" and isinstance(sid, str) and sid.startswith("tr_"):
                    ct_tr_all_count += 1
                    if slm:
                        ct_tr_sup_count += 1
                    else:
                        ct_tr_nonsup_count += 1
                    ct_tr_by_spot[sid] += 1
                    ct_tr_by_role[role] += 1
                    ct_tr_by_stage[stage] += 1
                    ct_tr_by_sector[csec] += 1
                    ct_tr_by_next_sector[nsec] += 1
                    ct_tr_by_provenance[provs[i]] += 1
                    ct_tr_by_semantic[sems[i]] += 1
                    ct_tr_by_next_sector_source[nssrcs[i]] += 1
                    ct_tr_by_assigned_catalog[acats[i]] += 1
                    ct_tr_by_tactic_id[tac] += 1
                    ct_tr_by_state[states[i]] += 1
                    ct_tr_by_spot_loss_mask[str(slm)] += 1
                    ct_tr_by_confidence[f"{confs[i]:.4f}" if confs[i] is not None else "NULL"] += 1
                    ct_tr_by_dwell[dwells[i]] += 1
                    ct_tr_spot_x_role[f"{sid} | {role}"] += 1
                    ct_tr_spot_x_sector[f"{sid} | {csec}"] += 1

    # Convert Counters to sorted dicts and enforce 03-zero-support-is-na
    spots_list = []
    ct_zero_support_spots = []
    tr_zero_support_spots = []
    for sid in spot_ids:
        rec = per_spot[sid]
        ct_sup = rec["ct_supervised"]
        tr_sup = rec["tr_supervised"]
        if ct_sup == 0:
            ct_zero_support_spots.append(sid)
        if tr_sup == 0:
            tr_zero_support_spots.append(sid)
        spots_list.append(
            {
                "spot_id": sid,
                "catalog_side": rec["catalog_side"],
                "catalog_sector": rec["catalog_sector"],
                "catalog_bombsite": rec["catalog_bombsite"],
                "train_total": rec["train_total"],
                "ct_all": rec["ct_all"],
                "tr_all": rec["tr_all"],
                "ct_supervised": ct_sup,
                "ct_supervised_share": (
                    f"{ct_sup}/{ct_sup_total} ({100.0 * ct_sup / ct_sup_total:.4f}%)"
                    if ct_sup > 0 and ct_sup_total > 0
                    else "N/A"
                ),
                "tr_supervised": tr_sup,
                "tr_supervised_share": (
                    f"{tr_sup}/{tr_sup_total} ({100.0 * tr_sup / tr_sup_total:.4f}%)"
                    if tr_sup > 0 and tr_sup_total > 0
                    else "N/A"
                ),
                "ct_supervised_by_role": dict(rec["ct_supervised_by_role"].most_common()),
                "ct_supervised_by_current_sector": dict(rec["ct_supervised_by_current_sector"].most_common()),
                "ct_supervised_by_next_sector": dict(rec["ct_supervised_by_next_sector"].most_common()),
                "ct_supervised_by_plan_stage": dict(rec["ct_supervised_by_plan_stage"].most_common()),
                "ct_supervised_by_tactic_id": dict(rec["ct_supervised_by_tactic_id"].most_common()),
                "ct_supervised_by_plan_site": "N/A (NOT_PRESENT_IN_PARQUET_SCHEMA; tactic_id=DEFAULT_TACTIC)",
                "tr_supervised_by_role": dict(rec["tr_supervised_by_role"].most_common()),
                "tr_supervised_by_current_sector": dict(rec["tr_supervised_by_current_sector"].most_common()),
                "tr_supervised_by_plan_stage": dict(rec["tr_supervised_by_plan_stage"].most_common()),
            }
        )

    matrix_payload = {
        "artifact": "spot_label_matrix_2b104",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "split_scope": "train_only (validation and test excluded per 02-no-test-contamination)",
        "command": "python tools/phase3a_training/bundle_2b104_audit.py",
        "shards": shard_metas,
        "summary": {
            "train_rows_total": train_rows,
            "unmapped_position_train_rows": unmapped_train,
            "extra_non_catalog_spots": dict(extra_spots),
            "total_catalog_spots": len(spot_ids),
            "ct_supervised_total": ct_sup_total,
            "ct_supervised_active_spots": len(spot_ids) - len(ct_zero_support_spots),
            "ct_supervised_zero_support_spots_count": len(ct_zero_support_spots),
            "ct_supervised_zero_support_spots": ct_zero_support_spots,
            "tr_supervised_total": tr_sup_total,
            "tr_supervised_active_spots": len(spot_ids) - len(tr_zero_support_spots),
            "tr_supervised_zero_support_spots_count": len(tr_zero_support_spots),
            "tr_supervised_zero_support_spots": tr_zero_support_spots,
        },
        "global_ct_supervised_totals": {
            "by_role": dict(global_ct_sup_role.most_common()),
            "by_current_sector": dict(global_ct_sup_sector.most_common()),
            "by_next_sector": dict(global_ct_sup_next_sector.most_common()),
            "by_plan_stage": dict(global_ct_sup_stage.most_common()),
            "by_tactic_id": dict(global_ct_sup_tactic.most_common()),
            "by_plan_site": "N/A (NOT_PRESENT_IN_PARQUET_SCHEMA; tactic_id=DEFAULT_TACTIC)",
        },
        "global_tr_supervised_totals": {
            "by_role": dict(global_tr_sup_role.most_common()),
            "by_current_sector": dict(global_tr_sup_sector.most_common()),
            "by_plan_stage": dict(global_tr_sup_stage.most_common()),
        },
        "spots_53": spots_list,
    }

    ct_tr_payload = {
        "artifact": "ct_tr_spot_42015_aggregation",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "split_scope": "train_only (team == 'CT' and CandidateSpotId.startswith('tr_'))",
        "command": "python tools/phase3a_training/bundle_2b104_audit.py",
        "counts": {
            "ct_tr_all_train_rows": ct_tr_all_count,
            "ct_tr_supervised_rows": ct_tr_sup_count,
            "ct_tr_nonsupervised_rows": ct_tr_nonsup_count,
            "fraction_of_ct_supervised": (
                f"{ct_tr_sup_count}/{ct_sup_total} ({100.0 * ct_tr_sup_count / ct_sup_total:.4f}%)"
                if ct_sup_total > 0
                else "N/A"
            ),
        },
        "by_spot_id": {
            k: f"{v}/{ct_tr_all_count} ({100.0 * v / ct_tr_all_count:.4f}%)"
            for k, v in ct_tr_by_spot.most_common()
        },
        "by_role": dict(ct_tr_by_role.most_common()),
        "by_stage_plan_stage": dict(ct_tr_by_stage.most_common()),
        "by_sector_current_sector": dict(ct_tr_by_sector.most_common()),
        "by_next_sector": dict(ct_tr_by_next_sector.most_common()),
        "origem_do_exemplo": {
            "provenance_type": dict(ct_tr_by_provenance.most_common()),
            "semantic_type": dict(ct_tr_by_semantic.most_common()),
            "next_sector_source": dict(ct_tr_by_next_sector_source.most_common()),
            "expected_dwell_bucket": dict(ct_tr_by_dwell.most_common()),
        },
        "gerador": {
            "script": "tools/phase3a_training/materialize_full_temporal_index.py",
            "assigned_catalog_id": dict(ct_tr_by_assigned_catalog.most_common()),
            "tactic_id": dict(ct_tr_by_tactic_id.most_common()),
            "spot_assignment_rule": (
                "Nearest Euclidean distance from player current_pos to any of the 53 spots in "
                "mirage_spot_catalog_v3.json with threshold <= 180.0 units, WITHOUT filtering by spot.side (CT/TR/ANY)."
            ),
        },
        "motivo_de_selecao_do_label": {
            "PositioningState": dict(ct_tr_by_state.most_common()),
            "SpotLossMask": dict(ct_tr_by_spot_loss_mask.most_common()),
            "confidence": dict(ct_tr_by_confidence.most_common()),
            "explanation": (
                "materialize_full_temporal_index.py (lines 470-484 & 580) computes argmin Euclidean distance "
                "over all 53 catalog spots without checking team vs spot.side; when dist <= 180.0 and state != 'TRANSIT', "
                "it assigns CandidateSpotId = spot_ids[best_idx], confidence = 1.0, SpotLossMask = True."
            ),
        },
        "cross_tab_spot_x_role": dict(ct_tr_spot_x_role.most_common()),
        "cross_tab_spot_x_current_sector": dict(ct_tr_spot_x_sector.most_common()),
    }

    return matrix_payload, ct_tr_payload


def slice_lines(path: Path, start_line: int, end_line: int) -> str:
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    out = []
    for idx in range(start_line - 1, min(end_line, len(lines))):
        out.append(f"{idx + 1:4d}: {lines[idx]}")
    return "\n".join(out)


def build_item6_topk() -> tuple[dict[str, Any], str]:
    p = ANALYSIS_DIR / "sector_spot_topk_analysis.json"
    meta = file_meta(p, "REAL")
    data = json.loads(p.read_text(encoding="utf-8"))
    omitted_count = len(data.get("examples", []))
    filtered = {k: v for k, v in data.items() if k != "examples"}
    filtered["_omitted_field_note"] = (
        f"Field 'examples' ({omitted_count} individual mismatch samples) intentionally omitted per user request item 6; "
        f"SHA-256 above refers to the complete file on disk ({meta['bytes']} bytes)."
    )
    return meta, json.dumps(filtered, indent=2, ensure_ascii=False)


def build_item11_tactical_contracts() -> str:
    mirage_cat_path = REPO_ROOT / "src" / "CsBotManager" / "TacticalCatalogs" / "MirageTacticalCatalog.cs"
    tactic_dist_path = REPO_ROOT / "datasets" / "mirage_v2" / "tactic_distribution_v2.json"
    profile_path = PROFILE_PATH
    mat_path = REPO_ROOT / "src" / "CsBotManager" / "TacticalOrderMaterializer.cs"
    igl_path = REPO_ROOT / "src" / "CsBotManager" / "TacticalUtilityIglEngine.cs"

    parts = [
        "### Evidências de arquivos fonte (caminhos relativos e SHA-256):",
        json.dumps(
            [
                file_meta(mirage_cat_path, "REAL"),
                file_meta(tactic_dist_path, "REAL"),
                file_meta(profile_path, "REAL"),
                file_meta(mat_path, "REAL"),
                file_meta(igl_path, "REAL"),
            ],
            indent=2,
            ensure_ascii=False,
        ),
        "",
        "### 11.1 Planos CT disponíveis em MirageTacticalCatalog.cs (BuildCtCatalog, linhas 129-284) e contagem planejada A / Mid / B:",
        "- CT_STANDARD_2_1_2_BALANCED (formação 2-1-2): A=2 (A1_Anchor, A2_Support), Mid=1 (Mid_Controller), B=2 (B1_Anchor, B2_Support)",
        "- CT_2_1_2_HEAVY_ANCHOR_B (formação 2-1-2): A=2, Mid=1, B=2",
        "- CT_2_1_2_HEAVY_PALACE_RAMP_A (formação 2-1-2): A=2, Mid=1, B=2",
        "- CT_MID_AGGRESSIVE_DOMINANCE (formação 1-3-1): A=1 (A1_Anchor), Mid=3 (Mid_Controller, A2_Support, B2_Support), B=1 (B1_Anchor)",
        "- CT_ECO_STACK_GAMBLE_A (formação 3-1-1 / stack A): A=3 (A1_Anchor, A2_Support, Mid_Controller), Mid=1 (B2_Support), B=1 (B1_Anchor)",
        "- CT_ECO_STACK_GAMBLE_B (formação 1-1-3 / 3-1-1 stack B): A=1 (A1_Anchor), Mid=1 (A2_Support), B=3 (B1_Anchor, B2_Support, Mid_Controller)",
        "- CT_RETAKE_PASSIVE_SETUP (formação 2-1-2): A=2, Mid=1, B=2",
        "- Formação 2-2-1: NOT_PRESENT_IN_REPO (0 planos CT no catálogo; 0 ocorrências no dataset).",
        "",
        "### 11.2 Código integral de BuildCtCatalog() em src/CsBotManager/TacticalCatalogs/MirageTacticalCatalog.cs (linhas 129-284):",
        slice_lines(mirage_cat_path, 129, 284),
        "",
        "### 11.3 Validação de formação em TacticalOrderMaterializer.cs (linhas 543-630):",
        slice_lines(mat_path, 543, 630),
        "",
        "### 11.4 Frequência observada no dataset (datasets/mirage_v2/tactic_distribution_v2.json):",
        tactic_dist_path.read_text(encoding="utf-8"),
        "",
        "Nota de governança sobre frequências de 2-1-2 / 3-1-1 / 2-2-1 / stacks:",
        "- No dataset mirage_v2 (tactic_distribution_v2.json): CT_STANDARD_2_1_2_BALANCED representa 266/266 (100.00%) das entradas CT de train e 293/293 (100.00%) de validation; 3-1-1, 2-2-1, 1-3-1 e stacks têm 0/266 (0%) no dataset.",
        "- No catálogo C# (MirageTacticalCatalog.cs): 4/7 planos são 2-1-2, 1/7 é 1-3-1, 2/7 são stacks 3-1-1 (IsEcoStackGamble=true), 0/7 são 2-2-1.",
        "- Nota de runtime Shadow: os registros de treinamento nos shards Parquet têm tactic_id='DEFAULT_TACTIC' uniforme.",
        "",
        "### 11.5 Mapeamento de roles para spots:",
        "1) No contrato de 53 spots (src/CsBotManager/MapProfiles/de_mirage.json e mirage_spot_catalog_v3.json):",
        "   TODOS os 53 spots possuem exatamente allowed_roles = ['Anchor', 'Rotator', 'Support', 'Entry', 'Lurker'] (nenhuma restrição por role no JSON do mapa).",
        "2) No catálogo tático (MirageTacticalCatalog.cs), os CtFormationRole mapeiam para spots legados (InitialSpot -> ExecuteSpot):",
        "   - Mid_Controller: ct_mid_window_deep_awp -> ct_mid_window_crouch | ct_mid_window_crouch -> ct_mid_short_catwalk | ct_mid_connector_headshot -> ct_a_jungle_support | ct_a_firebox_oneanddone -> ct_a_triple_jiggle | ct_b_short_corner -> ct_b_market_window | ct_mid_window_crouch -> ct_a_jungle_support",
        "   - A1_Anchor: ct_a_ticket_passive -> ct_a_ticket_passive | ct_a_ticket_passive -> ct_a_triple_jiggle | ct_a_firebox_oneanddone -> ct_a_ticket_passive | ct_a_ninja_hide -> ct_a_firebox_oneanddone",
        "   - A2_Support: ct_a_stairs_cross -> ct_a_jungle_support | ct_a_jungle_support -> ct_a_stairs_cross | ct_a_stairs_cross -> ct_a_palace_close_poke | ct_mid_connector_headshot -> ct_a_stairs_cross | ct_a_palace_close_poke -> ct_a_stairs_cross | ct_mid_underpass_peek -> ct_mid_short_catwalk",
        "   - B1_Anchor: ct_b_bench_deep -> ct_b_site_default_crouch | ct_b_site_default_crouch -> ct_b_bench_deep | ct_b_van_peek -> ct_b_bench_deep | ct_b_van_peek -> ct_b_site_default_crouch | ct_b_bench_deep -> ct_b_market_door",
        "   - B2_Support: ct_b_van_peek -> ct_b_short_corner | ct_b_short_corner -> ct_b_market_window | ct_b_market_window -> ct_b_short_corner | ct_mid_short_catwalk -> ct_b_short_corner | ct_mid_connector_headshot -> ct_a_jungle_support | ct_b_site_default_crouch -> ct_b_short_corner | ct_b_market_window -> ct_b_site_default_crouch",
    ]
    return "\n".join(parts)


def build_item12_complementarity() -> str:
    ct_def_path = REPO_ROOT / "src" / "CsBotManager" / "CtDefenseController.cs"
    bias_path = ANALYSIS_DIR / "mid_spot_bias_root_cause.json"
    geom_path = ANALYSIS_DIR / "spot_complementarity_geometry_2b104.json"
    bias_data = json.loads(bias_path.read_text(encoding="utf-8"))
    q5_answer = next((q.get("answer") or {} for q in (bias_data.get("questions") or []) if q.get("id") == 5), {})
    geom = json.loads(geom_path.read_text(encoding="utf-8"))
    pairs = geom["pairs"]

    refs = [file_meta(ct_def_path, "REAL"), file_meta(bias_path, "REAL"), file_meta(geom_path, "INFERRED")]

    pair_lines = [
        "| # | Distância (u) | Spot A | Side A | Setor A | Spot B | Side B | Setor B | Par cross-side |",
        "|---|---|---|---|---|---|---|---|---|",
    ]
    for i, p in enumerate(pairs, start=1):
        pair_lines.append(
            f"| {i} | {p['distance_units']} | `{p['spot_a']}` | {p['side_a']} | {p['sector_a']} | "
            f"`{p['spot_b']}` | {p['side_b']} | {p['sector_b']} | {'SIM' if p['cross_side_pair'] else 'NÃO'} |"
        )

    parts = [
        "### Evidências de arquivos fonte (caminhos relativos e SHA-256):",
        json.dumps(refs, indent=2, ensure_ascii=False),
        "",
        "### 12.1 Catálogo formal de complementaridade / redundância / linhas de visão / entradas cobertas por spot:",
        "- Catálogo estruturado de complementaridade de spots (spots complementares, spots redundantes, "
        "linhas de visão cobertas, entradas cobertas): NOT_PRESENT_IN_REPO.",
        "- Busca executada em `src/CsBotManager/**/*.cs` e `tools/phase3a_training/*.py` por "
        "`complement|redundan|conflitant|conflict`. O único resultado semântico é "
        "`CtDefenseController.ApplyComplementaryCrossfire`, que define dois pares de crossfire fixos "
        "(item 12.2), não um catálogo.",
        "",
        "### 12.2 Regras existentes no código C#:",
        "1) Crossfire complementar hardcoded em `src/CsBotManager/CtDefenseController.cs` "
        "(`ApplyComplementaryCrossfire`, linhas 49-121):",
        "   - Só atua quando `plan.CtFormationAssignments.Count < 5` (senão delega para "
        "`TacticalOrderMaterializer.MaterializeCt212Orders`, preservando os 5 spots distintos da formação).",
        "   - Crossfire B (linhas 79-99): `b_van_behind_apps_hold` (PASSIVE_HOLD, HoldSiteLocked=true) × "
        "`b_short_pillar_hold_apps` (PASSIVE_HOLD, HoldSiteLocked=true).",
        "   - Crossfire A (linhas 102-120): `ct_a_stairs_cross` (PASSIVE_HOLD) × "
        "`ct_a_firebox_oneanddone` (ONE_AND_DONE).",
        slice_lines(ct_def_path, 49, 121),
        "",
        "2) Conflito de corredores na abertura (`OpeningRouteCanaryController.cs` / `CsBotManagerPlugin.cs`):",
        "   - Usa `ConflictGroup` e `CorridorDepartureQueue` para evitar colisão de saída/fila no mesmo "
        "corredor durante a abertura. Não é catálogo de linhas de visão nem de entradas de holds.",
        "",
        "### 12.3 Os 30 pares geométricos abaixo de 200 unidades (materializados, não `{}`):",
        "",
        f"- Artefato: `{geom['source_catalog']}` (SHA-256 `{geom['source_catalog_sha256']}`)",
        f"- Métrica: {geom['metric']}; limiar: {geom['threshold_units']} u",
        f"- Contagem: **{geom['pairs_under_threshold']} pares** em {53 * 52 // 2} pares possíveis "
        f"({100.0 * geom['pairs_under_threshold'] / (53 * 52 // 2):.4f}% do total de pares do catálogo de 53 spots).",
        f"- Pares cross-side: **{geom['cross_side_pairs']}**; same-side: **{geom['same_side_pairs']}**; "
        f"mesmo setor: **{geom['same_sector_pairs']}**.",
        f"- Natureza declarada: `{geom['nature']}` — {geom['nature_note']}",
        f"- Nota: {geom['interpretation_note']}",
        f"- Referência cruzada: `mid_spot_bias_root_cause.json` Q5 registra `pairs_under_200_units = "
        f"{q5_answer.get('pairs_under_200_units', 'N/A')}` com apenas "
        f"{len(q5_answer.get('examples') or [])} exemplos; a lista completa dos "
        f"{geom['pairs_under_threshold']} pares está na tabela abaixo e no artefato dedicado.",
        "",
        *pair_lines,
    ]
    return "\n".join(parts)


def main() -> None:
    spots = load_53_spots()
    matrix_payload, ct_tr_payload = aggregate_parquet_train(spots)

    OUT_MATRIX_JSON.write_text(json.dumps(matrix_payload, indent=2, ensure_ascii=False), encoding="utf-8")
    OUT_CT_TR_JSON.write_text(json.dumps(ct_tr_payload, indent=2, ensure_ascii=False), encoding="utf-8")

    # Assemble single TXT bundle
    sections: list[tuple[int, str, dict[str, Any] | list[dict[str, Any]] | None, str]] = []

    def add_json_file(num: int, title: str, path: Path, nature: str = "REAL") -> None:
        meta = file_meta(path, nature)
        content = path.read_text(encoding="utf-8")
        sections.append((num, title, meta, content))

    # 1..5
    add_json_file(1, "training_label_distribution_audit.json completo", ANALYSIS_DIR / "training_label_distribution_audit.json")
    add_json_file(2, "mid_spot_bias_root_cause.json completo", ANALYSIS_DIR / "mid_spot_bias_root_cause.json")
    add_json_file(3, "decoder_comparison.json completo", ANALYSIS_DIR / "decoder_comparison.json")
    add_json_file(4, "joint_decoder_metrics.json completo", ANALYSIS_DIR / "joint_decoder_metrics.json")
    add_json_file(5, "joint_threshold_grid_simulation.json completo", ANALYSIS_DIR / "joint_threshold_grid_simulation.json")

    # 6
    meta6, content6 = build_item6_topk()
    sections.append((6, "sector_spot_topk_analysis.json (resumo + distribuições agregadas, sem 'examples')", meta6, content6))

    # 7
    mat_py = REPO_ROOT / "tools" / "phase3a_training" / "materialize_full_temporal_index.py"
    item7_notes = [
        "NOTA TÉCNICA SOBRE ITEM 7:",
        "- get_spot_macro(): linhas 79-90 de tools/phase3a_training/materialize_full_temporal_index.py.",
        "- Seleção do label de spot (nearest Euclidean <= 180.0 u): linhas 470-484.",
        "- Validação CT/TR do spot: AUSENTE no código (nenhuma checagem de spot['side'] vs team).",
        "- Geração das linhas supervisionadas (spot_loss_mask = candidate_spot_id != 'UNMAPPED_POSITION' and state != 'TRANSIT'): linha 580; record completo: linhas 590-633.",
        "",
        "=== CONTEÚDO INTEGRAL: tools/phase3a_training/materialize_full_temporal_index.py ===",
        mat_py.read_text(encoding="utf-8"),
    ]
    sections.append((7, "Código completo que materializa os labels de spot", file_meta(mat_py, "REAL"), "\n".join(item7_notes)))

    # 8
    cfg_p = REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "full_training" / "frozen_training_config.json"
    cw_p = REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "full_training" / "class_weights.json"
    mod_p = REPO_ROOT / "tools" / "phase3a_training" / "positioning_model_v2.py"
    run_p = REPO_ROOT / "tools" / "phase3a_training" / "run_full_training_marco_2b3.py"
    dl_p = REPO_ROOT / "tools" / "phase3a_training" / "canonical_temporal_dataloader.py"
    item8_text = "\n".join(
        [
            "### 8.1 frozen_training_config.json:",
            cfg_p.read_text(encoding="utf-8"),
            "",
            "### 8.2 class_weights.json:",
            cw_p.read_text(encoding="utf-8"),
            "",
            "### 8.3 Losses por cabeça e pesos (tools/phase3a_training/positioning_model_v2.py, linhas 290-408):",
            slice_lines(mod_p, 290, 408),
            "",
            "### 8.4 Seeds, split, DataLoader, batch composition, early stopping e métrica de seleção de checkpoint (tools/phase3a_training/run_full_training_marco_2b3.py):",
            "-- Seeds (linha 78):",
            slice_lines(run_p, 75, 85),
            "",
            "-- compute_composite_score (linhas 224-245):",
            slice_lines(run_p, 224, 245),
            "",
            "-- DataLoader / batch_size / shuffle (linhas 615-635):",
            slice_lines(run_p, 615, 635),
            "",
            "-- Early stopping e checkpoint selection por val_composite (linhas 920-960):",
            slice_lines(run_p, 920, 960),
            "",
            "### 8.5 canonical_collate_fn e política de shuffle por split (tools/phase3a_training/canonical_temporal_dataloader.py, linhas 510-560):",
            slice_lines(dl_p, 510, 560),
        ]
    )
    sections.append(
        (
            8,
            "Configuração de treino (losses, pesos, class_weights, sampler, batch, split, seed, early stopping, checkpoint metric)",
            [
                file_meta(cfg_p, "REAL"),
                file_meta(cw_p, "REAL"),
                file_meta(mod_p, "REAL"),
                file_meta(run_p, "REAL"),
                file_meta(dl_p, "REAL"),
            ],
            item8_text,
        )
    )

    # 9
    mirror_p = ANALYSIS_DIR / "spot_side_supervision_mirror_2b104.json"
    item9_text = "\n".join(
        [
            "### 9.1 Matriz completa dos 53 spots — CT supervisionado / TR supervisionado / role / sector / stage / plan site",
            "",
            OUT_MATRIX_JSON.read_text(encoding="utf-8"),
            "",
            "### 9.2 Contagem espelhada (correção C6) — TR supervisionado com spot de side=CT",
            "",
            "- Definição: linhas `train` com `SpotLossMask = true` e spot alvo cujo `side` no catálogo "
            "difere do time da linha. O materializador não valida CT/TR.",
            "- Nota sobre denominadores: `training_label_distribution_audit.json` conta "
            "`ct_rows_labeled_with_tr_spot = 42015` pelo **prefixo do SpotId** (`tr_*`). A contagem por "
            "**side do catálogo** resulta em `42066` linhas CT supervisionadas (diferença de 51 linhas "
            "em spots de side=TR cujo id não começa com `tr_`: `a_palace_balcony_tr`, "
            "`a_palace_deep_room`). Ambas as definições são válidas e estão declaradas.",
            "",
            mirror_p.read_text(encoding="utf-8"),
        ]
    )
    sections.append(
        (
            9,
            "Distribuição completa dos 53 labels (CT sup, TR sup, role, sector, stage, plan site) + contagem espelhada",
            [file_meta(OUT_MATRIX_JSON, "REAL"), file_meta(mirror_p, "REAL")],
            item9_text,
        )
    )

    # 10
    sections.append(
        (
            10,
            "As 42.015 linhas CT com label tr_* agregadas",
            file_meta(OUT_CT_TR_JSON, "REAL"),
            OUT_CT_TR_JSON.read_text(encoding="utf-8"),
        )
    )

    # 11
    sections.append((11, "Contratos de formação tática", None, build_item11_tactical_contracts()))

    # 12
    sections.append((12, "Catálogo ou regras de complementaridade existentes", None, build_item12_complementarity()))

    # 13
    dec_cs = REPO_ROOT / "src" / "CsBotManager" / "JointSectorSpotDecoder.cs"
    findings_p = ANALYSIS_DIR / "findings.json"
    findings_data = json.loads(findings_p.read_text(encoding="utf-8"))
    nfp = findings_data.get("null_filter_policy") or {}
    item13_text = "\n".join(
        [
            "### 13.1 Declaração explícita (correção C5) — filtros físicos nulos no decoder conjunto Shadow",
            "",
            json.dumps(nfp, indent=2, ensure_ascii=False),
            "",
            "### 13.2 Código integral de src/CsBotManager/JointSectorSpotDecoder.cs",
            "",
            dec_cs.read_text(encoding="utf-8"),
        ]
    )
    sections.append(
        (13, "Código atual do JointSectorSpotDecoder.cs + política de filtros nulos", file_meta(dec_cs, "REAL"), item13_text)
    )

    # 14
    tst_cs = REPO_ROOT / "tests" / "CsBotManager.Tests" / "JointDecoder2B104Tests.cs"
    sections.append((14, "JointDecoder2B104Tests.cs completo", file_meta(tst_cs, "REAL"), tst_cs.read_text(encoding="utf-8")))

    # 15
    ph_p = ANALYSIS_DIR / "protected_hashes.json"
    bd_p = ANALYSIS_DIR / "baseline_delta_analysis.json"
    item15_text = "\n".join(
        [
            "### 15.1 protected_hashes.json:",
            ph_p.read_text(encoding="utf-8"),
            "",
            "### 15.2 baseline_delta_analysis.json:",
            bd_p.read_text(encoding="utf-8"),
        ]
    )
    sections.append((15, "protected_hashes.json e baseline_delta_analysis.json", [file_meta(ph_p, "REAL"), file_meta(bd_p, "REAL")], item15_text))

    # 16 — classificação final (C7) + correções aplicadas (C1..C7)
    manifest_p = ANALYSIS_DIR / "corrections_manifest_2b104.json"
    final_cls = findings_data.get("final_classification") or {}
    item16_text = "\n".join(
        [
            "### 16.1 Classificação final",
            "",
            f"**`{final_cls.get('code', 'N/A')}`**",
            "",
            json.dumps(final_cls, indent=2, ensure_ascii=False),
            "",
            "> O veredito de fase `JOINT_DECODER_DIVERSITY_FAILED` permanece registrado como sintoma medido. "
            "A classificação final nomeia a causa de origem do sintoma. Nenhuma autoridade neural, "
            "threshold, peso, ONNX ou retreino foi alterado neste marco.",
            "",
            "### 16.2 Manifesto das correções C1–C7 aplicadas nesta revisão",
            "",
            manifest_p.read_text(encoding="utf-8"),
        ]
    )
    sections.append(
        (
            16,
            "Classificação final POSITIONING_SPOT_TARGET_MATERIALIZATION_INVALID + manifesto de correções",
            [file_meta(findings_p, "REAL"), file_meta(manifest_p, "REAL")],
            item16_text,
        )
    )

    # Write bundle TXT
    lines_out = [
        "================================================================================",
        "CSBOT — BUNDLE DE AUDITORIA MARCO 2B.10.4 (ITENS 1 A 15 + CORREÇÕES C1–C7)",
        f"Gerado em (UTC): {datetime.now(timezone.utc).isoformat()}",
        "Comando gerador: python tools/phase3a_training/bundle_2b104_audit.py",
        "Natureza predominante: REAL (artefatos de captura/treino/código do repositório); campos ausentes",
        "marcados como N/A, NOT_PRESENT_IN_REPO ou NOT_EVALUATED conforme o caso.",
        "================================================================================",
        "",
        "REVISÃO 2B.10.4.1 — CORREÇÕES APLICADAS:",
        "  C1  Seção 12.3 preenchida com os 30 pares geométricos (< 200 u) materializados",
        "      em spot_complementarity_geometry_2b104.json (antes a seção saía vazia).",
        "  C2  protected_hashes.json: nav_graph (JSON) separado de nav_mesh_graph_src (.cs);",
        "      opening_route_controller_src no caminho correto (OpeningRouteCanaryController.cs);",
        "      comparação de hash apenas entre o MESMO arquivo (bloco comparison_integrity).",
        "  C3  Declaração de testes: TWO_NEW_FAILURES_REMAIN_UNCLASSIFIED (alegação de",
        "      PRE_EXISTING retirada por falta de classificação causal).",
        "  C4  team_distribution_violation: NOT_EVALUATED (nenhuma formação de cinco CTs",
        "      foi comparada ao plano).",
        "  C5  Declaração explícita: o decoder conjunto Shadow aceita null nos filtros",
        "      físicos (fail-open); uso autoritativo futuro deve ser fail-closed.",
        "  C6  Contagem espelhada: TR supervisionado com spot de side=CT.",
        "  C7  Classificação final: POSITIONING_SPOT_TARGET_MATERIALIZATION_INVALID.",
        "",
        "ESTRUTURA: os 15 itens originais estão nas seções 01–15; a seção 16 registra a",
        "classificação final e o manifesto de correções (corrections_manifest_2b104.json).",
        "================================================================================",
        "",
        "ÍNDICE DAS SEÇÕES:",
    ]
    for num, title, _, _ in sections:
        lines_out.append(f"  [{num:02d}] {title}")
    lines_out.append("")

    for num, title, meta, body in sections:
        lines_out.extend(
            [
                "================================================================================",
                f"SEÇÃO {num:02d} — {title}",
                "================================================================================",
            ]
        )
        if meta is not None:
            lines_out.append("METADADOS DE EVIDÊNCIA:")
            lines_out.append(json.dumps(meta, indent=2, ensure_ascii=False))
            lines_out.append("")
        lines_out.append(body.rstrip())
        lines_out.append("")

    OUT_TXT.write_text("\n".join(lines_out), encoding="utf-8")
    txt_meta = file_meta(OUT_TXT, "REAL")
    print(
        json.dumps(
            {
                "status": "PASS",
                "bundle_txt": txt_meta,
                "spot_label_matrix": file_meta(OUT_MATRIX_JSON, "REAL"),
                "ct_tr_42015": file_meta(OUT_CT_TR_JSON, "REAL"),
                "ct_tr_all_train_rows": ct_tr_payload["counts"]["ct_tr_all_train_rows"],
                "ct_tr_supervised_rows": ct_tr_payload["counts"]["ct_tr_supervised_rows"],
                "ct_supervised_total": matrix_payload["summary"]["ct_supervised_total"],
                "tr_supervised_total": matrix_payload["summary"]["tr_supervised_total"],
            },
            indent=2,
            ensure_ascii=False,
        )
    )


if __name__ == "__main__":
    main()
