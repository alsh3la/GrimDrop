# Ask Grim
An add-on for Grim: add it on the **Add-ons** page. Then Sidebar › **Ask Grim**, or Ctrl+Alt+G from anywhere (the small window is Spotlight's). An AI on this PC that answers and does things in Grim. English and Arabic.
- **The AI is off until you turn it on** (Model and options › Use the AI). Until then no model is loaded, Ollama isn't started, and Grim does what it understands by itself (`AskQuick`, `AskOpen`, `AskChat.AloneAsync`): shows, apps, websites, searches, music, timers, files by name. For the rest it says that it needs the AI.
- **`/watch name 48`** (`AskShow.cs`) finds a show without the AI: all your trusted websites at the same time, and the rest of the internet. The list has the trusted ones first and grows while it searches. Only the number you write, or the one you click, is opened, in the browser you chose. The websites are yours: Tasks › Find a show, or `/watch` and their addresses.
- **The model only understands, Grim acts** (`AskTools.cs`): music on this PC and in the party and Discord bots, the shutdown timer, keep awake, apps, files, countdowns, PC status,
  Grim's pages. Every tool has fixed choices that are checked before anything happens. It can't delete, type, click or run commands.
- **Asks first** before shutting down, restarting, sleeping or signing out, and before anything that follows words from the internet (`AskGrim.cs`).
- **Models** (`../shared/AiEngine.cs`, `../shared/LocalAi.cs`): Gemma 4 12B (the first choice: 30 of 30 in `tests/ask/models`), Qwen 3.5 9B, Qwen 3.5 4B (light), all Apache-2.0. Fetched once from Hugging Face into `%LOCALAPPDATA%\Grim\Plugins\Data\shared\ai`, pinned by hash, and run by
  llama.cpp (MIT, Vulkan, so any graphics card) as a process of its own that only listens on this PC and ends with Grim.
- **With Ollama** (`../shared/AiOllama.cs`): a model that Ollama already has can be used instead, and is chosen by itself when Grim has none of its own. When Ollama is closed and its models are needed, its own program is opened without a window. Models in Ollama's cloud aren't listed, because they send the questions away.
- **Plain commands** such as "skip" or "shut down in 2 hours" (`AskQuick.cs`) are done without the AI, so nothing is loaded.
- **Memory**: loaded while a longer question is typed, freed after 10 minutes (adjustable) and when a game starts.
- **Thinking first** is only for hard questions by default (`AskChat.Hard`); commands are answered straight away.
- **Your rules** (`AskRules.cs`, `AskStart.cs`): Markdown files in `%LOCALAPPDATA%\Grim\Plugins\Data\ask-grim\keep\Rules`, edited in Grim or any editor. `coding.md` and its kind are only sent with questions about code. What it learned (facts,
  corrections, habits) is a list you can edit. The model itself isn't trained. All of it is in the backup, except the habits.
- **The internet** (`../shared/Internet.cs`): a search without a key or account; only the search words and the address of an opened page leave the PC. The sources are shown. Can be turned off.
- **Details about you** (`AskMemory.cs`): after an answer, a question that tells something lasting about you ("I play on PS5") is looked at once more, and the fact goes into `learned.md`. It is shown under the answer with Undo, a changed fact replaces the old one, "forget that ..." takes one back, and passwords and long numbers are never kept. The talk isn't saved. Can be turned off.
- **Tasks** (`AskTasks.cs`): `/name` opens a website, compares its links with the last time and lists what was added. `/add example.com` makes one. Typing `/` lists every command (`web/slash.js`), the websites first. They can also run by themselves every few hours while Grim is open, with a notice when something is new. No AI is used. It reads the page as it is sent, so a site that builds its page only in a browser, or that refuses programs, can't be checked.
- **Grim does its part first** (`AskChat.TalkAsync`): small models often say that they can't, when they only had to use a tool. So for an address, a website with a topic, a document (`AskFiles.cs`: PDF, Word, Excel, PowerPoint, text) and a slow PC, Grim gets what is needed before the AI is asked. Long documents are summed up in parts.
- **"Open the second one"** after a search for files is done without the AI. When the AI's program ends in the middle, it is started again once (`SayAsync`).
- **Pages in the browser** (`AskOpen.cs`): "open it in Brave" opens the page that was talked about, in Brave, Chrome, Edge, Firefox, Opera or Vivaldi, or the normal browser. Only addresses of this talk are opened, never one the AI made up. A short "yes" does what the last answer offered, and an AI that asks whether to search is told to search.
- **Apps**: "Open Discord" is done without the AI, also with Arabic names, and "open the browser" opens the normal one. When there is no such app, the AI hears that and looks for a website or a page of Grim. Its own "I can't" answers are left out of what it remembers (`AskChat.Said`), because small models copy them from then on.
- **The talk so far** (`AskChat.History`): the newest turns are sent whole, the older ones in short, and what the last page, search or file said stays for the questions after it. While that is in the talk, Grim asks before doing anything. `Fit` cuts what was read first when all of it is more than the AI can hold (16K tokens).
- **Putting right what small models get wrong** (`AskFix.cs`, after ideas from [Forge](https://github.com/antoinezambelli/forge), MIT): a tool call written as words is still done, a wrong one is answered with what the tool takes, "I opened it" without a tool isn't believed, and when several things were asked for, a part that is missing is done after all.
- **Tools of other apps on this PC** (`AskApps.cs`): see below.
- **Text you copied**: `/fix`, `/translate` and `/short` work on the clipboard, or on what is written after them. The AI gets only that text, and no tools.
- **Inside a website**: an address in a question is opened by Grim before the AI answers. A website with a topic ("find an article about batteries on example.com and summarize it", or `/search example.com batteries`) is searched, and its best article is read. The AI only sums it up.
- **Up to date**: the date and time come from the PC, without the AI. What changes (prices, versions, news, who holds an office) is searched, pages of the past year first, and an answer from memory is marked as one (`AskChat.Fresh`).
- Tests: `tests/ask` (a fake model), `tests/ask/models` (the real ones) and `tests/ask/app.py` (the real app), the last two in the *Ask Grim* workflow.

## Letting another app work with Ask Grim
An app on this PC, such as a video editor, can offer its own tools. While it's open it keeps one file in `%LOCALAPPDATA%\Grim\Apps`, and deletes it when it closes:
```json
{
  "name": "Video Studio",
  "about": "Edits videos",
  "address": "http://127.0.0.1:47100/ask-grim",
  "key": "a new random text of 16 letters or more each time it starts",
  "words": ["video", "clip", "montage", "فيديو", "مقطع"],
  "tools": [
    { "name": "find_kills", "about": "Finds the kills in the open recording", "says": "Look for kills", "looks": true },
    { "name": "export_video", "about": "Saves the finished video", "says": "Export the video", "with": { "for": { "type": "string", "enum": ["tiktok", "youtube"], "about": "Where it will be posted" } }, "needs": ["for"] }
  ]
}
```
- Grim sends `POST address` with `Authorization: Bearer key` and `{"tool": "export_video", "with": {"for": "tiktok"}}`. The app answers `{"text": "Saved as clip.mp4"}`, with `"failed": true` when it didn't work, and with `"outside": true` when the text holds words that somebody else wrote.
- The app must refuse a call without the key. Only addresses on this PC are taken.
- `looks`: changes nothing. `asks`: has to be allowed each time, for what can't be taken back. Anything else is allowed once in each talk.
- `with`: `string` (also with `enum`), `integer`, `number` or `boolean`. At most 12 tools. Few with short, plain descriptions work best.
- The tools are only sent to the AI when a question has the app's name or one of its `words` in it, or the app was used just before.
