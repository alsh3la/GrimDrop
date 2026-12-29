"""Opens the real Grim and uses its Files page.   python tests/files/app.py Grim.exe [folder for screenshots]

For a build machine: run as administrator. It puts files in the user's folders and writes Grim's settings. Needs: pip install playwright
"""
import json
import os
import pathlib
import struct
import subprocess
import sys
import time
import wave
import winreg
import zipfile
import zlib

from playwright.sync_api import sync_playwright

sys.stdout.reconfigure(encoding="utf-8")      # a build machine's console can't print every character
exe, shots = os.path.abspath(sys.argv[1]), pathlib.Path(sys.argv[2]).resolve() if len(sys.argv) > 2 else None
home, data = pathlib.Path(os.environ["USERPROFILE"]), pathlib.Path(os.environ["LOCALAPPDATA"], "Grim")
PORT = 9333


def png(path, r, g, b, w=320, h=200):
    chunk = lambda kind, body: struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))
    rows = b"".join(b"\0" + bytes((r, g, b)) * w for _ in range(h))
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


png(home / "Pictures" / "Screenshots" / "Grim test shot.png", 200, 40, 60)
png(home / "Pictures" / "Grim test صورة.png", 40, 160, 90)
(home / "Documents").mkdir(exist_ok=True)


def pdf(path, pages):
    parts = ["<< /Type /Catalog /Pages 2 0 R >>", f"<< /Type /Pages /Count {pages} /Kids [{' '.join(f'{3 + i} 0 R' for i in range(pages))}] >>"]
    parts += ["<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] >>"] * pages
    out, at = b"%PDF-1.4\n", []
    for i, body in enumerate(parts):
        at.append(len(out))
        out += f"{i + 1} 0 obj\n{body}\nendobj\n".encode()
    table = "".join(f"{x:010} 00000 n \n" for x in at)
    path.write_bytes(out + f"xref\n0 {len(at) + 1}\n0000000000 65535 f \n{table}trailer\n<< /Size {len(at) + 1} /Root 1 0 R >>\nstartxref\n{len(out)}\n%%EOF".encode())


# A folder with one of each kind, for the Folders tab and the preview.
kinds = home / "Documents" / "Grim test folder"
(kinds / "Inside").mkdir(parents=True, exist_ok=True)
pdf(kinds / "a.pdf", 3)
(kinds / "b.txt").write_text("first\n<b>second</b> سطر\n", encoding="utf-8")
with wave.open(str(kinds / "c.wav"), "wb") as w:          # 60 seconds, 10 MB: more than one part
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(44100); w.writeframes(bytes(44100 * 4 * 60))
with zipfile.ZipFile(kinds / "d.zip", "w") as z:
    z.writestr("inside/one.txt", "x" * 100)
png(kinds / "e.png", 90, 90, 200, 640, 400)
data.mkdir(exist_ok=True)
(data / "settings.json").write_text(json.dumps({"Onboarded": True}), encoding="utf-8")
if shots:
    shots.mkdir(parents=True, exist_ok=True)

# Build machines run as administrator, where WebView2 ignores WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS and only follows this machine-wide setting.
POLICY = r"SOFTWARE\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments"
with winreg.CreateKey(winreg.HKEY_LOCAL_MACHINE, POLICY) as key:
    winreg.SetValueEx(key, "Grim.exe", 0, winreg.REG_SZ, f"--remote-debugging-port={PORT}")
