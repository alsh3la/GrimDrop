// Home: live load, phones, recent files, quick actions, drag and drop.
"use strict";

// MARK: Home

const hist = { cpu: [], gpu: [], ram: [], temp: [] };
const HISTORY = 60;                 // 2 minutes at one sample per 2 s

function goTo(page) {
  if (page === "discord") { muOpen("discord"); return; }     // its own page until 4.0
  document.querySelector(`[data-page="${page}"]`)?.click();
}

let statsWatched = null;
function watchStats() {
  const on = hbShows("gpu", "pc");
  if (on !== statsWatched) send("watchStats", { on: (statsWatched = on) });
}
document.addEventListener("visibilitychange", watchStats);

/** A smooth line through the samples, newest at the right, with a soft fill under it. */
function wave(id, values) {
  const w = 240, h = 60, step = w / (HISTORY - 1), from = HISTORY - values.length;
  // Each point is averaged with its neighbours, so the line flows; the number above it is exact.
  const soft = values.map((_, i) => { const near = values.slice(Math.max(0, i - 2), i + 3); return near.reduce((a, b) => a + b) / near.length; });
  const at = soft.map((v, i) => [(from + i) * step, h - 3 - Math.max(0, Math.min(v / 100, 1)) * (h - 6)]);
  if (at.length === 1) at.unshift([at[0][0] - step, at[0][1]]);
  const p = (...n) => n.map((v) => v.toFixed(1)).join(" ");
  let d = `M${p(...at[0])}`;
  for (let i = 1; i < at.length - 1; i++) d += `Q${p(...at[i], (at[i][0] + at[i + 1][0]) / 2, (at[i][1] + at[i + 1][1]) / 2)}`;
  d += `L${p(...at.at(-1))}`;
  $(id).innerHTML = `<path class="under" d="${d}V${h}H${at[0][0].toFixed(1)}z"/><path d="${d}"/>`;
}

function push(list, v) { list.push(v); if (list.length > HISTORY) list.shift(); }
function level(v, warn, hot) { return v >= hot ? "hot" : v >= warn ? "warn" : ""; }

function read(id, list, value, unit, sub, warn = 101, hot = 101) {
  const box = $(`r-${id}`);
  if (value == null) {
    $(`r-${id}-v`).textContent = "–";
    $(`r-${id}-sub`).textContent = sub || "";
    return;
  }
  push(list, value);
  box.className = "read " + level(value, warn, hot);
  $(`r-${id}-v`).innerHTML = `${Math.round(value)}<small>${unit}</small>`;
  $(`r-${id}-sub`).textContent = sub || "";
  wave(`r-${id}-wave`, list);
}

function renderStats(st) {
  const gb = (b) => (b / 2 ** 30).toFixed(1);
  $("r-gpu-name").textContent = (st.gpuName || "GPU").replace(/^NVIDIA (GeForce )?/, "");
  read("gpu", hist.gpu, st.gpu, "%", st.gpu == null ? "No NVIDIA GPU found" : `peak ${Math.round(Math.max(st.gpu, ...hist.gpu))}%`);
  read("temp", hist.temp, st.gpuTemp, "°C", st.gpuTemp == null ? "" : `peak ${Math.round(Math.max(st.gpuTemp, ...hist.temp))}°C`, 75, 85);
  read("cpu", hist.cpu, st.cpu, "%", st.cpu == null ? "" : `peak ${Math.round(Math.max(st.cpu, ...hist.cpu))}%`, 80, 95);
  const ram = st.ram != null && st.ramTotal ? (st.ram / st.ramTotal) * 100 : null;
  read("ram", hist.ram, ram, "%", ram == null ? "" : `peak ${Math.round(Math.max(ram, ...hist.ram))}%`, 75, 90);
  const heat = st.gpuTemp == null ? "" : level(st.gpuTemp, 75, 85);
  $("r-state").className = `rig-state ${heat}${st.gpuTemp == null ? " hidden" : ""}`;
  $("r-state").textContent = { warn: "Warm", hot: "Hot" }[heat] || "Optimal";
  $("f-vram").textContent = st.vram != null && st.vramTotal ? `${gb(st.vram)} of ${gb(st.vramTotal)} GB` : "–";
  $("f-ram").textContent = ram == null ? "–" : `${gb(st.ram)} of ${gb(st.ramTotal)} GB`;
  $("f-power").textContent = st.gpuPower != null ? `${Math.round(st.gpuPower)} W` : "–";
  $("f-fan").textContent = st.fan != null ? `${Math.round(st.fan)}%` : "–";
  $("f-up").textContent = st.uptime ? duration(st.uptime) : "–";
}

