// The sidebar's order and groups: tree view, and editing (drag to move, name and icon of a group).
// Saved by Grim in settings.json (SidebarLayout.cs) and remembered here, so the first paint is already right.
"use strict";

// MARK: Layout

// A page's name, or { id, name, icon, open, items: [page names] }. Groups don't go inside groups.
const NAV_DEFAULT = [...document.querySelectorAll(".nav-item")].map((b) => b.dataset.page);
const ADDON_PAGE = /^addon-[a-z][a-z0-9-]{1,39}$/;       // the page of an add-on: its button comes and goes (addons.js), its place is remembered
const navButtons = Object.fromEntries([...document.querySelectorAll(".nav-item")].map((b) => [b.dataset.page, b]));
const nav = document.querySelector(".nav");
const MAX_GROUPS = 20, MAX_GROUP_NAME = 24;

const GROUP_ICONS = {
  folder: ["Folder", '<path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>'],
  grid: ["Grid", '<rect x="3.5" y="3.5" width="7.5" height="7.5" rx="2.2"/><rect x="13" y="3.5" width="7.5" height="7.5" rx="2.2"/><rect x="3.5" y="13" width="7.5" height="7.5" rx="2.2"/><rect x="13" y="13" width="7.5" height="7.5" rx="2.2"/>'],
  list: ["List", '<path d="M4 6h9M4 12h16M4 18h16"/>'],
  star: ["Star", '<path d="m12 3.5 2.6 5.4 5.9.8-4.3 4.1 1.1 5.9-5.3-2.9-5.3 2.9 1.1-5.9L3.5 9.7l5.9-.8z"/>'],
  heart: ["Heart", '<path d="M12 20S3.5 15 3.5 9A4.5 4.5 0 0 1 12 7a4.5 4.5 0 0 1 8.5 2c0 6-8.5 11-8.5 11z"/>'],
  bookmark: ["Bookmark", '<path d="M6.5 4h11v16.5L12 16.5l-5.5 4z"/>'],
  flag: ["Flag", '<path d="M5 21V4h12l-2 4.5 2 4.5H5"/>'],
  bolt: ["Bolt", '<path d="M13 2 4 14h7l-1 8 9-12h-7z"/>'],
  game: ["Game", '<rect x="2.5" y="6.5" width="19" height="11" rx="5.5"/><path d="M6.5 12h4M8.5 10v4M15 13h.01M17.5 11h.01"/>'],
  music: ["Music", '<path d="M9 18V5l11-2v13"/><circle cx="6" cy="18" r="3"/><circle cx="17" cy="16" r="3"/>'],
  mic: ["Microphone", '<rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/>'],
  chat: ["Chat", '<path d="M4 5h16v11H10l-5 4v-4H4z"/>'],
  bot: ["Bot", '<rect x="4" y="8" width="16" height="11" rx="3"/><path d="M12 8V4M9 13h.01M15 13h.01"/>'],
  wrench: ["Wrench", '<path d="M14.7 6.3a4 4 0 0 0-5.4 5.4l-6 6a1.4 1.4 0 0 0 2 2l6-6a4 4 0 0 0 5.4-5.4l-2.5 2.5-2-.5-.5-2z"/>'],
  sliders: ["Sliders", '<path d="M4 7h9M17 7h3M4 17h3M11 17h9"/><circle cx="15" cy="7" r="2"/><circle cx="9" cy="17" r="2"/>'],
  code: ["Code", '<path d="m8 7-5 5 5 5M16 7l5 5-5 5"/>'],
  branch: ["Branch", '<circle cx="6" cy="6" r="2.2"/><circle cx="6" cy="18" r="2.2"/><circle cx="18" cy="8" r="2.2"/><path d="M6 8.2v7.6M18 10.2c0 4-6 3-10.6 6.4"/>'],
  chip: ["Chip", '<rect x="6" y="6" width="12" height="12" rx="2"/><path d="M9.5 6V3M14.5 6V3M9.5 21v-3M14.5 21v-3M6 9.5H3M6 14.5H3M21 9.5h-3M21 14.5h-3"/>'],
  monitor: ["Monitor", '<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M12 16v4M8 20h8"/>'],
  phone: ["Phone", '<rect x="7" y="2.5" width="10" height="19" rx="2.5"/><path d="M11 18.5h2"/>'],
  share: ["Send", '<path d="M12 16V4m0 0-4.5 4.5M12 4l4.5 4.5"/><path d="M4 15v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3"/>'],
  cloud: ["Cloud", '<path d="M7 18.5a4 4 0 0 1-.5-8 5.5 5.5 0 0 1 10.7-.5A4.3 4.3 0 0 1 17 18.5z"/>'],
  globe: ["Globe", '<circle cx="12" cy="12" r="8.5"/><path d="M3.5 12h17M12 3.5c5 5 5 12 0 17M12 3.5c-5 5-5 12 0 17"/>'],
  shield: ["Shield", '<path d="m12 3 7.5 3v5.5c0 4.5-3 7.7-7.5 9.5-4.5-1.8-7.5-5-7.5-9.5V6z"/>'],
  clock: ["Clock", '<circle cx="12" cy="12" r="8.5"/><path d="M12 7v5l3.5 2"/>'],
  calendar: ["Calendar", '<rect x="4" y="5" width="16" height="15" rx="2"/><path d="M4 10h16M8.5 3v4M15.5 3v4"/>'],
  image: ["Picture", '<rect x="3.5" y="4.5" width="17" height="15" rx="2"/><circle cx="8.5" cy="9.5" r="1.5"/><path d="m4 17 5-4 3 2.5 4-4.5 4.5 5"/>'],
  film: ["Film", '<rect x="3.5" y="4.5" width="17" height="15" rx="2"/><path d="M8 4.5v15M16 4.5v15M3.5 9.5H8M3.5 14.5H8M16 9.5h4.5M16 14.5h4.5"/>'],
  scissors: ["Scissors", '<circle cx="6" cy="6.5" r="2.7"/><circle cx="6" cy="17.5" r="2.7"/><path d="M8.3 8 20 17M8.3 16 20 7"/>'],
  brush: ["Brush", '<path d="M20 4 10.5 13.5M9 13a3.5 3.5 0 0 1 2 2c0 3-2.5 4.5-7.5 4.5 1.8-1.2 1.5-2.5 1.8-3.8A3.2 3.2 0 0 1 9 13z"/>'],
  camera: ["Camera", '<path d="M4 7.5h3.5L9 5h6l1.5 2.5H20a1 1 0 0 1 1 1V18a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V8.5a1 1 0 0 1 1-1z"/><circle cx="12" cy="13" r="3.5"/>'],
  toolbox: ["Toolbox", '<rect x="3" y="8" width="18" height="11.5" rx="2"/><path d="M8.5 8V5.5a1 1 0 0 1 1-1h5a1 1 0 0 1 1 1V8M3 13h18M9 11.5v3M15 11.5v3"/>'],
  terminal: ["Terminal", '<rect x="3" y="4.5" width="18" height="15" rx="2"/><path d="m7 9.5 3 2.5-3 2.5M12.5 15H17"/>'],
  lock: ["Lock", '<rect x="5" y="10.5" width="14" height="9.5" rx="2"/><path d="M8 10.5V8a4 4 0 0 1 8 0v2.5"/>'],
  book: ["Book", '<path d="M12 6.5C10 5 7 4.5 4 5v13.5c3-.5 6 0 8 1.5 2-1.5 5-2 8-1.5V5c-3-.5-6 0-8 1.5zM12 6.5V20"/>'],
};
const groupIcon = (name) => `<svg viewBox="0 0 24 24" aria-hidden="true">${(GROUP_ICONS[name] || GROUP_ICONS.folder)[1]}</svg>`;

