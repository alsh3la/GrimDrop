// The account view: the picture, one sign-in, and the setup follows to every PC (WebBridge.Account.cs).
"use strict";

$("account").onclick = () => { $("acc").classList.remove("hidden"); $("acc-close").focus(); if (account?.signedIn) send("accLook"); };
function accountViewClose() { nameEdit(false); $("acc").classList.add("hidden"); $("account").focus(); }
$("acc-close").onclick = accountViewClose;
$("acc").addEventListener("mousedown", (e) => { if (e.target.id === "acc") accountViewClose(); });
$("acc-picture").onclick = () => send("profilePick");
$("acc-windows").onclick = () => send("profileReset");

// The name: yours in Grim, on every PC. Empty: the one Windows has.
function nameEdit(on) {
  $("acc-name-show").classList.toggle("hidden", on);
  $("acc-name-edit").classList.toggle("hidden", !on);
  if (!on) return;
  $("acc-name-new").value = $("acc-who").textContent;
  $("acc-name-new").placeholder = profile.windows || "";
  $("acc-name-new").select();
}
$("acc-rename").onclick = () => nameEdit(true);
$("acc-name-edit").addEventListener("submit", (e) => {
  e.preventDefault();
  const name = $("acc-name-new").value.trim();
  if (name !== $("acc-who").textContent) send("profileName", { name });
  nameEdit(false);
  $("acc-rename").focus();
});

let account = null, accountTold = "", accountAsk = false;

function renderAccountSync(m) {
  account = m;
  if (state) renderAccount(state);
  drawFlow("acc-flow", m, m.signedIn ? m.busy ? m.step : "rest" : "off");
  if (!$("welcome").classList.contains("hidden") && welcomeStep === 0) renderWelcome();
  $("acc-title").textContent = m.signedIn ? `Signed in as ${m.name}` : "Sync your setup";
  $("acc-sub").textContent = m.signedIn ? `Your setup follows to every PC where you sign in. ${(m.address || "").replace("https://", "")}`
    : "One login for your apps, on your own Cloudflare. Your setup is saved there, and a new PC gets it when you sign in.";
  $("acc-in").classList.toggle("hidden", m.signedIn);
  $("acc-new").classList.toggle("hidden", m.signedIn);
  $("acc-out").classList.toggle("hidden", !m.signedIn);
  $("acc-status").textContent = m.problem && m.signedIn ? "" : m.busy ? "Syncing…" : m.offer ? "Waiting for your choice above." : m.at ? `Last synced ${m.at}.` : "Not synced yet.";
  $("acc-sync").disabled = m.busy;
  $("acc-google-sub").textContent = m.google ? `Connected as ${m.google}. A new PC needs only Google, no password.` : "Sign in on a new PC with one click, without your password.";
  $("acc-google-on").classList.toggle("hidden", !!m.google);
  $("acc-google-off").classList.toggle("hidden", !m.google);
  $("acc-lock").textContent = m.google ? "Your account service keeps the key for Google sign-in, so whoever gets into your Cloudflare account could read it."
    : "It's locked on this PC before it's sent, so only your password or recovery code opens it.";
  for (const id of ["acc-google-row", "acc-sync-row", "acc-delete-row"]) $(id).classList.toggle("hidden", !m.signedIn);
  $("acc-problem").textContent = m.problem ? `⚠ ${m.problem}` : "";
  $("acc-problem").classList.toggle("hidden", !m.problem);

  const o = m.signedIn ? m.offer : null;
  $("acc-offer").classList.toggle("hidden", !o);
  if (!o) {
    if (requestOpen() && request.sent && !m.problem && request.restart) requestSteps("restart"); else requestHide();
    return;
  }
  $("acc-offer-title").textContent = o.first ? "You already have a setup online" : "Your setup changed on another PC";
  $("acc-offer-sub").textContent = `${o.pc ? `From ${o.pc}, ` : ""}${o.made}. ${o.putOff ? "You declined it. " : ""}This PC doesn't sync until you review it.`;
  if (requestOpen()) requestShow();        // the progress, or another change that came in
  if (o.putOff || accountTold === o.revision) return;
  accountTold = o.revision;
  const first = accountAsk;
  accountAsk = false;
  if (requestOpen()) return;
  if (!$("acc-saved").classList.contains("hidden")) accountLater = requestShow;
  // Not over something else that's open: then the card in the sidebar says that it waits.
  else if (first || !document.querySelector(".scrim:not(.hidden):not(#acc)")) requestShow();
  else toast("Your setup changed on another PC. Click your name at the bottom left.");
}

// MARK: What goes where

