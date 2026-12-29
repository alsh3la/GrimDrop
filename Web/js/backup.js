// Settings › Backup: Grim's setup in one file (SetupBackup.cs).
"use strict";

/** What the page itself remembers (theme, accent, sidebar…); it goes in the backup too. */
function pageMemory() {
  try { return Object.fromEntries(Object.entries(localStorage)); } catch { return {}; }
}
const backUp = () => send("bkSave", { page: pageMemory() });
$("bk-save").onclick = backUp;
$("bk-pick").onclick = () => send("bkPick");

async function confirmRestore(m) {
  const from = [m.pc && `from ${m.pc}`, m.made && `made on ${m.made}`].filter(Boolean).join(", ");
  const text = `${from ? `This backup is ${from}. ` : ""}It replaces your settings here, and Grim restarts. Countdowns you added since stay. `
    + "Your setup from now is kept as before-restore.grimbackup in Grim's data folder (%LOCALAPPDATA%\\Grim).";
  if (await ask("Restore this setup?", text, "Restore and restart")) send("bkRestore", { page: pageMemory() });
}

/** The first load after a restore: remember the page's part, then load again with it. */
function pageRestored(page) {
  try {
    for (const [key, value] of Object.entries(page)) localStorage.setItem(key, value);
    sessionStorage.setItem("restored", "1");
  } catch {}
  location.reload();
}
try {
  if (sessionStorage.getItem("restored")) { sessionStorage.removeItem("restored"); toast("Your setup is restored."); }
} catch {}
