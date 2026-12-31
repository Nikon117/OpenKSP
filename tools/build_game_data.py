# SPDX-License-Identifier: GPL-3.0-or-later
"""Assemble the private KSP/ tree for Android/data/org.openksp.monogame/files/."""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path, PurePosixPath
import tempfile
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "out"
HOST = OUT / "mono-game/touch-live"
STOCK_FILES = {"LegalNotice.txt", "PartDatabase.cfg", "Physics.cfg", "SteamDep.txt",
               "buildID.txt", "buildID64.txt", "readme.txt"}
STOCK_FOLDERS = ("GameData/Squad/", "Ships/", "saves/scenarios/", "saves/training/")


def inventory(game):
    checked = json.loads((OUT / "inspection.json").read_bytes())
    stock = checked["Sha256"]
    bundles = json.loads((OUT / "bundles.json").read_bytes())
    if checked["Errors"] or len(bundles) != 195 or set(bundles) != {
            name for name in stock if name.startswith("GameData/") and name.endswith(".ksp")}:
        raise ValueError("Incomplete stock inspection or Android bundles")
    for name, digest in stock.items():
        if name in STOCK_FILES or name.startswith(STOCK_FOLDERS):
            if name in bundles:
                yield name, OUT / "android-bundles", name, bundles[name]
            else:
                yield name, game, name, digest

    report = json.loads((HOST / "managed.json").read_bytes())
    plugin = report["pluginInGameData"]
    if stock.get(plugin["path"]) != plugin["sha256"]:
        raise ValueError("Stock controller changed")
    rows = report["assemblies"]
    if (Counter(row["origin"] for row in rows) != {"KSP": 15, "unityjit": 14, "AndroidPlayer": 58, "OpenKSP": 2}
            or {row["name"] for row in rows if row["origin"] == "OpenKSP"} !=
            {"OpenKSP.Bridge.dll", "OpenKSP.Touch.dll"}):
        raise ValueError("Expected the complete Android controls build")
    for row in rows:
        name = row["name"]
        if Path(name).name != name or not name.endswith(".dll"):
            raise ValueError("Unexpected assembly name " + name)
        yield "KSP_Data/Managed/" + name, HOST / "Managed", name, row["sha256"]


def build(game):
    dest = OUT / "OpenKSP-Data-arm64.zip"
    if dest.resolve() != dest:
        raise ValueError("Unexpected data output link")
    paths = set()
    with tempfile.TemporaryDirectory(dir=OUT) as temp:
        target = Path(temp) / dest.name
        with ZipFile(target, "x") as archive:
            for name, base, rel, expected in sorted(inventory(game)):
                path = PurePosixPath(name)
                src = base / rel
                if (path.is_absolute() or path.as_posix() != name or ".." in path.parts or
                        any(c in name for c in "\r\n\t:\\") or name.casefold() in paths or
                        not src.is_file() or src.resolve() != src or not src.is_relative_to(base)):
                    raise ValueError("Invalid or duplicate Android file " + name)
                paths.add(name.casefold())
                digest = sha256()
                with src.open("rb") as source, archive.open("KSP/" + name, "w") as output:
                    while chunk := source.read(1024 * 1024):
                        digest.update(chunk)
                        output.write(chunk)
                if digest.hexdigest().upper() != expected.upper():
                    raise ValueError("Source changed during packaging: " + name)
        if len(paths) != 3100:
            raise ValueError(f"Expected 3100 original data and controls files, got {len(paths)}")
        with ZipFile(target) as archive:
            bad = archive.testzip()
            if bad is not None:
                raise ValueError("Bad Android data entry " + bad)
        target.replace(dest)
    print(dest, len(paths), "files")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--game", type=Path, required=True)
    build(parser.parse_args().game.resolve(strict=True))
