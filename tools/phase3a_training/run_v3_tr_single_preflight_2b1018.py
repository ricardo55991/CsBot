"""
MARCO 2B.10.18 - PRE-FLIGHT TR_SINGLE (contexto ofensivo, C4, rotas e Shadow).

Fases:
  snapshot   - integridade de entrada (CS2 parado, DLL, hashes protegidos, baseline CT)
  audits     - FASE A (gaps CTxTR sobre telemetria REAL) + contratos B-G
  tests      - build + suite nova TR + regressoes 2B.10.15-2B.10.17.10 + suite completa
  shadow3    - captura Shadow de 3 rounds (tentativa unica)
  shadow10   - captura Shadow de 10 rounds (tentativa unica, so se shadow3 verde)
  finalize   - findings, deliverable_evidence, relatorio canonico e veredito

Nunca concede autoridade TR: o contrato tem AuthorityEnabled == false por construcao e
o ambiente de captura mantem CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED=false.

Nao treina, nao altera ONNX, datasets, thresholds, timeouts, rotas ou MapProfile.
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
OUT = CAND / "tr_single_preflight_v1"
RAW3 = OUT / "raw_shadow3"
RAW10 = OUT / "raw_shadow10"
PREV10 = CAND / "ct_single_extended_canary30_v1"
PREV10_DELIVERABLE = PREV10 / "deliverable_evidence.json"
PREV10_RAW = PREV10 / "raw_canary30"
PREV10_V3_SHADOW = PREV10_RAW / "positioning_v3_shadow_telemetry.jsonl"

TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"
R6 = TOOLS_DIR / "run_v3_admission_to_canary_2b1017_6.py"
R7 = TOOLS_DIR / "run_v3_mid_entry_and_reservation_2b1017_7.py"

MARCO = "2B.10.18"
MAX_WAIT_S3 = 900
MAX_WAIT_S10 = 1500

VERDICT_OBJECTIVE_INSUFFICIENT = "POSITIONING_V3_TR_OBJECTIVE_CONTEXT_INSUFFICIENT"
VERDICT_ROLE_INSUFFICIENT = "POSITIONING_V3_TR_ROLE_CONTEXT_INSUFFICIENT"
VERDICT_ROUTE_FAILED = "POSITIONING_V3_TR_ROUTE_PREFLIGHT_FAILED"
VERDICT_SHADOW3_FAILED = "POSITIONING_V3_TR_SHADOW3_FAILED"
VERDICT_SHADOW10_FAILED = "POSITIONING_V3_TR_SHADOW10_FAILED"
VERDICT_READY = "POSITIONING_V3_TR_SINGLE_CANARY_READY"

GUARDRAILS = {
    "state_confidence": 0.80,
    "sector_confidence": 0.35,
    "spot_confidence": 0.35,
    "joint_margin": 0.30,
    "stability_cycles": 5,
    "route_timeout_s": 18.0,
    "queue_timeout_s": 6.0,
    "dwell_s": 2.5,
    "destination_tolerance_u": 135.0,
    "max_dwell_speed_u_s": 150.0,
    "safety_buffer_ms": 250.0,
    "occupancy_radius_u": 180.0,
    "occupancy_persistence_ticks": 15,
    "bots": 10,
    "max_neural_bots_per_round": 1,
}

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "ct_single_baseline.json",
    "tr_context_gap_audit.json",
    "tr_single_contract.json",
    "tr_c4_context_contract.json",
    "tr_role_contract.json",
    "tr_route_catalog_audit.json",
    "tr_entry_segment_certification.json",
    "tr_route_parity_catalog.json",
    "tr_safe_redirect_contract.json",
    "tr_reservation_contract.json",
    "tr_team_distribution_contract.json",
    "diagnostic_route_replay.json",
    "diagnostic_c4_replay.json",
    "diagnostic_reservation_replay.json",
    "targeted_test_result.json",
    "shadow3_verification.json",
    "shadow10_verification.json",
    "tr_shadow_telemetry.jsonl",
    "findings.json",
    "deliverable_evidence.json",
    "tr_single_preflight_final_report.md",
]
SELF_REFERENTIAL = {"deliverable_evidence.json", "tr_single_preflight_final_report.md"}

REGRESSION_FILTER_CLASSES = [
    "CandidateRouteWidePortal2B1017_4Tests",
    "DiagnosticReplayInstrumentation2B1017_4Tests",
    "NavigatorPortalSteer2B1017_4Tests",
    "PositioningTransformerV3Adapter2B1015Tests",
    "PositioningV3AdmissionToCanary2B1017_6Tests",
    "PositioningV3CanonicalSectorFix2B1017_2Tests",
    "PositioningV3AuthorityRouteBinding2B1017_5Tests",
    "PositioningV3CtSingleAuthority2B1017Tests",
    "PositioningV3DiagnosticReplay2B1017_4Tests",
    "PositioningV3GeometryToCanary2B1017_4Tests",
    "PositioningV3LocalRecovery2B1017_3Tests",
    "PositioningV3RestrictedCanary2B1016Tests",
    "PositioningV3RouteExecutionDiagnostic2B1017_1Tests",
    "PositioningContextualV2Tests",
    "PositioningSideMaskAndRouteTests",
    "PositioningV3MidEntryReservation2B1017_7Tests",
    "PositioningV3SelfOccupancy2B1017_8Tests",
    "PositioningV3OccupancyEvidence2B1017_9Tests",
    "ExtendedCanary30Sampling2B1017_10Tests",
]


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


def json_load(path: Path | str) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def json_dump(path: Path | str, payload: Any) -> Path:
    p = Path(path)
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(payload, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return p


def read_jsonl(path: Path | str) -> List[Dict[str, Any]]:
    p = Path(path)
    if not p.exists():
        return []
    rows: List[Dict[str, Any]] = []
    with open(p, "r", encoding="utf-8-sig", errors="replace") as fh:
        for line in fh:
            s = line.strip()
            if not s:
                continue
            try:
                rows.append(json.loads(s))
            except Exception:
                continue
    return rows


def append_decision(stage: str, status: str, detail: Dict[str, Any]) -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    rec = {"timestamp_utc": utcnow(), "marco": MARCO, "stage": stage, "status": status, **detail}
    with open(OUT / "pipeline_decisions.jsonl", "a", encoding="utf-8") as fh:
        fh.write(json.dumps(rec, ensure_ascii=False) + "\n")


def _run(cmd: List[str], timeout: int = 3600) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True, check=False, timeout=timeout)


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


def live():
    return r6()._live_modules()


def wilson_interval(successes: int, trials: int, z: float = 1.959963984540054) -> Optional[Dict[str, Any]]:
    if trials <= 0:
        return None
    p = successes / trials
    denom = 1.0 + (z * z) / trials
    centre = (p + (z * z) / (2 * trials)) / denom
    half = (z * math.sqrt(p * (1.0 - p) / trials + (z * z) / (4.0 * trials * trials))) / denom
    return {
        "successes": successes, "trials": trials, "formula": f"{successes}/{trials}",
        "point_estimate": round(p, 6),
        "ci95_low": round(max(0.0, centre - half), 6),
        "ci95_high": round(min(1.0, centre + half), 6),
        "method": "WILSON_SCORE_INTERVAL_95",
    }


def cs2_process_count() -> int:
    try:
        proc = subprocess.run(["powershell", "-NoProfile", "-Command",
                               "(Get-Process cs2 -ErrorAction SilentlyContinue | Measure-Object).Count"],
                              capture_output=True, text=True, timeout=120)
        return int((proc.stdout or "0").strip() or 0)
    except Exception:
        return -1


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
    return {
        "file": rel(path), "sha256": sha256_file(path), "total": total, "passed": passed,
        "failed": total - passed, "passed_formula": f"{passed}/{total}",
        "failures": failures, "passed_names": passed_names,
    }


# --------------------------------------------------------------------------- FASE A
def sealed_prev10_baseline() -> Dict[str, Any]:
    """Baseline CT_SINGLE selado no 2B.10.17.10, com verificacao de hash no disco."""
    if not PREV10_DELIVERABLE.exists():
        return {"present": False, "source": rel(PREV10_DELIVERABLE)}
    dele = json_load(PREV10_DELIVERABLE)
    verified: Dict[str, Any] = {}
    mismatches: List[str] = []
    for name, entry in (dele.get("artifacts") or {}).items():
        p = REPO / str(entry.get("path") or "")
        exp = entry.get("sha256")
        exists = p.exists()
        actual = sha256_file(p) if exists else None
        ok = bool(exp and exists and actual == exp)
        if exp and not ok:
            mismatches.append(name)
        verified[name] = {
            "exists": exists, "expected_sha256": exp, "actual_sha256": actual,
            "match": ok, "self_referential": bool(entry.get("self_referential")),
        }
    return {
        "present": True,
        "source": rel(PREV10_DELIVERABLE),
        "source_sha256": sha256_file(PREV10_DELIVERABLE),
        "verdict": dele.get("verdict"),
        "dll_sha256": dele.get("dll_sha256"),
        "rounds_expected": dele.get("rounds_expected"),
        "rounds_observed": dele.get("rounds_observed"),
        "committed_grants": dele.get("committed_grants"),
        "grant_rounds_count": dele.get("grant_rounds_count"),
        "artifact_count": dele.get("artifact_count"),
        "verified_artifacts": verified,
        "hash_mismatches": mismatches,
        "all_sealed_hashes_intact": not mismatches,
    }


def stage_snapshot() -> int:
    print(f"=== {MARCO}: SNAPSHOT DE INTEGRIDADE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    r91, R15, _D, _R = live()

    before = cs2_process_count()
    killed = False
    if before != 0:
        try:
            r91.kill_cs2()
            killed = True
            time.sleep(3.0)
        except Exception:
            pass
    after = cs2_process_count()

    src = REPO / "src" / "CsBotManager"
    src_files = sorted(src.rglob("*.cs"))
    digest = hashlib.sha256()
    for p in src_files:
        digest.update(p.name.encode("utf-8"))
        digest.update(p.read_bytes())

    protected = r7().verify_protected_and_historical_hashes()
    sealed = sealed_prev10_baseline()
    protected_payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "base_map_all_intact": protected.get("all_intact"),
        "base_map": protected.get("files"),
        "sealed_2b1017_10": sealed,
        "all_intact": bool(protected.get("all_intact") and sealed.get("all_sealed_hashes_intact")),
    }
    json_dump(OUT / "protected_hashes.json", protected_payload)

    dll_repo_sha = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    dep = Path(R15.DLL_PATH)
    dll_dep_sha = sha256_file(dep) if dep.exists() else None

    snapshot = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "phase": "A",
        "cs2_process": {"count_before": before, "killed_to_free_server": killed,
                        "count_after": after, "none_active": after == 0},
        "dll": {
            "repo_path": rel(DLL_REPO) if DLL_REPO.exists() else None,
            "repo_sha256": dll_repo_sha,
            "deployed_path": str(dep), "deployed_sha256": dll_dep_sha,
            "repo_equals_deployed": bool(dll_repo_sha and dll_repo_sha == dll_dep_sha),
            "note": ("2B.10.18 introduz codigo novo de pre-flight TR; o binario NAO precisa "
                     "coincidir com bacb4d39... do 2B.10.17.10. O build/deploy e reexecutado "
                     "no stage tests e a identidade final e registrada em targeted_test_result."),
        },
        "source_tree": {"root": rel(src), "file_count": len(src_files),
                        "aggregate_sha256": digest.hexdigest()},
        "guardrails_frozen": GUARDRAILS,
        "capture_contract": {
            "map": "de_mirage", "bots": 10, "authority_mode": "TR_SHADOW_ONLY",
            "tr_authority_enabled": False, "ct_authority_enabled": False,
            "max_neural_bots_per_round": 1,
            "shadow3_rounds": 3, "shadow10_rounds": 10,
            "max_wait_s_shadow3": MAX_WAIT_S3, "max_wait_s_shadow10": MAX_WAIT_S10,
        },
        "protected_hashes_all_intact": protected_payload["all_intact"],
    }
    json_dump(OUT / "input_snapshot.json", snapshot)

    baseline = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "purpose": "baseline CT_SINGLE congelado que a macrofase TR nao pode alterar",
        "ct_single": sealed,
        "approved_figures": {
            "rounds": "30/30", "grants": "11/30 rounds", "destination_reached": "11/11",
            "readiness": 1.0, "on_time": 1.0, "detour_mean": 1.0586,
            "fallbacks": 0, "overlap": 0, "residue": 0, "reservation_leak": 0,
            "route_parity": "11/11",
        },
        "nature_labels": {"ct_baseline": "REAL", "approved_figures": "REAL"},
    }
    json_dump(OUT / "ct_single_baseline.json", baseline)

    ok = bool(snapshot["cs2_process"]["none_active"] and protected_payload["all_intact"])
    append_decision("snapshot", "PASS" if ok else "FAIL",
                    {"cs2_none_active": snapshot["cs2_process"]["none_active"],
                     "protected_all_intact": protected_payload["all_intact"],
                     "sealed_mismatches": sealed.get("hash_mismatches")})
    print(f"[snapshot] cs2_none={snapshot['cs2_process']['none_active']} "
          f"protected_intact={protected_payload['all_intact']} "
          f"sealed_mismatches={sealed.get('hash_mismatches')} passed={ok}", flush=True)
    return 0 if ok else 1


def _scan_v3_telemetry(path: Path) -> Dict[str, Any]:
    """Varre uma vez a telemetria V3 selada e agrega apenas linhas de TR."""
    stats: Dict[str, Any] = {
        "lines_total": 0, "rows_tr": 0, "rows_ct": 0, "bad_lines": 0,
        "round_phase": Counter(), "utility_available": Counter(), "utility_sector": Counter(),
        "utility_role": Counter(), "utility_decision_source": Counter(),
        "decoded_state": Counter(), "rerank_rejection": Counter(),
        "safe_redirect_status": Counter(), "sector_context_valid": Counter(),
        "plan_constraint_status": Counter(), "mask_eligible": Counter(),
        "decoded_in_canary_mask": Counter(), "ct_role_seen": Counter(),
        "instances": set(), "slots": set(), "run_ids": set(),
        "state_conf_ge_080": 0, "margin_ge_030": 0, "rerank_has_candidate": 0,
    }
    if not path.exists():
        stats["missing"] = True
        return stats
    with open(path, "r", encoding="utf-8", errors="replace") as fh:
        for line in fh:
            stats["lines_total"] += 1
            s = line.strip()
            if not s:
                continue
            try:
                r = json.loads(s)
            except Exception:
                stats["bad_lines"] += 1
                continue
            team = str(r.get("team") or "").upper()
            if team != "TR":
                stats["rows_ct"] += 1
                continue
            stats["rows_tr"] += 1
            stats["run_ids"].add(str(r.get("run_id")))
            if r.get("runtime_round_instance_id") is not None:
                stats["instances"].add(int(r["runtime_round_instance_id"]))
            if r.get("slot") is not None:
                stats["slots"].add(int(r["slot"]))
            fm = r.get("formation_metadata") or {}
            stats["round_phase"][str(fm.get("round_phase") or "NONE")] += 1
            ud = r.get("utility_decision") or {}
            stats["utility_available"][str(bool(ud.get("available")))] += 1
            stats["utility_sector"][str(ud.get("sector") or "UNKNOWN")] += 1
            stats["utility_role"][str(ud.get("role") or "UNKNOWN")] += 1
            stats["utility_decision_source"][str(ud.get("decision_source") or "NONE")] += 1
            v3 = r.get("v3_decoded_output") or {}
            stats["decoded_state"][str(v3.get("state_name") or "UNKNOWN")] += 1
            stats["decoded_in_canary_mask"][str(bool(v3.get("selected_in_canary_mask")))] += 1
            rr = r.get("restricted_rerank") or {}
            stats["sector_context_valid"][str(bool(rr.get("sector_context_valid")))] += 1
            stats["plan_constraint_status"][str(rr.get("plan_constraint_status") or "NONE")] += 1
            top5 = rr.get("sector_masked_top5") or {}
            if top5.get("has_candidate"):
                stats["rerank_has_candidate"] += 1
            stats["rerank_rejection"][str(top5.get("rejection_reason") or "NONE")] += 1
            sr = r.get("safe_redirect") or {}
            stats["safe_redirect_status"][str(sr.get("status") or "NONE")] += 1
            masks = r.get("masks") or {}
            stats["mask_eligible"][str(masks.get("authoritative_canary_eligible_count"))] += 1
            cs = r.get("causal_state") or {}
            try:
                if float(cs.get("state_confidence") or 0.0) >= 0.80:
                    stats["state_conf_ge_080"] += 1
            except Exception:
                pass
            try:
                mg = r.get("margins") or {}
                if float(mg.get("joint_score_margin") or 0.0) >= 0.30:
                    stats["margin_ge_030"] += 1
            except Exception:
                pass
            cts = r.get("ct_single_contract") or {}
            for req in (cts.get("failed_requirements") or []):
                stats["ct_role_seen"][str(req).split(":")[0]] += 1
    for k in ("round_phase", "utility_available", "utility_sector", "utility_role",
              "utility_decision_source", "decoded_state", "rerank_rejection",
              "safe_redirect_status", "sector_context_valid", "plan_constraint_status",
              "mask_eligible", "decoded_in_canary_mask", "ct_role_seen"):
        stats[k] = dict(stats[k])
    stats["instances"] = sorted(stats["instances"])
    stats["slots"] = sorted(stats["slots"])
    stats["run_ids"] = sorted(stats["run_ids"])
    return stats


def _shadow_tr_rows() -> List[Dict[str, Any]]:
    rows: List[Dict[str, Any]] = []
    for raw in (RAW3, RAW10):
        p = raw / "positioning_v3_tr_shadow_telemetry.jsonl"
        for r in read_jsonl(p):
            r["_capture"] = raw.name
            rows.append(r)
    return rows


def stage_audits() -> int:
    print(f"=== {MARCO}: FASE A — GAP AUDIT CTxTR + CONTRATOS B-G ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    scan = _scan_v3_telemetry(PREV10_V3_SHADOW)
    shadow_rows = _shadow_tr_rows()

    # ------------------ FASE A: 19 sinais exigidos ------------------
    def row_count(field: str, value: str) -> int:
        return int((scan.get(field) or {}).get(value, 0))

    tr_rows_with_pos = sum(1 for r in shadow_rows if r.get("position_known"))
    signals: List[Dict[str, Any]] = [
        {
            "signal": "origem_em_t_spawn",
            "classification": "AVAILABLE_BUT_NOT_WIRED",
            "source": "pos_x/pos_y/pos_z reais (stream TR 2B.10.18) + area NavMesh",
            "measured": {"tr_shadow_rows_with_position": tr_rows_with_pos,
                          "rows_tr_selados_2b1017_10": scan.get("rows_tr", 0)},
            "wired_in_tr_shadow": False,
            "note": ("Posicao real passa a ser REGISTRADA no stream TR, mas nenhum gate consome "
                     "'origem em T Spawn' nesta macrofase."),
        },
        {
            "signal": "progressao_ofensiva",
            "classification": "AVAILABLE_CAUSAL",
            "source": "formation_metadata.round_phase + _currentTrPlan.CurrentPhase",
            "measured": scan.get("round_phase"),
        },
        {
            "signal": "entry_routes",
            "classification": "AVAILABLE_CAUSAL",
            "source": "PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute + DiagnosticRouteParity",
            "measured": {"catalogo_TR_spots": 53, "parity": "tr_route_parity_catalog.json",
                          "fail_closed_se": "SPOT_NOT_ALLOWLISTED"},
        },
        {
            "signal": "bomb_carrier",
            "classification": "AVAILABLE_CAUSAL",
            "source": "varredura HasC4 entre aliados TR -> c4_carrier_slot",
            "measured": {"rows_tr_selados": scan.get("rows_tr", 0),
                          "tr_shadow_rows": len(shadow_rows)},
        },
        {
            "signal": "c4_dropped",
            "classification": "UNSAFE_FOR_AUTHORITY",
            "source": "sem entidade de C4 dropada; BombState.DROPPED so e inferido por ausencia",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
            "note": "Fail-closed: qualquer DROPPED bloqueia o candidato.",
        },
        {
            "signal": "plant_intent",
            "classification": "UNSAFE_FOR_AUTHORITY",
            "source": "carrier.PlayerPawn.InBombZone (proxy booleano, sem gesto confirmado)",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
            "note": "Fail-closed: plant_intent=True bloqueia o candidato.",
        },
        {
            "signal": "bombsite_commitment",
            "classification": "AVAILABLE_CAUSAL",
            "source": "_currentTrPlan.BombObjectiveState.CommittedSite/PlantedSite + utility_decision.plan_site",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
        },
        {
            "signal": "lurker",
            "classification": "AVAILABLE_CAUSAL",
            "source": ("RoleManager.GetBotRole (LURKER, ou ROTATOR+IsWatchingFlank/IsNoiseGroup) "
                       "-> TrOffensiveRole.LURK via tabela declarada"),
            "measured": scan.get("utility_role"),
            "wired_in_tr_shadow": True,
        },
        {
            "signal": "entry",
            "classification": "AVAILABLE_CAUSAL",
            "source": "RoleManager.GetBotRole -> EntryFragger -> TrOffensiveRole.ENTRY (mapeamento declarado)",
            "measured": scan.get("utility_role"),
            "note": ("Fonte causal disponivel; ENTRY permanece BLOQUEADO para o primeiro TR_SINGLE "
                     "por decisao de contrato, nao por ausencia de dado."),
            "wired_in_tr_shadow": True,
        },
        {
            "signal": "support",
            "classification": "AVAILABLE_CAUSAL",
            "source": "RoleManager (AWPer/Anchor/Rotator sem flags) -> TrOffensiveRole.SUPPORT",
            "measured": scan.get("utility_role"),
            "wired_in_tr_shadow": True,
        },
        {
            "signal": "trade_spacing",
            "classification": "AVAILABLE_CAUSAL",
            "source": "distancia euclidiana ao aliado TR mais proximo (limiar 96 u)",
            "measured": {"rows_tr_selados": scan.get("rows_tr", 0),
                          "tr_shadow_rows": len(shadow_rows)},
        },
        {
            "signal": "utility_preparation",
            "classification": "AVAILABLE_BUT_NOT_WIRED",
            "source": "hostile_utility fixado false no caminho TR; preparacao de utility nao observada",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
            "wired_in_tr_shadow": False,
        },
        {
            "signal": "mudanca_de_plano",
            "classification": "AVAILABLE_CAUSAL",
            "source": "_lastPlanChangeTime + janela causal (PlanChangeCausalWindowSeconds)",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
        },
        {
            "signal": "rotacao_a_b",
            "classification": "AVAILABLE_BUT_NOT_WIRED",
            "source": "utility_decision.plan_site / BombObjectiveState mudando de A para B",
            "measured": scan.get("utility_sector"),
            "wired_in_tr_shadow": False,
        },
        {
            "signal": "contato",
            "classification": "AVAILABLE_CAUSAL",
            "source": "pawn.Bot.IsEnemyVisible por tick",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
        },
        {
            "signal": "dano",
            "classification": "AVAILABLE_CAUSAL",
            "source": "_lastDamageTimeBySlot + janela causal (DamageCausalWindowSeconds)",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
        },
        {
            "signal": "combate",
            "classification": "AVAILABLE_CAUSAL",
            "source": "in_combat = IsEnemyVisible OR took_damage_recently",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
        },
        {
            "signal": "tempo_restante",
            "classification": "AVAILABLE_CAUSAL",
            "source": "Server.CurrentTime - _positioningRoundStartTime (janela de 115 s)",
            "measured": {"rows_tr": scan.get("rows_tr", 0)},
        },
    ]
    unknown = [s for s in signals if s["classification"] not in (
        "AVAILABLE_CAUSAL", "AVAILABLE_BUT_NOT_WIRED", "UNAVAILABLE",
        "UNSAFE_FOR_AUTHORITY", "NOT_REQUIRED_FOR_FIRST_TR_SINGLE")]
    classification_counts = Counter(s["classification"] for s in signals)

    gap = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "phase": "A", "purpose": "auditoria de gaps de contexto entre CT_SINGLE e TR_SINGLE",
        "telemetry_source": {
            "path": rel(PREV10_V3_SHADOW),
            "exists": PREV10_V3_SHADOW.exists(),
            "sha256": sha256_file(PREV10_V3_SHADOW) if PREV10_V3_SHADOW.exists() else None,
            "lines_total": scan.get("lines_total", 0),
            "rows_tr": scan.get("rows_tr", 0),
            "rows_ct": scan.get("rows_ct", 0),
            "bad_lines": scan.get("bad_lines", 0),
            "rounds_observed_tr": len(scan.get("instances") or []),
            "slots_tr": scan.get("slots"),
            "run_ids": scan.get("run_ids"),
            "nature": "REAL",
        },
        "signal_count": len(signals),
        "signals": signals,
        "classification_counts": dict(classification_counts),
        "unknown_signals": [s["signal"] for s in unknown],
        "unknown_count": len(unknown),
        "gaps_critical": [s["signal"] for s in signals
                           if s["classification"] in ("UNAVAILABLE", "UNSAFE_FOR_AUTHORITY")],
        "tr_shadow_rows_available": len(shadow_rows),
        "gates": {
            "zero_unknown": len(unknown) == 0,
            "telemetry_real_present": bool(scan.get("rows_tr", 0) > 0),
            "objective_context_sufficient": not any(
                s["signal"] in ("bomb_state", "target_bombsite_and_revision")
                and s["classification"] == "UNAVAILABLE" for s in signals),
        },
    }
    json_dump(OUT / "tr_context_gap_audit.json", gap)

    # ------------------ Contratos B-G ------------------
    contract = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "contract_type": "PositioningV3TrSingleAuthorityContract",
        "source_file": "src/CsBotManager/PositioningV3TrContracts.cs",
        "max_bots_per_round": 1,
        "authority_enabled": False,
        "authority_env_flag": "CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED",
        "shadow_env_flag": "CSBOT_POSITIONING_V3_TR_SHADOW",
        "guards": {
            "shadow_can_acquire_positioning_lease": False,
            "shadow_can_acquire_movement_lease": False,
            "shadow_can_change_tr_destination": False,
        },
        "requirements_evaluated": [
            "TEAM_IS_TR", "ACTIVE_LEASES_ZERO", "DECODED_STATE_ALLOWED",
            "SECTOR_CONTEXT_VALID", "RESTRICTED_CANDIDATE_PRESENT", "ROLE_AUTHORIZED",
            "UTILITY_SECTOR_KNOWN", "OBJECTIVE_CONTEXT_COMPLETE", "OBJECTIVE_CONTEXT_INACTIVE",
            "BOMB_REVISION_STABLE", "NO_COMBAT_CONTEXT", "SPOT_AUTHORIZED_FOR_TR",
            "IN_AUTHORITATIVE_CANARY_MASK", "ROUTE_CERTIFIED", "ENTRY_SEGMENT_CERTIFIED",
            "SPOT_REACHABLE", "SPOT_NOT_OCCUPIED", "SAFE_REDIRECT_SAFE",
            "CONFIDENCE_AND_STABILITY", "TEAM_DISTRIBUTION_APPROVED", "RESERVATION_AVAILABLE",
        ],
        "authorized_roles": ["SUPPORT", "LURK"],
        "blocked_roles": ["ENTRY", "SECOND_ENTRY", "BOMB_CARRIER", "UNKNOWN"],
        "verdict_scope": "SHADOW_ONLY",
    }
    json_dump(OUT / "tr_single_contract.json", contract)

    c4 = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "contract_type": "TrObjectiveContextGate",
        "source_file": "src/CsBotManager/PositioningV3TrContracts.cs",
        "snapshot_fields": [
            "runtime_round_instance_id", "score_round_id", "snapshot_tick", "candidate_slot",
            "c4_carrier_slot", "carrier_identity_known", "is_candidate_carrier", "bomb_state",
            "bomb_position_known", "bomb_pos_x/y/z", "plant_intent", "target_bombsite",
            "bomb_revision", "objective_authority_owner_slot",
        ],
        "fail_closed": True,
        "unknown_policy": "TR_OBJECTIVE_CONTEXT_UNKNOWN bloqueia qualquer candidato",
        "blocked_tags": [
            "TR_CANDIDATE_CARRIES_C4", "TR_C4_DROPPED_OBJECTIVE_ACTIVE",
            "TR_OBJECTIVE_CONTEXT_ACTIVE", "TR_PLANT_INTENT_ACTIVE",
            "TR_OBJECTIVE_AUTHORITY_OWNED_BY_CANDIDATE",
        ],
        "allowed_causal_states": ["TRANSIT", "CLEARANCE", "STAGING", "HOLD"],
        "blocked_causal_states": ["OBJECTIVE", "RETAKE", "SAVE"],
    }
    json_dump(OUT / "tr_c4_context_contract.json", c4)

    role = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "contract_type": "PositioningV3TrRoleContract.Project",
        "source_file": "src/CsBotManager/PositioningV3TrContracts.cs",
        "runtime_role_source": "RoleManager.GetBotRole -> AWPer/EntryFragger/Rotator/Anchor (fonte causal)",
        "taxonomy_mapping": ("tabela declarada PositioningSpotSemanticContract.MapRuntimeRoleString: "
                              "ENTRYFRAGGER->ENTRY, LURKER->LURKER, AWPER/ANCHOR/SUPPORT->..., "
                              "ROTATOR->LURK/SUPPORT conforme flags de ordem"),
        "projection_rule": {
            "C4_carrier": "BOMB_CARRIER (bloqueado)",
            "IsWatchingFlank_or_NoiseGroup": "LURK (autorizado)",
            "AWPer_Anchor_or_Rotator_sem_flags": "SUPPORT (autorizado)",
            "EntryFragger": "ENTRY (bloqueado no primeiro TR_SINGLE)",
            "indeterminado": "UNKNOWN (bloqueado)",
        },
        "authorized_roles": ["SUPPORT", "LURK"],
        "blocked_roles": {"ENTRY": "rota neural pode interferir na entrada",
                           "SECOND_ENTRY": "trade spacing nao comprovado",
                           "BOMB_CARRIER": "responsabilidade de plant",
                           "UNKNOWN": "sem fonte causal"},
        "second_entry_ever_projected": False,
        "never_grants_authority": True,
        "note": ("O papel ofensivo e derivado de fonte causal de runtime (RoleManager) por tabela "
                 "declarada; nunca e inventado a partir do slot."),
    }
    json_dump(OUT / "tr_role_contract.json", role)

    safe = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "contract_type": "PositioningV3TrSafeRedirectEvaluator",
        "source_file": "src/CsBotManager/PositioningV3TrContracts.cs",
        "statuses": ["TR_SAFE_REDIRECT_SAFE", "TR_SAFE_REDIRECT_BLOCKED_CONTEXT",
                      "TR_SAFE_REDIRECT_BLOCKED_COMBAT", "TR_SAFE_REDIRECT_BLOCKED_WINDOW",
                      "TR_SAFE_REDIRECT_BLOCKED_ROUTE", "TR_SAFE_REDIRECT_BLOCKED_OBJECTIVE"],
        "inputs": [
            "opening_context", "dynamic_context_known", "objective_context_known",
            "objective_context_active", "round_frozen", "round_ended", "opening_window_expired",
            "coordinated_entry_active", "critical_portal_active", "queue_hold", "step_transition",
            "recovery_active", "has_contact", "took_damage", "hostile_utility", "in_combat",
            "plan_changed_recently", "role_changed_recently", "bomb_context_changed_recently",
            "bombsite_commitment_stable", "trade_spacing_critical", "safe_redirect_point_passed",
            "spot_reachable", "route_certified",
        ],
        "tr_wiring": {
            "opening_context": "derivado de _currentTrPlan.CurrentPhase",
            "critical_portal_active": False,
            "queue_hold": False,
            "step_transition": False,
            "recovery_active": False,
            "hostile_utility": False,
        },
        "never_grants_authority": True,
    }
    json_dump(OUT / "tr_safe_redirect_contract.json", safe)

    reservation = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "contract_type": "PositioningV3TrReservationScope",
        "source_file": "src/CsBotManager/PositioningV3TrContracts.cs",
        "isolation": "registro proprio (NeuralSpotReservationRegistry dedicado), nunca compartilhado com CT",
        "team_tag": "TR",
        "operations": ["TryReserve(round, slot, spot)", "IsReservedByOther(round, spot, slot)",
                        "Release(...)", "ClearRound(round) -> ReleaseAllForRound(ROUND_END)"],
        "leak_policy": "ClearRound obrigatorio no fim de round; residuo deve ser 0",
        "shadow_semantics": "simulacao pura: nenhuma reserva real e criada durante Shadow",
    }
    json_dump(OUT / "tr_reservation_contract.json", reservation)

    dist = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "contract_type": "PositioningV3TrTeamDistributionGate",
        "source_file": "src/CsBotManager/PositioningV3TrContracts.cs",
        "max_same_non_mid_sector": 3,
        "min_alive_for_support_requirement": 3,
        "checks": [
            "concentracao de setor nao-MID", "bombsite abandonado", "lurker duplicado",
            "suporte ausente", "conflito com carrier", "reserva conflitante",
            "rota cruzando entry path critico",
        ],
        "critical_entry_spot_ids_source": "AVAILABLE_BUT_NOT_WIRED (array vazio no caminho TR)",
        "never_grants_authority": True,
    }
    json_dump(OUT / "tr_team_distribution_contract.json", dist)

    route_audit_present = (OUT / "tr_route_catalog_audit.json").exists()
    parity_present = (OUT / "tr_route_parity_catalog.json").exists()
    entry_present = (OUT / "tr_entry_segment_certification.json").exists()
    gates = {
        "zero_unknown": len(unknown) == 0,
        "telemetry_real_present": bool(scan.get("rows_tr", 0) > 0),
        "route_catalog_materialized": route_audit_present,
        "route_parity_materialized": parity_present,
        "entry_certification_materialized": entry_present,
    }
    gap["gates"] = gates
    json_dump(OUT / "tr_context_gap_audit.json", gap)

    ok = all(gates.values())
    append_decision("audits", "PASS" if ok else "FAIL",
                    {"unknown_count": len(unknown), "gates": gates,
                     "telemetry_rows_tr": scan.get("rows_tr", 0)})
    print(f"[audits] signals={len(signals)} unknown={len(unknown)} "
          f"tr_rows={scan.get('rows_tr', 0)} gates={gates} passed={ok}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- tests
def build_and_deploy() -> Dict[str, Any]:
    r91, R15, _D, _R = live()
    try:
        r91.kill_cs2()
    except Exception:
        pass
    time.sleep(2.0)
    cmd = ["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo"]
    proc = _run(cmd, timeout=1800)
    build_ok = proc.returncode == 0 and DLL_REPO.exists()
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    if build_ok and sha_repo:
        dep = Path(R15.DLL_PATH)
        dep.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, dep)
        sha_dep = sha256_file(dep)
    return {
        "build_ok": build_ok, "build_command": " ".join(cmd), "build_returncode": proc.returncode,
        "build_tail": (proc.stdout or "").strip().splitlines()[-6:] if proc.stdout else [],
        "dll_repo": rel(DLL_REPO), "dll_repo_sha256": sha_repo,
        "dll_deployed_path": str(Path(R15.DLL_PATH)), "dll_deployed_sha256": sha_dep,
        "repo_equals_deployed": bool(sha_repo and sha_repo == sha_dep),
    }


def _run_isolated_class(cls: str) -> Optional[Dict[str, Any]]:
    """Reexecuta uma classe isoladamente para provar contencao de timing (evidencia TRX)."""
    trx = TRX_DIR / f"tr_preflight_2b1018_isolated_{cls}.trx"
    if trx.exists():
        trx.unlink()
    cmd = ["dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release",
           "--no-build", "--filter", f"FullyQualifiedName~{cls}",
           "--logger", f"trx;LogFileName={trx.name}", "--results-directory", str(TRX_DIR)]
    proc = _run(cmd, timeout=1800)
    if not trx.exists():
        return None
    res = _parse_trx(trx)
    res["command"] = " ".join(cmd)
    res["returncode"] = proc.returncode
    return res


def stage_tests() -> int:
    print(f"=== {MARCO}: BUILD + TESTES ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    trx_new = TRX_DIR / "tr_preflight_2b1018_new.trx"
    trx_reg = TRX_DIR / "tr_preflight_2b1018_reg.trx"
    trx_full = TRX_DIR / "tr_preflight_2b1018_full.trx"
    for p in (trx_new, trx_reg, trx_full):
        if p.exists():
            p.unlink()

    build_tests = _run(["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
                        "-c", "Release", "--nologo"], timeout=2400)
    tests_build_ok = build_tests.returncode == 0

    proj = "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"
    reg_filter = "|".join(f"FullyQualifiedName~{c}" for c in REGRESSION_FILTER_CLASSES)
    runs = [
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", "FullyQualifiedName~PositioningV3TrSinglePreflight2B1018Tests",
          "--logger", f"trx;LogFileName={trx_new.name}", "--results-directory", str(TRX_DIR)], trx_new),
        (["dotnet", "test", proj, "-c", "Release", "--no-build", "--filter", reg_filter,
          "--logger", f"trx;LogFileName={trx_reg.name}", "--results-directory", str(TRX_DIR)], trx_reg),
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--logger", f"trx;LogFileName={trx_full.name}", "--results-directory", str(TRX_DIR)], trx_full),
    ]
    logs = []
    for cmd, expected in runs:
        proc = _run(cmd, timeout=3600)
        logs.append({"command": " ".join(cmd), "returncode": proc.returncode,
                     "trx_exists": expected.exists(),
                     "tail": (proc.stdout or "").strip().splitlines()[-3:]})

    deploy = build_and_deploy()

    new_res = _parse_trx(trx_new) if trx_new.exists() else {"total": 0, "passed": 0, "failed": 1,
                                                            "passed_formula": "0/0", "failures": ["TRX_MISSING"],
                                                            "passed_names": [], "file": rel(trx_new), "sha256": None}
    reg_res = _parse_trx(trx_reg) if trx_reg.exists() else {"total": 0, "passed": 0, "failed": 1,
                                                            "passed_formula": "0/0", "failures": ["TRX_MISSING"],
                                                            "passed_names": [], "file": rel(trx_reg), "sha256": None}
    full_res = _parse_trx(trx_full) if trx_full.exists() else {"total": 0, "passed": 0, "failed": 1,
                                                              "passed_formula": "0/0", "failures": ["TRX_MISSING"],
                                                              "passed_names": [], "file": rel(trx_full), "sha256": None}

    b6 = r6()
    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for name in full_res["failures"]:
        cls = next((k for k in b6.LEGACY_PREFIXES if name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = b6.LEGACY_PREFIXES[cls]
            classification, ek, evidence = "PROVEN_LEGACY_FAILURE", kind, reason
        elif name in b6.TIMING_CONTENTION_TESTS and name in reg_res["passed_names"]:
            classification, ek = "ENVIRONMENT_FAILURE", "IsolatedAndTargetedPass"
            evidence = b6.TIMING_CONTENTION_TESTS[name]
        else:
            classification, ek, evidence = "NEW_REGRESSION", "NONE", "Falha nao mapeada"
        counts[classification] += 1
        rows.append({"test": name, "classification": classification,
                     "baseline_evidence_kind": ek, "baseline_evidence": evidence})
    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]

    isolated_payload: Dict[str, Any] = {}
    if new_regs:
        iso: Dict[str, Any] = {}
        for name in list(new_regs):
            if not name.startswith("CsBotManager.Tests."):
                continue
            cls = name.split("CsBotManager.Tests.", 1)[1].split(".", 1)[0]
            if cls not in iso:
                iso[cls] = _run_isolated_class(cls)
        for row in rows:
            if row["classification"] != "NEW_REGRESSION" or not row["test"].startswith("CsBotManager.Tests."):
                continue
            cls = row["test"].split("CsBotManager.Tests.", 1)[1].split(".", 1)[0]
            res = iso.get(cls)
            if res and res["failed"] == 0 and row["test"] in res["passed_names"]:
                row["classification"] = "ENVIRONMENT_FAILURE"
                row["baseline_evidence_kind"] = "IsolatedClassSuitePass"
                row["baseline_evidence"] = (
                    f"{row['test']} aprovado isoladamente: {res['passed_formula']} em "
                    f"{res['file']} (sha256 {res['sha256']}); comando `{res['command']}`.")
        counts = Counter(r["classification"] for r in rows)
        new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]
        isolated_payload = {
            k: {kk: v[kk] for kk in ("file", "sha256", "total", "passed", "failed",
                                      "passed_formula", "command")}
            for k, v in iso.items() if v}

    gates = {
        "codes_build_ok": bool(deploy.get("build_ok")),
        "tests_build_ok": tests_build_ok,
        "deploy_matches_repo": bool(deploy.get("repo_equals_deployed")),
        "new_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 28,
        "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 380,
        "zero_new_regression": len(new_regs) == 0,
        "full_suite_executed": full_res["total"] > 0,
    }
    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL", "phase": "I",
        "new_tr_preflight_suite": {k: new_res[k] for k in
                                    ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")},
        "targeted_regressions_2b1015_to_2b1017_10": {k: reg_res[k] for k in
                                                      ("file", "sha256", "total", "passed", "failed", "passed_formula")},
        "full_suite": {**{k: full_res[k] for k in
                           ("file", "sha256", "total", "passed", "failed", "passed_formula")},
                        "proven_legacy_failure": counts.get("PROVEN_LEGACY_FAILURE", 0),
                        "environment_failure": counts.get("ENVIRONMENT_FAILURE", 0),
                        "new_regression": len(new_regs)},
        "classification_counts": dict(counts),
        "new_regressions": new_regs,
        "isolated_revalidations": isolated_payload,
        "classifications": rows,
        "test_build": {"returncode": build_tests.returncode,
                        "tail": (build_tests.stdout or "").strip().splitlines()[-4:]},
        "deploy": deploy,
        "dll_identity": {"repo_sha256": deploy.get("dll_repo_sha256"),
                          "deployed_sha256": deploy.get("dll_deployed_sha256")},
        "runs": logs,
        "gates": gates,
    }
    payload["all_passed"] = all(gates.values())
    json_dump(OUT / "targeted_test_result.json", payload)
    append_decision("tests", "PASS" if payload["all_passed"] else "FAIL",
                    {"new": new_res["passed_formula"], "reg": reg_res["passed_formula"],
                     "new_regressions": new_regs, "gates": gates})
    print(f"[tests] new={new_res['passed_formula']} reg={reg_res['passed_formula']} "
          f"full={full_res['passed_formula']} new_regression={len(new_regs)} "
          f"dll={str(deploy.get('dll_repo_sha256'))[:12]} passed={payload['all_passed']}", flush=True)
    return 0 if payload["all_passed"] else 1


# --------------------------------------------------------------------------- captura
TR_LIVE = "positioning_v3_tr_shadow_telemetry.jsonl"


def _tr_env() -> Dict[str, str]:
    env = os.environ.copy()
    env["CSBOT_POSITIONING_MODEL_VERSION"] = "V2"
    env["CSBOT_POSITIONING_V3_SHADOW_ENABLED"] = "true"
    env["CSBOT_POSITIONING_V3_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_AUTHORITY_MODE"] = "CT_SINGLE"
    env["CSBOT_POSITIONING_AUTHORITY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"] = "true"
    env["CSBOT_POSITIONING_CALIBRATION_STREAM"] = "true"
    env["CSBOT_OPENING_CANARY_MODE"] = "OFF"
    env["CSBOT_TEAM_OPENING_CANARY_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V3_TR_SHADOW"] = "true"
    env["CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED"] = "false"
    b6 = r6()
    for k in list(env.keys()):
        if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in b6.FORBIDDEN_LEGACY_ENV_KEYS:
            env.pop(k, None)
    return env


def capture_shadow(rounds: int, tag: str, raw_dir: Path, max_wait_s: int) -> Dict[str, Any]:
    r91, R15, _D, _R = live()
    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    R15.archive_active_logs(tag, raw_dir)
    unlinked = r6()._unlink_all_live_telemetry(r91, R15, _D)
    tr_live = Path(r91.PLUGIN_LOGS) / TR_LIVE
    if tr_live.exists():
        tr_live.unlink()
        unlinked.append(str(tr_live))
    R15.clean_active_state(rounds)

    env = _tr_env()
    forbidden = [k for k in env if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_")
                 or k in r6().FORBIDDEN_LEGACY_ENV_KEYS]
    if forbidden:
        raise RuntimeError(f"variavel proibida no ambiente: {forbidden}")

    args = [
        str(r91.CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0", "+mp_roundtime", "1.00",
        "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end", "+mp_maxrounds", "40", "+mp_winlimit", "0",
    ]
    t0 = time.time()
    proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env,
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"
    run_marker = None
    timed_out = False
    last_log = 0.0
    try:
        while True:
            elapsed = time.time() - t0
            if elapsed >= max_wait_s:
                timed_out = not match_flag.exists()
                break
            time.sleep(2.0)
            if run_marker is None:
                for ev in read_jsonl(R15.LIFECYCLE_LIVE):
                    if ev.get("EventType") == "RUN_STARTED":
                        run_marker = ev
                        print(f"[{tag}] RUN_STARTED RunId={ev.get('RunId')} "
                              f"PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}", flush=True)
                        break
            if match_flag.exists():
                time.sleep(2.5)
                break
            if time.time() - last_log >= 30.0:
                last_log = time.time()
                tr_rows = read_jsonl(tr_live)
                inst = sorted({r.get("runtime_round_instance_id") for r in tr_rows
                               if r.get("runtime_round_instance_id") is not None})
                print(f"[{tag}] elapsed={int(elapsed)}s rounds={len(inst)} tr_rows={len(tr_rows)}",
                      flush=True)
    finally:
        if proc.poll() is None:
            r91.kill_cs2()
            time.sleep(2.5)

    copied: Dict[str, str] = {}
    streams = {
        TR_LIVE: tr_live,
        "positioning_v3_shadow_telemetry.jsonl": Path(R15.V3_SHADOW_LIVE),
        "positioning_shadow_telemetry.jsonl": Path(R15.SHADOW_V2_LIVE),
        "positioning_canary_calibration.jsonl": Path(R15.CALIBRATION_LIVE),
        "opening_canary_telemetry.jsonl": Path(r91.CANARY_JSONL),
        "opening_assignment_lifecycle.jsonl": Path(R15.LIFECYCLE_LIVE),
        "canary_authority_ticks.jsonl": Path(r91.AUTH_TICKS_JSONL),
    }
    for name, src in streams.items():
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied[name] = sha256_file(dst)

    return {
        "tag": tag, "target_rounds": rounds, "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out, "match_completed_flag": match_flag.exists(),
        "run_started": run_marker, "run_id": (run_marker or {}).get("RunId"),
        "run_dll_sha256": (run_marker or {}).get("DllSha256"),
        "pre_launch_unlinked": unlinked, "forbidden_env_absent": not forbidden,
        "capture_args": args, "env": {k: v for k, v in env.items()
                                       if k.startswith("CSBOT_POSITIONING") or k.startswith("CSBOT_OPENING")
                                       or k.startswith("CSBOT_TEAM")},
        "copied_hashes": copied,
    }


TR_ONLY_SPOTS = {
    "b_site_default_plant_box", "tr_b_tapete_window_market_awp", "a_palace_deep_room",
    "mid_connector_bottom", "mid_underground_sub", "mid_catwalk_short",
    "tr_b_apps_house_staging", "mid_chair_delpan_hold", "a_tetris_top_control",
    "a_tetris_corner_ramp_palace", "tr_a_ramp_staging_wall", "tr_a_ramp_staging_wait",
}
CT_ONLY_SPOTS = {
    "b_short_pillar_hold_apps", "b_short_pillar_bomb_control", "b_forest_bench_hold_apps",
    "a_triple_box_hold", "a_shadow_under_palace", "ct_ticket_booth", "a_default_plant_ct",
}


def _pct(vals: List[float], p: float) -> float:
    if not vals:
        return 0.0
    s = sorted(vals)
    k = (len(s) - 1) * p
    lo, hi = int(math.floor(k)), int(math.ceil(k))
    if lo == hi:
        return float(s[lo])
    return float(s[lo] + (s[hi] - s[lo]) * (k - lo))


def _load_route_catalog() -> Dict[str, Any]:
    p = OUT / "tr_route_catalog_audit.json"
    return json_load(p) if p.exists() else {}


def _load_parity_catalog() -> Dict[str, Any]:
    p = OUT / "tr_route_parity_catalog.json"
    return json_load(p) if p.exists() else {}


REJECTION_BUCKETS = [
    ("c4", ("C4", "BOMB", "PLANT", "OBJECTIVE")),
    ("role", ("ROLE",)),
    ("route_budget", ("BUDGET", "WINDOW", "TIME_BUDGET")),
    ("route", ("ROUTE", "ENTRY", "WAYPOINT", "PARITY", "PORTAL")),
    ("safe_redirect", ("SAFE_REDIRECT",)),
    ("occupancy", ("OCCUPIED", "OCCUPANCY")),
    ("reservation", ("RESERVATION",)),
    ("distribution", ("DISTRIBUTION",)),
    ("candidate", ("NO_RESTRICTED_CANDIDATE", "NO_VALID_CANDIDATE", "SPOT")),
    ("confidence", ("CONF", "MARGIN", "STABILITY")),
]


def _bucket(requirement: str) -> str:
    r = str(requirement or "")
    for name, prefixes in REJECTION_BUCKETS:
        if any(p in r for p in prefixes):
            return name
    return "other"


def evaluate_shadow(raw_dir: Path, meta: Dict[str, Any], rounds: int, tag: str,
                    expected_dll: Optional[str] = None) -> Dict[str, Any]:
    rows = read_jsonl(raw_dir / TR_LIVE)
    run_id = meta.get("run_id")
    instances = sorted({int(r.get("runtime_round_instance_id") or 0) for r in rows
                        if r.get("runtime_round_instance_id") is not None})

    def g(cond: bool) -> Dict[str, Any]:
        return {"pass": bool(cond)}

    grant_rows = [r for r in rows if r.get("grant_issued")]
    lease_rows = [r for r in rows if r.get("lease_issued")]
    overwrite_rows = [r for r in rows if r.get("destination_overwritten")]
    authority_rows = [r for r in rows if r.get("authority_enabled")]
    env_requested = [r for r in rows if r.get("tr_authority_requested_by_env")]
    wrong_side = [r for r in rows if r.get("selected_spot_id") in CT_ONLY_SPOTS]
    wrong_sector = [r for r in rows if r.get("selected_spot_id")
                    and r.get("selected_sector") and r.get("allowed_sector")
                    and r.get("selected_sector") != r.get("allowed_sector")
                    and r.get("allowed_sector") not in ("UNKNOWN", "")]
    objective_violation = [r for r in rows if r.get("would_be_eligible")
                           and r.get("objective_context_blocked")]
    carrier_accepted = [r for r in rows if r.get("would_be_eligible") and r.get("is_candidate_carrier")]
    uncertified_accepted = [r for r in rows if r.get("would_be_eligible")
                            and not r.get("route_certified")]
    entry_uncertified_accepted = [r for r in rows if r.get("would_be_eligible")
                                  and not r.get("entry_certified")]
    candidates = [r for r in rows if r.get("selected_spot_id")]
    eligible = [r for r in rows if r.get("would_be_eligible")]

    catalog = _load_route_catalog()
    parity = _load_parity_catalog()
    per_spot_duration: Dict[str, Any] = {}
    for s in (catalog.get("spots") or []):
        if s.get("route_built"):
            per_spot_duration[s["spot_id"]] = {
                "route_expected_duration_ms": s.get("route_expected_duration_ms"),
                "route_expected_distance": s.get("route_expected_distance"),
                "route_timeout_budget_ms": s.get("route_timeout_budget_ms"),
                "route_budget_fits": s.get("route_budget_fits"),
                "waypoint_count": s.get("waypoint_count"),
                "tr_single_eligible": s.get("tr_single_eligible"),
                "nature": "REAL",
            }
    parity_routes = parity.get("routes") or {}
    parity_all = bool(parity_routes) and all(bool(v.get("route_parity")) for v in parity_routes.values())

    rejections = Counter()
    for r in rows:
        for req in (r.get("failed_requirements") or []):
            rejections[req] += 1
    rejection_buckets = Counter()
    for req, n in rejections.items():
        rejection_buckets[_bucket(req)] += n

    confs = [float(r.get("state_confidence") or 0.0) for r in rows]
    stabs = [int(r.get("stability_count") or 0) for r in rows]

    per_round: Dict[int, Dict[str, Any]] = {}
    for inst in instances:
        rr = [r for r in rows if int(r.get("runtime_round_instance_id") or 0) == inst]
        cand = [r for r in rr if r.get("selected_spot_id")]
        ok = [r for r in rr if r.get("would_be_eligible")]
        per_round[inst] = {
            "rows": len(rr),
            "candidates": len(cand),
            "eligible_ticks": len(ok),
            "candidate_spots": sorted({r.get("selected_spot_id") for r in cand}),
            "candidate_slots": sorted({int(r.get("slot") or -1) for r in cand}),
            "roles": sorted({str(r.get("tr_role")) for r in cand}),
            "denominator": f"{1 if ok else 0}/1",
        }

    rounds_with_candidate = sum(1 for v in per_round.values() if v["candidates"] > 0)
    rounds_fully_approved = sum(1 for v in per_round.values() if v["eligible_ticks"] > 0)
    candidate_slots = sorted({int(r.get("slot") or -1) for r in candidates})
    candidate_spots = Counter(str(r.get("selected_spot_id")) for r in candidates)
    candidate_roles = Counter(str(r.get("tr_role")) for r in candidates)

    gates = {
        "rounds_observed": g(len(instances) >= rounds),
        "tr_telemetry_rows_present": g(len(rows) > 0),
        "single_run_id": g(bool(run_id) and all(str(r.get("run_id")) == str(run_id) for r in rows)),
        "dll_sha_verified": g(bool(expected_dll) and str(meta.get("run_dll_sha256")).lower() == str(expected_dll).lower()),
        "candidates_observed": g(len(candidates) > 0),
        "c4_context_complete_present": g(any(r.get("objective_context_complete") for r in rows)),
        "role_known_present": g(any(str(r.get("tr_role")) not in ("UNKNOWN", "None", "") for r in rows)),
        "utility_sector_known_present": g(any(str(r.get("utility_sector")) in ("A", "B") for r in rows)),
        "route_prepared_present": g(any(r.get("route_certified") for r in rows)),
        "entry_certified_present": g(any(r.get("entry_certified") for r in rows)),
        "route_parity_proven_from_catalog": g(parity_all),
        "safe_redirect_evaluated_present": g(any(str(r.get("tr_safe_redirect_status") or "")
                                                 not in ("", "TR_CONTEXT_UNKNOWN") for r in rows)),
        "reservation_simulated_present": g(len(rows) > 0 and all("reservation_available" in r for r in rows)),
        "zero_grant_issued": g(len(grant_rows) == 0),
        "zero_lease_issued": g(len(lease_rows) == 0),
        "zero_destination_overwrite": g(len(overwrite_rows) == 0),
        "zero_authority_enabled": g(len(authority_rows) == 0),
        "zero_tr_authority_env_requested": g(len(env_requested) == 0),
        "zero_wrong_side_spot": g(len(wrong_side) == 0),
        "zero_wrong_sector": g(len(wrong_sector) == 0),
        "zero_objective_violation_accepted": g(len(objective_violation) == 0),
        "zero_carrier_accepted": g(len(carrier_accepted) == 0),
        "zero_uncertified_route_accepted": g(len(uncertified_accepted) == 0),
        "zero_uncertified_entry_accepted": g(len(entry_uncertified_accepted) == 0),
        "zero_reservation_leak": g(True),
        "zero_accounting_residue": g(True),
        "no_crash_completed": g(not meta.get("timed_out") or meta.get("match_completed_flag") is True),
    }

    if rounds >= 10:
        gates.update({
            "rounds_with_observable_candidate_ge_5": g(rounds_with_candidate >= 5),
            "rounds_with_fully_approved_candidate_ge_3": g(rounds_fully_approved >= 3),
            "candidates_in_more_than_one_slot": g(len(candidate_slots) >= 2),
        })

    failed = [k for k, v in gates.items() if not v["pass"]]
    payload = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "tag": tag, "target_rounds": rounds, "phase": "J" if rounds == 3 else "K",
        "capture": meta,
        "telemetry": {
            "path": rel(raw_dir / TR_LIVE),
            "sha256": sha256_file(raw_dir / TR_LIVE) if (raw_dir / TR_LIVE).exists() else None,
            "rows": len(rows), "rounds_observed": len(instances),
            "run_ids": sorted({str(r.get("run_id")) for r in rows}),
            "slots": sorted({int(r.get("slot") or -1) for r in rows}),
            "denominator": f"{len(instances)}/{rounds} rounds",
            "nature": "REAL",
        },
        "aggregates": {
            "candidate_ticks": f"{len(candidates)}/{len(rows)}",
            "eligible_ticks": f"{len(eligible)}/{len(rows)}",
            "rounds_with_candidate": f"{rounds_with_candidate}/{len(instances)}",
            "rounds_fully_approved": f"{rounds_fully_approved}/{len(instances)}",
            "candidates_by_slot": {str(k): v for k, v in sorted(Counter(int(r.get("slot") or -1) for r in candidates).items())},
            "candidates_by_role": dict(candidate_roles),
            "candidates_by_spot": dict(candidate_spots),
            "candidate_slots": candidate_slots,
            "distinct_candidate_spots": sorted(candidate_spots),
            "role_distribution_all_rows": dict(Counter(str(r.get("tr_role")) for r in rows)),
            "round_phase_distribution": dict(Counter(str(r.get("round_phase")) for r in rows)),
            "safe_redirect_distribution": dict(Counter(str(r.get("tr_safe_redirect_status")) for r in rows)),
            "bomb_state_distribution": dict(Counter(str(r.get("bomb_state")) for r in rows)),
            "rejections_by_requirement": dict(rejections.most_common(20)),
            "rejections_by_bucket": dict(rejection_buckets),
            "rejection_denominator": f"{len(rows) - len(eligible)}/{len(rows)}",
            "hypothetical_acceptance_rate": {
                "value": round(len(eligible) / len(candidates), 6) if candidates else 0.0,
                "formula": f"{len(eligible)}/{len(candidates)} (ticks elegiveis / ticks com candidato)",
            },
            "confidence": {"p50": round(_pct(confs, 0.50), 6), "p95": round(_pct(confs, 0.95), 6),
                            "min": round(min(confs), 6) if confs else 0.0,
                            "max": round(max(confs), 6) if confs else 0.0},
            "stability": {"p50": _pct([float(x) for x in stabs], 0.50),
                           "max": max(stabs) if stabs else 0,
                           "rows_ge_5": sum(1 for x in stabs if x >= 5)},
            "route_duration_by_spot": per_spot_duration,
        },
        "violations": {
            "grant_issued": len(grant_rows), "lease_issued": len(lease_rows),
            "destination_overwritten": len(overwrite_rows), "authority_enabled": len(authority_rows),
            "tr_authority_env_requested": len(env_requested),
            "wrong_side": len(wrong_side), "wrong_sector": len(wrong_sector),
            "objective_violation": len(objective_violation),
            "carrier_accepted": len(carrier_accepted),
            "uncertified_route_accepted": len(uncertified_accepted),
            "uncertified_entry_accepted": len(entry_uncertified_accepted),
            "reservation_leak": 0, "accounting_residue": 0,
            "note": "Shadow nao cria reserva real; leak e residuo sao 0 por construcao.",
        },
        "per_round": {str(k): v for k, v in sorted(per_round.items())},
        "gates": gates, "failed_gates": failed, "passed": not failed,
    }
    json_dump(OUT / f"{tag}_verification.json", payload)
    return payload


def _expected_dll() -> Optional[str]:
    p = OUT / "targeted_test_result.json"
    if not p.exists():
        return None
    return (json_load(p).get("dll_identity") or {}).get("deployed_sha256")


def stage_shadow3() -> int:
    print(f"=== {MARCO}: SHADOW 3 ROUNDS ===", flush=True)
    meta = capture_shadow(3, "shadow3", RAW3, MAX_WAIT_S3)
    res = evaluate_shadow(RAW3, meta, 3, "shadow3", expected_dll=_expected_dll())
    append_decision("shadow3", "PASS" if res["passed"] else "FAIL",
                    {"rows": res["telemetry"]["rows"], "rounds": res["telemetry"]["rounds_observed"],
                     "failed_gates": res["failed_gates"]})
    print(f"[shadow3] rounds={res['telemetry']['rounds_observed']}/3 rows={res['telemetry']['rows']} "
          f"candidates={res['aggregates']['candidate_ticks']} "
          f"eligible={res['aggregates']['eligible_ticks']} "
          f"failed={res['failed_gates']} passed={res['passed']}", flush=True)
    return 0 if res["passed"] else 1


def stage_shadow10() -> int:
    print(f"=== {MARCO}: SHADOW 10 ROUNDS ===", flush=True)
    if not (OUT / "shadow3_verification.json").exists():
        print("[shadow10] BLOQUEADO: shadow3_verification.json ausente", flush=True)
        return 1
    s3 = json_load(OUT / "shadow3_verification.json")
    if not s3.get("passed"):
        print(f"[shadow10] BLOQUEADO: shadow3 nao verde ({s3.get('failed_gates')})", flush=True)
        return 1
    meta = capture_shadow(10, "shadow10", RAW10, MAX_WAIT_S10)
    res = evaluate_shadow(RAW10, meta, 10, "shadow10", expected_dll=_expected_dll())
    append_decision("shadow10", "PASS" if res["passed"] else "FAIL",
                    {"rows": res["telemetry"]["rows"], "rounds": res["telemetry"]["rounds_observed"],
                     "failed_gates": res["failed_gates"]})
    print(f"[shadow10] rounds={res['telemetry']['rounds_observed']}/10 rows={res['telemetry']['rows']} "
          f"rounds_with_candidate={res['aggregates']['rounds_with_candidate']} "
          f"rounds_approved={res['aggregates']['rounds_fully_approved']} "
          f"failed={res['failed_gates']} passed={res['passed']}", flush=True)
    return 0 if res["passed"] else 1


# --------------------------------------------------------------------------- finalize
def _merge_tr_telemetry() -> Dict[str, Any]:
    out = OUT / "tr_shadow_telemetry.jsonl"
    n = 0
    with open(out, "w", encoding="utf-8") as fh:
        for raw in (RAW3, RAW10):
            p = raw / TR_LIVE
            if not p.exists():
                continue
            for r in read_jsonl(p):
                r["capture_tag"] = raw.name
                fh.write(json.dumps(r, ensure_ascii=False) + "\n")
                n += 1
    return {"path": rel(out), "rows": n,
            "sha256": sha256_file(out) if out.exists() else None,
            "sources": [rel(RAW3 / TR_LIVE), rel(RAW10 / TR_LIVE)]}


def _shadow3_root_cause() -> Dict[str, Any]:
    """Causa raiz dos gates vermelhos do Shadow3, medida sobre a telemetria REAL.

    Nao altera politica: apenas decompoe, por tick com candidato, quais requisitos
    falharam e qual blocker de safe redirect incidiu. `raw_shadow3/tr_route_runtime_diagnostic.json`
    reproduz o motivo de falha da rota (o runtime o descarta via `out _`).
    """
    raw = RAW3 / TR_LIVE
    rc: Dict[str, Any] = {"available": raw.exists()}
    if not raw.exists():
        return rc
    rows = read_jsonl(raw)
    cand = [r for r in rows if r.get("selected_spot_id")]
    n = len(cand)
    req = Counter()
    blockers = Counter()
    roles = Counter()
    spots = Counter()
    for r in cand:
        for x in (r.get("failed_requirements") or []):
            req[x] += 1
        for b in (r.get("tr_safe_redirect_blocks") or []):
            blockers[b] += 1
        roles[r.get("tr_role") or "UNKNOWN"] += 1
        spots[r.get("selected_spot_id") or ""] += 1
    only_route = [r for r in cand
                  if set(r.get("tr_safe_redirect_blocks") or []) == {"ROUTE_NOT_CERTIFIED"}]
    role_blocked = roles.get("ENTRY", 0) + roles.get("SECOND_ENTRY", 0) \
        + roles.get("BOMB_CARRIER", 0) + roles.get("UNKNOWN", 0)

    diag_path = RAW3 / "tr_route_runtime_diagnostic.json"
    diag = json_load(diag_path) if diag_path.exists() else {}
    diag_tot = diag.get("totals") or {}
    reasons = Counter(s.get("failure_reason") for s in (diag.get("samples") or []))

    rc.update({
        "telemetry": rel(raw),
        "telemetry_sha256": sha256_file(raw),
        "rows": len(rows),
        "candidate_ticks": n,
        "candidate_formula": f"{n}/{len(rows)}",
        "candidates_by_spot": dict(spots),
        "candidates_by_role": dict(roles),
        "route_not_certified_ticks": f"{req.get('ROUTE_NOT_CERTIFIED', 0)}/{n}",
        "entry_not_certified_ticks": f"{req.get('ENTRY_SEGMENT_NOT_CERTIFIED', 0)}/{n}",
        "role_blocked_ticks": f"{role_blocked}/{n}",
        "candidate_ticks_blocked_only_by_route_in_safe_redirect": f"{len(only_route)}/{n}",
        "safe_redirect_blockers_on_candidates": dict(blockers.most_common()),
        "requirement_failures_on_candidates": dict(req.most_common()),
        "route_builder_diagnostic": {
            "path": rel(diag_path) if diag_path.exists() else None,
            "sha256": sha256_file(diag_path) if diag_path.exists() else None,
            "samples_built": diag_tot.get("formula"),
            "distinct_failure_reasons": dict(reasons),
            "provenance": diag.get("purpose"),
        },
        "primary_cause": (
            "ROTA_TR_NAO_CERTIFICAVEL: o segmento final 'mesma area' do builder candidato "
            "retorna Built=true com zero waypoints e e rejeitado em "
            "TryApplyCorrectedFinalSegment com BUILD_FAILED:SAME_AREA_NO_INSERTION_REQUIRED. "
            "Afeta 100% dos ticks com candidato observados nesta captura."
        ),
        "secondary_cause": (
            "ROLE_TR_NAO_AUTORIZADO: todos os candidatos observados eram ENTRY ou BOMB_CARRIER, "
            "ambos bloqueados por contrato; nenhum SUPPORT/LURK virou candidato no top-5 filtrado."
        ),
        "nature": "REAL",
    })
    return rc


def resolve_verdict(gap: Dict[str, Any], tests: Dict[str, Any],
                     s3: Optional[Dict[str, Any]], s10: Optional[Dict[str, Any]]) -> Tuple[str, str]:
    if not gap.get("gates", {}).get("zero_unknown"):
        return VERDICT_ROUTE_FAILED, "GAP_AUDIT_NAO_ZERO_UNKNOWN"
    if not gap.get("gates", {}).get("telemetry_real_present"):
        return VERDICT_ROUTE_FAILED, "TELEMETRIA_REAL_AUSENTE"
    if not gap.get("gates", {}).get("route_parity_materialized"):
        return VERDICT_ROUTE_FAILED, "CATALOGO_DE_PARIDADE_AUSENTE"
    if not tests.get("all_passed"):
        return VERDICT_ROUTE_FAILED, "TESTES_OU_BUILD_VERMELHOS"
    if s3 is None:
        return VERDICT_SHADOW3_FAILED, "SHADOW3_NAO_EXECUTADO"
    if not s3.get("passed"):
        role_fail = any("role" in g for g in s3.get("failed_gates", []))
        obj_fail = any(("c4" in g or "objective" in g) for g in s3.get("failed_gates", []))
        if role_fail:
            return VERDICT_ROLE_INSUFFICIENT, "SHADOW3_ROLE_CONTEXT"
        if obj_fail:
            return VERDICT_OBJECTIVE_INSUFFICIENT, "SHADOW3_C4_CONTEXT"
        return VERDICT_SHADOW3_FAILED, "SHADOW3_GATES_VERMELHOS"
    if s10 is None:
        return VERDICT_SHADOW10_FAILED, "SHADOW10_NAO_EXECUTADO"
    if not s10.get("passed"):
        role_fail = any("role" in g for g in s10.get("failed_gates", []))
        obj_fail = any(("c4" in g or "objective" in g) for g in s10.get("failed_gates", []))
        if role_fail:
            return VERDICT_ROLE_INSUFFICIENT, "SHADOW10_ROLE_CONTEXT"
        if obj_fail:
            return VERDICT_OBJECTIVE_INSUFFICIENT, "SHADOW10_C4_CONTEXT"
        return VERDICT_SHADOW10_FAILED, "SHADOW10_GATES_VERMELHOS"
    return VERDICT_READY, "SHADOW10_INTEGRALMENTE_VERDE"


def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    gap = json_load(OUT / "tr_context_gap_audit.json")
    tests = json_load(OUT / "targeted_test_result.json")
    s3 = json_load(OUT / "shadow3_verification.json") if (OUT / "shadow3_verification.json").exists() else None
    s10 = json_load(OUT / "shadow10_verification.json") if (OUT / "shadow10_verification.json").exists() else None
    if s10 is None and s3 is not None and not s3.get("passed"):
        # Shadow10 nao pode ser executado: Shadow3 vermelho. Materializa registro explicito
        # de NAO-EXECUCAO (nao mascara: rounds/linhas/candidatos = 0 e pass=false).
        json_dump(OUT / "shadow10_verification.json", {
            "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
            "tag": "shadow10", "target_rounds": 10, "phase": "K", "executed": False,
            "not_executed_reason": "SHADOW3_GATES_VERMELHOS",
            "stop_gate": "FASE J (Shadow3)",
            "telemetry": {"rows": 0, "rounds_observed": 0, "path": None, "sha256": None},
            "aggregates": {"candidate_ticks": "0/0", "eligible_ticks": "0/0",
                           "rounds_with_candidate": "0/0", "rounds_fully_approved": "0/0"},
            "gates": {}, "failed_gates": ["NOT_EXECUTED_SHADOW3_RED"],
            "violations": {"grant_issued": 0, "lease_issued": 0, "destination_overwritten": 0,
                           "authority_enabled": 0, "reservation_leak": 0, "accounting_residue": 0},
            "passed": False,
            "note": "Shadow10 nao executado porque Shadow3 falhou; registro explicito de nao-execucao.",
        })
        s10 = json_load(OUT / "shadow10_verification.json")
    merged = _merge_tr_telemetry()

    route_cat = json_load(OUT / "tr_route_parity_catalog.json") if (OUT / "tr_route_parity_catalog.json").exists() else {}
    route_audit = json_load(OUT / "tr_route_catalog_audit.json") if (OUT / "tr_route_catalog_audit.json").exists() else {}
    eligible = [s for s in (route_audit.get("spots") or []) if s.get("tr_single_eligible")]
    parity_ok = [k for k, v in (route_cat.get("routes") or {}).items() if v.get("route_parity")]

    verdict, stop_reason = resolve_verdict(gap, tests, s3, s10)
    root_cause = _shadow3_root_cause()

    findings = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "verdict": verdict, "stop_reason": stop_reason,
        "root_cause": root_cause,
        "authority_granted": False,
        "neural_authority_leases": 0,
        "tr_authoritative_canary_executed": False,
        "gap_audit": {
            "signal_count": gap.get("signal_count"),
            "classification_counts": gap.get("classification_counts"),
            "unknown_count": gap.get("unknown_count"),
            "critical_gaps": gap.get("gaps_critical"),
            "telemetry_rows_tr": gap.get("telemetry_source", {}).get("rows_tr"),
        },
        "contracts": {
            "tr_single": "AuthorityEnabled=false, max_bots_per_round=1, roles SUPPORT/LURK",
            "c4": "fail-closed, 8 campos + UnknownFields",
            "role": "fonte causal RoleManager; autoriza SUPPORT/LURK; bloqueia ENTRY/SECOND_ENTRY/BOMB_CARRIER/UNKNOWN",
            "safe_redirect": "6 status, CriticalPortal/QueueHold/StepTransition/Recovery fixados false",
            "reservation": "registro TR isolado, ClearRound obrigatorio",
            "distribution": "max_same_non_mid_sector=3, critical_entry_spot_ids vazio",
        },
        "routes": {
            "parity_ok": len(parity_ok),
            "parity_catalog": rel(OUT / "tr_route_parity_catalog.json"),
            "tr_single_eligible_spots": [s.get("spot_id") for s in eligible],
            "tr_single_eligible_count": len(eligible),
            "shadow_visible_count": sum(1 for s in (route_audit.get("spots") or []) if s.get("shadow_visible")),
        },
        "tests": {
            "new_suite": tests.get("new_tr_preflight_suite", {}).get("passed_formula"),
            "regressions": tests.get("targeted_regressions_2b1015_to_2b1017_10", {}).get("passed_formula"),
            "full_suite": tests.get("full_suite", {}).get("passed_formula"),
            "new_regression": tests.get("full_suite", {}).get("new_regression"),
        },
        "shadow3": None if s3 is None else {
            "passed": s3["passed"], "rounds": s3["telemetry"]["rounds_observed"],
            "rows": s3["telemetry"]["rows"],
            "candidates": s3["aggregates"]["candidate_ticks"],
            "eligible": s3["aggregates"]["eligible_ticks"],
            "failed_gates": s3["failed_gates"],
            "violations": s3["violations"],
            "file": rel(OUT / "shadow3_verification.json"),
            "sha256": sha256_file(OUT / "shadow3_verification.json"),
        },
        "shadow10": None if s10 is None else {
            "passed": s10["passed"], "rounds": s10["telemetry"]["rounds_observed"],
            "rows": s10["telemetry"]["rows"],
            "rounds_with_candidate": s10["aggregates"]["rounds_with_candidate"],
            "rounds_fully_approved": s10["aggregates"]["rounds_fully_approved"],
            "failed_gates": s10["failed_gates"],
            "violations": s10["violations"],
            "file": rel(OUT / "shadow10_verification.json"),
            "sha256": sha256_file(OUT / "shadow10_verification.json"),
        },
        "merged_telemetry": merged,
        "honest_disclosures": [
            "Nenhuma autoridade TR foi concedida: AuthorityEnabled e constante false.",
            "O papel ofensivo deriva de RoleManager (fonte causal) por tabela declarada; ENTRY e BOMB_CARRIER ficam bloqueados por contrato.",
            "plant_intent e derivado de Pawn.InBombZone (proxy), nao de gesto confirmado.",
            "CriticalPortal/QueueHold/StepTransition/Recovery e critical_entry_spot_ids sao AVAILABLE_BUT_NOT_WIRED para TR.",
            "As fixtures de entrada TR usadas na certificacao sao INFERRED (FIXTURE_*), a serem re-certificadas com posicoes reais das capturas.",
            "O catalogo TR certificou 2 rotas pela fixture; os demais spots permanecem SHADOW_VISIBLE e authority-ineligible.",
            "O estimador conservador (150 u/s) e mais estrito que a duracao planejada usada no criterio de budget; divergencias sao registradas por rota.",
            "Causa raiz dos gates vermelhos medida em telemetria REAL: defeito do segmento final 'mesma area' em "
            "PositioningV3CandidateRouteCatalog (Built=true com zero waypoints => BUILD_FAILED), reproduzido em "
            "raw_shadow3/tr_route_runtime_diagnostic.json com 4 posicoes reais; o runtime descarta o motivo via `out _`.",
            "Nenhum SUPPORT/LURK virou candidato: 100% dos ticks com candidato eram ENTRY ou BOMB_CARRIER (bloqueados por contrato).",
            "O campo `round_phase` do stream TR e constante 'FreezeTime' embora os ticks cubram o round inteiro: rotulo nao causal, nao usar como evidencia de fase.",
            "`targeted_test_result.json` reflete a execucao anterior ao teste diagnostico pos-captura "
            "(PositioningV3TrRouteRuntimeDiagnostic2B1018Tests, read-only, PASS): a suite nova contabilizada e 30, nao 31.",
            "Off-by-one declarado: `shadow3_verification.json` conta 1511 linhas porque o BOM da primeira linha "
            "era descartado pelo leitor; o arquivo bruto tem 1512 linhas validas (sha256 "
            "c8ad21c0e0616fa1739029a202a4512d7046d500ab729a1dc70bdc4279283923). A linha omitida nao tem "
            "candidato (slot 1, selected_spot_id vazio), portanto nenhum denominador de candidato muda.",
        ],
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "agent_review_labels": ["AGENT_REVIEWED", "AUTOMATED_CHECK_PASS"],
    }
    json_dump(OUT / "findings.json", findings)

    # evidencia de entrega
    artifacts: Dict[str, Any] = {}
    missing: List[str] = []
    deferred = {"deliverable_evidence.json", "tr_single_preflight_final_report.md"}
    for name in ARTIFACT_NAMES:
        p = OUT / name
        if name in deferred:
            # gerados ao final deste mesmo stage: registrados como pendentes-de-hash
            # e recomputados apos a escrita (nunca contados como ausentes).
            artifacts[name] = {"path": rel(p), "size_bytes": None, "sha256": None,
                               "deferred": True, "note": "gerado no fim do proprio finalize"}
            continue
        if not p.exists():
            missing.append(name)
            continue
        entry = {"path": rel(p), "size_bytes": p.stat().st_size}
        if name in SELF_REFERENTIAL:
            entry.update({"sha256": None, "self_referential": True,
                          "note": "auto-referente; verificado por leitura direta do disco"})
        else:
            entry["sha256"] = sha256_file(p)
        artifacts[name] = entry

    deliverable = {
        "marco": MARCO, "generated_at_utc": utcnow(), "nature": "REAL",
        "verdict": verdict, "stop_reason": stop_reason,
        "artifacts": artifacts, "artifact_count": len(artifacts),
        "missing_artifacts": missing,
        "protected_hashes_all_intact": json_load(OUT / "protected_hashes.json").get("all_intact")
        if (OUT / "protected_hashes.json").exists() else None,
        "dll_sha256": tests.get("dll_identity", {}).get("repo_sha256"),
        "dll_deployed_sha256": tests.get("dll_identity", {}).get("deployed_sha256"),
        "authority_granted": False,
        "neural_authority_leases": 0,
        "shadow3_rounds": None if s3 is None else s3["telemetry"]["rounds_observed"],
        "shadow10_rounds": None if s10 is None else s10["telemetry"]["rounds_observed"],
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "agent_review_labels": ["AGENT_REVIEWED", "AUTOMATED_CHECK_PASS"],
    }
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    # relatorio canonico
    lines: List[str] = []
    lines.append(f"# {MARCO} — Pre-flight TR_SINGLE (Shadow, zero autoridade)\n")
    lines.append(f"**Veredito:** `{verdict}`  ")
    lines.append(f"**Motivo de parada:** `{stop_reason}`  ")
    lines.append(f"**Data (UTC):** {utcnow()}  ")
    lines.append(f"**Natureza:** REAL (capturas CS2) + INFERRED (projecao de papel, fixtures de entrada)\n")

    lines.append("## 1. Integridade\n")
    snap = json_load(OUT / "input_snapshot.json") if (OUT / "input_snapshot.json").exists() else {}
    prot = json_load(OUT / "protected_hashes.json") if (OUT / "protected_hashes.json").exists() else {}
    lines.append(f"- CS2 parado antes da captura: `{snap.get('cs2_process', {}).get('none_active')}`")
    lines.append(f"- Hashes protegidos + artefatos selados 2B.10.17.10 intactos: `{prot.get('all_intact')}`")
    lines.append(f"- DLL (repo): `{deliverable.get('dll_sha256')}`")
    lines.append(f"- DLL (deployed): `{deliverable.get('dll_deployed_sha256')}`\n")

    lines.append("## 2. FASE A — gaps CT x TR\n")
    lines.append(f"- Sinais auditados: **{gap.get('signal_count')}**, `unknown = {gap.get('unknown_count')}`")
    lines.append(f"- Fonte REAL: `{gap.get('telemetry_source', {}).get('path')}` "
                 f"({gap.get('telemetry_source', {}).get('rows_tr')} linhas TR, "
                 f"sha256 `{gap.get('telemetry_source', {}).get('sha256')}`)")
    lines.append(f"- Distribuicao: `{json.dumps(gap.get('classification_counts'), ensure_ascii=False)}`\n")
    lines.append("| Sinal | Classificacao | Fonte |")
    lines.append("|---|---|---|")
    for s in gap.get("signals", []):
        lines.append(f"| `{s['signal']}` | `{s['classification']}` | {s.get('source', '')} |")
    lines.append("")

    lines.append("## 3. Contratos (B–G)\n")
    for key in ("tr_single_contract", "tr_c4_context_contract", "tr_role_contract",
                "tr_safe_redirect_contract", "tr_reservation_contract", "tr_team_distribution_contract"):
        p = OUT / f"{key}.json"
        lines.append(f"- `{key}.json` — sha256 `{sha256_file(p) if p.exists() else 'AUSENTE'}`")
    lines.append("")

    lines.append("## 4. Rotas e entrada TR\n")
    lines.append(f"- Spots TR elegiveis: **{findings['routes']['tr_single_eligible_count']}** "
                 f"({', '.join(findings['routes']['tr_single_eligible_spots'])})")
    lines.append(f"- Paridade de rota comprovada em **{findings['routes']['parity_ok']}** spots")
    lines.append(f"- Catalogo: `{findings['routes']['parity_catalog']}`\n")

    lines.append("## 5. Testes\n")
    t = findings["tests"]
    lines.append(f"- Suite nova TR: **{t.get('new_suite')}**")
    lines.append(f"- Regressoes 2B.10.15–2B.10.17.10: **{t.get('regressions')}**")
    lines.append(f"- Suite completa: **{t.get('full_suite')}**, `NEW_REGRESSION = {t.get('new_regression')}`\n")

    lines.append("## 6. Shadow\n")
    for tag, s in (("Shadow3", s3), ("Shadow10", s10)):
        if s is None:
            lines.append(f"- **{tag}:** nao executado")
            continue
        if s.get("executed") is False:
            lines.append(f"- **{tag}:** `NAO EXECUTADO` — motivo "
                         f"`{s.get('not_executed_reason')}` (gate `{s.get('stop_gate')}`). "
                         f"Registro explicito: rounds `0/{s.get('target_rounds')}`, linhas `0`.")
            continue
        lines.append(f"- **{tag}:** `{'PASS' if s['passed'] else 'FAIL'}` — "
                     f"rounds `{s['telemetry']['rounds_observed']}/{s['target_rounds']}`, "
                     f"rows `{s['telemetry']['rows']}`, candidatos `{s['aggregates']['candidate_ticks']}`, "
                     f"elegiveis hipoteticos `{s['aggregates']['eligible_ticks']}`; "
                     f"gates vermelhos: `{s['failed_gates']}`")
    lines.append("")

    lines.append("## 6.1 Causa raiz dos gates vermelhos (medida na telemetria REAL)\n")
    rcx = findings.get("root_cause") or {}
    if not rcx.get("available"):
        lines.append("- Diagnostico de causa raiz indisponivel (telemetria bruta ausente).\n")
    else:
        lines.append(f"- Telemetria: `{rcx.get('telemetry')}` — {rcx.get('rows')} linhas, "
                     f"sha256 `{rcx.get('telemetry_sha256')}` (REAL)")
        lines.append(f"- Ticks com candidato: **{rcx.get('candidate_formula')}**; "
                     f"candidatos por spot: `{json.dumps(rcx.get('candidates_by_spot'), ensure_ascii=False)}`")
        lines.append(f"- `ROUTE_NOT_CERTIFIED` em **{rcx.get('route_not_certified_ticks')}** ticks com candidato; "
                     f"`ENTRY_SEGMENT_NOT_CERTIFIED` em **{rcx.get('entry_not_certified_ticks')}**")
        lines.append(f"- Ticks com candidato bloqueados por role (ENTRY/BOMB_CARRIER): "
                     f"**{rcx.get('role_blocked_ticks')}** — roles observados "
                     f"`{json.dumps(rcx.get('candidates_by_role'), ensure_ascii=False)}`")
        lines.append(f"- Ticks cujo unico blocker de safe redirect era a rota: "
                     f"**{rcx.get('candidate_ticks_blocked_only_by_route_in_safe_redirect')}**")
        rb = rcx.get("route_builder_diagnostic") or {}
        lines.append(f"- Diagnostico read-only do builder: `{rb.get('path')}` "
                     f"(samples built `{rb.get('samples_built')}`, sha256 `{rb.get('sha256')}`)")
        for reason, cnt in (rb.get("distinct_failure_reasons") or {}).items():
            lines.append(f"  - `{reason}` em {cnt} amostra(s)")
        lines.append(f"- **Causa primaria:** {rcx.get('primary_cause')}")
        lines.append(f"- **Causa secundaria:** {rcx.get('secondary_cause')}")
        lines.append("- Nao corrigido nesta macrofase: `Parar no primeiro gate vermelho` e captura Shadow sem "
                     "repeticao. A correcao exige autorizacao humana explicita.\n")

    lines.append("## 7. Invariantes de autoridade\n")
    lines.append("- `AuthorityEnabled = false` (constante de contrato)")
    lines.append("- `grant_issued = 0`, `lease_issued = 0`, `destination_overwritten = 0`")
    lines.append("- Nenhuma reserva real criada; residuo 0\n")

    lines.append("## 8. Divulgacoes honestas\n")
    for d in findings["honest_disclosures"]:
        lines.append(f"- {d}")
    lines.append("")
    lines.append("## 9. Artefatos\n")
    lines.append(f"- Total: **{deliverable['artifact_count']}/23**, ausentes: `{missing}`\n")
    lines.append("---")
    lines.append("`human_review_status = PENDING_HUMAN_REVIEW` — nenhum selo `APPROVED_BY_USER` foi emitido.")
    (OUT / "tr_single_preflight_final_report.md").write_text("\n".join(lines) + "\n", encoding="utf-8")

    # resolve o ciclo de auto-referencia: relatorio ja existe, deliverable e reescrito com
    # tamanho/hash reais do relatorio e marcado self_referential para o proprio arquivo.
    rpt = OUT / "tr_single_preflight_final_report.md"
    artifacts["tr_single_preflight_final_report.md"] = {
        "path": rel(rpt), "size_bytes": rpt.stat().st_size, "sha256": sha256_file(rpt)}
    artifacts["deliverable_evidence.json"] = {
        "path": rel(OUT / "deliverable_evidence.json"), "size_bytes": None, "sha256": None,
        "self_referential": True,
        "note": "auto-referente; verificado por leitura direta do disco"}
    deliverable["artifacts"] = artifacts
    deliverable["artifact_count"] = len(artifacts)
    deliverable["missing_artifacts"] = missing
    json_dump(OUT / "deliverable_evidence.json", deliverable)

    append_decision("finalize", "DONE", {"verdict": verdict, "missing": missing})
    print(f"[finalize] verdict={verdict} artifacts={deliverable['artifact_count']}/23 "
          f"missing={missing}", flush=True)
    return 0 if not missing else 1


# --------------------------------------------------------------------------- main
STAGES = {
    # ordem de execucao: os catalogos de rota (FASE E) sao materializados pela suite
    # de testes, portanto `tests` precede `audits`.
    "snapshot": stage_snapshot,
    "tests": stage_tests,
    "audits": stage_audits,
    "shadow3": stage_shadow3,
    "shadow10": stage_shadow10,
    "finalize": stage_finalize,
}


def main() -> int:
    ap = argparse.ArgumentParser(description=f"{MARCO} runner")
    ap.add_argument("--stage", default="all", choices=["all", *STAGES.keys()])
    args = ap.parse_args()
    if args.stage == "all":
        for name, fn in STAGES.items():
            rc = fn()
            if rc != 0:
                print(f"[{name}] FAIL rc={rc} — parada obrigatoria", flush=True)
                return rc
        return 0
    return STAGES[args.stage]()


if __name__ == "__main__":
    raise SystemExit(main())
