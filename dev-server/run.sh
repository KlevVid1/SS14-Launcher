#!/usr/bin/env bash
# Starts the local LAN test server from an SS14 checkout created by setup.sh.
#   ./dev-server/run.sh            # uses ./game
#   GAME_DIR=/path/to/ss14 ./dev-server/run.sh
#
# The server console is a FIFO, so admin commands can be sent from another shell:
#   echo "power_restore" > dev-server/console.fifo
# (power_restore charges every battery and switches all APC breakers back on)
# Stop with: pkill -f 'bin/Content.Server/Content.Server.dll'
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
GAME_DIR="${GAME_DIR:-$ROOT/game}"
DOTNET="${DOTNET_ROOT:-}/dotnet"
[ -x "$DOTNET" ] || DOTNET="dotnet"

if [ ! -f "$GAME_DIR/bin/Content.Server/Content.Server.dll" ]; then
    echo "error: build the server first:" >&2
    echo "  cd \"$GAME_DIR\" && dotnet build Content.Server/Content.Server.csproj -c Release" >&2
    exit 1
fi

LAN_IP="${LAN_IP:-$(ip -4 route get 1.1.1.1 2>/dev/null | awk '{print $7; exit}')}"
DATA_DIR="${DATA_DIR:-$GAME_DIR/dev-server-data}"
CONSOLE="$ROOT/dev-server/console.fifo"
mkdir -p "$DATA_DIR"
rm -f "$CONSOLE"
mkfifo "$CONSOLE"

nohup setsid bash -c "exec tail -f '$CONSOLE' | '$DOTNET' '$GAME_DIR/bin/Content.Server/Content.Server.dll' \
    --config-file '$ROOT/dev-server/server_config.toml' \
    --data-dir '$DATA_DIR' \
    --cvar auth.mode=2 \
    --cvar game.map=Saltern \
    --cvar game.map_rotation=false \
    --cvar game.lobbyenabled=false \
    --cvar net.tickrate=20 \
    --cvar build.download_url=http://$LAN_IP:1212/client.zip \
    --cvar build.manifest_url=http://$LAN_IP:1212/manifest.txt" \
    >> "$DATA_DIR/server.log" 2>&1 < /dev/null &

echo "Server started on http://$LAN_IP:1212/info (log: $DATA_DIR/server.log)"
echo "Console: echo \"power_restore\" > $CONSOLE"
