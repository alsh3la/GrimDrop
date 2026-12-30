// Setup guide.
"use strict";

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
      ${feat('<path d="M13 2 4 14h7l-1 8 9-12h-7z"/>', "Play and work better", "Game Boost, maintenance, your Git repositories, a microphone shortcut and copying text from the screen.")}
      ${account && !account.signedIn ? `<div class="card"><div class="row"><div><div class="row-title">Already use Grim on another PC?</div><div class="row-sub">Sign in and bring your setup here.</div></div><button class="btn small" id="welcome-account">Sign in…</button></div></div>` : ""}`;
    if ($("welcome-account")) $("welcome-account").onclick = () => accountOpen(false);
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
