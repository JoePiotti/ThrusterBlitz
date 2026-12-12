"""Thruster Blitz - "Atomic Desert" look for the Roswell map.

Theme: a 1947 crash site out of a 1950s B-movie poster. Warm painted desert sand, red
sandstone walls, weathered Army concrete and corrugated steel, a chrome-and-enamel roadside
diner, olive-drab trucks, stencilled crates, and a pearly alien hull that glows.
Blue = the Army airfield side (hangar, water tower), Red = the diner side (diner, radar).

Every texture is made for one kind of face, laid out by Hd2RoswellLook (editor tool):
  metres  - repeats every tile in world metres both ways
  height  - u repeats along the wall in world metres, v follows world height from the ground
  fit     - the whole face shows the whole texture (crates, signs, plates)
  bands   - u repeats along the face in whole tiles, v spans the face (trims, edges)
Outputs <Name>_Albedo / _Normal (and some _Emission) PNGs into ./out.
Run: python gen.py && python build_assets.py
"""
import os
import sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "medieval_look"))
import gen as mv  # noqa: E402  (shared painting helpers)
from gen import C, noise, uv, paint, fill, blur, smooth, normal_from, voronoi, per_cell, blocks, bevel  # noqa: E402

OUT = os.path.join(HERE, "out")
os.makedirs(OUT, exist_ok=True)
mv.OUT = OUT

FONTS = "C:/Windows/Fonts/"
STENCIL = FONTS + "STENCIL.TTF"
IMPACT = FONTS + "impact.ttf"
SCRIPT = FONTS + "MAGNETOB.TTF"
BLOCKY = FONTS + "BRITANIC.TTF"

SAND = C("dcb47c")
SAND_LIGHT = C("eccb94")
SAND_DARK = C("b98d5a")
PEBBLE = C("9c7a58")
SANDSTONE = C("c8774a")
SANDSTONE_LIGHT = C("dc9862")
SANDSTONE_DARK = C("9a5235")
MORTAR = C("a3866a")
CONCRETE = C("b9b6ad")
CONCRETE_DARK = C("8c8a83")
STAIN = C("6e665a")
STEEL = C("a7adb0")
STEEL_DARK = C("6b7175")
RUST = C("9a5a32")
OLIVE = C("5d6638")
OLIVE_DARK = C("3f4626")
CANVAS = C("8b8458")
CREAM = C("f3ead2")
CHROME = C("dfe6ea")
DINER_RED = C("c8282c")
MINT = C("9fd9c4")
PINK = C("f2a7b8")
WOOD = C("b58550")
WOOD_DARK = C("6e4a2a")
STENCIL_INK = C("f2eee0")
BLACK = C("1e1e1e")
HAZARD = C("f2c230")
ALIEN = C("9fc7c8")
ALIEN_DARK = C("587f86")
GLOW = C("6ff7e8")
GOO = C("8dff5a")
TEAM = {"Blue": (C("2f63c9"), C("1d3f8c"), C("8db6ff")), "Red": (C("d2382f"), C("8c1f1c"), C("ff9a80"))}


# ---------------------------------------------------------------- helpers
def save_rgba(name, kind, rgb, alpha):
    a = np.clip(alpha, 0, 1)[..., None]
    img = np.concatenate([np.clip(rgb, 0, 1), a], -1)
    Image.fromarray((img * 255).astype(np.uint8), "RGBA").save(os.path.join(OUT, "%s_%s.png" % (name, kind)))


def surface(name, albedo, height, strength, nsize=None, wrap=True, emission=None, alpha=None):
    if alpha is None:
        mv.save(name, "Albedo", albedo)
    else:
        save_rgba(name, "Albedo", albedo, alpha)
    mv.save(name, "Normal", normal_from(height, strength, wrap), nsize)
    if emission is not None:
        mv.save(name, "Emission", emission)
    print("  ", name)


def text_mask(w, h, word, font, size, cx=0.5, cy=0.5, stroke=0, rotate=0, spacing=0):
    """1 where the text is. cx, cy in u, v (v up)."""
    img = Image.new("L", (w, h), 0)
    d = ImageDraw.Draw(img)
    f = ImageFont.truetype(font, size)
    if spacing:
        widths = [d.textbbox((0, 0), ch, font=f)[2] for ch in word]
        total = sum(widths) + spacing * (len(word) - 1)
        x = cx * w - total / 2
        box = d.textbbox((0, 0), word, font=f, stroke_width=stroke)
        y = (1 - cy) * h - (box[3] + box[1]) / 2
        for ch, wd in zip(word, widths):
            d.text((x, y), ch, font=f, fill=255, stroke_width=stroke, stroke_fill=255)
            x += wd + spacing
    else:
        box = d.textbbox((0, 0), word, font=f, stroke_width=stroke)
        x = cx * w - (box[2] + box[0]) / 2
        y = (1 - cy) * h - (box[3] + box[1]) / 2
        d.text((x, y), word, font=f, fill=255, stroke_width=stroke, stroke_fill=255)
    if rotate:
        img = img.rotate(rotate, resample=Image.BICUBIC, center=(cx * w, (1 - cy) * h))
    return np.asarray(img, dtype=np.float64) / 255.0


def star_mask(u, v, cx, cy, r, aspect=1.0):
    """Five-point star of outer radius r (in v units), point up."""
    x = (u - cx) * aspect
    y = v - cy
    ang = np.arctan2(x, y)
    rad = np.hypot(x, y)
    k = np.pi / 5
    a = np.mod(ang, 2 * k) - k
    inner = r * 0.382
    # distance to the star edge along this angle (straight edges between tips)
    t = np.abs(a) / k
    edge = 1 / ((1 - t) / r + t / inner)
    return rad < edge


def worn(alb, base, amount_map, color):
    return paint(alb, color, amount_map)


def grime(W, H, seed, cells=10):
    return noise(W, H, cells, seed, 4)


def rivets(W, H, xs, ys, r, seed=0):
    """Height bumps at the grid of (xs, ys) pixel coords (wrapped)."""
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float64)
    out = np.zeros((H, W))
    for y in ys:
        for x in xs:
            dx = (xx - x + W / 2) % W - W / 2
            dy = (yy - y + H / 2) % H - H / 2
            d = np.hypot(dx, dy)
            out = np.maximum(out, np.clip(1 - d / r, 0, 1))
    return np.sqrt(out)


