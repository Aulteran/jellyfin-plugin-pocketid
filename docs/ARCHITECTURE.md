# Architecture notes

This is an unofficial plugin. It is not part of the Jellyfin or Pocket ID projects.

**State now:** people can sign in with Pocket ID and accounts can be linked, in the lab. There is no
login button, settings page, SCIM, logout or password control yet, so it is not ready for use. This
page records what is built and what the later parts must respect.

## Repository

| Path | Contents |
|---|---|
| `src/Jellyfin.Plugin.PocketId` | The plugin, and `meta.json`, which Jellyfin reads |
| `build/PluginDependencies.props` | The plugin's dependencies, shared with the probe plugin |
| `Directory.Build.props` | Warnings as errors, plugin version, target ABI |
| `Directory.Packages.props` | Exact package versions. `packages.lock.json` files pin the rest |
| `scripts` | The [lab](LAB.md) and packaging |
| `tests` | See [Testing](TESTING.md) |

## Parts

| Part | Job | State |
|---|---|---|
| `State/` | Settings, links, waiting accounts and session records in one file | Built |
| `SignIn/` | OpenID Connect code flow with PKCE, state and nonce; linking one's own account | Built |
| `Accounts/` | The only code that creates, links, enables or signs in to Jellyfin accounts | Built |
| `Admin/` | Endpoints for administrators | Built, without a page |
| SCIM receiver | Accounts created, disabled and enabled from Pocket ID | Planned |
| Logout receiver | Ends Jellyfin sessions when Pocket ID says so | Planned |
| Password control | An authentication provider that always refuses, and the setting that uses it | Planned |
| Admin page | Setup, waiting accounts, warnings, login button | Planned |

One value joins them: `sub` in ID tokens, `externalId` in SCIM and `sub` in logout tokens are all the
Pocket ID user ID. People are never matched by username or email.

## Stored state

`<Jellyfin data folder>/pocketid/state.json`, with the state before the last change in
`state.json.bak`. Only the owner of the Jellyfin process can read them. The client secret is in there in
plain text, because Jellyfin has no protected storage for plugins.

- It is one file because its rules cross its parts: one link per person, one per Jellyfin user, and the
  recovery administrator never linked. `PocketIdState.FindBrokenRule` checks them on every load and save.
- A change is written to a temporary file, flushed and renamed. The folder itself is not flushed, so a
  power cut may lose the last change but not damage the file.
- `StateStore` refuses everything if the file is damaged, unreadable, from a newer version, or gone
  while the backup is still there. Sign-in then answers 503 and `GET /PocketId/admin/status` says why.
  It never starts empty. To repair it, stop Jellyfin, look at both files, and copy the backup over the
  file, or move both away to start again without links.
- A new field needs a default, or a new `SchemaVersion` with a conversion. Unknown fields are damage.
- Settings are not in Jellyfin's plugin configuration. Its generic endpoint
  `/Plugins/{id}/Configuration` returns the whole configuration to administrators and accepts changes without checking
  them, and Jellyfin silently replaces a damaged file with defaults. So `PluginConfiguration` stays empty.

## Signing in

| Address | For | Does |
|---|---|---|
| `GET /PocketId/start` | Everyone | Sends the browser to Pocket ID. Optional `returnUrl`, such as `/web/#/home` |
| `GET /PocketId/callback` | Everyone | Checks the answer, prepares the account, shows a page with a ticket |
| `POST /PocketId/complete` | Everyone | Exchanges the ticket for a Jellyfin session |
| `POST /PocketId/link` | Signed-in users | Begins linking the caller's account; open the returned address in the same browser |

1. **Start** makes state, nonce and PKCE verifier, and a random cookie. In memory it keeps the attempt
   under the state's hash, with the cookie's hash, for 10 minutes.
2. **Callback** takes the attempt out of memory before it checks anything, so it works once. The cookie must match. `IdTokenValidator`
   checks signature, algorithm, type, issuer, audience and lifetime; `PocketIdClient` checks nonce,
   `sub` and the group. The person's account is found or created. The page gets a ticket for one minute,
   tied to a new cookie.
3. **Complete** takes the ticket out, compares the cookie and `Origin`, makes Jellyfin's own checks and
   starts the session. The token is only in this answer, never in an address.

Things that are easy to break:

- **The web client's storage.** The page writes `jellyfin_credentials`, `_deviceId2` and `enableAutoLogin` in
  `localStorage`, as the web client of 12.0 and 12.4 does. This is not a public interface: check it
  with every new Jellyfin version. `enableAutoLogin` becomes `true`, because with `false` the client
  throws the token away on load.
