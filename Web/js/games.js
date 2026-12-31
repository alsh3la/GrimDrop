// The Games page: every installed game and the ones Game Boost knows, a page for each, and their artwork.
"use strict";

let library = null;
const gamesView = { source: "all", text: "", sort: "played", look: "cover" };
try { if (localStorage.getItem("gamesLook") === "banner") gamesView.look = "banner"; } catch {}
let gameOpen = null;                                         // key of the game whose page is open
const GAME_SOURCES = { steam: "Steam", epic: "Epic", gog: "GOG", xbox: "Xbox", ea: "EA", ubisoft: "Ubisoft", battlenet: "Battle.net", riot: "Riot", added: "Added in Grim" };
const GAME_PAD = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 11h4M8 9v4"/><path d="M15 12h.01M18 10h.01"/><rect x="2.5" y="5.5" width="19" height="13" rx="5"/></svg>';
const PLAY_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M8 5l11 7-11 7z" fill="currentColor"/></svg>';
const DOWN_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 9l6 6 6-6"/></svg>';
const MORE_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12h.01M12 12h.01M19 12h.01" stroke-width="3"/></svg>';

function renderLibrary(msg) {
  library = msg;
  const all = msg.games || [], shown = all.filter((g) => !g.hidden), hidden = all.length - shown.length;
  const counts = shown.reduce((n, g) => ({ ...n, [g.source]: (n[g.source] || 0) + 1 }), {});
  if (gamesView.source === "hidden" ? !hidden : gamesView.source !== "all" && !counts[gamesView.source]) gamesView.source = "all";

  const chip = (id, name, n) => `<button class="chip${gamesView.source === id ? " active" : ""}" data-source="${id}" aria-pressed="${gamesView.source === id}">${name} <span class="n">${n}</span></button>`;
  const focused = $("games-filter").contains(document.activeElement) ? document.activeElement.dataset.source : null;
  $("games-filter").innerHTML = chip("all", "All", shown.length)
    + Object.keys(GAME_SOURCES).filter((s) => counts[s]).map((s) => chip(s, GAME_SOURCES[s], counts[s])).join("")
    + (hidden ? chip("hidden", "Hidden", hidden) : "");
  if (focused) $("games-filter").querySelector(`[data-source="${focused}"]`)?.focus();
  $("games-bar").classList.toggle("hidden", !all.length);

  $("games-scan").disabled = !!msg.busy;
  $("games-scan").textContent = msg.busy ? "Looking…" : "Look again";
  $("games-waiting").classList.toggle("hidden", !msg.waiting);
  const art = msg.artwork || {};
  $("games-status").textContent = art.busy ? "Finding artwork…" : art.problem || "";
  $("games-status").classList.toggle("hidden", !$("games-status").textContent);
  renderGameGrid();
  renderGamePage();
  if (!$("art").classList.contains("hidden")) renderArtDialog();
  renderArtSettings();
}

/** The banner: the games of the list below that have a background, one after the other, from the last played one. */
const banner = { games: [], key: null, timer: 0 };
const BANNER_SECONDS = 8;
function renderBanner(list) {
  banner.games = list.filter((g) => g.art?.background).sort((a, b) => b.playing - a.playing || (b.played || 0) - (a.played || 0) || a.name.localeCompare(b.name));
  const g = banner.games.find((v) => v.playing) || banner.games.find((v) => v.key === banner.key) || banner.games[0];
  $("games-banner").classList.toggle("hidden", !g);
  $("banner-prev").classList.toggle("hidden", banner.games.length < 2);
  $("banner-next").classList.toggle("hidden", banner.games.length < 2);
  if (g) showBanner(g); else banner.key = null;
}
function showBanner(g) {
  const top = $("games-top");
  banner.key = top.dataset.key = g.key;
  const html = `<img class="games-top-bg" alt="" src="${esc(g.art.background.url)}">
    <span class="games-top-text">${gameTitle(g, "b")}<span>${g.playing ? "Playing now" : g.played ? `Played ${gamePlayed(g.played)}` : GAME_SOURCES[g.source] || ""}</span></span>`;
  if (showBanner.html !== html) top.innerHTML = showBanner.html = html;
}
function turnBanner(by) {
  const at = banner.games.findIndex((g) => g.key === banner.key);
  if (banner.games.length > 1) showBanner(banner.games[(at + by + banner.games.length) % banner.games.length]);
}
/** Moves only while someone can see it: not in the tray, on another page, under the mouse, or while a game runs. */
function bannerMayMove() {
  return !document.hidden && $("games-top").offsetParent && !$("games-banner").matches(":hover, :focus-within")
    && !document.querySelector(".scrim:not(.hidden)") && !library?.games.some((g) => g.playing) && !matchMedia("(prefers-reduced-motion: reduce)").matches;
}
function restartBanner() {
  clearInterval(banner.timer);
  banner.timer = setInterval(() => { if (bannerMayMove()) turnBanner(1); }, BANNER_SECONDS * 1000);
}
restartBanner();
$("banner-prev").onclick = () => { turnBanner(-1); restartBanner(); };
$("banner-next").onclick = () => { turnBanner(1); restartBanner(); };

