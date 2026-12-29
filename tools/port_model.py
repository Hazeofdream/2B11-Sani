"""Splits the source FBX into its models, unwraps them and bakes their textures.

Usage: blender -b --factory-startup --python port_model.py -- <source .fbx> <output folder> [model ...]
Writes <model>.fbx (for Unity), <model>.npz (for build_bundles.py) and <model>_D/_G/_N.png per model.
"""
import math
import os
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Matrix, Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import stencils  # noqa: E402

GROUND = 88.0  # underside of the bipod's feet in the source file, in centimetres
LAYER = 0.122  # the crates are made deeper by this, for a second layer of rounds
SKID = 0.0255  # height of the battens under the closed crate, which the open one lacks

# Colour of the source mesh -> (albedo sRGB, reflectivity, gloss, edge wear, kind)
PAINT, METAL, WOOD, FABRIC = range(4)
ZONES = {
    (0.058, 0.235, 0.001): ((78, 84, 54), 0.16, 0.34, 1.0, PAINT),
    (0.022, 0.078, 0.001): ((44, 47, 38), 0.16, 0.36, 1.0, PAINT),
    (0.114, 0.356, 0.109): ((76, 86, 58), 0.15, 0.36, 0.8, PAINT),
    (0.005, 0.120, 0.000): ((58, 62, 46), 0.20, 0.36, 1.2, PAINT),
    (0.067, 0.223, 0.275): ((82, 86, 84), 0.34, 0.46, 0.6, METAL),
    (0.133, 0.130, 0.162): ((74, 72, 70), 0.34, 0.50, 0.8, METAL),
    (0.680, 0.694, 0.791): ((142, 141, 138), 0.55, 0.62, 0.0, METAL),
    (1.000, 1.000, 1.000): ((128, 127, 124), 0.50, 0.56, 0.0, METAL),
    (0.371, 0.558, 0.584): ((88, 90, 84), 0.36, 0.42, 0.8, METAL),
    (0.065, 0.063, 0.078): ((46, 45, 44), 0.24, 0.40, 0.6, METAL),
    (0.000, 0.000, 0.000): ((16, 16, 15), 0.10, 0.30, 0.0, METAL),
    (0.847, 0.784, 0.617): ((186, 172, 138), 0.04, 0.12, 0.0, FABRIC),
    (0.871, 0.533, 0.084): ((160, 124, 80), 0.05, 0.20, 0.0, WOOD),
    (0.024, 0.017, 0.005): ((92, 68, 42), 0.04, 0.16, 0.0, WOOD),
}
CRATE_PAINT = ((70, 76, 50), 0.07, 0.22, 0.5, WOOD)  # the crates' dark green is painted wood
DARK_GREEN = (0.022, 0.078, 0.001)

# Model -> source region (min, max of a part's centre, cm), texture size, width of worn edges (m), stencil
MODELS = {
    "mortar_2b11": (((-90, -6, 80), (90, 215, 264)), 2048, 0.005, None),
    "round_120mm": (((-80, 5, 80), (-60, 80, 105)), 1024, 0.002, "round"),
    "crate_closed": (((-310, 30, 80), (-255, 130, 115)), 2048, 0.005, "crate"),
    "crate_open": (((-190, 20, 60), (-95, 140, 160)), 2048, 0.005, "crate"),
}


def srgb(v):
    v = np.asarray(v, float) / 255
    return np.where(v <= 0.04045, v / 12.92, ((v + 0.055) / 1.055) ** 2.4)


