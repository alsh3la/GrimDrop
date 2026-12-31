// Capture: screenshots and screen recordings (Capture.cs, ScreenRecorder.cs).
"use strict";

let cp = null;
let cpItems = null;                // the newest files; null until Grim has looked
let cpStarted = 0;                 // when the recording began, on this page's clock

const CP_KEYS = { Shot: "cp-shot", Full: "cp-full", Rec: "cp-rec" };

function renderCapture(m) {
  cp = m;
  if (m.phase === "on") cpStarted = Date.now() - m.elapsed;
  const on = m.phase === "on", saving = m.phase === "saving", idle = m.phase === "off";
  $("cp-state").textContent = { countdown: "Starts in a moment", starting: "Starting…", on: "Recording", saving: "Saving the video…" }[m.phase] || "Record the screen";
  $("cp-record-card").classList.toggle("live", on);
  $("cp-clock").classList.toggle("hidden", !on);
  $("cp-record").classList.toggle("hidden", !(idle || m.phase === "choosing"));
  $("cp-record-all").classList.toggle("hidden", !(idle || m.phase === "choosing"));
  $("cp-stop").classList.toggle("hidden", !(on || m.phase === "countdown"));
  $("cp-stop").textContent = on ? "Stop and save" : "Cancel";
  $("cp-saving").classList.toggle("hidden", !(saving || m.phase === "starting"));
  for (const id of ["cp-record", "cp-record-all"]) $(id).disabled = !m.supported || !idle;
  $("nav-capture").classList.toggle("hidden", !on);
  $("cp-status").classList.toggle("hidden", !m.status);
  $("cp-status").textContent = m.supported ? m.status || "" : "This Windows can't record the screen. It needs Windows 10 version 1903 or newer.";
  if (!m.supported) $("cp-status").classList.remove("hidden");

  for (const [name, id] of Object.entries(CP_KEYS)) {
    const key = m.keys[name] || {};
    $(`${id}-key`).textContent = key.label || "No shortcut";
    $(`${id}-key`).classList.toggle("none", !key.label);
    if (recording === "cp" + name) continue;
    $(`cp${name}-hotkey`).textContent = key.label || "None";
    $(`cp${name}-hotkey`).classList.toggle("none", !key.label);
    $(`cp${name}-hotkey-sub`).textContent = key.error || $(`cp${name}-hotkey-sub`).dataset.about;
    $(`cp${name}-clear`).classList.toggle("hidden", !key.label);
  }
  document.querySelectorAll(".switch[data-cp]").forEach((s) => (s.checked = !!m.settings[s.dataset.cp]));
  if (document.activeElement !== $("cp-fps")) $("cp-fps").value = String(m.settings.fps);
  if (document.activeElement !== $("cp-size")) $("cp-size").value = m.settings.small ? "small" : "best";
  cpTick();
}

function cpTick() {
  if (cp?.phase !== "on") return;
  const s = Math.max(0, Math.floor((Date.now() - cpStarted) / 1000)), two = (n) => String(n).padStart(2, "0");
  $("cp-time").textContent = (s >= 3600 ? `${Math.floor(s / 3600)}:${two(Math.floor(s / 60) % 60)}` : Math.floor(s / 60)) + ":" + two(s % 60);
}
setInterval(cpTick, 500);

function renderCaptures(m) {
  cpItems = m.items;
  $("cp-list").innerHTML = cpItems.map((f) => `<button class="cp-item" data-id="${esc(f.id)}" title="${esc(f.name)}">
      <span class="cp-pic">${f.video ? '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M8 5.5v13l10.5-6.5z"/></svg>' : icons.image}<img alt="" loading="lazy" src="https://thumbs.grim.invalid/capture/${esc(f.id)}?s=256">${f.video ? '<b class="app-tag">Video</b>' : ""}</span>
      <span class="cp-name">${esc(f.name)}</span>
      <span class="cp-about">${esc(new Date(f.date).toLocaleString([], { day: "numeric", month: "short", hour: "numeric", minute: "2-digit" }))} · ${size2(f.size)}</span>
    </button>`).join("");
  $("cp-list").querySelectorAll("img").forEach((i) => { i.onload = () => i.classList.add("has"); i.onerror = () => i.remove(); });
  $("cp-none").classList.toggle("hidden", cpItems.length > 0);
}

function cpMenu(f, x, y) {
  menu.innerHTML = "";
  const add = (text, run) => { const b = document.createElement("button"); b.textContent = text; b.onclick = run; menu.append(b); };
  add("Open", () => send("cpOpen", { id: f.id }));
  add("Show in folder", () => send("cpFind", { id: f.id }));
  if (!f.video) add("Copy picture", () => send("cpCopy", { id: f.id }));
  add("Send to connected devices", () => send("cpSend", { id: f.id }));
  add("Put on the Shelf", () => send("cpShelf", { id: f.id }));
  menu.classList.remove("hidden");
  menu.style.minWidth = "";
  menu.style.left = Math.min(x, innerWidth - menu.offsetWidth - 8) + "px";
  menu.style.top = Math.min(y, innerHeight - menu.offsetHeight - 8) + "px";
}
const cpOf = (e) => { const b = e.target.closest(".cp-item"); return b && cpItems.find((f) => f.id === b.dataset.id); };
$("cp-list").addEventListener("click", (e) => { const f = cpOf(e); if (f) send("cpOpen", { id: f.id }); });
$("cp-list").addEventListener("contextmenu", (e) => {
  const f = cpOf(e);
  if (!f) return;
  e.preventDefault();
  e.stopPropagation();
  cpMenu(f, e.clientX, e.clientY);
});

$("cp-shoot").onclick = () => send("cpShoot", { whole: false });
$("cp-shoot-all").onclick = () => send("cpShoot", { whole: true });
$("cp-record").onclick = () => send("cpRecord", { whole: false });
$("cp-record-all").onclick = () => send("cpRecord", { whole: true });
$("cp-stop").onclick = () => send("cpStop");
$("cp-shots").onclick = () => { goTo("files"); flOpenView("shots"); };
$("cp-videos").onclick = () => send("cpFolder", { video: true });
$("cp-shots-folder").onclick = () => send("cpFolder", { video: false });
$("cp-keys").onclick = () => { goTo("settings"); openTab("shortcuts"); };
document.querySelectorAll(".switch[data-cp]").forEach((s) => s.addEventListener("change", () => send("cpSet", { key: s.dataset.cp, on: s.checked })));
$("cp-fps").addEventListener("change", (e) => send("cpSet", { key: "fps", number: Number(e.target.value) }));
$("cp-size").addEventListener("change", (e) => send("cpSet", { key: "small", on: e.target.value === "small" }));
for (const name of Object.keys(CP_KEYS)) {
  shortcutOwners.push("cp" + name);
  $(`cp${name}-change`).onclick = () => (recording ? cancelRecording() : startRecording("cp" + name));
  $(`cp${name}-clear`).onclick = () => send(`cp${name}ClearHotkey`);
}
document.querySelector('[data-page="capture"]').addEventListener("click", () => send("cpShow"));
