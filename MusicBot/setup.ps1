# PS Music Bot: one-time setup. Right-click > Run with PowerShell (or: powershell -ExecutionPolicy Bypass -File setup.ps1)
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
& $pyExe -m pip install --upgrade --quiet pip yt-dlp websocket-client psutil
Ok "yt-dlp $(& $pyExe -m yt_dlp --version)"

Step 'mpv'
# The winget installer (shinchiro) doesn't add mpv to PATH, so look where installers put it.
function Find-Mpv {
    $c = Get-Command mpv -ErrorAction SilentlyContinue; if ($c) { return $c.Source }
    foreach ($p in @("$PSScriptRoot\tools\mpv\mpv.exe", "$env:LOCALAPPDATA\Microsoft\WinGet\Links\mpv.exe")) { if (Test-Path $p) { return $p } }
    $keys = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*'
    foreach ($e in (Get-ItemProperty $keys -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*mpv*' })) {
        foreach ($dir in @($e.InstallLocation, (Split-Path ($e.DisplayIcon -replace '"|,.*$','') -ErrorAction SilentlyContinue))) {
            if ($dir -and (Test-Path (Join-Path $dir 'mpv.exe'))) { return (Join-Path $dir 'mpv.exe') }
        }
    }
    foreach ($r in @($env:ProgramFiles, ${env:ProgramFiles(x86)}, "$env:LOCALAPPDATA\Programs", "$env:LOCALAPPDATA\Microsoft\WinGet\Packages")) {
        if (-not $r -or -not (Test-Path $r)) { continue }
        $hit = Get-ChildItem -Path $r -Filter mpv.exe -Recurse -Depth 3 -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    return $null
}
$mpvExe = Find-Mpv
if (-not $mpvExe) {
    winget install -e --id shinchiro.mpv --accept-package-agreements --accept-source-agreements
    $mpvExe = Find-Mpv
}
if ($mpvExe) { Ok "mpv: $mpvExe" } else { Warn 'mpv not found: download it from mpv.io and put mpv.exe in MusicBot\tools\mpv\' }

Step 'Config'
if (-not (Test-Path 'config.json')) { Copy-Item 'config.example.json' 'config.json'; Ok 'config.json created' } else { Ok 'config.json exists' }
if ($mpvExe) {
    & $pyExe -c "import json,sys; p='config.json'; c=json.load(open(p,encoding='utf-8')); c['mpv_path']=sys.argv[1]; json.dump(c,open(p,'w',encoding='utf-8'),ensure_ascii=False,indent=2)" $mpvExe
    Ok 'mpv_path saved in config.json'
}

Step 'Virtual cable for the bot'
$cfg = Get-Content config.json -Raw -Encoding UTF8 | ConvertFrom-Json
$devices = & $pyExe bot.py --devices 2>&1
$devices | ForEach-Object { Write-Host "  $_" }
if ($devices -match [regex]::Escape($cfg.audio_output)) { Ok "$($cfg.audio_output) found" }
else { Warn "$($cfg.audio_output) not found. Install VB-CABLE A+B from vb-audio.com/Cable (restart after), or set audio_output in config.json." }

if ($cfg.emulator -eq 'mumu') {
    Step 'MuMu (bot instance)'
    $mm = @($cfg.mumu.path, 'C:\Program Files\Netease\MuMuPlayer\nx_main\MuMuManager.exe',
            'C:\Program Files\Netease\MuMuPlayer-12.0\shell\MuMuManager.exe') |
          Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $mm) { Warn 'MuMuManager.exe not found: set mumu.path in config.json.'; Read-Host 'Enter to close'; exit }
    $idx = [string]$cfg.mumu.index
    Write-Host "  Starting MuMu instance $idx (it stays open for this setup)..."
    & $mm control -v $idx launch | Out-Null
    $info = $null
    for ($i = 0; $i -lt 50; $i++) {
        $raw = (& $mm info -v $idx) -join "`n"
        $j = $raw.Substring([Math]::Max(0, $raw.IndexOf('{')))
        try { $info = $j | ConvertFrom-Json } catch { $info = $null }
        if ($info -and $info.is_android_started -and $info.adb_port) { break }
        Start-Sleep 3
    }
    if (-not ($info -and $info.adb_port)) { Warn "MuMu instance $idx didn't start. Check mumu.index (MuMu Multi-instance shows the numbers)."; Read-Host 'Enter to close'; exit }
    $serial = "127.0.0.1:$($info.adb_port)"
    $adb = @($cfg.chat.adb_path, (Join-Path (Split-Path $mm) 'adb.exe')) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $adb) { Warn 'adb.exe not found next to MuMuManager.exe: set chat.adb_path in config.json.'; Read-Host 'Enter to close'; exit }
} else {
    Step 'BlueStacks (bot instance)'
    $adb = @($cfg.chat.adb_path, 'C:\Program Files\BlueStacks_nxt\HD-Adb.exe', 'C:\Program Files\BlueStacks\HD-Adb.exe') |
           Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $adb) { Warn 'HD-Adb.exe not found: set chat.adb_path in config.json.'; Read-Host 'Enter to close'; exit }
    $serial = $cfg.chat.serial
    Write-Host "  BlueStacks > Settings > Advanced > Android Debug Bridge must be ON in the bot instance (it shows the port)."
}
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

& $pyExe -c "import sys; sys.path.insert(0, '.'); import bot; bot.write_grim_link(bot.load_config())"
Ok 'Grim (PC app) can now start/stop the bot and show requests'
Write-Host "`nDone. Next: in the bot instance set Settings > Devices > Microphone = CABLE-A Output, open the group chat, then run start.bat" -ForegroundColor Cyan
Read-Host "`nEnter to close"
