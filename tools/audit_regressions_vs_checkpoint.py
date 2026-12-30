import json
import os
import shutil
import subprocess
import tempfile
from datetime import datetime, timezone
from pathlib import Path

REPO = Path(r"C:\Users\ricar\Documents\Dev\CsBot")
DOTNET = r"C:\Program Files\dotnet\dotnet.exe"
CHECKPOINT_SHA = "b629cdc5f2eceb617a481a8fe2e6f1971cacab14"

TARGET_TESTS = [
    "CsBotManager.Tests.PositioningV3AdmissionToCanary2B1017_6Tests.HistoricalArtifactsRemainUnchanged",
    "CsBotManager.Tests.PositioningV3AuthorityRouteBinding2B1017_5Tests.HistoricalArtifactsRemainUnchanged",
    "CsBotManager.Tests.PositioningV3TrSameAreaFix2B1018_1Tests.HistoricalArtifactsRemainUnchanged",
    "CsBotManager.Tests.ConfidenceClock2B102Tests.NoOnnxHashChanges",
    "CsBotManager.Tests.ARampStepDown2B1024GTests.CtSingleAndApprovedTrRoutesDoNotRegress",
    "CsBotManager.Tests.PositioningTransformerV3Adapter2B1015Tests.Existing284TestsRemainGreen",
    "CsBotManager.Tests.PositioningShadowIntegrationTests.CpuLatencyBenchmarkBatch1And5MeetsBudget",
    "CsBotManager.Tests.PositioningContractV2Tests.FirstRealBatchAfterWarmupWithinBudget",
]


def make_env() -> dict:
    env = os.environ.copy()
    env["DOTNET_ROOT"] = r"C:\Program Files\dotnet"
    env["PATH"] = r"C:\Program Files\dotnet;" + env.get("PATH", "")
    return env


def run_single_test(project_root: Path, fqname: str, env: dict) -> dict:
    proj = project_root / "tests" / "CsBotManager.Tests" / "CsBotManager.Tests.csproj"
    r = subprocess.run(
        [DOTNET, "test", str(proj), "-c", "Release", "--no-build", "--filter", f"FullyQualifiedName={fqname}"],
        cwd=str(project_root),
        env=env,
        capture_output=True,
        text=True,
    )
    out = (r.stdout or "") + "\n" + (r.stderr or "")
    lines = [l for l in out.splitlines() if l.strip()]
    err_lines = [l for l in lines if any(k in l for k in ["Expected:", "Actual:", "Com falha", "Mensagem de erro", "Ausente:", "Exception", "Assert."])]
    return {
        "returncode": r.returncode,
        "passed": r.returncode == 0,
        "error_excerpt": err_lines[:8],
    }


def main() -> int:
    env = make_env()
    out_dir = REPO / "reports" / "melhorias_pro" / "gap_closure"
    out_dir.mkdir(parents=True, exist_ok=True)

    # 1. Build current working tree without deploying
    cur_proj = REPO / "tests" / "CsBotManager.Tests" / "CsBotManager.Tests.csproj"
    b_cur = subprocess.run(
        [DOTNET, "build", str(cur_proj), "-c", "Release", "-p:SkipCsBotDeploy=true"],
        cwd=str(REPO), env=env, capture_output=True, text=True
    )
    assert b_cur.returncode == 0, f"Current build failed: {b_cur.stdout[-1500:]}"

    # 2. Create temporary git worktree at CHECKPOINT_SHA
    wt_dir = Path(tempfile.mkdtemp(prefix="csbot_chk_b629cdc5_"))
    shutil.rmtree(wt_dir, ignore_errors=True)
    results = []
    try:
        wt_add = subprocess.run(
            ["git", "worktree", "add", "--detach", str(wt_dir), CHECKPOINT_SHA],
            cwd=str(REPO), capture_output=True, text=True
        )
        assert wt_add.returncode == 0, f"git worktree add failed: {wt_add.stderr}"

        chk_proj = wt_dir / "tests" / "CsBotManager.Tests" / "CsBotManager.Tests.csproj"
        b_chk = subprocess.run(
            [DOTNET, "build", str(chk_proj), "-c", "Release", "-p:SkipCsBotDeploy=true"],
            cwd=str(wt_dir), env=env, capture_output=True, text=True
        )
        assert b_chk.returncode == 0, f"Checkpoint build failed: {b_chk.stdout[-1500:]}"

        for fq in TARGET_TESTS:
            res_chk = run_single_test(wt_dir, fq, env)
            res_cur = run_single_test(REPO, fq, env)

            if res_cur["passed"] and res_chk["passed"]:
                classification = "CONTENTION_ONLY_PASSES_ISOLATED"
            elif not res_chk["passed"] and not res_cur["passed"]:
                classification = "PRE_EXISTING_IN_CHECKPOINT"
            elif res_chk["passed"] and not res_cur["passed"]:
                classification = "INTRODUCED_REGRESSION"
            else:
                classification = "FIXED_SINCE_CHECKPOINT"

            results.append({
                "test": fq,
                "classification": classification,
                "checkpoint_b629cdc5": res_chk,
                "current_working_tree": res_cur,
            })
            print(f"[{classification}] {fq.split('.')[-2]}.{fq.split('.')[-1]} (chk_pass={res_chk['passed']}, cur_pass={res_cur['passed']})")
    finally:
        subprocess.run(["git", "worktree", "remove", "--force", str(wt_dir)], cwd=str(REPO), capture_output=True, text=True)
        shutil.rmtree(wt_dir, ignore_errors=True)

    introduced = [r for r in results if r["classification"] == "INTRODUCED_REGRESSION"]
    pre_existing = [r for r in results if r["classification"] == "PRE_EXISTING_IN_CHECKPOINT"]
    contention = [r for r in results if r["classification"] == "CONTENTION_ONLY_PASSES_ISOLATED"]

    report = {
        "schema": "csbot.regressions_vs_checkpoint.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "checkpoint_sha": CHECKPOINT_SHA,
        "total_audited": len(results),
        "counts": {
            "PRE_EXISTING_IN_CHECKPOINT": len(pre_existing),
            "CONTENTION_ONLY_PASSES_ISOLATED": len(contention),
            "INTRODUCED_REGRESSION": len(introduced),
        },
        "results": results,
    }
    out_file = out_dir / "regressions_vs_checkpoint.json"
    out_file.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"SAVED -> {out_file} | counts={report['counts']}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
