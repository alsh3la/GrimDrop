// Shared pieces and the pages built from the app's "state" message: devices, transfers, clipboard.
"use strict";

// MARK: Rendering

const icons = {
  phone: '<svg viewBox="0 0 24 24"><rect x="7" y="2.5" width="10" height="19" rx="2.5"/><path d="M11 18.5h2"/></svg>',
  laptop: '<svg viewBox="0 0 24 24"><rect x="4" y="5" width="16" height="11" rx="1.5"/><path d="M2 19h20"/></svg>',
  up: '<svg viewBox="0 0 24 24"><path d="M12 19V5m0 0-5 5m5-5 5 5"/></svg>',
  down: '<svg viewBox="0 0 24 24"><path d="M12 5v14m0 0-5-5m5 5 5-5"/></svg>',
  fail: '<svg viewBox="0 0 24 24"><path d="M12 8v5m0 3.5h.01"/><circle cx="12" cy="12" r="9"/></svg>',
  check: '<svg viewBox="0 0 24 24"><path d="m5 12.5 4.5 4.5L19 7.5"/></svg>',
  x: '<svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6 6 18"/></svg>',
  folder: '<svg viewBox="0 0 24 24"><path d="M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/></svg>',
  file: '<svg viewBox="0 0 24 24"><path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5"/></svg>',
  copy: '<svg viewBox="0 0 24 24"><rect x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2"/></svg>',
  pin: '<svg viewBox="0 0 24 24"><path d="M9 4h6l-1 6 3 3v2H7v-2l3-3zM12 15v5"/></svg>',
  image: '<svg viewBox="0 0 24 24"><rect x="3" y="4" width="18" height="16" rx="2"/><circle cx="9" cy="10" r="1.6"/><path d="m4 18 5-5 4 4 3-3 4 4"/></svg>',
  trash: '<svg viewBox="0 0 24 24"><path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3"/></svg>',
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
      const ph = (state?.phones || []).find((p) => p.name === d.name && p.online);
      const status = d.connected ? (ph && ph.battery != null ? `Connected, ${Math.round(ph.battery * 100)}%` : "Connected")
        : d.connecting ? "Connecting…" : "Click to connect";
      const dot = d.connected ? "dot ok" : d.connecting ? "dot busy" : "dot";
      return `<button class="device" data-name="${esc(d.name)}" title="${esc(d.name)}">
        <span class="device-icon">${deviceIcon(d.name)}</span>
        <span class="device-text">
          <div class="device-name">${esc(d.name)}</div>
          <div class="device-sub"><span class="${dot}"></span>${status}</div>
        </span>
        ${d.connecting ? '<span class="spinner"></span>' : ""}
        ${d.connected && d.files ? `<span class="device-browse" data-browse="${esc(d.name)}" title="Browse files on ${esc(d.name)}">${icons.folder}</span>` : ""}
      </button>`;
    })
    .join("");
  list.querySelectorAll(".device").forEach((b) => (b.onclick = (e) => {
    const browse = e.target.closest("[data-browse]");
    if (browse) openRemoteFiles(browse.dataset.browse);
    else send("invite", { name: b.dataset.name });
  }));
}

const thumbs = new Map();     // transfer id → data: URL

function size2(bytes) {
  if (!bytes) return "0 B";
  const u = ["B", "KB", "MB", "GB", "TB"];
  let i = 0, n = bytes;
  while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
  return (n >= 100 || i === 0 ? Math.round(n) : n.toFixed(1)) + " " + u[i];
}

function duration(sec) {
  sec = Math.max(0, Math.round(sec));
  if (sec < 60) return `${sec}s`;
  const m = Math.floor(sec / 60), s = sec % 60;
  if (m < 60) return `${m}:${String(s).padStart(2, "0")}`;
  return `${Math.floor(m / 60)}h ${m % 60}m`;
}

