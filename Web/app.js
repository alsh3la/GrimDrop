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

document.querySelectorAll(".nav-item").forEach((b) =>
  b.addEventListener("click", () => {
    document.querySelectorAll(".nav-item").forEach((x) => x.classList.toggle("active", x === b));
    document.querySelectorAll(".page").forEach((p) => p.classList.toggle("hidden", p.id !== "page-" + b.dataset.page));
    document.querySelector(".main").scrollTop = 0;
  })
);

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
  if (asking || !$("palette").classList.contains("hidden") || !$("welcome").classList.contains("hidden")) return;
  if (ctrl && /^[1-8]$/.test(e.key)) {
    e.preventDefault();
    document.querySelectorAll(".nav-item")[Number(e.key) - 1]?.click();
  } else if (ctrl && (e.key === "o" || e.key === "O")) { e.preventDefault(); send("pickFiles"); }
  else if (ctrl && e.key === ",") { e.preventDefault(); goTo("settings"); }
});

// MARK: Search and run (Ctrl+K)

const palette = $("palette");
const paletteInput = $("palette-input");
let paletteItems = [];
let paletteSel = 0;

function commands() {
  const c = [];
  const add = (group, title, run, hint = "") => c.push({ group, title, run, hint });
  [["home", "Home"], ["send", "Send"], ["clipboard", "Clipboard"], ["boost", "Game Boost"], ["maint", "Maintenance"], ["git", "Git"], ["music", "Music Bot"], ["settings", "Settings"]]
    .forEach(([id, name], i) => add("Pages", name, () => goTo(id), `Ctrl ${i + 1}`));
  [["general", "General"], ["devices", "Devices & access"], ["mic", "Microphone"], ["shortcuts", "Shortcuts"]]
    .forEach(([id, name]) => add("Pages", `Settings › ${name}`, () => { goTo("settings"); openTab(id); }));

  add("Actions", "Send files…", () => send("pickFiles"), "Ctrl O");
  add("Actions", "Send a folder…", () => send("pickFolder"));
  add("Actions", "Open received files", () => send("openFolder"));
  add("Actions", mic?.muted ? "Unmute microphone" : "Mute microphone", () => send("micToggle"), mic?.hotkey || "");
  add("Actions", "Grab text from the screen", () => send("grabNow"), grab?.hotkey || "");
  add("Actions", "Game Boost now", () => send("gbBoostNow"));
  if (boost?.closed?.length) add("Actions", "Reopen closed apps", () => send("gbReopen"));
  add("Actions", "Scan for junk files", () => { goTo("maint"); send("mtScan"); });
  add("Actions", "Create a restore point", () => send("mtRestorePoint"));
  add("Actions", "Fetch all repositories", () => { goTo("git"); send("gitFetchAll"); });
  add("Actions", "Pull all repositories", () => { goTo("git"); send("gitPullAll"); });
  if (state) add("Actions", state.clipboardSync ? "Turn off clipboard sync" : "Turn on clipboard sync", () => send("set", { key: "clipboardSync", value: !state.clipboardSync }));
  add("Actions", "Dark theme", () => { applyTheme("dark"); send("set", { key: "theme", value: "dark" }); });
  add("Actions", "Black theme", () => { applyTheme("black"); send("set", { key: "theme", value: "black" }); });
  add("Actions", "Keep awake for 1 hour", () => send("awake", { mode: "timer", minutes: 60 }));
  add("Actions", "Keep awake until transfers finish", () => send("awake", { mode: "transfers" }));
  add("Actions", "Stop keeping awake", () => send("awake", { mode: "off" }));
  ["night", "day", "game"].forEach((p) => add("Actions", `Display preset: ${p[0].toUpperCase() + p.slice(1)}`, () => send("dispPreset", { name: p })));
  add("Actions", "Open Spotlight", () => send("spotOpen"), spot?.hotkey || "");
  add("Actions", "Play iPhone audio on this PC", () => goTo("home"), "Experimental");
  add("Actions", "Open the Shelf", () => send("shelfOpen"), spot?.shelfCount ? `${spot.shelfCount} items` : "");
  add("Actions", "Check for updates", () => send("upCheck"));
  add("Actions", "Copy diagnostics", () => send("copyDiagnostics"));
  add("Actions", "Open logs", () => send("openLogs"));
  add("Actions", "Setup guide", () => openWelcome());

  (state?.devices || []).forEach((d) => {
    if (d.connected && d.files) add("Devices", `Browse files on ${d.name}`, () => openRemoteFiles(d.name), "files");
    if (d.connected) add("Devices", `Disconnect ${d.name}`, () => send("deviceDisconnect", { name: d.name }), "connected");
    else if (!d.connecting) add("Devices", `Connect to ${d.name}`, () => send("invite", { name: d.name }), "nearby");
  });
  (git?.repos || []).forEach((r) => {
    if (r.behind) add("Repositories", `Pull ${r.name}`, () => send("gitPull", { path: r.path }), `↓ ${r.behind}`);
    if (r.ahead) add("Repositories", `Push ${r.name}`, () => send("gitPush", { path: r.path }), `↑ ${r.ahead}`);
    add("Repositories", `Open ${r.name} in VS Code`, () => send("gitOpen", { path: r.path, how: "code" }));
    if (r.web) add("Repositories", `Open ${r.name} on GitHub`, () => send("gitOpen", { path: r.path, how: "web" }));
  });
  return c;
}

function renderPalette() {
  const words = paletteInput.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
  const all = commands();
  paletteItems = words.length
    ? all.filter((c) => words.every((w) => c.title.toLowerCase().includes(w) || c.group.toLowerCase().includes(w)))
         .sort((a, b) => Number(!a.title.toLowerCase().startsWith(words[0])) - Number(!b.title.toLowerCase().startsWith(words[0])))
    : all.filter((c) => c.group !== "Repositories");
  paletteSel = Math.min(paletteSel, Math.max(0, paletteItems.length - 1));
  let group = null;
  $("palette-list").innerHTML = paletteItems.length
    ? paletteItems.map((c, i) => {
        const head = c.group !== group ? `<div class="p-group">${esc(c.group)}</div>` : "";
        group = c.group;
        return `${head}<button class="p-item${i === paletteSel ? " sel" : ""}" data-i="${i}" role="option">${esc(c.title)}${c.hint ? `<span class="p-hint">${esc(c.hint)}</span>` : ""}</button>`;
      }).join("")
    : '<div class="p-empty">Nothing matches.</div>';
  $("palette-list").querySelector(".sel")?.scrollIntoView({ block: "nearest" });
}

function togglePalette(open = palette.classList.contains("hidden")) {
  palette.classList.toggle("hidden", !open);
  if (open) {
    paletteInput.value = "";
    paletteSel = 0;
    renderPalette();
    paletteInput.focus();
  }
}

function runPalette(i) {
  const c = paletteItems[i];
  togglePalette(false);
  c?.run();
}

paletteInput.addEventListener("input", () => { paletteSel = 0; renderPalette(); });
paletteInput.addEventListener("keydown", (e) => {
  if (e.key === "ArrowDown") { e.preventDefault(); paletteSel = Math.min(paletteSel + 1, paletteItems.length - 1); renderPalette(); }
  else if (e.key === "ArrowUp") { e.preventDefault(); paletteSel = Math.max(paletteSel - 1, 0); renderPalette(); }
  else if (e.key === "Enter") { e.preventDefault(); runPalette(paletteSel); }
  else if (e.key === "Escape") { e.preventDefault(); togglePalette(false); }
});
$("palette-list").addEventListener("click", (e) => {
  const b = e.target.closest(".p-item");
  if (b) runPalette(Number(b.dataset.i));
});
palette.addEventListener("mousedown", (e) => { if (e.target === palette) togglePalette(false); });
$("open-palette").onclick = () => togglePalette(true);

// MARK: Setup guide

let welcomeStep = 0;
const WELCOME_STEPS = 5;
const feat = (path, title, text) =>
  `<div class="feature"><svg viewBox="0 0 24 24">${path}</svg><div><b>${title}</b><span>${text}</span></div></div>`;
const sw = (key, title, text) =>
  `<label class="row switch-row"><div><div class="row-title">${title}</div><div class="row-sub">${text}</div></div><input type="checkbox" class="switch" data-key="${key}"></label>`;

function renderWelcome() {
  $("welcome-steps").innerHTML = Array.from({ length: WELCOME_STEPS }, (_, i) => `<i class="${i <= welcomeStep ? "on" : ""}"></i>`).join("");
  const body = $("welcome-body");
  const devices = state?.devices || [];
  if (welcomeStep === 0) {
    body.innerHTML = `<h2>Welcome to Grim</h2>
      <p>Your PC's companion for your iPhone and Mac — and a toolbox for playing and working on this PC.</p>
      ${feat('<path d="M12 16V4m0 0-4.5 4.5M12 4l4.5 4.5"/><path d="M4 15v3a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-3"/>', "Send files and text", "Drop files here and they arrive on your iPhone or Mac; copy on one, paste on the other.")}
      ${feat('<rect x="5" y="3" width="14" height="18" rx="3"/><path d="M10 18h4"/>', "Control this PC from Grim on iPhone", "Wake it, put it to sleep, see temperatures, take screenshots, browse files.")}
      ${feat('<path d="M13 2 4 14h7l-1 8 9-12h-7z"/>', "Play and work better", "Game Boost, maintenance, your Git repositories, a microphone shortcut and copying text from the screen.")}`;
  } else if (welcomeStep === 1) {
    body.innerHTML = `<h2>Connect your iPhone</h2>
      <p>On your iPhone, open Grim › Library › Mac Drop, on the same Wi-Fi as this PC. When it asks, choose <b>Always Allow</b> so it remembers this PC.</p>
      <div class="card list">${devices.length
        ? devices.map((d) => `<div class="home-dev"><span class="device-icon">${deviceIcon(d.name)}</span><span class="home-dev-name">${esc(d.name)}</span>
            ${d.connected ? `<span class="home-dev-status"><span class="dot ok"></span>${d.paired ? "Paired" : "Connected"}</span>`
              : `<button class="btn small" data-invite="${esc(d.name)}">${d.connecting ? "Connecting…" : "Connect"}</button>`}</div>`).join("")
        : '<div class="p-empty">Looking for devices… Open Grim on your iPhone.</div>'}</div>`;
    body.querySelectorAll("[data-invite]").forEach((b) => (b.onclick = () => send("invite", { name: b.dataset.invite })));
  } else if (welcomeStep === 2) {
    body.innerHTML = `<h2>What may your devices do?</h2>
      <p>Only devices you paired with Always Allow. You can change these any time in Settings › Devices &amp; access.</p>
      <div class="card">${sw("allowPower", "Power control", "Sleep, restart, shut down and Game Boost from Grim on iPhone.")}
        ${sw("allowShots", "Screenshots", "Ask this PC for a screenshot.")}
        ${sw("allowFiles", "Browse files", "Open your Desktop, Downloads, Documents… and download files.")}
        ${sw("clipboardSync", "Clipboard sync", "Copied text goes to your connected devices.")}</div>`;
  } else if (welcomeStep === 3) {
    const roots = git?.roots || [];
    body.innerHTML = `<h2>Your projects</h2>
      <p>Pick the folder where you keep your code. Grim finds the Git repositories in it and shows what can be pulled. You can skip this.</p>
      <div class="card">${roots.map((r) => `<div class="root-row">${icons.folder}<span class="mono">${esc(r)}</span></div>`).join("")}
        <div class="row"><div><div class="row-title">${roots.length ? "Add another folder" : "Add a projects folder"}</div></div>
        <button class="btn small primary" id="welcome-git">Add folder…</button></div></div>`;
    $("welcome-git").onclick = () => send("gitAddRoot");
  } else {
    body.innerHTML = `<h2>All set</h2>
      <p>A few things worth remembering:</p>
      <div class="card list keys">
        <div class="key-row"><span>Search and run anything</span><kbd class="hotkey">Ctrl + K</kbd></div>
        <div class="key-row"><span>Mute the microphone</span><kbd class="hotkey">${esc(mic?.hotkey || "Not set")}</kbd></div>
        <div class="key-row"><span>Copy text from the screen</span><kbd class="hotkey">${esc(grab?.hotkey || "Not set")}</kbd></div>
        ${sw("startWithWindows", "Start with Windows", "Grim waits in the tray, next to the clock.")}
      </div>`;
  }
  // Switches in the guide follow the real settings.
  body.querySelectorAll(".switch[data-key]").forEach((x) => {
    x.checked = !!state?.[x.dataset.key];
    x.addEventListener("change", () => send("set", { key: x.dataset.key, value: x.checked }));
  });
  $("welcome-back").classList.toggle("hidden", welcomeStep === 0);
  $("welcome-skip").classList.toggle("hidden", welcomeStep === WELCOME_STEPS - 1);
  $("welcome-next").textContent = welcomeStep === WELCOME_STEPS - 1 ? "Start using Grim" : welcomeStep === 3 && !(git?.roots || []).length ? "Skip" : "Next";
}

