// Text shortcuts: the page. What they do is in TextShortcuts.cs, the keyboard in TextShortcutKeys.cs.
"use strict";

let ts = { on: true, items: [] };
let tsOld = null;                  // the shortcut in the editor, null for a new one

const TS_IDEAS = [[";mail", "My email", "name@example.com"], [";date", "Today's date", "{date}"], [";thanks", "A reply", "Hi {cursor},\n\nThanks for your message. I'll get back to you soon.\n"]];

function renderShortcuts(m) {
  if (m) ts = m;
  $("ts-on").checked = ts.on;
  const words = $("ts-search").value.trim().toLowerCase();
  const shown = ts.items.filter((i) => (i.keys + "\n" + i.text).toLowerCase().includes(words));
  $("ts-search").classList.toggle("hidden", ts.items.length < 6);
  $("ts-list").innerHTML = shown.map((i) => `<div class="lf-row ts-row" data-keys="${esc(i.keys)}">
      <span class="hotkey" dir="auto">${esc(i.keys)}</span>
      <span class="app-body ts-body" dir="auto">${esc(i.text)}</span>
      <button class="icon-btn" data-remove title="Delete ${esc(i.keys)}">${icons.trash}</button>
    </div>`).join("") || (ts.items.length ? '<div class="row row-sub">Nothing matches.</div>' : `<div class="row"><div>
      <div class="row-title">No shortcuts yet</div>
      <div class="row-sub">Start with one of these, or add your own.</div></div>
      <div class="btn-row">${TS_IDEAS.map(([keys, name], i) => `<button class="btn small" data-idea="${i}">${esc(keys)} · ${esc(name)}</button>`).join("")}</div></div>`);
}

function tsOpen(item, isNew = !item) {
  tsOld = isNew ? null : item.keys;
  $("ts-head").textContent = isNew ? "New shortcut" : "Change shortcut";
  $("ts-keys").value = item?.keys || ";";
  $("ts-text").value = item?.text || "";
  tsProblem("");
  $("ts-editor").classList.remove("hidden");
  const box = item ? $("ts-text") : $("ts-keys");
  box.focus();
  box.setSelectionRange(box.value.length, box.value.length);
}
function tsClose() { $("ts-editor").classList.add("hidden"); $("ts-add").focus(); }
function tsProblem(text) { $("ts-problem").textContent = text; $("ts-problem").classList.toggle("hidden", !text); }
function tsSave() { send("tsPut", { old: tsOld || "", keys: $("ts-keys").value, text: $("ts-text").value }); }
function shortcutSaved(m) { if (m.problem) tsProblem(m.problem); else tsClose(); }

$("ts-on").addEventListener("change", (e) => send("tsOn", { on: e.target.checked }));
$("ts-search").addEventListener("input", () => renderShortcuts());
$("ts-add").onclick = () => tsOpen(null);
$("ts-list").addEventListener("click", async (e) => {
  const idea = e.target.closest("[data-idea]"), row = e.target.closest(".ts-row");
  if (idea) { const [keys, , text] = TS_IDEAS[idea.dataset.idea]; tsOpen({ keys, text }, true); return; }
  const item = row && ts.items.find((i) => i.keys === row.dataset.keys);
  if (!item) return;
  if (!e.target.closest("[data-remove]")) tsOpen(item);
  else if (await ask(`Delete ${item.keys}?`, "The text it types is deleted with it.", "Delete", true)) send("tsRemove", { keys: item.keys });
});
$("ts-insert").addEventListener("click", (e) => {
  const b = e.target.closest("[data-insert]"), box = $("ts-text");
  if (!b) return;
  if (b.dataset.insert === "{cursor}") box.value = box.value.replaceAll("{cursor}", "");      // there is one cursor
  box.setRangeText(b.dataset.insert, box.selectionStart, box.selectionEnd, "end");
  box.focus();
});
$("ts-no").onclick = tsClose;
$("ts-yes").onclick = tsSave;
$("ts-editor").addEventListener("keydown", (e) => {
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); tsClose(); }
  else if (e.key === "Enter" && (e.ctrlKey || e.target.id === "ts-keys")) { e.preventDefault(); tsSave(); }
});
renderShortcuts();
