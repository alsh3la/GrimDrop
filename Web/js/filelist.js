// Lists in the Files page: any kind, collection, tag or folder, as rows or as pictures, with parts, selecting, actions and the folder tree.
"use strict";

const FL_ROW = 54, FL_PART = 100, FL_HEAD = 40;      // a row's height (app.css), how many files Grim sends at once, a heading's height
const flList = {
  view: null, text: "", folder: "", tag: "", sort: "date", desc: true, group: "", grid: false,
  count: 0, bytes: 0, groups: null, error: null, revision: -1, token: 0, rows: new Map(), asked: new Set(), chosen: new Set(), at: 0, from: 0,
};
const flStore = (key, value) => { try { if (value === undefined) return JSON.parse(localStorage.getItem(key) || "null"); localStorage.setItem(key, JSON.stringify(value)); } catch { return null; } };
let flHidden = !!flStore("fl-hidden");

// What each kind of list can be grouped by, and how it starts.
const FL_GROUPS = { shots: [["day", "By day"], ["game", "By game"]], audio: [["artist", "By artist"], ["album", "By album"]], video: [["day", "By day"], ["game", "By game"]], picture: [["day", "By day"]] };
const FL_START = { shots: { group: "day", grid: true }, audio: { group: "artist" }, video: { grid: true } };
const FL_GROUP_NONE = { game: "Other", artist: "Unknown artist", album: "No album" };
const flIsDir = () => flList.view === "dir";
const flKey = () => (flIsDir() ? "dir:" + flList.folder.toLowerCase() : flList.view);

/** Sorting and look of a list, as it was left. Folders each have their own; the oldest are forgotten after 300. */
function flRemember() {
  const all = flStore("fl-views") || {}, key = flKey();
  delete all[key];
  all[key] = { sort: flList.sort, desc: flList.desc, group: flList.group, grid: flList.grid };
  const keys = Object.keys(all);
  keys.slice(0, Math.max(0, keys.length - 300)).forEach((k) => delete all[k]);
  flStore("fl-views", all);
}

function flOpenView(view, folder = "") {
  if (view === "dir" && !folder) folder = flStore("fl-last") || (fl?.places || []).find((p) => p.here)?.path || "C:\\";
  Object.assign(flList, { view, text: "", folder, tag: "", sort: view === "dir" ? "name" : "date", desc: view !== "dir", group: "", grid: false, ...FL_START[view], ...(flStore("fl-views") || {})[view === "dir" ? "dir:" + folder.toLowerCase() : view] });
  if (view === "dir") flStore("fl-last", folder);
  $("fl-q").value = "";
  $("fl-q").placeholder = ["shots", "audio"].includes(view) ? (view === "shots" ? "Search names and words in them" : "Search songs, artists, albums") : "Search by name";
  flShow("list");
  flTabs();
  renderFlSide();
  flReset();
  $("fl-scroll").focus();
}
function flCloseView(to = "overview") {
  if (flList.view) { flList.view = null; flList.token++; }
  flShow(to);
  flTabs();
}
/** Which part of the page is open: overview, list, downloads, storage or changes. */
let flShown = "overview";
function flShow(part) {
  if (part !== flShown) document.querySelector(".main").scrollTop = 0;
  if ((part === "storage") !== (flShown === "storage")) send("flStorage", { on: part === "storage" });
  if ((part === "downloads") !== (flShown === "downloads")) send("dlShow", { on: part === "downloads" });
  if (part === "changes") send("flHistory");
  flShown = part;
  ["overview", "list", "downloads", "storage", "changes"].forEach((p) => $("fl-" + p).classList.toggle("hidden", p !== part));
}
function flTabs() {
  const now = flList.view === null ? flShown : FL_TABS.includes(flList.view) ? flList.view : "";
  document.querySelectorAll("#fl-tabs .tab").forEach((t) => { t.classList.toggle("active", t.dataset.tab === now); t.setAttribute("aria-selected", String(t.dataset.tab === now)); });
}
$("fl-tabs").addEventListener("click", (e) => {
  const tab = e.target.closest(".tab")?.dataset.tab;
  if (["overview", "downloads", "storage", "changes"].includes(tab)) flCloseView(tab);
  else if (tab) flOpenView(tab);
});

// MARK: Folders

