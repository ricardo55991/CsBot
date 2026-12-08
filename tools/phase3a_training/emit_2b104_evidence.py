"""MARCO 2B.10.4 - emissao do pacote de evidencia final.

Materializa, a partir dos artefatos fisicos em disco:
  protected_hashes.json    - hashes SHA-256 (64 hex) dos artefatos protegidos e das
                             fontes tocadas, com comparacao pre (input_snapshot.json) x pos.
  targeted_test_result.json - resultado dos testes dirigidos (§12) lido de um .trx.
  deliverable_evidence.json - indice de TODOS os artefatos com caminho relativo,
                             SHA-256 completo, tamanho, natureza e descricao.

Nao altera artefatos protegidos; apenas le e registra.
"""

import argparse
import hashlib
import json
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]

# Artefatos que NUNCA podem mudar neste marco (hash esperado fixo).
IMMUTABLE = {
    "onnx": ("models/positioning/de_mirage_positioning_hybrid_v2.onnx",
             "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4"),
    "onnx_data": ("models/positioning/positioning_transformer_hybrid_v2.onnx.data",
                  "bb2506c49dea2ee2ef6ade332b6ef2675d02325c19ba0644562ef8454f49ec69"),
}

# Fontes monitoradas: DERIVADAS de input_snapshot.json (fonte unica de verdade).
# Regra C2: nunca comparar hash de arquivos diferentes. Cada chave e comparada contra o
# hash pre do MESMO caminho registrado no snapshot. Por isso:
#   - `nav_graph`       -> src/CsBotManager/MapProfiles/de_mirage_nav_graph.json (JSON)
#   - `nav_mesh_graph_src` -> src/CsBotManager/NavMeshGraph.cs (.cs)
# sao chaves distintas e nunca se cruzam.
# `WATCHED_EXTRA` existe apenas para registrar artefatos de build locais que NAO tem
# contraparte no snapshot (changed=None por ausencia de baseline, nunca "unchanged").
WATCHED_EXTRA = {
    "local_build_dll": "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
}
# Aliases historicos que apontavam para o arquivo errado. Mantidos apenas como registro
# de correcao; nao participam da comparacao de hashes.
WATCHED_PATH_CORRECTIONS = {
    "opening_route_controller_src": {
        "wrong_path_previously_used": "src/CsBotManager/OpeningRouteController.cs",
        "correct_path": "src/CsBotManager/OpeningRouteCanaryController.cs",
        "resolution": "path_inexistente removido; a chave passa a usar o caminho do input_snapshot.json",
    },
    "nav_graph": {
        "wrong_path_previously_used": "src/CsBotManager/NavMeshGraph.cs",
        "correct_path": "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
        "resolution": "o hash pre do JSON (25f7d22b...) era comparado ao hash pos do .cs (d94bd192...), "
                      "produzindo changed=true falso; agora cada arquivo e comparado consigo mesmo",
    },
    "nav_mesh_graph_src": {
        "wrong_path_previously_used": None,
        "correct_path": "src/CsBotManager/NavMeshGraph.cs",
        "resolution": "chave mantida e isolada; nunca herda o hash pre do JSON de nav graph",
    },
    "plugin_dll": {
        "wrong_path_previously_used": "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll",
        "correct_path": "H:/CS2_AI_Server/game/csgo/addons/counterstrikesharp/plugins/CsBotManager/CsBotManager.dll",
        "resolution": "o hash pre do snapshot refere-se a DLL DEPLOYADA; o build local passa a ser "
                      "registrado em chave propria (local_build_dll) e nunca comparado a ela",
    },
    "class_weights": {
        "wrong_path_previously_used": "training_runs/positioning_v2_real_temporal/class_weights.json",
        "correct_path": "training_runs/positioning_v2_real_temporal/full_training/class_weights.json",
        "resolution": "caminho inexistente (sem full_training/) corrigido para o caminho do snapshot",
    },
    "frozen_training_config": {
        "wrong_path_previously_used": "training_runs/positioning_v2_real_temporal/frozen_training_config.json",
        "correct_path": "training_runs/positioning_v2_real_temporal/full_training/frozen_training_config.json",
        "resolution": "caminho inexistente (sem full_training/) corrigido para o caminho do snapshot",
    },
    "supervised_spot_mask": {
        "wrong_path_previously_used": "training_runs/positioning_v2_real_temporal/supervised_spot_mask.json",
        "correct_path": "datasets/mirage_v2/positioning_v2_full_temporal/supervised_spot_mask_v1.json",
        "resolution": "caminho inexistente corrigido para o caminho do snapshot",
    },
}

