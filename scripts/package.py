#!/usr/bin/env python3
"""Turn a published plugin folder into the zip that Jellyfin installs.

Only the DLLs listed in meta.json are packed, and only if THIRD-PARTY-NOTICES.md names each with its
version. Otherwise packaging stops, so a new or updated dependency is never shipped by accident.
"""

import datetime
import hashlib
import json
import re
import sys
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
PROJECT = REPO / "src" / "Jellyfin.Plugin.PocketId"
NAME = "Jellyfin.Plugin.PocketId"
CHANGELOG = REPO / "CHANGELOG.md"
NOTICES = REPO / "THIRD-PARTY-NOTICES.md"
LICENSES = REPO / "licenses"
# Jellyfin shows it for the installed plugin, under the name that meta.json gives as imagePath.
LOGO = REPO / "docs" / "assets" / "logo.png"
NOT_RELEASED = "not released yet"

# A fixed date makes two builds of the same source give the same zip.
ZIP_DATE = (2026, 1, 1, 0, 0, 0)


class PackageError(Exception):
    """Something in the package does not fit together."""


def read_meta():
    return json.loads((PROJECT / "meta.json").read_text(encoding="utf-8"))


def read_changelog(text=None):
    """Return the newest entry: its version, its date or None if it is not released yet, and its text."""
    text = CHANGELOG.read_text(encoding="utf-8") if text is None else text
    entries = re.split(r"^## ", text, flags=re.MULTILINE)[1:]
    heading, _, body = entries[0].partition("\n") if entries else ("", "", "")
    match = re.fullmatch(rf"(\d+\.\d+\.\d+) - (\d{{4}}-\d{{2}}-\d{{2}}|{NOT_RELEASED})", heading.strip())
    if not match or not body.strip():
        raise PackageError(
            f'CHANGELOG.md must begin with an entry such as "## 12.0.1 - 2026-01-31" or "## 12.0.1 - {NOT_RELEASED}".')
    try:
        date = None if match[2] == NOT_RELEASED else datetime.date.fromisoformat(match[2])
    except ValueError:
        raise PackageError(f"CHANGELOG.md has a date that does not exist: {match[2]}") from None
    return match[1], date, body.strip()


def check_version():
    """Jellyfin wants four numbers and people read three. The fourth is always 0."""
    version, newest = read_meta()["version"], read_changelog()[0]
    if version != f"{newest}.0":
        raise PackageError(f"meta.json says version {version}, but the newest entry in CHANGELOG.md is {newest}.")
    return version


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


def built_libraries(published):
    """Read each library's DLL and version from the list that the build writes next to the plugin."""
    dependencies = json.loads((Path(published) / f"{NAME}.deps.json").read_text(encoding="utf-8"))
    libraries = {}
    for target in dependencies["targets"].values():
        for package, content in target.items():
            for file in content.get("runtime", {}):
                libraries[Path(file).name] = package.partition("/")[2]
    libraries.pop(f"{NAME}.dll", None)
    return libraries


def check_notices(published):
    """Every library in the package needs a line with its version, and the texts of the licences must be there."""
    text = NOTICES.read_text(encoding="utf-8")
    noticed = dict(re.findall(r"^\| (\S+\.dll) \| (\S+) \| \S+ \| <https://\S+> \|$", text, flags=re.MULTILINE))
    shipped = {name for name in select_dlls(published) if name != f"{NAME}.dll"}
    built = built_libraries(published)
    for name in sorted(shipped | set(noticed)):
        if name not in shipped:
            raise PackageError(f"THIRD-PARTY-NOTICES.md names {name}, which is not in the package.")
        if noticed.get(name) != built.get(name) or name not in noticed:
            raise PackageError(
                f"The package has {name} {built.get(name)}, but THIRD-PARTY-NOTICES.md has {noticed.get(name)}. "
                "Read the licence and the notices of this version, then correct the file.")
    linked = {Path(link).name for link in re.findall(r"\]\((licenses/[^)]+)\)", text)}
    present = {p.name for p in LICENSES.iterdir()}
    if linked != present:
        raise PackageError(f"THIRD-PARTY-NOTICES.md and the folder licenses differ: {sorted(linked ^ present)}")


def packed_meta():
    """meta.json with the newest entry of the changelog, which Jellyfin shows on the plugin's page."""
    return (json.dumps({**read_meta(), "changelog": read_changelog()[2]}, indent=2) + "\n").encode()


def build_package(published, output):
    """Write the zip and its MD5, which Jellyfin's plugin repository format uses. Return the zip."""
    published, output = Path(published), Path(output)
    version = check_version()
    check_notices(published)
    output.mkdir(parents=True, exist_ok=True)
    target = output / f"pocketid_{version}.zip"
    contents = {name: (published / name).read_bytes() for name in select_dlls(published)}
    contents["meta.json"] = packed_meta()
    for file in (REPO / "LICENSE", NOTICES, *sorted(LICENSES.iterdir())):
        contents[file.relative_to(REPO).as_posix()] = file.read_bytes()
    if LOGO.is_file():
        contents["logo.png"] = LOGO.read_bytes()
    picture = read_meta()["imagePath"]
    if picture not in contents:
        raise PackageError(f"meta.json names the picture {picture}, which is not in the package.")
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, content in contents.items():
            entry = zipfile.ZipInfo(name, ZIP_DATE)
            entry.compress_type = zipfile.ZIP_DEFLATED
            entry.create_system = 3  # The same on every system.
            entry.external_attr = 0o644 << 16
            archive.writestr(entry, content)
    target.with_suffix(".zip.md5").write_text(f"{md5(target)}  {target.name}\n", encoding="utf-8")
    return target


def md5(file):
    """Jellyfin compares this. It shows a broken download and is no protection against somebody who means harm."""
    return hashlib.md5(Path(file).read_bytes()).hexdigest()


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit("usage: package.py PUBLISHED_FOLDER OUTPUT_FOLDER")
    try:
        print(build_package(sys.argv[1], sys.argv[2]))
    except PackageError as error:
        sys.exit(f"error: {error}")
