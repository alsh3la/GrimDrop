# The account service - put it on Cloudflare (Worker, D1 and R2). Run with deploy.bat. Needs a Cloudflare account (free).
# Google sign-in is optional: Enter skips it. To add or change it later: deploy.bat -Google
# Running it again updates the service and keeps the account. A lost setup code: deploy.bat -NewCode
param([switch]$NewCode, [switch]$Google)
$ErrorActionPreference = 'Continue'   # native tools write to stderr; PowerShell 5.1 would stop on that
Set-Location $PSScriptRoot
function Step($t) { Write-Host "`n== $t" -ForegroundColor Cyan }
function Ok($t)   { Write-Host "  OK  $t" -ForegroundColor Green }
function Warn($t) { Write-Host "  !!  $t" -ForegroundColor Yellow }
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

Write-Host "`nDone." -ForegroundColor Cyan
Write-Host "  Address:     $($m.Value)"
if ($code) {
    Write-Host "  Setup code:  $code"
    Write-Host "`n  Keep the code somewhere safe. You need it to make your account, and to start over if you forget the password."
}
Write-Host "  In Grim: click your picture at the bottom left > Create account."
Done
