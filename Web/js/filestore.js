// Files › Storage: what fills the drives, what grew, and what could go. Nothing is ticked beforehand, and everything goes to the Recycle Bin.
"use strict";

const fls = { data: null, drive: null, path: null, map: null, list: false, ticked: new Set(), all: new Set(), open: {} };

function renderFileStorage(m) {
  fls.data = m;
  if (!m.drives.some((d) => d.root === fls.drive)) { fls.drive = m.drives[0]?.root || null; fls.path = fls.drive; }
  const there = new Set(flsLists().flatMap((l) => l.files.map((f) => f.id)));
  fls.ticked = new Set([...fls.ticked].filter((id) => there.has(id)));
  renderFlStore();
  flsAskMap();
}
function renderFileLook(m) { if (fls.data) { fls.data.looking = m; renderFlsLook(); } }
const flsDrive = () => fls.data?.drives.find((d) => d.root === fls.drive);
function flsAskMap() { if (flsDrive()?.scanned) send("flMap", { drive: fls.drive, path: fls.path }); else { fls.map = null; renderFlMap(); } }
function renderFileMap(m) { if (m.drive !== fls.drive || m.path !== fls.path) return; if (!m.here && m.path !== m.drive) { fls.path = m.drive; flsAskMap(); return; } fls.map = m; renderFlMap(); }

function renderFlStore() {
  const s = fls.data;
  if (!s) return;
  $("fls-drives").innerHTML = s.drives.map((d) => {
    const used = 1 - d.free / d.total;
    return `<div class="card fls-drive${d.root === fls.drive ? " on" : ""}" data-drive="${esc(d.root)}" role="button" tabindex="0" aria-pressed="${d.root === fls.drive}"><div><b>${esc(d.label)} (${esc(d.name)})</b><span>${size2(d.free)} free of ${size2(d.total)}</span></div>
      <div class="bar"><i class="${used > 0.95 ? "hot" : used > 0.85 ? "warn" : ""}" data-w="${(used * 100).toFixed(1)}"></i></div>${flsLine(d)}
      <div class="fls-foot"><span>${d.scanned ? `Looked through ${flDate(d.scanned).replace(/^T|^Y/, (x) => x.toLowerCase())}` : "Not looked through yet"}</span><button class="btn small" data-scan="${esc(d.root)}">${d.scanned ? "Look again" : "See what fills it"}</button></div></div>`;
  }).join("");
  document.querySelectorAll("#fls-drives [data-w]").forEach((i) => { i.style.width = `${i.dataset.w}%`; });
  const d = flsDrive();
  $("fls-grew-box").classList.toggle("hidden", !d?.since);
  $("fls-grew-title").textContent = d?.since ? `Grew since ${new Date(d.since).toLocaleDateString("en-GB", { day: "numeric", month: "long" })}` : "";
  $("fls-grew").innerHTML = (d?.grew || []).map((g) => `<button class="row fls-grow" data-go="${esc(g.path)}"><span class="fl-text"><span class="row-title" dir="auto">${esc(g.path)}</span><span class="row-sub">Now ${size2(g.size)}</span></span><b>+${size2(g.by)}</b></button>`).join("") || '<div class="clip-empty">No folder grew by 100 MB or more.</div>';
  renderFlsLists();
  renderFlsLook();
}

/** Free space over time: one line, the days it was noted. Pointing at it says the day. */
function flsLine(d) {
  const h = d.history;
  if (h.length < 3) return "";
  const day = (x) => new Date(x + "T12:00").getTime(), t0 = day(h[0].day), t1 = day(h[h.length - 1].day), low = Math.min(...h.map((x) => x.free)), high = Math.max(...h.map((x) => x.free)), span = Math.max(high - low, d.total * 0.02);
  const at = (x) => [((day(x.day) - t0) / (t1 - t0 || 1)) * 300, 32 - ((x.free - low) / span) * 28];
  return `<svg class="fls-line" viewBox="0 -2 300 38" preserveAspectRatio="none" role="img" aria-label="Free space from ${size2(h[0].free)} to ${size2(h[h.length - 1].free)} since ${h[0].day}"><polyline points="${h.map((x) => at(x).map((n) => n.toFixed(1)).join(",")).join(" ")}"/></svg>
    <div class="fls-line-text" data-line="${esc(d.root)}">Free since ${esc(new Date(t0).toLocaleDateString("en-GB", { day: "numeric", month: "short" }))}: ${h[h.length - 1].free >= h[0].free ? "+" : "−"}${size2(Math.abs(h[h.length - 1].free - h[0].free))}</div>`;
}
$("fls-drives").addEventListener("pointermove", (e) => {
  const svg = e.target.closest(".fls-line"), card = e.target.closest(".fls-drive");
  if (!svg) return;
  const h = fls.data.drives.find((d) => d.root === card.dataset.drive).history, r = svg.getBoundingClientRect(), day = (x) => new Date(x.day + "T12:00").getTime(), t = day(h[0]) + ((e.clientX - r.left) / r.width) * (day(h[h.length - 1]) - day(h[0]));
  const near = h.reduce((a, b) => (Math.abs(day(b) - t) < Math.abs(day(a) - t) ? b : a));
  card.querySelector(".fls-line-text").textContent = `${new Date(day(near)).toLocaleDateString("en-GB", { day: "numeric", month: "short", year: "numeric" })}: ${size2(near.free)} free`;
});

