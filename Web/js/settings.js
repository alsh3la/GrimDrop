// Updates, Spotlight, iPhone audio, the account card, displays and keep awake.
"use strict";

// Updates from GitHub Releases
let upd = null;
const readyText = (u) => `Grim ${u.ready} is downloaded. It starts by itself when Grim is free${u.waiting ? ` (now ${u.waiting})` : ""}.`;
function renderUpdate(u) {
  upd = u;
  $("up-current").textContent = u.current || "";
  $("up-auto").checked = !!u.auto;
  $("up-auto-sub").textContent = u.autoInstall
    ? "Downloads a new Grim by itself and restarts into it when you aren’t using it: no game, no transfer, no music, and the window closed or untouched for 10 minutes."
    : "This copy was built on this PC, so it only tells you when there’s a new Grim. A Grim.exe from GitHub updates itself.";
  $("up-place").classList.toggle("hidden", !u.installed);
  $("up-place").textContent = u.installed ? `Installed in ${u.installed}. Any Grim.exe you open uses this one.` : "";
  $("up-check").disabled = !!u.busy;
  $("up-status").textContent = u.busy || u.status || (u.ready ? readyText(u) : "")
    || (u.available ? `Grim ${u.available.version} is available.` : u.checkedAt ? `Up to date · checked at ${u.checkedAt}` : "Not checked yet.");
  const a = u.available;
  $("update-card").classList.toggle("hidden", !a);
  if (!a) return;
  const downloading = (u.busy || "").startsWith("Downloading") || (u.busy || "").startsWith("Restarting");
  $("update-title").textContent = `Grim ${a.version} is available`;
  $("update-sub").textContent = u.busy || u.status || (u.ready ? readyText(u) : "")
    || (u.selfUpdate ? `You have ${u.current}. Grim will download it, restart and keep your settings.`
                     : `You have ${u.current}. This copy isn't the one-file Grim.exe, so Download opens the release page.`);
  $("update-go").textContent = u.ready ? "Restart now" : u.selfUpdate ? "Update and restart" : "Download";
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
  if (s.accent) applyAccent(s.accent);
  layoutFromApp(s.sidebar);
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
  $("awake-dot").className = "awake-dot" + (a.on || a.hold ? " on" : "");
  $("awake-text").textContent = a.text;
  statusItem("sb-awake", a.on || a.hold ? a.text : "");
  $("sb-awake").title = a.on ? "Click to let Windows sleep again" : "Because the music bot is on. Click to change it.";
  awakeByBot = !a.on && !!a.hold;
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
