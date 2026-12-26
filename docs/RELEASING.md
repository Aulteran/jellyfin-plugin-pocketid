# Making a release

For the maintainer. Nothing here happens by itself: a person starts it, and a person publishes.

## What a release consists of

| File | For |
|---|---|
| `pocketid_<version>.zip` | The plugin. People install it by hand, or Jellyfin does |
| `pocketid_<version>.zip.md5` | Its MD5, to compare |
| `repository.json` | What Jellyfin's page "Repositories" reads: this version and all older ones |

The files belong to the release on GitHub and are not in the repository. So nothing in the repository ever points at a
release that does not exist, and the zip and the repository file become public at the same moment. The address that people
enter in Jellyfin will always be the one of the newest release:

```text
https://github.com/Aulteran/jellyfin-plugin-pocketid/releases/latest/download/repository.json
```

**Publishing reaches people at once.** Jellyfin looks for new versions of plugins at every start and once a day, and installs
them by itself, for everybody who has this address in their Jellyfin. It uses them after the next restart.

## Before

1. **Version.** Change `version` in `src/Jellyfin.Plugin.PocketId/meta.json`, and nowhere else. It has four numbers, and the
   last is 0. The guides name a folder with the version: the script tests say which.

   The first two numbers are the oldest Jellyfin line the plugin is made for, and the third counts the plugin's own
   releases: 12.0.1, then 12.0.2. A 12.0 version also works on 12.4, so a new Jellyfin alone needs no new number.
2. **Changelog.** Write what changed at the top of `CHANGELOG.md`, under a heading such as `## 12.0.1 - not released yet`.
3. **Known vulnerabilities** in the libraries: this must report none.

   ```sh
   python3 scripts/lab.py dotnet list package --vulnerable --include-transitive
   ```

4. **Test everything** on the versions of Jellyfin that the changelog names:

   ```sh
   python3 scripts/lab.py --jellyfin 12.0,12.4 verify
   ```

5. **Install the zip** from `artifacts/` on a real test server and use it for a few days.
6. **Date.** Replace `not released yet` in the changelog with the date, such as `2026-01-31`. Commit, and bring it to `main`.

## Make the draft

1. On GitHub, open **Actions**, **Draft a release**, and click **Run workflow** on `main`.
2. It builds and tests the plugin again, and stops if the version, the changelog and the package do not agree, or if the
   version has a tag or a draft already. Otherwise it makes a **draft**, which only people with write access can see.
3. Open the draft under **Releases** and read it.
4. **Test the zip of the draft**, because it was built on another computer than yours. Download it into an empty folder, then:

   ```sh
   python3 scripts/lab.py --package /path/to/pocketid_12.0.1.0.zip --jellyfin 12.0 rounds
   python3 scripts/lab.py --package /path/to/pocketid_12.0.1.0.zip --jellyfin 12.4 rounds
   ```

## Publish

Only after the steps above: click **Publish release**. GitHub then makes the tag, `v12.0.1`, at the commit that was built. The tag
is also what leads people to the source code, which the GPL asks for. So never delete the tag of a published version.

Afterwards add the repository address in a test server and install the plugin from the catalogue once.

## If something is wrong with a version

Do not replace its files: Jellyfin compares the MD5, and people could not tell which one they have. Make a new version with
a higher number. Jellyfin never goes back to a lower one by itself.

## The repository file by hand

The workflow does this. To see the result, or to do it without the workflow:

```sh
python3 scripts/release.py check artifacts/pocketid_12.0.1.0.zip
python3 scripts/release.py repository artifacts/pocketid_12.0.1.0.zip \
  --url https://github.com/Aulteran/jellyfin-plugin-pocketid/releases/download/v12.0.1/pocketid_12.0.1.0.zip \
  --image https://raw.githubusercontent.com/Aulteran/jellyfin-plugin-pocketid/v12.0.1/docs/assets/logo.png \
  --previous last/repository.json --output repository.json
```

`--previous` is the file of the last release. Leave it out for the first one. Keep the older versions in the file: when a later version
needs a newer Jellyfin (`targetAbi`), people with an older one still get the last version that fits.

The format comes from Jellyfin 12.0 (`InstallationManager`, `PackageInfo` and `VersionInfo`), and is the same in 12.4: a list of
plugins, each with `guid`, `name`, `overview`, `description`, `owner`, `category` and `versions`, newest first. A version
has `version`, `changelog`, `targetAbi`, `sourceUrl`, `checksum` and `timestamp`. The checksum is the **MD5** of the zip, and the address
must end in `.zip`.

**The picture** is `docs/assets/logo.png`. Beside `guid` and `name`, `imageUrl` gives its address for the catalogue: the file in
the repository at the tag of the release, which never changes and becomes public when the release is published. It is not
among the release's files. The zip has the same picture as `logo.png`, and `imagePath` in `meta.json` names it for the installed
plugin. So Jellyfin does not need the address to install the plugin.

## The automated builds

`.github/workflows/build.yml` builds and tests every push and pull request, without the lab. `draft-release.yml` uses the same steps.

- Actions are pinned to a commit, with the version in a comment. To update one, look up the commit of the new version in the
  action's own repository. Only actions by GitHub are allowed, and `scripts/test_scripts.py` checks these rules.
- Only the job that makes the draft may write, and it runs nothing from the repository.
