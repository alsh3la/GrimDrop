# PS Music Bot: one-time setup. Right-click › Run with PowerShell (or: powershell -ExecutionPolicy Bypass -File setup.ps1)
# Installs Python, yt-dlp and mpv if missing, checks the bot's virtual cable, and installs ADBKeyBoard
# into the bot's BlueStacks instance (needed to type Arabic replies in the group chat).
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Step($t) { Write-Host "`n== $t" -ForegroundColor Cyan }
function Ok($t)   { Write-Host "  OK  $t" -ForegroundColor Green }
function Warn($t) { Write-Host "  !!  $t" -ForegroundColor Yellow }

Step 'Python'
# A real python.exe: the "python" command can be the Microsoft Store shortcut (WindowsApps), which only opens the Store.
function Test-Python($exe) {
    if (-not $exe -or $exe -like '*\WindowsApps\*' -or -not (Test-Path $exe)) { return $false }
    try { $v = & $exe -c "import sys; print(sys.version_info[0])" 2>$null; return ($v -eq '3') } catch { return $false }
}
function Find-Python {
    $launcher = Get-Command py -ErrorAction SilentlyContinue
    if ($launcher) {
        try { $p = & $launcher.Source -3 -c "import sys; print(sys.executable)" 2>$null; if (Test-Python $p) { return $p } } catch { }
    }
    foreach ($c in (Get-Command python, python3 -All -ErrorAction SilentlyContinue)) { if (Test-Python $c.Source) { return $c.Source } }
    $roots = @("$env:LOCALAPPDATA\Programs\Python", "$env:ProgramFiles", "${env:ProgramFiles(x86)}", 'C:\')
    foreach ($r in $roots) {
        $hit = Get-ChildItem -Path $r -Filter 'Python3*' -Directory -ErrorAction SilentlyContinue |
               Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'python.exe' } |
               Where-Object { Test-Python $_ } | Select-Object -First 1
        if ($hit) { return $hit }
    }
    return $null
}
$pyExe = Find-Python
if (-not $pyExe) {
    winget install -e --id Python.Python.3.12 --accept-package-agreements --accept-source-agreements
    $pyExe = Find-Python
}
if (-not $pyExe) { Warn 'Python not found. Install it from python.org (tick "Add python.exe to PATH"), then run setup again.'; Read-Host 'Enter to close'; Read-Host 'Enter to close'; exit }
Set-Content -Path 'python_path.txt' -Value $pyExe -Encoding ASCII     # start.bat uses this exact python
Ok "$(& $pyExe --version)  ($pyExe)"

Step 'yt-dlp'
& $pyExe -m pip install --upgrade --quiet pip yt-dlp
Ok "yt-dlp $(& $pyExe -m yt_dlp --version)"

Step 'mpv'
$mpv = Get-Command mpv -ErrorAction SilentlyContinue
if (-not $mpv -and -not (Test-Path 'tools\mpv\mpv.exe')) {
    winget install -e --id shinchiro.mpv --accept-package-agreements --accept-source-agreements
    $env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')
    $mpv = Get-Command mpv -ErrorAction SilentlyContinue
}
if ($mpv -or (Test-Path 'tools\mpv\mpv.exe')) { Ok 'mpv found' } else { Warn 'mpv not found: install it from mpv.io or put mpv.exe in MusicBot\tools\mpv\' }

Step 'Config'
if (-not (Test-Path 'config.json')) { Copy-Item 'config.example.json' 'config.json'; Ok 'config.json created' } else { Ok 'config.json exists' }

Step 'Virtual cable for the bot'
& $pyExe bot.py --devices
$cfg = Get-Content config.json -Raw | ConvertFrom-Json
$found = (& $pyExe bot.py --devices) -match [regex]::Escape($cfg.audio_output)
if ($found) { Ok "$($cfg.audio_output) found" }
else { Warn "$($cfg.audio_output) not found. Install VB-CABLE A+B from vb-audio.com/Cable (restart after), or set audio_output in config.json." }

Step 'BlueStacks (bot instance)'
$adb = @($cfg.chat.adb_path, 'C:\Program Files\BlueStacks_nxt\HD-Adb.exe', 'C:\Program Files\BlueStacks\HD-Adb.exe') |
       Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $adb) { Warn 'HD-Adb.exe not found: set chat.adb_path in config.json.'; Read-Host 'Enter to close'; exit }
$serial = $cfg.chat.serial
Write-Host "  BlueStacks › Settings › Advanced › Android Debug Bridge must be ON in the bot instance (it shows the port)."
& $adb connect $serial | Out-Host
$state = (& $adb -s $serial get-state 2>$null)
if ($state -ne 'device') { Warn "Can't reach $serial. Check the ADB port in the bot instance and set chat.serial."; Read-Host 'Enter to close'; exit }
Ok "Connected to $serial"

$ime = & $adb -s $serial shell ime list -s
if ($ime -notmatch 'com.android.adbkeyboard') {
    $apk = Join-Path $env:TEMP 'ADBKeyboard.apk'
    $urls = @('https://github.com/senzhk/ADBKeyBoard/releases/download/v2.4-dev/keyboardservice-debug.apk',
              'https://github.com/senzhk/ADBKeyBoard/raw/master/ADBKeyboard.apk')
    foreach ($u in $urls) { try { Invoke-WebRequest $u -OutFile $apk -UseBasicParsing; break } catch { } }
    & $adb -s $serial install -r $apk | Out-Host
}
& $adb -s $serial shell ime enable com.android.adbkeyboard/.AdbIME | Out-Null
& $adb -s $serial shell ime set com.android.adbkeyboard/.AdbIME | Out-Host
Ok 'ADBKeyBoard ready (Arabic replies)'

Write-Host "`nDone. Next: in the bot instance set Settings › Devices › Microphone = CABLE-A Output, open the group chat, then run start.bat" -ForegroundColor Cyan
Read-Host "`nEnter to close"
