# Assumptions and evidence

The design depends on these. Each was tested with Pocket ID 3.4.0 and Jellyfin 12.0 on macOS
(Apple silicon) on 2026-12-25, and the same tests passed with Jellyfin 12.4. All hold, and none needed a workaround in the plugin.

To repeat them: `python3 scripts/lab.py verify`. The tests are in
[`ProbeTests.cs`](../tests/Jellyfin.Plugin.PocketId.LabTests/ProbeTests.cs) and
[`PluginTests.cs`](../tests/Jellyfin.Plugin.PocketId.LabTests/PluginTests.cs), and print lines that
start with `EVIDENCE`.

| | Assumption | Result |
|---|---|---|
| a | Jellyfin finds an authentication provider from a plugin | Yes, if the plugin registers it |
| b | A `Bearer` header reaches our controller | Yes |
| c | `application/scim+json` bodies are accepted | Yes |
| d | Duende OidcClient and the validation library work inside Jellyfin | Yes |
| e | Pocket ID sign-in can be automated without a passkey | Yes |
| f | Pocket ID sends SCIM to `http://localhost` | Yes, with default settings |
| g | Pocket ID sends back-channel logout to `http://localhost` | Yes, with default settings |

## a. Authentication provider

Jellyfin does not scan for providers. The plugin has to add one to the container in an
`IPluginServiceRegistrator`:

```csharp
serviceCollection.AddSingleton<IAuthenticationProvider, ProbeAuthenticationProvider>();
```

Evidence: `/Auth/Providers` listed the registered provider and not a second, unregistered one. A user
whose `AuthenticationProviderId` is the provider's full type name got 401, and the provider recorded
the call. An ordinary user signed in with 200.

After the plugin was removed, a user still tied to the provider got 401 with the correct password.
So a missing plugin refuses passwords instead of allowing them.

## b. Bearer header

Evidence: a random `Authorization: Bearer` value arrived unchanged at an `[AllowAnonymous]` action
(200). The same request to an `[Authorize]` action got 401.

Jellyfin has no default protection: an action with **neither** attribute also answers anyone. Every
plugin action must state who may use it.

## c. SCIM content type

Evidence: `application/scim+json`, with and without `charset=utf-8`, was bound by MVC (201).
`text/plain` got 415. Pocket ID itself sent `application/scim+json`.

Jellyfin's MVC writes PascalCase JSON, so SCIM answers must set their own property names.

## d. Libraries

Evidence: inside Jellyfin's process, OidcClient exchanged a real Pocket ID code, and the validation
library checked the real ID token against the published keys.

| Assembly | Version | Loaded from |
|---|---|---|
| Duende.IdentityModel.OidcClient | 7.0.0.0 (package 7.1.1) | plugin |
| Duende.IdentityModel | 8.0.0.0 (package 8.1.0) | plugin |
| Microsoft.IdentityModel.JsonWebTokens, Tokens, Logging, Abstractions | 8.26.0.0 | plugin |
| Microsoft.Bcl.Cryptography | 10.0.0.16 (package 10.0.16) | plugin |
| Microsoft.Extensions.Logging.Abstractions | 10.0.0.0 | Jellyfin |

None of the shipped DLLs is also in the Jellyfin 12.0 or 12.4 server folder. OidcClient asks for
version 10.0.13 of the logging package and Jellyfin 12.0 has 10.0.11. Both have assembly version
10.0.0.0, and it works.

### The validation library

**Microsoft.IdentityModel.JsonWebTokens 8.26.0, MIT licence.**

- It checks signature, algorithm, `typ`, issuer, audience and lifetime, so one library covers ID
  tokens and logout tokens (`typ: logout+jwt`).
- It takes the key set that OidcClient has already fetched, so nothing else is needed to get keys.
- It is maintained by Microsoft and supports .NET 10.
- It brings four more DLLs with it: `Tokens`, `Logging` and `Abstractions` from the same project, and
  `Microsoft.Bcl.Cryptography`, all MIT.

### What OidcClient does not do