/** The logo when there is one; the name otherwise. */
const gameTitle = (g, tag) => (g.art?.logo ? `<${tag} class="game-logo"><img alt="${esc(g.name)}" src="${esc(g.art.logo.url)}"></${tag}>` : `<${tag} dir="auto">${esc(g.name)}</${tag}>`);

function renderGameGrid() {
  const text = gamesView.text.trim().toLowerCase();
  const list = (library.games || [])
    .filter((g) => (gamesView.source === "hidden" ? g.hidden : !g.hidden && (gamesView.source === "all" || g.source === gamesView.source)))
    .filter((g) => !text || g.name.toLowerCase().includes(text))
    .sort((a, b) => (gamesView.sort === "played" ? b.playing - a.playing || (b.played || 0) - (a.played || 0) : 0) || a.name.localeCompare(b.name, undefined, { numeric: true }));

  renderBanner(list);
  const focused = $("games-grid").contains(document.activeElement) ? document.activeElement.dataset.key : null;
  const look = gamesView.look;
  $("games-look").value = look;
  $("games-grid").classList.toggle("banners", look === "banner");
  const html = list.map((g) => {
    const picture = g.art?.[look];
    return `<button class="game-tile" data-key="${esc(g.key)}">
      <span class="game-cover${picture ? " has-art" : ""}">${picture ? `<img class="game-art" loading="lazy" alt="" src="${esc(picture.url)}">` : g.icon ? `<img alt="" src="${esc(g.icon)}">` : GAME_PAD}
        ${g.playing ? '<span class="app-tag playing">Playing</span>' : ""}</span>
      <b class="game-name" dir="auto">${esc(g.name)}</b>
      <span class="game-from">${GAME_SOURCES[g.source] || ""}${g.played && !g.playing ? ` · ${gamePlayed(g.played)}` : ""}</span>
    </button>`;
  }).join("");
  if (renderGameGrid.html !== html) { renderGameGrid.html = html; $("games-grid").innerHTML = html; }      // pictures don't blink
  if (focused) [...$("games-grid").children].find((t) => t.dataset.key === focused)?.focus();

  const empty = list.length ? "" : library.games?.length ? "No game matches."
    : library.busy ? "Looking for your games…"
    : library.waiting ? "" : library.scanned ? "No games found. Grim looks in Steam, Epic, GOG, Xbox, EA, Ubisoft, Battle.net and Riot. Add any other game with its .exe." : "Looking for your games…";
  $("games-empty").textContent = empty;
  $("games-empty").classList.toggle("hidden", !empty);
}

function gamePlayed(ms) {
  const day = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate());
  const at = new Date(ms), days = Math.round((day(new Date()) - day(at)) / 864e5);
  if (days <= 0) return "today";
  if (days === 1) return "yesterday";
  if (days < 7) return `${days} days ago`;
  return at.toLocaleDateString("en-GB", { day: "numeric", month: "short", ...(at.getFullYear() === new Date().getFullYear() ? {} : { year: "numeric" }) });
}

// MARK: Actions

$("games-filter").addEventListener("click", (e) => {
  const chip = e.target.closest("[data-source]");
  if (chip) { gamesView.source = chip.dataset.source; renderLibrary(library); }
});
$("games-search").addEventListener("input", (e) => { gamesView.text = e.target.value; if (library) renderGameGrid(); });
$("games-sort").addEventListener("change", (e) => { gamesView.sort = e.target.value; if (library) renderGameGrid(); });
$("games-look").addEventListener("change", (e) => {
  gamesView.look = e.target.value;
  try { localStorage.setItem("gamesLook", gamesView.look); } catch {}
  if (library) renderGameGrid();
});
$("games-top").onclick = () => openGamePage($("games-top").dataset.key);
$("games-scan").onclick = () => send("gamesScan", { again: true });
$("games-add").onclick = () => send("gamesAdd");

