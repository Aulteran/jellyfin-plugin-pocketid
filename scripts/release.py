#!/usr/bin/env python3
"""Check a built package before a release, and write the files that go with it. It publishes nothing.

    python3 scripts/release.py check artifacts/pocketid_12.0.1.0.zip
    python3 scripts/release.py repository artifacts/pocketid_12.0.1.0.zip --url ADDRESS_OF_THE_ZIP --image ADDRESS_OF_LOGO_PNG --output repository.json
    python3 scripts/release.py notes artifacts/pocketid_12.0.1.0.zip --output notes.md

See docs/RELEASING.md.
"""

import argparse
import datetime
import json
import sys
import urllib.parse
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import package  # noqa: E402
from package import PackageError  # noqa: E402


def numbers(version):
    return tuple(int(part) for part in version.split("."))


def read_package(archive):
    """Return meta.json out of a zip that belongs to this source: same name, version and changelog."""
    archive, version = Path(archive), package.check_version()
    if archive.name != f"pocketid_{version}.zip":
        raise PackageError(f"The version is {version}, but the package is called {archive.name}.")
    with zipfile.ZipFile(archive) as zipped:
        meta = zipped.read("meta.json")
        plugin = zipped.read(f"{package.NAME}.dll")
    if meta != package.packed_meta():
        raise PackageError("meta.json in the package is not the one of this source. Build the package again.")
    # The product version in the DLL: the version, a plus sign and the commit.
    if f"{version}+".encode() not in plugin:
        raise PackageError(f"{package.NAME}.dll in the package does not have version {version} and a commit. Build it in a clone of the repository.")
    return json.loads(meta)


def check(archive):
    """Refuse a package that must not be released. Return its version as people read it, such as 12.0.1."""
    read_package(archive)
    version, date, _ = package.read_changelog()
    if date is None:
        raise PackageError(f"CHANGELOG.md says that {version} is {package.NOT_RELEASED}. Write the date there first.")
    return version


def repository(archive, url, image, previous=None):
    """Make the file that Jellyfin's page "Repositories" reads. Older versions are kept from the previous file.

    Jellyfin 12.0 reads it as PackageInfo and VersionInfo, compares the MD5 of the zip and wants the address to end in .zip.
    """
    address = urllib.parse.urlsplit(url)
    if address.scheme != "https" and address.hostname != "localhost":
        raise PackageError("The address of the zip must begin with https://.")
    if not address.path.endswith(".zip"):
        raise PackageError("The address of the zip must end in .zip, or Jellyfin does not install it.")
    picture = urllib.parse.urlsplit(image)
    if picture.scheme != "https" and picture.hostname != "localhost":
        raise PackageError("The address of the picture must begin with https://.")
    # Jellyfin names the file that it downloads after the end of the address.
    if not picture.path.endswith("/logo.png"):
        raise PackageError("The address of the picture must end in /logo.png.")
    meta = read_package(archive)
    date = package.read_changelog()[1] or datetime.date.today()
    newest = {
        "version": meta["version"],
        "changelog": meta["changelog"],
        "targetAbi": meta["targetAbi"],
        "sourceUrl": url,
        "checksum": package.md5(archive),
        # Noon, because Jellyfin shows it in local time, and midnight would be the day before in America.
        "timestamp": f"{date.isoformat()}T12:00:00Z",
    }
    older = []
    if previous is not None:
        entries = [entry for entry in previous if entry["guid"] == meta["guid"]]
        if len(entries) != 1 or len(previous) != 1:
            raise PackageError("The previous repository file is not one of this plugin.")
        older = entries[0]["versions"]
        if any(numbers(entry["version"]) >= numbers(meta["version"]) for entry in older):
            raise PackageError(f"The previous repository file already has {meta['version']} or a later version.")
    about = {key: meta[key] for key in ("guid", "name", "overview", "description", "owner", "category")}
    # Jellyfin expects the newest version first.
    return [{**about, "imageUrl": image, "versions": [newest, *older]}]


def notes(archive):
    """The text of a release: the changelog, and what the licence asks to say next to a download."""
    read_package(archive)
    version, _, text = package.read_changelog()
    return f"""{text}

---

The zip is distributed under the GNU GPL version 3, without any warranty. Its source code is this repository at the tag
`v{version}`, also below as "Source code". THIRD-PARTY-NOTICES.md in the zip has the licences and the source of the libraries in it.

This plugin is unofficial. It is not affiliated with the Jellyfin or Pocket ID projects.
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=["check", "repository", "notes"])
    parser.add_argument("package", help="the zip that scripts/package.py wrote")
    parser.add_argument("--url", help="the address that the zip will have")
    parser.add_argument("--image", help="the address that the picture, logo.png, will have")
    parser.add_argument("--previous", help="the repository file of the last release, whose versions are kept")
    parser.add_argument("--output", help="the file to write (default: show it)")
    options = parser.parse_args()
    try:
        if options.command == "check":
            text = check(options.package) + "\n"
        elif options.command == "notes":
            text = notes(options.package)
        elif not options.url or not options.image:
            raise PackageError("repository needs --url and --image.")
        else:
            previous = json.loads(Path(options.previous).read_text(encoding="utf-8")) if options.previous else None
            text = json.dumps(repository(options.package, options.url, options.image, previous), indent=2) + "\n"
    except (PackageError, OSError, ValueError, KeyError, zipfile.BadZipFile) as error:
        sys.exit(f"error: {error}")
    if options.output:
        Path(options.output).write_text(text, encoding="utf-8")
    else:
        print(text, end="")


if __name__ == "__main__":
    main()
