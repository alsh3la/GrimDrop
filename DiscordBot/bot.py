"""Discord music bot for a private server: a music room with a control panel, and saved playlists (private or public).

Grim runs it hidden (DiscordMusic.cs). It also runs alone: DISCORD_TOKEN in the environment or in .env, then python bot.py
"""
from __future__ import annotations

import asyncio
import ctypes
import json
import logging
import os
import random
import sys
import threading
import time
import types

import aiohttp

import discord
from discord import app_commands

from music import GuildPlayer, Track, clock, ffmpeg, find_songs, youtube
from store import MAX_NAME, Playlist, Store, UserError

HERE = os.path.dirname(os.path.abspath(__file__))
COLOR = 0x5277E0
log = logging.getLogger("bot")
esc = discord.utils.escape_markdown
SHOWN = 100                 # songs of the queue that Grim shows
REFUSED = 3                 # exit code: Discord doesn't accept the token, so starting again won't help
PlaylistName = app_commands.Range[str, 1, MAX_NAME]


def load_env(path: str) -> None:
    if os.path.isfile(path):
        with open(path, encoding="utf-8-sig") as f:
            for line in f:
                key, eq, value = line.strip().partition("=")
                if eq and not key.startswith("#"):
                    os.environ.setdefault(key.strip(), value.strip().strip('"'))


def data_dir() -> str:
    """Hosting sites replace the code's folder on every deploy, and keep /data (or the folder they name in DATA_DIR)."""
    for path in (os.environ.get("DATA_DIR"), "/data" if os.name != "nt" else None):
        if path and os.path.isdir(path) and os.access(path, os.W_OK):
            return path
    return HERE


def when_told(name: str, stop) -> None:
    """Calls stop() once Grim sets the Windows event with this name, so the bot leaves the voice channel properly."""
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenEventW.restype = ctypes.c_void_p
    event = kernel.OpenEventW(0x00100000, False, name)                   # SYNCHRONIZE
    if not event:
        log.warning("no stop event (%s)", ctypes.get_last_error())
        return

    def wait() -> None:
        if kernel.WaitForSingleObject(ctypes.c_void_p(event), 0xFFFFFFFF) == 0:
            stop()
    threading.Thread(target=wait, daemon=True, name="stop").start()


def when_asked(ask) -> None:
    """Calls ask() with every line Grim writes: what someone pressed on its page (DiscordMusic.Tell)."""
    # A program started while this waits would get stuck on the same input, so what the bot starts gets an empty one.
    lines = os.fdopen(os.dup(0), encoding="utf-8", errors="replace")
    empty = os.open(os.devnull, os.O_RDONLY)
    os.dup2(empty, 0)
    os.close(empty)

    def read() -> None:
        for text in lines:
            try:
                asked = json.loads(text)
            except ValueError:
                continue
            if isinstance(asked, dict):
                ask(asked)
    threading.Thread(target=read, daemon=True, name="grim").start()


def is_moderator(i: discord.Interaction) -> bool:
    return i.permissions.manage_guild


def label(p: Playlist) -> str:
    return f"{'🌍' if p.public else '🔒'} {p.name} ({p.count})"


def line(t, limit: int = 60) -> str:
    title = t.title if len(t.title) <= limit else t.title[:limit - 1] + "…"
    return esc(title) + (f" `{clock(t.duration)}`" if t.duration else "")


class Said(str):
    """A reply; `many`: a whole playlist went into the queue, so the queue comes with it."""
    many = False

    @classmethod
    def of(cls, text: str, many: bool) -> "Said":
        said = cls(text)
        said.many = many
        return said


async def answer(i: discord.Interaction, said: str, private: bool = False) -> None:
    """The reply, with the queue under it after a playlist: pick any song without skipping to it."""
    more = show_queue(i.client, i.guild_id) if getattr(said, "many", False) and i.guild_id in getattr(i.client, "players", {}) else {}
    await say(i, said, private, **more)


async def say(i: discord.Interaction, text: str, private: bool = False, **more) -> None:
    if i.response.is_done():
        await i.followup.send(text, ephemeral=private, **more)
    else:
        await i.response.send_message(text, ephemeral=private, **more)


async def report(i: discord.Interaction, error: Exception) -> None:
    """Expected problems go to the person only; anything else also goes to the bot's window."""
    error = getattr(error, "original", error)
    if isinstance(error, UserError):
        text = str(error)
    elif isinstance(error, app_commands.CheckFailure):
        text = "هذا الأمر للمشرفين فقط."
    else:
        log.error("interaction failed", exc_info=error)
        text = "صار خطأ. التفاصيل في نافذة البوت."
    try:
        await say(i, f"⚠️ {text}", private=True)
    except discord.HTTPException:
        pass


