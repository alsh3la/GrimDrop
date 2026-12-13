// Drop web UI. Talks to WebBridge.cs through WebView2:
//   receive: {type:"state", ...} | {type:"invite", id, name, code}
//   send:    {cmd:"...", ...}; dropped files via postMessageWithAdditionalObjects.
"use strict";

const wv = window.chrome && window.chrome.webview;
const $ = (id) => document.getElementById(id);
let state = null;
const invites = [];          // queued pairing prompts

function send(cmd, extra = {}) {
  if (wv) wv.postMessage({ cmd, ...extra });
  else console.log("→", cmd, extra);
}

// MARK: Navigation

document.querySelectorAll(".nav-item").forEach((b) =>
  b.addEventListener("click", () => {
    document.querySelectorAll(".nav-item").forEach((x) => x.classList.toggle("active", x === b));
    document.querySelectorAll(".page").forEach((p) => p.classList.toggle("hidden", p.id !== "page-" + b.dataset.page));
  })
);

// MARK: Controls

$("pick-files").onclick = () => send("pickFiles");
$("pick-folder").onclick = () => send("pickFolder");
$("clear").onclick = () => send("clear");
$("open-folder").onclick = $("open-folder-2").onclick = () => send("openFolder");
$("copy-clip").onclick = () => {
  send("copyClip");
  const b = $("copy-clip");
  b.textContent = "Copied";
  setTimeout(() => (b.textContent = "Copy"), 1200);
};
$("error-close").onclick = () => send("dismissError");
$("forget").onclick = () => {
  if (confirm("Forget all paired devices? Each one must confirm the code again.")) send("forgetPaired");
};
document.querySelectorAll(".switch").forEach((s) =>
  s.addEventListener("change", () => send("set", { key: s.dataset.key, value: s.checked }))
);

$("temp-alert").addEventListener("change", (e) => send("set", { key: "tempAlert", value: Number(e.target.value) }));

// MARK: Drag & drop (whole window)

let dragDepth = 0;
const zone = $("dropzone");
const overlay = $("drag-overlay");
function hasFiles(e) { return e.dataTransfer && Array.from(e.dataTransfer.types || []).includes("Files"); }
window.addEventListener("dragenter", (e) => {
  if (!hasFiles(e)) return;
  e.preventDefault();
  if (++dragDepth === 1) { overlay.classList.remove("hidden"); zone.classList.add("over"); }
});
window.addEventListener("dragleave", (e) => {
  if (!hasFiles(e)) return;
  if (--dragDepth <= 0) { dragDepth = 0; overlay.classList.add("hidden"); zone.classList.remove("over"); }
});
window.addEventListener("dragover", (e) => { if (hasFiles(e)) { e.preventDefault(); e.dataTransfer.dropEffect = "copy"; } });
window.addEventListener("drop", (e) => {
  e.preventDefault();
  dragDepth = 0;
  overlay.classList.add("hidden");
  zone.classList.remove("over");
  const files = e.dataTransfer && e.dataTransfer.files;
  if (!files || !files.length) return;
  if (wv && wv.postMessageWithAdditionalObjects) wv.postMessageWithAdditionalObjects({ cmd: "drop" }, files);
  else console.log("→ drop", Array.from(files).map((f) => f.name));
});

// MARK: Rendering

const icons = {
  phone: '<svg viewBox="0 0 24 24"><rect x="7" y="2.5" width="10" height="19" rx="2.5"/><path d="M11 18.5h2"/></svg>',
  laptop: '<svg viewBox="0 0 24 24"><rect x="4" y="5" width="16" height="11" rx="1.5"/><path d="M2 19h20"/></svg>',
  up: '<svg viewBox="0 0 24 24"><path d="M12 19V5m0 0-5 5m5-5 5 5"/></svg>',
  down: '<svg viewBox="0 0 24 24"><path d="M12 5v14m0 0-5-5m5 5 5-5"/></svg>',
  fail: '<svg viewBox="0 0 24 24"><path d="M12 8v5m0 3.5h.01"/><circle cx="12" cy="12" r="9"/></svg>',
  check: '<svg viewBox="0 0 24 24"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>',
};

