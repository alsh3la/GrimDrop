# Add-ons for Grim
Each folder here is one add-on. They aren't part of Grim.exe: the workflow *Add-ons* builds and publishes them, and Grim downloads one when you press **Add** on its Add-ons page.

| Folder | |
|---|---|
| [`ask-grim`](ask-grim/README.md) | Questions and commands in your own words, with an AI on this PC |
| [`bookmarks`](bookmarks/README.md) | Tidies a browser's bookmarks: duplicates, dead links, folders and titles |
| [`transcript`](transcript/README.md) | The words of a YouTube video or a subtitle file, to search, copy and save |
| `GrimPlugin` | What Grim and an add-on know of each other. Not an add-on |
| `shared` | Code that more than one add-on uses: the AI on this PC, searching the internet. Not an add-on |

## What's in one
```
my-tool/
  plugin.json       its name, what it does, what it needs
  my-tool.csproj    builds plugin.dll (copy it from ask-grim)
  MyTool.cs         one public class that derives from GrimPlugin
  web/page.html     its page in Grim, with page.css and page.js
  web/panel.js      only with "panel": its part of Spotlight's window, with panel.css
```
The folder's name is its id: small letters, numbers and `-`.

**plugin.json**: `name`, `about`, `icon` (what goes inside an `<svg viewBox="0 0 24 24">`), `needs` (what it uses, one plain sentence each: shown before it's added), and when it has them `leaves` (said before it's removed),
`shortcut` (`label`, `mods`: 1 Alt, 2 Ctrl, 4 Shift, 8 Win, `key`: Windows' key code, `about`), `panel` (`placeholder`, `result` with `{0}` for what was typed in Spotlight, `resultAbout`) and `shares` (names of folders it has together with other add-ons).

**The class** ([GrimPlugin.cs](GrimPlugin/GrimPlugin.cs)): `Start(IGrim grim)` when it's turned on, `OnMessageAsync(what, data)` for what its page sends, `Dispose()` when it's turned off. Everything it may use of Grim is in `IGrim`.
- `grim.Folder` is its own folder. Small `.json`, `.md` and `.txt` files in `grim.Folder/keep` go along in backups. Nothing secret belongs there.
- Work longer than a moment belongs in another thread; what the page sees is changed with `grim.Run`.

**page.js** is a module: `export default function (grim, root)`, called once with its page already there. It returns `{ message(m), shown(), search, closed() }`, all optional: a message from `grim.Show`, the page was opened, `[[name, run]]` for Ctrl+K, and the page goes away.
`grim` has `send(what, data)`, `esc`, `toast(text)`, `confirm(title, text, button, danger)`, `icons`, `goTo(page)`, `shortcut()`, `dot(on)`, `style(file)`, `base` and `preview`. Grim's own classes (`card`, `btn`, `row`, `tabs`, `switch`) can be used; ids need a prefix of their own.

**panel.js**: `export default function (grim, box, input)` returns `{ shown(), message(m), enter(text), typed(text), key(e) }`. `grim` has `send`, `esc`, `openPage()` and `foot(note, [[key, what, run]])`.

## What Grim can do for it
`await grim.DoAsync(name, with)` answers in plain words. What is in this list stays as it is.

| Name | With |
|---|---|
| `music` | `do`: play_song, play_playlist, pause, resume, next, previous, stop, volume, what_is_playing; `name`, `volume`, `place`: pc, party, discord |
| `music_bot` | `which`: party, discord; `on` |
| `shutdown_timer` | `do`: start, cancel, status; `action`: shutdown, restart, sleep, lock; `hours`, `minutes` or `at` (HH:mm) |
| `countdown` | `do`: add, list; `title`, `date` (yyyy-MM-dd HH:mm) |
| `keep_awake` | `minutes`, 0 to stop |
| `open_app` | `name` |
| `find_files` | `words`, `kind`, `days` |
| `open_file` | `number` from find_files, `folder` |
| `open_grim_page` | `page` |
| `pc_action` | `action`: a key of Spotlight's commands (`Spotlight.cs`), such as `grim.shot` |
| `pc_status` | |
| `graphics_memory` | the graphics card's memory in GB |

They don't ask first: an add-on that does something which can't be taken back asks by itself.

## Trying and publishing
```
python Plugins/pack.py <folder of a Grim you built>/Plugins      # that Grim then uses these instead of the published ones
dotnet run --project tests/addons -- <that folder>/Plugins       # every add-on has to pass this
```
*Actions › Add-ons › Run workflow* publishes what is on main. When `GrimPlugin.cs` changes so that add-ons built before don't work any more, the number in `AddOnStore.Api` and in the workflow's `TAG` goes up.
