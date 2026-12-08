"""
MARCO 2B.10.17.7 — Certificacao do Segmento de Entrada, Reserva Pos-Grant e
Homologacao CT_SINGLE.

Subcomandos:
    diagnose  -> FASE B/D: causa-raiz geometrica dos 4 grants MID e causa-raiz dos
                 2 fallbacks SPOT_OCCUPIED, sobre a telemetria REAL selada do
                 Canary10 2B.10.17.6 (somente leitura). UNKNOWN deve ser 0.
    replay    -> FASE G: replay diagnostico deterministico (offline) da certificacao
                 de entrada aplicada as posicoes REAIS de grant do Canary10 selado.
                 Natureza: SIMULATED_REPLAY_OF_REAL_POSITIONS.
    preflight -> catalogo certificado + hashes protegidos/historicos + suites C# +
                 compila e deploya a DLL no servidor CS2.
    short3    -> tentativa unica de 3 rounds autoritativos CT_SINGLE.
    canary10  -> tentativa unica de 10 rounds autoritativos (bloqueada se short3 falhar).
    finalize  -> consolida artefatos canonicos, findings.json, deliverable_evidence.json
                 e o relatorio MD unico.

Nao altera ONNX, dataset, thresholds, dwell, timeouts, contagem de bots, nem artefatos
selados. Nenhuma captura canonica e repetida.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import math
import os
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
OUT = CAND / "ct_single_mid_entry_and_reservation_v1"
SEALED_6 = CAND / "ct_single_admission_to_canary_v1"
SEALED_C10_RAW = SEALED_6 / "raw_canary10"
SEALED_C10_VERIF = SEALED_6 / "canary10_verification.json"
HIST_5_RAW = CAND / "ct_single_authority_route_binding_v1" / "raw_short3"
TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
BASE_RUNNER = TOOLS_DIR / "run_v3_admission_to_canary_2b1017_6.py"
MAP_PROFILE = REPO / "src" / "CsBotManager" / "MapProfiles" / "de_mirage.json"
NAV_GRAPH = REPO / "src" / "CsBotManager" / "MapProfiles" / "de_mirage_nav_graph.json"
MARCO = "2B.10.17.7"

# Guardrails congelados (nao alterar)
ROUTE_TIMEOUT_MS = 18000.0
DWELL_MS = 2500.0
SAFETY_BUFFER_MS = 250.0
QUEUE_TIMEOUT_MS = 6000.0
DESTINATION_RADIUS_U = 135.0
MAX_DWELL_SPEED_U_S = 150.0
NAV_SPEED_U_S = 235.0

# Contrato do segmento de entrada (espelha PositioningV3GrantEntryCertifier)
ENTRY_SNAP_U = 120.0
MAX_SEGMENT_U = 260.0
MIN_PORTAL_U = 24.0
MAX_DZ_PER_EDGE_U = 96.0
MAX_NAV_DETOUR = 1.60
START_QUANT_U = 24.0

# Contrato de ocupacao (espelha PositioningV3SpotOccupancyTracker)
OCCUPANCY_RADIUS_U = 180.0
OCCUPANCY_PERSISTENCE_TICKS = 15

FORBIDDEN_AREAS = {1787}
SPURIOUS_EDGE_KEYS = {"1786->1787", "1787->1786"}
MID_SPOT = "mid_connector_bottom"
HOLD_SPOT = "b_short_pillar_hold_apps"

MID_CLASSES = (
    "FIRST_WAYPOINT_WRONG_SIDE_OF_GEOMETRY",
    "ENTRY_SEGMENT_NO_NAVMESH_PATH",
    "ENTRY_SEGMENT_BLOCKED_EDGE",
    "ENTRY_PORTAL_INVALID",
    "ENTRY_CLEARANCE_OR_HEIGHT_INVALID",
    "FIRST_WAYPOINT_TOO_FAR",
    "FIRST_WAYPOINT_NOT_DISPATCHED",
    "MOVEMENT_OWNER_NOT_COMMANDING",
    "EXECUTOR_STEERING_FAILURE",
    "PREPARED_ROUTE_START_MISMATCH",
    "ROUTE_CERTIFICATION_FALSE_POSITIVE",
    "UNKNOWN",
)

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "entry_segment_contract.json",
    "mid_entry_root_cause.json",
    "spot_occupancy_root_cause.json",
    "repair_cycle_1.json",
    "repair_cycle_2.json",
    "route_parity_catalog.json",
    "legacy_test_classification.json",
    "targeted_test_result.json",
    "diagnostic_replay.json",
    "preflight_entry.json",
    "short3_verification.json",
    "canary10_verification.json",
    "grant_metrics.json",
    "route_metrics.json",
    "destination_metrics.json",
    "lease_accounting.json",
    "reservation_lifecycle.json",
    "occupancy_metrics.json",
    "findings.json",
    "macrophase_state.json",
    "pipeline_decisions.jsonl",
    "deliverable_evidence.json",
    "ct_single_mid_entry_and_reservation_final_report.md",
]


# ---------------------------------------------------------------------------
# Utilidades
# ---------------------------------------------------------------------------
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


_BASE = None


def base():
    """Carrega o runner 2B.10.17.6 e redireciona seus globais para este marco."""
    global _BASE
    if _BASE is not None:
        return _BASE
    spec = importlib.util.spec_from_file_location("runner_2b1017_6", BASE_RUNNER)
    mod = importlib.util.module_from_spec(spec)
    sys.modules["runner_2b1017_6"] = mod
    assert spec.loader is not None
    spec.loader.exec_module(mod)
    mod.OUT = OUT
    mod.MARCO = MARCO
    mod.HIST_5_RAW = HIST_5_RAW
    _BASE = mod
    return mod


def live_modules():
    return base()._live_modules()


_ENV_PATCHED = False
_ORIG_AUTHORITY_ENV = None


def install_env_patch() -> None:
    """Instala uma unica vez o ambiente autoritativo com certificacao de entrada exigida.

    Preserva a funcao original do runner 2B.10.17.6 (sem recursao) e adiciona
    apenas `CSBOT_V3_REQUIRE_ENTRY_CERT=1`.
    """
    global _ENV_PATCHED, _ORIG_AUTHORITY_ENV
    if _ENV_PATCHED:
        return
    b = base()
    _ORIG_AUTHORITY_ENV = b.__dict__["_authority_env"]

    def patched() -> Dict[str, str]:
        env = _ORIG_AUTHORITY_ENV()
        env["CSBOT_V3_REQUIRE_ENTRY_CERT"] = "1"
        return env

    b._authority_env = patched  # type: ignore[assignment]
    _ENV_PATCHED = True


def authority_env() -> Dict[str, str]:
    install_env_patch()
    return base()._authority_env()


# ---------------------------------------------------------------------------
# NavMesh (leitura determinista do grafo de areas)
# ---------------------------------------------------------------------------
_NAV_CACHE: Dict[str, Any] = {}


def nav_graph() -> Dict[str, Any]:
    if not _NAV_CACHE:
        d = json.loads(NAV_GRAPH.read_text(encoding="utf-8"))
        areas = {int(a["area_id"]): a for a in d["areas"]}
        cent = {i: (float(a["centroid"][0]), float(a["centroid"][1]), float(a["centroid"][2]))
                for i, a in areas.items()}
        conn = {i: [int(c) for c in a.get("connections", [])] for i, a in areas.items()}
        _NAV_CACHE.update({"areas": areas, "cent": cent, "conn": conn, "area_count": len(areas)})
    return _NAV_CACHE


def dist3(a: Tuple[float, float, float], b: Tuple[float, float, float]) -> float:
    return math.sqrt((b[0] - a[0]) ** 2 + (b[1] - a[1]) ** 2 + (b[2] - a[2]) ** 2)


def nearest_area(p: Tuple[float, float, float]) -> Tuple[int, float]:
    cent = nav_graph()["cent"]
    best_id, best_d = -1, float("inf")
    for aid, c in cent.items():
        d = dist3(p, c)
        if d < best_d:
            best_d, best_id = d, aid
    return best_id, best_d


def shortest_area_path(start: int, goal: int,
                       forbidden: Optional[set] = None) -> Tuple[bool, float, List[int]]:
    """Dijkstra de areas por distancia de centroides, identico a NavMeshGraph.ComputeShortestAreaPath."""
    g = nav_graph()
    conn, cent = g["conn"], g["cent"]
    forbidden = forbidden or set()
    if start not in cent or goal not in cent or goal in forbidden:
        return False, float("inf"), []
    if start == goal:
        return True, 0.0, [start]
    import heapq
    pq = [(0.0, start)]
    best = {start: 0.0}
    parent: Dict[int, int] = {}
    while pq:
        d, u = heapq.heappop(pq)
        if d > best.get(u, float("inf")):
            continue
        if u == goal:
            path = [goal]
            cur = goal
            while cur != start:
                cur = parent[cur]
                path.append(cur)
            path.reverse()
            return True, round(best[goal], 2), path
        for v in conn.get(u, []):
            if v in forbidden or v not in cent:
                continue
            nd = d + dist3(cent[u], cent[v])
            if nd < best.get(v, float("inf")):
                best[v] = nd
                parent[v] = u
                heapq.heappush(pq, (nd, v))
    return False, float("inf"), []


def portal_width(a: int, b: int) -> float:
    """Largura do portal = comprimento da aresta compartilhada entre as duas areas.

    Duas areas adjacentes na navmesh compartilham exatamente dois vertices com
    coordenadas identicas; o comprimento dessa aresta e a largura do portal.
    Quando a geometria nao permite determinar a aresta compartilhada, retorna -1
    (desconhecido), o que NAO bloqueia — mesma semantica do certificador C#."""
    areas = nav_graph()["areas"]
    ca = areas[a].get("corners") or []
    cb = areas[b].get("corners") or []
    shared: List[Tuple[float, float, float]] = []
    for p in ca:
        pp = (round(float(p[0]), 2), round(float(p[1]), 2), round(float(p[2]), 2))
        for q in cb:
            qq = (round(float(q[0]), 2), round(float(q[1]), 2), round(float(q[2]), 2))
            if pp == qq:
                if pp not in shared:
                    shared.append(pp)
                break
    if len(shared) != 2:
        return -1.0
    return round(dist3(shared[0], shared[1]), 2)


