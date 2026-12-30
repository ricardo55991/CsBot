"""Testes unitários do parser MLMOVE (schema v2, legado, ausente, inválido e arquivo real Onda 4.1)."""

from __future__ import annotations

import json
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

from mlmove_audit_parser import parse_mlmove_audit, parse_mlmove_audit_file


class MlMoveAuditParserTests(unittest.TestCase):
    def test_valid_v2_schema(self) -> None:
        payload = {
            "schema": "csbot.mlmove_audit.v2",
            "total_onnx_inferences": 12345,
            "valid_outputs_count": 12345,
            "input_nan_or_inf_count": 1,
            "output_nan_or_inf_count": 2,
            "observed_inference_hz": 16,
        }
        res = parse_mlmove_audit(payload)
        self.assertTrue(res["parse_ok"])
        self.assertEqual(res["total_inferences"], 12345)
        self.assertEqual(res["source_key_used"], "total_onnx_inferences")
        self.assertEqual(res["valid_outputs_count"], 12345)
        self.assertEqual(res["nan_or_inf_count"], 3)
        self.assertEqual(res["observed_inference_hz"], 16)

    def test_legacy_schema_fallback(self) -> None:
        payload = {
            "schema": "csbot.mlmove_audit.v1",
            "counters": {"inferences_total": 4567},
            "nan_or_inf_count": 0,
        }
        res = parse_mlmove_audit(payload)
        self.assertTrue(res["parse_ok"])
        self.assertEqual(res["total_inferences"], 4567)
        self.assertEqual(res["source_key_used"], "counters.inferences_total")
        self.assertEqual(res["nan_or_inf_count"], 0)
        self.assertEqual(res["nan_source_key_used"], "nan_or_inf_count")

    def test_missing_fields_return_none_never_zero(self) -> None:
        res = parse_mlmove_audit({"schema": "csbot.mlmove_audit.v2"})
        self.assertFalse(res["parse_ok"])
        self.assertIsNone(res["total_inferences"])
        self.assertEqual(res["inferences_status"], "MISSING")
        self.assertIsNone(res["nan_or_inf_count"])
        self.assertEqual(res["nan_status"], "MISSING")

        # Apenas input_nan_or_inf_count sem output não deve fabricar zero para a soma
        res_partial = parse_mlmove_audit({"total_onnx_inferences": 100, "input_nan_or_inf_count": 0})
        self.assertFalse(res_partial["parse_ok"])
        self.assertEqual(res_partial["total_inferences"], 100)
        self.assertIsNone(res_partial["nan_or_inf_count"])
        self.assertEqual(res_partial["nan_status"], "MISSING")

    def test_invalid_types_rejected_strictly(self) -> None:
        for bad_val in ("27829", True, False, -1, 12.5, [], {}):
            res = parse_mlmove_audit({
                "total_onnx_inferences": bad_val,
                "input_nan_or_inf_count": bad_val,
                "output_nan_or_inf_count": 0,
            })
            self.assertFalse(res["parse_ok"], f"Expected failure for {bad_val!r}")
            self.assertIsNone(res["total_inferences"])
            self.assertEqual(res["inferences_status"], "INVALID_TYPE")
            self.assertIsNone(res["nan_or_inf_count"])
            self.assertEqual(res["nan_status"], "INVALID_TYPE")

        # Chave primária corrompida NUNCA deve cair silenciosamente para chave legada válida
        res_corrupt_primary = parse_mlmove_audit({
            "total_onnx_inferences": "27829",
            "counters": {"inferences_total": 999},
            "input_nan_or_inf_count": 0,
            "output_nan_or_inf_count": 0,
            "observed_inference_hz": float("inf"),
        })
        self.assertFalse(res_corrupt_primary["parse_ok"])
        self.assertIsNone(res_corrupt_primary["total_inferences"])
        self.assertEqual(res_corrupt_primary["inferences_status"], "INVALID_TYPE")
        self.assertIsNone(res_corrupt_primary["observed_inference_hz"])

    def test_real_wave4_1_mlmove_audit_file(self) -> None:
        real_path = (
            ROOT
            / "reports"
            / "melhorias_pro"
            / "melhoria_pro_v3"
            / "wave4_1_residual_closure"
            / "match_mr12"
            / "mlmove_audit_on_20261227_114759.json"
        )
        res = parse_mlmove_audit_file(real_path)
        self.assertTrue(res["parse_ok"])
        self.assertEqual(res["schema"], "csbot.mlmove_audit.v2")
        self.assertEqual(res["total_inferences"], 27829)
        self.assertEqual(res["valid_outputs_count"], 27829)
        self.assertEqual(res["nan_or_inf_count"], 0)
        self.assertEqual(res["observed_inference_hz"], 16)

    def test_invalid_json_and_missing_file(self) -> None:
        res_missing = parse_mlmove_audit_file(ROOT / "nonexistent_mlmove_audit.json")
        self.assertFalse(res_missing["parse_ok"])
        self.assertEqual(res_missing["inferences_status"], "FILE_MISSING")
        with tempfile.TemporaryDirectory() as td:
            bad = Path(td) / "bad.json"
            bad.write_text("{broken", encoding="utf-8")
            res_bad = parse_mlmove_audit_file(bad)
            self.assertFalse(res_bad["parse_ok"])
            self.assertEqual(res_bad["inferences_status"], "INVALID_JSON")


if __name__ == "__main__":
    unittest.main()