let navLayout = [];
let navFromApp = null;                       // the text Grim sent last

/** Any saved text → a layout with every page exactly once. */
function parseLayout(text) {
  let items = null;
  try { items = JSON.parse(text || "null")?.items; } catch {}
  if (!Array.isArray(items)) return navPages();
  const left = new Set(NAV_DEFAULT), ids = new Set(), out = [];
  Object.keys(navButtons).forEach((p) => left.add(p));
  const gone = new Set();
  const take = (p) => typeof p === "string" && (left.delete(p) || (!navButtons[p] && ADDON_PAGE.test(p) && !gone.has(p) && !!gone.add(p)));
  for (const e of items) {
    if (take(e)) out.push(e);
    else if (e && typeof e === "object" && Array.isArray(e.items) && ids.size < MAX_GROUPS) {
      const id = typeof e.id === "string" && e.id && !ids.has(e.id) ? e.id : newGroupId(ids);
      ids.add(id);
      out.push({ id, name: groupName(e.name), icon: Object.hasOwn(GROUP_ICONS, e.icon) ? e.icon : "folder", open: e.open !== false, items: e.items.filter(take) });
    }
  }
  // Pages this layout doesn't know (a newer Grim) go above Settings.
  const at = out.indexOf("settings");
  out.splice(at < 0 ? out.length : at, 0, ...left);
  return out;
}
function newGroupId(taken) { let n = 1; while (taken.has("g" + n)) n++; return "g" + n; }
function groupName(name) { return (typeof name === "string" ? name.trim().slice(0, MAX_GROUP_NAME) : "") || "Group"; }
const isGroup = (e) => typeof e === "object";
const groupById = (id) => navLayout.find((e) => isGroup(e) && e.id === id);
const listOf = (group) => (group ? groupById(group).items : navLayout);
/** Pages in the order they are shown: Ctrl+1…9 and search use it. */
const navOrder = () => navLayout.flatMap((e) => (isGroup(e) ? e.items : [e])).filter((p) => navButtons[p]);
/** The pages as they come: an add-on's before Settings. */
const navPages = () => [...NAV_DEFAULT.slice(0, -1), ...Object.keys(navButtons).filter((p) => ADDON_PAGE.test(p)), NAV_DEFAULT.at(-1)];

