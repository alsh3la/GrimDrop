"""One-click start for the PS Music Bot (run.bat, or "Start music bot" in Grim).

  0. emulator: "none" (Grim joins the party itself), "bluestacks" (default) or "mumu" (MuMu Player via MuMuManager.exe, instance mumu.index; its ADB port
     is read from MuMu, so chat.serial doesn't need changing).
  0. Picks the device (config.json › device): "auto" uses the iPhone (iphone.host) if it answers on the network,
     otherwise BlueStacks. On the iPhone, BlueStacks isn't started at all and the music goes to iphone.audio_output.

  1. Starts the bot's BlueStacks instance if it isn't running (found from the ADB port in config.json › chat.serial).
  2. Waits for Android, opens the PlayStation App, and (if config.json › bluestacks.party_steps is set) taps through
     to the party.
  3. Keeps BlueStacks light: minimized, below-normal priority, pinned to the last 2 CPU cores (so games keep the rest).
  4. Runs the cloud agent (or the local bot). When it stops — Ctrl+C, "Turn the bot off" in the panel, or Grim —
     it closes that BlueStacks instance again (bluestacks.close_on_stop).
"""
from __future__ import annotations

import ctypes
import os
import re
import socket
import subprocess
import sys
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

import ytdlp_update  # noqa: E402

FROM_GRIM = os.environ.get("GRIM_BOT") == "1"


def health(name: str, state: str, text: str) -> None:
    """One line of the checks on Grim's Music Bot page. state: ok, warn, bad or unknown. Only Grim gets these."""
    if FROM_GRIM:
        import json
        print("@health " + json.dumps({"name": name, "state": state, "text": text}, ensure_ascii=False), flush=True)


def refresh_ytdlp() -> None:
    if ytdlp_update.due():
        print(time.strftime("%H:%M:%S"), "Checking for a newer yt-dlp…", flush=True)
    r = ytdlp_update.refresh()
    if r["error"]:
        print(time.strftime("%H:%M:%S"), f"yt-dlp update skipped: {r['error']}", flush=True)
    elif r["version"] != r["before"]:
        print(time.strftime("%H:%M:%S"), f"yt-dlp updated: {r['before']} → {r['version']}", flush=True)
    health("ytdlp", "warn" if r["error"] else "ok" if r["version"] else "bad", r["version"] or "Not installed: run setup.bat")


if __name__ == "__main__":
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    refresh_ytdlp()              # before `import bot`: player.py imports yt_dlp

import bot  # noqa: E402
from chat import Adb, parse_screen  # noqa: E402

IS_WINDOWS = os.name == "nt"
CONF_PATHS = [r"C:\ProgramData\BlueStacks_nxt\bluestacks.conf", r"C:\ProgramData\BlueStacks\bluestacks.conf"]
PLAYER_PATHS = [r"C:\Program Files\BlueStacks_nxt\HD-Player.exe", r"C:\Program Files\BlueStacks\HD-Player.exe"]


def log(msg: str) -> None:
    bot.log(msg)


def find_player(configured: str) -> str:
    for p in [configured, *PLAYER_PATHS]:
        if p and os.path.isfile(p):
            return p
    raise RuntimeError("HD-Player.exe not found: set bluestacks.path in config.json.")


def instance_for_port(port: str) -> str:
    """bluestacks.conf has lines like  bst.instance.Pie64_1.status.adb_port="5565"."""
    for path in CONF_PATHS:
        if not os.path.isfile(path):
            continue
        with open(path, encoding="utf-8", errors="replace") as f:
            for line in f:
                m = re.match(r'bst\.instance\.([^.]+)\.status\.adb_port="(\d+)"', line.strip())
                if m and m.group(2) == port:
                    return m.group(1)
    return ""


def player_pids(instance: str) -> list[int]:
    try:
        import psutil
    except ImportError:
        return []
    pids = []
    for p in psutil.process_iter(["name", "cmdline"]):
        try:
            if (p.info["name"] or "").lower() == "hd-player.exe" and instance in " ".join(p.info["cmdline"] or []):
                pids.append(p.pid)
        except Exception:
            continue
    return pids


