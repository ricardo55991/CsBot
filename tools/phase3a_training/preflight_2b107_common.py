"""MARCO 2B.10.7 - base comum do preflight de retreino (spot target v2).

Fonte unica de verdade para:
  * catalogo canonico das 53 classes (ordem == de_mirage.json == dataset);
  * leitura do MirageTacticalCatalog.cs (planos taticos);
  * rotas certificadas do OpeningRoutePlanner e allowlist do canary;
  * grafo NavMesh (BFS de areas) para distancia aproximada;
  * suporte por classe/split/time/estado lido do dataset v2 materializado;
  * derivacao deterministica das tres mascaras.

Nada aqui treina, altera ONNX, altera thresholds ou grava no dataset.
"""
from __future__ import annotations

import hashlib
import json
import math
import re
from collections import Counter, defaultdict, deque
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO = Path(__file__).resolve().parents[2]
DS = REPO / "datasets/mirage_v2"
FULL = DS / "positioning_v2_spot_target_v2/full"
PILOT = DS / "positioning_v2_spot_target_v2/pilot"
RUN = REPO / "training_runs/positioning_v2_real_temporal/spot_target_repair_v1"
FULL_RUN = RUN / "full_materialization_v1"
PREFLIGHT_1051 = RUN / "preflight_seal_v1"
OUT = RUN / "retrain_preflight_v1"

MAP_PROFILE = REPO / "src/CsBotManager/MapProfiles/de_mirage.json"
NAV_GRAPH = REPO / "src/CsBotManager/MapProfiles/de_mirage_nav_graph.json"
TACTICAL_CS = REPO / "src/CsBotManager/TacticalCatalogs/MirageTacticalCatalog.cs"
ROUTE_CATALOG = (REPO / "training_runs/positioning_v2_real_temporal/opening_route_planner_v1/"
                 "opening_route_catalog_v1.json")
ROUTE_ALLOWLIST = (REPO / "training_runs/positioning_v2_real_temporal/opening_route_canary_v1/"
                   "canary_route_allowlist_v1.json")
SEMANTIC = DS / "contracts/spot_semantic_classification.json"
SPLITS = DS / "canonical_temporal_splits_v1.json"
ONNX = REPO / "models/positioning/de_mirage_positioning_hybrid_v2.onnx"
ONNX_DATA = REPO / "models/positioning/positioning_transformer_hybrid_v2.onnx.data"
PILOT_SHA = "175a2e7493c6bc377e9a3b34742351fa1239c1f5f3a279ebad9be4799943be7c"
SEALED_SHA = "338d6e99dd4067f188ba6ca0a0f9284b9bae23d3caf82e263c1a699ffca1115b"
ONNX_SHA = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4"
ONNX_DATA_SHA = "bb2506c49dea2ee2ef6ade332b6ef2675d02325c19ba0644562ef8454f49ec69"

MARCO = "2B.10.7"
TOLERANCE_UNITS = 180.0
MIN_TRAIN_SUPPORT_CANARY = 25
MIN_VAL_SUPPORT_CANARY = 5
WEIGHT_CLAMP = (0.25, 8.0)

WEAK_ZERO = ["tr_b_forest_hold_short", "tr_b_forest_hold_market"]
WEAK_LOW = [
    "b_forest_bench_bomb_site",
    "b_van_behind_bomb_hold",
    "ct_retake_b_door_exit_close_left",
    "ct_retake_a_ramp_clear_site",
    "ct_retake_a_ramp_clear_tetris",
    "a_palace_balcony_tr",
    "ct_b_edward_under_apps",
    "ct_retake_a_ramp_hold_sand_pit",
]
WEAK_ALL = WEAK_ZERO + WEAK_LOW

CLASSES = [
    "REQUIRED_RUNTIME",
    "REQUIRED_RARE_CONTEXT",
    "REDUNDANT_SEMANTIC",
    "LEGACY_NAMESPACE",
    "UNSUPERVISED_BUT_RETAINED",
    "INVALID_FOR_CURRENT_AUTHORITY_SCOPE",
]


# --------------------------------------------------------------------- helpers
def sha256_file(p: Path) -> str:
    h = hashlib.sha256()
    with Path(p).open("rb") as f:
        for c in iter(lambda: f.read(1 << 20), b""):
            h.update(c)
    return h.hexdigest()


