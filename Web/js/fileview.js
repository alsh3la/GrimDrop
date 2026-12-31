// Seeing files without opening them: the panel beside a list, the large view (Space), and the music player.
"use strict";

const FL_FILES = "https://files.grim.invalid";
const flv = { on: flStore("fl-prev") !== false, id: null, data: null, at: -1 };
const flUrl = (kind, f, more = "") => f.drive ? `${FL_FILES}/drive/${f.id}?v=${f.date}-${f.size}` : `${FL_FILES}/${kind}/${f.id}${more}?v=${f.date}-${f.size}`;

// MARK: Panel

function flPreviewShow() {
  $("fl-prev").classList.toggle("hidden", !flv.on);
  $("fl-prev-on").classList.toggle("on", flv.on);
  $("fl-prev-on").setAttribute("aria-pressed", String(flv.on));
  $("fl-body").style.setProperty("--prev", `${Math.max(220, Math.min(620, flStore("fl-prev-w") || 300))}px`);
}
$("fl-prev-on").onclick = () => { flv.on = !flv.on; flStore("fl-prev", flv.on); flPreviewShow(); flPreviewSoon(); };
flPreviewShow();

/** Follows the selection a moment later, so holding an arrow key doesn't read every file on the way. */
function flPreviewSoon() {
  clearTimeout(flPreviewSoon.t);
  flPreviewSoon.t = setTimeout(() => {
    if (flv.at >= 0) return;                                // the large view asks for itself
    const f = flOne();
    if (f && flv.on && flList.view) { if (flv.id !== f.id || flv.data?.date !== f.date) { flv.id = f.id; send("flPreview", { id: f.id }); } }
    else { flv.id = flv.data = null; renderFlPreview(); }
  }, 90);
}
function renderFilePreview(m) {
  if (m.id !== flv.id) return;
  flv.data = m;
  if (flv.at >= 0) renderFlView(); else renderFlPreview();
}

/** The file itself, drawn into `box`: small in the panel, large in the view. */
function flDraw(box, m, large) {
  box.className = `fl-draw ${m.how}`;
  const icon = () => { box.innerHTML = `<span class="fl-pic fl-huge">${m.dir ? groupIcon("folder") : flSvg(m.kind)}${fl?.thumbs && !m.dir && ["icon", "audio"].includes(m.how) ? `<img src="https://thumbs.grim.invalid/${m.id}?s=256&v=${m.date}-${m.size}" alt="" draggable="false">` : ""}</span>${m.note ? `<p>${esc(m.note)}</p>` : ""}`; };
  if (m.how === "audio") {                                 // the song belongs to the player below, so it goes on when this panel shows something else
    icon();
    box.insertAdjacentHTML("beforeend", `<button class="btn fl-song" data-song></button>`);
    box.lastElementChild.song = m;
    box.lastElementChild.onclick = () => flpSong(m);
    flpButtons();
    return;
  }
  if (!fl?.thumbs && ["image", "video", "pdf"].includes(m.how)) return icon();        // sample data: there are no files
  if (m.how === "image") {
    const img = new Image();
    img.alt = "";
    img.draggable = false;
    img.onerror = () => { m.note = /\.(heic|heif)$/i.test(m.name) ? "Windows needs its free “HEIF Image Extensions” from the Microsoft Store to show this photo." : "This picture can’t be shown. It may be damaged, or Windows can’t read this kind."; icon(); };
    img.src = flUrl("picture", m);
    box.replaceChildren(img);
    if (large) flZoom(box, img);
  } else if (m.how === "video") {
    const media = document.createElement("video");
    media.controls = true;
    media.preload = "metadata";
    media.volume = flpVolume();
    media.onerror = () => { m.note = "Grim can’t play this file. Open it in your usual player."; m.how = "icon"; flDraw(box, m, large); };
    // A video whose picture can't be read plays as sound only: say so and not a black square.
    media.onloadeddata = () => { if (!media.videoWidth) media.onerror(); };
    media.onloadedmetadata = () => { if (m.resume && m.resume < media.duration - 5) media.currentTime = m.resume; if (large) media.play().catch(() => {}); };
    const note = () => { if (media.duration) { m.resume = media.currentTime; send("flWatched", { id: m.id, seconds: media.currentTime, length: media.duration }); } };
    media.onpause = media.onended = note;
    media.ontimeupdate = () => { if (Math.abs(media.currentTime - (media.noted || 0)) > 15) { media.noted = media.currentTime; note(); } };
    media.onplay = () => { if (!$("fp-audio").paused) $("fp-audio").pause(); };
    media.src = flUrl("raw", m);
    box.replaceChildren(media);
  } else if (m.how === "pdf") {
    const width = large ? 1400 : 600;
    box.replaceChildren(...Array.from({ length: Math.min(m.pages, large ? 300 : 20) }, (_, i) => { const img = new Image(); img.loading = "lazy"; img.alt = `Page ${i + 1}`; img.src = `${FL_FILES}/pdf/${m.id}/${i}?w=${width}&v=${m.date}-${m.size}`; img.onload = () => img.classList.add("here"); return img; }));
  } else if (m.how === "text") {
    const lines = m.text.replace(/\r\n?/g, "\n").replace(/\n$/, "").split("\n");
    box.innerHTML = '<div class="fl-code" dir="auto"><pre class="nums" aria-hidden="true"></pre><pre class="lines"></pre></div>';
    box.querySelector(".nums").textContent = lines.map((_, i) => i + 1).join("\n");
    box.querySelector(".lines").textContent = lines.join("\n");
    if (m.more) box.append(Object.assign(document.createElement("p"), { textContent: "Only the first part is shown." }));
  } else if (m.how === "zip") {
    box.innerHTML = `<p>${flCount(m.entryCount)}, ${size2(m.entryBytes)} unpacked</p>${m.entries.map((e) => `<div class="fl-zip"><bdi title="${esc(e.name)}">${esc(e.name)}</bdi><span>${size2(e.size)}</span></div>`).join("")}${m.entryCount > m.entries.length ? `<p>And ${flCount(m.entryCount - m.entries.length, "more file")}.</p>` : ""}`;
  } else icon();
}

