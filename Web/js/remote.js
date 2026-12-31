// Remote: this PC in a browser on another device (RemoteControl.cs, TailRemote.cs).
"use strict";

let rc = null;
let rcWay = "tailscale";           // which way in the QR code shows
let rcShown = false;

const RC_BUSY = { fetching: "Fetching TailRemote…", installing: "Installing. Windows asks for permission…", on: "Turning on…", off: "Turning off…", changing: "One moment…" };
const RC_HELP = { get: "Get Tailscale", open: "Open Tailscale", dns: "Open Tailscale's settings" };

function renderRemote(m) {
  rc = m;
  const here = !!m.version, busy = !!m.busy, away = m.links.some((l) => l.way === "tailscale");
  const show = (id, on) => $(id).classList.toggle("hidden", !on);
  show("nav-remote", m.on);
  show("rc-window", here);
  show("rc-get", !here && !busy);
  show("rc-main", here);
  show("rc-options", here);
  show("rc-work", busy && (!here || m.busy === "fetching" || m.busy === "installing"));
  $("rc-work-text").textContent = RC_BUSY[m.busy] || "";
  show("rc-bar", m.busy === "fetching");
  $("rc-bar").firstElementChild.style.width = Math.round(m.progress * 100) + "%";
  show("rc-problem", !!m.problem || !m.supported);
  $("rc-problem").textContent = m.supported ? m.problem || "" : "TailRemote needs a PC with an Intel or AMD processor.";
  $("rc-install").disabled = !m.supported;
  show("rc-update", !!m.update && !busy);
  $("rc-update-text").textContent = `TailRemote ${m.update} is out. You have ${m.version}.`;

  $("rc-state").textContent = busy && here ? RC_BUSY[m.busy] : m.on ? (m.guests.length ? "Someone is connected" : "Remote control is on") : m.paused ? "Paused while you play" : "Remote control is off";
  $("rc-about-state").textContent = !m.on ? (m.paused ? "It turns on again after the game." : "Nobody can reach this PC's screen.")
    : m.offAt ? `Turns off at ${new Date(m.offAt).toLocaleTimeString([], { hour: "numeric", minute: "2-digit" })} if nobody connects.`
    : away ? "Every device in your Tailscale can open it." : m.settings.wifi ? "Devices on your Wi-Fi can open it." : "No way in yet.";
  $("rc-card").classList.toggle("rc-live", m.on);
  $("rc-on").checked = m.on;
  document.querySelectorAll("#rc-main :is(input, .btn), #rc-options :is(input, select, .btn)").forEach((c) => (c.disabled = busy));

  show("rc-tail", m.on && !!m.tailscale.text);
  $("rc-tail-text").textContent = m.tailscale.text;
  show("rc-tail-help", !!RC_HELP[m.tailscale.help]);
  $("rc-tail-help").textContent = RC_HELP[m.tailscale.help] || "";
  $("rc-guests").innerHTML = m.guests.map((g) => `<div class="rc-guest"><span class="dot ok"></span><b dir="auto">${esc(g.name)}</b><span>since ${esc(new Date(g.since).toLocaleTimeString([], { hour: "numeric", minute: "2-digit" }))}${g.relayed ? " · over a relay, so slower" : ""}</span></div>`).join("");

  if (m.links.length && !m.links.some((l) => l.way === rcWay)) rcWay = m.links[0].way;
  drawWay();

  document.querySelectorAll(".switch[data-rc]").forEach((s) => (s.checked = !!m.settings[s.dataset.rc]));
  if (document.activeElement !== $("rc-off-after")) $("rc-off-after").value = String(m.settings.offAfter);
  $("rc-wifi").checked = m.settings.wifi;
  if (document.activeElement !== $("rc-port")) $("rc-port").value = m.settings.port;
  show("rc-port-row", m.settings.wifi);
  show("rc-code-row", m.on && m.settings.wifi);
  if (m.service !== null) $("rc-service").checked = m.service;
  // These two can't work with the Windows service: every stop would need Windows' permission.
  for (const c of [$("rc-off-after"), document.querySelector('[data-rc="pauseInGames"]'), document.querySelector('[data-rc="offWithGrim"]')]) {
    if (m.service) c.disabled = true;
    c.closest(".row").title = m.service ? "Not while “Reach the locked PC” is on" : "";
  }
  $("rc-trusted").innerHTML = m.trusted.map((t) => `<div class="row rc-trust"><div><div class="row-title" dir="auto">${esc(t.name || "A device")}</div><div class="row-sub">May come in from your Wi-Fi without asking</div></div><button class="btn small" data-forget="${esc(t.id)}"${busy ? " disabled" : ""}>Remove</button></div>`).join("");
}

