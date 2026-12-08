from __future__ import annotations

import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import common  # noqa: E402


def resolve_latest_session() -> tuple[Path | None, Path | None]:
    if common.ACTIVE_SESSION_FILE.exists():
        try:
            meta = json.loads(common.ACTIVE_SESSION_FILE.read_text(encoding="utf-8-sig"))
            p = Path(meta["session_dir"])
            rt = Path(meta.get("runtime_session_dir") or meta["session_dir"])
            if rt.exists():
                return p, rt
            if p.exists():
                return p, p
        except Exception:
            pass
    if not common.SESSIONS_ROOT.exists():
        return None, None
    dirs = sorted([d for d in common.SESSIONS_ROOT.iterdir() if d.is_dir() and d.name.startswith("human_debug_")], reverse=True)
    return (dirs[0], dirs[0]) if dirs else (None, None)


def main() -> int:
    sdir, rt_dir = resolve_latest_session()
    if sdir is None or rt_dir is None:
        print("[CsBot Collect] Nenhuma sessao de debug encontrada ainda.")
        return 0
    files = ["telemetry_ticks.jsonl", "match_events.jsonl", "commands.jsonl", "incidents.jsonl", "aim_observability.jsonl"]
    snapshot = {
        "schema_version": "human_debug_collect_snapshot_v1",
        "collected_at_utc": common.utc_now_iso(),
        "session_dir_rel": str(sdir.relative_to(common.REPO_ROOT)).replace("\\", "/"),
        "server_running_cs2_count": common.count_cs2_processes(),
        "files": {fn: common.validate_jsonl_file(rt_dir / fn) for fn in files},
    }
    out = sdir / "collect_snapshot.json"
    common.atomic_write_json(out, snapshot)
    print(json.dumps(snapshot, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
