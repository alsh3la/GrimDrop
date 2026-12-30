// The details on a game's page: what it is, screenshots, scores, PC requirements and links. Also "Wrong game?".
"use strict";

let gameInfo = null;                                         // what C# last sent for the open page
// Which parts are open, for every game alike. The long ones start closed.
const giOpen = { price: true, shots: true, about: false, needs: false };
try { Object.assign(giOpen, JSON.parse(localStorage.getItem("gameInfoOpen"))); } catch {}
const giFold = (id, title, html, look = "") => `<details class="gi-fold${look}" data-fold="${id}"${giOpen[id] ? " open" : ""}><summary data-fold="${id}"><h2>${title}</h2></summary>${html}</details>`;

function openGameInfo(key) {
  gameInfo = null;
  $("game-info").innerHTML = drawGameInfo.html = "";
  $("game-info").classList.remove("hidden");
  send("giOpen", { key });
}
function closeGameInfo() {
  gameInfo = null;
  $("game-info").classList.add("hidden");
  $("game-info").innerHTML = drawGameInfo.html = "";
  closeShot();
  closeWrong();
  send("giClose");
}
function gameInfoCame(m) {
  if (m.key !== gameOpen) return;
  gameInfo = m;
  drawGameInfo();
  renderGamePage();                                          // its genres are in the banner
  if (wrong) $("gi-auto").disabled = !m.fixed;
}

const infoLink = (l) => `<button class="link" data-url="${esc(l.url)}">${esc(l.name)}</button>`;

function drawPrice(p) {
  if (!p) return "";
  const money = (n) => (+n === 0 ? "Free" : new Intl.NumberFormat("en-US", { style: "currency", currency: p.currency }).format(+n));
  const row = (name, now, low) => (now === null ? "" : `<div><span>${name}${low === null ? "" : `<small>Lowest ever ${money(low)}</small>`}</span><b>${money(now)}</b></div>`);
  return giFold("price", "Where to buy", `<div class="gi-prices">${row("Official stores", p.stores, p.storesLow)}${row("Key shops", p.keyshops, p.keyshopsLow)}
    <button class="btn" data-url="${esc(p.url)}">See the deals on GG.deals</button>
    <small>Prices from ${infoLink({ name: "GG.deals", url: p.url })}, in the US. Check them before you buy.</small></div>`, " card gi-buy");
}

