// Microphone, text grab and recording shortcuts.
"use strict";

// MARK: Microphone

let mic = null;
let recording = null;          // "mic" | "grab" while a shortcut is being recorded
let grab = null;

/** KeyboardEvent.code → Windows virtual-key code (what RegisterHotKey wants). */
function virtualKey(code) {
  let m;
  if ((m = /^Key([A-Z])$/.exec(code))) return m[1].charCodeAt(0);
  if ((m = /^Digit(\d)$/.exec(code))) return 0x30 + Number(m[1]);
  if ((m = /^F(\d{1,2})$/.exec(code))) return 0x6f + Number(m[1]);
  if ((m = /^Numpad(\d)$/.exec(code))) return 0x60 + Number(m[1]);
  return {
    Space: 0x20, Pause: 0x13, ScrollLock: 0x91, Insert: 0x2d, Delete: 0x2e, Home: 0x24, End: 0x23, PageUp: 0x21, PageDown: 0x22,
    ArrowLeft: 0x25, ArrowUp: 0x26, ArrowRight: 0x27, ArrowDown: 0x28, Backquote: 0xc0, Minus: 0xbd, Equal: 0xbb,
    BracketLeft: 0xdb, BracketRight: 0xdd, Backslash: 0xdc, Semicolon: 0xba, Quote: 0xde, Comma: 0xbc, Period: 0xbe, Slash: 0xbf,
    NumpadAdd: 0x6b, NumpadSubtract: 0x6d, NumpadMultiply: 0x6a, NumpadDivide: 0x6f, NumpadDecimal: 0x6e,
  }[code] || 0;
}

function keyName(e) {
  const c = e.code;
  if (/^Key[A-Z]$/.test(c)) return c.slice(3);
  if (/^Digit\d$/.test(c)) return c.slice(5);
  if (/^Numpad\d$/.test(c)) return "Num " + c.slice(6);
  return { Space: "Space", Backquote: "`", Minus: "-", Equal: "=", BracketLeft: "[", BracketRight: "]", Backslash: "\\",
    Semicolon: ";", Quote: "'", Comma: ",", Period: ".", Slash: "/", ScrollLock: "Scroll Lock", PageUp: "Page Up",
    PageDown: "Page Down", ArrowLeft: "Left", ArrowUp: "Up", ArrowRight: "Right", ArrowDown: "Down" }[c] || c.replace(/^Numpad/, "Num ");
}

function stopRecording() {
  const target = recording;
  recording = null;
  if (!target) return;
  $(`${target}-hotkey`).classList.remove("recording");
  $(`${target}-change`).textContent = "Change";
  if (mic) renderMic(mic);
  if (grab) renderGrab(grab);
  if (spot) renderSpot(spot);
  if (cp) renderCapture(cp);
  if (tr) renderTranslate(tr);
  if (ak) renderAsk(ak);
}

const shortcutOwners = ["mic", "grab", "spot"];

function startRecording(target) {
  if (recording) { send(`${recording}Recording`, { on: false }); stopRecording(); return; }
  recording = target;
  shortcutOwners.forEach((o) => send(`${o}Recording`, { on: true }));
  $(`${target}-hotkey`).textContent = "Press keys…";
  $(`${target}-hotkey`).classList.add("recording");
  $(`${target}-hotkey`).classList.remove("none");
  $(`${target}-change`).textContent = "Cancel";
  $(`${target}-hotkey-sub`).textContent = "Press the shortcut now. Esc cancels.";
}

function cancelRecording() {
  shortcutOwners.forEach((o) => send(`${o}Recording`, { on: false }));
  stopRecording();
}

window.addEventListener("keydown", (e) => {
  if (!recording) return;
  e.preventDefault();
  e.stopPropagation();
  if (e.key === "Escape") { cancelRecording(); return; }
  if (["Control", "Alt", "Shift", "Meta"].includes(e.key)) return;     // wait for the main key
  const vk = virtualKey(e.code);
  const mods = (e.altKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.shiftKey ? 4 : 0) | (e.metaKey ? 8 : 0);
  const standalone = /^F\d|^Pause$|^ScrollLock$|^Insert$|^Numpad/.test(e.code);
  if (!vk || (!mods && !standalone)) {
    $(`${recording}-hotkey-sub`).textContent = "Use Ctrl, Alt, Shift or Win with a key — or an F key, Pause, Scroll Lock or a number-pad key on its own.";
    return;
  }
  const label = [e.ctrlKey && "Ctrl", e.altKey && "Alt", e.shiftKey && "Shift", e.metaKey && "Win", keyName(e)].filter(Boolean).join(" + ");
  const target = recording;
  send(`${target}Hotkey`, { mods, vk, label });
  // The other shortcut was paused for recording; turn it back on.
  shortcutOwners.filter((o) => o !== target).forEach((o) => send(`${o}Recording`, { on: false }));
  stopRecording();
}, true);

