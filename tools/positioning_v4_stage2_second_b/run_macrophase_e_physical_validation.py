#!/usr/bin/env python3
"""
Stage 2 — Macrofase E Runner:
- 20 runs fisicos individuais do 2o spot B (ct_b_site_market_crossfire_1868, NavArea 1868)
- 20 runs fisicos simultaneos da dupla B (1868 + 1450)
- Restaura R8 e remove plugin temporario no finally
- Gera physical_validation.json, b_two_ct_coordination.json, rollback_result.json,
  final_report.md, deliverable_evidence.json e executa csbot-report-skeptic --strict.
"""
from __future__ import annotations

import datetime as dt
import hashlib
import json
import os
import shutil
import subprocess
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
OUT_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_stage2_second_b_spot_v1"
PROBE_PROJ = REPO / "tools/positioning_v4_stage2_second_b/gate_e_probe_plugin/Stage2MacroEProbePlugin.csproj"
PROBE_DLL = REPO / "tools/positioning_v4_stage2_second_b/gate_e_probe_plugin/bin/Release/net10.0/Stage2MacroEProbePlugin.dll"
LOCAL_DLL = REPO / "src/CsBotManager/bin/Release/net10.0/CsBotManager.dll"
R8_BAK = REPO / "training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/ct_navmesh_profile_1451_1449_gate4a_v1/backups/CsBotManager.dll.r8.pre_gate4a.bak"

