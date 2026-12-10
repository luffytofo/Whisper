#!/usr/bin/env bash
set -euo pipefail

MACOS_DIR="$(cd "$(dirname "$0")/.." && pwd)"
REPO_ROOT="$(cd "${MACOS_DIR}/.." && pwd)"
APP_BUNDLE="${REPO_ROOT}/dist/Whisper.app"
DMG_PATH="${REPO_ROOT}/dist/Whisper.dmg"
MOUNT_POINT="/Volumes/Whisper"

if [[ ! -d "${APP_BUNDLE}" ]] || [[ "${REBUILD:-0}" == "1" ]]; then
    "${MACOS_DIR}/scripts/build_app.sh"
fi

echo "💿 Creating styled installer disk image ${DMG_PATH}..."

WORK_DIR="$(mktemp -d)"
MOUNTED=0

detach_volume() {
    local target="$1"
    for _ in 1 2 3; do
        if /usr/bin/hdiutil detach "${target}" -quiet >/dev/null 2>&1; then
            return 0
        fi
        sleep 1
    done
    /usr/bin/hdiutil detach "${target}" -force -quiet >/dev/null 2>&1 || true
}

cleanup() {
    if [[ "${MOUNTED}" == "1" ]] && mount | grep -q " on ${MOUNT_POINT} "; then
        detach_volume "${MOUNT_POINT}"
    fi
    rm -rf "${WORK_DIR}"
}
trap cleanup EXIT

if mount | grep -q " on ${MOUNT_POINT} "; then
    detach_volume "${MOUNT_POINT}"
fi

BG_TIFF="${WORK_DIR}/background.tiff"
swift "${MACOS_DIR}/scripts/generate_dmg_background.swift" "${BG_TIFF}"

APP_MB="$(du -sm "${APP_BUNDLE}" | awk '{print $1}')"
DMG_MB=$(( APP_MB + 28 ))
if [[ "${DMG_MB}" -lt 48 ]]; then
    DMG_MB=48
fi

RW_DMG="${WORK_DIR}/Whisper-rw.dmg"
/usr/bin/hdiutil create \
    -size "${DMG_MB}m" \
    -fs HFS+ \
    -volname "Whisper" \
    -type UDIF \
    -nospotlight \
    -ov \
    "${RW_DMG}" >/dev/null

/usr/bin/hdiutil attach \
    -readwrite \
    -noverify \
    -noautoopen \
    -nobrowse \
    -mountpoint "${MOUNT_POINT}" \
    "${RW_DMG}" >/dev/null
MOUNTED=1

mkdir -p "${MOUNT_POINT}/.background"
cp "${BG_TIFF}" "${MOUNT_POINT}/.background/background.tiff"
cp "${MACOS_DIR}/Resources/AppIcon.icns" "${MOUNT_POINT}/.VolumeIcon.icns"
ditto "${APP_BUNDLE}" "${MOUNT_POINT}/Whisper.app"
ln -s /Applications "${MOUNT_POINT}/Applications"

DSSTORE_ARGS=("${MOUNT_POINT}")
if [[ "${INCLUDE_PBBK:-0}" == "1" ]]; then
    DSSTORE_ARGS+=("--include-pbbk")
fi
swift "${MACOS_DIR}/scripts/generate_dmg_dsstore.swift" "${DSSTORE_ARGS[@]}"

if [[ -x "/usr/bin/SetFile" ]]; then
    /usr/bin/SetFile -a C "${MOUNT_POINT}"
    /usr/bin/SetFile -a V "${MOUNT_POINT}/.VolumeIcon.icns" "${MOUNT_POINT}/.background"
fi

sync
sleep 1
detach_volume "${MOUNT_POINT}"
MOUNTED=0

mkdir -p "$(dirname "${DMG_PATH}")"
rm -f "${DMG_PATH}"
/usr/bin/hdiutil convert \
    "${RW_DMG}" \
    -format UDZO \
    -imagekey zlib-level=9 \
    -ov \
    -o "${DMG_PATH}" >/dev/null

echo "✅ Styled DMG installer ready at: ${DMG_PATH}"
