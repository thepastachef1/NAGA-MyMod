#!/usr/bin/env python3
"""
Generates the Scoreboard Live artwork + layout.

  plate.png    2048x1024 black scoreboard: labels, panel borders, logo, and dim ("unlit") LED segments
  glyphs.png   lit LED glyphs (one row): 0-9, G, L, -, <, >   (the plugin draws these on top of the plate)
  layout.txt   where every digit cell sits (the plugin reads this; edit it to move things)
  preview.png  a mock-up with sample values (not used by the game)

Usage:  python3 make_scoreboard.py [--out DIR] [--font TTF] [--logo PNG] [--led RRGGBB] [--squeeze 0.85]
"""
import argparse, os, math
from PIL import Image, ImageDraw, ImageFont, ImageFilter

W, H = 2048, 1024
CELL_W, CELL_H = 176, 272          # glyph cell in glyphs.png (includes glow padding)
BODY_W, BODY_H = 144, 240          # LED digit body inside the cell
PAD = (CELL_W - BODY_W) // 2       # 16
ORDER = "0123456789GL-<>"
SS = 4                             # supersampling for the segment art

SEGS = {
    '0': "abcdef", '1': "bc", '2': "abdeg", '3': "abcdg", '4': "bcfg",
    '5': "acdfg", '6': "acdefg", '7': "abc", '8': "abcdefg", '9': "abcdfg",
    'G': "acdef", 'L': "def", '-': "g",
}


def hexcolor(s):
    s = s.strip().lstrip('#')
    return tuple(int(s[i:i + 2], 16) for i in (0, 2, 4))


def seg_polys(bw, bh, t=24, gap=5, shear=0.10):
    """Polygons (in body coordinates) for the 7 segments, slanted to the right like the reference boards."""
    def sh(x, y):
        return (x - (y - bh / 2.0) * shear, y)

    def hpoly(x0, x1, yc):
        pts = [(x0, yc), (x0 + t / 2, yc - t / 2), (x1 - t / 2, yc - t / 2), (x1, yc), (x1 - t / 2, yc + t / 2), (x0 + t / 2, yc + t / 2)]
        return [sh(*p) for p in pts]

    def vpoly(xc, y0, y1):
        pts = [(xc, y0), (xc + t / 2, y0 + t / 2), (xc + t / 2, y1 - t / 2), (xc, y1), (xc - t / 2, y1 - t / 2), (xc - t / 2, y0 + t / 2)]
        return [sh(*p) for p in pts]

    xl, xr = t / 2, bw - t / 2
    hx0, hx1 = t / 2 + gap, bw - t / 2 - gap
    ym = bh / 2.0
    top, bot = t / 2, bh - t / 2
    return {
        'a': hpoly(hx0, hx1, top),
        'g': hpoly(hx0, hx1, ym),
        'd': hpoly(hx0, hx1, bot),
        'f': vpoly(xl, top + gap, ym - gap),
        'b': vpoly(xr, top + gap, ym - gap),
        'e': vpoly(xl, ym + gap, bot - gap),
        'c': vpoly(xr, ym + gap, bot - gap),
    }


def glyph_mask(ch, bw=BODY_W, bh=BODY_H):
    """Alpha mask (L image, size = body, supersampled then reduced) for one character."""
    m = Image.new("L", (bw * SS, bh * SS), 0)
    d = ImageDraw.Draw(m)
    if ch in SEGS:
        polys = seg_polys(bw, bh)
        for s in SEGS[ch]:
            d.polygon([(x * SS, y * SS) for x, y in polys[s]], fill=255)
    elif ch in "<>":
        t = 24
        if ch == '<':
            pts = [(bw * 0.80, t), (bw * 0.16, bh / 2.0), (bw * 0.80, bh - t)]
        else:
            pts = [(bw * 0.20, t), (bw * 0.84, bh / 2.0), (bw * 0.20, bh - t)]
        d.line([(x * SS, y * SS) for x, y in pts], fill=255, width=int(t * 1.05 * SS), joint="curve")
        r = t * 1.05 * SS / 2
        for x, y in (pts[0], pts[2]):
            d.ellipse([x * SS - r, y * SS - r, x * SS + r, y * SS + r], fill=255)
    return m.resize((bw, bh), Image.LANCZOS)


