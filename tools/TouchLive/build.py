# SPDX-License-Identifier: GPL-3.0-or-later
"""Build the Android touch host with its built-in controls and artwork."""
import argparse
import json
import re
import struct
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
EDITOR = ROOT.parent / "Tools/Unity/2019.4.41f2/Editor"
MONO = EDITOR / "Data/MonoBleedingEdge"
ENGINE = MONO.parent / "PlaybackEngines/AndroidPlayer/Variations/mono/Managed"
JIT = MONO / "lib/mono/unityjit"
KSP = ROOT.parent / "KSP/KSP_Data/Managed"
OUT = ROOT / "out/mono-game"
HOST = OUT / "touch-live"
TOUCH = "OpenKSP.Touch.dll"
BRIDGE = "OpenKSP.Bridge.dll"

# Freeze the existing Unity and KSP call signatures independently of the
# internals of future payloads. Generate typed calls with no per-frame reflection.
ROUTES = {
    "Bindings": [
        "void FixedTick()",
        "bool Bound(bool physical, object source, int slot, int phase)",
        "bool DirectHeld(bool physical, object source, int slot)",
        "bool Raw(bool physical, KeyCode code, int phase)",
        "bool Named(bool physical, string name, int phase)",
        "bool Special(bool physical, KeyCode code, int phase)",
        "float MergeAxis(float physical, object source)",
        "bool Neutral(bool physical, object source)",
        "float SampleThrottle(float sample, ref float throttle)",
    ],
    "Pointer": [
        "Vector3 Position(Vector3 raw)", "Vector2 Wheel(Vector2 raw)",
        "float Axis(string name, float raw)", "bool Button(int button, bool raw, int phase)",
        "int UiCount(int raw)", "bool UiTouch(bool raw)", "bool UiMouse(bool raw)",
    ],
    "Surface": ["void Cancel()", "void Update()", "void Render()"],
}


def routes(namespace):
    stub = ["using UnityEngine;", "namespace OpenKSP.TouchLayer {"]
    api = ["public interface ILiveV1 {", "bool Idle { get; }", "void Stop();"]
    impl = ["using UnityEngine;", "namespace " + namespace + " {",
            "public sealed class Entry : OpenKSP.TouchLayer.ILiveV1 {",
            "public bool Idle { get { return Pointer.Idle && Hooks.Idle; } }",
            "public void Stop() { try { Hooks.Stop(); } finally { Surface.Cancel(); Pointer.Begin(false); } }"]
    for owner, methods in ROUTES.items():
        stub.append("public static class " + owner + " {")
        for signature in methods:
            api.append(signature + ";")
            header, args = signature[:-1].split("(")
            ret, method = header.split()
            arguments = [("ref " if arg.startswith("ref ") else "") + arg.split()[-1]
                         for arg in args.split(", ") if arg]
            call = method + "(" + ", ".join(arguments) + ")"
            target = "Hooks" if method == "Render" else owner
            impl.append("public " + signature + " => " + target + "." + call + ";")
            stub.append("public static " + signature + " {")
            if method == "Update":
                stub.append("Host.Update();")
            else:
                statement = "" if ret == "void" else "return "
                stub.append("try { " + statement + "Host.Active." + call + "; }")
                if method == "Render":
                    stub.append("catch (ExitGUIException) { throw; }")
                fallback = ""
                if ret != "void":
                    fallback = "return " + ("raw" if owner == "Pointer" else arguments[0]) + ";"
                stub.append("catch (System.Exception e) { Host.Fault(e); " + fallback + " }")
            stub.append("}")
        stub.append("}")
    return "\n".join(stub + api + ["}}"]), "\n".join(impl + ["}}"])


def compile_cs(output, sources, refs, defines, resources=()):
    cmd = [MONO / "bin/mono.exe", MONO / "lib/mono/4.5/mcs.exe",
           "-noconfig", "-nostdlib", "-target:library", "-optimize+", "-out:" + str(output),
           *["-define:" + d for d in defines], *["-r:" + str(r) for r in refs],
           *["-resource:" + str(p) + "," + p.name for p in resources], *sources]
    subprocess.run(cmd, check=True, cwd=ROOT)


