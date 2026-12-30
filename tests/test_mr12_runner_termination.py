"""Testes unitários da detecção multi-sinal de término natural no runner MR12."""

from __future__ import annotations

import json
import sys
import tempfile
import time
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

from run_mr12_match import detect_natural_match_termination


class Mr12RunnerTerminationTests(unittest.TestCase):
    def test_detects_valid_match_completed_flag(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            fp = Path(td) / "match_completed.flag"
            t0 = time.time() - 5.0
            fp.write_text(
                json.dumps({
                    "completed_at_utc": "2026-12-27T12:00:00Z",
                    "reason": "WIN_PANEL_MATCH",
                    "match_id": "match_20261227_120000",
                    "ct_score": 13,
                    "tr_score": 7,
                    "official_rounds": 20,
                }),
                encoding="utf-8",
            )
            res = detect_natural_match_termination(fp, t0, "", "")
            self.assertTrue(res["terminated"])
            self.assertEqual(res["signal"], "MATCH_COMPLETED_FLAG")
            self.assertTrue(res["flag_valid"])
            self.assertEqual(res["official_rounds"], 20)
            self.assertEqual(res["match_id"], "match_20261227_120000")
            self.assertFalse(res["second_match_started"])

    def test_ignores_stale_flag_and_falls_back_to_debug_md(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            fp = Path(td) / "match_completed.flag"
            fp.write_text("old", encoding="utf-8")
            t0 = time.time() + 10.0  # flag anterior ao início
            md = "[FIM_PARTIDA] Placar Final: CT 0 x 13 TR | rounds_oficiais=13\n"
            res = detect_natural_match_termination(fp, t0, md, "")
            self.assertTrue(res["terminated"])
            self.assertEqual(res["signal"], "DEBUG_MD_FIM_PARTIDA")
            self.assertFalse(res["flag_valid"])
            self.assertEqual(res["official_rounds"], 13)
            self.assertFalse(res["second_match_started"])

    def test_falls_back_to_stdout_fim_partida_and_flags_second_match(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            fp = Path(td) / "match_completed.flag"
            md = (
                "[FIM_PARTIDA] Placar Final: CT 0 x 13 TR | rounds_oficiais=13\n"
                "## 🎮 Round 14 [Placar: CT 0 x 0 TR]\n"
            )
            res_md = detect_natural_match_termination(fp, time.time(), md, "")
            self.assertTrue(res_md["terminated"])
            self.assertTrue(res_md["second_match_started"])

            so = "[FIM_PARTIDA] Placar Final: CT 13 x 9 TR | rounds_oficiais=22\n"
            res_so = detect_natural_match_termination(fp, time.time(), "", so)
            self.assertTrue(res_so["terminated"])
            self.assertEqual(res_so["signal"], "STDOUT_FIM_PARTIDA")
            self.assertEqual(res_so["official_rounds"], 22)

    def test_does_not_terminate_mid_match(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            fp = Path(td) / "match_completed.flag"
            md = "- **`[00:44]`** `[FIM_ROUND]` internal_round_id=5 | round_oficial=5 | Placar: CT 3 x 2 TR | tick=12345\n"
            res = detect_natural_match_termination(fp, time.time(), md, "Long frame (MatchEnded) ignored?")
            # Long frame só encerra se official_rounds >= 13
            self.assertFalse(res["terminated"])
            self.assertEqual(res["official_rounds"], 1)


if __name__ == "__main__":
    unittest.main()
