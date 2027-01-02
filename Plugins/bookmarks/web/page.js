// The Bookmarks page (Bookmarks.cs): a browser's bookmarks file, what's wrong with it, and the new one. Grim gives `grim` and puts page.html in place first.
let grim, send, esc;
const $ = (id) => document.getElementById(id);
const html = (el, text) => { if (el.bmWas !== text) el.innerHTML = el.bmWas = text; };
const show = (el, on) => el.classList.toggle("hidden", !on);
const many = (n, one, more = one + "s") => `${Number(n).toLocaleString("en")} ${n === 1 ? one : more}`;

let bm = null, bmTab = "all", bmRows = [], bmTotal = 0, bmEdit = 0, bmFoldersWas = null, bmAsked = 0;

const HOW = [
  ["Chrome, Edge, Brave, Opera", "Open the bookmark manager (Ctrl + Shift + O), press the three dots, then Export.", "To bring the new file in: the same menu, Import. Then delete the old folders."],
  ["Firefox", "Open the library (Ctrl + Shift + O), press Import and Backup, then Export Bookmarks to HTML.", "To bring the new file in: the same menu, Import Bookmarks from HTML."],
  ["Safari", "On your Mac press File, Export, Bookmarks. Send the file to this PC.", "To bring the new file in: File, Import From, Bookmarks HTML File."],
];
const TABS = [["all", "All", (f) => f.links], ["dead", "Don't work", (f) => f.states.dead], ["unsure", "Not sure", (f) => f.states.unsure], ["moved", "Moved", (f) => f.moved], ["copies", "Duplicates", (f) => f.copies],
  ["changed", "Changed", null], ["out", "Left out", (f) => f.links - f.left], ["trees", "Before and after", null]];
const STATES = { ok: ["Works", "ok"], moved: ["Moved", "warn"], dead: ["Doesn't work", "bad"], unsure: ["Not sure", "warn"], skipped: ["Not checked", ""] };

// MARK: Above the list

function aiPart(ai) {
  if (ai.fetching) return `<p>The AI is being downloaded: ${Math.round(ai.progress * 100)}%</p><div class="btn-row"><button class="btn small" data-bm-ai-stop>Stop</button></div>`;
  const here = [...ai.ollama.filter((m) => m.tools !== false || m.id === ai.model).map((m) => [m.id, `${m.name} (Ollama)`]), ...ai.models.filter((m) => m.here).map((m) => [m.id, m.name])];
  const get = `<div class="btn-row">${ai.models.filter((m) => !m.here && !m.other).map((m) => `<button class="btn small" data-bm-get="${esc(m.id)}">Download ${esc(m.name)}, ${Number(m.gigabytes)} GB</button>`).join("")}</div>`;
  const games = `<label class="bm-option"><input type="checkbox" class="switch" id="bm-games"${ai.inGames ? " checked" : ""}><span>Let it work while a game runs</span></label>`;
  return (ai.problem ? `<p class="bm-bad">${esc(ai.problem)}</p>` : "") + (here.length
    ? `<label class="bm-ai"><span>The AI on this PC that sorts</span><select class="select" id="bm-model">${ai.ready ? "" : '<option value="">Choose one</option>'}${here.map(([id, name]) => `<option value="${esc(id)}"${ai.ready && ai.model === id ? " selected" : ""}>${esc(name)}</option>`).join("")}</select></label>${games}`
    : `<p>Sorting needs an AI on this PC. It's free, downloaded once, and your bookmarks stay here. Everything else works without it.</p>${{ looking: "<p>Looking for models in Ollama…</p>", opening: "<p>Opening Ollama to see which models you have…</p>", closed: '<p>Ollama is on this PC, but it doesn\'t answer.</p><div class="btn-row"><button class="btn small" data-bm-look>Open Ollama</button></div>' }[ai.place]
      ?? '<p>Do you have a model in Ollama? Open Ollama, and it shows here.</p><div class="btn-row"><button class="btn small" data-bm-look>Look again</button></div>'}${get}`);
}

