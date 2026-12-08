#!/usr/bin/env python3
"""Draws Savefile Pocket's Steam library art and desktop icon (flat colours, no gradients).

    python3 tools/art/make-art.py            # writes data/steam-art/*.png and data/linux/*.png

Needs Pillow. The results are committed; run this again only when the look changes.
"""
import math
import os
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
FONT = os.path.join(ROOT, "src", "Pocket.App", "Assets", "Fonts", "Nunito.ttf")
VIOLET = (142, 107, 255)
VIOLET_LIGHT = (164, 135, 255)
INK = (28, 26, 38)
INK_2 = (38, 35, 52)
INK_3 = (46, 42, 64)
WHITE = (255, 255, 255)
DIM = (176, 170, 200)
SS = 3  # supersampling


def font(size, weight=800):
    f = ImageFont.truetype(FONT, size)
    try:
        f.set_variation_by_axes([weight])
    except Exception:
        pass
    return f


def icon(size, plate=True):
    """The Savefile icon: a memory card with a play button on the label."""
    s = size * SS
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    k = s / 512
    if plate:
        d.rounded_rectangle([0, 0, s - 1, s - 1], radius=114 * k, fill=VIOLET)
    card = [(150, 96), (330, 96), (376, 142), (376, 392), (136, 392), (136, 110)]
    d.rounded_rectangle([136 * k, 96 * k, 376 * k, 420 * k], radius=28 * k, fill=WHITE)
    # the cut corner, top right
    d.polygon([(330 * k, 90 * k), (382 * k, 90 * k), (382 * k, 142 * k)], fill=VIOLET if plate else (0, 0, 0, 0))
    d.polygon([(330 * k, 96 * k), (376 * k, 142 * k), (330 * k, 142 * k)], fill=WHITE)
    del card
    pin = tuple(int(v + (255 - v) * 0.65) for v in VIOLET)
    for x in (176, 212, 248, 284, 320):
        d.rounded_rectangle([x * k, 356 * k, (x + 18) * k, 396 * k], radius=6 * k, fill=pin)
    tri = [(228, 186), (228, 290), (310, 238)]
    d.polygon([(x * k, y * k) for x, y in tri], fill=VIOLET)
    d.line([(x * k, y * k) for x, y in tri + tri[:1]], fill=VIOLET, width=int(24 * k), joint="curve")
    for x, y in tri:
        d.ellipse([(x - 12) * k, (y - 12) * k, (x + 12) * k, (y + 12) * k], fill=VIOLET)
    return img.resize((size, size), Image.LANCZOS)


def mochi(width, happy=True):
    """Mochi: a violet dome with two white eyes and no mouth."""
    w = width * SS
    h = int(w * 0.74)
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    a = w * 0.46
    top = h * 0.06
    base = h * 0.9
    pts = []
    n = 96
    for i in range(n + 1):
        t = math.pi * i / n
        x = w / 2 - a * math.cos(t)
        y = base - (base - top) * (math.sin(t) ** 0.62)
        pts.append((x, y))
    d.polygon(pts, fill=VIOLET)
    d.rounded_rectangle([w / 2 - a, base - h * 0.1, w / 2 + a, base + h * 0.06], radius=h * 0.07, fill=VIOLET)
    inner = [(w / 2 + (x - w / 2) * 0.74 - w * 0.03, base - (base - y) * 0.72 - h * 0.1) for x, y in pts]
    d.polygon(inner, fill=VIOLET_LIGHT)
    # highlight
    d.ellipse([w * 0.2, h * 0.2, w * 0.3, h * 0.28], fill=(214, 200, 255))
    d.ellipse([w * 0.31, h * 0.17, w * 0.345, h * 0.205], fill=(214, 200, 255))
    ex, ey, er = w * 0.14, h * 0.56, w * 0.062
    for cx in (w / 2 - ex, w / 2 + ex):
        if happy:
            box = [cx - er * 1.25, ey - er * 1.1, cx + er * 1.25, ey + er * 1.4]
            d.arc(box, 180, 360, fill=WHITE, width=int(er * 0.72))
            for sx in (-1, 1):
                px = cx + sx * (er * 1.25 - er * 0.36)
                py = ey + er * 0.15
                d.ellipse([px - er * 0.36, py - er * 0.36, px + er * 0.36, py + er * 0.36], fill=WHITE)
        else:
            d.ellipse([cx - er * 0.8, ey - er * 1.3, cx + er * 0.8, ey + er * 1.3], fill=WHITE)
    return img.resize((width, int(width * 0.74)), Image.LANCZOS)


