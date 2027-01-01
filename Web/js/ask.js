// Ask Grim: a question in your own words, answered by an AI on this PC (AskGrim.cs). The talk itself is drawn by askview.js.
"use strict";

let ak = null, akView = { turns: [], ready: false, busy: false };
let akTab = "talk", akRule = null, akRuleWas = "", akWrong = null;

// MARK: What to try

/** What works now, each with something to press. Arabic and English do the same. */
const AK_TRY = [
  ["Code", ["Write a PowerShell script that lists my 10 biggest files", "Explain this error and how to fix it: CS8602 Dereference of a possibly null reference", "Write a Python script that renames my photos by date", "Write a C# method that retries a download three times"]],
  ["Your PC", ["Why is my PC slow?", "What fills my drives, and what can I do about it?", "Find the PDF I downloaded this week", "Open the first one"]],
  ["Fresh answers from the internet", ["What's the newest version of .NET?", "What changed in the latest Windows 11 update?", "ما هي آخر أخبار بلايستيشن؟"]],
  ["Words", ["Write a short, friendly message inviting my friends to play tonight", "Translate to Arabic: The party starts at nine", "Explain what a VPN does in two sentences"]],
  ["Several things at once", ["Shut down my PC in 2 hours and play my Gym playlist", "Keep the PC awake for 2 hours and open Steam", "Turn on the party bot and open the Music page"]],
  ["Music", ["Play my Gym playlist", "Skip this song", "Set the volume to 30", "شغل قائمة الجيم"]],
  ["Time, apps and games", ["Shut down my PC in 2 hours", "Keep the PC awake for 90 minutes", "اطفي الكمبيوتر بعد ساعة", "افتح الآلة الحاسبة"]],
];
const AK_CAN = ["Do plain commands such as \"skip\" or \"pause\" at once, without loading the AI or using your graphics card.", "Understand what you mean in Arabic and English, and use Grim's own buttons for you.", "Do several things from one sentence.", "Look things up on the internet and show where it found them.", "Explain, write, translate and help with code.", "Follow the rules you write, and copy the answers you marked as good."];
const AK_CANT = [
  "Know everything. It is far smaller than ChatGPT or Claude, and it can be sure and wrong. Check what matters.",
  "Know what happened lately, unless it searches the internet.",
  "Finish big coding jobs. Short scripts, explanations and fixes are its size.",
  "Delete, move or send your files. Grim doesn't give it those buttons.",
  "See your screen or hear you. Those are later steps.",
  "Really train itself. It reads your rules and examples with each question; the model stays as it was downloaded.",
];

function akDrawTry() {
  const chip = (t) => `<button type="button" class="ak-try" data-try="${esc(t)}" dir="auto">${esc(t)}</button>`;
  $("ak-tries").innerHTML = AK_TRY.map(([name, all]) => `<div class="ak-kind"><h3>${esc(name)}</h3><div>${all.map(chip).join("")}</div></div>`).join("");
  $("ak-first").innerHTML = [AK_TRY[0][1][0], AK_TRY[1][1][0], AK_TRY[2][1][1], AK_TRY[4][1][0], AK_TRY[2][1][2]].map(chip).join("");
  $("ak-can").innerHTML = AK_CAN.map((t) => `<li>${esc(t)}</li>`).join("");
  $("ak-cant").innerHTML = AK_CANT.map((t) => `<li>${esc(t)}</li>`).join("");
}

// MARK: The talk

function renderAskChat(v) {
  akView = v;
  avDraw($("ak-talk"), v, document.querySelector(".main"));
  const some = v.turns.length > 0;
  $("ak-empty").classList.toggle("hidden", some || !v.ready);
  $("ak-new").classList.toggle("hidden", !some);
  $("ak-new").disabled = v.busy;
  $("ak-send").classList.toggle("hidden", v.busy);
  $("ak-stop").classList.toggle("hidden", !v.busy);
  $("ak-bar").classList.toggle("hidden", !v.ready);
  $("ak-get").classList.toggle("hidden", v.ready);
  $("nav-ask").classList.toggle("hidden", !v.turns.some((t) => t.steps.some((s) => s.state === "asks")));
}

