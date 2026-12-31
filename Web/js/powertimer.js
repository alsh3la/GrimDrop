// The shutdown timer (PowerTimer.cs): its window, Home's card, the quick button and the status bar. The warning itself is a window of Grim's own.
"use strict";

let pt = null;
let ptBack = null, ptHow = "after";
const PT_DO = { shutdown: ["Shut down", "Shuts down", "Shutting down"], restart: ["Restart", "Restarts", "Restarting"], sleep: ["Sleep", "Goes to sleep", "Going to sleep"], lock: ["Lock", "Locks", "Locking"] };
const PT_READY = [["30 min", 0, 30], ["1 hour", 1, 0], ["2 hours", 2, 0], ["3 hours", 3, 0]];

/** 1:05:09, or 5:09 in the last hour. */
function ptLeft() {
  const s = Math.max(0, Math.ceil((pt.due - Date.now()) / 1000)), two = (n) => String(n).padStart(2, "0"), h = Math.floor(s / 3600);
  return `${h ? `${h}:${two(Math.floor(s / 60) % 60)}` : Math.floor(s / 60)}:${two(s % 60)}`;
}
function ptWhen() {
  const at = new Date(pt.due), today = at.toDateString() === new Date().toDateString();
  return `${PT_DO[pt.settings.action][1]} at ${at.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" })}${today ? "" : ` on ${at.toLocaleDateString("en-GB", { weekday: "long" })}`}`;
}

/** Hours and minutes in the window and on the card: the same two numbers. */
const ptFields = () => [["pt-h", "pt-m"], ["hc-pt-h", "hc-pt-m"]].map((ids) => ids.map($));
function ptPut(hours, minutes) {
  for (const [h, m] of ptFields()) {
    if (document.activeElement !== h) h.value = hours;
    if (document.activeElement !== m) m.value = minutes;
  }
}
function ptStart(how, h, m) { send("ptStart", { how, hours: Math.trunc(+h.value) || 0, minutes: Math.trunc(+m.value) || 0, at: $("pt-at").value }); }

function renderPowerTimer(m) {
  const first = !pt, was = pt;
  pt = m;
  const s = m.settings;
  if (first || was.settings.hours !== s.hours || was.settings.minutes !== s.minutes) ptPut(s.hours, s.minutes);
  if (first) { ptHow = s.how; $("pt-at").value = s.at; }
  for (const id of ["pt-action", "hc-pt-action"]) if (document.activeElement !== $(id) || first) $(id).value = s.action;
  $("pt-warn").value = String(s.warn);
  document.querySelectorAll(".switch[data-pt]").forEach((b) => (b.checked = !!s[b.dataset.pt]));
  const closes = s.action === "shutdown" || s.action === "restart";
  for (const [key, shown] of [["force", closes], ["waitForWork", s.action !== "lock"], ["waitForGame", s.action !== "lock"]])
    document.querySelector(`[data-pt="${key}"]`).closest(".row").classList.toggle("hidden", !shown);
  for (const id of ["pt-off", "hc-pt-off"]) $(id).classList.toggle("hidden", m.on);
  for (const id of ["pt-on", "hc-pt-on"]) $(id).classList.toggle("hidden", !m.on);
  $("pt-start").classList.toggle("hidden", m.on);
  $("pt-stop").classList.toggle("hidden", !m.on);
  ptDrawHow();
  ptTick();
}
function ptDrawHow() {
  document.querySelectorAll("#pt-how .seg-btn").forEach((b) => { const on = b.dataset.how === ptHow; b.classList.toggle("active", on); b.setAttribute("aria-pressed", on); });
  $("pt-after").classList.toggle("hidden", ptHow !== "after");
  $("pt-at-row").classList.toggle("hidden", ptHow !== "at");
}
function ptTick() {
  if (!pt) return;
  const left = pt.on ? ptLeft() : "", wait = pt.waiting ? `Waiting: ${pt.waiting}` : "";
  $("q-timer-label").textContent = pt.on ? (wait ? "Waiting" : left) : "Shut down…";
  statusItem("sb-timer", !pt.on ? "" : wait || `${PT_DO[pt.settings.action][1]} in ${left}`);
  if (!pt.on) return;
  for (const id of ["pt", "hc-pt"]) {
    $(`${id}-left`).textContent = wait ? "Waiting" : left;
    $(`${id}-when`).textContent = wait ? `${pt.waiting[0].toUpperCase()}${pt.waiting.slice(1)}.${id === "pt" ? " After that you get the warning again." : ""}` : ptWhen();
  }
}
setInterval(() => { if (pt?.on && !document.hidden) ptTick(); }, 1000);
document.addEventListener("visibilitychange", ptTick);

