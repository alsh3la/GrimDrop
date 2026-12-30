// The account service's game details (Account/cloud/src/games.js) with a fake IGDB, Twitch and GameBrain, on a real SQLite.
//   node --test tests/games.test.mjs
import test from "node:test";
import assert from "node:assert/strict";
import { DatabaseSync } from "node:sqlite";
import { readFileSync } from "node:fs";

const { games, GAMES_TABLE } = await import("data:text/javascript," + encodeURIComponent(readFileSync(new URL("../Account/cloud/src/games.js", import.meta.url), "utf8")));
const KEYS = { TWITCH_ID: "id", TWITCH_SECRET: "secret", GAMEBRAIN_KEY: "brain-key", GGDEALS_KEY: "gg-key" };
const PORTAL = { id: 72, name: "Portal 2", external_games: [{ uid: "620", external_game_source: 1 }] };

function service(env = KEYS, reply = {}) {
  const db = new DatabaseSync(":memory:"), asked = [];
  db.exec(`CREATE TABLE ${GAMES_TABLE}`);
  const sql = (query, ...values) => {
    const s = db.prepare(query);
    return { first: async (column) => { const row = s.get(...values) ?? null; return column && row ? row[column] : row; }, run: async () => s.run(...values) };
  };
  globalThis.fetch = async (url, o = {}) => {
    const where = new URL(url).host;
    asked.push({ where, url: String(url), body: String(o.body ?? ""), headers: o.headers ?? {} });
    const custom = reply[where]?.(asked.filter((a) => a.where === where).length, asked.at(-1));
    if (custom) return custom;
    if (where === "id.twitch.tv") return Response.json({ access_token: `token${asked.filter((a) => a.where === where).length}`, expires_in: 5e6 });
    if (where === "api.igdb.com") return Response.json([PORTAL, { id: 9, name: "Other", external_games: [{ uid: "620", external_game_source: 5 }] }]);
    return Response.json(url.includes("/games?") ? { results: [{ id: 5, name: "Fan Game" }] } : { id: 5, name: "Fan Game" });
  };
  const ask = async (path) => { const u = new URL("http://x/" + path), r = await games(env, sql, u.pathname.slice(1), u.searchParams); return [r.status, await r.json()]; };
  return { ask, asked, db };
}

test("by Steam number: only the entry that is this game, asked once", async () => {
  const s = service();
  assert.deepEqual(await s.ask("igdb?steam=620"), [200, { games: [PORTAL] }]);
  await s.ask("igdb?steam=620");
  assert.equal(s.asked.length, 2);
  assert.equal(s.asked[1].headers.Authorization, "Bearer token1");
  assert.match(s.asked[1].body, /external_games.uid = "620"/);
});

test("a name can't change the question", async () => {
  const s = service();
  await s.ask(`igdb?name=${encodeURIComponent('a"; fields secret; where id = 1; \\ "')}`);
  const body = s.asked.at(-1).body;
  assert.equal(body.split('"').length, 3);
  assert.ok(!body.includes("\\"));
  for (const bad of ["igdb?id=1;x", "igdb?steam=", "igdb", "gamebrain?id=../x"]) assert.equal((await s.ask(bad))[0], 400, bad);
  assert.equal((await s.ask("else?id=1"))[0], 404);
});

test("without keys, or with wrong ones", async () => {
  assert.deepEqual(await service({}).ask("igdb?id=1"), [503, { error: "no-key" }]);
  assert.deepEqual(await service({}).ask("gamebrain?id=1"), [503, { error: "no-key" }]);
  assert.deepEqual(await service(KEYS, { "id.twitch.tv": () => new Response("{}", { status: 403 }) }).ask("igdb?id=1"), [503, { error: "bad-key" }]);
});

test("a withdrawn token is replaced once", async () => {
  const s = service(KEYS, { "api.igdb.com": (n) => n === 1 && new Response("", { status: 401 }) });
  assert.equal((await s.ask("igdb?id=72"))[0], 200);
  assert.equal(s.asked.at(-1).headers.Authorization, "Bearer token2");
  const never = service(KEYS, { "api.igdb.com": () => new Response("", { status: 401 }) });
  assert.deepEqual(await never.ask("igdb?id=72"), [503, { error: "bad-key" }]);
  assert.equal(never.asked.filter((a) => a.where === "api.igdb.com").length, 2);
});

test("trouble isn't kept, answers are renewed after a month", async () => {
  let down = true;
  const s = service(KEYS, { "api.igdb.com": () => down && new Response("", { status: 500 }) });
  assert.deepEqual(await s.ask("igdb?id=72"), [502, { error: "source-down" }]);
  down = false;
  assert.equal((await s.ask("igdb?id=72"))[0], 200);
  const before = s.asked.length;
  s.db.exec(`UPDATE games SET at = at - ${31 * 864e5} WHERE ask LIKE 'igdb%'`);
  await s.ask("igdb?id=72");
  assert.equal(s.asked.length, before + 1);
});

test("prices, kept for three hours", async () => {
  const price = { title: "Portal 2", url: "https://gg.deals/game/portal-2/", prices: { currentRetail: "9.99", currency: "USD" } };
  const s = service(KEYS, { "api.gg.deals": () => Response.json({ success: true, data: { 620: price, fortnite: null } }) });
  assert.deepEqual(await s.ask("ggdeals?steam=620"), [200, { games: [price] }]);
  assert.match(s.asked[0].url, /by-steam-app-id\/\?ids=620&key=gg-key/);
  assert.deepEqual(await s.ask("ggdeals?slug=fortnite"), [200, { games: [] }]);
  await s.ask("ggdeals?steam=620");
  assert.equal(s.asked.length, 2);
  s.db.exec(`UPDATE games SET at = at - ${4 * 36e5}`);
  await s.ask("ggdeals?steam=620");
  assert.equal(s.asked.length, 3);
  for (const bad of ["ggdeals", "ggdeals?slug=a/b", "ggdeals?slug=A"]) assert.equal((await s.ask(bad))[0], 400, bad);
  assert.deepEqual(await service({}).ask("ggdeals?steam=620"), [503, { error: "no-key" }]);
  assert.deepEqual(await service(KEYS, { "api.gg.deals": () => new Response("", { status: 429 }) }).ask("ggdeals?steam=620"), [429, { error: "limit" }]);
});

test("GameBrain: the day's questions are limited, saved answers still come", async () => {
  const s = service();
  assert.deepEqual(await s.ask("gamebrain?name=Fan"), [200, { games: [{ id: 5, name: "Fan Game" }] }]);
  assert.equal(s.asked[0].headers["x-api-key"], "brain-key");
  for (let i = 1; i < 40; i++) assert.equal((await s.ask(`gamebrain?id=${i}`))[0], 200);
  assert.deepEqual(await s.ask("gamebrain?id=1000"), [429, { error: "limit" }]);
  assert.equal(s.asked.length, 40);
  assert.equal((await s.ask("gamebrain?name=fan"))[0], 200);
  assert.deepEqual(await service(KEYS, { "api.gamebrain.co": () => new Response("", { status: 402 }) }).ask("gamebrain?id=1"), [429, { error: "limit" }]);
});
