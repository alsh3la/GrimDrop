"use strict";
// Grim Spotlight: a search box over everything. Grim (C#) does the searching; this page shows the results and keys.
const wv = window.chrome && window.chrome.webview;
const $ = (id) => document.getElementById(id);
const q = $("q");

let seq = 0;
let items = [];
let sel = 0;
let pending = null;            // id waiting for a second Enter (shut down, restart…)
let lastQuery = "";

const glyphs = {
  grim: '<path d="M4 12a8 8 0 1 0 16 0A8 8 0 0 0 4 12z"/><path d="M9 10h.01M15 10h.01M9 15c1.8 1.3 4.2 1.3 6 0"/>',
  send: '<path d="M12 19V5m0 0-6 6m6-6 6 6"/>',
  grab: '<path d="M4 8V5a1 1 0 0 1 1-1h3M16 4h3a1 1 0 0 1 1 1v3M20 16v3a1 1 0 0 1-1 1h-3M8 20H5a1 1 0 0 1-1-1v-3M8 10h8M8 14h5"/>',
  mic: '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/>',
  awake: '<path d="M5 9h11v5a5 5 0 0 1-5 5h-1a5 5 0 0 1-5-5zM16 10h1.5a2.5 2.5 0 0 1 0 5H16M8 3v2M11 3v2M14 3v2"/>',
  display: '<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M9 20h6M12 16v4"/>',
  boost: '<path d="M13 3 5 14h6l-1 7 8-11h-6z"/>',
  clean: '<path d="M4 20h16M7 20l2-9h6l2 9M10 11V4h4v7"/>',
  git: '<circle cx="6" cy="6" r="2"/><circle cx="6" cy="18" r="2"/><circle cx="18" cy="9" r="2"/><path d="M6 8v8M18 11c0 4-6 3-11 5"/>',
  clip: '<rect x="6" y="4" width="12" height="17" rx="2"/><path d="M9 4V3h6v1M9 10h6M9 14h4"/>',
  update: '<path d="M20 12a8 8 0 1 1-2.3-5.6M20 4v4h-4"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M12 2v3M12 19v3M2 12h3M19 12h3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M4.9 19.1 7 17M17 7l2.1-2.1"/>',
  lock: '<rect x="5" y="11" width="14" height="10" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>',
  sleep: '<path d="M20 14.5A8 8 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5z"/>',
  power: '<path d="M12 3v8M6.3 7.3a8 8 0 1 0 11.4 0"/>',
  trash: '<path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3"/>',
  app: '<rect x="4" y="4" width="7" height="7" rx="1.5"/><rect x="13" y="4" width="7" height="7" rx="1.5"/><rect x="4" y="13" width="7" height="7" rx="1.5"/><rect x="13" y="13" width="7" height="7" rx="1.5"/>',
  terminal: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="m7 9 3 3-3 3M12 15h5"/>',
  folder: '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
  file: '<path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/>',
  sound: '<path d="M4 10v4h4l5 4V6L8 10zM16 9a4 4 0 0 1 0 6M18.5 6.5a8 8 0 0 1 0 11"/>',
  bluetooth: '<path d="m7 7 10 10-5 4V3l5 4L7 17"/>',
  network: '<path d="M2 9a15 15 0 0 1 20 0M5 12.5a10 10 0 0 1 14 0M8.5 16a5 5 0 0 1 7 0M12 19.5h.01"/>',
  storage: '<ellipse cx="12" cy="6" rx="8" ry="3"/><path d="M4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3"/>',
  calc: '<rect x="5" y="3" width="14" height="18" rx="2"/><path d="M8 7h8M8 12h.01M12 12h.01M16 12h.01M8 16h.01M12 16h.01M16 16h.01"/>',
  shelf: '<path d="M4 9h16v10a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1zM4 9l2-4h12l2 4M9 13h6"/>',
  phone: '<rect x="7" y="2.5" width="10" height="19" rx="2.5"/><path d="M11 18.5h2"/>',
  link: '<path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1"/>',
  search: '<circle cx="11" cy="11" r="6.5"/><path d="m16 16 4.5 4.5"/>',
  pin: '<path d="M9 4h6l-1 6 3 3H7l3-3zM12 13v7"/>',
};

