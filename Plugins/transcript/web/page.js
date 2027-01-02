// The Transcript page (Transcript.cs): an address or a file, and then its words. Grim gives `grim` and puts page.html in place first.
let grim, send, esc;
const $ = (id) => document.getElementById(id);
const html = (el, text) => { if (el.tcWas !== text) el.innerHTML = el.tcWas = text; };
const show = (el, on) => el.classList.toggle("hidden", !on);

let tc = null, tcLines = [], tcKey = 0, tcAsked = 0;

function renderAll(m) {
  const was = tc;
  tc = m;
  const d = m.doc;
  show($("tc-problem"), m.problem); $("tc-problem").textContent = m.problem;
  show($("tc-none"), !d); show($("tc-work"), d); show($("tc-does"), d);
  $("tc-read").disabled = m.busy; $("tc-read").textContent = m.busy ? "Reading…" : "Read"; show($("tc-stop"), m.busy);
  $("tc-pick").disabled = m.busy;
  show($("tc-recent-box"), m.recent.length);
  html($("tc-recent"), m.recent.map((r, n) => `<button data-tc-again="${n}"><div class="row-title" dir="auto">${esc(r.title)}</div><div class="row-sub" dir="auto">${esc(r.about || "YouTube")}</div></button>`).join(""));
  $("tc-recent").querySelectorAll("button").forEach((b) => { b.disabled = m.busy; });
  if (!d) { tcKey = tcAsked = 0; tcLines = []; if (was?.doc) { html($("tc-lines"), ""); $("tc-q").value = $("tc-url").value = ""; } return; }

  $("tc-title").textContent = d.title;
  $("tc-about").textContent = [d.about, d.length, `${d.lines.toLocaleString("en")} ${d.lines === 1 ? "line" : "lines"}`].filter(Boolean).join(" · ");
  $("tc-words").textContent = d.words.toLocaleString("en");
  show($("tc-track-box"), d.tracks.length);
  html($("tc-track"), d.tracks.map((t) => `<option value="${esc(t.id)}">${esc(t.name)}${t.auto ? " (automatic)" : ""}</option>`).join(""));
  $("tc-track").value = d.track; $("tc-track").disabled = m.busy || d.tracks.length < 2;
  show($("tc-times-box"), d.timed); show($("tc-as-box"), d.timed);
  $("tc-times").checked = m.times; $("tc-as").value = m.saveAs;
  if (d.key !== tcKey) { if (tcAsked !== d.key) { tcAsked = d.key; send("lines"); } }
  else if (was.times !== m.times) draw();
}

function draw() {
  const words = $("tc-q").value.trim(), times = tc.doc.timed && tc.times, video = tc.doc.kind === "video";
  const find = words && new RegExp(`(${words.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")})`, "gi");
  const rows = tcLines.map((l, n) => [l, n]).filter(([l]) => !find || l.text.search(find) >= 0);
  // Every second part is one that was searched for.
  const text = (l) => (find ? l.text.split(find).map((part, n) => (n % 2 ? `<mark>${esc(part)}</mark>` : esc(part))).join("") : esc(l.text));
  const tag = video ? "button" : "div";
  $("tc-lines").classList.toggle("plain", !times);
  html($("tc-lines"), rows.map(([l, n]) => `<${tag} class="tc-line" data-n="${n}"${video ? ` title="Open the video at ${esc(l.at)}"` : ""}>${times ? `<time>${esc(l.at)}</time>` : ""}<span dir="auto">${text(l)}</span></${tag}>`).join("") || '<div class="tc-nothing">Nothing with these words.</div>');
  $("tc-found").textContent = find ? `${rows.length.toLocaleString("en")} ${rows.length === 1 ? "line" : "lines"}` : "";
}

function message(m) {
  if (m.type === "all") renderAll(m);
  else if (m.type === "lines" && m.key === tc?.doc?.key) { tcKey = m.key; tcLines = m.lines; $("tc-q").value = ""; draw(); }
  else if (m.type === "done") grim.toast(m.text);
}

export default function (g) {
  grim = g; ({ send, esc } = g);
  Object.entries({ "tc-pick": "pick", "tc-stop": "stop", "tc-forget": "forget", "tc-close": "close", "tc-copy": "copy", "tc-save": "save" }).forEach(([id, what]) => { $(id).onclick = () => send(what); });
  $("tc-form").addEventListener("submit", (e) => { e.preventDefault(); const url = $("tc-url").value.trim(); if (url && !tc?.busy) send("read", { url }); });
  $("tc-recent").addEventListener("click", (e) => { const r = tc.recent[e.target.closest("[data-tc-again]")?.dataset.tcAgain]; if (r) send("again", { kind: r.kind, id: r.id }); });
  $("tc-track").addEventListener("change", (e) => send("track", { id: e.target.value }));
  $("tc-times").addEventListener("change", (e) => send("times", { on: e.target.checked }));
  $("tc-as").addEventListener("change", (e) => send("saveAs", { type: e.target.value }));
  let typing;
  $("tc-q").addEventListener("input", () => { clearTimeout(typing); typing = setTimeout(() => { if (tcKey) draw(); }, 120); });
  // Words that are being marked with the mouse aren't a click.
  $("tc-lines").addEventListener("click", (e) => { const l = e.target.closest("button.tc-line"); if (l && !String(getSelection())) send("open", { line: Number(l.dataset.n) }); });
  const doc = (run) => () => { if (tc?.doc) run(); };
  return { message, shown: () => send("show"), search: [["Copy the words", doc(() => send("copy"))], ["Save the words", doc(() => send("save"))], ["Read another one", () => send("close")]] };
}
