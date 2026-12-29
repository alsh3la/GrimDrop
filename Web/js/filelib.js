// The Files page: an overview of the user's files by kind, and a list for each kind. The files themselves are never changed here.
// (files.js is something else: browsing files on a phone.)
"use strict";

const FL_VIEWS = {
  picture: ["Pictures", GROUP_ICONS.image[1]],
  video: ["Videos", '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="m10 9 5 3-5 3z"/>'],
  audio: ["Audio", GROUP_ICONS.music[1]],
  document: ["Documents", '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5M9 13h6M9 17h4"/>'],
  shots: ["Screenshots", '<path d="M4 8.5V6a2 2 0 0 1 2-2h2.5M15.5 4H18a2 2 0 0 1 2 2v2.5M20 15.5V18a2 2 0 0 1-2 2h-2.5M8.5 20H6a2 2 0 0 1-2-2v-2.5"/><circle cx="12" cy="12" r="3"/>'],
  archive: ["Archives", '<rect x="4" y="4" width="16" height="16" rx="2"/><path d="M12 4v2.5M12 9v2M12 13.5v2.5"/>'],
  app: ["Installers", '<path d="M12 4v10m0 0-4-4m4 4 4-4"/><path d="M4 16v2a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-2"/>'],
  received: ["From your devices", GROUP_ICONS.phone[1]],
  other: ["Other files", '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/>'],
  all: ["All files", GROUP_ICONS.folder[1]],
};
const flSvg = (view) => `<svg viewBox="0 0 24 24" aria-hidden="true">${(FL_VIEWS[view] || FL_VIEWS.other)[1]}</svg>`;
const flCount = (n, what = "file") => `${n.toLocaleString("en")} ${what}${n === 1 ? "" : "s"}`;
const flTotal = (view) => fl?.totals.find((t) => t.view === view) || { count: 0, bytes: 0 };
const flAll = () => (fl?.totals || []).filter((t) => !["shots", "received"].includes(t.view)).reduce((a, t) => ({ count: a.count + t.count, bytes: a.bytes + t.bytes }), { count: 0, bytes: 0 });

let fl = null;                         // the overview Grim sent last

function flDate(ms) {
  const d = new Date(ms), today = new Date(), days = Math.round((new Date(today).setHours(0, 0, 0, 0) - new Date(d).setHours(0, 0, 0, 0)) / 864e5);
  const time = d.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
  if (days === 0) return `Today, ${time}`;
  if (days === 1) return `Yesterday, ${time}`;
  return d.toLocaleDateString("en-GB", { day: "numeric", month: "short", year: "numeric" });
}

/** "C:\Users\rs\Downloads\a" → "Downloads › a", by the longest place it is in. */
function flWhere(folder) {
  let best = null;
  for (const p of fl?.places || []) {
    const root = p.path.replace(/[\\/]+$/, "");
    if ((folder === root || folder.startsWith(root + "\\") || folder === p.path) && (!best || root.length > best.root.length)) best = { root, name: p.name };
  }
  if (!best) return folder;
  return [best.name, ...folder.slice(best.root.length).split("\\").filter(Boolean)].join(" › ");
}

/** What stands for a file: its picture when there is one, otherwise the icon of its kind. */
function flPicture(f) {
  const thumb = fl?.thumbs && !f.cloud && (f.kind === "picture" || f.kind === "video");
  return `<span class="fl-pic">${flSvg(f.kind)}${thumb ? `<img src="https://thumbs.grim.invalid/${f.id}?v=${f.date}-${f.size}" alt="" loading="lazy" draggable="false">` : ""}</span>`;
}
// "load" and "error" don't bubble, so they are caught on the way down.
$("page-files").addEventListener("load", (e) => { if (e.target.matches?.(".fl-pic img")) e.target.parentElement.classList.add("has"); }, true);
$("page-files").addEventListener("error", (e) => { if (e.target.matches?.(".fl-pic img")) e.target.remove(); }, true);

// MARK: Overview

