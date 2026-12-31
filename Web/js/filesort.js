// Files › Downloads: which files sort themselves, where they go, and what is there now. Grim does the work (FileSorter.cs); the page names files by name.
"use strict";

const so = { data: null, off: new Set(), on: new Set(), rule: null, to: "", how: "move" };
const soWhere = (to) => (!to ? "Stays in Downloads" : /^([a-z]:|\\\\)/i.test(to) ? flWhere(to) : `Downloads › ${to.replaceAll("\\", " › ")}`);
const soCan = (f) => f.why === "" || f.why === "back";
// Ticked to begin with, except what came back after it was sorted once.
const soTicked = (f) => soCan(f) && (f.why === "back" ? so.on.has(f.name) : !so.off.has(f.name));

function renderSort(m) {
  const was = so.data;
  so.data = m;
  $("so-on").checked = m.on;
  $("so-tell").checked = m.tell;
  $("so-wait").value = String(m.wait);
  $("so-state").textContent = m.on ? "On for everything that arrives from now on. Not while a game runs." : "Off. Nothing moves until you turn it on.";
  if (JSON.stringify(m.rules) !== JSON.stringify(was?.rules)) renderSortRules();
  const there = new Set(m.files.map((f) => f.name));
  for (const set of [so.off, so.on]) for (const name of set) if (!there.has(name)) set.delete(name);
  renderSortFiles();
}

function renderSortRules() {
  $("so-rules").innerHTML = so.data.rules.map((r) => {
    const words = r.words && `“${r.words}” in the name`, ends = r.endings && `ends in ${r.endings}`;
    const title = r.kind ? FL_VIEWS[r.kind][0] : [words, ends].filter(Boolean).join(", ").replace(/^e/, "E");
    return `<div class="row so-rule${r.on ? "" : " off"}" data-id="${esc(r.id)}">
      <svg class="row-ico" viewBox="0 0 24 24" aria-hidden="true">${r.kind ? FL_VIEWS[r.kind][1] : GROUP_ICONS.star[1]}</svg>
      <div><div class="row-title" dir="auto">${esc(title)}</div><div class="row-sub" title="${esc(r.to)}"><bdi>${esc(soWhere(r.to))}</bdi></div></div>
      <button class="btn small" data-change aria-label="Change ${esc(title)}">Change</button>
      <input type="checkbox" class="switch" aria-label="${esc(title)}" ${r.on ? "checked" : ""}></div>`;
  }).join("");
}

function soState(f) {
  if (f.why === "back") return "You put it back, so it stays";
  if (f.why === "cloud") return "Only in the cloud, so it stays";
  if (f.why === "closed") return `${soWhere(f.to)} isn’t there right now`;
  if (f.due === null) return flDate(f.date);
  const left = Math.ceil((f.due - Date.now()) / 60e3);
  return left <= 1 ? "Moves in a moment" : left < 90 ? `Moves in ${left} minutes` : `Moves ${flDate(f.due).replace(/^T/, "t")}`;
}
function renderSortFiles() {
  const m = so.data, can = m.files.filter(soCan), ticked = can.filter(soTicked);
  const n = (count, one, many) => (count ? `${flCount(count)} ${count === 1 ? one : many}.` : "");
  $("so-now").textContent = [
    m.count ? `${flCount(m.count)} ${m.count === 1 ? "has" : "have"} a folder to go to.${m.count > m.files.length ? ` The newest ${m.files.length} are shown.` : ""}` : "Nothing here has a folder to go to.",
    n(m.stay, "has no rule and stays", "have no rule and stay"), n(m.parts, "is still downloading", "are still downloading"),
  ].filter(Boolean).join(" ");
  const html = m.files.map((f) => `<label class="row fls-row${soCan(f) ? "" : " locked"}"><input type="checkbox" data-name="${esc(f.name)}" ${soTicked(f) ? "checked" : ""}${soCan(f) ? "" : " disabled"}>${`<span class="fl-pic">${flSvg(f.kind)}</span>`}
    <span class="fl-text"><span class="row-title" dir="auto" title="${esc(f.name)}">${esc(f.name)}</span><span class="row-sub">${esc(soState(f))}</span></span><span class="so-to" title="${esc(f.to)}"><bdi>${esc(soWhere(f.to))}</bdi></span><b>${size2(f.size)}</b></label>`).join("");
  // The same rows again would lose the keyboard's place.
  if (html !== renderSortFiles.html) {
    const at = document.activeElement?.closest?.("#so-files") && document.activeElement.dataset.name;
    $("so-files").innerHTML = renderSortFiles.html = html;
    if (at) [...$("so-files").querySelectorAll("[data-name]")].find((c) => c.dataset.name === at)?.focus();
  }
  $("so-files").classList.toggle("hidden", !m.files.length);
  $("so-tick").classList.toggle("hidden", !can.length);
  $("so-tick").textContent = ticked.length ? "Untick all" : "Tick all";
  $("so-bar").classList.toggle("hidden", !ticked.length);
  $("so-chosen").textContent = `${flCount(ticked.length)}, ${size2(ticked.reduce((a, f) => a + f.size, 0))}`;
  $("so-go").textContent = `Move ${ticked.length === 1 ? "it" : "them"} now`;
}

