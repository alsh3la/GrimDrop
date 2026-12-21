@echo off
rem Puts the PS Music Bot on Cloudflare. Double-click.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0deploy.ps1"