// Look when the page opens (if the last look is older than a minute).
let lastGamesLook = 0;
document.querySelector('[data-page="games"]').addEventListener("click", () => {
  closeGamePage();
  if (Date.now() - lastGamesLook > 60000 && !library?.busy) { lastGamesLook = Date.now(); send("gamesScan"); }
});

async function gameAction(g, act) {
  if (act === "boost") { goTo("boost"); openGameEditor(g.boost); }
  else if (act === "play") send("gamesPlay", { key: g.key });
  else if (act === "max") openMax(g);
  else if (act === "exe") send("gamesPickExe", { key: g.key });
  else if (act === "exe-auto") send("gamesForgetExe", { key: g.key });
  else if (act === "art") openArt(g.key);
  else if (act === "wrong") { if (gameInfo) openWrong(); }
  else if (act === "folder") send("gamesOpen", { key: g.key });
  else if (act === "hide") send("gamesHide", { key: g.key, on: !g.hidden });
  else if (await ask(`Remove “${g.name}” from Grim?`, "The game stays on your PC. Its Game Boost settings are forgotten.", "Remove", true)) send("gbRemoveGame", { path: g.boost });
}

function openGameMenu(tile, x, y) {
  const g = library?.games.find((v) => v.key === tile.dataset.key);
  if (!g) return;
  menu.innerHTML = `<div class="menu-title">${esc(g.name)}</div>
    ${g.start && !g.playing ? '<button data-act="play">Play</button><button data-act="max">Max performance…</button>' : ""}
    <button data-act="exe">Pick the .exe to play…</button>
    ${g.boost ? '<button data-act="boost">Choose apps to close</button>' : ""}
    <button data-act="art">Change artwork</button>
    <button data-act="folder">Open its folder</button>
    <button data-act="hide">${g.hidden ? "Show in the library" : "Hide from the library"}</button>
    ${g.source === "added" ? '<hr><button class="danger" data-act="remove">Remove from Grim</button>' : ""}`;
  menu.querySelectorAll("button").forEach((b) => (b.onclick = () => { hideMenu(); gameAction(g, b.dataset.act); }));
  menu.classList.remove("hidden");
  menu.style.left = Math.max(8, Math.min(x, innerWidth - menu.offsetWidth - 8)) + "px";
  menu.style.top = Math.max(8, Math.min(y, innerHeight - menu.offsetHeight - 8)) + "px";
  menu.querySelector("button").focus({ focusVisible: false });
}
$("games-grid").addEventListener("click", (e) => {
  const tile = e.target.closest(".game-tile");
  if (tile) openGamePage(tile.dataset.key);
});
$("games-grid").addEventListener("contextmenu", (e) => {
  const tile = e.target.closest(".game-tile");
  if (tile) { e.preventDefault(); openGameMenu(tile, e.clientX, e.clientY); }
});

// MARK: A game's page

let gamesScroll = 0;
function openGamePage(key) {
  if (!library?.games.some((g) => g.key === key)) return;
  gamesScroll = document.querySelector(".main").scrollTop;
  gameOpen = key;
  renderGamePage();
  openGameInfo(key);
  document.querySelector(".main").scrollTop = 0;
  $("game-back").focus({ focusVisible: false });
}
function closeGamePage() {
  if (!gameOpen) return;
  const key = gameOpen;
  gameOpen = null;
  closeGameInfo();
  renderGamePage();
  document.querySelector(".main").scrollTop = gamesScroll;
  [...$("games-grid").children].find((t) => t.dataset.key === key)?.focus({ preventScroll: true, focusVisible: false });
}

