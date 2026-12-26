# Testing

## What has been tested

- Jellyfin 12.0 and 12.4 with Pocket ID 3.4.0, by the automated tests below, on macOS with Apple silicon.
- It also runs on Jellyfin 12.4 on Windows: sign-in and playback in desktop Firefox and in Chrome on Android worked.
- The sign-in in the official Android app and iPhone app: users have confirmed it on real phones.
- **Not tested:** an iPad, iCloud Private Relay and real TVs.

## Run the tests

Set up the [lab](LAB.md) first. This runs everything from a clean start and stops the servers:

```sh
python3 scripts/lab.py --jellyfin 12.0,12.4 verify      # or `verify` alone, for 12.0 only
```

| Tests | Need | What they cover |
|---|---|---|
| `scripts/test_scripts.py` | Python | Safety rules of the lab scripts, packaging, licences, the repository file, the workflows |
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
| `Plugin` | The plugin is loaded and set up. One test signs in over HTTPS |
| `AfterRestart` | Jellyfin was restarted. Needs the session that `Plugin` left |
| `BasePath` | Jellyfin is below `/lab-base`, over HTTP and HTTPS |
| `Probe` | The probe plugin is loaded too |
| `ProbeRemoved` | After `unload-probe` |
| `Scim` | Pocket ID syncs to the plugin |
| `NewAccounts` | Accounts are created while others watch and try to sign in to them |
| `SignOut` | Pocket ID ends sessions |
| `Passwords` | Passwords are refused and allowed again. Linking one's own account, with wrong passwords, the lockout and stolen sessions. Every test ends with the mode `Allow` |
| `BeforeStop` | Leaves accounts for the next rounds, and passwords refused |
| `PasswordsRestarted` | Jellyfin was restarted. Runs again after the next round |
| `Disabled` | The plugin was disabled on Jellyfin's plugin page |
| `Stopped` | Jellyfin runs without the plugin. Accounts are changed by hand. The state is written as a crash leaves it in the middle of removing a link |
| `AfterStop` | The plugin is back |
| `Logs` | Last: searches Jellyfin's logs for every secret the earlier rounds saw |

