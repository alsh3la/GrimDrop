// The PlayStation party on the Music page: the bot, friends and setup (MusicBotLink.cs). Its song and queue are drawn by js/music.js.
"use strict";

// MARK: State

let mb = null;
let mbWatched = null;
/** Grim asks the bot for news often only while someone can see it. */
function watchMusicBot() {
  const on = !document.hidden && (!$("page-music").classList.contains("hidden") || (onHome() && mu.place === "party"));
  if (on !== mbWatched) send("mbWatch", { on: (mbWatched = on) });
}
document.addEventListener("visibilitychange", watchMusicBot);

function mbFmt(s) { s = Math.max(0, Math.floor(s || 0)); const m = Math.floor(s / 60); return `${m}:${String(s % 60).padStart(2, "0")}`; }
const mbToast = toast;
let mbLastError = "";
const playIcon = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13l10.5-6.5z" fill="currentColor"/></svg>';
const pauseIcon = '<svg viewBox="0 0 24 24"><path d="M8 5.5v13M16 5.5v13" stroke-width="3.5"/></svg>';

function renderMusicBot(m) {
  mb = m;
  mb.got = Date.now();
  if (!m.configured) $("mb-setup-text").textContent = m.folder ? `Run setup.bat, then cloud\\deploy.bat, in ${m.folder}`
    : "Fetch the bot's files from GitHub, then run setup.bat and cloud\\deploy.bat in their folder.";
  else if (!m.cloud) $("mb-setup-text").textContent = "Run cloud\\deploy.bat in the bot's folder to put the bot on Cloudflare.";
  $("mb-setup-folder").classList.toggle("hidden", !m.folder);
  document.querySelectorAll("[data-mbfetch]").forEach((b) => { b.disabled = !!m.fetching; b.textContent = m.fetching ? "Fetching…" : "Fetch files"; });
  if (!m.configured || !m.cloud) { musicCame("party"); return; }

  const s = m.state || {};
  const on = m.online;
  muDot();
  statusItem("sb-bot", on ? s.current?.title || "Music bot is on" : "");
  if (m.error && m.error !== mbLastError) toast(m.error);      // once, not on every refresh
  mbLastError = m.error || "";

  $("mb-auto").checked = !!m.auto;
  $("mb-awake").checked = m.awake !== false;
  $("mb-update").disabled = !!m.updating;
  $("mb-update").textContent = m.updating ? "Updating…" : "Update";
  renderMbRules(s.rules);
  renderAuto(s.auto);
  renderMbChecks(m);
  $("mb-tg").textContent = !s.telegram ? "–" : s.telegram.owner ? "On: requests, problems and auto-off reach you privately."
    : "Off. Send /owner and your token (the part after t= in your link) to the bot in a private chat.";
  renderMbDevice(m.dev);
  renderParty(m);
  $("mb-folder").textContent = m.folder || "–";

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
  musicCame("party");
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

/** The owner's playlist that plays by itself, kept by the bot on Cloudflare (/autoplay). */
function renderAuto(a) {
  const old = !a, none = !a?.count;
  $("ap-link").disabled = $("ap-save").disabled = old;
  $("ap-on").disabled = $("ap-shuffle").disabled = old || none;
  $("ap-on").checked = !!a?.on;
  $("ap-shuffle").checked = a?.shuffle !== false;
  const link = $("ap-link");
  if (document.activeElement !== link && link.dataset.was !== (a?.url || "")) link.value = link.dataset.was = a?.url || "";
  $("ap-sub").textContent = old ? "Fetch the bot's files and update the bot on Cloudflare first." : none ? "Starts when people are in the party and nothing else plays."
    : `${a.count} ${a.count === 1 ? "song" : "songs"}. A requested song always comes first.`;
}
function saveAuto() { const v = $("ap-link").value.trim(); if (v) { toast("Reading the playlist…"); send("mbCmd", { text: `autoplay ${v}` }); } }
$("ap-save").addEventListener("click", saveAuto);
$("ap-link").addEventListener("keydown", (e) => { if (e.key === "Enter") saveAuto(); });
$("ap-on").addEventListener("change", (e) => send("mbCmd", { text: `autoplay ${e.target.checked ? "on" : "off"}` }));
$("ap-shuffle").addEventListener("change", (e) => send("mbCmd", { text: `autoplay ${e.target.checked ? "shuffle" : "order"}` }));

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
    pc("psapp", m.dev?.emulator === "none" ? "PlayStation party" : "PlayStation App"), pc("mic", "Party microphone"), pc("ytdlp", "yt-dlp (YouTube)"),
    ["PC stays awake", m.awake !== false ? "ok" : "warn", m.awake !== false ? (started ? "Yes" : "When the bot is on") : "Off: music stops if Windows sleeps"],
  ];
  const dot = { ok: "ok", warn: "busy", bad: "bad", unknown: "" }, wrong = rows.filter((r) => r[1] === "bad" || r[1] === "warn").length;
  $("mu-checks-note").textContent = wrong ? `${wrong} to look at` : started ? "All good" : "";
  $("mb-checks").innerHTML = rows.map(([n, st, t]) => `<div class="check ${st}"><span class="dot ${dot[st] || ""}"></span><b>${n}</b><span>${esc(t)}</span></div>`).join("");
}

$("mb-awake").addEventListener("change", (e) => send("mbAwake", { on: e.target.checked }));
$("mb-update").addEventListener("click", () => send("mbUpdate"));
document.querySelectorAll("[data-mbfetch]").forEach((b) => b.addEventListener("click", () => send("mbFetch")));
$("mb-setup-folder").addEventListener("click", () => send("mbFolder"));
$("mb-new-link").addEventListener("click", async () => {
  if (await ask("Make a new owner link?", "Your current panel link stops working at once, on every device where you saved it. Friends' links and Telegram keep working.", "Make new link")) send("mbNewLink");
});

