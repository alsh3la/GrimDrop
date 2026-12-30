// Apps › My apps: categories of your own and the apps in them (AppCategories.cs, MyApps.cs).
"use strict";

let mine = [];                      // [{ id, name, icon, apps: [{ id, name, target, exe, icon, missing }] }]
let mineEdited = null;              // the category in the editor, null for a new one
let mineThenAdd = false;            // a new category goes on to choosing its apps
let mineAdd = null;                 // choosing apps: { id, apps: null while they are read, ticked: Set of targets }

const MINE_IDEAS = [["Video editing", "film"], ["Tools and utilities", "toolbox"], ["Photo and design", "brush"], ["Music and audio", "music"]];
const mineCategory = (id) => mine.find((c) => c.id === id);
const mineTile = (id) => { for (const c of mine) { const app = c.apps.find((a) => a.id === id); if (app) return [app, c]; } return [null, null]; };

function appsTab(tab) {
  document.querySelectorAll("#ap-tabs .tab").forEach((t) => { t.classList.toggle("active", t.dataset.tab === tab); t.setAttribute("aria-selected", t.dataset.tab === tab); });
  document.querySelectorAll("#page-apps .tab-panel").forEach((p) => p.classList.toggle("hidden", p.dataset.panel !== tab));
}
$("ap-tabs").addEventListener("click", (e) => { const t = e.target.closest(".tab"); if (t) appsTab(t.dataset.tab); });

function renderCategories(m) {
  mine = m.list;
  drawCategories();
  if (mineAdd) drawChoices();
}

function drawCategories() {
  const ideas = MINE_IDEAS.filter(([name]) => !mine.some((c) => c.name.toLowerCase() === name.toLowerCase()));
  $("mine-ideas").classList.toggle("hidden", mine.length > 1 || !ideas.length);
  $("mine-ideas").innerHTML = `<span class="row-sub">Start with</span>${ideas.map(([name, icon]) => `<button class="btn small" data-idea="${esc(name)}">${groupIcon(icon)}${esc(name)}</button>`).join("")}`;
  fillList($("mine-list"), mine.map((c) => `<section class="mine-cat" aria-label="${esc(c.name)}">
      <div class="mine-head">
        ${groupIcon(c.icon)}<h2 dir="auto">${esc(c.name)}</h2><span class="row-sub">${c.apps.length || ""}</span>
        <button class="btn small" data-add="${c.id}" aria-label="Add apps to ${esc(c.name)}">Add apps</button>
        <button class="icon-btn" data-more="${c.id}" title="Change ${esc(c.name)}">${MINE_MORE}</button>
      </div>
      ${c.apps.length ? `<div class="mine-apps">${c.apps.map((a) => `<button class="mine-app${a.missing ? " gone" : ""}" data-app="${a.id}" title="${esc(a.name)}">
          ${appIcon(a)}<span class="mine-name" dir="auto">${esc(a.name)}</span>${a.missing ? '<span class="mine-gone">Not found</span>' : ""}</button>`).join("")}</div>`
        : '<div class="mine-none">No apps yet. Add the ones Grim finds, or pick an .exe.</div>'}
    </section>`).join("") || `<div class="card clip-empty">Make a category, such as Video editing, and put your apps in it. One click opens them, portable apps too.</div>`);
}
const MINE_MORE = '<svg viewBox="0 0 24 24"><path d="M5.5 12h.01M12 12h.01M18.5 12h.01" stroke-width="2.6"/></svg>';

// MARK: Menus

/** The shared menu, next to the mouse or, from the keyboard, under what was pressed. */
function mineMenu(e, title, items) {
  menu.innerHTML = `<div class="menu-title"></div>${items.map((it, i) => (it ? `<button data-i="${i}"${it.danger ? ' class="danger"' : ""}>${esc(it.text)}</button>` : "<hr>")).join("")}`;
  menu.firstChild.textContent = title;
  menu.querySelectorAll("button").forEach((b) => (b.onclick = () => { hideMenu(); items[b.dataset.i].run(); }));
  menu.style.minWidth = "";
  menu.classList.remove("hidden");
  const r = e.target.closest("button").getBoundingClientRect(), mouse = e.clientX || e.clientY;
  menu.style.left = Math.max(8, Math.min(mouse ? e.clientX : r.left, innerWidth - menu.offsetWidth - 8)) + "px";
  menu.style.top = Math.max(8, Math.min(mouse ? e.clientY : r.bottom + 4, innerHeight - menu.offsetHeight - 8)) + "px";
  menu.querySelector("button").focus({ focusVisible: false });
}

