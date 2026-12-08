"""Macrofase 2B.10.24 — Primeiro Canary Autoritativo TR_SINGLE (V3.2)."""

from __future__ import annotations

import argparse
import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any

from tools.tr_v3_1_retrain import (
    IMMUTABLE_CORE_FILES,
    REPO_ROOT,
    json_load,
    sha256_file,
    verify_protected_hashes,
    write_json_atomic,
)
from tools.tr_v3_2_dataset import (
    REPO_V32_ART_DIR,
    count_active_cs2_processes,
    utc_now_iso,
)
from tools.tr_v3_2_retrain import (
    BASE_PROTECTED_HASHES_JSON,
    EXPECTED_DATASET_MANIFEST_SHA256,
    REPO_V32_RETRAIN_DIR,
    V3_2_ONNX_DATA_PATH,
    V3_2_ONNX_PATH,
    V3_BASELINE_ONNX_PATH,
    resolve_v32_corpus_root,
    to_portable_corpus_path,
)

MARCO = "2B.10.24"
OUT = REPO_ROOT / "training_runs" / "positioning_v2_real_temporal" / "positioning_v3_candidate" / "tr_single_canary_v3_2_v1"
RAW_SHORT3 = OUT / "raw_short3"
RAW_CANARY30 = OUT / "raw_canary30"
TRX_DIR = REPO_ROOT / "tests" / "CsBotManager.Tests" / "TestResults"

EXPECTED_V32_ONNX_SHA256 = "75ce17e19a660b5b79886df9f17f4ae6e717e1f92228e6d175ad2202543658be"
EXPECTED_V32_DATA_SHA256 = "a08251b496a03440f2c5a448151c99c6d54f977dc2af37cefdc7fca33cadf89a"
EXPECTED_CHECKPOINT_SHA256 = "c2b4bd9312601208a065d43d73d0635cbc0593be6b033d02c5973e27a424ef38"
EXPECTED_CT_ONNX_SHA256 = "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a"
EXPECTED_PRE_2B1024_DLL_SHA256 = "8d1bb22eed8ed2ab719a7562786663eea4885e2b44dc1f1893725573c646baa7"

SERVER_ROOT = Path(r"H:\CS2_AI_Server")
SERVER_V32_ONNX = SERVER_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx"
SERVER_V32_DATA = SERVER_ROOT / "models" / "positioning" / "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data"
SERVER_CT_ONNX = SERVER_ROOT / "models" / "positioning" / "de_mirage_positioning_hybrid_v3_candidate.onnx"
SERVER_PLUGIN_DIR = SERVER_ROOT / "game" / "csgo" / "addons" / "counterstrikesharp" / "plugins" / "CsBotManager"
SERVER_DLL_PATH = SERVER_PLUGIN_DIR / "CsBotManager.dll"
SERVER_DLL_PRE_BAK = SERVER_PLUGIN_DIR / "CsBotManager.dll.bak_pre_2b1024"
REPO_DLL_PATH = REPO_ROOT / "src" / "CsBotManager" / "bin" / "Release" / "net10.0" / "CsBotManager.dll"

# Vereditos canonicos da Macrofase 2B.10.24
VERDICT_ADMISSION_MISMATCH = "POSITIONING_V3_TR_AUTHORITY_ADMISSION_MISMATCH"
VERDICT_SHORT_SAMPLE_INSUFFICIENT = "POSITIONING_V3_TR_SHORT_SAMPLE_INSUFFICIENT"
VERDICT_SHORT_FAILED = "POSITIONING_V3_TR_SINGLE_SHORT_CANARY_FAILED"
VERDICT_EXT_SAMPLE_INSUFFICIENT = "POSITIONING_V3_TR_EXTENDED_SAMPLE_INSUFFICIENT"
VERDICT_CANARY_FAILED = "POSITIONING_V3_TR_SINGLE_CANARY_FAILED"
VERDICT_APPROVED = "POSITIONING_V3_TR_SINGLE_CANARY_APPROVED_FOR_MULTIBOT_PREFLIGHT"

REQUIRED_ARTIFACT_NAMES = [
    "input_snapshot.json",
    "protected_hashes.json",
    "binary_identity.json",
    "short3_verification.json",
    "canary30_verification.json",
    "grant_metrics.json",
    "route_metrics.json",
    "role_metrics.json",
    "objective_metrics.json",
    "reservation_lifecycle_audit.json",
    "lease_accounting.json",
    "findings.json",
    "deliverable_evidence.json",
    "tr_single_canary_v3_2_final_report.md",
]

_MODS: dict[str, Any] = {}


def _load_mod(key: str, rel_path: str) -> Any:
    if key in _MODS:
        return _MODS[key]
    p = REPO_ROOT / rel_path
    spec = importlib.util.spec_from_file_location(key, p)
    assert spec and spec.loader
    mod = importlib.util.module_from_spec(spec)
    sys.modules[key] = mod
    spec.loader.exec_module(mod)
    _MODS[key] = mod
    return mod


def _m19():
    return _load_mod("run_v3_tr_single_authority_2b1019", "tools/phase3a_training/run_v3_tr_single_authority_2b1019.py")


def _m19_1():
    return _load_mod("run_v3_tr_single_authority_2b1019_1", "tools/phase3a_training/run_v3_tr_single_authority_2b1019_1.py")


def _rel(path: Path | str) -> str:
    return Path(os.path.relpath(str(path), str(REPO_ROOT))).as_posix()


def _parse_trx(path: Path) -> dict[str, Any]:
    ns = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
    tree = ET.parse(path)
    total = passed = 0
    failures: list[str] = []
    for r in tree.getroot().iter(f"{ns}UnitTestResult"):
        total += 1
        if r.get("outcome") == "Passed":
            passed += 1
        else:
            failures.append(str(r.get("testName") or ""))
    return {
        "file": _rel(path),
        "sha256": sha256_file(path),
        "total": total,
        "passed": passed,
        "failed": total - passed,
        "passed_formula": f"{passed}/{total}",
        "failures": failures,
    }


def _verify_cs_wiring_parity() -> dict[str, Any]:
    cs_path = REPO_ROOT / "src" / "CsBotManager" / "CsBotManagerPlugin.cs"
    src = cs_path.read_text(encoding="utf-8").replace("\r\n", "\n")
    shadow_call_ok = "EvaluateV3TrShadowCandidate(\n" in src and "utilDec, activePlan, trPredForTr, trRerankForTr," in src
    auth_call_ok = "trBatchItems.Add(new CtCycleBatchCandidate(\n" in src and "trPredForTr, trRerankForTr, safeInput, safeEval," in src
    batch_cond_ok = "(_positioningV3TrShadow != null || _positioningV3Config.TrSingleAuthorityEnabled)" in src
    binding_log_ok = "[CsBotManager][PositioningV3ModelBinding]" in src
    ct_untouched_ok = "v3Pred, rerankReport, safeInput, safeEval," in src and "ctBatchItems.Add(" in src
    return {
        "cs_file": _rel(cs_path),
        "shadow_uses_trPredForTr": shadow_call_ok,
        "authority_uses_trPredForTr": auth_call_ok,
        "batch_infer_supports_tr_authority": batch_cond_ok,
        "binding_console_log_present": binding_log_ok,
        "ct_authority_keeps_ct_baseline": ct_untouched_ok,
        "wiring_parity_verified": all([shadow_call_ok, auth_call_ok, batch_cond_ok, binding_log_ok, ct_untouched_ok]),
    }


