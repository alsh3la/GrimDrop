// Changing files in the Files page: new folder, rename, cut, copy, paste, move, delete, .zip, dragging, two folders beside each other,
// what is running, and the list of changes with Undo. Grim does the work (FileOps.cs); nothing is overwritten or deleted for good.
"use strict";

const FL_DID = { move: ["Moving", "Moved"], copy: ["Copying", "Copied"], bin: ["Deleting", "Moved to the Recycle Bin:"], rename: ["Renaming", "Renamed"], make: ["Making", "Made"], zip: ["Packing", "Packed"], unzip: ["Unpacking", "Unpacked"], sort: ["Sorting", "Sorted"], undo: ["Undoing", "Undone:"] };
const flTo = (where) => (where ? ` to ${flWhere(where)}` : "");
const flSorted = (where) => (fl?.places?.some((p) => p.id === "downloads" && p.path.toLowerCase() === where.toLowerCase()) ? " in Downloads" : flTo(where));      // to more than one folder
const flSaid = (j) => `${(FL_DID[j.do] || FL_DID.move)[1]} ${j.what}${["move", "copy"].includes(j.do) ? flTo(j.where) : j.do === "sort" ? flSorted(j.where) : j.do === "zip" || j.do === "unzip" ? ` in ${flWhere(j.where)}` : ""}`;
const flJob = (what, ids, more = {}) => { if (ids.length || what === "make") send("flJob", { do: what, ids, ...more }); };

// MARK: What is running

const flj = { now: null, done: null };
function renderFileJob(m) { flj.now = m.now; if (m.now) flj.done = null; renderFlJob(); }
function renderFileJobDone(m) {
  clearTimeout(flj.t);
  flj.done = m;
  // What went wrong stays until it's closed.
  if (!m.problems.length) flj.t = setTimeout(() => { if (flj.done === m) { flj.done = null; renderFlJob(); } }, 9000);
  renderFlJob();
  if (flShown === "changes") send("flHistory");
}
function renderFlJob() {
  const box = $("fl-job"), j = flj.now, d = flj.done;
  box.classList.toggle("hidden", !j && !d);
  if (j) {
    const part = j.total ? Math.min(1, j.done / j.total) : 0;
    $("flj-title").textContent = `${j.paused ? "Paused: " : ""}${(FL_DID[j.do] || FL_DID.move)[0]} ${j.what}${["move", "copy"].includes(j.do) ? flTo(j.where) : ""}`;
    $("flj-sub").textContent = [j.total ? `${size2(j.done)} of ${size2(j.total)}` : j.name, j.waiting ? `${j.waiting} more waiting` : ""].filter(Boolean).join(" · ") || "\u00a0";
    $("flj-bar").style.width = `${(part * 100).toFixed(1)}%`;
    $("flj-pause").textContent = j.paused ? "Go on" : "Pause";
  } else if (d) {
    const some = d.job.failed || d.problems.length;
    $("flj-title").textContent = d.job.state === "stopped" ? `Stopped. ${d.job.done ? "What was done stays." : "Nothing was changed."}` : d.job.done ? flSaid(d.job) : "That didn’t work.";
    $("flj-sub").textContent = some ? "" : "\u00a0";
  }
  $("flj-problems").innerHTML = !j && d ? d.problems.map((p) => `<li dir="auto">${esc(p)}</li>`).join("") + (d.more ? `<li>And ${d.more} more.</li>` : "") : "";
  $("flj-sub").classList.toggle("hidden", !j);
  $("flj-track").classList.toggle("hidden", !j?.total);
  ["flj-pause", "flj-stop"].forEach((id) => $(id).classList.toggle("hidden", !j));
  $("flj-undo").classList.toggle("hidden", !!j || !d?.job.canUndo);
  $("flj-close").classList.toggle("hidden", !!j);
}
$("flj-pause").onclick = () => send("flPause", { on: !flj.now?.paused });
$("flj-stop").onclick = () => send("flStop");
$("flj-undo").onclick = () => { send("flUndo", { id: flj.done.job.id }); flj.done = null; renderFlJob(); };
$("flj-close").onclick = () => { flj.done = null; renderFlJob(); };