# ---------------------------------------------------------------- ground
def sand():
    """Desert floor, tile 6 x 6 m: wind ripples, pebbles, a few dry tufts and darker drifts."""
    W = H = 1024
    u, v = uv(W, H)
    warp = noise(W, H, 6, 101, 3)
    ripple = np.sin((u * 14 + v * 3 + warp * 1.6) * 2 * np.pi)
    ripple = smooth(ripple * 0.5 + 0.5)
    drift = noise(W, H, 5, 102, 4)
    grain = noise(W, H, 90, 103, 2)
    alb = paint(fill(H, W, SAND), SAND_DARK, smooth((drift - 0.45) * 2.2) * 0.6)
    alb = paint(alb, SAND_LIGHT, ripple * 0.28 * (0.5 + drift))
    alb *= (0.94 + 0.1 * grain)[..., None]
    # pebbles
    cell, f1, edge, n = voronoi(W, H, 520, 104, 1.0)
    r = per_cell(cell, n, 105)
    size = 2.5 + 5 * per_cell(cell, n, 106)
    peb = (f1 < size) & (r > 0.55)
    dome = np.clip(1 - f1 / np.maximum(size, 1e-3), 0, 1) * peb
    pcol = paint(fill(H, W, PEBBLE), SANDSTONE_DARK, (per_cell(cell, n, 107) > 0.6) * 0.6)
    pcol = paint(pcol, CONCRETE, (per_cell(cell, n, 108) > 0.85) * 0.5)
    alb = paint(alb, pcol * (0.8 + 0.4 * dome[..., None]), peb * 0.95)
    # pebble shadows (down-right)
    shadow = np.clip(ndimage.shift(peb.astype(float), (3, 3), mode="wrap") - peb, 0, 1)
    alb = paint(alb, SAND_DARK * 0.7, blur(shadow, 1.2) * 0.5)
    # sparse dry tufts
    tuft = np.zeros((H, W))
    rng = np.random.default_rng(109)
    for _ in range(14):
        x0, y0 = rng.uniform(0, W), rng.uniform(0, H)
        for _ in range(22):
            a = rng.uniform(0.2, np.pi - 0.2) + np.pi / 2 * 0  # fan out
            a = rng.uniform(0, 2 * np.pi)
            L = rng.uniform(8, 26)
            for t in np.linspace(0, 1, 30):
                px = int(x0 + np.cos(a) * L * t) % W
                py = int(y0 - np.sin(a) * L * t) % H
                tuft[py, px] = 1
    tuft = blur(tuft, 0.7) > 0.15
    alb = paint(alb, C("8c8a4a"), tuft * 0.85)
    hgt = ripple * 0.35 + dome * 1.2 + grain * 0.1 + tuft * 0.3
    surface("Sand", alb, hgt, 4.0, nsize=(512, 512))


def scorch():
    """Burn where the saucer hit, fit to a 24 x 24 m square over the crater. Fused glassy sand
    in the pit, black rays outward, green specks that glow. Alpha clips the ragged edge."""
    W = H = 1024
    u, v = uv(W, H)
    x, y = (u - 0.5) * 24, (v - 0.5) * 24
    r = np.hypot(x, y)
    ang = np.arctan2(y, x)
    n1 = noise(W, H, 8, 111, 4)
    rays = np.abs(np.sin(ang * 9 + n1 * 3)) ** 3 * np.abs(np.sin(ang * 23 + 1.3)) ** 0.5
    burn = smooth((10.5 - r + (n1 - 0.5) * 4 + rays * 2.5) / 4.5)
    glass = smooth((6.0 - r + (n1 - 0.5) * 2) / 1.5)
    alb = paint(fill(H, W, C("3a2a20")), C("1b1612"), smooth((7 - r) / 3) * 0.8)
    alb = paint(alb, SAND_DARK * 0.8, (1 - burn) * 0.8)
    cell, f1, edge, n = voronoi(W, H, 160, 112, 0.9)
    crack = edge < 2.2
    gl = paint(fill(H, W, C("41534a")), C("6d8a7e"), per_cell(cell, n, 113) * 0.6)
    gl = paint(gl, C("1d241f"), crack * 0.9)
    alb = paint(alb, gl, glass * 0.9)
    specks = (noise(W, H, 160, 114, 2) > 0.86) & (glass > 0.3) & (per_cell(cell, n, 115) > 0.75)
    ooze = (noise(W, H, 40, 116, 3) > 0.86) & (r < 8) & (r > 4.5)
    alb = paint(alb, GOO * 0.8, specks * 0.8 + ooze * 0.7)
    em = GOO * (specks * 0.5 + ooze * 0.25)[..., None]
    alpha = smooth((burn - 0.25) * 6)
    hgt = glass * (1 - crack) * 0.5 + ooze * 0.3 + n1 * 0.2
    surface("Scorch", alb, hgt, 3.0, nsize=(512, 512), emission=em, alpha=alpha)


def skid():
    """The furrow the saucer dug, u along the trench (tile 8 m), v across 7 m of it.
    Grooves gouged along it, scorched, ragged where it meets the sand."""
    W, H = 1024, 896
    u, v = uv(W, H)
    across = (v - 0.5) * 7
    n1 = noise(W, H, 8, 121, 4)
    grooves = np.sin(across * 9 + n1 * 1.5) * 0.5 + 0.5
    grooves = grooves ** 3
    burn = smooth((2.9 - np.abs(across) + (n1 - 0.5) * 1.6) / 0.9)
    alb = paint(fill(H, W, C("6a4c34")), C("2c221b"), smooth((2.0 - np.abs(across)) / 1.2) * 0.85)
    alb = paint(alb, C("1a1512"), grooves * 0.5 * burn)
    streak = noise(W, H, 30, 122, 3)
    alb *= (0.85 + 0.25 * streak)[..., None]
    ooze = (noise(W, H, 50, 123, 3) > 0.88) & (np.abs(across) < 1.2)
    alb = paint(alb, GOO * 0.8, ooze * 0.7)
    em = GOO * (ooze * 0.25)[..., None]
    alpha = smooth((burn - 0.2) * 5)
    hgt = grooves * 0.8 + streak * 0.2 + ooze * 0.2
    surface("Skid", alb, hgt, 4.0, nsize=(512, 448), emission=em, alpha=alpha)


# ---------------------------------------------------------------- walls
def rock_wall():
    """The chest-high edge wall: dry-stacked flat red sandstone, tile 3 m wide x 1.5 m high
    (v from the ground). Stones are long and flat, in rough courses."""
    W, H = 1024, 512
    cell, f1, edge, n = voronoi(W, H, 110, 131, 0.8, aspect=3.2)
    r1 = per_cell(cell, n, 132)
    r2 = per_cell(cell, n, 133)
    pillow = bevel(edge, 2.5, 9)
    grain = noise(W, H, 30, 134, 4)
    strata = np.sin(np.mgrid[0:H, 0:W][0] * 0.7 + noise(W, H, 20, 135, 3) * 6) * 0.5 + 0.5
    alb = SANDSTONE * (0.8 + 0.32 * r1)[..., None]
    alb = paint(alb, SANDSTONE_LIGHT, (r2 > 0.6) * 0.55)
    alb = paint(alb, SANDSTONE_DARK, (r2 < 0.2) * 0.55)
    alb *= (0.9 + 0.12 * strata * grain)[..., None]
    alb *= (0.7 + 0.3 * pillow)[..., None]
    alb = paint(alb, C("4a3025"), (edge < 2.5) * 0.95)
    hgt = pillow * 0.9 + grain * 0.15
    surface("RockWall", alb, hgt, 6.0, nsize=(512, 256))


def wall_cap():
    """Flat sandstone capstones for the wall tops, tile 3 x 3 m."""
    W = H = 512
    cell, f1, edge, n = voronoi(W, H, 14, 141, 0.7)
    r1 = per_cell(cell, n, 142)
    grain = noise(W, H, 20, 143, 4)
    pillow = bevel(edge, 2, 10)
    alb = SANDSTONE_LIGHT * (0.85 + 0.2 * r1)[..., None]
    alb *= (0.88 + 0.14 * grain)[..., None] * (0.8 + 0.2 * pillow)[..., None]
    alb = paint(alb, MORTAR * 0.8, (edge < 2.5) * 0.9)
    surface("WallCap", alb, pillow * 0.6 + grain * 0.1, 4.0, nsize=(256, 256))


