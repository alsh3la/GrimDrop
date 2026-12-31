"""PS Music Bot: turns a PlayStation account (PS App in a BlueStacks instance) into a music bot for a party.

    python bot.py                 start everything (player, chat commands, control panel)
    python bot.py --devices       list audio outputs (to pick the bot's cable)
    python bot.py --play "song"   quick audio test: plays one song into the cable, no chat
    python bot.py --dump          save the BlueStacks screen (psbot-screen.xml) to tune config.json › chat

Audio path: mpv → "CABLE-A Input" ═ "CABLE-A Output" → BlueStacks (bot instance) microphone → PS party.
Control: chat commands (!play …) read from the group chat over ADB, and a web panel at http://<PC>:8787 for the iPhone.
"""
from __future__ import annotations

import argparse
import json
import os
import secrets
import signal
import sys
import threading
import time
from typing import Optional

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

from player import Player, PlayerError, Track, list_audio_devices, find_mpv, search  # noqa: E402

CONFIG = os.path.join(HERE, "config.json")
DEFAULTS = {
    "audio_output": "CABLE-A Input",
    "mpv_path": "",
    "volume": 70,
    "max_queue": 50,
    "max_minutes": 15,
    "audio_filter": None,
    "panel": {"port": 8787, "token": ""},
    "telegram": {"token": "", "allowed_chats": [], "announce": True},
    "cloud": {"url": "", "agent_key": ""},
    "device": "auto",                              # launcher.py: "auto" (iPhone if it answers, else BlueStacks)
    "iphone": {"host": "", "port": 22, "timeout": 2, "tries": 2, "audio_output": ""},
    "emulator": "bluestacks",                      # launcher.py: "bluestacks", "mumu" or "none" (Grim joins the party)
    "mumu": {"path": "", "index": 0, "package": "com.scee.psxandroid", "minimize": True, "cores": 2,
             "low_priority": True, "close_on_stop": True, "boot_timeout": 150, "party_steps": []},
    "bluestacks": {                                # launcher.py: one-click start (Grim on the PC uses it too)
        "path": "", "instance": "", "package": "com.scee.psxandroid", "minimize": True,
        "cores": 2, "low_priority": True, "close_on_stop": True, "boot_timeout": 150,
        "party_steps": [],                         # texts to tap in PS App to join the party, e.g. ["Party", "My group", "Join"]
    },      # set by cloud\\deploy.bat: the Worker runs the bot, this PC plays
    "chat": {
        "enabled": True,
        "adb_path": "",
        "serial": "127.0.0.1:5555",
        "prefix": "!",
        "poll_seconds": 2.0,
        "replies": True,
        "announce": True,
        "cooldown_seconds": 2,
        "input_id": "",
        "send_id": "",
        "send_words": ["send", "إرسال", "ارسال"],
        "ignore_ids": [],
        "top_margin": 0,
    },
}

HELP = ("♪ Commands: !play <song or link> · !skip · !pause · !resume · !stop · !queue · !np · "
        "!vol <0-130> · !remove <#> · !shuffle · !loop · !help")


def log(msg: str) -> None:
    print(time.strftime("%H:%M:%S"), msg, flush=True)


def load_config() -> dict:
    cfg = json.loads(json.dumps(DEFAULTS))
    if os.path.isfile(CONFIG):
        with open(CONFIG, encoding="utf-8") as f:
            user = json.load(f)
        for k, v in user.items():
            if isinstance(v, dict) and isinstance(cfg.get(k), dict):
                cfg[k].update(v)
            else:
                cfg[k] = v
    if not cfg["panel"].get("token"):
        cfg["panel"]["token"] = secrets.token_urlsafe(9)
        save_config(cfg)
    return cfg


def save_config(cfg: dict) -> None:
    out = json.loads(json.dumps(cfg))
    saved = out.pop("_runtime_overrides", None)   # launcher.py's per-run changes (iPhone / MuMu) never reach the file
    for path, value in (saved or {}).items():     # {"chat.serial": original, ...}
        node = out
        *parents, key = path.split(".")
        for k in parents:
            node = node.setdefault(k, {})
        node[key] = value
    with open(CONFIG, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=2)
    write_grim_link(cfg)


def write_grim_link(cfg: dict) -> None:
    """%LOCALAPPDATA%\\Grim\\musicbot.json: lets Grim (the PC app) show friends' requests and start/stop the bot."""
    base = os.environ.get("LOCALAPPDATA")
    if not base:
        return
    try:
        os.makedirs(os.path.join(base, "Grim"), exist_ok=True)
        with open(os.path.join(base, "Grim", "musicbot.json"), "w", encoding="utf-8") as f:
            json.dump({"folder": HERE, "cloud_url": cfg.get("cloud", {}).get("url", ""),
                       "token": cfg.get("panel", {}).get("token", "")}, f, indent=2)
    except OSError:
        pass