grim = subprocess.Popen([exe])
try:
    with sync_playwright() as p:
        seen = "nothing answered on the port"
        for attempt in range(60):
            try:
                browser = p.chromium.connect_over_cdp(f"http://127.0.0.1:{PORT}")
                pages = [x for c in browser.contexts for x in c.pages if x.url.endswith("/index.html")]
                seen = f"open: {[x.url for c in browser.contexts for x in c.pages]}"
                if pages:
                    page = pages[0]
                    break
                browser.close()
            except Exception as e:
                seen = str(e)[:600]
            time.sleep(1)
        else:
            look = ("Get-CimInstance Win32_Process -Filter \"Name='Grim.exe' or Name='msedgewebview2.exe'\" | "
                    "ForEach-Object { \"$($_.ProcessId) $($_.Name) $($_.CommandLine)\" }; "
                    "Get-Process Grim -ErrorAction SilentlyContinue | ForEach-Object { \"window: $($_.MainWindowTitle)\" }")
            print(subprocess.run(["powershell", "-NoProfile", "-Command", look], capture_output=True, text=True, errors="replace").stdout[:6000])
            if shots:
                shot = ("Add-Type -AssemblyName System.Windows.Forms, System.Drawing; $b = [Windows.Forms.SystemInformation]::VirtualScreen; "
                        "$i = New-Object Drawing.Bitmap $b.Width, $b.Height; [Drawing.Graphics]::FromImage($i).CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size); "
                        f"$i.Save('{shots / 'screen.png'}')")
                subprocess.run(["powershell", "-NoProfile", "-Command", shot], capture_output=True)
            raise SystemExit(f"Grim's page didn't open (exit code {grim.poll()}). {seen}")
        errors = []
        page.on("pageerror", lambda e: errors.append(str(e)))

        def wait(what, script, arg=None):
            try:
                page.wait_for_function(script, arg=arg, timeout=30000)
                print("ok     ", what)
            except Exception:
                if shots:
                    page.screenshot(path=str(shots / "failed.png"))
                print(page.evaluate("() => JSON.stringify({ list: [...flList.rows.values()].slice(0, 12), count: flList.count, preview: flv.data })"))
                print(page.evaluate("""async () => {
                    const pics = [...document.querySelectorAll('.fl-pic')].map((p) => p.className + ' ' + (p.querySelector('img')?.src || 'no picture'));
                    const id = fl?.recent.find((f) => f.kind === 'picture')?.id, i = new Image();
                    const again = await new Promise((r) => { i.onload = () => r(`${i.naturalWidth} x ${i.naturalHeight}`); i.onerror = () => r('error'); i.src = `https://thumbs.grim.invalid/${id}?again`; setTimeout(() => r('no answer'), 5000); });
                    return JSON.stringify({ pics, id, again, thumbs: fl?.thumbs });
                }"""))
                raise SystemExit(f"FAILED  {what}: {page.inner_text('#page-files')[:1500]} {errors}")

        page.click('[data-page="files"]')
        wait("the first scan", "() => fl && !fl.scanning && fl.totals.find((t) => t.view === 'shots').count >= 1")
        wait("the drives", "() => fl.drives.length >= 1 && fl.drives.every((d) => d.total > d.free)")
        wait("pictures in Recent", "() => document.querySelectorAll('#fl-recent .fl-pic.has').length >= 2")
        if shots:
            page.screenshot(path=str(shots / "overview.png"))
        page.click('[data-view="picture"]')
        page.fill("#fl-q", "grim test")
        wait("search in a list", "() => flList.count === 2 && document.querySelectorAll('.fl-row .fl-pic.has').length === 2")
        if shots:
            page.screenshot(path=str(shots / "pictures.png"))
        png(home / "Pictures" / "Grim test new.png", 60, 80, 220)
        wait("a new picture appears by itself", "() => flList.count === 3 && document.querySelectorAll('.fl-row .fl-pic.has').length === 3")
        (home / "Pictures" / "Grim test new.png").unlink()
        wait("a deleted one leaves", "() => flList.count === 2")
        page.click(".fl-row >> nth=0")
        page.focus("#fl-scroll")
        page.keyboard.press("Control+Shift+C")
        wait("the path is copied", "() => document.getElementById('toast').textContent === 'Path copied'")
        copied = subprocess.run(["powershell", "-NoProfile", "-Command", "Get-Clipboard"], capture_output=True, text=True).stdout
        assert "Grim test" in copied and str(home) in copied, copied
        page.click("#fl-back")

        page.evaluate("(p) => flGo(p)", str(kinds))
        wait("a folder from the disk", "() => flIsDir() && flList.count === 6 && flList.rows.get(0)?.name === 'Inside'")
        def choose(name):
            page.click(f'.fl-row:has([title="{name}"])')
        choose("a.pdf")
        wait("a PDF's pages", "() => document.querySelectorAll('#fl-prev .pdf img').length === 3 && document.querySelector('#fl-prev .pdf img.here')?.naturalWidth > 200")
        choose("b.txt")
        wait("text", "() => document.querySelector('#fl-prev .lines')?.textContent === 'first\\n<b>second</b> سطر'")
        choose("d.zip")
        wait("what is in a .zip", "() => document.querySelector('#fl-prev .zip')?.textContent.includes('inside/one.txt')")
        choose("e.png")
        wait("a picture", "() => document.querySelector('#fl-prev .image img')?.naturalWidth === 640 && document.querySelector('#fl-prev dl').textContent.includes('640')")
        if shots:
            page.screenshot(path=str(shots / "folder.png"))
        choose("c.wav")
        wait("sound", "() => Math.round(document.querySelector('#fl-prev audio')?.duration) === 60")
        page.evaluate("() => { const a = document.querySelector('#fl-prev audio'); a.muted = true; a.currentTime = 50; a.play(); }")
        wait("sound from the middle", "() => document.querySelector('#fl-prev audio').currentTime > 50.3")
        page.evaluate("() => document.querySelector('#fl-prev audio').pause()")
        (kinds / "f.txt").write_text("new")
        wait("the open folder follows changes", "() => flList.count === 7")
        page.evaluate("() => { send('flTagSave', { was: null, name: 'Grim test', color: '#2DD4BF' }); send('flTag', { ids: [flList.rows.get(2).id], tag: 'Grim test', on: true }); }")
        wait("a tag", "() => fl.tags.some((t) => t.name === 'Grim test') && flList.rows.get(2).tags?.length === 1")
        os.replace(kinds / "b.txt", home / "Documents" / "Grim test moved.txt")
        page.evaluate("() => flOpenView('tag:Grim test')")
        wait("it follows a file that was moved", "() => flList.count === 1 && flList.rows.get(0)?.name === 'Grim test moved.txt'")
        page.evaluate("() => flOpenView('audio')")
        wait("the length of a song is read", "() => Math.round(flList.rows.get(0)?.seconds) === 60")
        page.evaluate("() => flCloseView()")
        page.evaluate("() => send('flPlace', { id: 'pictures', on: false })")
        wait("a folder that is turned off", "() => fl.totals.find((t) => t.view === 'picture').count === 0 && fl.totals.find((t) => t.view === 'document').count >= 1")
        page.evaluate("() => send('flPlace', { id: 'pictures', on: true })")
        wait("and on again", "() => fl.totals.find((t) => t.view === 'picture').count >= 2")
        assert not errors, errors
finally:
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, POLICY, 0, winreg.KEY_SET_VALUE) as key:
        winreg.DeleteValue(key, "Grim.exe")
    subprocess.run(["taskkill", "/f", "/t", "/pid", str(grim.pid)], capture_output=True)
    for log in sorted((data / "logs").glob("*")):
        print(log.read_text(encoding="utf-8-sig", errors="replace")[-3000:])