class MusicBot(discord.Client):
    def __init__(self, store: Store):
        intents = discord.Intents.none()
        intents.guilds = intents.voice_states = True                     # never reads messages
        super().__init__(intents=intents, allowed_mentions=discord.AllowedMentions.none())
        self.store = store
        self.players: dict[int, GuildPlayer] = {}
        self.talk_in: dict[int, discord.abc.Messageable] = {}            # where to report songs that fail
        self._panel_tasks: dict[int, asyncio.Task] = {}
        self._panel_again: set[int] = set()
        self._alone: dict[int, asyncio.Task] = {}
        self._told = ""
        self._queue_posts: dict[int, discord.Message] = {}             # the queue posted after ▶️ from the helper, one per server
        self.helper: bool | None = None                                  # connected to the playlist helper; None: not linked
        self.tree = app_commands.CommandTree(self)
        self.tree.error(report)
        add_commands(self.tree, self)

    def page_state(self) -> dict:
        """What Grim's page (or the web panel, panel.py) shows."""
        return {"name": str(self.user or ""), "servers": len(self.guilds), "helper": self.helper,
                "playing": [self._playing(guild, p) for guild, p in self.players.items() if p.current], "rooms": [self._rooms(g) for g in self.guilds]}

    def tell_grim(self) -> None:
        """What Grim shows on its page, as one line. Only when Grim runs the bot, and only when it changed."""
        if not os.environ.get("GRIM_STOP"):
            return
        state = self.page_state()
        text = json.dumps(state)
        if text != self._told:
            self._told = text
            # Where the song is, and when that was true: Grim counts on from there.
            for song in state["playing"]:
                song["position"] = round(self.players[int(song["guild"])].position, 1)
            print("@grim " + json.dumps({**state, "at": int(time.time() * 1000)}), flush=True)

    def _playing(self, guild_id: int, p: GuildPlayer) -> dict:
        guild = self.get_guild(guild_id)
        channel = p.voice.channel if p.voice else None

        def song(t: Track) -> dict:
            member = guild.get_member(t.requested_by) if guild and t.requested_by else None
            return {"title": t.title, "duration": t.duration, "by": member.display_name if member else ""}
        return {"guild": str(guild_id), "server": guild.name if guild else "", "channel": str(getattr(channel, "id", "")), **song(p.current),
                "paused": p.paused, "loading": not p.sounding, "loop": p.loop, "volume": round(p.volume * 100), "queue": len(p.queue), "next": [song(t) for t in p.queue[:SHOWN]]}

    def _owner(self) -> int:
        """Whoever made the bot in Discord: Grim runs on their PC, so their own playlists show there."""
        return getattr(getattr(self.application, "owner", None), "id", 0)

    def _rooms(self, guild) -> dict:
        lists = self.store.visible(guild.id, self._owner())
        return {"guild": str(guild.id), "server": guild.name,
                "channels": [{"id": str(c.id), "name": c.name, "people": sum(not m.bot for m in c.members)} for c in guild.voice_channels],
                "lists": [{"id": p.id, "name": p.name, "count": p.count} for p in lists]}

    # Grim's page

    def _from_page(self, ask: dict) -> None:
        asyncio.create_task(self._do_for_page(ask))

    async def _do_for_page(self, ask: dict) -> None:
        try:
            text = await self._do(ask)
        except UserError as e:
            text = f"⚠ {e}"
        except Exception:
            log.exception("from Grim")
            text = "⚠ That didn't work. The bot's log says why."
        if text:
            print("@grim-said " + json.dumps({"text": text.replace("**", "").replace("`", "").replace("\\", "")}), flush=True)

    async def _do(self, ask: dict) -> str | None:
        """One press on Grim's page. The person at the PC runs this bot, so they needn't be in the voice channel."""
        if ask.get("do") == "look":                                      # the page was opened: playlists may have changed since
            self.tell_grim()
            return None
        do, guild = ask.get("do"), self.get_guild(int(ask.get("guild") or 0))
        if not guild:
            raise UserError("The bot isn't in that server any more.")
        player = self.players.get(guild.id)
        if do in ("play", "list"):
            channel = player.voice.channel if player and player.voice else guild.get_channel(int(ask.get("channel") or 0))
            if channel not in guild.voice_channels and not (player and player.voice):
                raise UserError("Choose a voice channel first.")
            who = types.SimpleNamespace(user=types.SimpleNamespace(id=self._owner(), voice=types.SimpleNamespace(channel=channel), mention="Grim"), guild_id=guild.id, channel=None)
            if do == "play":
                await self.play_query(who, str(ask.get("text") or ""))
                return "Added."
            found = self.store.find(guild.id, who.user.id, f"#{int(ask.get('id') or 0)}")
            await self.play_playlist(who, found, shuffle=bool(ask.get("shuffle")))
            return f"Added “{found.name}”."
        if not player or not player.current:
            raise UserError("Nothing is playing.")
        if do == "pause":
            if player.paused != bool(ask.get("on")):
                player.toggle_pause()
        elif do == "skip":
            player.skip()
        elif do == "loop":
            if player.loop != bool(ask.get("on")):
                player.toggle_loop()
        elif do == "shuffle":
            player.shuffle()
        elif do == "volume":
            player.set_volume(max(0, min(100, int(ask.get("to") or 0))))
        elif do == "stop":
            await player.close()
        elif do == "clear":
            player.clear()
        elif do in ("jump", "remove"):
            n = int(ask.get("n") or 0)
            # The queue may have moved on since the page was drawn.
            if not 1 <= n <= len(player.queue) or player.queue[n - 1].title != ask.get("title"):
                raise UserError("The queue has changed. Try again.")
            if do == "jump":
                player.jump(player.queue[n - 1])
            else:
                player.remove(n)
        return None

    async def setup_hook(self) -> None:
        if link := os.environ.get("HELPER_LINK"):
            self.helper = False
            asyncio.get_running_loop().create_task(self._stay_linked(link))
        if name := os.environ.get("GRIM_STOP"):
            loop = asyncio.get_running_loop()
            when_told(name, lambda: asyncio.run_coroutine_threadsafe(self.close(), loop))
            when_asked(lambda ask: loop.call_soon_threadsafe(self._from_page, ask))
        if os.environ.get("PANEL_KEY"):                                  # the web panel (Linux: grim-music panel)
            import panel
            await panel.start(self, int(os.environ.get("PANEL_PORT") or 8790), os.environ["PANEL_KEY"])
        self.add_view(PanelView(self, None))                             # buttons keep working after a restart

    async def on_ready(self) -> None:
        for guild in self.guilds:
            await self._sync(guild)
            self.refresh_panel(guild.id)
        self.tell_grim()
        log.info("جاهز: %s في %d سيرفر", self.user, len(self.guilds))

    async def on_guild_join(self, guild: discord.Guild) -> None:
        await self._sync(guild)

    async def _sync(self, guild: discord.Guild) -> None:
        self.tree.copy_global_to(guild=guild)                            # per server: the commands show up at once
        try:
            await self.tree.sync(guild=guild)
        except discord.HTTPException as e:
            log.warning("commands for %s: %s", guild.name, e)

    async def on_voice_state_update(self, member, before, after) -> None:
        guild = member.guild
        if after.channel and not member.bot:
            asyncio.get_running_loop().run_in_executor(None, youtube)    # someone may ask for a song soon: be ready
        self.tell_grim()                                                 # who is in which channel
        player = self.players.get(guild.id)
        if not player:
            return
        if self.user and member.id == self.user.id and before.channel and not after.channel:
            await player.close()                                         # someone disconnected the bot
            return
        waiting = self._alone.pop(guild.id, None)
        if waiting:
            waiting.cancel()
        channel = player.voice.channel if player.voice else None
        if channel and all(m.bot for m in channel.members):
            self._alone[guild.id] = asyncio.create_task(self._leave_if_alone(guild.id))

    async def _leave_if_alone(self, guild_id: int) -> None:
        await asyncio.sleep(120)
        self._alone.pop(guild_id, None)
        if player := self.players.get(guild_id):
            await player.close()

    # Playing

    def player(self, i: discord.Interaction) -> GuildPlayer:
        """The running player, for someone who may control it: in the same voice channel, or a moderator."""
        player = self.players.get(i.guild_id)
        if not player or not player.voice:
            raise UserError("ما فيه شي شغّال.")
        state = i.user.voice
        if not is_moderator(i) and (not state or state.channel != player.voice.channel):
            raise UserError("ادخل نفس الروم الصوتي أول.")
        return player

    async def join(self, i: discord.Interaction) -> GuildPlayer:
        state = i.user.voice
        if not state or not state.channel:
            raise UserError("ادخل روم صوتي أول.")
        guild_id = i.guild_id
        player = self.players.get(guild_id)
        if player and player.voice and player.voice.is_connected():
            if player.voice.channel != state.channel:
                raise UserError(f"البوت شغّال في {player.voice.channel.mention}.")
        else:
            if not player:
                player = self.players[guild_id] = GuildPlayer(
                    on_change=lambda: self.refresh_panel(guild_id),
                    on_close=lambda: self.players.pop(guild_id, None),
                    on_problem=lambda text: self._problem(guild_id, text))
            try:
                await player.connect(state.channel)
            except UserError:
                self.players.pop(guild_id, None)
                raise
        if i.channel:
            self.talk_in[guild_id] = i.channel
        return player

    async def _problem(self, guild_id: int, text: str) -> None:
        try:
            await self.talk_in[guild_id].send(f"⚠️ {text}", delete_after=60)
        except (KeyError, discord.HTTPException):
            log.warning(text)
            if os.environ.get("GRIM_STOP"):                              # started from Grim's page: say it there
                print("@grim-said " + json.dumps({"text": "⚠ " + text.replace("**", "")}), flush=True)

    async def play_playlist(self, i: discord.Interaction, p: Playlist, shuffle: bool = False) -> str:
        songs = self.store.tracks(p)
        if not songs:
            raise UserError(f"قائمة **{esc(p.name)}** فاضية.")
        player = await self.join(i)
        tracks = [Track(t.title, t.url, t.duration, i.user.id) for t in songs]
        if shuffle:
            random.shuffle(tracks)
        added = player.add(tracks)
        return Said.of(f"▶️ {i.user.mention} شغّل قائمة **{esc(p.name)}** ({added} أغنية)", added > 1)

    async def play_query(self, i: discord.Interaction, query: str) -> str:
        if not i.user.voice:
            raise UserError("ادخل روم صوتي أول.")
        # Both at once, because each takes a second or more
        songs, player = await asyncio.gather(asyncio.to_thread(find_songs, query), self.join(i), return_exceptions=True)
        if isinstance(songs, BaseException):
            if isinstance(player, GuildPlayer) and not player.current and not player.queue:
                await player.close()                                     # it only came in for this
            raise songs
        if isinstance(player, BaseException):
            raise player
        for song in songs:
            song.requested_by = i.user.id
        idle = player.current is None and not player.queue
        added = player.add(songs)
        if len(songs) > 1:
            return Said.of(f"➕ أضفت {added} أغنية", True)
        return f"{'▶️' if idle else f'➕ رقم {len(player.queue)} في الطابور:'} {line(songs[0])}"

    # The playlist helper (another bot, on Cloudflare): its ▶️ button sends a playlist here, over a connection that stays open.

    async def _stay_linked(self, link: str) -> None:
        await self.wait_until_ready()
        url, pause = link.replace("https://", "wss://", 1), 5
        async with aiohttp.ClientSession() as session:
            while not self.is_closed():
                try:
                    async with session.ws_connect(url, autoping=False) as ws:
                        self._linked(True)
                        pause, quiet = 5, 0
                        while quiet < 2:                                 # two minutes with no answer: the line is dead
                            try:
                                m = await ws.receive(timeout=60)
                            except asyncio.TimeoutError:
                                quiet += 1
                                await ws.send_str("ping")
                                continue
                            quiet = 0
                            if m.type in (aiohttp.WSMsgType.CLOSE, aiohttp.WSMsgType.CLOSED, aiohttp.WSMsgType.ERROR):
                                break
                            if m.type == aiohttp.WSMsgType.TEXT and m.data != "pong":
                                asyncio.create_task(self._from_helper(ws, m.data))
                        if ws.close_code == 4001:
                            log.warning("the playlist helper made a new link: paste it in Grim")
                            self._linked(False)
                            return
                except aiohttp.WSServerHandshakeError as e:
                    if e.status == 403:
                        log.warning("the playlist helper refused the link: paste the new one in Grim")
                        self._linked(False)
                        return
                    log.warning("playlist helper: %s", e)
                except (aiohttp.ClientError, asyncio.TimeoutError, OSError) as e:
                    log.warning("playlist helper: %s", e)
                self._linked(False)
                await asyncio.sleep(pause)
                pause = min(pause * 2, 300)

    def _linked(self, on: bool) -> None:
        if self.helper != on:
            self.helper = on
            log.info("playlist helper: %s", "connected" if on else "not connected")
            self.tell_grim()

    async def _from_helper(self, ws, data: str) -> None:
        try:
            ask = json.loads(data)
        except ValueError:
            return
        if ask.get("type") != "play":
            return
        try:
            guild = self.get_guild(int(ask["guild"]))
            if not guild:
                raise UserError("Grim-Music مو في هذا السيرفر.")
            member = guild.get_member(int(ask["user"]))                  # known while they're in a voice channel
            if not member or not member.voice or not member.voice.channel:
                raise UserError("ادخل روم صوتي أول، وبعدها اضغط ▶️ مرة ثانية.")
            channel = guild.get_channel(int(ask.get("channel") or 0))
            who = types.SimpleNamespace(user=member, guild_id=guild.id, channel=channel if isinstance(channel, discord.abc.Messageable) else None)
            text = await self.play_query(who, str(ask["url"]))
            if getattr(text, "many", False) and who.channel:
                await self._post_queue(guild.id, who.channel)
                text += "\n📜 الطابور تحت: اختر أي أغنية تشتغل الحين."
        except UserError as e:
            text = f"⚠️ {e}"
        except Exception:
            log.exception("from the playlist helper")
            text = "⚠️ صار خطأ. التفاصيل في Grim."
        try:
            await ws.send_json({"type": "done", "id": ask.get("id"), "text": text})
        except (ConnectionError, RuntimeError, aiohttp.ClientError):
            pass

    async def _post_queue(self, guild_id: int, channel) -> None:
        """The queue as a message everyone there sees; it replaces the one before and goes after 15 minutes."""
        old = self._queue_posts.pop(guild_id, None)
        try:
            if old:
                await old.delete()
        except discord.HTTPException:
            pass
        try:
            self._queue_posts[guild_id] = await channel.send(**show_queue(self, guild_id), delete_after=900)
        except discord.HTTPException as e:
            log.warning("queue message: %s", e)

    # The music room

    def panel_embed(self, guild_id: int) -> discord.Embed:
        player = self.players.get(guild_id)
        embed = discord.Embed(color=COLOR)
        if player and player.current:
            t = player.current
            embed.title = "⏸️ متوقف مؤقتًا" if player.paused else "🎵 شغّال الحين"
            embed.description = f"**[{esc(t.title[:200])}]({t.url})**" + (f"  `{clock(t.duration)}`" if t.duration else "") \
                + (f"\nطلبها <@{t.requested_by}>" if t.requested_by else "")
            if player.queue:
                shown = "\n".join(f"`{n}.` {line(q)}" for n, q in enumerate(player.queue[:8], 1))
                more = f"\nو{len(player.queue) - 8} غيرها" if len(player.queue) > 8 else ""
                embed.add_field(name=f"التالي ({len(player.queue)})", value=shown[:1000] + more + "\n📜 الطابور: اختر أي أغنية تشتغل الحين", inline=False)
            embed.set_footer(text=f"الصوت {round(player.volume * 100)}%" + (" · تكرار الأغنية" if player.loop else ""))
        else:
            embed.title = "🎧 روم الأغاني"
            embed.description = "ادخل روم صوتي، واختر قائمة أو أضف أغنية."
        return embed

    def refresh_panel(self, guild_id: int) -> None:
        """Updates the panel soon, at most every 2 s, so Discord doesn't slow the bot down."""
        self.tell_grim()
        if (task := self._panel_tasks.get(guild_id)) and not task.done():
            self._panel_again.add(guild_id)
        elif self.store.room(guild_id):
            self._panel_tasks[guild_id] = asyncio.get_running_loop().create_task(self._edit_panel(guild_id))

    async def _edit_panel(self, guild_id: int) -> None:
        while True:
            self._panel_again.discard(guild_id)
            await asyncio.sleep(0.3)
            room = self.store.room(guild_id)
            if not room:
                return
            try:
                await self.get_partial_messageable(room[0], guild_id=guild_id).get_partial_message(room[1]).edit(
                    embed=self.panel_embed(guild_id), view=PanelView(self, guild_id))
            except discord.HTTPException as e:
                log.warning("panel: %s", e)
            await asyncio.sleep(2)
            if guild_id not in self._panel_again:
                return


