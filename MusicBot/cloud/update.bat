@echo off
rem Puts the current worker.js on Cloudflare (Grim > Music Bot > Setup > Update runs this). First install: deploy.bat.
cd /d "%~dp0"
title Grim - updating the music bot on Cloudflare
where node >nul 2>nul
if errorlevel 1 (
  echo Node.js not found: run deploy.bat once.
  pause
  exit /b 1
)
if not exist node_modules\wrangler call npm install --no-audit --no-fund
call npx wrangler deploy
if errorlevel 1 (
  echo.
  echo The update failed. If Cloudflare asks you to sign in, run: npx wrangler login
  pause
  exit /b 1
)
exit /b 0
