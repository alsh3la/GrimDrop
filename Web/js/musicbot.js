// Music Bot page (MusicBotLink.cs).
"use strict";

// MARK: Music Bot

let mb = null;
function watchMusicBot() {
  const on = !$("page-music").classList.contains("hidden") && !document.hidden;
  send("mbWatch", { on });
}
document.addEventListener("visibilitychange", watchMusicBot);
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", watchMusicBot));

function mbFmt(s) { s = Math.max(0, Math.floor(s || 0)); const m = Math.floor(s / 60); return `${m}:${String(s % 60).padStart(2, "0")}`; }
const mbToast = toast;
let mbLastError = "";
const playIcon = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13l10.5-6.5z" fill="currentColor"/></svg>';
const pauseIcon = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13M16 5.5v13" stroke-width="3.5"/></svg>';

function renderMusicBot(m) {
  mb = m;
  $("mb-setup").classList.toggle("hidden", m.configured && m.cloud);
  $("mb-main").classList.toggle("hidden", !(m.configured && m.cloud));
  $("mb-tabs").classList.toggle("hidden", !(m.configured && m.cloud));
  if (!m.configured) $("mb-setup-text").textContent = m.folder ? `Run setup.bat, then cloud\\deploy.bat, in ${m.folder}`
    : "Fetch the bot's files from GitHub, then run setup.bat and cloud\\deploy.bat in their folder.";
  else if (!m.cloud) $("mb-setup-text").textContent = "Run cloud\\deploy.bat in the bot's folder to put the bot on Cloudflare.";
  $("mb-setup-folder").classList.toggle("hidden", !m.folder);
  document.querySelectorAll("[data-mbfetch]").forEach((b) => { b.disabled = !!m.fetching; b.textContent = m.fetching ? "Fetching…" : "Fetch files"; });
  if (!m.configured || !m.cloud) return;

  const s = m.state || {};
  const on = m.online, starting = m.running && !on;
  $("mb-dot").className = "dot" + (on ? " ok" : starting || m.busy ? " busy" : "");
  $("mb-status").textContent = on ? "On" : m.busy ? "Turning off…" : starting ? "Starting…" : "Off";
  $("nav-bot").classList.toggle("hidden", !on);
  $("mb-start").classList.toggle("hidden", on || m.running);
  $("mb-stop").classList.toggle("hidden", !(on || m.running));
  $("mb-stop").disabled = !!m.busy;
  const c = s.current;
  $("mb-player").classList.toggle("player-off", !on);
  $("mb-now").textContent = c ? c.title : "Nothing playing";
  $("mb-by").textContent = c ? (c.requested_by ? `Asked for by ${c.requested_by}` : "") : on ? "Add a song below, or send /play in Telegram." : "Start the bot to play in the party.";
  $("mb-pos").textContent = c ? mbFmt(s.position) : "";
  $("mb-dur").textContent = c?.duration ? mbFmt(c.duration) : "";
  $("mb-bar").style.width = c && c.duration ? Math.min(100, (s.position / c.duration) * 100) + "%" : "0";
  statusItem("sb-bot", on ? (c ? c.title : "Music bot is on") : "");
  const req = [...new Set((s.requests || []).map((r) => r.from))];
  $("mb-requests").textContent = !on && req.length ? `🎵 ${req.join(", ")} asked to start the bot` : "";
  if (m.error && m.error !== mbLastError) toast(m.error);      // once, not on every refresh
  mbLastError = m.error || "";

  $("mb-pp").innerHTML = s.paused || !c ? playIcon : pauseIcon;
  $("mb-pp").title = s.paused ? "Resume" : "Pause";
  $("mb-pp").dataset.mb = s.paused ? "resume" : "pause";
  $("mb-loop").classList.toggle("on", !!s.loop);
  $("mb-loop").title = s.loop ? "Stop looping this song" : "Loop this song";
  if (!mbVolTimer && document.activeElement !== $("mb-volr") && s.volume != null) {
    $("mb-volr").value = s.volume;
    paintRange($("mb-volr"));
    $("mb-vol").textContent = s.volume;
  }
  $("mb-auto").checked = !!m.auto;
  $("mb-awake").checked = m.awake !== false;
  $("mb-update-card").classList.toggle("hidden", !m.outdated && !m.updating);
  $("mb-update").disabled = !!m.updating;
  $("mb-update").textContent = m.updating ? "Updating…" : "Update";
  renderMbRules(s.rules);
  renderMbLists(s.lists || [], !!s.rules);
  renderMbChecks(m);
  $("mb-tg").textContent = !s.telegram ? "–" : s.telegram.owner ? "On: requests, problems and auto-off reach you privately."
    : "Off. Send /owner and your token (the part after t= in your link) to the bot in a private chat.";
  renderMbDevice(m.dev);
  $("mb-folder").textContent = m.folder || "–";

  const q = s.queue || [];
  $("mb-queue").innerHTML = q.length ? q.map((t, i) => `
    <div class="q-row"><span class="q-num">${i + 1}</span><div class="app-body"><div class="app-name" title="${esc(t.title)}">${esc(t.title)}</div>
    <div class="app-sub">${esc(t.requested_by || "")}</div></div>
    <span class="t-pct">${t.duration ? mbFmt(t.duration) : ""}</span>
    <div class="t-actions"><button class="icon-btn" data-mb="jump ${i + 1}" title="Play it now">${playIcon}</button>
    <button class="icon-btn" data-mb="remove ${i + 1}" title="Remove">${icons.x}</button></div></div>`).join("")
    : `<div class="clip-empty">The queue is empty. Add a song above.</div>`;
  $("mb-queue-label").textContent = q.length ? `Queue, ${q.length} song${q.length > 1 ? "s" : ""}` : "Queue";

  const p = m.profiles || [];
  $("mb-profiles").innerHTML = p.length ? p.map((x) => `
    <div class="row"><div class="row-title">${esc(x.name)}</div><div class="btn-row">
      <button class="btn small" data-mbcopy="${esc(x.link)}" data-label="${esc(x.name)}'s link">Copy link</button>
      <button class="btn small" data-mbprof="relink" data-id="${x.id}" data-name="${esc(x.name)}">New link</button>
      <button class="btn small danger" data-mbprof="delete" data-id="${x.id}" data-name="${esc(x.name)}">Remove</button></div></div>`).join("")
    : `<div class="row"><div class="row-sub">No friends yet. Each friend gets a link that adds songs under their name.</div></div>`;

  const log = $("mb-log"), atEnd = log.scrollTop + log.clientHeight >= log.scrollHeight - 8;
  log.textContent = (m.log || []).length ? m.log.join("\n") : (m.running ? "Starting…" : "Not started from Grim yet.");
  if (atEnd) log.scrollTop = log.scrollHeight;
}

