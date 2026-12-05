"""Draws the mobile app's built-in skins: skin.json and the pictures for each, into
src/AcidBoy.Mobile/Resources/Raw/Skins/<id>/.

    python tools/make_builtin_skins.py

Needs Pillow (pip install pillow). The output is committed; run this again after changing a skin here.
The skin format is described in docs/emulator/mobile-skins.md.

- classic: a gray handheld with every control drawn as a picture (with pressed pictures).
- berry:   a berry-colored body with only a background picture; the buttons use the app's vector style in the
           skin's colors, which shows the fallback.
"""

import json
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent.parent / "src" / "AcidBoy.Mobile" / "Resources" / "Raw" / "Skins"
SS = 2  # supersampling, for smooth edges

PORTRAIT = (1080, 2160)
LANDSCAPE = (2160, 1080)


# ---------------------------------------------------------------- geometry (shared by both skins)

def portrait_geometry():
    return {
        "bezel": (80, 140, 920, 830),       # x, y, w, h
        "screen": (165, 205, 750, 675),     # 160:144
        "logo": (100, 1010),
        "dpad": (100, 1250, 380, 380),
        "a": (810, 1270, 190, 190),
        "b": (590, 1380, 190, 190),
        "select": (330, 1800, 170, 56),
        "start": (580, 1800, 170, 56),
        "pause": (960, 30, 90, 90),
        "fastForward": (850, 30, 90, 90),
        "speaker": (770, 1880),
    }


def landscape_geometry():
    return {
        "bezel": (600, 50, 960, 900),
        "screen": (650, 100, 860, 774),
        "logo": (620, 985),
        "dpad": (130, 330, 400, 400),
        "a": (1900, 330, 200, 200),
        "b": (1660, 450, 200, 200),
        "select": (245, 880, 170, 56),
        "start": (1765, 880, 170, 56),
        "pause": (2040, 30, 90, 90),
        "fastForward": (1930, 30, 90, 90),
        "speaker": None,
    }


# ---------------------------------------------------------------- drawing helpers

def canvas(size, color=(0, 0, 0, 0)):
    image = Image.new("RGBA", (size[0] * SS, size[1] * SS), color)
    return image, ImageDraw.Draw(image)


def finish(image, size, path):
    image.resize(size, Image.LANCZOS).save(path, optimize=True)


def s(*values):
    return [v * SS for v in values]


def box(rect):
    x, y, w, h = rect
    return s(x, y, x + w, y + h)


def font(size):
    return ImageFont.load_default(size=size * SS)


def text(draw, xy, label, size, fill, anchor="la"):
    draw.text(s(*xy), label, font=font(size), fill=fill, anchor=anchor)


def body(size, color, shade):
    image, draw = canvas(size, color)
    # A soft edge, like the shell's rim.
    draw.rounded_rectangle(s(12, 12, size[0] - 12, size[1] - 12), radius=60 * SS, outline=shade, width=6 * SS)
    return image, draw


def bezel(draw, rect, screen, color, dot_color):
    x, y, w, h = rect
    # Rounded, with a larger bottom-right corner.
    draw.rounded_rectangle(box(rect), radius=34 * SS, fill=color)
    draw.pieslice(s(x + w - 220, y + h - 220, x + w, y + h), 0, 90, fill=color)
    sx, sy, sw, sh = screen
    draw.rectangle(s(sx - 6, sy - 6, sx + sw + 6, sy + sh + 6), fill=(20, 22, 24, 255))
    # The power light, left of the screen.
    cy = sy + sh * 0.35
    draw.ellipse(s(x + 18, cy - 10, x + 38, cy + 10), fill=dot_color)


def speaker(draw, origin, color):
    if origin is None:
        return
    x, y = origin
    for i in range(6):
        ox = x + i * 38
        draw.rounded_rectangle(s(ox, y - i * 18, ox + 14, y - i * 18 + 150), radius=7 * SS, fill=color)


