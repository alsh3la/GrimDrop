"""Audio side of the PS Music Bot.

Finds tracks with yt-dlp and plays them with mpv into a chosen Windows output (the bot's virtual cable,
e.g. "CABLE-A Input"). The BlueStacks instance running the bot account uses the other end of that cable
("CABLE-A Output") as its microphone, so only the bot's music reaches the PlayStation party.

One mpv process per track, controlled over its JSON IPC pipe (pause, volume, position).
"""
from __future__ import annotations

import glob
import json
import os
import random
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from dataclasses import asdict, dataclass, field
from typing import Callable, Optional

try:
    import yt_dlp  # type: ignore
except ImportError:  # checked at start-up by bot.py
    yt_dlp = None

IS_WINDOWS = os.name == "nt"


def reload_ytdlp() -> None:
    """Use a yt-dlp that was just updated, without restarting the bot."""
    global yt_dlp
    import importlib
    for name in [m for m in sys.modules if m == "yt_dlp" or m.startswith("yt_dlp.")]:
        del sys.modules[name]
    importlib.invalidate_caches()
    yt_dlp = importlib.import_module("yt_dlp")
PIPE = r"\\.\pipe\psbot-mpv" if IS_WINDOWS else "/tmp/psbot-mpv.sock"

# Voice chat squeezes music hard: even the loudness out, then never clip.
DEFAULT_FILTER = "lavfi=[dynaudnorm=f=150:g=15:p=0.9,alimiter=limit=0.89]"


@dataclass
class Track:
    title: str
    url: str                      # web page (YouTube…) or direct link
    duration: int = 0             # seconds, 0 = unknown / live
    requested_by: str = ""
    id: int = field(default_factory=lambda: random.randint(1, 2**31))

    def label(self) -> str:
        if self.duration:
            m, s = divmod(self.duration, 60)
            return f"{self.title} ({m}:{s:02d})"
        return self.title


class PlayerError(Exception):
    pass


SONGS = os.path.join(tempfile.gettempdir(), "psbot-songs")
DOWNLOAD_WAIT = 20        # seconds a song may take to arrive before it's played straight from the internet instead


class Download:
    """A whole song on this PC before it plays. YouTube sends a song that is played live slowly and unevenly, which stutters;
    a download comes quickly, and then nothing on the internet can interrupt it."""

    def __init__(self, url: str, gently: bool = False):
        self.url = url
        self.began = time.time()
        self.took = 0.0
        self._base = os.path.join(SONGS, f"{random.randint(1, 2**48):012x}")
        args = [find_ytdlp_exe(), "--quiet", "--no-warnings", "--no-playlist", "--no-mtime", "--format", "bestaudio/best",
                "--match-filters", "!is_live", "--max-filesize", "80M", "--socket-timeout", "10", "--output", self._base + ".%(ext)s"]
        if gently:                                # the next song, while this one plays: leave room for the party and the game
            args += ["--limit-rate", "600K"]
        flags = subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS if IS_WINDOWS else 0
        self._proc: Optional[subprocess.Popen] = None
        try:
            os.makedirs(SONGS, exist_ok=True)
            self._proc = subprocess.Popen([*args, "--", url.removeprefix("ytdl://")], stdout=subprocess.DEVNULL,
                                          stderr=subprocess.DEVNULL, creationflags=flags)
        except OSError:
            pass

    @property
    def busy(self) -> bool:
        return self._proc is not None and self._proc.poll() is None

    def file(self) -> str:
        """The song, or "" while it's coming or when it couldn't be fetched."""
        if self._proc is None or self._proc.poll() != 0:
            return ""
        self.took = self.took or time.time() - self.began
        return next((f for f in glob.glob(self._base + ".*") if not f.endswith((".part", ".ytdl"))), "")

    def drop(self) -> None:
        if self.busy:
            self._proc.kill()
            self._proc.wait()
        for f in glob.glob(self._base + "*"):
            try:
                os.remove(f)
            except OSError:                       # still open somewhere: cleaned up at the next start
                pass


