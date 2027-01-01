"""The PC side of the music bot, with fake emulator tools and a fake player.   python -m unittest discover tests"""
import json
import os
import socket
import stat
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "MusicBot")
sys.path.insert(0, ROOT)
os.environ.pop("LOCALAPPDATA", None)
import agent as agent_mod  # noqa: E402
import bot  # noqa: E402
import launcher  # noqa: E402
import player  # noqa: E402
import ytdlp_update  # noqa: E402


def config(**changes):
    c = json.loads(json.dumps(bot.DEFAULTS))
    c["audio_output"] = "CABLE Input"
    c.update(changes)
    return c


class ConfigTests(unittest.TestCase):
    def setUp(self):
        self.path = os.path.join(tempfile.mkdtemp(), "config.json")
        p = mock.patch.object(bot, "CONFIG", self.path)
        p.start()
        self.addCleanup(p.stop)

    def test_changes_for_one_run_are_never_saved(self):
        c = config()
        c["iphone"]["audio_output"] = "Speakers"
        launcher.use_iphone(c)
        self.assertEqual((c["audio_output"], c["chat"]["enabled"]), ("Speakers", False))
        bot.save_config(c)
        with open(self.path, encoding="utf-8") as f:
            saved = json.load(f)
        self.assertEqual((saved["audio_output"], saved["chat"]["enabled"]), ("CABLE Input", True))
        self.assertNotIn("_runtime_overrides", saved)

    def test_example_config_has_every_section(self):
        with open(os.path.join(ROOT, "config.example.json"), encoding="utf-8") as f:
            example = json.load(f)
        for key in ("audio_output", "chat", "emulator", "mumu", "device", "iphone"):
            self.assertIn(key, example)


class DeviceTests(unittest.TestCase):
    def test_iphone_first_then_emulator(self):
        srv = socket.socket()
        self.addCleanup(srv.close)
        srv.bind(("127.0.0.1", 0))
        srv.listen()
        port = srv.getsockname()[1]
        self.assertEqual(launcher.pick_device(config()), "bluestacks")
        here = config()
        here["iphone"].update(host="127.0.0.1", port=port)
        self.assertEqual(launcher.pick_device(here), "iphone")
        here["device"] = "bluestacks"
        self.assertEqual(launcher.pick_device(here), "bluestacks")
        away = config()
        away["iphone"].update(host="x", tries=1)
        with mock.patch.object(launcher, "reachable", return_value=False):
            self.assertEqual(launcher.pick_device(away), "bluestacks")

    def test_no_emulator_hands_the_party_to_grim(self):
        c = config(emulator="none")
        with mock.patch.object(launcher, "FROM_GRIM", True), mock.patch("builtins.print") as said:
            launcher.no_emulator(c)
        self.assertIn(mock.call("@party CABLE Input", flush=True), said.mock_calls)
        self.assertFalse(c["chat"]["enabled"])
        self.assertTrue(c["_runtime_overrides"]["chat.enabled"])

    def test_no_emulator_starts_none(self):
        c = config(emulator="none")
        c["cloud"]["url"] = ""
        with mock.patch.object(launcher.bot, "load_config", return_value=c), mock.patch.object(launcher.bot, "write_grim_link"), \
                mock.patch.object(launcher.bot, "main") as ran, mock.patch.object(launcher, "start_emulator") as emulator, mock.patch.object(launcher, "check_mic") as mic:
            self.assertEqual(launcher.main(), 0)
        ran.assert_called_once()
        emulator.assert_not_called()
        mic.assert_not_called()

    def test_mic_check(self):
        verdict = lambda t: launcher.mic_verdict(launcher.mic_names(t))[0]  # noqa: E731
        self.assertEqual(verdict('{"mic":"Line (3- Astro A50 Game)"}'), "bad")
        self.assertEqual(verdict('{"mic":"CABLE Output (VB-Audio Virtual Cable)"}'), "ok")
        self.assertEqual(verdict("{}"), "unknown")

    @unittest.skipIf(os.name == "nt", "uses shell scripts as the fake tools")
    def test_mumu_start_reads_the_port_and_shuts_down(self):
        d = tempfile.mkdtemp()

        def tool(name, body):
            path = os.path.join(d, name)
            with open(path, "w") as f:
                f.write("#!/bin/sh\n" + body)
            os.chmod(path, os.stat(path).st_mode | stat.S_IEXEC)
            return path
        manager = tool("MuMuManager.exe", f'''echo "$@" >> {d}/calls
if [ "$1" = info ]; then
  if [ -f {d}/on ]; then echo 'log
{{"adb_host_ip":"127.0.0.1","adb_port":16416,"is_process_started":true,"is_android_started":true}}'; else echo '{{"is_process_started":false}}'; fi
elif [ "$4" = launch ]; then touch {d}/on; fi
''')
        tool("adb.exe", 'case "$*" in *connect*) echo "connected to $2";; *boot_completed*) echo 1;; *pidof*) echo 77; echo =ok;; esac\n')
        c = config(emulator="mumu")
        c["mumu"]["path"] = manager
        with mock.patch.object(launcher.time, "sleep"):
            cleanup = launcher.start_emulator(c)
        self.assertEqual(c["chat"]["serial"], "127.0.0.1:16416")
        self.assertTrue(cleanup.watch.alive())
        cleanup()
        with open(f"{d}/calls") as f:
            self.assertIn("control -v 0 shutdown", f.read())


