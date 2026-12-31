// Vault: a private folder that opens with a PIN or Windows Hello (Vault.cs, WebBridge.Vault.cs).
// While it's locked Grim sends no names, and what was drawn is taken out of the page.
"use strict";

let vt = null;
let vtItems = [];
let vtAt = "";                     // the open folder, "Papers/2026"
let vtBin = false;                 // looking at Deleted
let vtChosen = new Set();          // ids, and folders as "/Papers"
let vtLimit = 300;
let vtShown = false;
let vtByCode = false;              // the recovery code is asked instead of the PIN
let vtHelloDue = false;            // the page was just opened: Windows Hello may ask by itself
let vtPlace = null;
let vtLooking = null;              // the id of the file that is shown large
let vtAsking = null;               // which question with a PIN is open
let vtTouched = 0;

const VT_URL = "https://files.grim.invalid/vault";
const VT_WORK = { add: "Locking away", copy: "Copying out", out: "Taking out", erase: "Deleting", open: "Opening", second: "Updating the second copy", move: "Moving the vault", check: "Checking" };
const vtOpen = () => vt?.phase === "open";
const vtSay = (id, text) => { $(id).textContent = text || ""; $(id).classList.toggle("hidden", !text); };

function renderVault(m) {
  const was = vt?.phase;
  vt = m;
  const show = (id, on) => $(id).classList.toggle("hidden", !on), open = m.phase === "open", here = m.phase === "locked", o = m.settings;
  if (was !== m.phase) {
    if (!open) vtClean();
    ["vt-open-problem", "vt-existing-problem", "vt-make-problem"].forEach((id) => vtSay(id));
    vtByCode = here && !m.pin;
  }
  show("nav-vault", open);
  show("vt-lock", open);
  show("vt-setup", m.phase === "none");
  show("vt-away", m.phase === "away");
  show("vt-locked", here || m.phase === "locking");
  show("vt-main", open);
  $("vt-place").textContent = vtPlace || m.place;
  $("vt-away-path").textContent = m.folder || "";

  show("vt-work", !!m.work);
  if (m.work) {
    const w = m.work;
    $("vt-work-text").textContent = (VT_WORK[w.what] || "Working") + (w.name ? ` “${w.name}”` : "…");
    $("vt-bar").style.width = (w.total ? Math.min(100, (w.done / w.total) * 100) : 0) + "%";
  }
  show("vt-waiting", m.waiting > 0 && m.phase !== "open");
  $("vt-waiting-text").textContent = `${flCount(m.waiting)} will go in when the vault opens. Until then nothing is moved.`;

  drawVaultGate();
  if (open) {
    show("vt-newcode", !!m.code);
    if ($("vt-newcode-text").textContent !== (m.code || "")) { $("vt-newcode-text").textContent = m.code || ""; $("vt-last").value = ""; vtSay("vt-seen-problem"); }
    show("vt-nocode", !m.codeSaved && !m.code && !m.wantsPin);
    show("vt-wants", m.wantsPin);
    show("vt-damaged", m.damaged > 0);
    $("vt-damaged-text").textContent = `${flCount(m.damaged)} in the vault can't be read. ${o.secondCopy ? "The second copy may still have them." : "They are left as they are."}`;
  }

  document.querySelectorAll(".switch[data-vt]").forEach((s) => (s.checked = !!o[s.dataset.vt]));
  for (const [id, value] of [["vt-autolock", o.autoLock], ["vt-keep", o.keepDays], ["vt-originals", o.originals]]) if (document.activeElement !== $(id)) vtPick($(id), value);
  $("vt-hello-on").checked = m.hello;
  $("vt-hello-on").disabled = !m.helloHere && !m.hello;
  $("vt-hello-row-sub").textContent = m.helloHere || m.hello ? "Your face, fingerprint or Windows PIN opens the vault on this PC. The vault's own PIN keeps working." : "Windows Hello isn't set up on this PC. Turn it on in Windows' settings under Sign-in options.";
  document.querySelector('[data-vt="helloFirst"]').disabled = !m.hello;
  const day = (ms) => (ms ? flDate(new Date(ms).getTime()) : null);
  $("vt-second-on").checked = !!o.secondCopy;
  show("vt-second-now", !!o.secondCopy);
  $("vt-second-sub").textContent = !o.secondCopy ? "Keep the locked files twice, best on another drive. It's updated after each change."
    : `${o.secondCopy}. ${!m.copyHere ? "The drive isn't connected. It's updated when it's back." : day(o.copied) ? `Up to date: ${day(o.copied)}.` : "Not copied yet."}`;
  $("vt-check-row-sub").textContent = `Reads every file to the end${o.secondCopy ? " and repairs damaged ones from the second copy" : ""}. ${day(o.checked) ? `Last time: ${day(o.checked)}.` : "Never done yet."}`;
  $("vt-where-sub").textContent = m.folder || "";
  for (const id of ["vt-add", "vt-add-folder", "vt-second-now", "vt-check", "vt-move-vault", "vt-forget"]) $(id).disabled = !!m.work;
  if (was !== m.phase && open) drawVault();

  if (vtHelloDue && here && m.helloHere) {
    vtHelloDue = false;
    if (m.hello && o.helloFirst && !vtByCode) send("vtHello");
  }
}