function renderAll(m) {
  bm = m;
  const f = m.file, busy = m.busy !== "", part = m.total ? m.done / m.total : null;
  show($("bm-problem"), m.problem); $("bm-problem").textContent = m.problem;
  show($("bm-none"), !f); show($("bm-work"), f); show($("bm-save"), f);
  if (!f) return;
  $("bm-name").textContent = f.name;
  $("bm-size").textContent = `${many(f.links, "link")} in ${many(f.folders, "folder")}`;
  $("bm-left").textContent = f.left.toLocaleString("en");
  $("bm-close").disabled = busy;

  const s = f.states, checking = m.busy === "check", none = s.none ?? 0;
  $("bm-check-text").textContent = checking ? (m.done < m.total ? `${m.done} of ${many(m.total, "link")} checked. You can go on with something else.` : "Looking for saved copies of the dead ones.")
    : f.checkedAt && !none ? `Checked ${f.checkedAt}. Sites that don't let programs look are “Not sure”: open those yourself.`
    : none < f.links ? `${many(none, "link")} still to check.` : "Grim asks each site whether the page is still there. Only the addresses leave this PC, each to its own site.";
  html($("bm-counts"), ["ok", "moved", "dead", "unsure", "skipped"].filter((k) => s[k]).map((k) => `<span class="bm-state ${STATES[k][1]}">${STATES[k][0]} ${Number(s[k]).toLocaleString("en")}</span>`).join(""));
  const bar = (el, on) => { show(el, on); if (part === null) el.removeAttribute("value"); else el.value = part; };
  bar($("bm-check-bar"), checking);
  $("bm-check").textContent = none === f.links ? "Check all links" : none ? "Check the rest" : "Check them again";
  show($("bm-check"), !checking); $("bm-check").disabled = busy;
  show(document.querySelector("#bm-check ~ [data-bm-stop]"), checking);
  html($("bm-bulk"), checking ? "" : [
    f.saved && `<button class="btn small" data-bm-all="deadSaved">Use the saved copies (${f.saved})</button>`, f.dead && `<button class="btn small" data-bm-all="deadOut">Leave the dead ones out (${f.dead})</button>`,
    f.moved && `<button class="btn small" data-bm-all="useMoved">Use the new addresses (${f.moved})</button>`].filter(Boolean).join(""));

  $("bm-copies-text").textContent = f.copies ? `${many(f.copies, "extra copy", "extra copies")} of links you have somewhere else. The one on your bar or in a folder stays.` : "Each link is there only once.";
  $("bm-copies").checked = f.noCopies; $("bm-copies").disabled = !f.copies; $("bm-copies-show").disabled = !f.copies;

  const sorting = m.busy === "sort", thinking = m.busy === "folders";
  html($("bm-ai"), aiPart(m.ai));
  show($("bm-folders-box"), m.ai.ready);
  const names = m.newFolders.join("\n");
  if (names !== bmFoldersWas) { bmFoldersWas = names; if (names) $("bm-folders").value = names; }
  document.querySelectorAll("[data-bm-option]").forEach((x) => { x.checked = m.options[x.dataset.bmOption]; x.disabled = busy; });
  $("bm-folders").disabled = busy;
  bar($("bm-sort-bar"), sorting || thinking);
  $("bm-sort-text").textContent = sorting ? `${m.done} of ${many(m.total, "link")} sorted.` : thinking ? "The AI looks at your links." : f.sorted ? `${many(f.sorted, "link")} sorted${f.unsorted ? `, ${f.unsorted} of them into “Unsorted”` : ""}. Nothing is saved yet, so look at it below.` : "";
  show($("bm-sort-text"), $("bm-sort-text").textContent);
  show($("bm-suggest"), m.ai.ready && !sorting && !thinking); show($("bm-sort"), m.ai.ready && !sorting && !thinking);
  $("bm-suggest").disabled = busy; $("bm-suggest").classList.toggle("primary", !$("bm-folders").value.trim());
  $("bm-sort").disabled = busy || !$("bm-folders").value.trim();
  show(document.querySelector("#bm-sort ~ [data-bm-stop]"), sorting || thinking);
  $("bm-titles").disabled = busy; show($("bm-unsort"), f.sorted || f.titles); $("bm-unsort").disabled = busy;

  html($("bm-tabs"), TABS.map(([id, name, n]) => `<button class="tab${id === bmTab ? " active" : ""}" role="tab" aria-selected="${id === bmTab}" data-tab="${id}">${name}${n && n(f) ? ` <small>${n(f).toLocaleString("en")}</small>` : ""}</button>`).join(""));
  html($("bm-places"), [...new Set([...m.newFolders, ...f.all])].map((x) => `<option value="${esc(x)}"></option>`).join(""));
  if (!bmAsked) load();
}

// MARK: The list

function load(from = 0) {
  if (!bm?.file) return;
  bmAsked = 1;
  show($("bm-trees"), bmTab === "trees"); show($("bm-list"), bmTab !== "trees"); show($("bm-q"), bmTab !== "trees"); if (bmTab === "trees") show($("bm-more"), false);
  if (bmTab === "trees") send("trees"); else send("rows", { tab: bmTab, words: $("bm-q").value, from });
}

