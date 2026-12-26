# Changelog

What changed in each version, for people who run the plugin. The newest version comes first.

## 1.0.0 - not released yet

The first version. It makes Pocket ID the place where you manage who can use Jellyfin.

**What it does**

- **Sign in with Pocket ID.** People use their passkey instead of a Jellyfin password. TVs and apps use Quick Connect.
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
- **A simpler web login when passwords are refused globally.** Compatible Jellyfin Web clients hide the standard fields when the Pocket ID button is installed. **Admin Login** reveals the recovery form and Quick Connect remains available. The server enforces the password setting even when the standard form is shown.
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
- The plugin cannot add a button to Jellyfin's TV and phone apps. They need Quick Connect.
- It works with one Pocket ID and one group. Libraries and administrator rights are not taken from Pocket ID.
