// Browsing files on a phone.
"use strict";

// Files on a phone: browse Grim on iPhone's Library and download files (folders come as .zip).
const rf = { peer: null, path: "", entries: [], busy: false, fetching: new Set() };

function rfJoin(folder, name) {
  if (folder.endsWith("/") || folder.endsWith("\\")) return folder + name;
  return folder + (folder.includes("\\") ? "\\" : "/") + name;
}

function rfParent(path) {
  const p = path.replace(/[\\/]+$/, "");
  const i = Math.max(p.lastIndexOf("/"), p.lastIndexOf("\\"));
  if (i <= 0) return path.startsWith("/") && p !== "" ? "/" : "";
  return p.slice(0, i);
}

function openRemoteFiles(peer) {
  rf.peer = peer;
  rf.path = "";
  rf.entries = [];
  rf.fetching.clear();
  $("rf-title").textContent = `Files on ${peer}`;
  $("rf-close").innerHTML = icons.x;
  $("rf").classList.remove("hidden");
  rfLoad("");
}

function closeRemoteFiles() { $("rf").classList.add("hidden"); rf.peer = null; }

function rfLoad(path) {
  rf.busy = true;
  rf.path = path;
  $("rf-path").textContent = path || "/";
  $("rf-note").textContent = "";
  $("rf-list").innerHTML = '<div class="rf-msg">Loading…</div>';
  $("rf-up").disabled = true;
  send("rfList", { name: rf.peer, path });
}

function renderRemoteFiles(m) {
  if (m.peer !== rf.peer) return;
  rf.busy = false;
  rf.path = m.path || "";
  $("rf-path").textContent = rf.path || "/";
  $("rf-up").disabled = !rf.path || rf.path === "/";
  if (m.error) {
    $("rf-list").innerHTML = `<div class="rf-msg err">${esc(m.error)}</div>`;
    return;
  }
  rf.entries = m.entries || [];
  $("rf-note").textContent = m.note || "";
  if (!rf.entries.length) {
    $("rf-list").innerHTML = '<div class="rf-msg">This folder is empty.</div>';
    return;
  }
  $("rf-list").innerHTML = rf.entries.map((e, i) => {
    const target = e.p || rfJoin(rf.path, e.n);
    const when = e.m ? new Date(e.m).toLocaleString([], { dateStyle: "medium", timeStyle: "short" }) : "";
    const sub = e.d ? (when || "Folder") : [size2(e.s || 0), when].filter(Boolean).join(" · ");
    const busy = rf.fetching.has(target);
    return `<div class="rf-row ${e.d ? "folder" : "file"}" data-i="${i}">
      <span class="rf-ico">${e.d ? icons.folder : icons.file}</span>
      <span class="rf-body"><div class="rf-name">${esc(e.n)}</div><div class="row-sub">${esc(sub)}</div></span>
      <button class="btn small" data-get="${i}" ${busy ? "disabled" : ""} title="${e.d ? "Download as .zip" : "Download"}">${busy ? "Asked…" : e.d ? "Download .zip" : "Download"}</button>
    </div>`;
  }).join("");
}

function remoteFetched(m) {
  if (m.peer !== rf.peer) return;
  if (m.error) {
    rf.fetching.delete(m.path);
    $("rf-note").textContent = m.error;
  } else {
    const name = m.path.split(/[\\/]/).pop();
    $("rf-note").textContent = `“${name}” is on its way. It shows in Send › Transfers and lands in your Received folder.`;
  }
  if (!rf.busy) renderRemoteFiles({ peer: rf.peer, path: rf.path, entries: rf.entries, note: $("rf-note").textContent });
}

$("rf-list").addEventListener("click", (e) => {
  const get = e.target.closest("[data-get]");
  const row = e.target.closest(".rf-row");
  if (!row) return;
  const entry = rf.entries[+row.dataset.i];
  if (!entry) return;
  const target = entry.p || rfJoin(rf.path, entry.n);
  if (get) {
    rf.fetching.add(target);
    get.disabled = true;
    get.textContent = "Asked…";
    send("rfFetch", { name: rf.peer, path: target });
  } else if (entry.d && !rf.busy) {
    rfLoad(target);
  }
});
$("rf-up").onclick = () => { if (!rf.busy) rfLoad(rfParent(rf.path)); };
$("rf-refresh").onclick = () => { if (!rf.busy) rfLoad(rf.path); };
$("rf-close").onclick = closeRemoteFiles;
$("rf").addEventListener("click", (e) => { if (e.target.id === "rf") closeRemoteFiles(); });
document.addEventListener("keydown", (e) => { if (e.key === "Escape" && rf.peer) closeRemoteFiles(); });
