// Countdowns: the list shared with Grim on iPhone, its month, and the editor. Same rules as CountdownEvent.swift.
"use strict";

let cd = { events: [], peers: [], alerts: true };
let cdFilter = "upcoming", cdDay = null, cdMonth = null, cdDraft = null;

const CD_EPOCH = Date.UTC(2001, 0, 1);                       // Swift's dates: seconds since 2001
const cdDate = (e) => new Date(CD_EPOCH + e.targetDate * 1000);
const cdSeconds = (date) => (date.getTime() - CD_EPOCH) / 1000;
const CD_DAY = 86400e3;
const cdFmt = (options) => new Intl.DateTimeFormat("en-GB", options);
const cdLong = cdFmt({ weekday: "short", day: "numeric", month: "short", year: "numeric" });
const cdMonthName = cdFmt({ month: "long", year: "numeric" });
const cdTime = new Intl.DateTimeFormat(undefined, { hour: "numeric", minute: "2-digit" });

// MARK: Hijri (Umm al-Qura, like the iPhone)

const cdHijriFmt = new Intl.DateTimeFormat("en-u-ca-islamic-umalqura-nu-latn", { day: "numeric", month: "numeric", year: "numeric" });
const CD_HIJRI = ["Muharram", "Safar", "Rabi I", "Rabi II", "Jumada I", "Jumada II", "Rajab", "Shaban", "Ramadan", "Shawwal", "Dhu al-Qidah", "Dhu al-Hijjah"];
function cdHijri(date) {
  const p = Object.fromEntries(cdHijriFmt.formatToParts(date).map((x) => [x.type, parseInt(x.value, 10)]));
  return { y: p.year, m: p.month, d: p.day };
}
const cdHijriText = (date) => { const h = cdHijri(date); return `${h.d} ${CD_HIJRI[h.m - 1]} ${h.y} AH`; };
/** The local day (at noon) of a Hijri date. Day 30 of a 29-day month becomes the 29th. */
function cdFromHijri(y, m, d) {
  const want = y * 10000 + m * 100 + d;
  const about = new Date(622, 6, 16, 12);
  about.setDate(about.getDate() + Math.round((y - 1) * 354.36708 + (m - 1) * 29.5306 + d - 1));
  about.setDate(about.getDate() - 6);
  let last = null;
  for (let i = 0; i < 13; i++) {
    const h = cdHijri(about), have = h.y * 10000 + h.m * 100 + h.d;
    if (have === want) return about;
    if (have > want) return last || about;
    last = new Date(about);
    about.setDate(about.getDate() + 1);
  }
  return last;
}
const CD_PRESETS = [["Ramadan", 9, 1, "🌙"], ["Eid al-Fitr", 10, 1, "🎉"], ["Day of Arafah", 12, 9, "🤲"], ["Eid al-Adha", 12, 10, "🕋"], ["Islamic New Year", 1, 1, "✨"], ["Ashura", 1, 10, "⭐"]];

// MARK: Icons: an emoji, "num:30", or an iPhone symbol "sf:gift" shown as the nearest emoji

const CD_SF = { "birthday.cake": "🎂", gift: "🎁", "party.popper": "🎉", airplane: "✈️", car: "🚗", tram: "🚆", "bed.double": "🛏️", heart: "❤️", graduationcap: "🎓",
  briefcase: "💼", book: "📚", laptopcomputer: "💻", trophy: "🏆", "figure.run": "🏃", dumbbell: "🏋️", gamecontroller: "🎮", "music.note": "🎵", film: "🎬", camera: "📷",
  house: "🏠", pawprint: "🐾", leaf: "🌱", "moon.stars": "🌙", star: "⭐", bell: "🔔", flag: "🚩", "mappin.and.ellipse": "📍", cart: "🛒", creditcard: "💳", stethoscope: "🩺" };
