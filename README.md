![Grim](Assets/Source/grim-banner.svg)

# Drop for Windows

> **Renamed to Grim.** The app is now `Grim.exe` (window, tray and notifications say Grim). On first start it moves
> `%LOCALAPPDATA%\Drop` → `%LOCALAPPDATA%\Grim` (identity key, paired devices, settings) and `Downloads\Drop` →
> `Downloads\Grim`, and moves the "Start with Windows" entry, so nothing needs pairing again. The wire protocol and
> Bonjour service (`_grimdrop._tcp`) are unchanged, so Grim on iPhone and Grim Finder on Mac keep working.


Windows port of Grim's Mac Drop: it sends files between an iPhone, a Mac and a PC on the same Wi-Fi.
It's a WinUI 3 app built with Windows App SDK 2.x and .NET 10. It runs unpackaged and self-contained.

## Run
Open `Drop.csproj` in Visual Studio 2026, choose **x64**, and press F5.

The first time it runs, Windows Firewall will ask about Drop. Allow it on **Private networks**.
Your Wi-Fi network profile must also be set to **Private**, or Bonjour won't be found.

## UI
The window hosts a web page in **WebView2** (`Web\index.html`, `app.css`, `js\*.js`), styled like Reims-Go's dark theme.
`WebBridge.cs` connects it to `DropSession`: state goes to the page as JSON, commands come back as messages,
and files dragged onto the page arrive as `CoreWebView2File` paths. Open `Web\index.html` in a browser to preview
it with sample data. WebView2 Runtime ships with Windows 11.

## How it maps to the Swift code
| Swift | Windows |
|---|---|
| `DropSession` (MultipeerConnectivity) | `DropSession.cs` (DNS-SD + TCP) |
| `MCPeerID` | `DropPeer` |
| `DropTransfer` | `DropTransfer` (observable) |
| `pendingInvite` alert | pairing dialog in the page (Always Allow / Allow Once / Decline) |
| `LibraryDropView` | `Web\index.html` + `WebBridge.cs` |
| Documents/Mac Drop | `%USERPROFILE%\Downloads\Drop` |
| trusted peers (UserDefaults) | `%LOCALAPPDATA%\Drop\trusted.json` |
| folder → `LibraryZip` | folder → `ZipFile.CreateFromDirectory` |

## Protocol v2 (identical in `DropSession.swift`)
- **Discovery:** Bonjour `_grimdrop._tcp`. Apple devices can also use peer-to-peer Wi-Fi with each other.
- **Hello** (plaintext, both ways): `[1][len u32][{"name","v":2,"e":ephemeral,"s":identity}]`. Keys are P-256 X9.63, base64.
- **Keys:** `HKDF-SHA256(ee‖es‖se, SHA256("grimdrop2"‖Ei‖Si‖Er‖Sr), "grimdrop2 keys", 68)`, giving one key for each direction plus the 6-digit code.
- **Records:** `[len u32][AES-256-GCM ciphertext][tag]`. The nonce is `0000‖counter u64`. The plaintext is `[kind][JSON]` or `[5][bytes]`.
- **Flow:** accept/decline → offer → ready/reject (free-space check) → data… → end{sha256} → done/failed. Each side sends a ping every 5 s and drops the connection after 20 s of silence.
- **Pairing:** the first connection shows the same code on both devices. "Always Allow" pins the other device's identity key in `%LOCALAPPDATA%\Drop\paired.json`. This PC's own key is in `identity.bin`, protected with DPAPI.

### Protocol tests
`tests/protocol/protocol-vectors.json` holds fixed keys, records and messages with the exact bytes they must produce.
The same file is in alsh3la/WZ (`Tests/Protocol`), so the C# and Swift code are checked against the same values on every PR.
- Run them here with `dotnet run --project tests/protocol`.
- To change the protocol: edit `make_vectors.py`, run it, merge here first, then copy the JSON to WZ.

## Power control (v2 extension)
- **power** `{id, name}` with `name` = `shutdown` | `restart` | `sleep` | `lock` | `cancel` → `done` or `failed{reason}`.
  Accepted only from devices paired with **Always Allow**, and only when **Power control** is on in Drop (off by default).
  Shutdown/restart wait 10 s (`cancel` or `shutdown /a` stops them).
- **info** `{name, macs, bcast}`: sent by the PC to paired devices right after connecting, so they can send a
  Wake-on-LAN magic packet later (MACs of the active wired/Wi-Fi adapters, wired first, plus the subnet broadcast).
- Older Drop versions ignore both kinds.

## Monitoring (v2 extension)
- **stats** `{id}` → `done{id, stats}` with `stats` = `{cpu, ram, ramTotal, gpuName, gpu, gpuTemp, gpuPower, fan, vram, vramTotal, uptime}`
  (%, bytes, °C, W, seconds; missing values are left out). Paired devices only. GPU values come from NVIDIA's `nvml.dll`;
  Windows has no CPU temperature API without a driver, so there is none.
- **shot** `{id}` → `done{id, name}`, then the JPEG of every monitor arrives as a normal file transfer.
  Needs **Screenshots** on in Drop (off by default); refused while the PC is locked.
- **alert** `{name, text}`: PC → paired devices, no reply. Sent when the GPU reaches **GPU temperature alert**
  (default 85 °C, at most every 10 minutes).


## Phone microphone (v2 extension)
The iPhone becomes a microphone for Zoom, Teams, Discord… on this PC (`PhoneMic.cs`, `DropMic.swift`).
- **mic** `{id, name: start|stop, rate: 48000}` → `done` or `failed{reason}`. Paired (**Always Allow**) devices only, one phone at a time.
- **audio** `[24][PCM]`: 20 ms of 48 kHz mono 16-bit little-endian PCM per record, no reply.
- Windows doesn't let apps add a microphone, so Grim plays the audio into **VB-Audio Virtual Cable** (free, vb-audio.com/Cable,
  install once). In Zoom choose **CABLE Output** as the microphone.