def lighten(pids: list[int], cores: int, low_priority: bool) -> None:
    """Below-normal priority and the last `cores` CPUs, so a game keeps the rest."""
    try:
        import psutil
    except ImportError:
        log("psutil missing: run setup.bat again to keep BlueStacks light.")
        return
    total = psutil.cpu_count() or 1
    keep = list(range(max(0, total - cores), total)) if cores and cores < total else None
    for pid in pids:
        try:
            p = psutil.Process(pid)
            procs = [p, *p.children(recursive=True)]
            for q in procs:
                if low_priority and IS_WINDOWS:
                    q.nice(psutil.BELOW_NORMAL_PRIORITY_CLASS)
                if keep:
                    q.cpu_affinity(keep)
        except Exception as e:
            log(f"Couldn't adjust the emulator ({pid}): {e}")
    if pids:
        log(f"Emulator kept light: {'below-normal priority, ' if low_priority else ''}"
            f"{f'CPUs {keep[0]}-{keep[-1]}' if keep else 'all CPUs'}")


def windows_of(pids: list[int]) -> list[int]:
    if not IS_WINDOWS or not pids:
        return []
    user32 = ctypes.windll.user32
    found: list[int] = []
    proto = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)

    def cb(hwnd, _):
        pid = ctypes.c_ulong()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value in pids and user32.IsWindowVisible(hwnd):
            found.append(hwnd)
        return True

    user32.EnumWindows(proto(cb), 0)
    return found


def minimize(pids: list[int]) -> None:
    for hwnd in windows_of(pids):
        ctypes.windll.user32.ShowWindow(hwnd, 6)            # SW_MINIMIZE


def close_instance(pids: list[int]) -> None:
    for hwnd in windows_of(pids):
        ctypes.windll.user32.PostMessageW(hwnd, 0x0010, 0, 0)   # WM_CLOSE
    time.sleep(8)
    try:
        import psutil
        for pid in pids:
            if psutil.pid_exists(pid):
                psutil.Process(pid).terminate()
    except Exception:
        pass


def wait_for_android(adb: Adb, timeout: int) -> bool:
    end = time.time() + timeout
    while time.time() < end:
        try:
            if adb.connect() and adb.shell("getprop sys.boot_completed", timeout=10).strip().endswith("1"):
                return True
        except Exception:
            pass
        time.sleep(3)
    return False


def tap_text(adb: Adb, label: str, timeout: float = 15) -> bool:
    """Taps the first element whose text or description contains `label` (case-insensitive)."""
    end = time.time() + timeout
    want = label.lower()
    while time.time() < end:
        nodes = parse_screen(adb.screen())
        hits = [n for n in nodes if want in (n.text or "").lower() or want in (n.desc or "").lower()]
        if hits:
            adb.tap(*hits[0].center)
            return True
        time.sleep(1.5)
    return False


def reachable(host: str, port: int, timeout: float) -> bool:
    """True when the iPhone answers: a TCP connect to port (22 = OpenSSH on a jailbroken iPhone), else a ping."""
    if not host:
        return False
    if port:
        try:
            with socket.create_connection((host, port), timeout=timeout):
                return True
        except OSError:
            pass
    flag, wait = ("-n", ["-w", str(int(timeout * 1000))]) if IS_WINDOWS else ("-c", ["-W", str(max(1, int(timeout)))])
    try:
        r = subprocess.run(["ping", flag, "1", *wait, host], capture_output=True, timeout=timeout + 3,
                           creationflags=subprocess.CREATE_NO_WINDOW if IS_WINDOWS else 0)
        return r.returncode == 0 and b"unreachable" not in r.stdout.lower()
    except (OSError, subprocess.SubprocessError):
        return False


