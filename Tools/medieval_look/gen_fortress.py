"""Thruster Blitz - "Storybook Medieval" textures that only the Fortress map needs, in the same
painted style as gen.py (whose textures Fortress also uses):
  Cliff        - layered rock for the canyon walls, the keep plateau and the village ledge;
                 8 x 8 m, v follows world height so the strata run level across every cliff
  Rock         - chunky mossy stone for boulders and the river ridge; 4 x 4 m world tiles
  Keep<Team>   - the keep's curtain walls, 12 m bays x 7.5 m high (v = world height): coursed
                 stone from the plateau (3.5 m) up, a mossy plinth where they meet the paving, a team banner in each bay, a string course
                 and capping at the top (7.5 m). Below 3.5 m it is plain coursed stone.
Outputs into ./out like gen.py.  Run: python gen_fortress.py && python build_assets.py
"""
import numpy as np
from scipy import ndimage
from gen import (C, uv, noise, paint, blur, surface, voronoi, per_cell, blocks, bevel, stone_palette,
                 STONE, STONE_COOL, STONE_WARM, MORTAR, GRASS, GRASS_DARK, GRASS_LIGHT, WOOD_DARK, GOLD, TEAM)

ROCK = C("b49d7c")
ROCK_COOL = C("9a968e")
ROCK_WARM = C("c9a46e")
ASPECT = 0.4   # distances shrink upward, so cells (and cracks) run upright
CREVICE = C("4a3d31")


def cliff():
    """Strata of warm sandstone, each layer split into chunky blocks by upright cracks, lit
    along the top of every ledge, with grass and moss on the ledges."""
    W = H = 1024
    u, v = uv(W, H)
    y = v * 8.0
    # layer boundaries: uneven thicknesses that add up to 8 m, wobbling a little along u
    rng = np.random.default_rng(81)
    edges = [0.0]
    while edges[-1] < 8.0:
        edges.append(edges[-1] + rng.uniform(0.45, 1.35))
    edges = np.array(edges) * 8.0 / edges[-1]
    wob = (noise(W, 8, 10, 82, 3)[0][None, :] - 0.5) * 0.22
    yy = y + wob
    layer = np.clip(np.searchsorted(edges, yy, side="right") - 1, 0, len(edges) - 2)
    lo = edges[layer]
    hi = edges[layer + 1]
    t = (yy - lo) / (hi - lo)              # 0 at the bottom of a layer, 1 at its top

    # upright cracks: cells stretched sideways, offset per layer
    cell, f1, edge, n = voronoi(W, H, 34, 83, 0.8, aspect=ASPECT)
    lr = per_cell(cell, n, 84)
    layer_r = np.random.default_rng(85).random(len(edges))[layer]
    grain = noise(W, H, 26, 86, 5)
    fine = noise(W, H, 90, 87, 3)
    base = paint(ROCK, ROCK_COOL, (layer_r < 0.35) * 0.6)
    base = paint(base, ROCK_WARM, (layer_r > 0.75) * 0.55)
    alb = base * (0.86 + 0.2 * lr[..., None])
    alb *= (0.88 + 0.16 * grain)[..., None]
    alb *= (0.94 + 0.08 * fine)[..., None]
    # each layer overhangs: lit along its top lip, shadowed underneath
    lip = np.clip((t - 0.82) / 0.18, 0, 1)
    under = np.clip((0.16 - t) / 0.16, 0, 1)
    alb *= (1 + 0.22 * lip - 0.35 * under)[..., None]
    crack = (edge < 1.6) & (t > 0.05) & (t < 0.95)
    alb = paint(alb, CREVICE, crack * 0.85)
    seam = (t < 0.035) | (t > 0.985)
    alb = paint(alb, CREVICE, seam * 0.9)
    # grass and moss along the ledges (the tops of layers), drooping a little
    droop = noise(W, H, 40, 88, 3)
    ledge = (t > 1.0 - (0.05 + 0.14 * droop)) & (layer_r > 0.55) & (noise(W, H, 6, 98, 3) > 0.42)
    alb = paint(alb, GRASS_DARK * (0.85 + 0.35 * droop[..., None]), ledge * 0.9)
    tuft = ledge & (noise(W, H, 120, 89, 2) > 0.62)
    alb = paint(alb, GRASS_LIGHT, tuft * 0.6)
    moss = (noise(W, H, 18, 90, 4) > 0.78) * (1 - t) * 0.35
    alb = paint(alb, GRASS_DARK * 0.8, moss)
    hgt = 0.55 + 0.25 * t - 0.6 * under + 0.15 * grain - 0.7 * crack - 0.5 * seam + 0.2 * ledge
    surface("Cliff", alb, hgt, 5.0, nsize=(512, 512))


