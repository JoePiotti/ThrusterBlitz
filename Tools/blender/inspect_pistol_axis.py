import bpy
import numpy as np

SRC = r"C:\Users\joepi\Downloads\pistol scifi 2 parts.glb"
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)
obj = next(o for o in bpy.data.objects if o.name == "pistol")
world = np.array([tuple(obj.matrix_world @ v.co) for v in obj.data.vertices])
xs = np.linspace(world[:, 0].min(), world[:, 0].max(), 12)
print("slices along X (count, mean radius in YZ)")
for i in range(len(xs) - 1):
    sl = world[(world[:, 0] >= xs[i]) & (world[:, 0] < xs[i + 1])]
    if len(sl) == 0:
        continue
    rad = np.sqrt(sl[:, 1] ** 2 + (sl[:, 2] - sl[:, 2].mean()) ** 2).mean()
    print(round(float(xs[i]), 3), "n", len(sl), "rad", round(float(rad), 3), "z", round(float(sl[:, 2].mean()), 3))