def concrete(name="Concrete", lines=True, seed=150):
    """Weathered Army concrete, tile 4 m x 4 m, v from the ground: board-form lines every
    0.25 m, tie holes, rain streaks and a dirty splash band along the bottom."""
    W = H = 1024
    u, v = uv(W, H)
    grain = noise(W, H, 40, seed, 4)
    blot = noise(W, H, 6, seed + 1, 4)
    alb = paint(fill(H, W, CONCRETE), CONCRETE_DARK, smooth((blot - 0.4) * 2) * 0.5)
    alb *= (0.92 + 0.12 * grain)[..., None]
    hgt = grain * 0.15
    if lines:
        board = np.abs(((v * 16) % 1) - 0.5) > 0.47
        alb = paint(alb, CONCRETE_DARK, board * 0.35)
        hgt -= board * 0.15
        holes = rivets(W, H, [W * (i + 0.5) / 4 for i in range(4)], [H * (j + 0.5) / 4 for j in range(4)], 5)
        alb = paint(alb, STAIN * 0.7, (holes > 0) * 0.8)
        hgt -= holes * 0.4
    xs = noise(W, 4, 40, seed + 2, 3)[0]
    streak = (xs[None, :] > 0.62) * smooth(v * 1.3 - 0.1) * noise(W, H, 50, seed + 3, 2)
    alb = paint(alb, STAIN, np.clip(streak, 0, 1) * 0.35)
    splash = smooth((0.1 - v) / 0.1) * (0.5 + 0.5 * noise(W, H, 30, seed + 4, 3))
    alb = paint(alb, SAND_DARK * 0.8, splash * 0.55)
    chips = (noise(W, H, 80, seed + 5, 2) > 0.85)
    alb = paint(alb, CONCRETE * 1.08, chips * 0.4)
    hgt -= chips * 0.1
    surface(name, alb, hgt, 3.0, nsize=(512, 512))


def slab():
    """Interior floor slab, tile 4 x 4 m: smooth concrete with saw cuts and oil stains."""
    W = H = 1024
    u, v = uv(W, H)
    grain = noise(W, H, 40, 160, 4)
    blot = noise(W, H, 7, 161, 4)
    alb = paint(fill(H, W, C("a9a69e")), C("85827a"), smooth((blot - 0.45) * 2) * 0.5)
    alb *= (0.94 + 0.08 * grain)[..., None]
    cut = (np.abs(((u * 2) % 1) - 0.5) > 0.497) | (np.abs(((v * 2) % 1) - 0.5) > 0.497)
    alb = paint(alb, C("5f5c56"), cut * 0.8)
    oil = smooth((noise(W, H, 9, 162, 4) - 0.68) * 6)
    alb = paint(alb, C("3d3a36"), oil * 0.45)
    surface("Slab", alb, grain * 0.1 - cut * 0.4, 3.0, nsize=(512, 512))


def hangar_floor():
    """Hangar slab, tile 8 x 8 m: concrete, a yellow taxi line and tie-down rings."""
    W = H = 1024
    u, v = uv(W, H)
    grain = noise(W, H, 40, 165, 4)
    blot = noise(W, H, 7, 166, 4)
    alb = paint(fill(H, W, C("a3a097")), C("7f7c74"), smooth((blot - 0.45) * 2) * 0.5)
    alb *= (0.94 + 0.08 * grain)[..., None]
    cut = (np.abs(((u * 2) % 1) - 0.5) > 0.4985) | (np.abs(((v * 2) % 1) - 0.5) > 0.4985)
    alb = paint(alb, C("5f5c56"), cut * 0.8)
    wear = noise(W, H, 40, 167, 3)
    line = (np.abs(u - 0.5) < 0.012) * (wear > 0.3)
    alb = paint(alb, HAZARD, line * 0.9)
    ring = rivets(W, H, [W * 0.25, W * 0.75], [H * 0.25, H * 0.75], 9)
    ringm = (ring > 0.2) & (ring < 0.75)
    alb = paint(alb, C("4a4744"), ringm * 0.9)
    oil = smooth((noise(W, H, 9, 168, 4) - 0.7) * 6)
    alb = paint(alb, C("3a3733"), oil * 0.5)
    surface("HangarFloor", alb, grain * 0.1 - cut * 0.4 + ringm * 0.3, 3.0, nsize=(512, 512))


def tar_roof():
    """Flat roof, tile 3 x 3 m: tar and gravel, a few patches."""
    W = H = 512
    grain = noise(W, H, 120, 170, 2)
    blot = noise(W, H, 6, 171, 4)
    alb = paint(fill(H, W, C("5b5853")), C("3c3a37"), smooth((blot - 0.5) * 3) * 0.6)
    gravel = grain > 0.6
    alb = paint(alb, C("8d867a"), gravel * 0.6)
    surface("TarRoof", alb, grain * 0.5, 3.0, nsize=(256, 256))


def band(team):
    """Team trim and roof edges, u 2 m per tile, v spans the face: team paint with a white
    pinstripe and a row of stars, chipped to steel along the edges."""
    W, H = 512, 128
    col, dark, light = TEAM[team]
    u, v = uv(W, H)
    alb = fill(H, W, col)
    alb = paint(alb, dark, ((v < 0.12) | (v > 0.88)) * 0.8)
    pin = (np.abs(v - 0.22) < 0.025) | (np.abs(v - 0.78) < 0.025)
    alb = paint(alb, STENCIL_INK, pin * 0.95)
    stars = np.zeros((H, W), bool)
    for k in range(4):
        stars |= star_mask(u, v, (k + 0.5) / 4, 0.5, 0.17, aspect=W / H)
    alb = paint(alb, STENCIL_INK, stars * 0.95)
    chip = (noise(W, H, 50, 181, 3) > 0.78) & ((v < 0.1) | (v > 0.9))
    alb = paint(alb, STEEL, chip * 0.9)
    grain = noise(W, H, 30, 182, 3)
    alb *= (0.93 + 0.1 * grain)[..., None]
    surface("Band" + team, alb, grain * 0.1 + stars * 0.1, 2.0, nsize=(256, 64))


def hazard_edge():
    """Edges of catwalks and decks, u 1 m per tile, v spans: yellow and black stripes."""
    W, H = 256, 64
    u, v = uv(W, H)
    s = ((u * 4 + v * 1.0) % 1) < 0.5
    alb = paint(fill(H, W, HAZARD), BLACK, s * 0.95)
    wear = (noise(W, H, 30, 191, 3) > 0.7)
    alb = paint(alb, STEEL_DARK, wear * 0.7)
    surface("Hazard", alb, noise(W, H, 20, 192, 2) * 0.2, 2.0, nsize=(128, 32))