/** A number that isn't among the choices, such as from another version, still shows. */
function vtPick(select, value) {
  if (![...select.options].some((x) => x.value === String(value))) select.add(new Option(String(value), String(value)));
  select.value = String(value);
}

function drawVaultGate() {
  if (!vt) return;
  const show = (id, on) => $(id).classList.toggle("hidden", !on), closing = vt.phase === "locking", left = vt.wait ? vt.wait - Date.now() : 0;
  $("vt-locked-title").textContent = closing ? "Locking…" : "The vault is locked";
  $("vt-locked-text").textContent = closing ? "" : vtByCode ? (vt.pin ? "Type your recovery code. Afterwards you choose a new PIN." : "This PC doesn't know this vault yet. Type its recovery code. Afterwards you choose a PIN.")
    : vt.outside ? `${flCount(vt.outside)} from the vault may still be open in another program. What you change there goes back in when you open the vault.` : "Type your PIN to open it.";
  show("vt-open-form", !closing && !vtByCode);
  show("vt-hello", !closing && !vtByCode && vt.hello && vt.helloHere);
  show("vt-code-form", !closing && vtByCode);
  show("vt-forgot", !closing && vt.pin);
  $("vt-forgot").textContent = vtByCode ? "Use the PIN" : "I forgot my PIN";
  show("vt-other", !closing && !vt.pin);
  const waits = left > 0 && !vtByCode;
  $("vt-pin").disabled = $("vt-open-yes").disabled = waits;
  if (waits) vtSay("vt-open-problem", `Too many wrong tries. Try again in ${flTime(left / 1000)}. Your recovery code works right away.`);
  else if (drawVaultGate.waited) vtSay("vt-open-problem");
  drawVaultGate.waited = waits;
}
setInterval(() => {
  if (vtShown && vt?.phase === "locked" && (vt.wait || drawVaultGate.waited)) drawVaultGate();
  // A video that plays means that someone is watching.
  if (vtLooking && [...$("vv-stage").querySelectorAll("video, audio")].some((v) => !v.paused)) vtTouch();
}, 1000);

/** Everything private leaves the page: names, pictures, what was typed. */
function vtClean() {
  vtItems = [];
  vtChosen.clear();
  (vtAt = ""), (vtBin = false), (vtLimit = 300);
  vtLookClose();
  vtAskClose();
  if (vtNaming) { vtNaming = false; $("fln-no").click(); }
  if ($("fl-menu").classList.contains("vt-menu")) { flMenu.close?.(); $("fl-menu").innerHTML = ""; }
  $("fl-menu").classList.remove("vt-menu");
  for (const id of ["vt-pin", "vt-code", "vt-pin1", "vt-pin2", "vt-search", "vt-last"]) $(id).value = "";
  for (const id of ["vt-list", "vt-crumbs", "vt-newcode-text", "vt-work-text", "vt-problems"]) $(id).textContent = "";
  $("vt-done").classList.add("hidden");
}

function renderVaultList(m) {
  if (!vtOpen() && m.items.length) return;
  vtItems = m.items;
  const there = new Set(vtItems.map((f) => f.id));
  vtChosen.forEach((k) => { if (!(k[0] === "/" ? vtIn(k.slice(1)).length : there.has(k))) vtChosen.delete(k); });
  while (vtAt && !vtIn(vtAt).length) vtAt = vtAt.split("/").slice(0, -1).join("/");
  if (vtLooking && !there.has(vtLooking)) vtLookClose();
  drawVault();
}

// MARK: The files

