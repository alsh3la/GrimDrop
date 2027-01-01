# PS Music Bot

Turns a PlayStation account (PS App in its own BlueStacks instance) into a music bot for a party.

```
mpv (yt-dlp) ─► CABLE-A Input ═ CABLE-A Output ─► BlueStacks bot instance (microphone) ─► PS party
      ▲
      ├── chat commands: !play … read from the group chat over ADB (replies typed with ADBKeyBoard)
      ├── Telegram group: /play, buttons to pick results, a live control panel (telegram_bot.py)
      └── web panel: http://<PC>:8787/?t=<token>  (iPhone)
```

| File | Role |
|---|---|
| `player.py` | Queue, yt-dlp search, one mpv per track into the bot's cable, controlled over mpv's JSON IPC pipe. Loudness normalising + limiter for voice chat |
| `chat.py` | `uiautomator dump` of the open chat every 2 s, new `!` commands found by overlap with the last screen, replies via ADBKeyBoard (`ADB_INPUT_B64`) |
| `telegram_bot.py` | Telegram front-end (long polling, standard library only): /play shows 5 results as buttons, /panel keeps a message with ⏯ ⏭ ⏹ 🔉 🔊 🔀 updated, only groups claimed with `/claim <panel token>` |
| `agent.py` + `cloud/` | Cloud mode: Worker (`cloud/src/worker.js`) is the brain, `agent.py` plays on the PC |
| `web.py` + `panel.html` | Control panel and JSON API (token) |
| `bot.py` | Commands shared by chat and panel, start-up, `--devices` / `--play` / `--dump` |
| `setup.ps1` | Python, yt-dlp, mpv (winget), config, cable check, ADBKeyBoard into the bot instance |

Commands: `!play <song or link>` `!playnext` `!skip` `!pause` `!resume` `!stop` `!queue` `!np` `!vol <0-130>`
`!remove <#>` `!shuffle` `!loop` `!clear` `!help`.

Setup: install VB-CABLE A+B, create a BlueStacks instance for the bot (ADB on, Microphone = CABLE-A Output,
Speakers = CABLE-B Input), run `setup.bat`, open the group chat in that instance, run `start.bat`.
If the chat isn't read correctly, run `start.bat --dump` and set `chat.input_id` / `chat.send_id` in `config.json`.

Telegram: create a bot with @BotFather, run `start.bat --telegram <bot token>`, start the bot, add it to your group
and send `/claim <panel token>` there (the message is deleted right away). Whoever sent `/owner` can send `/claim` alone.
In a group with topics the bot answers in the topic where it was asked, and a group that gets a new id stays enabled.

## Cloud mode (Cloudflare)
`cloud\deploy.bat` puts the bot's brain on a Cloudflare Worker + Durable Object (free plan): queue, Telegram (webhook),
and the web panel at `https://psbot.<you>.workers.dev/?t=<token>`. The bot answers and keeps the queue even when the
PC is off; the PC (`start.bat`, now `agent.py`) connects over a WebSocket and only plays audio, searches with yt-dlp and
relays the PS group chat. With a YouTube Data API key the bot can also search while the PC is off.

## One click and requests
- `run.bat` (launcher.py): starts the bot's BlueStacks instance (found from the ADB port), opens the PlayStation App,
  optionally taps through `bluestacks.party_steps`, keeps BlueStacks minimized at below-normal priority on 2 CPUs,
  runs the bot, and closes the instance it opened when the bot stops.
- Friends press "Ask the owner to start it" (panel) or `/request` (Telegram) while the bot is off. Grim on the PC
  (`MusicBotLink.cs`) polls the Worker, shows a notification, and clicking it runs `run.bat`. The tray has
  "Start music bot" / "Turn music bot off"; the owner's panel has "Turn the bot off".
- Owner alerts in Telegram: send `/owner <panel token>` to the bot in a private chat. Friends' requests arrive there
  with ▶ Start / ⏻ Turn off buttons; Start reaches Grim on the PC within ~20 s (the PC must be on). `/startbot`,
  `/stopbot`, `/status` work there too; `/owner off` stops the alerts.

## iPhone first, BlueStacks as backup

`config.json`:

```json
"device": "auto",
"iphone": { "host": "192.168.1.50", "port": 22, "audio_output": "Speakers (Realtek(R) Audio)" }
```