# ---------------------------------------------------------------- metal
def corrugated(name="Corrugated", paint_lower=None, seed=200):
    """Hangar sheeting, tile 3.6 m wide x 3.6 m high, v from the ground: galvanised steel,
    vertical ribs every 7.5 cm, sheet laps every 0.9 m with rivet rows, rust runs."""
    W = H = 1024
    u, v = uv(W, H)
    ribs = np.sin(u * 48 * 2 * np.pi) * 0.5 + 0.5
    sheet = np.floor(u * 4).astype(int)
    lap = np.abs(((u * 4) % 1)) < 0.012
    tone = per_cell(sheet + 0, 4, seed)
    alb = STEEL * (0.88 + 0.16 * tone)[..., None]
    alb *= (0.85 + 0.2 * ribs)[..., None]
    galv = noise(W, H, 30, seed + 1, 3)
    alb = paint(alb, STEEL_DARK, smooth((galv - 0.55) * 4) * 0.25)
    rr = rivets(W, H, [W * (i / 4) for i in range(4)], [H * (j + 0.5) / 6 for j in range(6)], 4)
    alb = paint(alb, STEEL_DARK, lap * 0.6 + (rr > 0) * 0.3)
    run = (noise(W, 4, 60, seed + 2, 3)[0][None, :] > 0.7) * smooth(1 - v * 1.5) * noise(W, H, 40, seed + 3, 2)
    run = run + (rr > 0) * 0  # rust from rivets
    alb = paint(alb, RUST, np.clip(run, 0, 1) * 0.55)
    if paint_lower is not None:
        low = v < 0.42
        alb = paint(alb, paint_lower * (0.9 + 0.1 * ribs)[..., None], low * 0.95)
        line = np.abs(v - 0.42) < 0.004
        alb = paint(alb, C("3a3a32"), line * 0.8)
    hgt = ribs * 0.9 + rr * 0.6 - lap * 0.3
    surface(name, alb, hgt, 5.0, nsize=(512, 512))


def diamond_plate():
    """Catwalk, deck and ramp tops, tile 1.2 x 1.2 m: steel tread plate, scuffed."""
    W = H = 512
    u, v = uv(W, H)
    n = 16
    gu, gv = (u * n) % 1, (v * n) % 1
    row = np.floor(v * n).astype(int) % 2
    a = (gu - 0.5) * 0.9 + (gv - 0.5) * 0.6
    b = (gu - 0.5) * 0.9 - (gv - 0.5) * 0.6
    lug = np.where(row == 0, np.abs(a) < 0.12, np.abs(b) < 0.12) * (np.abs(gu - 0.5) < 0.36) * (np.abs(gv - 0.5) < 0.36)
    lug = blur(lug.astype(float), 0.8)
    scuff = noise(W, H, 12, 211, 4)
    alb = STEEL * (0.8 + 0.25 * scuff)[..., None]
    alb *= (0.85 + 0.3 * lug)[..., None]
    rust = smooth((noise(W, H, 8, 212, 4) - 0.65) * 5)
    alb = paint(alb, RUST, rust * 0.4)
    surface("DiamondPlate", alb, lug * 1.0 + scuff * 0.1, 5.0, nsize=(256, 256))


def steel(name="Steel", base=STEEL, bands=None, seed=220):
    """Painted structural steel for tower legs, sign backs and caps, tile 2 x 2 m: rivet
    lines and chipped paint. bands: (colour, colour) alternating every metre of height."""
    W = H = 512
    u, v = uv(W, H)
    alb = fill(H, W, base)
    if bands is not None:
        alb = paint(alb, bands[1], (np.floor(v * 2) % 2 == 1) * 1.0)
    grain = noise(W, H, 30, seed, 4)
    alb *= (0.9 + 0.15 * grain)[..., None]
    rr = rivets(W, H, [W * 0.08, W * 0.92], [H * (j + 0.5) / 8 for j in range(8)], 4)
    chip = smooth((noise(W, H, 40, seed + 1, 3) - 0.75) * 6)
    alb = paint(alb, STEEL_DARK, chip * 0.7 + (rr > 0) * 0.2)
    run = smooth((noise(W, H, 10, seed + 2, 4) - 0.7) * 5)
    alb = paint(alb, RUST, run * 0.4)
    surface(name, alb, grain * 0.1 + rr * 0.6, 3.0, nsize=(256, 256))


def tank(team):
    """Water tank wrap, u once round, v the 2.6 m height: team paint, ROSWELL in white,
    with a little saucer either side."""
    W, H = 2048, 512
    col, dark, light = TEAM[team]
    u, v = uv(W, H)
    alb = fill(H, W, col)
    alb = paint(alb, dark, ((v < 0.08) | (v > 0.92)) * 0.9)
    seams = np.abs(((u * 12) % 1) - 0.5) > 0.493
    alb = paint(alb, dark, seams * 0.5)
    word = np.zeros((H, W))
    for c in (0.25, 0.75):
        word = np.maximum(word, text_mask(W, H, "ROSWELL", BLOCKY, 150, cx=c, cy=0.5, spacing=10))
    alb = paint(alb, STENCIL_INK, word * 0.97)
    for c in (0.0, 0.5, 1.0):
        x = (u - c) * (W / H)
        y = v - 0.5
        dome = (x / 0.11) ** 2 + ((y - 0.03) / 0.09) ** 2 < 1
        disc = (x / 0.24) ** 2 + (y / 0.05) ** 2 < 1
        alb = paint(alb, STENCIL_INK, (dome | disc) * 0.95)
    drip = (noise(W, 4, 120, 231, 3)[0][None, :] > 0.75) * smooth(v * 1.2 - 0.2) * noise(W, H, 40, 232, 2)
    alb = paint(alb, RUST, np.clip(drip, 0, 1) * 0.35)
    grain = noise(W, H, 30, 233, 3)
    alb *= (0.94 + 0.08 * grain)[..., None]
    surface("Tank" + team, alb, grain * 0.1 - seams * 0.3 + word * 0.05, 2.0, nsize=(1024, 256))


def dish():
    """Radar dish face, fit to the disc: white panels in rings and spokes, a dark feed."""
    W = H = 512
    u, v = uv(W, H)
    x, y = (u - 0.5) * 2, (v - 0.5) * 2
    r = np.hypot(x, y)
    a = np.arctan2(y, x)
    alb = fill(H, W, C("eef0ee"))
    spokes = np.abs(((a / (2 * np.pi) * 16) % 1) - 0.5) > 0.47
    rings = np.abs(((r * 4) % 1) - 0.5) > 0.45
    alb = paint(alb, C("a6aaa8"), (spokes | rings) * 0.7)
    alb = paint(alb, BLACK, (r < 0.12) * 1.0)
    grain = noise(W, H, 20, 241, 3)
    alb *= (0.92 + 0.1 * grain)[..., None]
    surface("Dish", alb, (spokes | rings) * -0.3 + grain * 0.1, 2.0, nsize=(256, 256))