const vtLive = () => vtItems.filter((f) => !f.deleted);
const vtUnder = (f, folder) => !folder || f.folder === folder || f.folder.startsWith(folder + "/");
const vtIn = (folder) => vtLive().filter((f) => vtUnder(f, folder));

/** What the list shows now: folders first, then files. */
function vtRows() {
  const words = $("vt-search").value.trim().toLowerCase(), by = $("vt-sort").value;
  let files = vtBin ? vtItems.filter((f) => f.deleted) : words ? vtIn(vtAt) : vtLive().filter((f) => f.folder === vtAt);
  if (words) files = files.filter((f) => f.name.toLowerCase().includes(words));
  const name = (a, b) => a.name.localeCompare(b.name, undefined, { numeric: true });
  files.sort(by === "name" ? name : by === "size" ? (a, b) => b.size - a.size : vtBin ? (a, b) => b.deleted - a.deleted : (a, b) => b.added - a.added || name(a, b));
  const folders = new Map();
  if (!vtBin && !words) for (const f of vtIn(vtAt)) {
    if (f.folder === vtAt) continue;
    const next = f.folder.slice(vtAt ? vtAt.length + 1 : 0).split("/")[0], path = vtAt ? `${vtAt}/${next}` : next, d = folders.get(path) || { path, name: next, count: 0, size: 0 };
    d.count++, (d.size += f.size);
    folders.set(path, d);
  }
  return { files, folders: [...folders.values()].sort(name) };
}
const VT_KIND = { picture: "picture", video: "video", audio: "audio", document: "document", archive: "archive", app: "app" };

function drawVault() {
  if (!vtOpen()) return;
  const { files, folders } = vtRows(), words = $("vt-search").value.trim(), gone = vtItems.filter((f) => f.deleted), live = vtLive();
  const parts = vtAt ? vtAt.split("/") : [];
  $("vt-crumbs").innerHTML = vtBin ? '<button class="link" data-go="">Vault</button><span>›</span><b>Deleted</b>'
    : (parts.length ? '<button class="link" data-go="">Vault</button>' : `<b>${live.length ? `${flCount(live.length)}, ${size2(live.reduce((n, f) => n + f.size, 0))}` : ""}</b>`)
      + parts.map((p, i) => `<span>›</span>${i === parts.length - 1 ? `<b dir="auto">${esc(p)}</b>` : `<button class="link" dir="auto" data-go="${esc(parts.slice(0, i + 1).join("/"))}">${esc(p)}</button>`}`).join("")
      + (gone.length && !parts.length ? `<button class="link vt-bin" data-bin>Deleted (${gone.length.toLocaleString("en")})</button>` : "");
  const item = (key, name, pic, about) => `<div class="cp-item vt-item${vtChosen.has(key) ? " chosen" : ""}" data-key="${esc(key)}"><input type="checkbox" class="vt-tick" aria-label="Select ${esc(name)}"${vtChosen.has(key) ? " checked" : ""}><button class="vt-open" title="${esc(name)}">
      <span class="cp-pic">${pic}</span><span class="cp-name"><bdi>${esc(name)}</bdi></span><span class="cp-about">${about}</span></button></div>`;
  const days = vt.settings.keepDays, left = (f) => (days ? Math.max(0, Math.ceil(days - (Date.now() - f.deleted) / 864e5)) : null);
  $("vt-list").innerHTML = folders.map((d) => item("/" + d.path, d.name, icons.folder, `${flCount(d.count)} · ${size2(d.size)}`)).join("")
    + files.slice(0, vtLimit).map((f) => item(f.id, f.name, flSvg(VT_KIND[f.kind] || "other") + (f.kind === "picture" && vt.settings.smallPictures ? `<img alt="" loading="lazy" src="${VT_URL}/${esc(f.id)}/small">` : ""),
      vtBin ? `${f.older ? "Older version · " : ""}${left(f) === null ? size2(f.size) : left(f) ? `${left(f)} day${left(f) === 1 ? "" : "s"} left` : "Goes today"}` : words && f.folder ? `<bdi>${esc(f.folder)}</bdi>` : `${esc(flDate(f.date))} · ${size2(f.size)}`)).join("");
  $("vt-list").querySelectorAll("img").forEach((i) => { i.onload = () => i.classList.add("has"); i.onerror = () => i.remove(); });
  $("vt-more").classList.toggle("hidden", files.length <= vtLimit);
  const none = !files.length && !folders.length;
  $("vt-none").classList.toggle("hidden", !none);
  $("vt-none-title").textContent = words ? "Nothing with this name" : vtBin ? "Nothing is deleted" : "Your vault is empty";
  $("vt-none-text").textContent = words || vtBin ? "" : "Drop files or folders here, or choose them in Files with “Move to the vault”.";
  drawVaultChosen();
}

