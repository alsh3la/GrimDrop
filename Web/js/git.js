// Git.
"use strict";

// MARK: Git

let git = null;
const gitOpenFiles = new Map();     // repo path → files list (null while loading)
let gitFilter = "all";
let gitOpened = 0;
const gitIcons = {
  pull: '<svg viewBox="0 0 24 24"><path d="M12 4v12m0 0-4.5-4.5M12 16l4.5-4.5"/><path d="M5 20h14"/></svg>',
  more: '<svg viewBox="0 0 24 24"><circle cx="5" cy="12" r="1.3"/><circle cx="12" cy="12" r="1.3"/><circle cx="19" cy="12" r="1.3"/></svg>',
  push: '<svg viewBox="0 0 24 24"><path d="M12 20V8m0 0-4.5 4.5M12 8l4.5 4.5"/><path d="M5 4h14"/></svg>',
  branch: '<svg viewBox="0 0 24 24"><circle cx="6" cy="6" r="2"/><circle cx="6" cy="18" r="2"/><circle cx="18" cy="8" r="2"/><path d="M6 8v8M18 10c0 4-6 3-10 6"/></svg>',
};

function gitMatches(r, f) {
  if (f === "behind") return r.behind > 0;
  if (f === "dirty") return r.changed + r.untracked + r.conflicts > 0;
  if (f === "ahead") return r.ahead > 0;
  return true;
}

function renderGit(g) {
  git = g;
  const repos = g.repos || [];
  const behind = repos.filter((r) => r.behind > 0).length;
  const dirty = repos.filter((r) => gitMatches(r, "dirty")).length;
  $("git-version").textContent = g.gitVersion ? `git ${g.gitVersion}` : "";
  $("git-title").textContent = repos.length ? `${repos.length} repositor${repos.length === 1 ? "y" : "ies"}` : "Repositories";
  $("git-summary").textContent = g.gitMissing
    ? "Git isn't installed. Get Git for Windows from git-scm.com."
    : !repos.length
      ? ((g.roots || []).length ? "No repositories found yet." : "Add a folder with your projects to start.")
      : `${behind} can be pulled · ${dirty} with local changes` + (g.checkedAt ? ` · checked ${g.checkedAt}` : "");
  $("git-busy").classList.toggle("hidden", !g.busy);
  $("git-busy-text").textContent = g.busy || "";
  $("git-result").classList.toggle("hidden", !g.result);
  $("git-result-text").textContent = g.result || "";
  $("git-fetch").disabled = !!g.busy || !repos.length;
  $("git-pull").disabled = !!g.busy || !repos.length;
  $("git-pull-label").textContent = behind ? `Pull ${behind}` : "Pull all";

  document.querySelectorAll("#git-filters .chip").forEach((c) => {
    const n = c.dataset.filter === "all" ? repos.length : repos.filter((r) => gitMatches(r, c.dataset.filter)).length;
    c.innerHTML = `${c.dataset.filter === "all" ? "All" : c.dataset.filter === "behind" ? "Can pull" : c.dataset.filter === "dirty" ? "Local changes" : "Not pushed"}<span class="n">${n}</span>`;
    c.classList.toggle("active", c.dataset.filter === gitFilter);
  });

  const q = $("git-search").value.trim().toLowerCase();
  const shown = repos.filter((r) => gitMatches(r, gitFilter) && (!q || r.name.toLowerCase().includes(q) || r.path.toLowerCase().includes(q)));
  $("git-empty").classList.toggle("hidden", shown.length > 0 || !repos.length);
  $("git-empty").textContent = "Nothing here.";
  $("git-repos").innerHTML = shown
    .map((r) => {
      const badges = [];
      if (r.behind) badges.push(`<span class="badge behind" title="New commits on ${esc(r.upstream || "the remote")}">↓ ${r.behind}</span>`);
      if (r.ahead) badges.push(`<span class="badge ahead" title="Commits not pushed yet">↑ ${r.ahead}</span>`);
      if (r.conflicts) badges.push(`<span class="badge conflict">${r.conflicts} conflict${r.conflicts > 1 ? "s" : ""}</span>`);
      const local = r.changed + r.untracked;
      if (local) badges.push(`<span class="badge dirty toggle" data-act="files" title="Show the files">● ${local} changed</span>`);
      if (!badges.length && !r.error) badges.push('<span class="badge clean">up to date</span>');
      const sub = r.lastCommit ? `${esc(r.lastCommit)} · ${esc(r.lastWhen || "")}` : esc(r.path);
      return `<div class="repo" data-path="${esc(r.path)}" title="${esc(r.path)}">
        <div class="repo-body">
          <div class="repo-head">
            <span class="repo-name">${esc(r.name)}</span>
            ${r.branch ? `<span class="branch">${gitIcons.branch}${esc(r.branch)}</span>` : ""}
            ${badges.join("")}
          </div>
          <div class="repo-sub">${sub}</div>
          ${r.error ? `<div class="repo-note err">${esc(r.error)}</div>` : r.note ? `<div class="repo-note">${esc(r.note)}</div>` : ""}
          ${gitOpenFiles.has(r.path) ? `<div class="repo-files">${gitOpenFiles.get(r.path) === null ? "Loading…"
            : gitOpenFiles.get(r.path).length ? gitOpenFiles.get(r.path).map((f) => {
                const c = f.code.trim() || "M";
                const cls = c === "??" || c.includes("A") ? "new" : c.includes("D") ? "del" : "";
                return `<div class="repo-file"><b class="${cls}">${esc(c === "??" ? "new" : c)}</b><span title="${esc(f.path)}">${esc(f.path)}</span></div>`;
              }).join("") : "No local changes."}</div>` : ""}
        </div>
        <div class="repo-actions">
          ${r.busy ? `<span class="spinner"></span><span class="row-sub">${esc(r.busy)}</span>` : ""}
          ${!r.busy && r.behind ? `<button class="btn small primary" data-act="gitPull">${gitIcons.pull}Pull</button>` : ""}
          ${!r.busy && r.ahead && !r.behind ? `<button class="btn small" data-act="gitPush">${gitIcons.push}Push</button>` : ""}
          <button class="icon-btn" data-act="more" title="More">${gitIcons.more}</button>
        </div>
      </div>`;
    })
    .join("");

  $("git-roots").innerHTML = (g.roots || [])
    .map((p) => `<div class="root-row" data-path="${esc(p)}">${icons.folder}<span class="mono">${esc(p)}</span>
      <button class="icon-btn" data-act="remove" title="Remove">${icons.x}</button></div>`)
    .join("");
  $("git-unhide").classList.toggle("hidden", !g.hidden);
  $("git-unhide").textContent = `Show hidden (${g.hidden || 0})`;
  $("git-auto").checked = !!g.autoFetch;
}

