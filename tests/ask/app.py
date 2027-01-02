"""Opens the real Grim, adds Ask Grim on the Add-ons page, downloads the light model in it, asks it to do things, and removes it again.   python tests/ask/app.py Grim.exe [folder for screenshots]

For a build machine with a desktop: run as administrator. It presses keys and writes Grim's settings. The add-ons have to be beside Grim.exe: python Plugins/pack.py <its folder>/Plugins
Needs: pip install playwright pillow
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
CLOSED = sys.argv[3] if len(sys.argv) > 3 else None          # a model in an Ollama that is closed: only that is tried


class Done(Exception):
    pass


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
        page.wait_for_function("() => addOns !== null", timeout=30000)
        page.evaluate("""() => { window.said = {}; wv.addEventListener("message", (e) => { if (e.data.type === "addon") said[e.data.message.type] = e.data.message; }); }""")
        page.click('[data-page="addons"]')
        page.wait_for_selector('[data-id="ask-grim"] [data-ad="add"]', timeout=30000)
        page.screenshot(path=str(shots / "0-add-ons.png"))
        check(page.locator('[data-page="addon-ask-grim"]').count() == 0, "nothing of it is there before")
        page.click('[data-id="ask-grim"] [data-ad="add"]')
        try:
            page.wait_for_selector('[data-page="addon-ask-grim"]', timeout=60000)
        finally:
            page.screenshot(path=str(shots / "0-added.png"))
            print("    ", page.inner_text("#ad-list").replace("\n", " | "), flush=True)
        check(page.evaluate("addOns.list.find((a) => a.id === 'ask-grim').shortcut") == "Ctrl + Alt + G", "its shortcut works", page.evaluate("addOns.list"))
        page.click('[data-page="addon-ask-grim"]')
        page.wait_for_function("() => said.all && said.talk", timeout=30000)
        check(page.evaluate("said.talk.ready && said.talk.ai === false") and page.evaluate("said.all.ai.ollama.length") == 0, "the AI is off at first, and Grim is ready without it", page.evaluate("said.talk"))
        page.evaluate("() => send('addon', { id: 'ask-grim', name: 'set', data: { key: 'ai', on: true } })")
        page.wait_for_function("() => said.talk.ai === true", timeout=30000)
        if CLOSED:
            try:
                page.wait_for_function("() => said.talk.ready || said.all.ai.place === 'closed'", timeout=90000)
            except Exception as e:
                print("    ", str(e)[:200])
            page.screenshot(path=str(shots / "ollama.png"))
            ai = page.evaluate("said.all.ai")
            check(ai["place"] == "on" and ai["model"] == f"ollama:{CLOSED}" and page.is_visible("#ak-bar"), "a closed Ollama is opened and its model used", ai)
            raise Done
        check(len(page.evaluate("said.all.rules.map((r) => r.name)")) == 4, "the first rules are there", page.evaluate("said.all.rules"))
        check(page.is_visible("#ak-get"), "it asks for a model first")
        page.screenshot(path=str(shots / "1-choose.png"))
        page.click('#ak-get [data-ak-get="qwen4"]')
        try:
            page.wait_for_function("() => said.talk.ready || said.all.ai.problem", timeout=900000)
        finally:
            print("    ", page.evaluate("(({ fetching, progress, problem }) => ({ fetching, progress, problem }))(said.all.ai)"), flush=True)
            page.screenshot(path=str(shots / "2-downloaded.png"))
        check(page.evaluate("said.talk.ready"), "the model is downloaded", page.evaluate("said.all.ai.problem"))

        def ask(text, allow=None, seconds=420):
            before = page.evaluate("said.talk.turns.length")
            page.evaluate("(t) => send('addon', { id: 'ask-grim', name: 'ask', data: { text: t } })", text)
            page.wait_for_function("(n) => said.talk.turns.length > n", arg=before, timeout=20000)
            until = time.time() + seconds
            while time.time() < until and page.evaluate("said.talk.busy"):
                waits = page.evaluate("said.talk.turns.at(-1).steps.find((s) => s.state === 'asks')?.id")
                if waits and allow is not None:
                    page.screenshot(path=str(shots / "allow.png"))
                    page.click(f'#ak-talk [{"data-av-yes" if allow else "data-av-no"}="{waits}"]')
                time.sleep(.5)
            t = page.evaluate("said.talk.turns.at(-1)")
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
        spot.wait_for_function("() => panel?.view && document.querySelectorAll('#panel .av-turn').length > 0", timeout=20000)
        time.sleep(1)
        ImageGrab.grab().save(shots / "4-small-window.png")
        check(spot.is_visible("#panel"), "the shortcut opens the talk")

        page.evaluate("() => send('addon', { id: 'ask-grim', name: 'aiFree', data: {} })")
        time.sleep(3)
        check(servers() == 0, "the memory is free again", servers())

        home = data / "Plugins"
        user32.ShowWindow(user32.FindWindowW(None, "Grim"), 9)
        page.click('[data-page="addons"]')
        page.click('[data-id="ask-grim"] [data-ad="turn"]')
        page.wait_for_selector('[data-page="addon-ask-grim"]', state="detached", timeout=10000)
        check((home / "Data" / "ask-grim" / "keep").is_dir(), "turned off: what it keeps stays")
        page.click('[data-id="ask-grim"] [data-ad="turn"]')
        page.click('[data-page="addon-ask-grim"]', timeout=20000)
        try:
            page.wait_for_selector("#ak-bar", timeout=20000)          # it reads what it kept first
        except Exception:
            pass
        check(page.is_visible("#ak-bar"), "turned on again: the model is still there")
        page.screenshot(path=str(shots / "5-on-again.png"))
        page.click('[data-page="addons"]')
        page.click('[data-id="ask-grim"] [data-ad="remove"]')
        page.click("#ask-yes")
        page.wait_for_selector('[data-id="ask-grim"] [data-ad="add"]', timeout=20000)
        time.sleep(1)
        left = [str(f.relative_to(home)) for f in home.rglob("*") if f.is_file()]
        check(sorted(left) == ["catalog.json", "installed.json"], "removed: nothing of it is left, the model neither", left)

        # The other one, beside what was there before
        page.evaluate("() => { said = {}; }")
        page.click('[data-id="bookmarks"] [data-ad="add"]')
        page.click('[data-page="addon-bookmarks"]', timeout=60000)
        page.wait_for_function("() => said.all", timeout=30000)
        check(page.is_visible("#bm-pick") and page.evaluate("said.all.file") is None, "Bookmarks asks for a file", page.evaluate("said.all"))
        page.screenshot(path=str(shots / "6-bookmarks.png"))
except Done:
    pass
finally:
    grim.kill()
    grim.wait()
    time.sleep(2)
    check(servers() == 0, "the AI ends with Grim", servers())
    log = data / "Logs"
    for file in sorted(log.glob("*"))[-1:] if log.is_dir() else []:
        print("\n".join(l for l in file.read_text(encoding="utf-8", errors="replace").splitlines() if "ask" in l.lower() or "add-on" in l or "ERR" in l)[-4000:])
raise SystemExit(1 if failed else 0)
