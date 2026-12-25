# Testing

Set up the [lab](LAB.md) first. This runs everything from a clean start and stops the servers:

```sh
python3 scripts/lab.py --jellyfin 12.0,12.4 verify      # or `verify` alone, for 12.0 only
```

| Tests | Need | What they cover |
|---|---|---|
| `scripts/test_scripts.py` | Python | Safety rules of the lab scripts, packaging |
| `tests/Jellyfin.Plugin.PocketId.Tests` | .NET | Plugin code, with a fake Jellyfin and the fake issuer |
| `tests/Jellyfin.Plugin.PocketId.LabTests` | Running lab | Real Jellyfin and Pocket ID |

Quicker runs while working:

```sh
python3 scripts/lab.py dotnet test tests/Jellyfin.Plugin.PocketId.Tests
python3 scripts/lab.py all       # once; then, as often as needed:
python3 scripts/lab.py load-plugin
python3 scripts/lab.py dotnet test tests/Jellyfin.Plugin.PocketId.LabTests --filter Lab=Plugin
```

Lab tests fail, and are not skipped, when the lab is not ready. Each has a `Lab` trait. Do not run them
without a filter. `verify` runs the rounds in this order:

| `Lab=` | When |
|---|---|
| `Plugin` | The plugin is loaded and set up |
| `AfterRestart` | Jellyfin was restarted. Needs the session that `Plugin` left |
| `BasePath` | Jellyfin is below `/lab-base` |
| `Probe` | The probe plugin is loaded too |
| `ProbeRemoved` | After `unload-probe` |
| `Scim` | Pocket ID syncs to the plugin |
| `ScimBeforeStop`, `ScimStopped`, `ScimAfterStop` | Accounts are changed by hand while Jellyfin runs without the plugin |
| `Logs` | Last: searches Jellyfin's logs for every secret the earlier rounds saw |

A round in which no test runs fails. `verify` proves that first, with a round that does not exist.

### The log search

The lab sets Jellyfin to log the address of every request, and everything the plugin and its libraries
say. The lab's test browser writes each code, state, nonce, cookie, ticket and access token to
`data/run/secrets-seen.json`, and the SCIM tests write their tokens there. The `Logs` round looks for them, for the client secret and for anything shaped like an
ID token. It leaves out one line, which is Jellyfin's own: `Logging out access token ...`.

## Checked by hand

No automated test runs the page's script in a real browser. Do this after a change to `Pages.cs`, and
for every new Jellyfin version:

1. Run `lab.py all`. Open `http://localhost:18096/web/`, sign in with a password and look at
   `localStorage`: `jellyfin_credentials` must still have the shape that `Pages.cs` writes.
2. Clear it, set `enableAutoLogin` to `false` and open `/PocketId/start?returnUrl=/web/%23/mypreferencesmenu`.
   At Pocket ID choose "Other ways to sign in" and use a one-time code from its admin API.
3. The settings page must open, signed in. Load `/web/` again: still signed in.

4. Link an account: with a password session, `POST /PocketId/link` and open the returned address. The
   page must name both accounts, and "Link accounts" must link them.

Done on 2026-12-25 in a Chromium browser: steps 1 to 3 with Jellyfin 12.0, steps 2 to 4 with 12.4 (there
opening the home page). Not tried: Safari, Firefox, a phone, HTTPS behind a proxy.

## Helpers

These are in `tests/Jellyfin.Plugin.PocketId.Testing`.

- **`Lab`** reads the generated credentials and calls both servers' APIs.
- **`PocketIdBrowser`** signs a person in to Pocket ID without a passkey and follows a sign-in until
  it returns to the app. It uses the one-time access tokens of Pocket ID's admin API. It keeps
  cookies itself, because Pocket ID marks them `Secure` and .NET will not send those over HTTP.
- **`FakeOidcIssuer`** is a small issuer on a random localhost port. Real Pocket ID never sends bad
  tokens; this does. Set `IdTokenFlaw` before a sign-in, or call `CreateIdToken` and
  `CreateLogoutToken` with a `TokenFlaw`, which lists everything that can be wrong. `Groups`,
  `Username`, `SessionId` and `Algorithm` set claims and the signing algorithm. `RotateKey` replaces the key.
- **`JwksIdentityTokenValidator`** joins OidcClient to the validation library for tests. It is not the
  plugin's validator.

These are in `tests/Jellyfin.Plugin.PocketId.Tests/Support`.

- **`PluginHost`** runs the plugin's real controllers and services on a localhost port.
- **`TestBrowser`** does what the plugin's page does, with its own cookies. Use two for two people.
- **`FakeJellyfin`** creates accounts enabled and without a password, as Jellyfin does. `Before` and
  `After` can throw at any step, to test crashes.

- **`FakePocketIdSync`** syncs as Pocket ID does and returns the changes it sent. An empty list means the
  sync was quiet. `BeforeRequest` can restart the plugin or give up between any two requests.
- **`TestClock`** can be moved forward. Waiting on it takes no time.

In the lab tests, **`JellyfinBrowser`** does the same as `TestBrowser` at the real servers.
**`ScimRecorder`** stands between Pocket ID and Jellyfin. It writes down every request with its answer, which is
how the tests count what a sync sent, and it can lose answers.

## The probe plugin

`tests/Jellyfin.Plugin.PocketId.Probe` is a second plugin with unprotected endpoints that shows what
happens inside Jellyfin. It is never packaged. `verify` loads it, runs its tests, removes it and
checks that its addresses return 404. Never install it on a real server.