Tests in [`FakeOidcIssuerTests.cs`](../tests/Jellyfin.Plugin.PocketId.Tests/FakeOidcIssuerTests.cs)
show the first two. The third is from its source. The sign-in code must cover all of them:

- **It does not check ID token signatures** unless `IdentityTokenValidator` is set.
- **It does not create or check a nonce.** Send one as an extra parameter and compare it yourself.
- **It accepts a token response with no ID token.** Require one, and require `sub`.

## e. Sign-in without a passkey

Evidence: a full sign-in with PKCE ended in an ID token whose `sub` is the Pocket ID user ID. Steps:

1. `POST /api/admin/users/{id}/one-time-access-token` with the lab's `STATIC_API_KEY`.
2. `POST /api/one-time-access-token` returns a session cookie.
3. `/authorize` then redirects to the app with a code. The lab's client skips the consent page.

A user outside the client's group is refused by Pocket ID ("You're not allowed to access this
service"). That is shown on Pocket ID's own page; the browser never returns to the app.

## f. SCIM to localhost

Evidence, from one user added, synced, removed from the group and synced again:

```text
GET    /scim/v2/Users          GET    /scim/v2/Groups
POST   /scim/v2/Users          POST   /scim/v2/Groups
GET    /scim/v2/Users          GET    /scim/v2/Groups
DELETE /scim/v2/Users/{id}     PUT    /scim/v2/Groups/{id}
```

Every request had `Authorization: Bearer <token>`. The user's `externalId` was the Pocket ID user ID.
`POST /api/admin/scim/service-provider/{id}/sync` starts a sync and waits for it, so tests need not
wait five minutes.

Seen in Phase 3, with the plugin itself as the receiver:

- Requests carry `Accept` and `Content-Type: application/scim+json`. Lists are asked for with
  `?count=1000&startIndex=1`. A user and a group are

  ```json
  {"externalId":"USER-ID","schemas":["urn:ietf:params:scim:schemas:core:2.0:User"],"userName":"NAME",
   "name":{"givenName":"Person"},"displayName":"Person Example","active":true,
   "emails":[{"value":"NAME@example.com","type":"work","primary":true}]}
  {"externalId":"GROUP-ID","schemas":["urn:ietf:params:scim:schemas:core:2.0:Group"],
   "displayName":"FRIENDLY NAME","members":[{"value":"USER-ID"}]}
  ```

- The group's `displayName` is its friendly name. Its name, which ID tokens hold, is not sent.
- Someone disabled in Pocket ID is sent as `active: false` with the data from **our** list, so the list has
  to return what was sent. Their Pocket ID session ends too.
- A client restricted to no group at all makes Pocket ID delete every listed user.
- By itself Pocket ID syncs five minutes after the **last** change, so each further change waits again, and once an hour. Read in
  `internal/scimsync/actor.go`.
- SCIM has to be turned on once for all of Pocket ID (Configuration, Features). Turning it on for a client does not sync yet.

## Jellyfin's own backup

