// Music › This PC › Google Drive: the songs there by folder, played in the player of this PC. The work is in DriveMusic.cs.
"use strict";

const dr = { state: null, paths: new Map(), songs: new Map(), folders: [], choices: [], open: new Set(), more: new Set() };
const DR_ALL = "*", DR_FEW = 100;                            // songs drawn before "Show more"
const drTop = (path) => path || "Not in a folder";
const drCount = (n) => `${n.toLocaleString("en")} song${n === 1 ? "" : "s"}`;

/** A song as the player knows songs. An object stays the same one while its song does, so a queue hears what changes. */
function drSong(x) {
  const path = dr.paths.get(x.in);
  return Object.assign(dr.songs.get(x.id) || {}, { ...x, artist: x.artist || "", album: x.album || "", drive: true, cloud: true, kind: "audio", folder: path ? `Google Drive › ${path}` : "Google Drive" });
}
function renderDrive(m) { dr.state = m; drDraw(); }
function renderDriveSongs(m) {
  dr.paths = new Map(m.folders.map((f) => [f.id, f.path]));
  dr.songs = new Map(m.songs.map((x) => [x.id, drSong(x)]));
  dr.choices = m.choices;
  dr.folders = m.folders.map((f) => ({ ...f, songs: [] }));
  const by = new Map(dr.folders.map((f) => [f.id, f]));
  for (const s of dr.songs.values()) by.get(s.in)?.songs.push(s);
  drDraw();
}
function renderDriveSong(m) {
  const s = dr.songs.get(m.song.id);
  if (!s) return;
  drSong(m.song);
  if (flpNow() === s) renderPlayer(); else if (flp.queue.includes(s)) musicCame("pc");
  drDraw();
}

/** What matches every word: title, artist, album or folder. */
function drFind(text) {
  const words = text.toLowerCase().split(/\s+/).filter(Boolean);
  return dr.state?.connected ? [...dr.songs.values()].filter((s) => { const all = `${s.name} ${s.title} ${s.artist} ${s.album} ${s.folder.slice(12)}`.toLowerCase(); return words.every((w) => all.includes(w)); }) : [];
}
const drFolder = (id) => (id === DR_ALL ? { id, path: "All songs", songs: [...dr.songs.values()] } : dr.folders.find((f) => f.id === id));
/** The player began this one: it comes to this PC, and then the one after it. */
function drStarted(f) {
  const next = flp.queue[flp.order[flp.at + 1]];
  send("drPlay", { id: f.id, next: next?.drive ? next.id : "" });
}

// MARK: Drawing