function drawVaultChosen() {
  const ids = vtIds(), some = ids.length > 0, show = (id, on) => $(id).classList.toggle("hidden", !on);
  show("vt-tools", !some && !vtBin);
  show("vt-chosen", some || vtBin);
  $("vt-count").textContent = some ? `${ids.length.toLocaleString("en")} selected` : "";
  for (const id of ["vt-do-out", "vt-do-back", "vt-do-move", "vt-do-delete"]) show(id, some && !vtBin);
  for (const id of ["vt-do-restore", "vt-do-erase"]) show(id, vtBin && (some || vtItems.some((f) => f.deleted)));
  $("vt-do-restore").textContent = some ? "Restore" : "Restore all";
  $("vt-do-erase").textContent = some ? "Delete for good" : "Delete all for good";
  show("vt-clear", some);
}
/** The files behind what is selected; a folder stands for everything in it. */
function vtIds(keys = vtChosen) {
  const ids = new Set();
  keys.forEach((k) => (k[0] === "/" ? vtIn(k.slice(1)).forEach((f) => ids.add(f.id)) : ids.add(k)));
  return [...ids];
}
const vtBinIds = () => (vtChosen.size ? vtIds() : vtItems.filter((f) => f.deleted).map((f) => f.id));
function vtGo(folder, bin = false) {
  (vtAt = folder), (vtBin = bin), (vtLimit = 300);
  vtChosen.clear();
  $("vt-search").value = "";
  drawVault();
}
function vtSelect(key, only = false) {
  if (only) vtChosen = new Set([key]); else if (!vtChosen.delete(key)) vtChosen.add(key);
  $("vt-list").querySelectorAll(".vt-item").forEach((el) => { const on = vtChosen.has(el.dataset.key); el.classList.toggle("chosen", on); el.querySelector("input").checked = on; });
  drawVaultChosen();
}

// Every action works on ids that were taken when it was chosen, never on what is selected once an answer comes.
const vtTakeOut = (ids, more = {}) => { send("vtOut", { ids, back: false, copy: false, from: vtAt, ...more }); vtChosen.clear(); drawVault(); };
let vtNaming = false;
async function vtName(options) {
  vtNaming = true;
  const answer = await flAsk(options);
  vtNaming = false;
  $("fln-input").value = $("fln-text").textContent = "";          // these may name what is in the vault
  return vtOpen() ? answer : null;
}
async function vtMoveTo(ids) {
  const from = vtAt, there = [...new Set(vtLive().map((f) => f.folder).filter(Boolean))].sort().slice(0, 6);
  const t = await vtName({ title: "Move to a folder", text: `Type its name, for example Papers or Papers/2026. A new one is made.${there.length ? ` There are: ${there.join(", ")}.` : ""}${from ? " Type / for the top of the vault." : ""}`, value: from, action: "Move", check: () => "" });
  if (t) { send("vtMove", { ids, from, to: t.name }); vtChosen.clear(); drawVaultChosen(); }
}
async function vtRename(f) {
  const t = await vtName({ title: "Rename", value: f.name, action: "Rename", select: f.name.replace(/(?<=.)\.[^.]+$/, "").length, check: flNameProblem });
  if (t && t.name !== f.name) send("vtRename", { id: f.id, name: t.name });
}
function vtDelete(ids) {
  send("vtDelete", { ids });
  toast(vt.settings.keepDays ? `Moved to Deleted. ${ids.length === 1 ? "It is" : "They are"} kept for ${vt.settings.keepDays} days.` : "Moved to Deleted.");
}
async function vtErase(ids) {
  if (await ask("Delete for good?", `${flCount(ids.length)} will be gone, also from the second copy. This can't be undone.`, "Delete for good", true)) if (vtOpen()) send("vtErase", { ids });
}

