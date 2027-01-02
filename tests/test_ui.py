"""Clicks through Grim's page (Web/) in a browser with the sample data.   python tests/test_ui.py [folder for screenshots]

Needs: pip install playwright && playwright install chromium
"""
import functools
import http.server
import io
import mimetypes
import os
import re
import sys
import threading
import wave

from playwright.sync_api import sync_playwright

WEB = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Web")
PAGES = ["home", "send", "files", "clipboard", "games", "boost", "maint", "git", "music", "countdowns", "shortcuts", "apps", "internet", "convert", "capture", "translate", "remote", "vault", "addons", "settings"]
shots = sys.argv[1] if len(sys.argv) > 1 else None


class Quiet(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(Quiet, directory=WEB))
threading.Thread(target=server.serve_forever, daemon=True).start()
URL = f"http://127.0.0.1:{server.server_port}/index.html"

with sync_playwright() as p:
    page = p.chromium.launch(executable_path=os.environ.get("CHROMIUM") or None, args=["--no-sandbox"]).new_page(viewport={"width": 1240, "height": 800})
    sent, errors = [], []
    # The preview follows the selection a moment later, so it could come after what a test looks for.
    page.on("console", lambda m: None if "flPreview" in m.text or "status of 404" in m.text else (errors if m.type == "error" else sent).append(m.text))
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.on("dialog", lambda d: (errors.append("browser dialog: " + d.message), d.dismiss()))
    # Only Grim itself answers for these addresses.
    page.route("https://*.grim.invalid/**", lambda r: r.fulfill(status=200, body=""))
    # The page of an add-on comes from the add-on's own folder.
    def add_on_files(route):
        add_on, file = re.match(r"https://[^/]+/(.+)-[0-9a-f]{8}/(.+)", route.request.url).groups()
        route.fulfill(path=os.path.join(WEB, "..", "Plugins", add_on, "web", file), headers={"Access-Control-Allow-Origin": "*", "Content-Type": mimetypes.guess_type(file)[0]})
    page.route("https://addons.grim.invalid/**", add_on_files)
    page.on("response", lambda r: r.status >= 400 and not r.url.endswith("/favicon.ico") and errors.append(f"{r.status} {r.url}"))
    page.goto(URL)
    page.wait_for_timeout(300)

    def expect(text, what):
        page.wait_for_timeout(80)
        assert sent and text in sent[-1], f"{what}: expected {text!r}, got {sent[-1] if sent else None!r}"

    # every page and tab, at four sizes: nothing may stick out sideways
    for width in (2560, 1600, 980, 600):
        page.set_viewport_size({"width": width, "height": 800})
        for name in PAGES:
            page.click(f'[data-page="{name}"]')
            tabs = page.locator(f"#page-{name} .tab")
            for i in range(max(1, tabs.count())):
                if tabs.count():
                    tabs.nth(i).click()
                page.wait_for_timeout(60)
                wide = page.evaluate("() => { const m = document.querySelector('.main'); return m.scrollWidth - m.clientWidth; }")
                assert wide <= 0, f"{name} (tab {i}) is {wide}px too wide at {width}"
                gap = page.evaluate("n => { const m = document.querySelector('.main'), r = m.getBoundingClientRect(); const p = document.getElementById('page-' + n).getBoundingClientRect(); return [p.left - r.left, r.left + m.clientWidth - p.right]; }", name)
                assert max(gap) <= 60, f"{name} leaves {gap}px empty at the sides at {width}"
                if shots:
                    page.screenshot(path=os.path.join(shots, f"{width}-{name}-{i}.png"))
    page.set_viewport_size({"width": 1240, "height": 800})
    page.click('[data-page="home"]')
    assert page.inner_text("#r-state") == "Optimal" and page.locator(".wave path").count() == 8 and page.inner_text("#f-power") == "158 W", "the GPU cell shows its readings"
    page.evaluate("() => onMessage({ type: 'stats', stats: { gpuTemp: 88 } })"); assert page.inner_text("#r-state") == "Hot" and page.inner_text("#f-fan") == "–", "what can't be read is a dash"

    # sidebar: collapses to icons, remembers it, and a narrow window does not change the choice
    side = lambda: page.evaluate("() => document.querySelector('.sidebar').offsetWidth")
    page.wait_for_timeout(60)
    assert side() == 216
    page.click("#side-toggle")
    assert side() == 56 and not page.is_visible('[data-page="git"] span')
    assert page.get_attribute('[data-page="git"]', "title") == "Git"
    page.reload(); page.wait_for_timeout(300)
    assert side() == 56, "collapsed must be remembered"
    for name in PAGES:
        page.click(f'[data-page="{name}"]')
        assert page.is_visible(f"#page-{name}"), name
        if shots:
            page.screenshot(path=os.path.join(shots, f"collapsed-{name}.png"))
    page.keyboard.press("Control+b")
    assert side() == 216 and page.get_attribute('[data-page="git"]', "title") is None
    page.set_viewport_size({"width": 600, "height": 800}); page.wait_for_timeout(60)
    page.keyboard.press("Control+b")
    assert side() == 56 and not page.is_visible("#side-toggle")
    page.set_viewport_size({"width": 1240, "height": 800}); page.wait_for_timeout(60)
    assert side() == 216, "a narrow window must not change the choice"

    # sidebar groups: only while editing, by mouse and keyboard, and they survive a restart
    order = lambda: page.evaluate("() => navLayout.map((e) => isGroup(e) ? [e.name, ...e.items] : e)")

    def drag(what, to, part=0.5):
        page.locator(to).scroll_into_view_if_needed()        # the sidebar scrolls when it is full
        a, b = page.locator(what).bounding_box(), page.locator(to).bounding_box()
        page.mouse.move(a["x"] + 40, a["y"] + a["height"] / 2)
        page.mouse.down()
        page.mouse.move(a["x"] + 46, a["y"] + a["height"] / 2 + 8)
        page.mouse.move(b["x"] + 40, b["y"] + b["height"] * part, steps=4)

    default = order()
    assert default == PAGES
    page.set_viewport_size({"width": 1240, "height": 1000})   # every row in view: the mouse aims at boxes
    drag('[data-page="git"]', '[data-page="home"]', 0.1); page.mouse.up()
    assert order() == default, "nothing moves until editing is on"
    page.click('[data-page="settings"]'); page.click("label:has(#side-edit)")
    page.click("#side-add"); expect("key: sidebar", "new group")
    page.fill("#ge-name", "Play & <b>tools</b>"); page.click('#ge-icons [data-icon="game"]')
    page.keyboard.press("Escape")
    assert page.is_hidden("#group-editor")
    drag('[data-page="boost"]', ".group-empty")
    if shots:
        page.screenshot(path=os.path.join(shots, "groups-drag.png"))
    page.mouse.up(); expect("boost", "drop in a group")
    drag('[data-page="maint"]', '[data-page="boost"]', 0.9); page.mouse.up()
    drag('[data-page="music"]', '[data-page="boost"]', 0.1); page.mouse.up()
    assert order()[-2] == ["Play & <b>tools</b>", "music", "boost", "maint"], order()
    assert page.inner_text(".group-btn span") == "Play & <b>tools</b>" and page.is_hidden("#page-boost"), "a drag is not a click"
    drag(".group-btn", '[data-page="send"]', 0.1); page.mouse.up()
    assert order()[1][0].startswith("Play") and order()[2] == "send", order()
    drag('[data-page="git"]', '[data-page="home"]', 0.1); page.keyboard.press("Escape"); page.mouse.up()
    assert order()[0] == "home", "Esc cancels a drag"
    page.focus('[data-page="maint"]')
    page.keyboard.press("Alt+ArrowDown"); assert order()[2] == "maint"
    page.keyboard.press("Alt+ArrowUp"); assert order()[1][-1] == "maint"
    page.keyboard.press("Alt+ArrowUp"); assert order()[1][1:] == ["music", "maint", "boost"], order()
    if shots:
        page.screenshot(path=os.path.join(shots, "groups-editing.png"))
        page.click(".group-edit"); page.screenshot(path=os.path.join(shots, "groups-icon.png")); page.keyboard.press("Escape")
    page.click("#side-done")
    assert not page.is_checked("#side-edit") and page.is_hidden("#side-add") and page.is_hidden(".group-edit")
    made = order()
    page.keyboard.press("Control+2"); assert page.is_visible("#page-music"), "Ctrl+number follows the sidebar"
    if shots:
        page.screenshot(path=os.path.join(shots, "groups-open.png"))
    page.click(".group-btn"); assert page.is_hidden('[data-page="music"]')
    page.reload(); page.wait_for_timeout(300)
    assert order() == made and page.is_hidden('[data-page="music"]'), "groups must be remembered"
    # collapsed to icons: the group's pages open beside it
    page.keyboard.press("Control+b"); page.click(".group-btn")
    if shots:
        page.screenshot(path=os.path.join(shots, "groups-mini.png"))
    page.click('#device-menu button:text-is("Maintenance")')
    assert page.is_visible("#page-maint") and page.is_hidden("#device-menu")
    page.keyboard.press("Control+b")
    # what Grim has saved wins; an old state still on its way does not undo a change; bad data is repaired
    page.evaluate("""() => { const s = JSON.stringify({ v: 1, items: ["settings", "home", "home", "gone", 5, null, { name: "", icon: "constructor", items: ["git", "git"] }] });
        onMessage({ ...state, sidebar: s }); }""")
    assert order() == ["send", "files", "clipboard", "games", "boost", "maint", "music", "countdowns", "shortcuts", "apps", "internet", "convert", "capture", "translate", "remote", "vault", "addons", "settings", "home", ["Group", "git"]], order()
    assert page.evaluate("() => navLayout.at(-1).icon") == "folder"
    page.click(".group-btn"); page.evaluate("() => onMessage(state)")
    assert page.is_hidden('[data-page="git"]'), "an old state must not reopen the group"
    # removing a group keeps its pages, and Reset goes back to the start
    page.keyboard.press("Control+k"); page.keyboard.type("edit the sidebar"); page.keyboard.press("Enter")
    page.click(".group-edit"); page.click("#ge-remove")
    assert order()[-1] == "git" and page.locator(".nav-group").count() == 0
    page.click("#side-reset"); page.click("#ask-yes"); expect("value: }", "reset")
    assert order() == default
    page.click("#side-done")
    page.set_viewport_size({"width": 1240, "height": 800})

    # files: counted only while the page is open, a tile opens its list, and a long list keeps few rows in the page
    page.keyboard.press("Control+3"); expect("flWatch {on: true}", "watch the files")
    assert page.locator("#fl-tiles .fl-tile").count() == 8 and "1,246 files in 7 folders" in page.inner_text("#fl-sub")
    page.click('#fl-recent [data-id="3"] .row-title'); expect("flOpen {ids: Array(1)}", "open a recent file")
    page.click('#fl-recent [data-id="3"] [data-show]'); expect("flShow", "show a recent file")
    page.click('[data-view="picture"]'); page.wait_for_timeout(120)
    assert page.is_hidden("#fl-overview") and page.inner_text("#fl-list-sub").startswith("1,239 files") and page.is_disabled('[data-do="flSend"]')
    names = lambda: page.evaluate("() => [...document.querySelectorAll('.fl-row')].sort((a, b) => a.dataset.i - b.dataset.i).map((r) => r.querySelector('.row-title')?.textContent)")
    chosen = lambda: page.evaluate("() => [...flList.chosen]")
    assert names()[:3] == ["IMG_4821.HEIC", "Screenshot 2026-12-20 <b>.png", "Photo 0001.jpg"] and len(names()) < 40, names()
    page.click(".fl-row >> nth=2"); page.click(".fl-row >> nth=4", modifiers=["Shift"]); page.click(".fl-row >> nth=0", modifiers=["Control"])
    assert sorted(chosen()) == [1, 100, 101, 102] and page.is_disabled('[data-do="flOpen"]')
    page.click('[data-do="flSend"]'); expect("flSend {ids: Array(4)}", "send several")
    page.click('[data-do="flShelf"]'); expect("flShelf", "shelf")
    page.keyboard.press("End"); page.wait_for_timeout(200)
    assert names()[-1] == "Photo 1237.jpg" and chosen() == [1336], chosen()
    page.keyboard.press("ArrowUp"); assert chosen() == [1335], chosen()
    page.keyboard.press("Enter"); expect("flOpen", "open with Enter")
    page.wait_for_timeout(150); assert "4032 × 3024" in page.inner_text("#fl-prev"), "the preview follows"
    page.keyboard.press("Control+Shift+C"); expect("flCopy", "copy the path")
    page.dblclick(".fl-row >> nth=8"); expect("flOpen", "open with a double click")
    page.click('[data-sort="name"]'); page.wait_for_timeout(80)
    assert names()[0] == "IMG_4821.HEIC" and names()[1] == "Photo 0001.jpg" and page.evaluate("() => $('fl-scroll').scrollTop") == 0
    page.click('[data-sort="name"]'); page.wait_for_timeout(80); assert names()[0].startswith("Screenshot")
    page.fill("#fl-q", "photo 12"); page.wait_for_timeout(300)
    assert names()[0] == "Photo 1237.jpg" and "70 files" in page.inner_text("#fl-list-sub"), page.inner_text("#fl-list-sub")
    page.fill("#fl-q", "nothing like it"); page.wait_for_timeout(300); assert page.inner_text("#fl-empty") == "Nothing matches."
    page.keyboard.press("Escape"); page.wait_for_timeout(300); assert len(names()) > 5
    page.select_option("#fl-folder", label="Received files"); page.wait_for_timeout(80); assert names() == ["IMG_4821.HEIC"]
    # new files arrive while a list is open: it is asked for again and keeps its place; an answer to an older question is ignored
    page.evaluate("() => onMessage({ ...fl, revision: 2 })"); expect("flList", "refresh")
    page.evaluate("() => onMessage({ type: 'fileList', token: flList.token - 1, revision: 3, offset: 0, count: 0, bytes: 0, rows: [] })")
    page.wait_for_timeout(60); assert names() == ["IMG_4821.HEIC"]
    page.focus("#fl-scroll"); page.keyboard.press("Escape"); assert page.is_visible("#fl-overview")
    page.click("#fl-choose"); page.click('[data-place="music"]'); expect("flPlace {id: music, on: false}", "turn a folder off")
    page.click("#fl-place-list [data-remove]"); expect("flRemove", "remove a folder")
    page.click("#fl-add"); expect("flAdd", "add a folder")
    page.keyboard.press("Escape"); assert page.is_hidden("#fl-places")
    page.keyboard.press("Control+k"); page.keyboard.type("files › audio"); page.keyboard.press("Enter"); page.wait_for_timeout(80)
    assert page.inner_text("#fl-title") == "Audio" and names() == ["Desert Lights"]
    page.click('[data-page="files"]'); assert page.is_visible("#fl-overview"), "the sidebar leads back to the overview"
    # folders: the tree, the path, back, up, typing a name, a folder that can't be opened
    page.click('#fl-tabs [data-tab="dir"]'); page.wait_for_timeout(80)
    page.click('#fl-side [title$="Downloads"]'); page.wait_for_timeout(80)
    assert names() == ["Grim", "Old", "Invoice December.pdf", "setup-x64.exe"] and page.inner_text("#fl-path button:last-child") == "Downloads", names()
    page.focus("#fl-scroll"); page.keyboard.press("s"); page.wait_for_timeout(80); assert chosen() == [6], chosen()
    page.dblclick(".fl-row >> nth=0"); page.wait_for_timeout(80); assert names() == ["IMG_4821.HEIC"]
    page.keyboard.press("Alt+ArrowLeft"); page.wait_for_timeout(80); assert len(names()) == 4 and page.is_enabled("#fl-fwd")
    page.click(".fl-row >> nth=1"); page.keyboard.press("Enter"); page.wait_for_timeout(80); assert "doesn't let you" in page.inner_text("#fl-empty")
    page.keyboard.press("Backspace"); page.wait_for_timeout(80); assert len(names()) == 4
    page.click('#fl-path button >> nth=0'); page.wait_for_timeout(60); assert page.evaluate("() => flList.folder") == "C:\\"
    page.click('#fl-side [data-twist$="Pictures"]'); page.wait_for_timeout(80); assert page.locator('#fl-side [title$="Screenshots"]').count() == 1
    page.evaluate("() => onMessage({ type: 'fileGo', path: 'C:\\\\Users\\\\rs\\\\Documents' })"); page.wait_for_timeout(80); assert names() == ["save.dat"], names()
    # preview: text stays text; the large view goes through the list and closes
    page.click(".fl-row >> nth=0"); page.wait_for_timeout(200)
    assert "<b>second</b> line" in page.inner_text("#fl-prev .lines") and page.locator("#fl-prev .lines b").count() == 0
    for large in (False, True):
        if large: page.keyboard.press("Space"); page.wait_for_timeout(80)
        page.evaluate("() => onMessage({ type: 'filePreview', id: flv.id, how: 'none', note: 'It is <b>gone</b>.' })"); page.wait_for_timeout(50)
        assert "It is <b>gone</b>." in page.inner_text("#fl-view" if large else "#fl-prev")
    page.keyboard.press("Escape"); assert page.is_hidden("#fl-view")
    page.keyboard.press("Space"); page.wait_for_timeout(80); assert page.is_visible("#fl-view") and page.inner_text("#fv-name") == "save.dat"
    page.keyboard.press("Escape"); assert page.is_hidden("#fl-view")
    # screenshots by day as pictures, music by artist in the player
    page.click('#fl-tabs [data-tab="shots"]'); page.wait_for_timeout(80)
    assert page.locator(".fl-cell").count() == 1 and page.locator(".fl-part").count() == 1
    page.click(".fl-row", button="right"); page.click('#fl-menu button:has-text("Not a screenshot")'); expect("flShot {ids: Array(1), on: false}", "not a screenshot")
    page.click('#fl-tabs [data-tab="audio"]'); page.wait_for_timeout(80); assert page.inner_text(".fl-part b") == "Nora Vale" and names() == ["Desert Lights"], names()
    page.evaluate("() => { flPlay(flList.rows.get(0)); }"); assert page.is_visible("#fl-player") and page.inner_text("#fp-title") == "Desert Lights"
    page.evaluate("() => flpStop()"); page.wait_for_timeout(50); assert page.is_hidden("#fl-player")
    # a song started beside the list plays in the player, and goes on through another file, tab and page
    quiet = io.BytesIO()
    with wave.open(quiet, "wb") as w: w.setnchannels(1); w.setsampwidth(1); w.setframerate(8000); w.writeframes(b"\x80" * 8000 * 30)
    page.route("https://files.grim.invalid/raw/5?*", lambda r: r.fulfill(status=200, content_type="audio/wav", body=quiet.getvalue()))
    song = lambda: page.evaluate("() => [!flpAudio.paused, flpAudio.currentTime, flpNow()?.name]")
    page.click(".fl-row >> nth=0"); page.wait_for_timeout(200); assert page.inner_text("#fl-prev [data-song]") == "Play"
    page.click("#fl-prev [data-song]"); page.wait_for_timeout(500); last = song()
    assert last[0] and last[1] > 0 and page.inner_text("#fl-prev [data-song]") == "Pause", last
    for go in ('#fl-tabs [data-tab="dir"]', ".fl-row >> nth=0", '#fl-tabs [data-tab="overview"]', '[data-page="home"]', '[data-page="games"]', '[data-page="files"]', '#fl-tabs [data-tab="audio"]'):
        page.click(go); page.wait_for_timeout(200); now = song()
        on_home = page.is_visible("#page-home")
        assert now[0] and now[1] > last[1] and now[2] == "Desert Lights.flac" and page.is_visible("#fl-player") != on_home, f"the song stopped at {go}: {last} then {now}"
        assert not on_home or page.inner_text("#hm-body .player-title") == "Desert Lights", "Home's Music card shows it instead"
        last = now
    page.click(".fl-row >> nth=0"); page.wait_for_timeout(200); page.click("#fl-prev [data-song]"); page.wait_for_timeout(100)
    assert not song()[0] and song()[1] >= last[1] and page.inner_text("#fl-prev [data-song]") == "Play", "the same button pauses and keeps the place"
    page.focus("#fl-scroll"); page.keyboard.press("Space"); page.wait_for_timeout(200); page.keyboard.press("Space"); page.wait_for_timeout(200)
    assert song()[0] and song()[1] >= last[1] and page.is_visible("#fl-view"), "Space in the large view goes on with it"
    page.click("#fp-play", trial=True, timeout=2000)          # the player is not covered
    if shots: page.screenshot(path=os.path.join(shots, "song-large.png"))
    page.keyboard.press("Escape"); page.wait_for_timeout(150); assert song()[0]
    if shots: page.screenshot(path=os.path.join(shots, "song.png"))
    page.click("#fp-close"); page.wait_for_timeout(50); assert page.is_hidden("#fl-player") and page.inner_text("#fl-prev [data-song]") == "Play"
    # every file, also the ones that were never on the screen; stars and tags
    page.click('#fl-tabs [data-tab="overview"]'); page.click('[data-view="picture"]'); page.wait_for_timeout(80); page.focus("#fl-scroll")
    page.keyboard.press("Control+a"); page.wait_for_timeout(120); assert "1,239 selected" in page.inner_text("#fl-chosen"), page.inner_text("#fl-chosen")
    page.click(".fl-row >> nth=0"); page.keyboard.press("Control+d"); expect("flStar {ids: Array(1), on: true}", "star")
    page.click("#fl-more"); page.click('#fl-menu button:has-text("Tags")'); page.click('#fl-menu button:has-text("Bills")'); expect("flTag {ids: Array(1), tag: Bills, on: true}", "tag")
    page.click('#fl-grid'); page.select_option("#fl-group", "day"); page.wait_for_timeout(120); page.keyboard.press("Tab"); page.focus("#fl-scroll")
    for key in ("End", "Home"): page.keyboard.press(key); page.wait_for_timeout(200)
    assert chosen() == [1], chosen()
    page.keyboard.press("ArrowDown"); assert chosen() == [7], "down goes to the next day"
    page.click('#fl-grid'); page.select_option("#fl-group", "")
    page.click('#fl-tabs [data-tab="overview"]'); page.click("#fl-tag-new"); page.fill("#fln-input", "bills"); page.click("#fln-yes"); assert "already" in page.inner_text("#fln-error")
    page.fill("#fln-input", "Taxes"); page.click("#fln-colors button >> nth=2"); page.click("#fln-yes"); expect("flTagSave {was: null, name: Taxes, color: #2DD4BF}", "new tag")
    page.click('[data-view="tag:Bills"]'); page.wait_for_timeout(80); assert names() == ["Invoice December.pdf"] and page.inner_text("#fl-title") == "Bills"
    page.click('#fl-tabs [data-tab="overview"]'); page.click("#fl-coll-new"); page.fill("#flc-name", "Big"); page.select_option('#flc-tests [data-f="what"]', "size"); page.fill('#flc-tests [data-f="value"]', "500"); page.wait_for_timeout(250)
    assert page.inner_text("#flc-count") == "3 files now"
    page.click("#flc-yes"); expect("flCollSave {id: , name: Big, icon: folder, pinned: true, any: false", "save a collection")
    # storage: the map goes into a folder, extra copies can be ticked but never the oldest, and go to the bin
    page.click('#fl-tabs [data-tab="storage"]'); page.wait_for_timeout(120)
    assert page.locator(".fls-block").count() >= 7 and "could be freed" in page.inner_text("#fls-sub") and page.is_hidden("#fls-bar")
    page.click('.fls-block >> nth=0'); expect("flMap {drive: C:\\, path: C:\\Games}", "into a folder")
    page.click("#fls-as-list"); assert page.locator("#fls-map .row").count() == 9
    page.click('#fls-tick'); assert page.locator("#fls-dup input:checked").count() == 3 and not page.is_checked("#fls-dup input >> nth=0") and "3 files" in page.inner_text("#fls-chosen")
    assert page.locator("#fls-lists .locked input:disabled").count() == 1
    page.click("#fls-go"); expect("flJob {do: bin, ids: Array(3), extra: true}", "clean up")
    assert page.is_hidden("#fls-bar") and page.is_visible("#flj-undo")
    # downloads that sort themselves: off at first, what came back isn't ticked, a rule needs a folder
    page.click('#fl-tabs [data-tab="downloads"]'); expect("dlShow {on: true}", "look in Downloads"); page.wait_for_timeout(80)
    assert not page.is_checked("#so-on") and page.locator("#so-files .row").count() == 6 and page.locator("#so-files input:checked").count() == 4, page.inner_text("#so-files")
    assert "<b>4K</b>" in page.inner_text("#so-files") and page.is_disabled('[data-name="photos.zip"]') and "Documents › Bills" in page.inner_text("#so-rules")
    page.click('[data-name="setup-x64.exe"]'); assert "3 files" in page.inner_text("#so-chosen"); page.click("#so-go"); expect("dlMove {names: Array(3)}", "move what is there")
    page.click("#so-on"); expect("dlOn {on: true}", "turn it on"); page.wait_for_timeout(80); assert "Moves in 6 minutes" in page.inner_text("#so-files")
    page.select_option("#so-wait", "60"); expect("dlWait {minutes: 60}", "wait longer")
    page.click('#so-rules [data-id="video"] .switch'); expect("dlRule {id: video, on: true}", "a rule on"); page.click('#so-rules [data-id="picture"] [data-change]'); expect("dlFolder {id: picture}", "another folder")
    page.click("#so-add"); page.fill("#so-words", "receipt"); page.keyboard.press("Enter"); assert "Choose a folder" in page.inner_text("#so-problem")
    page.keyboard.press("Control+1"); assert page.is_visible("#so-editor"), "shortcuts wait for the dialog"
    page.click("#so-folder"); page.wait_for_timeout(60); assert "Bills" in page.inner_text("#so-folder") and page.is_hidden("#so-problem")
    page.click("#so-yes"); expect("dlPut {id: , words: receipt, endings: , to: C:\\Users\\rs\\Documents\\Bills}", "save a rule"); page.wait_for_timeout(60); assert page.is_hidden("#so-editor")
    page.click('#so-rules [data-id="r2"] [data-change]'); assert page.is_hidden("#so-folder") and page.is_visible("#so-delete"); page.click("#so-delete"); expect("dlRemove {id: r2}", "delete a rule")
    page.click("#so-changes"); expect("flHistory", "what was done"); assert "dlShow {on: false}" in sent[-2], sent[-2]; assert page.is_visible("#fl-changes")
    # changes, with undo
    page.click('#fl-tabs [data-tab="changes"]'); page.wait_for_timeout(80)
    assert page.locator("#fl-history .row").count() == 4 and page.locator("#fl-history [data-undo]").count() == 3
    page.click("#fl-history [data-undo] >> nth=0"); expect("flUndo {id: 4}", "undo")
    # changing files in a folder: names, clipboard, a taken name, a second folder, dragging
    page.click('#fl-tabs [data-tab="dir"]'); page.click('#fl-side [title$="Downloads"]'); page.wait_for_timeout(120)
    page.click(".fl-row >> nth=2"); page.keyboard.press("F2")
    assert page.evaluate("() => { const i = $('fln-input'); return i.value.slice(i.selectionStart, i.selectionEnd); }") == "Invoice December", "the ending stays"
    page.fill("#fln-input", "a:b"); page.click("#fln-yes"); assert "can’t have" in page.inner_text("#fln-error")
    page.fill("#fln-input", "Bill.pdf"); page.keyboard.press("Enter"); expect("flJob {do: rename, ids: Array(1), names: Array(1)}", "rename")
    page.focus("#fl-scroll"); page.keyboard.press("Control+x"); expect("flClip {ids: Array(1), cut: true}", "cut")
    page.keyboard.press("Control+v"); expect("flPaste {to: C:\\Users\\rs\\Downloads}", "paste")
    page.keyboard.press("Delete"); expect("flJob {do: bin, ids: Array(1)}", "delete")
    page.keyboard.press("Control+z"); expect("flUndo", "undo with the keyboard")
    page.keyboard.press("Control+Shift+n"); page.keyboard.press("Enter"); expect("flJob {do: make, ids: Array(0), to: C:\\Users\\rs\\Downloads", "new folder")
    page.focus("#fl-scroll"); page.keyboard.press("Control+a"); page.wait_for_timeout(120); page.keyboard.press("F2")
    page.select_option("#flm-how", "number"); page.fill("#flm-base", "Item"); assert "Item 3.pdf" in page.inner_text("#flm-list") and "4 names will change" in page.inner_text("#flm-count")
    page.select_option("#flm-how", "add"); page.fill("#flm-after", "?"); assert page.is_disabled("#flm-yes"); page.fill("#flm-after", " old"); page.click("#flm-yes"); expect("flJob {do: rename, ids: Array(4), names: Array(4)}", "rename several")
    page.click("#fl-more"); page.click('#fl-menu button:has-text("Open a second folder")'); page.wait_for_timeout(80)
    page.evaluate("() => fl2Go('C:\\\\Users\\\\rs\\\\Pictures')"); page.wait_for_timeout(80); assert page.locator(".fl2-row").count() == 2 and page.is_hidden("#fl-prev")
    page.click(".fl-row >> nth=3")
    a, b = page.locator(".fl-row >> nth=2").bounding_box(), page.locator(".fl2-row >> nth=1").bounding_box()
    page.mouse.move(a["x"] + 90, a["y"] + 20); page.mouse.down(); page.mouse.move(a["x"] + 110, a["y"] + 30); page.mouse.move(b["x"] + 50, b["y"] + 12)
    assert "move to Pictures › Trips" in page.inner_text("#fl-ghost"), page.inner_text("#fl-ghost"); page.mouse.up(); expect("flJob {do: move, ids: Array(1), to: C:\\Users\\rs\\Pictures\\Trips}", "drag to a folder")
    assert chosen() == [3] and page.is_hidden("#fl-ghost"), chosen()
    page.mouse.move(a["x"] + 90, a["y"] + 20); page.mouse.down(); page.mouse.move(b["x"] + 50, b["y"] + 12); page.keyboard.press("Escape"); page.mouse.up(); assert page.is_hidden("#fl-ghost") and "flJob" in sent[-1] and "Trips" in sent[-1], "Escape ends dragging"
    page.click("#fl2-copy"); page.wait_for_timeout(120); assert page.is_visible("#fl-clash") and "Invoice December.pdf" in page.inner_text("#flx-title")
    page.click('[data-clash="replace"]'); expect("clash: replace", "a name that is taken")
    page.click("#fl2-close"); assert page.is_hidden("#fl-second")
    page.evaluate("() => onMessage({ type: 'fileJob', now: { id: 1, do: 'copy', what: 'big.bin', where: 'C:\\\\x', name: 'big.bin', done: 5e8, total: 1e9, paused: false, waiting: 1 } })")
    assert page.is_visible("#fl-job") and "1 more waiting" in page.inner_text("#flj-sub"); page.click("#flj-pause"); expect("flPause {on: true}", "pause"); page.click("#flj-stop"); expect("flStop", "stop")
    page.evaluate("() => onMessage({ type: 'fileJob', now: null })"); page.evaluate("() => onMessage({ type: 'fileJobDone', job: { id: 9, do: 'bin', what: '2 items', where: '', state: 'partly', done: 1, failed: 1, canUndo: true }, problems: ['a <b>.txt: It is open in another program.'], more: 0 })")
    assert "a <b>.txt" in page.inner_text("#flj-problems"); page.click("#flj-close"); assert page.is_hidden("#fl-job")
    page.click('#fl-tabs [data-tab="overview"]')
    page.evaluate("() => onMessage({ ...fl, scanning: true, places: [], recent: [], totals: [] })")
    assert page.is_visible("#fl-spin") and page.is_disabled("#fl-rescan") and "as Grim finds them" in page.inner_text("#fl-none")
    page.keyboard.press("Control+1"); expect("flWatch {on: false}", "stop counting")

    # Home: its cards, and the page as it was saved
    page.set_viewport_size({"width": 1240, "height": 1500})
    cards = lambda: page.evaluate("() => hb.cards.map((c) => c.id)")
    size = lambda name: page.evaluate("n => { const c = hb.cards.find((x) => x.id === n); return [c.w, c.h]; }", name)
    page.click('[data-page="home"]'); page.wait_for_timeout(300)
    everyday = ["quick", "gpu", "music", "devices", "displays", "game", "countdowns", "pc", "recent"]
    assert cards() == everyday and page.locator("#board > .hc:visible").count() == 9 and page.locator("#board .grip:visible").count() == 0
    apart = """() => { const r = [...document.querySelectorAll('#board > .hc:not(.hidden)')].map((e) => e.getBoundingClientRect());
        return r.every((a, i) => r.every((b, j) => i >= j || a.right <= b.left + 1 || b.right <= a.left + 1 || a.bottom <= b.top + 1 || b.bottom <= a.top + 1)); }"""
    assert page.evaluate(apart), "cards never lie on each other"
    # moving with the mouse, only while editing
    still = lambda: page.wait_for_function("() => !$('board').getAnimations({ subtree: true }).length")      # the mouse aims at boxes, so they must have stopped sliding
    def grab(name, to, where=None):
        still()
        a, b = page.locator(f'[data-card="{name}"] {where or ".hc-h h2"}').bounding_box(), page.locator(f'[data-card="{to}"]').bounding_box()
        page.mouse.move(a["x"] + 12, a["y"] + 10); page.mouse.down(); page.mouse.move(a["x"] + 20, a["y"] + 20); page.mouse.move(b["x"] + 30, b["y"] + 24, steps=4)
    grab("music", "gpu"); page.mouse.up(); page.click('[data-page="home"]'); assert cards() == everyday, "nothing moves until Edit Home"
    page.click("#hb-edit"); assert page.is_visible("#hb-done") and page.is_disabled("#hb-undo") and page.evaluate("() => document.querySelector('[data-card=gpu] .hc-b').inert")
    grab("music", "gpu"); assert page.locator(".spot").count() == 1
    if shots: page.screenshot(path=os.path.join(shots, "home-drag.png"))
    page.mouse.up(); expect("key: home", "moving is saved"); page.wait_for_timeout(250)
    assert cards()[:3] == ["quick", "music", "gpu"] and page.evaluate(apart), cards()
    grab("gpu", "quick"); page.keyboard.press("Escape"); page.mouse.up(); assert cards()[1:3] == ["music", "gpu"], "Esc cancels a drag"
    # resizing, and undo
    still(); corner = page.locator('[data-card="music"] .size').bounding_box(); page.mouse.move(corner["x"] + 30, corner["y"] + 30); page.mouse.down()
    page.mouse.move(corner["x"] - 200, corner["y"] + 130, steps=4); page.mouse.up(); page.wait_for_timeout(250); assert size("music") == [1, 4] and page.evaluate(apart), size("music")
    page.mouse.move(corner["x"], corner["y"]); page.keyboard.press("Control+z"); assert size("music") == [2, 3]
    page.click("#hb-undo"); assert cards() == everyday; expect("key: home, value: }", "the first Home again")
    # by keyboard
    page.focus('[data-card="gpu"]'); still(); page.keyboard.press("ArrowRight"); assert cards()[1:3] == ["music", "gpu"]
    assert page.evaluate("() => $('board').getAnimations({ subtree: true }).length"), "cards slide to their new place"
    page.keyboard.press("Shift+ArrowLeft"); page.keyboard.press("Shift+ArrowDown"); assert size("gpu") == [1, 4], size("gpu")
    page.keyboard.press("Shift+ArrowLeft"); assert size("gpu") == [1, 4], "not smaller than it can show"
    page.keyboard.press("Delete"); assert "gpu" not in cards() and "removed" in page.inner_text("#toast"); page.keyboard.press("Control+z"); assert "gpu" in cards()
    # adding: only what isn't there yet; a free place gives its size
    page.click("#hb-add"); assert page.is_disabled('[data-new="gpu"]') and page.is_visible('[data-new="mic"]')
    page.keyboard.press("Control+2"); assert page.is_visible("#page-home"), "shortcuts wait for the list"
    page.keyboard.press("Escape"); assert page.is_hidden("#adder") and page.evaluate("() => document.activeElement.id") == "hb-add"
    for name in ("mic", "internet", "storage", "clip", "git", "wish", "capture", "awake", "timer", "remote"):
        page.click("#hb-add"); page.click(f'[data-new="{name}"]'); assert cards()[-1] == name and page.is_hidden("#adder")
    page.click("#hb-done"); page.wait_for_timeout(300)
    assert page.evaluate(apart) and page.is_hidden("#hb-done") and page.locator(".hole").count() == 0
    # what the cards show and do
    text = lambda name: page.inner_text(f'[data-card="{name}"]')
    assert "Down today" in text("internet") and page.locator(".vbars i").count() == 7 and "Windows (C:)" in text("storage") and "Lowest price ever" in text("wish"), text("internet")
    assert "Flight to Istanbul" in text("countdowns") and "6 changed files" in text("git") and "<b>Racer</b>" in text("wish")
    page.click("#hc-mic"); expect("micToggle", "mute"); page.click('[data-hcap="shot"]'); expect("cpShoot {whole: false}", "screenshot"); page.click('[data-hcap="record"]'); expect("cpRecord {whole: false}", "record")
    page.evaluate("() => onMessage({ ...cp, phase: 'on' })"); page.click('[data-hcap="stop"]'); expect("cpStop", "stop recording"); page.evaluate("() => onMessage({ ...cp, phase: 'off' })")
    assert "rs-iphone connected" in text("remote") and page.is_visible("#hc-remote .hc-qr"); page.click("[data-hrc]"); expect("rcTurn {on: false}", "remote control off")
    page.evaluate("() => { window.rcWas = rc; onMessage({ ...rc, on: false, links: [], guests: [] }); }"); page.click("[data-hrc]"); expect("rcTurn {on: true}", "and on")
    page.evaluate("() => onMessage({ ...rc, version: null })"); assert "Set it up" in text("remote"); page.evaluate("() => onMessage(rcWas)")
    # the shutdown timer: its card
    page.fill("#hc-pt-h", "2"); page.fill("#hc-pt-m", "15"); page.click("#hc-pt-start"); expect("ptStart {how: after, hours: 2, minutes: 15", "start the shutdown timer")
    page.select_option("#hc-pt-action", "sleep"); expect("ptSet {key: action, text: sleep}", "what happens")
    page.evaluate("() => { window.ptWas = pt; onMessage({ ...pt, on: true, due: Date.now() + 8100e3 }); }"); assert "2:1" in text("timer") and "Shuts down at" in text("timer") and page.is_hidden("#hc-pt-start") and page.evaluate("() => { const e = document.querySelector('.hc-pt'); return e.scrollHeight <= e.clientHeight; }"), text("timer")
    if shots: page.locator('[data-card="timer"]').screenshot(path=os.path.join(shots, "timer-card-on.png"))
    page.click('[data-card="timer"] [data-ptadd]'); expect("ptAdd {minutes: 15}", "more time"); page.click("#hc-pt-stop"); expect("ptStop", "cancel the timer")
    page.evaluate("() => onMessage(ptWas)")
    page.click("#hc-pt-more"); assert page.is_visible("#pt"); page.keyboard.press("Escape")
    assert page.evaluate("() => { const e = document.querySelector('.hc-pt'); return e.scrollHeight <= e.clientHeight; }"), "the timer fits in its card"
    page.click("[data-hclip] >> nth=0"); expect("clipCopy {id: a}", "copy again")
    page.evaluate("() => onMessage({ ...library, games: library.games.map((g) => ({ ...g, playing: false })) })"); page.click("[data-hplay]"); expect("gamesPlay {key: ", "play the last game")
    page.click("[data-hwish] >> nth=0"); assert page.is_visible("#wl-list"); page.click('[data-page="home"]')
    page.click('[data-card="git"] .hc-go'); assert page.is_visible("#page-git"); page.click('[data-page="home"]')
    if shots: page.wait_for_timeout(250); page.screenshot(path=os.path.join(shots, "home-all.png"))
    # narrow windows have two columns and their own sizes; it is all there again after a restart
    page.set_viewport_size({"width": 800, "height": 1500}); page.wait_for_timeout(300); assert page.evaluate("() => hb.cols") == 2 and page.evaluate(apart)
    page.set_viewport_size({"width": 1240, "height": 1500}); kept = cards()
    page.reload(); page.wait_for_timeout(300); assert cards() == kept and len(kept) == 19
    # what Grim has saved wins; an old state on its way doesn't undo a change; bad data is repaired
    page.evaluate("""() => { const items = [{ id: "music", w: 9, h: 0, nw: "x", nh: 2 }, { id: "music" }, { id: "gone" }, null, 5, { id: "constructor" }, { id: "gpu", w: 2, h: 3, nw: 2, nh: 3 }];
        onMessage({ ...state, home: JSON.stringify({ v: 1, items }) }); }""")
    assert cards() == ["music", "gpu"] and size("music") == [4, 2], (cards(), size("music"))
    before = page.evaluate("() => hb.fromApp"); page.click("#hb-edit"); page.click('[data-rm="gpu"]'); page.evaluate("t => onMessage({ ...state, home: t })", before); assert cards() == ["music"]
    page.click('[data-rm="music"]'); assert page.is_visible(".empty-home"); page.click(".empty-home button"); page.click('[data-ready="Gaming"]'); assert cards()[0] == "game" and size("game") == [2, 4]
    page.click("#hb-add"); page.click('[data-ready="Everyday"]'); expect("key: home, value: }", "ready Home"); page.click('[data-page="music"]'); page.click('[data-page="home"]'); assert page.is_hidden("#hb-done"), "leaving ends editing"
    page.evaluate("() => onMessage({ ...state, home: '{broken' })"); assert cards() == everyday
    page.click('[data-page="git"]'); page.evaluate("""() => onMessage({ ...state, home: '{"v":1,"items":[{"id":"pc","w":4,"h":2,"nw":2,"nh":2}]}' })"""); page.click('[data-page="home"]'); page.wait_for_timeout(300)
    assert page.locator("#board > .hc:visible").count() == 1 and page.locator('[data-card="pc"]').bounding_box()["width"] > 900, "a layout that came while another page was open"
    page.evaluate("() => onMessage({ ...state, home: '' })"); assert cards() == everyday
    # the graphics card and the PC are only measured for a card you can see
    page.click('[data-page="git"]'); assert any("watchStats {on: false}" in x for x in sent[-6:]), sent[-6:]
    page.set_viewport_size({"width": 1240, "height": 800})

    # Music on this PC: search, queue, playlists
    quiet = io.BytesIO()
    with wave.open(quiet, "wb") as w: w.setnchannels(1); w.setsampwidth(1); w.setframerate(8000); w.writeframes(b"\x80" * 8000 * 30)
    def part(r):                                             # in parts, as Grim sends it, so the player can jump
        start, size = int(re.match(r"bytes=(\d+)", r.request.headers.get("range", "bytes=0-")).group(1)), len(quiet.getvalue())
        r.fulfill(status=206, content_type="audio/wav", headers={"Accept-Ranges": "bytes", "Content-Range": f"bytes {start}-{size - 1}/{size}"}, body=quiet.getvalue()[start:])
    page.route("https://files.grim.invalid/raw/*", part)
    page.click('[data-page="music"]'); page.click('[data-place-to="pc"]'); page.wait_for_timeout(80)
    assert page.locator("#mu-albums .album").count() == 4 and page.is_hidden("#mu-power") and page.is_disabled("#mu-lsave")
    page.fill("#mu-q", "nora"); page.wait_for_timeout(300); assert page.locator("#mu-found .q-row").count() == 3, page.inner_text("#mu-found")
    page.fill("#mu-q", "desert"); page.wait_for_timeout(300)
    page.keyboard.press("Enter"); page.wait_for_timeout(60); assert page.inner_text("#mu-title") == "Desert Lights" and page.input_value("#mu-q") == ""
    page.click("#mu-albums .album:has-text('Night Bus')"); page.wait_for_timeout(80); assert page.inner_text("#mu-title") == "Copper Sky" and "1 song" in page.inner_text("#mu-queue-label")
    for word in ("tin roof", "planets"): page.fill("#mu-q", word); page.wait_for_timeout(300); page.click("[data-found] >> nth=0")
    queue = lambda: page.locator("#mu-queue .app-name").all_inner_texts()
    assert queue() == ["Two Stops Left", "Tin Roof", "Paper Planets"], queue()
    page.fill("#mu-lname", "Road <b>trip</b>"); page.keyboard.press("Enter"); assert "4 songs" in page.inner_text("#mu-lists") and "<b>" in page.inner_text("#mu-lists")
    page.click('[data-drop="0"]'); assert queue() == ["Tin Roof", "Paper Planets"]; page.click('[data-jump="1"]'); assert page.inner_text("#mu-title") == "Paper Planets" and queue() == []
    page.click('[data-mu="prev"]'); assert page.inner_text("#mu-title") == "Tin Roof"
    page.evaluate("() => { const r = $('mu-volume'); r.value = 30; r.dispatchEvent(new Event('input', { bubbles: true })); }"); assert page.evaluate("() => [flpAudio.volume, $('fp-volume').value]") == [0.3, "30"]
    page.fill("#mu-q", "https://example.com/a"); assert "Links work in the party" in page.inner_text("#mu-found"); page.fill("#mu-q", "")
    page.click('[data-list="0"]'); page.wait_for_timeout(80); assert page.inner_text("#mu-title") == "Copper Sky" and len(queue()) == 3
    if shots: page.screenshot(path=os.path.join(shots, "music-pc.png"))
    # its bar is on every other page, and on Home only without the Music card
    assert page.is_hidden("#fl-player"); page.click('[data-page="git"]'); assert page.is_visible("#fl-player"); page.click('[data-page="home"]'); assert page.is_hidden("#fl-player") and "Copper Sky" in page.inner_text("#hm-body")
    page.evaluate("() => hbRemove('music')"); assert page.is_visible("#fl-player") and page.is_hidden("#mu-mini")
    # lyrics: they follow the song, a click jumps, and every option does what it says
    asks = lambda cmd: [x for x in sent if f"→ {cmd} " in x]
    page.click('[data-page="music"]'); page.wait_for_timeout(80); now = lambda: page.locator("#ly-lines .now").all_inner_texts()
    assert page.inner_text("#ly-from") == "From the song’s file" and "<b>low</b>" in page.inner_text("#ly-lines") and "online: true" in asks("lyGet")[-1]
    page.evaluate("() => { flpAudio.pause(); flpAudio.currentTime = 9.5; }"); page.wait_for_timeout(500); assert now() == ["سماء من نحاس فوق المدينة"], now()
    middle = page.evaluate("() => { const b = $('ly-lines').getBoundingClientRect(), r = document.querySelector('#ly-lines .now').getBoundingClientRect(); return Math.abs((b.top + b.bottom) / 2 - (r.top + r.bottom) / 2); }"); assert middle < 4, middle
    if shots: page.screenshot(path=os.path.join(shots, "lyrics.png"))
    page.click("#ly-later"); expect("lyShift", "timing"); assert "seconds: 0.5" in sent[-1] and page.inner_text("#ly-shift") == "0.5 s later"
    page.click("#ly-later"); page.wait_for_timeout(50); assert now() == ["Copper on the window glass"], now()
    page.click('[data-line="5"]'); page.wait_for_timeout(300); assert page.evaluate("() => flpAudio.currentTime") == 12 and now() == ["And nobody is wrong"], now()
    page.evaluate("() => flpAudio.play()"); page.wait_for_timeout(2150); assert now()[0].startswith("Hold the morning"), "goes on by itself"; page.evaluate("() => flpAudio.pause()")
    page.click("#ly-search"); page.wait_for_timeout(80); assert page.input_value("#ly-q") == "The Late Ferries Copper Sky" and page.locator("#ly-found [data-pick]").count() == 2 and "<b>" in page.inner_text("#ly-found")
    page.fill("#ly-q", "offline"); page.keyboard.press("Enter"); page.wait_for_timeout(80); assert "can’t be reached" in page.inner_text("#ly-found")
    page.click("#ly-go"); page.fill("#ly-q", "copper"); page.keyboard.press("Enter"); page.wait_for_timeout(80); page.click('[data-pick="1"]'); expect("id: 1", "choose lyrics"); assert "From LRCLIB: Copper Sky" in page.inner_text("#ly-from")
    page.click("#ly-search"); page.click("#ly-auto"); expect("lyForget", "back to automatic")
    page.click("#ly-large"); page.wait_for_timeout(300); assert page.evaluate("() => $('ly-foot').getBoundingClientRect().bottom <= $('ly-card').getBoundingClientRect().bottom") and page.is_visible("#ly-ctl [data-mu='next']") and page.locator("#ly").bounding_box() == {"x": 0, "y": 0, "width": 1240, "height": 800}
    if shots: page.screenshot(path=os.path.join(shots, "lyrics-large.png"))
    page.keyboard.press("Escape"); assert page.is_hidden("#ly-ctl")
    page.click("#ly-more"); page.click('[data-ly="bar"]'); page.select_option('[data-ly="size"]', "l"); page.select_option('[data-ly="side"]', "center"); assert page.evaluate("() => $('ly-lines').className") == "ly-lines size-l center timed"
    if shots: page.locator("#ly-opts").scroll_into_view_if_needed(); page.screenshot(path=os.path.join(shots, "lyrics-options.png"))
    page.evaluate("() => { flpAudio.currentTime = 9.5; }"); page.click('[data-page="git"]'); page.wait_for_timeout(100); assert page.inner_text("#fp-sub") == "سماء من نحاس فوق المدينة"
    page.click('[data-page="music"]'); page.click('[data-ly="bar"]'); assert "The Late Ferries" in page.evaluate("() => $('fp-sub').textContent")
    page.click('[data-jump="1"]'); page.wait_for_timeout(80); assert page.inner_text("#mu-title") == "Tin Roof" and page.is_visible("#ly-timed") and page.is_hidden("#ly-times"), "plain words"
    page.click('[data-jump="0"]'); page.wait_for_timeout(80); assert "No lyrics found" in page.inner_text("#ly-lines") and page.is_hidden("#ly-foot")
    page.click('[data-ly="online"]'); page.wait_for_timeout(80); assert "online: false" in asks("lyGet")[-1] and "looking online is off" in page.inner_text("#ly-lines")
    page.click('[data-ly="on"]'); before = len(asks("lyGet")); assert page.is_hidden("#ly-card") and page.is_hidden("#ly-opts"); page.click('#mu-player [data-mu="prev"]'); page.wait_for_timeout(80); assert len(asks("lyGet")) == before, "off asks nothing"
    page.click("#ly-show"); assert page.is_visible("#ly-card"); page.click("#ly-more"); page.click('[data-ly="online"]'); page.click("#ly-more")
    page.click('[data-page="music"]'); page.click('[data-mu="stop"]'); page.click("#ask-yes"); page.wait_for_timeout(50); assert page.inner_text("#mu-title") == "Nothing playing"
    page.click('[data-dellist="0"]'); page.click("#ask-yes"); page.wait_for_timeout(50); assert "No playlists yet" in page.inner_text("#mu-lists")
    # Google Drive: folders, search next to the PC's songs, a playlist with both, options
    page.route("https://files.grim.invalid/drive/*", lambda r: r.fulfill(status=200, content_type="audio/wav", body=quiet.getvalue()))
    assert page.locator(".dr-folder").count() == 3 and page.is_hidden("#dr-off") and "2 songs in a format" in page.inner_text("#dr-note")
    page.click('[data-dr-open="f1"]'); assert page.locator("#dr-list .cover").count() == 3 and "<b>" in page.inner_text("#dr-list")
    page.click('[data-dr-now="d2"]'); page.wait_for_timeout(60); assert page.inner_text("#mu-title") == "Open Windows" and len(queue()) == 1 and any("id: d2, next: d3" in x for x in sent[-6:]), sent[-6:]
    asked_for = lambda: page.evaluate("() => window.lyAsked"); page.evaluate("() => { window.lyAsked = []; const was = send; send = (c, x) => { if (c === 'lyGet') lyAsked.push(x.song.title); was(c, x); }; dr.songs.get('d2').here = false; ly.file = null; lyDraw(); }")
    page.wait_for_timeout(400); assert asked_for() == [] and "Looking" in page.inner_text("#ly-lines"), "lyrics wait for the song's own file"
    page.evaluate("() => onMessage({ type: 'driveSong', song: { ...dr.songs.get('d2'), here: true } })"); page.wait_for_timeout(80); assert asked_for() == ["Open Windows"], asked_for()
    page.evaluate("() => onMessage({ type: 'driveSong', song: { ...dr.songs.get('d3'), artist: 'Someone', seconds: 100, here: true } })"); assert "Someone" in page.inner_text("#mu-queue"), "what the song itself says reaches the queue"
    page.fill("#mu-q", "nora"); page.wait_for_timeout(300); page.click("[data-found] >> nth=0")
    page.fill("#mu-q", "سالم"); page.wait_for_timeout(300); assert "Google Drive" in page.inner_text("#mu-found"); page.keyboard.press("Enter"); assert queue()[-1] == "ليل البحر"
    both = ["Harbor Lights", page.inner_text("#mu-title")] + queue()
    page.fill("#mu-lname", "Both"); page.keyboard.press("Enter"); page.click('[data-mu="stop"]'); page.click("#ask-yes"); page.click('[data-list="0"]'); page.wait_for_timeout(120)
    assert [page.inner_text("#mu-title")] + queue() == both, (both, page.inner_text("#mu-title"), queue())
    if shots: page.screenshot(path=os.path.join(shots, "music-drive.png"), full_page=True)
    page.click('[data-dellist="0"]'); page.click("#ask-yes")
    page.click('[data-dr-save="*"]'); assert "Save 5 songs" in page.inner_text("#ask-title") and "38.1 MB" in page.inner_text("#ask-text"), page.inner_text("#ask-text"); page.click("#ask-yes"); expect("drSave", "save a folder")
    page.click("#dr-options summary"); page.select_option("#dr-folder", "f1"); expect("drFolder {id: f1}", "one folder"); page.select_option("#dr-space", "5000"); expect("drSpace {mb: 5000}", "space")
    page.evaluate("() => onMessage({ ...dr.state, problem: 'The API is off.', help: 'api', saving: { done: 1, total: 5, failed: 0 } })"); assert "2 of 5" in page.inner_text("#dr-saving"); page.click("#dr-api"); expect("drApi", "help")
    page.click('[data-mu="stop"]'); page.click("#ask-yes"); page.click("#dr-disconnect"); page.click("#ask-yes"); expect("drOff", "disconnect")
    page.evaluate("() => onMessage({ ...dr.state, connected: false, problem: null, saving: null })"); page.click("#dr-connect"); expect("drConnect", "connect"); assert page.is_hidden("#dr-options")
    page.evaluate("() => onMessage({ ...dr.state, asking: true })"); page.click("#dr-connect"); expect("drStop", "cancel")
    # a bot's song has a small player there
    page.click('[data-place-to="party"]'); page.click('[data-page="home"]'); assert page.is_visible("#mu-mini") and "Midnight Drive" in page.inner_text("#mu-mini")
    page.click('#mu-mini [data-mu="next"]'); expect("text: skip", "skip from the small player"); page.click("#mu-mini .mu-open"); assert page.is_visible("#page-music")
    page.evaluate("() => { hbUndo(); }")

    # the PlayStation party: player
    page.click("#mu-pp"); expect("text: pause", "pause")
    page.click('#mu-player [data-mu="stop"]')
    before = len(sent)
    page.keyboard.press("Escape")
    assert len(sent) == before and not page.is_visible("#ask"), "Esc must cancel"
    page.click('#mu-player [data-mu="stop"]'); page.click("#ask-yes"); expect("text: stop", "stop")
    page.click('[data-jump="1"]'); expect("jump 2", "play now")
    page.fill("#mu-q", "fairuz"); page.keyboard.press("Enter"); expect("play fairuz", "add")
    page.fill("#mu-q", "fairuz"); page.click("#mu-add-next"); expect("playnext fairuz", "play next")
    page.click("#mu-clear"); page.click("#ask-no"); assert "text: clear" not in sent[-1]; page.click("#mu-clear"); page.click("#ask-yes"); expect("mbCmd {text: clear}", "clear all")
    page.fill("#mu-q", "nora"); page.wait_for_timeout(300); assert "On this PC" in page.inner_text("#mu-found"); page.click("[data-found-now] >> nth=0"); assert "mbSongs" in sent[-1] and "next" in sent[-1], sent[-1]
    page.evaluate("() => { mu.lists = [{ name: 'Road trip', songs: [{ title: 'A', path: 'C:\\\\Music\\\\a.mp3' }, { title: 'B', drive: 'd1' }] }]; musicShown(); renderMusicBot(mb); }")
    assert "2 songs on this PC" in page.inner_text("#mu-lists"); page.click('#mu-lists .q-row:has-text("Road trip") [data-list]'); assert "mbSongs" in sent[-1] and "how: add" in sent[-1], sent[-1]
    page.click("#mu-own"); page.wait_for_timeout(200); page.click("#mup-body .mup-row >> nth=0"); page.click("#mup-body .mup-row >> nth=1"); assert page.inner_text("#mup-count") == "2 songs chosen"
    if shots: page.screenshot(path=f"{shots}/music-pick.png")
    page.click('[data-tab="albums"]'); page.wait_for_timeout(200); page.click("#mup-body .mup-row >> nth=0"); page.wait_for_timeout(200); assert int(page.inner_text("#mup-count").split()[0]) > 2, page.inner_text("#mup-count")
    page.click("#mup-none"); page.click('[data-tab="lists"]'); page.click("#mup-body .mup-row"); page.click('[data-pick="next"]'); assert "mbSongs" in sent[-1] and "how: next" in sent[-1], sent[-1]
    assert page.is_hidden("#mu-pick"); page.click("#mu-own"); page.keyboard.press("Escape"); assert page.is_hidden("#mu-pick")
    page.click("#mu-share summary"); page.evaluate("() => { const was = send; window.ruled = []; send = (c, x) => { if (c === 'mbRules') ruled.push(x.rules); was(c, x); }; }")
    page.select_option('[data-rule="own"]', "all"); page.select_option('[data-rule="songs"]', "stream")
    assert page.evaluate("ruled") == [{"own": "all"}, {"songs": "stream"}], page.evaluate("ruled")
    page.select_option("#ap-own", "Road trip"); assert "mbSongs" in sent[-1] and "how: auto" in sent[-1], sent[-1]
    page.evaluate("() => { mu.lists = []; window.hWas = mb.health; onMessage({ ...mb, health: { ...mb.health, song: { state: 'ok', text: 'x' }, pace: { state: 'bad', text: 'Fell behind <b>4</b> times' } } }); }")
    page.click("#mu-sound summary"); assert "too busy" in page.inner_text("#mu-sound-title") and "<b>4</b>" in page.inner_text("#mb-sound")
    if shots: page.screenshot(path=os.path.join(shots, "music-stutter.png"), full_page=True)
    page.click("#mu-sound summary"); page.evaluate("() => onMessage({ ...mb, health: hWas })")
    page.evaluate("() => { const r = $('mu-volume'); r.value = 40; r.dispatchEvent(new Event('input', { bubbles: true })); }")
    page.wait_for_timeout(350); expect("vol 40", "volume")
    # playlists
    page.fill("#mu-lname", "road trip"); page.click("#mu-lsave"); expect("save road trip", "save playlist")
    page.click('[data-list="0"]'); expect("load gaming", "load playlist")
    page.click('[data-dellist="0"]'); page.click("#ask-yes"); expect("dellist gaming", "delete playlist")
    page.click('label:has([data-rule="radio"])'); expect("mbRules", "radio")
    assert page.locator("#mb-checks .check").count() == 6
    # friends and setup
    page.click("#mu-limits summary")
    page.select_option('[data-rule="perUser"]', "5"); expect("mbRules", "limit")
    page.click('[data-mbprof="delete"] >> nth=0'); page.click("#ask-yes"); expect("mbProfiles", "remove friend")
    page.click("#mu-setup summary")
    page.click("label:has(#mb-awake)"); expect("mbAwake {on: false}", "keep awake")
    page.click("#mb-new-link"); page.click("#ask-no")
    assert "mbNewLink" not in sent[-1], "Cancel must not make a new link"
    page.click("#mb-new-link"); page.click("#ask-yes"); expect("mbNewLink", "new owner link")

    # no emulator: Grim is in the party itself
    assert page.is_hidden("#py-card") and page.is_hidden("#py-out")
    page.select_option("#mb-emu", "none"); expect("emulator: none", "no emulator")
    page.evaluate("""() => { window.asBefore = { dev: mb.dev, party: mb.party }; window.party = (p) => onMessage({ ...mb, dev: { ...mb.dev, emulator: 'none' }, party: { ...mb.party, ...p } }); party({}); }""")
    page.click("#py-in"); assert "never use your main one" in page.inner_text("#ask-text"); page.click("#ask-yes"); expect("pySignIn", "sign in")
    page.evaluate("() => party({ signedIn: true, name: 'GrimBot', state: 'waiting', text: 'Choose a party to join', rooms: [{ id: 'p1', title: \"RS's party\", members: 'RS, Omar' }] })")
    assert page.is_hidden("#py-in") and page.is_hidden("#mb-mumu-row") and page.inner_text("#py-name") == "GrimBot"
    page.evaluate("() => document.activeElement.blur()"); page.evaluate("() => party({})"); assert page.input_value("#mb-emu") == "none"
    page.click("#py-rooms button"); expect("pyJoin {id: p1}", "join")
    page.evaluate("() => party({ state: 'in', text: \"In RS's party. Everyone hears the music\", rooms: [], people: [{ id: '42', name: 'GrimBot', platform: 'MOBILE_APP', hears: false, me: true }, { id: '1', name: 'RS', platform: 'PS5', hears: true }, { id: '2', name: '<b>Omar</b>', platform: 'PS4', hears: true }, { id: '3', name: 'Ali', platform: 'MOBILE_APP', hears: false }] })")
    talks = lambda: page.evaluate("[...document.querySelectorAll('#py-people .talks')].map((e) => e.dataset.person)")
    assert page.locator("#py-people .vc-tile").count() == 4 and "<b>Omar</b>" in page.inner_text("#py-people") and "Connecting" in page.inner_text('[data-person="3"]') and talks() == ["42"], talks()
    page.evaluate("() => onMessage({ type: 'partyTalk', ids: ['1'] })"); assert talks() == ["42", "1"]; page.evaluate("() => onMessage({ type: 'partyTalk', ids: null })"); assert talks() == ["42"]
    page.evaluate("() => { onMessage({ type: 'partyTalk', ids: ['1'] }); onMessage({ type: 'partyPicture', id: '2', picture: document.querySelector('link[rel=icon]')?.href?.startsWith('data:') ? document.querySelector('link[rel=icon]').href : 'data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==' }); }")
    assert page.locator('[data-person="2"] img').count() == 1 and talks() == ["42", "1"]
    assert page.evaluate("document.getElementById('mu-queue').getBoundingClientRect().top < document.getElementById('ly').getBoundingClientRect().top"), "the queue comes before the words"
    page.click('[data-place-to="pc"]'); assert page.is_hidden("#py-card"); page.evaluate("() => party({})"); assert page.is_hidden("#py-card"); page.click('[data-place-to="party"]'); assert page.is_visible("#py-card")
    if shots: page.screenshot(path=os.path.join(shots, "music-no-emulator.png"), full_page=True)
    page.click("#py-leave"); expect("pyLeave", "leave")
    page.click("label:has(#py-auto)"); expect("pyAuto {on: false}", "joining by itself")
    page.fill("#py-follow", "RS_77"); page.keyboard.press("Tab"); expect("pyFollow {name: RS_77}", "whose party"); page.click("label:has(#py-wake)"); expect("pyWake {on: true}", "turn on for a party")
    page.evaluate("() => { window.auto = (a) => onMessage({ ...mb, state: { ...mb.state, auto: a } }); auto(undefined); }"); assert page.is_disabled("#ap-save") and "update the bot" in page.inner_text("#ap-sub")
    page.evaluate("() => auto({ on: false, url: '', shuffle: true, count: 0 })"); assert page.is_disabled("#ap-on") and page.is_enabled("#ap-save")
    page.fill("#ap-link", "https://www.youtube.com/playlist?list=PL1"); page.click("#ap-save"); expect("mbCmd {text: autoplay https://www.youtube.com/playlist?list=PL1}", "use a playlist")
    page.evaluate("() => auto({ on: true, url: 'https://www.youtube.com/playlist?list=PL1', shuffle: true, count: 42 })"); assert "42 songs" in page.inner_text("#ap-sub") and page.is_checked("#ap-on")
    page.click("label:has(#ap-shuffle)"); expect("autoplay order", "in order"); page.click("label:has(#ap-on)"); expect("autoplay off", "playlist off")
    page.click("#py-out"); page.click("#ask-yes"); expect("pySignOut", "sign out")
    page.evaluate("() => onMessage({ ...mb, ...asBefore })"); assert page.is_hidden("#py-card")

    page.click("#mb-fetch"); expect("mbFetch", "fetch the files")
    page.evaluate("() => onMessage({ ...mb, fetching: true })")
    assert page.is_disabled("#mb-fetch") and page.inner_text("#mb-fetch") == "Fetching…"
    # a PC without the bot: fetch first, then the folder to set up in
    page.evaluate("() => { window.full = { ...mb, fetching: false }; onMessage({ ...full, configured: false, cloud: false, folder: null }); }")
    assert page.is_hidden("#mu-main") and page.is_hidden("#mb-setup-folder")
    page.click("#mb-setup [data-mbfetch]"); expect("mbFetch", "fetch on a new PC")
    if shots:
        page.screenshot(path=os.path.join(shots, "music-setup.png"))
    page.evaluate("() => onMessage({ ...full, configured: false, cloud: false, folder: 'C:\\\\Grim\\\\MusicBot' })")
    assert "C:\\Grim\\MusicBot" in page.inner_text("#mb-setup-text")
    page.click("#mb-setup-folder"); expect("mbFolder", "open the fetched folder")
    page.evaluate("() => onMessage(full)")

    # an older bot on Cloudflare: offers the update, and its missing settings are off
    page.evaluate("() => { const s = { ...mb.state }; delete s.rules; delete s.lists; onMessage({ ...mb, outdated: true, state: s }); }")
    assert page.is_visible("#mb-update") and page.is_disabled('[data-rule="perUser"]')
    page.click("#mb-update"); expect("mbUpdate", "update")
    # everything off
    page.evaluate("() => onMessage({ ...mb, online: false, running: false, outdated: false, health: {}, state: { queue: [], requests: [] } })")
    assert page.inner_text("#mu-power") == "Turn on" and page.inner_text("#mu-title") == "The bot is off"
    page.click("#mu-power"); expect("mbStart", "turn on")

    # status bar: the bot's own keep-awake leads to its switch, the user's is turned off there
    page.click("#sb-awake"); expect("awake {mode: off}", "awake off")
    page.evaluate("() => onMessage({ type: 'awake', on: false, hold: true, mode: 'off', text: 'Awake while the music bot is on', screen: false })")
    page.keyboard.press("Control+1"); page.click("#sb-awake")
    assert page.is_visible("#mb-awake")
    page.click("#sb-mic"); expect("micToggle", "mic")

    # the shutdown timer: from the quick buttons, with its choices, and in the status bar while it's on
    page.click('[data-page="home"]'); page.click("#q-timer"); assert page.is_visible("#pt") and page.evaluate("() => document.activeElement.id") == "pt-h"
    page.click('#pt-chips [data-h="3"]'); page.click("#pt-start"); expect("ptStart {how: after, hours: 3, minutes: 0", "after 3 hours")
    page.fill("#pt-m", "20"); page.keyboard.press("Enter"); expect("hours: 3, minutes: 20", "Enter starts it")
    if shots: page.screenshot(path=os.path.join(shots, "timer.png"))
    page.click('[data-how="at"]'); page.fill("#pt-at", "22:45"); page.click("#pt-start"); expect("at: 22:45", "at a time"); assert "how: at" in sent[-1]
    page.select_option("#pt-warn", "5"); expect("ptSet {key: warn, number: 5}", "warn earlier")
    page.click('label:has([data-pt="waitForGame"])'); expect("ptSet {key: waitForGame, on: true}", "wait for a game")
    page.click('label:has([data-pt="force"])'); expect("ptSet {key: force, on: true}", "close apps")
    page.evaluate("() => { window.ptWas = pt; onMessage({ ...pt, on: true, due: Date.now() + 600e3, settings: { ...pt.settings, action: 'lock' } }); }")
    assert page.is_hidden('[data-pt="force"]') and page.is_hidden('[data-pt="waitForGame"]') and "Locks at" in page.inner_text("#pt-when") and page.is_hidden("#pt-start")
    if shots: page.screenshot(path=os.path.join(shots, "timer-on.png"))
    page.keyboard.press("Control+2"); assert page.is_visible("#page-home"), "shortcuts wait for the window"
    page.keyboard.press("Escape"); assert page.is_hidden("#pt") and "Locks in" in page.inner_text("#sb-timer") and re.match(r"(10:00|9:5\d)", page.inner_text("#q-timer-label"))
    page.evaluate("() => onMessage({ ...pt, waiting: 'files are being sent or received' })"); page.click("#sb-timer"); assert "Files are being sent" in page.inner_text("#pt-when") and "Waiting" in page.inner_text("#sb-timer")
    page.click("#pt-stop"); expect("ptStop", "cancel"); page.evaluate("() => onMessage(ptWas)"); assert page.is_hidden("#sb-timer") and page.is_visible("#pt-start"); page.click("#pt-close")
    page.evaluate("() => onMessage({ type: 'awake', on: false, hold: true, mode: 'off', text: 'Awake while the shutdown timer is on', screen: false })"); assert page.is_hidden("#sb-awake")
    page.keyboard.press("Control+k"); page.keyboard.type("shut down after"); page.keyboard.press("Enter"); assert page.is_visible("#pt"); page.keyboard.press("Escape")

    # Discord bot
    page.evaluate("() => goTo('discord')")                 # its own page until 4.0
    assert page.inner_text("#mu-title") == "Desert Lights" and not page.is_visible("#dm-setup") and page.is_hidden("#mu-add-next") and page.is_hidden("#mu-save-row")
    assert "4 songs" in page.inner_text("#mu-queue-label") and "And 1 more" in page.inner_text("#mu-queue") and "General" in page.inner_text("#mu-status")
    page.click("#mu-pp"); expect("dmCmd {ask: ", "pause")
    page.evaluate("() => { window.asks = []; const real = send; send = (c, x) => { if (c === 'dmCmd') asks.push(x.ask); real(c, x); }; }")
    asked = lambda: page.evaluate("() => asks.at(-1)")
    page.click("#mu-pp"); assert asked() == {"do": "pause", "guild": "10", "on": True}, asked()
    page.click('[data-jump="1"]'); assert asked() == {"do": "jump", "guild": "10", "n": 2, "title": "Paper Planets"}
    page.click('[data-drop="0"]'); assert asked() == {"do": "remove", "guild": "10", "n": 1, "title": "Slow Tide (Live Session)"}
    page.fill("#mu-q", "fairuz"); page.keyboard.press("Enter"); assert asked() == {"do": "play", "guild": "10", "channel": "101", "text": "fairuz"}, asked()
    page.click('[data-list="1"]'); assert asked() == {"do": "list", "guild": "10", "channel": "101", "id": 2}
    page.click('#mu-player [data-mu="loop"]'); assert asked() == {"do": "loop", "guild": "10", "on": True}
    page.evaluate("() => { const r = $('mu-volume'); r.value = 25; r.dispatchEvent(new Event('input', { bubbles: true })); }"); page.wait_for_timeout(350); assert asked() == {"do": "volume", "guild": "10", "to": 25}
    # nothing plays: the fullest channel, or the one you choose
    page.evaluate("() => { window.dmFull = dm; onMessage({ ...dm, state: { ...dm.state, playing: [] } }); }"); assert page.inner_text("#mu-title") == "Nothing playing"
    page.select_option("#mu-room", "10:102"); page.fill("#mu-q", "abc"); page.keyboard.press("Enter"); assert asked()["channel"] == "102"
    page.evaluate("() => onMessage(dmFull)"); page.click("#mu-dsetup summary")
    assert "Connected" in page.inner_text("#dm-helper-sub")
    page.click("#dm-helper-off"); page.click("#ask-yes"); expect('dmHelper {link: }', "unlink")
    page.fill("#dm-helper", "https://x/grim/1?k=secret"); page.click("#dm-helper-save"); expect("dmHelper", "link")
    assert "secret" not in "".join(sent) and page.input_value("#dm-helper") == ""
    page.click("#mu-power"); expect("dmOn {on: false}", "turn off")
    page.click("label:has(#dm-awake)"); expect("dmAwake {on: true}", "keep awake")
    page.evaluate("() => onMessage({ ...dm, on: true, phase: 'setup', state: null, detail: 'Getting ready' })")
    assert page.inner_text("#mu-status") == "Setting up…" and page.is_hidden("#nav-bot")
    page.evaluate("() => onMessage({ ...dm, on: false, phase: 'off', failed: true, detail: 'Discord refused the token.' })")
    assert "refused" in page.inner_text("#mu-by")
    page.click("#mu-power"); expect("dmOn {on: true}", "turn on")
    page.click("#dm-forget"); page.click("#ask-yes"); expect("dmForget", "remove the token")
    page.evaluate("() => onMessage({ ...dm, token: false, failed: false })")
    page.click("#dm-import"); expect("dmImport", "import")
    page.fill("#dm-token", "secret"); page.click("#dm-save"); expect("dmToken", "token")
    assert "secret" not in "".join(sent) and page.input_value("#dm-token") == "", "the token must not stay on the page"
    if shots:
        page.screenshot(path=os.path.join(shots, "discord-setup.png"))

    # countdowns
    page.click('[data-page="countdowns"]'); page.click('#cd-filter [data-filter="upcoming"]')
    assert page.inner_text("#cd-hero-title") == "Flight to Istanbul" and page.locator("#cd-list .cd-row").count() == 4
    assert page.inner_text("#cd-d") in ("11", "12") and "RS iPhone" in page.inner_text("#cd-sync-title")
    page.click('#cd-filter [data-filter="past"]')
    assert page.inner_text("#cd-list .cd-left") == "Done"
    page.click("#cd-new"); page.click("#cde-save")
    assert page.is_visible("#cd-editor") and "name" in page.inner_text("#cde-error"), "a countdown needs a name"
    page.keyboard.press("Control+1"); assert page.is_visible("#cd-editor"), "shortcuts must not leave the editor"
    page.fill("#cde-title", "Test"); page.fill("#cde-date", "2031-05-06"); page.fill("#cde-time", "07:30"); page.click('[data-remind="60"]')
    page.click("#cde-icon"); page.fill("#cde-icon-own", "42"); page.keyboard.press("Tab"); page.click("#cde-save")
    page.wait_for_timeout(80)
    assert page.evaluate("() => cdSeconds(new Date(2031, 4, 6, 7, 30))") == 957511800 + page.evaluate("() => new Date(2031, 4, 6, 7, 30).getTimezoneOffset() * 60")
    assert "cdSave" in sent[-1] and not page.is_visible("#cd-editor"), sent[-1]
    # what goes to the PC, field by field
    page.evaluate("() => { window.lastSave = null; const old = send; send = (c, x) => { if (c === 'cdSave') window.lastSave = x.event; old(c, x); }; }")
    page.click('#cd-filter [data-filter="all"]')
    page.click('#cd-list [data-id$="1"] .row-title'); page.click("#cde-save")
    same = page.evaluate("() => { const e = cd.events[0], s = window.lastSave; return s.id === e.id && s.targetDate === e.targetDate && s.emoji === 'sf:airplane' && s.accentHex === e.accentHex && s.category === 'Travel' && String(s.reminderOffsets) === '1440,60'; }")
    assert same, "saving without a change must keep every field"
    page.click("#cd-new"); page.click('[data-cal="hijri"]'); page.click("text=Eid al-Adha"); page.click("#cde-save")
    eid = page.evaluate("() => ({ ...window.lastSave, h: cdHijri(new Date(CD_EPOCH + window.lastSave.targetDate * 1000)) })")
    assert (eid["title"], eid["hijriYearly"], eid["h"]["m"], eid["h"]["d"]) == ("Eid al-Adha", True, 12, 10), eid
    # 1 Ramadan 1448 is 8 February 2027; every day of 30 years survives there and back
    assert page.evaluate("() => cdFromHijri(1448, 9, 1).toDateString()") == "Mon Feb 08 2027"
    assert page.evaluate("() => { for (let i = 0; i < 10950; i += 7) { const d = new Date(2020, 0, 1 + i, 12), h = cdHijri(d); if (cdFromHijri(h.y, h.m, h.d).toDateString() !== d.toDateString()) return d.toDateString(); } return ''; }") == ""
    page.hover('#cd-list [data-id$="4"]'); page.click('#cd-list [data-id$="4"] [data-cd="delete"]'); page.click("#ask-yes"); expect("cdDelete", "delete")
    page.click("label:has(#cd-alerts)"); expect("cdAlerts {on: false}", "alerts")
    page.click("#cd-cal .cd-cell.today"); assert "Nothing on this day" in page.inner_text("#cd-empty")
    page.click("#cd-day-clear")
    page.evaluate("() => onMessage({ type: 'countdowns', events: [], peers: [], alerts: true })")
    assert page.is_visible("#cd-empty") and page.is_hidden("#cd-hero") and "Transfer my Countdown list" in page.inner_text("#cd-sync-sub")

    # accent colour: applied at once, sent to the PC, remembered, and every one readable; Grim's settings win over what the page remembers
    page.click('[data-page="settings"]'); page.click('#settings-tabs [data-tab="general"]')
    fill = lambda: page.evaluate("() => getComputedStyle(document.documentElement).getPropertyValue('--violet').trim()")
    violet, seen = fill(), set()
    for name in page.evaluate("() => ACCENTS.map((a) => a[0])"):
        page.click(f'#accents [data-accent="{name}"]'); expect(f"key: accent, value: {name}", "accent")
        assert page.locator("#accents .active").count() == 1 and page.get_attribute(f'#accents [data-accent="{name}"]', "aria-pressed") == "true"
        seen.add(fill())
        white = page.evaluate("""() => { const h = getComputedStyle(document.documentElement).getPropertyValue('--violet').trim();
            const [r, g, b] = [1, 3, 5].map((i) => parseInt(h.slice(i, i + 2), 16) / 255).map((v) => v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4);
            return 1.05 / (0.2126 * r + 0.7152 * g + 0.0722 * b + 0.05); }""")
        assert white >= 4.5, f"white text on {name} is only {white:.2f}:1"
        if shots:
            page.screenshot(path=os.path.join(shots, f"accent-{name}.png"))
    assert len(seen) == page.locator("#accents .accent").count(), "every accent needs its own colours in accents.css"
    page.click('#accents [data-accent="teal"]'); teal = fill()
    page.reload(); page.wait_for_timeout(300)
    assert fill() == teal, "the accent must survive a restart"
    page.evaluate("() => onMessage({ ...state, accent: 'violet' })"); assert fill() == violet
    page.evaluate("() => onMessage({ ...state, accent: 'nonsense' })"); assert fill() == violet
    page.keyboard.press("Control+k"); page.keyboard.type("accent color: blue"); page.keyboard.press("Enter"); expect("value: blue", "accent from search")
    # the names in Accents.cs are the page's
    with open(os.path.join(WEB, "..", "Accents.cs"), encoding="utf-8") as f:
        native = {"violet"} | set(re.findall(r'\["(\w+)"\] = Rgb', f.read()))
    assert native == set(page.evaluate("() => ACCENTS.map((a) => a[0])")), native

    # account: signing in, the offer from another PC, and nothing destructive without asking
    page.click("#account"); assert page.inner_text("#acc-who") and page.locator("#acc-avatar > *").count()
    page.click("#acc-picture"); expect("profilePick", "choose a picture")
    page.click("#acc-rename"); assert page.input_value("#acc-name-new") == page.evaluate("() => profile.name")
    if shots:
        page.screenshot(path=os.path.join(shots, "account-name.png"))
    page.keyboard.press("Escape"); assert page.is_visible("#acc") and not page.is_visible("#acc-name-edit"), "Escape only ends editing the name"
    page.click("#acc-rename"); page.fill("#acc-name-new", "Rami S"); page.keyboard.press("Enter"); expect("profileName", "edit the name"); assert "Rami S" in sent[-1]
    page.keyboard.press("Escape"); assert not page.is_visible("#acc"); page.click("#account")
    acc = lambda more: page.evaluate("(m) => onMessage({ type: 'account', ...m })", more)
    offer = {"pc": "OLD-PC", "made": "30 December 2026 10:15", "first": True, "revision": "r1", "putOff": False,
             "changes": [{"part": "Look", "who": "theirs", "combined": False}, {"part": "Text shortcuts", "who": "theirs", "combined": False}]}
    acc({"signedIn": False}); assert not page.is_visible("#acc-sync")
    page.click("#acc-new"); page.fill("#acc-address", "https://a.example"); page.fill("#acc-name", "rs"); page.fill("#acc-pass", "long password"); page.fill("#acc-code", "c")
    before = len(sent); page.keyboard.press("Enter"); page.wait_for_timeout(80)
    assert len(sent) == before and page.is_visible("#acc-wrong"), "the passwords differ"
    page.fill("#acc-pass2", "long password")
    if shots:
        page.screenshot(path=os.path.join(shots, "account-create.png"))
    page.click("#acc-yes"); expect("accCreate", "create the account"); assert page.is_disabled("#acc-yes")
    page.evaluate("() => onMessage({ type: 'accountIn', problem: 'The setup code is wrong.' })"); assert "wrong" in page.inner_text("#acc-wrong") and page.is_enabled("#acc-yes")
    page.click("#acc-yes"); page.evaluate("() => onMessage({ type: 'accountIn', problem: null, recovery: 'AAAAA-BBBBB-CCCCC-DDDDD-EEEEE' })")
    assert not page.is_visible("#acc-dialog") and "AAAAA" in page.inner_text("#acc-recovery")
    if shots:
        page.screenshot(path=os.path.join(shots, "account-recovery.png"))
    acc({"signedIn": True, "offer": {**offer, "revision": "r0"}}); assert not page.is_visible("#acc-request"), "the recovery code comes first"
    page.keyboard.press("Escape"); assert page.is_visible("#acc-saved"), "the code isn't closed by accident"
    page.click("#acc-kept"); assert page.is_visible("#acc-request") and page.inner_text("#acc-recovery") == ""; page.click("#acc-decline"); acc({"signedIn": False})
    page.click("#acc-in"); page.click("#acc-forgot"); page.fill("#acc-pass", "newer password"); page.fill("#acc-pass2", "newer password"); page.fill("#acc-code", "x"); page.click("#acc-yes"); expect("accRecover", "a new password")
    page.evaluate("() => onMessage({ type: 'accountIn', problem: 'No internet.', recovery: 'FFFFF' })"); page.click("#acc-kept"); assert page.inner_text("#acc-head") == "Sign in" and "internet" in page.inner_text("#acc-wrong")
    page.keyboard.press("Escape"); assert not page.is_visible("#acc-dialog") and page.input_value("#acc-pass") == ""
    page.click("#acc-new"); page.fill("#acc-code", ""); before = len(sent); page.click("#acc-google-go"); page.wait_for_timeout(80); assert len(sent) == before and "setup code" in page.inner_text("#acc-wrong")
    page.fill("#acc-code", "c"); page.click("#acc-google-go"); expect("accGoogleCreate", "sign up with Google")
    page.evaluate("() => onMessage({ type: 'accountIn', problem: null, recovery: 'GGGGG', google: true })"); assert "Google" in page.inner_text("#acc-saved-text"); page.click("#acc-kept")
    page.click("#acc-in")
    if shots:
        page.wait_for_timeout(3500); page.screenshot(path=os.path.join(shots, "account-google.png"))
    page.click("#acc-google-go"); expect("accGoogle", "sign in with Google"); assert page.is_disabled("#acc-google-go") and "browser" in page.inner_text("#acc-google-go")
    page.click("#acc-no"); expect("accGoogleStop", "cancel it"); page.evaluate("() => onMessage({ type: 'accountIn', problem: '' })"); assert not page.is_visible("#acc-dialog")
    page.click("#acc-in"); assert not page.is_visible("#acc-code"); page.fill("#acc-pass", "long password"); page.keyboard.press("Enter"); expect("accSignIn", "sign in")
    page.evaluate("() => onMessage({ type: 'accountIn', problem: null })"); assert not page.is_visible("#acc-dialog")
    acc({"signedIn": True, "name": "rs", "address": "https://rs-account.example.workers.dev", "offer": offer})
    assert "OLD-PC" in page.inner_text("#acc-rq-flow") and "Text shortcuts" in page.inner_text("#acc-changes") and page.is_enabled("#acc-accept"), "after signing in, the setup online is offered right away"
    page.click("#acc-decline"); expect("accNotNow", "decline"); assert not page.is_visible("#acc-request")
    acc({"signedIn": True, "name": "rs", "offer": {**offer, "putOff": True}}); assert not page.is_visible("#acc-request") and "declined" in page.inner_text("#acc-offer-sub"), "declined: not asked again"
    if shots:
        page.screenshot(path=os.path.join(shots, "account-offer.png"))
    page.click("#acc-load")
    if shots:
        page.screenshot(path=os.path.join(shots, "account-first.png"))
    page.keyboard.press("Escape")
    mixed = {**offer, "first": False, "revision": "r2", "changes": [{"part": "App categories", "who": "both", "combined": False}, {"part": "Countdowns", "who": "both", "combined": True},
             {"part": "Look", "who": "mine", "combined": False}, {"part": "Sidebar", "who": "theirs", "combined": False}, {"part": "Text shortcuts", "who": "theirs", "combined": False}]}
    state = {"signedIn": True, "name": "rs", "here": "NEW-PC", "offer": mixed}
    acc(state); assert page.is_disabled("#acc-accept") and "1 part " in page.inner_text("#acc-sum"), "a part both changed has to be chosen"
    chosen = lambda: page.evaluate("() => [...document.querySelectorAll('#acc-changes [data-part]')].map((r) => r.querySelector('.active')?.dataset.from ?? '-')")
    assert chosen() == ["-", "-", "here", "there", "there"], chosen()
    if shots:
        page.wait_for_timeout(300); page.screenshot(path=os.path.join(shots, "account-request.png"))
    page.click('[data-part="App categories"] [data-from="here"]'); page.click('[data-part="Text shortcuts"] [data-from="here"]')
    assert page.is_enabled("#acc-accept") and page.inner_text("#acc-accept") == "Accept and restart"
    acc({**state, "busy": True, "step": "look"}); acc(state); assert chosen() == ["here", "-", "here", "there", "here"], "a sync in between keeps the choices"
    page.evaluate("() => { const plain = send; send = (cmd, more) => { if (cmd === 'accAccept') window.accepted = more; plain(cmd, more); }; }")
    page.click("#acc-accept"); expect("accAccept", "accept")
    assert page.evaluate("() => accepted") == {"revision": "r2", "take": ["Sidebar"]}, page.evaluate("() => accepted")
    assert page.is_disabled("#acc-accept") and page.is_disabled("#acc-decline")
    acc({**state, "busy": True, "step": "send"}); assert page.locator("#acc-steps .done").count() == 3 and "online" in page.inner_text("#acc-steps .now")
    if shots:
        page.wait_for_timeout(300); page.screenshot(path=os.path.join(shots, "account-merging.png"))
    page.keyboard.press("Escape"); assert page.is_visible("#acc-request"), "not closed halfway"
    acc({**state, "problem": "No internet."}); assert page.is_enabled("#acc-accept") and "internet" in page.inner_text("#acc-rq-wrong") and chosen()[0] == "here", "a failure can be tried again"
    page.click("#acc-accept"); page.evaluate("() => onMessage({ type: 'accountBusy', text: 'Files are being sent.' })")
    assert page.is_enabled("#acc-accept") and page.is_enabled("#acc-decline") and "Files" in page.inner_text("#acc-rq-wrong"), "refused while files are sent"
    page.click("#acc-accept"); acc({"signedIn": True, "busy": True, "step": "load"}); assert "Restart" in page.inner_text("#acc-steps .now")
    acc({"signedIn": True, "at": "now"}); page.evaluate("() => requestHide()")
    acc({**state, "offer": {**mixed, "revision": "r2c"}}); page.click('[data-all="here"]')
    page.click("#acc-accept") if page.inner_text("#acc-accept") == "Accept" else None
    acc({**state, "offer": {**mixed, "revision": "r2d"}}); assert page.is_disabled("#acc-accept") and page.is_enabled("#acc-decline"), "a newer change is a new question"
    page.click('[data-all="there"]'); assert chosen() == ["there", "-", "there", "there", "there"]
    own = {**mixed, "revision": "r2e", "changes": mixed["changes"][2:]}
    acc({**state, "offer": own}); page.click('[data-all="here"]'); assert page.inner_text("#acc-accept") == "Accept"; page.click("#acc-accept")
    acc({"signedIn": True, "at": "now"}); assert not page.is_visible("#acc-request"), "nothing to load, so it just closes"
    acc({**state, "offer": {**mixed, "revision": "r2f"}})
    page.keyboard.press("Escape"); expect("accNotNow", "Escape declines"); assert not page.is_visible("#acc-request") and page.is_visible("#acc")
    page.evaluate("() => $('acc-dialog').classList.remove('hidden')"); acc({"signedIn": True, "offer": {**offer, "first": False, "revision": "r2b"}}); assert not page.is_visible("#acc-request"), "not over something that's open"
    page.evaluate("() => $('acc-dialog').classList.add('hidden')")
    acc({"signedIn": True, "name": "rs", "address": "https://rs-account.example.workers.dev", "at": "30/12/2026 10:15"}); assert not page.is_visible("#acc-offer")
    page.click("#acc-sync"); expect("accSync", "sync now")
    page.click("#acc-google-on"); assert not page.is_visible("#acc-address") and "key" in page.inner_text("#acc-about"); page.fill("#acc-pass", "long password")
    if shots:
        page.screenshot(path=os.path.join(shots, "account-connect.png"))
    page.click("#acc-yes"); expect("accGoogleConnect", "connect Google"); page.evaluate("() => onMessage({ type: 'accountIn', problem: null, connected: true })")
    acc({"signedIn": True, "name": "rs", "google": "rs@gmail.com", "address": "https://rs-account.example.workers.dev", "at": "30/12/2026 10:15"})
    assert "rs@gmail.com" in page.inner_text("#acc-google-sub") and "Cloudflare" in page.inner_text("#acc-lock")
    page.click("#acc-google-off"); page.click("#ask-yes"); expect("accGoogleOff", "disconnect Google")
    if shots:
        page.screenshot(path=os.path.join(shots, "account.png"))
    page.click("#acc-delete"); page.click("#ask-yes"); expect("accDelete", "delete the online copy")
    page.click("#acc-out"); page.click("#ask-yes"); expect("accSignOut", "sign out")
    acc({"signedIn": False}); page.click("#acc-close"); page.evaluate("() => openWelcome()")
    if shots:
        page.screenshot(path=os.path.join(shots, "account-welcome.png"))
    page.click("#welcome-account"); page.fill("#acc-pass", "long password"); page.click("#acc-yes"); expect("accSignIn", "sign in from the setup guide")
    page.evaluate("() => onMessage({ type: 'accountIn', problem: null })")
    acc({"signedIn": True, "offer": {**offer, "revision": "r3"}})
    page.click("#acc-accept"); expect("accAccept", "load from the setup guide"); assert not page.is_visible("#welcome")
    acc({"signedIn": True, "at": "now"}); page.evaluate("() => requestHide()")

    # backup: what the page remembers goes along, restoring asks first, and the restored page part survives the reload
    page.keyboard.press("Control+1"); page.click('[data-page="settings"]'); page.click('#settings-tabs [data-tab="general"]')
    if shots:
        page.locator("#bk-save").scroll_into_view_if_needed(); page.screenshot(path=os.path.join(shots, "backup.png"))
    page.click("#bk-save"); expect("bkSave", "back up")
    assert page.evaluate("() => pageMemory().accent") == "blue"
    page.click("#bk-pick"); expect("bkPick", "pick a backup")
    picked = "() => onMessage({ type: 'backupPicked', pc: 'OLD-PC', made: '29 December 2026 14:00' })"
    page.evaluate(picked)
    assert "OLD-PC" in page.inner_text("#ask-text")
    if shots:
        page.screenshot(path=os.path.join(shots, "backup-restore.png"))
    page.click("#ask-no"); page.wait_for_timeout(80)
    assert "bkRestore" not in sent[-1], "Cancel must not restore"
    page.evaluate(picked); page.click("#ask-yes"); expect("bkRestore", "restore")
    page.evaluate("() => onMessage({ type: 'restored', page: { sidebar: 'collapsed' } })"); page.wait_for_timeout(400)
    assert side() == 56 and "restored" in page.inner_text("#toast"), "the restored sidebar must show after the reload"
    page.keyboard.press("Control+b")

    # the wishlist: filter, search, add, sort, links and removing
    page.click('[data-page="games"]'); page.click('#games-tabs [data-tab="wishlist"]'); expect("wlOpen", "look up prices on opening")
    wishes = lambda: page.locator(".wl-name").all_inner_texts()
    assert wishes() == ["Sample <b>Racer</b>", "Sample Quest II", "Sample Puzzle"] and page.is_hidden("#games-actions") and page.is_hidden("#games-grid")
    first = page.inner_text(".wl-row >> nth=0"); assert first.index("Racer") < first.index("Racing, Sports") < first.index("$14.99") and "Lowest price ever" in first, first
    assert "Coming Q4 2027" in page.inner_text(".wl-row >> nth=1") and "Not out yet" in page.inner_text(".wl-row >> nth=1")
    shots and page.screenshot(path=os.path.join(shots, "wishlist.png"))
    page.select_option("#wl-sort", "name"); assert wishes()[0] == "Sample <b>Racer</b>" and wishes()[1] == "Sample Puzzle", wishes()
    page.select_option("#wl-sort", "price"); assert wishes()[-1] == "Sample Quest II"; page.select_option("#wl-sort", "added")
    page.fill("#wl-text", "puz"); assert wishes() == ["Sample Puzzle"]
    page.fill("#wl-text", "zzz"); assert "No game on your wishlist" in page.inner_text("#wl-empty")
    page.fill("#wl-text", "portal"); page.keyboard.press("Enter"); expect("wlFind {text: portal}", "search the stores")
    assert page.inner_text("#wl-status") == "Searching…" and len(wishes()) == 3
    page.evaluate("""() => { const items = [{ name: "Portal 2", year: "2011", studio: "Valve", from: "Steam", steam: "620", added: false, cover: null }, { name: "Portal <i>", year: null, studio: null, from: "IGDB", steam: null, added: true, cover: null }];
      onMessage({ type: "wlFound", text: "old", busy: false, note: null, items: [] }); onMessage({ type: "wlFound", text: "portal", busy: false, note: null, items }); }""")
    assert "In your library" in page.inner_text('#wl-choices [data-id="0"]') and page.is_disabled('#wl-choices [data-id="1"]')
    shots and page.screenshot(path=os.path.join(shots, "wishlist-search.png"))
    page.click('#wl-choices [data-id="0"]'); expect("wlAdd {id: 0, name: Portal 2}", "add"); assert page.is_disabled('#wl-choices [data-id="0"]')
    page.click("#wl-close"); expect("wlStop", "close the search"); assert page.is_hidden("#wl-found")
    page.click('.wl-row >> nth=0 >> [data-act="price"]'); expect("wlGo {key: steam:1, price: true}", "the deals")
    page.click('.wl-row >> nth=1 >> [data-act="page"]'); expect("wlGo {key: igdb:2, price: false}", "its page")
    page.click('.wl-row >> nth=2 >> [data-act="remove"]'); page.click("#ask-yes"); expect("wlRemove {key: steam:3}", "remove")
    page.evaluate("() => onMessage({ ...wishlist, games: [] })"); assert "empty" in page.inner_text("#wl-empty") and page.is_hidden("#wl-bar")

    # games: look, filter, find, hide, and the menu's actions
    page.click('[data-page="games"]'); page.wait_for_timeout(60)
    tiles = lambda: page.locator("#games-grid .game-tile b").all_inner_texts()
    assert tiles()[:2] == ["Grand Theft Auto V", "Hollow Knight"] and len(tiles()) == 7, tiles()
    page.select_option("#games-sort", "name"); assert tiles()[0] == "Call of Duty"
    page.click('#games-filter [data-source="steam"]'); assert len(tiles()) == 3
    page.fill("#games-search", "PORTAL"); assert tiles() == ["Portal 2"]
    page.fill("#games-search", "zzz"); assert page.inner_text("#games-empty") == "No game matches."
    page.fill("#games-search", ""); page.click('#games-filter [data-source="hidden"]')
    assert tiles() == ["Some <b>Tool</b>"]
    page.click("#games-grid .game-tile", button="right"); page.click('#device-menu [data-act="hide"]'); expect("on: false", "show it again")
    page.evaluate("() => onMessage({ ...library, games: library.games.map((g) => ({ ...g, hidden: false })) })")
    assert len(tiles()) == 8 and page.locator('#games-filter [data-source="hidden"]').count() == 0, "an empty filter goes back to All"
    page.focus('#games-grid [data-key="steam:620"]'); page.keyboard.press("Enter")
    assert page.is_visible("#game-page") and page.is_hidden("#games-library") and page.inner_text("#game-page h1") == "Portal 2"
    acts = lambda: page.locator("#device-menu button").evaluate_all("(all) => all.map((b) => b.dataset.act)")
    assert page.locator("#game-page .game-actions button").count() == 3, "Play, ways to play, more"
    page.click("#game-more"); assert acts() == ["art", "folder", "hide"], acts()
    page.click("#game-play-more"); assert acts() == ["max", "exe"] and "with Steam" in page.inner_text("#device-menu"), acts()
    shots and page.screenshot(path=os.path.join(shots, "game-ways-to-play.png"))
    page.click("#game-play-more"); assert page.is_hidden("#device-menu"), "the same button closes its menu"
    page.focus("#game-play-more"); page.keyboard.press("Enter"); page.keyboard.press("ArrowDown")
    assert page.evaluate("() => document.activeElement.dataset.act") == "exe"
    page.keyboard.press("Escape"); assert page.is_hidden("#device-menu") and page.is_visible("#game-page"), "Escape closes only the menu"
    assert page.evaluate("() => document.activeElement.id") == "game-play-more"
    page.wait_for_timeout(200); shots and page.screenshot(path=os.path.join(shots, "game-page.png"))
    page.click('#game-page [data-act="play"]'); expect("gamesPlay {key: steam:620}", "play")
    page.click("#game-play-more"); page.click('#device-menu [data-act="max"]'); expect("gamesMaxList {key: steam:620}", "list the background apps")
    assert page.is_disabled("#max-go")
    page.evaluate("""() => onMessage({ type: "gameMax", key: "steam:620", apps: [
      { id: "c:\\\\chrome.exe", name: "Chrome <b>", category: "Browser", icon: null, memory: 9e8, keep: false },
      { id: "c:\\\\vpn.exe", name: "VPN", category: "App", icon: null, memory: 9e7, keep: true }, { id: "c:\\\\discord.exe", name: "Discord", category: "Chat", icon: null, memory: 4e8, keep: false }] })""")
    assert page.locator("#max-list input:checked").count() == 2 and page.locator("#max-list .app-name").first.inner_text() == "Chrome <b>"
    page.click('#max-list .app-row:has-text("Discord")')
    shots and page.screenshot(path=os.path.join(shots, "max-performance.png"))
    page.click("#max-go"); expect("gamesMax {key: steam:620, close: Array(1), keep: Array(2)}", "close and play")
    page.keyboard.press("Escape"); assert page.is_visible("#max") and page.is_disabled("#max-cancel"), "it can't be left halfway"
    page.evaluate("() => onMessage({ type: 'gameMaxEnded', text: 'Not started' })"); assert page.is_hidden("#max") and page.inner_text("#toast") == "Not started"
    page.click("#game-play-more"); page.click('#device-menu [data-act="max"]'); page.keyboard.press("Escape"); assert page.is_hidden("#max") and page.is_visible("#game-page")
    page.click("#game-play-more"); page.click('#device-menu [data-act="exe"]'); expect("gamesPickExe {key: steam:620}", "pick the .exe")
    page.evaluate("() => onMessage({ ...library, games: library.games.map((g) => g.key === 'steam:620' ? { ...g, start: 'portal2.exe', exePicked: true } : g) })")
    page.click("#game-play-more"); assert "with portal2.exe" in page.inner_text("#device-menu"); page.click('#device-menu [data-act="exe-auto"]'); expect("gamesForgetExe {key: steam:620}", "back to Steam")
    page.evaluate("() => onMessage({ ...library, games: library.games.map((g) => g.key === 'steam:620' ? { ...g, start: null, exePicked: false } : g) })")
    assert page.locator('#game-page [data-act="play"]').count() == 0 and "Pick its .exe" in page.inner_text(".game-start")
    page.evaluate("() => onMessage({ type: 'gameError', text: 'No start' })"); assert page.inner_text("#toast") == "No start"
    page.focus("#game-more"); page.keyboard.press("Enter"); page.keyboard.press("ArrowDown"); page.keyboard.press("Enter"); expect("gamesOpen {key: steam:620}", "open the folder from the keyboard")

    # a game's details: every state, opening links and screenshots, and correcting the game
    info = lambda more="": page.evaluate("() => onMessage({ type: 'gameInfo', key: 'steam:620', busy: false, problem: null, fixed: false, skipped: false, online: true, playing: false, looked: true, account: true, at: Date.now(), info: null, " + more + " })")
    info("busy: true"); assert "Looking up" in page.inner_text("#game-info") and page.locator("#game-info .btn").count() == 0
    info("online: false"); assert "is off" in page.inner_text("#game-info")
    info("skipped: true"); assert "You chose that" in page.inner_text("#game-info")
    info("problem: 'No <b>net</b>'"); assert "No <b>net</b>" in page.inner_text("#game-info")
    info("account: false"); assert "isn't sure" in page.inner_text("#game-info") and "Signed in" in page.inner_text("#game-info")
    page.evaluate("() => onMessage({ type: 'gameInfo', key: 'steam:1', info: null })"); assert "isn't sure" in page.inner_text("#game-info"), "another game's details are not for this page"
    info("info: sampleGameInfo")
    text = page.inner_text("#game-info")
    for part in ("<b>made up</b>", "18 April 2011", "Overwhelmingly Positive", "Details from Steam IGDB"):
        assert part in text, part
    assert page.inner_text(".game-hero-kind") == "Action, Adventure"
    assert page.locator(".gi-buy").count() == 0, "no prices, no card"
    info("info: sampleGameInfo, price: samplePrice")
    buy = page.inner_text(".gi-buy"); assert "$9.99" in buy and "Lowest ever $0.99" in buy and "Key shops" in buy and "Prices from GG.deals" in buy, buy
    page.click(".gi-buy .btn"); expect("giLink {key: steam:620, url: https://gg.deals/game/portal-2/}", "open GG.deals")
    info("info: sampleGameInfo, price: { ...samplePrice, stores: '0.00', keyshops: null }"); assert "Free" in page.inner_text(".gi-buy") and "Key shops" not in page.inner_text(".gi-buy")
    info("info: sampleGameInfo, price: samplePrice")
    folds = lambda: page.locator(".gi-fold[open]").evaluate_all("(all) => all.map((d) => d.dataset.fold)")
    assert folds() == ["shots", "price"] and "Portal 2 (2011)" not in page.inner_text("#game-info"), folds()
    page.click('summary[data-fold="needs"]'); page.click('summary[data-fold="shots"]'); page.wait_for_timeout(80)
    assert "Broadband connection" in page.inner_text("#game-info")
    info("busy: true, info: sampleGameInfo, price: samplePrice"); assert folds() == ["needs", "price"] and "updating…" in page.inner_text(".gi-from-line"), "an update keeps what is open"
    page.click("#game-back"); page.click('#games-grid [data-key="steam:620"]'); info("info: sampleGameInfo, price: samplePrice"); assert folds() == ["needs", "price"], "remembered"
    page.click('summary[data-fold="shots"]')
    for width in (1600, 980, 600):
        page.set_viewport_size({"width": width, "height": 800}); page.wait_for_timeout(60)
        assert page.evaluate("() => { const m = document.querySelector('.main'); return m.scrollWidth - m.clientWidth; }") <= 0, f"details too wide at {width}"
        shots and page.screenshot(path=os.path.join(shots, f"game-info-{width}.png"))
    page.set_viewport_size({"width": 1240, "height": 800})
    page.click('.gi-facts .link:has-text("Wikipedia")'); expect("giLink {key: steam:620, url: https://en.wikipedia.org/wiki/Portal_2}", "open a link")
    page.click('[data-shot="4"]'); expect("giShot {key: steam:620, index: 4}", "a screenshot in full size")
    page.keyboard.press("ArrowRight"); expect("index: 0", "around to the first one"); assert page.inner_text("#shot-count") == "Screenshot 1 of 5"
    page.click("#shot-prev"); page.wait_for_timeout(80); assert "index: 0" in sent[-1], "each one is fetched once"
    page.evaluate("() => { const url = sampleGameInfo.shots[1].url; onMessage({ type: 'giShot', key: 'steam:620', index: 0, url }); onMessage({ type: 'giShot', key: 'steam:620', index: 4, url }); }")
    assert page.evaluate("() => $('shot-img').src === sampleGameInfo.shots[1].url")
    shots and page.screenshot(path=os.path.join(shots, "game-shot.png"))
    page.keyboard.press("Escape"); assert page.is_hidden("#shot") and page.is_visible("#game-page")
    page.click("#game-more"); page.click('#device-menu [data-act="wrong"]'); expect("giFind {key: steam:620, text: Portal 2}", "search on opening")
    assert page.is_disabled("#gi-auto") and page.inner_text("#gi-note") == "Searching…"
    page.evaluate("""() => onMessage({ type: "giFound", key: "steam:620", busy: false, note: "Only Steam", items: [
      { name: "Portal <i>2</i>", year: "2011", studio: "Valve", from: "Steam", cover: sampleGameInfo.shots[0].url }, { name: "Portal", year: null, studio: null, from: "IGDB", cover: null }] })""")
    assert page.inner_text('[data-id="0"] .gi-choice-text').split("\n") == ["Portal <i>2</i>", "2011 · Valve · Steam"] and page.inner_text("#gi-note") == "Only Steam"
    shots and page.screenshot(path=os.path.join(shots, "game-wrong.png"))
    page.click('#gi-list [data-id="1"]'); page.wait_for_timeout(80)
    assert "giChoose {key: steam:620, id: 1}" in sent[-2] and "giStop" in sent[-1] and page.is_hidden("#wrong"), sent[-2:]
    info("info: sampleGameInfo, fixed: true"); page.click("#game-more"); assert "Details of Portal 2 (2011), chosen by you" in page.inner_text("#device-menu"); page.click("#game-more")
    page.click("#game-more"); page.click('#device-menu [data-act="wrong"]'); page.click("#gi-auto"); page.wait_for_timeout(80); assert "giAuto {key: steam:620}" in sent[-2]
    page.click("#game-more"); page.click('#device-menu [data-act="wrong"]'); page.click("#gi-skip"); page.wait_for_timeout(80); assert "giSkip {key: steam:620}" in sent[-2]
    page.click("#game-more"); page.click('#device-menu [data-act="wrong"]'); page.keyboard.press("Escape"); assert page.is_hidden("#wrong") and page.is_visible("#game-info")

    # artwork: search, choose, back to automatic
    page.click("#game-more"); page.click('#device-menu [data-act="art"]'); expect("artFind {key: steam:620, kind: cover, text: Portal 2}", "search on opening")
    assert page.inner_text("#art-note") == "Searching…" and page.is_disabled("#art-auto") and "automatic · Steam" in page.inner_text("#art-list .now")
    page.evaluate("""() => { const url = library.games.find((g) => g.key === "epic:Sugar").art.cover.url;
      onMessage({ type: "artFound", key: "steam:620", kind: "cover", busy: false, note: null, items: [{ id: 7, url, title: "Portal <i>2</i>", source: "steamgriddb", author: "Me" }, { id: 8, url, title: "Portal", source: "steam" }] });
      onMessage({ type: "artFound", key: "steam:620", kind: "logo", busy: false, note: "late", items: [] }); }""")
    assert page.locator("#art-list button").count() == 2 and page.inner_text('#art-list [data-id="7"] span') == "Portal <i>2</i> · SteamGridDB, by Me"
    shots and page.screenshot(path=os.path.join(shots, "art-picker.png"))
    page.click('#art-list [data-id="7"]'); expect("artPick {key: steam:620, id: 7}", "choose a picture")
    page.evaluate("() => { library.games.find((g) => g.key === 'steam:620').art.cover.picked = true; onMessage(library); }")
    page.click("#art-auto"); expect("artAuto {key: steam:620, kind: cover}", "back to automatic")
    page.click('#art-kind [data-kind="logo"]'); page.fill("#art-text", "Portal"); page.keyboard.press("Enter")
    expect("artFind {key: steam:620, kind: logo, text: Portal}", "search under another name")
    page.click("#art-file"); expect("artFile {key: steam:620, kind: logo}", "a picture from the PC")
    page.evaluate("() => onMessage({ type: 'artPicked', key: 'steam:620', error: 'Too big' })"); assert page.inner_text("#art-note") == "Too big"
    page.keyboard.press("Escape"); assert page.is_hidden("#art") and page.is_visible("#game-page"); expect("artStop", "stop searching")
    page.keyboard.press("Escape"); assert page.is_hidden("#game-page") and page.is_hidden("#game-info") and page.is_visible("#games-library")
    page.select_option("#games-look", "banner"); assert page.locator("#games-grid.banners .game-art").count() == 3
    page.select_option("#games-look", "cover")
    page.click("#games-top"); assert page.inner_text("#game-page h1") == "Hollow Knight"
    page.click("#game-back")

    # the banner moves through the games of the list that have a background
    shown = lambda: page.inner_text("#games-top b")
    page.click("#banner-next"); assert shown() == "Portal 2"
    page.click("#banner-next"); page.click("#banner-next"); assert shown() == "Hollow Knight", "around again"
    page.click("#banner-prev"); assert shown() == "Rocket League"
    page.click('#games-filter [data-source="steam"]'); assert shown() == "Hollow Knight", "only games in the list"
    page.click('#games-filter [data-source="all"]')
    page.evaluate("() => { const quiet = library.games.map((g) => ({ ...g, playing: false })); onMessage({ ...library, games: quiet }); }")
    page.mouse.move(5, 5); page.evaluate("() => document.activeElement.blur()"); assert page.evaluate("() => !!bannerMayMove()")
    page.hover("#games-top"); assert not page.evaluate("() => !!bannerMayMove()"), "it waits under the mouse"

    # artwork settings
    page.click("#games-art"); page.fill("#art-key", "abc123"); page.click("#art-key-save"); expect("artKey {value: abc123}", "save a key")
    page.evaluate("() => onMessage({ type: 'artKey', error: 'No good' })"); assert page.inner_text("#art-key-note") == "No good" and page.is_enabled("#art-key-save")
    shots and page.screenshot(path=os.path.join(shots, "art-settings.png"))
    page.click("#art-online"); expect("artOnline {on: false}", "turn online artwork off")
    page.click("#art-set-close"); assert page.is_hidden("#art-set") and page.input_value("#art-key") == ""

    page.click('.game-tile:has-text("Call of Duty")', button="right"); page.click('#device-menu [data-act="remove"]')
    page.click("#ask-yes"); expect("gbRemoveGame", "remove an added game")
    page.click('.game-tile:has-text("Call of Duty")', button="right"); page.click('#device-menu [data-act="boost"]')
    assert page.is_visible("#page-boost") and page.inner_text("#ge-title") == "Call of Duty"
    page.click("#ge-cancel"); page.click('[data-page="games"]')
    page.click("#games-add"); expect("gamesAdd", "add a game")
    page.click("#games-scan"); expect("gamesScan", "look again")
    page.evaluate("() => onMessage({ type: 'games', busy: false, waiting: true, scanned: false, games: [] })")
    assert page.is_visible("#games-waiting") and page.is_hidden("#games-bar") and page.is_hidden("#games-empty")
    page.evaluate("() => onMessage({ type: 'games', busy: false, waiting: false, scanned: true, games: [] })")
    assert "No games found" in page.inner_text("#games-empty")

    # text shortcuts: the list, the editor, what is wrong with one, and the ideas when there is none
    page.click('[data-page="shortcuts"]')
    assert page.locator(".ts-row").count() == 4 and "<b>" in page.inner_text("#ts-list")
    page.click("label:has(#ts-on)"); expect("tsOn {on: false}", "off")
    page.click("#ts-add"); assert page.input_value("#ts-keys") == ";"
    page.keyboard.type("addr"); page.fill("#ts-text", "Road 1"); page.click('[data-insert="{date}"]')
    assert page.input_value("#ts-text") == "Road 1{date}"
    page.click('[data-insert="{cursor}"]'); page.click('[data-insert="{cursor}"]')
    assert page.input_value("#ts-text").count("{cursor}") == 1
    page.keyboard.press("Control+1"); assert page.is_visible("#page-shortcuts"), "no jumping away behind the editor"
    page.click("#ts-yes"); expect("keys: ;addr", "save a shortcut")
    page.evaluate("() => onMessage({ type: 'shortcutSaved', problem: ';a is already a shortcut.' })")
    assert "already" in page.inner_text("#ts-problem")
    if shots:
        page.screenshot(path=os.path.join(shots, "shortcuts-editor.png"))
    page.evaluate("() => onMessage({ type: 'shortcutSaved', problem: null })"); assert page.is_hidden("#ts-editor")
    page.click('.ts-row:has-text(";sig") .ts-body'); assert page.input_value("#ts-text") == "Best regards,\nRS"
    page.keyboard.press("Control+Enter"); expect("old: ;sig", "change a shortcut")
    page.keyboard.press("Escape"); assert page.is_hidden("#ts-editor")
    page.click('.ts-row:has-text(";sig") [data-remove]'); page.click("#ask-yes"); expect("tsRemove {keys: ;sig}", "delete a shortcut")
    page.evaluate("() => onMessage({ type: 'shortcuts', on: true, items: [] })")
    page.click('[data-idea="1"]'); page.click("#ts-yes"); expect("keys: ;date", "an idea"); page.click("#ts-no")

    # apps: updates with a question first, uninstalling, searching and sorting
    page.click('[data-page="apps"]'); expect("apShow", "the page is opened")

    # my own categories: opening, menus, a new one, choosing apps, an .exe, and an app that is gone
    page.click('#ap-tabs [data-tab="mine"]')
    assert page.locator(".mine-cat").count() == 3 and page.locator(".mine-app").count() == 7 and page.locator(".mine-none").count() == 1
    if shots:
        page.screenshot(path=os.path.join(shots, "my-apps.png"))
    page.click('[data-app="a2"]'); expect("apOpen {id: a2, admin: false}", "open an app")
    page.click('[data-app="a3"]', button="right"); page.click('#device-menu >> text="Open as administrator"'); expect("apOpen {id: a3, admin: true}", "as administrator")
    page.click('[data-app="a2"]', button="right"); assert "administrator" not in page.inner_text("#device-menu")
    if shots:
        page.screenshot(path=os.path.join(shots, "my-apps-menu.png"))
    page.click('#device-menu >> text="Move to Tools and utilities"'); expect("apMineMove {id: a2, to: c2}", "to another category")
    page.click('[data-app="b3"]'); page.click('#device-menu >> text="Pick its .exe…"'); expect("apMineExe {id: b3}", "a click on one that is gone offers its .exe")
    page.click('[data-app="a1"]', button="right"); page.click('#device-menu >> text="Remove from this category"'); expect("apMineRemove {id: a1}", "remove an app")
    page.click('[data-app="a1"]', button="right"); page.click('#device-menu >> text="Rename…"'); assert page.input_value("#mc-name") == "CapCut" and page.is_hidden("#mc-look")
    page.fill("#mc-name", "Cap"); page.keyboard.press("Enter"); expect("apMineName {id: a1, name: Cap}", "rename an app"); assert page.is_hidden("#mc-editor")
    page.click('[data-more="c1"]'); assert "Move up" not in page.inner_text("#device-menu"); page.click('#device-menu >> text="Move down"'); expect("apCatMove {id: c1, by: 1}", "a category goes down")
    page.click('[data-more="c1"]'); page.click('#device-menu >> text="Delete category"'); page.click("#ask-yes"); expect("apCatRemove {id: c1}", "delete a category")
    page.click('[data-more="c1"]'); page.click('#device-menu >> text="Name and icon…"'); page.click('#mc-icons [data-icon="scissors"]')
    page.click("#mc-yes"); expect("apCatPut {id: c1, name: Video editing, icon: scissors}", "another icon")
    page.evaluate("() => onMessage({ type: 'categorySaved', problem: null, id: 'c1' })"); assert page.is_hidden("#mc-editor") and page.is_hidden("#ma-editor")
    page.click("#mine-new"); page.fill("#mc-name", "Video editing")
    page.keyboard.press("Control+1"); assert page.is_visible("#page-apps"), "no jumping away behind the editor"
    if shots:
        page.screenshot(path=os.path.join(shots, "my-apps-new.png"))
    page.click("#mc-yes"); page.evaluate("() => onMessage({ type: 'categorySaved', problem: 'There is already a category called Video editing.', id: null })")
    assert "already" in page.inner_text("#mc-problem")
    page.evaluate("() => onMessage({ type: 'categorySaved', problem: null, id: 'c1' })"); expect("apStart", "a new category goes on to its apps")
    assert "Looking" in page.inner_text("#ma-list") and page.is_disabled("#ma-yes")
    page.evaluate("() => mineSample()"); assert page.locator(".ma-row").count() == 9 and page.locator(".ma-row.there").count() == 2
    page.click('.ma-row:has-text("OBS")'); page.fill("#ma-search", "prem"); page.click('.ma-row:has-text("Premiere")'); page.fill("#ma-search", "")
    assert page.inner_text("#ma-yes") == "Add 2 apps" and page.is_checked('[data-target="app:obs"]')
    page.evaluate("() => onMessage({ type: 'startIcons', icons: { 'app:obs': 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==' } })")
    assert page.is_checked('[data-target="app:obs"]') and page.locator(".ma-row img").count() == 1, "icons come later and the ticks stay"
    if shots:
        page.screenshot(path=os.path.join(shots, "my-apps-add.png"))
    page.click("#ma-exe"); expect("apAddExe {id: c1}", "an .exe"); assert page.is_visible("#ma-editor")
    page.fill("#ma-search", "zzz"); assert ".exe" in page.inner_text("#ma-list")
    page.click("#ma-yes"); expect("apAdd {id: c1, apps: Array(2)}", "add the ticked ones"); assert page.is_hidden("#ma-editor")
    page.keyboard.press("Control+k"); page.keyboard.type("open handbrake"); page.keyboard.press("Enter"); expect("apOpen {id: a3, admin: false}", "from search")
    page.evaluate("() => { window.mineWas = mine; onMessage({ type: 'categories', list: [] }); }")
    if shots:
        page.screenshot(path=os.path.join(shots, "my-apps-empty.png"))
    page.click('[data-idea="Tools and utilities"]'); expect("apCatPut {id: , name: Tools and utilities, icon: toolbox}", "an idea")
    page.evaluate("() => onMessage({ type: 'categorySaved', problem: null, id: 'n' })"); assert page.is_visible("#ma-editor"); page.keyboard.press("Escape"); assert page.is_hidden("#ma-editor")
    page.evaluate("() => onMessage({ type: 'categories', list: mineWas })")
    page.click('#ap-tabs [data-tab="installed"]'); assert "3 updates" in page.inner_text("#ap-tabs")
    name = lambda box, i=0: page.locator(f"{box} .app-name").nth(i).inner_text()
    page.click("#ap-all"); assert "Update 3 apps?" in page.inner_text("#ask")
    page.click("#ask-yes"); expect("apUpdate {keys: Array(3)}", "update all")
    page.click('#ap-updates [data-update] >> nth=0'); page.click("#ask-no"); expect("apUpdate {keys: Array(3)}", "nothing without a yes")
    page.click('#ap-updates [data-update] >> nth=2'); page.click("#ask-yes"); expect("apUpdate {keys: Array(1)}", "try one again")
    page.evaluate("() => onMessage({ ...appUps, busy: 'updating', items: appUps.items.map((u, i) => ({ ...u, note: null, state: ['done', 'downloading', 'waiting'][i], progress: .4 })) })")
    assert page.is_hidden("#ap-all") and page.is_disabled("#ap-list [data-uninstall] >> nth=0") and "40%" == page.evaluate("() => document.querySelector('#ap-updates .bar i').style.width")
    if shots:
        page.screenshot(path=os.path.join(shots, "apps-updating.png"))
    page.click("#ap-cancel"); expect("apCancel", "stop updating")
    page.evaluate("() => onMessage({ ...appUps, busy: null, items: [], missing: true })"); page.click("[data-winget]"); expect("apWinget", "get winget")
    page.select_option("#ap-sort", "size"); assert name("#ap-list").startswith("Visual Studio")
    page.select_option("#ap-sort", "new"); assert name("#ap-list") == "Google Chrome"
    page.fill("#ap-search", "spotify"); assert page.locator("#ap-list .ap-row").count() == 1 and "Store" in name("#ap-list")
    page.click("#ap-list [data-uninstall]"); page.click("#ask-yes"); expect("apRemove {key: Spotify_x}", "uninstall")
    page.fill("#ap-search", "nvidia"); assert page.is_disabled("#ap-list [data-uninstall]")

    # converter: what each kind becomes, the choices that go with a format, dropping, and progress under the mouse
    page.click('[data-page="convert"]'); expect("cvShow {on: true}", "Grim hears that dropped files are to be converted")
    assert page.evaluate("() => document.querySelector('#drag-overlay .drag-box').textContent") == "Drop to convert"
    assert page.inner_text("#cv-start") == "Convert 5 files" and "39 MB" in page.inner_text("#cv-sub"), "the download is said before it happens"
    page.click('[data-kind="picture"] [data-format="pdf"]'); expect("format: pdf", "pictures become PDFs")
    page.select_option('[data-kind="picture"] [data-what="oneFile"]', "true"); expect("oneFile: true", "one PDF for all")
    page.click('[data-kind="picture"] [data-format="ico"]'); assert page.locator('[data-kind="picture"] select').count() == 0, "an icon has no choices"
    page.select_option('[data-kind="video"] [data-what="size"]', "720"); expect("size: 720", "a smaller video")
    page.click('[data-kind="video"] [data-format="gif"]'); assert page.locator('[data-kind="video"] [data-what="size"]').count() == 0, "a GIF has its own size"
    assert "damaged" in page.inner_text("#cv-groups") and "53% smaller" in page.inner_text("#cv-done"), "what went wrong, and what was saved"
    page.click("#cv-start"); expect("cvStart", "convert")
    page.evaluate("() => { cv.items[2].state = 'working'; cv.items[2].progress = .4; onMessage({ ...cv, type: 'convert', busy: true, ffmpeg: true }); }")
    assert page.is_visible("#cv-stop") and page.is_visible("#nav-convert") and page.is_hidden("#cv-start"), "converting"
    page.focus('[data-key="picture-png"]')
    page.evaluate("() => { cv.items[2].progress = .5; onMessage({ ...cv, type: 'convert' }); cv.items[1].state = 'done'; onMessage({ ...cv, type: 'convert' }); }")
    assert page.evaluate("() => document.activeElement.dataset.key") == "picture-png", "progress must not take the keyboard's place"
    assert page.evaluate("() => document.querySelector('[data-part]').style.width") == "50%", "progress"
    page.click('#cv-done [data-do="cvReveal"] >> nth=0'); expect("cvReveal", "show in folder")
    page.click('[data-page="home"]'); assert any("cvShow {on: false}" in x for x in sent[-3:]), "dropped files are sent again on other pages"

    # internet: spans, blocking, the live meter, and a list that changes under the mouse
    page.click('[data-page="internet"]'); expect("inShow {days: 1}", "today")
    assert page.locator(".in-row").count() == 5 and page.locator("#in-list [data-block]").count() == 3 and page.locator("#in-list .in-dot").count() == 2
    page.click('[aria-label="Block Google Chrome"]'); page.click("#ask-yes"); expect("chrome.exe", "block")
    page.evaluate("() => { window.nbWas = nb; onMessage({ ...nb, busy: null, items: [{ path: 'C:\\\\PROGRAM FILES\\\\Google\\\\Chrome\\\\Application\\\\chrome.exe', name: 'chrome', programs: 1, folder: false, grim: true }, { path: 'D:\\\\Tools', name: 'Tools', programs: 3, folder: true, grim: true }] }); }")
    assert page.locator("#in-list .app-tag.still").count() == 2 and page.locator("#in-list [data-allow]").count() == 1
    page.click('[aria-label="Allow Google Chrome"]'); expect("nbAllow", "allow")
    page.click('[data-span="30"]'); expect("inShow {days: 30}", "30 days"); assert page.locator(".in-row").count() == 0 and page.is_visible("#in-busy")
    page.click('[data-span="live"]'); assert page.is_visible("#in-live-bar") and "/s down" in page.inner_text("#in-list")
    box = page.locator('[aria-label="Block Steam"]').bounding_box()
    page.mouse.move(box["x"] + 5, box["y"] + 5); page.mouse.down()
    page.evaluate("() => onMessage({ ...net, liveApps: net.liveApps.map((a) => ({ ...a, received: a.received + 5e9 })) })")
    page.mouse.up(); page.wait_for_timeout(50); assert page.is_visible("#ask"), "a click lands although the list moved on"
    page.click("#ask-no"); page.click("#in-stop"); expect("inLive {on: false}", "stop")
    page.evaluate("() => onMessage({ ...net, live: null, liveProblem: 'Cancelled.', liveApps: [] })")
    page.click("#in-start"); expect("inLive {on: true}", "start"); assert "Cancelled." in page.inner_text("#in-start-card")
    page.click('[data-page="home"]'); page.wait_for_timeout(80); assert any("inWatch {on: false}" in s for s in sent[-4:]), "not measured behind another page"
    page.evaluate("() => onMessage(nbWas)")

    # capture: screenshots, a recording from countdown to file, the settings and the newest files
    page.click('[data-page="capture"]'); expect("cpShow", "look for the newest files")
    page.click("#cp-shoot"); expect("cpShoot {whole: false}", "choose what to capture")
    page.click("#cp-shoot-all"); expect("cpShoot {whole: true}", "the whole screen")
    page.click("#cp-record"); expect("cpRecord {whole: false}", "choose what to record")
    page.click("#cp-record-all"); expect("cpRecord {whole: true}", "record the whole screen")
    page.evaluate("() => { window.cpWas = cp; onMessage({ ...cp, phase: 'countdown' }); }")
    assert page.inner_text("#cp-stop") == "Cancel" and page.is_hidden("#cp-record") and page.is_hidden("#nav-capture")
    page.evaluate("() => onMessage({ ...cp, phase: 'on', elapsed: 3754000 })")
    assert page.inner_text("#cp-time") == "1:02:34" and page.is_visible("#nav-capture")
    if shots:
        page.screenshot(path=os.path.join(shots, "capture-recording.png"))
    page.click("#cp-stop"); expect("cpStop", "stop")
    page.evaluate("() => onMessage({ ...cp, phase: 'saving' })"); assert page.is_visible("#cp-saving") and page.is_hidden("#cp-stop") and page.is_hidden("#cp-clock")
    page.evaluate("() => onMessage({ ...cpWas, supported: false })"); assert page.is_disabled("#cp-record") and page.is_enabled("#cp-shoot") and "1903" in page.inner_text("#cp-status")
    page.evaluate("() => onMessage(cpWas)"); assert page.is_hidden("#cp-status") and page.is_enabled("#cp-record")
    page.click('label:has([data-cp="microphone"])'); expect("cpSet {key: microphone, on: true}", "the microphone")
    page.select_option("#cp-fps", "30"); expect("cpSet {key: fps, number: 30}", "smoothness")
    page.select_option("#cp-size", "small"); expect("cpSet {key: small, on: true}", "smaller files")
    assert page.locator("#cp-list .cp-item").count() == 5 and page.locator("#cp-list .app-tag").count() == 2 and "<b>" in page.inner_text("#cp-list")
    page.click(".cp-item >> nth=1"); expect("cpOpen {id: c1}", "open")
    page.click(".cp-item >> nth=0", button="right"); assert "Copy picture" not in page.inner_text("#device-menu"), "a video can't be copied as a picture"
    page.keyboard.press("Escape"); page.click(".cp-item >> nth=1", button="right"); page.click('#device-menu >> text="Copy picture"'); expect("cpCopy {id: c1}", "copy")
    page.evaluate("() => { window.itemsWas = cpItems; onMessage({ type: 'captures', items: [] }); }"); assert page.is_visible("#cp-none")
    page.evaluate("() => onMessage({ type: 'captures', items: itemsWas })")
    page.click("#cp-keys"); assert page.is_visible("#cpShot-change")
    page.click("#cpShot-change"); page.keyboard.press("Control+Shift+9"); assert any("cpShotHotkey" in s for s in sent[-8:]), sent[-8:]
    page.click("#cpRec-clear"); expect("cpRecClearHotkey", "no shortcut")
    page.click('[data-page="capture"]'); page.click("#cp-shots"); assert page.is_visible("#page-files")

    # translate: the screen, codes, typed text, the languages, the options and the recent ones
    page.click('[data-page="home"]'); page.click('[data-page="translate"]'); expect("trShow", "look at the languages")
    page.click("#tr-screen"); expect("trScreen", "translate the screen")
    page.click("#tr-code"); expect("trCode", "read a code")
    page.fill("#tr-text", "Good morning"); page.wait_for_timeout(600); expect("trType {text: Good morning, into: other", "typed text")
    page.evaluate("() => onMessage({ type: 'translated', seq: trSeq - 1, from: 'en', into: 'ar', result: 'old' })"); assert "old" not in page.inner_text("#tr-out"), "an older answer is left out"
    page.evaluate("() => onMessage({ type: 'translated', seq: trSeq, from: 'en', into: 'ar', result: 'صباح <b>الخير</b>' })")
    assert "<b>" in page.inner_text("#tr-out") and page.inner_text("#tr-about") == "English to Arabic"
    if shots:
        page.screenshot(path=os.path.join(shots, "translate-typed.png"))
    page.click("#tr-copy"); expect("trCopy {text: صباح", "copy the translation")
    page.click("#tr-google"); expect("trGoogle {text: Good morning", "Google only when asked")
    page.evaluate("() => onMessage({ type: 'translated', seq: trSeq, from: 'de', into: 'ar', missing: 'de' })"); page.click("#tr-out [data-add]"); expect("trAdd {code: de}", "get the missing language")
    page.fill("#tr-text", ""); page.wait_for_timeout(600); assert page.inner_text("#tr-out") == "" and page.is_hidden("#tr-copy")
    assert page.locator("#tr-list .tr-row").count() == 3 and "<b>" in page.inner_text("#tr-list")
    page.click('#tr-list [data-act="trOpen"]'); expect("trOpen {id: t2}", "open a link again")
    page.click('#tr-list [data-act="trCopy"] >> nth=0'); expect("trCopy {id: t1}", "copy again")
    page.click('#tr-list [data-act="trForget"] >> nth=0'); expect("trForget {id: t1}", "forget one")
    page.click("#tr-clear"); expect("trForget", "forget all")
    page.click('#tr-langs [data-reader="fr"]'); expect("trReader {code: fr}", "Windows' reader")
    page.click('#tr-langs [data-add="tr"]'); expect("trAdd {code: tr}", "add a language")
    page.click('#tr-langs [data-remove="fr"]'); expect("trRemove {code: fr}", "remove a language")
    page.evaluate("() => { window.trWas = tr; onMessage({ ...tr, adding: 'Turkish', progress: .4 }); }"); assert page.is_visible("#tr-langs progress") and page.locator("#tr-langs [data-add]:enabled").count() == 0
    page.click("#tr-langs [data-stop]"); expect("trStop", "stop the download")
    page.evaluate("() => onMessage({ ...trWas, history: [], languages: trWas.languages.map((l) => ({ ...l, here: l.code === 'en' })) })")
    assert page.is_visible("#tr-get") and "68 MB" in page.inner_text("#tr-get-now") and page.is_hidden("#tr-recent"); page.click("#tr-get-now"); expect("trAdd {code: ar}", "the first download")
    page.evaluate("() => onMessage(trWas)"); assert page.is_hidden("#tr-get")
    page.click('label:has([data-tr="openLinks"])'); expect("trSet {key: openLinks, on: true}", "an option")
    page.select_option("#tr-into", "en"); expect("trSet {key: into, text: en}", "always English")
    page.select_option("#tr-size", "huge"); expect("trSet {key: size, text: huge}", "very large")
    page.click("#tr-keys"); page.click("#trText-change"); page.keyboard.press("Control+Shift+8"); assert any("trTextHotkey" in s for s in sent[-10:]), sent[-10:]
    page.click("#trCode-clear"); expect("trCodeClearHotkey", "no shortcut")

    # the small window: a translation, a missing language, codes
    small = page.context.browser.new_context().new_page(); told = []
    small.on("console", lambda m: None if (m.location or {}).get("url", "").endswith("/favicon.ico") else (errors if m.type == "error" else told).append(m.text)); small.on("pageerror", lambda e: errors.append(str(e)))
    small.set_viewport_size({"width": 500, "height": 420}); small.goto(URL.replace("index.html", "translate.html"))
    small.evaluate("""() => { window.base = { type: 'view', theme: '', accent: 'blue', size: '', stay: false, note: '', codes: [], texts: ['Low <b>memory</b>.', 'Try again.'], done: ['ذاكرة منخفضة.', 'حاول مرة أخرى.'], from: 'en', into: 'ar', original: true, languages: [{ code: 'en', name: 'English' }, { code: 'ar', name: 'Arabic' }] };
      onMessage({ ...base, kind: 'text', title: 'English to Arabic' }); }""")
    assert "<b>" in small.inner_text(".was") and small.inner_text("[data-into].on") == "العربية" and any(t.startswith("size") for t in told)
    if shots:
        small.screenshot(path=os.path.join(shots, "translate-window.png"))
    small.click('[data-into="en"]'); small.click('[data-do="copy"]'); small.click('[data-do="google"]'); small.select_option("#from", "ar"); small.click("#stay")
    assert [t.split(" ")[0] for t in told if not t.startswith("size")] == ["into", "copy", "google", "from", "stay"], told
    small.evaluate("() => onMessage({ ...base, kind: 'need', title: 'Get Arabic', note: 'Once.', megabytes: 68, progress: null })"); small.click('[data-do="fetch"]'); assert told[-1].startswith("fetch")
    small.evaluate("() => { onMessage({ ...base, kind: 'need', title: 'Getting Arabic', note: '', megabytes: 68, progress: 0 }); onMessage({ type: 'progress', value: .5 }); }"); assert small.evaluate("document.querySelector('progress').value") == .5
    small.evaluate("""() => onMessage({ ...base, kind: 'codes', title: '2 codes', codes: [{ kind: 'link', title: 'Link', text: 'https://paypal.com@evil.example/<i>', link: 'https://evil.example/', fields: [{ name: 'Opens', value: 'evil.example' }, { name: 'Careful', value: 'the address has a name in front of the site' }] },
      { kind: 'wifi', title: 'Wi-Fi network', text: 'WIFI:', link: null, fields: [{ name: 'Name', value: 'Home' }, { name: 'Password', value: 'secret' }] }] })""")
    if shots:
        small.screenshot(path=os.path.join(shots, "translate-codes.png"))
    assert small.locator('[data-do="open"]').count() == 1 and small.locator(".careful").count() == 1; small.click('[data-do="copyCode"] >> nth=1'); assert told[-1] == 'copyCode {"i":1}', told[-1]
    small.keyboard.press("Escape"); assert told[-1].startswith("hide")
    # Without its files the translator says so, after starting for real.
    small.route("**/nothing/*", lambda r: r.fulfill(status=404, body="")); errors_were = len(errors)
    small.evaluate("() => onMessage({ type: 'work', id: 7, steps: [{ pair: 'en-ar', url: location.origin + '/nothing/' }], texts: ['Hi'] })")
    small.wait_for_function("() => !waiting.size", timeout=20000); assert any(t.startswith("failed") and "isn't there" in t for t in told), told[-2:]
    del errors[errors_were:]                        # the 404 itself
    small.close()

    # add-ons: the list, getting one, its page out of its own folder, its shortcut, its place in the sidebar, and gone again
    page.click('[data-page="home"]'); page.click('[data-page="addons"]'); expect("addonsShow", "look what is published")
    assert page.locator("#ad-list .ad").count() == 2 and page.locator("#ad-list b").count() == 0, "an add-on's words are only text"
    page.click("#ad-look"); expect("addonsLook", "check for new ones")
    page.evaluate("() => { window.adFirst = addOns; onMessage({ ...adFirst, looking: true }); }"); assert page.is_disabled("#ad-look")
    page.evaluate("() => onMessage({ ...adFirst, list: [...adFirst.list, { ...adFirst.list[0], id: 'three', name: 'Three' }] })"); assert page.is_enabled("#ad-look") and page.inner_text("#toast") == "New: Three" and page.locator("#ad-list .ad").count() == 3, page.inner_text("#toast")
    for over, says in (("{}", "An update is ready: Another <b>one</b>"), ("{ offline: true }", "The list of add-ons couldn't be reached."), ("{ list: [] }", "Nothing new.")):
        page.click("#ad-look"); page.evaluate(f"() => {{ onMessage({{ ...adFirst, looking: true }}); onMessage({{ ...adFirst, ...{over} }}); }}"); assert page.inner_text("#toast") == says, page.inner_text("#toast")
    page.evaluate("() => onMessage(adFirst)")
    page.click('[data-id="ask-grim"] [data-ad="add"]'); expect("addonAdd {id: ask-grim}", "add it")
    page.click('[data-id="two"] [data-ad="turn"]'); expect("addonTurn {id: two, on: true}", "turn it on"); page.click('[data-id="two"] [data-ad="update"]'); expect("addonUpdate {id: two}", "the newer one")
    page.click('[data-id="two"] [data-ad="remove"]'); page.click("#ask-yes"); expect("addonRemove {id: two}", "remove it")
    page.evaluate("""() => { const was = send; window.send = (cmd, x = {}) => (cmd === "addon" ? console.log("→", `${x.id}.${x.name}`, x.data) : was(cmd, x)); window.adWas = addOns;
      window.adIs = (over) => onMessage({ ...adWas, list: [{ ...adWas.list[0], ...over }, adWas.list[1]] }); window.tell = (message) => onMessage({ type: "addon", id: "ask-grim", message }); adIs({ fetching: .4 }); }""")
    assert "40%" in page.inner_text('[data-id="ask-grim"]')
    page.evaluate("() => adIs({ added: true, on: true, runs: true, page: 'https://addons.grim.invalid/ask-grim-12345678', shortcut: 'Ctrl + Alt + G' })"); page.wait_for_selector('[data-page="addon-ask-grim"]')
    assert order()[-2:] == ["addon-ask-grim", "settings"], order()
    page.click("#addon-ask-grim-change"); page.keyboard.press("Control+Shift+7"); assert any("addon-ask-grimHotkey" in s for s in sent[-9:]), sent[-9:]
    page.click('[data-id="ask-grim"] [data-ad="noKeys"]'); expect("addonClearHotkey {id: ask-grim}", "no shortcut")
    page.click('[data-id="ask-grim"] [data-ad="open"]'); expect("ask-grim.show", "its page is opened")
    if shots:
        page.click('[data-page="addons"]'); page.screenshot(path=os.path.join(shots, "addons.png")); page.click('[data-page="addon-ask-grim"]')

    # ask grim: the talk, what has to be allowed, what it can do, the rules, models and options
    page.evaluate("async () => { window.was = (await import('https://addons.grim.invalid/ask-grim-12345678/preview.js')).default; was.forEach(tell); }")
    for width in (2560, 980, 600):
        page.set_viewport_size({"width": width, "height": 800})
        for tab in ("talk", "try", "rules", "options"):
            page.click(f'#ak-tabs [data-tab="{tab}"]'); page.wait_for_timeout(30)
            assert page.evaluate("() => document.querySelector('.main').scrollWidth <= document.querySelector('.main').clientWidth"), f"Ask Grim › {tab} is too wide at {width}"
    page.set_viewport_size({"width": 1240, "height": 800}); page.click('#ak-tabs [data-tab="talk"]')
    assert page.locator("#ak-talk b").count() == 3 and "<b>" in page.inner_text("#ak-talk") and page.locator("#ak-talk .av-code").count() == 1, "an answer's own HTML is only text"
    assert page.is_visible('[data-page="addon-ask-grim"] .nav-dot'), "something waits to be allowed"
    page.click('#ak-talk [data-av-yes="s4"]'); expect("ask-grim.answer {id: s4, on: true}", "allow it")
    page.click('#ak-talk [data-av-no="s4"]'); expect("ask-grim.answer {id: s4, on: false}", "don't")
    page.click("#ak-talk .av-links .av-link >> nth=0"); expect("ask-grim.link {url: https://dotnet.microsoft.com/}", "open a source")
    page.click("#ak-talk [data-av-copy]"); expect("ask-grim.copy {text: Get-ChildItem", "copy the code")
    page.click('#ak-talk [data-av-good="a2"]'); expect("ask-grim.rate {id: a2, good: true}", "good")
    page.click('#ak-talk [data-av-bad="a3"]'); expect("ask-grim.rate {id: a3, good: false}", "not what I wanted")
    page.fill("#ak-wrong-text", "Always give the release date"); page.press("#ak-wrong-text", "Enter"); expect("ask-grim.remember {text: Always give the release date}", "becomes a rule"); assert page.is_hidden("#ak-wrong")
    page.fill("#ak-q", "Hello"); page.press("#ak-q", "Shift+Enter"); assert "\n" in page.input_value("#ak-q"); page.press("#ak-q", "Enter"); expect("ask-grim.ask {text: Hello}", "ask"); assert page.input_value("#ak-q") == ""
    page.evaluate("() => { tell({ ...was[0], busy: true }); }"); assert page.is_visible("#ak-stop") and page.is_hidden("#ak-send"); page.click("#ak-stop"); expect("ask-grim.stop", "stop")
    page.evaluate("() => tell(was[0])"); page.click("#ak-new"); expect("ask-grim.clear", "a new talk")
    page.evaluate("() => tell(was[0])"); page.click("#ak-talk [data-av-unkeep] >> nth=1"); expect("ask-grim.unkeep {id: a3, at: 1}", "take a detail back")
    page.evaluate("() => tell({ ...was[0], turns: [{ id: 'r', question: '/shows', state: 'done', quick: true, steps: [], kept: [], text: 'New:\\n' + Array.from({ length: 160 }, (_, i) => `- [Episode ${i}](https://example.com/${i})`).join('\\n') }] })")
    assert page.locator("#ak-talk li:visible").count() == 15; page.click("#ak-talk summary:has-text('Show 145 more')"); assert page.locator("#ak-talk li:visible").count() == 160
    page.click('#ak-tabs [data-tab="tasks"]'); page.evaluate("() => tell(was[1])"); page.click('#ak-tasks [data-task-run="news"]'); expect("ask-grim.ask {text: /news}", "check a website now")
    page.click('#ak-tabs [data-tab="tasks"]'); page.click("#ak-task-new"); page.fill("#ak-task-name", "shows"); page.fill("#ak-task-url", "example.com"); page.select_option("#ak-task-every", "6"); page.click("#ak-task-save"); expect("ask-grim.taskSave {was: , name: shows, url: example.com, words: , every: 6}", "a new task")
    page.evaluate("() => tell({ type: 'task', problem: 'No' })"); assert page.inner_text("#ak-task-problem") == "No"; page.evaluate("() => tell({ type: 'task', problem: null })"); assert page.is_hidden("#ak-task")
    page.evaluate("() => tell(was[0])"); page.click('#ak-tabs [data-tab="talk"]'); page.fill("#ak-q", "/"); assert page.locator("#ak-slash .av-cmd").all_inner_texts()[0].split() == ["/news", "What", "is", "new", "on", "example.com"]
    if shots:
        page.screenshot(path=os.path.join(shots, "ask-slash.png"))
    page.press("#ak-q", "ArrowDown"); page.press("#ak-q", "Enter"); assert page.input_value("#ak-q") == "/add " and "address" in page.inner_text("#ak-slash")
    page.type("#ak-q", "example.org"); page.press("#ak-q", "Enter"); expect("ask-grim.ask {text: /add example.org}", "add a website from the list")
    page.fill("#ak-q", "/ne"); page.press("#ak-q", "Tab"); expect("ask-grim.ask {text: /news}", "a website from the list"); page.fill("#ak-q", "/"); page.press("#ak-q", "Escape"); assert page.is_hidden("#ak-slash"); page.fill("#ak-q", ""); page.click('#ak-tabs [data-tab="tasks"]')
    page.click('#ak-tasks [data-task-delete="news"]'); page.click("#ask-yes"); expect("ask-grim.taskDelete {name: news}", "delete a task"); page.click('#ak-tabs [data-tab="talk"]')
    page.evaluate("() => tell({ ...was[0], turns: [] })"); assert page.is_visible("#ak-empty"); page.click("#ak-first [data-try] >> nth=0"); expect("ask-grim.ask {text: Write a PowerShell script that lists my 10 biggest files}", "an example")
    page.evaluate("() => tell({ ...was[0], ready: false, turns: [] })"); assert page.is_visible("#ak-get") and page.is_hidden("#ak-bar"); page.click('#ak-get [data-ak-get="qwen4"]'); expect("ask-grim.aiFetch {id: qwen4}", "download one")
    akPlace = lambda place: page.evaluate("(place) => tell({ ...was[1], ai: { ...was[1].ai, ready: false, ollama: [], place } })", place)
    akPlace("opening"); assert "Opening Ollama" in page.inner_text("#ak-get") and page.locator("#ak-get [data-ak-look]").count() == 0
    akPlace("closed"); page.click("#ak-get [data-ak-look]"); expect("ask-grim.aiLook", "open Ollama")
    page.evaluate("() => tell({ ...was[1], ai: { ...was[1].ai, models: was[1].ai.models.map((m) => ({ ...m, other: m.id === 'qwen4' ? 'qwen3.5:4b' : null })) } })"); assert page.locator('#ak-get [data-ak-get="qwen4"]').count() == 0 and "You have this one in Ollama" in page.inner_text("#ak-get"); page.evaluate("() => tell(was[1])")
    page.click('#ak-get [data-ak-use="ollama:qwen3.8:27b"]'); expect("ask-grim.aiSet {key: model, text: ollama:qwen3.8:27b}", "one from Ollama")
    page.evaluate("() => { tell(was[0]); tell({ ...was[1], ai: { ...was[1].ai, fetching: 'gemma12', progress: .3 } }); }"); page.click('#ak-tabs [data-tab="options"]'); assert "30%" in page.inner_text("#ak-models"); page.click("#ak-models [data-ak-stop]"); expect("ask-grim.aiFetchStop", "stop the download")
    page.evaluate("() => tell(was[1])"); page.click('#ak-models [data-ak-remove="qwen9"]'); page.click("#ask-yes"); expect("ask-grim.aiRemove {id: qwen9}", "remove a model")
    page.select_option("#ak-think", "always"); expect("ask-grim.set {key: think, text: always}", "think first")
    page.select_option("#ak-keep", "0"); expect("ask-grim.aiSet {key: keep, text: 0}", "keep it loaded"); page.click("#ak-free"); expect("ask-grim.aiFree", "free the memory")
    page.click('#ak-tabs [data-tab="talk"]'); page.fill("#ak-q", "skip this song"); assert "aiWarm" not in "".join(sent[-2:]), "a plain command doesn't load the AI"; page.fill("#ak-q", "why is my pc slow"); expect("ask-grim.aiWarm", "loads while it's typed"); page.fill("#ak-q", "")
    page.click('#ak-tabs [data-tab="try"]'); page.click('#ak-tries [data-try="شغل قائمة الجيم"]'); expect("ask-grim.ask {text: شغل قائمة الجيم}", "in Arabic"); assert page.is_visible("#ak-talk")
    page.click('#ak-tabs [data-tab="rules"]'); page.click('#ak-rules [data-rule="coding.md"]'); assert "Fix the cause" in page.input_value("#ak-rule-text") and page.is_disabled("#ak-rule-save")
    page.fill("#ak-rule-text", "- Only C#"); page.evaluate("() => tell({ ...was[1], examples: 4 })"); assert page.input_value("#ak-rule-text") == "- Only C#", "what is being written stays"
    page.click('#ak-rules [data-rule="about-me.md"]'); page.click("#ask-no"); assert page.input_value("#ak-rule-name") == "coding.md"
    page.click("#ak-rule-save"); expect("ask-grim.ruleSave {name: coding.md, use: coding, about: Read only when", "save a rule file")
    page.evaluate("() => tell({ type: 'rule', problem: null })"); assert page.is_disabled("#ak-rule-save")
    page.click("#ak-rule-new"); page.fill("#ak-rule-name", "work"); page.fill("#ak-rule-text", "x"); page.click("#ak-rule-save"); expect("ask-grim.ruleSave {name: work, use: always", "a new file")
    page.evaluate("() => tell({ type: 'rule', problem: 'Use letters.' })"); assert page.inner_text("#ak-rule-problem") == "Use letters."
    page.click('#ak-rules [data-rule="learned.md"]'); page.click("#ask-yes"); page.click("#ak-rule-delete"); page.click("#ask-yes"); expect("ask-grim.ruleDelete {name: learned.md}", "delete a file")
    page.click("#ak-forget-habits"); expect("ask-grim.forget {what: habits}", "forget the habits"); page.click("#ak-rule-folder"); expect("ask-grim.ruleFolder", "the folder")
    page.click('#ak-tabs [data-tab="options"]'); page.click("#ak-keys"); assert page.is_visible("#page-addons")
    # without the AI, and the websites for shows
    page.click('[data-page="addon-ask-grim"]'); page.evaluate("() => { tell({ ...was[0], ai: false, turns: [] }); tell({ ...was[1], settings: { ...was[1].settings, ai: false, trusted: 'Example https://example.com/' } }); }")
    assert page.is_hidden("#ak-ai-only"); page.click('.switch[data-ak="ai"]'); expect("ask-grim.set {key: ai, on: true}", "turn the AI on"); page.click('#ak-tabs [data-tab="talk"]')
    assert "AI is off" in page.inner_text("#ak-says") and page.is_visible("#ak-bar"); page.click('#ak-first [data-try="/watch"]'); expect("ask-grim.ask {text: /watch}", "find a show")
    page.click('#ak-tabs [data-tab="tasks"]'); assert "example.com" in page.input_value("#ak-trusted"); page.fill("#ak-trusted", "example.org"); page.press("#ak-trusted", "Tab"); page.select_option("#ak-shows-in", "edge"); expect("ask-grim.set {key: showsIn, text: edge}", "the browser for shows")
    assert any("key: trusted, text: example.org" in s for s in sent[-4:]), sent[-4:]
    if shots:
        page.screenshot(path=os.path.join(shots, "ask-watch.png")); page.click('#ak-tabs [data-tab="options"]'); page.screenshot(path=os.path.join(shots, "ask-off.png"))
    page.evaluate("() => was.forEach(tell)")
    # the music it asks this page for
    does = lambda **args: (page.evaluate("(args) => onMessage({ type: 'musicDo', id: 'm1', args })", args), page.wait_for_timeout(80), sent[-1])[2]
    page.evaluate("() => { window.muWas = mu.lists; mu.lists = [{ name: 'Gym', songs: [{ title: 'a', path: 'C:/a.mp3' }] }, { name: 'أغاني الجيم', songs: [] }]; }")
    assert "addonMusicDid {id: m1, text: Playing “Gym”" in does(do="play_playlist", name="my gym playlist", place="pc"), sent[-1]
    assert "أغاني الجيم" in does(do="play_playlist", name="اغاني الجيم", place="pc") and "no playlist called" in does(do="play_playlist", name="Jazz", place="pc") and "failed: true" in sent[-1]
    assert "text: The volume" in does(do="volume", volume=30, place="pc") and page.evaluate("Math.round(flpVolume() * 100)") == 30
    assert "command: vol 50" in does(do="volume", volume=50, place="party") and "command: play Halo" in does(do="play_song", name="Halo", place="party")
    page.evaluate("() => onMessage({ type: 'musicDo', id: 'm2', args: { do: 'play_song', name: 'Nothing like it', place: 'pc' } })"); page.wait_for_timeout(300); expect("addonMusicDid {id: m2, text: No song like", "says that it isn't there")
    page.evaluate("() => { mu.lists = muWas; }")

    # bookmarks: a file, its dead links, copies, folders and titles, each link, and the new file
    page.evaluate("""async () => { onMessage({ ...adWas, list: [{ ...adWas.list[0], id: "bookmarks", name: "Bookmarks", added: true, on: true, runs: true, page: "https://addons.grim.invalid/bookmarks-12345678" }] });
      window.bmTell = (message) => onMessage({ type: "addon", id: "bookmarks", message }); window.bmWas = (await import("https://addons.grim.invalid/bookmarks-12345678/preview.js")).default; }""")
    page.wait_for_selector('[data-page="addon-bookmarks"]'); page.click('[data-page="addon-bookmarks"]'); expect("bookmarks.show", "its page is opened")
    bm = lambda over="{}", file="{}", ai="{}": page.evaluate(f"() => {{ const a = bmWas[0]; bmTell({{ ...a, ...{over}, file: a.file && {{ ...a.file, ...{file} }}, ai: {{ ...a.ai, ...{ai} }} }}); }}")
    page.evaluate("() => bmTell({ ...bmWas[0], file: null })"); assert page.is_visible("#bm-none") and page.is_hidden("#bm-work"); page.click("#bm-pick"); expect("bookmarks.pick", "choose a file")
    if shots: page.screenshot(path=os.path.join(shots, "bookmarks-none.png"))
    bm(); expect("bookmarks.rows {tab: all, words: , from: 0}", "the links"); page.evaluate("() => bmTell(bmWas[1])")
    assert page.locator("#bm-list .bm-row").count() == 5 and page.locator("#bm-list .bm-row b").count() == 2 and page.locator("#bm-list i").count() == 0, "titles are only text"
    for width in (2560, 1600, 980, 600):
        page.set_viewport_size({"width": width, "height": 800})
        for tab in ("trees", "all"):
            page.click(f'#bm-tabs [data-tab="{tab}"]'); page.evaluate("() => { bmTell(bmWas[1]); bmTell(bmWas[2]); }"); page.wait_for_timeout(40)
            assert page.evaluate("() => { const m = document.querySelector('.main'); return m.scrollWidth <= m.clientWidth && [...document.querySelectorAll('#page-addon-bookmarks *')].every((e) => e.getBoundingClientRect().right <= m.getBoundingClientRect().right + 1); }"), f"bookmarks {tab} sticks out at {width}"
            if shots: page.screenshot(path=os.path.join(shots, f"bookmarks-{tab}-{width}.png"))
    page.set_viewport_size({"width": 1240, "height": 800})
    page.click('[data-id="2"] [data-bm-use]'); expect("bookmarks.use {id: 2, url: https://web.archive.org/", "the saved copy"); page.click('[data-id="2"] [data-bm-other="0"]'); expect("bookmarks.use {id: 2, url: https://skins.webamp.org/, title: Winamp Skin Museum}", "another site")
    page.click('[data-id="3"] [data-bm-use]'); expect("url: https://tech.example.com/ar", "the new address"); page.click('[data-id="2"] [data-bm-do="alike"]'); expect("bookmarks.alike {id: 2}", "find similar")
    page.click('[data-id="1"] [data-bm-do="out"]'); expect("bookmarks.out {id: 1, on: true}", "leave out"); page.click('[data-id="4"] [data-bm-do="in"]'); expect("bookmarks.out {id: 4, on: false}", "keep it"); page.click('[data-id="1"] [data-bm-do="undo"]'); expect("bookmarks.undo {id: 1}", "undo")
    page.click('[data-id="1"] [data-bm-open]'); expect("bookmarks.open {url: https://www.figma.com/}", "open it")
    page.click('[data-id="1"] [data-bm-do="edit"]'); page.fill('.bm-edit [name="title"]', "My Figma"); page.press('.bm-edit [name="title"]', "Enter"); expect("bookmarks.edit {id: 1, title: My Figma, url: https://www.figma.com/, folder: Design}", "edit")
    page.evaluate("() => bmTell({ type: 'row', row: { ...bmWas[1].rows[0], title: 'My Figma' } })"); assert page.locator(".bm-edit").count() == 0 and "My Figma" in page.inner_text('#bm-list [data-id="1"]'), (page.locator(".bm-edit").count(), page.inner_text("#bm-list")[:200])
    page.fill("#bm-q", "news"); page.wait_for_timeout(200); expect("bookmarks.rows {tab: all, words: news, from: 0}", "search"); page.evaluate("() => bmTell({ ...bmWas[1], total: 0, rows: [] })"); assert "Nothing with these words" in page.inner_text("#bm-list"); page.fill("#bm-q", ""); page.wait_for_timeout(200)
    page.evaluate("() => bmTell(bmWas[1])"); page.click("#bm-more"); expect("from: 5}", "more"); page.evaluate("() => bmTell({ ...bmWas[1], from: 5, rows: bmWas[1].rows.map((r) => ({ ...r, id: r.id + 5 })) })"); assert page.locator(".bm-row").count() == 10
    page.click('[data-bm-all="deadOut"]'); assert "bookmarks.deadOut" in sent[-2] and "bookmarks.rows" in sent[-1], sent[-2:]
    page.click("#bm-copies"); assert "bookmarks.copies {on: false}" in sent[-2], sent[-2:]
    page.click("#bm-check"); expect("bookmarks.check", "check"); bm("{ busy: 'check', done: 30, total: 400 }"); assert "30 of 400" in page.inner_text("#bm-check-text") and page.is_disabled("#bm-suggest"); page.click("#bm-check ~ [data-bm-stop]"); expect("bookmarks.stop", "stop"); bm()
    page.click("#bm-suggest"); expect("bookmarks.folders", "suggest folders"); page.fill("#bm-folders", "Games\nWork"); bm("{ done: 1 }"); assert page.input_value("#bm-folders") == "Games\nWork", "what was typed stays"
    page.click("#bm-sort"); page.click("#ask-yes"); page.wait_for_timeout(50); expect("bookmarks.sort {folders: Games\nWork}", "sort")
    page.click('[data-bm-option="barToo"]'); expect("bookmarks.option {key: barToo, on: true}", "the bar too"); page.click("#bm-games"); expect("bookmarks.aiSet {key: inGames, on: true}", "in games")
    bm(ai="{ ready: false, ollama: [] }"); assert page.is_hidden("#bm-sort") and page.is_visible("#bm-titles"); page.click("[data-bm-look]"); expect("bookmarks.aiLook", "look again"); page.click('[data-bm-get="gemma12"]'); expect("bookmarks.aiFetch {id: gemma12}", "get an AI"); bm(ai="{ ready: false, ollama: [], fetching: 'gemma12', progress: .3 }"); assert "30%" in page.inner_text("#bm-ai"); bm()
    page.click("#bm-file"); expect("bookmarks.save {as: file}", "save"); page.evaluate("() => bmTell({ type: 'saved', name: 'new.html', links: 371, page: false })"); assert "371 links" in page.inner_text("#bm-saved"); page.click("#bm-page"); expect("bookmarks.save {as: page}", "as a page")
    page.click("#bm-close"); page.click("#ask-yes"); page.wait_for_timeout(50); expect("bookmarks.close", "another file")
    # transcript: an address or a file, its words, searching them, and the options
    page.evaluate("""async () => { onMessage({ ...adWas, list: [{ ...adWas.list[0], id: "transcript", name: "Transcript", added: true, on: true, runs: true, page: "https://addons.grim.invalid/transcript-12345678" }] });
      window.tcTell = (message) => onMessage({ type: "addon", id: "transcript", message }); window.tcWas = (await import("https://addons.grim.invalid/transcript-12345678/preview.js")).default; }""")
    page.wait_for_selector('[data-page="addon-transcript"]'); page.click('[data-page="addon-transcript"]'); expect("transcript.show", "its page is opened")
    assert page.evaluate("() => [...document.querySelectorAll('#page-addon-transcript [id]')].filter((e) => document.querySelectorAll('#' + e.id).length > 1).length") == 0, "its ids are its own"
    tc = lambda over="{}", doc="{}": page.evaluate(f"() => {{ const a = tcWas[0]; tcTell({{ ...a, ...{over}, doc: {doc} && {{ ...a.doc, ...{doc} }} }}); }}")
    fits = lambda: page.evaluate("() => { const m = document.querySelector('.main'); return m.scrollWidth <= m.clientWidth && [...document.querySelectorAll('#page-addon-transcript *')].every((e) => e.getBoundingClientRect().right <= m.getBoundingClientRect().right + 1); }")
    for name, doc in (("none", "null"), ("words", "{}")):
        tc(doc=doc); page.evaluate("() => tcTell(tcWas[1])")
        for width in (2560, 980, 600, 1240):
            page.set_viewport_size({"width": width, "height": 800}); page.wait_for_timeout(40); assert fits(), f"transcript {name} sticks out at {width}"
            if shots: page.screenshot(path=os.path.join(shots, f"transcript-{name}-{width}.png"))
    tc(doc="null"); assert page.is_visible("#tc-none") and page.is_hidden("#tc-does") and page.locator("#tc-recent i").count() == 0, "titles are only text"
    page.fill("#tc-url", "https://youtu.be/aaaaaaaaaaa"); page.press("#tc-url", "Enter"); expect("transcript.read {url: https://youtu.be/aaaaaaaaaaa}", "read it"); page.click("#tc-pick"); expect("transcript.pick", "choose a file")
    page.click('[data-tc-again="2"]'); expect("transcript.again {kind: file, id: C:", "one from before"); page.click("#tc-forget"); expect("transcript.forget", "clear the list")
    tc("{ busy: true }", "null"); assert page.is_disabled("#tc-read") and page.is_disabled("#tc-pick"); page.click("#tc-stop"); expect("transcript.stop", "stop")
    tc("{ problem: 'No <b>captions</b>' }", "null"); assert page.inner_text("#tc-problem") == "No <b>captions</b>"
    tc(doc="{ key: 2 }"); expect("transcript.lines", "its words are asked for"); page.evaluate("() => tcTell({ ...tcWas[1], key: 1 })"); assert page.locator(".tc-line").count() == 0, "the words of another one"
    page.evaluate("() => tcTell({ ...tcWas[1], key: 2 })"); assert page.locator(".tc-line:visible").count() == 8 and page.locator("#tc-lines b").count() == 0 and page.is_hidden("#tc-problem")
    page.click('.tc-line[data-n="2"]'); expect("transcript.open {line: 2}", "the video at that line")
    page.fill("#tc-q", "MAP"); page.wait_for_timeout(200); assert page.locator(".tc-line").count() == 3 and page.locator(".tc-line mark").first.inner_text() == "map" and page.inner_text("#tc-found") == "3 lines"
    page.click('.tc-line[data-n="5"]'); expect("transcript.open {line: 5}", "the right one while searching"); page.fill("#tc-q", "(.*"); page.wait_for_timeout(200); assert "Nothing with these words" in page.inner_text("#tc-lines"); page.fill("#tc-q", ""); page.wait_for_timeout(200)
    page.click("#tc-times"); expect("transcript.times {on: false}", "without times"); tc("{ times: false }", "{ key: 2 }"); assert page.locator(".tc-line time").count() == 0 and page.locator(".tc-line").count() == 8
    page.select_option("#tc-track", "en.auto"); expect("transcript.track {id: en.auto}", "another language"); page.select_option("#tc-as", "txt"); expect("transcript.saveAs {type: txt}", "save as text")
    page.click("#tc-copy"); expect("transcript.copy", "copy"); page.click("#tc-save"); expect("transcript.save", "save"); page.evaluate("() => tcTell({ type: 'done', text: 'Copied' })"); page.click("#tc-close"); expect("transcript.close", "another one")
    tc(doc="{ key: 3, kind: 'file', timed: false, tracks: [], track: null }"); page.evaluate("() => tcTell({ ...tcWas[1], key: 3 })"); assert page.is_hidden("#tc-track-box") and page.is_hidden("#tc-times-box") and page.is_hidden("#tc-as-box") and page.locator("button.tc-line").count() == 0 and page.locator(".tc-line time").count() == 0
    page.evaluate("() => { onMessage(adWas); adIs({ added: true, on: true, runs: true, page: 'https://addons.grim.invalid/ask-grim-12345678' }); }"); page.wait_for_selector('[data-page="addon-ask-grim"]')

    # turned off: its page is gone, its place in the sidebar is kept
    page.evaluate("() => { navLayout = navLayout.filter((x) => x !== 'addon-ask-grim'); navLayout.unshift('addon-ask-grim'); saveLayout(); goTo('addon-ask-grim'); adIs({ added: true }); }"); page.wait_for_timeout(50)
    assert page.locator("#page-addon-ask-grim").count() == 0 and page.is_visible("#page-addons") and page.evaluate("() => navOrder()[0]") == "home" and page.locator(".nav > .nav-item").count() == 20, order()
    page.evaluate("() => adIs({ added: true, on: true, runs: true, page: 'https://addons.grim.invalid/ask-grim-87654321' })"); page.wait_for_selector('[data-page="addon-ask-grim"]'); assert order()[0] == "addon-ask-grim", order()
    page.evaluate("() => { onMessage(adWas); navLayout = navPages(); saveLayout(); }"); assert page.evaluate("layoutText()") == ""

    # the same talk in Spotlight's window
    spot = page.context.browser.new_context().new_page(); told = []
    spot.on("pageerror", lambda e: errors.append(str(e))); spot.add_init_script("window.chrome = { webview: { addEventListener() {}, postMessage: (m) => window.told(JSON.stringify(m)) } }"); spot.expose_function("told", lambda t: told.append(t))
    spot.route("https://addons.grim.invalid/**", add_on_files)
    spot.set_viewport_size({"width": 720, "height": 640}); spot.goto(URL.replace("index.html", "spotlight.html"))
    spot.evaluate("() => { window.PANEL = { id: 'ask-grim', icon: '', page: 'https://addons.grim.invalid/ask-grim-12345678', placeholder: 'Ask' }; window.says = (m) => onMessage({ type: 'panelSays', message: { type: 'talk', busy: false, ready: true, model: 'Qwen', turns: [], ...m } }); onMessage({ type: 'show', accent: 'violet', panel: PANEL }); }"); spot.wait_for_selector("#panel .none"); spot.evaluate("() => says({ ready: false })")
    spot.click("#panel [data-choose]"); spot.wait_for_timeout(60); assert '"panelPage"' in told[-1]
    spot.evaluate("() => says({})"); spot.fill("#q", "Lock my PC"); spot.press("#q", "Enter"); spot.wait_for_timeout(60); assert any('"ask","data":{"text":"Lock my PC"}' in t for t in told) and spot.input_value("#q") == ""
    spot.evaluate("() => says({ commands: [{ name: 'shows', about: 'What is new' }, { name: 'add', about: 'Add a website', more: 'Write its address' }] })"); spot.fill("#q", "/"); assert spot.locator("#panel .av-cmd").count() == 2
    spot.press("#q", "ArrowDown"); spot.press("#q", "ArrowUp"); spot.press("#q", "Enter"); spot.wait_for_timeout(60); assert any('"ask","data":{"text":"/shows"}' in t for t in told) and spot.is_hidden("#panel .av-slash"), told[-3:]
    spot.evaluate("() => says({ busy: true, turns: [{ id: 't', question: 'x', text: '', state: 'working', steps: [{ id: 'k', says: 'Restart the PC now', state: 'asks', links: [] }] }] })")
    spot.press("#q", "Enter"); spot.wait_for_timeout(60); assert not any('"answer"' in t for t in told), "Enter never allows"
    if shots:
        spot.screenshot(path=os.path.join(shots, "ask-spotlight.png"))
    spot.click("[data-av-yes]"); spot.wait_for_timeout(60); assert any('"answer","data":{"id":"k","on":true}' in t for t in told)
    spot.press("#q", "Backspace"); spot.wait_for_timeout(60); assert spot.is_hidden("#panel") and any('"panel","id":""' in t for t in told), "back to searching"
    spot.evaluate("() => onMessage({ type: 'results', seq, items: [{ id: 'panel:ask-grim', kind: 'panel', title: 'Ask Grim', svg: PANEL.icon }] })"); spot.fill("#q", "why so slow"); spot.evaluate("() => onMessage({ type: 'results', seq, items: [{ id: 'panel:ask-grim', kind: 'panel', title: 'Ask Grim', svg: '' }] })"); spot.press("#q", "Enter"); spot.wait_for_timeout(60)
    assert any('"panel","id":"ask-grim","text":"why so slow"' in t for t in told); spot.evaluate("() => { says({}); onMessage({ type: 'panel', panel: PANEL, text: 'why so slow' }); says({}); }"); spot.wait_for_timeout(60)
    assert spot.is_visible("#panel") and any('"ask","data":{"text":"why so slow"}' in t for t in told), told[-4:]
    # transcript in the same window: what was read before, an address, and something that isn't one
    spot.evaluate("() => { window.TC = { id: 'transcript', icon: '', page: 'https://addons.grim.invalid/transcript-12345678', placeholder: 'Paste' }; onMessage({ type: 'show', accent: 'violet', panel: TC }); }"); spot.wait_for_selector("#panel .none"); told.clear()
    spot.fill("#q", "hello"); spot.press("#q", "Enter"); spot.wait_for_timeout(60); assert "isn't the address" in spot.inner_text("#panel") and not any('"read"' in t for t in told), told
    spot.fill("#q", "https://youtu.be/aaaaaaaaaaa"); assert "isn't the address" not in spot.inner_text("#panel"); spot.press("#q", "Enter"); spot.wait_for_timeout(60); did = [t for t in told if '"size"' not in t]; assert '"read","data":{"url":"https://youtu.be/aaaaaaaaaaa"}' in did[-2] and '"panelPage"' in did[-1], did
    spot.evaluate("() => onMessage({ type: 'panelSays', message: { type: 'all', recent: [{ kind: 'video', id: 'aaaaaaaaaaa', title: 'One <i>x</i>', about: 'Me' }] } })"); assert spot.locator("#panel i").count() == 0
    if shots:
        spot.screenshot(path=os.path.join(shots, "transcript-spotlight.png"))
    spot.click("#panel .tc-again"); spot.wait_for_timeout(60); did = [t for t in told if '"size"' not in t]; assert '"again","data":{"kind":"video","id":"aaaaaaaaaaa"}' in did[-2] and '"panelPage"' in did[-1], did
    spot.close()

    # remote: installing, on and off, the ways in, who is connected, the options
    page.click('[data-page="home"]'); page.click('[data-page="remote"]'); expect("rcShow {on: true}", "look at how it is")
    page.evaluate("() => { window.rcWas = rc; onMessage({ ...rc, version: null, on: false, links: [], guests: [], trusted: [], service: null, code: null }); }")
    assert page.is_visible("#rc-get") and page.is_hidden("#rc-main") and page.is_hidden("#rc-options") and page.is_hidden("#nav-remote")
    if shots:
        page.screenshot(path=os.path.join(shots, "remote-install.png"))
    page.click("#rc-install"); expect("rcInstall", "install")
    page.evaluate("() => onMessage({ ...rc, busy: 'fetching', progress: .4 })"); assert page.is_visible("#rc-bar") and page.is_hidden("#rc-get") and "Fetching" in page.inner_text("#rc-work")
    page.evaluate("() => onMessage({ ...rcWas, on: false, links: [], guests: [], trusted: [], service: null, code: null })")
    assert "is off" in page.inner_text("#rc-state") and page.is_visible("#rc-none") and page.is_hidden("#rc-open") and page.is_hidden("#rc-code-row")
    page.click("#rc-on"); expect("rcTurn {on: true}", "turn on")
    page.evaluate("() => onMessage({ ...rc, busy: 'on' })"); assert page.is_disabled("#rc-on") and page.is_disabled("#rc-wifi") and page.is_hidden("#rc-work")
    page.evaluate("() => onMessage({ ...rcWas, links: rcWas.links.slice(1), guests: [], tailscale: { text: 'One step is left', help: 'dns' } })")
    assert page.is_visible("#rc-tail") and "192.168" in page.inner_text("#rc-address") and page.is_hidden("#rc-ways"), "only the way that works"
    page.click("#rc-tail-help"); expect("rcHelp {what: dns}", "Tailscale's settings")
    page.evaluate("() => { rcWay = 'tailscale'; onMessage(rcWas); }")
    assert page.is_visible("#nav-remote") and "rs-iphone" in page.inner_text("#rc-guests") and "ts.net" in page.inner_text("#rc-address") and page.is_hidden("#rc-code-line")
    assert page.locator("#rc-trusted b").count() == 0 and "<b>" in page.inner_text("#rc-trusted")
    page.click('#rc-ways [data-way="wifi"]'); assert page.inner_text("#rc-code") == "7KQ2MX" and "192.168" in page.inner_text("#rc-address")
    page.click("#rc-copy"); expect("rcCopy {way: wifi}", "copy the address")
    page.click('#rc-ways [data-way="tailscale"]')
    page.click('label:has([data-rc="lockAfter"])'); expect("rcSet {key: lockAfter, on: true}", "lock afterwards")
    page.select_option("#rc-off-after", "60"); expect("rcSet {key: offAfter, number: 60}", "off by itself")
    page.fill("#rc-port", "7500"); page.press("#rc-port", "Tab"); expect("rcWifi {on: true, port: 7500}", "the port")
    page.click("#rc-new-code"); expect("rcNewCode", "a new code")
    page.click("#rc-trusted .btn"); expect("rcForget {id: aaaa", "forget a device")
    page.click("label:has(#rc-service)"); page.click("#ask-no"); assert not page.is_checked("#rc-service") and "rcService" not in sent[-1]
    page.click("label:has(#rc-service)"); page.click("#ask-yes"); expect("rcService {on: true}", "reach the locked PC")
    page.evaluate("() => onMessage({ ...rcWas, service: true })"); assert page.is_disabled("#rc-off-after") and page.is_disabled('[data-rc="pauseInGames"]') and page.is_enabled('[data-rc="lockAfter"]')
    page.evaluate("() => onMessage({ ...rcWas, update: '2.7.0' })"); page.click("#rc-update-now"); page.click("#ask-yes"); expect("rcInstall", "update")
    page.evaluate("() => onMessage(rcWas)"); page.click('[data-page="home"]'); assert any("rcShow {on: false}" in s for s in sent[-4:]), sent[-4:]

    # vault: making one, the recovery code, locked, open; nothing private stays in the page once it's locked
    page.click('[data-page="vault"]'); expect("vtShow {on: true}", "look at how it is")
    V = lambda more: page.evaluate("(m) => sampleVault(m)", more)
    V({"phase": "none", "pin": False, "folder": None}); assert page.is_visible("#vt-setup") and page.is_hidden("#vt-main") and page.is_hidden("#nav-vault") and "forget the PIN" in page.inner_text("#vt-setup")
    page.fill("#vt-pin1", "123456"); page.fill("#vt-pin2", "123457"); page.click("#vt-make-yes"); assert "aren't the same" in page.inner_text("#vt-make-problem") and "vtMake" not in sent[-1]
    page.click("#vt-place-change"); expect("vtPlace", "another folder"); page.evaluate("() => onMessage({ type: 'vaultPlace', path: 'D:\\\\Safe' })"); assert page.inner_text("#vt-place") == "D:\\Safe"
    page.fill("#vt-pin2", "123456"); page.click("#vt-make-yes"); expect("vtMake {folder: D:", "make it")
    page.evaluate("() => onMessage({ type: 'vaultSaid', about: 'make', problem: null })")
    V({"code": "ABCDE-FGHJK-MNPQR-STVWX-YZ234", "codeSaved": False}); assert "YZ234" in page.inner_text("#vt-newcode") and page.input_value("#vt-pin1") == ""
    page.click("#vt-code-copy"); expect("vtCodeCopy", "copy the code"); page.fill("#vt-last", "yz234"); page.click("#vt-seen-form .btn"); expect("vtCodeSeen {last: yz234}", "the code is saved")
    V({"codeSaved": False}); assert page.is_visible("#vt-nocode") and page.is_hidden("#vt-newcode") and page.inner_text("#vt-newcode-text") == ""
    V({}); names = lambda: page.locator("#vt-list .cp-name").all_inner_texts()
    assert names() == ["Family", "Papers", "Passport scan.jpg", "Rental contract 2026.pdf", "ملاحظات خاصة.txt", "Backup codes <b>.txt", "Birthday video.mp4"], names()
    page.click('[data-key="/Papers"] .vt-open'); assert names() == ["2026", "Insurance.pdf"], names()
    page.click('[data-key="/Papers/2026"] .vt-tick', force=True); assert page.inner_text("#vt-count") == "2 selected"
    page.click("#vt-do-back"); page.wait_for_timeout(80); assert "vtOut" in sent[-1] and "back: true" in sent[-1] and "from: Papers" in sent[-1], sent[-1]
    page.click('[data-key="v8"] .vt-open', button="right"); page.click('#fl-menu >> text="Move to…"'); page.fill("#fln-input", "Papers/Home"); page.click("#fln-yes"); expect("to: Papers/Home", "move it")
    page.click("#vt-crumbs >> text=Vault"); page.fill("#vt-search", "salary"); assert len(names()) == 2; page.fill("#vt-search", "")
    page.click("#vt-crumbs [data-bin]"); assert names() == ["Old budget.xlsx", "Notes.docx"] and "27 days left" in page.inner_text("#vt-list") and "Older version" in page.inner_text("#vt-list")
    page.click("#vt-do-erase"); page.click("#ask-no"); assert "vtErase" not in sent[-1]; page.click('[data-key="v10"] .vt-tick', force=True); page.click("#vt-do-restore"); expect("vtRestore", "restore")
    page.click("#vt-crumbs >> text=Vault"); page.click('[data-key="v4"] .vt-open'); expect("vtLook {id: v4}", "look at it")
    page.evaluate("() => onMessage({ type: 'vaultFile', id: 'v4', how: 'text', text: '<b>secret</b> 1', more: false, pages: 0 })"); assert "<b>secret</b> 1" in page.inner_text("#vv-stage")
    page.keyboard.press("ArrowRight"); expect("vtLook {id: v5}", "the next one"); page.keyboard.press("Escape"); assert page.is_hidden("#vt-view")
    page.click('[data-key="v3"] .vt-open'); page.evaluate("() => onMessage({ type: 'vaultFile', id: 'v3', how: 'text', text: 'my secret', more: false, pages: 0 })"); page.evaluate("() => { $('vt-pin').value = 'typed'; }")
    V({"phase": "locked"}); assert page.is_visible("#vt-locked") and page.is_hidden("#vt-main") and page.is_hidden("#vt-view")
    left = page.evaluate("() => { const all = document.documentElement.outerHTML + [...document.querySelectorAll('input')].map((i) => i.value).join(); return ['Passport', 'my secret', 'Papers', 'YZ234', 'typed'].filter((w) => all.includes(w)); }"); assert not left, f"still in the page: {left}"
    page.fill("#vt-pin", "000000"); page.keyboard.press("Enter"); expect("vtOpen {pin: 000000}", "open it")
    page.evaluate("() => onMessage({ type: 'vaultSaid', about: 'open', problem: \"That isn't your PIN.\" })"); assert "isn't your PIN" in page.inner_text("#vt-open-problem") and page.input_value("#vt-pin") == ""
    page.evaluate("() => sampleVault({ phase: 'locked', wait: Date.now() + 90e3 })"); assert page.is_disabled("#vt-pin") and "Try again in 1:" in page.inner_text("#vt-open-problem")
    page.click("#vt-forgot"); page.fill("#vt-code", "ABCDE"); page.click("#vt-code-yes"); expect("vtCode {code: ABCDE}", "the recovery code")
    V({"wantsPin": True, "codeSaved": True}); page.click("#vt-wants-pin"); page.fill("#vta-new", "654321"); page.fill("#vta-again", "654321"); page.keyboard.press("Enter"); page.wait_for_timeout(80); assert "vtPin" in sent[-1] and "654321" in sent[-1]
    page.evaluate("() => onMessage({ type: 'vaultSaid', about: 'pin', problem: null })"); assert page.is_hidden("#vt-ask")
    V({"phase": "away", "pin": False}); page.click("#vt-away-find"); expect("vtExisting", "find its folder")
    V({"phase": "locked", "waiting": 2}); assert "2 files will go in" in page.inner_text("#vt-waiting"); page.click("#vt-not-now"); expect("vtNotNow", "not now")
    V({"work": {"what": "add", "name": "<b>.mp4", "done": 5, "total": 10}}); assert "<b>.mp4" in page.inner_text("#vt-work"); page.click("#vt-stop"); expect("vtStop", "stop")
    V({}); page.evaluate("() => onMessage({ type: 'vaultDone', what: 'add', done: 2, stopped: false, binned: 2, kept: 0, problems: ['a <b> is open in another program.'], more: 0 })")
    assert "2 files are in the vault" in page.inner_text("#vt-done") and "Recycle Bin" in page.inner_text("#vt-done") and "a <b> is" in page.inner_text("#vt-problems"); page.click("#vt-done-close")
    page.select_option("#vt-autolock", "15"); expect("vtSet {key: autoLock, number: 15}", "lock later"); page.select_option("#vt-originals", "keep"); expect("vtSet {key: originals, value: keep}", "originals")
    page.click('label:has([data-vt="onLeave"])'); expect("vtSet {key: onLeave, on: true}", "lock on leaving")
    page.click("#vt-check"); expect("vtCheck", "check it"); page.click("#vt-forget"); page.fill("#vta-now", "123456"); page.click("#vta-yes"); expect("vtDetach {pin: 123456}", "forget it")
    page.evaluate("() => onMessage({ type: 'vaultSaid', about: 'forget', problem: \"That isn't your PIN.\" })"); assert page.is_visible("#vta-problem"); page.click("#vta-no")
    V({"settings": {"helloFirst": True}}); page.click('[data-page="home"]'); expect("vtShow {on: false}", "left"); V({"phase": "locked", "settings": {"helloFirst": True}})
    page.click('[data-page="vault"]'); V({"phase": "locked", "settings": {"helloFirst": True}}); expect("vtHello", "Windows Hello asks by itself"); n = len(sent)
    V({"phase": "locked", "settings": {"helloFirst": True}}); assert len(sent) == n, "only once"
    V({}); page.click('[data-page="home"]')

    # search, menus, pairing
    page.keyboard.press("Control+k"); page.keyboard.type("maint"); page.keyboard.press("Enter")
    assert page.is_visible("#page-maint")
    page.click("#nb-program"); expect("nbProgram", "block a program")
    page.click("#nb-folder"); expect("nbFolder", "block a folder")
    page.click("#nb-list [data-allow] >> nth=0"); expect("nbAllow", "allow a program")
    assert page.locator("#nb-list .app-tag").count() == 1, "a block that isn't Grim's says so"
    page.evaluate("() => onMessage({ ...nb, items: [], busy: 'Blocking…', firewallOff: true })")
    assert page.is_disabled("#nb-program") and page.is_visible("#nb-off") and "Nothing" in page.inner_text("#nb-list")
    page.set_viewport_size({"width": 600, "height": 500}); page.click("#account")
    box = page.locator("#acc .acc-view").bounding_box()
    assert box["y"] >= 0 and box["y"] + box["height"] <= 500 and box["x"] >= 0 and box["x"] + box["width"] <= 600, "the account view is off the window"
    page.keyboard.press("Escape"); assert not page.is_visible("#acc"); page.set_viewport_size({"width": 1240, "height": 800})
    page.goto(URL + "#pair"); page.reload(); page.wait_for_timeout(200)
    page.click('[data-answer="always"]'); expect("answer: always", "pairing")
    assert not errors, errors
print(f"Page OK: {len(sent)} messages checked, no errors")
