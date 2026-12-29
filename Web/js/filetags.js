// Tags, favorites and collections in the Files page.
"use strict";

const FL_COLORS = [["#8B7CF6", "Violet"], ["#60A5FA", "Blue"], ["#2DD4BF", "Teal"], ["#4ADE80", "Green"], ["#FBBF24", "Yellow"], ["#FB923C", "Orange"], ["#F87171", "Red"], ["#F472B6", "Pink"], ["#94A3B8", "Gray"]];

// MARK: Tags

flMenuParts.push(({ n, rows }) => {
  if (!n) return [];
  const starred = rows.length && rows.every((f) => f.star);
  return [null, { text: starred ? "Remove from favorites" : "Add to favorites", key: "Ctrl+D", run: () => flDo("flStar", { on: !starred }) }, { text: "Tags…", run: () => flTagMenu() }];
});
function flTagMenu() {
  const rows = flChosenRows(), r = $("fl-more").getBoundingClientRect();
  flMenu(r.left, r.top - 260, [
    ...(fl?.tags || []).map((t) => { const on = rows.length > 0 && rows.every((f) => f.tags?.some((x) => x.toLowerCase() === t.name.toLowerCase())); return { text: t.name, icon: `<i class="fl-dot" data-c="${esc(t.color)}"></i>`, on, run: () => flDo("flTag", { tag: t.name, on: !on }) }; }),
    ...(fl?.tags?.length ? [null] : []),
    { text: "New tag…", run: async () => { const ids = [...flList.chosen], t = await flTagEdit(); if (t) send("flTag", { ids, tag: t.name, on: true }); } },
  ]);
}
async function flTagEdit(was = null) {
  const old = was !== null && fl?.tags?.find((t) => t.name === was);
  const used = (name) => (fl?.tags || []).some((t) => t.name.toLowerCase() === name.toLowerCase() && t.name !== was);
  const t = await flAsk({ title: old ? "Edit tag" : "New tag", text: old ? "" : "Tags are kept by Grim. The files themselves don’t change.", value: was || "", action: old ? "Save" : "Make tag", colors: FL_COLORS, color: old?.color, canDelete: !!old,
    check: (name) => (name.length > 40 ? "Use at most 40 letters." : used(name) ? "There is already a tag with this name." : "") });
  if (t === "delete") {
    if (await ask(`Delete the tag “${was}”?`, "It is taken off every file. The files stay as they are.", "Delete", true)) { send("flTagDelete", { name: was }); flCloseView(); }
    return null;
  }
  if (!t) return null;
  send("flTagSave", { was, name: t.name, color: t.color });
  if (old && flList.view === "tag:" + was && t.name !== was) flOpenView("tag:" + t.name);
  return t;
}
$("fl-tag-new").onclick = () => flTagEdit();
$("fl-scroll").addEventListener("keydown", (e) => {
  if (e.ctrlKey && !e.shiftKey && e.key.toLowerCase() === "d" && flList.chosen.size) { e.preventDefault(); const rows = flChosenRows(); flDo("flStar", { on: !rows.every((f) => f.star) }); }
});

// MARK: Collections

const flc = { id: "", icon: "folder", tests: [] };
// What → its name, how it can be compared, and how its value is given.
const FLC = {
  kind: ["Kind", [["is", "is"], ["not", "is not"]], "kinds"], folder: ["Folder", [["is", "is in"], ["not", "is not in"]], "folder"], size: ["Size (MB)", [["more", "more than"], ["less", "less than"]], "number"],
  age: ["Age (days)", [["less", "less than"], ["more", "more than"]], "number"], name: ["Name", [["is", "contains"], ["not", "doesn’t contain"]], "text"], device: ["Came from", [["is", "is"], ["not", "is not"]], "devices"],
  length: ["Length (minutes)", [["more", "more than"], ["less", "less than"]], "number"], tag: ["Tag", [["is", "is"], ["not", "is not"]], "tags"], favorite: ["Favorite", [["is", "yes"], ["not", "no"]], ""],
};
const flcOptions = (list, value) => list.map(([v, name]) => `<option value="${esc(v)}"${v === value ? " selected" : ""}>${esc(name)}</option>`).join("");