def backdrop(w, h):
    """The gallery's background: ink, with a few big flat circles."""
    img = Image.new("RGB", (w * 2, h * 2), INK)
    d = ImageDraw.Draw(img)
    for cx, cy, r, c in ((0.08, 0.2, 0.42, INK_2), (0.9, 0.05, 0.5, INK_2), (0.75, 1.0, 0.55, INK_3), (0.3, 1.1, 0.35, INK_2)):
        R = r * h * 2
        d.ellipse([cx * w * 2 - R, cy * h * 2 - R, cx * w * 2 + R, cy * h * 2 + R], fill=c)
    return img.resize((w, h), Image.LANCZOS)


def wordmark(scale, colour=WHITE, pill=True):
    """'Savefile' with the POCKET pill, on transparent."""
    f = font(int(120 * scale))
    pf = font(int(40 * scale), 800)
    tmp = ImageDraw.Draw(Image.new("RGBA", (10, 10)))
    tw = tmp.textlength("Savefile", font=f)
    pw = tmp.textlength("POCKET", font=pf) + 52 * scale
    w = int(tw + (30 * scale + pw if pill else 0)) + 8
    h = int(170 * scale)
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.text((0, h / 2), "Savefile", font=f, fill=colour, anchor="lm")
    if pill:
        x = tw + 30 * scale
        ph = 74 * scale
        y = h / 2 - ph / 2 + 8 * scale
        d.rounded_rectangle([x, y, x + pw, y + ph], radius=ph / 2, fill=VIOLET)
        d.text((x + pw / 2, y + ph / 2), "POCKET", font=pf, fill=WHITE, anchor="mm")
    return img


def paste(dst, src, cx, cy):
    dst.paste(src, (int(cx - src.width / 2), int(cy - src.height / 2)), src)


def main():
    art = os.path.join(ROOT, "data", "steam-art")
    linux = os.path.join(ROOT, "data", "linux")
    os.makedirs(art, exist_ok=True)
    os.makedirs(linux, exist_ok=True)

    icon(256).save(os.path.join(art, "icon.png"))
    icon(256).save(os.path.join(linux, "dev.theroben.savefile-pocket.png"))

    # Portrait capsule, 600x900.
    img = backdrop(600, 900).convert("RGBA")
    paste(img, mochi(330), 300, 360)
    paste(img, icon(112), 300, 610)
    wm = wordmark(0.62)
    paste(img, wm, 300, 740)
    img.convert("RGB").save(os.path.join(art, "capsule.png"))

    # Wide capsule, 920x430.
    img = backdrop(920, 430).convert("RGBA")
    paste(img, mochi(250), 190, 225)
    paste(img, wordmark(0.78), 610, 190)
    d = ImageDraw.Draw(img)
    d.text((610, 290), "Some saves you never overwrite.", font=font(30, 600), fill=DIM, anchor="mm")
    img.convert("RGB").save(os.path.join(art, "wide.png"))

    # Library hero, 3840x1240: quiet, the logo sits on top of it.
    img = backdrop(3840, 1240).convert("RGBA")
    paste(img, mochi(620), 3000, 700)
    img.convert("RGB").save(os.path.join(art, "hero.png"))

    # Logo over the hero.
    wm = wordmark(1.6)
    logo = Image.new("RGBA", (wm.width + 300, 300), (0, 0, 0, 0))
    paste(logo, icon(230), 130, 150)
    logo.paste(wm, (290, int(150 - wm.height / 2)), wm)
    logo.save(os.path.join(art, "logo.png"))
    print("art written to", art)


if __name__ == "__main__":
    main()
