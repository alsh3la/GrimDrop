"""Reads the PlayStation App group chat inside BlueStacks and types replies, over ADB.

How it reads: `uiautomator dump` of the open chat screen, every couple of seconds. Every text on screen that
starts with the command prefix ("!") is a command. New commands are the ones below the last screen's commands
(matched by overlap, so the same "!skip" sent twice still counts twice).

How it replies: ADBKeyBoard (an Android keyboard app installed in BlueStacks by setup.ps1) types any text,
Arabic included; plain `input text` is the fallback (ASCII only). Then it taps Send (or presses Enter).

The chat screen of the bot's group must stay open in that BlueStacks instance.
Layout details differ between PS App versions, so the few things it looks for are in config.json › chat.
`python bot.py --dump` saves the current screen (psbot-screen.xml) to tune them.
"""
from __future__ import annotations

import base64
import os
import re
import shutil
import subprocess
import time
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from typing import Callable, Optional

BOUNDS = re.compile(r"\[(-?\d+),(-?\d+)\]\[(-?\d+),(-?\d+)\]")
ADB_KEYBOARD = "com.android.adbkeyboard/.AdbIME"


@dataclass
class Node:
    text: str
    desc: str
    rid: str
    cls: str
    x1: int
    y1: int
    x2: int
    y2: int
    clickable: bool

    @property
    def center(self) -> tuple[int, int]:
        return (self.x1 + self.x2) // 2, (self.y1 + self.y2) // 2


def parse_screen(xml: str) -> list[Node]:
    """All nodes of a uiautomator dump, top to bottom."""
    try:
        root = ET.fromstring(xml)
    except ET.ParseError:
        return []
    nodes = []
    for el in root.iter("node"):
        m = BOUNDS.match(el.get("bounds", ""))
        if not m:
            continue
        x1, y1, x2, y2 = map(int, m.groups())
        nodes.append(Node(text=el.get("text", "") or "", desc=el.get("content-desc", "") or "",
                          rid=el.get("resource-id", "") or "", cls=el.get("class", "") or "",
                          x1=x1, y1=y1, x2=x2, y2=y2, clickable=el.get("clickable") == "true"))
    return nodes


def visible_commands(nodes: list[Node], prefix: str, top: int = 0, bottom: int = 10**6,
                     ignore_ids: tuple[str, ...] = ()) -> list[str]:
    """Command texts in the message list, in screen order. Skips the input box."""
    out = []
    for n in sorted(nodes, key=lambda n: (n.y1, n.x1)):
        t = n.text.strip()
        if not t.startswith(prefix) or len(t) <= len(prefix):
            continue
        if "EditText" in n.cls or any(i and i in n.rid for i in ignore_ids):
            continue
        if not (top <= n.y1 and n.y2 <= bottom):
            continue
        out.append(t)
    return out


def new_items(previous: list[str], current: list[str]) -> list[str]:
    """Items appended at the bottom of `current` since `previous` (the list scrolls up as messages arrive).

    Finds the longest suffix of `previous` that is a prefix of `current`; everything after it is new.
    With no overlap at all (a burst bigger than the screen), everything visible is new.
    """
    for size in range(min(len(previous), len(current)), 0, -1):
        if previous[-size:] == current[:size]:
            return current[size:]
    # The whole previous screen scrolled away, or nothing was there before.
    return current


class Adb:
    def __init__(self, adb_path: str, serial: str, log: Callable[[str], None] = print):
        self.path = find_adb(adb_path)
        self.serial = serial
        self.log = log

    def run(self, *args: str, timeout: float = 15, binary: bool = False):
        flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
        res = subprocess.run([self.path, "-s", self.serial, *args], capture_output=True, timeout=timeout,
                             creationflags=flags)
        if binary:
            return res.stdout
        return res.stdout.decode("utf-8", "replace") + res.stderr.decode("utf-8", "replace")

    def shell(self, command: str, timeout: float = 15) -> str:
        return self.run("shell", command, timeout=timeout)

    def connect(self) -> bool:
        flags = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
        out = subprocess.run([self.path, "connect", self.serial], capture_output=True, text=True,
                             timeout=15, creationflags=flags).stdout
        ok = "connected" in out and "cannot" not in out
        if not ok:
            self.log(f"adb connect {self.serial}: {out.strip()}")
        return ok

    def screen(self) -> str:
        # exec-out keeps it to one round trip; /sdcard works on every BlueStacks image.
        self.shell("uiautomator dump /sdcard/psbot.xml", timeout=20)
        return self.run("exec-out", "cat /sdcard/psbot.xml", binary=True).decode("utf-8", "replace")

    def tap(self, x: int, y: int) -> None:
        self.shell(f"input tap {x} {y}")


def find_adb(configured: str = "") -> str:
    for candidate in (configured,
                      r"C:\Program Files\BlueStacks_nxt\HD-Adb.exe",
                      r"C:\Program Files\BlueStacks\HD-Adb.exe",
                      shutil.which("adb") or ""):
        if candidate and os.path.isfile(candidate):
            return candidate
    raise RuntimeError("adb not found: set chat.adb_path in config.json (BlueStacks ships HD-Adb.exe).")