function openWelcome() {
  welcomeStep = 0;
  $("welcome").classList.remove("hidden");
  renderWelcome();
}

function closeWelcome() {
  $("welcome").classList.add("hidden");
  send("set", { key: "onboarded", value: true });
}

$("welcome-next").onclick = () => {
  if (welcomeStep === WELCOME_STEPS - 1) return closeWelcome();
  welcomeStep++;
  renderWelcome();
};
$("welcome-back").onclick = () => { welcomeStep = Math.max(0, welcomeStep - 1); renderWelcome(); };
$("welcome-skip").onclick = closeWelcome;
$("show-welcome").onclick = openWelcome;

// MARK: Home

const hist = { cpu: [], gpu: [], ram: [], temp: [] };
const HISTORY = 60;                 // 2 minutes at one sample per 2 s

function goTo(page) { document.querySelector(`[data-page="${page}"]`)?.click(); }

function watchStats() {
  const onHome = !$("page-home").classList.contains("hidden");
  send("watchStats", { on: onHome && !document.hidden });
}
document.addEventListener("visibilitychange", watchStats);
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", watchStats));

// MARK: Music Bot

let mb = null;
function watchMusicBot() {
  const on = !$("page-music").classList.contains("hidden") && !document.hidden;
  send("mbWatch", { on });
}
document.addEventListener("visibilitychange", watchMusicBot);
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", watchMusicBot));

function mbFmt(s) { s = Math.max(0, Math.floor(s || 0)); const m = Math.floor(s / 60); return `${m}:${String(s % 60).padStart(2, "0")}`; }
const mbToast = toast;
let mbLastError = "";
const playIcon = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13l10.5-6.5z" fill="currentColor"/></svg>';
const pauseIcon = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13M16 5.5v13" stroke-width="3.5"/></svg>';

function renderMusicBot(m) {
  mb = m;
  $("mb-setup").classList.toggle("hidden", m.configured && m.cloud);
  $("mb-main").classList.toggle("hidden", !(m.configured && m.cloud));
  if (!m.configured) $("mb-setup-text").textContent = "In the Drop folder run MusicBot\\setup.bat, then MusicBot\\cloud\\deploy.bat.";
  else if (!m.cloud) $("mb-setup-text").textContent = "Run MusicBot\\cloud\\deploy.bat to put the bot on Cloudflare.";
  if (!m.configured || !m.cloud) return;

  const s = m.state || {};
  const on = m.online, starting = m.running && !on;
  $("mb-dot").className = "dot" + (on ? " ok" : starting || m.busy ? " busy" : "");
  $("mb-status").textContent = on ? "On" : m.busy ? "Turning off…" : starting ? "Starting…" : "Off";
  $("nav-bot").classList.toggle("hidden", !on);
  $("mb-start").classList.toggle("hidden", on || m.running);
  $("mb-stop").classList.toggle("hidden", !(on || m.running));
  $("mb-stop").disabled = !!m.busy;
  const c = s.current;
  $("mb-player").classList.toggle("player-off", !on);
  $("mb-now").textContent = c ? c.title : "Nothing playing";
  $("mb-by").textContent = c ? (c.requested_by ? `Asked for by ${c.requested_by}` : "") : on ? "Add a song below, or send /play in Telegram." : "Start the bot to play in the party.";
  $("mb-pos").textContent = c ? mbFmt(s.position) : "";
  $("mb-dur").textContent = c?.duration ? mbFmt(c.duration) : "";
  $("mb-bar").style.width = c && c.duration ? Math.min(100, (s.position / c.duration) * 100) + "%" : "0";
  statusItem("sb-bot", on ? (c ? c.title : "Music bot is on") : "");
  const req = [...new Set((s.requests || []).map((r) => r.from))];
  $("mb-requests").textContent = !on && req.length ? `🎵 ${req.join(", ")} asked to start the bot` : "";
  if (m.error && m.error !== mbLastError) toast(m.error);      // once, not on every refresh
  mbLastError = m.error || "";

  $("mb-pp").innerHTML = s.paused || !c ? playIcon : pauseIcon;
  $("mb-pp").title = s.paused ? "Resume" : "Pause";
  $("mb-pp").dataset.mb = s.paused ? "resume" : "pause";
  $("mb-loop").classList.toggle("on", !!s.loop);
  $("mb-loop").title = s.loop ? "Stop looping this song" : "Loop this song";
  if (!mbVolTimer && document.activeElement !== $("mb-volr") && s.volume != null) {
    $("mb-volr").value = s.volume;
    paintRange($("mb-volr"));
    $("mb-vol").textContent = s.volume;
  }
  $("mb-auto").checked = !!m.auto;
  renderMbDevice(m.dev);
  $("mb-folder").textContent = m.folder || "–";

  const q = s.queue || [];
  $("mb-queue").innerHTML = q.length ? q.map((t, i) => `
    <div class="q-row"><span class="q-num">${i + 1}</span><div class="app-body"><div class="app-name" title="${esc(t.title)}">${esc(t.title)}</div>
    <div class="app-sub">${esc(t.requested_by || "")}</div></div>
    <span class="t-pct">${t.duration ? mbFmt(t.duration) : ""}</span>
    <div class="t-actions"><button class="icon-btn" data-mb="jump ${i + 1}" title="Play it now">${playIcon}</button>
    <button class="icon-btn" data-mb="remove ${i + 1}" title="Remove">${icons.x}</button></div></div>`).join("")
    : `<div class="clip-empty">The queue is empty. Add a song above.</div>`;
  $("mb-queue-label").textContent = q.length ? `Queue, ${q.length} song${q.length > 1 ? "s" : ""}` : "Queue";

  const p = m.profiles || [];
  $("mb-profiles").innerHTML = p.length ? p.map((x) => `
    <div class="row"><div class="row-title">${esc(x.name)}</div><div class="btn-row">
      <button class="btn small" data-mbcopy="${esc(x.link)}" data-label="${esc(x.name)}'s link">Copy link</button>
      <button class="btn small" data-mbprof="relink" data-id="${x.id}" data-name="${esc(x.name)}">New link</button>
      <button class="btn small danger" data-mbprof="delete" data-id="${x.id}" data-name="${esc(x.name)}">Remove</button></div></div>`).join("")
    : `<div class="row"><div class="row-sub">No friends yet. Each friend gets a link that adds songs under their name.</div></div>`;

  const log = $("mb-log"), atEnd = log.scrollTop + log.clientHeight >= log.scrollHeight - 8;
  log.textContent = (m.log || []).length ? m.log.join("\n") : (m.running ? "Starting…" : "Not started from Grim yet.");
  if (atEnd) log.scrollTop = log.scrollHeight;
}

$("mb-start").addEventListener("click", () => send("mbStart"));
$("mb-stop").addEventListener("click", async () => { if (await ask("Turn the music bot off?", "The music stops and the emulator closes too.", "Turn off", true)) send("mbStop"); });
$("mb-auto").addEventListener("change", (e) => send("mbAuto", { on: e.target.checked }));

function renderMbDevice(d) {
  if (!d) return;
  const active = document.activeElement;
  const emu = $("mb-emu"), inst = $("mb-mumu"), dev = $("mb-device"), ip = $("mb-iphone");
  if (active !== emu) emu.value = d.emulator === "mumu" ? "mumu" : "bluestacks";
  const list = (d.instances && d.instances.length) ? d.instances : [0, 1, 2, 3].map((i) => ({ index: i, name: i ? `Instance ${i}` : "Main" }));
  if (!list.some((x) => x.index === d.index)) list.push({ index: d.index, name: `Instance ${d.index}` });
  const html = list.map((x) => `<option value="${x.index}">#${x.index} · ${esc(x.name)}</option>`).join("");
  if (active !== inst && inst.dataset.html !== html) { inst.innerHTML = html; inst.dataset.html = html; }
  if (active !== inst) inst.value = String(d.index);
  if (active !== dev) dev.value = ["auto", "bluestacks", "iphone"].includes(d.device) ? d.device : "auto";
  if (active !== ip) ip.value = d.iphone || "";
  $("mb-mumu-row").classList.toggle("hidden", emu.value !== "mumu");
}
function saveMbDevice() {
  $("mb-mumu-row").classList.toggle("hidden", $("mb-emu").value !== "mumu");
  send("mbDevice", { emulator: $("mb-emu").value, index: parseInt($("mb-mumu").value || "0", 10),
                     device: $("mb-device").value, iphone: $("mb-iphone").value.trim() });
}
["mb-emu", "mb-mumu", "mb-device", "mb-iphone"].forEach((id) => $(id).addEventListener("change", saveMbDevice));
$("mb-open-panel").addEventListener("click", () => send("mbPanel"));
$("mb-copy-panel").addEventListener("click", () => mb?.panel && send("mbCopy", { text: mb.panel, label: "your panel link" }));
$("mb-open-folder").addEventListener("click", () => send("mbFolder"));
let mbVolTimer = 0;
$("mb-volr").addEventListener("input", (e) => {
  $("mb-vol").textContent = e.target.value;
  clearTimeout(mbVolTimer);
  mbVolTimer = setTimeout(() => { mbVolTimer = 0; send("mbCmd", { text: "vol " + e.target.value }); }, 250);
});
$("mb-volr").addEventListener("change", (e) => e.target.blur());
function mbAdd(next) {
  const q = $("mb-q").value.trim(); if (!q) return;
  $("mb-q").value = ""; mbToast("Searching…");
  send("mbCmd", { text: (next ? "playnext " : "play ") + q });
}
$("mb-add").addEventListener("click", () => mbAdd(false));
$("mb-next").addEventListener("click", () => mbAdd(true));
$("mb-q").addEventListener("keydown", (e) => { if (e.key === "Enter") mbAdd(false); });
$("mb-padd").addEventListener("click", () => {
  const n = $("mb-pname").value.trim(); if (!n) return;
  $("mb-pname").value = ""; send("mbProfiles", { action: "add", name: n });
});
$("page-music").addEventListener("click", async (e) => {
  const b = e.target.closest("button"); if (!b) return;
  if (b.dataset.mb) {
    const text = b.dataset.mb;
    if (text === "stop" && !await ask("Stop and clear the queue?", "The song stops and every queued song is removed.", "Stop and clear", true)) return;
    send("mbCmd", { text });
  } else if (b.dataset.mbcopy) send("mbCopy", { text: b.dataset.mbcopy, label: b.dataset.label });
  else if (b.dataset.mbprof) {
    const del = b.dataset.mbprof === "delete", name = b.dataset.name;
    if (await (del ? ask(`Remove ${name}?`, "Their link stops working.", "Remove", true) : ask(`Make a new link for ${name}?`, "The old link stops working.", "Make new link"))) send("mbProfiles", { action: b.dataset.mbprof, id: b.dataset.id });
  }
});