/** Names that are taken: asks once for all of them, then sends the same thing again with the answer. */
function renderFileClash(m) {
  const one = m.count === 1;
  $("flx-title").textContent = one ? `“${m.names[0]}” is already there` : `${m.count} names are already there`;
  $("flx-names").textContent = one ? "" : m.names.join(", ") + (m.count > m.names.length ? "…" : "");
  $("flx-names").classList.toggle("hidden", one);
  const back = document.activeElement, box = $("fl-clash");
  const end = (clash) => { box.classList.add("hidden"); box.onkeydown = null; back?.focus?.(); if (clash) send(m.again.cmd, { ...m.again.msg, clash }); };
  box.querySelectorAll("[data-clash]").forEach((b) => { b.onclick = () => end(b.dataset.clash); });
  $("flx-no").onclick = () => end(null);
  box.onkeydown = (e) => { if (e.key === "Escape") { e.stopPropagation(); end(null); } };
  box.classList.remove("hidden");
  box.querySelector('[data-clash="keep"]').focus();
}

// MARK: Changes

function renderFileHistory(m) {
  $("fl-history").innerHTML = m.jobs.map((j) => {
    const state = { interrupted: "Cut off in the middle when Grim closed", stopped: "Stopped", undone: "Undone", partly: `${flCount(j.failed, "item")} stayed as they were`.replace("1 item stayed as they were", "1 item stayed as it was") }[j.state] || "";
    return `<div class="row"><div class="fl-text"><div class="row-title" dir="auto">${esc(flSaid(j))}</div><div class="row-sub">${esc([flDate(j.at), state].filter(Boolean).join(" · "))}</div></div>
      ${j.canUndo ? `<button class="btn small" data-undo="${j.id}">Undo</button>` : ""}</div>`;
  }).join("");
  $("fl-history-none").classList.toggle("hidden", m.jobs.length > 0);
}
$("fl-history").addEventListener("click", (e) => { const id = e.target.dataset.undo; if (id) send("flUndo", { id: Number(id) }); });

// MARK: Names