const flHistory = { back: [], forward: [] };
/** Opens a folder; `how` says whether it came from the back or forward button. */
function flGo(path, how = "new") {
  if (path.length > 3) path = path.replace(/[\\/]+$/, "");
  if (flIsDir() && flList.folder !== path) {
    if (how === "back") flHistory.forward.push(flList.folder);
    else { flHistory.back.push(flList.folder); if (how === "new") flHistory.forward = []; }
  }
  flOpenView("dir", path);
}
const flParent = (path) => { const at = path.replace(/\\+$/, "").lastIndexOf("\\"); return at < 0 || path.length <= 3 ? null : at <= 2 ? path.slice(0, 3) : path.slice(0, at); };
const flJoin = (f) => (f.folder.endsWith("\\") ? f.folder : f.folder + "\\") + f.name;
function flBack() {
  if (flIsDir()) { if (flHistory.back.length) flGo(flHistory.back.pop(), "back"); }
  else flCloseView();
}
function flForward() { if (flIsDir() && flHistory.forward.length) { const to = flHistory.forward.pop(); flGo(to, "forward"); } }
function flUp() { const up = flIsDir() && flParent(flList.folder); if (up) flGo(up); }
$("fl-back").onclick = flBack;
$("fl-fwd").onclick = flForward;
$("fl-up").onclick = flUp;
$("fl-path").addEventListener("click", (e) => { const b = e.target.closest("[data-go]"); if (b) flGo(b.dataset.go); });

// The tree: pinned folders, the usual places and the drives, each can be opened up.
const flTree = { open: new Set(flStore("fl-tree") || []), folders: new Map() };
function renderFlSide() {
  $("fl-side").classList.toggle("hidden", !flIsDir());
  $("fl-second").classList.toggle("hidden", !flIsDir() || !fl2.on);
  if (!flIsDir()) return;
  const now = flList.folder.toLowerCase();
  const node = (path, name, depth, icon) => {
    const open = flTree.open.has(path), kids = flTree.folders.get(path);
    if (open && !kids && !flTree.folders.has(path)) { flTree.folders.set(path, null); send("flTree", { path, hidden: flHidden }); }
    return `<div class="fl-node${path.toLowerCase() === now ? " on" : ""}" data-depth="${Math.min(depth, 8)}"><button class="fl-twist${open ? " open" : ""}" data-twist="${esc(path)}" aria-label="${open ? "Close" : "Open"} ${esc(name)}" aria-expanded="${open}">${flChev}</button>
      <button class="fl-folder" data-go="${esc(path)}" title="${esc(path)}">${icon || ""}<bdi>${esc(name)}</bdi></button></div>${open && kids ? kids.map((k) => node(k, k.slice(k.lastIndexOf("\\") + 1), depth + 1)).join("") : ""}`;
  };
  const part = (title, list) => (list.length ? `<div class="fl-side-head">${title}</div>${list.join("")}` : "");
  const html = part("Pinned", (fl?.pins || []).map((p) => node(p.path, p.name, 0, icons.pin)))
    + part("Places", (fl?.places || []).filter((p) => p.here).map((p) => node(p.path, p.name, 0, groupIcon("folder"))))
    + part("Drives", (fl?.drives || []).map((d) => node(d.name + "\\", `${d.label} (${d.name})`, 0, groupIcon("chip"))));
  if (html !== renderFlSide.html) $("fl-side").innerHTML = renderFlSide.html = html;
}
const flChev = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="m9.5 7 5 5-5 5"/></svg>';
function renderFileTree(m) { flTree.folders.set(m.path, m.folders); renderFlSide(); }
$("fl-side").addEventListener("click", (e) => {
  const twist = e.target.closest("[data-twist]")?.dataset.twist, go = e.target.closest("[data-go]")?.dataset.go;
  if (twist !== undefined) {
    if (!flTree.open.delete(twist)) { flTree.open.add(twist); flTree.folders.delete(twist); }
    flStore("fl-tree", [...flTree.open].slice(-60));
    renderFlSide();
  } else if (go) flGo(go);
});

// MARK: Asking Grim

/** Another question (search, sorting…): start at the top. */
function flReset() {
  flList.chosen.clear();
  Object.assign(flList, { at: 0, from: 0, wanted: -1, count: 0, groups: null, error: null, fresh: true });
  $("fl-scroll").scrollTop = 0;
  renderFlHead();
  flLoad(true);
  flPreviewSoon();
}
const flQuestion = () => ({ view: flList.view, text: flList.text, folder: flList.folder, sort: flList.sort, desc: flList.desc, group: flList.group, deep: ["shots", "audio"].includes(flList.view), hidden: flHidden, ...(flList.tag ? { tag: flList.tag.slice(1) } : {}) });

/** Asks for the parts that are on the screen. `again`: what is here is old, but stays until the new part arrives. */
function flLoad(again = false) {
  const l = flList;
  if (!l.view) return;
  if (again) { l.token++; l.asked.clear(); }
  const [a, b] = flSeen();
  for (let part = Math.floor(a / FL_PART); part <= Math.floor(b / FL_PART); part++) {
    if (l.asked.has(part) || (part * FL_PART >= l.count && l.asked.size)) continue;
    send("flList", { token: l.token, ...flQuestion(), offset: part * FL_PART, heads: !l.asked.size });
    l.asked.add(part);
  }
}

