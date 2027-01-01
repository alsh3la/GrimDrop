// Music: one page for every place it can play. This PC plays your own files (the player in js/fileview.js), the PlayStation party
// (js/musicbot.js) and Discord (js/discordmusic.js) play from the internet through their bots. Each has its own song, queue and playlists.
"use strict";

// MARK: Places

const MU_PLACES = {
  pc: { name: "This PC", icon: hbIcon("monitor"), hint: "Search your songs" },
  party: { name: "PlayStation party", icon: hbIcon("game"), hint: "Song name, link or playlist link" },
  discord: { name: "Discord", icon: hbSvg('<path d="M4 13v-1a8 8 0 0 1 16 0v1"/><rect x="3" y="13" width="4.5" height="7" rx="2"/><rect x="16.5" y="13" width="4.5" height="7" rx="2"/>'), hint: "Song name, YouTube or SoundCloud link" },
};
const MU_ICONS = {
  prev: hbSvg('<path d="M18 6v12l-9-6zM6 6v12"/>'), next: hbSvg('<path d="M6 6v12l9-6zM18 6v12"/>'),
  shuffle: hbSvg('<path d="M3 7h4l10 10h4M3 17h4l3-3M14 10l3-3h4M18.5 4.5 21 7l-2.5 2.5M18.5 14.5 21 17l-2.5 2.5"/>'),
  loop: hbSvg('<path d="M4 12V9a3 3 0 0 1 3-3h12m0 0-3-3m3 3-3 3M20 12v3a3 3 0 0 1-3 3H5m0 0 3-3m-3 3 3 3"/>'),
};
const MU_ALBUMS = -1, MU_SEARCH = -2, MU_ALBUM = -3, MU_PICK = -4, MU_PICKED = -5;         // tokens of its questions; the Files page counts up from 0

const mu = { place: "pc", chosen: false, room: null, albums: null, found: null, lists: [], asked: 0, volume: 0 };
if (Object.hasOwn(MU_PLACES, flStore("mu-place") || "")) { mu.place = flStore("mu-place"); mu.chosen = true; }
if (Array.isArray(flStore("mu-lists"))) mu.lists = flStore("mu-lists").filter((l) => l && typeof l.name === "string" && Array.isArray(l.songs));

/** The server and channel that songs go to: where it plays, else the one you chose, else where most people are. */
function dmRooms() {
  const playing = dm?.state?.playing || [];
  return (dm?.state?.rooms || []).flatMap((r) => {
    const now = playing.find((p) => p.guild === r.guild), own = now && r.channels.filter((c) => c.id === now.channel);
    return (own?.length ? own : r.channels).map((c) => ({ key: `${r.guild}:${c.id}`, guild: r.guild, channel: c.id, name: c.name, server: r.server, people: c.people, lists: r.lists, playing: !!now }));
  });
}
function dmRoom() {
  const all = dmRooms();
  return all.find((r) => r.key === mu.room) || all.find((r) => r.guild === mu.room?.split(":")[0] && r.playing) || all.find((r) => r.playing) || [...all].sort((a, b) => b.people - a.people)[0];
}
const dmNow = () => { const playing = dm?.state?.playing || [], room = dmRoom(); return playing.find((p) => p.guild === room?.guild) || (room ? undefined : playing[0]); };

/** What a place is doing, in the same words for all three. */
function muState(place) {
  const none = { song: null, queue: [], paused: true, loop: false, shuffle: false, volume: 0, most: 100, position: 0 };
  if (place === "pc") {
    const f = flpNow(), title = (x) => x.title || x.name, by = (x) => [x.artist, x.album].filter(Boolean).join(" · ");
    return { ...none, ready: true, on: true, says: "Plays on this PC", idle: "Search a song below, or pick an album or a playlist.",
      song: f ? { title: title(f), by: by(f), duration: flpAudio.duration || f.seconds || 0, file: f } : null, position: flpAudio.currentTime || 0,
      paused: flpAudio.paused, loop: flpAudio.loop, shuffle: flp.shuffle, volume: Math.round(flpVolume() * 100),
      queue: f ? flp.order.slice(flp.at + 1).map((i) => flp.queue[i]).map((x) => ({ title: title(x), by: by(x), duration: x.seconds, file: x })) : [] };
  }
  if (place === "party") {
    const s = mb?.state || {}, on = !!mb?.online, c = on ? s.current : null;
    const asked = [...new Set((s.requests || []).map((r) => r.from))];
    return { ...none, ready: !!(mb?.configured && mb.cloud), on, working: !on && !!(mb?.running || mb?.busy), canStop: on || !!mb?.running, busy: !!mb?.busy, most: 130,
      says: on ? "Plays in your PlayStation party" : mb?.busy ? "Turning off…" : mb?.running ? "Starting…" : "Off",
      idle: on ? "Add a song below, or send /play in Telegram." : "Turn the bot on to play in the party.",
      note: !on && asked.length ? `${asked.join(", ")} asked to start the bot` : "",
      song: c ? { title: c.title, by: s.stalled ? "Getting the song…" : c.auto ? "From your playlist" : c.requested_by ? `Asked for by ${c.requested_by}` : "", duration: c.duration || 0 } : null,
      position: (s.position || 0) + (s.paused || s.stalled || !c ? 0 : (Date.now() - mb.got) / 1000), paused: !!s.paused || !c, loop: !!s.loop, volume: s.volume ?? 70,
      queue: (s.queue || []).map((t) => ({ title: t.title, by: t.requested_by ? `Added by ${t.requested_by}` : "", duration: t.duration })) };
  }
  const on = dm?.phase === "on", p = on ? dmNow() : null, room = on ? dmRoom() : null;
  return { ...none, ready: !!dm?.token, on, working: !on && !!dm?.on, failed: !!dm?.failed, canStop: !!dm?.on, volume: p?.volume ?? 50,
    says: on ? (p ? `Plays in ${room?.name ? `${room.name}, ` : ""}${p.server}` : "On") : { setup: "Setting up…", starting: "Starting…", waiting: "Trying again soon" }[dm?.phase] || "Off",
    idle: on ? (room ? "Add a song below, or pick a playlist." : "The bot isn't in a server with a voice channel yet.") : dm?.detail || (dm?.on ? "Almost there." : "Turn it on and it starts with Grim from now on."),
    song: p ? { title: p.title, by: p.loading ? "Getting the song…" : p.by ? `Asked for by ${p.by}` : "", duration: p.duration || 0 } : null,
    position: p ? (p.position || 0) + (p.paused || p.loading ? 0 : (Date.now() - dm.state.at) / 1000) : 0, paused: !p || p.paused, loop: !!p?.loop,
    queue: (p?.next || []).map((t) => ({ title: t.title, by: t.by ? `Asked for by ${t.by}` : "", duration: t.duration })), waiting: p?.queue || 0 };
}
const muAsk = (what, more = {}) => send("dmCmd", { ask: { do: what, guild: dmRoom()?.guild || dmNow()?.guild || "0", ...more } });
const mbDo = (text) => send("mbCmd", { text });

