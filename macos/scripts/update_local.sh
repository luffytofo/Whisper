#!/usr/bin/env bash
set -euo pipefail

MACOS_DIR="$(cd "$(dirname "$0")/.." && pwd)"
REPO_ROOT="$(cd "${MACOS_DIR}/.." && pwd)"
INSTALL_PATH="/Applications/Whisper.app"

# 1. Build & sign Whisper.app
"${MACOS_DIR}/scripts/build_app.sh"

# 2. Stop any running old instance cleanly
echo "🔄 Stopping running Whisper instance (if any)..."
killall Whisper 2>/dev/null || true
sleep 0.3

# 3. Replace /Applications/Whisper.app
echo "📲 Installing to ${INSTALL_PATH}..."
rm -rf "${INSTALL_PATH}"
ditto "${REPO_ROOT}/dist/Whisper.app" "${INSTALL_PATH}"

# 4. Relaunch (on launch, Whisper automatically clears the stale TCC entry and prompts cleanly!)
echo "🚀 Launching ${INSTALL_PATH}..."
open "${INSTALL_PATH}"

echo "🎉 Local update complete! Running from ${INSTALL_PATH}"
