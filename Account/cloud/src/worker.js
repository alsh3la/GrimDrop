// One login for all of RS's apps: a Cloudflare Worker with a D1 database and an R2 bucket (deploy with deploy.bat in Account\cloud).
//
// It keeps one account, the devices signed in, and for each app its own data (the bytes are in R2). It never sees the password or what is in the data:
// the app makes two keys from the password, sends one to sign in with, and locks the data with the other before it leaves the device.
// How an app does that is in Account\README.md.
//
// With Google connected it's different: Google can't open the lock, so the service keeps the account's key and gives it to whoever signs in with
// that one Google account. Then someone who gets into this Cloudflare account could read the data.
//
// An app can also ask Google to let it read the person's Drive. The key to that stays in the app; the service only adds the client secret, and keeps nothing.
import { games, GAMES_TABLE } from "./games.js";

const MAX_BYTES = 50_000_000;
const MAX_ALL = 5_000_000_000;                                // everything together: R2 is free up to 10 GB, and costs money above
const MAX_KEYS = 20, MAX_TRIES = 10, MAX_TRIES_ALL = 100, TRIES_MS = 15 * 60_000;
const GOOGLE_MS = 5 * 60_000;                                  // to finish at Google, and then to use the ticket
const DRIVE = "https://www.googleapis.com/auth/drive.readonly";
const APP = /^[a-z0-9-]{1,32}$/, KEY = /^[a-z0-9._-]{1,64}$/;

const json = (body, status = 200) => Response.json(body, { status, headers: { "Cache-Control": "no-store" } });
const no = (status, error) => json({ error }, status);
const hex = (buffer) => [...new Uint8Array(buffer)].map((b) => b.toString(16).padStart(2, "0")).join("");
const utf8 = (text) => new TextEncoder().encode(text);
const sha = async (text) => hex(await crypto.subtle.digest("SHA-256", utf8(text)));
const text = (value, max) => (typeof value === "string" && value.length > 0 && value.length <= max ? value : null);

const base64url = (bytes) => btoa(String.fromCharCode(...new Uint8Array(bytes))).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
const plain = (part) => new TextDecoder().decode(Uint8Array.from(atob(part.replaceAll("-", "+").replaceAll("_", "/")), (c) => c.charCodeAt(0)));

/** Where a revision is in R2. */
const place = (app, key, revision) => `${app}/${key}/${revision}`;

/** Compares two secrets without telling by the time it takes how much of them is right. */
async function same(a, b) {
  const [x, y] = await Promise.all([a, b].map((t) => crypto.subtle.digest("SHA-256", utf8(t))));
  return crypto.subtle.timingSafeEqual(x, y);
}

const TABLES = [
  "account (one INTEGER PRIMARY KEY CHECK (one = 1), name TEXT NOT NULL, salt TEXT NOT NULL, key TEXT NOT NULL, vault TEXT NOT NULL, recovery TEXT NOT NULL, spare TEXT NOT NULL)",
  "sessions (token TEXT PRIMARY KEY, app TEXT NOT NULL, device TEXT NOT NULL, made INTEGER NOT NULL)",
  "data (app TEXT NOT NULL, key TEXT NOT NULL, revision TEXT NOT NULL, about TEXT NOT NULL, size INTEGER NOT NULL, at INTEGER NOT NULL, PRIMARY KEY (app, key))",
  "google (one INTEGER PRIMARY KEY CHECK (one = 1), sub TEXT NOT NULL, email TEXT NOT NULL, open TEXT NOT NULL)",
  "tries (id TEXT PRIMARY KEY, who TEXT NOT NULL, at INTEGER NOT NULL)",
  GAMES_TABLE,
];
let ready = null;                                             // once for each running Worker

export default {
  async fetch(request, env) {
    const path = new URL(request.url).pathname;
    if (!path.startsWith("/v1/")) return new Response("Nothing to see here.", { status: 404 });
    if (!env.SETUP_CODE) return no(503, "not-set-up");
    ready ??= env.DB.batch(TABLES.map((t) => env.DB.prepare(`CREATE TABLE IF NOT EXISTS ${t}`)));
    try { await ready; } catch (e) { ready = null; throw e; }
    return new Service(env).answer(path.slice(4), request);
  },
};

const GUARDED = { signup: "signup", login: "login", recover: "recover", password: "password", reset: "reset",
  "google/login": "googleLogin", "google/signup": "googleSignup", "google/connect": "googleConnect" };

class Service {
  constructor(env) { this.env = env; }

  sql(query, ...values) { return this.env.DB.prepare(query).bind(...values); }

