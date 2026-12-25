# The lab

The lab is a throwaway Jellyfin and Pocket ID on your own computer, for developing and testing the
plugin. `scripts/lab.py` sets it up, runs it and deletes it. It never touches a real server.

## Set it up

You need Python 3.9 or later, `lsof` and `openssl`. Everything else goes in one folder of your choice, outside
the repository. Nothing is installed system-wide.

```sh
export POCKETID_LAB=/path/to/lab      # or pass --lab /path/to/lab
mkdir -p "$POCKETID_LAB/downloads"
```

Download these files into `downloads/`. The table is for macOS on Apple silicon, the only system the
lab has been run on. For another system, take the matching files from the same places.

| Tool | Address | Checksum |
|---|---|---|
| .NET SDK 10.0.405 | <https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-osx-arm64.tar.gz> | SHA-512, published by Microsoft in its [release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json) |
| Pocket ID 3.4.0 | <https://github.com/pocket-id/pocket-id/releases/download/v3.4.0/pocket-id_darwin_arm64> | SHA-256, published in the release's [checksums.txt](https://github.com/pocket-id/pocket-id/releases/download/v3.4.0/checksums.txt) |
| Jellyfin 12.0 | <https://repo.jellyfin.org/files/server/macos/stable/v12.0/arm64/jellyfin_12.0-arm64.tar.xz> | **None found** |
| Jellyfin 12.4 (optional) | <https://repo.jellyfin.org/files/server/macos/stable/v12.4/arm64/jellyfin_12.4-arm64.tar.xz> | **None found** |
| jellyfin-ffmpeg 7.1.4-3 | <https://repo.jellyfin.org/files/ffmpeg/macos/7.x/7.1.4-3/arm64/jellyfin-ffmpeg_7.1.4-3_portable_macarm64-gpl.tar.xz> | **None found** |

We found no published checksum for the Jellyfin and ffmpeg files. `lab.py` compares them with the
hashes this project recorded when it first downloaded them. That shows whether your file is the same
as ours. It does not prove that either file is genuine.

Unpack them so that these files exist:

```sh
cd "$POCKETID_LAB"
mkdir -p dotnet jellyfin-12.0 ffmpeg pocket-id
tar -xzf downloads/dotnet-sdk-10.0.405-osx-arm64.tar.gz -C dotnet              # dotnet/dotnet
tar -xJf downloads/jellyfin_12.0-arm64.tar.xz -C jellyfin-12.0                 # jellyfin-12.0/jellyfin/jellyfin
tar -xJf downloads/jellyfin-ffmpeg_7.1.4-3_portable_macarm64-gpl.tar.xz -C ffmpeg    # ffmpeg/ffmpeg
cp downloads/pocket-id_darwin_arm64 pocket-id/pocket-id && chmod +x pocket-id/pocket-id
```

Then, in the repository, check the files and hashes:

```sh
python3 scripts/lab.py check-tools
```

## Use it

```sh
python3 scripts/lab.py all       # everything, from a clean start; leaves the servers running
python3 scripts/lab.py stop
```

`all` builds and packages the plugin, deletes the old lab data, starts both servers, fills them,
installs the plugin, restarts Jellyfin, checks that the plugin is active and gives it its settings.

| Command | What it does |
|---|---|
| `all` | See above |
| `verify` | Builds, then runs every test including the [assumption probes](ASSUMPTIONS.md) from clean data, `install-test` and `update-test`. Stops the servers |
| `rounds`, `unit-tests` | Parts of `verify`, without building |
| `install-test` | Installs the plugin from a catalogue on localhost, then updates an older version of it. Needs a `build` first. Stops the servers |
| `update-test` | Updates Jellyfin itself, with its data, and goes back with a backup: `--jellyfin 12.0,12.4 update-test`. Needs a `build` first. Stops the servers |
| `start`, `stop`, `status` | Start, stop or list the two servers and the HTTPS proxy |
| `reset` | Delete the lab's data. Refuses while a server runs |
| `seed` | Finish the setup of both servers and create the test data |
| `build` | Build the plugin and write `artifacts/pocketid_<version>.zip` |
| `load-plugin` | Build, replace the plugin in Jellyfin, restart Jellyfin, check health |
| `load-probe`, `unload-probe` | Add or remove the test-only probe plugin |
| `health` | Check both servers and that Jellyfin lists the plugin as active |
| `check-tools` | Check the downloads |
| `dotnet ...` | Run the lab's .NET SDK, for example `lab.py dotnet build` |