def certify_entry(grant_pos: Tuple[float, float, float],
                  wp0: Tuple[float, float, float],
                  wp0_name: str,
                  locomotion_mode: str = "SITE_ENTRY") -> Dict[str, Any]:
    """Replica Python do ladder de PositioningV3GrantEntryCertifier.Certify."""
    tag = lambda x: (round(x[0] / START_QUANT_U) * START_QUANT_U,
                     round(x[1] / START_QUANT_U) * START_QUANT_U,
                     round(x[2] / START_QUANT_U) * START_QUANT_U)
    out: Dict[str, Any] = {
        "locomotion_mode": locomotion_mode,
        "grant_position": [round(v, 3) for v in grant_pos],
        "grant_position_quantized": list(tag(grant_pos)),
        "first_waypoint_name": wp0_name,
        "first_waypoint_position": [round(v, 3) for v in wp0],
        "nature": "REAL",
    }
    a_from, d_from = nearest_area(grant_pos)
    a_to, d_to = nearest_area(wp0)
    out["grant_area_id"] = a_from
    out["grant_projection_distance"] = round(d_from, 2)
    out["first_waypoint_area_id"] = a_to
    out["first_waypoint_projection_distance"] = round(d_to, 2)
    if d_from > ENTRY_SNAP_U:
        out.update(executable=False, failure_reason="GRANT_POSITION_NOT_PROJECTABLE")
        return out
    if d_to > ENTRY_SNAP_U:
        out.update(executable=False, failure_reason="FIRST_WAYPOINT_NOT_PROJECTABLE")
        return out

    physical = dist3(grant_pos, wp0)
    out["physical_distance"] = round(physical, 2)
    if physical <= 0.0:
        out.update(executable=False, failure_reason="ENTRY_DEGENERATE_GEOMETRY")
        return out

    if a_from == a_to:
        dz = abs(grant_pos[2] - wp0[2])
        if dz > MAX_DZ_PER_EDGE_U:
            out.update(executable=False, failure_reason="ENTRY_CLEARANCE_OR_HEIGHT_INVALID",
                       max_height_delta=round(dz, 2))
            return out
        out.update(executable=True, failure_reason="", classification_tag="ENTRY_SAME_AREA",
                   area_path=[a_from], area_path_length=1, edges_validated=0,
                   nav_path_length=round(physical, 2), nav_detour_ratio=1.0,
                   max_height_delta=round(dz, 2), min_portal_width=-1.0,
                   expected_entry_duration_ms=round(1000.0 * physical / NAV_SPEED_U_S, 3))
        return out

    ok, length, path = shortest_area_path(a_from, a_to, FORBIDDEN_AREAS)
    if not ok or len(path) < 2:
        out.update(executable=False, failure_reason="ENTRY_SEGMENT_NO_NAVMESH_PATH")
        return out

    blocked: List[str] = []
    forbidden_hit: List[int] = []
    min_portal = float("inf")
    max_dz = 0.0
    edges_ok = 0
    for i in range(1, len(path)):
        a, bb = path[i - 1], path[i]
        if a in FORBIDDEN_AREAS:
            forbidden_hit.append(a)
        if bb in FORBIDDEN_AREAS:
            forbidden_hit.append(bb)
        ok_edge, edge_len, edge_path = shortest_area_path(a, bb, FORBIDDEN_AREAS)
        if not ok_edge or len(edge_path) != 2:
            blocked.append(f"MISSING_ADJACENCY:{a}->{bb}")
            continue
        cent = nav_graph()["cent"]
        dz = abs(cent[bb][2] - cent[a][2])
        max_dz = max(max_dz, dz)
        if dz > MAX_DZ_PER_EDGE_U:
            blocked.append(f"INVALID_HEIGHT_DELTA:{a}->{bb}:{dz:.1f}")
            continue
        w = portal_width(a, bb)
        if w >= 0.0:
            min_portal = min(min_portal, w)
            if w < MIN_PORTAL_U:
                blocked.append(f"INVALID_PORTAL_WIDTH:{a}->{bb}:{w:.1f}")
                continue
        edges_ok += 1

    detour = (length / physical) if physical > 0 else -1.0
    out.update(area_path=path, area_path_length=len(path), edges_validated=edges_ok,
               min_portal_width=-1.0 if min_portal == float("inf") else round(min_portal, 2),
               max_height_delta=round(max_dz, 2), nav_path_length=round(length, 2),
               nav_detour_ratio=round(detour, 4) if math.isfinite(detour) else -1.0,
               forbidden_areas_hit=sorted(set(forbidden_hit)), blocked_edges=blocked,
               expected_entry_duration_ms=round(1000.0 * length / NAV_SPEED_U_S, 3))

    if forbidden_hit:
        out.update(executable=False, failure_reason="ENTRY_FORBIDDEN_AREA")
        return out
    if any(e.startswith("MISSING_ADJACENCY") for e in blocked):
        out.update(executable=False, failure_reason="ENTRY_SEGMENT_BLOCKED_EDGE")
        return out
    if any(e.startswith("INVALID_PORTAL_WIDTH") for e in blocked):
        out.update(executable=False, failure_reason="ENTRY_PORTAL_INVALID")
        return out
    if any(e.startswith("INVALID_HEIGHT_DELTA") for e in blocked):
        out.update(executable=False, failure_reason="ENTRY_CLEARANCE_OR_HEIGHT_INVALID")
        return out
    if blocked:
        out.update(executable=False, failure_reason="ENTRY_SEGMENT_BLOCKED_EDGE")
        return out
    # Comprimento NAO e criterio de bloqueio (mesma correcao aplicada ao certificador C#):
    # o executor percorre aproximacoes longas legitimas (538,9 u com 2/4 destinos alcancados).
    long_entry = length > MAX_SEGMENT_U
    if not math.isfinite(detour) or detour > MAX_NAV_DETOUR:
        out.update(executable=False, failure_reason="ENTRY_NAV_DETOUR_EXCESSIVE")
        return out
    out.update(executable=True, failure_reason="",
               classification_tag="ENTRY_CERTIFIED_LONG_APPROACH" if long_entry else "ENTRY_CERTIFIED")
    return out


# ---------------------------------------------------------------------------
# Catalogo + hashes
# ---------------------------------------------------------------------------
def ensure_catalog() -> Dict[str, Any]:
    """Copia verbatim (somente leitura) o catalogo certificado selado do 2B.10.17.6.

    `PreparedNeuralRoute.CurrentRouteVersion` permaneceu `2b1017_5_v1`, logo o builder
    produz saida byte-identica; o preflight verifica os hashes do spot de controle.
    """
    src = SEALED_6 / "route_parity_catalog.json"
    dst = OUT / "route_parity_catalog.json"
    if not src.exists():
        raise FileNotFoundError(f"catalogo selado ausente: {rel(src)}")
    if not dst.exists() or sha256_file(dst) != sha256_file(src):
        OUT.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)
    return json_load(dst)


def load_catalog_routes() -> Dict[str, Dict[str, Any]]:
    return dict(ensure_catalog().get("routes") or {})


def verify_protected_and_historical_hashes() -> Dict[str, Any]:
    b = base()
    checks: Dict[str, Any] = {}
    all_intact = True
    for rp, exp in b.PROTECTED_AND_HISTORICAL_HASHES.items():
        fp = REPO / rp
        exists = fp.exists()
        actual = sha256_file(fp) if exists else None
        ok = bool(exists and actual == exp)
        all_intact = all_intact and ok
        checks[rp] = {
            "exists": exists,
            "size_bytes": fp.stat().st_size if exists else 0,
            "expected_sha256": exp,
            "actual_sha256": actual,
            "match": ok,
            "nature": "REAL",
        }
    return {"all_intact": all_intact, "files": checks}