function renderFiles(m) {
  const old = fl;
  fl = m;
  const all = flAll(), places = m.places.filter((p) => p.on && p.here).length;
  const status = m.paused ? "Paused while a game runs." : m.scanning ? "Looking through your folders…" : "Up to date.";
  $("fl-sub").textContent = `${flCount(all.count)} in ${flCount(places, "folder")}, ${size2(all.bytes)}. ${status}`;
  $("fl-spin").classList.toggle("hidden", !m.scanning || m.paused);
  $("fl-rescan").disabled = m.scanning || m.paused;

  $("fl-tiles").innerHTML = Object.keys(FL_VIEWS).filter((v) => v !== "other" && v !== "all").map((v) => {
    const t = flTotal(v);
    return `<button class="card fl-tile" data-view="${v}">${flSvg(v)}<b>${FL_VIEWS[v][0]}</b><span>${flCount(t.count)}</span><em>${size2(t.bytes)}</em></button>`;
  }).join("");
  const other = flTotal("other");
  $("fl-other").innerHTML = `<button class="link" data-view="all">All files</button>${other.count ? `<button class="link" data-view="other">Other files: ${other.count.toLocaleString("en")} (${size2(other.bytes)})</button>` : ""}
    <span>Screenshots and files from your devices are also counted under their kind.</span>`;

  $("fl-drives").innerHTML = m.drives.map((d) => `<div class="card fl-drive"><div><b>${esc(d.label)} (${esc(d.name)})</b><span>${size2(d.free)} free of ${size2(d.total)}</span></div><div class="bar"><i></i></div></div>`).join("");
  m.drives.forEach((d, i) => {
    const used = 1 - d.free / d.total, bar = $("fl-drives").children[i].querySelector("i");
    bar.style.width = `${(used * 100).toFixed(1)}%`;
    bar.className = used > 0.95 ? "hot" : used > 0.85 ? "warn" : "";
  });

  // Pictures would blink if the same rows were made again.
  const recent = JSON.stringify(m.recent);
  if (recent !== renderFiles.recent) {
    renderFiles.recent = recent;
    $("fl-recent").innerHTML = m.recent.map((f) => `<div class="row fl-recent-row" data-id="${f.id}" tabindex="0" role="button" title="Open ${esc(f.name)}">
      ${flPicture(f)}<div class="fl-text"><div class="row-title" dir="auto">${esc(f.name)}</div><div class="row-sub">${esc([f.device && `From ${f.device}`, flWhere(f.folder), flDate(f.date)].filter(Boolean).join(" · "))}</div></div>
      <span class="row-sub">${size2(f.size)}</span><button class="btn small" data-show title="Show in folder" aria-label="Show ${esc(f.name)} in its folder">${icons.folder}</button></div>`).join("");
  }
  $("fl-recent-head").classList.toggle("hidden", !m.recent.length);
  $("fl-none").classList.toggle("hidden", all.count > 0);
  $("fl-none").textContent = m.scanning ? "Your files show up here as Grim finds them." : places ? "There are no files in the chosen folders." : "No folders are chosen. Choose the ones you want to see here.";
  if (!$("fl-places").classList.contains("hidden")) renderFlPlaces();
  if (flList.view) {
    renderFlHead();
    if (old?.revision !== m.revision && flList.revision !== m.revision) flLoad(true);
  }
}

$("page-files").addEventListener("click", (e) => {
  const tile = e.target.closest("[data-view]");
  if (tile) { flOpenView(tile.dataset.view); return; }
  const row = e.target.closest(".fl-recent-row");
  if (row) send(e.target.closest("[data-show]") ? "flShow" : "flOpen", { ids: [Number(row.dataset.id)] });
});
$("fl-recent").addEventListener("keydown", (e) => {
  if (e.key === "Enter" && e.target.matches(".fl-recent-row")) send("flOpen", { ids: [Number(e.target.dataset.id)] });
});
$("fl-rescan").onclick = () => send("flRescan");

// Counts are only worked out while the page is on the screen.
let flWatching = false;
function watchFiles() {
  const on = !$("page-files").classList.contains("hidden") && !document.hidden;
  if (on !== flWatching) send("flWatch", { on: (flWatching = on) });
}
document.addEventListener("visibilitychange", watchFiles);
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", watchFiles));
navButtons.files.addEventListener("click", () => flCloseView());

