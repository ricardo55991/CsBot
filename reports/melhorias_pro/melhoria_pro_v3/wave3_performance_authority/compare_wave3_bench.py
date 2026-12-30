import json
import os
from datetime import datetime, timezone

BASE_DIR = os.path.join("reports", "melhorias_pro", "melhoria_pro_v3", "wave3_performance_authority")
BEFORE_PATH = os.path.join(BASE_DIR, "bench_before.json")
AFTER_PATH = os.path.join(BASE_DIR, "bench_after.json")
OUT_PATH = os.path.join(BASE_DIR, "bench_before_after_comparison.json")


def pct_delta(before, after):
    if before is None or after is None or before == 0:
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


def spike_breakdown(st):
    sp = st.get("recent_spikes_over_24ms_or_gc2") or []
    plugin_dom = sum(1 for s in sp if s.get("OnTickPluginMs", 0) > 20)
    gc_heavy = sum(1 for s in sp if s.get("GcGen0Delta", 0) >= 3)
    ext_jitter = sum(1 for s in sp if s.get("OnTickPluginMs", 0) <= 10)
    return {
        "spikes_over_24ms_sampled": len(sp),
        "plugin_dominant_gt_20ms": plugin_dom,
        "gc_heavy_gen0_ge_3": gc_heavy,
        "engine_or_os_jitter_plugin_le_10ms": ext_jitter,
    }


