import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import run_consolidated_regression as rcr


class ConsolidatedRegressionRunnerTests(unittest.TestCase):
    def test_classify_pass_on_first_attempt(self):
        attempts = [{"passed": 5, "total": 5, "timeout": False, "scenarios": []}]
        cls = rcr.classify_suite_attempts(attempts)
        self.assertEqual(cls["status"], "PASS")
        self.assertFalse(cls["flaky"])
        self.assertEqual(cls["attempts"], 1)

    def test_classify_flaky_pass_on_retry_is_not_hidden(self):
        attempts = [
            {
                "passed": 23,
                "total": 24,
                "timeout": False,
                "scenarios": [{"ScenarioId": "X7", "Passed": False}, {"ScenarioId": "D1", "Passed": True}],
            },
            {"passed": 24, "total": 24, "timeout": False, "scenarios": []},
        ]
        cls = rcr.classify_suite_attempts(attempts)
        self.assertEqual(cls["status"], "FLAKY_PASS_ON_RETRY")
        self.assertTrue(cls["flaky"])
        self.assertEqual(cls["failed_scenarios_on_attempt_1"], ["X7"])

    def test_classify_functional_defect_when_retry_also_fails(self):
        attempts = [
            {"passed": 7, "total": 8, "timeout": False, "scenarios": [{"ScenarioId": "B4_01", "Passed": False}]},
            {"passed": 7, "total": 8, "timeout": False, "scenarios": [{"ScenarioId": "B4_01", "Passed": False}]},
        ]
        cls = rcr.classify_suite_attempts(attempts)
        self.assertEqual(cls["status"], "FUNCTIONAL_DEFECT")
        self.assertFalse(cls["flaky"])
        self.assertEqual(cls["failed_scenarios"], ["B4_01"])

    def test_behavior_class_matrix_has_24_classes_without_missing_suite(self):
        self.assertEqual(len(rcr.BEHAVIOR_CLASS_MAP), 24)
        valid_suites = {m for m, _, _ in rcr.CS2_SUITES}
        for cid, (suite_mode, scenarios) in rcr.BEHAVIOR_CLASS_MAP.items():
            self.assertIn(suite_mode, valid_suites, msg=cid)
            self.assertTrue(len(scenarios) >= 1, msg=cid)

    def test_validate_jsonl_detects_bom_and_bad_lines(self):
        with tempfile.TemporaryDirectory() as td:
            p_ok = Path(td) / "ok.jsonl"
            p_ok.write_text(json.dumps({"a": 1}) + "\n" + json.dumps({"b": 2}) + "\n", encoding="utf-8")
            v_ok = rcr.validate_jsonl_file(p_ok)
            self.assertTrue(v_ok["valid"])
            self.assertFalse(v_ok["has_bom"])
            self.assertEqual(v_ok["bad_lines"], 0)

            p_bom = Path(td) / "bom.jsonl"
            p_bom.write_bytes(b"\xef\xbb\xbf" + json.dumps({"a": 1}).encode("utf-8") + b"\n")
            v_bom = rcr.validate_jsonl_file(p_bom)
            self.assertFalse(v_bom["valid"])
            self.assertTrue(v_bom["has_bom"])

            p_bad = Path(td) / "bad.jsonl"
            p_bad.write_text('{"a": 1}\n{not json}\n', encoding="utf-8")
            v_bad = rcr.validate_jsonl_file(p_bad)
            self.assertFalse(v_bad["valid"])
            self.assertEqual(v_bad["bad_lines"], 1)


if __name__ == "__main__":
    unittest.main()
