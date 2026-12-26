<p align="center">
  <img src="docs/assets/banner.svg" width="100%" alt="Pocket ID for Jellyfin. One group. Everyone's in. Illustration of people gathering in a brightly lit doorway.">
</p>

**Pocket ID for Jellyfin** is an unofficial, open-source plugin that lets people sign in to [Jellyfin](https://jellyfin.org/)
with a passkey through [Pocket ID](https://pocket-id.org/). One group in Pocket ID decides who can watch. It is not
affiliated with or endorsed by either project.

## Install

Copy this link:

```text
https://github.com/Aulteran/jellyfin-plugin-pocketid/releases/latest/download/repository.json
```

1. In Jellyfin, open Dashboard, **Plugins**, **Manage Repositories**, **New Repository**. Type any name, paste the link and click **Add**.
2. Go back to **Plugins**, choose **Available**, open **Pocket ID for Jellyfin (unofficial)** and click **Install**.
3. Restart Jellyfin.
4. Open **Pocket ID** in the dashboard menu.

Then follow the **[setup guide](docs/SETUP.md)**. It takes about half an hour. More ways to install are in [Installing](docs/INSTALL.md).

## What you need

- **Jellyfin 12.0 or later.** Tested with 12.0 and 12.4.
- **Pocket ID 3.4.0 or later**, with SCIM turned on. Tested with 3.4.0.
- **HTTPS addresses for both**, and each must be able to reach the other.

## What it does

- **One group is the guest list.** Add someone and they get a Jellyfin account with all libraries. Take them out and they are signed out and their account is disabled.
- **Passkeys instead of passwords.** There is a **Sign in with Pocket ID** button for the login page. The official Android and iPhone apps can [continue in the phone's browser](docs/QUICK-CONNECT.md#the-android-and-iphone-apps).
- **TVs use Quick Connect.** The TV shows a code, and you confirm it where you are [signed in](docs/QUICK-CONNECT.md).
- **Passwords are up to you.** Keep them, or refuse them for some people or for everyone but one recovery administrator.
- **Your changes stick.** Limit a child to the kids' library and it stays that way. The plugin never deletes an account.
- **One page to run it** in Jellyfin's dashboard. It shows what needs your attention.

| The login page | The plugin's page in the dashboard |
|---|---|
| <img src="docs/assets/login.jpg" alt="Jellyfin's login page with a Sign in with Pocket ID button, a Quick Connect button and a small Admin Login link"> | <img src="docs/assets/overview.jpg" alt="The Overview tab: two warnings with buttons that lead to the right settings, and the setup steps"> |

The login page looks like this when passwords are refused for everyone but the recovery administrator.

## Good to know

- **Keep a recovery administrator.** It is a local Jellyfin account that is never linked to Pocket ID and can always use a password. It is your [way back in](docs/RECOVERY.md).
- **Somebody who leaves** is usually signed out within seconds. Their account is disabled at the next sync, about five minutes later. Until then an allowed password still works.
- **Jellyfin administrators** who lose access are signed out but not disabled. The plugin warns you.
- **Updates are automatic.** Jellyfin installs new versions by itself and uses them after the next restart. [You can stop that](docs/INSTALL.md#update-it).
- **A film playing directly from the file** does not stop when somebody loses access.
- **If about eight or more people** lose access at once, click **Sync now** in Pocket ID.

Read [all the known limits](docs/SETUP.md#what-to-expect) before you rely on it. The plugin has [not been tried](docs/TESTING.md#what-has-been-tested) on an iPad, with iCloud Private Relay or on a real TV.

## FAQ

**What about the accounts I already have?**
[Link them](docs/SETUP.md#5-link-the-accounts-that-people-already-have) before you turn on syncing. They keep everything in them.

**What happens to watch history if I remove someone?**
It stays with their disabled account. Add them again and they get the same account back.

**What if Pocket ID is down?**
Whoever is signed in stays signed in. New sign-ins need a Jellyfin password until it is back. See [Recovery](docs/RECOVERY.md#pocket-id-does-not-work).

**Will it work with my TV?**
If its Jellyfin app offers Quick Connect, yes. The plugin cannot add a button to TV apps.

**Can I remove it again?**
Yes, and every account stays. Allow passwords first, as the [uninstall guide](docs/UNINSTALL.md) explains.

## Guides

| Guide | What it is for |
|---|---|
| [Install and update](docs/INSTALL.md) | Getting the plugin into Jellyfin |
| [Set up](docs/SETUP.md) | Connecting Jellyfin and Pocket ID, known limits, fixing problems |
| [TVs and apps](docs/QUICK-CONNECT.md) | Quick Connect and the phone apps |
| [Recovery](docs/RECOVERY.md) | Lockouts and backups |
| [Updating Jellyfin](docs/JELLYFIN-UPDATES.md) | Trying a new Jellyfin version safely |
| [Uninstall](docs/UNINSTALL.md) | Removing the plugin without locking anyone out |
| [Testing](docs/TESTING.md) | What was tested, and how |
| [Architecture](docs/ARCHITECTURE.md) | How it works inside |
| [Changelog](CHANGELOG.md) | What changed in each version |

## Help and security

Something not working? [Open an issue](https://github.com/Aulteran/jellyfin-plugin-pocketid/issues) and say what you expected. Leave out passwords, tokens and private server addresses. Please open an issue before you write code; [the lab](docs/LAB.md) gives you throwaway servers.

**Found a security problem?** Do not open an issue. [SECURITY.md](SECURITY.md) says how to report it privately.

## Licence

The source code is [MIT licensed](LICENSE). The compiled plugin is covered by the [GNU GPL version 3](licenses/GPL-3.0.txt), because it builds on Jellyfin's packages. See the [third-party notices](THIRD-PARTY-NOTICES.md).