function renderTransfers(transfers) {
  const list = $("transfers");
  $("clear").classList.toggle("hidden", transfers.length === 0);
  $("transfers-empty").classList.toggle("hidden", transfers.length > 0);
  list.innerHTML = transfers
    .map((t) => {
      const failed = t.state === "failed";
      const active = t.state === "active";
      const done = t.state === "done";
      const pct = Math.round((t.fraction || 0) * 100);
      const thumb = thumbs.get(t.id);
      const iconClass = failed ? "t-icon fail" : t.sending ? "t-icon" : "t-icon recv";
      const icon = failed ? icons.fail : done ? icons.check : t.sending ? icons.up : icons.down;
      let status;
      if (active) {
        const parts = [t.sending ? `To ${esc(t.peer)}` : `From ${esc(t.peer)}`];
        if (t.speed > 0) parts.push(`${size2(t.speed)}/s`);
        if (t.eta != null) parts.push(`${duration(t.eta)} left`);
        if (t.size) parts.push(`${size2(t.done)} of ${size2(t.size)}`);
        status = parts.join(" · ");
      } else {
        status = esc(t.status) + (done && t.size ? ` · ${size2(t.size)}` : "");
      }
      const canOpen = t.hasFile && (done || t.sending);
      return `<div class="transfer" data-id="${t.id}">
        ${thumb && !failed ? `<img class="t-thumb" alt="" src="${esc(thumb)}">` : `<span class="${iconClass}">${icon}</span>`}
        <div class="t-body">
          <div class="t-name${canOpen ? " link-name" : ""}" data-act="open" title="${esc(t.name)}">${esc(t.name)}</div>
          ${active ? `<div class="bar"><i data-pct="${pct}"></i></div>` : ""}
          <div class="t-status${failed ? " fail" : ""}">${status}</div>
        </div>
        ${active ? `<span class="t-pct">${pct}%</span>` : ""}
        <div class="t-actions">
          ${active ? `<button class="icon-btn" data-act="cancel" title="Cancel">${icons.x}</button>` : ""}
          ${canOpen ? `<button class="icon-btn" data-act="show" title="Show in folder">${icons.folder}</button>` : ""}
        </div>
      </div>`;
    })
    .join("");
  // CSP blocks inline style attributes; set widths through the CSSOM.
  list.querySelectorAll(".bar > i").forEach((i) => (i.style.width = i.dataset.pct + "%"));
}

const onTransferClick = (e) => {
  const el = e.target.closest("[data-act]");
  const row = e.target.closest(".transfer");
  if (!el || !row) return;
  const id = Number(row.dataset.id);
  if (el.dataset.act === "cancel") send("cancelTransfer", { id });
  else if (el.dataset.act === "show") send("showTransfer", { id });
  else if (el.dataset.act === "open" && el.classList.contains("link-name")) send("openTransfer", { id });
};
$("transfers").addEventListener("click", onTransferClick);
$("home-recent").addEventListener("click", onTransferClick);

function renderClips(clips) {
  $("clips-empty").classList.toggle("hidden", clips.length > 0);
  $("clips-head").classList.toggle("hidden", clips.length === 0);
  $("clips").innerHTML = clips
    .map((c) => `<div class="clip-row${c.pinned ? " pinned" : ""}" data-id="${esc(c.id)}">
      <div class="clip-body">
        <div class="clip-text">${esc(c.text)}</div>
        <div class="clip-meta">${c.from === "This PC" ? "Copied here" : "From " + esc(c.from)} · ${esc(c.time)}${c.pinned ? " · Pinned" : ""}</div>
      </div>
      <div class="clip-actions">
        <button class="icon-btn" data-act="clipCopy" title="Copy">${icons.copy}</button>
        <button class="icon-btn${c.pinned ? " on" : ""}" data-act="clipPin" title="${c.pinned ? "Unpin" : "Pin"}">${icons.pin}</button>
        <button class="icon-btn" data-act="clipDelete" title="Delete">${icons.trash}</button>
      </div>
    </div>`)
    .join("");
}

$("clips").addEventListener("click", (e) => {
  const el = e.target.closest("[data-act]");
  const row = e.target.closest(".clip-row");
  if (!el || !row) return;
  send(el.dataset.act, { id: row.dataset.id });
  if (el.dataset.act === "clipCopy") {
    el.innerHTML = icons.check;
    setTimeout(() => (el.innerHTML = icons.copy), 1000);
  }
});

// Right-click a device: connect / disconnect / forget pairing.
const menu = $("device-menu");
function hideMenu() { menu.classList.add("hidden"); }
document.addEventListener("click", hideMenu);
document.addEventListener("keydown", (e) => { if (e.key === "Escape") hideMenu(); });
$("devices").addEventListener("contextmenu", (e) => {
  const b = e.target.closest(".device");
  if (!b) return;
  e.preventDefault();
  const d = (state?.devices || []).find((x) => x.name === b.dataset.name);
  if (!d) return;
  menu.innerHTML = `<div class="menu-title">${esc(d.name)}${d.paired ? " · paired" : ""}</div>
    ${d.connected && d.files ? '<button data-act="browse">Browse files</button>' : ""}
    ${d.connected ? '<button data-act="deviceDisconnect">Disconnect</button>' : d.connecting ? "" : '<button data-act="invite">Connect</button>'}
    ${d.paired ? '<hr><button class="danger" data-act="deviceForget">Forget pairing</button>' : ""}`;
  menu.querySelectorAll("button").forEach((x) =>
    (x.onclick = async () => {
      if (x.dataset.act === "deviceForget" && !await ask(`Forget “${d.name}”?`, "It will ask for the pairing code again.", "Forget", true)) return;
      if (x.dataset.act === "browse") { hideMenu(); openRemoteFiles(d.name); return; }
      send(x.dataset.act, { name: d.name });
      hideMenu();
    })
  );
  menu.classList.remove("hidden");
  const w = menu.offsetWidth, h = menu.offsetHeight;
  menu.style.left = Math.min(e.clientX, innerWidth - w - 8) + "px";
  menu.style.top = Math.min(e.clientY, innerHeight - h - 8) + "px";
});
