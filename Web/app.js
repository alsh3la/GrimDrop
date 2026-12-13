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

// MARK: Game Boost

let boost = null;
const selected = new Set();
let lastScan = null;

function size(bytes) {
  if (!bytes) return "0 MB";
  return bytes >= 1 << 30 ? (bytes / (1 << 30)).toFixed(1) + " GB" : Math.round(bytes / (1 << 20)) + " MB";
}

function appRow(a, kept) {
  const letter = esc((a.name || "?").trim().charAt(0).toUpperCase());
  const icon = a.icon ? `<img alt="" src="${esc(a.icon)}">` : letter;
  const bits = [a.category];
  if (a.cpu >= 0.5) bits.push(`${a.cpu.toFixed(a.cpu < 10 ? 1 : 0)}% CPU`);
  if (a.processes > 1) bits.push(`${a.processes} processes`);
  if (!a.window && !kept) bits.push("background");
  const sub = a.note ? `${bits.join(" · ")} — ${a.note}` : bits.join(" · ");
  const still = (boost.stillOpen || []).includes(a.id);
  return `<label class="app-row${kept ? " kept" : ""}" title="${esc(a.name)}">
    ${kept ? "" : `<input type="checkbox" data-id="${esc(a.id)}"${selected.has(a.id) ? " checked" : ""}>`}
    <span class="app-icon">${icon}</span>
    <span class="app-body">
      <div class="app-name">${esc(a.name)}</div>
      <div class="app-sub">${esc(sub)}</div>
    </span>
    ${still ? '<span class="app-tag still">Still open</span>' : ""}
    <span class="app-mem">${size(a.memory)}</span>
  </label>`;
}

function renderBoost(b) {
  boost = b;
  const apps = b.apps || [];
  const rec = apps.filter((a) => a.kind === "recommended");
  const opt = apps.filter((a) => a.kind === "optional");
  const kept = apps.filter((a) => a.kind === "kept");

  // New scan: start with the recommended apps ticked, keep ticks that still exist.
  if (b.scanned && b.scanned !== lastScan) {
    const ids = new Set(apps.map((a) => a.id));
    [...selected].forEach((id) => { if (!ids.has(id)) selected.delete(id); });
    if (lastScan === null) rec.forEach((a) => selected.add(a.id));
    lastScan = b.scanned;
  }

  const pct = b.ramTotal ? Math.round((b.ramUsed / b.ramTotal) * 100) : 0;
  $("gb-ram").textContent = b.ramTotal ? `${size(b.ramUsed)} / ${size(b.ramTotal)} · ${pct}%` : "–";
  const bar = $("gb-ram-bar");
  bar.style.width = pct + "%";
  bar.className = pct >= 85 ? "hot" : pct >= 70 ? "warn" : "";
  const recMem = rec.reduce((n, a) => n + a.memory, 0);
  $("gb-summary").textContent = !b.scanned
    ? "Scan to see what's running."
    : `Scanned at ${b.scanned} · ${rec.length} recommended (${size(recMem)}) · ${b.system} Windows/service processes not shown`;

  $("gb-busy").classList.toggle("hidden", !b.busy);
  $("gb-busy-text").textContent = b.busy || "";
  $("gb-result").classList.toggle("hidden", !b.result);
  $("gb-result-text").textContent = b.result || "";
  $("gb-force").classList.toggle("hidden", !(b.stillOpen || []).length);
  $("gb-scan").disabled = !!b.busy;

  const closed = b.closed || [];
  $("gb-closed").classList.toggle("hidden", closed.length === 0);
  if (closed.length) {
    const reopenable = closed.filter((c) => c.canReopen).length;
    $("gb-closed-title").textContent = `${closed.length} app${closed.length > 1 ? "s" : ""} closed · ${size(closed.reduce((n, c) => n + c.memory, 0))}`;
    $("gb-closed-names").textContent = closed.map((c) => c.name).join(", ")
      + (reopenable < closed.length ? " — Windows reopens its own apps when needed" : "");
    $("gb-reopen").disabled = !!b.busy || reopenable === 0;
  }

  $("gb-rec-head").classList.toggle("hidden", rec.length === 0);
  $("gb-opt-head").classList.toggle("hidden", opt.length === 0);
  $("gb-rec").innerHTML = rec.map((a) => appRow(a, false)).join("");
  $("gb-opt").innerHTML = opt.map((a) => appRow(a, false)).join("");
  $("gb-kept").innerHTML = kept.map((a) => appRow(a, true)).join("");
  $("gb-kept-box").classList.toggle("hidden", kept.length === 0);
  $("gb-kept-label").textContent = `Always kept (${kept.length}) — Windows, security, drivers, anti-cheat, remote access`;
  document.querySelectorAll("#page-boost input[data-id]").forEach((c) =>
    c.addEventListener("change", () => {
      if (c.checked) selected.add(c.dataset.id); else selected.delete(c.dataset.id);
      updateBoostButton();
    })
  );
  updateBoostButton();
}