const MU_DO = {
  pc: { shuffle: () => $("fp-shuffle").onclick(), prev: flpPrev, next: flpNext, pp: () => flpToggle(), loop: () => { flpAudio.loop = !flpAudio.loop; musicCame("pc"); }, stop: flpStop, volume: flpSetVolume, jump: (i) => flpStart(flp.at + 1 + i), remove: (i) => flpDrop(flp.at + 1 + i), clear: () => { flp.order.length = flp.at + 1; renderPlayer(); musicCame("pc"); } },
  party: { shuffle: () => mbDo("shuffle"), next: () => mbDo("skip"), pp: (s) => mbDo(s.paused ? "resume" : "pause"), loop: () => mbDo("loop"), stop: () => mbDo("stop"), volume: (n) => mbDo(`vol ${n}`), jump: (i) => mbDo(`jump ${i + 1}`), remove: (i) => mbDo(`remove ${i + 1}`), clear: () => mbDo("clear") },
  discord: { shuffle: () => muAsk("shuffle"), next: () => muAsk("skip"), pp: (s) => muAsk("pause", { on: !s.paused }), loop: (s) => muAsk("loop", { on: !s.loop }), stop: () => muAsk("stop"), volume: (n) => muAsk("volume", { to: n }), jump: (i, t) => muAsk("jump", { n: i + 1, title: t }), remove: (i, t) => muAsk("remove", { n: i + 1, title: t }), clear: () => muAsk("clear") },
};

async function muPower(place, on = !muState(place).canStop) {
  if (place === "discord") send("dmOn", { on });
  else if (on) send("mbStart");
  else if (await ask("Turn the music bot off?", "The music stops and the emulator closes too.", "Turn off", true)) send("mbStop");
}

// MARK: Drawing

const MU_HUES = [[222, 28], [338, 42], [268, 190], [14, 48], [196, 340], [288, 20], [174, 55], [238, 310]];
/** A picture made from the song's name, so the same song always looks the same; the file's own picture covers it when there is one. */
function muCover(name, file) {
  let h = 2166136261;
  for (const c of name) h = Math.imul(h ^ c.charCodeAt(0), 16777619) >>> 0;
  h = Math.imul(h ^ (h >>> 13), 0x5bd1e995) >>> 0;
  h = (h ^ (h >>> 15)) >>> 0;
  const [a, b] = MU_HUES[h % 8], x = 20 + (h >>> 7) % 60, y = 25 + (h >>> 12) % 45;
  const shapes = [
    () => `<circle cx="${x}" cy="${y}" r="24" fill="hsl(${b} 80% 72%)"/><path d="M0 74Q25 60 50 72T100 68V100H0z" fill="hsl(${a} 60% 14%)"/>`,
    () => `<path d="M0 100 ${x} 28 100 100z" fill="hsl(${b} 70% 62%)"/><path d="M30 100 78 50 118 100z" fill="hsl(${a} 55% 17%)"/>`,
    () => [36, 26, 16, 7].map((r, i) => `<circle cx="50" cy="50" r="${r}" fill="hsl(${i % 2 ? a : b} 65% ${i % 2 ? 18 : 66}%)"/>`).join(""),
    () => [0, 1, 2, 3, 4].map((i) => `<path d="M-5 ${22 + i * 17}Q25 ${8 + i * 17 + y / 5} 50 ${22 + i * 17}T105 ${22 + i * 17}" fill="none" stroke="hsl(${b} 75% ${74 - i * 9}%)" stroke-width="7"/>`).join(""),
  ];
  const own = file && wv && (!file.cloud || file.here) ? `<img src="https://thumbs.grim.invalid/${file.drive ? "drive/" : ""}${file.id}?s=256&v=${file.date}-${file.size}" alt="" loading="lazy" draggable="false">` : "";
  return `<svg viewBox="0 0 100 100" preserveAspectRatio="xMidYMid slice" aria-hidden="true"><path d="M0 0h100v100H0z" fill="hsl(${a} 55% 34%)"/>${shapes[(h >>> 4) % 4]()}</svg>${own}`;
}
document.addEventListener("load", (e) => { if (e.target.matches?.(".cover img")) e.target.classList.add("has"); }, true);
document.addEventListener("error", (e) => { if (e.target.matches?.(".cover img")) e.target.remove(); }, true);