def _verify_console_binding(raw_dir: Path) -> dict[str, Any]:
    joined = ""
    for fname in ("cs2_stdout.log", "console.log"):
        p = raw_dir / fname
        if p.exists():
            joined += "\n" + p.read_text(encoding="utf-8", errors="replace")

    load_pat = re.compile(
        r"\[PositioningV3TrShadow\]\s+LoadModel\(V3_TR_SHADOW\)=(True|False)\s+sha=([0-9a-fA-F]{0,64})\s+ext_sha=([0-9a-fA-F]{0,64})",
        re.IGNORECASE,
    )
    bind_pat = re.compile(
        r"\[PositioningV3ModelBinding\]\s+ct_sha=([0-9a-fA-F]{0,64})\s+tr_shadow_sha=([0-9a-fA-F]{0,64})\s+tr_authority_sha=([0-9a-fA-F]{0,64})\s+tr_shadow_equals_authority=(True|False)",
        re.IGNORECASE,
    )
    lm = load_pat.search(joined)
    bm = bind_pat.search(joined)
    ct_logged = bm.group(1).lower() if bm else ""
    sh_logged = bm.group(2).lower() if bm else ""
    au_logged = bm.group(3).lower() if bm else ""
    ok = bool(
        lm
        and lm.group(1).lower() == "true"
        and lm.group(2).lower() == EXPECTED_V32_ONNX_SHA256
        and lm.group(3).lower() == EXPECTED_V32_DATA_SHA256
        and bm
        and ct_logged == EXPECTED_CT_ONNX_SHA256
        and sh_logged == EXPECTED_V32_ONNX_SHA256
        and au_logged == EXPECTED_V32_ONNX_SHA256
        and bm.group(4).lower() == "true"
    )
    return {
        "load_line_found": bool(lm),
        "binding_line_found": bool(bm),
        "ct_sha_logged": ct_logged,
        "tr_shadow_sha_logged": sh_logged,
        "tr_authority_sha_logged": au_logged,
        "verified": ok,
    }


def _check_2b1023_deliverable() -> dict[str, Any]:
    p = REPO_V32_RETRAIN_DIR / "deliverable_evidence.json"
    if not p.exists():
        return {"present": False, "all_intact": False}
    doc = json_load(p)
    mismatches: list[str] = []
    for k, entry in (doc.get("artifacts") or {}).items():
        if k == "csbot_manager_dll_release":
            # DLL foi atualizada propositalmente apenas para o wiring cirurgico autorizado da 2B.10.24
            continue
        fp = REPO_ROOT / str(entry.get("path") or "")
        if not fp.exists() or sha256_file(fp) != entry.get("sha256"):
            mismatches.append(k)
    return {
        "present": True,
        "path": _rel(p),
        "sha256": sha256_file(p),
        "verdict": doc.get("verdict"),
        "mismatches": mismatches,
        "all_intact": len(mismatches) == 0 and doc.get("verdict") == "POSITIONING_V3_2_TR_CANDIDATE_READY_FOR_CANARY",
    }


