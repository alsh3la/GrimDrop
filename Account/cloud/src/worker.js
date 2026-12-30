// One login for all of RS's apps: a Cloudflare Worker with a D1 database and an R2 bucket (deploy with deploy.bat in Account\cloud).
//
// It keeps one account, the devices signed in, and for each app its own data (the bytes are in R2). It never sees the password or what is in the data:
// the app makes two keys from the password, sends one to sign in with, and locks the data with the other before it leaves the device.
// How an app does that is in Account\README.md.
const MAX_BYTES = 50_000_000;
const MAX_ALL = 5_000_000_000;                                // everything together: R2 is free up to 10 GB, and costs money above
const MAX_KEYS = 20, MAX_TRIES = 10, MAX_TRIES_ALL = 100, TRIES_MS = 15 * 60_000;
const APP = /^[a-z0-9-]{1,32}$/, KEY = /^[a-z0-9._-]{1,64}$/;

const json = (body, status = 200) => Response.json(body, { status, headers: { "Cache-Control": "no-store" } });
const no = (status, error) => json({ error }, status);
const hex = (buffer) => [...new Uint8Array(buffer)].map((b) => b.toString(16).padStart(2, "0")).join("");
const utf8 = (text) => new TextEncoder().encode(text);
const sha = async (text) => hex(await crypto.subtle.digest("SHA-256", utf8(text)));
const text = (value, max) => (typeof value === "string" && value.length > 0 && value.length <= max ? value : null);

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
  "tries (id TEXT PRIMARY KEY, who TEXT NOT NULL, at INTEGER NOT NULL)",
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

class Service {
  constructor(env) { this.env = env; }

  sql(query, ...values) { return this.env.DB.prepare(query).bind(...values); }

  async answer(path, request) {
    const who = request.headers.get("CF-Connecting-IP") || "?";
    if (request.method === "POST" && ["signup", "salt", "login", "recover", "password", "reset"].includes(path)) {
      let ask;
      try { ask = JSON.parse(await request.text()); } catch {}
      if (!ask || typeof ask !== "object") return no(400, "bad-request");
      return path === "salt" ? this.salt(ask) : this.guarded(who, () => this[path](ask));
    }
    const token = /^Bearer ([0-9a-f]{64})$/.exec(request.headers.get("Authorization") || "")?.[1];
    const session = token && (await this.sql("SELECT token, app FROM sessions WHERE token = ?", await sha(token)).first());
    if (!session) return no(401, "signed-out");
    if (request.method === "POST" && path === "logout") {
      await this.sql("DELETE FROM sessions WHERE token = ?", session.token).run();
      return json({});
    }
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
    const [name, key, device] = [text(ask.name, 64), text(ask.key, 128), text(ask.device, 100)];
    if (!name || !key || !device || !APP.test(String(ask.app))) return no(400, "bad-request");
    const account = await this.sql("SELECT name, salt, key, vault FROM account").first();
    const right = await same(await sha(`${account?.salt}:${key}`), account?.key ?? "");
    if (!right || account.name !== name) return no(401, "wrong-login");
    const token = hex(crypto.getRandomValues(new Uint8Array(32)));
    await this.sql("INSERT INTO sessions (token, app, device, made) VALUES (?, ?, ?, ?)", await sha(token), ask.app, device, Date.now()).run();
    return json({ token, vault: account.vault });
  }

  /** For when the password and the recovery code are both gone: everything goes, and a new account can be made. */
  async reset(ask) {
    if (!(await same(String(ask.setup), this.env.SETUP_CODE))) return no(403, "wrong-code");
    const { results } = await this.sql("SELECT app, key FROM data").all();
    for (const { app, key } of results) await this.remove(app, key);
    await this.env.DB.batch(["account", "sessions", "data", "tries"].map((t) => this.sql(`DELETE FROM ${t}`)));
    return json({});
  }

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
