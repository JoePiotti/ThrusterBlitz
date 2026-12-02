"""Pose the rocket-launcher fist on the new SMG and export GripSmg.

The gun is the reduced Smg.fbx. The hand is the rocket launcher fist, in the
same pose the shotgun grip uses, wrapped around this gun's handle.
"""
import math
import os

import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

SMG = r"C:\Users\joepi\Repos\HD2\Assets\Models\SMG\Smg.fbx"
ROCKET = r"C:\Users\joepi\Repos\HD2\Assets\Models\Rocket\GripRocket.fbx"
OUT = r"C:\Users\joepi\Repos\HD2\Assets\Models\SMG\GripSmg.fbx"
PREVIEW = r"C:\Users\joepi\Repos\HD2\Tools\blender\smg_preview"
os.makedirs(PREVIEW, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=SMG)
gun_meshes = [o for o in bpy.context.scene.objects if o.type == "MESH"]
muzzle = next(o for o in bpy.context.scene.objects if o.type == "EMPTY" and o.name == "Muzzle")

bpy.ops.import_scene.fbx(filepath=ROCKET)
hand_meshes = [o for o in bpy.context.scene.objects if o.type == "MESH" and o.name.startswith("Hand_")]

# Same pose the rocket prefab applies to its Hand group.
pose = Matrix.Translation((0.0, -0.113, 0.0)) @ Euler((math.radians(-90), 0.0, 0.0), "XYZ").to_matrix().to_4x4()


def world_co(obj):
    return np.array([tuple(obj.matrix_world @ v.co) for v in obj.data.vertices], dtype=np.float64)


def bake(obj, points):
    for i, v in enumerate(obj.data.vertices):
        v.co = Vector(points[i])
    obj.matrix_world = Matrix.Identity(4)
    obj.data.update()


for obj in hand_meshes:
    baked = np.array([tuple(pose @ obj.matrix_world @ v.co) for v in obj.data.vertices], dtype=np.float64)
    bake(obj, baked)

gun_pts = np.vstack([world_co(o) for o in gun_meshes])
# The magazine is the low end of the gun. Its Y is the handle, not the receiver behind it.
handle = gun_pts[gun_pts[:, 2] < 0.02]
if len(handle) < 20:
    raise SystemExit("handle verts " + str(len(handle)))
grip_center = handle.mean(0)
print("HANDLE", "n", len(handle), "min", np.round(handle.min(0), 3), "max", np.round(handle.max(0), 3), "mean", np.round(grip_center, 3))

palm = next(o for o in hand_meshes if o.name == "Hand_hand_palm")
palm_c = world_co(palm).mean(0)
finger = np.vstack([
    world_co(o) for o in hand_meshes
    if "palm" not in o.name and "thumb" not in o.name and "thum" not in o.name
]).mean(0)
thumb = np.vstack([
    world_co(o) for o in hand_meshes
    if "thumb" in o.name or "thum" in o.name
]).mean(0)

to_fingers = finger - palm_c
to_thumb = thumb - palm_c
to_fingers = to_fingers / np.linalg.norm(to_fingers)
to_thumb = to_thumb - to_fingers * np.dot(to_thumb, to_fingers)
to_thumb = to_thumb / np.linalg.norm(to_thumb)
grip_axis = np.cross(to_fingers, to_thumb)
grip_axis = grip_axis / np.linalg.norm(grip_axis)

# Fist closes around grip_axis. Point that axis down the handle (-Z) and the wrist back (+Y).
want_back = np.array([0.0, 1.0, 0.0])
want_down = np.array([0.0, 0.0, -1.0])
back = -to_fingers
src = Matrix((Vector(back), Vector(grip_axis), Vector(np.cross(back, grip_axis)))).transposed()
dst = Matrix((Vector(want_back), Vector(want_down), Vector(np.cross(want_back, want_down)))).transposed()
rot = (dst @ src.inverted()).to_4x4()

hand_pts = np.vstack([world_co(o) for o in hand_meshes])
span = float(np.max(hand_pts.max(0) - hand_pts.min(0)))
scale = 0.20 / max(span, 0.001)
print("SPAN", round(span, 3), "SCALE", round(float(scale), 3))

# The wrist pulls the mesh centroid out of the fist. Use the opening instead.
center = (palm_c + finger) * 0.5
target = np.array([0.0, float(grip_center[1]), 0.045])
print("TARGET", np.round(target, 3))


def place_hand(points):
    out = []
    for p in points:
        q = Vector((p - center) * scale)
        q = rot @ q
        out.append(np.array(q) + target)
    return np.array(out)


