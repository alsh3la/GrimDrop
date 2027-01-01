// Pairing, then messages from the app. Loaded last.
"use strict";

// MARK: Pairing

function showNextInvite() {
  const inv = invites[0];
  $("pair").classList.toggle("hidden", !inv);
  if (!inv) return;
  $("pair-title").textContent = `Pair with “${inv.name}”?`;
  $("pair-text").textContent = `Check that “${inv.name}” shows the same code, then allow.`;
  $("pair-code").textContent = inv.code;
}
document.querySelectorAll("[data-answer]").forEach((b) =>
  b.addEventListener("click", () => {
    const inv = invites.shift();
    if (inv) send("answer", { id: inv.id, answer: b.dataset.answer });
    showNextInvite();
  })
);

// MARK: Messages

function onMessage(msg) {
  if (!msg) return;
  if (msg.type === "state") render(msg);
  else if (msg.type === "invite") { invites.push(msg); showNextInvite(); }
  else if (msg.type === "boost") renderBoost(msg);
  else if (msg.type === "games") renderLibrary(msg);
  else if (msg.type === "gameError") toast(msg.text);
  else if (msg.type === "gameMax") maxListed(msg);
  else if (msg.type === "gameMaxEnded") maxEnded(msg);
  else if (msg.type === "artFound") artFound(msg);
  else if (msg.type === "gameInfo") gameInfoCame(msg);
  else if (msg.type === "giFound") wrongFound(msg);
  else if (msg.type === "giShot") shotCame(msg);
  else if (msg.type === "wishlist") renderWishlist(msg);
  else if (msg.type === "wlFound") wishesFound(msg);
  else if (msg.type === "artPicked") artPicked(msg);
  else if (msg.type === "artKey") artKeySaved(msg);
  else if (msg.type === "thumb") { thumbs.set(msg.id, msg.src); if (state) { renderTransfers(state.transfers || []); renderHome(state); } }
  else if (msg.type === "stats") renderStats(msg.stats || {});
  else if (msg.type === "maint") renderMaint(msg);
  else if (msg.type === "netblock") { renderNetBlock(msg); drawInternet(); }
  else if (msg.type === "shortcuts") renderShortcuts(msg);
  else if (msg.type === "shortcutSaved") shortcutSaved(msg);
  else if (msg.type === "apps") renderApps(msg);
  else if (msg.type === "categories") renderCategories(msg);
  else if (msg.type === "categorySaved") categorySaved(msg);
  else if (msg.type === "startApps") renderStartApps(msg);
  else if (msg.type === "startIcons") renderStartIcons(msg);
  else if (msg.type === "appNote") toast(msg.text);
  else if (msg.type === "appUpdates") renderAppUpdates(msg);
  else if (msg.type === "internet") renderInternet(msg);
  else if (msg.type === "internetSpeed") renderInternetSpeed(msg);
  else if (msg.type === "convert") renderConvert(msg);
  else if (msg.type === "capture") renderCapture(msg);
  else if (msg.type === "remote") renderRemote(msg);
  else if (msg.type === "translate") renderTranslate(msg);
  else if (msg.type === "translated") trAnswer(msg);
  else if (msg.type === "ask") renderAsk(msg);
  else if (msg.type === "askChat") renderAskChat(msg);
  else if (msg.type === "askDo") askDo(msg);
  else if (msg.type === "askRule") akRuleSaved(msg);
  else if (msg.type === "vault") renderVault(msg);
  else if (msg.type === "vaultList") renderVaultList(msg);
  else if (msg.type === "vaultSaid") vaultSaid(msg);
  else if (msg.type === "vaultPlace") vaultPlace(msg);
  else if (msg.type === "vaultDone") vaultDone(msg);
  else if (msg.type === "vaultFile") renderVaultFile(msg);
  else if (msg.type === "captures") renderCaptures(msg);
  else if (msg.type === "update") renderUpdate(msg);
  else if (msg.type === "spot") renderSpot(msg);
  else if (msg.type === "speaker") renderSpeaker(msg);
  else if (msg.type === "musicbot") renderMusicBot(msg);
  else if (msg.type === "discordmusic") renderDiscordMusic(msg);
  else if (msg.type === "partyTalk") partyTalk(msg);
  else if (msg.type === "partyPicture") partyPicture(msg);
  else if (msg.type === "mbReply") { if (msg.text) mbToast(msg.text); }
  else if (msg.type === "account") { renderAccountSync(msg); drDraw(); }
  else if (msg.type === "accountIn") accountIn(msg);
  else if (msg.type === "accountBusy") requestRefused(msg.text);
  else if (msg.type === "backupPicked") confirmRestore(msg);
  else if (msg.type === "restored") pageRestored(msg.page || {});
  else if (msg.type === "go") goTo(msg.page);
  else if (msg.type === "countdowns") renderCountdowns(msg);
  else if (msg.type === "remoteFiles") renderRemoteFiles(msg);
  else if (msg.type === "remoteFetch") remoteFetched(msg);
  else if (msg.type === "files") renderFiles(msg);
  else if (msg.type === "fileList") renderFileList(msg);
  else if (msg.type === "fileIds") renderFileIds(msg);
  else if (msg.type === "fileFound") renderFileFound(msg);
  else if (msg.type === "fileFolder") renderFileFolder(msg);
  else if (msg.type === "fileTree") renderFileTree(msg);
  else if (msg.type === "filePreview") renderFilePreview(msg);
  else if (msg.type === "fileCount") renderFileCount(msg);
  else if (msg.type === "filePicked") renderFilePicked(msg);
  else if (msg.type === "fileJob") renderFileJob(msg);
  else if (msg.type === "fileJobDone") renderFileJobDone(msg);
  else if (msg.type === "fileClash") renderFileClash(msg);
  else if (msg.type === "fileHistory") renderFileHistory(msg);
  else if (msg.type === "fileBeside") renderFileBeside();
  else if (msg.type === "fileStorage") renderFileStorage(msg);
  else if (msg.type === "fileLook") renderFileLook(msg);
  else if (msg.type === "fileMap") renderFileMap(msg);
  else if (msg.type === "sort") renderSort(msg);
  else if (msg.type === "sortSaved") sortSaved(msg);
  else if (msg.type === "sortPicked") sortPicked(msg);
  else if (msg.type === "sortGo") { goTo("files"); flCloseView("downloads"); }
  else if (msg.type === "fileGo") { goTo("files"); flGo(msg.path); }
  else if (msg.type === "git") renderGit(msg);
  else if (msg.type === "gitFiles") { if (gitOpenFiles.has(msg.path)) { gitOpenFiles.set(msg.path, msg.files || []); if (git) renderGit(git); } }
  else if (msg.type === "mic") renderMic(msg);
  else if (msg.type === "grab") renderGrab(msg);
  else if (msg.type === "displays") renderDisplays(msg);
  else if (msg.type === "awake") renderAwake(msg);
  else if (msg.type === "powerTimer") renderPowerTimer(msg);
  else if (msg.type === "powerTimerOpen") ptOpen();
  else if (msg.type === "awakeApps") {
    const sel = $("awake-app");
    sel.innerHTML = '<option value="">While an app runs…</option>' + (msg.apps || []).map((a) => `<option value="${esc(a)}">${esc(a)}</option>`).join("");
  }
  else if (msg.type === "drag") {
    overlay.classList.toggle("hidden", !msg.on);
    zone.classList.toggle("over", !!msg.on);
    if (!msg.on) dragDepth = 0;
  }
  else if (msg.type === "songs") songsCame(msg);
  else if (msg.type === "lyrics") lyricsCame(msg);
  else if (msg.type === "lyricsFound") lyricsFound(msg);
  else if (msg.type === "drive") renderDrive(msg);
  else if (msg.type === "driveSongs") renderDriveSongs(msg);
  else if (msg.type === "driveSong") renderDriveSong(msg);
  else if (msg.type === "internetWeek" || msg.type === "drives") homeCardCame(msg);
  else if (msg.type === "profile") { profile = msg; if (state) renderAccount(state); }
  drawHomeCards(msg.type);
}

if (wv) {
  wv.addEventListener("message", (e) => onMessage(e.data));
  send("ready");
  watchStats();
}
// Files may have been opened before its script was there.
watchFiles();