Options go before the command. `--jellyfin 12.4` picks another Jellyfin; each version has its own
data. Jellyfin uses port 18096, its HTTPS proxy 18443 and Pocket ID ports 18411 and 18414. Change them with
`POCKETID_LAB_JELLYFIN_PORT`, `POCKETID_LAB_HTTPS_PORT`, `POCKETID_LAB_POCKETID_PORT` and `POCKETID_LAB_CLUSTER_PORT`, then
`reset`, because the addresses are stored in the data. The catalogue of `install-test` uses 18480 (`POCKETID_LAB_CATALOGUE_PORT`).

`--package ZIP` tests a finished zip, such as the one of a release, instead of building one: with `rounds`, `install-test`, `update-test`
or `load-plugin`. `--older-package ZIP` is the one that `install-test` updates. Without it, that is the same plugin with the version
0.9.0.0 written on it, which shows that an update keeps everything but not that this version reads the data of a real older one.

### Two at once

`--instance 2` (up to 4) is a second pair of servers with its own data folder, `data-2`, and ports that
are 1000 higher. Instances share only the tools and the build output, so do not build while tests of
another instance run. `start`, `stop`, `reset` and the rest act on one instance.

```sh
python3 scripts/lab.py --jellyfin 12.0,12.4 verify             # both versions side by side
python3 scripts/lab.py --jellyfin 12.0,12.4 --serial verify    # one part after another
```

`verify` builds once. Then the script tests, the unit tests and each version's lab rounds run at the
same time, every line of output starting with its part's name. After them come `install-test` on each version and, with two versions,
`update-test`, also side by side. For that it uses one more instance, here the third. All parts that run at the same time finish even if one fails, and
one failure fails the whole. If one of the first fails, installing and updating are left out. On 2026-12-25 the first command took 7 to 8 minutes, one of them for installing and updating.

## What is in it

All of this is in `$POCKETID_LAB/data`, or `data-2` and so on:

- `credentials.json`: every generated password, key and ID, readable only by you. New on every reset.
- `jellyfin-<version>/`, `pocket-id/`: the servers' own data.
- `media/`: two films and one episode, five seconds of test pattern each, made by the lab's ffmpeg.
- `run/`: process records, the servers' console output, and the certificate and key of the HTTPS proxy.

| Server | Seeded with |
|---|---|
| Jellyfin | `lab-admin` and `lab-recovery` (administrators), `lab-viewer` and `lab-local` (ordinary); libraries Movies and Shows |
| Pocket ID | `lab-admin` (administrator), `lab-alice` and `lab-bob` (in the group `jellyfin-users`), `lab-outsider` (not in it); the client "Jellyfin lab", limited to that group, with the callback `/PocketId/callback`, also below `/lab-base` and over HTTPS, and the logout address `/PocketId/backchannel-logout` |

The plugin is set up with this client, the group `jellyfin-users` and `lab-recovery` as recovery
administrator.

Two things differ from an ordinary Jellyfin. Remote access is on and localhost is a known proxy, so a
request with `X-Forwarded-For: 203.0.113.7` counts as coming from there; Jellyfin still listens on
localhost only. And it logs the address of every request.

`https://localhost:18443` leads to the same Jellyfin through `scripts/https_proxy.py`, a small reverse proxy with a
certificate that `openssl` makes for each new lab. Only the lab's test browser trusts it; nothing is added to the
system. To use it by hand, make it the plugin's public address. Your browser will warn about the certificate.

The plugin also knows the group's ID, which SCIM needs. The seeded client has no SCIM connection: the tests make
one, with a new token, and remove it. To try it by hand:

1. `POST /PocketId/admin/scim/token` at Jellyfin, as an administrator. The answer holds the token.
2. In Pocket ID, open the client "Jellyfin lab" and enter `http://localhost:18096/PocketId/scim/v2` and the token
   under SCIM. "Sync now" syncs at once.

Signing out of Pocket ID, or losing access there, ends sessions in the lab's Jellyfin at once. Data from an older lab
does not have the logout address: `reset` first.

## Safety

- After every start the script asks `lsof` which addresses the servers listen on. If any is not
  localhost, it stops the server and fails.
- The servers get a proxy setting that leads nowhere, so their web requests to other computers fail.
  Jellyfin logs one failed attempt to read its plugin catalogue at first start. That is expected.
- `stop` uses the recorded process ID, and only if the start time and command still match.
- `reset` deletes only the instance's data folder, and only if this script created it and it is not a link.
- The script refuses a lab folder inside the repository.
- .NET and NuGet keep their files in the lab folder too.
