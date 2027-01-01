"""Clicks through the music page in Telegram (MusicBot/app.html) as a friend, the owner and a stranger.   python tests/test_app.py [folder for screenshots]"""
import os
import subprocess
import sys
import time
import urllib.parse
import urllib.request

from playwright.sync_api import sync_playwright

shots = sys.argv[1] if len(sys.argv) > 1 else None
HOME = "http://localhost:8791"
server = subprocess.Popen(["node", os.path.join(os.path.dirname(os.path.abspath(__file__)), "app_server.mjs"), "8791"])
try:
    for _ in range(50):
        try:
            urllib.request.urlopen(f"{HOME}/app").close()
            break
        except OSError:
            time.sleep(0.1)
    with sync_playwright() as p:
        b = p.chromium.launch(executable_path=os.environ.get("CHROMIUM"))
        errors = []

        def visit(uid, name):
            who = urllib.request.urlopen(f"{HOME}/who?id={uid}&name={urllib.parse.quote(name)}").read().decode() if uid else ""
            g = b.new_page(viewport={"width": 390, "height": 844})
            g.on("pageerror", lambda e: errors.append(str(e)))
            g.on("console", lambda m: errors.append(m.text) if "Content Security Policy" in m.text else None)
            g.route("**/*", lambda r: r.continue_() if r.request.url.startswith(HOME) else r.abort())
            g.add_init_script(f"window.Telegram = {{ WebApp: {{ initData: {who!r}, showConfirm: (t, f) => f(true) }} }}")
            g.goto(f"{HOME}/app")
            g.wait_for_selector("h1")
            return g

        def see(g, text, where="#view"):
            g.wait_for_function("([w, t]) => document.querySelector(w).innerText.includes(t)", arg=[where, text], timeout=5000)

        ali = visit(2, "Ali")
        see(ali, "Midnight Drive"); see(ali, "Added by Omar")
        assert ali.locator("nav button").count() == 3
        ali.click('[data-do="skip"]'); see(ali, "You voted, 1 of 2")
        ali.click('[data-do="fav"]'); see(ali, "Kept", "#toast")
        if shots: ali.screenshot(path=f"{shots}/app-now.png")
        ali.click('[data-tab="add"]'); ali.fill("#q", "open"); see(ali, "<b>Open</b> Windows")
        assert "Mine" not in ali.inner_text("#view"), "the PC's songs are only the owner's"
        for n in range(3):
            ali.click('[data-do="add"] >> nth=0'); ali.wait_for_function("n => document.querySelectorAll('.done').length === n", arg=n + 1)
        see(ali, "spots are full")
        assert ali.input_value("#q") == "open"
        if shots: ali.screenshot(path=f"{shots}/app-add.png")
        ali.set_input_files("#file", {"name": "x.mp3", "mimeType": "audio/mpeg", "buffer": b"ID3" + b"1" * 2000}); see(ali, "already have 3", "#toast")
        ali.click('[data-tab="fav"]'); see(ali, "Midnight Drive")
        ali.click('[data-tab="now"]'); ali.click('[data-do="drop"] >> nth=0'); see(ali, "2 songs")
        ali.click('[data-tab="add"]'); ali.set_input_files("#file", {"name": "From_me.mp3", "mimeType": "audio/mpeg", "buffer": b"ID3" + b"1" * 2000}); see(ali, "Added From me", "#toast")

        rs = visit(1, "RS")
        see(rs, "From me")
        rs.click('[data-do="first"] >> nth=2'); rs.wait_for_function("() => document.querySelector('.list .row b').innerText === 'From me'")
        rs.click('[data-do="pause"]'); rs.wait_for_selector('[aria-label="Play"]')
        rs.click('[data-do="skip"]'); rs.wait_for_function("() => document.querySelector('h1').innerText === 'From me'")
        rs.click('[data-tab="add"]'); rs.fill("#q", "mine"); see(rs, "Nora Vale - Mine"); see(rs, "Your PC")
        rs.click('[data-tab="ctl"]'); see(rs, "Road trip"); see(rs, "gaming")
        if shots: rs.screenshot(path=f"{shots}/app-controls.png")
        rs.select_option("#set-own", "all"); see(rs, "Saved", "#toast")
        rs.evaluate("() => { const v = document.getElementById('vol'); v.value = 40; v.dispatchEvent(new Event('input', { bubbles: true })); v.dispatchEvent(new Event('change', { bubbles: true })); }"); see(rs, "40")
        rs.click('[data-do="list"] >> nth=1'); see(rs, "Added 1 song", "#toast")
        rs.select_option("#set-voteNeed", "0"); ali.click('[data-tab="now"]'); ali.evaluate("document.dispatchEvent(new Event('visibilitychange'))")
        ali.wait_for_function("() => document.querySelector('[data-do=\"skip\"]')?.innerText.trim().startsWith('Skip')")
        rs.click("#set-on"); see(rs, "Off")
        ali.click('[data-tab="now"]'); ali.evaluate("document.dispatchEvent(new Event('visibilitychange'))"); see(ali, "The bot is off"); ali.click('[data-do="ask"]'); see(ali, "has been asked")
        for g in (ali, rs):
            g.set_viewport_size({"width": 340, "height": 700})
            for i in range(g.locator("nav button").count()):
                g.click(f"nav button >> nth={i}")
                assert g.evaluate("document.documentElement.scrollWidth") <= 340, i

        see(visit(0, ""), "Open it again")
        assert not errors, errors
        b.close()
    print("Music page OK")
finally:
    server.terminate()