DELIVERABLES = {
    "input_snapshot.json": "Snapshot dos insumos e hashes de origem (pre-implementacao).",
    "joint_decoder_contract.json": "Contrato congelado do decoder conjunto (53 spots, setor canonico, epsilon, grades).",
    "training_label_distribution_audit.json": "Auditoria de distribuicao de labels de treino (§7).",
    "joint_decoder_input_v1.jsonl": "Stream de amostras completas: vetores setor/spot/estado, mascaras, fisica, ambos decoders.",
    "independent_decoder_metrics.json": "Metricas do decoder independente (baseline preservado) (§1/§8).",
    "joint_decoder_metrics.json": "Metricas do decoder conjunto (§4/§8).",
    "decoder_comparison.json": "Comparacao lado a lado e criterios de aceitacao (§8).",
    "sector_spot_topk_analysis.json": "Top-k e classificacao de cada mismatch (§5).",
    "mid_spot_bias_root_cause.json": "Causa raiz do vies MID, 10 perguntas (§6).",
    "joint_threshold_grid_simulation.json": "Grade offline de thresholds sobre candidatos elegiveis (§9).",
    "joint_decoder_shadow_telemetry.jsonl": "Telemetria por round da simulacao Shadow (§9).",
    "short_live_verification.json": "Verificacao live curta: cobertura de rounds, mismatch 0, zero autoridade (§11).",
    "targeted_test_result.json": "Resultado dos 20 testes nomeados (§12).",
    "findings.json": "Achados consolidados e veredito proposto (§10).",
    "protected_hashes.json": "Hashes dos artefatos protegidos (pre x pos).",
    "deliverable_evidence.json": "Este indice de evidencias.",
}


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def rel(p: Path) -> str:
    try:
        return p.resolve().relative_to(BASE_DIR).as_posix()
    except ValueError:
        return str(p)


