# -*- coding: utf-8 -*-
"""Generate SuiLanNote app icon (SuiLanNote/Resources/icon.ico) with Pillow.

图形：琥珀色圆角盒体 + 一张带折角的白色纸页 + 深色文字线条，呼应「燧岚」的暖色火种意象。
"""
import os
import struct
from io import BytesIO
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, 'SuiLanNote', 'Resources', 'icon.ico')
os.makedirs(os.path.dirname(OUT), exist_ok=True)

AMBER = (0xF5, 0x9E, 0x0B, 255)      # 盒体
AMBER_DEEP = (0xD9, 0x77, 0x06, 255)  # 底部暗部
PAPER = (0xFF, 0xFB, 0xF1, 255)       # 纸页
INK = (0x3F, 0x3A, 0x32, 255)         # 文字线条
ACCENT = (0xB4, 0x53, 0x09, 255)      # 标题强调线


def draw_logo(size):
    """按 64 单位坐标系绘制，超采样后缩放，保证边缘抗锯齿。"""
    ss = 8
    s = size * ss
    img = Image.new('RGBA', (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    k = s / 64.0

    def px(v):
        return v * k

    # 圆角盒体
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=15 * k, fill=AMBER)
    # 底部暗部（下半圆角内）
    d.rounded_rectangle([0, px(38), s - 1, s - 1], radius=15 * k, fill=AMBER_DEEP)
    d.rectangle([0, px(38), s - 1, px(50)], fill=AMBER_DEEP)
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=15 * k, outline=None)

    # 纸页（带折角）
    page = [(17, 11), (40, 11), (48, 19), (48, 53), (17, 53)]
    d.polygon([(px(x), px(y)) for x, y in page], fill=PAPER)
    # 折角
    fold = [(40, 11), (40, 19), (48, 19)]
    d.polygon([(px(x), px(y)) for x, y in fold], fill=(0xE8, 0xDF, 0xCE, 255))

    # 标题线（深琥珀）与正文线
    w = 2.6 * k
    d.rounded_rectangle([px(22), px(22), px(37), px(22) + w], radius=w / 2, fill=ACCENT)
    for i, (y, right) in enumerate([(29, 43), (35, 43), (41, 38)]):
        d.rounded_rectangle([px(22), px(y), px(right), px(y) + w * 0.72], radius=w / 2, fill=INK)

    return img.resize((size, size), Image.LANCZOS)


def write_ico(frames, dest):
    header = struct.pack('<HHH', 0, 1, len(frames))
    entries = b''
    data = b''
    offset = 6 + 16 * len(frames)
    for size, frame in frames:
        buf = BytesIO()
        frame.save(buf, format='PNG')
        png = buf.getvalue()
        entries += struct.pack('<BBBBHHII', size if size < 256 else 0, size if size < 256 else 0, 0, 0, 1, 32, len(png), offset)
        data += png
        offset += len(png)
    with open(dest, 'wb') as f:
        f.write(header + entries + data)


def main():
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = [(size, draw_logo(size)) for size in sizes]
    write_ico(frames, OUT)
    print(f'[ok] icon -> {OUT} ({os.path.getsize(OUT)} bytes)')


if __name__ == '__main__':
    main()
