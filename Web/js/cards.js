// What Home's cards show. The graphics card, PC, devices, displays, recent files and Keep awake are drawn by the pages they came from
// (js/home.js, js/settings.js) and Music by js/music.js; this draws the rest. Which cards there are and where: js/board.js.
"use strict";

let hcWeek = null, hcDrives = null;       // null until Grim has answered
let hcAsked = { inWeek: 0, flDrives: 0 };

/** A line in a card. `data` says what a click does; without it the line is only text. */
function hcLine(icon, name, sub, right = "", data = "") {
  const inside = `${icon}<span class="ln-t"><b dir="auto">${name}</b><small dir="auto">${sub}</small></span>${right ? `<span class="v">${right}</span>` : ""}`;
  return data ? `<button class="ln" ${data}>${inside}</button>` : `<div class="ln">${inside}</div>`;
}
/** Draws a card's lines, or says why there are none. */
function hcRows(id, lines, none) {
  const el = $(`hc-${id}`);
  muHtml(el, lines.join("") || `<div class="hc-none">${none}</div>`);
  hbFit(id);
  return el;
}

const HC_DRAW = {
  countdowns() {
    const now = Date.now(), next = cd.events.filter((e) => cdDate(e) > now).sort((a, b) => cdDate(a) - cdDate(b)).slice(0, 8);
    cdPaint(hcRows("countdowns", next.map((e) => hcLine(`<span class="hc-emoji" data-c="${esc(e.accentHex || "")}">${cdIcon(e.emoji)}</span>`, esc(e.title), cdLong.format(cdDate(e)), cdPill(e, now), 'data-hgo="countdowns"')), "Nothing coming up. Add a countdown on its page."));
  },
  game() {
    const all = (library?.games || []).filter((g) => !g.hidden), g = [...all].sort((a, b) => !!b.playing - !!a.playing || (b.played || 0) - (a.played || 0))[0];
    const picture = g && (g.art?.banner || g.art?.background || g.art?.cover);
    muHtml($("hc-game"), g ? `<div class="hc-art">${picture ? `<img alt="" src="${esc(picture.url)}">` : g.icon ? `<img class="small" alt="" src="${esc(g.icon)}">` : GAME_PAD}
        <div><span class="ln-t"><b dir="auto">${esc(g.name)}</b><small>${g.playing ? "Playing now" : g.played ? `Played ${gamePlayed(g.played)}` : "Not played yet"}</small></span>
        ${g.playing ? "" : `<button class="btn primary" data-hplay="${esc(g.key)}">${playIcon}Play</button>`}</div></div>`
      : `<div class="hc-none">${library?.scanned ? "No games found on this PC." : "Looking for your games…"}</div>`);
  },
  internet() {
    const days = hcWeek || [], today = days.at(-1), most = Math.max(1, ...days.map((d) => d.received + d.sent));
    const drawn = muHtml($("hc-internet"), !hcWeek ? "" : !today ? '<div class="hc-none">Windows has no numbers for this week.</div>'
      : `<div class="hc-in"><div class="hc-two"><div><b>${size2(today.received)}</b><span>Down today</span></div><div><b>${size2(today.sent)}</b><span>Up today</span></div></div>
        <div class="vbars">${days.map((d) => { const at = new Date(d.day); return `<div title="${size2(d.received + d.sent)} on ${at.toLocaleDateString("en-GB", { weekday: "long" })}"><i></i>${at.toLocaleDateString("en-GB", { weekday: "short" })}</div>`; }).join("")}</div></div>`);
    if (drawn) $("hc-internet").querySelectorAll(".vbars i").forEach((bar, i) => { bar.style.height = `${Math.max(2, ((days[i].received + days[i].sent) / most) * 100)}%`; });
  },
  storage() {
    const el = hcRows("storage", (hcDrives || []).map((d) => `<div class="hc-drive"><div><b>${esc(d.label ? `${d.label} (${d.name})` : d.name)}</b><span>${size2(d.free)} free</span></div><div class="bar"><i></i></div></div>`), hcDrives ? "No drives found." : "");
    el.querySelectorAll(".bar > i").forEach((bar, i) => {
      const used = 1 - hcDrives[i].free / hcDrives[i].total;
      bar.style.width = `${used * 100}%`;
      bar.classList.toggle("full", used > 0.9);
    });
  },
  clip() {
    hcRows("clip", (state?.clips || []).slice(0, 12).map((c) => hcLine(icons.copy, esc(c.text.trim().slice(0, 120)), esc(c.from), "", `data-hclip="${esc(c.id)}" title="Copy it again"`)), "What you copy shows up here.");
  },
  git() {
    const changes = (r) => r.changed + r.untracked + r.conflicts;
    hcRows("git", [...(git?.repos || [])].sort((a, b) => !!changes(b) - !!changes(a) || b.behind - a.behind || b.ahead - a.ahead || a.name.localeCompare(b.name)).slice(0, 12).map((r) =>
      hcLine(gitIcons.branch, esc(r.name), changes(r) ? `${changes(r)} changed file${changes(r) === 1 ? "" : "s"}` : r.behind ? "New commits to pull" : r.ahead ? "Commits to push" : "Up to date", esc(r.branch || ""), 'data-hgo="git"')),
      git?.gitMissing ? "Git isn't installed." : "No repositories yet. Add a folder on the Git page.");
  },
  wish() {
    // The lowest price ever first, then the cheapest.
    const lowest = (g) => { const p = g.price, now = p?.stores ?? p?.keyshops, low = p?.stores != null ? p?.storesLow : p?.keyshopsLow; return now != null && low != null && +now <= +low; };
    hcRows("wish", [...wishlist.games].sort((a, b) => lowest(b) - lowest(a) || (wishCost(a) === wishCost(b) ? 0 : wishCost(a) - wishCost(b)) || a.name.localeCompare(b.name)).slice(0, 12).map((g) =>
      hcLine(HB_ICONS.tag, esc(g.name), lowest(g) ? '<span class="wl-low">Lowest price ever</span>' : g.coming ? "Not out yet" : g.price ? (g.price.stores == null ? "Key shops only" : "In the stores") : "No price yet", g.price ? wishMoney(g.price, wishCost(g)) : "", "data-hwish")),
      "Your wishlist is empty. Add games under Games › Wishlist.");
  },
  mic() {
    const none = !mic || mic.count === 0, b = $("hc-mic");
    $("hc-mic-text").textContent = none ? "No microphone found" : mic.muted ? "Your mic is muted" : "Your mic is on";
    b.disabled = none;
    b.classList.toggle("danger", !none && mic.muted);
    b.querySelector("span").textContent = !none && mic.muted ? "Unmute" : "Mute";
  },
  capture() {
    const phase = cp?.phase || "off", live = phase === "on" || phase === "countdown", busy = phase === "saving" || phase === "starting";
    muHtml($("hc-capture"), `<button class="btn" data-hcap="shot">${hbIcon("camera")}Screenshot</button>${live ? `<button class="btn danger" data-hcap="stop">${phase === "on" ? "Stop and save" : "Cancel"}</button>`
      : `<button class="btn" data-hcap="record"${busy || !cp?.supported ? " disabled" : ""}><i class="hc-rec"></i>${busy ? { saving: "Saving…", starting: "Starting…" }[phase] : "Record the screen"}</button>`}`);
  },
};
HC_DRAW.remote = () => {
  const on = !!rc?.on, link = rc?.links[0], who = rc?.guests || [];
  muHtml($("hc-remote"), !rc ? "" : !rc.version ? '<span>See and control this PC from your iPhone.</span><button class="btn" data-hgo="remote">Set it up</button>'
    : `${link ? `<div class="rc-qr hc-qr">${qrSvg(link.qr)}</div>` : ""}<span dir="auto">${who.length ? `${esc(who[0].name)}${who.length > 1 ? ` and ${who.length - 1} more` : ""} connected` : rc.busy ? esc(RC_BUSY[rc.busy]) : on ? (link ? "On, nobody is connected" : "On, but there is no address yet") : rc.paused ? "Paused while you play" : "Off"}</span>
      <button class="btn${on ? " danger" : ""}" data-hrc="${on ? "off" : "on"}"${rc.busy ? " disabled" : ""}>${on ? "Turn off" : "Turn on"}</button>`);
};
/* Which messages change which cards */
const HC_FROM = { state: ["clip"], countdowns: ["countdowns"], games: ["game"], git: ["git"], wishlist: ["wish"], mic: ["mic"], capture: ["capture"], remote: ["remote"], internetWeek: ["internet"], drives: ["storage"] };

