# SPDX-License-Identifier: GPL-3.0-or-later
"""Convert stock Unity 2019 GLCore shader variants to GLES in the build cache."""
from pathlib import Path
from hashlib import sha256
import gc
import json
import re
import struct
import lz4.block
import UnityPy
import argparse

OUT=Path(__file__).resolve().parents[1]/"out"
CACHE=OUT/"gles"
TYPES={6:3, 7:3, 8:3}
VERSION=re.compile(rb"^#version (150|330|420)\s*$",re.M)
EXT=re.compile(rb"^#extension GL_ARB_(explicit_attrib_location|shader_bit_encoding|shading_language_420pack|shader_storage_buffer_object) : (?:require|enable)\s*$",re.M)
PRECISION=(b"\nprecision highp float;\nprecision highp int;\nprecision highp sampler2D;\nprecision highp samplerCube;\n"
           b"precision highp sampler3D;\nprecision highp sampler2DShadow;\n"
           b"precision highp samplerCubeShadow;\nprecision highp sampler2DArray;\n"
           b"precision highp sampler2DArrayShadow;\n")


def integer(buf,pos):
    return struct.unpack_from("<I",buf,pos)[0]


def variant(raw):
    v,api=struct.unpack_from("<II",raw)
    if v!=201806140 or api not in TYPES:
        raise ValueError((v,api))
    pos=24
    for _ in range(2):
        n=integer(raw,pos)
        pos+=4
        for _ in range(n):
            pos=(pos+4+integer(raw,pos)+3)&~3
    size=integer(raw,pos)
    body=raw[pos+4:pos+4+size]
    if len(body)!=size:
        raise ValueError("Bad shader length")
    if body:
        # GLES 3.10 can use the same explicit sampler locations as GLCore.
        # Keep them in sync with Unity's serialized texture binding indices.
        version=b"#version 310 es"
        body,changes=VERSION.subn(version+PRECISION,EXT.sub(b"",body))
        if not changes:
            raise ValueError("Missing GLSL version")
    prefix=raw[:4]+struct.pack("<I",TYPES[api])+raw[8:pos]
    return prefix+struct.pack("<I",len(body))+body+bytes(-len(body)%4)+raw[(pos+4+size+3)&~3:]


def programs(tree):
    if isinstance(tree,dict):
        if "m_GpuProgramType" in tree:
            tree["m_GpuProgramType"]=TYPES[tree["m_GpuProgramType"]]
        else:
            for child in tree.values():
                programs(child)
    elif isinstance(tree,(list,tuple)):
        for child in tree:
            programs(child)


def translate(t):
    if t["platforms"]!=[15]:
        raise ValueError(t["platforms"])
    blob=bytes(t["compressedBlob"])
    src=[lz4.block.decompress(blob[p:p+n],uncompressed_size=u) for p,n,u in zip(t["offsets"][0],
         t["compressedLengths"][0],t["decompressedLengths"][0],strict=True)]
    count=integer(src[0],0)
    dst=[bytearray() for _ in src]
    dst[0].extend(src[0][:4+count*12])
    for i in range(count):
        p=4+i*12
        offset,size,chunk=struct.unpack_from("<III",src[0],p)
        item=variant(src[chunk][offset:offset+size])
        struct.pack_into("<III",dst[0],p,len(dst[chunk]),len(item),chunk)
        dst[chunk].extend(item)
    result=bytearray()
    for i,buf in enumerate(dst):
        packed=lz4.block.compress(buf,store_size=False)
        if lz4.block.decompress(packed,uncompressed_size=len(buf))!=buf:
            raise ValueError("Shader compression failed")
        t["offsets"][0][i]=len(result)
        t["compressedLengths"][0][i]=len(packed)
        t["decompressedLengths"][0][i]=len(buf)
        result.extend(packed)
    t["compressedBlob"]=list(result)
    t["platforms"]=[9]
    programs(t["m_ParsedForm"])
    return count


def digest(data):
    return sha256(data).hexdigest().upper()


def convert(path,source_hash):
    if digest(path.read_bytes())!=source_hash:
        raise ValueError(path)
    f=UnityPy.load(str(path)).file
    shaders=[o for o in f.objects.values() if o.type.name=="Shader"]
    if not shaders:
        return
    expected={}
    names=[]
    for obj in shaders:
        t=obj.read_typetree()
        variants=translate(t)
        names.append([obj.path_id,t["m_ParsedForm"]["m_Name"],variants])
        obj.save_typetree(t)
        expected[obj.path_id]=digest(obj.data)
    f._m_target_platform=13
    f.unity_version="2019.4.41f2"
    output=CACHE/path.name
    output.write_bytes(f.save())
    check=UnityPy.load(str(output)).file
    if set(f.objects)!=set(check.objects) or [a.path for a in f.externals]!=[a.path for a in check.externals]:
        raise ValueError("Object table or dependencies changed in "+path.name)
    for k,obj in check.objects.items():
        if k in expected:
            if digest(obj.get_raw_data())!=expected[k] or obj.read().platforms!=[9]:
                raise ValueError("Converted shader did not round trip")
        elif obj.get_raw_data()!=f.objects[k].get_raw_data():
            raise ValueError("Non-shader object changed: "+path.name+" "+str(k))
    print(path.name,len(shaders),"shaders",len(f.objects)-len(shaders),"unchanged objects",flush=True)
    return dict(original=source_hash,android=digest(output.read_bytes()),shaders=names,unchanged=len(f.objects)-len(shaders))


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--game",type=Path,default=OUT.parents[1]/"KSP")
    args=parser.parse_args()
    CACHE.mkdir(exist_ok=True)
    files=json.loads((OUT/"inspection.json").read_text(encoding="utf8"))["Sha256"]
    report=CACHE/"report.json"
    stamp=CACHE/"tool.sha256"
    version=digest(Path(__file__).read_bytes())
    if report.exists() and stamp.exists() and stamp.read_text(encoding="ascii")==version:
        table=json.loads(report.read_text(encoding="utf8"))
        if all(i["original"]==files.get("KSP_Data/"+n) and (CACHE/n).is_file()
               and digest((CACHE/n).read_bytes())==i["android"] for n,i in table.items()):
            print("Verified cached GLES resources")
            return
    table={}
    for name,sha in files.items():
        if name.startswith("KSP_Data/") and name.endswith(".assets"):
            path=args.game/"KSP_Data"/Path(name).name
            info=convert(path,sha)
            if info:
                table[path.name]=info
            gc.collect()
    (CACHE/"report.json").write_text(json.dumps(table,indent=2),encoding="utf8")
    stamp.write_text(version,encoding="ascii")
    print(sum(len(i["shaders"]) for i in table.values()),"total shaders")


if __name__=="__main__":
    main()