def rel(p: Path) -> str:
    try:
        return Path(p).resolve().relative_to(REPO).as_posix()
    except ValueError:
        return Path(p).as_posix()


def frac(n: float, d: float) -> str:
    if not d:
        return f"{n}/{d} (N/A)"
    return f"{n}/{d} ({100.0 * n / d:.4f}%)"


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def load_json(p: Path) -> Any:
    return json.loads(Path(p).read_text(encoding="utf-8"))


def dump_json(p: Path, payload: Any) -> dict[str, Any]:
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(payload, indent=2, ensure_ascii=False, default=str) + "\n",
                 encoding="utf-8")
    return {"path": rel(p), "sha256": sha256_file(p), "bytes": p.stat().st_size}


# --------------------------------------------------------------------- catalogo
def load_catalog() -> list[dict[str, Any]]:
    """53 classes na ordem canonica (de_mirage.json == dataset)."""
    dm = load_json(MAP_PROFILE)
    sem = {e["spot_id"]: e for e in load_json(SEMANTIC)}
    out: list[dict[str, Any]] = []
    for i, s in enumerate(dm["spots"]):
        e = sem[s["id"]]
        sector = s.get("associated_bombsite") or s.get("sector") or ""
        sector = str(sector).replace("Bombsite ", "").replace("Rampa A", "A").strip()
        sector = {"Palácio A": "A", "Bombsite A": "A", "Bombsite B": "B"}.get(sector, sector)
        out.append({
            "index": i,
            "spot_id": s["id"],
            "name": s.get("name"),
            "catalog_side": s.get("side"),
            "canonical_sector": sector,
            "raw_sector": s.get("sector"),
            "x": float(s["x"]), "y": float(s["y"]), "z": float(s["z"]),
            "yaw": float(s.get("yaw") or 0.0), "pitch": float(s.get("pitch") or 0.0),
            "allowed_roles": list(s.get("allowed_roles") or []),
            "semantic_type": e["semantic_type"],
            "semantic_team_side": e["team_side"],
            "valid_plan_stages": list(e["valid_plan_stages"]),
            "maximum_expected_dwell_ms": e["maximum_expected_dwell_ms"],
            "primary_aim_profile": e["primary_aim_profile"],
            "recommended_stance": s.get("recommended_stance"),
            "is_off_angle": bool(s.get("is_off_angle")),
            "fallback_spot_id": s.get("fallback_spot_id"),
            "usage": s.get("usage"),
            "description": s.get("description"),
            "validation_status": s.get("validation_status"),
        })
    assert len(out) == 53, len(out)
    ids = [c["spot_id"] for c in out]
    ds_ids = load_json(FULL / "supervised_spot_mask_v2.json")["class_order"]
    assert ids == ds_ids, "ordem canonica divergente do dataset"
    return out


# --------------------------------------------------------------------- planos
_BLOCK = re.compile(r"new\s+(Ct|Tr)TacticBlueprint\s*\{")
_KV = {
    "tactic_id": re.compile(r'TacticId\s*=\s*"([^"]+)"'),
    "tactic_name": re.compile(r'TacticName\s*=\s*"([^"]+)"'),
    "focus_sector": re.compile(r'FocusSector\s*=\s*"([^"]+)"'),
    "target_site": re.compile(r'TargetSite\s*=\s*"([^"]+)"'),
    "real_site": re.compile(r'RealSite\s*=\s*"([^"]+)"'),
}
_SPOT_REF = re.compile(r'(InitialSpot|ExecuteSpot|StagingSpotId|ExecuteSpotId|FallbackSpotId)'
                       r'\s*=\s*"([a-z0-9_]+)"')
_ROLE_REF = re.compile(r'(?:FormationRole\s*=\s*CtFormationRole\.(\w+)|RoleKey\s*=\s*"([^"]+)")')
_SITE_REF = re.compile(r'AssignedSite\s*=\s*"([^"]+)"')