`POST /Backup/Create` with everything selected, on 12.4: nothing from the plugin's data folder was in the file. So the
[recovery guide](RECOVERY.md#back-up) says to copy the folder separately.

## Profile pictures

Pocket ID 3.4.0, shown by the lab tests in `PictureTests.cs` and with `curl`:

- The ID token's `picture` is `<issuer>/api/users/<sub>/profile-picture.png`, the same with and without an own picture.
- Anybody can read that address. It answers with `image/png`, 300 by 300 pixels, 3 to 5 KB for initials, and `Cache-Control: public,
  max-age=900`; with `?skipCache=1` it is `no-store`. There is no `ETag` and no `Last-Modified`. An unknown user is a 404.
- Two people with the same initials get the same file.
- Read in the source: an own picture is always made into a PNG of 300 by 300. The default picture that an administrator
  can set for everybody is served as it was uploaded, with the type `image/png` whatever it is.

Jellyfin 12.0 and 12.4, read in the source and used by the same tests:

- A picture is a file in `config/users/<username>/profile.<type>`, and its path in the database. Replacing one leaves the old
  file if the type is another. Deleting one (`DELETE /UserImage`) deletes the file at the path, whoever wrote it.
- `IUserManager.UpdateUserAsync` saves a changed path with the rest of the user. The picture's tag comes from the path and the time.

## Jellyfin's row version of the "disabled" setting

Saving a user's policy (`POST /Users/{id}/Policy`) raises the row version of every permission by one, also
of those that stay the same. The plugin's own way, `IUserManager.UpdateUserAsync`, raises it only for a
permission that changes. Read in the source of 12.0 and 12.4, and shown by the `ScimAfterStop` round:
enabled and disabled by hand while the plugin was away was told apart from one other change. This is not a public
interface: check it with every new Jellyfin version.

## g. Back-channel logout to localhost

Evidence: real logout tokens arrived as `application/x-www-form-urlencoded`, and their signatures
matched Pocket ID's published keys. They have `typ: logout+jwt`, last 120 seconds, and contain `iss`,
`aud`, `sub`, `iat`, `exp`, `jti` and `events`, plus `sid` when they are about one session.

| What happened, to someone still signed in to Pocket ID | Tokens sent | Still has access |
|---|---|---|
| Signed out of Pocket ID in one browser | One with that browser's `sid` | Yes |
| Took back their consent on their own page in Pocket ID | One with `sid` **and** one without | **Yes** |
| The client was disabled in Pocket ID | One with `sid` and one without | **Yes**, once it is enabled again |
| Removed from the group | One with `sid` and one without | No |
| Disabled in Pocket ID | One with `sid` and one without | No |
| Deleted in Pocket ID | One with `sid` and one without | No |

The `SignOut` round prints this. The two arrive in either order, so the receiver must handle both without error.
A token without `sid` therefore does not prove that somebody lost access. After taking back the consent the
Pocket ID session goes on, and the next sign-in has the **same `sid`** as the logout token.

- Every token has a `kid`. No token had a `nonce`.
- Pocket ID tried again after 503: three attempts in all, about 2 and 3 seconds apart, each with a new `jti`. From its
  source: it does so for 408, 429 and 5xx only, and waits 10 seconds for an answer.
- **When one change concerns many people, Pocket ID 3.4.0 does not send every token soon.** Everyone below had one session and
  was removed from the group in one request. The plugin answered 200 to every token that came. The missing ones did not
  come within 150 seconds, but some did with the next change. Pocket ID then logs `Lease was lost for alarm`. Measured on 2026-12-25 with
  Jellyfin 12.0 on one computer:

  | People at once | Tries | Everybody signed out |
  |---|---|---|
  | 1, 2, 4 | 30, 12, 8 | Always, within 0.2 seconds |
  | 8 | 5 | Once. Otherwise one or two people stayed signed in |
  | 16 | 3 | Twice. Three people stayed signed in once |
  | 40 | 1 | No, 13 people stayed signed in. When the client was disabled, up to 20 |
- It notifies only clients that the person has signed in to at least once (source).

## Jellyfin and passwords

Read in the source of 12.0 and 12.4, where this code is the same, and shown by the rounds `Passwords` and `Stopped`:

| | |
|---|---|
| Ways to send a password | `POST /Users/AuthenticateByName` and the older `POST /Users/{id}/Authenticate?pw=`. The old prefixes `/emby` and `/mediabrowser` give 404 |
| Empty password | Accepted by the first for an account that has none. The older address always answers 400 |
| Provider throws `AuthenticationException` | 401. Counted as a wrong password |
| Provider throws `SecurityException` | 403. Not counted |
| Provider is missing (plugin removed) | 401. Counted. Setting a password reports success and does nothing |
| `LoginAttemptsBeforeLockout` reached | Jellyfin disables the account, an administrator's too. The number of wrong ones goes back to 0 at the next right one |
| `LoginAttemptsBeforeLockout` is 0 or -1 | 0 means three, -1 no limit (source). New users have -1 |
| Disabled account | 403 for any password, right or wrong. Not counted |
| Unknown name, or account without a provider | Every enabled provider is asked in turn (source) |
| "Forgot password" | The PIN from a file on the server becomes the password, through the account's provider |
| Quick Connect | Asks no provider |
