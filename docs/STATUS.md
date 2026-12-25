# Build status

Not ready to install. One line per phase, updated only after its checks have been repeated
independently of whoever built it.

| Phase | State | Last checked |
|---|---|---|
| 1. Foundation and test lab | Done | 2026-12-25: `lab.py all` and `lab.py verify` from a clean lab on Jellyfin 12.0. 14 script, 24 unit and 18 lab tests passed |
| 2. Linking and sign-in | Done | 2026-12-25: `lab.py verify` from a clean lab on Jellyfin 12.0. 16 script, 251 unit and 38 lab tests passed |
| 3. SCIM | In progress | |
| 4. Sign-out and passwords | Planned | |
| 5. Admin page, guides and profile pictures | Planned | |
| 6. Independent security review | Planned | |
| 7. Release preparation, update runbook, then the README marked complete | Planned | |

Known limits: tested only on macOS with Apple silicon. No published checksum was found for the
Jellyfin and ffmpeg archives used by the lab.
