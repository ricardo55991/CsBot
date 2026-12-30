"""PERF-10: Correlacionador temporal [-5s, +5s] de alertas de latência cliente <-> servidor.

NOTA: O plugin do servidor NÃO detecta a cor do HUD do cliente CS2.
Este script correlaciona janelas [-5s, +5s] capturadas em:
  - perf10_latency_windows_<match_id>.jsonl (servidor)
  - telemetria/marcadores do cliente (JSONL ou CSV com utc_ticks/timestamp_utc, frame_time_ms, fps, ping_ms, jitter_ms, loss_pct)

Classificações canônicas estritas:
  - CLIENT_FRAME_TIME_SPIKE
  - NETWORK_RTT_SPIKE
  - NETWORK_JITTER_OR_LOSS
  - SERVER_TICK_SPIKE
  - PLUGIN_COMPONENT_SPIKE
  - MULTIFACTOR
  - INSUFFICIENT_EVIDENCE
"""

from __future__ import annotations

import argparse
import json
from pathlib import Path
from typing import Any

WINDOW_HALF_SECONDS = 5.0

# Limiares conservadores de classificação (apenas diagnóstico, não mascaram nada)
CLIENT_FRAME_SPIKE_MS = 33.33      # < 30 FPS instantâneo
NET_RTT_SPIKE_MS = 60.0            # delta ou pico de ping significativo em LAN/local
NET_JITTER_SPIKE_MS = 12.0
NET_LOSS_SPIKE_PCT = 1.0
SERVER_TICK_SPIKE_MS = 25.0        # > 1.6x do orçamento de 15.625ms @ 64 Hz
PLUGIN_COMPONENT_SPIKE_MS = 12.0   # > 75% do orçamento de tick em componente/OnTick


def classify_correlated_window(
    server_samples: list[dict[str, Any]],
    client_samples: list[dict[str, Any]],
) -> dict[str, Any]:
    """Classifica uma janela [-5s, +5s] sem declarar causa-raiz sem correlação."""
    has_server = len(server_samples) > 0
    has_client = len(client_samples) > 0
    if not has_server and not has_client:
        return {
            "classification": "INSUFFICIENT_EVIDENCE",
            "factors": [],
            "reason": "no_server_or_client_samples_in_window",
            "metrics": {},
        }

    factors: list[str] = []
    metrics: dict[str, Any] = {
        "server_sample_count": len(server_samples),
        "client_sample_count": len(client_samples),
    }

    if has_server:
        max_dt = max(float(s.get("dt", 0.0)) for s in server_samples)
        max_ot = max(float(s.get("ot", 0.0)) for s in server_samples)
        max_arb = max(float(s.get("arb", 0.0)) for s in server_samples)
        max_v4tr = max(float(s.get("v4tr", 0.0)) for s in server_samples)
        max_v4ct = max(float(s.get("v4ct", 0.0)) for s in server_samples)
        max_loc = max(float(s.get("loc", 0.0)) for s in server_samples)
        max_ml = max(float(s.get("ml", 0.0)) for s in server_samples)
        gc2_sum = sum(int(s.get("g2", 0)) for s in server_samples)
        plugin_peak = max(max_ot, max_arb, max_v4tr, max_v4ct, max_loc, max_ml)
        freeze_count = sum(1 for s in server_samples if bool(s.get("frz", False)))
        rst_count = sum(1 for s in server_samples if bool(s.get("rst", False)))
        rst_spike_count = sum(1 for s in server_samples if bool(s.get("rst", False)) and float(s.get("dt", 0.0)) >= SERVER_TICK_SPIKE_MS)
        d_rstart: list[int] = []
        for s in server_samples:
            try:
                v = int(s.get("d_rstart", -1))
                if v >= 0:
                    d_rstart.append(v)
            except Exception:
                pass
        metrics.update({
            "server_max_tick_ms": round(max_dt, 3),
            "server_max_ontick_ms": round(max_ot, 3),
            "server_max_arb_ms": round(max_arb, 3),
            "server_max_v4tr_ms": round(max_v4tr, 3),
            "server_max_v4ct_ms": round(max_v4ct, 3),
            "server_max_locomotion_ms": round(max_loc, 3),
            "server_max_mlmove_ms": round(max_ml, 3),
            "server_gc2_delta_sum": gc2_sum,
            "server_component_peak_ms": round(plugin_peak, 3),
            "freeze_samples": freeze_count,
            "round_start_transition_samples": rst_count,
            "round_start_transition_spike_samples": rst_spike_count,
            "delta_from_round_start_tick_min": min(d_rstart) if d_rstart else None,
            "delta_from_round_start_tick_max": max(d_rstart) if d_rstart else None,
        })
        if plugin_peak >= PLUGIN_COMPONENT_SPIKE_MS:
            factors.append("PLUGIN_COMPONENT_SPIKE")
        elif max_dt >= SERVER_TICK_SPIKE_MS:
            factors.append("SERVER_TICK_SPIKE")

    if has_client:
        max_ft = max(float(c.get("frame_time_ms", 0.0)) for c in client_samples)
        max_ping = max(float(c.get("ping_ms", 0.0)) for c in client_samples)
        max_jitter = max(float(c.get("jitter_ms", 0.0)) for c in client_samples)
        max_loss = max(float(c.get("loss_pct", 0.0)) for c in client_samples)
        metrics.update({
            "client_max_frame_time_ms": round(max_ft, 3),
            "client_max_ping_ms": round(max_ping, 3),
            "client_max_jitter_ms": round(max_jitter, 3),
            "client_max_loss_pct": round(max_loss, 3),
        })
        if max_ft >= CLIENT_FRAME_SPIKE_MS:
            factors.append("CLIENT_FRAME_TIME_SPIKE")
        if max_ping >= NET_RTT_SPIKE_MS:
            factors.append("NETWORK_RTT_SPIKE")
        if max_jitter >= NET_JITTER_SPIKE_MS or max_loss >= NET_LOSS_SPIKE_PCT:
            factors.append("NETWORK_JITTER_OR_LOSS")

    if not factors:
        return {
            "classification": "INSUFFICIENT_EVIDENCE",
            "factors": [],
            "reason": "no_threshold_exceeded_in_correlated_window" if has_client else "missing_client_samples_and_no_server_spike",
            "metrics": metrics,
        }
    if len(factors) == 1:
        return {
            "classification": factors[0],
            "factors": factors,
            "reason": f"single_correlated_factor:{factors[0]}",
            "metrics": metrics,
        }
    return {
        "classification": "MULTIFACTOR",
        "factors": factors,
        "reason": "multiple_correlated_factors:" + ",".join(factors),
        "metrics": metrics,
    }


