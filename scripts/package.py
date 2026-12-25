#!/usr/bin/env python3
"""Turn a published plugin folder into the zip that Jellyfin installs.

Only the DLLs listed in meta.json are packed. If the build produced any other DLL, packaging stops,
so a new dependency is never shipped or left out by accident.
"""

import hashlib
import json
import sys
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
PROJECT = REPO / "src" / "Jellyfin.Plugin.PocketId"

# A fixed date makes two builds of the same source give the same zip.
ZIP_DATE = (2026, 1, 1, 0, 0, 0)


class PackageError(Exception):
    """The published folder does not match meta.json."""


def read_meta():
    return json.loads((PROJECT / "meta.json").read_text(encoding="utf-8"))


def select_dlls(published):
    """Return the DLL names to ship, or raise if the build output is not what meta.json expects."""
    wanted = set(read_meta()["assemblies"])
    built = {p.name for p in Path(published).glob("*.dll")}
    missing = wanted - built
    unknown = built - wanted
    if missing:
        raise PackageError(f"meta.json lists DLLs that were not built: {sorted(missing)}")
    if unknown:
        raise PackageError(f"The build produced DLLs that nobody decided about: {sorted(unknown)}")
    return sorted(wanted)


def build_package(published, output):
    """Write the zip and its MD5, which Jellyfin's plugin repository format uses. Return the zip."""
    published, output = Path(published), Path(output)
    output.mkdir(parents=True, exist_ok=True)
    version = read_meta()["version"]
    target = output / f"pocketid_{version}.zip"
    files = [published / name for name in select_dlls(published)]
    files += [PROJECT / "meta.json", REPO / "LICENSE", REPO / "THIRD-PARTY-NOTICES.md"]
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as archive:
        for file in files:
            entry = zipfile.ZipInfo(file.name, ZIP_DATE)
            entry.compress_type = zipfile.ZIP_DEFLATED
            entry.external_attr = 0o644 << 16
            archive.writestr(entry, file.read_bytes())
    digest = hashlib.md5(target.read_bytes()).hexdigest()  # Jellyfin's format requires MD5.
    target.with_suffix(".zip.md5").write_text(f"{digest}  {target.name}\n", encoding="utf-8")
    return target


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit("usage: package.py PUBLISHED_FOLDER OUTPUT_FOLDER")
    try:
        print(build_package(sys.argv[1], sys.argv[2]))
    except PackageError as error:
        sys.exit(f"error: {error}")
