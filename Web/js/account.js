// Settings › Account: one sign-in, and the setup follows to every PC (WebBridge.Account.cs).
"use strict";

let account = null, accountTold = "", accountAsk = false;

function renderAccountSync(m) {
  account = m;
  if (!$("welcome").classList.contains("hidden") && welcomeStep === 0) renderWelcome();
  $("acc-title").textContent = m.signedIn ? `Signed in as ${m.name}` : "Your account";
  $("acc-sub").textContent = m.signedIn ? `Your setup follows to every PC where you sign in. ${(m.address || "").replace("https://", "")}`
    : "One login for your apps, on your own Cloudflare. Your setup is saved there, and a new PC gets it when you sign in.";
  $("acc-in").classList.toggle("hidden", m.signedIn);
  $("acc-new").classList.toggle("hidden", m.signedIn);
  $("acc-out").classList.toggle("hidden", !m.signedIn);
  $("acc-status").textContent = m.problem && m.signedIn ? "" : m.busy ? "Syncing…" : m.offer ? "Waiting for your choice above." : m.at ? `Last synced ${m.at}.` : "Not synced yet.";
  $("acc-sync").disabled = m.busy;
  for (const id of ["acc-sync-row", "acc-delete-row"]) $(id).classList.toggle("hidden", !m.signedIn);
  $("acc-problem").textContent = m.problem ? `⚠ ${m.problem}` : "";
  $("acc-problem").classList.toggle("hidden", !m.problem);

  const o = m.signedIn ? m.offer : null;
  $("acc-offer").classList.toggle("hidden", !o);
  if (!o) return;
  $("acc-offer-title").textContent = { first: "You already have a setup online", newer: "Your setup changed on another PC", both: "Your setup changed on both PCs" }[o.why];
  $("acc-offer-sub").textContent = `${o.pc ? `From ${o.pc}, ` : ""}${o.made}. Loading it restarts Grim. `
    + (o.why === "newer" ? "Until then, this PC doesn't sync." : "Choose which one to keep. Until then, this PC doesn't sync.");
  $("acc-load").disabled = $("acc-keep").disabled = m.busy;
  if (o.putOff || accountTold === o.revision) return;
  accountTold = o.revision;
  if (accountAsk) { accountAsk = false; loadOnline(); }
  else toast("Your setup changed on another PC. See Settings › General › Account.");
}

async function loadOnline() {
  const o = account?.offer;
  if (!o) return;
  const yes = await ask("Load your setup on this PC?", `It's from ${o.pc ? `${o.pc}, ` : ""}${o.made}. It replaces the settings here, and Grim restarts. `
    + "This PC's settings from now are kept as before-restore.grimbackup in Grim's data folder (%LOCALAPPDATA%\\Grim).", "Load and restart");
  if (!yes) { send("accNotNow"); return; }
  if (!$("welcome").classList.contains("hidden")) closeWelcome();
  send("accLoad");
}

let accountNew = false;
function accountOpen(create) {
  accountNew = create;
  $("acc-head").textContent = create ? "Create your account" : "Sign in";
  $("acc-yes").textContent = create ? "Create account" : "Sign in";
  $("acc-more").classList.toggle("hidden", !create);
  $("acc-pass").value = $("acc-pass2").value = $("acc-code").value = "";
  accountWrong("");
  accountBusy(false);
  $("acc-dialog").classList.remove("hidden");
  ($("acc-address").value ? $("acc-name").value ? $("acc-pass") : $("acc-name") : $("acc-address")).focus();
}
function accountClose() {
  $("acc-dialog").classList.add("hidden");
  $("acc-pass").value = $("acc-pass2").value = $("acc-code").value = "";
}
function accountWrong(text) { $("acc-wrong").textContent = text; $("acc-wrong").classList.toggle("hidden", !text); }
function accountBusy(on) { $("acc-yes").disabled = on; if (on) $("acc-yes").textContent = "Signing in…"; else $("acc-yes").textContent = accountNew ? "Create account" : "Sign in"; }
function accountIn(m) {
  accountBusy(false);
  if (m.problem) { accountAsk = false; accountWrong(m.problem); $("acc-pass").focus(); return; }
  accountClose();
  toast("You're signed in.");
}
$("acc-form").addEventListener("submit", (e) => {
  e.preventDefault();
  if ($("acc-yes").disabled) return;
  if (accountNew && $("acc-pass").value !== $("acc-pass2").value) { accountWrong("The two passwords aren't the same."); return; }
  accountWrong("");
  accountBusy(true);
  accountAsk = true;
  send(accountNew ? "accCreate" : "accSignIn", { address: $("acc-address").value, name: $("acc-name").value, password: $("acc-pass").value, ...(accountNew ? { code: $("acc-code").value } : {}) });
});
$("acc-no").onclick = accountClose;
window.addEventListener("keydown", (e) => { if (e.key === "Escape" && !$("acc-dialog").classList.contains("hidden")) { e.preventDefault(); e.stopPropagation(); accountClose(); } });
$("acc-in").onclick = () => accountOpen(false);
$("acc-new").onclick = () => accountOpen(true);
$("acc-sync").onclick = () => send("accSync");
$("acc-load").onclick = loadOnline;
$("acc-keep").onclick = async () => {
  if (await ask("Keep this PC's setup?", "It replaces the one online, and your other PCs are offered it.", "Keep this PC's")) send("accKeep");
};
$("acc-out").onclick = async () => {
  if (await ask("Sign out?", "Your settings stay on this PC and online, but changes here are no longer synced.", "Sign out")) send("accSignOut");
};
$("acc-delete").onclick = async () => {
  if (await ask("Delete the online copy?", "Your setup is deleted from your account, and Grim signs out here. The settings on this PC stay. Sign out on your other PCs too, or they save it again.", "Delete", true)) send("accDelete");
};