def dpad_image(size, fill, edge, highlight=None, direction=None):
    """The cross; with direction, only that arm (for the pressed pictures)."""
    w, h = size
    image, draw = canvas(size)
    arm = w * 0.34
    c = w / 2
    arms = {
        "up": (c - arm / 2, 4, c + arm / 2, c),
        "down": (c - arm / 2, c, c + arm / 2, h - 4),
        "left": (4, c - arm / 2, c, c + arm / 2),
        "right": (c, c - arm / 2, w - 4, c + arm / 2),
    }
    if direction is None:
        draw.rounded_rectangle(s(c - arm / 2 - 4, 0, c + arm / 2 + 4, h), radius=16 * SS, fill=edge)
        draw.rounded_rectangle(s(0, c - arm / 2 - 4, w, c + arm / 2 + 4), radius=16 * SS, fill=edge)
        draw.rounded_rectangle(s(c - arm / 2, 4, c + arm / 2, h - 4), radius=13 * SS, fill=fill)
        draw.rounded_rectangle(s(4, c - arm / 2, w - 4, c + arm / 2), radius=13 * SS, fill=fill)
        draw.ellipse(s(c - arm * 0.22, c - arm * 0.22, c + arm * 0.22, c + arm * 0.22), outline=edge, width=3 * SS)
        # A small arrow on each arm.
        for name, (x0, y0, x1, y1) in arms.items():
            mx, my = (x0 + x1) / 2, (y0 + y1) / 2
            t = arm * 0.16
            points = {
                "up": [(mx, my - t), (mx - t, my + t * 0.6), (mx + t, my + t * 0.6)],
                "down": [(mx, my + t), (mx - t, my - t * 0.6), (mx + t, my - t * 0.6)],
                "left": [(mx - t, my), (mx + t * 0.6, my - t), (mx + t * 0.6, my + t)],
                "right": [(mx + t, my), (mx - t * 0.6, my - t), (mx - t * 0.6, my + t)],
            }[name]
            draw.polygon([(px * SS, py * SS) for px, py in points], fill=edge)
    else:
        x0, y0, x1, y1 = arms[direction]
        draw.rounded_rectangle(s(x0, y0, x1, y1), radius=13 * SS, fill=highlight)
    return image


def round_button(size, fill, rim, label, ink):
    image, draw = canvas(size)
    w, h = size
    draw.ellipse(s(0, 0, w, h), fill=rim)
    draw.ellipse(s(5, 5, w - 5, h - 9), fill=fill)
    draw.ellipse(s(w * 0.22, h * 0.14, w * 0.5, h * 0.34), fill=(255, 255, 255, 50))  # a shine
    if label:
        text(draw, (w / 2, h / 2), label, int(h * 0.36), ink, anchor="mm")
    return image


def pill(size, fill, rim):
    image, draw = canvas(size)
    w, h = size
    draw.rounded_rectangle(s(0, 0, w, h), radius=h / 2 * SS, fill=rim)
    draw.rounded_rectangle(s(4, 4, w - 4, h - 6), radius=(h / 2 - 4) * SS, fill=fill)
    return image


def pause_icon(size, fill, rim, ink):
    image, draw = canvas(size)
    w, h = size
    draw.ellipse(s(0, 0, w, h), fill=rim)
    draw.ellipse(s(4, 4, w - 4, h - 4), fill=fill)
    bar, bh = w * 0.12, h * 0.4
    draw.rounded_rectangle(s(w / 2 - bar * 1.6, h / 2 - bh / 2, w / 2 - bar * 0.6, h / 2 + bh / 2), radius=3 * SS, fill=ink)
    draw.rounded_rectangle(s(w / 2 + bar * 0.6, h / 2 - bh / 2, w / 2 + bar * 1.6, h / 2 + bh / 2), radius=3 * SS, fill=ink)
    return image