/** An add-on's page came (with its button) or went (without). */
function navAddOn(page, button) {
  if (button) navButtons[page] = button; else delete navButtons[page];
  if (button && !navLayout.some((e) => e === page || (isGroup(e) && e.items.includes(page)))) {
    const at = navLayout.indexOf("settings");
    navLayout.splice(at < 0 ? navLayout.length : at, 0, page);
  }
  renderNav();
}

function layoutText() {
  const pages = navPages(), shown = navLayout.filter((e) => isGroup(e) || navButtons[e]);
  const plain = shown.length === pages.length && shown.every((e, i) => e === pages[i]);
  return plain ? "" : JSON.stringify({ v: 1, items: navLayout });
}
function saveLayout() {
  const text = layoutText();
  try { localStorage.setItem("navLayout", text); } catch {}
  send("set", { key: "sidebar", value: text });
  renderNav();
}
/** From Grim's state. States already on their way when something was moved still carry the old text: only a new one counts. */
function layoutFromApp(text) {
  if (typeof text !== "string" || text === navFromApp || navDrag) return;
  navFromApp = text;
  if (text === layoutText()) return;
  navLayout = parseLayout(text);
  try { localStorage.setItem("navLayout", text); } catch {}
  closeGroupEditor();
  renderNav();
}

// MARK: Drawing

function renderNav() {
  const focused = nav.contains(document.activeElement) ? document.activeElement : null;
  const focusedGroup = focused?.closest(".group-head")?.parentElement.dataset.group;
  const focusedEdit = focused?.classList.contains("group-edit");
  nav.replaceChildren(...navLayout.map((e) => (isGroup(e) ? groupElement(e) : navButtons[e] || navHole())));
  if (focusedGroup) nav.querySelector(`[data-group="${CSS.escape(focusedGroup)}"] ${focusedEdit ? ".group-edit" : ".group-btn"}`)?.focus();
  else focused?.focus();
  applySidebar();
}

/** Keeps the place of an add-on that isn't here now. */
function navHole() { const i = document.createElement("i"); i.hidden = true; return i; }

function groupElement(g) {
  const el = document.createElement("div");
  el.className = "nav-group" + (g.open ? " open" : "");
  el.dataset.group = g.id;
  el.innerHTML = `<div class="group-head">
      <button class="group-btn" aria-expanded="${g.open}">${groupIcon(g.icon)}<span></span><i class="nav-dot"></i><svg class="group-chev" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6"/></svg></button>
      <button class="group-edit" title="Name and icon"><svg viewBox="0 0 24 24"><path d="m4 20 1-4L16 5l3 3L8 19z"/></svg></button>
    </div>
    <div class="group-items"></div>`;
  el.querySelector("span").textContent = g.name;
  el.querySelector(".group-edit").setAttribute("aria-label", `Name and icon of ${g.name}`);
  const items = el.querySelector(".group-items");
  const here = g.items.filter((p) => navButtons[p]);
  if (here.length) items.append(...here.map((p) => navButtons[p]));
  else items.innerHTML = '<div class="group-empty">Drag pages here</div>';
  return el;
}

