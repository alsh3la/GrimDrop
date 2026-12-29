// Sample data, only when the page is opened in a normal browser (tests and design work).
"use strict";

if (!wv) {
  onMessage({ type: "speaker", supported: true, busy: false, connected: "bt1", auto: true, last: "bt1", status: "Playing RS iPhone's audio on this PC.",
    devices: [{ id: "bt1", name: "RS iPhone" }] });
  {
    const at = (days, h = 9, m = 0) => { const d = new Date(); d.setDate(d.getDate() + days); d.setHours(h, m, 0, 0); return cdSeconds(d); };
    const ev = (n, title, emoji, targetDate, more = {}) => ({ id: `AAAAAAAA-0000-0000-0000-00000000000${n}`, title, emoji, targetDate, accentHex: "theme", createdAt: at(-40), modifiedAt: 1, ...more });
    const year = cdHijri(new Date()).y, ramadan = [year, year + 1].map((y) => cdFromHijri(y, 9, 1)).find((d) => d > new Date());
    ramadan.setHours(0, 0, 0, 0);
    onMessage({ type: "countdowns", alerts: true, peers: [{ name: "RS iPhone", at: Date.now() - 3600e3 }], events: [
      ev(1, "Flight to Istanbul", "sf:airplane", at(12, 6, 45), { accentHex: "#38BDF8", category: "Travel", reminderOffsets: [1440, 60] }),
      ev(2, "عيد ميلاد سارة", "num:30", at(12, 20), { accentHex: "#FBBF24", repeatDays: 365 }),
      ev(3, "Ramadan", "🌙", cdSeconds(ramadan), { hijri: true, hijriYearly: true, milestoneAlerts: true }),
      ev(4, "Car registration", "🚗", at(46, 8), { accentHex: "#4ADE80", category: "Errands" }),
      ev(5, "CIPS exam", "📚", at(-6, 10), { category: "Study" }),
    ] });
  }
  onMessage({ type: "spot", hotkey: "Alt + Space", files: true, filesAvailable: true, shelfEdge: true, shelfCount: 3,
    pins: [{ id: "app:a", title: "Visual Studio 2026", kind: "App", exists: true }, { id: "cmd:grim.grab", title: "Grab text from the screen", kind: "Action", exists: true },
           { id: "file:x", title: "Old Project.sln", kind: "File or folder", exists: false }] });
  onMessage({ type: "update", current: "2.1.0", auto: true, selfUpdate: true, autoInstall: true, installed: "C:\\Users\\rs\\AppData\\Local\\Programs\\Grim", progress: 0, checkedAt: "7:14 PM",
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
  onMessage({ type: "musicbot", configured: true, cloud: true, online: true, running: true, busy: false, error: null, auto: false, awake: true, outdated: false, panel: "https://example.com/?t=x",
    health: { ytdlp: { state: "ok", text: "2026.12.18" }, mic: { state: "ok", text: "CABLE Output" }, psapp: { state: "ok", text: "Running" }, player: { state: "ok", text: "Playing" } },
    folder: "D:\\Projects\\GrimDrop\\MusicBot", log: ["Emulator kept light", "PlayStation App opened", "Cloud: connected"],
    profiles: [{ id: "1", name: "Ali", link: "x" }, { id: "2", name: "Omar", link: "y" }],
    dev: { emulator: "mumu", index: 1, device: "auto", iphone: "", instances: [{ index: 0, name: "Main" }, { index: 1, name: "Music bot" }] },
    state: { version: 3, lists: [{ name: "gaming", count: 24 }, { name: "late night", count: 11 }], telegram: { owner: true, groups: 1 },
      rules: { perUser: 3, cooldown: 10, voteNeed: 2, idleMinutes: 20, autoDelete: 120, radio: false, announce: false }, volume: 70, paused: false, loop: false, position: 97, requests: [], current: { title: "Midnight Drive (Extended Mix)", requested_by: "Ali", duration: 254 },
      queue: [{ title: "Desert Lights", requested_by: "Omar", duration: 201 }, { title: "Slow Tide (Live Session)", requested_by: "RS", duration: 318 }, { title: "Paper Planets", requested_by: "Ali", duration: 187 }] } });
  onMessage({ type: "netblock", busy: null, result: null, failed: false, firewallOff: false, items: [
    { path: "C:\\Program Files\\Editor\\Editor.exe", name: "Editor.exe", programs: 1, folder: false, grim: true },
    { path: "D:\\Games\\Offline Game", name: "Offline Game", programs: 6, folder: true, grim: true },
    { path: "C:\\Tools\\updater.exe", name: "updater.exe", programs: 1, folder: false, grim: false }] });
  onMessage({ type: "discordmusic", token: true, on: true, phase: "on", detail: null, failed: false, awake: false, helper: true, memory: 71 * 2 ** 20,
    log: ["INFO bot: ready", "INFO bot.music: ready in 1.4 s: Desert Lights"],
    state: { name: "Grim-Music#0001", servers: 1, helper: true, playing: [{ server: "RS Lounge", title: "Desert Lights", paused: false, queue: 4 }] } });
  {
    // A made-up PC with 1,240 pictures; answers flList like Grim does.
    const at = (h) => Date.now() - h * 3600e3, home = "C:\\Users\\rs\\";
    const file = (id, name, folder, size, h, kind, more = {}) => ({ id, name, folder: home + folder, size, date: at(h), kind, shot: false, cloud: false, device: null, ...more });
    const files = [
      file(1, "IMG_4821.HEIC", "Downloads\\Grim", 3.1e6, 1, "picture", { device: "RS iPhone" }), file(2, "Clip 2026-12-28.mp4", "Videos\\Captures", 214e6, 20, "video"),
      file(3, "Invoice December.pdf", "Downloads", 182e3, 26, "document"), file(4, "backup.zip", "Desktop", 1.4e9, 50, "archive"),
      file(5, "Desert Lights.flac", "Music\\Albums", 31e6, 70, "audio"), file(6, "setup-x64.exe", "Downloads", 88e6, 90, "app"),
      file(7, "Screenshot 2026-12-20 <b>.png", "Pictures\\Screenshots", 1.2e6, 200, "picture", { shot: true }), file(8, "تقرير السنة.docx", "Documents\\Work", 640e3, 300, "document", { cloud: true }),
      file(9, "save.dat", "Documents", 4e3, 400, "other"),
      ...Array.from({ length: 1237 }, (_, i) => file(100 + i, `Photo ${String(i + 1).padStart(4, "0")}.jpg`, "Pictures\\Trips", 2e6 + (i * 7919) % 5e6, 500 + i * 5, "picture")),
    ];
    const inView = (v) => files.filter((f) => v === "all" || (v === "shots" ? f.shot : v === "received" ? f.device : f.kind === v));
    const total = (l) => ({ count: l.length, bytes: l.reduce((a, f) => a + f.size, 0) });
    onMessage({ type: "files", revision: 1, scanning: false, paused: false, thumbs: false, recent: files.slice(0, 8),
      totals: ["other", "picture", "video", "audio", "document", "archive", "app", "shots", "received"].map((view) => ({ view, ...total(inView(view)) })),
      places: [["desktop", "Desktop", "Desktop"], ["downloads", "Downloads", "Downloads"], ["documents", "Documents", "Documents"], ["pictures", "Pictures", "Pictures"], ["videos", "Videos", "Videos"], ["music", "Music", "Music"], ["received", "Received files", "Downloads\\Grim"]]
        .map(([id, name, path]) => ({ id, name, path: home + path, on: true, here: true })).concat({ id: null, name: "E:\\", path: "E:\\", on: true, here: false }),
      drives: [{ name: "C:", label: "Windows", free: 212e9, total: 1e12 }, { name: "D:", label: "Games", free: 90e9, total: 2e12 }] });
    const real = send;
    send = (cmd, x = {}) => {
      real(cmd, x);
      if (cmd !== "flList") return;
      const words = x.text.toLowerCase().split(" ").filter(Boolean), key = { name: "name", size: "size" }[x.sort] || "date";
      const l = inView(x.view).filter((f) => words.every((w) => f.name.toLowerCase().includes(w)) && f.folder.startsWith(x.folder))
        .sort((a, b) => (a[key] < b[key] ? -1 : a[key] > b[key] ? 1 : 0) * (x.desc ? -1 : 1));
      setTimeout(() => onMessage({ type: "fileList", token: x.token, revision: 1, offset: x.offset, ...total(l), rows: l.slice(x.offset, x.offset + 100) }), 10);
    };
  }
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
