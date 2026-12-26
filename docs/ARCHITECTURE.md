# Architecture notes

This is an unofficial plugin. It is not part of the Jellyfin or Pocket ID projects.

**State now:** in the lab, people can sign in with Pocket ID, accounts can be linked, Pocket ID can
create, disable and enable accounts over SCIM and sign people out, and passwords can be refused. There is an
admin page and a login button. This page records what is built and what changes to the code must respect.

## Repository

| Path | Contents |
|---|---|
| `src/Jellyfin.Plugin.PocketId` | The plugin, and `meta.json`, which Jellyfin reads |
| `build/PluginDependencies.props` | The plugin's dependencies, shared with the probe plugin |
| `Directory.Build.props` | Warnings as errors. Reads the plugin version from `meta.json` |
| `Directory.Packages.props` | Exact package versions. `packages.lock.json` files pin the rest |
| `scripts` | The [lab](LAB.md), packaging and the files of a [release](RELEASING.md) |
| `licenses`, `THIRD-PARTY-NOTICES.md` | The licences of what is in the zip |
| `.github/workflows` | [Automated builds](RELEASING.md#the-automated-builds) |
| `tests` | See [Testing](TESTING.md) |

## Parts

| Part | Job | State |
|---|---|---|
| `State/` | Settings, links, waiting accounts and session records in one file | Built |
| `SignIn/` | OpenID Connect code flow with PKCE, state and nonce; linking one's own account; the [hand-over to the Android and iPhone apps](#handing-over-to-an-app) | Built |
| `Accounts/` | The only code that creates, links, enables, disables or signs in to Jellyfin accounts | Built |
| `Admin/` | The admin page, its endpoints, warnings, connection test and login button | Built |
| `Scim/` | Takes in people and groups from Pocket ID | Built |
| `SignOut/` | Ends Jellyfin sessions when Pocket ID says so | Built |
| `Pictures/` | Copies profile pictures after sign-ins | Built |
| `Passwords/` | An authentication provider that always refuses. `Accounts/` gives it to accounts | Built |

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
  To repair it, stop Jellyfin, look at both files, and copy the backup over the
  file, or move both away to start again without links.
- **It starts empty only if there is certainly no file and no backup.** A folder that may not be read, a link that leads to
  nothing and a folder in place of the file are `Unreadable`. `File.Exists` says no to all of these, so it is not used.
- **It never overwrites what it does not know.** Before each change it compares the file with what it last read or wrote. If the file was changed,
  replaced or taken away while Jellyfin was running, or one appeared, the condition becomes `ChangedOutside` until a restart.
  If the file just cannot be read at that moment, only this change fails.
- A change that leaves the content as it is writes neither the file nor the backup.
- A new field needs a default, or a new `SchemaVersion` with a conversion. Unknown fields are damage.
  Version 2 added SCIM, version 3 the password setting and version 4 the pictures. An older file is converted when it is read; an
  older plugin refuses a newer file.
- Settings are not in Jellyfin's plugin configuration. Its generic endpoint
  `/Plugins/{id}/Configuration` returns the whole configuration to administrators and accepts changes without checking
  them, and Jellyfin silently replaces a damaged file with defaults. So `PluginConfiguration` stays empty.

## Signing in

| Address | For | Does |
|---|---|---|
| `GET /PocketId/start` | Everyone | Sends the browser to Pocket ID. Optional `returnUrl`, such as `/web/#/home`. The view of an Android or Apple app gets [another page](#handing-over-to-an-app) unless there is `direct=true` |
| `GET /PocketId/callback` | Everyone | Checks the answer, prepares the account, shows a page with a ticket |
| `POST /PocketId/complete` | Everyone | Exchanges the ticket for a Jellyfin session, or [confirms a link](#linking-ones-own-account) with the Jellyfin password |
| `POST /PocketId/link` | Signed-in users | Begins linking the caller's account; open the returned address in the same browser |
| `POST /PocketId/handover/approve` | Everyone | The answer of the person in the browser to an app that waits |
| `POST /PocketId/handover/wait` | Everyone | Tells a waiting app whether there is an answer |

1. **Start** makes state, nonce and PKCE verifier. Together with the time, the return address, a request to link, the
   ID of an app that waits and a hash of the settings they go into a cookie that is encrypted and authenticated with a key that is only in memory. The server keeps
   nothing: anybody can start a sign-in, so this must not cost memory or push out somebody else's.
2. **Callback** needs the cookie that belongs to the state, not older than 10 minutes and made with the same settings. `IdTokenValidator`
   checks signature, algorithm, type, issuer, audience and lifetime; `PocketIdClient` checks nonce,
   `sub` and the group. Only now, when it is known who it is, `SignInRequests.TryUse` remembers the state for as long as the cookie could
   come again, so a sign-in counts once. When that memory is full (10,000, and 200 for one person), it refuses and forgets nothing.
   Then the person's account is found or created. The page gets a ticket for one minute, tied to a new cookie.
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
- **Cookies** are `__Host-` cookies on HTTPS, which need the path `/`. Each sign-in under way
  has its own, named after its state, so several tabs work. A browser keeps the latest three. The return address may have 1024
  characters, so that each stays below the 4 KB that browsers allow and all together below what proxies usually allow.
- **Tickets and requests to link** are in memory (`PendingStore`), and only for people who have proved who they are.
  Whoever has more than 20 loses their own oldest one. [Waiting apps](#handing-over-to-an-app) are the one thing that
  somebody who has proved nothing can make the server keep.
- **Requests that anybody can cause.** Pocket ID's settings and keys are loaded once in 10 minutes for all sign-ins together, and after
  a failure not again for 5 seconds. They are also loaded again when an ID token has an unknown key, which only Pocket ID itself can bring about,
  so a changed key needs no restart. A made-up answer still costs Pocket ID one refused request for a token.
- **The log** gets one line a minute for each reason why a sign-in was refused, so nobody can fill it or hide another reason.
- **Pushed authorization requests** are off, because they would let anyone make Pocket ID store data.
  The Pocket ID client must not require them.
- **One host.** Pocket ID's published addresses must be on the issuer's host. A setup where the token
  address is on an internal host is refused.

### Handing over to an app

The official Jellyfin apps for Android and for iPhone and iPad (Jellyfin Mobile) show the web client in a view where
Pocket ID cannot use a passkey. A plugin cannot change that. The person signs in in the phone's browser instead, and the
app gets the session. Swiftfin and other native apps cannot use this; they use [Quick Connect](QUICK-CONNECT.md).
What was tried with which app is in [Testing](TESTING.md#the-hand-over-to-an-app).

1. `GET start` from such a view, without `link=true` or `direct=true`, keeps a request for five minutes and shows a page:
   a link with a random ID that opens in the browser, a number from 10 to 99, and "Back to Jellyfin", which just leaves
   the request to expire. The app also gets a cookie with a second secret (`__Host-PocketIdWait`, `HttpOnly`,
   `SameSite=Strict`). The page does not otherwise offer the direct way (`direct=true`): without passkeys Pocket ID leads
   nowhere in the app, and Back does not return from it.
   - **Android:** the User-Agent contains `; wv)`. If the WebView does have `PublicKeyCredential`, the page goes on to
     the direct way at once.
   - **Apple:** the User-Agent contains `AppleWebKit/`, does not contain `Safari/`, and contains `iPhone`, `iPad` or
     `Macintosh` (an iPad may call itself a Macintosh). The page is marked for Apple, and its script shows it only if
     `window.ExpoAppInfo` and `window.NativeShell.openUrl` exist, which the official app provides. All other Apple views
     go on to the direct way, as before. `PublicKeyCredential` is not used to decide: that it exists in such a view does
     not mean that passkeys work there. The button calls `NativeShell.openUrl`, which opens a Safari window on top of the
     app; an ordinary link would load over the waiting page. A second press within a second is ignored.
2. The link (`start?handover=<ID>`) starts an ordinary sign-in in the browser: PKCE, state, nonce and browser cookie.
   The ID travels in the encrypted cookie of that sign-in. It can be started again until it is answered or expires.
3. The callback prepares the account and, instead of giving the browser a ticket for a session, asks whether the app may
   sign in. It names the person and says whom the question is for. If the app asked from the same network as the browser
   (the same IPv4 address, or the same first 64 bits of IPv6), it shows the app's number. Otherwise, also between IPv4
   and IPv6, the person has to choose that number out of three. One wrong choice ends the request.
4. `POST handover/approve` needs the ticket of that page, the browser's `SameSite=Strict` cookie and `Origin`. The page
   cannot be framed. Only the first answer to a request counts.
5. The app's page asks `POST handover/wait` every two seconds, and when it comes back to the front. That needs the app's
   cookie and `Origin`. After an approval it answers once with an ordinary ticket, bound to the WebView with the ticket
   cookie. `complete` then makes every check of any sign-in: disabled account, remote access, schedule, lost access,
   sign-out notices and the device limit. Remote access is judged by the app's address.

**What keeps it safe**

- The ID in the link starts a sign-in and nothing else. It gives neither a session nor the state of the request; for
  both, the app's cookie is needed.
- The browser never gets a Jellyfin session from this.
- IDs and secrets are stored as hashes and are not written to the log. Like the callback, `start` removes the query from
  the request before Jellyfin can log it. A reverse proxy's log can still hold the ID, which is of little use (see above).
- One network keeps 20 requests, and the server 10,000; the oldest goes first. So somebody with very many addresses can
  push out other people's waiting requests, who then start again.

**The risk that is left.** Somebody can start a request in their own app and send the link to somebody else. **A person
who approves a request that somebody else started signs that person in to their own account.** Against this there are the
words on the page, and the number when the two are on different networks. Neither helps against somebody who is believed:
they can tell the number too. On the same network, one button is enough. Somebody who is signed in at Pocket ID in that
browser may reach the question without being asked for their passkey.

Also:

- **Behind a reverse proxy, set Jellyfin's known proxies.** Otherwise every request seems to come from the proxy: the number
  is never to be chosen, and the whole server shares one limit of 20 waiting apps.
- The app's session belongs to the Pocket ID session of the browser. Signing out of Pocket ID there
  [signs the app out too](#signing-out), unlike a TV with Quick Connect.
- The app has to be connected to the public URL, as for every sign-in here.
- After approval, on Android the person returns with the phone's recent apps, not with Back, which in the browser leads
  into Pocket ID's old pages. The app completes the sign-in when it comes to the front. If Android closed it meanwhile, one
  starts again. On Apple devices the person taps Done to close the window, and the app's page completes the sign-in.
- Jellyfin's device list shows the session as "Jellyfin Web", separate from the app's own entry.
- If the answer with the ticket gets lost on the way, the person starts again.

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

`AccountService` lets one change through at a time. Everything that changes an account or a link goes
through it, logout too.

A new account is closed to everybody until it is ready:

1. An `AccountSetup` is saved with a random name, `pocketid-setup-` and 64 hex digits.
2. The account is created under that name, **disabled and with a random password in the same write**.
3. It is closed once more, whatever may have happened to it, and its sessions are ended. The link is saved.
4. It is renamed. If the person has access, its sessions are ended again and it is enabled. The `AccountSetup` is removed.

After a failure the account is disabled, and the next sign-in continues with it.

- **`JellyfinServer.CreateAsync` writes to Jellyfin's database** (`JellyfinDbContext`) and not through
  `IUserManager.CreateUserAsync`, which makes an account that is enabled and has no password, for its caller to change
  afterwards. Everybody who is signed in to Jellyfin can list its users, so a name is no protection. Compare the method with
  `UserManager.CreateUserAsync` for every new Jellyfin version; a lab test compares the settings of both kinds of account.
- **Nobody may sign in with a password** to an account with such a name or an unfinished `AccountSetup`, nor ask for a new password:
  `UserEditFilter` answers 403 before Jellyfin looks at it. Quick Connect needs a session, and there is none.
- **Every way to enable an account** goes through `EnableAsync`, which first ends all its sessions. Jellyfin refuses the sessions of a
  disabled account and keeps them. It also checks a sign-in first and makes the session later, which can be just after the account
  was closed. Without this, such a session would work when the account is enabled again.

| Situation | Result |
|---|---|
| The username exists in Jellyfin | Nothing is created or taken over. The person is put on the waiting list |
| Jellyfin does not allow the username | The same. The name is not changed into another, which could be somebody else's |
| The account was disabled by a person | Refused, and it stays disabled |
| The account was disabled by the plugin | Enabled again |
| An administrator deleted the linked account | The link is removed and a new account is made, at the next sign-in or sync |
| The issuer address changes | Everyone counts as a new person, so existing accounts must be linked again |

An unfinished account that is not needed any more stays, disabled, for an administrator to delete:
the plugin never deletes users.

### Changing a Jellyfin user

`IUserManager.UpdateUserAsync` and `UpdatePolicyAsync` save everything about a user, so they undo what somebody else changed since
the user was read. `JellyfinServer` therefore changes users through Jellyfin's own database context, and only what it means to change:

- **Disabling, the password provider and closing a new account** go through `ChangeAsync`. The database context saves only the columns that differ. If
  the same row changed in between, Jellyfin's row version shows it, and the change is made again to the newer data. The row version
  goes up as with any change in Jellyfin, so somebody who saves an older copy at that moment gets an error instead of undoing it.
- **The picture** is replaced only while it is still the one that was looked at.
- **Before a session starts**, the time of the last activity is written alone. Otherwise Jellyfin saves the whole user for it.

`SetDisabledAsync` returns the row version of its own change, or nothing if the account was disabled already. So the plugin never takes
an administrator's decision for its own, however close the two are.

What is left is Jellyfin's own: it saves the whole user for the first request after a pause of one minute, and for "Forgot password". That can
undo any change made in the same moment, by whomever. So after disabling an account, refusing a password or setting a picture the plugin looks again.

Jellyfin keeps no copy of users in memory, so there is nothing to refresh. `UpdateUserAsync` raises no event either. Check both, and the
tables, for every new Jellyfin version.

### Taking access away and giving it back

`AccountService.Access.cs` does this. `Access` on the link says what Pocket ID last said:

| `Access` | Means |
|---|---|
| `Unknown` | An administrator made the link, or created the account for a waiting person. Nothing is confirmed |
| `Granted` | Pocket ID confirmed the person and the group, by a sign-in, by self-linking or by SCIM |
| `Disabled` | In the group and disabled in Pocket ID |
| `Removed` | Not in the group, or deleted in Pocket ID |

**Closing** an account saves the intention first (`Closing`), then ends every session, disables the
account, ends the sessions again and looks whether it stayed disabled. The second look is needed because
Jellyfin saves the whole user when it notes their last activity, which can undo a change made
meanwhile. The start of the plugin, and the start of every sync, finish what was cut off.

A Jellyfin **administrator** is signed out everywhere and not disabled. `AdminKeptSince` is the
warning for the admin page. Their password goes on working in the mode `Allow`, and in `RefuseSelected`
unless they are selected. In `RefuseEveryone` it is refused.

**`DisabledByPlugin`** says whose decision the disabled account is. Only then may the plugin enable it:

| What happens | Result when access is back |
|---|---|
| The plugin disabled the account | Enabled |
| It was disabled by hand before, or after the plugin had failed to disable it | Stays disabled |
| The plugin disabled it, someone enabled it and disabled it again | Stays disabled |
| The plugin disabled it, someone changed other settings of the user | Enabled |
| Someone enabled it while the person had no access | The next sync disables it, and then it is the plugin's again |

Jellyfin 12.0 raises no event when an administrator changes a user's policy. So `UserEditFilter`, an MVC
filter, runs after every action of Jellyfin's own `UserController` that changes something, and looks at the accounts
the plugin disabled. While the plugin is not running, only Jellyfin's row version of the "disabled"
setting is left as a trace: `DisabledVersion` remembers it. One change since then cannot have been
"enabled and disabled". Two or more can, so then the account counts as disabled by hand and stays
disabled, and the log says so. An administrator who only saved other settings twice in that time has
to enable the account by hand.

One case cannot be told apart. If Jellyfin stops in the middle of closing an account and someone disables that
account by hand while the plugin is not running, it looks like the plugin's own work, and the account
is enabled when access is back.

An answer from Pocket ID that is older than the loss of access (`AskedAt`) does not give it back.

Jellyfin itself disables an account after too many wrong passwords, if a limit is set. For the plugin
that is the same as disabled by hand: it stays disabled until an administrator enables it.

### Linking one's own account

The caller proves the Jellyfin identity with an access token and the Pocket ID identity by signing in,
in the same browser. `POST /PocketId/link` leaves a cookie that works once within two minutes. After Pocket ID, a page shows
both names, and the person confirms with the **password of the Jellyfin account**. The Jellyfin session must still exist then.

An access token alone is not enough, because it can be stolen: somebody else in the group could link the account to themselves
and would keep it after the session has ended.

**Where the password is asked for.** On the last page, by `POST /PocketId/complete`. Only there it is known that everything else is in
order, so nobody types it for nothing, and it goes no further than one request to Jellyfin's own address. It is in the body of
that request and nowhere else: not in an address, cookie, ticket, log line, error or the state. Asking at `POST /PocketId/link` would mean
to remember on the way through Pocket ID that it was right. The ticket that comes with it stands for one person, one
Jellyfin user, one session and one browser, so a password never confirms anything else.

**Jellyfin checks it**, with `UserManager.AuthenticateUser(…, isUserSession: false)`, as when somebody changes their own password.

| | |
|---|---|
| A wrong password | Counts towards the account's limit of failed logins, and Jellyfin disables the account when it is reached. The plugin raises the event that Jellyfin's login raises, so the dashboard's activity shows it |
| Disabled account, remote access, access schedule | Refused as at the login page |
| A right password | Sets the count of failed logins back to 0, as a login does. It makes no session, changes no time of last login and does not save the whole user |
| Tries | Five wrong ones for each confirmation, one at a time. The time for the page does not start again. Then the person starts again at Pocket ID |
| Time | One minute at most, because another plugin's provider may ask a server elsewhere. Nobody else waits for it |

Everything else is checked first, so that nobody can try passwords here who could not link anyway, and once more after it.

**Without a password that Jellyfin can check** an administrator has to make the link. That is so if the account has none, if
passwords are refused for it, or if its authentication provider is missing. `POST /PocketId/link` already says so
(`password_not_usable`). An empty password is refused before Jellyfin sees it, because Jellyfin accepts it for an account without one.

**An administrator needs no password** for `PUT links/{userId}`, not for their own account either. Asking there would protect nothing: whoever has
an administrator's session can link any other account, make a new administrator or an API key, and install plugins.

### Removing a link

`DELETE links/{userId}` ends **every** session of the account, also those from a password or Quick Connect and those from before the link.
The account stays as it is: enabled or disabled, with its settings, history and password setting. An account of a person whose access was
just being taken away is closed first, because without the link nobody would finish that.

1. In one write, the link is removed and the account is noted in `Ending`. Every way that removes a link uses `WithoutLink`, which does both.
2. All sessions are ended and looked for again, up to three times. Jellyfin saves a session after a request, so one in use can come back.
3. The note is removed.

If step 2 fails or Jellyfin stops, the note stays. The answer is then 202 and not 204, and there is the warning `signOutPending`. The start of the plugin, every
sync, a second `DELETE` and a new link for the account finish it. The account cannot be linked again before.

A sign-in under way finds no link, or the mark that `DELETE` leaves for the person, and stops. A request to link needs its session, which has ended.

Removing a link is no way to shut somebody out, because the account stays open. To do that, disable the account.

How the person gets in afterwards depends on the [passwords setting](#passwords), which removing a link does not change. With Pocket ID they get a
new account, or wait if the username is taken, until the account is linked again.

### Administrators

All below `/PocketId/admin`, only for Jellyfin administrators and API keys:

| Request | Does |
|---|---|
| `GET status` | Says whether the stored state is usable and settings exist, and whether this Jellyfin is newer than the last one tested |
| `GET users` | Jellyfin's users, with who is linked, who can be the recovery administrator and who could not sign in without a password |
| `POST connection-test` | Reads the published settings and keys of `{"issuerUrl"}`, or of the stored issuer. See [below](#the-connection-test) |
| `GET login-button`, `POST login-button`, `DELETE login-button` | The [button on the login page](#the-login-button) |
| `GET settings`, `PUT settings` | Settings, and the addresses for Pocket ID. The client secret is never returned; leave it out to keep it. The recovery administrator can be replaced, not removed |
| `GET links`, `PUT links/{userId}`, `DELETE links/{userId}` | Links. `PUT` takes `{"subject": "<Pocket ID user ID>"}`. `DELETE` also [ends every session](#removing-a-link) of the account, the caller's too if it is their own. 204, or 202 if some may still be open |
| `GET waiting` | People who wait |
| `POST waiting/create` | Creates the account under another name: `{"subject", "username"}`. It stays disabled until the person signs in or the next sync confirms them |
| `POST waiting/dismiss` | Forgets the person until they sign in again or the next sync |
| `GET passwords`, `PUT passwords` | Whose password is refused: `{"mode", "selected"}`. See [Passwords](#passwords) |
| `GET warnings` | What an administrator should know about; see below |
| `GET scim` | Whether SCIM is on, the address for Pocket ID, the last contact, the last problem, and the groups Pocket ID sent |
| `POST scim/token`, `DELETE scim/token` | Makes a token, shown only in this answer, or revokes it |

To give a waiting person an existing account, use `PUT links/{userId}`.

A warning has a `kind`. Depending on it, it has a `userId`, a `detail` (a number, version or group name), and for the
first kind `username` and `since`:

| `kind` | Means |
|---|---|
| `administratorWithoutAccess` | A linked administrator lost access in Pocket ID. The account is still enabled |
| `recoveryAdministratorUnusable` | Passwords are refused and the recovery administrator could not sign in with one now |
| `recoveryAdministratorLockout` | Jellyfin disables the recovery administrator after `detail` wrong passwords, which anybody can send |
| `recoveryAdministratorNoRemoteAccess` | The recovery administrator may not connect from outside the local network |
| `recoveryAdministratorSchedule`, `recoveryAdministratorClosedNow` | The recovery administrator has an access schedule. The second one: it shuts them out at this moment |
| `passwordSettingPending` | This account could not be made to fit the password setting yet. The plugin keeps trying |
| `signOutPending` | The link of this account was removed and some of its sessions may still be open. The plugin keeps trying |
| `passwordRefusedOutsideSetting` | This account has the refusing provider although the setting does not say so. Saving the setting again repairs it |
| `setupAccountLeftOver` | An unfinished account that is not needed any more. An administrator can delete it |
| `linkedToOtherIssuer` | This many links belong to another issuer and do not work |
| `scimGroupNotChosen` | There is a SCIM token but no group ID, so SCIM gives nobody access |
| `scimGroupNotSent` | Pocket ID has sent groups, but not the one in the settings |
| `scimGroupLooksDifferent` | The group's name and the friendly name of the chosen group differ in more than capitals, spaces and signs |
| `loginButtonOldAddress` | The login button does not lead to the public URL in the settings |
| `jellyfinNotTested` | This Jellyfin is newer than `Compatibility.LastTested`. Also logged once at start |

The four about limits of the recovery administrator come in every password mode. They may be on purpose, so nothing is refused because of them.
The page also shows them before passwords are refused.

A new kind needs a text in `admin.js`, and in `warningPlaces` a title, the tab it belongs to and the place there that solves it. A test
fails without them.

### The admin page

`Admin/Page/admin.html` and `admin.js`, in Jellyfin's dashboard under "Pocket ID".

- **Jellyfin gives both files to anybody**, without a login: `GET /web/ConfigurationPage` has no authorization. So they
  hold no data, and everything comes from the endpoints above with the administrator's token.
- The web client puts the `data-role="page"` element into its own page and imports the script named by `data-controller`.
  It runs the HTML through its translations, so a dollar sign with a brace must not be in there.
- Text from outside is set with `textContent`. Jellyfin's own message boxes are not used, because some of them take HTML.
- Jellyfin keeps the page and shows it again later. So the page loads everything at `viewshow`, and at `viewhide` it
  clears the client secret and the SCIM token.
- **Five tabs**, and all of them are in the page at all times. The closed ones are only hidden. When the page is left, the open tab
  stays, and Jellyfin shows it again on the way back.
- **A warning is never out of sight.** Overview shows all of them in full, and every other tab its own. The rest is one line there,
  such as "2 more on other tabs", that leads to Overview. The tabs carry the number of theirs. A warning that belongs to no tab
  (`jellyfinNotTested`) is shown in full on all of them, and so is a kind that the script does not know.
- **Edits that are not saved** survive another tab and everything done there, although each action loads the data again: `load` fills
  a form again only if it is named, and otherwise leaves the fields alone that somebody changed. Leaving the page drops them.
- **What happened is said at the bottom**, which stays in sight, beside the button that saves the open tab. When the server refuses a
  field, the page opens the Connection tab and puts the focus on the first such field.
- The tabs follow the usual keyboard pattern (arrows, Home, End). Their handler calls `preventDefault`, and Jellyfin's own handler
  for keys leaves such events alone.
- Colours come from Jellyfin's `--jf-palette-*` variables, so the page follows the theme. The values behind them are for a dark one. The icons
  are in a `template` in the HTML and copied by the script.
- The server keeps the last sync problem for good. Overview calls it a problem only while there was no contact after it. The Sync tab always shows it.
- Changing the issuer asks first, because the links and SCIM are lost for practical purposes. Only the page asks. The endpoint does not.

### The connection test

The server makes the request, so it could be used to look around in its network. It is only for administrators, takes only
addresses that could also be saved as the issuer (HTTPS, or HTTP to this computer), sends nothing secret, does not follow
redirects, reads keys only from the same host, and stops after 10 seconds in all or 1 MB per answer. One runs at a time.
The answer is one of five fixed words, never text from the other side. What is left: an administrator can find out
whether a host in the network answers over HTTPS with a trusted certificate. They can learn as much by saving it as the issuer and signing in.

### The login button

Jellyfin has no place for plugins on its login page, only the "login disclaimer" of its branding, which belongs to the
administrator. When an administrator clicks "Add the button", `LoginButton` puts one line and an empty line in front of the text that is there.

- **A form and not a link**, because the web client opens every link in this text in a new tab. The address is the
  full public URL, because the web client may be served from another path.
- The web client reads the text as Markdown with HTML and cleans it with DOMPurify. `form`, `button`, `action`, `method`,
  `type` and `class` survive on 12.0 and 12.4. HTML comments do not reach the page, and the line is recognised without one.
- **First and in one line**, because text before it could turn it into something else, such as code. The empty line ends the HTML,
  so the administrator's text looks as before.
- It changes or removes only a line that is exactly as it wrote it, wherever that is now. If anything else in the text mentions
  the button's class or `/PocketId/start`, somebody edited it (`Edited`): then nothing is changed, and the page says so.
- Changing the public URL does not change the button. There is a warning until an administrator corrects it.

### The login page without passwords

While passwords are refused for everyone, `LoginButton` (`LoginPresentation.cs`) adds two things: a second line to the
login text, with a checkbox in a label, and an `@import` of `/PocketId/login.css` to Jellyfin's Custom CSS. The endpoint
answers with styles only in that mode. The styles are all there is to it, with no script:

- Jellyfin's wrappers step aside (`display: contents`), so that its buttons and the plugin's form one ordered column.
- **Admin Login** is the label of the checkbox. While it is checked, Jellyfin's password form is shown as a window. The
  backdrop, "Back to sign in", is part of the same label, so a click outside the window unchecks it.
- Forgot Password is put between the window and the way back. The other buttons behind the window are hidden, so that the
  Tab key does not reach them.
- They apply only to a page with the button and the checkbox, in a browser with `:has()` and CSS nesting. Otherwise the
  checkbox stays hidden and Jellyfin's form is as always.

**They depend on Jellyfin's class names and layout**, which are not a public interface: `#loginPage`, `.readOnlyContent`,
`.visualLoginForm`, `.manualLoginForm`, `.btnManual`, `.btnCancel`, `.btnQuick`, `.btnSelectServer`,
`.btnForgotPassword`, `.loginDisclaimerContainer`, `.loginDisclaimer`, `.sectionTitle`, `.inputContainer`,
`.emby-button.block` and the variable `--jf-palette-background-paper`. [Check them](TESTING.md#checked-by-hand) with every
new Jellyfin version. This changes how the page looks and nothing else: the server refuses the passwords.

### Sessions

For each session the state holds the Pocket ID session (`sid`), the Jellyfin user and device, and the
SHA-256 hash of the access token. Device IDs are not enough: a browser keeps its ID for later
sessions. Records of ended sessions are removed at start and at each sign-in.

To end all sessions of a user, `EndAllSessionsAsync` revokes the tokens and then closes what is still connected. Jellyfin closes only the web
sockets of the devices that the tokens were made for, but a client can name another device when it opens one.

### Pictures

At each sign-in with Pocket ID, `PictureCopier` copies the person's picture to the Jellyfin account.

**It never holds a sign-in up.** The sign-in only puts a note in a queue. One background worker takes them one by one. 50 can wait; more
are left out until their next sign-in. Everything that goes wrong ends in one log line (61) with a fixed word or the type of
the exception. The worker stops with Jellyfin, in the middle of a download too.

**It asks Pocket ID and nothing else.** The `picture` claim is used only if it is exactly
`<issuer>/api/users/<sub>/profile-picture.png` and `sub` is a GUID. That is what Pocket ID 3.4.0 always sends. The
request goes to an address made from the two checked values. It has no cookie, no token and no login, and redirects are not followed.
The whole download has 10 seconds and 2 MiB, counted while reading. The header must say PNG, JPEG or WebP, and so must the first bytes, which
also decide the file extension. SVG is not allowed. `PictureHeader` reads the width and height from the file without decoding it:
more than 4096 either way, or none that can be read, is refused, because a small file can say that it is huge and Jellyfin would
need the memory for it. Pocket ID scales every person's picture to 300 by 300, but not the default picture that its administrator can set.

**What counts as the plugin's picture** is the file name: `pocketid-<user ID>-<hash>.png` in Jellyfin's folder
`config/users`. A picture uploaded in Jellyfin is always called `profile`. So this is right also after a crash and when
the plugin's data was lost.

| The account has | What happens |
|---|---|
| no picture, and never had one from the plugin | It gets the one from Pocket ID |
| the plugin's picture, and Pocket ID has another | It is replaced, and the old file deleted |
| the plugin's picture, and Pocket ID has the same | Nothing |
| a picture that somebody set in Jellyfin, also in place of the plugin's | It stays. A file of the plugin's that is left is deleted |
| no picture, because somebody deleted the plugin's | It stays without, until Pocket ID has another picture. For this the state holds the hash of the last one |

- Pocket ID gives everybody a picture. Without an own one it is the initials, or the administrator's default. Neither the claim nor
  the answer says which, so these are copied too. If the initials change, that is another picture: somebody who deleted theirs gets it.
- Pocket ID sends no `ETag` or date, so the picture is downloaded at every sign-in and its hash compared. That is a few
  kilobytes. `?skipCache=1` keeps a proxy from answering with a picture that is up to 15 minutes old.
- The picture is set in one step, then looked at again after two seconds, and up to four times: Jellyfin saves the time of a person's
  first request together with the whole user as it was when the request began, which can undo the change. The old file is deleted only after that.
- Unlinking leaves the picture and forgets the hash. So does deleting the plugin. When an administrator deletes an account, Jellyfin
  leaves the files of its pictures, and so does the plugin.
- Jellyfin shows a user's picture to anybody who knows the user's ID, without a login, as Pocket ID does.

## SCIM

The addresses are below `/PocketId/scim/v2`: `Users` and `Groups` with `GET`, `POST`, and `GET`, `PUT` and `DELETE` by ID.
There is no `PATCH`, filter or discovery, because Pocket ID 3.4.0 uses none; a filter gets a 400.

### How Pocket ID syncs

It reads all users and all groups. It then sends every user that is missing or different, **deletes every
listed user it does not know**, and does the same with groups. It does this five minutes after a change, every
hour, and on "Sync now". So:

- The lists say what the plugin has really done. Whatever failed or was cut off looks different and is
  sent again.
- Nobody may be listed whom Pocket ID could wrongly delete.
- A wrong list is worse than none. Damaged data, or any other failure, is a 5xx and never an empty
  list. Everything that is stored was checked first, because Pocket ID stops syncing if it cannot read the list.

### Who is listed

Linked people of the current issuer whose access is `Granted` or `Disabled` and whose Jellyfin user
exists. Never local accounts, people without access, people who wait, or people who were only linked by an
administrator. Someone who signed in but was never sent is listed after one minute, with their ID as
username. This differs from every real username, so Pocket ID sends the real data, or deletes them if they lost access
meanwhile.

### The group

SCIM sends a group's ID and friendly name, but **not** its name, which is what ID tokens have. The
friendly name is not unique. So the setting `scimGroupId` holds the ID, and without it SCIM gives
nobody access. `GET /PocketId/admin/scim` lists the groups that came, to choose from.

Users come before groups. `POST Users` therefore only stores the person. The account is created or enabled when the
configured group arrives with them as a member. The list shows as members of this group whoever the plugin gave
access to, not what was sent. So after a change of the setting, too, Pocket ID sees any difference.

| What Pocket ID sends | What happens |
|---|---|
| New user | Stored, 201. If already known, 200 |
| User with `active: false` | Account closed (`Disabled`) |
| User with `active: true` | Account opened, if they were in the group all the time |
| Configured group | Whoever left is closed (`Removed`), whoever is in it gets an account or access back |
| Configured group, a member's username is taken | Everyone else is dealt with. That person waits, and the answer is 409, at every sync until an administrator decides |
| Deleted user, or deleted configured group | Closed (`Removed`) |
| Another group | Stored and returned, no effect |

**The Pocket ID client should be restricted to exactly the configured group.** If it is open to other
groups or to everyone, only members of the configured group get an account, but the others are never listed, so
Pocket ID sends each of them again at every sync. That does no harm, but no sync is quiet. If the
client is restricted and no group is allowed, Pocket ID deletes everyone, and all accounts are closed.
If Pocket ID is set to leave groups out, nobody gets access and `GET scim` says `GroupsNotSent`.

### The token

- 256 random bits, shown once and stored as a SHA-256 hash. A new one replaces the old one. A new issuer in
  the settings removes it, with everything the old Pocket ID sent.
- `ScimTokenAttribute` checks it before anything of the request is read. No token, a wrong one and SCIM being
  off all get the same 401.
- A wrong token waits half a second, for up to 16 requests at a time. Nobody is locked out, and the right
  token never waits.
- One token is for one Pocket ID client. The plugin cannot tell two apart that use the same token. The
  second one can give nobody access, because its group has another ID, but it deletes the people it does
  not know. Their accounts are then closed until the next sync of the first one.

### Limits

- 10,000 people, 1,000 groups, and no new entries once `state.json` has 32 MiB (`ScimService`), so whoever has the token cannot fill the disk. A
  new entry beyond that gets a 507 and `TooMany` is shown to the administrator. Pocket ID goes on with the others. Whoever is
  there already stays in the list, because Pocket ID acts on it, and can always be changed, closed and removed. The configured
  group and people with a linked account are never refused.
- 16 KB per user, 4 MB per group (about 80,000 members), 1000 per page, at most 10 emails.
- Pocket ID waits 30 seconds for each answer. All new accounts are created while it waits for the answer to
  the group. In the lab that took 0.1 seconds each, so 300 new people at once just fitted. With 450 the first
  sync was reported as failed and went on in Jellyfin; the second one completed it and the third was quiet.
- People who were never let in are forgotten 30 days after Pocket ID last sent them.

## Signing out

`POST /PocketId/backchannel-logout` is the client's "back-channel logout URL" in Pocket ID. It takes a form
with one `logout_token`, at most 16 KB, from anyone.

| Token | What ends |
|---|---|
| With `sid` | The Jellyfin sessions started from this Pocket ID session. Not a TV that was let in with Quick Connect, nor another browser |
| Without `sid` | Every session of the person, however it began. Not of a person whose account is not linked |

**It never changes the stored access.** Pocket ID sends a token without `sid` when somebody loses access, but
the same one when somebody only takes back their consent on Pocket ID's own page, or when the client is
disabled for a moment, while they are still in the group. Nothing in the token tells these apart. If the
plugin took it for a loss of access, it would disable accounts of people who still have it. For Pocket ID nothing
changed then, so the next sync that corrects it could be an hour away. So the sessions end at once, and the account is
disabled by SCIM: about five minutes later, at "Sync now", or at the hourly sync. In between the person
cannot sign in with Pocket ID, which refuses them, but **can with a Jellyfin password if theirs is allowed**.

Answers matter, because Pocket ID tries again (three times in all) only after 408, 429 and 5xx:

| Answer | When |
|---|---|
| 200 | Done. Also when the person or session is not known |
| 400 | The token is wrong or was used before |
| 503 | The keys, the stored data or Jellyfin failed. Nothing is remembered as used |

**Checks**, in `LogoutTokenReader`: algorithm, `typ`, `kid`, issuer, audience (exactly this client), `iat`, `exp`
(one minute of tolerance, at most 10 minutes of life), the logout event, no `nonce`, a usable `sub` or `sid`, `jti`,
and the signature. A `sid` that is there but not usable is an error, not a missing one: otherwise it would
end every session.

**Cost.** Everything but the signature is checked first and needs no request. The keys are kept for 10
minutes. They are fetched again for an unknown `kid`, but never twice within 5 seconds, and requests that
arrive meanwhile share one fetch. So a flood costs Pocket ID one small request every 5 seconds. One line a
minute says in the log why tokens are refused.

**Memory.** `RecentMarks` remembers used `jti`s until they expire, and which people and sessions were signed out
for 20 minutes. There is room for 10,000 of each. Only tokens with a right signature get that far. When it is
full, the sessions still end, and the answer is 503.

**A sign-in under way.** A logout can come after the ticket and before the Jellyfin session exists, or before the
first sign-in has made an account. So a sign-in that began (`StartedAt`) before the logout starts no session and
says "Please start again". One that began later is not affected, even with the same `sid`: after taking back
their consent, a person goes on in the same Pocket ID session.

**Many at once.** When about eight people or more lose access in one change, Pocket ID 3.4.0 does not send all their tokens
([measured](ASSUMPTIONS.md#g-back-channel-logout-to-localhost)). The others' sessions end at the next sync, so SCIM is the safety net, and a sign-out
without it is not certain.

**A session that comes back.** When a request names another device or app version than before, or the last activity
is more than 3 minutes old, Jellyfin writes the session down during that request and then puts it back in its memory,
also if it was ended in between. Its token then still works until Jellyfin restarts. So 1 and 5 seconds after ending
sessions, for whatever reason, the plugin looks again and ends those of them that are back. It never ends one that
began later, and the answer to Pocket ID does not wait for this.

**Not reached:** Pocket ID tells only clients that a person has signed in to. Someone who came by SCIM and only ever
used a password gets no token. Their sessions end at the next sync.

**What is under way.** Measured on Jellyfin 12.0 and 12.4 when a sync takes access away: an open web socket is closed at
once and a new one is refused; a converted film stops at the next segment, and its encoder within about 20 seconds; a Quick Connect
code that is waiting can no longer be confirmed. Direct play is not covered by this: Jellyfin serves the file itself without asking
the plugin, and ending a session does not stop it.

**A TV that is being let in.** Jellyfin starts a Quick Connect session when it is confirmed, not when the TV asks for it. So it
ends with the others, and the TV gets a token that does not work.

## Passwords

`PUT /PocketId/admin/passwords` with `{"mode": "RefuseSelected", "selected": ["<Jellyfin user ID>"]}`. Leave
`selected` out to keep the list. The answer has the setting and `pending`, the accounts that could not be
changed yet.

| `mode` | Who can use a password |
|---|---|
| `Allow` | Everyone. The default |
| `RefuseSelected` | Everyone but those selected |
| `RefuseEveryone` | The recovery administrator only. Accounts made later are refused too |

A refused account gets the authentication provider `RefusingAuthenticationProvider`. Every way to use a
password in Jellyfin asks the account's provider: the web client, apps, and the older
`/Users/{id}/Authenticate`. The answer is 403. Quick Connect and signing in with Pocket ID do not ask it. The setting
ends no session.

- **403 and not 401.** Jellyfin counts a 401 as a wrong password and disables the account after too many. An old
  app that keeps sending a saved password would lock its owner out. A 403 is not counted. Allowed accounts
  keep Jellyfin's protection as it is. The price: a 403 shows that the account exists, as Jellyfin's own
  answer for disabled accounts does.
- **Undoing.** `PasswordState.Refused` holds each account's provider, and whether it had no password. It is saved in the
  same write as the setting, before any account is changed. Then one account after the other is changed. What
  failed or was cut off is done at the start of the plugin, at every sync, after a change of a user, and before any
  password is checked. If it still fails then, `UserEditFilter` answers 403 itself.
- **No password.** Jellyfin accepts an empty password for an account that has none. An account that had none before
  gets that back exactly. Any other account without one, such as one made while passwords were refused, gets a
  random password when they are allowed again.
- **Changing a password** while it is refused: an administrator, or the PIN of "Forgot password", stores a new one, which
  works once passwords are allowed. The person cannot, because Jellyfin checks the old one first. Removing the
  password is refused with 400.
- **The provider must stay** in its namespace and keep its name: Jellyfin stores its full name with each account.

### The recovery administrator

Passwords can be refused only when one is chosen, is an enabled administrator, is not linked, has a password and uses
Jellyfin's own provider. While they are refused:

| What happens | Result |
|---|---|
| Another one is chosen | The new one's password is allowed before the old one's is refused |
| Someone demotes, disables or deletes them, or changes their provider, through Jellyfin's API | 409 `recovery_admin_needed`, nothing changes |
| Someone removes their password | Jellyfin refuses that for every administrator (400) |
| Someone links them | Refused, in every mode |
| Jellyfin locks them after too many wrong passwords, or something changes them around the API | Not prevented. `GET warnings` says so |

Jellyfin has no limit on wrong passwords unless one is set for the user. **Set none for the recovery
administrator**, or anyone who knows the name can lock them out.

### Without the plugin

This is what happens when the plugin is removed or disabled while passwords are refused. The rounds `Disabled`, `Stopped`
and `AfterStop` show it.

- The recovery administrator, and everyone whose password was not refused, signs in as always.
- Refused accounts stay closed. Jellyfin does not find their provider and answers 401. **It now counts these as wrong passwords**, so an
  account with a limit is disabled after that many.
- Setting a new password for such an account **reports success and does nothing**.
- To open one, choose "Default" as authentication provider on the user's page. The old password then works again. For an account
  made by the plugin nobody knows it: set a new one, after choosing the provider. An account that never had
  a password then accepts an empty one, so set one there too.
- When the plugin is back, the setting holds again, also for accounts opened by hand meanwhile.

So before uninstalling: set the mode to `Allow` and see that `pending` is empty.

If only the plugin's data is lost, refused accounts stay refused and are listed as `passwordRefusedOutsideSetting`. Saving the
setting gives them Jellyfin's provider. While the data is damaged, the plugin does not know the mode: accounts
that were refused stay so, and one made by hand in that time is open until the data is repaired.

## Facts to build on

Each is shown in [Assumptions](ASSUMPTIONS.md).

- Register services, including the authentication provider, in an `IPluginServiceRegistrator`.
- Put `[AllowAnonymous]` or an authorization policy on every action. Without either, it is public.
- `[AllowAnonymous]` on a controller overrides `[Authorize]` on its actions. Put it on actions.
  `ControllerRulesTests` fails if an action has neither.
- Expect logout tokens with and without `sid` for the same event, in any order.
- Jellyfin's web client has a text for 403 ("not authorized, contact the administrator") and another for 401 ("invalid
  username or password"). Read in its files, not looked at in a browser.

## Packaging

`python3 scripts/lab.py build` writes `artifacts/pocketid_<version>.zip`, with an MD5 file because
Jellyfin's plugin catalogue uses MD5. The zip has the DLLs listed in `meta.json`, `meta.json`, the
licence and the third-party notices. Building the same commit again with the same .NET SDK gives the same zip,
if the clone has the same `origin` address, because the compiler puts that into the debugging information.

- Jellyfin supplies its own DLLs and ASP.NET Core. They are not copied: the project reference
  excludes them, and a lab test compares the package with the server folders.
- If the build produces a DLL that `meta.json` does not list, packaging stops. When adding a
  dependency, update `meta.json` and `THIRD-PARTY-NOTICES.md`.
- Jellyfin loads every DLL in the package at start and disables the plugin if one fails.
- Jellyfin writes the plugin's state into the installed `meta.json`. Replace the whole folder when
  updating by hand.
- The version is in `meta.json` and nowhere else. Packaging stops if the newest entry of `CHANGELOG.md` or the compiled plugin has another
  one, and puts that entry into the `meta.json` of the zip.
- `scripts/release.py` makes the repository file that Jellyfin's catalogue reads. See [Making a release](RELEASING.md).
- The zip is a plugin folder: catalogue and by-hand installs unpack the same file. See [Installing and updating](INSTALL.md).
- The plugin ID in `Plugin.cs` and `meta.json` must never change.

## Licences

The source is MIT. The compiled plugin links to Jellyfin's GPL-3.0-only packages, so the package is
distributed under the GNU GPL version 3. The libraries in it are Apache-2.0 and MIT; see
[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md). The complete texts are in `licenses/`, unchanged, and in the zip.

Packaging compares the DLLs with the table in that file. A new library, or a new version of one, stops the build until somebody has looked
at its licence and notices and has updated the table.
