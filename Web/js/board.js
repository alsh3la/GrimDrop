// Home's cards: which ones, in which order and how big. Adding, moving and resizing them.
// Saved by Grim in settings.json and remembered here, so the first paint is already right. js/cards.js fills the cards.
"use strict";

// MARK: Cards

const hbSvg = (d) => `<svg viewBox="0 0 24 24" aria-hidden="true">${d}</svg>`;
const hbIcon = (name) => hbSvg(GROUP_ICONS[name][1]);
const HB_ICONS = {
  gpu: hbSvg('<rect x="6" y="6" width="12" height="12" rx="2"/><rect x="10" y="10" width="4" height="4"/><path d="M9 3v3M15 3v3M9 18v3M15 18v3M3 9h3M3 15h3M18 9h3M18 15h3"/>'),
  sun: hbSvg('<circle cx="12" cy="12" r="4"/><path d="M12 2.5v2M12 19.5v2M2.5 12h2M19.5 12h2M5.3 5.3l1.4 1.4M17.3 17.3l1.4 1.4M5.3 18.7l1.4-1.4M17.3 6.7l1.4-1.4"/>'),
  glass: hbSvg('<path d="M6 3h12M6 21h12M7 3v3.5a5 5 0 0 0 10 0V3M7 21v-3.5a5 5 0 0 1 10 0V21"/>'),
  disk: hbSvg('<rect x="3" y="13" width="18" height="7" rx="2"/><path d="m5 13 2.5-8h9l2.5 8M7 16.5h.01"/>'),
  clip: hbSvg('<rect x="6" y="4" width="12" height="17" rx="2"/><path d="M9 4.5v-1h6v1M9 10h6M9 14h4"/>'),
  tag: hbSvg('<path d="M4 4h8l8 8-8 8-8-8zM8 8h.01"/>'),
  power: hbSvg('<path d="M12 3v8M6.3 7.3a8 8 0 1 0 11.4 0"/>'),
  grip: hbSvg('<circle cx="9" cy="6" r="1.2"/><circle cx="15" cy="6" r="1.2"/><circle cx="9" cy="12" r="1.2"/><circle cx="15" cy="12" r="1.2"/><circle cx="9" cy="18" r="1.2"/><circle cx="15" cy="18" r="1.2"/>'),
  corner: hbSvg('<path d="M20 10v6a4 4 0 0 1-4 4h-6"/>'),
  plus: hbSvg('<path d="M12 5v14M5 12h14"/>'),
};
/* t title, full the name in the list when the title says less, about what it shows, wide and small the sizes it starts with on four and on two columns,
   least the smallest, page where its title leads, right what stands beside the title */