  async answer(path, request) {
    const who = request.headers.get("CF-Connecting-IP") || "?";
    if (request.method === "GET" && path === "google/start") return this.googleStart(new URL(request.url));
    if (request.method === "GET" && path === "google/back") return this.googleBack(new URL(request.url));
    if (request.method === "POST" && (path === "salt" || Object.hasOwn(GUARDED, path))) {
      let ask;
      try { ask = JSON.parse(await request.text()); } catch {}
      if (!ask || typeof ask !== "object") return no(400, "bad-request");
      return path === "salt" ? this.salt(ask) : this.guarded(who, () => this[GUARDED[path]](ask));
    }
    const token = /^Bearer ([0-9a-f]{64})$/.exec(request.headers.get("Authorization") || "")?.[1];
    const session = token && (await this.sql("SELECT token, app FROM sessions WHERE token = ?", await sha(token)).first());
    if (path === "google" && request.method === "GET" && !token) return json({ ready: this.googleReady, drive: this.googleReady });
    if (!session) return no(401, "signed-out");
    if (request.method === "POST" && path === "logout") {
      await this.sql("DELETE FROM sessions WHERE token = ?", session.token).run();
      return json({});
    }
    if (path === "google" && request.method === "GET") return json({ email: (await this.sql("SELECT email FROM google").first("email")) ?? null });
    if (path === "google" && request.method === "DELETE") { await this.sql("DELETE FROM google").run(); return json({}); }
    if (path.startsWith("google/drive") && request.method === "POST") {
      let ask;
      try { ask = JSON.parse(await request.text()); } catch {}
      if (!ask || typeof ask !== "object") return no(400, "bad-request");
      if (path === "google/drive") return this.driveConnect(ask, new URL(request.url).origin);
      if (path === "google/drive/refresh") return this.driveRefresh(ask);
    }
    if (path.startsWith("games/") && request.method === "GET") return games(this.env, this.sql.bind(this), path.slice(6), new URL(request.url).searchParams);
    const [, key, content] = /^data\/([^/]+)(\/content)?$/.exec(path) || [];
    if (!key || !KEY.test(key)) return no(404, "not-found");
    if (request.method === "GET") return content ? this.read(session.app, key) : this.about(session.app, key);
    if (request.method === "PUT" && !content) return this.write(session.app, key, request);
    if (request.method === "DELETE" && !content) { await this.remove(session.app, key); return json({}); }
    return no(405, "bad-request");
  }

  // ---- the account ----------------------------------------------------------------------------------------------

  /** Guessing is slow: 10 wrong ones in 15 minutes from one place, 100 from everywhere. Devices already signed in don't notice.
   *  A try is noted before it's checked, so many at once don't slip through, and taken back when it was right. */
  async guarded(who, check) {
    const id = crypto.randomUUID(), now = Date.now();
    const [, , count] = await this.env.DB.batch([
      this.sql("DELETE FROM tries WHERE at < ?", now - TRIES_MS),
      this.sql("INSERT INTO tries (id, who, at) VALUES (?, ?, ?)", id, who, now),
      this.sql("SELECT COUNT(*) AS everyone, SUM(who = ?) AS mine FROM tries", who),
    ]);
    const { everyone, mine } = count.results[0];
    const blocked = mine > MAX_TRIES || everyone > MAX_TRIES_ALL;
    const answer = blocked ? no(429, "too-many") : await check();
    if (blocked || (answer.status !== 401 && answer.status !== 403)) await this.sql("DELETE FROM tries WHERE id = ?", id).run();
    return answer;
  }

  /** Makes the account, once. The setup code from deploy.bat keeps strangers from doing it first. */
  async signup(ask) {
    if (!(await same(String(ask.setup), this.env.SETUP_CODE))) return no(403, "wrong-code");
    const name = text(ask.name, 64), keys = await this.keys(ask);
    if (!name || !keys) return no(400, "bad-request");
    const made = await this.sql("INSERT OR IGNORE INTO account (one, name, salt, key, vault, recovery, spare) VALUES (1, ?, ?, ?, ?, ?, ?)", name, ...keys).run();
    return made.meta.changes ? json({}, 201) : no(409, "exists");
  }

  /** What a password and a recovery code leave here: for each, a check that it's right, and the vault only it can open. */
  async keys(ask) {
    const [salt, key, vault, recovery, spare] = [text(ask.salt, 64), text(ask.key, 128), text(ask.vault, 512), text(ask.recovery, 128), text(ask.spare, 512)];
    return salt && key && vault && recovery && spare ? [salt, await sha(`${salt}:${key}`), vault, await sha(recovery), spare] : null;
  }