// MARK: List

const FL_ROW = 54, FL_PART = 100;      // a row's height (app.css), and how many files Grim sends at once
const flList = { view: null, text: "", folder: "", sort: "date", desc: true, count: 0, bytes: 0, revision: -1, token: 0, rows: new Map(), asked: new Set(), chosen: new Set(), at: 0, from: 0 };

function flOpenView(view) {
  Object.assign(flList, { view, text: "", folder: "", sort: "date", desc: true });
  $("fl-q").value = "";
  $("fl-overview").classList.add("hidden");
  $("fl-list").classList.remove("hidden");
  $("fl-title").textContent = FL_VIEWS[view][0];
  document.querySelector(".main").scrollTop = 0;
  flReset();
  $("fl-scroll").focus();
}
function flCloseView() {
  if (!flList.view) return;
  flList.view = null;
  flList.token++;
  $("fl-list").classList.add("hidden");
  $("fl-overview").classList.remove("hidden");
}

/** Another question (search, sorting…): start at the top. */
function flReset() {
  flList.chosen.clear();
  flList.at = flList.from = 0;
  flList.wanted = -1;
  flList.count = 0;
  $("fl-scroll").scrollTop = 0;
  flList.fresh = true;
  renderFlHead();
  flLoad(true);
}

const flFirst = () => Math.floor($("fl-scroll").scrollTop / FL_ROW);
const flShown = () => Math.ceil($("fl-scroll").clientHeight / FL_ROW) + 1;

/** Asks for the parts that are on the screen. `again`: what is here is old, but stays until the new part arrives. */
function flLoad(again = false) {
  if (!flList.view) return;
  if (again) { flList.token++; flList.asked.clear(); }
  const first = Math.floor(flFirst() / FL_PART), last = Math.floor((flFirst() + flShown()) / FL_PART);
  for (let part = first; part <= last; part++) {
    if (flList.asked.has(part) || (part > first && part * FL_PART >= flList.count)) continue;
    flList.asked.add(part);
    send("flList", { token: flList.token, view: flList.view, text: flList.text, folder: flList.folder, sort: flList.sort, desc: flList.desc, offset: part * FL_PART });
  }
}

function renderFileList(m) {
  if (!flList.view || m.token !== flList.token) return;
  // The first answer to a new question replaces everything; more parts are added to it.
  if (flList.shownToken !== m.token) { flList.shownToken = m.token; flList.rows.clear(); }
  m.rows.forEach((f, i) => flList.rows.set(m.offset + i, f));
  Object.assign(flList, { count: m.count, bytes: m.bytes, revision: m.revision, fresh: false });
  flList.at = Math.min(flList.at, Math.max(0, m.count - 1));
  if (flList.rows.has(flList.wanted)) flChoose(flList.wanted);
  renderFlHead();
  renderFlRows();
  flLoad();
}

function renderFlHead() {
  const l = flList;
  $("fl-list-sub").textContent = l.fresh ? "\u00a0" : `${flCount(l.count)}, ${size2(l.bytes)}${fl?.scanning ? ". Still looking through your folders…" : ""}`;
  const places = (fl?.places || []).filter((p) => p.on && p.here);
  const options = `<option value="">Every folder</option>${places.map((p) => `<option value="${esc(p.path)}">${esc(p.name)}</option>`).join("")}`;
  if ($("fl-folder").dataset.made !== options) { $("fl-folder").innerHTML = options; $("fl-folder").dataset.made = options; }
  $("fl-folder").value = l.folder;
  document.querySelectorAll("#fl-cols [data-sort]").forEach((b) => {
    const on = b.dataset.sort === l.sort;
    b.classList.toggle("on", on);
    b.classList.toggle("up", on && !l.desc);
    b.setAttribute("aria-label", `Sort by ${b.textContent.toLowerCase()}${on ? (l.desc ? ", now descending" : ", now ascending") : ""}`);
  });
  const n = l.chosen.size;
  $("fl-chosen").textContent = n ? `${n} selected` : "Select a file to open or send it";
  document.querySelectorAll("#fl-actions [data-do]").forEach((b) => { b.disabled = !n || (n > 1 && b.dataset.one !== undefined); });
}