const CD_ICONS = ["🎉", "🎂", "🎁", "🥳", "✈️", "🏖️", "🧳", "🚗", "🏔️", "❤️", "💍", "💐", "🎓", "📚", "📝", "💼", "⏰", "📅", "🏆", "⚽", "🏃", "🎮", "🎬", "🎤", "🕌", "🌙", "🕋", "🤲", "🏠", "🔑", "🩺", "👶", "🐱", "🚀", "☀️", "🔥"];
function cdIcon(raw) {
  const s = raw || "🎉";
  if (/^num:\d+$/.test(s)) return `<span class="cd-num">${esc(s.slice(4))}</span>`;
  return s.startsWith("sf:") ? CD_SF[s.slice(3)] || "⏳" : esc(s);
}

const CD_COLORS = [["theme", "Grim’s accent color"], ["#94A3B8", "Slate"], ["#60A5FA", "Blue"], ["#38BDF8", "Sky"], ["#2DD4BF", "Teal"], ["#4ADE80", "Mint"], ["#FBBF24", "Amber"], ["#D6C7A1", "Sand"]];
const cdColor = (hex) => (/^#[0-9a-f]{6}$/i.test(hex || "") && hex.toUpperCase() !== "#7B6FFF" ? hex : "var(--lilac)");
/** The page's rules allow no style="" in markup, so colours are set after it's drawn. */
const cdPaint = (root) => root.querySelectorAll("[data-c]").forEach((n) => n.style.setProperty("--c", cdColor(n.dataset.c)));

// MARK: Texts

function cdRepeatLabel(e) {
  if (e.hijriYearly) return "Every Hijri year";
  const n = e.repeatDays || 0;
  if (n < 1) return "";
  return { 1: "Every day", 7: "Every week", 14: "Every 2 weeks", 365: "Every year" }[n] || (n % 7 === 0 && n <= 70 ? `Every ${n / 7} weeks` : `Every ${n} days`);
}
function cdPill(e, now) {
  const left = cdDate(e) - now;
  if (left <= 0) return "Done";
  const s = Math.floor(left / 1000), two = (n) => String(n).padStart(2, "0"), days = Math.floor(s / 86400);
  if (days < 1) return `${two(Math.floor(s / 3600))}:${two(Math.floor((s % 3600) / 60))}:${two(s % 60)}`;
  return `${days} ${days === 1 ? "day" : "days"}`;
}
function cdMilestone(e, now) {
  const target = cdDate(e), made = e.createdAt == null ? null : CD_EPOCH + e.createdAt * 1000;
  if (target <= now) return "";
  const hits = [];
  if (made != null && target - made >= 2 * CD_DAY) hits.push([made + (target - made) / 2, "Halfway there"]);
  if (target - 100 * CD_DAY > (made ?? -Infinity)) hits.push([target - 100 * CD_DAY, "Under 100 days"]);
  if (target - 7 * CD_DAY > (made ?? -Infinity)) hits.push([target - 7 * CD_DAY, "Final week"]);
  return hits.filter((h) => h[0] <= now).sort((a, b) => a[0] - b[0]).pop()?.[1] || "";
}
const cdSub = (e) => [`${cdLong.format(cdDate(e))}, ${cdTime.format(cdDate(e))}`, e.hijri ? cdHijriText(cdDate(e)) : "", cdRepeatLabel(e), (e.category || "").trim()].filter(Boolean).map(esc).join("<i></i>");
const cdSame = (a, b) => a.toDateString() === b.toDateString();

// MARK: Page

function renderCountdowns(m) {
  if (m) cd = { events: m.events || [], peers: m.peers || [], alerts: m.alerts !== false };
  const now = Date.now();
  const byDate = (a, b) => a.targetDate - b.targetDate;
  const upcoming = cd.events.filter((e) => cdDate(e) > now).sort(byDate);
  const past = cd.events.filter((e) => cdDate(e) <= now).sort((a, b) => -byDate(a, b));

  const next = upcoming[0];
  $("cd-hero").classList.toggle("hidden", !next);
  if (next) {
    $("cd-hero").dataset.id = next.id;
    $("cd-hero-icon").innerHTML = cdIcon(next.emoji);
    $("cd-hero-title").textContent = next.title;
    $("cd-hero-sub").innerHTML = cdSub(next);
    $("cd-hero").style.setProperty("--c", cdColor(next.accentHex));
  }

  document.querySelectorAll("#cd-filter .tab").forEach((t) => t.classList.toggle("active", t.dataset.filter === cdFilter && !cdDay));
  $("cd-n-upcoming").textContent = upcoming.length || "";
  $("cd-n-past").textContent = past.length || "";
  $("cd-day").classList.toggle("hidden", !cdDay);
  if (cdDay) $("cd-day-text").textContent = cdLong.format(cdDay);

  const list = cdDay ? [...upcoming, ...past].filter((e) => cdSame(cdDate(e), cdDay)).sort(byDate)
    : cdFilter === "past" ? past : cdFilter === "all" ? [...upcoming, ...past] : upcoming;
  let month = null, html = "";
  for (const e of list) {
    const name = cdMonthName.format(cdDate(e));
    if (name !== month) { html += `${month ? "</div>" : ""}<div class="section-label">${esc(name)}</div><div class="card">`; month = name; }
    const badge = cdMilestone(e, now);
    html += `<div class="cd-row" data-id="${esc(e.id)}" data-c="${esc(e.accentHex)}" role="button" tabindex="0">
        <span class="cd-icon">${cdIcon(e.emoji)}</span>
        <div class="cd-text"><div class="row-title"><bdi>${esc(e.title)}</bdi>${badge ? `<span class="tag">${badge}</span>` : ""}</div><div class="row-sub cd-sub">${cdSub(e)}</div></div>
        <span class="cd-tools">
          <button class="icon-btn" data-cd="copy" title="Duplicate"><svg viewBox="0 0 24 24"><rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15V6a2 2 0 0 1 2-2h9"/></svg></button>
          <button class="icon-btn" data-cd="delete" title="Delete"><svg viewBox="0 0 24 24"><path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13"/></svg></button>
        </span>
        <span class="cd-left${cdDate(e) <= now ? " done" : ""}" data-left="${esc(e.id)}">${cdPill(e, now)}</span>
      </div>`;
  }
  $("cd-list").innerHTML = html + (month ? "</div>" : "");
  cdPaint($("cd-list"));
  $("cd-empty").classList.toggle("hidden", list.length > 0);
  $("cd-empty-text").textContent = cdDay ? "Nothing on this day." : cd.events.length ? (cdFilter === "past" ? "Nothing has ended yet." : "Nothing coming up.") : "No countdowns yet. Add one here, or bring the list from your iPhone.";

  const peer = cd.peers[0];
  $("cd-sync-title").textContent = peer ? `Shared with ${cd.peers.map((p) => p.name).join(", ")}` : "Bring the list from your iPhone";
  $("cd-sync-sub").textContent = peer
    ? `Last merged ${cdLong.format(new Date(peer.at))}, ${cdTime.format(new Date(peer.at))}. Whatever you add, change or delete on either side is merged when both are connected.`
    : "Connect the iPhone to this PC, open Countdowns on it and tap “Transfer my Countdown list”. After that, both lists stay merged.";
  $("cd-alerts").checked = cd.alerts;
  cdCalendar();
  cdTick();
}

function cdTick() {
  if ($("page-countdowns").classList.contains("hidden") || document.hidden) return;
  const now = Date.now();
  const next = cd.events.find((e) => e.id === $("cd-hero").dataset.id);
  if (next && !$("cd-hero").classList.contains("hidden")) {
    const left = Math.max(0, Math.floor((cdDate(next) - now) / 1000));
    if (!left) { renderCountdowns(); return; }
    const parts = [left / 86400, (left % 86400) / 3600, (left % 3600) / 60, left % 60].map(Math.floor);
    ["d", "h", "m", "s"].forEach((k, i) => { $(`cd-${k}`).textContent = i ? String(parts[i]).padStart(2, "0") : parts[i]; });
    $("cd-d-label").textContent = parts[0] === 1 ? "day" : "days";
    const made = next.createdAt == null ? null : CD_EPOCH + next.createdAt * 1000, target = cdDate(next).getTime();
    const share = made != null && target > made ? Math.min(1, Math.max(0, (now - made) / (target - made))) : null;
    $("cd-progress").classList.toggle("hidden", share == null);
    if (share != null) $("cd-progress-fill").style.width = `${share * 100}%`;
  }
  document.querySelectorAll("[data-left]").forEach((n) => {
    const e = cd.events.find((x) => x.id === n.dataset.left);
    if (e) { const t = cdPill(e, now); if (n.textContent !== t) n.textContent = t; }
  });
}
setInterval(cdTick, 1000);
document.querySelector('[data-page="countdowns"]').addEventListener("click", () => renderCountdowns());

function cdCalendar() {
  const first = cdMonth || new Date(new Date().getFullYear(), new Date().getMonth(), 1);
  $("cd-month").textContent = cdMonthName.format(first);
  const h1 = cdHijri(first), h2 = cdHijri(new Date(first.getFullYear(), first.getMonth() + 1, 0));
  $("cd-month-hijri").textContent = h1.m === h2.m ? `${CD_HIJRI[h1.m - 1]} ${h1.y}` : `${CD_HIJRI[h1.m - 1]} – ${CD_HIJRI[h2.m - 1]} ${h2.y}`;
  const days = new Date(first.getFullYear(), first.getMonth() + 1, 0).getDate();
  let html = ["S", "M", "T", "W", "T", "F", "S"].map((d) => `<span class="cd-wd">${d}</span>`).join("") + "<span></span>".repeat(first.getDay());
  for (let d = 1; d <= days; d++) {
    const day = new Date(first.getFullYear(), first.getMonth(), d);
    const on = cd.events.filter((e) => cdSame(cdDate(e), day));
    const names = on.map((e) => e.title).join(", ");
    html += `<button class="cd-cell${cdSame(day, new Date()) ? " today" : ""}${cdDay && cdSame(day, cdDay) ? " sel" : ""}" data-day="${d}" title="${esc(names || cdHijriText(day))}">${d}<span class="cd-dots">${on.slice(0, 3).map((e) => `<i data-c="${esc(e.accentHex)}"></i>`).join("")}</span></button>`;
  }
  $("cd-cal").innerHTML = html;
  cdPaint($("cd-cal"));
}
function cdTurn(by) {
  const m = cdMonth || new Date();
  cdMonth = new Date(m.getFullYear(), m.getMonth() + by, 1);
  cdCalendar();
}
$("cd-prev").onclick = () => cdTurn(-1);
$("cd-next").onclick = () => cdTurn(1);
$("cd-month").parentElement.onclick = () => { cdMonth = null; cdDay = null; renderCountdowns(); };
$("cd-cal").addEventListener("click", (e) => {
  const cell = e.target.closest("[data-day]");
  if (!cell) return;
  const m = cdMonth || new Date(), day = new Date(m.getFullYear(), m.getMonth(), Number(cell.dataset.day));
  cdDay = cdDay && cdSame(cdDay, day) ? null : day;
  renderCountdowns();
});
$("cd-day-clear").onclick = () => { cdDay = null; renderCountdowns(); };
$("cd-filter").addEventListener("click", (e) => {
  const t = e.target.closest("[data-filter]");
  if (t) { cdFilter = t.dataset.filter; cdDay = null; renderCountdowns(); }
});
$("cd-alerts").addEventListener("change", (e) => send("cdAlerts", { on: e.target.checked }));

async function cdDelete(e) {
  if (await ask(`Delete “${e.title}”?`, cd.peers.length ? "It’s deleted on the iPhone too." : "This can’t be undone.", "Delete", true)) { send("cdDelete", { ids: [e.id] }); return true; }
  return false;
}
function cdRowAction(ev) {
  const row = ev.target.closest(".cd-row"), e = row && cd.events.find((x) => x.id === row.dataset.id);
  if (!e) return;
  const tool = ev.target.closest("[data-cd]")?.dataset.cd;
  if (tool === "delete") cdDelete(e);
  else if (tool === "copy") cdOpen({ ...e, id: undefined, title: `${e.title} copy`, createdAt: undefined });
  else cdOpen(e);
}
$("cd-list").addEventListener("click", cdRowAction);
$("cd-list").addEventListener("keydown", (e) => { if (e.key === "Enter" && e.target.classList.contains("cd-row")) cdRowAction(e); });
$("cd-hero").addEventListener("click", () => { const e = cd.events.find((x) => x.id === $("cd-hero").dataset.id); if (e) cdOpen(e); });
$("cd-new").onclick = () => cdOpen(null);

// MARK: Editor

const CD_REMIND = [[10, "10 min"], [60, "1 hour"], [1440, "1 day"], [4320, "3 days"], [10080, "1 week"]];
const cdPad = (n) => String(n).padStart(2, "0");

function cdOpen(e) {
  const start = new Date(cdDay || Date.now() + 7 * CD_DAY);
  start.setHours(9, 0, 0, 0);
  const date = e ? cdDate(e) : start;
  cdDraft = {
    id: e?.id, date, wasDate: e?.id ? date.getTime() : null, wasSeconds: e?.targetDate, emoji: e?.emoji || "🎉", accentHex: e?.accentHex || "theme", hijri: !!e?.hijri, hijriYearly: !!e?.hijriYearly,
    repeatDays: e?.repeatDays || 0, reminders: new Set(e ? e.reminderOffsets || [] : [1440]),
  };
  $("cde-head").textContent = e?.id ? "Edit countdown" : "New countdown";
  $("cde-title").value = e?.title || "";
  $("cde-category").value = e?.category || "";
  $("cde-categories").innerHTML = [...new Set(cd.events.map((x) => (x.category || "").trim()).filter(Boolean))].sort().map((c) => `<option value="${esc(c)}"></option>`).join("");
  $("cde-milestones").checked = !!e?.milestoneAlerts;
  $("cde-delete").classList.toggle("hidden", !e?.id);
  $("cde-icons").classList.add("hidden");
  $("cde-error").textContent = "";
  cdDrawEditor();
  $("cd-editor").classList.remove("hidden");
  $("cde-title").focus();
}
const cdClose = () => { $("cd-editor").classList.add("hidden"); cdDraft = null; };

function cdDrawEditor() {
  const d = cdDraft, days = d.repeatDays;
  $("cde-icon").innerHTML = cdIcon(d.emoji);
  document.querySelectorAll("#cde-cal .seg-btn").forEach((b) => b.classList.toggle("active", (b.dataset.cal === "hijri") === d.hijri));
  $("cde-date").classList.toggle("hidden", d.hijri);
  $("cde-hijri").classList.toggle("hidden", !d.hijri);
  $("cde-date").value = `${String(d.date.getFullYear()).padStart(4, "0")}-${cdPad(d.date.getMonth() + 1)}-${cdPad(d.date.getDate())}`;
  $("cde-time").value = `${cdPad(d.date.getHours())}:${cdPad(d.date.getMinutes())}`;
  const h = cdHijri(d.date);
  $("cde-hd").value = h.d; $("cde-hm").value = h.m; $("cde-hy").value = h.y;
  $("cde-other").textContent = d.hijri ? cdLong.format(d.date) : cdHijriText(d.date);
  $("cde-quick").innerHTML = d.hijri
    ? CD_PRESETS.map((p, i) => `<button class="chip${h.m === p[1] && h.d === p[2] ? " active" : ""}" data-preset="${i}">${esc(p[0])}</button>`).join("")
    : [[1, "Tomorrow"], [7, "Next week"], ["m", "In a month"], ["y", "In a year"]].map(([k, t]) => `<button class="chip" data-quick="${k}">${t}</button>`).join("");
  const known = [0, 1, 7, 14, 30, 365];
  $("cde-repeat").innerHTML = [...known, ...(known.includes(days) ? [] : [days])].map((n) => `<option value="${n}">${n ? cdRepeatLabel({ repeatDays: n }) : "Doesn’t repeat"}</option>`).join("") + (d.hijri ? '<option value="h">Every Hijri year</option>' : "");
  $("cde-repeat").value = d.hijri && d.hijriYearly ? "h" : String(days);
  const offsets = [...new Set([...CD_REMIND.map((r) => r[0]), ...d.reminders])].sort((a, b) => a - b);
  $("cde-reminders").innerHTML = offsets.map((m) => `<button class="chip${d.reminders.has(m) ? " active" : ""}" data-remind="${m}">${CD_REMIND.find((r) => r[0] === m)?.[1] || (m % 1440 ? `${Math.round(m / 60)} hours` : `${m / 1440} days`)}</button>`).join("");
  const colors = CD_COLORS.some((c) => c[0].toUpperCase() === d.accentHex.toUpperCase()) || cdColor(d.accentHex) === "var(--lilac)" ? CD_COLORS : [...CD_COLORS, [d.accentHex, "Yours"]];
  $("cde-colors").innerHTML = colors.map(([c, name]) => `<button class="cd-swatch${cdColor(c).toUpperCase() === cdColor(d.accentHex).toUpperCase() ? " active" : ""}" data-color="${esc(c)}" data-c="${esc(c)}" title="${name}"></button>`).join("");
  cdPaint($("cde-colors"));
}
/** Keeps the chosen time of day. */
function cdSetDay(day) {
  const t = cdDraft.date;
  cdDraft.date = new Date(day.getFullYear(), day.getMonth(), day.getDate(), t.getHours(), t.getMinutes(), t.getSeconds());
  cdDrawEditor();
}
$("cde-hm").innerHTML = CD_HIJRI.map((m, i) => `<option value="${i + 1}">${m}</option>`).join("");
$("cde-cal").addEventListener("click", (e) => { const b = e.target.closest("[data-cal]"); if (b) { cdDraft.hijri = b.dataset.cal === "hijri"; if (!cdDraft.hijri) cdDraft.hijriYearly = false; cdDrawEditor(); } });
$("cde-date").addEventListener("change", (e) => { const [y, m, d] = e.target.value.split("-").map(Number); if (y > 1900 && y < 2300) cdSetDay(new Date(y, m - 1, d)); });
$("cde-time").addEventListener("change", (e) => { const [h, m] = e.target.value.split(":").map(Number); if (!Number.isNaN(h)) { cdDraft.date = new Date(cdDraft.date); cdDraft.date.setHours(h, m, 0, 0); } });
["cde-hd", "cde-hm", "cde-hy"].forEach((id) => $(id).addEventListener("change", () => {
  const y = Math.min(1500, Math.max(1320, Number($("cde-hy").value) || cdHijri(cdDraft.date).y));
  cdSetDay(cdFromHijri(y, Number($("cde-hm").value), Math.min(30, Math.max(1, Number($("cde-hd").value) || 1))));
}));
$("cde-quick").addEventListener("click", (e) => {
  const quick = e.target.closest("[data-quick]")?.dataset.quick, preset = CD_PRESETS[e.target.closest("[data-preset]")?.dataset.preset];
  if (quick) {
    const day = new Date();
    if (quick === "m") day.setMonth(day.getMonth() + 1); else if (quick === "y") day.setFullYear(day.getFullYear() + 1); else day.setDate(day.getDate() + Number(quick));
    cdSetDay(day);
  } else if (preset) {
    const y = cdHijri(new Date()).y, tomorrow = new Date();
    tomorrow.setHours(24, 0, 0, 0);
    const day = [y, y + 1].map((n) => cdFromHijri(n, preset[1], preset[2])).find((x) => x >= tomorrow);
    if (!$("cde-title").value.trim()) { $("cde-title").value = preset[0]; cdDraft.emoji = preset[3]; }
    cdDraft.hijriYearly = true; cdDraft.repeatDays = 0;
    cdSetDay(day);
  }
});
$("cde-repeat").addEventListener("change", (e) => { cdDraft.hijriYearly = e.target.value === "h"; cdDraft.repeatDays = cdDraft.hijriYearly ? 0 : Number(e.target.value); });
$("cde-reminders").addEventListener("click", (e) => { const m = Number(e.target.closest("[data-remind]")?.dataset.remind); if (m) { if (!cdDraft.reminders.delete(m)) cdDraft.reminders.add(m); cdDrawEditor(); } });
$("cde-colors").addEventListener("click", (e) => { const c = e.target.closest("[data-color]"); if (c) { cdDraft.accentHex = c.dataset.color; cdDrawEditor(); } });
$("cde-icon").onclick = () => $("cde-icons").classList.toggle("hidden");
$("cde-icon-grid").innerHTML = CD_ICONS.map((i) => `<button class="cd-pick" data-icon="${i}">${i}</button>`).join("");
$("cde-icon-grid").addEventListener("click", (e) => { const b = e.target.closest("[data-icon]"); if (b) { cdDraft.emoji = b.dataset.icon; $("cde-icons").classList.add("hidden"); cdDrawEditor(); } });
$("cde-icon-own").addEventListener("change", (e) => {
  const v = e.target.value.trim(), n = Number(v);
  e.target.value = "";
  if (!v) return;
  // One symbol (an emoji can be several code points), or a number for an age badge.
  cdDraft.emoji = Number.isInteger(n) && n > 0 && n < 1000 ? `num:${n}` : [...new Intl.Segmenter().segment(v)][0].segment;
  $("cde-icons").classList.add("hidden");
  cdDrawEditor();
});

function cdSave() {
  const d = cdDraft, title = $("cde-title").value.trim();
  if (!title) { $("cde-error").textContent = "Give it a name."; $("cde-title").focus(); return; }
  const category = $("cde-category").value.trim();
  send("cdSave", { event: {
    ...(d.id ? { id: d.id } : {}), title, emoji: d.emoji, accentHex: d.accentHex, category: category || null,
    targetDate: d.wasDate === d.date.getTime() ? d.wasSeconds : cdSeconds(d.date),
    repeatDays: d.hijri && d.hijriYearly ? null : d.repeatDays || null, hijri: d.hijri || null, hijriYearly: (d.hijri && d.hijriYearly) || null,
    reminderOffsets: d.reminders.size ? [...d.reminders].sort((a, b) => b - a) : null, milestoneAlerts: $("cde-milestones").checked || null,
  } });
  cdDay = null;
  if (d.date <= Date.now() && !d.repeatDays && !d.hijriYearly) cdFilter = "all"; else if (cdFilter === "past") cdFilter = "upcoming";
  cdClose();
}
$("cde-save").onclick = cdSave;
$("cde-cancel").onclick = cdClose;
$("cde-delete").onclick = async () => { const e = cd.events.find((x) => x.id === cdDraft.id); if (!e || await cdDelete(e)) cdClose(); };
$("cd-editor").addEventListener("mousedown", (e) => { if (e.target === $("cd-editor")) cdClose(); });
$("cd-editor").addEventListener("keydown", (e) => {
  if (asking) return;
  if (e.key === "Escape") { e.stopPropagation(); cdClose(); }
  else if (e.key === "Enter" && e.target.matches("input[type=text]") && e.target.id !== "cde-icon-own") cdSave();
});