/** Limits and automation, kept by the bot on Cloudflare. */
function renderMbRules(r) {
  document.querySelectorAll("#page-music [data-rule]").forEach((el) => {
    el.disabled = !r;
    if (!r || document.activeElement === el) return;
    const v = r[el.dataset.rule];
    if (el.type === "checkbox") { el.checked = !!v; return; }
    if (![...el.options].some((o) => o.value === String(v))) el.add(new Option(String(v), v));   // set in Telegram to something else
    el.value = String(v);
  });
}
$("page-music").addEventListener("change", (e) => {
  const el = e.target.closest("[data-rule]");
  if (!el) return;
  send("mbRules", { rules: { [el.dataset.rule]: el.type === "checkbox" ? el.checked : Number(el.value) } });
  el.blur();
});

function renderMbLists(lists, ready) {
  $("mb-lsave").disabled = !ready;
  const box = $("mb-lists");
  const html = lists.map((l) => `<div class="q-row"><div class="app-body"><div class="app-name" title="${esc(l.name)}">${esc(l.name)}</div>
      <div class="app-sub">${l.count} song${l.count === 1 ? "" : "s"}</div></div>
      <div class="t-actions"><button class="btn small" data-mblist="load" data-name="${esc(l.name)}">Add to queue</button>
      <button class="icon-btn" data-mblist="dellist" data-name="${esc(l.name)}" title="Delete">${icons.trash}</button></div></div>`).join("")
    || `<div class="clip-empty">No playlists yet. Queue some songs, then save them here.</div>`;
  if (box.dataset.html !== html) { box.innerHTML = html; box.dataset.html = html; }
}
function mbSaveList() {
  const n = $("mb-lname").value.trim(); if (!n) { $("mb-lname").focus(); return; }
  $("mb-lname").value = "";
  send("mbCmd", { text: "save " + n });
}
$("mb-lsave").addEventListener("click", mbSaveList);
$("mb-lname").addEventListener("keydown", (e) => { if (e.key === "Enter") mbSaveList(); });