$("mb-auto").addEventListener("change", (e) => send("mbAuto", { on: e.target.checked }));

function renderMbDevice(d) {
  if (!d) return;
  const active = document.activeElement;
  const emu = $("mb-emu"), inst = $("mb-mumu"), dev = $("mb-device"), ip = $("mb-iphone");
  if (active !== emu) emu.value = ["mumu", "none"].includes(d.emulator) ? d.emulator : "bluestacks";
  const list = (d.instances && d.instances.length) ? d.instances : [0, 1, 2, 3].map((i) => ({ index: i, name: i ? `Instance ${i}` : "Main" }));
  if (!list.some((x) => x.index === d.index)) list.push({ index: d.index, name: `Instance ${d.index}` });
  const html = list.map((x) => `<option value="${x.index}">#${x.index} · ${esc(x.name)}</option>`).join("");
  if (active !== inst && inst.dataset.html !== html) { inst.innerHTML = html; inst.dataset.html = html; }
  if (active !== inst) inst.value = String(d.index);
  if (active !== dev) dev.value = ["auto", "bluestacks", "iphone"].includes(d.device) ? d.device : "auto";
  if (active !== ip) ip.value = d.iphone || "";
  $("mb-mumu-row").classList.toggle("hidden", emu.value !== "mumu");
}

/** Grim in the party by itself, without an emulator (Party\PartyBot.cs). */
function renderParty(m) {
  const p = m.party, on = m.dev?.emulator === "none" && p;
  $("py-card").classList.toggle("hidden", !on);
  document.querySelectorAll("[data-py]").forEach((el) => el.classList.toggle("hidden", !on));
  if (!on) return;
  const inside = p.state === "in" || p.state === "joining";
  $("py-title").textContent = !p.signedIn ? "Sign in to the bot's PlayStation account" : p.state === "off" ? "Ready" : p.text;
  $("py-sub").textContent = !p.signedIn ? "Use a spare account. A new one has to sign in on a real PlayStation once first."
    : p.state === "off" ? `Turn the bot on, then invite ${p.name || "its account"} to your party.` : p.state === "in" ? "Songs come from Telegram, the panel and Grim." : "";
  $("py-in").classList.toggle("hidden", p.signedIn);
  $("py-leave").classList.toggle("hidden", !inside);
  $("py-rooms").innerHTML = inside ? "" : (p.rooms || []).map((r) => `<div class="row"><div><div class="row-title">${esc(r.title)}</div><div class="row-sub">${esc(r.members)}</div></div>
    <button class="btn small" data-pyjoin="${esc(r.id)}">Join</button></div>`).join("");
  $("py-auto").checked = !!p.auto;
  $("py-wake").checked = !!p.wake;
  if (document.activeElement !== $("py-follow")) $("py-follow").value = p.follow || "";
  $("py-name").textContent = p.signedIn ? p.name || "Signed in" : "Not signed in";
  $("py-out").classList.toggle("hidden", !p.signedIn);
}
$("py-in").addEventListener("click", async () => {
  if (await ask("Sign in with a spare account?", "Grim talks to PlayStation the way the PlayStation App does. Sony doesn't allow that and can suspend or ban the account, so never use your main one. You type the password on Sony's own page.", "Open Sony's page")) send("pySignIn");
});
$("py-out").addEventListener("click", async () => { if (await ask("Sign out of the bot's account?", "The bot leaves the party. You can sign in again at any time.", "Sign out", true)) send("pySignOut"); });
$("py-leave").addEventListener("click", () => send("pyLeave"));
$("py-auto").addEventListener("change", (e) => send("pyAuto", { on: e.target.checked }));
$("py-wake").addEventListener("change", (e) => send("pyWake", { on: e.target.checked }));
$("py-follow").addEventListener("change", (e) => send("pyFollow", { name: e.target.value.trim() }));
$("py-rooms").addEventListener("click", (e) => { const b = e.target.closest("[data-pyjoin]"); if (b) send("pyJoin", { id: b.dataset.pyjoin }); });

function saveMbDevice() {
  $("mb-mumu-row").classList.toggle("hidden", $("mb-emu").value !== "mumu");
  send("mbDevice", { emulator: $("mb-emu").value, index: parseInt($("mb-mumu").value || "0", 10),
                     device: $("mb-device").value, iphone: $("mb-iphone").value.trim() });
}
["mb-emu", "mb-mumu", "mb-device", "mb-iphone"].forEach((id) => $(id).addEventListener("change", saveMbDevice));
$("mb-open-panel").addEventListener("click", () => send("mbPanel"));
$("mb-copy-panel").addEventListener("click", () => mb?.panel && send("mbCopy", { text: mb.panel, label: "your panel link" }));
$("mb-open-folder").addEventListener("click", () => send("mbFolder"));
$("mb-padd").addEventListener("click", () => {
  const n = $("mb-pname").value.trim(); if (!n) return;
  $("mb-pname").value = ""; send("mbProfiles", { action: "add", name: n });
});
$("page-music").addEventListener("click", async (e) => {
  const b = e.target.closest("button"); if (!b) return;
  if (b.dataset.mbcopy) send("mbCopy", { text: b.dataset.mbcopy, label: b.dataset.label });
  else if (b.dataset.mbprof) {
    const del = b.dataset.mbprof === "delete", name = b.dataset.name;
    if (await (del ? ask(`Remove ${name}?`, "Their link stops working.", "Remove", true) : ask(`Make a new link for ${name}?`, "The old link stops working.", "Make new link"))) send("mbProfiles", { action: b.dataset.mbprof, id: b.dataset.id });
  }
});
