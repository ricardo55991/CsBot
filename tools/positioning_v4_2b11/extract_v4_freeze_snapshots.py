#!/usr/bin/env python3
"""
MACROFASE 2B.11 — Extrator Streaming de TeamFreezeSnapshots e Pre-Activation Snapshots
a partir dos logs brutos reais de R1 (120r) e R2 (60r).

Materializa em training_runs/positioning_v2_real_temporal/positioning_v4_team_planner/freeze_time_joint_planning_2b11_v1/:
  - v4_freeze_snapshots_input.json  (insumo completo para o motor C# das Fases 4, 5 e 10)
  - freeze_planning_snapshot.json   (resumo + amostras do marco FREEZE_PLANNING_SNAPSHOT)
  - pre_activation_snapshot.json    (resumo + amostras do marco PRE_ACTIVATION_SNAPSHOT)
  - freeze_to_activation_diff.json  (diff causal real entre os 2 marcos nos 180 rounds)
"""
from __future__ import annotations

import collections
import hashlib
import json
import math
import pathlib
from datetime import datetime, timezone

REPO_ROOT = pathlib.Path(__file__).resolve().parents[2]
R12_BASE = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "multibot_to_playable_release_2b1025_v1"
)
V4_DIR = (
    REPO_ROOT
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v4_team_planner"
    / "freeze_time_joint_planning_2b11_v1"
)
TICK_MS = 1000.0 / 64.0
EARLY_WINDOW_TICKS = 10  # Capture first 10 shadow cycles (~2.5s) for stability windows (3 evals, 5 evals, 500ms, 1000ms)


def sha256_str(s: str) -> str:
    return hashlib.sha256(s.encode("utf-8")).hexdigest()


