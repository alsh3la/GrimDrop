"""PC agent for the cloud version of the PS Music Bot.

The Cloudflare Worker (MusicBot/cloud) owns the queue, Telegram and the web panel. This agent keeps a WebSocket
open to it and only does what needs the PC: plays audio into the bot's cable, searches with yt-dlp, and relays the
PlayStation group chat (!commands in, replies out). It reconnects by itself; while it's away the bot keeps
answering in Telegram and the queue waits.
"""
from __future__ import annotations

import json
import threading
import time
import uuid
from typing import Callable, Optional

from player import Player, PlayerError, Track, playlist, search_many

try:
    import websocket  # websocket-client
except ImportError:
    websocket = None


class CloudAgent:
    def __init__(self, cfg: dict, log: Callable[[str], None] = print):
        if websocket is None:
            raise RuntimeError("websocket-client isn't installed: run setup.bat again (or pip install websocket-client).")
        cloud = cfg["cloud"]
        self.url = cloud["url"].rstrip("/").replace("https://", "wss://").replace("http://", "ws://") + "/agent"
        self.key = cloud["agent_key"]
        self.log = log
        self.cfg = cfg
        self.ws: Optional["websocket.WebSocketApp"] = None
        self.online = False
        self.stopping = False
        self._send_lock = threading.Lock()
        self._playing_id: Optional[str] = None
        self._replaced = False
        self._chat_waiting: dict[str, bool] = {}

        kwargs = {}
        if cfg.get("audio_filter") is not None:
            kwargs["audio_filter"] = cfg["audio_filter"]
        self.player = Player(cfg["audio_output"], cfg.get("mpv_path", ""), cfg.get("volume", 70),
                             on_finish=self._finished, log=log, **kwargs)
        self.chat = None
        if cfg["chat"].get("enabled", True):
            from chat import ChatBridge
            self.chat = ChatBridge(cfg["chat"], self._chat_command, log)

    # ---- outgoing ----------------------------------------------------------------------------------------

    def send(self, msg: dict) -> None:
        ws = self.ws
        if not ws or not self.online:
            return
        try:
            with self._send_lock:
                ws.send(json.dumps(msg, ensure_ascii=False))
        except Exception as e:
            self.log(f"Cloud send failed: {e}")

    def _finished(self, track: Track, skipped: bool) -> None:
        cloud_id = getattr(track, "cloud_id", None)
        if cloud_id and not self._replaced:
            self.send({"type": "ended", "id": cloud_id, "skipped": skipped})
        self._replaced = False

    def _status_loop(self) -> None:
        while not self.stopping:
            time.sleep(2)
            if self.online and self.player.current:
                self.send({"type": "status", "position": self.player.position(),
                           "paused": self.player.paused, "playing": self._playing_id})

    def _chat_command(self, text: str) -> None:
        """A !command typed in the PlayStation group chat: the cloud runs it and sends the reply back."""
        if not self.online:
            if self.chat:
                self.chat.reply("⚠ The bot is offline right now.")
            return
        cid = uuid.uuid4().hex[:8]
        self._chat_waiting[cid] = True
        self.send({"type": "command", "id": cid, "text": text, "from": "ps"})

    # ---- incoming ----------------------------------------------------------------------------------------

    def on_message(self, _ws, raw: str) -> None:
        try:
            m = json.loads(raw)
        except ValueError:
            return
        t = m.get("type")
        p = self.player
        if t == "hello":
            p.set_volume(int(m.get("volume", p.volume)))
        elif t == "play":
            tr = m["track"]
            track = Track(title=tr.get("title", "?"), url=tr["url"], duration=int(tr.get("duration") or 0),
                          requested_by=tr.get("requested_by", ""))
            track.cloud_id = tr["id"]                      # type: ignore[attr-defined]
            if "volume" in m:
                p.volume = max(0, min(130, int(m["volume"])))
            if p.current:                                  # replace what's playing without reporting it as ended
                self._replaced = True
                p.stop()
            self._playing_id = tr["id"]
            p.add(track)
        elif t == "stop":
            if self._playing_id == m.get("id") or not m.get("id"):
                p.skip()
        elif t == "pause":
            p.pause(bool(m.get("value")))
        elif t == "volume":
            p.set_volume(int(m.get("value", p.volume)))
        elif t == "seek":
            p.seek(float(m.get("seconds", 0)))
        elif t == "search":
            threading.Thread(target=self._search, args=(m["id"], m.get("q", ""), int(m.get("n", 5)), bool(m.get("playlist"))),
                             daemon=True).start()
        elif t == "announce":
            if self.chat and self.cfg["chat"].get("announce", True):
                self.chat.reply(m.get("text", ""))
        elif t == "shutdown":                          # "Turn the bot off" from the panel or Grim
            self.log("Cloud: shutdown requested")
            self.stopping = True
            p.stop()
            if self.ws:
                self.ws.close()
        elif t == "reply":
            if self._chat_waiting.pop(m.get("id"), None) and self.chat and m.get("text"):
                self.chat.reply(m["text"])

    def _search(self, sid: str, q: str, n: int, is_playlist: bool = False) -> None:
        try:
            found = playlist(q, n) if is_playlist else search_many(q, n)
            tracks = [{"title": t.title, "url": t.url, "duration": t.duration} for t in found]
            self.send({"type": "search_result", "id": sid, "tracks": tracks})
        except PlayerError as e:
            self.send({"type": "search_result", "id": sid, "error": str(e)})
        except Exception as e:
            self.send({"type": "search_result", "id": sid, "error": f"Search failed: {e}"})

    def on_open(self, _ws) -> None:
        self.online = True
        self.log(f"Cloud: connected ({self.url.split('/agent')[0]})")

    def on_close(self, _ws, code, reason) -> None:
        if self.online:
            self.log(f"Cloud: disconnected ({code} {reason or ''}), retrying…")
        self.online = False

    def on_error(self, _ws, error) -> None:
        if "401" in str(error):
            self.log("Cloud: the agent key was refused (config.json › cloud.agent_key). Run cloud\\deploy.bat again.")

    # ---- run ---------------------------------------------------------------------------------------------

    def run(self, on_ready: Optional[Callable[[], None]] = None) -> None:
        threading.Thread(target=self._status_loop, daemon=True).start()
        if self.chat:
            threading.Thread(target=self.chat.run_forever, args=(lambda: self.stopping,), daemon=True).start()
        self.log(f"Audio → {self.cfg['audio_output']}  ({self.player.device})")
        panel = f"{self.cfg['cloud']['url'].rstrip('/')}/?t={self.cfg['panel']['token']}"
        self.log(f"Panel → {panel}")
        self.log("Agent running. Ctrl+C to quit.")
        if on_ready:
            on_ready()
        try:
            while not self.stopping:
                self.ws = websocket.WebSocketApp(self.url, header=[f"Authorization: Bearer {self.key}"],
                                                 on_open=self.on_open, on_message=self.on_message,
                                                 on_close=self.on_close, on_error=self.on_error)
                self.ws.run_forever(ping_interval=25, ping_timeout=10)
                self.online = False
                if not self.stopping:
                    time.sleep(5)
        except KeyboardInterrupt:
            pass
        self.stopping = True
        self.player.shutdown()
