"""Copies ./out textures into Assets/Materials/RoswellLook/Textures with .meta files and writes
URP Lit materials RL_<Name>.mat. GUIDs come from the names, so rebuilding keeps scene links.
Emission maps light the material (glowing alien parts, neon); albedo alpha cuts out the
overlays (scorch, skid)."""
import os
import shutil
import hashlib
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(HERE, "out")
DST = os.path.join(REPO, "Assets", "Materials", "RoswellLook")
TEX = os.path.join(DST, "Textures")
os.makedirs(TEX, exist_ok=True)
META = open(os.path.join(HERE, "..", "medieval_look", "texmeta.txt")).read()
MAT = open(os.path.join(HERE, "..", "shootout_look", "mattemplate.txt")).read()


def stable_guid(name):
    return hashlib.md5(("HD2/Roswell/" + name).encode()).hexdigest()


def tex_meta(guid, srgb, normal, size, clamp):
    m = META.replace("guid: GUID", "guid: " + guid)
    m = m.replace("sRGBTexture: 1", "sRGBTexture: %d" % (1 if srgb else 0))
    m = m.replace("textureType: 0", "textureType: %d" % (1 if normal else 0))
    m = m.replace("maxTextureSize: 2048", "maxTextureSize: %d" % size)
    m = m.replace("filterMode: 1", "filterMode: 2").replace("aniso: 1", "aniso: 4")
    if clamp:
        m = m.replace("wrapU: 0", "wrapU: 1").replace("wrapV: 0", "wrapV: 1")
    return m


# Textures laid out once over a face, never repeated: clamp so the edges don't bleed.
CLAMPED = {"Scorch", "FlagBlue", "FlagRed", "PadBlue", "PadRed", "Hub", "Dish", "DinerSign",
           "SignAirfield", "SignRestricted", "ArmyStar", "Grille", "Windshield"}

guids = {}
for f in sorted(os.listdir(OUT)):
    if not f.endswith(".png"):
        continue
    name = f[:-4]
    base, kind = name.rsplit("_", 1)
    g = stable_guid(name)
    guids[name] = g
    shutil.copy(os.path.join(OUT, f), os.path.join(TEX, f))
    w, h = Image.open(os.path.join(OUT, f)).size
    normal = kind == "Normal"
    srgb = kind != "Normal"
    open(os.path.join(TEX, f + ".meta"), "w").write(tex_meta(g, srgb, normal, max(w, h), base in CLAMPED))


def ref(g):
    return "{fileID: 2800000, guid: %s, type: 3}" % g if g else "{fileID: 0}"


def material(name, tex=None, smooth=0.15, bump=1.0, cull=2, metallic=0.0, glow=0.0, clip=False, tile=1.0):
    tex = tex or name
    kw = ["_NORMALMAP"]
    emis = guids.get(tex + "_Emission")
    if emis and glow > 0:
        kw.append("_EMISSION")
    if clip:
        kw.append("_ALPHATEST_ON")
    m = MAT.replace("NAME", "RL_" + name)
    m = m.replace("KEYWORDS", "\n".join("  - " + k for k in sorted(kw)))
    m = m.replace("TILE", "%g" % tile)
    m = m.replace("BASEMAP", ref(guids[tex + "_Albedo"])).replace("BUMPMAP", ref(guids[tex + "_Normal"]))
    m = m.replace("MASKMAP", ref(None)).replace("EMISMAP", ref(emis if glow > 0 else None))
    m = m.replace("DETAILMAP", ref(None)).replace("DETAILNORMAL", ref(None))
    m = m.replace("DETAILSX", "1").replace("DETAILSY", "1")
    m = m.replace("EMISCOLOR", "{r: %g, g: %g, b: %g, a: 1}" % (glow, glow, glow))
    m = m.replace("BUMPSCALE", str(bump)).replace("SMOOTH", str(smooth))
    m = m.replace("LIGHTMAPFLAGS", "2" if glow > 0 else "4").replace("_Cull: 2", "_Cull: %d" % cull)
    m = m.replace("_Metallic: 0", "_Metallic: %g" % metallic)
    if clip:
        m = m.replace("_AlphaClip: 0", "_AlphaClip: 1").replace("_Cutoff: 0.5", "_Cutoff: 0.5")
        m = m.replace("RenderType: Opaque", "RenderType: TransparentCutout")
        m = m.replace("m_CustomRenderQueue: -1", "m_CustomRenderQueue: 2450")
    if cull == 0:
        m = m.replace("m_DoubleSidedGI: 0", "m_DoubleSidedGI: 1")
    open(os.path.join(DST, "RL_" + name + ".mat"), "w").write(m)
    open(os.path.join(DST, "RL_" + name + ".mat.meta"), "w").write(
        "fileFormatVersion: 2\nguid: %s\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 2100000\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
        % stable_guid("mat/" + name))


material("Sand", smooth=0.08, bump=0.8, tile=1 / 6.0)
material("Scorch", smooth=0.3, glow=1.0, clip=True)
material("Skid", smooth=0.15, glow=1.0, clip=True)
material("RockWall", smooth=0.08)
material("WallCap", smooth=0.1)
material("Concrete", smooth=0.1)
material("Slab", smooth=0.25)
material("HangarFloor", smooth=0.25)
material("TarRoof", smooth=0.05)
material("Hazard", smooth=0.25)
material("Corrugated", smooth=0.45, metallic=0.5)
material("HangarIn", smooth=0.35, metallic=0.3)
material("DiamondPlate", smooth=0.5, metallic=0.6)
material("Steel", smooth=0.35, metallic=0.3)
material("SteelWhite", smooth=0.35, metallic=0.2)
material("RadarLeg", smooth=0.35, metallic=0.2)
material("Dish", smooth=0.4, metallic=0.2, cull=0)
material("DinerOut", smooth=0.6, metallic=0.2)
material("DinerIn", smooth=0.3)
material("Checker", smooth=0.6)
material("Ceiling", smooth=0.1)
material("Formica", smooth=0.6)
material("Crate", smooth=0.1)
material("Planks", smooth=0.1)
material("Canvas", smooth=0.05)
material("Sandbags", smooth=0.05)
material("Army", smooth=0.2)
material("ArmyStar", smooth=0.2, clip=True)
material("Grille", smooth=0.3)
material("Windshield", smooth=0.8)
material("Tread", smooth=0.1)
material("Tire", smooth=0.1)
material("Hub", smooth=0.25)
material("AlienHull", smooth=0.7, metallic=0.6, glow=1.5)
material("AlienRim", smooth=0.7, metallic=0.5, glow=2.0)
material("AlienInside", smooth=0.4, metallic=0.3, glow=1.6)
material("DinerSign", smooth=0.4, glow=2.2)
material("SignAirfield", smooth=0.2)
material("SignRestricted", smooth=0.2)
material("Pole", smooth=0.1)
for t in ("Blue", "Red"):
    material("Band" + t, smooth=0.35)
    material("Tank" + t, smooth=0.35, metallic=0.2)
    material("Flag" + t, smooth=0.15, cull=0)
    material("Pad" + t, smooth=0.15)
print("materials written to", DST)
