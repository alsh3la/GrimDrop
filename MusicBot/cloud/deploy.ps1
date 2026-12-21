# PS Music Bot - put the bot's brain on Cloudflare (Worker + Durable Object). Run with deploy.bat.
# Needs: a Cloudflare account (free), the Telegram bot token from @BotFather. Optional: a YouTube Data API key
# (lets the bot search while the PC is off). Afterwards start.bat runs this PC as the audio agent.
$ErrorActionPreference = 'Continue'   # native tools write to stderr; PowerShell 5.1 would stop on that
Set-Location $PSScriptRoot
function Step($t) { Write-Host "`n== $t" -ForegroundColor Cyan }
function Ok($t)   { Write-Host "  OK  $t" -ForegroundColor Green }
function Warn($t) { Write-Host "  !!  $t" -ForegroundColor Yellow }
function Done { Read-Host "`nEnter to close"; exit }

$bot = Split-Path $PSScriptRoot -Parent
if (-not (Test-Path "$bot\python_path.txt") -or -not (Test-Path "$bot\config.json")) { Warn 'Run setup.bat first.'; Done }
$py = (Get-Content "$bot\python_path.txt" -Raw).Trim()
$cfg = Get-Content "$bot\config.json" -Raw -Encoding UTF8 | ConvertFrom-Json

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

Step 'Secrets'
function New-Secret { -join ((1..32) | ForEach-Object { '{0:x}' -f (Get-Random -Maximum 16) }) }
$tg = $cfg.telegram.token
if (-not $tg) { $tg = Read-Host 'Telegram bot token (from @BotFather)' }
$yt = ''   # not needed: the bot searches YouTube without a key or a daily limit
$panel = $cfg.panel.token; if (-not $panel) { $panel = New-Secret }
$agentKey = $cfg.cloud.agent_key; if (-not $agentKey) { $agentKey = New-Secret }
$hook = New-Secret

Step 'Deploy'
# First run is interactive (a new account may be asked to pick its workers.dev name), the second reads the address.
npx wrangler deploy
$out = npx wrangler deploy 2>&1 | Out-String
$m = [regex]::Match($out, 'https://[a-zA-Z0-9.-]+\.workers\.dev')
if (-not $m.Success) { Warn 'Deploy failed (no workers.dev address in the output above).'; Done }
$url = $m.Value
Ok $url

function Put-Secret($name, $value) { if ($value) { $value | npx wrangler secret put $name 2>&1 | Out-Null; Ok "secret $name" } }
Put-Secret 'TELEGRAM_TOKEN' $tg
Put-Secret 'AGENT_KEY' $agentKey
Put-Secret 'PANEL_TOKEN' $panel
Put-Secret 'WEBHOOK_SECRET' $hook
Put-Secret 'YT_API_KEY' $yt
Start-Sleep -Seconds 5

Step 'Telegram webhook'
try { $r = Invoke-RestMethod "$url/setup?t=$panel"; if ($r.ok) { Ok "@$($r.bot) -> $($r.webhook)" } else { Warn ($r | ConvertTo-Json -Compress) } }
catch { Warn "Couldn't set the webhook yet: open $url/setup?t=$panel in a browser in a minute." }

Step 'Config'
& $py -c "import json,sys; p=sys.argv[1]; c=json.load(open(p,encoding='utf-8')); c.setdefault('cloud',{}); c['cloud']['url']=sys.argv[2]; c['cloud']['agent_key']=sys.argv[3]; c['panel']['token']=sys.argv[4]; c.setdefault('telegram',{})['token']=sys.argv[5]; json.dump(c,open(p,'w',encoding='utf-8'),ensure_ascii=False,indent=2)" "$bot\config.json" $url $agentKey $panel $tg
& $py -m pip install --quiet websocket-client
Ok 'config.json updated (cloud mode)'
Push-Location $bot; & $py -c "import sys; sys.path.insert(0, '.'); import bot; bot.write_grim_link(bot.load_config())"; Pop-Location

Write-Host "`nDone." -ForegroundColor Cyan
Write-Host "  Your OWNER panel (keep it private, full control): $url/?t=$panel"
Write-Host "  Friends: add them in the panel > Profiles and send each one their own link."
Write-Host "  Telegram: add the bot to your group and send  /claim $panel"
Write-Host "  This PC: run run.bat (BlueStacks + PlayStation App + bot in one click)."
Done