def pick_device(cfg: dict) -> str:
    """device: "auto" (iPhone if it answers, else BlueStacks), "iphone" or "bluestacks"."""
    mode = str(cfg.get("device", "auto")).lower()
    ip = cfg.get("iphone", {})
    if mode == "bluestacks":
        return "bluestacks"
    if mode == "iphone":
        return "iphone"
    if not ip.get("host"):
        return "bluestacks"
    tries = max(1, int(ip.get("tries", 2)))
    for i in range(tries):
        if reachable(ip["host"], int(ip.get("port", 22)), float(ip.get("timeout", 2))):
            return "iphone"
        if i + 1 < tries:
            time.sleep(1)
    log(f"iPhone ({ip['host']}) didn't answer: using the emulator.")
    return "bluestacks"


def override(cfg: dict, path: str) -> None:
    """Remember the value in config.json before changing it for this run only (bot.save_config puts it back)."""
    saved = cfg.setdefault("_runtime_overrides", {})
    if path in saved:
        return
    node = cfg
    *parents, key = path.split(".")
    for k in parents:
        node = node.get(k, {})
    saved[path] = node.get(key)


def use_iphone(cfg: dict) -> None:
    """The iPhone holds the party; the PC only plays the music into the cable going to its mic."""
    ip = cfg.get("iphone", {})
    override(cfg, "audio_output")
    override(cfg, "chat.enabled")
    if ip.get("audio_output"):
        cfg["audio_output"] = ip["audio_output"]
    cfg["chat"]["enabled"] = False      # PlayStation-chat !commands need Android (ADB); Telegram/panel/Grim still work
    log(f"Using the iPhone ({ip.get('host') or 'no host set'}): open the PlayStation App on it and join the party.")


def no_emulator(cfg: dict) -> None:
    """Grim itself is in the party (Party\\PartyBot.cs) and sends it what comes out of the cable. This PC runs only the player."""
    override(cfg, "chat.enabled")
    cfg["chat"]["enabled"] = False      # PlayStation-chat !commands need Android (ADB); Telegram/panel/Grim still work
    if FROM_GRIM:
        log("No emulator: Grim joins the party itself.")
        print(f"@party {cfg['audio_output']}", flush=True)
    else:
        log("No emulator: only Grim can join the party. Start the bot from Grim.")


def open_ps_app(adb: Adb, opts: dict, hide, name: str, launched=False) -> None:
    """Opens the PlayStation App and taps through party_steps (both emulators)."""
    package = opts.get("package", "com.scee.psxandroid")
    if not launched:
        adb.shell(f"monkey -p {package} -c android.intent.category.LAUNCHER 1")
    log("PlayStation App opened")
    if opts.get("minimize", True):
        time.sleep(2)
        hide()
    steps = opts.get("party_steps") or []
    if steps:
        time.sleep(6)
        for label in steps:
            if tap_text(adb, label):
                log(f"Tapped “{label}”")
                time.sleep(2.5)
            else:
                log(f"Couldn't find “{label}” on screen: join the party by hand (or fix {name}.party_steps).")
                break


# ------------------------------------------------------------------ MuMu Player (MuMuManager.exe command line)

MUMU_DIRS = [r"C:\Program Files\Netease\MuMuPlayer\nx_main", r"C:\Program Files\Netease\MuMuPlayer-12.0\shell",
             r"C:\Program Files\Netease\MuMu Player 12\shell", r"C:\Program Files\Netease\MuMuPlayer\shell"]


def find_mumu(configured: str) -> str:
    for p in [configured, *(os.path.join(d, "MuMuManager.exe") for d in MUMU_DIRS)]:
        if p and os.path.isfile(p):
            return p
    raise RuntimeError("MuMuManager.exe not found: set mumu.path in config.json "
                       r"(usually C:\Program Files\Netease\MuMuPlayer\nx_main\MuMuManager.exe).")


def mumu(manager: str, *args: str, timeout: float = 60) -> str:
    r = subprocess.run([manager, *args], capture_output=True, timeout=timeout,
                       creationflags=subprocess.CREATE_NO_WINDOW if IS_WINDOWS else 0)
    return (r.stdout or b"").decode("utf-8", "replace") + (r.stderr or b"").decode("utf-8", "replace")