function updateBoostButton() {
  if (!boost) return;
  const apps = (boost.apps || []).filter((a) => selected.has(a.id) && a.kind !== "kept");
  const mem = apps.reduce((n, a) => n + a.memory, 0);
  $("gb-boost").disabled = !!boost.busy || apps.length === 0;
  $("gb-boost-label").textContent = apps.length ? `Close ${apps.length} · ~${size(mem)}` : "Boost";
}

$("gb-scan").onclick = () => send("gbScan");
$("gb-boost").onclick = () => {
  const ids = (boost?.apps || []).filter((a) => selected.has(a.id) && a.kind !== "kept").map((a) => a.id);
  if (ids.length) send("gbClose", { ids, force: false });
};
$("gb-force").onclick = () => {
  const ids = boost?.stillOpen || [];
  const names = (boost?.apps || []).filter((a) => ids.includes(a.id)).map((a) => a.name).join(", ");
  if (ids.length && confirm(`Force close ${names}? Unsaved work in them will be lost.`)) send("gbClose", { ids, force: true });
};
$("gb-reopen").onclick = () => send("gbReopen");
$("gb-forget").onclick = () => send("gbForget");
$("gb-select-rec").onclick = () => {
  (boost?.apps || []).filter((a) => a.kind === "recommended").forEach((a) => selected.add(a.id));
  renderBoost(boost);
};
// Scan when the page opens (if the last scan is older than 20 s).
let lastScanClick = 0;
document.querySelector('[data-page="boost"]').addEventListener("click", () => {
  if (Date.now() - lastScanClick > 20000 && !boost?.busy) { lastScanClick = Date.now(); send("gbScan"); }
});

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
  else if (msg.type === "boost") renderBoost(msg);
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
  onMessage({
    type: "boost", busy: null, scanned: "9:15 PM", result: "Closed 3 apps, freed 2.4 GB of RAM.",
    ramUsed: 14.2 * 2 ** 30, ramTotal: 31.9 * 2 ** 30, system: 142, stillOpen: ["c:\\word.exe"],
    apps: [
      { id: "c:\\chrome.exe", name: "Google Chrome", category: "Browser", note: "Open tabs come back if the browser restores your last session.", kind: "recommended", memory: 2.1 * 2 ** 30, cpu: 3.2, processes: 24, window: true },
      { id: "c:\\onedrive.exe", name: "Microsoft OneDrive", category: "Cloud sync", kind: "recommended", memory: 180 * 2 ** 20, cpu: 0.1, processes: 1, window: false },
      { id: "c:\\widgets.exe", name: "Widgets", category: "Windows extra", note: "Windows starts it again when needed.", kind: "recommended", memory: 95 * 2 ** 20, cpu: 0, processes: 2, window: false },
      { id: "c:\\gta5.exe", name: "Grand Theft Auto V", category: "App", kind: "optional", memory: 6.4 * 2 ** 30, cpu: 31, processes: 1, window: true },
      { id: "c:\\discord.exe", name: "Discord", category: "Chat", kind: "optional", memory: 520 * 2 ** 20, cpu: 0.8, processes: 6, window: true },
      { id: "c:\\word.exe", name: "Microsoft Word", category: "App", kind: "optional", memory: 310 * 2 ** 20, cpu: 0, processes: 1, window: true },
      { id: "c:\\nvcontainer.exe", name: "NVIDIA Container", category: "Drivers & hardware", kind: "kept", memory: 90 * 2 ** 20, cpu: 0.2, processes: 3, window: false },
      { id: "c:\\explorer.exe", name: "Windows Explorer", category: "Windows", kind: "kept", memory: 160 * 2 ** 20, cpu: 0.4, processes: 1, window: true },
    ],
    closed: [{ name: "Spotify", canReopen: true, memory: 300 * 2 ** 20 }, { name: "Widgets", canReopen: false, memory: 90 * 2 ** 20 }],
  });
  if (location.hash === "#pair") onMessage({ type: "invite", id: "x", name: "RS iPhone", code: "482 917" });
  if (location.hash.startsWith("#page-")) document.querySelector(`[data-page="${location.hash.slice(6)}"]`)?.click();
}