def main():
    before = json.load(open(BEFORE_PATH, encoding="utf-8"))
    after = json.load(open(AFTER_PATH, encoding="utf-8"))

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
    btr_s = before.get("tr_summary") or {}
    atr_s = after.get("tr_summary") or {}
    bct_s = before.get("ct_summary") or {}
    act_s = after.get("ct_summary") or {}
    atr_i = after.get("tr_trace_integrity") or {}

    bcm = comp_map(before)
    acm = comp_map(after)
    tracked = [
        "OnTick_Total",
        "MovementArbitrator_ResolveAndApply",
        "BotLocomotionDriver_Total",
        "BotLocomotionDriver_NavAndObjectives",
        "PositioningV4_TR",
        "PositioningV4_CT",
        "MicroMoveEngine_OnTick",
        "RadarTelemetryService",
        "OpeningRouteAndShadow",
        "CombatAdapter",
        "MobilityController",
        "UtilityTaskCoordinator_OnTick",
        "UtilityTaskCoordinator_Schedule",
    ]
    components_cmp = {}
    for name in tracked:
        bc, ac = bcm.get(name) or {}, acm.get(name) or {}
        components_cmp[name] = {
            "mean_ms": pair(bc.get("MeanMs"), ac.get("MeanMs")),
            "p50_ms": pair(bc.get("P50Ms"), ac.get("P50Ms")),
            "p95_ms": pair(bc.get("P95Ms"), ac.get("P95Ms")),
            "p99_ms": pair(bc.get("P99Ms"), ac.get("P99Ms")),
            "max_ms": pair(bc.get("MaxMs"), ac.get("MaxMs")),
            "total_ms": pair(bc.get("TotalMs"), ac.get("TotalMs")),
        }

    bticks = bt.get("total_ticks_measured") or 1
    aticks = at.get("total_ticks_measured") or 1

    comparison = {
        "schema": "csbot.wave3_bench_comparison.v1",
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        "data_nature": "REAL",
        "conditions": {
            "before_dll_sha256": before.get("dll_sha256"),
            "after_dll_sha256": after.get("dll_sha256"),
            "duration_requested_s": {"before": before.get("duration_requested_s"), "after": after.get("duration_requested_s")},
            "tv_enable": {"before": before.get("tv_enable"), "after": after.get("tv_enable")},
            "active_bots_avg": pair(bt.get("active_bots_avg"), at.get("active_bots_avg")),
            "total_ticks_measured": pair(bt.get("total_ticks_measured"), at.get("total_ticks_measured")),
        },
        "separated_dimensions": {
            "PLUGIN_LATENCY": {
                "OnTick_Total": components_cmp["OnTick_Total"],
                "MovementArbitrator_ResolveAndApply": components_cmp["MovementArbitrator_ResolveAndApply"],
                "BotLocomotionDriver_Total": components_cmp["BotLocomotionDriver_Total"],
                "BotLocomotionDriver_NavAndObjectives": components_cmp["BotLocomotionDriver_NavAndObjectives"],
            },
            "ENGINE_OR_OS_JITTER": {
                "effective_tickrate_hz": pair(bt.get("effective_tickrate_hz"), at.get("effective_tickrate_hz")),
                "tick_p50_ms": pair(btw.get("p50"), atw.get("p50")),
                "tick_p95_ms": pair(btw.get("p95"), atw.get("p95")),
                "tick_p99_ms": pair(btw.get("p99"), atw.get("p99")),
                "pct_over_budget": pair(bov.get("pct_over_budget"), aov.get("pct_over_budget")),
                "ticks_over_20ms": pair(bov.get("ticks_over_20ms"), aov.get("ticks_over_20ms")),
                "ticks_over_31_25ms": pair(bov.get("ticks_over_31_25ms"), aov.get("ticks_over_31_25ms")),
                "spike_breakdown_before": spike_breakdown(bt),
                "spike_breakdown_after": spike_breakdown(at),
            },
            "GC_PRESSURE": {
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
            "AUTHORITY_CONTENTION": {
                "tr_suppressed_weapon_writes": pair(
                    btr_s.get("suppressed_weapon_writes_count"),
                    atr_s.get("suppressed_weapon_writes_count"),
                ),
                "ct_suppressed_weapon_writes": pair(
                    bct_s.get("suppressed_weapon_writes_count"),
                    act_s.get("suppressed_weapon_writes_count"),
                ),
                "tr_concurrent_authority_ticks": pair(
                    btr_s.get("concurrent_authority_ticks"),
                    atr_s.get("concurrent_authority_ticks"),
                ),
                "tr_active_leases_remaining": atr_s.get("active_leases_remaining"),
                "tr_trace_integrity": atr_i,
            },
        },
        "cpu_and_os": {
            "cpu_cores_equivalent": pair(bcpu.get("cpu_cores_equivalent"), acpu.get("cpu_cores_equivalent")),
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
            "p50_ms": pair(bmll.get("p50"), amll.get("p50")),
            "p95_ms": pair(bmll.get("p95"), amll.get("p95")),
            "p99_ms": pair(bmll.get("p99"), amll.get("p99")),
            "input_nan_or_inf": pair(bml.get("input_nan_or_inf_count"), aml.get("input_nan_or_inf_count")),
            "output_nan_or_inf": pair(bml.get("output_nan_or_inf_count"), aml.get("output_nan_or_inf_count")),
        },
        "components": components_cmp,
    }

    with open(OUT_PATH, "w", encoding="utf-8") as f:
        json.dump(comparison, f, indent=2, ensure_ascii=False)

    def fmt(lbl, p):
        return f"{lbl}: {p['before']} -> {p['after']} ({p['delta_pct']}%)"

    print("WAVE3_BENCH_COMPARE_OK")
    print(fmt("hz", comparison["separated_dimensions"]["ENGINE_OR_OS_JITTER"]["effective_tickrate_hz"]))
    print(fmt("tick_p50_ms", comparison["separated_dimensions"]["ENGINE_OR_OS_JITTER"]["tick_p50_ms"]))
    print(fmt("tick_p95_ms", comparison["separated_dimensions"]["ENGINE_OR_OS_JITTER"]["tick_p95_ms"]))
    print(fmt("tick_p99_ms", comparison["separated_dimensions"]["ENGINE_OR_OS_JITTER"]["tick_p99_ms"]))
    print(fmt("OnTick_mean", components_cmp["OnTick_Total"]["mean_ms"]))
    print(fmt("OnTick_p95", components_cmp["OnTick_Total"]["p95_ms"]))
    print(fmt("OnTick_p99", components_cmp["OnTick_Total"]["p99_ms"]))
    print(fmt("Arb_mean", components_cmp["MovementArbitrator_ResolveAndApply"]["mean_ms"]))
    print(fmt("Arb_p95", components_cmp["MovementArbitrator_ResolveAndApply"]["p95_ms"]))
    print(fmt("Arb_p99", components_cmp["MovementArbitrator_ResolveAndApply"]["p99_ms"]))
    print(fmt("Arb_max", components_cmp["MovementArbitrator_ResolveAndApply"]["max_ms"]))
    print(fmt("gc_gen0", comparison["separated_dimensions"]["GC_PRESSURE"]["gc_gen0_collections"]))
    print(fmt("gc_gen0_per_1k", comparison["separated_dimensions"]["GC_PRESSURE"]["gc_gen0_per_1000_ticks"]))
    print(fmt("tr_sup_writes", comparison["separated_dimensions"]["AUTHORITY_CONTENTION"]["tr_suppressed_weapon_writes"]))
    print("SPIKES_BEFORE:", comparison["separated_dimensions"]["ENGINE_OR_OS_JITTER"]["spike_breakdown_before"])
    print("SPIKES_AFTER :", comparison["separated_dimensions"]["ENGINE_OR_OS_JITTER"]["spike_breakdown_after"])
    print(f"TR_TRACE_AFTER: lines={atr_i.get('lines')} bad={atr_i.get('invalid_json_lines')} ovf={atr_s.get('trace_overflow_count')} err={atr_s.get('trace_write_errors')}")


if __name__ == "__main__":
    main()