function send(cmd, extra = {}) { if (wv) wv.postMessage({ cmd, ...extra }); }
function esc(s) {
  return String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

/// Bold the part of the name that matched what was typed.
function highlight(title, query) {
  const t = String(title), needle = query.trim().toLowerCase();
  const i = needle ? t.toLowerCase().indexOf(needle) : -1;
  if (i < 0) return esc(t);
  return esc(t.slice(0, i)) + "<mark>" + esc(t.slice(i, i + needle.length)) + "</mark>" + esc(t.slice(i + needle.length));
}

function icon(it) {
  if (it.icon) return `<span class="ico"><img src="${esc(it.icon)}" alt=""></span>`;
  const g = it.svg || glyphs[it.glyph] || (it.kind === "folder" ? glyphs.folder : it.kind === "file" ? glyphs.file : glyphs.app);
  return `<span class="ico glyph"><svg viewBox="0 0 24 24">${g}</svg></span>`;
}

function render() {
  if (panel) return;
  const box = $("results");
  if (!items.length) {
    box.classList.add("hidden");
    $("foot").classList.add("hidden");
    resize();
    return;
  }
  let html = "", lastGroup = null;
  items.forEach((it, i) => {
    const group = lastQuery.trim() === "" ? (it.pinned ? "Pinned" : "Recent")
      : i === 0 && !["calc", "url", "path", "run"].includes(it.kind) ? "Top hit" : it.group;
    if (group && group !== lastGroup) html += `<div class="group">${esc(group)}</div>`;
    lastGroup = group ?? lastGroup;
    const confirm = pending === it.id;
    html += `<div class="item ${esc(it.kind)}${i === sel ? " sel" : ""}${confirm ? " confirm" : ""}" data-i="${i}" role="option" aria-selected="${i === sel}">
      ${icon(it)}
      <div class="body">
        <div class="title">${it.kind === "calc" ? esc(it.title) : highlight(it.title, lastQuery)}</div>
        ${it.sub || confirm ? `<div class="sub">${esc(confirm ? it.confirm : it.sub)}</div>` : ""}
      </div>
      ${it.canPin ? `<button class="pin${it.pinned ? " on" : ""}" data-pin="${i}" title="${it.pinned ? "Unpin" : "Pin"} (Ctrl+P)" tabindex="-1"><svg viewBox="0 0 24 24">${glyphs.pin}</svg></button>` : ""}
      ${it.tag ? `<span class="tag">${esc(it.tag)}</span>` : ""}
    </div>`;
  });
  box.innerHTML = html;
  box.classList.remove("hidden");
  footer();
  box.querySelector(".item.sel")?.scrollIntoView({ block: "nearest" });
  resize();
}

function footer() {
  const it = items[sel];
  $("foot").classList.remove("hidden");
  const keys = [`<span><kbd>↵</kbd>${it?.kind === "calc" || it?.kind === "clip" ? "Copy" : "Open"}</span>`];
  if (it?.canFolder) keys.push("<span><kbd>Ctrl ↵</kbd>Show in folder</span>");
  if (it?.kind === "folder") keys.push("<span><kbd>Shift ↵</kbd>In Grim</span>");
  if (it?.canAdmin) keys.push("<span><kbd>Shift ↵</kbd>As admin</span>");
  if (it?.canCopy && it.kind !== "calc" && it.kind !== "clip") keys.push("<span><kbd>Ctrl Shift C</kbd>Copy path</span>");
  if (it?.canPin) keys.push(`<span><kbd>Ctrl P</kbd>${it.pinned ? "Unpin" : "Pin"}</span>`);
  $("keys").innerHTML = keys.join("");
  $("foot-note").textContent = noFiles ? "File search needs the Windows Search service." : "";
}

let noFiles = false;
let resizeTimer = 0;
function resize() {
  cancelAnimationFrame(resizeTimer);
  resizeTimer = requestAnimationFrame(() => send("size", { h: Math.ceil($("spot").getBoundingClientRect().height) }));
}

function move(by) {
  if (!items.length) return;
  sel = (sel + by + items.length) % items.length;
  pending = null;
  render();
}

function run(mode) {
  const it = items[sel];
  if (!it) return;
  if (it.kind === "panel") { if (mode === "open") { const text = lastQuery.trim(); q.value = ""; send("panel", { id: it.id.slice(6), text }); q.focus(); } return; }
  if (it.confirm && mode === "open" && pending !== it.id) { pending = it.id; render(); return; }
  pending = null;
  send("run", { id: it.id, mode });
}

q.addEventListener("input", () => {
  if (panel) { panel.view?.typed?.(q.value); return; }
  lastQuery = q.value;
  pending = null;
  send("query", { q: q.value, seq: ++seq });
});

q.addEventListener("keydown", (e) => {
  if (panel) { panelKey(e); return; }
  if (e.key === "ArrowDown") { e.preventDefault(); move(1); }
  else if (e.key === "ArrowUp") { e.preventDefault(); move(-1); }
  else if (e.key === "PageDown") { e.preventDefault(); move(5); }
  else if (e.key === "PageUp") { e.preventDefault(); move(-5); }
  else if (e.key === "Enter") { e.preventDefault(); run(e.ctrlKey ? "folder" : e.shiftKey ? "admin" : "open"); }
  else if (e.key === "Escape") {
    e.preventDefault();
    if (pending) { pending = null; render(); }
    else if (q.value) { q.value = ""; lastQuery = ""; send("query", { q: "", seq: ++seq }); }
    else send("hide");
  }
  else if (e.key.toLowerCase() === "c" && e.ctrlKey && e.shiftKey) { e.preventDefault(); run("copy"); }
  else if (e.key.toLowerCase() === "p" && e.ctrlKey && !e.shiftKey) { e.preventDefault(); togglePin(sel); }
});

$("results").addEventListener("mousemove", (e) => {
  const row = e.target.closest(".item");
  if (!row || +row.dataset.i === sel) return;
  sel = +row.dataset.i;
  pending = null;
  render();
});
function togglePin(i) {
  const it = items[i];
  if (it?.canPin) send("pin", { id: it.id });
}

$("results").addEventListener("click", (e) => {
  const pin = e.target.closest("[data-pin]");
  if (pin) { e.stopPropagation(); togglePin(+pin.dataset.pin); q.focus(); return; }
  const row = e.target.closest(".item");
  if (!row) return;
  sel = +row.dataset.i;
  run(e.ctrlKey ? "folder" : e.shiftKey ? "admin" : "open");
  q.focus();
});

// MARK: An add-on in the same window (Plugins/README.md)

let panel = null;              // { id, icon, page, placeholder, view, box }
const panels = new Map();      // page -> what stays of it while the window is hidden

/** Gives the window to an add-on, or back to the search. `text`: what was typed, for it to start with. */
async function setPanel(to, text = "") {
  if (to && panel?.page === to.page) { panel.view?.shown(); return; }
  panel = to || null;
  $("spot").classList.toggle("paneled", !!panel);
  document.querySelector(".lens").innerHTML = panel ? panel.icon : glyphs.search;
  q.placeholder = panel ? panel.placeholder : "Search apps, files and actions";
  q.setAttribute("aria-label", q.placeholder);
  $("panel").classList.toggle("hidden", !panel);
  $("panel").replaceChildren();
  if (!panel) { render(); return; }
  $("results").classList.add("hidden");
  $("foot").classList.add("hidden");
  const mine = panel, kept = panels.get(panel.page);
  if (kept) Object.assign(mine, kept);
  else {
    mine.box = document.createElement("div");
    const style = document.createElement("link");
    Object.assign(style, { rel: "stylesheet", href: `${mine.page}/panel.css` });
    try {
      const styled = new Promise((done) => { style.onload = style.onerror = done; });
      document.head.append(style);
      const [module] = await Promise.all([import(`${mine.page}/panel.js`), styled]);
      mine.view = module.default(panelGrim(mine), mine.box, q);
      panels.set(mine.page, { view: mine.view, box: mine.box });
    } catch (ex) { console.error(ex); mine.box.textContent = "This add-on couldn't be shown."; }
    if (panel !== mine) return;
  }
  $("panel").append(mine.box);
  mine.view?.shown();
  if (text) mine.view?.enter(text);
  resize();
}

function panelGrim(mine) {
  return {
    send: (name, data = {}) => send("addon", { id: mine.id, name, data }),
    esc,
    openPage: () => send("panelPage"),
    /** The line under it: a note, and the keys as [key, what it does, run]. */
    foot(note, keys) {
      if (panel?.id !== mine.id) return;
      $("foot").classList.remove("hidden");
      $("foot-note").textContent = note;
      $("keys").replaceChildren(...keys.map(([key, what, run]) => {
        const el = document.createElement(run ? "button" : "span");
        if (run) { el.type = "button"; el.onclick = () => { run(); q.focus(); }; }
        el.innerHTML = `<kbd>${esc(key)}</kbd>${esc(what)}`;
        return el;
      }));
      resize();
    },
  };
}

function panelKey(e) {
  const ctrl = e.ctrlKey && !e.shiftKey && !e.altKey;
  if (e.key === "Enter") { if (!e.isComposing) panel.view?.enter(q.value); }
  else if (e.key === "Escape") { if (q.value) q.value = ""; else send("hide"); }
  else if (e.key === "ArrowDown" || e.key === "ArrowUp") $("panel").scrollBy(0, e.key === "ArrowDown" ? 80 : -80);
  else if (e.key === "Backspace" && !q.value) { send("panel", { id: "" }); setPanel(null); lastQuery = ""; send("query", { q: "", seq: ++seq }); }
  else if (ctrl && e.key.toLowerCase() === "o") send("panelPage");
  else if (!panel.view?.key?.(e)) return;
  e.preventDefault();
}

function onMessage(m) {
  if (m.type === "show") {
    document.body.classList.toggle("black", m.theme === "black");
    document.documentElement.dataset.accent = m.accent || "violet";
    if (m.panel && m.panel.id !== panel?.id) q.value = "";
    setPanel(m.panel);
    q.select();
    q.focus();
    if (!panel) send("query", { q: q.value, seq: ++seq });
  } else if (m.type === "panel") setPanel(m.panel, m.text);
  else if (m.type === "panelSays") panel?.view?.message?.(m.message);
  else if (m.type === "pinned") {
    const it = items.find((x) => x.id === m.id);
    if (it) { it.pinned = m.on; render(); }
    send("query", { q: q.value, seq: ++seq });            // pinned items move to the top
  } else if (m.type === "hidden") {
    pending = null;
  } else if (m.type === "results") {
    if (m.seq !== seq) return;
    const keep = items[sel]?.id;
    items = m.items || [];
    noFiles = !!m.noFiles;
    const again = items.findIndex((x) => x.id === keep);
    sel = m.done == null && again >= 0 ? again : 0;
    render();
  }
}

if (wv) wv.addEventListener("message", (e) => onMessage(e.data));
else {
  // Preview in a normal browser: sample results.
  document.body.style.background = "#0a0d14";
  q.value = "vi";
  lastQuery = "vi";
  onMessage({ type: "results", seq: 0, items: [
    { id: "app:1", kind: "app", pinned: true, canPin: true, title: "Visual Studio 2026", sub: "C:\\Program Files\\Microsoft Visual Studio\\18\\Community\\Common7\\IDE\\devenv.exe", tag: "App", group: "Apps", canFolder: true, canAdmin: true, canCopy: true },
    { id: "app:2", kind: "app", canPin: true, title: "Visual Studio Code", sub: "App", tag: "App", group: "Apps", canAdmin: true },
    { id: "app:3", kind: "app", title: "VLC media player", sub: "C:\\Program Files\\VideoLAN\\VLC\\vlc.exe", tag: "App", group: "Apps", canFolder: true, canAdmin: true },
    { id: "cmd:grim.awake1", kind: "cmd", title: "Keep the PC awake for 1 hour", sub: "Grim › Keep awake", glyph: "awake", tag: "Grim", group: "Actions" },
    { id: "file:1", kind: "file", title: "Vision board.pdf", sub: "~\\Documents · 12 Dec 2026 · 2.4 MB", glyph: "file", tag: "PDF", group: "Files", canFolder: true, canCopy: true },
    { id: "file:2", kind: "folder", title: "Videos", sub: "~", glyph: "folder", tag: "Folder", group: "Files", canFolder: true, canCopy: true },
    { id: "web:vi", kind: "web", title: "Search the web for “vi”", sub: "Google", glyph: "search", tag: "Web", group: "Web" },
  ] });
}