def rock():
    """Big rounded faces of grey-gold stone, dark cracks between them, moss in the hollows."""
    W = H = 1024
    cell, f1, edge, n = voronoi(W, H, 26, 91, 1.0)
    r1 = per_cell(cell, n, 92)
    r2 = per_cell(cell, n, 93)
    grain = noise(W, H, 22, 94, 5)
    fine = noise(W, H, 80, 95, 3)
    pillow = bevel(edge, 3, 60)
    alb = stone_palette(r1, r2, ROCK * 0.6 + ROCK_COOL * 0.4, ROCK_COOL, ROCK_WARM)
    alb *= (0.84 + 0.2 * grain)[..., None]
    alb *= (0.95 + 0.06 * fine)[..., None]
    alb *= (0.7 + 0.3 * pillow)[..., None]
    alb = paint(alb, CREVICE, (edge < 2.2) * 0.85)
    moss = (noise(W, H, 14, 96, 4) > 0.7) * (1 - pillow) * (r2 > 0.4)
    alb = paint(alb, GRASS_DARK * (0.8 + 0.3 * fine[..., None]), np.clip(moss, 0, 1) * 0.75)
    alb = paint(alb, GRASS * 0.9, (moss * (noise(W, H, 60, 97, 2) > 0.65)) * 0.5)
    hgt = pillow * 0.9 + grain * 0.15 - (edge < 3.5) * 0.4
    surface("Rock", alb, hgt, 6.0, nsize=(512, 512))