function akAsk(text) {
  text = text.trim();
  if (!text || akView.busy) return false;
  if (!akView.ready) { toast("Download a model first."); akGo("talk"); return false; }
  akGo("talk");
  akWrongClose();
  send("akAsk", { text });
  return true;
}
function akSend() {
  if (akAsk($("ak-q").value)) { $("ak-q").value = ""; akGrow(); }
}
/** The box is as tall as what is in it. */
function akGrow() { const q = $("ak-q"); q.rows = Math.min(8, Math.max(1, q.value.split("\n").length, Math.ceil(q.value.length / 90))); }

function akGo(tab) {
  akTab = tab;
  document.querySelectorAll("#ak-tabs .tab").forEach((t) => { t.classList.toggle("active", t.dataset.tab === tab); t.setAttribute("aria-selected", t.dataset.tab === tab); });
  document.querySelectorAll("#page-ask [data-akpanel]").forEach((p) => p.classList.toggle("hidden", p.dataset.akpanel !== tab));
}

/** After "not what I wanted": what would have been right becomes one of your rules. */
function akWrongOpen(id) {
  akWrong = id;
  $("ak-wrong").classList.remove("hidden");
  $("ak-wrong-text").value = "";
  $("ak-wrong-text").focus();
}
function akWrongClose() { akWrong = null; $("ak-wrong").classList.add("hidden"); }
function akWrongSave() {
  const text = $("ak-wrong-text").value.trim();
  if (text) { send("akRemember", { text }); toast("Kept in learned.md. It reads that from now on."); }
  akWrongClose();
}

// MARK: Models, options and rules

const akBig = (gb) => `${Number(gb).toFixed(1)} GB`;

function akModel(m) {
  const fetching = ak.fetching === m.id, mine = ak.model === m.id, id = esc(m.id);
  const state = fetching ? `Downloading, ${Math.floor(ak.progress * 100)}% of ${akBig(m.gigabytes)}` : m.here ? (ak.loaded === m.id ? "In the memory now" : mine ? "Answers your questions" : "Downloaded") : `${akBig(m.gigabytes)} download`;
  const act = fetching ? '<button class="btn small" data-ak-stop>Stop</button>'
    : m.here ? `${mine ? "" : `<button class="btn small" data-ak-use="${id}">Use this one</button>`}<button class="icon-btn" data-ak-remove="${id}" title="Remove ${esc(m.name)}" aria-label="Remove ${esc(m.name)}">${icons.trash}</button>`
    : `<button class="btn small${mine ? " primary" : ""}" data-ak-get="${id}"${ak.fetching ? " disabled" : ""}>${m.begun > 0 ? "Go on downloading" : "Download"}</button>`;
  return `<div class="ak-model${mine && m.here ? " on" : ""}"><div><div class="row-title">${esc(m.name)}</div><div class="row-sub">${esc(m.about)}</div><div class="ak-facts"><span>${esc(state)}</span><span>About ${Number(m.memory)} GB of graphics memory</span></div></div><div class="btn-row">${act}</div>${fetching ? `<progress max="1" value="${Number(ak.progress)}"></progress>` : ""}</div>`;
}

/** A model that is in Ollama already. */
function akOther(m) {
  const mine = ak.model === m.id, id = esc(m.id);
  const warn = !m.tools ? "It can talk, but not use Grim's buttons." : m.tooBig ? "Larger than your graphics memory, so it will be slow." : "";
  return `<div class="ak-model${mine ? " on" : ""}"><div><div class="row-title">${esc(m.name)}</div><div class="row-sub">${warn || "Already on this PC, in Ollama"}</div><div class="ak-facts"><span>${ak.loaded === m.id ? "In the memory now" : mine ? "Answers your questions" : "Downloaded"}</span><span>${akBig(m.gigabytes)}</span></div></div><div class="btn-row">${mine ? "" : `<button class="btn small" data-ak-use="${id}">Use this one</button>`}</div></div>`;
}

const AK_USES = { always: "With every question", coding: "Only for code", never: "Off" };

