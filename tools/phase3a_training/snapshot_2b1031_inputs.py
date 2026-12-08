"""MARCO 2B.10.3.1 - snapshot de entrada e contrato de identidade v2 (pre-captura).

Materializa em <out-dir>:
  input_snapshot.json                    - hashes SHA-256 de arquivos protegidos antes da captura
  runtime_round_identity_contract_v2.json - contrato dos tres dominios de identidade

Nao altera nada em runtime.
"""

import argparse
import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parents[2]

SERVER = Path(r"H:\CS2_AI_Server")
DLL = SERVER / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager" / "CsBotManager.dll"
ONNX = SERVER / "models" / "positioning" / "de_mirage_positioning_hybrid_v2.onnx"
ONNX_DATA = SERVER / "models" / "positioning" / "positioning_transformer_hybrid_v2.onnx.data"

SRC = BASE_DIR / "src" / "CsBotManager"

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
    "onnx": ONNX,
    "onnx_data": ONNX_DATA,
    "plugin_dll": DLL,
}


def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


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

    snapshot = {
        "artifact": "input_snapshot.json",
        "marco": "2B.10.3.1",
        "captured_at_utc": datetime.now(timezone.utc).isoformat(),
        "nature": "REAL",
        "note": "hashes verificados diretamente no disco antes da captura; base de comparacao pos-captura",
        "files": files,
    }
    (out / "input_snapshot.json").write_text(json.dumps(snapshot, indent=2) + "\n", encoding="utf-8")

    contract = {
        "artifact": "runtime_round_identity_contract_v2.json",
        "marco": "2B.10.3.1",
        "nature": "REAL",
        "identity_domains": {
            "ScoreRoundId": {
                "source": "ct_score + tr_score + 1 (placar)",
                "consumers": [
                    "Opening Route Planner",
                    "corridor queue",
                    "passive departure holds",
                    "full team schedule",
                    "opening canary guard sessions",
                ],
                "forbidden_consumers": ["neural freeze-end clock", "stability window key", "lease key"],
            },
            "InternalRoundId": {
                "source": "RoundLifecycleManager (roundRecord.InternalRoundId)",
                "consumers": ["correlation", "calibration provenance", "audit"],
            },
            "RuntimeRoundInstanceId": {
                "source": "incrementado SOMENTE no primeiro FreezeEnd canonico da instancia",
                "consumers": [
                    "PositioningAuthorityEligibilityGate window key",
                    "neural freeze-end clock key",
                    "canary lease key",
                    "calibration RuntimeRoundInstanceId",
                ],
                "monotonic": True,
                "issued_range": "1..N",
            },
        },
        "admission_states": {
            "PROVISIONAL": "RoundStart jogavel sem FreezeEnd; nenhum ID consumido",
            "ADMITTED": "primeiro FreezeEnd canonico consumiu o proximo RuntimeRoundInstanceId",
            "REJECTED_STUB": "RoundEnd sem FreezeEnd; nao consome ID, nao conta para captura, nao gera amostra",
        },
        "freeze_end_rules": {
            "first": "COMMIT do RuntimeRoundInstanceId",
            "duplicate": "DUPLICATE_FREEZE_END_EVENT; nao incrementa, nao reescreve relogio, nao reabre janela",
            "after_restart": "WindowReopened na MESMA instancia; nao cria ID novo",
            "without_provisional": "NoActiveProvisional; PRE-LIVE e registrado sem invalidar; pos-admissao e fatal",
        },
        "correlation": {
            "fields": ["RunId", "RuntimeRoundInstanceId", "InternalRoundId", "ScoreRoundId", "Team", "BotSlot"],
            "fail_closed_reason": "ROUND_CORRELATION_UNKNOWN",
        },
    }
    (out / "runtime_round_identity_contract_v2.json").write_text(
        json.dumps(contract, indent=2) + "\n", encoding="utf-8")

    print(f"SNAPSHOT dir={out}")
    for key, meta in files.items():
        state = meta["sha256"][:12] if meta["sha256"] else "MISSING"
        print(f"  {key}={state}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