/** What must be right for the party to hear music. The PC's own checks come from launcher.py when Grim started it. */
function renderMbChecks(m) {
  const h = m.health || {}, on = m.online, started = m.running || on;
  const pc = (key, name) => {
    const x = h[key];
    return started ? [name, x?.state || "unknown", x?.text || "Start the bot from Grim to check"] : [name, "unknown", "Checked when the bot starts"];
  };
  const rows = [
    ["Cloudflare", m.error ? "bad" : m.outdated ? "warn" : "ok", m.error ? m.error : m.outdated ? "Needs an update" : "Answering"],
    ["Player on this PC", on ? h.player?.state || "ok" : m.running ? "warn" : "unknown", on ? h.player?.text || "Connected" : m.running ? "Starting…" : "Off"],
    pc("psapp", "PlayStation App"), pc("mic", "Party microphone"), pc("ytdlp", "yt-dlp (YouTube)"),
    ["PC stays awake", m.awake !== false ? "ok" : "warn", m.awake !== false ? (started ? "Yes" : "When the bot is on") : "Off: music stops if Windows sleeps"],
  ];
  const dot = { ok: "ok", warn: "busy", bad: "bad", unknown: "" };
  $("mb-checks").innerHTML = rows.map(([n, st, t]) => `<div class="check ${st}"><span class="dot ${dot[st] || ""}"></span><b>${n}</b><span>${esc(t)}</span></div>`).join("");
}

$("mb-tabs").addEventListener("click", (e) => { const t = e.target.closest(".tab"); if (t) mbTab(t.dataset.tab); });
function mbTab(tab) {
  $("mb-tabs").querySelectorAll(".tab").forEach((t) => t.classList.toggle("active", t.dataset.tab === tab));
  document.querySelectorAll("#page-music .tab-panel").forEach((p) => p.classList.toggle("hidden", p.dataset.panel !== tab));
}
$("mb-awake").addEventListener("change", (e) => send("mbAwake", { on: e.target.checked }));
$("mb-update").addEventListener("click", () => send("mbUpdate"));
document.querySelectorAll("[data-mbfetch]").forEach((b) => b.addEventListener("click", () => send("mbFetch")));
$("mb-setup-folder").addEventListener("click", () => send("mbFolder"));
$("mb-new-link").addEventListener("click", async () => {
  if (await ask("Make a new owner link?", "Your current panel link stops working at once, on every device where you saved it. Friends' links and Telegram keep working.", "Make new link")) send("mbNewLink");
});

$("mb-start").addEventListener("click", () => send("mbStart"));
$("mb-stop").addEventListener("click", async () => { if (await ask("Turn the music bot off?", "The music stops and the emulator closes too.", "Turn off", true)) send("mbStop"); });
$("mb-auto").addEventListener("change", (e) => send("mbAuto", { on: e.target.checked }));

