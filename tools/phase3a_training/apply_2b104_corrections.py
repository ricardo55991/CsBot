#!/usr/bin/env python3
"""MARCO 2B.10.4 - correcoes 2B.10.4.1 exigidas pelo usuario.

Aplica, de forma deterministica e auditavel, as sete correcoes solicitadas:

  C1  Secao 12.3 do bundle com os 30 pares geometricos (< 200 u) materializados em
      spot_complementarity_geometry_2b104.json (antes a secao saia com `{}`).
  C2  protected_hashes.json: `nav_graph` (JSON) separado de `nav_mesh_graph_src` (.cs),
      `opening_route_controller_src` no caminho correto e comparacao estritamente
      por chave/arquivo identico (ver emit_2b104_evidence.py).
  C3  Declaracao de testes: TWO_NEW_FAILURES_REMAIN_UNCLASSIFIED (sem alegar
      pre-existencia sem classificacao causal).
  C4  team_distribution_violation: NOT_EVALUATED (nenhuma formacao de 5 CTs foi
      comparada ao plano).
  C5  Declaracao de politica de filtros fisicos nulos do decoder Shadow
      (fail-open hoje, fail-closed obrigatorio em uso autoritativo futuro).
  C6  Contagem espelhada: TR supervisionado com spot side=CT.
  C7  Classificacao final: POSITIONING_SPOT_TARGET_MATERIALIZATION_INVALID.

Nao altera ONNX, pesos, thresholds, catalogo de spots, rotas nem datasets.
"""

from __future__ import annotations

import hashlib
import itertools
import json
import math
from datetime import datetime, timezone
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
ANALYSIS = (
    REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_authority_canary_v1"
    / "ct_single"
    / "joint_decoder_analysis_v1"
)
CATALOG = REPO / "datasets" / "mirage_v2" / "contracts" / "mirage_spot_catalog_v3.json"
PARQUET_DIR = REPO / "datasets" / "mirage_v2" / "positioning_v2_full_temporal"

GEOMETRY_OUT = ANALYSIS / "spot_complementarity_geometry_2b104.json"
MIRROR_OUT = ANALYSIS / "spot_side_supervision_mirror_2b104.json"
MANIFEST_OUT = ANALYSIS / "corrections_manifest_2b104.json"

PROXIMITY_THRESHOLD_UNITS = 200.0


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def load(p: Path) -> dict:
    return json.loads(p.read_text(encoding="utf-8"))