def artwork_index(folder, namespace):
    # Runtime-loaded Mono types may lack nested Unity serialization metadata.
    # Resolve identifiers and validate sprite bounds before publishing.
    info = json.loads((folder / "touch.json").read_bytes())
    width, height, cell = (info[k] for k in ("width", "height", "cell"))
    header = (folder / "touch.png").read_bytes()[:24]
    if (info["version"] != 1 or width < 1 or height < 1 or cell <= 0 or len(header) != 24
            or header[:16] != b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR"
            or struct.unpack(">II", header[16:24]) != (width, height)):
        raise ValueError("Bad atlas header")
    lines = ["namespace " + namespace + " { internal static partial class Hooks {",
             f"const int Width={width}, Height={height}, Cell={cell};", "static void Register() {"]
    ids, cells = set(), set()
    for tile in info["entries"]:
        key, x, y = (tile[k] for k in ("id", "x", "y"))
        if (not re.fullmatch(r"[A-Za-z][A-Za-z0-9_-]*", key) or key in ids or (x, y) in cells
                or x % cell or y % cell or not 0 <= x <= width-cell or not 0 <= y <= height-cell):
            raise ValueError("Invalid atlas tile " + key)
        ids.add(key)
        cells.add((x, y))
        lines.append(f'AddTile("{key}", {x}, {y});')
    required = {"layer_face", "layer_rim", "layer_halo", "layer_led", "settings", "gear", "rollLeft",
                "layer_pressed", "layer_square", "layer_squareRim", "layer_stickKnob", "layer_throttleGrip",
                "full", "cutoff", "rollRight", "lights", "brakes", "stage", "sas", "camera", "orbit",
                "up", "down", "left", "right", "forward", "backward", "throttle",
                "rcs", "key_W", "key_A", "key_S", "key_D", "key_Return"}
    if required - ids:
        raise ValueError("Missing control tiles " + ", ".join(sorted(required - ids)))
    return "\n".join(lines + ["}}}"])


def pad_catalog(folder, ns):
    info = json.loads((folder / "touch.json").read_bytes())
    rows = []
    for e in info["entries"]:
        binding, glyph = e["binding"], e["id"]
        if not binding or binding == "AXIS_THROTTLE":
            continue
        if not re.fullmatch(r"[A-Za-z][A-Za-z0-9_]*", binding) or not re.fullmatch(r"[A-Za-z][A-Za-z0-9_]*", glyph):
            raise ValueError("Bad control " + glyph)
        key = e["kind"] == "key"
        code = 'KeyCode.' + binding if key else 'KeyCode.None'
        value = 'null' if key else '"' + binding + '"'
        rows.append(f'new Choice("{glyph}", {value}, {code}),')
    return ("using UnityEngine; namespace " + ns + " { internal static partial class Hooks {\n"
            "static readonly Choice[] catalog = new Choice[] {\n" + "\n".join(rows) + "\n}; }}")


def implementation(work, namespace, artwork, resources):
    """Build one isolated input implementation, with its own Unity state."""
    work.mkdir(exist_ok=True)
    _, entry = routes(namespace)
    sources = []
    paths = [*sorted((ROOT / "native/touch").glob("*.cs")), HERE / "Hooks.cs"]
    if artwork:
        paths.append(HERE / "Artwork.cs")
        folder = ROOT / "art/touch"
        resources.append(folder / "touch.png")
        if artwork == "controls":
            paths += [HERE / "FlightPad.cs", HERE / "PadEditor.cs", HERE / "PadMenus.cs", HERE / "PadWheel.cs",
                      HERE / "PadMotion.cs", HERE / "PadAxes.cs", HERE / "PadRcs.cs",
                      HERE / "ActionCatalog.cs"]
            (work / "Catalog.cs").write_text(pad_catalog(folder, namespace), encoding="utf-8")
            sources.append(work / "Catalog.cs")
            resources.append(folder / "stick.png")
        (work / "Atlas.cs").write_text(artwork_index(folder, namespace), encoding="utf-8")
        sources.append(work / "Atlas.cs")
    for path in paths:
        source = path.read_text(encoding="utf-8-sig")
        target = work / path.name
        if artwork == "controls":
            # Keep the regular gestures and pad processing in one implementation.
            source = "#define OPENKSP_CONTROLS\n" + source
        target.write_text(source.replace("namespace OpenKSP.TouchLayer", "namespace " + namespace), encoding="utf-8")
        sources.append(target)
    (work / "Entry.cs").write_text(entry, encoding="utf-8")
    sources.append(work / "Entry.cs")
    return sources


