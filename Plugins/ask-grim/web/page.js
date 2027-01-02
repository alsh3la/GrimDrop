// Ask Grim's page: a question in your own words, answered by an AI on this PC (AskGrim.cs). Grim gives `grim` and puts page.html in place first.
import { avDraw, avListen, avTyped } from "./talk.js";
import { avSlash } from "./slash.js";

let grim, send, esc, toast;
const $ = (id) => document.getElementById(id);
const html = (el, text) => { if (el.akWas !== text) el.innerHTML = el.akWas = text; };

let ak = null, akView = { turns: [], ready: false, busy: false };
let akOff = false, akTab = "talk", akRule = null, akRuleWas = "", akWrong = null;

// MARK: What to try

/** What works now, each with something to press. Arabic and English do the same. */
const AK_TRY = [
  ["Code", ["Write a PowerShell script that lists my 10 biggest files", "Explain this error and how to fix it: CS8602 Dereference of a possibly null reference", "Write a Python script that renames my photos by date", "Write a C# method that retries a download three times"]],
  ["Your PC", ["Why is my PC slow?", "What fills my drives, and what can I do about it?", "Find the PDF I downloaded this week", "Open the first one"]],
  ["Your files", ["Summarize a file that I choose", "Summarize the newest PDF in my downloads", "لخص ملف PDF اختاره"]],
  ["Fresh answers from the internet", ["What's the newest version of .NET?", "What changed in the latest Windows 11 update?", "ما هي آخر أخبار بلايستيشن؟", "Summarize https://en.wikipedia.org/wiki/PlayStation_5", "Find an article about batteries on ifixit.com and summarize it"]],
  ["Words", ["Write a short, friendly message inviting my friends to play tonight", "Translate to Arabic: The party starts at nine", "Explain what a VPN does in two sentences"]],
  ["Several things at once", ["Shut down my PC in 2 hours and play my Gym playlist", "Keep the PC awake for 2 hours and open Steam", "Turn on the party bot and open the Music page"]],
  ["Music", ["Play my Gym playlist", "Skip this song", "Set the volume to 30", "شغل قائمة الجيم"]],
  ["Time, apps and games", ["Shut down my PC in 2 hours", "Keep the PC awake for 90 minutes", "اطفي الكمبيوتر بعد ساعة", "افتح الآلة الحاسبة"]],
];
/** What Grim does by itself, while the AI is off. */
const AK_TRY_ALONE = [
  ["Shows", ["/watch"]],
  ["Apps and websites", ["Open Discord", "Open browser", "افتح ديسكورد"]],
  ["Search", ["Search for the best iPhone apps this week", "ابحث عن أفضل ألعاب بلايستيشن 5"]],
  ["Music", ["Play my Gym playlist", "Skip this song", "Set the volume to 30", "شغل قائمة الجيم"]],
  ["Your PC", ["Why is my PC slow?", "Shut down my PC in 2 hours", "Keep the PC awake for 90 minutes", "Lock the PC"]],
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
  const tries = akOff ? AK_TRY_ALONE : AK_TRY;
  document.querySelector(".ak-honest").classList.toggle("hidden", akOff);
  $("ak-says").textContent = akOff ? "The AI is off, so Grim does it by itself." : "The AI runs on this PC, free and private.";
  $("ak-empty-says").textContent = akOff ? "No AI is used. Write /watch and the name of a show, or type / for all commands." : "The first answer takes a few seconds longer, while the AI is loaded.";
  $("ak-tries").innerHTML = tries.map(([name, all]) => `<div class="ak-kind"><h3>${esc(name)}</h3><div>${all.map(chip).join("")}</div></div>`).join("");
  $("ak-first").innerHTML = akOff ? ["/watch", "Open Discord", "Play my Gym playlist", "Why is my PC slow?"].map(chip).join("") : [AK_TRY[0][1][0], AK_TRY[1][1][0], AK_TRY[2][1][1], AK_TRY[4][1][0], AK_TRY[2][1][2]].map(chip).join("");
  $("ak-can").innerHTML = AK_CAN.map((t) => `<li>${esc(t)}</li>`).join("");
  $("ak-cant").innerHTML = AK_CANT.map((t) => `<li>${esc(t)}</li>`).join("");
}

// MARK: The talk

