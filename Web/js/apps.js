// Apps: what is installed, updates and uninstalling (AppManager.cs, AppUpdates.cs).
"use strict";

let apps = { apps: [] };
let appUps = { items: [] };
let appSort = "name";

/** Fills a list that changes while someone uses it: not under a pressed mouse button, and the keyboard's place stays. */
function fillList(list, html) {
  list.fresh = html;
  if (list.pressed || list.shown === html) return;
  const row = list.contains(document.activeElement) ? document.activeElement : null;
  const at = row && [...row.attributes].filter((a) => a.name.startsWith("data-")).map((a) => `[${a.name}="${CSS.escape(a.value)}"]`).join("");
  list.innerHTML = list.shown = html;
  // CSP blocks inline style attributes; set widths through the CSSOM.
  list.querySelectorAll(".bar > i").forEach((i) => (i.style.width = i.dataset.pct + "%"));
  if (at) list.querySelector(at)?.focus();
}
document.addEventListener("pointerdown", (e) => { const l = e.target.closest?.(".live-list"); if (l) l.pressed = true; });
for (const end of ["pointerup", "pointercancel"])
  document.addEventListener(end, () => setTimeout(() => document.querySelectorAll(".live-list").forEach((l) => { if (l.pressed) { l.pressed = false; fillList(l, l.fresh); } })));

const appIcon = (a) => `<span class="app-icon">${a?.icon ? `<img alt="" src="${esc(a.icon)}">` : esc((a?.name || "?").charAt(0).toUpperCase())}</span>`;

function renderApps(m) { apps = m; drawApps(); }
function renderAppUpdates(m) { appUps = m; drawApps(); }

function drawApps() {
  const all = apps.apps, busy = !!apps.busy || !!appUps.busy, updating = appUps.busy === "updating";
  const waiting = appUps.items.filter((u) => u.state !== "done");
  $("ap-n").textContent = waiting.length ? `· ${waiting.length} update${waiting.length === 1 ? "" : "s"}` : "";
  $("ap-count").textContent = apps.scanned ? `${all.length} apps` : "–";
  $("ap-size").textContent = apps.scanned ? `${size2(all.reduce((n, a) => n + a.size, 0))} in all, as far as they say` : "Looking at what is installed…";
  $("ap-refresh").disabled = busy;
  $("ap-all").classList.toggle("hidden", updating);
  $("ap-all").disabled = busy || !waiting.length;
  $("ap-all").textContent = waiting.length ? `Update all (${waiting.length})` : "Update all";
  $("ap-cancel").classList.toggle("hidden", !updating);

  $("ap-busy").classList.toggle("hidden", !apps.busy);
  $("ap-busy-text").textContent = apps.busy || "";
  const result = apps.result || appUps.result;
  $("ap-result").classList.toggle("hidden", !result || busy);
  $("ap-result").textContent = result || "";

  // updates
  $("ap-checked").textContent = appUps.checked && !appUps.busy ? `Checked at ${appUps.checked}` : "";
  const byCode = new Map(all.map((a) => [a.code.toLowerCase(), a]));
  const states = { waiting: "Waiting", downloading: "Downloading", installing: "Installing", done: "Updated", failed: "Didn't update" };
  const updates = appUps.items.map((u) => {
    const app = u.codes.map((c) => byCode.get(c.toLowerCase())).find(Boolean);
    const moving = u.state === "downloading" || u.state === "installing";
    return `<div class="lf-row ap-row">
      ${appIcon({ name: u.name, icon: app?.icon })}
      <span class="app-body">
        <div class="app-name">${esc(u.name)}</div>
        <div class="app-sub">${esc(u.from)} to ${esc(u.to)}</div>
        ${moving ? `<div class="bar"><i data-pct="${u.state === "installing" ? 100 : Math.round(u.progress * 100)}"></i></div>` : ""}
        ${u.note ? `<div class="${u.state === "failed" ? "mt-blocked" : "mt-note"}">${esc(u.note)}</div>` : ""}
      </span>
      ${u.state ? `<span class="app-tag${u.state === "done" ? " playing" : u.state === "failed" ? " still" : ""}">${states[u.state]}</span>` : ""}
      ${u.state && u.state !== "failed" ? "" : `<button class="btn small" data-update="${esc(u.key)}" aria-label="Update ${esc(u.name)}"${busy ? " disabled" : ""}>${u.state ? "Try again" : "Update"}</button>`}
    </div>`;
  }).join("");
  const note = (title, sub, more = "") => `<div class="row"><div><div class="row-title">${title}</div><div class="row-sub">${esc(sub)}</div></div>${more}</div>`;
  fillList($("ap-updates"),
    appUps.missing ? note("Updates need App Installer", "It's Microsoft's own installer (winget) and free. Get it in the Store, then press Refresh.", '<button class="btn small primary" data-winget>Open the Store</button>')
      : appUps.busy === "checking" && !updates ? '<div class="row row-sub ap-look"><span class="spinner"></span><span>Looking for updates…</span></div>'
      : (appUps.problem ? note("Couldn't look for updates", appUps.problem) : "") + updates
        || (appUps.checked ? note("Everything is up to date", "Games and Store apps update themselves in their own launchers.") : note("Not checked yet", "Press Refresh to look for updates.")));

  // every app
  const words = $("ap-search").value.trim().toLowerCase().split(/\s+/).filter(Boolean);
  const list = all.filter((a) => words.every((w) => `${a.name} ${a.publisher || ""}`.toLowerCase().includes(w)));
  if (appSort === "size") list.sort((a, b) => b.size - a.size);
  if (appSort === "new") list.sort((a, b) => (b.installed || "").localeCompare(a.installed || ""));
  const day = (d) => new Date(d + "T00:00").toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" });
  fillList($("ap-list"), list.map((a) => `<div class="lf-row ap-row">
      ${appIcon(a)}
      <span class="app-body">
        <div class="app-name">${esc(a.name)}${a.store ? '<span class="app-tag">Store</span>' : ""}</div>
        <div class="app-sub">${[a.publisher, a.version, a.installed && day(a.installed)].filter(Boolean).map(esc).join(" · ")}</div>
      </span>
      <span class="app-mem">${a.size ? size2(a.size) : ""}</span>
      ${a.folder ? `<button class="icon-btn" data-folder="${esc(a.key)}" title="Open its folder">${icons.folder}</button>` : ""}
      <button class="btn small" data-uninstall="${esc(a.key)}" aria-label="Uninstall ${esc(a.name)}"${busy || !a.canRemove ? " disabled" : ""}${a.canRemove ? "" : ' title="It has no uninstaller"'}>Uninstall</button>
    </div>`).join("") || `<div class="row row-sub">${apps.scanned ? "Nothing matches." : "Looking at your apps…"}</div>`);
}