function vtMenu(key, x, y) {
  if (!vtChosen.has(key)) vtSelect(key, true);
  const ids = vtIds(), dir = key[0] === "/", one = vtChosen.size === 1 && !dir ? vtItems.find((f) => f.id === key) : null, items = [];
  if (vtBin) items.push({ text: "Restore", run: () => send("vtRestore", { ids }) }, null, { text: "Delete for good", danger: true, run: () => vtErase(ids) });
  else {
    if (one) items.push({ text: "Open", run: () => vtLook(one.id) }, { text: "Open in its program", run: () => send("vtOutside", { id: one.id }) }, null);
    else if (dir && vtChosen.size === 1) items.push({ text: "Open", run: () => vtGo(key.slice(1)) }, null);
    items.push({ text: "Take out…", run: () => vtTakeOut(ids) });
    if (ids.every((id) => vtItems.find((f) => f.id === id)?.from)) items.push({ text: "Put back where it was", run: () => vtTakeOut(ids, { back: true }) });
    items.push({ text: "Save a copy…", run: () => vtTakeOut(ids, { copy: true }) }, null, { text: "Move to…", run: () => vtMoveTo(ids) });
    if (one) items.push({ text: "Rename…", run: () => vtRename(one) });
    items.push({ text: "Delete", danger: true, run: () => vtDelete(ids) });
  }
  flMenu(x, y, items);
  $("fl-menu").classList.add("vt-menu");
}

// MARK: One file, large

function vtLook(id) {
  const f = vtItems.find((x) => x.id === id);
  if (!f) return;
  vtLookStop();
  vtLooking = id;
  $("vv-name").textContent = f.name;
  $("vv-sub").textContent = `${flDate(f.date)} · ${size2(f.size)}`;
  $("vt-view").classList.remove("hidden");
  $("vv-stage").replaceChildren(Object.assign(document.createElement("span"), { className: "spinner" }));
  const n = vtRows().files.length;
  $("vv-prev").disabled = $("vv-next").disabled = n < 2;
  $("vv-close").focus();
  send("vtLook", { id });
}
function vtLookStop() { flStop($("vv-stage")); $("vv-stage").querySelectorAll("audio").forEach((a) => { a.onerror = null; a.pause(); a.removeAttribute("src"); a.load(); }); $("vv-stage").textContent = ""; }
function vtLookClose() {
  if (!vtLooking) return;
  vtLookStop();
  vtLooking = null;
  $("vv-name").textContent = $("vv-sub").textContent = "";
  $("vt-view").classList.add("hidden");
}
function vtLookMove(by) {
  const all = vtRows().files, at = all.findIndex((f) => f.id === vtLooking);
  if (all.length > 1) vtLook(all[(at + by + all.length) % all.length].id);
}
function renderVaultFile(m) {
  if (m.id !== vtLooking || !vtOpen()) return;
  const box = document.createElement("div"), src = `${VT_URL}/${encodeURIComponent(m.id)}`;
  box.className = "fl-draw " + m.how;
  const cannot = () => { box.className = "fl-draw"; box.innerHTML = "<p>Grim can't show this kind of file. Open it in its own program, or take it out.</p>"; };
  if (m.how === "image") {
    const img = new Image();
    img.onerror = cannot;
    img.alt = $("vv-name").textContent;
    img.src = src;
    box.append(img);
  } else if (m.how === "video" || m.how === "audio") {
    const media = document.createElement(m.how);
    media.controls = true;
    media.disablePictureInPicture = true;
    media.volume = flpVolume();
    media.onerror = cannot;
    if (m.how === "video") media.onloadeddata = () => { if (!media.videoWidth) cannot(); };
    media.onplay = () => { if (!$("fp-audio").paused) $("fp-audio").pause(); };
    media.src = src;
    box.append(media);
  } else if (m.how === "pdf" && m.pages) {
    for (let i = 0; i < Math.min(m.pages, 300); i++) { const img = new Image(); img.loading = "lazy"; img.alt = `Page ${i + 1}`; img.onload = () => img.classList.add("here"); img.src = `${src}/${i}`; box.append(img); }
  } else if (m.how === "text") {
    box.innerHTML = '<div class="fl-code" dir="auto"><pre class="nums" aria-hidden="true"></pre><pre class="lines"></pre></div>';
    const lines = m.text.replace(/\r\n?/g, "\n").replace(/\n$/, "").split("\n");
    box.querySelector(".nums").textContent = lines.map((_, i) => i + 1).join("\n");
    box.querySelector(".lines").textContent = lines.join("\n");
    if (m.more) box.append(Object.assign(document.createElement("p"), { textContent: "Only the first part is shown." }));
  } else cannot();
  $("vv-stage").replaceChildren(box);
}
$("vv-close").onclick = vtLookClose;
$("vv-prev").onclick = () => vtLookMove(-1);
$("vv-next").onclick = () => vtLookMove(1);
$("vv-open").onclick = () => send("vtOutside", { id: vtLooking });
$("vv-stage").addEventListener("click", (e) => { if (e.target === $("vv-stage")) vtLookClose(); });
window.addEventListener("keydown", (e) => {
  if (!vtLooking || asking || e.ctrlKey || e.altKey) return;
  const does = { Escape: vtLookClose, ArrowLeft: () => vtLookMove(-1), ArrowRight: () => vtLookMove(1) }[e.key];
  if (!does || (e.key !== "Escape" && e.target.closest("video, audio"))) return;
  e.preventDefault();
  e.stopPropagation();
  does();
}, true);