class Bot:
    def __init__(self, cfg: dict, with_chat: bool = True):
        self.cfg = cfg
        self.stopping = False
        self.chat = None
        self._last_command = 0.0
        self.history: list[str] = []
        kwargs = {}
        if cfg.get("audio_filter") is not None:
            kwargs["audio_filter"] = cfg["audio_filter"]
        self.player = Player(cfg["audio_output"], cfg.get("mpv_path", ""), cfg.get("volume", 70),
                             max_queue=cfg.get("max_queue", 50), on_track=self._announce, log=log, **kwargs)
        if with_chat and cfg["chat"].get("enabled", True):
            from chat import ChatBridge
            self.chat = ChatBridge(cfg["chat"], self.command, log)
        self.telegram = None
        if with_chat and cfg.get("telegram", {}).get("token"):
            from telegram_bot import TelegramBot
            self.telegram = TelegramBot(self, cfg["telegram"], lambda: save_config(self.cfg), log)

    # ---- commands (chat and panel share these) -----------------------------------------------------------

    def command(self, text: str, source: str = "chat") -> str:
        """Runs one command; returns the reply (also posted in the chat when it came from there)."""
        prefix = self.cfg["chat"].get("prefix", "!")
        body = text[len(prefix):].strip() if text.startswith(prefix) else text.strip()
        name, _, arg = body.partition(" ")
        name, arg = name.lower(), arg.strip()

        if source == "chat":
            now = time.time()
            if now - self._last_command < float(self.cfg["chat"].get("cooldown_seconds", 2)) and name in ("play", "p"):
                return ""
            self._last_command = now

        try:
            reply = self._run(name, arg)
        except PlayerError as e:
            reply = f"⚠ {e}"
        except Exception as e:
            log(f"command {body!r} failed: {e}")
            reply = "⚠ Something went wrong."
        self.history = (self.history + [f"{source}: {text} → {reply}"])[-50:]
        if source == "chat" and self.chat and reply:
            self.chat.reply(reply)
        return reply

    def _run(self, name: str, arg: str) -> str:
        p = self.player
        if name in ("play", "p", "add", "playnext", "pn"):
            if not arg:
                return "♪ Usage: !play <song or link>"
            track = search(arg)
            limit = int(self.cfg.get("max_minutes", 15)) * 60
            if limit and track.duration > limit:
                return f"⚠ Too long ({track.duration // 60} min). Limit: {limit // 60} min."
            pos = p.add(track, front=name in ("playnext", "pn"))
            return "" if pos == 0 and self.cfg["chat"].get("announce", True) else f"♪ Added #{pos}: {track.label()}"
        if name in ("skip", "s", "next"):
            t = p.skip()
            return f"⏭ Skipped {t.title}" if t else "♪ Nothing is playing."
        if name == "pause":
            p.pause(True)
            return "⏸ Paused"
        if name in ("resume", "unpause"):
            p.pause(False)
            return "▶ Resumed"
        if name in ("stop", "leave"):
            p.stop()
            return "⏹ Stopped and cleared the queue."
        if name in ("np", "now"):
            return f"▶ {p.current.label()}" if p.current else "♪ Nothing is playing."
        if name in ("queue", "q"):
            if not p.queue:
                return "♪ The queue is empty." if not p.current else f"▶ {p.current.title} · queue empty"
            items = " · ".join(f"{i}. {t.title[:40]}" for i, t in enumerate(p.queue[:8], 1))
            more = f" (+{len(p.queue) - 8})" if len(p.queue) > 8 else ""
            return f"♪ {items}{more}"
        if name in ("vol", "volume", "v"):
            if not arg:
                return f"🔊 {p.volume}"
            return f"🔊 {p.set_volume(int(arg))}"
        if name in ("remove", "rm"):
            t = p.remove(int(arg))
            return f"✖ Removed {t.title}"
        if name == "shuffle":
            p.shuffle()
            return "🔀 Shuffled"
        if name == "loop":
            p.loop = not p.loop
            return "🔁 Loop on" if p.loop else "➡ Loop off"
        if name == "clear":
            p.clear()
            return "♪ Queue cleared"
        if name in ("help", "h", "commands"):
            return HELP
        return ""                       # unknown: stay quiet

    def _announce(self, track: Track) -> None:
        if self.chat and self.cfg["chat"].get("announce", True):
            self.chat.reply(f"▶ Now playing: {track.label()}")
        if self.telegram:
            self.telegram.announce(track)

    # ---- run ---------------------------------------------------------------------------------------------

    def run(self) -> None:
        from web import serve
        panel = self.cfg["panel"]
        threading.Thread(target=serve, args=(self, int(panel.get("port", 8787)), panel["token"], log),
                         name="psbot-panel", daemon=True).start()
        if self.chat:
            threading.Thread(target=self.chat.run_forever, args=(lambda: self.stopping,),
                             name="psbot-chat", daemon=True).start()
        if self.telegram:
            threading.Thread(target=self.telegram.run_forever, args=(lambda: self.stopping,),
                             name="psbot-telegram", daemon=True).start()
        log(f"Audio → {self.cfg['audio_output']}  ({self.player.device})")
        log(f"Panel → http://{lan_ip()}:{panel.get('port', 8787)}/?t={panel['token']}")
        log("Ready. Ctrl+C to quit.")
        try:
            while not self.stopping:
                time.sleep(0.5)
        except KeyboardInterrupt:
            pass
        self.shutdown()

    def shutdown(self) -> None:
        self.stopping = True
        self.player.shutdown()


