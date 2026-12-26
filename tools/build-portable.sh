#!/usr/bin/env sh
# Збирає portable-пакет NOMAD 2.1 у каталог app/ (self-contained).
# dotnet шукається так: NOMAD_DOTNET -> tools/prerequisites/dotnet/dotnet у корені NOMAD -> PATH.
set -eu

SCRIPT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
ROOT=$(CDPATH= cd -- "$SCRIPT_DIR/.." && pwd)
RUNTIME="${1:-linux-x64}"
OUT="${2:-$ROOT/app}"

DOTNET_CMD="${NOMAD_DOTNET:-}"
if [ -z "$DOTNET_CMD" ] && [ -x "$ROOT/tools/prerequisites/dotnet/dotnet" ]; then
  DOTNET_CMD="$ROOT/tools/prerequisites/dotnet/dotnet"
fi
if [ -z "$DOTNET_CMD" ] && command -v dotnet >/dev/null 2>&1; then
  DOTNET_CMD=$(command -v dotnet)
fi
if [ -z "$DOTNET_CMD" ]; then
  echo "[NOMAD] Не знайдено .NET SDK (dotnet). Встановіть .NET 10 SDK або задайте NOMAD_DOTNET." >&2
  exit 1
fi

echo "[NOMAD] Публікація portable-пакета: runtime=$RUNTIME -> $OUT"
exec "$DOTNET_CMD" publish "$ROOT/src/Nomad.Cli/Nomad.Cli.csproj" -c Release -r "$RUNTIME" --self-contained true -o "$OUT"
