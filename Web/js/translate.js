// Translate: text and QR codes on the screen, and typed text (ScreenTranslate.cs). The small window with the answer is translate.html.
"use strict";

let tr = null;
let trSeq = 0, trTimer = 0;
const TR_KEYS = { Text: "tr-text-key", Code: "tr-code-key" };
const trName = (code) => tr?.languages.find((l) => l.code === code)?.name || code;

function renderTranslate(m) {
  tr = m;
  const arabic = m.languages.find((l) => l.code === "ar");
  $("tr-status").textContent = m.status || "";
  $("tr-status").classList.toggle("hidden", !m.status);
  // Before the first download there is one thing to do.
  $("tr-get").classList.toggle("hidden", arabic.here);
  $("tr-go").classList.toggle("hidden", !arabic.here);
  $("tr-get-text").textContent = m.adding ? `Getting ${m.adding}: ${Math.round(m.progress * 100)}%` : "Get Arabic and English once. After that it works without internet, and your text never leaves this PC.";
  $("tr-get-now").textContent = `Download ${arabic.megabytes} MB`;
  $("tr-get-now").disabled = !!m.adding;

  for (const [name, id] of Object.entries(TR_KEYS)) {
    const key = m.keys[name] || {}, own = `tr${name}`;
    $(id).textContent = key.label || "No shortcut";
    $(id).classList.toggle("none", !key.label);
    if (recording === own) continue;
    $(`${own}-hotkey`).textContent = key.label || "None";
    $(`${own}-hotkey`).classList.toggle("none", !key.label);
    $(`${own}-hotkey-sub`).textContent = key.error || $(`${own}-hotkey-sub`).dataset.about;
    $(`${own}-clear`).classList.toggle("hidden", !key.label);
  }
  document.querySelectorAll(".switch[data-tr]").forEach((s) => (s.checked = !!m.settings[s.dataset.tr]));
  if (document.activeElement !== $("tr-into")) $("tr-into").value = m.settings.into;
  if (document.activeElement !== $("tr-size")) $("tr-size").value = m.settings.size;

  $("tr-recent").classList.toggle("hidden", !m.history.length);
  $("tr-list").innerHTML = m.history.map((h) => {
    const code = h.kind === "code";
    return `<div class="tr-row" data-id="${esc(h.id)}"><div>
        <div class="tr-new" dir="auto">${esc(code ? h.text : h.result)}</div>
        <div class="tr-old" dir="auto">${esc(code ? h.result : h.text)}</div>
      </div>
      <div class="btn-row">${h.link ? '<button class="btn small" data-act="trOpen">Open</button>' : ""}
        <button class="icon-btn" data-act="trCopy" title="Copy" aria-label="Copy">${icons.copy}</button>
        <button class="icon-btn" data-act="trForget" title="Remove" aria-label="Remove">${icons.trash}</button></div>
    </div>`;
  }).join("");

  $("tr-langs").innerHTML = m.languages.map((l) => {
    const adding = !!m.adding && m.adding.split(" and ").includes(l.name), id = esc(l.code);
    const about = !l.here ? `${l.megabytes} MB` : l.reads ? "Ready" : "Only for text you type: Windows can't read it on the screen yet";
    const act = adding ? '<button class="btn small" data-stop>Stop</button>'
      : !l.here ? `<button class="btn small" data-add="${id}"${m.adding ? " disabled" : ""}>Download</button>`
      : (l.reads ? "" : `<button class="btn small" data-reader="${id}">Read it on the screen</button>`) + (l.code === "en" ? "" : `<button class="icon-btn" data-remove="${id}" title="Remove ${esc(l.name)}" aria-label="Remove ${esc(l.name)}"${m.adding ? " disabled" : ""}>${icons.trash}</button>`);
    return `<div class="tr-lang"><div><div class="row-title">${esc(l.name)}</div><div class="row-sub">${esc(adding ? `Downloading, ${Math.round(m.progress * 100)}%` : about)}</div></div><div class="btn-row">${act}</div>${adding ? `<progress max="1" value="${Number(m.progress)}"></progress>` : ""}</div>`;
  }).join("");

  // The language that was missing for the typed text is here now.
  if (trMissing && m.languages.find((l) => l.code === trMissing)?.here) trType();
}

// MARK: Typed text

let trMissing = null, trResult = "";

function trType() {
  clearTimeout(trTimer);
  trMissing = null;
  const text = $("tr-text").value;
  const seq = ++trSeq;
  if (!text.trim()) { trShow("", ""); return; }
  $("tr-out").classList.add("wait");
  send("trType", { text, into: tr.settings.into, seq });
}

function trShow(result, about) {
  trResult = result;
  $("tr-out").classList.remove("wait");
  $("tr-out").textContent = result;
  $("tr-about").textContent = about;
  $("tr-copy").classList.toggle("hidden", !result);
}

function trAnswer(m) {
  if (m.seq !== trSeq) return;                 // typed on meanwhile
  if (m.problem) { trShow("", m.problem); return; }
  if (!m.missing) { trShow(m.result, m.from === m.into ? `Already in ${trName(m.from)}` : `${trName(m.from)} to ${trName(m.into)}`); return; }
  trMissing = m.missing;
  trShow("", "");
  const l = tr.languages.find((x) => x.code === m.missing);
  $("tr-out").innerHTML = `<div class="tr-get"><p>${esc(l.name)} isn't downloaded yet.</p><button class="btn primary" data-add="${esc(l.code)}">Download ${l.megabytes} MB</button></div>`;
}

$("tr-text").addEventListener("input", () => { clearTimeout(trTimer); trTimer = setTimeout(trType, 350); });
$("tr-copy").onclick = () => { send("trCopy", { text: trResult }); toast("Copied"); };
$("tr-google").onclick = () => send("trGoogle", { text: $("tr-text").value, into: tr.settings.into });

// MARK: Buttons

$("tr-screen").onclick = () => send("trScreen");
$("tr-code").onclick = () => send("trCode");
$("tr-get-now").onclick = () => send("trAdd", { code: "ar" });
$("tr-clear").onclick = () => send("trForget");
$("tr-keys").onclick = () => { goTo("settings"); openTab("shortcuts"); };
$("tr-list").addEventListener("click", (e) => {
  const b = e.target.closest("[data-act]");
  if (!b) return;
  send(b.dataset.act, { id: b.closest(".tr-row").dataset.id });
  if (b.dataset.act === "trCopy") toast("Copied");
});
$("page-translate").addEventListener("click", (e) => {
  const b = e.target.closest("[data-add], [data-reader], [data-remove], [data-stop]");
  if (!b) return;
  if ("stop" in b.dataset) send("trStop");
  else if (b.dataset.add) send("trAdd", { code: b.dataset.add });
  else if (b.dataset.reader) send("trReader", { code: b.dataset.reader });
  else send("trRemove", { code: b.dataset.remove });
});
document.querySelectorAll(".switch[data-tr]").forEach((s) => s.addEventListener("change", () => send("trSet", { key: s.dataset.tr, on: s.checked })));
$("tr-into").addEventListener("change", (e) => { send("trSet", { key: "into", text: e.target.value }); });
$("tr-size").addEventListener("change", (e) => send("trSet", { key: "size", text: e.target.value }));
for (const name of Object.keys(TR_KEYS)) {
  const own = `tr${name}`;
  shortcutOwners.push(own);
  $(`${own}-change`).onclick = () => (recording ? cancelRecording() : startRecording(own));
  $(`${own}-clear`).onclick = () => send(`${own}ClearHotkey`);
}
document.querySelector('[data-page="translate"]').addEventListener("click", () => send("trShow"));
