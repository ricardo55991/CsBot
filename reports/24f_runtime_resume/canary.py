"""Capture once using the historical CS2 runner and the frozen 24F binary."""
import json
import shutil
from pathlib import Path

from tools.tr_v3_2_retrain import run_v3_2_tr_extended_canary60_2b1024c as runner

out = Path(__file__).resolve().parent
raw = out / "raw"
runner.MARCO = "2B.10.24F"
runner.EXPECTED_DLL_2B1024B_SHA256 = "86a8c3708a2beac274b061a02ed0dd88f8295be5976cc26b52fd5e3fc775fedf"
if runner.count_active_cs2_processes():
    raise RuntimeError("CS2 already active")
server, debug, _, _ = runner._m19().r18().live()
backup = out / "precanary"
for path in [Path(server.SERVER_DIR) / "game/csgo/console.log", *Path(debug.DEBUG_DIR).glob("*.flag")]:
    if path.exists():
        backup.mkdir(exist_ok=True)
        shutil.copy2(path, backup / path.name)
with (out / "attempt.lock").open("x") as lock:
    lock.write(runner.utc_now_iso())
meta = runner._capture_live_canary60("canary60_24f_resume", raw)
(out / "capture.json").write_text(json.dumps(meta, indent=2), encoding="utf-8")
for name, data in zip(("evaluation", "parity", "stalls", "destinations"), runner.evaluate_canary60_capture(raw, meta)):
    (out / (name + ".json")).write_text(json.dumps(data, indent=2), encoding="utf-8")