After these rounds, `verify` installs and updates. The commands are in [The lab](LAB.md#use-it):

| `Lab=` | When |
|---|---|
| `Installed` | `install-test`: the plugin came from a catalogue into a Jellyfin that never had it |
| `BeforeUpdate` | `install-test` with the older plugin, `update-test` with the older Jellyfin. Leaves people, links, limits, sessions, refused passwords and more, and writes down how it all was |
| `AfterUpdate` | Compares everything, then uses it: signing in and out, SCIM, passwords, playback, a library scan. The script then looks for errors in Jellyfin's log |
| `AfterRestore` | `update-test`: the older Jellyfin runs again, with the backup |

A round in which no test runs fails. `verify` proves that first, with a round that does not exist.

### The log search

The lab sets Jellyfin to log the address of every request, and everything the plugin and its libraries
say. The lab's test browser writes each code, state, nonce, cookie, ticket, access token and password for a link to
`data/run/secrets-seen.json`, and the SCIM tests write their tokens there. The `Logs` round looks for them, for the client secret and for anything shaped like an
ID token. It leaves out one line, which is Jellyfin's own: `Logging out access token ...`.

## The hand-over to an app

`HandOverTests`, in the unit tests and the lab, use two clients with their own cookies: one says it is the app's view,
with the User-Agent of an Android WebView or of the app on an Apple device, the other is the browser. Expiry after five
minutes and the limits on waiting requests are in the unit tests only, which have a clock that can be moved. No test runs
an app.

By hand:

- **Android:** a whole sign-in with the official app 2.7.3 and Chrome 133 in an Android 16 emulator with Jellyfin 12.4,
  with a one-time code at Pocket ID, so without the passkey prompt. A user has since confirmed it on real phones.
- **iPhone:** a whole sign-in in the iPhone simulator (iPhone 18 Pro, iOS 27.3) with Jellyfin 12.0, with a real test
  passkey and simulated Face ID. It used a small stand-in app that behaves like the official app as read from its source
  (1.8.0.5 and 1.8.1.1). A user has since confirmed the sign-in with the official app on a real iPhone. **Not known to
  be tested:** an iPad, an iCloud passkey and iCloud Private Relay.

## Checked by hand

No automated test runs the page's script in a real browser. Do this after a change to `Pages.cs`, and
for every new Jellyfin version:

1. Run `lab.py all`. Open `http://localhost:18096/web/`, sign in with a password and look at
   `localStorage`: `jellyfin_credentials` must still have the shape that `Pages.cs` writes.
2. Clear it, set `enableAutoLogin` to `false` and open `/PocketId/start?returnUrl=/web/%23/mypreferencesmenu`.
   At Pocket ID choose "Other ways to sign in" and use a one-time code from its admin API.
3. The settings page must open, signed in. Load `/web/` again: still signed in.

4. Link an account: with a password session, `POST /PocketId/link` and open the returned address, once 375 pixels wide and once on a wide
   screen. The page must name both accounts. With the keyboard only: an empty password is not sent; after a wrong one the page
   says so, empties the field and puts the focus there; the right one links them and opens Jellyfin.

Done on 2026-12-25 in a Chromium browser: steps 1 to 3 with Jellyfin 12.0, steps 2 to 4 with 12.4 (there
opening the home page). Not tried: Safari, Firefox, a phone, HTTPS behind a proxy, a password manager.

The admin page's script does not run in an automated test either. Do this after a change in `Admin/Page` or `LoginButton.cs`,
and for every new Jellyfin version:

1. Run `lab.py all` and open Dashboard, Pocket ID, as `lab-recovery`. Look at every tab in 375x812 and on a wide screen, in a dark and a light theme.
   Nothing may be cut off or scroll sideways. A new install, before the first save, must show the setup steps.
2. Create the SCIM token, type something as the client secret, go to another page and back. Both must be gone.
3. Open a confirmation with the keyboard only. A frame must show where the focus is. Escape must close it without doing anything, and the
   focus must be back on the button.
4. In Pocket ID, give the client a second group whose friendly name is `<img src=x onerror=alert(1)>`, and sync. The page must show it as text.
5. Remove the link of another account, then of your own. The question must say who is signed out and how they get in again, and the result must be
   in sight without scrolling. After your own, the page must offer "Sign in again", which leads to the login page.
6. Add the login button and sign out. The button must be on the login page and open Pocket ID in the same tab.
7. Move between the tabs with the arrow keys, Home and End. Jellyfin's own page must not move.
8. Change a setting and the passwords choice without saving. Open other tabs, and link an account or choose a group there. Both changes must
   still be there, with "Unsaved" on their tabs. Go to another page and back: both must be gone.
9. Empty the client ID and save, then change to another tab at once. The page must come back to Connection, with the focus on the field and the problem below it.
10. With a warning on one tab, look at the others. Each must show one line about it that leads to Overview, and the count must be on the tab.
11. Follow [Installing](INSTALL.md) and [Setting it up](SETUP.md) step by step on a clean lab (`reset`, `start`, `seed`, not `all`), with a new
   group and client made in Pocket ID's pages. The names of the buttons there change with Pocket ID's versions.

The styles of the login page without passwords are not looked at by any automated test. Do this after a change in
`LoginPresentation.cs`, and for every new Jellyfin version: add the login button, refuse passwords for everyone, and open
the login page signed out at 1280x800, 375x812 and 812x375.

1. Closed, it is one column: **Sign in with Pocket ID**, Quick Connect and the **Admin Login** link. No password fields.
2. **Admin Login** opens the window with Forgot Password below it. The recovery administrator can sign in there. A click
   outside and **Back to sign in** close it. Forgot Password opens its page.
3. Allow passwords again: Jellyfin's normal form is back.

The script of the hand-over pages does not run in an automated test either. Do this after a change to it, in 375x812 and
dark. A desktop browser has passkeys and is no WebView, so put a small proxy on another localhost port in front of the lab
that adds `; wv)` to the User-Agent of `/PocketId/start`, removes `window.PublicKeyCredential` on that page and rewrites the
port. Open the app's page through it, and its link in another tab, directly.

1. Both pages must show the same number. After **Sign in the app**, the first tab must open Jellyfin, signed in.
2. Start again and press **Cancel**. The app's page must say so, offer **Try again** and stop asking the server.
3. Get a link with `curl`, a `; wv)` User-Agent and `X-Forwarded-For: 203.0.113.7`. The browser must offer three numbers.

Done on 2026-12-25 in a Chromium browser with Jellyfin 12.0: all three, and a wrong number. The tries with apps are
[above](#the-hand-over-to-an-app).

To see a picture in Jellyfin's own pages: sign in with Pocket ID, change the picture in Pocket ID, sign in again and look at the user menu.
The lab tests check this through Jellyfin's API.

## Helpers

These are in `tests/Jellyfin.Plugin.PocketId.Testing`.

- **`Lab`** reads the generated credentials and calls both servers' APIs.
- **`PocketIdBrowser`** signs a person in to Pocket ID without a passkey and follows a sign-in until
  it returns to the app. It uses the one-time access tokens of Pocket ID's admin API. It keeps
  cookies itself, because Pocket ID marks them `Secure` and .NET will not send those over HTTP.
- **`FakeOidcIssuer`** is a small issuer on a random localhost port. Real Pocket ID never sends bad
  tokens; this does. Set `IdTokenFlaw` before a sign-in, or call `CreateIdToken` and
  `CreateLogoutToken` with a `TokenFlaw`, which lists everything that can be wrong. `Groups`,
  `Username`, `SessionId`, `Picture` and `Algorithm` set claims and the signing algorithm. `PictureAnswer` answers every address that is not for signing in. `RotateKey` replaces the key.
- **`JwksIdentityTokenValidator`** joins OidcClient to the validation library for tests. It is not the
  plugin's validator.

These are in `tests/Jellyfin.Plugin.PocketId.Tests/Support`.

- **`PluginHost`** runs the plugin's real controllers and services on a localhost port.
- **`TestBrowser`** does what the plugin's page does, with its own cookies. Use two for two people.
- **`FakeJellyfin`** keeps the sessions of a disabled account, as Jellyfin does. `Before` and
  `After` can throw at any step, to test crashes, or do what somebody else does at that moment.

- **`FakePocketIdSync`** syncs as Pocket ID does and returns the changes it sent. An empty list means the
  sync was quiet. `BeforeRequest` can restart the plugin or give up between any two requests.
- **`TestClock`** can be moved forward. Waiting on it takes no time.

In the lab tests, **`JellyfinBrowser`** does the same as `TestBrowser` at the real servers.
**`ScimRecorder`** stands between Pocket ID and Jellyfin. It writes down every request with its answer, which is
how the tests count what a sync sent, and it can lose answers.

**`LogoutRecorder`** does this for logout tokens, and can fail so that Pocket ID tries again.

The lab tests act as `lab-recovery`, whose password works in every mode. `Lab.JellyfinAdminTokenAsync` always uses the same
device, and Jellyfin ends a device's older session at a new sign-in: take a token from `AdminTokenAsync` when it has to last.

### Servers in tests

Start them with **`LocalPort`**, on both 127.0.0.1 and ::1. `http://localhost` tries ::1 first. With a server on
127.0.0.1 only, macOS can give the client the very port it is connecting to. The connection then goes to the client itself, which
reads its own request as the answer. That is rare, and more likely when many tests run at once. It is the most likely reason why
`A_bad_ID_token_is_refused_for_its_own_reason` once failed: the effect was shown on its own, but not caught in that test.

## The probe plugin

`tests/Jellyfin.Plugin.PocketId.Probe` is a second plugin with unprotected endpoints that shows what
happens inside Jellyfin. It is never packaged. `verify` loads it, runs its tests, removes it and
checks that its addresses return 404. Never install it on a real server.
