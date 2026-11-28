"""Generates the Cadence application / tray icons (multi-size PNG-in-ICO).

Pure standard library: shapes are rendered from signed distance fields with
supersampling, so the output is crisp at every size. Run from the repo root:

    python tools/make_icons.py
"""
import math
import struct
import zlib
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "src" / "Cadence" / "Assets"
SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)

# Gradient endpoints (top-left -> bottom-right)
IDLE = ((0x5B, 0x6C, 0xFF), (0xA8, 0x6B, 0xFF))
ACTIVE = ((0x22, 0xD3, 0xEE), (0x34, 0xE0, 0xA1))


def sd_round_rect(px, py, half, radius):
    qx = abs(px) - half + radius
    qy = abs(py) - half + radius
    outside = math.hypot(max(qx, 0.0), max(qy, 0.0))
    return outside + min(max(qx, qy), 0.0) - radius


def render(size, colors):
    ss = 4 if size >= 64 else 6
    c0, c1 = colors
    rows = []
    for y in range(size):
        row = bytearray()
        for x in range(size):
            cov_bg = 0.0
            cov_fg = 0.0
            for sy in range(ss):
                for sx in range(ss):
                    u = (x + (sx + 0.5) / ss) / size * 2.0 - 1.0  # -1..1
                    v = (y + (sy + 0.5) / ss) / size * 2.0 - 1.0
                    if sd_round_rect(u, v, 0.94, 0.42) <= 0.0:
                        cov_bg += 1.0
                        # glyph: ring + centre dot, slightly offset up-left (a "click")
                        gx, gy = u + 0.04, v + 0.04
                        r = math.hypot(gx, gy)
                        ring = abs(r - 0.47) - 0.085
                        dot = r - 0.17
                        if min(ring, dot) <= 0.0:
                            cov_fg += 1.0
            n = ss * ss
            a_bg = cov_bg / n
            a_fg = cov_fg / n
            t = (x + y) / (2.0 * max(size - 1, 1))
            bg = [c0[i] + (c1[i] - c0[i]) * t for i in range(3)]
            # subtle top highlight for depth
            hl = max(0.0, 1.0 - y / (size * 0.55)) * 0.10
            bg = [min(255.0, c + (255.0 - c) * hl) for c in bg]
            fg_mix = 0.0 if a_bg == 0 else a_fg / a_bg
            col = [bg[i] * (1 - fg_mix) + 255.0 * fg_mix for i in range(3)]
            row += bytes((int(col[0] + 0.5), int(col[1] + 0.5), int(col[2] + 0.5), int(a_bg * 255 + 0.5)))
        rows.append(bytes(row))
    return rows


def png_bytes(size, rows):
    raw = b"".join(b"\x00" + r for r in rows)

    def chunk(tag, data):
        c = struct.pack(">I", len(data)) + tag + data
        return c + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def write_ico(path, colors):
    images = [(s, png_bytes(s, render(s, colors))) for s in SIZES]
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = b""
    blobs = b""
    for s, data in images:
        dim = 0 if s >= 256 else s
        entries += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
        blobs += data
    path.write_bytes(header + entries + blobs)
    print("wrote", path)


if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True)
    write_ico(OUT / "Cadence.ico", IDLE)
    write_ico(OUT / "CadenceActive.ico", ACTIVE)