- WASAPI shared mode (event driven, Windows converts to the cable's format). Playback starts after 60 ms of audio; more than
  250 ms queued drops the oldest, so the delay stays low after a Wi-Fi hiccup. The phone also drops packets if the link backs up.
- Grim lists `mic` in hello `caps`; older phones never see the button.


## Countdowns (v2 extension)
The same list as Grim › Countdowns on the iPhone. **Transfer my Countdown list** on the iPhone starts it; after that both merge by themselves.
- **countdowns** `{id, name: "push", text}` → `done`, both ways; iPhone → PC also `{id, name: "pull", size: part}` → `done{text, size: parts}`. Paired devices only.
- `text` is `{"v":1, "events":[…], "deleted":{id: when}}`. The last edit (`modifiedAt`) wins, a deletion wins over older edits. Rules: `CountdownMerge.cs` here, `CountdownSync.swift` in WZ; keep them the same. Tests: `tests/countdowns`.

## Install and updates
- A published `Grim.exe` keeps itself in `%LOCALAPPDATA%\Programs\Grim`. Opening another copy installs it if it's newer, otherwise opens the installed one (`AppInstall.cs`). *Start with Windows* and shortcuts are pointed there. Builds made on this PC don't take part.
- **Update automatically**: downloads in the background, checks SHA-256 and restarts when nothing is going on (`MainWindow.WhyNotRestart`), or at the next start. Test: `tests/install.ps1`.
- **Update and restart** (Home) does it right away. If the old Grim hangs while closing, it ends itself after 12 seconds, and the new one ends it after 15.

## Game Boost
Sidebar › **Game Boost** scans the apps running in your Windows session and groups them per program:
- **Recommended to close** (ticked): browsers, cloud sync (OneDrive, Dropbox, iCloud…), work apps (Teams, Zoom, Slack…),
  background helpers (Adobe, Java updater…) and Windows extras (Widgets, Phone Link…).
- **Other apps** (not ticked): everything else you run, including games, chat (Discord), music and launchers (Steam, Epic…).
- **Always kept** (can't be ticked): anything in `C:\Windows`, services and other sessions, security software, drivers and
  hardware tools (NVIDIA, Realtek, ASUS, Logitech…), anti-cheat, remote access (Sunshine, Tailscale, Parsec…),
  gaming tools (Afterburner, RTSS, Lossless Scaling, OBS) and Drop itself.

**Close** asks each app to close normally first (like clicking ✕). Background-only processes that don't exit are ended.
Apps with a window that stay open (maybe asking to save) are left alone and marked *Still open*; **Force close** ends them.
Child processes of other programs are never ended, so a game started by a launcher keeps running.

**Reopen** starts the closed apps again, with their startup flags from the Run key when they have one (e.g. tray apps
start minimized). Store/Windows apps aren't reopened: Windows starts them itself when needed. The list is saved in
`%LOCALAPPDATA%\Drop\gameboost.json`, so Reopen still works after restarting Drop.

### Automatic boost and games
- **Boost when a game starts** (off by default): every 4 s Drop checks the app in front. A game in your list, or a
  full-screen app from a game folder (Steam `steamapps\common`, Epic, Riot, Xbox, Rockstar, EA, Ubisoft, GOG, Call of Duty…),
  triggers a boost: the game's own list of apps, or the recommended ones. The game itself is never closed.
- **Reopen apps when the game closes**: when that game's process exits, the closed apps come back.
- **High performance power plan**: `powercfg /setactive SCHEME_MIN` while boosted; the previous plan is saved in
  `gameboost-settings.json` and restored on Reopen (or with *Restore now*), even after Drop restarts.
- **Games**: found automatically or added from running apps. *Use ticked apps* saves the ticked apps as that game's list.
- **boost** `{id, name: boost|reopen}` → `done{id, text}`: the same from a paired device (Grim › PC), only with Power control on.

## Games
Sidebar › **Games** lists every installed game (`InstalledGames.cs`), and the ones Game Boost knows, each once, with artwork.
- It reads what the launchers write down, never a game's process, and nothing while a game runs. Steam: `libraryfolders.vdf` and
  `appmanifest_*.acf`. Epic: `Manifests\*.item`. Xbox: `MicrosoftGame.config` on each drive. GOG, Ubisoft, Battle.net and Riot: their
  registry keys. EA: `__Installer\installerdata.xml`.
- Click a game for its page: change its artwork, open its folder, hide it, choose the apps Game Boost closes for it (once it was
  played with Grim open), or remove one you added. The arrow next to **Play** holds the ways to play it, **…** the rest. Right click does the
  same from the library. **Add a game…** takes any .exe.
- **Play** starts the game with its launcher (Steam, Epic, Ubisoft Connect, Xbox) or its own program. **Pick the .exe to play…** chooses
  another program, or the one for a game Grim can't start by itself.
- **Max performance…** lists the background apps, closes the ticked ones, starts the game and quits Grim once the game runs
  (`GameBoostMax.cs`). What Game Boost always keeps and the game's own launcher stay. If the game doesn't start within 3 minutes, Grim stays open.
  Open Grim after playing: the power plan and, with *Reopen apps when the game closes*, the apps come back.
- The banner at the top goes through the games of the list below that have a background, from the last played one, every 8 seconds.
  It stands still under the mouse, in the tray and while a game runs.
- Hidden games, picked programs and last-played times are in `%LOCALAPPDATA%\Grim\games.json`.

### Wishlist
Games › **Wishlist** keeps the games you'd like to buy (`GameWishlist.cs`, `Web/js/wishlist.js`), 200 at most.
- Typing in the box filters the wishlist. **Search** looks for new games in Steam's store and, signed in to your account, in IGDB; GameBrain only when neither
  knows any. Each result says whether you already have it.
- Each game shows its name, genres, studio, date and price: the lowest at official stores and key shops now, and the lowest ever, from GG.deals in US dollars.
  Prices need your account, are asked for only while you open the wishlist, and are kept for 3 hours.
- The list is in `wishlist.json` and goes in the setup backup and sync. Covers are in `Artwork\wishlist`.

### Artwork
Covers, banners, backgrounds and logos are found by themselves (`Artwork.cs`, `ArtworkSources.cs`), in this order: what Steam saved on
this PC, Steam's store (no key needed), and [SteamGridDB](https://www.steamgriddb.com) with your own free key. Games from other launchers are looked
up by name, and only an exact match counts (the edition may differ), so a game without one keeps a plain tile.
- **Change artwork** shows what there is for each kind. It names the source of the picture in use. Search under
  another name, use a picture from this PC, or go back to automatic.
- **Artwork settings** turns the online part off, and takes the SteamGridDB key. The key is encrypted for your Windows account
  (`steamgriddb.bin`) and is never in a backup. Its terms allow personal use only, so Grim has no key of its own.
- Pictures are in `%LOCALAPPDATA%\Grim\Artwork`, which pictures belong to which game in `artwork.json`. What you chose goes in the setup backup:
  your own pictures (20 MB at most) inside it, the others by their address.

### Details
A game's page also shows what it is: description, release date, studios, genres, scores, screenshots, PC requirements and links
(`GameDetails.cs`, `GameInfo.cs`, `GameInfoSources.cs`, `Web/js/gameinfo.js`).
- **Sources:** Steam's store first (no key). Signed in to your account, also IGDB, and GameBrain for games neither of them has. Their keys stay in
  the account service: `deploy.bat -Games` (`Account/README.md`). Each part comes from the first source that has it; scores are shown side by side.
- **Which game:** Steam games by their number, others by name, and only when exactly one game has that name. **Wrong game?** in the page's **…** menu says which
  game it is and finds the right one, for the details and the artwork. Corrections are in `gamedetails.json` and go in the setup backup and sync.
- **Where to buy:** the lowest price now and ever at official stores and at key shops, from [GG.deals](https://gg.deals), in US dollars. Asked for only when a
  page is opened, and kept for 3 hours. Its free plan wants every buying link to go to GG.deals, so there are no links to the stores' own offers.
- Screenshots, the long description, PC requirements and *Where to buy* open and close with a click. Grim remembers it for all games.
- **Kept on this PC:** details in `%LOCALAPPDATA%\Grim\GameDetails`, small screenshots in `Artwork\details`. Once the Games page was opened, missing and
  old ones are looked up in the background, one game every few seconds: after 30 days, or 7 for games that aren't out or weren't found.
  Nothing is fetched while a game runs, or when **Artwork settings › Find artwork and details online** is off.

## Internet access
Maintenance › **Block a program…** keeps a program off the internet with Windows Firewall's own rules, in and out, so it holds when
Grim is closed. **Block a folder…** does it for every .exe in a folder, e.g. a game with its launcher. Programs that another tool or
script blocked completely are listed too, and **Allow** removes the block. Windows' own programs can't be blocked. Needs permission
from Windows each time; the script that runs is `Scripts\BlockInternet.ps1`.

The page **Internet** has the same button on each app:
- **Today, 7 days, 30 days**: what each app received and sent, from Windows' own record (the one behind its Data usage page) for the network
  the PC is on. It can run an hour behind. A green dot is an app with an open connection to the internet (`NetUsage.cs`).
- **Live**: each app's speed, every second. Only an administrator can measure other programs, so Windows asks, and a second Grim.exe without
  a window does it (`NetMeter.cs`) until you press Stop or Grim closes. It counts sizes from Windows' own event log of the network, for
  addresses on the internet only; what is in the traffic, and with whom, is neither read nor kept.
- Windows' own programs and Store apps have no Block button: Windows needs the first, and the second change their path with every update.

## Apps
Sidebar › **Apps** has two tabs.

**My apps** (`AppCategories.cs`, `MyApps.cs`): your own categories, such as *Video editing* or *Tools and utilities*, each with a name, an icon and apps. One click opens an app.
- **Add apps** lists everything in Windows' Start. An app that isn't there, such as a portable one, is added with **Pick an .exe…** and opened from where it is.
- Right-click an app to rename it, move it to another category, open it as administrator (`.exe` only) or pick another `.exe`. *Not found* means its file is gone
  or Start doesn't have it any more. Removing an app or a category never touches the app itself.
- Search (Ctrl+K) opens them too. Saved in `%LOCALAPPDATA%\Grim\apps.json`, and part of the backup.

**Installed** (`AppManager.cs`, `AppUpdates.cs`) lists what Windows' Settings and the Store list as installed.
- **Update all** and **Update** use winget, Microsoft's own installer (App Installer, part of Windows 11): it downloads from the app's maker,
  checks the download and runs the installer silently, one app after the other. Open apps may close, so Grim asks first. Updates are looked
  for when the page is opened and the last look was over 6 hours ago. Apps whose installed version winget can't tell are left out.
- **Uninstall** asks, then runs the app's own uninstaller (or removes the Store app). Grim never deletes an app's files itself;
  Maintenance › Leftovers finds what stays behind.

## Text shortcuts
Sidebar › **Text shortcuts**: type `;mail` in any app and it becomes your text (`TextShortcuts.cs`, `TextShortcutKeys.cs`). `{date}`, `{time}`
and `{cursor}` (where the cursor ends up) are filled in.
- A shortcut starts with a symbol, so ordinary words never set it off, and works the moment its last letter is typed.
- Grim looks at the keyboard only while there are shortcuts and they're on, and never while a game runs. It keeps the last few letters in
  memory and forgets them at a click, Enter or another window; nothing typed is saved, logged or sent.
- Windows doesn't show Grim the keys typed in apps that run as administrator, so shortcuts don't work there.
- They are in `%LOCALAPPDATA%\Grim\shortcuts.json` as plain text: no place for passwords.

## Converter
Sidebar › **Converter** turns files into other formats on this PC (`Converter.cs`, `ConvertRules.cs`). Drop files or folders on the page, or choose
**Convert…** in Files. The original is never changed and nothing is overwritten: a taken name gets a number.
- **Pictures** (JPG, PNG, WebP, HEIC, AVIF, TIFF, camera RAW…) to JPG, PNG, WebP, PDF (each its own, or all in one), ICO, TIFF or BMP. Windows does it
  (`ConvertPictures.cs`); what it can't open, such as HEIC without the paid HEVC extension, goes through FFmpeg.
- **Videos and GIFs** to MP4 (H.264 or H.265), MKV, WebM, GIF or only their sound. H.264 at best quality and original size is copied as it is, without loss.
  HDR becomes ordinary colours. **Sound** to MP3, M4A, WAV, FLAC or Opus.
- **PDF** pages to JPG or PNG, in a folder when there are several. **Word, Excel and PowerPoint** files to PDF, with the Office on this PC
  (`ConvertOffice.cs`, macros off); without Office they can't be converted.
- FFmpeg (39 MB, free, GPL) is fetched once from PyPI when it's first needed, checked against a fixed SHA-256, and kept in
  `%LOCALAPPDATA%\Grim\Converter`. It runs below normal priority. Choices are in `converter.json`.
- Files are written under a `~grim-….part` name and named properly when finished. 500 files at a time. Test: `tests/convert`.

## Maintenance
Sidebar › **Maintenance** scans and cleans, with the size of each item:
- **Temporary files**: `%TEMP%` and `C:\Windows\Temp` (where allowed); files from the last 24 h stay.
- **Crash dumps and error reports**: `%LOCALAPPDATA%\CrashDumps`, Windows Error Reporting (per user).
- **Browser caches**: Chrome, Edge, Brave, Vivaldi, Opera, Opera GX (every profile: Cache, Code Cache, GPUCache,
  Service Worker caches, shader caches) and Firefox (`cache2`, `startupCache`, `thumbnails`). Only cache folders:
  cookies, logins, history, tabs and extensions stay. Skipped while the browser is running.
- **Discord cache** (Cache, Code Cache, GPUCache; skipped while Discord runs).
- **Shader caches** (DirectX `D3DSCache`, NVIDIA DXCache/GLCache): off by default, games rebuild them (first-launch stutter).
- **DNS cache** (`ipconfig /flushdns`) and **Recycle Bin** (off by default, asks first, never automatic).

Files in use are skipped, links/junctions are never followed, only folder contents are removed.
**Restore point**: creates one for C: through an elevated PowerShell (Windows asks); the once-per-24-h limit is lifted
for that point and put back. Buttons open System Restore and System Protection.
**Automatic cleaning**: weekly / every 2 weeks / monthly, for the ticked safe items, while Drop runs and not while a game
is detected by Game Boost. **Windows tools**: Disk Cleanup, Storage Sense, Optimize drives, Windows Update, Startup apps.

## Files
Sidebar › **Files** lists your files by kind: pictures, videos, audio, documents, screenshots, archives, installers and what came from
your devices, with counts and sizes, how full the drives are, and the newest files. A tile opens its list: search, sort, one folder only,
then open, show, send, put on the Shelf, tag, move or delete.
- **Choose folders**: Desktop, Downloads, Documents, Pictures, Videos, Music and the received-files folder to begin with; add any folder or
  drive. Left out everywhere: hidden and system files, links, Windows, Program Files, AppData, game libraries, developer folders
  (`node_modules`, `.git`, a project's `bin` and `obj`), unfinished downloads and shortcuts.
- **The index** (`FileIndex.cs`, `%LOCALAPPDATA%\Grim\files.db`, SQLite): names, places, sizes and dates only, never contents, so files that
  are only in OneDrive aren't downloaded. A low-priority thread scans at every start, follows changes while Grim runs, and waits while a game
  runs. It can be deleted: the next start makes it again. Kinds and what is left out: `FileKinds.cs`.
- **files-history.db** can't be made again: which device a file came from (also after it's moved or renamed) and each drive's free space, once a day.
- **files.json**: the chosen folders, tags, favorites, collections. It goes in the setup backup; the databases stay on the PC.
- **Folders** (`FolderView.cs`): any folder as it is on the disk, with a tree, a path, back and forward, and a second folder beside it.
- **Preview** (`FilePreview.cs`, `WindowsFiles.cs`): pictures (HEIC through Windows), video, sound, text, PDF, what is in a `.zip`. Space opens it large.
  A song plays in the player at the bottom, which goes on while you look at other files and pages.
  Videos play as far as WebView2 can; the rest opens in the usual player.
- **Screenshots** by day or game, with a search in the words on them (`FileReader.cs`: Windows' own text reading, only while the PC is idle).
- **Collections** (`FileCollections.cs`) are saved filters. **Tags and favorites** (`FileMarks.cs`) follow a file by Windows' file number when it's
  renamed or moved, and are kept for 90 days when it can't be found. `tag:name` finds them in Spotlight.
- **Storage** (`StorageMap.cs`): what fills a drive, what grew since the last look, exact duplicates (size, then ends, then everything), old
  installers. Nothing is ticked beforehand, and of every duplicate one copy always stays.
- **Changing files** (`FileOps.cs`): new folder, rename (many at once too), cut, copy, paste, drag, delete, `.zip`. Every step is written to
  `files-changes.db` before it happens, so **Changes** can undo it, and a power cut leaves no half files. Nothing is overwritten without asking, a
  move to another drive compares the copy before the originals go, and everything deleted goes to the Recycle Bin; where there is none (USB
  sticks, network folders) Grim doesn't delete. Windows, Program Files, ProgramData and AppData are never changed.
- **Downloads** (`FileSorter.cs`, `downloads.json`): a new file moves to the folder its rule says, by kind or by words and endings in its name,
  after 1 minute to 1 week. Off until it's turned on, and then only for what arrives from that moment; what is there already is listed with
  where it would go, and moves with one button. Folders, unfinished downloads, files that are open and files without a rule stay, nothing moves
  while a game runs, and a file that was put back (Undo or by hand) isn't sorted again. A torrent that is still being shared stops when its file moves.
- The page (`Web\js\filelib.js`) names files by their id in the index. Small pictures come from `https://thumbs.grim.invalid/<id>`, an
  address that can't exist, which `WebBridge.Files.cs` answers itself.

## Browsing this PC from Grim
Settings › **Files** › *Let paired devices browse files* (off by default). Grim on iPhone can then open Desktop, Downloads,
Documents, Pictures, Videos, Music and the received-files folder (plus every drive with *Include every drive*) and
download files; folders arrive zipped.
- **list** `{id, name: path}` → `done{id, path, entries:[{n, d, s, m, p?}], text?}`; `name` empty = the allowed places.
- **fetch** `{id, name: path}` → `done{id, name}`, then the file as a normal transfer.
Paths are resolved and must stay inside an allowed place; hidden/system files and links/junctions are never listed or
followed. Long folders are cut to fit one record (the reply says so).

## Git
Sidebar › **Git** lists every repository under your project folders (searched 4 levels deep, skipping node_modules,
bin, obj, Pods…): branch, commits to pull (↓) and to push (↑), local changes and the last commit.
- **Fetch all** asks every remote for news; **Pull all** then pulls the repositories that are behind and clean.
  Pull is always `git pull --ff-only`: no merge commits, local changes are never touched, diverged branches are reported.
- Per repository (⋯): Pull, Fetch, VS Code, Visual Studio (when there's a .sln/.slnx), Terminal, Explorer, GitHub, Hide.
- **Fetch every 30 minutes** (optional) notifies you when something can be pulled.
Uses the installed Git (PATH or Git for Windows); never asks for passwords (`GIT_TERMINAL_PROMPT=0`), and status
doesn't lock the index (`GIT_OPTIONAL_LOCKS=0`). Settings in `%LOCALAPPDATA%\Grim\git.json`.

## Microphone and text grab
- **Settings › Microphone**: global shortcut (default Ctrl+Alt+M) mutes every active microphone through Core Audio
  (the same mute as Windows), with an on-screen "Mic muted" badge and an optional sound. Also in the tray menu and Home.
- **Clipboard › Text from the screen**: global shortcut (default Ctrl+Alt+T) freezes the screen; drag over text and
  Windows OCR (offline, `Windows.Media.Ocr`) copies it. Every installed OCR language is tried and the best reading kept.
  *Add Arabic* installs `Language.OCR~~~ar-SA` (Windows asks for permission). Recent grabs keep the picture
  (copy, save to Pictures\Grim) in memory only.
Shortcuts are recorded in the page (press the keys); one already used by another app is refused with a message.

## Capture
Sidebar › **Capture** takes screenshots and records the screen (`Capture.cs`). Default shortcuts: Ctrl+Alt+S for a screenshot, Ctrl+Alt+R to start and
stop a recording; a third, for the whole screen at once, has no keys until you choose some. Both are also in the tray menu and Spotlight.
- **Choosing** (`ScreenSelect.cs`, the same as text from the screen): drag over an area, click a window, or press Enter for the whole monitor.
- **Screenshots** are saved as .png in Windows' own Screenshots folder and copied, so Files › Screenshots lists them, by game when one was open.
- **Recordings** (`ScreenRecorder.cs`) are .mp4 files in `Videos\Screen Recordings`: Windows.Graphics.Capture gives the pictures, `CaptureAudio.cs` mixes
  the PC's sound and the microphone, and Windows' encoder writes H.264 and AAC, on the graphics card when it can. 60 or 30 pictures a second.
- **While recording** a small bar shows the time and Stop, with a red line around the area (`RecordBar.cs`). Windows leaves both out of the video.
- **In games** nothing is drawn over the game: the shortcuts take the whole screen without asking and a short beep tells that it starts and ends.
- Good to know: a recorded window is its place on the screen, so what is moved over it is recorded too. Screens wider than 4096 pixels are made smaller.
  A recording ends by itself when less than 1 GB is free. Until it is complete the file is called `.part`; one cut off by a crash can't be played.

## Ask Grim
Sidebar › **Ask Grim**, or Ctrl+Alt+G from anywhere (the small window is Spotlight's). An AI on this PC that answers and does things in Grim. English and Arabic.
- **The model only understands, Grim acts** (`AskTools.cs`): music on this PC and in the party and Discord bots, the shutdown timer, keep awake, apps, files, countdowns, PC status,
  Grim's pages. Every tool has fixed choices that are checked before anything happens. It can't delete, type, click or run commands.
- **Asks first** before shutting down, restarting, sleeping or signing out, and before anything that follows words from the internet (`AskGrim.cs`).
- **Models** (`AskEngine.cs`): Qwen 3.5 9B (normal), Qwen 3.5 4B (light), Gemma 4 12B, all Apache-2.0. Fetched once from Hugging Face into `%LOCALAPPDATA%\Grim\Ask`, pinned by hash, and run by
  llama.cpp (MIT, Vulkan, so any graphics card) as a process of its own that only listens on this PC and ends with Grim.
- **With Ollama** (`AskOllama.cs`): a model that Ollama already has can be used instead, and is chosen by itself when Grim has none of its own. Models in Ollama's cloud aren't listed, because they send the questions away.
- **Plain commands** such as "skip" or "shut down in 2 hours" (`AskQuick.cs`) are done without the AI, so nothing is loaded.
- **Memory**: loaded while a longer question is typed, freed after 10 minutes (adjustable) and when a game starts.
- **Thinking first** is only for hard questions by default (`AskChat.Hard`); commands are answered straight away.
- **Your rules** (`AskRules.cs`, `AskStart.cs`): Markdown files in `%LOCALAPPDATA%\Grim\Ask\Rules`, edited in Grim or any editor. `coding.md` and its kind are only sent with questions about code. What it learned (facts,
  corrections, habits) is a list you can edit. The model itself isn't trained. All of it is in the backup, except the habits.
- **The internet** (`AskWeb.cs`): a search without a key or account; only the search words and the address of an opened page leave the PC. The sources are shown. Can be turned off.
- Tests: `tests/ask` (a fake model), `tests/ask/models` (the real ones) and `tests/ask/app.py` (the real app), the last two in the *Ask Grim* workflow.

## Translate
Sidebar › **Translate** reads text and codes on the screen (`ScreenTranslate.cs`). Default shortcuts: Ctrl+Alt+L for text, Ctrl+Alt+Q for a QR code. Also in Spotlight.
- **Text**: drag over an area or click a window. Windows OCR reads it (`ScreenText.cs`), lines become whole sentences (`TranslateRules.cs`), and a small window beside it
  shows the translation (`TranslateWindow.cs`, `Web/translate.html`). English becomes Arabic, Arabic becomes English; other languages can be added.
- **On this PC**: the translator is Firefox's. The program is in `Web/translate` (Bergamot, MPL-2.0, unchanged; `engine.js` is Grim's), the languages are fetched once from
  Mozilla into `%LOCALAPPDATA%\Grim\Translate`, each file pinned by its hash (`TranslatePacks.cs`). Text is sent nowhere, except by the *Google Translate* button, which opens the browser with it.
- **Reading a language on the screen** needs Windows' reader for it (`Language.OCR~~~…`); the page adds it and Windows asks. Without it, typed text still works.
- **Codes** (`CodeReader.cs`, ZXing.Net, Apache-2.0): first the whole screen, then the area you choose. QR, Data Matrix and Aztec; barcodes in a chosen area. A link shows its real site and only opens
  when you say so; only web and mail addresses can be opened.
- **In games** nothing is drawn over the game: the whole screen is read and the answer waits on the page.
- The page also translates typed text, and lists recent ones (in memory only).

## Remote
Sidebar › **Remote** shows this PC in a browser on another device, such as the iPhone, and lets it be controlled there. The work is done by
[TailRemote](https://github.com/lewisorton/tailremote) (AGPL-3.0), a program of its own: `TailRemote.cs` fetches its official installer from GitHub, checks its
SHA-256 and who signed it, installs it, runs its commands and asks its local address how it is. `RemoteControl.cs` decides when it is on.
- **Off until you turn it on**: on the page, in the tray menu, with Spotlight or Ctrl+K. A dot in the sidebar shows that it's on.
- **Anywhere, through Tailscale**: needs Tailscale on this PC and the other device, with MagicDNS and HTTPS Certificates on. Scan the QR code or copy the address.
  Every device in your Tailscale can then control the PC without being asked.
- **Home Wi-Fi**, off by default: with a code, or your OK on this PC. It isn't encrypted like Tailscale, so only for a network you trust.
- **Options** (`RemoteRules.cs`): on with Grim, off when Grim is quit, off after a while alone, paused in games, keep the PC awake, a notification when
  someone connects or leaves, lock the PC afterwards. Nobody who is connected is cut off by these.
- **Reach the locked PC** adds TailRemote's Windows service. It's then on from the moment Windows starts, and Windows asks each time it's turned on or off.
- **Grim on the iPhone** (alsh3la/WZ, Menu › Remote Control) shows the PC inside the app. A paired iPhone gets the address by itself and may turn this on and off
  (`DropSession.Remote.cs`), unless "My iPhone can turn it on" is off.
- **Updates**: the page offers a newer TailRemote and installs it the same checked way. Removing it: Apps, or Windows' own list.
- Good to know: it needs an Intel or AMD PC. One device can't be cut off alone; turning it off ends all of them.

## Vault
Sidebar › **Vault** is a private folder that opens only with its PIN or Windows Hello (`Vault.cs`; the file format is in `VaultFile.cs`, the keys in `VaultKeys.cs`).
- **Putting files in**: add them on the page, drop them on it, or Files › right-click › *Move to the vault…*. Each file is written locked, read back and compared, and only then
  the original goes to the Recycle Bin (or is deleted, or stays; your choice). **Taking out** works the same way around and never overwrites anything.
- **If you forget the PIN**: the recovery code, 25 letters that Grim shows when the vault is made, opens it, and you choose a new PIN. **On a new PC**: copy the vault's folder,
  choose *I already have a vault* and type the code. **Without the PIN and the code nobody can open it**, Grim included.
- **Wrong PINs** only make you wait: four are free, then 30 seconds, doubling up to an hour. Nothing is ever erased. The PIN works on this PC alone: a copied folder can't be opened by guessing it.
- **Inside**: folders, search, pictures, videos, songs, PDFs and texts shown without writing them to the drive. *Open in its program* does write a readable copy to
  `%LOCALAPPDATA%\Grim\VaultOpen`; changes go back in, the older version goes to Deleted, and the copy is removed when the program is done or the vault locks.
- **Options**: when it locks (time, Windows locked, closed to the tray, another page), Windows Hello, originals, how long deleted files are kept (30 days), hidden from
  screenshots and recordings, small pictures, a **second copy** on another drive, **Check and repair**, moving the vault.
- **How it's locked**: AES-256-GCM in parts of 1 MB with a key per file, from one random key. That key is wrapped by the recovery code (in the folder, twice) and by the PIN and
  Windows Hello (only on this PC, `vault-pc.json`, tied to your Windows account). Every `.grimlock` file carries its own name, so there is no list that could get lost.
- Good to know: the vault isn't in the setup backup or the sync, only its options are; copy its folder or turn on the second copy. Originals can be read in the Recycle Bin until you empty it, and
  Windows or another program may remember small pictures of files that were outside once.

### What runs as administrator
Only these, and only after Windows asks: **Create restore point** runs `Scripts\CreateRestorePoint.ps1`
(a plain file next to Grim.exe, readable by anyone), blocking and allowing a program runs `Scripts\BlockInternet.ps1`, Internet › **Live** runs
`Grim.exe --net-meter`, moving some leftovers to the Recycle Bin, installers and uninstallers of other apps that ask for it, and **Add Arabic** runs Windows' `dism.exe` to add the
Arabic OCR feature. Grim never runs encoded or hidden commands.

## Logs and diagnostics
`%LOCALAPPDATA%\Grim\logs\grim-YYYY-MM-DD.log` (7 days): start, connections (with what the other device supports),
transfers, requests from other devices (power, screenshots, downloads, Game Boost), Game Boost / maintenance / Git
results, shortcut conflicts and crashes. Never clipboard or OCR text, file contents or keys.
Settings › Diagnostics › **Copy diagnostics** puts versions + the recent log on the clipboard (not sent to devices).

## Capabilities
Hello carries `caps`: the message kinds a device understands (PC: clip, power, stats, shot, boost, list, fetch;
iPhone/Mac: clip, info, alert). Grim on iPhone/Mac hides PC buttons the PC doesn't support and fails fast with
"update Grim" instead of waiting; devices without `caps` (older versions) are still tried.

## Getting around
- **Settings** has tabs: General, Devices & access, Microphone, Shortcuts.
- **Shortcuts** tab: the global shortcuts (microphone, text grab, screenshots, recording) and the keys inside Grim.
- **Ctrl+K** (or Search in the sidebar): pages, actions, devices and repositories, by typing.
- **Ctrl+B** (or Collapse at the bottom of the sidebar) shrinks the sidebar to icons; Grim remembers it.
- **Edit the sidebar** (Settings › General › Appearance, right-click the sidebar, or Ctrl+K): make groups, give each a name and
  icon, and drag pages and groups to move them (or Alt+↑/↓). Nothing moves while it is off. Open groups show their pages as a tree;
  in the collapsed sidebar a group's pages open beside its icon. Saved as `Sidebar` in `settings.json` (`SidebarLayout.cs`,
  `Web\js\sidebar.js`).
- **Ctrl+1…9** pages in the sidebar's order, **Ctrl+O** send files, **Ctrl+,** settings.
- **Settings › General › Appearance**: dark or black theme, and the accent color (violet, blue, teal, green, orange, pink,
  graphite) for Grim, Spotlight and the Shelf. Colors: `Web\accents.css`; the Shelf's are in `Accents.cs`.
- **Setup guide** opens on first start (and from Settings › General): connect the iPhone, choose what devices may do,
  add a projects folder, see the shortcuts.

## Game priority, keep awake, displays
- **Game Boost › Automatic**: *Give the game high priority* (High priority class for the game in front; refused
  quietly by some anti-cheat games), *Keep all CPU cores awake* (core parking off on the active plan while boosted,
  old value saved and put back on Reopen), *Display while playing* (a Displays preset, old values restored after).
- **Home › Keep awake**: 30 min / 1 h / 3 h, until transfers finish (1 min after the last one), while an app runs
  (e.g. the VM), or until turned off; optional screen on. `SetThreadExecutionState`, released if Grim quits. Also in
  the tray menu and Ctrl+K.
- **Shutdown timer** (`PowerTimer.cs`, `PowerWarning.cs`): shut down, restart, sleep or lock after hours and minutes, or at a time. From
  Home's quick buttons and its own card, Ctrl+K, Spotlight and the tray menu. A window over everything warns 1 to 15 minutes before, with Cancel,
  10 more minutes and now; *Cancel shutdown* on the iPhone stops it too. Options: wait for what Grim is doing (sending, recording, converting…),
  wait while a game runs, close apps that ask to save (`shutdown /f`; without it such an app can stop the shutdown), sound. The PC stays awake
  while it's on. It ends when Grim quits, and when the PC slept through its time. Test: `tests/powertimer`.
- **Home › Displays**: brightness, contrast and input of external monitors over DDC/CI (dxva2), with Night / Day /
  Game presets. Turn on DDC/CI in the monitor's own menu if a monitor doesn't show up.

### Games found by GPU use, per-game editor
- A foreground app that isn't a known game but keeps the NVIDIA GPU at 40%+ for ~30 s (NVML per-process use)
  triggers "Is this a game?" (banner + notification). Yes adds it and boosts; No remembers it (`NotGames`).
  Browsers, launchers, chat, music and kept apps are never asked about.
- **Choose apps** on a game opens an editor: *The recommended apps* or *Apps I choose* (running apps plus saved
  ones that aren't running now).

### Git: push, changed files, stash + pull
- **Push** on repositories with commits to push (never forced; "pull first" when the remote moved on).
- Click **● N changed** (or ⋯ › Show changed files) for the file list (`git status --porcelain -z`).
- ⋯ › **Stash, pull and put changes back** for repositories that are behind and have local changes; if the changes
  conflict with the new commits, Git marks them and a copy stays in `git stash`.

### Leftovers from removed programs
Maintenance › **Find leftovers** lists top-level folders in AppData (Roaming, Local, LocalLow), ProgramData and
Program Files that match no installed program or publisher (Uninstall registry keys and Store packages), that no
running app uses and that haven't changed for 30 days. Windows, drivers, launchers, developer tools and other common
shared folders are never listed. Nothing is ticked by default; ticked folders go to the **Recycle Bin**
(ProgramData / Program Files through `Scripts\RecycleFolders.ps1` after Windows asks).

### Spotlight (Alt + Space)
A search box over everything, like Spotlight on the Mac. Type to find **apps** (everything in Start, Store apps too),
**files and folders** (Windows Search index), **Grim actions** (send files, grab text, mute the mic, keep awake, display
presets…), **Windows actions** (lock, sleep, restart, settings pages, empty the Recycle Bin), **maths** (`12*(3+4)`,
`15% of 80`, `sqrt(2)`), web addresses, folder paths (`C:\…`, `~\Downloads`, `%appdata%`), Grim's clipboard history and
`> command` to run in a terminal. Enter opens · Ctrl+Enter shows in the folder · Shift+Enter runs as administrator ·
Ctrl+Shift+C copies the path · Esc clears, then closes. What you open often ranks first; an empty box shows recent items.
Change the shortcut in Settings › Shortcuts (Alt + Space is also used by PowerToys Run and Copilot).

### Shelf
A small window on the right of the screen to collect files while you work: drag files, folders, text or pictures onto it,
then **drag them all out** at once, **send them to your iPhone/Mac**, **zip** them, **copy** them (paste in a folder) or
copy their paths. While you drag anything, a drop zone appears on the right edge of the screen (Settings › Shortcuts),
never over full-screen apps. Also in Spotlight ("Open the Shelf", "Put the clipboard on the Shelf"), Ctrl+K and Home.
Text, pictures and zips the Shelf makes live in `%LOCALAPPDATA%\Grim\shelf` and are deleted when removed; your files never are.

### iPhone status
Grim on iPhone sends its battery, charging, Low Power Mode, temperature state, storage, Library size, model, iOS and
Grim version when it connects and every minute. Home shows it live, and keeps the last one (with "last seen") when
the iPhone isn't around (`%LOCALAPPDATA%\Grim\device-status.json`). Spotlight also searches Grim on iPhone's Library
(when "Let my PC browse Library" is on there): Enter downloads the file.

## Home
Home is made of cards: *Edit Home* lets you drag them, resize them at the corner, remove them and add others from a list of 18 (or
start from a ready Home: Everyday, Gaming, Simple). By keyboard: arrows move a card, Shift + arrows resize it, Delete removes it,
Ctrl+Z undoes. The layout is part of the setup backup and sync. Narrow windows show two columns, with sizes of their own.

## Music
One page for everything that plays, each place with its own song, queue and playlists:
- **This PC**: the songs Grim's Files page knows. Search, albums, a queue you can save as a playlist, and iPhone audio on this PC.
- **Google Drive** (on This PC, `DriveMusic.cs`): the songs in your Drive by folder, in the same player, search and playlists. *Connect* asks Google in the browser;
  Grim can only read, and the key stays on this PC, encrypted. A song plays while it comes in and stays in `%LOCALAPPDATA%\Grim\DriveMusic` up to the space you choose.
  *Save to this PC* keeps songs for good, in the same folders. Options: which folder, songs shared with you, space, where to save. Needs the account with Google set up
  ([Account/README.md](Account/README.md), *Google Drive*).
- **PlayStation party**: the PS Music Bot (`MusicBot`), with friends, limits, checks and setup below it. With *Setup › Emulator › No emulator*
  Grim joins the party itself (`Party`): no Android, so it suits an old PC. Sign in to a spare PlayStation account, turn the bot on and invite that account.
  *From this PC* picks songs, albums and playlists for the party, and `/pc` does that in Telegram; friends can also send
  songs as files. `/music` opens a page inside Telegram with all of it, so nobody needs the commands (`MusicBot/app.html`). It sends only the bot's virtual cable, never a microphone. Sony doesn't allow other apps to do this and can ban the account. The party part comes from
  [CrossParty](https://github.com/npanu420/CrossParty) by npanu420 (MIT, `Party/LICENSE.CrossParty.txt`).
- **Discord**: your Discord music bot. Add songs, skip, pause, loop, change the queue and play the playlists its owner can see.

A song on this PC goes on while you use other pages: a small player stays at the bottom, or Home's Music card shows it.

**Lyrics** follow the song below the player. Grim reads the ones inside the song's own file first (MP3, M4A, FLAC, OGG, Opus, WAV) and asks
[LRCLIB](https://lrclib.net), which is free and needs no key, only when there are none. It gets the title, artist, album and length, nothing else; the
answer stays in `%LOCALAPPDATA%\Grim\Lyrics`. Songs in the party and in Discord have no file here, so theirs always come from LRCLIB. Click a line to jump
to it, move the times half a second when they are off, search when the words are wrong, or open the large view. The options are behind the
button beside *Lyrics*: online or not, text size, where lines start, and the current line in the small player.

### The Discord bot
The bot (`DiscordBot`) runs inside Grim, hidden. *Music › Discord › Choose folder…* takes the token and playlists from
the folder it ran in before, or paste the token. The first time, Grim downloads what it needs (about 150 MB: its own Python, FFmpeg,
yt-dlp) into `%LOCALAPPDATA%\Grim\DiscordMusic`; nothing is installed on the PC.
- A waiting bot is one small process. YouTube's part loads when someone joins a voice channel, its helpers run below normal
  priority, and updates (once a day) never run during a game.
- It starts with Grim if it was on, and starts again by itself if it falls. The PC stays awake while music plays.
- The token is encrypted for your Windows account. Run the bot in one place only.

## Account
**The account view** (the card with your picture at the bottom of the sidebar) signs in to RS's own account service and keeps the setup the same on every PC (`SetupSync.cs`, `OwnAccount.cs`, `WebBridge.Account.cs`).
The service runs on RS's Cloudflare and is made for more apps than Grim: [Account/README.md](Account/README.md) has how to deploy it and how to connect another app.
- What is synced is exactly what a backup has (below). It's locked before it leaves the PC, and the key is locked with the password.
- **Sign in with Google** (`GoogleSignIn.cs`) needs no password. Google can't open the lock, so once it's connected the account service keeps the key. The browser comes back to a port on `127.0.0.1` that Grim opens for that moment.
- **Edit name** next to the name: it's `Name` in `settings.json`, and syncs. Empty is the Windows name.
- Changes here go online within 5 minutes. Changes from another PC wait in a request that shows both PCs and every part that changed (look, sidebar, text shortcuts, app categories…). Nothing changes on this PC until it's accepted; a declined change isn't asked again.
- The two setups are combined part by part: what one PC changed comes from that one, and for a part that both changed you choose. Countdowns are put together one by one. The result goes online first, then Grim restarts if something new came here. The setup from before is kept as `before-restore.grimbackup`.
- The sign-in is in `account.bin` (DPAPI), what was last synced in `sync.json`. Neither is in a backup.
- The tests need the service on this computer: `npx wrangler dev --port 8799 --var SETUP_CODE:test-code --var GOOGLE_ID:test-id --var GOOGLE_SECRET:test-secret --var GOOGLE_AUTH:http://127.0.0.1:8798/auth --var GOOGLE_TOKEN:http://127.0.0.1:8798/token` in `Account/cloud` (after `npm install`).

## Backup
**Settings › Backup** saves the setup in one `.grimbackup` file (plain JSON) and restores it, on this PC or another one (`SetupBackup.cs`).
- In it: settings, theme, accent and sidebar, shortcuts, Spotlight pins, games and boost options, display presets, repository folders,
  text shortcuts, app categories, the rules for Downloads, maintenance choices, countdowns, screenshot and recording settings, and the account picture. A new settings file has to be added to the list in `SetupBackup.cs`.
- Not in it: this PC's key and paired devices, the bots' tokens and links, the Google Drive connection, blocked programs, Spotlight history and the Shelf's files.
  Restoring leaves the ones on the PC as they are.
- Restoring restarts Grim: the backup is put in place at start, before anything reads its settings. The setup from before is kept
  in `%LOCALAPPDATA%\Grim\before-restore.grimbackup`. Paths in the old PC's user folder point to the new one's.

## Tests

```
node --test tests/worker.test.mjs      # the music bot on Cloudflare
python -m unittest discover tests      # the music bot on the PC
dotnet run --project tests/party       # the music bot in a PlayStation party without an emulator
dotnet run --project tests/botfiles    # fetching the music bot's files from GitHub
dotnet run --project tests/sync        # signing in and syncing, with the account service running here
dotnet run --project tests/backup      # backing up and restoring the setup
dotnet run --project tests/files       # the list of files behind the Files page, folders, tags, storage
dotnet run --project tests/changes     # moving, copying, deleting and undoing files, also when cut off in the middle
dotnet run --project tests/sorter      # Downloads that sort themselves: what moves, when, where to, and what stays
dotnet run --project tests/vault       # the vault: locking away and taking out with a power cut at every step, PIN, recovery code, repair
python tests/files/app.py Grim.exe     # the Files page in the real app (Windows, a build machine: it adds files to the user's folders)
dotnet run --project tests/games       # finding installed games and their artwork
dotnet run --project tests/discord     # the Discord bot's setup, on and off (Windows)
dotnet run --project tests/netblock    # blocking a program's internet (Windows, as administrator)
dotnet run --project tests/shortcuts   # text shortcuts: what is allowed, date, time and cursor
dotnet run --project tests/drive       # songs from Google Drive: the list, playing while they come in, space, saving
dotnet run --project tests/categories  # your own app categories: what is allowed, moving, reading a damaged file
dotnet run --project tests/shortcutkeys # typing them into a real text box (Windows)
dotnet run --project tests/apps        # installed apps, uninstalling one, updates (Windows, a build machine: it updates an app)
dotnet run --project tests/capture     # a screenshot and two recordings of a real window (Windows, with a desktop)
dotnet run --project tests/ask         # Ask Grim with a fake model: the talk, the rules, the tools, searching
dotnet run --project tests/ask/models -- qwen4  # the same questions to a real model (downloads 3 to 7 GB)
python tests/ask/app.py Grim.exe       # Ask Grim in the real app (Windows, a build machine)
dotnet run --project tests/translate   # translating and codes: the rules, codes, a real download
python tests/translate/app.py Grim.exe  # text and a code on the screen in the real app (Windows, a build machine)
dotnet run --project tests/remote      # the Remote page with the real TailRemote (Windows, a build machine: it installs it; only the rules: -- --rules)
dotnet run --project tests/internet    # measuring a download per app (Windows, as administrator)
python tests/test_ui.py                # clicks through every page (pip install playwright)
```

GitHub runs them on every pull request (`.github/workflows/tests.yml`), next to the Windows build check.

## Grim Music on Linux

The Discord music bot alone, as a background service (Debian, Ubuntu, GleamOS):

```
curl -fsSL https://raw.githubusercontent.com/alsh3la/GrimDrop/main/linux/install.sh | bash
```

Then `grim-music status | logs | stop | start | update | lid-awake`. Playlists live in `~/.local/share/grim-music/data`.
