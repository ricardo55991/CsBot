"""
MARCO 2B.10.15 (Fase 3) - Paridade de forward e gradientes LayerNorm / RMSNorm em GPU ROCm vs CPU float64.

Pula automaticamente quando torch.cuda.is_available() == False.
Nao modifica D:\\Flux - ROCm nem contorna falhas.
"""

from __future__ import annotations

import json
import os
import sys
import unittest
from pathlib import Path
from typing import Any, Dict, List, Tuple

import torch
import torch.nn as nn
import torch.nn.functional as F

REPO = Path(__file__).resolve().parents[1]
OUT_DIR = (
    REPO
    / "training_runs"
    / "positioning_v2_real_temporal"
    / "positioning_v3_candidate"
    / "cs2_shadow_validation_v1"
)

SHAPES = (64, 112, 128, 2048, 8192)
HIDDEN_SIZE = 192
MAX_REL_DIFF = 1e-5


def _diff_stats(ref: torch.Tensor, got: torch.Tensor) -> Dict[str, Any]:
    ref_f = ref.detach().cpu().to(torch.float64)
    got_f = got.detach().cpu().to(torch.float64)
    abs_diff = (ref_f - got_f).abs()
    max_abs = float(abs_diff.max().item())
    denom = max(float(ref_f.abs().max().item()), 1e-8)
    max_rel = float(max_abs / denom)
    finite_frac = float(torch.isfinite(got_f).to(torch.float64).mean().item())
    zero_frac = float((got_f == 0.0).to(torch.float64).mean().item())
    return {
        "max_abs_diff": max_abs,
        "max_relative_diff": max_rel,
        "finite_fraction": finite_frac,
        "zero_gradient_fraction": zero_frac,
        "shape": list(got.shape),
    }


def _eval_single(op_name: str, rows: int) -> Dict[str, Any]:
    has_bias = op_name not in ("torch.nn.functional.rms_norm", "torch.rms_norm")
    torch.manual_seed(42028 + rows)
    x64 = torch.randn(rows, HIDDEN_SIZE, dtype=torch.float64, requires_grad=True)
    w64 = torch.randn(HIDDEN_SIZE, dtype=torch.float64, requires_grad=True)
    b64 = torch.randn(HIDDEN_SIZE, dtype=torch.float64, requires_grad=True) if has_bias else None
    go64 = torch.randn(rows, HIDDEN_SIZE, dtype=torch.float64)

    xg = x64.detach().to(torch.float32).cuda().requires_grad_(True)
    wg = w64.detach().to(torch.float32).cuda().requires_grad_(True)
    bg = b64.detach().to(torch.float32).cuda().requires_grad_(True) if has_bias else None
    gog = go64.detach().to(torch.float32).cuda()

    if op_name == "torch.nn.LayerNorm":
        m64 = nn.LayerNorm(HIDDEN_SIZE, eps=1e-5, dtype=torch.float64)
        mg = nn.LayerNorm(HIDDEN_SIZE, eps=1e-5, dtype=torch.float32).cuda()
        with torch.no_grad():
            m64.weight.copy_(w64)
            m64.bias.copy_(b64)
            mg.weight.copy_(wg)
            mg.bias.copy_(bg)
        y64 = m64(x64)
        y64.backward(go64)
        yg = mg(xg)
        yg.backward(gog)
        w64_grad, b64_grad = m64.weight.grad, m64.bias.grad
        wg_grad, bg_grad = mg.weight.grad, mg.bias.grad
    else:
        if op_name == "torch.nn.functional.layer_norm":
            y64 = F.layer_norm(x64, (HIDDEN_SIZE,), w64, b64, 1e-5)
            yg = F.layer_norm(xg, (HIDDEN_SIZE,), wg, bg, 1e-5)
        elif op_name == "torch.layer_norm":
            y64 = torch.layer_norm(x64, (HIDDEN_SIZE,), w64, b64, 1e-5)
            yg = torch.layer_norm(xg, (HIDDEN_SIZE,), wg, bg, 1e-5)
        elif op_name == "torch.native_layer_norm":
            y64 = torch.native_layer_norm(x64, (HIDDEN_SIZE,), w64, b64, 1e-5)[0]
            yg = torch.native_layer_norm(xg, (HIDDEN_SIZE,), wg, bg, 1e-5)[0]
        elif op_name == "torch.nn.functional.rms_norm":
            y64 = F.rms_norm(x64, (HIDDEN_SIZE,), w64, 1e-5)
            yg = F.rms_norm(xg, (HIDDEN_SIZE,), wg, 1e-5)
        elif op_name == "torch.rms_norm":
            y64 = torch.rms_norm(x64, (HIDDEN_SIZE,), w64, 1e-5)
            yg = torch.rms_norm(xg, (HIDDEN_SIZE,), wg, 1e-5)
        else:
            raise ValueError(op_name)
        y64.backward(go64)
        yg.backward(gog)
        w64_grad, b64_grad = w64.grad, (b64.grad if has_bias else None)
        wg_grad, bg_grad = wg.grad, (bg.grad if has_bias else None)

    fwd = _diff_stats(y64, yg)
    xgs = _diff_stats(x64.grad, xg.grad)
    wgs = _diff_stats(w64_grad, wg_grad)
    bgs = _diff_stats(b64_grad, bg_grad) if has_bias else None

    tensors = [fwd, xgs, wgs] + ([bgs] if bgs is not None else [])
    passed = (
        all(t["max_relative_diff"] <= MAX_REL_DIFF for t in tensors)
        and all(t["finite_fraction"] == 1.0 for t in tensors)
        and wgs["zero_gradient_fraction"] == 0.0
        and (bgs is None or bgs["zero_gradient_fraction"] == 0.0)
    )
    return {
        "operator": op_name,
        "rows": rows,
        "hidden_size": HIDDEN_SIZE,
        "dtype": "float32",
        "device": str(xg.device),
        "gpu": torch.cuda.get_device_name(0),
        "torch_version": torch.__version__,
        "rocm_version": getattr(torch.version, "hip", None),
        "forward": fwd,
        "input_grad": xgs,
        "weight_grad": wgs,
        "bias_grad": bgs,
        "passed": passed,
    }


