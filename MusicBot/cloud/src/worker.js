// PS Music Bot — Cloudflare side.
//
// One Durable Object ("main") is the bot's brain: queue, now playing, Telegram group(s), web panel.
// The PC runs a small agent (MusicBot/agent.py) that keeps a WebSocket open to /agent and only plays audio:
//   cloud → PC:  play {track} · stop · pause {value} · volume {value} · seek · search {id,q,n} · announce {text}
//   PC → cloud:  status {position, paused, playing} · ended {id} · search_result {id, tracks|error}
//                command {id, text, from} (PS chat !commands) → reply {id, text}
// When the PC is off the bot still answers, keeps the queue, and starts playing as soon as the agent reconnects.
//
// Secrets: TELEGRAM_TOKEN, AGENT_KEY, PANEL_TOKEN, WEBHOOK_SECRET, YT_API_KEY (optional: search while the PC is off).

import { DurableObject } from "cloudflare:workers";
import PANEL from "../../panel.html";

const HELP =
  "🎵 <b>PS Music Bot</b>\n" +
  "/play &lt;song or link&gt; — pick from 5 results\n" +
  "/p &lt;song&gt; — play the first result\n" +
  "/skip · /pause · /resume · /stop\n" +
  "/queue · /np · /vol &lt;0-130&gt; · /remove &lt;#&gt;\n" +
  "/shuffle · /loop · /panel · /announce on|off\n" +
  "/request — bot off? ask the owner to start it";

const json = (data, status = 200) =>
  new Response(JSON.stringify(data), { status, headers: { "content-type": "application/json; charset=utf-8", "cache-control": "no-store" } });
const esc = (s) => String(s ?? "").replace(/[&<>]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;" })[c]);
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
    history: [], allowedChats: [], panels: {}, picks: {}, awaiting: {}, announce: false, username: "",
    profiles: [],                 // [{id, name, token}] — friends' own panel links (/?t=<token>)
    requests: [],                 // [{id, from, at}] — "please start the bot" while the PC is off (Grim on the PC shows them)
    ownerChats: [],               // Telegram private chats of the owner (/owner <token>): requests + Start/Stop buttons
    startRequested: 0,            // owner pressed Start in Telegram: Grim on the PC runs run.bat on its next poll
    maxQueue: 50, maxMinutes: 15,
  };
}