/** Draws only what changed, so a picture doesn't blink and a pressed button keeps the keyboard. */
function muHtml(el, html) {
  if (el.muWas === html) return false;
  const at = el.contains(document.activeElement) ? [...el.querySelectorAll("button")].indexOf(document.activeElement) : -1;
  el.innerHTML = el.muWas = html;
  if (at >= 0) { const all = el.querySelectorAll("button"); all[Math.min(at, all.length - 1)]?.focus({ preventScroll: true }); }
  return true;
}
const muTime = (s) => mbFmt(s), muPlaying = (s) => s.on && !!s.song && !s.paused;
const muLine = (s) => (!s.ready ? "Not set up yet" : !s.on ? s.says : s.song ? (s.paused ? `Paused: ${s.song.title}` : s.song.title) : "Nothing playing");
const muButton = (what, icon, title, on) => `<button class="icon-btn${what === "pp" ? " play" : ""}${on ? " on" : ""}" data-mu="${what}" title="${title}" aria-label="${title}">${icon}</button>`;
const muTransport = (s, all) => (all ? muButton("shuffle", MU_ICONS.shuffle, "Shuffle", s.shuffle) : "") + (mu.place === "pc" ? muButton("prev", MU_ICONS.prev, "Previous") : "")
  + muButton("pp", s.paused ? playIcon : pauseIcon, s.paused ? "Play" : "Pause") + muButton("next", MU_ICONS.next, "Next") + (all ? muButton("loop", MU_ICONS.loop, "Loop this song", s.loop) : "");

function muDrawPlaces() {
  muHtml($("mu-places"), Object.entries(MU_PLACES).map(([id, p]) => {
    const s = muState(id);
    return `<button class="place" data-place-to="${id}" aria-pressed="${mu.place === id}">${p.icon}<span><b>${p.name}</b><small dir="auto">${esc(muLine(s))}</small></span>${muPlaying(s) ? '<i class="eq" title="Playing"><i></i><i></i><i></i></i>' : ""}</button>`;
  }).join(""));
}
function muDot() { $("nav-bot").classList.toggle("hidden", !mb?.online && dm?.phase !== "on"); }

function muRow(t, i, buttons) {
  return `<div class="q-row"><span class="cover">${muCover(t.title, t.file)}</span><div class="app-body"><div class="app-name" dir="auto" title="${esc(t.title)}">${esc(t.title)}</div>
    <div class="app-sub" dir="auto">${esc(t.by || "")}</div></div><span class="t-pct">${t.duration ? muTime(t.duration) : ""}</span><div class="t-actions">${buttons}</div></div>`;
}

