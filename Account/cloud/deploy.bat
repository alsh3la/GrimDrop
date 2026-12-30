@echo off
rem Puts the account service on Cloudflare, or updates it. Double-click.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0deploy.ps1" %*
