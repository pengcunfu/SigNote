# -*- coding: utf-8 -*-
"""Generate SigNote app icon (SigNote/Resources/icon.ico) with Pillow.

图形沿用燧岚工具箱的平面 Logo（圆角方形 + 终端提示符 >_），背景色改为橙色 #F97316。
"""
import os
import struct
from io import BytesIO
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, 'SigNote', 'Resources', 'icon.ico')
os.makedirs(os.path.dirname(OUT), exist_ok=True)

AMBER = (0xF9, 0x73, 0x16, 255)  # 盒体背景（橙色）
PAPER = (0xFF, 0xFB, 0xF1, 255)  # 提示符箭头
INK = (0x7C, 0x2D, 0x12, 255)    # 提示符下划线（橙底上用深色保证对比度）


def _stroke(d, points, width, fill, k):
    w = max(1, int(round(width * k)))
    d.line([(x * k, y * k) for x, y in points], fill=fill, width=w, joint='curve')
    r = w / 2.0
    for x, y in points:
        d.ellipse([x * k - r, y * k - r, x * k + r, y * k + r], fill=fill)


def draw_logo(size):
    """按 64 单位坐标系绘制，超采样后缩放，保证边缘抗锯齿。"""
    ss = 8
    s = size * ss
    img = Image.new('RGBA', (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    k = s / 64.0

    # 圆角盒体（直接作为图标外形）
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=15 * k, fill=AMBER)

    if size <= 24:
        # 小尺寸：放大提示符、加粗描边，保证 16px 下仍可辨认
        _stroke(d, [(14, 19), (30, 32), (14, 45)], 7.5, PAPER, k)
        _stroke(d, [(36, 45), (50, 45)], 7.5, INK, k)
    else:
        _stroke(d, [(16, 20), (30, 32), (16, 44)], 6.2, PAPER, k)
        _stroke(d, [(36, 44), (48, 44)], 6.2, INK, k)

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