function drawHomeCards(type) { if (onHome()) for (const id of HC_FROM[type] || []) if (hbHas(id)) HC_DRAW[id](); }
function homeCardCame(m) { if (m.type === "drives") hcDrives = m.drives; else hcWeek = m.days || []; }

/** Home came into view, or its cards changed. */
function homeCardsShown() {
  if (!onHome()) return;
  for (const id of Object.keys(HC_DRAW)) if (hbHas(id)) HC_DRAW[id]();
  for (const [cmd, id] of [["inWeek", "internet"], ["flDrives", "storage"]])
    if (hbShows(id) && Date.now() - hcAsked[cmd] > 60_000) { hcAsked[cmd] = Date.now(); send(cmd); }
}
document.addEventListener("visibilitychange", homeCardsShown);
setInterval(() => { if (!document.hidden) homeCardsShown(); }, 300_000);
setInterval(() => { if (hbShows("countdowns")) HC_DRAW.countdowns(); }, 1000);

$("hc-mic").onclick = () => send("micToggle");
board.addEventListener("click", (e) => {
  const b = e.target.closest("button");
  if (!b || hb.editing) return;
  if ("hplay" in b.dataset) send("gamesPlay", { key: b.dataset.hplay });
  else if ("hclip" in b.dataset) { send("clipCopy", { id: b.dataset.hclip }); toast("Copied"); }
  else if ("hwish" in b.dataset) { goTo("games"); gamesTab("wishlist"); }
  else if (b.dataset.hcap === "shot") send("cpShoot", { whole: false });
  else if (b.dataset.hcap === "record") send("cpRecord", { whole: false });
  else if (b.dataset.hcap === "stop") send("cpStop");
  else if ("hrc" in b.dataset) send("rcTurn", { on: b.dataset.hrc === "on" });
});

homeCardsShown();
