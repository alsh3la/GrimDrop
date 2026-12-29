"""Clicks through Grim's page (Web/) in a browser with the sample data.   python tests/test_ui.py [folder for screenshots]

Needs: pip install playwright && playwright install chromium
"""
import functools
import http.server
import os
import re
import sys
import threading

from playwright.sync_api import sync_playwright

WEB = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Web")
PAGES = ["home", "send", "clipboard", "games", "boost", "maint", "git", "music", "discord", "countdowns", "settings"]
shots = sys.argv[1] if len(sys.argv) > 1 else None


class Quiet(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(Quiet, directory=WEB))
threading.Thread(target=server.serve_forever, daemon=True).start()
URL = f"http://127.0.0.1:{server.server_port}/index.html"

with sync_playwright() as p:
    page = p.chromium.launch(args=["--no-sandbox"]).new_page(viewport={"width": 1240, "height": 800})
    sent, errors = [], []
    page.on("console", lambda m: (errors if m.type == "error" else sent).append(m.text))
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.on("dialog", lambda d: (errors.append("browser dialog: " + d.message), d.dismiss()))
    page.goto(URL)
    page.wait_for_timeout(300)

    def expect(text, what):
        page.wait_for_timeout(80)
        assert sent and text in sent[-1], f"{what}: expected {text!r}, got {sent[-1] if sent else None!r}"

    # every page and tab, at three sizes: nothing may stick out sideways
    for width in (1600, 980, 600):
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
                if shots:
                    page.screenshot(path=os.path.join(shots, f"{width}-{name}-{i}.png"))
    page.set_viewport_size({"width": 1240, "height": 800})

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
    assert order() == ["send", "clipboard", "games", "boost", "maint", "music", "discord", "countdowns", "settings", "home", ["Group", "git"]], order()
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

    # music bot: player
    page.keyboard.press("Control+8")
    page.click('#mb-tabs [data-tab="player"]')
    page.click("#mb-pp"); expect("text: pause", "pause")
    page.click('[data-mb="stop"]')
    before = len(sent)
    page.keyboard.press("Escape")
    assert len(sent) == before and not page.is_visible("#ask"), "Esc must cancel"
    page.click('[data-mb="stop"]'); page.click("#ask-yes"); expect("text: stop", "stop")
    page.click('[data-mb="jump 2"]'); expect("jump 2", "play now")
    page.fill("#mb-q", "fairuz"); page.keyboard.press("Enter"); expect("play fairuz", "add")
    page.evaluate("() => { const r = document.getElementById('mb-volr'); r.value = 40; r.dispatchEvent(new Event('input', { bubbles: true })); }")
    page.wait_for_timeout(350); expect("vol 40", "volume")
    # playlists
    page.fill("#mb-lname", "road trip"); page.click("#mb-lsave"); expect("save road trip", "save playlist")
    page.click('[data-mblist="load"] >> nth=0'); expect("load gaming", "load playlist")
    page.click('[data-mblist="dellist"] >> nth=0'); page.click("#ask-yes"); expect("dellist gaming", "delete playlist")
    page.click('label:has([data-rule="radio"])'); expect("mbRules", "radio")
    assert page.locator("#mb-checks .check").count() == 6
    # friends and setup
    page.click('#mb-tabs [data-tab="friends"]')
    page.select_option('[data-rule="perUser"]', "5"); expect("mbRules", "limit")
    page.click('[data-mbprof="delete"] >> nth=0'); page.click("#ask-yes"); expect("mbProfiles", "remove friend")
    page.click('#mb-tabs [data-tab="setup"]')
    page.click("label:has(#mb-awake)"); expect("mbAwake {on: false}", "keep awake")
    page.click("#mb-new-link"); page.click("#ask-no")
    assert "mbNewLink" not in sent[-1], "Cancel must not make a new link"
    page.click("#mb-new-link"); page.click("#ask-yes"); expect("mbNewLink", "new owner link")

    page.click("#mb-fetch"); expect("mbFetch", "fetch the files")
    page.evaluate("() => onMessage({ ...mb, fetching: true })")
    assert page.is_disabled("#mb-fetch") and page.inner_text("#mb-fetch") == "Fetching…"
    # a PC without the bot: fetch first, then the folder to set up in
    page.evaluate("() => { window.full = { ...mb, fetching: false }; onMessage({ ...full, configured: false, cloud: false, folder: null }); }")
    assert page.is_hidden("#mb-main") and page.is_hidden("#mb-setup-folder")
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
    page.click('#mb-tabs [data-tab="player"]')
    assert page.is_visible("#mb-start") and not page.is_visible("#mb-stop")

    # status bar: the bot's own keep-awake leads to its switch, the user's is turned off there
    page.click("#sb-awake"); expect("awake {mode: off}", "awake off")
    page.evaluate("() => onMessage({ type: 'awake', on: false, hold: true, mode: 'off', text: 'Awake while the music bot is on', screen: false })")
    page.keyboard.press("Control+1"); page.click("#sb-awake")
    assert page.is_visible("#mb-awake")
    page.click("#sb-mic"); expect("micToggle", "mic")

    # Discord bot
    page.keyboard.press("Control+9")
    assert page.inner_text("#dm-title") == "Desert Lights" and not page.is_visible("#dm-setup")
    assert "Connected" in page.inner_text("#dm-helper-sub")
    page.click("#dm-helper-off"); page.click("#ask-yes"); expect('dmHelper {link: }', "unlink")
    page.fill("#dm-helper", "https://x/grim/1?k=secret"); page.click("#dm-helper-save"); expect("dmHelper", "link")
    assert "secret" not in "".join(sent) and page.input_value("#dm-helper") == ""
    page.click("#dm-on"); expect("dmOn {on: false}", "turn off")
    page.click("label:has(#dm-awake)"); expect("dmAwake {on: true}", "keep awake")
    page.evaluate("() => onMessage({ ...dm, on: true, phase: 'setup', state: null, detail: 'Getting ready' })")
    assert page.inner_text("#dm-status") == "Setting up…" and page.is_hidden("#nav-discord")
    page.evaluate("() => onMessage({ ...dm, on: false, phase: 'off', failed: true, detail: 'Discord refused the token.' })")
    assert "refused" in page.inner_text("#dm-sub")
    page.click("#dm-on"); expect("dmOn {on: true}", "turn on")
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
    assert page.locator('#game-page [data-act="boost"], #game-page [data-act="remove"]').count() == 0
    page.wait_for_timeout(200); shots and page.screenshot(path=os.path.join(shots, "game-page.png"))
    page.focus('#game-page [data-act="folder"]'); page.keyboard.press("Enter"); expect("gamesOpen {key: steam:620}", "open the folder from the keyboard")

    # artwork: search, choose, back to automatic
    page.click('#game-page [data-act="art"]'); expect("artFind {key: steam:620, kind: cover, text: Portal 2}", "search on opening")
    assert page.inner_text("#art-note") == "Searching…" and page.is_disabled("#art-auto") and "automatic" in page.inner_text("#art-list .now")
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
    page.keyboard.press("Escape"); assert page.is_hidden("#game-page") and page.is_visible("#games-library")
    page.select_option("#games-look", "banner"); assert page.locator("#games-grid.banners .game-art").count() == 3
    page.select_option("#games-look", "cover")
    page.click("#games-top"); assert page.inner_text("#game-page h1") == "Hollow Knight"
    page.click("#game-back")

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

    # search, menus, pairing
    page.keyboard.press("Control+k"); page.keyboard.type("maint"); page.keyboard.press("Enter")
    assert page.is_visible("#page-maint")
    page.click("#nb-program"); expect("nbProgram", "block a program")
    page.click("#nb-folder"); expect("nbFolder", "block a folder")
    page.click("#nb-list [data-allow] >> nth=0"); expect("nbAllow", "allow a program")
    assert page.locator("#nb-list .app-tag").count() == 1, "a block that isn't Grim's says so"
    page.evaluate("() => onMessage({ ...nb, items: [], busy: 'Blocking…', firewallOff: true })")
    assert page.is_disabled("#nb-program") and page.is_visible("#nb-off") and "Nothing" in page.inner_text("#nb-list")
    page.click("#account")
    box = page.locator("#device-menu").bounding_box()
    assert box["y"] >= 0 and box["y"] + box["height"] <= 800, "account menu is off the window"
    page.keyboard.press("Escape")
    page.goto(URL + "#pair"); page.reload(); page.wait_for_timeout(200)
    page.click('[data-answer="always"]'); expect("answer: always", "pairing")
    assert not errors, errors
print(f"Page OK: {len(sent)} messages checked, no errors")