function drawWay() {
  const link = rc.links.find((l) => l.way === rcWay);
  $("rc-ways").classList.toggle("hidden", rc.links.length < 2);
  document.querySelectorAll("#rc-ways .seg-btn").forEach((b) => b.classList.toggle("active", b.dataset.way === rcWay));
  $("rc-open").classList.toggle("hidden", !link);
  $("rc-none").classList.toggle("hidden", !!link);
  $("rc-none").textContent = rc.on ? "There is no address yet. Finish Tailscale, or allow devices on your Wi-Fi below." : "Turn it on to get the address and a code to scan.";
  if (!link) return;
  $("rc-qr").innerHTML = qrSvg(link.qr);
  $("rc-address").textContent = link.address;
  $("rc-way-about").textContent = rcWay === "wifi" ? "The iPhone must be on the same Wi-Fi." : "The iPhone needs Tailscale, signed in to the same account.";
  $("rc-code-line").classList.toggle("hidden", rcWay !== "wifi" || !rc.code);
  $("rc-code").textContent = rc.code || "";
}

/** Rows of 0 and 1 as one path, dark on white with its quiet edge, so every camera reads it. */
function qrSvg(rows) {
  let d = "";
  rows.forEach((row, y) => { for (const run of row.matchAll(/1+/g)) d += `M${run.index} ${y}h${run[0].length}v1h-${run[0].length}z`; });
  return `<svg viewBox="0 0 ${rows.length} ${rows.length}" role="img" aria-label="QR code of the address" shape-rendering="crispEdges"><path d="${d}"/></svg>`;
}

$("rc-install").onclick = () => send("rcInstall");
$("rc-about").onclick = () => send("rcHelp", { what: "about" });
$("rc-update-now").onclick = async () => {
  if (rc.guests.length && !(await ask("Update TailRemote?", "Whoever is connected is cut off for a moment.", "Update"))) return;
  send("rcInstall");
};
$("rc-window").onclick = () => send("rcWindow");
$("rc-on").addEventListener("change", (e) => send("rcTurn", { on: e.target.checked }));
$("rc-tail-help").onclick = () => send("rcHelp", { what: rc.tailscale.help });
$("rc-ways").addEventListener("click", (e) => { const b = e.target.closest(".seg-btn"); if (b) { rcWay = b.dataset.way; drawWay(); } });
$("rc-copy").onclick = () => send("rcCopy", { way: rcWay });
$("rc-try").onclick = () => send("rcOpen", { way: rcWay });
document.querySelectorAll(".switch[data-rc]").forEach((s) => s.addEventListener("change", () => send("rcSet", { key: s.dataset.rc, on: s.checked })));
$("rc-off-after").addEventListener("change", (e) => send("rcSet", { key: "offAfter", number: Number(e.target.value) }));
$("rc-wifi").addEventListener("change", (e) => send("rcWifi", { on: e.target.checked, port: rc.settings.port }));
$("rc-port").addEventListener("change", (e) => send("rcWifi", { on: true, port: Math.trunc(Number(e.target.value)) || 0 }));
$("rc-new-code").onclick = () => send("rcNewCode");
$("rc-trusted").addEventListener("click", (e) => { const b = e.target.closest("[data-forget]"); if (b) send("rcForget", { id: b.dataset.forget }); });
$("rc-service").addEventListener("change", async (e) => {
  const on = e.target.checked;
  if (on && !(await ask("Reach the locked PC?", "Remote control then turns on now, and by itself each time Windows starts, before anyone signs in. Every device in your Tailscale gets to the sign-in screen; your Windows password or PIN still protects it.", "Turn on"))) { e.target.checked = false; return; }
  send("rcService", { on });
});
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", () => {
  const on = b.dataset.page === "remote";
  if (on !== rcShown) send("rcShow", { on: (rcShown = on) });
}));