def load_source(path):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.fbx(filepath=path)
    ob = next(o for o in bpy.data.objects if o.type == "MESH")
    mesh, world = ob.data, np.array(ob.matrix_world)
    co = np.empty(len(mesh.vertices) * 3)
    mesh.vertices.foreach_get("co", co)
    co = (world[:3, :3] @ co.reshape(-1, 3).T).T + world[:3, 3]
    tris = np.empty(len(mesh.polygons) * 3, dtype=np.int64)
    mesh.polygons.foreach_get("vertices", tris)
    colour = np.empty(len(mesh.loops) * 4)
    mesh.color_attributes[0].data.foreach_get("color", colour)
    colour = colour.reshape(-1, 3, 4)[:, 0, :3]

    # Weld by position, so that connected parts come out whole.
    _, first, weld = np.unique(np.round(co, 2), axis=0, return_index=True, return_inverse=True)
    co, tris = co[first], weld.reshape(-1)[tris.reshape(-1, 3)]
    good = (tris[:, 0] != tris[:, 1]) & (tris[:, 1] != tris[:, 2]) & (tris[:, 0] != tris[:, 2])
    tris, colour = tris[good], colour[good]

    parent = np.arange(len(co))

    def find(a):
        while parent[a] != a:
            parent[a] = parent[parent[a]]
            a = parent[a]
        return a

    for a, b, c in tris:
        a = find(a)
        parent[find(b)] = a
        parent[find(c)] = a
    part = np.array([find(a) for a in tris[:, 0]])

    keys = np.array(list(ZONES))
    zone = np.argmin(((colour[:, None] - keys[None]) ** 2).sum(-1), axis=1)
    for name in [o.name for o in bpy.data.objects]:
        bpy.data.objects.remove(bpy.data.objects[name])
    return co, tris, zone, part


def region(source, box, skip=None):
    co, tris, zone, part = source
    keep = []
    for p in np.unique(part):
        pts = co[np.unique(tris[part == p])]
        lo, hi = pts.min(0), pts.max(0)
        mid = (lo + hi) / 2
        if (mid >= box[0]).all() and (mid <= box[1]).all() and not (skip and skip(lo, hi)):
            keep.append((p, lo, hi))
    return keep


def split_mortar(lo, hi):
    """Which moving piece of the mortar a connected part belongs to."""
    mid, size = (lo + hi) / 2, hi - lo
    if mid[1] < 95 and (mid[2] < 97 or mid[2] < 110 and abs(mid[0]) > 20):
        return "base"
    if mid[0] < -48 and 120 < mid[1] < 136:
        return "crank_traverse"
    if 145 < mid[1] < 150 and size[0] < 7 and size[2] < 25:
        return "screw"
    if mid[1] < 155:
        return "barrel"
    if 183 < lo[2] and mid[0] > 5:
        return "crank_elevation"
    if size[0] > 60 or lo[2] < 90:
        return "leg_left" if mid[0] < 0 else "leg_right"
    return "leveller" if mid[0] > 6 else "bipod"


def split_open_crate(lo, hi):
    if -174 < lo[0] and hi[0] < -159 and hi[1] < 115 and lo[2] > 85:
        return "round"
    return "lid" if (lo[0] + hi[0]) / 2 > -141 and hi[0] - lo[0] > 30 else "box"


def axis_of(points):
    """Centre line of a round part: its middle and its direction."""
    mid = points.mean(0)
    return mid, np.linalg.svd(points - mid, full_matrices=False)[2][0]


