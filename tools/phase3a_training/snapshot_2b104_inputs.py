"""MARCO 2B.10.4 - snapshot de entrada, hashes protegidos e contrato do decoder conjunto.

Materializa em <out-dir>:
  input_snapshot.json      - hashes SHA-256 verificados no disco ANTES da captura
  joint_decoder_contract.json - contrato semantico congelado usado pelo decoder conjunto

Nao altera nada em runtime e nao escreve fora de <out-dir>.
"""

import argparse
import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]

SERVER = Path(r"H:\CS2_AI_Server")
DLL = (SERVER / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" /
       "CsBotManager" / "CsBotManager.dll")
ONNX = SERVER / "models" / "positioning" / "de_mirage_positioning_hybrid_v2.onnx"
ONNX_DATA = SERVER / "models" / "positioning" / "positioning_transformer_hybrid_v2.onnx.data"

SRC = BASE_DIR / "src" / "CsBotManager"
DATASET = BASE_DIR / "datasets" / "mirage_v2" / "positioning_v2_full_temporal"

FILES = {
    "opening_route_controller_src": SRC / "OpeningRouteCanaryController.cs",
    "nav_graph": SRC / "MapProfiles" / "de_mirage_nav_graph.json",
    "map_profile": SRC / "MapProfiles" / "de_mirage.json",
    "spot_semantic_contract_generated": SRC / "PositioningSpotSemanticContract.Generated.cs",
    "positioning_transformer_contract": SRC / "PositioningTransformerContract.cs",
    "positioning_transformer_service": SRC / "PositioningTransformerService.cs",
    "runtime_round_identity_tracker": SRC / "RuntimeRoundIdentityTracker.cs",
    "positioning_authority_eligibility_gate": SRC / "PositioningAuthorityEligibilityGate.cs",
    "positioning_one_bot_canary_controller": SRC / "PositioningOneBotCanaryController.cs",
    "csbot_manager_plugin": SRC / "CsBotManagerPlugin.cs",
    "joint_sector_spot_decoder": SRC / "JointSectorSpotDecoder.cs",
    "joint_decoder_recorder": SRC / "JointDecoderRecorder.cs",
    "nav_mesh_graph_src": SRC / "NavMeshGraph.cs",
    "onnx": ONNX,
    "onnx_data": ONNX_DATA,
    "plugin_dll": DLL,
    "dataset_manifest": DATASET / "dataset_manifest.json",
    "supervised_spot_mask": DATASET / "supervised_spot_mask_v1.json",
    "class_weights": BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "full_training" / "class_weights.json",
    "frozen_training_config": BASE_DIR / "training_runs" / "positioning_v2_real_temporal" / "full_training" / "frozen_training_config.json",
}


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def read_cs_array(path: Path, name: str):
    import re
    src = path.read_text(encoding="utf-8")
    m = re.search(name + r"\s*=\s*\{(.*?)\};", src, re.S)
    if not m:
        return []
    return re.findall(r'"([^"]*)"', m.group(1))


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out-dir", required=True)
    ns = ap.parse_args()

    out = Path(ns.out_dir)
    if not out.is_absolute():
        out = (BASE_DIR / out).resolve()
    out.mkdir(parents=True, exist_ok=True)

    files = {}
    for key, path in FILES.items():
        if not path.exists():
            files[key] = {"path": str(path), "exists": False, "sha256": None, "size_bytes": None}
            continue
        files[key] = {
            "path": str(path),
            "exists": True,
            "size_bytes": path.stat().st_size,
            "sha256": sha256_file(path),
        }

    now = datetime.now(timezone.utc).isoformat()
    snapshot = {
        "artifact": "input_snapshot.json",
        "marco": "2B.10.4",
        "captured_at_utc": now,
        "nature": "REAL",
        "note": "hashes verificados diretamente no disco antes da captura; base de comparacao pos-captura",
        "files": files,
    }
    (out / "input_snapshot.json").write_text(json.dumps(snapshot, indent=2) + "\n", encoding="utf-8")

    generated = SRC / "PositioningSpotSemanticContract.Generated.cs"
    spots = read_cs_array(generated, "CanonicalSpotIds")
    sectors = read_cs_array(generated, "NeuralSectors")
    contract_cs = SRC / "PositioningTransformerContract.cs"
    classifications = read_cs_array(contract_cs, "V2SpotClassifications")
    ct_rules = read_cs_array(contract_cs, "V2CtRules")
    tr_rules = read_cs_array(contract_cs, "V2TRules")

    contract = {
        "artifact": "joint_decoder_contract.json",
        "marco": "2B.10.4",
        "generated_at_utc": now,
        "nature": "REAL",
        "decoder": {
            "name": "JointSectorSpotDecoder",
            "authority": "SHADOW_ONLY",
            "joint_score": "alpha * ln(max(eps, P_sector(canonicalSector(spot)))) + beta * ln(max(eps, P_spot(spot)))",
            "epsilon": 1e-6,
            "alpha_live": 1.0,
            "beta_live": 1.0,
            "alpha_grid": [0.5, 1.0, 1.5],
            "beta_grid": [0.5, 1.0, 1.5],
            "selected_sector": "SECTOR CANONICO DO SPOT ESCOLHIDO (coerencia por construcao)",
            "guards": {
                "SECTOR_PROBABILITY_ZERO": "probabilidade exata 0 no setor canonico (classe mascarada)",
                "SPOT_PROBABILITY_ZERO": "probabilidade exata 0 no spot elegivel",
                "NO_ELIGIBLE_CANDIDATE": "nenhum spot passa mascara/fisica/papel",
                "CONTRACT_SHAPE_MISMATCH": "vetores com dimensao invalida",
            },
            "thresholds_applied": False,
        },
        "sector_classes": ["A", "B", "MID", "CT", "T"],
        "spot_count": len(spots),
        "spots": [
            {
                "index": i,
                "spot_id": spots[i],
                "canonical_sector": sectors[i] if i < len(sectors) else "UNKNOWN",
                "v2_classification": classifications[i] if i < len(classifications) else "UNKNOWN",
                "ct_rule": ct_rules[i] if i < len(ct_rules) else "UNKNOWN",
                "tr_rule": tr_rules[i] if i < len(tr_rules) else "UNKNOWN",
            }
            for i in range(len(spots))
        ],
        "allowed_roles_by_index_source": "PositioningSpotSemanticContract.Generated.cs::AllowedRolesByIndex",
        "source_hashes": {
            "spot_semantic_contract_generated": files["spot_semantic_contract_generated"]["sha256"],
            "positioning_transformer_contract": files["positioning_transformer_contract"]["sha256"],
        },
    }
    (out / "joint_decoder_contract.json").write_text(json.dumps(contract, indent=2) + "\n", encoding="utf-8")

    print(f"SNAPSHOT dir={out}")
    for key, meta in files.items():
        state = meta["sha256"][:12] if meta["sha256"] else "MISSING"
        print(f"  {key}={state}")
    print(f"  spots={len(spots)} sectors={sorted(set(sectors))}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