function drawGameInfo() {
  const m = gameInfo, i = m.info;
  const fact = (name, html) => (html ? `<div><dt>${name}</dt><dd>${html}</dd></div>` : "");
  const names = (list) => esc((list || []).join(", "));
  const needs = (title, list) => (list?.length ? `<div><h3>${title}</h3><dl class="gi-needs">${list.map((n) => `<div>${n.name ? `<dt>${esc(n.name)}</dt>` : ""}<dd dir="auto">${esc(n.value)}</dd></div>`).join("")}</dl></div>` : "");
  let html;
  if (!i) {
    const [title, text] = m.busy ? ["Looking up this game…", ""]
      : m.skipped ? ["No details for this game", "You chose that. You can still find the game."]
      : !m.online ? ["No details yet", "Looking online is off. Turn it on under Artwork settings."]
      : m.playing && !m.looked ? ["No details yet", "Grim looks this game up when you stop playing."]
      : m.problem ? ["No details yet", m.problem]
      : ["Grim isn't sure which game this is", `Find it once, and Grim remembers.${m.account ? "" : " Signed in to your Grim account, it also looks in IGDB and GameBrain."}`];
    html = `<div class="card gi-none"><div><div class="row-title" role="status">${title}</div>${text ? `<div class="row-sub">${esc(text)}</div>` : ""}</div>
      ${m.busy ? '<span class="spinner"></span>' : '<button class="btn" data-act="wrong">Find the game…</button>'}</div>`;
  } else {
    const about = i.about && i.about !== i.summary ? i.about : "";
    html = `<div class="gi">
        <div class="gi-main">
          ${i.summary ? `<p class="gi-summary" dir="auto">${esc(i.summary)}</p>` : ""}
          ${i.shots.length ? giFold("shots", "Screenshots", `<div class="gi-shots">${i.shots.map((s, n) => `<button data-shot="${n}" aria-label="Screenshot ${n + 1} of ${i.shots.length}"><img loading="lazy" alt="" src="${esc(s.url)}"></button>`).join("")}</div>`) : ""}
          ${about ? giFold("about", "About the game", `<div class="gi-about" dir="auto">${esc(about)}</div>`) : ""}
          ${i.minimum.length || i.recommended.length ? giFold("needs", "PC requirements", `<div class="card gi-pc">${needs("Minimum", i.minimum)}${needs("Recommended", i.recommended)}</div>`) : ""}
        </div>
        <div class="gi-side">
          ${drawPrice(m.price)}
          ${i.scores.length ? `<div class="card gi-scores">${i.scores.map((s) => `<div><b>${esc(s.value)}</b><span>${s.url ? infoLink({ name: s.from, url: s.url }) : `<span class="gi-from">${esc(s.from)}</span>`}<small>${esc(s.about || "")}</small></span></div>`).join("")}</div>` : ""}
          <dl class="card gi-facts">
            ${fact(i.coming ? "Coming" : "Released", esc(i.released || ""))}
            ${fact(i.developers.length > 1 ? "Developers" : "Developer", names(i.developers))}
            ${fact(i.publishers.length > 1 ? "Publishers" : "Publisher", names(i.publishers))}
            ${fact("Genres", i.genres.length > 3 ? names(i.genres) : "")}
            ${fact("Links", i.links.map(infoLink).join(""))}
          </dl>
        </div>
      </div>
      <div class="row-sub gi-from-line">Details from ${i.sources.map(infoLink).join(" ")}${m.at ? ` · updated ${new Date(m.at).toLocaleDateString("en-GB", { day: "numeric", month: "long", year: "numeric" })}` : ""}${m.busy ? " · updating…" : m.problem ? ` · ${esc(m.problem)}` : ""}</div>`;
  }
  if (drawGameInfo.html === html) return;
  const active = document.activeElement, back = $("game-info").contains(active) ? active.dataset : null;
  $("game-info").innerHTML = drawGameInfo.html = html;
  if (back) [...$("game-info").querySelectorAll("button, summary")].find((b) => ["act", "url", "shot", "fold"].some((k) => back[k] && b.dataset[k] === back[k]))?.focus({ focusVisible: false });
}

$("game-info").addEventListener("click", (e) => {
  const b = e.target.closest("button");
  if (!b || !gameInfo) return;
  if (b.dataset.url) send("giLink", { key: gameInfo.key, url: b.dataset.url });
  else if (b.dataset.shot) openShot(+b.dataset.shot);
  else if (b.dataset.act === "wrong") openWrong();
});
$("game-info").addEventListener("toggle", (e) => {           // it doesn't bubble
  const id = e.target.dataset.fold;
  if (!id || !e.target.isConnected || giOpen[id] === e.target.open) return;
  giOpen[id] = e.target.open;
  try { localStorage.setItem("gameInfoOpen", JSON.stringify(giOpen)); } catch {}
}, true);

/** For the game page's banner. */
const gameGenres = () => (gameInfo?.info?.genres || []).slice(0, 3).join(", ");
/** For the game page's menu: which game the details are of. */
function gameInfoOf() {
  const i = gameInfo?.info;
  if (!i) return null;
  const year = /\b\d{4}\b/.exec(i.released || "")?.[0];
  return `Details of ${i.name}${year ? ` (${year})` : ""}${gameInfo.fixed ? ", chosen by you" : ""}`;
}

// MARK: Screenshots in full size