class Model:
    def __init__(self, name, source):
        box, self.size, self.worn, self.stencil = MODELS[name]
        co, tris, zone, part = source
        self.name, self.crate = name, name.startswith("crate")
        skip = (lambda lo, hi: hi[1] < 80 and lo[0] < -60) if name == "mortar_2b11" else None
        groups = region(source, box, skip)
        split = {"mortar_2b11": split_mortar, "crate_open": split_open_crate}.get(name, lambda lo, hi: "body")
        piece = {p: split(lo, hi) for p, lo, hi in groups}
        self.pieces = list(dict.fromkeys(piece.values()))
        chosen = np.isin(part, list(piece))
        self.tris, self.zone = tris[chosen], zone[chosen]
        self.piece = np.array([self.pieces.index(piece[p]) for p in part[chosen]])
        used, self.tris = np.unique(self.tris, return_inverse=True)
        self.tris = self.tris.reshape(-1, 3)
        self.co = co[used]
        self.place()

    def points(self, name):
        return self.co[np.unique(self.tris[self.piece == self.pieces.index(name)])]

    def place(self):
        """Metres, standing on the ground at the origin, facing +Y; also finds the pivots."""
        self.pivots = {p: np.zeros(3) for p in self.pieces}
        self.markers = {}
        if self.name == "mortar_2b11":
            base = self.points("base")
            origin = np.array([(base[:, 0].min() + base[:, 0].max()) / 2, 42.5, GROUND])
            self.co = (self.co - origin) / 100
            tube = self.points("barrel")
            tube = tube[np.abs(tube[:, 0]) < 0.12]
            rough = np.array([0, 0.42, 0.91])
            top = tube[tube @ rough > (tube @ rough).max() - 0.02]
            muzzle = np.array([0, *((top.min(0) + top.max(0)) / 2)[1:]])
            bore = np.linalg.svd(top - top.mean(0), full_matrices=False)[2][2]
            bore = bore if bore[2] > 0 else -bore
            joint = np.array([0, 0, 0.07])
            screw, along = axis_of(self.points("screw"))
            along = along if along[2] > 0 else -along
            reach = (self.points("screw") - screw) @ along
            yoke = screw + along * (reach.max() - 0.01)
            left, right = self.points("leg_left"), self.points("leg_right")
            feet = np.vstack([left, right])
            feet = feet[feet[:, 2] < feet[:, 2].min() + 0.05]
            feet = np.array([0, (feet[:, 1].min() + feet[:, 1].max()) / 2, 0])
            # The screw is only modelled where it shows; give it the length it needs to be cranked out.
            self.stretch(screw, along, 0.45)
            traverse, elevation = self.points("crank_traverse"), self.points("crank_elevation")
            hub_t = np.array([traverse[:, 0].max(), *self.hub(traverse, 0)[1:]])
            # The legs fold around the pin that goes through both of their top ends, the levelling rod around its clamp.
            frame = np.array([[1, 0, 0], -along, np.cross([1, 0, 0], -along)])
            left, right, rod = left @ frame.T, right @ frame.T, self.points("leveller") @ frame.T
            ring = (left[:, 0].max() - right[:, 0].min()) / 2
            pin = np.array([right[:, 0].min() + ring, min(left[:, 1].min(), right[:, 1].min()) + ring,
                            (left[:, 2].min() + left[:, 2].max()) / 2]) @ frame
            clamp = rod[rod[:, 1] > rod[:, 1].max() - 0.075]
            clamp = (clamp.min(0) + clamp.max(0)) / 2 @ frame
            self.pivots.update(barrel=joint, screw=yoke, bipod=feet, crank_traverse=hub_t, leg_left=pin, leg_right=pin,
                               leveller=clamp, crank_elevation=elevation[np.argmin(elevation[:, 0])])
            self.markers = {"muzzle": muzzle, "bore": bore, "joint": joint, "yoke": yoke, "feet": feet, "column": -along,
                            "pin": pin, "clamp": clamp}
        else:
            lo, hi = self.co.min(0), self.co.max(0)
            if self.name == "round_120mm":  # centred on its own axis, nose towards +Y
                self.co = (self.co - (lo + hi) / 2) / 100
            elif self.name == "crate_open":
                box = self.points("box")
                lo, hi = box.min(0), box.max(0)
                self.co = (self.co - [(lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, lo[2]]) / 100
                self.fill()
            else:
                self.co = (self.co - [(lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, lo[2]]) / 100
                self.co[self.co[:, 2] > 0.11, 2] += LAYER
                self.add_handles("body")

    def ids(self, name):
        return np.unique(self.tris[self.piece == self.pieces.index(name)])

    def copy(self, chosen, piece, move, flip=False):
        """Adds a copy of some triangles, moved by a function, to a piece."""
        used, tris = np.unique(self.tris[chosen], return_inverse=True)
        tris = tris.reshape(-1, 3)[:, ::-1 if flip else 1] + len(self.co)
        if piece not in self.pieces:
            self.pieces.append(piece)
        self.co = np.vstack([self.co, move(self.co[used])])
        self.tris = np.vstack([self.tris, tris])
        self.zone = np.append(self.zone, self.zone[chosen])
        self.piece = np.append(self.piece, np.full(len(tris), self.pieces.index(piece)))

    def add_box(self, piece, low, high):
        corners = np.array([[x, y, z] for x in (0, 1) for y in (0, 1) for z in (0, 1)]) * (np.array(high) - low) + low
        tris = np.array([(0, 1, 3), (0, 3, 2), (4, 6, 7), (4, 7, 5), (0, 4, 5), (0, 5, 1),
                         (2, 3, 7), (2, 7, 6), (0, 2, 6), (0, 6, 4), (1, 5, 7), (1, 7, 3)]) + len(self.co)
        self.co = np.vstack([self.co, corners])
        self.tris = np.vstack([self.tris, tris])
        self.zone = np.append(self.zone, np.full(12, list(ZONES).index(DARK_GREEN)))
        self.piece = np.append(self.piece, np.full(12, self.pieces.index(piece)))

    def add_handles(self, piece):
        """Cleats on both ends to carry it by."""
        for end in (-1, 1):
            low, high = sorted((end * 0.440, end * 0.475))
            self.add_box(piece, (-0.15, low, 0.215), (0.15, high, 0.262))

    def fill(self):
        """Turns the open crate for two rounds into one for four, with its lid down to the ground."""
        corners = self.co[self.tris]
        round_ = np.flatnonzero(self.piece == self.pieces.index("round"))
        y = corners[..., 1]
        plate = ((y > 0.150) & (y < 0.184) | (y > -0.228) & (y < -0.195)).all(1) & (corners[..., 2] < 0.11).all(1)
        plate = np.flatnonzero(plate & (self.piece == self.pieces.index("box")))
        axle = self.co[self.ids("round")]
        axle = (axle.min(0) + axle.max(0)) / 2
        notch = np.unique(corners[plate].reshape(-1, 3)[:, 0].round(4))
        notch = notch[(notch > -0.15) & (notch < 0.16)]
        across = notch.min() + notch.max() - 2 * axle[0]

        raised = np.concatenate([self.ids("box"), self.ids("lid")])
        raised = raised[(self.co[raised, 2] > 0.11) | np.isin(raised, self.ids("lid"))]
        self.co[raised, 2] += LAYER
        # The rounds above lie in the same plates, which close around the ones below.
        self.copy(plate, "box", lambda v: v + [0, 0, LAYER])
        self.copy(plate, "box", lambda v: np.column_stack([v[:, 0], v[:, 1], 2 * axle[2] - v[:, 2]]), flip=True)
        for name, step in (("round_2", (across, 0, 0)), ("round_3", (0, 0, LAYER)), ("round_4", (across, 0, LAYER))):
            self.copy(round_, name, lambda v, step=step: v + step)
        self.pieces[self.pieces.index("round")] = "round_1"

        self.co[:, 2] += SKID
        for low in (-0.167, 0.119):
            self.add_box("box", (-0.2, low, 0), (0.2, low + 0.039, SKID + 0.002))
        self.add_handles("box")

        lid = self.ids("lid")
        hinge = np.array([self.co[lid, 0].min(), 0, self.co[lid][self.co[lid, 0] < self.co[lid, 0].min() + 0.02][:, 2].max()])
        for degrees in np.arange(0, 60, 0.25):
            a = math.radians(degrees)
            turned = (self.co[lid] - hinge) @ np.array([[math.cos(a), 0, -math.sin(a)], [0, 1, 0], [math.sin(a), 0, math.cos(a)]])
            if (turned[:, 2] + hinge[2]).min() <= 0.001:
                break
        self.co[lid] = turned + hinge + [max(0.0, -turned[:, 0].min()), 0, 0]
        print(f"lid {degrees} degrees further, rounds {across:.3f} apart, {len(plate)} triangles in the plates")
        self.pivots = {p: np.zeros(3) for p in self.pieces}
        self.pivots["lid"] = hinge

    @staticmethod
    def hub(points, axis):
        end = points[points[:, axis] > points[:, axis].max() - 0.01]
        return (end.min(0) + end.max(0)) / 2

    def stretch(self, mid, along, length):
        ids = np.unique(self.tris[self.piece == self.pieces.index("screw")])
        low = ids[(self.co[ids] - mid) @ along < 0]
        self.co[low] -= along * length

    def build(self):
        """One object with the zones' look stored in colour attributes."""
        mesh = bpy.data.meshes.new(self.name)
        mesh.from_pydata(self.co.tolist(), [], self.tris.tolist())
        looks = list(ZONES.values())
        dark = list(ZONES).index(DARK_GREEN)
        table = [CRATE_PAINT if self.crate and i == dark else look for i, look in enumerate(looks)]
        rows = np.array([[*srgb(t[0]), 1.0] for t in table])[self.zone]
        props = np.array([[t[1], t[2], t[3], 1.0] for t in table])[self.zone]
        kinds = np.array([[t[4] == WOOD, t[4] == FABRIC, t[4] == METAL, 1.0] for t in table], float)[self.zone]
        occluded = np.ones((len(self.tris), 4))
        if "screw" in self.pieces:
            occluded[self.piece == self.pieces.index("screw")] = 0
        for name, values in (("albedo", rows), ("props", props), ("kinds", kinds), ("occluded", occluded)):
            layer = mesh.color_attributes.new(name, "FLOAT_COLOR", "CORNER")
            layer.data.foreach_set("color", np.repeat(values, 3, axis=0).ravel())
        piece = mesh.attributes.new("piece", "INT", "FACE")
        piece.data.foreach_set("value", self.piece)
        ob = bpy.data.objects.new(self.name, mesh)
        bpy.context.scene.collection.objects.link(ob)
        bpy.context.view_layer.objects.active = ob
        ob.select_set(True)
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.mesh.normals_make_consistent(inside=False)
        bpy.ops.uv.smart_project(angle_limit=math.radians(60), island_margin=0.0, area_weight=0.0)
        bpy.ops.uv.select_all(action="SELECT")
        bpy.ops.uv.average_islands_scale()
        bpy.ops.uv.pack_islands(rotate=True, margin_method="FRACTION", margin=6 / self.size)
        bpy.ops.object.mode_set(mode="OBJECT")
        bpy.ops.object.shade_auto_smooth(angle=math.radians(42))
        # Bake the smoothing into the mesh, so that every exporter sees the same normals.
        bpy.ops.object.modifier_apply(modifier=ob.modifiers[0].name)
        self.ob = ob
        return ob


class Nodes:
    """Small helper for building the shader."""

    def __init__(self, material):
        self.tree = material.node_tree
        self.tree.nodes.clear()

    def add(self, kind, inputs=(), out=0, **settings):
        node = self.tree.nodes.new("ShaderNode" + kind)
        for key, value in settings.items():
            setattr(node, key, value)
        for key, value in dict(inputs).items():
            socket = node.inputs[key]
            if isinstance(value, bpy.types.NodeSocket):
                self.tree.links.new(value, socket)
            else:
                socket.default_value = value
        return node.outputs[out]

    def math(self, op, a, b=0.0, clamp=False):
        return self.add("Math", {0: a, 1: b}, operation=op, use_clamp=clamp)

    def ramp(self, value, lo, hi):
        return self.add("MapRange", {0: value, 1: lo, 2: hi, 3: 0.0, 4: 1.0}, clamp=True)

    def mix(self, factor, a, b):
        return self.add("Mix", {0: factor, 6: a, 7: b}, out=2, data_type="RGBA")

    def attribute(self, name):
        node = self.tree.nodes.new("ShaderNodeAttribute")
        node.attribute_name = name
        split = self.tree.nodes.new("ShaderNodeSeparateColor")
        self.tree.links.new(node.outputs["Color"], split.inputs[0])
        return node.outputs["Color"], split.outputs


def look(model):
    """Worn paint, steel, wood and cloth. Returns the material and its colour, property and normal outputs."""
    material = bpy.data.materials.new(model.name)
    material.use_nodes = True
    n = Nodes(material)
    position = n.add("TexCoord", out=3)
    albedo, _ = n.attribute("albedo")
    _, (reflectivity, gloss, wearable) = n.attribute("props")
    _, (wood, fabric, _) = n.attribute("kinds")
    _, (occluded, _, _) = n.attribute("occluded")
    normal = n.add("NewGeometry", out=1)

    def noise(scale, detail=4.0, rough=0.55, vector=None):
        return n.add("TexNoise", {"Vector": vector or position, "Scale": scale, "Detail": detail, "Roughness": rough})

    def stretched(x, y, z):
        return n.add("Mapping", {"Vector": position, "Scale": (x, y, z)})

    broad, fine = noise(3.5), noise(38.0, 6.0, 0.65)
    grain = noise(1.0, 5.0, 0.6, stretched(60, 3.0, 60))
    rings = noise(1.0, 2.0, 0.5, stretched(14, 0.8, 14))

    # Wear on the edges, dirt in the corners, dust on what faces up.
    bevel = n.add("Bevel", {"Radius": model.worn}, samples=8)
    edge = n.math("SUBTRACT", 1.0, n.add("VectorMath", {0: bevel, 1: normal}, operation="DOT_PRODUCT", out=1))
    speckle = n.math("ADD", n.math("MULTIPLY", fine, 1.6), n.math("MULTIPLY", broad, 0.8))
    edge = n.ramp(n.math("ADD", n.math("MULTIPLY", edge, 3.2), speckle), 1.70, 2.05)
    chips = n.ramp(n.math("ADD", n.math("MULTIPLY", fine, 0.7), n.math("MULTIPLY", broad, 0.5)), 0.735, 0.775)
    wear = n.math("MULTIPLY", n.math("MAXIMUM", edge, chips), wearable, clamp=True)
    ao = n.add("AmbientOcclusion", {"Distance": 0.12}, out=1, samples=16)
    cavity = n.math("MULTIPLY", n.math("SUBTRACT", 1.0, ao), occluded, clamp=True)
    dirt = n.math("MULTIPLY", n.ramp(n.math("ADD", cavity, n.math("MULTIPLY", broad, 0.5)), 0.45, 1.05), 0.75)
    up = n.add("SeparateXYZ", {0: normal}, out=2)
    dust = n.math("MULTIPLY", n.ramp(up, 0.35, 1.0), n.ramp(broad, 0.42, 0.72))
    dust = n.math("MULTIPLY", dust, 0.30)

    tone = n.math("ADD", 0.72, n.math("ADD", n.math("MULTIPLY", broad, 0.34), n.math("MULTIPLY", fine, 0.22)))
    planks = n.math("ADD", 0.42, n.math("ADD", n.math("MULTIPLY", grain, 0.75), n.math("MULTIPLY", rings, 0.42)))
    tone = n.math("ADD", n.math("MULTIPLY", tone, n.math("SUBTRACT", 1.0, wood)), n.math("MULTIPLY", planks, wood))
    grey = n.add("CombineColor", {0: tone, 1: tone, 2: tone})
    colour = n.tree.nodes.new("ShaderNodeVectorMath")
    colour.operation = "MULTIPLY"
    n.tree.links.new(albedo, colour.inputs[0])
    n.tree.links.new(grey, colour.inputs[1])
    colour = colour.outputs[0]

    bare = n.mix(wood, (*srgb((112, 108, 100)), 1), (*srgb((120, 96, 66)), 1))
    colour = n.mix(wear, colour, bare)
    if model.stencil:
        mask = stencil_mask(n, model, position, normal, n.math("CEIL", wearable))
        mask = n.math("MULTIPLY", mask, n.ramp(n.math("ADD", fine, n.math("MULTIPLY", broad, 0.4)), 0.50, 0.62))
        mask = n.math("MULTIPLY", mask, n.math("SUBTRACT", 1.0, wear), clamp=True)
        colour = n.mix(mask, colour, (*srgb((26, 26, 24)), 1))
    colour = n.mix(dirt, colour, (*srgb((40, 35, 27)), 1))
    colour = n.mix(dust, colour, (*srgb((118, 108, 88)), 1))
    shade = n.math("SUBTRACT", 1.0, n.math("MULTIPLY", cavity, 0.45))
    colour = n.mix(shade, (0, 0, 0, 1), colour)

    grime = n.math("SUBTRACT", 1.0, n.math("MULTIPLY", n.math("ADD", dirt, dust, clamp=True), 0.7))
    keep = n.math("SUBTRACT", 1.0, wear)
    steel = n.math("MULTIPLY", wear, n.math("SUBTRACT", 1.0, wood))
    shine = n.math("ADD", n.math("MULTIPLY", reflectivity, keep), n.math("MULTIPLY", steel, 0.42))
    smooth = n.math("ADD", n.math("MULTIPLY", gloss, keep), n.math("MULTIPLY", steel, 0.52))
    smooth = n.math("MULTIPLY", smooth, n.math("ADD", 0.78, n.math("MULTIPLY", fine, 0.44)))
    props = n.add("CombineColor", {0: n.math("MULTIPLY", shine, grime), 1: n.math("MULTIPLY", smooth, grime), 2: ao})

    height = n.math("ADD", n.math("MULTIPLY", grain, n.math("MULTIPLY", wood, 0.9)),
                    n.math("ADD", n.math("MULTIPLY", fine, n.math("ADD", 0.10, n.math("MULTIPLY", fabric, 0.4))),
                           n.math("MULTIPLY", wear, -0.10)))
    bump = n.add("Bump", {"Strength": 0.35, "Distance": 0.0025, "Height": height, "Normal": bevel})
    n.normal, n.colour, n.props = bump, colour, props
    return material, n


def stencil_mask(n, model, position, normal, painted):
    path = os.path.join(bpy.app.tempdir, model.stencil + ".png")
    stencils.draw(model.stencil, path)
    image = bpy.data.images.load(path)
    image.colorspace_settings.name = "Non-Color"
    axis = n.tree.nodes.new("ShaderNodeSeparateXYZ")
    n.tree.links.new(position, axis.inputs[0])
    x, y, z = axis.outputs
    if model.stencil == "round":  # wrapped round the body, reading along the axis
        around = n.math("DIVIDE", n.math("ARCTAN2", x, z), 2 * math.pi)
        u = n.math("DIVIDE", n.math("ADD", y, -0.07), 0.30)
        v = n.math("SUBTRACT", 0.5, n.math("FRACT", n.math("MULTIPLY", n.math("ADD", around, 1.0), 2.0)))
        side = 1.0
    else:  # on the painted long sides, between the battens
        out = n.add("SeparateXYZ", {0: normal}, out=0)
        side = n.math("MULTIPLY", n.ramp(n.math("ABSOLUTE", out), 0.90, 0.95), painted)
        u = n.math("MULTIPLY", n.math("DIVIDE", y, 0.40), n.math("SIGN", out))
        v = n.math("DIVIDE", n.math("ADD", z, -0.185), 0.10)
    vector = n.add("CombineXYZ", {0: n.math("ADD", u, 0.5), 1: n.math("ADD", v, 0.5)})
    texture = n.add("TexImage", {0: vector}, image=image, extension="CLIP")
    split = n.tree.nodes.new("ShaderNodeSeparateColor")
    n.tree.links.new(texture, split.inputs[0])
    return n.math("MULTIPLY", split.outputs[0], side)


def use_gpu(scene):
    scene.render.engine = "CYCLES"
    prefs = bpy.context.preferences.addons["cycles"].preferences
    for kind in ("OPTIX", "CUDA", "HIP", "ONEAPI"):
        try:
            prefs.compute_device_type = kind
            prefs.get_devices()
        except TypeError:
            continue
        devices = [d for d in prefs.devices if d.type == kind]
        if devices:
            for d in prefs.devices:
                d.use = d.type == kind
            scene.cycles.device = "GPU"
            return kind
    return "CPU"


def bake(model, folder):
    scene = bpy.context.scene
    print("baking on", use_gpu(scene))
    scene.cycles.samples = 24
    scene.cycles.use_denoising = False
    material, n = look(model)
    model.ob.data.materials.clear()
    model.ob.data.materials.append(material)
    out = n.tree.nodes.new("ShaderNodeOutputMaterial")
    emission = n.tree.nodes.new("ShaderNodeEmission")
    bsdf = n.tree.nodes.new("ShaderNodeBsdfDiffuse")
    n.tree.links.new(n.normal, bsdf.inputs["Normal"])
    target = n.tree.nodes.new("ShaderNodeTexImage")
    size, pixels = model.size, {}
    scene.render.bake.margin = 8
    for name, kind, socket in (("colour", "EMIT", n.colour), ("props", "EMIT", n.props), ("normal", "NORMAL", None)):
        image = bpy.data.images.new(f"{model.name}_{name}", size, size, float_buffer=True, is_data=True)
        target.image = image
        n.tree.nodes.active = target
        if socket is not None:
            n.tree.links.new(socket, emission.inputs[0])
            n.tree.links.new(emission.outputs[0], out.inputs[0])
        else:
            n.tree.links.new(bsdf.outputs[0], out.inputs[0])
        bpy.ops.object.bake(type=kind, normal_space="TANGENT", use_clear=True)
        buffer = np.empty(size * size * 4, dtype=np.float32)
        image.pixels.foreach_get(buffer)
        pixels[name] = buffer.reshape(size, size, 4)[::-1, :, :3]

    colour = np.clip(pixels["colour"], 0, 1)
    colour = np.where(colour <= 0.0031308, colour * 12.92, 1.055 * colour ** (1 / 2.4) - 0.055)
    save = lambda name, *planes: stencils.save(os.path.join(folder, f"{model.name}_{name}.png"), np.dstack(planes))  # noqa: E731
    save("D", colour, pixels["props"][..., 0])
    save("G", pixels["props"][..., 1])
    save("N", pixels["normal"])


def export(model, folder):
    """The pieces with their pivots: an .npz in Unity's axes and an .fbx with one object per piece."""
    mesh = model.ob.data
    mesh.calc_tangents()
    loops = len(mesh.loops)

    def corner(source, key, width):
        values = np.empty(loops * width, dtype=np.float32)
        source.foreach_get(key, values)
        return values.reshape(loops, width)

    vertex = np.empty(loops, dtype=np.int64)
    mesh.loops.foreach_get("vertex_index", vertex)
    co = np.empty(len(mesh.vertices) * 3, dtype=np.float32)
    mesh.vertices.foreach_get("co", co)
    pos = co.reshape(-1, 3)[vertex]
    nrm, tan = corner(mesh.corner_normals, "vector", 3), corner(mesh.loops, "tangent", 3)
    sign, uv = corner(mesh.loops, "bitangent_sign", 1), corner(mesh.uv_layers.active.data, "uv", 2)
    face = np.empty(len(mesh.polygons), dtype=np.int32)
    mesh.attributes["piece"].data.foreach_get("value", face)
    face = np.repeat(face, 3)

    swap = [0, 2, 1]  # Blender's x right, y forward, z up to Unity's x right, y up, z forward
    data = {"pieces": np.array(model.pieces)}
    for i, name in enumerate(model.pieces):
        rows = face == i
        table = np.hstack([(pos[rows] - model.pivots[name])[:, swap], nrm[rows][:, swap], tan[rows][:, swap],
                           -sign[rows], uv[rows]])
        unique, index = np.unique(np.round(table, 5), axis=0, return_inverse=True)
        data[name + ".vertices"] = unique.astype(np.float32)
        data[name + ".triangles"] = index.reshape(-1, 3)[:, ::-1].astype(np.int32)
        data[name + ".pivot"] = np.asarray(model.pivots[name])[swap].astype(np.float32)
    for name, value in model.markers.items():
        data["marker." + name] = np.asarray(value)[swap].astype(np.float32)
    np.savez_compressed(os.path.join(folder, model.name + ".npz"), **data)

    # Unity file: a plain material with the baked textures, one object per piece.
    material = bpy.data.materials.new(model.name)
    material.use_nodes = True
    mesh.materials.clear()
    mesh.materials.append(material)
    for name in ("albedo", "props", "kinds", "occluded"):
        mesh.color_attributes.remove(mesh.color_attributes[name])
    root = bpy.data.objects.new(model.name, None)
    scene = bpy.context.scene.collection
    scene.objects.link(root)
    parts = [root]
    for i, name in enumerate(model.pieces):
        part = model.ob.copy()
        part.data = mesh.copy()
        part.name = part.data.name = name
        scene.objects.link(part)
        edit = bmesh.new()
        edit.from_mesh(part.data)
        layer = edit.faces.layers.int["piece"]
        bmesh.ops.delete(edit, geom=[f for f in edit.faces if f[layer] != i], context="FACES")
        edit.to_mesh(part.data)
        edit.free()
        part.data.transform(Matrix.Translation(-Vector(model.pivots[name].tolist())))
        part.location = Vector(model.pivots[name].tolist())
        part.parent = root
        part.data.attributes.remove(part.data.attributes["piece"])
        parts.append(part)
    bpy.ops.object.select_all(action="DESELECT")
    for part in parts:
        part.select_set(True)
    bpy.ops.export_scene.fbx(filepath=os.path.join(folder, model.name + ".fbx"), use_selection=True,
                             object_types={"EMPTY", "MESH"}, apply_scale_options="FBX_SCALE_UNITS",
                             use_space_transform=True, bake_space_transform=True, use_tspace=True,
                             mesh_smooth_type="OFF", add_leaf_bones=False, bake_anim=False)
    print(f"{model.name}: {len(mesh.polygons)} triangles, pieces {model.pieces}")


def main():
    path, folder, *wanted = sys.argv[sys.argv.index("--") + 1:]
    os.makedirs(folder, exist_ok=True)
    for name in wanted or MODELS:
        model = Model(name, load_source(path))
        model.build()
        bake(model, folder)
        export(model, folder)


main()