/** This PC, the copy online and the PC that saved last, with the way the setup moves now. */
function drawFlow(id, m, now) {
  const at = $(id), o = m.offer, wire = (name) => at.querySelector(`[data-wire="${name}"]`), sub = (name, text) => (at.querySelector(`[data-sub="${name}"]`).textContent = text);
  at.classList.toggle("hidden", now === "off");
  at.querySelector('[data-pc="here"]').textContent = m.here || state?.device || "This PC";
  sub("here", "This PC");
  sub("online", { look: "Checking…", get: "Loading…", combine: "Combining…", send: "Saving…", load: "Done", restart: "Done" }[now] || (o ? "Changes waiting" : m.at ? "Up to date" : ""));
  for (const part of [wire("there"), at.querySelector('[data-node="there"]')]) part.classList.toggle("hidden", !o);
  if (o) { at.querySelector('[data-pc="there"]').textContent = requestPc(o); sub("there", o.made); }
  wire("here").className = `acc-wire ${{ look: "go left", get: "go left", send: "go right", load: "go left" }[now] || ""}`;
  wire("there").className = `acc-wire ${o ? "left" : "hidden"}`;
}

// MARK: Accepting another PC's changes, part by part

const requestOpen = () => !$("acc-request").classList.contains("hidden");
const requestPc = (o) => (o.pc && o.pc !== account?.here ? o.pc : "Other PC");
let request = { revision: "", from: {}, sent: false, restart: false };       // from: part → "here" or "there"

const REQUEST_STEPS = [["look", "Check that nothing newer came in"], ["get", "Load the other setup"], ["combine", "Combine the parts"], ["send", "Save the result online"], ["restart", "Restart Grim with it"]];
function requestSteps(now) {
  if (now === "load") now = "restart";
  const at = REQUEST_STEPS.findIndex(([id]) => id === now);
  $("acc-steps").innerHTML = REQUEST_STEPS.filter(([id]) => id !== "restart" || request.restart)
    .map(([, text], i) => `<li class="${i < at ? "done" : i === at ? "now" : ""}">${text}</li>`).join("");
}

function requestShow() {
  const o = account?.offer;
  if (!o) { requestHide(); return; }
  const pc = requestPc(o), busy = !!account.busy;
  if (request.revision !== o.revision) {
    // What only one PC changed comes from that one. A new PC starts with the setup you already have.
    request = { revision: o.revision, from: {}, sent: false, restart: false };
    for (const c of o.changes) if (c.who !== "both") request.from[c.part] = c.who === "mine" ? "here" : "there";
    $("acc-changes").innerHTML = "";
  }
  if (!busy && account.problem) request.sent = false;
  $("acc-rq-title").textContent = o.first ? "Bring your setup to this PC" : `${pc} changed your setup`;
  drawFlow("acc-rq-flow", account, request.sent ? account.step || "rest" : "rest");
  document.querySelector('[data-all="here"]').textContent = "This PC";
  document.querySelector('[data-all="there"]').textContent = pc;
  requestDraw(o, pc);
  $("acc-steps").classList.toggle("hidden", !request.sent);
  $("acc-rq-note").classList.toggle("hidden", request.sent);
  if (request.sent) requestSteps(account.step || "look");
  $("acc-rq-wrong").textContent = account.problem || "";
  $("acc-rq-wrong").classList.toggle("hidden", !account.problem);
  if (requestOpen()) return;
  $("acc-request").classList.remove("hidden");
  $("acc-decline").focus();
}

