// Games › Wishlist: finding games to buy one day, and what they cost (GameWishlist.cs).
"use strict";

let wishlist = { games: [] };
let wishFound = null;                                        // the search: { text, items, busy, note }; null = closed
let wishSort = "added";
try { if (["name", "price"].includes(localStorage.getItem("wishSort"))) wishSort = localStorage.getItem("wishSort"); } catch {}

function gamesTab(tab) {
  document.querySelectorAll("#games-tabs .tab").forEach((t) => { t.classList.toggle("active", t.dataset.tab === tab); t.setAttribute("aria-selected", t.dataset.tab === tab); });
  document.querySelectorAll("#games-library > .tab-panel").forEach((p) => p.classList.toggle("hidden", p.dataset.panel !== tab));
  $("games-actions").classList.toggle("hidden", tab !== "library");
  if (tab === "wishlist") send("wlOpen"); else closeWishSearch();
}
$("games-tabs").addEventListener("click", (e) => { const t = e.target.closest(".tab"); if (t) gamesTab(t.dataset.tab); });
document.querySelector('[data-page="games"]').addEventListener("click", () => gamesTab("library"));

function renderWishlist(m) {
  wishlist = m;
  $("wl-n").textContent = m.games.length || "";
  drawWishlist();
  if (wishFound) drawWishFound();
}

const wishMoney = (p, n) => (+n === 0 ? "Free" : new Intl.NumberFormat("en-US", { style: "currency", currency: p.currency }).format(+n));
const wishCost = (g) => Math.min(...[g.price?.stores, g.price?.keyshops].filter((n) => n != null).map(Number), Infinity);
function wishPrice(g) {
  const p = g.price;
  if (!p) return `<span class="row-sub">${g.priced ? (g.coming ? "Not out yet" : "No price found") : wishlist.busy && wishlist.account ? "Looking…" : ""}</span>`;
  const store = p.stores !== null, now = store ? p.stores : p.keyshops, low = store ? p.storesLow : p.keyshopsLow;
  return `<b>${wishMoney(p, now)}</b><small>${low !== null && +now <= +low ? '<span class="wl-low">Lowest price ever</span>' : low !== null ? `Lowest ever ${wishMoney(p, low)}` : ""}</small>
    ${store && p.keyshops !== null ? `<small>Key shops ${wishMoney(p, p.keyshops)}</small>` : store ? "" : "<small>Key shops only</small>"}`;
}

function drawWishlist() {
  const text = $("wl-text").value.trim().toLowerCase(), all = wishlist.games;
  const list = all.filter((g) => !text || wishFound || g.name.toLowerCase().includes(text)).sort((a, b) =>
    (wishSort === "price" ? (wishCost(a) === wishCost(b) ? 0 : wishCost(a) - wishCost(b)) : wishSort === "added" ? b.added - a.added : 0) || a.name.localeCompare(b.name, undefined, { numeric: true }));
  $("wl-sort").value = wishSort;
  $("wl-bar").classList.toggle("hidden", !all.length);
  const active = $("wl-list").contains(document.activeElement) ? document.activeElement : null, back = active && [active.closest("[data-key]").dataset.key, active.dataset.act];
  const html = list.map((g) => `<div class="wl-row" data-key="${esc(g.key)}">
      <span class="wl-cover">${g.cover ? `<img alt="" src="${esc(g.cover)}">` : GAME_PAD}</span>
      <div class="wl-text"><div class="wl-name" dir="auto">${esc(g.name)}</div>
        ${g.genres.length ? `<div class="wl-kind">${esc(g.genres.join(", "))}</div>` : ""}
        <div class="row-sub" dir="auto">${esc([g.studio, g.released && (g.coming ? `Coming ${g.released}` : g.released)].filter(Boolean).join(" · "))}</div></div>
      <div class="wl-price">${wishPrice(g)}</div>
      <div class="btn-row">${g.price ? '<button class="btn small" data-act="price">See the deals</button>' : ""}${g.page ? '<button class="btn small" data-act="page">Details</button>' : ""}
        <button class="icon-btn" data-act="remove" title="Remove from the wishlist" aria-label="Remove ${esc(g.name)} from the wishlist"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg></button></div>
    </div>`).join("");
  if (drawWishlist.html !== html) {
    $("wl-list").innerHTML = drawWishlist.html = html;
    if (back) [...$("wl-list").children].find((r) => r.dataset.key === back[0])?.querySelector(`[data-act="${back[1]}"]`)?.focus({ focusVisible: false });
  }
  $("wl-list").classList.toggle("hidden", !list.length);
  $("wl-empty").textContent = all.length ? "No game on your wishlist matches. Press Search to look in the stores." : "Your wishlist is empty. Search for a game above and add it.";
  $("wl-empty").classList.toggle("hidden", !!list.length);
  $("wl-note").textContent = wishlist.problem || (all.length && wishlist.online === false ? "Looking online is off. Turn it on under Artwork settings."
    : all.length && wishlist.account === false ? "Sign in to your Grim account to see prices." : "");
  const priced = all.some((g) => g.price);
  $("wl-from").classList.toggle("hidden", !priced);
}

