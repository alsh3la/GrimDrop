"""Keeps yt-dlp current: YouTube changes often, and an old yt-dlp is the usual reason songs stop playing.

launcher.py calls refresh() before anything imports yt_dlp (at most once a day); the agent forces it when songs keep failing.
"""
from __future__ import annotations

import importlib
import importlib.metadata
import os
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
STAMP = os.path.join(HERE, "ytdlp_checked.txt")
DAY = 24 * 3600


def version() -> str:
    importlib.invalidate_caches()
    try:
        return importlib.metadata.version("yt-dlp")
    except importlib.metadata.PackageNotFoundError:
        return ""


def due(now: float | None = None) -> bool:
    try:
        return (now or time.time()) - os.path.getmtime(STAMP) >= DAY
    except OSError:
        return True


def refresh(force: bool = False, timeout: float = 120) -> dict:
    """{version, before, checked, error}. Never raises: an old yt-dlp is better than no bot."""
    before = version()
    result = {"version": before, "before": before, "checked": False, "error": ""}
    if not force and not due():
        return result
    try:
        r = subprocess.run([sys.executable, "-m", "pip", "install", "--upgrade", "--quiet", "--disable-pip-version-check", "yt-dlp"],
                           capture_output=True, timeout=timeout,
                           creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0)
        if r.returncode:
            lines = r.stderr.decode("utf-8", "replace").strip().splitlines()
            result["error"] = lines[-1][:200] if lines else f"pip exited with {r.returncode}"
        else:
            with open(STAMP, "w", encoding="utf-8") as f:
                f.write(time.strftime("%Y-%m-%d %H:%M:%S"))
    except (OSError, subprocess.SubprocessError) as e:
        result["error"] = str(e)[:200]
    result["checked"] = True
    result["version"] = version()
    return result