function renderFileList(m) {
  const l = flList;
  if (m.token < 0) { musicList(m); return; }
  if (m.token >= FL2_TOKEN) { renderFl2List(m); return; }
  if (!l.view || m.token !== l.token) return;
  // The first answer to a new question replaces everything; more parts are added to it.
  if (l.shownToken !== m.token) { l.shownToken = m.token; l.rows.clear(); l.groups = null; }
  m.rows.forEach((f, i) => l.rows.set(m.offset + i, f));
  if (m.groups) l.groups = m.groups;
  Object.assign(l, { count: m.count, bytes: m.bytes, revision: m.revision, error: m.error, fresh: false });
  l.at = Math.min(l.at, Math.max(0, m.count - 1));
  if (l.rows.has(l.wanted)) flChoose(l.wanted);
  // A folder that was just made is selected when it shows up.
  if (l.newName && flIsDir()) { const made = [...l.rows].find(([, f]) => f.name === l.newName); if (made) { l.newName = null; flChoose(made[0]); flShowRow(made[0]); } }
  renderFlHead();
  renderFlRows();
  flLoad();
  if (l.chosen.size) flPreviewSoon();
}
/** The open folder changed on the disk. */
function renderFileFolder() { if (flIsDir()) flLoad(true); }

// MARK: Where things are

/** Rows or pictures, in parts with headings: how many beside each other, how high, and where each part starts. */
function flShape() {
  const l = flList, width = $("fl-scroll").clientWidth || 600, least = l.view === "video" ? 210 : 164;
  const cols = l.grid ? Math.max(1, Math.floor((width - 16) / least)) : 1, wide = l.grid ? (width - 16) / cols : width, high = l.grid ? Math.round(wide * 0.6) + 48 : FL_ROW;
  const parts = [];
  let top = l.grid ? 8 : 0, start = 0;
  for (const g of l.group && l.groups?.length ? l.groups : [{ name: null, count: l.count }]) {
    const head = g.name === null ? 0 : FL_HEAD;
    parts.push({ name: g.name, start, count: g.count, top, head });
    top += head + Math.ceil(g.count / cols) * high;
    start += g.count;
  }
  return { cols, wide, high, parts, height: top };
}
function flPlaceOf(i, s = flShape()) {
  const p = s.parts.findLast((x) => x.start <= i && x.count) || s.parts[0], n = i - p.start;
  return { x: (n % s.cols) * s.wide + (flList.grid ? 8 : 0), y: p.top + p.head + Math.floor(n / s.cols) * s.high, part: p, row: Math.floor(n / s.cols), col: n % s.cols };
}
/** First and last file on the screen, with some to spare. */
function flSeen(spare = 0, s = flShape()) {
  const box = $("fl-scroll"), y1 = box.scrollTop - spare, y2 = box.scrollTop + (box.clientHeight || 600) + spare;
  let first = Infinity, last = 0;
  for (const p of s.parts) {
    const end = p.top + p.head + Math.ceil(p.count / s.cols) * s.high;
    if (end <= y1 || p.top >= y2 || !p.count) continue;
    first = Math.min(first, p.start + Math.max(0, Math.floor((y1 - p.top - p.head) / s.high)) * s.cols);
    last = Math.max(last, p.start + Math.min(p.count, (Math.floor((y2 - p.top - p.head) / s.high) + 1) * s.cols) - 1);
  }
  return first === Infinity ? [0, 0] : [first, Math.max(first, last)];
}
/** The next file in a direction, over the edges of parts too. */
function flBeside(i, dx, dy) {
  const s = flShape();
  if (dx) return i + dx;
  let at = flPlaceOf(i, s), left = Math.abs(dy), to = i;
  while (left-- > 0) {
    const next = at.row + Math.sign(dy), rows = Math.ceil(at.part.count / s.cols);
    let part = at.part, row = next;
    if (next < 0 || next >= rows) {
      part = dy > 0 ? s.parts.slice(s.parts.indexOf(part) + 1).find((p) => p.count) : s.parts.slice(0, s.parts.indexOf(part)).findLast((p) => p.count);
      if (!part) return dy > 0 ? (s.cols === 1 ? flList.count - 1 : to) : to;
      row = dy > 0 ? 0 : Math.ceil(part.count / s.cols) - 1;
    }
    to = Math.min(part.start + part.count - 1, part.start + row * s.cols + at.col);
    at = { ...flPlaceOf(to, s), col: at.col };
  }
  return to;
}

// MARK: Drawing

function flGroupName(name) {
  if (flList.group !== "day") return name || FL_GROUP_NONE[flList.group];
  const [y, m, d] = name.split("-").map(Number), day = new Date(y, m - 1, d), days = Math.round((new Date().setHours(0, 0, 0, 0) - day) / 864e5);
  return days === 0 ? "Today" : days === 1 ? "Yesterday" : day.toLocaleDateString("en-GB", { weekday: "long", day: "numeric", month: "long", year: "numeric" });
}

