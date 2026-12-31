// The Converter page. The work is in Converter.cs; which formats there are in ConvertRules.cs.
"use strict";

let cv = { busy: false, folder: null, ffmpeg: true, megabytes: 0, fetching: null, choices: {}, items: [] };
let cvWatching = false;

const CV_KINDS = {
  picture: ["Pictures", "image"], video: ["Videos and GIFs", "film"], audio: ["Music and sound", "music"], pdf: ["PDFs", "book"], office: ["Office files", "list"],
};
// What a format is called, and when to choose it.
const CV_FORMATS = {
  jpg: ["JPG", "Small, and opens everywhere."], png: ["PNG", "No loss, and keeps see-through parts. Larger."], webp: ["WebP", "Smaller than JPG, made for websites."],
  pdf: ["PDF", "Looks the same on every device."], ico: ["ICO", "A Windows icon with every size inside."], tiff: ["TIFF", "No loss, for printing."], bmp: ["BMP", "For old programs. Very large."],
  mp4: ["MP4", "Plays on everything."], hevc: ["MP4 (H.265)", "About half the size. Takes longer, and old devices can't play it."], mkv: ["MKV", "Keeps every sound track. For players such as VLC."],
  webm: ["WebM", "For websites. Takes the longest."], gif: ["GIF", "Moves everywhere, without sound. 480p at most, best for short clips."],
  mp3: ["MP3", "Plays on everything."], m4a: ["M4A", "Better sound than MP3 at the same size."], wav: ["WAV", "No loss, for editing. Large."], flac: ["FLAC", "No loss, about half of WAV."], opus: ["Opus", "The smallest that still sounds good."],
};
const CV_QUALITY = [["best", "Best quality"], ["balanced", "Balanced"], ["small", "Smallest file"]];
const CV_SIZES = { picture: [3840, 2560, 1920, 1280, 640].map((n) => [n, `${n} px at most`]), pdf: [3840, 2560, 1920, 1280].map((n) => [n, `${n} px at most`]), video: [[2160, "4K at most"], [1440, "1440p at most"], [1080, "1080p at most"], [720, "720p at most"], [480, "480p at most"]] };
const cvHasQuality = (f) => ["jpg", "webp", "pdf", "mp4", "hevc", "mkv", "webm", "gif", "mp3", "m4a", "opus"].includes(f);
const cvHasSize = (kind, f) => kind === "picture" ? f !== "ico" : kind === "pdf" || (kind === "video" && ["mp4", "hevc", "mkv", "webm"].includes(f));
const cvIcon = (kind) => `<svg class="row-ico" viewBox="0 0 24 24" aria-hidden="true">${GROUP_ICONS[CV_KINDS[kind][1]][1]}</svg>`;
const cvFiles = (n) => `${n} ${n === 1 ? "file" : "files"}`;

function renderConvert(m) {
  if (m) cv = m;
  $("nav-convert").classList.toggle("hidden", !cv.busy);
  const waiting = cv.items.filter((i) => i.state !== "done"), done = cv.items.filter((i) => i.state === "done").reverse();
  const ready = waiting.filter((i) => i.state !== "working").length;

  $("cv-where").textContent = cv.folder || "Beside the original file";
  $("cv-beside").classList.toggle("hidden", !cv.folder);
  $("cv-bar").classList.toggle("hidden", !waiting.length);
  $("cv-start").classList.toggle("hidden", cv.busy);
  $("cv-start").textContent = `Convert ${cvFiles(ready)}`;
  $("cv-stop").classList.toggle("hidden", !cv.busy);
  $("cv-clear").disabled = !ready;
  const at = cv.items.find((i) => i.state === "working");
  $("cv-title").textContent = !cv.busy ? `${cvFiles(waiting.length)} to convert` : cv.fetching != null ? "Getting FFmpeg, only this once" : at ? `Converting ${at.name}` : "Converting…";
  // FFmpeg is fetched on the first use: said before, not after.
  const needs = !cv.ffmpeg && waiting.some((i) => i.kind === "video" || i.kind === "audio" || (i.kind === "picture" && cv.choices.picture?.format === "webp"));
  $("cv-sub").textContent = cv.fetching != null ? `${Math.round(cv.fetching * 100)}% of ${cv.megabytes} MB` : cv.busy ? `${cvFiles(ready)} after this` : needs ? `The first time, Grim downloads FFmpeg (${cv.megabytes} MB), a free converter.` : "The originals stay as they are.";

  cvDraw($("cv-groups"), Object.keys(CV_KINDS).map((kind) => cvGroup(kind, waiting.filter((i) => i.kind === kind))).join(""));
  $("cv-done-head").classList.toggle("hidden", !done.length);
  cvDraw($("cv-done"), done.map((i) => `<div class="lf-row cv-row" data-id="${i.id}">
      <span class="app-body"><span class="row-title" dir="auto">${esc(i.result)}</span><span class="row-sub">${cvSizes(i)}</span></span>
      <button class="btn small" data-do="cvOpen">Open</button>
      <button class="btn small" data-do="cvReveal">Show in folder</button>
      <button class="icon-btn" data-do="cvAgain" title="Convert ${esc(i.name)} again" aria-label="Convert ${esc(i.name)} again"><svg viewBox="0 0 24 24"><path d="M4 12a8 8 0 0 1 14-5.3L20 9M20 4v5h-5M20 12a8 8 0 0 1-14 5.3L4 15M4 20v-5h5"/></svg></button>
    </div>`).join(""));
  document.querySelectorAll("#cv-groups [data-part]").forEach((b) => { b.style.width = `${(cv.items.find((i) => i.id === Number(b.dataset.part))?.progress || 0) * 100}%`; });
}
/** What came out, against what went in. */
function cvSizes(i) {
  const less = i.size && i.resultSize ? Math.round((1 - i.resultSize / i.size) * 100) : 0;
  return `${size2(i.size)} → ${size2(i.resultSize)}${less >= 5 ? `, ${less}% smaller` : ""}`;
}
/** Draws only what is new, and gives the keyboard back its place: progress comes several times a second. */
function cvDraw(box, html) {
  if (box.cvHtml === html) return;
  const on = box.contains(document.activeElement) ? document.activeElement.dataset.key : null;
  box.innerHTML = box.cvHtml = html;
  if (on) box.querySelector(`[data-key="${CSS.escape(on)}"]`)?.focus();
}

