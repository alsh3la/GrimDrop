// Grim (Drop) web UI. Talks to WebBridge.cs through WebView2:
//   receive: {type:"state", ...} | {type:"invite", id, name, code}
//   send:    {cmd:"...", ...}; dropped files via postMessageWithAdditionalObjects.
"use strict";

const wv = window.chrome && window.chrome.webview;
const $ = (id) => document.getElementById(id);
let state = null;
let welcomeShown = false;

// Theme: applied before the first state arrives (remembered), then whatever Grim's settings say.
function applyTheme(theme) {
  document.documentElement.dataset.theme = theme === "black" ? "black" : "dark";
  try { localStorage.setItem("theme", theme); } catch {}
}
try { applyTheme(localStorage.getItem("theme") || "dark"); } catch {}

// Accent colour: the same way. The colours themselves are in accents.css.
const ACCENTS = [["violet", "Violet"], ["blue", "Blue"], ["teal", "Teal"], ["green", "Green"], ["orange", "Orange"], ["pink", "Pink"], ["graphite", "Graphite"]];
$("accents").innerHTML = ACCENTS.map(([id, name]) => `<button class="accent" data-accent="${id}" title="${name}" aria-label="${name}"></button>`).join("");
function applyAccent(accent) {
  if (!ACCENTS.some(([id]) => id === accent)) accent = "violet";
  document.documentElement.dataset.accent = accent;
  document.querySelectorAll("#accents .accent").forEach((b) => {
    b.classList.toggle("active", b.dataset.accent === accent);
    b.setAttribute("aria-pressed", b.dataset.accent === accent);
  });
  try { localStorage.setItem("accent", accent); } catch {}
}
try { applyAccent(localStorage.getItem("accent")); } catch { applyAccent("violet"); }
function setAccent(accent) { applyAccent(accent); send("set", { key: "accent", value: accent }); }

// Sidebar: icons only when collapsed (remembered on this PC), and always in a narrow window.
const narrow = matchMedia("(max-width: 640px)");
let sideCollapsed = false;
try { sideCollapsed = localStorage.getItem("sidebar") === "collapsed"; } catch {}
let sideEditing = false;     // sidebar.js; needs the names, so it is shown in full meanwhile

function applySidebar() {
  const mini = narrow.matches || (sideCollapsed && !sideEditing);
  document.documentElement.dataset.side = mini ? "mini" : "full";
  // The names are hidden when collapsed: show them on hover, and keep them for screen readers.
  document.querySelectorAll(".nav-item, .group-btn, .search-btn").forEach((b) => {
    if (mini) b.title = b.querySelector("span").textContent;
    else b.removeAttribute("title");
  });
  $("side-toggle").title = `${mini ? "Expand" : "Collapse"} the sidebar (Ctrl+B)`;
  $("side-toggle").setAttribute("aria-expanded", String(!mini));
}
function toggleSidebar() {
  if (narrow.matches) return;                               // no room to expand
  if (sideEditing) setSideEditing(false);
  sideCollapsed = !sideCollapsed;
  try { localStorage.setItem("sidebar", sideCollapsed ? "collapsed" : "expanded"); } catch {}
  applySidebar();
}
narrow.addEventListener("change", applySidebar);
$("side-toggle").onclick = toggleSidebar;
applySidebar();

const invites = [];          // queued pairing prompts

function send(cmd, extra = {}) {
  if (wv) wv.postMessage({ cmd, ...extra });
  else console.log("→", cmd, extra);
}

// MARK: Toast and questions

function toast(text) {
  const t = $("toast");
  t.textContent = text;
  t.classList.add("show");
  clearTimeout(toast.t);
  toast.t = setTimeout(() => t.classList.remove("show"), Math.min(8000, 2500 + text.length * 30));
}

/** Asks in Grim's own dialog; resolves true only when the action button is pressed. */
let asking = null;
function ask(title, text, action, danger = false) {
  asking?.(false);
  const back = document.activeElement;
  $("ask-title").textContent = title;
  $("ask-text").textContent = text;
  $("ask-yes").textContent = action;
  $("ask-yes").className = "btn " + (danger ? "fill-danger" : "primary");
  $("ask").classList.remove("hidden");
  $("ask-no").focus();
  return new Promise((done) => {
    asking = (ok) => { asking = null; $("ask").classList.add("hidden"); back?.focus?.(); done(ok); };
  });
}
$("ask-yes").onclick = () => asking?.(true);
$("ask-no").onclick = () => asking?.(false);
$("ask").addEventListener("mousedown", (e) => { if (e.target.id === "ask") asking?.(false); });
window.addEventListener("keydown", (e) => {
  if (!asking) return;
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); asking(false); }
  else if (e.key === "Tab") { e.preventDefault(); (document.activeElement === $("ask-no") ? $("ask-yes") : $("ask-no")).focus(); }
}, true);

// MARK: Navigation

/** Calls it with the button when a page is opened from the sidebar, before what that page does itself. Buttons can come later: an add-on brings its own. */
function onNav(run) {
  document.querySelector(".nav").addEventListener("click", (e) => { const b = e.target.closest(".nav-item"); if (b && !navDragged) run(b); }, true);
}
onNav((b) => {
  document.querySelectorAll(".nav-item").forEach((x) => x.classList.toggle("active", x === b));
  document.querySelectorAll(".page").forEach((p) => p.classList.toggle("hidden", p.id !== "page-" + b.dataset.page));
  document.querySelector(".main").scrollTop = 0;
});

// Settings tabs
function openTab(tab) {
  document.querySelectorAll("#settings-tabs .tab").forEach((t) => t.classList.toggle("active", t.dataset.tab === tab));
  document.querySelectorAll("#page-settings .tab-panel").forEach((p) => p.classList.toggle("hidden", p.dataset.panel !== tab));
}
$("settings-tabs").addEventListener("click", (e) => {
  const t = e.target.closest(".tab");
  if (t) openTab(t.dataset.tab);
});

// MARK: Keyboard (inside Grim)

document.addEventListener("keydown", (e) => {
  if (recording) return;                                    // a shortcut is being recorded
  const ctrl = e.ctrlKey && !e.altKey && !e.metaKey;
  if (ctrl && (e.key === "k" || e.key === "K")) { e.preventDefault(); togglePalette(); return; }
  if (asking || !$("palette").classList.contains("hidden") || !$("welcome").classList.contains("hidden") || !$("cd-editor").classList.contains("hidden") || !$("ts-editor").classList.contains("hidden") || !$("mc-editor").classList.contains("hidden") || !$("ma-editor").classList.contains("hidden") || !$("so-editor").classList.contains("hidden") || !$("adder").classList.contains("hidden") || !$("mu-pick").classList.contains("hidden") || !$("pt").classList.contains("hidden") || !$("fl-places").classList.contains("hidden")) return;
  if (ctrl && /^[1-9]$/.test(e.key)) {
    e.preventDefault();
    goTo(navOrder()[Number(e.key) - 1]);
  } else if (ctrl && (e.key === "o" || e.key === "O")) { e.preventDefault(); send("pickFiles"); }
  else if (ctrl && (e.key === "b" || e.key === "B")) { e.preventDefault(); if (!e.repeat) toggleSidebar(); }
  else if (ctrl && e.key === ",") { e.preventDefault(); goTo("settings"); }
});