function renderMic(m) {
  mic = m;
  $("mic-state").textContent = m.count === 0 ? "No microphone found" : m.muted ? "Microphone is muted" : "Microphone is on";
  const t = $("mic-toggle");
  t.textContent = m.muted ? "Unmute" : "Mute";
  t.classList.toggle("mic-muted", !!m.muted);
  t.disabled = m.count === 0;
  if (!recording) {
    $("mic-hotkey").textContent = m.hotkey || "None";
    $("mic-hotkey").classList.toggle("none", !m.hotkey);
    $("mic-hotkey-sub").textContent = m.error || "Works everywhere, even in games. Click Change, then press the keys you want.";
  }
  $("mic-clear").classList.toggle("hidden", !m.hotkey);
  document.querySelectorAll(".switch[data-mic]").forEach((sw) => (sw.checked = !!m[sw.dataset.mic]));
  if (document.activeElement !== $("mic-position")) $("mic-position").value = m.badgePosition || "top";
  $("q-mic-label").textContent = m.muted ? "Unmute mic" : "Mute mic";
  statusItem("sb-mic", m.count === 0 ? "" : m.muted ? "Mic muted" : "Mic on", !!m.muted);
  $("q-mic").classList.toggle("muted", !!m.muted);
}

$("mic-toggle").onclick = () => send("micToggle");
$("q-mic").onclick = () => send("micToggle");
$("mic-clear").onclick = () => send("micClearHotkey");
$("mic-change").onclick = () => (recording ? cancelRecording() : startRecording("mic"));

// MARK: Text grab

function renderGrab(g) {
  grab = g;
  if (recording !== "grab") {
    $("grab-hotkey").textContent = g.hotkey || "None";
    $("grab-hotkey").classList.toggle("none", !g.hotkey);
    $("grab-hotkey-sub").textContent = g.error || "Works everywhere. Click Change, then press the keys you want.";
  }
  $("grab-clear-hotkey").classList.toggle("hidden", !g.hotkey);
  $("grab-hotkey-label").textContent = g.hotkey || "No shortcut";
  $("grab-langs").textContent = (g.languages || []).length
    ? g.languages.join(", ") + (g.hasArabic ? "" : " — add Arabic to read Arabic text.")
    : "No OCR language installed in Windows.";
  $("grab-arabic").classList.toggle("hidden", !!g.hasArabic);
  $("grab-status").classList.toggle("hidden", !g.status);
  $("grab-status-text").textContent = g.status || "";
  const items = g.history || [];
  $("grabs-head").classList.toggle("hidden", items.length === 0);
  $("grabs").innerHTML = items
    .map((h) => {
      const rtl = /[\u0600-\u06FF]/.test(h.text || "");
      return `<div class="grab-row" data-id="${esc(h.id)}">
        <img alt="" src="${esc(h.thumb)}">
        <div class="clip-body">
          <div class="grab-text${h.text ? "" : " empty"}"${rtl ? ' dir="rtl"' : ""}>${h.text ? esc(h.text) : "No text found"}</div>
          <div class="clip-meta">${esc(h.time)}${h.text ? " · " + esc(h.language) : ""}</div>
        </div>
        <div class="clip-actions">
          ${h.text ? `<button class="icon-btn" data-act="grabCopy" title="Copy text">${icons.copy}</button>` : ""}
          <button class="icon-btn" data-act="grabCopyImage" title="Copy picture">${icons.image}</button>
          <button class="icon-btn" data-act="grabSave" title="Save picture to Pictures\\Grim">${icons.down}</button>
          <button class="icon-btn" data-act="grabDelete" title="Delete">${icons.trash}</button>
        </div>
      </div>`;
    })
    .join("");
}

$("grab-now").onclick = () => send("grabNow");
$("grab-to-shortcuts").onclick = () => { goTo("settings"); openTab("shortcuts"); };
$("grab-change").onclick = () => (recording ? cancelRecording() : startRecording("grab"));
$("grab-clear-hotkey").onclick = () => send("grabClearHotkey");
$("grab-arabic").onclick = () => send("grabArabic");
$("grabs-clear").onclick = () => send("grabClear");
$("grabs").addEventListener("click", (e) => {
  const el = e.target.closest("[data-act]");
  const row = e.target.closest(".grab-row");
  if (!el || !row) return;
  send(el.dataset.act, { id: row.dataset.id });
  if (el.dataset.act === "grabCopy") { el.innerHTML = icons.check; setTimeout(() => (el.innerHTML = icons.copy), 1000); }
});
document.querySelectorAll(".switch[data-mic]").forEach((sw) =>
  sw.addEventListener("change", () => send("micSet", { key: sw.dataset.mic, value: sw.checked }))
);
$("mic-position").addEventListener("change", (e) => send("micSet", { key: "badgePosition", value: e.target.value }));