const HB_CARDS = {
  quick: { t: "Quick buttons", icon: hbIcon("bolt"), group: "This PC", about: "Send, boost, mute, screenshot", wide: [4, 1], small: [2, 2], least: [2, 1], bare: true },
  gpu: { t: "GPU", full: "Graphics card", icon: HB_ICONS.gpu, group: "This PC", about: "Use, temperature, power, fan", wide: [2, 3], small: [2, 3], least: [1, 2], lead: true, title: '<span id="r-gpu-name">GPU</span>', right: '<span class="rig-state hidden" id="r-state"></span>' },
  music: { t: "Music", icon: hbIcon("music"), group: "Fun", about: "The song that plays, with controls", wide: [2, 3], small: [2, 3], least: [1, 2], page: "music", right: '<span id="hm-place"></span>' },
  devices: { t: "Devices", icon: hbIcon("phone"), group: "Files and devices", about: "Your iPhone and Macs, with battery", wide: [1, 3], small: [2, 2], least: [1, 2] },
  displays: { t: "Displays", icon: HB_ICONS.sun, group: "This PC", about: "Brightness, contrast, night and day", wide: [1, 3], small: [2, 3], least: [1, 2] },
  game: { t: "Keep playing", icon: hbIcon("game"), group: "Fun", about: "Your last game, ready to start", wide: [1, 3], small: [2, 3], least: [1, 2], page: "games" },
  countdowns: { t: "Countdowns", icon: HB_ICONS.glass, group: "Day to day", about: "What is coming up", wide: [1, 3], small: [2, 2], least: [1, 2], page: "countdowns" },
  pc: { t: "This PC", full: "Processor and memory", icon: hbIcon("monitor"), group: "This PC", about: "CPU, memory, uptime", wide: [2, 2], small: [2, 3], least: [1, 2] },
  recent: { t: "Recent files", icon: hbIcon("folder"), group: "Files and devices", about: "What you last sent and received", wide: [2, 2], small: [2, 2], least: [1, 2], page: "send" },
  awake: { t: "Keep awake", icon: hbIcon("clock"), group: "This PC", about: "Stop Windows from sleeping", right: '<span id="hc-awake-r">Off</span>', wide: [1, 2], small: [2, 2], least: [1, 2] },
  timer: { t: "Shut down", full: "Shutdown timer", icon: HB_ICONS.power, group: "This PC", about: "Shut down, restart or sleep after a while", right: '<button class="link" id="hc-pt-more">Options</button>', wide: [1, 2], small: [2, 2], least: [1, 2] },
  internet: { t: "Internet", icon: hbIcon("globe"), group: "This PC", about: "What you used this week", wide: [1, 3], small: [2, 3], least: [1, 2], page: "internet" },
  storage: { t: "Storage", icon: HB_ICONS.disk, group: "Files and devices", about: "Space left on your drives", wide: [1, 2], small: [2, 2], least: [1, 2] },
  mic: { t: "Microphone", icon: hbIcon("mic"), group: "This PC", about: "One big mute button", wide: [1, 2], small: [1, 2], least: [1, 2] },
  clip: { t: "Clipboard", icon: HB_ICONS.clip, group: "Files and devices", about: "The last things you copied", wide: [1, 2], small: [2, 2], least: [1, 2], page: "clipboard" },
  git: { t: "Git", icon: hbIcon("branch"), group: "Day to day", about: "Repositories with changes first", wide: [1, 2], small: [2, 2], least: [1, 2], page: "git" },
  wish: { t: "Wishlist", icon: HB_ICONS.tag, group: "Fun", about: "Games you want, the best prices first", wide: [1, 2], small: [2, 2], least: [1, 2] },
  capture: { t: "Capture", icon: hbIcon("camera"), group: "Day to day", about: "Screenshot and screen recording", wide: [1, 2], small: [2, 2], least: [1, 2], page: "capture" },
  remote: { t: "Remote", full: "Remote control", icon: hbIcon("monitor"), group: "This PC", about: "Turn it on, scan the code, see who is connected", wide: [1, 3], small: [2, 3], least: [1, 2], page: "remote" },
};
const HB_GROUPS = ["This PC", "Fun", "Files and devices", "Day to day"];
const hbCard = (id, wide, small) => { const c = HB_CARDS[id], [w, h] = wide || c.wide, [nw, nh] = small || c.small; return { id, w, h, nw, nh }; };
const HB_READY = {
  Everyday: ["A bit of everything", () => ["quick", "gpu", "music", "devices", "displays", "game", "countdowns", "pc", "recent"].map((id) => hbCard(id))],
  Gaming: ["Game, graphics card, mic", () => [hbCard("game", [2, 4]), hbCard("gpu", [2, 4]), hbCard("music", [2, 2]), hbCard("mic"), hbCard("awake"), hbCard("pc"), hbCard("wish"), hbCard("displays", [1, 2])]],
  Simple: ["Music, devices, files", () => [hbCard("music", [4, 3]), hbCard("devices", [2, 2]), hbCard("recent")]],
};
const HB_ROW = 88, HB_TALLEST = 6;

