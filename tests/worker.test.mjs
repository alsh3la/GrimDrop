// The music bot's Worker (MusicBot/cloud/src/worker.js) with a fake Telegram, YouTube, PC and storage.
//   node --test tests/worker.test.mjs
import test from "node:test";
import assert from "node:assert/strict";
import { createHmac } from "node:crypto";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

const src = readFileSync(new URL("../MusicBot/cloud/src/worker.js", import.meta.url), "utf8")
  .replace(/^import \{ DurableObject \} from "cloudflare:workers";/m, "class DurableObject { constructor(ctx, env) { this.ctx = ctx; this.env = env; } }")
  .replace(/^import PANEL from .*$/m, 'const PANEL = "";').replace(/^import APP from .*$/m, 'const APP = "<app>";');
const file = join(mkdtempSync(join(tmpdir(), "psbot-")), "worker.mjs");
writeFileSync(file, src);
crypto.subtle.timingSafeEqual ??= (a, b) => Buffer.compare(Buffer.from(a), Buffer.from(b)) === 0;
const { Room, ...others } = await import(pathToFileURL(file));

const OWNER = 1, GROUP = -5;

async function room({ online = true, env = {}, pages = {} } = {}) {
  const tg = [], agent = [], store = new Map();
  let alarm = null, n = 0;
  globalThis.fetch = async (url, o) => {
    for (const k in pages) if (String(url).includes(k)) return new Response(typeof pages[k] === "string" ? pages[k] : JSON.stringify(pages[k]));
    const body = JSON.parse(o.body);
    tg.push([String(url).split("/").pop(), body]);
    return new Response(JSON.stringify({ ok: true, result: { message_id: 100 + tg.length } }));
  };
  const h = { tg, agent, online, store };
  const ctx = {
    storage: { get: async (k) => store.get(k), put: async (k, v) => store.set(k, structuredClone(v)), getAlarm: async () => alarm,
      setAlarm: async (t) => { alarm = t; }, deleteAlarm: async () => { alarm = null; },
      list: async ({ prefix }) => new Map([...store].filter(([k]) => k.startsWith(prefix))), delete: async (ks) => ks.forEach((k) => store.delete(k)) },
    getWebSockets: () => h.lines || (h.online ? [{ send: (m) => agent.push(JSON.parse(m)) }] : []),
    blockConcurrencyWhile: async (f) => f(),
  };
  const make = async (e = env) => {
    const x = new Room(ctx, { TELEGRAM_TOKEN: "x", PANEL_TOKEN: "first-owner-token", AGENT_KEY: "k", ...e });
    await new Promise((z) => setTimeout(z, 5));
    return x;
  };
  const r = await make();
  r.s.allowedChats = [GROUP];
  r.s.ownerChats = [OWNER];
  const search = r.search.bind(r);
  r.search = async (q) => [{ title: `${q} - Song`, url: `https://www.youtube.com/watch?v=v${String(n++).padStart(10, "0")}`, duration: 200 }];
  h.realSearch = search;
  h.make = make;
  h.say = (text, uid = 2, name = "Ali", chat = GROUP) => {
    if (h.nowait !== false) r.s.lastAdd = {};
    return r.onMessage({ message_id: 1, text, chat: { id: chat, type: chat < 0 ? "group" : "private" }, from: { id: uid, first_name: name } });
  };
  h.sent = () => tg.filter((x) => x[0] === "sendMessage").map((x) => x[1]);
  h.last = () => h.sent().at(-1)?.text ?? "";
  h.ended = (extra = {}) => r.webSocketMessage({ send() {} }, JSON.stringify({ type: "ended", id: r.s.current.id, ...extra }));
  h.tap = (data, uid, name) => r.onButton({ id: "q", data, from: { id: uid, first_name: name }, message: { chat: { id: GROUP }, message_id: 9 } });
  h.http = (path, token, body) => r.fetch(new Request(`https://bot.example${path}`, { method: body ? "POST" : "GET", headers: { "X-Token": token }, body: body && JSON.stringify(body) }));
  return [r, h];
}

test("only a handler and the Room class are exported (anything else stops the Worker from starting)", () => {
  assert.deepEqual(Object.keys(others), ["default"]);
});

test("friends: cooldown, songs per person, no stop or save; the owner has no limits", async () => {
  const [r, h] = await room();
  await h.say("/p a");
  assert.equal(r.s.current.requested_by, "Ali");
  h.nowait = false;
  await h.say("/p b");
  assert.match(h.last(), /Wait \d+s/);
  h.nowait = true;
  for (const q of "bcd") await h.say(`/p ${q}`);
  await h.say("/p e");
  assert.match(h.last(), /already have 3/);
  h.nowait = false;
  await h.say("/p x", OWNER, "RS");
  await h.say("/p y", OWNER, "RS");
  assert.equal(r.s.queue.filter((t) => t.requested_by === "RS").length, 2);
  for (const c of ["/stop", "/clear", "/save x", "/idle 5", "/limit 9"]) { await h.say(c); assert.match(h.last(), /Only the owner/, c); }
});

