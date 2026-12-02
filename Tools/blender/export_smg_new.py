"""Decimate the new SMG and export it in the same pose as the current one.

Barrel along Blender -Y, grip at the origin, length 0.5 m. The body collapses
to 2000 triangles. The trigger is already small and keeps its own texture.
"""
import math
import os

import bpy
import bmesh
import numpy as np
from mathutils import Matrix, Vector

src = r"C:\Users\joepi\Downloads\smg new.glb"
out_dir = r"C:\Users\joepi\Repos\HD2\Assets\Models\SMG"
preview_dir = r"C:\Users\joepi\Repos\HD2\Tools\blender\smg_preview"
target_tris = 2000
os.makedirs(preview_dir, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)

gun = next(o for o in bpy.data.objects if o.type == "MESH" and o.name == "gun")
trigger = next(o for o in bpy.data.objects if o.type == "MESH" and o.name == "trigger")
gun.name = "Smg"
trigger.name = "Trigger"


def weld(obj):
    bpy.ops.object.select_all(action="DESELECT")
    bpy.context.view_layer.objects.active = obj
    obj.select_set(True)
    mesh = obj.data
    mesh.transform(obj.matrix_world)
    obj.matrix_world = Matrix.Identity(4)
    mesh.update()
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.mesh.remove_doubles(threshold=0.0001)
    bpy.ops.mesh.fill_holes(sides=8)
    bpy.ops.object.mode_set(mode="OBJECT")
    return mesh


gun_mesh = weld(gun)
trigger_mesh = weld(trigger)

gun_mesh.calc_loop_triangles()
before = len(gun_mesh.loop_triangles)
bpy.ops.object.select_all(action="DESELECT")
bpy.context.view_layer.objects.active = gun
gun.select_set(True)
mod = gun.modifiers.new(name="Decimate", type="DECIMATE")
mod.decimate_type = "COLLAPSE"
mod.ratio = min(1.0, target_tris / max(1, before))
mod.use_collapse_triangulate = True
bpy.ops.object.modifier_apply(modifier=mod.name)
for mesh in (gun_mesh, trigger_mesh):
    for poly in mesh.polygons:
        poly.use_smooth = True

gun_mesh.calc_loop_triangles()
trigger_mesh.calc_loop_triangles()
bm = bmesh.new()
bm.from_mesh(gun_mesh)
open_edges = sum(1 for edge in bm.edges if edge.is_boundary)
bm.free()
print("TRIS", before, "->", len(gun_mesh.loop_triangles), "TRIGGER", len(trigger_mesh.loop_triangles), "OPEN", open_edges)

# Barrel is the thin end on +X. -90 Z swings +X onto -Y. Up stays +Z.
turn = Matrix.Rotation(math.radians(-90), 4, "Z")
for mesh in (gun_mesh, trigger_mesh):
    mesh.transform(turn)
    mesh.update()
bpy.context.view_layer.update()
length = gun.dimensions.y
print("LENGTH", round(length, 4))
scale = 0.50 / length
grow = Matrix.Diagonal((scale, scale, scale, 1.0))
for mesh in (gun_mesh, trigger_mesh):
    mesh.transform(grow)
    mesh.update()
bpy.context.view_layer.update()

world = np.array([tuple(v.co) for v in gun_mesh.vertices])
min_z = float(world[:, 2].min())
span_z = float(world[:, 2].max() - min_z)
grip_verts = world[world[:, 2] <= min_z + span_z * 0.30]
grip = Vector(grip_verts.mean(axis=0))
print("GRIP", [round(float(v), 4) for v in grip], "count", len(grip_verts))
shift = Matrix.Translation(-grip)
for mesh in (gun_mesh, trigger_mesh):
    mesh.transform(shift)
    mesh.update()
bpy.context.view_layer.update()

world = np.array([tuple(v.co) for v in gun_mesh.vertices])
min_y = float(world[:, 1].min())
span_y = float(world[:, 1].max() - min_y)
tip = world[world[:, 1] <= min_y + span_y * 0.02]
muzzle_point = Vector(tip.mean(axis=0))
print("DIM", [round(float(v), 4) for v in gun.dimensions])
print("BOUNDS", [round(float(v), 4) for v in world.min(0)], [round(float(v), 4) for v in world.max(0)])
print("MUZZLE", [round(float(v), 4) for v in muzzle_point])