nav.addEventListener("click", (e) => {
  const id = e.target.closest(".group-head")?.parentElement.dataset.group;
  if (!id) return;
  e.stopPropagation();
  hideMenu();
  const g = groupById(id);
  if (e.target.closest(".group-edit")) { openGroupEditor(id); return; }
  if (document.documentElement.dataset.side === "mini") { openGroupMenu(g, e.target.closest(".group-head")); return; }
  g.open = !g.open;
  saveLayout();
});

/** Collapsed sidebar: a group's pages open beside its icon. */
function openGroupMenu(g, head) {
  menu.innerHTML = '<div class="menu-title"></div>';
  menu.firstChild.textContent = g.name;
  const here = g.items.filter((p) => navButtons[p]);
  for (const p of here) {
    const b = document.createElement("button");
    b.textContent = navButtons[p].querySelector("span").textContent;
    b.onclick = () => goTo(p);                              // the click then closes the menu
    menu.append(b);
  }
  if (!here.length) menu.insertAdjacentHTML("beforeend", '<div class="menu-title">No pages in this group yet.</div>');
  menu.classList.remove("hidden");
  const r = head.getBoundingClientRect();
  menu.style.minWidth = "";
  menu.style.left = r.right + 8 + "px";
  menu.style.top = Math.max(8, Math.min(r.top, innerHeight - menu.offsetHeight - 8)) + "px";
  menu.querySelector("button")?.focus();
}

// MARK: Editing

function setSideEditing(on) {
  if (on && narrow.matches) { toast("Make the window wider to edit the sidebar."); on = false; }
  endDrag(false);
  closeGroupEditor();
  sideEditing = on;
  document.documentElement.classList.toggle("side-editing", on);
  $("side-edit").checked = on;
  applySidebar();
}
narrow.addEventListener("change", () => { if (narrow.matches && sideEditing) setSideEditing(false); });
$("side-edit").addEventListener("change", (e) => setSideEditing(e.target.checked));
$("side-done").onclick = () => setSideEditing(false);
$("side-reset").onclick = async () => {
  if (!await ask("Reset the sidebar?", "Your groups are removed and every page goes back to its first place.", "Reset", true)) return;
  closeGroupEditor();
  navLayout = navPages();
  saveLayout();
};
$("side-add").onclick = (e) => {
  e.stopPropagation();
  const ids = new Set(navLayout.filter(isGroup).map((g) => g.id));
  if (ids.size >= MAX_GROUPS) { toast(`The sidebar holds up to ${MAX_GROUPS} groups.`); return; }
  const id = newGroupId(ids);
  // At the end, but Settings stays last if it is
  navLayout.splice(navLayout.at(-1) === "settings" ? -1 : navLayout.length, 0, { id, name: "New group", icon: "folder", open: true, items: [] });
  saveLayout();
  openGroupEditor(id);
};
nav.addEventListener("contextmenu", (e) => {
  e.preventDefault();
  if (narrow.matches) return;
  menu.innerHTML = `<button>${sideEditing ? "Done editing" : "Edit the sidebar"}</button>`;
  menu.firstChild.onclick = () => setSideEditing(!sideEditing);
  menu.classList.remove("hidden");
  menu.style.minWidth = "";
  menu.style.left = e.clientX + "px";
  menu.style.top = Math.min(e.clientY, innerHeight - menu.offsetHeight - 8) + "px";
});

// A group's name and icon
const groupEditor = $("group-editor");
let editedGroup = null;
$("ge-icons").innerHTML = Object.entries(GROUP_ICONS).map(([id, [name]]) => `<button data-icon="${id}" title="${name}" aria-label="${name}">${groupIcon(id)}</button>`).join("");

