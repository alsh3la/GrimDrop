// Game Boost.
"use strict";

// MARK: Game Boost

let boost = null;
const selected = new Set();
let lastScan = null;

function size(bytes) {
  if (!bytes) return "0 MB";
  return bytes >= 1 << 30 ? (bytes / (1 << 30)).toFixed(1) + " GB" : Math.round(bytes / (1 << 20)) + " MB";
}

function appRow(a, kept) {
  const letter = esc((a.name || "?").trim().charAt(0).toUpperCase());
  const icon = a.icon ? `<img alt="" src="${esc(a.icon)}">` : letter;
  const bits = [a.category];
  if (a.cpu >= 0.5) bits.push(`${a.cpu.toFixed(a.cpu < 10 ? 1 : 0)}% CPU`);
  if (a.processes > 1) bits.push(`${a.processes} processes`);
  if (!a.window && !kept) bits.push("background");
  const sub = a.note ? `${bits.join(" · ")} — ${a.note}` : bits.join(" · ");
  const still = (boost.stillOpen || []).includes(a.id);
  return `<label class="app-row${kept ? " kept" : ""}" title="${esc(a.name)}">
    ${kept ? "" : `<input type="checkbox" data-id="${esc(a.id)}"${selected.has(a.id) ? " checked" : ""}>`}
    <span class="app-icon">${icon}</span>
    <span class="app-body">
      <div class="app-name">${esc(a.name)}</div>
      <div class="app-sub">${esc(sub)}</div>
    </span>
    ${still ? '<span class="app-tag still">Still open</span>' : ""}
    <span class="app-mem">${size(a.memory)}</span>
  </label>`;
}

function renderBoost(b) {
  boost = b;
  const apps = b.apps || [];
  const rec = apps.filter((a) => a.kind === "recommended");
  const opt = apps.filter((a) => a.kind === "optional");
  const kept = apps.filter((a) => a.kind === "kept");

  // New scan: start with the recommended apps ticked, keep ticks that still exist.
  if (b.scanned && b.scanned !== lastScan) {
    const ids = new Set(apps.map((a) => a.id));
    [...selected].forEach((id) => { if (!ids.has(id)) selected.delete(id); });
    if (lastScan === null) rec.forEach((a) => selected.add(a.id));
    lastScan = b.scanned;
  }

  const pct = b.ramTotal ? Math.round((b.ramUsed / b.ramTotal) * 100) : 0;
  $("gb-ram").textContent = b.ramTotal ? `${size(b.ramUsed)} / ${size(b.ramTotal)} · ${pct}%` : "–";
  const bar = $("gb-ram-bar");
  bar.style.width = pct + "%";
  bar.className = pct >= 85 ? "hot" : pct >= 70 ? "warn" : "";
  const recMem = rec.reduce((n, a) => n + a.memory, 0);
  $("gb-summary").textContent = !b.scanned
    ? "Scan to see what's running."
    : `Scanned at ${b.scanned} · ${rec.length} recommended (${size(recMem)}) · ${b.system} Windows/service processes not shown`;

  $("gb-busy").classList.toggle("hidden", !b.busy);
  $("gb-busy-text").textContent = b.busy || "";
  $("gb-result").classList.toggle("hidden", !b.result);
  $("gb-result-text").textContent = b.result || "";
  $("gb-force").classList.toggle("hidden", !(b.stillOpen || []).length);
  $("gb-scan").disabled = !!b.busy;

  const closed = b.closed || [];
  $("gb-closed").classList.toggle("hidden", closed.length === 0);
  if (closed.length) {
    const reopenable = closed.filter((c) => c.canReopen).length;
    $("gb-closed-title").textContent = `${closed.length} app${closed.length > 1 ? "s" : ""} closed · ${size(closed.reduce((n, c) => n + c.memory, 0))}`;
    $("gb-closed-names").textContent = closed.map((c) => c.name).join(", ")
      + (reopenable < closed.length ? " — Windows reopens its own apps when needed" : "");
    $("gb-reopen").disabled = !!b.busy || reopenable === 0;
  }

  $("gb-rec-head").classList.toggle("hidden", rec.length === 0);
  $("gb-opt-head").classList.toggle("hidden", opt.length === 0);
  $("gb-rec").innerHTML = rec.map((a) => appRow(a, false)).join("");
  $("gb-opt").innerHTML = opt.map((a) => appRow(a, false)).join("");
  $("gb-kept").innerHTML = kept.map((a) => appRow(a, true)).join("");
  $("gb-kept-box").classList.toggle("hidden", kept.length === 0);
  $("gb-kept-label").textContent = `Always kept (${kept.length}) — Windows, security, drivers, anti-cheat, remote access`;
  document.querySelectorAll("#page-boost input[data-id]").forEach((c) =>
    c.addEventListener("change", () => {
      if (c.checked) selected.add(c.dataset.id); else selected.delete(c.dataset.id);
      updateBoostButton();
    })
  );
  renderGames(b, opt);
  updateBoostButton();
}