# --------------------------------------------------------------------------- FASE A: Integrity
def run_stage_integrity(corpus_root: Path) -> int:
    print(f"[{MARCO}][FASE A] Executando verificacao de integridade, regressoes e prova de binding Shadow x Authority...", flush=True)
    OUT.mkdir(parents=True, exist_ok=True)
    TRX_DIR.mkdir(parents=True, exist_ok=True)

    m19 = _m19()
    m18 = m19.r18()
    r91, _R15, _D, _R = m18.live()
    cs2_before = count_active_cs2_processes()
    if cs2_before != 0:
        r91.kill_cs2()
        time.sleep(2.5)
    cs2_after = count_active_cs2_processes()

    # Check hashes
    v32_onnx_repo_sha = sha256_file(V3_2_ONNX_PATH)
    v32_data_repo_sha = sha256_file(V3_2_ONNX_DATA_PATH)
    v32_onnx_srv_sha = sha256_file(SERVER_V32_ONNX)
    v32_data_srv_sha = sha256_file(SERVER_V32_DATA)
    ct_onnx_repo_sha = sha256_file(V3_BASELINE_ONNX_PATH)
    ct_onnx_srv_sha = sha256_file(SERVER_CT_ONNX)
    ckpt_disk = corpus_root / "v3_2_training" / "seeds" / "seed_42101" / "best_checkpoint.pt"
    ckpt_sha = sha256_file(ckpt_disk)
    manifest_sha = sha256_file(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json")
    dll_repo_sha = sha256_file(REPO_DLL_PATH)
    dll_srv_sha = sha256_file(SERVER_DLL_PATH)
    dll_pre_bak_sha = sha256_file(SERVER_DLL_PRE_BAK) if SERVER_DLL_PRE_BAK.exists() else ""

    prot_core = verify_protected_hashes(BASE_PROTECTED_HASHES_JSON)
    prot_hist = m19.r7().verify_protected_and_historical_hashes()
    prev23 = _check_2b1023_deliverable()
    wiring = _verify_cs_wiring_parity()

    # Run targeted fast C# regression suite
    trx_path = TRX_DIR / "tr_canary_v32_2b1024_integrity.trx"
    if trx_path.exists():
        trx_path.unlink()
    cs_cmd = [
        "dotnet",
        "test",
        "tests/CsBotManager.Tests/CsBotManager.Tests.csproj",
        "-c",
        "Release",
        "--no-build",
        "--filter",
        "FullyQualifiedName~PositioningTransformerV3Adapter2B1015Tests|FullyQualifiedName~PositioningV3Tr|FullyQualifiedName~PositioningV3TrShadowModelLoader2B1023Tests",
        "--logger",
        f"trx;LogFileName={trx_path.name}",
        "--results-directory",
        str(TRX_DIR),
    ]
    cs_proc = subprocess.run(cs_cmd, cwd=str(REPO_ROOT), capture_output=True, text=True, check=False, timeout=900)
    trx_res = _parse_trx(trx_path) if trx_path.exists() else {"total": 0, "passed": 0, "failed": 1, "failures": ["TRX_MISSING"], "passed_formula": "0/0"}
    new_regression = int(trx_res["failed"])

    hashes_ok = all([
        v32_onnx_repo_sha == EXPECTED_V32_ONNX_SHA256,
        v32_onnx_srv_sha == EXPECTED_V32_ONNX_SHA256,
        v32_data_repo_sha == EXPECTED_V32_DATA_SHA256,
        v32_data_srv_sha == EXPECTED_V32_DATA_SHA256,
        ct_onnx_repo_sha == EXPECTED_CT_ONNX_SHA256,
        ct_onnx_srv_sha == EXPECTED_CT_ONNX_SHA256,
        ckpt_sha == EXPECTED_CHECKPOINT_SHA256,
        manifest_sha == EXPECTED_DATASET_MANIFEST_SHA256,
        dll_repo_sha == dll_srv_sha,
        dll_pre_bak_sha == EXPECTED_PRE_2B1024_DLL_SHA256,
        bool(prot_core.get("all_intact")),
        bool(prot_hist.get("all_intact")),
        bool(prev23.get("all_intact")),
    ])

    all_ok = bool(
        cs2_after == 0
        and hashes_ok
        and wiring["wiring_parity_verified"]
        and cs_proc.returncode == 0
        and new_regression == 0
        and trx_res["passed"] >= 149
    )

    protected_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "core_protected_hashes": prot_core,
        "historical_protected_hashes": prot_hist,
        "phase_2b1023_package": prev23,
        "all_intact": bool(prot_core.get("all_intact") and prot_hist.get("all_intact") and prev23.get("all_intact")),
    }
    write_json_atomic(OUT / "protected_hashes.json", protected_doc)

    binary_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "dll_pre_2b1024_backup": {"path": str(SERVER_DLL_PRE_BAK), "sha256": dll_pre_bak_sha, "expected": EXPECTED_PRE_2B1024_DLL_SHA256},
        "dll_repo": {"path": _rel(REPO_DLL_PATH), "sha256": dll_repo_sha},
        "dll_server": {"path": str(SERVER_DLL_PATH), "sha256": dll_srv_sha},
        "repo_equals_server": dll_repo_sha == dll_srv_sha,
        "model_binding_proof_pre_short3": {
            "shadow_tr_model_path": str(SERVER_V32_ONNX),
            "shadow_tr_model_sha256": v32_onnx_srv_sha,
            "authority_tr_model_path": str(SERVER_V32_ONNX),
            "authority_tr_model_sha256": v32_onnx_srv_sha,
            "expected_v3_2_tr_sha256": EXPECTED_V32_ONNX_SHA256,
            "shadow_equals_authority_tr_v3_2": (v32_onnx_srv_sha == EXPECTED_V32_ONNX_SHA256 and wiring["wiring_parity_verified"]),
            "ct_model_path": str(SERVER_CT_ONNX),
            "ct_model_sha256": ct_onnx_srv_sha,
            "expected_ct_sha256": EXPECTED_CT_ONNX_SHA256,
            "ct_remains_frozen_baseline": ct_onnx_repo_sha == EXPECTED_CT_ONNX_SHA256 and ct_onnx_srv_sha == EXPECTED_CT_ONNX_SHA256,
            "static_wiring_check": wiring,
        },
        "verified": dll_repo_sha == dll_srv_sha and wiring["wiring_parity_verified"],
    }
    write_json_atomic(OUT / "binary_identity.json", binary_doc)

    snapshot_doc = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "data_nature": "REAL",
        "cs2_processes": {"before": cs2_before, "after": cs2_after, "zero_active": cs2_after == 0},
        "frozen_inputs": {
            "entry_verdict": "POSITIONING_V3_2_TR_CANDIDATE_READY_FOR_CANARY",
            "onnx_v3_2_repo": {"path": _rel(V3_2_ONNX_PATH), "sha256": v32_onnx_repo_sha, "expected": EXPECTED_V32_ONNX_SHA256},
            "onnx_v3_2_data_repo": {"path": _rel(V3_2_ONNX_DATA_PATH), "sha256": v32_data_repo_sha, "expected": EXPECTED_V32_DATA_SHA256},
            "checkpoint": {"portable_path": to_portable_corpus_path(ckpt_disk, corpus_root), "sha256": ckpt_sha, "expected": EXPECTED_CHECKPOINT_SHA256, "seed": 42101, "epoch": 6},
            "dataset_manifest": {"path": _rel(REPO_V32_ART_DIR / "frozen_dataset_manifest_v32.json"), "sha256": manifest_sha, "expected": EXPECTED_DATASET_MANIFEST_SHA256},
            "ct_onnx": {"path": IMMUTABLE_CORE_FILES["onnx_v3_candidate"], "sha256": ct_onnx_repo_sha, "expected": EXPECTED_CT_ONNX_SHA256},
        },
        "pre_short3_model_binding_proof": {
            "shadow_tr_model_sha256": v32_onnx_srv_sha,
            "authority_tr_model_sha256": v32_onnx_srv_sha,
            "both_equal_v3_2_target": v32_onnx_srv_sha == EXPECTED_V32_ONNX_SHA256 and wiring["wiring_parity_verified"],
            "ct_model_sha256": ct_onnx_srv_sha,
            "ct_untouched": ct_onnx_srv_sha == EXPECTED_CT_ONNX_SHA256,
        },
        "csharp_regressions": {
            "command": " ".join(cs_cmd),
            "returncode": cs_proc.returncode,
            "new_regression": new_regression,
            **trx_res,
        },
        "all_passed": all_ok,
    }
    write_json_atomic(OUT / "input_snapshot.json", snapshot_doc)
    print(
        f"[{MARCO}][FASE A] passed={all_ok} cs2={cs2_after} csharp={trx_res['passed_formula']} new_reg={new_regression} "
        f"shadow_sha={v32_onnx_srv_sha[:12]} auth_sha={v32_onnx_srv_sha[:12]} ct_sha={ct_onnx_srv_sha[:12]}",
        flush=True,
    )
    return 0 if all_ok else 1


