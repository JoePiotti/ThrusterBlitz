import bpy
import numpy as np

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=r"C:\Users\joepi\Repos\HD2\Assets\Models\Pistol\GripPistol.fbx")


def pts(obj):
    return np.array([tuple(obj.matrix_world @ v.co) for v in obj.data.vertices], dtype=np.float64)


barrel = next(o for o in bpy.data.objects if o.type == "MESH" and o.name.startswith("Barrel"))
palm = next(o for o in bpy.data.objects if o.name.startswith("Hand_hand_palm"))
bp = pts(barrel)
pp = pts(palm)
print("BARREL", np.round(bp.min(0), 3), np.round(bp.max(0), 3))
print("PALM", np.round(pp.mean(0), 3))
for axis, name in ((1, "Y"), (2, "Z")):
    cut = np.percentile(bp[:, axis], 20)
    low = bp[bp[:, axis] < cut]
    print("LOW", name, np.round(low.mean(0), 3), "n", len(low))
root = bpy.data.objects["GripPistol"]
hands = [o for o in bpy.data.objects if o.type == "MESH" and o.name.startswith("Hand_")]
finger = np.vstack([
    pts(o) for o in hands
    if "palm" not in o.name and "thumb" not in o.name and "thum" not in o.name
]).mean(0)
thumb = np.vstack([
    pts(o) for o in hands if "thumb" in o.name or "thum" in o.name
]).mean(0)
print("FINGER", np.round(finger, 3))
print("THUMB", np.round(thumb, 3))
rear = bp[bp[:, 1] > np.percentile(bp[:, 1], 70)]
print("REAR", np.round(rear.mean(0), 3), "z", round(float(rear[:, 2].min()), 3), round(float(rear[:, 2].max()), 3))
handle = rear[rear[:, 2] < np.percentile(rear[:, 2], 50)]
print("HANDLE", np.round(handle.mean(0), 3), "n", len(handle))
print("ROOT", tuple(round(float(v), 3) for v in root.matrix_world.to_euler()))