/** A live item in the status bar; empty text hides it. */
function statusItem(id, text, cls) {
  const b = $(id);
  b.classList.toggle("hidden", !text);
  b.querySelector("span").textContent = text || "";
  if (cls !== undefined) b.classList.toggle("bad", cls);
}
$("sb-game").onclick = () => goTo("boost");
$("sb-bot").onclick = () => muOpen("party");
$("sb-mic").onclick = () => send("micToggle");
let awakeByBot = "";                 // which bot keeps the PC awake
$("sb-awake").onclick = () => { if (awakeByBot) muOpen(awakeByBot, awakeByBot === "discord" ? "mu-dsetup" : "mu-setup"); else send("awake", { mode: "off" }); };

/** Fills a slider's track up to its thumb. */
function paintRange(r) { r.style.setProperty("--v", ((r.value - r.min) / (r.max - r.min)) * 100 + "%"); }
document.addEventListener("input", (e) => { if (e.target.type === "range") paintRange(e.target); });

// Phone status (battery, storage…): live while connected, from the last connection otherwise.
function ago(ms) {
  const s = Math.max(0, (Date.now() - ms) / 1000);
  if (s < 90) return "just now";
  if (s < 3600) return `${Math.round(s / 60)} min ago`;
  if (s < 86400) return `${Math.round(s / 3600)} h ago`;
  const d = Math.round(s / 86400);
  return d === 1 ? "yesterday" : `${d} days ago`;
}

function battery(p) {
  if (p.battery == null) return "";
  const pct = Math.round(p.battery * 100);
  const lv = pct <= 20 && !p.charging ? "low" : p.charging ? "charging" : "";
  return `<span class="batt ${lv}" title="${p.charging ? "Charging" : "Battery"}${p.lowPower ? " · Low Power Mode" : ""}">
    <span class="batt-body"><span class="batt-fill" data-w="${Math.max(4, pct)}%"></span></span>${pct}%${p.charging ? " ⚡" : ""}</span>`;
}

function phoneDetails(p) {
  const bits = [p.model, p.os, p.app && `Grim ${p.app}`].filter(Boolean).join(" · ");
  const used = p.storageTotal ? 1 - (p.storageFree || 0) / p.storageTotal : null;
  const storage = p.storageTotal
    ? `<div class="pst-storage" title="${size2(p.storageFree)} free of ${size2(p.storageTotal)}">
        <div class="pst-bar"><div class="${used > 0.9 ? "hot" : ""}" data-w="${Math.round(used * 100)}%"></div></div>
        <span>${size2(p.storageFree)} free of ${size2(p.storageTotal)}${p.library ? ` · Library ${size2(p.library)}` : ""}</span>
      </div>` : "";
  const flags = [p.online && p.call === "ringing" && "Incoming call", p.online && p.call === "active" && "On a call",
    p.lowPower && "Low Power Mode", p.thermal && p.thermal !== "nominal" && `Thermal: ${p.thermal}`].filter(Boolean);
  return `<div class="pst">
    <div class="pst-line">${battery(p)}<span class="pst-model">${esc(bits)}</span></div>
    ${storage}
    ${flags.length ? `<div class="pst-flags">${flags.map((f) => `<span class="tag warn">${esc(f)}</span>`).join("")}</div>` : ""}
    ${p.online ? "" : `<div class="row-sub">Last seen ${ago(p.seen)} · saved from the last connection</div>`}
  </div>`;
}