const board = $("board");
const hbEls = Object.fromEntries([...board.querySelectorAll("[data-card]")].map((e) => [e.dataset.card, e]));
for (const [id, el] of Object.entries(hbEls)) {
  const c = HB_CARDS[id], title = c.title || c.t;
  const head = document.createElement("div");
  head.className = "hc-h";
  head.innerHTML = `<button class="grip" tabindex="-1" aria-label="Move ${c.t}">${HB_ICONS.grip}</button>${c.icon}<h2>${c.page ? `<button class="hc-go" data-hgo="${c.page}">${title}</button>` : title}</h2><span class="r">${c.right || ""}</span>`;
  el.prepend(head);
  el.insertAdjacentHTML("beforeend", `<button class="size" tabindex="-1" aria-label="Resize ${c.t}">${HB_ICONS.corner}</button>`);
  (c.bare ? el : head).insertAdjacentHTML("beforeend", `<button class="rm" data-rm="${id}" title="Remove" aria-label="Remove ${c.t}">${icons.x}</button>`);
  if (c.lead) el.classList.add("lead");
  if (c.bare) el.classList.add("bare");
}

// MARK: Layout

const hb = { cards: [], editing: false, undo: [], cols: 4, cw: 200, gap: 16, held: null, fromApp: null };

/** Any saved text → cards that exist, once each, in sizes they can have. */
function hbParse(text) {
  let items = null;
  try { items = JSON.parse(text || "null")?.items; } catch {}
  if (!Array.isArray(items)) return HB_READY.Everyday[1]();
  const seen = new Set(), fit = (n, least, most, or) => (Number.isInteger(n) ? Math.max(least, Math.min(most, n)) : or);
  return items.filter((x) => x && Object.hasOwn(HB_CARDS, x.id) && !seen.has(x.id) && seen.add(x.id)).map((x) => {
    const c = HB_CARDS[x.id];
    return { id: x.id, w: fit(x.w, c.least[0], 4, c.wide[0]), h: fit(x.h, c.least[1], HB_TALLEST, c.wide[1]),
      nw: fit(x.nw, Math.min(c.small[0], c.least[0]), 2, c.small[0]), nh: fit(x.nh, c.least[1], HB_TALLEST, c.small[1]) };
  });
}
const hbItems = (cards) => JSON.stringify({ v: 1, items: cards });
function hbText() { const now = hbItems(hb.cards); return now === hbItems(HB_READY.Everyday[1]()) ? "" : now; }
function hbSave() {
  const text = hbText();
  try { localStorage.setItem("homeLayout", text); } catch {}
  send("set", { key: "home", value: text });
}
/** From Grim's state. States already on their way when a card was moved still carry the old text: only a new one counts. */
function homeFromApp(text) {
  if (typeof text !== "string" || text === hb.fromApp || hb.held) return;
  hb.fromApp = text;
  if (text === hbText()) return;
  hb.cards = hbParse(text);
  hb.undo = [];
  try { localStorage.setItem("homeLayout", text); } catch {}
  hbLayout();
  hbTools();
  hbShownChanged();
}
const onHome = () => !$("page-home").classList.contains("hidden");
const hbHas = (id) => hb.cards.some((c) => c.id === id);
/** Whether someone can see this card now: what only it needs is asked for only then. */
const hbShows = (...ids) => !document.hidden && onHome() && ids.some(hbHas);
function hbShownChanged() { watchStats(); homeCardsShown(); musicShown(); }

const hbWide = () => hb.cols === 4;
const hbW = (c) => (hbWide() ? c.w : c.nw), hbH = (c) => (hbWide() ? c.h : c.nh);
function hbSize(c, w, h) { if (hbWide()) { c.w = w; c.h = h; } else { c.nw = w; c.nh = h; } }
const hbLeast = (id) => { const c = HB_CARDS[id]; return [hbWide() ? c.least[0] : Math.min(c.small[0], c.least[0]), c.least[1]]; };

