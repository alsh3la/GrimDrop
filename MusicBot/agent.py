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

import ytdlp_update
from player import Player, PlayerError, Track, playlist, reload_ytdlp, search_many

try:
    import websocket  # websocket-client
except ImportError:
    websocket = None


STUCK_AFTER = 45          # seconds a playing song may stand still (a slow start needs up to ~20)
FAILS_BEFORE_UPDATE = 2   # songs in a row that mpv couldn't play → yt-dlp is probably too old


class CloudAgent:
    def __init__(self, cfg: dict, log: Callable[[str], None] = print,
                 health: Callable[[str, str, str], None] = lambda name, state, text: None):
        if websocket is None:
            raise RuntimeError("websocket-client isn't installed: run setup.bat again (or pip install websocket-client).")
        cloud = cfg["cloud"]
        self.url = cloud["url"].rstrip("/").replace("https://", "wss://").replace("http://", "ws://") + "/agent"
        self.key = cloud["agent_key"]
        self.log = log
        self.cfg = cfg
        self.ws: Optional["websocket.WebSocketApp"] = None
        self.online = False
        self.greeted = False
        self.stopping = False
        self._send_lock = threading.Lock()
        self._playing_id: Optional[str] = None
        self._replaced = False
        self._chat_waiting: dict[str, bool] = {}
        self.health = health
        self._last_play: Optional[dict] = None      # the cloud's last "play" message, to start a stuck song again
        self._still = (None, 0.0, 0.0)              # (track id, position, since) for the stuck check
        self._retried: Optional[str] = None
        self._fails = 0
        self._last_forced = 0.0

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
        replaced, self._replaced = self._replaced, False
        failed = not skipped and not replaced and self.player.last_code not in (0, None)
        if cloud_id and not replaced:
            self.send({"type": "ended", "id": cloud_id, "skipped": skipped, "failed": failed})
        if failed:
            self._fails += 1
            self.health("player", "warn", f"Couldn't play “{track.title}”")
            if self._fails >= FAILS_BEFORE_UPDATE and time.time() - self._last_forced > 3600:
                self._last_forced = time.time()
                threading.Thread(target=self._repair_ytdlp, daemon=True).start()
        elif not skipped and not replaced:
            self._fails = 0

    def _repair_ytdlp(self) -> None:
        self.log("Songs keep failing: updating yt-dlp…")
        r = ytdlp_update.refresh(force=True)
        if r["error"]:
            self.log(f"yt-dlp update failed: {r['error']}")
            self.health("ytdlp", "bad", f"Update failed: {r['error']}")
            self.alert("Songs keep failing and yt-dlp couldn't be updated. Check the PC's internet connection.")
            return
        try:
            reload_ytdlp()
        except Exception as e:
            self.log(f"yt-dlp reload failed: {e}")
        self.health("ytdlp", "ok", r["version"])
        self.alert(f"Songs kept failing, so I updated yt-dlp to {r['version']}." if r["version"] != r["before"]
                   else "Songs keep failing, and yt-dlp is already the newest version. YouTube may be blocking this PC for now.")

    def alert(self, text: str) -> None:
        """A private Telegram message to the owner (and the log)."""
        self.log(text)
        self.send({"type": "alert", "text": text})

    def check_stuck(self, now: float, position: float) -> str:
        """"" | "retry" | "skip": a song that stands still is started again once, then skipped."""
        p = self.player
        if not p.current or p.paused or not self._playing_id:
            self._still = (None, 0.0, now)
            return ""
        track, last, since = self._still
        if track != self._playing_id or abs(position - last) > 0.2:
            self._still = (self._playing_id, position, now)
            if position > 0:
                self.health("player", "ok", "Playing")
            return ""
        if now - since < STUCK_AFTER:
            return ""
        self._still = (self._playing_id, position, now)
        if self._retried != self._playing_id:
            self._retried = self._playing_id
            return "retry"
        return "skip"

    def _unstick(self, what: str) -> None:
        title = self.player.current.title if self.player.current else "the song"
        if what == "retry" and self._last_play:
            self.log(f"“{title}” stood still for {STUCK_AFTER}s: starting it again")
            self.health("player", "warn", f"Restarted “{title}”")
            self._play_message(self._last_play)
        else:
            self.health("player", "warn", f"Skipped “{title}”")
            self.alert(f"“{title}” got stuck twice, so I skipped it.")
            self.player.skip()

    def _status_loop(self) -> None:
        while not self.stopping:
            time.sleep(2)
            if not self.player.current:
                continue
            position = self.player.position()
            if self.online:
                self.send({"type": "status", "position": position,
                           "paused": self.player.paused, "playing": self._playing_id})
            what = self.check_stuck(time.time(), position)
            if what:
                self._unstick(what)

    def _play_message(self, m: dict) -> None:
        p, tr = self.player, m["track"]
        self._last_play = m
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
            self._play_message(m)
        elif t == "stop":
            if self._playing_id == m.get("id") or not m.get("id"):
                p.skip()
        elif t == "pause":
            p.pause(bool(m.get("value")))
        elif t == "volume":
            p.set_volume(int(m.get("value", p.volume)))
            if self._last_play:
                self._last_play = {**self._last_play, "volume": p.volume}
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
        if not self.greeted:                           # turned on, not just back after a broken line
            self.greeted = True
            self.send({"type": "ready", "wait": str(self.cfg.get("emulator", "")).lower() == "none"})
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
        self.log(f"Panel → {self.cfg['cloud']['url'].rstrip('/')} (your private link is in Grim › Music › PlayStation party › Setup)")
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
