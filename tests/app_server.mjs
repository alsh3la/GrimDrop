// The music page (MusicBot/app.html) on the real Worker code, with a made-up Telegram, YouTube and PC, for tests/test_app.py.
//   node tests/app_server.mjs <port>      then open http://localhost:<port>/app
import { createHmac } from "node:crypto";
import { createServer } from "node:http";
import { mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

const here = (p) => new URL(`../MusicBot/${p}`, import.meta.url);
const src = readFileSync(here("cloud/src/worker.js"), "utf8")
  .replace(/^import \{ DurableObject \} from "cloudflare:workers";/m, "class DurableObject { constructor(ctx, env) { this.ctx = ctx; this.env = env; } }")
  .replace(/^import PANEL from .*$/m, 'const PANEL = "";').replace(/^import APP from .*$/m, () => `const APP = ${JSON.stringify(readFileSync(here("app.html"), "utf8"))};`);
const file = join(mkdtempSync(join(tmpdir(), "psbot-")), "worker.mjs");
writeFileSync(file, src);
crypto.subtle.timingSafeEqual ??= (a, b) => Buffer.compare(Buffer.from(a), Buffer.from(b)) === 0;
const { Room } = await import(pathToFileURL(file));

const SONGS = [["Desert Lights", 201], ["Paper Planets", 187], ["<b>Open</b> Windows", 198]];
globalThis.fetch = async (url) => {
  url = String(url);
  if (url.includes("youtubei/v1/search")) return Response.json({ x: SONGS.map(([t, d], i) => ({ videoRenderer: { videoId: `vid0000000${i}`, title: { simpleText: t }, lengthText: { simpleText: `${Math.floor(d / 60)}:${String(d % 60).padStart(2, "0")}` } } })) });
  if (url.includes("getChatMember")) return Response.json({ ok: true, result: { status: "member" } });
  return Response.json({ ok: true, result: { message_id: 1 } });
};
const store = new Map();
let on = true, r;
const pc = { send(raw) {
  const m = JSON.parse(raw), say = (x) => setTimeout(() => r.webSocketMessage(pc, JSON.stringify(x)), 5);
  if (m.type === "play") say({ type: "status", playing: m.track.id, position: 30, paused: false });
  if (m.type === "stop") say({ type: "ended", id: m.id, skipped: true });
  if (m.type === "shutdown") on = false;
  if (m.type === "own") say({ type: "search_result", id: m.id, ...(m.q ? { tracks: [{ url: "local:00112233445566aa", title: "Nora Vale - Mine", duration: 100 }] } : m.list ? { tracks: [{ url: "local:00112233445566aa", title: "Nora Vale - Mine", duration: 100 }] } : { lists: [{ name: "Road trip", count: 1 }] }) });
} };
r = new Room({ storage: { get: async (k) => store.get(k), put: async (k, v) => store.set(k, structuredClone(v)), getAlarm: async () => null, setAlarm: async () => {}, deleteAlarm: async () => {},
  list: async ({ prefix }) => new Map([...store].filter(([k]) => k.startsWith(prefix))), delete: async (ks) => ks.forEach((k) => store.delete(k)) },
  getWebSockets: () => (on ? [pc] : []), blockConcurrencyWhile: async (f) => f() }, { TELEGRAM_TOKEN: "x", PANEL_TOKEN: "owner-token", AGENT_KEY: "k" });
await new Promise((z) => setTimeout(z, 10));
Object.assign(r.s, { allowedChats: [-5], ownerChats: [1], agentV: 5, cooldown: 0, lists: { gaming: [{ title: "G", url: "https://x/g", duration: 9 }] } });
await r.add({ title: "Midnight Drive", url: "https://www.youtube.com/watch?v=abcdefghijk", duration: 254, requested_by: "Omar" });

createServer(async (q, a) => {
  const url = new URL(q.url, `http://${q.headers.host}`);
  if (url.pathname === "/who") {                             // what Telegram would hand to the page
    const p = { auth_date: String(Math.floor(Date.now() / 1000)), user: JSON.stringify({ id: Number(url.searchParams.get("id")), first_name: url.searchParams.get("name") }) };
    p.hash = createHmac("sha256", createHmac("sha256", "WebAppData").update("x").digest()).update(Object.keys(p).sort().map((k) => `${k}=${p[k]}`).join("\n")).digest("hex");
    return a.end(new URLSearchParams(p).toString());
  }
  const body = []; for await (const c of q) body.push(c);
  const res = await r.fetch(new Request(url, { method: q.method, headers: q.headers, ...(body.length ? { body: Buffer.concat(body) } : {}) }));
  a.writeHead(res.status, Object.fromEntries(res.headers));
  a.end(Buffer.from(await res.arrayBuffer()));
}).listen(Number(process.argv[2]));