/** Every card in the first place where it fits. */
function hbPack(list) {
  const used = new Set(), at = {};
  let rows = 0;
  const free = (x, y, w, h) => { for (let a = 0; a < w; a++) for (let b = 0; b < h; b++) if (used.has(`${x + a},${y + b}`)) return false; return true; };
  for (const c of list) {
    const w = Math.min(hbW(c), hb.cols), h = hbH(c);
    let x = 0, y = 0;
    while (!free(x, y, w, h)) if (++x > hb.cols - w) { x = 0; y++; }
    for (let a = 0; a < w; a++) for (let b = 0; b < h; b++) used.add(`${x + a},${y + b}`);
    at[c.id] = { x, y, w, h };
    rows = Math.max(rows, y + h);
  }
  return { at, rows, used };
}
const hbBox = (p) => ({ left: p.x * (hb.cw + hb.gap), top: p.y * (HB_ROW + hb.gap), width: p.w * hb.cw + (p.w - 1) * hb.gap, height: p.h * HB_ROW + (p.h - 1) * hb.gap });
function hbPut(el, box) { for (const k in box) el.style[k] = `${box[k]}px`; }

function hbLayout() {
  if (!board.clientWidth) return;                          // another page is open
  const p = hbPack(hb.cards);
  for (const [id, el] of Object.entries(hbEls)) {
    const c = hb.cards.find((x) => x.id === id);
    el.classList.toggle("hidden", !c);
    if (!c) continue;
    if (hb.editing) { el.tabIndex = 0; } else el.removeAttribute("tabindex");
    el.querySelector(".hc-b").inert = hb.editing;
    if (hb.held?.id !== id) hbPut(el, hbBox(p.at[id]));
  }
  if (!hb.held) hbOrder();
  board.querySelectorAll(".hole, .empty-home").forEach((e) => e.remove());
  if (!hb.cards.length) board.insertAdjacentHTML("beforeend", `<div class="empty-home"><span>No cards yet.</span><button class="btn primary" data-add>${HB_ICONS.plus}Add a card</button></div>`);
  let rows = p.rows;
  if (hb.editing && !hb.held && hb.cards.length) { hbHoles(p); rows++; }
  board.style.height = hb.cards.length ? `${rows * (HB_ROW + hb.gap) - hb.gap}px` : "300px";
  let spot = board.querySelector(".spot");
  if (hb.held) {
    if (!spot) { spot = document.createElement("div"); spot.className = "spot"; board.prepend(spot); }
    hbPut(spot, hbBox(p.at[hb.held.id]));
  } else spot?.remove();
  hbFitAll();
}
/** Tab and screen readers go through the cards in the order they are shown. */
function hbOrder() {
  const want = hb.cards.map((c) => hbEls[c.id]), now = [...board.children].filter((e) => want.includes(e));
  if (want.every((e, i) => e === now[i])) return;
  const focused = board.contains(document.activeElement) ? document.activeElement : null;
  // moveBefore keeps a card sliding; put in again, it would jump.
  for (const e of want) if (board.moveBefore) board.moveBefore(e, null); else board.append(e);
  focused?.focus({ preventScroll: true });
}
/** While editing: the free space as buttons, joined into boxes, and always one row at the end. */
function hbHoles(p) {
  const used = new Set(p.used), taken = (x, y) => used.has(`${x},${y}`);
  const hole = (h) => {
    const e = document.createElement("button");
    e.className = "hole";
    e.dataset.add = `${h.w},${h.h}`;
    e.setAttribute("aria-label", "Add a card here");
    e.innerHTML = `<span>${HB_ICONS.plus}${h.w > 1 || hbWide() ? "Add a card" : ""}</span>`;
    hbPut(e, hbBox(h));
    board.append(e);
  };
  for (let y = 0; y < p.rows; y++)
    for (let x = 0; x < hb.cols; x++) {
      if (taken(x, y)) continue;
      let w = 1, h = 1;
      while (x + w < hb.cols && !taken(x + w, y)) w++;
      const clear = (row) => { for (let a = 0; a < w; a++) if (taken(x + a, row)) return false; return true; };
      while (y + h < p.rows && clear(y + h)) h++;
      for (let a = 0; a < w; a++) for (let b = 0; b < h; b++) used.add(`${x + a},${y + b}`);
      hole({ x, y, w, h });
    }
  hole({ x: 0, y: p.rows, w: hb.cols, h: 1 });
}

