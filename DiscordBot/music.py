"""Finding songs (yt-dlp) and playing them in a voice channel (FFmpeg), one queue per server."""
from __future__ import annotations

import asyncio
import copy
import logging
import os
import random
import shutil
import subprocess
import tempfile
import threading
import time
from dataclasses import dataclass, field
from functools import lru_cache
from typing import Awaitable, Callable
from urllib.parse import parse_qs, urlparse

import discord

try:
    import davey
except ImportError:
    davey = None

from store import UserError

log = logging.getLogger("bot.music")
MAX_QUEUE = 300
MAX_SECONDS = 3 * 3600
FIRST_BYTES = 48_000        # enough to begin with: about three seconds
READ_EARLY = (".webm", ".opus", ".ogg", ".mp3")      # the other kinds may keep their index at the end
KNOWN_SECONDS = 3600        # links stop working after some hours
IDLE_SECONDS = 300          # nothing to play, or nobody listening, for this long → leave
# Only these sites: a link is opened from your PC, so it must not reach your router or other devices at home.
SITES = ("youtube.com", "youtu.be", "soundcloud.com")


_loading = threading.Lock()


def _lower_priority(pid: int) -> None:
    try:
        os.setpriority(os.PRIO_PROCESS, pid, 15)
    except OSError:
        pass


def youtube():
    """yt-dlp, loaded the first time it's needed: a bot that waits for someone stays small. Blocking (about a second, once)."""
    with _loading:
        import yt_dlp
        popen = yt_dlp.utils.Popen
        if os.name == "nt" and not hasattr(popen, "grim"):           # its helper never takes the processor from a game
            begin = popen.__init__

            def quiet(self, *args, **kwargs):
                kwargs["creationflags"] = kwargs.get("creationflags", 0) | subprocess.BELOW_NORMAL_PRIORITY_CLASS | subprocess.CREATE_NO_WINDOW
                begin(self, *args, **kwargs)
            popen.__init__, popen.grim = quiet, True
        if os.name != "nt" and not hasattr(popen, "grim"):           # on a small host, solving must not stall the audio
            start = popen.__init__

            def gentle(self, *args, **kwargs):
                start(self, *args, **kwargs)
                _lower_priority(self.pid)
            popen.__init__, popen.grim = gentle, True
        return yt_dlp


def ffmpeg() -> str | None:
    """The computer's own FFmpeg, or the one that came with the bot's parts."""
    if found := shutil.which("ffmpeg"):
        return found
    try:
        import imageio_ffmpeg
        return imageio_ffmpeg.get_ffmpeg_exe()
    except (ImportError, RuntimeError):
        return None


@dataclass
class Track:
    title: str
    url: str
    duration: int = 0
    requested_by: int = 0
    info: dict | None = field(default=None, repr=False, compare=False)     # what the site said, so it isn't asked twice

    def known(self) -> dict | None:
        return self.info if self.info and time.time() - self.info.get("epoch", 0) < KNOWN_SECONDS else None


def clock(seconds: float) -> str:
    m, s = divmod(int(seconds), 60)
    h, m = divmod(m, 60)
    return f"{h}:{m:02d}:{s:02d}" if h else f"{m}:{s:02d}"


def is_link(text: str) -> bool:
    return "://" in text


def check_link(url: str) -> str:
    try:
        parts = urlparse(url)
        host = (parts.hostname or "").lower()
    except ValueError:
        host, parts = "", None
    if not parts or parts.scheme not in ("http", "https") or not any(host == s or host.endswith("." + s) for s in SITES):
        raise UserError("الروابط المدعومة: YouTube وSoundCloud.")
    return url


def is_list_link(url: str) -> bool:
    parts = urlparse(url)
    q = parse_qs(parts.query)
    return ("list" in q and "v" not in q and not (parts.hostname or "").endswith("youtu.be")) or "/sets/" in parts.path