function renderAsk(m) {
  ak = m;
  const models = m.ollama.map(akOther).join("") + m.models.map(akModel).join("");
  muHtml($("ak-models"), models);
  muHtml($("ak-get-models"), models);
  $("ak-problem").textContent = m.problem || "";
  $("ak-problem").classList.toggle("hidden", !m.problem);
  $("ak-free").classList.toggle("hidden", !m.loaded);
  document.querySelectorAll(".switch[data-ak]").forEach((s) => (s.checked = !!m.settings[s.dataset.ak]));
  if (document.activeElement !== $("ak-think")) $("ak-think").value = m.settings.think;
  if (document.activeElement !== $("ak-keep")) $("ak-keep").value = m.settings.keep;
  $("ak-key").textContent = m.key.label || "No shortcut";
  $("ak-key").classList.toggle("none", !m.key.label);
  if (recording !== "ak") {
    $("ak-hotkey").textContent = m.key.label || "None";
    $("ak-hotkey").classList.toggle("none", !m.key.label);
    $("ak-hotkey-sub").textContent = m.key.error || $("ak-hotkey-sub").dataset.about;
    $("ak-clear").classList.toggle("hidden", !m.key.label);
  }

  muHtml($("ak-rules"), m.rules.map((r) => `<button type="button" class="ak-rule${r.name === akRule ? " on" : ""}" data-rule="${esc(r.name)}"><b dir="auto">${esc(r.name)}</b><small dir="auto">${esc(r.about)}</small><span class="${esc(r.use)}">${esc(AK_USES[r.use] || r.use)}</span></button>`).join(""));
  const open = m.rules.find((r) => r.name === akRule);
  // What is being written stays; a file that changed by itself is shown anew.
  if (open && !akDirty()) akOpenRule(open.name);
  else if (!open && akRule && akRule !== "new") { akRule = null; akShowRule(); }
  $("ak-noticed").innerHTML = m.noticed.map((n) => `<li dir="auto">${esc(n)}</li>`).join("");
  $("ak-noticed-none").classList.toggle("hidden", m.noticed.length > 0);
  $("ak-forget-habits").classList.toggle("hidden", !m.noticed.length);
  $("ak-examples").textContent = m.examples ? `${m.examples} ${m.examples === 1 ? "answer" : "answers"} marked as good. When you ask something similar, it sees what was right then.` : "None yet. Press the thumb up under an answer that did what you meant.";
  $("ak-forget-examples").classList.toggle("hidden", !m.examples);
}

const akNow = () => JSON.stringify([$("ak-rule-name").value, $("ak-rule-use").value, $("ak-rule-about").value, $("ak-rule-text").value]);
const akDirty = () => !!akRule && akNow() !== akRuleWas;

function akShowRule() {
  $("ak-edit").classList.toggle("hidden", !akRule);
  $("ak-edit-none").classList.toggle("hidden", !!akRule);
  document.querySelectorAll("#ak-rules [data-rule]").forEach((b) => b.classList.toggle("on", b.dataset.rule === akRule));
}
function akOpenRule(name) {
  const r = name === "new" ? { name: "", use: "always", about: "", text: "" } : ak.rules.find((x) => x.name === name);
  if (!r) return;
  akRule = name;
  $("ak-rule-name").value = r.name;
  $("ak-rule-name").readOnly = name !== "new";
  $("ak-rule-use").value = r.use;
  $("ak-rule-about").value = r.about;
  $("ak-rule-text").value = r.text;
  $("ak-rule-problem").textContent = "";
  $("ak-rule-delete").classList.toggle("hidden", name === "new");
  akRuleWas = akNow();
  akCount();
  akShowRule();
}
/** Long rules make every answer slower, so their length shows. */
function akCount() {
  $("ak-rule-save").disabled = !akDirty();
  const n = $("ak-rule-text").value.length;
  $("ak-rule-count").textContent = `${n.toLocaleString()} characters${n > 6000 ? ". That is long: shorter rules are followed better." : ""}`;
}
async function akLeaveRule() { return !akDirty() || ask("Leave without saving?", "What you changed in this file is lost.", "Leave", true); }

function akRuleSaved(m) {
  $("ak-rule-problem").textContent = m.problem || "";
  if (m.problem) return;
  let name = $("ak-rule-name").value.trim();
  if (!/\.md$/i.test(name)) name += ".md";
  akRule = name;
  $("ak-rule-name").value = name;
  $("ak-rule-name").readOnly = true;
  akRuleWas = akNow();
  akCount();
  toast("Saved. The next question follows it.");
}

// MARK: Music, which lives in this page

const AK_SONG = -6;
let akWaits = null;            // the search for a song that an answer waits for