def find_mpv(configured: str = "") -> str:
    """mpv.exe from config, next to the bot (tools/mpv), PATH, or where installers put it
    (the winget/Inno installer doesn't add mpv to PATH)."""
    here = os.path.dirname(os.path.abspath(__file__))
    env = os.environ.get
    candidates = [configured,
                  os.path.join(here, "tools", "mpv", "mpv.exe"),
                  os.path.join(here, "tools", "mpv.exe"),
                  shutil.which("mpv") or "",
                  os.path.join(env("LOCALAPPDATA", ""), "Microsoft", "WinGet", "Links", "mpv.exe")]
    for root in (env("ProgramFiles", ""), env("ProgramFiles(x86)", ""),
                 os.path.join(env("LOCALAPPDATA", ""), "Programs"),
                 os.path.join(env("LOCALAPPDATA", ""), "Microsoft", "WinGet", "Packages")):
        if not root or not os.path.isdir(root):
            continue
        for name in os.listdir(root):
            if "mpv" in name.lower():
                base = os.path.join(root, name)
                for sub in ("", "mpv"):
                    candidates.append(os.path.join(base, sub, "mpv.exe"))
    for candidate in candidates:
        if candidate and os.path.isfile(candidate):
            return candidate
    raise PlayerError("mpv not found. Run setup.bat, or set mpv_path in config.json to mpv.exe.")


def find_ytdlp_exe() -> str:
    """The yt-dlp executable mpv's ytdl hook should run (installed by pip next to python)."""
    scripts = os.path.join(sys.prefix, "Scripts" if IS_WINDOWS else "bin")
    for name in ("yt-dlp.exe", "yt-dlp"):
        path = os.path.join(scripts, name)
        if os.path.isfile(path):
            return path
    return shutil.which("yt-dlp") or "yt-dlp"


def list_audio_devices(mpv: str) -> list[tuple[str, str]]:
    """[(mpv device id, friendly name)] from `mpv --audio-device=help`."""
    out = subprocess.run([mpv, "--audio-device=help"], capture_output=True, text=True,
                         encoding="utf-8", errors="replace", timeout=20).stdout
    devices = []
    for line in out.splitlines():
        line = line.strip()
        if not line.startswith("'"):
            continue
        # 'wasapi/{guid}' (CABLE-A Input (VB-Audio Cable A))
        dev_id, _, rest = line[1:].partition("'")
        name = rest.strip().strip("()")
        devices.append((dev_id, name))
    return devices


def resolve_device(mpv: str, wanted: str) -> str:
    """mpv device id whose friendly name contains `wanted` (e.g. "CABLE-A Input")."""
    if wanted.startswith("wasapi/"):
        return wanted
    for dev_id, name in list_audio_devices(mpv):
        if wanted.lower() in name.lower():
            return dev_id
    names = ", ".join(n for _, n in list_audio_devices(mpv)) or "none"
    raise PlayerError(f'Audio output "{wanted}" not found. Install VB-CABLE A+B. Outputs seen: {names}')


def search(query: str, requested_by: str = "") -> Track:
    """First match for a search, or the given link (YouTube, SoundCloud, direct audio…)."""
    if yt_dlp is None:
        raise PlayerError("yt-dlp isn't installed (pip install yt-dlp).")
    target = query if query.startswith(("http://", "https://")) else f"ytsearch1:{query}"
    opts = {"quiet": True, "no_warnings": True, "noplaylist": True, "extract_flat": "in_playlist",
            "skip_download": True}
    try:
        with yt_dlp.YoutubeDL(opts) as ydl:
            info = ydl.extract_info(target, download=False)
    except Exception as e:  # yt-dlp raises many types
        raise PlayerError(f"Couldn't find “{query}”: {str(e).splitlines()[0][:160]}") from e
    if info and info.get("entries"):
        entries = [e for e in info["entries"] if e]
        if not entries:
            raise PlayerError(f"Nothing found for “{query}”.")
        info = entries[0]
    if not info:
        raise PlayerError(f"Nothing found for “{query}”.")
    url = info.get("webpage_url") or info.get("url")
    if url and not url.startswith("http") and info.get("id"):
        url = f"https://www.youtube.com/watch?v={info['id']}"
    return Track(title=(info.get("title") or query).strip(), url=url or query,
                 duration=int(info.get("duration") or 0), requested_by=requested_by)