def lan_ip() -> str:
    import socket
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.connect(("192.168.0.1", 9))
            return s.getsockname()[0]
    except OSError:
        return "127.0.0.1"


def main(argv: Optional[list[str]] = None, cfg: Optional[dict] = None) -> int:
    ap = argparse.ArgumentParser(description="PS Music Bot")
    ap.add_argument("--devices", action="store_true", help="list audio outputs")
    ap.add_argument("--play", metavar="SONG", help="play one song into the cable (audio test)")
    ap.add_argument("--dump", action="store_true", help="save the BlueStacks screen to psbot-screen.xml")
    ap.add_argument("--no-chat", action="store_true", help="panel only, don't read the chat")
    ap.add_argument("--telegram", metavar="TOKEN", help="save the Telegram bot token (from @BotFather) and exit")
    args = ap.parse_args(argv)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    cfg = cfg or load_config()

    if args.telegram:
        cfg.setdefault("telegram", {})["token"] = args.telegram.strip()
        save_config(cfg)
        print(f"✔ Telegram token saved. Start the bot, add it to your group and send: /claim {cfg['panel']['token']}")
        return 0

    if args.devices:
        try:
            devices = list_audio_devices(find_mpv(cfg.get("mpv_path", "")))
        except PlayerError as e:
            print(f"✖ {e}")
            return 1
        for dev_id, name in devices:
            mark = "  ◀ bot" if cfg["audio_output"].lower() in name.lower() else ""
            print(f"{name}   [{dev_id}]{mark}")
        return 0

    if args.dump:
        from chat import Adb, parse_screen
        adb = Adb(cfg["chat"].get("adb_path", ""), cfg["chat"].get("serial", "127.0.0.1:5555"), log)
        adb.connect()
        xml = adb.screen()
        path = os.path.join(HERE, "psbot-screen.xml")
        with open(path, "w", encoding="utf-8") as f:
            f.write(xml)
        nodes = parse_screen(xml)
        print(f"Saved {path} ({len(nodes)} nodes). Texts on screen:")
        for n in nodes:
            if n.text or n.desc or "EditText" in n.cls:
                print(f"  y={n.y1:4d} {n.cls.split('.')[-1]:14s} id={n.rid.split('/')[-1]:24s} "
                      f"{'[click] ' if n.clickable else ''}{(n.text or n.desc)[:60]}")
        return 0

    if cfg.get("cloud", {}).get("url") and not args.play:
        from agent import CloudAgent
        try:
            agent = CloudAgent(cfg, log)
        except (PlayerError, RuntimeError) as e:
            print(f"✖ {e}")
            return 1
        agent.run()
        return 0

    try:
        bot = Bot(cfg, with_chat=not (args.no_chat or args.play))
    except (PlayerError, RuntimeError) as e:
        print(f"✖ {e}")
        return 1
    signal.signal(signal.SIGINT, lambda *_: setattr(bot, "stopping", True))

    if args.play:
        print(bot.command(f"!play {args.play}", source="panel") or f"▶ {args.play}")
        while (bot.player.current or bot.player.queue) and not bot.stopping:
            time.sleep(0.5)
        bot.shutdown()
        return 0

    bot.run()
    return 0


if __name__ == "__main__":
    sys.exit(main())
