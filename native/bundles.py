# SPDX-License-Identifier: GPL-3.0-or-later
"""Retarget the platform metadata in TypeTree-bearing UnityFS data, never the source directory."""
import argparse
from collections import Counter
from hashlib import sha256
from pathlib import Path
from UnityPy.streams import EndianBinaryReader
import gc
import json
import struct
import UnityPy

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "out"
DEST = OUT/"android-bundles"


def raw(part):
    return part.reader.bytes if hasattr(part, "reader") else part.bytes


def adapt(bundle, path, depth=0):
    if depth>1:
        raise ValueError("Unexpected nested bundle")
    if bundle.signature!="UnityFS":
        raise ValueError("Unrecognized bundle "+str(path))
    spec = {}
    payloads = {}
    for name, part in tuple(bundle.files.items()):
        data = bytearray(raw(part))
        if hasattr(part, "reader"):
            platform=int(part.target_platform)
            if not part._enable_type_tree or data[16]!=0 or platform not in (5,25):
                raise ValueError("Unexpected build target or missing type tree in "+str(path))
            changed={}
            for obj in part.objects.values():
                if obj.type.name!="TextAsset" or obj.read().m_Name not in ("squadcorefx_windows_bundle","squadcorefx_linux_bundle"):
                    continue
                original=obj.get_raw_data()
                start=original.index(b"UnityFS\0")
                size=struct.unpack_from("<I",original,start-4)[0]
                nested=UnityPy.load(original[start:start+size]).file
                blob,_=adapt(nested,path,depth+1)
                updated=original[:start-4]+struct.pack("<I",len(blob))+blob
                updated+=bytes(-len(updated)%4)
                obj.set_raw_data(updated)
                changed[obj.path_id]=updated
            if changed:
                data=bytearray(part.save())
                check=UnityPy.load(bytes(data)).file
                if set(part.objects)!=set(check.objects):
                    raise ValueError("Nested bundle object IDs changed")
                for obj in part.objects.values():
                    if check.objects[obj.path_id].get_raw_data()!=changed.get(obj.path_id,obj.get_raw_data()):
                        raise ValueError("Unexpected nested object change")
            offset = data.index(b"\0",20)+1
            if struct.unpack_from("<I",data,offset)[0]!=platform or not data[offset+4]:
                raise ValueError("Unexpected header in "+str(path))
            struct.pack_into("<I",data,offset,13)
            spec[name] = part.unity_version
            converted = EndianBinaryReader(bytes(data))
            converted.flags=part.flags
            bundle.files[name]=converted
        payloads[name]=sha256(data).digest()
    if not spec:
        raise ValueError("No serialized data in "+str(path))
    output=bundle.save(packer="lz4")
    reread = UnityPy.load(output).file
    if set(reread.files)!=set(payloads):
        raise ValueError("Bundle files changed")
    for name, part in reread.files.items():
        if name in spec and (int(part.target_platform)!=13 or part.unity_version!=spec[name]):
            raise ValueError("Failed to re-read "+name)
        if sha256(raw(part)).digest()!=payloads[name]:
            raise ValueError("Unintended payload change "+name)
    return output,list(spec.values())


def convert(path,destination):
    destination.parent.mkdir(exist_ok=True,parents=True)
    blob, versions=adapt(UnityPy.load(str(path)).file,path)
    destination.write_bytes(blob)
    return versions


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--game", type=Path, default=ROOT.parent/"KSP")
    original = parser.parse_args().game.resolve()
    manifest = json.loads((OUT/"inspection.json").read_text(encoding="utf8"))["Sha256"]
    stats=Counter()
    hashes={}
    for name, digest in manifest.items():
        if not name.startswith("GameData/") or not name.endswith(".ksp"):
            continue
        src = original/name
        dest = DEST/name
        if not src.resolve().is_relative_to(original.resolve()) or not dest.resolve().is_relative_to(DEST.resolve()):
            raise ValueError(name)
        if sha256(src.read_bytes()).hexdigest().upper()!=digest:
            raise ValueError("Stock asset changed "+name)
        stats.update(convert(src,dest))
        hashes[name] = sha256(dest.read_bytes()).hexdigest().upper()
        if len(hashes)%20==0:
            gc.collect()
    if len(hashes)!=195:
        raise ValueError("Unexpected bundle count")
    (OUT/"bundles.json").write_text(json.dumps(hashes,indent=2),encoding="utf8")
    print("Validated",len(hashes),"bundles",stats)


if __name__ == "__main__":
    main()
