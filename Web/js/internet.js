// Internet: which apps use it and how much, and blocking one (NetUsage.cs, NetMeter.cs, NetBlock.cs).
"use strict";

let net = { apps: [], connected: [], liveApps: [], days: 1 };
let netTab = "1";                  // "1", "7", "30" days or "live"
let netWatching = false;

const perSecond = (b) => `${size2(b)}/s`;

function renderInternet(m) { net = m; drawInternet(); }
function renderInternetSpeed(m) {
  $("in-down").textContent = perSecond(m.received);
  $("in-up").textContent = perSecond(m.sent);
}

/** Where this program stands with the firewall: a rule of its own, one for its folder, or none. */
function netRule(path) {
  const p = path.toLowerCase(), items = nb?.items || [];
  if (items.some((b) => !b.folder && b.path.toLowerCase() === p)) return "own";
  return items.some((b) => b.folder && p.startsWith(b.path.toLowerCase().replace(/\\?$/, "\\"))) ? "folder" : null;
}

function drawInternet() {
  const live = netTab === "live";
  document.querySelectorAll("#in-tabs .tab").forEach((t) => t.classList.toggle("active", t.dataset.span === netTab));
  $("in-network").textContent = net.network ? `Connected to ${net.network}` : "This PC's download and upload right now";
  $("in-start-card").classList.toggle("hidden", !live || net.live === "on");
  $("in-start").disabled = net.live === "starting";
  $("in-start").textContent = net.live === "starting" ? "Starting…" : "Start";
  $("in-live-problem").textContent = net.liveProblem || "";
  $("in-live-problem").classList.toggle("hidden", !net.liveProblem);
  $("in-live-bar").classList.toggle("hidden", !live || net.live !== "on");
  $("in-live-since").textContent = `Measuring since ${net.liveSince || "now"}. It stops when Grim closes.`;
  $("in-busy").classList.toggle("hidden", live || !net.busy);
  const status = nb?.busy || nb?.result;
  $("in-status").classList.toggle("hidden", !status);
  $("in-status").textContent = status || "";

  const used = (a) => a.received + a.sent;
  const apps = [...(live ? net.liveApps : net.apps)].sort((a, b) => used(b) - used(a));
  const most = apps.length ? used(apps[0]) : 1, connected = new Set(net.connected.map((p) => p.toLowerCase()));
  $("in-total").textContent = apps.length ? `${size2(apps.reduce((n, a) => n + a.received, 0))} down · ${size2(apps.reduce((n, a) => n + a.sent, 0))} up` : "";
  const problem = !live && net.problem;
  const empty = live ? (net.live === "on" ? "Nothing has used the internet yet." : "") : net.busy ? "" : "No data use in this time.";
  fillList($("in-list"), (problem ? `<div class="row row-sub">${esc(problem)}</div>` : "") + apps.map((a) => {
    const rule = a.path && netRule(a.path);
    // Windows needs its own programs, and the firewall can't hold a Store app by its path: that changes with each update.
    const can = a.path && !/^[a-z]:\\windows\\|\\windowsapps\\/i.test(a.path);
    const active = live ? a.nowReceived + a.nowSent > 0 : a.path && connected.has(a.path.toLowerCase());
    return `<div class="lf-row ap-row in-row" title="${esc(a.path || a.key)}">
      ${appIcon(a)}
      <span class="app-body">
        <div class="app-name">${esc(a.name)}${active ? `<i class="in-dot" title="${live ? "Using the internet now" : "Connected when this page was opened"}"></i>` : ""}${rule ? '<span class="app-tag still">Blocked</span>' : ""}</div>
        <div class="app-sub">${live ? `${perSecond(a.nowReceived)} down · ${perSecond(a.nowSent)} up` : `${size2(a.received)} down · ${size2(a.sent)} up`}</div>
        <div class="bar"><i data-pct="${Math.max(1, Math.round(used(a) / most * 100))}"></i></div>
      </span>
      <span class="app-mem">${size2(used(a))}</span>
      ${rule === "own" ? `<button class="btn small" data-allow="${esc(a.path)}" aria-label="Allow ${esc(a.name)}"${nb?.busy ? " disabled" : ""}>Allow</button>`
        : can && !rule ? `<button class="btn small" data-block="${esc(a.path)}" aria-label="Block ${esc(a.name)}"${nb?.busy ? " disabled" : ""}>Block</button>` : '<span class="in-none"></span>'}
    </div>`;
  }).join("") || (problem || !empty ? "" : `<div class="row row-sub">${empty}</div>`));
}

function watchInternet() {
  const on = !$("page-internet").classList.contains("hidden") && !document.hidden;
  if (on !== netWatching) send("inWatch", { on: (netWatching = on) });
}
document.addEventListener("visibilitychange", watchInternet);
document.querySelectorAll(".nav-item").forEach((b) => b.addEventListener("click", watchInternet));
document.querySelector('[data-page="internet"]').addEventListener("click", () => { send("nbShow"); if (netTab !== "live") send("inShow", { days: Number(netTab) }); });

$("in-tabs").addEventListener("click", (e) => {
  const t = e.target.closest("[data-span]");
  if (!t) return;
  netTab = t.dataset.span;
  if (netTab !== "live") { net = { ...net, apps: [], busy: true, problem: null }; send("inShow", { days: Number(netTab) }); }
  drawInternet();
});
$("in-start").onclick = () => send("inLive", { on: true });
$("in-stop").onclick = () => send("inLive", { on: false });
$("in-list").addEventListener("click", async (e) => {
  const block = e.target.closest("[data-block]"), allow = e.target.closest("[data-allow]");
  if (allow) send("nbAllow", { path: allow.dataset.allow });
  if (!block) return;
  const name = block.getAttribute("aria-label").slice(6);
  if (await ask(`Block ${name}?`, "It can't use the internet until you allow it again, also when Grim is closed. Windows asks for permission.", "Block")) send("inBlock", { path: block.dataset.block });
});
drawInternet();
