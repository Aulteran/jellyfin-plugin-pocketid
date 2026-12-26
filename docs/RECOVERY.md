# Recovery

What to do when something is broken. For the normal way, see [Setting it up](SETUP.md).

## Pocket ID does not work

Whoever is signed in to Jellyfin stays signed in. Nobody's account is changed: when Pocket ID is silent, the
plugin does nothing.

New sign-ins need a password:

- The **recovery administrator** can always use one. If the login page shows no password fields, choose **Admin Login**
  first.
- Everybody else can if passwords are allowed. Accounts that the plugin created have a random password that
  nobody knows. As the recovery administrator, set one for whoever needs it: Dashboard, **Users**, the person,
  **Password**.
- If you turned passwords off, turn them on again first: Dashboard, **Pocket ID**, **Passwords**,
  **Everybody**. A password that you set while it is refused works only after that.

When Pocket ID is back, turn passwords off again if you like, and click **Sync now** on the client's **SCIM**
tab.

## You are locked out

Try these in order:

1. **Sign in as the recovery administrator**, with its password. If there are no password fields, choose **Admin Login**
   first.
2. **Sign in with Pocket ID as a Jellyfin administrator**, if you linked one.
3. **Use a device that is still signed in** as an administrator.
4. **You forgot the recovery password:** on Jellyfin's login page choose **Forgot Password**, which may be below the
   window that **Admin Login** opens, and type the recovery administrator's name. Jellyfin writes a PIN into a file on the server and shows the file's name.
   Enter the PIN within 30 minutes. It is then the new password, so change it at once. This is a function of
   Jellyfin and works only from your home network.
5. **The recovery administrator is disabled**, for example after too many wrong passwords: another administrator
   has to enable it. That is why a second way in, 2 or 3, is worth having.

Removing the plugin does **not** open accounts whose passwords are refused. See
[Uninstalling](UNINSTALL.md#if-the-plugin-is-already-gone).

If the plugin's page says that the recovery administrator cannot sign in with a password any more, do something
about it at once. It also says when a limit on failed logins, an access schedule or switched-off remote access could keep this
account out on the day you need it. The plugin lets you keep these settings, so decide while everything works.

## Somebody cannot sign in

| They see | Meaning |
|---|---|
| "An administrator has to help" | The username is taken by an account that is not linked. See **People waiting for you** on the plugin's **People** tab |
| The same, when they link their own account | The account has no Jellyfin password that can be used. Link it yourself, on the plugin's **People** tab |
| "Account disabled" | Somebody disabled the account in Jellyfin, or Jellyfin did after too many wrong passwords. The plugin does not undo that. Enable it on the user's page |
| "No access" | They are not in the group in Pocket ID |

## An administrator has left, or somebody had access who should not

Disabling the account and signing it out is not enough. Under Dashboard, **API Keys**, delete every key that this person
made or may have seen. A key belongs to the server and not to a person, so it keeps working until somebody deletes it.
Also look for accounts, administrators and plugins that you do not know.

## Back up

Jellyfin's own backup (Dashboard, **Backups**) **does not contain the plugin's data**. Back up both:

1. Jellyfin, as you always do.
2. The folder `pocketid` in Jellyfin's data folder, for example `/config/data/pocketid` in a container or
   `/var/lib/jellyfin/data/pocketid` on Debian. It says who is linked to which account and whose password is
   refused.

This folder has the **client secret in plain text**. Keep the copy as safe as a password. Stop Jellyfin while
you copy it.

## The plugin's data is damaged

The plugin's page then says that the stored data is damaged. Signing in with Pocket ID and syncing are off, and
the plugin changes nothing until you repair it. It never starts again with empty data by itself, because
everybody would then be a stranger. Sign in as the recovery administrator.

**Repair it with the last copy:**

1. Stop Jellyfin.
2. In the folder `pocketid`, rename `state.json` to `state.json.damaged`.
3. Copy `state.json.bak` to `state.json`. This is the state before the last change. Or use the copy from your
   backup.
4. Make sure that the file belongs to the user that Jellyfin runs as.
5. Start Jellyfin and open the plugin's page.
6. In Pocket ID, click **Sync now** on the client's **SCIM** tab. The copy is a little old: somebody who just
   left the group may have access again, and somebody who just came back may be disabled. The sync corrects
   both.

**If there is no good copy**, start again: stop Jellyfin, move `state.json` and `state.json.bak` out of the
folder, start Jellyfin, and follow [Setting it up](SETUP.md) from step 3. All accounts are still there with
everything in them, but none is linked. In Pocket ID, make a new client secret under **Credentials**, because the
old one is lost. Then:

- Link all accounts (step 5) before you make a new SCIM token and enter it in Pocket ID (step 6).
- Accounts that were disabled stay disabled. Enable those of people who have access.
- If passwords were refused, they still are. Save the passwords setting once to correct that.

**"Cannot be read":** the data may be fine, but Jellyfin cannot get at it. Check that the disk with the folder
`pocketid` is there, that the folder and its files belong to the user that Jellyfin runs as, and that a link does not
lead to nothing. Then restart Jellyfin. Do not delete anything.

**"Changed, replaced or taken away while Jellyfin was running":** for example, its disk was away for a moment, or
somebody put a copy back without stopping Jellyfin. Check that the right files are in the folder `pocketid`, and
restart Jellyfin. The plugin uses what is there then. If the folder is empty at that start, the plugin starts again with
empty data.

**"Written by a newer version":** you went back to an older version of the plugin. Install the newer one again,
or use a backup from before the update.

## Going back to an old backup of Jellyfin

Restore Jellyfin, and put back the folder `pocketid` from the **same day** while Jellyfin is stopped. Then click
**Sync now** in Pocket ID at once: until then, people who have left the group since that day have their old
account back.

## Something else

Jellyfin's log says what the plugin did and what failed. It holds no passwords, tokens or secrets of the plugin.
Look at it yourself before you show it to somebody: Jellyfin and your reverse proxy write other things into
their logs.