def run_parity_suite() -> Tuple[Dict[str, Any], Dict[str, Any]]:
    env_doc = {
        "cuda_available": bool(torch.cuda.is_available()),
        "device_name": torch.cuda.get_device_name(0) if torch.cuda.is_available() else None,
        "torch_version": torch.__version__,
        "rocm_version": getattr(torch.version, "hip", None),
        "python_executable": sys.executable,
        "flash_sdp_enabled": bool(torch.backends.cuda.flash_sdp_enabled()) if torch.cuda.is_available() else None,
        "mem_efficient_sdp_enabled": bool(torch.backends.cuda.mem_efficient_sdp_enabled()) if torch.cuda.is_available() else None,
        "math_sdp_enabled": bool(torch.backends.cuda.math_sdp_enabled()) if torch.cuda.is_available() else None,
        "rocm_safe_ln_patched": bool(getattr(F, "_rocm_safe_ln_patched", False)),
    }
    ops = [
        "torch.nn.functional.layer_norm",
        "torch.nn.LayerNorm",
        "torch.layer_norm",
        "torch.native_layer_norm",
        "torch.nn.functional.rms_norm",
        "torch.rms_norm",
    ]
    rows_out: List[Dict[str, Any]] = []
    if torch.cuda.is_available():
        for op in ops:
            for r in SHAPES:
                rows_out.append(_eval_single(op, r))
    report = {
        "marco": "2B.10.15",
        "skipped": not torch.cuda.is_available(),
        "max_relative_diff_threshold": MAX_REL_DIFF,
        "operators_tested": len(ops) if rows_out else 0,
        "cases_total": len(rows_out),
        "cases_passed": sum(1 for c in rows_out if c["passed"]),
        "max_observed_relative_diff": max(
            (
                max(
                    c["forward"]["max_relative_diff"],
                    c["input_grad"]["max_relative_diff"],
                    c["weight_grad"]["max_relative_diff"],
                    c["bias_grad"]["max_relative_diff"] if c["bias_grad"] else 0.0,
                )
                for c in rows_out
            ),
            default=0.0,
        ),
        "all_passed": bool(rows_out) and all(c["passed"] for c in rows_out),
        "cases": rows_out,
    }
    return env_doc, report


@unittest.skipUnless(torch.cuda.is_available(), "ROCm GPU unavailable in this interpreter")
class TestRocmNormParity(unittest.TestCase):
    def test_rocm_all_norm_ops_forward_and_backward_parity(self):
        env_doc, report = run_parity_suite()
        OUT_DIR.mkdir(parents=True, exist_ok=True)
        (OUT_DIR / "rocm_norm_parity_environment.json").write_text(json.dumps(env_doc, indent=2) + "\n", encoding="utf-8")
        (OUT_DIR / "rocm_norm_parity_report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        self.assertEqual(report["cases_total"], 30)
        for c in report["cases"]:
            with self.subTest(op=c["operator"], rows=c["rows"]):
                self.assertTrue(c["passed"], f"ROCm parity failed for {c['operator']} rows={c['rows']}: {c}")


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1] == "--emit-json":
        env_d, rep_d = run_parity_suite()
        OUT_DIR.mkdir(parents=True, exist_ok=True)
        (OUT_DIR / "rocm_norm_parity_environment.json").write_text(json.dumps(env_d, indent=2) + "\n", encoding="utf-8")
        (OUT_DIR / "rocm_norm_parity_report.json").write_text(json.dumps(rep_d, indent=2) + "\n", encoding="utf-8")
        print(f"[rocm_norm] cases={rep_d['cases_passed']}/{rep_d['cases_total']} max_rel={rep_d['max_observed_relative_diff']:.2e} passed={rep_d['all_passed']}")
        raise SystemExit(0 if rep_d["all_passed"] else 1)
    unittest.main()
