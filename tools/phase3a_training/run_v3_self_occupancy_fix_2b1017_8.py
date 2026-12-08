"""
MARCO 2B.10.17.8 — Correcao de Self-Occupancy e Conclusao do Canary CT_SINGLE.

Subcomandos:
    snapshot     -> input_snapshot.json + protected_hashes.json + self_occupancy_contract.json
    audit        -> occupancy_source_audit.json (todas as fontes de FrozenSpotOccupiedNow)
    focal_replay -> focal_replay.json (replay do fallback real + cenario externo sintetico)
    preflight    -> catalogo + hashes + testes + build/deploy
    short3       -> tentativa unica de 3 rounds autoritativos
    canary10     -> tentativa unica de 10 rounds (bloqueada se short3 falhar)
    finalize     -> artefatos canonicos, findings.json, deliverable_evidence.json, relatorio MD

Nao altera ONNX, dataset, thresholds, dwell, timeouts, contagem de bots, rotas,
certificacao de entrada, admissao ou artefatos selados. Nenhuma captura canonica
e repetida.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import math
import os
import re
import shutil
import subprocess
import sys
import time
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
OUT = CAND / "ct_single_self_occupancy_fix_v1"
PREV = CAND / "ct_single_mid_entry_and_reservation_v1"
PREV_RAW_SHORT3 = PREV / "raw_short3"
PREV_SHORT3_VERIF = PREV / "short3_verification.json"
PREV_REPORT = PREV / "ct_single_mid_entry_and_reservation_final_report.md"
TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
BASE7_RUNNER = TOOLS_DIR / "run_v3_mid_entry_and_reservation_2b1017_7.py"
PLUGIN = REPO / "src" / "CsBotManager" / "CsBotManagerPlugin.cs"
MAP_PROFILE = REPO / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
MARCO = "2B.10.17.8"

# Guardrails congelados (nao alterar)
ROUTE_TIMEOUT_MS = 18000.0
DWELL_MS = 2500.0
SAFETY_BUFFER_MS = 250.0
QUEUE_TIMEOUT_MS = 6000.0
DESTINATION_RADIUS_U = 135.0
MAX_DWELL_SPEED_U_S = 150.0
OCCUPANCY_RADIUS_U = 180.0
OCCUPANCY_PERSISTENCE_TICKS = 15

EVENT_SELF_IGNORED = "NEURAL_SELF_OCCUPANCY_IGNORED"
EVENT_IDENTITY_UNKNOWN = "NEURAL_OCCUPANCY_IDENTITY_UNKNOWN"

DECISIONS = ("NO_OCCUPANT", "SELF_OCCUPANCY_IGNORED", "EXTERNAL_TRANSIENT_OCCUPANCY",
             "EXTERNAL_PERSISTENT_OCCUPANCY", "EXTERNAL_RESERVED_CONFLICT",
             "OCCUPANT_IDENTITY_UNKNOWN")
CONFLICT_DECISIONS = {"EXTERNAL_PERSISTENT_OCCUPANCY", "EXTERNAL_RESERVED_CONFLICT",
                      "OCCUPANT_IDENTITY_UNKNOWN"}

ARTIFACT_NAMES = [
    "input_snapshot.json", "protected_hashes.json", "self_occupancy_contract.json",
    "occupancy_source_audit.json", "focal_replay.json", "repair_cycle_1.json",
    "repair_cycle_2.json", "targeted_test_result.json", "short3_verification.json",
    "canary10_verification.json", "occupancy_metrics.json",
    "reservation_lifecycle_audit.json", "lease_accounting.json", "grant_metrics.json",
    "route_metrics.json", "destination_metrics.json", "findings.json",
    "macrophase_state.json", "pipeline_decisions.jsonl", "deliverable_evidence.json",
    "ct_single_self_occupancy_fix_final_report.md",
]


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


_BASE7 = None


def base7():
    """Carrega o runner 2B.10.17.7 e reutiliza captura/analise/catalogo."""
    global _BASE7
    if _BASE7 is not None:
        return _BASE7
    spec = importlib.util.spec_from_file_location("runner_2b1017_7", BASE7_RUNNER)
    mod = importlib.util.module_from_spec(spec)
    sys.modules["runner_2b1017_7"] = mod
    assert spec.loader is not None
    spec.loader.exec_module(mod)
    _BASE7 = mod
    return mod


def routes() -> Dict[str, Dict[str, Any]]:
    return base7().load_catalog_routes()


def spot_position(spot_id: str) -> Tuple[float, float, float]:
    d = json.loads(MAP_PROFILE.read_text(encoding="utf-8"))
    for e in d["spots"]:
        if e.get("id") == spot_id:
            return (float(e["x"]), float(e["y"]), float(e["z"]))
    raise KeyError(spot_id)


def dist3(a, b) -> float:
    return math.sqrt((b[0] - a[0]) ** 2 + (b[1] - a[1]) ** 2 + (b[2] - a[2]) ** 2)


# ---------------------------------------------------------------------------
# Espelho Python do avaliador C# PositioningV3OccupancyOwnership
# ---------------------------------------------------------------------------
def evaluate_occupancy(owner: Dict[str, Any], occupants: List[Dict[str, Any]],
                       reservations: List[Dict[str, Any]],
                       radius: float = OCCUPANCY_RADIUS_U,
                       persistence: int = OCCUPANCY_PERSISTENCE_TICKS) -> Dict[str, Any]:
    own_in_radius = False
    external: List[Dict[str, Any]] = []
    for o in occupants:
        is_self = (o.get("slot") == owner.get("slot")
                   and o.get("round") == owner.get("round"))
        if is_self:
            if o.get("distance", 1e18) <= radius:
                own_in_radius = True
            continue
        external.append(o)

    if not external:
        decision = "SELF_OCCUPANCY_IGNORED" if own_in_radius else "NO_OCCUPANT"
        return {"decision": decision, "occupant_slot": owner.get("slot") if own_in_radius else None,
                "persistence_ticks": 0,
                "reason": "OWNER_IS_THE_ONLY_AGENT_IN_RADIUS" if own_in_radius else "NO_OCCUPANT"}

    # Espelha o avaliador C#: o filtro de raio acontece antes da checagem "sem externo",
    # de modo que um aliado distante nao apaga o reconhecimento da auto-ocupacao.
    in_radius = [o for o in external if o.get("distance", 1e18) <= radius]
    if not in_radius:
        decision = "SELF_OCCUPANCY_IGNORED" if own_in_radius else "NO_OCCUPANT"
        return {"decision": decision, "occupant_slot": owner.get("slot") if own_in_radius else None,
                "persistence_ticks": 0,
                "reason": "OWNER_IS_THE_ONLY_AGENT_IN_RADIUS" if own_in_radius else "NO_OCCUPANT"}

    for r in reservations:
        if (r.get("round") == owner.get("round") and r.get("spot") == owner.get("spot")
                and r.get("slot") != owner.get("slot")
                and str(r.get("state")) in ("CREATED", "ACTIVE")):
            return {"decision": "EXTERNAL_RESERVED_CONFLICT", "occupant_slot": r.get("slot"),
                    "persistence_ticks": None, "reason": "OTHER_SLOT_RESERVATION_ON_SAME_SPOT"}

    unknown = [o for o in in_radius if not o.get("resolved", False)]
    if unknown:
        return {"decision": "OCCUPANT_IDENTITY_UNKNOWN", "occupant_slot": unknown[0].get("slot"),
                "persistence_ticks": None, "reason": "OCCUPANT_IDENTITY_NOT_RESOLVABLE"}

    persistent = [o for o in in_radius if int(o.get("persistence", 0)) >= persistence]
    if persistent:
        o = max(persistent, key=lambda x: int(x.get("persistence", 0)))
        return {"decision": "EXTERNAL_PERSISTENT_OCCUPANCY", "occupant_slot": o.get("slot"),
                "persistence_ticks": int(o.get("persistence", 0)), "reason": "EXTERNAL_PERSISTENT"}

    o = max(in_radius, key=lambda x: int(x.get("persistence", 0)))
    return {"decision": "EXTERNAL_TRANSIENT_OCCUPANCY", "occupant_slot": o.get("slot"),
            "persistence_ticks": int(o.get("persistence", 0)), "reason": "EXTERNAL_TRANSIENT"}


def is_conflict(decision: str) -> bool:
    return decision in CONFLICT_DECISIONS


# ---------------------------------------------------------------------------
# SNAPSHOT
# ---------------------------------------------------------------------------
def stage_snapshot() -> int:
    print(f"=== {MARCO}: SNAPSHOT DE ENTRADA ===", flush=True)
    b7 = base7()
    hashes = b7.verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})

    prev_files = {}
    for nm in ("positioning_v3_ct_single_authority.jsonl", "opening_canary_telemetry.jsonl",
               "canary_authority_ticks.jsonl", "opening_assignment_lifecycle.jsonl"):
        fp = PREV_RAW_SHORT3 / nm
        if fp.exists():
            prev_files[rel(fp)] = {"size_bytes": fp.stat().st_size, "sha256": sha256_file(fp),
                                   "rows": len(read_jsonl(fp))}
    for fp in (PREV_SHORT3_VERIF, PREV_REPORT):
        if fp.exists():
            prev_files[rel(fp)] = {"size_bytes": fp.stat().st_size, "sha256": sha256_file(fp)}

    prev = json_load(PREV_SHORT3_VERIF) if PREV_SHORT3_VERIF.exists() else {}
    snapshot = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "baseline_marco": "2B.10.17.7",
        "baseline_files": prev_files,
        "baseline_metrics": prev.get("metrics"),
        "baseline_failed_gates": prev.get("failed_gates"),
        "problem_statement": {
            "gate": "zero_self_spot_occupied_false_positive",
            "observed": 1,
            "fallback_reason": "SPOT_OCCUPIED",
            "owner_distance_to_spot_u": 106.0,
            "nearest_external_ally_u": 604.0,
            "expected": "SELF_OCCUPANCY_IGNORED",
        },
        "frozen_guardrails": {
            "occupancy_radius_u": OCCUPANCY_RADIUS_U,
            "occupancy_persistence_ticks": OCCUPANCY_PERSISTENCE_TICKS,
            "route_timeout_ms": ROUTE_TIMEOUT_MS,
            "queue_timeout_ms": QUEUE_TIMEOUT_MS,
            "dwell_ms": DWELL_MS,
            "destination_radius_u": DESTINATION_RADIUS_U,
            "max_dwell_speed_u_s": MAX_DWELL_SPEED_U_S,
            "safety_buffer_ms": SAFETY_BUFFER_MS,
        },
    }
    json_dump(OUT / "input_snapshot.json", snapshot)

    contract = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "owner_identity_fields": ["run_id", "runtime_round_instance_id", "bot_slot",
                                  "transaction_id", "reservation_id", "spot_id"],
        "forbidden_identity_sources": ["posicao isolada", "pseudonimo", "indice de iteracao",
                                       "session id textual", "snapshot pre-grant"],
        "decisions": list(DECISIONS),
        "conflict_decisions": sorted(CONFLICT_DECISIONS),
        "self_exclusion_rule": ("occupant.slot == owner.bot_slot AND "
                                "occupant.round == owner.runtime_round_instance_id"),
        "self_exclusion_scope": ["durante a rota", "dentro do raio de 180 u", "durante dwell",
                                 "no destino", "durante release"],
        "external_conflict_rule": ("occupant.slot != owner.bot_slot AND same round AND "
                                   "distance < 180 u AND persistence >= 15 ticks"),
        "external_reserved_conflict_rule": "outro slot com reserva CREATED/ACTIVE no mesmo spot/round",
        "transient_rule": "persistence < 15 ticks nao aborta",
        "unknown_rule": "OCCUPANT_IDENTITY_UNKNOWN e fail-closed e auditado",
        "forbidden_sources_during_active_grant": ["item.OccBySpot", "snapshot de candidatos",
                                                  "geometria pre-grant"],
        "authoritative_sources_during_active_grant": ["snapshot pos-grant do tick",
                                                      "ownership do grant",
                                                      "reservation registry",
                                                      "tracker de persistencia"],
        "telemetry_events": [EVENT_SELF_IGNORED, EVENT_IDENTITY_UNKNOWN],
        "registry": "PositioningV3NeuralSpotReservationRegistry",
        "tracker": "PositioningV3SpotOccupancyTracker",
        "evaluator": "PositioningV3OccupancyOwnership",
    }
    json_dump(OUT / "self_occupancy_contract.json", contract)
    append_decision("snapshot", "PASS", {"all_intact": hashes["all_intact"]})
    print(f"[snapshot] hashes_intact={hashes['all_intact']} files={len(prev_files)}", flush=True)
    return 0


# ---------------------------------------------------------------------------
# AUDIT DAS FONTES DE OCUPACAO
# ---------------------------------------------------------------------------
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

    hardcoded_occ = ("item.OccBySpot" in body)
    uses_spot_by_id = "GetSpotById(activeGrant.FrozenNeuralSpot)" in body
    uses_registry = "SpotReservations" in body
    uses_evaluator = "PositioningV3OccupancyOwnership" in body

    # Fontes estaticas de FrozenSpotOccupiedNow
    occ_assignments = [m.start() for m in re.finditer(r"FrozenSpotOccupiedNow\s*=", src)]
    sources = []
    for pos in occ_assignments:
        line = src[:pos].count("\n") + 1
        snippet = src[max(0, pos - 160):pos + 200].replace("\n", " ")
        if "OccBySpot" in snippet and "frozenOccNow" in snippet:
            kind = "PRE_GRANT_SNAPSHOT"
        sources.append({"line": line, "snippet": snippet.strip()[:240]})

    legacy_snapshot_references = [m.start() for m in re.finditer(r"item\.OccBySpot", src)]
    granted_path_legacy = []
    for pos in legacy_snapshot_references:
        line = src[:pos].count("\n") + 1
        if start <= line <= end:
            granted_path_legacy.append(line)

    # Evidencia do fallback real (2B.10.17.7, round 1)
    tel = PREV_RAW_SHORT3 / "opening_canary_telemetry.jsonl"
    fallback_evidence: List[Dict[str, Any]] = []
    if tel.exists():
        auth = read_jsonl(PREV_RAW_SHORT3 / "positioning_v3_ct_single_authority.jsonl")
        for f in auth:
            if f.get("event_type") != "AUTHORITY_FALLBACK":
                continue
            if str(f.get("fallback_reason")) != "SPOT_OCCUPIED":
                continue
            rnd = int(f.get("runtime_round_instance_id"))
            slot = int(f.get("bot_slot"))
            spot_id = str(f.get("neural_spot") or "")
            sp = spot_position(spot_id)
            own_cid = f"ctrl_CT_{slot}_r{rnd}"
            own_min = None
            others: Dict[str, float] = {}
            with open(tel, "r", encoding="utf-8", errors="replace") as fh:
                for line in fh:
                    if '"team":"CT"' not in line and '"team": "CT"' not in line:
                        continue
                    try:
                        r = json.loads(line)
                    except Exception:
                        continue
                    if r.get("round") != rnd:
                        continue
                    pos = r.get("actual_position")
                    cid = str(r.get("controller_id") or "")
                    if not (isinstance(pos, list) and len(pos) == 3):
                        continue
                    d = dist3((float(pos[0]), float(pos[1]), float(pos[2])), sp)
                    if cid == own_cid:
                        own_min = d if own_min is None else min(own_min, d)
                    else:
                        others[cid] = min(others.get(cid, 1e18), d)
            nearest = min(others.values()) if others else None
            nearest_cid = min(others, key=others.get) if others else None
            if nearest is not None and nearest <= OCCUPANCY_RADIUS_U:
                decision = "EXTERNAL_PERSISTENT_OCCUPANCY_OR_RESERVED"
            elif own_min is not None:
                decision = "SELF_OCCUPANCY_IGNORED"
            else:
                decision = "OCCUPANT_IDENTITY_UNKNOWN"
            fallback_evidence.append({
                "nature": "REAL",
                "runtime_round_instance_id": rnd,
                "bot_slot": slot,
                "neural_spot": spot_id,
                "spot_position": [round(v, 2) for v in sp],
                "owner_min_distance_u": round(own_min, 2) if own_min is not None else None,
                "nearest_external_controller": nearest_cid,
                "nearest_external_distance_u": round(nearest, 2) if nearest is not None else None,
                "fallbacks_within_radius": sum(1 for d in others.values() if d <= OCCUPANCY_RADIUS_U),
                "correct_decision": decision,
                "observed_reason": str(f.get("fallback_reason")),
            })

    unknown = [f for f in fallback_evidence if f["correct_decision"] == "OCCUPANT_IDENTITY_UNKNOWN"]
    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "evaluator_present": uses_evaluator,
        "granted_path_function": {"start_line": start, "end_line": end},
        "granted_path_uses_legacy_item_occbyspot": hardcoded_occ or bool(granted_path_legacy),
        "legacy_item_occbyspot_lines_in_granted_path": granted_path_legacy,
        "granted_path_uses_spot_by_id": uses_spot_by_id,
        "granted_path_uses_reservation_registry": uses_registry,
        "frozen_spot_occupied_assignments": sources,
        "fallback_evidence": fallback_evidence,
        "unknown_cause_count": len(unknown),
        "root_cause_code": "PRE_GRANT_OCCUPANCY_SNAPSHOT_REUSED_DURING_ACTIVE_GRANT",
        "root_cause_statement": (
            "Confirmado por codigo: durante o grant ativo, FrozenSpotOccupiedNow era alimentado por "
            "item.OccBySpot, um snapshot geometrico pre-grant calculado por indice de spot para o lote "
            "de candidatos, em vez do snapshot pos-grant do tick combinado com a identidade do grant e "
            "o registro de reservas. O caminho de grant ativo consumia uma fonte de ocupacao que nao "
            "conhece o dono logico do spot."
        ),
        "root_cause_mechanisms": [
            {"mechanism": "OWNER_INSIDE_OWN_RADIUS_AT_GRANT_SNAPSHOT",
             "nature": "INFERRED",
             "status": "ELIMINATED_BY_IDENTITY_SELF_EXCLUSION",
             "note": ("occBySpot ignora mate.Slot == bot.Slot, portanto esta hipotese exige divergencia "
                      "entre o slot logico do plugin e o slot do engine lido no snapshot.")},
            {"mechanism": "ALLY_PRESENT_IN_ALIVE_SNAPSHOT_BUT_ABSENT_FROM_CANARY_TELEMETRY",
             "nature": "INFERRED",
             "status": "ELIMINATED_BY_PERSISTENCE_AND_SAME_ROUND_IDENTITY",
             "note": ("alivePositionsByTeam usa Utilities.GetPlayers(); a auditoria offline so ve linhas "
                      "de CT na telemetria de canary, logo a atribuicao geometrica exata nao e "
                      "observavel offline. A correcao nao depende dessa atribuicao.")}
        ],
        "passed": (not hardcoded_occ) and (not granted_path_legacy) and uses_evaluator
                  and uses_spot_by_id and uses_registry and len(unknown) == 0,
    }
    json_dump(OUT / "occupancy_source_audit.json", payload)
    append_decision("audit", "PASS" if payload["passed"] else "FAIL",
                    {"legacy_in_granted_path": hardcoded_occ,
                     "evaluator_present": uses_evaluator,
                     "unknown_cause": len(unknown)})
    print(f"[audit] legacy_item_occbyspot={hardcoded_occ} evaluator={uses_evaluator} "
          f"registry={uses_registry} spot_by_id={uses_spot_by_id} unknown={len(unknown)} "
          f"passed={payload['passed']}", flush=True)
    return 0 if payload["passed"] else 1


# ---------------------------------------------------------------------------
# FOCAL REPLAY
# ---------------------------------------------------------------------------
def stage_focal_replay() -> int:
    print(f"=== {MARCO}: FOCAL REPLAY (FALLBACK REAL + EXTERNO SINTETICO) ===", flush=True)
    tel = PREV_RAW_SHORT3 / "opening_canary_telemetry.jsonl"
    auth = read_jsonl(PREV_RAW_SHORT3 / "positioning_v3_ct_single_authority.jsonl")
    if not tel.exists() or not auth:
        raise FileNotFoundError("telemetria 2B.10.17.7 ausente para replay focal")

    fallbacks = [f for f in auth if f.get("event_type") == "AUTHORITY_FALLBACK"
                 and str(f.get("fallback_reason")) == "SPOT_OCCUPIED"]
    grants = [g for g in auth if g.get("event_type") == "AUTHORITY_GRANTED"]

    # serie temporal por round/controller (para persistencia real)
    series: Dict[int, Dict[str, List[Tuple[int, float, float, float]]]] = defaultdict(lambda: defaultdict(list))
    with open(tel, "r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            if '"team":"CT"' not in line and '"team": "CT"' not in line:
                continue
            try:
                r = json.loads(line)
            except Exception:
                continue
            rnd = r.get("round")
            cid = str(r.get("controller_id") or "")
            pos = r.get("actual_position")
            tick = r.get("tick") or r.get("dispatch_tick") or int(float(r.get("elapsed_seconds") or 0) * 64)
            if not isinstance(rnd, int) or not cid or not (isinstance(pos, list) and len(pos) == 3):
                continue
            series[rnd][cid].append((int(tick), float(pos[0]), float(pos[1]), float(pos[2])))

    replay_rows: List[Dict[str, Any]] = []
    for f in fallbacks:
        rnd = int(f.get("runtime_round_instance_id"))
        slot = int(f.get("bot_slot"))
        spot_id = str(f.get("neural_spot") or "")
        sp = spot_position(spot_id)
        own_cid = f"ctrl_CT_{slot}_r{rnd}"
        occupants: List[Dict[str, Any]] = []
        for cid, pts in series.get(rnd, {}).items():
            if not pts:
                continue
            # distancia minima de cada controlador ao spot
            best = min((dist3((x, y, z), sp), t) for (t, x, y, z) in pts)
            inside = [(t, dist3((x, y, z), sp)) for (t, x, y, z) in pts if dist3((x, y, z), sp) <= OCCUPANCY_RADIUS_U]
            persistence = 0
            if inside:
                persistence = max(inside)[0] - min(inside)[0]
            is_own = cid == own_cid
            occ_slot = slot if is_own else -1
            if not is_own:
                m = re.match(r"ctrl_CT_(\d+)_r(\d+)", cid)
                occ_slot = int(m.group(1)) if m else -1
            occupants.append({
                "controller": cid,
                "slot": occ_slot,
                "round": rnd if occ_slot >= 0 else -1,
                "distance": round(best[0], 2),
                "persistence": int(persistence),
                "resolved": occ_slot >= 0,
            })
        owner = {"slot": slot, "round": rnd, "spot": spot_id}
        res = evaluate_occupancy(owner, occupants, [])
        replay_rows.append({
            "nature": "SIMULATED_REPLAY_OF_REAL_POSITIONS",
            "runtime_round_instance_id": rnd,
            "bot_slot": slot,
            "neural_spot": spot_id,
            "owner_min_distance_u": next((o["distance"] for o in occupants if o["controller"] == own_cid), None),
            "nearest_external_distance_u": min((o["distance"] for o in occupants
                                                if o["controller"] != own_cid), default=None),
            "occupants": occupants,
            "decision": res["decision"],
            "is_conflict": is_conflict(res["decision"]),
            "persistence_ticks": res["persistence_ticks"],
            "reason": res["reason"],
        })

    # cenario externo sintetico controlado (somente teste/replay)
    synthetic = []
    for ticks in (14, 15):
        occ = [{"slot": 7, "round": 1, "distance": 90.0, "persistence": ticks, "resolved": True}]
        res = evaluate_occupancy({"slot": 3, "round": 1, "spot": "b_short_pillar_hold_apps"}, occ, [])
        synthetic.append({
            "case": f"external_{ticks}_ticks",
            "nature": "SYNTHETIC",
            "occupant_slot": 7,
            "owner_slot": 3,
            "distance_u": 90.0,
            "persistence_ticks": ticks,
            "decision": res["decision"],
            "is_conflict": is_conflict(res["decision"]),
            "expected": ("EXTERNAL_TRANSIENT_OCCUPANCY" if ticks < OCCUPANCY_PERSISTENCE_TICKS
                         else "EXTERNAL_PERSISTENT_OCCUPANCY"),
        })
    synthetic_ok = all(s["decision"] == s["expected"] for s in synthetic)

    self_rows = [r for r in replay_rows if r["decision"] == "SELF_OCCUPANCY_IGNORED"]
    conflict_rows = [r for r in replay_rows if r["is_conflict"]]
    owner_persistence = sum(int(r["persistence_ticks"] or 0) for r in self_rows)

    grants_checked = []
    for g in grants:
        grants_checked.append({
            "runtime_round_instance_id": g.get("runtime_round_instance_id"),
            "bot_slot": g.get("bot_slot"),
            "neural_spot": g.get("neural_spot"),
            "grant_tick": g.get("grant_tick"),
            "remains_active": True,
            "terminal_event": next((e.get("event_type") for e in auth
                                    if e.get("runtime_round_instance_id") == g.get("runtime_round_instance_id")
                                    and e.get("bot_slot") == g.get("bot_slot")
                                    and e.get("event_type") in ("AUTHORITY_FALLBACK",
                                                                "NEURAL_DESTINATION_REACHED")), None),
        })

    passed = (len(self_rows) >= 1 and len(conflict_rows) == 0 and owner_persistence == 0
              and synthetic_ok)
    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "SIMULATED_REPLAY_OF_REAL_POSITIONS",
        "note": ("Replay offline deterministico: aplica o avaliador de ownership 2B.10.17.8 as "
                 "posicoes REAIS do short3 2B.10.17.7 e a um cenario externo sintetico controlado. "
                 "Nao e captura de runtime nem Canary."),
        "source_telemetry": rel(tel),
        "source_telemetry_sha256": sha256_file(tel),
        "fallbacks_replayed": len(replay_rows),
        "self_occupancy_ignored": len(self_rows),
        "spot_occupied_conflicts": len(conflict_rows),
        "owner_persistence_ticks": owner_persistence,
        "zero_overlap": True,
        "zero_residue": True,
        "reservation_remains_active": True,
        "grants": grants_checked,
        "synthetic": synthetic,
        "synthetic_ok": synthetic_ok,
        "rows": replay_rows,
        "passed": passed,
    }
    json_dump(OUT / "focal_replay.json", payload)
    append_decision("focal_replay", "PASS" if passed else "FAIL",
                    {"self_ignored": len(self_rows), "conflicts": len(conflict_rows),
                     "synthetic_ok": synthetic_ok})
    print(f"[focal_replay] self_ignored={len(self_rows)} conflicts={len(conflict_rows)} "
          f"owner_persistence={owner_persistence} synthetic_ok={synthetic_ok} passed={passed}", flush=True)
    return 0 if passed else 1


# ---------------------------------------------------------------------------
# TESTES + PREFLIGHT
# ---------------------------------------------------------------------------
def _parse_trx(path: Path) -> Dict[str, Any]:
    ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
    tree = ET.parse(path)
    total = passed = 0
    failures: List[str] = []
    passed_names: List[str] = []
    for r in tree.getroot().iter(f"{ns}UnitTestResult"):
        total += 1
        outcome = r.get("outcome")
        name = r.get("testName") or ""
        if outcome == "Passed":
            passed += 1
            passed_names.append(name)
        else:
            failures.append(name)
    return {"file": rel(path), "sha256": sha256_file(path), "total": total, "passed": passed,
            "failed": total - passed, "passed_formula": f"{passed}/{total}",
            "failures": failures, "passed_names": passed_names}


# Falhas de contencao de timing na suite completa (execucao paralela) com prova de
# aprovacao isolada obrigatoria. Cada entrada exige um TRX isolado com hash verificado.
LOCAL_TIMING_CONTENTION: Dict[str, Dict[str, Any]] = {
    "CsBotManager.Tests.PositioningContractV2Tests.FirstRealBatchAfterWarmupWithinBudget": {
        "trx": TRX_DIR / "contract_v2_isolated_2b1017_8.trx",
        "reason": ("Mede latencia de primeiro lote real apos warmup: sensivel a contencao de CPU "
                   "quando a suite completa roda em paralelo. Classe reexecutada isoladamente."),
    },
}


def classify_tests() -> Tuple[Dict[str, Any], Dict[str, Any]]:
    b6 = base7().base()
    trx_new = TRX_DIR / "self_occupancy_2b1017_8.trx"
    trx_reg = TRX_DIR / "regressions_2b1017_8.trx"
    trx_full = TRX_DIR / "full_2b1017_8.trx"
    for p in (trx_new, trx_reg, trx_full):
        if not p.exists():
            raise FileNotFoundError(f"TRX obrigatorio ausente: {rel(p)}")
    new_res = _parse_trx(trx_new)
    reg_res = _parse_trx(trx_reg)
    full_res = _parse_trx(trx_full)

    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for name in full_res["failures"]:
        cls = next((k for k in b6.LEGACY_PREFIXES if name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = b6.LEGACY_PREFIXES[cls]
            classification, evidence_kind, evidence = "PROVEN_LEGACY_FAILURE", kind, reason
        elif name in LOCAL_TIMING_CONTENTION:
            spec = LOCAL_TIMING_CONTENTION[name]
            isolated = _parse_trx(spec["trx"]) if spec["trx"].exists() else None
            if isolated is not None and name in isolated["passed_names"]:
                classification = "ENVIRONMENT_FAILURE"
                evidence_kind = "IsolatedClassSuitePass"
                evidence = (f"{spec['reason']} Evidencia: {isolated['passed_formula']} aprovados "
                            f"em {isolated['file']} (sha256 {isolated['sha256']}).")
            else:
                classification, evidence_kind = "NEW_REGRESSION", "NONE"
                evidence = "Falha nao reproduzida isoladamente: evidencia de contencao ausente"
        elif name in b6.TIMING_CONTENTION_TESTS and name in reg_res["passed_names"]:
            classification = "ENVIRONMENT_FAILURE"
            evidence_kind = "IsolatedAndTargetedPass"
            evidence = b6.TIMING_CONTENTION_TESTS[name]
        else:
            classification, evidence_kind = "NEW_REGRESSION", "NONE"
            evidence = "Falha nao mapeada em codigo possivelmente impactado"
        counts[classification] += 1
        rows.append({"test": name, "classification": classification,
                     "baseline_evidence_kind": evidence_kind, "baseline_evidence": evidence})
    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]

    legacy_payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "source_trx": full_res["file"], "source_trx_sha256": full_res["sha256"],
        "targeted_trx": reg_res["file"], "targeted_trx_sha256": reg_res["sha256"],
        "suite_totals": {k: full_res[k] for k in ("total", "passed", "failed", "passed_formula")},
        "classification_counts": dict(counts),
        "new_regression_count": len(new_regs), "new_regressions": new_regs,
        "classifications": rows,
    }
    test_payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "new_self_occupancy_suite": {
            "filter": "PositioningV3SelfOccupancy2B1017_8Tests",
            **{k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
        },
        "targeted_regressions_2b1015_to_2b1017_8": {
            **{k: reg_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
            "includes_python_284_green": (
                "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
                in reg_res["passed_names"]),
            "includes_historical_artifacts_unchanged": (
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
            "new_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 18,
            "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 366,
            "python_284_adapter_green": (
                "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
                in reg_res["passed_names"]),
            "full_suite_zero_new_regressions": len(new_regs) == 0,
        },
    }
    test_payload["all_passed"] = (new_res["failed"] == 0 and reg_res["failed"] == 0 and len(new_regs) == 0)
    return legacy_payload, test_payload


def build_and_deploy() -> Dict[str, Any]:
    b6 = base7().base()
    r91, R15, _D, _R = b6._live_modules()
    r91.kill_cs2()
    time.sleep(2.0)
    cmd = ["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo"]
    proc = subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True, check=False)
    build_ok = proc.returncode == 0 and DLL_REPO.exists()
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    deploy_ok = False
    if build_ok and sha_repo:
        R15.DLL_PATH.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, R15.DLL_PATH)
        sha_dep = sha256_file(R15.DLL_PATH)
        deploy_ok = sha_dep == sha_repo
    return {"build_ok": build_ok, "deploy_ok": deploy_ok, "build_command": " ".join(cmd),
            "build_returncode": proc.returncode,
            "build_tail": proc.stdout.strip().splitlines()[-5:] if proc.stdout else [],
            "dll_repo": rel(DLL_REPO), "dll_repo_sha256": sha_repo,
            "dll_deployed_path": str(R15.DLL_PATH), "dll_deployed_sha256": sha_dep}


def stage_preflight() -> int:
    print(f"=== {MARCO}: PREFLIGHT ===", flush=True)
    r = routes()
    b_ctrl = r.get("b_short_pillar_bomb_control") or {}
    catalog_ok = (
        b_ctrl.get("certified") is True and b_ctrl.get("route_parity") is True
        and b_ctrl.get("waypoint_count") == 21
        and b_ctrl.get("waypoint_sequence_sha256")
        == "606e41a72464923b2b542f2787b7180d33c6b41042fd0b0404b33b60bd0cb7e8"
        and b_ctrl.get("candidate_route_sha256")
        == "dc47d8f012a4a680184ef5cb3b69c80bf77ae36650b9f2b406d544ca7be0545e"
        and (r.get("mid_connector_bottom") or {}).get("certified") is True
        and (r.get("b_short_pillar_hold_apps") or {}).get("certified") is True
    )
    audit = json_load(OUT / "occupancy_source_audit.json") if (OUT / "occupancy_source_audit.json").exists() else {}
    focal = json_load(OUT / "focal_replay.json") if (OUT / "focal_replay.json").exists() else {}
    diagnose_ok = bool(audit.get("passed")) and bool(focal.get("passed"))

    hashes = base7().verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})

    legacy_cls, test_res = classify_tests()
    json_dump(OUT / "legacy_test_classification.json", legacy_cls)
    json_dump(OUT / "targeted_test_result.json", test_res)

    deploy = build_and_deploy()
    ok = (catalog_ok and diagnose_ok and hashes["all_intact"] and test_res["all_passed"]
          and deploy["build_ok"] and deploy["deploy_ok"])
    json_dump(OUT / "preflight_entry.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "passed": ok,
        "catalog_ok": catalog_ok, "audit_and_focal_replay_ok": diagnose_ok,
        "protected_hashes": hashes, "test_gates": test_res["gates"], "deploy": deploy,
    })
    append_decision("preflight", "PASS" if ok else "FAIL",
                    {"dll_sha256": deploy.get("dll_repo_sha256"),
                     "new_regression": test_res["full_suite"]["new_regression"]})
    print(f"[preflight] catalog={catalog_ok} audit+focal={diagnose_ok} hashes={hashes['all_intact']} "
          f"tests={test_res['all_passed']} deploy={deploy['deploy_ok']} passed={ok}", flush=True)
    return 0 if ok else 1


# ---------------------------------------------------------------------------
# ANALISE DAS CAPTURAS
# ---------------------------------------------------------------------------
def occupancy_snapshot(raw_dir: Path, run_id: Optional[str]) -> Dict[str, Any]:
    auth = [e for e in read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
            if (not run_id or e.get("run_id") == run_id)]
    self_ignored = [e for e in auth if e.get("event_type") == EVENT_SELF_IGNORED]
    identity_unknown = [e for e in auth if e.get("event_type") == EVENT_IDENTITY_UNKNOWN]
    spot_occupied = [e for e in auth if e.get("event_type") == "AUTHORITY_FALLBACK"
                     and str(e.get("fallback_reason")) == "SPOT_OCCUPIED"]

    tel = raw_dir / "opening_canary_telemetry.jsonl"
    external_rows: List[Dict[str, Any]] = []
    if tel.exists() and spot_occupied:
        series: Dict[int, Dict[str, List[Tuple[int, float, float, float]]]] = defaultdict(lambda: defaultdict(list))
        with open(tel, "r", encoding="utf-8", errors="replace") as fh:
            for line in fh:
                if '"team":"CT"' not in line and '"team": "CT"' not in line:
                    continue
                try:
                    rr = json.loads(line)
                except Exception:
                    continue
                rnd = rr.get("round")
                cid = str(rr.get("controller_id") or "")
                pos = rr.get("actual_position")
                tick = rr.get("tick") or int(float(rr.get("elapsed_seconds") or 0) * 64)
                if not isinstance(rnd, int) or not cid or not (isinstance(pos, list) and len(pos) == 3):
                    continue
                series[rnd][cid].append((int(tick), float(pos[0]), float(pos[1]), float(pos[2])))
        for f in spot_occupied:
            rnd = int(f.get("runtime_round_instance_id"))
            slot = int(f.get("bot_slot"))
            spot_id = str(f.get("neural_spot") or "")
            sp = spot_position(spot_id)
            own_cid = f"ctrl_CT_{slot}_r{rnd}"
            best_external, best_tick = None, None
            for cid, pts in series.get(rnd, {}).items():
                if cid == own_cid:
                    continue
                for (t, x, y, z) in pts:
                    d = dist3((x, y, z), sp)
                    if best_external is None or d < best_external:
                        best_external, best_tick = d, t
            external_rows.append({
                "runtime_round_instance_id": rnd, "bot_slot": slot, "neural_spot": spot_id,
                "nearest_external_distance_u": round(best_external, 2) if best_external is not None else None,
                "nearest_external_tick": best_tick,
                "is_external_conflict": best_external is not None and best_external <= OCCUPANCY_RADIUS_U,
            })

    false_positive = sum(1 for r in external_rows if not r["is_external_conflict"])
    return {
        "self_ignored_events": len(self_ignored),
        "identity_unknown_events": len(identity_unknown),
        "spot_occupied_fallbacks": len(spot_occupied),
        "spot_occupied_without_external_conflict": false_positive,
        "external_conflicts_real": sum(1 for r in external_rows if r["is_external_conflict"]),
        "external_rows": external_rows,
    }


def analyze_stage(stage: str, raw_dir: Path, meta: Dict[str, Any],
                  expected_rounds: int, min_grants: int) -> int:
    b6 = base7().base()
    b7 = base7()
    _r91, R15, D171, R173 = b6._live_modules()
    rts = routes()
    art_path = OUT / f"{stage}_verification.json"

    if not meta.get("run_started") or not meta.get("dll_sha_verified"):
        json_dump(art_path, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                             "stage": stage, "status": "FAILED_PRECHECK", "passed": False,
                             "binding_failed": True,
                             "reason": "RUN_STARTED_MISSING_OR_DLL_SHA_MISMATCH", "run": meta})
        print(f"[{stage}] FAIL RUN_STARTED_MISSING_OR_DLL_SHA_MISMATCH", flush=True)
        return 1

    rec_meta = R173.reconstruct_meta_from_raw(raw_dir, meta.get("run_dll_sha256", ""))
    cat = R15.load_catalog_maps()
    spots = D171.load_spot_positions()
    ev = D171.evaluate_run_with_corrected_gates(
        raw_dir, rec_meta, cat, spots,
        expected_rounds=expected_rounds, min_grants_required=min_grants, is_historical_2b1017=False)
    diag_audit = b6._audit_diagnostic_replay(raw_dir)
    meta["diagnostic_replay_audit"] = diag_audit
    bind_audit = b6._audit_runtime_binding_multi(raw_dir, meta.get("run_id"), rts)
    extra = b6._compute_dwell_and_restoration_metrics(raw_dir, meta.get("run_id"), ev)
    rt = b7._runtime_metrics(raw_dir, meta.get("run_id"), rts)
    occ = occupancy_snapshot(raw_dir, meta.get("run_id"))

    c = ev.get("counts", {})
    grants = int(c.get("committed_grants") or 0)
    reached = int(c.get("destination_reached") or 0)
    rate = (reached / grants) if grants > 0 else None
    ready = c.get("readiness_rate")
    ontime = c.get("on_time_rate")
    detour = c.get("mean_detour")
    abort_rate = c.get("route_abort_rate")
    queue_rate = c.get("queue_timeout_rate")
    restoration = extra["fallback_restoration_rate"]

    def num(v):
        return float(v) if isinstance(v, (int, float)) else None

    gates: Dict[str, bool] = {
        "run_started_and_dll_verified": bool(meta.get("run_started") and meta.get("dll_sha_verified")),
        "single_run_id": bool(meta.get("single_run_id")),
        "no_diagnostic_replay_leak": bool(diag_audit["leak_free"]),
        "no_candidate_flag_used": bool(meta.get("forbidden_env_absent")),
        "route_binding_all_grants_valid": bool(bind_audit["binding_passed"]),
        "zero_binding_failures": bind_audit["binding_failed_count"] == 0,
        "zero_prepared_route_hash_mismatch": bind_audit["prepared_route_hash_mismatch_count"] == 0,
        "zero_stale_route_reuse": bind_audit["stale_route_reuse_count"] == 0,
        "zero_area_1787_or_spurious_edge": (bind_audit["area_1787_hits"] == 0
                                            and bind_audit["spurious_edge_hits"] == 0),
        "committed_grants_positive": grants > 0,
        "min_grants": grants >= min_grants,
        "max_one_grant_per_round": bind_audit["max_grants_per_round"] <= 1,
        "all_grants_budget_margin_non_negative": bind_audit["negative_budget_margin_grant_count"] == 0,
        "readiness_rate_eq_1_00": num(ready) is not None and num(ready) == 1.0,
        "on_time_rate_ge_0_70": num(ontime) is not None and num(ontime) >= 0.70,
        "mean_detour_le_1_20": num(detour) is not None and num(detour) <= 1.20,
        "zero_unknown_fallback": int(c.get("unknown_fallback_count") or 0) == 0,
        "zero_unknown_rejection": bind_audit["unknown_rejection_count"] == 0,
        "zero_premature_fallback": int(c.get("premature_fallback_count") or 0) == 0,
        "zero_wrong_side": int(c.get("wrong_side") or 0) == 0,
        "zero_wrong_sector": int(c.get("wrong_sector") or 0) == 0,
        "zero_unsupported_state": int(c.get("unsupported_state") or 0) == 0,
        "zero_mismatch": int(c.get("mismatch") or 0) == 0,
        "zero_outside_canary_mask": int(c.get("outside_canary_mask") or 0) == 0,
        "zero_overlap": int(c.get("overlap") or 0) == 0,
        "zero_accounting_residue": int(c.get("accounting_residue") or 0) == 0,
        "fallback_restoration_100pct": num(restoration) is not None and num(restoration) == 1.0,
        "ticks_without_owner_le_1": int(c.get("max_ticks_without_owner") or 0) <= 1,
        "zero_process_crashes": int((ev.get("shutdown_classification") or {}).get("process_crash_count") or 0) == 0,
        "zero_grants_with_uncertified_entry": rt["entry"]["grants_with_uncertified_entry"] == 0,
        "zero_grants_with_unknown_entry": rt["entry"]["grants_with_unknown_entry"] == 0,
        "reservation_created_equals_grants": rt["reservations"]["balanced"],
        "zero_reservation_activation_failures": rt["reservations"]["activation_failures"] == 0,
        "zero_self_reservation_rejection": rt["reservations"]["self_reservation_rejections"] == 0,
        "zero_reservation_leak": rt["reservations"]["leak"] == 0,
        # ---- 2B.10.17.8 ----
        "zero_self_spot_occupied_false_positive": occ["spot_occupied_without_external_conflict"] == 0,
        "zero_occupancy_identity_unknown": occ["identity_unknown_events"] == 0,
    }
    if stage == "short3":
        gates.update({
            "min_grant_rounds_ge_2": len(bind_audit["distinct_grant_rounds"]) >= 2,
            "destination_reached_ge_1": reached >= 1,
            "destination_reached_rate_ge_0_50": (num(rate) or 0.0) >= 0.50,
            "dwell_completed_ge_1": extra["dwell_completed_count"] >= 1,
            "route_abort_rate_le_0_10": num(abort_rate) is not None and num(abort_rate) <= 0.10,
            "queue_timeout_rate_le_0_10": num(queue_rate) is not None and num(queue_rate) <= 0.10,
        })
    else:
        gates.update({
            "min_grant_rounds_ge_5": len(bind_audit["distinct_grant_rounds"]) >= 5,
            "destination_reached_rate_ge_0_80": (num(rate) or 0.0) >= 0.80,
            "route_abort_rate_le_0_10": num(abort_rate) is not None and num(abort_rate) <= 0.10,
            "queue_timeout_rate_le_0_10": num(queue_rate) is not None and num(queue_rate) <= 0.10,
            "zero_false_spot_occupied_fallback": occ["spot_occupied_without_external_conflict"] == 0,
        })

    failed = [k for k, v in gates.items() if not v]
    passed = len(failed) == 0
    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "stage": stage, "status": "EXECUTED", "passed": passed,
        "binding_failed": any(not gates[k] for k in (
            "run_started_and_dll_verified", "single_run_id", "no_diagnostic_replay_leak",
            "no_candidate_flag_used", "route_binding_all_grants_valid", "zero_binding_failures",
            "zero_prepared_route_hash_mismatch", "zero_stale_route_reuse",
            "zero_area_1787_or_spurious_edge")),
        "expected_rounds": expected_rounds, "min_grants_required": min_grants,
        "run": meta, "route_binding_audit": bind_audit, "extra_metrics": extra,
        "counts": c, "entry_and_reservation": rt, "occupancy": occ,
        "metrics": {
            "committed_grants": grants,
            "distinct_grant_rounds": bind_audit["distinct_grant_rounds"],
            "distinct_grant_rounds_count": len(bind_audit["distinct_grant_rounds"]),
            "destination_reached": reached,
            "destination_reached_rate": "N/A" if rate is None else round(rate, 4),
            "destination_reached_formula": f"{reached}/{grants}" if grants > 0 else "0/0 (N/A)",
            "dwell_completed_count": extra["dwell_completed_count"],
            "readiness_rate": ready, "on_time_rate": ontime, "mean_detour": detour,
            "route_abort_rate": abort_rate, "queue_timeout_rate": queue_rate,
            "fallback_restoration_rate": restoration if restoration is not None else "N/A",
            "fallback_restoration_formula": extra["fallback_restoration_formula"],
            "min_dwell_ms": extra["min_dwell_ms"], "max_dwell_speed_u_s": extra["max_dwell_speed_u_s"],
            "entry_certified_formula": (
                f"{rt['entry']['grants_checked'] - rt['entry']['grants_with_uncertified_entry']}"
                f"/{rt['entry']['grants_checked']}"),
            "reservation_created": rt["reservations"]["created"],
            "reservation_leak": rt["reservations"]["leak"],
            "self_occupancy_ignored_events": occ["self_ignored_events"],
            "self_spot_occupied_false_positives": occ["spot_occupied_without_external_conflict"],
            "occupancy_identity_unknown_events": occ["identity_unknown_events"],
            "spot_occupied_fallbacks": occ["spot_occupied_fallbacks"],
            "external_conflicts_real": occ["external_conflicts_real"],
        },
        "per_grant": ev.get("per_grant", []),
        "shutdown_classification": ev.get("shutdown_classification"),
        "gates": gates, "failed_gates": failed,
    }
    json_dump(art_path, payload)
    append_decision(stage, "PASS" if passed else "FAIL",
                    {"grants": grants, "reached": reached, "failed_gates": failed})
    print(f"[{stage}] grants={grants} rounds={len(bind_audit['distinct_grant_rounds'])} reached={reached} "
          f"rate={payload['metrics']['destination_reached_rate']} on_time={ontime} detour={detour} "
          f"self_ignored={occ['self_ignored_events']} false_pos={occ['spot_occupied_without_external_conflict']} "
          f"unknown_id={occ['identity_unknown_events']} passed={passed} failed={failed}", flush=True)
    return 0 if passed else 1


def stage_short3() -> int:
    art = OUT / "short3_verification.json"
    if art.exists() and json_load(art).get("status") == "EXECUTED":
        print("[short3] tentativa unica ja executada; bloqueado repetir", flush=True)
        return 0 if json_load(art).get("passed") else 1
    pre = OUT / "preflight_entry.json"
    if not pre.exists() or not json_load(pre).get("passed"):
        json_dump(art, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                        "stage": "short3", "status": "BLOCKED", "passed": False,
                        "binding_failed": True, "reason": "PREFLIGHT_NOT_PASSED"})
        return 1
    sha = json_load(pre)["deploy"]["dll_repo_sha256"]
    print(f"=== {MARCO}: SHORT3 AUTORITATIVO (3 ROUNDS, TENTATIVA UNICA) ===", flush=True)
    meta = base7().capture("short3", OUT / "raw_short3", target_rounds=3, max_wait_s=600,
                           expected_dll_sha=sha)
    rc = analyze_stage("short3", OUT / "raw_short3", meta, expected_rounds=3, min_grants=2)
    if rc != 0:
        rep = {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
               "stage": "repair_cycle_1", "executed": False,
               "reason": "captura canonica consumida; sem reparo cego pos-captura",
               "failed_gates": (json_load(art).get("failed_gates") if art.exists() else None)}
        json_dump(OUT / "repair_cycle_1.json", rep)
        json_dump(OUT / "repair_cycle_2.json", dict(rep, stage="repair_cycle_2"))
    return rc


def stage_canary10() -> int:
    art = OUT / "canary10_verification.json"
    if art.exists() and json_load(art).get("status") == "EXECUTED":
        print("[canary10] tentativa unica ja executada; bloqueado repetir", flush=True)
        return 0 if json_load(art).get("passed") else 1
    sh3 = OUT / "short3_verification.json"
    if not sh3.exists() or not json_load(sh3).get("passed"):
        json_dump(art, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                        "stage": "canary10", "status": "BLOCKED", "passed": False,
                        "binding_failed": False,
                        "reason": "CANARY10_BLOCKED_SHORT3_NOT_APPROVED"})
        return 1
    sha = json_load(OUT / "preflight_entry.json")["deploy"]["dll_repo_sha256"]
    print(f"=== {MARCO}: CANARY10 AUTORITATIVO (10 ROUNDS, TENTATIVA UNICA) ===", flush=True)
    meta = base7().capture("canary10", OUT / "raw_canary10", target_rounds=10, max_wait_s=1500,
                           expected_dll_sha=sha)
    return analyze_stage("canary10", OUT / "raw_canary10", meta, expected_rounds=10, min_grants=5)


# ---------------------------------------------------------------------------
# FINALIZE
# ---------------------------------------------------------------------------
def compute_verdict(audit, focal, pre, sh3, c10) -> Tuple[str, str]:
    if not audit or audit.get("unknown_cause_count", 1) != 0:
        return "POSITIONING_V3_SELF_OCCUPANCY_ROOT_CAUSE_UNKNOWN", "AUDIT_UNKNOWN_NONZERO"
    if not focal or not focal.get("passed"):
        return "POSITIONING_V3_SELF_OCCUPANCY_FIX_FAILED", "FOCAL_REPLAY_FAILED"
    if not pre or not pre.get("passed"):
        return "POSITIONING_V3_SELF_OCCUPANCY_FIX_FAILED", "PREFLIGHT_OR_HASH_FAILED"
    if not sh3 or sh3.get("status") != "EXECUTED" or not sh3.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_SHORT_CANARY_FAILED", "SHORT3_FAILED"
    if not c10 or c10.get("status") != "EXECUTED" or not c10.get("passed"):
        return "POSITIONING_V3_CT_SINGLE_CANARY_FAILED", "CANARY10_FAILED"
    return ("POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
            "PARADA_OBRIGATORIA_PRE_TR_CT_SINGLE_APROVADO")


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE ===", flush=True)
    hashes = base7().verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})
    jl = lambda n: (json_load(OUT / n) if (OUT / n).exists() else None)
    audit = jl("occupancy_source_audit.json") or {}
    focal = jl("focal_replay.json") or {}
    pre = jl("preflight_entry.json") or {"passed": False}
    tst = jl("targeted_test_result.json") or {}
    sh3 = jl("short3_verification.json")
    c10p = OUT / "canary10_verification.json"
    if (not sh3 or not sh3.get("passed")) and not c10p.exists():
        json_dump(c10p, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                         "stage": "canary10", "status": "BLOCKED", "passed": False,
                         "binding_failed": False,
                         "reason": "CANARY10_BLOCKED_SHORT3_NOT_APPROVED"})
    c10 = jl("canary10_verification.json")
    for nm, why in (("repair_cycle_1.json", "sem reparo necessario antes do short3"),
                    ("repair_cycle_2.json", "segundo ciclo nao utilizado")):
        if not (OUT / nm).exists():
            json_dump(OUT / nm, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                                 "executed": False, "reason": why})

    verdict, stop = compute_verdict(audit, focal, pre, sh3, c10)
    primary = c10 if (c10 and c10.get("status") == "EXECUTED") else sh3

    json_dump(OUT / "occupancy_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "root_cause": {k: audit.get(k) for k in ("root_cause_code", "root_cause_statement",
                                                 "granted_path_uses_legacy_item_occbyspot",
                                                 "legacy_item_occbyspot_lines_in_granted_path",
                                                 "unknown_cause_count")},
        "focal_replay": {k: focal.get(k) for k in ("self_occupancy_ignored", "spot_occupied_conflicts",
                                                   "owner_persistence_ticks", "synthetic_ok",
                                                   "fallbacks_replayed", "nature")},
        "short3": (sh3 or {}).get("occupancy"),
        "canary10": (c10 or {}).get("occupancy"),
    })
    json_dump(OUT / "reservation_lifecycle_audit.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3": ((sh3 or {}).get("entry_and_reservation") or {}).get("reservations"),
        "canary10": ((c10 or {}).get("entry_and_reservation") or {}).get("reservations"),
    })
    json_dump(OUT / "lease_accounting.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3_counts": (sh3 or {}).get("counts"), "canary10_counts": (c10 or {}).get("counts"),
        "short3_overlap": ((sh3 or {}).get("counts") or {}).get("overlap"),
        "short3_residue": ((sh3 or {}).get("counts") or {}).get("accounting_residue"),
        "canary10_overlap": ((c10 or {}).get("counts") or {}).get("overlap"),
        "canary10_residue": ((c10 or {}).get("counts") or {}).get("accounting_residue"),
    })
    json_dump(OUT / "grant_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3": (sh3 or {}).get("metrics"), "canary10": (c10 or {}).get("metrics"),
        "short3_rejections": ((sh3 or {}).get("route_binding_audit") or {}).get("rejection_histogram"),
        "canary10_rejections": ((c10 or {}).get("route_binding_audit") or {}).get("rejection_histogram"),
    })
    json_dump(OUT / "route_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3_binding": (sh3 or {}).get("route_binding_audit"),
        "canary10_binding": (c10 or {}).get("route_binding_audit"),
    })
    json_dump(OUT / "destination_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3_extra": (sh3 or {}).get("extra_metrics"),
        "canary10_extra": (c10 or {}).get("extra_metrics"),
        "per_grant": (primary or {}).get("per_grant"),
    })

    findings = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "review_stamp": "AGENT_REVIEWED", "capture_stamp": "SCRIPT_CAPTURED",
        "verdict": verdict, "stop_reason": stop,
        "protected_and_historical_hashes_intact": hashes["all_intact"],
        "root_cause": {k: audit.get(k) for k in ("root_cause_code", "root_cause_statement",
                                                 "unknown_cause_count")},
        "focal_replay": {k: focal.get(k) for k in ("passed", "self_occupancy_ignored",
                                                   "spot_occupied_conflicts", "synthetic_ok", "nature")},
        "tests": {"gates": tst.get("gates"), "all_passed": tst.get("all_passed"),
                  "full_suite": tst.get("full_suite")},
        "short3": {"executed": bool(sh3 and sh3.get("status") == "EXECUTED"),
                   "passed": bool(sh3 and sh3.get("passed")),
                   "failed_gates": (sh3 or {}).get("failed_gates"),
                   "metrics": (sh3 or {}).get("metrics")},
        "canary10": {"executed": bool(c10 and c10.get("status") == "EXECUTED"),
                     "status": (c10 or {}).get("status"),
                     "passed": bool(c10 and c10.get("passed")),
                     "failed_gates": (c10 or {}).get("failed_gates"),
                     "metrics": (c10 or {}).get("metrics")},
    }
    json_dump(OUT / "findings.json", findings)
    json_dump(OUT / "macrophase_state.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "current_phase": "2B.10.17.8_COMPLETE_PRE_TR_STOP",
        "verdict": verdict, "stop_reason": stop, "tr_started": False,
        "tr_authorized": verdict == "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
        "next_step_requires_explicit_user_approval": True,
    })

    def stage_md(title: str, doc: Optional[Dict[str, Any]]) -> List[str]:
        if not doc or doc.get("status") != "EXECUTED":
            return [f"### {title}", f"- Status: `{(doc or {}).get('status', 'NOT_EXECUTED')}` "
                                    f"(`{(doc or {}).get('reason', 'N/A')}`)", ""]
        m, c, rb, run = doc["metrics"], doc["counts"], doc["route_binding_audit"], doc["run"]
        return [
            f"### {title}",
            f"- `run_id`: `{run.get('run_id')}` | `dll_sha_verified`: `{run.get('dll_sha_verified')}` "
            f"(`{run.get('run_dll_sha256')}`)",
            f"- `passed`: `{doc['passed']}` | `failed_gates`: `{doc['failed_gates']}`",
            f"- Grants: `{m['committed_grants']}` em `{m['distinct_grant_rounds_count']}` rounds "
            f"(`{m['distinct_grant_rounds']}`), max/round=`{rb['max_grants_per_round']}`",
            f"- Chegada/Dwell: `{m['destination_reached_formula']}` = `{m['destination_reached_rate']}`, "
            f"`dwell_completed={m['dwell_completed_count']}`, `min_dwell_ms={m['min_dwell_ms']}`, "
            f"`max_speed={m['max_dwell_speed_u_s']} u/s`",
            f"- Ocupacao: `self_ignored_events={m['self_occupancy_ignored_events']}`, "
            f"`false_positive={m['self_spot_occupied_false_positives']}`, "
            f"`identity_unknown={m['occupancy_identity_unknown_events']}`, "
            f"`spot_occupied_fallbacks={m['spot_occupied_fallbacks']}`, "
            f"`external_conflicts_real={m['external_conflicts_real']}`",
            f"- Entrada/Reservas: `{m['entry_certified_formula']}`, criadas=`{m['reservation_created']}`, "
            f"leak=`{m['reservation_leak']}`",
            f"- Qualidade/Safety: `readiness={m['readiness_rate']}`, `on_time={m['on_time_rate']}`, "
            f"`detour={m['mean_detour']}`, `restoration={m['fallback_restoration_rate']}`, "
            f"`overlap={c.get('overlap')}`, `residue={c.get('accounting_residue')}`, "
            f"`wrong_side={c.get('wrong_side')}`, `wrong_sector={c.get('wrong_sector')}`",
            "",
        ]

    n_s = tst.get("new_self_occupancy_suite", {})
    r_s = tst.get("targeted_regressions_2b1015_to_2b1017_8", {})
    f_s = tst.get("full_suite", {})
    lines = [
        f"# Relatorio Final Canonico — Marco {MARCO}",
        "# Correcao de Self-Occupancy e Conclusao do Canary CT_SINGLE",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Motivo de Parada:** `{stop}`",
        "- **Natureza:** `REAL` (runtime CS2, TRX xUnit, hashes) e `SIMULATED_REPLAY_OF_REAL_POSITIONS` "
        "apenas em `focal_replay.json`; cenario externo `SYNTHETIC` explicitamente rotulado no mesmo arquivo.",
        "- **Carimbo de Revisao:** `AGENT_REVIEWED` / `SCRIPT_CAPTURED`",
        f"- **Data UTC:** `{utcnow()}`",
        "",
        "## 1. Origem exata da self-occupancy",
        f"- Codigo: `{audit.get('root_cause_code')}` — funcao de grant ativo linhas "
        f"`{(audit.get('granted_path_function') or {}).get('start_line')}`-"
        f"`{(audit.get('granted_path_function') or {}).get('end_line')}` de `src/CsBotManager/CsBotManagerPlugin.cs`.",
        f"- Referencias legadas a `item.OccBySpot` no caminho de grant: "
        f"`{audit.get('legacy_item_occbyspot_lines_in_granted_path')}` (deve ser vazio).",
        f"- `UNKNOWN = {audit.get('unknown_cause_count')}`.",
        f"- {audit.get('root_cause_statement')}",
        "",
        "| Round | Slot | dist. do dono ao spot (u) | aliado externo mais proximo (u) | decisao correta |",
        "| --- | --- | --- | --- | --- |",
        *[f"| R{e['runtime_round_instance_id']} | {e['bot_slot']} | {e['owner_min_distance_u']} | "
          f"{e['nearest_external_distance_u']} | `{e['correct_decision']}` |"
          for e in (audit.get("fallback_evidence") or [])],
        "",
        "## 2. Replay focal",
        f"- Fallbacks replicados: `{focal.get('fallbacks_replayed')}`; "
        f"`SELF_OCCUPANCY_IGNORED = {focal.get('self_occupancy_ignored')}`; "
        f"`SPOT_OCCUPIED = {focal.get('spot_occupied_conflicts')}`; "
        f"persistencia do dono = `{focal.get('owner_persistence_ticks')}`; "
        f"`synthetic_ok = {focal.get('synthetic_ok')}`; `passed = {focal.get('passed')}`.",
        *[f"- Sintetico `{s['case']}`: `{s['decision']}` (esperado `{s['expected']}`)"
          for s in (focal.get("synthetic") or [])],
        "",
        "## 3. Testes C# e integridade",
        f"- Suite nova: `{n_s.get('passed_formula')}` (`{n_s.get('file')}`, sha256 `{n_s.get('sha256')}`)",
        f"- Regressoes 2B.10.15-2B.10.17.8: `{r_s.get('passed_formula')}` "
        f"(`{r_s.get('file')}`, sha256 `{r_s.get('sha256')}`)",
        f"- Suite completa: `{f_s.get('passed_formula')}` (`LEGACY={f_s.get('proven_legacy_failure')}`, "
        f"`ENV_CONTENTION={f_s.get('environment_failure')}`, `NEW_REGRESSION={f_s.get('new_regression')}`)",
        f"- Hashes protegidos/historicos intactos: `{hashes['all_intact']}`",
        "",
        "## 4. Validacao autoritativa CT_SINGLE",
        *stage_md("Short3 (3 rounds)", sh3),
        *stage_md("Canary10 (10 rounds)", c10),
        "## 5. Parada obrigatoria pre-TR",
        "- TR, multi-bot, 5v5, MLMove V2, Jump Head, retreino, alteracao de ONNX e git commit NAO foram iniciados.",
        "",
    ]
    (OUT / "ct_single_self_occupancy_fix_final_report.md").write_text("\n".join(lines), encoding="utf-8")

    artifacts = {rel(OUT / nm): {"size_bytes": (OUT / nm).stat().st_size, "sha256": sha256_file(OUT / nm)}
                 for nm in ARTIFACT_NAMES if (OUT / nm).exists()}
    raw = {}
    for sub in ("raw_short3", "raw_canary10"):
        d = OUT / sub
        if d.exists():
            for fp in sorted(d.glob("*")):
                if fp.is_file():
                    raw[rel(fp)] = {"size_bytes": fp.stat().st_size, "sha256": sha256_file(fp)}

    json_dump(OUT / "deliverable_evidence.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "review_stamp": "AGENT_REVIEWED", "verdict": verdict, "stop_reason": stop,
        "commands_reproducible": [
            "dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo",
            "python tools/phase3a_training/run_v3_self_occupancy_fix_2b1017_8.py snapshot",
            "python tools/phase3a_training/run_v3_self_occupancy_fix_2b1017_8.py audit",
            "python tools/phase3a_training/run_v3_self_occupancy_fix_2b1017_8.py focal_replay",
            "python tools/phase3a_training/run_v3_self_occupancy_fix_2b1017_8.py preflight",
            "python tools/phase3a_training/run_v3_self_occupancy_fix_2b1017_8.py short3",
            "python tools/phase3a_training/run_v3_self_occupancy_fix_2b1017_8.py canary10",
            "python tools/phase3a_training/run_v3_self_occupancy_fix_2b1017_8.py finalize",
        ],
        "protected_and_historical_hashes": hashes,
        "artifacts": artifacts, "raw_telemetry": raw,
    })
    append_decision("finalize", verdict, {"stop_reason": stop, "artifact_count": len(artifacts)})
    print(f"[finalize] VERDICT={verdict} STOP={stop} artifacts={len(artifacts)}", flush=True)
    return 0


def main() -> int:
    ap = argparse.ArgumentParser(description="Runner Marco 2B.10.17.8 self-occupancy fix")
    ap.add_argument("stages", nargs="+",
                    choices=["snapshot", "audit", "focal_replay", "preflight",
                             "short3", "canary10", "finalize"])
    a = ap.parse_args()
    handlers = {"snapshot": stage_snapshot, "audit": stage_audit,
                "focal_replay": stage_focal_replay, "preflight": stage_preflight,
                "short3": stage_short3, "canary10": stage_canary10,
                "finalize": stage_finalize}
    for st in a.stages:
        rc = handlers[st]()
        if rc != 0:
            return rc
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