export class Room extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    this.pending = new Map();     // search id → {resolve, reject, timer}
    this.live = { position: 0, at: 0, playing: null };
    ctx.blockConcurrencyWhile(async () => {
      this.s = { ...defaults(), ...((await ctx.storage.get("s")) || {}) };
    });
  }

  save() { return this.ctx.storage.put("s", this.s); }
  agent() { return this.ctx.getWebSockets("agent")[0] || null; }
  online() { return !!this.agent(); }
  toAgent(msg) {
    const ws = this.agent();
    if (!ws) return false;
    try { ws.send(JSON.stringify(msg)); return true; } catch { return false; }
  }
  log(line) { this.s.history = [...this.s.history, line].slice(-50); }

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
      setTimeout(() => this.onAgentConnected(pair[1]).catch((e) => console.log("agent hello", e)), 50);
      return new Response(null, { status: 101, webSocket: pair[0] });
    }

    if (path === "/telegram" && request.method === "POST") {
      if (!safeEq(request.headers.get("X-Telegram-Bot-Api-Secret-Token") || "", this.env.WEBHOOK_SECRET || "-"))
        return new Response("Forbidden", { status: 403 });
      const update = await request.json().catch(() => null);
      if (update) {
        try { await this.onTelegram(update); } catch (e) { console.log("telegram", e.stack || e); }
      }
      return new Response("ok");
    }

    const token = url.searchParams.get("t") || request.headers.get("X-Token") || "";
    const me = this.actor(token);
    if (!me) return new Response("Missing or wrong token (?t=...)", { status: 401 });

    if (path === "/" || path === "/index.html")
      return new Response(PANEL, { headers: { "content-type": "text/html; charset=utf-8", "cache-control": "no-store" } });
    if (path === "/api/state") return json({ ...this.state(), me: { name: me.name, role: me.role } });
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
    if (path === "/setup") return json(await this.setupTelegram(url.origin));
    return new Response("Not found", { status: 404 });
  }

  /** Owner (PANEL_TOKEN) or one of the profiles. */
  actor(token) {
    if (safeEq(token, this.env.PANEL_TOKEN)) return { role: "admin", name: "Owner" };
    const p = this.s.profiles.find((p) => safeEq(token, p.token));
    return p ? { role: "user", name: p.name, id: p.id } : null;
  }

  state() {
    const cur = this.s.current;
    let position = 0;
    if (cur && this.live.playing === cur.id) {
      position = this.live.position + (this.s.paused ? 0 : (Date.now() - this.live.at) / 1000);
      if (cur.duration) position = Math.min(position, cur.duration);
    }
    const online = this.online();
    return {
      requests: this.s.requests,
      current: cur, position, queue: this.s.queue, paused: this.s.paused, volume: this.s.volume, loop: this.s.loop,
      device: "cloud", agent: { online },
      chat: { enabled: true, connected: online, error: online ? "" : "PC offline" },
      history: this.s.history.slice(-15),
    };
  }

  // ---------------------------------------------------------------- PC agent

  async onAgentConnected(ws) {
    this.log("PC online");
    this.s.startRequested = 0;
    for (const chatId of this.s.ownerChats) await this.send(chatId, "✅ The music bot is on.", this.ownerButtons(true));
    if (this.s.requests.length) {
      const who = [...new Set(this.s.requests.map((r) => r.from))].join(", ");
      this.s.requests = [];
      for (const chatId of this.s.allowedChats) await this.send(chatId, `🎵 The bot is on${who ? ` (asked by ${esc(who)})` : ""}. /play away!`);
    }
    try { ws.send(JSON.stringify({ type: "hello", volume: this.s.volume })); } catch {}
    if (this.s.current) this.toAgent({ type: "play", track: this.s.current, volume: this.s.volume });   // resume after a drop
    else await this.next();
    await this.save();
    await this.refreshPanels();
  }

  async webSocketMessage(ws, raw) {
    let m;
    try { m = JSON.parse(typeof raw === "string" ? raw : new TextDecoder().decode(raw)); } catch { return; }
    switch (m.type) {
      case "status":
        this.live = { position: Number(m.position) || 0, at: Date.now(), playing: m.playing || null };
        if (typeof m.paused === "boolean") this.s.paused = m.paused;
        break;
      case "ended":
        if (this.s.current && m.id === this.s.current.id) {
          if (this.s.loop && !m.skipped) this.toAgent({ type: "play", track: this.s.current, volume: this.s.volume });
          else { this.s.current = null; await this.next(); }
          await this.save();
          await this.refreshPanels();
        }
        break;
      case "search_result": {
        const p = this.pending.get(m.id);
        if (p) {
          clearTimeout(p.timer);
          this.pending.delete(m.id);
          m.error ? p.reject(new Error(m.error)) : p.resolve(m.tracks || []);
        }
        break;
      }
      case "command": {
        const reply = await this.command(String(m.text || ""), String(m.from || "ps"));
        await this.save();
        try { ws.send(JSON.stringify({ type: "reply", id: m.id, text: reply })); } catch {}
        break;
      }
    }
  }

  async webSocketClose(ws) {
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
    this.live = { position: 0, at: Date.now(), playing: track.id };
    if (this.toAgent({ type: "play", track, volume: this.s.volume })) {
      await this.announce(track);
    }
  }

  async add(track, front = false) {
    if (this.s.queue.length >= this.s.maxQueue) throw new Error(`The queue is full (${this.s.maxQueue}).`);
    const limit = this.s.maxMinutes * 60;
    if (limit && track.duration > limit) throw new Error(`Too long (${Math.floor(track.duration / 60)} min). Limit: ${this.s.maxMinutes} min.`);
    track.id = rid();
    const idle = !this.s.current;
    if (front) this.s.queue.unshift(track); else this.s.queue.push(track);
    const pos = idle ? 0 : (front ? 1 : this.s.queue.length);
    if (idle && this.online()) await this.next();
    return pos;
  }

  async search(q, n = 5) {
    q = q.trim();
    if (this.online()) {
      const id = rid();
      const result = new Promise((resolve, reject) => {
        const timer = setTimeout(() => { this.pending.delete(id); reject(new Error("The PC didn't answer the search.")); }, 20000);
        this.pending.set(id, { resolve, reject, timer });
      });
      this.toAgent({ type: "search", id, q, n });
      return result;
    }
    if (/^https?:\/\//.test(q)) return [{ title: q, url: q, duration: 0 }];
    if (this.env.YT_API_KEY) {
      try { return await this.youtube(q, n); } catch (e) { console.log("api search", e.message); }
    }
    return this.youtubeWeb(q, n);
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
      const allowed = ["play", "p", "add", "skip", "s", "next", "remove", "rm", "np", "now", "queue", "q", "help", "h", "request", "start", "wake"];
      if (!allowed.includes(name)) return "🔒 Only the owner can do that.";
      if (["skip", "s", "next"].includes(name) && s.current && s.current.requested_by !== me.name)
        return "🔒 You can only skip your own song.";
      if (["remove", "rm"].includes(name)) {
        const t = s.queue[parseInt(arg, 10) - 1];
        if (t && t.requested_by !== me.name) return "🔒 You can only remove your own songs.";
      }
    }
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
      case "play": case "p": case "add": case "playnext": case "pn": {
        if (!arg) return "♪ Usage: !play <song or link>";
        const [track] = await this.search(arg, 1);
        track.requested_by = who.replace(/^telegram:/, "");
        const pos = await this.add(track, name === "playnext" || name === "pn");
        if (pos === 0 && this.online() && this.s.announce) return "";   // the announcement says it
        return (pos === 0 ? `▶ Playing: ${label(track)}` : `♪ Added #${pos}: ${label(track)}`) + offline;
      }
      case "skip": case "s": case "next": {
        const t = s.current;
        if (!t) return "♪ Nothing is playing.";
        if (!this.toAgent({ type: "stop", id: t.id })) { s.current = null; await this.next(); }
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
      case "help": case "h": case "commands":
        return "♪ Commands: !play <song or link> · !skip · !pause · !resume · !stop · !queue · !np · !vol <0-130> · !remove <#> · !shuffle · !loop · !help";
    }
    return "";
  }

  // ---------------------------------------------------------------- Telegram

  async tg(method, params) {
    if (!this.env.TELEGRAM_TOKEN) return null;
    const r = await fetch(`https://api.telegram.org/bot${this.env.TELEGRAM_TOKEN}/${method}`, {
      method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(params),
    });
    const data = await r.json().catch(() => ({}));
    if (!data.ok && !String(data.description || "").includes("not modified")) console.log(method, data.description);
    return data.ok ? data.result : null;
  }
  async askSong(chatId, waitKey, cmd, replyTo) {
    const now = Date.now();
    for (const [k, w] of Object.entries(this.s.awaiting)) if (now - w.at > 5 * 60 * 1000) delete this.s.awaiting[k];
    this.s.awaiting[waitKey] = { cmd: { pn: "playnext", add: "p" }[cmd] || cmd, at: now };
    await this.save();
    return this.tg("sendMessage", {
      chat_id: chatId, text: "🎵 Send the song name or a link:", parse_mode: "HTML",
      reply_parameters: { message_id: replyTo, allow_sending_without_reply: true },
      reply_markup: { force_reply: true, selective: true, input_field_placeholder: "Song name or link" },
    });
  }

  send(chat_id, text, buttons, reply_to) {
    return this.tg("sendMessage", {
      chat_id, text, parse_mode: "HTML", disable_web_page_preview: true,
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
    const hook = await this.tg("setWebhook", {
      url: `${origin}/telegram`, secret_token: this.env.WEBHOOK_SECRET,
      allowed_updates: ["message", "callback_query"], drop_pending_updates: true,
    });
    await this.tg("setMyCommands", { commands: [
      { command: "play", description: "Search and pick a song" }, { command: "p", description: "Play the first result" },
      { command: "skip", description: "Next song" }, { command: "pause", description: "Pause / resume" },
      { command: "stop", description: "Stop and clear the queue" }, { command: "queue", description: "Show the queue" },
      { command: "np", description: "Now playing" }, { command: "announce", description: "Song messages on/off" }, { command: "vol", description: "Volume 0-130" },
      { command: "panel", description: "Control buttons" }, { command: "request", description: "Ask the owner to start the bot" },
      { command: "help", description: "All commands" },
    ] });
    await this.save();
    return { ok: !!hook, bot: this.s.username, webhook: `${origin}/telegram` };
  }

  allowed(chatId) { return this.s.allowedChats.includes(chatId); }

  async onTelegram(u) {
    if (u.message) return this.onMessage(u.message);
    if (u.callback_query) return this.onButton(u.callback_query);
  }

  async onMessage(m) {
    let text = (m.text || "").trim();
    const chatId = m.chat.id;
    const who = m.from?.first_name || "someone";
    const waitKey = `${chatId}:${m.from?.id}`;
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

    if (cmd === "claim") {
      if (!safeEq(arg, this.env.PANEL_TOKEN)) return this.send(chatId, "✖ Wrong token.");
      if (!this.allowed(chatId)) this.s.allowedChats.push(chatId);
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
      if (!safeEq(arg, this.env.PANEL_TOKEN)) return this.send(chatId, "✖ Wrong token.");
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
      if (cmd === "start" || cmd === "help") return this.send(chatId, "🔒 This bot isn't enabled here. The owner sends <code>/claim &lt;token&gt;</code> in the group.");
      return;
    }
    if (cmd === "unclaim") {
      this.s.allowedChats = this.s.allowedChats.filter((c) => c !== chatId);
      delete this.s.panels[chatId];
      await this.save();
      return this.send(chatId, "🔓 Removed. The bot will ignore this chat.");
    }
    if (cmd === "start" || cmd === "help") return this.send(chatId, HELP);
    if (cmd === "panel") return this.postPanel(chatId);
    if (cmd === "announce") {
      if (arg === "on" || arg === "off") { this.s.announce = arg === "on"; await this.save(); }
      return this.send(chatId, this.s.announce
        ? "🔔 A message for every new song is on. /announce off to stop it."
        : "🔕 No message for every song (also in the PlayStation chat). Use /np or /panel to see what's playing; /announce on to turn the messages back on.");
    }
    if (!arg && ["play", "p", "playnext", "pn", "add"].includes(cmd)) return this.askSong(chatId, waitKey, cmd, m.message_id);
    if (cmd === "play") return this.pick(chatId, arg, m.message_id, who);

    const map = { p: "play", playnext: "playnext", skip: "skip", next: "skip", pause: this.s.paused ? "resume" : "pause",
      resume: "resume", stop: "stop", queue: "queue", q: "queue", np: "np", vol: "vol", volume: "vol",
      remove: "remove", shuffle: "shuffle", loop: "loop", clear: "clear", request: "request", wake: "request" };
    if (!map[cmd]) return;
    const reply = await this.command(`${map[cmd]} ${arg}`.trim(), `telegram:${who}`);
    await this.save();
    if (reply) await this.send(chatId, esc(reply), null, m.message_id);
  }

  async pick(chatId, query, replyTo, who) {
    let results;
    try { results = await this.search(query, 5); }
    catch (e) { return this.send(chatId, `⚠ ${esc(e.message)}`, null, replyTo); }
    if (results.length === 1) {
      const reply = await this.command(`play ${results[0].url}`, `telegram:${who}`);
      await this.save();
      return this.send(chatId, esc(reply || `▶ ${label(results[0])}`), null, replyTo);
    }
    const key = rid();
    this.s.picks[key] = results;
    const keys = Object.keys(this.s.picks);
    if (keys.length > 30) delete this.s.picks[keys[0]];
    await this.save();
    const buttons = results.map((t, i) => [{ text: `${i + 1}. ${label(t).slice(0, 60)}`, callback_data: `pick:${key}:${i}` }]);
    buttons.push([{ text: "✖ Cancel", callback_data: `pick:${key}:x` }]);
    return this.send(chatId, `🔎 <b>${esc(query)}</b>: pick one`, buttons, replyTo);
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
    let toast = "";
    if (data.startsWith("pick:")) {
      const [, key, choice] = data.split(":");
      const results = this.s.picks[key];
      delete this.s.picks[key];
      if (choice === "x" || !results) {
        await this.edit(chatId, msg.message_id, choice === "x" ? "✖ Cancelled." : "⌛ That search expired.");
      } else {
        const track = { ...results[Number(choice)], requested_by: who };
        let text;
        try {
          const pos = await this.add(track);
          this.log(`telegram:${who}: pick → ${track.title}`);
          text = (pos === 0 ? `▶ <b>${esc(label(track))}</b>` : `➕ #${pos}: <b>${esc(label(track))}</b>`) + `\n<i>by ${esc(who)}</i>`;
          if (!this.online()) text += "\n🔌 PC offline: plays when it's back.";
        } catch (e) { text = `⚠ ${esc(e.message)}`; }
        await this.edit(chatId, msg.message_id, text);
      }
    } else if (data.startsWith("ctl:")) {
      const action = data.slice(4);
      const s = this.s;
      const cmd = { pp: s.paused ? "resume" : "pause", skip: "skip", stop: "stop", shuffle: "shuffle",
        up: `vol ${s.volume + 10}`, down: `vol ${s.volume - 10}` }[action];
      if (cmd) toast = await this.command(cmd, `telegram:${who}`);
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
