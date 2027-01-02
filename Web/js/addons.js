// The Add-ons page, and the pages of the add-ons themselves. An add-on's page isn't part of Grim: it comes from the add-on's own folder (WebBridge.AddOns.cs)
// and only once it's turned on. What it gets and gives is written in Plugins/README.md.
"use strict";

let addOns = null;                  // what Grim sent last
let adLooked = null;                // the button was pressed: what was there before, until the answer is here
const adOpen = new Map();           // id -> { base, page, button, links, view }: what is loaded

const adPage = (id) => "addon-" + id;
const adIcon = (a) => `<svg viewBox="0 0 24 24" aria-hidden="true">${a.icon}</svg>`;
const adSize = (bytes) => (bytes < 1e6 ? `${Math.max(1, Math.round(bytes / 1000))} KB` : `${(bytes / 1e6).toFixed(1)} MB`);

// MARK: The list

function adCard(a) {
  const busy = a.fetching != null, page = adPage(a.id);
  const does = busy ? `<span class="ad-work" role="status"><span class="spinner"></span>Downloading ${Math.round(a.fetching * 100)}%</span>`
    : !a.added ? `<span class="ad-note">${adSize(a.size)}</span><button class="btn primary" data-ad="add">Add</button>`
    : `<button class="btn small quiet" data-ad="remove">Remove</button>${a.newer ? '<button class="btn small" data-ad="update">Update</button>' : ""}${a.runs ? '<button class="btn small" data-ad="open">Open</button>' : ""}`;
  return `<article class="card ad" data-id="${esc(a.id)}">
    <div class="ad-head"><span class="ad-icon">${adIcon(a)}</span><div><h2>${esc(a.name)}</h2><p>${esc(a.about)}</p></div>
      ${a.added ? `<input type="checkbox" class="switch" role="switch" data-ad="turn" aria-label="${esc(a.name)}"${a.on ? " checked" : ""}>` : ""}</div>
    ${a.problem ? `<div class="ad-problem" role="alert">${esc(a.problem)}</div>` : ""}
    <ul class="ad-needs">${a.needs.map((n) => `<li>${esc(n)}</li>`).join("")}</ul>
    ${a.runs && a.keys ? `<div class="ad-keys"><div><div class="row-title">Shortcut</div><div class="row-sub" id="${page}-hotkey-sub">${esc(a.shortcutProblem || a.keys)}</div></div>
      <kbd class="hotkey${a.shortcut ? "" : " none"}" id="${page}-hotkey">${esc(a.shortcut || "None")}</kbd>
      <button class="btn small" id="${page}-change" data-ad="keys">Change</button>${a.shortcut ? '<button class="btn small quiet" data-ad="noKeys">Clear</button>' : ""}</div>` : ""}
    <div class="ad-foot">${does}</div>
  </article>`;
}

function renderAddOns(m = addOns) {
  if (!m) return;
  addOns = m;
  if (adLooked && m.looking) adLooked.began = true;
  else if (adLooked?.began) { const was = adLooked; adLooked = null; adSayFound(m, was); }
  m.list.forEach((a) => (a.runs ? adLoad(a) : adUnload(a.id)));
  [...adOpen.keys()].filter((id) => !m.list.some((a) => a.id === id)).forEach(adUnload);
  m.list.filter((a) => a.keys).forEach((a) => {
    const owner = adPage(a.id), at = shortcutOwners.indexOf(owner);
    if (a.runs && at < 0) shortcutOwners.push(owner); else if (!a.runs && at >= 0) shortcutOwners.splice(at, 1);
  });
  if (recording?.startsWith("addon-")) return;                  // the keys are being pressed
  $("ad-look").disabled = m.looking;
  $("ad-look").textContent = m.looking ? "Checking…" : "Check for new ones";
  const none = $("ad-none");
  none.classList.toggle("hidden", !(m.offline || !m.list.length));
  none.textContent = m.looking ? "Looking for add-ons…" : m.offline ? `The list of add-ons couldn't be reached. ${m.list.length ? "What you added still works." : "Check the internet and try again."}` : "No add-ons are published yet.";
  const html = m.list.map(adCard).join(""), list = $("ad-list");
  if (list.adWas === html) return;
  const focus = list.contains(document.activeElement) ? [document.activeElement.closest(".ad")?.dataset.id, document.activeElement.dataset.ad] : null;
  list.innerHTML = list.adWas = html;
  if (focus) list.querySelector(`[data-id="${focus[0]}"] [data-ad="${focus[1]}"]`)?.focus();
}

