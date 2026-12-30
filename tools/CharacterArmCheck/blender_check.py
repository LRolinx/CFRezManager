"""Run with Blender in background mode against a CharacterArmCheck fixture directory."""
import json
import os
from pathlib import Path
import runpy
import sys
import tempfile

import bpy


args = sys.argv[sys.argv.index("--") + 1:]
fixture = Path(args[0]).resolve()
script = Path(args[1]).resolve() if len(args) > 1 else (
    Path(__file__).resolve().parents[2] / "Blender" / "cf_rez_import.py")
if not bpy.app.background:
    raise RuntimeError("Run the check in a separate background process")


def verify(objects):
    meshes = [obj for obj in objects if obj.type == "MESH"]
    assert len(meshes) == 2 and all(obj.data.uv_layers for obj in meshes)
    images = [node.image for obj in meshes for material in obj.data.materials
              for node in material.node_tree.nodes if node.type == "TEX_IMAGE"]
    assert len(images) == 2 and all(image and image.packed_file for image in images)


with tempfile.TemporaryDirectory() as temp:
    os.environ["LOCALAPPDATA"] = temp
    pointer = Path(temp) / "CFRezManager" / "blender-selection.json"
    pointer.parent.mkdir()
    plugin = runpy.run_path(str(script))
    plugin["register"]()
    views = [area.spaces.active for area in bpy.context.screen.areas if area.type == "VIEW_3D"]
    original_colors = [view.shading.color_type for view in views]
    try:
        assert bpy.ops.import_scene.cf_rez_selection() == {"CANCELLED"}
        for name, missing in [("row-0-GR.obj", 0), ("missing.obj", 2)]:
            pointer.write_text(json.dumps({"path": str(fixture / name), "missing": missing}))
            before = set(bpy.context.scene.objects)
            assert bpy.ops.import_scene.cf_rez_selection() == {"FINISHED"}
            assert [view.shading.color_type for view in views] == original_colors
            after = set(bpy.context.scene.objects)
            assert before <= after and len(after - before) == 2
            if not missing:
                verify(after - before)
    finally:
        plugin["unregister"]()

sys.argv = [sys.argv[0], "--", "--cf-rez-import", str(fixture / "row-0-GR.obj")]
runpy.run_path(str(script), run_name="__main__")
assert len(bpy.context.scene.objects) == 2
verify(bpy.context.scene.objects)
assert all(area.spaces.active.shading.color_type == "TEXTURE"
           for area in bpy.context.screen.areas if area.type == "VIEW_3D")
print("PASS Blender new scene, existing scene, packed textures and missing resources")