def search_many(query: str, count: int = 5) -> list[Track]:
    """Top `count` YouTube results (title, link, duration) for a picker. A link returns just that track."""
    if query.startswith(("http://", "https://")):
        return [search(query)]
    if yt_dlp is None:
        raise PlayerError("yt-dlp isn't installed (pip install yt-dlp).")
    opts = {"quiet": True, "no_warnings": True, "extract_flat": True, "skip_download": True}
    try:
        with yt_dlp.YoutubeDL(opts) as ydl:
            info = ydl.extract_info(f"ytsearch{count}:{query}", download=False)
    except Exception as e:
        raise PlayerError(f"Search failed: {str(e).splitlines()[0][:160]}") from e
    tracks = []
    for e in (info or {}).get("entries") or []:
        if not e or not e.get("id"):
            continue
        url = e.get("url") if str(e.get("url", "")).startswith("http") else f"https://www.youtube.com/watch?v={e['id']}"
        tracks.append(Track(title=(e.get("title") or query).strip(), url=url, duration=int(e.get("duration") or 0)))
    if not tracks:
        raise PlayerError(f"Nothing found for “{query}”.")
    return tracks


def playlist(url: str, limit: int = 100) -> list[Track]:
    """Every entry of a playlist / mix / SoundCloud set (flat: no per-song lookups), up to `limit`."""
    if yt_dlp is None:
        raise PlayerError("yt-dlp isn't installed (pip install yt-dlp).")
    opts = {"quiet": True, "no_warnings": True, "extract_flat": True, "skip_download": True, "playlistend": limit}
    try:
        with yt_dlp.YoutubeDL(opts) as ydl:
            info = ydl.extract_info(url, download=False)
    except Exception as e:
        raise PlayerError(f"Couldn't open the playlist: {str(e).splitlines()[0][:160]}") from e
    tracks = []
    for e in (info or {}).get("entries") or []:
        if not e or not (e.get("id") or e.get("url")):
            continue
        u = e.get("url") if str(e.get("url", "")).startswith("http") else f"https://www.youtube.com/watch?v={e['id']}"
        title = (e.get("title") or "").strip()
        if title in ("[Deleted video]", "[Private video]"):
            continue
        tracks.append(Track(title=title or u, url=u, duration=int(e.get("duration") or 0)))
    if not tracks:
        raise PlayerError("That playlist is empty or private.")
    return tracks[:limit]


