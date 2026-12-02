"""Print imported SMG and rocket-hand bounds in the same space as the shotgun grip."""
import math

import bpy
import numpy as np
from mathutils import Euler, Matrix

SMG = r"C:\Users\joepi\Repos\HD2\Assets\Models\SMG\Smg.fbx"
ROCKET = r"C:\Users\joepi\Repos\HD2\Assets\Models\Rocket\GripRocket.fbx"

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=SMG)
print("--- SMG ---")
for obj in bpy.context.scene.objects:
    if obj.type == "MESH":
        pts = np.array([tuple(obj.matrix_world @ v.co) for v in obj.data.vertices])
        print(obj.name, "tris", len(obj.data.polygons), "min", np.round(pts.min(0), 3), "max", np.round(pts.max(0), 3))
    else:
        print(obj.type, obj.name, "loc", [round(float(v), 3) for v in obj.matrix_world.translation])

bpy.ops.import_scene.fbx(filepath=ROCKET)
hands = [o for o in bpy.context.scene.objects if o.type == "MESH" and o.name.startswith("Hand_")]
print("HANDS", len(hands), sorted({o.name for o in hands})[:12])
pose = Matrix.Translation((0.0, -0.113, 0.0)) @ Euler((math.radians(-90), 0.0, 0.0), "XYZ").to_matrix().to_4x4()
posed = []
for obj in hands:
    posed.append(np.array([tuple(pose @ obj.matrix_world @ v.co) for v in obj.data.vertices]))
pts = np.vstack(posed)
print("HAND min", np.round(pts.min(0), 3), "max", np.round(pts.max(0), 3), "span", np.round(pts.max(0) - pts.min(0), 3))
