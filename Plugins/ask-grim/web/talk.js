// The talk with Ask Grim, drawn the same on its page (page.js) and in Spotlight's window (panel.js).

const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

const AV_ICONS = {
  asks: '<path d="M12 8v5M12 16.5h.01"/><circle cx="12" cy="12" r="9"/>', done: '<path d="m5 12.500 4.500 4.500L19 7.500"/>', failed: '<path d="M7 7l10 10M17 7 7 17"/>', refused: '<path d="M6 12h12"/>',
  up: '<path d="M7 11v9H4v-9zM7 11l4-7.500a2 2 0 0 1 2.200 2.300L12.500 10H18a2 2 0 0 1 2 2.400l-1.200 6a2 2 0 0 1-2 1.600H7"/>', down: '<path d="M17 13V4h3v9zM17 13l-4 7.500a2 2 0 0 1-2.200-2.300l.7-4.200H6a2 2 0 0 1-2-2.400l1.200-6A2 2 0 0 1 7.200 4H17"/>',
  copy: '<rect x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V6a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h2"/>',
};
const avIcon = (name) => `<svg viewBox="0 0 24 24" aria-hidden="true">${AV_ICONS[name]}</svg>`;

/** Words of an answer: bold, code and web links. Everything is made harmless first. */
function avInline(text) {
  const kept = [];
  const keep = (html) => `\u0001${kept.push(html) - 1}\u0001`;
  const link = (url, name) => keep(`<button type="button" class="av-link" data-av-url="${esc(url)}" title="${esc(url)}">${esc(name)}</button>`);
  let s = String(text).replace(/\u0001/g, "");
  s = s.replace(/`([^`\n]+)`/g, (_, c) => keep(`<code dir="ltr">${esc(c)}</code>`));
  s = s.replace(/\[([^\]\n]+)\]\((https?:\/\/[^\s)]+)\)/g, (_, name, url) => link(url, name));
  s = s.replace(/https?:\/\/[^\s<>"'\u0001]+[^\s<>"'\u0001.,;:!?)\]]/g, (url) => link(url, url.replace(/^https?:\/\/(www\.)?/, "").slice(0, 60)));
  s = esc(s).replace(/\*\*([^*\n]+)\*\*/g, "<b>$1</b>").replace(/(^|[\s(])\*([^*\s][^*\n]*)\*(?=[\s).,!?:;]|$)/g, "$1<i>$2</i>");
  return s.replace(/\u0001(\d+)\u0001/g, (_, i) => kept[i]);
}

const AV_FIRST = 15;
/** The small part of Markdown that models write: paragraphs, lists, headings and code. With `fold`, a long list shows its first ones, and the rest after a click. */
function avText(text, fold) {
  const out = [];
  const tagged = (list, items, from) => `<${list.tag}${from > 1 ? ` start="${from}"` : ""} dir="auto">${items.map((i) => `<li>${i}</li>`).join("")}</${list.tag}>`;
  let list = null, words = [];
  const flush = () => {
    if (words.length) out.push(`<p dir="auto">${words.map(avInline).join("<br>")}</p>`);
    if (list) {
      const first = fold && list.items.length > AV_FIRST + 5 ? AV_FIRST : list.items.length, rest = list.items.slice(first);
      out.push(tagged(list, list.items.slice(0, first), list.start));
      if (rest.length) out.push(`<details class="av-more"><summary>Show ${rest.length} more</summary>${tagged(list, rest, list.start + first)}</details>`);
    }
    words = []; list = null;
  };
  const lines = String(text).replace(/\r/g, "").split("\n");
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    let m;
    if ((m = /^\s*```\s*([\w+#.-]*)/.exec(line))) {
      flush();
      const code = [];
      while (++i < lines.length && !/^\s*```/.test(lines[i])) code.push(lines[i]);
      out.push(`<div class="av-code"><div><span>${esc(m[1] || "code")}</span><button type="button" data-av-copy title="Copy the code" aria-label="Copy the code">${avIcon("copy")}</button></div><pre dir="ltr">${esc(code.join("\n"))}</pre></div>`);
    } else if ((m = /^\s*(?:[-*•]|(\d{1,3})[.)])\s+(.*)/.exec(line))) {
      const tag = m[1] ? "ol" : "ul";
      if (words.length || (list && list.tag !== tag)) flush();
      list = list || { tag, start: Number(m[1] || 1), items: [] };
      list.items.push(avInline(m[2]));
    } else if ((m = /^#{1,6}\s+(.*)/.exec(line))) { flush(); out.push(`<h4 dir="auto">${avInline(m[1])}</h4>`); }
    else if (/^\s*([-*_])(\s*\1){2,}\s*$/.test(line)) flush();
    else if (!line.trim()) { if (words.length) flush(); else if (list && !/^\s*(?:[-*•]|\d{1,3}[.)])\s/.test(lines[i + 1] || "")) flush(); }
    else if (list && /^\s{2,}/.test(line)) list.items[list.items.length - 1] += `<br>${avInline(line.trim())}`;
    else { if (list) flush(); words.push(line); }
  }
  flush();
  return out.join("");
}

/** Typing something longer than a plain command: the AI is loaded meanwhile. */
let avWarmed = false;
export function avTyped(text, send) {
  if (text.trim().length < 12) { avWarmed = avWarmed && text.length > 0; return; }
  if (avWarmed || /^\s*(\/|skip|next|previous|pause|resume|stop|cancel|volume|set (the )?volume|shut ?down|turn off|restart|الصوت|خل|وقف|كمل|الغ|اطفي|طفي|الاغن|الأغن)/i.test(text)) return;
  avWarmed = true;
  send("aiWarm");
}

function avStep(s) {
  const asks = s.state === "asks";
  const links = s.links?.length ? `<div class="av-links">${s.links.map((l) => `<button type="button" class="av-link" data-av-url="${esc(l.url)}" title="${esc(l.url)}" dir="auto">${esc(l.title)}</button>`).join("")}</div>` : "";
  return `<div class="av-step ${esc(s.state)}"><i>${s.state === "running" ? '<span class="av-spin"></span>' : avIcon(s.state)}</i><div><span dir="auto">${esc(s.says)}${asks ? "?" : ""}</span>${s.state === "refused" ? "<small>Not done</small>" : s.note ? `<small dir="auto">${esc(s.note)}</small>` : ""}${links}</div>
    ${asks ? `<div class="av-acts"><button type="button" class="btn small" data-av-no="${esc(s.id)}">Don't</button><button type="button" class="btn small primary" data-av-yes="${esc(s.id)}">Allow</button></div>` : ""}</div>`;
}

function avTurn(t, view) {
  const working = t.state === "working", waits = t.steps.some((s) => s.state === "asks");
  const thinking = working && !t.text && !waits ? `<div class="av-wait"><span class="av-spin"></span>${view.starting ? `Loading ${esc(view.model)} into the memory…` : "Thinking…"}</div>` : "";
  const end = working ? "" : `<div class="av-foot">
      <button type="button" data-av-good="${esc(t.id)}" class="${t.good === true ? "on" : ""}" aria-pressed="${t.good === true}" title="Good: do it like this next time" aria-label="Good answer">${avIcon("up")}</button>
      <button type="button" data-av-bad="${esc(t.id)}" class="${t.good === false ? "on" : ""}" aria-pressed="${t.good === false}" title="Not what I wanted" aria-label="Bad answer">${avIcon("down")}</button>
      ${t.text ? `<button type="button" data-av-all="${esc(t.id)}" title="Copy the answer" aria-label="Copy the answer">${avIcon("copy")}</button>` : ""}
      ${t.state === "stopped" ? "<span>Stopped</span>" : t.quick ? "<span>Done by Grim, the AI stayed asleep</span>" : t.speed ? `<span title="How fast this PC wrote it. A token is a word or a part of one.">${Number(t.speed)} tokens a second</span>` : ""}</div>`;
  return `<article class="av-turn" data-turn="${esc(t.id)}"><div class="av-q" dir="auto">${esc(t.question)}</div>
    <div class="av-a">${t.steps.map(avStep).join("")}${t.text ? `<div class="av-text">${avText(t.text, t.quick)}</div>` : ""}${thinking}${t.problem ? `<div class="av-problem" role="alert">${esc(t.problem)}</div>` : ""}${(t.kept || []).map((k, i) => `<div class="av-kept"><span dir="auto">Remembered: ${esc(k)}</span><button type="button" class="btn small" data-av-unkeep="${i}">Undo</button></div>`).join("")}${end}</div></article>`;
}

/** Draws only the answers that changed, so a selection or a pressed button in the others stays. Follows the end while it is in view. */
export function avDraw(box, view, scroller = box) {
  const near = scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 60;
  const more = view.turns.length > box.children.length;
  view.turns.forEach((t, i) => {
    const html = avTurn(t, view);
    let el = box.children[i];
    if (!el) box.append(el = document.createElement("div"));
    if (el.avWas === html) return;
    const at = el.contains(document.activeElement) ? [...el.querySelectorAll("button")].indexOf(document.activeElement) : -1;
    el.innerHTML = el.avWas = html;
    if (at >= 0) el.querySelectorAll("button")[at]?.focus({ preventScroll: true });
  });
  while (box.children.length > view.turns.length) box.lastChild.remove();
  if (near || more) scroller.scrollTop = scroller.scrollHeight;
}

/** The buttons in the talk. `after(what, id)` hears what was pressed. */
export function avListen(box, send, getView, after = () => {}) {
  box.addEventListener("click", (e) => {
    const b = e.target.closest("button");
    if (!b) return;
    const d = b.dataset;
    if (d.avYes) send("answer", { id: d.avYes, on: true });
    else if (d.avNo) send("answer", { id: d.avNo, on: false });
    else if (d.avUnkeep) send("unkeep", { id: b.closest("[data-turn]").dataset.turn, at: Number(d.avUnkeep) });
    else if (d.avGood) { send("rate", { id: d.avGood, good: b.classList.contains("on") ? null : true }); after("good", d.avGood); }
    else if (d.avBad) { send("rate", { id: d.avBad, good: b.classList.contains("on") ? null : false }); after("bad", d.avBad); }
    else if (d.avUrl) send("link", { url: d.avUrl });
    else if ("avCopy" in d) { send("copy", { text: b.closest(".av-code").querySelector("pre").textContent }); after("copy"); }
    else if (d.avAll) { send("copy", { text: getView().turns.find((t) => t.id === d.avAll)?.text || "" }); after("copy"); }
  });
}