function categoryMenu(e, c) {
  const at = mine.indexOf(c);
  mineMenu(e, c.name, [
    { text: "Name and icon…", run: () => openCategory(c) },
    at > 0 && { text: "Move up", run: () => send("apCatMove", { id: c.id, by: -1 }) },
    at < mine.length - 1 && { text: "Move down", run: () => send("apCatMove", { id: c.id, by: 1 }) },
    null,
    { text: "Delete category", danger: true, run: async () => {
      if (!c.apps.length || await ask(`Delete “${c.name}”?`, "Only the category goes away. Its apps stay on your PC.", "Delete", true)) send("apCatRemove", { id: c.id });
    } },
  ].filter((it) => it !== false));
}

function appMenu(e, a, c) {
  mineMenu(e, a.name, [
    !a.missing && { text: "Open", run: () => openMine(a) },
    !a.missing && a.exe && { text: "Open as administrator", run: () => openMine(a, true) },
    !a.missing && a.exe && { text: "Show its folder", run: () => send("apMineFolder", { id: a.id }) },
    (a.exe || a.missing) && { text: a.missing ? "Pick its .exe…" : "Pick another .exe…", run: () => send("apMineExe", { id: a.id }) },
    { text: "Rename…", run: () => openRename(a) },
    ...mine.filter((o) => o !== c).slice(0, 10).map((o) => ({ text: `Move to ${o.name}`, run: () => send("apMineMove", { id: a.id, to: o.id }) })),
    null,
    { text: "Remove from this category", danger: true, run: () => send("apMineRemove", { id: a.id }) },
  ].filter((it) => it !== false));
}

function openMine(a, admin = false) {
  toast(`Opening ${a.name}…`);
  send("apOpen", { id: a.id, admin });
}

$("mine-list").addEventListener("click", (e) => {
  const b = e.target.closest("button");
  if (!b) return;
  if (b.dataset.add) openChoices(b.dataset.add);
  else if (b.dataset.more) { e.stopPropagation(); categoryMenu(e, mineCategory(b.dataset.more)); }
  else {
    const [a, c] = mineTile(b.dataset.app);
    if (a?.missing) { e.stopPropagation(); appMenu(e, a, c); }
    else if (a) openMine(a);
  }
});
$("mine-list").addEventListener("contextmenu", (e) => {
  const b = e.target.closest("[data-app]");
  if (!b) return;
  e.preventDefault();
  appMenu(e, ...mineTile(b.dataset.app));
});

// MARK: A category's name and icon, an app's name

let mineRenamed = null;             // the app whose name is in the editor
$("mc-icons").innerHTML = Object.entries(GROUP_ICONS).map(([id, [name]]) => `<button data-icon="${id}" title="${name}" aria-label="${name}">${groupIcon(id)}</button>`).join("");

function markCategoryIcon(icon) {
  $("mc-icons").querySelectorAll("button").forEach((b) => { b.classList.toggle("active", b.dataset.icon === icon); b.setAttribute("aria-pressed", b.dataset.icon === icon); });
}
function openCategory(c) {
  [mineEdited, mineRenamed] = [c, null];
  mineThenAdd = !c;
  $("mc-head").textContent = c ? "Change category" : "New category";
  $("mc-name").value = c?.name || "";
  $("mc-name").maxLength = 40;
  markCategoryIcon(c?.icon || "folder");
  showNameDialog(true);
}
function openRename(a) {
  mineRenamed = a;
  $("mc-head").textContent = "Rename app";
  $("mc-name").value = a.name;
  $("mc-name").maxLength = 80;
  showNameDialog(false);
}
function showNameDialog(withIcon) {
  $("mc-look").classList.toggle("hidden", !withIcon);
  categoryProblem("");
  $("mc-editor").classList.remove("hidden");
  $("mc-name").focus();
  $("mc-name").select();
}
function closeCategory() { $("mc-editor").classList.add("hidden"); mineThenAdd = false; $("mine-new").focus(); }
function categoryProblem(text) { $("mc-problem").textContent = text; $("mc-problem").classList.toggle("hidden", !text); }
function saveCategory() {
  const name = $("mc-name").value;
  if (!mineRenamed) { send("apCatPut", { id: mineEdited?.id || "", name, icon: $("mc-icons").querySelector(".active")?.dataset.icon || "folder" }); return; }
  if (!name.trim()) { categoryProblem("Give the app a name."); return; }
  send("apMineName", { id: mineRenamed.id, name });
  closeCategory();
}
function categorySaved(m) {
  if (m.problem) { if ($("mc-editor").classList.contains("hidden")) toast(m.problem); else categoryProblem(m.problem); return; }
  const add = mineThenAdd;
  closeCategory();
  if (add) openChoices(m.id);
}
$("mc-icons").addEventListener("click", (e) => { const b = e.target.closest("[data-icon]"); if (b) markCategoryIcon(b.dataset.icon); });
$("mc-no").onclick = closeCategory;
$("mc-yes").onclick = saveCategory;
$("mc-editor").addEventListener("keydown", (e) => {
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closeCategory(); }
  else if (e.key === "Enter" && e.target.id === "mc-name") { e.preventDefault(); saveCategory(); }
});
$("mine-new").onclick = () => openCategory(null);
$("mine-ideas").addEventListener("click", (e) => {
  const b = e.target.closest("[data-idea]"), idea = b && MINE_IDEAS.find(([name]) => name === b.dataset.idea);
  if (!idea) return;
  mineThenAdd = true;
  send("apCatPut", { id: "", name: idea[0], icon: idea[1] });
});

