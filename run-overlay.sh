#!/usr/bin/env bash
set -e

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"
export SDL_VIDEODRIVER=x11

CONFIG="${CONFIG:-Debug}"
BIN_DIR="$REPO_DIR/GameHelper/bin/$CONFIG/net10.0"

if [ ! -f "$BIN_DIR/GameHelper.dll" ]; then
    echo "GameHelper.dll not found in $BIN_DIR. Run: dotnet build GameOverlay.sln -c $CONFIG" >&2
    exit 1
fi

cd "$BIN_DIR"
exec dotnet --roll-forward LatestMajor GameHelper.dll "$@"
