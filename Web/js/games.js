// The Games page: every installed game, and the ones Game Boost knows.
"use strict";

let library = null;
const gamesView = { source: "all", text: "", sort: "played" };
const GAME_SOURCES = { steam: "Steam", epic: "Epic", gog: "GOG", xbox: "Xbox", added: "Added in Grim" };
const GAME_PAD = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 11h4M8 9v4"/><path d="M15 12h.01M18 10h.01"/><rect x="2.5" y="5.5" width="19" height="13" rx="5"/></svg>';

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
  renderGameGrid();
}

function renderGameGrid() {
  const text = gamesView.text.trim().toLowerCase();
  const list = (library.games || [])
    .filter((g) => (gamesView.source === "hidden" ? g.hidden : !g.hidden && (gamesView.source === "all" || g.source === gamesView.source)))
    .filter((g) => !text || g.name.toLowerCase().includes(text))
    .sort((a, b) => (gamesView.sort === "played" ? b.playing - a.playing || (b.played || 0) - (a.played || 0) : 0) || a.name.localeCompare(b.name, undefined, { numeric: true }));

  const focused = $("games-grid").contains(document.activeElement) ? document.activeElement.dataset.key : null;
  $("games-grid").innerHTML = list.map((g) => `<button class="game-tile" data-key="${esc(g.key)}" aria-haspopup="menu">
      <span class="game-cover">${g.icon ? `<img alt="" src="${esc(g.icon)}">` : GAME_PAD}<b dir="auto">${esc(g.name)}</b>
        ${g.playing ? '<span class="app-tag playing">Playing</span>' : ""}</span>
      <span class="game-from">${GAME_SOURCES[g.source] || ""}${g.played && !g.playing ? ` · ${gamePlayed(g.played)}` : ""}</span>
    </button>`).join("");
  if (focused) [...$("games-grid").children].find((t) => t.dataset.key === focused)?.focus();

  const empty = list.length ? "" : library.games?.length ? "No game matches."
    : library.busy ? "Looking for your games…"
    : library.waiting ? "" : library.scanned ? "No games found. Grim looks in Steam, Epic, GOG and Xbox. Add any other game with its .exe." : "Looking for your games…";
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
$("games-scan").onclick = () => send("gamesScan");
$("games-add").onclick = () => send("gamesAdd");

// Look when the page opens (if the last look is older than a minute).
let lastGamesLook = 0;
document.querySelector('[data-page="games"]').addEventListener("click", () => {
  if (Date.now() - lastGamesLook > 60000 && !library?.busy) { lastGamesLook = Date.now(); send("gamesScan"); }
});

function openGameMenu(tile, x, y) {
  const g = library?.games.find((v) => v.key === tile.dataset.key);
  if (!g) return;
  menu.innerHTML = `<div class="menu-title">${esc(g.name)}</div>
    ${g.boost ? '<button data-act="boost">Choose apps to close</button>' : ""}
    <button data-act="folder">Open its folder</button>
    <button data-act="hide">${g.hidden ? "Show in the library" : "Hide from the library"}</button>
    ${g.source === "added" ? '<hr><button class="danger" data-act="remove">Remove from Grim</button>' : ""}`;
  menu.querySelectorAll("button").forEach((b) => (b.onclick = async () => {
    hideMenu();
    if (b.dataset.act === "boost") { goTo("boost"); openGameEditor(g.boost); }
    else if (b.dataset.act === "folder") send("gamesOpen", { key: g.key });
    else if (b.dataset.act === "hide") send("gamesHide", { key: g.key, on: !g.hidden });
    else if (await ask(`Remove “${g.name}” from Grim?`, "The game stays on your PC. Its Game Boost settings are forgotten.", "Remove", true)) send("gbRemoveGame", { path: g.boost });
  }));
  menu.classList.remove("hidden");
  menu.style.left = Math.max(8, Math.min(x, innerWidth - menu.offsetWidth - 8)) + "px";
  menu.style.top = Math.max(8, Math.min(y, innerHeight - menu.offsetHeight - 8)) + "px";
  menu.querySelector("button").focus({ focusVisible: false });
}
$("games-grid").addEventListener("click", (e) => {
  const tile = e.target.closest(".game-tile");
  if (!tile) return;
  e.stopPropagation();                                      // the page closes menus on a click
  const r = tile.getBoundingClientRect();
  openGameMenu(tile, e.detail ? e.clientX : r.left + 12, e.detail ? e.clientY : r.top + 40);
});
$("games-grid").addEventListener("contextmenu", (e) => {
  const tile = e.target.closest(".game-tile");
  if (tile) { e.preventDefault(); openGameMenu(tile, e.clientX, e.clientY); }
});