class ChatBridge:
    """Polls the chat, hands commands to `on_command(text)`, and sends replies."""

    def __init__(self, cfg: dict, on_command: Callable[[str], None], log: Callable[[str], None] = print):
        self.cfg = cfg
        self.prefix = cfg.get("prefix", "!")
        self.interval = float(cfg.get("poll_seconds", 2.0))
        self.on_command = on_command
        self.log = log
        self.adb = Adb(cfg.get("adb_path", ""), cfg.get("serial", "127.0.0.1:5555"), log)
        self._seen: list[str] = []
        self._primed = False
        self._outbox: list[str] = []
        self._last_reply = ""
        self._ime_ready = False
        self.connected = False
        self.last_error = ""

    # ---- loop --------------------------------------------------------------------------------------------

    def run_forever(self, stop: Callable[[], bool]) -> None:
        while not stop():
            try:
                if not self.connected:
                    self.connected = self.adb.connect()
                    self._primed = False
                    if self.connected:
                        self._ime_ready = self._setup_keyboard()
                        self.log(f"Chat: connected to BlueStacks ({self.adb.serial})")
                if self.connected:
                    self.poll_once()
                    self.flush_replies()
                    self.last_error = ""
            except subprocess.TimeoutExpired:
                self.last_error = "BlueStacks didn't answer (adb timeout)."
                self.connected = False
            except Exception as e:  # keep the music going whatever the chat does
                self.last_error = str(e)
                self.log(f"Chat error: {e}")
                self.connected = False
                time.sleep(3)
            time.sleep(self.interval)

    def poll_once(self) -> None:
        nodes = parse_screen(self.adb.screen())
        if not nodes:
            return
        top, bottom = self._message_area(nodes)
        current = visible_commands(nodes, self.prefix, top, bottom, tuple(self.cfg.get("ignore_ids", [])))
        # First look after (re)connecting: what's on screen is history, don't replay it.
        fresh = new_items(self._seen, current) if self._primed else []
        self._primed = True
        if current or not self._seen:
            self._seen = current
        for text in fresh:
            self.log(f"Chat ⟵ {text}")
            self.on_command(text)

    def reply(self, text: str) -> None:
        """Queued; sent after the next poll so typing never races the reading."""
        last = self._outbox[-1] if self._outbox else self._last_reply
        if self.cfg.get("replies", True) and text and text[:300] != last:
            self._outbox.append(text[:300])

    def flush_replies(self) -> None:
        while self._outbox:
            text = self._outbox.pop(0)
            self._send(text)
            self._last_reply = text

    # ---- screen layout -----------------------------------------------------------------------------------

    def _input_box(self, nodes: list[Node]) -> Optional[Node]:
        rid = self.cfg.get("input_id", "")
        boxes = [n for n in nodes if (rid and rid in n.rid) or (not rid and "EditText" in n.cls)]
        return max(boxes, key=lambda n: n.y1) if boxes else None

    def _send_button(self, nodes: list[Node], box: Node) -> Optional[Node]:
        rid = self.cfg.get("send_id", "")
        words = [w.lower() for w in self.cfg.get("send_words", ["send", "إرسال", "ارسال"])]
        for n in nodes:
            if rid and rid in n.rid:
                return n
            label = (n.desc or n.text).lower()
            if not rid and n.clickable and any(w in label for w in words):
                return n
        # Nearest clickable thing to the right of the input box, on the same row.
        right = [n for n in nodes if n.clickable and n.x1 >= box.x2 - 10 and n.y1 < box.y2 and n.y2 > box.y1]
        return min(right, key=lambda n: n.x1) if right else None

    def _message_area(self, nodes: list[Node]) -> tuple[int, int]:
        """Between the top bar and the input box."""
        box = self._input_box(nodes)
        bottom = box.y1 if box else 10**6
        top = int(self.cfg.get("top_margin", 0))
        return top, bottom

    # ---- typing ------------------------------------------------------------------------------------------

    def _setup_keyboard(self) -> bool:
        """Selects ADBKeyBoard if it's installed (needed for Arabic / emoji replies)."""
        out = self.adb.shell("ime list -s")
        if ADB_KEYBOARD.split("/")[0] not in out:
            self.log("Chat: ADBKeyBoard isn't installed: replies limited to English letters. Run setup.ps1.")
            return False
        self.adb.shell(f"ime enable {ADB_KEYBOARD}")
        self.adb.shell(f"ime set {ADB_KEYBOARD}")
        return True

    def _send(self, text: str) -> None:
        nodes = parse_screen(self.adb.screen())
        box = self._input_box(nodes)
        if not box:
            self.log("Chat: no message box on screen (is the group chat open?)")
            return
        self.adb.tap(*box.center)
        time.sleep(0.3)
        if self._ime_ready:
            b64 = base64.b64encode(text.encode("utf-8")).decode()
            self.adb.shell(f"am broadcast -a ADB_INPUT_B64 --es msg {b64}")
        else:
            ascii_text = text.encode("ascii", "ignore").decode()
            escaped = re.sub(r"([\\\"'`$&|;<>()\[\]{}*?#~!])", r"\\\1", ascii_text).replace(" ", "%s")
            self.adb.shell(f"input text \"{escaped}\"")
        time.sleep(0.4)
        nodes = parse_screen(self.adb.screen())
        box = self._input_box(nodes) or box
        button = self._send_button(nodes, box)
        if button:
            self.adb.tap(*button.center)
        else:
            self.adb.shell("input keyevent 66")
        self.log(f"Chat ⟶ {text}")
