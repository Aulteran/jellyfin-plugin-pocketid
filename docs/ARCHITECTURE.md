# Architecture notes

This is an unofficial plugin. It is not part of the Jellyfin or Pocket ID projects.

**State now:** the plugin loads in Jellyfin 12.0 and does nothing yet. It has no endpoints, settings
or authentication provider. This page records what is built and what the later parts must respect.

## Repository

| Path | Contents |
|---|---|
| `src/Jellyfin.Plugin.PocketId` | The plugin, and `meta.json`, which Jellyfin reads |
| `build/PluginDependencies.props` | The plugin's dependencies, shared with the probe plugin |
| `Directory.Build.props` | Warnings as errors, plugin version, target ABI |
| `Directory.Packages.props` | Exact package versions. `packages.lock.json` files pin the rest |
| `scripts` | The [lab](LAB.md) and packaging |
| `tests` | See [Testing](TESTING.md) |

## Planned parts

| Part | Job |
|---|---|
| Link store | Issuer and Pocket ID user ID to Jellyfin user ID, last SCIM data, access state |
| Sign-in | OpenID Connect code flow with PKCE, state and nonce |
| SCIM receiver | Accounts created, disabled and enabled from Pocket ID |
| Logout receiver | Ends Jellyfin sessions when Pocket ID says so |
| Password control | An authentication provider that always refuses, and the setting that uses it |
| Admin page | Setup, waiting accounts, warnings |

One value joins them: `sub` in ID tokens, `externalId` in SCIM and `sub` in logout tokens are all the
Pocket ID user ID. People are never matched by username or email.

## Facts to build on

Each is shown in [Assumptions](ASSUMPTIONS.md).

- Register services, including the authentication provider, in an `IPluginServiceRegistrator`.
- Put `[AllowAnonymous]` or an authorization policy on every action. Without either, it is public.
- `[AllowAnonymous]` on a controller overrides `[Authorize]` on its actions. Put it on actions.
- Give OidcClient our own ID token validator, and check the nonce and `sub` ourselves.
- Expect logout tokens with and without `sid` for the same event, in any order.

## Packaging

`python3 scripts/lab.py build` writes `artifacts/pocketid_<version>.zip`, with an MD5 file because
Jellyfin's plugin catalogue uses MD5. The zip has the DLLs listed in `meta.json`, `meta.json`, the
licence and the third-party notices. Building the same commit again gives the same zip.

- Jellyfin supplies its own DLLs and ASP.NET Core. They are not copied: the project reference
  excludes them, and a lab test compares the package with the server folders.
- If the build produces a DLL that `meta.json` does not list, packaging stops. When adding a
  dependency, update `meta.json` and `THIRD-PARTY-NOTICES.md`.
- Jellyfin loads every DLL in the package at start and disables the plugin if one fails.
- Jellyfin writes the plugin's state into the installed `meta.json`. Replace the whole folder when
  updating by hand.
- The version is in both `Directory.Build.props` and `meta.json`. A unit test compares them.
- The plugin ID in `Plugin.cs` and `meta.json` must never change.

## Licences

The source is MIT. The compiled plugin links to Jellyfin's GPL-3.0-only packages, so the package is
distributed under the GNU GPL version 3. The libraries in it are Apache-2.0 and MIT; see
[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).
