"""Telegram front-end for the PS Music Bot: friends control the music from a Telegram group.

Setup (once):
  1. In Telegram talk to @BotFather › /newbot › copy the token into config.json › telegram.token.
  2. Add the bot to your friends' group, then send there:  /claim <panel token>
     (the panel token is printed when the bot starts, and is in config.json › panel.token).
     That group is now allowed; the bot ignores every other chat. /unclaim removes it.

Commands:  /play <song or link>  (shows 5 results to pick)  ·  /p <song> (plays the first result)
           /skip /pause /resume /stop /queue /np /vol <0-130> /remove <#> /shuffle /loop /panel /help
"/panel" posts a message with buttons (⏯ ⏭ ⏹ 🔉 🔊 🔀) that stays updated with what's playing.

Runs from the PC with long polling (no server, no open ports). Only Python's standard library.
"""
from __future__ import annotations

import html
import json
import secrets
import time
import urllib.error
import urllib.parse
import urllib.request
from typing import Callable, Optional

from player import PlayerError, Track, search_many

API = "https://api.telegram.org/bot{token}/{method}"

HELP = (
    "🎵 <b>PS Music Bot</b>\n"
    "/play &lt;song or link&gt; — pick from 5 results\n"
    "/p &lt;song&gt; — play the first result\n"
    "/skip · /pause · /resume · /stop\n"
    "/queue · /np · /vol &lt;0-130&gt; · /remove &lt;#&gt;\n"
    "/shuffle · /loop · /panel"
)


def esc(text: str) -> str:
    return html.escape(text or "", quote=False)


