# The account service - put it on Cloudflare (Worker, D1 and R2). Run with deploy.bat. Needs a Cloudflare account (free).
# Google sign-in is optional: Enter skips it. To add or change it later: deploy.bat -Google
# Game details from IGDB and GameBrain, and prices from GG.deals, are optional too. To add or change their keys: deploy.bat -Games
# Running it again updates the service and keeps the account. A lost setup code: deploy.bat -NewCode
param([switch]$NewCode, [switch]$Google, [switch]$Games)
$ErrorActionPreference = 'Continue'   # native tools write to stderr; PowerShell 5.1 would stop on that
Set-Location $PSScriptRoot
function Step($t) { Write-Host "`n== $t" -ForegroundColor Cyan }
function Ok($t)   { Write-Host "  OK  $t" -ForegroundColor Green }
function Warn($t) { Write-Host "  !!  $t" -ForegroundColor Yellow }
function Hidden($t) {
    $s = Read-Host $t -AsSecureString
    $p = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)
    try { $text = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($p) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($p) }
    # In some windows Ctrl+V types one invisible character instead of pasting.
    if ($text -match '[\x00-\x1F]') { Warn 'Ctrl+V did not paste here. Paste with a right-click instead.'; return (Hidden $t) }
    $text.Trim()
}
# What the service itself says about a refused key, such as "invalid client". PowerShell alone only says "(400) Bad Request".
function Said($answer) { foreach ($m in $answer.message, $answer.data.message, $answer.error) { if ($m -is [string] -and $m) { return $m } } }
function Reason($e) {
    $said = $null
    $body = if ($e.ErrorDetails) { $e.ErrorDetails.Message }
    # Windows PowerShell 5.1 often leaves that empty. The answer is still in the exception, already read to its end.
    if (-not $body -and $e.Exception -is [Net.WebException] -and $e.Exception.Response) {
        try {
            $stream = $e.Exception.Response.GetResponseStream()
            if ($stream.CanSeek) { $stream.Position = 0 }
            $body = (New-Object IO.StreamReader($stream)).ReadToEnd()
        } catch { }
    }
    if ($body) { try { $said = Said ($body | ConvertFrom-Json) } catch { } }
    if ($said) { "$said - $($e.Exception.Message)" } else { $e.Exception.Message }
}
function Save-Secret($name, $value) {
    $value | npx wrangler secret put $name --config wrangler.deploy.toml 2>&1 | Out-Null
    -not $LASTEXITCODE
}
function Done { Read-Host "`nEnter to close"; exit }

Step 'Node.js'
if (-not (Get-Command node -ErrorAction SilentlyContinue)) {
    winget install -e --id OpenJS.NodeJS.LTS --accept-package-agreements --accept-source-agreements
    $env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + [Environment]::GetEnvironmentVariable('Path','User')
}
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { Warn 'Node.js not found: install it from nodejs.org, then run deploy again.'; Done }
Ok "node $(node --version)"
npm install --no-audit --no-fund | Out-Null
Ok 'wrangler installed'

Step 'Cloudflare login'
$who = npx wrangler whoami 2>&1 | Out-String
if ($who -match 'not authenticated|You are not') { npx wrangler login }
Ok 'logged in'

Step 'Storage (R2)'
$made = npx wrangler r2 bucket create rs-account --update-config=false 2>&1 | Out-String
if ($LASTEXITCODE -and $made -notmatch 'already exists') { Write-Host $made; Warn 'The R2 bucket could not be made. Turn on R2 at dash.cloudflare.com, then run deploy again.'; Done }
Ok 'bucket rs-account'

Step 'Database (D1)'
function Find-Database { try { (npx wrangler d1 list --json 2>$null | Out-String | ConvertFrom-Json) | Where-Object { $_.name -eq 'rs-account' } | Select-Object -First 1 -ExpandProperty uuid } catch { $null } }
$db = Find-Database
if (-not $db) { npx wrangler d1 create rs-account --update-config=false 2>&1 | Out-Null; $db = Find-Database }
if (-not $db) { Warn 'The D1 database could not be made. Try: npx wrangler d1 create rs-account'; Done }
# A copy with the id, so that the file in the repository stays as it is.
[IO.File]::WriteAllText("$PSScriptRoot\wrangler.deploy.toml", [IO.File]::ReadAllText("$PSScriptRoot\wrangler.toml").Replace('00000000-0000-0000-0000-000000000000', $db))
Ok 'database rs-account'

Step 'Deploy'
# First run is interactive (a new account may be asked to pick its workers.dev name), the second reads the address.
npx wrangler deploy --config wrangler.deploy.toml
$out = npx wrangler deploy --config wrangler.deploy.toml 2>&1 | Out-String
$m = [regex]::Match($out, 'https://[a-zA-Z0-9.-]+\.workers\.dev')
if (-not $m.Success) { Warn 'Deploy failed (no workers.dev address in the output above).'; Done }
Ok $m.Value

Step 'Setup code'
$code = $null
$secrets = npx wrangler secret list --config wrangler.deploy.toml 2>&1 | Out-String
if ($NewCode -or $secrets -notmatch 'SETUP_CODE') {
    $bytes = New-Object byte[] 10
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create(); $rng.GetBytes($bytes); $rng.Dispose()
    $code = (($bytes | ForEach-Object { $_.ToString('x2') }) -join '') -replace '(.{5})(?=.)', '$1-'
    $code | npx wrangler secret put SETUP_CODE --config wrangler.deploy.toml 2>&1 | Out-Null
    if ($LASTEXITCODE) { Warn 'The setup code could not be saved. Run deploy.bat again.'; Done }
    Ok 'made'
} else { Ok 'kept from before' }