function muDraw() {
  muDrawPlaces();
  const place = mu.place, s = muState(place), bot = place !== "pc";
  // In the party without an emulator the page is laid out like a voice channel: people, song, queue, and then the words.
  const channel = place === "party" && mb?.dev?.emulator === "none";
  $("mu-main").classList.toggle("channel", channel);
  $("py-card").classList.toggle("hidden", !channel);
  if ($("ly").previousElementSibling?.id === (channel ? "mu-player" : "mu-queue-part")) $(channel ? "mu-queue-part" : "mu-player").after($("ly"));
  $("mb-setup").classList.toggle("hidden", place !== "party" || s.ready);
  $("mb-update-card").classList.toggle("hidden", place !== "party" || !s.ready || (!mb.outdated && !mb.updating));
  $("dm-setup").classList.toggle("hidden", place !== "discord" || s.ready);
  $("mu-main").classList.toggle("hidden", !s.ready);
  document.querySelectorAll("#mu-main [data-for]").forEach((e) => e.classList.toggle("hidden", e.dataset.for !== place));
  if (!s.ready) return;

  $("mu-player").classList.toggle("player-off", !s.on || !s.song);
  muHtml($("mu-cover"), s.song ? muCover(s.song.title, s.song.file) : MU_PLACES[place].icon);
  $("mu-dot").className = `dot${s.failed ? " bad" : s.working ? " busy" : s.on && (bot || muPlaying(s)) ? " ok" : ""}`;
  $("mu-status").textContent = s.says;
  $("mu-title").textContent = s.song ? s.song.title : s.on ? "Nothing playing" : "The bot is off";
  $("mu-by").textContent = s.song ? s.song.by : s.idle;
  $("mu-note").textContent = s.note || "";
  const power = $("mu-power");
  power.classList.toggle("hidden", !bot);
  power.className = `btn ${s.canStop ? "danger" : "primary"}${bot ? "" : " hidden"}`;
  power.disabled = !!s.busy;
  power.querySelector("span").textContent = s.canStop ? "Turn off" : "Turn on";

  const own = (what) => document.querySelector(`#mu-player [data-mu="${what}"]`);
  own("prev").classList.toggle("hidden", bot);
  own("shuffle").classList.toggle("on", s.shuffle);
  own("loop").classList.toggle("on", s.loop);
  own("loop").title = s.loop ? "Stop looping this song" : "Loop this song";
  own("next").disabled = !bot && !s.queue.length;
  muHtml($("mu-pp"), s.paused ? playIcon : pauseIcon);
  $("mu-pp").title = s.paused ? "Play" : "Pause";
  $("mu-pp").setAttribute("aria-label", $("mu-pp").title);
  $("mu-bar").classList.toggle("hidden", !bot);
  $("mu-seek").classList.toggle("hidden", bot);
  const v = $("mu-volume");
  if (!mu.volume && document.activeElement !== v) { v.max = s.most; v.value = s.volume; paintRange(v); $("mu-vol").textContent = s.volume; }

  const more = Math.max(0, (s.waiting || 0) - s.queue.length), count = s.queue.length + more;
  $("mu-queue-label").textContent = count ? `Up next, ${count} song${count > 1 ? "s" : ""}` : "Up next";
  $("mu-clear").classList.toggle("hidden", !count);
  muHtml($("mu-queue"), s.queue.map((t, i) => muRow(t, i, `<button class="icon-btn" data-jump="${i}" title="Play it now" aria-label="Play ${esc(t.title)} now">${playIcon}</button><button class="icon-btn" data-drop="${i}" title="Remove" aria-label="Remove ${esc(t.title)}">${icons.x}</button>`)).join("")
    + (more ? `<div class="clip-empty">And ${more} more.</div>` : "") || `<div class="clip-empty">${s.on ? "The queue is empty. Add a song above." : "The queue shows here when the bot is on."}</div>`);
  $("mu-own").classList.toggle("hidden", place !== "party");
  $("mu-q").placeholder = MU_PLACES[place].hint;
  $("mu-q").setAttribute("aria-label", MU_PLACES[place].hint);
  $("mu-add-next").classList.toggle("hidden", place !== "party");

  const rooms = place === "discord" && s.on ? dmRooms() : [], servers = new Set(rooms.map((r) => r.guild)).size, sel = $("mu-room");
  sel.classList.toggle("hidden", rooms.length < 2);
  if (document.activeElement !== sel) {
    muHtml(sel, rooms.map((r) => `<option value="${esc(r.key)}">${esc(servers > 1 ? `${r.server} › ${r.name}` : r.name)}${r.people ? ` (${r.people})` : ""}</option>`).join(""));
    if (rooms.length) sel.value = dmRoom().key;
  }
  muDrawLists(s);
  if (!bot) { muDrawAlbums(); drDraw(); }
  muDrawFound();
  $("mu-dlog-note").textContent = place === "discord" && dm?.memory ? `${Math.round(dm.memory / 2 ** 20)} MB of memory` : "";
  muTick();
}

function muDrawLists(s) {
  const place = mu.place, own = place !== "discord";
  const lists = place === "pc" ? mu.lists.map((l) => ({ name: l.name, count: l.songs.length })) : place === "party" ? [...(mb.state?.lists || []), ...mu.lists.map((l) => ({ name: l.name, count: l.songs.length, pc: l.songs }))] : s.on ? dmRoom()?.lists || [] : [];
  const none = { pc: "No playlists yet. Put some songs in the queue, then save it here.", party: "No playlists yet. Queue some songs, then save them here.",
    discord: s.on ? "No playlists yet. Make one in Discord with the bot." : "Your playlists show here when the bot is on." }[place];
  muHtml($("mu-lists"), lists.map((l, i) => `<div class="q-row"><div class="app-body"><div class="app-name" dir="auto" title="${esc(l.name)}">${esc(l.name)}</div><div class="app-sub">${l.count} song${l.count === 1 ? "" : "s"}${l.pc ? " on this PC" : ""}</div></div>
      <div class="t-actions"><button class="btn small" data-list="${i}">${place === "pc" || !s.song ? "Play" : "Add to queue"}</button>${own && !l.pc ? `<button class="icon-btn" data-dellist="${i}" title="Delete" aria-label="Delete ${esc(l.name)}">${icons.trash}</button>` : ""}</div></div>`).join("")
    || `<div class="clip-empty">${none}</div>`);
  mu.shown = lists;
  $("mu-save-row").classList.toggle("hidden", !own);
  $("mu-lsave").disabled = place === "party" ? !mb.state?.rules : !flpNow();
}

function muDrawAlbums() {
  if (!mu.albums) return;
  const { list, songs } = mu.albums;
  muHtml($("mu-albums"), list.map((a, i) => `<button class="album" data-album="${i}"><span class="cover">${muCover(a.name + a.artist, a.songs[0])}</span><b dir="auto">${esc(a.name)}</b><small dir="auto">${esc(a.artist)}</small></button>`).join(""));
  $("mu-albums-none").classList.toggle("hidden", list.length > 0);
  $("mu-albums-none").textContent = songs ? "Your songs don't say which album they are from. Search for one, or open all your songs." : "No songs found yet. Grim looks in the folders you chose in Files, like Music and Downloads.";
}