function renderTalk(v) {
  akView = v;
  if (akOff !== (v.ai === false)) { akOff = v.ai === false; akDrawTry(); }
  avDraw($("ak-talk"), v, document.querySelector(".main"));
  const some = v.turns.length > 0;
  $("ak-empty").classList.toggle("hidden", some || !v.ready);
  $("ak-new").classList.toggle("hidden", !some);
  $("ak-new").disabled = v.busy;
  $("ak-send").classList.toggle("hidden", v.busy);
  $("ak-stop").classList.toggle("hidden", !v.busy);
  $("ak-bar").classList.toggle("hidden", !v.ready);
  $("ak-get").classList.toggle("hidden", v.ready);
  grim.dot(v.turns.some((t) => t.steps.some((s) => s.state === "asks")));
}

function akAsk(text) {
  text = text.trim();
  if (!text || akView.busy) return false;
  if (!akView.ready && !text.startsWith("/")) { toast("Choose an AI first."); akGo("talk"); return false; }
  akGo("talk");
  akWrongClose();
  send("ask", { text });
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
  document.querySelectorAll("[data-akpanel]").forEach((p) => p.classList.toggle("hidden", p.dataset.akpanel !== tab));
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
  if (text) { send("remember", { text }); toast("Kept in learned.md. It reads that from now on."); }
  akWrongClose();
}

// MARK: Models, options and rules

const akBig = (gb) => `${Number(gb).toFixed(1)} GB`;

function akModel(m) {
  const fetching = ak.fetching === m.id, mine = ak.model === m.id, id = esc(m.id);
  const state = fetching ? `Downloading, ${Math.floor(ak.progress * 100)}% of ${akBig(m.gigabytes)}` : m.here ? (ak.loaded === m.id ? "In the memory now" : mine ? "Answers your questions" : "Downloaded") : m.other ? "You have this one in Ollama" : `${akBig(m.gigabytes)} download`;
  const act = fetching ? '<button class="btn small" data-ak-stop>Stop</button>'
    : m.here ? `${mine ? "" : `<button class="btn small" data-ak-use="${id}">Use this one</button>`}<button class="icon-btn" data-ak-remove="${id}" title="Remove ${esc(m.name)}" aria-label="Remove ${esc(m.name)}">${grim.icons.trash}</button>`
    : m.other ? "" : `<button class="btn small${mine ? " primary" : ""}" data-ak-get="${id}"${ak.fetching ? " disabled" : ""}>${m.begun > 0 ? "Go on downloading" : "Download"}</button>`;
  return `<div class="ak-model${mine && m.here ? " on" : ""}"><div><div class="row-title">${esc(m.name)}</div><div class="row-sub">${esc(m.about)}</div><div class="ak-facts"><span>${esc(state)}</span><span>About ${Number(m.memory)} GB of graphics memory</span></div></div><div class="btn-row">${act}</div>${fetching ? `<progress max="1" value="${Number(ak.progress)}"></progress>` : ""}</div>`;
}

/** A model that is in Ollama already. */
function akOther(m) {
  const mine = ak.model === m.id, id = esc(m.id);
  const warn = !m.tools ? "It can talk, but not use Grim's buttons." : m.tooBig ? "Larger than your graphics memory, so it will be slow." : "";
  return `<div class="ak-model${mine ? " on" : ""}"><div><div class="row-title">${esc(m.name)}</div><div class="row-sub">${warn || "Already on this PC, in Ollama"}</div><div class="ak-facts"><span>${ak.loaded === m.id ? "In the memory now" : mine ? "Answers your questions" : "Downloaded"}</span><span>${akBig(m.gigabytes)}</span></div></div><div class="btn-row">${mine ? "" : `<button class="btn small" data-ak-use="${id}">Use this one</button>`}</div></div>`;
}

/** What is going on with Ollama, when none of its models are shown. */
function akPlace() {
  const look = (text) => `<button class="btn small" data-ak-look>${text}</button>`;
  const says = { looking: ["Looking for models in Ollama…", ""], opening: ["Opening Ollama to see which models you have…", ""], closed: ["Ollama is on this PC, but it doesn't answer. Open it to use its models here.", look("Open Ollama")],
    on: ["Ollama has no model yet.", look("Look again")], none: ["Do you have a model in Ollama? Open Ollama, and it shows here.", look("Look again")] }[ak.place];
  return ak.ollama.length || !says ? "" : `<div class="ak-place" role="status"><span>${says[0]}</span>${says[1]}</div>`;
}

const AK_USES = { always: "With every question", coding: "Only for code", never: "Off" };

