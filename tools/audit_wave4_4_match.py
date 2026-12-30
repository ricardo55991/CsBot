"""Auditor deterministico da partida MR12 da Onda 4.4 (3 portais residuais + regressao W4.3, MatchEnd, JSONL, MLMOVE, CT V4, Utilitarias, Latencia)."""

from __future__ import annotations

import argparse
import hashlib
import json
import re
import sys
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mlmove_audit_parser import parse_mlmove_audit

W44_PORTALS = ("611->693", "960->962", "743->783")
W43_PORTALS = ("389->504", "611->693", "541->540", "1216->1133", "757->981")
ALL_TARGET_PORTALS = ("611->693", "960->962", "743->783", "389->504", "541->540", "1216->1133", "757->981")
LEGACY_JSONL_NAMES = (
    "diagnostic_replay_events.jsonl",
    "opening_assignment_lifecycle.jsonl",
    "positioning_one_bot_canary.jsonl",
    "positioning_v3_ct_single_authority.jsonl",
    "shadow_route_suggestions.jsonl",
)
PLUGIN_LOGS_DIR = Path(
    r"E:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\logs"
)
ROUND_END_RE = re.compile(
    r"\[FIM_ROUND\][^\r\n]*round_oficial=(\d+)[^\r\n]*Placar:\s*CT\s*(\d+)\s*[xX-]\s*(\d+)\s*TR"
)
EXCEPTION_RE = re.compile(
    r"(Unhandled exception|NullReferenceException|ObjectDisposedException|InvalidOperationException|IndexOutOfRangeException|0xC0000005|SIGSEGV)",
    re.IGNORECASE,
)


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def load_json_opt(path: Path | None) -> dict | None:
    if path is None or not path.is_file():
        return None
    return json.loads(path.read_text(encoding="utf-8-sig"))


def find_latest(directory: Path, pattern: str) -> Path | None:
    hits = sorted(directory.glob(pattern), key=lambda p: p.stat().st_mtime)
    return hits[-1] if hits else None


