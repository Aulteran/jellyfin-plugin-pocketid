# Testing

Set up the [lab](LAB.md) first. This runs everything from a clean start and stops the servers:

```sh
python3 scripts/lab.py verify
```

| Tests | Need | What they cover |
|---|---|---|
| `scripts/test_scripts.py` | Python | Safety rules of the lab scripts, packaging |
| `tests/Jellyfin.Plugin.PocketId.Tests` | .NET | Plugin code and the fake issuer |
| `tests/Jellyfin.Plugin.PocketId.LabTests` | Running lab | Real Jellyfin and Pocket ID |

Quicker runs while working:

```sh
python3 scripts/lab.py dotnet test tests/Jellyfin.Plugin.PocketId.Tests
python3 scripts/lab.py all       # once; then, as often as needed:
python3 scripts/lab.py load-plugin
python3 scripts/lab.py dotnet test tests/Jellyfin.Plugin.PocketId.LabTests --filter Lab=Plugin
```

Lab tests fail, and are not skipped, when the lab is not ready. Each has a `Lab` trait that says what
must be loaded: `Plugin` (the shipped plugin), `Probe` (the probe plugin too) or `ProbeRemoved` (after
`unload-probe`). Do not run them without a filter.

## Helpers

These are in `tests/Jellyfin.Plugin.PocketId.Testing`.

- **`Lab`** reads the generated credentials and calls both servers' APIs.
- **`PocketIdBrowser`** signs a person in to Pocket ID without a passkey and follows a sign-in until
  it returns to the app. It uses the one-time access tokens of Pocket ID's admin API. It keeps
  cookies itself, because Pocket ID marks them `Secure` and .NET will not send those over HTTP.
- **`FakeOidcIssuer`** is a small issuer on a random localhost port. Real Pocket ID never sends bad
  tokens; this does. Set `IdTokenFlaw` before a sign-in, or call `CreateIdToken` and
  `CreateLogoutToken` with a `TokenFlaw`: wrong issuer, audience, signature, type or nonce, no
  signature, expired, or no `sub`. `RotateKey` replaces the signing key.
- **`JwksIdentityTokenValidator`** joins OidcClient to the validation library for tests. It is not the
  plugin's validator.

## The probe plugin

`tests/Jellyfin.Plugin.PocketId.Probe` is a second plugin with unprotected endpoints that shows what
happens inside Jellyfin. It is never packaged. `verify` loads it, runs its tests, removes it and
checks that its addresses return 404. Never install it on a real server.