# Control panel

class BaseView(discord.ui.View):
    async def on_error(self, i: discord.Interaction, error: Exception, item) -> None:
        await report(i, error)


class PlaylistSelect(discord.ui.Select):
    """A menu of playlists; `action(interaction, playlist)` runs when one is picked. Discord allows 25 choices."""

    def __init__(self, bot: MusicBot, playlists: list[Playlist], placeholder: str, action, **more):
        options = [discord.SelectOption(label=p.name, value=str(p.id), emoji="🌍" if p.public else "🔒",
                                        description=f"{p.count} أغنية") for p in playlists[:25]]
        super().__init__(placeholder=placeholder, options=options or [discord.SelectOption(label="—", value="0")], **more)
        self.bot, self.action = bot, action

    async def callback(self, i: discord.Interaction) -> None:
        # Looked up again: it may have been deleted or made private since the menu was drawn.
        await self.action(i, self.bot.store.find(i.guild_id, i.user.id, f"#{self.values[0]}"))


class QueueView(BaseView):
    """The whole queue, 25 songs a page: pick one and it plays now. 🔎 finds a song by name."""
    PAGE = 25

    def __init__(self, bot: MusicBot, guild_id: int, page: int = 0, find: str = ""):
        super().__init__(timeout=600)
        self.bot, self.guild_id, self.find = bot, guild_id, find
        player = bot.players.get(guild_id)
        songs = [(n, t) for n, t in enumerate(player.queue if player else [], 1) if find.casefold() in t.title.casefold()]
        pages = max(1, -(-len(songs) // self.PAGE))
        self.page = min(page, pages - 1)
        self.shown = songs[self.page * self.PAGE:(self.page + 1) * self.PAGE]
        self.count, self.pages, self.current = len(songs), pages, player.current if player else None
        if self.shown:
            menu = discord.ui.Select(placeholder="▶️ اختر أغنية تشتغل الحين", row=0, options=[
                discord.SelectOption(label=f"{n}. {t.title}"[:100], value=str(k), description=clock(t.duration) if t.duration else None)
                for k, (n, t) in enumerate(self.shown)])
            menu.callback = self.play
            self.add_item(menu)
        for emoji, step, on in (("◀️", -1, self.page > 0), ("▶️", 1, self.page < pages - 1)):
            b = discord.ui.Button(emoji=emoji, row=1, disabled=not on)
            b.callback = lambda i, step=step: self.turn(i, self.page + step)
            self.add_item(b)
        search = discord.ui.Button(label="ابحث", emoji="🔎", row=1)
        search.callback = lambda i: i.response.send_modal(FindModal(self))
        self.add_item(search)
        if find:
            every = discord.ui.Button(label="الكل", row=1)
            every.callback = lambda i: self.redraw(i, QueueView(bot, guild_id))
            self.add_item(every)

    def embed(self) -> discord.Embed:
        embed = discord.Embed(color=COLOR, title=f"📜 الطابور ({self.count})" + (f" · فيها «{self.find}»" if self.find else ""))
        now = f"🎵 الحين: {line(self.current)}\n\n" if self.current else ""
        rows = "\n".join(f"`{n}.` {line(t, 50)}" for n, t in self.shown)
        embed.description = (now + (rows or ("ما لقيت أغنية بهذا الاسم." if self.find else "الطابور فاضي.")))[:4000]
        if self.pages > 1:
            embed.set_footer(text=f"صفحة {self.page + 1} من {self.pages}")
        return embed

    async def redraw(self, i: discord.Interaction, view: "QueueView", text: str | None = None) -> None:
        await i.response.edit_message(content=text, embed=view.embed(), view=view)

    async def turn(self, i: discord.Interaction, page: int) -> None:
        await self.redraw(i, QueueView(self.bot, self.guild_id, page, self.find))

    async def play(self, i: discord.Interaction) -> None:
        _, track = self.shown[int(i.data["values"][0])]
        self.bot.player(i).jump(track)
        await self.redraw(i, QueueView(self.bot, self.guild_id, self.page, self.find), f"▶️ الحين: {line(track)}")


class FindModal(discord.ui.Modal, title="ابحث في الطابور"):
    words = discord.ui.TextInput(label="جزء من اسم الأغنية", max_length=100)

    def __init__(self, view: QueueView):
        super().__init__()
        self.view = view

    async def on_submit(self, i: discord.Interaction) -> None:
        await self.view.redraw(i, QueueView(self.view.bot, self.view.guild_id, 0, str(self.words).strip()))

    async def on_error(self, i: discord.Interaction, error: Exception) -> None:
        await report(i, error)


def show_queue(bot: "MusicBot", guild_id: int) -> dict:
    view = QueueView(bot, guild_id)
    return {"embed": view.embed(), "view": view}


class SongModal(discord.ui.Modal, title="أضف أغنية"):
    query = discord.ui.TextInput(label="اسم الأغنية أو رابطها", max_length=300)

    def __init__(self, bot: MusicBot):
        super().__init__()
        self.bot = bot

    async def on_submit(self, i: discord.Interaction) -> None:
        await i.response.defer(ephemeral=True)
        await answer(i, await self.bot.play_query(i, str(self.query)), private=True)

    async def on_error(self, i: discord.Interaction, error: Exception) -> None:
        await report(i, error)


class PanelView(BaseView):
    def __init__(self, bot: MusicBot, guild_id: int | None):
        super().__init__(timeout=None)
        self.bot = bot
        public = bot.store.public(guild_id) if guild_id else []
        if public or guild_id is None:                    # None: only registers the buttons after a restart
            self.add_item(PlaylistSelect(bot, public, "🌍 شغّل قائمة عامة", self.play_public, custom_id="panel:public", row=2))
        player = bot.players.get(guild_id) if guild_id else None
        if (player and player.queue) or guild_id is None:
            songs = player.queue[:25] if player else []
            jump = discord.ui.Select(custom_id="panel:jump", row=3, placeholder="▶️ اختر من الطابور أغنية تشتغل الحين", options=[
                discord.SelectOption(label=f"{n}. {t.title}"[:100], value=f"{n}:{id(t)}") for n, t in enumerate(songs, 1)]
                or [discord.SelectOption(label="—", value="0:0")])
            jump.callback = self.jump
            self.add_item(jump)

    async def jump(self, i: discord.Interaction) -> None:
        player = self.bot.player(i)
        wanted = int(i.data["values"][0].split(":")[1])
        track = next((t for t in player.queue if id(t) == wanted), None)
        if not track:
            raise UserError("هذي الأغنية خلصت أو انشالت. اختر من القائمة مرة ثانية.")
        player.jump(track)
        await i.response.defer()

    async def play_public(self, i: discord.Interaction, p: Playlist) -> None:
        await i.response.defer(ephemeral=True)
        await answer(i, await self.bot.play_playlist(i, p), private=True)

    @discord.ui.button(emoji="⏯️", style=discord.ButtonStyle.primary, custom_id="panel:pause", row=0)
    async def pause(self, i: discord.Interaction, _) -> None:
        self.bot.player(i).toggle_pause()
        await i.response.defer()

    @discord.ui.button(emoji="⏭️", custom_id="panel:skip", row=0)
    async def skip(self, i: discord.Interaction, _) -> None:
        self.bot.player(i).skip()
        await i.response.defer()

    @discord.ui.button(emoji="🔀", custom_id="panel:shuffle", row=0)
    async def shuffle(self, i: discord.Interaction, _) -> None:
        self.bot.player(i).shuffle()
        await i.response.defer()

    @discord.ui.button(emoji="🔁", custom_id="panel:loop", row=0)
    async def loop(self, i: discord.Interaction, _) -> None:
        self.bot.player(i).toggle_loop()
        await i.response.defer()

    @discord.ui.button(emoji="⏹️", style=discord.ButtonStyle.danger, custom_id="panel:stop", row=0)
    async def stop_music(self, i: discord.Interaction, _) -> None:
        player = self.bot.player(i)
        await i.response.defer()
        await player.close()

    @discord.ui.button(label="أضف أغنية", emoji="➕", style=discord.ButtonStyle.success, custom_id="panel:add", row=1)
    async def add_song(self, i: discord.Interaction, _) -> None:
        await i.response.send_modal(SongModal(self.bot))

    @discord.ui.button(label="قوائمي", emoji="📁", custom_id="panel:mine", row=1)
    async def mine(self, i: discord.Interaction, _) -> None:
        mine = self.bot.store.mine(i.guild_id, i.user.id)
        if not mine:
            raise UserError("ما عندك قوائم. سوّ وحدة بالأمر `/playlist create`.")
        view = BaseView(timeout=300)
        view.add_item(PlaylistSelect(self.bot, mine, "اختر قائمة تشغّلها", self.play_public))
        await say(i, "قوائمك:", private=True, view=view)

    @discord.ui.button(label="الطابور", emoji="📜", custom_id="panel:queue", row=1)
    async def queue(self, i: discord.Interaction, _) -> None:
        await i.response.send_message(ephemeral=True, **show_queue(self.bot, i.guild_id))

    @discord.ui.button(label="احفظ الحالية", emoji="💾", custom_id="panel:save", row=1)
    async def save(self, i: discord.Interaction, _) -> None:
        player = self.bot.players.get(i.guild_id)
        if not player or not player.current:
            raise UserError("ما فيه شي شغّال.")
        song = player.current                             # the song when the button was pressed
        lists = self.bot.store.visible(i.guild_id, i.user.id)
        if not lists:
            raise UserError("ما فيه قوائم. سوّ وحدة بالأمر `/playlist create`.")

        async def save_to(j: discord.Interaction, p: Playlist) -> None:
            new = self.bot.store.add(p, j.user.id, [(song.title, song.url, song.duration)])
            self.bot.refresh_panel(j.guild_id)
            await j.response.edit_message(
                content=f"💾 انحفظت في **{esc(p.name)}**" if new else f"موجودة من قبل في **{esc(p.name)}**", view=None)

        view = BaseView(timeout=300)
        view.add_item(PlaylistSelect(self.bot, lists, "وين أحفظها؟", save_to))
        await say(i, f"💾 {line(song)}", private=True, view=view)


# Commands

def add_commands(tree: app_commands.CommandTree, bot: MusicBot) -> None:
    store = bot.store

    async def suggest(i: discord.Interaction, current: str) -> list[app_commands.Choice[str]]:
        text = current.casefold().strip()
        return [app_commands.Choice(name=label(p)[:100], value=f"#{p.id}")
                for p in store.visible(i.guild_id, i.user.id) if text in p.name.casefold()][:25]

    def find(i: discord.Interaction, ref: str) -> Playlist:
        return store.find(i.guild_id, i.user.id, ref)

    @tree.command(name="play", description="شغّل أغنية بالاسم أو الرابط")
    @app_commands.describe(song="اسم الأغنية، أو رابط YouTube أو SoundCloud")
    @app_commands.guild_only()
    async def play(i: discord.Interaction, song: app_commands.Range[str, 1, 300]):
        await i.response.defer()
        await answer(i, await bot.play_query(i, song))

    @tree.command(name="pause", description="وقّف مؤقتًا أو كمّل")
    @app_commands.guild_only()
    async def pause(i: discord.Interaction):
        await say(i, "⏸️ وقفت مؤقتًا" if bot.player(i).toggle_pause() else "▶️ كمّلت")

    @tree.command(name="skip", description="الأغنية التالية")
    @app_commands.guild_only()
    async def skip(i: discord.Interaction):
        await say(i, f"⏭️ تخطيت {line(bot.player(i).skip())}")

    @tree.command(name="stop", description="وقّف كل شي واطلع من الروم")
    @app_commands.guild_only()
    async def stop(i: discord.Interaction):
        player = bot.player(i)
        await say(i, "⏹️ وقفت")
        await player.close()

    @tree.command(name="queue", description="الأغاني الجاية، واختر وحدة تشتغل الحين")
    @app_commands.guild_only()
    async def queue(i: discord.Interaction):
        await i.response.send_message(ephemeral=True, **show_queue(bot, i.guild_id))

    @tree.command(name="shuffle", description="اخلط الطابور")
    @app_commands.guild_only()
    async def shuffle(i: discord.Interaction):
        bot.player(i).shuffle()
        await say(i, "🔀 خلطت الطابور")

    @tree.command(name="loop", description="كرر الأغنية الحالية")
    @app_commands.guild_only()
    async def loop(i: discord.Interaction):
        await say(i, "🔁 التكرار شغّال" if bot.player(i).toggle_loop() else "➡️ وقفت التكرار")

    @tree.command(name="volume", description="مستوى الصوت")
    @app_commands.describe(percent="من 0 إلى 100")
    @app_commands.guild_only()
    async def volume(i: discord.Interaction, percent: app_commands.Range[int, 0, 100]):
        bot.player(i).set_volume(percent)
        await say(i, f"🔊 الصوت {percent}%")

    @tree.command(name="remove", description="شيل أغنية من الطابور")
    @app_commands.describe(number="رقمها في /queue")
    @app_commands.guild_only()
    async def remove(i: discord.Interaction, number: app_commands.Range[int, 1]):
        await say(i, f"🗑️ شلت {line(bot.player(i).remove(number))}")

    @tree.command(name="setup", description="سوّ لوحة التحكم في هذا الروم (للمشرفين)")
    @app_commands.guild_only()
    @app_commands.default_permissions(manage_guild=True)
    @app_commands.checks.has_permissions(manage_guild=True)
    async def setup(i: discord.Interaction):
        old = store.room(i.guild_id)
        await i.response.send_message(embed=bot.panel_embed(i.guild_id), view=PanelView(bot, i.guild_id))
        message = await i.original_response()
        store.set_room(i.guild_id, message.channel.id, message.id)
        if old:
            try:
                await bot.get_partial_messageable(old[0], guild_id=i.guild_id).get_partial_message(old[1]).delete()
            except discord.HTTPException:
                pass
        await say(i, "✅ هذا روم الأغاني. ثبّت الرسالة عشان تبقى قدام الكل.", private=True)

    group = app_commands.Group(name="playlist", description="القوائم المحفوظة", guild_only=True)

    @group.command(name="create", description="سوّ قائمة جديدة")
    @app_commands.describe(name="اسم القائمة", public="يشوفها ويضيف فيها الكل؟")
    async def create(i: discord.Interaction, name: PlaylistName, public: bool = False):
        p = store.create(i.guild_id, i.user.id, name, public)
        bot.refresh_panel(i.guild_id)
        await say(i, f"✅ سويت قائمة {'عامة 🌍' if public else 'خاصة 🔒'}: **{esc(p.name)}**", private=not public)

    @group.command(name="play", description="شغّل قائمة محفوظة")
    @app_commands.describe(name="القائمة", shuffle="بترتيب عشوائي؟")
    @app_commands.autocomplete(name=suggest)
    async def play_list(i: discord.Interaction, name: str, shuffle: bool = False):
        p = find(i, name)
        await i.response.defer(ephemeral=not p.public)
        await answer(i, await bot.play_playlist(i, p, shuffle), private=not p.public)

    @group.command(name="add", description="أضف أغنية، أو كل أغاني رابط قائمة")
    @app_commands.describe(name="القائمة", song="اسم أو رابط أغنية، أو رابط قائمة YouTube أو SoundCloud")
    @app_commands.autocomplete(name=suggest)
    async def add(i: discord.Interaction, name: str, song: app_commands.Range[str, 1, 300]):
        p = find(i, name)
        await i.response.defer(ephemeral=not p.public)
        songs = await asyncio.to_thread(find_songs, song, 300)
        new = store.add(p, i.user.id, [(t.title, t.url, t.duration) for t in songs])
        bot.refresh_panel(i.guild_id)
        if not new:
            text = f"موجودة من قبل في **{esc(p.name)}**"
        elif len(songs) == 1:
            text = f"➕ {line(songs[0])} في **{esc(p.name)}**"
        else:
            text = f"➕ أضفت {new} أغنية في **{esc(p.name)}**"
        await say(i, text, private=not p.public)

    @group.command(name="list", description="قوائمك والقوائم العامة")
    async def list_all(i: discord.Interaction):
        mine = store.mine(i.guild_id, i.user.id)
        others = [p for p in store.public(i.guild_id) if p.owner_id != i.user.id]
        embed = discord.Embed(title="📁 القوائم", color=COLOR)
        for title, lists in (("قوائمك", mine), ("عامة من غيرك", others)):
            text = "\n".join(esc(label(p)) for p in lists)
            embed.add_field(name=title, value=(text[:1000] + "…" if len(text) > 1000 else text) or "ما فيه", inline=False)
        await i.response.send_message(embed=embed, ephemeral=True)

    @group.command(name="show", description="أغاني القائمة")
    @app_commands.describe(name="القائمة", page="الصفحة")
    @app_commands.autocomplete(name=suggest)
    async def show(i: discord.Interaction, name: str, page: app_commands.Range[int, 1] = 1):
        p = find(i, name)
        songs = store.tracks(p)
        pages = max(1, -(-len(songs) // 20))
        page = min(page, pages)
        start = (page - 1) * 20
        text = "\n".join(f"`{n}.` {line(t)}" for n, t in enumerate(songs[start:start + 20], start + 1))
        embed = discord.Embed(title=label(p)[:250], description=text[:4000] or "فاضية. أضف فيها بـ `/playlist add`.", color=COLOR)
        embed.set_footer(text=f"صفحة {page} من {pages}")
        await i.response.send_message(embed=embed, ephemeral=True)

    @group.command(name="remove", description="شيل أغنية من قائمة")
    @app_commands.describe(name="القائمة", number="رقمها في /playlist show")
    @app_commands.autocomplete(name=suggest)
    async def remove_song(i: discord.Interaction, name: str, number: app_commands.Range[int, 1]):
        p = find(i, name)
        song = store.remove(p, i.user.id, is_moderator(i), number)
        bot.refresh_panel(i.guild_id)
        await say(i, f"🗑️ شلت {line(song)} من **{esc(p.name)}**", private=not p.public)

    @group.command(name="rename", description="غيّر اسم قائمة")
    @app_commands.describe(name="القائمة", new_name="الاسم الجديد")
    @app_commands.autocomplete(name=suggest)
    async def rename(i: discord.Interaction, name: str, new_name: PlaylistName):
        p = find(i, name)
        new = store.rename(p, i.user.id, is_moderator(i), new_name)
        bot.refresh_panel(i.guild_id)
        await say(i, f"✏️ **{esc(p.name)}** صارت **{esc(new)}**", private=not p.public)

    @group.command(name="share", description="خل القائمة عامة أو خاصة")
    @app_commands.describe(name="القائمة", public="عامة للكل؟")
    @app_commands.autocomplete(name=suggest)
    async def share(i: discord.Interaction, name: str, public: bool):
        p = find(i, name)
        store.set_public(p, i.user.id, is_moderator(i), public)
        bot.refresh_panel(i.guild_id)
        await say(i, f"**{esc(p.name)}** صارت {'عامة 🌍' if public else 'خاصة 🔒'}", private=not public)

    @group.command(name="delete", description="احذف قائمة نهائيًا")
    @app_commands.autocomplete(name=suggest)
    @app_commands.describe(name="القائمة")
    async def delete(i: discord.Interaction, name: str):
        p = find(i, name)
        store.need_owner(p, i.user.id, is_moderator(i))
        view = BaseView(timeout=60)
        button = discord.ui.Button(label="احذف", style=discord.ButtonStyle.danger)

        async def confirmed(j: discord.Interaction) -> None:
            store.delete(find(j, f"#{p.id}"), j.user.id, is_moderator(j))
            bot.refresh_panel(j.guild_id)
            await j.response.edit_message(content=f"🗑️ حذفت **{esc(p.name)}**", view=None)

        button.callback = confirmed
        view.add_item(button)
        await say(i, f"تحذف **{esc(p.name)}** وفيها {p.count} أغنية؟ ما ترجع بعدها.", private=True, view=view)

    tree.add_command(group)


def main() -> int:
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    discord.utils.setup_logging(handler=logging.StreamHandler(sys.stdout), root=True)
    load_env(os.path.join(HERE, ".env"))
    token = os.environ.get("DISCORD_TOKEN", "")
    if not token:
        print("Put your bot token in the .env file: DISCORD_TOKEN=...")
        return 1
    if not ffmpeg():
        print("FFmpeg isn't installed: pip install -r requirements.txt")
        return 1
    bot = MusicBot(Store(os.path.join(data_dir(), "playlists.db")))
    try:
        bot.run(token, log_handler=None)
    except discord.LoginFailure:
        print("Discord refused the token. Copy it again from the Developer Portal.")
        return REFUSED
    return 0


if __name__ == "__main__":
    sys.exit(main())