$("git-fetch").onclick = () => send("gitFetchAll");
$("git-pull").onclick = () => send("gitPullAll");
$("git-add-root").onclick = () => send("gitAddRoot");
$("git-unhide").onclick = () => send("gitUnhide");
$("git-auto").addEventListener("change", (e) => send("gitAuto", { on: e.target.checked }));
$("git-search").addEventListener("input", () => git && renderGit(git));
$("git-filters").addEventListener("click", (e) => {
  const c = e.target.closest(".chip");
  if (!c) return;
  gitFilter = c.dataset.filter;
  if (git) renderGit(git);
});
$("git-roots").addEventListener("click", (e) => {
  const b = e.target.closest("[data-act=remove]");
  if (b) send("gitRemoveRoot", { path: b.closest(".root-row").dataset.path });
});
$("git-repos").addEventListener("click", (e) => {
  const el = e.target.closest("[data-act]");
  const row = e.target.closest(".repo");
  if (!el || !row) return;
  const path = row.dataset.path;
  if (el.dataset.act === "gitPull") return send("gitPull", { path });
  if (el.dataset.act === "gitPush") return send("gitPush", { path });
  if (el.dataset.act === "files") {
    if (gitOpenFiles.has(path)) gitOpenFiles.delete(path);
    else { gitOpenFiles.set(path, null); send("gitFiles", { path }); }
    return renderGit(git);
  }
  e.stopPropagation();
  const r = (git?.repos || []).find((x) => x.path === path);
  if (!r) return;
  menu.innerHTML = `<div class="menu-title">${esc(r.name)}</div>
    <button data-git="pull">Pull</button>
    ${r.ahead ? '<button data-git="push">Push</button>' : ""}
    ${(r.changed + r.untracked) && r.behind ? '<button data-git="stash">Stash, pull and put changes back</button>' : ""}
    <button data-git="fetch">Fetch</button>
    ${r.changed + r.untracked ? '<button data-git="files">Show changed files</button>' : ""}
    <hr>
    <button data-git="code">Open in VS Code</button>
    ${r.sln ? '<button data-git="vs">Open in Visual Studio</button>' : ""}
    <button data-git="terminal">Open in Terminal</button>
    <button data-git="folder">Show in Explorer</button>
    ${r.web ? '<button data-git="web">Open on GitHub</button>' : ""}
    <hr>
    <button data-git="hide" class="danger">Hide from this list</button>`;
  menu.querySelectorAll("button").forEach((x) =>
    (x.onclick = () => {
      const a = x.dataset.git;
      if (a === "pull") send("gitPull", { path });
      else if (a === "push") send("gitPush", { path });
      else if (a === "stash") send("gitStashPull", { path });
      else if (a === "files") { gitOpenFiles.set(path, null); send("gitFiles", { path }); renderGit(git); }
      else if (a === "fetch") send("gitFetch", { path });
      else if (a === "hide") send("gitHide", { path });
      else send("gitOpen", { path, how: a });
      hideMenu();
    })
  );
  menu.classList.remove("hidden");
  const b = el.getBoundingClientRect();
  menu.style.left = Math.min(b.right - menu.offsetWidth, innerWidth - menu.offsetWidth - 8) + "px";
  menu.style.top = Math.min(b.bottom + 4, innerHeight - menu.offsetHeight - 8) + "px";
});
document.querySelector('[data-page="git"]').addEventListener("click", () => {
  if (Date.now() - gitOpened > 60000 && !git?.busy) { gitOpened = Date.now(); send("gitRefresh"); }
});
