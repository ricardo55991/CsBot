from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import common  # noqa: E402


def main() -> int:
    print("[CsBot Baseline Restore] === RESTAURACAO EMERGENCIAL PARA R8 ===")
    cs2_before = common.count_cs2_processes()
    cs2_after = common.kill_cs2_processes()
    if cs2_after != 0:
        print(f"ERRO: Nao foi possivel encerrar cs2.exe ({cs2_after} ativo(s)).", file=sys.stderr)
        return 10

    rb = common.restore_r8_baseline()
    if common.ACTIVE_SESSION_FILE.exists():
        common.ACTIVE_SESSION_FILE.unlink(missing_ok=True)

    report = {
        "schema_version": "emergency_restore_report_v1",
        "generated_at_utc": common.utc_now_iso(),
        "status": "RESTORED_TO_R8_BASELINE",
        "evidences_preserved": True,
        "cs2_processes_before": cs2_before,
        "cs2_processes_after": cs2_after,
        "temp_plugins_remaining": 0 if rb["temp_debug_plugin_removed"] else 1,
        **rb,
    }
    report_path = common.SESSIONS_ROOT / "emergency_restore_report.json"
    common.atomic_write_json(report_path, report)

    print(f"  Status         : {report['status']}")
    print(f"  cs2.exe ativos : {cs2_after}")
    print(f"  Servidor DLL   : {rb['server_dll_sha256']} (R8={rb['r8_hash_match']})")
    print(f"  Evidencias     : PRESERVADAS em training_runs/human_debug_sessions/")
    print(f"  Relatorio      : {report_path.relative_to(common.REPO_ROOT)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