- **auto**: on start, the launcher checks the iPhone (TCP to `port`, 22 = OpenSSH on a jailbroken iPhone; else a ping).
  If it answers, BlueStacks isn't started and the music goes to `iphone.audio_output` (the PC output with the cable to
  the iPhone's mic). If not, it starts BlueStacks as before. `"iphone"` / `"bluestacks"` force one.
- Give the iPhone a fixed IP in the router, and keep the PlayStation App open in the party on it.
- Cable: PC headphone out → 3.5 mm male-male → TRRS splitter (mic side) → Lightning to 3.5 mm adapter. Start at a low volume.
- On the iPhone the PlayStation-chat `!commands` are off (they need Android/ADB); Telegram, the panel and Grim work as usual.
- `start.bat --devices` lists the exact output names for `audio_output`.

## No emulator (lightest)

`config.json`: `"emulator": "none"`, or in Grim: Music › PlayStation party › Setup › Emulator › *No emulator*. Grim joins the party itself and
sends it what comes out of the bot's cable, so this PC runs only the player. Start the bot from Grim; `run.bat` alone can't join.
Use a spare account: Sony can ban it. `!commands` in the PlayStation chat are off; Telegram, the panel and Grim work as usual.

## MuMu Player instead of BlueStacks

`config.json`: `"emulator": "mumu"` and `"mumu": { "index": 1 }` (the bot's instance number in MuMu Multi-instance).
The launcher starts that instance with `MuMuManager.exe`, reads its ADB port from MuMu (no need to change `chat.serial`),
opens the PlayStation App, minimizes and lightens it, and shuts it down when the bot stops (if it started it).
In that instance's Device Settings › Sound set **Microphone = CABLE Output** (never "Line"/your headset: that echoes).

## The music page in Telegram

`/music` opens a page inside Telegram: what plays, adding songs, votes, favorites, sending a file, and the owner's controls (`app.html`).
Telegram signs who opened it, and only people in the bot's group get in; make the bot an admin so that it can check. The owner is whoever sent
`/owner <token>` privately. For one tap from the group: copy the address in Grim (Music › PlayStation party › Telegram group), then @BotFather ›
your bot › Bot Settings › Configure Mini App. Without that the button opens the bot's private chat first.

## Group tidy-up and limits (Telegram, owner = whoever sent /owner privately)

| Command | Default | What |
|---|---|---|
| `/limit <songs> <sec> <votes>` | 3 10 2 | Songs waiting per person, seconds between adds, votes to skip someone else's song (0: no voting, anyone can skip) |
| `/voteskip` | | `/skip` on someone else's song counts as a vote; your own song skips at once |
| `/idle <min\|off>` | 20 | No requests for that long → bot and emulator turn off; you get a Telegram alert |
| `/autoplay <playlist link>` | off | Your playlist plays by itself when nothing else does; `/autoplay on\|off\|shuffle\|order`. A person's song always comes first. Without an emulator it only plays while someone in the party hears it |
| `/pc <song>` · `/pc` | only you | Songs on the PC, or its playlists. Who may use it is set in Grim (Music › PlayStation party › Where songs come from) |
| a song sent as a file | play and keep | Up to 20 MB (Telegram's limit). The PC downloads it whole, then plays it; kept songs are in Music\From friends. `/play` as the answer to a file works too. The bot has to be an admin of the group to see files |
| `/radio on\|off` | off | Queue empty → related songs keep playing; a person's song cuts the radio song |
| `/autodelete <sec\|off>` | 120 | Bot replies and commands are deleted after that (give the bot "Delete messages" admin right) |

Members can't `/stop` or `/clear`. The owner has no limits.

## Looking after itself

- **yt-dlp** is updated once a day when the bot starts, and right away if two songs in a row can't play.
- **PlayStation App**: checked every 30 s in the emulator; reopened if it closed (3 times in 30 min at most).
- **A stuck song** is started again after 45 s, then skipped.
- The owner gets a private Telegram message for each of these (send `/owner <token>` to the bot once).
- Grim keeps the PC awake while the bot is on (Music › PlayStation party › Setup).
- **Updating the bot on Cloudflare**: Grim shows "Update" when it's needed, or run `cloud\update.bat`.
- **Newest bot files**: Music › PlayStation party › Setup › *Fetch files* gets this folder from GitHub's `main` (a Git clone is pulled
  instead). `config.json` stays; replaced files are kept in `previous`. On a PC without the bot, Fetch files puts it in
  `%LOCALAPPDATA%\Grim\MusicBot`; run `setup.bat` and `cloud\deploy.bat` there.
- **New owner link** (Music › PlayStation party › Setup) replaces the owner token; the old link stops working.