function flStop(box) { box.querySelectorAll("video").forEach((v) => { v.onerror = null; v.pause(); v.removeAttribute("src"); v.load(); }); }

function renderFlPreview() {
  const m = flv.data, box = $("fl-prev-in");
  flStop(box);
  if (!m) { const n = flList.chosen.size; box.innerHTML = `<p class="fl-prev-none">${n > 1 ? `${n.toLocaleString("en")} selected` : "Select a file to see it here. Space shows it large."}</p>`; return; }
  if (m.how === "none") { box.innerHTML = `<p class="fl-prev-none">${esc(m.note)}</p>`; return; }          // it was moved or deleted meanwhile
  const lines = [["Kind", m.dir ? "Folder" : (/\.([^.]+)$/.exec(m.name)?.[1] || "File").toUpperCase()], ...(m.dir ? [] : [["Size", size2(m.size)]]), ["Changed", flDate(m.date)], ...(m.details || []).map((d) => [d.label, d.value]), ["In", flWhere(m.folder)]];
  const f = [...flList.rows.values()].find((x) => x.id === m.id);
  box.innerHTML = `<div></div><h3 dir="auto">${esc(m.name)}</h3><div class="fl-prev-tags">${flDots(f || {})}</div><dl>${lines.map(([a, b]) => `<dt>${esc(a)}</dt><dd dir="auto">${esc(b)}</dd>`).join("")}</dl>`;
  flPaint(box);
  flDraw(box.firstElementChild, m, false);
}
$("fl-prev-in").addEventListener("dblclick", (e) => { if (flv.data && e.target.closest(".image, .pdf")) flView(flList.at); });

$("fl-grip").addEventListener("pointerdown", (e) => {
  const grip = $("fl-grip"), right = $("fl-prev").getBoundingClientRect().right;
  grip.setPointerCapture(e.pointerId);
  grip.onpointermove = (m) => { flStore("fl-prev-w", Math.round(right - m.clientX)); flPreviewShow(); };
  grip.onpointerup = () => { grip.onpointermove = null; };
});

// MARK: Large view

