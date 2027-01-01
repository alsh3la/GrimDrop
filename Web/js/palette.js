// Search and run anything (Ctrl+K).
"use strict";

// MARK: Search and run (Ctrl+K)

const palette = $("palette");
const paletteInput = $("palette-input");
let paletteItems = [];
let paletteSel = 0;

function commands() {
  const c = [];
  const add = (group, title, run, hint = "") => c.push({ group, title, run, hint });
  [["home", "Home"], ["send", "Send"], ["files", "Files"], ["clipboard", "Clipboard"], ["games", "Games"], ["boost", "Game Boost"], ["maint", "Maintenance"], ["git", "Git"], ["music", "Music"], ["countdowns", "Countdowns"], ["shortcuts", "Text shortcuts"], ["apps", "Apps"], ["internet", "Internet"], ["convert", "Converter"], ["capture", "Capture"], ["translate", "Translate"], ["remote", "Remote"], ["vault", "Vault"], ["ask", "Ask Grim"], ["settings", "Settings"]]
    .forEach(([id, name]) => { const n = navOrder().indexOf(id) + 1; add("Pages", name, () => goTo(id), id === "settings" ? "Ctrl ," : n < 10 ? `Ctrl ${n}` : ""); });
  [["general", "General"], ["devices", "Devices & access"], ["mic", "Microphone"], ["shortcuts", "Shortcuts"]]
    .forEach(([id, name]) => add("Pages", `Settings › ${name}`, () => { goTo("settings"); openTab(id); }));

  Object.entries(FL_VIEWS).forEach(([id, [name]]) => add("Files", `Files › ${name}`, () => { goTo("files"); flOpenView(id); }));
  (fl?.collections || []).forEach((c) => add("Files", `Files › ${c.name}`, () => { goTo("files"); flOpenView("c:" + c.id); }, "Collection"));
  add("Files", "Files › Favorites", () => { goTo("files"); flOpenView("tag:"); });
  (fl?.tags || []).forEach((t) => add("Files", `Files › ${t.name}`, () => { goTo("files"); flOpenView("tag:" + t.name); }, "Tag"));
  add("Files", "Files › Downloads (sort them)", () => { goTo("files"); flCloseView("downloads"); });
  add("Files", "Files › Storage", () => { goTo("files"); flCloseView("storage"); });
  add("Files", "Files › Changes", () => { goTo("files"); flCloseView("changes"); });
  add("Files", "Files › Folders", () => { goTo("files"); flOpenView("dir"); });
  [...(fl?.pins || []), ...(fl?.places || []).filter((p) => p.here)].forEach((p) => add("Files", `Open in Grim Files: ${p.name}`, () => { goTo("files"); flGo(p.path); }));
  add("Files", "Choose the folders in Files", () => { goTo("files"); flPlaces(true); });
  add("Actions", "Send files…", () => send("pickFiles"), "Ctrl O");
  add("Actions", "Send a folder…", () => send("pickFolder"));
  add("Actions", "Open received files", () => send("openFolder"));
  add("Actions", mic?.muted ? "Unmute microphone" : "Mute microphone", () => send("micToggle"), mic?.hotkey || "");
  add("Actions", "New countdown", () => { goTo("countdowns"); cdOpen(null); });
  add("Actions", "New text shortcut", () => { goTo("shortcuts"); tsOpen(null); });
  mine.forEach((g) => g.apps.forEach((a) => { if (!a.missing) add("My apps", `Open ${a.name}`, () => openMine(a), g.name); }));
  add("Actions", "New app category", () => { goTo("apps"); appsTab("mine"); openCategory(null); });
  add("Actions", "Update apps", () => { goTo("apps"); appsTab("installed"); });
  add("Actions", "Uninstall an app", () => { goTo("apps"); appsTab("installed"); $("ap-search").focus(); });
  add("Actions", "See which apps use the internet", () => goTo("internet"));
  add("Actions", "Convert files…", () => { goTo("convert"); send("cvPick"); });
  add("Actions", "Grab text from the screen", () => send("grabNow"), grab?.hotkey || "");
  [["try", "What it can do"], ["rules", "Your rules"], ["options", "Model and options"]].forEach(([id, name]) => add("Pages", `Ask Grim › ${name}`, () => { goTo("ask"); akGo(id); }));
  add("Actions", "Translate text on the screen", () => send("trScreen"), tr?.keys.Text.label || "");
  add("Actions", "Read a QR code on the screen", () => send("trCode"), tr?.keys.Code.label || "");
  add("Actions", "Take a screenshot", () => send("cpShoot", { whole: false }), cp?.keys.Shot.label || "");
  add("Actions", "Take a screenshot of the whole screen", () => send("cpShoot", { whole: true }), cp?.keys.Full.label || "");
  if (cp?.phase === "on") add("Actions", "Stop recording", () => send("cpStop"), cp.keys.Rec.label || "");
  else if (cp?.supported) { add("Actions", "Record the screen", () => send("cpRecord", { whole: false }), cp.keys.Rec.label || ""); add("Actions", "Record the whole screen", () => send("cpRecord", { whole: true })); }
  if (rc?.version) add("Actions", rc.on ? "Turn remote control off" : "Turn remote control on", () => send("rcTurn", { on: !rc.on }));
  if (rc?.links.length) add("Actions", "Copy the remote control address", () => send("rcCopy", { way: rc.links[0].way }));
  if (vtOpen()) add("Actions", "Lock the vault", () => send("vtLock"));
  add("Actions", "Add a game…", () => { goTo("games"); send("gamesAdd"); });
  add("Actions", "Game Boost now", () => send("gbBoostNow"));
  if (boost?.closed?.length) add("Actions", "Reopen closed apps", () => send("gbReopen"));
  add("Actions", "Scan for junk files", () => { goTo("maint"); send("mtScan"); });
  add("Actions", "Block a program from the internet…", () => { goTo("maint"); send("nbProgram"); });
  add("Actions", "Create a restore point", () => send("mtRestorePoint"));
  add("Actions", "Fetch all repositories", () => { goTo("git"); send("gitFetchAll"); });
  add("Actions", "Pull all repositories", () => { goTo("git"); send("gitPullAll"); });
  if (state) add("Actions", state.clipboardSync ? "Turn off clipboard sync" : "Turn on clipboard sync", () => send("set", { key: "clipboardSync", value: !state.clipboardSync }));
  add("Actions", "Dark theme", () => { applyTheme("dark"); send("set", { key: "theme", value: "dark" }); });
  add("Actions", "Black theme", () => { applyTheme("black"); send("set", { key: "theme", value: "black" }); });
  ACCENTS.forEach(([id, name]) => add("Actions", `Accent color: ${name}`, () => setAccent(id)));
  if (!narrow.matches) add("Actions", sideCollapsed ? "Expand the sidebar" : "Collapse the sidebar", toggleSidebar, "Ctrl B");
  if (!narrow.matches) add("Actions", sideEditing ? "Done editing the sidebar" : "Edit the sidebar: groups, order and icons", () => setSideEditing(!sideEditing));
  add("Actions", pt?.on ? "Shutdown timer: see or change it" : "Shut down after a while…", ptOpen);
  if (pt?.on) add("Actions", "Cancel the shutdown timer", () => send("ptStop"));
  add("Actions", "Keep awake for 1 hour", () => send("awake", { mode: "timer", minutes: 60 }));
  add("Actions", "Keep awake until transfers finish", () => send("awake", { mode: "transfers" }));
  add("Actions", "Stop keeping awake", () => send("awake", { mode: "off" }));
  ["night", "day", "game"].forEach((p) => add("Actions", `Display preset: ${p[0].toUpperCase() + p.slice(1)}`, () => send("dispPreset", { name: p })));
  add("Actions", "Open Spotlight", () => send("spotOpen"), spot?.hotkey || "");
  add("Actions", "Play iPhone audio on this PC", () => muOpen("pc", "mu-iphone"), "Experimental");
  add("Actions", "Open the Shelf", () => send("shelfOpen"), spot?.shelfCount ? `${spot.shelfCount} items` : "");
  if (mb?.configured && mb.cloud) {
    add("Music Bot", mb.online || mb.running ? "Turn the music bot off" : "Start the music bot", () => muPower("party"));
    if (mb.online) add("Music Bot", "Skip this song", () => send("mbCmd", { text: "skip" }));
    [["mu-limits", "Limits for friends"], ["mu-telegram", "Telegram group"], ["mu-setup", "Setup"]].forEach(([id, name]) => add("Music Bot", `PlayStation party › ${name}`, () => muOpen("party", id)));
    (mb.state?.lists || []).forEach((l) => add("Music Bot", `Queue the playlist “${l.name}”`, () => send("mbCmd", { text: "load " + l.name }), `${l.count} songs`));
  }
  Object.entries(MU_PLACES).forEach(([id, p]) => add("Pages", `Music › ${p.name}`, () => muOpen(id)));
  mu.lists.forEach((l) => add("Music", `Play “${l.name}” on this PC`, () => muPlayList(l), `${l.songs.length} songs`));
  add("Actions", "Edit Home: add, move and resize cards", () => { goTo("home"); hbEdit(true); });
  if (dm?.token) add("Actions", dm.on ? "Turn the Discord bot off" : "Turn the Discord bot on", () => send("dmOn", { on: !dm.on }));
  if (account) add("Actions", account.signedIn ? "Sync my setup now" : "Sign in to your account…", () => { $("account").click(); if (account.signedIn) send("accSync"); else accountOpen(); });
  add("Actions", "Back up my setup…", backUp);
  add("Actions", "Restore a setup…", () => send("bkPick"));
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
    : all.filter((c) => c.group !== "Repositories" && c.group !== "Files" && c.group !== "My apps");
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
