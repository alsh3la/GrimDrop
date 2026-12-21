@echo off
rem One click: BlueStacks bot instance + PlayStation App + the bot. Grim's "Start music bot" runs this too.
cd /d "%~dp0"
title PS Music Bot
set "PY="
if exist python_path.txt set /p PY=<python_path.txt
if not defined PY (
  echo Run setup.bat first.
  pause
  exit /b 1
)
"%PY%" launcher.py
if errorlevel 1 pause