bpy.ops.object.empty_add(type="PLAIN_AXES", location=muzzle_point)
muzzle = bpy.context.active_object
muzzle.name = "Muzzle"
muzzle.empty_display_size = 0.015
muzzle.parent = gun
trigger.parent = gun


def save_image(image, path, colorspace):
    image.colorspace_settings.name = colorspace
    image.filepath_raw = path
    image.file_format = "PNG"
    image.save()
    print("TEX", path, image.size[:])


def first_image(mesh):
    for mat in mesh.materials:
        if mat and mat.use_nodes:
            for node in mat.node_tree.nodes:
                if node.type == "TEX_IMAGE" and node.image:
                    return node.image
    return None


def downsample(image, limit):
    width, height = image.size
    pixels = np.array(image.pixels[:], dtype=np.float32).reshape((height, width, 4))
    while width > limit or height > limit:
        pixels = pixels[::2, ::2]
        height, width = pixels.shape[:2]
    if (width, height) == tuple(image.size):
        return image
    smaller = bpy.data.images.new(image.name + "_2k", width, height, alpha=True)
    smaller.pixels.foreach_set(pixels.reshape(-1))
    return smaller


base = first_image(gun_mesh)
trigger_image = first_image(trigger_mesh)
if base is None or trigger_image is None:
    raise SystemExit("missing base color")
base = downsample(base, 2048)
save_image(base, os.path.join(out_dir, "Smg_BaseColor.png"), "sRGB")
save_image(trigger_image, os.path.join(out_dir, "Smg_Trigger_BaseColor.png"), "sRGB")


def save_solid(name, path, rgba):
    size = 16
    image = bpy.data.images.new(name, size, size, alpha=True)
    pixels = np.tile(np.array(rgba, dtype=np.float32), size * size)
    image.pixels.foreach_set(pixels)
    save_image(image, path, "Non-Color")


save_solid("Smg_Normal", os.path.join(out_dir, "Smg_Normal.png"), (0.5, 0.5, 1.0, 1.0))
save_solid("Smg_Metallic", os.path.join(out_dir, "Smg_Metallic.png"), (0.0, 0.0, 0.0, 0.35))

bpy.ops.object.select_all(action="DESELECT")
gun.select_set(True)
trigger.select_set(True)
muzzle.select_set(True)
bpy.context.view_layer.objects.active = gun
bpy.ops.export_scene.fbx(
    filepath=os.path.join(out_dir, "Smg.fbx"),
    use_selection=True,
    apply_scale_options="FBX_SCALE_ALL",
    axis_forward="-Z",
    axis_up="Y",
    object_types={"MESH", "EMPTY"},
    mesh_smooth_type="FACE",
    use_mesh_modifiers=True,
    add_leaf_bones=False,
    path_mode="STRIP",
    embed_textures=False,
)
print("EXPORTED")

scene = bpy.context.scene
scene.render.engine = "BLENDER_WORKBENCH"
scene.render.resolution_x = 640
scene.render.resolution_y = 480
scene.display.shading.light = "STUDIO"
scene.display.shading.color_type = "TEXTURE"
scene.view_settings.view_transform = "Standard"

cam_data = bpy.data.cameras.new("Preview")
cam_data.type = "ORTHO"
cam_data.ortho_scale = 0.7
cam = bpy.data.objects.new("PreviewCam", cam_data)
bpy.context.collection.objects.link(cam)
scene.camera = cam


def render(name, location):
    center = Vector((0.0, -0.05, 0.08))
    cam.location = center + location
    direction = center - cam.location
    cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    scene.render.filepath = os.path.join(preview_dir, name)
    bpy.ops.render.render(write_still=True)


render("new_side.png", Vector((0.8, 0, 0)))
render("new_front.png", Vector((0, -0.8, 0)))
print("PREVIEWS")
