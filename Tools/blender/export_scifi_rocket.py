"""Line the 3-part sci-fi rocket up with the gripped launcher.

The tube points the opposite way from the launcher already in the grip
prefab. A 180 degree yaw puts the trigger back in the fist. The source
launcher is about 5.4k triangles, which is fine on a held gun, so it is
kept whole. Textures are written beside the other rocket skins.
"""
import math
import os

import bpy
from mathutils import Matrix

SRC = r"C:\Users\joepi\Downloads\rocket launcher scifi 3 parts.glb"
OUT = r"C:\Users\joepi\Repos\HD2\Assets\Models\Rocket\ScifiRocket.fbx"
TEX = r"C:\Users\joepi\Repos\HD2\Assets\Models\Rocket\Textures"
# Only cut a part that is far past what a held gun needs.
TARGET = {"launcher": 8000}

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)

meshes = [o for o in bpy.data.objects if o.type == "MESH"]
bpy.ops.object.select_all(action="DESELECT")
for obj in meshes:
    obj.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
bpy.ops.object.parent_clear(type="CLEAR_KEEP_TRANSFORM")
for obj in meshes:
    bpy.context.view_layer.objects.active = obj
    mesh = obj.data
    mesh.transform(obj.matrix_world)
    obj.matrix_world = Matrix.Identity(4)
    mesh.transform(Matrix.Rotation(math.radians(180), 4, "Z"))
    mesh.update()

for obj in meshes:
    mesh = obj.data
    mesh.calc_loop_triangles()
    before = len(mesh.loop_triangles)
    target = TARGET.get(obj.name)
    if target is not None and before > target:
        bpy.context.view_layer.objects.active = obj
        obj.select_set(True)
        mod = obj.modifiers.new(name="Decimate", type="DECIMATE")
        mod.decimate_type = "COLLAPSE"
        mod.ratio = target / before
        mod.use_collapse_triangulate = True
        bpy.ops.object.modifier_apply(modifier=mod.name)
    for poly in mesh.polygons:
        poly.use_smooth = True
    mesh.calc_loop_triangles()
    xs = [v.co.x for v in mesh.vertices]
    print("PART", obj.name, "TRIS", before, "->", len(mesh.loop_triangles), "UV", len(mesh.uv_layers), "X", round(min(xs), 3), round(max(xs), 3))

os.makedirs(TEX, exist_ok=True)
saved = set()
for obj in meshes:
    for mat in obj.data.materials:
        if mat is None or not mat.use_nodes:
            continue
        for node in mat.node_tree.nodes:
            if node.type != "TEX_IMAGE" or node.image is None:
                continue
            image = node.image
            path = os.path.join(TEX, "rocket_" + obj.name.replace(" ", "_") + "_basecolor.png")
            if path in saved:
                continue
            image.colorspace_settings.name = "sRGB"
            image.filepath_raw = path
            image.file_format = "PNG"
            image.save()
            saved.add(path)
            print("TEX", path, image.size[:])

if len(saved) != 3:
    raise SystemExit("expected 3 skins, saved " + str(len(saved)))

bpy.ops.object.select_all(action="DESELECT")
for obj in meshes:
    obj.select_set(True)
bpy.context.view_layer.objects.active = meshes[0]
bpy.ops.export_scene.fbx(
    filepath=OUT,
    use_selection=True,
    object_types={"MESH"},
    apply_scale_options="FBX_SCALE_ALL",
    axis_forward="-Z",
    axis_up="Y",
    path_mode="AUTO",
    embed_textures=False,
    mesh_smooth_type="FACE",
    add_leaf_bones=False,
    bake_anim=False,
)
print("EXPORTED", OUT)