def lit_glyph(ch, led):
    """RGBA cell: LED body + soft glow. RGB is the LED colour everywhere so bilinear scaling has no dark fringes."""
    mask = glyph_mask(ch)
    cell_a = Image.new("L", (CELL_W, CELL_H), 0)
    cell_a.paste(mask, (PAD, PAD))
    glow = cell_a.filter(ImageFilter.GaussianBlur(7)).point(lambda v: int(v * 0.55))
    # body: full alpha; glow: soft halo
    a = Image.eval(cell_a, lambda v: v)
    a = Image.composite(a, glow, cell_a.point(lambda v: 255 if v > 0 else 0))
    a = Image.fromarray(__import__("numpy").maximum(__import__("numpy").array(cell_a), __import__("numpy").array(glow)))
    # brighter core on the body
    img = Image.new("RGBA", (CELL_W, CELL_H), led + (0,))
    img.putalpha(a)
    return img


def ghost_glyph_on(plate, x, y, h, led, ch='8', alpha=0.13):
    """Draw a dim, unlit digit onto the plate. (x, y) = body top-left, h = body height."""
    s = h / float(BODY_H)
    bw, bh = int(round(BODY_W * s)), int(round(h))
    m = glyph_mask(ch).resize((bw, bh), Image.LANCZOS).point(lambda v: int(v * alpha))
    layer = Image.new("RGBA", (bw, bh), led + (0,))
    layer.putalpha(m)
    plate.alpha_composite(layer, (int(round(x)), int(round(y))))


def fit_text(draw_img, text, font_path, cap_px, anchor, x, y, color=(240, 240, 240), squeeze=0.85):
    """Draw text whose capital-letter height is cap_px. anchor: 'l' x=left, 'r' x=right, 'm' x=center. y = top of caps."""
    size = int(cap_px * 1.45)
    f = ImageFont.truetype(font_path, size)
    for _ in range(12):  # adjust size until cap height matches
        bb = f.getbbox("H")
        ch = bb[3] - bb[1]
        if abs(ch - cap_px) <= 1:
            break
        size = max(8, int(size * cap_px / float(ch)))
        f = ImageFont.truetype(font_path, size)
    bb = f.getbbox(text)
    tw, th = bb[2] - bb[0], bb[3] - bb[1]
    tmp = Image.new("RGBA", (tw + 8, th + 8), (0, 0, 0, 0))
    ImageDraw.Draw(tmp).text((4 - bb[0], 4 - bb[1]), text, font=f, fill=color + (255,))
    nw = max(1, int(round(tmp.width * squeeze)))
    tmp = tmp.resize((nw, tmp.height), Image.LANCZOS)
    cw = nw - int(8 * squeeze)
    if anchor == 'l':
        px = x
    elif anchor == 'r':
        px = x - cw
    else:
        px = x - cw / 2.0
    draw_img.alpha_composite(tmp, (int(round(px - 4 * squeeze)), int(round(y - 4))))


# ---------------------------------------------------------------- layout (image coordinates, y from the TOP)
BIG = 230        # score / clock digit height
BOT = 236        # bottom row digit height
TOL = 116        # timeout digit height
ARR = 120        # possession arrow height


def cw(h):
    return int(round(BODY_W * h / float(BODY_H)))


def build_layout():
    L = {}
    # score digits
    L['home'] = (BIG, [(72, 196), (232, 196)])
    L['away'] = (BIG, [(1678, 196), (1838, 196)])
    # possession arrows
    L['posh'] = (ARR, [(469, 251)])
    L['posa'] = (ARR, [(1507, 251)])
    # clock: M M : S S
    L['clock'] = (BIG, [(668, 62), (830, 62), (1080, 62), (1242, 62)])
    # timeouts remaining
    L['toh'] = (TOL, [(320, 432)])
    L['toa'] = (TOL, [(1906, 432)])
    # bottom row
    L['down'] = (BOT, [(212, 712)])
    L['togo'] = (BOT, [(562, 712), (728, 712)])
    L['ball'] = (BOT, [(1180, 712), (1346, 712)])
    L['qtr'] = (BOT, [(1722, 712)])
    return L