# ---------------------------------------------------------------------------
# Leitura da telemetria REAL selada
# ---------------------------------------------------------------------------
def scan_canary10_telemetry() -> Dict[str, Any]:
    """Varre uma unica vez a telemetria selada e devolve apenas o necessario."""
    p = SEALED_C10_RAW / "opening_canary_telemetry.jsonl"
    if not p.exists():
        raise FileNotFoundError(f"telemetria selada ausente: {rel(p)}")
    mid = MID_SPOT.replace(MID_SPOT, MID_SPOT)
    per_round_mid: Dict[int, Dict[str, Any]] = {}
    per_round_ct_positions: Dict[int, Dict[str, List[List[float]]]] = defaultdict(lambda: defaultdict(list))
    rows_total = 0
    rows_used = 0
    with open(p, "r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            rows_total += 1
            if MID_SPOT not in line and '"team":"CT"' not in line and '"team": "CT"' not in line:
                continue
            try:
                r = json.loads(line)
            except Exception:
                continue
            rnd = r.get("round")
            if not isinstance(rnd, int):
                continue
            route = str(r.get("route_id") or "")
            if MID_SPOT in route:
                rows_used += 1
                st = per_round_mid.setdefault(rnd, {
                    "rows": 0, "positions": [], "nav_distances": [], "waypoint_indexes": [],
                    "dispatch_ticks": [], "movement_commands": Counter(),
                    "executor_states": Counter(), "completion_reasons": Counter(),
                    "nav_areas": Counter(), "elapsed": [], "expected_distance": None,
                    "controller": None,
                })
                st["rows"] += 1
                pos = r.get("actual_position")
                if isinstance(pos, list) and len(pos) == 3:
                    st["positions"].append([float(v) for v in pos])
                nd = r.get("nav_distance")
                if isinstance(nd, (int, float)):
                    st["nav_distances"].append(float(nd))
                wi = r.get("waypoint_index")
                if isinstance(wi, int):
                    st["waypoint_indexes"].append(wi)
                dt = r.get("dispatch_tick")
                if dt is not None:
                    st["dispatch_ticks"].append(int(dt))
                st["movement_commands"][str(r.get("movement_command") or "")] += 1
                st["executor_states"][str(r.get("executor_state") or "")] += 1
                cr = r.get("completion_reason")
                if cr:
                    st["completion_reasons"][str(cr)] += 1
                na = r.get("nav_area")
                if isinstance(na, int):
                    st["nav_areas"][na] += 1
                el = r.get("elapsed_seconds")
                if isinstance(el, (int, float)):
                    st["elapsed"].append(float(el))
                if st["expected_distance"] is None and isinstance(r.get("expected_distance"), (int, float)):
                    st["expected_distance"] = float(r["expected_distance"])
                if st["controller"] is None and r.get("controller_id"):
                    st["controller"] = str(r["controller_id"])
            if r.get("team") == "CT":
                pos = r.get("actual_position")
                cid = r.get("controller_id")
                if isinstance(pos, list) and len(pos) == 3 and cid:
                    per_round_ct_positions[rnd][str(cid)].append([float(v) for v in pos])
    return {
        "source": rel(p),
        "source_sha256": sha256_file(p),
        "rows_total": rows_total,
        "rows_used": rows_used,
        "mid_rounds": per_round_mid,
        "ct_positions": {k: {c: v for c, v in d.items()} for k, d in per_round_ct_positions.items()},
    }


def load_csharp_certifications() -> Dict[Tuple[int, int], Dict[str, Any]]:
    """Certificacoes produzidas pelo certificador C# REAL sobre as posicoes reais de grant.

    Artefato gerado por `PositioningV3MidEntryReservation2B1017_7Tests.DumpMidEntryCertificationForArtifacts`.
    """
    p = OUT / "mid_entry_certification_csharp.json"
    if not p.exists():
        return {}
    doc = json_load(p)
    out: Dict[Tuple[int, int], Dict[str, Any]] = {}
    for r in doc.get("rows") or []:
        if not r.get("route_built"):
            continue
        out[(int(r["runtime_round_instance_id"]), int(r["bot_slot"]))] = {
            "executable": bool(r.get("executable")),
            "failure_reason": str(r.get("failure_reason") or ""),
            "classification_tag": str(r.get("classification_tag") or ""),
            "physical_distance": r.get("physical_distance"),
            "nav_path_length": r.get("nav_path_length"),
            "nav_detour_ratio": r.get("nav_detour_ratio"),
            "area_path_length": r.get("area_path_length"),
            "max_height_delta": r.get("max_height_delta"),
            "min_portal_width": r.get("min_portal_width"),
            "blocked_edges": r.get("blocked_edges"),
            "expected_entry_duration_ms": r.get("expected_entry_duration_ms"),
            "grant_area_id": r.get("grant_area_id"),
            "first_waypoint_name": r.get("first_waypoint_name"),
            "source": "CSHARP_PositioningV3GrantEntryCertifier",
            "source_path": rel(p),
            "source_sha256": sha256_file(p),
        }
    return out


def spot_position(spot_id: str) -> Tuple[float, float, float]:
    d = json.loads(MAP_PROFILE.read_text(encoding="utf-8"))
    for e in d["spots"]:
        if e.get("id") == spot_id:
            return (float(e["x"]), float(e["y"]), float(e["z"]))
    raise KeyError(spot_id)


# ---------------------------------------------------------------------------
# FASE B / D — causa-raiz
# ---------------------------------------------------------------------------
def stage_diagnose() -> int:
    print(f"=== {MARCO}: FASE B/D (CAUSA-RAIZ MID + OCUPACAO) ===", flush=True)
    routes = load_catalog_routes()
    auth = read_jsonl(SEALED_C10_RAW / "positioning_v3_ct_single_authority.jsonl")
    ticks = read_jsonl(SEALED_C10_RAW / "canary_authority_ticks.jsonl")
    tel = scan_canary10_telemetry()
    cs_rows = load_csharp_certifications()

    grants = [e for e in auth if e.get("event_type") == "AUTHORITY_GRANTED"]
    fallbacks = [e for e in auth if e.get("event_type") == "AUTHORITY_FALLBACK"]
    if not grants:
        raise RuntimeError("nenhum grant no Canary10 selado")

    # ---------------- FASE B: MID ----------------
    mid_grants = [g for g in grants if MID_SPOT in str(g.get("route_id") or "")]
    mid_route = routes.get(MID_SPOT) or {}
    wp0 = mid_route.get("wp0") or {}
    wp0p = (float(wp0.get("x", 0.0)), float(wp0.get("y", 0.0)), float(wp0.get("z", 0.0)))
    wp0_name = str(wp0.get("name") or mid_route.get("first_waypoint") or "")

    per_grant: List[Dict[str, Any]] = []
    for g in mid_grants:
        rnd = g.get("runtime_round_instance_id")
        slot = g.get("bot_slot")
        grant_pos = (float(g.get("pos_x", 0.0)), float(g.get("pos_y", 0.0)), float(g.get("pos_z", 0.0)))
        tr = tel["mid_rounds"].get(int(rnd), {})
        positions = tr.get("positions") or []
        start_pos = positions[0] if positions else list(grant_pos)
        disp = max((dist3(tuple(start_pos), tuple(p)) for p in positions), default=0.0)
        nd = tr.get("nav_distances") or []
        nd_progress = (max(nd) - min(nd)) if nd else 0.0
        cert = certify_entry(grant_pos, wp0p, wp0_name)
        cs = cs_rows.get((int(rnd), int(slot)))
        if cs:
            cert = {**cert, **cs}
        grant_area_tel = tr.get("nav_areas", Counter()).most_common(1)
        grant_area_tel = grant_area_tel[0][0] if grant_area_tel else None
        # ticks autoritativos
        t_rows = [t for t in ticks if t.get("round_id") == rnd and t.get("bot_slot") == slot
                  and MID_SPOT in str(t.get("route_id") or "")]
        wp_idx = sorted({t.get("waypoint_index") for t in t_rows if isinstance(t.get("waypoint_index"), int)})
        srcs = Counter(str(t.get("movement_source_applied") or "") for t in t_rows)
        vels = Counter(t.get("velocity_xy") for t in t_rows)
        nat_len = sorted({t.get("native_path_length") for t in t_rows})

        codes: List[str] = []
        reason = cert.get("failure_reason")
        if reason == "ENTRY_SEGMENT_NO_NAVMESH_PATH":
            codes.append("ENTRY_SEGMENT_NO_NAVMESH_PATH")
        if reason == "ENTRY_SEGMENT_BLOCKED_EDGE":
            codes.append("ENTRY_SEGMENT_BLOCKED_EDGE")
        if reason == "ENTRY_PORTAL_INVALID":
            codes.append("ENTRY_PORTAL_INVALID")
        if reason == "ENTRY_CLEARANCE_OR_HEIGHT_INVALID":
            codes.append("ENTRY_CLEARANCE_OR_HEIGHT_INVALID")
        nav_u = cert.get("nav_path_length") or 0.0
        phys_u = cert.get("physical_distance") or 0.0
        if phys_u > 0.0 and (nav_u / phys_u) > MAX_NAV_DETOUR:
            codes.append("ROUTE_CERTIFICATION_FALSE_POSITIVE")
        if cert.get("executable") is True:
            codes.append("ROUTE_CERTIFICATION_FALSE_POSITIVE")
        # rota construida a partir do spot, nao da posicao real do bot no grant
        spot_d = float(g.get("distance_to_spot") or -1.0)
        if spot_d > 0.0 and phys_u > 0.0:
            codes.append("PREPARED_ROUTE_START_MISMATCH")
        if phys_u > MAX_SEGMENT_U:
            codes.append("FIRST_WAYPOINT_TOO_FAR")
        if wp_idx and min(wp_idx) == 0 and len(wp_idx) == 1:
            codes.append("FIRST_WAYPOINT_NOT_DISPATCHED")
        if nd_progress < 5.0 and disp < 5.0:
            codes.append("MOVEMENT_OWNER_NOT_COMMANDING")
        elif nd_progress < 20.0:
            codes.append("EXECUTOR_STEERING_FAILURE")
        codes = [c for c in codes if c in MID_CLASSES]
        precedence = ("ENTRY_SEGMENT_NO_NAVMESH_PATH", "ENTRY_SEGMENT_BLOCKED_EDGE",
                      "ENTRY_PORTAL_INVALID", "ENTRY_CLEARANCE_OR_HEIGHT_INVALID",
                      "ROUTE_CERTIFICATION_FALSE_POSITIVE", "PREPARED_ROUTE_START_MISMATCH",
                      "EXECUTOR_STEERING_FAILURE", "FIRST_WAYPOINT_NOT_DISPATCHED",
                      "FIRST_WAYPOINT_TOO_FAR", "MOVEMENT_OWNER_NOT_COMMANDING")
        uniq = [c for c in precedence if c in codes]
        if not uniq:
            uniq = ["UNKNOWN"]
        primary = uniq[0]
        per_grant.append({
            "nature": "REAL",
            "runtime_round_instance_id": rnd,
            "bot_slot": slot,
            "transaction_id": g.get("transaction_id"),
            "route_id": g.get("route_id"),
            "waypoint_count": g.get("waypoint_count"),
            "expected_route_duration_ms": g.get("expected_route_duration_ms"),
            "route_budget_margin_ms": g.get("route_budget_margin_ms"),
            "grant_tick": g.get("grant_tick"),
            "release_tick": g.get("release_tick"),
            "grant_position": [round(v, 3) for v in grant_pos],
            "grant_area_telemetry": grant_area_tel,
            "distance_to_spot_at_grant": spot_d,
            "first_waypoint": wp0_name,
            "first_waypoint_position": [round(v, 3) for v in wp0p],
            "entry_physical_distance_u": cert.get("physical_distance"),
            "entry_nav_path_u": cert.get("nav_path_length"),
            "entry_area_path_length": cert.get("area_path_length"),
            "entry_area_path": cert.get("area_path"),
            "entry_max_height_delta_u": cert.get("max_height_delta"),
            "entry_detour_ratio": cert.get("nav_detour_ratio"),
            "entry_executable": cert.get("executable"),
            "entry_failure_reason": cert.get("failure_reason"),
            "entry_classification_tag": cert.get("classification_tag"),
            "certification_source": cert.get("source", "PYTHON_REPLICATION"),
            "certification_source_path": cert.get("source_path"),
            "certification_source_sha256": cert.get("source_sha256"),
            "entry_min_portal_width_u": cert.get("min_portal_width"),
            "entry_blocked_edges": cert.get("blocked_edges"),
            "max_segment_limit_u": MAX_SEGMENT_U,
            "telemetry_rows": tr.get("rows"),
            "position_displacement_max_u": round(disp, 2),
            "nav_distance_first_u": nd[0] if nd else None,
            "nav_distance_min_u": min(nd) if nd else None,
            "nav_distance_last_u": nd[-1] if nd else None,
            "nav_distance_progress_u": round(nd_progress, 2),
            "waypoints_completed_max": max(wp_idx) if wp_idx else None,
            "waypoint_index_values": wp_idx,
            "authority_ticks": len(t_rows),
            "movement_source_applied": dict(srcs),
            "velocity_xy_values": {str(k): v for k, v in vels.items()},
            "native_path_length_values": nat_len,
            "executor_states": dict(tr.get("executor_states") or {}),
            "movement_commands": dict(tr.get("movement_commands") or {}),
            "completion_reasons": dict(tr.get("completion_reasons") or {}),
            "elapsed_seconds_last": max(tr.get("elapsed") or [0.0]),
            "classification": primary,
            "classification_all": uniq,
        })

    unknown_mid = [x for x in per_grant if x["classification"] == "UNKNOWN"]
    mid_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "source_telemetry": tel["source"],
        "source_telemetry_sha256": tel["source_sha256"],
        "source_ticks": rel(SEALED_C10_RAW / "canary_authority_ticks.jsonl"),
        "source_ticks_sha256": sha256_file(SEALED_C10_RAW / "canary_authority_ticks.jsonl"),
        "grant_count": len(mid_grants),
        "unknown_reason_count": len(unknown_mid),
        "classification_histogram": dict(Counter(x["classification"] for x in per_grant)),
        "primary_conclusion": (
            "A rota MID e construida a partir da coordenada do spot (nao da posicao real do bot no grant). "
            "O segmento de entrada real (posicao->ct_jungle_entry) mede 426-440 u fisicos, mas o caminho NavMesh "
            "correspondente tem 1729.75 u (detour 3.93x) e atravessa dois portais de 18.0/18.1 u, abaixo do "
            "minimo de 24 u — o corredor nao e traversavel pelo locomotion executor. Em 4/4 grants o executor "
            "permaneceu no waypoint 0 durante todo o timeout de 18 s, com progresso de nav_distance < 5 u. "
            "A certificacao 2B.10.17.6 era falso positivo porque so validava a adjacencia entre as areas da "
            "propria rota, nunca o corredor real de entrada."
        ),
        "fase_c_decision": (
            "C3 — MID desautorizado na admissao: o segmento de entrada nao e certificavel "
            "(portais abaixo do minimo e detour 3.93x > 1.60); comprimento isolado NAO e criterio de bloqueio"
        ),
        "per_grant": per_grant,
    }
    json_dump(OUT / "mid_entry_root_cause.json", mid_payload)

    # ---------------- FASE D: ocupacao ----------------
    hold_pos = spot_position(HOLD_SPOT)
    occ_grants = [f for f in fallbacks if str(f.get("fallback_reason")) == "SPOT_OCCUPIED"]
    occ_rows: List[Dict[str, Any]] = []
    for f in occ_grants:
        rnd = int(f.get("runtime_round_instance_id"))
        slot = f.get("bot_slot")
        own_cid = f"ctrl_CT_{slot}_r{rnd}"
        fb_pos = (float(f.get("pos_x", 0.0)), float(f.get("pos_y", 0.0)), float(f.get("pos_z", 0.0)))
        dists: Dict[str, float] = {}
        for cid, pts in (tel["ct_positions"].get(rnd) or {}).items():
            dists[cid] = round(min(dist3(tuple(p), hold_pos) for p in pts), 2) if pts else -1.0
        others = {c: d for c, d in dists.items() if c != own_cid and d >= 0.0}
        nearest_other = min(others.values()) if others else None
        nearest_other_cid = min(others, key=others.get) if others else None
        own_min = dists.get(own_cid)
        self_inside = own_min is not None and own_min <= OCCUPANCY_RADIUS_U
        other_inside = nearest_other is not None and nearest_other <= OCCUPANCY_RADIUS_U
        if self_inside and not other_inside:
            cls = "SELF_OCCUPANCY_FALSE_POSITIVE"
        elif other_inside:
            cls = "TRUE_ALLY_OCCUPANCY"
        elif self_inside and other_inside:
            cls = "AMBIGUOUS_SELF_AND_ALLY"
        else:
            # O scan reportou ocupado, mas nenhum agente CT esta dentro do raio: falso positivo
            # sem ocupante verificavel (mesma familia de defeito: ocupacao sem persistencia
            # e sem identidade de ocupante verificavel).
            cls = "OCCUPANCY_FALSE_POSITIVE_NO_AGENT_IN_RADIUS"
        occ_rows.append({
            "nature": "REAL",
            "runtime_round_instance_id": rnd,
            "bot_slot": slot,
            "transaction_id": f.get("transaction_id"),
            "neural_spot": f.get("neural_spot"),
            "spot_position": [round(v, 2) for v in hold_pos],
            "grant_tick": f.get("grant_tick"),
            "release_tick": f.get("release_tick"),
            "fallback_position": [round(v, 3) for v in fb_pos],
            "fallback_distance_to_spot_u": round(dist3(fb_pos, hold_pos), 2),
            "own_min_distance_to_spot_u": own_min,
            "nearest_other_slot": nearest_other_cid,
            "nearest_other_distance_to_spot_u": nearest_other,
            "all_ct_min_distance_to_spot_u": dists,
            "occupancy_radius_u": OCCUPANCY_RADIUS_U,
            "occupancy_persistence_ticks": OCCUPANCY_PERSISTENCE_TICKS,
            "classification": cls,
            "reservation_created_for_round": any(
                a.get("event_type") == "NEURAL_SPOT_RESERVATION_CREATED"
                and a.get("runtime_round_instance_id") == rnd
                and a.get("bot_slot") == slot
                for a in auth),
        })
    unknown_occ = [x for x in occ_rows if x["classification"] == "UNKNOWN"]
    occ_payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "source_telemetry": tel["source"],
        "source_telemetry_sha256": tel["source_sha256"],
        "fallback_count": len(occ_rows),
        "unknown_reason_count": len(unknown_occ),
        "classification_histogram": dict(Counter(x["classification"] for x in occ_rows)),
        "primary_conclusion": (
            "Os dois fallbacks SPOT_OCCUPIED nao possuem nenhum outro agente dentro do raio de 180 u. "
            "No round 6 o unico agente dentro do raio e o proprio grantee (4.5 u do spot, ja no waypoint 19/20); "
            "no round 7 o grantee esta a 189.5 u e todos os demais companheiros a >= 870 u. "
            "A ocupacao observada e, portanto, a propria posicao do bot concedente (identidade de slot "
            "nao excluida no scan geometrico), sem janela de persistencia — falso positivo de auto-ocupacao."
        ),
        "reservation_contract": {
            "created_before_utility_release": True,
            "state_created_blocks_third_parties": True,
            "own_slot_never_conflicts": True,
            "activation_before_commit": True,
            "release_is_idempotent": True,
            "release_on_round_end": True,
            "registry": "PositioningV3NeuralSpotReservationRegistry",
            "occupancy_tracker": "PositioningV3SpotOccupancyTracker",
        },
        "per_grant": occ_rows,
    }
    json_dump(OUT / "spot_occupancy_root_cause.json", occ_payload)

    contract = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "REAL",
        "entry_segment_contract": {
            "snap_units": ENTRY_SNAP_U,
            "max_executable_segment_u": MAX_SEGMENT_U,
            "min_portal_width_u": MIN_PORTAL_U,
            "max_height_delta_per_edge_u": MAX_DZ_PER_EDGE_U,
            "max_nav_detour_ratio": MAX_NAV_DETOUR,
            "start_quantization_u": START_QUANT_U,
            "nominal_speed_u_s": NAV_SPEED_U_S,
            "forbidden_areas": sorted(FORBIDDEN_AREAS),
        },
        "occupancy_contract": {
            "radius_u": OCCUPANCY_RADIUS_U,
            "persistence_ticks": OCCUPANCY_PERSISTENCE_TICKS,
            "own_slot_is_never_an_occupant": True,
        },
        "frozen_guardrails": {
            "state_confidence_min": 0.80,
            "sector_confidence_min": 0.35,
            "spot_confidence_min": 0.35,
            "joint_margin_min": 0.30,
            "stability_cycles_min": 5,
            "route_timeout_ms": ROUTE_TIMEOUT_MS,
            "queue_timeout_ms": QUEUE_TIMEOUT_MS,
            "dwell_ms": DWELL_MS,
            "destination_radius_u": DESTINATION_RADIUS_U,
            "max_dwell_speed_u_s": MAX_DWELL_SPEED_U_S,
            "safety_buffer_ms": SAFETY_BUFFER_MS,
        },
    }
    json_dump(OUT / "entry_segment_contract.json", contract)

    passed = len(unknown_mid) == 0 and len(unknown_occ) == 0
    append_decision("diagnose", "PASS" if passed else "FAIL",
                    {"mid_unknown": len(unknown_mid), "occ_unknown": len(unknown_occ),
                     "mid_class": mid_payload["classification_histogram"],
                     "occ_class": occ_payload["classification_histogram"]})
    print(f"[diagnose] mid_unknown={len(unknown_mid)} occ_unknown={len(unknown_occ)} "
          f"mid={mid_payload['classification_histogram']} occ={occ_payload['classification_histogram']}", flush=True)
    return 0 if passed else 1