async function flRename() {
  const rows = flChosenRows();
  if (rows.length !== flList.chosen.size) { toast("Some of the selected files aren’t loaded yet. Select fewer of them."); return; }
  if (rows.length > 1) { flnOpen(rows); return; }
  const f = rows[0], dot = f.dir ? -1 : f.name.lastIndexOf(".");
  const t = await flAsk({ title: "Rename", value: f.name, action: "Rename", select: dot > 0 ? dot : 0, check: flNameProblem });
  if (t && t.name !== f.name) flJob("rename", [f.id], { names: [t.name] });
}
/** The same rules as FileOps.NameProblem, to say it while typing. */
function flNameProblem(name) {
  if (/[\\/:*?"<>|\u0000-\u001f]/.test(name)) return "A name can’t have any of these: \\ / : * ? \" < > |";
  if (/[. ]$/.test(name)) return "A name can’t end with a dot or a space.";
  return /^(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)/i.test(name) ? `Windows keeps the name “${name}” for itself.` : "";
}
async function flNewFolder() {
  if (!flIsDir()) return;
  const t = await flAsk({ title: "New folder", value: "New folder", action: "Make folder", check: flNameProblem });
  if (t) { flList.newName = t.name; send("flJob", { do: "make", ids: [], to: flList.folder, names: [t.name] }); }
}

// Several names at once, with a list of what comes out.
const fln = { rows: [], names: [] };
function flnOpen(rows) {
  Object.assign(fln, { rows, back: document.activeElement });
  $("flm-title").textContent = `Rename ${rows.length.toLocaleString("en")} items`;
  ["flm-find", "flm-with", "flm-before", "flm-after", "flm-base"].forEach((id) => { $(id).value = ""; });
  $("flm-from").value = "1";
  $("fl-many").classList.remove("hidden");
  flnDraw();
  $("flm-how").focus();
}
function flnDraw() {
  const how = $("flm-how").value;
  document.querySelectorAll("#fl-many [data-how]").forEach((b) => b.classList.toggle("hidden", b.dataset.how !== how));
  const from = Math.max(0, parseInt($("flm-from").value, 10) || 0), wide = String(from + fln.rows.length - 1).length, find = $("flm-find").value, base = $("flm-base").value.trim();
  fln.names = fln.rows.map((f, i) => {
    const dot = f.dir ? -1 : f.name.lastIndexOf("."), stem = dot > 0 ? f.name.slice(0, dot) : f.name, ext = dot > 0 ? f.name.slice(dot) : "";
    if (how === "replace") return (find ? stem.replaceAll(find, $("flm-with").value) : stem) + ext;
    if (how === "add") return $("flm-before").value + stem + $("flm-after").value + ext;
    return base ? `${base} ${String(from + i).padStart(wide, "0")}${ext}` : f.name;
  });
  const where = (i) => `${fln.rows[i].folder}\\${fln.names[i]}`.toLowerCase(), seen = new Map();
  fln.names.forEach((_, i) => seen.set(where(i), (seen.get(where(i)) || 0) + 1));
  const wrong = fln.names.map((n, i) => (!n.trim() ? "No name is left" : flNameProblem(n) || (seen.get(where(i)) > 1 ? "Twice the same name" : "")));
  $("flm-list").innerHTML = fln.rows.slice(0, 200).map((f, i) => `<div class="flm-row${wrong[i] ? " bad" : f.name === fln.names[i] ? " same" : ""}"><bdi title="${esc(f.name)}">${esc(f.name)}</bdi>${flChev}<bdi title="${esc(fln.names[i])}">${esc(wrong[i] || fln.names[i])}</bdi></div>`).join("");
  const changed = fln.names.filter((n, i) => n !== fln.rows[i].name).length, bad = wrong.filter(Boolean).length;
  $("flm-count").textContent = bad ? `${flCount(bad, "name")} can’t be used.` : changed ? `${flCount(changed, "name")} will change.` : "";
  $("flm-yes").disabled = !changed || !!bad;
}
$("fl-many").addEventListener("input", flnDraw);
const flnClose = () => { $("fl-many").classList.add("hidden"); fln.back?.focus?.(); };
$("flm-no").onclick = flnClose;
$("flm-yes").onclick = () => { flJob("rename", fln.rows.map((f) => f.id), { names: fln.names }); flnClose(); };
$("fl-many").addEventListener("keydown", (e) => { if (e.key === "Escape") { e.stopPropagation(); flnClose(); } });
$("fl-many").addEventListener("mousedown", (e) => { if (e.target.id === "fl-many") flnClose(); });

// MARK: Menu and keys

const flPaste = () => { if (flIsDir()) send("flPaste", { to: flList.folder }); else toast("Open a folder to paste into it."); };
const flDelete = () => flJob("bin", [...flList.chosen]);
async function flZip() {
  const ids = [...flList.chosen], one = flOne(), first = flChosenRows()[0];
  if (!first) return;
  const name = one ? one.name.replace(/(?<=.)\.[^.]+$/, "") : first.folder.split("\\").filter(Boolean).pop().replace(":", "");
  const t = await flAsk({ title: "Make a .zip", text: `It is put in ${flWhere(first.folder)}.`, value: `${name}.zip`, action: "Make it", select: name.length, check: flNameProblem });
  if (t) flJob("zip", ids, { to: first.folder, names: [/\.zip$/i.test(t.name) ? t.name : t.name + ".zip"] });
}
flMenuParts.push(({ n, rows, one, dir }) => {
  const items = [];
  if (n) {
    items.push(null, { text: "Cut", key: "Ctrl+X", run: () => flDo("flClip", { cut: true }) }, { text: "Copy", key: "Ctrl+C", run: () => flDo("flClip", { cut: false }) },
      { text: "Move to…", run: () => flJob("move", [...flList.chosen]) }, { text: "Copy to…", run: () => flJob("copy", [...flList.chosen]) }, { text: n > 1 ? "Rename them…" : "Rename…", key: "F2", run: flRename },
      { text: "Make a .zip…", run: flZip });
    if (one && /\.zip$/i.test(one.name) && !one.dir) items.push({ text: "Unpack here", run: () => flJob("unzip", [one.id], { to: one.folder }) });
    items.push({ text: "Delete", key: "Del", danger: true, run: flDelete });
  }
  if (dir) items.push(null, { text: "New folder…", key: "Ctrl+Shift+N", run: flNewFolder }, { text: "Paste", key: "Ctrl+V", run: flPaste }, { text: fl2.on ? "Close the second folder" : "Open a second folder", run: () => fl2Show(!fl2.on) });
  return items;
});
$("fl-scroll").addEventListener("keydown", (e) => {
  const key = e.key.toLowerCase(), some = flList.chosen.size > 0;
  const does = e.key === "F2" && some ? flRename : e.key === "Delete" && some ? flDelete : !e.ctrlKey || e.altKey ? null
    : e.shiftKey ? (key === "n" ? flNewFolder : null) : { c: some && (() => flDo("flClip", { cut: false })), x: some && (() => flDo("flClip", { cut: true })), v: flPaste }[key];
  if (does) { e.preventDefault(); does(); }
});
document.addEventListener("keydown", (e) => {
  if (e.ctrlKey && !e.shiftKey && !e.altKey && e.key.toLowerCase() === "z" && !$("page-files").classList.contains("hidden") && !e.target.closest("input, textarea, .scrim")) { e.preventDefault(); send("flUndo"); }
});

// MARK: A second folder

// Its lists come back with tokens from here up, so they aren't taken for the first one's.
const FL2_TOKEN = 1e6;
const fl2 = { on: false, folder: "", rows: [], count: 0, token: FL2_TOKEN, chosen: new Set(), at: 0 };
function fl2Show(on) {
  fl2.on = on;
  if (on) fl2Go(flStore("fl-second") || flList.folder);
  renderFlSide();
}
function fl2Go(folder) {
  Object.assign(fl2, { folder, rows: [], count: 0, error: null, chosen: new Set(), at: 0 });
  flStore("fl-second", folder);
  $("fl2-scroll").scrollTop = 0;
  fl2Ask(0, true);
  renderFl2();
}
function fl2Ask(offset, fresh) {
  if (fresh) fl2.token++;
  else if (fl2.asked === offset) return;
  fl2.asked = offset;
  send("flList", { token: fl2.token, view: "beside", text: "", folder: fl2.folder, sort: "name", desc: false, group: "", hidden: flHidden, offset });
}
function renderFl2List(m) {
  if (m.token !== fl2.token) return;
  fl2.rows = m.offset ? fl2.rows.slice(0, m.offset).concat(m.rows) : m.rows;
  Object.assign(fl2, { count: m.count, error: m.error });
  fl2.chosen = new Set([...fl2.chosen].filter((id) => fl2.rows.some((f) => f.id === id)));
  renderFl2();
}
function renderFileBeside() { if (fl2.on) fl2Ask(0, true); }
function renderFl2() {
  const mine = fl2.chosen.size, theirs = flList.chosen.size;
  $("fl2-name").textContent = fl2.folder.split("\\").filter(Boolean).pop() || fl2.folder;
  $("fl2-name").title = fl2.folder;
  $("fl2-up").disabled = !flParent(fl2.folder);
  $("fl2-rows").innerHTML = fl2.rows.map((f, i) => `<div class="fl2-row${fl2.chosen.has(f.id) ? " sel" : ""}${f.hidden ? " faint" : ""}" data-i="${i}" role="option" aria-selected="${fl2.chosen.has(f.id)}">${f.dir ? groupIcon("folder") : flSvg(f.kind)}<bdi title="${esc(f.name)}">${esc(f.name)}</bdi><span>${f.dir ? "" : size2(f.size)}</span></div>`).join("")
    || `<div class="clip-empty">${esc(fl2.error || "This folder is empty.")}</div>`;
  $("fl2-move").textContent = mine ? "Move to the left" : "Move here";
  $("fl2-copy").textContent = mine ? "Copy to the left" : "Copy here";
  $("fl2-move").disabled = $("fl2-copy").disabled = !mine && !theirs;
}
function fl2Do(what) { if (fl2.chosen.size) flJob(what, [...fl2.chosen], { to: flList.folder }); else flJob(what, [...flList.chosen], { to: fl2.folder }); }
$("fl2-move").onclick = () => fl2Do("move");
$("fl2-copy").onclick = () => fl2Do("copy");
$("fl2-up").onclick = () => fl2Go(flParent(fl2.folder));
$("fl2-close").onclick = () => fl2Show(false);
$("fl2-swap").onclick = () => { const mine = flList.folder; flGo(fl2.folder); fl2Go(mine); };
$("fl2-scroll").addEventListener("scroll", () => { const b = $("fl2-scroll"); if (fl2.rows.length < fl2.count && b.scrollTop + b.clientHeight > b.scrollHeight - 400) fl2Ask(fl2.rows.length); });
$("fl2-rows").addEventListener("click", (e) => {
  const i = Number(e.target.closest(".fl2-row")?.dataset.i ?? -1), f = fl2.rows[i];
  if (!f) return;
  if (e.shiftKey) { if (!e.ctrlKey) fl2.chosen.clear(); for (let n = Math.min(i, fl2.at); n <= Math.max(i, fl2.at); n++) fl2.chosen.add(fl2.rows[n].id); }
  else { const had = fl2.chosen.has(f.id); if (!e.ctrlKey) fl2.chosen.clear(); if (had && e.ctrlKey) fl2.chosen.delete(f.id); else fl2.chosen.add(f.id); fl2.at = i; }
  renderFl2();
});
$("fl2-rows").addEventListener("dblclick", (e) => { const f = fl2.rows[e.target.closest(".fl2-row")?.dataset.i]; if (f?.dir) fl2Go(flJoin(f)); else if (f) send("flOpen", { ids: [f.id] }); });

// MARK: Dragging inside Grim

// Pointer events, not HTML drag and drop: that one is for files dropped on Grim, which are sent.
const flDrag = { ids: null };
function flDragOver(x, y) {
  const el = document.elementFromPoint(x, y), row = el?.closest(".fl-row, .fl2-row");
  const f = row && (row.classList.contains("fl2-row") ? fl2.rows[row.dataset.i] : flList.rows.get(Number(row.dataset.i)));
  if (f?.dir && !flDrag.ids.includes(f.id)) return { el: row, path: flJoin(f) };
  const go = el?.closest("#fl-side [data-go], #fl-path [data-go]");
  if (go) return { el: go, path: go.dataset.go };
  if (el?.closest("#fl-second")) return { el: $("fl-second"), path: fl2.folder };
  return flIsDir() && el?.closest(".fl-body > .fl-card") ? { el: $("fl-scroll"), path: flList.folder } : null;
}
function flDragStart(e, f, chosen, choose) {
  if (e.button || !f || e.shiftKey || e.pointerType === "touch") return;
  const from = [e.clientX, e.clientY], ghost = $("fl-ghost");
  let spot = null;
  const move = (m) => {
    if (!flDrag.ids) {
      if (Math.hypot(m.clientX - from[0], m.clientY - from[1]) < 7) return;
      if (!chosen().has(f.id)) choose();
      flDrag.ids = [...chosen()];
      flDrag.root = f.folder.slice(0, 2).toLowerCase();
      ghost.classList.remove("hidden");
    }
    spot?.el.classList.remove("fl-into");
    spot = flDragOver(m.clientX, m.clientY);
    if (spot && spot.path.replace(/\\$/, "").toLowerCase() === f.folder.replace(/\\$/, "").toLowerCase()) spot = null;            // it is there already
    spot?.el.classList.add("fl-into");
    // Like Explorer: moves on the same drive and copies to another; Ctrl always copies, Shift always moves.
    flDrag.what = m.ctrlKey ? "copy" : m.shiftKey || spot?.path.slice(0, 2).toLowerCase() === flDrag.root ? "move" : "copy";
    ghost.textContent = `${flDrag.ids.length > 1 ? `${flDrag.ids.length} items` : f.name}${spot ? `: ${flDrag.what} to ${flWhere(spot.path)}` : ""}`;
    ghost.style.left = `${m.clientX + 14}px`;
    ghost.style.top = `${m.clientY + 10}px`;
  };
  const end = (drop) => {
    window.removeEventListener("pointermove", move);
    window.removeEventListener("pointerup", up);
    window.removeEventListener("keydown", key, true);
    window.removeEventListener("blur", cancel);
    spot?.el.classList.remove("fl-into");
    ghost.classList.add("hidden");
    const ids = flDrag.ids;
    flDrag.ids = null;
    if (!ids) return;
    // The click that ends a drag isn't a click on a row.
    const eat = (c) => { c.stopPropagation(); };
    window.addEventListener("click", eat, { capture: true, once: true });
    setTimeout(() => window.removeEventListener("click", eat, true), 0);
    if (drop && spot) flJob(flDrag.what, ids, { to: spot.path });
  };
  const up = () => end(true), cancel = () => end(false);
  const key = (k) => { if (k.key === "Escape" && flDrag.ids) { k.preventDefault(); k.stopPropagation(); end(false); } };
  window.addEventListener("pointermove", move);
  window.addEventListener("pointerup", up);
  window.addEventListener("keydown", key, true);
  window.addEventListener("blur", cancel);
}
$("fl-rows").addEventListener("pointerdown", (e) => { const i = Number(e.target.closest(".fl-row")?.dataset.i ?? -1); flDragStart(e, flList.rows.get(i), () => flList.chosen, () => flChoose(i)); });
$("fl2-rows").addEventListener("pointerdown", (e) => { const i = Number(e.target.closest(".fl2-row")?.dataset.i ?? -1), f = fl2.rows[i]; flDragStart(e, f, () => fl2.chosen, () => { fl2.chosen = new Set([f.id]); fl2.at = i; renderFl2(); }); });
