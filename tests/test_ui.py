"""Clicks through Grim's page (Web/) in a browser with the sample data.   python tests/test_ui.py [folder for screenshots]

Needs: pip install playwright && playwright install chromium
"""
import functools
import http.server
import os
import sys
import threading

from playwright.sync_api import sync_playwright

WEB = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Web")
PAGES = ["home", "send", "clipboard", "boost", "maint", "git", "music", "discord", "settings"]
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

    # music bot: player
    page.keyboard.press("Control+7")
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
    page.keyboard.press("Control+8")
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