/** Only whole rows: what doesn't fit in the card isn't cut in half. */
function hbFit(id) {
  const c = hb.cards.find((x) => x.id === id), rows = hbEls[id].querySelector(".rows");
  if (!c || !rows || !board.clientWidth) return;
  let room = hbH(c) * HB_ROW + (hbH(c) - 1) * hb.gap - 74;                  // the card's title and edges
  for (const row of rows.children) row.classList.remove("hidden");
  for (const row of rows.children) { room -= row.offsetHeight; row.classList.toggle("hidden", room < 0); }
}
function hbFitAll() { hb.cards.forEach((c) => hbFit(c.id)); }

function hbMeasure() {
  const width = board.clientWidth;
  if (!width) hb.width = 0;                                // another page is open: laid out again when Home is back
  if (!width || hb.held || width === hb.width) return;     // the board's own height changes too, while its cards slide
  hb.width = width;
  hb.gap = width < 560 ? 12 : 16;
  hb.cols = width >= 820 ? 4 : 2;
  hb.cw = (width - hb.gap * (hb.cols - 1)) / hb.cols;
  board.classList.add("still");                            // cards slide when you move them, not when the window changes
  hbLayout();
  board.offsetWidth;
  board.classList.remove("still");
}

// MARK: Editing

function hbTools() {
  $("page-home").classList.toggle("editing", hb.editing);
  $("hb-edit").classList.toggle("hidden", hb.editing);
  for (const id of ["hb-add", "hb-undo", "hb-done"]) $(id).classList.toggle("hidden", !hb.editing);
  $("hb-undo").disabled = !hb.undo.length;
  $("home-sub").textContent = hb.editing ? "Drag a card to move it. Drag its corner to resize it." : "Your cards, the way you arranged them.";
}
function hbEdit(on) {
  if (hb.editing === on) return;
  if (hb.held) hbCancel();
  hb.editing = on;
  hb.undo = [];
  hbTools();
  hbLayout();
}
function hbSnap() { hb.undo.push(JSON.stringify(hb.cards)); if (hb.undo.length > 40) hb.undo.shift(); }
function hbChanged() { hbSave(); hbLayout(); hbTools(); hbShownChanged(); }
function hbUndo() { if (hb.undo.length && !hb.held) { hb.cards = JSON.parse(hb.undo.pop()); hbChanged(); } }
function hbRemove(id) {
  hbSnap();
  hb.cards = hb.cards.filter((c) => c.id !== id);
  hbChanged();
  toast(`${HB_CARDS[id].t} removed. Undo brings it back.`);
}

