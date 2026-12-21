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
| `web.py` + `panel.html` | Control panel and JSON API (token) |
| `bot.py` | Commands shared by chat and panel, start-up, `--devices` / `--play` / `--dump` |
| `setup.ps1` | Python, yt-dlp, mpv (winget), config, cable check, ADBKeyBoard into the bot instance |

Commands: `!play <song or link>` `!playnext` `!skip` `!pause` `!resume` `!stop` `!queue` `!np` `!vol <0-130>`
`!remove <#>` `!shuffle` `!loop` `!clear` `!help`.

Setup: install VB-CABLE A+B, create a BlueStacks instance for the bot (ADB on, Microphone = CABLE-A Output,
Speakers = CABLE-B Input), run `setup.bat`, open the group chat in that instance, run `start.bat`.
If the chat isn't read correctly, run `start.bat --dump` and set `chat.input_id` / `chat.send_id` in `config.json`.

Telegram: create a bot with @BotFather, run `start.bat --telegram <bot token>`, start the bot, add it to your group
and send `/claim <panel token>` there (the message is deleted right away).