  async recovers(ask) {
    const account = await this.sql("SELECT name, recovery, spare FROM account").first();
    return (await same(await sha(String(ask.code)), account?.recovery ?? "")) && account.name === ask.name ? account : null;
  }

  /** The vault that the recovery code opens. */
  async recover(ask) {
    const account = await this.recovers(ask);
    return account ? json({ spare: account.spare }) : no(401, "wrong-recovery");
  }

  /** A new password, and a new recovery code: the old one works once. Every device has to sign in again. */
  async password(ask) {
    const account = await this.recovers(ask);
    if (!account) return no(401, "wrong-recovery");
    const keys = await this.keys(ask);
    if (!keys) return no(400, "bad-request");
    const [changed] = await this.env.DB.batch([
      this.sql("UPDATE account SET salt = ?, key = ?, vault = ?, recovery = ?, spare = ? WHERE recovery = ?", ...keys, account.recovery),
      this.sql("DELETE FROM sessions"),
    ]);
    return changed.meta.changes ? json({}) : no(401, "wrong-recovery");
  }

  /** For a name that doesn't exist, a salt that looks as real, and the same one every time. */
  async salt(ask) {
    const name = text(ask.name, 64);
    if (!name) return no(400, "bad-request");
    const mac = await crypto.subtle.importKey("raw", utf8(this.env.SETUP_CODE), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
    const made = new Uint8Array(await crypto.subtle.sign("HMAC", mac, utf8(`salt:${name}`))).slice(0, 16);
    const account = await this.sql("SELECT salt FROM account WHERE name = ?", name).first();
    return json({ salt: account?.salt ?? btoa(String.fromCharCode(...made)) });
  }

  async login(ask) {
    const device = text(ask.device, 100);
    if (!text(ask.name, 64) || !text(ask.key, 128) || !device || !APP.test(String(ask.app))) return no(400, "bad-request");
    const account = await this.knows(ask);
    return account ? json({ token: await this.session(ask.app, device), vault: account.vault }) : no(401, "wrong-login");
  }

  /** The account, when the name and the key made from the password are right. */
  async knows(ask) {
    const account = await this.sql("SELECT name, salt, key, vault FROM account").first();
    const right = await same(await sha(`${account?.salt}:${ask.key}`), account?.key ?? "");
    return right && account.name === ask.name ? account : null;
  }

  async session(app, device) {
    const token = hex(crypto.getRandomValues(new Uint8Array(32)));
    await this.sql("INSERT INTO sessions (token, app, device, made) VALUES (?, ?, ?, ?)", await sha(token), app, device, Date.now()).run();
    return token;
  }

  /** For when the password and the recovery code are both gone: everything goes, and a new account can be made. */
  async reset(ask) {
    if (!(await same(String(ask.setup), this.env.SETUP_CODE))) return no(403, "wrong-code");
    const { results } = await this.sql("SELECT app, key FROM data").all();
    for (const { app, key } of results) await this.remove(app, key);
    await this.env.DB.batch(["account", "google", "sessions", "data", "tries"].map((t) => this.sql(`DELETE FROM ${t}`)));
    return json({});
  }

  // ---- Google ---------------------------------------------------------------------------------------------------
  // The app opens google/start in the browser with a port it listens on and the SHA-256 of a secret it made. After Google, the browser brings a
  // ticket to that port on the same computer. The ticket only works together with the secret, so a link that someone else sent gets them nothing.

  get googleReady() { return !!(this.env.GOOGLE_ID && this.env.GOOGLE_SECRET); }

  /** Something only this service can have written, for a few minutes. `what` keeps a state from passing for a ticket. */
  async signed(what, value) {
    const body = base64url(utf8(JSON.stringify({ ...value, until: Date.now() + GOOGLE_MS })));
    return `${body}.${base64url(await this.mac(what, body))}`;
  }

  async verified(what, value) {
    const [body, mac] = String(value).split(".");
    if (!body || !mac || !(await same(mac, base64url(await this.mac(what, body))))) return null;
    const read = JSON.parse(plain(body));
    return read.until > Date.now() ? read : null;
  }

  async mac(what, body) {
    const key = await crypto.subtle.importKey("raw", utf8(this.env.GOOGLE_SECRET), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
    return crypto.subtle.sign("HMAC", key, utf8(`rs-account:${what}:${body}`));
  }

  async googleStart(url) {
    const port = Number(url.searchParams.get("port")), check = url.searchParams.get("check") ?? "";
    if (!Number.isInteger(port) || port < 1024 || port > 65535 || !/^[0-9a-f]{64}$/.test(check)) return no(400, "bad-request");
    if (!this.googleReady) return no(503, "no-google");
    const to = new URL(this.env.GOOGLE_AUTH ?? "https://accounts.google.com/o/oauth2/v2/auth");
    const drive = url.searchParams.get("for") === "drive";
    const state = await this.signed("state", { port, check, drive });
    for (const [key, value] of Object.entries({ client_id: this.env.GOOGLE_ID, redirect_uri: `${url.origin}/v1/google/back`, response_type: "code",
      // Google gives a lasting key (offline) only with a new consent.
      ...(drive ? { scope: DRIVE, access_type: "offline", prompt: "consent select_account" } : { scope: "openid email", prompt: "select_account", nonce: await sha(state) }), state })) to.searchParams.set(key, value);
    return Response.redirect(to.href, 302);
  }

  async googleBack(url) {
    const state = this.googleReady && (await this.verified("state", url.searchParams.get("state")));
    if (!state) return new Response("This sign-in is too old. Close this tab and start again in the app.", { status: 400 });
    const back = (key, value) => Response.redirect(`http://127.0.0.1:${state.port}/?${key}=${encodeURIComponent(value)}`, 302);
    const code = url.searchParams.get("code");
    if (!code) return back("error", "cancelled");
    // For Drive the app brings the code back itself, so that Google's keys never pass through the browser. Without the client secret it's worth nothing.
    if (state.drive) return back("ticket", await this.signed("drive", { code, check: state.check }));
    const answer = await this.googleToken({ code, redirect_uri: `${url.origin}/v1/google/back`, grant_type: "authorization_code" });
    if (!answer.ok) { console.warn("Google refused", answer.status, await answer.text()); return back("error", "google"); }
    // Straight from Google over https, so its signature needs no check; who it's for and when does.
    let who;
    try { who = JSON.parse(plain((await answer.json()).id_token.split(".")[1])); } catch {}
    const right = who && ["https://accounts.google.com", "accounts.google.com"].includes(who.iss) && who.aud === this.env.GOOGLE_ID
      && who.exp * 1000 > Date.now() && who.nonce === (await sha(url.searchParams.get("state"))) && text(who.sub, 255);
    if (!right) return back("error", "google");
    return back("ticket", await this.signed("ticket", { sub: who.sub, email: String(who.email ?? "").slice(0, 200), check: state.check }));
  }

  googleToken(ask) {
    return fetch(this.env.GOOGLE_TOKEN ?? "https://oauth2.googleapis.com/token", { method: "POST",
      body: new URLSearchParams({ ...ask, client_id: this.env.GOOGLE_ID, client_secret: this.env.GOOGLE_SECRET }) });
  }

  /** Reading Drive: Google's lasting key goes to the app, which keeps it. */
  async driveConnect(ask, origin) {
    const ticket = await this.ticket(ask, "drive");
    if (!ticket) return no(401, "old-ticket");
    const answer = await this.googleToken({ code: ticket.code, redirect_uri: `${origin}/v1/google/back`, grant_type: "authorization_code" });
    if (!answer.ok) { console.warn("Google refused Drive", answer.status, await answer.text()); return no(502, "google"); }
    const keys = await answer.json();
    if (!String(keys.scope).split(" ").includes(DRIVE)) return no(403, "no-drive");       // the person didn't tick it
    return keys.refresh_token ? json({ refresh: keys.refresh_token, access: keys.access_token, seconds: keys.expires_in }) : no(502, "google");
  }

  /** A new key for an hour. */
  async driveRefresh(ask) {
    const refresh = text(ask.refresh, 2048);
    if (!refresh || !this.googleReady) return no(400, "bad-request");
    const answer = await this.googleToken({ refresh_token: refresh, grant_type: "refresh_token" });
    const keys = await answer.json().catch(() => ({}));
    if (answer.ok && keys.access_token) return json({ access: keys.access_token, seconds: keys.expires_in });
    console.warn("Google refused a new Drive key", answer.status, keys.error);
    return keys.error === "invalid_grant" ? no(409, "drive-off") : no(502, "google");
  }

  /** What Google said, when the ticket comes from the app that asked. */
  async ticket(ask, what = "ticket") {
    if (!this.googleReady) return null;
    const ticket = await this.verified(what, ask.ticket);
    return ticket && (await same(await sha(String(ask.secret)), ticket.check)) ? ticket : null;
  }

  async googleLogin(ask) {
    const device = text(ask.device, 100), who = await this.ticket(ask);
    if (!device || !APP.test(String(ask.app))) return no(400, "bad-request");
    if (!who) return no(401, "old-ticket");
    const account = await this.sql("SELECT name, sub, open FROM account LEFT JOIN google ON google.one = account.one").first();
    if (!account) return no(404, "no-account");
    if (!account.sub) return no(409, "not-connected");
    if (!(await same(account.sub, who.sub))) return no(401, "wrong-google");
    return json({ token: await this.session(ask.app, device), name: account.name, open: account.open });
  }

  /** Makes the account with Google connected from the start. It has a recovery code like any other. */
  async googleSignup(ask) {
    if (!(await same(String(ask.setup), this.env.SETUP_CODE))) return no(403, "wrong-code");
    const who = await this.ticket(ask), open = text(ask.open, 64);
    if (!who) return no(401, "old-ticket");
    if (!open || !who.email) return no(400, "bad-request");
    const name = who.email.normalize("NFKC").toLowerCase().slice(0, 64);
    const made = await this.signup({ ...ask, name });
    if (made.status !== 201) return made;
    await this.link(who, open);
    return json({ name }, 201);
  }

  /** Google as a second way into an account that has a password. Asks for the password again, as this hands over the key. */
  async googleConnect(ask) {
    if (!(await this.knows(ask))) return no(401, "wrong-login");
    const who = await this.ticket(ask), open = text(ask.open, 64);
    if (!who) return no(401, "old-ticket");
    if (!open) return no(400, "bad-request");
    await this.link(who, open);
    return json({ email: who.email });
  }

  link(who, open) { return this.sql("INSERT OR REPLACE INTO google (one, sub, email, open) VALUES (1, ?, ?, ?)", who.sub, who.email, open).run(); }

  // ---- an app's data --------------------------------------------------------------------------------------------

  find(app, key) { return this.sql("SELECT revision, about, size, at FROM data WHERE app = ? AND key = ?", app, key).first(); }

  async about(app, key) {
    const found = await this.find(app, key);
    return found ? json(found) : no(404, "not-found");
  }

  async read(app, key) {
    const found = await this.find(app, key);
    const object = found && (await this.env.DATA.get(place(app, key, found.revision)));
    if (!object) return no(404, "not-found");
    return new Response(object.body, { headers: { "Content-Type": "application/octet-stream", "Cache-Control": "no-store", "X-Revision": found.revision } });
  }

  /** Only over the revision the app has seen (If-Match; "none" for the first), so two devices can't undo each other's work.
   *  Every revision is a new object, and counts only once it's noted in the database: a broken upload leaves the old one as it was. */
  async write(app, key, request) {
    const about = text(request.headers.get("X-About"), 4000), expected = request.headers.get("If-Match");
    if (!about || !expected) return no(400, "bad-request");
    const size = Number(request.headers.get("Content-Length") ?? NaN);
    if (!(size > 0)) return no(411, "bad-request");
    if (size > MAX_BYTES) return no(413, "too-big");
    if (((await this.find(app, key))?.revision ?? "none") !== expected) return no(412, "changed");
    if (expected === "none" && (await this.sql("SELECT COUNT(*) AS n FROM data WHERE app = ?", app).first("n")) >= MAX_KEYS) return no(409, "too-many-keys");
    if ((await this.sql("SELECT COALESCE(SUM(size), 0) AS n FROM data WHERE NOT (app = ? AND key = ?)", app, key).first("n")) + size > MAX_ALL) return no(507, "full");

    const next = { revision: crypto.randomUUID(), at: Date.now() };
    await this.env.DATA.put(place(app, key, next.revision), request.body);          // straight through, without holding it
    // One statement, so of two devices that got this far only one succeeds.
    const saved = await (expected === "none"
      ? this.sql("INSERT OR IGNORE INTO data (revision, about, size, at, app, key) VALUES (?, ?, ?, ?, ?, ?)", next.revision, about, size, next.at, app, key)
      : this.sql("UPDATE data SET revision = ?, about = ?, size = ?, at = ? WHERE app = ? AND key = ? AND revision = ?", next.revision, about, size, next.at, app, key, expected)
    ).run();
    const won = saved.meta.changes === 1;
    await this.drop(app, key, won ? expected : next.revision);
    return won ? json(next) : no(412, "changed");
  }

  async remove(app, key) {
    const gone = await this.sql("DELETE FROM data WHERE app = ? AND key = ? RETURNING revision", app, key).first();
    if (gone) await this.drop(app, key, gone.revision);
  }

  /** Deletes the bytes of one revision that no longer counts. Never by looking around: another device's upload may be on its way. */
  async drop(app, key, revision) {
    try { await this.env.DATA.delete(place(app, key, revision)); }
    catch (e) { console.warn("old data not deleted", e.message); }
  }
}