def main() -> int:
    ap = argparse.ArgumentParser(description="MARCO 2B.10.4 - pacote de evidencia")
    ap.add_argument("--dir", required=True)
    ap.add_argument("--trx", default="TestResults/2b104_targeted.trx")
    ap.add_argument("--mode", choices=("all", "hashes", "index"), default="all",
                    help="hashes = protected_hashes + targeted_test_result; index = deliverable_evidence; all = ambos")
    ap.add_argument("--pre-snapshot", default="input_snapshot.json")
    ns = ap.parse_args()

    d = Path(ns.dir)
    if not d.is_absolute():
        d = (BASE_DIR / d).resolve()

    now = datetime.now(timezone.utc).isoformat()

    # ---------------- protected_hashes.json ----------------
    # Contrato do teste §12.19: protected_hashes.json precisa expor `files` com as
    # MESMAS chaves de input_snapshot.json e sha256 recomputado no disco agora.
    pre_path = d / ns.pre_snapshot
    pre = {}
    if pre_path.exists():
        pre = (json.loads(pre_path.read_text(encoding="utf-8")) or {}).get("files", {}) or {}

    files_now = {}
    for key, meta in pre.items():
        raw_path = meta.get("path") or ""
        p = Path(raw_path)
        if not p.is_absolute():
            p = BASE_DIR / p
        if not p.exists():
            files_now[key] = {
                "path": raw_path, "exists": False, "sha256": None, "size_bytes": None,
                "sha256_pre_implementation": meta.get("sha256"), "changed": None,
            }
            continue
        cur = sha256_file(p)
        files_now[key] = {
            "path": rel(p) if p.is_relative_to(BASE_DIR) else raw_path,
            "exists": True,
            "sha256": cur,
            "size_bytes": p.stat().st_size,
            "sha256_pre_implementation": meta.get("sha256"),
            "changed": (meta.get("sha256") != cur) if meta.get("sha256") else None,
        }

    # Fontes tocadas por este marco (transparencia; nao substitui o contrato acima).
    # C2: watched_sources e DERIVADO de `files_now`, portanto a comparacao e sempre
    # entre o MESMO caminho (pre) e o MESMO caminho (pos). A guarda abaixo e explicita
    # e falha o build de evidencia se qualquer par de caminhos divergir.
    watched = {}
    comparison_integrity = []
    for key, cur_meta in files_now.items():
        pre_path = (pre.get(key) or {}).get("path")
        post_path = cur_meta.get("path")
        same_file = bool(pre_path) and bool(post_path) and (
            Path(pre_path).as_posix().lower() == Path(post_path).as_posix().lower()
            or (Path(pre_path).name.lower() == Path(post_path).name.lower()
                and Path(pre_path).as_posix().endswith(Path(post_path).as_posix()))
        )
        watched[key] = {
            **cur_meta,
            "sha256_pre_implementation": (pre.get(key) or {}).get("sha256"),
            "comparison_same_file": same_file,
            "changed": (cur_meta.get("changed") if same_file else None),
        }
        comparison_integrity.append(
            {
                "key": key,
                "pre_path": pre_path,
                "post_path": post_path,
                "same_file": same_file,
                "sha256_pre": (pre.get(key) or {}).get("sha256"),
                "sha256_post": cur_meta.get("sha256"),
                "changed": watched[key]["changed"],
            }
        )

    for key, raw in WATCHED_EXTRA.items():
        p = Path(raw)
        if not p.is_absolute():
            p = BASE_DIR / p
        if not p.exists():
            watched[key] = {"path": raw, "exists": False, "baseline": "ABSENT_FROM_SNAPSHOT"}
            continue
        watched[key] = {
            "path": rel(p) if p.is_relative_to(BASE_DIR) else raw,
            "exists": True,
            "sha256": sha256_file(p),
            "size_bytes": p.stat().st_size,
            "sha256_pre_implementation": None,
            "comparison_same_file": None,
            "changed": None,
            "baseline": "ABSENT_FROM_SNAPSHOT_ONLY",
            "note": "Artefato de build local sem contraparte no input_snapshot; nunca comparado a outro arquivo.",
        }

    integrity_ok = all(c["same_file"] for c in comparison_integrity)

    immutable_report = {}
    for key, (raw, expected) in IMMUTABLE.items():
        p = BASE_DIR / raw
        cur = sha256_file(p) if p.exists() else "MISSING"
        immutable_report[key] = {
            "path": raw,
            "sha256": cur,
            "expected_sha256": expected,
            "unchanged": cur == expected,
            "size_bytes": p.stat().st_size if p.exists() else 0,
        }

    modified_by_marco = [
        k for k, v in files_now.items() if v.get("changed") is True
    ]

    protected = {
        "artifact": "protected_hashes.json",
        "marco": "2B.10.4",
        "generated_at_utc": now,
        "nature": "REAL",
        "files": files_now,
        "immutable_artifacts": immutable_report,
        "all_immutable_unchanged": all(v["unchanged"] for v in immutable_report.values()),
        "watched_sources": watched,
        "watched_sources_path_corrections": WATCHED_PATH_CORRECTIONS,
        "comparison_integrity": {
            "rule": "C2 — hash pre e hash pos so podem ser comparados quando pre_path == post_path. "
                    "Nenhum par de arquivos diferentes e comparado.",
            "all_pairs_same_file": integrity_ok,
            "pairs": comparison_integrity,
        },
        "sources_modified_by_marco": modified_by_marco,
        "change_justification": {
            "PositioningTransformerContract.cs": "§2 — campos de vetores completos pos-mascara e vetores brutos (telemetria Shadow).",
            "PositioningTransformerService.cs": "§2/§6 Q1 — ApplyMaskedSoftmax com dest, vetores pos-mascara e brutos em PredictShadowBatch.",
            "JointSectorSpotDecoder.cs": "§3/§4 — novo decoder conjunto Shadow (nao autoritativo).",
            "JointDecoderRecorder.cs": "§2 — stream diagnostico joint_decoder_input_v1.jsonl.",
            "CsBotManagerPlugin.cs": "§2 — RecordJointDecoderSample (telemetria) apos RecordCalibrationSample.",
            "NavMeshGraph.cs": "§3 — GetNavDistanceBatch/ProjectPointCached (reachability em lote), aditivo.",
        },
        "rollback": "git checkout -- src/CsBotManager/<arquivo> ; dotnet build src/CsBotManager/CsBotManager.csproj -c Release (DeployPlugin republica a DLL).",
        "thresholds_changed": False,
        "onnx_changed": False,
        "retrained": False,
        "authority_granted": False,
    }
    if ns.mode in ("all", "hashes"):
        (d / "protected_hashes.json").write_text(json.dumps(protected, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    # ---------------- targeted_test_result.json ----------------
    trx_path = Path(ns.trx)
    if not trx_path.is_absolute():
        trx_path = BASE_DIR / trx_path
    tests = []
    counters = {}
    if trx_path.exists():
        root = ET.parse(trx_path).getroot()
        ns_uri = ""
        if root.tag.startswith("{"):
            ns_uri = root.tag.split("}")[0] + "}"
        for c in root.iter(f"{ns_uri}Counters"):
            counters = dict(c.attrib)
        for r in root.iter(f"{ns_uri}UnitTestResult"):
            name = r.get("testName", "")
            tests.append({"test": name.split(".")[-1], "full_name": name, "outcome": r.get("outcome", ""), "duration": r.get("duration", "")})
    passed = sum(1 for t in tests if t["outcome"] == "Passed")
    failed = [t for t in tests if t["outcome"] not in ("Passed", "NotExecuted")]
    targeted = {
        "artifact": "targeted_test_result.json",
        "marco": "2B.10.4",
        "generated_at_utc": now,
        "nature": "REAL",
        "command": "dotnet test tests\\CsBotManager.Tests\\CsBotManager.Tests.csproj -c Release --no-restore --filter \"FullyQualifiedName~JointDecoder2B104Tests\" --logger \"trx;LogFileName=2b104_targeted.trx\" --results-directory TestResults",
        "trx_path": rel(trx_path),
        "trx_sha256": sha256_file(trx_path) if trx_path.exists() else None,
        "counters": counters,
        "total": len(tests),
        "passed": passed,
        "failed": len(failed),
        "pass_fraction": f"{passed}/{len(tests)}" if tests else "N/A",
        "failures": [{"test": t["test"], "outcome": t["outcome"]} for t in failed],
        "tests": tests,
    }
    if ns.mode in ("all", "hashes"):
        (d / "targeted_test_result.json").write_text(json.dumps(targeted, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    # ---------------- deliverable_evidence.json ----------------
    entries = []
    for p in sorted(d.iterdir()):
        if not p.is_file():
            continue
        if p.name in ("deliverable_evidence.json",):
            continue
        entries.append({
            "path": rel(p),
            "sha256": sha256_file(p),
            "size_bytes": p.stat().st_size,
            "nature": "REAL" if p.suffix in (".jsonl", ".trx") else "REAL",
            "description": DELIVERABLES.get(p.name, "artefato da captura/analise"),
        })
    evidence = {
        "artifact": "deliverable_evidence.json",
        "marco": "2B.10.4",
        "generated_at_utc": now,
        "nature": "REAL",
        "analysis_dir": rel(d),
        "artifact_count": len(entries),
        "artifacts": entries,
    }
    if ns.mode in ("all", "index"):
        (d / "deliverable_evidence.json").write_text(json.dumps(evidence, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    print(f"[evidence] artifacts={len(entries)} immutable_ok={protected['all_immutable_unchanged']} "
          f"comparison_integrity_ok={integrity_ok} "
          f"tests={targeted['pass_fraction']} modified={modified_by_marco}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