/** Only the rows on the screen are in the page, so 100,000 files scroll like 10. */
function renderFlRows() {
  const l = flList, first = Math.max(0, flFirst() - 6), last = Math.min(l.count, flFirst() + flShown() + 6), box = $("fl-rows");
  box.style.height = `${l.count * FL_ROW}px`;
  $("fl-empty").classList.toggle("hidden", l.count > 0 || l.fresh);
  $("fl-empty").textContent = l.text || l.folder ? "Nothing matches." : fl?.scanning ? "Nothing found yet." : "Nothing here.";
  const have = new Map([...box.children].map((r) => [r.dataset.key, r]));
  for (let i = first; i < last; i++) {
    const f = l.rows.get(i);
    const key = f ? `${i}:${f.id}:${f.date}:${f.size}` : `${i}`;
    let row = have.get(key);
    if (row) have.delete(key);
    else {
      row = document.createElement("div");
      row.className = "fl-row";
      row.dataset.key = key;
      row.dataset.i = i;
      row.id = `fl-row-${i}`;
      row.setAttribute("role", "option");
      row.style.top = `${i * FL_ROW}px`;
      if (f) row.innerHTML = `${flPicture(f)}<div class="fl-text"><div class="row-title" dir="auto" title="${esc(f.name)}">${esc(f.name)}</div><div class="row-sub" title="${esc(f.folder)}">${esc([f.device && `From ${f.device}`, flWhere(f.folder)].filter(Boolean).join(" · "))}${f.cloud ? " · In the cloud" : ""}</div></div><span>${flDate(f.date)}</span><span>${size2(f.size)}</span>`;
      box.append(row);
    }
    row.classList.toggle("sel", !!f && l.chosen.has(f.id));
    row.classList.toggle("at", i === l.at);
    row.setAttribute("aria-selected", String(!!f && l.chosen.has(f.id)));
  }
  have.forEach((r) => r.remove());
  $("fl-scroll").setAttribute("aria-activedescendant", `fl-row-${l.at}`);
}

function flChoose(i, { add = false, range = false } = {}) {
  const l = flList;
  if (i < 0 || i >= l.count) return;
  l.wanted = l.rows.has(i) ? -1 : i;                       // far away (End): chosen when its part arrives
  if (range) {
    if (!add) l.chosen.clear();
    for (let n = Math.min(l.from, i); n <= Math.max(l.from, i); n++) if (l.rows.has(n)) l.chosen.add(l.rows.get(n).id);
  } else {
    const id = l.rows.get(i)?.id, was = l.chosen.has(id);
    if (!add) l.chosen.clear();
    if (add && was) l.chosen.delete(id); else if (id) l.chosen.add(id);
    l.from = i;
  }
  l.at = i;
  renderFlHead();
  renderFlRows();
}
function flDo(cmd) { if (flList.chosen.size) send(cmd, { ids: [...flList.chosen] }); }

