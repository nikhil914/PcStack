#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

(cd protocol && npm install && npm test)
(cd editor && npm install && npm test)
dotnet test agent/DeskPanel.Agent.sln -c Release --nologo

if [[ -z "${ANDROID_HOME:-}" && -z "${ANDROID_SDK_ROOT:-}" ]]; then
  echo "Set ANDROID_HOME before testing the Android client." >&2
  exit 1
fi

SDK="${ANDROID_HOME:-$ANDROID_SDK_ROOT}"
printf 'sdk.dir=%s\n' "$SDK" > android/local.properties
(cd android && ./gradlew :protocol:test :app:assembleDebug)
