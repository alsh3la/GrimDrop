"""Control panel for the PS Music Bot: a small web page for the iPhone (Safari or Grim's browser).

http://<PC>:8787/?t=<token>   — the token is in config.json › panel.token (printed at start-up).
API (token in ?t= or the X-Token header):
    GET  /api/state
    POST /api/command   {"text": "play never gonna give you up"}   (same commands as the chat, prefix optional)
    POST /api/seek      {"seconds": 42}
"""
from __future__ import annotations

import hmac
import json
import os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Callable
from urllib.parse import parse_qs, urlparse

PANEL = os.path.join(os.path.dirname(os.path.abspath(__file__)), "panel.html")


def serve(bot, port: int, token: str, log: Callable[[str], None]) -> None:
    class Handler(BaseHTTPRequestHandler):
        server_version = "PSMusicBot"

        def log_message(self, *_):  # quiet
            pass

        def _authorized(self) -> bool:
            q = parse_qs(urlparse(self.path).query)
            given = self.headers.get("X-Token") or (q.get("t") or [""])[0]
            return hmac.compare_digest(given.encode(), token.encode())

        def _send(self, code: int, body: bytes, kind: str = "application/json") -> None:
            self.send_response(code)
            self.send_header("Content-Type", kind)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)

        def _json(self, code: int, data) -> None:
            self._send(code, json.dumps(data, ensure_ascii=False).encode("utf-8"))

        def do_GET(self):
            path = urlparse(self.path).path
            if not self._authorized():
                return self._send(401, b"Missing or wrong token (?t=...)", "text/plain")
            if path in ("/", "/index.html"):
                with open(PANEL, "rb") as f:
                    return self._send(200, f.read(), "text/html; charset=utf-8")
            if path == "/api/state":
                state = bot.player.state()
                chat = bot.chat
                state["chat"] = {"enabled": chat is not None,
                                 "connected": bool(chat and chat.connected),
                                 "error": chat.last_error if chat else ""}
                tg = getattr(bot, "telegram", None)
                state["telegram"] = {"enabled": tg is not None, "connected": bool(tg and tg.connected),
                                     "username": tg.username if tg else "", "error": tg.last_error if tg else ""}
                state["history"] = bot.history[-15:]
                return self._json(200, state)
            self._send(404, b"Not found", "text/plain")

        def do_POST(self):
            if not self._authorized():
                return self._send(401, b"Missing or wrong token", "text/plain")
            length = min(int(self.headers.get("Content-Length") or 0), 8192)
            try:
                data = json.loads(self.rfile.read(length) or b"{}")
            except ValueError:
                return self._json(400, {"error": "Bad JSON"})
            path = urlparse(self.path).path
            if path == "/api/command":
                text = str(data.get("text", "")).strip()
                if not text:
                    return self._json(400, {"error": "Empty command"})
                return self._json(200, {"reply": bot.command(text, source="panel")})
            if path == "/api/seek":
                bot.player.seek(float(data.get("seconds", 0)))
                return self._json(200, {"ok": True})
            self._send(404, b"Not found", "text/plain")

    try:
        server = ThreadingHTTPServer(("0.0.0.0", port), Handler)
    except OSError as e:
        log(f"Panel: couldn't open port {port}: {e}")
        return
    server.daemon_threads = True
    server.serve_forever()