function muDrawFound() {
  const box = $("mu-found"), text = $("mu-q").value.trim(), party = mu.place === "party", show = (mu.place === "pc" || party && !!mu.found?.length && !/^https?:/i.test(text)) && !!text;
  box.classList.toggle("hidden", !show);
  if (!show) { if (!party || !text) mu.found = null; return; }
  const link = /^https?:\/\//i.test(text), l = mu.found || [];
  muHtml(box, (party ? '<div class="clip-empty">On this PC. Add finds the song on the internet instead.</div>' : "") + (link ? '<div class="clip-empty">This PC plays the songs in your folders. Links work in the party and in Discord.</div>'
    : l.map((f, i) => muRow({ title: f.title || f.name, by: [f.artist, f.album, f.drive && "Google Drive"].filter(Boolean).join(" · "), duration: f.seconds, file: f }, i, `<button class="btn small" data-found="${i}">Add</button><button class="icon-btn" data-found-now="${i}" title="${party ? "Play it next" : "Play it now"}" aria-label="Play ${esc(f.title || f.name)} ${party ? "next" : "now"}">${playIcon}</button>`)).join("")
      || `<div class="clip-empty">${mu.found ? "No song of yours matches." : "Looking…"}</div>`));
}

/** The clock and the bar: every second, and as the player on this PC goes on. */
function muTick() {
  const s = muState(mu.place), d = s.song?.duration || 0, t = s.song ? Math.min(s.position, d || Infinity) : 0;
  if (!$("page-music").classList.contains("hidden")) {
    $("mu-pos").textContent = s.song ? muTime(t) : "";
    $("mu-dur").textContent = d ? muTime(d) : "";
    $("mu-bar").firstElementChild.style.width = d ? `${(t / d) * 100}%` : "0";
    if (!mu.seeking) { $("mu-seek").value = d ? Math.round((t / d) * 1000) : 0; paintRange($("mu-seek")); }
  } else {
    document.querySelectorAll("#hm-body [data-pos], #mu-mini [data-pos]").forEach((e) => (e.textContent = muTime(t)));
    document.querySelectorAll("#hm-body .bar > i").forEach((e) => (e.style.width = d ? `${(t / d) * 100}%` : "0"));
  }
  if (ly.song?.place === mu.place) lyTick();
}
setInterval(() => { if (!document.hidden && muPlaying(muState(mu.place))) muTick(); }, 1000);

/** Home's Music card. */
function hmDraw() {
  const s = muState(mu.place);
  $("hm-place").textContent = MU_PLACES[mu.place].name;
  muHtml($("hm-body"), s.on && s.song ? `<div class="hm"><span class="cover">${muCover(s.song.title, s.song.file)}</span><div class="hm-t"><div class="player-title" dir="auto">${esc(s.song.title)}</div><div class="player-by" dir="auto">${esc(s.song.by)}</div>
      <div class="player-time"><span data-pos></span><div class="bar big"><i></i></div><span>${s.song.duration ? muTime(s.song.duration) : ""}</span></div><div class="transport">${muTransport(s, true)}</div></div></div>`
    : `<div class="hc-mid"><span>${esc(!s.ready || s.on ? "Nothing playing" : `${MU_PLACES[mu.place].name} is off`)}</span><button class="btn" data-hgo="music">Open Music</button></div>`);
}

/** The bar at the bottom: this PC's player on every page but Music, and on Home only when no card there shows it. */
function musicShown() {
  // Until you choose a place, Home shows the one that plays.
  if (!mu.chosen && onHome()) mu.place = (!flpNow() && ["party", "discord"].find((id) => muPlaying(muState(id)))) || "pc";
  const s = muState(mu.place), home = onHome(), music = !$("page-music").classList.contains("hidden"), card = home && hbHas("music");
  const bar = !!flpNow() && !music && !(card && mu.place === "pc");
  const mini = home && !card && !bar && mu.place !== "pc" && s.on && !!s.song;
  $("fl-player").classList.toggle("hidden", !bar);
  $("mu-mini").classList.toggle("hidden", !mini);
  document.documentElement.classList.toggle("playing", bar || mini);
  if (mini) muHtml($("mu-mini"), `<button class="mu-open" data-hgo="music"><span class="cover">${muCover(s.song.title)}</span><span><b dir="auto">${esc(s.song.title)}</b><small dir="auto">${esc(MU_PLACES[mu.place].name)}</small></span></button><span class="fp-time" data-pos></span><div class="transport">${muTransport(s, false)}</div>`);
  watchMusicBot();
  if (music) muDraw();
  else if (home) { hmDraw(); muTick(); }
  lyDraw();
}
/** Something changed in this place. */
function musicCame(place) {
  if (place === mu.place || (!mu.chosen && onHome())) musicShown();
  else if (!$("page-music").classList.contains("hidden")) muDrawPlaces();
}

// MARK: Choosing

function muGo(place) {
  mu.place = place;
  mu.chosen = true;
  flStore("mu-place", place);
  $("mu-q").value = "";
  clearTimeout(mu.volume);
  mu.volume = 0;
  muLook();
  musicShown();
}
/** What is asked when a place comes into view. */
function muLook() {
  if ($("page-music").classList.contains("hidden")) return;
  if (mu.place === "discord") send("dmShow");
  if (mu.place === "pc") { muQuestion(MU_ALBUMS, "", "album"); send("drShow"); }
}
function muOpen(place, fold) {
  goTo("music");
  muGo(place);
  const f = fold && $(fold);
  if (f) { f.open = true; f.scrollIntoView({ block: "start" }); f.querySelector("summary").focus({ preventScroll: true }); }
}
document.querySelector('[data-page="music"]').addEventListener("click", muLook);

