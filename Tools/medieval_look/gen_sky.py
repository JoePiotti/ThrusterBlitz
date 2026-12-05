"""Storybook sky: a painted 360 panorama (equirectangular, for Skybox/Panoramic).
Bright blue gradient, puffy flat-bottomed cumulus with soft blue-grey undersides, a warm
sun glow, distant rolling hills and a far-off castle on the horizon.
Writes ../../Assets/Skybox/StorybookSky.png (+ .meta) and StorybookSky.mat.
Usage: python gen_sky.py [sun_u] [sun_elevation_deg]
"""
import os, sys, hashlib
import numpy as np
from PIL import Image
from scipy import ndimage

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
W, H = 4096, 2048
SUN_U = float(sys.argv[1]) if len(sys.argv) > 1 else 0.3
SUN_EL = float(sys.argv[2]) if len(sys.argv) > 2 else 45.0


def C(h):
    h = h.lstrip("#")
    return np.array([int(h[i:i + 2], 16) for i in (0, 2, 4)], dtype=np.float64) / 255.0


def paint(base, color, amount):
    amount = np.clip(amount, 0, 1)[..., None]
    return base * (1 - amount) + np.asarray(color) * amount


def noise1(n, cells, seed, octaves=4):
    r = np.random.default_rng(seed)
    out = np.zeros(n)
    amp = 1.0
    c = cells
    for _ in range(octaves):
        g = r.random(c)
        out += amp * ndimage.zoom(g, n / c, order=3, mode="grid-wrap")[:n]
        amp *= 0.5
        c *= 2
    out -= out.min()
    return out / out.max()


y, x = np.mgrid[0:H, 0:W].astype(np.float64)
u = (x + 0.5) / W
lat = (0.5 - (y + 0.5) / H) * 180.0  # +90 zenith, -90 nadir
lon = u * 360.0

ZENITH = C("3d8fe8")
MID = C("74b5f5")
HORIZON = C("d6efff")
t = np.clip(lat / 90.0, 0, 1)
sky = np.where((t < 0.25)[..., None],
               HORIZON + (MID - HORIZON) * (t / 0.25)[..., None] ** 0.8,
               MID + (ZENITH - MID) * np.clip((t - 0.25) / 0.75, 0, 1)[..., None] ** 0.9)

# sun glow
sun_lon = SUN_U * 360.0
dl = np.radians(((lon - sun_lon + 180) % 360) - 180)
cosang = np.sin(np.radians(lat)) * np.sin(np.radians(SUN_EL)) + \
    np.cos(np.radians(lat)) * np.cos(np.radians(SUN_EL)) * np.cos(dl)
ang = np.degrees(np.arccos(np.clip(cosang, -1, 1)))
sky = paint(sky, C("fff6dc"), np.exp(-ang / 18.0) * 0.55)
sky = paint(sky, C("fffdf2"), (ang < 2.2) * 1.0 + np.clip((3.0 - ang) / 0.8, 0, 1) * 0.0)

# clouds: clusters of round puffs (round as seen, so x is stretched by 1/cos(lat))
r = np.random.default_rng(7)
dens = np.zeros((H, W))
shade = np.zeros((H, W))
for _ in range(30):
    c_lon = r.uniform(0, 360)
    c_lat = r.uniform(14, 50) if r.random() < 0.85 else r.uniform(50, 68)
    size = r.uniform(5.0, 10.0) * (1.25 - c_lat / 120.0)
    n_puffs = r.integers(9, 16)
    base_lat = c_lat - size * 0.15
    for k in range(n_puffs):
        off = r.uniform(-1.0, 1.0)
        mid = 1.0 - abs(off)
        px = c_lon + off * 1.6 * size / np.cos(np.radians(c_lat))
        rad = size * (0.3 + 0.45 * mid) * r.uniform(0.8, 1.15)
        py = base_lat + rad * r.uniform(0.25, 0.75) + mid * size * 0.25
        stretch = 1.0 / np.cos(np.radians(py))
        # window
        y0 = int((0.5 - (py + rad * 1.3) / 180.0) * H)
        y1 = int((0.5 - (py - rad * 1.3) / 180.0) * H)
        xr = rad * 1.3 * stretch
        x0 = int((px - xr) / 360.0 * W)
        x1 = int((px + xr) / 360.0 * W)
        y0, y1 = max(0, y0), min(H, y1)
        if y1 <= y0:
            continue
        xs = np.arange(x0, x1) % W
        sub_lat = lat[y0:y1][:, xs]
        sub_lon = ((x[y0:y1][:, xs] + 0.5) / W) * 360.0
        dlon = ((sub_lon - px + 180) % 360 - 180) / stretch
        d = np.sqrt(dlon ** 2 + (sub_lat - py) ** 2) / rad
        puff = np.clip((1.0 - d) * 6.0, 0, 1)
        puff *= sub_lat > base_lat  # flat bottoms
        under = np.clip((py - sub_lat) / rad, 0, 1) * puff  # lower half of each puff is shaded
        dens[y0:y1, xs] = np.maximum(dens[y0:y1, xs], puff)
        shade[y0:y1, xs] = np.maximum(shade[y0:y1, xs], under * puff)