function renderFlHead() {
  const l = flList, dir = flIsDir();
  if (!l.view) return;
  $("fl-title").classList.toggle("hidden", dir);
  $("fl-path").classList.toggle("hidden", !dir);
  $("fl-title").textContent = dir ? "" : flName(l.view);
  if (dir) {
    const parts = l.folder.split("\\").filter(Boolean);
    const html = parts.map((p, i) => `<button data-go="${esc(i ? parts.slice(0, i + 1).join("\\") : p + "\\")}"><bdi>${esc(p)}</bdi></button>`).join(flChev);
    if (html !== renderFlHead.path) $("fl-path").innerHTML = renderFlHead.path = html;
  }
  $("fl-back").disabled = dir && !flHistory.back.length;
  $("fl-back").title = dir ? "Back (Alt+Left)" : "Back to the overview";
  $("fl-back").setAttribute("aria-label", $("fl-back").title);
  $("fl-fwd").classList.toggle("hidden", !dir);
  $("fl-up").classList.toggle("hidden", !dir);
  $("fl-fwd").disabled = !flHistory.forward.length;
  $("fl-up").disabled = !dir || !flParent(l.folder);
  $("fl-list-sub").textContent = l.fresh ? "\u00a0" : l.error || `${flCount(l.count, dir ? "item" : "file")}${dir && !l.bytes ? "" : ", " + size2(l.bytes)}${fl?.scanning && !dir ? ". Still looking through your folders…" : ""}`;

  const select = (id, options, value) => {
    const html = options.map(([v, name]) => `<option value="${esc(v)}">${esc(name)}</option>`).join("");
    if ($(id).dataset.made !== html) { $(id).innerHTML = html; $(id).dataset.made = html; }
    $(id).value = value;
    $(id).classList.toggle("hidden", options.length < 2);
  };
  select("fl-folder", dir ? [] : [["", "Every folder"], ...(fl?.places || []).filter((p) => p.on && p.here).map((p) => [p.path, p.name])], l.folder);
  select("fl-group", FL_GROUPS[l.view] ? [["", "Not grouped"], ...FL_GROUPS[l.view]] : [], l.group);
  select("fl-tag", dir || l.view.startsWith("tag:") ? [] : [["", "Any tag"], ...(fl?.starred || l.tag === "+" ? [["+", "Favorites"]] : []), ...(fl?.tags || []).map((t) => ["+" + t.name, t.name])], l.tag);
  $("fl-grid").classList.toggle("on", l.grid);
  $("fl-grid").setAttribute("aria-pressed", String(l.grid));
  $("fl-cols").classList.toggle("hidden", l.grid);
  $("fl-cols").querySelector('[data-sort="date"]').textContent = dir ? "Changed" : "Date";
  document.querySelectorAll("#fl-cols [data-sort]").forEach((b) => {
    const on = b.dataset.sort === l.sort && !l.group;
    b.classList.toggle("on", on);
    b.classList.toggle("up", on && !l.desc);
    b.setAttribute("aria-label", `Sort by ${b.textContent.toLowerCase()}${on ? (l.desc ? ", now descending" : ", now ascending") : ""}`);
  });
  const n = l.chosen.size;
  if (fl2.on && dir) renderFl2();
  $("fl-chosen").textContent = n ? `${n.toLocaleString("en")} selected` : "Select a file to open or send it";
  document.querySelectorAll("#fl-actions [data-do]").forEach((b) => { b.disabled = b.dataset.do !== "more" && (!n || (n > 1 && b.dataset.one !== undefined)); });
}

/** What is said under a file's name. */
function flSub(f) {
  if (f.dir) return f.hidden ? "Hidden folder" : "Folder";
  if (flList.view === "audio") return [f.artist, f.album].filter(Boolean).join(" · ") || flWhere(f.folder);
  return [f.cloud && "In the cloud", f.hidden && "Hidden", f.device && `From ${f.device}`, f.seconds > 0 && flTime(f.seconds), f.height > 0 && `${f.width} × ${f.height}`, !flIsDir() && flWhere(f.folder)].filter(Boolean).join(" · ") || (FL_VIEWS[f.kind] || FL_VIEWS.other)[0].replace(/s$/, "").replace("Other file", "File");
}
const flShownName = (f) => (flList.view === "audio" && f.title ? f.title : f.name);

