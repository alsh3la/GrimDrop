"""PC agent for the cloud version of the PS Music Bot.

The Cloudflare Worker (MusicBot/cloud) owns the queue, Telegram and the web panel. This agent keeps a WebSocket
open to it and only does what needs the PC: plays audio into the bot's cable, searches with yt-dlp, and relays the
PlayStation group chat (!commands in, replies out). It reconnects by itself; while it's away the bot keeps
answering in Telegram and the queue waits.
"""
from __future__ import annotations

import json
import os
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


def own_song(url: str) -> str:
    """"local:<name>" → the file on this PC that Grim chose (its list: GRIM_SONGS). "" when it's gone."""
    try:
        with open(os.environ["GRIM_SONGS"], encoding="utf-8") as f:
            path = json.load(f).get(url[len("local:"):], "")
        return path if os.path.isfile(path) else ""
    except (OSError, KeyError, ValueError, AttributeError, TypeError):
        return ""


STUCK_AFTER = 45          # seconds a playing song may stand still (a slow start needs up to ~20)
REMEMBER = 600            # seconds a stutter stays on Grim's stutter check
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
        self._was_waiting = False
        self._ended: list[dict] = []                # songs that finished while the line was down
        self._moved: Optional[tuple] = None         # (track id, position, when) for the stutter check
        self._waits: list[float] = []               # when a song stopped to wait for the internet
        self._hiccups: list[float] = []             # when this PC was too busy to play on time
        self._told: dict[str, str] = {}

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

    def send(self, msg: dict) -> bool:
        ws = self.ws
        if not ws or not self.online:
            return False
        try:
            with self._send_lock:
                ws.send(json.dumps(msg, ensure_ascii=False))
            return True
        except Exception as e:
            self.log(f"Cloud send failed: {e}")
            return False

    def _finished(self, track: Track, skipped: bool) -> None:
        cloud_id = getattr(track, "cloud_id", None)
        replaced, self._replaced = self._replaced, False
        failed = not skipped and not replaced and self.player.last_code not in (0, None)
        if cloud_id and not replaced:
            msg = {"type": "ended", "id": cloud_id, "skipped": skipped, "failed": failed}
            if self.send(msg) is False:
                self._ended = [*self._ended, msg][-5:]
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

    def watch_sound(self, now: float, position: float, waiting: bool) -> None:
        """Where a stutter comes from: the song's way here, or this PC. Grim shows it with what to do about it."""
        p, last = self.player, self._moved
        self._moved = None if waiting or p.paused or not position else (self._playing_id, position, now)
        if waiting and not p.loading and not self._was_waiting:
            self._waits.append(now)
        self._was_waiting = waiting
        if last and self._moved and last[0] == self._playing_id:
            behind = (now - last[2]) - (position - last[1])
            if 0.7 < behind < 10 and position >= last[1]:          # the song went on slower than the clock (seeking goes elsewhere)
                self._hiccups.append(now)
        self._waits = [t for t in self._waits if now - t < REMEMBER]
        self._hiccups = [t for t in self._hiccups if now - t < REMEMBER]
        if p.loading:
            return
        times = lambda n: "once" if n == 1 else f"{n} times"
        if self._waits:
            self._tell("song", "bad", f"Stopped {times(len(self._waits))} in 10 minutes to wait for the internet")
        elif p.local and p.current and os.path.isfile(p.current.url):
            self._tell("song", "ok", "On this PC")
        elif p.local:
            self._tell("song", "ok", "Downloaded before it plays, so the internet can't interrupt it")
        else:
            self._tell("song", "warn", "Plays straight from the internet: the download was too slow or refused")
        if self._hiccups:
            self._tell("pace", "bad" if len(self._hiccups) > 2 else "warn", f"Fell behind {times(len(self._hiccups))} in 10 minutes")
        else:
            self._tell("pace", "ok", "Plays on time")

    def _tell(self, name: str, state: str, text: str) -> None:
        if self._told.get(name) != state + text:
            self._told[name] = state + text
            self.health(name, state, text)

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
        idle = 0
        while not self.stopping:
            time.sleep(2)
            if not self.player.current:
                idle += 1
                if idle % 5 == 2:                      # so the cloud notices when a song never got here
                    self.send({"type": "status", "position": 0, "paused": False, "playing": None})
                continue
            idle = 0
            waiting = self.player.waiting()
            position = self.player.position()
            if self.online:
                self.send({"type": "status", "position": position, "stalled": waiting,
                           "paused": self.player.paused, "playing": self._playing_id})
            self.watch_sound(time.time(), position, waiting)
            what = "" if self.player.loading else self.check_stuck(time.time(), position)
            if what:
                self._unstick(what)

    def _play_message(self, m: dict) -> None:
        p, tr = self.player, m["track"]
        self._last_play = m
        url = tr["url"]
        if url.startswith("local:"):
            url = own_song(url)
            if not url:                                # moved or deleted since: the cloud goes on with the next one
                self.health("player", "warn", f"“{tr.get('title', '?')}” isn't on this PC any more")
                if p.current:
                    self._replaced = True
                    p.stop()
                self.send({"type": "ended", "id": tr["id"], "skipped": False, "failed": True})
                return
        track = Track(title=tr.get("title", "?"), url=url, duration=int(tr.get("duration") or 0),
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
            if m.get("resume") and p.current and self._playing_id == m["track"]["id"]:
                return                                 # the line was down for a moment; the music wasn't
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
        elif t == "next":                              # so it starts at once, and whole
            if m.get("url") and not m["url"].startswith("local:"):
                p.prepare(m["url"])
        elif t == "seek":
            self._moved = None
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
        ended, self._ended = self._ended, []
        for msg in ended:
            self.send(msg)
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