$("so-on").onchange = (e) => send("dlOn", { on: e.target.checked });
$("so-tell").onchange = (e) => send("dlTell", { on: e.target.checked });
$("so-wait").onchange = (e) => send("dlWait", { minutes: Number(e.target.value) });
$("so-changes").onclick = () => flCloseView("changes");
const soTick = (f, on) => { if (f.why === "back") so.on[on ? "add" : "delete"](f.name); else so.off[on ? "delete" : "add"](f.name); };
$("so-files").addEventListener("change", (e) => {
  const f = so.data.files.find((x) => x.name === e.target.dataset.name);
  if (!f) return;
  soTick(f, e.target.checked);
  renderSortFiles();
});
$("so-tick").onclick = () => { const can = so.data.files.filter(soCan), on = !can.some(soTicked); can.forEach((f) => soTick(f, on)); renderSortFiles(); };
$("so-go").onclick = () => send("dlMove", { names: so.data.files.filter(soTicked).map((f) => f.name) });

// MARK: Rules

$("so-rules").addEventListener("change", (e) => send("dlRule", { id: e.target.closest(".so-rule").dataset.id, on: e.target.checked }));
$("so-rules").addEventListener("click", (e) => {
  const r = e.target.closest("[data-change]") && so.data.rules.find((x) => x.id === e.target.closest(".so-rule").dataset.id);
  if (!r) return;
  if (r.kind) send("dlFolder", { id: r.id }); else soOpen(r);
});
function soOpen(r = null) {
  Object.assign(so, { rule: r, to: r?.to || "", how: r && !r.to ? "stay" : "move", back: document.activeElement });
  $("so-head").textContent = r ? "Change rule" : "New rule";
  $("so-words").value = r?.words || "";
  $("so-ends").value = r?.endings || "";
  $("so-delete").classList.toggle("hidden", !r);
  soProblem("");
  soDraw();
  $("so-editor").classList.remove("hidden");
  $("so-words").focus();
}
function soDraw() {
  document.querySelectorAll("#so-how [data-how]").forEach((b) => { b.classList.toggle("active", b.dataset.how === so.how); b.setAttribute("aria-pressed", b.dataset.how === so.how); });
  $("so-folder").classList.toggle("hidden", so.how !== "move");
  $("so-folder").textContent = so.to ? soWhere(so.to) : "Choose a folder…";
  $("so-folder").title = so.to;
}
function soClose() { $("so-editor").classList.add("hidden"); (so.back?.isConnected ? so.back : $("so-add")).focus(); }
function soProblem(text) { $("so-problem").textContent = text; $("so-problem").classList.toggle("hidden", !text); }
function soSave() {
  if (so.how === "move" && !so.to) { soProblem("Choose a folder first."); return; }
  send("dlPut", { id: so.rule?.id || "", words: $("so-words").value, endings: $("so-ends").value, to: so.how === "move" ? so.to : "" });
}
function sortSaved(m) { if (m.problem) soProblem(m.problem); else soClose(); }
function sortPicked(m) { so.to = m.path; soProblem(""); soDraw(); }
$("so-add").onclick = () => soOpen();
$("so-how").addEventListener("click", (e) => { const how = e.target.closest("[data-how]")?.dataset.how; if (how) { so.how = how; soProblem(""); soDraw(); } });
$("so-folder").onclick = () => send("dlPick");
$("so-no").onclick = soClose;
$("so-yes").onclick = soSave;
$("so-delete").onclick = () => { send("dlRemove", { id: so.rule.id }); soClose(); };
$("so-editor").addEventListener("mousedown", (e) => { if (e.target.id === "so-editor") soClose(); });
$("so-editor").addEventListener("keydown", (e) => {
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); soClose(); }
  else if (e.key === "Enter" && e.target.matches("input")) { e.preventDefault(); soSave(); }
});