def mumu_info(manager: str, index: int) -> dict:
    """`MuMuManager info -v N` prints JSON: adb_host_ip, adb_port, is_process_started, is_android_started, pid, headless_pid…"""
    import json
    out = mumu(manager, "info", "-v", str(index), timeout=20)
    start, end = out.find("{"), out.rfind("}")
    try:
        data = json.loads(out[start:end + 1]) if start >= 0 else {}
    except ValueError:
        data = {}
    if str(index) in data and isinstance(data[str(index)], dict):      # some versions nest by index
        data = data[str(index)]
    return data


def mumu_pids(info: dict) -> list[int]:
    pids = []
    for k in ("headless_pid", "pid"):
        try:
            v = int(info.get(k) or 0)
            if v > 0:
                pids.append(v)
        except (TypeError, ValueError):
            pass
    return pids


def start_mumu(cfg: dict):
    """Brings up the bot's MuMu instance (mumu.index) with the PlayStation App. Returns a cleanup function, or None."""
    mm = cfg.get("mumu", {})
    index = int(mm.get("index", 0))
    manager = find_mumu(mm.get("path", ""))
    info = mumu_info(manager, index)
    started_here = False
    if not info.get("is_process_started"):
        log(f"Starting MuMu (instance {index})…")
        mumu(manager, "control", "-v", str(index), "launch")
        started_here = True

    log("Waiting for Android…")
    end = time.time() + int(mm.get("boot_timeout", 150))
    while time.time() < end:
        info = mumu_info(manager, index)
        if info.get("is_android_started") and info.get("adb_port"):
            break
        time.sleep(3)
    else:
        log("MuMu didn't finish starting. Check that instance mumu.index exists in MuMu Multi-instance.")
        return None

    serial = f"{info.get('adb_host_ip') or '127.0.0.1'}:{info['adb_port']}"
    adb_path = cfg["chat"].get("adb_path", "")
    if not adb_path:
        here = os.path.dirname(manager)
        for cand in (os.path.join(here, "adb.exe"), os.path.join(here, "..", "shell", "adb.exe")):
            if os.path.isfile(cand):
                adb_path = os.path.abspath(cand)
                break
    override(cfg, "chat.serial")
    override(cfg, "chat.adb_path")
    cfg["chat"]["serial"], cfg["chat"]["adb_path"] = serial, adb_path      # the PS-chat bridge uses MuMu's ADB this run
    adb = Adb(adb_path, serial, log)
    if not wait_for_android(adb, 60):
        log(f"Couldn't reach MuMu over ADB ({serial}).")
        return None

    pids = mumu_pids(info)
    hide = lambda: minimize(mumu_pids(mumu_info(manager, index)) or pids)    # noqa: E731
    if mm.get("minimize", True):
        hide()
    lighten(pids, int(mm.get("cores", 2)), bool(mm.get("low_priority", True)))
    package = mm.get("package", "com.scee.psxandroid")
    launched = "error" not in mumu(manager, "control", "-v", str(index), "app", "launch", "-pkg", package, timeout=30).lower()
    open_ps_app(adb, mm, hide, "mumu", launched=launched)

    health("psapp", "ok", "Running")

    def cleanup() -> None:
        if mm.get("close_on_stop", True) and started_here:
            log("Closing MuMu…")
            mumu(manager, "control", "-v", str(index), "shutdown", timeout=30)
    cleanup.watch = AppWatchdog(adb, mm, hide, "mumu")
    return cleanup


# ------------------------------------------------------------------ mic check (the echo you get with Line / a headset mic)

MIC_NAME = re.compile(r"((?:Line|Microphone|Headset Microphone|Mic|CABLE[- ]?\w* Output|Stereo Mix)[^\"\n\r]{0,40}\([^)\"\n\r]{2,60}\))", re.I)


def mic_names(text: str) -> list[str]:
    return [m.group(1).strip() for m in MIC_NAME.finditer(text)]


