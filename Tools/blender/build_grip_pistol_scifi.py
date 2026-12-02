"""Reduce the sci-fi pistol and build the gripped prefab plus the held guns.

Barrel along Blender -Y, same as the current grip pistol. The held left and
right guns stay gun-only. GripPistol.fbx adds the rocket-launcher fist, a
wrist, and a muzzle where the flash comes from.
"""
import math
import os

import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

SRC = r"C:\Users\joepi\Downloads\pistol scifi 2 parts.glb"
ROCKET = r"C:\Users\joepi\Repos\HD2\Assets\Models\Rocket\GripRocket.fbx"
OUT_DIR = r"C:\Users\joepi\Repos\HD2\Assets\Models\Pistol"
GRIP = os.path.join(OUT_DIR, "GripPistol.fbx")
LEFT = os.path.join(OUT_DIR, "GripPistolLeft.fbx")
RIGHT = os.path.join(OUT_DIR, "GripPistolRight.fbx")
TARGET = 3800

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)
parts = [o for o in bpy.context.scene.objects if o.type == "MESH"]
bpy.ops.object.select_all(action="DESELECT")
for obj in parts:
    obj.select_set(True)
bpy.context.view_layer.objects.active = parts[0]
bpy.ops.object.parent_clear(type="CLEAR_KEEP_TRANSFORM")

body = next(o for o in parts if o.name == "pistol")
trigger = next(o for o in parts if o.name == "trigger")
body.name = "Barrel"
trigger.name = "Trigger"

for obj in (body, trigger):
    mesh = obj.data
    mesh.transform(obj.matrix_world)
    obj.matrix_world = Matrix.Identity(4)
    mesh.transform(Matrix.Rotation(math.radians(90), 4, "Z"))
    mesh.update()

body.data.calc_loop_triangles()
before = len(body.data.loop_triangles)
bpy.context.view_layer.objects.active = body
body.select_set(True)
mod = body.modifiers.new(name="Decimate", type="DECIMATE")
mod.decimate_type = "COLLAPSE"
mod.ratio = min(1.0, TARGET / max(1, before))
mod.use_collapse_triangulate = True
bpy.ops.object.modifier_apply(modifier=mod.name)
for obj in (body, trigger):
    for poly in obj.data.polygons:
        poly.use_smooth = True

pts = np.array([tuple(v.co) for v in body.data.vertices], dtype=np.float64)
barrel_z = float(np.percentile(pts[:, 2], 80))
for obj in (body, trigger):
    obj.data.transform(Matrix.Translation((0.0, 0.0, -barrel_z)))
    obj.data.update()

length = body.dimensions.y
scale = 0.42 / max(length, 0.001)
for obj in (body, trigger):
    obj.data.transform(Matrix.Diagonal((scale, scale, scale, 1.0)))
    obj.data.update()

pts = np.array([tuple(v.co) for v in body.data.vertices], dtype=np.float64)
grip = pts[pts[:, 2] < np.percentile(pts[:, 2], 35)]
grip_center = grip.mean(0)
for obj in (body, trigger):
    obj.data.transform(Matrix.Translation(Vector(-grip_center)))
    obj.data.update()

pts = np.array([tuple(v.co) for v in body.data.vertices], dtype=np.float64)
min_y = float(pts[:, 1].min())
span_y = float(pts[:, 1].max() - min_y)
tip = pts[pts[:, 1] <= min_y + span_y * 0.04]
muzzle_point = Vector(tip.mean(0))
body.data.calc_loop_triangles()
trigger.data.calc_loop_triangles()
print("BARREL", before, "->", len(body.data.loop_triangles), "TRIGGER", len(trigger.data.loop_triangles))
print("DIM", [round(v, 4) for v in body.dimensions])
print("MUZZLE", [round(v, 4) for v in muzzle_point])
print("GRIP", np.round(grip_center, 3), "now origin, z", round(float(pts[:, 2].min()), 3), round(float(pts[:, 2].max()), 3))


def save_skin(obj, filename):
    image = None
    for mat in obj.data.materials:
        if mat is None or not mat.use_nodes:
            continue
        for node in mat.node_tree.nodes:
            if node.type == "TEX_IMAGE" and node.image is not None:
                image = node.image
    if image is None:
        raise SystemExit("no skin on " + obj.name)
    path = os.path.join(OUT_DIR, filename)
    image.colorspace_settings.name = "sRGB"
    image.filepath_raw = path
    image.file_format = "PNG"
    image.save()
    print("TEX", path, tuple(image.size))


save_skin(body, "GripPistol_BaseColor.png")
save_skin(trigger, "GripPistol_Trigger_BaseColor.png")

muzzle = bpy.data.objects.new("Muzzle", None)
muzzle.empty_display_type = "PLAIN_AXES"
muzzle.empty_display_size = 0.012
muzzle.location = muzzle_point
bpy.context.collection.objects.link(muzzle)


