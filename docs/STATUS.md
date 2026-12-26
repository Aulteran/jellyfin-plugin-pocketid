# Build status

Not released. An earlier build was piloted on a Windows Jellyfin 12.4 server. One line per phase, updated only after its checks have been repeated
independently of whoever built it.

| Phase | State | Last checked |
|---|---|---|
| 1. Foundation and test lab | Done | 2026-12-25: `lab.py all` and `lab.py verify` from a clean lab on Jellyfin 12.0. 14 script, 24 unit and 18 lab tests passed |
| 2. Linking and sign-in | Done | 2026-12-25: `lab.py verify` from a clean lab on Jellyfin 12.0. 16 script, 251 unit and 38 lab tests passed |
| 3. SCIM | Done | 2026-12-25: `lab.py --jellyfin 12.0,12.4 verify` from clean labs. 20 script and 396 unit tests passed, and 55 lab tests on each Jellyfin version |
| 4. Sign-out and passwords | Done | 2026-12-25: `lab.py --jellyfin 12.0,12.4 verify` from clean labs. 20 script and 512 unit tests passed, and 82 lab tests on each Jellyfin version |
| 5. Admin page, guides and profile pictures | Done | 2026-12-25: `lab.py --jellyfin 12.0,12.4 verify` from clean labs. 20 script and 615 unit tests passed, and 97 lab tests on each Jellyfin version. Admin page and login button also looked at in a browser on 12.4, at phone and desktop size |
| 6. Independent security review | Done | 2026-12-25: a separate reviewer attacked the plugin, and its confirmed findings are fixed. `lab.py --jellyfin 12.0,12.4 verify` from clean labs: 20 script and 706 unit tests passed, and 105 lab tests on each Jellyfin version, now also over HTTPS and with a base path. The most important attacks were repeated on 12.4 after the fixes and fail |
| 7. Packaging, automated builds, licences and update runbook | Done | 2026-12-25: `lab.py --jellyfin 12.0,12.4 verify` from clean labs. 38 script and 706 unit tests passed, 105 lab tests on each Jellyfin version, and installing and updating the package on both. Jellyfin was updated from 12.0 to 12.4 and put back, see [the record](JELLYFIN-UPDATES.md#record) |
| 8. Ask for the password when linking your own account, and end all sessions when a link is removed | Done | 2026-12-25: `lab.py --jellyfin 12.0,12.4 verify` from clean labs. 751 unit tests and 114 lab tests on each Jellyfin version passed, and installing and updating. Tried in a browser on 12.4, at phone and desktop width |
| 9. README brought up to date | Done | 2026-12-25: every statement compared with the guides, all links and anchors in the README and `docs/` checked, 38 script tests passed. Looked at on GitHub at desktop and phone width |
| 10. Organize the settings page (5d3b639) | Done | 2026-12-25: Overview, Connection, People, Sync and Passwords tabs, with an overview of warnings and links to the relevant settings. The full verification passed 38 script tests, 752 unit tests and 114 lab tests on each of Jellyfin 12.0 and 12.4. Package installation and updating were checked on both versions. |

Known limits: the automated lab runs on macOS with Apple silicon. An earlier build passed sign-in and playback on desktop Firefox and Android Chrome, with other plugins installed. The newer settings page was checked in Chromium in the lab. Safari and real TVs remain untested. No published checksum was found for the
Jellyfin and ffmpeg archives used by the lab.

When many people lose access in one change, Pocket ID 3.4.0 does not send a logout for each of them.
In the lab this began at 8 people. The next SCIM sync signs the others out, so SCIM is needed too.

A film that is already open in direct play does not stop when somebody loses access. Jellyfin serves it,
and the plugin has no part in that.
