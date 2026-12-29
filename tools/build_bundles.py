"""Builds the item bundles from the ported models, with the game's 30 mm round as the template for every object.

Usage: python build_bundles.py <SPT install> <assets folder> <output folder> [model ...]
Requires UnityPy, etcpak, numpy and Pillow.
"""
import hashlib
import math
import os
import struct
import sys

import etcpak
import numpy as np
import UnityPy
from PIL import Image
from UnityPy.enums import ClassIDType
from UnityPy.files.ObjectReader import ObjectReader

DONOR = "assets/content/items/barter/item_barter_other_30mmround/item_barter_other_30mmround.bundle"
PREFIX = "item_barter_other_30mmround"
UNITY = "6000.5."
DEFAULT = ("mortar_2b11", "round_120mm", "crate_120mm")

# icon: rotation of the model (Euler), share of the cell it fills. inspect: scale in the inspect window.
# parents: parts that move along with another part. boxes: part, centre, size, tilt around X.
# looks: models that the item switches between, each in a node of its own; it starts as the first one.
MODELS = {
    "mortar_2b11": dict(
        icon=((-8, 118, 0), 0.94), inspect=0.45,
        parents={"crank_traverse": "barrel", "crank_elevation": "bipod", "leg_left": "bipod", "leg_right": "bipod",
                 "leveller": "bipod"},
        boxes=[("base", (0, 0.02, 0), (0.94, 0.14, 0.94), 0),
               ("barrel", (0, 0.77, 0.35), (0.25, 0.25, 1.75), -65.4),
               ("bipod", (0, 0.62, -0.33), (0.30, 0.30, 1.25), 62),
               ("bipod", (0, 0.05, 0), (1.45, 0.10, 0.12), 0)]),
    "round_120mm": dict(
        icon=((-78, 0, 78), 0.92), inspect=1.0, parents={},
        boxes=[("body", (0, 0, 0), (0.115, 0.115, 0.66), 0)]),
    "crate_120mm": dict(
        icon=((-24, 128, 0), 0.92), inspect=0.8, parents={},
        looks={"closed": "crate_closed", "open": "crate_open"},
        boxes=[("rig", (0, 0.184, 0), (0.46, 0.368, 0.94), 0)]),
}


def pid(label):
    return struct.unpack("<q", hashlib.sha1(("sani:" + label).encode()).digest()[:8])[0] or 1


def serialized(bundle):
    return next(f for f in bundle.files.values() if hasattr(f, "objects"))


def xyz(v, keys="xyz"):
    return {k: float(x) for k, x in zip(keys, v)}


def ref(path_id=0, file_id=0):
    return {"m_FileID": file_id, "m_PathID": path_id}


def euler(degrees):
    """Unity's order: around Z first, then X, then Y."""
    def mul(a, b):
        return np.array([*(a[3] * b[:3] + b[3] * a[:3] + np.cross(a[:3], b[:3])), a[3] * b[3] - a[:3] @ b[:3]])

    x, y, z = (np.array([*(np.eye(3)[i] * math.sin(math.radians(d) / 2)), math.cos(math.radians(d) / 2)])
               for i, d in enumerate(degrees))
    return mul(mul(y, x), z)


def rotation_to(forward):
    """The tilt around X that points Z along a direction in the YZ plane."""
    return euler((-math.degrees(math.atan2(forward[1], forward[2])), 0, 0))


def make_mesh(template, name, vertices, triangles):
    lo, hi = vertices[:, :3].min(0), vertices[:, :3].max(0)
    aabb = {"m_Center": xyz((lo + hi) / 2), "m_Extent": xyz((hi - lo) / 2)}
    indices = triangles.astype("<u2").tobytes()
    sub = dict(template["m_SubMeshes"][0], firstByte=0, indexCount=int(triangles.size), topology=0, baseVertex=0,
               firstVertex=0, vertexCount=len(vertices), localAABB=aabb)
    data = dict(template["m_VertexData"], m_VertexCount=len(vertices), m_DataSize=vertices.astype("<f4").tobytes())
    keep = isinstance(template["m_IndexBuffer"], (bytes, bytearray))
    return dict(template, m_Name=name, m_SubMeshes=[sub], m_IndexBuffer=indices if keep else list(indices),
                m_VertexData=data, m_LocalAABB=aabb)