const akPlain = (s) => String(s).toLowerCase().replace(/[\u064b-\u0652\u0640]/g, "").replace(/[أإآ]/g, "ا").replace(/ى/g, "ي").replace(/ة/g, "ه").replace(/[^\p{L}\p{N}]+/gu, " ").trim();
/** The thing with the name that was meant: the same, else one inside the other, else most words. */
function akMatch(list, name) {
  const want = akPlain(name), all = list.map((x) => ({ x, n: akPlain(x.name) })).filter((i) => i.n);
  if (!want) return null;
  const words = want.split(" ").filter((w) => !["playlist", "my", "the", "list", "قائمه", "قائمتي"].includes(w));
  return (all.find((i) => i.n === want) || all.find((i) => i.n.includes(want) || ` ${want} `.includes(` ${i.n} `)) || all.find((i) => words.length && words.every((w) => i.n.includes(w))))?.x || null;
}

function askDo(m) {
  const a = m.args, done = (text, failed = false, command) => send("akDone", { id: m.id, text, failed, command });
  const playing = ["pc", "party", "discord"].find((p) => muPlaying(muState(p)));
  const place = a.place || playing || ["party", "discord"].find((p) => muState(p).song) || "pc", s = muState(place), where = MU_PLACES[place].name;
  if (place !== "pc" && !s.on) { done(`The music bot for ${where} is off. Turn it on first with music_bot.`, true); return; }
  const now = () => (s.song ? `${s.paused ? "Paused" : "Playing"} in ${where}: ${s.song.title}${s.song.by ? ` (${s.song.by})` : ""}. ${s.queue.length} more in the queue. Volume ${s.volume}%.` : `Nothing plays in ${where}.`);
  switch (a.do) {
    case "what_is_playing": done(now()); return;
    case "volume": if (place === "party") done("", false, `vol ${a.volume}`); else { MU_DO[place].volume(a.volume); musicCame(place); done(`The volume in ${where} is ${a.volume}%.`); } return;
    case "play_playlist": {
      const bots = place === "party" ? mb?.state?.lists || [] : place === "discord" ? dmRoom()?.lists || [] : [];
      const bot = akMatch(bots, a.name), own = akMatch(mu.lists, a.name);
      if (place === "pc" && own) { muPlayList(own); done(`Playing “${own.name}”, ${own.songs.length} songs.`); }
      else if (place === "party" && bot) done("", false, `load ${bot.name}`);
      else if (place === "party" && own) { muToParty(own.songs, "add", own.name); done(`“${own.name}” goes to the party.`); }
      else if (place === "discord" && bot) { muAsk("list", { channel: dmRoom()?.channel || "0", id: bot.id }); done(`“${bot.name}” goes to Discord.`); }
      else {
        const all = [...new Set([...bots, ...(place === "discord" ? [] : mu.lists)].map((l) => l.name))];
        done(`There is no playlist called “${a.name}”. ${all.length ? `The playlists are: ${all.slice(0, 20).join(", ")}.` : "No playlists are saved yet; the Music page makes them."}`, true);
      }
      return;
    }
    case "play_song":
      if (place === "party") done("", false, `play ${a.name}`);
      else if (place === "discord") {
        const room = dmRoom();
        if (!room) { done("The bot isn't in a server with a voice channel yet.", true); return; }
        muAsk("play", { channel: room.channel, text: a.name });
        done(`The Discord bot looks for “${a.name}”.`);
      } else { akWaits = { name: a.name, done }; muQuestion(AK_SONG, a.name); }
      return;
    case "stop": MU_DO[place].stop(); musicCame(place); done(`The music in ${where} is stopped.`); return;
    case "previous": if (place !== "pc") { done("The bots can't go back to the song before.", true); return; }
  }
  if (!s.song) { done(now(), true); return; }
  if (a.do === "previous") { MU_DO.pc.prev(); done("Back to the song before."); }
  else if (a.do === "next") {
    if (place === "pc" && !s.queue.length) { done("There is no next song.", true); return; }
    if (place === "party") done("", false, "skip"); else { MU_DO[place].next(); done(s.queue[0] ? `Skipped. Next: ${s.queue[0].title}.` : "Skipped."); }
  } else if ((a.do === "pause") === !!s.paused) done(s.paused ? "It was paused already." : "It plays already.");
  else if (place === "party") done("", false, a.do);
  else { MU_DO[place].pp(s); done(a.do === "pause" ? "Paused." : `Playing ${s.song.title}.`); }
}
function akSongs(m) {
  const w = akWaits;
  akWaits = null;
  if (!w) return;
  const f = [...m.rows.filter((x) => !x.cloud && !x.dir), ...drFind(w.name)][0];
  if (!f) { w.done(`No song like “${w.name}” is on this PC. The party and Discord bots can find any song online.`, true); return; }
  flpPlayNow(f);
  w.done(`Playing “${f.title || f.name}”${f.artist ? ` by ${f.artist}` : ""}.`);
}

