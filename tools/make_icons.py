"""Generates the app and tray icons (src/ScreenTranslator/Assets/*.ico). Requires Pillow and a CJK font."""
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

FONT = sys.argv[1] if len(sys.argv) > 1 else "/usr/share/fonts/truetype/wqy/wqy-microhei.ttc"
OUT = Path(__file__).resolve().parent.parent / "src" / "ScreenTranslator" / "Assets"
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def render(size: int, active: bool) -> Image.Image:
    scale = 4
    s = size * scale
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    top, bottom = (59, 130, 246), (79, 70, 229)
    gradient = Image.new("RGBA", (s, s))
    gd = ImageDraw.Draw(gradient)
    for y in range(s):
        t = y / max(1, s - 1)
        gd.line([(0, y), (s, y)], fill=tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,))
    mask = Image.new("L", (s, s), 0)
    pad = int(s * 0.04)
    ImageDraw.Draw(mask).rounded_rectangle([pad, pad, s - pad, s - pad], radius=int(s * 0.22), fill=255)
    img.paste(gradient, (0, 0), mask)

    draw = ImageDraw.Draw(img)
    font = ImageFont.truetype(FONT, int(s * 0.62))
    box = draw.textbbox((0, 0), "译", font=font)
    w, h = box[2] - box[0], box[3] - box[1]
    draw.text(((s - w) / 2 - box[0], (s - h) / 2 - box[1]), "译", font=font, fill=(255, 255, 255, 255))

    if active:
        r = int(s * 0.2)
        cx, cy = s - r - pad, s - r - pad
        draw.ellipse([cx - r - scale * 2, cy - r - scale * 2, cx + r + scale * 2, cy + r + scale * 2], fill=(255, 255, 255, 255))
        draw.ellipse([cx - r, cy - r, cx + r, cy + r], fill=(34, 197, 94, 255))
    return img.resize((size, size), Image.LANCZOS)


def save(name: str, active: bool) -> None:
    images = [render(size, active) for size in SIZES]
    images[-1].save(OUT / name, format="ICO", sizes=[(i.width, i.height) for i in images], append_images=images[:-1])


if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True)
    save("app.ico", False)
    save("app-active.ico", True)
    render(256, False).save(OUT / "app-256.png")
    print("icons written to", OUT)