def keep(team):
    W, H = 1024, 640
    u, v = uv(W, H)
    x = u * 12.0
    y = v * 7.5
    col, dark, light = TEAM[team]
    bid, edge, row, n = blocks(W, H, 15, 0.07, 0.13, 101)       # 0.5 m courses
    r1 = per_cell(bid, n, 102)
    r2 = per_cell(bid, n, 103)
    grain = noise(W, H, 28, 104, 5)
    pillow = bevel(edge, 2.5, 9)
    alb = stone_palette(r1, np.clip(r2 + 0.15, 0, 1), STONE_WARM * 0.5 + STONE * 0.5, STONE_COOL, STONE_WARM)
    alb *= (0.9 + 0.14 * grain)[..., None]
    alb *= (0.8 + 0.2 * pillow)[..., None]
    alb = paint(alb, MORTAR, (edge < 2.5) * 0.95)
    hgt = pillow * 0.7 + grain * 0.1

    # a plinth where each wall stands on the ground (0 m) and on the plateau (3.5 m)
    for foot in (0.0, 3.5):
        plinth = (y >= foot) & (y < foot + 0.55)
        alb[plinth] *= 0.84
        ledge = (y >= foot + 0.55) & (y < foot + 0.68)
        alb = paint(alb, STONE * 1.05, ledge * 1.0)
        hgt = np.where(ledge, 1.0, hgt)
        tuft = noise(W, H, 50, 105 + int(foot), 3)
        gh = 0.12 + 0.3 * noise(W, 4, 40, 107 + int(foot), 3)[0][None, :]
        grass = (y >= foot) & (y < foot + gh * (0.6 + 0.8 * tuft))
        if foot == 0.0:
            alb = paint(alb, GRASS_DARK * (0.8 + 0.4 * tuft[..., None]), grass * 1.0)
        else:
            # on the plateau the walls stand on paving (courtyard, spawn hall): moss, not grass
            alb = paint(alb, GRASS_DARK * 0.75, (grass & (tuft > 0.55)) * 0.35)
        damp = np.clip(1 - (y - foot) / 1.6, 0, 1) * (y >= foot) * noise(W, H, 12, 108, 4)
        alb *= (1 - 0.22 * damp)[..., None]

    # string course and capping at the top
    string = (y > 6.95) & (y < 7.12)
    alb = paint(alb, STONE * 1.1, string * 1.0)
    alb = paint(alb, MORTAR * 0.7, ((y > 6.91) & (y <= 6.95)) * 1.0)
    hgt = np.where(string, 1.2, hgt)
    cap = y > 7.3
    alb = paint(alb, STONE * 1.12, cap * 1.0)
    alb = paint(alb, MORTAR * 0.75, ((y > 7.26) & (y <= 7.3)) * 1.0)
    hgt = np.where(cap, 1.1, hgt)

    # banner: 1.9 m wide, hung from a pole at 6.7 m down to 4.4 m, swallow-tailed, gold trim
    bx = x - 6.0
    top, bottom, half = 6.62, 4.45, 0.95
    tail = bottom + 0.55 * (1 - np.abs(bx) / half)
    inside = (np.abs(bx) < half) & (y < top) & (y > tail)
    trim = inside & ((np.abs(bx) > half - 0.11) | (y > top - 0.11) | (y < tail + 0.11))
    fold = 0.9 + 0.12 * np.cos(bx * 9.0)
    alb = paint(alb, col * fold[..., None], inside * 1.0)
    alb = paint(alb, GOLD * fold[..., None], trim * 1.0)
    pole = (np.abs(y - (top + 0.08)) < 0.065) & (np.abs(bx) < half + 0.25)
    alb = paint(alb, WOOD_DARK, pole * 1.0)
    for sx in (-1, 1):
        knob = (bx - sx * (half + 0.25)) ** 2 + (y - top - 0.08) ** 2 < 0.018
        alb = paint(alb, GOLD, knob * 1.0)
    # emblem: a gold crown over a chevron shield, as on the Payload Race ramparts
    ey = y - 5.25
    shield = inside & (ey < 0.62) & (ey > -0.62) & (np.abs(bx) < 0.55 - np.clip(-ey - 0.1, 0, 2) * 0.62)
    alb = paint(alb, GOLD, shield * 1.0)
    shield_in = inside & (ey < 0.52) & (ey > -0.5) & (np.abs(bx) < 0.45 - np.clip(-ey - 0.1, 0, 2) * 0.62)
    alb = paint(alb, dark, shield_in * 1.0)
    chev = shield_in & (np.abs(((ey + np.abs(bx) * 0.9) % 0.5) - 0.25) < 0.075)
    alb = paint(alb, light, chev * 1.0)
    cy = y - 6.15
    crown = inside & (cy > -0.2) & (cy < 0.14 + 0.18 * (np.abs(np.cos(bx * np.pi / 0.32)) ** 6)) & (np.abs(bx) < 0.38)
    alb = paint(alb, GOLD, crown * 1.0)
    hgt = np.where(inside, 0.9 + 0.1 * np.cos(bx * 9.0), hgt)
    sh = ndimage.shift(inside.astype(float), (5, 4), order=0)
    sh = blur(sh, 3, "nearest") * (~inside)
    alb *= (1 - 0.3 * sh)[..., None]
    surface("Keep" + team, alb, hgt, 4.0, nsize=(512, 320))


if __name__ == "__main__":
    cliff()
    rock()
    for t in ("Blue", "Red"):
        keep(t)