test("skipping: your own song at once, someone else's by vote", async () => {
  const [r, h] = await room();
  await h.say("/p a");
  await h.say("/skip", 3, "Omar");
  assert.match(h.last(), /vote 1\/2/);
  await h.say("/voteskip", 3, "Omar");
  assert.match(h.last(), /vote 1\/2/, "one person votes once");
  await h.say("/voteskip", 4, "Sara");
  assert.match(h.last(), /Skipped/);
  assert.equal(h.agent.at(-1).type, "stop");
  await h.ended({ skipped: true });
  await h.say("/p b");
  await h.say("/skip");
  assert.match(h.last(), /Skipped|⏭/);
});

test("a bare /play asks for the song and only listens to the person who sent it", async () => {
  const [r, h] = await room();
  let picked = null;
  r.pick = async (_c, q, _id, who) => { picked = [q, who]; };
  await h.say("/play");
  assert.equal(h.sent().at(-1).reply_markup.force_reply, true);
  await h.say("hello", 8, "Sara");
  assert.equal(picked, null);
  await h.say("Fairuz");
  assert.deepEqual(picked, ["Fairuz", "Ali"]);
});

test("group replies are deleted later, and the bot turns off when nobody asks", async () => {
  const [r, h] = await room();
  await h.say("/p a");
  assert.ok(r.s.deletes.length >= 2);
  const real = Date.now;
  try { Date.now = () => real() + 130_000; await r.alarm(); } finally { Date.now = real; }
  assert.ok(h.tg.filter((x) => x[0] === "deleteMessage").length >= 2);
  r.s.lastActive = real() - 60 * 60_000;
  h.agent.length = 0;
  await r.alarm();
  assert.equal(h.agent.length, 0, "stays on while someone's song plays");
  r.s.current = { id: "z", title: "radio", radio: true };
  await r.alarm();
  assert.equal(h.agent.at(-1).type, "shutdown");
  assert.match(h.last(), /Nobody asked/);
});

test("radio continues the queue and gives way to a person's song", async () => {
  const [r, h] = await room({ pages: { "youtubei/v1/next": { a: [{ compactVideoRenderer: { videoId: "RELATED0001", title: { simpleText: "Related Song" }, lengthText: { simpleText: "3:30" } } }] } } });
  await h.say("/p a");
  r.s.radio = true;
  await h.ended();
  assert.equal(r.s.current.title, "Related Song");
  await h.say("/p human", OWNER, "RS");
  assert.equal(h.agent.at(-1).type, "stop");
  await h.ended({ skipped: true });
  assert.match(r.s.current.title, /^human/);
});

test("favourites, saved playlists, top and history", async () => {
  const [r, h] = await room();
  await h.say("/p one"); await h.say("/fav"); await h.say("/fav two"); await h.say("/fav three");
  await h.say("/unfav 1");
  assert.equal(r.s.favs.Ali.length, 2);
  await h.say("/myfav");
  assert.match(h.last(), /Added 2 of your 2/);
  await h.say("/save gaming", OWNER, "RS");
  assert.match(h.last(), /3 songs/);
  await h.say("/load gaming", OWNER, "RS");
  assert.equal(r.s.queue.length, 5);
  for (let i = 0; i < 3; i++) await h.ended();
  await h.say("/top");
  assert.match(h.last(), /Top songs/);
  await h.say("/history");
  const again = h.sent().at(-1).reply_markup.inline_keyboard[1][0].callback_data;
  r.s.lastAdd = {};
  await h.tap(again, 3, "Omar");
  assert.ok(r.s.queue.some((t) => t.requested_by === "Omar"));
});

test("playlists: links are recognised, long songs left out, friends keep their limit", async () => {
  const entity = { props: { x: { trackList: [{ title: "Song A", subtitle: "Art1, Art2", duration: 200000 }, { title: "Song B", subtitle: "Art3", duration: 180000 }] } } };
  const [r, h] = await room({ online: false, pages: {
    "embed/playlist": `<script id="__NEXT_DATA__" type="application/json">${JSON.stringify(entity)}</script>`,
    "youtubei/v1/browse": { x: [{ playlistVideoRenderer: { videoId: "AAAAAAAAAAA", title: { runs: [{ text: "Y1" }] }, lengthSeconds: "200" } }, { playlistVideoRenderer: { videoId: "BBBBBBBBBBB", title: { runs: [{ text: "Y2" }] }, lengthSeconds: "99999" } }] },
  } });
  assert.equal(r.playlistKind("https://www.youtube.com/watch?v=abcdefghijk&list=PL1"), "part");
  assert.equal(r.playlistKind("https://youtube.com/playlist?list=PL1"), "list");
  assert.equal(r.playlistKind("https://soundcloud.com/a/sets/b"), "list");
  assert.equal(r.playlistKind("fairuz"), "");
  await h.say("/play https://open.spotify.com/playlist/37i9dQ?si=1", OWNER, "RS");
  assert.match(h.last(), /Added 2 of 2/);
  await h.say("/playlist https://www.youtube.com/playlist?list=PLx", OWNER, "RS");
  assert.match(h.last(), /Added 1 of 1/);
  r.playlistTracks = async () => Array.from({ length: 10 }, (_, i) => ({ title: `t${i}`, url: `u${i}`, duration: 100 }));
  await h.say("/playlist https://youtube.com/playlist?list=PL2", 3, "Omar");
  assert.match(h.last(), /limit per person/);
});