function flcOpen(c = null) {
  Object.assign(flc, { id: c?.id || "", icon: c?.icon || "folder", tests: (c?.tests || [{ what: "kind", is: "is", value: "picture" }]).map((t) => ({ ...t })), back: document.activeElement });
  $("flc-title").textContent = c ? "Edit collection" : "New collection";
  $("flc-name").value = c?.name || "";
  $("flc-any").value = c?.any ? "1" : "";
  $("flc-pinned").checked = c ? c.pinned : true;
  $("flc-delete").classList.toggle("hidden", !c);
  $("flc-icons").innerHTML = Object.entries(GROUP_ICONS).map(([id, [name]]) => `<button data-icon="${id}" title="${name}" aria-label="${name}">${groupIcon(id)}</button>`).join("");
  $("fl-coll").classList.remove("hidden");
  flcRender();
  $("flc-name").focus();
}
function flcClose() { $("fl-coll").classList.add("hidden"); flc.back?.focus?.(); }
function flcRender() {
  document.querySelectorAll("#flc-icons button").forEach((b) => b.classList.toggle("active", b.dataset.icon === flc.icon));
  $("flc-tests").innerHTML = flc.tests.map((t, i) => {
    const [, how, value] = FLC[t.what];
    const input = { kinds: () => `<select class="select" data-f="value" aria-label="Kind">${flcOptions(["picture", "video", "audio", "document", "archive", "app", "shots", "other"].map((k) => [k, FL_VIEWS[k][0]]), t.value)}</select>`,
      tags: () => `<select class="select" data-f="value" aria-label="Tag">${flcOptions([["", "Choose a tag"], ...(fl?.tags || []).map((x) => [x.name, x.name])], t.value)}</select>`,
      devices: () => `<select class="select" data-f="value" aria-label="Device">${flcOptions([["", "Any device"], ...(fl?.devices || []).map((d) => [d, d])], t.value)}</select>`,
      folder: () => `<button class="btn small" data-pick title="${esc(t.value)}">${esc(t.value ? flWhere(t.value) : "Choose a folder…")}</button>`,
      number: () => `<input class="search" type="number" min="0" data-f="value" value="${esc(t.value)}" aria-label="${FLC[t.what][0]}">`, text: () => `<input class="search" data-f="value" value="${esc(t.value)}" dir="auto" aria-label="Text">` }[value]?.() || "";
    return `<div class="flc-test" data-i="${i}"><select class="select" data-f="what" aria-label="Condition">${flcOptions(Object.entries(FLC).map(([k, v]) => [k, v[0]]), t.what)}</select><select class="select" data-f="is" aria-label="How">${flcOptions(how, t.is)}</select>${input}<button class="icon-btn" data-drop title="Remove this condition" aria-label="Remove this condition">${icons.x}</button></div>`;
  }).join("");
  $("flc-add").disabled = flc.tests.length >= 20;
  flcCount();
}
const flcReady = () => flc.tests.filter((t) => t.value !== "" || ["favorite", "device"].includes(t.what));
function flcCount() {
  clearTimeout(flcCount.t);
  flcCount.t = setTimeout(() => { flc.token = (flc.token || 0) + 1; send("flCount", { token: flc.token, view: "all", any: $("flc-any").value === "1", tests: flcReady() }); }, 150);
}
function renderFileCount(m) { if (m.token === flc.token) $("flc-count").textContent = `${flCount(m.count)} now`; }
$("flc-tests").addEventListener("input", (e) => {
  const t = flc.tests[e.target.closest(".flc-test")?.dataset.i], f = e.target.dataset.f;
  if (!t || !f) return;
  t[f] = e.target.value;
  if (f !== "what") { flcCount(); return; }
  t.is = FLC[t.what][1][0][0];
  t.value = { kind: "picture", size: "100", age: "7", length: "10" }[t.what] || "";
  flcRender();
});
$("flc-tests").addEventListener("click", (e) => {
  const i = Number(e.target.closest(".flc-test")?.dataset.i);
  if (e.target.closest("[data-drop]")) { flc.tests.splice(i, 1); flcRender(); }
  else if (e.target.closest("[data-pick]")) { flc.picking = i; send("flPickFolder"); }
});
function renderFilePicked(m) { if (flc.tests[flc.picking]) { flc.tests[flc.picking].value = m.path; flcRender(); } }
$("flc-add").onclick = () => { flc.tests.push({ what: "kind", is: "is", value: "picture" }); flcRender(); $("flc-tests").lastElementChild.querySelector("select").focus(); };
$("flc-any").onchange = flcCount;
$("flc-icons").onclick = (e) => { const b = e.target.closest("[data-icon]"); if (b) { flc.icon = b.dataset.icon; flcRender(); } };
$("flc-places").onclick = () => { flcClose(); flPlaces(true); };
$("flc-no").onclick = flcClose;
$("flc-yes").onclick = () => {
  const name = $("flc-name").value.trim();
  if (!name || !flcReady().length) { $("flc-count").textContent = name ? "Add a condition first." : "Give it a name first."; (name ? $("flc-add") : $("flc-name")).focus(); return; }
  send("flCollSave", { id: flc.id, name, icon: flc.icon, pinned: $("flc-pinned").checked, any: $("flc-any").value === "1", tests: flcReady() });
  flcClose();
  if (flList.view === "c:" + flc.id) setTimeout(() => flReset(), 200);
};
$("flc-delete").onclick = async () => {
  flcClose();
  if (await ask("Delete this collection?", "The files in it stay where they are.", "Delete", true)) { send("flCollDelete", { id: flc.id }); if (flList.view === "c:" + flc.id) flCloseView(); }
};
$("fl-coll-new").onclick = () => flcOpen();
$("fl-coll").addEventListener("mousedown", (e) => { if (e.target.id === "fl-coll") flcClose(); });
$("fl-coll").addEventListener("keydown", (e) => { if (e.key === "Escape") { e.stopPropagation(); flcClose(); } });