function renderGames(b, opt) {
  document.querySelectorAll(".switch[data-gb]").forEach((sw) => {
    const v = !!b[sw.dataset.gb];
    if (sw.checked !== v) sw.checked = v;
  });
  $("gb-playing").classList.toggle("hidden", !b.activeGame);
  statusItem("sb-game", b.activeGame ? `Playing ${b.activeGame}` : "");
  $("gb-playing-text").textContent = b.activeGame
    ? `Playing ${b.activeGame}` + (b.auto ? "" : " · automatic boost is off")
    : "";
  $("gb-plan-row").classList.toggle("hidden", !b.planSwitched);
  $("gb-ask").classList.toggle("hidden", !b.candidate);
  $("gb-ask-text").textContent = b.candidate ? `${b.candidate} has been keeping the GPU busy. Is it a game? Game Boost will treat it like one.` : "";
  if (editing) renderGameEditor();
  if (document.activeElement !== $("gb-game-preset")) $("gb-game-preset").value = b.gamePreset || "";
  if (b.powerNote) $("gb-power-note").textContent = b.powerNote;

  const games = b.games || [];
  $("gb-games-empty").classList.toggle("hidden", games.length > 0);
  $("gb-games").innerHTML = games
    .map((g) => `<div class="game-row" data-path="${esc(g.path)}">
      <span class="app-icon">${esc(g.name.charAt(0).toUpperCase())}</span>
      <span class="app-body">
        <div class="app-name">${esc(g.name)}</div>
        <div class="app-sub">${g.close == null ? "Closes the recommended apps" : `Closes ${g.close} chosen app${g.close === 1 ? "" : "s"}`}</div>
      </span>
      ${g.playing ? '<span class="app-tag playing">Playing</span>' : ""}
      <div class="btn-row">
        <button class="btn small" data-act="edit">Choose apps</button>
        <button class="icon-btn" data-act="remove" title="Remove">${icons.trash}</button>
      </div>
    </div>`)
    .join("");

  const known = new Set(games.map((g) => g.path.toLowerCase()));
  const candidates = opt.filter((a) => a.window && !known.has(a.id));
  const select = $("gb-add-game");
  select.innerHTML = `<option value="">${candidates.length ? "Add a running app as a game…" : "Start a game to add it"}</option>`
    + candidates.map((a) => `<option value="${esc(a.id)}">${esc(a.name)}</option>`).join("");
  select.disabled = candidates.length === 0;
}

$("gb-games").addEventListener("click", (e) => {
  const el = e.target.closest("[data-act]");
  const row = e.target.closest(".game-row");
  if (!el || !row) return;
  const path = row.dataset.path;
  if (el.dataset.act === "edit") openGameEditor(path);
  else if (el.dataset.act === "remove") send("gbRemoveGame", { path });
});
$("gb-add-game").addEventListener("change", (e) => {
  if (e.target.value) send("gbAddGame", { id: e.target.value });
});
$("gb-restore-plan").onclick = () => send("gbRestorePlan");

// "Is this a game?"
$("gb-ask-yes").onclick = () => send("gbCandidate", { game: true });
$("gb-ask-no").onclick = () => send("gbCandidate", { game: false });