function openGroupEditor(id) {
  closeGroupEditor();
  const g = groupById(id);
  editedGroup = id;
  $("ge-name").value = g.name;
  markGroupIcon(g.icon);
  groupEditor.classList.remove("hidden");
  const head = nav.querySelector(`[data-group="${CSS.escape(id)}"] .group-head`);
  head.scrollIntoView({ block: "nearest" });
  const r = head.getBoundingClientRect();
  groupEditor.style.left = r.right + 10 + "px";
  groupEditor.style.top = Math.max(8, Math.min(r.top, innerHeight - groupEditor.offsetHeight - 8)) + "px";
  $("ge-name").focus();
  $("ge-name").select();
}
function closeGroupEditor() {
  if (!editedGroup) return;
  const g = groupById(editedGroup), name = groupName($("ge-name").value);
  editedGroup = null;
  groupEditor.classList.add("hidden");
  if (g && g.name !== name) { g.name = name; saveLayout(); }
}
function markGroupIcon(icon) {
  $("ge-icons").querySelectorAll("button").forEach((b) => {
    b.classList.toggle("active", b.dataset.icon === icon);
    b.setAttribute("aria-pressed", b.dataset.icon === icon);
  });
}
$("ge-icons").addEventListener("click", (e) => {
  const b = e.target.closest("[data-icon]"), g = groupById(editedGroup);
  if (!b || !g) return;
  g.icon = b.dataset.icon;
  g.name = groupName($("ge-name").value);
  markGroupIcon(g.icon);
  saveLayout();
});
$("ge-name").addEventListener("keydown", (e) => { if (e.key === "Enter") closeGroupEditor(); });
$("ge-remove").onclick = () => {                             // its pages stay, where the group was
  const at = navLayout.findIndex((e) => isGroup(e) && e.id === editedGroup);
  closeGroupEditor();
  if (at < 0) return;
  navLayout.splice(at, 1, ...navLayout[at].items);
  saveLayout();
};
document.addEventListener("pointerdown", (e) => { if (editedGroup && !groupEditor.contains(e.target)) closeGroupEditor(); });
document.addEventListener("keydown", (e) => {
  if (e.key !== "Escape") return;
  if (navDrag) endDrag(false);
  else closeGroupEditor();
});

// MARK: Moving

/** Moves a page or group: from and to are { group: id or null, index }. */
function moveEntry(from, to) {
  const [entry] = listOf(from.group).splice(from.index, 1);
  const index = from.group === to.group && from.index < to.index ? to.index - 1 : to.index;
  listOf(to.group).splice(index, 0, entry);
  if (to.group) groupById(to.group).open = true;
  saveLayout();
}
/** Where the page or group of this element is now. */
function placeOf(el) {
  const page = el.closest(".nav-item")?.dataset.page;
  if (!page) {
    const id = el.closest(".group-btn")?.closest(".nav-group").dataset.group;
    return id ? { group: null, index: navLayout.indexOf(groupById(id)), whole: true } : null;
  }
  const g = navLayout.find((e) => isGroup(e) && e.items.includes(page));
  return { group: g ? g.id : null, index: (g ? g.items : navLayout).indexOf(page), whole: false };
}

// With the keyboard: Alt+↑ and Alt+↓ move what is selected, into and out of open groups too.
nav.addEventListener("keydown", (e) => {
  if (!sideEditing || !e.altKey || (e.key !== "ArrowUp" && e.key !== "ArrowDown")) return;
  const from = placeOf(e.target);
  if (!from) return;
  e.preventDefault();
  const down = e.key === "ArrowDown", list = listOf(from.group);
  const next = from.index + (down ? 1 : -1);
  if (next >= 0 && next < list.length) {
    const other = list[next];
    if (!from.whole && isGroup(other) && other.open) moveEntry(from, { group: other.id, index: down ? 0 : other.items.length });
    else moveEntry(from, { group: from.group, index: down ? next + 1 : next });
  } else if (from.group) {
    const at = navLayout.indexOf(groupById(from.group));
    moveEntry(from, { group: null, index: down ? at + 1 : at });
  }
});

// With the mouse. Pointer events, not HTML drag and drop: that one is for files dropped on Grim.
let navDrag = null;                          // { from, el, x, y, on, ghost, to }
let navDragged = false;                      // the click after a drag isn't a click