for obj in hand_meshes:
    bake(obj, place_hand(world_co(obj)))

placed = np.vstack([world_co(o) for o in hand_meshes])
palm_box = world_co(palm)
finger_box = np.vstack([
    world_co(o) for o in hand_meshes
    if "palm" not in o.name and "thumb" not in o.name and "thum" not in o.name
])
thumb_box = np.vstack([
    world_co(o) for o in hand_meshes
    if "thumb" in o.name or "thum" in o.name
])
print("PLACED", np.round(placed.min(0), 3), np.round(placed.max(0), 3))
print("PALM", np.round(palm_box.min(0), 3), np.round(palm_box.max(0), 3))
print("FINGERS", np.round(finger_box.min(0), 3), np.round(finger_box.max(0), 3))
print("THUMB", np.round(thumb_box.min(0), 3), np.round(thumb_box.max(0), 3))
print("HANDLE", np.round(handle.min(0), 3), np.round(handle.max(0), 3))

keep = set(gun_meshes + hand_meshes + [muzzle])
for obj in keep:
    world = obj.matrix_world.copy()
    obj.parent = None
    obj.matrix_world = world
for obj in list(bpy.data.objects):
    if obj in keep or obj.type not in {"MESH", "EMPTY"}:
        continue
    bpy.data.objects.remove(obj, do_unlink=True)

palm_c = world_co(palm).mean(0)
finger = np.vstack([world_co(o) for o in hand_meshes if "palm" not in o.name]).mean(0)
back_dir = palm_c - finger
back_dir = back_dir / np.linalg.norm(back_dir)
wrist_co = palm_c + back_dir * 0.04

root = bpy.data.objects.new("GripSmg", None)
gun = bpy.data.objects.new("Gun", None)
hand = bpy.data.objects.new("Hand", None)
for empty in (root, gun, hand):
    bpy.context.collection.objects.link(empty)


def parent_keep(child, parent):
    world = child.matrix_world.copy()
    child.parent = parent
    child.matrix_world = world


for obj in gun_meshes:
    parent_keep(obj, gun)
parent_keep(muzzle, root)
for obj in hand_meshes:
    parent_keep(obj, hand)
parent_keep(gun, root)
parent_keep(hand, root)

wrist = bpy.data.objects.new("Wrist", None)
wrist.empty_display_type = "PLAIN_AXES"
wrist.empty_display_size = 0.03
bpy.context.collection.objects.link(wrist)
wrist.location = Vector(wrist_co)
bpy.context.view_layer.update()
parent_keep(wrist, root)
print("WRIST", tuple(round(float(v), 4) for v in wrist_co))
print("MUZZLE", tuple(round(float(v), 4) for v in muzzle.matrix_world.translation))

bpy.ops.object.select_all(action="DESELECT")
for obj in (root, gun, hand, muzzle, wrist):
    obj.select_set(True)
for obj in gun_meshes + hand_meshes:
    obj.select_set(True)
bpy.context.view_layer.objects.active = root
bpy.ops.export_scene.fbx(
    filepath=OUT,
    use_selection=True,
    object_types={"MESH", "EMPTY"},
    apply_scale_options="FBX_SCALE_ALL",
    axis_forward="-Z",
    axis_up="Y",
    mesh_smooth_type="FACE",
    add_leaf_bones=False,
    bake_anim=False,
    path_mode="AUTO",
    embed_textures=False,
)
print("EXPORTED", OUT)

scene = bpy.context.scene
scene.render.engine = "BLENDER_WORKBENCH"
scene.render.resolution_x = 900
scene.render.resolution_y = 900
scene.display.shading.light = "STUDIO"
scene.display.shading.color_type = "MATERIAL"
scene.view_settings.view_transform = "Standard"

cam_data = bpy.data.cameras.new("Preview")
cam_data.type = "ORTHO"
cam_data.ortho_scale = 0.42
cam = bpy.data.objects.new("PreviewCam", cam_data)
bpy.context.collection.objects.link(cam)
scene.camera = cam

views = {
    "grip_side": ((0.7, 0.02, 0.08), (0.0, 0.02, 0.08)),
    "grip_rear": ((0.0, 0.7, 0.08), (0.0, 0.02, 0.08)),
    "grip_top": ((0.0, 0.02, 0.7), (0.0, 0.02, 0.08)),
}
for name, (loc, look) in views.items():
    cam.location = Vector(loc)
    direction = Vector(look) - Vector(loc)
    cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    scene.render.filepath = os.path.join(PREVIEW, name + ".png")
    bpy.ops.render.render(write_still=True)
    print("RENDER", name)
