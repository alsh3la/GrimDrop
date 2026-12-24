// Maintenance.
"use strict";

// MARK: Maintenance

let maint = null;
let mtChecked = null;              // Set of ticked ids (from C# until the user changes it)
let mtScanClick = 0;

function renderMaint(m) {
  maint = m;
  renderLeftovers(m);
  if (!mtChecked) mtChecked = new Set(m.selected || []);
  const items = m.items || [];
  const ticked = items.filter((i) => mtChecked.has(i.id) && !i.blocked);
  const total = ticked.reduce((n, i) => n + (i.size || 0), 0);

  $("mt-total").textContent = m.scanned ? size2(total) : "–";
  const bits = [];
  if (m.scanned) bits.push(`Scanned at ${m.scanned}`);
  if (m.lastRun) bits.push(`last cleaned ${m.lastRun}`);
  if (m.freedTotal) bits.push(`${size2(m.freedTotal)} freed so far`);
  $("mt-summary").textContent = bits.length ? bits.join(" · ") : "Scan to see how much space caches and temporary files use.";
  $("mt-busy").classList.toggle("hidden", !m.busy);
  $("mt-busy-text").textContent = m.busy || "";
  $("mt-result").classList.toggle("hidden", !m.result);
  $("mt-result-text").textContent = m.result || "";
  $("mt-scan").disabled = !!m.busy;
  $("mt-rp").disabled = !!m.busy;
  $("mt-clean").disabled = !!m.busy || ticked.length === 0;
  $("mt-clean-label").textContent = ticked.length ? `Clean ${ticked.length}${total ? " · " + size2(total) : ""}` : "Clean";

  $("mt-items").innerHTML = items
    .map((i) => `<label class="mt-row" title="${esc(i.description)}">
      <input type="checkbox" data-id="${esc(i.id)}"${mtChecked.has(i.id) ? " checked" : ""}>
      <span class="app-body">
        <div class="app-name">${esc(i.name)}</div>
        <div class="app-sub">${esc(i.description)}</div>
        ${i.note ? `<div class="mt-note">${esc(i.note)}</div>` : ""}
        ${i.blocked ? `<div class="mt-blocked">${esc(i.blocked)}</div>` : ""}
      </span>
      <span class="app-mem">${!i.hasSize ? "" : m.scanned ? size2(i.size) : "–"}</span>
    </label>`)
    .join("");
  $("mt-items").querySelectorAll("input[data-id]").forEach((c) =>
    c.addEventListener("change", () => {
      if (c.checked) mtChecked.add(c.dataset.id); else mtChecked.delete(c.dataset.id);
      send("mtSelect", { ids: [...mtChecked] });
      renderMaint(maint);
    })
  );

  $("mt-rp-sub").textContent = m.lastRestorePoint
    ? `Last one from Grim: ${m.lastRestorePoint}` + (m.restoreAgeDays >= 30 ? " — over a month ago, worth making a new one." : ".")
    : "A snapshot of Windows settings, drivers and programs to go back to if an update or install breaks something. Windows asks for permission.";
  const auto = $("mt-auto");
  if (document.activeElement !== auto) auto.value = String(m.autoDays || 0);
}

$("mt-scan").onclick = () => send("mtScan");