function drDraw() {
  const s = dr.state;
  if (!s || mu.place !== "pc" || $("page-music").classList.contains("hidden")) return;
  const signedIn = !!account?.signedIn;
  $("dr-off").classList.toggle("hidden", s.connected);
  $("dr-on").classList.toggle("hidden", !s.connected);
  $("dr-options").classList.toggle("hidden", !s.connected);
  $("dr-look").classList.toggle("hidden", !s.connected);
  $("dr-look").disabled = s.busy;
  $("dr-look").textContent = s.busy ? "Looking…" : "Look for new songs";
  $("dr-about").textContent = s.asking ? "Choose your Google account in the browser, then let Grim see your Drive files. Grim can only read them."
    : signedIn ? "Grim asks Google once and can only read. Songs play right away and stay on this PC for the next time." : "Sign in to your account in Grim first. It connects Grim to Google.";
  $("dr-connect").textContent = s.asking ? "Cancel" : signedIn ? "Connect" : "Sign in";
  $("dr-connect").classList.toggle("primary", !s.asking);
  $("dr-wrong").classList.toggle("hidden", !s.problem);
  $("dr-wrong-text").textContent = s.problem || "";
  $("dr-api").classList.toggle("hidden", s.help !== "api");
  if (!s.connected) return;

  const saving = s.saving;
  $("dr-saving").classList.toggle("hidden", !saving);
  if (saving) $("dr-saving-text").textContent = `Saving ${Math.min(saving.done + saving.failed + 1, saving.total)} of ${saving.total}…`;
  const list = dr.folders.length > 1 ? [drFolder(DR_ALL), ...dr.folders] : dr.folders;
  muHtml($("dr-list"), list.map((f) => {
    const open = dr.open.has(f.id), name = f.id === DR_ALL ? f.path : drTop(f.path), shown = dr.more.has(f.id) ? f.songs : f.songs.slice(0, DR_FEW);
    return `<div class="q-row dr-folder"><button class="dr-open" data-dr-open="${esc(f.id)}" aria-expanded="${open}"><svg class="fold-chev" viewBox="0 0 24 24" aria-hidden="true"><path d="m9 6 6 6-6 6"/></svg><span class="app-body"><span class="app-name" dir="auto" title="${esc(name)}">${esc(name)}</span><span class="app-sub">${drCount(f.songs.length)}</span></span></button>
      <div class="t-actions"><button class="icon-btn" data-dr-save="${esc(f.id)}" title="Save to this PC" aria-label="Save ${esc(name)} to this PC">${icons.down}</button><button class="btn small" data-dr-play="${esc(f.id)}">Play</button></div></div>`
      + (open ? shown.map((x) => muRow({ title: x.title || x.name, by: [x.artist, x.album].filter(Boolean).join(" · "), duration: x.seconds, file: x }, 0,
        `<button class="icon-btn" data-dr-save-one="${x.id}" title="Save to this PC" aria-label="Save ${esc(x.title || x.name)} to this PC">${icons.down}</button><button class="btn small" data-dr-add="${x.id}">Add</button><button class="icon-btn" data-dr-now="${x.id}" data-dr-in="${esc(f.id)}" title="Play from here" aria-label="Play ${esc(x.title || x.name)}">${playIcon}</button>`)).join("")
        + (shown.length < f.songs.length ? `<div class="q-row"><button class="link" data-dr-more="${esc(f.id)}">Show all ${f.songs.length.toLocaleString("en")}</button></div>` : "") : "");
  }).join("") || `<div class="clip-empty">${s.busy ? "Looking through your Drive…" : s.problem && !s.at ? "The songs show here when Drive answers." : "No songs found here. Grim plays MP3, M4A, AAC, FLAC, WAV, OGG and Opus."}</div>`);
  $("dr-note").classList.toggle("hidden", !s.unplayable);
  $("dr-note").textContent = s.unplayable ? `${drCount(s.unplayable)} in a format Grim can't play ${s.unplayable === 1 ? "is" : "are"} left out.` : "";

  $("dr-used").textContent = `${size2(s.used)} on this PC`;
  if (document.activeElement !== $("dr-folder")) {
    muHtml($("dr-folder"), `<option value="">All of my Drive</option>${dr.choices.map((f) => `<option value="${esc(f.id)}">${esc(f.path)}</option>`).join("")}`);
    $("dr-folder").value = dr.choices.some((f) => f.id === s.folder) ? s.folder : "";
  }
  $("dr-shared").checked = s.shared;
  muHtml($("dr-space"), s.spaces.map((mb) => `<option value="${mb}">${mb < 1000 ? `${mb} MB` : `${mb / 1000} GB`}</option>`).join(""));
  $("dr-space").value = s.space;
  $("dr-saveto").textContent = s.saveTo;
}

// MARK: Pressing

$("dr-connect").onclick = () => { if (dr.state.asking) send("drStop"); else if (account?.signedIn) send("drConnect"); else $("account").click(); };
$("dr-look").onclick = () => send("drLook");
$("dr-api").onclick = () => send("drApi");
$("dr-saving-stop").onclick = () => send("drSaveStop");
$("dr-folder").addEventListener("change", (e) => { e.target.blur(); send("drFolder", { id: e.target.value }); });
$("dr-shared").addEventListener("change", (e) => send("drShared", { on: e.target.checked }));
$("dr-space").addEventListener("change", (e) => send("drSpace", { mb: Number(e.target.value) }));
$("dr-saveto-pick").onclick = () => send("drSaveTo");
$("dr-disconnect").onclick = async () => {
  if (!await ask("Disconnect Google Drive?", "Grim forgets the connection and the songs it kept to play again. Songs you saved to this PC stay.", "Disconnect", true)) return;
  if (flpNow()?.drive) flpStop();
  send("drOff");
};

$("dr-list").addEventListener("click", async (e) => {
  const b = e.target.closest("button"), d = b?.dataset;
  if (!d) return;
  const song = dr.songs.get(d.drNow || d.drAdd || d.drSaveOne);
  if (d.drOpen !== undefined) { if (!dr.open.delete(d.drOpen)) dr.open.add(d.drOpen); drDraw(); }
  else if (d.drMore !== undefined) { dr.more.add(d.drMore); drDraw(); }
  else if (d.drPlay !== undefined) flpQueue(drFolder(d.drPlay).songs);
  else if (d.drNow && song) flpQueue(drFolder(d.drIn).songs, song);
  else if (d.drAdd && song) { flpAdd(song); toast(`Added “${song.title || song.name}”.`); }
  else if (d.drSaveOne && song) send("drSave", { ids: [song.id] });
  else if (d.drSave !== undefined) {
    const songs = drFolder(d.drSave).songs, bytes = songs.reduce((n, x) => n + x.size, 0);
    if (await ask(`Save ${drCount(songs.length)} to this PC?`, `They take ${size2(bytes)} in ${dr.state.saveTo}, in the same folders as in Drive.`, "Save")) send("drSave", { ids: songs.map((x) => x.id) });
  }
});