def fast_forward_icon(size, fill, rim, ink):
    image, draw = canvas(size)
    w, h = size
    draw.ellipse(s(0, 0, w, h), fill=rim)
    draw.ellipse(s(4, 4, w - 4, h - 4), fill=fill)
    t = w * 0.2
    for i in range(2):
        x = w / 2 - t + i * t
        draw.polygon([(x * SS, (h / 2 - t) * SS), ((x + t) * SS, h / 2 * SS), (x * SS, (h / 2 + t) * SS)], fill=ink)
    return image


def save(image, path, size):
    image.resize(size, Image.LANCZOS).save(path, optimize=True)


def size_of(rect):
    return (rect[2], rect[3])


# ---------------------------------------------------------------- skins

def labels(draw, g, ink, letters=True):
    """Names under the buttons, drawn on the body (A and B too unless the buttons carry their own letters)."""
    for key, label in (("select", "SELECT"), ("start", "START")):
        x, y, w, h = g[key]
        text(draw, (x + w / 2, y + h + 34), label, 24, ink, anchor="mm")
    for key in ("a", "b") if letters else ():
        x, y, w, h = g[key]
        text(draw, (x + w / 2, y + h + 34), key.upper(), 30, ink, anchor="mm")


def classic():
    out = ROOT / "classic"
    out.mkdir(parents=True, exist_ok=True)
    body_color, rim = (200, 196, 190, 255), (172, 168, 162, 255)
    ink = (48, 46, 120, 255)

    layouts = {}
    for name, size, g in (("portrait", PORTRAIT, portrait_geometry()), ("landscape", LANDSCAPE, landscape_geometry())):
        image, draw = body(size, body_color, rim)
        bezel(draw, g["bezel"], g["screen"], (95, 98, 115, 255), (210, 40, 50, 255))
        text(draw, g["logo"], "AcidBoy", 54, ink)
        speaker(draw, g["speaker"], rim)
        labels(draw, g, ink)
        finish(image, size, out / f"{name}.png")
        layouts[name] = g

    g = portrait_geometry()
    dpad_size = size_of(g["dpad"])
    save(dpad_image(dpad_size, (40, 40, 44, 255), (22, 22, 24, 255)), out / "dpad.png", dpad_size)
    for direction in ("up", "down", "left", "right"):
        save(dpad_image(dpad_size, None, None, highlight=(0, 0, 0, 120), direction=direction), out / f"dpad-{direction}.png", dpad_size)
    button = size_of(g["a"])
    save(round_button(button, (160, 30, 80, 255), (110, 16, 52, 255), "", ink), out / "button.png", button)
    save(round_button(button, (120, 18, 58, 255), (90, 10, 40, 255), "", ink), out / "button-down.png", button)
    small = size_of(g["select"])
    save(pill(small, (120, 118, 122, 255), (90, 88, 92, 255)), out / "pill.png", small)
    save(pill(small, (80, 78, 82, 255), (60, 58, 62, 255)), out / "pill-down.png", small)
    icon = size_of(g["pause"])
    save(pause_icon(icon, (225, 222, 216, 255), rim, ink), out / "pause.png", icon)
    save(fast_forward_icon(icon, (225, 222, 216, 255), rim, ink), out / "fast-forward.png", icon)
    save(fast_forward_icon(icon, (160, 30, 80, 255), (110, 16, 52, 255), (255, 255, 255, 255)), out / "fast-forward-down.png", icon)

    def layout(name, size, g):
        return {
            "size": list(size),
            "align": "bottom" if name == "portrait" else "center",
            "background": f"{name}.png",
            "screen": list(g["screen"]),
            "elements": [
                {"type": "dpad", "rect": list(g["dpad"]), "image": "dpad.png",
                 "pressed": {d: f"dpad-{d}.png" for d in ("up", "down", "left", "right")}},
                {"type": "button", "input": "a", "rect": list(g["a"]), "image": "button.png", "pressedImage": "button-down.png", "extend": [25, 25, 25, 25]},
                {"type": "button", "input": "b", "rect": list(g["b"]), "image": "button.png", "pressedImage": "button-down.png", "extend": [25, 25, 25, 25]},
                {"type": "button", "input": "select", "rect": list(g["select"]), "image": "pill.png", "pressedImage": "pill-down.png", "extend": [20, 25, 20, 40]},
                {"type": "button", "input": "start", "rect": list(g["start"]), "image": "pill.png", "pressedImage": "pill-down.png", "extend": [20, 25, 20, 40]},
                {"type": "pause", "rect": list(g["pause"]), "image": "pause.png", "extend": [15, 15, 15, 15]},
                {"type": "fastForward", "rect": list(g["fastForward"]), "image": "fast-forward.png", "pressedImage": "fast-forward-down.png", "extend": [10, 15, 10, 15]},
            ],
        }

    write_json(out, {
        "format": 1, "id": "classic", "name": "Classic", "author": "AcidBoy",
        "colors": {"background": "#C8C4BE", "accent": "#A01E50", "onAccent": "#FFFFFF",
                   "fill": "#E1DED8", "edge": "#ACA8A2", "ink": "#302E78"},
        "portrait": layout("portrait", PORTRAIT, layouts["portrait"]),
        "landscape": layout("landscape", LANDSCAPE, layouts["landscape"]),
    })


