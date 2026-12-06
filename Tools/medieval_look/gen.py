"""Thruster Blitz - "Storybook Medieval" look for the Payload Race map.

Theme: a bright picture-book castle country. Warm chunky stone with dark mortar, cobbled
roads, a green meadow, timber-framed plaster houses, plank decks, and strong team heraldry:
Blue / Red roofs, banners and tower bands on each side, neutral stone in the middle.

Every texture is made for one kind of face, laid out by Hd2MedievalLook (editor tool):
  metres  - repeats every tile in world metres both ways (stone, cobbles, planks, roofs)
  height  - u repeats along the wall in world metres, v follows world height from the
            ground (ramparts span the full 24 m wall; timber framing repeats per storey)
  fit     - the whole face shows the whole texture (the meadow floor)
Outputs <Name>_Albedo / _Normal PNGs into ./out.  Run: python gen.py && python finish.py && python build_assets.py
"""
import os
import numpy as np
from PIL import Image
from scipy import ndimage
from scipy.spatial import cKDTree

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "out")
os.makedirs(OUT, exist_ok=True)


def C(h):
    h = h.lstrip("#")
    return np.array([int(h[i:i + 2], 16) for i in (0, 2, 4)], dtype=np.float64) / 255.0


STONE = C("d4c8b2")
STONE_COOL = C("b9bcb9")
STONE_WARM = C("dcc69c")
MORTAR = C("7d705f")
FLAG = C("c9bda6")
COBBLE = C("bfae8f")
COBBLE_GREY = C("a9a7a0")
SAND = C("a58f68")
GRASS = C("5c9c3e")
GRASS_DARK = C("3f7d33")
GRASS_LIGHT = C("86ba4f")
WOOD = C("b07a45")
WOOD_DARK = C("6b4426")
TIMBER = C("4e3220")
PLASTER = C("f3e8cf")
GOLD = C("f2c14e")
IRON = C("3c3a3a")
TEAM = {"Blue": (C("2f63c9"), C("1e3f8a"), C("7fb0ff")), "Red": (C("d43d33"), C("8e2220"), C("ff8a75"))}


# ---------------------------------------------------------------- helpers
def noise(w, h, cells, seed, octaves=4, gain=0.5):
    """Tileable fBm 0..1 of shape (h, w)."""
    r = np.random.default_rng(seed)
    total = np.zeros((h, w))
    amp, norm = 1.0, 0.0
    cx = max(1, int(round(cells * w / max(w, h))))
    cy = max(1, int(round(cells * h / max(w, h))))
    for _ in range(octaves):
        grid = r.random((cy, cx))
        up = ndimage.zoom(grid, (h / cy, w / cx), order=3, mode="grid-wrap")[:h, :w]
        total += up * amp
        norm += amp
        amp *= gain
        cx *= 2
        cy *= 2
        if cx > w or cy > h:
            break
    total /= norm
    total -= total.min()
    return total / max(total.max(), 1e-6)


def uv(w, h):
    y, x = np.mgrid[0:h, 0:w].astype(np.float64)
    return (x + 0.5) / w, 1.0 - (y + 0.5) / h  # u right, v UP


def paint(base, color, amount):
    amount = np.clip(amount, 0, 1)[..., None]
    return base * (1 - amount) + np.asarray(color) * amount


def fill(h, w, color):
    return np.ones((h, w, 3)) * np.asarray(color)


def blur(a, s, mode="wrap"):
    return ndimage.gaussian_filter(a, s, mode=mode)


def smooth(t):
    t = np.clip(t, 0, 1)
    return t * t * (3 - 2 * t)


def normal_from(hgt, strength, wrap=True):
    mode = "wrap" if wrap else "nearest"
    dx = ndimage.correlate1d(hgt, [-0.5, 0, 0.5], axis=1, mode=mode)
    dy = ndimage.correlate1d(hgt, [-0.5, 0, 0.5], axis=0, mode=mode)
    nx = -dx * strength
    ny = dy * strength
    nz = np.ones_like(hgt)
    l = np.sqrt(nx * nx + ny * ny + nz * nz)
    return np.stack([nx / l, ny / l, nz / l], -1) * 0.5 + 0.5


def save(name, kind, data, size=None):
    img = Image.fromarray((np.clip(data, 0, 1) * 255).astype(np.uint8), "RGB")
    if size:
        img = img.resize(size, Image.LANCZOS)
    img.save(os.path.join(OUT, "%s_%s.png" % (name, kind)))