nav.addEventListener("pointerdown", (e) => {
  if (!sideEditing || e.button !== 0 || navDrag) return;
  const from = placeOf(e.target);
  if (!from) return;
  navDrag = { from, el: e.target.closest(from.whole ? ".nav-group" : ".nav-item"), x: e.clientX, y: e.clientY, id: e.pointerId };
});
document.addEventListener("pointermove", (e) => {
  const d = navDrag;
  if (!d || e.pointerId !== d.id) return;
  if (!d.ghost) {
    if (Math.hypot(e.clientX - d.x, e.clientY - d.y) < 5) return;
    const row = d.from.whole ? d.el.querySelector(".group-btn") : d.el, r = row.getBoundingClientRect();
    d.dx = d.x - r.left; d.dy = d.y - r.top;
    d.ghost = row.cloneNode(true);
    d.ghost.removeAttribute("data-page");
    d.ghost.classList.add("nav-ghost");
    d.ghost.setAttribute("aria-hidden", "true");
    d.ghost.style.width = r.width + "px";
    document.body.append(d.ghost);
    d.el.classList.add("dragging");
    document.documentElement.classList.add("nav-dragging");
    nav.setPointerCapture(d.id);
  }
  d.ghost.style.left = e.clientX - d.dx + "px";
  d.ghost.style.top = e.clientY - d.dy + "px";
  const box = nav.getBoundingClientRect();
  if (e.clientY < box.top + 24) nav.scrollTop -= 8;
  else if (e.clientY > box.bottom - 24) nav.scrollTop += 8;
  showSpot(d, spotAt(e.clientY, d.from.whole));
});
document.addEventListener("pointerup", (e) => { if (navDrag && e.pointerId === navDrag.id) endDrag(true); });
document.addEventListener("pointercancel", () => endDrag(false));
window.addEventListener("blur", () => endDrag(false));
nav.addEventListener("click", (e) => { if (navDragged) { e.preventDefault(); e.stopPropagation(); } }, true);

function endDrag(drop) {
  const d = navDrag;
  navDrag = null;
  if (!d?.ghost) return;
  const to = d.to;
  d.ghost.remove();
  d.el.classList.remove("dragging");
  document.documentElement.classList.remove("nav-dragging");
  showSpot(d, null);
  navDragged = true;
  setTimeout(() => (navDragged = false));
  if (!drop || !to) return;
  const { group, index } = to;
  if (group === d.from.group && (index === d.from.index || index === d.from.index + 1)) return;
  moveEntry(d.from, { group, index });
}

/** Where a drop at this height goes: { group, index, line: rectangle edge } or, for a closed or empty group, { …, into }. */
function spotAt(y, whole) {
  const line = (r, top) => ({ left: r.left, width: r.width, top });
  let end = null;
  for (const [i, entry] of navLayout.entries()) {
    const el = nav.children[i], r = el.getBoundingClientRect();
    if (el.hidden) continue;
    end = r;
    if (y > r.bottom) continue;
    if (whole || !isGroup(entry)) {
      const after = y > r.top + r.height / 2;
      return { group: null, index: i + (after ? 1 : 0), line: line(r, after ? r.bottom : r.top) };
    }
    const head = el.querySelector(".group-head"), h = head.getBoundingClientRect();
    if (y < h.top + h.height * 0.3) return { group: null, index: i, line: line(r, r.top) };
    if (!entry.open && y > h.bottom - h.height * 0.2) return { group: null, index: i + 1, line: line(r, r.bottom) };
    const pages = entry.items.filter((p) => navButtons[p]);
    if (!entry.open || !pages.length) return { group: entry.id, index: entry.items.length, into: head };
    const rows = [...el.querySelectorAll(".nav-item")].map((b) => b.getBoundingClientRect());
    const at = rows.findIndex((b) => y < b.top + b.height / 2);
    return at < 0 ? { group: entry.id, index: entry.items.length, line: line(rows.at(-1), rows.at(-1).bottom) } : { group: entry.id, index: entry.items.indexOf(pages[at]), line: line(rows[at], rows[at].top) };
  }
  return { group: null, index: navLayout.length, line: line(end, end.bottom) };
}
function showSpot(d, spot) {
  d.to = spot;
  nav.querySelectorAll(".drop-into").forEach((h) => h.classList.toggle("drop-into", h === spot?.into));
  spot?.into?.classList.add("drop-into");
  const l = $("drop-line");
  l.classList.toggle("hidden", !spot?.line);
  if (!spot?.line) return;
  l.style.left = spot.line.left + "px";
  l.style.width = spot.line.width + "px";
  l.style.top = spot.line.top - 1 + "px";
}

{
  let saved = "";
  try { saved = localStorage.getItem("navLayout") || ""; } catch {}
  navLayout = parseLayout(saved);
  renderNav();
}
