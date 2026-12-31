# SPDX-License-Identifier: GPL-3.0-or-later
"""Compile the Unity 2019 Mono integration against the local player ABI on Windows."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUT = ROOT/"out/mono-bridge"
MONO = ROOT/".local/unitymono2019"
BIN = Path(os.environ["ANDROID_HOME"])/"ndk/27.2.12479018/toolchains/llvm/prebuilt/windows-x86_64/bin"
TARGETS = {"arm64-v8a": ("aarch64-linux-android24", "native-gradle")}


def symbols(file):
    raw = subprocess.check_output([BIN/"llvm-nm.exe","-D","--defined-only",file]).decode()
    return {s.split()[-1] for s in raw.splitlines() if s.strip()}


def build(abi):
    target, export = TARGETS[abi]
    folder = OUT/abi
    folder.mkdir(parents=True,exist_ok=True)
    system = ROOT/"out"/export/"unityLibrary/src/main/jniLibs"/abi
    requests = {s.decode() for s in re.findall(rb'\bil2cpp_[a-z0-9_]+(?=\x00)',(system/"libunity.so").read_bytes())}
    required = requests & symbols(system/"libil2cpp.so")
    if len(required)!=222:
        raise ValueError(f"Expected 222 player symbols, got {len(required)}")
    flags = [BIN/"clang.exe","--target="+target,"-std=gnu11","-Wall","-Wextra","-Werror",
             "-Wno-unused-parameter","-fPIC","-O2","-g","-DOPENKSP_BDWGC",
             "-I"+str(MONO/"include/mono-2.0")]
    objects = []
    for path in sorted(HERE.glob("*.c")):
        obj = folder/(path.stem+".o")
        subprocess.run(flags+["-c",path,"-o",obj],check=True)
        objects.append(obj)
    libs = ["-shared","-Wl,-z,defs,-z,max-page-size=16384,-soname,libil2cpp.so",
            "-L"+str(MONO/abi),"-lmonobdwgc-2.0","-llog","-ldl"]
    binary = folder/"libil2cpp.so"
    subprocess.run(flags+objects+libs+["-o",binary],check=True)
    missing = required-symbols(binary)
    (folder/"coverage.json").write_text(json.dumps({"required":sorted(required),"unsupported":sorted(missing)},indent=2))
    print(abi, len(required)-len(missing), "of",len(required),"exports bound. Unbound:", sorted(missing))
    if missing:
        raise ValueError("Player export mismatch")


if __name__=="__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    group = ap.add_mutually_exclusive_group()
    group.add_argument("--arm64", action="store_true", help="Build the ARM64 player bridge")
    args = ap.parse_args()
    build("arm64-v8a")