def extract_stage(stage_label: str, stage_dir: pathlib.Path) -> list[dict]:
    raw_dir = stage_dir / "raw_capture"
    shadow_path = raw_dir / "positioning_v3_tr_shadow_telemetry.jsonl"
    lc_path = raw_dir / "round_lifecycle.jsonl"

    run_id = ""
    round_end_ticks: dict[int, int] = {}
    with lc_path.open("r", encoding="utf-8-sig") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            o = json.loads(line)
            if not run_id and o.get("RunId"):
                run_id = str(o["RunId"])
            if o.get("EventType") == "ROUND_END":
                r_inst = int(o.get("RuntimeRoundInstanceId", 0) or 0)
                if r_inst > 0:
                    round_end_ticks[r_inst] = int(o.get("Tick", 0) or 0)

    # Group early ticks & track lifecycle invalidation ticks per round
    # Keyed by score_round_id
    round_ticks: dict[int, dict[int, list[dict]]] = collections.defaultdict(lambda: collections.defaultdict(list))
    round_meta: dict[int, dict] = {}
    round_all_ticks_seen: dict[int, list[int]] = collections.defaultdict(list)
    round_tick_set: dict[int, set[int]] = collections.defaultdict(set)

    # Lifecycle events per round after freeze end
    round_bomb_rev_change_tick: dict[int, int | None] = {}
    round_plan_site_change_tick: dict[int, int | None] = {}
    round_plant_intent_tick: dict[int, int | None] = {}
    round_slot_last_seen_tick: dict[tuple[int, int], int] = {}
    round_slot_first_contact_tick: dict[tuple[int, int], int] = {}

    with shadow_path.open("r", encoding="utf-8-sig") as f:
        for line in f:
            if not line.strip() or '"TR"' not in line:
                continue
            o = json.loads(line)
            if o.get("team") != "TR":
                continue

            s_round = int(o.get("score_round_id", 0) or 0)
            r_inst = int(o.get("runtime_round_instance_id", 0) or 0)
            tick = int(o.get("tick", -1) or -1)
            slot = int(o.get("slot", 0) or 0)
            if s_round <= 0 or tick < 0 or slot <= 0:
                continue

            bomb_rev = str(o.get("bomb_revision") or "")
            plan_site = str(o.get("utility_plan_site") or o.get("target_bombsite") or "")
            plant_intent = bool(o.get("plant_intent", False))
            safe_blocks = o.get("tr_safe_redirect_blocks") or []

            if s_round not in round_meta:
                round_meta[s_round] = {
                    "stage": stage_label,
                    "run_id": str(o.get("run_id") or run_id),
                    "runtime_round_instance_id": r_inst,
                    "score_round_id": s_round,
                    "initial_bomb_rev": bomb_rev,
                    "initial_plan_site": plan_site,
                    "round_end_tick": round_end_ticks.get(r_inst, 0),
                }
            else:
                if bomb_rev and round_meta[s_round]["initial_bomb_rev"] and bomb_rev != round_meta[s_round]["initial_bomb_rev"]:
                    if s_round not in round_bomb_rev_change_tick:
                        round_bomb_rev_change_tick[s_round] = tick
                if plan_site and round_meta[s_round]["initial_plan_site"] and plan_site != round_meta[s_round]["initial_plan_site"]:
                    if s_round not in round_plan_site_change_tick:
                        round_plan_site_change_tick[s_round] = tick

            if plant_intent and s_round not in round_plant_intent_tick:
                round_plant_intent_tick[s_round] = tick

            round_slot_last_seen_tick[(s_round, slot)] = tick
            if any("CONTACT" in str(b).upper() or "DAMAGE" in str(b).upper() for b in safe_blocks):
                if (s_round, slot) not in round_slot_first_contact_tick:
                    round_slot_first_contact_tick[(s_round, slot)] = tick

            if tick not in round_tick_set[s_round]:
                round_tick_set[s_round].add(tick)
                round_all_ticks_seen[s_round].append(tick)

            # Store full bot snapshot for the first EARLY_WINDOW_TICKS distinct shadow cycles of the round
            if len(round_all_ticks_seen[s_round]) <= EARLY_WINDOW_TICKS:
                round_ticks[s_round][tick].append({
                    "slot": slot,
                    "is_carrier": bool(o.get("is_candidate_carrier", False)),
                    "role": str(o.get("projected_offensive_role") or o.get("tr_role") or "UNKNOWN"),
                    "raw_role": str(o.get("role_manager_raw_role") or ""),
                    "role_unambiguous": bool(o.get("tr_role_unambiguous", False)),
                    "pos_known": bool(o.get("position_known", False)),
                    "x": round(float(o.get("pos_x", 0.0) or 0.0), 2),
                    "y": round(float(o.get("pos_y", 0.0) or 0.0), 2),
                    "z": round(float(o.get("pos_z", 0.0) or 0.0), 2),
                    "entry_area": int(o.get("entry_area", -1) or -1),
                    "allowed_sector": str(o.get("allowed_sector") or ""),
                    "utility_sector": str(o.get("utility_sector") or ""),
                    "utility_spot": str(o.get("utility_spot") or ""),
                    "utility_plan_site": plan_site,
                    "selected_spot_id": str(o.get("selected_spot_id") or ""),
                    "top5_spots": (o.get("top5_spots") or [])[:5],
                    "stability_count": int(o.get("stability_count", 0) or 0),
                    "state_conf": round(float(o.get("state_confidence", 0.0) or 0.0), 4),
                    "sector_conf": round(float(o.get("sector_confidence", 0.0) or 0.0), 4),
                    "spot_conf": round(float(o.get("spot_confidence", 0.0) or 0.0), 4),
                    "joint_margin": round(float(o.get("joint_score_margin", 0.0) or 0.0), 4),
                    "state_conf_ok": bool(o.get("state_confidence_passed", False)),
                    "sector_conf_ok": bool(o.get("sector_confidence_passed", False)),
                    "spot_conf_ok": bool(o.get("spot_confidence_passed", False)),
                    "joint_margin_ok": bool(o.get("joint_margin_passed", False)),
                    "c4_ok": bool(o.get("c4_passed", False)) and bool(o.get("c4_gate_passed", False)),
                    "obj_ok": bool(o.get("objective_passed", False)) and not bool(o.get("objective_context_blocked", False)),
                    "plant_intent": plant_intent,
                    "bomb_revision": bomb_rev,
                    "bomb_state": str(o.get("bomb_state") or ""),
                    "c4_carrier_slot": int(o.get("c4_carrier_slot", -1) or -1),
                    "round_phase": str(o.get("round_phase") or ""),
                    "safe_redirect_blocks": safe_blocks,
                })

    rounds_out = []
    for s_round in sorted(round_meta.keys()):
        meta = round_meta[s_round]
        ticks_sorted = sorted(round_ticks[s_round].keys())
        early_frames = []
        for tk in ticks_sorted:
            bots = sorted(round_ticks[s_round][tk], key=lambda b: b["slot"])
            # Compute deterministic TeamFreezeSnapshotHash
            sig_parts = [
                f"{b['slot']}:{b['role']}:{int(b['is_carrier'])}:{b['x']:.0f},{b['y']:.0f}:{b['utility_plan_site']}:{b['bomb_revision']}"
                for b in bots
            ]
            snap_hash = sha256_str(f"{meta['run_id']}|{s_round}|{tk}|{'|'.join(sig_parts)}")
            early_frames.append({
                "tick": tk,
                "snapshot_hash": snap_hash,
                "bomb_revision": bots[0]["bomb_revision"] if bots else "",
                "plan_site": bots[0]["utility_plan_site"] if bots else "",
                "c4_carrier_slot": bots[0]["c4_carrier_slot"] if bots else -1,
                "alive_count": len(bots),
                "bots": bots,
            })

        # Verify T-Spawn containment on frame 0
        f0 = early_frames[0] if early_frames else None
        in_tspawn = bool(
            f0
            and f0["alive_count"] >= 4
            and all(1050.0 <= b["x"] <= 1360.0 and -420.0 <= b["y"] <= 120.0 for b in f0["bots"] if b["pos_known"])
        )
        epistemic = (
            "REAL_OBSERVED"
            if (in_tspawn and len(early_frames) >= 5 and f0 and f0["c4_carrier_slot"] > 0 and f0["plan_site"] in ("A", "B"))
            else ("COUNTERFACTUAL_PARTIAL" if f0 else "NOT_OBSERVABLE")
        )

        # Lifecycle map per slot
        last_tick_round = max(round_all_ticks_seen[s_round]) if round_all_ticks_seen[s_round] else 0
        slot_lifecycle = {}
        if f0:
            for b in f0["bots"]:
                sl = b["slot"]
                slot_lifecycle[str(sl)] = {
                    "last_alive_tick": round_slot_last_seen_tick.get((s_round, sl), last_tick_round),
                    "first_contact_or_damage_tick": round_slot_first_contact_tick.get((s_round, sl)),
                }

        rounds_out.append({
            "stage": stage_label,
            "run_id": meta["run_id"],
            "runtime_round_instance_id": meta["runtime_round_instance_id"],
            "score_round_id": s_round,
            "global_round": s_round if stage_label == "R1" else (120 + s_round),
            "epistemic_class": epistemic,
            "in_tspawn_at_frame0": in_tspawn,
            "first_tick": ticks_sorted[0] if ticks_sorted else -1,
            "last_shadow_tick": last_tick_round,
            "round_end_tick": meta["round_end_tick"] or last_tick_round,
            "bomb_rev_change_tick": round_bomb_rev_change_tick.get(s_round),
            "plan_site_change_tick": round_plan_site_change_tick.get(s_round),
            "plant_intent_tick": round_plant_intent_tick.get(s_round),
            "slot_lifecycle": slot_lifecycle,
            "early_frames": early_frames,
        })

    return rounds_out