test("jump by number, name and button; friends only to their own song", async () => {
  const [r, h] = await room();
  for (const q of ["alpha", "bravo", "charlie", "delta"]) await h.say(`/p ${q}`, OWNER, "RS");
  await h.say("/jump 2", OWNER, "RS");
  assert.match(r.s.queue[0].title, /^charlie/);
  await h.say("/jump delta", OWNER, "RS");
  assert.match(r.s.queue[0].title, /^delta/);
  await h.say("/jump 2");
  assert.match(h.last(), /your own song/);
  await h.say("/queue");
  await h.tap(h.sent().at(-1).reply_markup.inline_keyboard[1][0].callback_data, OWNER, "RS");
  assert.match(h.tg.filter((x) => x[0] === "answerCallbackQuery").at(-1)[1].text, /Playing now/);
});

test("Spotify and Apple Music song links become a search", async () => {
  const [r] = await room({ pages: { spotify: '<meta property="og:title" content="Take Me There"/><meta property="og:description" content="DA TI · Album · Song · 2024"/>', apple: "<title>Halo by Beyoncé on Apple Music</title>" } });
  assert.equal(await r.musicLink("https://open.spotify.com/track/0mXD?si=1"), "Take Me There DA TI");
  assert.equal(await r.musicLink("https://music.apple.com/us/album/halo/1?i=2"), "Halo Beyoncé");
  assert.equal(await r.musicLink("fairuz"), "");
});

test("a song that can't play moves on, even with loop on", async () => {
  const [r, h] = await room();
  await h.say("/p a"); await h.say("/p b");
  r.s.loop = true;
  await h.ended({ failed: true });
  assert.match(r.s.current.title, /^b/);
  await h.ended();
  assert.match(r.s.current.title, /^b/, "loop repeats songs that do play");
});

test("the PC's alerts reach the owner privately, once per 10 minutes", async () => {
  const [r, h] = await room();
  const alert = (text) => r.webSocketMessage({}, JSON.stringify({ type: "alert", text }));
  await alert("PS App <closed>"); await alert("PS App <closed>");
  const got = h.sent().filter((m) => m.text.includes("PS App"));
  assert.equal(got.length, 1);
  assert.equal(got[0].chat_id, OWNER);
  assert.match(got[0].text, /&lt;closed&gt;/);
});

test("new owner link: the old token stops, survives a restart, and a redeployed secret wins", async () => {
  const [r, h] = await room();
  r.s.profiles = [{ id: "1", name: "Ali", token: "friend-token-12345678" }];
  const next = "N".repeat(32);
  assert.equal((await h.http("/api/owner/rotate", "friend-token-12345678", { token: next })).status, 403);
  assert.equal((await h.http("/api/owner/rotate", "first-owner-token", { token: "short" })).status, 400);
  assert.equal((await h.http("/api/owner/rotate", "first-owner-token", { token: next })).status, 200);
  assert.equal((await h.http("/api/state", "first-owner-token")).status, 401);
  const s = await (await h.http("/api/state", next)).json();
  assert.equal(s.me.role, "admin");
  assert.equal((await h.http("/api/state", "friend-token-12345678")).status, 200);
  assert.equal((await h.make()).actor(next)?.role, "admin", "after a restart");
  const redeployed = await h.make({ PANEL_TOKEN: "deployed-again" });
  assert.equal(redeployed.actor("deployed-again")?.role, "admin");
  assert.equal(redeployed.actor(next), null);
  await h.say("/owner first-owner-token", 7, "X", 7);
  assert.match(h.last(), /Wrong token/);
});

test("rules from Grim: owner only, kept inside sane limits; friends don't see owner data", async () => {
  const [r, h] = await room();
  r.s.profiles = [{ id: "1", name: "Ali", token: "friend-token-12345678" }];
  assert.equal((await h.http("/api/settings", "friend-token-12345678", { perUser: 50 })).status, 403);
  const { rules } = await (await h.http("/api/settings", "first-owner-token", { perUser: 5, voteNeed: -2, autoDelete: 3, radio: true, cooldown: "x", owner: "hack" })).json();
  assert.deepEqual([rules.perUser, rules.voteNeed, rules.autoDelete, rules.radio, rules.cooldown], [5, 0, 15, true, 10]);
  assert.equal(r.s.owner, null);
  const mine = await (await h.http("/api/state", "first-owner-token")).json(), theirs = await (await h.http("/api/state", "friend-token-12345678")).json();
  assert.ok(mine.version >= 3 && mine.rules && mine.lists);
  assert.equal(theirs.rules, undefined);
  assert.equal(theirs.lists, undefined);
});

