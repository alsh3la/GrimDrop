// Sample data, only when the page is opened in a normal browser (tests and design work).
"use strict";

let sampleGameInfo = null;
/** Made-up words: Copper Sky has timed ones in its file, Tin Roof plain ones, Paper Planets none anywhere; the rest come from LRCLIB. */
function sampleLyrics(x, chosen) {
  const t = x.song.title, words = ["Streetlights hum <b>low</b> tonight", "The last bus hums along", "", "Copper on the window glass", "سماء من نحاس فوق المدينة", "And nobody is wrong", "Hold the morning where it is\nدع الصباح في مكانه", "Hold it till the song is gone", "Every road a ribbon now", "Every ribbon, dawn"];
  const from = chosen ? "online" : t === "Paper Planets" ? "none" : ["Copper Sky", "Tin Roof"].includes(t) ? "file" : x.online ? "online" : "none", timed = from !== "none" && (chosen || t !== "Tin Roof");
  return { type: "lyrics", key: x.song.key, from, chosen, shift: 0, timed, title: t, artist: x.song.artist, lines: from === "none" ? null : words.map((text, i) => ({ at: timed ? 1 + i * 2 : null, text })) };
}
const samplePrice = { url: "https://gg.deals/game/portal-2/", currency: "USD", stores: "9.99", storesLow: "0.99", keyshops: "4.5", keyshopsLow: null };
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
  onMessage({ type: "account", signedIn: true, name: "rs", address: "https://rs-account.example.workers.dev", at: "30/12/2026 10:15", offer: null });
  onMessage({ type: "drive", connected: true, asking: false, busy: false, problem: null, help: null, at: Date.now(), unplayable: 2, used: 412e6, folder: "", shared: true, space: 2000, spaces: [500, 2000, 5000, 20000], saveTo: "C:\\Users\\rs\\Music\\Google Drive", saving: null });
  onMessage({ type: "driveSongs", folders: [{ id: "f1", path: "Music › Road trip" }, { id: "f2", path: "Music › أغاني" }], choices: [{ id: "f0", path: "Music" }, { id: "f1", path: "Music › Road trip" }, { id: "f2", path: "Music › أغاني" }],
    songs: [["d1", "f1", "Harbor Lights", "Mina Sol", "Late Coast", 214, true], ["d2", "f1", "Open Windows", "Mina Sol", "", 0], ["d3", "f1", "Tape <b>Nine</b>", "", "", 0], ["d4", "f2", "ليل البحر", "سالم", "", 0], ["d5", "f2", "طريق", "", "", 0]]
      .map(([id, folder, title, artist, album, seconds, here = false]) => ({ id, in: folder, name: `${title}.mp3`, title, artist, album, seconds, size: 8e6, date: 1, here })) });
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
  // Drawn here: the preview has no pictures of real games.
  const drawn = (w, h, color, mark = "") => "data:image/svg+xml," + encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${w} ${h}" width="${w}" height="${h}"><rect width="100%" height="100%" fill="${color}"/><circle cx="${w * 0.7}" cy="${h * 0.35}" r="${h * 0.22}" fill="#fff" opacity=".25"/><path d="M0 ${h}L${w * 0.35} ${h * 0.55}L${w * 0.6} ${h * 0.8}L${w} ${h * 0.5}V${h}z" opacity=".35"/>${mark}</svg>`);
  const sampleArt = (color, source = "steam", author = null) => Object.fromEntries([["cover", 600, 900], ["banner", 920, 430], ["background", 1920, 620]]
    .map(([kind, w, h]) => [kind, { url: drawn(w, h, color), source, author, picked: false }]));
  onMessage({ type: "games", busy: false, waiting: false, scanned: true, artwork: { busy: false, problem: null, online: true, key: false }, games: [
    { key: "steam:271590", source: "steam", name: "Grand Theft Auto V", boost: "c:\\gta5.exe", played: Date.now() - 864e5, playing: true },
    { key: "steam:367520", source: "steam", name: "Hollow Knight", played: Date.now() - 864e5, art: sampleArt("#33506e") },
    { key: "steam:620", source: "steam", name: "Portal 2", art: sampleArt("#a8622c"), played: Date.now() - 4 * 864e5 },
    { key: "epic:Sugar", source: "epic", name: "Rocket League", played: null, art: sampleArt("#4a3f8c", "steamgriddb", "Sample <b>artist</b>") },
    { key: "gog:1207664663", source: "gog", name: "The Witcher 3: Wild Hunt - Game of the Year Edition", played: Date.now() - 500 * 864e5 },
    { key: "xbox:Microsoft.ForzaHorizon5", source: "xbox", name: "Forza Horizon 5" },
    { key: "added:c:\\cod.exe", source: "added", name: "Call of Duty", boost: "c:\\cod.exe" },
    { key: "steam:1", source: "steam", name: "Some <b>Tool</b>", hidden: true },
  ].map((g) => ({ start: { steam: "Steam", epic: "Epic", added: "cod.exe" }[g.source] || null, exePicked: false, art: {}, icon: null, boost: null, played: null, playing: false, hidden: false, ...g })) });
  onMessage({ type: "wishlist", busy: false, problem: null, online: true, account: true, games: [
    { key: "steam:1", name: "Sample <b>Racer</b>", studio: "A Studio", genres: ["Racing", "Sports"], released: "2 May 2025", cover: drawn(300, 450, "#7a3b4a"), price: { currency: "USD", stores: "14.99", storesLow: "14.99", keyshops: "11.20", keyshopsLow: "9.10" } },
    { key: "igdb:2", name: "Sample Quest II", studio: "Another Studio", genres: ["Role-playing", "Adventure"], released: "Q4 2027", coming: true, cover: drawn(300, 450, "#3c6b4f"), price: null },
    { key: "steam:3", name: "Sample Puzzle", studio: "Small Team", genres: ["Puzzle"], released: "9 March 2021", cover: null, price: { currency: "USD", stores: "19.99", storesLow: "4.99", keyshops: null, keyshopsLow: null } },
  ].map((g, n) => ({ page: true, priced: true, coming: false, added: 1000 - n, ...g })) });
  sampleGameInfo = {
    name: "Portal 2", summary: "A puzzle game about walking through walls. This text is a sample <b>made up</b> for the preview.", coming: false, released: "18 April 2011",
    about: Array.from({ length: 6 }, (_, n) => `Paragraph ${n + 1}. A sample description that is long enough to need more than one line on the page, so the button that shows all of it appears.\n\u2022 A point in a list\n\u2022 Another point`).join("\n\n"),
    developers: ["Valve"], publishers: ["Valve"], genres: ["Action", "Adventure"],
    scores: [{ from: "Steam players", value: "98%", about: "Overwhelmingly Positive, 400,000 reviews", url: "https://store.steampowered.com/app/620/" }, { from: "Metacritic", value: "95", about: "out of 100", url: null },
      { from: "IGDB players", value: "91", about: "out of 100, 3,000 ratings", url: "https://www.igdb.com/games/portal-2" }],
    shots: ["#a8622c", "#33506e", "#4a3f8c", "#3c6b4f", "#7a3b4a"].map((c, index) => ({ index, url: drawn(1600, 900, c) })),
    minimum: [{ name: "OS", value: "Windows 7" }, { name: "Processor", value: "3.0 GHz P4" }, { name: "Memory", value: "2 GB RAM" }, { name: "", value: "Broadband connection" }],
    recommended: [{ name: "OS", value: "Windows 10" }, { name: "Memory", value: "4 GB RAM" }],
    links: [{ name: "Official site", url: "https://example.com/" }, { name: "Steam", url: "https://store.steampowered.com/app/620/" }, { name: "Wikipedia", url: "https://en.wikipedia.org/wiki/Portal_2" }],
    sources: [{ name: "Steam", url: "https://store.steampowered.com/app/620/" }, { name: "IGDB", url: "https://www.igdb.com/games/portal-2" }],
  };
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
    party: { signedIn: false, name: "", auto: true, state: "off", text: "", rooms: [] },
    state: { version: 4, auto: { on: true, url: "https://www.youtube.com/playlist?list=PL1", shuffle: true, count: 64 }, lists: [{ name: "gaming", count: 24 }, { name: "late night", count: 11 }], telegram: { owner: true, groups: 1 },
      rules: { perUser: 3, cooldown: 10, voteNeed: 2, idleMinutes: 20, autoDelete: 120, radio: false, announce: false, own: "me", files: "keep", from: "web", songs: "download" }, volume: 70, paused: false, loop: false, position: 97, requests: [], current: { title: "Midnight Drive (Extended Mix)", requested_by: "Ali", duration: 254 },
      queue: [{ title: "Desert Lights", requested_by: "Omar", duration: 201 }, { title: "Slow Tide (Live Session)", requested_by: "RS", duration: 318 }, { title: "Paper Planets", requested_by: "Ali", duration: 187 }] } });
  onMessage({ type: "netblock", busy: null, result: null, failed: false, firewallOff: false, items: [
    { path: "C:\\Program Files\\Editor\\Editor.exe", name: "Editor.exe", programs: 1, folder: false, grim: true },
    { path: "D:\\Games\\Offline Game", name: "Offline Game", programs: 6, folder: true, grim: true },
    { path: "C:\\Tools\\updater.exe", name: "updater.exe", programs: 1, folder: false, grim: false }] });
  onMessage({ type: "discordmusic", token: true, on: true, phase: "on", detail: null, failed: false, awake: false, helper: true, memory: 71 * 2 ** 20,
    log: ["INFO bot: ready", "INFO bot.music: ready in 1.4 s: Desert Lights"],
    state: { name: "Grim-Music#0001", servers: 1, helper: true, at: Date.now(), playing: [{ guild: "10", channel: "101", server: "RS Lounge", title: "Desert Lights", duration: 201, position: 42, by: "Omar", paused: false, loading: false, loop: false, volume: 50, queue: 4,
        next: [["Slow Tide (Live Session)", 318, "RS"], ["Paper Planets", 187, "Ali"], ["أغنية المساء", 243, "RS"]].map(([title, duration, by]) => ({ title, duration, by })) }],
      rooms: [{ guild: "10", server: "RS Lounge", channels: [{ id: "101", name: "General", people: 3 }, { id: "102", name: "Gaming", people: 0 }], lists: [{ id: 1, name: "Chill", count: 18 }, { id: 2, name: "Road trip", count: 32 }] }] } });
  {
    // A made-up PC with 1,240 pictures; answers flList like Grim does.
    const at = (h) => Date.now() - h * 3600e3, home = "C:\\Users\\rs\\";
    const file = (id, name, folder, size, h, kind, more = {}) => ({ id, name, folder: home + folder, size, date: at(h), kind, shot: false, cloud: false, device: null, star: false, tags: [], ...more });
    const files = [
      file(1, "IMG_4821.HEIC", "Downloads\\Grim", 3.1e6, 1, "picture", { device: "RS iPhone" }), file(2, "Clip 2026-12-28.mp4", "Videos\\Captures", 214e6, 20, "video", { game: "Hollow Knight", seconds: 754, width: 2560, height: 1440 }),
      file(3, "Invoice December.pdf", "Downloads", 182e3, 26, "document", { star: true, tags: ["Bills"] }), file(4, "backup.zip", "Desktop", 1.4e9, 50, "archive"),
      file(5, "Desert Lights.flac", "Music\\Albums", 31e6, 70, "audio", { title: "Desert Lights", artist: "Nora Vale", album: "Low Sun", seconds: 201 }), file(6, "setup-x64.exe", "Downloads", 88e6, 90, "app"),
      file(7, "Screenshot 2026-12-20 <b>.png", "Pictures\\Screenshots", 1.2e6, 200, "picture", { shot: true }), file(8, "تقرير السنة.docx", "Documents\\Work", 640e3, 300, "document", { cloud: true }),
      file(9, "save.dat", "Documents", 4e3, 400, "other"),
      ...Array.from({ length: 1237 }, (_, i) => file(100 + i, `Photo ${String(i + 1).padStart(4, "0")}.jpg`, "Pictures\\Trips", 2e6 + (i * 7919) % 5e6, 500 + i * 5, "picture")),
    ];
    // Songs only for the Music page, so the counts on Files stay what they are.
    const songs = [files[4], ...[["Glass Harbor", "Nora Vale", "Low Sun", 233], ["Tin Roof", "Nora Vale", "Low Sun", 189], ["Copper Sky", "The Late Ferries", "Night Bus", 261], ["Two Stops Left", "The Late Ferries", "Night Bus", 224], ["Rain on Muharraq", "Salt & Cedar", "Causeway", 305], ["Slow Tide", "Salt & Cedar", "Causeway", 318], ["Paper Planets", "Juno Park", "Small Orbits", 187]]
      .map(([title, artist, album, seconds], i) => file(5000 + i, `${title}.mp3`, `Music\\${album}`, 9e6, 100 + i, "audio", { title, artist, album, seconds }))];
    const inView = (v) => files.filter((f) => v === "all" || (v === "shots" ? f.shot : v === "received" ? f.device : f.kind === v));
    const total = (l) => ({ count: l.length, bytes: l.reduce((a, f) => a + f.size, 0) });
    const folders = (path, names) => names.map((name, i) => ({ id: -1000 - i - path.length * 50, name, folder: path, size: 0, date: at(30 + i * 40), kind: "folder", dir: true, tags: [] }));
    const listed = (x) => {
      if (x.token < 0) return songs;
      if (x.view === "dir" || x.view === "beside") {
        const sub = { [home + "Downloads"]: ["Grim", "Old"], [home + "Pictures"]: ["Screenshots", "Trips"] }[x.folder] || [];
        return [...folders(x.folder, sub), ...files.filter((f) => f.folder === x.folder)];
      }
      if (x.view === "tag:") return files.filter((f) => f.star);
      if (x.view.startsWith("tag:")) return files.filter((f) => f.tags.includes(x.view.slice(4)));
      if (x.view === "watching") return files.filter((f) => f.id === 2);
      return x.view.startsWith("c:") ? files.slice(0, 5) : inView(x.view);
    };
    const answer = (x) => {
      const words = x.text.toLowerCase().split(" ").filter(Boolean), key = { name: "name", size: "size", ...(x.token < 0 ? { title: "title" } : {}) }[x.sort] || "date", head = { day: (f) => new Date(f.date).toLocaleDateString("sv"), game: (f) => f.game || "", artist: (f) => f.artist || "", album: (f) => f.album || "" }[x.group];
      const l = listed(x).filter((f) => words.every((w) => `${f.name} ${x.token < 0 ? `${f.artist} ${f.album}` : ""}`.toLowerCase().includes(w)) && (["dir", "beside"].includes(x.view) || f.folder.startsWith(x.folder)) && (x.tag === undefined || (x.tag ? f.tags.includes(x.tag) : f.star)))
        .sort((a, b) => !!b.dir - !!a.dir || (a[key] < b[key] ? -1 : a[key] > b[key] ? 1 : 0) * (x.desc ? -1 : 1));
      const groups = new Map();
      if (head) { l.sort((a, b) => (x.group === "day" ? b.date - a.date : (head(a) === "") - (head(b) === "") || head(a).localeCompare(head(b)))); l.forEach((f) => groups.set(head(f), (groups.get(head(f)) || 0) + 1)); }
      return { l, groups: head ? [...groups].map(([name, count]) => ({ name, count })) : null };
    };
    onMessage({ type: "files", revision: 1, scanning: false, paused: false, thumbs: false, recent: files.slice(0, 8),
      totals: ["other", "picture", "video", "audio", "document", "archive", "app", "shots", "received"].map((view) => ({ view, ...total(inView(view)) })).concat({ view: "watching", count: 1, bytes: 214e6 }),
      places: [["desktop", "Desktop", "Desktop"], ["downloads", "Downloads", "Downloads"], ["documents", "Documents", "Documents"], ["pictures", "Pictures", "Pictures"], ["videos", "Videos", "Videos"], ["music", "Music", "Music"], ["received", "Received files", "Downloads\\Grim"]]
        .map(([id, name, path]) => ({ id, name, path: home + path, on: true, here: true })).concat({ id: null, name: "E:\\", path: "E:\\", on: true, here: false }),
      pins: [{ name: "Trips", path: home + "Pictures\\Trips" }], tags: [{ name: "Bills", color: "#FBBF24" }, { name: "عمل", color: "#2DD4BF" }], devices: ["RS iPhone"], readShots: true, missing: 1, starred: 1,
      collections: [["week", "Added this week", "clock", true, [["age", "less", "7"]], 6], ["phone", "From your devices this month", "phone", true, [["device", "is", ""], ["age", "less", "30"]], 1], ["big", "Larger than 1 GB", "chip", true, [["size", "more", "1000"]], 1], ["installers", "Old installers in Downloads", "wrench", false, [["kind", "is", "app"], ["folder", "is", home + "Downloads"]], 1]]
        .map(([id, name, icon, pinned, tests, count]) => ({ id, name, icon, pinned, any: false, count, tests: tests.map(([what, is, value]) => ({ what, is, value })) })),
      drives: [{ name: "C:", label: "Windows", free: 212e9, total: 1e12 }, { name: "D:", label: "Games", free: 90e9, total: 2e12 }] });
    const job = (id, what, h, more) => ({ id, at: at(h), do: "move", what, where: home + "Documents", state: "done", done: 1, failed: 0, canUndo: true, ...more });
    const jobs = [job(4, "12 items", 1, { done: 12 }), job(3, "setup-old.exe", 5, { do: "bin", where: "" }), job(2, "Trips", 30, { do: "copy", state: "interrupted" }), job(1, "report.docx", 60, { do: "rename", state: "undone", canUndo: false })];
    const kept = (f, more) => ({ ...f, locked: null, ...more });
    const storage = { type: "fileStorage", looking: null, duplicateGroups: 2, duplicateExtra: 430e6, duplicates: [{ size: 214e6, extra: 214e6, copies: [kept(files[1]), kept(files[1], { id: -201, folder: home + "Desktop", name: "Clip copy.mp4" })] }, { size: 108e6, extra: 216e6, copies: [1, 2, 3].map((i) => kept(files[8], { id: -210 - i, name: `Set ${i}.wav`, size: 108e6 })) }],
      installers: [kept(files[5])], old: [kept(files[3])],
      drives: [["C:", "Windows", 212e9, 1e12], ["D:", "Games", 90e9, 2e12]].map(([name, label, free, total], n) => ({ root: name + "\\", name, label, free, total, scanned: n ? null : at(3), closed: n ? 0 : 14, since: n ? null : at(200),
        history: n ? [] : Array.from({ length: 40 }, (_, i) => ({ day: new Date(at((40 - i) * 24)).toLocaleDateString("sv"), free: 260e9 - i * 1.2e9 + (i % 7) * 2e9 })),
        grew: n ? [] : [{ path: "C:\\Games\\Hollow Knight", by: 12.4e9, size: 31e9 }, { path: home + "Videos\\Captures", by: 3.1e9, size: 9e9 }],
        largest: n ? [] : [kept(files[3]), kept(files[1]), kept(files[8], { id: -220, name: "pagefile.sys", folder: "C:\\", size: 19e9, locked: "Windows or Grim needs it." })] })) };
    const lying = (name, kind, size, h, to, why = "") => ({ name, kind, size, date: at(h), to, why, due: null });
    const sorting = { type: "sort", on: false, wait: 10, tell: true, folder: home + "Downloads", stay: 3, parts: 1, count: 6,
      rules: [["r1", "", "invoice, فاتورة", "pdf", home + "Documents\\Bills"], ["r2", "", "", "torrent", ""], ["picture", "picture", "", "", "Pictures"], ["video", "video", "", "", "Videos"], ["audio", "audio", "", "", "Music"], ["document", "document", "", "", "Documents"], ["archive", "archive", "", "", "E:\\Archives"], ["app", "app", "", "", "Installers"]]
        .map(([id, kind, words, endings, to]) => ({ id, kind, words, endings, to, on: id !== "video" })),
      files: [lying("Wallpaper <b>4K</b>.png", "picture", 8.2e6, 0.1, "Pictures"), lying("Invoice December.pdf", "document", 182e3, 26, home + "Documents\\Bills"), lying("setup-x64.exe", "app", 88e6, 90, "Installers"), lying("تقرير السنة.docx", "document", 640e3, 300, "Documents"),
        lying("Old song.mp3", "audio", 5e6, 700, "Music", "back"), lying("photos.zip", "archive", 1.4e9, 900, "E:\\Archives", "closed")] };
    const real = send;
    send = (cmd, x = {}) => {
      real(cmd, x);
      const say = (m) => setTimeout(() => onMessage(m), 10);
      if (cmd === "flList") { const { l, groups } = answer(x); say({ type: "fileList", token: x.token, revision: 1, offset: x.offset, ...total(l), rows: l.slice(x.offset, x.offset + 100), groups: x.heads ? groups : null, error: x.folder.endsWith("Old") ? "Windows doesn't let you open this folder." : null }); }
      else if (cmd === "flSongs") say({ type: "songs", token: x.token, rows: x.paths.map((p) => songs.find((f) => flJoin(f) === p)).filter(Boolean) });
      else if (cmd === "lyGet" || cmd === "lyPick" || cmd === "lyForget") say(sampleLyrics(x, cmd === "lyPick"));
      else if (cmd === "lySearch") say({ type: "lyricsFound", key: x.song.key, text: x.text, failed: x.text === "offline", rows: x.text === "offline" ? null : [{ id: 1, title: "Copper Sky <b>", artist: "The Late Ferries", album: "Night Bus", seconds: 261, timed: true }, { id: 2, title: "Copper Sky (Live)", artist: "The Late Ferries", album: "", seconds: 290, timed: false }] });
      else if (cmd === "flDrives") say({ type: "drives", drives: [{ name: "C:", label: "Windows", free: 212e9, total: 1e12 }, { name: "D:", label: "Games", free: 90e9, total: 2e12 }] });
      else if (cmd === "inWeek") say({ type: "internetWeek", days: [8.1, 13.4, 5.2, 16.9, 10.3, 6.6, 12.4].map((n, i) => ({ day: Date.now() - (6 - i) * 864e5, received: n * 1e9, sent: n * 1.4e8 })) });
      else if (cmd === "flIds") say({ type: "fileIds", token: x.token, ids: answer(x).l.slice(x.from, x.from + x.count).map((f) => f.id) });
      else if (cmd === "flFind") { const { l } = answer(x); say({ type: "fileFound", token: x.token, at: l.findIndex((f) => f.name.toLowerCase().startsWith(x.start.toLowerCase())) }); }
      else if (cmd === "flTree") say({ type: "fileTree", path: x.path, folders: x.path.endsWith("Pictures") ? ["Screenshots", "Trips"].map((n) => `${x.path}\\${n}`) : [] });
      else if (cmd === "flStorage" && x.on) say(storage);
      else if (cmd === "flMap") say({ type: "fileMap", drive: x.drive, path: x.path, here: true, size: 788e9, count: 412000, restSize: 20e9, restFiles: 1200,
        items: [["Games", 420e9, 1], ["Users", 180e9, 1], ["Windows", 62e9, 1], ["Program Files", 48e9, 1], ["hiberfil.sys", 27e9, 0], ["pagefile.sys", 19e9, 0], ["Old", 8e9, 1], ["مشاريع", 4e9, 1]].map(([name, size, dir], i) => ({ id: -(300 + i), name, path: x.path + name, size, files: 1000, dir: !!dir, kind: "other" })) });
      else if (cmd === "dlShow" && x.on) say(sorting);
      else if (cmd === "dlOn") say(Object.assign(sorting, { on: x.on, files: sorting.files.map((f, i) => ({ ...f, due: x.on && i === 0 ? Date.now() + 6 * 60e3 : null })) }));
      else if (cmd === "dlPut") say({ type: "sortSaved", problem: x.words === "bad" ? "This folder can’t be used." : null });
      else if (cmd === "dlPick") say({ type: "sortPicked", path: home + "Documents\\Bills" });
      else if (cmd === "flHistory") say({ type: "fileHistory", jobs });
      else if (cmd === "flJob" && !x.clash && x.do === "copy") say({ type: "fileClash", names: ["Invoice December.pdf"], count: 1, again: { cmd, msg: x } });
      else if (cmd === "flJob") say({ type: "fileJobDone", job: { ...jobs[0], do: x.do, what: x.ids.length === 1 ? "one file" : `${x.ids.length} items`, where: x.to || "" }, problems: [], more: 0 });
      else if (cmd === "flCount") say({ type: "fileCount", token: x.token, count: x.tests.length * 3 });
      else if (cmd === "flPreview") {
        const f = files.find((y) => y.id === x.id) || { id: x.id, name: "Folder", folder: home, size: 0, date: at(1), kind: "folder", dir: true };
        const how = { 3: "pdf", 4: "zip", 9: "text" }[f.id] || { picture: "image", video: "video", audio: "audio", folder: "folder" }[f.kind] || "icon";
        say({ type: "filePreview", ...f, how, pages: 2, details: how === "image" ? [{ label: "Dimensions", value: "4032 × 3024" }] : [], text: "first line\n<b>second</b> line\n", more: true,
          entries: [{ name: "photos/a.jpg", size: 2e6 }, { name: "صور/b.jpg", size: 1e6 }], entryCount: 700, entryBytes: 9e8 });
      }
    };
  }
  onMessage({ type: "capture", supported: true, phase: "off", elapsed: 0, status: null, keys: { Shot: { label: "Ctrl + Alt + S" }, Full: {}, Rec: { label: "Ctrl + Alt + R" } },
    settings: { copy: true, sound: true, microphone: false, cursor: true, countdown: true, bar: true, small: false, fps: 60 } });
  onMessage({ type: "captures", items: [["Hollow Knight Recording 2026-12-31 08.40.12.mp4", 214e6, 1], ["Screenshot 2026-12-31 08.12.44.png", 1.4e6, 2], ["Screenshot 2026-12-30 <b>.png", 88e3, 20], ["Hollow Knight Screenshot 2026-12-29 21.03.10.png", 3.9e6, 40], ["Recording 2026-12-28 17.20.00.mp4", 1.3e9, 60]]
    .map(([name, size, h], i) => ({ id: "c" + i, name, size, video: name.endsWith("4"), date: Date.now() - h * 3600e3 })) });
  onMessage({ type: "translate", adding: null, progress: 0, status: null, keys: { Text: { label: "Ctrl + Alt + L" }, Code: { label: "Ctrl + Alt + Q" } },
    languages: [["en", "English", 0, 1, 1], ["ar", "Arabic", 68, 1, 1], ["fr", "French", 27, 1, 0], ["de", "German", 35], ["es", "Spanish", 27], ["it", "Italian", 27], ["pt", "Portuguese", 26], ["tr", "Turkish", 16], ["ru", "Russian", 26], ["ja", "Japanese", 49], ["ko", "Korean", 49], ["zh", "Chinese", 50]]
      .map(([code, name, megabytes, here, reads]) => ({ code, name, megabytes, here: !!here, reads: !!reads })),
    settings: { into: "other", size: "", original: true, copy: false, stay: false, whole: true, copyCode: false, openLinks: false },
    history: [{ id: "t1", kind: "text", text: "Low graphics memory. Close other apps and try again.", result: "ذاكرة رسومات منخفضة. أغلق تطبيقات أخرى وحاول مرة أخرى.", from: "en", into: "ar", link: false, time: Date.now() - 4 * 60e3 },
      { id: "t2", kind: "code", text: "https://example.com/menu?<b>", result: "Link", from: "", into: "", link: true, time: Date.now() - 50 * 60e3 },
      { id: "t3", kind: "text", text: "سيتم إيقاف الخدمة مؤقتا يوم الخميس", result: "The service will be suspended on Thursday", from: "ar", into: "en", link: false, time: Date.now() - 90 * 60e3 }] });
  onMessage({ type: "askChat", ready: true, busy: false, starting: false, model: "Qwen 3.5 9B", web: true, turns: [
    { id: "a1", question: "Shut down my PC in 2 hours and play my Gym playlist", text: "Done. Your PC shuts down at 23:40, and **Gym** is playing.", state: "done", good: true, speed: 41, steps: [{ id: "s1", says: "Shut the PC down in 2 hours", state: "done", links: [] }, { id: "s2", says: "Play the playlist “Gym”", state: "done", links: [] }] },
    { id: "a2", question: "اكتب لي سكربت <b>PowerShell</b> يعرض أكبر الملفات", text: "هذا السكربت يعرض أكبر **10** ملفات:\n\n```powershell\nGet-ChildItem $HOME -Recurse -File -ErrorAction SilentlyContinue |\n  Sort-Object Length -Descending |\n  Select-Object -First 10 FullName, Length\n```\n\n- لا يحذف شيئاً.\n- غيّر `$HOME` لمجلد آخر.", state: "done", speed: 38, steps: [] },
    { id: "a3", question: "What's the newest version of .NET?", text: "The newest is **.NET 11**, out since November 2026 ([Microsoft](https://dotnet.microsoft.com/<x>)).", state: "done", speed: 40, steps: [{ id: "s3", says: "Search the internet for “newest .NET version”", state: "done", links: [{ title: "Download .NET <b>", url: "https://dotnet.microsoft.com/" }, { title: ".NET support policy", url: "https://example.com/policy" }] }] },
    { id: "a4", question: "Empty the recycle bin and open Steam", text: "", state: "working", speed: 0, steps: [{ id: "s4", says: "Empty the Recycle Bin", state: "asks", links: [] }, { id: "s5", says: "Open Steam", state: "failed", note: "No app or game called “Steam” is on this PC.", links: [] }] }] });
  onMessage({ type: "ask", model: "qwen9", loaded: "qwen9", fetching: null, progress: 0, problem: null, key: { label: "Ctrl + Alt + G" },
    ollama: [{ id: "ollama:qwen3.8:27b", name: "qwen3.8:27b", gigabytes: 18, tools: true, tooBig: true }],
    models: [["qwen9", "Qwen 3.5 9B", "The best balance for a 12 GB graphics card", 5.7, 7.5, true], ["qwen4", "Qwen 3.5 4B", "Lighter and quicker, and makes more mistakes", 2.7, 4.5, false, .4], ["gemma12", "Gemma 4 12B", "Google's. The largest one that fits in 12 GB", 6.7, 9, false]].map(([id, name, about, gigabytes, memory, here, begun = 0]) => ({ id, name, about, gigabytes, memory, here, begun })),
    settings: { keep: 10, inGames: false, web: true, learn: true, think: "hard" },
    rules: [["about-me.md", "always", "Who you are and what you work on", "- I speak Arabic and English."], ["how-to-answer.md", "always", "The tone and length of answers", "- Start with the answer."], ["coding.md", "coding", "Read only when the question is about code", "Before writing\n- Say in one line what you understood.\n- Fix the cause, not the sign."], ["learned.md", "always", "What you told Ask Grim to remember", ""], ["قواعدي.md", "never", "<b>Old</b>", "x"]].map(([name, use, about, text]) => ({ name, use, about, text })),
    noticed: ["Play the playlist “Gym”: 12 times, mostly 16:00 to 19:00", "Shut the PC down in 2 hours: 5 times, mostly 22:00 to 1:00"], examples: 3 });
  onMessage({ type: "remote", supported: true, version: "2.6.0", on: true, busy: null, progress: 0, problem: null, update: null, paused: false, service: false, code: "7KQ2MX", wifiProblem: "", offAt: null,
    links: [{ way: "tailscale", address: "https://rs-gaming-pc.example.ts.net:7443", qr: "0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000111111101100110010000011111110000 0000100000101011100000110010000010000 0000101110101001111010111010111010000 0000101110100101111101001010111010000 0000101110101111000001110010111010000 0000100000100011101011100010000010000 0000111111101010101010101011111110000 0000000000000001111010000000000000000 0000100111111111000101000100101110000 0000110110000111000101111001101100000 0000111011110101100111000100001000000 0000100101011110000001010110110010000 0000010100110010001110011011000010000 0000101001011100110110000011111110000 0000011101111010100110110001101010000 0000000001011001000100101111001010000 0000011100110100101000000001010000000 0000111101000000100100111001101100000 0000110111100001111111010100010010000 0000111011000000111110110100111000000 0000110001100101110011001111111100000 0000000000001001111110101000110000000 0000111111101010110111011010110000000 0000100000101001010111001000100010000 0000101110101110110100111111110100000 0000101110101111111111100101000010000 0000101110100010000111000101101110000 0000100000100111001000100100011010000 0000111111101101100110011111110000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000".split(" ") },
      { way: "wifi", address: "http://192.168.1.20:7444", qr: "0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000111111101010010101101011111110000 0000100000100001111001001010000010000 0000101110100100110010111010111010000 0000101110100110001101100010111010000 0000101110101000111001010010111010000 0000100000101011001101100010000010000 0000111111101010101010101011111110000 0000000000000111000110010000000000000 0000011111110110101100001001100010000 0000011001000100001110010010100010000 0000100010100011001100101010101000000 0000010100000001100000010011100100000 0000101001110011110111101100011110000 0000001111001101010000010110110010000 0000010010110010100100101000000100000 0000110010000011000010000100010110000 0000110110111001000101110101011010000 0000111101000101000100010010100110000 0000101101111000010101001011000000000 0000101110000011001100111011100100000 0000100100100101001011111111111100000 0000000000001000011000011000110110000 0000111111101010100101111010100100000 0000100000101010101010101000110000000 0000101110101001101010001111111100000 0000101110101010010111110101001110000 0000101110101000011110100010101100000 0000100000101011001110101000100100000 0000111111100001100001100100111000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000 0000000000000000000000000000000000000".split(" ") }],
    tailscale: { text: "", help: "" }, guests: [{ name: "rs-iphone", direct: false, relayed: false, since: Date.now() - 12 * 60e3 }], trusted: [{ id: "a".repeat(64), name: "iPad <b>" }],
    settings: { withGrim: false, offWithGrim: true, offAfter: 0, pauseInGames: false, tell: true, lockAfter: false, awake: true, wifi: true, port: 7444 } });
  {
    // The vault: any PIN of six opens it, "000000" is wrong. The list is only sent while it's open, like Grim does.
    const day = 864e5, now = Date.now(), f = (id, name, folder, size, kind, more = {}) => ({ id, name, folder, size, kind, date: now - 40 * day, added: now - id.slice(1) * 36e5, from: "C:\\Users\\rs\\Documents", deleted: null, older: false, ...more });
    const items = [f("v1", "Passport scan.jpg", "", 2.4e6, "picture"), f("v2", "Rental contract 2026.pdf", "", 840e3, "document"), f("v3", "ملاحظات خاصة.txt", "", 2.1e3, "document"), f("v4", "Backup codes <b>.txt", "", 900, "document"), f("v5", "Birthday video.mp4", "", 312e6, "video"),
      f("v6", "Salary slip November.pdf", "Papers/2026", 120e3, "document"), f("v7", "Salary slip December.pdf", "Papers/2026", 121e3, "document"), f("v8", "Insurance.pdf", "Papers", 1.9e6, "document"), f("v9", "IMG_2041.HEIC", "Family", 3.1e6, "picture"),
      f("v10", "Old budget.xlsx", "", 48e3, "document", { deleted: now - 3 * day }), f("v11", "Notes.docx", "Papers", 31e3, "document", { deleted: now - 12 * day, older: true })];
    const state = { type: "vault", phase: "open", folder: "C:\\Users\\rs\\Grim Vault", place: "C:\\Users\\rs\\Grim Vault", hello: true, helloHere: true, pin: true, wait: null, code: null, codeSaved: true, wantsPin: false, damaged: 0, outside: 0, waiting: 0, work: null, copyHere: true,
      settings: { autoLock: 5, withWindows: true, onHide: true, onLeave: false, originals: "bin", keepDays: 30, helloFirst: false, hideFromScreen: true, smallPictures: true, secondCopy: "D:\\Safe", copied: now - 36e5, checked: null } };
    window.sampleVault = (more = {}) => { onMessage({ ...state, ...more, settings: { ...state.settings, ...more.settings } }); onMessage({ type: "vaultList", items: (more.phase || "open") === "open" ? items : [] }); };
    sampleVault();
  }
  onMessage({ type: "shortcuts", on: true, items: [
    { keys: ";mail", text: "rs@example.com" }, { keys: ";شكرا", text: "شكراً لك، سأرد عليك قريباً." }, { keys: ";sig", text: "Best regards,\nRS" }, { keys: "/meet", text: "Can we meet on {date} at {cursor}? <b>" }] });
  {
    const GB = 2 ** 30, app = (key, name, publisher, version, size, installed, more = {}) => ({ key, code: key, name, publisher, version, size, installed, icon: null, store: false, folder: true, canRemove: true, ...more });
    onMessage({ type: "apps", busy: null, result: null, failed: false, scanned: true, apps: [
      app("{7z}", "7-Zip 24.08 (x64)", "Igor Pavlov", "24.08", 5.6e6, "2026-03-14"), app("{chrome}", "Google Chrome", "Google LLC", "159.0.8154.59", 0, "2026-12-12"),
      app("Discord", "Discord", "Discord Inc.", "1.0.9180", 620e6, "2026-11-02"), app("Driver", "NVIDIA Graphics Driver 581.42 with a very long name that has to be cut <b>", "NVIDIA Corporation", "581.42", 1.1 * GB, "2026-12-01", { canRemove: false, folder: false }),
      app("Spotify_x", "Spotify", "Spotify AB", "1.274.0.0", 0, "2026-09-21", { store: true, folder: false }), app("vs", "Visual Studio Community 2026", "Microsoft Corporation", "18.13.0", 14 * GB, "2026-10-30")] });
    const own = (id, name, target, more = {}) => ({ id, name, target, exe: !target.startsWith("app:"), icon: null, missing: false, ...more });
    onMessage({ type: "categories", list: [
      { id: "c1", name: "Video editing", icon: "film", apps: [own("a1", "CapCut", "app:CapCut"), own("a2", "DaVinci Resolve", "app:Resolve"), own("a3", "HandBrake", "D:\\Portable\\HandBrake\\HandBrake.exe"), own("a4", "LosslessCut", "D:\\Portable\\LosslessCut\\LosslessCut.exe")] },
      { id: "c2", name: "Tools and utilities", icon: "toolbox", apps: [own("b1", "7-Zip File Manager", "app:7zFM"), own("b2", "CrystalDiskInfo with a very long name that has to be cut <b>", "D:\\Portable\\DiskInfo64.exe"), own("b3", "Rufus", "E:\\Rufus\\rufus.exe", { missing: true })] },
      { id: "c3", name: "أدوات العمل", icon: "star", apps: [] }] });
    if (!wv) window.mineSample = () => onMessage({ type: "startApps", apps: ["7-Zip File Manager|7zFM", "Adobe Premiere Pro|Premiere", "CapCut|CapCut", "Clipchamp|Clipchamp", "DaVinci Resolve|Resolve", "Notepad++|npp", "OBS Studio|obs", "VLC media player|vlc", "محرر الصور|photo"].map((a) => a.split("|")).map(([name, t]) => ({ name, target: "app:" + t, icon: null })) });
    const up = (key, name, from, to, codes, more = {}) => ({ key, id: key, name, from, to, codes, state: null, progress: 0, note: null, ...more });
    onMessage({ type: "appUpdates", busy: null, problem: null, missing: false, result: null, checked: "1:58 AM", items: [
      up("7zip.7zip|24", "7-Zip", "24.08", "26.01", ["{7Z}"]), up("Google.Chrome|1", "Google Chrome", "159.0.8154.59", "159.0.8154.113", ["{chrome}"]),
      up("Discord|1", "Discord", "1.0.9180", "1.0.9201", ["discord"], { state: "failed", note: "It's open. Close it and try again." })] });
    const used = (name, path, received, sent, nowReceived = 0, nowSent = 0) => ({ key: path || name, name, path, icon: null, received, sent, nowReceived, nowSent });
    const list = [used("Steam", "C:\\Program Files (x86)\\Steam\\steam.exe", 18.4 * GB, 0.2 * GB, 24e6, 3e5), used("Google Chrome", "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", 3.1 * GB, 0.4 * GB, 2e5, 1e4),
      used("Overwolf", "D:\\Tools\\Overwolf\\Overwolf.exe", 210e6, 88e6), used("Host Process for Windows Services", "C:\\Windows\\System32\\svchost.exe", 640e6, 31e6), used("System", null, 12e6, 3e6)];
    onMessage({ type: "internet", days: 1, busy: false, problem: null, network: "Home 5G", connected: [list[0].path, list[1].path], apps: list, live: "on", liveProblem: null, liveSince: "1:40 AM", liveApps: list.slice(0, 3) });
    onMessage({ type: "internetSpeed", received: 24.3e6, sent: 3.2e5 });
  }
  {
    const c = (format, formats, more = {}) => ({ format, formats, quality: "best", size: 0, oneFile: false, ...more });
    const f = (id, kind, name, size, state = "new", more = {}) => ({ id, kind, name, folder: "C:\\Users\\rs\\Pictures", size, state, progress: 0, note: null, result: null, resultSize: 0, ...more });
    onMessage({ type: "convert", busy: false, folder: null, ffmpeg: false, megabytes: 39, fetching: null,
      choices: { picture: c("jpg", ["jpg", "png", "webp", "pdf", "ico", "tiff", "bmp"]), video: c("mp4", ["mp4", "hevc", "mkv", "webm", "gif", "mp3", "m4a", "wav"], { size: 1080 }),
        audio: c("mp3", ["mp3", "m4a", "wav", "flac", "opus"]), pdf: c("jpg", ["jpg", "png"]), office: c("pdf", ["pdf"]) },
      items: [f(1, "picture", "IMG_4821.HEIC", 2.1e6), f(2, "picture", "صورة العائلة.heic", 2.4e6), f(3, "video", "Hollow Knight 2026.12.29 - 20.15.09.mkv", 812e6), f(4, "video", "A very long name that has to be cut somewhere because it does not fit in the row at all <b>.mov", 96e6, "failed", { note: "The file is damaged, or isn't what its name says." }),
        f(5, "pdf", "Invoice December.pdf", 3.1e5), f(6, "picture", "IMG_4790.HEIC", 1.9e6, "done", { result: "IMG_4790.jpg", resultSize: 1.4e6 }), f(7, "office", "Report.docx", 8.8e5, "done", { result: "Report.pdf", resultSize: 4.1e5 })] });
  }
  onMessage({ type: "powerTimer", on: false, due: null, warning: false, waiting: null, settings: { action: "shutdown", how: "after", hours: 1, minutes: 30, at: "23:30", warn: 2, sound: true, waitForWork: true, waitForGame: false, force: false } });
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