function muQuestion(token, text, group = "") {
  send("flList", { token, view: "audio", text, folder: "", sort: "title", desc: false, group, heads: false, deep: true, hidden: false, offset: 0 });
}
function musicList(m) {
  if (m.token === MU_PICK || m.token === MU_PICKED) { pickCame(m); return; }
  const songs = m.rows.filter((f) => !f.cloud && !f.dir);
  if (m.token === MU_DO_SONG) { muDoSongs(m); return; }
  if (m.token === MU_SEARCH) { if (mu.searched === $("mu-q").value.trim()) { mu.found = [...songs.slice(0, 6), ...drFind(mu.searched).filter((f) => mu.place === "pc" || f.here).slice(0, 6)]; muDrawFound(); } return; }
  const byAlbum = new Map();
  for (const f of songs) if (f.album) byAlbum.set(f.album, [...(byAlbum.get(f.album) || []), f]);
  if (m.token === MU_ALBUM) { const own = byAlbum.get(mu.wantAlbum) || songs; if (own.length) flpQueue(own); return; }
  mu.albums = { songs: m.count, list: [...byAlbum].slice(0, 8).map(([name, l]) => ({ name, songs: l, artist: new Set(l.map((f) => f.artist)).size > 1 ? "Several artists" : l[0].artist || "" })) };
  if (mu.place === "pc") muDrawAlbums();
  // Right after Grim starts, the list of files isn't read yet.
  if (!m.count && mu.asked < 3) { mu.asked++; setTimeout(muLook, 4000); }
}

$("mu-places").addEventListener("click", (e) => { const b = e.target.closest("[data-place-to]"); if (b && b.dataset.placeTo !== mu.place) muGo(b.dataset.placeTo); });
$("mu-power").onclick = () => muPower(mu.place);
$("mu-all").onclick = () => { goTo("files"); flOpenView("audio"); };
$("mu-albums").addEventListener("click", (e) => { const b = e.target.closest("[data-album]"); if (b) { mu.wantAlbum = mu.albums.list[b.dataset.album].name; muQuestion(MU_ALBUM, mu.wantAlbum, "album"); } });
$("mu-room").addEventListener("change", (e) => { mu.room = e.target.value; e.target.blur(); muDraw(); });

document.addEventListener("click", async (e) => {
  const b = e.target.closest("[data-mu]");
  if (!b) { const go = e.target.closest("#mu-mini [data-hgo]"); if (go) goTo(go.dataset.hgo); return; }
  const s = muState(mu.place), what = b.dataset.mu;
  if (what === "stop" && !await ask("Stop and clear the queue?", "The song stops and every queued song is removed.", "Stop and clear", true)) return;
  MU_DO[mu.place][what]?.(s);
});
$("mu-clear").onclick = async () => {
  const place = mu.place, n = muState(place).queue.length;
  if (await ask("Clear all songs in Up next?", `The song that plays now goes on.${place === "pc" ? "" : " Songs your friends added go too."}`, "Clear all", true) && n) MU_DO[place].clear();
};
$("mu-queue").addEventListener("click", (e) => {
  const b = e.target.closest("[data-jump], [data-drop]");
  if (!b) return;
  const i = Number(b.dataset.jump ?? b.dataset.drop), t = muState(mu.place).queue[i];
  if (t) MU_DO[mu.place][b.dataset.jump ? "jump" : "remove"](i, t.title);
});

const muSlider = $("mu-volume");
muSlider.addEventListener("input", () => {
  $("mu-vol").textContent = muSlider.value;
  if (mu.place === "pc") { flpSetVolume(Number(muSlider.value)); return; }
  clearTimeout(mu.volume);
  mu.volume = setTimeout(() => { mu.volume = 0; MU_DO[mu.place].volume(Number(muSlider.value)); }, 250);
});
muSlider.addEventListener("change", () => muSlider.blur());
$("mu-seek").addEventListener("input", () => { mu.seeking = true; });
$("mu-seek").addEventListener("change", (e) => { mu.seeking = false; if (flpAudio.duration) flpAudio.currentTime = (e.target.value / 1000) * flpAudio.duration; e.target.blur(); });

// MARK: Adding songs and playlists