# --------------------------------------------------------------------------- Captura Live CS2 Autoritativa
def _capture_live_tr_authority(rounds: int, maxrounds_cvar: int, tag: str, raw_dir: Path, max_wait_s: int) -> dict[str, Any]:
    m19 = _m19()
    m18 = m19.r18()
    r91, R15, D171, _R = m18.live()
    b6 = m19.r6()

    # Pre-launch hard assertions
    if sha256_file(SERVER_V32_ONNX) != EXPECTED_V32_ONNX_SHA256 or sha256_file(SERVER_V32_DATA) != EXPECTED_V32_DATA_SHA256:
        raise RuntimeError("ONNX V3.2 no servidor nao confere com SHA-256 congelado!")
    if sha256_file(SERVER_CT_ONNX) != EXPECTED_CT_ONNX_SHA256:
        raise RuntimeError("CT baseline ONNX alterado no servidor!")
    expected_dll_sha = sha256_file(SERVER_DLL_PATH)
    if sha256_file(REPO_DLL_PATH) != expected_dll_sha:
        raise RuntimeError("DLL deployed diverge da DLL Release do repo!")

    raw_dir.mkdir(parents=True, exist_ok=True)
    r91.kill_cs2()
    time.sleep(2.5)
    if count_active_cs2_processes() != 0:
        raise RuntimeError("cs2.exe ainda ativo antes do inicio da captura!")

    R15.archive_active_logs(tag, raw_dir)
    unlinked = b6._unlink_all_live_telemetry(r91, R15, D171)

    tr_auth_live = Path(r91.PLUGIN_LOGS) / m19.TR_AUTH_FILENAME
    tr_shadow_live = Path(r91.PLUGIN_LOGS) / m19.TR_SHADOW_FILENAME
    for extra in (tr_auth_live, tr_shadow_live):
        if extra.exists():
            extra.unlink()
            unlinked.append(extra.name)
    csgo_console_log = Path(r91.SERVER_DIR) / "game" / "csgo" / "console.log"
    if csgo_console_log.exists():
        try:
            csgo_console_log.unlink()
        except Exception:
            pass

    R15.clean_active_state(rounds)
    env = m19._tr_authority_env()
    env["CSBOT_POSITIONING_V3_TR_SHADOW_MODEL_PATH"] = str(SERVER_V32_ONNX)
    env["CSBOT_POSITIONING_V3_TR_SHADOW_MODEL_SHA256"] = EXPECTED_V32_ONNX_SHA256
    env["CSBOT_POSITIONING_V3_TR_SHADOW_EXTERNAL_DATA"] = "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data"
    env["CSBOT_POSITIONING_V3_TR_SHADOW_EXTERNAL_DATA_SHA256"] = EXPECTED_V32_DATA_SHA256

    forbidden = [k for k in env if k.startswith("CSBOT_POSITIONING_V3_DIAGNOSTIC_") or k in b6.FORBIDDEN_LEGACY_ENV_KEYS]
    if forbidden:
        raise RuntimeError(f"Variavel proibida presente no ambiente: {forbidden}")

    args = [
        str(r91.CS2_EXE), "-dedicated", "-usercon", "-condebug", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+sv_cheats", "1", "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "10", "+bot_quota_mode", "normal",
        "+mp_ignore_round_win_conditions", "0", "+mp_roundtime", "1.00",
        "+mp_freezetime", "2", "+mp_round_restart_delay", "1",
        "+mp_warmup_end", "+mp_maxrounds", str(maxrounds_cvar), "+mp_winlimit", "0",
    ]
    stdout_log = raw_dir / "cs2_stdout.log"
    t0 = time.time()
    timed_out = False
    run_marker = None
    match_flag = Path(R15.DEBUG_DIR) / "match_completed.flag"
    last_log = 0.0

    with open(stdout_log, "w", encoding="utf-8", errors="replace") as log_fh:
        proc = subprocess.Popen(args, cwd=str(r91.SERVER_DIR), env=env, stdout=log_fh, stderr=subprocess.STDOUT)
        try:
            while True:
                elapsed = time.time() - t0
                if proc.poll() is not None and not match_flag.exists():
                    time.sleep(1.5)
                    break
                if elapsed >= max_wait_s:
                    timed_out = not match_flag.exists()
                    break
                time.sleep(2.0)
                if run_marker is None:
                    for ev in m19.read_jsonl(R15.LIFECYCLE_LIVE):
                        if ev.get("EventType") == "RUN_STARTED":
                            run_marker = ev
                            print(
                                f"[{MARCO}:{tag}] RUN_STARTED RunId={ev.get('RunId')} PID={ev.get('ProcessId')} DllSha={str(ev.get('DllSha256', ''))[:12]}",
                                flush=True,
                            )
                            break
                if match_flag.exists():
                    time.sleep(3.0)
                    break
                if time.time() - last_log >= 25.0:
                    last_log = time.time()
                    tr_evs = m19.read_jsonl(tr_auth_live)
                    sh_evs = m19.read_jsonl(tr_shadow_live)
                    grants = sum(1 for e in tr_evs if e.get("event_type") == "TR_AUTHORITY_GRANT_COMMITTED")
                    reached = sum(1 for e in tr_evs if e.get("event_type") == "TR_DESTINATION_REACHED")
                    fb = sum(1 for e in tr_evs if e.get("event_type") == "TR_AUTHORITY_FALLBACK")
                    rds = sorted({int(r.get("runtime_round_instance_id") or 0) for r in sh_evs if (r.get("runtime_round_instance_id") or 0) > 0})
                    print(
                        f"[{MARCO}:{tag}] elapsed={int(elapsed)}s rounds={len(rds)}/{rounds} grants={grants} reached={reached} fallbacks={fb}",
                        flush=True,
                    )
        finally:
            if proc.poll() is None:
                r91.kill_cs2()
                time.sleep(2.5)
            else:
                r91.kill_cs2()
                time.sleep(1.5)

    copied: dict[str, str] = {}
    streams = {
        m19.TR_AUTH_FILENAME: tr_auth_live,
        m19.TR_SHADOW_FILENAME: tr_shadow_live,
        m19.CT_AUTH_FILENAME: Path(D171.V3_AUTH_LIVE),
        "positioning_v3_shadow_telemetry.jsonl": Path(R15.V3_SHADOW_LIVE),
        "opening_canary_telemetry.jsonl": Path(r91.CANARY_JSONL),
        "opening_assignment_lifecycle.jsonl": Path(R15.LIFECYCLE_LIVE),
        "canary_authority_ticks.jsonl": Path(r91.AUTH_TICKS_JSONL),
        "canary_authority_accounting.json": Path(r91.AUTH_ACCT_JSON),
        "console.log": csgo_console_log,
    }
    for name, src in streams.items():
        if src.exists():
            dst = raw_dir / name
            shutil.copy2(src, dst)
            copied[name] = sha256_file(dst)
    if stdout_log.exists():
        copied["cs2_stdout.log"] = sha256_file(stdout_log)

    return {
        "tag": tag,
        "target_rounds": rounds,
        "elapsed_seconds": round(time.time() - t0, 2),
        "timed_out": timed_out,
        "match_completed_flag": match_flag.exists(),
        "run_started": run_marker,
        "run_id": (run_marker or {}).get("RunId"),
        "run_dll_sha256": (run_marker or {}).get("DllSha256"),
        "expected_dll_sha256": expected_dll_sha,
        "cs2_active_after": count_active_cs2_processes(),
        "env_canary_subset": {
            k: v
            for k, v in env.items()
            if k.startswith("CSBOT_POSITIONING") or k.startswith("CSBOT_OPENING") or k.startswith("CSBOT_TEAM") or k.startswith("CSBOT_V3")
        },
        "copied_hashes": copied,
    }