function requestDraw(o, pc) {
  const tag = (c) => (o.first ? "Different on this PC" : { theirs: `Changed on ${pc}`, mine: "Changed on this PC", both: "Changed on both" }[c.who]);
  const goes = (c) => (c.combined ? "Both lists are put together" : { there: `${tag(c)}. ${pc}'s comes here`, here: `${tag(c)}. This PC's stays and goes online` }[request.from[c.part]] || `${tag(c)}. Choose one`);
  const at = document.activeElement?.dataset?.from && [document.activeElement.closest("[data-part]").dataset.part, document.activeElement.dataset.from];
  $("acc-changes").innerHTML = o.changes.map((c) => {
    const from = request.from[c.part], pick = (id, name) => `<button class="seg-btn${from === id ? " active" : ""}" data-from="${id}" aria-pressed="${from === id}"${request.sent ? " disabled" : ""} title="${esc(name)}">${esc(name)}</button>`;
    return `<div class="acc-change${c.combined || from ? "" : " open"}" data-part="${esc(c.part)}"><span class="row-title">${esc(c.part)}</span>
      ${c.combined ? '<span class="acc-kept">Both kept</span>' : `<div class="seg" role="group" aria-label="${esc(c.part)}">${pick("here", "This PC")}${pick("there", pc)}</div>`}
      <span class="row-sub">${esc(goes(c))}</span></div>`;
  }).join("");
  if (at) [...document.querySelectorAll("#acc-changes [data-part]")].find((r) => r.dataset.part === at[0])?.querySelector(`[data-from="${at[1]}"]`)?.focus();

  const open = o.changes.filter((c) => !c.combined && !request.from[c.part]).length;
  const come = o.changes.filter((c) => c.combined || request.from[c.part] === "there").length, stay = o.changes.length - come - open;
  const parts = (n) => `${n} part${n === 1 ? "" : "s"}`;
  $("acc-sum").textContent = open ? `${parts(open)} changed on both PCs. Choose which one to keep.` : [come && `${parts(come)} come${come === 1 ? "s" : ""} to this PC`, stay && `${parts(stay)} stay${stay === 1 ? "s" : ""} as on this PC`].filter(Boolean).join(", ") + ".";
  $("acc-rq-note").textContent = "Nothing changes until you accept." + (come ? " Your setup from now is kept as before-restore.grimbackup in %LOCALAPPDATA%\\Grim." : "");
  request.restart = come > 0;
  $("acc-accept").textContent = come ? "Accept and restart" : "Accept";
  $("acc-accept").disabled = !!open || request.sent || !!account.busy;
  $("acc-decline").disabled = request.sent;
  $("acc-all").classList.toggle("hidden", request.sent || !o.changes.some((c) => !c.combined));
}

$("acc-changes").addEventListener("click", (e) => {
  const b = e.target.closest("[data-from]");
  if (!b || !account?.offer) return;
  request.from[b.closest("[data-part]").dataset.part] = b.dataset.from;
  requestDraw(account.offer, requestPc(account.offer));
});
$("acc-all").addEventListener("click", (e) => {
  const from = e.target.closest("[data-all]")?.dataset.all;
  if (!from || !account?.offer) return;
  for (const c of account.offer.changes) request.from[c.part] = from;
  requestDraw(account.offer, requestPc(account.offer));
});
function requestHide() { $("acc-request").classList.add("hidden"); request = { revision: "", from: {}, sent: false, restart: false }; }
/** Grim can't restart now (files are being sent), so nothing was accepted. */
function requestRefused(text) {
  request.sent = false;
  requestShow();
  $("acc-rq-wrong").textContent = text;
  $("acc-rq-wrong").classList.remove("hidden");
}
function requestDecline() { if (request.sent) return; requestHide(); send("accNotNow"); }
$("acc-decline").onclick = requestDecline;
$("acc-accept").onclick = () => {
  const o = account.offer;
  request.sent = true;
  if (!$("welcome").classList.contains("hidden")) closeWelcome();
  send("accAccept", { revision: o.revision, take: o.changes.filter((c) => !c.combined && request.from[c.part] === "there").map((c) => c.part) });
  requestDraw(o, requestPc(o));
  $("acc-steps").classList.remove("hidden");
  requestSteps("look");
};