const hbMain = document.querySelector(".main");
board.addEventListener("pointerdown", (e) => {
  if (!hb.editing || hb.held || e.button || e.target.closest(".rm, .hole, .empty-home")) return;
  const el = e.target.closest(".hc"), size = !!e.target.closest(".size");
  if (!el || (e.pointerType === "touch" && !size && !e.target.closest(".grip"))) return;       // a finger elsewhere scrolls
  e.preventDefault();
  const r = board.getBoundingClientRect(), id = el.dataset.card, box = hbBox(hbPack(hb.cards).at[id]);
  hbSnap();
  hb.held = { id, size, box, dx: e.clientX - r.left - box.left, dy: e.clientY - r.top - box.top, x: e.clientX, y: e.clientY, was: hb.undo.at(-1), pointer: e.pointerId };
  el.classList.add("held");
  el.focus({ preventScroll: true });
  board.setPointerCapture(e.pointerId);
  hbLayout();
  hb.held.scroll = requestAnimationFrame(hbScroll);
});
/** Near the top or bottom edge the page scrolls along. */
function hbScroll() {
  if (!hb.held) return;
  const r = hbMain.getBoundingClientRect(), by = hb.held.y < r.top + 50 ? -9 : hb.held.y > r.bottom - 50 ? 9 : 0;
  if (by) { const was = hbMain.scrollTop; hbMain.scrollTop += by; if (hbMain.scrollTop !== was) hbMove(); }
  hb.held.scroll = requestAnimationFrame(hbScroll);
}
function hbMove() {
  const h = hb.held, el = hbEls[h.id], r = board.getBoundingClientRect(), px = h.x - r.left, py = h.y - r.top, c = hb.cards.find((x) => x.id === h.id);
  if (h.size) {
    const least = hbLeast(h.id), width = Math.max(120, px - h.box.left + h.box.width - h.dx), height = Math.max(HB_ROW, py - h.box.top + h.box.height - h.dy);
    hbSize(c, Math.max(least[0], Math.min(hb.cols, Math.round((width + hb.gap) / (hb.cw + hb.gap)))), Math.max(least[1], Math.min(HB_TALLEST, Math.round((height + hb.gap) / (HB_ROW + hb.gap)))));
    hbPut(el, { left: h.box.left, top: h.box.top, width, height });
  } else {
    const left = px - h.dx, top = py - h.dy;
    hbPut(el, { left, top, width: h.box.width, height: h.box.height });
    // Every place in the order is tried; the one that lands nearest to the pointer wins, and the present one a little more easily.
    const rest = hb.cards.filter((x) => x !== c), now = hb.cards.indexOf(c);
    let best = Infinity, at = 0;
    for (let i = 0; i <= rest.length; i++) {
      const p = hbBox(hbPack(rest.toSpliced(i, 0, c)).at[c.id]), far = Math.hypot(p.left - left, p.top - top) - (i === now ? 8 : 0);
      if (far < best) { best = far; at = i; }
    }
    hb.cards = rest.toSpliced(at, 0, c);
  }
  hbLayout();
}
board.addEventListener("pointermove", (e) => {
  if (e.pointerId !== hb.held?.pointer) return;
  hb.held.x = e.clientX;
  hb.held.y = e.clientY;
  hbMove();
});
function hbDrop() {
  const h = hb.held;
  hb.held = null;
  cancelAnimationFrame(h.scroll);
  hbEls[h.id].classList.remove("held");
  if (JSON.stringify(hb.cards) === h.was) { hb.undo.pop(); hbLayout(); hbTools(); } else hbChanged();
}
function hbCancel() { hb.cards = JSON.parse(hb.held.was); hbDrop(); }
for (const end of ["pointerup", "pointercancel"]) board.addEventListener(end, (e) => { if (e.pointerId === hb.held?.pointer) hbDrop(); });

board.addEventListener("keydown", (e) => {
  if (!hb.editing || hb.held || !e.target.classList.contains("hc")) return;
  const id = e.target.dataset.card, i = hb.cards.findIndex((c) => c.id === id), c = hb.cards[i];
  const by = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[e.key];
  if (e.key === "Delete") { e.preventDefault(); hbRemove(id); return; }
  if (!by || e.ctrlKey || e.altKey) return;
  e.preventDefault();
  hbSnap();
  if (e.shiftKey) {
    const least = hbLeast(id);
    hbSize(c, Math.max(least[0], Math.min(hb.cols, hbW(c) + by[0])), Math.max(least[1], Math.min(HB_TALLEST, hbH(c) + by[1])));
  } else {
    hb.cards.splice(i, 1);
    hb.cards.splice(Math.max(0, Math.min(hb.cards.length, i + by[0] + by[1])), 0, c);
  }
  hbChanged();
  hbEls[id].focus({ preventScroll: true });
  hbEls[id].scrollIntoView({ block: "nearest" });
});
window.addEventListener("keydown", (e) => {
  if (!hb.editing) return;
  if (e.key === "Escape" && hb.held) { e.preventDefault(); e.stopPropagation(); hbCancel(); }
  else if (e.ctrlKey && e.key.toLowerCase() === "z" && adder.classList.contains("hidden")) { e.preventDefault(); hbUndo(); }
}, true);