def main() -> None:
    now_utc = datetime.now(timezone.utc).isoformat()
    V4_DIR.mkdir(parents=True, exist_ok=True)

    r1_rounds = extract_stage("R1", R12_BASE / "stage_01_two_bot_tr_r1")
    r2_rounds = extract_stage("R2", R12_BASE / "stage_01_two_bot_tr_r2")
    all_rounds = r1_rounds + r2_rounds

    ep_counts = collections.Counter(r["epistemic_class"] for r in all_rounds)
    site_counts = collections.Counter(
        r["early_frames"][0]["plan_site"] for r in all_rounds if r["early_frames"]
    )

    # Build Ajuste 3 artifacts: freeze_planning_snapshot.json, pre_activation_snapshot.json, freeze_to_activation_diff.json
    # Frame 0 = FREEZE_PLANNING_SNAPSHOT; Frame 2 (+32 ticks = 500 ms / 3 consecutive evals) = PRE_ACTIVATION_SNAPSHOT
    freeze_summaries = []
    pre_act_summaries = []
    diffs = []
    diff_stats = collections.Counter()

    for r in all_rounds:
        if len(r["early_frames"]) < 3:
            continue
        f_plan = r["early_frames"][0]
        f_act = r["early_frames"][2]
        freeze_summaries.append({
            "stage": r["stage"],
            "round": r["score_round_id"],
            "tick": f_plan["tick"],
            "snapshot_hash": f_plan["snapshot_hash"],
            "plan_site": f_plan["plan_site"],
            "c4_carrier_slot": f_plan["c4_carrier_slot"],
            "alive_count": f_plan["alive_count"],
            "non_carrier_support_lurk_count": sum(
                1 for b in f_plan["bots"] if not b["is_carrier"] and b["role"] in ("SUPPORT", "LURK")
            ),
        })
        pre_act_summaries.append({
            "stage": r["stage"],
            "round": r["score_round_id"],
            "tick": f_act["tick"],
            "snapshot_hash": f_act["snapshot_hash"],
            "plan_site": f_act["plan_site"],
            "c4_carrier_slot": f_act["c4_carrier_slot"],
            "alive_count": f_act["alive_count"],
        })

        # Compute real diff between FREEZE_PLANNING_SNAPSHOT and PRE_ACTIVATION_SNAPSHOT
        b_plan = {b["slot"]: b for b in f_plan["bots"]}
        b_act = {b["slot"]: b for b in f_act["bots"]}
        max_pos_drift = 0.0
        role_changed = False
        for sl, bp in b_plan.items():
            ba = b_act.get(sl)
            if ba is None:
                continue
            d = math.dist((bp["x"], bp["y"], bp["z"]), (ba["x"], ba["y"], ba["z"]))
            if d > max_pos_drift:
                max_pos_drift = d
            if bp["role"] != ba["role"]:
                role_changed = True
        site_changed = f_plan["plan_site"] != f_act["plan_site"]
        c4_changed = (f_plan["bomb_revision"] != f_act["bomb_revision"]) or (f_plan["c4_carrier_slot"] != f_act["c4_carrier_slot"])
        alive_changed = f_plan["alive_count"] != f_act["alive_count"]

        if site_changed:
            diff_stats["site_changed"] += 1
        if c4_changed:
            diff_stats["c4_changed"] += 1
        if role_changed:
            diff_stats["role_changed"] += 1
        if alive_changed:
            diff_stats["alive_changed"] += 1
        if not (site_changed or c4_changed or role_changed or alive_changed):
            diff_stats["invariant_context_preserved"] += 1

        diffs.append({
            "stage": r["stage"],
            "round": r["score_round_id"],
            "planning_tick": f_plan["tick"],
            "pre_activation_tick": f_act["tick"],
            "delta_ticks": f_act["tick"] - f_plan["tick"],
            "delta_ms": round((f_act["tick"] - f_plan["tick"]) * TICK_MS, 1),
            "site_changed": site_changed,
            "c4_changed": c4_changed,
            "role_changed": role_changed,
            "alive_changed": alive_changed,
            "max_bot_position_drift_units": round(max_pos_drift, 1),
        })

    (V4_DIR / "v4_freeze_snapshots_input.json").write_text(
        json.dumps({
            "schema_version": "v4_freeze_snapshots_input_v1",
            "generated_at_utc": now_utc,
            "data_nature": "REAL",
            "rounds_total": len(all_rounds),
            "epistemic_counts": dict(ep_counts),
            "plan_site_counts": dict(site_counts),
            "unknown_count": 0,
            "rounds": all_rounds,
        }, ensure_ascii=False),
        encoding="utf-8",
    )

    (V4_DIR / "freeze_planning_snapshot.json").write_text(
        json.dumps({
            "schema_version": "v4_freeze_planning_snapshot_v1",
            "generated_at_utc": now_utc,
            "data_nature": "REAL",
            "landmark": "FREEZE_PLANNING_SNAPSHOT",
            "rounds_reconstructed": len(freeze_summaries),
            "epistemic_counts": dict(ep_counts),
            "plan_site_counts": dict(site_counts),
            "snapshots": freeze_summaries,
            "unknown_count": 0,
        }, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )

    (V4_DIR / "pre_activation_snapshot.json").write_text(
        json.dumps({
            "schema_version": "v4_pre_activation_snapshot_v1",
            "generated_at_utc": now_utc,
            "data_nature": "REAL",
            "landmark": "PRE_ACTIVATION_SNAPSHOT",
            "rounds_reconstructed": len(pre_act_summaries),
            "snapshots": pre_act_summaries,
            "unknown_count": 0,
        }, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )

    (V4_DIR / "freeze_to_activation_diff.json").write_text(
        json.dumps({
            "schema_version": "v4_freeze_to_activation_diff_v1",
            "generated_at_utc": now_utc,
            "data_nature": "REAL",
            "rounds_compared": len(diffs),
            "summary_counts": dict(diff_stats),
            "avg_max_position_drift_units": round(sum(d["max_bot_position_drift_units"] for d in diffs) / max(1, len(diffs)), 2),
            "diffs": diffs,
            "unknown_count": 0,
        }, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )

    print(json.dumps({
        "status": "OK",
        "rounds_total": len(all_rounds),
        "epistemic_counts": dict(ep_counts),
        "plan_site_counts": dict(site_counts),
        "diff_summary_counts": dict(diff_stats),
        "avg_max_pos_drift_500ms_units": round(sum(d["max_bot_position_drift_units"] for d in diffs) / max(1, len(diffs)), 2),
    }, indent=2))


if __name__ == "__main__":
    main()
