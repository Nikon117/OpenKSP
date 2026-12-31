# SPDX-License-Identifier: GPL-3.0-or-later
from pathlib import Path
import re
import subprocess


def compiler():
    sdks = subprocess.check_output(["dotnet", "--list-sdks"], text=True)
    for ver, path in reversed(re.findall(r"^(\S+) \[(.+)\]$", sdks, re.M)):
        csc = Path(path, ver, "Roslyn/bincore/csc.dll")
        if csc.is_file():
            return csc
    raise RuntimeError("Install the .NET SDK to compile the managed libraries")