/** Only what is on the screen is in the page, so 100,000 files scroll like 10. */
function renderFlRows() {
  const l = flList;
  if (!l.view) return;
  const s = flShape(), box = $("fl-rows"), [first, last] = flSeen(300, s), seen = $("fl-scroll");
  box.style.height = `${s.height}px`;
  box.classList.toggle("grid", l.grid);
  $("fl-empty").classList.toggle("hidden", l.count > 0 || l.fresh);
  $("fl-empty").textContent = l.error || (l.text || l.tag || (l.folder && !flIsDir()) ? "Nothing matches." : flIsDir() ? "This folder is empty." : fl?.scanning ? "Nothing found yet." : "Nothing here.");
  const have = new Map([...box.children].map((r) => [r.dataset.key, r]));
  for (const p of s.parts) {
    if (!p.head || p.top + p.head < seen.scrollTop - 300 || p.top > seen.scrollTop + seen.clientHeight + 300) continue;
    const key = `h:${p.name}:${p.count}`;
    let head = have.get(key);
    if (head) have.delete(key);
    else {
      head = document.createElement("div");
      head.className = "fl-part";
      head.dataset.key = key;
      head.setAttribute("role", "presentation");
      head.innerHTML = `<b dir="auto">${esc(flGroupName(p.name))}</b><span>${p.count.toLocaleString("en")}</span>`;
      box.append(head);
    }
    head.style.top = `${p.top}px`;
  }
  for (let i = first; i <= last && i < l.count; i++) {
    const f = l.rows.get(i);
    const key = f ? `${i}:${f.id}:${f.date}:${f.size}:${l.grid}:${f.star}:${f.tags}:${f.seconds}:${f.title}` : `${i}:${l.grid}`;
    let row = have.get(key);
    if (row) have.delete(key);
    else {
      row = document.createElement("div");
      row.className = l.grid ? "fl-row fl-cell" : "fl-row";
      row.dataset.key = key;
      row.dataset.i = i;
      row.id = `fl-row-${i}`;
      row.setAttribute("role", "option");
      if (f) {
        const text = `<div class="fl-text"><div class="row-title" title="${esc(f.name)}"><bdi>${esc(flShownName(f))}</bdi>${flDots(f)}</div><div class="row-sub" title="${esc(f.folder)}">${esc(flSub(f))}</div></div>`;
        row.innerHTML = flPicture(f, l.grid) + text + (l.grid ? "" : `<span>${flDate(f.date)}</span><span>${f.dir ? "" : l.view === "audio" && f.seconds ? flTime(f.seconds) : size2(f.size)}</span>`);
        row.classList.toggle("faint", !!f.hidden);
        flPaint(row);
      }
      box.append(row);
    }
    const at = flPlaceOf(i, s);
    row.style.top = `${at.y}px`;
    row.style.left = l.grid ? `${at.x}px` : "";
    row.style.width = l.grid ? `${s.wide}px` : "";
    row.style.height = `${s.high}px`;
    row.classList.toggle("sel", !!f && l.chosen.has(f.id));
    row.classList.toggle("at", i === l.at);
    row.setAttribute("aria-selected", String(!!f && l.chosen.has(f.id)));
  }
  have.forEach((r) => r.remove());
  seen.setAttribute("aria-activedescendant", `fl-row-${l.at}`);
}

// MARK: Selecting

const flOne = () => (flList.chosen.size === 1 ? flChosenRows()[0] : null);
const flChosenRows = () => [...flList.rows.values()].filter((f) => flList.chosen.has(f.id));

function flChoose(i, { add = false, range = false } = {}) {
  const l = flList;
  if (i < 0 || i >= l.count) return;
  l.wanted = l.rows.has(i) ? -1 : i;                       // far away (End): chosen when its part arrives
  if (range) {
    if (!add) l.chosen.clear();
    const a = Math.min(l.from, i), b = Math.max(l.from, i);
    let whole = true;
    for (let n = a; n <= b; n++) if (l.rows.has(n)) l.chosen.add(l.rows.get(n).id); else whole = false;
    if (!whole) { l.wanted = -1; flAskIds(a, b - a + 1); }          // some of them were never on the screen
  } else {
    const id = l.rows.get(i)?.id, was = l.chosen.has(id);
    if (!add) l.chosen.clear();
    if (add && was) l.chosen.delete(id); else if (id) l.chosen.add(id);
    l.from = i;
  }
  l.at = i;
  renderFlHead();
  renderFlRows();
  flPreviewSoon();
}
function flAskIds(from, count) { flList.idsToken = (flList.idsToken || 0) + 1; send("flIds", { token: flList.idsToken, ...flQuestion(), from, count }); }
function renderFileIds(m) {
  if (m.token !== flList.idsToken) return;
  m.ids.forEach((id) => flList.chosen.add(id));
  renderFlHead();
  renderFlRows();
}
function flShowRow(i) {
  const s = flShape(), at = flPlaceOf(i, s), box = $("fl-scroll"), top = at.row === 0 ? at.part.top : at.y;
  if (top < box.scrollTop) box.scrollTop = top;
  else if (at.y + s.high > box.scrollTop + box.clientHeight) box.scrollTop = at.y + s.high - box.clientHeight;
}
/** Typing letters in a folder goes to the next name that starts with them. */
function flType(letter) {
  clearTimeout(flType.t);
  flType.text = (flType.text || "") + letter;
  flType.t = setTimeout(() => { flType.text = ""; }, 900);
  send("flFind", { token: flList.token, ...flQuestion(), start: flType.text, after: flType.text.length > 1 ? flList.at : flList.chosen.size ? flList.at + 1 : 0 });
}
function renderFileFound(m) { if (m.token === flList.token && m.at >= 0) { flShowRow(m.at); flLoad(); flChoose(m.at); } }