function renderGamePage() {
  const g = gameOpen && library?.games.find((v) => v.key === gameOpen);
  if (!g && gameOpen) { gameOpen = null; closeGameInfo(); }
  $("games-library").classList.toggle("hidden", !!g);
  document.querySelector("#page-games > .page-head").classList.toggle("hidden", !!g);
  $("game-page").classList.toggle("hidden", !g);
  if (!g) { $("game-page").innerHTML = ""; renderGamePage.html = ""; return; }
  const facts = [GAME_SOURCES[g.source], g.playing ? "Playing now" : g.played ? `Played ${gamePlayed(g.played)}` : "Not played yet as far as Grim knows", g.hidden ? "Hidden from the library" : ""];
  const html = `<button class="btn small" id="game-back">Back to all games</button>
    <div class="game-hero${g.art?.background ? "" : " plain"}">
      ${g.art?.background ? `<img class="game-hero-bg" alt="" src="${esc(g.art.background.url)}">` : ""}
      <div class="game-hero-in">
        ${g.art?.cover ? `<img class="game-hero-cover" alt="" src="${esc(g.art.cover.url)}">` : ""}
        <div class="game-hero-text">${gameTitle(g, "h1")}
          ${g.art?.logo ? `<div class="game-hero-name" dir="auto">${esc(g.name)}</div>` : ""}
          ${gameGenres() ? `<div class="game-hero-kind">${esc(gameGenres())}</div>` : ""}
          <div class="game-hero-facts">${facts.filter(Boolean).map(esc).join(" · ")}</div></div>
      </div>
    </div>
    <div class="btn-row game-actions">
      ${g.start ? `<div class="play-split"><button class="btn primary" data-act="play"${g.playing ? " disabled" : ""}>${PLAY_ICON}${g.playing ? "Playing" : "Play"}</button>
        <button class="btn primary" id="game-play-more" aria-haspopup="menu" aria-label="Ways to play" title="Ways to play">${DOWN_ICON}</button></div>`
      : '<button class="btn primary" data-act="exe">Pick the .exe to play…</button>'}
      <button class="btn" id="game-more" aria-haspopup="menu" aria-label="More" title="More">${MORE_ICON}</button>
    </div>
    ${g.start ? "" : `<div class="row-sub game-start">Grim doesn't know how to start this game. Pick its .exe once, and Play appears here.${g.exePicked ? ' <button class="link" data-act="exe-auto">Forget the .exe I picked</button>' : ""}</div>`}`;
  if (renderGamePage.html === html) return;
  const active = document.activeElement, focused = $("game-page").contains(active) ? active.id || active.dataset.act : null;
  $("game-page").innerHTML = renderGamePage.html = html;
  if (focused) [...$("game-page").querySelectorAll("button")].find((b) => b.id === focused || b.dataset.act === focused)?.focus({ focusVisible: false });
}

const artFrom = (a) => (a.source === "steamgriddb" ? `SteamGridDB${a.author ? `, by ${a.author}` : ""}` : a.source === "own" ? "your picture" : "Steam");

/** The two menus under a game's banner: ways to play it, and everything about its place in the library. */
function openGameButtonMenu(g, button) {
  const again = !menu.classList.contains("hidden") && gameMenuFor === button.id;
  hideMenu();
  if (again) return;
  const item = (act, text, sub = "", danger = false) => `<button role="menuitem" data-act="${act}"${danger ? ' class="danger"' : ""}>${text}${sub ? `<small>${esc(sub)}</small>` : ""}</button>`;
  const boost = g.boost ? item("boost", "Choose apps to close", "Game Boost closes them when this game starts") : "";
  menu.innerHTML = `<div class="game-menu" role="menu">${button.id === "game-play-more"
    ? (g.playing ? "" : item("max", "Max performance…", "Closes background apps and Grim while you play"))
      + item("exe", "Pick the .exe to play…", `Play now starts it with ${g.start}`)
      + (g.exePicked ? item("exe-auto", "Forget the .exe I picked") : "") + boost
    : (g.start ? "" : boost) + item("art", "Change artwork") + (gameInfoOf() ? item("wrong", "Wrong game?", gameInfoOf()) : "") + item("folder", "Open its folder")
      + item("hide", g.hidden ? "Show in the library" : "Hide from the library")
      + (g.source === "added" ? "<hr>" + item("remove", "Remove from Grim", "", true) : "")}</div>`;
  menu.querySelectorAll("button").forEach((b) => (b.onclick = () => { hideMenu(); $(button.id)?.focus({ focusVisible: false }); gameAction(g, b.dataset.act); }));
  menu.style.minWidth = "";
  menu.classList.remove("hidden");
  gameMenuFor = button.id;
  const r = (button.closest(".play-split") || button).getBoundingClientRect();
  menu.style.left = Math.max(8, Math.min(r.left, innerWidth - menu.offsetWidth - 8)) + "px";
  menu.style.top = Math.max(8, Math.min(r.bottom + 6, innerHeight - menu.offsetHeight - 8)) + "px";
  menu.querySelector("button").focus({ focusVisible: false });
}
let gameMenuFor = null;                                      // id of the button whose menu opened last
// Before the page's own Escape, which would also leave the game's page.
menu.addEventListener("keydown", (e) => {
  if (!menu.querySelector(".game-menu")) return;
  const all = [...menu.querySelectorAll("button")], at = all.indexOf(document.activeElement);
  if (e.key === "Escape") { e.stopPropagation(); hideMenu(); $(gameMenuFor)?.focus(); }
  else if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); all[(at + (e.key === "ArrowDown" ? 1 : -1) + all.length) % all.length].focus(); }
});

