#!/usr/bin/env python3
"""Generate multi-resolution Windows .ico (16, 24, 32, 48, 64, 128, 256 px PNG frames)
from macos/Resources/AppIcon.icns."""

import os
import struct
import subprocess
import tempfile

SIZES = [16, 24, 32, 48, 64, 128, 256]


def main() -> None:
    repo_root = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
    icns_path = os.path.join(repo_root, "macos", "Resources", "AppIcon.icns")
    out_ico = os.path.join(repo_root, "windows", "Whisper.App", "Assets", "Whisper.ico")
    os.makedirs(os.path.dirname(out_ico), exist_ok=True)

    frames: list[tuple[int, bytes]] = []
    with tempfile.TemporaryDirectory() as tmpdir:
        for sz in SIZES:
            png_path = os.path.join(tmpdir, f"icon_{sz}.png")
            subprocess.run(
                ["/usr/bin/sips", "-s", "format", "png", "-z", str(sz), str(sz), icns_path, "--out", png_path],
                check=True,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            with open(png_path, "rb") as f:
                png_bytes = f.read()
            if not png_bytes.startswith(b"\x89PNG\r\n\x1a\n"):
                raise RuntimeError(f"Generated frame {sz}px is not valid PNG")
            frames.append((sz, png_bytes))

    # ICONDIR header: reserved=0, type=1 (icon), count=len(frames)
    header = struct.pack("<HHH", 0, 1, len(frames))
    offset = 6 + 16 * len(frames)
    entries = bytearray()
    payload = bytearray()

    for sz, png_bytes in frames:
        w_byte = 0 if sz >= 256 else sz
        h_byte = 0 if sz >= 256 else sz
        # ICONDIRENTRY: bWidth, bHeight, bColorCount, bReserved, wPlanes, wBitCount, dwBytesInRes, dwImageOffset
        entries += struct.pack("<BBBBHHII", w_byte, h_byte, 0, 0, 1, 32, len(png_bytes), offset)
        payload += png_bytes
        offset += len(png_bytes)

    with open(out_ico, "wb") as f:
        f.write(header)
        f.write(entries)
        f.write(payload)

    print(f"✅ Generated {out_ico} ({len(frames)} PNG frames: {SIZES}, {os.path.getsize(out_ico)} bytes)")


if __name__ == "__main__":
    main()
