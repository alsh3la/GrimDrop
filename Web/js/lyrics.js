// Lyrics on the Music page: the words of the song that plays, following it when they have times. Grim takes the ones in the song's own
// file first, and asks LRCLIB only when there are none (WebBridge.Lyrics.cs). The bots' songs have no file here, so theirs come from LRCLIB.
"use strict";

const LY_START = { on: true, online: true, timed: false, bar: false, size: "m", side: "auto" };
const ly = { is: { ...LY_START }, song: null, got: null, kept: new Map(), at: -1, held: 0, big: false, timer: 0, found: null };
for (const [key, value] of Object.entries(flStore("mu-lyrics") || {})) if (typeof value === typeof LY_START[key]) ly.is[key] = value;

/** The song the words are for: the one on the Music page; elsewhere only this PC's, for the line in the player at the bottom. */
function lyWanted() {
  const music = !$("page-music").classList.contains("hidden"), place = music ? mu.place : "pc";
  if (!ly.is.on || (!music && (!ly.is.bar || !flpNow()))) return null;
  const s = muState(place);
  if (!s.on || !s.song) return null;
  const f = s.song.file, seconds = (f ? f.seconds || flpAudio.duration : s.song.duration) || 0;
  // A song from Google Drive comes to this PC as it plays: its own words can be read a moment later, and they go first.
  if (ly.file !== f?.id) { ly.file = f?.id; ly.began = Date.now(); }
  const coming = !!f?.drive && !f.here;
  // A file without tags: its name, without the track number.
  const title = f ? f.title || f.name.replace(/\.[^.]+$/, "").replace(/^\d{1,2}\s*[.-]\s+/, "") : s.song.title;
  return { key: f ? `pc:${f.id}:${f.date}-${f.size}${coming ? ":coming" : ""}` : `${place}:${title}:${Math.round(seconds)}`, place, id: f?.id || 0, title, artist: f?.artist || "", album: f?.album || "", seconds, wait: !!f && (!seconds || (coming && Date.now() - ly.began < 20000)) };
}
const lySend = (cmd, more = {}) => { const { wait, place, ...song } = ly.song; send(cmd, { song, online: ly.is.online, timed: ly.is.timed, ...more }); };

/** Asks for the words when another song plays. */
function lyDraw() {
  const song = lyWanted();
  $("ly").classList.toggle("hidden", ly.is.on && !song);
  if (song?.key !== ly.song?.key || song?.wait !== ly.song?.wait) {
    ly.song = song;
    ly.found = null;
    $("ly-find").classList.add("hidden");
    lyTake(song ? ly.kept.get(song.key) || null : null);
    if (song && !song.wait && !ly.got) lySend("lyGet");
  }
  if (ly.big && song) $("ly-song").textContent = [song.title, song.artist].filter(Boolean).join(" · ");
  muHtml($("ly-ctl"), ly.big && song ? muTransport(muState(song.place), true) : "");
  if (ly.big && (!song || $("page-music").classList.contains("hidden"))) lyBig(false);
}
function lyricsCame(m) {
  ly.kept.delete(m.key);
  if (m.from !== "failed") ly.kept.set(m.key, m);
  if (ly.kept.size > 30) ly.kept.delete(ly.kept.keys().next().value);
  if (m.key === ly.song?.key) lyTake(m);
}