def parse_tactical_catalog() -> dict[str, Any]:
    """Extrai planos do MirageTacticalCatalog.cs. Regex sobre literais, verificado por teste."""
    text = TACTICAL_CS.read_text(encoding="utf-8")
    marks = [(m.start(), m.group(1)) for m in _BLOCK.finditer(text)]
    plans: list[dict[str, Any]] = []
    for k, (pos, team) in enumerate(marks):
        end = marks[k + 1][0] if k + 1 < len(marks) else len(text)
        block = text[pos:end]
        p: dict[str, Any] = {"team": "CT" if team == "Ct" else "TR", "block_offset": pos}
        for key, rx in _KV.items():
            m = rx.search(block)
            p[key] = m.group(1) if m else None
        refs = _SPOT_REF.findall(block)
        p["spot_refs"] = [{"kind": kd, "spot_id": sid} for kd, sid in refs]
        p["roles"] = [a or b for a, b in _ROLE_REF.findall(block)]
        p["sites"] = _SITE_REF.findall(block)
        plans.append(p)
    assert plans, "nenhum plano extraido"
    ids = [p["tactic_id"] for p in plans]
    assert all(ids), "plano sem TacticId"
    assert len(set(ids)) == len(ids), "TacticId duplicado"
    return {
        "source": rel(TACTICAL_CS),
        "source_sha256": sha256_file(TACTICAL_CS),
        "ct_plans": [p for p in plans if p["team"] == "CT"],
        "tr_plans": [p for p in plans if p["team"] == "TR"],
        "total_plans": len(plans),
    }


def plan_usage(plans: dict[str, Any]) -> dict[str, dict[str, Any]]:
    """spot_id -> planos/papeis/sites que o referenciam."""
    usage: dict[str, dict[str, Any]] = defaultdict(
        lambda: {"plans": [], "roles": set(), "kinds": set(), "sites": set()})
    for p in plans["ct_plans"] + plans["tr_plans"]:
        for r in p["spot_refs"]:
            u = usage[r["spot_id"]]
            if p["tactic_id"] not in u["plans"]:
                u["plans"].append(p["tactic_id"])
            u["kinds"].add(r["kind"])
        for role in p["roles"]:
            pass
    return {k: {"plans": sorted(v["plans"]), "kinds": sorted(v["kinds"])}
            for k, v in usage.items()}


# --------------------------------------------------------------------- rotas
def load_routes() -> dict[str, Any]:
    cat = load_json(ROUTE_CATALOG)
    al = load_json(ROUTE_ALLOWLIST)
    by_spot: dict[str, list[dict[str, Any]]] = defaultdict(list)
    for r in cat["routes"]:
        by_spot[r["target_spot"]].append({
            "route_id": r["route_id"], "team": r["team"], "role": r["role"],
            "spawn_bucket": r["spawn_bucket"], "variant": r["route_variant"],
            "sector": r["target_sector"],
            "allowed_corridor": r.get("allowed_corridor"),
            "expected_distance": r.get("expected_distance"),
            "deadline_seconds": r.get("deadline_seconds"),
        })
    allow = {}
    for r in al["routes"]:
        allow.setdefault(r["target_spot"], []).append(r["route_id"])
    return {
        "catalog_path": rel(ROUTE_CATALOG), "catalog_sha256": sha256_file(ROUTE_CATALOG),
        "total_routes": cat["total_routes"], "total_spots_covered": cat["total_spots_covered"],
        "by_spot": dict(by_spot),
        "allowlist_path": rel(ROUTE_ALLOWLIST), "allowlist_sha256": sha256_file(ROUTE_ALLOWLIST),
        "allowlist_ct": sorted(al["ct_spots"]), "allowlist_tr": sorted(al["t_spots"]),
        "allowlist_routes": dict(allow),
        "allowlist_total_routes": al["total_allowlisted_routes"],
        "allowlist_excludes_catalog_review_required": al["excludes_catalog_review_required"],
    }


# --------------------------------------------------------------------- navmesh
def nav_graph() -> dict[str, Any]:
    g = load_json(NAV_GRAPH)
    areas = {a["area_id"]: a for a in g["areas"]}
    conn: dict[int, list[int]] = {aid: list(a.get("connections") or []) for aid, a in areas.items()}
    cent = {aid: tuple(float(v) for v in a["centroid"]) for aid, a in areas.items()}
    return {"areas": areas, "conn": conn, "centroid": cent,
            "area_count": g["area_count"], "source": rel(NAV_GRAPH),
            "sha256": sha256_file(NAV_GRAPH)}


