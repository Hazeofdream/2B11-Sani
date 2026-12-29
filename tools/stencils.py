"""The stencilled markings and a PNG writer, drawn with Blender only (its Python has no Pillow)."""
import bpy
import numpy as np

TEXT = {
    # name: (canvas size in px, lines of (text, height as a share of the canvas, centre x, centre y))
    "round": ((1024, 640), [("120", 0.26, 0.14, 0.5), ("ОФ-843Б", 0.24, 0.60, 0.64), ("Т   17-2-86", 0.15, 0.60, 0.38)]),
    "crate": ((2048, 512), [("120 мм  ОФ-843Б", 0.26, 0.5, 0.66), ("4 ШТ   БРУТТО 80 кг   17-2-86", 0.15, 0.5, 0.36)]),
}


def draw(name, path):
    (width, height), lines = TEXT[name]
    here = bpy.context.window.scene if bpy.context.window else bpy.context.scene
    scene = bpy.data.scenes.new("stencil")
    camera = bpy.data.objects.new("camera", bpy.data.cameras.new("camera"))
    camera.data.type, camera.data.ortho_scale, camera.location = "ORTHO", width / height, (width / height / 2, 0.5, 5)
    scene.collection.objects.link(camera)
    scene.camera = camera
    white = bpy.data.materials.new("white")
    white.use_nodes = True
    white.node_tree.nodes.clear()
    emission = white.node_tree.nodes.new("ShaderNodeEmission")
    out = white.node_tree.nodes.new("ShaderNodeOutputMaterial")
    white.node_tree.links.new(emission.outputs[0], out.inputs[0])
    for text, size, x, y in lines:
        curve = bpy.data.curves.new(text, "FONT")
        curve.body, curve.size, curve.align_x, curve.align_y = text, size, "CENTER", "CENTER"
        curve.offset = size * 0.012
        curve.materials.append(white)
        ob = bpy.data.objects.new(text, curve)
        ob.location = (x * width / height, y, 0)
        scene.collection.objects.link(ob)
    scene.world = bpy.data.worlds.new("black")
    scene.world.color = (0, 0, 0)
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 8
    scene.render.resolution_x, scene.render.resolution_y, scene.render.resolution_percentage = width, height, 100
    scene.view_settings.view_transform = "Raw"
    scene.render.image_settings.file_format = "PNG"
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True, scene=scene.name)
    bpy.data.scenes.remove(scene)
    if bpy.context.window:
        bpy.context.window.scene = here


def save(path, planes):
    """Writes an 8-bit PNG from an array of rows, top first, with 1, 3 or 4 channels."""
    import struct
    import zlib
    data = (np.clip(planes, 0, 1) * 255 + 0.5).astype(np.uint8)
    height, width, channels = data.shape
    rows = np.zeros((height, width * channels + 1), dtype=np.uint8)
    rows[:, 1:] = data.reshape(height, -1)

    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))

    header = struct.pack(">IIBBBBB", width, height, 8, {1: 0, 3: 2, 4: 6}[channels], 0, 0, 0)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows.tobytes(), 6)) + chunk(b"IEND", b""))
