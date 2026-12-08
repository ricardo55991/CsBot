"""Reconcile movement targets with terminal events from the sealed Canary."""
import json
from collections import Counter
from analyze import out

metrics = json.loads((out / "metrics_24F.json").read_text(encoding="utf-8"))
grants = [g for g in metrics["grants"] if g["fallback_reason"] == "NEURAL_LOCAL_RECOVERY_EXHAUSTED"]
for g in grants:
    g["goals_by_tick"] = Counter()
for line in (out / "raw/canary_authority_ticks.jsonl").open(encoding="utf-8-sig"):
    row = json.loads(line)
    for g in grants:
        if row["bot_slot"] != g["bot_slot"] or not g["grant_tick"] <= row["tick"] <= g["release_tick"]:
            continue
        g["goals_by_tick"][json.dumps(row["goal_end_of_tick"], sort_keys=True)] += 1
by_reason = Counter()
for reason, count in metrics["rebind_attempt_reasons"].items():
    by_reason[reason.partition(":")[2]] += count
result = dict(data_nature="REAL", recovery_grants=grants, rejected_suffix_reasons=by_reason)
(out/"forensics.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