$("game-page").addEventListener("click", (e) => {
  if (e.target.closest("#game-back")) return closeGamePage();
  const act = e.target.closest("[data-act]")?.dataset.act, g = library.games.find((v) => v.key === gameOpen);
  const more = e.target.closest("[aria-haspopup]");
  if (more && g) { e.stopPropagation(); return openGameButtonMenu(g, more); }      // a click that reaches the document closes the menu
  if (act && g) gameAction(g, act);
});

// MARK: Max performance

let max = null;                                              // { key, apps, going, back }
function openMax(g) {
  max = { key: g.key, apps: null, going: false, back: document.activeElement };
  $("max-title").textContent = `Max performance: ${g.name}`;
  $("max-note").textContent = pt?.on ? "Your shutdown timer ends when Grim closes." : "";
  renderMax();
  $("max").classList.remove("hidden");
  $("max-cancel").focus({ focusVisible: false });
  send("gamesMaxList", { key: g.key });
}
function closeMax() {
  if (!max || max.going) return;
  const back = max.back;
  max = null;
  $("max").classList.add("hidden");
  back?.focus?.({ focusVisible: false });
}
function maxListed(m) {
  if (!max || m.key !== max.key || max.going) return;
  max.apps = m.apps;
  renderMax();
}
function maxEnded(m) {
  if (max) { max.going = false; closeMax(); }
  if (m.text) toast(m.text);
}
function renderMax() {
  const apps = max.apps;
  $("max-list").innerHTML = !apps ? '<div class="p-empty">Looking for running apps…</div>'
    : !apps.length ? '<div class="p-empty">No background apps to close. Only Grim closes.</div>'
    : apps.map((a) => `<label class="app-row"><input type="checkbox" data-id="${esc(a.id)}"${a.keep ? "" : " checked"}>
        <span class="app-icon">${a.icon ? `<img alt="" src="${esc(a.icon)}">` : esc(a.name.charAt(0).toUpperCase())}</span>
        <span class="app-body"><div class="app-name">${esc(a.name)}</div><div class="app-sub">${esc(a.category)}</div></span>
        <span class="app-mem">${a.memory ? size(a.memory) : ""}</span></label>`).join("");
  $("max-list").classList.toggle("off", max.going);
  $("max-go").disabled = !apps || max.going;
  $("max-cancel").disabled = max.going;
}
$("max-list").addEventListener("change", (e) => {
  const app = max?.apps?.find((a) => a.id === e.target.dataset.id);
  if (app) app.keep = !e.target.checked;
});
$("max-cancel").onclick = closeMax;
$("max-go").onclick = () => {
  max.going = true;
  renderMax();
  $("max-note").textContent = "Closing apps and starting the game. Grim closes when the game runs. An app that asks to save stays open.";
  send("gamesMax", { key: max.key, close: max.apps.filter((a) => !a.keep).map((a) => a.id), keep: max.apps.filter((a) => a.keep).map((a) => a.id) });
};
$("max").addEventListener("mousedown", (e) => { if (e.target.id === "max") closeMax(); });

// MARK: Choosing artwork