// Per-game editor
let editing = null;            // { path, mode, ids:Set }
function openGameEditor(path) {
  const g = (boost?.games || []).find((x) => x.path === path);
  if (!g) return;
  editing = { path, mode: g.ids ? "pick" : "rec", ids: new Set(g.ids || []) };
  $("ge-title").textContent = g.name;
  if (!(boost?.apps || []).length) send("gbScan");
  renderGameEditor();
  $("game-edit").classList.remove("hidden");
}
function renderGameEditor() {
  if (!editing) return;
  document.querySelectorAll("#ge-mode .seg-btn").forEach((b) => b.classList.toggle("active", b.dataset.mode === editing.mode));
  const apps = (boost?.apps || []).filter((a) => a.kind !== "kept" && a.id !== editing.path.toLowerCase());
  const known = new Set(apps.map((a) => a.id));
  const saved = [...editing.ids].filter((id) => !known.has(id))
    .map((id) => ({ id, name: id.split("\\").pop().replace(/\.exe$/i, ""), category: "Not running now", memory: 0 }));
  const rows = [...apps.filter((a) => a.kind === "recommended"), ...apps.filter((a) => a.kind === "optional"), ...saved];
  const checked = (a) => editing.mode === "rec" ? a.kind === "recommended" : editing.ids.has(a.id);
  $("ge-list").classList.toggle("off", editing.mode === "rec");
  $("ge-list").innerHTML = rows.length
    ? rows.map((a) => `<label class="app-row"><input type="checkbox" data-id="${esc(a.id)}"${checked(a) ? " checked" : ""}>
        <span class="app-icon">${a.icon ? `<img alt="" src="${esc(a.icon)}">` : esc(a.name.charAt(0).toUpperCase())}</span>
        <span class="app-body"><div class="app-name">${esc(a.name)}</div><div class="app-sub">${esc(a.category)}</div></span>
        <span class="app-mem">${a.memory ? size(a.memory) : ""}</span></label>`).join("")
    : '<div class="p-empty">Scanning running apps…</div>';
  $("ge-list").querySelectorAll("input[data-id]").forEach((c) =>
    c.addEventListener("change", () => { if (c.checked) editing.ids.add(c.dataset.id); else editing.ids.delete(c.dataset.id); })
  );
}
$("ge-mode").addEventListener("click", (e) => {
  const b = e.target.closest(".seg-btn");
  if (!b || !editing) return;
  if (b.dataset.mode === "pick" && editing.mode === "rec" && editing.ids.size === 0)
    (boost?.apps || []).filter((a) => a.kind === "recommended").forEach((a) => editing.ids.add(a.id));
  editing.mode = b.dataset.mode;
  renderGameEditor();
});
$("ge-cancel").onclick = () => { editing = null; $("game-edit").classList.add("hidden"); };
$("ge-save").onclick = () => {
  if (!editing) return;
  send("gbGameApps", { path: editing.path, ids: editing.mode === "rec" ? null : [...editing.ids] });
  editing = null;
  $("game-edit").classList.add("hidden");
};

function updateBoostButton() {
  if (!boost) return;
  const apps = (boost.apps || []).filter((a) => selected.has(a.id) && a.kind !== "kept");
  const mem = apps.reduce((n, a) => n + a.memory, 0);
  $("gb-boost").disabled = !!boost.busy || apps.length === 0;
  $("gb-boost-label").textContent = apps.length ? `Close ${apps.length} · ~${size(mem)}` : "Boost";
}

$("gb-scan").onclick = () => send("gbScan");
$("gb-boost").onclick = () => {
  const ids = (boost?.apps || []).filter((a) => selected.has(a.id) && a.kind !== "kept").map((a) => a.id);
  if (ids.length) send("gbClose", { ids, force: false });
};
$("gb-force").onclick = async () => {
  const ids = boost?.stillOpen || [];
  const names = (boost?.apps || []).filter((a) => ids.includes(a.id)).map((a) => a.name).join(", ");
  if (ids.length && await ask(`Force close ${names}?`, "Unsaved work in them will be lost.", "Force close", true)) send("gbClose", { ids, force: true });
};
$("gb-reopen").onclick = () => send("gbReopen");
$("gb-forget").onclick = () => send("gbForget");
$("gb-select-rec").onclick = () => {
  (boost?.apps || []).filter((a) => a.kind === "recommended").forEach((a) => selected.add(a.id));
  renderBoost(boost);
};
// Scan when the page opens (if the last scan is older than 20 s).
let lastScanClick = 0;
document.querySelector('[data-page="boost"]').addEventListener("click", () => {
  if (Date.now() - lastScanClick > 20000 && !boost?.busy) { lastScanClick = Date.now(); send("gbScan"); }
});
