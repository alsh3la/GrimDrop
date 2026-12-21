@echo off
rem PS Music Bot: player + chat commands + iPhone panel. Close this window to stop the bot.
cd /d "%~dp0"
title PS Music Bot
where py >nul 2>nul && (py -3 bot.py %*) || (python bot.py %*)
pause