function findWishes() {
  const text = $("wl-text").value.trim();
  if (!text) return closeWishSearch();
  wishFound = { text, items: [], busy: true, note: "" };
  send("wlFind", { text });
  drawWishFound();
  drawWishlist();
}
function closeWishSearch() {
  if (wishFound) { wishFound = null; send("wlStop"); }
  $("wl-text").value = "";
  $("wl-found").classList.add("hidden");
  $("wl-choices").innerHTML = "";
  drawWishlist();
}
function wishesFound(m) {
  if (!wishFound || m.text !== wishFound.text) return;
  Object.assign(wishFound, { items: m.items, busy: m.busy, note: m.note || "" });
  drawWishFound();
}
function drawWishFound() {
  const f = wishFound, focused = $("wl-choices").contains(document.activeElement) ? document.activeElement.dataset.id : null;
  const owned = (g) => library?.games.some((o) => (g.steam && o.key === `steam:${g.steam}`) || o.name.toLowerCase() === g.name.toLowerCase());
  $("wl-found").classList.remove("hidden");
  $("wl-choices").innerHTML = f.items.map((g, n) => `<button class="gi-choice" data-id="${n}"${g.added ? " disabled" : ""}>
    <span class="gi-choice-pic">${g.cover ? `<img alt="" src="${esc(g.cover)}">` : GAME_PAD}</span>
    <span class="gi-choice-text"><b dir="auto">${esc(g.name)}</b><span dir="auto">${esc([g.year, g.studio, g.from, owned(g) && "In your library"].filter(Boolean).join(" · "))}</span></span>
    <span class="wl-add">${g.added ? "On your wishlist" : "Add"}</span></button>`).join("");
  if (focused) $("wl-choices").querySelector(`[data-id="${focused}"]`)?.focus();
  $("wl-status").textContent = f.note || (f.busy && !f.items.length ? "Searching…" : "");
}

$("wl-find").addEventListener("submit", (e) => { e.preventDefault(); findWishes(); });
$("wl-text").addEventListener("input", () => { if (!$("wl-text").value) closeWishSearch(); else if (!wishFound) drawWishlist(); });
$("wl-text").addEventListener("keydown", (e) => { if (e.key === "Escape") { e.preventDefault(); closeWishSearch(); } });
$("wl-close").onclick = () => { closeWishSearch(); $("wl-text").focus({ focusVisible: false }); };
$("wl-choices").addEventListener("click", (e) => {
  const at = e.target.closest("[data-id]")?.dataset.id, g = wishFound?.items[at];
  if (!g || g.added) return;
  g.added = true;                                             // the search stays open, for the next one
  send("wlAdd", { id: +at, name: g.name });
  drawWishFound();
});
$("wl-sort").addEventListener("change", (e) => {
  wishSort = e.target.value;
  try { localStorage.setItem("wishSort", wishSort); } catch {}
  drawWishlist();
});
$("wl-list").addEventListener("click", async (e) => {
  const act = e.target.closest("[data-act]")?.dataset.act, key = e.target.closest("[data-key]")?.dataset.key, g = wishlist.games.find((v) => v.key === key);
  if (!act || !g) return;
  if (act !== "remove") send("wlGo", { key, price: act === "price" });
  else if (await ask(`Remove “${g.name}” from the wishlist?`, "You can search for it and add it again.", "Remove", true)) send("wlRemove", { key });
});