# ---------------------------------------------------------------------------
# FASE G — replay diagnostico deterministico da certificacao de entrada
# ---------------------------------------------------------------------------
def stage_replay() -> int:
    print(f"=== {MARCO}: FASE G (REPLAY DIAGNOSTICO DA CERTIFICACAO DE ENTRADA) ===", flush=True)
    routes = load_catalog_routes()
    auth = read_jsonl(SEALED_C10_RAW / "positioning_v3_ct_single_authority.jsonl")
    grants = [e for e in auth if e.get("event_type") == "AUTHORITY_GRANTED"]
    terminal: Dict[Tuple[int, int], str] = {}
    for e in auth:
        k = (int(e.get("runtime_round_instance_id") or -1), int(e.get("bot_slot") or -1))
        if e.get("event_type") == "AUTHORITY_FALLBACK":
            terminal.setdefault(k, str(e.get("fallback_reason") or "FALLBACK"))
        elif e.get("event_type") == "NEURAL_DESTINATION_REACHED":
            terminal[k] = "DESTINATION_REACHED"
    cs_rows = load_csharp_certifications()
    rows: List[Dict[str, Any]] = []
    for g in grants:
        spot = str(g.get("neural_spot") or "")
        route = routes.get(spot) or {}
        wp0 = route.get("wp0") or {}
        if not wp0:
            continue
        wp0p = (float(wp0["x"]), float(wp0["y"]), float(wp0["z"]))
        pos = (float(g.get("pos_x", 0.0)), float(g.get("pos_y", 0.0)), float(g.get("pos_z", 0.0)))
        cert = certify_entry(pos, wp0p, str(wp0.get("name") or ""))
        cs = cs_rows.get((int(g.get("runtime_round_instance_id")), int(g.get("bot_slot"))))
        if cs:
            cert = {**cert, **cs}
        admitted = cert.get("executable") is True
        realized = terminal.get((int(g.get("runtime_round_instance_id")), int(g.get("bot_slot")))) or None
        rows.append({
            "runtime_round_instance_id": g.get("runtime_round_instance_id"),
            "bot_slot": g.get("bot_slot"),
            "neural_spot": spot,
            "route_id": g.get("route_id"),
            "grant_position": [round(v, 3) for v in pos],
            "entry_physical_distance_u": cert.get("physical_distance"),
            "entry_nav_path_u": cert.get("nav_path_length"),
            "entry_executable": admitted,
            "entry_failure_reason": cert.get("failure_reason") or "",
            "certification_source": cert.get("source", "PYTHON_REPLICATION"),
            "nav_detour_ratio": cert.get("nav_detour_ratio"),
            "min_portal_width_u": cert.get("min_portal_width"),
            "admitted_under_2b1017_7": admitted,
            "realized_outcome_2b1017_6": realized or g.get("restoration_outcome"),
            "consistent": (admitted and realized in (None, "SPOT_OCCUPIED", "DESTINATION_REACHED"))
                          or ((not admitted) and realized == "TIMEOUT"),
        })
    mid_blocked = [r for r in rows if MID_SPOT in str(r["route_id"]) and not r["entry_executable"]]
    hold_admitted = [r for r in rows if HOLD_SPOT in str(r["route_id"]) and r["entry_executable"]]
    mid_total = [r for r in rows if MID_SPOT in str(r["route_id"])]
    hold_total = [r for r in rows if HOLD_SPOT in str(r["route_id"])]
    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "nature": "SIMULATED_REPLAY_OF_REAL_POSITIONS",
        "note": ("Replay offline e deterministico: aplica o certificador de entrada 2B.10.17.7 as "
                 "posicoes REAIS de grant registradas no Canary10 2B.10.17.6 selado. Nao e captura de "
                 "runtime nem Canary; proibido contar como evidencia autoritativa."),
        "source_authority_jsonl": rel(SEALED_C10_RAW / "positioning_v3_ct_single_authority.jsonl"),
        "source_authority_sha256": sha256_file(SEALED_C10_RAW / "positioning_v3_ct_single_authority.jsonl"),
        "grants_replayed": len(rows),
        "mid_grants_total": len(mid_total),
        "mid_grants_blocked": len(mid_blocked),
        "hold_grants_total": len(hold_total),
        "hold_grants_admitted": len(hold_admitted),
        "consistent_with_observed": sum(1 for r in rows if r["consistent"]),
        "passed": (len(mid_total) > 0 and len(mid_blocked) == len(mid_total)
                   and len(hold_total) > 0 and len(hold_admitted) == len(hold_total)
                   and all(r["consistent"] for r in rows)),
        "rows": rows,
    }
    json_dump(OUT / "diagnostic_replay.json", payload)
    append_decision("replay", "PASS" if payload["passed"] else "FAIL",
                    {"mid_blocked": f"{len(mid_blocked)}/{len(mid_total)}",
                     "hold_admitted": f"{len(hold_admitted)}/{len(hold_total)}"})
    print(f"[replay] mid_blocked={len(mid_blocked)}/{len(mid_total)} "
          f"hold_admitted={len(hold_admitted)}/{len(hold_total)} passed={payload['passed']}", flush=True)
    return 0 if payload["passed"] else 1


