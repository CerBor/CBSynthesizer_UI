#!/usr/bin/env bash
# Launch the Windows build under Wine.
# DOTNET_ROOT must point to a Windows .NET install inside the prefix,
# never to the Linux SDK, otherwise hostfxr.dll resolution fails.
set -euo pipefail
cd "$(dirname "$0")"
APP="bin/Debug/net10.0-windows7.0/CBSynthesizer_UI.exe"
[ -f "$APP" ] || dotnet build -c Debug >/dev/null
exec env -u DOTNET_ROOT -u DOTNET_ROOT_X64 -u DOTNET_HOST_PATH \
  DOTNET_MULTILEVEL_LOOKUP=1 \
  wine "$APP" "$@"