// MARK: Buttons

akDrawTry();
avListen($("ak-talk"), send, () => akView, (what, id) => { if (what === "copy") toast("Copied"); else if (what === "bad") akWrongOpen(id); else toast("Kept as an example for next time."); });
$("ak-tabs").addEventListener("click", async (e) => { const t = e.target.closest(".tab"); if (t && (akTab !== "rules" || await akLeaveRule())) { akGo(t.dataset.tab); if (ak && akRule && akRule !== "new") akOpenRule(akRule); } });
$("ak-q").addEventListener("input", () => { akGrow(); avTyped($("ak-q").value); });
$("ak-q").addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); akSend(); } });
$("ak-send").onclick = akSend;
$("ak-stop").onclick = () => send("akStop");
$("ak-new").onclick = () => { akWrongClose(); send("akClear"); $("ak-q").focus(); };
$("page-ask").addEventListener("click", async (e) => {
  const b = e.target.closest("[data-try], [data-ak-get], [data-ak-stop], [data-ak-use], [data-ak-remove], [data-rule]");
  if (!b) return;
  const d = b.dataset;
  if (d.try) akAsk(d.try);
  else if (d.akGet) send("akFetch", { id: d.akGet });
  else if ("akStop" in d) send("akFetchStop");
  else if (d.akUse) send("akSet", { key: "model", text: d.akUse });
  else if (d.akRemove) { const m = ak.models.find((x) => x.id === d.akRemove); if (await ask(`Remove ${m.name}?`, `This frees ${akBig(m.gigabytes)}. You can download it again.`, "Remove", true)) send("akRemove", { id: m.id }); }
  else if (d.rule && d.rule !== akRule && await akLeaveRule()) akOpenRule(d.rule);
});
$("ak-wrong-save").onclick = akWrongSave;
$("ak-wrong-no").onclick = akWrongClose;
$("ak-wrong-text").addEventListener("keydown", (e) => { if (e.key === "Enter") akWrongSave(); else if (e.key === "Escape") akWrongClose(); });
$("ak-rule-new").onclick = async () => { if (await akLeaveRule()) { akOpenRule("new"); $("ak-rule-name").focus(); } };
$("ak-rule-folder").onclick = () => send("akRuleFolder");
["ak-rule-name", "ak-rule-use", "ak-rule-about", "ak-rule-text"].forEach((id) => $(id).addEventListener("input", akCount));
$("ak-rule-save").onclick = () => send("akRuleSave", { name: $("ak-rule-name").value, use: $("ak-rule-use").value, about: $("ak-rule-about").value, text: $("ak-rule-text").value });
$("ak-rule-delete").onclick = async () => { if (await ask(`Delete ${akRule}?`, "Ask Grim stops following it. To only turn it off, choose “Off” instead.", "Delete", true)) { const name = akRule; akRule = null; akShowRule(); send("akRuleDelete", { name }); } };
$("ak-forget-habits").onclick = () => send("akForget", { what: "habits" });
$("ak-forget-examples").onclick = () => send("akForget", { what: "examples" });
$("ak-free").onclick = () => send("akFree");
document.querySelectorAll(".switch[data-ak]").forEach((s) => s.addEventListener("change", () => send("akSet", { key: s.dataset.ak, on: s.checked })));
$("ak-think").addEventListener("change", (e) => send("akSet", { key: "think", text: e.target.value }));
$("ak-keep").addEventListener("change", (e) => send("akSet", { key: "keep", text: e.target.value }));
shortcutOwners.push("ak");
$("ak-change").onclick = () => (recording ? cancelRecording() : startRecording("ak"));
$("ak-clear").onclick = () => send("akClearHotkey");
$("ak-keys").onclick = () => { goTo("settings"); openTab("shortcuts"); };
document.querySelector('[data-page="ask"]').addEventListener("click", () => { send("akShow"); if (akView.ready && akTab === "talk") $("ak-q").focus({ preventScroll: true }); });
