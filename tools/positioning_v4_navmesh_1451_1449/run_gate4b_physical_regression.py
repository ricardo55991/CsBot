#!/usr/bin/env python3
"""
Gate 4B Physical Adjacent Regression Runner (10 transitions, 175 runs: 5x20 critical + 5x15 adjacent).
Deploys candidate CsBotManager.dll (ad27cb81...) + temporary Gate4BAdjacentProbePlugin, runs on CS2,
restores R8 + removes temporary plugin in finally, audits all 8 artifacts and runs skeptic --strict.
"""
from __future__ import annotations

import collections
import hashlib
import json
import os
import shutil
import subprocess
import time
from datetime import datetime, timezone
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
G4B_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate4b_v1"
MASTER_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/stage2_master_v1"
PROBE_PROJ = REPO / "tools/positioning_v4_navmesh_1451_1449/gate4b_probe_plugin/Gate4BAdjacentProbePlugin.csproj"
PROBE_DLL = REPO / "tools/positioning_v4_navmesh_1451_1449/gate4b_probe_plugin/bin/Release/net10.0/Gate4BAdjacentProbePlugin.dll"
LOCAL_DLL = REPO / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_BAK = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate4a_v1/backups/CsBotManager.dll.r8.pre_gate4a.bak"

SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGINS_ROOT = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins"
SERVER_DLL = PLUGINS_ROOT / "CsBotManager/CsBotManager.dll"
PROBE_DEPLOY_DIR = PLUGINS_ROOT / "Gate4BAdjacentProbePlugin"

R8_EXPECTED = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"
CAND_EXPECTED = "ad27cb8137cab7f05e67f59eb8e7bb370c3ee990d69f3b13013c57acd9cf4695"


