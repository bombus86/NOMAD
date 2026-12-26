#!/usr/bin/env sh
# NOMAD 2.1 portable/client launcher (Linux).
# Uses only app/nomad inside the NOMAD root; never relies on PATH or SDK.
set -eu

SCRIPT_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
APP="$SCRIPT_DIR/app/nomad"

if [ ! -x "$APP" ]; then
  echo "[NOMAD] Не знайдено portable-компонент: $APP" >&2
  echo "[NOMAD] Зберіть portable-пакет для Linux (tools/build-portable.sh) або запустіть ./start-dev.sh для режиму розробки." >&2
  exit 1
fi

exec "$APP" "$@"
