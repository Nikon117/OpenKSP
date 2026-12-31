# SPDX-License-Identifier: GPL-3.0-or-later
"""Build the private, lazily loaded Unity bundle reader for the Android bridge."""
import argparse
import hashlib
import io
from pathlib import Path
import subprocess
import tempfile
import urllib.request
import zipfile

from roslyn import compiler

ROOT = Path(__file__).resolve().parents[1]
EDITOR = ROOT.parent / "Tools/Unity/2019.4.41f2/Editor"
SOURCE = ROOT / "native/bundleimport"
OUT = ROOT / "out/mono-game/bundle-import"
LIB = "AssetsTools.NET.dll"
IMPORTER = "OpenKSP.BundleImport.dll"
PACKAGE = "assetstools.net.3.0.4.nupkg"
URL = "https://api.nuget.org/v3-flatcontainer/assetstools.net/3.0.4/" + PACKAGE
PACKAGE_SHA = "8c3e3844ec0dacd192cb158993deeb8f4e5ae08f31f994c7db8a55580a4548db"
LIB_SHA = "9e04a8fb2040866827981f00d0c212dbfd4bdeb72ea4d659a7b206d4b7608d58"


def verified(data, expected):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError("Unexpected hash for the AssetsTools.NET dependency")
    return data


def publish(source, name):
    target = OUT / name
    if target.resolve() != target or target.is_symlink():
        raise ValueError("Linked output " + name)
    if not target.exists() or target.read_bytes() != source.read_bytes():
        source.replace(target)
    return target


def dependency(tmp, offline):
    if offline is not None:
        data = offline.read_bytes()
    elif (OUT / PACKAGE).is_file():
        data = (OUT / PACKAGE).read_bytes()
    else:
        with urllib.request.urlopen(URL, timeout=90) as stream:
            data = stream.read()
    with zipfile.ZipFile(io.BytesIO(verified(data, PACKAGE_SHA))) as archive:
        dll = verified(archive.read("lib/net40/" + LIB), LIB_SHA)
    (tmp / PACKAGE).write_bytes(data)
    publish(tmp / PACKAGE, PACKAGE)
    (tmp / LIB).write_bytes(dll)
    return publish(tmp / LIB, LIB)


def build(editor, offline=None):
    if OUT.resolve() != OUT:
        raise ValueError("Unexpected build output link")
    OUT.mkdir(parents=True, exist_ok=True)
    jit = editor / "Data/MonoBleedingEdge/lib/mono/unityjit"
    with tempfile.TemporaryDirectory(dir=OUT) as work:
        tmp = Path(work)
        library = dependency(tmp, offline)
        output = tmp / IMPORTER
        refs = [jit / (name + ".dll") for name in ("mscorlib", "System", "System.Core")]
        subprocess.run(["dotnet", compiler(), "-nologo", "-noconfig", "-nostdlib+", "-deterministic+",
                        "-target:library", "-optimize+", "-warnaserror+", "-langversion:7.3",
                        "-out:" + str(output), *["-r:" + str(p) for p in refs + [library]],
                        *sorted(SOURCE.glob("*.cs"))], check=True)
        return library, publish(output, IMPORTER), SOURCE / "NOTICE.md"


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--editor", type=Path, default=EDITOR)
    parser.add_argument("--package", type=Path, help="Use a previously downloaded NuGet archive")
    args = parser.parse_args()
    for item in build(args.editor.resolve(), args.package):
        print(hashlib.sha256(item.read_bytes()).hexdigest(), item.relative_to(ROOT))
