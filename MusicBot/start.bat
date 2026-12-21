@echo off
rem PS Music Bot: player + chat commands + iPhone panel. Close this window to stop the bot.
rem Uses the python that setup.bat found (python_path.txt), so the Microsoft Store "python" shortcut is never hit.
cd /d "%~dp0"
title PS Music Bot
set "PY="
if exist python_path.txt set /p PY=<python_path.txt
if not defined PY (
  echo Run setup.bat first.
  pause
  exit /b 1
)
"%PY%" bot.py %*
pause