// MARK: Its window

function ptOpen() {
  if (!$("pt").classList.contains("hidden")) return;
  ptBack = document.activeElement;
  $("pt").classList.remove("hidden");
  $(pt?.on ? "pt-close" : ptHow === "at" ? "pt-at" : "pt-h").focus();
}
function ptClose() {
  $("pt").classList.add("hidden");
  if (ptBack?.isConnected) ptBack.focus({ preventScroll: true });
}
$("pt-close").onclick = ptClose;
$("pt").addEventListener("mousedown", (e) => { if (e.target.id === "pt") ptClose(); });
window.addEventListener("keydown", (e) => {
  if ($("pt").classList.contains("hidden") || asking) return;
  if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); ptClose(); }
  else if (e.key === "Tab") {
    const all = [...$("pt").querySelectorAll("button, input, select")].filter((x) => x.offsetParent), [out, to] = e.shiftKey ? [all[0], all.at(-1)] : [all.at(-1), all[0]];
    if (document.activeElement === out) { e.preventDefault(); to.focus(); }
  }
}, true);

$("pt-how").addEventListener("click", (e) => { const b = e.target.closest(".seg-btn"); if (b) { ptHow = b.dataset.how; ptDrawHow(); } });
$("pt-start").onclick = () => ptStart(ptHow, $("pt-h"), $("pt-m"));
$("hc-pt-start").onclick = () => ptStart("after", $("hc-pt-h"), $("hc-pt-m"));
$("pt-stop").onclick = $("hc-pt-stop").onclick = () => send("ptStop");
for (const id of ["pt-chips", "hc-pt-chips"]) {
  $(id).innerHTML = PT_READY.map(([name, h, m]) => `<button class="chip" data-h="${h}" data-m="${m}">${name}</button>`).join("");
  $(id).addEventListener("click", (e) => { const b = e.target.closest(".chip"); if (b) ptPut(b.dataset.h, b.dataset.m); });
}
document.querySelectorAll("[data-ptadd]").forEach((b) => (b.onclick = () => send("ptAdd", { minutes: Number(b.dataset.ptadd) })));
for (const [h, m] of ptFields()) for (const f of [h, m]) {
  f.addEventListener("input", () => ptPut(h.value, m.value));
  f.addEventListener("focus", () => f.select());
  f.addEventListener("keydown", (e) => { if (e.key === "Enter") ptStart("after", h, m); });
}
$("pt-at").addEventListener("keydown", (e) => { if (e.key === "Enter") $("pt-start").click(); });
for (const id of ["pt-action", "hc-pt-action"]) $(id).addEventListener("change", (e) => send("ptSet", { key: "action", text: e.target.value }));
$("pt-warn").addEventListener("change", (e) => send("ptSet", { key: "warn", number: Number(e.target.value) }));
document.querySelectorAll(".switch[data-pt]").forEach((s) => s.addEventListener("change", () => send("ptSet", { key: s.dataset.pt, on: s.checked })));
$("q-timer").onclick = $("sb-timer").onclick = ptOpen;
$("hc-pt-more").onclick = () => { if (!hb.editing) ptOpen(); };
