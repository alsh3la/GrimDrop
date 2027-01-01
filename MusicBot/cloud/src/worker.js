// PS Music Bot — Cloudflare side.
//
// One Durable Object ("main") is the bot's brain: queue, now playing, Telegram group(s), web panel.
// The PC runs a small agent (MusicBot/agent.py) that keeps a WebSocket open to /agent and only plays audio:
//   cloud → PC:  play {track} · stop · pause {value} · volume {value} · seek · search {id,q,n} · announce {text}
//                next {url, title, keep} (what probably plays next, or a file from Telegram, to get it ready)
//                own {id, q, list, n} (the songs on that PC; answered like a search)
//   PC → cloud:  status {position, paused, playing, stalled} · ended {id} · search_result {id, tracks|error}
//                command {id, text, from} (PS chat !commands) → reply {id, text}
//                GET /agent/file?id= (a song someone sent in Telegram; the bot's token stays here)
//                ready {wait, v} (the bot was just turned on; wait: Grim says when someone in the party can hear it)
// When the PC is off the bot still answers, keeps the queue, and starts playing as soon as the agent reconnects.
//
// Secrets: TELEGRAM_TOKEN, AGENT_KEY, PANEL_TOKEN, WEBHOOK_SECRET, YT_API_KEY (optional: search while the PC is off).

import { DurableObject } from "cloudflare:workers";
import PANEL from "../../panel.html";
import APP from "../../app.html";

const HELP =
  "🎵 <b>PS Music Bot</b>\n" +
  "/music — everything on one page, no commands needed\n" +
  "/play &lt;song or link&gt; — pick from 5 results\n" +
  "/p &lt;song&gt; — play the first result\n" +
  "/pc &lt;song&gt; — a song on the owner's PC · /pc — its playlists\n" +
  "📎 Or send a song as a file (up to 20 MB)\n" +
  "/playlist &lt;link&gt; — a whole YouTube / Spotify / SoundCloud playlist or album\n" +
  "/skip · /voteskip · /pause · /resume · /stop\n" +
  "/queue · /np · /vol &lt;0-130&gt; · /remove &lt;#&gt; · /jump &lt;# or name&gt;\n" +
  "/shuffle · /loop · /panel · /announce on|off\n" +
  "⭐ /fav [song] · /favs · /myfav · /unfav &lt;#&gt; · 🏆 /top · 🕘 /history\n" +
  "💾 Owner: /save &lt;name&gt; · /load &lt;name&gt; · /lists · /dellist &lt;name&gt;\n" +
  "🎶 Owner: /autoplay &lt;playlist link&gt; — plays it by itself · /autoplay on|off|shuffle|order\n" +
  "Owner: /radio on|off · /idle &lt;min|off&gt; · /autodelete &lt;sec|off&gt; · /limit &lt;songs&gt; &lt;sec&gt; &lt;votes&gt;\n" +
  "/request — bot off? ask the owner to start it";

/** Goes up with every change Grim needs to know about: Grim offers "Update" when the deployed one is older. */
const WORKER_VERSION = 8;

const json = (data, status = 200) =>
  new Response(JSON.stringify(data), { status, headers: { "content-type": "application/json; charset=utf-8", "cache-control": "no-store" } });