let art = null;                                              // { key, kind, items, busy, note, back }
function openArt(key) {
  const g = library.games.find((v) => v.key === key);
  if (!g) return;
  art = { key, kind: "cover", items: [], busy: false, note: "", back: document.activeElement };
  $("art-title").textContent = g.name;
  $("art-text").value = g.name;
  $("art").classList.remove("hidden");
  findArt();
  $("art-kind").querySelector("button").focus({ focusVisible: false });
}
function closeArt() {
  if (!art) return;
  const back = art.back;
  art = null;
  $("art").classList.add("hidden");
  $("art-list").innerHTML = renderArtDialog.html = "";
  send("artStop");
  back?.focus?.({ focusVisible: false });
}
function findArt() {
  Object.assign(art, { items: [], busy: true, note: "" });
  send("artFind", { key: art.key, kind: art.kind, text: $("art-text").value });
  renderArtDialog();
}
function artFound(m) {
  if (!art || m.key !== art.key || m.kind !== art.kind) return;
  Object.assign(art, { items: m.items, busy: m.busy, note: m.note || "" });
  renderArtDialog();
}
function artPicked(m) {
  if (m.error) { if (art?.key === m.key) { art.note = m.error; renderArtDialog(); } else toast(m.error); }
}
function renderArtDialog() {
  if (!art) return;
  const g = library.games.find((v) => v.key === art.key);
  if (!g) return closeArt();
  const now = g.art?.[art.kind];
  document.querySelectorAll("#art-kind .seg-btn").forEach((b) => {
    b.classList.toggle("active", b.dataset.kind === art.kind);
    b.setAttribute("aria-pressed", b.dataset.kind === art.kind);
  });
  $("art-auto").disabled = !now?.picked;
  const html = (now ? `<div class="art-item now"><img alt="" src="${esc(now.url)}"><span>${esc(`${now.picked ? "In use, chosen by you" : "In use, automatic"} · ${artFrom(now)}`)}</span></div>` : "")
    + art.items.map((i) => `<button class="art-item" data-id="${i.id}" title="${esc(i.title || "")}"><img loading="lazy" alt="${esc(i.title || "Picture")}" src="${esc(i.url)}">
      <span dir="auto">${esc([i.title, artFrom(i)].filter(Boolean).join(" · "))}</span></button>`).join("");
  $("art-list").className = "art-list " + art.kind;
  if (renderArtDialog.html !== html) $("art-list").innerHTML = renderArtDialog.html = html;
  $("art-note").textContent = art.note || (art.busy ? "Searching…" : "");
}

$("art-kind").addEventListener("click", (e) => {
  const b = e.target.closest("[data-kind]");
  if (b && art) { art.kind = b.dataset.kind; $("art-list").scrollTop = 0; findArt(); }
});
$("art-find").addEventListener("submit", (e) => { e.preventDefault(); if (art) findArt(); });
$("art-list").addEventListener("click", (e) => {
  const item = e.target.closest("[data-id]");
  if (item) { send("artPick", { key: art.key, id: +item.dataset.id }); $("art-list").scrollTop = 0; }
});
$("art-file").onclick = () => send("artFile", { key: art.key, kind: art.kind });
$("art-auto").onclick = () => send("artAuto", { key: art.key, kind: art.kind });
$("art-close").onclick = closeArt;
$("art").addEventListener("mousedown", (e) => { if (e.target.id === "art") closeArt(); });

// MARK: Artwork settings

function renderArtSettings() {
  const a = library?.artwork || {};
  $("art-online").checked = a.online !== false;
  $("art-key-forget").classList.toggle("hidden", !a.key);
  $("art-key").placeholder = a.key ? "A key is saved" : "Your key";
}
function closeArtSettings() {
  $("art-set").classList.add("hidden");
  $("art-key").value = "";
  $("games-art").focus({ focusVisible: false });
}
function artKeySaved(m) {
  $("art-key-save").disabled = false;
  $("art-key-note").textContent = m.error || (library?.artwork?.key ? "Key saved. Grim looks for the missing pictures." : "Key forgotten.");
  if (!m.error) $("art-key").value = "";
}
$("games-art").onclick = () => {
  $("art-key-note").textContent = "";
  renderArtSettings();
  $("art-set").classList.remove("hidden");
  $("art-online").focus({ focusVisible: false });
};
$("art-online").addEventListener("change", (e) => send("artOnline", { on: e.target.checked }));
$("art-key-form").addEventListener("submit", (e) => {
  e.preventDefault();
  const value = $("art-key").value.trim();
  if (!value) return;
  $("art-key-save").disabled = true;
  $("art-key-note").textContent = "Checking the key…";
  send("artKey", { value });
});
$("art-key-forget").onclick = () => send("artKey", { value: "" });
$("art-key-page").onclick = () => send("artKeyPage");
$("art-set-close").onclick = closeArtSettings;
$("art-set").addEventListener("mousedown", (e) => { if (e.target.id === "art-set") closeArtSettings(); });

document.addEventListener("keydown", (e) => {
  if (e.key !== "Escape" || !menu.classList.contains("hidden")) return;
  if (max) closeMax();
  else if (art) closeArt();
  else if (shot) closeShot();
  else if (wrong) closeWrong();
  else if (!$("art-set").classList.contains("hidden")) closeArtSettings();
  else if (gameOpen && !document.querySelector(".scrim:not(.hidden)") && !$("page-games").classList.contains("hidden")) closeGamePage();
});