// MARK: Actions

function flDo(cmd, extra = {}) { if (flList.chosen.size) send(cmd, { ids: [...flList.chosen], ...extra }); }
/** Double click or Enter. */
function flActivate() {
  const f = flOne();
  if (!f) return;
  if (f.dir) flGo(flJoin(f));
  else if (flList.view === "audio") flPlay(f);
  else if (["shots", "video", "watching"].includes(flList.view)) flView(flList.at);
  else flDo("flOpen");
}

/** Everything that can be done with what is selected. Other scripts add to it. */
const flMenuParts = [];
function flItems() {
  const l = flList, n = l.chosen.size, rows = flChosenRows(), one = flOne(), dir = flIsDir();
  const items = [];
  if (n) {
    if (one?.dir) items.push({ text: "Open", key: "Enter", run: () => flGo(flJoin(one)) }, { text: "Open in Explorer", run: () => flDo("flOpen") });
    else if (one) items.push({ text: "Open", key: l.view === "audio" ? "" : "Enter", run: () => flDo("flOpen") }, { text: "Large view", key: "Space", run: () => flView(l.at) });
    if (one && ["audio", "video"].includes(one.kind)) items.push({ text: "Play in Grim", run: () => (one.kind === "audio" ? flPlay(one) : flView(l.at)) });
    if (one) items.push({ text: "Show in Explorer", run: () => flDo("flShow") });
    if (one && !dir && !one.dir) items.push({ text: "Go to its folder", run: () => flGo(one.folder) });
    items.push({ text: "Send", run: () => flDo("flSend") }, { text: "Put on Shelf", run: () => flDo("flShelf") }, { text: n > 1 ? "Copy paths" : "Copy path", key: "Ctrl+Shift+C", run: () => flDo("flCopy") });
    if (one?.kind === "picture") items.push({ text: "Copy picture", run: () => flDo("flPicture") });
    if (rows.length && rows.every((f) => f.kind === "picture")) items.push(rows.some((f) => f.shot) ? { text: n > 1 ? "Not screenshots" : "Not a screenshot", run: () => flDo("flShot", { on: false }) } : dir ? null : { text: n > 1 ? "These are screenshots" : "This is a screenshot", run: () => flDo("flShot", { on: true }) });
    if (one?.dir) items.push({ text: "Pin beside Folders", run: () => send("flPin", { path: flJoin(one), on: true }) });
  }
  flMenuParts.forEach((add) => items.push(...add({ n, rows, one, dir })));
  if (dir) items.push(null, { text: fl?.pins?.some((p) => p.path.toLowerCase() === l.folder.toLowerCase()) ? "Unpin this folder" : "Pin this folder", run() { send("flPin", { path: l.folder, on: this.text[0] === "P" }); } }, { text: "Open in Terminal", run: () => send("flTerminal", { path: one?.dir ? flJoin(one) : l.folder }) });
  return items.filter((x, i, all) => x || (i && all[i - 1]));
}
/** A menu at a place on the screen: [{ text, icon, note, key, danger, on, run }], null = a line. */
function flMenu(x, y, items) {
  const menu = $("fl-menu"), back = document.activeElement;
  if (!items.length) return;
  menu.innerHTML = items.map((it, i) => (it ? `<button role="menuitem" data-i="${i}" class="${it.danger ? "danger" : ""}">${it.icon || ""}<bdi>${esc(it.text)}</bdi>${it.on ? icons.check : it.key || it.note ? `<kbd>${esc(it.key || it.note)}</kbd>` : ""}</button>` : "<hr>")).join("");
  flPaint(menu);
  menu.classList.remove("hidden");
  menu.style.left = `${Math.max(8, Math.min(x, innerWidth - menu.offsetWidth - 8))}px`;
  menu.style.top = `${Math.max(8, Math.min(y, innerHeight - menu.offsetHeight - 8))}px`;
  menu.querySelector("button").focus();
  flMenu.items = items;
  flMenu.close = () => { menu.classList.add("hidden"); flMenu.close = null; back?.focus?.(); };
}
const flMenuAt = (el, items) => { const r = el.getBoundingClientRect(); flMenu(r.left, r.bottom + 4, items); };
$("fl-menu").addEventListener("click", (e) => { const b = e.target.closest("[data-i]"); if (b) { const it = flMenu.items[b.dataset.i]; flMenu.close?.(); it.run(); } });
$("fl-menu").addEventListener("keydown", (e) => {
  const all = [...$("fl-menu").querySelectorAll("button")], at = all.indexOf(document.activeElement);
  if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); all[(at + (e.key === "ArrowDown" ? 1 : -1) + all.length) % all.length].focus(); }
  else if (e.key === "Escape" || e.key === "Tab") { e.preventDefault(); e.stopPropagation(); flMenu.close?.(); }
});
document.addEventListener("mousedown", (e) => { if (flMenu.close && !e.target.closest("#fl-menu")) flMenu.close(); });
window.addEventListener("blur", () => flMenu.close?.());

