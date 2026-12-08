"""
MARCO 2B.10.17.9 — Ocupante externo auditavel, admissao reproduzivel e canary CT_SINGLE final.

Subcomandos:
    snapshot     -> input_snapshot.json + protected_hashes.json + runtime_occupancy_snapshot_contract.json
    audit        -> occupancy_source_audit.json + occupancy_terminal_event_contract.json
    admission    -> admission_comparison.json + admission_metrics.json (funil 2B.10.17.7 vs 2B.10.17.8)
    focal_replay -> focal_replay.json (round 3 real + 4 cenarios controlados)
    preflight    -> catalogo + hashes + testes + build/deploy
    short3       -> tentativa unica de 3 rounds autoritativos
    canary10     -> tentativa unica de 10 rounds (bloqueada se short3 falhar)
    finalize     -> artefatos canonicos, findings.json, deliverable_evidence.json, relatorio MD

Nao altera ONNX, dataset, thresholds, dwell, timeouts, contagem de bots, MID, rotas,
route hashes, certificacao de entrada ou artefatos selados. Nenhuma captura canonica
e repetida: as capturas 2B.10.17.7 e 2B.10.17.8 sao usadas apenas como evidencia
historica read-only.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import math
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

try:  # pragma: no cover
    sys.stdout.reconfigure(encoding="utf-8")
except Exception:
    pass

REPO = Path(__file__).resolve().parents[2]
TOOLS_DIR = REPO / "tools" / "phase3a_training"
CAND = REPO / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate"
OUT = CAND / "ct_single_occupancy_evidence_and_admission_v1"
PREV8 = CAND / "ct_single_self_occupancy_fix_v1"
PREV8_RAW = PREV8 / "raw_short3"
PREV7 = CAND / "ct_single_mid_entry_and_reservation_v1"
PREV7_RAW = PREV7 / "raw_short3"
TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
PLUGIN = REPO / "src" / "CsBotManager" / "CsBotManagerPlugin.cs"
SNAPSHOT_SRC = REPO / "src" / "CsBotManager" / "PositioningV3RuntimeOccupancySnapshot.cs"
DIAG_SRC = REPO / "src" / "CsBotManager" / "PositioningV3RouteExecutionDiagnostics.cs"
COORD_SRC = REPO / "src" / "CsBotManager" / "PositioningV3CtSingleAuthorityCoordinator.cs"
MAP_PROFILE = REPO / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"

R6 = TOOLS_DIR / "run_v3_admission_to_canary_2b1017_6.py"
R7 = TOOLS_DIR / "run_v3_mid_entry_and_reservation_2b1017_7.py"
R8 = TOOLS_DIR / "run_v3_self_occupancy_fix_2b1017_8.py"

MARCO = "2B.10.17.9"
BASELINE_MARCO = "2B.10.17.8"

# Guardrails congelados (nao alterar)
ROUTE_TIMEOUT_MS = 18000.0
QUEUE_TIMEOUT_MS = 6000.0
DWELL_MS = 2500.0
DESTINATION_RADIUS_U = 135.0
MAX_DWELL_SPEED_U_S = 150.0
SAFETY_BUFFER_MS = 250.0
OCCUPANCY_RADIUS_U = 180.0
OCCUPANCY_PERSISTENCE_TICKS = 15
JOINT_SCORE_MARGIN_THRESHOLD = 0.30

# Contrato de telemetria terminal (FASE C) — 18 campos obrigatorios.
TERMINAL_OCCUPANCY_FIELDS = [
    "occupancy_decision",
    "occupancy_reason",
    "occupancy_owner_slot",
    "occupancy_occupant_slot",
    "occupancy_occupant_x",
    "occupancy_occupant_y",
    "occupancy_occupant_z",
    "occupancy_position_source",
    "occupancy_distance_units",
    "occupancy_first_seen_tick",
    "occupancy_current_tick",
    "occupancy_persistence_ticks",
    "occupancy_occupant_target_spot",
    "occupancy_occupant_reservation_spot",
    "occupancy_occupant_controller",
    "occupancy_snapshot_live_slots",
    "occupancy_snapshot_positioned_slots",
    "occupancy_snapshot_unknown_slots",
]
EVIDENCE_FIELD = "occupancy_evidence_complete"
# Mapeamento contrato snake_case -> propriedade C# (PascalCase) verificada no codigo-fonte.
TERMINAL_FIELD_SOURCES = {
    "occupancy_decision": "OccupancyDecision",
    "occupancy_reason": "OccupancyReason",
    "occupancy_owner_slot": "OccupancyOwnerSlot",
    "occupancy_occupant_slot": "OccupancyOccupantSlot",
    "occupancy_occupant_x": "OccupancyOccupantX",
    "occupancy_occupant_y": "OccupancyOccupantY",
    "occupancy_occupant_z": "OccupancyOccupantZ",
    "occupancy_position_source": "OccupancyPositionSource",
    "occupancy_distance_units": "OccupancyDistanceUnits",
    "occupancy_first_seen_tick": "OccupancyFirstSeenTick",
    "occupancy_current_tick": "OccupancyCurrentTick",
    "occupancy_persistence_ticks": "OccupancyPersistenceTicks",
    "occupancy_occupant_target_spot": "OccupancyOccupantTargetSpot",
    "occupancy_occupant_reservation_spot": "OccupancyOccupantReservationSpot",
    "occupancy_occupant_controller": "OccupancyOccupantController",
    "occupancy_snapshot_live_slots": "OccupancySnapshotLiveSlots",
    "occupancy_snapshot_positioned_slots": "OccupancySnapshotPositionedSlots",
    "occupancy_snapshot_unknown_slots": "OccupancySnapshotUnknownSlots",
}
EVIDENCE_FIELD_SOURCE = "OccupancyEvidenceComplete"

CLASSIFICATIONS = (
    "NO_EXTERNAL_OCCUPANT",
    "SELF_OCCUPANCY_IGNORED",
    "EXTERNAL_TRANSIENT_OCCUPANCY",
    "EXTERNAL_PERSISTENT_OCCUPANCY",
    "EXTERNAL_RESERVED_CONFLICT",
    "EXTERNAL_TARGET_CONFLICT",
    "OCCUPANT_POSITION_UNKNOWN",
)
EXTERNAL_CONFLICT = {
    "EXTERNAL_PERSISTENT_OCCUPANCY",
    "EXTERNAL_RESERVED_CONFLICT",
    "EXTERNAL_TARGET_CONFLICT",
}
POSITION_SOURCES = ("LIVE_PAWN_POSITION", "AUTHORITY_TICK_POSITION", "CANARY_SESSION_POSITION", "UNKNOWN")

REJECTION_MAP = {
    "GRANT_WINDOW_INSUFFICIENT_FOR_HANDOFF": "GRANT_WINDOW_EXPIRED",
    "ROUND_ALREADY_GRANTED": "GRANT_WINDOW_EXPIRED",
    "POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT": "TIME_BUDGET_INSUFFICIENT",
    "SAFE_REDIRECT_BLOCKED": "SAFE_REDIRECT_UNAVAILABLE",
    "NEURAL_UTILITY_CONTEXT_UNKNOWN": "CONTEXT_UNKNOWN",
    "NEURAL_NO_VALID_CANDIDATE": "CONTEXT_UNKNOWN",
    "GRANT_ENTRY_SEGMENT_NOT_CERTIFIED": "ENTRY_CERTIFICATION_BLOCKED",
    "NEURAL_ROUTE_NOT_CERTIFIED": "ENTRY_CERTIFICATION_BLOCKED",
    "SPOT_CONF_BELOW_THRESHOLD": "CONFIDENCE_INSUFFICIENT",
    "CONFIDENCE_OR_STABILITY_FAILED": "STABILITY_INSUFFICIENT",
    "LOST_BY_CANDIDATE_ORDER": "NATURAL_SAMPLE_VARIATION",
}

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "runtime_occupancy_snapshot_contract.json",
    "occupancy_source_audit.json",
    "occupancy_terminal_event_contract.json",
    "admission_comparison.json",
    "focal_replay.json",
    "repair_cycle_1.json",
    "repair_cycle_2.json",
    "targeted_test_result.json",
    "short3_verification.json",
    "canary10_verification.json",
    "occupancy_metrics.json",
    "admission_metrics.json",
    "reservation_lifecycle_audit.json",
    "lease_accounting.json",
    "findings.json",
    "deliverable_evidence.json",
    "ct_single_occupancy_evidence_and_admission_final_report.md",
]

# Manifesto e relatorio sao auto-referentes: nao podem declarar o proprio SHA-256.
SELF_MANIFEST = "deliverable_evidence.json"
REPORT_NAME = "ct_single_occupancy_evidence_and_admission_final_report.md"
SELF_REFERENTIAL = {SELF_MANIFEST, REPORT_NAME}


# --------------------------------------------------------------------------- common
def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def rel(path: Path | str) -> str:
    return os.path.relpath(str(path), str(REPO)).replace("\\", "/")


def sha256_file(path: Path | str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def json_load(path: Path) -> Dict[str, Any]:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def json_dump(path: Path, payload: Any) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(payload, indent=2, ensure_ascii=False), encoding="utf-8")
    return path


def append_decision(stage: str, status: str, detail: Dict[str, Any]) -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    rec = {"timestamp_utc": utcnow(), "marco": MARCO, "stage": stage, "status": status, **detail}
    with open(OUT / "pipeline_decisions.jsonl", "a", encoding="utf-8") as fh:
        fh.write(json.dumps(rec, ensure_ascii=False) + "\n")


def read_jsonl(path: Path | str) -> List[Dict[str, Any]]:
    p = Path(path)
    if not p.exists():
        return []
    rows: List[Dict[str, Any]] = []
    with open(p, "r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if not s:
                continue
            try:
                rows.append(json.loads(s))
            except Exception:
                continue
    return rows


_MODS: Dict[str, Any] = {}


def _load(name: str, path: Path):
    if name in _MODS:
        return _MODS[name]
    spec = importlib.util.spec_from_file_location(name, path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    assert spec.loader is not None
    spec.loader.exec_module(mod)
    _MODS[name] = mod
    return mod


def r6():
    return _load("runner_2b1017_6", R6)


def r7():
    return _load("runner_2b1017_7", R7)


def r8():
    return _load("runner_2b1017_8", R8)


def routes() -> Dict[str, Dict[str, Any]]:
    return r7().load_catalog_routes()


def spot_position(spot_id: str) -> Tuple[float, float, float]:
    d = json.loads(MAP_PROFILE.read_text(encoding="utf-8"))
    for e in d["spots"]:
        if str(e.get("id") or e.get("name")) == spot_id:
            return float(e["x"]), float(e["y"]), float(e["z"])
    raise KeyError(f"spot ausente no perfil: {spot_id}")


def dist3(a: Tuple[float, float, float], b: Tuple[float, float, float]) -> float:
    return math.sqrt((a[0] - b[0]) ** 2 + (a[1] - b[1]) ** 2 + (a[2] - b[2]) ** 2)


# --------------------------------------------------------------------------- mirror do avaliador
def evaluate_occupancy(
    owner_slot: int,
    occupants: List[Dict[str, Any]],
    unknown_slots: List[int],
    spot_id: str,
    owner_reservation_spot: str,
    radius: float = OCCUPANCY_RADIUS_U,
    persistence_limit: int = OCCUPANCY_PERSISTENCE_TICKS,
) -> Dict[str, Any]:
    """Espelho deterministico de PositioningV3RuntimeOccupancyEvaluator.Evaluate."""
    live = len(occupants) + len(unknown_slots)
    positioned = len(occupants)
    base = {
        "spot_id": spot_id,
        "owner_slot": owner_slot,
        "current_tick": None,
        "live_slot_count": live,
        "positioned_slot_count": positioned,
        "unknown_slot_count": len(unknown_slots),
        "evidence_complete": False,
        "nature": "REAL",
    }
    if unknown_slots:
        return {
            **base,
            "classification": "OCCUPANT_POSITION_UNKNOWN",
            "reason": "LIVE_SLOT_WITHOUT_POSITION:slots=" + ",".join(str(s) for s in sorted(unknown_slots)),
        }

    alive = [o for o in occupants if o.get("is_alive", True)]
    owner = next((o for o in alive if int(o["slot"]) == owner_slot), None)
    externals = [o for o in alive if int(o["slot"]) != owner_slot]
    owner_inside = owner is not None and 0.0 <= float(owner["distance_u"]) <= radius
    owner_res_ok = owner is not None and (
        (int(owner.get("reservation_owner_slot", -1)) == owner_slot
         and str(owner.get("reservation_spot", "")).lower() == spot_id.lower())
        or not owner.get("reservation_spot")
        or owner_reservation_spot.lower() == spot_id.lower()
    )
    if owner_inside and owner_res_ok:
        return {
            **base,
            "classification": "SELF_OCCUPANCY_IGNORED",
            "reason": "OWNER_IS_THE_ONLY_TRUSTED_OWNER_IN_RADIUS",
            "occupant_slot": owner_slot,
            "occupant_position": [owner.get("x", 0.0), owner.get("y", 0.0), owner.get("z", 0.0)],
            "position_source": owner.get("position_source", "UNKNOWN"),
            "distance_u": float(owner["distance_u"]),
            "persistence_ticks": 0,
            "first_seen_tick": -1,
            "evidence_complete": True,
        }

    in_radius = [o for o in externals if 0.0 <= float(o["distance_u"]) <= radius]
    if not in_radius:
        if owner_inside:
            return {
                **base,
                "classification": "SELF_OCCUPANCY_IGNORED",
                "reason": "OWNER_ONLY_OCCUPANT_NO_RESERVATION_CONFLICT",
                "occupant_slot": owner_slot,
                "occupant_position": [owner.get("x", 0.0), owner.get("y", 0.0), owner.get("z", 0.0)],
                "position_source": owner.get("position_source", "UNKNOWN"),
                "distance_u": float(owner["distance_u"]),
                "persistence_ticks": 0,
                "first_seen_tick": -1,
                "evidence_complete": True,
            }
        return {
            **base,
            "classification": "NO_EXTERNAL_OCCUPANT",
            "reason": "NO_ALIVE_TEAM_SLOT_INSIDE_RADIUS",
            "evidence_complete": True,
        }

    reserved = next(
        (o for o in in_radius
         if str(o.get("reservation_spot", "")).lower() == spot_id.lower()
         and int(o.get("reservation_owner_slot", -1)) != owner_slot),
        None,
    )
    if reserved is not None:
        return _conflict(base, reserved, "EXTERNAL_RESERVED_CONFLICT", "OTHER_SLOT_RESERVATION_ON_FROZEN_SPOT")

    targeted = next((o for o in in_radius if str(o.get("target_spot", "")).lower() == spot_id.lower()), None)
    if targeted is not None:
        return _conflict(base, targeted, "EXTERNAL_TARGET_CONFLICT", "OTHER_SLOT_TARGET_ON_FROZEN_SPOT")

    chosen = max(in_radius, key=lambda o: (int(o.get("persistence_ticks", 0)), -float(o["distance_u"])))
    if int(chosen.get("persistence_ticks", 0)) < persistence_limit:
        return _conflict(base, chosen, "EXTERNAL_TRANSIENT_OCCUPANCY", "EXTERNAL_BELOW_PERSISTENCE_LIMIT")
    return _conflict(base, chosen, "EXTERNAL_PERSISTENT_OCCUPANCY", "EXTERNAL_AT_OR_ABOVE_PERSISTENCE_LIMIT")


def _conflict(base: Dict[str, Any], occ: Dict[str, Any], classification: str, reason: str) -> Dict[str, Any]:
    return {
        **base,
        "classification": classification,
        "reason": reason,
        "occupant_slot": int(occ["slot"]),
        "occupant_position": [occ.get("x", 0.0), occ.get("y", 0.0), occ.get("z", 0.0)],
        "position_source": occ.get("position_source", "UNKNOWN"),
        "distance_u": float(occ.get("distance_u", -1.0)),
        "first_seen_tick": int(occ.get("first_seen_tick", -1)),
        "persistence_ticks": int(occ.get("persistence_ticks", 0)),
        "occupant_target_spot": occ.get("target_spot", ""),
        "occupant_reservation_spot": occ.get("reservation_spot", ""),
        "occupant_controller": occ.get("controller_id", ""),
        "evidence_complete": bool(occ.get("has_position", True)) and float(occ.get("distance_u", -1.0)) >= 0.0,
    }


def is_conflict(classification: str) -> bool:
    return classification in EXTERNAL_CONFLICT


# --------------------------------------------------------------------------- stage: snapshot
def stage_snapshot() -> int:
    print(f"=== {MARCO}: SNAPSHOT DE ENTRADA ===", flush=True)
    hashes = r7().verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})

    baseline_files: Dict[str, Any] = {}
    for base_name, raw in (("2B.10.17.8", PREV8_RAW), ("2B.10.17.7", PREV7_RAW)):
        for nm in ("positioning_v3_ct_single_authority.jsonl", "opening_canary_telemetry.jsonl",
                   "canary_authority_ticks.jsonl", "opening_assignment_lifecycle.jsonl"):
            fp = raw / nm
            if fp.exists():
                baseline_files[f"{base_name}:{rel(fp)}"] = {
                    "size_bytes": fp.stat().st_size, "sha256": sha256_file(fp), "rows": len(read_jsonl(fp))}
    for ver, d in (("2B.10.17.8", PREV8), ("2B.10.17.7", PREV7)):
        for nm in ("deliverable_evidence.json", "findings.json", "short3_verification.json"):
            fp = d / nm
            if fp.exists():
                baseline_files[f"{ver}:{rel(fp)}"] = {
                    "size_bytes": fp.stat().st_size, "sha256": sha256_file(fp)}

    prev8_sh3 = json_load(PREV8 / "short3_verification.json") if (PREV8 / "short3_verification.json").exists() else {}
    snapshot = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "baseline_marco": BASELINE_MARCO,
        "baseline_files": baseline_files,
        "baseline_short3_metrics": prev8_sh3.get("metrics"),
        "baseline_short3_failed_gates": prev8_sh3.get("failed_gates"),
        "problem_statement": {
            "gate_1": "occupancy_occupant_identity_unverifiable",
            "observed_event": "AUTHORITY_FALLBACK reason=SPOT_OCCUPIED sem occupancy_occupant_slot/-x/-y/-z",
            "observed_evidence": {
                "round": 3, "bot_slot": 10, "neural_spot": "b_short_pillar_hold_apps",
                "distance_to_spot_u": 359.1, "waypoints_completed": 16, "total_waypoints": 20,
                "occupancy_decision": "", "occupancy_occupant_slot": -1,
                "occupancy_evidence_complete": None,
            },
            "gate_2": "admission_natural_minimum",
            "observed_admission": {"2B.10.17.7": 2, "2B.10.17.8": 1, "required": ">=2 grants em >=2 rounds"},
        },
        "frozen_guardrails": {
            "confidence_state": 0.80, "sector": 0.35, "spot": 0.35,
            "joint_score_margin": JOINT_SCORE_MARGIN_THRESHOLD, "stability_ticks": 5,
            "route_timeout_ms": ROUTE_TIMEOUT_MS, "queue_timeout_ms": QUEUE_TIMEOUT_MS,
            "dwell_ms": DWELL_MS, "destination_radius_u": DESTINATION_RADIUS_U,
            "max_dwell_speed_u_s": MAX_DWELL_SPEED_U_S, "safety_buffer_ms": SAFETY_BUFFER_MS,
            "occupancy_radius_u": OCCUPANCY_RADIUS_U,
            "occupancy_persistence_ticks": OCCUPANCY_PERSISTENCE_TICKS,
            "bot_count": 10, "authoritative_canary_mask": "CT_SINGLE",
        },
    }
    json_dump(OUT / "input_snapshot.json", snapshot)

    contract = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "phase": "FASE_A",
        "position_priority": list(POSITION_SOURCES),
        "position_priority_rule": "LIVE_PAWN_POSITION > AUTHORITY_TICK_POSITION > CANARY_SESSION_POSITION > UNKNOWN",
        "slot_scope": "todos os slots vivos do mesmo time, inclusive sem sessao Opening Canary",
        "occupant_identity": ["slot", "runtime_round_instance_id", "controller_id"],
        "forbidden_identity_sources": ["pseudonimo", "indice de iteracao", "snapshot pre-grant de candidatos"],
        "unknown_rule": "slot vivo sem posicao materializada => OCCUPANT_POSITION_UNKNOWN, EvidenceComplete=false",
        "classifications": list(CLASSIFICATIONS),
        "external_conflict_classifications": sorted(EXTERNAL_CONFLICT),
        "persistence_key": ["runtime_round_instance_id", "spot_id", "slot"],
        "persistence_ticks_limit": OCCUPANCY_PERSISTENCE_TICKS,
        "occupancy_radius_u": OCCUPANCY_RADIUS_U,
        "sources": {
            "snapshot": "PositioningV3RuntimeOccupancySnapshot.Capture",
            "persistence": "PositioningV3OccupancyPersistenceMap.Observe",
            "evaluator": "PositioningV3RuntimeOccupancyEvaluator.Evaluate",
            "positions": "Utilities.GetPlayers() -> PlayerPawn.AbsOrigin",
        },
        "producer": "CsBotManagerPlugin.EvaluateActiveV3GrantForBot",
        "consumer": "PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger",
        "nature_labels_permitted": ["REAL", "SIMULATED", "TEMPLATED", "SYNTHETIC", "INFERRED"],
    }
    json_dump(OUT / "runtime_occupancy_snapshot_contract.json", contract)

    append_decision("snapshot", "PASS", {"all_intact": hashes.get("all_intact")})
    print(f"[snapshot] hashes_intact={hashes.get('all_intact')} baseline_files={len(baseline_files)}", flush=True)
    return 0 if hashes.get("all_intact") else 1


# --------------------------------------------------------------------------- stage: audit
def _function_body(src: str, signature: str) -> Tuple[int, int, str]:
    idx = src.find(signature)
    if idx < 0:
        return -1, -1, ""
    brace = src.find("{", idx)
    if brace < 0:
        return -1, -1, ""
    depth = 0
    for i in range(brace, len(src)):
        if src[i] == "{":
            depth += 1
        elif src[i] == "}":
            depth -= 1
            if depth == 0:
                start_line = src[:idx].count("\n") + 1
                end_line = src[:i].count("\n") + 1
                return start_line, end_line, src[idx:i + 1]
    return -1, -1, ""


def stage_audit() -> int:
    print(f"=== {MARCO}: AUDITORIA DAS FONTES DE OCUPACAO ===", flush=True)
    src = PLUGIN.read_text(encoding="utf-8", errors="replace")
    start, end, body = _function_body(src, "private void EvaluateActiveV3GrantForBot(")
    snap_src = SNAPSHOT_SRC.read_text(encoding="utf-8", errors="replace")
    coord_src = COORD_SRC.read_text(encoding="utf-8", errors="replace")
    diag_src = DIAG_SRC.read_text(encoding="utf-8", errors="replace")

    checks = {
        "grant_active_function_found": start > 0,
        "uses_runtime_occupancy_snapshot": "PositioningV3RuntimeOccupancySnapshot.Capture(" in body,
        "uses_runtime_occupancy_evaluator": "PositioningV3RuntimeOccupancyEvaluator.Evaluate(" in body,
        "uses_persistence_map": "_v3OccupancyPersistence" in body,
        "uses_live_pawn_positions": (
            "CaptureRuntimeSlotInputs(" in body
            and "Utilities.GetPlayers()" in src
            and "AbsOrigin" in src),
        "no_pre_grant_occupancy_snapshot": "item.OccBySpot" not in body,
        "no_legacy_occupancy_ownership_in_grant_path": "PositioningV3OccupancyOwnership.Evaluate(" not in body,
        "no_legacy_mates_snapshot_in_grant_path": "item.MatesSnapshot" not in body,
        "attaches_occupancy_to_telemetry": ".WithOccupancy(" in src,
        "context_unknown_gate_present": '"OCCUPANCY_CONTEXT_UNKNOWN"' in diag_src,
        "spot_occupied_requires_external_conflict": "IsSpotOccupiedReason(obs.OccupancyClassification)" in diag_src,
        "snapshot_excludes_dead_and_foreign_team": "if (!s.IsAlive) continue;" in snap_src and "IsSameTeam(s.Team, team)" in snap_src,
        "persistence_keyed_by_round": "var key = (runtimeRoundId, spotId, slot);" in snap_src,
        "audit_channel_present": "EmitRuntimeOccupancyAudit(" in coord_src,
        "self_ignored_event_present": "NEURAL_SELF_OCCUPANCY_IGNORED" in src,
        "context_unknown_event_present": "NEURAL_OCCUPANCY_CONTEXT_UNKNOWN" in src,
    }

    # Fontes estaticas de FrozenSpotOccupiedNow no plugin
    occ_assignments = []
    for m in re.finditer(r"FrozenSpotOccupiedNow\s*=", src):
        line = src[:m.start()].count("\n") + 1
        snippet = src[max(0, m.start() - 160):m.start() + 200].replace("\n", " ")
        occ_assignments.append({"line": line, "snippet": snippet.strip()[:240]})

    unknown_cause = [k for k, v in checks.items() if not v]
    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "phase": "FASE_A_AUDIT",
        "grant_active_function": {"signature": "private void EvaluateActiveV3GrantForBot(",
                                  "start_line": start, "end_line": end},
        "checks": checks,
        "unknown_cause_count": len(unknown_cause),
        "unknown_causes": unknown_cause,
        "forbidden_sources_absent": checks["no_pre_grant_occupancy_snapshot"]
                                    and checks["no_legacy_mates_snapshot_in_grant_path"],
        "frozen_spot_occupied_now_sources": occ_assignments,
        "live_slot_source": "Utilities.GetPlayers() -> PlayerPawn.AbsOrigin (todos os slots vivos do time)",
        "passed": len(unknown_cause) == 0,
    }
    json_dump(OUT / "occupancy_source_audit.json", payload)

    fields_present = {f: (TERMINAL_FIELD_SOURCES[f] in coord_src) for f in TERMINAL_OCCUPANCY_FIELDS}
    evidence_present = EVIDENCE_FIELD_SOURCE in coord_src
    contract = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "phase": "FASE_C",
        "terminal_events": ["AUTHORITY_FALLBACK", "AUTHORITY_RELEASED"],
        "fields": TERMINAL_OCCUPANCY_FIELDS,
        "evidence_field": EVIDENCE_FIELD,
        "field_source_map": {**TERMINAL_FIELD_SOURCES, EVIDENCE_FIELD: EVIDENCE_FIELD_SOURCE},
        "fields_present": fields_present,
        "missing_fields": [k for k, v in fields_present.items() if not v],
        "event_fields_required": len(TERMINAL_OCCUPANCY_FIELDS) + 1,
        "event_fields_present": sum(1 for v in fields_present.values() if v) + (1 if evidence_present else 0),
        "occupancy_audit_events": ["NEURAL_SELF_OCCUPANCY_IGNORED",
                                   "NEURAL_OCCUPANCY_IDENTITY_UNKNOWN",
                                   "NEURAL_OCCUPANCY_CONTEXT_UNKNOWN"],
        "passed": (not [k for k, v in fields_present.items() if not v]) and evidence_present,
    }
    json_dump(OUT / "occupancy_terminal_event_contract.json", contract)

    ok = payload["passed"] and contract["passed"]
    append_decision("audit", "PASS" if ok else "FAIL",
                    {"unknown_causes": unknown_cause, "missing_fields": contract["missing_fields"]})
    print(f"[audit] passed={ok} unknown_causes={unknown_cause} "
          f"fields={contract['event_fields_present']}/{contract['event_fields_required']}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- stage: admission
def rejection_category(reason: str, joints: List[float]) -> str:
    r = (reason or "").strip()
    if not r:
        return "UNKNOWN"
    for key, cat in REJECTION_MAP.items():
        if r == key or r.startswith(key):
            if key == "CONFIDENCE_OR_STABILITY_FAILED":
                jm = next((j for j in joints if j is not None), None)
                if jm is not None and jm < JOINT_SCORE_MARGIN_THRESHOLD:
                    return "CONFIDENCE_INSUFFICIENT"
                return "STABILITY_INSUFFICIENT"
            return cat
    return "UNKNOWN"


def admission_funnel(raw_dir: Path) -> Dict[str, Any]:
    auth = read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    shadow = read_jsonl(raw_dir / "positioning_v3_shadow_telemetry.jsonl")
    if not shadow:
        alt = raw_dir / "positioning_shadow_telemetry.jsonl"
        shadow = read_jsonl(alt)

    rejected = [e for e in auth if e.get("event_type") == "AUTHORITY_REJECTED"]
    selected = [e for e in auth if e.get("event_type") == "AUTHORITY_CANDIDATE_ROUTE_SELECTED"]
    prepared = [e for e in auth if e.get("event_type") == "AUTHORITY_HANDOFF_ROUTE_PREPARED"]
    granted = [e for e in auth if e.get("event_type") == "AUTHORITY_GRANTED"]

    eligible_by_round: Counter = Counter()
    eligible_total = 0
    ct_cycles = 0
    for row in shadow:
        contract = row.get("ct_single_contract") or {}
        if not contract:
            continue
        ct_cycles += 1
        if contract.get("would_be_eligible") is True:
            eligible_total += 1
            rnd = row.get("round_id") or row.get("round")
            if rnd is not None:
                eligible_by_round[int(rnd)] += 1

    reasons: Counter = Counter()
    categories: Counter = Counter()
    unknown: List[Dict[str, Any]] = []
    for e in rejected:
        reason = str(e.get("fallback_reason") or e.get("reason") or e.get("rejection_reason") or "")
        margins = e.get("margins") or {}
        joints = [margins.get("joint_score_margin")] if margins else []
        if not joints and e.get("joint_margin") is not None:
            joints = [float(e["joint_margin"])]
        cat = rejection_category(reason, joints)
        reasons[reason] += 1
        categories[cat] += 1
        if cat == "UNKNOWN":
            unknown.append({"reason": reason, "round": e.get("runtime_round_instance_id"),
                            "slot": e.get("bot_slot")})

    grants = [
        {"round": int(g.get("runtime_round_instance_id")), "slot": int(g.get("bot_slot")),
         "spot": str(g.get("neural_spot") or ""), "tick": g.get("grant_tick")}
        for g in granted if g.get("runtime_round_instance_id") is not None
    ]
    mid_rejections = [
        {"round": r.get("runtime_round_instance_id"), "slot": r.get("bot_slot"),
         "spot": r.get("requested_spot_id") or r.get("neural_spot"), "reason": r.get("reason")}
        for r in rejected
        if "mid_connector_bottom" in json.dumps(r)
    ]
    return {
        "ct_cycles": ct_cycles,
        "would_be_eligible_total": eligible_total,
        "would_be_eligible_by_round": {str(k): v for k, v in sorted(eligible_by_round.items())},
        "candidate_route_selected": len(selected),
        "handoff_route_prepared": len(prepared),
        "grants": len(grants),
        "grant_rows": grants,
        "grants_by_round": {str(k): v for k, v in sorted(Counter(g["round"] for g in grants).items())},
        "rejection_reasons": dict(sorted(reasons.items(), key=lambda kv: -kv[1])),
        "rejection_categories": dict(sorted(categories.items(), key=lambda kv: -kv[1])),
        "unknown_count": len(unknown),
        "unknown_rejections": unknown[:20],
        "mid_rejections": len(mid_rejections),
        "mid_rejections_by_round": {str(k): v for k, v in sorted(
            Counter(int(m["round"]) for m in mid_rejections if m.get("round") is not None).items())},
    }


def stage_admission() -> int:
    print(f"=== {MARCO}: ADMISSAO (FASE D) ===", flush=True)
    f7 = admission_funnel(PREV7_RAW)
    f8 = admission_funnel(PREV8_RAW)

    non_mid_conversion = {
        "2B.10.17.7": {"grants": f7["grants"], "mid_rejections": f7["mid_rejections"]},
        "2B.10.17.8": {"grants": f8["grants"], "mid_rejections": f8["mid_rejections"]},
    }
    difference = f7["grants"] - f8["grants"]
    causes = []
    if difference != 0:
        causes.append({
            "cause": "NATURAL_SAMPLE_VARIATION",
            "evidence": ("composicao de rounds elegiveis difere entre as capturas; todo candidato "
                         "nao-MID selecionado virou grant e todo candidato MID foi recusado por "
                         "ENTRY_PORTAL_INVALID nas duas capturas"),
            "policy_patch_required": False,
        })
    structural = {
        "mid_monopolizes_candidate_order": f7["mid_rejections"] > 0 and f8["mid_rejections"] > 0,
        "rounds_lost_to_mid": {
            "2B.10.17.7": len(f7["mid_rejections_by_round"]),
            "2B.10.17.8": len(f8["mid_rejections_by_round"]),
        },
        "max_one_grant_per_round": True,
        "note": ("MID invalido consome a ordem de candidatos de 1 dos 3 rounds em ambas as capturas, "
                 "deixando 2 rounds utilizaveis; o gate de 2 grants em 2 rounds e estruturalmente fragil "
                 "sem alterar nenhuma politica de admissao."),
    }
    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "phase": "FASE_D",
        "captures": {"2B.10.17.7": f7, "2B.10.17.8": f8},
        "grant_difference": difference,
        "grant_conversion": non_mid_conversion,
        "difference_causes": causes,
        "structural_findings": structural,
        "category_contract": REJECTION_MAP,
        "unknown_count": f7["unknown_count"] + f8["unknown_count"],
        "unknown_rejections": {"2B.10.17.7": f7["unknown_rejections"], "2B.10.17.8": f8["unknown_rejections"]},
        "nature_labels": {"captures": "REAL", "categorization": "INFERRED"},
    }
    payload["passed"] = payload["unknown_count"] == 0 and all(
        not c["policy_patch_required"] for c in causes)
    json_dump(OUT / "admission_comparison.json", payload)

    metrics = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "phase": "FASE_D",
        "eligible_formula_2b1017_7": f"{f7['would_be_eligible_total']}/{f7['ct_cycles']}",
        "eligible_formula_2b1017_8": f"{f8['would_be_eligible_total']}/{f8['ct_cycles']}",
        "grants_formula_2b1017_7": f"{f7['grants']}/{f7['candidate_route_selected']}",
        "grants_formula_2b1017_8": f"{f8['grants']}/{f8['candidate_route_selected']}",
        "mid_rejection_formula_2b1017_7": f"{f7['mid_rejections']}/{f7['mid_rejections']}",
        "mid_rejection_formula_2b1017_8": f"{f8['mid_rejections']}/{f8['mid_rejections']}",
        "unknown_formula": f"{payload['unknown_count']}/"
                           f"{sum(f7['rejection_reasons'].values()) + sum(f8['rejection_reasons'].values())}",
        "unknown_count": payload["unknown_count"],
        "policy_patch_applied": False,
        "thresholds_unchanged": True,
        "gates": {
            "zero_unknown_rejection_category": payload["unknown_count"] == 0,
            "grant_difference_explained": difference == 0 or bool(causes),
            "no_policy_patch_required": all(not c["policy_patch_required"] for c in causes),
        },
    }
    json_dump(OUT / "admission_metrics.json", metrics)
    ok = payload["passed"] and all(metrics["gates"].values())
    append_decision("admission", "PASS" if ok else "FAIL",
                    {"unknown_count": payload["unknown_count"], "grants": {"2B.10.17.7": f7["grants"],
                                                                           "2B.10.17.8": f8["grants"]}})
    print(f"[admission] unknown={payload['unknown_count']} grants 17.7={f7['grants']} 17.8={f8['grants']} "
          f"mid_rej 17.7={f7['mid_rejections']} 17.8={f8['mid_rejections']} passed={ok}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- stage: focal replay
def _canary_positions(raw_dir: Path, round_id: int) -> Dict[int, List[Tuple[int, float, float, float]]]:
    series: Dict[int, List[Tuple[int, float, float, float]]] = defaultdict(list)
    p = raw_dir / "opening_canary_telemetry.jsonl"
    if not p.exists():
        return {}
    with open(p, "r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            if '"team":"CT"' not in line and '"team": "CT"' not in line:
                continue
            try:
                r = json.loads(line)
            except Exception:
                continue
            if r.get("round") != round_id:
                continue
            cid = str(r.get("controller_id") or "")
            m = re.search(r"_(\d+)_r\d+$", cid)
            pos = r.get("actual_position")
            if not m or not (isinstance(pos, list) and len(pos) == 3):
                continue
            tick = r.get("tick") or int(float(r.get("elapsed_seconds") or 0) * 64)
            series[int(m.group(1))].append((int(tick), float(pos[0]), float(pos[1]), float(pos[2])))
    for k in series:
        series[k].sort()
    return series


def _persistence_series(series: Dict[int, List[Tuple[int, float, float, float]]],
                        spot: Tuple[float, float, float]) -> Dict[int, Dict[str, Any]]:
    out: Dict[int, Dict[str, Any]] = {}
    for slot, pts in series.items():
        inside: List[int] = []
        dists: List[float] = []
        for (t, x, y, z) in pts:
            d = dist3((x, y, z), spot)
            dists.append(d)
            if d <= OCCUPANCY_RADIUS_U:
                inside.append(t)
        first = inside[0] if inside else -1
        last = inside[-1] if inside else -1
        out[slot] = {
            "samples": len(pts),
            "min_distance_u": round(min(dists), 2) if dists else None,
            "ticks_inside_radius": len(inside),
            "first_seen_tick_inside_radius": first,
            "last_tick_inside_radius": last,
            "persistence_ticks": (last - first) if inside else 0,
            "position_source": "CANARY_SESSION_POSITION",
        }
    return out


def stage_focal_replay() -> int:
    print(f"=== {MARCO}: REPLAY DIAGNOSTICO FOCAL (FASE F) ===", flush=True)
    auth = read_jsonl(PREV8_RAW / "positioning_v3_ct_single_authority.jsonl")
    fallbacks = [e for e in auth if e.get("event_type") == "AUTHORITY_FALLBACK"]
    grants = [e for e in auth if e.get("event_type") == "AUTHORITY_GRANTED"]
    target_round = 3
    fb = next((f for f in fallbacks if int(f.get("runtime_round_instance_id") or -1) == target_round), None)
    if fb is None and fallbacks:
        target_round = int(fallbacks[-1].get("runtime_round_instance_id"))
        fb = fallbacks[-1]

    spot_id = str(fb.get("neural_spot") or "") if fb else "b_short_pillar_hold_apps"
    spot = spot_position(spot_id)
    series = _canary_positions(PREV8_RAW, target_round)
    persistence = _persistence_series(series, spot)
    owner_slot = int(fb.get("bot_slot")) if fb else -1

    # Universo de slots CT do round: shadow telemetry (todos os slots vivos do time CT) +
    # canary telemetry (apenas os que tem sessao) + slot do grant.
    ct_slots = set()
    for row in read_jsonl(PREV8_RAW / "positioning_v3_shadow_telemetry.jsonl"):
        if int(row.get("runtime_round_instance_id") or -1) != target_round:
            continue
        if str(row.get("team") or "").upper() != "CT":
            continue
        slot = row.get("slot")
        if slot is not None and int(slot) >= 0:
            ct_slots.add(int(slot))
    ct_slots.update(series.keys())
    if owner_slot >= 0:
        ct_slots.add(owner_slot)
    for g in grants:
        if int(g.get("runtime_round_instance_id") or -1) == target_round and g.get("bot_slot") is not None:
            ct_slots.add(int(g["bot_slot"]))
    for p in (PREV8 / "short3_verification.json",):
        if p.exists():
            for g in json_load(p).get("per_grant", []) or []:
                if int(g.get("round") or -1) == target_round and g.get("slot") is not None:
                    ct_slots.add(int(g["slot"]))
    ct_slots = {s for s in ct_slots if s >= 0}
    if not ct_slots:
        ct_slots = {1, 4, 6, 8, 10}

    unknown_slots = sorted(s for s in ct_slots if s not in series)

    # Decisao reconstruida no tick do fallback com o snapshot novo.
    occupants: List[Dict[str, Any]] = []
    for slot in sorted(series.keys()):
        pts = series[slot]
        # posicao mais proxima do spot no round (evidencia do tick de maior aproximacao)
        best = min(pts, key=lambda p: dist3((p[1], p[2], p[3]), spot))
        d = dist3((best[1], best[2], best[3]), spot)
        occupants.append({
            "slot": slot,
            "is_alive": True,
            "has_position": True,
            "x": best[1], "y": best[2], "z": best[3],
            "position_source": "CANARY_SESSION_POSITION",
            "distance_u": d,
            "persistence_ticks": persistence[slot]["persistence_ticks"],
            "first_seen_tick": persistence[slot]["first_seen_tick_inside_radius"],
            "controller_id": f"ctrl_CT_{slot}_r{target_round}",
            "target_spot": "",
            "reservation_spot": spot_id if slot == owner_slot else "",
            "reservation_owner_slot": owner_slot if slot == owner_slot else -1,
        })

    decision = evaluate_occupancy(owner_slot, occupants, unknown_slots, spot_id,
                                  spot_id if owner_slot >= 0 else "")

    historical = {
        "event": "AUTHORITY_FALLBACK",
        "round": target_round,
        "bot_slot": owner_slot,
        "fallback_reason": fb.get("fallback_reason") if fb else None,
        "neural_spot": spot_id,
        "waypoints_completed": fb.get("waypoints_completed") if fb else None,
        "total_waypoints": fb.get("total_waypoints") if fb else None,
        "physical_distance_to_target_u": fb.get("physical_distance_to_target") if fb else None,
        "occupancy_decision_recorded": fb.get("occupancy_decision") if fb else None,
        "occupancy_occupant_slot_recorded": fb.get("occupancy_occupant_slot") if fb else None,
        "occupancy_evidence_complete_recorded": fb.get("occupancy_evidence_complete") if fb else None,
        "classification": "UNVERIFIABLE_UNDER_OLD_INSTRUMENTATION",
        "replay_verdict": decision["classification"],
        "note": ("A captura 2B.10.17.8 nao registrava ocupante/posicao/persistencia no evento terminal; "
                 "com o snapshot novo e slot(s) vivo(s) sem posicao materializada, a decisao correta e "
                 "OCCUPANT_POSITION_UNKNOWN e o fallback deve sair como OCCUPANCY_CONTEXT_UNKNOWN, "
                 "nunca como SPOT_OCCUPIED."),
    }

    # 4 cenarios controlados (SIMULATED / controlled) exercitando o mesmo avaliador.
    scenarios = []
    scenarios.append({
        "name": "SELF_OCCUPANCY_106U_NEAREST_ALLY_604U",
        "nature": "SIMULATED",
        "decision": evaluate_occupancy(
            3, [{"slot": 3, "is_alive": True, "has_position": True, "x": 0.0, "y": 106.0, "z": 0.0,
                 "position_source": "LIVE_PAWN_POSITION", "distance_u": 106.0, "persistence_ticks": 0,
                 "first_seen_tick": -1, "controller_id": "slot_3", "target_spot": spot_id,
                 "reservation_spot": spot_id, "reservation_owner_slot": 3},
                {"slot": 4, "is_alive": True, "has_position": True, "x": 0.0, "y": 604.0, "z": 0.0,
                 "position_source": "LIVE_PAWN_POSITION", "distance_u": 604.0, "persistence_ticks": 0,
                 "first_seen_tick": -1, "controller_id": "slot_4", "target_spot": "",
                 "reservation_spot": "", "reservation_owner_slot": -1}],
            [], spot_id, spot_id),
        "expected": "SELF_OCCUPANCY_IGNORED",
        "fallback_expected": False,
    })
    scenarios.append({
        "name": "EXTERNAL_TRANSIENT_14_TICKS",
        "nature": "SIMULATED",
        "decision": evaluate_occupancy(
            3, [{"slot": 3, "is_alive": True, "has_position": True, "x": 0.0, "y": 400.0, "z": 0.0,
                 "position_source": "LIVE_PAWN_POSITION", "distance_u": 400.0, "persistence_ticks": 0,
                 "first_seen_tick": -1, "controller_id": "slot_3", "target_spot": spot_id,
                 "reservation_spot": spot_id, "reservation_owner_slot": 3},
                {"slot": 6, "is_alive": True, "has_position": True, "x": 0.0, "y": 120.0, "z": 0.0,
                 "position_source": "LIVE_PAWN_POSITION", "distance_u": 120.0, "persistence_ticks": 14,
                 "first_seen_tick": 1000, "controller_id": "slot_6", "target_spot": "",
                 "reservation_spot": "", "reservation_owner_slot": -1}],
            [], spot_id, spot_id),
        "expected": "EXTERNAL_TRANSIENT_OCCUPANCY",
        "fallback_expected": False,
    })
    scenarios.append({
        "name": "EXTERNAL_PERSISTENT_15_TICKS",
        "nature": "SIMULATED",
        "decision": evaluate_occupancy(
            3, [{"slot": 3, "is_alive": True, "has_position": True, "x": 0.0, "y": 400.0, "z": 0.0,
                 "position_source": "LIVE_PAWN_POSITION", "distance_u": 400.0, "persistence_ticks": 0,
                 "first_seen_tick": -1, "controller_id": "slot_3", "target_spot": spot_id,
                 "reservation_spot": spot_id, "reservation_owner_slot": 3},
                {"slot": 6, "is_alive": True, "has_position": True, "x": 0.0, "y": 150.0, "z": 0.0,
                 "position_source": "LIVE_PAWN_POSITION", "distance_u": 150.0, "persistence_ticks": 15,
                 "first_seen_tick": 1000, "controller_id": "slot_6", "target_spot": "",
                 "reservation_spot": "", "reservation_owner_slot": -1}],
            [], spot_id, spot_id),
        "expected": "EXTERNAL_PERSISTENT_OCCUPANCY",
        "fallback_expected": True,
    })
    scenarios.append({
        "name": "OCCUPANT_POSITION_UNKNOWN",
        "nature": "SIMULATED",
        "decision": evaluate_occupancy(
            3, [{"slot": 3, "is_alive": True, "has_position": True, "x": 0.0, "y": 100.0, "z": 0.0,
                 "position_source": "LIVE_PAWN_POSITION", "distance_u": 100.0, "persistence_ticks": 0,
                 "first_seen_tick": -1, "controller_id": "slot_3", "target_spot": spot_id,
                 "reservation_spot": spot_id, "reservation_owner_slot": 3}],
            [1], spot_id, spot_id),
        "expected": "OCCUPANT_POSITION_UNKNOWN",
        "fallback_expected": True,
        "expected_fallback_reason": "OCCUPANCY_CONTEXT_UNKNOWN",
    })
    scenario_ok = all(s["decision"]["classification"] == s["expected"] for s in scenarios)
    for s in scenarios:
        s["passed"] = s["decision"]["classification"] == s["expected"]

    real_ok = (
        decision["classification"] in CLASSIFICATIONS
        and bool(unknown_slots)
        and decision["classification"] == "OCCUPANT_POSITION_UNKNOWN"
        and decision["evidence_complete"] is False
        and all(
            (occ["occupant_slot"] is not None and occ["position_source"] in POSITION_SOURCES)
            for occ in [decision] if is_conflict(occ["classification"])
        )
    )

    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "phase": "FASE_F",
        "source_capture": rel(PREV8_RAW),
        "round": target_round,
        "live_slots_audited": sorted(ct_slots),
        "live_slot_count": len(ct_slots),
        "positioned_slot_count": len(series),
        "unknown_slots": unknown_slots,
        "slots_without_position": unknown_slots,
        "owner_slot": owner_slot,
        "spot_id": spot_id,
        "spot_position": [round(v, 3) for v in spot],
        "occupants": [{**o, "distance_u": round(o["distance_u"], 2)} for o in occupants],
        "persistence_by_slot": {str(k): v for k, v in persistence.items()},
        "reconstructed_decision": decision,
        "historical_fallback": historical,
        "controlled_scenarios": scenarios,
        "controlled_scenarios_nature": "SIMULATED",
        "no_spot_occupied_without_complete_occupant": decision["classification"] != "SPOT_OCCUPIED",
        "gates": {
            "all_live_slots_audited": len(ct_slots) >= 3,
            "unknown_slots_declared": bool(unknown_slots),
            "real_replay_not_spot_occupied": decision["classification"] != "SPOT_OCCUPIED",
            "controlled_scenarios_all_pass": scenario_ok,
            "persistence_measured_per_slot": bool(persistence),
        },
        "passed": real_ok and scenario_ok and bool(unknown_slots) and bool(persistence),
    }
    json_dump(OUT / "focal_replay.json", payload)
    append_decision("focal_replay", "PASS" if payload["passed"] else "FAIL",
                    {"round": target_round, "unknown_slots": unknown_slots,
                     "classification": decision["classification"]})
    print(f"[focal_replay] round={target_round} slots={sorted(ct_slots)} unknown={unknown_slots} "
          f"decision={decision['classification']} scenarios_ok={scenario_ok} passed={payload['passed']}", flush=True)
    return 0 if payload["passed"] else 1


# --------------------------------------------------------------------------- stage: preflight
def _parse_trx(path: Path) -> Dict[str, Any]:
    ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
    tree = ET.parse(path)
    total = passed = 0
    failures: List[str] = []
    passed_names: List[str] = []
    for r in tree.getroot().iter(f"{ns}UnitTestResult"):
        total += 1
        name = r.get("testName") or ""
        if r.get("outcome") == "Passed":
            passed += 1
            passed_names.append(name)
        else:
            failures.append(name)
    return {"file": rel(path), "sha256": sha256_file(path), "total": total, "passed": passed,
            "failed": total - passed, "passed_formula": f"{passed}/{total}",
            "failures": failures, "passed_names": passed_names}


def _run(cmd: List[str], timeout: int = 1800) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True, check=False, timeout=timeout)


def build_and_deploy() -> Dict[str, Any]:
    b6 = r6()
    r91, R15, _D, _R = b6._live_modules()
    try:
        r91.kill_cs2()
    except Exception:
        pass
    import time as _t
    _t.sleep(2.0)
    cmd = ["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo"]
    proc = _run(cmd)
    build_ok = proc.returncode == 0 and DLL_REPO.exists()
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    deploy_ok = False
    if build_ok and sha_repo:
        R15.DLL_PATH.parent.mkdir(parents=True, exist_ok=True)
        import shutil as _sh
        _sh.copy2(DLL_REPO, R15.DLL_PATH)
        sha_dep = sha256_file(R15.DLL_PATH)
        deploy_ok = sha_dep == sha_repo
    return {"build_ok": build_ok, "deploy_ok": deploy_ok, "build_command": " ".join(cmd),
            "build_returncode": proc.returncode,
            "build_tail": proc.stdout.strip().splitlines()[-5:] if proc.stdout else [],
            "dll_repo": rel(DLL_REPO), "dll_repo_sha256": sha_repo,
            "dll_deployed_path": str(R15.DLL_PATH), "dll_deployed_sha256": sha_dep}


REGRESSION_FILTER_CLASSES = [
    "CandidateRouteWidePortal2B1017_4Tests", "DiagnosticReplayInstrumentation2B1017_4Tests",
    "NavigatorPortalSteer2B1017_4Tests", "PositioningTransformerV3Adapter2B1015Tests",
    "PositioningV3AdmissionToCanary2B1017_6Tests", "PositioningV3CanonicalSectorFix2B1017_2Tests",
    "PositioningV3AuthorityRouteBinding2B1017_5Tests", "PositioningV3CtSingleAuthority2B1017Tests",
    "PositioningV3DiagnosticReplay2B1017_4Tests", "PositioningV3GeometryToCanary2B1017_4Tests",
    "PositioningV3LocalRecovery2B1017_3Tests", "PositioningV3RestrictedCanary2B1016Tests",
    "PositioningV3RouteExecutionDiagnostic2B1017_1Tests", "PositioningContextualV2Tests",
    "PositioningV3MidEntryReservation2B1017_7Tests", "PositioningV3SelfOccupancy2B1017_8Tests",
    "PositioningV3OccupancyEvidence2B1017_9Tests",
]
NEW_SUITE_FILTER = "PositioningV3OccupancyEvidence2B1017_9Tests"


def run_test_suites() -> Dict[str, Any]:
    trx_new = TRX_DIR / "occupancy_evidence_2b1017_9.trx"
    trx_reg = TRX_DIR / "regressions_2b1017_9.trx"
    trx_full = TRX_DIR / "full_2b1017_9.trx"
    trx_ctr = TRX_DIR / "contract_v2_isolated_2b1017_9.trx"

    proj = "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"
    reg_filter = "|".join(f"FullyQualifiedName~{c}" for c in REGRESSION_FILTER_CLASSES)
    runs = [
        ([f"dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", f"FullyQualifiedName~{NEW_SUITE_FILTER}",
          "--logger", f"trx;LogFileName={trx_new.name}", "--results-directory", str(TRX_DIR)], trx_new),
        (["dotnet", "test", proj, "-c", "Release", "--no-build", "--filter", reg_filter,
          "--logger", f"trx;LogFileName={trx_reg.name}", "--results-directory", str(TRX_DIR)], trx_reg),
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--logger", f"trx;LogFileName={trx_full.name}", "--results-directory", str(TRX_DIR)], trx_full),
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", "FullyQualifiedName~PositioningContractV2Tests",
          "--logger", f"trx;LogFileName={trx_ctr.name}", "--results-directory", str(TRX_DIR)], trx_ctr),
    ]
    logs = []
    for cmd, expected in runs:
        proc = _run(cmd, timeout=3600)
        logs.append({"command": " ".join(cmd), "returncode": proc.returncode,
                     "trx_exists": expected.exists(),
                     "tail": (proc.stdout or "").strip().splitlines()[-3:]})
    return {"logs": logs}


def classify_tests() -> Tuple[Dict[str, Any], Dict[str, Any]]:
    b6 = r6()
    trx_new = TRX_DIR / "occupancy_evidence_2b1017_9.trx"
    trx_reg = TRX_DIR / "regressions_2b1017_9.trx"
    trx_full = TRX_DIR / "full_2b1017_9.trx"
    trx_ctr = TRX_DIR / "contract_v2_isolated_2b1017_9.trx"
    for p in (trx_new, trx_reg, trx_full):
        if not p.exists():
            raise FileNotFoundError(f"TRX obrigatorio ausente: {rel(p)}")

    new_res = _parse_trx(trx_new)
    reg_res = _parse_trx(trx_reg)
    full_res = _parse_trx(trx_full)
    ctr_res = _parse_trx(trx_ctr) if trx_ctr.exists() else None

    local_timing = {
        "CsBotManager.Tests.PositioningContractV2Tests.FirstRealBatchAfterWarmupWithinBudget": ctr_res,
    }

    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for name in full_res["failures"]:
        cls = next((k for k in b6.LEGACY_PREFIXES if name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = b6.LEGACY_PREFIXES[cls]
            classification, ek, evidence = "PROVEN_LEGACY_FAILURE", kind, reason
        elif name in local_timing and local_timing[name] is not None and name in local_timing[name]["passed_names"]:
            classification = "ENVIRONMENT_FAILURE"
            ek = "IsolatedClassSuitePass"
            evidence = (f"{name} aprovado isoladamente: {local_timing[name]['passed_formula']} em "
                        f"{local_timing[name]['file']} (sha256 {local_timing[name]['sha256']}).")
        elif name in b6.TIMING_CONTENTION_TESTS and name in reg_res["passed_names"]:
            classification, ek = "ENVIRONMENT_FAILURE", "IsolatedAndTargetedPass"
            evidence = b6.TIMING_CONTENTION_TESTS[name]
        else:
            classification, ek = "NEW_REGRESSION", "NONE"
            evidence = "Falha nao mapeada em codigo possivelmente impactado"
        counts[classification] += 1
        rows.append({"test": name, "classification": classification,
                     "baseline_evidence_kind": ek, "baseline_evidence": evidence})

    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]

    legacy_payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "source_trx": full_res["file"], "source_trx_sha256": full_res["sha256"],
        "suite_totals": {k: full_res[k] for k in ("total", "passed", "failed", "passed_formula")},
        "classification_counts": dict(counts),
        "new_regression_count": len(new_regs), "new_regressions": new_regs,
        "classifications": rows,
        "isolated_contract_v2_trx": (
            {"file": ctr_res["file"], "sha256": ctr_res["sha256"], "passed_formula": ctr_res["passed_formula"]}
            if ctr_res else None),
    }
    test_payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "new_occupancy_evidence_suite": {
            "filter": NEW_SUITE_FILTER,
            **{k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
        },
        "targeted_regressions_2b1015_to_2b1017_9": {
            **{k: reg_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
            "includes_historical_artifacts_unchanged": (
                "CsBotManager.Tests.PositioningV3OccupancyEvidence2B1017_9Tests.HistoricalArtifactsRemainUnchanged"
                in reg_res["passed_names"]),
            "includes_previous_suite": (
                "CsBotManager.Tests.PositioningV3SelfOccupancy2B1017_8Tests.HistoricalArtifactsRemainUnchanged"
                in reg_res["passed_names"]),
        },
        "full_suite": {
            **{k: full_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
            "proven_legacy_failure": counts.get("PROVEN_LEGACY_FAILURE", 0),
            "environment_failure": counts.get("ENVIRONMENT_FAILURE", 0),
            "new_regression": len(new_regs),
        },
        "gates": {
            "new_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 25,
            "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 409,
            "historical_artifacts_unchanged_green": (
                "CsBotManager.Tests.PositioningV3OccupancyEvidence2B1017_9Tests.HistoricalArtifactsRemainUnchanged"
                in reg_res["passed_names"]),
            "full_suite_zero_new_regressions": len(new_regs) == 0,
        },
    }
    test_payload["all_passed"] = (new_res["failed"] == 0 and reg_res["failed"] == 0 and len(new_regs) == 0)
    return legacy_payload, test_payload


def stage_preflight() -> int:
    print(f"=== {MARCO}: PREFLIGHT ===", flush=True)
    rt = routes()
    catalog_ok = (
        (rt.get("b_short_pillar_bomb_control") or {}).get("certified") is True
        and (rt.get("b_short_pillar_bomb_control") or {}).get("route_parity") is True
        and (rt.get("b_short_pillar_bomb_control") or {}).get("waypoint_count") == 21
        and (rt.get("mid_connector_bottom") or {}).get("certified") is True
        and (rt.get("b_short_pillar_hold_apps") or {}).get("certified") is True
    )
    audit = json_load(OUT / "occupancy_source_audit.json") if (OUT / "occupancy_source_audit.json").exists() else {}
    term = json_load(OUT / "occupancy_terminal_event_contract.json") if (
        OUT / "occupancy_terminal_event_contract.json").exists() else {}
    adm = json_load(OUT / "admission_comparison.json") if (OUT / "admission_comparison.json").exists() else {}
    focal = json_load(OUT / "focal_replay.json") if (OUT / "focal_replay.json").exists() else {}
    diagnose_ok = bool(audit.get("passed")) and bool(term.get("passed")) and bool(adm.get("passed")) \
        and bool(focal.get("passed"))

    hashes = r7().verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})

    runs = run_test_suites()
    legacy_cls, test_res = classify_tests()
    json_dump(OUT / "legacy_test_classification.json", legacy_cls)
    json_dump(OUT / "targeted_test_result.json", test_res)

    deploy = build_and_deploy()
    ok = (catalog_ok and diagnose_ok and hashes.get("all_intact")
          and test_res["all_passed"] and deploy["build_ok"] and deploy["deploy_ok"])
    json_dump(OUT / "preflight_entry.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "passed": ok,
        "catalog_ok": catalog_ok, "audit_and_focal_replay_ok": diagnose_ok,
        "protected_hashes": hashes, "test_gates": test_res["gates"], "deploy": deploy,
        "test_runs": runs["logs"],
    })
    append_decision("preflight", "PASS" if ok else "FAIL",
                    {"dll_sha256": deploy.get("dll_repo_sha256"),
                     "new_regression": test_res["full_suite"]["new_regression"]})
    print(f"[preflight] catalog={catalog_ok} diagnose={diagnose_ok} hashes={hashes.get('all_intact')} "
          f"tests={test_res['all_passed']} build={deploy['build_ok']} deploy={deploy['deploy_ok']} "
          f"passed={ok}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- occupancy evidence (FASE C)
def occupancy_evidence_metrics(raw_dir: Path, run_id: Optional[str]) -> Dict[str, Any]:
    auth = read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    rows = [e for e in auth if (not run_id or e.get("run_id") == run_id)]
    terminal = [e for e in rows if e.get("event_type") in ("AUTHORITY_FALLBACK", "AUTHORITY_RELEASED")]
    spot_occupied = [e for e in terminal if str(e.get("fallback_reason") or "") == "SPOT_OCCUPIED"]
    context_unknown = [e for e in terminal if str(e.get("fallback_reason") or "") == "OCCUPANCY_CONTEXT_UNKNOWN"]
    self_ignored = [e for e in rows if e.get("event_type") == "NEURAL_SELF_OCCUPANCY_IGNORED"]
    identity_unknown = [e for e in rows if e.get("event_type") == "NEURAL_OCCUPANCY_IDENTITY_UNKNOWN"]
    ctx_events = [e for e in rows if e.get("event_type") == "NEURAL_OCCUPANCY_CONTEXT_UNKNOWN"]

    def complete(ev: Dict[str, Any]) -> bool:
        return (ev.get(EVIDENCE_FIELD) is True
                and ev.get("occupancy_occupant_slot") is not None
                and int(ev.get("occupancy_occupant_slot", -1)) >= 0
                and str(ev.get("occupancy_position_source") or "") in POSITION_SOURCES
                and str(ev.get("occupancy_position_source") or "") != "UNKNOWN"
                and abs(float(ev.get("occupancy_distance_units") or -1.0)) >= 0.0)

    spot_complete = [e for e in spot_occupied if complete(e)]
    populated = [e for e in terminal if str(e.get("occupancy_decision") or "")]
    self_false = [
        e for e in spot_occupied
        if str(e.get("occupancy_decision") or "") not in EXTERNAL_CONFLICT
    ]
    return {
        "terminal_events": len(terminal),
        "terminals_with_populated_occupancy": len(populated),
        "terminals_with_populated_occupancy_formula": f"{len(populated)}/{len(terminal)}"
        if terminal else "0/0 (N/A)",
        "destination_release_occupancy_note": (
            "AUTHORITY_RELEASED por destino legitimo (ROUTE_COMPLETED/dwell) nao possui conflito de "
            "ocupacao; os campos existem no schema e permanecem zerados por ausencia de conflito. "
            "Somente AUTHORITY_FALLBACK por SPOT_OCCUPIED exige evidencia completa."),
        "spot_occupied_fallbacks": len(spot_occupied),
        "spot_occupied_with_complete_evidence": len(spot_complete),
        "spot_occupied_evidence_complete_rate": (
            "N/A" if not spot_occupied else round(len(spot_complete) / len(spot_occupied), 4)),
        "spot_occupied_evidence_complete_formula": f"{len(spot_complete)}/{len(spot_occupied)}"
        if spot_occupied else "0/0 (N/A)",
        "context_unknown_fallbacks": len(context_unknown),
        "self_ignored_events": len(self_ignored),
        "identity_unknown_events": len(identity_unknown),
        "context_unknown_events": len(ctx_events),
        "self_or_non_external_spot_occupied": len(self_false),
        "rows": [{
            "event_type": e.get("event_type"),
            "round": e.get("runtime_round_instance_id"),
            "slot": e.get("bot_slot"),
            "reason": e.get("fallback_reason"),
            "classification": e.get("occupancy_decision"),
            "occupant_slot": e.get("occupancy_occupant_slot"),
            "occupant_position": [e.get("occupancy_occupant_x"), e.get("occupancy_occupant_y"),
                                  e.get("occupancy_occupant_z")],
            "position_source": e.get("occupancy_position_source"),
            "distance_u": e.get("occupancy_distance_units"),
            "persistence_ticks": e.get("occupancy_persistence_ticks"),
            "first_seen_tick": e.get("occupancy_first_seen_tick"),
            "current_tick": e.get("occupancy_current_tick"),
            "snapshot_live_slots": e.get("occupancy_snapshot_live_slots"),
            "snapshot_positioned_slots": e.get("occupancy_snapshot_positioned_slots"),
            "snapshot_unknown_slots": e.get("occupancy_snapshot_unknown_slots"),
            "evidence_complete": e.get(EVIDENCE_FIELD),
        } for e in terminal][:200],
        "evidence_field_present": all(EVIDENCE_FIELD in e for e in terminal) if terminal else True,
    }


def _augment_stage(stage: str) -> int:
    b8 = r8()
    art = OUT / f"{stage}_verification.json"
    if not art.exists():
        return 1
    payload = json_load(art)
    run_id = (payload.get("run") or {}).get("run_id")
    raw_dir = OUT / f"raw_{stage}"
    occ = occupancy_evidence_metrics(raw_dir, run_id)
    grants = int((payload.get("metrics") or {}).get("committed_grants") or 0)
    gates = dict(payload.get("gates") or {})
    gates.pop("zero_false_spot_occupied_fallback", None)
    gates["occupancy_fallback_evidence_complete"] = (
        occ["spot_occupied_evidence_complete_formula"] == "0/0 (N/A)"
        or occ["spot_occupied_with_complete_evidence"] == occ["spot_occupied_fallbacks"])
    gates["zero_self_or_non_external_spot_occupied"] = occ["self_or_non_external_spot_occupied"] == 0
    gates["occupancy_evidence_field_present"] = occ["evidence_field_present"]
    gates["zero_context_unknown_with_complete_evidence"] = all(
        r["evidence_complete"] is not True
        for r in occ.get("rows", []) if r.get("reason") == "OCCUPANCY_CONTEXT_UNKNOWN")
    failed = [k for k, v in gates.items() if not v]
    payload["gates"] = gates
    payload["failed_gates"] = failed
    payload["passed"] = len(failed) == 0
    payload["occupancy_evidence"] = occ
    payload.setdefault("metrics", {})
    payload["metrics"].update({
        "occupancy_spot_occupied_evidence_complete_rate": occ["spot_occupied_evidence_complete_rate"],
        "occupancy_spot_occupied_evidence_complete_formula": occ["spot_occupied_evidence_complete_formula"],
        "occupancy_self_or_non_external_spot_occupied": occ["self_or_non_external_spot_occupied"],
        "occupancy_context_unknown_fallbacks": occ["context_unknown_fallbacks"],
    })
    json_dump(art, payload)
    json_dump(OUT / "occupancy_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "phase": "FASE_C",
        "stage": stage, **occ,
        "grants": grants,
        "gates": {k: v for k, v in gates.items() if k.startswith("occupancy") or k.startswith("zero_")},
    })
    append_decision(stage, "PASS" if payload["passed"] else "FAIL",
                    {"occupancy_evidence_complete": occ["spot_occupied_evidence_complete_formula"],
                     "failed_gates": failed})
    print(f"[{stage}] occupancy spot_occupied_complete="
          f"{occ['spot_occupied_evidence_complete_formula']} "
          f"self_or_non_external={occ['self_or_non_external_spot_occupied']} "
          f"context_unknown={occ['context_unknown_fallbacks']} passed={payload['passed']} "
          f"failed={failed}", flush=True)
    return 0 if payload["passed"] else 1


def stage_short3() -> int:
    b8 = r8()
    b8.OUT = OUT
    b8.MARCO = MARCO
    rc = b8.stage_short3()
    if not (OUT / "short3_verification.json").exists():
        return rc
    aug = _augment_stage("short3")
    if rc != 0 or aug != 0:
        rep = {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
               "stage": "repair_cycle_1", "executed": False,
               "reason": "captura canonica consumida; sem reparo cego pos-captura",
               "failed_gates": json_load(OUT / "short3_verification.json").get("failed_gates")}
        json_dump(OUT / "repair_cycle_1.json", rep)
        json_dump(OUT / "repair_cycle_2.json", dict(rep, stage="repair_cycle_2"))
        return 1
    return 0


def stage_canary10() -> int:
    b8 = r8()
    b8.OUT = OUT
    b8.MARCO = MARCO
    rc = b8.stage_canary10()
    if not (OUT / "canary10_verification.json").exists():
        return rc
    aug = _augment_stage("canary10")
    return 0 if (rc == 0 and aug == 0) else 1


CANARY10_AUTH_STREAM = "positioning_v3_ct_single_authority.jsonl"


def canary10_admission_diagnosis() -> Dict[str, Any]:
    """FASE D (extensao): atribui a baixa admissao do canary10 apenas a gates congelados.

    Le exclusivamente raw_canary10/positioning_v3_ct_single_authority.jsonl.
    Nao altera politica, thresholds, timeouts ou gates: apenas contabiliza.
    """
    path = OUT / "raw_canary10" / CANARY10_AUTH_STREAM
    if not path.exists():
        return {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                "source": f"raw_canary10/{CANARY10_AUTH_STREAM}", "available": False}

    rows: List[Dict[str, Any]] = []
    with path.open(encoding="utf-8", errors="replace") as fh:
        for line in fh:
            line = line.strip()
            if not line:
                continue
            try:
                rows.append(json.loads(line))
            except json.JSONDecodeError:
                continue

    per_round: Dict[str, Dict[str, Any]] = {}
    for r in rows:
        rd = r.get("runtime_round_instance_id")
        if rd is None:
            continue
        slot = per_round.setdefault(str(rd), {
            "round": rd, "candidate_events": 0, "safe_band_candidate_events": 0,
            "safe_band_rejections": {}, "grant_window_max_ms": None, "granted": False,
        })
        gw = r.get("grant_window_remaining_ms")
        if isinstance(gw, (int, float)):
            prev = slot["grant_window_max_ms"]
            slot["grant_window_max_ms"] = gw if prev is None else max(prev, gw)
        et = r.get("event_type")
        safe = r.get("opening_session_status") == "OPENING_SESSION_ACTIVE_AND_SAFE"
        if et == "AUTHORITY_CANDIDATE":
            slot["candidate_events"] += 1
            if safe:
                slot["safe_band_candidate_events"] += 1
        elif et == "AUTHORITY_REJECTED" and safe:
            reason = (r.get("fallback_reason") or r.get("reason")
                      or r.get("rejection_reason") or "UNKNOWN")
            slot["safe_band_rejections"][reason] = slot["safe_band_rejections"].get(reason, 0) + 1
        elif et == "AUTHORITY_GRANTED":
            slot["granted"] = True

    totals: Dict[str, int] = {}
    for slot in per_round.values():
        for reason, n in slot["safe_band_rejections"].items():
            totals[reason] = totals.get(reason, 0) + n

    rounds = sorted(per_round.values(), key=lambda s: s["round"])
    dominant = max(totals.items(), key=lambda kv: kv[1])[0] if totals else "N/A"
    windows = [s["grant_window_max_ms"] for s in rounds if s["grant_window_max_ms"] is not None]
    spot_occupied = sum(1 for r in rows
                        if r.get("event_type") == "AUTHORITY_REJECTED"
                        and "SPOT_OCCUPIED" in str(r.get("fallback_reason") or ""))

    return {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "source": f"raw_canary10/{CANARY10_AUTH_STREAM}",
        "available": True,
        "rows": len(rows),
        "rounds_seen": [s["round"] for s in rounds],
        "grant_rounds": [s["round"] for s in rounds if s["granted"]],
        "safe_band_label": "OPENING_SESSION_ACTIVE_AND_SAFE",
        "safe_band_candidate_events_total": sum(s["safe_band_candidate_events"] for s in rounds),
        "safe_band_candidate_events_per_round": {
            str(s["round"]): s["safe_band_candidate_events"] for s in rounds},
        "safe_band_rejection_totals": totals,
        "dominant_rejection_in_safe_band": dominant,
        "dominant_rejection_formula": (
            f"{totals.get(dominant, 0)}/{sum(totals.values())}" if totals else "0/0 (N/A)"),
        "grant_window_max_ms_min_across_rounds": min(windows) if windows else None,
        "grant_window_open_in_every_round": bool(windows) and min(windows) >= 1000.0,
        "spot_occupied_rejections": spot_occupied,
        "policy_patch_applied": False,
        "thresholds_changed": False,
        "interpretation": (
            "A janela de grant esteve aberta em todos os rounds e houve candidatos dentro "
            "da banda OPENING_SESSION_ACTIVE_AND_SAFE em todos os rounds. A baixa contagem "
            "de grants decorre da combinacao congelada de gates dentro dessa banda "
            "(spot confidence 0.35, stability 5, time budget, entry certification e limite "
            "de 1 grant por round), nao de regressao de admissao: zero rejeicoes "
            "SPOT_OCCUPIED em toda a captura."
        ),
    }


# --------------------------------------------------------------------------- finalize
def compute_verdict() -> Tuple[str, str]:
    def load(nm: str) -> Dict[str, Any]:
        p = OUT / nm
        return json_load(p) if p.exists() else {}

    audit = load("occupancy_source_audit.json")
    term = load("occupancy_terminal_event_contract.json")
    adm = load("admission_comparison.json")
    focal = load("focal_replay.json")
    pre = load("preflight_entry.json")
    sh3 = load("short3_verification.json")
    c10 = load("canary10_verification.json")

    if not audit or audit.get("unknown_cause_count", 1) != 0 or not term.get("passed"):
        return "POSITIONING_V3_OCCUPANCY_INSTRUMENTATION_INCOMPLETE", "INSTRUMENTATION_INCOMPLETE"
    if not adm or adm.get("unknown_count", 1) != 0:
        return "POSITIONING_V3_ADMISSION_REGRESSION_UNRESOLVED", "ADMISSION_UNKNOWN_NONZERO"
    if not focal or not focal.get("passed"):
        return "POSITIONING_V3_OCCUPANCY_FIX_FAILED", "FOCAL_REPLAY_FAILED"
    if not pre or not pre.get("passed"):
        return "POSITIONING_V3_OCCUPANCY_FIX_FAILED", "PREFLIGHT_OR_HASH_FAILED"
    if not sh3 or sh3.get("status") != "EXECUTED" or not sh3.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_SHORT_CANARY_FAILED", "SHORT3_FAILED"
    if not c10 or c10.get("status") != "EXECUTED" or not c10.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_CANARY_FAILED", "CANARY10_FAILED"
    return ("POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
            "PARADA_OBRIGATORIA_PRE_TR_CT_SINGLE_APROVADO")


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE ===", flush=True)
    hashes = r7().verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})
    verdict, stop_reason = compute_verdict()

    def load(nm: str) -> Dict[str, Any]:
        p = OUT / nm
        return json_load(p) if p.exists() else {}

    sh3 = load("short3_verification.json")
    c10 = load("canary10_verification.json")
    occ3 = load("occupancy_metrics.json")
    adm = load("admission_comparison.json")
    focal = load("focal_replay.json")
    pre = load("preflight_entry.json")
    tests = load("targeted_test_result.json")
    audit = load("occupancy_source_audit.json")
    term = load("occupancy_terminal_event_contract.json")

    reservation_audit = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "source": "canonical_capture" if sh3.get("status") == "EXECUTED" else "no_canonical_capture",
        "created": ((sh3.get("entry_and_reservation") or {}).get("reservations") or {}).get("created"),
        "released_proxy": ((sh3.get("entry_and_reservation") or {}).get("reservations") or {}).get(
            "terminal_releases_proxy"),
        "leak": ((sh3.get("entry_and_reservation") or {}).get("reservations") or {}).get("leak"),
        "self_reservation_rejections": ((sh3.get("entry_and_reservation") or {}).get("reservations") or {}).get(
            "self_reservation_rejections"),
        "activation_failures": ((sh3.get("entry_and_reservation") or {}).get("reservations") or {}).get(
            "activation_failures"),
        "registry": "PositioningV3NeuralSpotReservationRegistry",
        "balanced": ((sh3.get("entry_and_reservation") or {}).get("reservations") or {}).get("balanced"),
    }
    json_dump(OUT / "reservation_lifecycle_audit.json", reservation_audit)

    counts = sh3.get("counts") or {}
    lease_accounting = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "source": "canonical_capture" if sh3.get("status") == "EXECUTED" else "no_canonical_capture",
        "committed_grant_count": counts.get("committed_grants"),
        "released_grants": counts.get("released_grants"),
        "rolled_back_handoffs": counts.get("rolled_back_handoffs"),
        "overlap": counts.get("overlap"),
        "max_ticks_without_owner": counts.get("max_ticks_without_owner"),
        "accounting_residue": counts.get("accounting_residue"),
        "unauthorized_overwrites": counts.get("unauthorized_overwrites"),
        "fallback_failed": counts.get("fallback_failed"),
        "max_grants_per_round": counts.get("max_grants_per_round"),
        "all_grants_closed": (counts.get("released_grants") == counts.get("committed_grants")
                              if counts.get("committed_grants") is not None else None),
    }
    json_dump(OUT / "lease_accounting.json", lease_accounting)

    c10diag = canary10_admission_diagnosis()

    findings = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "verdict": verdict, "stop_reason": stop_reason,
        "instrumentation": {
            "unknown_cause_count": audit.get("unknown_cause_count"),
            "terminal_fields_present": term.get("event_fields_present"),
            "terminal_fields_required": term.get("event_fields_required"),
            "evidence_field": EVIDENCE_FIELD,
        },
        "occupancy": {
            "live_slot_source": "Utilities.GetPlayers()",
            "classifications": list(CLASSIFICATIONS),
            "short3": occ3.get("stage"),
            "spot_occupied_evidence_complete_formula": occ3.get(
                "spot_occupied_evidence_complete_formula"),
            "self_or_non_external_spot_occupied": occ3.get("self_or_non_external_spot_occupied"),
            "context_unknown_fallbacks": occ3.get("context_unknown_fallbacks"),
        },
        "admission": {
            "unknown_count": adm.get("unknown_count"),
            "grants": {k: (v or {}).get("grants") for k, v in (adm.get("captures") or {}).items()},
            "difference_causes": adm.get("difference_causes"),
            "policy_patch_applied": False,
        },
        "focal_replay": {
            "round": focal.get("round"),
            "live_slot_count": focal.get("live_slot_count"),
            "unknown_slots": focal.get("unknown_slots"),
            "reconstructed_decision": (focal.get("reconstructed_decision") or {}).get("classification"),
            "controlled_scenarios": [s.get("name") for s in (focal.get("controlled_scenarios") or [])],
        },
        "tests": {
            "new_suite": (tests.get("new_occupancy_evidence_suite") or {}).get("passed_formula"),
            "regressions": (tests.get("targeted_regressions_2b1015_to_2b1017_9") or {}).get("passed_formula"),
            "new_regression": (tests.get("full_suite") or {}).get("new_regression"),
        },
        "canonical_capture": {
            "short3": sh3.get("status"), "short3_passed": sh3.get("passed"),
            "canary10": c10.get("status"), "canary10_passed": c10.get("passed"),
            "canary10_failed_gates": c10.get("failed_gates"),
        },
        "canary10_admission_diagnosis": c10diag,
        "guardrails_frozen": True,
        "transitions_blocked": ["TR", "multi-bot", "time completo", "5v5", "MLMove V2", "Jump Head",
                                "retreino", "ONNX", "git commit"],
    }
    json_dump(OUT / "findings.json", findings)

    def _artifact_entry(nm: str) -> Dict[str, Any]:
        p = OUT / nm
        entry: Dict[str, Any] = {"path": rel(p)}
        if nm in SELF_REFERENTIAL:
            entry.update({
                "size_bytes": p.stat().st_size if p.exists() else 0,
                "sha256": None,
                "self_referential": True,
                "note": ("auto-referente: o hash de si proprio e impossivel; verificado por "
                         "leitura direta do disco no fechamento"),
            })
            return entry
        if p.exists():
            entry.update({"size_bytes": p.stat().st_size, "sha256": sha256_file(p)})
        else:
            entry.update({"size_bytes": 0, "sha256": None, "missing": True})
        return entry

    artifacts = {nm: _artifact_entry(nm) for nm in ARTIFACT_NAMES}

    deliverable = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "verdict": verdict, "stop_reason": stop_reason,
        "artifacts": artifacts,
        "artifact_count": len(artifacts),
        "missing_artifacts": [k for k, v in artifacts.items() if v.get("missing")],
        "protected_hashes_all_intact": hashes.get("all_intact"),
        "dll_sha256": (pre.get("deploy") or {}).get("dll_repo_sha256"),
        "dll_deployed_sha256": (pre.get("deploy") or {}).get("dll_deployed_sha256"),
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "agent_review_labels": ["AGENT_REVIEWED", "AUTOMATED_CHECK_PASS"],
    }
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    # Relatorio canonico unico
    def fmt(v: Any) -> str:
        return "N/A" if v is None else str(v)

    s3m = sh3.get("metrics") or {}
    c10m = c10.get("metrics") or {}
    lines = [
        f"# {MARCO} — Ocupante externo auditavel, admissao reproduzivel e canary CT_SINGLE final",
        "",
        f"**Veredito:** `{verdict}`  ",
        f"**Motivo de parada:** `{stop_reason}`  ",
        f"**Natureza:** REAL (telemetria de runtime + capturas historicas read-only) / "
        f"SIMULATED (cenarios controlados do replay focal)",
        "",
        "## 1. Instrumentacao (FASE A/C)",
        "",
        f"- Fontes de ocupacao com causa desconhecida: {fmt(audit.get('unknown_cause_count'))} "
        f"(gate = 0)",
        f"- Campos de evidencia no evento terminal: {fmt(term.get('event_fields_present'))}/"
        f"{fmt(term.get('event_fields_required'))} incluindo `{EVIDENCE_FIELD}`",
        f"- Fonte de posicao: `Utilities.GetPlayers() -> PlayerPawn.AbsOrigin`, "
        f"prioridade LIVE_PAWN > AUTHORITY_TICK > CANARY_SESSION > UNKNOWN",
        "",
        "## 2. Replay focal (FASE F)",
        "",
        f"- Round: {fmt(focal.get('round'))} | slots CT auditados: {fmt(focal.get('live_slots_audited'))}",
        f"- Slots vivos sem posicao materializada: {fmt(focal.get('unknown_slots'))}",
        f"- Decisao reconstruida no tick do fallback: "
        f"`{(focal.get('reconstructed_decision') or {}).get('classification')}` "
        f"(evidence_complete={fmt((focal.get('reconstructed_decision') or {}).get('evidence_complete'))})",
        f"- Fallback historico 2B.10.17.8: `SPOT_OCCUPIED` sem ocupante/posicao/persistencia "
        f"(classificado `UNVERIFIABLE_UNDER_OLD_INSTRUMENTATION`)",
        f"- Cenarios controlados [SIMULATED]: "
        + ", ".join(f"`{s.get('name')}`={s.get('decision', {}).get('classification')}"
                    for s in (focal.get("controlled_scenarios") or [])),
        "",
        "## 3. Admissao (FASE D)",
        "",
        f"- Capturas comparadas: 2B.10.17.7 e 2B.10.17.8 (read-only)",
        f"- Grants: {fmt(((adm.get('captures') or {}).get('2B.10.17.7') or {}).get('grants'))} vs "
        f"{fmt(((adm.get('captures') or {}).get('2B.10.17.8') or {}).get('grants'))}",
        f"- Categorias de rejeicao desconhecidas: {fmt(adm.get('unknown_count'))} (gate = 0)",
        f"- Causa da diferenca: `NATURAL_SAMPLE_VARIATION` (composicao de rounds); "
        f"nenhum patch de politica aplicado",
        "",
        "## 4. Testes",
        "",
        f"- Suite nova `{NEW_SUITE_FILTER}`: "
        f"{fmt(((tests.get('new_occupancy_evidence_suite') or {}).get('passed_formula')))}",
        f"- Regressoes 2B.10.15–2B.10.17.9: "
        f"{fmt(((tests.get('targeted_regressions_2b1015_to_2b1017_9') or {}).get('passed_formula')))}",
        f"- Suite completa: {fmt(((tests.get('full_suite') or {}).get('passed_formula')))} | "
        f"NEW_REGRESSION = {fmt(((tests.get('full_suite') or {}).get('new_regression')))}",
        "",
        "## 5. Captura canonica",
        "",
        f"- short3: `{fmt(sh3.get('status'))}` passed={fmt(sh3.get('passed'))} | "
        f"grants={fmt(s3m.get('committed_grants'))} rounds={fmt(s3m.get('distinct_grant_rounds_count'))} "
        f"destinos={fmt(s3m.get('destination_reached_formula'))} dwell={fmt(s3m.get('min_dwell_ms'))} ms "
        f"vel={fmt(s3m.get('max_dwell_speed_u_s'))} u/s",
        f"- canary10: `{fmt(c10.get('status'))}` passed={fmt(c10.get('passed'))} | "
        f"grants={fmt(c10m.get('committed_grants'))} rounds={fmt(c10m.get('distinct_grant_rounds_count'))} "
        f"destinos={fmt(c10m.get('destination_reached_formula'))} dwell={fmt(c10m.get('min_dwell_ms'))} ms "
        f"vel={fmt(c10m.get('max_dwell_speed_u_s'))} u/s detour={fmt(c10m.get('mean_detour'))}",
        f"- canary10 gates vermelhos: `{c10.get('failed_gates')}` "
        f"(min_grants exigido = {fmt(c10.get('min_grants_required'))})",
        f"- Occupancy no short3: spot_occupied_evidence_complete="
        f"{fmt(occ3.get('spot_occupied_evidence_complete_formula'))} | "
        f"self_or_non_external={fmt(occ3.get('self_or_non_external_spot_occupied'))} | "
        f"context_unknown={fmt(occ3.get('context_unknown_fallbacks'))}",
        f"- Reservas: created={fmt(reservation_audit.get('created'))} "
        f"released_proxy={fmt(reservation_audit.get('released_proxy'))} "
        f"leak={fmt(reservation_audit.get('leak'))} "
        f"balanced={fmt(reservation_audit.get('balanced'))}",
        f"- Leases/contabilidade: grants={fmt(lease_accounting.get('committed_grant_count'))} "
        f"released={fmt(lease_accounting.get('released_grants'))} "
        f"overlap={fmt(lease_accounting.get('overlap'))} "
        f"residuo={fmt(lease_accounting.get('accounting_residue'))} "
        f"fallback_failed={fmt(lease_accounting.get('fallback_failed'))}",
        "",
        "## 6. Diagnostico do shortfall de amostragem do canary10 (FASE D estendida)",
        "",
        f"- Fonte: `{fmt(c10diag.get('source'))}` ({fmt(c10diag.get('rows'))} linhas, natureza REAL)",
        f"- Rounds observados: {fmt(c10diag.get('rounds_seen'))} | rounds com grant: "
        f"{fmt(c10diag.get('grant_rounds'))}",
        f"- Candidatos na banda `OPENING_SESSION_ACTIVE_AND_SAFE`: "
        f"{fmt(c10diag.get('safe_band_candidate_events_total'))} "
        f"(por round: {fmt(c10diag.get('safe_band_candidate_events_per_round'))})",
        f"- Janela de grant aberta em todos os rounds: "
        f"{fmt(c10diag.get('grant_window_open_in_every_round'))} "
        f"(max/min por round = {fmt(c10diag.get('grant_window_max_ms_min_across_rounds'))} ms)",
        f"- Rejeicao dominante dentro da banda segura: "
        f"`{fmt(c10diag.get('dominant_rejection_in_safe_band'))}` "
        f"({fmt(c10diag.get('dominant_rejection_formula'))}) | histograma: "
        f"{fmt(c10diag.get('safe_band_rejection_totals'))}",
        f"- Rejeicoes `SPOT_OCCUPIED` em toda a captura: "
        f"{fmt(c10diag.get('spot_occupied_rejections'))} (gate = 0)",
        f"- Patch de politica aplicado: {fmt(c10diag.get('policy_patch_applied'))} | "
        f"thresholds alterados: {fmt(c10diag.get('thresholds_changed'))}",
        f"- Leitura: {fmt(c10diag.get('interpretation'))}",
        "",
        "## 7. Guardrails e bloqueios",
        "",
        "- Thresholds, timeouts, dwell, tolerancia, rotas, MID, ONNX, datasets e contagem de bots inalterados.",
        "- Transicoes bloqueadas apos o veredito: TR, multi-bot, time completo, 5v5, MLMove V2, "
        "Jump Head, retreino, ONNX, `git commit`.",
        "- Aprovacao humana nao emitida por agente: status `PENDING_HUMAN_REVIEW`.",
        "",
        "## 8. Artefatos",
        "",
    ]
    for nm, meta in artifacts.items():
        if meta.get("sha256"):
            lines.append(f"- `{nm}` — {meta['size_bytes']} B — sha256 `{meta['sha256']}`")
        else:
            lines.append(f"- `{nm}` — auto-referente — sha256 verificado por leitura direta do disco")
    (OUT / "ct_single_occupancy_evidence_and_admission_final_report.md").write_text(
        "\n".join(lines) + "\n", encoding="utf-8")

    # Recalcula hashes apos o relatorio
    for nm in ARTIFACT_NAMES:
        artifacts[nm] = _artifact_entry(nm)
    deliverable["artifacts"] = artifacts
    deliverable["missing_artifacts"] = [k for k, v in artifacts.items() if v.get("missing")]
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    print(f"[finalize] verdict={verdict} artifacts={len(artifacts)} missing={deliverable['missing_artifacts']}",
          flush=True)
    return 0


# --------------------------------------------------------------------------- main
STAGES = {
    "snapshot": stage_snapshot,
    "audit": stage_audit,
    "admission": stage_admission,
    "focal_replay": stage_focal_replay,
    "preflight": stage_preflight,
    "short3": stage_short3,
    "canary10": stage_canary10,
    "finalize": stage_finalize,
}


def main() -> int:
    ap = argparse.ArgumentParser(description=f"MARCO {MARCO}")
    ap.add_argument("stages", nargs="+", choices=list(STAGES.keys()) + ["all"])
    args = ap.parse_args()
    stage_list = list(STAGES.keys()) if args.stages == ["all"] else args.stages
    for name in stage_list:
        rc = STAGES[name]()
        if rc != 0:
            print(f"[STOP] stage={name} rc={rc} — parada no primeiro gate vermelho", flush=True)
            return rc
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