const esc = (s) => String(s ?? "").replace(/[&<>]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" })[c]);
/** A song on the owner's PC: Grim's made-up name for it. Only that PC knows the file. */
const isLocal = (url) => /^local:[0-9a-f]{16}$/.test(url);
/** Whether these first bytes are a song's (agent.py looks again). */
const isSound = (b) => { const t = String.fromCharCode(...b.slice(0, 12)); return /^(ID3|fLaC|OggS|RIFF....WAVE|....ftyp|0&\xb2u)/s.test(t) || b[0] === 0xff && (b[1] & 0xe0) === 0xe0; };
const CHUNK = 1024 * 1024, UPLOADS = 10;        // songs sent through the music page wait here until the PC has them
/** A song someone sent in Telegram. Its file is fetched by the PC, through /agent/file. */
const isSent = (url) => /^tg:[\w-]{4,64}$/.test(url);
const SENT_MAX = 20 * 1024 * 1024;              // what Telegram lets a bot download
const rid = () => crypto.randomUUID().slice(0, 8);
const fmt = (sec) => { sec = Math.max(0, Math.floor(sec || 0)); const m = Math.floor(sec / 60), s = String(sec % 60).padStart(2, "0"); return `${m}:${s}`; };
const label = (t) => (t.duration ? `${t.title} (${fmt(t.duration)})` : t.title);
const enc = (s) => new TextEncoder().encode(s);
const safeEq = (a, b) => typeof a === "string" && typeof b === "string" && a.length > 0 && a.length === b.length
  && crypto.subtle.timingSafeEqual(enc(a), enc(b));

export default {
  async fetch(request, env) {
    return env.ROOM.get(env.ROOM.idFromName("main")).fetch(request);
  },
};

function defaults() {
  return {
    queue: [], current: null, paused: false, volume: 70, loop: false,
    topics: {},                      // group with topics -> the topic where the bot was last used, where it speaks
    history: [], allowedChats: [], panels: {}, picks: {}, awaiting: {}, announce: false, username: "",
    profiles: [],                 // [{id, name, token}] — friends' own panel links (/?t=<token>)
    requests: [],                 // [{id, from, at}] — "please start the bot" while the PC is off (Grim on the PC shows them)
    ownerChats: [],               // Telegram private chats of the owner (/owner <token>): requests + Start/Stop buttons
    startRequested: 0,            // owner pressed Start in Telegram: Grim on the PC runs run.bat on its next poll
    maxQueue: 50, maxMinutes: 15,
    // anti-spam (owner is exempt): songs waiting per person, seconds between adds, votes to skip someone else's song (0: no voting, one tap skips)
    perUser: 3, cooldown: 10, voteNeed: 2, lastAdd: {}, votes: { id: "", voters: [] },
    idleMinutes: 20, lastActive: 0,  // nobody asked for a song for this long → turn the bot (and the emulator) off
    radio: false, radioSeen: [],     // queue empty → keep going with a related song
    auto: { on: false, url: "", name: "", shuffle: true },   // queue empty → keep going with the owner's playlist (its songs: this.list)
    own: "me", files: "keep",        // /pc: "me", "all" or "off" · songs sent as files: "keep", "play" or "off"
    from: "web",                     // /play: "web", or "pc" (a song on the PC first, for whoever may use /pc)
    songs: "download",               // songs from the internet: "download" first, or "stream"
    members: {},                     // Telegram id → when this person last wrote in the group (the music page lets them in)
    mainApp: false, origin: "",      // BotFather knows the music page, so a link in the group opens it · this Worker's address
    ownerName: "",
    agentV: 0,                       // what the PC's bot files can do (5: /pc and files from Telegram)
    left: null,                      // the related song that was cut when the party was over
    party: null,                     // Grim in a PlayStation party: does someone hear the bot? null: nobody tells (emulator)
    autoDelete: 120, deletes: [],    // group replies/commands deleted after N seconds (0 = keep)
    favs: {},                        // person → [{title, url, duration}]   (/fav, /myfav)
    lists: {},                       // playlist name → [tracks]             (/save, /load)
    stats: { songs: {}, people: {} }, // url → {title, n} · person → n       (/top)
    played: [],                      // last 30 played                         (/history)
    owner: null,                     // {token, base}: a new owner link made in Grim; void once PANEL_TOKEN itself changes
    alerts: {},                      // text → when it was last sent to the owner (no repeats within 10 min)
  };
}

export class Room extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    this.pending = new Map();     // search id → {resolve, reject, timer}
    this.live = { position: 0, at: 0, playing: null };
    ctx.blockConcurrencyWhile(async () => {
      this.s = { ...defaults(), ...((await ctx.storage.get("s")) || {}) };
      this.list = (await ctx.storage.get("auto")) || { tracks: [], order: [], at: 0 };   // apart from "s", which is saved all the time
    });
  }

  save() { return this.ctx.storage.put("s", this.s); }
  /** The PC's newest line. One that broke without a goodbye stays in the list for minutes, and what is sent there is lost. */
  agent() {
    const since = (ws) => ws.deserializeAttachment?.()?.at || 0;
    return this.ctx.getWebSockets("agent").filter((ws) => (ws.readyState ?? 1) === 1).sort((a, b) => since(b) - since(a))[0] || null;
  }
  online() { return !!this.agent(); }
  toAgent(msg) {
    const ws = this.agent();
    if (!ws) return false;
    try { ws.send(JSON.stringify(msg)); return true; } catch { return false; }
  }
  log(line) { this.s.history = [...this.s.history, line].slice(-50); }

  // ---------------------------------------------------------------- timers (one DO alarm: deletions + idle check)

  async ensureAlarm() {
    const times = this.s.deletes.map((d) => d.at);
    if (this.online() && this.s.idleMinutes > 0) times.push(Date.now() + 60 * 1000);
    if (!times.length) return;
    const at = Math.max(Date.now() + 1000, Math.min(...times));
    const cur = await this.ctx.storage.getAlarm();
    if (!cur || cur > at || cur < Date.now()) await this.ctx.storage.setAlarm(at);
  }

  async alarm() {
    const now = Date.now();
    const due = this.s.deletes.filter((d) => d.at <= now);
    this.s.deletes = this.s.deletes.filter((d) => d.at > now);
    for (const d of due) await this.tg("deleteMessage", { chat_id: d.c, message_id: d.m });
    await this.idleCheck(now);
    await this.save();
    await this.ctx.storage.deleteAlarm();
    await this.ensureAlarm();
  }

  /** Nothing a person asked for is playing or waiting, and nobody asked for anything for idleMinutes → off. */
  async idleCheck(now = Date.now()) {
    const s = this.s;
    if (!this.online() || !(s.idleMinutes > 0)) return false;
    const human = (t) => t && !t.radio;
    const busy = ((human(s.current) || s.party && s.current?.auto) && !s.paused) || s.queue.some(human);
    if (busy || now - (s.lastActive || now) < s.idleMinutes * 60 * 1000) return false;
    if (!this.toAgent({ type: "shutdown" })) return false;
    s.lastActive = now;
    this.log(`idle ${s.idleMinutes} min → off`);
    for (const chatId of s.ownerChats)
      await this.send(chatId, `💤 Nobody asked for a song for ${s.idleMinutes} min, so I turned the bot off.`, this.ownerButtons(false));
    return true;
  }

  /** Delete this group message after autoDelete seconds. */
  later(chatId, messageId) {
    if (!(this.s.autoDelete > 0) || !messageId || !(Number(chatId) < 0)) return;
    this.s.deletes.push({ c: Number(chatId), m: messageId, at: Date.now() + this.s.autoDelete * 1000 });
    if (this.s.deletes.length > 300) this.s.deletes = this.s.deletes.slice(-300);
  }
  async reply(chatId, text, replyTo, buttons = null) {
    const msg = await this.send(chatId, text, buttons, replyTo);
    this.later(chatId, msg?.message_id);
    return msg;
  }

  // ---------------------------------------------------------------- HTTP

  async fetch(request) {
    const url = new URL(request.url);
    const path = url.pathname;

    if (path === "/agent") {
      const key = (request.headers.get("Authorization") || "").replace(/^Bearer\s+/i, "");
      if (!safeEq(key, this.env.AGENT_KEY)) return new Response("Unauthorized", { status: 401 });
      if (request.headers.get("Upgrade") !== "websocket") return new Response("WebSocket expected", { status: 426 });
      for (const old of this.ctx.getWebSockets("agent")) { try { old.close(4000, "replaced"); } catch {} }
      const pair = new WebSocketPair();
      this.ctx.acceptWebSocket(pair[1], ["agent"]);
      pair[1].serializeAttachment({ at: Math.max(Date.now(), (this.lineAt || 0) + 1) });
      this.lineAt = Date.now();
      setTimeout(() => this.onAgentConnected(pair[1]).catch((e) => console.log("agent hello", e)), 50);
      return new Response(null, { status: 101, webSocket: pair[0] });
    }

    if (path === "/agent/file") {
      const key = (request.headers.get("Authorization") || "").replace(/^Bearer\s+/i, "");
      if (!safeEq(key, this.env.AGENT_KEY)) return new Response("Unauthorized", { status: 401 });
      const sent = await this.ctx.storage.get(`sent:${url.searchParams.get("id")}`);
      if (sent?.up) {
        let n = 0;
        return new Response(new ReadableStream({ pull: async (c) => {
          const part = n < sent.up && await this.ctx.storage.get(`up:${url.searchParams.get("id")}:${n++}`);
          part ? c.enqueue(new Uint8Array(part)) : c.close();
        } }), { headers: { "content-type": "application/octet-stream" } });
      }
      const file = sent && await this.tg("getFile", { file_id: sent.file });
      if (!file?.file_path) return new Response("Not found", { status: 404 });
      const r = await fetch(`https://api.telegram.org/file/bot${this.env.TELEGRAM_TOKEN}/${file.file_path}`);
      return r.ok ? new Response(r.body, { headers: { "content-type": "application/octet-stream" } }) : new Response("Not found", { status: 404 });
    }

    if (path === "/telegram" && request.method === "POST") {
      if (!safeEq(request.headers.get("X-Telegram-Bot-Api-Secret-Token") || "", this.env.WEBHOOK_SECRET || "-"))
        return new Response("Forbidden", { status: 403 });
      const update = await request.json().catch(() => null);
      this.s.origin = url.origin;
      if (update) {
        try { await this.onTelegram(update); } catch (e) { console.log("telegram", e.stack || e); }
      }
      return new Response("ok");
    }

    if (path === "/app") return new Response(APP, { headers: { "content-type": "text/html; charset=utf-8", "cache-control": "no-store", "referrer-policy": "no-referrer",
      "content-security-policy": "default-src 'none'; script-src 'unsafe-inline' https://telegram.org; style-src 'unsafe-inline' https://fonts.googleapis.com; font-src https://fonts.gstatic.com; img-src data: https://i.ytimg.com; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors https://web.telegram.org https://*.telegram.org" } });
    if (path.startsWith("/api/app/") && request.method === "POST") return this.appCall(path.slice(9), request, url);

    const token = url.searchParams.get("t") || request.headers.get("X-Token") || "";
    const me = this.actor(token);
    if (!me) return new Response("Missing or wrong token (?t=...)", { status: 401 });

    if (path === "/" || path === "/index.html")
      return new Response(PANEL, { headers: { "content-type": "text/html; charset=utf-8", "cache-control": "no-store" } });
    if (path === "/api/state") return json({
      ...this.state(), me: { name: me.name, role: me.role }, version: WORKER_VERSION,
      ...(me.role === "admin" ? {
        lists: Object.entries(this.s.lists).map(([name, tracks]) => ({ name, count: tracks.length })),
        rules: this.rules(), auto: { ...this.s.auto, count: this.list.tracks.length }, telegram: { owner: this.s.ownerChats.length > 0, groups: this.s.allowedChats.length },
      } : {}),
    });
    if (path === "/api/command" && request.method === "POST") {
      const body = await request.json().catch(() => ({}));
      const text = String(body.text || "").trim();
      if (!text) return json({ error: "Empty command" }, 400);
      const reply = await this.command(text, me.name, me);
      await this.save();
      return json({ reply });
    }
    if (path.startsWith("/api/profiles")) {
      if (me.role !== "admin") return json({ error: "Owner only" }, 403);
      const body = request.method === "POST" ? await request.json().catch(() => ({})) : {};
      const name = String(body.name || "").trim().slice(0, 24);
      if (path === "/api/profiles/add") {
        if (!name) return json({ error: "Name required" }, 400);
        if (this.s.profiles.length >= 20) return json({ error: "Too many profiles" }, 400);
        this.s.profiles.push({ id: rid(), name, token: crypto.randomUUID().replace(/-/g, "").slice(0, 20) });
      } else if (path === "/api/profiles/rename") {
        const p = this.s.profiles.find((p) => p.id === body.id);
        if (!p || !name) return json({ error: "Not found" }, 404);
        p.name = name;
      } else if (path === "/api/profiles/delete") {
        this.s.profiles = this.s.profiles.filter((p) => p.id !== body.id);
      } else if (path === "/api/profiles/relink") {          // new link (old one stops working)
        const p = this.s.profiles.find((p) => p.id === body.id);
        if (p) p.token = crypto.randomUUID().replace(/-/g, "").slice(0, 20);
      }
      await this.save();
      return json({ profiles: this.s.profiles.map((p) => ({ ...p, link: `${url.origin}/?t=${p.token}` })) });
    }
    if (path === "/api/request" && request.method === "POST") {
      return json({ reply: await this.command("request", me.name, me) });
    }
    if (me.role !== "admin" && path !== "/api/seek") return new Response("Owner only", { status: 403 });
    if (path === "/api/requests") {                     // polled by Grim on the PC (owner token)
      const start = !this.online() && Date.now() - this.s.startRequested < 3 * 60 * 1000;
      return json({ pending: this.s.requests, online: this.online(), start });
    }
    if (path === "/api/requests/ack" && request.method === "POST") {
      this.s.requests = [];
      this.s.startRequested = 0;
      await this.save();
      return json({ ok: true });
    }
    if (path === "/api/agent/stop" && request.method === "POST") {
      const ok = this.toAgent({ type: "shutdown" });
      return json({ ok, reply: ok ? "⏻ Stopping the bot on the PC…" : "The bot is already off." });
    }
    if (path === "/api/seek" && request.method === "POST") {
      if (me.role !== "admin") return json({ error: "Owner only" }, 403);
      const body = await request.json().catch(() => ({}));
      this.toAgent({ type: "seek", seconds: Number(body.seconds) || 0 });
      return json({ ok: true });
    }
    if (path === "/api/songs" && request.method === "POST") {           // Grim: songs on the PC, for the queue or to play by themselves
      const b = await request.json().catch(() => ({}));
      const songs = (Array.isArray(b.songs) ? b.songs : []).filter((t) => isLocal(t?.url)).slice(0, 200)
        .map((t) => ({ url: t.url, title: String(t.title || "?").slice(0, 200), duration: Math.max(0, Number(t.duration) || 0) }));
      if (!songs.length) return json({ error: "No songs" }, 400);
      let reply;
      if (b.how === "auto") { await this.useList(songs, "", String(b.name || "This PC").slice(0, 40)); reply = await this.autoplay(""); }
      else {
        let n = 0;
        try { for (const t of b.how === "next" ? songs.reverse() : songs) { await this.add({ ...t, requested_by: "Owner" }, b.how === "next"); n++; } }
        catch (e) { if (!n) reply = `⚠ ${e.message}`; }
        reply ||= n === 1 ? `♪ Added ${songs[0].title}` : `📃 Added ${n} of ${songs.length} songs${n < songs.length ? " (queue full)" : ""}.`;
        await this.refreshPanels();
      }
      await this.save();
      return json({ reply });
    }
    if (path === "/api/party" && request.method === "POST") {           // Grim, in the party: someone hears the bot, or nobody does
      const b = await request.json().catch(() => ({}));
      this.toldAt = Date.now();
      await this.partyHears(b.here === true);
      await this.save();
      await this.ensureAlarm();
      return json({ ok: true });
    }
    if (path === "/api/settings" && request.method === "POST") {
      const b = await request.json().catch(() => ({})), s = this.s;
      const num = (k, lo, hi) => { const v = Number(b[k]); if (b[k] !== undefined && Number.isFinite(v)) s[k] = Math.max(lo, Math.min(hi, Math.round(v))); };
      num("perUser", 0, 50); num("cooldown", 0, 600); num("voteNeed", 0, 20); num("idleMinutes", 0, 720);
      if (b.autoDelete !== undefined) { num("autoDelete", 0, 3600); if (s.autoDelete) s.autoDelete = Math.max(15, s.autoDelete); }
      for (const k of ["radio", "announce"]) if (typeof b[k] === "boolean") s[k] = b[k];
      if (["me", "all", "off"].includes(b.own)) s.own = b.own;
      if (["keep", "play", "off"].includes(b.files)) s.files = b.files;
      if (["web", "pc"].includes(b.from)) s.from = b.from;
      if (["download", "stream"].includes(b.songs)) s.songs = b.songs;
      await this.save();
      await this.ensureAlarm();
      return json({ rules: this.rules() });
    }
    if (path === "/api/owner/rotate" && request.method === "POST") {   // Grim makes the new token and saves it on the PC
      const b = await request.json().catch(() => ({}));
      if (!/^[A-Za-z0-9_-]{24,64}$/.test(String(b.token || ""))) return json({ error: "Bad token" }, 400);
      this.s.owner = { token: b.token, base: this.env.PANEL_TOKEN };
      await this.save();
      this.log("new owner link");
      return json({ ok: true });
    }
    if (path === "/setup") return json(await this.setupTelegram(url.origin));
    return new Response("Not found", { status: 404 });
  }

  /** The owner's token: PANEL_TOKEN, or the newer one made in Grim ("New owner link"). */
  isOwner(token) {
    const o = this.s.owner;
    return safeEq(token, o && o.base === this.env.PANEL_TOKEN ? o.token : this.env.PANEL_TOKEN);
  }

  rules() {
    const { perUser, cooldown, voteNeed, idleMinutes, autoDelete, radio, announce, own, files, from, songs } = this.s;
    return { perUser, cooldown, voteNeed, idleMinutes, autoDelete, radio, announce, own, files, from, songs };
  }

  /** The owner, or one of the profiles. */
  actor(token) {
    if (this.isOwner(token)) return { role: "admin", name: "Owner" };
    const p = this.s.profiles.find((p) => safeEq(token, p.token));
    return p ? { role: "user", name: p.name, id: p.id } : null;
  }

  state() {
    const cur = this.s.current;
    let position = 0;
    const stalled = !!cur && (this.live.playing !== cur.id || !!this.live.stalled);      // no music yet, so the clock stands still too
    if (cur && this.live.playing === cur.id) {
      position = this.live.position + (this.s.paused || stalled ? 0 : (Date.now() - this.live.at) / 1000);
      if (cur.duration) position = Math.min(position, cur.duration);
    }
    const online = this.online();
    return {
      requests: this.s.requests,
      current: cur, position, stalled, queue: this.s.queue, paused: this.s.paused, volume: this.s.volume, loop: this.s.loop,
      device: "cloud", agent: { online },
      chat: { enabled: true, connected: online, error: online ? "" : "PC offline" },
      history: this.s.history.slice(-15),
    };
  }

  // ---------------------------------------------------------------- PC agent

  async onAgentConnected(ws) {
    this.log("PC online");
    this.s.startRequested = 0;
    this.s.lastActive = Date.now();
    for (const chatId of this.s.ownerChats) await this.send(chatId, "✅ The music bot is on.", this.ownerButtons(true));
    if (this.s.requests.length) {
      const who = [...new Set(this.s.requests.map((r) => r.from))].join(", ");
      this.s.requests = [];
      for (const chatId of this.s.allowedChats) await this.send(chatId, `🎵 The bot is on${who ? ` (asked by ${esc(who)})` : ""}. /play away!`);
    }
    try { ws.send(JSON.stringify({ type: "hello", volume: this.s.volume })); } catch {}
    if (this.s.current) this.playNow(true);                        // back after a drop: a PC that still plays it goes on
    else await this.next();
    await this.save();
    await this.ensureAlarm();
    await this.refreshPanels();
  }

  async webSocketMessage(ws, raw) {
    let m;
    try { m = JSON.parse(typeof raw === "string" ? raw : new TextDecoder().decode(raw)); } catch { return; }
    switch (m.type) {
      case "status":
        if (await this.lostTrack(m)) break;
        this.live = { position: Number(m.position) || 0, at: Date.now(), playing: m.playing || null, stalled: !!m.stalled };
        this.hint();
        if (typeof m.paused === "boolean") this.s.paused = m.paused;
        break;
      case "ended":
        if (this.s.current && m.id === this.s.current.id) {
          if (this.s.loop && !m.skipped && !m.failed) this.playNow();
          else {
            const prev = this.s.current;
            if (m.failed) this.log(`couldn't play ${prev.title}`);
            this.s.current = null;
            this.fails = m.failed ? (this.fails || 0) + 1 : 0;
            if (!this.s.queue.length) await this.keepGoing(prev);
            await this.next();
          }
          await this.save();
          await this.refreshPanels();
        }
        break;
      case "ready":
        this.fails = 0;
        this.s.agentV = Number(m.v) || 0;
        if (m.wait && this.s.party && Date.now() - (this.toldAt || 0) < 10000) break;      // Grim was faster
        this.s.party = m.wait ? false : null;
        if (m.wait) this.dropOwn();
        else await this.startOwn();
        await this.save();
        await this.refreshPanels();
        break;
      case "search_result": {
        const p = this.pending.get(m.id);
        if (p) {
          clearTimeout(p.timer);
          this.pending.delete(m.id);
          m.error ? p.reject(new Error(m.error)) : p.resolve(p.whole ? m : m.tracks || []);
        }
        break;
      }
      case "alert": {                                    // the PC's watchdog: something was fixed, or needs the owner
        const text = String(m.text || "").slice(0, 500), now = Date.now();
        if (!text || now - (this.s.alerts[text] || 0) < 10 * 60 * 1000) break;
        for (const k in this.s.alerts) if (now - this.s.alerts[k] > 10 * 60 * 1000) delete this.s.alerts[k];
        this.s.alerts[text] = now;
        this.log(text);
        for (const chatId of this.s.ownerChats) await this.send(chatId, `🛠 ${esc(text)}`, this.ownerButtons(this.online()));
        await this.save();
        break;
      }
      case "command": {
        const reply = await this.command(String(m.text || ""), String(m.from || "ps"), { role: "admin", sure: false });
        await this.save();
        try { ws.send(JSON.stringify({ type: "reply", id: m.id, text: reply })); } catch {}
        break;
      }
    }
  }

  async webSocketClose(ws) {
    const now = this.agent();
    if (now && now !== ws) return;                                 // an old line; the PC is on a newer one
    this.log("PC offline");
    for (const [, p] of this.pending) { clearTimeout(p.timer); p.reject(new Error("The PC went offline.")); }
    this.pending.clear();
    await this.save();
    await this.refreshPanels();
  }
  async webSocketError(ws) { return this.webSocketClose(ws); }

  // ---------------------------------------------------------------- queue

  async next() {
    if (this.s.current) return;
    const track = this.s.queue.shift();
    if (!track) return;
    this.s.current = track;
    this.s.paused = false;
    this.recordPlay(track);
    this.live = { position: 0, at: Date.now(), playing: track.id, stalled: true };
    if (this.playNow()) {
      await this.announce(track);
    }
  }

  /** Tells the PC what comes next, once the song that plays has everything it needs. */
  hint() {
    const s = this.s, l = this.list;
    if (!s.current || s.paused || this.live.stalled || this.live.position < 5) return;
    const t = s.queue[0] || (s.auto.on && s.party !== false ? l.tracks[l.order[l.at]] : null);
    const key = t && `${s.current.id} ${t.url}`;
    if (!t || key === this.hinted || s.maxMinutes && t.duration > s.maxMinutes * 60) return;
    this.hinted = key;
    this.getReady(t);
  }

  getReady(t) { return this.toAgent({ type: "next", url: t.url, title: t.title, keep: this.s.files === "keep" }); }

  playNow(resume = false) {
    this.playedAt = Date.now();
    return this.toAgent({ type: "play", track: this.s.current, volume: this.s.volume, resume, keep: this.s.files === "keep", stream: this.s.songs === "stream" });
  }

  /** The PC plays something else than it should, or nothing: a message got lost. Sends the song again, and the second time goes on. */
  async lostTrack(m) {
    const cur = this.s.current;
    if (m.playing === (cur?.id ?? null) || this.s.paused || Date.now() - (this.playedAt || 0) < 8000) return false;
    if (!cur) { if (m.playing) this.toAgent({ type: "stop", id: m.playing }); return true; }
    if (this.again !== cur.id) { this.again = cur.id; this.playNow(); }
    else { this.s.current = null; await this.next(); }
    await this.save();
    return true;
  }

  /** Ends the song. The PC answers "ended" and the queue goes on; one that isn't playing it can't answer. */
  async cut() {
    const cur = this.s.current;
    if (!cur) return;
    const playing = this.live.playing === cur.id && Date.now() - this.live.at < 10000;
    if (this.toAgent({ type: "stop", id: cur.id }) && playing) return;
    this.s.current = null;
    if (!this.s.queue.length) await this.keepGoing(cur);
    await this.next();
  }

  recordPlay(t) {
    const s = this.s;
    s.played = [...s.played, { title: t.title, url: t.url, duration: t.duration || 0, by: t.requested_by || "", radio: !!t.radio, at: Date.now() }].slice(-30);
    if (t.radio) return;
    const song = s.stats.songs[t.url] || { title: t.title, n: 0 };
    song.n++; song.title = t.title;
    s.stats.songs[t.url] = song;
    if (t.requested_by) s.stats.people[t.requested_by] = (s.stats.people[t.requested_by] || 0) + 1;
    const urls = Object.keys(s.stats.songs);
    if (urls.length > 500) {                            // keep the 400 most played
      const keep = new Set(urls.sort((a, b) => s.stats.songs[b].n - s.stats.songs[a].n).slice(0, 400));
      for (const u of urls) if (!keep.has(u)) delete s.stats.songs[u];
    }
  }

  plain(t) { return { title: t.title, url: t.url, duration: t.duration || 0 }; }

  /** Adds tracks for `name`, stopping at the per-person limit (owner: none). Returns how many went in. */
  async addMany(tracks, name, me) {
    let added = 0;
    for (const t of tracks) {
      if (me.role !== "admin") {
        const waiting = this.s.queue.filter((q) => q.requested_by === name && !q.radio).length;
        if (this.s.perUser > 0 && waiting >= this.s.perUser) break;
      }
      try { await this.add({ ...this.plain(t), requested_by: name }); added++; } catch { break; }
    }
    if (added) this.s.lastAdd[name] = Date.now();
    return added;
  }

  async add(track, front = false) {
    if (this.s.queue.length >= this.s.maxQueue) throw new Error(`The queue is full (${this.s.maxQueue}).`);
    const limit = this.s.maxMinutes * 60;
    if (limit && track.duration > limit && !isLocal(track.url)) throw new Error(`Too long (${Math.floor(track.duration / 60)} min). Limit: ${this.s.maxMinutes} min.`);
    track.id = rid();
    if (!track.radio) this.s.lastActive = Date.now();
    // a person's song beats the radio: drop radio songs waiting and cut the radio song that's playing
    if (!track.radio) {
      this.s.queue = this.s.queue.filter((t) => !t.radio);
      if (this.s.current?.radio && this.toAgent({ type: "stop", id: this.s.current.id })) {
        this.s.queue.unshift(track);
        return 1;
      }
    }
    const idle = !this.s.current;
    if (front) this.s.queue.unshift(track); else this.s.queue.push(track);
    const pos = idle ? 0 : (front ? 1 : this.s.queue.length);
    if (idle && this.online()) await this.next();
    return pos;
  }

  async search(q, n = 5, playlist = false) {
    q = playlist ? q.trim() : (await this.musicLink(q.trim())) || q.trim();
    if (this.online()) {
      const id = rid();
      const result = new Promise((resolve, reject) => {
        const timer = setTimeout(() => { this.pending.delete(id); reject(new Error("The PC didn't answer the search.")); }, playlist ? 60000 : 20000);
        this.pending.set(id, { resolve, reject, timer });
      });
      this.toAgent({ type: "search", id, q, n, playlist });
      return result;
    }
    if (/^https?:\/\//.test(q)) return [{ title: q, url: q, duration: 0 }];
    if (this.env.YT_API_KEY) {
      try { return await this.youtube(q, n); } catch (e) { console.log("api search", e.message); }
    }
    return this.youtubeWeb(q, n);
  }

  // ---------------------------------------------------------------- songs on the PC, and sent as files

  /** Why this person can't use the songs on the owner's PC, or "". */
  ownLimit(me) {
    const owner = me.sure ?? me.role === "admin";
    if (this.s.own === "off") return "🔒 The songs on the PC are turned off in Grim.";
    if (this.s.own !== "all" && !owner) return me.role === "admin" ? "🔒 Only the owner can use the songs on the PC. Is that you? Send /owner and your token to me in a private chat." : "🔒 Only the owner can use the songs on the PC.";
    if (!this.online()) return "🔌 The PC is offline, and its songs are only there.";
    return this.s.agentV < 5 ? "⚠ The owner has to press “Fetch files” in Grim first, then turn the bot off and on." : "";
  }

  /** {q}: songs that match · {}: the playlists · {list}: one playlist's songs. Only names leave the PC. */
  async askOwn(what) {
    const id = rid();
    const m = await new Promise((resolve, reject) => {
      const timer = setTimeout(() => { this.pending.delete(id); reject(new Error("The PC didn't answer.")); }, 15000);
      this.pending.set(id, { resolve, reject, timer, whole: true });
      if (!this.toAgent({ type: "own", id, ...what })) { clearTimeout(timer); this.pending.delete(id); reject(new Error("The PC is offline.")); }
    });
    return { lists: (m.lists || []).slice(0, 20), tracks: (m.tracks || []).filter((t) => isLocal(t.url)) };
  }

  /** What /play finds: on the PC first when Grim says so and this person may use it, else on the internet. */
  async find(q, n, me) {
    if (this.s.from === "pc" && !/^https?:\/\//i.test(q) && !this.ownLimit(me)) {
      const own = await this.askOwn({ q, n: Math.min(n, 3) }).then((r) => r.tracks, () => []);
      if (own.length >= n) return own;
      if (own.length) return [...own.map((t) => ({ ...t, own: true })), ...await this.search(q, n - own.length).catch(() => [])];
    }
    return this.search(q, n);
  }

  /** The song in this Telegram message: {file, url, title, duration, size}, or null. Voice messages are people talking. */
  sentSong(m) {
    const a = m?.audio || (m?.document && (/^audio\//.test(m.document.mime_type || "") || /\.(mp3|m4a|aac|flac|ogg|opus|wav|wma)$/i.test(m.document.file_name || "")) ? m.document : null);
    if (!a?.file_id || !isSent(`tg:${a.file_unique_id}`)) return null;
    const name = String(a.file_name || "").replace(/\.\w{2,4}$/, "").replace(/_/g, " ").trim();
    const title = a.title ? (a.performer ? `${a.performer} - ${a.title}` : a.title) : name || "Song from Telegram";
    return { file: a.file_id, url: `tg:${a.file_unique_id}`, title: title.slice(0, 120), duration: Number(a.duration) || 0, size: Number(a.file_size) || 0 };
  }

  async onSent(m, song, who, me) {
    const s = this.s, chatId = m.chat.id;
    if (s.files === "off") return;
    const told = m.media_group_id && m.media_group_id === this.toldGroup;      // ten songs at once: one "that's too many"
    let wait = s.agentV < 5 ? "⚠ The owner has to press “Fetch files” in Grim first, then turn the bot off and on." : this.limitCheck(who, me, false);
    if (!wait && song.size > SENT_MAX) wait = `📎 ${song.title} is too big. Telegram lets me fetch files up to 20 MB: send it as MP3, or try /play with its name.`;
    let text = wait;
    if (!wait) {
      const track = { url: song.url, title: song.title, duration: song.duration, requested_by: who };
      await this.ctx.storage.put(`sent:${song.url.slice(3)}`, { file: song.file, at: Date.now() });
      try {
        const pos = await this.add(track);
        s.lastAdd[who] = Date.now();
        if (pos) this.getReady(track);
        this.log(`telegram:${who}: file → ${track.title}`);
        text = (pos === 0 ? `▶ ${label(track)}` : `📎 Added #${pos}: ${label(track)}`) + (this.online() ? "" : "\n🔌 PC offline: plays when it's back.");
      } catch (e) { text = `⚠ ${e.message}`; }
      await this.tidySent();
    } else if (m.media_group_id) this.toldGroup = m.media_group_id;
    if (!(wait && told)) await this.reply(chatId, esc(text), m.message_id);
    await this.save();
    await this.refreshPanels();
    await this.ensureAlarm();
  }

  /** Remembers the newest 500 files, and holds the newest few that came through the music page. */
  async tidySent() {
    const all = [...await this.ctx.storage.list({ prefix: "sent:" })];
    for (const [k, v] of all.filter(([, v]) => v.up).sort((a, b) => b[1].at - a[1].at).slice(UPLOADS))
      await this.ctx.storage.delete([k, ...Array.from({ length: v.up }, (_, i) => `up:${k.slice(5)}:${i}`)]);
    if (all.length > 500) await this.ctx.storage.delete(all.sort((a, b) => a[1].at - b[1].at).slice(0, Math.min(100, all.length - 500)).map(([k]) => k));
  }

  async pickOwn(chatId, arg, replyTo, me) {
    const no = this.ownLimit(me);
    if (no) return this.reply(chatId, esc(no), replyTo);
    let r;
    try { r = await this.askOwn(arg ? { q: arg, n: 8 } : {}); } catch (e) { return this.reply(chatId, `⚠ ${esc(e.message)}`, replyTo); }
    const found = arg ? r.tracks.slice(0, 8) : r.lists;
    if (!found.length) return this.reply(chatId, arg ? `💻 No song on the PC matches “${esc(arg)}”. /play searches the internet.` : "💻 No playlists on the PC yet. /pc &lt;song&gt; searches its songs.", replyTo);
    const key = this.keepPicks(found);
    const buttons = found.map((t, i) => [{ text: arg ? `${i + 1}. ${label(t).slice(0, 60)}` : `📃 ${String(t.name).slice(0, 45)} (${t.count})`, callback_data: `${arg ? "pick" : "pcl"}:${key}:${i}` }]);
    buttons.push([{ text: "✖ Cancel", callback_data: `pick:${key}:x` }]);
    return this.reply(chatId, arg ? `💻 <b>${esc(arg)}</b> on the PC: pick one` : "💻 <b>Playlists on the PC</b> · tap one to add it, or /pc &lt;song&gt;", replyTo, buttons);
  }

  keepPicks(list) {
    const key = rid();
    this.s.picks[key] = list;
    const keys = Object.keys(this.s.picks);
    if (keys.length > 30) delete this.s.picks[keys[0]];
    return key;
  }

  // ---------------------------------------------------------------- playlists

  /** "list" (a whole playlist / album / set), "part" (a song link that sits in a playlist), or "". */
  playlistKind(q) {
    if (/open\.spotify\.com\/(?:intl-\w+\/)?(playlist|album)\//.test(q)) return "list";
    if (/soundcloud\.com\/[^\s/]+\/sets\//.test(q)) return "list";
    if (/(youtube\.com|youtu\.be)\/\S*[?&]list=/.test(q)) return /[?&]v=|youtu\.be\/[\w-]{11}/.test(q) ? "part" : "list";
    if (/youtube\.com\/playlist/.test(q)) return "list";
    return "";
  }

  async playlistTracks(url, n = 100) {
    url = (url.match(/https?:\/\/\S+/) || [url])[0];
    if (/open\.spotify\.com/.test(url)) return this.spotifyList(url, n);
    if (this.online()) return this.search(url, n, true);
    const list = (url.match(/[?&]list=([\w-]+)/) || [])[1];
    if (!list) throw new Error("Turn the PC on to open that playlist.");
    return this.youtubeList(list, n);
  }

  /** Spotify playlist/album: names from the public embed page; each song is found on YouTube when it plays. */
  async spotifyList(url, n) {
    const m = url.match(/open\.spotify\.com\/(?:intl-\w+\/)?(playlist|album)\/(\w+)/);
    const r = await fetch(`https://open.spotify.com/embed/${m[1]}/${m[2]}`, { headers: { "user-agent": "Mozilla/5.0", "accept-language": "en" } });
    const html = await r.text();
    const raw = (html.match(/<script id="__NEXT_DATA__" type="application\/json">([\s\S]*?)<\/script>/) || [])[1];
    if (!raw) throw new Error("Couldn't read that Spotify list (is it private?).");
    let list = null;
    const walk = (o) => {
      if (list || !o || typeof o !== "object") return;
      if (Array.isArray(o.trackList)) { list = o.trackList; return; }
      for (const k in o) walk(o[k]);
    };
    walk(JSON.parse(raw));
    if (!list?.length) throw new Error("That Spotify list is empty or private.");
    return list.slice(0, n).map((t) => {
      const artist = String(t.subtitle || "").split(",")[0].trim();
      const title = `${t.title}${artist ? ` – ${artist}` : ""}`;
      return { title, url: `ytdl://ytsearch1:${t.title} ${artist}`.trim(), duration: Math.round((t.duration || 0) / 1000) };
    });
  }

  /** YouTube playlist without the PC: the web "browse" endpoint (first ~100 songs, no key). */
  async youtubeList(listId, n) {
    const r = await fetch("https://www.youtube.com/youtubei/v1/browse?prettyPrint=false", {
      method: "POST",
      headers: { "content-type": "application/json", "user-agent": "Mozilla/5.0", "accept-language": "en" },
      body: JSON.stringify({ context: { client: { clientName: "WEB", clientVersion: "2.20250101.00.00", hl: "en", gl: "US" } }, browseId: `VL${listId}` }),
    });
    if (!r.ok) throw new Error(`YouTube ${r.status}`);
    const data = await r.json();
    const out = [];
    const walk = (o) => {
      if (!o || typeof o !== "object" || out.length >= n) return;
      const v = o.playlistVideoRenderer;
      if (v?.videoId) {
        out.push({ title: v.title?.runs?.map((x) => x.text).join("") || v.title?.simpleText || v.videoId,
          url: `https://www.youtube.com/watch?v=${v.videoId}`, duration: parseInt(v.lengthSeconds, 10) || 0 });
        return;
      }
      for (const k in o) walk(o[k]);
    };
    walk(data);
    if (!out.length) throw new Error("That playlist is empty or private.");
    return out;
  }

  /** Spotify / Apple Music link → "Song Artist", so YouTube can find it (yt-dlp can't play those links). */
  async musicLink(q) {
    const m = q.match(/https?:\/\/(open\.spotify\.com\/(?:intl-\w+\/)?track\/\w+|music\.apple\.com\/\S+)/);
    if (!m) return "";
    try {
      const r = await fetch(m[0].split("?")[0] + (m[0].includes("music.apple.com") && m[0].includes("?i=") ? "?" + m[0].split("?")[1] : ""),
        { headers: { "user-agent": "Mozilla/5.0 (compatible; Googlebot/2.1)", "accept-language": "en" } });
      const html = await r.text();
      const meta = (p) => (html.match(new RegExp(`<meta[^>]+property="${p}"[^>]+content="([^"]*)"`)) || [])[1] || "";
      const dec = (t) => t.replace(/&amp;/g, "&").replace(/&quot;/g, '"').replace(/&#x27;|&#39;/g, "'");
      let title = dec(meta("og:title"));
      const desc = dec(meta("og:description"));
      if (m[1].startsWith("open.spotify")) {
        const artist = desc.split(" · ")[0];            // "Artist · Album · Song · 2020"
        return title ? `${title} ${artist}`.trim() : "";
      }
      const t = dec((html.match(/<title>([^<]*)<\/title>/) || [])[1] || "");   // "Song by Artist on Apple Music"
      const am = t.match(/^(.*?) by (.*?) (?:on|-) Apple Music/);
      return am ? `${am[1]} ${am[2]}` : title;
    } catch (e) {
      console.log("musicLink", e.message);
      return "";
    }
  }

  // PC off and no API key: YouTube's own web search endpoint (what youtube.com calls). No key, no daily quota.
  async youtubeWeb(q, n) {
    const r = await fetch("https://www.youtube.com/youtubei/v1/search?prettyPrint=false", {
      method: "POST",
      headers: { "content-type": "application/json", "user-agent": "Mozilla/5.0", "accept-language": "en" },
      body: JSON.stringify({
        context: { client: { clientName: "WEB", clientVersion: "2.20250101.00.00", hl: "en", gl: "US" } },
        query: q, params: "EgIQAQ==",                    // videos only
      }),
    });
    if (!r.ok) throw new Error(`YouTube search failed (${r.status}). Try again or turn the PC on.`);
    const data = await r.json();
    const found = [];
    const walk = (o) => {
      if (!o || typeof o !== "object" || found.length >= n) return;
      if (o.videoRenderer?.videoId) {
        const v = o.videoRenderer;
        const len = v.lengthText?.simpleText || "";          // "3:45" or "1:02:03"; empty for live
        const duration = len ? len.split(":").reduce((acc, x) => acc * 60 + (parseInt(x, 10) || 0), 0) : 0;
        const title = v.title?.runs?.map((x) => x.text).join("") || v.title?.simpleText || q;
        found.push({ title, url: `https://www.youtube.com/watch?v=${v.videoId}`, duration });
        return;
      }
      for (const k in o) walk(o[k]);
    };
    walk(data);
    if (!found.length) throw new Error(`Nothing found for “${q}”.`);
    return found;
  }

  // ---------------------------------------------------------------- the owner's playlist, by itself

  /** The queue is empty: the owner's playlist goes on, or related songs. Nothing while nobody in the party hears it. */
  async keepGoing(prev) {
    const s = this.s;
    if (s.party === false || this.fails >= 5) return;              // five failures in a row: YouTube or the internet is down
    if (s.auto.on && await this.autoFill()) return;
    if (s.radio) await this.radioFill(prev);
  }

  /** Starts the owner's playlist when nothing else plays or waits. */
  async startOwn() {
    if (!this.online() || this.s.party === false || this.s.current) return;
    const s = this.s, left = s.left;
    s.left = null;
    if (!s.queue.length && !(s.auto.on && await this.autoFill()) && left && s.radio) await this.radioFill(left);
    await this.next();
  }

  /** Takes away what the bot chose itself. The playlist goes on with the same song later. */
  dropOwn() {
    const s = this.s, cur = s.current;
    s.queue = s.queue.filter((t) => !t.radio);
    if (!cur?.radio) return;
    if (!cur.auto) s.left = this.plain(cur);                       // related songs go on from here
    else if (this.list.at > 0) this.list.at--;
    s.current = null;
    this.toAgent({ type: "stop", id: cur.id });
  }

  async partyHears(here) {
    const s = this.s;
    if (s.party === here) return;
    s.party = here;
    s.lastActive = Date.now();                                     // the auto-off counts from when the party was over
    this.fails = 0;
    if (here) await this.startOwn(); else this.dropOwn();
    await this.refreshPanels();
  }

  async autoFill() {
    const l = this.list, limit = this.s.maxMinutes * 60;
    if (!l.tracks.length) return false;
    for (let tries = 0; tries < l.tracks.length; tries++) {
      if (l.at >= l.order.length) {                                // once through: again, with what was added to it since
        this.arrange();
        this.freshen();
      }
      const t = l.tracks[l.order[l.at++]];
      if (!t || limit && t.duration > limit && !isLocal(t.url)) continue;
      await this.ctx.storage.put("auto", l);
      await this.add({ ...this.plain(t), requested_by: "🎶 Playlist", radio: true, auto: true });
      return true;
    }
    return false;
  }

  arrange() {
    const l = this.list, last = l.order[l.order.length - 1];
    l.at = 0;
    l.order = l.tracks.map((_, i) => i);
    if (!this.s.auto.shuffle) return;
    for (let i = l.order.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [l.order[i], l.order[j]] = [l.order[j], l.order[i]]; }
    if (l.order.length > 1 && l.order[0] === last) l.order.push(l.order.shift());      // not the same song twice in a row
  }

  /** The songs of a link, read here where possible: the PC has less to do. */
  async autoTracks(url) {
    const list = /youtu/.test(url) && (url.match(/[?&]list=([\w-]+)/) || [])[1];
    let some = [];
    if (list) try { some = await this.youtubeList(list, 200); } catch (e) { console.log("auto list", e.message); }
    if (some.length && (some.length < 100 || !this.online())) return some;            // YouTube's page stops at 100
    try { return await this.playlistTracks(url, 200); } catch (e) { if (some.length) return some; throw e; }
  }

  /** Reads the playlist again in the background. What plays isn't touched. */
  freshen() {
    const { url } = this.s.auto;
    if (!/^https?:/.test(url)) return;
    this.autoTracks(url).then(async (tracks) => {
      const l = this.list;
      tracks = tracks.map((t) => this.plain(t));
      if (this.s.auto.url !== url || !tracks.length || JSON.stringify(tracks) === JSON.stringify(l.tracks)) return;
      const played = new Set(l.order.slice(0, l.at).map((i) => l.tracks[i]?.url));
      l.tracks = tracks;
      this.arrange();
      l.order = l.order.filter((i) => !played.has(tracks[i].url));
      await this.ctx.storage.put("auto", l);
    }).catch((e) => console.log("auto list", e.message));
  }

  async useList(tracks, url, name) {
    const s = this.s;
    if (s.current?.auto) this.dropOwn();
    this.list = { tracks, order: [], at: 0 };
    this.arrange();
    s.auto = { ...s.auto, on: true, url, name };
    await this.ctx.storage.put("auto", this.list);
    this.fails = 0;
    await this.startOwn();
  }

  /** /autoplay <link, or the name of a /save list> · on · off · shuffle · order */
  async autoplay(arg) {
    const s = this.s, a = s.auto, word = arg.toLowerCase();
    if (word === "shuffle" || word === "order") {
      a.shuffle = word === "shuffle";
      this.arrange();
      await this.ctx.storage.put("auto", this.list);
    } else if (word === "off") {
      a.on = false;
      if (s.current?.auto) { this.dropOwn(); await this.next(); }
    } else if (arg && word !== "on") {
      const link = (arg.match(/https?:\/\/\S+/) || [])[0];
      if (link && !this.playlistKind(link)) return "🎶 That isn't a playlist link. YouTube, Spotify and SoundCloud playlists work.";
      if (!link && !s.lists[word]) return `🎶 No “${arg}”. Send a playlist link, or the name of a list you saved with /save.`;
      const tracks = (link ? await this.autoTracks(link) : s.lists[word]).map((t) => this.plain(t));
      if (!tracks.length) return "🎶 Nothing playable in that playlist.";
      await this.useList(tracks, link || word, link ? "" : word);
    } else if (word === "on") {
      if (!this.list.tracks.length) return "🎶 No playlist yet: /autoplay <link>";
      a.on = true;
      this.fails = 0;
      await this.startOwn();
    }
    const n = this.list.tracks.length;
    if (!n) return "🎶 No playlist yet: /autoplay <link>";
    return s.auto.on ? `🎶 Your playlist plays by itself: ${n} ${n === 1 ? "song" : "songs"}, ${s.auto.shuffle ? "shuffled" : "in order"}. A requested song always comes first.`
      : `🎶 Your playlist (${n} songs) is off. /autoplay on`;
  }

  // ---------------------------------------------------------------- radio

  async radioFill(prev) {
    if (!prev) return;
    const s = this.s;
    const vid = (u) => (String(u || "").match(/(?:v=|youtu\.be\/|shorts\/)([\w-]{11})/) || [])[1] || "";
    const seen = new Set([...s.radioSeen, vid(prev.url)]);
    let picks = [];
    try { picks = await this.related(vid(prev.url)); } catch (e) { console.log("related", e.message); }
    if (!picks.length) {
      const artist = prev.title.split(/ [-–|] /)[0];
      try { picks = await this.search(`${artist} songs`, 8); } catch {}
    }
    const limit = s.maxMinutes * 60;
    const t = picks.find((p) => !seen.has(vid(p.url)) && !(limit && p.duration > limit) && !(p.duration && p.duration < 60));
    if (!t) return;
    s.radioSeen = [...s.radioSeen, vid(t.url)].slice(-40);
    await this.add({ ...t, requested_by: "📻 Radio", radio: true });
  }

  /** YouTube's "up next" list for a video (same keyless web endpoint as the search). */
  async related(videoId) {
    if (!videoId) return [];
    const r = await fetch("https://www.youtube.com/youtubei/v1/next?prettyPrint=false", {
      method: "POST",
      headers: { "content-type": "application/json", "user-agent": "Mozilla/5.0", "accept-language": "en" },
      body: JSON.stringify({ context: { client: { clientName: "WEB", clientVersion: "2.20250101.00.00", hl: "en", gl: "US" } }, videoId }),
    });
    if (!r.ok) throw new Error(`YouTube ${r.status}`);
    const data = await r.json();
    const out = [];
    const secs = (txt) => (txt ? txt.split(":").reduce((a, x) => a * 60 + (parseInt(x, 10) || 0), 0) : 0);
    const walk = (o) => {
      if (!o || typeof o !== "object" || out.length >= 15) return;
      const c = o.compactVideoRenderer;
      if (c?.videoId) {
        out.push({ title: c.title?.simpleText || c.title?.runs?.map((x) => x.text).join("") || "",
          url: `https://www.youtube.com/watch?v=${c.videoId}`, duration: secs(c.lengthText?.simpleText) });
        return;
      }
      const l = o.lockupViewModel;
      if (l?.contentId && /VIDEO/.test(l.contentType || "")) {
        const title = l.metadata?.lockupMetadataViewModel?.title?.content || "";
        let duration = 0;
        JSON.stringify(l).replace(/"text":"(\d{1,2}:\d{2}(?::\d{2})?)"/, (_, t) => { duration = secs(t); return ""; });
        out.push({ title, url: `https://www.youtube.com/watch?v=${l.contentId}`, duration });
        return;
      }
      for (const k in o) walk(o[k]);
    };
    walk(data);
    return out.filter((t) => t.title && !/\b(live|full album|1 hour|10 hours)\b/i.test(t.title));
  }

  async youtube(q, n) {
    const u = new URL("https://www.googleapis.com/youtube/v3/search");
    u.search = new URLSearchParams({ part: "snippet", type: "video", maxResults: String(n), q, key: this.env.YT_API_KEY });
    const r = await fetch(u);
    if (!r.ok) throw new Error(`YouTube search failed (${r.status}).`);
    const data = await r.json();
    const tracks = (data.items || []).map((it) => ({
      title: it.snippet.title.replace(/&amp;/g, "&").replace(/&quot;/g, '"').replace(/&#39;/g, "'"),
      url: `https://www.youtube.com/watch?v=${it.id.videoId}`, duration: 0,
    }));
    if (!tracks.length) throw new Error(`Nothing found for “${q}”.`);
    return tracks;
  }

  // ---------------------------------------------------------------- commands (panel, PS chat, Telegram)

  async command(text, source, me = { role: "admin" }) {
    let body = text.trim();
    if (body.startsWith("!") || body.startsWith("/")) body = body.slice(1);
    const sp = body.indexOf(" ");
    const name = (sp < 0 ? body : body.slice(0, sp)).toLowerCase();
    const arg = sp < 0 ? "" : body.slice(sp + 1).trim();
    let reply;
    try { reply = await this.run(name, arg, source, me); }
    catch (e) { reply = `⚠ ${e.message}`; }
    if (reply !== "") this.log(`${source}: ${text} → ${reply}`);
    await this.refreshPanels();
    return reply;
  }

  async run(name, arg, who, me = { role: "admin" }) {
    const s = this.s;
    // Profiles (friends' links) can add songs (always to the end of the queue), see the queue, remove their own
    // songs and skip a song they asked for. Everything else is the owner's.
    if (me.role === "user") {
      if (name === "playnext" || name === "pn") name = "play";        // friends always queue at the end
      const allowed = ["jump", "playnow", "j", "playlist", "pl", "fav", "unfav", "favs", "myfav", "top", "history", "hist", "lists",
        "pc", "play", "p", "add", "skip", "s", "next", "voteskip", "vs", "remove", "rm", "np", "now", "queue", "q", "help", "h", "request", "start", "wake"];
      if (!allowed.includes(name)) return "🔒 Only the owner can do that.";
      if (["remove", "rm"].includes(name)) {
        const t = s.queue[parseInt(arg, 10) - 1];
        if (t && t.requested_by !== me.name) return "🔒 You can only remove your own songs.";
      }
    }
    if (me.role !== "admin" && ["stop", "leave", "clear", "save", "load", "dellist"].includes(name)) return "🔒 Only the owner can do that.";
    const mine = (t) => t && t.requested_by === (me.name || who.replace(/^telegram:/, ""));
    // someone else's song (not the radio's): a vote, not a skip
    if (me.role !== "admin" && ["skip", "s", "next"].includes(name) && s.current && !mine(s.current) && !s.current.radio) name = "voteskip";
    const offline = this.online() ? "" : "\n🔌 PC offline: the queue is saved and plays when it's back.";
    switch (name) {
      case "request": case "start": case "wake": {
        if (this.online()) return "🎵 The bot is already on.";
        const from = who.replace(/^telegram:/, "");
        const recent = s.requests.find((r) => r.from === from && Date.now() - r.at < 10 * 60 * 1000);
        if (!recent) {
          s.requests.push({ id: rid(), from, at: Date.now() });
          for (const chatId of s.ownerChats)
            await this.send(chatId, `🎵 <b>${esc(from)}</b> wants music. The bot is off.`, this.ownerButtons(false));
        }
        s.requests = s.requests.slice(-20);
        return "📨 Asked the owner to start the bot. Your songs can wait in the queue meanwhile.";
      }
      case "voteskip": case "vs": {
        const t = s.current;
        if (!t) return "♪ Nothing is playing.";
        if (s.votes.id !== t.id) s.votes = { id: t.id, voters: [] };
        const voter = me.name || who.replace(/^telegram:/, "");
        if (!s.votes.voters.includes(voter)) s.votes.voters.push(voter);
        const have = s.votes.voters.length, need = Math.max(1, s.voteNeed);
        if (have < need && !mine(t) && me.role !== "admin") return `🗳 Skip vote ${have}/${need}: ${t.title}`;
        s.votes = { id: "", voters: [] };
        await this.cut();
        return `⏭ Skipped ${t.title}`;
      }
      case "jump": case "playnow": case "j": {
        if (!s.queue.length) return "♪ The queue is empty.";
        const num = parseInt(arg, 10);
        let i = num >= 1 && num <= s.queue.length ? num - 1 : -1;
        if (i < 0 && arg) {
          const words = arg.toLowerCase().split(/\s+/).filter(Boolean);
          i = s.queue.findIndex((t) => words.every((w) => t.title.toLowerCase().includes(w)));
        }
        if (i < 0) return `♪ Not in the queue: ${arg || "(give a number or part of the name)"}`;
        const t = s.queue[i];
        if (me.role !== "admin") {
          if (!mine(t)) return "🔒 You can only jump to your own song.";
          if (s.current && !mine(s.current) && !s.current.radio) return "🔒 Someone else's song is playing: wait for it, or /voteskip.";
        }
        s.queue.splice(i, 1);
        s.queue.unshift(t);
        s.votes = { id: "", voters: [] };
        if (s.current) await this.cut();
        else if (this.online()) await this.next();
        return `⏩ Playing now: ${t.title}`;
      }
      case "playlist": case "pl": {
        if (!arg) return "📃 Usage: /playlist <YouTube, Spotify or SoundCloud playlist link>";
        const requester = me.name && me.role !== "admin" ? me.name : who.replace(/^telegram:/, "");
        const wait = this.limitCheck(requester, me);
        if (wait) return wait;
        const limitMin = s.maxMinutes * 60;
        const tracks = (await this.playlistTracks(arg, 100)).filter((t) => !(limitMin && t.duration > limitMin));
        if (!tracks.length) return "📃 Nothing playable in that playlist.";
        const n = await this.addMany(tracks, requester, me);
        if (!n) return `🚦 ${requester}, your queue spots are full.`;
        return `📃 Added ${n} of ${tracks.length} songs${n < tracks.length ? (me.role === "admin" ? " (queue full)" : " (limit per person)") : ""}.${offline}`;
      }
      case "play": case "p": case "add": case "playnext": case "pn": {
        if (!arg) return "♪ Usage: !play <song or link>";
        if (this.playlistKind(arg) === "list") return this.run("playlist", arg, who, me);
        const requester = me.name && me.role !== "admin" ? me.name : who.replace(/^telegram:/, "");
        const wait = this.limitCheck(requester, me);
        if (wait) return wait;
        const [track] = await this.find(arg, 1, me);
        track.requested_by = requester;
        const pos = await this.add(track, name === "playnext" || name === "pn");
        s.lastAdd[requester] = Date.now();
        const hint = this.playlistKind(arg) === "part" ? "\n📃 That link is in a playlist: /playlist <link> adds all of it." : "";
        if (pos === 0 && this.online() && this.s.announce && !hint) return "";   // the announcement says it
        return (pos === 0 ? `▶ Playing: ${label(track)}` : `♪ Added #${pos}: ${label(track)}`) + offline + hint;
      }
      case "pc": {                                       // the panel and the PlayStation chat: the best match
        const no = this.ownLimit(me);
        if (no) return no;
        if (!arg) return "💻 Usage: /pc <song on the PC>";
        const requester = me.name && me.role !== "admin" ? me.name : who.replace(/^telegram:/, "");
        const wait = this.limitCheck(requester, me);
        if (wait) return wait;
        const [track] = (await this.askOwn({ q: arg, n: 1 })).tracks;
        if (!track) return `💻 No song on the PC matches “${arg}”.`;
        const pos = await this.add({ ...this.plain(track), requested_by: requester });
        s.lastAdd[requester] = Date.now();
        return pos === 0 ? `▶ Playing: ${label(track)}` : `♪ Added #${pos}: ${label(track)}`;
      }
      case "skip": case "s": case "next": {
        const t = s.current;
        if (!t) return "♪ Nothing is playing.";
        s.votes = { id: "", voters: [] };
        await this.cut();
        return `⏭ Skipped ${t.title}`;
      }
      case "pause": s.paused = true; this.toAgent({ type: "pause", value: true }); return "⏸ Paused";
      case "resume": case "unpause": s.paused = false; this.toAgent({ type: "pause", value: false }); return "▶ Resumed";
      case "stop": case "leave":
        s.queue = []; s.loop = false;
        if (s.current) { this.toAgent({ type: "stop", id: s.current.id }); s.current = null; }
        return "⏹ Stopped and cleared the queue.";
      case "np": case "now": return s.current ? `▶ ${label(s.current)}` : "♪ Nothing is playing.";
      case "queue": case "q": {
        if (!s.queue.length) return s.current ? `▶ ${s.current.title} · queue empty` : "♪ The queue is empty.";
        const items = s.queue.slice(0, 8).map((t, i) => `${i + 1}. ${t.title.slice(0, 40)}`).join(" · ");
        return `♪ ${items}${s.queue.length > 8 ? ` (+${s.queue.length - 8})` : ""}`;
      }
      case "vol": case "volume": case "v": {
        if (!arg) return `🔊 ${s.volume}`;
        const v = Math.max(0, Math.min(130, parseInt(arg, 10) || 0));
        s.volume = v; this.toAgent({ type: "volume", value: v });
        return `🔊 ${v}`;
      }
      case "remove": case "rm": {
        const i = parseInt(arg, 10);
        if (!(i >= 1 && i <= s.queue.length)) return `⚠ No track #${arg} in the queue.`;
        const [t] = s.queue.splice(i - 1, 1);
        return `✖ Removed ${t.title}`;
      }
      case "shuffle":
        for (let i = s.queue.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [s.queue[i], s.queue[j]] = [s.queue[j], s.queue[i]]; }
        return "🔀 Shuffled";
      case "loop": s.loop = !s.loop; return s.loop ? "🔁 Loop on" : "➡ Loop off";
      case "clear": s.queue = []; return "♪ Queue cleared";
      case "fav": {
        const person = me.name || who.replace(/^telegram:/, "");
        let t = s.current;
        if (arg) [t] = await this.search(arg, 1);
        if (!t) return "♪ Nothing is playing. /fav <song> to save one.";
        const list = s.favs[person] || [];
        if (list.some((x) => x.url === t.url)) return `⭐ Already in your favourites: ${t.title}`;
        if (list.length >= 100) return "⭐ Your favourites are full (100). /unfav <#> first.";
        s.favs[person] = [...list, this.plain(t)];
        return `⭐ Saved for ${person}: ${t.title} (${s.favs[person].length})`;
      }
      case "favs": {
        const person = me.name || who.replace(/^telegram:/, "");
        const list = s.favs[person] || [];
        if (!list.length) return "⭐ No favourites yet. /fav while a song plays.";
        return `⭐ ${person}: ` + list.slice(0, 15).map((t, i) => `${i + 1}. ${t.title.slice(0, 40)}`).join(" · ")
          + (list.length > 15 ? ` (+${list.length - 15})` : "") + " · /myfav plays them";
      }
      case "unfav": {
        const person = me.name || who.replace(/^telegram:/, "");
        const list = s.favs[person] || [];
        const i = parseInt(arg, 10);
        if (!(i >= 1 && i <= list.length)) return "⭐ Usage: /unfav <#> (numbers from /favs)";
        const [t] = list.splice(i - 1, 1);
        s.favs[person] = list;
        return `✖ Removed from favourites: ${t.title}`;
      }
      case "myfav": {
        const person = me.name || who.replace(/^telegram:/, "");
        const list = [...(s.favs[person] || [])];
        if (!list.length) return "⭐ No favourites yet. /fav while a song plays.";
        for (let i = list.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [list[i], list[j]] = [list[j], list[i]]; }
        const n = await this.addMany(list, person, me);
        if (!n) return `🚦 ${person}, your queue spots are full. Try again when one has played.`;
        return `⭐ Added ${n} of your ${list.length} favourites${n < list.length ? " (limit per person)" : ""}.${offline}`;
      }
      case "save": {
        const key = arg.trim().toLowerCase().slice(0, 30);
        if (!key) return "💾 Usage: /save <name>";
        const tracks = [s.current, ...s.queue].filter((t) => t && !t.radio).map((t) => this.plain(t));
        if (!tracks.length) return "💾 Nothing playing or queued to save.";
        if (!s.lists[key] && Object.keys(s.lists).length >= 20) return "💾 20 playlists max. /dellist <name> first.";
        s.lists[key] = tracks.slice(0, 100);
        return `💾 Saved “${key}”: ${s.lists[key].length} songs. /load ${key} to play it.`;
      }
      case "load": {
        const key = arg.trim().toLowerCase();
        const list = s.lists[key];
        if (!list) return Object.keys(s.lists).length ? `💾 No “${key}”. Playlists: ${Object.keys(s.lists).join(", ")}` : "💾 No playlists yet. /save <name>";
        const n = await this.addMany(list, who.replace(/^telegram:/, "") || "Owner", me);
        return `💾 Added “${key}”: ${n} songs.${offline}`;
      }
      case "lists": {
        const keys = Object.keys(s.lists);
        return keys.length ? "💾 " + keys.map((k) => `${k} (${s.lists[k].length})`).join(" · ") : "💾 No playlists yet. /save <name>";
      }
      case "dellist": {
        const key = arg.trim().toLowerCase();
        if (!s.lists[key]) return `💾 No “${key}”.`;
        delete s.lists[key];
        return `✖ Deleted playlist “${key}”.`;
      }
      case "top": {
        const songs = Object.values(s.stats.songs).sort((a, b) => b.n - a.n).slice(0, 5);
        const people = Object.entries(s.stats.people).sort((a, b) => b[1] - a[1]).slice(0, 3);
        if (!songs.length) return "🏆 No stats yet.";
        return "🏆 Top songs: " + songs.map((t, i) => `${i + 1}. ${t.title.slice(0, 40)} ×${t.n}`).join(" · ")
          + (people.length ? "\n👥 Top requesters: " + people.map(([n, c]) => `${n} ${c}`).join(" · ") : "");
      }
      case "history": case "hist": {
        const list = s.played.slice(-10).reverse();
        if (!list.length) return "🕘 Nothing played yet.";
        return "🕘 " + list.map((t, i) => `${i + 1}. ${t.title.slice(0, 40)}${t.by ? ` (${t.by})` : ""}`).join(" · ");
      }
      case "radio":
        if (me.role !== "admin") return "🔒 Only the owner can do that.";
        if (arg === "on" || arg === "off") s.radio = arg === "on";
        return s.radio ? "📻 Radio on: when the queue ends, related songs keep playing." : "📻 Radio off.";
      case "autoplay": case "auto":
        if (me.role !== "admin") return "🔒 Only the owner can do that.";
        return this.autoplay(arg);
      case "help": case "h": case "commands":
        return "♪ Commands: !play <song or link> · !skip · !voteskip · !pause · !resume · !stop · !queue · !np · !vol <0-130> · !remove <#> · !shuffle · !loop · !help";
    }
    return "";
  }

  /** Anti-spam for everyone but the owner. Returns a message to send back, or "" if the song may be added. */
  limitCheck(name, me, pause = true) {
    if (me.role === "admin") return "";
    const s = this.s;
    const waiting = s.queue.filter((t) => t.requested_by === name && !t.radio).length;
    if (s.perUser > 0 && waiting >= s.perUser) return `🚦 ${name}, you already have ${waiting} songs waiting. Add more when one has played.`;
    const left = Math.ceil((s.cooldown * 1000 - (Date.now() - (s.lastAdd[name] || 0))) / 1000);
    if (pause && s.cooldown > 0 && left > 0) return `🚦 Wait ${left}s before adding another song.`;
    return "";
  }

  // ---------------------------------------------------------------- the music page in Telegram (app.html)

  /** Who opened the page. Telegram signs that with the bot's token. null: not from Telegram, or older than a day. */
  async appUser(data) {
    const p = new URLSearchParams(data), hash = p.get("hash") || "";
    p.delete("hash");
    const mac = async (key, text) => new Uint8Array(await crypto.subtle.sign("HMAC", await crypto.subtle.importKey("raw", key, { name: "HMAC", hash: "SHA-256" }, false, ["sign"]), enc(text)));
    const lines = [...p].map(([k, v]) => `${k}=${v}`).sort().join("\n");
    const right = [...await mac(await mac(enc("WebAppData"), this.env.TELEGRAM_TOKEN || "-"), lines)].map((b) => b.toString(16).padStart(2, "0")).join("");
    if (!this.env.TELEGRAM_TOKEN || !safeEq(hash, right) || Math.abs(Date.now() / 1000 - Number(p.get("auth_date"))) > 24 * 3600) return null;
    let user;
    try { user = JSON.parse(p.get("user")); } catch { return null; }
    return Number.isSafeInteger(user?.id) ? { id: user.id, name: String(user.first_name || "someone").slice(0, 64) } : null;
  }

  /** In one of the bot's groups. The signature alone only says that someone uses Telegram. */
  async isMember(id) {
    if (this.allowed(id)) return true;
    const known = (this.seen ||= new Map()).get(id);
    if (known && Date.now() - known.at < 10 * 60 * 1000) return known.yes;
    let yes = false;
    for (const chat_id of this.s.allowedChats.filter((c) => Number(c) < 0)) {
      const m = await this.tg("getChatMember", { chat_id, user_id: id });
      yes ||= m?.status ? ["creator", "administrator", "member"].includes(m.status) || m.status === "restricted" && !!m.is_member
        : !!this.s.members[id];                                       // Telegram only answers for sure when the bot is an admin
    }
    this.seen.set(id, { yes, at: Date.now() });
    return yes;
  }

  noteMember(chatId, id) {
    const m = this.s.members;
    if (!(Number(chatId) < 0) || !id || !this.s.allowedChats.includes(chatId)) return;
    delete m[id];
    m[id] = Date.now();
    const ids = Object.keys(m);
    if (ids.length > 300) for (const x of ids.sort((a, b) => m[a] - m[b]).slice(0, 50)) delete m[x];
  }

  async appCall(what, request, url) {
    const user = await this.appUser(request.headers.get("X-Telegram") || "");
    if (!user) return json({ error: "expired" }, 401);
    if (!await this.isMember(user.id)) return json({ error: "member" }, 403);
    const owner = this.s.ownerChats.includes(user.id), me = { role: owner ? "admin" : "user", name: user.name, sure: owner };
    if (owner) this.s.ownerName = user.name;
    let more = {};
    try {
      if (what === "file") more = await this.appFile(request, url, me);
      else {
        const b = await request.json().catch(() => ({}));
        more = await this.appDo(what, b && typeof b === "object" ? b : {}, me) || {};
      }
    } catch (e) { more = { say: e.message }; }
    if (what !== "state") { await this.save(); await this.refreshPanels(); await this.ensureAlarm(); }
    return json({ ...this.appState(me), ...more });
  }

  appState(me) {
    const s = this.s, st = this.state(), cur = s.current, owner = me.role === "admin", pc = !this.ownLimit(me);
    const show = (t) => ({ ...this.plain(t), id: t.id, by: t.radio || t.auto ? "" : t.requested_by || "", auto: !!(t.radio || t.auto) });
    const waiting = s.queue.filter((t) => t.requested_by === me.name && !t.radio).length;
    return {
      me: me.name, owner, ownerKnown: s.ownerChats.length > 0, ownerName: s.ownerName, on: this.online(), asked: s.requests.some((r) => r.from === me.name),
      current: cur && show(cur), position: st.position, stalled: st.stalled, paused: s.paused, queue: s.queue.map(show),
      votes: { have: s.votes.id === cur?.id ? s.votes.voters.length : 0, need: s.voteNeed, mine: s.votes.id === cur?.id && s.votes.voters.includes(me.name) },
      left: owner || !s.perUser ? null : Math.max(0, s.perUser - waiting), limit: s.perUser, files: s.files !== "off" && s.agentV >= 5,
      favs: (s.favs[me.name] || []).filter((t) => pc || !isLocal(t.url)),
      top: Object.entries(s.stats.songs).sort((a, b) => b[1].n - a[1].n).filter(([u]) => pc || !isLocal(u)).slice(0, 10).map(([u, t]) => ({ url: u, title: t.title, duration: 0 })),
      ...(owner ? { volume: s.volume, auto: { on: s.auto.on, count: this.list.tracks.length }, rules: this.rules() } : {}),
    };
  }

  /** What the page's buttons do. The same limits as the commands; what only the owner may do comes last. */
  async appDo(what, b, me) {
    const s = this.s, who = `telegram:${me.name}`, owner = me.role === "admin";
    const cmd = async (text) => ({ say: await this.command(text, who, me) });
    const track = () => {
      const url = String(b.url || "").slice(0, 500);
      if (!isLocal(url) && !isSent(url) && !/^(https?:\/\/\S+$|ytdl:\/\/ytsearch1:)/.test(url)) throw new Error("That isn't a song.");
      const no = isLocal(url) && this.ownLimit(me);
      if (no) throw new Error(no);
      return { url, title: String(b.title || "?").slice(0, 200), duration: Math.max(0, Number(b.duration) || 0) };
    };
    const at = () => { const i = s.queue.findIndex((t) => t.id === b.id); if (i < 0) throw new Error("Already played or removed."); return i; };
    switch (what) {
      case "state": return {};
      case "search": return this.appSearch(String(b.q || "").trim().slice(0, 300), me);
      case "add": {
        if (b.list) return cmd(`playlist ${String(b.url || "").slice(0, 500)}`);
        const t = track(), wait = this.limitCheck(me.name, me);
        if (wait) throw new Error(wait);
        const pos = await this.add({ ...t, requested_by: me.name });
        s.lastAdd[me.name] = Date.now();
        if (pos && isSent(t.url)) this.getReady(t);
        this.log(`${who}: page → ${t.title}`);
        return { say: pos ? `Added as number ${pos}` : this.online() ? "Playing it now" : "Added. It plays when the bot is on" };
      }
      case "drop": {
        const t = s.queue[at()];
        if (!owner && t.requested_by !== me.name) throw new Error("You can only remove your own songs.");
        s.queue.splice(at(), 1);
        return { say: "Removed" };
      }
      case "skip":
        if (b.id && b.id !== s.current?.id) return { say: "That song is already over." };     // two people tapped at once: only one song goes
        return cmd(!owner && s.current && s.current.requested_by !== me.name ? "voteskip" : "skip");
      case "ask": return cmd("request");
      case "fav": {
        const t = track(), list = s.favs[me.name] || [], rest = list.filter((x) => x.url !== t.url);
        if (b.on && rest.length >= 100) throw new Error("Your favorites are full (100).");
        s.favs[me.name] = b.on ? [...rest, t] : rest;
        return { say: b.on ? "Kept in your favorites" : "Removed from your favorites" };
      }
    }
    if (!owner) throw new Error("Only the owner can do that.");
    switch (what) {
      case "first": { const [t] = s.queue.splice(at(), 1); s.queue.unshift(t); return { say: `${t.title} plays next` }; }
      case "pause": return cmd(s.paused ? "resume" : "pause");
      case "stop": return cmd("stop");
      case "volume": return cmd(`vol ${Number(b.v) || 0}`);
      case "auto": return cmd(`autoplay ${b.on ? "on" : "off"}`);
      case "power":
        if (!b.on) { const ok = this.toAgent({ type: "shutdown" }); return { say: ok ? "Turning the bot off" : "It's already off" }; }
        if (this.online()) return { say: "It's already on" };
        s.startRequested = Date.now();
        return { say: "Your PC starts it in about 20 seconds. Grim must be open there" };
      case "lists": {
        const pc = this.ownLimit(me) ? [] : await this.askOwn({}).then((r) => r.lists, () => []);
        return { lists: [...Object.entries(s.lists).map(([name, t]) => ({ name, count: t.length })), ...pc.map((l) => ({ name: l.name, count: l.count, pc: true }))] };
      }
      case "list": {
        const name = String(b.name || ""), tracks = b.pc ? (await this.askOwn({ list: name })).tracks : s.lists[name] || [];
        const n = await this.addMany(tracks, me.name, me);
        return { say: n ? `Added ${n} ${n === 1 ? "song" : "songs"}` : "Nothing to add" };
      }
      case "set":
        if (["me", "all", "off"].includes(b.own)) s.own = b.own;
        if (Number.isInteger(b.perUser)) s.perUser = Math.max(0, Math.min(50, b.perUser));
        if (Number.isInteger(b.voteNeed)) s.voteNeed = Math.max(0, Math.min(20, b.voteNeed));
        return { say: "Saved" };
    }
    throw new Error("Unknown button. Close the page and open it again.");
  }

  /** Songs on the PC first, then the internet. Cloudflare asks YouTube itself, so searching costs the PC nothing. */
  async appSearch(q, me) {
    if (!q) return { found: [], q };
    if (/^https?:\/\//i.test(q)) {
      if (this.playlistKind(q) === "list") return { q, found: [{ url: q, title: "The whole playlist", duration: 0, list: true }] };
      return { q, found: (await this.search(q, 1)).map((t) => this.plain(t)) };
    }
    const own = this.ownLimit(me) ? [] : this.askOwn({ q, n: 5 }).then((r) => r.tracks, () => []);
    const web = this.youtubeWeb(q, 8).catch(() => this.search(q, 5)).catch(() => []);
    return { q, found: [...await own, ...await web].map((t) => this.plain(t)) };
  }

  /** A song file from someone's phone. It waits here in pieces until the PC has fetched it. */
  async appFile(request, url, me) {
    const s = this.s;
    if (s.files === "off" || s.agentV < 5) throw new Error("Sending songs is turned off.");
    const wait = this.limitCheck(me.name, me, false);
    if (wait) throw new Error(wait);
    const big = "Too big: 20 MB is the limit. Send it as MP3.";
    if (Number(request.headers.get("content-length")) > SENT_MAX) throw new Error(big);
    const data = new Uint8Array(await request.arrayBuffer());
    if (data.length > SENT_MAX) throw new Error(big);
    if (!isSound(data)) throw new Error("That file isn't a song I can play.");
    const id = `up_${crypto.randomUUID().replace(/-/g, "")}`, parts = Math.ceil(data.length / CHUNK);
    for (let i = 0; i < parts; i++) await this.ctx.storage.put(`up:${id}:${i}`, data.slice(i * CHUNK, (i + 1) * CHUNK));
    await this.ctx.storage.put(`sent:${id}`, { up: parts, at: Date.now() });
    const title = String(url.searchParams.get("name") || "").replace(/\.\w{2,4}$/, "").replace(/_/g, " ").trim().slice(0, 120) || "Song from a phone";
    const t = { url: `tg:${id}`, title, duration: 0 };
    const pos = await this.add({ ...t, requested_by: me.name });
    if (pos) this.getReady(t);
    await this.tidySent();
    return { say: `Added ${title}` };
  }

  /** The button that opens the page. In a group only a link works, and it opens the page at once when BotFather knows it. */
  async appButton(isPrivate) {
    const s = this.s;
    if (isPrivate) return s.origin ? [[{ text: "🎵 Open the music page", web_app: { url: `${s.origin}/app` } }]] : null;
    if (!s.mainApp || !s.username) {
      const me = await this.tg("getMe", {});
      s.username = me?.username || s.username;
      s.mainApp = !!me?.has_main_web_app;
    }
    return s.username ? [[this.appLink()]] : null;
  }
  appLink() { return { text: "🎵 Open the music page", url: `https://t.me/${this.s.username}?${this.s.mainApp ? "startapp" : "start"}=music` }; }

  // ---------------------------------------------------------------- Telegram

  async tg(method, params) {
    if (!this.env.TELEGRAM_TOKEN) return null;
    const r = await fetch(`https://api.telegram.org/bot${this.env.TELEGRAM_TOKEN}/${method}`, {
      method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(params),
    });
    const data = await r.json().catch(() => ({}));
    const moved = data.parameters?.migrate_to_chat_id;
    if (moved && params.chat_id && moved !== params.chat_id) {       // the group got a new id (Topics turned on, for one)
      await this.moveChat(params.chat_id, moved);
      return this.tg(method, { ...params, chat_id: moved });
    }
    if (params.message_thread_id && /thread not found|TOPIC_/i.test(data.description || "")) {   // that topic was deleted or closed
      this.noteTopic(params.chat_id, 0);
      return this.tg(method, { ...params, message_thread_id: undefined });
    }
    if (!data.ok && !String(data.description || "").includes("not modified")) console.log(method, data.description);
    return data.ok ? data.result : null;
  }

  /** Telegram gives a group a new id when it becomes a bigger kind of group. It stays enabled. */
  async moveChat(from, to) {
    from = Number(from); to = Number(to);
    if (!this.s.allowedChats.includes(from)) return;
    this.s.allowedChats = [...new Set(this.s.allowedChats.map((c) => (c === from ? to : c)))];
    delete this.s.panels[from];                         // that message can't be edited any more
    delete this.s.topics[from];
    this.seen?.clear();
    await this.save();
  }

  async sawTopic(m) {
    const before = this.s.topics[m.chat.id];
    this.noteTopic(m.chat.id, m.is_topic_message && m.message_thread_id || 0);
    if (this.s.topics[m.chat.id] !== before) await this.save();
  }

  /** In a group with topics: speak where the last command came from. */
  noteTopic(chatId, topic) {
    (this.topics ||= new Map()).set(chatId, topic);
    if (topic && this.s.allowedChats.includes(chatId)) this.s.topics[chatId] = topic; else delete this.s.topics[chatId];
  }
  async askSong(chatId, waitKey, cmd, replyTo) {
    const now = Date.now();
    for (const [k, w] of Object.entries(this.s.awaiting)) if (now - w.at > 5 * 60 * 1000) delete this.s.awaiting[k];
    this.s.awaiting[waitKey] = { cmd: { pn: "playnext", add: "p", pl: "playlist" }[cmd] || cmd, at: now };
    await this.save();
    const prompt = await this.tg("sendMessage", {
      chat_id: chatId, text: "🎵 Send the song name or a link:", parse_mode: "HTML",
      reply_parameters: { message_id: replyTo, allow_sending_without_reply: true },
      reply_markup: { force_reply: true, selective: true, input_field_placeholder: "Song name or link" },
    });
    this.later(chatId, prompt?.message_id);
    await this.save();
    await this.ensureAlarm();
    return prompt;
  }

  send(chat_id, text, buttons, reply_to) {
    return this.tg("sendMessage", {
      chat_id, text, parse_mode: "HTML", disable_web_page_preview: true,
      message_thread_id: (this.topics?.get(chat_id) ?? this.s.topics[chat_id]) || undefined,
      reply_markup: buttons ? { inline_keyboard: buttons } : undefined,
      reply_parameters: reply_to ? { message_id: reply_to, allow_sending_without_reply: true } : undefined,
    });
  }
  edit(chat_id, message_id, text, buttons) {
    return this.tg("editMessageText", {
      chat_id, message_id, text, parse_mode: "HTML", disable_web_page_preview: true,
      reply_markup: { inline_keyboard: buttons || [] },
    });
  }

  async setupTelegram(origin) {
    if (!this.env.TELEGRAM_TOKEN) return { ok: false, error: "TELEGRAM_TOKEN secret is missing" };
    const me = await this.tg("getMe", {});
    this.s.username = me?.username || "";
    this.s.mainApp = !!me?.has_main_web_app;
    this.s.origin = origin;
    await this.tg("setChatMenuButton", { menu_button: { type: "web_app", text: "Music", web_app: { url: `${origin}/app` } } });
    const hook = await this.tg("setWebhook", {
      url: `${origin}/telegram`, secret_token: this.env.WEBHOOK_SECRET,
      allowed_updates: ["message", "callback_query"], drop_pending_updates: true,
    });
    await this.tg("setMyCommands", { commands: [            // only the simple ones: the rest still work and are in /help
      { command: "music", description: "Open the music page" }, { command: "play", description: "Add a song: /play and its name" },
      { command: "skip", description: "Skip, or vote to skip" }, { command: "queue", description: "What comes next" },
      { command: "request", description: "Ask the owner to start the bot" }, { command: "help", description: "All commands" },
    ] });
    await this.save();
    return { ok: !!hook, bot: this.s.username, webhook: `${origin}/telegram` };
  }

  // claimed groups, and the owner's private chat with the bot (after /owner <token>)
  allowed(chatId) { return this.s.allowedChats.includes(chatId) || this.s.ownerChats.includes(chatId); }

  async onTelegram(u) {
    if (u.message) return this.onMessage(u.message);
    if (u.callback_query) return this.onButton(u.callback_query);
  }

  async onMessage(m) {
    let text = (m.text || "").trim();
    const chatId = m.chat.id;
    const who = m.from?.first_name || "someone";
    if (m.migrate_to_chat_id) return this.moveChat(chatId, m.migrate_to_chat_id);
    if (m.migrate_from_chat_id) return this.moveChat(m.migrate_from_chat_id, chatId);
    const waitKey = `${chatId}:${m.from?.id}`;
    const caption = !text && /^\/(play|p|add)\b/i.test(m.caption || ""), sent = text ? /^\/(play|p|add)(@\w+)?$/i.test(text) && this.sentSong(m.reply_to_message) : this.sentSong(m);
    if (sent && !m.from?.is_bot) {                        // a song as a file, or /play as the answer to one
      if (!this.allowed(chatId)) return m.chat.type === "private" && !caption ? this.send(chatId, "📎 Send the song in the group where I play.") : undefined;
      await this.sawTopic(m);
      return this.onSent(m, sent, who, !this.s.ownerChats.length || this.s.ownerChats.includes(m.from?.id) ? { role: "admin", name: who } : { role: "member", name: who });
    }
    if (!text.startsWith("/")) {
      // The answer to "Send the song…" after a bare /play (picked from Telegram's command menu, which sends at once).
      const w = this.s.awaiting?.[waitKey];
      if (!w || !text) return;
      delete this.s.awaiting[waitKey];
      if (Date.now() - w.at > 5 * 60 * 1000) { await this.save(); return; }
      text = `/${w.cmd} ${text}`;
    } else if (this.s.awaiting?.[waitKey]) {
      delete this.s.awaiting[waitKey];
    }
    const sp = text.indexOf(" ");
    const head = sp < 0 ? text : text.slice(0, sp);
    const arg = sp < 0 ? "" : text.slice(sp + 1).trim();
    const [cmdRaw, at] = head.slice(1).split("@");
    if (at && this.s.username && at.toLowerCase() !== this.s.username.toLowerCase()) return;
    const cmd = cmdRaw.toLowerCase();
    const group = Number(chatId) < 0;
    // the owner (sent /owner privately) controls everything; everyone else is a member with limits
    const owner = !this.s.ownerChats.length || this.s.ownerChats.includes(m.from?.id);
    const me = { role: owner ? "admin" : "member", name: who, sure: this.s.ownerChats.includes(m.from?.id) };
    await this.sawTopic(m);

    this.noteMember(chatId, m.from?.id);
    if (["music", "app"].includes(cmd) || cmd === "start" && (arg === "music" || m.chat.type === "private")) {
      if (group && !this.allowed(chatId)) {             // one of our groups under a new id? Telegram tells when asked about the old one
        for (const c of this.s.allowedChats.filter((x) => x < 0 && x > -1e12)) await this.tg("sendChatAction", { chat_id: c, action: "typing" });
      }
      if (this.allowed(chatId) || m.chat.type === "private" && await this.isMember(m.from?.id)) {
        const r = await this.send(chatId, "🎵 <b>Party music</b>\nSee what plays, add songs and vote, all on one page.", await this.appButton(!group), m.message_id);
        if (group) this.later(chatId, m.message_id);
        await this.save(); await this.ensureAlarm();
        return r;
      }
    }

    if (cmd === "claim") {
      if (!this.isOwner(arg) && !(me.sure && !arg)) return this.send(chatId, "✖ Wrong token.");
      if (!this.allowed(chatId)) this.s.allowedChats.push(chatId);
      if (group) this.noteTopic(chatId, this.topics.get(chatId));
      this.seen?.clear();                               // who was refused the music page may be in this group
      await this.save();
      await this.tg("deleteMessage", { chat_id: chatId, message_id: m.message_id });
      const title = m.chat.title || m.chat.first_name || String(chatId);
      return this.send(chatId, `✅ Music bot enabled for <b>${esc(title)}</b>.\n\n${HELP}`);
    }
    if (cmd === "owner") {
      if (m.chat.type !== "private") return this.send(chatId, "Send /owner in a private chat with me.");
      if (arg === "off") {
        this.s.ownerChats = this.s.ownerChats.filter((c) => c !== chatId);
        await this.save();
        return this.send(chatId, "🔕 Owner alerts off.");
      }
      if (!this.isOwner(arg)) return this.send(chatId, "✖ Wrong token.");
      if (!this.s.ownerChats.includes(chatId)) this.s.ownerChats.push(chatId);
      await this.save();
      await this.tg("deleteMessage", { chat_id: chatId, message_id: m.message_id });
      return this.send(chatId, "👑 You'll get friends' requests here, with buttons to start or stop the bot on your PC (Grim must be running).\n/owner off — stop these alerts.",
        this.ownerButtons(this.online()));
    }
    if (this.s.ownerChats.includes(chatId) && ["startbot", "stopbot", "status"].includes(cmd)) {
      return this.ownerAction(chatId, cmd === "startbot" ? "start" : cmd === "stopbot" ? "stop" : "status");
    }
    if (!this.allowed(chatId)) {
      if (["start", "help", "music", "app"].includes(cmd)) return this.send(chatId, me.sure && group ? "🔒 This group isn't enabled yet. Send /claim here." : "🔒 This bot isn't enabled here. The owner sends /claim in the group.");
      return;
    }
    if (cmd === "unclaim") {
      this.s.allowedChats = this.s.allowedChats.filter((c) => c !== chatId);
      delete this.s.panels[chatId];
      delete this.s.topics[chatId];
      await this.save();
      return this.send(chatId, "🔓 Removed. The bot will ignore this chat.");
    }
    if (cmd === "start" || cmd === "help") return this.send(chatId, HELP);
    if (group && cmd !== "panel") this.later(chatId, m.message_id);   // tidy: the command goes too (needs "delete messages" admin right)
    if (cmd === "panel") return this.postPanel(chatId);
    const settings = { idle: 1, autodelete: 1, limit: 1 };
    if (settings[cmd] || cmd === "radio" && arg) {
      if (!owner) { const r = await this.reply(chatId, "🔒 Only the owner can do that.", m.message_id); await this.save(); await this.ensureAlarm(); return r; }
    }
    if (settings[cmd]) {
      const s = this.s, n = (x) => (x === "off" ? 0 : Math.max(0, parseInt(x, 10) || 0));
      const parts = arg.split(/\s+/).filter(Boolean);
      if (cmd === "idle" && parts[0]) s.idleMinutes = n(parts[0]);
      if (cmd === "autodelete" && parts[0]) s.autoDelete = n(parts[0]) && Math.max(15, n(parts[0]));
      if (cmd === "limit" && parts.length) {
        if (parts[0]) s.perUser = n(parts[0]);
        if (parts[1]) s.cooldown = n(parts[1]);
        if (parts[2]) s.voteNeed = Math.min(20, n(parts[2]));
      }
      const text = cmd === "idle" ? (s.idleMinutes ? `💤 Turns off after ${s.idleMinutes} min with no requests. /idle off to keep it on.` : "💤 Auto-off is off.")
        : cmd === "autodelete" ? (s.autoDelete ? `🧹 Replies and commands are deleted after ${s.autoDelete}s. /autodelete off to keep them.` : "🧹 Messages are kept.")
        : `🚦 Per person: ${s.perUser || "∞"} songs waiting, ${s.cooldown}s between songs, ${s.voteNeed ? `${s.voteNeed} vote${s.voteNeed > 1 ? "s" : ""} to skip someone else's song` : "no voting, anyone can skip"}. The owner has no limits.`;
      const r = await this.reply(chatId, text, m.message_id);
      await this.save(); await this.ensureAlarm();
      return r;
    }
    if (cmd === "announce") {
      if (arg === "on" || arg === "off") { this.s.announce = arg === "on"; await this.save(); }
      return this.reply(chatId, this.s.announce
        ? "🔔 A message for every new song is on. /announce off to stop it."
        : "🔕 No message for every song (also in the PlayStation chat). Use /np or /panel to see what's playing; /announce on to turn the messages back on.", m.message_id).then(async (r) => { await this.save(); await this.ensureAlarm(); return r; });
    }
    if (!arg && ["play", "p", "playnext", "pn", "add", "playlist", "pl"].includes(cmd)) return this.askSong(chatId, waitKey, cmd, m.message_id);
    if (cmd === "pc") {
      const r = await this.pickOwn(chatId, arg, m.message_id, me);
      await this.save(); await this.ensureAlarm();
      return r;
    }
    if (cmd === "play" && this.playlistKind(arg) !== "list") {
      const wait = this.limitCheck(who, me);
      const r = wait ? await this.reply(chatId, esc(wait), m.message_id) : await this.pick(chatId, arg, m.message_id, who, me);
      await this.save(); await this.ensureAlarm();
      return r;
    }

    const map = { play: "play", playlist: "playlist", pl: "playlist", p: "play", playnext: "playnext", skip: "skip", next: "skip", pause: this.s.paused ? "resume" : "pause",
      resume: "resume", stop: "stop", queue: "queue", q: "queue", np: "np", vol: "vol", volume: "vol",
      remove: "remove", shuffle: "shuffle", loop: "loop", clear: "clear", request: "request", wake: "request",
      voteskip: "voteskip", vs: "voteskip", radio: "radio", autoplay: "autoplay", auto: "autoplay",
      fav: "fav", unfav: "unfav", favs: "favs", myfav: "myfav", save: "save", load: "load", lists: "lists", dellist: "dellist",
      top: "top", jump: "jump", playnow: "jump", j: "jump" };
    if ((cmd === "queue" || cmd === "q") && !arg && this.s.queue.length) {
      const q = this.s.queue.slice(0, 10);
      const r = await this.reply(chatId, `♪ <b>Queue</b> (${this.s.queue.length}) · tap to play it now`, m.message_id,
        q.map((t, i) => [{ text: `▶ ${i + 1}. ${t.title.slice(0, 45)}${t.requested_by ? ` · ${t.requested_by}` : ""}`.slice(0, 64), callback_data: `jump:${t.id}` }]));
      await this.save(); await this.ensureAlarm();
      return r;
    }
    if (cmd === "history" || cmd === "hist") {
      const list = this.s.played.slice(-10).reverse();
      const r = list.length
        ? await this.reply(chatId, "🕘 <b>Last played</b> · tap to play again", m.message_id,
            list.map((t) => [{ text: `↻ ${t.title.slice(0, 50)}${t.by ? ` · ${t.by}` : ""}`.slice(0, 64), callback_data: `hist:${t.at}` }]))
        : await this.reply(chatId, "🕘 Nothing played yet.", m.message_id);
      await this.save(); await this.ensureAlarm();
      return r;
    }
    if (!map[cmd]) { await this.save(); await this.ensureAlarm(); return; }
    const reply = await this.command(`${map[cmd]} ${arg}`.trim(), `telegram:${who}`, me);
    if (reply) await this.reply(chatId, esc(reply), m.message_id);
    await this.save();
    await this.ensureAlarm();
  }

  async pick(chatId, query, replyTo, who, me = { role: "admin", name: who }) {
    let results;
    try { results = await this.find(query, 5, me); }
    catch (e) { return this.reply(chatId, `⚠ ${esc(e.message)}`, replyTo); }
    if (results.length === 1) {
      const reply = await this.command(isLocal(results[0].url) ? `pc ${query}` : `play ${results[0].url}`, `telegram:${who}`, me);
      await this.save();
      return this.reply(chatId, esc(reply || `▶ ${label(results[0])}`), replyTo);
    }
    const key = this.keepPicks(results);
    await this.save();
    const buttons = results.map((t, i) => [{ text: `${i + 1}. ${t.own ? "💻 " : ""}${label(t).slice(0, 60)}`, callback_data: `pick:${key}:${i}` }]);
    buttons.push([{ text: "✖ Cancel", callback_data: `pick:${key}:x` }]);
    return this.reply(chatId, `🔎 <b>${esc(query)}</b>: pick one`, replyTo, buttons);
  }

  async onButton(q) {
    const msg = q.message || {};
    const chatId = msg.chat?.id;
    const who = q.from?.first_name || "someone";
    const data = q.data || "";
    if (data.startsWith("own:") && this.s.ownerChats.includes(chatId)) {
      const action = data.slice(4);
      await this.edit(chatId, msg.message_id, msg.text ? esc(msg.text) : "🎵");
      if (action === "ignore") { this.s.requests = []; await this.save(); }
      else await this.ownerAction(chatId, action);
      return this.tg("answerCallbackQuery", { callback_query_id: q.id });
    }
    if (!chatId || !this.allowed(chatId)) return this.tg("answerCallbackQuery", { callback_query_id: q.id, text: "Not enabled here." });
    await this.sawTopic(msg);
    this.noteMember(chatId, q.from?.id);
    const owner = !this.s.ownerChats.length || this.s.ownerChats.includes(q.from?.id);
    const me = { role: owner ? "admin" : "member", name: who, sure: this.s.ownerChats.includes(q.from?.id) };
    let toast = "";
    if (data.startsWith("pcl:")) {
      const [, key, choice] = data.split(":");
      const list = this.s.picks[key]?.[Number(choice)];
      toast = this.ownLimit(me) || (list ? this.limitCheck(who, me) : "⌛ That list expired.");
      if (!toast) {
        delete this.s.picks[key];
        let text;
        try {
          const { tracks } = await this.askOwn({ list: list.name });
          const n = await this.addMany(tracks, who, me);
          text = `📃 <b>${esc(list.name)}</b>: added ${n} of ${tracks.length} songs${n < tracks.length ? (me.role === "admin" ? " (queue full)" : " (limit per person)") : ""}\n<i>by ${esc(who)}</i>`;
        } catch (e) { text = `⚠ ${esc(e.message)}`; }
        await this.edit(chatId, msg.message_id, text);
      }
    } else if (data.startsWith("pick:")) {
      const [, key, choice] = data.split(":");
      const results = this.s.picks[key];
      const no = isLocal(results?.[Number(choice)]?.url) ? this.ownLimit(me) : "";
      if (no) return this.tg("answerCallbackQuery", { callback_query_id: q.id, text: no.slice(0, 190) });
      delete this.s.picks[key];
      if (choice === "x" || !results) {
        await this.edit(chatId, msg.message_id, choice === "x" ? "✖ Cancelled." : "⌛ That search expired.");
      } else {
        const track = { ...this.plain(results[Number(choice)]), requested_by: who };
        let text;
        try {
          const wait = this.limitCheck(who, me);
          if (wait) throw new Error(wait.replace(/^🚦 /, ""));
          const pos = await this.add(track);
          this.s.lastAdd[who] = Date.now();
          this.log(`telegram:${who}: pick → ${track.title}`);
          text = (pos === 0 ? `▶ <b>${esc(label(track))}</b>` : `➕ #${pos}: <b>${esc(label(track))}</b>`) + `\n<i>by ${esc(who)}</i>`;
          if (!this.online()) text += "\n🔌 PC offline: plays when it's back.";
        } catch (e) { text = `⚠ ${esc(e.message)}`; }
        await this.edit(chatId, msg.message_id, text);
      }
    } else if (data.startsWith("jump:")) {
      const i = this.s.queue.findIndex((t) => t.id === data.slice(5));
      toast = i < 0 ? "⌛ Already played or removed." : await this.command(`jump ${i + 1}`, `telegram:${who}`, me);
    } else if (data.startsWith("hist:")) {
      const t = this.s.played.find((x) => String(x.at) === data.slice(5));
      if (!t) toast = "⌛ Not in the history any more.";
      else {
        const wait = this.limitCheck(who, me);
        if (wait) toast = wait;
        else {
          try {
            const pos = await this.add({ ...this.plain(t), requested_by: who });
            this.s.lastAdd[who] = Date.now();
            toast = pos === 0 ? `▶ ${t.title}` : `➕ #${pos}: ${t.title}`;
          } catch (e) { toast = `⚠ ${e.message}`; }
        }
      }
    } else if (data.startsWith("ctl:")) {
      const action = data.slice(4);
      const s = this.s;
      const cmd = { pp: s.paused ? "resume" : "pause", skip: "skip", stop: "stop", shuffle: "shuffle",
        up: `vol ${s.volume + 10}`, down: `vol ${s.volume - 10}` }[action];
      if (cmd) toast = await this.command(cmd, `telegram:${who}`, me);
    }
    await this.save();
    await this.refreshPanels(true);
    return this.tg("answerCallbackQuery", { callback_query_id: q.id, text: toast ? toast.slice(0, 190) : undefined });
  }

  ownerButtons(online) {
    return online
      ? [[{ text: "⏻ Turn the bot off", callback_data: "own:stop" }]]
      : [[{ text: "▶ Start the bot", callback_data: "own:start" }, { text: "✖ Ignore", callback_data: "own:ignore" }]];
  }

  async ownerAction(chatId, action) {
    if (action === "start") {
      if (this.online()) return this.send(chatId, "🎵 Already on.", this.ownerButtons(true));
      this.s.startRequested = Date.now();
      await this.save();
      return this.send(chatId, "⏳ Asked your PC to start the bot (Grim checks every 20 s; the PC must be on).");
    }
    if (action === "stop") {
      const ok = this.toAgent({ type: "shutdown" });
      return this.send(chatId, ok ? "⏻ Turning the bot off…" : "It's already off.", ok ? null : this.ownerButtons(false));
    }
    const q = this.s.requests.map((r) => r.from);
    return this.send(chatId, `${this.online() ? "🟢 On" : "⚪ Off"}${q.length ? ` · asked by ${esc([...new Set(q)].join(", "))}` : ""}`,
      this.ownerButtons(this.online()));
  }

  async announce(track) {
    if (!this.s.announce) return;                       // quiet by default: /panel shows what's playing, /announce on for a message per song
    const by = track.requested_by ? `\n<i>by ${esc(track.requested_by)}</i>` : "";
    for (const chatId of this.s.allowedChats) {
      if (this.s.panels[chatId]) continue;              // the panel shows it
      await this.send(chatId, `▶ Now playing: <b>${esc(label(track))}</b>${by}`);
    }
    this.toAgent({ type: "announce", text: `▶ Now playing: ${label(track)}` });   // PS group chat
  }

  panelText() {
    const s = this.s;
    let head;
    if (s.current) {
      head = `${s.paused ? "⏸ Paused" : "▶ Playing"}\n<b>${esc(label(s.current))}</b>`;
      if (s.current.requested_by) head += `\n<i>by ${esc(s.current.requested_by)}</i>`;
    } else head = "⏹ Nothing playing. /play &lt;song&gt;";
    const q = s.queue.slice(0, 8).map((t, i) => `${i + 1}. ${esc(t.title.slice(0, 50))}`).join("\n");
    const more = s.queue.length > 8 ? `\n+${s.queue.length - 8} more` : "";
    const queue = q ? `\n\n<b>Queue</b>\n${q}${more}` : "";
    const pc = this.online() ? "" : "\n🔌 PC offline";
    return `${head}${queue}\n\n🔊 ${s.volume}${s.loop ? " · 🔁 loop" : ""}${pc}`;
  }

  panelButtons() {
    return [
      [{ text: "⏯", callback_data: "ctl:pp" }, { text: "⏭", callback_data: "ctl:skip" }, { text: "⏹", callback_data: "ctl:stop" }],
      [{ text: "🔉", callback_data: "ctl:down" }, { text: "🔊", callback_data: "ctl:up" }, { text: "🔀", callback_data: "ctl:shuffle" }],
      ...(this.s.username ? [[this.appLink()]] : []),
    ];
  }

  async postPanel(chatId) {
    const text = this.panelText();
    const msg = await this.send(chatId, text, this.panelButtons());
    if (msg) { this.s.panels[chatId] = { id: msg.message_id, text }; await this.save(); }
  }

  async refreshPanels(force = false) {
    const text = this.panelText();
    for (const [chatId, panel] of Object.entries(this.s.panels)) {
      if (panel.text === text && !force) continue;
      const ok = await this.edit(Number(chatId), panel.id, text, this.panelButtons());
      if (ok) panel.text = text;
    }
  }
}