/** What came of pressing "Check for new ones". */
function adSayFound(m, was) {
  const fresh = m.list.filter((a) => !a.added && !was.ids.includes(a.id)), newer = m.list.filter((a) => a.newer);
  const names = (list) => list.map((a) => a.name).join(", ");
  toast(m.offline ? "The list of add-ons couldn't be reached." : fresh.length ? `New: ${names(fresh)}` : newer.length ? `An update is ready: ${names(newer)}` : "Nothing new.");
}

async function adClick(e) {
  const b = e.target.closest("[data-ad]");
  if (!b) return;
  const id = b.closest(".ad").dataset.id, a = addOns.list.find((x) => x.id === id), owner = adPage(id);
  switch (b.dataset.ad) {
    case "add": send("addonAdd", { id }); break;
    case "update": send("addonUpdate", { id }); break;
    case "turn": send("addonTurn", { id, on: b.checked }); break;
    case "open": goTo(owner); break;
    case "keys": $("ad-list").adWas = null; recording ? cancelRecording() : startRecording(owner); break;
    case "noKeys": send("addonClearHotkey", { id }); break;
    case "remove": if (await ask(`Remove ${a.name}?`, a.leaves || "What it saved is deleted too.", "Remove", true)) send("addonRemove", { id }); break;
  }
}
$("ad-list").addEventListener("click", adClick);
$("ad-look").onclick = () => { adLooked = { ids: (addOns?.list || []).map((a) => a.id), began: false }; send("addonsLook"); };
document.querySelector('[data-page="addons"]').addEventListener("click", () => send("addonsShow"));

// MARK: Their pages

async function adLoad(a) {
  if (adOpen.get(a.id)?.base === a.page) return;
  adUnload(a.id);
  const it = { base: a.page, links: [] };
  adOpen.set(a.id, it);
  const mine = () => adOpen.get(a.id) === it;
  try {
    const [html, css, module] = await Promise.all([
      fetch(`${a.page}/page.html`).then((r) => { if (!r.ok) throw new Error(`page.html: ${r.status}`); return r.text(); }),
      adStyle(it, `${a.page}/page.css`),
      import(`${a.page}/page.js`),
    ]);
    if (!mine()) { css.remove(); return; }
    it.page = document.createElement("section");
    it.page.className = "page hidden";
    it.page.id = "page-" + adPage(a.id);
    it.page.innerHTML = html;
    $("page-settings").before(it.page);
    it.view = module.default(adGrim(a.id, it), it.page) || {};
    it.button = document.createElement("button");
    it.button.className = "nav-item";
    it.button.dataset.page = adPage(a.id);
    it.button.innerHTML = `${adIcon(a)}<span>${esc(a.name)}</span><i class="nav-dot hidden"></i>`;
    it.button.addEventListener("click", () => it.view.shown?.());
    navAddOn(adPage(a.id), it.button);
    if (it.dot) it.button.querySelector(".nav-dot").classList.remove("hidden");
  } catch (ex) {
    console.error(ex);
    if (mine()) { adUnload(a.id); toast(`The page of ${a.name} couldn't be shown.`); }
  }
}

function adStyle(it, href) {
  const link = document.createElement("link");
  link.rel = "stylesheet";
  link.href = href;
  it.links.push(link);
  return new Promise((done) => { link.onload = link.onerror = () => done(link); document.head.append(link); });
}

function adUnload(id) {
  const it = adOpen.get(id);
  if (!it) return;
  adOpen.delete(id);
  const open = it.page && !it.page.classList.contains("hidden");
  it.view?.closed?.();
  it.page?.remove();
  it.links.forEach((l) => l.remove());
  if (it.button) navAddOn(adPage(id), null);
  if (open) goTo("addons");
}

/** What an add-on's page gets from Grim. */
function adGrim(id, it) {
  return {
    id, base: it.base, preview: !wv,
    send: (name, data = {}) => send("addon", { id, name, data }),
    esc, toast, icons, goTo, confirm: ask,
    shortcut: () => addOns.list.find((a) => a.id === id)?.shortcut || "",
    style: (file) => adStyle(it, `${it.base}/${file}`),
    /** The dot beside its name in the sidebar: something waits for you. */
    dot(on) { it.dot = on; it.button?.querySelector(".nav-dot").classList.toggle("hidden", !on); },
  };
}

function adSaid(m) { adOpen.get(m.id)?.view?.message?.(m.message); }

/** For Ctrl+K. */
function adCommands(add) {
  (addOns?.list || []).forEach((a) => {
    const it = adOpen.get(a.id);
    if (!it?.button) return;
    add("Add-ons", a.name, () => goTo(adPage(a.id)), a.shortcut || "");
    (it.view.search || []).forEach(([name, run]) => add("Add-ons", `${a.name} › ${name}`, () => { goTo(adPage(a.id)); run(); }));
  });
}