dens = ndimage.gaussian_filter(dens, 1.2)
shade = ndimage.gaussian_filter(shade, 6)
cloud = C("ffffff") * np.ones((H, W, 3))
cloud = paint(cloud, C("b9cdea"), shade * 0.85)
cloud = paint(cloud, C("fff3d6"), np.exp(-ang / 30.0) * 0.4)
sky = paint(sky, cloud, dens * 0.97)

# far hills and a castle on the horizon (only seen from high up, past the walls)
hill_far = 1.5 + 2.2 * noise1(W, 9, 11) + 0.6 * noise1(W, 40, 12)
hill_near = 0.2 + 1.8 * noise1(W, 6, 13) ** 1.4 + 0.4 * noise1(W, 30, 14)
cx = int(W * ((SUN_U + 0.5) % 1.0))
castle = np.zeros(W)
for (off, w, h) in ((0, 70, 3.2), (-60, 22, 4.6), (60, 22, 4.6), (-20, 14, 5.4), (25, 16, 5.0)):
    lo, hi = cx + off - w // 2, cx + off + w // 2
    idx = np.arange(lo, hi) % W
    castle[idx] = np.maximum(castle[idx], h)
far = lat < np.maximum(hill_far, castle)[None, :]
sky = paint(sky, C("8fbcd6"), far * 1.0)
near = lat < hill_near[None, :]
sky = paint(sky, C("5fa86a"), near * 1.0)
sky = paint(sky, C("4f8f58"), (lat < hill_near[None, :] - 0.8) * 0.6)
ground = lat < 0
sky = paint(sky, C("4b8a4c"), ground * 1.0)

img = Image.fromarray((np.clip(sky, 0, 1) * 255).astype(np.uint8), "RGB")
dst = os.path.join(REPO, "Assets", "Skybox")
img.save(os.path.join(dst, "StorybookSky.png"))
Image.fromarray((np.clip(sky, 0, 1) * 255).astype(np.uint8)).resize((1024, 512)).save(os.path.join(HERE, "out", "sky_preview.png"))

guid_tex = hashlib.md5(b"HD2/Medieval/StorybookSkyTex").hexdigest()
guid_mat = hashlib.md5(b"HD2/Medieval/StorybookSkyMat").hexdigest()
meta = open(os.path.join(HERE, "texmeta.txt")).read().replace("guid: GUID", "guid: " + guid_tex)
meta = meta.replace("maxTextureSize: 2048", "maxTextureSize: 4096").replace("enableMipMap: 1", "enableMipMap: 0")
meta = meta.replace("wrapU: 0", "wrapU: 0").replace("wrapV: 0", "wrapV: 1")
open(os.path.join(dst, "StorybookSky.png.meta"), "w").write(meta)
mat = open(os.path.join(dst, "KlippadDawn.mat")).read()
import re
mat = mat.replace("KlippadDawn", "StorybookSky")
mat = re.sub(r"(_MainTex:\s*\n\s*m_Texture: )\{[^}]*\}", r"\g<1>{fileID: 2800000, guid: %s, type: 3}" % guid_tex, mat)
mat = re.sub(r"_Tint: \{[^}]*\}", "_Tint: {r: 0.5, g: 0.5, b: 0.5, a: 0.5}", mat)
open(os.path.join(dst, "StorybookSky.mat"), "w").write(mat)
open(os.path.join(dst, "StorybookSky.mat.meta"), "w").write(
    "fileFormatVersion: 2\nguid: %s\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 2100000\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n" % guid_mat)
print("sky written")