function renderMbDevice(d) {
  if (!d) return;
  const active = document.activeElement;
  const emu = $("mb-emu"), inst = $("mb-mumu"), dev = $("mb-device"), ip = $("mb-iphone");
  if (active !== emu) emu.value = d.emulator === "mumu" ? "mumu" : "bluestacks";
  const list = (d.instances && d.instances.length) ? d.instances : [0, 1, 2, 3].map((i) => ({ index: i, name: i ? `Instance ${i}` : "Main" }));
  if (!list.some((x) => x.index === d.index)) list.push({ index: d.index, name: `Instance ${d.index}` });
  const html = list.map((x) => `<option value="${x.index}">#${x.index} · ${esc(x.name)}</option>`).join("");
  if (active !== inst && inst.dataset.html !== html) { inst.innerHTML = html; inst.dataset.html = html; }
  if (active !== inst) inst.value = String(d.index);
  if (active !== dev) dev.value = ["auto", "bluestacks", "iphone"].includes(d.device) ? d.device : "auto";
  if (active !== ip) ip.value = d.iphone || "";
  $("mb-mumu-row").classList.toggle("hidden", emu.value !== "mumu");
}
function saveMbDevice() {
  $("mb-mumu-row").classList.toggle("hidden", $("mb-emu").value !== "mumu");
  send("mbDevice", { emulator: $("mb-emu").value, index: parseInt($("mb-mumu").value || "0", 10),
                     device: $("mb-device").value, iphone: $("mb-iphone").value.trim() });
}
["mb-emu", "mb-mumu", "mb-device", "mb-iphone"].forEach((id) => $(id).addEventListener("change", saveMbDevice));
$("mb-open-panel").addEventListener("click", () => send("mbPanel"));
$("mb-copy-panel").addEventListener("click", () => mb?.panel && send("mbCopy", { text: mb.panel, label: "your panel link" }));
$("mb-open-folder").addEventListener("click", () => send("mbFolder"));
let mbVolTimer = 0;
$("mb-volr").addEventListener("input", (e) => {
  $("mb-vol").textContent = e.target.value;
  clearTimeout(mbVolTimer);
  mbVolTimer = setTimeout(() => { mbVolTimer = 0; send("mbCmd", { text: "vol " + e.target.value }); }, 250);
});
$("mb-volr").addEventListener("change", (e) => e.target.blur());
function mbAdd(next) {
  const q = $("mb-q").value.trim(); if (!q) return;
  $("mb-q").value = ""; mbToast("Searching…");
  send("mbCmd", { text: (next ? "playnext " : "play ") + q });
}
$("mb-add").addEventListener("click", () => mbAdd(false));
$("mb-next").addEventListener("click", () => mbAdd(true));
$("mb-q").addEventListener("keydown", (e) => { if (e.key === "Enter") mbAdd(false); });
$("mb-padd").addEventListener("click", () => {
  const n = $("mb-pname").value.trim(); if (!n) return;
  $("mb-pname").value = ""; send("mbProfiles", { action: "add", name: n });
});
$("page-music").addEventListener("click", async (e) => {
  const b = e.target.closest("button"); if (!b) return;
  if (b.dataset.mb) {
    const text = b.dataset.mb;
    if (text === "stop" && !await ask("Stop and clear the queue?", "The song stops and every queued song is removed.", "Stop and clear", true)) return;
    send("mbCmd", { text });
  } else if (b.dataset.mblist) {
    const n = b.dataset.name;
    if (b.dataset.mblist === "dellist" && !await ask(`Delete the playlist “${n}”?`, "Songs already in the queue stay.", "Delete", true)) return;
    send("mbCmd", { text: `${b.dataset.mblist} ${n}` });
  } else if (b.dataset.mbcopy) send("mbCopy", { text: b.dataset.mbcopy, label: b.dataset.label });
  else if (b.dataset.mbprof) {
    const del = b.dataset.mbprof === "delete", name = b.dataset.name;
    if (await (del ? ask(`Remove ${name}?`, "Their link stops working.", "Remove", true) : ask(`Make a new link for ${name}?`, "The old link stops working.", "Make new link"))) send("mbProfiles", { action: b.dataset.mbprof, id: b.dataset.id });
  }
});