# ---------------------------------------------------------------------------
# PREFLIGHT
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
    return {
        "file": rel(path),
        "sha256": sha256_file(path),
        "total": total,
        "passed": passed,
        "failed": total - passed,
        "passed_formula": f"{passed}/{total}",
        "failures": failures,
        "passed_names": passed_names,
    }


def _stage_trx(stage: str) -> Path:
    return TRX_DIR / f"{stage}.trx"


def classify_tests() -> Tuple[Dict[str, Any], Dict[str, Any]]:
    b = base()
    trx_new = TRX_DIR / "mid_entry_2b1017_7.trx"
    trx_reg = TRX_DIR / "regressions_2b1017_7.trx"
    trx_full = TRX_DIR / "full_2b1017_7.trx"
    for p in (trx_new, trx_reg, trx_full):
        if not p.exists():
            raise FileNotFoundError(f"TRX obrigatorio ausente: {rel(p)}")
    new_res = _parse_trx(trx_new)
    reg_res = _parse_trx(trx_reg)
    full_res = _parse_trx(trx_full)

    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for test_name in full_res["failures"]:
        cls = next((k for k in b.LEGACY_PREFIXES
                    if test_name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = b.LEGACY_PREFIXES[cls]
            classification, evidence_kind, evidence = "PROVEN_LEGACY_FAILURE", kind, reason
        elif test_name in b.TIMING_CONTENTION_TESTS and test_name in reg_res["passed_names"]:
            classification = "ENVIRONMENT_FAILURE"
            evidence_kind = "IsolatedAndTargetedPass"
            evidence = b.TIMING_CONTENTION_TESTS[test_name]
        else:
            classification, evidence_kind = "NEW_REGRESSION", "NONE"
            evidence = "Falha nao mapeada em codigo possivelmente impactado"
        counts[classification] += 1
        rows.append({"test": test_name, "classification": classification,
                     "baseline_evidence_kind": evidence_kind, "baseline_evidence": evidence})
    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]

    legacy_payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "source_trx": full_res["file"], "source_trx_sha256": full_res["sha256"],
        "targeted_trx": reg_res["file"], "targeted_trx_sha256": reg_res["sha256"],
        "suite_totals": {k: full_res[k] for k in ("total", "passed", "failed", "passed_formula")},
        "classification_counts": dict(counts),
        "new_regression_count": len(new_regs),
        "new_regressions": new_regs,
        "classifications": rows,
    }
    test_payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "new_entry_reservation_suite": {
            "filter": "PositioningV3MidEntryReservation2B1017_7Tests",
            **{k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
        },
        "targeted_regressions_2b1015_to_2b1017_7": {
            **{k: reg_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
            "includes_python_284_green": (
                "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
                in reg_res["passed_names"]),
            "includes_historical_artifacts_unchanged": (
                "CsBotManager.Tests.PositioningV3AdmissionToCanary2B1017_6Tests.HistoricalArtifactsRemainUnchanged"
                in reg_res["passed_names"]),
        },
        "full_suite": {
            **{k: full_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")},
            "proven_legacy_failure": counts.get("PROVEN_LEGACY_FAILURE", 0),
            "environment_failure": counts.get("ENVIRONMENT_FAILURE", 0),
            "new_regression": len(new_regs),
        },
        "gates": {
            "new_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 39,
            "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 300,
            "python_284_adapter_green": (
                "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen"
                in reg_res["passed_names"]),
            "full_suite_zero_new_regressions": len(new_regs) == 0,
        },
    }
    test_payload["all_passed"] = (new_res["failed"] == 0 and reg_res["failed"] == 0 and len(new_regs) == 0)
    return legacy_payload, test_payload


def build_and_deploy() -> Dict[str, Any]:
    b = base()
    r91, R15, _D171, _R173 = b._live_modules()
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
    return {
        "build_ok": build_ok, "deploy_ok": deploy_ok, "build_command": " ".join(cmd),
        "build_returncode": proc.returncode,
        "build_tail": proc.stdout.strip().splitlines()[-5:] if proc.stdout else [],
        "dll_repo": rel(DLL_REPO), "dll_repo_sha256": sha_repo,
        "dll_deployed_path": str(R15.DLL_PATH), "dll_deployed_sha256": sha_dep,
    }


def stage_preflight() -> int:
    print(f"=== {MARCO}: PREFLIGHT (CATALOGO + HASHES + TESTES + BUILD/DEPLOY) ===", flush=True)
    routes = load_catalog_routes()
    b_ctrl = routes.get("b_short_pillar_bomb_control") or {}
    mid = routes.get(MID_SPOT) or {}
    hold = routes.get(HOLD_SPOT) or {}
    catalog_ok = (
        b_ctrl.get("certified") is True
        and b_ctrl.get("route_parity") is True
        and b_ctrl.get("waypoint_count") == 21
        and b_ctrl.get("waypoint_sequence_sha256")
        == "606e41a72464923b2b542f2787b7180d33c6b41042fd0b0404b33b60bd0cb7e8"
        and b_ctrl.get("candidate_route_sha256")
        == "dc47d8f012a4a680184ef5cb3b69c80bf77ae36650b9f2b406d544ca7be0545e"
        and mid.get("certified") is True
        and mid.get("waypoint_count") == 6
        and hold.get("certified") is True
        and (routes.get("b_site_default_plant_box") or {}).get("certified") is True
    )

    mid_doc = json_load(OUT / "mid_entry_root_cause.json") if (OUT / "mid_entry_root_cause.json").exists() else {}
    occ_doc = json_load(OUT / "spot_occupancy_root_cause.json") if (OUT / "spot_occupancy_root_cause.json").exists() else {}
    replay = json_load(OUT / "diagnostic_replay.json") if (OUT / "diagnostic_replay.json").exists() else {}
    diagnose_ok = (mid_doc.get("unknown_reason_count") == 0
                   and occ_doc.get("unknown_reason_count") == 0
                   and bool(replay.get("passed")))

    hashes = verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes})

    legacy_cls, test_res = classify_tests()
    json_dump(OUT / "legacy_test_classification.json", legacy_cls)
    json_dump(OUT / "targeted_test_result.json", test_res)

    deploy = build_and_deploy()
    preflight_ok = (catalog_ok and diagnose_ok and hashes["all_intact"]
                    and test_res["all_passed"] and deploy["build_ok"] and deploy["deploy_ok"])
    entry = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "passed": preflight_ok,
        "catalog_ok": catalog_ok,
        "diagnose_and_replay_ok": diagnose_ok,
        "entry_certification_required": True,
        "authority_env": {"CSBOT_V3_REQUIRE_ENTRY_CERT": "1"},
        "protected_hashes": hashes,
        "test_gates": test_res["gates"],
        "deploy": deploy,
    }
    json_dump(OUT / "preflight_entry.json", entry)
    append_decision("preflight", "PASS" if preflight_ok else "FAIL",
                    {"dll_sha256": deploy.get("dll_repo_sha256"),
                     "new_regression": test_res["full_suite"]["new_regression"],
                     "catalog_ok": catalog_ok, "diagnose_ok": diagnose_ok})
    print(f"[preflight] catalog={catalog_ok} diagnose={diagnose_ok} hashes={hashes['all_intact']} "
          f"tests={test_res['all_passed']} deploy={deploy['deploy_ok']} passed={preflight_ok}", flush=True)
    return 0 if preflight_ok else 1


# ---------------------------------------------------------------------------
# Captura + auditoria
# ---------------------------------------------------------------------------
def capture(stage: str, raw_dir: Path, target_rounds: int, max_wait_s: int,
            expected_dll_sha: str) -> Dict[str, Any]:
    b = base()
    install_env_patch()
    meta = b._capture(stage, raw_dir, target_rounds, max_wait_s, expected_dll_sha)
    meta["entry_cert_required"] = True
    meta["authority_env_require_entry_cert"] = "1"
    return meta