- **Public address.** The page works only when opened at the configured public URL, because
  `localStorage` and the cookie belong to it. A login button must link to
  `<public URL>/PocketId/start` in full.
- **Algorithms.** RS, PS and ES with 256, 384 and 512 bits. Pocket ID also offers EdDSA and ML-DSA,
  which the library cannot check: those are refused, and the log says `id_token_algorithm_not_supported`.
- **Jellyfin's checks.** `AuthenticateDirect` does not look at disabled accounts, remote access or
  schedules. `JellyfinServer.CheckSignIn` does. Compare it with `UserManager.AuthenticateUser` for
  every new Jellyfin version.
- **Cookies** are `__Host-` cookies on HTTPS, which need the path `/`. All tabs of a browser share one,
  so of two sign-ins at the same moment only the later one succeeds.
- **Pushed authorization requests** are off, because they would let anyone make Pocket ID store data.
  The Pocket ID client must not require them.
- **One host.** Pocket ID's published addresses must be on the issuer's host. A setup where the token
  address is on an internal host is refused.

### Logs

All messages are in `Log.cs`. OidcClient gets no logger, because it logs codes and claims, and its
error text can hold the whole token response, so only known words of it are used. The callback removes
its query from the request, so that Jellyfin's log of slow responses does not get the code.

That does not cover what runs earlier: a reverse proxy's access log, or ASP.NET Core's own request log
if someone raises `Microsoft` above Jellyfin's default of `Warning`. Those can hold the code. It works
once, for a short time, and only with the client secret, the PKCE verifier and the browser's cookie.

Jellyfin itself logs an access token when a session ends (`Logging out access token ...`, from its
`SessionManager`). The token no longer works then. The plugin cannot change that.

## Accounts

`AccountService` lets one change through at a time. SCIM and logout must go through it too, and set
`Access` and `DisabledByPlugin` on the link.

Jellyfin makes a new account enabled and without a password. So the plugin:

1. saves an `AccountSetup` with a random name, `pocketid-setup-` and 64 hex digits;
2. creates the account under that name;
3. in one write disables it and gives it a random password;
4. saves the link;
5. renames it, enables it and removes the `AccountSetup`.

After a failure the account is disabled, and the next sign-in continues with it. If Jellyfin stopped
between 2 and 3, the start of the plugin does step 3. Until then the account has a name nobody can guess.

| Situation | Result |
|---|---|
| The username exists in Jellyfin | Nothing is created or taken over. The person is put on the waiting list |
| Jellyfin does not allow the username | The same. The name is not changed into another, which could be somebody else's |
| The account was disabled by a person | Refused, and it stays disabled |
| The account was disabled by the plugin | Enabled again |
| An administrator deleted the linked account | The link is removed and a new account is made |
| The issuer address changes | Everyone counts as a new person, so existing accounts must be linked again |

An unfinished account that is not needed any more stays, disabled, for an administrator to delete:
the plugin never deletes users.

### Linking one's own account

The caller proves the Jellyfin identity with an access token and the Pocket ID identity by signing in,
in the same browser. `POST /PocketId/link` leaves a cookie that works once within two minutes. After Pocket ID, a page shows
both names and the person has to confirm. The Jellyfin session must still exist then.

### Administrators

All below `/PocketId/admin`, only for Jellyfin administrators and API keys:

| Request | Does |
|---|---|
| `GET status` | Says whether the stored state is usable and settings exist |
| `GET settings`, `PUT settings` | Settings. The client secret is never returned; leave it out to keep it. The recovery administrator can be replaced, not removed |
| `GET links`, `PUT links/{userId}`, `DELETE links/{userId}` | Links. `PUT` takes `{"subject": "<Pocket ID user ID>"}`. `DELETE` also ends the sessions started with the link |
| `GET waiting` | People who wait |
| `POST waiting/create` | Creates the account under another name: `{"subject", "username"}` |
| `POST waiting/dismiss` | Forgets the person until they sign in again |

To give a waiting person an existing account, use `PUT links/{userId}`.

### Sessions

For each session the state holds the Pocket ID session (`sid`), the Jellyfin user and device, and the
SHA-256 hash of the access token. Device IDs are not enough: a browser keeps its ID for later
sessions. Records of ended sessions are removed at start and at each sign-in.

## Facts to build on

Each is shown in [Assumptions](ASSUMPTIONS.md).

- Register services, including the authentication provider, in an `IPluginServiceRegistrator`.
- Put `[AllowAnonymous]` or an authorization policy on every action. Without either, it is public.
- `[AllowAnonymous]` on a controller overrides `[Authorize]` on its actions. Put it on actions.
  `ControllerRulesTests` fails if an action has neither.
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
