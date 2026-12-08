#!/usr/bin/env python3
"""
Macrofase 2B.10.25-R3 — Fase E (Extrator de Snapshots Causais de R1+R2 para Replay C# Exato).
Seleciona e deduplica snapshots causais por (stage, round, tick) contendo TODOS os bots SUPPORT/LURK
nao-carrier vivos naquele tick com posicao real (x,y,z), top5_spots, streaks reconstruidos por spot,
roles, setores, confidences, gates de C4/objetivo/safe_redirect/distribution e reservas.
"""
from __future__ import annotations

import hashlib
import json
from collections import defaultdict
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

REPO = Path(__file__).resolve().parents[2]
MACRO_DIR = REPO / "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/multibot_to_playable_release_2b1025_v1"
R1_DIR = MACRO_DIR / "stage_01_two_bot_tr_r1"
R2_DIR = MACRO_DIR / "stage_01_two_bot_tr_r2"
R3_DIR = MACRO_DIR / "stage_01_two_bot_tr_r3"


def main() -> int:
    R3_DIR.mkdir(parents=True, exist_ok=True)
    snapshots: list[dict[str, Any]] = []
    seen_material_keys: set[tuple[Any, ...]] = set()

    for stage_name, st_dir in (("R1", R1_DIR), ("R2", R2_DIR)):
        sh_p = st_dir / "raw_capture/positioning_v3_tr_shadow_telemetry.jsonl"
        top5_streaks: dict[tuple[int, int], tuple[str, dict[str, int]]] = {}
        cur_rid = -1
        cur_tick = -1
        cur_bots: list[dict[str, Any]] = []
        cur_run_id = ""
        cur_bomb_rev = ""
        cur_plan_site = ""

        def flush() -> None:
            if cur_rid <= 0 or not cur_bots:
                return
            # Filtrar bots SUPPORT/LURK nao-carrier com posicao conhecida
            sl_bots = [b for b in cur_bots if b["role"] in ("SUPPORT", "LURK") and (not b["is_carrier"]) and b["pos_known"]]
            if not sl_bots:
                return
            # Incluir TODOS os ticks com >= 2 bots SL, OU com algum bot LURK, OU com algum bot elegivel/streak>=5
            has_lurk = any(b["role"] == "LURK" for b in sl_bots)
            has_multi_sl = len(sl_bots) >= 2
            has_ready_cand = any(b["stab_ok"] or b["route_ok"] for b in sl_bots)
            if not (has_multi_sl or has_lurk or has_ready_cand):
                return

            # Deduplicar por mudanca material de posicao (grid 32u), roles, top5_spots e reservas
            mat_key = (
                stage_name,
                cur_rid,
                tuple(
                    (
                        b["slot"],
                        b["role"],
                        int(b["x"] // 32),
                        int(b["y"] // 32),
                        b["allowed_sector"],
                        tuple(b["top5_spots"][:5]),
                        tuple(sorted(b["reserved_spot_ids"])),
                        b["c4_ok"],
                        b["obj_ok"],
                        b["safe_ok"],
                        b["dist_ok"],
                    )
                    for b in sorted(sl_bots, key=lambda x: x["slot"])
                ),
            )
            if mat_key in seen_material_keys:
                return
            seen_material_keys.add(mat_key)

            snap_payload = f"{stage_name}|{cur_run_id}|{cur_rid}|{cur_tick}|{cur_bomb_rev}|{len(sl_bots)}"
            snap_hash = hashlib.sha256(snap_payload.encode("utf-8")).hexdigest()
            snapshots.append({
                "stage": stage_name,
                "run_id": cur_run_id,
                "round": cur_rid,
                "tick": cur_tick,
                "snapshot_hash": snap_hash,
                "bomb_revision": cur_bomb_rev,
                "plan_site": cur_plan_site,
                "bots": sorted(sl_bots, key=lambda x: x["slot"]),
            })

        with sh_p.open("r", encoding="utf-8-sig", errors="ignore") as f:
            for ln in f:
                if not ln.strip():
                    continue
                ev = json.loads(ln)
                rid = int(ev.get("runtime_round_instance_id", 0))
                if rid <= 0:
                    continue
                tk = int(ev.get("tick", 0))
                slot = int(ev.get("slot", 0))
                if rid != cur_rid or tk != cur_tick:
                    flush()
                    cur_bots = []
                    cur_rid = rid
                    cur_tick = tk
                    cur_run_id = str(ev.get("run_id") or "")
                    cur_bomb_rev = str(ev.get("bomb_revision") or "")
                    cur_plan_site = str(ev.get("utility_plan_site") or "")

                state_name = str(ev.get("decoded_state_name") or "")
                top5 = [sp for sp in (ev.get("top5_spots") or []) if sp and sp != "NO_VALID_CANDIDATE"]
                st_key = (rid, slot)
                prev_st, prev_map = top5_streaks.get(st_key, ("", {}))
                next_map: dict[str, int] = {}
                if state_name and top5:
                    if prev_st == state_name:
                        for sp in top5:
                            next_map[sp] = prev_map.get(sp, 0) + 1
                    else:
                        for sp in top5:
                            next_map[sp] = 1
                    top5_streaks[st_key] = (state_name, next_map)
                else:
                    top5_streaks.pop(st_key, None)

                role = str(ev.get("projected_offensive_role") or ev.get("tr_role") or "UNKNOWN").upper()
                cur_bots.append({
                    "slot": slot,
                    "role": role,
                    "raw_role": str(ev.get("role_manager_raw_role") or ""),
                    "is_carrier": bool(ev.get("is_candidate_carrier", False)),
                    "pos_known": bool(ev.get("position_known", False)),
                    "x": round(float(ev.get("pos_x", 0.0)), 2),
                    "y": round(float(ev.get("pos_y", 0.0)), 2),
                    "z": round(float(ev.get("pos_z", 0.0)), 2),
                    "allowed_sector": str(ev.get("allowed_sector") or ""),
                    "selected_spot_id": str(ev.get("selected_spot_id") or ""),
                    "top5_spots": top5[:5],
                    "streaks_by_spot": {sp: next_map.get(sp, 0) for sp in top5[:5]},
                    "state_conf": round(float(ev.get("state_confidence", 0.0)), 4),
                    "sector_conf": round(float(ev.get("sector_confidence", 0.0)), 4),
                    "spot_conf": round(float(ev.get("spot_confidence", 0.0)), 4),
                    "joint_margin": round(float(ev.get("joint_score_margin", 0.0)), 4),
                    "state_conf_ok": bool(ev.get("state_confidence_passed", False)),
                    "sector_conf_ok": bool(ev.get("sector_confidence_passed", False)),
                    "spot_conf_ok": bool(ev.get("spot_confidence_passed", False)),
                    "joint_margin_ok": bool(ev.get("joint_margin_passed", False)),
                    "stab_ok": bool(ev.get("stability_passed", False)),
                    "route_ok": bool(ev.get("route_certified", False)),
                    "c4_ok": bool(ev.get("c4_gate_passed", False)),
                    "obj_ok": bool(ev.get("objective_passed", False)),
                    "safe_ok": bool(ev.get("safe_redirect_passed", False)),
                    "dist_ok": bool(ev.get("team_distribution_passed", False)),
                    "plant_intent": bool(ev.get("plant_intent", False)),
                    "reserved_spot_ids": list(ev.get("reserved_spot_ids") or []),
                })
        flush()

    out_path = R3_DIR / "selected_causal_snapshots_input.json"
    out_doc = {
        "schema_version": "r3_selected_causal_snapshots_input_v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "epistemic_class": "REAL_OBSERVED",
        "total_snapshots": len(snapshots),
        "snapshots_with_ge2_sl_bots": sum(1 for s in snapshots if len(s["bots"]) >= 2),
        "snapshots": snapshots,
    }
    out_path.write_text(json.dumps(out_doc, ensure_ascii=False), encoding="utf-8")
    print(f"[R3_PHASE_E_EXTRACT] total_snapshots={len(snapshots)} ge2_sl={out_doc['snapshots_with_ge2_sl_bots']} size={out_path.stat().st_size}B")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