def export(path, objects):
    bpy.ops.object.select_all(action="DESELECT")
    for obj in objects:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.export_scene.fbx(
        filepath=path,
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
    print("EXPORTED", path)


export(LEFT, [body, trigger, muzzle])

body.name = "BarrelSource"
trigger.name = "TriggerSource"
muzzle.name = "MuzzleSource"
right_body = body.copy()
right_body.data = body.data.copy()
right_body.name = "Barrel"
right_trigger = trigger.copy()
right_trigger.data = trigger.data.copy()
right_trigger.name = "Trigger"
bpy.context.collection.objects.link(right_body)
bpy.context.collection.objects.link(right_trigger)
flip = Matrix.Diagonal((-1.0, 1.0, 1.0, 1.0))
right_body.data.transform(flip)
right_trigger.data.transform(flip)
right_body.data.flip_normals()
right_trigger.data.flip_normals()
for mesh in (right_body.data, right_trigger.data):
    for poly in mesh.polygons:
        poly.use_smooth = True
    mesh.update()
right_muzzle = bpy.data.objects.new("Muzzle", None)
right_muzzle.empty_display_type = "PLAIN_AXES"
right_muzzle.empty_display_size = 0.012
right_muzzle.location = Vector((-muzzle_point.x, muzzle_point.y, muzzle_point.z))
bpy.context.collection.objects.link(right_muzzle)
export(RIGHT, [right_body, right_trigger, right_muzzle])
bpy.data.objects.remove(right_body, do_unlink=True)
bpy.data.objects.remove(right_trigger, do_unlink=True)
bpy.data.objects.remove(right_muzzle, do_unlink=True)
body.name = "Barrel"
trigger.name = "Trigger"
muzzle.name = "Muzzle"

bpy.ops.import_scene.fbx(filepath=ROCKET)
hand_meshes = [o for o in bpy.context.scene.objects if o.type == "MESH" and o.name.startswith("Hand_")]
pose = Matrix.Translation((0.0, -0.113, 0.0)) @ Euler((math.radians(-90), 0.0, 0.0), "XYZ").to_matrix().to_4x4()


def world_co(obj):
    return np.array([tuple(obj.matrix_world @ v.co) for v in obj.data.vertices], dtype=np.float64)


def bake(obj, points):
    for i, v in enumerate(obj.data.vertices):
        v.co = Vector(points[i])
    obj.matrix_world = Matrix.Identity(4)
    obj.data.update()


for obj in hand_meshes:
    bake(obj, np.array([tuple(pose @ obj.matrix_world @ v.co) for v in obj.data.vertices], dtype=np.float64))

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
to_fingers = to_fingers / np.linalg.norm(to_fingers)
to_thumb = thumb - palm_c
to_thumb = to_thumb - to_fingers * np.dot(to_thumb, to_fingers)
to_thumb = to_thumb / np.linalg.norm(to_thumb)
grip_axis = np.cross(to_fingers, to_thumb)
grip_axis = grip_axis / np.linalg.norm(grip_axis)
want_back = np.array([0.0, 1.0, 0.0])
want_down = np.array([0.0, 0.0, -1.0])
back = -to_fingers
src = Matrix((Vector(back), Vector(grip_axis), Vector(np.cross(back, grip_axis)))).transposed()
dst = Matrix((Vector(want_back), Vector(want_down), Vector(np.cross(want_back, want_down)))).transposed()
rot = (dst @ src.inverted()).to_4x4()
hand_pts = np.vstack([world_co(o) for o in hand_meshes])
span = float(np.max(hand_pts.max(0) - hand_pts.min(0)))
hand_scale = 0.125 / max(span, 0.001)
center = (palm_c + finger) * 0.5
gun_pts = np.array([tuple(v.co) for v in body.data.vertices], dtype=np.float64)
rear = gun_pts[gun_pts[:, 1] > np.percentile(gun_pts[:, 1], 68)]
handle = rear[rear[:, 2] < np.percentile(rear[:, 2], 55)]
target = handle.mean(0) + np.array([0.0, -0.012, 0.038])
print("HAND SCALE", round(float(hand_scale), 3), "TARGET", np.round(target, 3))


def place_hand(points):
    out = []
    for p in points:
        q = rot @ Vector((p - center) * hand_scale)
        out.append(np.array(q) + target)
    return np.array(out)


for obj in hand_meshes:
    bake(obj, place_hand(world_co(obj)))

keep = set([body, trigger, muzzle] + hand_meshes)
for obj in list(bpy.data.objects):
    if obj in keep or obj.type not in {"MESH", "EMPTY"}:
        continue
    bpy.data.objects.remove(obj, do_unlink=True)

palm_c = world_co(palm).mean(0)
finger = np.vstack([world_co(o) for o in hand_meshes if "palm" not in o.name]).mean(0)
back_dir = palm_c - finger
back_dir = back_dir / np.linalg.norm(back_dir)
wrist_co = palm_c + back_dir * 0.035

root = bpy.data.objects.new("GripPistol", None)
gun = bpy.data.objects.new("Gun", None)
hand = bpy.data.objects.new("Hand", None)
wrist = bpy.data.objects.new("Wrist", None)
wrist.empty_display_type = "PLAIN_AXES"
wrist.empty_display_size = 0.03
for empty in (root, gun, hand, wrist):
    bpy.context.collection.objects.link(empty)


def parent_keep(child, parent):
    world = child.matrix_world.copy()
    child.parent = parent
    child.matrix_world = world


parent_keep(body, gun)
parent_keep(trigger, gun)
parent_keep(muzzle, root)
for obj in hand_meshes:
    parent_keep(obj, hand)
parent_keep(gun, root)
parent_keep(hand, root)
wrist.location = Vector(wrist_co)
bpy.context.view_layer.update()
parent_keep(wrist, root)
print("WRIST", tuple(round(float(v), 4) for v in wrist_co))

export(GRIP, [root, gun, hand, muzzle, wrist] + hand_meshes + [body, trigger])