let shot = null;                                             // { key, list, at, back }
function openShot(at) {
  shot = { key: gameInfo.key, list: gameInfo.info.shots.map((s) => ({ ...s })), at, back: document.activeElement };
  $("shot").classList.remove("hidden");
  turnShot(0);
  $("shot-close").focus({ focusVisible: false });
}
function closeShot() {
  if (!shot) return;
  const back = shot.back;
  shot = null;
  $("shot").classList.add("hidden");
  $("shot-img").removeAttribute("src");
  if (back?.isConnected) back.focus({ focusVisible: false });
}
function turnShot(by) {
  const n = shot.list.length;
  shot.at = (shot.at + by + n) % n;
  const s = shot.list[shot.at];
  $("shot-img").src = s.large || s.url;                       // the small one until the large one is here
  $("shot-img").alt = $("shot-count").textContent = `Screenshot ${shot.at + 1} of ${n}`;
  for (const id of ["shot-prev", "shot-next"]) $(id).classList.toggle("hidden", n < 2);
  if (!s.asked) { s.asked = true; send("giShot", { key: shot.key, index: s.index }); }
}
function shotCame(m) {
  const s = shot?.key === m.key && shot.list.find((v) => v.index === m.index);
  if (!s || !m.url) return;
  s.large = m.url;
  if (shot.list[shot.at] === s) $("shot-img").src = m.url;
}
$("shot-prev").onclick = () => turnShot(-1);
$("shot-next").onclick = () => turnShot(1);
$("shot-close").onclick = closeShot;
$("shot").addEventListener("mousedown", (e) => { if (e.target.id === "shot") closeShot(); });
document.addEventListener("keydown", (e) => {
  if (shot && (e.key === "ArrowLeft" || e.key === "ArrowRight")) { e.preventDefault(); turnShot(e.key === "ArrowLeft" ? -1 : 1); }
});

// MARK: Wrong game?

let wrong = null;                                            // { key, items, busy, note, back }
function openWrong() {
  const g = library.games.find((v) => v.key === gameInfo.key);
  if (!g) return;
  wrong = { key: g.key, back: document.activeElement };
  $("gi-text").value = g.name;
  $("gi-auto").disabled = !gameInfo.fixed;
  $("gi-skip").disabled = !!gameInfo.skipped;
  $("wrong").classList.remove("hidden");
  $("gi-text").focus({ focusVisible: false });
  $("gi-text").select();
  findWrong();
}
function closeWrong() {
  if (!wrong) return;
  const back = wrong.back;
  wrong = null;
  $("wrong").classList.add("hidden");
  $("gi-list").innerHTML = "";
  send("giStop");
  (back?.isConnected ? back : $("game-info").querySelector('[data-act="wrong"]') || $("game-more"))?.focus({ focusVisible: false });
}
function findWrong() {
  Object.assign(wrong, { items: [], busy: true, note: "" });
  send("giFind", { key: wrong.key, text: $("gi-text").value });
  drawWrong();
}
function wrongFound(m) {
  if (!wrong || m.key !== wrong.key) return;
  Object.assign(wrong, { items: m.items, busy: m.busy, note: m.note || "" });
  drawWrong();
}
function drawWrong() {
  const focused = $("gi-list").contains(document.activeElement) ? document.activeElement.dataset.id : null;
  $("gi-list").innerHTML = wrong.items.map((g, n) => `<button class="gi-choice" data-id="${n}">
    <span class="gi-choice-pic">${g.cover ? `<img alt="" src="${esc(g.cover)}">` : GAME_PAD}</span>
    <span class="gi-choice-text"><b dir="auto">${esc(g.name)}</b><span dir="auto">${esc([g.year, g.studio, g.from].filter(Boolean).join(" · "))}</span></span></button>`).join("");
  if (focused) $("gi-list").querySelector(`[data-id="${focused}"]`)?.focus();
  $("gi-note").textContent = wrong.note || (wrong.busy && !wrong.items.length ? "Searching…" : "");
}
function correctGame(cmd, more = {}) {
  const key = wrong.key;
  send(cmd, { key, ...more });                                // before the list is forgotten
  closeWrong();
}
$("gi-find").addEventListener("submit", (e) => { e.preventDefault(); if (wrong) findWrong(); });
$("gi-list").addEventListener("click", (e) => {
  const item = e.target.closest("[data-id]");
  if (item) correctGame("giChoose", { id: +item.dataset.id });
});
$("gi-auto").onclick = () => correctGame("giAuto");
$("gi-skip").onclick = () => correctGame("giSkip");
$("gi-close").onclick = closeWrong;
$("wrong").addEventListener("mousedown", (e) => { if (e.target.id === "wrong") closeWrong(); });
