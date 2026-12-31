"use strict";
// The small window over everything: a translation, or what a QR code says. It also runs the translator (translate/engine.js) for Grim's page.
//   C# -> here: {type:"view", …} what to show, {type:"work", id, steps, texts} something to translate
//   here -> C#: {cmd:"done", id, texts}, {cmd:"failed", id, error}, {cmd:"size", h} and the buttons
const wv = window.chrome && window.chrome.webview;
const $ = (id) => document.getElementById(id);
const send = (cmd, extra = {}) => { if (wv) wv.postMessage({ cmd, ...extra }); else console.log(cmd, JSON.stringify(extra)); };
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

let view = null;

// MARK: The translator

let engine = null, rest = 0;
const waiting = new Set();

function work(m) {
  if (!engine) {
    engine = new Worker("translate/engine.js");
    engine.onmessage = ({ data }) => { waiting.delete(data.id); send(data.texts ? "done" : "failed", data); idle(); };
    engine.onerror = (e) => { e.preventDefault(); const lost = [...waiting]; stop(); lost.forEach((id) => send("failed", { id, error: e.message || "The translator stopped." })); };
  }
  clearTimeout(rest);
  waiting.add(m.id);
  engine.postMessage({ id: m.id, steps: m.steps, texts: m.texts });
}
function stop() { engine?.terminate(); engine = null; waiting.clear(); }
/// It holds a few hundred megabytes, so it goes when nothing was translated for three minutes.
function idle() { clearTimeout(rest); if (!waiting.size) rest = setTimeout(stop, 180000); }

// MARK: What it shows

const paragraphs = (texts, lang) => texts.map((t) => `<p dir="auto"${lang ? ` lang="${esc(lang)}"` : ""}>${esc(t)}</p>`).join("");

function code(c, i) {
  const fields = c.fields.map((f) => `<dt>${esc(f.name)}</dt><dd dir="auto"${f.name === "Careful" ? ' class="careful"' : ""}>${esc(f.value)}</dd>`).join("");
  const plain = ["link", "text", "product", "place"].includes(c.kind);
  const copy = { wifi: "Copy password", email: "Copy address", phone: "Copy number" }[c.kind] || "Copy";
  return `<section class="code"><h2>${esc(c.title)}</h2>${plain ? `<p class="text" dir="auto">${esc(c.text)}</p>` : ""}${fields ? `<dl>${fields}</dl>` : ""}
    <div class="acts">${c.link ? `<button class="btn primary" data-do="open" data-i="${i}">${c.kind === "email" ? "Write an email" : c.kind === "place" ? "Open in Google Maps" : "Open the link"}</button>` : ""}<button class="btn" data-do="copyCode" data-i="${i}">${copy}</button></div></section>`;
}

function render(v) {
  view = v;
  document.documentElement.dataset.accent = v.accent || "violet";
  document.body.classList.toggle("black", v.theme === "black");
  document.body.dataset.size = v.size || "";
  $("stay").setAttribute("aria-pressed", String(!!v.stay));
  const text = v.kind === "text", need = v.kind === "need";
  $("what").textContent = v.title || "";
  $("into").classList.toggle("hidden", !(text || need));
  document.querySelectorAll("[data-into]").forEach((b) => { b.classList.toggle("on", b.dataset.into === v.into); b.setAttribute("aria-pressed", String(b.dataset.into === v.into)); });
  $("foot").classList.toggle("hidden", !(text || need));
  $("body").innerHTML = text
    ? `<div class="done" lang="${esc(v.into)}">${paragraphs(v.done, v.into)}</div>${v.original ? `<div class="was" lang="${esc(v.from)}">${paragraphs(v.texts, v.from)}</div>` : ""}`
    : need ? `<div class="note">${esc(v.note)}</div>${v.progress == null ? `<button class="btn primary" data-do="fetch">Download ${esc(v.megabytes)} MB</button>` : `<progress max="1" value="${Number(v.progress)}"></progress>`}`
    : v.kind === "codes" ? v.codes.map(code).join("")
    : v.kind === "busy" ? `<div class="busy"><i class="spin"></i>${esc(v.note)}</div>`
    : `<div class="note">${esc(v.note)}</div>${v.again ? '<button class="btn" data-do="again">Choose again</button>' : ""}`;
  $("foot").innerHTML = !(text || need) ? "" : `${text ? `<button class="btn primary" data-do="copy">Copy</button>${v.original ? '<button class="btn" data-do="copyWas">Copy original</button>' : ""}<button class="btn" data-do="google" title="Opens your browser and sends this text to Google">Google Translate</button>` : ""}
    <select class="from" id="from" aria-label="Translate from">${v.languages.map((l) => `<option value="${esc(l.code)}"${l.code === v.from ? " selected" : ""}>From ${esc(l.name)}</option>`).join("")}</select>`;
  $("body").scrollTop = 0;
  measure();
}

/// How tall the window has to be for all of it; C# keeps it on the screen.
function measure() {
  const rows = [...$("box").children].filter((e) => e.id !== "body").reduce((h, e) => h + e.offsetHeight, 0);
  const body = $("body"), was = body.style.flex;
  body.style.flex = "none";
  const tall = body.scrollHeight;
  body.style.flex = was;
  send("size", { h: Math.ceil(rows + tall) });
}

function said(b) { const was = b.textContent; b.textContent = "Copied"; setTimeout(() => (b.textContent = was), 1100); }

document.addEventListener("click", (e) => {
  const into = e.target.closest("[data-into]");
  if (into) { send("into", { into: into.dataset.into }); return; }
  const b = e.target.closest("[data-do]");
  if (!b) return;
  send(b.dataset.do, b.dataset.i ? { i: Number(b.dataset.i) } : {});
  if (b.dataset.do.startsWith("copy")) said(b);
});
document.addEventListener("change", (e) => { if (e.target.id === "from") send("from", { from: e.target.value }); });
$("stay").onclick = () => send("stay");
$("close").onclick = () => send("hide");
document.addEventListener("keydown", (e) => {
  if (e.key === "Escape") send("hide");
  else if (e.ctrlKey && e.key.toLowerCase() === "c" && String(getSelection()) === "") $("box").querySelector('[data-do="copy"], [data-do="copyCode"]')?.click();
});

function onMessage(m) {
  if (m.type === "view") render(m);
  else if (m.type === "work") work(m);
  else if (m.type === "stay") $("stay").setAttribute("aria-pressed", String(m.on));
  else if (m.type === "progress") { const bar = document.querySelector("progress"); if (bar) bar.value = m.value; }
}
if (wv) wv.addEventListener("message", (e) => onMessage(e.data));
