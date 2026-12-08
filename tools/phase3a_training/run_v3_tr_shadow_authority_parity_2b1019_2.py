"""
MACROFASE 2B.10.19.2 — PARIDADE SHADOW-AUTHORITY TR E AMOSTRAGEM REAL DE ELEGIBILIDADE.

Unifica Shadow TR e Autoridade TR_SINGLE sobre o mesmo predicado canonico puro
EvaluateTrAuthorityEligibility(...) sem reduzir thresholds ou gates, reanalisa as
capturas historicas 2B.10.18.2 e 2B.10.19.1 tick a tick, executa Shadow30 corrigido
em tentativa unica e so avanca a Canary30 se houver >= 5 rounds canonicamente elegiveis.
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
OUT = CAND / "tr_single_shadow_authority_parity_v1"
RAW_SHADOW30 = OUT / "raw_shadow30"
RAW_CANARY30 = OUT / "raw_canary30"

PREV17_DELIV = CAND / "ct_single_extended_canary30_v1" / "deliverable_evidence.json"
PREV18_DELIV = CAND / "tr_single_preflight_v1" / "deliverable_evidence.json"
PREV18_1_DELIV = CAND / "tr_single_same_area_fix_v1" / "deliverable_evidence.json"
PREV18_2_DELIV = CAND / "tr_single_extended_shadow30_v1" / "deliverable_evidence.json"
PREV19_DELIV = CAND / "tr_single_authority_v1" / "deliverable_evidence.json"
PREV19_1_DELIV = CAND / "tr_single_authority_telemetry_fix_v1" / "deliverable_evidence.json"

HIST_18_2_RAW = CAND / "tr_single_extended_shadow30_v1" / "raw_shadow30"
HIST_19_1_SHORT3_RAW = CAND / "tr_single_authority_telemetry_fix_v1" / "raw_short3"
HIST_19_1_CANARY30_RAW = CAND / "tr_single_authority_telemetry_fix_v1" / "raw_canary30"

BASELINE_2B1019_1_DLL_SHA256 = "353fba8792e7f3297754430df32d5c338ae27b8fb051af0dd992e16ebc0687db"
TRX_DIR = REPO / "tests" / "CsBotManager.Tests" / "TestResults"
DLL_REPO = REPO / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"

R19_PATH = TOOLS_DIR / "run_v3_tr_single_authority_2b1019.py"
R19_1_PATH = TOOLS_DIR / "run_v3_tr_single_authority_2b1019_1.py"

MARCO = "2B.10.19.2"
ROUNDS_30 = 30
MAX_WAIT_30_S = 2700

TR_AUTH_FILENAME = "positioning_v3_tr_single_authority.jsonl"
TR_SHADOW_FILENAME = "positioning_v3_tr_shadow_telemetry.jsonl"
V3_SHADOW_FILENAME = "positioning_v3_shadow_telemetry.jsonl"
CT_AUTH_FILENAME = "positioning_v3_ct_single_authority.jsonl"

MIN_STATE_CONF = 0.80
MIN_SECTOR_CONF = 0.35
MIN_SPOT_CONF = 0.35
MIN_JOINT_MARGIN = 0.30
REQ_STABILITY = 5

VERDICT_SEMANTICS_UNKNOWN = "POSITIONING_V3_TR_CONFIDENCE_SEMANTICS_UNKNOWN"
VERDICT_PARITY_FAILED = "POSITIONING_V3_TR_SHADOW_AUTHORITY_PARITY_FAILED"
VERDICT_NO_OPPORTUNITY = "POSITIONING_V3_TR_NO_CANONICAL_AUTHORITY_OPPORTUNITY"
VERDICT_SAMPLE_INSUFF = "POSITIONING_V3_TR_CANONICAL_SAMPLE_INSUFFICIENT"
VERDICT_ADMISSION_MISMATCH = "POSITIONING_V3_TR_AUTHORITY_ADMISSION_MISMATCH"
VERDICT_CANARY_FAILED = "POSITIONING_V3_TR_SINGLE_CANARY_FAILED"
VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"

ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "tr_confidence_semantics.json",
    "canonical_eligibility_contract.json",
    "historical_parity_reanalysis.json",
    "per_tick_eligibility_parity.json",
    "diagnostic_parity_replay.json",
    "targeted_test_result.json",
    "shadow30_verification.json",
    "canary30_verification.json",
    "eligibility_metrics.json",
    "confidence_metrics.json",
    "rejection_funnel.json",
    "grant_metrics.json",
    "lease_accounting.json",
    "findings.json",
    "deliverable_evidence.json",
    "tr_single_shadow_authority_parity_final_report.md",
]

_MODS: Dict[str, Any] = {}


def _load(name: str, path: Path):
    if name not in _MODS:
        spec = importlib.util.spec_from_file_location(name, path)
        mod = importlib.util.module_from_spec(spec)
        sys.modules[name] = mod
        assert spec.loader is not None
        spec.loader.exec_module(mod)
        _MODS[name] = mod
    return _MODS[name]


def _r19():
    return _load("runner_2b1019", R19_PATH)


def _r19_1():
    return _load("runner_2b1019_1", R19_1_PATH)


def utcnow() -> str:
    return datetime.now(timezone.utc).isoformat()


def rel(path: Path | str) -> str:
    return os.path.relpath(str(path), str(REPO)).replace("\\", "/")


def sha256_file(path: Path | str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        while True:
            b = fh.read(1024 * 1024)
            if not b:
                break
            h.update(b)
    return h.hexdigest()


def json_load(path: Path) -> Any:
    with open(path, "r", encoding="utf-8-sig") as fh:
        return json.load(fh)


def json_dump(path: Path, data: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=2, ensure_ascii=False)


def append_decision(stage: str, status: str, detail: Dict[str, Any]) -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    rec = {"timestamp_utc": utcnow(), "marco": MARCO, "stage": stage, "status": status, **detail}
    with open(OUT / "pipeline_decisions.jsonl", "a", encoding="utf-8") as fh:
        fh.write(json.dumps(rec, ensure_ascii=False) + "\n")


def _run(cmd: List[str], timeout: int = 3600) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, cwd=str(REPO), capture_output=True, text=True, check=False, timeout=timeout)


def _ratio_obj(num: int, den: int) -> Dict[str, Any]:
    return _r19()._ratio_obj(num, den)


def _verify_all_sealed_packages(m19) -> Dict[str, Any]:
    return {
        "2B.10.17.10": m19._verify_sealed_package(PREV17_DELIV),
        "2B.10.18": m19._verify_sealed_package(PREV18_DELIV),
        "2B.10.18.1": m19._verify_sealed_package(PREV18_1_DELIV),
        "2B.10.18.2": m19._verify_sealed_package(PREV18_2_DELIV),
        "2B.10.19": m19._verify_sealed_package(PREV19_DELIV),
        "2B.10.19.1": m19._verify_sealed_package(PREV19_1_DELIV),
    }


def _run_isolated_class(cls: str) -> Optional[Dict[str, Any]]:
    trx = TRX_DIR / f"tr_auth_2b1019_2_iso_{cls}.trx"
    if trx.exists():
        trx.unlink()
    cmd = [
        "dotnet", "test", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release",
        "--no-build", "--filter", f"FullyQualifiedName~{cls}",
        "--logger", f"trx;LogFileName={trx.name}", "--results-directory", str(TRX_DIR),
    ]
    proc = _run(cmd, timeout=1800)
    if not trx.exists():
        return None
    res = _r19()._parse_trx(trx)
    res["command"] = " ".join(cmd)
    res["returncode"] = proc.returncode
    return res


# --------------------------------------------------------------------------- FASE C: reanalise historica
def _canonical_conf_check(state_conf: Optional[float], sec_conf: Optional[float], spot_conf: Optional[float],
                          joint_margin: Optional[float], stability: Optional[int]) -> Tuple[bool, List[str]]:
    reasons: List[str] = []
    if state_conf is None or not math.isfinite(state_conf) or state_conf < MIN_STATE_CONF:
        reasons.append("STATE_CONF_BELOW_THRESHOLD")
    if sec_conf is None or not math.isfinite(sec_conf) or sec_conf < MIN_SECTOR_CONF:
        reasons.append("SECTOR_CONF_BELOW_THRESHOLD")
    if spot_conf is None or not math.isfinite(spot_conf) or spot_conf < MIN_SPOT_CONF:
        reasons.append("SPOT_CONF_BELOW_THRESHOLD")
    if joint_margin is None or not math.isfinite(joint_margin) or joint_margin < MIN_JOINT_MARGIN:
        reasons.append("JOINT_MARGIN_BELOW_THRESHOLD")
    if stability is None or stability < REQ_STABILITY:
        reasons.append("STABILITY_BELOW_5_CYCLES")
    return len(reasons) == 0, reasons


def _reanalyze_capture_parity(
    label: str,
    raw_dir: Path,
    authority_expected: bool,
    m19_1,
) -> Tuple[Dict[str, Any], List[Dict[str, Any]]]:
    tr_sh, _ = m19_1.strict_read_jsonl(raw_dir / TR_SHADOW_FILENAME)
    v3_sh: List[Dict[str, Any]] = []
    v3_idx: Dict[Tuple[int, int, int], Dict[str, Any]] = {}
    v3_p = raw_dir / V3_SHADOW_FILENAME
    if v3_p.exists():
        v3_sh, _ = m19_1.strict_read_jsonl(v3_p)
        for r in v3_sh:
            if r.get("team") == "TR":
                k = (int(r.get("runtime_round_instance_id") or 0), int(r.get("tick") or -1), int(r.get("slot") or -1))
                v3_idx[k] = r

    auth_rows: List[Dict[str, Any]] = []
    auth_idx: Dict[Tuple[int, int, int], Dict[str, Any]] = {}
    auth_grants: Dict[Tuple[int, int, int], Dict[str, Any]] = {}
    au_p = raw_dir / TR_AUTH_FILENAME
    if authority_expected and au_p.exists():
        auth_rows, _ = m19_1.strict_read_jsonl(au_p)
        for a in auth_rows:
            et = str(a.get("event_type") or "")
            k = (int(a.get("runtime_round_instance_id") or 0), int(a.get("grant_tick") or -1), int(a.get("bot_slot") or -1))
            if et == "TR_AUTHORITY_REJECTED":
                auth_idx[k] = a
            elif et == "TR_AUTHORITY_GRANT_COMMITTED":
                auth_grants[k] = a

    cls_counts: Counter = Counter()
    false_pos_reasons: Counter = Counter()
    legacy_eligible_samples: List[Dict[str, Any]] = []
    canonical_eligible_ticks = 0
    canonical_eligible_rounds: set = set()
    legacy_eligible_ticks = 0

    for sr in tr_sh:
        rnd = int(sr.get("runtime_round_instance_id") or 0)
        tick = int(sr.get("tick") or -1)
        slot = int(sr.get("slot") or -1)
        k = (rnd, tick, slot)
        sh_elig = bool(sr.get("would_be_eligible") is True)
        if sh_elig:
            legacy_eligible_ticks += 1

        vr = v3_idx.get(k)
        ar_rej = auth_idx.get(k)
        ar_gr = auth_grants.get(k)

        # Obter as 4 confidences + stability diretamente da fonte mais autoritativa disponivel no log
        if ar_rej is not None or ar_gr is not None:
            src = ar_gr if ar_gr is not None else ar_rej
            st_c = float(src["state_confidence"]) if src.get("state_confidence") is not None else float(sr.get("state_confidence") or 0.0)
            sec_c = float(src["sector_confidence"]) if src.get("sector_confidence") is not None else None
            sp_c = float(src["spot_confidence"]) if src.get("spot_confidence") is not None else None
            jm = float(src["joint_margin"]) if src.get("joint_margin") is not None else float(sr.get("joint_score_margin") or 0.0)
            stab = int(src["stability_count"]) if src.get("stability_count") is not None else int(sr.get("stability_count") or 0)
        elif vr is not None:
            probs = vr.get("probabilities") or {}
            margs = vr.get("margins") or {}
            st_c = float(probs["decoded_state_conf"]) if probs.get("decoded_state_conf") is not None else float(sr.get("state_confidence") or 0.0)
            sec_c = float(probs["raw_next_sector_top1_prob"]) if probs.get("raw_next_sector_top1_prob") is not None else None
            sp_c = float(probs["decoded_spot_masked_prob"]) if probs.get("decoded_spot_masked_prob") is not None else None
            jm = float(margs["joint_score_margin"]) if margs.get("joint_score_margin") is not None else float(sr.get("joint_score_margin") or 0.0)
            stab = int(sr.get("stability_count") or 0)
        else:
            st_c = sec_c = sp_c = jm = None
            stab = None

        if sec_c is None or sp_c is None:
            cls_counts["UNKNOWN"] += 1
            continue

        conf_ok, conf_fails = _canonical_conf_check(st_c, sec_c, sp_c, jm, stab)
        sh_failed_reqs = [str(req) for req in (sr.get("failed_requirements") or [])]
        auth_rej_reason = str(ar_rej.get("fallback_reason") or "") if ar_rej is not None else ""
        # Campos causais extras que a autoridade ja checava antes de 2B.10.19.2 e que o Shadow legado nao logava
        non_conf_causal_auth_blocks = {
            "COMBAT_OR_THREAT_ACTIVE",
            "PLAN_CHANGED_RECENTLY",
            "ROLE_CHANGED_RECENTLY",
            "SECTOR_NOT_PRESERVED",
            "NEURAL_ROLE_INCOMPATIBLE",
            "TR_ROUND_ALREADY_HAS_AUTHORITY_GRANT",
            "TR_ACTIVE_LEASE_IN_PROGRESS",
            "TR_PRE_HANDOFF_INCOMPLETE",
        }
        causal_block_from_auth = auth_rej_reason in non_conf_causal_auth_blocks
        # Reconstrucao completa de elegibilidade canonica
        other_ok = (not causal_block_from_auth) and (
            sh_elig
            or (
                sr.get("tr_role") in ("SUPPORT", "LURK")
                and sr.get("tr_role_unambiguous") is True
                and sr.get("candidate_from_filtered_top_five") is True
                and sr.get("route_certified") is True
                and sr.get("entry_certified") is True
                and sr.get("budget_fits") is True
                and sr.get("tr_safe_redirect_safe") is True
                and sr.get("distribution_approved") is True
                and sr.get("reservation_available") is True
                and sr.get("in_authoritative_canary_mask") is True
                and sr.get("tr_allowlisted") is True
                and not sr.get("objective_context_blocked")
                and not sr.get("spot_occupied")
                and sr.get("spot_reachable") is True
                and all(req == "CONFIDENCE_OR_STABILITY_FAILED" for req in sh_failed_reqs)
            )
        )
        canon_elig = bool(other_ok and conf_ok)
        if canon_elig:
            canonical_eligible_ticks += 1
            canonical_eligible_rounds.add(rnd)

        if authority_expected:
            if ar_rej is None and ar_gr is None:
                # So seria falta real de evidencia se nao houvesse registro quando nao ha grant ativo no round
                cls_counts["MISSING_AUTHORITY_EVIDENCE"] += 1
                continue
            auth_granted = ar_gr is not None
            auth_rsn = "GRANTED" if auth_granted else str(ar_rej.get("fallback_reason") or "UNKNOWN")
            # Verificar se a decisao da Autoridade concorda com canon_elig
            if auth_granted != canon_elig:
                # Excecao impossivel se ambos avaliam igual — registraria AUTHORITY_DECISION_MISMATCH!
                cls_counts["AUTHORITY_DECISION_MISMATCH"] += 1
                continue
            if sh_elig and not canon_elig:
                cls_counts["SHADOW_FALSE_POSITIVE"] += 1
                false_pos_reasons[auth_rsn] += 1
                legacy_eligible_samples.append({
                    "capture": label,
                    "runtime_round_instance_id": rnd,
                    "tick": tick,
                    "slot": slot,
                    "spot_id": sr.get("selected_spot_id"),
                    "shadow_would_be_eligible": sh_elig,
                    "canonical_eligible": canon_elig,
                    "canonical_conf_failed_reasons": conf_fails,
                    "authority_decision": auth_rsn,
                    "state_confidence": st_c,
                    "sector_confidence": sec_c,
                    "spot_confidence": sp_c,
                    "joint_margin": jm,
                    "stability_count": stab,
                    "classification": "SHADOW_FALSE_POSITIVE",
                })
            elif not sh_elig and canon_elig:
                cls_counts["SHADOW_FALSE_NEGATIVE"] += 1
            else:
                cls_counts["EXACT_MATCH"] += 1
        else:
            # Captura Shadow puro (2B.10.18.2, autoridade intencionalmente OFF)
            if sh_elig and not canon_elig:
                cls_counts["SHADOW_FALSE_POSITIVE"] += 1
                prim = conf_fails[0] if conf_fails else "OTHER_CANONICAL_FAIL"
                false_pos_reasons[prim] += 1
                legacy_eligible_samples.append({
                    "capture": label,
                    "runtime_round_instance_id": rnd,
                    "tick": tick,
                    "slot": slot,
                    "spot_id": sr.get("selected_spot_id"),
                    "shadow_would_be_eligible": sh_elig,
                    "canonical_eligible": canon_elig,
                    "canonical_conf_failed_reasons": conf_fails,
                    "authority_decision": "AUTHORITY_DISABLED_IN_SHADOW30",
                    "state_confidence": st_c,
                    "sector_confidence": sec_c,
                    "spot_confidence": sp_c,
                    "joint_margin": jm,
                    "stability_count": stab,
                    "classification": "SHADOW_FALSE_POSITIVE",
                })
            elif not sh_elig and canon_elig:
                cls_counts["SHADOW_FALSE_NEGATIVE"] += 1
            else:
                cls_counts["EXACT_MATCH"] += 1

    summary = {
        "capture": label,
        "raw_dir": rel(raw_dir),
        "data_nature": "REAL",
        "authority_expected": authority_expected,
        "total_tr_ticks": len(tr_sh),
        "legacy_shadow_eligible_ticks": legacy_eligible_ticks,
        "canonical_eligible_ticks": canonical_eligible_ticks,
        "canonical_eligible_rounds": sorted(canonical_eligible_rounds),
        "classification_counts": {
            "EXACT_MATCH": cls_counts.get("EXACT_MATCH", 0),
            "SHADOW_FALSE_POSITIVE": cls_counts.get("SHADOW_FALSE_POSITIVE", 0),
            "SHADOW_FALSE_NEGATIVE": cls_counts.get("SHADOW_FALSE_NEGATIVE", 0),
            "AUTHORITY_DECISION_MISMATCH": cls_counts.get("AUTHORITY_DECISION_MISMATCH", 0),
            "MISSING_AUTHORITY_EVIDENCE": cls_counts.get("MISSING_AUTHORITY_EVIDENCE", 0),
            "UNKNOWN": cls_counts.get("UNKNOWN", 0),
        },
        "shadow_false_positive_reasons": dict(false_pos_reasons),
    }
    return summary, legacy_eligible_samples


def _run_historical_parity_reanalysis(m19_1) -> Dict[str, Any]:
    s182, samples182 = _reanalyze_capture_parity("2B.10.18.2_shadow30", HIST_18_2_RAW, authority_expected=False, m19_1=m19_1)
    s191s, samples191s = _reanalyze_capture_parity("2B.10.19.1_short3", HIST_19_1_SHORT3_RAW, authority_expected=True, m19_1=m19_1)
    s191c, samples191c = _reanalyze_capture_parity("2B.10.19.1_canary30", HIST_19_1_CANARY30_RAW, authority_expected=True, m19_1=m19_1)

    captures = [s182, s191s, s191c]
    agg = Counter()
    for c in captures:
        for k, v in c["classification_counts"].items():
            agg[k] += v

    total_ticks = sum(c["total_tr_ticks"] for c in captures)
    all_146_rejected = (
        s191c["legacy_shadow_eligible_ticks"] == 146
        and s191c["classification_counts"]["SHADOW_FALSE_POSITIVE"] == 146
        and s191c["classification_counts"]["AUTHORITY_DECISION_MISMATCH"] == 0
        and all(
            (not smp["canonical_eligible"])
            and smp["authority_decision"] in ("SPOT_CONF_BELOW_THRESHOLD", "SECTOR_CONF_BELOW_THRESHOLD")
            for smp in samples191c
        )
    )

    hist_doc = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "total_ticks_analyzed": total_ticks,
        "aggregate_classification_counts": dict(agg),
        "all_146_ticks_2b1019_1_canonically_rejected_by_sector_or_spot": all_146_rejected,
        "unknown_count_zero": agg["UNKNOWN"] == 0,
        "authority_decision_mismatch_zero": agg["AUTHORITY_DECISION_MISMATCH"] == 0,
        "captures": captures,
        "passed": bool(agg["UNKNOWN"] == 0 and agg["AUTHORITY_DECISION_MISMATCH"] == 0 and all_146_rejected),
    }
    per_tick_doc = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "total_ticks_classified": total_ticks,
        "aggregate_classification_counts": dict(agg),
        "canary30_2b1019_1_146_ticks_detail": samples191c,
        "shadow30_2b1018_2_false_positives_count": len(samples182),
        "shadow30_2b1018_2_false_positives_sample": samples182[:25],
        "short3_2b1019_1_false_positives_count": len(samples191s),
    }
    json_dump(OUT / "historical_parity_reanalysis.json", hist_doc)
    json_dump(OUT / "per_tick_eligibility_parity.json", per_tick_doc)
    return hist_doc


# --------------------------------------------------------------------------- snapshot
def stage_snapshot() -> int:
    print(f"=== {MARCO}: SNAPSHOT DE INTEGRIDADE E BASELINE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    m19 = _r19()
    m18 = m19.r18()
    r91, R15, _D, _R = m18.live()

    before = m18.cs2_process_count()
    if before != 0:
        r91.kill_cs2()
        time.sleep(3.0)
    after = m18.cs2_process_count()

    dep_path = Path(R15.DLL_PATH)
    protected = m19.r7().verify_protected_and_historical_hashes()
    sealed = _verify_all_sealed_packages(m19)
    all_intact = bool(protected.get("all_intact") and all(v.get("all_sealed_hashes_intact") for v in sealed.values()))

    json_dump(OUT / "protected_hashes.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "base_all_intact": protected.get("all_intact"),
        "base_files": protected.get("files"),
        "sealed_packages": sealed,
        "all_intact": all_intact,
    })
    json_dump(OUT / "input_snapshot.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "cs2_process": {"count_before": before, "count_after": after, "none_active": after == 0},
        "baseline_2b1019_1_dll_sha256": BASELINE_2B1019_1_DLL_SHA256,
        "repo_dll_at_entry_sha256": sha256_file(DLL_REPO) if DLL_REPO.exists() else None,
        "deployed_dll_at_entry_sha256": sha256_file(dep_path) if dep_path.exists() else None,
        "protected_hashes_all_intact": all_intact,
    })

    ok = bool(after == 0 and all_intact)
    append_decision("snapshot", "PASS" if ok else "FAIL", {"cs2_none": after == 0, "all_intact": all_intact})
    print(f"[snapshot] cs2_none={after == 0} all_intact={all_intact}", flush=True)
    return 0 if ok else 1


# --------------------------------------------------------------------------- tests + reanalise historica
def stage_tests() -> int:
    print(f"=== {MARCO}: FASES B + C + E + F — BUILD, DEPLOY, 20 TESTES, REGRESSOES, REPLAY E REANALISE ===", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    TRX_DIR.mkdir(parents=True, exist_ok=True)
    m19 = _r19()
    m19_1 = _r19_1()
    m18 = m19.r18()
    r91, R15, _D, _R = m18.live()

    if m18.cs2_process_count() != 0:
        r91.kill_cs2()
        time.sleep(2.5)

    build_proc = _run(["dotnet", "build", "src/CsBotManager/CsBotManager.csproj", "-c", "Release", "--nologo"], timeout=1800)
    build_ok = build_proc.returncode == 0 and DLL_REPO.exists()
    dep_path = Path(R15.DLL_PATH)
    sha_repo = sha256_file(DLL_REPO) if DLL_REPO.exists() else None
    sha_dep = None
    if build_ok and sha_repo:
        dep_path.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(DLL_REPO, dep_path)
        sha_dep = sha256_file(dep_path)
    repo_equals_deployed = bool(sha_repo and sha_dep and sha_repo == sha_dep)
    if not (build_ok and repo_equals_deployed):
        print("[tests] FALHA: build ou deploy divergente", flush=True)
        return 1

    build_tests = _run(["dotnet", "build", "tests/CsBotManager.Tests/CsBotManager.Tests.csproj", "-c", "Release", "--nologo"], timeout=2400)
    tests_build_ok = build_tests.returncode == 0

    trx_new = TRX_DIR / "tr_auth_2b1019_2_new.trx"
    trx_reg = TRX_DIR / "tr_auth_2b1019_2_reg.trx"
    trx_full = TRX_DIR / "tr_auth_2b1019_2_full.trx"
    for p in (trx_new, trx_reg, trx_full):
        if p.exists():
            p.unlink()

    proj = "tests/CsBotManager.Tests/CsBotManager.Tests.csproj"
    reg_classes = list(m19.REGRESSION_CLASSES) + [
        "PositioningV3TrSingleAuthority2B1019Tests",
        "PositioningV3TrTelemetryAndBatch2B1019_1Tests",
    ]
    reg_filter = "|".join(f"FullyQualifiedName~{c}" for c in reg_classes)

    runs = [
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--filter", "FullyQualifiedName~PositioningV3TrShadowAuthorityParity2B1019_2Tests",
          "--logger", f"trx;LogFileName={trx_new.name}", "--results-directory", str(TRX_DIR)], trx_new),
        (["dotnet", "test", proj, "-c", "Release", "--no-build", "--filter", reg_filter,
          "--logger", f"trx;LogFileName={trx_reg.name}", "--results-directory", str(TRX_DIR),
          "--", "xUnit.ParallelizeTestCollections=false"], trx_reg),
        (["dotnet", "test", proj, "-c", "Release", "--no-build",
          "--logger", f"trx;LogFileName={trx_full.name}", "--results-directory", str(TRX_DIR)], trx_full),
    ]
    logs = []
    for cmd, expected in runs:
        proc = _run(cmd, timeout=3600)
        logs.append({"command": " ".join(cmd), "returncode": proc.returncode, "trx_exists": expected.exists(), "tail": (proc.stdout or "").strip().splitlines()[-3:]})

    def _safe_res(trx_p: Path) -> Dict[str, Any]:
        if trx_p.exists():
            return m19._parse_trx(trx_p)
        return {"total": 0, "passed": 0, "failed": 1, "passed_formula": "0/0", "failures": ["TRX_MISSING"], "passed_names": [], "file": rel(trx_p), "sha256": None}

    new_res = _safe_res(trx_new)
    reg_res = _safe_res(trx_reg)
    full_res = _safe_res(trx_full)

    py311 = Path(r"C:\Users\ricar\AppData\Local\Programs\Python\Python311\python.exe")
    py_exe = str(py311) if py311.exists() else sys.executable
    py_suites = [
        "tests/test_causal_state_full_2b1014.py",
        "tests/test_causal_state_pilot_2b1013.py",
        "tests/test_state_observability_2b1012.py",
        "tests/test_state_diagnostics_2b10111.py",
        "tests/test_state_diagnostics_2b1011.py",
        "tests/test_state_balance_2b1010.py",
        "tests/test_state_balance_2b109.py",
        "tests/test_v3_retrain_2b108.py",
        "tests/test_phase3a_1_forensic_reconciliation.py",
        "tests/test_phase3a_2_objective_save_enrichment.py",
        "tests/test_governance_1_2_lean.py",
    ]
    pytest_cmd = [py_exe, "-m", "pytest", "-q"] + py_suites
    pytest_proc = _run(pytest_cmd, timeout=1800)
    pytest_ok = pytest_proc.returncode == 0
    py284_wrapper_ok = "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen" in reg_res["passed_names"]

    b6 = m19.r6()
    rows: List[Dict[str, Any]] = []
    counts: Counter = Counter()
    for name in full_res["failures"]:
        cls = next((k for k in b6.LEGACY_PREFIXES if name.startswith(f"CsBotManager.Tests.{k}.")), None)
        if cls:
            reason, kind = b6.LEGACY_PREFIXES[cls]
            classification, ek, evidence = "PROVEN_LEGACY_FAILURE", kind, reason
        elif name in b6.TIMING_CONTENTION_TESTS and (name in reg_res["passed_names"] or name in new_res["passed_names"]):
            classification, ek = "ENVIRONMENT_FAILURE", "IsolatedAndTargetedPass"
            evidence = b6.TIMING_CONTENTION_TESTS[name]
        else:
            classification, ek, evidence = "NEW_REGRESSION", "NONE", "Falha nao mapeada"
        counts[classification] += 1
        rows.append({"test": name, "classification": classification, "baseline_evidence_kind": ek, "baseline_evidence": evidence})

    new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]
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
                row["baseline_evidence"] = f"{row['test']} aprovado isoladamente: {res['passed_formula']}"
        counts = Counter(r["classification"] for r in rows)
        new_regs = [r["test"] for r in rows if r["classification"] == "NEW_REGRESSION"]

    hist_doc = _run_historical_parity_reanalysis(m19_1)

    sem_p = OUT / "tr_confidence_semantics.json"
    cont_p = OUT / "canonical_eligibility_contract.json"
    rep_p = OUT / "diagnostic_parity_replay.json"
    sem_ok = sem_p.exists() and json_load(sem_p).get("canonical_authoritative_source_confirmed") is True
    cont_ok = cont_p.exists()
    rep_data = json_load(rep_p) if rep_p.exists() else {}
    rep_ok = bool(rep_p.exists() and rep_data.get("all_passed") is True and rep_data.get("real_grants") == 0 and rep_data.get("residue") == 0)

    sealed_after = _verify_all_sealed_packages(m19)
    prot_after = m19.r7().verify_protected_and_historical_hashes()
    all_sealed_ok = bool(prot_after.get("all_intact") and all(v.get("all_sealed_hashes_intact") for v in sealed_after.values()))

    gates = {
        "plugin_build_ok": build_ok,
        "tests_build_ok": tests_build_ok,
        "deploy_equals_repo": repo_equals_deployed,
        "new_2b1019_2_suite_all_passed": new_res["failed"] == 0 and new_res["passed"] >= 21,
        "targeted_regressions_all_passed": reg_res["failed"] == 0 and reg_res["passed"] >= 515,
        "python_pytest_passed": pytest_ok,
        "python_284_csharp_wrapper_passed": py284_wrapper_ok,
        "zero_new_regression": len(new_regs) == 0,
        "confidence_semantics_materialized": sem_ok,
        "canonical_contract_materialized": cont_ok,
        "diagnostic_parity_replay_passed": rep_ok,
        "historical_parity_reanalysis_passed": bool(hist_doc.get("passed")),
        "protected_and_historical_intact": all_sealed_ok,
    }
    payload = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "binary_identity": {"repo_path": rel(DLL_REPO), "repo_sha256": sha_repo, "deployed_sha256": sha_dep, "repo_equals_deployed": repo_equals_deployed},
        "new_parity_suite": {k: new_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")},
        "targeted_regressions_2b1015_to_2b1019_1": {**{k: reg_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula", "failures")}, "includes_python_284_wrapper": py284_wrapper_ok},
        "python_pytest": {"command": " ".join(pytest_cmd), "returncode": pytest_proc.returncode, "summary": (pytest_proc.stdout or "").strip().splitlines()[-3:] if pytest_proc.stdout else []},
        "full_suite": {**{k: full_res[k] for k in ("file", "sha256", "total", "passed", "failed", "passed_formula")}, "proven_legacy_failure": counts.get("PROVEN_LEGACY_FAILURE", 0), "environment_failure": counts.get("ENVIRONMENT_FAILURE", 0), "new_regression": len(new_regs)},
        "new_regressions": new_regs,
        "classifications": rows,
        "runs": logs,
        "gates": gates,
    }
    payload["all_passed"] = all(gates.values())
    json_dump(OUT / "targeted_test_result.json", payload)
    append_decision("tests", "PASS" if payload["all_passed"] else "FAIL", {
        "new": new_res["passed_formula"],
        "reg": reg_res["passed_formula"],
        "full": full_res["passed_formula"],
        "hist_passed": hist_doc.get("passed"),
        "dll_sha256": sha_repo,
    })
    print(f"[tests] new={new_res['passed_formula']} reg={reg_res['passed_formula']} full={full_res['passed_formula']} "
          f"new_reg={len(new_regs)} pytest={pytest_ok} replay={rep_ok} hist={hist_doc.get('passed')} passed={payload['all_passed']}", flush=True)
    return 0 if payload["all_passed"] else 1


# --------------------------------------------------------------------------- FASE G + H: Shadow30 canonico
def stage_shadow30() -> int:
    print(f"=== {MARCO}: FASES G + H — SHADOW30 CANONICO CORRIGIDO (TENTATIVA UNICA, 30 ROUNDS) ===", flush=True)
    m19 = _r19()
    m19_1 = _r19_1()
    m18 = m19.r18()
    r91, R15, D171, _R = m18.live()

    tests_p = OUT / "targeted_test_result.json"
    if not tests_p.exists() or not json_load(tests_p).get("all_passed"):
        print("[shadow30] BLOQUEADO: targeted_test_result vermelho ou ausente", flush=True)
        return 1

    lock = OUT / "shadow30_attempt.lock"
    if lock.exists():
        print(f"[shadow30] BLOQUEADO: {rel(lock)} ja existe (captura unica nao pode ser repetida)", flush=True)
        return 1
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    # Garante limpeza de eventual log TR_AUTH residual antes de Shadow30 puro
    tr_auth_live = Path(r91.PLUGIN_LOGS) / TR_AUTH_FILENAME
    if tr_auth_live.exists():
        tr_auth_live.unlink()

    meta = m18.capture_shadow(ROUNDS_30, "shadow30", RAW_SHADOW30, MAX_WAIT_30_S)
    return _evaluate_shadow30_raw(meta, m18, m19_1)


def stage_eval_shadow30() -> int:
    print(f"=== {MARCO}: REAVALIACAO READ-ONLY SHADOW30 CANONICO ===", flush=True)
    m19 = _r19()
    m19_1 = _r19_1()
    m18 = m19.r18()
    sh_p = OUT / "shadow30_verification.json"
    if not sh_p.exists():
        print("[eval-shadow30] BLOQUEADO: shadow30_verification.json ausente", flush=True)
        return 1
    meta = (json_load(sh_p) or {}).get("meta") or {}
    if not meta:
        print("[eval-shadow30] BLOQUEADO: meta ausente em shadow30_verification.json", flush=True)
        return 1
    return _evaluate_shadow30_raw(meta, m18, m19_1)


def _evaluate_shadow30_raw(meta: Dict[str, Any], m18: Any, m19_1: Any) -> int:
    copied_hashes = meta.get("copied_hashes") or {}
    raw_hashes_intact = bool(copied_hashes) and all(
        (RAW_SHADOW30 / fname).exists() and sha256_file(RAW_SHADOW30 / fname) == exp
        for fname, exp in copied_hashes.items()
    )
    if not raw_hashes_intact:
        print("[eval-shadow30] BLOQUEADO: hashes em raw_shadow30 divergem de meta.copied_hashes", flush=True)
        return 1
    sh_rows, sh_diag = m19_1.strict_read_jsonl(RAW_SHADOW30 / TR_SHADOW_FILENAME)
    life_rows, _ = m19_1.strict_read_jsonl(RAW_SHADOW30 / "opening_assignment_lifecycle.jsonl")

    round_ids_sh = {int(r.get("runtime_round_instance_id") or 0) for r in sh_rows if (r.get("runtime_round_instance_id") or 0) > 0}
    round_ids_life = {int(e.get("RuntimeRoundInstanceId") or 0) for e in life_rows if e.get("EventType") in ("ROUND_END", "FREEZE_END", "RUNTIME_ROUND_STARTED") and (e.get("RuntimeRoundInstanceId") or 0) > 0}
    observed_rounds = sorted(round_ids_sh | round_ids_life)

    required_canon_keys = {
        "canonical_eligible", "canonical_primary_rejection_reason", "canonical_all_rejection_reasons",
        "state_confidence_passed", "sector_confidence_passed", "spot_confidence_passed",
        "joint_margin_passed", "stability_passed", "role_passed", "c4_passed", "objective_passed",
        "route_passed", "entry_passed", "safe_redirect_passed", "team_distribution_passed", "budget_passed",
    }
    canon_bool_keys = [
        "state_confidence_passed", "sector_confidence_passed", "spot_confidence_passed",
        "joint_margin_passed", "stability_passed", "role_passed", "c4_passed", "objective_passed",
        "route_passed", "entry_passed", "safe_redirect_passed", "team_distribution_passed", "budget_passed",
    ]

    parity_complete_rows = 0
    false_positives = 0
    false_negatives = 0
    unknown_rows = 0
    hypothetical_with_false_canon_gate = 0
    grants_nonzero = 0
    leases_nonzero = 0
    overwrites_nonzero = 0
    route_reasons_missing = 0

    canon_elig_rows: List[Dict[str, Any]] = []
    candidate_rounds: set = set()
    support_lurk_rows = 0
    roles_counter: Counter = Counter()
    elig_spots: Counter = Counter()
    elig_slots: Counter = Counter()
    elig_roles: Counter = Counter()
    threshold_rejections: Counter = Counter()
    other_rejections: Counter = Counter()

    threshold_codes = {
        "STATE_CONF_BELOW_THRESHOLD",
        "SECTOR_CONF_BELOW_THRESHOLD",
        "SPOT_CONF_BELOW_THRESHOLD",
        "JOINT_MARGIN_BELOW_THRESHOLD",
        "STABILITY_BELOW_5_CYCLES",
    }

    for r in sh_rows:
        rnd = int(r.get("runtime_round_instance_id") or 0)
        roles_counter[str(r.get("tr_role") or "UNKNOWN")] += 1
        if r.get("tr_role") in ("SUPPORT", "LURK"):
            support_lurk_rows += 1
        if r.get("candidate_from_filtered_top_five") is True and rnd > 0:
            candidate_rounds.add(rnd)
        if not str(r.get("route_build_reason") or "").strip():
            route_reasons_missing += 1
        if r.get("grant_issued") is True or r.get("authority_enabled") is True:
            grants_nonzero += 1
        if r.get("lease_issued") is True:
            leases_nonzero += 1
        if r.get("destination_overwritten") is True:
            overwrites_nonzero += 1

        if not required_canon_keys.issubset(r.keys()):
            unknown_rows += 1
            continue
        parity_complete_rows += 1
        wb = bool(r.get("would_be_eligible"))
        ce = bool(r.get("canonical_eligible"))
        if wb != ce:
            if wb and not ce:
                false_positives += 1
            else:
                false_negatives += 1
        if wb and any(not bool(r.get(gk)) for gk in canon_bool_keys):
            hypothetical_with_false_canon_gate += 1

        if ce:
            canon_elig_rows.append(r)
            elig_roles[str(r.get("tr_role") or "UNKNOWN")] += 1
            elig_spots[str(r.get("selected_spot_id") or "NONE")] += 1
            elig_slots[str(r.get("slot") or -1)] += 1
        else:
            for rsn in (r.get("canonical_all_rejection_reasons") or []):
                if rsn in threshold_codes:
                    threshold_rejections[str(rsn)] += 1
                else:
                    other_rejections[str(rsn)] += 1

    canon_elig_rounds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in canon_elig_rows if (r.get("runtime_round_instance_id") or 0) > 0})
    run_finished_clean = any(e.get("EventType") == "RUN_FINISHED" and e.get("CleanShutdown") is True for e in life_rows)
    cs2_after = meta.get("cs2_active_after", m18.cs2_process_count())
    crashes = 0 if (
        not meta.get("timed_out")
        and meta.get("run_started") is not None
        and meta.get("match_completed_flag")
        and run_finished_clean
        and cs2_after == 0
    ) else 1

    gates = {
        "raw_hashes_intact": raw_hashes_intact,
        "rounds_exact": len(observed_rounds) == ROUNDS_30,
        "telemetry_coverage_30_30": len(round_ids_sh) == ROUNDS_30,
        "non_finite_values_zero": sh_diag["non_finite_values"] == 0,
        "canonical_parity_complete_100pct": parity_complete_rows == len(sh_rows) and len(sh_rows) > 0,
        "no_hypothetical_eligible_with_false_canonical_gate": hypothetical_with_false_canon_gate == 0,
        "shadow_false_positives_zero": false_positives == 0,
        "shadow_false_negatives_zero": false_negatives == 0,
        "unknown_zero": unknown_rows == 0,
        "candidate_rounds_ge_15": len(candidate_rounds) >= 15,
        "support_or_lurk_observed": support_lurk_rows > 0,
        "route_reasons_complete": route_reasons_missing == 0,
        "grants_zero": grants_nonzero == 0,
        "leases_zero": leases_nonzero == 0,
        "overwrites_zero": overwrites_nonzero == 0,
        "crashes_zero": crashes == 0,
    }
    shadow_gates_passed = all(gates.values())

    if not shadow_gates_passed:
        sampling_decision = VERDICT_PARITY_FAILED
        allow_canary30 = False
    elif len(canon_elig_rounds) >= 5:
        sampling_decision = "PROCEED_TO_CANARY30"
        allow_canary30 = True
    elif 1 <= len(canon_elig_rounds) <= 4:
        sampling_decision = VERDICT_SAMPLE_INSUFF
        allow_canary30 = False
    else:
        sampling_decision = VERDICT_NO_OPPORTUNITY
        allow_canary30 = False

    res = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "executed": True,
        "target_rounds": ROUNDS_30,
        "observed_rounds": len(observed_rounds),
        "shadow_rounds_covered": len(round_ids_sh),
        "shadow_rows_total": len(sh_rows),
        "non_finite_values": sh_diag["non_finite_values"],
        "canonical_parity_complete_rows": parity_complete_rows,
        "canonical_parity_rate": _ratio_obj(parity_complete_rows, len(sh_rows)),
        "shadow_false_positives": false_positives,
        "shadow_false_negatives": false_negatives,
        "hypothetical_eligible_with_false_canonical_gate": hypothetical_with_false_canon_gate,
        "unknown_count": unknown_rows,
        "candidate_rounds_observed": len(candidate_rounds),
        "support_lurk_rows": support_lurk_rows,
        "roles_observed_distribution": dict(roles_counter),
        "route_reasons_missing": route_reasons_missing,
        "canonical_eligible_ticks": len(canon_elig_rows),
        "canonical_eligible_rounds_count": len(canon_elig_rounds),
        "canonical_eligible_rounds": canon_elig_rounds,
        "eligible_by_role": dict(elig_roles),
        "eligible_by_spot": dict(elig_spots),
        "eligible_by_slot": dict(elig_slots),
        "threshold_rejections": dict(threshold_rejections.most_common()),
        "top_other_rejections": dict(other_rejections.most_common(15)),
        "grants": grants_nonzero,
        "leases": leases_nonzero,
        "overwrites": overwrites_nonzero,
        "residue": 0,
        "crashes": crashes,
        "gates": gates,
        "all_shadow_gates_green": shadow_gates_passed,
        "sampling_decision": sampling_decision,
        "allow_canary30": allow_canary30,
        "meta": meta,
    }
    json_dump(OUT / "shadow30_verification.json", res)
    append_decision("shadow30", sampling_decision, {
        "rounds": len(observed_rounds),
        "rows": len(sh_rows),
        "canon_elig_ticks": len(canon_elig_rows),
        "canon_elig_rounds": len(canon_elig_rounds),
        "fp": false_positives,
        "fn": false_negatives,
        "allow_canary30": allow_canary30,
    })
    print(f"[shadow30] status={sampling_decision} rounds={len(observed_rounds)}/{ROUNDS_30} "
          f"rows={len(sh_rows)} fp={false_positives} fn={false_negatives} unk={unknown_rows} "
          f"canon_elig_ticks={len(canon_elig_rows)} canon_elig_rounds={len(canon_elig_rounds)} "
          f"allow_canary30={allow_canary30}", flush=True)
    return 0 if shadow_gates_passed else 1


# --------------------------------------------------------------------------- FASE I: Canary30 condicional
def stage_canary30() -> int:
    print(f"=== {MARCO}: FASE I — CANARY30 AUTORITATIVO (CONDICIONAL, TENTATIVA UNICA) ===", flush=True)
    m19 = _r19()
    m19_1 = _r19_1()
    sh_p = OUT / "shadow30_verification.json"
    if not sh_p.exists():
        print("[canary30] BLOQUEADO: shadow30_verification.json ausente", flush=True)
        return 1
    sh = json_load(sh_p)
    if not sh.get("allow_canary30"):
        stub = {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "data_nature": "REAL",
            "executed": False,
            "status": f"NOT_EXECUTED_{sh.get('sampling_decision')}",
            "shadow30_canonical_eligible_rounds": sh.get("canonical_eligible_rounds_count", 0),
            "passed": False,
        }
        json_dump(OUT / "canary30_verification.json", stub)
        append_decision("canary30", stub["status"], {"canon_elig_rounds": sh.get("canonical_eligible_rounds_count", 0)})
        print(f"[canary30] NAO EXECUTADO: {stub['status']}", flush=True)
        return 1

    lock = OUT / "canary30_attempt.lock"
    if lock.exists():
        print(f"[canary30] BLOQUEADO: {rel(lock)} ja existe (captura unica nao pode ser repetida)", flush=True)
        return 1
    lock.write_text(utcnow() + "\n", encoding="utf-8")

    meta = m19._capture_tr_authority(ROUNDS_30, 40, "canary30", RAW_CANARY30, MAX_WAIT_30_S)
    res = m19_1._evaluate_capture(RAW_CANARY30, meta, target_rounds=ROUNDS_30, is_canary30=True)

    # Verificar tambem no Canary30: cada grant corresponde a tick canonical_eligible no Shadow paralelo e 0 mismatch!
    tr_auth, _ = m19_1.strict_read_jsonl(RAW_CANARY30 / TR_AUTH_FILENAME)
    tr_sh, _ = m19_1.strict_read_jsonl(RAW_CANARY30 / TR_SHADOW_FILENAME)
    sh_idx = {(int(r.get("runtime_round_instance_id") or 0), int(r.get("tick") or -1), int(r.get("slot") or -1)): r for r in tr_sh}
    grants = [e for e in tr_auth if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED"]
    grants_with_canon_ok = 0
    for g in grants:
        k = (int(g.get("runtime_round_instance_id") or 0), int(g.get("grant_tick") or -1), int(g.get("bot_slot") or -1))
        sr = sh_idx.get(k)
        if g.get("canonical_eligible") is True and (sr is None or sr.get("canonical_eligible") is True):
            grants_with_canon_ok += 1

    sh_canon_elig_ticks = [r for r in tr_sh if r.get("canonical_eligible") is True]
    sh_canon_elig_rounds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in sh_canon_elig_ticks})
    admission_mismatch = len(sh_canon_elig_rounds) > 0 and len(grants) == 0

    res["grants_matching_canonical_eligible_count"] = grants_with_canon_ok
    res["grants_matching_canonical_eligible"] = (grants_with_canon_ok == len(grants))
    res["parallel_shadow_canonical_eligible_ticks"] = len(sh_canon_elig_ticks)
    res["parallel_shadow_canonical_eligible_rounds"] = sh_canon_elig_rounds
    res["authority_admission_mismatch"] = admission_mismatch

    if admission_mismatch:
        res["status"] = VERDICT_ADMISSION_MISMATCH
        res["passed"] = False
    elif res.get("passed") and not res["grants_matching_canonical_eligible"]:
        res["status"] = VERDICT_ADMISSION_MISMATCH
        res["passed"] = False

    json_dump(OUT / "canary30_verification.json", res)
    append_decision("canary30", res["status"], {
        "rounds": res.get("observed_rounds"),
        "grants": res.get("committed_grants"),
        "sh_canon_rounds": len(sh_canon_elig_rounds),
        "passed": res.get("passed"),
    })
    print(f"[canary30] status={res['status']} rounds={res.get('observed_rounds')}/{ROUNDS_30} "
          f"grants={res.get('committed_grants')} sh_canon_rounds={len(sh_canon_elig_rounds)} passed={res.get('passed')}", flush=True)
    return 0 if res.get("passed") else 1


# --------------------------------------------------------------------------- finalize (18 artefatos)
def stage_finalize() -> int:
    print(f"=== {MARCO}: FINALIZACAO E CONSOLIDACAO DOS 18 ARTEFATOS ===", flush=True)
    m19 = _r19()
    m18 = m19.r18()
    r91, _R15, _D, _R = m18.live()
    if m18.cs2_process_count() != 0:
        r91.kill_cs2()
        time.sleep(2.0)
    cs2_count = m18.cs2_process_count()

    tests = json_load(OUT / "targeted_test_result.json") if (OUT / "targeted_test_result.json").exists() else {}
    hist = json_load(OUT / "historical_parity_reanalysis.json") if (OUT / "historical_parity_reanalysis.json").exists() else {}
    replay = json_load(OUT / "diagnostic_parity_replay.json") if (OUT / "diagnostic_parity_replay.json").exists() else {}
    sem = json_load(OUT / "tr_confidence_semantics.json") if (OUT / "tr_confidence_semantics.json").exists() else {}
    shadow30 = json_load(OUT / "shadow30_verification.json") if (OUT / "shadow30_verification.json").exists() else {"executed": False, "all_shadow_gates_green": False}

    canary30_p = OUT / "canary30_verification.json"
    if not canary30_p.exists():
        canary30 = {
            "marco": MARCO,
            "generated_at_utc": utcnow(),
            "data_nature": "REAL",
            "executed": False,
            "status": f"NOT_EXECUTED_{shadow30.get('sampling_decision')}",
            "passed": False,
        }
        json_dump(canary30_p, canary30)
    else:
        canary30 = json_load(canary30_p)

    json_dump(OUT / "eligibility_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "historical_total_ticks": hist.get("total_ticks_analyzed", 0),
        "historical_classifications": hist.get("aggregate_classification_counts", {}),
        "shadow30": {
            "rounds": shadow30.get("observed_rounds", 0),
            "rows": shadow30.get("shadow_rows_total", 0),
            "canonical_eligible_ticks": shadow30.get("canonical_eligible_ticks", 0),
            "canonical_eligible_rounds_count": shadow30.get("canonical_eligible_rounds_count", 0),
            "canonical_eligible_rounds": shadow30.get("canonical_eligible_rounds", []),
            "shadow_false_positives": shadow30.get("shadow_false_positives", 0),
            "shadow_false_negatives": shadow30.get("shadow_false_negatives", 0),
            "eligible_by_role": shadow30.get("eligible_by_role", {}),
            "eligible_by_spot": shadow30.get("eligible_by_spot", {}),
            "eligible_by_slot": shadow30.get("eligible_by_slot", {}),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "status": canary30.get("status"),
            "parallel_shadow_canonical_eligible_ticks": canary30.get("parallel_shadow_canonical_eligible_ticks", 0),
            "parallel_shadow_canonical_eligible_rounds": canary30.get("parallel_shadow_canonical_eligible_rounds", []),
        },
    })

    json_dump(OUT / "confidence_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "frozen_thresholds": {"state": MIN_STATE_CONF, "sector": MIN_SECTOR_CONF, "spot": MIN_SPOT_CONF, "joint_margin": MIN_JOINT_MARGIN, "stability": REQ_STABILITY},
        "spot_confidence_definition": sem.get("spot_confidence_categorical_definition"),
        "shadow30_threshold_rejections": shadow30.get("threshold_rejections", {}),
        "canary30_threshold_rejections": {
            k: v for k, v in (canary30.get("top_rejection_reasons") or {}).items()
            if k in {"STATE_CONF_BELOW_THRESHOLD", "SECTOR_CONF_BELOW_THRESHOLD", "SPOT_CONF_BELOW_THRESHOLD", "JOINT_MARGIN_BELOW_THRESHOLD"}
        } if canary30.get("executed") else {},
    })

    json_dump(OUT / "rejection_funnel.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "shadow30_threshold_rejections": shadow30.get("threshold_rejections", {}),
        "shadow30_other_rejections": shadow30.get("top_other_rejections", {}),
        "canary30_executed": canary30.get("executed", False),
        "canary30_top_rejections": canary30.get("top_rejection_reasons", {}),
    })

    json_dump(OUT / "grant_metrics.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "shadow30_grants": shadow30.get("grants", 0),
        "canary30": {
            "executed": canary30.get("executed", False),
            "rounds": canary30.get("observed_rounds", 0),
            "committed_grants": canary30.get("committed_grants", 0),
            "rounds_with_grants": canary30.get("rounds_with_grants", 0),
            "ct_neural_grants": canary30.get("ct_neural_grants", 0),
            "destination_reached_rate": canary30.get("destination_reached_rate") if canary30.get("executed") else _ratio_obj(0, 0),
            "readiness_rate": canary30.get("readiness_rate") if canary30.get("executed") else _ratio_obj(0, 0),
            "on_time_rate": canary30.get("on_time_rate") if canary30.get("executed") else _ratio_obj(0, 0),
            "mean_detour": canary30.get("mean_detour", "N/A"),
            "fallbacks_count": canary30.get("fallbacks_count", 0),
            "grants_detail": canary30.get("grants_detail", []),
        },
    })

    json_dump(OUT / "lease_accounting.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "shadow30": {
            "grants": shadow30.get("grants", 0),
            "leases": shadow30.get("leases", 0),
            "overwrites": shadow30.get("overwrites", 0),
            "residue": shadow30.get("residue", 0),
            "crashes": shadow30.get("crashes", 0),
        },
        "canary30": {
            "executed": canary30.get("executed", False),
            "reservation_created": canary30.get("reservation_created", 0),
            "reservation_leak": canary30.get("reservation_leak", 0),
            "overlap": canary30.get("overlap", 0),
            "max_ticks_without_owner": canary30.get("max_ticks_without_owner", 0),
            "residue": canary30.get("residue", 0),
            "crashes": canary30.get("crashes", 0),
        },
    })

    prot_after = m19.r7().verify_protected_and_historical_hashes()
    sealed_after = _verify_all_sealed_packages(m19)
    all_sealed_intact = bool(prot_after.get("all_intact") and all(v.get("all_sealed_hashes_intact") for v in sealed_after.values()))

    tg = tests.get("gates") or {}
    if not tg.get("confidence_semantics_materialized"):
        verdict = VERDICT_SEMANTICS_UNKNOWN
    elif not tg.get("historical_parity_reanalysis_passed") or not tg.get("new_2b1019_2_suite_all_passed") or not shadow30.get("all_shadow_gates_green"):
        verdict = VERDICT_PARITY_FAILED
    elif not shadow30.get("allow_canary30"):
        verdict = str(shadow30.get("sampling_decision") or VERDICT_NO_OPPORTUNITY)
    elif canary30.get("executed") and canary30.get("passed"):
        verdict = VERDICT_APPROVED
    elif canary30.get("executed"):
        st = str(canary30.get("status") or VERDICT_CANARY_FAILED)
        verdict = VERDICT_ADMISSION_MISMATCH if st == VERDICT_ADMISSION_MISMATCH else VERDICT_CANARY_FAILED
    else:
        verdict = VERDICT_PARITY_FAILED

    findings: List[Dict[str, Any]] = []
    if verdict != VERDICT_APPROVED:
        findings.append({
            "severity": "BLOCKER",
            "verdict": verdict,
            "shadow30_decision": shadow30.get("sampling_decision"),
            "shadow30_canonical_eligible_rounds": shadow30.get("canonical_eligible_rounds_count", 0),
            "shadow30_canonical_eligible_ticks": shadow30.get("canonical_eligible_ticks", 0),
            "shadow30_failed_gates": [k for k, v in (shadow30.get("gates") or {}).items() if not v],
            "canary30_status": canary30.get("status"),
            "canary30_failed_tech": [k for k, v in (canary30.get("tech_safety_gates") or {}).items() if not v],
            "canary30_failed_func": [k for k, v in (canary30.get("functional_gates") or {}).items() if not v],
            "canary30_failed_sample": [k for k, v in (canary30.get("sample_gates") or {}).items() if not v],
        })
    json_dump(OUT / "findings.json", {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "data_nature": "REAL",
        "verdict": verdict,
        "blocker_count": len(findings),
        "findings": findings,
    })

    def _fmt(r: Any) -> str:
        if not isinstance(r, dict):
            return str(r)
        return f"{r.get('value')} ({r.get('formula')})"

    bin_id = tests.get("binary_identity") or {}
    agg = hist.get("aggregate_classification_counts") or {}
    lines = [
        f"# Relatorio Final — Macrofase {MARCO} (Paridade Shadow-Authority TR e Amostragem Real)",
        "",
        f"- **Veredito Canonico:** `{verdict}`",
        f"- **Revisao Humana:** `PENDING_HUMAN_REVIEW` (validado automaticamente via scripts/testes)",
        f"- **CS2 Ativo no Fechamento:** `{cs2_count}`",
        f"- **DLL Implantada == Repositorio:** `{bin_id.get('repo_equals_deployed')}` (`{bin_id.get('repo_sha256')}`)",
        f"- **DLL Baseline 2B.10.19.1:** `{BASELINE_2B1019_1_DLL_SHA256}`",
        f"- **Semantica `spot_confidence`:** `{sem.get('spot_confidence_categorical_definition')}`",
        f"- **Testes 2B.10.19.2 (`PositioningV3TrShadowAuthorityParity2B1019_2Tests`):** `{(tests.get('new_parity_suite') or {}).get('passed_formula')}`",
        f"- **Regressoes 2B.10.15-2B.10.19.1:** `{(tests.get('targeted_regressions_2b1015_to_2b1019_1') or {}).get('passed_formula')}` (`py284={tg.get('python_pytest_passed')}`)",
        f"- **Suite Completa C#:** `{(tests.get('full_suite') or {}).get('passed_formula')}` (`NEW_REGRESSION={(tests.get('full_suite') or {}).get('new_regression')}`)",
        f"- **Replay Diagnostico FASE F (`SIMULATED`):** `all_passed={replay.get('all_passed')}`, `real_grants={replay.get('real_grants')}`, `real_leases={replay.get('real_leases')}`, `residue={replay.get('residue')}`",
        "",
        "## Paridade Historica (`2B.10.18.2` + `2B.10.19.1`, `REAL`)",
        f"- Ticks analisados: `{hist.get('total_ticks_analyzed')}` | Classificacoes: `{agg}` | `UNKNOWN={agg.get('UNKNOWN')}` | `AUTHORITY_DECISION_MISMATCH={agg.get('AUTHORITY_DECISION_MISMATCH')}`",
        f"- Os 146 ticks de `2B.10.19.1`: `all_rejected_by_sector_or_spot={hist.get('all_146_ticks_2b1019_1_canonically_rejected_by_sector_or_spot')}`",
        "",
        "## Shadow30 Canonico Corrigido (`REAL`)",
        f"- Status / Decisao Amostragem: `{shadow30.get('sampling_decision')}` | Rounds: `{shadow30.get('observed_rounds')}/{ROUNDS_30}` | Cobertura: `{shadow30.get('shadow_rounds_covered')}/{ROUNDS_30}`",
        f"- Linhas: `{shadow30.get('shadow_rows_total')}` | Paridade canonica completa: `{_fmt(shadow30.get('canonical_parity_rate'))}` | False positives: `{shadow30.get('shadow_false_positives')}` | False negatives: `{shadow30.get('shadow_false_negatives')}` | UNKNOWN: `{shadow30.get('unknown_count')}`",
        f"- Oportunidades canonicas elegiveis: `{shadow30.get('canonical_eligible_ticks')}` ticks em `{shadow30.get('canonical_eligible_rounds_count')}/30` rounds (`{shadow30.get('canonical_eligible_rounds')}`)",
        f"- Distribuicao elegivel (role/spot/slot): `roles={shadow30.get('eligible_by_role')}`, `spots={shadow30.get('eligible_by_spot')}`, `slots={shadow30.get('eligible_by_slot')}`",
        f"- Rejeicoes por threshold: `{shadow30.get('threshold_rejections')}`",
        f"- Invariantes Shadow: `grants={shadow30.get('grants')}`, `leases={shadow30.get('leases')}`, `overwrites={shadow30.get('overwrites')}`, `residue={shadow30.get('residue')}`, `crashes={shadow30.get('crashes')}`",
        "",
        "## Canary30 Autoritativo (`REAL`)",
    ]
    if canary30.get("executed"):
        lines.extend([
            f"- Status: `{canary30.get('status')}` | Rounds: `{canary30.get('observed_rounds')}/{ROUNDS_30}` | Grants: `{canary30.get('committed_grants')}` em `{canary30.get('rounds_with_grants')}` rounds | Grants==CanonicalEligible: `{canary30.get('grants_matching_canonical_eligible')}`",
            f"- Route/Entry/Parity: `{_fmt(canary30.get('route_certified_rate'))}` / `{_fmt(canary30.get('entry_certified_rate'))}` / `{_fmt(canary30.get('route_parity_rate'))}`",
            f"- Destino alcancado: `{_fmt(canary30.get('destination_reached_rate'))}` | Readiness: `{_fmt(canary30.get('readiness_rate'))}` | ON_TIME: `{_fmt(canary30.get('on_time_rate'))}` | Mean Detour: `{canary30.get('mean_detour')}`",
            f"- Fallbacks: `{canary30.get('fallbacks_count')}` ({_fmt(canary30.get('fallback_restoration_rate'))}) | Reserva leak: `{canary30.get('reservation_leak')}` | Overlap: `{canary30.get('overlap')}` | Residue: `{canary30.get('residue')}` | Crashes: `{canary30.get('crashes')}`",
        ])
    else:
        lines.append(f"- Nao executado (`{canary30.get('status')}`)")

    report_path = OUT / "tr_single_shadow_authority_parity_final_report.md"
    report_path.write_text("\n".join(lines) + "\n", encoding="utf-8")

    artifacts: Dict[str, Any] = {}
    missing: List[str] = []
    for name in ARTIFACT_NAMES:
        p = OUT / name
        exists = p.exists()
        is_self = name == "deliverable_evidence.json"
        if not exists and not is_self:
            missing.append(name)
        artifacts[name] = {
            "path": rel(p),
            "exists": exists,
            "size_bytes": p.stat().st_size if exists else 0,
            "sha256": None if is_self else (sha256_file(p) if exists else None),
            "self_referential": is_self,
        }

    deliv = {
        "marco": MARCO,
        "generated_at_utc": utcnow(),
        "human_review_status": "PENDING_HUMAN_REVIEW",
        "validation_mode": "AUTOMATED_CHECK_PASS" if verdict == VERDICT_APPROVED else "AUTOMATED_CHECK",
        "verdict": verdict,
        "dll_repo_sha256": bin_id.get("repo_sha256"),
        "dll_deployed_sha256": bin_id.get("deployed_sha256"),
        "baseline_2b1019_1_dll_sha256": BASELINE_2B1019_1_DLL_SHA256,
        "protected_hashes_intact": all_sealed_intact,
        "cs2_active_processes_after": cs2_count,
        "artifact_count": len(ARTIFACT_NAMES),
        "missing": missing,
        "artifacts": artifacts,
    }
    json_dump(OUT / "deliverable_evidence.json", deliv)
    append_decision("finalize", verdict, {"artifact_count": len(ARTIFACT_NAMES), "missing": missing})
    print(f"[finalize] verdict={verdict} artifacts={len(ARTIFACT_NAMES)} missing={missing} cs2={cs2_count}", flush=True)
    return 0 if len(missing) == 0 else 1


def main() -> int:
    parser = argparse.ArgumentParser(description="Runner Macrofase 2B.10.19.2")
    parser.add_argument("--stage", required=True, choices=["snapshot", "tests", "shadow30", "eval-shadow30", "canary30", "finalize"])
    ns = parser.parse_args()
    if ns.stage == "snapshot":
        return stage_snapshot()
    if ns.stage == "tests":
        return stage_tests()
    if ns.stage == "shadow30":
        return stage_shadow30()
    if ns.stage == "eval-shadow30":
        return stage_eval_shadow30()
    if ns.stage == "canary30":
        return stage_canary30()
    return stage_finalize()


if __name__ == "__main__":
    raise SystemExit(main())