SERVER_ROOT = Path(r"H:\CS2_AI_Server\game")
CS2_EXE = SERVER_ROOT / "bin/win64/cs2.exe"
PLUGINS_ROOT = SERVER_ROOT / "csgo/addons/counterstrikesharp/plugins"
SERVER_DLL = PLUGINS_ROOT / "CsBotManager/CsBotManager.dll"
PROBE_DEPLOY_DIR = PLUGINS_ROOT / "Stage2MacroEProbePlugin"
R8_EXPECTED = "1bb4645085ce2f350e3b20214bbf442d6114e83133f6d313f9ab7e71f2b86626"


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
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    if count_cs2() > 0:
        kill_cs2()
    assert sha256(SERVER_DLL) == R8_EXPECTED, "Server DLL not R8 before Macrophase E"
    cand_sha = sha256(LOCAL_DLL)

    b = subprocess.run(["dotnet", "build", str(PROBE_PROJ), "-c", "Release", "--nologo", "-v", "minimal"], capture_output=True, text=True, check=False)
    if b.returncode != 0:
        print(b.stdout, b.stderr)
        return 1

    e1_jsonl = OUT_DIR / "second_b_runs.jsonl"
    e2_jsonl = OUT_DIR / "b_pair_runs.jsonl"
    done_flag = OUT_DIR / "macro_e_done.flag"
    for f in (e1_jsonl, e2_jsonl, done_flag):
        if f.exists():
            f.unlink()

    shutil.copy2(LOCAL_DLL, SERVER_DLL)
    if PROBE_DEPLOY_DIR.exists():
        shutil.rmtree(PROBE_DEPLOY_DIR)
    PROBE_DEPLOY_DIR.mkdir(parents=True, exist_ok=True)
    shutil.copy2(PROBE_DLL, PROBE_DEPLOY_DIR / "Stage2MacroEProbePlugin.dll")
    shutil.copy2(LOCAL_DLL, PROBE_DEPLOY_DIR / "CsBotManager.dll")
    (PROBE_DEPLOY_DIR / "MapProfiles").mkdir(exist_ok=True)
    shutil.copy2(PLUGINS_ROOT / "CsBotManager/MapProfiles/de_mirage_nav_graph.json", PROBE_DEPLOY_DIR / "MapProfiles/de_mirage_nav_graph.json")

    env = os.environ.copy()
    env["CSBOT_STAGE2_MACROE_ACTIVE"] = "true"
    env["CSBOT_STAGE2_MACROE_OUTDIR"] = str(OUT_DIR)
    env["CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED"] = "false"
    env["CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED"] = "false"

    args = [
        str(CS2_EXE), "-dedicated", "-usercon", "-port", "27015",
        "+game_type", "0", "+game_mode", "1", "+map", "de_mirage",
        "+mp_autoteambalance", "0", "+mp_limitteams", "0",
        "+bot_quota", "2", "+bot_quota_mode", "normal", "+bot_join_team", "ct",
        "+bot_stop", "1", "+bot_dont_shoot", "1",
        "+mp_ignore_round_win_conditions", "1",
        "+mp_freezetime", "0", "+mp_roundtime", "60", "+mp_warmuptime", "600",
    ]

    t0 = time.time()
    try:
        proc = subprocess.Popen(args, cwd=str(SERVER_ROOT / "bin/win64"), env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        while time.time() - t0 < 320:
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
    probe_removed = not PROBE_DEPLOY_DIR.exists()
    r8_restored = (srv_after == R8_EXPECTED and cs2_after == 0 and probe_removed)

    e1_rows = [json.loads(x) for x in e1_jsonl.read_text(encoding="utf-8").splitlines() if x.strip()] if e1_jsonl.exists() else []
    e2_rows = [json.loads(x) for x in e2_jsonl.read_text(encoding="utf-8").splitlines() if x.strip()] if e2_jsonl.exists() else []

    e1_pass = sum(1 for r in e1_rows if r.get("classification") == "SUCCESS")
    e2_pass = sum(1 for r in e2_rows if r.get("classification") == "SUCCESS")
    e1_times = [r["elapsed_s"] for r in e1_rows if r.get("classification") == "SUCCESS"]
    e2_t0 = [r["ct0_elapsed_s"] for r in e2_rows if r.get("classification") == "SUCCESS"]
    e2_t1 = [r["ct1_elapsed_s"] for r in e2_rows if r.get("classification") == "SUCCESS"]

    verdict = "MACROPHASE_E_PASS" if (e1_pass == 20 and len(e1_rows) == 20 and e2_pass == 20 and len(e2_rows) == 20 and r8_restored) else "MACROPHASE_E_FAIL"
    now = dt.datetime.now(dt.timezone.utc).isoformat()

    phys_val = {
        "schema_version": "stage2_second_b_physical_validation_v1",
        "generated_at_utc": now,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "verdict": "PASS" if (e1_pass == 20 and len(e1_rows) == 20) else "FAIL",
        "spot_id": "ct_b_site_market_crossfire_1868",
        "nav_area_id": 1868,
        "candidate_dll_sha256": cand_sha,
        "total_runs": len(e1_rows),
        "passed_runs": e1_pass,
        "pass_ratio": f"{e1_pass}/{len(e1_rows)}",
        "handoff_success_count": sum(1 for r in e1_rows if r.get("handoff_success")),
        "portal_chain_confirmations_total": sum(r.get("portal_chain_confirmations", 0) for r in e1_rows),
        "legacy_superseded_rejections_total": sum(r.get("legacy_superseded_rejections", 0) for r in e1_rows),
        "timing_s": {
            "min": round(min(e1_times), 4) if e1_times else None,
            "avg": round(sum(e1_times) / len(e1_times), 4) if e1_times else None,
            "max": round(max(e1_times), 4) if e1_times else None,
        },
        "source_jsonl": rel_posix(e1_jsonl),
    }
    pair_val = {
        "schema_version": "stage2_b_two_ct_coordination_v1",
        "generated_at_utc": now,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "verdict": "PASS" if (e2_pass == 20 and len(e2_rows) == 20) else "FAIL",
        "pair_spots": ["ct_b_site_market_crossfire_1868", "ct_retake_b_kitchen_entry"],
        "total_runs": len(e2_rows),
        "passed_runs": e2_pass,
        "pass_ratio": f"{e2_pass}/{len(e2_rows)}",
        "handoff_success_count": sum(1 for r in e2_rows if r.get("handoff_success")),
        "friendly_blocking_events": sum(1 for r in e2_rows if r.get("friendly_blocking")),
        "min_final_pair_dist_u": min((r["final_pair_dist_u"] for r in e2_rows), default=None),
        "ct0_max_elapsed_s": max(e2_t0, default=None),
        "ct1_max_elapsed_s": max(e2_t1, default=None),
        "source_jsonl": rel_posix(e2_jsonl),
    }
    rb = {
        "schema_version": "stage2_macrophase_e_rollback_v1",
        "generated_at_utc": now,
        "r8_restored": r8_restored,
        "server_dll_sha256_after": srv_after,
        "r8_expected_sha256": R8_EXPECTED,
        "probe_removed": probe_removed,
        "cs2_processes_after": cs2_after,
        "session_elapsed_s": elapsed_s,
    }

    (OUT_DIR / "physical_validation.json").write_text(json.dumps(phys_val, indent=2) + "\n", encoding="utf-8")
    (OUT_DIR / "b_two_ct_coordination.json").write_text(json.dumps(pair_val, indent=2) + "\n", encoding="utf-8")
    (OUT_DIR / "rollback_result.json").write_text(json.dumps(rb, indent=2) + "\n", encoding="utf-8")

    # Generate final_report.md + deliverable_evidence.json + skeptic --strict
    md_lines = [
        "# Stage 2 — Segundo Spot B (`ct_b_site_market_crossfire_1868`, NavArea 1868) e Dupla B",
        "",
        f"- **Veredito:** `{verdict}`",
        f"- **Data Nature:** `REAL` (`AGENT_REVIEWED`, `AIM_QUALITY_NOT_INSTRUMENTED`)",
        f"- **Candidato testado (SHA-256):** `{cand_sha}`",
        f"- **Servidor restaurado para R8 (SHA-256):** `{srv_after}` (`r8_restored={r8_restored}`, `cs2={cs2_after}`, `probe_removed={probe_removed}`)",
        "",
        "## Resultados Fisicos Reais (CS2 `de_mirage`)",
        "",
        f"- **Bloco E1 (2o Spot B individual `1868`):** `{e1_pass}/{len(e1_rows)}` aprovadas, tempo `min={phys_val['timing_s']['min']}s`, `avg={phys_val['timing_s']['avg']}s`, `max={phys_val['timing_s']['max']}s` (`<= 18.0s`), `PortalChainConfirmations={phys_val['portal_chain_confirmations_total']}`, `LegacySupersededRejections={phys_val['legacy_superseded_rejections_total']}`.",
        f"- **Bloco E2 (Dupla B simultanea `1868` + `1450`):** `{e2_pass}/{len(e2_rows)}` aprovadas, `handoff_success={pair_val['handoff_success_count']}/{len(e2_rows)}`, `friendly_blocking={pair_val['friendly_blocking_events']}/{len(e2_rows)}`, `min_final_pair_dist_u={pair_val['min_final_pair_dist_u']}u` (`>= 150.0u`).",
        "",
        "## Artefatos Brutos",
        "",
        f"- `{rel_posix(OUT_DIR / 'selected_candidate.json')}`",
        f"- `{rel_posix(OUT_DIR / 'physical_validation.json')}`",
        f"- `{rel_posix(OUT_DIR / 'b_two_ct_coordination.json')}`",
        f"- `{rel_posix(OUT_DIR / 'rollback_result.json')}`",
        f"- `{rel_posix(e1_jsonl)}`",
        f"- `{rel_posix(e2_jsonl)}`",
    ]
    report_path = OUT_DIR / "final_report.md"
    report_path.write_text("\n".join(md_lines) + "\n", encoding="utf-8")

    artifacts = {}
    for p in sorted(OUT_DIR.glob("*")):
        if p.is_file() and p.name != "deliverable_evidence.json" and p.name != "skeptic_audit.json":
            artifacts[rel_posix(p)] = {"sha256": sha256(p), "bytes": p.stat().st_size}

    ev = {
        "schema_version": "stage2_second_b_deliverable_evidence_v1",
        "generated_at_utc": now,
        "verdict": verdict,
        "data_nature": "REAL",
        "review_status": "AGENT_REVIEWED",
        "aim_quality_status": "AIM_QUALITY_NOT_INSTRUMENTED",
        "artifacts": artifacts,
    }
    ev_path = OUT_DIR / "deliverable_evidence.json"
    ev_path.write_text(json.dumps(ev, indent=2) + "\n", encoding="utf-8")

    sk_out = OUT_DIR / "skeptic_audit.json"
    sk = subprocess.run(
        ["python", ".agents/skills/csbot-report-skeptic/scripts/audit_executive_report.py",
         "--report", rel_posix(report_path), "--evidence", rel_posix(ev_path),
         "--strict", "--out", rel_posix(sk_out)],
        cwd=str(REPO), capture_output=True, text=True, check=False,
    )

    print(json.dumps({
        "macrophase_e_verdict": verdict,
        "e1_solo_1868": f"{e1_pass}/{len(e1_rows)}",
        "e2_pair_1868_1450": f"{e2_pass}/{len(e2_rows)}",
        "elapsed_s": elapsed_s,
        "r8_restored": r8_restored,
        "skeptic_rc": sk.returncode,
    }))
    return 0 if (verdict == "MACROPHASE_E_PASS" and sk.returncode == 0) else 1


if __name__ == "__main__":
    raise SystemExit(main())
