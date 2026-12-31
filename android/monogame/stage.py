# SPDX-License-Identifier: GPL-3.0-or-later
"""Prepare an isolated Mono game APK. Read the existing converted assets only."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import struct
import xml.etree.ElementTree as ET
from zipfile import ZipFile
import UnityPy

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "out"
PACKAGE = "org.openksp.monogame"
NS = "http://schemas.android.com/apk/res/android"
ANDROID = "{" + NS + "}"
EDITOR_ASSET = "assets/bin/Data/sharedassets6.assets"
ET.register_namespace("android", NS)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def replace(text, anchor, change):
    if text.count(anchor) != 1:
        raise ValueError("Expected one occurrence of " + anchor)
    return text.replace(anchor, change)


def java(source, stage):
    manifest = ET.parse(source / "AndroidManifest.xml")
    root = manifest.getroot()
    root.attrib.pop("package")
    app = root.find("application")
    app.set(ANDROID + "name", PACKAGE + ".NativeApplication")
    app.set(ANDROID + "label", "OpenKSP Mono")
    app.set(ANDROID + "icon", "@mipmap/app_icon")
    app.set(ANDROID + "allowBackup", "false")
    activity = app.find("activity")
    if activity.get(ANDROID + "name") != "com.unity3d.player.UnityPlayerActivity":
        raise ValueError("Unexpected Unity activity")
    activity.set(ANDROID + "exported", "true")
    ET.SubElement(root, "instrumentation", {ANDROID + "name": PACKAGE + ".ImportData",
                                             ANDROID + "targetPackage": PACKAGE})
    manifest.write(stage / "AndroidManifest.xml", encoding="utf-8", xml_declaration=True)

    src = ROOT / "android/java"
    dest = stage / "java"
    player = Path("com/unity3d/player")
    (dest / player).mkdir(parents=True, exist_ok=True)
    shutil.copyfile(src / player / "OpenKSPPlayer.java", dest / player / "OpenKSPPlayer.java")
    shutil.copyfile(Path(__file__).with_name("GameWindow.java"), dest / player / "GameWindow.java")
    activity = player / "UnityPlayerActivity.java"
    text = (source / "java" / activity).read_text(encoding="utf-8")
    text = replace(text, "new UnityPlayer(this, this)", "new OpenKSPPlayer(this, this)")
    for anchor, hook in (
            ("if (event.getAction() == KeyEvent.ACTION_MULTIPLE)", "if (OpenKSPPlayer.handleExtendedKey(event)) return true;"),
            ("mUnityPlayer.windowFocusChanged(hasFocus);", "if (!hasFocus) OpenKSPPlayer.clearKeys();"),
            ("super.onPause();", "OpenKSPPlayer.clearKeys();")):
        text = replace(text, anchor, hook + "\n        " + anchor)
    focus = "mUnityPlayer.windowFocusChanged(hasFocus);"
    text = replace(text, focus, focus + "\n        if (hasFocus) GameWindow.enter(getWindow());")
    attach = "setContentView(mUnityPlayer);"
    text = replace(text, attach, attach + "\n        GameWindow.attach(getWindow());")
    (dest / activity).write_text(text, encoding="utf-8")
    cache = dest / "org/openksp/monogame/BundleCache.java"
    cache.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(Path(__file__).with_name(cache.name), cache)
    for name in ("NativeApplication.java", "ImportData.java"):
        old = src / "org/openksp/nativeplayer" / name
        new = dest / "org/openksp/monogame" / name
        new.parent.mkdir(parents=True, exist_ok=True)
        text = replace(old.read_text(encoding="utf-8"), "package org.openksp.nativeplayer;", "package " + PACKAGE + ";")
        if name == "ImportData.java":
            text = replace(text, "private int count;", "private int count;\n    private Bundle expected;")
            text = replace(text, "super.onCreate(arguments);", "super.onCreate(arguments);\n        expected = arguments;")
            text = replace(text, "File parent = getTargetContext().getExternalFilesDir(null);", '''int expectedCount = Integer.parseInt(expected.getString("count"));
            long expectedBytes = Long.parseLong(expected.getString("bytes"));
            if (expectedCount <= 0 || expectedBytes <= 0) throw new IOException("Expected a nonempty import");
            File parent = getTargetContext().getExternalFilesDir(null);''')
            text = replace(text, "count != 3384 || total != 5050973334L",
                           "count != expectedCount || total != expectedBytes")
        if name == "NativeApplication.java":
            text = replace(text, "super.onCreate();", '''super.onCreate();
        java.io.File files = java.util.Objects.requireNonNull(getExternalFilesDir(null));
        String game = new java.io.File(files, "KSP").getAbsolutePath();
        String cache = getCacheDir().getAbsolutePath();
        try {
            android.system.Os.setenv("OPENKSP_GAME", game, true);
            android.system.Os.setenv("OPENKSP_CACHE", cache, true);
            android.system.Os.setenv("OPENKSP_MANAGED", game + "/KSP_Data/Managed", true);
            android.system.Os.setenv("OPENKSP_BUNDLES", BundleCache.prepare(getAssets(), files), true);
        } catch (android.system.ErrnoException e) {
            throw new IllegalStateException("Cannot publish Mono paths", e);
        }
        Log.i("OpenKSP.MonoGame", "game=" + game + " cache=" + cache);''')
        new.write_text(text, encoding="utf-8")
    keyboard = (ROOT / "android/keyboard.c").read_text(encoding="utf-8")
    (stage / "keyboard.c").write_text(replace(keyboard, "Java_org_openksp_nativeplayer_NativeApplication_",
                                             "Java_org_openksp_monogame_NativeApplication_"), encoding="utf-8")


def converted_files(prefix):
    origin = OUT / (prefix + "-assets")
    files = {}
    for path in origin.rglob("*"):
        if not path.is_file():
            continue
        key = path.relative_to(origin).as_posix()
        if key.startswith(("bin/Data/Managed/Metadata/", "bin/Data/Managed/Resources/")):
            continue
        if (not key.startswith("bin/Data/") or key.lower().endswith((".dll", ".so", "global-metadata.dat"))
                or (key.startswith("bin/Data/Managed/") and not key.startswith("bin/Data/Managed/etc/"))):
            raise ValueError("Unexpected converted file " + key)
        files["assets/" + key] = path
    required = {"assets/bin/Data/level" + str(i) for i in range(18)}
    required.update(("assets/bin/Data/Managed/etc/mono/config", "assets/bin/Data/Resources/unity_builtin_extra"))
    if not required <= set(files) or len(files) != 90:
        raise ValueError("Expected all 18 original scenes and the converted assets, including Mono config")
    return files


def remove_aot_plugin(origin, stage):
    # Android Mono resolves this stock plug-in from GameData at run time.
    # Its extra imported assembly and script registration were for IL2CPP only.
    game = "assets/bin/Data/globalgamemanagers"
    bridge = "assets/bin/Data/bridge.assets"
    plugin = "KSPSteamCtrlr.dll"
    main = UnityPy.load(str(origin[game])).file
    assets = UnityPy.load(str(origin[bridge])).file
    manager = next(o for o in main.objects.values() if o.type.name == "MonoManager")
    settings = manager.read_typetree()
    assembly = settings["m_AssemblyNames"]
    types = settings["m_AssemblyTypes"]
    if len(assembly) != len(types) or assembly.count(plugin) != 1:
        raise ValueError("Unexpected MonoManager assembly table")
    index = assembly.index(plugin)
    if types[index] != 16:
        raise ValueError("Unexpected KSPSteamCtrlr assembly kind")
    del assembly[index], types[index]
    file_id = [e.path for e in main.externals].index("bridge.assets") + 1
    scripts = [o.path_id for o in assets.objects.values() if o.type.name == "MonoScript"
               and o.read().m_AssemblyName == plugin]
    if len(scripts) != 1:
        raise ValueError("Expected exactly one AOT-only controller script")
    pointer = {"m_FileID": file_id, "m_PathID": scripts[0]}
    if settings["m_Scripts"].count(pointer) != 1:
        raise ValueError("Unexpected AOT controller script pointer")
    settings["m_Scripts"].remove(pointer)
    manager.save_typetree(settings)
    del assets.objects[scripts[0]]
    for key, original in ((game, main), (bridge, assets)):
        dest = stage / key
        dest.write_bytes(original.save())
        output = UnityPy.load(str(dest)).file
        if (output.objects.keys() != original.objects.keys() or
                any(o.get_raw_data() != original.objects[i].get_raw_data() for i, o in output.objects.items()
                    if key != game or i != manager.path_id)):
            raise ValueError("Unexpected object change staging " + key)
        if key == game and output.objects[manager.path_id].read_typetree() != settings:
            raise ValueError("MonoManager table did not round-trip")
    print("Checked", len(assembly), "startup assemblies. GameData controls", plugin, flush=True)


def editor_input(files, stage, *, restore=False):
    # native/stage.py appended m_ShouldActivateOnSelect for the .41 AOT player.
    # MonoStage uses KSP's original .18 UGUI, which ends four bytes earlier.
    source = UnityPy.load(files[EDITOR_ASSET].read_bytes()).file
    component = 2528
    obj = source.objects[component]
    raw = obj.get_raw_data()
    stock = raw[:-4]
    if (obj.type.name != "MonoBehaviour" or raw[-4:] != b"\x01\0\0\0"
            or hashlib.sha256(stock).hexdigest() != "3a758832d789ae512804135bdb12367bb84a159b9c6fbc64392dfe650125026e"):
        raise ValueError("Expected the converted KSP editor InputField")
    index, key = struct.unpack_from("<iq", stock, 16)
    if index < 1 or source.externals[index - 1].path != "globalgamemanagers.assets":
        raise ValueError("Unexpected editor script file")
    scripts = UnityPy.load(files["assets/bin/Data/globalgamemanagers.assets"].read_bytes()).file
    script = scripts.objects[key].read()
    if (script.m_AssemblyName, script.m_Namespace, script.m_ClassName) != ("UnityEngine.UI.dll", "UnityEngine.UI", "InputField"):
        raise ValueError("Unexpected editor script type")
    dest = stage / EDITOR_ASSET
    if restore:
        obj.set_raw_data(stock)
        dest.write_bytes(source.save())
    output = UnityPy.load(dest.read_bytes()).file
    if source.objects.keys() != output.objects.keys():
        raise ValueError("Editor object list changed")
    for path_id, item in source.objects.items():
        expected = stock if path_id == component else item.get_raw_data()
        if output.objects[path_id].get_raw_data() != expected:
            raise ValueError("Unexpected Mono editor object content " + str(path_id))
    print("Verified stock editor InputField and", len(output.objects) - 1, "unchanged objects", flush=True)


def mod_cache(stage, write=False, embed=False):
    # Normal APKs do their own discovery. Keep manually prepared desktop
    # conversions in a separate source directory even across repeated builds.
    root = OUT / "mono-game/mod-bundles"
    dest = stage / ("compat" if embed else "runtime-index") / "openksp"
    if write:
        dest.mkdir(parents=True, exist_ok=True)
    catalog = root / "manifest.json"
    index = {}
    result = {}
    if embed:
        data = json.loads(catalog.read_text(encoding="utf-8"))
        if data["schema"] != 1:
            raise ValueError("Unknown bundle schema")
        for key, rel in data["routes"].items():
            item = data["bundles"][key]
            for name in (key, rel, item["source"]):
                if (not name.startswith("GameData/") or any(c in name for c in "\r\n\t:\\")
                        or not (root/name).resolve().is_relative_to((root/"GameData").resolve())):
                    raise ValueError("Invalid bundle path "+name)
            src = root / rel
            sha = digest(src).upper()
            if sha != item["android"] or item["targetPlatform"] != 13:
                raise ValueError("Invalid Android cache " + key)
            dst = dest / (sha + ".bundle")
            if write:
                shutil.copyfile(src, dst)
            result["assets/openksp/" + dst.name] = sha.lower()
            index[key] = {k:item[k] for k in ("original","source","sourceSHA256","android")}
    raw = json.dumps(index, sort_keys=True).encode("utf-8")
    if write:
        (dest / "bundles.json").write_bytes(raw)
    result["assets/openksp/bundles.json"] = hashlib.sha256(raw).hexdigest()
    if {p.name for p in dest.iterdir()} != {Path(k).name for k in result}:
        raise ValueError("Stale local cache, review " + str(dest))
    print("Checked", len(index), "version-specific Android bundle routes", flush=True)
    return result


def stage_data(prefix, stage, embed=False):
    # Source files are never passed to Gradle as writable paths. Reuse unchanged
    # local copies on repeated builds, and verify all bytes again in the final APK.
    files = converted_files(prefix)
    for key, src in files.items():
        dst = stage / key
        dst.parent.mkdir(parents=True, exist_ok=True)
        if dst.exists() and dst.stat().st_size == src.stat().st_size and dst.stat().st_mtime_ns == src.stat().st_mtime_ns:
            continue
        shutil.copy2(src, dst)
    actual = {p.relative_to(stage).as_posix() for p in (stage / "assets").rglob("*") if p.is_file()}
    if set(files) != actual:
        raise ValueError("Unexpected staged asset paths " + repr(actual ^ set(files)))
    remove_aot_plugin(files, stage)
    editor_input(files, stage, restore=True)
    mod_cache(stage, write=True, embed=embed)
    print("Staged", len(files), "converted assets, including Managed/etc", flush=True)


def stage_libs(abi, stage, source, required_hash):
    mono = ROOT / ".local/unitymono2019" / abi
    libs = [source / "jniLibs" / abi / key for key in ("libmain.so", "libunity.so")]
    libs += [mono / key for key in ("libmonobdwgc-2.0.so", "libMonoPosixHelper.so", "libMonoSupportW.so")]
    bridge = OUT / "mono-bridge" / abi / "libil2cpp.so"
    libs.append(bridge)
    dest = stage / "jniLibs" / abi
    dest.mkdir(parents=True, exist_ok=True)
    hashes = {}
    for path in libs:
        before = digest(path)
        if path == bridge:
            if required_hash and before != required_hash.lower():
                raise ValueError("Bridge changed since requested snapshot")
            if before == digest(source / "jniLibs" / abi / "libil2cpp.so"):
                raise ValueError("Original IL2CPP binary is forbidden")
            print("Taking independent native bridge snapshot", before, flush=True)
        target = dest / path.name
        shutil.copyfile(path, target)
        if digest(target) != before:
            raise ValueError("Changed during copy: " + path.name)
        hashes[target.relative_to(stage).as_posix().replace("jniLibs/", "lib/")] = before
    (stage / "snapshot.json").write_text(json.dumps(hashes, indent=2), encoding="utf-8")


def verify(apk, prefix, stage, abi, embed=False):
    expected = json.loads((stage / "snapshot.json").read_text(encoding="utf-8"))
    expected.update(mod_cache(stage, embed=embed))
    expected["lib/" + abi + "/libkeyboard.so"] = digest(stage / "jniLibs" / abi / "libkeyboard.so")
    files = converted_files(prefix)
    editor_input(files, stage)
    for name, path in files.items():
        if name in ("assets/bin/Data/globalgamemanagers", "assets/bin/Data/bridge.assets", EDITOR_ASSET):
            path = stage / name
        expected[name] = digest(path)
    with ZipFile(apk) as zipfile:
        for entry in zipfile.infolist():
            path = entry.filename
            if path.lower().endswith((".dll", "global-metadata.dat")):
                raise ValueError("Unexpected managed entry " + path)
            if not path.startswith(("assets/", "lib/")):
                continue
            with zipfile.open(entry) as stream:
                if expected.pop(path, None) != hashlib.file_digest(stream, "sha256").hexdigest():
                    raise ValueError("Unexpected or changed APK entry " + path)
    if expected:
        raise ValueError("Missing APK entries: " + repr(expected.keys()))
    print("Verified seven libraries, 90 converted assets, no in-package DLLs, Metadata or Managed/Resources")


def main():
    ap = argparse.ArgumentParser()
    targets = {"arm64-v8a": "native"}
    ap.add_argument("abi", choices=targets)
    ap.add_argument("--bridge-hash")
    ap.add_argument("--verify", type=Path)
    ap.add_argument("--prepare-only", action="store_true")
    ap.add_argument("--reuse-snapshot", action="store_true")
    ap.add_argument("--embed-local-cache", action="store_true", help="Include an explicit local conversion profile")
    args = ap.parse_args()
    prefix = targets[args.abi]
    stage = OUT / "monogame" / args.abi
    source = OUT / (prefix + "-gradle") / "unityLibrary/src/main"
    if args.verify:
        verify(args.verify, prefix, stage, args.abi, embed=args.embed_local_cache)
        return
    stage.mkdir(parents=True, exist_ok=True)
    if args.reuse_snapshot:
        snapshot = json.loads((stage / "snapshot.json").read_text(encoding="utf-8"))
        for name, expected in snapshot.items():
            if digest(stage / name.replace("lib/", "jniLibs/", 1)) != expected:
                raise ValueError("Changed snapshot " + name)
    elif not args.prepare_only:
        stage_libs(args.abi, stage, source, args.bridge_hash)
    java(source, stage)
    stage_data(prefix, stage, embed=args.embed_local_cache)


if __name__ == "__main__":
    main()