def make_texture(template, name, rgba):
    compress = etcpak.compress_bc1 if template["m_TextureFormat"] == 10 else etcpak.compress_bc3
    image, data, mips = Image.fromarray(np.ascontiguousarray(rgba[::-1]), "RGBA"), b"", 0
    while True:
        w, h = image.size
        padded = image if min(w, h) >= 4 else image.resize((max(w, 4), max(h, 4)), Image.NEAREST)
        data += compress(padded.tobytes(), *padded.size)
        mips += 1
        if w == 1 and h == 1:
            break
        image = image.resize((max(w // 2, 1), max(h // 2, 1)), Image.BOX)
    return dict(template, m_Name=name, m_Width=rgba.shape[1], m_Height=rgba.shape[0], m_MipCount=mips,
                m_CompleteImageSize=len(data), m_StreamingMipmaps=False,
                m_StreamData={"offset": 0, "size": 0, "path": ""}, **{"image data": data})


def load_textures(folder, model):
    def load(name, mode):
        return np.asarray(Image.open(os.path.join(folder, f"{model}_{name}.png")).convert(mode))

    gloss, normal = load("G", "L"), load("N", "RGB")
    full = np.full_like(gloss, 255)
    return {"_MainTex": load("D", "RGBA"),  # colour, reflectivity
            "_SpecMap": np.dstack([gloss, gloss, gloss, full]),
            "_BumpMap": np.dstack([full, normal[..., 1], normal[..., 1], normal[..., 0]])}


class Builder:
    def __init__(self, game, model):
        self.model, self.spec = model, MODELS[model]
        path = os.path.join(game, "EscapeFromTarkov_Data", "StreamingAssets", "Windows", DONOR)
        self.bundle = UnityPy.load(path).file
        self.sf = serialized(self.bundle)
        if not self.sf.unity_version.startswith(UNITY):
            raise SystemExit(f"Built for Unity {UNITY}x, this install has {self.sf.unity_version}")
        self.trees = {p: o.read_typetree() for p, o in self.sf.objects.items()}
        self.kinds = {p: o.type.name for p, o in self.sf.objects.items()}
        self.names = {p: t["m_Name"] for p, t in self.trees.items() if self.kinds[p] == "GameObject"}
        self.template = {  # what a new object is copied from
            "GameObject": self.donor("GameObject"), "Transform": self.part("Transform", ""),
            "LODGroup": self.donor("LODGroup"), "PreviewPivot": self.donor("MonoBehaviour"),
            "MeshFilter": self.donor("MeshFilter"), "MeshRenderer": self.part("MeshRenderer", "_LOD0"),
            "Shadow": self.part("MeshRenderer", "_SHADOW_LOD0"), "BoxCollider": self.donor("BoxCollider"),
            "Material": self.donor("Material"),
            "Mesh": next(p for p, t in self.trees.items() if self.kinds[p] == "Mesh" and "SHADOW" in t["m_Name"]),
        }
        self.donated = [p for p, k in self.kinds.items() if k not in ("AssetBundle", "MonoScript")]
        self.added = []

    def donor(self, kind):
        return next(p for p, k in self.kinds.items() if k == kind)

    def part(self, kind, suffix):
        return next(p for p, t in self.trees.items()
                    if self.kinds[p] == kind and self.names[t["m_GameObject"]["m_PathID"]] == PREFIX + suffix)

    def add(self, like, label, **changes):
        source = self.sf.objects[like]
        path_id = pid(f"{self.model}/{label}")
        obj = ObjectReader(assets_file=self.sf, reader=source.reader, path_id=path_id, type_id=source.type_id,
                           serialized_type=source.serialized_type, class_id=source.class_id,
                           type=ClassIDType(source.class_id), byte_start=0, byte_size=0, is_destroyed=None,
                           is_stripped=None)
        obj.save_typetree({**self.trees[like], **changes})
        self.added.append((path_id, obj))
        return path_id

    def node(self, name, parent=None, position=(0, 0, 0), rotation=(0, 0, 0, 1), layer=0, active=True):
        return {"name": name, "parent": parent, "position": position, "rotation": rotation, "layer": layer,
                "active": active, "components": []}

    def build(self, folder, output):
        root = self.node(self.model)
        rig = self.node("rig", "root")  # the game shifts the root's children by the centre of mass
        nodes = {"root": root, "rig": rig}
        looks = self.spec.get("looks", {"rig": self.model})
        data, pieces = {"rig.pivot": np.zeros(3)}, []
        for look, model in looks.items():
            data.update(np.load(os.path.join(folder, model + ".npz")))
            if look not in nodes:
                nodes[look] = self.node(look, "rig", active=not pieces)
            material = self.material(folder, model)
            pieces += [(str(p), look, material) for p in data["pieces"]]
        low, high = np.full(3, np.inf), np.full(3, -np.inf)
        shown = []
        for piece, look, material in pieces:
            parent = self.spec["parents"].get(piece)
            pivot = data[piece + ".pivot"] - (data[parent + ".pivot"] if parent else 0)
            vertices = data[piece + ".vertices"]
            low = np.minimum(low, (vertices[:, :3] + data[piece + ".pivot"]).min(0))
            high = np.maximum(high, (vertices[:, :3] + data[piece + ".pivot"]).max(0))
            mesh = self.add(self.template["Mesh"], "mesh_" + piece, **make_mesh(
                self.trees[self.template["Mesh"]], f"{self.model}_{piece}", vertices, data[piece + ".triangles"]))
            nodes[piece] = self.node(piece, parent or look, pivot)
            nodes[piece + "_shadow"] = self.node(piece + "_SHADOW", piece)
            for owner, renderer, materials in ((piece, "MeshRenderer", [ref(material)]), (piece + "_shadow", "Shadow", None)):
                nodes[owner]["components"].append(("MeshFilter", "MeshFilter", {"m_Mesh": ref(mesh)}))
                nodes[owner]["components"].append((renderer, "MeshRenderer", {"m_Materials": materials} if materials else {}))
                shown.append(pid(f"{self.model}/{owner}/{renderer}"))
        for i, (piece, centre, size, tilt) in enumerate(self.spec["boxes"]):
            box = self.node(f"COLLIDER_{i}", piece, np.array(centre) - (0 if piece == "bipod" else data[piece + ".pivot"]),
                            euler((tilt, 0, 0)), 18)
            # The game switches them on for what lies in the world. On someone's back they would keep them from standing up.
            box["components"].append(("BoxCollider", "BoxCollider", {
                "m_Center": xyz((0, 0, 0)), "m_Size": xyz(size), "m_Enabled": False}))
            nodes[f"collider_{i}"] = box
        if "marker.muzzle" in data:
            nodes["muzzle"] = self.node("muzzle", "barrel", data["marker.muzzle"] - data["barrel.pivot"],
                                        rotation_to(data["marker.bore"]))
        turn, fill = self.spec["icon"]
        icon = dict(self.trees[self.template["PreviewPivot"]]["Icon"], position=xyz((0, 0, 0)), hasOffset=0,
                    rotation=xyz(euler(turn), "xyzw"), boundsScale=fill)
        root["components"] += [
            ("LODGroup", "LODGroup", {
                "m_LocalReferencePoint": xyz((low + high) / 2), "m_Size": float((high - low).max()),
                "m_LODs": [{"screenRelativeHeight": 0.003, "fadeTransitionWidth": 0.0,
                            "renderers": [{"renderer": ref(r)} for r in shown]}]}),
            ("PreviewPivot", "MonoBehaviour", {
                "pivotPosition": xyz((low + high) / 2), "pivotRotation": xyz((0, 0, 0, 1), "xyzw"),
                "scale": xyz([self.spec["inspect"]] * 3), "Icon": icon})]
        self.write(nodes)
        self.finish(output)

    def material(self, folder, model):
        tree = self.trees[self.template["Material"]]
        images = load_textures(folder, model)
        slots = []
        for slot, env in tree["m_SavedProperties"]["m_TexEnvs"]:
            if slot in images:
                like = env["m_Texture"]["m_PathID"]
                name = f"{model}_{ {'_MainTex': 'D', '_SpecMap': 'G', '_BumpMap': 'N'}[slot] }"
                env = dict(env, m_Texture=ref(self.add(like, model + slot, **make_texture(self.trees[like], name, images[slot]))))
            slots.append((slot, env))
        properties = dict(tree["m_SavedProperties"], m_TexEnvs=slots)
        return self.add(self.template["Material"], model + "material", m_Name=model, m_SavedProperties=properties)

    def write(self, nodes):
        go = {key: pid(f"{self.model}/{key}/GameObject") for key in nodes}
        transform = {key: pid(f"{self.model}/{key}/Transform") for key in nodes}
        for key, node in nodes.items():
            children = [ref(transform[k]) for k, n in nodes.items() if n["parent"] == key]
            ids = [self.add(self.template["Transform"], f"{key}/Transform", m_GameObject=ref(go[key]),
                            m_LocalPosition=xyz(node["position"]), m_LocalRotation=xyz(node["rotation"], "xyzw"),
                            m_Children=children, m_Father=ref(transform[node["parent"]] if node["parent"] else 0))]
            for template, _, changes in node["components"]:
                ids.append(self.add(self.template[template], f"{key}/{template}", m_GameObject=ref(go[key]), **changes))
            self.add(self.template["GameObject"], f"{key}/GameObject", m_Name=node["name"], m_Layer=node["layer"],
                     m_IsActive=node["active"],
                     m_Component=[{"component": ref(i)} for i in ids])
        self.root = go["root"]

    def finish(self, output):
        for p in self.donated:
            del self.sf.objects[p]
        self.sf.objects.update(self.added)
        table = next(o for o in self.sf.objects.values() if o.type.name == "AssetBundle")
        tree = self.trees[table.path_id]
        preload = [e for e in tree["m_PreloadTable"] if e["m_FileID"]] + \
                  [ref(p) for p in self.sf.objects if p != table.path_id]
        container = [(f"assets/content/sani/{self.model}.prefab",
                      dict(tree["m_Container"][0][1], preloadIndex=0, preloadSize=len(preload), asset=ref(self.root)))]
        key = f"sani/{self.model}.bundle"
        table.save_typetree(dict(tree, m_Name=key, m_AssetBundleName=key, m_PreloadTable=preload, m_Container=container))

        # Its own archive name, so that it loads next to the original. Nothing is streamed from a .resS any more.
        cab = "CAB-" + hashlib.md5(key.encode()).hexdigest()
        self.bundle.files = {cab: self.sf}
        self.sf.name = cab
        os.makedirs(output, exist_ok=True)
        data = self.bundle.save(packer="lz4")
        with open(os.path.join(output, self.model + ".bundle"), "wb") as f:
            f.write(data)
        print(f"{self.model}.bundle: {len(data) / 1e6:.1f} MB, {len(self.sf.objects)} objects")


def main():
    game, folder, output, *wanted = sys.argv[1:]
    for model in wanted or DEFAULT:
        Builder(game, model).build(folder, output)


if __name__ == "__main__":
    main()