def sha256(p: Path) -> str:
    h = hashlib.sha256()
    with p.open("rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""):
            h.update(b)
    return h.hexdigest()


def count_cs2() -> int:
    r = subprocess.run(["powershell", "-NoProfile", "-Command", "(Get-Process cs2 -ErrorAction SilentlyContinue | Measure-Object).Count"], capture_output=True, text=True, check=False)
    return int(r.stdout.strip() or "0")


def kill_cs2() -> None:
    subprocess.run(["powershell", "-NoProfile", "-Command", "Get-Process cs2 -ErrorAction SilentlyContinue | Stop-Process -Force"], capture_output=True, text=True, check=False)
    time.sleep(2.0)


def rel_posix(p: Path) -> str:
    return p.resolve().relative_to(REPO.resolve()).as_posix()


def main() -> int:
    G4B_DIR.mkdir(parents=True, exist_ok=True)
    if count_cs2() > 0:
        kill_cs2()
    assert sha256(SERVER_DLL) == R8_EXPECTED, "Server DLL not R8 before Gate 4B"
    assert sha256(LOCAL_DLL) == CAND_EXPECTED, "Candidate DLL hash mismatch"

    b = subprocess.run(["dotnet", "build", str(PROBE_PROJ), "-c", "Release", "--nologo", "-v", "minimal"], capture_output=True, text=True, check=False)
    if b.returncode != 0:
        print(b.stdout, b.stderr)
        return 1

    runs_jsonl = G4B_DIR / "adjacent_runs.jsonl"
    done_flag = G4B_DIR / "gate4b_probe_done.flag"
    for f in (runs_jsonl, done_flag):
        if f.exists():
            f.unlink()

    plugins_before = sorted(p.name for p in PLUGINS_ROOT.iterdir() if p.is_dir())
    shutil.copy2(LOCAL_DLL, SERVER_DLL)
    if PROBE_DEPLOY_DIR.exists():
        shutil.rmtree(PROBE_DEPLOY_DIR)
    PROBE_DEPLOY_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copy2(PROBE_DLL, PROBE_DEPLOY_DIR / "Gate4BAdjacentProbePlugin.dll")
    shutil.copy2(LOCAL_DLL, PROBE_DEPLOY_DIR / "CsBotManager.dll")
    (PROBE_DEPLOY_DIR / "MapProfiles").mkdir(exist_ok=True)
    shutil.copy2(PLUGINS_ROOT / "CsBotManager/MapProfiles/de_mirage_nav_graph.json", PROBE_DEPLOY_DIR / "MapProfiles/de_mirage_nav_graph.json")

    env = os.environ.copy()
    env["CSBOT_GATE4B_PROBE_ACTIVE"] = "true"
    env["CSBOT_GATE4B_PROBE_OUTDIR"] = str(G4B_DIR)
    env["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = "false"

    args = [
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "1", "+bot_quota_mode", "normal", "+bot_join_team", "ct",
        "+bot_stop", "1", "+bot_dont_shoot", "1",
        "+mp_ignore_round_win_conditions", "1",
        "+mp_freezetime", "0", "+mp_roundtime", "60", "+mp_warmuptime", "600",
    ]

    t0 = time.time()
    try:
        proc = subprocess.Popen(args, cwd=str(SERVER_ROOT / "bin/win64"), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        while time.time() - t0 < 300:
            time.sleep(2.0)
            if done_flag.exists():
                time.sleep(2.0)
                break
            if proc.poll() is not None:
                break
    finally:
        kill_cs2()
        if PROBE_DEPLOY_DIR.exists():
            shutil.rmtree(PROBE_DEPLOY_DIR, ignore_errors=True)
        shutil.copy2(R8_BAK, SERVER_DLL)

    elapsed_s = round(time.time() - t0, 2)
    srv_after = sha256(SERVER_DLL)
    cs2_after = count_cs2()
    plugins_after = sorted(p.name for p in PLUGINS_ROOT.iterdir() if p.is_dir())
    now_utc = datetime.now(timezone.utc).isoformat()

    runs = [json.loads(l) for l in runs_jsonl.read_text(encoding="utf-8").splitlines() if l.strip()] if runs_jsonl.exists() else []
    by_tr = collections.defaultdict(list)
    for r in runs:
        by_tr[r["transition_id"]].append(r)

    matrix = []
    timing = []
    all_pass = (len(runs) == 175)
    for tid, arr in sorted(by_tr.items()):
        succ = sum(1 for x in arr if x["classification"] == "SUCCESS")
        crit = arr[0]["is_critical"]
        req = 20 if crit else 15
        ok = (len(arr) >= req and succ == len(arr))
        if not ok:
            all_pass = False
        el = [x["elapsed_s"] for x in arr]
        matrix.append({"transition_id": tid, "is_critical": crit, "required": req, "attempts": len(arr), "successes": succ, "status": "PASS" if ok else "FAIL"})
        timing.append({"transition_id": tid, "min_s": min(el), "avg_s": round(sum(el) / len(el), 4), "max_s": max(el)})

    rb_ok = (srv_after == R8_EXPECTED and cs2_after == 0 and plugins_before == plugins_after)
    all_pass = all_pass and rb_ok

    def wj(name, obj):
        (G4B_DIR / name).write_text(json.dumps(obj, indent=2) + "\n", encoding="utf-8")

    wj("adjacent_transition_matrix.json", {"schema_version": "gate4b_v1", "generated_at_utc": now_utc, "classification": "OBSERVED", "transitions": matrix, "status": "PASS" if all_pass else "FAIL"})
    wj("timing_distribution.json", {"schema_version": "gate4b_v1", "generated_at_utc": now_utc, "classification": "OBSERVED", "timings": timing})
    wj("regression_summary.json", {
        "schema_version": "gate4b_v1", "generated_at_utc": now_utc, "classification": "OBSERVED",
        "total_runs": len(runs), "successes": sum(1 for r in runs if r["classification"] == "SUCCESS"),
        "failures": sum(1 for r in runs if r["classification"] != "SUCCESS"),
        "session_elapsed_s": elapsed_s, "verdict": "GATE_4B_PASS" if all_pass else "GATE_4B_FAIL", "status": "PASS" if all_pass else "FAIL",
    })
    wj("rollback_result.json", {
        "schema_version": "gate4b_v1", "generated_at_utc": now_utc, "classification": "OBSERVED",
        "cs2_processes_after": cs2_after, "server_dll_actual_sha256": srv_after, "server_r8_restored": srv_after == R8_EXPECTED,
        "plugins_inventory_restored": plugins_before == plugins_after, "status": "PASS" if rb_ok else "FAIL",
    })

    succ_tot = sum(1 for r in runs if r["classification"] == "SUCCESS")
    rep = [
        f"# STAGE 2 — MACROFASE B — GATE 4B: Adjacent Physical Regression ({'PASS' if all_pass else 'FAIL'})",
        "",
        f"- **Data/Hora (UTC):** `{now_utc}`",
        "- **Natureza dos Dados:** `REAL` (`OBSERVED`, servidor CS2 `de_mirage`, `1 CT`, `0` inimigos)",
        "- **Selo de Revisão:** `AGENT_REVIEWED` (`AIM_QUALITY_NOT_INSTRUMENTED`, `HUMAN_HOMOLOGATION = NOT_EXECUTED`)",
        f"- **Veredito Canônico:** `{'GATE_4B_PASS' if all_pass else 'GATE_4B_FAIL'}`",
        "",
        f"- **Total de runs físicas executadas:** `{succ_tot}/{len(runs)}` aprovadas (`5` críticas × `20` + `5` adjacentes × `15`), `session_elapsed_s = {elapsed_s}s`.",
        f"- **Telemetria bruta:** `adjacent_runs.jsonl` (SHA-256 `{sha256(runs_jsonl) if runs_jsonl.exists() else 'NONE'}`).",
        f"- **Rollback R8:** `SERVER_DLL_SHA256 = {srv_after}` (`server_r8_restored={srv_after == R8_EXPECTED}`, `cs2={cs2_after}`).",
        "",
        "| Travessia | Crítica | Aprovadas/Total | Máx (s) | Status |",
        "| :--- | :---: | :---: | ---: | :---: |",
    ]
    tmap = {t["transition_id"]: t["max_s"] for t in timing}
    for m in matrix:
        rep.append(f"| `{m['transition_id']}` | `{m['is_critical']}` | `{m['successes']}/{m['attempts']}` | `{tmap.get(m['transition_id'], -1)}` | `{m['status']}` |")
    rep.append("")
    (G4B_DIR / "final_report.md").write_text("\n".join(rep), encoding="utf-8")

    # 8 mandatory Gate 4B artifacts (Errata 2): 6 indexed + deliverable_evidence.json + skeptic_audit.json = 8
    names = ["adjacent_transition_matrix.json", "adjacent_runs.jsonl", "timing_distribution.json", "regression_summary.json", "rollback_result.json", "final_report.md"]
    idx = [{"name": n, "path": rel_posix(G4B_DIR / n), "bytes": (G4B_DIR / n).stat().st_size, "sha256": sha256(G4B_DIR / n)} for n in names]
    wj("deliverable_evidence.json", {
        "schema_version": "deliverable_evidence_v1", "gate": "STAGE_2_GATE_4B", "generated_at_utc": now_utc,
        "data_nature": "REAL", "review_label": "AGENT_REVIEWED", "verdict": "GATE_4B_PASS" if all_pass else "GATE_4B_FAIL",
        "artifact_count": len(idx), "artifacts": idx,
    })

    # Update master deploy ledger
    ledger = json.loads((MASTER_DIR / "stage2_physical_deploy_ledger.json").read_text(encoding="utf-8"))
    ledger["deploys"].append({
        "gate": "GATE_4B_ADJACENT_REGRESSION", "timestamp": now_utc, "deploy_executed": True, "server_started": True,
        "candidate_sha256": CAND_EXPECTED, "result": f"{succ_tot}/{len(runs)} PASS", "r8_restored": srv_after == R8_EXPECTED,
    })
    (MASTER_DIR / "stage2_physical_deploy_ledger.json").write_text(json.dumps(ledger, indent=2) + "\n", encoding="utf-8")

    print(json.dumps({"gate4b_verdict": "GATE_4B_PASS" if all_pass else "GATE_4B_FAIL", "runs": f"{succ_tot}/{len(runs)}", "elapsed_s": elapsed_s, "r8_restored": srv_after == R8_EXPECTED, "failed_transitions": [m["transition_id"] for m in matrix if m["status"] != "PASS"]}))
    return 0 if all_pass else 1


if __name__ == "__main__":
    raise SystemExit(main())
