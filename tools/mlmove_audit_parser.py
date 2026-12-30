"""Parser estrito do schema real de telemetria MLMOVE (csbot.mlmove_audit.v2 / v1 legado)."""

from __future__ import annotations

import json
import math
from pathlib import Path
from typing import Any


def _is_valid_non_negative_int(value: Any) -> bool:
    return isinstance(value, int) and not isinstance(value, bool) and value >= 0


def _extract_non_negative_int(mapping: dict[str, Any], key: str) -> tuple[int | None, str]:
    if key not in mapping:
        return None, "MISSING"
    value = mapping[key]
    if value is None:
        return None, "MISSING"
    if _is_valid_non_negative_int(value):
        return value, "OK"
    return None, "INVALID_TYPE"


def parse_mlmove_audit(payload: object) -> dict[str, Any]:
    """Extrai contagens exatas de inferência e NaN/Inf sem inventar zeros.

    Regras:
    - Prioriza `total_onnx_inferences` (schema `csbot.mlmove_audit.v2` e `csbot.mlmove_latency_audit.v1`).
    - Fallback explícito para chaves legadas (`counters.inferences_total`, `inferences_total`, `total_inferences`).
    - Prioriza `input_nan_or_inf_count + output_nan_or_inf_count`; fallback para `nan_or_inf_count`.
    - Se ausente ou com tipo inválido (`bool`, `str`, `float`, negativo), retorna `None` e status explícito.
    """
    if not isinstance(payload, dict):
        return {
            "parse_ok": False,
            "schema": None,
            "source_key_used": None,
            "total_inferences": None,
            "inferences_status": "INVALID_PAYLOAD",
            "valid_outputs_count": None,
            "nan_or_inf_count": None,
            "nan_status": "INVALID_PAYLOAD",
            "nan_source_key_used": None,
            "observed_inference_hz": None,
            "latency_ms": None,
            "spikes_over_10ms_total": None,
        }

    schema = payload.get("schema") if isinstance(payload.get("schema"), str) else None

    total_inferences: int | None = None
    inferences_status = "MISSING"
    source_key_used: str | None = None

    counters = payload.get("counters")
    candidates: list[tuple[str, dict[str, Any], str]] = [
        ("total_onnx_inferences", payload, "total_onnx_inferences"),
    ]
    if isinstance(counters, dict):
        candidates.append(("counters.inferences_total", counters, "inferences_total"))
    candidates.extend([
        ("inferences_total", payload, "inferences_total"),
        ("total_inferences", payload, "total_inferences"),
    ])

    saw_invalid_inf = False
    for label, mapping, key in candidates:
        val, status = _extract_non_negative_int(mapping, key)
        if status == "OK":
            total_inferences = val
            inferences_status = "OK"
            source_key_used = label
            break
        if status == "INVALID_TYPE":
            saw_invalid_inf = True
            source_key_used = label
            # Se a chave primária (ou a primeira chave encontrada) estiver corrompida,
            # NUNCA fazer fallback silencioso para uma chave legada!
            break

    if total_inferences is None and saw_invalid_inf:
        inferences_status = "INVALID_TYPE"

    # NaN / Inf count (jamais fabricar 0 quando ausente/inválido)
    nan_count: int | None = None
    nan_status = "MISSING"
    nan_source_key: str | None = None

    has_in = "input_nan_or_inf_count" in payload
    has_out = "output_nan_or_inf_count" in payload
    if has_in or has_out:
        in_val, in_st = _extract_non_negative_int(payload, "input_nan_or_inf_count")
        out_val, out_st = _extract_non_negative_int(payload, "output_nan_or_inf_count")
        if in_st == "OK" and out_st == "OK":
            assert in_val is not None and out_val is not None
            nan_count = in_val + out_val
            nan_status = "OK"
            nan_source_key = "input_nan_or_inf_count+output_nan_or_inf_count"
        elif in_st == "INVALID_TYPE" or out_st == "INVALID_TYPE":
            nan_status = "INVALID_TYPE"
            nan_source_key = "input_nan_or_inf_count+output_nan_or_inf_count"
        else:
            nan_status = "MISSING"
            nan_source_key = "input_nan_or_inf_count+output_nan_or_inf_count"
    elif "nan_or_inf_count" in payload:
        leg_val, leg_st = _extract_non_negative_int(payload, "nan_or_inf_count")
        nan_count = leg_val
        nan_status = leg_st
        nan_source_key = "nan_or_inf_count"

    valid_outputs_val, _ = _extract_non_negative_int(payload, "valid_outputs_count")
    spikes_val, _ = _extract_non_negative_int(payload, "spikes_over_10ms_total")

    hz_raw = payload.get("observed_inference_hz")
    hz_val: int | float | None = (
        hz_raw
        if isinstance(hz_raw, (int, float))
        and not isinstance(hz_raw, bool)
        and math.isfinite(hz_raw)
        and hz_raw >= 0
        else None
    )
    latency_ms = payload.get("latency_ms") if isinstance(payload.get("latency_ms"), dict) else None

    return {
        "parse_ok": inferences_status == "OK" and nan_status == "OK",
        "schema": schema,
        "source_key_used": source_key_used,
        "total_inferences": total_inferences,
        "inferences_status": inferences_status,
        "valid_outputs_count": valid_outputs_val,
        "nan_or_inf_count": nan_count,
        "nan_status": nan_status,
        "nan_source_key_used": nan_source_key,
        "observed_inference_hz": hz_val,
        "latency_ms": latency_ms,
        "spikes_over_10ms_total": spikes_val,
    }


def parse_mlmove_audit_file(path: str | Path) -> dict[str, Any]:
    p = Path(path)
    if not p.is_file():
        res = parse_mlmove_audit(None)
        res["inferences_status"] = "FILE_MISSING"
        res["nan_status"] = "FILE_MISSING"
        return res
    try:
        data = json.loads(p.read_text(encoding="utf-8-sig"))
    except Exception:
        res = parse_mlmove_audit(None)
        res["inferences_status"] = "INVALID_JSON"
        res["nan_status"] = "INVALID_JSON"
        return res
    res = parse_mlmove_audit(data)
    res["file"] = p.name
    return res