def snap_area(g: dict[str, Any], x: float, y: float, z: float) -> tuple[int, float]:
    best, bd = -1, float("inf")
    for aid, c in g["centroid"].items():
        d = math.dist((x, y, z), c)
        if d < bd:
            best, bd = aid, d
    return best, round(bd, 4)


def nav_distances(g: dict[str, Any], start: int) -> dict[int, int]:
    """BFS em numero de areas a partir de start (distancia NavMesh aproximada)."""
    dist = {start: 0}
    q = deque([start])
    while q:
        cur = q.popleft()
        for nb in g["conn"].get(cur, ()):
            if nb not in dist:
                dist[nb] = dist[cur] + 1
                q.append(nb)
    return dist


# --------------------------------------------------------------------- suporte
def load_supports(catalog: list[dict[str, Any]]) -> dict[str, Any]:
    mask = load_json(FULL / "supervised_spot_mask_v2.json")
    per_split = {s: load_json(FULL / f"class_support_{s}.json") for s in
                 ("train", "validation", "test")}
    ids = [c["spot_id"] for c in catalog]
    assert mask["class_order"] == ids
    by_team = {s: per_split[s]["by_team"] for s in per_split}
    by_side = {s: per_split[s]["by_catalog_side"] for s in per_split}
    totals = {
        "train": list(mask["support_train"]),
        "validation": list(mask["support_validation"]),
        "test": list(mask["support_test"]),
        "total": list(mask["support_total"]),
    }
    for s in totals:
        assert len(totals[s]) == 53
    ct = [sum(by_team[s]["CT"]["support_53"][i] for s in by_team) for i in range(53)]
    tr = [sum(by_team[s]["TR"]["support_53"][i] for s in by_team) for i in range(53)]
    side_ct = [sum(by_side[s]["CT"]["support_53"][i] for s in by_side) for i in range(53)]
    side_tr = [sum(by_side[s]["TR"]["support_53"][i] for s in by_side) for i in range(53)]
    side_any = [sum(by_side[s]["ANY"]["support_53"][i] for s in by_side) for i in range(53)]
    return {"per_split": totals, "ct": ct, "tr": tr,
            "by_target_side": {"CT": side_ct, "TR": side_tr, "ANY": side_any},
            "mask": mask, "per_split_artifacts": {s: per_split[s] for s in per_split}}


def state_support(catalog: list[dict[str, Any]], cache: Path | None = None) -> dict[str, Any]:
    """Distribuicao de PositioningState por classe-alvo, sobre linhas supervisionadas."""
    cache = cache or (OUT / ".cache_state_support.json")
    if cache.exists():
        return load_json(cache)
    import pyarrow.parquet as pq
    ids = [c["spot_id"] for c in catalog]
    states = ("HOLD", "CLEARANCE", "STAGING", "RETAKE", "OBJECTIVE", "SAVE")
    grid = {s: [0] * 53 for s in states}
    total = 0
    for p in sorted(FULL.glob("shard_*.parquet")):
        t = pq.read_table(p, columns=["NextTacticalSpotIndex", "PositioningState"],
                          filters=[("NextSpotLossMask", "=", True)])
        idx = t.column("NextTacticalSpotIndex").to_pylist()
        st = t.column("PositioningState").to_pylist()
        for i, s in zip(idx, st):
            if 0 <= i < 53:
                grid.setdefault(s, [0] * 53)[i] += 1
                total += 1
    out = {"states": {s: grid.get(s, [0] * 53) for s in states},
           "rows": total, "class_order": ids,
           "source": "datasets/mirage_v2/positioning_v2_spot_target_v2/full/shard_*.parquet",
           "nature": "INFERRED_FROM_FROZEN_STATE_MACHINE"}
    dump_json(cache, out)
    return out


