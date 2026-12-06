"""FINISH banner for the end of the payload tracks (Tools/HD2/Add Storybook Medieval Decor).
Writes out/Finish_Albedo.png and out/Finish_Normal.png; run build_assets.py afterwards.

The texture holds two copies of the banner: the top half is the face that looks up the
tracks (Red shield on the left, where the Red track is), the bottom half is the back,
seen from the bases, with the shields swapped so each still sits over its own track.
Within each half the bottom TEETH of v is the row of hanging points; the mesh in
Hd2MedievalLook.cs cuts the same number of points (POINTS).
"""
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from gen import C, uv, fill, paint, noise, surface, TEAM, GOLD

W, HALF = 2304, 512
POINTS = 14          # hanging points along the bottom, must match FinishPoints in the C# tool
TEETH = 0.18         # share of each half taken by the points
PARCHMENT = C("efe0b6")
INK = C("4a2414")
TRIM = C("6b3a1f")
FONT = "C:/Windows/Fonts/CENTAUR.TTF"


def text_mask(word, w, h, size, stroke):
    img = Image.new("L", (w, h), 0)
    d = ImageDraw.Draw(img)
    font = ImageFont.truetype(FONT, size)
    box = d.textbbox((0, 0), word, font=font, stroke_width=stroke)
    x = (w - (box[2] - box[0])) / 2 - box[0]
    y = (h - (box[3] - box[1])) / 2 - box[1]
    d.text((x, y), word, font=font, fill=255, stroke_width=stroke, stroke_fill=255)
    return np.asarray(img, dtype=np.float64) / 255.0


def shield(u, v, cx, cy, team):
    """Heater shield in team colours with a gold rim and chevron; returns (albedo, mask)."""
    col, dark, light = TEAM[team]
    x = (u - cx) * (W / HALF)  # square units
    y = v - cy
    w = 0.21
    body = (np.abs(x) < w) & (y < 0.25) & (y > -0.3) & \
        ((y > 0) | (np.abs(x) < w * np.sqrt(np.clip(1 - (y / -0.3) ** 2, 0, 1)) + 0.0))
    inner = (np.abs(x) < w - 0.035) & (y < 0.215) & (y > -0.255) & \
        ((y > 0) | (np.abs(x) < (w - 0.035) * np.sqrt(np.clip(1 - (y / -0.255) ** 2, 0, 1))))
    chev = (np.abs(y + np.abs(x) * 0.9 + 0.02) < 0.045) & inner
    alb = np.zeros(u.shape + (3,)) + GOLD
    alb = paint(alb, col, inner * 1.0)
    alb = paint(alb, light, (inner & (y > 0.12)) * 0.35)
    alb = paint(alb, GOLD, chev * 1.0)
    return alb, body.astype(np.float64)


def half(back):
    u, v = uv(W, HALF)  # v = 0 at the bottom
    alb = fill(HALF, W, PARCHMENT)
    weave = noise(W, HALF, 40, 401, 3)
    blot = noise(W, HALF, 6, 402, 4)
    alb *= (0.93 + 0.08 * weave)[..., None]
    alb = paint(alb, C("d9c08a"), np.clip((blot - 0.62) * 2.2, 0, 1) * 0.5)

    body = v >= TEETH
    bv = (v - TEETH) / (1 - TEETH)  # 0..1 over the cloth body
    # gold border with a dark trim line inside it
    bx = np.minimum(u, 1 - u) * (W / (HALF * (1 - TEETH)))
    by = np.minimum(bv, 1 - bv)
    edge = np.minimum(bx, by)
    alb = paint(alb, GOLD, (edge < 0.05) * body)
    alb = paint(alb, TRIM, ((edge > 0.05) & (edge < 0.065)) * body)

    # chequered finish bands (two rows of square checks) under the top and above the bottom border
    row = 0.05  # body heights per check row
    cell = row * HALF * (1 - TEETH) / W  # the same size across, in u
    for b0 in (0.785, 0.115):
        inside = (bv >= b0) & (bv < b0 + 2 * row) & (u > 0.165) & (u < 0.835)
        check = ((np.floor(u / cell) + np.floor((bv - b0) / row)) % 2) == 0
        alb = paint(alb, INK, (inside & check & body) * 1.0)
        alb = paint(alb, C("fbf1d4"), (inside & ~check & body) * 1.0)
        rim = inside & ((bv - b0 < 0.008) | (b0 + 2 * row - bv < 0.008))
        alb = paint(alb, TRIM, (rim & body) * 1.0)

    # FINISH: gold outline, then ink letters
    bh = int(HALF * (1 - TEETH))  # image rows of the cloth body (rows run top down)
    th = int(bh * 0.5)
    y0 = (bh - th) // 2
    for stroke, color in ((14, GOLD), (5, TRIM), (2, INK)):
        m = np.zeros((HALF, W))
        m[y0:y0 + th] = text_mask("FINISH", W, th, int(th * 0.92), stroke)
        alb = paint(alb, color, m)

    # team shields at the ends, each over its own track
    left, right = ("Blue", "Red") if back else ("Red", "Blue")
    for cx, team in ((0.085, left), (0.915, right)):
        a, m = shield(u, v, cx, TEETH + (1 - TEETH) * 0.5, team)
        alb = paint(alb, a, m)

    # hanging points: team colour on each half (the mesh cuts the shapes)
    k = u * POINTS
    team_left, team_right = left, right
    teeth = v < TEETH
    tcol = np.where((u < 0.5)[..., None], TEAM[team_left][0], TEAM[team_right][0])
    tip = np.abs((k % 1.0) - 0.5) * 2  # 0 in the middle of each point
    alb = paint(alb, tcol, teeth)
    alb = paint(alb, GOLD, (teeth & ((v < TEETH * tip + 0.03) | (v > TEETH - 0.025))) * 1.0)

    hgt = weave * 0.25 + (edge < 0.05) * body * 0.4
    return alb, hgt


if __name__ == "__main__":
    fa, fh = half(False)
    ba, bh = half(True)
    alb = np.concatenate([fa, ba], axis=0)  # front on top of the image = upper v
    hgt = np.concatenate([fh, bh], axis=0)
    surface("Finish", alb, hgt, 2.0, nsize=(1152, 512), wrap=False)
    print("finish banner written")