@lru_cache(maxsize=None)
def js_runtimes() -> dict:
    """What yt-dlp solves YouTube's challenges with: Deno from requirements.txt, else Node 22+. Says once whether each runs."""
    # A host may preload its own script into every Node program this way. Deno reads it too, and its sandbox then stops.
    os.environ.pop("NODE_OPTIONS", None)
    runtimes = {"deno": {}, "node": {}}
    try:
        import deno
        runtimes["deno"] = {"path": deno.find_deno_bin()}
    except (ImportError, OSError) as e:
        log.warning("deno package: %s", e)
    for name, options in runtimes.items():
        try:
            r = subprocess.run([options.get("path") or name, "--version"], stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=30,
                               creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            log.info("%s: exit %s %s", name, r.returncode, (r.stdout or r.stderr).strip()[:200])
        except (OSError, subprocess.SubprocessError) as e:
            log.warning("%s: %s", name, e)
    return runtimes


def cache_dir() -> str | None:
    """On a host: the folder that survives a deploy, so YouTube's player isn't solved from scratch every time."""
    data = os.environ.get("DATA_DIR") or "/data"
    if os.name != "nt" and os.path.isdir(data) and os.access(data, os.W_OK):
        return os.path.join(data, "yt-dlp-cache")
    return None                                  # yt-dlp's usual place


def _extract(target: str, fetch: bool = False, known: dict | None = None, **options) -> dict:
    yt_dlp = youtube()
    opts = {"quiet": True, "no_warnings": True, "skip_download": not fetch, "logger": logging.getLogger("bot.ytdlp"),
            "js_runtimes": js_runtimes(), "cachedir": cache_dir(), **options}
    try:
        with yt_dlp.YoutubeDL(opts) as ydl:
            info = ydl.process_ie_result(ydl.sanitize_info(copy.deepcopy(known), True), download=fetch) if known else ydl.extract_info(target, download=fetch)
    except yt_dlp.utils.DownloadError as e:
        log.warning("yt-dlp: %s", e)
        if "not a bot" in str(e) or "HTTP Error 429" in str(e):
            raise UserError("YouTube رافض الجهاز اللي يشتغل عليه البوت، مو الأغنية. جرّب SoundCloud.") from e
        if "HTTP Error 403" in str(e):
            raise UserError("الموقع رفض الصوت (403). حدّث البوت وجرّب مرة ثانية.") from e
        raise UserError("ما قدرت أفتح هذي الأغنية. جرّب رابط أو اسم ثاني.") from e
    if not info:
        raise UserError("ما لقيت شي.")
    return info


def _track(info: dict) -> Track | None:
    title = (info.get("title") or "").strip()
    url = info.get("webpage_url") or info.get("url") or ""
    if not url.startswith("http") and info.get("id"):
        url = f"https://www.youtube.com/watch?v={info['id']}"
    if not url.startswith("http") or title in ("[Deleted video]", "[Private video]"):
        return None
    whole = youtube().YoutubeDL.sanitize_info(info) if info.get("formats") else None
    return Track(title or url, url, int(info.get("duration") or 0), info=whole)


def find_songs(query: str, limit: int = 100) -> list[Track]:
    """A name gives the first result, a song link that song, a playlist link its songs. Blocking."""
    query = query.strip()
    if not query:
        raise UserError("اكتب اسم الأغنية أو رابطها.")
    if not is_link(query):
        info = _extract(f"ytsearch1:{query}", extract_flat=True)
    else:
        check_link(query)
        many = is_list_link(query)
        info = _extract(query, extract_flat="in_playlist", noplaylist=not many, playlistend=limit)
    entries = info["entries"] if info.get("entries") is not None else [info]
    songs = [t for t in (_track(e) for e in entries if e) if t]
    if not songs:
        raise UserError("ما لقيت شي.")
    return songs[:limit]


class Fetch:
    """Brings a song into a file in the background, and reads it while it's still coming, so playing starts at once.

    YouTube refuses its links to any program but the one that asked for them, so FFmpeg can't open them itself.
    """

    def __init__(self, track: Track):
        self.folder = tempfile.mkdtemp(prefix="grim-music-")
        self.problem: Exception | None = None
        self._track = track
        self._file: str | None = None
        self._open = None
        self._size = 0
        self._stop = threading.Event()
        self._news = threading.Condition()
        self._done = False
        self._began, self._first = time.monotonic(), 0.0
        threading.Thread(target=self._run, daemon=True, name="fetch").start()

    def _run(self) -> None:
        options = dict(format="bestaudio/best", noplaylist=True, match_filter=_not_endless, outtmpl=os.path.join(self.folder, "song.%(ext)s"),
                       noprogress=True, nopart=True, fixup="never", retries=3, progress_hooks=[self._progress])
        try:
            known = self._track.known()
            try:
                info = _extract(self._track.url, known=known, fetch=True, **options)
            except UserError:
                if not known or self._size or self._stop.is_set():
                    raise
                info = _extract(self._track.url, fetch=True, **options)              # what was known is too old: ask again
            if not self._file and not self._stop.is_set():
                raise UserError("ما أشغّل البث المباشر ولا اللي أطول من 3 ساعات." if _not_endless(info) else "ما وصل الصوت. جرّبها مرة ثانية.")
        except Exception as e:                                                       # shown by whoever is waiting
            self.problem = e
        finally:
            now = time.monotonic()
            first = self._first or now
            log.info("وقت: تجهيز %.1f ث، تنزيل %.1f ث (%.1f MB): %s", first - self._began, now - first, self._size / 1e6, self._track.title)
            with self._news:
                self._done = True
                self._news.notify_all()

    def _progress(self, d: dict) -> None:
        if self._stop.is_set():
            raise youtube().utils.DownloadCancelled("skipped")
        self._first = self._first or time.monotonic()
        with self._news:
            self._file = d.get("filename") or self._file
            self._size = d.get("downloaded_bytes") or self._size
            self._news.notify_all()

    def start(self) -> str | None:
        """Waits until there's enough to begin. A path when the file is whole or must be; None: read it from here. Blocking."""
        with self._news:
            self._news.wait_for(lambda: self._done or self._stop.is_set() or (os.name == "nt" and self._size >= FIRST_BYTES and self._file.endswith(READ_EARLY)))
            if self.problem:
                raise self.problem
            if self._done and self._file:
                return self._file
        self._open = open(self._file, "rb") if self._file else None
        return None

    def read(self, size: int) -> bytes:
        while self._open and not self._stop.is_set():
            done = self._done                                                        # before reading, so the last part isn't missed
            try:
                data = self._open.read(size)
            except ValueError:                                                       # closed meanwhile
                break
            if data or done:
                if not data and self.problem:
                    log.warning("the rest of %s didn't come: %s", self._track.url, self.problem)
                return data
            with self._news:
                self._news.wait(0.5)
        return b""

    def close(self) -> None:
        self._stop.set()
        with self._news:
            self._news.notify_all()
        if self._open:
            self._open.close()
        threading.Thread(target=self._remove, daemon=True).start()

    def _remove(self) -> None:
        for _ in range(100):                                                         # Windows keeps a file while a program has it open
            shutil.rmtree(self.folder, ignore_errors=True)
            if not os.path.exists(self.folder):
                return
            time.sleep(0.2)


def song_source(track: Track, volume: float) -> discord.AudioSource:
    """Ready to play as soon as the song's beginning is here. Blocking."""
    check_link(track.url)
    began, fetch = time.monotonic(), Fetch(track)
    try:
        path = fetch.start()
        source = HeardSource(discord.FFmpegPCMAudio(path or fetch, executable=ffmpeg() or "ffmpeg", pipe=not path, before_options="-nostdin" if path else None, options="-vn"), volume, fetch)
    except BaseException:
        fetch.close()
        raise
    log.info("جهزت في %.1f ث: %s", time.monotonic() - began, track.title)
    return source


def _not_endless(info: dict, *, incomplete: bool = False, **_) -> str | None:
    return "endless" if info.get("is_live") or (info.get("duration") or 0) > MAX_SECONDS else None


class HeardSource(discord.PCMVolumeTransformer):
    """The song, remembering how loud it got: silence can then be told apart from sound that nobody could open."""
    loudest = 0
    frames = 0

    def __init__(self, original: discord.AudioSource, volume: float, fetch: Fetch):
        self._fetch = fetch
        super().__init__(original, volume)

    def cleanup(self) -> None:
        self._fetch.close()
        super().cleanup()

    def read(self) -> bytes:
        data = super().read()
        if data and self.frames < 500:                       # the first ten seconds are enough
            self.loudest = max(self.loudest, max(data), 1) if any(data) else self.loudest
        self.frames += bool(data)
        return data


class GuildPlayer:
    """Queue and playback of one server. Everything runs on the bot's event loop."""

    def __init__(self, on_change: Callable[[], None], on_close: Callable[[], None],
                 on_problem: Callable[[str], Awaitable[None]], make_source=song_source, idle: float = IDLE_SECONDS):
        self.queue: list[Track] = []
        self.current: Track | None = None
        self.voice: discord.VoiceClient | None = None
        self.volume = 0.5
        self.loop = False
        self._on_change, self._on_close, self._on_problem = on_change, on_close, on_problem
        self._make_source = make_source
        self._idle = idle
        self._wake = asyncio.Event()
        self._skipped = False
        self._playing = False
        self._task: asyncio.Task | None = None
        self._ready: tuple[Track, asyncio.Task] | None = None        # the song after this one, fetched ahead

    @property
    def paused(self) -> bool:
        return bool(self.voice and self.voice.is_paused())

    @property
    def sounding(self) -> bool:
        """The song itself has begun: it isn't still on its way."""
        return self._playing

    @property
    def position(self) -> float:
        """Seconds of this song that were played; each frame is 20 ms."""
        return getattr(self.voice.source, "frames", 0) * 0.02 if self._playing and self.voice and self.voice.source else 0.0

    async def connect(self, channel) -> None:
        if self.voice and self.voice.is_connected():
            return
        try:
            self.voice = await channel.connect(self_deaf=True)
        except (discord.ClientException, asyncio.TimeoutError) as e:
            log.warning("voice: %s", e)
            raise UserError("ما قدرت أدخل الروم الصوتي. تأكد من صلاحية Connect وSpeak.") from e
        if not self._task or self._task.done():
            self._task = asyncio.create_task(self._run())

    def _load(self, track: Track) -> asyncio.Task:
        return asyncio.create_task(asyncio.to_thread(self._make_source, track, self.volume))

    def _look_ahead(self) -> None:
        """Keeps the next song ready while one plays."""
        after = (self.current if self.loop else self.queue[0] if self.queue else None) if self.current and self._playing else None
        if self._ready and self._ready[0] is not after:
            self._discard(self._ready[1])
            self._ready = None
        if after and not self._ready:
            self._ready = (after, self._load(after))

    @staticmethod
    def _discard(task: asyncio.Task) -> None:
        def clean(t: asyncio.Task) -> None:
            if not t.cancelled() and not t.exception():
                t.result().cleanup()
        task.add_done_callback(clean)

    async def _take(self, track: Track) -> discord.AudioSource:
        ready, self._ready = self._ready, None
        if ready and ready[0] is not track:
            self._discard(ready[1])
            ready = None
        task = ready[1] if ready else self._load(track)
        try:
            return await asyncio.shield(task)
        except asyncio.CancelledError:                       # stopped while it was loading
            self._discard(task)
            raise

    def add(self, songs: list[Track]) -> int:
        room = MAX_QUEUE - len(self.queue)
        if room <= 0:
            raise UserError(f"الطابور ممتلئ. الحد {MAX_QUEUE} أغنية.")
        self.queue += songs[:room]
        self._wake.set()
        self._look_ahead()
        self._on_change()
        return min(len(songs), room)

    def jump(self, track: Track) -> Track:
        """Plays this song from the queue now; the ones before it stay where they were."""
        if not any(t is track for t in self.queue):
            raise UserError("هذي الأغنية خلصت أو انشالت من الطابور.")
        self.queue.remove(track)
        self.queue.insert(0, track)
        self._look_ahead()
        if self.current and self.voice:
            self._skipped = True
            self.voice.stop()
        else:
            self._wake.set()
        self._on_change()
        return track

    def skip(self) -> Track:
        if not self.current:
            raise UserError("ما فيه شي شغّال.")
        self._skipped = True
        if self.voice:
            self.voice.stop()
        return self.current

    def toggle_pause(self) -> bool:
        if not self.current or not self.voice:
            raise UserError("ما فيه شي شغّال.")
        if self.voice.is_paused():
            self.voice.resume()
        elif self.voice.is_playing():
            self.voice.pause()
        else:
            raise UserError("الأغنية لسه تجهز، ثانية وحدة.")
        self._on_change()
        return self.voice.is_paused()

    def set_volume(self, percent: int) -> None:
        self.volume = percent / 100
        source = self.voice.source if self.voice else None
        if isinstance(source, discord.PCMVolumeTransformer):
            source.volume = self.volume
        self._on_change()

    def toggle_loop(self) -> bool:
        self.loop = not self.loop
        self._look_ahead()
        self._on_change()
        return self.loop

    def shuffle(self) -> None:
        random.shuffle(self.queue)
        self._look_ahead()
        self._on_change()

    def remove(self, number: int) -> Track:
        if not 1 <= number <= len(self.queue):
            raise UserError(f"ما فيه أغنية رقم {number} في الطابور.")
        track = self.queue.pop(number - 1)
        self._look_ahead()
        self._on_change()
        return track

    def clear(self) -> None:
        """Empties the queue; the song that plays goes on."""
        self.queue.clear()
        self._look_ahead()
        self._on_change()

    async def close(self) -> None:
        """Stops, empties the queue and leaves the voice channel."""
        task, self._task = self._task, None
        if task and task is not asyncio.current_task():
            task.cancel()
        self.queue.clear()
        self.current = None
        self._look_ahead()
        voice, self.voice = self.voice, None
        self._on_close()
        self._on_change()
        if voice:
            voice.stop()
            await voice.disconnect(force=True)

    async def _run(self) -> None:
        failures = 0
        while True:
            if not (self.loop and self.current and not self._skipped):
                self.current = self.queue.pop(0) if self.queue else None
            self._skipped = False
            self._on_change()
            if self.current is None:
                self._wake.clear()
                try:
                    await asyncio.wait_for(self._wake.wait(), self._idle)
                except asyncio.TimeoutError:
                    await self.close()
                    return
                continue
            track, problem = self.current, None
            try:
                source = await self._take(track)
                if self._skipped:
                    source.cleanup()
                    continue
                if isinstance(source, discord.PCMVolumeTransformer):
                    source.volume = self.volume              # changed while the song was loading
                problem = await self._play(source)
            except UserError as e:
                problem = str(e)
            except discord.ClientException as e:             # disconnected from the channel, or FFmpeg is missing
                log.warning("play: %s", e)
                problem = "انقطع الصوت أو FFmpeg مو مثبت."
            except Exception:
                log.exception("play %s", track.url)
                problem = "صار خطأ غير متوقع. شوف نافذة البوت."
            if problem and not self._skipped:
                self._skipped = True                         # never repeat a song that can't play
                failures += 1
                await self._on_problem(f"تخطيت **{discord.utils.escape_markdown(track.title)}**: {problem}")
                if failures >= 5:
                    await self._on_problem("خمس أغاني ورا بعض ما اشتغلت، فوقفت. حدّث البوت وجرّب مرة ثانية.")
                    await self.close()
                    return
            else:
                failures = 0

    def _log_sound(self, source: discord.AudioSource) -> None:
        """One line per song in the console. Sound yes + encryption yes = the listeners can hear it."""
        connection = getattr(self.voice, "_connection", None)
        session = getattr(connection, "dave_session", None)
        log.info("فحص الصوت: صوت=%s مقاطع=%s تشفير=%s davey=%s", "نعم" if getattr(source, "loudest", 0) else "لا", getattr(source, "frames", "?"),
                 "ما يحتاج" if not getattr(connection, "dave_protocol_version", 0) else "نعم" if session and session.ready else "لا",
                 getattr(davey, "__version__", "?"))

    async def _play(self, source: discord.AudioSource) -> str | None:
        if not self.voice:
            source.cleanup()
            return "البوت مو في روم صوتي."
        loop, done = asyncio.get_running_loop(), asyncio.Event()
        error: list[Exception] = []

        def after(e: Exception | None) -> None:              # called on the audio thread
            if e:
                error.append(e)
            loop.call_soon_threadsafe(done.set)

        started = loop.time()
        self.voice.play(source, after=after)
        self._playing = True
        self._look_ahead()
        self._on_change()
        check = loop.call_later(6, self._log_sound, source)
        try:
            await done.wait()
        finally:
            self._playing = False
            check.cancel()
        if error:
            log.warning("audio: %s", error[0])
            return "الصوت وقف فجأة."
        if not self._skipped and self.current and self.current.duration > 10 and loop.time() - started < 1.5:
            return "الملف وصل بس ما فيه صوت ينقرا."            # FFmpeg ends quietly
        return None