function renderAll(m) {
  ak = m.ai;
  ak.rules = m.rules;
  $("ak-ai-only").classList.toggle("hidden", m.settings.ai === false);
  const models = akPlace() + ak.ollama.map(akOther).join("") + ak.models.map(akModel).join("");
  html($("ak-models"), models);
  html($("ak-get-models"), models);
  $("ak-problem").textContent = ak.problem || "";
  $("ak-problem").classList.toggle("hidden", !ak.problem);
  $("ak-free").classList.toggle("hidden", !ak.loaded);
  document.querySelectorAll(".switch[data-ak]").forEach((s) => (s.checked = !!m.settings[s.dataset.ak]));
  document.querySelector("[data-ai=inGames]").checked = ak.inGames;
  if (document.activeElement !== $("ak-think")) $("ak-think").value = m.settings.think;
  if (document.activeElement !== $("ak-keep")) $("ak-keep").value = ak.keep;
  $("ak-key").textContent = grim.shortcut() || "No shortcut";
  $("ak-key").classList.toggle("none", !grim.shortcut());

  html($("ak-rules"), m.rules.map((r) => `<button type="button" class="ak-rule${r.name === akRule ? " on" : ""}" data-rule="${esc(r.name)}"><b dir="auto">${esc(r.name)}</b><small dir="auto">${esc(r.about)}</small><span class="${esc(r.use)}">${esc(AK_USES[r.use] || r.use)}</span></button>`).join(""));
  akDrawTasks(m.tasks || []);
  if (document.activeElement !== $("ak-trusted")) $("ak-trusted").value = m.settings.trusted || "";
  if (document.activeElement !== $("ak-shows-in")) $("ak-shows-in").value = m.settings.showsIn ?? "";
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

// MARK: Tasks

let akTasks = [], akTaskWas = "";
const AK_EVERY = { 0: "Only when you ask", 1: "Every hour", 24: "Every day" };
function akDrawTasks(tasks) {
  akTasks = tasks;
  html($("ak-tasks"), tasks.map((t) => `<div class="ak-model"><div><div class="row-title" dir="auto">/${esc(t.name)}</div><div class="row-sub">${esc(t.url)}</div><div class="ak-facts"><span>${esc(AK_EVERY[t.every] || `Every ${Number(t.every)} hours`)}</span><span>${t.at ? `Last checked ${esc(new Date(t.at).toLocaleString([], { dateStyle: "medium", timeStyle: "short" }))}` : "Not checked yet"}</span>${t.words ? `<span dir="auto">Only: ${esc(t.words)}</span>` : ""}</div>${t.problem ? `<div class="av-problem" role="alert">${esc(t.problem)}</div>` : ""}</div>
    <div class="btn-row"><button class="btn small primary" data-task-run="${esc(t.name)}">Check now</button><button class="btn small" data-task-edit="${esc(t.name)}">Change</button><button class="icon-btn" data-task-delete="${esc(t.name)}" title="Delete this task" aria-label="Delete /${esc(t.name)}">${grim.icons.trash}</button></div></div>`).join(""));
}
function akOpenTask(name) {
  const t = akTasks.find((x) => x.name === name) || { name: "", url: "", words: "", every: 0 };
  akTaskWas = t.name;
  $("ak-task-name").value = t.name;
  $("ak-task-url").value = t.url;
  $("ak-task-words").value = t.words;
  $("ak-task-every").value = t.every;
  $("ak-task-problem").textContent = "";
  $("ak-task").classList.remove("hidden");
  $("ak-task-name").focus();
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
async function akLeaveRule() { return !akDirty() || grim.confirm("Leave without saving?", "What you changed in this file is lost.", "Leave", true); }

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

// MARK: Start

export default function (g, root) {
  ({ send, esc, toast } = grim = g);
  grim.style("panel.css");
  akDrawTry();
  avListen($("ak-talk"), send, () => akView, (what, id) => { if (what === "copy") toast("Copied"); else if (what === "bad") akWrongOpen(id); else toast("Kept as an example for next time."); });
  $("ak-tabs").addEventListener("click", async (e) => { const t = e.target.closest(".tab"); if (t && (akTab !== "rules" || await akLeaveRule())) { akGo(t.dataset.tab); if (ak && akRule && akRule !== "new") akOpenRule(akRule); } });
  $("ak-q").addEventListener("input", () => { akGrow(); avTyped($("ak-q").value, send); });
  avSlash($("ak-q"), $("ak-slash"), () => akView.commands || [], akAsk, () => akGrow());
  $("ak-q").addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); akSend(); } });
  $("ak-send").onclick = akSend;
  $("ak-stop").onclick = () => send("stop");
  $("ak-new").onclick = () => { akWrongClose(); send("clear"); $("ak-q").focus(); };
  root.addEventListener("click", async (e) => {
    const b = e.target.closest("[data-try], [data-ak-get], [data-ak-stop], [data-ak-use], [data-ak-remove], [data-ak-look], [data-rule]");
    if (!b) return;
    const d = b.dataset;
    if (d.try) akAsk(d.try);
    else if (d.akGet) send("aiFetch", { id: d.akGet });
    else if ("akLook" in d) send("aiLook");
    else if ("akStop" in d) send("aiFetchStop");
    else if (d.akUse) send("aiSet", { key: "model", text: d.akUse });
    else if (d.akRemove) { const m = ak.models.find((x) => x.id === d.akRemove); if (await grim.confirm(`Remove ${m.name}?`, `This frees ${akBig(m.gigabytes)}. You can download it again.`, "Remove", true)) send("aiRemove", { id: m.id }); }
    else if (d.rule && d.rule !== akRule && await akLeaveRule()) akOpenRule(d.rule);
  });
  $("ak-wrong-save").onclick = akWrongSave;
  $("ak-wrong-no").onclick = akWrongClose;
  $("ak-wrong-text").addEventListener("keydown", (e) => { if (e.key === "Enter") akWrongSave(); else if (e.key === "Escape") akWrongClose(); });
  $("ak-rule-new").onclick = async () => { if (await akLeaveRule()) { akOpenRule("new"); $("ak-rule-name").focus(); } };
  $("ak-trusted").onchange = () => send("set", { key: "trusted", text: $("ak-trusted").value });
  $("ak-shows-in").onchange = () => send("set", { key: "showsIn", text: $("ak-shows-in").value });
  $("ak-task-new").onclick = () => akOpenTask("");
  $("ak-task-no").onclick = () => $("ak-task").classList.add("hidden");
  $("ak-task-save").onclick = () => send("taskSave", { was: akTaskWas, name: $("ak-task-name").value, url: $("ak-task-url").value, words: $("ak-task-words").value, every: $("ak-task-every").value });
  $("ak-tasks").addEventListener("click", async (e) => {
    const d = e.target.closest("button")?.dataset;
    if (!d) return;
    if (d.taskRun) akAsk(`/${d.taskRun}`);
    else if (d.taskEdit) akOpenTask(d.taskEdit);
    else if (d.taskDelete && await grim.confirm(`Delete /${d.taskDelete}?`, "Grim also forgets what it saw on that page.", "Delete", true)) send("taskDelete", { name: d.taskDelete });
  });
  $("ak-rule-folder").onclick = () => send("ruleFolder");
  ["ak-rule-name", "ak-rule-use", "ak-rule-about", "ak-rule-text"].forEach((id) => $(id).addEventListener("input", akCount));
  $("ak-rule-save").onclick = () => send("ruleSave", { name: $("ak-rule-name").value, use: $("ak-rule-use").value, about: $("ak-rule-about").value, text: $("ak-rule-text").value });
  $("ak-rule-delete").onclick = async () => { if (await grim.confirm(`Delete ${akRule}?`, "Ask Grim stops following it. To only turn it off, choose “Off” instead.", "Delete", true)) { const name = akRule; akRule = null; akShowRule(); send("ruleDelete", { name }); } };
  $("ak-forget-habits").onclick = () => send("forget", { what: "habits" });
  $("ak-forget-examples").onclick = () => send("forget", { what: "examples" });
  $("ak-free").onclick = () => send("aiFree");
  document.querySelectorAll(".switch[data-ak]").forEach((s) => s.addEventListener("change", () => send("set", { key: s.dataset.ak, on: s.checked })));
  $("ak-think").addEventListener("change", (e) => send("set", { key: "think", text: e.target.value }));
  $("ak-keep").addEventListener("change", (e) => send("aiSet", { key: "keep", text: e.target.value }));
  $("ak-keys").onclick = () => grim.goTo("addons");
  document.querySelector("[data-ai=inGames]").addEventListener("change", (e) => send("aiSet", { key: "inGames", on: e.target.checked }));
  return {
    message(m) { if (m.type === "talk") renderTalk(m); else if (m.type === "all") renderAll(m); else if (m.type === "rule") akRuleSaved(m); else if (m.type === "task") { $("ak-task-problem").textContent = m.problem || ""; if (!m.problem) { $("ak-task").classList.add("hidden"); toast("Saved"); } } },
    shown() { send("show"); if (akView.ready && akTab === "talk") $("ak-q").focus({ preventScroll: true }); },
    search: [["What it can do", () => akGo("try")], ["Tasks", () => akGo("tasks")], ["Your rules", () => akGo("rules")], ["Model and options", () => akGo("options")]],
  };
}