$("fl-scroll").addEventListener("scroll", () => {
  if (flList.drawing) return;
  flList.drawing = requestAnimationFrame(() => { flList.drawing = 0; renderFlRows(); flLoad(); });
});
new ResizeObserver(() => { if (flList.view) { renderFlRows(); flLoad(); } }).observe($("fl-scroll"));
$("fl-rows").addEventListener("click", (e) => {
  const row = e.target.closest(".fl-row");
  if (row) flChoose(Number(row.dataset.i), { add: e.ctrlKey, range: e.shiftKey });
});
$("fl-rows").addEventListener("dblclick", (e) => { if (e.target.closest(".fl-row") && !e.ctrlKey && !e.shiftKey) flActivate(); });
$("fl-scroll").addEventListener("contextmenu", (e) => {
  e.preventDefault();
  const i = Number(e.target.closest(".fl-row")?.dataset.i ?? -1), f = flList.rows.get(i);
  if (f && !flList.chosen.has(f.id)) flChoose(i);
  else if (!f) { flList.chosen.clear(); renderFlHead(); renderFlRows(); }
  flMenu(e.clientX, e.clientY, flItems());
});
$("fl-scroll").addEventListener("keydown", (e) => {
  const l = flList, box = $("fl-scroll"), page = Math.max(1, Math.floor(box.clientHeight / flShape().high) - 1), first = !l.chosen.size;
  const grid = l.grid ? { ArrowLeft: () => flBeside(l.at, -1, 0), ArrowRight: () => flBeside(l.at, 1, 0) } : {};
  const to = { ArrowDown: () => (first ? l.at : flBeside(l.at, 0, 1)), ArrowUp: () => flBeside(l.at, 0, -1), PageDown: () => flBeside(l.at, 0, page), PageUp: () => flBeside(l.at, 0, -page), Home: () => 0, End: () => l.count - 1, ...grid }[e.key];
  const key = e.key.toLowerCase();
  if (to && !e.ctrlKey && !e.altKey) {
    e.preventDefault();
    if (!l.count) return;
    const i = Math.max(0, Math.min(l.count - 1, to()));
    flShowRow(i);
    flChoose(i, { range: e.shiftKey });
  }
  else if (e.altKey && e.key === "ArrowLeft") { e.preventDefault(); flBack(); }
  else if (e.altKey && e.key === "ArrowRight") { e.preventDefault(); flForward(); }
  else if ((e.altKey && e.key === "ArrowUp") || (e.key === "Backspace" && flIsDir())) { e.preventDefault(); flUp(); }
  else if (e.key === "Enter" && l.chosen.size === 1) { e.preventDefault(); flActivate(); }
  else if (e.key === " " && !flType.text && l.chosen.size) { e.preventDefault(); flView(l.at); }
  else if (e.ctrlKey && key === "a") { e.preventDefault(); l.chosen.clear(); flAskIds(0, l.count); }
  else if (e.ctrlKey && e.shiftKey && key === "c") { e.preventDefault(); flDo("flCopy"); }
  else if (e.key === "ContextMenu" || (e.shiftKey && e.key === "F10")) { e.preventDefault(); flMenuAt(document.getElementById(`fl-row-${l.at}`) || box, flItems()); }
  else if (e.key === "Escape") { if (l.chosen.size) { l.chosen.clear(); renderFlHead(); renderFlRows(); flPreviewSoon(); } else flCloseView(); }
  else if (flIsDir() && e.key.length === 1 && !e.ctrlKey && !e.altKey) { e.preventDefault(); flType(e.key); }
});
$("fl-actions").addEventListener("click", (e) => {
  const b = e.target.closest("[data-do]");
  if (!b) return;
  if (b.dataset.do === "more") { flMenuAt(b, flItems()); return; }
  if (b.dataset.do === "flOpen" && flOne()?.dir) flActivate(); else flDo(b.dataset.do);
  $("fl-scroll").focus();
});

// MARK: Sorting, grouping, filtering