# ---------------------------------------------------------------- the diner
def diner_out():
    """Diner walls outside, u 2.4 m per tile, v the whole 7.2 m height from the ground:
    fluted stainless skirt, red enamel band, cream enamel panels with chrome seams, a red
    belt between storeys, and a chrome cap."""
    W, H = 512, 1536
    u, v = uv(W, H)
    hm = v * 7.2
    alb = fill(H, W, CREAM)
    panel = np.abs(((u * 2) % 1) - 0.5) > 0.49
    alb = paint(alb, CHROME * 0.85, panel * 0.9)
    skirt = hm < 0.9
    flute = np.sin(hm * 60) * 0.5 + 0.5
    alb = paint(alb, CHROME * (0.75 + 0.3 * flute)[..., None], skirt * 1.0)
    red1 = (hm > 0.9) & (hm < 1.25)
    red2 = (hm > 4.0) & (hm < 4.45)
    alb = paint(alb, DINER_RED, (red1 | red2) * 1.0)
    trim = (np.abs(hm - 0.9) < 0.03) | (np.abs(hm - 1.25) < 0.03) | (np.abs(hm - 4.0) < 0.03) | (np.abs(hm - 4.45) < 0.03)
    cap = hm > 6.85
    alb = paint(alb, CHROME, (trim | cap) * 1.0)
    grain = noise(W, H, 20, 251, 3)
    dirt = smooth((1.4 - hm) / 1.4) * noise(W, H, 30, 252, 3)
    alb *= (0.95 + 0.06 * grain)[..., None]
    alb = paint(alb, SAND_DARK, dirt * 0.35 * (~skirt))
    hgt = skirt * flute * 0.6 + (red1 | red2) * 0.2 + trim * 0.5 - panel * 0.2 + cap * 0.3
    surface("DinerOut", alb, hgt, 4.0, nsize=(256, 768))


def diner_in():
    """Diner walls inside, u 1.2 m per tile, v the 7.2 m height: black-and-white checker
    wainscot to 1.1 m under a chrome rail, mint wallpaper with atomic starbursts above."""
    W, H = 512, 3072
    u, v = uv(W, H)
    hm = v * 7.2
    alb = fill(H, W, MINT)
    # starbursts and boomerangs on the wallpaper
    rng = np.random.default_rng(261)
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float64)
    pat = np.zeros((H, W))
    for _ in range(60):
        cx, cy = rng.uniform(0, W), rng.uniform(0, H * 0.84)
        rad = rng.uniform(14, 26)
        dx = (xx - cx + W / 2) % W - W / 2
        dy = yy - cy
        a = np.arctan2(dy, dx)
        d = np.hypot(dx, dy)
        burst = (d < rad) & (np.abs(np.sin(a * 4)) > 0.92)
        pat = np.maximum(pat, burst)
        pat = np.maximum(pat, (np.abs(d - rad * 0.25) < 2.5))
    alb = paint(alb, PINK, pat * 0.9)
    check = ((np.floor(u * 4) + np.floor(hm / 0.3)) % 2) == 0
    wains = hm < 1.1
    alb = paint(alb, np.where(check[..., None], C("f4f1ea"), BLACK), wains * 1.0)
    rail = np.abs(hm - 1.12) < 0.05
    alb = paint(alb, CHROME, rail * 1.0)
    upper = hm > 4.0
    alb = paint(alb, CREAM, upper * 0.9)
    belt = np.abs(hm - 4.0) < 0.06
    alb = paint(alb, DINER_RED, belt * 1.0)
    surface("DinerIn", alb, rail * 0.5 + wains * 0.1 + belt * 0.3, 3.0, nsize=(256, 1536))


def ceiling():
    """Diner ceiling, tile 1.2 x 1.2 m: cream acoustic tiles in a chrome grid."""
    W = H = 256
    u, v = uv(W, H)
    pores = noise(W, H, 60, 275, 2) > 0.7
    alb = paint(fill(H, W, C("f1ead6")), C("cfc6ae"), pores * 0.5)
    grid = (np.abs(((u * 2) % 1) - 0.5) > 0.48) | (np.abs(((v * 2) % 1) - 0.5) > 0.48)
    alb = paint(alb, CHROME * 0.85, grid * 1.0)
    surface("Ceiling", alb, grid * 0.3 + pores * -0.05, 2.0, nsize=(128, 128))


def checker():
    """Diner floor, tile 1.2 x 1.2 m: 30 cm black and white tiles, scuffed."""
    W = H = 512
    u, v = uv(W, H)
    check = ((np.floor(u * 4) + np.floor(v * 4)) % 2) == 0
    alb = np.where(check[..., None], C("efece4"), C("242322"))
    grout = (np.abs(((u * 4) % 1) - 0.5) > 0.485) | (np.abs(((v * 4) % 1) - 0.5) > 0.485)
    alb = paint(alb, C("8a8680"), grout * 0.8)
    scuff = noise(W, H, 16, 271, 4)
    alb *= (0.9 + 0.12 * scuff)[..., None]
    surface("Checker", alb, grout * -0.3 + scuff * 0.05, 3.0, nsize=(256, 256))


def formica():
    """Counter top, tile 1.2 m: turquoise laminate with boomerangs, a chrome edge."""
    W = H = 512
    u, v = uv(W, H)
    alb = fill(H, W, C("63c3c0"))
    rng = np.random.default_rng(281)
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float64)
    for _ in range(40):
        cx, cy, a0 = rng.uniform(0, W), rng.uniform(0, H), rng.uniform(0, np.pi)
        dx = (xx - cx + W / 2) % W - W / 2
        dy = (yy - cy + H / 2) % H - H / 2
        a = np.arctan2(dy, dx) - a0
        d = np.hypot(dx, dy)
        boom = (np.abs(d - 18) < 4) & (np.cos(a) > 0.2)
        col = [C("f2f0e6"), C("1f3a44"), C("f2a7b8")][rng.integers(0, 3)]
        alb = paint(alb, col, boom * 0.95)
    surface("Formica", alb, noise(W, H, 20, 282, 2) * 0.05, 1.0, nsize=(128, 128))