$("hb-edit").onclick = () => { hbEdit(true); $("hb-done").focus(); };
$("hb-done").onclick = () => { hbEdit(false); $("hb-edit").focus(); };
$("hb-undo").onclick = hbUndo;
$("hb-add").onclick = () => hbOpenAdder();
board.addEventListener("click", (e) => {
  const b = e.target.closest("button");
  if (!b) return;
  if (b.dataset.rm) hbRemove(b.dataset.rm);
  else if ("add" in b.dataset) hbOpenAdder(b.dataset.add);
  else if (b.dataset.hgo && !hb.editing) goTo(b.dataset.hgo);
});
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", () => { hbEdit(false); hbMeasure(); hbShownChanged(); }));

// MARK: The list of cards to add

const adder = $("adder");
let adderFit = null, adderBack = null;
function hbOpenAdder(fit) {
  adderFit = fit ? fit.split(",").map(Number) : null;
  adderBack = document.activeElement;
  const item = (data, icon, name, about, off) => `<button class="add-card" ${data}${off ? " disabled" : ""}>${icon}<span><b>${name}</b><small>${about}</small></span></button>`;
  $("adder-body").innerHTML = HB_GROUPS.map((g) => `<h3>${g}</h3><div class="add-grid">${Object.entries(HB_CARDS).filter(([, c]) => c.group === g)
    .map(([id, c]) => item(`data-new="${id}"`, c.icon, c.full || c.t, hbHas(id) ? "On your Home" : c.about, hbHas(id))).join("")}</div>`).join("")
    + `<h3>Or start from a ready Home</h3><div class="add-grid">${Object.entries(HB_READY).map(([name, [about]]) => item(`data-ready="${name}"`, hbIcon("grid"), name, about)).join("")}</div>`;
  adder.classList.remove("hidden");
  $("adder-body").scrollTop = 0;
  $("adder-close").focus();
}
function hbCloseAdder() {
  adder.classList.add("hidden");
  if (adderBack?.isConnected) adderBack.focus({ preventScroll: true });
}
$("adder-close").onclick = hbCloseAdder;
adder.addEventListener("mousedown", (e) => { if (e.target === adder) hbCloseAdder(); });
$("adder-body").addEventListener("click", (e) => {
  const b = e.target.closest("button");
  if (!b) return;
  hbEdit(true);
  hbSnap();
  if (b.dataset.ready) {
    hb.cards = HB_READY[b.dataset.ready][1]();
    hbCloseAdder();
    hbChanged();
    hbMain.scrollTop = 0;
    return;
  }
  const id = b.dataset.new, c = hbCard(id), least = hbLeast(id);
  if (adderFit && adderFit[0] >= least[0] && adderFit[1] >= least[1]) hbSize(c, Math.min(hbW(c), adderFit[0]), Math.min(hbH(c), adderFit[1]));
  hb.cards.push(c);
  hbCloseAdder();
  hbChanged();
  const el = hbEls[id];
  el.classList.add("new");
  el.addEventListener("animationend", () => el.classList.remove("new"), { once: true });
  el.focus({ preventScroll: true });
  el.scrollIntoView({ block: "nearest", behavior: "smooth" });
});
window.addEventListener("keydown", (e) => {
  if (adder.classList.contains("hidden") || asking) return;
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); hbCloseAdder(); }
  else if (e.key === "Tab") {
    const all = [...adder.querySelectorAll("button:not(:disabled)")], [out, to] = e.shiftKey ? [all[0], all.at(-1)] : [all.at(-1), all[0]];
    if (document.activeElement === out) { e.preventDefault(); to.focus(); }
  }
}, true);

try { hb.cards = hbParse(localStorage.getItem("homeLayout")); } catch { hb.cards = hbParse(""); }
hbTools();
hbMeasure();
new ResizeObserver(hbMeasure).observe(board);
