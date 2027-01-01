"""Opens the real Grim, downloads Arabic, then translates typed text and windows on the screen and reads a QR code.   python tests/translate/app.py Grim.exe [folder for screenshots]

For a build machine with a desktop: run as administrator. It presses keys, moves the mouse and writes Grim's settings. Needs: pip install playwright qrcode pillow
"""
import base64
import ctypes
import io
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import time
import winreg

import qrcode
from PIL import Image
from playwright.sync_api import sync_playwright

sys.stdout.reconfigure(encoding="utf-8")
exe, shots = os.path.abspath(sys.argv[1]), pathlib.Path(sys.argv[2] if len(sys.argv) > 2 else tempfile.mkdtemp()).resolve()
shots.mkdir(parents=True, exist_ok=True)
data = pathlib.Path(os.environ["LOCALAPPDATA"], "Grim")
data.mkdir(exist_ok=True)
(data / "settings.json").write_text(json.dumps({"Onboarded": True}), encoding="utf-8")
(data / "translate.json").write_text(json.dumps({"Stay": True}), encoding="utf-8")
PORT, failed = 9334, 0
user32 = ctypes.windll.user32
user32.SetProcessDPIAware()


def check(ok, what, got=""):
    global failed
    print(f"{'ok  ' if ok else 'FAIL'} {what}" + ("" if ok else f"  (got {got!r})"), flush=True)
    failed += not ok


def powershell(script, wait=True):
    file = pathlib.Path(tempfile.mkdtemp(), "do.ps1")
    file.write_text(script, encoding="utf-8-sig")
    run = subprocess.run if wait else subprocess.Popen
    return run(["powershell", "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File", str(file)])


def screen(name):
    powershell("Add-Type -AssemblyName System.Windows.Forms, System.Drawing; $b = [Windows.Forms.SystemInformation]::VirtualScreen; $i = New-Object Drawing.Bitmap $b.Width, $b.Height; "
               f"[Drawing.Graphics]::FromImage($i).CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size); $i.Save('{shots / name}')")


def show(name):
    """The screen in the log, for a failure."""
    small_one = Image.open(shots / name).convert("RGB")
    small_one.thumbnail((1024, 768))
    out = io.BytesIO()
    small_one.save(out, "JPEG", quality=60)
    print(f"PICTURE {name} {base64.b64encode(out.getvalue()).decode()}", flush=True)


def window(body):
    """A plain window at 60, 60 with something in it."""
    p = powershell("Add-Type -AssemblyName System.Windows.Forms, System.Drawing; $f = New-Object Windows.Forms.Form; $f.FormBorderStyle = 'None'; $f.StartPosition = 'Manual'; $f.TopMost = $true; $f.Text = 'Grim test window'; "
                   f"$f.Bounds = '60,60,640,300'; $f.BackColor = 'White'; {body}; [Windows.Forms.Application]::Run($f)", wait=False)
    # The first one takes a while on a build machine.
    until = time.time() + 40
    while time.time() < until and not user32.IsWindowVisible(user32.FindWindowW(None, "Grim test window")):
        time.sleep(.2)
    time.sleep(1.5)
    return p


def words(text, rtl=False):
    return window(f"$l = New-Object Windows.Forms.Label; $l.Dock = 'Fill'; $l.Padding = '20,20,20,20'; $l.Font = New-Object Drawing.Font 'Segoe UI', 17; $l.Text = '{text}'; {'$l.RightToLeft = 1;' if rtl else ''} $f.Controls.Add($l)")


def press(letter):
    for key, up in ((0x11, 0), (0x12, 0), (ord(letter), 0), (ord(letter), 2), (0x12, 2), (0x11, 2)):
        user32.keybd_event(key, 0, up, 0)
        time.sleep(.03)


def click(x, y):
    user32.SetCursorPos(x, y); time.sleep(.2)
    user32.mouse_event(2, 0, 0, 0, 0); time.sleep(.05); user32.mouse_event(4, 0, 0, 0, 0)