function row(r) {
  const [says, how] = STATES[r.state] ?? [], open = (url, text) => `<button class="link" data-bm-open="${esc(url)}" dir="ltr">${esc(text ?? url)}</button>`;
  const does = (what, text) => `<button class="btn small" data-bm-do="${what}">${text}</button>`;
  if (bmEdit === r.id) return `<div class="bm-row" data-id="${r.id}"><form class="bm-edit">
    <label>Title<input type="text" class="search" name="title" dir="auto" maxlength="300" value="${esc(r.title)}"></label><label>Address<input type="text" class="search" name="url" maxlength="4000" spellcheck="false" value="${esc(r.url)}"></label>
    <label>Folder<input type="text" class="search" name="folder" dir="auto" maxlength="300" list="bm-places" value="${esc(r.folder)}"></label><div class="btn-row"><button class="btn small primary">Keep</button><button type="button" class="btn small" data-bm-do="cancel">Cancel</button></div></form></div>`;
  const changed = r.was !== null || r.wasUrl !== null || r.wasFolder !== null;
  return `<div class="bm-row${r.leftOut ? " out" : ""}" data-id="${r.id}"><div class="bm-main">
    <div class="row-title" dir="auto">${esc(r.title || r.url)}</div>${r.was !== null ? `<div class="bm-was" dir="auto">Was: ${esc(r.was)}</div>` : ""}
    ${open(r.url)}${r.wasUrl !== null ? `<div class="bm-was">Was: <span dir="ltr">${esc(r.wasUrl)}</span></div>` : ""}
    <div class="bm-where" dir="auto">${esc(r.folder || "Not in a folder")}${r.wasFolder !== null ? ` <span class="bm-was">was in ${esc(r.wasFolder || "no folder")}</span>` : ""}</div>
    ${r.copyOf !== null ? `<div class="bm-was">Also in ${esc(r.copyOf || "no folder")}</div>` : ""}</div>
    <div class="bm-side">${says ? `<span class="bm-state ${how}">${says}</span>` : ""}${r.leftOut ? '<span class="bm-state">Left out</span>' : ""}${r.why ? `<small>${esc(r.why)}</small>` : ""}</div>
    <div class="btn-row">${r.moved ? `<button class="btn small" data-bm-use="${esc(r.moved)}" title="${esc(r.moved)}">Use the new address</button>` : ""}${r.state === "dead" && r.saved && r.url !== r.saved ? `<button class="btn small" data-bm-use="${esc(r.saved)}">Use the saved copy</button>` : ""}
      ${r.state === "dead" || r.state === "unsure" ? (r.finding ? '<button class="btn small" disabled>Searching…</button>' : does("alike", "Find similar sites")) : ""}${does("edit", "Edit")}${r.leftOut ? does("in", "Keep it") : does("out", "Leave out")}${changed ? does("undo", "Undo") : ""}</div>
    ${r.others.length ? `<div class="bm-others">${r.others.map((o, n) => `<div><div><b dir="auto">${esc(o.title)}</b>${open(o.url)}<small dir="auto">${esc(o.about)}</small></div><button class="btn small" data-bm-other="${n}">Use this one</button></div>`).join("")}</div>` : ""}</div>`;
}

function draw() {
  html($("bm-list"), bmRows.map(row).join("") || `<div class="bm-nothing">${$("bm-q").value.trim() ? "Nothing with these words." : bmTab === "dead" && bm?.file?.states.none ? "Check the links first." : "Nothing here."}</div>`);
  show($("bm-more"), bmTab !== "trees" && bmRows.length < bmTotal);
  $("bm-more").textContent = `Show more (${(bmTotal - bmRows.length).toLocaleString("en")} left)`;
}

function message(m) {
  if (m.type === "all") renderAll(m);
  else if (m.type === "stale") { if (!bmEdit) load(); }
  else if (m.type === "rows" && m.tab === bmTab) { bmRows = m.from ? [...bmRows, ...m.rows] : m.rows; bmTotal = m.total; draw(); }
  else if (m.type === "row") { const at = bmRows.findIndex((r) => r.id === m.row.id); if (at >= 0) { bmRows[at] = m.row; draw(); } }
  else if (m.type === "trees") for (const [id, tree] of [["bm-before", m.before], ["bm-after", m.after]])
    html($(id), tree.map((f) => `<div class="bm-folder d${Math.min(f.depth, 6)}"><span dir="auto">${esc(f.name || "No name")}</span><small>${f.links}</small></div>`).join("") || '<div class="bm-nothing">Empty</div>');
  else if (m.type === "saved") {
    show($("bm-saved"), true);
    $("bm-saved-title").textContent = `${m.name} is saved with ${many(m.links, "link")}`;
    $("bm-saved-text").textContent = m.page ? "Open it in any browser to search all your bookmarks. It works without internet." : "Now import it in your browser. Browsers add to what is there, so delete the old bookmarks after you have seen the new ones.";
  }
}