class Player:
    """Queue + one mpv process at a time. Thread-safe; `on_change` fires after every state change."""

    def __init__(self, device: str, mpv_path: str = "", volume: int = 70, audio_filter: str = DEFAULT_FILTER,
                 max_queue: int = 50, on_change: Optional[Callable[[], None]] = None,
                 on_track: Optional[Callable[[Track], None]] = None, log: Callable[[str], None] = print,
                 on_finish: Optional[Callable[[Track, bool], None]] = None):
        self.mpv = find_mpv(mpv_path)
        self.device_name = device
        self.device = resolve_device(self.mpv, device)
        self.volume = max(0, min(130, volume))
        self.audio_filter = audio_filter
        self.max_queue = max_queue
        self.on_change = on_change or (lambda: None)
        self.on_track = on_track or (lambda t: None)
        self.on_finish = on_finish or (lambda t, skipped: None)   # (track, skipped/stopped)
        self.log = log

        self.queue: list[Track] = []
        self.current: Optional[Track] = None
        self.paused = False
        self.loop = False
        self.started_at = 0.0
        self.loading = False                       # the song is still coming
        self.stream = False                        # play straight from the internet instead of downloading first
        self.local = False                         # it plays from this PC, not from the internet
        self._songs: dict[str, Download] = {}      # url → this song and the next one
        shutil.rmtree(SONGS, ignore_errors=True)   # left over from a bot that was closed the hard way
        self.last_code: Optional[int] = 0          # mpv's exit code for the track that just finished (0 = played)
        self._proc: Optional[subprocess.Popen] = None
        self._lock = threading.RLock()
        self._wake = threading.Event()
        self._skip = threading.Event()
        self._stopping = False
        self._thread = threading.Thread(target=self._run, name="psbot-player", daemon=True)
        self._thread.start()

    # ---- queue -------------------------------------------------------------------------------------------

    def add(self, track: Track, front: bool = False) -> int:
        """Adds a track; returns its position (0 = playing now / next up when idle)."""
        with self._lock:
            if len(self.queue) >= self.max_queue:
                raise PlayerError(f"The queue is full ({self.max_queue}).")
            idle = self.current is None          # the player thread is about to take queue[0]
            if front:
                self.queue.insert(0, track)
                pos = 0 if idle else 1
            else:
                self.queue.append(track)
                pos = len(self.queue) - (1 if idle else 0)
        self._wake.set()
        self.on_change()
        return pos

    def remove(self, index: int) -> Track:
        """1-based index in the queue (not counting the current track)."""
        with self._lock:
            if not 1 <= index <= len(self.queue):
                raise PlayerError(f"No track #{index} in the queue.")
            track = self.queue.pop(index - 1)
        self.on_change()
        return track

    def move(self, index: int, to: int) -> None:
        with self._lock:
            if not 1 <= index <= len(self.queue):
                raise PlayerError(f"No track #{index} in the queue.")
            track = self.queue.pop(index - 1)
            self.queue.insert(max(0, min(len(self.queue), to - 1)), track)
        self.on_change()

    def shuffle(self) -> None:
        with self._lock:
            random.shuffle(self.queue)
        self.on_change()

    def clear(self) -> None:
        with self._lock:
            self.queue.clear()
        self.on_change()

    # ---- transport ---------------------------------------------------------------------------------------

    def skip(self) -> Optional[Track]:
        with self._lock:
            skipped = self.current
            self._skip.set()
            self._kill()
        return skipped

    def stop(self) -> None:
        """Stops playback and clears the queue."""
        with self._lock:
            self.queue.clear()
            self.loop = False
            self._skip.set()
            self._kill()
        self.on_change()

    def pause(self, value: Optional[bool] = None) -> bool:
        with self._lock:
            self.paused = (not self.paused) if value is None else value
            self._ipc({"command": ["set_property", "pause", self.paused]})
        self.on_change()
        return self.paused

    def set_volume(self, value: int) -> int:
        with self._lock:
            self.volume = max(0, min(130, int(value)))
            self._ipc({"command": ["set_property", "volume", self.volume]})
        self.on_change()
        return self.volume

    def seek(self, seconds: float) -> None:
        with self._lock:
            self._ipc({"command": ["seek", float(seconds), "absolute"]})

    def waiting(self) -> bool:
        """Silent because the song hasn't come yet, or its internet connection can't keep up."""
        if self.loading:
            return True
        if self.local:
            return False
        reply = self._ipc({"command": ["get_property", "paused-for-cache"]}, want_reply=True)
        return bool(reply and reply.get("data"))

    def prepare(self, url: str) -> None:
        """Gets the song that comes next ready while this one plays."""
        with self._lock:
            if self.stream or self._stopping or self.loading or not self.current or url in self._songs:
                return
            for old in [u for u in self._songs if u != self.current.url]:
                self._songs.pop(old).drop()
            self._songs[url] = Download(url, gently=True)

    def _fetch(self, track: Track) -> str:
        """The song as a file, or "" to play it straight from the internet."""
        if os.path.isfile(track.url):             # one of this PC's own
            return track.url
        with self._lock:
            for old in [u for u in self._songs if u != track.url]:
                self._songs.pop(old).drop()
            song = self._songs.get(track.url)
            if self.stream and not (song and song.file()):
                return ""
            if song is None or not song.busy and not song.file():
                song = self._songs[track.url] = Download(track.url)
        end = time.time() + DOWNLOAD_WAIT
        while song.busy and time.time() < end and not self._skip.is_set():
            time.sleep(0.05)
        found = song.file()
        if not found:
            song.drop()
        return found

    def position(self) -> float:
        if self.loading:
            return 0.0
        reply = self._ipc({"command": ["get_property", "time-pos"]}, want_reply=True)
        try:
            return float(reply.get("data") or 0) if reply else 0.0
        except (TypeError, ValueError):
            return 0.0

    def state(self) -> dict:
        with self._lock:
            cur = asdict(self.current) if self.current else None
            queue = [asdict(t) for t in self.queue]
            paused, volume, loop = self.paused, self.volume, self.loop
        return {"current": cur, "position": self.position() if cur else 0, "queue": queue,
                "paused": paused, "volume": volume, "loop": loop, "device": self.device_name}

    def shutdown(self) -> None:
        self._stopping = True
        self.stop()
        self._wake.set()
        self._thread.join(timeout=3)
        for song in self._songs.values():
            song.drop()

    # ---- playback loop -----------------------------------------------------------------------------------

    def _run(self) -> None:
        while not self._stopping:
            with self._lock:
                track = self.current if (self.loop and self.current and not self._skip.is_set()) else None
                if track is None:
                    track = self.queue.pop(0) if self.queue else None
                self.current = track
                self.paused = False
                self._skip.clear()
            self.on_change()
            if track is None:
                self._wake.wait()
                self._wake.clear()
                continue
            self.log(f"▶ {track.label()}")
            try:
                self.on_track(track)
            except Exception as e:  # never let the chat reply stop the music
                self.log(f"announce failed: {e}")
            code = self.last_code = self._play(track)
            try:
                self.on_finish(track, self._skip.is_set())
            except Exception as e:
                self.log(f"finish hook failed: {e}")
            if code not in (0, None) and not self._skip.is_set():
                self.log(f"mpv exited with {code} for {track.title}")
                time.sleep(1)
        self.on_change()

    def _play(self, track: Track) -> Optional[int]:
        self.loading = True
        try:
            source = self._fetch(track)
        finally:
            self.loading = False
        if self._skip.is_set() or self._stopping:
            return 0
        self.local = bool(source)
        args = [self.mpv, source or track.url, "--no-video", "--no-terminal", "--force-window=no",
                f"--audio-device={self.device}", f"--volume={self.volume}", "--volume-max=130",
                f"--input-ipc-server={PIPE}", "--ytdl-format=bestaudio/best",
                f"--script-opts=ytdl_hook-ytdl_path={find_ytdlp_exe()}",
                "--audio-samplerate=48000", "--audio-buffer=0.5", "--cache=yes", "--demuxer-max-bytes=16MiB", "--demuxer-max-back-bytes=4MiB"]
        if self.audio_filter:
            args.append(f"--af={self.audio_filter}")
        if not self.local:                        # wait for a few seconds of music instead of stopping again and again
            args += ["--cache-pause-initial=yes", "--cache-pause-wait=5"]
        # a game may take all of an old PC: the music goes before it, and it needs next to nothing
        flags = subprocess.CREATE_NO_WINDOW | subprocess.ABOVE_NORMAL_PRIORITY_CLASS if IS_WINDOWS else 0
        with self._lock:
            if self._skip.is_set():
                return 0
            if self.paused:                       # paused while it was still coming
                args.append("--pause=yes")
            self._proc = subprocess.Popen(args, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE,
                                          creationflags=flags)
            self.started_at = time.time()
        proc = self._proc
        _, err = proc.communicate()
        with self._lock:
            if self._proc is proc:
                self._proc = None
        if proc.returncode not in (0, None) and err and not self._skip.is_set():
            last = err.decode("utf-8", "replace").strip().splitlines()[-3:]
            self.log("mpv: " + " | ".join(last))
        return proc.returncode

    def _kill(self) -> None:
        if self._proc and self._proc.poll() is None:
            self._ipc({"command": ["quit"]})
            try:
                self._proc.wait(timeout=1.5)
            except subprocess.TimeoutExpired:
                self._proc.kill()

    def _ipc(self, message: dict, want_reply: bool = False) -> Optional[dict]:
        """One JSON command to mpv. Silent when nothing is playing."""
        if not self._proc or self._proc.poll() is not None:
            return None
        payload = (json.dumps(message) + "\n").encode()
        try:
            if IS_WINDOWS:
                with open(PIPE, "r+b", buffering=0) as pipe:
                    pipe.write(payload)
                    if want_reply:
                        return _read_reply(pipe.readline)
            else:
                import socket
                with socket.socket(socket.AF_UNIX) as s:
                    s.settimeout(1)
                    s.connect(PIPE)
                    s.sendall(payload)
                    if want_reply:
                        return _read_reply(s.makefile("rb").readline)
        except OSError:
            return None
        return None


def _read_reply(readline: Callable[[], bytes]) -> Optional[dict]:
    """mpv may send events first; return the first line that answers a command."""
    for _ in range(20):
        line = readline()
        if not line:
            return None
        try:
            data = json.loads(line)
        except ValueError:
            continue
        if "error" in data:
            return data
    return None