def surface(name, albedo, height, strength, size=None, nsize=None, wrap=True):
    save(name, "Albedo", albedo, size)
    save(name, "Normal", normal_from(height, strength, wrap), nsize or size)
    print("  ", name)


def voronoi(w, h, n, seed, jitter=1.0, aspect=1.0):
    """Tileable Voronoi: (cell id, F1, F2-F1 edge distance) in pixels."""
    r = np.random.default_rng(seed)
    gx = int(np.sqrt(n * w / h))
    gy = max(1, n // gx)
    pts = []
    for j in range(gy):
        for i in range(gx):
            pts.append(((i + 0.5 + (r.random() - 0.5) * jitter) * w / gx,
                        (j + 0.5 + (r.random() - 0.5) * jitter) * h / gy))
    pts = np.array(pts)
    tiled, ids = [], []
    for oy in (-h, 0, h):
        for ox in (-w, 0, w):
            tiled.append(pts + [ox, oy])
            ids.append(np.arange(len(pts)))
    tiled = np.concatenate(tiled)
    ids = np.concatenate(ids)
    sc = np.array([1.0, aspect])
    tree = cKDTree(tiled * sc)
    yy, xx = np.mgrid[0:h, 0:w]
    q = np.stack([xx.ravel() + 0.5, yy.ravel() + 0.5], -1) * sc
    d, k = tree.query(q, 2)
    cell = ids[k[:, 0]].reshape(h, w)
    f1 = d[:, 0].reshape(h, w)
    edge = (d[:, 1] - d[:, 0]).reshape(h, w) * 0.5
    return cell, f1, edge, len(pts)


def per_cell(cell, count, seed):
    r = np.random.default_rng(seed)
    return r.random(count)[cell]


def blocks(w, h, rows, min_w, max_w, seed, stagger=True):
    """Tileable ashlar courses. Returns block id map, edge distance (px), row index."""
    r = np.random.default_rng(seed)
    rh = h / rows
    yy, xx = np.mgrid[0:h, 0:w].astype(np.float64) + 0.5
    row = np.floor(yy / rh).astype(int)
    bid = np.zeros((h, w), int)
    edge = np.zeros((h, w))
    next_id = 0
    for i in range(rows):
        # widths that sum to w exactly
        cuts = [0.0]
        while cuts[-1] < w:
            cuts.append(cuts[-1] + r.uniform(min_w, max_w) * w)
        cuts = np.array(cuts) * (w / cuts[-1])
        shift = r.uniform(0, w) if stagger else 0.0
        m = row == i
        x = (xx[m] - shift) % w
        k = np.searchsorted(cuts, x, side="right") - 1
        left = x - cuts[k]
        right = cuts[k + 1] - x
        top = yy[m] - i * rh
        bot = (i + 1) * rh - yy[m]
        edge[m] = np.minimum(np.minimum(left, right), np.minimum(top, bot))
        bid[m] = k + next_id
        next_id += len(cuts)
    return bid, edge, row, next_id


def bevel(edge, mortar, round_px):
    """0 in the mortar, rising to 1 over round_px inside each stone (soft pillow)."""
    t = np.clip((edge - mortar) / round_px, 0, 1)
    return np.sqrt(t * (2 - t))


def stone_palette(cell_rand, cell_rand2, base, cool, warm):
    w = cell_rand[..., None]
    out = base * (0.86 + 0.24 * w)
    out = paint(out, cool, (cell_rand2 < 0.25) * 0.55)
    out = paint(out, warm, (cell_rand2 > 0.8) * 0.5)
    return out


# ---------------------------------------------------------------- stone
def castle_stone():
    """Ashlar courses of chunky warm stone; tile 3 x 3 m (6 courses of 0.5 m)."""
    W = H = 1024
    bid, edge, row, n = blocks(W, H, 6, 0.16, 0.30, 11)
    r1 = per_cell(bid, n, 12)
    r2 = per_cell(bid, n, 13)
    pillow = bevel(edge, 5, 26)
    grain = noise(W, H, 24, 14, 5)
    chips = noise(W, H, 60, 15, 3)
    alb = stone_palette(r1, r2, STONE, STONE_COOL, STONE_WARM)
    alb *= (0.9 + 0.16 * grain)[..., None]
    alb *= (0.78 + 0.22 * pillow)[..., None]  # darker toward the joints
    # little moss specks low in each block
    moss = (noise(W, H, 40, 16, 4) > 0.72) * (1 - pillow * 0.6) * (r2 > 0.55)
    alb = paint(alb, GRASS_DARK * 0.9, moss * 0.45)
    mortar = edge < 5
    alb = paint(alb, MORTAR, mortar * 0.95)
    hgt = pillow * 0.8 + grain * 0.15 + (chips > 0.8) * -0.08
    surface("CastleStone", alb, hgt, 6.0, nsize=(512, 512))


def flagstones():
    """Irregular flat paving for walkways, courtyards and tops; tile 3 x 3 m."""
    W = H = 1024
    cell, f1, edge, n = voronoi(W, H, 30, 21, 0.9)
    r1 = per_cell(cell, n, 22)
    r2 = per_cell(cell, n, 23)
    grain = noise(W, H, 20, 24, 5)
    pillow = bevel(edge, 4, 18)
    alb = stone_palette(r1, r2, FLAG, STONE_COOL, STONE_WARM)
    alb *= (0.9 + 0.14 * grain)[..., None]
    alb *= (0.85 + 0.15 * pillow)[..., None]
    grass = (edge < 3.5) * (noise(W, H, 16, 25, 3) > 0.68)
    alb = paint(alb, MORTAR, (edge < 4) * 0.9)
    alb = paint(alb, GRASS_DARK * 0.8, grass * 0.6)
    hgt = pillow * 0.6 + grain * 0.12
    surface("Flagstone", alb, hgt, 5.0, nsize=(512, 512))


def cobbles():
    """Round cobbles in sand for the cart track; tile 2.5 x 2.5 m."""
    W = H = 1024
    cell, f1, edge, n = voronoi(W, H, 260, 31, 0.85)
    r1 = per_cell(cell, n, 32)
    r2 = per_cell(cell, n, 33)
    grain = noise(W, H, 30, 34, 4)
    dome = bevel(edge, 3.5, 16)
    alb = COBBLE * (0.82 + 0.3 * r1)[..., None]
    alb = paint(alb, COBBLE_GREY, (r2 < 0.35) * 0.7)
    alb = paint(alb, STONE_WARM, (r2 > 0.85) * 0.6)
    alb *= (0.9 + 0.12 * grain)[..., None]
    alb *= (0.62 + 0.38 * dome)[..., None]
    # a highlight on the top-left of each cobble for the storybook look
    hl = np.clip(ndimage.shift(dome, (6, 6), mode="wrap") - dome, 0, 1)
    alb += (np.clip(-hl, 0, 1) * 0.0)[..., None]
    alb = paint(alb, SAND, (edge < 3.5) * 0.9)
    hgt = dome * 0.9 + grain * 0.1
    surface("Cobble", alb, hgt, 7.0, nsize=(512, 512))


def rampart(team):
    """Tall curtain wall, 12 m wide x 24.4 m high, v follows world height from the ground.
    Plinth at the bottom, coursed stone, arrow slits, corbels and painted battlements at the
    top, and a team banner hanging in the middle of each 12 m bay."""
    W, H = 768, 1536
    u, v = uv(W, H)
    x = u * 12.0
    y = v * 24.4
    col, dark, light = TEAM[team]
    # coursed stone, 0.6 m courses
    bid, edge, row, n = blocks(W, H, 32, 0.08, 0.15, 41)
    r1 = per_cell(bid, n, 42)
    r2 = per_cell(bid, n, 43)
    grain = noise(W, H, 30, 44, 5)
    pillow = bevel(edge, 2.5, 9)
    alb = stone_palette(r1, np.clip(r2 + 0.15, 0, 1), STONE_WARM * 0.5 + STONE * 0.5, STONE_COOL, STONE_WARM)
    alb *= (0.9 + 0.14 * grain)[..., None]
    alb *= (0.8 + 0.2 * pillow)[..., None]
    alb = paint(alb, MORTAR, (edge < 2.5) * 0.95)
    hgt = pillow * 0.7 + grain * 0.1

    # plinth: bigger darker band 0-1.4 m with a chamfered ledge
    plinth = y < 1.4
    alb[plinth] *= 0.82
    ledge = (y > 1.4) & (y < 1.6)
    alb = paint(alb, STONE * 1.05, ledge * 1.0)
    alb = paint(alb, MORTAR * 0.8, ((y > 1.35) & (y <= 1.4)) * 1.0)
    hgt = np.where(ledge, 1.0, hgt)
    # grass tufts at the foot
    tuft = noise(W, H, 50, 45, 3)
    grass_h = 0.25 + 0.45 * noise(W, 4, 40, 46, 3)[0][None, :]
    gmask = y < grass_h * (0.6 + 0.8 * tuft)
    alb = paint(alb, GRASS_DARK * (0.8 + 0.4 * tuft[..., None]), gmask * 1.0)
    # dirt and moss creeping up from the ground
    damp = np.clip(1 - y / 3.5, 0, 1) * noise(W, H, 12, 47, 4)
    alb *= (1 - 0.25 * damp)[..., None]

    # arrow slits at 17.5 m, two per bay
    for sx in (3.0, 9.0):
        slit = (np.abs(x - sx) < 0.12) & (y > 16.4) & (y < 18.6)
        cross = np.zeros_like(slit)
        frame = (np.abs(x - sx) < 0.3) & (y > 16.2) & (y < 18.8)
        alb = paint(alb, STONE * 1.08, frame * 0.8)
        alb = paint(alb, C("1c1814"), (slit | cross) * 1.0)
        hgt = np.where(slit | cross, -0.6, np.where(frame, 0.9, hgt))

    # corbel row (machicolations) at 21.2-22.0 m
    corb_band = (y > 21.2) & (y < 22.0)
    cx = (x % 1.0)
    corbel = corb_band & (np.abs(cx - 0.5) < 0.16)
    shadow = corb_band & ~corbel
    alb = paint(alb, C("4a4036"), shadow * (0.55 + 0.4 * ((22.0 - y) / 0.8)))
    alb = paint(alb, STONE * 1.06, corbel * 1.0)
    hgt = np.where(corbel, 1.1, np.where(shadow, -0.4, hgt))
    string = (y > 22.0) & (y < 22.25)
    alb = paint(alb, STONE * 1.1, string * 1.0)
    alb = paint(alb, MORTAR * 0.7, ((y > 21.95) & (y < 22.0)) * 1.0)
    hgt = np.where(string, 1.2, hgt)
    # painted battlements: merlons 1.2 m with 0.8 m embrasures (darker, recessed)
    mx = (x % 2.0)
    emb = (y > 23.2) & (mx > 1.2)
    alb = paint(alb, C("6f6253"), emb * 0.85)
    alb = paint(alb, C("3d342b"), (emb & (y < 23.35)) * 0.8)
    hgt = np.where(emb, -0.5, hgt)
    cap = (y > 24.15)
    alb = paint(alb, STONE * 1.12, cap * 1.0)

    # banner: 2.6 m wide, from 19.8 m down to 11 m, swallow-tailed, gold trim and a crown
    bx = x - 6.0
    top, bottom, half = 19.8, 11.0, 1.3
    tail = bottom + 1.1 * (1 - np.abs(bx) / half)  # v-notch
    inside = (np.abs(bx) < half) & (y < top) & (y > tail)
    trim = inside & ((np.abs(bx) > half - 0.16) | (y > top - 0.16) | (y < tail + 0.16))
    fold = 0.9 + 0.12 * np.cos(bx * 7.0)
    alb = paint(alb, col * fold[..., None], inside * 1.0)
    alb = paint(alb, GOLD * fold[..., None], trim * 1.0)
    # pole across the top
    pole = (np.abs(y - (top + 0.12)) < 0.1) & (np.abs(bx) < half + 0.35)
    alb = paint(alb, WOOD_DARK, pole * 1.0)
    knob = ((bx - (half + 0.35)) ** 2 + (y - top - 0.12) ** 2 < 0.04) | ((bx + half + 0.35) ** 2 + (y - top - 0.12) ** 2 < 0.04)
    alb = paint(alb, GOLD, knob * 1.0)
    # emblem: a gold crown over a shield of light chevrons
    ey = y - 16.4
    shield = inside & (np.abs(bx) < 0.85 - np.clip(-ey, 0, 3) * 0.28) & (ey < 1.2) & (ey > -2.4) & \
        ((np.abs(bx) < 0.85 - np.clip(-ey - 0.8, 0, 3) * 0.55))
    alb = paint(alb, GOLD, shield * 1.0)
    shield_in = inside & (np.abs(bx) < 0.7 - np.clip(-ey - 0.7, 0, 3) * 0.55) & (ey < 1.05) & (ey > -2.2)
    alb = paint(alb, dark, shield_in * 1.0)
    chev = shield_in & (np.abs(((ey + np.abs(bx) * 0.9) % 0.9) - 0.45) < 0.13)
    alb = paint(alb, light, chev * 1.0)
    cy = y - 18.2
    crown = inside & (cy > -0.35) & (cy < 0.25 + 0.3 * (np.abs(np.cos(bx * np.pi / 0.55)) ** 6)) & (np.abs(bx) < 0.62)
    alb = paint(alb, GOLD, crown * 1.0)
    gems = inside & (((bx) ** 2 + (cy + 0.08) ** 2) < 0.012)
    alb = paint(alb, light, gems * 1.0)
    hgt = np.where(inside, 0.9 + 0.1 * np.cos(bx * 7.0), hgt)
    # soft shadow the banner throws on the wall (to the right and down)
    sh = ndimage.shift(inside.astype(float), (6, 5), order=0)
    sh = blur(sh, 4, "nearest") * (~inside)
    alb *= (1 - 0.3 * sh)[..., None]
    surface("Rampart" + team, alb, hgt, 4.0, nsize=(384, 768))


# ---------------------------------------------------------------- wood and plaster
def planks():
    """Warm plank decking, boards run along u; tile 2 x 2 m (8 boards of 0.25 m)."""
    W = H = 1024
    rows = 8
    bid, edge, row, n = blocks(W, H, rows, 0.35, 0.7, 51)
    r1 = per_cell(bid, n, 52)
    r2 = per_cell(bid, n, 53)
    u, v = uv(W, H)
    streak = noise(W, H, 6, 54, 5)
    grain = np.sin((v * H / 3.0 + streak * 40 + r1[...] * 30)) * 0.5 + 0.5
    grain = blur(grain, 0.8)
    alb = WOOD * (0.82 + 0.3 * r1)[..., None]
    alb = paint(alb, WOOD_DARK, (r2 < 0.2) * 0.35)
    alb *= (0.88 + 0.14 * grain)[..., None]
    gap = edge < 3
    alb *= (0.75 + 0.25 * bevel(edge, 3, 8))[..., None]
    alb = paint(alb, C("2e1d10"), gap * 0.95)
    # nails near each board end
    yy, xx = np.mgrid[0:H, 0:W]
    rh = H / rows
    ny_ = (yy % rh)
    nailrow = (np.abs(ny_ - rh * 0.5) < rh * 0.32)
    nails = np.zeros((H, W), bool)
    for k in range(2):
        cy = rh * (0.3 + 0.4 * k)
        nails |= ((ny_ - cy) ** 2 + ((xx % 256) - 18) ** 2 < 9)
    alb = paint(alb, IRON, nails * 0.9)
    hgt = bevel(edge, 3, 8) * 0.6 + grain * 0.08 - nails * 0.2
    surface("Planks", alb, hgt, 5.0, nsize=(512, 512))


def boards():
    """Upright boards with battens for shack walls and platform sides; tile 2 x 2 m."""
    W = H = 1024
    u, v = uv(W, H)
    n_boards = 7
    k = np.floor(u * n_boards).astype(int)
    r = np.random.default_rng(61).random(n_boards)
    r2 = np.random.default_rng(62).random(n_boards)
    fx = (u * n_boards) % 1.0
    edge = np.minimum(fx, 1 - fx) * W / n_boards
    streak = noise(W, H, 6, 63, 5)
    grain = blur(np.sin(u * W / 2.6 + streak * 50) * 0.5 + 0.5, 0.8)
    alb = WOOD * 0.86 * (0.8 + 0.3 * r[k])[..., None]
    alb = paint(alb, WOOD_DARK, (r2[k] < 0.3) * 0.4)
    alb *= (0.88 + 0.14 * grain)[..., None]
    alb *= (0.78 + 0.22 * bevel(edge, 2.5, 8))[..., None]
    alb = paint(alb, C("2e1d10"), (edge < 2.5) * 0.95)
    hgt = bevel(edge, 2.5, 8) * 0.5 + grain * 0.08
    # two dark battens across, with iron nails
    for by in (0.2, 0.78):
        bat = np.abs(v - by) < 0.045
        alb = paint(alb, WOOD_DARK * (0.9 + 0.15 * grain[..., None]), bat * 1.0)
        hgt = np.where(bat, 1.0, hgt)
        nail = bat & (np.abs(v - by) < 0.012) & (np.abs(fx - 0.5) < 0.04)
        alb = paint(alb, IRON, nail * 1.0)
    surface("Boards", alb, hgt, 5.0, nsize=(512, 512))


def timber_plaster():
    """Tudor framing: cream plaster between dark beams. 3 m wide x one 3.4 m storey; v
    follows world height so sills and plates line up with the floors."""
    W, H = 768, 870
    u, v = uv(W, H)
    x = u * 3.0
    y = v * 3.4
    rough = noise(W, H, 18, 71, 5)
    alb = PLASTER * (0.92 + 0.1 * rough)[..., None]
    # subtle stains low on the plaster
    alb *= (1 - 0.08 * np.clip(1 - y / 1.2, 0, 1) * noise(W, H, 10, 72, 3))[..., None]
    hgt = rough * 0.1
    beam = np.zeros((H, W), bool)
    bw = 0.13
    beam |= y < 0.32                      # sill
    beam |= y > 3.4 - 0.26                # top plate (meets the floor slab)
    beam |= np.abs(y - 1.2) < bw * 0.5    # rail
    for px in (0.0, 1.5, 3.0):
        beam |= np.abs(x - px) < bw
    # diagonal braces in each panel, mirrored
    for x0, s in ((0.0, 1), (3.0, -1)):
        d = (y - 1.2) - (x - x0) * s * (2.0 / 1.5)
        beam |= (np.abs(d) < bw * 1.6) & (y > 1.2) & (y < 3.2) & (np.abs(x - x0) < 1.5)
    # small mid posts in the lower band
    beam |= (np.abs(x - 0.75) < bw * 0.7) & (y < 1.2)
    beam |= (np.abs(x - 2.25) < bw * 0.7) & (y < 1.2)
    wood_grain = blur(np.sin(y * 60 + noise(W, H, 8, 73, 4) * 9) * 0.5 + 0.5, 0.7)
    beam_col = TIMBER * (0.9 + 0.2 * wood_grain)[..., None]
    alb = paint(alb, beam_col, beam * 1.0)
    edge = ndimage.distance_transform_edt(~beam)
    alb *= (1 - 0.22 * np.clip(1 - edge / 6, 0, 1))[..., None]  # plaster shades into beams
    hgt = np.where(beam, 0.8 + 0.1 * wood_grain, hgt)
    surface("TimberPlaster", alb, blur(hgt, 1.0), 4.0, nsize=(384, 436))


def beam():
    """Dark timber beam for floor-slab edges and thin trims; tile 2 x 0.5 m."""
    W, H = 1024, 256
    u, v = uv(W, H)
    streak = noise(W, H, 8, 81, 5)
    grain = blur(np.sin(v * H / 2.2 + streak * 30) * 0.5 + 0.5, 0.8)
    alb = TIMBER * (0.9 + 0.2 * grain)[..., None]
    edge = np.minimum(v, 1 - v) * H
    alb *= (0.8 + 0.2 * bevel(edge, 0, 14))[..., None]
    pegs = ((((u * 4) % 1.0) - 0.5) ** 2 * (W / 4) ** 2 + (v - 0.5) ** 2 * H ** 2) < 36
    alb = paint(alb, WOOD * 0.9, pegs * 1.0)
    hgt = bevel(edge, 0, 14) * 0.6 + grain * 0.1 + pegs * 0.2
    surface("Beam", alb, hgt, 4.0, nsize=(512, 128))


def roof(team):
    """Scalloped shingles in the team colour; tile 1.5 x 1.5 m (6 rows)."""
    W = H = 512
    col, dark, light = TEAM[team]
    u, v = uv(W, H)
    rows, per = 6, 6
    ry = v * rows
    r = np.floor(ry).astype(int)
    fy = ry % 1.0
    fx = (u * per + 0.5 * (r % 2)) % 1.0
    k = (np.floor(u * per + 0.5 * (r % 2)).astype(int) % per) + r * per
    rnd = np.random.default_rng(91).random(rows * per)[k]
    # scallop: rounded bottom edge of each shingle
    curve = 0.35 * np.sqrt(np.clip(1 - ((fx - 0.5) * 2) ** 2, 0, 1))
    below = fy < (0.35 - curve)  # the part covered by the row below shows as shadow
    shade = np.clip(fy, 0, 1)
    alb = col * (0.78 + 0.3 * rnd)[..., None]
    alb = paint(alb, light, (rnd > 0.85) * 0.25)
    alb *= (0.7 + 0.35 * shade)[..., None]
    alb = paint(alb, dark * 0.7, below * 0.9)
    outline = np.abs(fy - (0.35 - curve)) < 0.03
    alb = paint(alb, dark * 0.5, outline * 0.8)
    grain = noise(W, H, 30, 92, 3)
    alb *= (0.94 + 0.1 * grain)[..., None]
    hgt = np.where(below, 0.0, 0.3 + 0.7 * fy) + grain * 0.05
    surface("Roof" + team, alb, hgt, 3.0, nsize=(256, 256))


def band(team):
    """Heraldic band for the tower rings: team chevrons between gold-edged stone lips.
    u repeats every 2 m around the ring, v spans the ring's 1 m height."""
    W, H = 512, 256
    col, dark, light = TEAM[team]
    u, v = uv(W, H)
    x = u * 2.0
    y = v * 1.0
    alb = fill(H, W, col)
    chev = ((x + np.abs(y - 0.5) * 1.0) % 0.5) < 0.25
    alb = paint(alb, dark, chev * 0.55)
    lip = (y < 0.16) | (y > 0.84)
    gold = ((y > 0.16) & (y < 0.21)) | ((y < 0.84) & (y > 0.79))
    stone_g = noise(W, H, 20, 101, 4)
    alb = paint(alb, STONE * (0.9 + 0.15 * stone_g)[..., None], lip * 1.0)
    alb = paint(alb, GOLD, gold * 1.0)
    # gold studs
    stud = ((((x % 0.5) - 0.25) * W / 2) ** 2 + ((y - 0.5) * H) ** 2) < 64
    alb = paint(alb, GOLD, stud * 1.0)
    hgt = np.where(lip, 1.0, 0.5) + gold * 0.2 + stud * 0.3
    surface("Band" + team, alb, blur(hgt, 1.0), 3.0, nsize=(256, 128))


def flag(team):
    """Cloth for the decor flags and pennants: team field, gold edge, a gold crown."""
    W, H = 512, 256
    col, dark, light = TEAM[team]
    u, v = uv(W, H)
    alb = fill(H, W, col)
    stripe = np.abs(v - 0.5) < 0.09
    alb = paint(alb, dark, stripe * 0.6)
    edge = (u < 0.04) | (v < 0.06) | (v > 0.94)
    alb = paint(alb, GOLD, edge * 1.0)
    x = (u - 0.32) * 2.0
    y = v - 0.5
    crown = (np.abs(x) < 0.36) & (y > -0.16) & (y < 0.08 + 0.14 * (np.abs(np.cos(x * np.pi / 0.33)) ** 6))
    alb = paint(alb, GOLD, crown * 1.0)
    cloth = noise(W, H, 8, 131, 3)
    alb *= (0.92 + 0.12 * cloth)[..., None]
    surface("Flag" + team, alb, cloth * 0.2 + crown * 0.3, 2.0, nsize=(128, 64))


# ---------------------------------------------------------------- ground
def meadow():
    """The floor, fit to the whole 148 x 197 m ground plane: rolling meadow greens with
    lighter and darker patches, clover and flower dots. Grass blades come from the detail map."""
    W, H = 1536, 2048
    big = noise(W, H, 5, 111, 5)
    mid = noise(W, H, 22, 112, 4)
    alb = paint(fill(H, W, GRASS), GRASS_DARK, smooth((0.5 - big) * 3) * 0.9)
    alb = paint(alb, GRASS_LIGHT, smooth((big - 0.6) * 4) * 0.7)
    alb *= (0.84 + 0.26 * mid)[..., None]
    r = np.random.default_rng(113)
    flowers = np.zeros((H, W, 3))
    fm = np.zeros((H, W))
    colors = [C("fff4f0"), C("ffd84a"), C("ff8fb8"), C("b9a6ff")]
    clump = noise(W, H, 30, 114, 3) > 0.62
    for _ in range(9000):
        x, y = r.integers(0, W), r.integers(0, H)
        if not clump[y, x]:
            continue
        c = colors[r.integers(0, len(colors))]
        flowers[y, x] = c
        fm[y, x] = 1
        if r.random() < 0.5 and x + 1 < W:
            flowers[y, x + 1] = c
            fm[y, x + 1] = 1
    alb = paint(alb, flowers, fm)
    hgt = mid * 0.3
    save("Meadow", "Albedo", alb)
    save("Meadow", "Normal", normal_from(hgt, 2.0), (512, 512))
    print("   Meadow")


def grass():
    """The floor: painted meadow tiled every 8 m. Soft light and dark patches, grass blade
    strokes, clover and a sprinkle of flowers (URP's detail map is stripped on this
    project, so the blades are painted into the main texture)."""
    W = H = 1024
    r = np.random.default_rng(141)
    big = noise(W, H, 3, 142, 4)
    mid = noise(W, H, 10, 143, 4)
    alb = paint(fill(H, W, GRASS), GRASS_DARK, smooth((0.5 - big) * 3) * 0.7)
    alb = paint(alb, GRASS_LIGHT, smooth((big - 0.6) * 3) * 0.6)
    alb *= (0.9 + 0.18 * mid)[..., None]
    blades = np.zeros((H, W))
    shade = np.zeros((H, W))
    for _ in range(26000):
        x, y = r.random() * W, r.random() * H
        L = r.uniform(5, 13)
        a = np.pi / 2 + r.uniform(-0.6, 0.6)
        tone = r.uniform(-1, 1)
        for t in np.linspace(0, 1, int(L)):
            px = int(x + np.cos(a) * L * t) % W
            py = int(y - np.sin(a) * L * t) % H
            blades[py, px] = max(blades[py, px], t)
            shade[py, px] = tone
    alb *= (1 + 0.16 * shade * (blades > 0))[..., None]
    alb = paint(alb, GRASS_LIGHT * 1.08, blades * 0.35)
    # clover clumps
    clover = (noise(W, H, 24, 144, 3) > 0.74) * (noise(W, H, 90, 145, 2) > 0.5)
    alb = paint(alb, C("4f9a3a"), clover * 0.5)
    # flowers: little 5-petal dots in clumps
    clump = noise(W, H, 6, 146, 3) > 0.66
    colors = [C("fff7f2"), C("ffd84a"), C("ff9cc0"), C("c2b2ff")]
    yy, xx = np.mgrid[-3:4, -3:4]
    disc = (xx ** 2 + yy ** 2) <= 7
    for _ in range(700):
        x, y = r.integers(4, W - 4), r.integers(4, H - 4)
        if not clump[y, x]:
            continue
        c = colors[r.integers(0, len(colors))]
        sub = alb[y - 3:y + 4, x - 3:x + 4]
        sub[disc] = c
        sub[3, 3] = GOLD
    hgt = blur(blades, 0.7) * 0.8 + mid * 0.2
    surface("Grass", alb, hgt, 4.0, nsize=(512, 512))


def grass_detail():
    """Grey (0.5 neutral) blade detail for URP's detail map, tiled every 1.5 m."""
    W = H = 512
    r = np.random.default_rng(121)
    img = np.zeros((H, W))
    yy, xx = np.mgrid[0:H, 0:W]
    acc = noise(W, H, 40, 122, 3) * 0.3
    blades = np.zeros((H, W))
    for _ in range(5000):
        x, y = r.random() * W, r.random() * H
        L = r.uniform(8, 22)
        a = r.uniform(-0.5, 0.5) + np.pi / 2
        for t in np.linspace(0, 1, int(L)):
            px = int(x + np.cos(a) * L * t) % W
            py = int(y - np.sin(a) * L * t) % H
            blades[py, px] = max(blades[py, px], t)
    blades = blur(blades, 0.6)
    img = 0.30 + acc * 0.35 + blades * 0.55
    hgt = blades
    alb = np.stack([img] * 3, -1)
    save("GrassDetail", "Albedo", alb)
    save("GrassDetail", "Normal", normal_from(blur(hgt, 0.8), 3.0))
    print("   GrassDetail")


if __name__ == "__main__":
    castle_stone()
    flagstones()
    cobbles()
    for t in ("Blue", "Red"):
        rampart(t)
        roof(t)
        band(t)
        flag(t)
    planks()
    boards()
    timber_plaster()
    beam()
    grass()
