// The account view: the picture, one sign-in, and the setup follows to every PC (WebBridge.Account.cs).
"use strict";

$("account").onclick = () => { $("acc").classList.remove("hidden"); $("acc-close").focus(); };
function accountViewClose() { $("acc").classList.add("hidden"); $("account").focus(); }
$("acc-close").onclick = accountViewClose;
$("acc").addEventListener("mousedown", (e) => { if (e.target.id === "acc") accountViewClose(); });
$("acc-picture").onclick = () => send("profilePick");
$("acc-windows").onclick = () => send("profileReset");

let account = null, accountTold = "", accountAsk = false;

function renderAccountSync(m) {
  account = m;
  if (state) renderAccount(state);
  if (!$("welcome").classList.contains("hidden") && welcomeStep === 0) renderWelcome();
  $("acc-title").textContent = m.signedIn ? `Signed in as ${m.name}` : "Sync your setup";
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
  if (accountAsk) {
    accountAsk = false;
    if ($("acc-saved").classList.contains("hidden")) loadOnline(); else accountLater = loadOnline;
  }
  else toast("Your setup changed on another PC. Click your name at the bottom left.");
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

const ACCOUNT_FORMS = {
  in: { cmd: "accSignIn", title: "Sign in", action: "Sign in", pass: "Password" },
  create: { cmd: "accCreate", title: "Create your account", action: "Create account", pass: "Password (10 characters or more)", code: "Setup code (deploy.bat showed it)" },
  recover: { cmd: "accRecover", title: "Choose a new password", action: "Change password", pass: "New password (10 characters or more)", code: "Recovery code" },
};
let accountForm = ACCOUNT_FORMS.in;
function accountOpen(form = "in") {
  const f = accountForm = ACCOUNT_FORMS[form];
  $("acc-head").textContent = f.title;
  $("acc-pass-label").textContent = f.pass;
  $("acc-code-label").textContent = f.code || "";
  $("acc-more").classList.toggle("hidden", !f.code);
  $("acc-forgot").classList.toggle("hidden", form !== "in");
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
function accountBusy(on) { $("acc-yes").disabled = on; $("acc-yes").textContent = on ? "One moment…" : accountForm.action; }
let accountLater = null;       // what waits until the recovery code is saved
function accountIn(m) {
  accountBusy(false);
  if (m.recovery) {
    $("acc-recovery").textContent = m.recovery;
    $("acc-saved").classList.remove("hidden");
    $("acc-copy").focus();
  }
  if (m.problem) {
    accountAsk = false;
    // The account or the new password is there; only signing in is left.
    if (m.recovery) accountOpen();
    accountWrong(m.problem);
    if (!m.recovery) $("acc-pass").focus();
    return;
  }
  accountClose();
  toast("You're signed in.");
}
$("acc-copy").onclick = async () => {
  try { await navigator.clipboard.writeText($("acc-recovery").textContent); toast("Copied. Paste it somewhere safe."); }
  catch { getSelection().selectAllChildren($("acc-recovery")); toast("Press Ctrl+C to copy it."); }
};
$("acc-kept").onclick = () => {
  $("acc-saved").classList.add("hidden");
  $("acc-recovery").textContent = "";
  accountLater?.();
  accountLater = null;
};
$("acc-form").addEventListener("submit", (e) => {
  e.preventDefault();
  if ($("acc-yes").disabled) return;
  if (accountForm.code && $("acc-pass").value !== $("acc-pass2").value) { accountWrong("The two passwords aren't the same."); return; }
  accountWrong("");
  accountBusy(true);
  accountAsk = true;
  send(accountForm.cmd, { address: $("acc-address").value, name: $("acc-name").value, password: $("acc-pass").value, ...(accountForm.code ? { code: $("acc-code").value } : {}) });
});
$("acc-forgot").onclick = () => accountOpen("recover");
$("acc-no").onclick = accountClose;
window.addEventListener("keydown", (e) => {
  const open = (id) => !$(id).classList.contains("hidden");
  if (e.key !== "Escape" || open("acc-saved") || open("ask")) return;
  if (open("acc-dialog")) accountClose(); else if (open("acc")) accountViewClose(); else return;
  e.preventDefault();
  e.stopPropagation();
});
$("acc-in").onclick = () => accountOpen();
$("acc-new").onclick = () => accountOpen("create");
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
