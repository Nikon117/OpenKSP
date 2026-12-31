# SPDX-License-Identifier: GPL-3.0-or-later
"""Audit the player's serialized scene table and stage private data for a native build."""
from pathlib import Path
import argparse
import json
import shutil
import struct
import hashlib
import UnityPy
from UnityPy.helpers import Tpk

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "out"


def load(path):
    return UnityPy.load(str(path)).file


def managers(file):
    return {o.type.name: o for o in file.objects.values()}


def scripts(file):
    result = {}
    for obj in file.objects.values():
        if obj.type.name == "MonoScript":
            row = obj.read()
            result[obj.path_id] = (row.m_AssemblyName, row.m_Namespace, row.m_ClassName)
    return result


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest().upper()


def header_offset(data, target):
    version = {24: b"2019.4.18f1\0", 13: b"2019.4.41f2\0"}[target]
    if data[8:12] != struct.pack(">I", 21) or data[16] != 0 or data[20:32] != version:
        raise ValueError("Unexpected stock serialization header")
    if struct.unpack_from("<I", data, 32)[0] != target:
        raise ValueError("Unexpected platform in serialized input")
    return 20


def stage_serialized(path, expected, android, checked):
    # Compare the Unity native type trees before updating the private v21 header.
    # Platform-specific content such as compiled desktop shaders still requires separate adaptation.
    src = load(path)
    for cid in {o.type.value for o in src.objects.values()} - checked:
        if Tpk.get_typetree_node(cid,src.version) != Tpk.get_typetree_node(cid,android.version):
            raise ValueError(f"Native layout differs for class {cid} in {path.name}")
        checked.add(cid)
    del src
    with path.open("r+b") as f:
        old = f.read(36)
        offset = header_offset(old, 24)
        f.seek(offset)
        f.write(android.unity_version.encode("ascii")+b"\0"+struct.pack("<I",13))
        f.seek(0)
        new = f.read(36)
        header_offset(new, 13)
        check = hashlib.sha256(new[:offset]+old[offset:])
        for block in iter(lambda: f.read(1024*1024), b""):
            check.update(block)
        if check.hexdigest().upper() != expected:
            raise ValueError("Unexpected change in " + path.name)


def audit(folder):
    g = managers(load(folder / "globalgamemanagers"))
    table = g["BuildSettings"].read_typetree()["scenes"]
    script_ids = scripts(load(folder / "globalgamemanagers.assets"))
    report = []
    for i, name in enumerate(table):
        path = folder / f"level{i}"
        scene = load(path)
        names = {obj.path_id: obj.read().m_Name for obj in scene.objects.values()
                 if obj.type.name == "GameObject"}
        bindings = []
        for obj in scene.objects.values():
            if obj.type.name != "MonoBehaviour":
                continue
            # The player has no editor type trees. Read only Unity's common component header.
            row = obj.read_typetree(check_read=False)
            script = row["m_Script"]
            index, key = script["m_FileID"], script["m_PathID"]
            external = scene.externals[index-1].path if index else ""
            target = script_ids.get(key) if external == "globalgamemanagers.assets" else None
            bindings.append(dict(component=obj.path_id, gameObject=names.get(row["m_GameObject"]["m_PathID"]),
                                 enabled=bool(row["m_Enabled"]), script=target, file=external, pathId=key))
        report.append(dict(index=i, name=name, hash=digest(path), objects=len(names),
                           bindings=bindings, unresolved=sum(r["script"] is None for r in bindings)))
    return dict(scenes=report, showSplash=g["PlayerSettings"].read_typetree()["m_ShowUnitySplashScreen"])


def remap(node, mapping):
    if isinstance(node, dict):
        if "m_FileID" in node and "m_PathID" in node:
            node["m_FileID"] = mapping[node["m_FileID"]]
        else:
            for value in node.values():
                remap(value, mapping)
    elif isinstance(node, (list, tuple)):
        for value in node:
            remap(value, mapping)


