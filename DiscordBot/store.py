"""Saved playlists (SQLite). A playlist is private (only its owner sees it) or public (everyone in the server).

Who can do what:
    private   owner: everything · others: can't see it
    public    everyone: see, play, add songs · remove a song: whoever added it, the owner or a moderator
              rename, delete, change to private: the owner or a moderator
"""
from __future__ import annotations

import sqlite3
import unicodedata
from dataclasses import dataclass

MAX_PLAYLISTS = 25          # per person and server
MAX_TRACKS = 300            # per playlist
MAX_NAME = 50


class UserError(Exception):
    """A message to show to the person."""


@dataclass(frozen=True)
class Playlist:
    id: int
    guild_id: int
    owner_id: int
    name: str
    public: bool
    count: int = 0


@dataclass(frozen=True)
class SavedTrack:
    id: int
    title: str
    url: str
    duration: int
    added_by: int


def name_key(name: str) -> str:
    """The same name typed differently (case, spaces, Arabic marks) is the same playlist."""
    text = unicodedata.normalize("NFKD", " ".join(name.split()).casefold())
    return "".join(c for c in text if not unicodedata.combining(c))


class Store:
    def __init__(self, path: str):
        self.db = sqlite3.connect(path)
        self.db.execute("PRAGMA foreign_keys = ON")
        self.db.execute("PRAGMA journal_mode = WAL")
        self.db.executescript("""
            CREATE TABLE IF NOT EXISTS playlists (
                id INTEGER PRIMARY KEY, guild_id INTEGER NOT NULL, owner_id INTEGER NOT NULL,
                name TEXT NOT NULL, name_key TEXT NOT NULL, public INTEGER NOT NULL DEFAULT 0,
                UNIQUE (guild_id, owner_id, name_key));
            CREATE TABLE IF NOT EXISTS tracks (
                id INTEGER PRIMARY KEY, playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
                title TEXT NOT NULL, url TEXT NOT NULL, duration INTEGER NOT NULL DEFAULT 0, added_by INTEGER NOT NULL,
                UNIQUE (playlist_id, url));
            CREATE TABLE IF NOT EXISTS rooms (
                guild_id INTEGER PRIMARY KEY, channel_id INTEGER NOT NULL, message_id INTEGER NOT NULL);
        """)

    def close(self) -> None:
        self.db.close()

    # Playlists

    _SELECT = ("SELECT p.id, p.guild_id, p.owner_id, p.name, p.public, "
               "(SELECT COUNT(*) FROM tracks t WHERE t.playlist_id = p.id) FROM playlists p ")

    def _rows(self, where: str, args: tuple) -> list[Playlist]:
        return [Playlist(r[0], r[1], r[2], r[3], bool(r[4]), r[5]) for r in self.db.execute(self._SELECT + where, args)]

    def mine(self, guild: int, user: int) -> list[Playlist]:
        return self._rows("WHERE p.guild_id = ? AND p.owner_id = ? ORDER BY p.name_key", (guild, user))

    def public(self, guild: int) -> list[Playlist]:
        return self._rows("WHERE p.guild_id = ? AND p.public = 1 ORDER BY p.name_key", (guild,))

    def visible(self, guild: int, user: int) -> list[Playlist]:
        """The person's own playlists first, then everyone's public ones."""
        return self.mine(guild, user) + [p for p in self.public(guild) if p.owner_id != user]

    def find(self, guild: int, user: int, ref: str) -> Playlist:
        """`ref` is a name, or "#id" from the suggestions. Private playlists of others are never found."""
        visible = self.visible(guild, user)
        ref = ref.strip()
        if ref.startswith("#") and ref[1:].isdecimal():
            match = [p for p in visible if p.id == int(ref[1:])]
        else:
            match = [p for p in visible if name_key(p.name) == name_key(ref)]
        if not match:
            raise UserError("ما لقيت قائمة بهذا الاسم.")
        return match[0]

    @staticmethod
    def _clean(name: str) -> str:
        name = " ".join(name.split())
        if not name or not name_key(name):
            raise UserError("اكتب اسم للقائمة.")
        if len(name) > MAX_NAME:
            raise UserError(f"الاسم طويل. الحد {MAX_NAME} حرف.")
        if name.startswith("#"):
            raise UserError("الاسم ما يبدأ بعلامة #.")
        return name

    def create(self, guild: int, user: int, name: str, public: bool) -> Playlist:
        name = self._clean(name)
        if len(self.mine(guild, user)) >= MAX_PLAYLISTS:
            raise UserError(f"وصلت الحد: {MAX_PLAYLISTS} قائمة لكل شخص.")
        try:
            with self.db:
                cur = self.db.execute("INSERT INTO playlists (guild_id, owner_id, name, name_key, public) VALUES (?,?,?,?,?)",
                                      (guild, user, name, name_key(name), int(public)))
        except sqlite3.IntegrityError:
            raise UserError("عندك قائمة بنفس الاسم.") from None
        return Playlist(cur.lastrowid, guild, user, name, public)

    @staticmethod
    def need_owner(p: Playlist, user: int, moderator: bool) -> None:
        # Private playlists of others never get here: find() doesn't return them, for moderators either.
        if p.owner_id != user and not moderator:
            raise UserError("بس صاحب القائمة أو المشرف يقدر يسوي هذا.")

    def rename(self, p: Playlist, user: int, moderator: bool, name: str) -> str:
        self.need_owner(p, user, moderator)
        name = self._clean(name)
        try:
            with self.db:
                self.db.execute("UPDATE playlists SET name = ?, name_key = ? WHERE id = ?", (name, name_key(name), p.id))
        except sqlite3.IntegrityError:
            raise UserError("فيه قائمة ثانية بنفس الاسم.") from None
        return name

    def set_public(self, p: Playlist, user: int, moderator: bool, public: bool) -> None:
        self.need_owner(p, user, moderator)
        with self.db:
            self.db.execute("UPDATE playlists SET public = ? WHERE id = ?", (int(public), p.id))

    def delete(self, p: Playlist, user: int, moderator: bool) -> None:
        self.need_owner(p, user, moderator)
        with self.db:
            self.db.execute("DELETE FROM playlists WHERE id = ?", (p.id,))

    # Songs

    def tracks(self, p: Playlist) -> list[SavedTrack]:
        return [SavedTrack(*r) for r in self.db.execute(
            "SELECT id, title, url, duration, added_by FROM tracks WHERE playlist_id = ? ORDER BY id", (p.id,))]

    def add(self, p: Playlist, user: int, songs: list[tuple[str, str, int]]) -> int:
        """Adds (title, url, duration) songs that aren't there yet; returns how many were new."""
        if p.owner_id != user and not p.public:
            raise UserError("ما لقيت قائمة بهذا الاسم.")
        have = {t.url for t in self.tracks(p)}
        new = []
        for title, url, duration in songs:
            if url not in have:
                have.add(url)
                new.append((p.id, title[:200], url, int(duration or 0), user))
        room = MAX_TRACKS - (len(have) - len(new))
        if new and room <= 0:
            raise UserError(f"القائمة ممتلئة. الحد {MAX_TRACKS} أغنية.")
        new = new[:room]
        with self.db:
            self.db.executemany("INSERT INTO tracks (playlist_id, title, url, duration, added_by) VALUES (?,?,?,?,?)", new)
        return len(new)

    def remove(self, p: Playlist, user: int, moderator: bool, number: int) -> SavedTrack:
        """`number` as shown by /playlist show, from 1."""
        songs = self.tracks(p)
        if not 1 <= number <= len(songs):
            raise UserError(f"ما فيه أغنية رقم {number}.")
        song = songs[number - 1]
        if song.added_by != user:
            self.need_owner(p, user, moderator)
        with self.db:
            self.db.execute("DELETE FROM tracks WHERE id = ?", (song.id,))
        return song

    # The music room's control panel

    def room(self, guild: int) -> tuple[int, int] | None:
        return self.db.execute("SELECT channel_id, message_id FROM rooms WHERE guild_id = ?", (guild,)).fetchone()

    def set_room(self, guild: int, channel: int, message: int) -> None:
        with self.db:
            self.db.execute("INSERT OR REPLACE INTO rooms VALUES (?,?,?)", (guild, channel, message))
