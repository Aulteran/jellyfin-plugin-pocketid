# Installing and updating

The plugin needs **Jellyfin 12.0 or later**. An older one does not load it.

**About the version number.** In 12.0.1, the first two numbers are the oldest Jellyfin that the plugin is made for, and
the last is the plugin's own release. The 12.0 versions also work on Jellyfin 12.4.

## Install it by link

1. Copy this address:

   ```text
   https://github.com/Aulteran/jellyfin-plugin-pocketid/releases/latest/download/repository.json
   ```

2. In Jellyfin, open Dashboard, **Plugins**, **Manage Repositories**, and click **New Repository**. Enter a
   **Repository Name**, such as `Pocket ID`, and paste the address into **Repository URL**. Click **Add**.
3. Go back to **Plugins** and choose **Available** at the top. Open "Pocket ID for Jellyfin (unofficial)" and click
   **Install**. Jellyfin warns you about plugins by other people. It is right: a plugin can do everything that Jellyfin
   can. Confirm with **Install**.
4. Restart Jellyfin, for example with **Restart** on the Dashboard's first page.
5. Sign in as an administrator and open **Pocket ID** in the menu on the left. Under Dashboard, **Plugins**, the plugin is
   there and active. It does nothing until you give it its settings.

Then go on with [Setting it up](SETUP.md).

**Jellyfin then installs updates by itself.** It looks for new versions at every start and once a day, and uses them
after the next restart. To decide yourself, open Dashboard, **Scheduled Tasks**, **Update Plugins**, and remove its
triggers. That is for all plugins, not only this one.

## Install it by hand

This takes a few minutes. You need to be able to put files on the server that Jellyfin runs on.

**1. Get the zip.** Download `pocketid_12.0.1.0.zip` from the
[newest release](https://github.com/Aulteran/jellyfin-plugin-pocketid/releases/latest). The numbers are the version. If yours
has others, use them below too. The examples assume you have copied the zip to your current folder on the Jellyfin server.
To build the zip yourself instead, see [The lab](LAB.md#use-it).

**2. Find Jellyfin's plugins folder.** Open Jellyfin's Dashboard as an administrator and look for **Program Data** near the bottom of the
page. The plugins folder is `plugins` in the folder that is named there. Usually:

| Jellyfin runs | Plugins folder |
|---|---|
| in a container, from Jellyfin's own image | `/config/plugins` in the container, so `plugins` in the folder that you mounted as `/config` |
| on Debian or Ubuntu, from Jellyfin's packages | `/var/lib/jellyfin/plugins` |

In a container, the Dashboard shows the folder as the container sees it. Use the corresponding mounted folder on the host, or copy the files into the container.

**3. Stop Jellyfin.**

**4. Make a folder `PocketId_12.0.1.0`** in the plugins folder, and unpack the zip **into that folder**. For example, with
the zip in your current folder and Jellyfin's packages on Debian:

```sh
sudo mkdir -p /var/lib/jellyfin/plugins/PocketId_12.0.1.0
sudo unzip pocketid_12.0.1.0.zip -d /var/lib/jellyfin/plugins/PocketId_12.0.1.0
```

Afterwards it must look like this, with `meta.json` directly in the folder and not one folder deeper:

```text
plugins/
  PocketId_12.0.1.0/
    Jellyfin.Plugin.PocketId.dll
    meta.json
    logo.png
    LICENSE
    ... more .dll files, and the folder "licenses"
```

Copy all of it. The plugin does not work without the other `.dll` files.

**5. Give the folder to Jellyfin.** The folder and everything in it must belong to the user that Jellyfin runs as, because
Jellyfin also writes in it. On Debian:

```sh
sudo chown -R jellyfin:jellyfin /var/lib/jellyfin/plugins/PocketId_12.0.1.0
```

For a container, use the user and group that it runs as. The other files in the folder that you mounted as `/config` show
you which: `ls -ln`.

**6. Start Jellyfin.**

**7. Check it.** Sign in as an administrator, open the Dashboard and then **Plugins**. "Pocket ID for Jellyfin (unofficial)" must be
there and be active, with the version from the zip. In the menu on the left there is now **Pocket ID**. Open it to see **Overview**, **Connection**, **People**, **Sync** and **Passwords**. Overview shows warnings and links to the relevant tab. Nothing else has changed yet:
the plugin does nothing until you give it its settings.

Jellyfin's pages may show you a list that is up to a minute old, also when you load the page again. If something is missing, wait a
minute, and then load the page twice.

Go on with [Setting it up](SETUP.md).

### If it does not work

| What you see under **Plugins** | Reason |
|---|---|
| The plugin is not in the list | It is in the wrong folder, or one of the `.dll` files is missing |
| **Malfunctioned** | Jellyfin cannot read one of the files. They belong to another user: see step 5 |
| **Active**, but after a few minutes there is still no **Pocket ID** in the menu | This Jellyfin is older than 12.0 |

**Then start again with an empty folder:** stop Jellyfin, delete the folder `PocketId_12.0.1.0`, and repeat steps 4 to 6. It is not enough
to add or repair one file, because Jellyfin remembers in that folder that the plugin failed. If it still does not work, search Jellyfin's log
(Dashboard, **Logs**) for `Pocket`.

## Update it

Your settings, the links and who may use a password are **not** in the plugin's folder. They stay when you replace it.

**Before every update, [back up](RECOVERY.md#back-up)** Jellyfin and the folder `pocketid`. A newer version may change the format of
its data, and an older one cannot read that. Then read the [changelog](../CHANGELOG.md).

**By hand:**

1. Stop Jellyfin.
2. In the plugins folder, **move the old folder out**, to a place outside the plugins folder. Its name
   is `PocketId_` and the old version. If you installed it by link, it is `Pocket ID for Jellyfin (unofficial)_` and the
   version. Never unpack a new version over an old one.
3. Download the new zip and install it by hand, from step 4 of [Install it by hand](#install-it-by-hand).
4. Check the version under Dashboard, **Plugins**, and look at **Needs your attention** on the plugin's **Overview** tab. Sign in with Pocket ID
   once, and click **Sync now** on the client's **SCIM** tab in Pocket ID.

If the old folder is still there, Jellyfin uses the higher version and deletes the older folder.

**If you installed it by link:** Jellyfin does it by itself, as above. To do it at once, open the plugin under Dashboard, **Plugins**. Under
**Revision History**, open the new version and click **Install** below its text. Then restart Jellyfin. This also works if you installed the
old version by hand.

**To go back to an older version:** stop Jellyfin, take the new folder out and put the old one in. If the plugin's page then says that the data was
written by a newer version, also put back the folder `pocketid` from your backup.

## Update Jellyfin

Do not update your Jellyfin only because there is a new version. The plugin is tested with the versions in the
[changelog](../CHANGELOG.md), and its page warns you when yours is newer. [Updating Jellyfin](JELLYFIN-UPDATES.md) says how to try a
new version first.