/** One slanted bar per sample (newest right), coloured by its own level. */
function strip(id, values, warn, hot) {
  const w = 240 / HISTORY, h = 40, lean = 8, bars = { floor: "", past: "", now: "", warn: "", hot: "" };
  const from = HISTORY - values.length;
  for (let i = 0; i < HISTORY; i++) {
    const v = i < from ? 0 : Math.max(0, Math.min(values[i - from] / 100, 1));
    const top = h - Math.max(2, v * h), x = i * w * (1 - lean / 240);
    const kind = i < from ? "floor" : level(values[i - from], warn, hot) || (i >= HISTORY - 3 ? "now" : "past");
    const dx = (h - top) / h * lean;
    bars[kind] += `M${x.toFixed(1)} ${h}l${dx.toFixed(1)} ${(top - h).toFixed(1)}h${(w * 0.62).toFixed(1)}L${(x + w * 0.62).toFixed(1)} ${h}z`;
  }
  $(id).innerHTML = Object.entries(bars).map(([k, d]) => (d ? `<path class="${k}" d="${d}"/>` : "")).join("");
}

function push(list, v) { list.push(v); if (list.length > HISTORY) list.shift(); }
function level(v, warn, hot) { return v >= hot ? "hot" : v >= warn ? "warn" : ""; }

function read(id, list, value, unit, sub, warn = 101, hot = 101) {
  const box = $(`r-${id}`);
  if (value == null) {
    $(`r-${id}-v`).textContent = "–";
    $(`r-${id}-sub`).textContent = sub || "\u00a0";
    return;
  }
  push(list, value);
  box.className = "read " + level(value, warn, hot);
  $(`r-${id}-v`).innerHTML = `${Math.round(value)}<small>${unit}</small>`;
  $(`r-${id}-sub`).textContent = sub || "\u00a0";
  strip(`r-${id}-strip`, list, warn, hot);
}

function renderStats(st) {
  const gb = (b) => (b / 2 ** 30).toFixed(1);
  $("r-gpu-name").textContent = (st.gpuName || "GPU").replace(/^NVIDIA (GeForce )?/, "");
  read("gpu", hist.gpu, st.gpu, "%", st.gpu == null ? "No NVIDIA GPU found"
    : st.vram != null && st.vramTotal ? `${gb(st.vram)} of ${gb(st.vramTotal)} GB VRAM` : "");
  read("temp", hist.temp, st.gpuTemp, "°C", st.gpuTemp == null ? "" : `Peak ${Math.round(Math.max(st.gpuTemp, ...hist.temp))}°C`, 75, 85);
  read("cpu", hist.cpu, st.cpu, "%", st.cpu == null ? "" : `Peak ${Math.round(Math.max(st.cpu, ...hist.cpu))}%`, 80, 95);
  const ram = st.ram != null && st.ramTotal ? (st.ram / st.ramTotal) * 100 : null;
  read("ram", hist.ram, ram, "%", ram == null ? "" : `${gb(st.ram)} of ${gb(st.ramTotal)} GB in use`, 75, 90);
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
$("sb-bot").onclick = () => goTo("music");
$("sb-mic").onclick = () => send("micToggle");
$("sb-awake").onclick = () => send("awake", { mode: "off" });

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
      return `<div class="home-dev${p ? " rich" : ""}">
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
}

// MARK: Controls

$("q-send").onclick = () => send("pickFiles");
$("q-boost").onclick = () => goTo("boost");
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

// Files on a phone: browse Grim on iPhone's Library and download files (folders come as .zip).
const rf = { peer: null, path: "", entries: [], busy: false, fetching: new Set() };

function rfJoin(folder, name) {
  if (folder.endsWith("/") || folder.endsWith("\\")) return folder + name;
  return folder + (folder.includes("\\") ? "\\" : "/") + name;
}

function rfParent(path) {
  const p = path.replace(/[\\/]+$/, "");
  const i = Math.max(p.lastIndexOf("/"), p.lastIndexOf("\\"));
  if (i <= 0) return path.startsWith("/") && p !== "" ? "/" : "";
  return p.slice(0, i);
}

function openRemoteFiles(peer) {
  rf.peer = peer;
  rf.path = "";
  rf.entries = [];
  rf.fetching.clear();
  $("rf-title").textContent = `Files on ${peer}`;
  $("rf-close").innerHTML = icons.x;
  $("rf").classList.remove("hidden");
  rfLoad("");
}

function closeRemoteFiles() { $("rf").classList.add("hidden"); rf.peer = null; }

function rfLoad(path) {
  rf.busy = true;
  rf.path = path;
  $("rf-path").textContent = path || "/";
  $("rf-note").textContent = "";
  $("rf-list").innerHTML = '<div class="rf-msg">Loading…</div>';
  $("rf-up").disabled = true;
  send("rfList", { name: rf.peer, path });
}

function renderRemoteFiles(m) {
  if (m.peer !== rf.peer) return;
  rf.busy = false;
  rf.path = m.path || "";
  $("rf-path").textContent = rf.path || "/";
  $("rf-up").disabled = !rf.path || rf.path === "/";
  if (m.error) {
    $("rf-list").innerHTML = `<div class="rf-msg err">${esc(m.error)}</div>`;
    return;
  }
  rf.entries = m.entries || [];
  $("rf-note").textContent = m.note || "";
  if (!rf.entries.length) {
    $("rf-list").innerHTML = '<div class="rf-msg">This folder is empty.</div>';
    return;
  }
  $("rf-list").innerHTML = rf.entries.map((e, i) => {
    const target = e.p || rfJoin(rf.path, e.n);
    const when = e.m ? new Date(e.m).toLocaleString([], { dateStyle: "medium", timeStyle: "short" }) : "";
    const sub = e.d ? (when || "Folder") : [size2(e.s || 0), when].filter(Boolean).join(" · ");
    const busy = rf.fetching.has(target);
    return `<div class="rf-row ${e.d ? "folder" : "file"}" data-i="${i}">
      <span class="rf-ico">${e.d ? icons.folder : icons.file}</span>
      <span class="rf-body"><div class="rf-name">${esc(e.n)}</div><div class="row-sub">${esc(sub)}</div></span>
      <button class="btn small" data-get="${i}" ${busy ? "disabled" : ""} title="${e.d ? "Download as .zip" : "Download"}">${busy ? "Asked…" : e.d ? "Download .zip" : "Download"}</button>
    </div>`;
  }).join("");
}

function remoteFetched(m) {
  if (m.peer !== rf.peer) return;
  if (m.error) {
    rf.fetching.delete(m.path);
    $("rf-note").textContent = m.error;
  } else {
    const name = m.path.split(/[\\/]/).pop();
    $("rf-note").textContent = `“${name}” is on its way. It shows in Send › Transfers and lands in your Received folder.`;
  }
  if (!rf.busy) renderRemoteFiles({ peer: rf.peer, path: rf.path, entries: rf.entries, note: $("rf-note").textContent });
}

$("rf-list").addEventListener("click", (e) => {
  const get = e.target.closest("[data-get]");
  const row = e.target.closest(".rf-row");
  if (!row) return;
  const entry = rf.entries[+row.dataset.i];
  if (!entry) return;
  const target = entry.p || rfJoin(rf.path, entry.n);
  if (get) {
    rf.fetching.add(target);
    get.disabled = true;
    get.textContent = "Asked…";
    send("rfFetch", { name: rf.peer, path: target });
  } else if (entry.d && !rf.busy) {
    rfLoad(target);
  }
});
$("rf-up").onclick = () => { if (!rf.busy) rfLoad(rfParent(rf.path)); };
$("rf-refresh").onclick = () => { if (!rf.busy) rfLoad(rf.path); };
$("rf-close").onclick = closeRemoteFiles;
$("rf").addEventListener("click", (e) => { if (e.target.id === "rf") closeRemoteFiles(); });
document.addEventListener("keydown", (e) => { if (e.key === "Escape" && rf.peer) closeRemoteFiles(); });

// Updates from GitHub Releases
let upd = null;
function renderUpdate(u) {
  upd = u;
  $("up-current").textContent = u.current || "";
  $("up-auto").checked = !!u.auto;
  $("up-check").disabled = !!u.busy;
  $("up-status").textContent = u.busy || u.status
    || (u.available ? `Grim ${u.available.version} is available.` : u.checkedAt ? `Up to date · checked at ${u.checkedAt}` : "Not checked yet.");
  const a = u.available;
  $("update-card").classList.toggle("hidden", !a);
  if (!a) return;
  const downloading = (u.busy || "").startsWith("Downloading") || (u.busy || "").startsWith("Restarting");
  $("update-title").textContent = `Grim ${a.version} is available`;
  $("update-sub").textContent = u.busy || u.status
    || (u.selfUpdate ? `You have ${u.current}. Grim will download it, restart and keep your settings.`
                     : `You have ${u.current}. This copy isn't the one-file Grim.exe, so Update opens the download page.`);
  $("update-go").textContent = u.selfUpdate ? "Update" : "Download";
  $("update-go").disabled = !!u.busy;
  $("update-skip").disabled = !!u.busy;
  $("update-notes").classList.toggle("hidden", !a.notes);
  $("update-notes-text").textContent = a.notes || "";
  $("update-progress").classList.toggle("hidden", !downloading);
  $("update-bar").style.width = `${u.progress || 0}%`;
}
$("up-check").onclick = () => send("upCheck");
$("up-auto").addEventListener("change", (e) => send("upAuto", { on: e.target.checked }));
$("update-go").onclick = () => send(upd?.selfUpdate ? "upInstall" : "upPage");
$("update-skip").onclick = () => send("upSkip");
$("update-notes").onclick = () => $("update-notes-text").classList.toggle("hidden");