$("fl-scroll").addEventListener("scroll", () => {
  if (flList.drawing) return;
  flList.drawing = requestAnimationFrame(() => { flList.drawing = 0; renderFlRows(); flLoad(); });
});
new ResizeObserver(() => { if (flList.view) { renderFlRows(); flLoad(); } }).observe($("fl-scroll"));
$("fl-rows").addEventListener("click", (e) => {
  const row = e.target.closest(".fl-row");
  if (row) flChoose(Number(row.dataset.i), { add: e.ctrlKey, range: e.shiftKey });
});
$("fl-rows").addEventListener("dblclick", (e) => { if (e.target.closest(".fl-row") && !e.ctrlKey && !e.shiftKey) flDo("flOpen"); });
$("fl-scroll").addEventListener("keydown", (e) => {
  const l = flList, page = Math.max(1, flShown() - 2);
  const to = { ArrowDown: l.chosen.size ? l.at + 1 : l.at, ArrowUp: l.at - 1, PageDown: l.at + page, PageUp: l.at - page, Home: 0, End: l.count - 1 }[e.key];
  if (to !== undefined && !e.ctrlKey && !e.altKey) {
    e.preventDefault();
    if (!l.count) return;
    const i = Math.max(0, Math.min(l.count - 1, to)), s = $("fl-scroll");
    if (i * FL_ROW < s.scrollTop) s.scrollTop = i * FL_ROW;
    else if ((i + 1) * FL_ROW > s.scrollTop + s.clientHeight) s.scrollTop = (i + 1) * FL_ROW - s.clientHeight;
    flChoose(i, { range: e.shiftKey });
  } else if (e.key === "Enter" && l.chosen.size === 1) { e.preventDefault(); flDo("flOpen"); }
  else if (e.ctrlKey && e.shiftKey && e.key.toLowerCase() === "c") { e.preventDefault(); flDo("flCopy"); }
  else if (e.key === "Escape") { if (l.chosen.size) { l.chosen.clear(); renderFlHead(); renderFlRows(); } else flCloseView(); }
});
$("fl-back").onclick = flCloseView;
$("fl-actions").addEventListener("click", (e) => { const b = e.target.closest("[data-do]"); if (b) { flDo(b.dataset.do); $("fl-scroll").focus(); } });
$("fl-cols").addEventListener("click", (e) => {
  const sort = e.target.closest("[data-sort]")?.dataset.sort;
  if (!sort) return;
  // Names start at A, dates at the newest and sizes at the biggest; again turns it around.
  flList.desc = flList.sort === sort ? !flList.desc : sort !== "name";
  flList.sort = sort;
  flReset();
});
$("fl-folder").onchange = (e) => { flList.folder = e.target.value; flReset(); };
$("fl-q").addEventListener("input", () => {
  clearTimeout(flList.typing);
  flList.typing = setTimeout(() => { if (!flList.view) return; flList.text = $("fl-q").value.trim(); flReset(); }, 150);
});
$("fl-q").addEventListener("keydown", (e) => {
  if (e.key === "ArrowDown") { e.preventDefault(); $("fl-scroll").focus(); if (!flList.chosen.size) flChoose(0); }
  else if (e.key === "Escape") { if ($("fl-q").value) { $("fl-q").value = ""; $("fl-q").dispatchEvent(new Event("input")); } else flCloseView(); }
});

// MARK: Choosing folders

function renderFlPlaces() {
  const html = (fl?.places || []).map((p) => `<div class="row"><div><div class="row-title" dir="auto">${esc(p.name)}</div><div class="row-sub">${esc(p.path)}${p.here ? "" : " · Not connected"}</div></div>
    ${p.id ? `<input type="checkbox" class="switch" data-place="${esc(p.id)}" aria-label="${esc(p.name)}" ${p.on ? "checked" : ""}>` : `<button class="btn small" data-remove="${esc(p.path)}">Remove</button>`}</div>`).join("");
  if (html !== renderFlPlaces.html) $("fl-place-list").innerHTML = renderFlPlaces.html = html;
}
function flPlaces(open) {
  $("fl-places").classList.toggle("hidden", !open);
  if (open) { renderFlPlaces.html = null; renderFlPlaces(); $("fl-done").focus(); } else $("fl-choose").focus();
}
$("fl-choose").onclick = () => flPlaces(true);
$("fl-done").onclick = () => flPlaces(false);
$("fl-add").onclick = () => send("flAdd");
$("fl-place-list").addEventListener("change", (e) => { if (e.target.dataset.place) send("flPlace", { id: e.target.dataset.place, on: e.target.checked }); });
$("fl-place-list").addEventListener("click", (e) => { const b = e.target.closest("[data-remove]"); if (b) send("flRemove", { path: b.dataset.remove }); });
$("fl-places").addEventListener("mousedown", (e) => { if (e.target.id === "fl-places") flPlaces(false); });
document.addEventListener("keydown", (e) => { if (e.key === "Escape" && !$("fl-places").classList.contains("hidden")) flPlaces(false); });
