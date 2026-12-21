"""One-click start for the PS Music Bot (run.bat, or "Start music bot" in Grim).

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
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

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
            log(f"Couldn't adjust BlueStacks ({pid}): {e}")
    if pids:
        log(f"BlueStacks kept light: {'below-normal priority, ' if low_priority else ''}"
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
    log(f"iPhone ({ip['host']}) didn't answer: using BlueStacks.")
    return "bluestacks"


def use_iphone(cfg: dict) -> None:
    """The iPhone holds the party; the PC only plays the music into the cable going to its mic."""
    ip = cfg.get("iphone", {})
    cfg["_runtime_overrides"] = {"audio_output": cfg["audio_output"], "chat_enabled": cfg["chat"].get("enabled", True)}
    if ip.get("audio_output"):
        cfg["audio_output"] = ip["audio_output"]
    cfg["chat"]["enabled"] = False      # PlayStation-chat !commands need Android (ADB); Telegram/panel/Grim still work
    log(f"Using the iPhone ({ip.get('host') or 'no host set'}): open the PlayStation App on it and join the party.")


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
    package = bs.get("package", "com.scee.psxandroid")
    adb.shell(f"monkey -p {package} -c android.intent.category.LAUNCHER 1")
    log("PlayStation App opened")
    if bs.get("minimize", True):
        time.sleep(2)
        minimize(player_pids(instance) or pids)

    steps = bs.get("party_steps") or []
    if steps:
        time.sleep(6)
        for label in steps:
            if tap_text(adb, label):
                log(f"Tapped “{label}”")
                time.sleep(2.5)
            else:
                log(f"Couldn't find “{label}” on screen: join the party by hand (or fix bluestacks.party_steps).")
                break

    def cleanup() -> None:
        if bs.get("close_on_stop", True) and started_here:
            log("Closing BlueStacks…")
            close_instance(player_pids(instance) or pids)
    return cleanup


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    cfg = bot.load_config()
    bot.write_grim_link(cfg)

    cleanup = None
    if pick_device(cfg) == "iphone":
        use_iphone(cfg)
    else:
        cleanup = start_bluestacks(cfg)
        if cleanup is None:
            return 1

    try:
        if cfg.get("cloud", {}).get("url"):
            from agent import CloudAgent
            CloudAgent(cfg, log).run()
        else:
            bot.main([], cfg)
    finally:
        if cleanup:
            cleanup()
    return 0


if __name__ == "__main__":
    sys.exit(main())
