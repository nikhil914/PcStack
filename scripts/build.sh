#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

(cd protocol && npm install)
(cd editor && npm install && npm run build)
dotnet build agent/DeskPanel.Agent.sln -c Release

if [[ -z "${ANDROID_HOME:-}" && -z "${ANDROID_SDK_ROOT:-}" ]]; then
  echo "Set ANDROID_HOME before building the Android client." >&2
  exit 1
fi

SDK="${ANDROID_HOME:-$ANDROID_SDK_ROOT}"
printf 'sdk.dir=%s\n' "$SDK" > android/local.properties
(cd android && ./gradlew assembleDebug)