def berry():
    out = ROOT / "berry"
    out.mkdir(parents=True, exist_ok=True)
    body_color, rim = (122, 28, 76, 255), (92, 18, 56, 255)
    ink = (255, 214, 232, 255)

    layouts = {}
    for name, size, g in (("portrait", PORTRAIT, portrait_geometry()), ("landscape", LANDSCAPE, landscape_geometry())):
        image, draw = body(size, body_color, rim)
        bezel(draw, g["bezel"], g["screen"], (24, 24, 28, 255), (90, 230, 120, 255))
        text(draw, g["logo"], "AcidBoy", 54, ink)
        speaker(draw, g["speaker"], rim)
        labels(draw, g, ink, letters=False)  # the vector buttons show A and B
        finish(image, size, out / f"{name}.png")
        layouts[name] = g

    def layout(name, size, g):
        # No pictures for the controls: they are drawn in the skin's colors.
        return {
            "size": list(size),
            "align": "bottom" if name == "portrait" else "center",
            "background": f"{name}.png",
            "screen": list(g["screen"]),
            "elements": [
                {"type": "dpad", "rect": list(g["dpad"])},
                {"type": "button", "input": "a", "rect": list(g["a"]), "extend": [25, 25, 25, 25]},
                {"type": "button", "input": "b", "rect": list(g["b"]), "extend": [25, 25, 25, 25]},
                {"type": "button", "input": "select", "rect": list(g["select"]), "label": "", "extend": [20, 25, 20, 40]},
                {"type": "button", "input": "start", "rect": list(g["start"]), "label": "", "extend": [20, 25, 20, 40]},
                {"type": "pause", "rect": list(g["pause"]), "extend": [15, 15, 15, 15]},
                {"type": "fastForward", "rect": list(g["fastForward"]), "extend": [10, 15, 10, 15]},
            ],
        }

    write_json(out, {
        "format": 1, "id": "berry", "name": "Berry", "author": "AcidBoy",
        "colors": {"background": "#7A1C4C", "fill": "#2A2A30", "edge": "#141418", "ink": "#FFD6E8",
                   "accent": "#C5F802", "onAccent": "#121212"},
        "portrait": layout("portrait", PORTRAIT, layouts["portrait"]),
        "landscape": layout("landscape", LANDSCAPE, layouts["landscape"]),
    })


def write_json(out, skin):
    (out / "skin.json").write_text(json.dumps(skin, indent=2) + "\n", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    classic()
    berry()
    print(f"Skins written to {ROOT}")