// MARK: Questions that need a PIN

const VT_ASK = {
  pin: ["Change the PIN", "The new PIN is for this PC. The recovery code stays the same.", "Change", "vtPin", true, true],
  fresh: ["Choose a PIN", "Six or more numbers or letters. It opens the vault on this PC.", "Save", "vtPin", false, true],
  renew: ["Make a new recovery code", "The old code stops working as soon as you see the new one. Copies of the vault that aren't updated still need the old code.", "Make it", "vtNewCode", true, false],
  forget: ["Forget the vault on this PC?", "The folder and its files stay where they are. Without this PC's PIN, only the recovery code opens them again. Do you have it?", "Forget", "vtDetach", true, false],
};
function vtAsk(what) {
  const [title, text, action, , now, fresh] = VT_ASK[what];
  vtAsking = what;
  $("vta-title").textContent = title;
  $("vta-text").textContent = text;
  $("vta-yes").textContent = action;
  $("vta-yes").disabled = false;
  $("vta-now-box").classList.toggle("hidden", !now);
  $("vta-new-box").classList.toggle("hidden", !fresh);
  vtSay("vta-problem");
  $("vt-ask").classList.remove("hidden");
  $(now ? "vta-now" : "vta-new").focus();
}
function vtAskClose() {
  vtAsking = null;
  $("vt-ask").classList.add("hidden");
  for (const id of ["vta-now", "vta-new", "vta-again"]) $(id).value = "";
}
$("vta-no").onclick = vtAskClose;
$("vt-ask").addEventListener("mousedown", (e) => { if (e.target === $("vt-ask")) vtAskClose(); });
$("vt-ask").addEventListener("keydown", (e) => { if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); vtAskClose(); } });
$("vt-ask").querySelector("form").onsubmit = (e) => {
  e.preventDefault();
  if (!vtAsking || $("vta-yes").disabled) return;
  const [, , , cmd, now, fresh] = VT_ASK[vtAsking];
  if (fresh && $("vta-new").value !== $("vta-again").value) { vtSay("vta-problem", "The two new PINs aren't the same."); return; }
  $("vta-yes").disabled = true;
  send(cmd, cmd === "vtPin" ? { current: now ? $("vta-now").value : null, pin: $("vta-new").value } : { pin: $("vta-now").value });
};

/** Grim's answer to something that was typed. */
function vaultSaid(m) {
  const p = m.problem;
  if (["pin", "renew", "forget"].includes(m.about)) {
    $("vta-yes").disabled = false;
    if (p) vtSay("vta-problem", p);
    else { vtAskClose(); if (m.about === "pin") toast("The new PIN works from now on"); if (m.about === "renew") $("vt-newcode").scrollIntoView({ block: "center" }); }
  } else if (m.about === "make") { $("vt-make-yes").disabled = false; vtSay("vt-make-problem", p); if (!p) { $("vt-pin1").value = $("vt-pin2").value = ""; vtPlace = null; } }
  else if (m.about === "existing") { if (vt?.phase === "away") vtSay("vt-existing-problem", p); else vtSay("vt-make-problem", p); }
  else if (["open", "code", "hello"].includes(m.about)) {
    if (vt?.phase !== "locked") return;
    if (p) { $("vt-pin").value = ""; vtSay("vt-open-problem", p); $(vtByCode ? "vt-code" : "vt-pin").focus(); drawVaultGate(); }
  } else if (m.about === "seen") { vtSay("vt-seen-problem", p); if (!p) toast("Good. Keep the code somewhere safe."); }
  else if (p) toast(p);
}

