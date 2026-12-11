#!/usr/bin/env bash
set -euo pipefail

MACOS_DIR="$(cd "$(dirname "$0")/.." && pwd)"
REPO_ROOT="$(cd "${MACOS_DIR}/.." && pwd)"
APP_NAME="Whisper"
APP_BUNDLE="${REPO_ROOT}/dist/${APP_NAME}.app"
ICON_PATH="${MACOS_DIR}/Resources/AppIcon.icns"
APP_VERSION="${APP_VERSION:-2.0.0}"
MODEL_BIN_PATH="${REPO_ROOT}/spec/whisper_spoken_v2.bin"

if [[ ! -f "${ICON_PATH}" ]]; then
    echo "🎨 Generating AppIcon.icns..."
    swift "${MACOS_DIR}/scripts/generate_icon.swift" "${MACOS_DIR}/Resources"
fi

if [[ "${SKIP_TESTS:-0}" != "1" ]]; then
    echo "🧪 Running core self-tests (-c release)..."
    swift run -c release --package-path "${MACOS_DIR}" --disable-sandbox WhisperSelfTest
fi

echo "📦 Packaging ${APP_BUNDLE} (v${APP_VERSION})..."
rm -rf "${APP_BUNDLE}"
mkdir -p "${APP_BUNDLE}/Contents/MacOS"
mkdir -p "${APP_BUNDLE}/Contents/Resources"

if [[ "${UNIVERSAL:-0}" == "1" ]]; then
    echo "🔨 Building Whisper Universal (arm64 + x86_64) release binary..."
    swift build --package-path "${MACOS_DIR}" --disable-sandbox -c release --arch arm64 --product Whisper
    ARM64_BIN="$(swift build --package-path "${MACOS_DIR}" --disable-sandbox -c release --arch arm64 --show-bin-path)/Whisper"
    swift build --package-path "${MACOS_DIR}" --disable-sandbox -c release --arch x86_64 --product Whisper
    X64_BIN="$(swift build --package-path "${MACOS_DIR}" --disable-sandbox -c release --arch x86_64 --show-bin-path)/Whisper"
    /usr/bin/lipo -create "${ARM64_BIN}" "${X64_BIN}" -output "${APP_BUNDLE}/Contents/MacOS/Whisper"
else
    echo "🔨 Building Whisper release binary..."
    swift build --package-path "${MACOS_DIR}" --disable-sandbox -c release --product Whisper
    BIN_PATH="$(swift build --package-path "${MACOS_DIR}" --disable-sandbox -c release --show-bin-path)/Whisper"
    cp "${BIN_PATH}" "${APP_BUNDLE}/Contents/MacOS/Whisper"
fi

chmod +x "${APP_BUNDLE}/Contents/MacOS/Whisper"
cp "${ICON_PATH}" "${APP_BUNDLE}/Contents/Resources/AppIcon.icns"
if [[ -f "${MODEL_BIN_PATH}" ]]; then
    cp "${MODEL_BIN_PATH}" "${APP_BUNDLE}/Contents/Resources/whisper_spoken_v2.bin"
else
    echo "❌ Missing required spoken lexicon asset: ${MODEL_BIN_PATH}" >&2
    exit 1
fi

cat > "${APP_BUNDLE}/Contents/Info.plist" << EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleDevelopmentRegion</key>
    <string>zh_CN</string>
    <key>CFBundleDisplayName</key>
    <string>Whisper</string>
    <key>CFBundleExecutable</key>
    <string>Whisper</string>
    <key>CFBundleIconFile</key>
    <string>AppIcon</string>
    <key>CFBundleIdentifier</key>
    <string>com.whisper.macos</string>
    <key>CFBundleInfoDictionaryVersion</key>
    <string>6.0</string>
    <key>CFBundleName</key>
    <string>Whisper</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>${APP_VERSION}</string>
    <key>CFBundleVersion</key>
    <string>7</string>
    <key>LSMinimumSystemVersion</key>
    <string>13.0</string>
    <key>LSUIElement</key>
    <true/>
    <key>NSHighResolutionCapable</key>
    <true/>
    <key>NSPrincipalClass</key>
    <string>NSApplication</string>
</dict>
</plist>
EOF

echo "🔏 Signing ${APP_BUNDLE} (standard universal Ad-hoc signature)..."
codesign --force --deep --sign - "${APP_BUNDLE}"

echo "✅ App bundle ready at: ${APP_BUNDLE}"
