"""Copies ./out textures into Assets/Materials/MedievalLook/Textures with .meta files and writes
URP Lit materials MV_<Name>.mat. GUIDs come from the names, so rebuilding keeps scene links."""
import os, shutil, hashlib
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(HERE, "out")
DST = os.path.join(REPO, "Assets", "Materials", "MedievalLook")
TEX = os.path.join(DST, "Textures")
os.makedirs(TEX, exist_ok=True)
META = open(os.path.join(HERE, "texmeta.txt")).read()
MAT = open(os.path.join(HERE, "..", "shootout_look", "mattemplate.txt")).read()


def stable_guid(name):
    return hashlib.md5(("HD2/Medieval/" + name).encode()).hexdigest()


def tex_meta(guid, srgb, normal, size):
    m = META.replace("guid: GUID", "guid: " + guid)
    m = m.replace("sRGBTexture: 1", "sRGBTexture: %d" % (1 if srgb else 0))
    m = m.replace("textureType: 0", "textureType: %d" % (1 if normal else 0))
    m = m.replace("maxTextureSize: 2048", "maxTextureSize: %d" % size)
    m = m.replace("filterMode: 1", "filterMode: 2").replace("aniso: 1", "aniso: 4")
    return m


guids = {}
for f in sorted(os.listdir(OUT)):
    if not (f.endswith("_Albedo.png") or f.endswith("_Normal.png")):
        continue
    name = f[:-4]
    g = stable_guid(name)
    guids[name] = g
    shutil.copy(os.path.join(OUT, f), os.path.join(TEX, f))
    w, h = Image.open(os.path.join(OUT, f)).size
    normal = name.endswith("_Normal")
    srgb = name.endswith("_Albedo") and "Detail" not in name
    open(os.path.join(TEX, f + ".meta"), "w").write(tex_meta(g, srgb, normal, max(w, h)))


def ref(g):
    return "{fileID: 2800000, guid: %s, type: 3}" % g if g else "{fileID: 0}"


def material(name, tex=None, smooth=0.15, bump=1.0, detail=None, detail_scale=(1, 1), cull=2):
    tex = tex or name
    kw = ["_NORMALMAP"]
    if detail:
        kw.append("_DETAIL_MULX2")
    m = MAT.replace("NAME", "MV_" + name)
    m = m.replace("KEYWORDS", "\n".join("  - " + k for k in sorted(kw)))
    m = m.replace("TILE", "1")
    m = m.replace("BASEMAP", ref(guids[tex + "_Albedo"])).replace("BUMPMAP", ref(guids[tex + "_Normal"]))
    m = m.replace("MASKMAP", ref(None)).replace("EMISMAP", ref(None))
    m = m.replace("DETAILMAP", ref(guids[detail + "_Albedo"] if detail else None))
    m = m.replace("DETAILNORMAL", ref(guids[detail + "_Normal"] if detail else None))
    m = m.replace("DETAILSX", str(detail_scale[0])).replace("DETAILSY", str(detail_scale[1]))
    m = m.replace("EMISCOLOR", "{r: 0, g: 0, b: 0, a: 1}")
    m = m.replace("BUMPSCALE", str(bump)).replace("SMOOTH", str(smooth))
    m = m.replace("LIGHTMAPFLAGS", "4").replace("_Cull: 2", "_Cull: %d" % cull)
    if cull == 0:
        m = m.replace("m_DoubleSidedGI: 0", "m_DoubleSidedGI: 1")
    open(os.path.join(DST, "MV_" + name + ".mat"), "w").write(m)
    open(os.path.join(DST, "MV_" + name + ".mat.meta"), "w").write(
        "fileFormatVersion: 2\nguid: %s\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 2100000\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
        % stable_guid("mat/" + name))


material("CastleStone", smooth=0.12)
material("Flagstone", smooth=0.12)
material("Cobble", smooth=0.2)
for t in ("Blue", "Red"):
    material("Rampart" + t, smooth=0.1)
    material("Roof" + t, smooth=0.35)
    material("Band" + t, smooth=0.3)
    material("Flag" + t, smooth=0.2, cull=0)
material("Planks", smooth=0.18)
material("Boards", smooth=0.15)
material("TimberPlaster", smooth=0.1)
material("Beam", smooth=0.15)
material("Grass", smooth=0.08, bump=0.8)
material("Finish", smooth=0.2, bump=0.6)
# Fortress only (gen_fortress.py)
material("Cliff", smooth=0.1)
material("Rock", smooth=0.12)
for t in ("Blue", "Red"):
    material("Keep" + t, smooth=0.1)
print("materials written to", DST)