class AppWatchdogTests(unittest.TestCase):
    def watchdog(self, answers):
        adb = mock.Mock()
        adb.shell.side_effect = lambda *a, **k: answers.pop(0) if answers else "\n=ok"
        w = launcher.AppWatchdog(adb, {}, lambda: None, "mumu")
        p = mock.patch.object(launcher, "open_ps_app")
        self.opened = p.start()
        self.addCleanup(p.stop)
        return w

    def test_reopens_after_two_misses_then_gives_up(self):
        w = self.watchdog(["1234\n=ok", "\n=ok"])
        self.assertEqual([w.check(0), w.check(30)], ["", ""])
        self.assertIn("opened it again", w.check(60))
        said = [w.check(90 + 30 * i) for i in range(12)]
        self.assertEqual(self.opened.call_count, 3)
        self.assertEqual(sum("keeps closing" in s for s in said), 1)

    def test_a_silent_emulator_is_not_a_closed_app(self):
        w = self.watchdog(["error: device offline"] * 8)
        said = [w.check(30 * i) for i in range(8)]
        self.opened.assert_not_called()
        self.assertEqual(sum("isn't answering" in s for s in said), 1)


class FakePlayer:
    def __init__(self, *a, **k):
        self.current, self.paused, self.volume, self.last_code, self.device = None, False, 70, 0, "x"
        self.played, self.skipped, self.ready = [], 0, []
        self.loading = self.local = False

    def prepare(self, url):
        self.ready.append(url)

    def add(self, t):
        self.current = t
        self.played.append(t.title)

    def stop(self):
        self.current = None

    def skip(self):
        self.skipped += 1


