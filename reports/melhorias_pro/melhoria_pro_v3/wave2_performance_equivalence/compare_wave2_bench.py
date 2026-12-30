import json
import os
from datetime import datetime, timezone

BASE_DIR = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "wave2_performance_equivalence")
BEFORE_PATH = os.path.join(BASE_DIR, "bench_before.json")
AFTER_PATH = os.path.join(BASE_DIR, "bench_after.json")
OUT_PATH = os.path.join(BASE_DIR, "bench_before_after_comparison.json")


def pct_delta(before, after):
    if before is None or after is None:
        return None
    if before == 0:
        return None
    return round(((after - before) / abs(before)) * 100.0, 2)


def abs_delta(before, after):
    if before is None or after is None:
        return None
    return round(after - before, 4)


def pair(before, after):
    return {
        "before": before,
        "after": after,
        "delta": abs_delta(before, after),
        "delta_pct": pct_delta(before, after),
    }


def comp_map(data):
    comps = (data.get("components") or {}).get("components") or []
    return {c["Name"]: c for c in comps if "Name" in c}


def main():
    with open(BEFORE_PATH, "r", encoding="utf-8") as f:
        before = json.load(f)
    with open(AFTER_PATH, "r", encoding="utf-8") as f:
        after = json.load(f)

    bt = before.get("server_tick") or {}
    at = after.get("server_tick") or {}
    btw = bt.get("tick_wall_delta_ms") or {}
    atw = at.get("tick_wall_delta_ms") or {}
    bov = bt.get("overruns") or {}
    aov = at.get("overruns") or {}
    bgc = bt.get("gc_and_memory") or {}
    agc = at.get("gc_and_memory") or {}
    bcpu = bt.get("process_cpu_vs_wall") or {}
    acpu = at.get("process_cpu_vs_wall") or {}
    bml = before.get("mlmove_latency") or {}
    aml = after.get("mlmove_latency") or {}
    bmll = bml.get("latency_ms") or {}
    amll = aml.get("latency_ms") or {}
    btr_i = before.get("tr_trace_integrity") or {}
    atr_i = after.get("tr_trace_integrity") or {}
    btr_s = before.get("tr_summary") or {}
    atr_s = after.get("tr_summary") or {}

    bcm = comp_map(before)
    acm = comp_map(after)
    tracked = [
        "OnTick_Total",
        "PositioningV4_TR",
        "PositioningV4_CT",
        "OpeningRouteAndShadow",
        "BotLocomotionDriver_Total",
        "BotLocomotionDriver_NavAndObjectives",
        "MovementArbitrator_ResolveAndApply",
        "MicroMoveEngine_OnTick",
        "RadarTelemetryService",
        "CombatAdapter",
        "MobilityController",
        "UtilityTaskCoordinator_OnTick",
        "UtilityTaskCoordinator_Schedule",
        "UtilityThrowCoordinator",
        "PacingController",
    ]
    components_cmp = {}
    for name in tracked:
        bc = bcm.get(name) or {}
        ac = acm.get(name) or {}
        components_cmp[name] = {
            "mean_ms": pair(bc.get("MeanMs"), ac.get("MeanMs")),
            "p50_ms": pair(bc.get("P50Ms"), ac.get("P50Ms")),
            "p95_ms": pair(bc.get("P95Ms"), ac.get("P95Ms")),
            "p99_ms": pair(bc.get("P99Ms"), ac.get("P99Ms")),
            "max_ms": pair(bc.get("MaxMs"), ac.get("MaxMs")),
            "total_ms": pair(bc.get("TotalMs"), ac.get("TotalMs")),
        }

    # Normalize GC per 1000 ticks for fair comparison if tick counts differ slightly
    bticks = bt.get("total_ticks_measured") or 1
    aticks = at.get("total_ticks_measured") or 1

    comparison = {
        "schema": "csbot.wave2_bench_comparison.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "conditions": {
            "before_dll_sha256": before.get("dll_sha256"),
            "after_dll_sha256": after.get("dll_sha256"),
            "duration_requested_s": {
                "before": before.get("duration_requested_s"),
                "after": after.get("duration_requested_s"),
            },
            "tv_enable": {
                "before": before.get("tv_enable"),
                "after": after.get("tv_enable"),
            },
            "completed": {
                "before": before.get("completed"),
                "after": after.get("completed"),
            },
            "active_bots_avg": pair(bt.get("active_bots_avg"), at.get("active_bots_avg")),
            "total_ticks_measured": pair(bt.get("total_ticks_measured"), at.get("total_ticks_measured")),
        },
        "tick_metrics": {
            "effective_tickrate_hz": pair(bt.get("effective_tickrate_hz"), at.get("effective_tickrate_hz")),
            "mean_ms": pair(btw.get("mean"), atw.get("mean")),
            "p50_ms": pair(btw.get("p50"), atw.get("p50")),
            "p95_ms": pair(btw.get("p95"), atw.get("p95")),
            "p99_ms": pair(btw.get("p99"), atw.get("p99")),
            "max_ms": pair(btw.get("max"), atw.get("max")),
            "ticks_over_budget": pair(bov.get("ticks_over_budget"), aov.get("ticks_over_budget")),
            "pct_over_budget": pair(bov.get("pct_over_budget"), aov.get("pct_over_budget")),
            "ticks_over_20ms": pair(bov.get("ticks_over_20ms"), aov.get("ticks_over_20ms")),
            "ticks_over_31_25ms": pair(bov.get("ticks_over_31_25ms"), aov.get("ticks_over_31_25ms")),
            "accumulated_overrun_ms": pair(bov.get("accumulated_overrun_ms"), aov.get("accumulated_overrun_ms")),
        },
        "gc_and_memory": {
            "gc_gen0_collections": pair(bgc.get("gc_gen0_collections"), agc.get("gc_gen0_collections")),
            "gc_gen0_per_1000_ticks": pair(
                round((bgc.get("gc_gen0_collections") or 0) * 1000.0 / bticks, 2),
                round((agc.get("gc_gen0_collections") or 0) * 1000.0 / aticks, 2),
            ),
            "gc_gen1_collections": pair(bgc.get("gc_gen1_collections"), agc.get("gc_gen1_collections")),
            "gc_gen2_collections": pair(bgc.get("gc_gen2_collections"), agc.get("gc_gen2_collections")),
            "managed_heap_avg_mb": pair(bgc.get("managed_heap_avg_mb"), agc.get("managed_heap_avg_mb")),
            "managed_heap_peak_mb": pair(bgc.get("managed_heap_peak_mb"), agc.get("managed_heap_peak_mb")),
        },
        "cpu_and_os": {
            "cpu_cores_equivalent": pair(bcpu.get("cpu_cores_equivalent"), acpu.get("cpu_cores_equivalent")),
            "cpu_total_host_pct": pair(bcpu.get("cpu_total_host_pct"), acpu.get("cpu_total_host_pct")),
            "os_proc_cpu_1core_avg_pct": pair(
                (before.get("os_summary") or {}).get("proc_cpu_1core_avg_pct"),
                (after.get("os_summary") or {}).get("proc_cpu_1core_avg_pct"),
            ),
            "os_rss_mb_avg": pair(
                (before.get("os_summary") or {}).get("rss_mb_avg"),
                (after.get("os_summary") or {}).get("rss_mb_avg"),
            ),
        },
        "mlmove": {
            "total_inferences": pair(bml.get("total_onnx_inferences"), aml.get("total_onnx_inferences")),
            "observed_hz": pair(bml.get("observed_inference_hz"), aml.get("observed_inference_hz")),
            "p50_ms": pair(bmll.get("p50"), amll.get("p50")),
            "p95_ms": pair(bmll.get("p95"), amll.get("p95")),
            "p99_ms": pair(bmll.get("p99"), amll.get("p99")),
            "max_ms": pair(bmll.get("max"), amll.get("max")),
            "input_nan_or_inf": pair(bml.get("input_nan_or_inf_count"), aml.get("input_nan_or_inf_count")),
            "output_nan_or_inf": pair(bml.get("output_nan_or_inf_count"), aml.get("output_nan_or_inf_count")),
        },
        "tr_trace_integrity": {
            "before": btr_i,
            "after": atr_i,
            "summary_records_written": pair(
                btr_s.get("tick_trace_records_written"), atr_s.get("tick_trace_records_written")
            ),
            "after_trace_overflow_count": atr_s.get("trace_overflow_count"),
            "after_trace_write_errors": atr_s.get("trace_write_errors"),
            "after_integrity_match": (
                atr_i.get("invalid_json_lines") == 0
                and atr_i.get("lines") == atr_s.get("tick_trace_records_written")
            ),
        },
        "components": components_cmp,
    }

    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(comparison, f, indent=2, ensure_ascii=False)

    def fmt(lbl, p):
        return f"{lbl}: {p['before']} -> {p['after']} ({p['delta_pct']}%)"

    print("WAVE2_BENCH_COMPARE_OK")
    print(fmt("hz", comparison["tick_metrics"]["effective_tickrate_hz"]))
    print(fmt("tick_p50_ms", comparison["tick_metrics"]["p50_ms"]))
    print(fmt("tick_p95_ms", comparison["tick_metrics"]["p95_ms"]))
    print(fmt("tick_p99_ms", comparison["tick_metrics"]["p99_ms"]))
    print(fmt("pct_over_budget", comparison["tick_metrics"]["pct_over_budget"]))
    print(fmt("gc_gen0", comparison["gc_and_memory"]["gc_gen0_collections"]))
    print(fmt("gc_gen0_per_1k", comparison["gc_and_memory"]["gc_gen0_per_1000_ticks"]))
    print(fmt("OnTick_Total_mean", components_cmp["OnTick_Total"]["mean_ms"]))
    print(fmt("OnTick_Total_p95", components_cmp["OnTick_Total"]["p95_ms"]))
    print(fmt("V4_TR_mean", components_cmp["PositioningV4_TR"]["mean_ms"]))
    print(fmt("V4_TR_p95", components_cmp["PositioningV4_TR"]["p95_ms"]))
    print(fmt("V4_TR_max", components_cmp["PositioningV4_TR"]["max_ms"]))
    print(fmt("V4_CT_mean", components_cmp["PositioningV4_CT"]["mean_ms"]))
    print(fmt("V4_CT_p95", components_cmp["PositioningV4_CT"]["p95_ms"]))
    print(fmt("BotLoco_mean", components_cmp["BotLocomotionDriver_Total"]["mean_ms"]))
    print(fmt("MicroMove_mean", components_cmp["MicroMoveEngine_OnTick"]["mean_ms"]))
    print(fmt("Radar_mean", components_cmp["RadarTelemetryService"]["mean_ms"]))
    print(fmt("Radar_p95", components_cmp["RadarTelemetryService"]["p95_ms"]))
    print(f"tr_trace_after: lines={atr_i.get('lines')} bad_json={atr_i.get('invalid_json_lines')} summary_written={atr_s.get('tick_trace_records_written')} overflow={atr_s.get('trace_overflow_count')} write_err={atr_s.get('trace_write_errors')}")
    print("OUT:", OUT_PATH)


if __name__ == "__main__":
    main()
