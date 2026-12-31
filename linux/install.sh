#!/usr/bin/env bash
# Grim Music for Linux: the Discord music bot from Grim, alone, as a background service.
#   curl -fsSL https://raw.githubusercontent.com/alsh3la/GrimDrop/main/linux/install.sh | bash
# Running it again updates to the newest version on main. Playlists and the token are kept.
set -euo pipefail

REPO=alsh3la/GrimDrop
APP="$HOME/.local/share/grim-music"
CONF="$HOME/.config/grim-music"
BIN="$HOME/.local/bin"
UNIT="$HOME/.config/systemd/user/grim-music.service"

say()  { printf '\033[1;34m==>\033[0m %s\n' "$*"; }
fail() { printf '\033[1;31mError:\033[0m %s\n' "$*" >&2; exit 1; }

[ "$(id -u)" -ne 0 ] || fail "Run it as your normal user, not with sudo."
command -v systemctl >/dev/null || fail "This needs systemd."

# 1. System packages (Debian / Ubuntu / GleamOS)
missing=()
for p in python3 python3-venv ffmpeg curl tar; do dpkg -s "$p" >/dev/null 2>&1 || missing+=("$p"); done
if [ ${#missing[@]} -gt 0 ]; then
  say "Installing ${missing[*]} (asks for your password)"
  sudo apt-get update -qq
  sudo apt-get install -y -qq "${missing[@]}"
fi

# 2. The bot's code, from main (no Grim release needed)
say "Getting Grim Music"
tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
curl -fsSL "https://codeload.github.com/$REPO/tar.gz/refs/heads/main" | tar -xz -C "$tmp" --wildcards '*/DiscordBot/*' '*/linux/*' \
  || fail "Couldn't reach GitHub."
src=$(echo "$tmp"/*)
tag=$(curl -fsSL "https://api.github.com/repos/$REPO/commits/main" | python3 -c 'import json,sys; print(json.load(sys.stdin)["sha"][:7])' || echo main)
[ -f "$src/DiscordBot/bot.py" ] || fail "The release has no DiscordBot folder."

mkdir -p "$APP/data" "$CONF" "$BIN" "$(dirname "$UNIT")"
rm -rf "$APP/app.new"; cp -r "$src/DiscordBot" "$APP/app.new"
rm -rf "$APP/app"; mv "$APP/app.new" "$APP/app"
echo "$tag" > "$APP/version"
install -m 755 "$src/linux/grim-music" "$BIN/grim-music"

# 3. Its own Python environment (never the system's packages)
say "Installing the bot's Python parts (a few minutes the first time)"
[ -x "$APP/venv/bin/python" ] || python3 -m venv "$APP/venv"
"$APP/venv/bin/pip" install -q --disable-pip-version-check -U pip
nice "$APP/venv/bin/pip" install -q --disable-pip-version-check -U -r "$APP/app/requirements.txt"

# 4. Background service: starts with the laptop, restarts if it crashes
cat > "$UNIT" <<UNITEOF
[Unit]
Description=Grim Music (Discord bot)
After=network-online.target
Wants=network-online.target

[Service]
WorkingDirectory=%h/.local/share/grim-music/app
EnvironmentFile=-%h/.config/grim-music/env
Environment=DATA_DIR=%h/.local/share/grim-music/data PYTHONUNBUFFERED=1
ExecStart=%h/.local/share/grim-music/venv/bin/python bot.py
Restart=on-failure
RestartSec=15
# 3 = Discord refused the token: starting again won't help (a network error at boot does restart)
RestartPreventExitStatus=3
# Lets the bot leave the voice channel properly
KillSignal=SIGINT
TimeoutStopSec=20
Nice=10

[Install]
WantedBy=default.target
UNITEOF

# A newer yt-dlp once a day (YouTube changes often); restarts the bot only if it changed
cat > "$(dirname "$UNIT")/grim-music-refresh.service" <<UNITEOF
[Unit]
Description=Grim Music: newer yt-dlp

[Service]
Type=oneshot
Nice=15
ExecStart=%h/.local/bin/grim-music refresh
UNITEOF
cat > "$(dirname "$UNIT")/grim-music-refresh.timer" <<UNITEOF
[Unit]
Description=Grim Music: newer yt-dlp every day

[Timer]
OnCalendar=*-*-* 05:00
RandomizedDelaySec=1h
Persistent=true

[Install]
WantedBy=timers.target
UNITEOF

# Keeps running when nobody is signed in to the laptop
loginctl enable-linger "$USER" 2>/dev/null || sudo loginctl enable-linger "$USER" || true
systemctl --user daemon-reload
systemctl --user enable -q --now grim-music-refresh.timer

# The web panel's key: only links with it can control the bot
if ! grep -qs '^PANEL_KEY=.' "$CONF/env"; then
  (umask 077; printf 'PANEL_KEY=%s\nPANEL_PORT=8790\n' "$(python3 -c 'import secrets; print(secrets.token_urlsafe(18))')" >> "$CONF/env")
fi
chmod 600 "$CONF/env"

# "Grim Music" in the app menu opens the panel
mkdir -p "$HOME/.local/share/applications"
cat > "$HOME/.local/share/applications/grim-music.desktop" <<DESKEOF
[Desktop Entry]
Type=Application
Name=Grim Music
Comment=Control the Discord music bot
Exec=$BIN/grim-music panel
Icon=multimedia-player
Terminal=false
Categories=AudioVideo;Audio;
DESKEOF

if ! grep -qs '^DISCORD_TOKEN=.' "$CONF/env"; then
  say "Paste the bot token (Discord Developer Portal → your app → Bot → Reset Token)"
  "$BIN/grim-music" token </dev/tty
else
  systemctl --user enable -q grim-music
  systemctl --user restart grim-music
fi

case ":$PATH:" in *":$BIN:"*) ;; *) echo 'export PATH="$HOME/.local/bin:$PATH"' >> "$HOME/.bashrc";; esac
say "Done ($tag). Open \"Grim Music\" from the app menu, or: grim-music panel"
echo "Also: grim-music status | logs | run | stop | start | update"
echo "Only one copy of the bot can use the same token. Turn it off on FadeHost / Windows Grim while this one runs."