function lyTake(m) {
  ly.got = m;
  ly.at = -1;
  ly.held = 0;
  const box = $("ly-lines"), on = ly.is.on, lines = m?.lines || [], jump = m?.timed && ly.song.place === "pc";
  $("ly-card").classList.toggle("hidden", !on);
  $("ly-off").classList.toggle("hidden", on);
  document.querySelectorAll("#ly [data-ly-on]").forEach((b) => b.classList.toggle("hidden", !on));
  box.className = `ly-lines size-${ly.is.size}${ly.is.side === "center" ? " center" : ""}${m?.timed ? " timed" : ""}`;
  const none = { none: ly.is.online ? "No lyrics found for this song." : "This song has no lyrics in its file, and looking online is off.", failed: "LRCLIB can’t be reached right now.", instrumental: "This song is only music, without words." };
  box.innerHTML = lines.map((l, i) => (jump ? `<button class="ly-line" data-line="${i}" tabindex="-1" dir="auto">` : '<p class="ly-line" dir="auto">') + (l.text ? l.text.split("\n").map((t) => `<span dir="auto">${esc(t)}</span>`).join("") : m.timed ? "♪" : "&nbsp;") + (jump ? "</button>" : "</p>")).join("")
    || `<div class="ly-none"><p>${m ? none[m.from] || none.none : "Looking for the lyrics…"}</p>${m?.from === "failed" ? '<button class="btn small" data-ly-again>Try again</button>' : m ? '<button class="btn small" data-ly-search>Search for them</button>' : ""}</div>`;
  box.scrollTop = 0;
  $("ly-from").textContent = !lines.length ? "" : m.from === "file" ? "From the song’s file" : `From LRCLIB: ${[m.title, m.artist].filter(Boolean).join(", ")}`;
  $("ly-from").title = $("ly-from").textContent;
  $("ly-foot").classList.toggle("hidden", !lines.length);
  $("ly-times").classList.toggle("hidden", !m?.timed);
  $("ly-plain").classList.toggle("hidden", !lines.length || m.timed);
  lyShifted();
  lyBar("");
  lyTick();
}

// MARK: Following the song

