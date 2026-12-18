#!/usr/bin/env python3
"""Regenerate and verify aktop's platform icons with rsvg-convert and Pillow."""

from io import BytesIO
from pathlib import Path
import struct
import subprocess

from PIL import Image


ICON_DIR = Path(__file__).resolve().parents[1] / "assets" / "icon"
PNG_SIZES = (16, 32, 48, 64, 128, 256, 512)
ICO_SIZES = (16, 24, 32, 48, 64, 128, 256)
ICNS_ENTRIES = (
    (b"icp4", 16), (b"icp5", 32), (b"icp6", 64), (b"ic07", 128),
    (b"ic08", 256), (b"ic09", 512), (b"ic10", 1024),
    (b"ic11", 32), (b"ic12", 64), (b"ic13", 256), (b"ic14", 512),
)
PNG_MAGIC = b"\x89PNG\r\n\x1a\n"


def render(size):
    svg = "aktop-small.svg" if size <= 32 else "aktop.svg"
    return subprocess.check_output([
        "rsvg-convert", "-w", str(size), "-h", str(size), str(ICON_DIR / svg),
    ])


def ico_bitmap(png, size):
    with Image.open(BytesIO(png)) as image:
        bitmap = image.convert("RGBA").transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    # ICO DIBs store bottom-up BGRA pixels followed by a one-bit AND mask.
    # The height counts both layers and each mask row is padded to four bytes.
    pixels = bitmap.tobytes("raw", "BGRA")
    mask = bitmap.getchannel("A").point(lambda alpha: 255 if alpha == 0 else 0).convert("1")
    mask_bytes = mask.tobytes()
    row_bytes = (size + 7) // 8
    padding = bytes(-row_bytes % 4)
    padded_mask = b"".join(
        mask_bytes[start:start + row_bytes] + padding
        for start in range(0, len(mask_bytes), row_bytes)
    )
    header = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    return header + pixels + padded_mask


def write_ico(path, pngs):
    directory = bytearray(struct.pack("<HHH", 0, 1, len(ICO_SIZES)))
    offset = len(directory) + 16 * len(ICO_SIZES)
    entries = []
    for size in ICO_SIZES:
        entry = pngs[size] if size == 256 else ico_bitmap(pngs[size], size)
        side = size % 256
        directory += struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(entry), offset)
        entries.append(entry)
        offset += len(entry)
    path.write_bytes(directory + b"".join(entries))


def write_icns(path, pngs):
    entries = b"".join(
        struct.pack(">4sI", kind, 8 + len(pngs[size])) + pngs[size]
        for kind, size in ICNS_ENTRIES
    )
    path.write_bytes(struct.pack(">4sI", b"icns", 8 + len(entries)) + entries)


def verify_png(data, size):
    with Image.open(BytesIO(data), formats=["PNG"]) as image:
        if image.size != (size, size):
            raise ValueError(f"Expected a {size} px PNG, got {image.size}")
        image.verify()


def verify_ico(path, pngs):
    with Image.open(path, formats=["ICO"]) as image:
        if image.ico.sizes() != {(size, size) for size in ICO_SIZES}:
            raise ValueError("Unexpected ICO sizes")
        for size in ICO_SIZES:
            frame = image.ico.getimage((size, size))
            with Image.open(BytesIO(pngs[size])) as png:
                if frame.convert("RGBA").tobytes() != png.convert("RGBA").tobytes():
                    raise ValueError(f"ICO entry differs from the {size} px render")

    data = path.read_bytes()
    for index, size in enumerate(ICO_SIZES):
        length, offset = struct.unpack_from("<II", data, 6 + index * 16 + 8)
        if data[offset:offset + length].startswith(PNG_MAGIC) != (size == 256):
            raise ValueError(f"Wrong encoding for the {size} px ICO entry")


def verify_icns(path):
    data = path.read_bytes()
    if struct.unpack_from(">4sI", data) != (b"icns", len(data)):
        raise ValueError("Invalid ICNS header")
    offset = 8
    for kind, size in ICNS_ENTRIES:
        entry_kind, length = struct.unpack_from(">4sI", data, offset)
        if entry_kind != kind or length < 8 or offset + length > len(data):
            raise ValueError(f"Invalid ICNS entry for {kind!r}")
        verify_png(data[offset + 8:offset + length], size)
        offset += length
    if offset != len(data):
        raise ValueError("Unexpected trailing data in ICNS")


def main():
    sizes = set(PNG_SIZES) | set(ICO_SIZES) | {size for _, size in ICNS_ENTRIES}
    pngs = {size: render(size) for size in sorted(sizes)}
    png_dir = ICON_DIR / "png"
    png_dir.mkdir(exist_ok=True)
    for size in PNG_SIZES:
        path = png_dir / f"aktop-{size}.png"
        path.write_bytes(pngs[size])
        verify_png(path.read_bytes(), size)

    ico = ICON_DIR / "aktop.ico"
    icns = ICON_DIR / "aktop.icns"
    write_ico(ico, pngs)
    write_icns(icns, pngs)
    verify_ico(ico, pngs)
    verify_icns(icns)
    print("Verified aktop.ico, aktop.icns and all hicolor PNGs.")


if __name__ == "__main__":
    main()
