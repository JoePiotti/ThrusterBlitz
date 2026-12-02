"""Downscale the saved SMG albedo to 2K and write it over the Unity texture."""
import os

import bpy

src = r"C:\Users\joepi\Repos\HD2\Tools\blender\smg_preview\futuristic_pistol_3d_model_gun_basecolor.png"
dst = r"C:\Users\joepi\Repos\HD2\Assets\Models\SMG\Smg_BaseColor.png"

bpy.ops.wm.read_factory_settings(use_empty=True)
image = bpy.data.images.load(src)
print("LOADED", image.size[:], "pixel0", round(image.pixels[0], 4), round(image.pixels[1], 4), round(image.pixels[2], 4))
image.scale(2048, 2048)
print("SCALED", image.size[:], "pixel0", round(image.pixels[0], 4))
image.filepath_raw = dst
image.file_format = "PNG"
image.save()
print("WROTE", dst, os.path.getsize(dst))