with winreg.CreateKey(winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments") as key:
    winreg.SetValueEx(key, "Grim.exe", 0, winreg.REG_SZ, f"--remote-debugging-port={PORT}")
grim = subprocess.Popen([exe])
shown = None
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
            screen("lost.png")
            raise SystemExit(f"{name} didn't open: {seen}")

        page = find("/index.html")
        page.wait_for_function("() => tr !== null", timeout=30000)
        print("Windows reads:", page.evaluate("tr.languages.filter((l) => l.reads).map((l) => l.name).join(', ')"), flush=True)
        page.click('[data-page="translate"]')
        page.click("#tr-get-now")
        page.wait_for_function("() => tr.languages.find((l) => l.code === 'ar').here", timeout=180000)
        check(True, "Arabic is downloaded")

        def typed(text):
            page.fill("#tr-text", text)
            page.wait_for_function("() => $('tr-about').textContent !== '' && !$('tr-out').classList.contains('wait')", timeout=60000)
            return page.inner_text("#tr-out")
        said = typed("Press any key to continue")
        check("مفتاح" in said, "English becomes Arabic", said or page.inner_text("#tr-about"))
        page.fill("#tr-text", ""); page.wait_for_function("() => $('tr-about').textContent === ''")
        said = typed("ملفاتك في أمان.\nالإعدادات")
        check("files" in said and "Settings" in said and "\n" in said, "Arabic becomes English, line by line", said)
        page.screenshot(path=str(shots / "page.png"))
        small = find("/translate.html")

        def wait(what, test, name):
            try:
                small.wait_for_function(test, timeout=25000)
            except Exception:
                pass
            time.sleep(1)
            screen(name)
            got = small.inner_text("#box")
            if not (ok := small.evaluate(f"({test})()")):
                show(name)
            check(ok, what, got)
            room = small.evaluate("innerHeight - document.getElementById('box').offsetHeight")
            check(0 <= room <= 6, "the window is as tall as what it says", room)
            return got

        grim_window = user32.FindWindowW(None, "Grim")
        user32.ShowWindow(grim_window, 6)                # out of the way

        address = "https://example.com/grim?a=1"
        picture = shots / "code.png"
        qrcode.make(address, box_size=5).save(picture)
        shown = window(f"$b = New-Object Windows.Forms.PictureBox; $b.Dock = 'Fill'; $b.SizeMode = 'CenterImage'; $b.Image = [Drawing.Image]::FromFile('{picture}'); $f.Controls.Add($b)")
        press("Q")
        wait("a QR code is found on the screen", "() => document.querySelector('.code')?.innerText.includes('example.com/grim')", "code-on-screen.png")
        shown.kill(); small.keyboard.press("Escape"); time.sleep(1)

        shown = words("Your changes have not been saved. Do you want to save them before you close this window?")
        press("L"); time.sleep(1.5); click(300, 200)
        got = wait("English on the screen becomes Arabic", "() => view?.kind === 'text' && view.from === 'en' && /[ء-ي]{3}/.test(document.querySelector('.done').innerText)", "english-on-screen.png")
        check(small.evaluate("view.texts.length") == 1, "a sentence over two lines is read as one", small.evaluate("view.texts"))
        small.click('[data-into="en"]')
        small.wait_for_function("() => view.kind === 'text' && view.into === 'en'", timeout=15000)
        check("Already in English" in small.inner_text("#what"), "switching to English")
        shown.kill(); small.keyboard.press("Escape"); time.sleep(1)

        if page.evaluate("tr.languages.find((l) => l.code === 'ar').reads"):
            shown = words("سيتم إيقاف الخدمة مؤقتا يوم الخميس من الساعة العاشرة مساء. الرجاء حفظ عملك قبل ذلك.", rtl=True)
            press("L"); time.sleep(1.5); click(300, 200)
            got = wait("Arabic on the screen becomes English", "() => view?.kind === 'text' && view.from === 'ar' && view.done.join(' ').includes('Thursday')", "arabic-on-screen.png")
            print(small.evaluate("JSON.stringify({ texts: view.texts, done: view.done })"))
        else:
            print("skip Arabic on the screen: this Windows has no Arabic reader")
        check(page.evaluate("tr.history.length") >= 2, "the recent ones are on the page")
finally:
    if shown:
        shown.kill()
    grim.kill()
    for log in sorted((data / "logs").glob("*")) if (data / "logs").exists() else []:
        print("\n".join(l for l in log.read_text(encoding="utf-8", errors="replace").splitlines() if re.search("translate|ERROR|WARN", l))[-3000:])
print("All good" if not failed else f"{failed} failed")
sys.exit(1 if failed else 0)