// MARK: What you press

export default function (g, root) {
  grim = g; ({ send, esc } = g);
  $("bm-how").innerHTML = HOW.map(([who, out, back]) => `<div class="card"><h3>${who}</h3><p>${out}</p><p>${back}</p></div>`).join("");
  const all = (what, data) => { send(what, data); load(); };
  const sort = async () => { if (!bm.file.sorted || await grim.confirm("Sort again?", "The folders and titles you have now in the new file are made again.", "Sort again")) send("sort", { folders: $("bm-folders").value }); };
  Object.entries({
    "bm-pick": () => send("pick"), "bm-file": () => send("save", { as: "file" }), "bm-page": () => send("save", { as: "page" }), "bm-check": () => send("check"), "bm-suggest": () => send("folders"), "bm-sort": sort,
    "bm-titles": () => all("tidyTitles"), "bm-unsort": () => all("undoSort"), "bm-copies-show": () => go("copies"), "bm-more": () => load(bmRows.length), "bm-saved-ok": () => show($("bm-saved"), false),
    "bm-close": async () => { if (await grim.confirm("Choose another file?", "What you changed here and didn't save is forgotten.", "Another file")) { bmAsked = 0; bmRows = []; bmFoldersWas = null; $("bm-folders").value = ""; show($("bm-saved"), false); send("close"); } },
  }).forEach(([id, run]) => { $(id).onclick = run; });
  const go = (tab) => { bmTab = tab; bmEdit = 0; bmRows = []; if (bm) renderAll(bm); load(); };
  $("bm-tabs").addEventListener("click", (e) => { const t = e.target.closest(".tab"); if (t) go(t.dataset.tab); });
  let typing;
  $("bm-q").addEventListener("input", () => { clearTimeout(typing); typing = setTimeout(load, 150); });
  $("bm-folders").addEventListener("input", () => { $("bm-sort").disabled = !$("bm-folders").value.trim(); });
  $("bm-copies").addEventListener("change", (e) => all("copies", { on: e.target.checked }));
  document.querySelectorAll("[data-bm-option]").forEach((x) => x.addEventListener("change", () => send("option", { key: x.dataset.bmOption, on: x.checked })));
  root.addEventListener("change", (e) => {
    if (e.target.id === "bm-model" && e.target.value) send("aiSet", { key: "model", text: e.target.value });
    else if (e.target.id === "bm-games") send("aiSet", { key: "inGames", on: e.target.checked });
  });
  root.addEventListener("submit", (e) => { e.preventDefault(); const id = bmEdit, x = new FormData(e.target); bmEdit = 0; send("edit", { id, title: x.get("title"), url: x.get("url"), folder: x.get("folder") }); });
  root.addEventListener("click", (e) => {
    const b = e.target.closest("button");
    if (!b) return;
    const d = b.dataset, id = Number(b.closest("[data-id]")?.dataset.id), r = bmRows.find((x) => x.id === id);
    if ("bmStop" in d) send("stop");
    else if ("bmLook" in d) send("aiLook");
    else if ("bmAiStop" in d) send("aiFetchStop");
    else if (d.bmGet) send("aiFetch", { id: d.bmGet });
    else if (d.bmAll) all(d.bmAll);
    else if (d.bmOpen) send("open", { url: d.bmOpen });
    else if (d.bmUse) send("use", { id, url: d.bmUse });
    else if (d.bmOther) { const o = r.others[d.bmOther]; send("use", { id, url: o.url, title: o.title }); }
    else if (d.bmDo === "edit") { bmEdit = id; draw(); document.querySelector(".bm-edit input").focus(); }
    else if (d.bmDo === "cancel") { bmEdit = 0; draw(); }
    else if (d.bmDo === "out" || d.bmDo === "in") send("out", { id, on: d.bmDo === "out" });
    else if (d.bmDo) send(d.bmDo, { id });
  });
  return { message, shown() { send("show"); } };
}