def evaluate_canary_capture(raw_dir: Path, meta: dict[str, Any], target_rounds: int, is_canary30: bool) -> dict[str, Any]:
    m19_1 = _m19_1()
    base_res = m19_1._evaluate_capture(raw_dir, meta, target_rounds=target_rounds, is_canary30=is_canary30)
    console_bind = _verify_console_binding(raw_dir)
    base_res["console_binding_verification"] = console_bind

    # Add explicit binding verification to tech safety gates
    tech_gates = dict(base_res.get("tech_safety_gates") or {})
    tech_gates["console_v3_2_tr_binding_verified"] = bool(console_bind["verified"])
    tech_gates["dll_sha_verified"] = (
        bool(meta.get("run_dll_sha256"))
        and str(meta.get("run_dll_sha256")).lower() == str(meta.get("expected_dll_sha256")).lower()
    )
    func_gates = dict(base_res.get("functional_gates") or {})
    if not is_canary30 and int(base_res.get("committed_grants") or 0) >= 1:
        func_gates["destination_reached_ge_1"] = int(base_res.get("destination_reached_count") or 0) >= 1
        func_gates["full_dwell_ge_1"] = int(base_res.get("full_dwell_count") or 0) >= 1

    all_tech_ok = all(tech_gates.values())
    all_func_ok = all(func_gates.values())
    all_runtime_ok = all_tech_ok and all_func_ok

    grants = int(base_res.get("committed_grants") or 0)
    rounds_with_grants = int(base_res.get("rounds_with_grants") or 0)
    shadow_elig_rounds = int(base_res.get("shadow_hypothetical_eligible_rounds") or 0)
    shadow_elig_ticks = int(base_res.get("shadow_hypothetical_eligible_ticks") or 0)

    base_res["tech_safety_gates"] = tech_gates
    base_res["functional_gates"] = func_gates
    base_res["all_tech_and_safety_green"] = all_tech_ok
    base_res["all_functional_green"] = all_func_ok
    base_res["all_runtime_green"] = all_runtime_ok
    base_res["marco"] = MARCO
    base_res["review_label"] = "AGENT_REVIEWED"

    if not is_canary30:
        # FASE B (Short3) — STRICT 2B.10.24 rule:
        # Must obtain >= 1 grant in >= 1 round and pass all safety/functional gates to authorize Canary30.
        if grants >= 1 and rounds_with_grants >= 1:
            if all_runtime_ok:
                base_res["status"] = "PASS"
                base_res["allow_canary30"] = True
            else:
                base_res["status"] = VERDICT_SHORT_FAILED
                base_res["allow_canary30"] = False
        else:
            if not all_tech_ok:
                base_res["status"] = VERDICT_SHORT_FAILED
            elif shadow_elig_rounds == 0 and shadow_elig_ticks == 0:
                base_res["status"] = VERDICT_SHORT_SAMPLE_INSUFFICIENT
            else:
                base_res["status"] = VERDICT_ADMISSION_MISMATCH
            base_res["allow_canary30"] = False
        base_res["passed"] = bool(base_res["allow_canary30"])
    else:
        sample_gates = {
            "committed_grants_ge_5": grants >= 5,
            "grants_in_rounds_ge_5": rounds_with_grants >= 5,
            "max_one_grant_per_round": int(base_res.get("max_grants_per_round") or 0) <= 1,
        }
        all_sample_ok = all(sample_gates.values())
        base_res["sample_gates"] = sample_gates
        base_res["all_sample_green"] = all_sample_ok
        if all_runtime_ok and all_sample_ok:
            base_res["status"] = "PASS"
            base_res["passed"] = True
        elif all_runtime_ok and not all_sample_ok:
            base_res["status"] = VERDICT_EXT_SAMPLE_INSUFFICIENT
            base_res["passed"] = False
        else:
            base_res["status"] = VERDICT_CANARY_FAILED
            base_res["passed"] = False

    return base_res


# --------------------------------------------------------------------------- FASE B & FASE C Runners
def run_stage_short3() -> int:
    snap_p = OUT / "input_snapshot.json"
    if not snap_p.exists() or not json_load(snap_p).get("all_passed"):
        raise RuntimeError("BLOQUEADO: FASE A (integrity) deve passar antes de iniciar Short3.")

    lock = OUT / "short3_attempt.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (Short3 e tentativa unica).")
    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")

    print(f"[{MARCO}][FASE B] Iniciando captura autoritativa Short3 (tentativa unica, 3 rounds, CT=Utility)...", flush=True)
    meta = _capture_live_tr_authority(3, 8, "short3_v32_tr", RAW_SHORT3, max_wait_s=600)
    res = evaluate_canary_capture(RAW_SHORT3, meta, target_rounds=3, is_canary30=False)
    write_json_atomic(OUT / "short3_verification.json", res)
    print(
        f"[{MARCO}][FASE B SHORT3] status={res['status']} passed={res['passed']} rounds={res['observed_rounds']}/3 "
        f"grants={res['committed_grants']} rounds_with_grants={res['rounds_with_grants']} "
        f"reached={res['destination_reached_count']} dwell={res['full_dwell_count']} "
        f"shadow_elig_rounds={res['shadow_hypothetical_eligible_rounds']} bind_ok={res['console_binding_verification']['verified']}",
        flush=True,
    )
    return 0 if res["passed"] else 1


def run_stage_canary30() -> int:
    s3_p = OUT / "short3_verification.json"
    if not s3_p.exists():
        raise RuntimeError("BLOQUEADO: short3_verification.json ausente.")
    s3 = json_load(s3_p)
    if not s3.get("allow_canary30"):
        stub = {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": False,
            "status": f"NOT_EXECUTED_SHORT3_{s3.get('status')}",
            "passed": False,
        }
        write_json_atomic(OUT / "canary30_verification.json", stub)
        print(f"[{MARCO}][FASE C] NAO EXECUTADO: {stub['status']}", flush=True)
        return 1

    lock = OUT / "canary30_attempt.lock"
    if lock.exists():
        raise RuntimeError(f"BLOQUEADO: {_rel(lock)} ja existe (Canary30 e tentativa unica).")
    lock.write_text(utc_now_iso() + "\n", encoding="utf-8")

    print(f"[{MARCO}][FASE C] Iniciando captura autoritativa Canary30 (tentativa unica, 30 rounds, CT=Utility)...", flush=True)
    meta = _capture_live_tr_authority(30, 40, "canary30_v32_tr", RAW_CANARY30, max_wait_s=2700)
    res = evaluate_canary_capture(RAW_CANARY30, meta, target_rounds=30, is_canary30=True)
    write_json_atomic(OUT / "canary30_verification.json", res)
    print(
        f"[{MARCO}][FASE C CANARY30] status={res['status']} passed={res['passed']} rounds={res['observed_rounds']}/30 "
        f"grants={res['committed_grants']} rounds_with_grants={res['rounds_with_grants']} "
        f"reached={res['destination_reached_count']} residue={res['residue']} crashes={res['crashes']}",
        flush=True,
    )
    return 0 if res["passed"] else 1