Step 'Google sign-in'
if ($Google -or $secrets -notmatch 'GOOGLE_SECRET') {
    Write-Host '  For a "Sign in with Google" button. In Google Cloud, make an OAuth client of the type "Web application":'
    Write-Host '    https://console.cloud.google.com/auth/clients' -ForegroundColor Cyan
    Write-Host '  and give it exactly this authorized redirect URI:'
    Write-Host "    $($m.Value)/v1/google/back" -ForegroundColor Cyan
    $id = (Read-Host '  Client ID (Enter to skip)').Trim()
    if ($id -and $id -notmatch '\.apps\.googleusercontent\.com$') { Warn 'That is not a client ID (it ends in .apps.googleusercontent.com). Run deploy.bat -Google to try again.'; $id = '' }
    if ($id) {
        $secret = (Read-Host '  Client secret').Trim()
        $id | npx wrangler secret put GOOGLE_ID --config wrangler.deploy.toml 2>&1 | Out-Null
        $failed = $LASTEXITCODE
        $secret | npx wrangler secret put GOOGLE_SECRET --config wrangler.deploy.toml 2>&1 | Out-Null
        if (-not $secret -or $failed -or $LASTEXITCODE) { Warn 'Google sign-in could not be saved. Run deploy.bat -Google.' } else { Ok 'on' }
    } else { Ok 'skipped' }
} else { Ok 'kept from before (deploy.bat -Google changes it)' }

Step 'Game details (IGDB, GameBrain and GG.deals)'
if ($Games) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    Write-Host '  IGDB uses the client ID and secret of a Twitch app (client type "Confidential"):'
    Write-Host '    https://dev.twitch.tv/console/apps' -ForegroundColor Cyan
    Write-Host '  What you paste in a hidden line shows as stars, or not at all.'
    $id = (Read-Host '  Twitch client ID (Enter to skip)').Trim()
    if ($id) {
        if ($id -notmatch '^[a-z0-9]{30}$') { Warn "A client ID normally is 30 small letters and digits; this one has $($id.Length) characters. It is not the app's name." }
        $secret = Hidden '  Twitch client secret (hidden)'
        if ($secret -notmatch '^[a-z0-9]{30}$') { Warn "A client secret normally is 30 small letters and digits; this one has $($secret.Length) characters." }
        $works = $false
        $at = 'Twitch'
        try {
            $token = Invoke-RestMethod -Method Post -Uri 'https://id.twitch.tv/oauth2/token' -Body @{ client_id = $id; client_secret = $secret; grant_type = 'client_credentials' }
            $at = 'IGDB'
            Invoke-RestMethod -Method Post -Uri 'https://api.igdb.com/v4/games' -Headers @{ 'Client-ID' = $id; Authorization = "Bearer $($token.access_token)" } -Body 'fields name; limit 1;' | Out-Null
            $works = $true
        } catch { Warn "$at didn't accept them, so nothing was saved: $(Reason $_)" }
        if ($works) { if ((Save-Secret 'TWITCH_ID' $id) -and (Save-Secret 'TWITCH_SECRET' $secret)) { Ok 'IGDB works' } else { Warn 'IGDB could not be saved. Run deploy.bat -Games again.' } }
    } else { Ok 'IGDB skipped' }
    $key = Hidden '  GameBrain API key (hidden, Enter to skip)'
    if ($key) {
        $works = $false
        try {
            Invoke-RestMethod -Uri 'https://api.gamebrain.co/v1/games?query=portal&limit=1&offset=0&generate-filter-options=false' -Headers @{ 'x-api-key' = $key } | Out-Null
            $works = $true
        } catch { Warn "GameBrain didn't accept it, so it wasn't saved: $(Reason $_)" }
        if ($works) { if (Save-Secret 'GAMEBRAIN_KEY' $key) { Ok 'GameBrain works' } else { Warn 'GameBrain could not be saved. Run deploy.bat -Games again.' } }
    } else { Ok 'GameBrain skipped' }
    Write-Host '  GG.deals (where to buy) has a free key in the settings of your account there:'
    Write-Host '    https://gg.deals/api/' -ForegroundColor Cyan
    $key = Hidden '  GG.deals API key (hidden, Enter to skip)'
    if ($key) {
        $works = $false
        $why = 'no reason given'
        try {
            $answer = Invoke-RestMethod -Uri "https://api.gg.deals/v1/prices/by-steam-app-id/?ids=620&key=$([Uri]::EscapeDataString($key))"
            $works = [bool]$answer.success
            if (Said $answer) { $why = Said $answer }
        } catch { $why = Reason $_ }
        if (-not $works) { Warn "GG.deals didn't accept it, so it wasn't saved: $why (you pasted $($key.Length) characters)" }
        elseif (Save-Secret 'GGDEALS_KEY' $key) { Ok 'GG.deals works' } else { Warn 'GG.deals could not be saved. Run deploy.bat -Games again.' }
    } else { Ok 'GG.deals skipped' }
} elseif ($secrets -match 'TWITCH_SECRET|GAMEBRAIN_KEY|GGDEALS_KEY') { Ok 'kept from before (deploy.bat -Games changes it)' }
else { Ok 'off (deploy.bat -Games adds the keys)' }

Write-Host "`nDone." -ForegroundColor Cyan
Write-Host "  Address:     $($m.Value)"
if ($code) {
    Write-Host "  Setup code:  $code"
    Write-Host "`n  Keep the code somewhere safe. You need it to make your account, and to start over if you forget the password."
}
Write-Host "  In Grim: click your picture at the bottom left > Create account."
Done
