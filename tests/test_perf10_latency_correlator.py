import sys
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO_ROOT / "tools"))

import correlate_perf10_latency as p10


class TestPerf10LatencyCorrelator(unittest.TestCase):
    def _srv_ok(self, dt=15.6, ot=3.5):
        return [{"tk": 100, "dt": dt, "ot": ot, "arb": 1.0, "v4tr": 0.3, "v4ct": 0.4, "loc": 1.2, "ml": 0.8, "g2": 0}]

    def _cli_ok(self, utc=1_000_000_000, ft=12.0, ping=5.0, jitter=1.0, loss=0.0):
        return [{"utc_ticks": utc, "frame_time_ms": ft, "ping_ms": ping, "jitter_ms": jitter, "loss_pct": loss}]

    def test_client_frame_time_spike(self):
        r = p10.classify_correlated_window(self._srv_ok(), self._cli_ok(ft=45.0))
        self.assertEqual(r["classification"], "CLIENT_FRAME_TIME_SPIKE")

    def test_network_rtt_spike(self):
        r = p10.classify_correlated_window(self._srv_ok(), self._cli_ok(ping=95.0))
        self.assertEqual(r["classification"], "NETWORK_RTT_SPIKE")

    def test_network_jitter_or_loss(self):
        r = p10.classify_correlated_window(self._srv_ok(), self._cli_ok(jitter=18.0))
        self.assertEqual(r["classification"], "NETWORK_JITTER_OR_LOSS")
        r2 = p10.classify_correlated_window(self._srv_ok(), self._cli_ok(loss=2.5))
        self.assertEqual(r2["classification"], "NETWORK_JITTER_OR_LOSS")

    def test_server_tick_spike(self):
        r = p10.classify_correlated_window(self._srv_ok(dt=42.0, ot=4.0), self._cli_ok())
        self.assertEqual(r["classification"], "SERVER_TICK_SPIKE")

    def test_plugin_component_spike(self):
        r = p10.classify_correlated_window(self._srv_ok(dt=42.0, ot=19.5), self._cli_ok())
        self.assertEqual(r["classification"], "PLUGIN_COMPONENT_SPIKE")

    def test_multifactor(self):
        r = p10.classify_correlated_window(self._srv_ok(dt=42.0, ot=19.5), self._cli_ok(ping=85.0))
        self.assertEqual(r["classification"], "MULTIFACTOR")
        self.assertIn("PLUGIN_COMPONENT_SPIKE", r["factors"])
        self.assertIn("NETWORK_RTT_SPIKE", r["factors"])

    def test_insufficient_evidence(self):
        self.assertEqual(p10.classify_correlated_window([], [])["classification"], "INSUFFICIENT_EVIDENCE")
        self.assertEqual(p10.classify_correlated_window(self._srv_ok(), self._cli_ok())["classification"], "INSUFFICIENT_EVIDENCE")

    def test_window_filters_plus_minus_5_seconds(self):
        trig = 100_000_000_000
        win = {
            "match_id": "m1",
            "marker_id": "k1",
            "source": "MANUAL",
            "round_id": 1,
            "trigger_server_tick": 640,
            "trigger_utc_ticks": trig,
            "pre_samples": self._srv_ok(),
            "post_samples": [],
        }
        # -4s (inside), +4s (inside), +6s (outside)
        cli = [
            {"utc_ticks": trig - 4 * 10_000_000, "frame_time_ms": 12.0, "ping_ms": 5.0, "jitter_ms": 1.0, "loss_pct": 0.0},
            {"utc_ticks": trig + 4 * 10_000_000, "frame_time_ms": 50.0, "ping_ms": 5.0, "jitter_ms": 1.0, "loss_pct": 0.0},
            {"utc_ticks": trig + 6 * 10_000_000, "frame_time_ms": 99.0, "ping_ms": 200.0, "jitter_ms": 50.0, "loss_pct": 10.0},
        ]
        res = p10.correlate_windows([win], cli)
        self.assertEqual(len(res), 1)
        self.assertEqual(res[0]["classification"], "CLIENT_FRAME_TIME_SPIKE")
        self.assertEqual(res[0]["metrics"]["client_sample_count"], 2)
        self.assertFalse(res[0]["detects_client_hud_color"])


if __name__ == "__main__":
    unittest.main()