function renderFlsLook() {
  const l = fls.data?.looking;
  $("fls-look").classList.toggle("hidden", !l);
  document.querySelectorAll("#fls-drives [data-scan], #fls-find").forEach((b) => { b.disabled = !!l; });
  if (!l) return;
  const part = l.total ? Math.min(1, l.done / l.total) : 0;
  $("fls-look-text").textContent = l.what === "duplicates" ? `Comparing files… ${size2(l.done)} of ${size2(l.total)}` : `Looking through ${l.what} ${l.files.toLocaleString("en")} files, ${size2(l.done)}`;
  $("fls-look-bar").style.width = `${(part * 100).toFixed(1)}%`;
}
$("fls-look-stop").onclick = () => send("flStopLook");
$("fls-drives").addEventListener("click", (e) => {
  const scan = e.target.closest("[data-scan]")?.dataset.scan, root = e.target.closest("[data-drive]")?.dataset.drive;
  if (!root) return;
  fls.drive = fls.path = root;
  if (scan) send("flScan", { drive: scan });
  renderFlStore();
  flsAskMap();
});
$("fls-drives").addEventListener("keydown", (e) => { if (e.key === "Enter" && e.target.matches("[data-drive]")) e.target.click(); });

// MARK: Map

/** Blocks as square as possible whose areas are the sizes (Bruls, Huizing and van Wijk, "Squarified treemaps"). */
function flSquares(items, w, h) {
  const all = items.reduce((a, i) => a + i.size, 0), out = [];
  let x = 0, y = 0, left = items.map((i) => ({ i, a: (i.size / all) * w * h }));
  const worst = (row, sum, side) => Math.max(...row.map((r) => Math.max((side * side * r.a) / (sum * sum), (sum * sum) / (side * side * r.a))));
  while (left.length) {
    const side = Math.min(w - x, h - y), row = [left[0]];
    let sum = left[0].a;
    for (let n = 1; n < left.length && worst([...row, left[n]], sum + left[n].a, side) <= worst(row, sum, side); n++) { row.push(left[n]); sum += left[n].a; }
    const thick = sum / side || 0, wide = w - x >= h - y;
    let at = 0;
    for (const r of row) { const long = r.a / (thick || 1); out.push({ ...r.i, x: wide ? x : x + at, y: wide ? y + at : y, w: wide ? thick : long, h: wide ? long : thick }); at += long; }
    if (wide) x += thick; else y += thick;
    left = left.slice(row.length);
  }
  return out;
}
function renderFlMap() {
  const m = fls.map, box = $("fls-map");
  $("fls-map-box").classList.toggle("hidden", !m?.here);
  if (!m?.here) return;
  const parts = m.path.slice(m.drive.length).split("\\").filter(Boolean), up = (n) => m.drive + parts.slice(0, n).join("\\");
  $("fls-path").innerHTML = [m.drive, ...parts].map((p, i) => `<button data-map="${esc(up(i))}"><bdi>${esc(i ? p : p.replace("\\", ""))}</bdi></button>`).join(flChev);
  $("fls-map-sub").textContent = `${size2(m.size)} in ${flCount(m.count)}${flsDrive()?.closed && m.path === m.drive ? `. Windows doesn’t show the size of ${flCount(flsDrive().closed, "folder")}.` : ""}${flsDrive() && m.path === m.drive && m.size > flsDrive().total - flsDrive().free ? " This can be more than what is used, because Windows keeps some files compressed or under two names." : ""}`;
  $("fls-as-list").textContent = fls.list ? "Show as blocks" : "Show as a list";
  const items = [...m.items, ...(m.restSize > 0 ? [{ name: `${flCount(Math.max(0, m.restFiles), "smaller file")}`, size: m.restSize, rest: true }] : [])];
  box.className = fls.list ? "fls-table" : "fls-map";
  if (fls.list) { box.style.height = ""; box.innerHTML = items.map((i, n) => `<button class="row" data-n="${n}"${i.rest ? " disabled" : ""}>${i.dir ? groupIcon("folder") : flSvg(i.kind || "other")}<bdi>${esc(i.name)}</bdi><span>${((i.size / m.size) * 100).toFixed(1)}%</span><b>${size2(i.size)}</b></button>`).join(""); }
  else {
    const w = box.clientWidth || 800, h = 340;
    box.style.height = `${h}px`;
    const blocks = flSquares(items.map((i, n) => ({ ...i, n })), w, h).filter((b) => b.w > 5 && b.h > 5);
    box.innerHTML = blocks.map((b) => `<button class="fls-block${b.dir ? " dir" : ""}" data-n="${b.n}" title="${esc(b.name)}, ${size2(b.size)}"${b.rest ? " disabled" : ""}>${b.w > 58 && b.h > 46 ? `<bdi>${esc(b.name)}</bdi><span>${size2(b.size)}</span>` : ""}</button>`).join("");
    blocks.forEach((b, i) => Object.assign(box.children[i].style, { left: `${b.x}px`, top: `${b.y}px`, width: `${b.w - 2}px`, height: `${b.h - 2}px` }));
  }
}
$("fls-map").addEventListener("click", (e) => {
  const el = e.target.closest("[data-n]"), i = fls.map?.items[el?.dataset.n];
  if (!i) return;
  if (i.dir) flsMap(i.path);
  else flMenuAt(el, [{ text: "Go to its folder", run: () => flGo(flParent(i.path)) }, { text: "Show in Explorer", run: () => send("flShow", { ids: [i.id] }) }]);
});
$("fls-map").addEventListener("contextmenu", (e) => {
  const i = fls.map?.items[e.target.closest("[data-n]")?.dataset.n];
  if (!i) return;
  e.preventDefault();
  flMenu(e.clientX, e.clientY, [{ text: "Open this folder in Files", run: () => flGo(i.dir ? i.path : flParent(i.path)) }, { text: "Show in Explorer", run: () => send("flShow", { ids: [i.id] }) }]);
});
function flsMap(path) { fls.path = path; send("flMap", { drive: fls.drive, path }); }
$("fls-path").addEventListener("click", (e) => { const p = e.target.closest("[data-map]")?.dataset.map; if (p) flsMap(p); });
$("fls-as-list").onclick = () => { fls.list = !fls.list; renderFlMap(); };
new ResizeObserver(() => { if (flShown === "storage" && !fls.list) renderFlMap(); }).observe($("fls-map-box"));