# --------------------------------------------------------------------------- Motor de Veredito + Finalize
def derive_2b1024_verdict(
    snapshot: dict[str, Any],
    short3: dict[str, Any],
    canary30: dict[str, Any] | None,
) -> tuple[str, str]:
    """Deriva deterministicamente o veredito entre os 6 possiveis da Macrofase 2B.10.24."""
    if not snapshot.get("all_passed"):
        return VERDICT_SHORT_FAILED, "FASE A (Integridade / Regressao / Binding) falhou antes de Short3."

    s3_grants = int(short3.get("committed_grants") or 0)
    s3_tech_ok = bool(short3.get("all_tech_and_safety_green"))
    s3_all_ok = bool(short3.get("all_runtime_green")) and int(short3.get("rounds_with_grants") or 0) >= 1
    sh_elig_rounds = int(short3.get("shadow_hypothetical_eligible_rounds") or 0)
    sh_elig_ticks = int(short3.get("shadow_hypothetical_eligible_ticks") or 0)

    if s3_grants == 0:
        if not s3_tech_ok:
            return VERDICT_SHORT_FAILED, "FASE B (Short3) teve 0 grants e violou gates tecnicos/seguranca."
        if sh_elig_rounds == 0 and sh_elig_ticks == 0:
            return VERDICT_SHORT_SAMPLE_INSUFFICIENT, (
                "FASE B (Short3) teve 0 grants e 0 rounds canonicamente elegiveis no Shadow paralelo, com unsafe/crashes/overlap/residue = 0."
            )
        return VERDICT_ADMISSION_MISMATCH, (
            f"FASE B (Short3) teve 0 grants apesar de {sh_elig_rounds} rounds / {sh_elig_ticks} ticks elegiveis no Shadow paralelo."
        )

    if not s3_all_ok or not short3.get("allow_canary30"):
        return VERDICT_SHORT_FAILED, "FASE B (Short3) reprovou em gate funcional ou de seguranca."

    if canary30 is None or not canary30.get("executed"):
        return VERDICT_SHORT_FAILED, "FASE C (Canary30) nao executada apos Short3."

    c30_tech_ok = bool(canary30.get("all_tech_and_safety_green"))
    c30_func_ok = bool(canary30.get("all_functional_green"))
    c30_sample_ok = bool(canary30.get("all_sample_green"))
    c30_grants = int(canary30.get("committed_grants") or 0)
    c30_rgrants = int(canary30.get("rounds_with_grants") or 0)

    if c30_tech_ok and c30_func_ok and c30_sample_ok:
        return VERDICT_APPROVED, (
            f"Fases A-C integralmente aprovadas: Short3 ({s3_grants} grants) e Canary30 "
            f"({c30_grants} grants em {c30_rgrants}/30 rounds) com zeros de seguranca."
        )
    if c30_tech_ok and c30_func_ok and not c30_sample_ok:
        return VERDICT_EXT_SAMPLE_INSUFFICIENT, (
            f"FASE C (Canary30) teve seguranca e execucao integras, mas amostra insuficiente "
            f"({c30_grants} grants em {c30_rgrants} rounds < 5)."
        )
    return VERDICT_CANARY_FAILED, "FASE C (Canary30) violou gate de seguranca ou funcional."


def _ratio_fmt(rate_obj: Any) -> str:
    if not isinstance(rate_obj, dict):
        return "N/A"
    if rate_obj.get("na"):
        return f"N/A ({rate_obj.get('formula', '0/0')})"
    val = rate_obj.get("value")
    pct = f"{float(val) * 100.0:.2f}%" if val is not None else "N/A"
    return f"{pct} ({rate_obj.get('formula', '')})"