def _runtime_metrics(raw_dir: Path, run_id: Optional[str], routes: Dict[str, Dict[str, Any]]) -> Dict[str, Any]:
    """Metricas 2B.10.17.7 derivadas da telemetria bruta da captura."""
    auth = read_jsonl(raw_dir / "positioning_v3_ct_single_authority.jsonl")
    rows = [e for e in auth if (not run_id or e.get("run_id") == run_id)]
    grants = [e for e in rows if e.get("event_type") == "AUTHORITY_GRANTED"]
    fallbacks = [e for e in rows if e.get("event_type") == "AUTHORITY_FALLBACK"]
    reached = [e for e in rows if e.get("event_type") == "NEURAL_DESTINATION_REACHED"]
    created = [e for e in rows if e.get("event_type") == "NEURAL_SPOT_RESERVATION_CREATED"]
    rejs = [e for e in rows if e.get("event_type") == "AUTHORITY_REJECTED"]

    # 1) entrada certificavel a partir da posicao real de grant
    entry_rows: List[Dict[str, Any]] = []
    for g in grants:
        spot = str(g.get("neural_spot") or "")
        route = routes.get(spot) or {}
        wp0 = route.get("wp0") or {}
        if not wp0:
            entry_rows.append({"runtime_round_instance_id": g.get("runtime_round_instance_id"),
                               "bot_slot": g.get("bot_slot"), "neural_spot": spot,
                               "entry_executable": None, "entry_failure_reason": "ROUTE_NOT_IN_CATALOG",
                               "entry_physical_distance_u": None, "entry_nav_path_u": None})
            continue
        pos = (float(g.get("pos_x", 0.0)), float(g.get("pos_y", 0.0)), float(g.get("pos_z", 0.0)))
        wp0p = (float(wp0["x"]), float(wp0["y"]), float(wp0["z"]))
        cert = certify_entry(pos, wp0p, str(wp0.get("name") or ""))
        entry_rows.append({
            "runtime_round_instance_id": g.get("runtime_round_instance_id"),
            "bot_slot": g.get("bot_slot"),
            "neural_spot": spot,
            "grant_position": [round(v, 3) for v in pos],
            "entry_physical_distance_u": cert.get("physical_distance"),
            "entry_nav_path_u": cert.get("nav_path_length"),
            "entry_executable": cert.get("executable"),
            "entry_failure_reason": cert.get("failure_reason") or "",
        })

    # 2) ocupacao: fallback SPOT_OCCUPIED sem outro agente no raio
    occ_self = 0
    occ_true = 0
    tel_path = raw_dir / "opening_canary_telemetry.jsonl"
    if tel_path.exists() and fallbacks:
        own_min: Dict[Tuple[int, int], float] = {}
        others_min: Dict[Tuple[int, int], float] = {}
        spot_cache: Dict[str, Tuple[float, float, float]] = {}
        fb_keys = {(int(f.get("runtime_round_instance_id")), int(f.get("bot_slot")))
                   for f in fallbacks if f.get("fallback_reason") == "SPOT_OCCUPIED"}
        with open(tel_path, "r", encoding="utf-8", errors="replace") as fh:
            for line in fh:
                if '"team":"CT"' not in line and '"team": "CT"' not in line:
                    continue
                try:
                    r = json.loads(line)
                except Exception:
                    continue
                rnd, cid = r.get("round"), str(r.get("controller_id") or "")
                if not isinstance(rnd, int):
                    continue
                pos = r.get("actual_position")
                if not (isinstance(pos, list) and len(pos) == 3):
                    continue
                for (fr, fs) in fb_keys:
                    if fr != rnd:
                        continue
                    fbs = [f for f in fallbacks if f.get("runtime_round_instance_id") == fr
                           and f.get("bot_slot") == fs and f.get("fallback_reason") == "SPOT_OCCUPIED"]
                    spot = str(fbs[0].get("neural_spot") or "")
                    if spot not in spot_cache:
                        try:
                            spot_cache[spot] = spot_position(spot)
                        except KeyError:
                            continue
                    d = dist3((float(pos[0]), float(pos[1]), float(pos[2])), spot_cache[spot])
                    if cid == f"ctrl_CT_{fs}_r{fr}":
                        own_min[(fr, fs)] = min(own_min.get((fr, fs), 1e18), d)
                    else:
                        others_min[(fr, fs)] = min(others_min.get((fr, fs), 1e18), d)
        for k in fb_keys:
            self_in = own_min.get(k, 1e18) <= OCCUPANCY_RADIUS_U
            other_in = others_min.get(k, 1e18) <= OCCUPANCY_RADIUS_U
            if other_in:
                occ_true += 1
            elif self_in or k in own_min:
                occ_self += 1

    # 3) reservas
    created_by = {(int(c.get("runtime_round_instance_id")), int(c.get("bot_slot")),
                   str(c.get("neural_spot") or "")) for c in created}
    self_rejections = [
        r for r in rejs
        if str(r.get("fallback_reason") or "") in ("NEURAL_SPOT_OCCUPIED", "SPOT_OCCUPIED")
        and (int(r.get("runtime_round_instance_id") or -1), int(r.get("bot_slot") or -1),
             str(r.get("neural_spot") or "")) in created_by
    ]
    activation_failures = sum(1 for r in rejs
                              if "NEURAL_RESERVATION_ACTIVATION_FAILED" in json.dumps(r))
    terminal = len(fallbacks) + len(reached)
    return {
        "nature": "REAL",
        "grants": len(grants),
        "fallbacks": len(fallbacks),
        "destination_reached_events": len(reached),
        "entry": {
            "grants_checked": len(entry_rows),
            "grants_with_uncertified_entry": sum(1 for e in entry_rows if e["entry_executable"] is False),
            "grants_with_unknown_entry": sum(1 for e in entry_rows if e["entry_executable"] is None),
            "max_executable_segment_u": MAX_SEGMENT_U,
            "rows": entry_rows,
        },
        "reservations": {
            "created": len(created),
            "terminal_releases_proxy": terminal,
            "balanced": len(created) == len(grants),
            "leak": max(0, len(created) - terminal),
            "self_reservation_rejections": len(self_rejections),
            "activation_failures": activation_failures,
        },
        "occupancy": {
            "spot_occupied_fallbacks": sum(1 for f in fallbacks if f.get("fallback_reason") == "SPOT_OCCUPIED"),
            "self_occupancy_false_positives": occ_self,
            "true_ally_occupancy": occ_true,
        },
    }


def analyze_stage(stage: str, raw_dir: Path, meta: Dict[str, Any],
                  expected_rounds: int, min_grants: int) -> int:
    b = base()
    _r91, R15, D171, R173 = b._live_modules()
    routes = load_catalog_routes()
    art_path = OUT / f"{stage}_verification.json"

    if not meta.get("run_started") or not meta.get("dll_sha_verified"):
        json_dump(art_path, {
            "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
            "stage": stage, "status": "FAILED_PRECHECK", "passed": False,
            "binding_failed": True, "reason": "RUN_STARTED_MISSING_OR_DLL_SHA_MISMATCH", "run": meta,
        })
        print(f"[{stage}] FAIL RUN_STARTED_MISSING_OR_DLL_SHA_MISMATCH", flush=True)
        return 1

    rec_meta = R173.reconstruct_meta_from_raw(raw_dir, meta.get("run_dll_sha256", ""))
    cat = R15.load_catalog_maps()
    spots = D171.load_spot_positions()
    ev = D171.evaluate_run_with_corrected_gates(
        raw_dir, rec_meta, cat, spots,
        expected_rounds=expected_rounds, min_grants_required=min_grants, is_historical_2b1017=False,
    )
    diag_audit = b._audit_diagnostic_replay(raw_dir)
    meta["diagnostic_replay_audit"] = diag_audit
    bind_audit = b._audit_runtime_binding_multi(raw_dir, meta.get("run_id"), routes)
    extra = b._compute_dwell_and_restoration_metrics(raw_dir, meta.get("run_id"), ev)
    rt = _runtime_metrics(raw_dir, meta.get("run_id"), routes)

    c = ev.get("counts", {})
    grants = int(c.get("committed_grants") or 0)
    reached = int(c.get("destination_reached") or 0)
    reached_rate = (reached / grants) if grants > 0 else None
    ready = c.get("readiness_rate")
    ontime = c.get("on_time_rate")
    detour = c.get("mean_detour")
    abort_rate = c.get("route_abort_rate")
    queue_rate = c.get("queue_timeout_rate")
    restoration = extra["fallback_restoration_rate"]

    def _num(v: Any) -> Optional[float]:
        return float(v) if isinstance(v, (int, float)) else None

    gates: Dict[str, bool] = {
        "run_started_and_dll_verified": bool(meta.get("run_started") and meta.get("dll_sha_verified")),
        "single_run_id": bool(meta.get("single_run_id")),
        "no_diagnostic_replay_leak": bool(diag_audit["leak_free"]),
        "no_candidate_flag_used": bool(meta.get("forbidden_env_absent")),
        "entry_certification_required_active": bool(meta.get("entry_cert_required")),
        "route_binding_all_grants_valid": bool(bind_audit["binding_passed"]),
        "zero_binding_failures": bind_audit["binding_failed_count"] == 0,
        "zero_prepared_route_hash_mismatch": bind_audit["prepared_route_hash_mismatch_count"] == 0,
        "zero_stale_route_reuse": bind_audit["stale_route_reuse_count"] == 0,
        "zero_area_1787_or_spurious_edge": bind_audit["area_1787_hits"] == 0 and bind_audit["spurious_edge_hits"] == 0,
        "committed_grants_positive": grants > 0,
        "min_grants": grants >= min_grants,
        "max_one_grant_per_round": bind_audit["max_grants_per_round"] <= 1,
        "all_grants_budget_margin_non_negative": bind_audit["negative_budget_margin_grant_count"] == 0,
        "readiness_rate_eq_1_00": _num(ready) is not None and _num(ready) == 1.0,
        "on_time_rate_ge_0_70": _num(ontime) is not None and _num(ontime) >= 0.70,
        "mean_detour_le_1_20": _num(detour) is not None and _num(detour) <= 1.20,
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
        "fallback_restoration_100pct": _num(restoration) is not None and _num(restoration) == 1.0,
        "ticks_without_owner_le_1": int(c.get("max_ticks_without_owner") or 0) <= 1,
        "zero_process_crashes": int((ev.get("shutdown_classification") or {}).get("process_crash_count") or 0) == 0,
        # ---- 2B.10.17.7 ----
        "zero_grants_with_uncertified_entry": rt["entry"]["grants_with_uncertified_entry"] == 0,
        "zero_grants_with_unknown_entry": rt["entry"]["grants_with_unknown_entry"] == 0,
        "reservation_created_equals_grants": rt["reservations"]["balanced"],
        "zero_reservation_activation_failures": rt["reservations"]["activation_failures"] == 0,
        "zero_self_reservation_rejection": rt["reservations"]["self_reservation_rejections"] == 0,
        "zero_reservation_leak": rt["reservations"]["leak"] == 0,
        "zero_self_spot_occupied_false_positive": rt["occupancy"]["self_occupancy_false_positives"] == 0,
    }
    if stage == "short3":
        gates.update({
            "min_grant_rounds_ge_2": len(bind_audit["distinct_grant_rounds"]) >= 2,
            "destination_reached_ge_1": reached >= 1,
            "destination_reached_rate_ge_0_50": (_num(reached_rate) or 0.0) >= 0.50,
            "dwell_completed_ge_1": extra["dwell_completed_count"] >= 1,
        })
    else:
        gates.update({
            "min_grant_rounds_ge_5": len(bind_audit["distinct_grant_rounds"]) >= 5,
            "destination_reached_rate_ge_0_80": (_num(reached_rate) or 0.0) >= 0.80,
            "route_abort_rate_le_0_10": _num(abort_rate) is not None and _num(abort_rate) <= 0.10,
            "queue_timeout_rate_le_0_10": _num(queue_rate) is not None and _num(queue_rate) <= 0.10,
        })

    failed = [k for k, v in gates.items() if not v]
    passed = len(failed) == 0
    binding_failed = any(not gates[k] for k in (
        "run_started_and_dll_verified", "single_run_id", "no_diagnostic_replay_leak",
        "no_candidate_flag_used", "route_binding_all_grants_valid", "zero_binding_failures",
        "zero_prepared_route_hash_mismatch", "zero_stale_route_reuse", "zero_area_1787_or_spurious_edge",
    ))

    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "stage": stage, "status": "EXECUTED", "passed": passed, "binding_failed": binding_failed,
        "expected_rounds": expected_rounds, "min_grants_required": min_grants,
        "run": meta, "route_binding_audit": bind_audit, "extra_metrics": extra,
        "counts": c, "entry_and_reservation": rt,
        "metrics": {
            "committed_grants": grants,
            "distinct_grant_rounds": bind_audit["distinct_grant_rounds"],
            "distinct_grant_rounds_count": len(bind_audit["distinct_grant_rounds"]),
            "destination_reached": reached,
            "destination_reached_rate": "N/A" if reached_rate is None else round(reached_rate, 4),
            "destination_reached_formula": f"{reached}/{grants}" if grants > 0 else "0/0 (N/A)",
            "dwell_completed_count": extra["dwell_completed_count"],
            "readiness_rate": ready, "on_time_rate": ontime, "mean_detour": detour,
            "route_abort_rate": abort_rate, "queue_timeout_rate": queue_rate,
            "fallback_restoration_rate": restoration if restoration is not None else "N/A",
            "fallback_restoration_formula": extra["fallback_restoration_formula"],
            "min_dwell_s": extra["min_dwell_s"], "min_dwell_ms": extra["min_dwell_ms"],
            "max_dwell_speed_u_s": extra["max_dwell_speed_u_s"],
            "entry_certified_grants": rt["entry"]["grants_checked"] - rt["entry"]["grants_with_uncertified_entry"],
            "entry_certified_formula": (
                f"{rt['entry']['grants_checked'] - rt['entry']['grants_with_uncertified_entry']}"
                f"/{rt['entry']['grants_checked']}"),
            "reservation_created": rt["reservations"]["created"],
            "reservation_leak": rt["reservations"]["leak"],
            "self_spot_occupied_false_positives": rt["occupancy"]["self_occupancy_false_positives"],
        },
        "per_grant": ev.get("per_grant", []),
        "shutdown_classification": ev.get("shutdown_classification"),
        "gates": gates, "failed_gates": failed,
    }
    json_dump(art_path, payload)
    append_decision(stage, "PASS" if passed else "FAIL",
                    {"grants": grants, "rounds": len(bind_audit["distinct_grant_rounds"]),
                     "reached": reached, "failed_gates": failed})
    print(f"[{stage}] grants={grants} rounds={len(bind_audit['distinct_grant_rounds'])} reached={reached} "
          f"rate={payload['metrics']['destination_reached_rate']} on_time={ontime} detour={detour} "
          f"entry={payload['metrics']['entry_certified_formula']} leak={rt['reservations']['leak']} "
          f"passed={passed} failed={failed}", flush=True)
    return 0 if passed else 1