def mic_verdict(names: list[str], want: str = "CABLE Output") -> tuple[str, str]:
    """('ok'|'bad'|'unknown', message)."""
    if any("cable" in n.lower() and "output" in n.lower() for n in names):
        return "ok", f"Mic check: the emulator's microphone is {want}."
    if names:
        return "bad", (f"MIC CHECK: the emulator's microphone looks like “{names[0]}”, not {want}. "
                       "The party will hear itself (echo). Set Microphone = CABLE Output in the bot instance's sound settings.")
    return "unknown", f"Mic check: couldn't read the emulator's microphone. Make sure it is {want}."


def read_text_files(root: str, max_files: int = 200) -> str:
    out, seen = [], 0
    for dirpath, _, files in os.walk(root):
        for f in files:
            if not f.lower().endswith((".json", ".ini", ".conf", ".cfg", ".xml")) or seen >= max_files:
                continue
            p = os.path.join(dirpath, f)
            try:
                if os.path.getsize(p) < 2_000_000:
                    with open(p, encoding="utf-8", errors="replace") as fh:
                        out.append(fh.read())
                    seen += 1
            except OSError:
                pass
    return "\n".join(out)


def check_mic(cfg: dict) -> str:
    """Best effort: reads the emulator's own settings for the bot instance. Logs and returns ok / bad / unknown."""
    try:
        text = ""
        if str(cfg.get("emulator", "bluestacks")).lower() == "mumu":
            mm = cfg.get("mumu", {})
            base = os.path.dirname(os.path.dirname(find_mumu(mm.get("path", ""))))     # …\MuMuPlayer
            index = int(mm.get("index", 0))
            vms = os.path.join(base, "vms")
            if os.path.isdir(vms):
                for d in os.listdir(vms):
                    if re.search(rf"-{index}$", d):
                        text += read_text_files(os.path.join(vms, d))
        else:
            port = cfg["chat"].get("serial", "").rsplit(":", 1)[-1]
            inst = cfg.get("bluestacks", {}).get("instance") or instance_for_port(port)
            for path in CONF_PATHS:
                if os.path.isfile(path):
                    with open(path, encoding="utf-8", errors="replace") as f:
                        text += "\n".join(l for l in f if inst and l.startswith(f"bst.instance.{inst}.") or "audio" in l.lower() or "mic" in l.lower())
        verdict, message = mic_verdict(mic_names(text))
    except Exception as e:
        verdict, message = "unknown", f"Mic check skipped: {e}"
    log(message)
    health("mic", verdict, {"ok": "CABLE Output", "bad": "Not CABLE Output: the party will echo"}.get(verdict, "Couldn't read it: make sure it's CABLE Output"))
    return verdict


class AppWatchdog:
    """Every 30 s: is the PlayStation App still running in the emulator? If it's gone, open it again and tell the owner."""

    EVERY, MAX_RESTARTS, WINDOW = 30, 3, 30 * 60

    def __init__(self, adb, opts: dict, hide, name: str):
        self.adb, self.opts, self.hide, self.name = adb, opts, hide, name
        self.package = opts.get("package", "com.scee.psxandroid")
        self.missing = 0
        self.unreachable = 0
        self.restarts: list[float] = []
        self.gave_up = False

    def alive(self):
        """True / False, or None when the emulator itself doesn't answer."""
        try:
            out = self.adb.shell(f"pidof {self.package}; echo =ok", timeout=10)
        except Exception:
            return None
        return None if "=ok" not in out else bool(re.search(r"^\s*\d+", out))

    def check(self, now: float) -> str:
        """Returns the message for the owner, or ""."""
        alive = self.alive()
        if alive is None:
            self.unreachable += 1
            if self.unreachable == 4:
                health("psapp", "bad", "The emulator isn't answering")
                return "The emulator isn't answering any more. Turn the bot off and on again in Grim."
            return ""
        self.unreachable = 0
        if alive:
            if self.missing or self.gave_up:
                self.gave_up = False
            self.missing = 0
            health("psapp", "ok", "Running")
            return ""
        self.missing += 1
        if self.missing < 2 or self.gave_up:               # one miss can be a slow answer
            return ""
        self.restarts = [t for t in self.restarts if now - t < self.WINDOW]
        if len(self.restarts) >= self.MAX_RESTARTS:
            self.gave_up = True
            health("psapp", "bad", "Keeps closing")
            return "The PlayStation App keeps closing, so I stopped reopening it. Check the emulator."
        self.restarts.append(now)
        self.missing = 0
        try:
            open_ps_app(self.adb, self.opts, self.hide, self.name)
        except Exception as e:
            log(f"Couldn't reopen the PlayStation App: {e}")
        health("psapp", "warn", "Reopened after it closed")
        return ("The PlayStation App had closed, so I opened it again."
                + ("" if self.opts.get("party_steps") else " Join the party again if it isn't in it."))

    def run(self, stopping, alert) -> None:
        while not stopping():
            for _ in range(self.EVERY):
                if stopping():
                    return
                time.sleep(1)
            message = self.check(time.time())
            if message:
                alert(message)