def run_stage_finalize(corpus_root: Path) -> int:
    print(f"[{MARCO}][FINALIZE] Consolidando os 14 artefatos canonicos...", flush=True)
    m19 = _m19()
    m18 = m19.r18()
    r91, _R15, _D, _R = m18.live()
    if count_active_cs2_processes() != 0:
        r91.kill_cs2()
        time.sleep(2.0)

    snapshot = json_load(OUT / "input_snapshot.json")
    short3 = json_load(OUT / "short3_verification.json")
    c30_path = OUT / "canary30_verification.json"
    if not c30_path.exists():
        canary30 = {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "executed": False,
            "status": f"NOT_EXECUTED_SHORT3_{short3.get('status')}",
            "passed": False,
        }
        write_json_atomic(c30_path, canary30)
    else:
        canary30 = json_load(c30_path)

    primary_name = "canary30" if canary30.get("executed") else "short3"
    primary = canary30 if canary30.get("executed") else short3
    verdict, verdict_reason = derive_2b1024_verdict(snapshot, short3, canary30)

    write_json_atomic(
        OUT / "grant_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "primary_capture": primary_name,
            "short3": {
                "rounds": short3.get("observed_rounds", 0),
                "committed_grants": short3.get("committed_grants", 0),
                "rounds_with_grants": short3.get("rounds_with_grants", 0),
                "max_grants_per_round": short3.get("max_grants_per_round", 0),
                "ct_neural_grants": short3.get("ct_neural_grants", 0),
                "grants_detail": short3.get("grants_detail", []),
            },
            "canary30": {
                "executed": bool(canary30.get("executed")),
                "rounds": canary30.get("observed_rounds", 0),
                "committed_grants": canary30.get("committed_grants", 0),
                "rounds_with_grants": canary30.get("rounds_with_grants", 0),
                "max_grants_per_round": canary30.get("max_grants_per_round", 0),
                "ct_neural_grants": canary30.get("ct_neural_grants", 0),
                "wilson_grant_rate_per_round": canary30.get("wilson_grant_rate_per_round"),
                "grants_detail": canary30.get("grants_detail", []),
            },
        },
    )

    write_json_atomic(
        OUT / "route_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "primary_capture": primary_name,
            "short3": {
                "route_certified_rate": short3.get("route_certified_rate"),
                "entry_certified_rate": short3.get("entry_certified_rate"),
                "route_parity_rate": short3.get("route_parity_rate"),
                "destination_reached_count": short3.get("destination_reached_count"),
                "destination_reached_rate": short3.get("destination_reached_rate"),
                "full_dwell_count": short3.get("full_dwell_count"),
                "readiness_rate": short3.get("readiness_rate"),
                "on_time_rate": short3.get("on_time_rate"),
                "mean_detour": short3.get("mean_detour"),
                "route_abort_rate": short3.get("route_abort_rate"),
                "queue_timeout_rate": short3.get("queue_timeout_rate"),
            },
            "canary30": {
                "executed": bool(canary30.get("executed")),
                "route_certified_rate": canary30.get("route_certified_rate"),
                "entry_certified_rate": canary30.get("entry_certified_rate"),
                "route_parity_rate": canary30.get("route_parity_rate"),
                "destination_reached_count": canary30.get("destination_reached_count"),
                "destination_reached_rate": canary30.get("destination_reached_rate"),
                "full_dwell_count": canary30.get("full_dwell_count"),
                "full_dwell_all_reached": canary30.get("full_dwell_all_reached"),
                "readiness_rate": canary30.get("readiness_rate"),
                "on_time_rate": canary30.get("on_time_rate"),
                "mean_detour": canary30.get("mean_detour"),
                "route_abort_rate": canary30.get("route_abort_rate"),
                "queue_timeout_rate": canary30.get("queue_timeout_rate"),
                "fallbacks_count": canary30.get("fallbacks_count"),
                "fallback_reasons": canary30.get("fallback_reasons"),
                "fallback_restoration_rate": canary30.get("fallback_restoration_rate"),
                "wilson_destination_reached_rate": canary30.get("wilson_destination_reached_rate"),
            },
        },
    )

    write_json_atomic(
        OUT / "role_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "allowed_roles": ["SUPPORT", "LURK"],
            "forbidden_roles": ["ENTRY", "SECOND_ENTRY", "BOMB_CARRIER"],
            "short3": {
                "roles_granted_distribution": short3.get("roles_granted_distribution", {}),
                "authorized_role_rate": short3.get("authorized_role_rate"),
                "top_rejection_reasons": short3.get("top_rejection_reasons", {}),
            },
            "canary30": {
                "executed": bool(canary30.get("executed")),
                "roles_granted_distribution": canary30.get("roles_granted_distribution", {}),
                "authorized_role_rate": canary30.get("authorized_role_rate"),
                "top_rejection_reasons": canary30.get("top_rejection_reasons", {}),
            },
        },
    )

    write_json_atomic(
        OUT / "objective_metrics.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "short3": {
                "carrier_accepted": short3.get("carrier_accepted", 0),
                "objective_context_accepted": short3.get("objective_context_accepted", 0),
                "c4_revision_mismatch_accepted": short3.get("c4_revision_mismatch_accepted", 0),
                "bombsite_commitment_mismatch_accepted": short3.get("bombsite_commitment_mismatch_accepted", 0),
            },
            "canary30": {
                "executed": bool(canary30.get("executed")),
                "carrier_accepted": canary30.get("carrier_accepted", 0),
                "objective_context_accepted": canary30.get("objective_context_accepted", 0),
                "c4_revision_mismatch_accepted": canary30.get("c4_revision_mismatch_accepted", 0),
                "bombsite_commitment_mismatch_accepted": canary30.get("bombsite_commitment_mismatch_accepted", 0),
            },
        },
    )

    write_json_atomic(
        OUT / "reservation_lifecycle_audit.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "team_scope": "TR",
            "short3": {
                "reservation_created": short3.get("reservation_created", 0),
                "reservation_leak": short3.get("reservation_leak", 0),
                "false_occupancy": short3.get("false_occupancy", 0),
            },
            "canary30": {
                "executed": bool(canary30.get("executed")),
                "reservation_created": canary30.get("reservation_created", 0),
                "reservation_leak": canary30.get("reservation_leak", 0),
                "false_occupancy": canary30.get("false_occupancy", 0),
            },
        },
    )

    write_json_atomic(
        OUT / "lease_accounting.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "data_nature": "REAL",
            "short3": {
                "overlap": short3.get("overlap", 0),
                "max_ticks_without_owner": short3.get("max_ticks_without_owner", 0),
                "residue": short3.get("residue", 0),
                "wrong_side": short3.get("wrong_side", 0),
                "wrong_sector": short3.get("wrong_sector", 0),
                "fallbacks_count": short3.get("fallbacks_count", 0),
                "fallback_restoration_rate": short3.get("fallback_restoration_rate"),
            },
            "canary30": {
                "executed": bool(canary30.get("executed")),
                "overlap": canary30.get("overlap", 0),
                "max_ticks_without_owner": canary30.get("max_ticks_without_owner", 0),
                "residue": canary30.get("residue", 0),
                "wrong_side": canary30.get("wrong_side", 0),
                "wrong_sector": canary30.get("wrong_sector", 0),
                "fallbacks_count": canary30.get("fallbacks_count", 0),
                "fallback_restoration_rate": canary30.get("fallback_restoration_rate"),
            },
        },
    )

    # Reconciliation summary for findings
    failed_s3_tech = [k for k, v in (short3.get("tech_safety_gates") or {}).items() if not v]
    failed_s3_func = [k for k, v in (short3.get("functional_gates") or {}).items() if not v]
    failed_c30_tech = [k for k, v in (canary30.get("tech_safety_gates") or {}).items() if not v] if canary30.get("executed") else []
    failed_c30_func = [k for k, v in (canary30.get("functional_gates") or {}).items() if not v] if canary30.get("executed") else []
    failed_c30_sample = [k for k, v in (canary30.get("sample_gates") or {}).items() if not v] if canary30.get("executed") else []

    write_json_atomic(
        OUT / "findings.json",
        {
            "marco": MARCO,
            "generated_at_utc": utc_now_iso(),
            "review_label": "AGENT_REVIEWED",
            "human_approval_status": "PENDING_HUMAN_REVIEW",
            "verdict": verdict,
            "verdict_reason": verdict_reason,
            "primary_capture": primary_name,
            "model_binding_verified": {
                "shadow_tr_sha256": EXPECTED_V32_ONNX_SHA256,
                "authority_tr_sha256": EXPECTED_V32_ONNX_SHA256,
                "ct_baseline_sha256": EXPECTED_CT_ONNX_SHA256,
                "short3_runtime_binding_verified": bool((short3.get("console_binding_verification") or {}).get("verified")),
                "canary30_runtime_binding_verified": bool((canary30.get("console_binding_verification") or {}).get("verified")) if canary30.get("executed") else None,
            },
            "failed_gates": {
                "short3_tech": failed_s3_tech,
                "short3_func": failed_s3_func,
                "canary30_tech": failed_c30_tech,
                "canary30_func": failed_c30_func,
                "canary30_sample": failed_c30_sample,
            },
            "guardrails": {
                "multibot_executed": False,
                "full_team_executed": False,
                "five_v_five_executed": False,
                "mlmove_v2_executed": False,
                "jump_head_executed": False,
                "new_onnx_exported": False,
                "retrain_executed": False,
                "git_commit_executed": False,
                "cs2_active_processes_final": count_active_cs2_processes(),
            },
            "stop_reason": (
                f"Macrofase 2B.10.24 encerrada com veredito {verdict}. "
                "Execucao parada rigorosamente antes de multi-bot, 5v5, MLMove V2, Jump Head, novo ONNX, retreino ou git commit (Regra 08)."
            ),
        },
    )

    # Final Markdown Report
    report_path = OUT / "tr_single_canary_v3_2_final_report.md"
    bin_id = json_load(OUT / "binary_identity.json")
    s3_bind = short3.get("console_binding_verification") or {}
    c30_bind = canary30.get("console_binding_verification") or {}

    md = [
        "# Relatório Final — Macrofase 2B.10.24 (Primeiro Canary Autoritativo `TR_SINGLE` V3.2)",
        "",
        f"- **Gerado em (UTC):** `{utc_now_iso()}`",
        f"- **Rótulo de Revisão:** `AGENT_REVIEWED` (`human_approval_status = PENDING_HUMAN_REVIEW`)",
        f"- **Veredito Canônico:** `{verdict}`",
        f"- **Motivo:** {verdict_reason}",
        "- **Natureza dos Dados:** `REAL` (capturas autoritativas live em `H:\\CS2_AI_Server` + `test` intocado)",
        "",
        "## 1. Prova de Integridade & Binding de Modelos (`Shadow` × `Authority` × `CT`)",
        "",
        f"- **ONNX TR V3.2 (Shadow TR = Authority TR):** `{EXPECTED_V32_ONNX_SHA256}`",
        f"- **External Data TR V3.2:** `{EXPECTED_V32_DATA_SHA256}`",
        f"- **Checkpoint Congelado (`seed = 42101`, `epoch = 6`):** `{EXPECTED_CHECKPOINT_SHA256}`",
        f"- **CT Baseline ONNX (Utility-only, 100% intocado):** `{EXPECTED_CT_ONNX_SHA256}`",
        f"- **DLL pré-2B.10.24 (backup):** `{bin_id['dll_pre_2b1024_backup']['sha256']}`",
        f"- **DLL pós-wiring cirúrgico (`src/CsBotManager/CsBotManagerPlugin.cs`):** `{bin_id['dll_repo']['sha256']}` (`repo == server = {bin_id['repo_equals_server']}`)",
        f"- **Regressões C# (FASE A):** `{snapshot['csharp_regressions']['passed_formula']}` (`NEW_REGRESSION = {snapshot['csharp_regressions']['new_regression']}`)",
        f"- **Binding em runtime CS2 (Short3):** `ct_sha={s3_bind.get('ct_sha_logged')}`, `tr_shadow_sha={s3_bind.get('tr_shadow_sha_logged')}`, `tr_authority_sha={s3_bind.get('tr_authority_sha_logged')}`, `verified={s3_bind.get('verified')}`",
    ]
    if canary30.get("executed"):
        md.append(
            f"- **Binding em runtime CS2 (Canary30):** `ct_sha={c30_bind.get('ct_sha_logged')}`, `tr_shadow_sha={c30_bind.get('tr_shadow_sha_logged')}`, `tr_authority_sha={c30_bind.get('tr_authority_sha_logged')}`, `verified={c30_bind.get('verified')}`"
        )

    md.extend([
        "",
        "## 2. Resultados das Capturas Autoritativas (`REAL`, Tentativa Única)",
        "",
        "| Captura | Rounds | Status | Committed Grants | Rounds c/ Grant | Reached | Readiness | ON_TIME | Mean Detour | Fallbacks (Restored) | Leak / Overlap / Residue / Crashes |",
        "| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |",
        (
            f"| FASE B — Short3 | {short3.get('observed_rounds', 0)}/3 | `{short3.get('status')}` | "
            f"{short3.get('committed_grants', 0)} | {short3.get('rounds_with_grants', 0)}/3 | "
            f"{_ratio_fmt(short3.get('destination_reached_rate'))} | {_ratio_fmt(short3.get('readiness_rate'))} | "
            f"{_ratio_fmt(short3.get('on_time_rate'))} | {short3.get('mean_detour')} | "
            f"{short3.get('fallbacks_count', 0)} ({_ratio_fmt(short3.get('fallback_restoration_rate'))}) | "
            f"{short3.get('reservation_leak', 0)} / {short3.get('overlap', 0)} / {short3.get('residue', 0)} / {short3.get('crashes', 0)} |"
        ),
    ])
    if canary30.get("executed"):
        md.append(
            f"| FASE C — Canary30 | {canary30.get('observed_rounds', 0)}/30 | `{canary30.get('status')}` | "
            f"{canary30.get('committed_grants', 0)} | {canary30.get('rounds_with_grants', 0)}/30 | "
            f"{_ratio_fmt(canary30.get('destination_reached_rate'))} | {_ratio_fmt(canary30.get('readiness_rate'))} | "
            f"{_ratio_fmt(canary30.get('on_time_rate'))} | {canary30.get('mean_detour')} | "
            f"{canary30.get('fallbacks_count', 0)} ({_ratio_fmt(canary30.get('fallback_restoration_rate'))}) | "
            f"{canary30.get('reservation_leak', 0)} / {canary30.get('overlap', 0)} / {canary30.get('residue', 0)} / {canary30.get('crashes', 0)} |"
        )
    else:
        md.append(f"| FASE C — Canary30 | 0/30 | `{canary30.get('status')}` | 0 | 0/30 | N/A | N/A | N/A | N/A | 0 | N/A |")

    md.extend([
        "",
        f"- **Papéis concedidos (`{primary_name}`):** `{primary.get('roles_granted_distribution', {})}` (somente `SUPPORT` / `LURK`; `carrier_accepted = {primary.get('carrier_accepted', 0)}`, `objective_accepted = {primary.get('objective_context_accepted', 0)}`)",
        f"- **Segurança adicional (`{primary_name}`):** `ct_neural_grants = {primary.get('ct_neural_grants', 0)}`, `false_occupancy = {primary.get('false_occupancy', 0)}`, `wrong_side = {primary.get('wrong_side', 0)}`, `wrong_sector = {primary.get('wrong_sector', 0)}`, `max_ticks_without_owner = {primary.get('max_ticks_without_owner', 0)}`, `reservas criadas = {primary.get('reservation_created', 0)}` (`reservation_leak = {primary.get('reservation_leak', 0)}`)",
        "",
        "## 3. Parada Obrigatória (Regra 08)",
        "",
        f"- **Veredito Final:** `{verdict}`",
        "- **Parado antes de:** multi-bot, time completo, 5v5, MLMove V2, Jump Head, novo ONNX, retreino e `git commit`.",
        "",
    ])
    report_path.write_text("\n".join(md), encoding="utf-8")

    # Manifest deliverable_evidence.json (self-referential excluded from artifacts dict)
    artifacts_meta: dict[str, Any] = {}
    for fname in REQUIRED_ARTIFACT_NAMES:
        if fname in ("deliverable_evidence.json", "tr_single_canary_v3_2_final_report.md"):
            continue
        fp = OUT / fname
        artifacts_meta[fname] = {
            "path": _rel(fp),
            "sha256": sha256_file(fp),
            "bytes": fp.stat().st_size,
        }

    deliverable = {
        "marco": MARCO,
        "generated_at_utc": utc_now_iso(),
        "review_label": "AGENT_REVIEWED",
        "human_approval_status": "PENDING_HUMAN_REVIEW",
        "verdict": verdict,
        "verdict_reason": verdict_reason,
        "primary_capture": primary_name,
        "shadow_tr_model_sha256": EXPECTED_V32_ONNX_SHA256,
        "authority_tr_model_sha256": EXPECTED_V32_ONNX_SHA256,
        "ct_baseline_onnx_sha256": EXPECTED_CT_ONNX_SHA256,
        "checkpoint_sha256": EXPECTED_CHECKPOINT_SHA256,
        "dll_pre_2b1024_sha256": bin_id["dll_pre_2b1024_backup"]["sha256"],
        "dll_post_2b1024_sha256": bin_id["dll_repo"]["sha256"],
        "report_path": _rel(report_path),
        "report_sha256": sha256_file(report_path),
        "artifacts": artifacts_meta,
        "guardrails": {
            "multibot_executed": False,
            "full_team_executed": False,
            "five_v_five_executed": False,
            "mlmove_v2_executed": False,
            "jump_head_executed": False,
            "new_onnx_exported": False,
            "retrain_executed": False,
            "git_commit_executed": False,
            "cs2_active_processes_final": count_active_cs2_processes(),
        },
        "local_only": {
            "checkpoint_disk_path": str(corpus_root / "v3_2_training" / "seeds" / "seed_42101" / "best_checkpoint.pt"),
            "server_v32_onnx_path": str(SERVER_V32_ONNX),
            "server_dll_path": str(SERVER_DLL_PATH),
        },
    }
    write_json_atomic(OUT / "deliverable_evidence.json", deliverable)
    print(f"[{MARCO}][FINALIZE] verdict={verdict} report={_rel(report_path)}", flush=True)
    return 0 if verdict == VERDICT_APPROVED else 1


def main() -> int:
    parser = argparse.ArgumentParser(description="Macrofase 2B.10.24 Primeiro Canary Autoritativo TR_SINGLE V3.2")
    parser.add_argument("--stage", required=True, choices=["integrity", "short3", "canary30", "finalize"])
    parser.add_argument("--corpus-root", type=str, default=None)
    args = parser.parse_args()
    corpus_root = resolve_v32_corpus_root(args.corpus_root)

    if args.stage == "integrity":
        return run_stage_integrity(corpus_root)
    if args.stage == "short3":
        return run_stage_short3()
    if args.stage == "canary30":
        return run_stage_canary30()
    return run_stage_finalize(corpus_root)


if __name__ == "__main__":
    raise SystemExit(main())