def include_builtins(stock, dest, expected):
    from gles import translate
    if digest(stock) != expected:
        raise ValueError("Stock built-in shader table changed")
    original, android = load(stock), load(dest)
    if original.externals or android.externals or (int(original.target_platform),int(android.target_platform)) != (24,13):
        raise ValueError("Unexpected built-in table")
    if any(o.type.name != "Shader" for f in (original, android) for o in f.objects.values()):
        raise ValueError("Unexpected built-in type")
    before = {k: o.get_raw_data() for k, o in android.objects.items()}
    added = {}
    for key, obj in original.objects.items():
        tree = obj.read_typetree()
        name = tree["m_ParsedForm"]["m_Name"]
        if key in before:
            if android.objects[key].read().m_ParsedForm.m_Name != name:
                raise ValueError(f"Android built-in {key} does not resolve to {name}")
            continue
        added[key] = [name, translate(tree)]
        obj.save_typetree(tree)
        android.objects[key] = obj
    dest.write_bytes(android.save())
    check = load(dest)
    if set(check.objects) != set(before) | set(added):
        raise ValueError("Built-in shader ID mismatch")
    for key, obj in check.objects.items():
        if key in before:
            if obj.get_raw_data() != before[key]:
                raise ValueError(f"Changed Android built-in {key}")
        elif obj.read().platforms != [9] or obj.get_raw_data() != android.objects[key].data:
            raise ValueError(f"Invalid GLES built-in {key}")
    print("Kept",len(before),"Android built-ins and added",len(added),"missing shaders")
    return {"kept":len(before), "added":added, "sha256":digest(dest)}


def update_editor_input(stock, dest):
    # 2019.4.41 UGUI added one serialized bool at the end of InputField.
    # Only the editor asset contains this component in this pinned build.
    file = load(dest)
    obj = file.objects[2528]
    original = obj.get_raw_data()
    expected = "3a758832d789ae512804135bdb12367bb84a159b9c6fbc64392dfe650125026e"
    if obj.type.name != "MonoBehaviour" or hashlib.sha256(original).hexdigest() != expected:
        raise ValueError("Unexpected editor input field")
    index, key = struct.unpack_from("<iq", original, 16)
    if file.externals[index-1].path != "globalgamemanagers.assets" or scripts(
            load(stock/"globalgamemanagers.assets"))[key] != ("UnityEngine.UI.dll","UnityEngine.UI","InputField"):
        raise ValueError("Wrong editor script reference")
    # m_ShouldActivateOnSelect = true, then Unity aligns the field to four bytes.
    obj.set_raw_data(original + b"\x01\0\0\0")
    data = file.save()
    verify = UnityPy.load(data).file
    if set(file.objects) != set(verify.objects):
        raise ValueError("Editor object list changed")
    for k, item in file.objects.items():
        want = obj.data if k == 2528 else item.get_raw_data()
        if verify.objects[k].get_raw_data() != want:
            raise ValueError("Unexpected change in editor object "+str(k))
    dest.write_bytes(data)
    return {"id":2528, "original":expected, "field":"m_ShouldActivateOnSelect", "value":True}