async function updateApps(keys) {
  if (!keys.length) return;
  const one = keys.length === 1 && appUps.items.find((u) => u.key === keys[0]);
  if (await ask(one ? `Update ${one.name}?` : `Update ${keys.length} apps?`,
    `${one ? "It" : "Apps that are open"} may close to update, so save your work first. Windows may ask for permission. Updating accepts the license terms of ${one ? "the app" : "each app"}.`, "Update"))
    send("apUpdate", { keys });
}

$("ap-refresh").onclick = () => send("apCheck");
$("ap-all").onclick = () => updateApps(appUps.items.filter((u) => u.state !== "done").map((u) => u.key));
$("ap-cancel").onclick = () => { send("apCancel"); toast("Stopping. An app that is being installed right now may still finish."); };
$("ap-search").addEventListener("input", drawApps);
$("ap-sort").addEventListener("change", (e) => { appSort = e.target.value; drawApps(); });
$("ap-updates").addEventListener("click", (e) => {
  const b = e.target.closest("[data-update]");
  if (b) updateApps([b.dataset.update]);
  else if (e.target.closest("[data-winget]")) send("apWinget");
});
$("ap-list").addEventListener("click", async (e) => {
  const folder = e.target.closest("[data-folder]"), b = e.target.closest("[data-uninstall]");
  if (folder) send("apFolder", { key: folder.dataset.folder });
  const app = b && apps.apps.find((a) => a.key === b.dataset.uninstall);
  if (app && await ask(`Uninstall ${app.name}?`, app.store ? "The app and its data on this PC are removed." : "Its own uninstaller opens and may ask you more questions.", "Uninstall", true)) send("apRemove", { key: app.key });
});
document.querySelector('[data-page="apps"]').addEventListener("click", () => send("apShow"));
drawApps();
