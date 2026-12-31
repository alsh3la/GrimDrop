// The Files page: an overview of the user's files by kind, collections, tags and drives. Lists and folders are in filelist.js.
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
const FL_TABS = ["dir", "shots", "audio", "video"];
/** The name of any list: a kind, a collection, a tag, favorites, a folder. */
function flName(view) {
  if (view.startsWith("c:")) return fl?.collections?.find((c) => c.id === view.slice(2))?.name || "Collection";
  if (view === "tag:") return "Favorites";
  if (view.startsWith("tag:")) return view.slice(4);
  return view === "watching" ? "Continue watching" : (FL_VIEWS[view] || FL_VIEWS.other)[0];
}
const flTagColor = (name) => fl?.tags?.find((t) => t.name.toLowerCase() === name.toLowerCase())?.color || "#94A3B8";
const flDots = (f) => (f.star ? `<svg class="fl-star" viewBox="0 0 24 24" aria-label="Favorite">${GROUP_ICONS.star[1]}</svg>` : "") + (f.tags || []).map((t) => `<i class="fl-dot" data-c="${esc(flTagColor(t))}" title="${esc(t)}"></i>`).join("");
/** Colors come from data, and inline styles aren't allowed in the page. */
const flPaint = (box) => box.querySelectorAll("[data-c]").forEach((d) => { d.style.setProperty("--c", d.dataset.c); });
const flTime = (s) => { s = Math.max(0, Math.round(s || 0)); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60; return `${h ? `${h}:${String(m).padStart(2, "0")}` : m}:${String(s % 60).padStart(2, "0")}`; };

const flSvg = (view) => `<svg viewBox="0 0 24 24" aria-hidden="true">${(FL_VIEWS[view] || FL_VIEWS.other)[1]}</svg>`;
const flCount = (n, what = "file") => `${n.toLocaleString("en")} ${what}${n === 1 ? "" : "s"}`;
const flTotal = (view) => fl?.totals.find((t) => t.view === view) || { count: 0, bytes: 0 };
const flAll = () => (fl?.totals || []).filter((t) => !["shots", "received", "watching"].includes(t.view)).reduce((a, t) => ({ count: a.count + t.count, bytes: a.bytes + t.bytes }), { count: 0, bytes: 0 });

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
function flPicture(f, big = false) {
  const thumb = (fl ? fl.thumbs : wv) && (!f.cloud || (f.drive && f.here)) && ["picture", "video", "audio"].includes(f.kind);
  return `<span class="fl-pic">${f.dir ? groupIcon("folder") : flSvg(f.kind)}${thumb ? `<img src="https://thumbs.grim.invalid/${f.drive ? "drive/" : ""}${f.id}?s=${big ? 256 : 96}&v=${f.date}-${f.size}" alt="" loading="lazy" draggable="false">` : ""}</span>`;
}
// "load" and "error" don't bubble, so they are caught on the way down.
document.addEventListener("load", (e) => { if (e.target.matches?.(".fl-pic img")) e.target.parentElement.classList.add("has"); }, true);
document.addEventListener("error", (e) => { if (e.target.matches?.(".fl-pic img")) e.target.remove(); }, true);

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
    ${flTotal("watching").count ? `<button class="link" data-view="watching">Continue watching: ${flTotal("watching").count}</button>` : ""}
    ${m.cutOff ? `<button class="link" id="fl-cut">The last change was cut off in the middle. See what was done</button>` : ""}
    <span>Screenshots and files from your devices are also counted under their kind.</span>`;

  $("fl-colls").innerHTML = (m.collections || []).filter((c) => c.pinned || !m.collections.some((x) => x.pinned)).map((c) => `<button class="card fl-coll" data-view="c:${esc(c.id)}">${groupIcon(c.icon)}<b dir="auto">${esc(c.name)}</b><span>${flCount(c.count)}</span></button>`).join("")
    + `<button class="link" id="fl-coll-all">All collections</button>`;
  $("fl-tags").innerHTML = `<button class="fl-chip" data-view="tag:"><svg class="fl-star" viewBox="0 0 24 24" aria-hidden="true">${GROUP_ICONS.star[1]}</svg>Favorites<span>${m.starred || 0}</span></button>`
    + (m.tags || []).map((t) => `<button class="fl-chip" data-view="tag:${esc(t.name)}"><i class="fl-dot" data-c="${esc(t.color)}"></i><bdi>${esc(t.name)}</bdi></button>`).join("")
    + (m.missing ? `<span class="row-sub">${flCount(m.missing, "tagged file")} can’t be found right now. Their tags are kept for 90 days.</span>` : "");
  flPaint($("fl-tags"));

  $("fl-drives").innerHTML = m.drives.map((d) => `<div class="card fl-drive" data-go="${esc(d.name)}\\" tabindex="0" role="button"><div><b>${esc(d.label)} (${esc(d.name)})</b><span>${size2(d.free)} free of ${size2(d.total)}</span></div><div class="bar"><i></i></div></div>`).join("");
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
    renderFlSide();
    if (old?.revision !== m.revision && (flIsDir() || flList.revision !== m.revision)) flLoad(true);          // tags are shown in folders too
    else renderFlRows();
  }
  if ($("fl-coll").classList.contains("hidden") === false) flcCount();
}

$("page-files").addEventListener("click", (e) => {
  const tile = e.target.closest("[data-view]");
  if (tile) { flOpenView(tile.dataset.view); return; }
  const drive = e.target.closest(".fl-drive[data-go]");
  if (drive) { flGo(drive.dataset.go); return; }
  const row = e.target.closest(".fl-recent-row");
  if (row) send(e.target.closest("[data-show]") ? "flShow" : "flOpen", { ids: [Number(row.dataset.id)] });
  if (e.target.id === "fl-cut") flCloseView("changes");
  if (e.target.id === "fl-coll-all") flMenuAt(e.target, fl.collections.map((c) => ({ text: c.name, icon: groupIcon(c.icon), note: String(c.count), run: () => flOpenView("c:" + c.id) })));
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