function flChange(change) { Object.assign(flList, change); flRemember(); flReset(); }
$("fl-cols").addEventListener("click", (e) => {
  const sort = e.target.closest("[data-sort]")?.dataset.sort;
  // Names start at A, dates at the newest and sizes at the biggest; again turns it around. Sorting ends grouping.
  if (sort) flChange({ desc: flList.sort === sort && !flList.group ? !flList.desc : sort !== "name", sort, group: "" });
});
$("fl-group").onchange = (e) => flChange({ group: e.target.value });
$("fl-folder").onchange = (e) => { flList.folder = e.target.value; flReset(); };
$("fl-tag").onchange = (e) => { flList.tag = e.target.value; flReset(); };
$("fl-grid").onclick = () => { flList.grid = !flList.grid; flRemember(); renderFlHead(); $("fl-rows").replaceChildren(); renderFlRows(); flShowRow(flList.at); flLoad(); $("fl-scroll").focus(); };
$("fl-view-more").onclick = (e) => {
  const l = flList, by = (sort, text) => ({ text, on: l.sort === sort && !l.group, run: () => flChange({ sort, desc: l.sort === sort ? !l.desc : sort !== "name", group: "" }) });
  const items = [by("name", "Sort by name"), by("date", "Sort by date"), by("size", "Sort by size")];
  if (["video", "audio"].includes(l.view)) items.push(by("length", "Sort by length"));
  if (flIsDir()) items.push(null, { text: "Show hidden files", on: flHidden, run: () => { flHidden = !flHidden; flStore("fl-hidden", flHidden); flTree.folders.clear(); renderFlSide(); flReset(); } });
  if (l.view === "shots") items.push(null, { text: "Look for words in screenshots", on: fl?.readShots, run: () => send("flReadShots", { on: !fl?.readShots }) });
  if (l.view.startsWith("c:")) items.push(null, { text: "Edit this collection…", run: () => flcOpen(fl.collections.find((c) => c.id === l.view.slice(2))) });
  if (l.view.startsWith("tag:") && l.view.length > 4) items.push(null, { text: "Rename or recolor this tag…", run: () => flTagEdit(l.view.slice(4)) });
  flMenuAt(e.currentTarget, items);
};
$("fl-q").addEventListener("input", () => {
  clearTimeout(flList.typing);
  flList.typing = setTimeout(() => { if (!flList.view) return; flList.text = $("fl-q").value.trim(); flReset(); }, 150);
});
$("fl-q").addEventListener("keydown", (e) => {
  if (e.key === "ArrowDown") { e.preventDefault(); $("fl-scroll").focus(); if (!flList.chosen.size) flChoose(0); }
  else if (e.key === "Escape") { if ($("fl-q").value) { $("fl-q").value = ""; $("fl-q").dispatchEvent(new Event("input")); } else flCloseView(); }
});
// The mouse's own back and forward buttons.
$("page-files").addEventListener("mouseup", (e) => { if (e.button === 3) flBack(); else if (e.button === 4) flForward(); });

/** Asks for a name in Grim's own dialog. Gives back { name, color }, "delete", or null. `check` returns what is wrong with it, or "". */
function flAsk({ title, text = "", value = "", action = "Save", colors = null, color = null, canDelete = false, select = 0, check = () => "" }) {
  const back = document.activeElement, box = $("fl-name"), input = $("fln-input");
  $("fln-title").textContent = title;
  $("fln-text").textContent = text;
  $("fln-text").classList.toggle("hidden", !text);
  $("fln-yes").textContent = action;
  $("fln-delete").classList.toggle("hidden", !canDelete);
  $("fln-error").textContent = "";
  input.value = value;
  let picked = color || colors?.[0]?.[0];
  $("fln-colors").innerHTML = (colors || []).map(([c, name]) => `<button type="button" class="cd-swatch" data-c="${c}" title="${name}" aria-label="${name}"></button>`).join("");
  const paint = () => { flPaint($("fln-colors")); $("fln-colors").querySelectorAll("button").forEach((b) => b.classList.toggle("active", b.dataset.c === picked)); };
  paint();
  box.classList.remove("hidden");
  input.focus();
  input.setSelectionRange(0, select || value.length);
  return new Promise((done) => {
    const end = (answer) => { box.classList.add("hidden"); box.onkeydown = box.onmousedown = box.querySelector("form").onsubmit = null; back?.focus?.(); done(answer); };
    $("fln-colors").onclick = (e) => { if (e.target.dataset.c) { picked = e.target.dataset.c; paint(); } };
    $("fln-no").onclick = () => end(null);
    $("fln-delete").onclick = () => end("delete");
    box.onmousedown = (e) => { if (e.target === box) end(null); };
    box.onkeydown = (e) => { if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); end(null); } };
    box.querySelector("form").onsubmit = (e) => {
      e.preventDefault();
      const name = input.value.trim(), wrong = name ? check(name) : "Type a name first.";
      if (wrong) $("fln-error").textContent = wrong; else end({ name, color: picked });
    };
  });
}
