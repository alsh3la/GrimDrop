// Game details for Grim (GameInfoSources.cs): asks IGDB, GameBrain and GG.deals (prices) with RS's own keys, which stay here, and keeps the answers in D1.
// Only a signed-in device gets here. All are used on their free, non-commercial plans.
const DAY = 86_400_000;
const KEEP = 30 * DAY, KEEP_NOTHING = 7 * DAY;                  // an answer, and "no such game"
const KEEP_PRICE = 3 * 3_600_000;
const BRAIN_A_DAY = 40;                                        // GameBrain's free plan: 50 tokens a day, and a call can cost more than one

export const GAMES_TABLE = "games (ask TEXT PRIMARY KEY, body TEXT NOT NULL, at INTEGER NOT NULL)";

const FIELDS = "fields name, url, summary, first_release_date, genres.name, involved_companies.company.name, involved_companies.developer, "
  + "involved_companies.publisher, rating, rating_count, aggregated_rating, aggregated_rating_count, screenshots.image_id, cover.image_id, websites.*, external_games.*;";

class Trouble extends Error { constructor(status, error) { super(error); this.status = status; } }

const answer = (body, status = 200) => Response.json(body, { status, headers: { "Cache-Control": "no-store" } });

/** `path` is what comes after games/. `sql` is the service's. */
export async function games(env, sql, path, params) {
  try {
    const id = params.get("id"), steam = params.get("steam"), name = (params.get("name") || "").replace(/[\x00-\x1f"\\]/g, " ").trim().slice(0, 100);
    if ([id, steam].some((n) => n !== null && !/^\d{1,12}$/.test(n))) throw new Trouble(400, "bad-request");
    if (path === "igdb") {
      if (!env.TWITCH_ID || !env.TWITCH_SECRET) throw new Trouble(503, "no-key");
      const query = steam ? `${FIELDS} where external_games.uid = "${steam}" & external_games.external_game_source = 1; limit 10;`
        : id ? `${FIELDS} where id = ${id};`
        : name ? `search "${name}"; ${FIELDS} where version_parent = null; limit 15;` : null;
      if (!query) throw new Trouble(400, "bad-request");
      const found = await kept(sql, `igdb ${query}`, () => igdb(env, sql, query));
      // Both conditions above can be met by two different entries of a game, so the pair is checked here.
      return answer({ games: steam ? found.filter((g) => isSteam(g, steam)) : found });
    }
    if (path === "gamebrain") {
      if (!env.GAMEBRAIN_KEY) throw new Trouble(503, "no-key");
      if (!id && !name) throw new Trouble(400, "bad-request");
      const found = await kept(sql, id ? `gamebrain ${id}` : `gamebrain name ${name.toLowerCase()}`, async () => {
        const body = await brain(env, sql, id ? `games/${id}` : `games?${new URLSearchParams({ query: name, limit: "10", offset: "0", "generate-filter-options": "false" })}`);
        return id ? (body ? [body] : []) : (Array.isArray(body?.results) ? body.results : []);
      });
      return answer({ games: found });
    }
    if (path === "ggdeals") {
      if (!env.GGDEALS_KEY) throw new Trouble(503, "no-key");
      const slug = params.get("slug");
      if (!steam && !/^[a-z0-9-]{1,100}$/.test(slug ?? "")) throw new Trouble(400, "bad-request");
      const by = steam ? ["by-steam-app-id", "ids", steam] : ["by-slug", "slugs", slug];
      return answer({ games: await kept(sql, `ggdeals ${by[1]} ${by[2]}`, () => prices(env, ...by), KEEP_PRICE) });
    }
    throw new Trouble(404, "not-found");
  } catch (e) {
    if (!(e instanceof Trouble)) console.warn("games", e.message);
    return e instanceof Trouble ? answer({ error: e.message }, e.status) : answer({ error: "source-down" }, 502);
  }
}

const isSteam = (game, id) => (game.external_games || []).some((e) => e.uid === id && (e.external_game_source ?? e.category) === 1);

/** The saved answer, or a new one. */
async function kept(sql, ask, get, keep = null) {
  const old = await sql("SELECT body, at FROM games WHERE ask = ?", ask).first(), now = Date.now();
  if (old && now - old.at < (keep ?? (old.body === "[]" ? KEEP_NOTHING : KEEP))) return JSON.parse(old.body);
  const found = await get();
  await sql("DELETE FROM games WHERE at < ?", now - KEEP).run();
  await sql("INSERT OR REPLACE INTO games (ask, body, at) VALUES (?, ?, ?)", ask, JSON.stringify(found), now).run();
  return found;
}

async function igdb(env, sql, query) {
  for (const again of [false, true]) {
    const response = await fetch(`${env.IGDB_API ?? "https://api.igdb.com/v4"}/games`, { method: "POST", body: query,
      headers: { "Client-ID": env.TWITCH_ID, Authorization: `Bearer ${await twitch(env, sql, again)}`, Accept: "application/json" } });
    if (response.status === 401 && !again) continue;                             // the token was withdrawn: once more with a new one
    if (response.status === 401 || response.status === 403) throw new Trouble(503, "bad-key");
    if (response.status === 429) throw new Trouble(429, "limit");
    if (!response.ok) throw new Error(`IGDB answered ${response.status}`);
    const found = await response.json();
    return Array.isArray(found) ? found : [];
  }
}

/** IGDB is Twitch's: the ID and secret give a token that's good for about two months. */
async function twitch(env, sql, renew) {
  const old = renew ? null : await sql("SELECT body, at FROM games WHERE ask = 'twitch'").first();
  if (old) {
    const { token, until } = JSON.parse(old.body);
    if (until > Date.now()) return token;
  }
  const response = await fetch(env.TWITCH_TOKEN ?? "https://id.twitch.tv/oauth2/token", { method: "POST",
    body: new URLSearchParams({ client_id: env.TWITCH_ID, client_secret: env.TWITCH_SECRET, grant_type: "client_credentials" }) });
  if (response.status === 400 || response.status === 401 || response.status === 403) throw new Trouble(503, "bad-key");
  if (!response.ok) throw new Error(`Twitch answered ${response.status}`);
  const { access_token: token, expires_in: seconds } = await response.json();
  await sql("INSERT OR REPLACE INTO games (ask, body, at) VALUES ('twitch', ?, ?)", JSON.stringify({ token, until: Date.now() + seconds * 1000 - DAY }), Date.now()).run();
  return token;
}

/** US prices, as GG.deals has no region for Bahrain. */
async function prices(env, by, name, value) {
  const response = await fetch(`${env.GGDEALS_API ?? "https://api.gg.deals/v1"}/prices/${by}/?${new URLSearchParams({ [name]: value, key: env.GGDEALS_KEY, region: "us" })}`, { headers: { Accept: "application/json" } });
  if ([400, 401, 403].includes(response.status)) throw new Trouble(503, "bad-key");
  if (response.status === 429) throw new Trouble(429, "limit");
  if (!response.ok) throw new Error(`GG.deals answered ${response.status}`);
  const found = (await response.json())?.data?.[value];
  return found ? [found] : [];
}

async function brain(env, sql, path) {
  const now = Date.now(), today = `gamebrain-day ${new Date(now).toISOString().slice(0, 10)}`;
  const used = await sql("INSERT INTO games (ask, body, at) VALUES (?, '1', ?) ON CONFLICT (ask) DO UPDATE SET body = CAST(body AS INTEGER) + 1 RETURNING body", today, now).first("body");
  if (Number(used) > BRAIN_A_DAY) throw new Trouble(429, "limit");
  const response = await fetch(`${env.GAMEBRAIN_API ?? "https://api.gamebrain.co/v1"}/${path}`, { headers: { "x-api-key": env.GAMEBRAIN_KEY, Accept: "application/json" } });
  if (response.status === 404) return null;
  if (response.status === 401 || response.status === 403) throw new Trouble(503, "bad-key");
  if (response.status === 402 || response.status === 429) throw new Trouble(429, "limit");
  if (!response.ok) throw new Error(`GameBrain answered ${response.status}`);
  return response.json();
}