const ACCOUNT_FORMS = {
  in: { cmd: "accSignIn", title: "Sign in", action: "Sign in", pass: "Password", google: "accGoogle", by: "Sign in with Google" },
  create: { cmd: "accCreate", title: "Create your account", action: "Create account", pass: "Password (10 characters or more)", code: "Setup code (deploy.bat showed it)", google: "accGoogleCreate", by: "Sign up with Google" },
  recover: { cmd: "accRecover", title: "Choose a new password", action: "Change password", pass: "New password (10 characters or more)", code: "Recovery code" },
  connect: { cmd: "accGoogleConnect", title: "Connect Google", action: "Continue with Google", pass: "Your password, once",
    about: "Then a new PC needs only Google. For that, your account service keeps the key to your setup, so whoever gets into your Cloudflare account could read it." },
};
let accountForm = ACCOUNT_FORMS.in;
function accountOpen(form = "in") {
  const f = accountForm = ACCOUNT_FORMS[form];
  $("acc-head").textContent = f.title;
  $("acc-pass-label").textContent = f.pass;
  $("acc-code-label").textContent = f.code || "";
  $("acc-more").classList.toggle("hidden", !f.code);
  $("acc-code-row").classList.toggle("hidden", !f.code);
  $("acc-google").classList.toggle("hidden", !f.google);
  $("acc-where").classList.toggle("hidden", form === "connect");
  $("acc-about").textContent = f.about || "";
  $("acc-about").classList.toggle("hidden", !f.about);
  $("acc-forgot").classList.toggle("hidden", form !== "in");
  $("acc-pass").value = $("acc-pass2").value = $("acc-code").value = "";
  accountWrong("");
  accountBusy(false);
  $("acc-dialog").classList.remove("hidden");
  if (form === "connect") { $("acc-pass").focus(); return; }
  ($("acc-address").value ? $("acc-name").value ? $("acc-pass") : $("acc-name") : $("acc-address")).focus();
}
function accountClose() {
  if (accountGoogle) send("accGoogleStop");
  accountGoogle = false;
  $("acc-dialog").classList.add("hidden");
  $("acc-pass").value = $("acc-pass2").value = $("acc-code").value = "";
}
function accountWrong(text) { $("acc-wrong").textContent = text; $("acc-wrong").classList.toggle("hidden", !text); }
let accountGoogle = false;     // the browser is open for it
function accountBusy(on, google = false) {
  accountGoogle = on && google;
  $("acc-yes").disabled = $("acc-google-go").disabled = on;
  $("acc-yes").textContent = !on ? accountForm.action : google && !accountForm.google ? "Finish in your browser…" : "One moment…";
  $("acc-google-go").querySelector("span").textContent = on && google ? "Finish in your browser…" : accountForm.by || "";
}
$("acc-google-go").onclick = () => {
  if (!$("acc-address").value.trim()) { accountWrong("Type the address of your account service first."); $("acc-address").focus(); return; }
  if (accountForm.code && !$("acc-code").value.trim()) { accountWrong("Type the setup code first."); $("acc-code").focus(); return; }
  accountWrong("");
  accountBusy(true, true);
  accountAsk = true;
  send(accountForm.google, { address: $("acc-address").value, ...(accountForm.code ? { code: $("acc-code").value } : {}) });
};
let accountLater = null;       // what waits until the recovery code is saved
function accountIn(m) {
  accountBusy(false);
  if (m.recovery) {
    $("acc-recovery").textContent = m.recovery;
    $("acc-saved-why").textContent = m.google ? "If you ever lose your Google account, only this code lets you back in: with Forgot password?, and your Google address as the user ID." : "If you forget your password, only this code lets you back in and opens your setup.";
    $("acc-saved").classList.remove("hidden");
    $("acc-copy").focus();
  }
  if (m.problem === "") { accountAsk = false; return; }         // cancelled
  if (m.problem) {
    accountAsk = false;
    // The account or the new password is there; only signing in is left.
    if (m.recovery) accountOpen();
    accountWrong(m.problem);
    if (!m.recovery) $("acc-pass").focus();
    return;
  }
  accountClose();
  toast(m.connected ? "Google is connected." : "You're signed in.");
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
  accountBusy(true, accountForm.cmd === "accGoogleConnect");
  accountAsk = true;
  send(accountForm.cmd, { address: $("acc-address").value, name: $("acc-name").value, password: $("acc-pass").value, ...(accountForm.code ? { code: $("acc-code").value } : {}) });
});
$("acc-forgot").onclick = () => accountOpen("recover");
$("acc-no").onclick = accountClose;
window.addEventListener("keydown", (e) => {
  const open = (id) => !$(id).classList.contains("hidden");
  if (e.key !== "Escape" || open("acc-saved") || open("ask")) return;
  if (open("acc") && open("acc-name-edit") && !open("acc-dialog") && !open("acc-request")) nameEdit(false);
  else if (open("acc-request")) requestDecline(); else if (open("acc-dialog")) accountClose(); else if (open("acc")) accountViewClose(); else return;
  e.preventDefault();
  e.stopPropagation();
});
$("acc-in").onclick = () => accountOpen();
$("acc-new").onclick = () => accountOpen("create");
$("acc-google-on").onclick = () => accountOpen("connect");
$("acc-google-off").onclick = async () => {
  if (await ask("Disconnect Google?", "Your account service forgets the key, and a new PC needs your password again. If you made the account with Google, choose a password first: sign out, then Forgot password? with your recovery code.", "Disconnect")) send("accGoogleOff");
};
$("acc-sync").onclick = () => send("accSync");
$("acc-load").onclick = requestShow;
$("acc-out").onclick = async () => {
  if (await ask("Sign out?", "Your settings stay on this PC and online, but changes here are no longer synced.", "Sign out")) send("accSignOut");
};
$("acc-delete").onclick = async () => {
  if (await ask("Delete the online copy?", "Your setup is deleted from your account, and Grim signs out here. The settings on this PC stay. Sign out on your other PCs too, or they save it again.", "Delete", true)) send("accDelete");
};