function vaultDone(m) {
  const n = flCount(m.done), bad = m.problems.length + m.more;
  let text = { add: `${n} ${m.done === 1 ? "is" : "are"} in the vault.`, out: `${n} ${m.done === 1 ? "is" : "are"} out of the vault.`, copy: `${n} copied out. The vault keeps ${m.done === 1 ? "it" : "them"} too.`, erase: `${n} deleted for good.`,
    second: "The second copy is up to date.", move: "The vault is in its new folder.", check: bad ? `${n} checked.` : `${n} checked, everything is whole.`, open: "" }[m.what] ?? "";
  if (m.stopped) text = m.what === "add" ? `Stopped. ${n} went in, the rest stayed where it was.` : `Stopped after ${n}. Nothing is lost.`;
  else if (bad && ["second", "move"].includes(m.what)) text = m.what === "move" ? "The vault wasn't moved. It's still where it was." : "The second copy isn't complete.";
  else if (bad && !m.done) text = "";
  if (m.binned) text += ` ${m.binned === 1 ? "The original is" : "The originals are"} in the Recycle Bin and can be read there until you empty it.`;
  $("vt-done-text").textContent = text || "That didn't work.";
  $("vt-problems").innerHTML = m.problems.map((p) => `<li dir="auto">${esc(p)}</li>`).join("") + (m.more ? `<li>And ${m.more.toLocaleString("en")} more.</li>` : "");
  $("vt-done").classList.toggle("bad", bad > 0);
  if (vtOpen()) $("vt-done").classList.remove("hidden");
  if (!vtShown) toast(text || "Something went wrong in the vault. Open it to see what.");
}

// MARK: What the user does

function vaultPlace(m) { vtPlace = m.path; $("vt-place").textContent = m.path; }
$("vt-place-change").onclick = () => send("vtPlace");
$("vt-make").onsubmit = (e) => {
  e.preventDefault();
  if ($("vt-pin1").value !== $("vt-pin2").value) { vtSay("vt-make-problem", "The two PINs aren't the same."); return; }
  vtSay("vt-make-problem");
  $("vt-make-yes").disabled = true;
  send("vtMake", { folder: vtPlace || "", pin: $("vt-pin1").value });
};
$("vt-existing").onclick = $("vt-away-find").onclick = () => send("vtExisting");
$("vt-away-leave").onclick = async () => {
  if (await ask("Stop using this vault?", "Its folder isn't touched. Should it turn up again, choose “I already have a vault” to open it. If you make a new vault first, only the recovery code opens the old one.", "Stop using it")) send("vtLeave");
};
$("vt-other").onclick = () => send("vtLeave");
$("vt-open-form").onsubmit = (e) => { e.preventDefault(); if ($("vt-pin").value) send("vtOpen", { pin: $("vt-pin").value }); };
$("vt-code-form").onsubmit = (e) => { e.preventDefault(); if ($("vt-code").value.trim()) send("vtCode", { code: $("vt-code").value }); };
$("vt-hello").onclick = () => send("vtHello");
$("vt-forgot").onclick = () => { vtByCode = !vtByCode; vtSay("vt-open-problem"); drawVaultGate(); $(vtByCode ? "vt-code" : "vt-pin").focus(); };
$("vt-lock").onclick = () => send("vtLock");
$("vt-not-now").onclick = () => send("vtNotNow");
$("vt-stop").onclick = () => send("vtStop");
$("vt-done-close").onclick = () => $("vt-done").classList.add("hidden");
$("vt-code-copy").onclick = () => send("vtCodeCopy");
$("vt-code-file").onclick = () => send("vtCodeFile");
$("vt-seen-form").onsubmit = (e) => { e.preventDefault(); send("vtCodeSeen", { last: $("vt-last").value }); };
$("vt-nocode-new").onclick = $("vt-new-code").onclick = () => vtAsk(vt.wantsPin ? "fresh" : "renew");
$("vt-wants-pin").onclick = () => vtAsk("fresh");
$("vt-change-pin").onclick = () => vtAsk(vt.wantsPin ? "fresh" : "pin");
$("vt-forget").onclick = () => {
  if (!vt.codeSaved) { toast("Save your recovery code first. Without it the vault could never be opened again."); return; }
  vtAsk(vt.wantsPin ? "fresh" : "forget");
};
$("vt-damaged-check").onclick = $("vt-check").onclick = () => send("vtCheck");