# --------------------------------------------------------------------- mascaras
def build_masks(catalog, supports, routes, classification) -> dict[str, Any]:
    """Tres contratos distintos. Nenhum reutiliza o outro."""
    ids = [c["spot_id"] for c in catalog]
    allow = set(routes["allowlist_ct"]) | set(routes["allowlist_tr"])
    train = supports["per_split"]["train"]
    val = supports["per_split"]["validation"]
    test = supports["per_split"]["test"]

    supervised, runtime, canary = [], [], []
    reasons_sup, reasons_run, reasons_can = {}, {}, {}
    for i, sid in enumerate(ids):
        # SupervisedTrainingMask: participa da loss de spot
        ok_sup = train[i] > 0
        supervised.append(1 if ok_sup else 0)
        reasons_sup[sid] = ("train_support>0" if ok_sup
                            else "train_support=0: UNSUPERVISED_REAL_DATA, fora da loss")

        # RuntimeCandidateMask: pode ser candidato neural em Shadow
        route_ok = len(routes["by_spot"].get(sid, [])) > 0
        ok_run = route_ok and train[i] > 0
        runtime.append(1 if ok_run else 0)
        reasons_run[sid] = ("rota certificada + suporte>0" if ok_run else
                            ("sem rota certificada" if not route_ok
                             else "support zero: apenas diagnostico, sem candidato"))

        # AuthoritativeCanaryMask: pode receber autoridade
        ok_can = (sid in allow and train[i] >= MIN_TRAIN_SUPPORT_CANARY
                  and val[i] >= MIN_VAL_SUPPORT_CANARY
                  and classification.get(sid, {}).get("class") not in
                  ("INVALID_FOR_CURRENT_AUTHORITY_SCOPE", "REDUNDANT_SEMANTIC"))
        canary.append(1 if ok_can else 0)
        if ok_can:
            reasons_can[sid] = "allowlist + train>=25 + validation>=5"
        elif sid not in allow:
            reasons_can[sid] = "fora da allowlist de canary"
        elif train[i] < MIN_TRAIN_SUPPORT_CANARY:
            reasons_can[sid] = f"train<{MIN_TRAIN_SUPPORT_CANARY}"
        elif val[i] < MIN_VAL_SUPPORT_CANARY:
            reasons_can[sid] = f"validation<{MIN_VAL_SUPPORT_CANARY}"
        else:
            reasons_can[sid] = "classe em revisao"

    return {
        "class_order": ids,
        "class_count": 53,
        "supervised_training_mask": {
            "artifact": "supervised_training_mask",
            "marco": MARCO, "nature": "REAL",
            "definition": ("pode participar da loss supervisionada quando train support > 0 "
                           "e o target possui provenance valida"),
            "mask": supervised, "active": sum(supervised), "zero": 53 - sum(supervised),
            "zero_classes": [ids[i] for i, v in enumerate(supervised) if v == 0],
            "per_class": [{"index": i, "spot_id": sid, "train_support": train[i],
                           "validation_support": val[i], "test_support": test[i],
                           "mask": supervised[i], "reason": reasons_sup[sid]}
                          for i, sid in enumerate(ids)],
        },
        "runtime_candidate_mask": {
            "artifact": "runtime_candidate_mask",
            "marco": MARCO, "nature": "REAL",
            "definition": ("pode aparecer como candidata neural em Shadow quando catalogo, lado, "
                           "contexto, role e spot fisico sao resolvidos"),
            "mask": runtime, "active": sum(runtime), "zero": 53 - sum(runtime),
            "zero_classes": [ids[i] for i, v in enumerate(runtime) if v == 0],
            "per_class": [{"index": i, "spot_id": sid, "mask": runtime[i],
                           "reason": reasons_run[sid]} for i, sid in enumerate(ids)],
        },
        "authoritative_canary_mask": {
            "artifact": "authoritative_canary_mask",
            "marco": MARCO, "nature": "REAL",
            "definition": ("pode receber autoridade somente com train>=25, validation>=5, "
                           "rota certificada, allowlist, NavMesh valido e contrato tatico valido"),
            "mask": canary, "active": sum(canary), "zero": 53 - sum(canary),
            "zero_classes": [ids[i] for i, v in enumerate(canary) if v == 0],
            "per_class": [{"index": i, "spot_id": sid, "mask": canary[i],
                           "train_support": train[i], "validation_support": val[i],
                           "in_allowlist": sid in allow, "reason": reasons_can[sid]}
                          for i, sid in enumerate(ids)],
        },
    }