def dump(p: Path, obj: dict) -> None:
    p.write_text(json.dumps(obj, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


# --------------------------------------------------------------------------- C1
def build_geometry_artifact() -> dict:
    cat = load(CATALOG)
    spots = cat["spots"]
    pairs = []
    for a, b in itertools.combinations(spots, 2):
        dist = math.dist((a["x"], a["y"], a["z"]), (b["x"], b["y"], b["z"]))
        if dist < PROXIMITY_THRESHOLD_UNITS:
            pairs.append(
                {
                    "distance_units": round(dist, 2),
                    "spot_a": a["id"],
                    "spot_b": b["id"],
                    "side_a": a["side"],
                    "side_b": b["side"],
                    "sector_a": a["sector"],
                    "sector_b": b["sector"],
                    "same_sector": a["sector"] == b["sector"],
                    "cross_side_pair": a["side"] != b["side"],
                }
            )
    pairs.sort(key=lambda r: r["distance_units"])
    n = len(pairs)
    payload = {
        "artifact": "spot_complementarity_geometry_2b104",
        "marco": "2B.10.4",
        "correction": "C1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "INFERRED",
        "nature_note": (
            "INFERRED: proximidade geometrica derivada aritmeticamente do catalogo "
            "de 53 spots. NAO e um catalogo de complementaridade tatica validado."
        ),
        "source_catalog": "datasets/mirage_v2/contracts/mirage_spot_catalog_v3.json",
        "source_catalog_sha256": sha256_file(CATALOG),
        "command": "python tools/phase3a_training/apply_2b104_corrections.py",
        "metric": "distancia euclidiana 3D entre centros dos spots (x, y, z)",
        "threshold_units": PROXIMITY_THRESHOLD_UNITS,
        "pairs_under_threshold": n,
        "pairs_under_threshold_fraction": f"{n}/{53 * 52 // 2} ({100.0 * n / (53 * 52 // 2):.4f}% dos pares possiveis)",
        "cross_side_pairs": sum(1 for p in pairs if p["cross_side_pair"]),
        "same_side_pairs": sum(1 for p in pairs if not p["cross_side_pair"]),
        "same_sector_pairs": sum(1 for p in pairs if p["same_sector"]),
        "interpretation_note": (
            "Proximidade geometrica NAO implica duplicacao semantica nem complementaridade: "
            "serve apenas como triagem. Nao existe no repositorio catalogo de spots "
            "complementares/redundantes/conflitantes, linhas de visao cobertas ou entradas cobertas "
            "(NOT_PRESENT_IN_REPO)."
        ),
        "pairs": pairs,
    }
    dump(GEOMETRY_OUT, payload)
    return payload


# --------------------------------------------------------------------------- C6
def build_mirror_artifact() -> dict:
    import pyarrow.compute as pc
    import pyarrow.parquet as pq

    cat = load(CATALOG)
    side_by_spot = {s["id"]: s["side"] for s in cat["spots"]}
    sector_by_spot = {s["id"]: s["sector"] for s in cat["spots"]}

    shards = sorted(PARQUET_DIR.glob("shard_*.parquet"))
    cols = ["split", "team", "CandidateSpotId", "SpotLossMask", "role", "plan_stage", "current_sector"]

    ct_sup_total = 0
    tr_sup_total = 0
    ct_sup_tr_side = 0
    tr_sup_ct_side = 0
    ct_sup_tr_side_by_spot: dict[str, int] = {}
    tr_sup_ct_side_by_spot: dict[str, int] = {}
    ct_sup_tr_side_by_role: dict[str, int] = {}
    tr_sup_ct_side_by_role: dict[str, int] = {}

    for shard in shards:
        pf = pq.ParquetFile(shard)
        for batch in pf.iter_batches(batch_size=131072, columns=cols):
            sub = batch.filter(pc.equal(batch.column("split"), "train"))
            if sub.num_rows == 0:
                continue
            d = sub.to_pydict()
            for i in range(sub.num_rows):
                sid = d["CandidateSpotId"][i]
                if not d["SpotLossMask"][i] or sid not in side_by_spot:
                    continue
                team = d["team"][i]
                side = side_by_spot[sid]
                role = d["role"][i]
                if team == "CT":
                    ct_sup_total += 1
                    if side == "TR":
                        ct_sup_tr_side += 1
                        ct_sup_tr_side_by_spot[sid] = ct_sup_tr_side_by_spot.get(sid, 0) + 1
                        ct_sup_tr_side_by_role[role] = ct_sup_tr_side_by_role.get(role, 0) + 1
                elif team == "TR":
                    tr_sup_total += 1
                    if side == "CT":
                        tr_sup_ct_side += 1
                        tr_sup_ct_side_by_spot[sid] = tr_sup_ct_side_by_spot.get(sid, 0) + 1
                        tr_sup_ct_side_by_role[role] = tr_sup_ct_side_by_role.get(role, 0) + 1

    def ordered(counter: dict[str, int]) -> dict[str, int]:
        return dict(sorted(counter.items(), key=lambda kv: kv[1], reverse=True))

    payload = {
        "artifact": "spot_side_supervision_mirror_2b104",
        "marco": "2B.10.4",
        "correction": "C6",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "split_scope": "train_only",
        "command": "python tools/phase3a_training/apply_2b104_corrections.py",
        "definition": (
            "Contagem espelhada: linhas supervisionadas (SpotLossMask=true) cujo spot alvo tem "
            "side no catalogo diferente do time da linha. O materializador nao valida CT/TR."
        ),
        "totals": {
            "ct_supervised_total": ct_sup_total,
            "ct_supervised_with_spot_side_TR": ct_sup_tr_side,
            "ct_supervised_with_spot_side_TR_fraction": (
                f"{ct_sup_tr_side}/{ct_sup_total} ({100.0 * ct_sup_tr_side / ct_sup_total:.4f}%)"
                if ct_sup_total
                else "N/A"
            ),
            "tr_supervised_total": tr_sup_total,
            "tr_supervised_with_spot_side_CT": tr_sup_ct_side,
            "tr_supervised_with_spot_side_CT_fraction": (
                f"{tr_sup_ct_side}/{tr_sup_total} ({100.0 * tr_sup_ct_side / tr_sup_total:.4f}%)"
                if tr_sup_total
                else "N/A"
            ),
        },
        "tr_supervised_with_spot_side_CT_by_spot": ordered(tr_sup_ct_side_by_spot),
        "tr_supervised_with_spot_side_CT_by_role": ordered(tr_sup_ct_side_by_role),
        "ct_supervised_with_spot_side_TR_by_spot": ordered(ct_sup_tr_side_by_spot),
        "ct_supervised_with_spot_side_TR_by_role": ordered(ct_sup_tr_side_by_role),
        "sector_of_mirrored_tr_spots": {
            sid: sector_by_spot.get(sid) for sid in ordered(tr_sup_ct_side_by_spot)
        },
        "conclusion": (
            "A contaminacao de lado e BIDIRECIONAL: alem das linhas CT rotuladas com spots TR, "
            "existem linhas TR supervisionadas com spots de side=CT. Ambas derivam da mesma regra "
            "de vizinho mais proximo sem checagem de lado."
        ),
    }
    dump(MIRROR_OUT, payload)
    return payload


# --------------------------------------------------------------------------- C4
TEAM_DIST_NOTE = (
    "NOT_EVALUATED: nenhuma formacao de cinco CTs foi comparada ao plano neste marco. "
    "O decoder conjunto opera por amostra individual de bot; a distribuicao planejada "
    "A/MID/B (2-1-2, 1-3-1, 3-1-1) nao foi confrontada com a formacao executada em runtime. "
    "Atribuir 0 violacoes 'por construcao' seria uma afirmacao sem medicao."
)


def patch_team_distribution() -> list[str]:
    patched = []

    p = ANALYSIS / "joint_decoder_metrics.json"
    d = load(p)
    before = d.get("team_distribution_violation")
    d["team_distribution_violation"] = "NOT_EVALUATED"
    d["team_distribution_violation_status"] = "NOT_EVALUATED"
    d["team_distribution_violation_evaluated"] = False
    d["team_distribution_violation_value_previous"] = before
    d["team_distribution_note"] = TEAM_DIST_NOTE
    dump(p, d)
    patched.append(p.name)

    p = ANALYSIS / "decoder_comparison.json"
    d = load(p)
    inv = d.get("required_joint_invariants") or {}
    if "team_distribution_violation_zero" in inv:
        inv.pop("team_distribution_violation_zero")
    inv["team_distribution_violation"] = "NOT_EVALUATED"
    d["required_joint_invariants"] = inv
    d.setdefault("required_joint_invariants_notes", {})["team_distribution_violation"] = TEAM_DIST_NOTE
    dump(p, d)
    patched.append(p.name)

    p = ANALYSIS / "findings.json"
    d = load(p)
    inv = d.get("invariants") or {}
    if "team_distribution_violation_zero" in inv:
        inv.pop("team_distribution_violation_zero")
    inv["team_distribution_violation"] = "NOT_EVALUATED"
    d["invariants"] = inv
    lims = [x for x in (d.get("limitations") or []) if "team_distribution_violation" not in x]
    lims.append(TEAM_DIST_NOTE)
    d["limitations"] = lims
    dump(p, d)
    patched.append(p.name)

    return patched


# --------------------------------------------------------------------------- C3
def patch_test_classification() -> list[str]:
    p = ANALYSIS / "baseline_delta_analysis.json"
    d = load(p)
    d["test_classification"] = "TWO_NEW_FAILURES_REMAIN_UNCLASSIFIED"
    d["preexisting_claim_withdrawn"] = True
    d["preexisting_claim_withdrawn_reason"] = (
        "A versao anterior deste artefato e do relatorio afirmava que ambas as falhas novas eram "
        "PRE_EXISTING sem classificacao causal completa. Achados reais: "
        "`ZeroAccountingResidue` falha com e sem a classe nova (joint) e tambem sem TrCanary, "
        "porem o artefato que ele valida (`runtime_round_sequence.json`) foi criado DEPOIS do TRX "
        "de baseline, portanto a comparacao temporal nao permite afirmar pre-existencia; "
        "`CtCannotSelectTOnlySpot` passa isolado e sem TrCanary, e falha apenas com TrCanary no "
        "mesmo processo, o que indica interferencia de colecao mas nao esta provado por experimento "
        "isolado com ordem controlada. Nenhuma das duas e atribuivel ao 2B.10.4, mas nenhuma esta "
        "classificada."
    )
    d["causal_attribution"] = "INSUFFICIENT_EVIDENCE_TO_ATTRIBUTE_OR_EXONERATE"
    d["unclassified_new_failure_count"] = len(d.get("new_failures") or [])
    dump(p, d)
    return [p.name]


# --------------------------------------------------------------------------- C5/C7
NULL_FILTER_DECLARATION = {
    "component": "JointSectorSpotDecoder (Shadow)",
    "current_behaviour": "FAIL_OPEN_BY_DESIGN",
    "declaration": (
        "O decoder conjunto aceita null nos filtros fisicos por spot. "
        "`JointDecoderInput.SpotReachable`, `RouteCertified` e `RoleCompatible` sao "
        "`bool?` e o codigo trata null como 'nao avaliado => nao bloqueia' "
        "(comentarios nas linhas 24, 27 e 30 de src/CsBotManager/JointSectorSpotDecoder.cs). "
        "Logo, uma amostra sem fisica disponivel pode ser promovida a candidata."
    ),
    "shadow_risk": (
        "Em Shadow isso e aceitavel apenas porque nao ha autoridade: o resultado e telemetria. "
        "Ainda assim, qualquer metrica de 'elegibilidade' infla quando os filtros chegam nulos."
    ),
    "authoritative_requirement": (
        "Uso autoritativo futuro DEVE ser fail-closed: null em filtro fisico implica rejeicao "
        "explicita do candidato (motivo tipado, ex. NEURAL_PHYSICAL_FILTER_UNAVAILABLE), "
        "nunca aceitacao silenciosa. A mudanca exige marco proprio, testes negativos e "
        "autorizacao humana."
    ),
    "code_anchors": [
        "src/CsBotManager/JointSectorSpotDecoder.cs:24 — SpotReachable (null = nao avaliada => nao bloqueia)",
        "src/CsBotManager/JointSectorSpotDecoder.cs:27 — RouteCertified (null = nao avaliada => nao bloqueia)",
        "src/CsBotManager/JointSectorSpotDecoder.cs:30 — RoleCompatible (null = nao avaliada => nao bloqueia)",
        "src/CsBotManager/JointSectorSpotDecoder.cs:111-112 — MergeMask devolve a outra mascara quando uma e null",
    ],
    "evidence_label": "AGENT_REVIEWED",
}

FINAL_CLASSIFICATION = {
    "code": "POSITIONING_SPOT_TARGET_MATERIALIZATION_INVALID",
    "scope": "dataset de treino (spot head) / marco 2B.10.4",
    "supersedes_verdict": False,
    "relationship_to_verdict": (
        "O veredito de fase `JOINT_DECODER_DIVERSITY_FAILED` permanece valido como sintoma medido. "
        "A classificacao final nomeia a causa de origem: o ALVO de spot usado no treino e invalido, "
        "portanto a cabeca de spot aprendeu um alvo contaminado e nenhum ajuste de decoder ou "
        "threshold pode corrigir o vies na origem."
    ),
    "supporting_facts": [
        "materialize_full_temporal_index.py (linhas 470-484) escolhe o spot por vizinho mais proximo "
        "com limiar de 180.0 u sobre os 53 spots, sem comparar spot.side com o time da linha.",
        "106.423 linhas CT supervisionadas em train; 42.015/106.423 (39,4792%) tem label de spot com side=TR.",
        "Contagem espelhada (spot_side_supervision_mirror_2b104.json): linhas TR supervisionadas com spot side=CT.",
        "SpotLossMask (linha 580) depende apenas de candidate_spot_id != UNMAPPED_POSITION e state != TRANSIT, "
        "nunca da coerencia de lado.",
        "class_weights.json nao possui chave de spot: a cabeca de spot treina sem peso por classe.",
        "O vies de mid_catwalk_short/mid_underground_sub surge nos logits (Q1: raw_top1 == masked_top1 em 2998/2998), "
        "nao nas mascaras nem na selecao pos-argmax.",
    ],
    "consequences": [
        "Nenhum novo threshold, alpha/beta ou regra de diversidade pode tornar o alvo valido.",
        "Qualquer grant autoritativo sobre este checkpoint permanece bloqueado.",
        "Correcao exige re-materializacao do label de spot com validacao de lado + retreino, em marco proprio.",
    ],
    "not_authorized_in_this_marco": [
        "retreinar",
        "alterar ONNX/pesos",
        "alterar thresholds",
        "conceder autoridade neural",
        "iniciar MLMove V2",
    ],
}


def patch_findings_declarations() -> list[str]:
    p = ANALYSIS / "findings.json"
    d = load(p)
    d["null_filter_policy"] = NULL_FILTER_DECLARATION
    d["final_classification"] = FINAL_CLASSIFICATION
    dump(p, d)
    return [p.name]


def main() -> int:
    before = {}
    targets = [
        "joint_decoder_metrics.json",
        "decoder_comparison.json",
        "findings.json",
        "baseline_delta_analysis.json",
    ]
    for name in targets:
        fp = ANALYSIS / name
        before[name] = {"sha256": sha256_file(fp), "bytes": fp.stat().st_size}

    geom = build_geometry_artifact()
    mirror = build_mirror_artifact()
    patched_a = patch_team_distribution()
    patched_b = patch_test_classification()
    patched_c = patch_findings_declarations()

    after = {}
    for name in targets:
        fp = ANALYSIS / name
        after[name] = {"sha256": sha256_file(fp), "bytes": fp.stat().st_size}

    manifest = {
        "artifact": "corrections_manifest_2b104",
        "marco": "2B.10.4",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "command": "python tools/phase3a_training/apply_2b104_corrections.py",
        "corrections": {
            "C1_section_12_3_30_geometric_pairs": {
                "artifact": GEOMETRY_OUT.relative_to(REPO).as_posix(),
                "pairs": geom["pairs_under_threshold"],
                "sha256": sha256_file(GEOMETRY_OUT),
            },
            "C2_protected_hashes_file_identity": {
                "applied_in": "tools/phase3a_training/emit_2b104_evidence.py",
                "rule": "watched_sources derivado de input_snapshot.json; comparacao apenas entre o MESMO caminho; "
                        "nav_graph (JSON) e nav_mesh_graph_src (.cs) sao chaves distintas.",
            },
            "C3_test_classification": {
                "value": "TWO_NEW_FAILURES_REMAIN_UNCLASSIFIED",
                "artifact": "baseline_delta_analysis.json",
            },
            "C4_team_distribution": {
                "value": "NOT_EVALUATED",
                "artifacts": patched_a,
            },
            "C5_null_filter_policy": {
                "value": "FAIL_OPEN_BY_DESIGN (Shadow) -> FAIL_CLOSED obrigatorio em uso autoritativo",
                "artifact": "findings.json:null_filter_policy",
            },
            "C6_mirrored_side_supervision": {
                "artifact": MIRROR_OUT.relative_to(REPO).as_posix(),
                "tr_supervised_with_spot_side_CT": mirror["totals"]["tr_supervised_with_spot_side_CT"],
                "sha256": sha256_file(MIRROR_OUT),
            },
            "C7_final_classification": {
                "value": FINAL_CLASSIFICATION["code"],
                "artifact": "findings.json:final_classification",
            },
        },
        "patched_artifacts": [
            {
                "path": (ANALYSIS / n).relative_to(REPO).as_posix(),
                "sha256_before": before[n]["sha256"],
                "bytes_before": before[n]["bytes"],
                "sha256_after": after[n]["sha256"],
                "bytes_after": after[n]["bytes"],
            }
            for n in sorted(set(patched_a) | set(patched_b) | set(patched_c))
        ],
        "protected_artifacts_untouched": [
            "models/positioning/de_mirage_positioning_hybrid_v2.onnx",
            "models/positioning/positioning_transformer_hybrid_v2.onnx.data",
            "datasets/mirage_v2/contracts/mirage_spot_catalog_v3.json",
            "datasets/mirage_v2/positioning_v2_full_temporal/*.parquet",
            "src/CsBotManager/MapProfiles/de_mirage.json",
            "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
        ],
        "thresholds_changed": False,
        "onnx_changed": False,
        "retrained": False,
        "authority_granted": False,
    }
    dump(MANIFEST_OUT, manifest)

    print(
        json.dumps(
            {
                "status": "PASS",
                "geometry_pairs": geom["pairs_under_threshold"],
                "tr_sup_ct_side": mirror["totals"]["tr_supervised_with_spot_side_CT"],
                "ct_sup_tr_side": mirror["totals"]["ct_supervised_with_spot_side_TR"],
                "patched": sorted(set(patched_a) | set(patched_b) | set(patched_c)),
                "final_classification": FINAL_CLASSIFICATION["code"],
                "manifest_sha256": sha256_file(MANIFEST_OUT),
            },
            indent=2,
            ensure_ascii=False,
        )
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