const say = (r, m) => r.webSocketMessage({ send() {} }, JSON.stringify(m));
const LIST = "https://www.youtube.com/playlist?list=PL123";
const listPage = (...names) => ({ "youtubei/v1/browse": { c: names.map((n, i) => ({ playlistVideoRenderer: { videoId: `LISTSONG${String(i).padStart(3, "0")}`, title: { simpleText: n }, lengthSeconds: "200" } })) } });

test("the owner's playlist plays by itself, goes around, and gives way to a person's song", async () => {
  const [r, h] = await room({ pages: listPage("One", "Two", "Three") });
  await h.say(`/autoplay ${LIST}`);
  assert.match(h.last(), /Only the owner/);
  await h.say("/autoplay order", OWNER, "RS");
  await h.say(`/autoplay ${LIST}`, OWNER, "RS");
  assert.match(h.last(), /plays by itself: 3 songs, in order/);
  assert.equal(r.s.current.title, "One");
  await h.say("/p human");
  await h.ended({ skipped: true });
  assert.match(r.s.current.title, /^human/);
  const heard = [];
  for (let i = 0; i < 4; i++) { await h.ended(); heard.push(r.s.current.title); }
  assert.deepEqual(heard, ["Two", "Three", "One", "Two"]);
  assert.equal(Object.keys(r.s.stats.songs).length, 1, "only what people ask for counts");
  const again = await h.make();
  assert.equal(again.list.tracks.length, 3, "kept after a restart");
  await h.say("/stop", OWNER, "RS");
  assert.equal(r.s.current, null);
  await h.say("/autoplay on", OWNER, "RS");
  assert.equal(r.s.current.title, "Three");
  await h.say("/autoplay off", OWNER, "RS");
  assert.equal(r.s.current, null);
  assert.equal((await (await h.http("/api/state", "first-owner-token")).json()).auto.count, 3);
  await h.say("/autoplay https://example.com/x", OWNER, "RS");
  assert.match(h.last(), /isn't a playlist link/);
});

test("with Grim in the party, the playlist waits until someone hears it and rests when nobody does", async () => {
  const [r, h] = await room({ pages: listPage("One", "Two") });
  const party = (here) => h.http("/api/party", "first-owner-token", { here });
  r.s.auto.shuffle = false;
  await say(r, { type: "ready", wait: true });
  await h.say(`/autoplay ${LIST}`, OWNER, "RS");
  assert.equal(r.s.current, null, "nobody there yet");
  await party(true);
  assert.equal(r.s.current.title, "One");
  r.s.lastActive = Date.now() - 60 * 60_000;
  assert.equal(await r.idleCheck(), false, "stays on while the party listens");
  await party(false);
  assert.equal(r.s.current, null);
  assert.equal(h.agent.at(-1).type, "stop");
  await say(r, { type: "ended", id: "old", skipped: true });
  assert.equal(r.s.current, null, "the cut song's end starts nothing");
  assert.equal(await r.idleCheck(), false, "counts from the end of the party");
  assert.equal(await r.idleCheck(Date.now() + 21 * 60_000), true);
  await party(true);
  assert.equal(r.s.current.title, "One", "goes on where it was");
  await h.say("/p human", OWNER, "RS");
  await h.ended({ skipped: true });
  await party(false);
  assert.match(r.s.current.title, /^human/, "a person's song isn't cut");
  assert.equal((await h.http("/api/party", "wrong", { here: true })).status, 401);
});

test("the playlist starts with the bot on an emulator, and stops trying when nothing plays", async () => {
  const [r, h] = await room({ pages: listPage("One", "Two") });
  await h.say("/p x"); await h.say("/save mine", OWNER, "RS"); await h.say("/stop", OWNER, "RS");
  await h.say("/autoplay mine", OWNER, "RS");
  assert.match(r.s.current.title, /^x/, "a saved list works too");
  await h.say(`/autoplay ${LIST}`, OWNER, "RS"); await h.say("/stop", OWNER, "RS");
  await say(r, { type: "ready", wait: false });
  assert.ok(r.s.current.auto);
  for (let i = 0; i < 5; i++) { assert.ok(r.s.current, `try ${i}`); await h.ended({ failed: true }); }
  assert.equal(r.s.current, null, "five failures in a row: waits");
});

test("songs on the PC: in the queue, next, or by themselves; only Grim can add them", async () => {
  const [r, h] = await room();
  const song = (n, duration = 200) => ({ url: `local:${String(n).padStart(16, "0")}`, title: `Mine ${n}`, duration });
  const add = async (how, songs, token = "first-owner-token") => h.http("/api/songs", token, { how, name: "Road trip", songs });
  assert.match((await (await add("add", [song(1), song(2, 5000)])).json()).reply, /Added 2 of 2/);
  assert.equal(r.s.current.title, "Mine 1");
  await add("next", [song(3), song(4)]);
  assert.deepEqual(r.s.queue.map((t) => t.title), ["Mine 3", "Mine 4", "Mine 2"], "a long one of your own is fine");
  assert.equal((await add("add", [{ url: "C:\\x.mp3", title: "x" }, { url: "local:../x" }])).status, 400);
  assert.equal((await add("add", [song(5)], "nope")).status, 401);
  await h.say("/clear", OWNER, "RS");
  assert.equal(r.s.queue.length, 0);
  assert.equal(r.s.current.title, "Mine 1", "clearing keeps the song that plays");
  await h.say("/stop", OWNER, "RS");
  assert.match((await (await add("auto", [song(6)])).json()).reply, /plays by itself: 1 song,/);
  assert.ok(r.s.current.auto && r.s.auto.name === "Road trip");
});

test("the PC hears what comes next, and the clock stands still while a song is coming", async () => {
  const [r, h] = await room();
  await h.say("/p a"); await h.say("/p b");
  assert.equal(r.state().position, 0);
  assert.ok(r.state().stalled);
  const at = (position, stalled = false) => say(r, { type: "status", position, stalled, paused: false, playing: r.s.current.id });
  await at(0, true);
  assert.ok(!h.agent.some((m) => m.type === "next"), "not while this one is still coming");
  await at(10); await at(12);
  assert.deepEqual(h.agent.filter((m) => m.type === "next").map((m) => m.url), [r.s.queue[0].url], "told once");
  r.live.at -= 3000;
  assert.ok(r.state().position >= 15);
  await at(12, true); r.live.at -= 3000;
  assert.equal(r.state().position, 12, "a song that waits doesn't run ahead and jump back");
});

test("after the PC's line broke without a goodbye, songs and skips go down the new one", async () => {
  const [r, h] = await room();
  const line = (at, readyState = 1) => { const got = []; return { got, readyState, send: (m) => got.push(JSON.parse(m)), deserializeAttachment: () => ({ at }) }; };
  await h.say("/p a"); await h.say("/p b"); await h.say("/p c");
  const dead = line(1), fresh = line(2);
  h.lines = [dead, fresh, line(3, 2)];
  await r.onAgentConnected(fresh);
  assert.ok(fresh.got.some((m) => m.type === "play" && m.resume), "the song that plays goes on");
  await r.webSocketClose(dead);
  await h.ended();
  assert.equal(fresh.got.at(-1).track.title, r.s.current.title);
  await h.say("/skip", OWNER, "RS");
  assert.deepEqual([fresh.got.at(-1).type, dead.got.length], ["stop", 0]);
});

test("a song that got lost on the way is sent again, then left out, and skip always works", async () => {
  const [r, h] = await room();
  await h.say("/p a"); await h.say("/p b"); await h.say("/p c");
  const idle = () => { r.playedAt -= 9000; return say(r, { type: "status", position: 0, paused: false, playing: null }); };
  const [first, second] = [r.s.current.id, r.s.queue[0].id];
  h.agent.length = 0;
  await say(r, { type: "status", position: 0, paused: false, playing: null });
  assert.equal(h.agent.length, 0, "it may still be on its way");
  await idle();
  assert.deepEqual([h.agent.at(-1).type, h.agent.at(-1).track.id], ["play", first]);
  await idle();
  assert.equal(r.s.current.id, second);
  r.live.at -= 11_000;                                       // the PC says nothing about this song
  await h.say("/skip", OWNER, "RS");
  assert.match(r.s.current.title, /^c/);
  await h.say("/stop", OWNER, "RS"); r.playedAt -= 9000;
  await say(r, { type: "status", position: 9, paused: false, playing: "ghost" });
  assert.deepEqual(h.agent.at(-1), { type: "stop", id: "ghost" });
});

/** The PC's answer to the newest /pc question. */
async function pcSays(r, h, answer) {
  await new Promise((z) => setTimeout(z, 1));
  const ask = h.agent.findLast((m) => m.type === "own");
  await r.webSocketMessage({ send() {} }, JSON.stringify({ type: "search_result", id: ask.id, ...answer }));
  return ask;
}
const MINE = { url: "local:00112233445566aa", title: "Nora Vale - Desert Lights", duration: 201 };

test("/pc: the owner picks from the PC's songs and playlists, friends only when Grim says so", async () => {
  const [r, h] = await room();
  await h.say("/pc desert", OWNER, "RS");
  assert.match(h.last(), /Fetch files/);
  r.s.agentV = 5;
  let said = h.say("/pc desert", OWNER, "RS");
  assert.equal((await pcSays(r, h, { tracks: [MINE, { url: "https://evil", title: "x" }] })).q, "desert");
  await said;
  const buttons = h.sent().at(-1).reply_markup.inline_keyboard;
  assert.equal(buttons.length, 2);
  await h.tap(buttons[0][0].callback_data, 2, "Ali");
  assert.equal(r.s.current, null);
  assert.match(h.tg.at(-1)[1].text, /Only the owner/);
  await h.tap(buttons[0][0].callback_data, OWNER, "RS");
  assert.equal(r.s.current.url, MINE.url);

  await h.say("/pc desert");
  assert.match(h.last(), /Only the owner/);
  r.s.ownerChats = [];
  await h.say("/pc desert");
  assert.match(h.last(), /\/owner/);
  assert.match(await r.command("pc desert", "ps", { role: "admin", sure: false }), /Only the owner/);
  r.s.ownerChats = [OWNER];

  await h.http("/api/settings", "first-owner-token", { own: "all", files: "nonsense" });
  assert.deepEqual([r.s.own, r.s.files], ["all", "keep"]);
  said = h.say("/pc");
  await pcSays(r, h, { lists: [{ name: "Road trip", count: 5 }] });
  await said;
  said = h.tap(h.sent().at(-1).reply_markup.inline_keyboard[0][0].callback_data, 2, "Ali");
  assert.equal((await pcSays(r, h, { tracks: Array.from({ length: 5 }, () => MINE) })).list, "Road trip");
  await said;
  assert.equal(r.s.queue.length, 3);                                  // the limit per person
  await h.http("/api/settings", "first-owner-token", { own: "off" });
  await h.say("/pc x", OWNER, "RS");
  assert.match(h.last(), /turned off/);
});

test("/play can look on the PC first, for who may use it", async () => {
  const [r, h] = await room();
  r.s.agentV = 5;
  await h.http("/api/settings", "first-owner-token", { from: "pc", songs: "stream" });
  const said = h.say("/p desert", OWNER, "RS");
  await pcSays(r, h, { tracks: [MINE] });
  await said;
  assert.equal(r.s.current.url, MINE.url);
  assert.equal(h.agent.findLast((m) => m.type === "play").stream, true);
  await h.say("/p desert");
  assert.match(r.s.queue[0].url, /youtube/);
});

test("a song sent as a file: queued, fetched by the PC with its key, and the bot's token stays here", async () => {
  const [r, h] = await room();
  const file = (x = {}, extra = {}) => r.onMessage({ message_id: 3, chat: { id: GROUP, type: "group" }, from: { id: 2, first_name: "Ali" },
    audio: { file_id: "F".repeat(60), file_unique_id: "AgADabc_1", title: "Low Sun", performer: "Nora", duration: 180, file_size: 5e6, ...x }, ...extra });
  await file();
  assert.match(h.last(), /Fetch files/);
  r.s.agentV = 5;
  await file();
  assert.deepEqual([r.s.current.url, r.s.current.title, r.s.current.requested_by], ["tg:AgADabc_1", "Nora - Low Sun", "Ali"]);
  assert.equal(h.agent.findLast((m) => m.type === "play").keep, true);
  await file({ file_unique_id: "AgADabc_2" });
  assert.deepEqual(h.agent.at(-1), { type: "next", url: "tg:AgADabc_2", title: "Nora - Low Sun", keep: true });
  await file({ file_size: 30e6, file_unique_id: "AgADabc_3" });
  assert.match(h.last(), /20 MB/);
  const before = h.sent().length;
  for (let i = 4; i < 9; i++) await file({ file_unique_id: `AgADabc_${i}` }, { media_group_id: "g" });
  assert.equal(r.s.queue.length, 3);
  assert.equal(h.sent().length - before, 3);                          // two added, one "that's enough"
  r.s.files = "off";
  await file({ file_unique_id: "AgADabc_9" });
  assert.equal(h.sent().length - before, 3);
  r.s.files = "play"; r.s.queue = [];
  await r.onMessage({ message_id: 4, text: "/play", chat: { id: GROUP, type: "group" }, from: { id: 2, first_name: "Ali" }, reply_to_message: { document: { file_id: "D", file_unique_id: "AgADdoc", file_name: "my_song.mp3", mime_type: "audio/mpeg" } } });
  assert.equal(r.s.queue[0].title, "my song");

  const get = (key, id = "AgADabc_1") => r.fetch(new Request(`https://bot.example/agent/file?id=${id}`, { headers: { Authorization: `Bearer ${key}` } }));
  assert.equal((await get("wrong")).status, 401);
  globalThis.fetch = async (url) => (String(url).includes("/file/bot") ? new Response("ID3data") : new Response(JSON.stringify({ ok: true, result: { file_path: "music/1.mp3" } })));
  assert.equal(await (await get("k")).text(), "ID3data");
  assert.equal((await get("k", "unknown")).status, 404);
});

/** What Telegram gives the page about who opened it, signed like Telegram does. */
function signed(id, name = "Ali", { age = 0, token = "x" } = {}) {
  const p = { auth_date: String(Math.floor(Date.now() / 1000) - age), query_id: "AA", signature: "sig", user: JSON.stringify({ id, first_name: name }) };
  const text = Object.keys(p).sort().map((k) => `${k}=${p[k]}`).join("\n");
  return new URLSearchParams({ ...p, hash: createHmac("sha256", createHmac("sha256", "WebAppData").update(token).digest()).update(text).digest("hex") }).toString();
}
const page = (r, who, what, body = {}, raw) => r.fetch(new Request(`https://bot.example/api/app/${what}`, { method: "POST", headers: { "X-Telegram": who }, body: raw || JSON.stringify(body) }));

test("the music page lets in only who Telegram signed for and who is in the group", async () => {
  const [r] = await room({ pages: { getChatMember: { ok: true, result: { status: "left" } } } });
  assert.equal((await page(r, "", "state")).status, 401);
  assert.equal((await page(r, signed(2, "Ali", { token: "other" }), "state")).status, 401);
  assert.equal((await page(r, signed(2).replace("Ali", "RS"), "state")).status, 401);
  assert.equal((await page(r, signed(2, "Ali", { age: 90000 }), "state")).status, 401);
  assert.equal((await page(r, signed(2), "add", { url: "https://x/y", title: "t" })).status, 403);
  assert.equal(r.s.current, null);
  const [q] = await room({ pages: { getChatMember: { ok: true, result: { status: "member" } } } });
  const st = await (await page(q, signed(2), "state")).json();
  assert.deepEqual([st.me, st.owner, st.rules, st.volume], ["Ali", false, undefined, undefined]);
  const [o, h] = await room({ pages: { getChatMember: { ok: false, description: "not enough rights" } } });
  assert.equal((await page(o, signed(2), "state")).status, 403);      // Telegram doesn't say: only who has written in the group
  o.seen.clear();
  await h.say("/np");
  assert.equal((await page(o, signed(2), "state")).status, 200);
  assert.equal((await r.fetch(new Request("https://bot.example/app"))).headers.get("content-security-policy").includes("default-src 'none'"), true);
});

test("the music page: friends add, vote and remove their own; only the owner controls", async () => {
  const [r, h] = await room({ pages: { getChatMember: { ok: true, result: { status: "member" } } } });
  r.s.cooldown = 0;
  const ali = signed(2), rs = signed(OWNER, "RS"), omar = signed(3, "Omar");
  const go = async (who, what, body) => (await page(r, who, what, body)).json();
  const yt = (n) => ({ url: `https://www.youtube.com/watch?v=${n}`, title: `Song ${n}`, duration: 100 });
  await go(omar, "add", yt("o1"));
  for (const n of ["a1", "a2", "a3"]) await go(ali, "add", yt(n));
  let st = await go(ali, "add", yt("a4"));
  assert.match(st.say, /already have 3/);
  assert.equal(st.left, 0);
  for (const what of ["pause", "stop", "volume", "power", "set", "list", "lists", "first", "auto"]) assert.match((await go(ali, what, { on: false, v: 1, own: "all", id: st.queue[0].id })).say, /Only the owner/, what);
  assert.equal(r.s.own, "me");
  assert.match((await go(omar, "drop", { id: st.queue[0].id })).say, /your own/);
  assert.equal((await go(ali, "drop", { id: st.queue[0].id })).queue.length, 2);
  st = await go(ali, "skip");
  assert.deepEqual([st.votes, st.current.title], [{ have: 1, need: 2, mine: true }, "Song o1"]);
  await go(rs, "skip");
  await h.ended({ skipped: true });
  assert.equal(r.s.current.title, "Song a2");
  assert.match((await go(ali, "add", { url: MINE.url, title: "x" })).say, /Only the owner/);
  assert.match((await go(ali, "add", { url: "file:///etc/passwd", title: "x" })).say, /isn't a song/);
  st = await go(ali, "fav", { ...yt("a9"), on: true });
  assert.equal(st.favs.length, 1);
  assert.equal((await go(omar, "state")).favs.length, 0);
  st = await go(rs, "set", { own: "all", perUser: 5 });
  assert.deepEqual([st.rules.own, st.rules.perUser], ["all", 5]);
});

test("the music page: a song from a phone waits in pieces for the PC; the newest ten stay", async () => {
  const [r, h] = await room({ pages: { getChatMember: { ok: true, result: { status: "member" } } } });
  r.s.agentV = 5; r.s.perUser = 0;
  const ali = signed(2), song = new Uint8Array(2.5 * 1024 * 1024).fill(7);
  song.set([0x49, 0x44, 0x33]);
  assert.match((await (await page(r, ali, "file?name=x.mp3", 0, new Uint8Array([1, 2, 3, 4]))).json()).say, /isn't a song/);
  assert.match((await (await page(r, ali, "file?name=my_song.mp3", 0, song)).json()).say, /my song/);
  const id = r.s.current.url.slice(3);
  const got = new Uint8Array(await (await r.fetch(new Request(`https://bot.example/agent/file?id=${id}`, { headers: { Authorization: "Bearer k" } }))).arrayBuffer());
  assert.equal(Buffer.compare(Buffer.from(got), Buffer.from(song)), 0);
  for (let i = 0; i < 10; i++) { await page(r, ali, "file?name=s.mp3", 0, song.slice(0, 50)); r.ctx.storage.put(`sent:${r.s.queue.at(-1).url.slice(3)}`, { up: 1, at: Date.now() + 1000 + i }); }
  await r.tidySent();
  assert.equal([...h.store.keys()].filter((k) => k.startsWith(`up:${id}`)).length, 0);
  assert.equal([...h.store.keys()].filter((k) => k.startsWith("up:")).length, 10);
});

test("/music opens the page: at once in private, through a link in the group", async () => {
  const [r, h] = await room({ pages: { getMe: { ok: true, result: { username: "PartyBot", has_main_web_app: false } }, getChatMember: { ok: true, result: { status: "member" } } } });
  r.s.origin = "https://bot.example";
  await h.say("/music");
  const button = () => h.sent().at(-1).reply_markup.inline_keyboard[0][0];
  assert.equal(button().url, "https://t.me/PartyBot?start=music");
  await h.say("/start music", 2, "Ali", 2);                           // that link, in a private chat with the bot
  assert.equal(button().web_app.url, "https://bot.example/app");
  r.s.mainApp = true;
  await h.say("/music");
  assert.equal(button().url, "https://t.me/PartyBot?startapp=music");
});

test("a group with topics: answers where it was asked, and elsewhere when that topic is gone", async () => {
  const [r, h] = await room();
  const say = (text, topic) => r.onMessage({ message_id: 1, text, chat: { id: GROUP, type: "supergroup" }, from: { id: OWNER, first_name: "RS" }, ...(topic ? { is_topic_message: true, message_thread_id: topic } : {}) });
  await say("/help", 44);
  assert.equal(h.sent().at(-1).message_thread_id, 44);
  await (await h.make()).send(GROUP, "later");                        // kept when the Worker starts again
  assert.equal(h.sent().at(-1).message_thread_id, 44);
  await say("/help");
  assert.equal(h.sent().at(-1).message_thread_id, undefined);
  await say("/help", 45);
  const fine = globalThis.fetch;
  globalThis.fetch = async (u, o) => (JSON.parse(o.body).message_thread_id ? Response.json({ ok: false, description: "Bad Request: message thread not found" }) : fine(u, o));
  await r.send(GROUP, "still here");
  assert.equal(h.last(), "still here");
  assert.equal(r.s.topics[GROUP], undefined);
});

test("a group that gets a new id stays enabled; one that isn't enabled says so", async () => {
  const NEW = -1009999999999;
  const [r, h] = await room();
  await r.onMessage({ message_id: 1, chat: { id: GROUP, type: "group" }, from: { id: 2 }, migrate_to_chat_id: NEW });
  assert.deepEqual(r.s.allowedChats, [NEW]);
  const [q, g] = await room();                                        // it happened before the bot knew about this
  q.s.username = "PartyBot";
  const fine = globalThis.fetch;
  globalThis.fetch = async (u, o) => (JSON.parse(o.body).chat_id === GROUP ? Response.json({ ok: false, description: "Bad Request: group chat was upgraded", parameters: { migrate_to_chat_id: NEW } }) : fine(u, o));
  await g.say("/music", 2, "Ali", NEW);
  assert.deepEqual(q.s.allowedChats, [NEW]);
  assert.match(g.last(), /Party music/);
  await g.say("/music", 2, "Ali", -1008888888888);
  assert.match(g.last(), /isn't enabled here/);
  await g.say("/claim", 2, "Ali", -1008888888888);                    // without the token: only the owner Telegram signed for
  assert.match(g.last(), /Wrong token/);
  await g.say("/claim", OWNER, "RS", -1008888888888);
  assert.match(g.last(), /enabled for/);
});

test("voting off: any friend skips at once, and two taps skip one song", async () => {
  const [r, h] = await room({ pages: { getChatMember: { ok: true, result: { status: "member" } } } });
  r.s.cooldown = 0;
  const go = async (who, what, body) => (await page(r, who, what, body)).json();
  const ali = signed(2), sara = signed(4, "Sara");
  for (const n of "abc") await h.say(`/p ${n}`, 3, "Omar");
  assert.equal((await go(signed(OWNER, "RS"), "set", { voteNeed: 0 })).rules.voteNeed, 0);
  const st = await go(ali, "state"), id = st.current.id;
  assert.equal(st.votes.need, 0);
  assert.match((await go(ali, "skip", { id })).say, /Skipped a/);
  await h.ended({ skipped: true });
  assert.match((await go(sara, "skip", { id })).say, /already over/);   // her page still showed the first song
  assert.equal(r.s.current.title, "b - Song");
  await h.say("/skip", 4, "Sara");
  assert.match(h.last(), /Skipped b/);
  await h.say("/limit 3 10 off", OWNER, "RS");
  assert.match(h.last(), /no voting/);
  assert.equal(r.s.voteNeed, 0);
});
