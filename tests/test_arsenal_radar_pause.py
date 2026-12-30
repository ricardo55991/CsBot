import hashlib
import os
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

import httpx
from fastapi.testclient import TestClient

REPO_ROOT = Path(__file__).resolve().parent.parent
ARSENAL_SRC_DIR = REPO_ROOT / "src" / "arsenal_web"
ARSENAL_SERVER_DIR = Path(r"E:\CS2_AI_Server\arsenal_web")

if str(ARSENAL_SRC_DIR) not in sys.path:
    sys.path.insert(0, str(ARSENAL_SRC_DIR))

import app as arsenal_app  # noqa: E402


class _FakeHttpxResponse:
    def __init__(self, status_code: int, payload: dict):
        self.status_code = status_code
        self._payload = payload
        self.text = ""

    def json(self) -> dict:
        return self._payload


class _FakeAsyncClient:
    def __init__(self, handler, *args, **kwargs):
        self._handler = handler

    async def __aenter__(self):
        return self

    async def __aexit__(self, exc_type, exc, tb):
        return False

    async def get(self, url: str, **kwargs):
        return await self._handler("GET", url, kwargs)

    async def post(self, url: str, **kwargs):
        return await self._handler("POST", url, kwargs)


class TestArsenalRadarPause(unittest.TestCase):
    def setUp(self):
        self.client = TestClient(arsenal_app.app)

    def test_get_radar_page_returns_pause_button(self):
        resp = self.client.get("/radar")
        self.assertEqual(resp.status_code, 200)
        self.assertIn('id="btnPause"', resp.text)
        self.assertIn("Pausar", resp.text)

    def test_get_radar_state_forwards_is_paused_and_handles_offline(self):
        async def ok_handler(method, url, kwargs):
            self.assertEqual(method, "GET")
            self.assertTrue(url.endswith("/radar/state"))
            return _FakeHttpxResponse(
                200,
                {
                    "map": "de_mirage",
                    "phase": "Executing",
                    "is_paused": True,
                    "players": [],
                    "c4": {"is_planted": False},
                },
            )

        with patch.object(arsenal_app.httpx, "AsyncClient", side_effect=lambda *a, **kw: _FakeAsyncClient(ok_handler, *a, **kw)):
            resp = self.client.get("/api/radar/state")
            self.assertEqual(resp.status_code, 200)
            body = resp.json()
            self.assertTrue(body.get("is_paused"))

        async def offline_handler(method, url, kwargs):
            raise httpx.ConnectError("CS2 bridge offline")

        with patch.object(arsenal_app.httpx, "AsyncClient", side_effect=lambda *a, **kw: _FakeAsyncClient(offline_handler, *a, **kw)):
            resp = self.client.get("/api/radar/state")
            self.assertEqual(resp.status_code, 200)
            self.assertEqual(resp.json().get("status"), "server_offline")

    def test_post_radar_command_pause_and_continue_forwarded(self):
        recorded_calls = []

        async def cmd_handler(method, url, kwargs):
            recorded_calls.append((method, url, kwargs.get("json")))
            cmd = (kwargs.get("json") or {}).get("command")
            return _FakeHttpxResponse(
                200,
                {"status": "ok", "command": cmd, "is_paused": cmd == "!pause"},
            )

        with patch.object(arsenal_app.httpx, "AsyncClient", side_effect=lambda *a, **kw: _FakeAsyncClient(cmd_handler, *a, **kw)):
            r_pause = self.client.post("/api/radar/command", json={"command": "!pause"})
            self.assertEqual(r_pause.status_code, 200)
            self.assertEqual(r_pause.json().get("status"), "ok")
            self.assertTrue(r_pause.json().get("is_paused"))

            r_cont = self.client.post("/api/radar/command", json={"command": "!continue"})
            self.assertEqual(r_cont.status_code, 200)
            self.assertEqual(r_cont.json().get("status"), "ok")
            self.assertFalse(r_cont.json().get("is_paused"))

        self.assertEqual(len(recorded_calls), 2)
        self.assertEqual(recorded_calls[0][0], "POST")
        self.assertTrue(recorded_calls[0][1].endswith("/radar/command"))
        self.assertEqual(recorded_calls[0][2], {"command": "!pause"})
        self.assertEqual(recorded_calls[1][2], {"command": "!continue"})

    def test_post_radar_command_offline_or_non200_never_returns_silent_ok(self):
        async def connect_err_handler(method, url, kwargs):
            raise httpx.ConnectError("bridge down")

        with patch.object(arsenal_app.httpx, "AsyncClient", side_effect=lambda *a, **kw: _FakeAsyncClient(connect_err_handler, *a, **kw)):
            resp = self.client.post("/api/radar/command", json={"command": "!pause"})
            is_http_err = resp.status_code >= 400
            is_json_err = False
            try:
                is_json_err = resp.json().get("status") != "ok"
            except Exception:
                pass
            self.assertTrue(is_http_err or is_json_err, f"Unexpected silent ok on ConnectError: {resp.status_code} {resp.text}")

        async def bad_status_handler(method, url, kwargs):
            return _FakeHttpxResponse(503, {"status": "error", "detail": "unavailable"})

        with patch.object(arsenal_app.httpx, "AsyncClient", side_effect=lambda *a, **kw: _FakeAsyncClient(bad_status_handler, *a, **kw)):
            resp = self.client.post("/api/radar/command", json={"command": "!pause"})
            is_http_err = resp.status_code >= 400
            is_json_err = False
            try:
                is_json_err = resp.json().get("status") != "ok"
            except Exception:
                pass
            self.assertTrue(is_http_err or is_json_err, f"Unexpected silent ok on HTTP 503: {resp.status_code} {resp.text}")

    def test_radar_html_and_js_pause_button_contract(self):
        radar_html = (ARSENAL_SRC_DIR / "static" / "radar.html").read_text(encoding="utf-8")
        radar_js = (ARSENAL_SRC_DIR / "static" / "radar.js").read_text(encoding="utf-8")
        central_html = (ARSENAL_SRC_DIR / "static" / "central.html").read_text(encoding="utf-8")

        # Apenas Pausar/Retomar e Debug na barra de ações
        self.assertIn('id="btnPause"', radar_html)
        self.assertIn('id="btnDebug"', radar_html)
        self.assertIn('id="debugDot"', radar_html)
        self.assertNotIn('id="btnExecute"', radar_html)
        self.assertNotIn('id="btnRotate"', radar_html)
        self.assertNotIn('id="btnFlash"', radar_html)
        self.assertIn('id="phaseBadge"', radar_html)
        self.assertIn("Pausar", radar_html)

        # Switch CT específico + Modal de posição
        self.assertIn('id="ctPosSwitch"', radar_html)
        self.assertIn('data-pos="auto"', radar_html)
        self.assertIn('data-pos="mid_window"', radar_html)
        self.assertIn('id="myPosModal"', radar_html)

        # JS contratos: Pause/Retomar, Debug 10s, posição CT, cache offscreen e keyed diff
        self.assertIn("Retomar", radar_js)
        self.assertIn("Pausar", radar_js)
        self.assertIn("is_paused", radar_js)
        self.assertIn("!pause", radar_js)
        self.assertIn("!continue", radar_js)
        self.assertIn("!debug on", radar_js)
        self.assertIn("!debug stop", radar_js)
        self.assertIn("DEBUG_CLOSING_MS = 10000", radar_js)
        self.assertIn("!pos ", radar_js)
        self.assertIn("ensureBackgroundCache", radar_js)
        self.assertIn("rosterNodes", radar_js)
        self.assertIn("/api/radar/command", radar_js)

        # Central em abas (Radar padrão + Skins segunda aba)
        self.assertIn('src="/radar"', central_html)
        self.assertIn('data-src="/"', central_html)
        self.assertIn("tabRadar", central_html)
        self.assertIn("tabSkins", central_html)

    def test_get_central_page_returns_tabs(self):
        resp = self.client.get("/central")
        self.assertEqual(resp.status_code, 200)
        self.assertIn('id="tabRadar"', resp.text)
        self.assertIn('id="tabSkins"', resp.text)

    def test_arsenal_web_mirrored_to_server_with_matching_sha256(self):
        rel_files = [
            Path("app.py"),
            Path("static") / "central.html",
            Path("static") / "radar.html",
            Path("static") / "radar.css",
            Path("static") / "radar.js",
        ]
        for rel in rel_files:
            src_file = ARSENAL_SRC_DIR / rel
            dst_file = ARSENAL_SERVER_DIR / rel
            self.assertTrue(src_file.exists(), f"Missing repo file: {src_file}")
            self.assertTrue(dst_file.exists(), f"Missing server mirror file: {dst_file}")
            src_sha = hashlib.sha256(src_file.read_bytes()).hexdigest()
            dst_sha = hashlib.sha256(dst_file.read_bytes()).hexdigest()
            self.assertEqual(src_sha, dst_sha, f"SHA-256 mismatch for {rel}: repo={src_sha} server={dst_sha}")


if __name__ == "__main__":
    unittest.main()
