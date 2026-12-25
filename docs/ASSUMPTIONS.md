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

| What happened | Tokens sent |
|---|---|
| Person signed out of Pocket ID | One with `sid` |
| Person removed from the group while still signed in to Pocket ID | One without `sid`, **and** one with `sid` for the live session |

In the second case the two arrive in either order, so the receiver must handle both without error.
Pocket ID notifies only clients that the person has signed in to at least once.