function cvGroup(kind, items) {
  if (!items.length) return "";
  const c = cv.choices[kind] || { format: "", formats: [] }, many = items.length > 1;
  const pick = (what, label, list, value) => `<select class="select" data-key="${kind}-${what}" data-what="${what}" aria-label="${label}">${list.map(([v, name]) => `<option value="${v}"${String(v) === String(value) ? " selected" : ""}>${name}</option>`).join("")}</select>`;
  return `<div class="card cv-group" data-kind="${kind}">
    <div class="row">${cvIcon(kind)}
      <div><div class="row-title">${CV_KINDS[kind][0]}</div><div class="row-sub">${cvFiles(items.length)}, ${size2(items.reduce((n, i) => n + i.size, 0))}</div></div>
      <div class="cv-chips" role="group" aria-label="Convert to">${c.formats.map((f) => `<button class="chip${f === c.format ? " active" : ""}" data-key="${kind}-${f}" data-format="${f}" aria-pressed="${f === c.format}">${CV_FORMATS[f][0]}</button>`).join("")}</div>
    </div>
    <div class="row cv-how"><div class="row-sub">${esc(kind === "office" ? "Made by the Word, Excel or PowerPoint on this PC." : kind === "pdf" ? `Each page becomes a picture. ${CV_FORMATS[c.format]?.[1] || ""}` : CV_FORMATS[c.format]?.[1] || "")}</div>
      <div class="btn-row">
        ${kind === "picture" && c.format === "pdf" && many ? pick("oneFile", "How many PDFs", [["false", "A PDF for each"], ["true", "All in one PDF"]], c.oneFile) : ""}
        ${kind !== "office" && cvHasQuality(c.format) ? pick("quality", "Quality", CV_QUALITY, c.quality) : ""}
        ${cvHasSize(kind, c.format) ? pick("size", "Size", [[0, kind === "pdf" ? "200 dpi" : "Original size"], ...CV_SIZES[kind]], c.size) : ""}
      </div></div>
    <div class="cv-list">${items.map((i) => `<div class="lf-row cv-row" data-id="${i.id}">
      <span class="app-body"><span class="row-title" dir="auto" title="${esc(i.folder)}">${esc(i.name)}</span>
        ${i.state === "failed" ? `<span class="mt-blocked">${esc(i.note)}</span>` : i.state === "working" ? `<span class="bar"><i data-part="${i.id}"></i></span>` : ""}</span>
      <span class="row-sub">${size2(i.size)}</span>
      ${i.state === "working" ? '<span class="spinner"></span>' : `<button class="icon-btn" data-do="cvRemove" title="Remove from the list" aria-label="Remove ${esc(i.name)} from the list">${icons.close || "✕"}</button>`}
    </div>`).join("")}</div>
  </div>`;
}

function cvSet(kind, change) {
  const c = { ...cv.choices[kind], ...change };
  cv.choices[kind] = c;
  send("cvSet", { kind, format: c.format, quality: c.quality, size: Number(c.size), oneFile: String(c.oneFile) === "true" });
  renderConvert();
}
$("cv-groups").addEventListener("click", (e) => {
  const chip = e.target.closest("[data-format]"), act = e.target.closest("[data-do]");
  if (chip) cvSet(chip.closest("[data-kind]").dataset.kind, { format: chip.dataset.format });
  else if (act) send(act.dataset.do, { id: Number(act.closest("[data-id]").dataset.id) });
});
$("cv-groups").addEventListener("change", (e) => { const w = e.target.dataset.what; if (w) cvSet(e.target.closest("[data-kind]").dataset.kind, { [w]: w === "size" ? Number(e.target.value) : w === "oneFile" ? e.target.value === "true" : e.target.value }); });
$("cv-done").addEventListener("click", (e) => { const act = e.target.closest("[data-do]"); if (act) send(act.dataset.do, { id: Number(act.closest("[data-id]").dataset.id) }); });
$("cv-pick").onclick = () => send("cvPick");
$("cv-start").onclick = () => send("cvStart");
$("cv-stop").onclick = () => send("cvStop");
$("cv-clear").onclick = () => send("cvClear", { done: false });
$("cv-done-clear").onclick = () => send("cvClear", { done: true });
$("cv-folder").onclick = () => send("cvFolder");
$("cv-beside").onclick = () => send("cvBeside");

// Grim converts what is dropped on it while this page is open, so it has to know.
function watchConverter() {
  const on = !$("page-convert").classList.contains("hidden");
  if (on === cvWatching) return;
  send("cvShow", { on: (cvWatching = on) });
  document.querySelector("#drag-overlay .drag-box").textContent = on ? "Drop to convert" : "Drop to send";
}
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", watchConverter));

// The Files page: Convert… for what is selected.
flMenuParts.push(({ n, rows }) => n && rows.length && rows.every((f) => !f.dir) && rows.some((f) => ["picture", "video", "audio", "document"].includes(f.kind))
  ? [{ text: "Convert…", run: () => { flDo("flConvert"); goTo("convert"); } }] : []);
renderConvert();