// Spotlight settings (Settings › Shortcuts)
let spot = null;
function renderSpot(m) {
  spot = m;
  if (recording !== "spot") {
    $("spot-hotkey").textContent = m.hotkey || "None";
    $("spot-hotkey").classList.toggle("none", !m.hotkey);
    $("spot-hotkey-sub").textContent = m.error || "Opens a search box over everything, like Spotlight on the Mac.";
  }
  $("spot-clear").classList.toggle("hidden", !m.hotkey);
  $("spot-files").checked = !!m.files;
  $("spot-hotkey-echo").textContent = m.hotkey || "None";
  const pins = m.pins || [];
  $("spot-pins").classList.toggle("hidden", pins.length === 0);
  $("spot-pins").innerHTML = pins.map((p, i) => `<div class="row pin-row${p.exists ? "" : " missing"}">
      <div><div class="row-title">${esc(p.title)}</div><div class="row-sub">${esc(p.exists ? p.kind : "Not found right now (uninstalled or moved)")}</div></div>
      <div class="btn-row">
        <button class="btn small" data-pin-move="${esc(p.id)}" data-by="-1" ${i === 0 ? "disabled" : ""} title="Move up">↑</button>
        <button class="btn small" data-pin-move="${esc(p.id)}" data-by="1" ${i === pins.length - 1 ? "disabled" : ""} title="Move down">↓</button>
        <button class="btn small" data-unpin="${esc(p.id)}">Unpin</button>
      </div>
    </div>`).join("");
  $("spot-pins-note").textContent = pins.length
    ? "Pinned items show first in an empty Spotlight, in this order, and rank first when they match."
    : "In Spotlight, select a result and press Ctrl + P (or click its pin) to keep it at the top.";
  $("shelf-count-sub").textContent = m.shelfCount ? `${m.shelfCount} item${m.shelfCount === 1 ? "" : "s"}` : "Nothing yet.";
  $("shelf-clear").disabled = !m.shelfCount;
  $("shelf-edge").checked = !!m.shelfEdge;
  $("q-shelf-label").textContent = m.shelfCount ? `Shelf (${m.shelfCount})` : "Shelf";
  $("spot-files-sub").textContent = m.files && m.filesAvailable === false
    ? "Windows Search isn't running, so files can't be searched. Turn on the “Windows Search” service, or switch this off."
    : "Uses the Windows search index (your user folders). Turn off to show only apps and actions.";
}
$("spot-change").onclick = () => (recording ? cancelRecording() : startRecording("spot"));
$("spot-clear").onclick = () => send("spotClearHotkey");
$("spot-files").addEventListener("change", (e) => send("spotFiles", { on: e.target.checked }));
$("spot-clear-recent").onclick = async () => { if (await ask("Clear Spotlight's history?", "Your pins stay.", "Clear")) send("spotClearRecent"); };
$("spot-pins").addEventListener("click", (e) => {
  const un = e.target.closest("[data-unpin]");
  const mv = e.target.closest("[data-pin-move]");
  if (un) send("spotUnpin", { id: un.dataset.unpin });
  else if (mv) send("spotMovePin", { id: mv.dataset.pinMove, by: +mv.dataset.by });
});
$("shelf-open").onclick = () => send("shelfOpen");
$("shelf-clear").onclick = async () => { if (await ask("Clear the Shelf?", "Your files stay where they are.", "Clear")) send("shelfClear"); };

// iPhone audio on this PC (experimental)
let spk = null;
function renderSpeaker(m) {
  spk = m;
  $("speaker-card").classList.toggle("hidden", m.supported === false);
  const devs = m.devices || [];
  const chosen = $("spk-device").value || m.connected || m.last || devs[0]?.id || "";
  $("spk-device").innerHTML = devs.length
    ? devs.map((d) => `<option value="${esc(d.id)}">${esc(d.name)}</option>`).join("")
    : '<option value="">No paired phone yet</option>';
  if (devs.some((d) => d.id === chosen)) $("spk-device").value = chosen;
  const on = !!m.connected;
  $("spk-go").textContent = devs.length === 0 ? "Pair a phone…" : on ? "Stop" : m.busy ? "Connecting…" : "Connect";
  $("spk-go").classList.toggle("primary", !on);
  $("spk-go").disabled = !!m.busy;
  $("spk-auto").checked = !!m.auto;
  $("spk-status").textContent = m.status || (devs.length
    ? "Pick your iPhone and press Connect. On the iPhone, the PC then shows up as an audio output."
    : "Pair your iPhone with Windows once: Settings › Bluetooth & devices › Add device, with the iPhone's Bluetooth screen open.");
}
$("spk-go").onclick = () => {
  if (!spk) return;
  if (!(spk.devices || []).length) send("spkPair");
  else if (spk.connected) send("spkStop");
  else send("spkConnect", { id: $("spk-device").value });
};
$("spk-auto").addEventListener("change", (e) => send("spkAuto", { on: e.target.checked }));

function render(s) {
  state = s;
  renderAccount(s);
  const dir = s.receiveDir.replace(/^.*\\(Downloads\\.*)$/i, "$1");
  $("receive-dir").textContent = dir;
  $("receive-dir-2").textContent = s.receiveDir;

  renderDevices(s.devices || []);
  renderTransfers(s.transfers || []);
  renderHome(s);

  zone.classList.toggle("idle", !s.ready);
  $("drop-title").textContent = s.ready ? "Drop files here" : "Connect to a device first";
  $("drop-hint").textContent = s.ready
    ? "Drag from File Explorer, or pick below"
    : "Click a device on the left. Files can be sent once it shows “Connected”.";

  $("error").classList.toggle("hidden", !s.error);
  $("error-text").textContent = s.error || "";

  document.querySelectorAll(".switch[data-key]").forEach((sw) => {
    const v = !!s[sw.dataset.key];
    if (sw.checked !== v) sw.checked = v;
  });

  renderClips(s.clips || []);
  if (s.onboarded === false && !welcomeShown) { welcomeShown = true; openWelcome(); }
  else if (!$("welcome").classList.contains("hidden") && (welcomeStep === 1)) renderWelcome();
  if (s.version) $("app-version").textContent = s.version;
  if (s.theme) {
    applyTheme(s.theme);
    if (document.activeElement !== $("theme")) $("theme").value = s.theme;
  }
  $("reset-folder").classList.toggle("hidden", s.receiveDefault !== false);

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
  renderGames(b, opt);
  updateBoostButton();
}

function renderGames(b, opt) {
  document.querySelectorAll(".switch[data-gb]").forEach((sw) => {
    const v = !!b[sw.dataset.gb];
    if (sw.checked !== v) sw.checked = v;
  });
  $("gb-playing").classList.toggle("hidden", !b.activeGame);
  statusItem("sb-game", b.activeGame ? `Playing ${b.activeGame}` : "");
  $("gb-playing-text").textContent = b.activeGame
    ? `Playing ${b.activeGame}` + (b.auto ? "" : " · automatic boost is off")
    : "";
  $("gb-plan-row").classList.toggle("hidden", !b.planSwitched);
  $("gb-ask").classList.toggle("hidden", !b.candidate);
  $("gb-ask-text").textContent = b.candidate ? `${b.candidate} has been keeping the GPU busy. Is it a game? Game Boost will treat it like one.` : "";
  if (editing) renderGameEditor();
  if (document.activeElement !== $("gb-game-preset")) $("gb-game-preset").value = b.gamePreset || "";
  if (b.powerNote) $("gb-power-note").textContent = b.powerNote;

  const games = b.games || [];
  $("gb-games-empty").classList.toggle("hidden", games.length > 0);
  $("gb-games").innerHTML = games
    .map((g) => `<div class="game-row" data-path="${esc(g.path)}">
      <span class="app-icon">${esc(g.name.charAt(0).toUpperCase())}</span>
      <span class="app-body">
        <div class="app-name">${esc(g.name)}</div>
        <div class="app-sub">${g.close == null ? "Closes the recommended apps" : `Closes ${g.close} chosen app${g.close === 1 ? "" : "s"}`}</div>
      </span>
      ${g.playing ? '<span class="app-tag playing">Playing</span>' : ""}
      <div class="btn-row">
        <button class="btn small" data-act="edit">Choose apps</button>
        <button class="icon-btn" data-act="remove" title="Remove">${icons.trash}</button>
      </div>
    </div>`)
    .join("");

  const known = new Set(games.map((g) => g.path.toLowerCase()));
  const candidates = opt.filter((a) => a.window && !known.has(a.id));
  const select = $("gb-add-game");
  select.innerHTML = `<option value="">${candidates.length ? "Add a running app as a game…" : "Start a game to add it"}</option>`
    + candidates.map((a) => `<option value="${esc(a.id)}">${esc(a.name)}</option>`).join("");
  select.disabled = candidates.length === 0;
}

$("gb-games").addEventListener("click", (e) => {
  const el = e.target.closest("[data-act]");
  const row = e.target.closest(".game-row");
  if (!el || !row) return;
  const path = row.dataset.path;
  if (el.dataset.act === "edit") openGameEditor(path);
  else if (el.dataset.act === "remove") send("gbRemoveGame", { path });
});
$("gb-add-game").addEventListener("change", (e) => {
  if (e.target.value) send("gbAddGame", { id: e.target.value });
});
$("gb-restore-plan").onclick = () => send("gbRestorePlan");

// "Is this a game?"
$("gb-ask-yes").onclick = () => send("gbCandidate", { game: true });
$("gb-ask-no").onclick = () => send("gbCandidate", { game: false });

