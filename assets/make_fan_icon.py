"""Generate the small fan icon and README image.

Requires Pillow. Run from any directory; output goes next to this script.
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageOps

S = 1024
C = S // 2
OUT = Path(__file__).resolve().parent

top = (47, 139, 234)
bottom = (8, 64, 150)

gradient = Image.new("RGB", (S, S))
draw = ImageDraw.Draw(gradient)
for y in range(S):
    t = y / float(S - 1)
    color = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3))
    draw.line([(0, y), (S, y)], fill=color)

mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).ellipse((28, 28, S - 28, S - 28), fill=255)
base = Image.new("RGBA", (S, S), (0, 0, 0, 0))
base.paste(gradient, (0, 0), mask)

blade_color = (238, 247, 255, 255)
for i in range(3):
    layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ld = ImageDraw.Draw(layer)
    rx = 26 * 4
    ry = 54 * 4
    cx = C
    cy = C - 65 * 4
    ld.ellipse((cx - rx, cy - ry, cx + rx, cy + ry), fill=blade_color)
    layer = layer.rotate(-(25 + 120 * i), resample=Image.BICUBIC, center=(C, C))
    base.alpha_composite(layer)

hub = ImageDraw.Draw(base)
hub.ellipse((C - 112, C - 112, C + 112, C + 112), fill=(240, 248, 255, 255))
hub.ellipse((C - 76, C - 76, C + 76, C + 76), fill=(17, 86, 181, 255))
hub.ellipse((C - 30, C - 30, C + 30, C + 30), fill=(245, 250, 255, 255))

icon = base.resize((256, 256), Image.LANCZOS)
icon.save(OUT / "fan.ico", format="ICO",
          sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])
icon.save(OUT / "fan.png")

# Desaturated copy used by the tray when curve control is paused.
alpha = icon.getchannel("A")
gray = ImageOps.grayscale(icon)
gray_icon = Image.merge("RGBA", (gray, gray, gray, alpha))
gray_icon.save(OUT / "fan-gray.ico", format="ICO",
               sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])
gray_icon.save(OUT / "fan-gray.png")
print("Generated", OUT / "fan.ico", "and", OUT / "fan-gray.ico")