function renderHome(s) {
  $("home-title").textContent = s.device;
  const phones = new Map((s.phones || []).map((p) => [p.name, p]));
  const devs = [...(s.devices || [])];
  // iPhones seen before but not around now still show, with their last status.
  phones.forEach((p, name) => { if (!devs.some((d) => d.name === name)) devs.push({ name, offline: true }); });
  $("home-devices-empty").classList.toggle("hidden", devs.length > 0);
  $("home-devices").innerHTML = devs
    .map((d) => {
      const p = phones.get(d.name);
      const state = d.offline ? "Not around" : d.connected ? "Connected" : d.connecting ? "Connecting…" : "Nearby";
      return `<div class="home-dev${p ? " rich" : ""}${d.connected ? " on" : ""}">
        <div class="home-dev-top">
          <span class="device-icon">${deviceIcon(d.name)}</span>
          <span class="home-dev-name">${esc(d.name)}</span>
          <span class="home-dev-status"><span class="${d.connected ? "dot ok" : d.connecting ? "dot busy" : "dot"}"></span>${state}</span>
        </div>
        ${p ? phoneDetails(p) : ""}
      </div>`;
    })
    .join("");
  $("home-devices").querySelectorAll("[data-w]").forEach((el) => el.style.setProperty("--w", el.dataset.w));
  const recent = (s.transfers || []).filter((t) => t.state === "done").slice(0, 5);
  $("home-recent-empty").classList.toggle("hidden", recent.length > 0);
  $("home-recent").innerHTML = recent
    .map((t) => {
      const thumb = thumbs.get(t.id);
      return `<div class="transfer" data-id="${t.id}">
        ${thumb ? `<img class="t-thumb" alt="" src="${esc(thumb)}">` : `<span class="t-icon${t.sending ? "" : " recv"}">${t.sending ? icons.up : icons.down}</span>`}
        <div class="t-body">
          <div class="t-name${t.hasFile ? " link-name" : ""}" data-act="open">${esc(t.name)}</div>
          <div class="t-status">${esc(t.status)}${t.size ? " · " + size2(t.size) : ""}</div>
        </div>
        <div class="t-actions">${t.hasFile ? `<button class="icon-btn" data-act="show" title="Show in folder">${icons.folder}</button>` : ""}</div>
      </div>`;
    })
    .join("");
  hbFit("recent");
}

// MARK: Controls

$("q-send").onclick = () => send("pickFiles");
$("q-boost").onclick = () => goTo("boost");
$("q-shot").onclick = () => send("cpShoot", { whole: false });
$("q-folder").onclick = () => send("openFolder");
$("q-shelf").onclick = () => send("shelfOpen");
$("shelf-edge").addEventListener("change", (e) => send("shelfEdge", { on: e.target.checked }));

$("pick-files").onclick = () => send("pickFiles");
$("pick-folder").onclick = () => send("pickFolder");
$("clear").onclick = () => send("clear");
$("open-folder").onclick = $("open-folder-2").onclick = () => send("openFolder");
$("clips-clear").onclick = () => send("clipClear");
$("open-logs").onclick = () => send("openLogs");
$("copy-diag").onclick = () => {
  send("copyDiagnostics");
  const b = $("copy-diag");
  b.textContent = "Copied";
  setTimeout(() => (b.textContent = "Copy diagnostics"), 1500);
};
$("theme").addEventListener("change", (e) => { applyTheme(e.target.value); send("set", { key: "theme", value: e.target.value }); });
$("accents").addEventListener("click", (e) => { const b = e.target.closest(".accent"); if (b) setAccent(b.dataset.accent); });
$("change-folder").onclick = () => send("pickReceiveFolder");
$("reset-folder").onclick = () => send("resetReceiveFolder");
$("error-close").onclick = () => send("dismissError");
$("forget").onclick = async () => {
  if (await ask("Forget all paired devices?", "Each one must confirm the pairing code again.", "Forget all", true)) send("forgetPaired");
};
document.querySelectorAll(".switch[data-key]").forEach((s) =>
  s.addEventListener("change", () => send("set", { key: s.dataset.key, value: s.checked }))
);
document.querySelectorAll(".switch[data-gb]").forEach((s) =>
  s.addEventListener("change", () => send("gbSet", { key: s.dataset.gb, value: s.checked }))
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