def correlate_windows(
    server_windows: list[dict[str, Any]],
    client_samples: list[dict[str, Any]],
    clock_offset_ticks: int = 0,
) -> list[dict[str, Any]]:
    """Correlaciona janelas [-5s, +5s] do servidor com amostras do cliente via UTC ticks."""
    half_ticks = int(WINDOW_HALF_SECONDS * 10_000_000)
    results: list[dict[str, Any]] = []
    for win in server_windows:
        trig_utc = int(win.get("client_utc_ticks") or win.get("trigger_utc_ticks") or 0)
        srv_samples = list(win.get("pre_samples", [])) + list(win.get("post_samples", []))
        matched_cli = []
        if trig_utc > 0 and client_samples:
            for c in client_samples:
                c_utc = int(c.get("utc_ticks", 0)) + clock_offset_ticks
                if abs(c_utc - trig_utc) <= half_ticks:
                    matched_cli.append(c)
        verdict = classify_correlated_window(srv_samples, matched_cli)
        results.append({
            "match_id": win.get("match_id", ""),
            "marker_id": win.get("marker_id", ""),
            "source": win.get("source", ""),
            "round_id": win.get("round_id", 0),
            "trigger_server_tick": win.get("trigger_server_tick", 0),
            "trigger_utc_ticks": trig_utc,
            "window_half_seconds": WINDOW_HALF_SECONDS,
            "detects_client_hud_color": False,
            **verdict,
        })
    return results


def _load_jsonl(path: Path) -> list[dict[str, Any]]:
    if not path.is_file():
        return []
    out: list[dict[str, Any]] = []
    for ln in path.read_text(encoding="utf-8", errors="replace").splitlines():
        if not ln.strip():
            continue
        out.append(json.loads(ln))
    return out


def main() -> int:
    parser = argparse.ArgumentParser(description="Correlacionador PERF-10 cliente <-> servidor (janela [-5s, +5s])")
    parser.add_argument("--server-jsonl", required=True, help="Caminho para perf10_latency_windows_<match_id>.jsonl")
    parser.add_argument("--client-jsonl", default="", help="Opcional: JSONL de telemetria/marcadores do cliente")
    parser.add_argument("--clock-offset-ms", type=float, default=0.0, help="Offset UTC cliente->servidor em ms")
    parser.add_argument("--out", required=True, help="Arquivo JSON de saída")
    args = parser.parse_args()

    srv_wins = _load_jsonl(Path(args.server_jsonl))
    cli_samples = _load_jsonl(Path(args.client_jsonl)) if args.client_jsonl else []
    offset_ticks = int(args.clock_offset_ms * 10_000)
    correlated = correlate_windows(srv_wins, cli_samples, clock_offset_ticks=offset_ticks)

    by_classification: dict[str, int] = {}
    round_start_transition_spikes = 0
    freeze_windows = 0
    for row in correlated:
        cls = str(row.get("classification", "INSUFFICIENT_EVIDENCE"))
        by_classification[cls] = by_classification.get(cls, 0) + 1
        m = row.get("metrics", {}) or {}
        if int(m.get("round_start_transition_spike_samples", 0) or 0) > 0:
            round_start_transition_spikes += 1
        if int(m.get("freeze_samples", 0) or 0) > 0:
            freeze_windows += 1

    payload = {
        "schema": "csbot.perf10_correlation_report.v1",
        "detects_client_hud_color": False,
        "status": "INSTRUMENTED_AWAITING_CLIENT_CAPTURE" if not cli_samples else "CORRELATED",
        "window_half_seconds": WINDOW_HALF_SECONDS,
        "server_windows_count": len(srv_wins),
        "client_samples_count": len(cli_samples),
        "by_classification": by_classification,
        "round_start_transition_spikes": round_start_transition_spikes,
        "freeze_phase_windows": freeze_windows,
        "correlated_windows": correlated,
    }
    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    print(f"[PERF-10] WRITTEN {out_path.as_posix()} | windows={len(correlated)} client_samples={len(cli_samples)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
