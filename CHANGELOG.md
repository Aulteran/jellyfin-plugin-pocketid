# Changelog

What changed in each version, for people who run the plugin. The newest version comes first.

## 1.0.0 - not released yet

The first version. It makes Pocket ID the place where you manage who can use Jellyfin.

**What it does**

- **Sign in with Pocket ID.** People use their passkey instead of a Jellyfin password. TVs and native apps use Quick Connect.
- **Passkeys for the Android and iPhone apps.** The official Android app and iPhone and iPad app cannot use passkeys
  themselves, so they offer to continue in the phone's browser. You sign in there, approve, and go back to the app: no
  code to copy. Users have confirmed it on real Android phones and on a real iPhone. An iPad is not tested.
- **One group decides who is in.** Whoever is in your Pocket ID group gets a Jellyfin account. Whoever leaves it is
  signed out, and their account is disabled. The plugin never deletes an account, so somebody who comes back finds
  everything as it was.
- **Your own limits stay.** A new account can see all libraries. What you change by hand in Jellyfin is kept.
- **Accounts that exist already** are never taken over because of a name. You link them.
- **Linking your own account takes your Jellyfin password**, so that somebody with a stolen session cannot take the account. Whoever has no
  password that works is linked by an administrator.
- **Removing a link signs the person out everywhere**, also on TVs. The account itself stays as it is.
- **Passwords as you like.** Leave them on, refuse them for some people, or refuse them for everybody but one recovery
  administrator, who can always get in.
- **A simpler login page when passwords are refused for everyone.** With the Pocket ID login button added, it is one
  column: **Sign in with Pocket ID**, Quick Connect and a small **Admin Login** link. Admin Login opens the password form
  in a window, with Forgot Password below it. A click outside or **Back to sign in** closes it. Browsers without CSS
  `:has()` and nesting get Jellyfin's normal form. The server enforces the password setting whatever the page shows.
- **Profile pictures** are copied from Pocket ID after a sign-in. One that somebody set in Jellyfin stays.
- **A page in the dashboard** in five tabs: an overview with the setup steps, the state and everything that needs your
  attention, then connection, people, sync and passwords. It works on a phone and with the keyboard alone.

**What you need**

- Jellyfin 12.0 or later. Tested with 12.0 and 12.4.
- Pocket ID 3.4.0 or later, with SCIM turned on.
- HTTPS addresses for both.

**Known limits**

- The automated lab runs on macOS with Apple silicon. An earlier build was piloted on Windows with Jellyfin 12.4; desktop Firefox and Android Chrome sign-in and playback passed alongside other plugins. The newer settings page was checked in Chromium in the lab. Safari and real TVs remain untested.
- If about eight people or more lose access in one change, Pocket ID 3.4.0 does not tell Jellyfin about all of them at
  once. The others are signed out at the next sync, or when you click **Sync now** in Pocket ID.
- Somebody who has just lost access can still use their Jellyfin password, if it is allowed, until the next sync. That is
  about five minutes after your change, or at once with **Sync now**.
- A linked Jellyfin administrator who loses access is signed out but not disabled, and the plugin's page warns you.
- A film that is already open in direct play does not stop when somebody loses access.
- API keys belong to the server and not to a person. When an administrator leaves, delete the keys that they may know.
- The plugin cannot add a button to Jellyfin's TV and native apps. They need Quick Connect. Only apps that show
  Jellyfin's web pages, such as the official Android and iPhone apps, have the login button. Swiftfin does not.
- Approving a sign-in for an app that somebody else started signs that person in to your account. Behind a reverse proxy,
  set Jellyfin's known proxies, or the check that compares the two networks cannot work.
- After a sign-in through the phone's browser, Jellyfin's device list shows the session as "Jellyfin Web", separate from
  the app's own entry.
- It works with one Pocket ID and one group. Libraries and administrator rights are not taken from Pocket ID.