function flView(i) {
  const f = flList.rows.get(i);
  if (!f) return;
  if (f.dir) { flGo(flJoin(f)); return; }
  flStop($("fl-prev-in"));
  flv.at = i;
  $("fl-view").classList.remove("hidden");
  if (flv.id === f.id && flv.data && flv.data.how !== "none") renderFlView();
  else { flv.id = f.id; flv.data = null; $("fv-name").textContent = f.name; $("fv-sub").textContent = "\u00a0"; send("flPreview", { id: f.id }); }
  $("fv-prev").disabled = i <= 0;
  $("fv-next").disabled = i >= flList.count - 1;
  $("fv-close").focus();
}
function flViewClose() {
  if (flv.at < 0) return;
  flv.at = -1;
  flStop($("fv-stage"));
  $("fv-stage").replaceChildren();
  $("fl-view").classList.add("hidden");
  $("fl-scroll").focus();
  if (flv.on) renderFlPreview();
}
function renderFlView() {
  const m = flv.data;
  if (m.how !== "none") $("fv-name").textContent = m.name;
  $("fv-sub").textContent = m.how === "none" ? "" : `${flv.at + 1} of ${flList.count.toLocaleString("en")} · ${size2(m.size)} · ${flDate(m.date)}`;
  flStop($("fv-stage"));
  const box = document.createElement("div");
  $("fv-stage").replaceChildren(box);
  flDraw(box, m, true);
}
function flViewMove(by) {
  const i = flv.at + by;
  if (flv.at < 0 || i < 0 || i >= flList.count) return;
  flShowRow(i);
  flLoad();
  flChoose(i);
  const go = (tries) => { if (flv.at < 0) return; if (flList.rows.has(i)) flView(i); else if (tries) setTimeout(() => go(tries - 1), 60); };
  go(30);
}
$("fv-prev").onclick = () => flViewMove(-1);
$("fv-next").onclick = () => flViewMove(1);
$("fv-close").onclick = flViewClose;
$("fv-open").onclick = () => { if (flv.data) send("flOpen", { ids: [flv.data.id] }); };
$("fv-stage").addEventListener("click", (e) => { if (e.target === $("fv-stage")) flViewClose(); });
window.addEventListener("keydown", (e) => {
  if (flv.at < 0 || asking) return;
  const video = $("fv-stage").querySelector("video");
  const does = { Escape: flViewClose, ArrowLeft: () => (video && e.shiftKey ? (video.currentTime -= 10) : flViewMove(-1)), ArrowRight: () => (video && e.shiftKey ? (video.currentTime += 10) : flViewMove(1)), " ": () => (video ? (video.paused ? video.play() : video.pause()) : flv.data?.how === "audio" ? flpSong(flv.data) : flViewClose()) }[e.key];
  if (!does || e.ctrlKey || e.altKey) return;
  e.preventDefault();
  e.stopPropagation();
  does();
}, true);

/** The wheel zooms where the pointer is, dragging moves, a double click goes between the whole picture and its real size. */
function flZoom(box, img) {
  let zoom = 1, x = 0, y = 0;
  const draw = () => { img.style.transform = `translate(${x}px, ${y}px) scale(${zoom})`; box.classList.toggle("zoomed", zoom > 1); };
  const to = (next, e) => {
    const r = box.getBoundingClientRect(), px = e.clientX - r.left - r.width / 2, py = e.clientY - r.top - r.height / 2;
    next = Math.max(1, Math.min(12, next));
    x = next === 1 ? 0 : px - ((px - x) * next) / zoom;
    y = next === 1 ? 0 : py - ((py - y) * next) / zoom;
    zoom = next;
    draw();
  };
  box.addEventListener("wheel", (e) => { e.preventDefault(); to(zoom * (e.deltaY < 0 ? 1.2 : 1 / 1.2), e); }, { passive: false });
  box.addEventListener("dblclick", (e) => to(zoom > 1 ? 1 : Math.max(2, img.naturalWidth / (img.clientWidth || 1)), e));
  box.addEventListener("pointerdown", (e) => {
    if (zoom === 1) return;
    box.setPointerCapture(e.pointerId);
    const from = [e.clientX - x, e.clientY - y];
    box.onpointermove = (m) => { x = m.clientX - from[0]; y = m.clientY - from[1]; draw(); };
    box.onpointerup = () => { box.onpointermove = null; };
  });
}

// MARK: Player

