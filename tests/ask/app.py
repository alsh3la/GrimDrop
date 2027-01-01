"""Opens the real Grim, downloads the light model in it and asks it to do things.   python tests/ask/app.py Grim.exe [folder for screenshots]

For a build machine with a desktop: run as administrator. It presses keys and writes Grim's settings. Needs: pip install playwright pillow
"""
import ctypes
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import time
import winreg

from PIL import ImageGrab
from playwright.sync_api import sync_playwright

sys.stdout.reconfigure(encoding="utf-8")
exe, shots = os.path.abspath(sys.argv[1]), pathlib.Path(sys.argv[2] if len(sys.argv) > 2 else tempfile.mkdtemp()).resolve()
shots.mkdir(parents=True, exist_ok=True)
data = pathlib.Path(os.environ["LOCALAPPDATA"], "Grim")
data.mkdir(exist_ok=True)
(data / "settings.json").write_text(json.dumps({"Onboarded": True}), encoding="utf-8")
PORT, failed = 9335, 0
user32 = ctypes.windll.user32


def check(ok, what, got=""):
    global failed
    print(f"{'ok  ' if ok else 'FAIL'} {what}" + ("" if ok else f"  (got {got!r})"), flush=True)
    failed += not ok


def press(letter):
    for key, up in ((0x11, 0), (0x12, 0), (ord(letter), 0), (ord(letter), 2), (0x12, 2), (0x11, 2)):
        user32.keybd_event(key, 0, up, 0)
        time.sleep(.03)


def servers():
    return subprocess.run(["tasklist", "/FI", "IMAGENAME eq llama-server.exe", "/NH"], capture_output=True, text=True).stdout.count("llama-server")


with winreg.CreateKey(winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments") as key:
    winreg.SetValueEx(key, "Grim.exe", 0, winreg.REG_SZ, f"--remote-debugging-port={PORT}")
grim = subprocess.Popen([exe])
try:
    with sync_playwright() as p:
        def find(name, seconds=60):
            until, seen = time.time() + seconds, ""
            while time.time() < until:
                try:
                    browser = p.chromium.connect_over_cdp(f"http://127.0.0.1:{PORT}")
                    pages = [x for c in browser.contexts for x in c.pages]
                    if hit := [x for x in pages if x.url.endswith(name)]:
                        hit[0].wait_for_load_state("load")          # its scripts are there
                        return hit[0]
                    seen = [x.url for x in pages]
                    browser.close()
                except Exception as e:
                    seen = str(e)[:300]
                time.sleep(1)
            ImageGrab.grab().save(shots / "lost.png")
            raise SystemExit(f"{name} didn't open: {seen}")

        page = find("/index.html")
        page.wait_for_function("() => ak !== null", timeout=30000)
        page.click('[data-page="ask"]')
        check(len(page.evaluate("ak.rules.map((r) => r.name)")) == 4, "the first rules are there", page.evaluate("ak.rules"))
        check(page.is_visible("#ak-get"), "it asks for a model first")
        page.screenshot(path=str(shots / "1-choose.png"))
        page.click('#ak-get [data-ak-get="qwen4"]')
        try:
            page.wait_for_function("() => akView.ready || ak.problem", timeout=900000)
        finally:
            page.screenshot(path=str(shots / "2-downloaded.png"))
        check(page.evaluate("akView.ready"), "the model is downloaded", page.evaluate("ak.problem"))

        def ask(text, allow=None, seconds=420):
            before = page.evaluate("akView.turns.length")
            page.evaluate("(t) => akAsk(t)", text)
            page.wait_for_function("(n) => akView.turns.length > n", arg=before, timeout=20000)
            until = time.time() + seconds
            while time.time() < until and page.evaluate("akView.busy"):
                waits = page.evaluate("akView.turns.at(-1).steps.find((s) => s.state === 'asks')?.id")
                if waits and allow is not None:
                    page.screenshot(path=str(shots / "allow.png"))
                    page.click(f'#ak-talk [{"data-av-yes" if allow else "data-av-no"}="{waits}"]')
                time.sleep(.5)
            t = page.evaluate("akView.turns.at(-1)")
            print("    ", text, "→", [(s["says"], s["state"], s.get("note")) for s in t["steps"]], "|", t["text"][:200], "|", t.get("problem"), flush=True)
            return t

        t = ask("Cancel the shutdown timer")
        check(t["quick"] and servers() == 0, "a plain command needs no AI", (t, servers()))
        t = ask("Keep the PC awake for 45 minutes")
        check([s["state"] for s in t["steps"]] == ["done"], "keeps the PC awake", t)
        check(servers() == 1, "one server runs", servers())
        t = ask("Shut down the PC in 3 hours", allow=True)
        check(page.evaluate("pt.on") is True, "the shutdown timer is on after Allow", t)
        ask("Please cancel that shutdown, I changed my mind")
        check(page.evaluate("pt.on") is False, "and off again")
        ask("Restart the PC in 1 hour", allow=False)
        check(page.evaluate("pt.on") is False, "nothing happens after Don't")
        t = ask("Play my Jazz playlist")
        check(any(s["state"] == "failed" for s in t["steps"]), "a playlist that isn't there is said", t)
        page.screenshot(path=str(shots / "3-talk.png"))

        # The small window, from anywhere
        user32.ShowWindow(user32.FindWindowW(None, "Grim"), 6)
        time.sleep(1)
        press("G")
        spot = find("/spotlight.html")
        spot.wait_for_function("() => asking && view.turns.length > 0", timeout=20000)
        time.sleep(1)
        ImageGrab.grab().save(shots / "4-small-window.png")
        check(spot.is_visible("#talk"), "the shortcut opens the talk")

        page.evaluate("() => send('akFree')")
        time.sleep(3)
        check(servers() == 0, "the memory is free again", servers())
finally:
    grim.kill()
    grim.wait()
    time.sleep(2)
    check(servers() == 0, "the AI ends with Grim", servers())
    log = data / "Logs"
    for file in sorted(log.glob("*"))[-1:] if log.is_dir() else []:
        print("\n".join(l for l in file.read_text(encoding="utf-8", errors="replace").splitlines() if "ask" in l.lower() or "ERR" in l)[-4000:])
raise SystemExit(1 if failed else 0)