def check_jsonl(path: Path) -> dict:
    raw = path.read_bytes()
    has_bom = len(raw) >= 3 and raw[0] == 0xEF and raw[1] == 0xBB and raw[2] == 0xBF
    lines = [l for l in raw.decode("utf-8", errors="replace").splitlines() if l.strip()]
    invalid = 0
    for l in lines:
        try:
            json.loads(l)
        except Exception:
            invalid += 1
    return {
        "name": path.name,
        "size_bytes": len(raw),
        "sha256": hashlib.sha256(raw).hexdigest().lower(),
        "has_bom": has_bom,
        "line_count": len(lines),
        "invalid_json_lines": invalid,
    }


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--match-dir", required=True)
    ap.add_argument("--baseline-manifest", required=True)
    ap.add_argument("--out", required=True)
    args = ap.parse_args()

    match_dir = Path(args.match_dir)
    baseline = json.loads(Path(args.baseline_manifest).read_text(encoding="utf-8-sig"))
    out_path = Path(args.out)

    # 1. Termination & score
    term = load_json_opt(match_dir / "runner_termination_report.json") or {}
    md_path = find_latest(match_dir, "debug_match_*.md")
    md_text = md_path.read_text(encoding="utf-8-sig", errors="replace") if md_path else ""
    rounds_found = ROUND_END_RE.findall(md_text)
    last_score = (
        {"official_rounds": int(rounds_found[-1][0]), "ct": int(rounds_found[-1][1]), "tr": int(rounds_found[-1][2])}
        if rounds_found else None
    )

    # 2. TR V4 & 7 target portals (3 W4.4 + 4 remaining W4.3)
    v4_sum = load_json_opt(match_dir / "positioning_v4_full_route_summary.json") or {}
    tr_trace_path = find_latest(match_dir, "positioning_v4_tick_trace_*.jsonl")
    exhausted_events = []
    recovery_events = []
    sub_probe_events = []
    portal_stats: dict[str, dict] = {
        p: {
            "scope": "W44_AND_W43" if (p in W44_PORTALS and p in W43_PORTALS) else ("W44" if p in W44_PORTALS else "W43"),
            "visits_round_slot": 0,
            "successful_crossings": 0,
            "recovered_crossings": 0,
            "exhausted_round_slot": 0,
            "samples_max_dz": 0.0,
        }
        for p in ALL_TARGET_PORTALS
    }
    by_rs: dict[tuple[int, int], list[dict]] = {}
    if tr_trace_path and tr_trace_path.is_file():
        for line in tr_trace_path.read_text(encoding="utf-8-sig", errors="replace").splitlines():
            if not line.strip():
                continue
            try:
                r = json.loads(line)
            except Exception:
                continue
            key = (int(r.get("round_id", -1)), int(r.get("bot_slot", -1)))
            by_rs.setdefault(key, []).append(r)
            rec_node = str(r.get("recovery_node") or "NONE")
            if "_P1:" in rec_node or "_P2:" in rec_node:
                sub_probe_events.append({
                    "round_id": key[0],
                    "bot_slot": key[1],
                    "tick": r.get("tick"),
                    "portal": r.get("current_portal"),
                    "recovery_node": rec_node,
                })
            if r.get("stuck_classification") == "RECOVERY_EXHAUSTED":
                exhausted_events.append({
                    "round_id": key[0],
                    "bot_slot": key[1],
                    "tick": r.get("tick"),
                    "phase": r.get("phase"),
                    "portal": r.get("current_portal"),
                    "area": r.get("current_nav_area"),
                    "pos": r.get("current_position"),
                })
            if r.get("recovery_attempt") is True:
                recovery_events.append({
                    "round_id": key[0],
                    "bot_slot": key[1],
                    "tick": r.get("tick"),
                    "phase": r.get("phase"),
                    "portal": r.get("current_portal"),
                    "recovery_node": rec_node,
                })

        for (rr, ss), rows in sorted(by_rs.items()):
            for portal in ALL_TARGET_PORTALS:
                _, dst_str = portal.split("->")
                seen_idx = [i for i, x in enumerate(rows) if x.get("current_portal") == portal]
                if not seen_idx:
                    continue
                portal_stats[portal]["visits_round_slot"] += 1
                first_i = seen_idx[0]
                after = rows[first_i:]
                zs = [
                    float(x["current_position"][2])
                    for x in after[:16]
                    if isinstance(x.get("current_position"), list) and len(x["current_position"]) >= 3
                ]
                if zs:
                    dz = max(zs) - zs[0]
                    if dz > portal_stats[portal]["samples_max_dz"]:
                        portal_stats[portal]["samples_max_dz"] = round(dz, 2)
                crossed = any(
                    str(x.get("current_portal", "")).startswith(dst_str + "->")
                    or (x.get("phase") in ("STAGING_READY", "FINAL_APPROACH_V3", "READY_ON_SPOT") and x.get("current_nav_area") == int(dst_str))
                    for x in after
                )
                exh = any(x.get("stuck_classification") == "RECOVERY_EXHAUSTED" and x.get("current_portal") == portal for x in after)
                saw_rec = any(
                    (x.get("recovery_attempt") is True or str(x.get("recovery_node") or "NONE") not in ("NONE", "CANCEL_FAIL_CLOSED"))
                    and x.get("current_portal") == portal
                    for x in after
                )
                if exh:
                    portal_stats[portal]["exhausted_round_slot"] += 1
                if crossed and not exh:
                    portal_stats[portal]["successful_crossings"] += 1
                    if saw_rec:
                        portal_stats[portal]["recovered_crossings"] += 1

    # 3. MLMOVE & Latency
    mlmove_path = find_latest(match_dir, "mlmove_audit*.json")
    mlmove_raw = load_json_opt(mlmove_path)
    mlmove_parsed = parse_mlmove_audit(mlmove_raw) if mlmove_raw else None
    lat_path = find_latest(match_dir, "latency_audit*.json") or find_latest(match_dir, "server_latency*.json")
    lat_raw = load_json_opt(lat_path)

    # 4. CT V4 & Authority / Utility / Weapon Authority
    ct_sum = load_json_opt(match_dir / "positioning_v4_ct_full_team_summary.json") or {}
    v4_auth_path = find_latest(match_dir, "positioning_v4_authority_audit*.json")
    v4_auth = load_json_opt(v4_auth_path) or {}
    util_task = load_json_opt(find_latest(match_dir, "utility_task_audit*.json")) or {}
    util_throw = load_json_opt(find_latest(match_dir, "utility_throw_audit*.json")) or {}
    util_life = load_json_opt(find_latest(match_dir, "utility_lifecycle_audit*.json")) or {}
    perc = load_json_opt(find_latest(match_dir, "perception_audit*.json")) or {}
    weap_auth = load_json_opt(find_latest(match_dir, "weapon_authority_audit*.json")) or {}
    ct_def = load_json_opt(find_latest(match_dir, "ct_defense_audit*.json")) or {}

    # 5. Rotated JSONLs + 5 legacy intact
    rotated_checks = [check_jsonl(p) for p in sorted(match_dir.glob("*.jsonl"))]
    legacy_baseline = {x["name"]: x for x in baseline.get("legacy_jsonl_snapshot", [])}
    legacy_checks = []
    for name in LEGACY_JSONL_NAMES:
        fp = PLUGIN_LOGS_DIR / name
        base = legacy_baseline.get(name, {})
        cur_size = fp.stat().st_size if fp.is_file() else 0
        cur_sha = sha256_file(fp) if fp.is_file() else None
        legacy_checks.append({
            "name": name,
            "baseline_size": base.get("size_bytes"),
            "current_size": cur_size,
            "baseline_sha256": base.get("sha256"),
            "current_sha256": cur_sha,
            "intact": (cur_size == base.get("size_bytes") and cur_sha == base.get("sha256")),
        })

    # 6. Exceptions
    exc_hits = []
    for log_name in ("server_stdout.log", "server_stderr.log"):
        lp = match_dir / log_name
        if lp.is_file():
            for ln, line in enumerate(lp.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                if EXCEPTION_RE.search(line):
                    exc_hits.append({"file": log_name, "line": ln, "text": line[:200]})

    flash_recs = util_task.get("flash_contextual_records") or util_task.get("flash_contextual_audit") or []
    he_recs = util_task.get("he_contextual_evaluations") or []
    fs_snap = util_task.get("flash_safety") if isinstance(util_task.get("flash_safety"), dict) else {}

    audit = {
        "schema": "csbot.wave4_4_match_audit.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "match_dir": str(match_dir).replace("\\", "/"),
        "termination": {
            "terminated_naturally": term.get("terminated_naturally"),
            "termination_signal": term.get("termination_signal"),
            "match_completed_flag_present": term.get("match_completed_flag_present"),
            "second_match_started": term.get("second_match_started"),
            "running_dedicated_after_stop": term.get("running_dedicated_after_stop"),
            "official_rounds": term.get("official_rounds"),
            "elapsed_sec": term.get("elapsed_sec"),
            "match_id": term.get("match_id"),
            "last_score_from_md": last_score,
        },
        "tr_v4_mov01": {
            "summary": v4_sum,
            "tick_trace_file": tr_trace_path.name if tr_trace_path else None,
            "recovery_exhausted_count": len(exhausted_events),
            "recovery_exhausted_events": exhausted_events,
            "recovery_attempts_count": len(recovery_events),
            "sub_probe_observations_count": len(sub_probe_events),
            "sub_probe_sample": sub_probe_events[:25],
            "recovery_nodes_breakdown": dict(Counter(e.get("recovery_node") or "NONE" for e in recovery_events)),
            "w44_target_portals": {p: portal_stats[p] for p in W44_PORTALS},
            "w43_regression_portals": {p: portal_stats[p] for p in W43_PORTALS},
            "all_target_portals": portal_stats,
        },
        "ct_v4": {
            "summary": ct_sum,
            "authority_audit_path": v4_auth_path.name if v4_auth_path else None,
            "stage_counts_by_team": v4_auth.get("stage_counts_by_team"),
            "terminal_stage_counts": v4_auth.get("terminal_stage_counts"),
            "no_movement_unexpected_count": v4_auth.get("no_movement_unexpected_count"),
        },
        "mlmove": mlmove_parsed,
        "latency": lat_raw,
        "utility": {
            "grenade_detonation_events": perc.get("grenade_detonation_events") or perc.get("grenade_detonations_total") or (perc.get("counters", {}).get("grenade_detonation_events") if isinstance(perc.get("counters"), dict) else None),
            "perception_counters": perc.get("counters") or {k: v for k, v in perc.items() if isinstance(v, (int, float, bool))},
            "flash_contextual_records_count": len(flash_recs) if isinstance(flash_recs, list) else None,
            "he_contextual_evaluations_count": len(he_recs) if isinstance(he_recs, list) else None,
            "flash_safety": fs_snap,
            "filtered_inviable_by_reason": util_task.get("filtered_inviable_by_reason") or {},
            "throw_summary": {k: v for k, v in util_throw.items() if isinstance(v, (int, float, bool, str))},
            "lifecycle_summary": {k: v for k, v in util_life.items() if isinstance(v, (int, float, bool, str))},
            "ct_defense_counters": {k: v for k, v in ct_def.items() if isinstance(v, (int, float, bool, str))},
        },
        "weapon_authority": {k: v for k, v in weap_auth.items() if not isinstance(v, list)},
        "jsonl_rotation": {
            "match_rotated_jsonls_count": len(rotated_checks),
            "all_no_bom": all(not x["has_bom"] for x in rotated_checks),
            "all_valid_json": all(x["invalid_json_lines"] == 0 for x in rotated_checks),
            "rotated_jsonls": rotated_checks,
            "legacy_files_intact_count": sum(1 for x in legacy_checks if x["intact"]),
            "legacy_files_total": len(legacy_checks),
            "legacy_files": legacy_checks,
        },
        "exceptions_count": len(exc_hits),
        "exceptions_sample": exc_hits[:20],
    }

    out_path.write_text(json.dumps(audit, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"AUDIT_WRITTEN={out_path.as_posix()} SHA256={sha256_file(out_path)}")
    print(f"TERM: ok={audit['termination']['terminated_naturally']} sig={audit['termination']['termination_signal']} flag={audit['termination']['match_completed_flag_present']} rounds={audit['termination']['official_rounds']} score={last_score} second={audit['termination']['second_match_started']}")
    print(f"TR_V4: committed={v4_sum.get('plans_committed')} completed={v4_sum.get('plans_completed')} cancelled={v4_sum.get('plans_cancelled')} exhausted={len(exhausted_events)} recoveries={len(recovery_events)} subprobes={len(sub_probe_events)}")
    for p, st in portal_stats.items():
        print(f"  PORTAL {p} ({st['scope']}): visits={st['visits_round_slot']} ok={st['successful_crossings']} rec_ok={st['recovered_crossings']} exh={st['exhausted_round_slot']} maxDz={st['samples_max_dz']}")
    print(f"MLMOVE: inf={mlmove_parsed.get('total_inferences') if mlmove_parsed else None} nan={mlmove_parsed.get('nan_or_inf_count') if mlmove_parsed else None} hz={mlmove_parsed.get('observed_inference_hz') if mlmove_parsed else None}")
    print(f"JSONL: rotated={len(rotated_checks)} no_bom={audit['jsonl_rotation']['all_no_bom']} valid={audit['jsonl_rotation']['all_valid_json']} legacy_intact={audit['jsonl_rotation']['legacy_files_intact_count']}/5 EXC={len(exc_hits)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
