"""Checks built bundles against the models they came from: references, hierarchy, geometry and textures.

Usage: python verify_bundles.py <assets folder> <bundle> [bundle ...]
"""
import os
import sys

import numpy as np
import UnityPy
from PIL import Image


LOOKS = {"crate_120mm": ("crate_closed", "crate_open")}  # models that one item switches between


def references(node):
    if isinstance(node, dict):
        if node.keys() == {"m_FileID", "m_PathID"}:
            if node["m_FileID"] == 0 and node["m_PathID"]:
                yield node["m_PathID"]
            return
        node = node.values()
    elif not isinstance(node, (list, tuple)):
        return
    for child in node:
        yield from references(child)


def matrix(t):
    (x, y, z, w), p = (t["m_LocalRotation"][k] for k in "xyzw"), t["m_LocalPosition"]
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w), p["x"]],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w), p["y"]],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y), p["z"]], [0, 0, 0, 1]])


def check(folder, path):
    model = os.path.splitext(os.path.basename(path))[0]
    sf = next(f for f in UnityPy.load(path).file.files.values() if hasattr(f, "objects"))
    trees = {p: o.read_typetree() for p, o in sf.objects.items()}
    kind = {p: o.type.name for p, o in sf.objects.items()}
    dangling = [(kind[p], r) for p, t in trees.items() for r in references(t) if r not in trees]
    assert not dangling, f"dangling references: {dangling[:5]}"

    table = next(t for p, t in trees.items() if kind[p] == "AssetBundle")
    root = trees[table["m_Container"][0][1]["asset"]["m_PathID"]]
    assert root["m_Name"] == model

    def components(go):
        ids = [c["component"]["m_PathID"] for c in go["m_Component"]]
        return {kind[i]: trees[i] for i in ids}

    world, colliders, hidden = {}, [], []

    def walk(transform, parent):
        go = trees[transform["m_GameObject"]["m_PathID"]]
        here, parts = parent @ matrix(transform), components(go)
        world[go["m_Name"]] = (here, parts)
        if not go["m_IsActive"]:
            hidden.append(go["m_Name"])
        if "BoxCollider" in parts:
            assert not parts["BoxCollider"]["m_Enabled"], f"{go['m_Name']} is switched on"
            half = np.array([parts["BoxCollider"]["m_Size"][k] for k in "xyz"]) / 2
            corners = np.array([[sx, sy, sz] for sx in (-1, 1) for sy in (-1, 1) for sz in (-1, 1)]) * half
            colliders.append((here[:3, :3] @ corners.T).T + here[:3, 3])
        for child in transform["m_Children"]:
            assert trees[child["m_PathID"]]["m_Father"]["m_PathID"], go["m_Name"]
            walk(trees[child["m_PathID"]], here)

    walk(components(root)["Transform"], np.eye(4))
    assert len(world) == sum(k == "GameObject" for k in kind.values()), "parts outside the hierarchy"
    assert set(components(root)) == {"Transform", "LODGroup", "MonoBehaviour"}

    assert hidden == (["open"] if model in LOOKS else []), f"switched off: {hidden}"

    data, pieces = {}, []
    for name in LOOKS.get(model, (model,)):
        data.update(np.load(os.path.join(folder, name + ".npz")))
        pieces += map(str, data["pieces"])
    points = []
    for piece in pieces:
        here, parts = world[piece]
        mesh = trees[parts["MeshFilter"]["m_Mesh"]["m_PathID"]]
        raw = np.frombuffer(bytes(mesh["m_VertexData"]["m_DataSize"]), "<f4").reshape(-1, 12)
        tris = np.frombuffer(bytes(mesh["m_IndexBuffer"]), "<u2").reshape(-1, 3)
        placed = (here[:3, :3] @ raw[:, :3].T).T + here[:3, 3]
        expected = data[piece + ".vertices"][:, :3] + data[piece + ".pivot"]
        assert np.abs(placed - expected).max() < 1e-4, f"{piece} is out of place"
        assert np.array_equal(tris, data[piece + ".triangles"]), f"{piece} has other triangles"
        # Unity shows the side from which the corners run clockwise: the normals must agree with that.
        a, b, c = (raw[tris[:, i], :3] for i in range(3))
        facing = np.einsum("ij,ij->i", np.cross(b - a, c - a), raw[tris, 3:6].sum(1))
        assert (facing > 0).mean() > 0.98, f"{piece} is inside out ({(facing > 0).mean():.2f})"
        points.append(placed)
    points, boxes = np.vstack(points), np.vstack(colliders)
    print(f"{model}: {len(world)} parts, model {points.min(0).round(2)}..{points.max(0).round(2)},"
          f" colliders {boxes.min(0).round(2)}..{boxes.max(0).round(2)}")

    source = {"D": "RGBA", "G": "RGB", "N": "RGB"}
    for t in (o.read() for p, o in sf.objects.items() if kind[p] == "Texture2D"):
        suffix = t.m_Name[-1]
        image = np.asarray(t.image).astype(float)
        want = np.asarray(Image.open(os.path.join(folder, t.m_Name + ".png")).convert(source[suffix])).astype(float)
        have = np.dstack([image[..., 3], image[..., 1]]) if suffix == "N" else image[..., :want.shape[2]]
        want = want[..., :2] if suffix == "N" else want
        error = np.abs(have - want).mean()
        assert error < 6, f"{t.m_Name} differs from its source by {error:.1f}"
        print(f"  {t.m_Name} {image.shape[1]}x{image.shape[0]}, mean error {error:.2f}")


for bundle in sys.argv[2:]:
    check(sys.argv[1], bundle)
print("OK")