class TelegramBot:
    def __init__(self, bot, cfg: dict, save_config: Callable[[], None], log: Callable[[str], None] = print):
        self.bot = bot                      # bot.Bot: player + command()
        self.cfg = cfg                      # config.json › telegram (mutable, saved on /claim)
        self.save_config = save_config
        self.log = log
        self.token = cfg["token"]
        self.offset = 0
        self.username = ""
        self.connected = False
        self.last_error = ""
        self._picks: dict[str, list[Track]] = {}        # search id → results
        self._panels: dict[int, int] = {}               # chat id → panel message id
        self._last_panel_text: dict[int, str] = {}
        self._last_panel_push = 0.0

    # ---- Telegram API ------------------------------------------------------------------------------------

    def call(self, method: str, http_timeout: float = 20, **params):
        data = urllib.parse.urlencode({k: (json.dumps(v) if isinstance(v, (dict, list)) else v)
                                       for k, v in params.items() if v is not None}).encode()
        req = urllib.request.Request(API.format(token=self.token, method=method), data=data)
        try:
            with urllib.request.urlopen(req, timeout=http_timeout) as r:
                body = json.load(r)
        except urllib.error.HTTPError as e:
            body = json.loads(e.read() or b"{}")
            if e.code == 429:
                time.sleep(float(body.get("parameters", {}).get("retry_after", 2)))
            if "message is not modified" in body.get("description", ""):
                return None
            raise RuntimeError(f"{method}: {body.get('description', e)}") from e
        if not body.get("ok"):
            raise RuntimeError(f"{method}: {body.get('description')}")
        return body.get("result")

    def send(self, chat_id: int, text: str, buttons: Optional[list] = None, reply_to: Optional[int] = None):
        markup = {"inline_keyboard": buttons} if buttons else None
        return self.call("sendMessage", chat_id=chat_id, text=text, parse_mode="HTML",
                         disable_web_page_preview="true", reply_markup=markup,
                         reply_to_message_id=reply_to, allow_sending_without_reply="true")

    def edit(self, chat_id: int, message_id: int, text: str, buttons: Optional[list] = None):
        markup = {"inline_keyboard": buttons} if buttons else {"inline_keyboard": []}
        return self.call("editMessageText", chat_id=chat_id, message_id=message_id, text=text,
                         parse_mode="HTML", disable_web_page_preview="true", reply_markup=markup)

    # ---- loop --------------------------------------------------------------------------------------------

    def run_forever(self, stop: Callable[[], bool]) -> None:
        while not stop():
            try:
                if not self.connected:
                    me = self.call("getMe")
                    self.username = me.get("username", "")
                    self.call("setMyCommands", commands=[
                        {"command": "play", "description": "Search and pick a song"},
                        {"command": "p", "description": "Play the first result"},
                        {"command": "skip", "description": "Next song"},
                        {"command": "pause", "description": "Pause / resume"},
                        {"command": "stop", "description": "Stop and clear the queue"},
                        {"command": "queue", "description": "Show the queue"},
                        {"command": "np", "description": "Now playing"},
                        {"command": "vol", "description": "Volume 0-130"},
                        {"command": "panel", "description": "Control buttons"},
                        {"command": "help", "description": "All commands"},
                    ])
                    self.connected = True
                    self.log(f"Telegram: @{self.username} online, allowed chats: {self.cfg.get('allowed_chats') or 'none yet (send /claim <token> in your group)'}")
                updates = self.call("getUpdates", http_timeout=65, offset=self.offset, timeout=50,
                                    allowed_updates=["message", "callback_query"]) or []
                for u in updates:
                    self.offset = u["update_id"] + 1
                    try:
                        if "message" in u:
                            self.on_message(u["message"])
                        elif "callback_query" in u:
                            self.on_button(u["callback_query"])
                    except Exception as e:
                        self.log(f"Telegram update failed: {e}")
                self.last_error = ""
            except (urllib.error.URLError, TimeoutError, OSError) as e:
                self.last_error = f"network: {e}"
                time.sleep(5)
            except Exception as e:
                self.last_error = str(e)
                self.log(f"Telegram: {e}")
                self.connected = False
                time.sleep(10)

    # ---- incoming ----------------------------------------------------------------------------------------

    def allowed(self, chat_id: int) -> bool:
        return chat_id in self.cfg.get("allowed_chats", [])

    def on_message(self, m: dict) -> None:
        text = (m.get("text") or "").strip()
        if not text.startswith("/"):
            return
        chat_id = m["chat"]["id"]
        who = (m.get("from") or {}).get("first_name") or "someone"
        head, _, arg = text.partition(" ")
        name = head[1:].split("@", 1)
        if len(name) == 2 and self.username and name[1].lower() != self.username.lower():
            return                                  # /command@OtherBot
        cmd, arg = name[0].lower(), arg.strip()

        if cmd == "claim":
            return self.claim(chat_id, arg, m)
        if cmd in ("start", "help") and not self.allowed(chat_id):
            return self.send(chat_id, "🔒 This bot isn't enabled here. The owner sends <code>/claim &lt;token&gt;</code> in the group.")
        if not self.allowed(chat_id):
            return
        if cmd == "unclaim":
            self.cfg["allowed_chats"] = [c for c in self.cfg.get("allowed_chats", []) if c != chat_id]
            self.save_config()
            return self.send(chat_id, "🔓 Removed. The bot will ignore this chat.")
        if cmd in ("start", "help"):
            return self.send(chat_id, HELP)
        if cmd == "play":
            return self.pick(chat_id, arg, m["message_id"]) if arg else self.send(chat_id, "Send: /play &lt;song or link&gt;")
        if cmd == "panel":
            return self.post_panel(chat_id)
        mapping = {"p": "play", "playnext": "playnext", "skip": "skip", "next": "skip", "pause": "pause",
                   "resume": "resume", "stop": "stop", "queue": "queue", "q": "queue", "np": "np",
                   "vol": "vol", "volume": "vol", "remove": "remove", "shuffle": "shuffle", "loop": "loop",
                   "clear": "clear"}
        if cmd not in mapping:
            return
        if cmd == "pause" and self.bot.player.paused:
            mapping["pause"] = "resume"
        reply = self.bot.command(f"{mapping[cmd]} {arg}".strip(), source=f"telegram:{who}")
        if reply:
            self.send(chat_id, esc(reply), reply_to=m["message_id"])
        self.refresh_panels()

    def claim(self, chat_id: int, token: str, m: dict) -> None:
        expected = self.bot.cfg["panel"]["token"]
        if not token or not secrets.compare_digest(token, expected):
            self.send(chat_id, "✖ Wrong token.")
            return
        chats = self.cfg.setdefault("allowed_chats", [])
        if chat_id not in chats:
            chats.append(chat_id)
            self.save_config()
        title = m["chat"].get("title") or m["chat"].get("first_name") or str(chat_id)
        self.log(f"Telegram: allowed {title} ({chat_id})")
        # Don't leave the token readable in the group.
        try:
            self.call("deleteMessage", chat_id=chat_id, message_id=m["message_id"])
        except Exception:
            pass
        self.send(chat_id, f"✅ Music bot enabled for <b>{esc(title)}</b>.\n\n{HELP}")

    def pick(self, chat_id: int, query: str, reply_to: int) -> None:
        try:
            results = search_many(query, 5)
        except PlayerError as e:
            self.send(chat_id, f"⚠ {esc(str(e))}", reply_to=reply_to)
            return
        if len(results) == 1:
            reply = self.bot.command(f"play {results[0].url}", source="telegram")
            self.send(chat_id, esc(reply or f"▶ {results[0].label()}"), reply_to=reply_to)
            return
        key = secrets.token_hex(4)
        self._picks[key] = results
        if len(self._picks) > 50:
            self._picks.pop(next(iter(self._picks)))
        buttons = [[{"text": f"{i + 1}. {t.label()[:60]}", "callback_data": f"pick:{key}:{i}"}]
                   for i, t in enumerate(results)]
        buttons.append([{"text": "✖ Cancel", "callback_data": f"pick:{key}:x"}])
        self.send(chat_id, f"🔎 <b>{esc(query)}</b>: pick one", buttons, reply_to=reply_to)

    def on_button(self, q: dict) -> None:
        msg = q.get("message") or {}
        chat_id = (msg.get("chat") or {}).get("id")
        who = (q.get("from") or {}).get("first_name") or "someone"
        data = q.get("data", "")
        if not chat_id or not self.allowed(chat_id):
            return self.call("answerCallbackQuery", callback_query_id=q["id"], text="Not enabled here.")
        toast = ""
        if data.startswith("pick:"):
            _, key, choice = data.split(":", 2)
            results = self._picks.pop(key, None)
            if choice == "x" or results is None:
                self.edit(chat_id, msg["message_id"], "✖ Cancelled." if choice == "x" else "⌛ That search expired.")
            else:
                track = results[int(choice)]
                track.requested_by = who
                try:
                    pos = self.bot.player.add(track)
                    text = (f"▶ <b>{esc(track.label())}</b>" if pos == 0
                            else f"➕ #{pos}: <b>{esc(track.label())}</b>") + f"\n<i>by {esc(who)}</i>"
                    self.bot.history = (self.bot.history + [f"telegram:{who}: pick → {track.title}"])[-50:]
                except PlayerError as e:
                    text = f"⚠ {esc(str(e))}"
                self.edit(chat_id, msg["message_id"], text)
        elif data.startswith("ctl:"):
            action = data[4:]
            p = self.bot.player
            if action == "pp":
                toast = "⏸ Paused" if p.pause() else "▶ Resumed"
            elif action == "skip":
                t = p.skip()
                toast = f"⏭ {t.title}" if t else "Nothing playing"
            elif action == "stop":
                p.stop()
                toast = "⏹ Stopped"
            elif action in ("down", "up"):
                toast = f"🔊 {p.set_volume(p.volume + (10 if action == 'up' else -10))}"
            elif action == "shuffle":
                p.shuffle()
                toast = "🔀 Shuffled"
            self.bot.history = (self.bot.history + [f"telegram:{who}: {action} → {toast}"])[-50:]
            self.refresh_panels(force=True)
        self.call("answerCallbackQuery", callback_query_id=q["id"], text=toast or None)

    # ---- now playing / panel -----------------------------------------------------------------------------

    def announce(self, track: Track) -> None:
        if not self.connected or not self.cfg.get("announce", True):
            return
        by = f"\n<i>by {esc(track.requested_by)}</i>" if track.requested_by else ""
        for chat_id in self.cfg.get("allowed_chats", []):
            if chat_id in self._panels:
                continue                            # the panel shows it
            try:
                self.send(chat_id, f"▶ Now playing: <b>{esc(track.label())}</b>{by}")
            except Exception as e:
                self.log(f"Telegram announce: {e}")
        self.refresh_panels(force=True)

    def panel_text(self) -> str:
        p = self.bot.player
        if p.current:
            state = "⏸ Paused" if p.paused else "▶ Playing"
            head = f"{state}\n<b>{esc(p.current.label())}</b>"
            if p.current.requested_by:
                head += f"\n<i>by {esc(p.current.requested_by)}</i>"
        else:
            head = "⏹ Nothing playing. /play &lt;song&gt;"
        q = p.queue[:8]
        lines = "\n".join(f"{i}. {esc(t.title[:50])}" for i, t in enumerate(q, 1))
        more = f"\n+{len(p.queue) - 8} more" if len(p.queue) > 8 else ""
        queue = f"\n\n<b>Queue</b>\n{lines}{more}" if q else ""
        return f"{head}{queue}\n\n🔊 {p.volume}{' · 🔁 loop' if p.loop else ''}"

    @staticmethod
    def panel_buttons() -> list:
        return [[{"text": "⏯", "callback_data": "ctl:pp"}, {"text": "⏭", "callback_data": "ctl:skip"},
                 {"text": "⏹", "callback_data": "ctl:stop"}],
                [{"text": "🔉", "callback_data": "ctl:down"}, {"text": "🔊", "callback_data": "ctl:up"},
                 {"text": "🔀", "callback_data": "ctl:shuffle"}]]

    def post_panel(self, chat_id: int) -> None:
        text = self.panel_text()
        msg = self.send(chat_id, text, self.panel_buttons())
        if msg:
            self._panels[chat_id] = msg["message_id"]
            self._last_panel_text[chat_id] = text

    def refresh_panels(self, force: bool = False) -> None:
        """Edits the panel messages when something changed (at most every 3 s unless forced)."""
        if not self._panels or (not force and time.time() - self._last_panel_push < 3):
            return
        self._last_panel_push = time.time()
        text = self.panel_text()
        for chat_id, message_id in list(self._panels.items()):
            if self._last_panel_text.get(chat_id) == text:
                continue
            try:
                self.edit(chat_id, message_id, text, self.panel_buttons())
                self._last_panel_text[chat_id] = text
            except Exception as e:
                if "not found" in str(e).lower():
                    self._panels.pop(chat_id, None)
                self.log(f"Telegram panel: {e}")
