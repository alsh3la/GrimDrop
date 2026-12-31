// Discord on the Music page: the bot that runs inside Grim, and its setup (DiscordMusic.cs). Its song and queue are drawn by js/music.js.
"use strict";

let dm = null;

function renderDiscordMusic(m) {
  dm = m;
  const on = m.phase === "on";
  muDot();
  $("dm-awake").checked = !!m.awake;
  const live = m.state?.helper;
  $("dm-helper-sub").textContent = !m.helper ? "In Discord: /menu › ⚙️ › 🎵 Grim-Music. Copy the link and paste it here. Then ▶️ on a saved playlist plays it here."
    : live ? "Connected: ▶️ on a saved playlist plays it here." : on ? "Linked, connecting…" : "Linked. Connects when the bot is on.";
  $("dm-helper-off").classList.toggle("hidden", !m.helper);

  const log = $("dm-log"), atEnd = log.scrollTop + log.clientHeight >= log.scrollHeight - 8;
  log.textContent = (m.log || []).join("\n") || "Nothing yet.";
  if (atEnd) log.scrollTop = log.scrollHeight;
  musicCame("discord");
}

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