def draw_plate(font, logo_path, led, squeeze):
    plate = Image.new("RGBA", (W, H), (9, 9, 9, 255))
    d = ImageDraw.Draw(plate)
    # outer frame
    d.rounded_rectangle([10, 10, W - 11, H - 11], radius=26, outline=(58, 58, 58, 255), width=6)
    # clock panel
    d.rounded_rectangle([640, 24, 1408, 330], radius=18, fill=(0, 0, 0, 255), outline=(235, 235, 235, 255), width=8)

    # labels
    white = (240, 240, 240)
    fit_text(plate, "HOME", font, 84, 'l', 68, 34, white, squeeze)
    fit_text(plate, "GUEST", font, 84, 'r', W - 68, 34, white, squeeze)
    fit_text(plate, "T.O.L.", font, 46, 'l', 72, 468, white, squeeze)
    fit_text(plate, "T.O.L.", font, 46, 'r', 1882, 468, white, squeeze)
    fit_text(plate, "DOWN", font, 72, 'm', 283, 600, white, squeeze)
    fit_text(plate, "TO GO", font, 72, 'm', 716, 600, white, squeeze)
    fit_text(plate, "BALL ON", font, 72, 'm', 1334, 600, white, squeeze)
    fit_text(plate, "QTR", font, 72, 'm', 1793, 600, white, squeeze)

    # logo (centre, under the clock)
    if logo_path and os.path.exists(logo_path):
        lg = Image.open(logo_path).convert("RGBA")
        bb = lg.getbbox()
        if bb:
            lg = lg.crop(bb)
        sc = 236.0 / max(lg.size)
        lg = lg.resize((int(lg.width * sc), int(lg.height * sc)), Image.LANCZOS)
        plate.alpha_composite(lg, (W // 2 - lg.width // 2, 352))

    # unlit digits everywhere
    layout = build_layout()
    for name, (h, cells) in layout.items():
        for (x, y) in cells:
            if name in ('posh',):
                ghost_glyph_on(plate, x, y, h, led, '<', 0.13)
            elif name in ('posa',):
                ghost_glyph_on(plate, x, y, h, led, '>', 0.13)
            else:
                ghost_glyph_on(plate, x, y, h, led, '8', 0.13)

    # lit colon dots (always on)
    dot = 34
    cx = 1024
    for cy in (62 + int(BIG * 0.32), 62 + int(BIG * 0.70)):
        g = Image.new("RGBA", (dot * 4, dot * 4), led + (0,))
        a = Image.new("L", (dot * 4, dot * 4), 0)
        ImageDraw.Draw(a).rectangle([dot, dot, dot * 3 - 1, dot * 3 - 1], fill=255)
        a = a.filter(ImageFilter.GaussianBlur(0)).resize((dot * 2, dot * 2), Image.LANCZOS)
        halo = a.filter(ImageFilter.GaussianBlur(6)).point(lambda v: int(v * 0.5))
        import numpy as np
        al = Image.fromarray(np.maximum(np.array(a), np.array(halo)))
        layer = Image.new("RGBA", (dot * 2, dot * 2), led + (0,))
        layer.putalpha(al)
        plate.alpha_composite(layer, (cx - dot, cy - dot))
    return plate


def write_layout(path, led, test=False):
    lay = build_layout()
    lines = []
    A = lines.append
    A("# Scoreboard Live layout. Image coordinates: x from the left, y from the TOP, in pixels of plate.png.")
    A("# The plugin reloads this file, plate.png and glyphs.png within ~2 seconds of saving.")
    A("size %d %d" % (W, H))
    A("plate plate.png")
    A("glyphs glyphs.png")
    A("glyph_order %s" % ORDER)
    A("glyph_cell %d %d" % (CELL_W, CELL_H))
    A("glyph_body %d %d" % (BODY_W, BODY_H))
    A("")
    A("# Which objects get the scoreboard: names containing any of these (separate with |)")
    A("screens PlasmaTron_Video_Screen")
    A("# block = per-renderer property block (same way Jumbotron Dump works). If a screen ignores it, try: apply material")
    A("apply block")
    A("# Mirror the picture on a screen whose text comes out backwards. Substring of the object name; repeat lines as needed.")
    A("# flipx PlasmaTron_Video_Screen_022")
    A("# flipy PlasmaTron_Video_Screen_021")
    A("")
    A("# LED colour override (default = colour baked into glyphs.png)")
    A("# ledcolor FFB000")
    A("# seconds between scorebug reads")
    A("poll 0.2")
    A("")
    A("# Position test: uncomment to show fixed values even without a game running, then comment it out again.")
    A("# test home=21 away=14 clock=7:23 down=1 togo=10 ball=40 qtr=3 toh=3 toa=3 pos=home")
    A("")
    A("# cells <field> <digit height> x,y x,y ...   (x,y = top-left of each digit; cells run left to right)")
    for name in ("clock", "home", "away", "posh", "posa", "toh", "toa", "down", "togo", "ball", "qtr"):
        h, cells = lay[name]
        A("cells %s %d %s" % (name, h, " ".join("%d,%d" % c for c in cells)))
    with open(path, "w") as f:
        f.write("\n".join(lines) + "\n")


def make_sheet(led):
    sheet = Image.new("RGBA", (CELL_W * len(ORDER), CELL_H), led + (0,))
    for i, ch in enumerate(ORDER):
        sheet.alpha_composite(lit_glyph(ch, led), (i * CELL_W, 0))
    return sheet


def preview(plate, sheet, led, vals):
    """Mimics what the plugin does (1:1 scale), for a quick look."""
    img = plate.copy()
    lay = build_layout()

    def put(field, idx, ch):
        if ch == ' ' or ch not in ORDER:
            return
        h, cells = lay[field]
        s = h / float(BODY_H)
        x, y = cells[idx]
        gi = ORDER.index(ch)
        cell = sheet.crop((gi * CELL_W, 0, (gi + 1) * CELL_W, CELL_H))
        cell = cell.resize((int(round(CELL_W * s)), int(round(CELL_H * s))), Image.LANCZOS)
        img.alpha_composite(cell, (int(round(x - PAD * s)), int(round(y - PAD * s))))

    def num(field, v, n):
        t = str(v)[-n:]
        for i, ch in enumerate(t):
            put(field, n - len(t) + i, ch)

    mm, ss = vals['clock'].split(':')
    mm = mm[-2:].rjust(2)
    for i, ch in enumerate(mm):
        put('clock', i, ch)
    put('clock', 2, ss[0])
    put('clock', 3, ss[1])
    num('home', vals['home'], 2)
    num('away', vals['away'], 2)
    num('down', vals['down'], 1)
    if vals['togo'] == 'GL':
        put('togo', 0, 'G'); put('togo', 1, 'L')
    else:
        num('togo', vals['togo'], 2)
    num('ball', vals['ball'], 2)
    num('qtr', vals['qtr'], 1)
    num('toh', vals['toh'], 1)
    num('toa', vals['toa'], 1)
    put('posh', 0, '<') if vals['pos'] == 'home' else put('posa', 0, '>')
    return img


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="ScoreboardLive")
    ap.add_argument("--font", default="/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf")
    ap.add_argument("--logo", default="")
    ap.add_argument("--led", default="FFB000")
    ap.add_argument("--squeeze", type=float, default=0.85, help="horizontal squeeze of label text (1 = none)")
    a = ap.parse_args()

    led = hexcolor(a.led)
    os.makedirs(a.out, exist_ok=True)
    plate = draw_plate(a.font, a.logo, led, a.squeeze)
    sheet = make_sheet(led)
    plate.convert("RGB").save(os.path.join(a.out, "plate.png"))
    sheet.save(os.path.join(a.out, "glyphs.png"))
    write_layout(os.path.join(a.out, "layout.txt"), led)
    pv = preview(plate, sheet, led, dict(clock="7:23", home=21, away=14, down=1, togo=10, ball=40, qtr=3, toh=3, toa=3, pos="home"))
    pv.convert("RGB").save(os.path.join(a.out, "preview.png"))
    print("wrote", a.out)