// MARK: Choosing apps

function openChoices(id) {
  mineAdd = { id, apps: null, ticked: new Set() };
  $("ma-search").value = "";
  $("ma-editor").classList.remove("hidden");
  drawChoices();
  $("ma-search").focus();
  send("apStart");
}
function closeChoices() { $("ma-editor").classList.add("hidden"); mineAdd = null; $("mine-new").focus(); }

function renderStartApps(m) { if (mineAdd) { mineAdd.apps = m.apps; drawChoices(); } }
function renderStartIcons(m) {
  if (!mineAdd?.apps) return;
  for (const a of mineAdd.apps) if (m.icons[a.target]) a.icon = m.icons[a.target];
  drawChoices();
}

function drawChoices() {
  const c = mineCategory(mineAdd.id);
  $("ma-head").textContent = c ? `Add apps to ${c.name}` : "Add apps";
  const inside = new Set((c?.apps || []).map((a) => a.target.toLowerCase()));
  const words = $("ma-search").value.trim().toLowerCase().split(/\s+/).filter(Boolean);
  const list = (mineAdd.apps || []).filter((a) => words.every((w) => a.name.toLowerCase().includes(w)));
  fillList($("ma-list"), list.map((a) => {
    const there = inside.has(a.target.toLowerCase());
    return `<label class="lf-row ma-row${there ? " there" : ""}">
      <input type="checkbox" data-target="${esc(a.target)}"${there || mineAdd.ticked.has(a.target) ? " checked" : ""}${there ? " disabled" : ""}>
      ${appIcon(a)}<span class="app-body"><span class="app-name" dir="auto">${esc(a.name)}</span></span>${there ? '<span class="row-sub">Added</span>' : ""}</label>`;
  }).join("") || (mineAdd.apps ? '<div class="row row-sub">Grim doesn\'t find it. Pick its .exe below.</div>' : '<div class="row row-sub ap-look"><span class="spinner"></span><span>Looking for your apps…</span></div>'));
  // The list keeps its boxes when nothing in it is new, so they are set here too.
  $("ma-list").querySelectorAll("input:not(:disabled)").forEach((b) => (b.checked = mineAdd.ticked.has(b.dataset.target)));
  const n = mineAdd.ticked.size;
  $("ma-yes").disabled = !n;
  $("ma-yes").textContent = n > 1 ? `Add ${n} apps` : "Add";
}
$("ma-search").addEventListener("input", drawChoices);
$("ma-list").addEventListener("change", (e) => {
  const target = e.target.dataset.target;
  if (!target) return;
  if (e.target.checked) mineAdd.ticked.add(target); else mineAdd.ticked.delete(target);
  drawChoices();
});
$("ma-exe").onclick = () => send("apAddExe", { id: mineAdd.id });
$("ma-no").onclick = closeChoices;
$("ma-yes").onclick = () => {
  const { id, ticked, apps: all } = mineAdd;
  send("apAdd", { id, apps: all.filter((a) => ticked.has(a.target)).map((a) => ({ name: a.name, target: a.target })) });
  closeChoices();
};
$("ma-editor").addEventListener("keydown", (e) => {
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closeChoices(); }
});
drawCategories();