def merge(stock, android, dest):
    src, target = load(stock/"globalgamemanagers"), load(android/"globalgamemanagers")
    if (int(src.target_platform), int(target.target_platform)) != (24, 13):
        raise ValueError("Expected Linux and Android players")
    s, a = managers(src), managers(target)
    # Retain the Android player's build identity, runtime types, API choices and license settings.
    # Original object IDs are used in the unmodified serialized scenes and shared assets.
    for ext in target.externals:
        if ext.path == "globalgamemanagers.assets":
            ext.path = "bridge.assets"
        if ext.path == "sharedassets0.assets":
            ext.path = "bridge-scene.assets"
    mapping = {0: 0}
    paths = [ext.path for ext in target.externals]
    for i, ext in enumerate(src.externals, start=1):
        if ext.path not in paths:
            target.externals.append(ext)
            paths.append(ext.path)
        mapping[i] = paths.index(ext.path)+1
    expected = {key: obj.read_typetree() for key, obj in a.items()}
    for key in ("InputManager", "TagManager", "AudioManager", "TimeManager", "PhysicsManager",
                "Physics2DSettings", "QualitySettings", "ResourceManager", "ScriptMapper", "GraphicsSettings",
                "BuildSettings", "MonoManager"):
        original = s[key].read_typetree()
        remap(original, mapping)
        if key == "BuildSettings":
            settings = a[key].read_typetree()
            settings["scenes"] = original["scenes"]
            settings["usesOnMouseEvents"] = original["usesOnMouseEvents"]
            original = settings
        if key == "GraphicsSettings":
            settings = a[key].read_typetree()
            defines = settings["m_ShaderDefinesPerShaderCompiler"]
            if not any(d["shaderPlatform"] == 9 for d in defines):
                raise ValueError("Missing GLES3 shader definitions")
            for tier in ("Tier1", "Tier2", "Tier3"):
                values = settings["m_TierSettings_"+tier]
                if not values["useCascadedShadowMaps"] or not values["enableLPPV"]:
                    raise ValueError("Re-export Android player for screen-space shadows and probe volumes")
            original["m_ShaderDefinesPerShaderCompiler"] = defines
        if key == "MonoManager":
            stock_scripts = scripts(load(stock/"globalgamemanagers.assets"))
            bridge_scripts = scripts(load(android/"globalgamemanagers.assets"))
            seen = set(stock_scripts.values())
            settings = a[key].read_typetree()
            extras = [p for p in settings["m_Scripts"] if p["m_FileID"] == paths.index("bridge.assets")+1
                      and bridge_scripts[p["m_PathID"]] not in seen]
            settings["m_Scripts"] = original["m_Scripts"] + extras
            original = settings
        expected[key] = original
        a[key].save_typetree(original)
    dest.write_bytes(target.save())
    reread = managers(load(dest))
    for name in a:
        if reread[name].read_typetree() != expected[name]:
            raise ValueError("Did not round-trip "+name)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--game", type=Path, default=ROOT.parent / "KSP")
    parser.add_argument("--stage", action="store_true")
    targets = {"arm64-v8a": "native"}
    parser.add_argument("--abi", choices=targets, default="arm64-v8a")
    args = parser.parse_args()
    source = args.game.resolve() / "KSP_Data"
    OUT.mkdir(exist_ok=True)
    report = audit(source)
    (OUT/"scene-baseline.json").write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding="utf-8")
    rows = report["scenes"]
    print("Scenes", len(rows), "components", sum(len(r["bindings"]) for r in rows),
          "unresolved", sum(r["unresolved"] for r in rows), flush=True)
    if not args.stage:
        return
    if len(rows) != 18 or not rows[0]["name"].endswith("/ksploading.unity"):
        raise ValueError("Unrecognized scene table")
    prefix = targets[args.abi]
    origin = OUT/(prefix+"-gradle/unityLibrary/src/main/assets")
    temp = OUT/(prefix+"-assets")
    if temp.exists():
        if temp.resolve() != OUT.resolve()/(prefix+"-assets") or temp.is_symlink():
            raise ValueError("Invalid stage folder")
        shutil.rmtree(temp)
    shutil.copytree(origin, temp)
    target = temp / "bin/Data"
    player = origin / "bin/Data"
    (target/"globalgamemanagers.assets").rename(target/"bridge.assets")
    (target/"sharedassets0.assets").rename(target/"bridge-scene.assets")
    merge(source, player, target/"globalgamemanagers")
    inspection = json.loads((OUT/"inspection.json").read_text(encoding="utf-8"))
    builtin = "Resources/unity_builtin_extra"
    extra = include_builtins(source/builtin, target/builtin, inspection["Sha256"]["KSP_Data/"+builtin])
    (OUT/f"{prefix}-builtins.json").write_text(json.dumps(extra, indent=2),encoding="utf8")
    serialized = {a["Path"] for a in inspection["Assets"] if a["Target"] == 24}
    android = load(player/"globalgamemanagers")
    shader_cache = OUT / "gles"
    graphics = json.loads((shader_cache/"report.json").read_text(encoding="utf8"))
    if sum(len(x["shaders"]) for x in graphics.values()) != 243:
        raise ValueError("Expected 243 stock shaders")
    checked = set()
    for path in source.iterdir():
        if not path.is_file() or not path.name.startswith(("globalgamemanagers.assets","resources.","sharedassets","level")):
            continue
        dst = target / path.name
        shutil.copyfile(path, dst)
        name = "KSP_Data/"+path.name
        if digest(dst) != inspection["Sha256"][name]:
            raise ValueError("Stock file mismatch "+path.name)
        if name in serialized:
            stage_serialized(dst, inspection["Sha256"][name],android,checked)
        if path.name in graphics:
            conversion = graphics[path.name]
            if conversion["original"] != inspection["Sha256"][name]:
                raise ValueError("GLES input mismatch "+path.name)
            shutil.copyfile(shader_cache/path.name,dst)
            if digest(dst) != conversion["android"]:
                raise ValueError("GLES output mismatch "+path.name)
            if path.name == "sharedassets6.assets":
                conversion["inputField"] = update_editor_input(source, dst)
                conversion["android"] = digest(dst)
                conversion["unchanged"] -= 1
    (OUT/f"{prefix}-graphics.json").write_text(json.dumps(graphics,indent=2),encoding="utf8")
    print("Serialized native layouts checked:",len(checked))
    packaged = audit(target)
    def bindings(data):
        return [{k: v for k, v in row.items() if k != "hash"} for row in data["scenes"]]
    if bindings(report) != bindings(packaged):
        raise ValueError("Scene table or script bindings changed")
    (OUT/f"scene-{prefix}.json").write_text(json.dumps(packaged, indent=2, ensure_ascii=False), encoding="utf-8")
    print("Scene bindings match original. Splash flag stock / Android:", report["showSplash"], packaged["showSplash"])


if __name__ == "__main__":
    main()
