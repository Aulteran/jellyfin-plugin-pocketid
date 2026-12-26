# Updating Jellyfin

What to do when there is a new version of Jellyfin. You do not need to know the plugin's code for this, except where a step says so.

**Never update your main server first.** The plugin uses parts of Jellyfin that Jellyfin may change without notice. Try the new version on
a test server, and go on only when everything works there.

Two people may be involved, or one in two roles: the **owner** of the server decides, and whoever does the **work** follows these steps. Work with a copy
of the owner's data, and update the main server, only after the owner has said yes.

| Step | Where | Time |
|---|---|---|
| 1. [Decide whether you need it](#1-decide-whether-you-need-it) | | Minutes |
| 2. [Set up a test server like yours](#2-set-up-a-test-server-like-yours) | Test server | An hour, once |
| 3. [Test the plugin with the new version](#3-test-the-plugin-with-the-new-version) | [The lab](LAB.md) | Half an hour |
| 4. [Update the test server and check it](#4-update-the-test-server-and-check-it) | Test server | Half an hour, then a few days of use |
| 5. [If something breaks](#5-if-something-breaks) | | |
| 6. [Update the main server](#6-update-the-main-server) | Main server | Half an hour |
| 7. [Write down what happened](#7-write-down-what-happened) | | Minutes |

## 1. Decide whether you need it

Read the notes of the new version, and of every version between yours and the new one: <https://github.com/jellyfin/jellyfin/releases> and
<https://jellyfin.org/posts/>. Write down everything about users, signing in, passwords, sessions, plugins, the database and playback.

- **It fixes a security problem that affects you:** start with step 2 today. Until you are done, look in the notes for something that helps
  meanwhile, such as making Jellyfin reachable only from home. Do not skip steps.
- **It has something that you want:** start when you have time.
- **Neither:** wait. A version that has been out for a few weeks has fewer surprises.

Also look whether the [changelog](../CHANGELOG.md) of the plugin names the new version already. Then somebody has done step 3 for you.

## 2. Set up a test server like yours

Use another computer or another container, with its own folders. It must never write to the folders of the main server.

1. **Write down what the main server has:** Jellyfin's version (Dashboard, **Server version**) and every plugin under Dashboard, **Plugins**,
   **Installed**, with its version.
2. **Install the same version of Jellyfin and the same plugins** on the test server. Not the new version yet.
3. **Give it data.** Either a few films and people that you make up. Or a copy of the main server's data, which finds more, but **only if the owner
   agrees**: it has everybody's names, what they watched, and secrets. Make the copy as in [Back up](#back-up), and treat it like the original.

If you use a copy, change this **before** anybody uses the test server:

- **Keep it to yourself.** Do not make it reachable from the internet. It still needs **its own HTTPS address**, such as `https://jellyfin-test.example.com`, that you and
  Pocket ID can reach at home. See [Before you begin](SETUP.md#before-you-begin).
- **Give media read-only.** Then the test server cannot delete or rename anything.
- **Think of the other plugins.** One that sends messages, or tells another service what somebody watched, does so from the copy too. Disable those.
- **Make its own client in Pocket ID.** The copy has the main server's client, addresses and secrets. Follow
  [Setting it up](SETUP.md), steps 2 to 4 and 6, for a second client, such as `Jellyfin test`, with the same group. Enter the test server's own
  address, the new client's ID and secret, and make a **new SCIM token** on the test server. The people stay linked, because Pocket ID's address is the same.
- **Correct the button on the login page.** It still leads to the **main** server, so you would test the wrong one without noticing. On the plugin's **Connection** tab, under **Button on the login page**,
  click **Correct the address**. After signing in, look at the address in the browser: it must be the test server's.

In Pocket ID, add a person only for testing to the group. In the checks below you take access away from this person. The main server hears of it too,
and it must not be somebody who is watching a film there.

**Check that everything in step 4 works before you update.** Otherwise you cannot tell what the update broke.

## 3. Test the plugin with the new version

This runs all automated tests with the new Jellyfin, in [the lab](LAB.md). If you do not work on the plugin yourself, wait until the changelog names the new version,
or ask in the repository's issues.

In the examples, 12.0 is the oldest version that the plugin supports, and 12.4 the new one. Use your own numbers.

### Add the new version to the lab

1. Download the new Jellyfin for your system from the same place as the others (see [Set it up](LAB.md#set-it-up)) into `$POCKETID_LAB/downloads`. Then:

   ```sh
   cd "$POCKETID_LAB"
   mkdir -p jellyfin-12.4
   tar -xJf downloads/jellyfin_12.4-arm64.tar.xz -C jellyfin-12.4     # jellyfin-12.4/jellyfin/jellyfin
   shasum -a 256 downloads/jellyfin_12.4-arm64.tar.xz
   ```

2. Look for a published checksum and compare it. If there is none, record yours: add the file to `DOWNLOADS` in `scripts/lab.py`, and a line to the table in
   [The lab](LAB.md#set-it-up). Then `python3 scripts/lab.py --jellyfin 12.4 check-tools` must say `ok` for it.

### Run the tests

Commit or put aside your own changes first. In the repository:

```sh
python3 scripts/lab.py --jellyfin 12.0,12.4 verify
```

This tests the plugin as it is, on the oldest and on the new version. It also installs and updates the plugin on both, and updates Jellyfin from the first to the
second with the same data and back. It must end with `VERIFIED`. The last part alone is:

```sh
python3 scripts/lab.py --jellyfin 12.0,12.4 update-test
```

### Build it against the new version

The plugin is compiled against the packages of the **oldest** Jellyfin that it supports. Compiling it against the new ones, only to see what happens, shows early
what Jellyfin has changed. Do this **in a copy**, and do not give this build to anybody:

1. Copy the repository with `git clone . ../pocketid-new-jellyfin`, and go there. Packaging needs the commit, so a copy without `.git` is not enough.
2. In `Directory.Packages.props`, change the version of `Jellyfin.Controller` and `Jellyfin.Model`, such as `[12.4.0]`.
3. In `src/Jellyfin.Plugin.PocketId/meta.json`, change `targetAbi`, such as `12.4.0.0`. Change the same number in
   `tests/Jellyfin.Plugin.PocketId.Tests/MetadataTests.cs`.
4. Run:

   ```sh
   python3 scripts/lab.py dotnet restore Jellyfin.Plugin.PocketId.slnx --force-evaluate
   python3 scripts/lab.py --jellyfin 12.4 verify
   ```

Errors and warnings of the compiler name what changed. If this fails but the tests above pass, the plugin works today and needs a change before
the oldest supported version is raised.

### Compare what the tests cannot see

For somebody who knows the code. Look at these parts of Jellyfin in the difference between the two versions, such as
<https://github.com/jellyfin/jellyfin/compare/v12.0...v12.4>:

| In Jellyfin | Used by | See |
|---|---|---|
| `UserManager.AuthenticateUser`: who may sign in | `JellyfinServer.CheckSignIn` | [Signing in](ARCHITECTURE.md#signing-in) |
| `UserManager.AuthenticateUser` without a session: what it counts and saves. `SessionManager`: the event after a wrong password | `JellyfinServer.CheckPasswordAsync` | [Linking one's own account](ARCHITECTURE.md#linking-ones-own-account) |
| `SessionManager.RevokeUserTokens`, `ReportSessionEnded` | `JellyfinServer.EndAllSessionsAsync` | [Sessions](ARCHITECTURE.md#sessions) |
| `UserManager.CreateUserAsync` | `JellyfinServer.CreateAsync` | [Accounts](ARCHITECTURE.md#accounts) |
| `UserManager.UpdateUserAsync`, `UpdatePolicyAsync`, and the tables of users and permissions | `JellyfinServer` | [Changing a Jellyfin user](ARCHITECTURE.md#changing-a-jellyfin-user) |
| The row version of a permission | `DisabledVersion` | [Assumptions](ASSUMPTIONS.md#jellyfins-row-version-of-the-disabled-setting) |
| What the web client keeps in `localStorage` | `Pages.cs` | [Signing in](ARCHITECTURE.md#signing-in) |
| How the login page shows the login disclaimer | `LoginButton.cs` | [The login button](ARCHITECTURE.md#the-login-button) |
| The class names and layout of the login page | `LoginPresentation.cs` | [The login page without passwords](ARCHITECTURE.md#the-login-page-without-passwords) |
| `InstallationManager`, `PackageInfo`, `VersionInfo`, `PluginManager` | The repository file | [Making a release](RELEASING.md#the-repository-file-by-hand) |

Then do what is [checked by hand](TESTING.md#checked-by-hand) in a browser.

### When everything passes

1. In `src/Jellyfin.Plugin.PocketId/Compatibility.cs`, raise `LastTested`, such as `new(12, 4)`. The plugin's page warns administrators whose Jellyfin is newer
   than this. So raise it only when all of the above has passed.
2. Name the new version where the tested versions are named: `CHANGELOG.md`, [Setting it up](SETUP.md), [Assumptions](ASSUMPTIONS.md) and the commands in
   [Testing](TESTING.md) and [The lab](LAB.md).
3. Leave the packages and `targetAbi` as they are (see [below](#when-to-raise-the-oldest-supported-version)).
4. [Make a release](RELEASING.md), so that the warning goes away for everybody.

## 4. Update the test server and check it

1. [Back up](#back-up) the test server.
2. If the plugin needs a new version for the new Jellyfin, [update the plugin](INSTALL.md#update-it) **first**, and see that it works. The exception is a version of the plugin that does not
   support your old Jellyfin any more, which the changelog says under "What you need". Then stop Jellyfin once, and replace both before you start it again.
3. Update Jellyfin the way you will update the main server. In a container, that means the image with exactly the new version, not `latest`.
4. The first start can take much longer than usual, because Jellyfin converts its database. **Do not interrupt it.** Follow the log, and wait until the login page is there.
5. Go through this list:

| Check | How |
|---|---|
| The plugin is active | Dashboard, **Plugins**: active, with the same version as before. In the menu there is **Pocket ID** |
| Nothing new to deal with | On the plugin's **Overview** tab, **Needs your attention** says the same as before. If it says that this Jellyfin is newer than the plugin was tested with, go back to step 3 |
| People are as they were | Linked accounts, disabled accounts, library limits, pictures, and what somebody has watched. Look at two or three people |
| Signing in | **Sign in with Pocket ID** in a private browser window, and Quick Connect on a TV or in an app |
| Syncing | In Pocket ID, **Sync now** on the client's **SCIM** tab reports no error. Add a new person to the group and sync: they get an account |
| Signing out in Pocket ID | Sign out there. Only this browser is signed out of Jellyfin |
| Losing access | Take the test person out of the group. They are signed out everywhere, and after **Sync now** the account is disabled. Put them back and sync: it is the same account again |
| Passwords | The recovery administrator can sign in with the password. Somebody whose password is refused cannot |
| Playback | Play a film as it is, and one that has to be converted: choose a low quality in the player |
| Library scan | Dashboard, **Scan All Libraries**. It ends, and the number of films is the same |
| **Every other plugin** | It is active, and does what it is for. The plugin list from step 2 is your checklist |
| The log | Dashboard, **Logs**. Look for `[FTL]`, which must not be there, and for `[ERR]`. An error for a wrong or refused password is normal, and so is one for something that was already there before the update |

6. Use the test server for a few days, if there is no hurry.

## 5. If something breaks

**Do not update the main server.** It keeps working as it is.

- **This plugin breaks:** fix the plugin first, with a test that failed before. [Release it](RELEASING.md), and begin again with step 3. If you do not
  work on the plugin yourself, open an issue in the repository. If it is about security, see [SECURITY.md](../SECURITY.md) instead. Say which versions, what you did
  and what happened, and look through a log before you attach it.
- **Another plugin breaks:** look whether it has a new version. If not, the owner decides: wait, or do without it.
- **Jellyfin itself breaks:** wait for the next version.

If the new Jellyfin fixes a serious security problem and the plugin does not work with it, the owner decides between two ways: keep the old Jellyfin reachable only from home
until the plugin is fixed, or [remove the plugin](UNINSTALL.md) for the time being and update. Never remove it without the steps there: accounts whose password is refused would stay closed.

## 6. Update the main server

1. **Tell the owner** what you tested, what you found and how long it will take. **Go on only after a yes.** Choose a time when nobody is watching.
2. **[Back up](#back-up)**, and check that the copy is there and has the size that you expect.
3. If the plugin needs a new version, update it in the same order as on the test server: first, and check that people can sign in, or together with Jellyfin if it does not support the old one.
4. Update Jellyfin to **exactly the version that you tested**.
5. Do the short list: the plugin is active; sign in with Pocket ID; the recovery administrator can sign in with the password; **Sync now** reports no error; a film plays; the other
   plugins are active; no `[FTL]` in the log.
6. If something is wrong that you cannot explain within a few minutes, [go back](#go-back). You can look for the reason on the test server.
7. Keep the backup until everything has worked for a few weeks.

## 7. Write down what happened

Wherever you keep notes about your server, write: the date, the old and the new version of Jellyfin, the versions of the plugins, what you checked, what went wrong, and
where the backup is. Next time this is your step 1.

If you tested the plugin for others too, add a line to the [record](#record) below, without anything about your own server.

## Back up

Going back is only possible with a copy from **before** the update.

1. **Stop Jellyfin.** A copy of a database that is being used can be damaged.
2. **Copy everything that belongs to Jellyfin**, not only the database: the data folder (**Program Data** on the Dashboard) and the configuration folder. In a container from Jellyfin's own
   image, both are in what you mounted as `/config`. From Jellyfin's packages on Debian, they are `/var/lib/jellyfin` and `/etc/jellyfin`. This includes the folder `plugins` and the plugin's own
   folder `pocketid`. You do not need the cache or your films.
3. Keep owners and permissions, for example with `cp -a` on Linux.
4. The copy has secrets in plain text. Keep it as safe as a password.
5. Start Jellyfin again.

Jellyfin's own backup (Dashboard, **Backups**) is not enough here: it leaves out the plugin's data. See [Recovery](RECOVERY.md#back-up).

## Go back

**Do not install only the old Jellyfin.** The new one has converted the database, and nobody promises that the old one can use it. It may even seem to work: in our
[rehearsal](#record) 12.0 started with a database that 12.4 had converted, and we found nothing wrong. That does not show that nothing is.

1. Stop Jellyfin.
2. **Move the folders of the new version away**, and do not copy the backup over them: files that only the new version made would stay. Do not delete them yet, because they help to find the reason.
3. Copy the backup to **exactly the same places**, with owners and permissions. The database holds full paths.
4. Install exactly the old version of Jellyfin, and start it.
5. In Pocket ID, click **Sync now** on the client's **SCIM** tab **at once**. The backup does not know who has lost access since then: until the sync, those people have their old account back.
6. Go through the short list in step 6.

What people watched or changed after the backup is lost.

## When to raise the oldest supported version

`targetAbi` in `meta.json` is the oldest Jellyfin that loads the plugin. The packages in `Directory.Packages.props` must be of the same version. Both stay at **12.0.0** as long as one build works on all versions
from there on, which `verify` shows. A new Jellyfin alone is no reason to raise them: people with an older one would get no further versions of the plugin.

Raise them when the plugin needs something that only a newer Jellyfin has, or when Jellyfin changed something so that one build cannot work on both. Then change the four numbers from
[Build it against the new version](#build-it-against-the-new-version) in the repository itself and commit the new `packages.lock.json` files. Start a new line of the plugin's version, such as from 12.0.5 to 12.4.1, and say in the changelog which Jellyfin it needs
now. The repository file keeps the older versions, so people with an older Jellyfin still get the last one that fits.

## Record

Rehearsals of these steps, newest first.

### Jellyfin 12.0 to 12.4, on 2026-12-25

In the lab, on macOS with Apple silicon, with Pocket ID 3.4.0 and a build of the plugin from before its first release, then numbered 1.0.0. The first release is
numbered 12.0.1.

| What | Result |
|---|---|
| Update with the same data | Jellyfin 12.4 converted the database at its first start and was ready after 6 to 8 seconds. This was a tiny library; a real one takes longer |
| Compared before and after | 11 users with all their settings, among them a library limit made by hand, a picture set by hand, one account closed by the plugin and one closed by hand; a film watched, one half watched and one favourite; 4 links; the plugin's settings; passwords refused for one person; the login button. **All the same** |
| Sessions | A browser and a TV that were signed in before the update still were |
| Then used on 12.4 | Signing in with Pocket ID, SCIM with the token from before, signing out of one browser and everywhere, all password settings, playing a film as it is and converted, and a library scan. **All worked** |
| Log | No fatal error. The only errors were refused passwords, as intended |
| Going back | The backup in the same place with 12.0: everything as before the update. Somebody who had got access back since the backup was closed again until **Sync now** |
| Going back without the backup | 12.0 started on the converted data, and everything that we compared was the same. Signing in with Pocket ID was not tried. Do not rely on it |
| A second Pocket ID client for the same data (step 2) | Everybody stayed linked. Signing in and SCIM worked |
| Built against the packages of 12.4.0 | No errors or warnings, all unit tests and all lab tests on 12.4 passed, after the four changes in step 3. Nobody gets this build |

`update-test` did these steps, and nobody clicked through them on a server.

What the rehearsal changed in these steps: the note that a copy without `.git` cannot be packaged, the warning about going back without a backup, and that a plugin which failed once must be
unpacked again into an empty folder (in [Installing](INSTALL.md#if-it-does-not-work)).

**Not rehearsed:** a large library, Linux and containers, other plugins (the lab has only those that come with Jellyfin), a real TV, and a main server.

`lab.py --jellyfin 12.0,12.4 update-test` repeats the update, the comparison and going back. `verify` includes it.