def start_emulator(cfg: dict):
    return start_mumu(cfg) if str(cfg.get("emulator", "bluestacks")).lower() == "mumu" else start_bluestacks(cfg)


def start_bluestacks(cfg: dict):
    """Brings up the bot's BlueStacks instance with the PlayStation App. Returns a cleanup function, or None."""
    bs = cfg.get("bluestacks", {})
    serial = cfg["chat"].get("serial", "127.0.0.1:5555")
    port = serial.rsplit(":", 1)[-1]
    instance = bs.get("instance") or instance_for_port(port)
    adb = Adb(cfg["chat"].get("adb_path", ""), serial, log)

    started_here = False
    pids = player_pids(instance) if instance else []
    if not pids:
        if not instance:
            log(f"Couldn't tell which BlueStacks instance uses port {port}: set bluestacks.instance in config.json.")
            return None
        player = find_player(bs.get("path", ""))
        log(f"Starting BlueStacks ({instance})…")
        subprocess.Popen([player, "--instance", instance, "--cmd", "launchApp", "--package", bs.get("package", "com.scee.psxandroid")],
                         creationflags=subprocess.DETACHED_PROCESS if IS_WINDOWS else 0)
        started_here = True
        time.sleep(6)
        pids = player_pids(instance)

    if bs.get("minimize", True):
        minimize(pids)
    lighten(pids, int(bs.get("cores", 2)), bool(bs.get("low_priority", True)))

    log("Waiting for Android…")
    if not wait_for_android(adb, int(bs.get("boot_timeout", 150))):
        log("BlueStacks didn't come up over ADB (Settings › Advanced › Android Debug Bridge must be on).")
        return None
    hide = lambda: minimize(player_pids(instance) or pids)    # noqa: E731
    open_ps_app(adb, bs, hide, "bluestacks")
    health("psapp", "ok", "Running")

    def cleanup() -> None:
        if bs.get("close_on_stop", True) and started_here:
            log("Closing BlueStacks…")
            close_instance(player_pids(instance) or pids)
    cleanup.watch = AppWatchdog(adb, bs, hide, "bluestacks")
    return cleanup


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    cfg = bot.load_config()
    bot.write_grim_link(cfg)

    cleanup = None
    if pick_device(cfg) == "iphone":
        use_iphone(cfg)
        health("psapp", "unknown", "On the iPhone: keep it open there")
        health("mic", "unknown", "On the iPhone: the cable is its microphone")
    elif str(cfg.get("emulator", "")).lower() == "none":
        no_emulator(cfg)
    else:
        check_mic(cfg)
        try:
            cleanup = start_emulator(cfg)
        except RuntimeError as e:
            log(str(e))
            return 1
        if cleanup is None:
            return 1

    try:
        if cfg.get("cloud", {}).get("url"):
            from agent import CloudAgent
            agent = CloudAgent(cfg, log, health)
            health("player", "ok", "Ready")
            watch = getattr(cleanup, "watch", None)
            if watch:
                threading.Thread(target=watch.run, args=(lambda: agent.stopping, agent.alert), daemon=True).start()
            agent.run()
        else:
            bot.main([], cfg)
    finally:
        if cleanup:
            cleanup()
    return 0


if __name__ == "__main__":
    sys.exit(main())