$("vt-add").onclick = () => send("vtAdd", { into: vtAt });
$("vt-add-folder").onclick = () => send("vtAddFolder", { into: vtAt });
$("vt-search").addEventListener("input", () => { vtChosen.clear(); vtLimit = 300; drawVault(); });
$("vt-sort").addEventListener("change", drawVault);
$("vt-more").onclick = () => { vtLimit += 600; drawVault(); };
$("vt-crumbs").addEventListener("click", (e) => { const b = e.target.closest("button"); if (b) vtGo(b.dataset.go || "", "bin" in b.dataset); });
$("vt-list").addEventListener("click", (e) => {
  const key = e.target.closest(".vt-item")?.dataset.key;
  if (!key) return;
  if (e.target.closest(".vt-tick") || e.ctrlKey) vtSelect(key);
  else if (key[0] === "/") vtGo(key.slice(1));
  else vtLook(key);
});
$("vt-list").addEventListener("contextmenu", (e) => { const key = e.target.closest(".vt-item")?.dataset.key; if (key) { e.preventDefault(); e.stopPropagation(); vtMenu(key, e.clientX, e.clientY); } });
$("vt-list").addEventListener("keydown", (e) => { if (e.key === "Delete" && !vtBin) { const key = e.target.closest(".vt-item")?.dataset.key; if (key && !vtChosen.size) vtSelect(key, true); vtDelete(vtIds()); } });
$("vt-do-out").onclick = () => vtTakeOut(vtIds());
$("vt-do-back").onclick = () => vtTakeOut(vtIds(), { back: true });
$("vt-do-move").onclick = () => vtMoveTo(vtIds());
$("vt-do-delete").onclick = () => vtDelete(vtIds());
$("vt-do-restore").onclick = () => send("vtRestore", { ids: vtBinIds() });
$("vt-do-erase").onclick = () => vtErase(vtBinIds());
$("vt-clear").onclick = () => { vtChosen.clear(); drawVault(); };

document.querySelectorAll(".switch[data-vt]").forEach((s) => s.addEventListener("change", () => { send("vtSet", { key: s.dataset.vt, on: s.checked }); if (s.dataset.vt === "smallPictures") { vt.settings.smallPictures = s.checked; drawVault(); } }));
$("vt-autolock").addEventListener("change", (e) => send("vtSet", { key: "autoLock", number: Number(e.target.value) }));
$("vt-keep").addEventListener("change", (e) => send("vtSet", { key: "keepDays", number: Number(e.target.value) }));
$("vt-originals").addEventListener("change", (e) => send("vtSet", { key: "originals", value: e.target.value }));
$("vt-hello-on").addEventListener("change", (e) => send("vtHelloOn", { on: e.target.checked }));
$("vt-second-on").addEventListener("change", async (e) => {
  const on = e.target.checked;
  if (!on && !(await ask("Stop updating the second copy?", "The copy that is there stays, but it isn't updated any more.", "Stop"))) { e.target.checked = true; return; }
  send("vtSecond", { on });
});
$("vt-second-now").onclick = () => send("vtSecondNow");
$("vt-folder").onclick = () => send("vtFolder");
$("vt-move-vault").onclick = () => send("vtMoveVault");

/** Someone is here, so the vault doesn't lock itself. Told at most every 15 seconds. */
function vtTouch() {
  if (!vtShown || !vtOpen() || Date.now() - vtTouched < 15e3) return;
  vtTouched = Date.now();
  send("vtTouch");
}
for (const kind of ["pointermove", "pointerdown", "keydown", "wheel"]) window.addEventListener(kind, vtTouch, { capture: true, passive: true });

function watchVault() {
  const on = !$("page-vault").classList.contains("hidden");
  if (on === vtShown) return;
  vtShown = on;
  vtHelloDue = on;
  if (!on) vtLookClose();
  send("vtShow", { on });
  const box = document.querySelector("#drag-overlay .drag-box");
  if (on) box.textContent = "Drop to put in the vault"; else if (box.textContent.includes("vault")) box.textContent = cvWatching ? "Drop to convert" : "Drop to send";
  if (on && vt?.phase === "locked") $(vtByCode ? "vt-code" : "vt-pin").focus();
}
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", watchVault));

flMenuParts.push(({ n }) => (n ? [{ text: "Move to the vault…", run: () => { flDo("vtFromFiles"); goTo("vault"); } }] : []));
