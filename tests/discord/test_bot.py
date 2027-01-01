"""python tests/discord/test_bot.py      (no Discord account or internet needed)"""
import asyncio
import glob
import http.server
import json
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import types
import unittest
from unittest import mock

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "DiscordBot"))

import bot as app  # noqa: E402
import music  # noqa: E402
from music import GuildPlayer, Track  # noqa: E402
from store import MAX_TRACKS, Store, UserError  # noqa: E402

G, ALI, SARA = 1, 10, 20


class Playlists(unittest.TestCase):
    def setUp(self):
        self.s = Store(":memory:")
        self.private = self.s.create(G, ALI, "سواقة", False)
        self.public = self.s.create(G, ALI, "Party Mix", True)

    def test_private_is_hidden_from_others(self):
        self.assertEqual([p.name for p in self.s.visible(G, SARA)], ["Party Mix"])
        for ref in ("سواقة", f"#{self.private.id}"):
            with self.assertRaises(UserError):
                self.s.find(G, SARA, ref)
        with self.assertRaises(UserError):
            self.s.add(self.private, SARA, [("a", "u", 1)])

    def test_other_servers_see_nothing(self):
        self.assertEqual(self.s.visible(2, ALI), [])
        with self.assertRaises(UserError):
            self.s.find(2, ALI, f"#{self.public.id}")

    def test_same_name(self):
        with self.assertRaises(UserError):
            self.s.create(G, ALI, "party  mix", False)
        self.s.create(G, SARA, "party mix", False)                      # someone else may use it
        self.assertEqual(self.s.find(G, SARA, "PARTY MIX").owner_id, SARA)   # own playlists come first

    def test_public_songs(self):
        self.assertEqual(self.s.add(self.public, SARA, [("a", "u1", 5), ("a", "u1", 5), ("b", "u2", 0)]), 2)
        self.assertEqual(self.s.add(self.public, ALI, [("a", "u1", 5), ("c", "u3", 0)]), 1)
        with self.assertRaises(UserError):
            self.s.remove(self.public, SARA, False, 3)                  # Ali's song
        self.assertEqual(self.s.remove(self.public, SARA, False, 1).title, "a")
        self.assertEqual(self.s.remove(self.public, SARA, True, 2).title, "c")

    def test_only_owner_or_moderator_changes_it(self):
        for change in (lambda m: self.s.rename(self.public, SARA, m, "x"),
                       lambda m: self.s.set_public(self.public, SARA, m, True),
                       lambda m: self.s.delete(self.public, SARA, m)):
            with self.assertRaises(UserError):
                change(False)
            change(True)
        self.assertEqual(self.s.public(G), [])

    def test_limit(self):
        n = self.s.add(self.public, ALI, [("t", f"u{i}", 1) for i in range(MAX_TRACKS + 50)])
        self.assertEqual(n, MAX_TRACKS)
        with self.assertRaises(UserError):
            self.s.add(self.public, ALI, [("t", "new", 1)])

    def test_kept_after_restart(self):
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, "p.db")
            s = Store(path)
            s.add(s.create(G, ALI, "x", False), ALI, [("a", "u", 1)])
            s.close()
            s = Store(path)
            self.assertEqual(s.find(G, ALI, "x").count, 1)
            s.close()


class Links(unittest.TestCase):
    def test_only_known_sites(self):
        for ok in ("https://www.youtube.com/watch?v=x", "https://youtu.be/x", "https://soundcloud.com/a/b"):
            music.check_link(ok)
        for bad in ("http://192.168.1.1/", "file:///etc/passwd", "https://youtube.com.evil.com/x", "https://evilyoutube.com/x",
                    "http://localhost:8787", "https://youtube.com@10.0.0.1/", "http://[bad"):
            with self.assertRaises(UserError, msg=bad):
                music.find_songs(bad)

    def test_playlist_links(self):
        self.assertTrue(music.is_list_link("https://www.youtube.com/playlist?list=PL1"))
        self.assertTrue(music.is_list_link("https://soundcloud.com/a/sets/b"))
        self.assertFalse(music.is_list_link("https://www.youtube.com/watch?v=x&list=PL1"))
        self.assertFalse(music.is_list_link("https://youtu.be/x?list=PL1"))