// Leftovers of removed programs
const lfChecked = new Set();
function renderLeftovers(m) {
  const list = m.leftovers || [];
  [...lfChecked].forEach((p) => { if (!list.some((l) => l.path === p)) lfChecked.delete(p); });
  $("lf-list").innerHTML = list.map((l) => `<label class="lf-row" title="${esc(l.path)}">
      <input type="checkbox" data-path="${esc(l.path)}"${lfChecked.has(l.path) ? " checked" : ""}>
      <span class="app-body">
        <div class="app-name">${esc(l.name)}${l.admin ? '<span class="app-tag" title="Windows asks for permission to move this one">Admin</span>' : ""}</div>
        <div class="app-sub">${esc(l.where)} · last used ${esc(l.lastUsed)}</div>
      </span>
      <span class="app-mem">${size2(l.size)}</span>
      <button class="icon-btn" data-open="${esc(l.path)}" title="Show in Explorer">${icons.folder}</button>
    </label>`).join("");
  const chosen = list.filter((l) => lfChecked.has(l.path));
  $("lf-actions").classList.toggle("hidden", list.length === 0);
  $("lf-summary").textContent = chosen.length
    ? `${chosen.length} selected · ${size2(chosen.reduce((n, l) => n + l.size, 0))}`
    : `${list.length} found · ${size2(list.reduce((n, l) => n + l.size, 0))}`;
  $("lf-recycle").disabled = !!m.busy || chosen.length === 0;
  $("lf-scan").disabled = !!m.busy;
  $("lf-scan").textContent = m.leftoversScanned ? "Scan again" : "Find leftovers";
  $("lf-status").classList.toggle("hidden", !m.leftoverStatus);
  $("lf-status-text").textContent = m.leftoverStatus || "";
}
$("lf-scan").onclick = () => send("lfScan");
$("lf-list").addEventListener("click", (e) => {
  const open = e.target.closest("[data-open]");
  if (open) { e.preventDefault(); send("lfOpen", { path: open.dataset.open }); }
});
$("lf-list").addEventListener("change", (e) => {
  const c = e.target.closest("input[data-path]");
  if (!c) return;
  if (c.checked) lfChecked.add(c.dataset.path); else lfChecked.delete(c.dataset.path);
  if (maint) renderLeftovers(maint);
});
$("lf-recycle").onclick = async () => {
  const paths = [...lfChecked];
  if (paths.length && await ask(`Move ${paths.length} folder${paths.length > 1 ? "s" : ""} to the Recycle Bin?`, "You can restore them from there.", "Move")) send("lfRecycle", { paths });
};
$("mt-clean").onclick = async () => {
  const ids = (maint?.items || []).filter((i) => mtChecked.has(i.id) && !i.blocked).map((i) => i.id);
  if (ids.includes("recycle") && !await ask("Empty the Recycle Bin?", "Recycle Bin is ticked. Emptying it can't be undone.", "Clean and empty", true)) return;
  if (ids.length) send("mtClean", { ids });
};
$("mt-rp").onclick = () => send("mtRestorePoint");
$("mt-auto").addEventListener("change", (e) => send("mtAuto", { days: Number(e.target.value) }));
document.querySelectorAll("[data-tool]").forEach((b) => (b.onclick = () => send("mtTool", { name: b.dataset.tool })));
// Programs kept off the internet (NetBlock.cs)
let nb = null;
function renderNetBlock(m) {
  nb = m;
  $("nb-off").classList.toggle("hidden", !m.firewallOff);
  $("nb-program").disabled = $("nb-folder").disabled = !!m.busy;
  $("nb-list").innerHTML = (m.items || []).map((b) => `<div class="lf-row nb-row" title="${esc(b.path)}">
      <span class="app-body">
        <div class="app-name">${esc(b.name)}${b.grim ? "" : '<span class="app-tag" title="Blocked by another program or script. You can allow it here too.">Not by Grim</span>'}</div>
        <div class="app-sub">${b.folder ? `${b.programs} program${b.programs === 1 ? "" : "s"} · ` : ""}${esc(b.path)}</div>
      </span>
      <button class="btn small" data-allow="${esc(b.path)}" aria-label="Allow ${esc(b.name)}"${m.busy ? " disabled" : ""}>Allow</button>
    </div>`).join("") || '<div class="row row-sub">Nothing is blocked.</div>';
  $("nb-status").classList.toggle("hidden", !m.busy && !m.result);
  $("nb-status-text").textContent = m.busy || m.result || "";
}
$("nb-program").onclick = () => send("nbProgram");
$("nb-folder").onclick = () => send("nbFolder");
$("nb-list").addEventListener("click", (e) => {
  const b = e.target.closest("[data-allow]");
  if (b) send("nbAllow", { path: b.dataset.allow });
});

document.querySelector('[data-page="maint"]').addEventListener("click", () => {
  send("nbShow");
  if (Date.now() - mtScanClick > 30000 && !maint?.busy) { mtScanClick = Date.now(); send("mtScan"); }
});
