@echo off
rem Double-click this (not setup.ps1): runs the setup script with PowerShell, whatever Windows' script policy is.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0setup.ps1"