# ---------------------------------------------------------------- wood, canvas, bags
def crate():
    """Army crates, 2 x 2 faces per texture, each 1.2 m: plank fill in a darker frame,
    stencilled lettering, and lids."""
    W = H = 1024
    u, v = uv(W, H)
    alb = np.zeros((H, W, 3))
    hgt = np.zeros((H, W))
    words = [("TOP SECRET", 72), ("U.S. ARMY", 80), ("FRAGILE", 90), ("509TH", 100)]
    for k in range(4):
        iu, iv = k % 2, k // 2
        m = (np.floor(u * 2) == iu) & (np.floor(v * 2) == iv)
        lu, lv = (u * 2) % 1, (v * 2) % 1
        plank = np.floor(lv * 5)
        tone = per_cell(plank.astype(int) + k * 5, 20, 291)
        grain = noise(W, H, 40, 292 + k, 4)
        wood = WOOD * (0.8 + 0.2 * tone)[..., None] * (0.85 + 0.2 * grain)[..., None]
        gap = np.abs(((lv * 5) % 1) - 0.5) > 0.47
        frame = (lu < 0.09) | (lu > 0.91) | (lv < 0.09) | (lv > 0.91)
        diag = np.abs(lu - lv) < 0.05 if k % 2 == 0 else np.abs(lu - (1 - lv)) < 0.05
        brace = frame | (diag & ~frame)
        col = paint(wood, WOOD_DARK, gap * 0.8)
        col = paint(col, WOOD * 0.72, brace * 1.0)
        nails = rivets(W // 2, H // 2, [W / 2 * 0.045, W / 2 * 0.955], [H / 2 * 0.045, H / 2 * 0.955], 4)
        nails = np.tile(nails, (2, 2))
        col = paint(col, STEEL_DARK, (nails > 0) * 0.9)
        word, size = words[k]
        tm = text_mask(W, H, word, STENCIL, size, cx=(iu + 0.5) / 2, cy=(iv + 0.5) / 2)
        wear = noise(W, H, 60, 296, 2) > 0.3
        col = paint(col, BLACK if k != 0 else DINER_RED * 0.9, tm * wear * 0.88)
        alb[m] = col[m]
        hgt[m] = (brace * 0.4 - gap * 0.4 + grain * 0.1 + nails * 0.3)[m]
    surface("Crate", alb, hgt, 4.0, nsize=(512, 512))


def planks():
    """Work bench top and tower cover boards, tile 2 x 2 m: weathered planks."""
    W = H = 512
    u, v = uv(W, H)
    plank = np.floor(v * 8)
    shift = per_cell(plank.astype(int), 8, 301)
    seg = np.floor(u * 2 + shift)
    tone = per_cell((plank * 3 + seg).astype(int) % 48, 48, 302)
    grain = noise(W, H, 50, 303, 3)
    alb = WOOD * (0.78 + 0.25 * tone)[..., None] * (0.88 + 0.18 * grain)[..., None]
    gap = (np.abs(((v * 8) % 1) - 0.5) > 0.46) | (np.abs(((u * 2 + shift) % 1) - 0.5) > 0.495)
    alb = paint(alb, WOOD_DARK * 0.7, gap * 0.9)
    surface("Planks", alb, grain * 0.2 - gap * 0.5, 3.0, nsize=(256, 256))


def canvas():
    """Truck tarp and seats, tile 2 x 2 m: olive canvas weave, stitched seams, wrinkles."""
    W = H = 512
    u, v = uv(W, H)
    weave = (np.sin(u * 2 * np.pi * 180) * np.sin(v * 2 * np.pi * 180)) * 0.5 + 0.5
    wrinkle = noise(W, H, 8, 311, 4)
    alb = CANVAS * (0.82 + 0.25 * wrinkle)[..., None] * (0.95 + 0.06 * weave)[..., None]
    seam = np.abs(((u * 2) % 1) - 0.5) > 0.49
    stitch = seam | ((np.abs(((u * 2) % 1) - 0.5) > 0.47) & (np.floor(v * 60) % 2 == 0))
    alb = paint(alb, OLIVE_DARK, stitch * 0.6)
    dust = smooth((noise(W, H, 6, 312, 4) - 0.55) * 4)
    alb = paint(alb, SAND, dust * 0.3)
    surface("Canvas", alb, wrinkle * 0.6 + weave * 0.05 - seam * 0.3, 3.0, nsize=(256, 256))


def sandbags():
    """Sandbag walls, tile 1.0 m wide x 0.72 m high (four courses), v from the ground:
    burlap bags, staggered, tied ends, sagging."""
    W, H = 512, 368
    u, v = uv(W, H)
    rows = 4
    row = np.floor(v * rows)
    shift = (row % 2) * 0.25
    lu = (u * 2 + shift) % 1
    lv = (v * rows) % 1
    bag = np.clip(1 - ((lu - 0.5) / 0.5) ** 4 - ((lv - 0.5) / 0.5) ** 2 * 0.9, 0, 1)
    pillow = np.sqrt(bag)
    weave = (np.sin(u * 2 * np.pi * 200) * np.sin(v * 2 * np.pi * 150)) * 0.5 + 0.5
    tone = per_cell(((row * 7 + np.floor(u * 2 + shift)) % 40).astype(int), 40, 321)
    alb = C("a8915f") * (0.8 + 0.25 * tone)[..., None] * (0.9 + 0.08 * weave)[..., None]
    alb *= (0.55 + 0.45 * pillow)[..., None]
    tie = (np.abs(lu - 0.06) < 0.02) | (np.abs(lu - 0.94) < 0.02)
    alb = paint(alb, C("5e4c30"), tie * (pillow > 0.3) * 0.7)
    surface("Sandbags", alb, pillow * 1.0 + weave * 0.04, 5.0, nsize=(256, 184))


# ---------------------------------------------------------------- vehicles
def army():
    """Olive drab paint for the trucks, jeep and half-track, tile 2 x 2 m: panel seams,
    rivets, chipped edges and desert dust low down."""
    W = H = 512
    u, v = uv(W, H)
    grain = noise(W, H, 30, 331, 4)
    alb = OLIVE * (0.88 + 0.18 * grain)[..., None]
    seam = (np.abs(((u * 2) % 1) - 0.5) > 0.493) | (np.abs(((v * 2) % 1) - 0.5) > 0.493)
    alb = paint(alb, OLIVE_DARK, seam * 0.7)
    rr = rivets(W, H, [W * (i + 0.5) / 8 for i in range(8)], [H * 0.04, H * 0.54], 3)
    alb = paint(alb, OLIVE * 1.15, (rr > 0) * 0.5)
    chip = smooth((noise(W, H, 40, 332, 3) - 0.78) * 6)
    alb = paint(alb, STEEL_DARK, chip * 0.6)
    dust = smooth((noise(W, H, 6, 333, 4) - 0.5) * 3)
    alb = paint(alb, SAND, dust * 0.25)
    surface("Army", alb, grain * 0.1 - seam * 0.3 + rr * 0.5, 3.0, nsize=(256, 256))


def army_star():
    """A white Army star in a ring, for the decals on the vehicles: alpha cuts round it."""
    W = H = 512
    u, v = uv(W, H)
    r = np.hypot(u - 0.5, v - 0.5)
    ring = np.abs(r - 0.42) < 0.045
    star = star_mask(u, v, 0.5, 0.5, 0.38)
    wear = noise(W, H, 60, 342, 2)
    alb = fill(H, W, STENCIL_INK) * (0.9 + 0.1 * wear)[..., None]
    alpha = (ring | star) * (wear > 0.22)
    surface("ArmyStar", alb, (ring | star) * 0.05, 2.0, nsize=(256, 256), alpha=alpha)


def grille():
    """Vehicle fronts, fit: a slotted grille between two round headlights, bumper below."""
    W, H = 512, 256
    u, v = uv(W, H)
    alb = fill(H, W, OLIVE)
    slots = (np.abs(u - 0.5) < 0.22) & (v > 0.3) & (v < 0.85) & (((u * 22) % 1) < 0.55)
    alb = paint(alb, BLACK, slots * 0.9)
    hgt = slots * -0.5
    for cx in (0.13, 0.87):
        d = np.hypot((u - cx) * 2, v - 0.6)
        lamp = d < 0.18
        alb = paint(alb, C("f6f0c8"), lamp * 1.0)
        alb = paint(alb, CHROME * 0.7, (np.abs(d - 0.18) < 0.025) * 1.0)
        hgt += lamp * 0.4
    bumper = v < 0.2
    alb = paint(alb, OLIVE_DARK, bumper * 1.0)
    surface("Grille", alb, hgt + bumper * 0.3, 3.0, nsize=(256, 128))


def windshield():
    """Windscreen, fit: two panes in an olive frame."""
    W, H = 512, 256
    u, v = uv(W, H)
    pane = ((np.abs(u - 0.26) < 0.2) | (np.abs(u - 0.74) < 0.2)) & (np.abs(v - 0.5) < 0.32)
    glass = paint(fill(H, W, C("8fb6c4")), C("dff2f6"), smooth(((u + v * 0.6) % 0.5 - 0.3) * 8) * 0.5)
    alb = paint(fill(H, W, OLIVE), glass, pane * 1.0)
    surface("Windshield", alb, pane * -0.3, 2.0, nsize=(256, 128))


def tread():
    """Half-track tracks, tile 1 m: rubber blocks with steel guides."""
    W, H = 256, 256
    u, v = uv(W, H)
    blocks_ = (((v * 8) % 1) < 0.62)
    guide = np.abs(u - 0.5) < 0.06
    alb = paint(fill(H, W, C("2a2a2a")), C("3d3d3d"), blocks_ * 0.8)
    alb = paint(alb, STEEL_DARK, guide * blocks_ * 0.9)
    surface("Tread", alb, blocks_ * 0.8 + guide * 0.3, 4.0, nsize=(128, 128))


def tire():
    """Tyre band round a wheel, u once round (16 lugs), v across the width."""
    W, H = 1024, 128
    u, v = uv(W, H)
    lug = (np.abs(((u * 16 + np.abs(v - 0.5) * 1.2) % 1) - 0.5) < 0.28) & (np.abs(v - 0.5) < 0.45)
    alb = paint(fill(H, W, C("232323")), C("383838"), lug * 0.9)
    surface("Tire", alb, lug * 1.0, 4.0, nsize=(512, 64))


def hub():
    """Wheel face, fit to the disc: black sidewall, olive steel rim, hub and five lugs."""
    W = H = 256
    u, v = uv(W, H)
    x, y = (u - 0.5) * 2, (v - 0.5) * 2
    r = np.hypot(x, y)
    a = np.arctan2(y, x)
    alb = fill(H, W, C("262626"))
    rim = r < 0.62
    alb = paint(alb, OLIVE, rim * 1.0)
    alb = paint(alb, OLIVE_DARK, (np.abs(r - 0.62) < 0.03) | (np.abs(r - 0.4) < 0.02))
    hubm = r < 0.2
    alb = paint(alb, STEEL, hubm * 1.0)
    lugs = np.zeros_like(r, bool)
    for k in range(5):
        lugs |= np.hypot(x - 0.3 * np.cos(k * 2 * np.pi / 5), y - 0.3 * np.sin(k * 2 * np.pi / 5)) < 0.045
    alb = paint(alb, STEEL, lugs * 1.0)
    text = (np.abs(r - 0.8) < 0.04) & (np.abs(np.sin(a * 24)) > 0.6)
    alb = paint(alb, C("3c3c3c"), text * 1.0)
    surface("Hub", alb, rim * 0.3 + hubm * 0.3 + lugs * 0.3 - (r > 0.95) * 0.2, 3.0, nsize=(128, 128), wrap=False)


# ---------------------------------------------------------------- the saucer
def alien_hull():
    """Saucer hull, u 1/8 of the way round per tile, v 2 m along the hull: pearly alloy in
    curved plates, rivet seams, and a glowing seam line."""
    W = H = 1024
    u, v = uv(W, H)
    pearl = noise(W, H, 6, 351, 4)
    alb = ALIEN * (0.95 + 0.12 * pearl)[..., None]
    alb = paint(alb, C("c7b8e0"), smooth((pearl - 0.6) * 4) * 0.35)  # a violet sheen
    plates_u = np.abs(((u * 4) % 1) - 0.5) > 0.49
    plates_v = np.abs(((v * 2) % 1) - 0.5) > 0.49
    seam = plates_u | plates_v
    alb = paint(alb, ALIEN_DARK, seam * 0.8)
    rr = rivets(W, H, [W * (i + 0.5) / 32 for i in range(32)], [H * 0.27, H * 0.77], 3)
    alb = paint(alb, ALIEN_DARK, (rr > 0) * 0.5)
    glowline = np.abs(v - 0.5) < 0.012
    alb = paint(alb, GLOW, glowline * 1.0)
    em = GLOW * (glowline * 1.0)[..., None] + GLOW * (blur(glowline.astype(float), 3) * 0.4)[..., None]
    scorch_ = smooth((noise(W, H, 5, 352, 4) - 0.72) * 4)
    alb = paint(alb, C("4a4848"), scorch_ * 0.3)
    surface("AlienHull", alb, pearl * 0.15 - seam * 0.4 + rr * 0.5, 4.0, nsize=(512, 512), emission=em)


def alien_rim():
    """The saucer's wide rim band, u 1/16 of the way round per tile, v across the band:
    portholes that glow, between chrome-ish strips."""
    W, H = 512, 256
    u, v = uv(W, H)
    alb = fill(H, W, ALIEN * 1.05)
    strips = (np.abs(v - 0.15) < 0.04) | (np.abs(v - 0.85) < 0.04)
    alb = paint(alb, CHROME, strips * 0.9)
    d = np.hypot((u - 0.5) * 2, v - 0.5)
    port = d < 0.24
    ring = np.abs(d - 0.24) < 0.035
    alb = paint(alb, GLOW, port * 1.0)
    alb = paint(alb, ALIEN_DARK, ring * 1.0)
    em = GLOW * (port * 1.0 + blur(port.astype(float), 6) * 0.5)[..., None]
    surface("AlienRim", alb, strips * 0.3 + ring * 0.5 - port * 0.2, 4.0, nsize=(256, 128), emission=em)


def alien_inside():
    """Inside the saucer, u 1/8 round per tile, v 2 m: dark ribs and glowing conduits."""
    W = H = 512
    u, v = uv(W, H)
    alb = fill(H, W, C("2b3b45"))
    rib = np.abs(((u * 2) % 1) - 0.5) < 0.08
    alb = paint(alb, C("48606b"), rib * 1.0)
    pipe = (np.abs(v - 0.35) < 0.02) | (np.abs(v - 0.65) < 0.015)
    glyph = (noise(W, H, 40, 361, 2) > 0.82) & (np.abs(v - 0.5) < 0.08) & ~rib
    alb = paint(alb, GLOW, (pipe | glyph) * 1.0)
    em = GLOW * ((pipe | glyph) * 1.0 + blur((pipe | glyph).astype(float), 3) * 0.5)[..., None]
    surface("AlienInside", alb, rib * 0.6 + pipe * 0.3, 4.0, nsize=(256, 256), emission=em)


# ---------------------------------------------------------------- signs and flags
def plate(name, lines, bg, ink, size_px=(1024, 256), border=None, font=STENCIL, sizes=None, emission=False):
    W, H = size_px
    u, v = uv(W, H)
    alb = fill(H, W, bg)
    if border is not None:
        b = (u < 0.02) | (u > 0.98) | (v < 0.06) | (v > 0.94)
        alb = paint(alb, border, b * 1.0)
    mask = np.zeros((H, W))
    n = len(lines)
    for i, line in enumerate(lines):
        cy = 1 - (i + 0.5) / n
        mask = np.maximum(mask, text_mask(W, H, line, font, (sizes or [int(H * 0.55 / n)] * n)[i], cy=cy))
    alb = paint(alb, ink, mask * 1.0)
    grain = noise(W, H, 20, hash(name) % 1000, 3)
    alb *= (0.93 + 0.1 * grain)[..., None]
    em = (np.asarray(ink) * mask[..., None]) if emission else None
    surface(name, alb, mask * 0.2 + grain * 0.05, 2.0, nsize=(W // 2, H // 2), emission=em)


def diner_sign():
    """Neon DINER sign with a saucer, fit: dark board, red neon letters, cyan saucer."""
    W, H = 1024, 384
    u, v = uv(W, H)
    alb = fill(H, W, C("1f2a33"))
    border = (u < 0.015) | (u > 0.985) | (v < 0.04) | (v > 0.96)
    alb = paint(alb, CHROME, border * 1.0)
    word = text_mask(W, H, "Diner", SCRIPT, 230, cx=0.6, cy=0.5)
    outline = blur(word, 4) > 0.15
    alb = paint(alb, C("ff9a9a"), outline * 0.5)
    alb = paint(alb, C("ff3b3b"), word * 1.0)
    x = (u - 0.16) * (W / H)
    y = v - 0.5
    dome = (x / 0.16) ** 2 + ((y - 0.07) / 0.13) ** 2 < 1
    disc = (x / 0.32) ** 2 + (y / 0.07) ** 2 < 1
    saucer = (dome & (y > 0)) | disc
    alb = paint(alb, GLOW, saucer * 1.0)
    em = C("ff3b3b") * (word + (outline * 0.3))[..., None] + GLOW * saucer[..., None] * 0.9
    surface("DinerSign", alb, word * 0.3 + saucer * 0.3, 2.0, nsize=(512, 192), emission=np.clip(em, 0, 1), wrap=False)


def flag(team):
    """The Capture the Flag cloth: team field, white border, an alien face in the middle
    (grey-green head, big black almond eyes). Fit to the cloth face, 1 m wide x 0.7 m high."""
    W, H = 512, 360
    col, dark, light = TEAM[team]
    u, v = uv(W, H)
    alb = fill(H, W, col)
    border = (u < 0.035) | (u > 0.965) | (v < 0.05) | (v > 0.95)
    alb = paint(alb, STENCIL_INK, border * 1.0)
    x = (u - 0.5) * (W / H)
    y = v - 0.52
    # head: wide dome tapering to a small chin
    yy = y / 0.36
    half = 0.27 * np.sqrt(np.clip(1 - ((yy - 0.15) / 0.95) ** 2, 0, 1)) * np.clip(0.55 + 0.45 * (yy + 1) / 1.3, 0.3, 1)
    head = (np.abs(x) < half) & (yy > -1.0) & (yy < 1.05)
    outline = (blur(head.astype(float), 2.5) > 0.05) & ~head
    alb = paint(alb, C("1a1a1a"), outline * 1.0)
    alb = paint(alb, C("a9d9a0"), head * 1.0)
    shade = smooth((x / 0.27 + 1) * 0.5)
    alb = paint(alb, C("7fb878"), head * (1 - shade) * 0.5)
    for s in (-1, 1):
        ex, ey = s * 0.11, 0.02
        dx, dy = x - ex, y - ey
        a = s * 0.55
        rx = dx * np.cos(a) - dy * np.sin(a)
        ry = dx * np.sin(a) + dy * np.cos(a)
        eye = (rx / 0.105) ** 2 + (ry / 0.05) ** 2 < 1
        alb = paint(alb, C("101010"), eye * 1.0)
        shine = ((rx - 0.03 * s) / 0.022) ** 2 + ((ry - 0.012) / 0.012) ** 2 < 1
        alb = paint(alb, C("ffffff"), shine * 0.9)
    mouth = (np.abs(y + 0.2) < 0.006) & (np.abs(x) < 0.03)
    alb = paint(alb, C("2a4a2a"), mouth * 1.0)
    cloth = noise(W, H, 8, 371, 3)
    alb *= (0.93 + 0.1 * cloth)[..., None]
    surface("Flag" + team, alb, cloth * 0.2, 1.5, nsize=(128, 90), wrap=False)


def pad(team):
    """Flag pedestal top, fit: a landing pad, concrete with a team ring and an H of stars."""
    W = H = 512
    col, dark, light = TEAM[team]
    u, v = uv(W, H)
    grain = noise(W, H, 30, 381, 4)
    alb = paint(fill(H, W, CONCRETE), CONCRETE_DARK, grain * 0.3)
    r = np.hypot(u - 0.5, v - 0.5)
    ring = np.abs(r - 0.4) < 0.04
    alb = paint(alb, col, ring * 1.0)
    star = star_mask(u, v, 0.5, 0.5, 0.2)
    alb = paint(alb, col, star * 1.0)
    edge = (u < 0.03) | (u > 0.97) | (v < 0.03) | (v > 0.97)
    alb = paint(alb, HAZARD, edge * ((((u + v) * 12) % 1) < 0.5) * 1.0)
    surface("Pad" + team, alb, grain * 0.1 + ring * 0.05, 2.0, nsize=(256, 256), wrap=False)


def pole():
    """Telephone poles and sign posts, tile 1 x 2 m: creosote-dark timber with grain."""
    W, H = 256, 512
    u, v = uv(W, H)
    grain = noise(W, H, 40, 391, 4)
    streak = np.sin(u * 40 + noise(W, H, 6, 392, 3) * 8) * 0.5 + 0.5
    alb = C("5a4130") * (0.8 + 0.2 * grain)[..., None] * (0.85 + 0.2 * streak)[..., None]
    surface("Pole", alb, streak * 0.4, 3.0, nsize=(128, 256))


if __name__ == "__main__":
    which = set(sys.argv[1:])

    def want(n):
        return not which or n in which

    for n, f in [("sand", sand), ("scorch", scorch), ("skid", skid), ("rock", rock_wall), ("cap", wall_cap),
                 ("concrete", concrete), ("slab", slab), ("hangarfloor", hangar_floor), ("tar", tar_roof),
                 ("hazard", hazard_edge), ("corrugated", corrugated), ("diamond", diamond_plate),
                 ("dish", dish), ("dinerout", diner_out), ("dinerin", diner_in), ("checker", checker), ("ceiling", ceiling),
                 ("formica", formica), ("crate", crate), ("planks", planks), ("canvas", canvas),
                 ("sandbags", sandbags), ("army", army), ("armystar", army_star), ("grille", grille),
                 ("windshield", windshield), ("tread", tread), ("tire", tire), ("hub", hub),
                 ("hull", alien_hull), ("rim", alien_rim), ("inside", alien_inside), ("dinersign", diner_sign),
                 ("pole", pole)]:
        if want(n):
            f()
    if want("hangarin"):
        corrugated("HangarIn", paint_lower=C("6f8a6a"), seed=205)
    if want("steel"):
        steel()
        steel("SteelWhite", base=C("e9eae6"), seed=225)
        steel("RadarLeg", base=C("e9eae6"), bands=(C("e9eae6"), C("c8302a")), seed=228)
    for t in ("Blue", "Red"):
        if want("band"):
            band(t)
        if want("tank"):
            tank(t)
        if want("flag"):
            flag(t)
        if want("pad"):
            pad(t)
    if want("plates"):
        plate("SignAirfield", ["ROSWELL ARMY AIR FIELD"], C("2c3a2a"), STENCIL_INK, (2048, 256), border=STENCIL_INK, sizes=[120])
        plate("SignRestricted", ["RESTRICTED AREA", "U.S. ARMY - KEEP OUT"], C("efe9d8"), DINER_RED, (1024, 384), border=DINER_RED, sizes=[96, 60])
