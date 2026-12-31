# Builds three published Grim.exe versions and opens them like someone with several downloads would. For a build machine: it uses
# the account's own %LOCALAPPDATA% and ends every Grim that's running.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) 'grim-install-test'
$home_ = Join-Path $env:LOCALAPPDATA 'Programs\Grim'
$exe = Join-Path $home_ 'Grim.exe'
$data = Join-Path $env:LOCALAPPDATA 'Grim'

foreach ($v in '90.0.1', '90.0.2', '90.0.3') {
  dotnet publish "$root\Drop.csproj" -c Release -p:Platform=x64 -p:PublishProfile=Grim-Single-x64 "-p:PublishDir=$work\$v\" "-p:Version=$v" -p:GrimRelease=true -p:EnableCompressionInSingleFile=false -v q --nologo
  if ($LASTEXITCODE) { throw "Building $v failed" }
}

function Running { @(Get-Process | Where-Object { $_.ProcessName -like 'Grim*' }) }
function Show { Get-ChildItem "$data\logs" -ErrorAction Ignore | Get-Content; Running | Format-Table Id, Path, ProductVersion | Out-String }
function Expect($what, $version) {
  # settled: one Grim, from the installed place, with that version, for 5 seconds
  $good = 0
  foreach ($i in 1..90) {
    Start-Sleep 1
    $now = Running
    if ($now.Count -eq 1 -and $now[0].Path -eq $exe -and $now[0].MainModule.FileVersionInfo.ProductVersion.StartsWith($version)) { $good++ } else { $good = 0 }
    if ($good -ge 5) { Write-Host "ok      $what"; return }
  }
  Show; throw "FAILED  $what (expected $version)"
}
function Quit { Running | Stop-Process -Force; Start-Sleep 2 }

# "Start with Windows" and a pinned icon made for a download
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (-not (Test-Path $run)) { New-Item $run -Force | Out-Null }
Set-ItemProperty $run Grim "`"$work\90.0.1\Grim.exe`" --tray"
$link = Join-Path ([Environment]::GetFolderPath('Desktop')) 'My Grim.lnk'
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($link); $s.TargetPath = "$work\90.0.1\Grim.exe"; $s.Save()

Start-Process "$work\90.0.1\Grim.exe" '--tray'; Expect 'the first one installs itself' '90.0.1'
# Grim does this in the background after it started, which takes longer on a busy machine
foreach ($i in 1..60) { if ((Get-ItemProperty $run).Grim -eq "`"$exe`" --tray" -and $shell.CreateShortcut($link).TargetPath -eq $exe) { break }; Start-Sleep 1 }
if ((Get-ItemProperty $run).Grim -ne "`"$exe`" --tray") { Show; throw "Start with Windows still opens $((Get-ItemProperty $run).Grim)" }
if ($shell.CreateShortcut($link).TargetPath -ne $exe) { throw 'the shortcut still opens the download' }
Write-Host 'ok      start with Windows and the shortcut open the installed one'

Start-Process "$work\90.0.2\Grim.exe" '--tray'; Expect 'a newer download takes over while the old one runs' '90.0.2'
Start-Process "$work\90.0.1\Grim.exe" '--tray'; Expect 'an older download does not' '90.0.2'
Quit
Start-Process "$work\90.0.1\Grim.exe" '--tray'; Expect 'not when nothing runs either' '90.0.2'
Quit

# An update that was downloaded and waits: a changed file is refused, the right one goes in
New-Item "$data\update" -ItemType Directory -Force | Out-Null
$ready = "$data\update\Grim-90.0.3.ready.exe"
Copy-Item "$work\90.0.3\Grim.exe" $ready -Force
function Wait-Update($sha) { @{ Auto = $true; Ready = @{ Version = '90.0.3'; Path = $ready; Sha256 = $sha } } | ConvertTo-Json | Set-Content "$data\update.json" -Encoding utf8NoBOM }
Wait-Update ('0' * 64); Start-Process $exe '--tray'; Expect 'a changed update file is refused' '90.0.2'; Quit
Wait-Update (Get-FileHash $ready).Hash.ToLower(); Start-Process $exe '--tray'; Expect 'the waiting update goes in at start' '90.0.3'; Quit

# The old Grim hangs while it should close for an update: the new one ends it and opens
Add-Type -Namespace Win -Name Nt -MemberDefinition '[DllImport("ntdll.dll")] public static extern int NtSuspendProcess(IntPtr process);'
Copy-Item "$work\90.0.2\Grim.exe" $exe -Force
Start-Process $exe '--tray'; Expect 'the version before the update' '90.0.2'
$old = (Running)[0]
[void][Win.Nt]::NtSuspendProcess($old.Handle)
Remove-Item "$home_\Grim.old*.exe" -Force -ErrorAction Ignore
Move-Item $exe "$home_\Grim.old.exe"; Copy-Item "$work\90.0.3\Grim.exe" $exe
Start-Process $exe "--after-update $($old.Id) --tray"; Expect 'an update ends an old Grim that hangs' '90.0.3'
if (-not $old.HasExited) { throw 'FAILED  the old Grim still runs' }
Quit

# Something still runs from the Grim.old.exe of an earlier update
Copy-Item "$work\90.0.2\Grim.exe" $exe -Force
Remove-Item "$home_\Grim.old*.exe" -Force -ErrorAction Ignore
Copy-Item "$env:WINDIR\System32\ping.exe" "$home_\Grim.old.exe"
$busy = Start-Process "$home_\Grim.old.exe" '-n 600 127.0.0.1' -PassThru -WindowStyle Hidden
$null = $busy.Handle                             # keeps ExitTime readable
Copy-Item "$work\90.0.3\Grim.exe" $ready -Force
Wait-Update (Get-FileHash $ready).Hash.ToLower(); Start-Process $exe '--tray'
foreach ($i in 1..40) { Start-Sleep 1; if ((Test-Path $exe) -and (Get-Item $exe).VersionInfo.ProductVersion.StartsWith('90.0.3')) { break } }
# The new Grim ends it as an older Grim soon after it starts, so only an end before that start counts as too early.
$ended = if ($busy.HasExited) { $busy.ExitTime }
Stop-Process $busy -Force -ErrorAction Ignore
Expect 'an update goes in while the old file is in use' '90.0.3'
if ($ended -and $ended -lt (Running)[0].StartTime) { throw 'FAILED  the program in Grim.old.exe ended before the update' }
Quit

# A chosen received-files folder survives restarts
$chosen = Join-Path $work 'received'
New-Item $chosen -ItemType Directory -Force | Out-Null
@{ ReceiveDirectory = $chosen } | ConvertTo-Json | Set-Content "$data\settings.json" -Encoding utf8NoBOM
foreach ($n in 1, 2) {
  Start-Process $exe '--tray'; Expect "start $n with a chosen received-files folder" '90.0.3'; Quit
  $saved = (Get-Content "$data\settings.json" -Raw | ConvertFrom-Json).ReceiveDirectory
  if ($saved -ne $chosen) { throw "FAILED  after start $n the received-files folder is '$saved', not '$chosen'" }
}
Write-Host 'ok      the received-files folder stays the chosen one'
Show
