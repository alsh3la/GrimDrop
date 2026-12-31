"""A small web panel for the bot when Grim isn't there to show it (Linux): http://<this computer>:8790/?k=<PANEL_KEY>.
The same presses as Grim's page (MusicBot._do). Every request needs the key, so others on the network can't use it."""
from __future__ import annotations

import hmac
import logging
import os
import time

from aiohttp import web

from store import UserError

log = logging.getLogger("panel")
HERE = os.path.dirname(os.path.abspath(__file__))


async def start(bot, port: int, key: str) -> None:
    def allowed(request: web.Request) -> bool:
        return hmac.compare_digest(request.query.get("k", ""), key)

    async def page(request: web.Request) -> web.StreamResponse:
        if not allowed(request):
            return web.Response(status=403, text="Open the link from: grim-music panel")
        return web.FileResponse(os.path.join(HERE, "panel.html"), headers={"Cache-Control": "no-store"})

    async def state(request: web.Request) -> web.Response:
        if not allowed(request):
            return web.json_response({"error": "key"}, status=403)
        s = bot.page_state()
        for song in s["playing"]:
            song["position"] = round(bot.players[int(song["guild"])].position, 1)
        return web.json_response({**s, "ready": bot.is_ready(), "at": int(time.time() * 1000)})

    async def do(request: web.Request) -> web.Response:
        if not allowed(request):
            return web.json_response({"error": "key"}, status=403)
        try:
            text = await bot._do(await request.json())
        except UserError as e:
            text = f"⚠ {e}"
        except Exception:
            log.exception("from the panel")
            text = "⚠ That didn't work. grim-music logs says why."
        return web.json_response({"text": (text or "").replace("**", "").replace("`", "").replace("\\", "")})

    app = web.Application()
    app.add_routes([web.get("/", page), web.get("/state", state), web.post("/do", do)])
    runner = web.AppRunner(app, access_log=None)
    await runner.setup()
    await web.TCPSite(runner, "0.0.0.0", port).start()
    log.info("panel on port %d", port)