$("mu-q").addEventListener("input", () => {
  if (mu.place === "discord") return;
  clearTimeout(mu.typing);
  const text = $("mu-q").value.trim();
  if (text && !/^https?:\/\//i.test(text)) mu.typing = setTimeout(() => { mu.searched = text; muQuestion(MU_SEARCH, text); }, 200);
  muDrawFound();
});
function muAdd(next) {
  const box = $("mu-q"), text = box.value.trim(), s = muState(mu.place);
  if (!text) { box.focus(); return; }
  if (mu.place === "pc") { if (mu.found?.[0] && mu.searched === text) muAddFile(mu.found[0]); return; }
  if (!s.on) { toast("Turn the bot on first."); return; }
  if (mu.place === "discord") {
    const room = dmRoom();
    if (!room) { toast("The bot isn't in a server with a voice channel yet."); return; }
    muAsk("play", { channel: room.channel, text });
  } else mbDo(`${next ? "playnext" : "play"} ${text}`);
  box.value = "";
  muDrawFound();
  toast("Searching…");
}
/** Songs on this PC, for the party. Google Drive's have to be on this PC already. */
function muToParty(songs, how, name = "") {
  if (!muState("party").on && how !== "auto") { toast("Turn the bot on first."); return; }
  send("mbSongs", { how, name, songs: songs.map((f) => ({ title: f.title || f.name, seconds: Math.round(f.seconds || 0), ...(f.drive ? { drive: f.drive === true ? f.id : f.drive } : { path: f.path || flJoin(f) }) })) });
}
function muAddFile(f, now) {
  if (mu.place === "party") muToParty([f], now ? "next" : "add");
  else if (now) flpPlayNow(f); else { flpAdd(f); toast(`Added “${f.title || f.name}”.`); }
  $("mu-q").value = "";
  muDrawFound();
  $("mu-q").focus();
}
$("mu-add").onclick = () => muAdd(false);
$("mu-add-next").onclick = () => muAdd(true);
$("mu-q").addEventListener("keydown", (e) => { if (e.key === "Enter") muAdd(false); });
$("mu-found").addEventListener("click", (e) => {
  const b = e.target.closest("[data-found], [data-found-now]");
  if (b) muAddFile(mu.found[b.dataset.found ?? b.dataset.foundNow], "foundNow" in b.dataset);
});

function muSaveList() {
  const box = $("mu-lname"), name = box.value.trim();
  if (!name) { box.focus(); return; }
  if (mu.place === "party") mbDo(`save ${name}`);
  else {
    const songs = flp.order.map((i) => flp.queue[i]).slice(0, 500).map((f) => ({ title: f.title || f.name, ...(f.drive ? { drive: f.id } : { path: flJoin(f) }) }));
    mu.lists = [...mu.lists.filter((l) => l.name.toLowerCase() !== name.toLowerCase()), { name, songs }].sort((a, b) => a.name.localeCompare(b.name));
    flStore("mu-lists", mu.lists);
    muTellLists();
    toast(`“${name}” is saved.`);
    musicShown();
  }
  box.value = "";
}
$("mu-lsave").onclick = muSaveList;
$("mu-lname").addEventListener("keydown", (e) => { if (e.key === "Enter" && !$("mu-lsave").disabled) muSaveList(); });
$("mu-lists").addEventListener("click", async (e) => {
  const b = e.target.closest("[data-list], [data-dellist]");
  if (!b) return;
  const l = mu.shown[b.dataset.list ?? b.dataset.dellist], place = mu.place;
  if (b.dataset.dellist) {
    if (!await ask(`Delete the playlist “${l.name}”?`, place === "pc" ? "The songs stay on your PC." : "Songs already in the queue stay.", "Delete", true)) return;
    if (place === "party") { mbDo(`dellist ${l.name}`); return; }
    mu.lists = mu.lists.filter((x) => x.name !== l.name);
    flStore("mu-lists", mu.lists);
    muTellLists();
    musicShown();
  } else if (place === "pc") muPlayList(mu.lists.find((x) => x.name === l.name));
  else if (!muState(place).on) toast("Turn the bot on first.");
  else if (l.pc) muToParty(l.pc, "add", l.name);
  else if (place === "party") mbDo(`load ${l.name}`);
  else muAsk("list", { channel: dmRoom()?.channel || "0", id: l.id });
});
/** Grim keeps a copy of the playlists for /pc in Telegram. */
function muTellLists() { send("mbLists", { lists: mu.lists.map((l) => ({ name: l.name, songs: l.songs.map(({ title, path, drive }) => (drive ? { title, drive } : { title, path })) })) }); }

// MARK: Choosing songs of this PC for the party

const pick = { tab: "songs", text: "", rows: [], count: 0, albums: [], chosen: new Map(), timer: 0, asked: "", whole: "" };
const pickKey = (f) => (f.drive ? `drive:${f.drive === true ? f.id : f.drive}` : (f.path || flJoin(f)).toLowerCase());
function pickOpen() {
  pick.chosen.clear();
  $("mup-q").value = pick.text = "";
  $("mu-pick").classList.remove("hidden");
  pickTab("songs");
  $("mup-q").focus();
}
function pickClose() { $("mu-pick").classList.add("hidden"); $("mu-own").focus(); }
function pickTab(tab) {
  pick.tab = tab;
  document.querySelectorAll("#mup-tabs [data-tab]").forEach((b) => b.classList.toggle("active", b.dataset.tab === tab));
  $("mup-q").placeholder = { songs: "Search your songs", albums: "Search your albums", lists: "Search your playlists" }[tab];
  pick.rows = []; pick.albums = []; pick.count = -1;
  pickAsk();
  pickDraw();
  $("mup-body").scrollTop = 0;
}
function pickAsk(offset = 0) {
  if (pick.tab === "lists") return;
  const albums = pick.tab === "albums";
  send("flList", { token: MU_PICK, view: "audio", text: pick.text, folder: "", sort: "title", desc: false, group: albums ? "album" : "", heads: albums, deep: true, hidden: false, offset });
}
function pickCame(m) {
  if ($("mu-pick").classList.contains("hidden")) return;
  if (m.token === MU_PICKED) {                            // an album's songs
    for (const f of m.rows) if (!f.cloud && !f.dir && f.album === pick.whole) pick.chosen.set(pickKey(f), f);
  } else if (pick.tab === "albums") { if (m.groups) { pick.albums = m.groups.filter((g) => g.name); pick.count = pick.albums.length; } }
  else if (pick.tab === "songs") {
    const rows = m.rows.filter((f) => !f.cloud && !f.dir);
    const drive = m.offset ? [] : (pick.text ? drFind(pick.text) : [...dr.songs.values()]).filter((f) => f.here);
    pick.rows = m.offset ? [...pick.rows, ...rows] : [...drive, ...rows];
    pick.count = m.count; pick.read = (m.offset || 0) + m.rows.length;
  }
  pickDraw();
}
function pickDraw() {
  const row = (on, key, title, sub, side, file) => `<label class="q-row mup-row"><input type="checkbox" class="check" ${key}${on ? " checked" : ""} aria-label="${esc(title)}"><span class="cover">${muCover(title, file)}</span><div class="app-body"><div class="app-name" dir="auto">${esc(title)}</div><div class="app-sub" dir="auto">${esc(sub)}</div></div><span class="t-pct">${side}</span></label>`;
  const has = (f) => pick.chosen.has(pickKey(f)), many = (n) => `${n} song${n === 1 ? "" : "s"}`, t = pick.text.toLowerCase();
  let html;
  if (pick.tab === "songs") html = pick.rows.map((f, i) => row(has(f), `data-song="${i}"`, f.title || f.name, [f.artist, f.album, f.drive && "Google Drive"].filter(Boolean).join(" · "), f.seconds ? muTime(f.seconds) : "", f)).join("") + (pick.read < pick.count ? '<button class="btn mup-more" id="mup-more">Show more</button>' : "");
  else if (pick.tab === "albums") html = pick.albums.map((a, i) => row([...pick.chosen.values()].filter((f) => f.album === a.name).length >= a.count, `data-whole="${i}"`, a.name, "", many(a.count))).join("");
  else html = mu.lists.map((l, i) => (l.name.toLowerCase().includes(t) ? row(l.songs.length > 0 && l.songs.every(has), `data-plist="${i}"`, l.name, "", many(l.songs.length)) : "")).join("");
  const none = { songs: pick.count < 0 ? "Looking…" : pick.text ? "No song of yours matches." : "No songs found yet. Grim looks in the folders you chose in Files.", albums: pick.count < 0 ? "Looking…" : "No albums found.", lists: mu.lists.length ? "No playlist matches." : "No playlists yet. Make one under This PC: fill the queue, then save it." }[pick.tab];
  muHtml($("mup-body"), html || `<div class="clip-empty">${none}</div>`);
  const n = pick.chosen.size;
  $("mup-count").textContent = n ? `${many(n)} chosen` : "Tick the songs you want";
  $("mup-none").classList.toggle("hidden", !n);
  document.querySelectorAll("#mu-pick [data-pick]").forEach((b) => { b.disabled = !n || (b.dataset.pick === "auto" && !mb?.state?.auto); });
}
$("mu-own").onclick = pickOpen;
$("mup-close").onclick = pickClose;
$("mu-pick").addEventListener("click", (e) => { if (e.target === $("mu-pick")) pickClose(); });
$("mu-pick").addEventListener("keydown", (e) => { if (e.key === "Escape") { e.stopPropagation(); pickClose(); } });
$("mup-tabs").addEventListener("click", (e) => { const b = e.target.closest("[data-tab]"); if (b) pickTab(b.dataset.tab); });
$("mup-q").addEventListener("input", (e) => { clearTimeout(pick.timer); pick.timer = setTimeout(() => { pick.text = e.target.value.trim(); if (pick.tab === "lists") pickDraw(); else pickAsk(); }, 200); });
$("mup-none").onclick = () => { pick.chosen.clear(); pickDraw(); };
$("mup-body").addEventListener("click", (e) => { if (e.target.id === "mup-more") { e.target.disabled = true; pickAsk(pick.read); } });
$("mup-body").addEventListener("change", (e) => {
  const d = e.target.dataset, on = e.target.checked, set = (f) => (on ? pick.chosen.set(pickKey(f), f) : pick.chosen.delete(pickKey(f)));
  if (d.song) set(pick.rows[d.song]);
  else if (d.plist) mu.lists[d.plist].songs.forEach(set);
  else if (on) { pick.whole = pick.albums[d.whole].name; muQuestion(MU_PICKED, pick.whole, "album"); return; }
  else for (const [k, f] of pick.chosen) if (f.album === pick.albums[d.whole].name) pick.chosen.delete(k);
  pickDraw();
});
document.querySelectorAll("#mu-pick [data-pick]").forEach((b) => { b.onclick = () => {
  const how = b.dataset.pick;
  if (how !== "auto" && !muState("party").on) { toast("Turn the bot on first."); return; }
  muToParty([...pick.chosen.values()].slice(0, how === "auto" ? 200 : 50), how, how === "auto" ? "This PC" : "");
  pickClose();
}; });

/** A playlist's songs, as they are on this PC and in Google Drive now. */
function muPlayList(l) {
  mu.wanted = l.songs;
  const paths = l.songs.filter((s) => s.path).map((s) => s.path);
  if (paths.length) send("flSongs", { token: mu.asked, paths }); else songsCame({ rows: [] });
}
function songsCame(m) {
  const here = new Map(m.rows.map((f) => [flJoin(f).toLowerCase(), f]));
  const songs = (mu.wanted || []).map((s) => (s.drive ? dr.songs.get(s.drive) : here.get(s.path.toLowerCase()))).filter(Boolean);
  if (songs.length) flpQueue(songs);
  else toast(mu.wanted?.some((s) => s.drive) ? "None of these songs are here any more. Is Google Drive connected?" : "None of these songs are in your folders any more.");
}

musicShown();
