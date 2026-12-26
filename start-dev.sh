#!/usr/bin/env sh
# NOMAD 2.1 development launcher (Linux).
# Requires .NET 10 SDK: found via NOMAD_DOTNET or PATH.
set -eu

SCRIPT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
DOTNET_CMD="${NOMAD_DOTNET:-}"

if [ -z "$DOTNET_CMD" ] && command -v dotnet >/dev/null 2>&1; then
  DOTNET_CMD=$(command -v dotnet)
fi

if [ -z "$DOTNET_CMD" ]; then
  echo "[NOMAD] Не знайдено .NET SDK (dotnet) у PATH. Встановіть .NET 10 SDK або задайте NOMAD_DOTNET." >&2
  exit 1
fi

exec "$DOTNET_CMD" run --project "$SCRIPT_DIR/src/Nomad.Cli/Nomad.Cli.csproj" -c Release -- "$@"