function lyTick() {
  clearTimeout(ly.timer);
  const m = ly.got;
  if (!m?.timed || !ly.song || document.hidden) return;
  const s = muState(ly.song.place), now = s.position - (m.shift || 0);
  let i = -1;
  while (i + 1 < m.lines.length && m.lines[i + 1].at <= now + 0.05) i++;
  if (i !== ly.at) { ly.at = i; lyLine(); } else if (ly.held && Date.now() > ly.held) lyLine();
  // The player reports only a few times a second: the next line is shown on time by itself.
  const next = m.lines[i + 1];
  if (next && !s.paused) ly.timer = setTimeout(lyTick, Math.min(1000, Math.max(30, (next.at - now) * 1000)));
}
function lyLine() {
  const box = $("ly-lines"), rows = box.children, i = ly.at;
  box.querySelector(".now")?.classList.remove("now");
  const row = rows[i];
  row?.classList.add("now");
  lyBar(row ? ly.got.lines[i].text.split("\n")[0] : "");
  if (Date.now() < ly.held) return;                          // you are reading somewhere else
  ly.held = 0;
  box.scrollTo({ top: row ? row.offsetTop - (box.clientHeight - row.offsetHeight) / 2 : 0, behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
}
/** The current line in the player at the bottom, in place of the artist. */
function lyBar(text) {
  const f = flpNow(), on = ly.is.bar && ly.song?.place === "pc" && !!text;
  $("fp-sub").classList.toggle("ly-now", on);
  if (on) $("fp-sub").textContent = text;
  else if (f) $("fp-sub").textContent = [f.artist, f.album].filter(Boolean).join(" · ") || flWhere(f.folder);
}
["wheel", "pointerdown", "keydown"].forEach((e) => $("ly-lines").addEventListener(e, () => { ly.held = Date.now() + 4000; }, { passive: true }));
$("ly-lines").addEventListener("click", (e) => {
  const line = e.target.closest("[data-line]");
  if (line && !String(getSelection())) { ly.held = 0; flpAudio.currentTime = Math.max(0, ly.got.lines[line.dataset.line].at + (ly.got.shift || 0)); lyTick(); }
  else if (e.target.closest("[data-ly-search]")) lySearch();
  else if (e.target.closest("[data-ly-again]")) { lyTake(null); lySend("lyGet"); }
});
["timeupdate", "seeked", "play", "pause"].forEach((e) => flpAudio.addEventListener(e, () => { if (ly.song?.wait) lyDraw(); if (ly.song?.place === "pc") lyTick(); }));
document.addEventListener("visibilitychange", lyTick);

// MARK: This song: times and choosing others

function lyShifted() {
  const n = ly.got?.shift || 0;
  $("ly-shift").textContent = n ? `${Math.abs(n).toFixed(1)} s ${n > 0 ? "later" : "sooner"}` : "On time";
}
function lyMove(by) {
  if (!ly.got?.timed) return;
  ly.got.shift = Math.max(-30, Math.min(30, Math.round(((ly.got.shift || 0) + by) * 10) / 10));
  lySend("lyShift", { seconds: ly.got.shift });
  lyShifted();
  lyTick();
}
$("ly-sooner").onclick = () => lyMove(-0.5);
$("ly-later").onclick = () => lyMove(0.5);

function lySearch() {
  if (!ly.song) return;
  if (ly.big) lyBig(false);
  const box = $("ly-find"), open = box.classList.toggle("hidden");
  if (open) return;
  $("ly-q").value = `${ly.song.artist} ${ly.song.title}`.trim();
  $("ly-auto").classList.toggle("hidden", !ly.got?.chosen);
  lyLook();
  $("ly-q").focus();
}
function lyLook() {
  const text = $("ly-q").value.trim();
  if (!text) return;
  ly.asked = text;
  $("ly-found").innerHTML = '<div class="clip-empty">Looking…</div>';
  lySend("lySearch", { text });
}
function lyricsFound(m) {
  if (m.key !== ly.song?.key || m.text !== ly.asked) return;
  ly.found = m.rows || [];
  $("ly-found").innerHTML = ly.found.map((r) => `<div class="q-row"><div class="app-body"><div class="app-name" dir="auto">${esc(r.title)}</div><div class="app-sub" dir="auto">${esc([r.artist, r.album].filter(Boolean).join(" · "))}</div></div>
    <span class="t-pct">${r.timed ? "" : "No times · "}${r.seconds ? muTime(r.seconds) : ""}</span><div class="t-actions"><button class="btn small" data-pick="${r.id}">Use</button></div></div>`).join("")
    || `<div class="clip-empty">${m.failed ? "LRCLIB can’t be reached right now." : "Nothing found. Try only the song’s name."}</div>`;
}
$("ly-search").onclick = lySearch;
$("ly-timed").onclick = lySearch;
$("ly-go").onclick = lyLook;
$("ly-q").addEventListener("keydown", (e) => { if (e.key === "Enter") lyLook(); });
$("ly-found").addEventListener("click", (e) => {
  const b = e.target.closest("[data-pick]");
  if (!b) return;
  $("ly-find").classList.add("hidden");
  lyTake(null);
  lySend("lyPick", { id: Number(b.dataset.pick) });
});
$("ly-auto").onclick = () => { $("ly-find").classList.add("hidden"); lyTake(null); lySend("lyForget"); };

// MARK: Large view and options

function lyBig(on) {
  ly.big = on;
  $("ly").classList.toggle("big", on);
  $("ly-large").title = on ? "Close the large view (Esc)" : "Large view";
  $("ly-large").setAttribute("aria-label", $("ly-large").title);
  $("ly-large").setAttribute("aria-pressed", String(on));
  if (on) { $("ly-opts").classList.add("hidden"); $("ly-find").classList.add("hidden"); }
  lyDraw();
  ly.held = 0;
  lyLine();
}
$("ly-large").onclick = () => { if (ly.song) lyBig(!ly.big); };
window.addEventListener("keydown", (e) => { if (ly.big && !asking && e.key === "Escape") { e.preventDefault(); e.stopPropagation(); lyBig(false); $("ly-large").focus(); } }, true);

$("ly-more").onclick = () => { if (ly.big) lyBig(false); $("ly-more").setAttribute("aria-expanded", String(!$("ly-opts").classList.toggle("hidden"))); };
function lySet(key, value) {
  ly.is[key] = value;
  flStore("mu-lyrics", ly.is);
  if (["on", "online", "timed"].includes(key)) { ly.kept.clear(); ly.song = null; $("ly-opts").classList.toggle("hidden", !ly.is.on); lyTake(null); lyDraw(); } else lyTake(ly.got);
}
document.querySelectorAll("#ly-opts [data-ly]").forEach((e) => {
  const key = e.dataset.ly, tick = e.type === "checkbox";
  if (tick) e.checked = ly.is[key]; else e.value = ly.is[key];
  e.addEventListener("change", () => lySet(key, tick ? e.checked : e.value));
});
$("ly-show").onclick = () => { document.querySelector('[data-ly="on"]').checked = true; lySet("on", true); $("ly-opts").classList.add("hidden"); };
lyTake(null);
