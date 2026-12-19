"""Genera los iconos del botón (círculo gris con un sello "AB" en trazo blanco) como PNG en base64.

Uso: python3 tools/make_icons.py   (requiere Pillow)
"""
import base64
import io
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

OUT = Path(__file__).resolve().parent.parent / "resources"
S = 1024
GRAY = (142, 142, 142, 255)
WHITE = (255, 255, 255, 255)


def render(stroke, text=True):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.ellipse([10, 10, S - 10, S - 10], fill=GRAY)
    w = int(S * stroke / 100)
    d.rounded_rectangle([S * 0.17, S * 0.30, S * 0.83, S * 0.70], radius=S * 0.05, outline=WHITE, width=w)
    if text:
        try:
            font = ImageFont.truetype("DejaVuSans-Bold.ttf", int(S * 0.30))
        except OSError:
            font = ImageFont.load_default()
        d.text((S / 2, S / 2), "AB", fill=WHITE, font=font, anchor="mm")
    else:
        d.line([S * 0.30, S * 0.50, S * 0.70, S * 0.50], fill=WHITE, width=w)
    return img


def save(size, stroke, name, text=True):
    buf = io.BytesIO()
    render(stroke, text).resize((size, size), Image.LANCZOS).save(buf, "PNG")
    (OUT / name).write_text(base64.b64encode(buf.getvalue()).decode())


save(32, 5.0, "asbuilt32.b64")
save(16, 9.0, "asbuilt16.b64")
