# Uninstalling

**Allow passwords before you remove the plugin.** Otherwise the accounts whose passwords are refused stay
closed.

1. **Allow passwords.** Dashboard, **Pocket ID**, **Passwords**, choose **Everybody** and save.
2. **Check that nothing is left.** On the **Overview** tab, under **Needs your attention**, there must be no message that the passwords
   setting has not reached an account yet. If there is one, load the page again after a minute.
3. **Give people a password.** Accounts that the plugin created have a random password that nobody knows. Under
   Dashboard, **Users**, set a new one for everybody who should go on using Jellyfin.
4. **Remove the button** from the login page: on the **Connection** tab, click **Remove the button**.
   The rest of your text stays. If you changed the button by hand, remove it under Dashboard, **Branding**.
5. **Stop syncing.** In Pocket ID, open the client's **SCIM** tab and click **Disable provisioning**. Then, on
   the plugin's **Sync** tab, click **Revoke the token**.
6. **Remove the plugin** under Dashboard, **Plugins**, and restart Jellyfin. If you installed it from the catalogue, you can also remove
   its address under **Manage Repositories**.
7. **Delete what is left**, if you do not want to come back: the folder `pocketid` in Jellyfin's data folder,
   which holds the client secret, and the client in Pocket ID.

Afterwards:

- All accounts stay, with everything in them. Accounts that were disabled stay disabled.
- Whoever is signed in stays signed in.
- Pictures that came from Pocket ID stay. They are in Jellyfin's folder `config/users`, with names that begin with
  `pocketid-`. Delete one on the person's profile page in Jellyfin, not in the folder.
- **Pocket ID no longer has a say.** Somebody who leaves the group keeps their Jellyfin account. From now on,
  disable accounts by hand.

If you only want a break, you can disable the plugin instead of removing it. The same steps apply. When it is
back with its data, the links and the passwords setting hold again.

## If the plugin is already gone

If passwords were refused when the plugin was removed or disabled:

- The recovery administrator can sign in as always, and so can everybody whose password was not refused.
- For everybody else, Jellyfin does not accept any password.
- **Setting a new password looks as if it worked, but changes nothing**, as long as you have not done the first
  step below.
- Jellyfin counts each try as a wrong password. An account with a limit is disabled after that many.

The easiest way is to install the plugin again and to do the steps above. To open a single account without the
plugin, in **this order**:

1. Sign in as the recovery administrator. Open Dashboard, **Users**, and the person.
2. Set **Authentication Provider** to **Default** and save.
3. **Then** set a new password on the **Password** tab. Do this for every account. An account that never had a
   password would otherwise let anybody in without one.
4. If the account was disabled, enable it.