const flp = { queue: [], at: -1, order: [], shuffle: !!flStore("fl-shuffle") };
const flpAudio = $("fp-audio");
function flpVolume() { return Math.max(0, Math.min(1, flStore("fl-volume") ?? 0.8)); }
const FP_PLAY = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13l11-6.5z"/></svg>', FP_PAUSE = '<svg viewBox="0 0 24 24"><path d="M8.5 6v12M15.5 6v12"/></svg>';

/** Plays a song, and what follows it in the list. */
function flPlay(f) {
  const songs = [...flList.rows.entries()].sort((a, b) => a[0] - b[0]).map(([, x]) => x).filter((x) => x.kind === "audio" && !x.cloud);
  flpQueue(songs.some((x) => x.id === f.id) ? songs : [f], f);
}
/** These songs instead of the ones before, from `first` on (a shuffled queue without one starts anywhere). */
function flpQueue(songs, first) {
  flp.queue = songs;
  flpOrder(first ? songs.findIndex((x) => x.id === first.id) : flp.shuffle ? Math.floor(Math.random() * songs.length) : 0);
  flpStart(0);
}
/** One more song at the end; it starts at once when nothing plays any more. */
function flpAdd(f) {
  if (!flpNow()) { flpQueue([f]); return; }
  flp.order.push(flp.queue.push(f) - 1);
  if (flpAudio.ended) flpNext(); else renderPlayer();
}
function flpPlayNow(f) {
  if (!flpNow()) { flpQueue([f]); return; }
  flp.order.splice(flp.at + 1, 0, flp.queue.push(f) - 1);
  flpNext();
}
/** Takes a song that waits out of the queue. */
function flpDrop(at) {
  const gone = flp.order[at];
  if (gone === undefined || at === flp.at) return;
  flp.queue = flp.queue.filter((_, i) => i !== gone);
  flp.order = flp.order.filter((i) => i !== gone).map((i) => (i > gone ? i - 1 : i));
  if (at < flp.at) flp.at--;
  renderPlayer();
}
function flpSetVolume(percent) {
  flStore("fl-volume", percent / 100);
  flpAudio.volume = flpVolume();
  $("fp-volume").value = percent;
  paintRange($("fp-volume"));
}
/** The button beside a song: plays it, or pauses and goes on when it is the one in the player. */
const flpIs = (f) => { const now = flpNow(); return !!now && now.name === f.name && now.folder === f.folder; };
function flpSong(f) { if (flpIs(f)) flpToggle(); else flPlay(f); }
function flpButtons() {
  document.querySelectorAll("[data-song]").forEach((b) => {
    const on = !flpAudio.paused && flpIs(b.song);
    if (b.textContent !== (on ? "Pause" : "Play")) b.innerHTML = on ? `${FP_PAUSE}Pause` : `${FP_PLAY}Play`;
  });
}
function flpOrder(first) {
  const rest = flp.queue.map((_, i) => i).filter((i) => i !== first);
  if (flp.shuffle) { for (let i = rest.length - 1; i > 0; i--) { const j = Math.floor(Math.random() * (i + 1)); [rest[i], rest[j]] = [rest[j], rest[i]]; } flp.order = [first, ...rest]; flp.shift = 0; }
  else { flp.order = flp.queue.map((_, i) => i); flp.shift = first; }
}
const flpNow = () => flp.queue[flp.order[flp.at]];
function flpStart(step) {
  flp.at = step + (flp.shift || 0);
  flp.shift = 0;
  const f = flpNow();
  if (!f) { flpStop(); return; }
  flpAudio.volume = flpVolume();
  flpAudio.src = flUrl("raw", f);
  flpAudio.play().catch(() => {});
  if (f.drive) drStarted(f);
  renderPlayer();
}
function flpStop() {
  flpAudio.pause();
  flpAudio.removeAttribute("src");
  flp.at = -1;
  if (navigator.mediaSession) navigator.mediaSession.metadata = null;
  flpButtons();
  musicShown();
  if (mu.place !== "pc") musicCame("pc");
}
function renderPlayer() {
  const f = flpNow();
  if (!f) return;
  $("fp-title").textContent = f.title || f.name;
  $("fp-sub").textContent = [f.artist, f.album].filter(Boolean).join(" · ") || flWhere(f.folder);
  $("fp-art").classList.remove("has");
  $("fp-art").innerHTML = flPicture(f).replace(/^<span class="fl-pic">|<\/span>$/g, "");
  $("fp-shuffle").classList.toggle("on", flp.shuffle);
  $("fp-shuffle").setAttribute("aria-pressed", String(flp.shuffle));
  $("fp-next").disabled = flp.at >= flp.order.length - 1;
  // Windows' media keys, and its own volume panel.
  if (navigator.mediaSession && window.MediaMetadata) navigator.mediaSession.metadata = new MediaMetadata({ title: f.title || f.name, artist: f.artist || "", album: f.album || "" });
  flpTime();
  musicShown();
  if (mu.place !== "pc") musicCame("pc");
}
function flpTime() {
  const d = flpAudio.duration || flpNow()?.seconds || 0, t = flpAudio.currentTime || 0;
  $("fp-play").innerHTML = flpAudio.paused ? FP_PLAY : FP_PAUSE;
  flpButtons();
  $("fp-time").textContent = flTime(t);
  $("fp-length").textContent = flTime(d);
  if (flp.wasPaused !== flpAudio.paused) { flp.wasPaused = flpAudio.paused; musicCame("pc"); } else if (mu.place === "pc") muTick();
  if (!flp.seeking) { $("fp-seek").value = d ? Math.round((t / d) * 1000) : 0; paintRange($("fp-seek")); }
}
const flpPrev = () => { if (flpAudio.currentTime > 4 || flp.at <= 0) flpAudio.currentTime = 0; else flpStart(flp.at - 1); };
const flpNext = () => { if (flp.at < flp.order.length - 1) flpStart(flp.at + 1); };
const flpToggle = () => { if (flpAudio.paused) flpAudio.play().catch(() => {}); else flpAudio.pause(); };
["play", "pause", "timeupdate", "durationchange"].forEach((e) => flpAudio.addEventListener(e, flpTime));
flpAudio.addEventListener("play", () => document.querySelectorAll(".fl-draw video").forEach((v) => v.pause()));
flpAudio.addEventListener("ended", () => { if (flp.at < flp.order.length - 1) flpNext(); else flpTime(); });
flpAudio.addEventListener("error", () => {
  const f = flpNow();
  if (!f || !flpAudio.getAttribute("src")) return;
  toast(f.drive ? `“${f.title || f.name}” didn’t play from Google Drive.` : `Grim can’t play “${f.name}”. Open it in your usual player.`);
  if (flp.at < flp.order.length - 1 && (flp.fails = (flp.fails || 0) + 1) < 5) flpNext(); else { flp.fails = 0; flpStop(); }
});
flpAudio.addEventListener("playing", () => { flp.fails = 0; });
$("fp-play").onclick = flpToggle;
$("fp-prev").onclick = flpPrev;
$("fp-next").onclick = flpNext;
$("fp-close").onclick = flpStop;
$("fp-shuffle").onclick = () => {
  flp.shuffle = !flp.shuffle;
  flStore("fl-shuffle", flp.shuffle);
  const now = flp.order[flp.at];
  flpOrder(now);
  flp.at = flp.shift;
  flp.shift = 0;
  renderPlayer();
};
$("fp-seek").addEventListener("input", () => { flp.seeking = true; });
$("fp-seek").addEventListener("change", () => { flp.seeking = false; if (flpAudio.duration) flpAudio.currentTime = ($("fp-seek").value / 1000) * flpAudio.duration; });
$("fp-volume").value = Math.round(flpVolume() * 100);
paintRange($("fp-volume"));
$("fp-volume").addEventListener("input", (e) => flpSetVolume(Number(e.target.value)));
$("fp-queue").onclick = (e) => {
  const from = Math.max(0, flp.at - 2);
  flMenuAt(e.currentTarget, flp.order.slice(from, from + 14).map((q, i) => ({ text: flp.queue[q].title || flp.queue[q].name, on: from + i === flp.at, note: flp.queue[q].artist || "", run: () => flpStart(from + i) })));
};
if (navigator.mediaSession)
  for (const [key, run] of [["play", flpToggle], ["pause", flpToggle], ["previoustrack", flpPrev], ["nexttrack", flpNext]])
    try { navigator.mediaSession.setActionHandler(key, run); } catch {}