def references():
    refs = [JIT / n for n in ("mscorlib.dll", "System.dll", "System.Core.dll")]
    refs += sorted(ENGINE.glob("UnityEngine*.dll"))
    return refs + [KSP / n for n in ("Assembly-CSharp.dll", "Assembly-CSharp-firstpass.dll", "UnityEngine.UI.dll")]


def check_textures(output):
    compiled = output.read_bytes()
    for name in ("touch.png", "stick.png"):
        texture = (ROOT / "art/touch" / name).read_bytes()
        if not texture.startswith(b"\x89PNG\r\n\x1a\n") or texture not in compiled:
            raise ValueError("Missing or malformed embedded texture " + name)


def compile_startup(work):
    resources = []
    ns = "OpenKSP.StartupControls"
    shim, _ = routes(ns)
    sources = implementation(work / "controls", ns, "controls", resources)
    (work / "Routes.cs").write_text(shim, encoding="utf-8")
    sources.extend([work / "Routes.cs", HERE / "Host.cs"])
    output = work / TOUCH
    compile_cs(output, sources, references(), ["OPENKSP_LIVE"], resources)
    check_textures(output)
    return output


def compile_bridge(work, touch, *, rebuild=True):
    if rebuild:
        subprocess.run([sys.executable, "-B", ROOT / "tools/build_bundle_import.py", "--editor", EDITOR], check=True)
    folder = OUT / "bundle-import"
    compile_cs(work / BRIDGE,
               [ROOT / "native" / n for n in ("Lifecycle.cs", "KeyboardFrames.cs", "ScreenModes.cs",
                                             "ChineseChoices.cs", "DesktopOrder.cs", "BundleRoutes.cs", "BundleDiscovery.cs",
                                             "BundleInputs.cs")],
               [JIT / "mscorlib.dll", JIT / "System.dll", JIT / "System.Core.dll",
                ENGINE / "UnityEngine.CoreModule.dll", ENGINE / "UnityEngine.SharedInternalsModule.dll",
                touch],
               ["OPENKSP_TOUCH", "OPENKSP_LIVE", "OPENKSP_BUNDLE_IMPORT"],
               [folder / "AssetsTools.NET.dll", folder / "OpenKSP.BundleImport.dll",
                ROOT / "native/bundleimport/NOTICE.md"])


def build_controls(game, editor):
    global EDITOR, MONO, ENGINE, JIT, KSP
    EDITOR = editor.resolve(strict=True)
    MONO = EDITOR / "Data/MonoBleedingEdge"
    ENGINE = MONO.parent / "PlaybackEngines/AndroidPlayer/Variations/mono/Managed"
    JIT = MONO / "lib/mono/unityjit"
    KSP = game.resolve(strict=True) / "KSP_Data/Managed"
    if HOST.resolve() != HOST:
        raise ValueError("Unexpected controls output link")
    HOST.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=HOST) as tmp:
        work = Path(tmp)
        touch = compile_startup(work)
        compile_bridge(work, touch)
        for name in (TOUCH, BRIDGE):
            (work / name).replace(HOST / name)
    subprocess.run(["dotnet", "run", "--project", ROOT / "tools/MonoStage", "-c", "Release", "--",
                    ROOT, game.resolve(), EDITOR, "--controls"], check=True)
    check_textures(HOST / "Managed" / TOUCH)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, default=ROOT.parent / "KSP")
    parser.add_argument("--editor", type=Path, default=EDITOR)
    parser.add_argument("--controls", action="store_true", help="Build controls and all Android assemblies from source")
    args = parser.parse_args()
    build_controls(args.game, args.editor)


if __name__ == "__main__":
    main()
