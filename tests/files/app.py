"""Opens the real Grim and uses its Files page, then Apps, Text shortcuts and Internet.   python tests/files/app.py Grim.exe [folder for screenshots]

For a build machine: run as administrator. It puts files in the user's folders and writes Grim's settings. Needs: pip install playwright
"""
import json
import os
import pathlib
import shutil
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
twice = os.urandom(3_000_000)
for name in ("Grim test copy 1.bin", "Grim test copy 2.bin"):
    (home / "Documents" / name).write_bytes(twice)
data.mkdir(exist_ok=True)
# A portable app in a category of its own, as if its .exe had been picked, and one that is gone.
portable = home / "Documents" / "Grim test portable.exe"
shutil.copy(r"C:\Windows\System32\cmd.exe", portable)
(data / "apps.json").write_text(json.dumps({"Categories": [{"Name": "Grim test tools", "Icon": "toolbox", "Apps": [
    {"Name": "Portable", "Target": str(portable)}, {"Name": "Gone", "Target": r"C:\nowhere\gone.exe"}]}]}), encoding="utf-8")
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
                    page.wait_for_load_state("load")          # its scripts are there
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
        page.on("pageerror", lambda e: errors.append(e.stack or str(e)))

        def wait(what, script, arg=None, seconds=30):
            since = time.time()
            try:
                page.wait_for_function(script, arg=arg, timeout=seconds * 1000)
                print(f"ok      {what} ({time.time() - since:.1f} s)")
            except Exception:
                if shots:
                    page.screenshot(path=str(shots / "failed.png"))
                print(page.evaluate("() => JSON.stringify({ watching: flWatching, hidden: document.hidden, got: !!fl, job: flj, toast: $('toast').textContent, looking: fls.data?.looking, list: [...flList.rows.values()].slice(0, 12), count: flList.count, preview: flv.data })"))
                print(page.evaluate("""async () => {
                    const pics = [...document.querySelectorAll('.fl-pic')].map((p) => p.className + ' ' + (p.querySelector('img')?.src || 'no picture'));
                    const id = fl?.recent.find((f) => f.kind === 'picture')?.id, i = new Image();
                    const again = await new Promise((r) => { i.onload = () => r(`${i.naturalWidth} x ${i.naturalHeight}`); i.onerror = () => r('error'); i.src = `https://thumbs.grim.invalid/${id}?again`; setTimeout(() => r('no answer'), 5000); });
                    return JSON.stringify({ pics, id, again, thumbs: fl?.thumbs });
                }"""))
                raise SystemExit(f"FAILED  {what}: {page.inner_text('#page-files')[:1500]} {errors}")

        page.wait_for_function("() => document.readyState === 'complete'")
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
        wait("a song's button", "() => document.querySelector('#fl-prev [data-song]')?.textContent === 'Play'")
        page.evaluate("() => { $('fp-audio').muted = true; document.querySelector('#fl-prev [data-song]').click(); }")
        wait("sound", "() => Math.round($('fp-audio').duration) === 60 && !$('fp-audio').paused")
        page.evaluate("() => { $('fp-audio').currentTime = 50; }")
        choose("e.png")
        wait("sound from the middle, with another file chosen", "() => $('fp-audio').currentTime > 50.3 && !$('fp-audio').paused && !!document.querySelector('#fl-prev .image img')")
        page.evaluate("() => { flpStop(); $('fp-audio').muted = false; }")
        (kinds / "f.txt").write_text("new")
        wait("the open folder follows changes", "() => flList.count === 7")
        page.evaluate("() => { send('flTagSave', { was: null, name: 'Grim test', color: '#2DD4BF' }); send('flTag', { ids: [flList.rows.get(2).id], tag: 'Grim test', on: true }); }")
        wait("a tag", "() => fl.tags.some((t) => t.name === 'Grim test') && flList.rows.get(2).tags?.length === 1")
        os.replace(kinds / "b.txt", home / "Documents" / "Grim test moved.txt")
        page.evaluate("() => flOpenView('tag:Grim test')")
        wait("it follows a file that was moved", "() => flList.count === 1 && flList.rows.get(0)?.name === 'Grim test moved.txt'")
        page.evaluate("() => flOpenView('audio')")
        wait("the length of a song is read", "() => Math.round(flList.rows.get(0)?.seconds) === 60")

        # Changing files, with Windows' own clipboard and Recycle Bin
        page.evaluate("(p) => flGo(p)", str(kinds))
        wait("back in the folder", "() => flIsDir() && [...flList.rows.values()].some((f) => f.name === 'e.png')")
        choose("e.png")
        page.focus("#fl-scroll")
        page.keyboard.press("F2")
        page.fill("#fln-input", "صورة.png")
        page.keyboard.press("Enter")
        wait("rename", "() => flj.done?.job.do === 'rename' && [...flList.rows.values()].some((f) => f.name === 'صورة.png')")
        assert (kinds / "صورة.png").exists() and not (kinds / "e.png").exists()
        choose("صورة.png")
        page.focus("#fl-scroll")
        page.keyboard.press("Control+c")
        wait("copy to the clipboard", "() => $('toast').textContent.includes('copied')")
        page.evaluate("(p) => flGo(p)", str(kinds / "Inside"))
        wait("an empty folder", "() => flList.folder.endsWith('Inside') && !flList.fresh && flList.count === 0")
        page.focus("#fl-scroll")
        page.keyboard.press("Control+v")
        wait("paste", "() => flList.count === 1 && flj.done?.job.do === 'copy'")
        page.keyboard.press("Control+v")
        page.click('[data-clash="keep"]')
        wait("keep both", "() => flList.count === 2")
        assert sorted(f.name for f in (kinds / "Inside").iterdir()) == ["صورة (2).png", "صورة.png"]
        page.focus("#fl-scroll")
        page.keyboard.press("Control+a")
        wait("select all", "() => flList.chosen.size === 2")
        page.keyboard.press("Delete")
        wait("delete", "() => flList.count === 0 && flj.done?.job.do === 'bin'")
        page.click("#flj-undo")
        wait("undo brings them back from the Recycle Bin", "() => flList.count === 2")
        page.evaluate("() => flCloseView('changes')")
        wait("the list of changes", "() => document.querySelectorAll('#fl-history .row').length >= 4")

        # Downloads: what is there moves when asked, and comes back with Undo. A new one has a minute, and is looked for after Storage.
        downloads = home / "Downloads"
        downloads.mkdir(exist_ok=True)
        (downloads / "Grim test تقرير.pdf").write_bytes(b"old")
        page.click('#fl-tabs [data-tab="downloads"]')
        wait("what is in Downloads", "() => so.data?.files.some((f) => f.name === 'Grim test تقرير.pdf' && f.to === 'Documents' && !f.due) && !so.data.on")
        page.evaluate("() => send('dlMove', { names: ['Grim test تقرير.pdf'] })")
        wait("moved to its folder", "() => flj.done?.job.do === 'sort' && !so.data.files.some((f) => f.name === 'Grim test تقرير.pdf')")
        assert (downloads / "Documents" / "Grim test تقرير.pdf").read_bytes() == b"old"
        page.click("#flj-undo")
        wait("put back, and it stays", "() => so.data.files.some((f) => f.name === 'Grim test تقرير.pdf' && f.why === 'back')")
        page.select_option("#so-wait", "1")
        page.click("#so-on")
        wait("sorting is on", "() => so.data.on && so.data.wait === 1")
        (downloads / "Grim test new.zip").write_bytes(b"new")
        wait("a new file has its time", "() => so.data.files.some((f) => f.name === 'Grim test new.zip' && f.due)")
        if shots:
            page.screenshot(path=str(shots / "downloads.png"))

        # Storage
        page.evaluate("() => flCloseView('storage')")
        wait("the drives in Storage", "() => fls.data?.drives.length >= 1")
        page.click("#fls-find")
        wait("duplicates", "() => fls.data.duplicates?.some((g) => g.copies.some((c) => c.name === 'Grim test copy 1.bin'))")
        both = "() => fls.data.duplicates.find((g) => g.copies.some((c) => c.name === 'Grim test copy 1.bin')).copies.map((c) => c.id)"
        page.evaluate(f"() => flJob('bin', ({both})(), {{ extra: true }})")
        wait("both copies can't go", "() => $('toast').textContent.includes('always stays')")
        assert all((home / "Documents" / f"Grim test copy {n}.bin").exists() for n in (1, 2))
        page.evaluate(f"() => flJob('bin', [({both})()[1]], {{ extra: true }})")
        wait("one can", "() => !fls.data.duplicates.some((g) => g.copies.some((c) => c.name === 'Grim test copy 1.bin'))")
        assert sum((home / "Documents" / f"Grim test copy {n}.bin").exists() for n in (1, 2)) == 1
        # Drive C of a build machine takes over ten minutes the first time, with any program: here it starts, counts and can be stopped.
        page.click('#fls-drives [data-scan="C:\\\\"]')
        wait("looking through drive C", "() => fls.data.looking?.what === 'C:\\\\' && fls.data.looking.files > 1000", seconds=60)
        page.click("#fls-look-stop")
        wait("it can be stopped", "() => !fls.data.looking && !fls.data.drives.find((d) => d.root === 'C:\\\\').scanned", seconds=120)
        # Drive D to the end, with something in it to find.
        inside = pathlib.Path("D:\\Grim test drive\\Inside")
        inside.mkdir(parents=True)
        (inside / "large.bin").write_bytes(bytes(30_000_000))
        page.click('#fls-drives [data-scan="D:\\\\"]')
        wait("what fills drive D", "() => fls.map?.here && fls.map.drive === 'D:\\\\' && fls.map.items.some((i) => i.name === 'Grim test drive' && i.size >= 3e7)", seconds=240)
        print("        D: has", page.evaluate("() => `${fls.map.count} files, ${size2(fls.map.size)}, ${flsDrive().closed} folders closed`"))
        page.evaluate("() => flsMap('D:\\\\Grim test drive\\\\Inside')")
        wait("a folder in the map", "() => fls.map.path.endsWith('Inside') && fls.map.items.length === 1 && fls.map.items[0].name === 'large.bin'")
        assert "large.bin" in page.evaluate("() => flsDrive().largest.map((f) => f.name)")
        if shots:
            page.screenshot(path=str(shots / "storage.png"))
        page.click('#fl-tabs [data-tab="downloads"]')
        wait("Downloads sorted itself", "() => so.data.files.every((f) => f.name !== 'Grim test new.zip')", seconds=150)
        assert (downloads / "Archives" / "Grim test new.zip").read_bytes() == b"new" and (downloads / "Grim test تقرير.pdf").exists()
        page.click("#so-on")
        wait("sorting is off", "() => !so.data.on")
        page.evaluate("() => flCloseView()")
        pictures = "fl.totals.find((t) => t.view === 'picture').count"
        there = "fl.places.find((p) => p.id === 'pictures').on"
        before = page.evaluate(f"() => {pictures}")
        in_folder = sum(f.suffix.lower() in (".png", ".jpg") for f in (home / "Pictures").rglob("*") if f.is_file())
        assert in_folder > 0
        page.evaluate("() => send('flPlace', { id: 'pictures', on: false })")
        wait("a folder that is turned off", f"() => !{there} && {pictures} === {before - in_folder}")       # others were pasted into Documents
        page.evaluate("() => send('flPlace', { id: 'pictures', on: true })")
        wait("and on again", f"() => {there} && {pictures} === {before}")
        # the other pages that need the real Windows: apps with their updates, a text shortcut saved, the live internet meter
        page.click('[data-page="apps"]')
        wait("the list of apps", "() => apps.scanned && apps.apps.length > 20", seconds=60)
        wait("updates from winget", "() => appUps.checked && appUps.items.length > 0", seconds=120)
        print("        ", page.evaluate("() => `${apps.apps.length} apps, ${appUps.items.length} updates`"))
        if shots:
            page.screenshot(path=str(shots / "apps.png"))
        # categories: a new one with an app from Start, a portable app, and one that is gone
        def running(name):
            for _ in range(30):
                if name.lower() in subprocess.run(["tasklist", "/fi", f"imagename eq {name}"], capture_output=True, text=True, errors="replace").stdout.lower():
                    subprocess.run(["taskkill", "/f", "/im", name], capture_output=True)
                    return True
                time.sleep(0.5)
            return False
        wait("a portable app with its icon, and one that is gone", "() => mine[0]?.apps.find((a) => a.name === 'Portable')?.icon && mine[0].apps.find((a) => a.name === 'Gone').missing")
        page.click('#ap-tabs [data-tab="mine"]')
        page.click('.mine-app:has-text("Portable")')
        assert running(portable.name), "the portable app didn't open"
        print("ok      the portable app opens")
        page.click("#mine-new"); page.fill("#mc-name", "Grim test new"); page.click("#mc-yes")
        wait("Start's apps", "() => mineAdd?.apps?.length > 5")
        wait("their icons", "() => mineAdd.apps.filter((a) => a.icon).length > mineAdd.apps.length / 2")
        print("        ", page.evaluate("() => mineAdd.apps.map((a) => a.name + ' = ' + a.target).join('; ')")[:3000])
        pick = page.evaluate("() => mineAdd.apps.find((a) => /charmap/i.test(a.target) || a.name === 'Character Map')")
        assert pick, "Character Map isn't in Start"
        page.fill("#ma-search", pick["name"]); page.click(".ma-row >> nth=0")
        if shots:
            page.screenshot(path=str(shots / "my-apps-add.png"))
        page.click("#ma-yes")
        wait("it is in the new category", "() => mine[1]?.name === 'Grim test new' && mine[1].apps.length === 1 && mine[1].apps[0].icon && !mine[1].apps[0].missing")
        if shots:
            page.screenshot(path=str(shots / "my-apps.png"))
        page.click(f'.mine-app:has-text("{pick["name"]}")')
        assert running("charmap.exe"), "the app from Start didn't open"
        print("ok      the app from Start opens")
        assert "Grim test new" in (data / "apps.json").read_text(encoding="utf-8")
        # the converter: a picture chosen in Files, turned into a JPG beside it
        page.evaluate("(p) => { goTo('files'); flGo(p); }", str(kinds))
        wait("the picture to convert", "() => flList.folder.endsWith('Grim test folder') && !flList.fresh && [...flList.rows.values()].some((f) => f.name === 'صورة.png')")
        page.evaluate("() => { const f = [...flList.rows.values()].find((x) => x.name === 'صورة.png'); flList.chosen = new Set([f.id]); flItems().find((x) => x?.text === 'Convert…').run(); }")
        wait("it is on the Converter page", "() => cv.items.length === 1 && cv.items[0].kind === 'picture' && !document.getElementById('page-convert').classList.contains('hidden')")
        page.click('[data-kind="picture"] [data-format="jpg"]'); page.click("#cv-start")
        wait("it is converted", "() => cv.items[0].state === 'done' && cv.items[0].result === 'صورة.jpg' && !cv.busy")
        assert (kinds / "صورة.jpg").read_bytes()[:3] == b"\xff\xd8\xff" and (kinds / "صورة.png").exists()
        if shots:
            page.screenshot(path=str(shots / "convert.png"))
        # the vault: made, a picture and a text go in, shown without being written to the drive, locked, opened again, taken out
        png(kinds / "Grim vault صورة.png", 200, 120, 40, 640, 400)
        (kinds / "Grim vault.txt").write_text("first\n<b>second</b> سطر\n", encoding="utf-8")
        private = {f.name: f.read_bytes() for f in kinds.glob("Grim vault*")}
        page.click('[data-page="vault"]'); wait("no vault yet", "() => vt?.phase === 'none' && vt.place")
        page.fill("#vt-pin1", "grim 246"); page.fill("#vt-pin2", "grim 246")
        if shots:
            page.screenshot(path=str(shots / "vault-new.png"))
        page.click("#vt-make-yes"); wait("the vault and its recovery code", "() => vt.phase === 'open' && vt.code?.length === 29")
        code = page.evaluate("() => vt.code")
        page.fill("#vt-last", code[-5:].lower()); page.click("#vt-seen-form .btn"); wait("the code is saved", "() => vt.codeSaved && !vt.code")
        page.evaluate("(p) => { goTo('files'); flGo(p); }", str(kinds))
        wait("the files for the vault", "() => flList.folder.endsWith('Grim test folder') && !flList.fresh && [...flList.rows.values()].filter((f) => f.name.startsWith('Grim vault')).length === 2")
        page.evaluate("() => { flList.chosen = new Set([...flList.rows.values()].filter((f) => f.name.startsWith('Grim vault')).map((f) => f.id)); flItems().find((x) => x?.text === 'Move to the vault…').run(); }")
        wait("they are in the vault", "() => vtItems.length === 2 && !vt.work")
        assert not list(kinds.glob("Grim vault*")), "the originals are still there"
        vault = pathlib.Path(page.evaluate("() => vt.folder"))
        locked = list(vault.rglob("*.grimlock"))
        assert len(locked) == 2 and not any(b"second" in f.read_bytes() or b"IHDR" in f.read_bytes() for f in locked), locked
        wait("the small picture", "() => document.querySelector('#vt-list img.has')?.naturalWidth > 100")
        page.click('.vt-item:has-text("png") .vt-open'); wait("the picture, large", "() => document.querySelector('#vv-stage img')?.naturalWidth === 640")
        page.click("#vv-next"); wait("the text", "() => document.querySelector('#vv-stage .lines')?.textContent.includes('<b>second</b> سطر')"); page.click("#vv-close")
        if shots:
            page.screenshot(path=str(shots / "vault.png"))
        page.click("#vt-lock"); wait("it is locked", "() => vt.phase === 'locked' && !vtItems.length && !['page-vault', 'vt-view', 'fl-name', 'fl-menu'].some((id) => $(id).outerHTML.includes('Grim vault'))")
        page.evaluate("() => goTo('files')")
        wait("Files doesn't list them any more", "() => !flList.fresh && ![...flList.rows.values()].some((f) => f.name.startsWith('Grim vault')) && !$('page-files').outerHTML.includes('Grim vault')")
        page.click('[data-page="vault"]')
        page.fill("#vt-pin", "wrong 1"); page.click("#vt-open-yes"); wait("a wrong PIN", "() => $('vt-open-problem').textContent.includes(\"isn't your PIN\")")
        page.fill("#vt-pin", "grim 246"); page.click("#vt-open-yes"); wait("open again", "() => vt.phase === 'open' && vtItems.length === 2")
        page.evaluate("() => vtTakeOut(vtItems.map((f) => f.id), { back: true })")
        wait("they are back", "() => !vtItems.length && !vt.work")
        assert len(private) == 2 and {f.name: f.read_bytes() for f in kinds.glob("Grim vault*")} == private, "not what went in"
        page.click("#vt-lock"); wait("locked with its recovery code next", "() => vt.phase === 'locked'")
        page.click("#vt-forgot"); page.fill("#vt-code", code.lower()); page.click("#vt-code-yes"); wait("the code opens it", "() => vt.phase === 'open' && vt.wantsPin")
        assert "Grim vault.txt" not in "".join(f.read_text(encoding="utf-8-sig", errors="replace") for f in (data / "logs").glob("*")), "a private name is in the log"
        # the shutdown timer: its warning is a real window over everything, and Cancel in it stops the timer. Set to lock, in case it doesn't.
        page.evaluate("() => { send('ptSet', { key: 'action', text: 'lock' }); send('ptSet', { key: 'warn', number: 5 }); send('ptStart', { how: 'after', hours: 0, minutes: 4, at: '' }); }")
        wait("the timer warns", "() => pt.on && pt.warning && pt.settings.action === 'lock'")
        press = ("Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes; $a = [Windows.Automation.AutomationElement]; $by = [Windows.Automation.PropertyCondition]; "
                 "$w = $a::RootElement.FindFirst('Children', (New-Object $by $a::NameProperty, 'Grim shutdown timer')); if (!$w) { 'no window'; exit }; "
                 "$w.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }; "
                 "$b = $w.FindFirst('Descendants', (New-Object $by $a::NameProperty, 'NAME')); $b.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()")
        if shots:
            time.sleep(1)
            subprocess.run(["powershell", "-NoProfile", "-Command", "Add-Type -AssemblyName System.Windows.Forms, System.Drawing; $b = [Windows.Forms.SystemInformation]::VirtualScreen; "
                            "$i = New-Object Drawing.Bitmap $b.Width, $b.Height; [Drawing.Graphics]::FromImage($i).CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size); "
                            f"$i.Save('{shots / 'timer-warning.png'}')"], capture_output=True)
        def button(name):
            r = subprocess.run(["powershell", "-NoProfile", "-Command", press.replace("NAME", name)], capture_output=True, text=True, errors="replace")
            print("        ", " | ".join(r.stdout.split("\n")), r.stderr[:600])
            assert "Locking in" in r.stdout and not r.stderr, "the warning's window"
        button("10 more minutes")
        wait("10 more minutes", "() => pt.on && !pt.warning && pt.due - Date.now() > 12 * 60000")
        page.evaluate("() => send('ptSet', { key: 'warn', number: 15 })")
        wait("an earlier warning shows at once", "() => pt.warning")
        button("Cancel")
        wait("Cancel turns it off", "() => !pt.on")
        assert '"Warn":15' in (data / "powertimer.json").read_text(encoding="utf-8")
        page.click('[data-page="shortcuts"]'); page.click("#ts-add")
        page.fill("#ts-keys", ";grim"); page.fill("#ts-text", "typed by Grim"); page.click("#ts-yes")
        wait("a text shortcut", "() => ts.items.some((i) => i.keys === ';grim') && document.getElementById('ts-editor').classList.contains('hidden')")
        assert ";grim" in (data / "shortcuts.json").read_text(encoding="utf-8")
        page.click('[data-page="internet"]')
        wait("the internet page", "() => !net.busy && (net.apps.length > 0 || net.problem)", seconds=60)
        page.click('[data-span="live"]'); page.click("#in-start")
        wait("the live meter", "() => net.live === 'on'", seconds=60)
        subprocess.run(["curl.exe", "-sL", "-o", "NUL", "-m", "25", "https://codeload.github.com/alsh3la/grimdrop/zip/refs/heads/main"])
        wait("an app that downloads", "() => net.liveApps.some((a) => /curl/i.test(a.path || '') && a.received > 1e6)")
        if shots:
            page.screenshot(path=str(shots / "internet.png"))
        page.click("#in-stop"); wait("the meter stopped", "() => !net.live && !net.liveProblem")
        # Capture: Grim hides itself, takes the picture and comes back; then a short recording, which is a real video
        page.click('[data-page="capture"]')
        wait("the newest screenshots", "() => cpItems?.some((f) => f.name === 'Grim test shot.png')")
        page.click("#cp-shoot-all")
        wait("a screenshot", "() => /^Screenshot [\\d. -]+\\.png$/.test(cpItems[0].name) && $('toast').textContent.startsWith('Screenshot saved')")
        wait("its small picture", "() => document.querySelector('.cp-item img')?.naturalWidth > 100 || !document.querySelector('.cp-item .cp-pic').offsetParent")
        assert page.evaluate("() => cp.supported"), "this Windows can't record"
        if shots:
            page.screenshot(path=str(shots / "capture.png"))
        page.click('label:has([data-cp="countdown"])')
        wait("no countdown", "() => cp.settings.countdown === false")
        page.click("#cp-record-all")
        for _ in range(60):                    # not wait(): Grim's window is hidden now, and a hidden page never draws
            if page.evaluate("() => cp.phase === 'on'"):
                break
            time.sleep(0.25)
        else:
            raise SystemExit("FAILED  recording: " + page.evaluate("() => JSON.stringify(cp)"))
        print("ok      recording")
        time.sleep(3)
        page.evaluate("() => send('cpStop')")
        wait("a recording", "() => cp.phase === 'off' && cpItems[0].video && cpItems[0].size > 20000")
        name = page.evaluate("() => cpItems[0].name")
        video = home / "Videos" / "Screen Recordings" / name
        assert b"ftyp" in video.read_bytes()[:16], "not an .mp4"
        print("        ", name, video.stat().st_size, page.evaluate("() => cp.status"))
        assert not errors, errors
finally:
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, POLICY, 0, winreg.KEY_SET_VALUE) as key:
        winreg.DeleteValue(key, "Grim.exe")
    subprocess.run(["taskkill", "/f", "/t", "/pid", str(grim.pid)], capture_output=True)
    for log in sorted((data / "logs").glob("*")):
        print(log.read_text(encoding="utf-8-sig", errors="replace")[-3000:])