class FakeVoice:
    def __init__(self):
        self.source, self.after, self.played, self._paused, self.connected = None, None, [], False, True

    def play(self, source, after):
        self.source, self.after = source, after
        self.played.append(source.name)

    def finish(self, error=None):
        after, self.after, self.source = self.after, None, None
        if after:
            after(error)

    stop = finish
    def is_connected(self): return self.connected
    def is_paused(self): return self._paused
    def is_playing(self): return self.source is not None and not self._paused
    def pause(self): self._paused = True
    def resume(self): self._paused = False
    async def disconnect(self, force=False): self.connected = False


class Playing(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.voice, self.problems, self.closed = FakeVoice(), [], []

        async def problem(text):
            self.problems.append(text)

        def source(track, volume):
            if track.title.startswith("bad"):
                raise UserError("nope")
            return types.SimpleNamespace(name=track.title, cleanup=lambda: None)

        self.p = GuildPlayer(lambda: None, lambda: self.closed.append(1), problem, source, idle=0.2)

        async def connect(self_deaf):
            return self.voice
        await self.p.connect(types.SimpleNamespace(connect=connect))

    async def asyncTearDown(self):
        await self.p.close()

    async def settle(self):
        await asyncio.sleep(0.05)

    async def test_order_skip_and_loop(self):
        self.p.add([Track("a", "u"), Track("b", "u"), Track("c", "u")])
        await self.settle()
        self.voice.finish(); await self.settle()
        self.p.skip(); await self.settle()
        self.p.toggle_loop()
        self.voice.finish(); await self.settle()
        self.assertEqual(self.voice.played, ["a", "b", "c", "c"])
        self.p.skip(); await self.settle()                              # skipping leaves the loop
        self.assertIsNone(self.p.current)

    async def test_jump_to_a_song_far_down(self):
        songs = [Track(str(n), "u") for n in range(40)]
        self.p.add(songs)
        await self.settle()
        self.p.jump(songs[30]); await self.settle()
        self.assertEqual(self.voice.played, ["0", "30"])
        self.assertEqual([t.title for t in self.p.queue[:2]], ["1", "2"])        # the others keep their places
        self.voice.finish(); await self.settle()
        self.assertEqual(self.voice.played[-1], "1")
        with self.assertRaises(UserError):
            self.p.jump(songs[30])                                         # already played

    async def test_the_room_panel_jumps_too(self):
        bot = app.MusicBot(Store(":memory:"))
        bot.players[G] = self.p
        self.assertFalse(any(getattr(c, "custom_id", "") == "panel:jump" for c in app.PanelView(bot, G).children))
        songs = [Track(str(n), "u") for n in range(30)]
        self.p.add(songs); await self.settle()
        menu = next(c for c in app.PanelView(bot, G).children if getattr(c, "custom_id", "") == "panel:jump")
        self.assertEqual(len(menu.options), 25)
        self.assertTrue(any(getattr(c, "custom_id", "") == "panel:jump" for c in app.PanelView(bot, None).children))

    async def test_a_playlist_comes_with_its_queue(self):
        bot = app.MusicBot(Store(":memory:"))
        self.p.add([Track(str(n), "u") for n in range(5)]); await self.settle()
        bot.players[G] = self.p
        i = types.SimpleNamespace(client=bot, guild_id=G, response=types.SimpleNamespace(is_done=lambda: False, send_message=mock.AsyncMock()))
        await app.answer(i, app.Said.of("➕ أضفت 5 أغنية", True))
        self.assertIsInstance(i.response.send_message.call_args.kwargs["view"], app.QueueView)
        await app.answer(i, "▶️ وحدة")
        self.assertNotIn("view", i.response.send_message.call_args.kwargs)

    async def test_queue_pages_and_search(self):
        bot = app.MusicBot(Store(":memory:"))
        self.p.add([Track(f"song {n}" + (" remix" if n == 33 else ""), "u") for n in range(60)])
        await self.settle()
        bot.players[G] = self.p
        view = app.QueueView(bot, G)
        self.assertEqual((view.count, view.pages, view.shown[0][0]), (59, 3, 1))
        last = app.QueueView(bot, G, page=9)
        self.assertEqual((last.page, last.shown[-1][0]), (2, 59))
        found = app.QueueView(bot, G, find="REMIX")
        self.assertEqual([(n, t.title) for n, t in found.shown], [(33, "song 33 remix")])
        self.assertIn("song 33 remix", found.embed().description)
        self.assertIn("ما لقيت", app.QueueView(bot, G, find="zzz").embed().description)

    async def test_next_song_is_ready_before_this_one_ends(self):
        made, cleaned = [], []
        self.p._make_source = lambda t, v: made.append(t.title) or types.SimpleNamespace(name=t.title, cleanup=lambda: cleaned.append(t.title))
        a, b, c = Track("a", "u"), Track("b", "u"), Track("c", "u")
        self.p.add([a, b, c])
        await self.settle()
        self.assertEqual((made, self.voice.played), (["a", "b"], ["a"]))
        self.p.remove(1); await self.settle()                           # b isn't next any more
        self.assertEqual((made, cleaned), (["a", "b", "c"], ["b"]))
        self.voice.finish(); await self.settle()
        self.assertEqual((made, self.voice.played), (["a", "b", "c"], ["a", "c"]))
        self.p.add([Track("d", "u")]); await self.settle()
        await self.p.close(); await self.settle()
        self.assertEqual(cleaned, ["b", "d"])

    async def test_bad_song_is_skipped_even_on_loop(self):
        self.p.loop = True
        self.p.add([Track("bad", "u"), Track("a", "u")])
        await self.settle()
        self.assertEqual(self.voice.played, ["a"])
        self.assertEqual(len(self.problems), 1)

    async def test_gives_up_after_five(self):
        self.p.add([Track(f"bad{i}", "u") for i in range(9)])
        for _ in range(100):                                            # each song fails on another thread: slow on a busy machine
            await self.settle()
            if not self.voice.connected:
                break
        self.assertEqual(len(self.problems), 6)
        self.assertFalse(self.voice.connected)
        self.assertEqual(self.p.queue, [])

    async def test_refused_link_is_reported(self):
        self.p.add([Track("a", "u", duration=200)])
        await self.settle()
        self.voice.finish(); await self.settle()
        self.assertEqual(len(self.problems), 1)

    async def test_leaves_when_idle(self):
        await asyncio.sleep(0.4)
        self.assertFalse(self.voice.connected)
        self.assertTrue(self.closed)

    async def test_pause(self):
        with self.assertRaises(UserError):
            self.p.toggle_pause()
        self.p.add([Track("a", "u")]); await self.settle()
        self.assertTrue(self.p.toggle_pause())
        self.assertFalse(self.p.toggle_pause())


class Interface(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.store = Store(":memory:")
        self.bot = app.MusicBot(self.store)

    def interaction(self, user=ALI, moderator=False, in_voice=None):
        i = mock.MagicMock()
        i.guild_id, i.user.id = G, user
        i.permissions.manage_guild = moderator
        i.user.voice = in_voice and types.SimpleNamespace(channel=in_voice)
        i.response.is_done.return_value = False
        for name in ("send_message", "defer", "edit_message", "send_modal"):
            setattr(i.response, name, mock.AsyncMock())
        i.followup.send = mock.AsyncMock()
        return i

    async def test_discord_limits(self):
        """What Discord checks when the commands are registered."""
        commands = [c.to_dict(self.bot.tree) for c in self.bot.tree.get_commands()]
        self.assertEqual(len(commands), 11)

        def check(c):
            self.assertRegex(c["name"], r"^[a-z_]{1,32}$")
            self.assertTrue(1 <= len(c["description"]) <= 100, c["name"])
            required = [o.get("required", False) for o in c.get("options", []) if o["type"] > 2]
            self.assertEqual(required, sorted(required, reverse=True))
            for o in c.get("options", []):
                check(o)
        for c in commands:
            check(c)

    async def test_panel(self):
        self.assertEqual(len(app.PanelView(self.bot, G).children), 9)   # no public playlists: no menu
        for n in range(30):
            self.store.create(G, 100 + n, f"قائمة {n}", True)
        view = app.PanelView(self.bot, G)
        self.assertEqual(len(view.to_components()), 3)
        self.assertEqual(len(view.children[-1].options), 25)
        self.assertTrue(app.PanelView(self.bot, None).is_persistent())
        self.bot.players[G] = types.SimpleNamespace(
            current=Track("*x*" * 90, "https://youtu.be/x", 65, ALI), paused=False, volume=0.5, loop=True,
            queue=[Track("طويل " * 60, "u", 5000)] * 300)
        embed = self.bot.panel_embed(G)
        self.assertLessEqual(len(embed.fields[0].value), 1024)
        self.assertLessEqual(len(embed.description), 4096)

    async def test_all_playlist_commands(self):
        group = {c.name: c for c in self.bot.tree.get_command("playlist").commands}
        run = lambda name, i, *a, **k: group[name].callback(i, *a, **k)
        i = self.interaction()
        await run("create", i, "سواقة", False)
        with mock.patch.object(app, "find_songs", return_value=[Track("أغنية", "https://youtu.be/1", 60)]):
            await run("add", i, "سواقة", "أغنية")
        await run("rename", i, "سواقة", "طريق")
        await run("share", i, "طريق", True)
        for name in ("list",):
            await run(name, i)
        await run("show", i, "طريق", 9)
        self.assertIn("أغنية", i.response.send_message.call_args.kwargs["embed"].description)
        other = self.interaction(SARA)
        with self.assertRaises(UserError):
            await run("delete", other, "طريق")
        await run("delete", i, "طريق")
        button = i.response.send_message.call_args.kwargs["view"].children[0]
        await button.callback(i)
        self.assertEqual(self.store.visible(G, ALI), [])

    async def test_someone_elses_menu_choice_is_checked_again(self):
        p = self.store.create(G, ALI, "x", True)
        action = mock.AsyncMock()
        select = app.PlaylistSelect(self.bot, [p], "x", action)
        self.store.set_public(p, ALI, False, False)
        with mock.patch.object(app.PlaylistSelect, "values", [str(p.id)]), self.assertRaises(UserError):
            await select.callback(self.interaction(SARA))
        action.assert_not_called()

    async def test_control_needs_same_channel(self):
        here, there = object(), object()
        self.bot.players[G] = types.SimpleNamespace(voice=types.SimpleNamespace(channel=here))
        for i in (self.interaction(), self.interaction(in_voice=there)):
            with self.assertRaises(UserError):
                self.bot.player(i)
        self.bot.player(self.interaction(in_voice=here))
        self.bot.player(self.interaction(moderator=True))

    async def test_play_needs_voice(self):
        with self.assertRaises(UserError):
            await self.bot.play_query(self.interaction(), "x")

    async def test_errors_are_private(self):
        i = self.interaction()
        await app.report(i, UserError("رسالة"))
        self.assertTrue(i.response.send_message.call_args.kwargs["ephemeral"])


class Grim(unittest.IsolatedAsyncioTestCase):
    """Running inside Grim."""

    def test_waiting_bot_stays_small(self):
        code = "import sys; sys.path.insert(0, sys.argv[1]); import bot; print('yt_dlp' in sys.modules)"
        out = subprocess.run([sys.executable, "-c", code, os.path.dirname(app.__file__)], capture_output=True, text=True, check=True).stdout
        self.assertEqual(out.strip(), "False")

    async def test_tells_grim_only_what_changed(self):
        bot = app.MusicBot(Store(":memory:"))
        said = []
        with mock.patch("builtins.print", lambda text, **_: said.append(text)):
            bot.tell_grim()
            self.assertEqual(said, [])                       # not inside Grim
            with mock.patch.dict(os.environ, GRIM_STOP="x"):
                bot.players[G] = types.SimpleNamespace(current=Track("أغنية", "u"), paused=False, queue=[Track("b", "u2", 9), Track("c", "u3")], voice=None, sounding=True, loop=False, volume=0.5, position=12.34)
                bot.tell_grim(); bot.tell_grim()
                bot.players.clear()
                bot.tell_grim()
        self.assertEqual(len(said), 2)
        first, last = (json.loads(line.removeprefix("@grim ")) for line in said)
        self.assertEqual((first["playing"][0]["title"], first["playing"][0]["queue"], last["playing"]), ("أغنية", 2, []))
        self.assertEqual((first["playing"][0]["position"], [t["title"] for t in first["playing"][0]["next"]]), (12.3, ["b", "c"]))

    async def test_does_what_grims_page_asks(self):
        store = Store(":memory:")
        mine, hidden = store.create(G, ALI, "Mine", False), store.create(G, SARA, "Hers", False)
        store.add(mine, ALI, [("one", "https://youtu.be/1", 60), ("two", "https://youtu.be/2", 60), ("three", "https://youtu.be/3", 60)])
        bot, voice, said = app.MusicBot(store), FakeVoice(), []

        async def connect(self_deaf):
            return voice
        room = types.SimpleNamespace(id=7, name="Lounge", members=[types.SimpleNamespace(bot=False), types.SimpleNamespace(bot=True)], connect=connect)
        voice.channel = room
        guild = types.SimpleNamespace(id=G, name="Friends", voice_channels=[room], get_channel=lambda c: room if c == 7 else None,
                                      get_member=lambda u: types.SimpleNamespace(display_name="Ali") if u == ALI else None)

        def source(track, volume):
            return types.SimpleNamespace(name=track.title, cleanup=lambda: None, frames=100)
        ask = lambda do, **more: bot._do_for_page({"do": do, "guild": str(G), **more})
        state = lambda: json.loads([line for line in said if line.startswith("@grim ")][-1][6:])
        replies = lambda: [json.loads(line[11:])["text"] for line in said if line.startswith("@grim-said ")]
        play = app.GuildPlayer
        with mock.patch("builtins.print", lambda text, **_: said.append(text)), mock.patch.dict(os.environ, GRIM_STOP="x"), \
                mock.patch.object(app, "GuildPlayer", lambda **k: play(make_source=source, **k)), mock.patch.object(bot, "get_guild", lambda g: guild if g == G else None), \
                mock.patch.object(app.MusicBot, "guilds", [guild]), mock.patch.object(app.MusicBot, "application", types.SimpleNamespace(owner=types.SimpleNamespace(id=ALI))):
            await ask("look")
            self.assertEqual(state()["rooms"], [{"guild": "1", "server": "Friends", "channels": [{"id": "7", "name": "Lounge", "people": 1}], "lists": [{"id": mine.id, "name": "Mine", "count": 3}]}])
            await ask("list", id=mine.id, channel="9")
            await ask("list", id=hidden.id, channel="7")             # someone else's private playlist
            self.assertEqual((len(replies()), [r[0] for r in replies()], bot.players), (2, ["⚠", "⚠"], {}))
            await ask("list", id=mine.id, channel="7")
            await asyncio.sleep(0.05)
            now = state()["playing"][0]
            self.assertEqual((now["title"], now["by"], now["channel"], now["loading"], now["position"], len(now["next"])), ("one", "Ali", "7", False, 2.0, 2))
            await ask("pause", on=True); await ask("pause", on=True)  # pressed twice before the page heard back
            self.assertTrue(state()["playing"][0]["paused"])
            await ask("volume", to=300); await ask("loop", on=True); await ask("loop", on=False)
            self.assertEqual((state()["playing"][0]["volume"], state()["playing"][0]["loop"]), (100, False))
            await ask("remove", n=1, title="three")                  # that song moved meanwhile
            self.assertIn("changed", replies()[-1])
            await ask("jump", n=2, title="three")
            await asyncio.sleep(0.05)
            self.assertEqual((state()["playing"][0]["title"], [t["title"] for t in state()["playing"][0]["next"]]), ("three", ["two"]))
            await ask("clear")
            self.assertEqual((state()["playing"][0]["title"], state()["playing"][0]["next"]), ("three", []))
            await ask("stop")
            self.assertEqual((state()["playing"], bot.players, voice.connected), ([], {}, False))
            await ask("skip")
            self.assertEqual(replies()[-1], "⚠ Nothing is playing.")

    def test_reads_what_grim_writes(self):
        # What it starts meanwhile must not wait for the same input (on Windows it would hang).
        code = """import subprocess, sys, threading
sys.path.insert(0, sys.argv[1])
import bot
got, two = [], threading.Event()
bot.when_asked(lambda ask: (got.append(ask["do"]), len(got) == 2 and two.set()))
subprocess.run([sys.executable, "-c", "import sys; assert sys.stdin.read() == ''"], check=True, timeout=20)
print("ready", flush=True)
two.wait(20)
print(*got)"""
        with subprocess.Popen([sys.executable, "-X", "utf8", "-c", code, os.path.dirname(app.__file__)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8") as p:
            self.assertEqual(p.stdout.readline().strip(), "ready")
            p.stdin.write('{"do": "أول"}\nnot json\n[1]\n{"do": "b"}\n')
            p.stdin.flush()
            self.assertEqual(p.stdout.readline().strip(), "أول b")

    async def test_plays_what_the_helper_sends(self):
        from aiohttp import web
        answers, keys = [], []

        async def helper(request):
            keys.append(request.query.get("k"))
            ws = web.WebSocketResponse()
            await ws.prepare(request)
            await ws.send_json({"type": "play", "id": "a", "user": "10", "guild": "1", "channel": "5", "url": "https://youtu.be/x"})
            await ws.send_json({"type": "play", "id": "b", "user": "20", "guild": "1", "channel": "5", "url": "https://youtu.be/y"})
            async for m in ws:
                answers.append(json.loads(m.data))
                if len(answers) == 2:
                    await ws.close(code=4001)                    # a new link was made
            return ws
        site = web.Application()
        site.router.add_get("/grim/1", helper)
        runner = web.AppRunner(site)
        await runner.setup()
        await web.TCPSite(runner, "127.0.0.1", 0).start()
        port = runner.addresses[0][1]

        bot = app.MusicBot(Store(":memory:"))
        listener = types.SimpleNamespace(voice=types.SimpleNamespace(channel="room"))
        guild = types.SimpleNamespace(id=1, get_member=lambda uid: listener if uid == 10 else None, get_channel=lambda _: None)
        played = []

        async def play(who, url):
            played.append((who.user, who.guild_id, url))
            return "▶️ x"
        with mock.patch.object(bot, "wait_until_ready", mock.AsyncMock()), mock.patch.object(bot, "get_guild", lambda _: guild), \
                mock.patch.object(bot, "play_query", play):
            await asyncio.wait_for(bot._stay_linked(f"http://127.0.0.1:{port}/grim/1?k=key"), 10)
        await runner.cleanup()
        self.assertEqual(keys, ["key"])
        self.assertEqual(played, [(listener, 1, "https://youtu.be/x")])
        self.assertEqual({a["id"]: a["text"] for a in answers}, {"a": "▶️ x", "b": "⚠️ ادخل روم صوتي أول، وبعدها اضغط ▶️ مرة ثانية."})
        self.assertFalse(bot.helper)                             # stopped, and says so in Grim

    @unittest.skipUnless(os.name == "nt", "Windows")
    def test_stops_when_told(self):
        import ctypes
        kernel = ctypes.WinDLL("kernel32")
        kernel.CreateEventW.restype = ctypes.c_void_p
        name, told = f"Grim-test-{os.getpid()}", threading.Event()
        event = ctypes.c_void_p(kernel.CreateEventW(None, True, False, name))
        app.when_told(name, told.set)
        self.assertFalse(told.wait(0.5))
        kernel.SetEvent(event)
        self.assertTrue(told.wait(5))


class Slow(unittest.TestCase):
    """A real download from a slow site on this computer."""

    @classmethod
    def setUpClass(cls):
        if not music.ffmpeg():
            raise unittest.SkipTest("no FFmpeg")
        cls.dir = tempfile.TemporaryDirectory()
        path = os.path.join(cls.dir.name, "a.webm")
        subprocess.run([music.ffmpeg(), "-v", "error", "-f", "lavfi", "-i", "anoisesrc=d=20:a=0.3", "-c:a", "libopus", "-b:a", "128k", path], check=True)
        cls.data = open(path, "rb").read()
        cls.asked = []

        class Site(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                cls.asked.append(self.path)
                self.send_response(200 if "gone" not in self.path else 403)
                self.send_header("Content-Type", "audio/webm")
                self.send_header("Content-Length", str(len(cls.data)))
                self.end_headers()
                try:
                    for n in range(0, len(cls.data), 20_000):
                        self.wfile.write(cls.data[n:n + 20_000])
                        time.sleep(0.2)
                except OSError:
                    pass

            def log_message(self, *a):
                pass
        cls.site = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Site)
        threading.Thread(target=cls.site.serve_forever, daemon=True).start()
        cls.url = f"http://127.0.0.1:{cls.site.server_port}/a.webm"
        cls.allow = mock.patch.object(music, "check_link", lambda u: u)
        cls.allow.start()

    @classmethod
    def tearDownClass(cls):
        cls.allow.stop()
        cls.site.shutdown()
        cls.site.server_close()
        cls.dir.cleanup()

    def folders(self):
        """Left behind after a while: Windows lets go of a file only when FFmpeg has closed it."""
        for _ in range(50):
            time.sleep(0.2)
            left = glob.glob(os.path.join(tempfile.gettempdir(), "grim-music-*"))
            if not left:
                break
        return left

    def test_plays_while_it_comes(self):
        whole = len(self.data) / 20_000 * 0.2
        began = time.monotonic()
        source = music.song_source(Track("a", self.url), 1.0)
        self.assertTrue(source.read())
        if os.name == "nt":
            self.assertLess(time.monotonic() - began, whole * 0.75)
        else:                                                           # a host plays only a whole file, so it can't stall
            self.assertGreaterEqual(time.monotonic() - began, whole * 0.9)
        frames = 1
        while source.read():
            frames += 1
        self.assertAlmostEqual(frames / 50, 20, delta=0.3)              # to the last second
        self.assertGreater(source.loudest, 0)
        source.cleanup()
        self.assertEqual(self.folders(), [])

    def test_skipped_half_way(self):
        source = music.song_source(Track("a", self.url), 1.0)
        source.read()
        source.cleanup()
        self.assertEqual(self.folders(), [])

    def test_refused(self):
        with self.assertRaises(UserError):
            music.song_source(Track("a", self.url.replace("a.webm", "gone.webm")), 1.0)
        self.assertEqual(self.folders(), [])

    def test_a_link_is_asked_about_once(self):
        song = music.find_songs(self.url)[0]
        self.asked.clear()
        source = music.song_source(song, 1.0)
        source.cleanup()
        self.assertEqual(len(self.asked), 1)


if __name__ == "__main__":
    unittest.main()
