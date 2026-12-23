// Discord Bot page (DiscordMusic.cs).
"use strict";

let dm = null;

function renderDiscordMusic(m) {
  dm = m;
  $("dm-setup").classList.toggle("hidden", m.token);
  $("dm-main").classList.toggle("hidden", !m.token);
  $("dm-more").classList.toggle("hidden", !m.token);
  $("nav-discord").classList.toggle("hidden", m.phase !== "on");

  const songs = m.state?.playing || [], on = m.phase === "on";
  $("dm-dot").className = "dot" + (on ? " ok" : m.failed ? " bad" : m.on ? " busy" : "");
  $("dm-status").textContent = { on: "On", setup: "Setting up…", starting: "Starting…", waiting: "Trying again soon" }[m.phase] || "Off";
  $("dm-title").textContent = songs.length ? songs[0].title : on ? "Waiting for a song" : m.on ? "Almost there" : "The bot is off";
  $("dm-title").dir = "auto";
  const bits = !on ? [m.detail || (m.on ? "" : "Turn it on and it starts with Grim from now on.")] : [
    songs.length && [songs[0].server, songs[0].paused && "paused", songs[0].queue && `${songs[0].queue} more in the queue`].filter(Boolean).join(", "),
    songs.length > 1 && `playing in ${songs.length} servers`,
    m.state?.name, m.memory && `${Math.round(m.memory / 2 ** 20)} MB of memory`];
  $("dm-sub").textContent = bits.filter(Boolean).join(" · ");
  const b = $("dm-on");
  b.textContent = m.on ? "Turn off" : "Turn on";
  b.className = "btn " + (m.on ? "danger" : "primary");
  $("dm-awake").checked = !!m.awake;
  const live = m.state?.helper;
  $("dm-helper-sub").textContent = !m.helper ? "In Discord: /menu › ⚙️ › 🎵 Grim-Music. Copy the link and paste it here. Then ▶️ on a saved playlist plays it here."
    : live ? "Connected: ▶️ on a saved playlist plays it here." : on ? "Linked, connecting…" : "Linked. Connects when the bot is on.";
  $("dm-helper-off").classList.toggle("hidden", !m.helper);

  const log = $("dm-log"), atEnd = log.scrollTop + log.clientHeight >= log.scrollHeight - 8;
  log.textContent = (m.log || []).join("\n") || "Nothing yet.";
  if (atEnd) log.scrollTop = log.scrollHeight;
}

document.querySelector('[data-page="discord"]').addEventListener("click", () => send("dmShow"));
$("dm-on").addEventListener("click", () => send("dmOn", { on: !dm?.on }));
$("dm-awake").addEventListener("change", (e) => send("dmAwake", { on: e.target.checked }));
$("dm-import").addEventListener("click", () => send("dmImport"));
$("dm-forget").addEventListener("click", async () => {
  if (await ask("Remove the token?", "The bot turns off. Its playlists stay on this PC.", "Remove", true)) send("dmForget");
});
function dmSave() {
  const box = $("dm-token"), token = box.value.trim();
  if (!token) { box.focus(); return; }
  box.value = "";
  if (wv) send("dmToken", { token }); else send("dmToken");          // in a browser, send() writes to the console
}
$("dm-save").addEventListener("click", dmSave);
function dmHelper() {
  const box = $("dm-helper"), link = box.value.trim();
  if (!link) { box.focus(); return; }
  box.value = "";
  if (wv) send("dmHelper", { link }); else send("dmHelper");
}
$("dm-helper-save").addEventListener("click", dmHelper);
$("dm-helper").addEventListener("keydown", (e) => { if (e.key === "Enter") dmHelper(); });
$("dm-helper-off").addEventListener("click", async () => {
  if (await ask("Unlink the playlist helper?", "▶️ in the helper stops playing here.", "Unlink", true)) send("dmHelper", { link: "" });
});
$("dm-token").addEventListener("keydown", (e) => { if (e.key === "Enter") dmSave(); });