class AgentTests(unittest.TestCase):
    def setUp(self):
        p = mock.patch.object(agent_mod, "Player", FakePlayer)
        p.start()
        self.addCleanup(p.stop)
        c = config(cloud={"url": "https://x", "agent_key": "k"})
        c["chat"]["enabled"] = False
        self.a = agent_mod.CloudAgent(c, lambda m: None)
        self.sent = []
        self.a.send = self.sent.append
        self.a._play_message({"type": "play", "track": {"id": "t1", "title": "Song", "url": "u"}})

    def test_the_stutter_check_tells_internet_from_a_busy_pc(self):
        a, said = self.a, {}
        a.health = lambda name, state, text: said.__setitem__(name, (state, text))
        a.player.local = True
        for t in range(0, 10, 2):
            a.watch_sound(1000 + t, 5 + t, False)
        self.assertEqual((said["song"][0], said["pace"][0]), ("ok", "ok"))
        a.watch_sound(1010, 13.5, False)                                     # 2 s later, half a second of music
        self.assertEqual(said["pace"], ("warn", "Fell behind once in 10 minutes"))
        a.watch_sound(1012, 60, False)                                       # someone moved it
        a.player.local = False
        a.watch_sound(1014, 61, True); a.watch_sound(1016, 61, True)
        a.watch_sound(1018, 62, False)
        self.assertEqual(said["song"], ("bad", "Stopped once in 10 minutes to wait for the internet"))
        self.assertIn("once", said["pace"][1])
        a.watch_sound(1700, 70, False)
        self.assertEqual((said["song"][0], said["pace"][0]), ("warn", "ok"))

    def test_songs_on_this_pc(self):
        a = self.a
        with tempfile.TemporaryDirectory() as d:
            song, known = os.path.join(d, "a.mp3"), os.path.join(d, "songs.json")
            open(song, "w").close()
            with open(known, "w") as f:
                json.dump({"00aa": song, "00bb": os.path.join(d, "gone.mp3")}, f)
            with mock.patch.dict(os.environ, {"GRIM_SONGS": known}):
                a._play_message({"track": {"id": "t2", "title": "Mine", "url": "local:00aa"}})
                self.assertEqual(a.player.current.url, song)
                for url in ("local:00bb", "local:zz"):
                    a._play_message({"track": {"id": "t3", "title": "Gone", "url": url}})
                    self.assertEqual(self.sent[-1], {"type": "ended", "id": "t3", "skipped": False, "failed": True})
        a.on_message(None, '{"type": "next", "url": "https://x/y"}')
        a.on_message(None, '{"type": "next", "url": "local:00aa"}')
        self.assertEqual(a.player.ready, ["https://x/y"])

    def test_a_broken_line_loses_no_end_and_restarts_no_song(self):
        a = self.a
        a.send = lambda m: False
        a._finished(a.player.current, False)
        a.send = lambda m: self.sent.append(m) or True
        a.on_open(None)
        self.assertIn({"type": "ended", "id": "t1", "skipped": False, "failed": False}, self.sent)
        song = {"type": "play", "resume": True, "track": {"id": "t1", "title": "Song", "url": "u"}}
        a.on_message(None, json.dumps(song))
        self.assertEqual(a.player.played, ["Song"])
        a.player.current = None
        a.on_message(None, json.dumps(song))
        self.assertEqual(a.player.played, ["Song", "Song"])

    def test_says_it_was_turned_on_once(self):
        self.a.cfg["emulator"] = "none"
        self.a.on_open(None); self.a.on_open(None)
        self.assertEqual([m for m in self.sent if m["type"] == "ready"], [{"type": "ready", "wait": True}])

    def test_a_stuck_song_is_restarted_once_then_skipped(self):
        a = self.a
        self.assertEqual(a.check_stuck(0, 5), "")
        self.assertEqual(a.check_stuck(40, 5), "")
        self.assertEqual(a.check_stuck(46, 5), "retry")
        a._unstick("retry")
        self.assertEqual(a.player.played, ["Song", "Song"])
        a._replaced = False
        self.assertEqual(a.check_stuck(92, 5), "skip")
        a._unstick("skip")
        self.assertEqual(a.player.skipped, 1)
        self.assertEqual(self.sent[-1]["type"], "alert")

    def test_moving_or_paused_songs_are_left_alone(self):
        a = self.a
        for t in range(0, 300, 2):
            self.assertEqual(a.check_stuck(t, t), "")
        a.player.paused = True
        self.assertEqual(a.check_stuck(1000, 298), "")
        a.player.paused = False
        self.assertEqual(a.check_stuck(1001, 298), "")

    def test_failing_songs_update_ytdlp_once(self):
        a, t = self.a, self.a.player.current
        a.player.last_code = 2
        result = {"version": "2", "before": "1", "checked": True, "error": ""}
        with mock.patch.object(agent_mod.ytdlp_update, "refresh", return_value=result) as refresh, mock.patch.object(agent_mod, "reload_ytdlp"):
            for _ in range(4):
                a._finished(t, False)
                time.sleep(0.05)
        refresh.assert_called_once_with(force=True)
        self.assertTrue(all(m["failed"] for m in self.sent if m["type"] == "ended"))
        self.assertTrue(any("updated yt-dlp to 2" in m.get("text", "") for m in self.sent))

    def test_a_skipped_song_is_not_a_failure(self):
        self.a.player.last_code = 4
        self.a._finished(self.a.player.current, True)
        self.assertFalse(self.sent[-1]["failed"])

    def test_the_owner_link_never_reaches_the_log(self):
        lines = []
        self.a.log = lines.append
        self.a.cfg["panel"]["token"] = "secret-token"
        self.a.stopping = True
        self.a.player.shutdown = lambda: None
        self.a.run()
        self.assertNotIn("secret-token", "\n".join(lines))


class YtdlpTests(unittest.TestCase):
    def setUp(self):
        p = mock.patch.object(ytdlp_update, "STAMP", os.path.join(tempfile.mkdtemp(), "stamp"))
        p.start()
        self.addCleanup(p.stop)

    def test_once_a_day_and_never_raises(self):
        ok = subprocess.CompletedProcess([], 0, b"", b"")
        with mock.patch.object(ytdlp_update.subprocess, "run", return_value=ok) as run:
            self.assertTrue(ytdlp_update.refresh()["checked"])
            self.assertFalse(ytdlp_update.refresh()["checked"])
            self.assertTrue(ytdlp_update.refresh(force=True)["checked"])
            self.assertEqual(run.call_count, 2)
        with mock.patch.object(ytdlp_update.subprocess, "run", side_effect=subprocess.TimeoutExpired("pip", 1)):
            self.assertTrue(ytdlp_update.refresh(force=True)["error"])
        failed = subprocess.CompletedProcess([], 1, b"", b"no internet")
        os.remove(ytdlp_update.STAMP)
        with mock.patch.object(ytdlp_update.subprocess, "run", return_value=failed):
            self.assertEqual(ytdlp_update.refresh()["error"], "no internet")
            self.assertTrue(ytdlp_update.due(), "a failed check is tried again next time")

    @unittest.skipIf(player.yt_dlp is None, "yt-dlp isn't installed")
    def test_reload(self):
        player.reload_ytdlp()
        self.assertTrue(hasattr(player.yt_dlp, "YoutubeDL"))


if __name__ == "__main__":
    unittest.main()