// Per-game editor
let editing = null;            // { path, mode, ids:Set }
function openGameEditor(path) {
  const g = (boost?.games || []).find((x) => x.path === path);
  if (!g) return;
  editing = { path, mode: g.ids ? "pick" : "rec", ids: new Set(g.ids || []) };
  $("ge-title").textContent = g.name;
  if (!(boost?.apps || []).length) send("gbScan");
  renderGameEditor();
  $("game-edit").classList.remove("hidden");
}
function renderGameEditor() {
  if (!editing) return;
  document.querySelectorAll("#ge-mode .seg-btn").forEach((b) => b.classList.toggle("active", b.dataset.mode === editing.mode));
  const apps = (boost?.apps || []).filter((a) => a.kind !== "kept" && a.id !== editing.path.toLowerCase());
  const known = new Set(apps.map((a) => a.id));
  const saved = [...editing.ids].filter((id) => !known.has(id))
    .map((id) => ({ id, name: id.split("\\").pop().replace(/\.exe$/i, ""), category: "Not running now", memory: 0 }));
  const rows = [...apps.filter((a) => a.kind === "recommended"), ...apps.filter((a) => a.kind === "optional"), ...saved];
  const checked = (a) => editing.mode === "rec" ? a.kind === "recommended" : editing.ids.has(a.id);
  $("ge-list").classList.toggle("off", editing.mode === "rec");
  $("ge-list").innerHTML = rows.length
    ? rows.map((a) => `<label class="app-row"><input type="checkbox" data-id="${esc(a.id)}"${checked(a) ? " checked" : ""}>
        <span class="app-icon">${a.icon ? `<img alt="" src="${esc(a.icon)}">` : esc(a.name.charAt(0).toUpperCase())}</span>
        <span class="app-body"><div class="app-name">${esc(a.name)}</div><div class="app-sub">${esc(a.category)}</div></span>
        <span class="app-mem">${a.memory ? size(a.memory) : ""}</span></label>`).join("")
    : '<div class="p-empty">Scanning running apps…</div>';
  $("ge-list").querySelectorAll("input[data-id]").forEach((c) =>
    c.addEventListener("change", () => { if (c.checked) editing.ids.add(c.dataset.id); else editing.ids.delete(c.dataset.id); })
  );
}
$("ge-mode").addEventListener("click", (e) => {
  const b = e.target.closest(".seg-btn");
  if (!b || !editing) return;
  if (b.dataset.mode === "pick" && editing.mode === "rec" && editing.ids.size === 0)
    (boost?.apps || []).filter((a) => a.kind === "recommended").forEach((a) => editing.ids.add(a.id));
  editing.mode = b.dataset.mode;
  renderGameEditor();
});
$("ge-cancel").onclick = () => { editing = null; $("game-edit").classList.add("hidden"); };
$("ge-save").onclick = () => {
  if (!editing) return;
  send("gbGameApps", { path: editing.path, ids: editing.mode === "rec" ? null : [...editing.ids] });
  editing = null;
  $("game-edit").classList.add("hidden");
};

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
$("gb-force").onclick = async () => {
  const ids = boost?.stillOpen || [];
  const names = (boost?.apps || []).filter((a) => ids.includes(a.id)).map((a) => a.name).join(", ");
  if (ids.length && await ask(`Force close ${names}?`, "Unsaved work in them will be lost.", "Force close", true)) send("gbClose", { ids, force: true });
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

// MARK: Account card

let profile = { name: null, picture: null, custom: false };

function renderAccount(s) {
  $("account-name").textContent = profile.name || s.device;
  const connected = (s.devices || []).filter((d) => d.connected).length;
  $("account-dot").className = connected ? "avatar-dot ok" : "avatar-dot";
  $("account-sub").textContent = s.device;
  $("account").title = `${s.device} · ` + (connected ? `${connected} device${connected > 1 ? "s" : ""} connected` : "No device connected");
  const initials = (profile.name || s.device || "?").trim().split(/\s+/).map((w) => w[0]).join("").slice(0, 2).toUpperCase();
  $("avatar").innerHTML = profile.picture ? `<img alt="" src="${esc(profile.picture)}">` : `<span>${esc(initials)}</span>`;
}

$("account").addEventListener("click", (e) => {
  e.stopPropagation();
  const r = $("account").getBoundingClientRect();
  menu.innerHTML = `<div class="menu-title">${esc(profile.name || "")}${state ? " · " + esc(state.device) : ""}</div>
    <button data-act="profilePick">Choose picture…</button>
    ${profile.custom ? '<button data-act="profileReset">Use Windows picture</button>' : ""}
    <hr>
    <button data-act="go-home">Home</button>
    <button data-act="go-settings">Settings</button>`;
  menu.querySelectorAll("button").forEach((x) =>
    (x.onclick = () => {
      const act = x.dataset.act;
      if (act.startsWith("go-")) goTo(act.slice(3)); else send(act);
      hideMenu();
    })
  );
  menu.classList.remove("hidden");
  menu.style.left = r.left + "px";
  menu.style.top = r.top - menu.offsetHeight - 6 + "px";      // the account sits at the bottom: open upwards
  menu.style.minWidth = r.width + "px";
});

// MARK: Displays and keep awake

let displays = null;
const sunIcon = '<svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/></svg>';
const contrastIcon = '<svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="8.5"/><path d="M12 3.5v17a8.5 8.5 0 0 0 0-17z" fill="currentColor" stroke="none"/></svg>';
const dispTimers = {};

function renderDisplays(d) {
  displays = d;
  const list = d.list || [];
  const box = $("displays");
  if (!list.length) {
    box.innerHTML = `<div class="p-empty">${esc(d.status || "Looking for monitors…")}</div>`;
    return;
  }
  const note = list.some((m) => m.software)
    ? `<div class="row-sub disp-note">${esc(d.status || "“Software” monitors have no DDC/CI: Grim dims the picture, not the backlight. Some full-screen games reset it.")}</div>` : (d.status ? `<div class="row-sub disp-note">${esc(d.status)}</div>` : "");
  // Don't redraw a slider the user is dragging.
  if (box.contains(document.activeElement) && document.activeElement.type === "range") return;
  box.innerHTML = list.map((m) => `<div class="disp" data-id="${esc(m.id)}">
      <div class="disp-head"><span class="disp-name">${esc(m.name)}${m.primary ? " · main" : ""}</span>
        ${m.software ? '<span class="app-tag" title="This monitor has no DDC/CI, so Grim dims the picture instead of the backlight.">Software</span>' : ""}
        ${m.input >= 0 ? `<select class="select" data-what="input">${(d.inputs || []).map((i) => `<option value="${i.code}"${i.code === m.input ? " selected" : ""}>${esc(i.name)}</option>`).join("")}${(d.inputs || []).some((i) => i.code === m.input) ? "" : `<option value="${m.input}" selected>Input ${m.input}</option>`}</select>` : ""}
      </div>
      ${m.brightness >= 0 ? `<div class="slider-row">${sunIcon}<input type="range" min="0" max="100" value="${m.brightness}" data-what="brightness" aria-label="Brightness"><b>${m.brightness}</b></div>` : ""}
      ${m.contrast >= 0 ? `<div class="slider-row">${contrastIcon}<input type="range" min="0" max="100" value="${m.contrast}" data-what="contrast" aria-label="Contrast"><b>${m.contrast}</b></div>` : ""}
    </div>`).join("") + note;
  box.querySelectorAll("input[type=range]").forEach(paintRange);
}

$("displays").addEventListener("input", (e) => {
  const el = e.target;
  if (el.type !== "range") return;
  const id = el.closest(".disp").dataset.id;
  el.nextElementSibling.textContent = el.value;
  const key = id + el.dataset.what;
  clearTimeout(dispTimers[key]);                        // monitors are slow; send when the slider rests
  dispTimers[key] = setTimeout(() => send("dispSet", { id, what: el.dataset.what, value: Number(el.value) }), 160);
});
$("displays").addEventListener("change", (e) => {
  if (e.target.dataset.what === "input")
    send("dispSet", { id: e.target.closest(".disp").dataset.id, what: "input", value: Number(e.target.value) });
});
document.querySelectorAll("[data-preset]").forEach((b) => (b.onclick = () => send("dispPreset", { name: b.dataset.preset })));

function renderAwake(a) {
  $("awake-dot").className = "awake-dot" + (a.on ? " on" : "");
  $("awake-text").textContent = a.text;
  statusItem("sb-awake", a.on ? a.text : "");
  $("awake-off").classList.toggle("hidden", !a.on);
  $("awake-screen").checked = !!a.screen;
}
document.querySelectorAll("[data-awake]").forEach((b) =>
  (b.onclick = () => send("awake", { mode: b.dataset.awake, minutes: Number(b.dataset.min || 0) }))
);
$("awake-off").onclick = () => send("awake", { mode: "off" });
$("awake-screen").addEventListener("change", (e) => send("awakeScreen", { on: e.target.checked }));
$("awake-app").addEventListener("focus", () => send("awakeApps"));
$("awake-app").addEventListener("mousedown", () => send("awakeApps"));
$("awake-app").addEventListener("change", (e) => {
  if (e.target.value) send("awake", { mode: "app", app: e.target.value });
  e.target.value = "";
});
$("gb-game-preset").addEventListener("change", (e) => send("gbGamePreset", { name: e.target.value }));

// MARK: Microphone

let mic = null;
let recording = null;          // "mic" | "grab" while a shortcut is being recorded
let grab = null;

/** KeyboardEvent.code → Windows virtual-key code (what RegisterHotKey wants). */
function virtualKey(code) {
  let m;
  if ((m = /^Key([A-Z])$/.exec(code))) return m[1].charCodeAt(0);
  if ((m = /^Digit(\d)$/.exec(code))) return 0x30 + Number(m[1]);
  if ((m = /^F(\d{1,2})$/.exec(code))) return 0x6f + Number(m[1]);
  if ((m = /^Numpad(\d)$/.exec(code))) return 0x60 + Number(m[1]);
  return {
    Space: 0x20, Pause: 0x13, ScrollLock: 0x91, Insert: 0x2d, Delete: 0x2e, Home: 0x24, End: 0x23, PageUp: 0x21, PageDown: 0x22,
    ArrowLeft: 0x25, ArrowUp: 0x26, ArrowRight: 0x27, ArrowDown: 0x28, Backquote: 0xc0, Minus: 0xbd, Equal: 0xbb,
    BracketLeft: 0xdb, BracketRight: 0xdd, Backslash: 0xdc, Semicolon: 0xba, Quote: 0xde, Comma: 0xbc, Period: 0xbe, Slash: 0xbf,
    NumpadAdd: 0x6b, NumpadSubtract: 0x6d, NumpadMultiply: 0x6a, NumpadDivide: 0x6f, NumpadDecimal: 0x6e,
  }[code] || 0;
}

function keyName(e) {
  const c = e.code;
  if (/^Key[A-Z]$/.test(c)) return c.slice(3);
  if (/^Digit\d$/.test(c)) return c.slice(5);
  if (/^Numpad\d$/.test(c)) return "Num " + c.slice(6);
  return { Space: "Space", Backquote: "`", Minus: "-", Equal: "=", BracketLeft: "[", BracketRight: "]", Backslash: "\\",
    Semicolon: ";", Quote: "'", Comma: ",", Period: ".", Slash: "/", ScrollLock: "Scroll Lock", PageUp: "Page Up",
    PageDown: "Page Down", ArrowLeft: "Left", ArrowUp: "Up", ArrowRight: "Right", ArrowDown: "Down" }[c] || c.replace(/^Numpad/, "Num ");
}

function stopRecording() {
  const target = recording;
  recording = null;
  if (!target) return;
  $(`${target}-hotkey`).classList.remove("recording");
  $(`${target}-change`).textContent = "Change";
  if (mic) renderMic(mic);
  if (grab) renderGrab(grab);
  if (spot) renderSpot(spot);
}

const shortcutOwners = ["mic", "grab", "spot"];

function startRecording(target) {
  if (recording) { send(`${recording}Recording`, { on: false }); stopRecording(); return; }
  recording = target;
  shortcutOwners.forEach((o) => send(`${o}Recording`, { on: true }));
  $(`${target}-hotkey`).textContent = "Press keys…";
  $(`${target}-hotkey`).classList.add("recording");
  $(`${target}-hotkey`).classList.remove("none");
  $(`${target}-change`).textContent = "Cancel";
  $(`${target}-hotkey-sub`).textContent = "Press the shortcut now. Esc cancels.";
}

function cancelRecording() {
  shortcutOwners.forEach((o) => send(`${o}Recording`, { on: false }));
  stopRecording();
}

window.addEventListener("keydown", (e) => {
  if (!recording) return;
  e.preventDefault();
  e.stopPropagation();
  if (e.key === "Escape") { cancelRecording(); return; }
  if (["Control", "Alt", "Shift", "Meta"].includes(e.key)) return;     // wait for the main key
  const vk = virtualKey(e.code);
  const mods = (e.altKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.shiftKey ? 4 : 0) | (e.metaKey ? 8 : 0);
  const standalone = /^F\d|^Pause$|^ScrollLock$|^Insert$|^Numpad/.test(e.code);
  if (!vk || (!mods && !standalone)) {
    $(`${recording}-hotkey-sub`).textContent = "Use Ctrl, Alt, Shift or Win with a key — or an F key, Pause, Scroll Lock or a number-pad key on its own.";
    return;
  }
  const label = [e.ctrlKey && "Ctrl", e.altKey && "Alt", e.shiftKey && "Shift", e.metaKey && "Win", keyName(e)].filter(Boolean).join(" + ");
  const target = recording;
  send(`${target}Hotkey`, { mods, vk, label });
  // The other shortcut was paused for recording; turn it back on.
  shortcutOwners.filter((o) => o !== target).forEach((o) => send(`${o}Recording`, { on: false }));
  stopRecording();
}, true);

function renderMic(m) {
  mic = m;
  $("mic-state").textContent = m.count === 0 ? "No microphone found" : m.muted ? "Microphone is muted" : "Microphone is on";
  const t = $("mic-toggle");
  t.textContent = m.muted ? "Unmute" : "Mute";
  t.classList.toggle("mic-muted", !!m.muted);
  t.disabled = m.count === 0;
  if (!recording) {
    $("mic-hotkey").textContent = m.hotkey || "None";
    $("mic-hotkey").classList.toggle("none", !m.hotkey);
    $("mic-hotkey-sub").textContent = m.error || "Works everywhere, even in games. Click Change, then press the keys you want.";
  }
  $("mic-clear").classList.toggle("hidden", !m.hotkey);
  document.querySelectorAll(".switch[data-mic]").forEach((sw) => (sw.checked = !!m[sw.dataset.mic]));
  if (document.activeElement !== $("mic-position")) $("mic-position").value = m.badgePosition || "top";
  $("q-mic-label").textContent = m.muted ? "Unmute mic" : "Mute mic";
  statusItem("sb-mic", m.count === 0 ? "" : m.muted ? "Mic muted" : "Mic on", !!m.muted);
  $("q-mic").classList.toggle("muted", !!m.muted);
}

$("mic-toggle").onclick = () => send("micToggle");
$("q-mic").onclick = () => send("micToggle");
$("mic-clear").onclick = () => send("micClearHotkey");
$("mic-change").onclick = () => (recording ? cancelRecording() : startRecording("mic"));

// MARK: Text grab

function renderGrab(g) {
  grab = g;
  if (recording !== "grab") {
    $("grab-hotkey").textContent = g.hotkey || "None";
    $("grab-hotkey").classList.toggle("none", !g.hotkey);
    $("grab-hotkey-sub").textContent = g.error || "Works everywhere. Click Change, then press the keys you want.";
  }
  $("grab-clear-hotkey").classList.toggle("hidden", !g.hotkey);
  $("grab-hotkey-label").textContent = g.hotkey || "No shortcut";
  $("grab-langs").textContent = (g.languages || []).length
    ? g.languages.join(", ") + (g.hasArabic ? "" : " — add Arabic to read Arabic text.")
    : "No OCR language installed in Windows.";
  $("grab-arabic").classList.toggle("hidden", !!g.hasArabic);
  $("grab-status").classList.toggle("hidden", !g.status);
  $("grab-status-text").textContent = g.status || "";
  const items = g.history || [];
  $("grabs-head").classList.toggle("hidden", items.length === 0);
  $("grabs").innerHTML = items
    .map((h) => {
      const rtl = /[\u0600-\u06FF]/.test(h.text || "");
      return `<div class="grab-row" data-id="${esc(h.id)}">
        <img alt="" src="${esc(h.thumb)}">
        <div class="clip-body">
          <div class="grab-text${h.text ? "" : " empty"}"${rtl ? ' dir="rtl"' : ""}>${h.text ? esc(h.text) : "No text found"}</div>
          <div class="clip-meta">${esc(h.time)}${h.text ? " · " + esc(h.language) : ""}</div>
        </div>
        <div class="clip-actions">
          ${h.text ? `<button class="icon-btn" data-act="grabCopy" title="Copy text">${icons.copy}</button>` : ""}
          <button class="icon-btn" data-act="grabCopyImage" title="Copy picture">${icons.image}</button>
          <button class="icon-btn" data-act="grabSave" title="Save picture to Pictures\\Grim">${icons.down}</button>
          <button class="icon-btn" data-act="grabDelete" title="Delete">${icons.trash}</button>
        </div>
      </div>`;
    })
    .join("");
}

$("grab-now").onclick = () => send("grabNow");
$("grab-to-shortcuts").onclick = () => { goTo("settings"); openTab("shortcuts"); };
$("grab-change").onclick = () => (recording ? cancelRecording() : startRecording("grab"));
$("grab-clear-hotkey").onclick = () => send("grabClearHotkey");
$("grab-arabic").onclick = () => send("grabArabic");
$("grabs-clear").onclick = () => send("grabClear");
$("grabs").addEventListener("click", (e) => {
  const el = e.target.closest("[data-act]");
  const row = e.target.closest(".grab-row");
  if (!el || !row) return;
  send(el.dataset.act, { id: row.dataset.id });
  if (el.dataset.act === "grabCopy") { el.innerHTML = icons.check; setTimeout(() => (el.innerHTML = icons.copy), 1000); }
});
document.querySelectorAll(".switch[data-mic]").forEach((sw) =>
  sw.addEventListener("change", () => send("micSet", { key: sw.dataset.mic, value: sw.checked }))
);
$("mic-position").addEventListener("change", (e) => send("micSet", { key: "badgePosition", value: e.target.value }));

// MARK: Git

let git = null;
const gitOpenFiles = new Map();     // repo path → files list (null while loading)
let gitFilter = "all";
let gitOpened = 0;
const gitIcons = {
  pull: '<svg viewBox="0 0 24 24"><path d="M12 4v12m0 0-4.5-4.5M12 16l4.5-4.5"/><path d="M5 20h14"/></svg>',
  more: '<svg viewBox="0 0 24 24"><circle cx="5" cy="12" r="1.3"/><circle cx="12" cy="12" r="1.3"/><circle cx="19" cy="12" r="1.3"/></svg>',
  push: '<svg viewBox="0 0 24 24"><path d="M12 20V8m0 0-4.5 4.5M12 8l4.5 4.5"/><path d="M5 4h14"/></svg>',
  branch: '<svg viewBox="0 0 24 24"><circle cx="6" cy="6" r="2"/><circle cx="6" cy="18" r="2"/><circle cx="18" cy="8" r="2"/><path d="M6 8v8M18 10c0 4-6 3-10 6"/></svg>',
};

function gitMatches(r, f) {
  if (f === "behind") return r.behind > 0;
  if (f === "dirty") return r.changed + r.untracked + r.conflicts > 0;
  if (f === "ahead") return r.ahead > 0;
  return true;
}

function renderGit(g) {
  git = g;
  const repos = g.repos || [];
  const behind = repos.filter((r) => r.behind > 0).length;
  const dirty = repos.filter((r) => gitMatches(r, "dirty")).length;
  $("git-version").textContent = g.gitVersion ? `git ${g.gitVersion}` : "";
  $("git-title").textContent = repos.length ? `${repos.length} repositor${repos.length === 1 ? "y" : "ies"}` : "Repositories";
  $("git-summary").textContent = g.gitMissing
    ? "Git isn't installed. Get Git for Windows from git-scm.com."
    : !repos.length
      ? ((g.roots || []).length ? "No repositories found yet." : "Add a folder with your projects to start.")
      : `${behind} can be pulled · ${dirty} with local changes` + (g.checkedAt ? ` · checked ${g.checkedAt}` : "");
  $("git-busy").classList.toggle("hidden", !g.busy);
  $("git-busy-text").textContent = g.busy || "";
  $("git-result").classList.toggle("hidden", !g.result);
  $("git-result-text").textContent = g.result || "";
  $("git-fetch").disabled = !!g.busy || !repos.length;
  $("git-pull").disabled = !!g.busy || !repos.length;
  $("git-pull-label").textContent = behind ? `Pull ${behind}` : "Pull all";

  document.querySelectorAll("#git-filters .chip").forEach((c) => {
    const n = c.dataset.filter === "all" ? repos.length : repos.filter((r) => gitMatches(r, c.dataset.filter)).length;
    c.innerHTML = `${c.dataset.filter === "all" ? "All" : c.dataset.filter === "behind" ? "Can pull" : c.dataset.filter === "dirty" ? "Local changes" : "Not pushed"}<span class="n">${n}</span>`;
    c.classList.toggle("active", c.dataset.filter === gitFilter);
  });

  const q = $("git-search").value.trim().toLowerCase();
  const shown = repos.filter((r) => gitMatches(r, gitFilter) && (!q || r.name.toLowerCase().includes(q) || r.path.toLowerCase().includes(q)));
  $("git-empty").classList.toggle("hidden", shown.length > 0 || !repos.length);
  $("git-empty").textContent = "Nothing here.";
  $("git-repos").innerHTML = shown
    .map((r) => {
      const badges = [];
      if (r.behind) badges.push(`<span class="badge behind" title="New commits on ${esc(r.upstream || "the remote")}">↓ ${r.behind}</span>`);
      if (r.ahead) badges.push(`<span class="badge ahead" title="Commits not pushed yet">↑ ${r.ahead}</span>`);
      if (r.conflicts) badges.push(`<span class="badge conflict">${r.conflicts} conflict${r.conflicts > 1 ? "s" : ""}</span>`);
      const local = r.changed + r.untracked;
      if (local) badges.push(`<span class="badge dirty toggle" data-act="files" title="Show the files">● ${local} changed</span>`);
      if (!badges.length && !r.error) badges.push('<span class="badge clean">up to date</span>');
      const sub = r.lastCommit ? `${esc(r.lastCommit)} · ${esc(r.lastWhen || "")}` : esc(r.path);
      return `<div class="repo" data-path="${esc(r.path)}" title="${esc(r.path)}">
        <div class="repo-body">
          <div class="repo-head">
            <span class="repo-name">${esc(r.name)}</span>
            ${r.branch ? `<span class="branch">${gitIcons.branch}${esc(r.branch)}</span>` : ""}
            ${badges.join("")}
          </div>
          <div class="repo-sub">${sub}</div>
          ${r.error ? `<div class="repo-note err">${esc(r.error)}</div>` : r.note ? `<div class="repo-note">${esc(r.note)}</div>` : ""}
          ${gitOpenFiles.has(r.path) ? `<div class="repo-files">${gitOpenFiles.get(r.path) === null ? "Loading…"
            : gitOpenFiles.get(r.path).length ? gitOpenFiles.get(r.path).map((f) => {
                const c = f.code.trim() || "M";
                const cls = c === "??" || c.includes("A") ? "new" : c.includes("D") ? "del" : "";
                return `<div class="repo-file"><b class="${cls}">${esc(c === "??" ? "new" : c)}</b><span title="${esc(f.path)}">${esc(f.path)}</span></div>`;
              }).join("") : "No local changes."}</div>` : ""}
        </div>
        <div class="repo-actions">
          ${r.busy ? `<span class="spinner"></span><span class="row-sub">${esc(r.busy)}</span>` : ""}
          ${!r.busy && r.behind ? `<button class="btn small primary" data-act="gitPull">${gitIcons.pull}Pull</button>` : ""}
          ${!r.busy && r.ahead && !r.behind ? `<button class="btn small" data-act="gitPush">${gitIcons.push}Push</button>` : ""}
          <button class="icon-btn" data-act="more" title="More">${gitIcons.more}</button>
        </div>
      </div>`;
    })
    .join("");

  $("git-roots").innerHTML = (g.roots || [])
    .map((p) => `<div class="root-row" data-path="${esc(p)}">${icons.folder}<span class="mono">${esc(p)}</span>
      <button class="icon-btn" data-act="remove" title="Remove">${icons.x}</button></div>`)
    .join("");
  $("git-unhide").classList.toggle("hidden", !g.hidden);
  $("git-unhide").textContent = `Show hidden (${g.hidden || 0})`;
  $("git-auto").checked = !!g.autoFetch;
}

$("git-fetch").onclick = () => send("gitFetchAll");
$("git-pull").onclick = () => send("gitPullAll");
$("git-add-root").onclick = () => send("gitAddRoot");
$("git-unhide").onclick = () => send("gitUnhide");
$("git-auto").addEventListener("change", (e) => send("gitAuto", { on: e.target.checked }));
$("git-search").addEventListener("input", () => git && renderGit(git));
$("git-filters").addEventListener("click", (e) => {
  const c = e.target.closest(".chip");
  if (!c) return;
  gitFilter = c.dataset.filter;
  if (git) renderGit(git);
});
$("git-roots").addEventListener("click", (e) => {
  const b = e.target.closest("[data-act=remove]");
  if (b) send("gitRemoveRoot", { path: b.closest(".root-row").dataset.path });
});
$("git-repos").addEventListener("click", (e) => {
  const el = e.target.closest("[data-act]");
  const row = e.target.closest(".repo");
  if (!el || !row) return;
  const path = row.dataset.path;
  if (el.dataset.act === "gitPull") return send("gitPull", { path });
  if (el.dataset.act === "gitPush") return send("gitPush", { path });
  if (el.dataset.act === "files") {
    if (gitOpenFiles.has(path)) gitOpenFiles.delete(path);
    else { gitOpenFiles.set(path, null); send("gitFiles", { path }); }
    return renderGit(git);
  }
  e.stopPropagation();
  const r = (git?.repos || []).find((x) => x.path === path);
  if (!r) return;
  menu.innerHTML = `<div class="menu-title">${esc(r.name)}</div>
    <button data-git="pull">Pull</button>
    ${r.ahead ? '<button data-git="push">Push</button>' : ""}
    ${(r.changed + r.untracked) && r.behind ? '<button data-git="stash">Stash, pull and put changes back</button>' : ""}
    <button data-git="fetch">Fetch</button>
    ${r.changed + r.untracked ? '<button data-git="files">Show changed files</button>' : ""}
    <hr>
    <button data-git="code">Open in VS Code</button>
    ${r.sln ? '<button data-git="vs">Open in Visual Studio</button>' : ""}
    <button data-git="terminal">Open in Terminal</button>
    <button data-git="folder">Show in Explorer</button>
    ${r.web ? '<button data-git="web">Open on GitHub</button>' : ""}
    <hr>
    <button data-git="hide" class="danger">Hide from this list</button>`;
  menu.querySelectorAll("button").forEach((x) =>
    (x.onclick = () => {
      const a = x.dataset.git;
      if (a === "pull") send("gitPull", { path });
      else if (a === "push") send("gitPush", { path });
      else if (a === "stash") send("gitStashPull", { path });
      else if (a === "files") { gitOpenFiles.set(path, null); send("gitFiles", { path }); renderGit(git); }
      else if (a === "fetch") send("gitFetch", { path });
      else if (a === "hide") send("gitHide", { path });
      else send("gitOpen", { path, how: a });
      hideMenu();
    })
  );
  menu.classList.remove("hidden");
  const b = el.getBoundingClientRect();
  menu.style.left = Math.min(b.right - menu.offsetWidth, innerWidth - menu.offsetWidth - 8) + "px";
  menu.style.top = Math.min(b.bottom + 4, innerHeight - menu.offsetHeight - 8) + "px";
});
document.querySelector('[data-page="git"]').addEventListener("click", () => {
  if (Date.now() - gitOpened > 60000 && !git?.busy) { gitOpened = Date.now(); send("gitRefresh"); }
});

// MARK: Maintenance

let maint = null;
let mtChecked = null;              // Set of ticked ids (from C# until the user changes it)
let mtScanClick = 0;

function renderMaint(m) {
  maint = m;
  renderLeftovers(m);
  if (!mtChecked) mtChecked = new Set(m.selected || []);
  const items = m.items || [];
  const ticked = items.filter((i) => mtChecked.has(i.id) && !i.blocked);
  const total = ticked.reduce((n, i) => n + (i.size || 0), 0);

  $("mt-total").textContent = m.scanned ? size2(total) : "–";
  const bits = [];
  if (m.scanned) bits.push(`Scanned at ${m.scanned}`);
  if (m.lastRun) bits.push(`last cleaned ${m.lastRun}`);
  if (m.freedTotal) bits.push(`${size2(m.freedTotal)} freed so far`);
  $("mt-summary").textContent = bits.length ? bits.join(" · ") : "Scan to see how much space caches and temporary files use.";
  $("mt-busy").classList.toggle("hidden", !m.busy);
  $("mt-busy-text").textContent = m.busy || "";
  $("mt-result").classList.toggle("hidden", !m.result);
  $("mt-result-text").textContent = m.result || "";
  $("mt-scan").disabled = !!m.busy;
  $("mt-rp").disabled = !!m.busy;
  $("mt-clean").disabled = !!m.busy || ticked.length === 0;
  $("mt-clean-label").textContent = ticked.length ? `Clean ${ticked.length}${total ? " · " + size2(total) : ""}` : "Clean";

  $("mt-items").innerHTML = items
    .map((i) => `<label class="mt-row" title="${esc(i.description)}">
      <input type="checkbox" data-id="${esc(i.id)}"${mtChecked.has(i.id) ? " checked" : ""}>
      <span class="app-body">
        <div class="app-name">${esc(i.name)}</div>
        <div class="app-sub">${esc(i.description)}</div>
        ${i.note ? `<div class="mt-note">${esc(i.note)}</div>` : ""}
        ${i.blocked ? `<div class="mt-blocked">${esc(i.blocked)}</div>` : ""}
      </span>
      <span class="app-mem">${!i.hasSize ? "" : m.scanned ? size2(i.size) : "–"}</span>
    </label>`)
    .join("");
  $("mt-items").querySelectorAll("input[data-id]").forEach((c) =>
    c.addEventListener("change", () => {
      if (c.checked) mtChecked.add(c.dataset.id); else mtChecked.delete(c.dataset.id);
      send("mtSelect", { ids: [...mtChecked] });
      renderMaint(maint);
    })
  );

  $("mt-rp-sub").textContent = m.lastRestorePoint
    ? `Last one from Grim: ${m.lastRestorePoint}` + (m.restoreAgeDays >= 30 ? " — over a month ago, worth making a new one." : ".")
    : "A snapshot of Windows settings, drivers and programs to go back to if an update or install breaks something. Windows asks for permission.";
  const auto = $("mt-auto");
  if (document.activeElement !== auto) auto.value = String(m.autoDays || 0);
}

$("mt-scan").onclick = () => send("mtScan");

// Leftovers of removed programs
const lfChecked = new Set();
function renderLeftovers(m) {
  const list = m.leftovers || [];
  [...lfChecked].forEach((p) => { if (!list.some((l) => l.path === p)) lfChecked.delete(p); });
  $("lf-list").innerHTML = list.map((l) => `<label class="lf-row" title="${esc(l.path)}">
      <input type="checkbox" data-path="${esc(l.path)}"${lfChecked.has(l.path) ? " checked" : ""}>
      <span class="app-body">
        <div class="app-name">${esc(l.name)}${l.admin ? '<span class="app-tag" title="Windows asks for permission to move this one">Admin</span>' : ""}</div>
        <div class="app-sub">${esc(l.where)} · last used ${esc(l.lastUsed)}</div>
      </span>
      <span class="app-mem">${size2(l.size)}</span>
      <button class="icon-btn" data-open="${esc(l.path)}" title="Show in Explorer">${icons.folder}</button>
    </label>`).join("");
  const chosen = list.filter((l) => lfChecked.has(l.path));
  $("lf-actions").classList.toggle("hidden", list.length === 0);
  $("lf-summary").textContent = chosen.length
    ? `${chosen.length} selected · ${size2(chosen.reduce((n, l) => n + l.size, 0))}`
    : `${list.length} found · ${size2(list.reduce((n, l) => n + l.size, 0))}`;
  $("lf-recycle").disabled = !!m.busy || chosen.length === 0;
  $("lf-scan").disabled = !!m.busy;
  $("lf-scan").textContent = m.leftoversScanned ? "Scan again" : "Find leftovers";
  $("lf-status").classList.toggle("hidden", !m.leftoverStatus);
  $("lf-status-text").textContent = m.leftoverStatus || "";
}
$("lf-scan").onclick = () => send("lfScan");
$("lf-list").addEventListener("click", (e) => {
  const open = e.target.closest("[data-open]");
  if (open) { e.preventDefault(); send("lfOpen", { path: open.dataset.open }); }
});
$("lf-list").addEventListener("change", (e) => {
  const c = e.target.closest("input[data-path]");
  if (!c) return;
  if (c.checked) lfChecked.add(c.dataset.path); else lfChecked.delete(c.dataset.path);
  if (maint) renderLeftovers(maint);
});
$("lf-recycle").onclick = async () => {
  const paths = [...lfChecked];
  if (paths.length && await ask(`Move ${paths.length} folder${paths.length > 1 ? "s" : ""} to the Recycle Bin?`, "You can restore them from there.", "Move")) send("lfRecycle", { paths });
};
$("mt-clean").onclick = async () => {
  const ids = (maint?.items || []).filter((i) => mtChecked.has(i.id) && !i.blocked).map((i) => i.id);
  if (ids.includes("recycle") && !await ask("Empty the Recycle Bin?", "Recycle Bin is ticked. Emptying it can't be undone.", "Clean and empty", true)) return;
  if (ids.length) send("mtClean", { ids });
};
$("mt-rp").onclick = () => send("mtRestorePoint");
$("mt-auto").addEventListener("change", (e) => send("mtAuto", { days: Number(e.target.value) }));
document.querySelectorAll("[data-tool]").forEach((b) => (b.onclick = () => send("mtTool", { name: b.dataset.tool })));
document.querySelector('[data-page="maint"]').addEventListener("click", () => {
  if (Date.now() - mtScanClick > 30000 && !maint?.busy) { mtScanClick = Date.now(); send("mtScan"); }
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
  else if (msg.type === "thumb") { thumbs.set(msg.id, msg.src); if (state) { renderTransfers(state.transfers || []); renderHome(state); } }
  else if (msg.type === "stats") renderStats(msg.stats || {});
  else if (msg.type === "maint") renderMaint(msg);
  else if (msg.type === "update") renderUpdate(msg);
  else if (msg.type === "spot") renderSpot(msg);
  else if (msg.type === "speaker") renderSpeaker(msg);
  else if (msg.type === "musicbot") renderMusicBot(msg);
  else if (msg.type === "mbReply") { if (msg.text) mbToast(msg.text); }
  else if (msg.type === "go") goTo(msg.page);
  else if (msg.type === "remoteFiles") renderRemoteFiles(msg);
  else if (msg.type === "remoteFetch") remoteFetched(msg);
  else if (msg.type === "git") renderGit(msg);
  else if (msg.type === "gitFiles") { if (gitOpenFiles.has(msg.path)) { gitOpenFiles.set(msg.path, msg.files || []); if (git) renderGit(git); } }
  else if (msg.type === "mic") renderMic(msg);
  else if (msg.type === "grab") renderGrab(msg);
  else if (msg.type === "displays") renderDisplays(msg);
  else if (msg.type === "awake") renderAwake(msg);
  else if (msg.type === "awakeApps") {
    const sel = $("awake-app");
    sel.innerHTML = '<option value="">While an app runs…</option>' + (msg.apps || []).map((a) => `<option value="${esc(a)}">${esc(a)}</option>`).join("");
  }
  else if (msg.type === "drag") {
    overlay.classList.toggle("hidden", !msg.on);
    zone.classList.toggle("over", !!msg.on);
    if (!msg.on) dragDepth = 0;
  }
  else if (msg.type === "profile") { profile = msg; if (state) renderAccount(state); }
}

if (wv) {
  wv.addEventListener("message", (e) => onMessage(e.data));
  send("ready");
  watchStats();
} else {
  // Preview in a normal browser: sample data.
  onMessage({ type: "speaker", supported: true, busy: false, connected: "bt1", auto: true, last: "bt1", status: "Playing RS iPhone's audio on this PC.",
    devices: [{ id: "bt1", name: "RS iPhone" }] });
  onMessage({ type: "spot", hotkey: "Alt + Space", files: true, filesAvailable: true, shelfEdge: true, shelfCount: 3,
    pins: [{ id: "app:a", title: "Visual Studio 2026", kind: "App", exists: true }, { id: "cmd:grim.grab", title: "Grab text from the screen", kind: "Action", exists: true },
           { id: "file:x", title: "Old Project.sln", kind: "File or folder", exists: false }] });
  onMessage({ type: "update", current: "2.1.0", auto: true, selfUpdate: true, progress: 0, checkedAt: "7:14 PM",
    available: { version: "2.2.0", title: "Grim 2.2.0", notes: "- Browse files on Grim for iPhone\n- Updates from GitHub", page: "" } });
  onMessage({
    type: "state", device: "RS-GAMING-PC", receiveDir: "C:\\Users\\rs\\Downloads\\Grim", ready: true, error: null,
    devices: [
      { name: "RS iPhone", connected: true, connecting: false, paired: true, files: true },
      { name: "RS’s MacBook Pro", connected: false, connecting: true },
      { name: "RSs-iMac", connected: false, connecting: false },
    ],
    phones: [
      { name: "RS iPhone", online: true, model: "iPhone 15 Pro", os: "iOS 26.2", app: "1.6", battery: 0.82, charging: true, lowPower: false, thermal: "nominal", storageFree: 41e9, storageTotal: 256e9, library: 12.4e9, seen: Date.now() },
      { name: "Mom’s iPhone", online: false, model: "iPhone 13", os: "iOS 18.5", app: "1.5", battery: 0.14, charging: false, lowPower: true, thermal: "fair", storageFree: 6e9, storageTotal: 128e9, seen: Date.now() - 3 * 3600e3 },
    ],
    transfers: [
      { id: 1, name: "WZ-5.2-Debug-unsigned.ipa", peer: "RS iPhone", sending: true, fraction: 0.62, state: "active", status: "", size: 184e6, done: 114e6, speed: 23.4e6, eta: 3, hasFile: true },
      { id: 2, name: "IMG_4821.HEIC", peer: "RS iPhone", sending: false, fraction: 1, state: "done", status: "Received from RS iPhone", size: 3.1e6, hasFile: true },
      { id: 3, name: "backup.zip", peer: "RSs-iMac", sending: true, fraction: 0.2, state: "failed", status: "Connection closed." },
    ],
    clipboardSync: true,
    clips: [
      { id: "a", text: "https://github.com/alsh3la/GrimDrop/pull/1", from: "RS iPhone", time: "7:12 PM", pinned: true },
      { id: "b", text: "Get-NetAdapter Ethernet | ft Name, LinkSpeed", from: "This PC", time: "7:05 PM", pinned: false },
    ],
    notifications: true, receiveDefault: true,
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
    candidate: "Hollow Knight", auto: true, autoReopen: true, highPerf: true, planSwitched: true, activeGame: "Grand Theft Auto V",
    powerNote: "High performance power plan on until you reopen your apps.",
    games: [
      { path: "c:\\gta5.exe", name: "Grand Theft Auto V", close: 3, ids: ["c:\\chrome.exe", "c:\\onedrive.exe", "c:\\steam.exe"], playing: true },
      { path: "c:\\cod.exe", name: "Call of Duty", close: null, playing: false },
    ],
  });
  for (let i = 0; i < 60; i++)
    onMessage({ type: "stats", stats: { cpu: 18 + 14 * Math.sin(i / 6) + (i % 7), ram: (12 + i / 30) * 2 ** 30, ramTotal: 31.9 * 2 ** 30,
      gpuName: "NVIDIA GeForce RTX 3060", gpu: i > 30 ? 92 + (i % 5) : 12 + (i % 9), gpuTemp: i > 30 ? 60 + i / 10 : 44, gpuPower: 158,
      fan: 54, vram: 8.6 * 2 ** 30, vramTotal: 12 * 2 ** 30, uptime: 13200 } });
  onMessage({ type: "profile", name: "RS", picture: null, custom: false });
  onMessage({ type: "musicbot", configured: true, cloud: true, online: true, running: true, busy: false, error: null, auto: false, panel: "https://example.com/?t=x",
    folder: "D:\\Projects\\GrimDrop\\MusicBot", log: ["Emulator kept light", "PlayStation App opened", "Cloud: connected"],
    profiles: [{ id: "1", name: "Ali", link: "x" }, { id: "2", name: "Omar", link: "y" }],
    dev: { emulator: "mumu", index: 1, device: "auto", iphone: "", instances: [{ index: 0, name: "Main" }, { index: 1, name: "Music bot" }] },
    state: { volume: 70, paused: false, loop: false, position: 97, requests: [], current: { title: "Midnight Drive (Extended Mix)", requested_by: "Ali", duration: 254 },
      queue: [{ title: "Desert Lights", requested_by: "Omar", duration: 201 }, { title: "Slow Tide (Live Session)", requested_by: "RS", duration: 318 }, { title: "Paper Planets", requested_by: "Ali", duration: 187 }] } });
  onMessage({ type: "awake", on: true, mode: "app", text: "Awake while vmware-vmx is running", screen: false });
  onMessage({ type: "displays", status: null, inputs: [{ code: 15, name: "DisplayPort 1" }, { code: 17, name: "HDMI 1" }],
    presets: {}, list: [{ id: "\\\\.\\DISPLAY1#0", name: "AOC Q27G2 · Display 1", brightness: 45, contrast: 50, input: 15, primary: true }] });
  onMessage({ type: "grab", hotkey: "Ctrl + Alt + T", error: null, status: null, languages: ["English (United States)"], hasArabic: false,
    history: [{ id: "1", text: "Get-NetAdapter Ethernet | ft Name, LinkSpeed", language: "English (United States)", thumb: "", time: "11:41 PM" },
              { id: "2", text: "", language: "", thumb: "", time: "11:40 PM" }] });
  onMessage({ type: "mic", muted: true, count: 2, hotkey: "Ctrl + Alt + M", error: null, allMics: true, badge: true, badgePosition: "top", sound: true });
  onMessage({
    type: "git", busy: null, result: "Fetched 6 repositories · 2 can be pulled · 2 with local changes.", gitVersion: "2.47.1.windows.1",
    checkedAt: "11:08 PM", autoFetch: true, hidden: 1, roots: ["D:\\Projects", "C:\\Users\\rs\\source\\repos"],
    repos: [
      { path: "D:\\Projects\\GrimDrop", name: "GrimDrop", branch: "main", upstream: "origin/main", ahead: 0, behind: 3, changed: 0, untracked: 0, conflicts: 0, lastCommit: "Browse PC files from Grim", lastWhen: "12 minutes ago", web: true, sln: true },
      { path: "D:\\Projects\\WZ", name: "WZ", branch: "main", upstream: "origin/main", ahead: 1, behind: 0, changed: 4, untracked: 2, conflicts: 0, lastCommit: "Grim: browse the PC's files", lastWhen: "40 minutes ago", web: true },
      { path: "D:\\Projects\\GrimFinder", name: "GrimFinder", branch: "feat/pc-files", upstream: "origin/feat/pc-files", ahead: 0, behind: 0, changed: 0, untracked: 0, conflicts: 0, lastCommit: "Mac Drop: list/fetch protocol", lastWhen: "35 minutes ago", web: true, busy: "Fetching…" },
      { path: "D:\\Projects\\simbox", name: "simbox", branch: "master", upstream: "origin/master", ahead: 2, behind: 5, changed: 1, untracked: 0, conflicts: 0, lastCommit: "wip", lastWhen: "3 days ago", web: true, note: "Your branch and the remote both have new commits. Merge or rebase it yourself." },
      { path: "D:\\Projects\\Reims-Go", name: "Reims-Go", branch: "main", upstream: "origin/main", ahead: 0, behind: 0, changed: 0, untracked: 0, conflicts: 0, lastCommit: "Release 1.4", lastWhen: "2 weeks ago", web: true },
    ],
  });
  onMessage({
    type: "maint", busy: null, result: "Freed 3.4 GB.", scanned: "9:58 PM", autoDays: 7, lastRun: "13 Dec, 9:58 PM",
    lastRestorePoint: "13 Dec 2026, 10:01 PM", restoreAgeDays: 0, freedTotal: 3.4 * 2 ** 30,
    selected: ["temp", "crash", "browser-chrome", "browser-edge", "discord", "dns"], leftoversScanned: true,
    leftovers: [
      { path: "C:\\Users\\rs\\AppData\\Roaming\\Overwolf", name: "Overwolf", where: "AppData › Roaming", size: 812e6, admin: false, lastUsed: "3 Mar 2026" },
      { path: "C:\\ProgramData\\Avast Software", name: "Avast Software", where: "ProgramData", size: 1.4e9, admin: true, lastUsed: "17 Jan 2026" },
      { path: "C:\\Users\\rs\\AppData\\Local\\Spotify", name: "Spotify", where: "AppData › Local", size: 2.2e9, admin: false, lastUsed: "2 Sep 2026" },
    ],
    items: [
      { id: "temp", name: "Temporary files", description: "Your temp folder, and Windows' temp folder where allowed. Files from the last 24 hours stay (installers may still use them).", safe: true, size: 2.1 * 2 ** 30, files: 4120, hasSize: true },
      { id: "crash", name: "Crash dumps and error reports", description: "Saved app crash dumps and Windows Error Reporting files.", safe: true, size: 380 * 2 ** 20, hasSize: true },
      { id: "browser-chrome", name: "Google Chrome cache", description: "Cached pages, images and scripts. Cookies, logins, history and tabs stay.", safe: true, size: 1.2 * 2 ** 30, blocked: "Close Google Chrome to clean its cache.", hasSize: true },
      { id: "browser-edge", name: "Microsoft Edge cache", description: "Cached pages, images and scripts. Cookies, logins, history and tabs stay.", safe: true, size: 420 * 2 ** 20, hasSize: true },
      { id: "discord", name: "Discord cache", description: "Cached images and media. Your login and settings stay.", safe: true, size: 610 * 2 ** 20, hasSize: true },
      { id: "shaders", name: "Shader caches (DirectX, NVIDIA)", description: "Compiled game shaders.", note: "Games rebuild them on the next launch, so the first minutes can stutter. Useful after a driver update or when a game glitches.", safe: false, size: 1.6 * 2 ** 30, hasSize: true },
      { id: "dns", name: "DNS cache", description: "Forgets cached website addresses (ipconfig /flushdns). Helps when a site or game server won't load.", safe: true, hasSize: false },
      { id: "recycle", name: "Recycle Bin", description: "Empties the Recycle Bin on every drive.", note: "Can't be undone. Never part of automatic cleaning.", safe: false, size: 800 * 2 ** 20, hasSize: true },
    ],
  });
  if (location.hash === "#pair") onMessage({ type: "invite", id: "x", name: "RS iPhone", code: "482 917" });
  if (location.hash.startsWith("#page-")) document.querySelector(`[data-page="${location.hash.slice(6)}"]`)?.click();
}