function esc(s) {
  return String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

function deviceIcon(name) {
  return /iphone|ipad|phone/i.test(name) ? icons.phone : icons.laptop;
}

function renderDevices(devices) {
  const list = $("devices");
  $("devices-empty").classList.toggle("hidden", devices.length > 0);
  list.innerHTML = devices
    .map((d) => {
      const status = d.connected ? "Connected" : d.connecting ? "Connecting…" : "Click to connect";
      const dot = d.connected ? "dot ok" : d.connecting ? "dot busy" : "dot";
      return `<button class="device" data-name="${esc(d.name)}" title="${esc(d.name)}">
        <span class="device-icon">${deviceIcon(d.name)}</span>
        <span class="device-text">
          <div class="device-name">${esc(d.name)}</div>
          <div class="device-sub"><span class="${dot}"></span>${status}</div>
        </span>
        ${d.connecting ? '<span class="spinner"></span>' : ""}
      </button>`;
    })
    .join("");
  list.querySelectorAll(".device").forEach((b) => (b.onclick = () => send("invite", { name: b.dataset.name })));
}

function renderTransfers(transfers) {
  const list = $("transfers");
  $("transfers-head").classList.toggle("hidden", transfers.length === 0);
  list.innerHTML = transfers
    .map((t) => {
      const failed = t.state === "failed";
      const active = t.state === "active";
      const pct = Math.round((t.fraction || 0) * 100);
      const iconClass = failed ? "t-icon fail" : t.sending ? "t-icon" : "t-icon recv";
      const icon = failed ? icons.fail : t.state === "done" ? icons.check : t.sending ? icons.up : icons.down;
      const status = active ? (t.sending ? `Sending to ${esc(t.peer)}` : `Receiving from ${esc(t.peer)}`) : esc(t.status);
      return `<div class="transfer">
        <span class="${iconClass}">${icon}</span>
        <div class="t-body">
          <div class="t-name" title="${esc(t.name)}">${esc(t.name)}</div>
          ${active ? `<div class="bar"><i data-pct="${pct}"></i></div>` : ""}
          <div class="t-status${failed ? " fail" : ""}">${status}</div>
        </div>
        ${active ? `<span class="t-pct">${pct}%</span>` : ""}
      </div>`;
    })
    .join("");
  // CSP blocks inline style attributes; set widths through the CSSOM.
  list.querySelectorAll(".bar > i").forEach((i) => (i.style.width = i.dataset.pct + "%"));
}

function render(s) {
  state = s;
  $("device-name").textContent = s.device;
  const dir = s.receiveDir.replace(/^.*\\(Downloads\\.*)$/i, "$1");
  $("receive-dir").textContent = dir;
  $("receive-dir-2").textContent = s.receiveDir;

  renderDevices(s.devices || []);
  renderTransfers(s.transfers || []);

  zone.classList.toggle("idle", !s.ready);
  $("drop-title").textContent = s.ready ? "Drop files here" : "Connect to a device first";
  $("drop-hint").textContent = s.ready
    ? "Drag from File Explorer, or pick below"
    : "Click a device on the left. Files can be sent once it shows “Connected”.";

  $("error").classList.toggle("hidden", !s.error);
  $("error-text").textContent = s.error || "";

  document.querySelectorAll(".switch").forEach((sw) => {
    const v = !!s[sw.dataset.key];
    if (sw.checked !== v) sw.checked = v;
  });

  $("clip-empty").classList.toggle("hidden", !!s.lastClip);
  $("clip").classList.toggle("hidden", !s.lastClip);
  if (s.lastClip) {
    $("clip-caption").textContent = s.lastClip.caption || "";
    $("clip-text").textContent = s.lastClip.text || "";
  }

  const alertValue = String(s.tempAlert ?? 0);
  const select = $("temp-alert");
  if (document.activeElement !== select && select.value !== alertValue) {
    if (![...select.options].some((o) => o.value === alertValue)) select.add(new Option(`${alertValue} °C`, alertValue));
    select.value = alertValue;
  }

  $("last-power-row").classList.toggle("hidden", !s.lastPower);
  $("last-power").textContent = s.lastPower || "";

  const connected = (s.devices || []).filter((d) => d.connected).length;
  $("status-dot").className = connected ? "dot ok" : "dot";
  $("status-text").textContent = connected
    ? `${connected} device${connected > 1 ? "s" : ""} connected`
    : (s.devices || []).length ? "Not connected" : "Searching on this network…";
}

// MARK: Pairing

function showNextInvite() {
  const inv = invites[0];
  $("pair").classList.toggle("hidden", !inv);
  if (!inv) return;
  $("pair-title").textContent = `Pair with “${inv.name}”?`;
  $("pair-text").textContent = `Check that “${inv.name}” shows the same code, then allow.`;
  $("pair-code").textContent = inv.code;
}
document.querySelectorAll("[data-answer]").forEach((b) =>
  b.addEventListener("click", () => {
    const inv = invites.shift();
    if (inv) send("answer", { id: inv.id, answer: b.dataset.answer });
    showNextInvite();
  })
);

// MARK: Messages

function onMessage(msg) {
  if (!msg) return;
  if (msg.type === "state") render(msg);
  else if (msg.type === "invite") { invites.push(msg); showNextInvite(); }
}

if (wv) {
  wv.addEventListener("message", (e) => onMessage(e.data));
  send("ready");
} else {
  // Preview in a normal browser: sample data.
  onMessage({
    type: "state", device: "RS-GAMING-PC", receiveDir: "C:\\Users\\rs\\Downloads\\Drop", ready: true, error: null,
    devices: [
      { name: "RS iPhone", connected: true, connecting: false },
      { name: "RS’s MacBook Pro", connected: false, connecting: true },
      { name: "RSs-iMac", connected: false, connecting: false },
    ],
    transfers: [
      { id: 1, name: "WZ-5.2-Debug-unsigned.ipa", peer: "RS iPhone", sending: true, fraction: 0.62, state: "active", status: "" },
      { id: 2, name: "IMG_4821.HEIC", peer: "RS iPhone", sending: false, fraction: 1, state: "done", status: "Received from RS iPhone" },
      { id: 3, name: "backup.zip", peer: "RSs-iMac", sending: true, fraction: 0.2, state: "failed", status: "Connection closed." },
    ],
    clipboardSync: true,
    lastClip: { text: "https://github.com/alsh3la/GrimDrop/pull/1", caption: "From RS iPhone · 7:12 PM" },
    allowPower: true, allowShots: false, tempAlert: 85, lastPower: "Sleep · from RS iPhone · 7:15 PM", startWithWindows: true,
  });
  if (location.hash === "#pair") onMessage({ type: "invite", id: "x", name: "RS iPhone", code: "482 917" });
  if (location.hash.startsWith("#page-")) document.querySelector(`[data-page="${location.hash.slice(6)}"]`)?.click();
}