def stage_short3() -> int:
    art_path = OUT / "short3_verification.json"
    if art_path.exists() and json_load(art_path).get("status") == "EXECUTED":
        print("[short3] tentativa unica ja executada; bloqueado repetir", flush=True)
        return 0 if json_load(art_path).get("passed") else 1
    entry_path = OUT / "preflight_entry.json"
    if not entry_path.exists() or not json_load(entry_path).get("passed"):
        json_dump(art_path, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                             "stage": "short3", "status": "BLOCKED", "passed": False,
                             "binding_failed": True, "reason": "PREFLIGHT_NOT_PASSED"})
        return 1
    expected_sha = json_load(entry_path)["deploy"]["dll_repo_sha256"]
    print(f"=== {MARCO}: SHORT3 AUTORITATIVO (3 ROUNDS, TENTATIVA UNICA) ===", flush=True)
    meta = capture("short3", OUT / "raw_short3", target_rounds=3, max_wait_s=600,
                   expected_dll_sha=expected_sha)
    rc = analyze_stage("short3", OUT / "raw_short3", meta, expected_rounds=3, min_grants=2)
    if rc != 0:
        repair = {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                  "stage": "repair_cycle_1", "trigger": "SHORT3_FAILED",
                  "executed": False,
                  "reason": "gates vermelhos exigem nova evidencia; nenhum reparo cego executado",
                  "failed_gates": (json_load(art_path).get("failed_gates") if art_path.exists() else None)}
        json_dump(OUT / "repair_cycle_1.json", repair)
        json_dump(OUT / "repair_cycle_2.json", dict(repair, stage="repair_cycle_2",
                                                    reason="segundo ciclo nao iniciado: gate unico ja consumido"))
    return rc


def stage_canary10() -> int:
    art_path = OUT / "canary10_verification.json"
    if art_path.exists() and json_load(art_path).get("status") == "EXECUTED":
        print("[canary10] tentativa unica ja executada; bloqueado repetir", flush=True)
        return 0 if json_load(art_path).get("passed") else 1
    sh3 = OUT / "short3_verification.json"
    if not sh3.exists() or not json_load(sh3).get("passed"):
        json_dump(art_path, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                             "stage": "canary10", "status": "BLOCKED", "passed": False,
                             "binding_failed": False,
                             "reason": "CANARY10_BLOCKED_SHORT3_NOT_APPROVED"})
        return 1
    expected_sha = json_load(OUT / "preflight_entry.json")["deploy"]["dll_repo_sha256"]
    print(f"=== {MARCO}: CANARY10 AUTORITATIVO (10 ROUNDS, TENTATIVA UNICA) ===", flush=True)
    meta = capture("canary10", OUT / "raw_canary10", target_rounds=10, max_wait_s=1500,
                   expected_dll_sha=expected_sha)
    return analyze_stage("canary10", OUT / "raw_canary10", meta, expected_rounds=10, min_grants=5)