// MARK: What could go

/** The lists files can be ticked in. */
function flsLists() {
  const s = fls.data;
  if (!s) return [];
  const d = flsDrive();
  return [
    { id: "duplicates", files: (s.duplicates || []).flatMap((g) => g.copies), groups: s.duplicates },
    { id: "installers", title: "Old installers", text: "Setup programs that have been in Downloads or on the desktop for over a month.", files: s.installers, none: "There are none." },
    { id: "old", title: "Large and unchanged for a year", text: "Files over 500 MB that nothing changed in for a year. You may still use them, so look before you tick.", files: s.old, none: "There are none." },
    { id: "largest", title: `Largest files on ${d?.name || "this drive"}`, text: "", files: d?.largest || [], none: "Look through the drive first." },
  ];
}
function flsRow(f) {
  return `<label class="row fls-row${f.locked ? " locked" : ""}"><input type="checkbox" data-tick="${f.id}" ${fls.ticked.has(f.id) ? "checked" : ""}${f.locked ? " disabled" : ""}><span class="fl-text"><span class="row-title" dir="auto" title="${esc(f.name)}">${esc(f.name)}</span><span class="row-sub">${esc([f.locked || flWhere(f.folder), f.date && !f.locked ? flDate(f.date) : ""].filter(Boolean).join(" · "))}</span></span><b>${size2(f.size)}</b><button class="btn small" data-show="${f.id}" title="Show in Explorer" aria-label="Show ${esc(f.name)} in Explorer">${icons.folder}</button></label>`;
}
function renderFlsLists() {
  const s = fls.data, [dup, ...rest] = flsLists(), most = (id, n) => (fls.open[id] ? Infinity : n);
  $("fls-dup-sub").textContent = !s.duplicates ? "Finds files with exactly the same contents in the folders of Files. It reads them completely, so it can take a while." : s.duplicateGroups ? `${flCount(s.duplicateGroups, "file")} ${s.duplicateGroups === 1 ? "is" : "are"} there more than once. The extra copies take ${size2(s.duplicateExtra)}.` : "There are no duplicates of 1 MB or more.";
  $("fls-find").textContent = s.duplicates ? "Look again" : "Look for duplicates";
  $("fls-tick").classList.toggle("hidden", !s.duplicateGroups);
  $("fls-dup").innerHTML = (dup.groups || []).slice(0, most("duplicates", 8)).map((g) => `<div class="card list fls-group">${g.copies.map(flsRow).join("")}</div>`).join("") + ((dup.groups || []).length > most("duplicates", 8) ? `<button class="link" data-all="duplicates">Show all ${dup.groups.length}</button>` : "");
  $("fls-lists").innerHTML = rest.map((l) => `<div class="section-label">${esc(l.title)}</div>${l.text ? `<p class="fls-text">${esc(l.text)}</p>` : ""}<div class="card list">${l.files.slice(0, most(l.id, 6)).map(flsRow).join("") || `<div class="clip-empty">${esc(l.none)}</div>`}</div>${l.files.length > most(l.id, 6) ? `<button class="link" data-all="${l.id}">Show all ${l.files.length}</button>` : ""}`).join("");
  const sum = [["duplicateExtra", "extra copies"], ["installers", "old installers"]].map(([k, name]) => [k === "installers" ? s.installers.reduce((a, f) => a + f.size, 0) : s[k] || 0, name]).filter(([n]) => n > 0);
  $("fls-sub").textContent = sum.length ? `About ${size2(sum.reduce((a, [n]) => a + n, 0))} could be freed: ${sum.map(([n, name]) => `${size2(n)} of ${name}`).join(" and ")}.` : "What fills your drives, and what could go.";
  flsCount();
}
function flsCount() {
  const files = new Map(flsLists().flatMap((l) => l.files).map((f) => [f.id, f])), on = [...fls.ticked].map((id) => files.get(id)).filter(Boolean);
  $("fls-bar").classList.toggle("hidden", !on.length);
  $("fls-chosen").textContent = `${flCount(on.length)}, ${size2(on.reduce((a, f) => a + f.size, 0))}`;
}
$("fl-storage").addEventListener("change", (e) => {
  const id = Number(e.target.dataset.tick);
  if (!id) return;
  if (e.target.checked) fls.ticked.add(id); else fls.ticked.delete(id);
  document.querySelectorAll(`#fl-storage [data-tick="${id}"]`).forEach((c) => { c.checked = e.target.checked; });          // the same file in two lists
  flsCount();
});
$("fl-storage").addEventListener("click", (e) => {
  const show = e.target.closest("[data-show]"), all = e.target.closest("[data-all]")?.dataset.all, go = e.target.closest(".fls-grow")?.dataset.go;
  if (show) { e.preventDefault(); send("flShow", { ids: [Number(show.dataset.show)] }); }
  else if (all) { fls.open[all] = true; renderFlsLists(); }
  else if (go) flGo(go);
});
$("fls-find").onclick = () => send("flDuplicates");
/** Of every group the oldest stays; files that can't be deleted are left alone. */
$("fls-tick").onclick = () => { (fls.data.duplicates || []).forEach((g) => { const keep = g.copies.find((c) => c.locked) || g.copies[0]; g.copies.forEach((c) => { if (c !== keep && !c.locked) fls.ticked.add(c.id); }); }); renderFlsLists(); };
$("fls-none").onclick = () => { fls.ticked.clear(); renderFlsLists(); };
$("fls-go").onclick = () => { flJob("bin", [...fls.ticked], { extra: true }); fls.ticked.clear(); renderFlsLists(); };
$("fls-maint").onclick = () => goTo("maint");