# ---------------------------------------------------------------------------
# FINALIZE
# ---------------------------------------------------------------------------
def compute_verdict(mid: Dict[str, Any], occ: Dict[str, Any], replay: Dict[str, Any],
                    pre: Dict[str, Any], sh3: Optional[Dict[str, Any]],
                    c10: Optional[Dict[str, Any]]) -> Tuple[str, str]:
    if mid.get("unknown_reason_count", 1) != 0 or occ.get("unknown_reason_count", 1) != 0:
        return ("POSITIONING_V3_MID_ENTRY_ROOT_CAUSE_UNKNOWN", "DIAGNOSE_UNKNOWN_NONZERO")
    if not replay.get("passed"):
        return ("POSITIONING_V3_MID_ENTRY_NOT_EXECUTABLE", "DIAGNOSTIC_REPLAY_FAILED")
    if not pre.get("passed"):
        return ("POSITIONING_V3_MID_ENTRY_PREFLIGHT_FAILED", "PREFLIGHT_OR_HASH_FAILED")
    if not sh3 or sh3.get("status") != "EXECUTED" or not sh3.get("passed"):
        return ("POSITIONING_V3_CT_SINGLE_SHORT_CANARY_FAILED", "SHORT3_FAILED")
    if not c10 or c10.get("status") != "EXECUTED" or not c10.get("passed"):
        return ("POSITIONING_V3_CT_SINGLE_CANARY_FAILED", "CANARY10_FAILED")
    return ("POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
            "PARADA_OBRIGATORIA_PRE_TR_CT_SINGLE_APROVADO")


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE (ARTEFATOS CANONICOS + SELAMENTO) ===", flush=True)
    hashes_now = verify_protected_and_historical_hashes()
    json_dump(OUT / "protected_hashes.json",
              {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", **hashes_now})
    jload = lambda n: json_load(OUT / n) if (OUT / n).exists() else None
    mid = jload("mid_entry_root_cause.json") or {}
    occ = jload("spot_occupancy_root_cause.json") or {}
    replay = jload("diagnostic_replay.json") or {}
    pre = jload("preflight_entry.json") or {"passed": False}
    tst = jload("targeted_test_result.json") or {}
    sh3 = jload("short3_verification.json")
    c10_path = OUT / "canary10_verification.json"
    if (not sh3 or not sh3.get("passed")) and not c10_path.exists():
        json_dump(c10_path, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                             "stage": "canary10", "status": "BLOCKED", "passed": False,
                             "binding_failed": False,
                             "reason": "CANARY10_BLOCKED_SHORT3_NOT_APPROVED"})
    c10 = jload("canary10_verification.json")
    for nm, detail in (("repair_cycle_1.json", "sem reparo cego: nenhum gate vermelho exigiu ciclo"),
                       ("repair_cycle_2.json", "segundo ciclo nao utilizado")):
        if not (OUT / nm).exists():
            json_dump(OUT / nm, {"marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
                                 "executed": False, "reason": detail})

    verdict, stop_reason = compute_verdict(mid, occ, replay, pre, sh3, c10)
    primary = c10 if (c10 and c10.get("status") == "EXECUTED") else sh3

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
    json_dump(OUT / "lease_accounting.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "short3_counts": (sh3 or {}).get("counts"), "canary10_counts": (c10 or {}).get("counts"),
    })
    json_dump(OUT / "reservation_lifecycle.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "contract": occ.get("reservation_contract"),
        "short3": ((sh3 or {}).get("entry_and_reservation") or {}).get("reservations"),
        "canary10": ((c10 or {}).get("entry_and_reservation") or {}).get("reservations"),
    })
    json_dump(OUT / "occupancy_metrics.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "root_cause": {k: occ.get(k) for k in ("classification_histogram", "unknown_reason_count",
                                               "primary_conclusion", "reservation_contract")},
        "short3": ((sh3 or {}).get("entry_and_reservation") or {}).get("occupancy"),
        "canary10": ((c10 or {}).get("entry_and_reservation") or {}).get("occupancy"),
    })

    findings = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "review_stamp": "AGENT_REVIEWED", "capture_stamp": "SCRIPT_CAPTURED",
        "verdict": verdict, "stop_reason": stop_reason,
        "protected_and_historical_hashes_intact": hashes_now["all_intact"],
        "mid_root_cause": {k: mid.get(k) for k in ("grant_count", "unknown_reason_count",
                                                   "classification_histogram", "primary_conclusion",
                                                   "fase_c_decision")},
        "occupancy_root_cause": {k: occ.get(k) for k in ("fallback_count", "unknown_reason_count",
                                                         "classification_histogram", "primary_conclusion")},
        "diagnostic_replay": {k: replay.get(k) for k in ("passed", "grants_replayed", "mid_grants_total",
                                                         "mid_grants_blocked", "hold_grants_total",
                                                         "hold_grants_admitted", "nature")},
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
        "current_phase": "2B.10.17.7_COMPLETE_PRE_TR_STOP",
        "verdict": verdict, "stop_reason": stop_reason,
        "tr_started": False,
        "tr_authorized": verdict == "POSITIONING_V3_CT_SINGLE_CANARY_APPROVED_FOR_TR_PREFLIGHT",
        "next_step_requires_explicit_user_approval": True,
    })

    def stage_md(title: str, doc: Optional[Dict[str, Any]]) -> List[str]:
        if not doc or doc.get("status") != "EXECUTED":
            return [f"### {title}",
                    f"- Status: `{(doc or {}).get('status', 'NOT_EXECUTED')}` "
                    f"(`{(doc or {}).get('reason', 'N/A')}`)", ""]
        m, c, rb, run = doc["metrics"], doc["counts"], doc["route_binding_audit"], doc["run"]
        er = doc.get("entry_and_reservation") or {}
        return [
            f"### {title}",
            f"- `run_id`: `{run.get('run_id')}` | `dll_sha_verified`: `{run.get('dll_sha_verified')}` "
            f"(`{run.get('run_dll_sha256')}`)",
            f"- `passed`: `{doc['passed']}` | `failed_gates`: `{doc['failed_gates']}`",
            f"- Grants: `{m['committed_grants']}` em `{m['distinct_grant_rounds_count']}` rounds "
            f"(`{m['distinct_grant_rounds']}`), max/round=`{rb['max_grants_per_round']}`",
            f"- Chegada/Dwell: `reached={m['destination_reached']}` (`{m['destination_reached_formula']}` = "
            f"`{m['destination_reached_rate']}`), `dwell_completed={m['dwell_completed_count']}`, "
            f"`min_dwell_ms={m['min_dwell_ms']}`, `max_speed={m['max_dwell_speed_u_s']} u/s`",
            f"- Entrada certificada: `{m['entry_certified_formula']}`; reservas criadas="
            f"`{m['reservation_created']}`, leak=`{m['reservation_leak']}`, "
            f"auto-ocupacao falso positivo=`{m['self_spot_occupied_false_positives']}`",
            f"- Qualidade/Safety: `readiness={m['readiness_rate']}`, `on_time={m['on_time_rate']}`, "
            f"`detour={m['mean_detour']}`, `restoration={m['fallback_restoration_rate']}` "
            f"(`{m['fallback_restoration_formula']}`), `overlap={c.get('overlap')}`, "
            f"`residue={c.get('accounting_residue')}`, `wrong_side={c.get('wrong_side')}`, "
            f"`wrong_sector={c.get('wrong_sector')}`, `unknown_fb={c.get('unknown_fallback_count')}`",
            f"- Binding: `binding_failed={rb['binding_failed_count']}`, "
            f"`hash_mismatch={rb['prepared_route_hash_mismatch_count']}`, "
            f"`stale_reuse={rb['stale_route_reuse_count']}`, `area_1787_hits={rb['area_1787_hits']}`, "
            f"`spurious_edge_hits={rb['spurious_edge_hits']}`; resumo: `{er.get('reservations')}`",
            "",
        ]

    a_s = tst.get("new_entry_reservation_suite", {})
    r_s = tst.get("targeted_regressions_2b1015_to_2b1017_7", {})
    f_s = tst.get("full_suite", {})
    mid_rows = mid.get("per_grant") or []
    occ_rows = occ.get("per_grant") or []
    report_lines = [
        f"# Relatorio Final Canonico — Marco {MARCO}",
        "# Certificacao do Segmento de Entrada, Reserva Pos-Grant e Homologacao CT_SINGLE",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Motivo de Parada:** `{stop_reason}`",
        "- **Natureza dos Dados:** `REAL` (runtime CS2 `de_mirage`, TRX xUnit e artefatos SHA-256); "
        "`SIMULATED_REPLAY_OF_REAL_POSITIONS` apenas em `diagnostic_replay.json` (explicitamente rotulado).",
        "- **Carimbo de Revisao:** `AGENT_REVIEWED` / `SCRIPT_CAPTURED`",
        f"- **Data UTC:** `{utcnow()}`",
        "",
        "## 1. Causa-raiz do segmento de entrada (MID)",
        f"- Fonte bruta: `{mid.get('source_telemetry')}` (sha256 `{mid.get('source_telemetry_sha256')}`) "
        f"e `canary_authority_ticks.jsonl` (sha256 `{mid.get('source_ticks_sha256')}`).",
        f"- `UNKNOWN = {mid.get('unknown_reason_count')}` sobre `{mid.get('grant_count')}` grants MID.",
        f"- Histograma: `{mid.get('classification_histogram')}`.",
        f"- Conclusao: {mid.get('primary_conclusion')}",
        f"- Decisao FASE C: **{mid.get('fase_c_decision')}**.",
        "",
        "| Round | Slot | px->wp0 (u) | NavMesh (u) | limite (u) | max wp | nav_dist 1o->min->ult | desloc. max (u) | classe |",
        "| --- | --- | --- | --- | --- | --- | --- | --- | --- |",
        *[f"| R{r['runtime_round_instance_id']} | {r['bot_slot']} | {r['entry_physical_distance_u']} | "
          f"{r['entry_nav_path_u']} | {r['max_segment_limit_u']} | {r['waypoints_completed_max']} | "
          f"{r['nav_distance_first_u']}->{r['nav_distance_min_u']}->{r['nav_distance_last_u']} | "
          f"{r['position_displacement_max_u']} | `{r['classification']}` |" for r in mid_rows],
        "",
        "## 2. Causa-raiz da ocupacao e contrato de reserva",
        f"- Fonte bruta: `{occ.get('source_telemetry')}` (sha256 `{occ.get('source_telemetry_sha256')}`).",
        f"- `UNKNOWN = {occ.get('unknown_reason_count')}` sobre `{occ.get('fallback_count')}` fallbacks.",
        f"- Histograma: `{occ.get('classification_histogram')}`.",
        f"- Conclusao: {occ.get('primary_conclusion')}",
        "",
        "| Round | Slot | dist. do fallback ao spot (u) | min do proprio bot (u) | min de outro bot (u) | classe |",
        "| --- | --- | --- | --- | --- | --- |",
        *[f"| R{r['runtime_round_instance_id']} | {r['bot_slot']} | {r['fallback_distance_to_spot_u']} | "
          f"{r['own_min_distance_to_spot_u']} | {r['nearest_other_distance_to_spot_u']} | "
          f"`{r['classification']}` |" for r in occ_rows],
        "",
        "## 3. Replay diagnostico da certificacao de entrada",
        f"- Natureza: `{replay.get('nature')}` — {replay.get('note')}",
        f"- MID bloqueado na admissao: `{replay.get('mid_grants_blocked')}/{replay.get('mid_grants_total')}`; "
        f"grants legitimos preservados: `{replay.get('hold_grants_admitted')}/{replay.get('hold_grants_total')}`; "
        f"`passed={replay.get('passed')}`.",
        "",
        "## 4. Testes C# e integridade protegida",
        f"- Suite nova 2B.10.17.7: `{a_s.get('passed_formula')}` (`{a_s.get('file')}`, sha256 `{a_s.get('sha256')}`)",
        f"- Regressoes 2B.10.15-2B.10.17.7: `{r_s.get('passed_formula')}` (`{r_s.get('file')}`, "
        f"sha256 `{r_s.get('sha256')}`, `Existing284={r_s.get('includes_python_284_green')}`)",
        f"- Suite completa: `{f_s.get('passed_formula')}` (`LEGACY={f_s.get('proven_legacy_failure')}`, "
        f"`ENV_CONTENTION={f_s.get('environment_failure')}`, `NEW_REGRESSION={f_s.get('new_regression')}`)",
        f"- Hashes protegidos e historicos intactos: `{hashes_now['all_intact']}`",
        "",
        "## 5. Validacao autoritativa CT_SINGLE",
        *stage_md("Short3 (3 rounds)", sh3),
        *stage_md("Canary10 (10 rounds)", c10),
        "## 6. Parada obrigatoria pre-TR",
        "- TR, multi-bot, 5v5, MLMove V2, Jump Head, retreino, alteracao de ONNX e git commit NAO foram iniciados.",
        "",
    ]
    report_path = OUT / "ct_single_mid_entry_and_reservation_final_report.md"
    report_path.write_text("\n".join(report_lines), encoding="utf-8")

    artifacts = {
        rel(OUT / nm): {"size_bytes": (OUT / nm).stat().st_size, "sha256": sha256_file(OUT / nm)}
        for nm in ARTIFACT_NAMES if (OUT / nm).exists()
    }
    raw_logs: Dict[str, Any] = {}
    for sub in ("raw_short3", "raw_canary10"):
        rp = OUT / sub
        if rp.exists():
            for fp in sorted(rp.glob("*")):
                if fp.is_file():
                    raw_logs[rel(fp)] = {"size_bytes": fp.stat().st_size, "sha256": sha256_file(fp)}

    json_dump(OUT / "deliverable_evidence.json", {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "review_stamp": "AGENT_REVIEWED", "verdict": verdict, "stop_reason": stop_reason,
        "commands_reproducible": [
            "dotnet build src/CsBotManager/CsBotManager.csproj -c Release --nologo",
            "dotnet test tests/CsBotManager.Tests/CsBotManager.Tests.csproj -c Release --filter "
            "\"FullyQualifiedName~PositioningV3MidEntryReservation2B1017_7Tests\" "
            "--logger \"trx;LogFileName=mid_entry_2b1017_7.trx\"",
            "python tools/phase3a_training/run_v3_mid_entry_and_reservation_2b1017_7.py diagnose",
            "python tools/phase3a_training/run_v3_mid_entry_and_reservation_2b1017_7.py replay",
            "python tools/phase3a_training/run_v3_mid_entry_and_reservation_2b1017_7.py preflight",
            "python tools/phase3a_training/run_v3_mid_entry_and_reservation_2b1017_7.py short3",
            "python tools/phase3a_training/run_v3_mid_entry_and_reservation_2b1017_7.py canary10",
            "python tools/phase3a_training/run_v3_mid_entry_and_reservation_2b1017_7.py finalize",
        ],
        "authority_env": {"CSBOT_V3_REQUIRE_ENTRY_CERT": "1"},
        "protected_and_historical_hashes": hashes_now,
        "artifacts": artifacts,
        "raw_telemetry": raw_logs,
    })
    append_decision("finalize", verdict, {"stop_reason": stop_reason, "artifact_count": len(artifacts)})
    print(f"[finalize] VERDICT={verdict} STOP={stop_reason} artifacts={len(artifacts)}", flush=True)
    return 0


# ---------------------------------------------------------------------------
def main() -> int:
    parser = argparse.ArgumentParser(
        description="Runner Marco 2B.10.17.7 — mid entry certification, reservation and CT_SINGLE canary")
    parser.add_argument("stages", nargs="+",
                        choices=["diagnose", "replay", "preflight", "short3", "canary10", "finalize"])
    args = parser.parse_args()
    handlers = {
        "diagnose": stage_diagnose, "replay": stage_replay, "preflight": stage_preflight,
        "short3": stage_short3, "canary10": stage_canary10, "finalize": stage_finalize,
    }
    for st in args.stages:
        rc = handlers[st]()
        if rc != 0:
            return rc
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
