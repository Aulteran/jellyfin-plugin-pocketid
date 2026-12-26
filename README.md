<p align="center">
  <img src="docs/assets/banner.svg" width="100%" alt="Pocket ID for Jellyfin. One group. Everyone's in. Illustration of people gathering in a brightly lit doorway.">
</p>

<p align="center">
  <strong>Add someone to a group and they can watch. Take them out and they can't.<br>
  They sign in with a passkey, so there's no Jellyfin password to hand out.</strong>
</p>

> [!IMPORTANT]
> **Version 1 is not released yet.** It has been tested in a lab with Jellyfin 12.0 and 12.4 and Pocket ID 3.4.0. An earlier build was also piloted on Windows. A public release is still pending.
>
> Until then, you can build the zip yourself and [install it by hand](docs/INSTALL.md). Use a test server first.

<p align="center">
  <a href="#get-started">Get started</a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#what-you-get">Features</a> ·
  <a href="#what-happens-when">What happens when</a> ·
  <a href="#good-to-know">Good to know</a> ·
  <a href="#faq">FAQ</a>
</p>

**Pocket ID for Jellyfin** is an unofficial, open-source plugin that connects two things you host yourself: [Jellyfin](https://jellyfin.org/), your media server, and [Pocket ID](https://pocket-id.org/), a sign-in service that uses passkeys. It is not affiliated with or endorsed by either project.

## Get started

| You'll need | |
|---|---|
| **Jellyfin** | 12.0 or later. Tested with 12.0 and 12.4 |
| **Pocket ID** | 3.4.0 or later, with SCIM turned on |
| **HTTPS** | For both, and each must be able to reach the other |

1. **[Install the plugin](docs/INSTALL.md)** on a test server. Before the first release, build the zip and install it by hand. Catalogue instructions are in the guide for when a release is available.
2. **[Set it up](docs/SETUP.md).** It takes about half an hour.
3. **[Connect the TVs](docs/QUICK-CONNECT.md)** with Quick Connect.

## How it works

```mermaid
flowchart TD
    you["You manage one group in Pocket ID"]
    pocket["Pocket ID"]
    plugin["Pocket ID for Jellyfin (this plugin)"]
    jellyfin["Jellyfin accounts and sessions"]
    people["Family and friends"]

    you --> pocket
    pocket -->|"Who is in, and who is out"| plugin
    people -->|"Sign in with a passkey"| pocket
    pocket -->|"Confirms who they are"| plugin
    plugin -->|"Creates, enables, disables, signs out"| jellyfin
```

Two open standards do the talking:

- **OIDC** (OpenID Connect) handles signing in. Jellyfin sends the person to Pocket ID, and Pocket ID confirms who they are. Jellyfin never sees the passkey.
- **SCIM** keeps the guest list in step. Pocket ID tells Jellyfin who has joined, left or been disabled, even if they never open Jellyfin.

Each person is linked by their permanent Pocket ID user ID, never by name or email. A rename can't break the link, and a matching username can't claim someone else's account.

## What you get

### One group is the guest list
Join the group and a Jellyfin account appears, with access to every library. Leave it and the person is signed out and their account is disabled. The plugin never deletes an account, so whoever comes back finds everything as it was.

### Passkeys in the browser, Quick Connect on the TV
One click adds a **Sign in with Pocket ID** button to the login page. The official Android app can [continue in the phone's browser](docs/QUICK-CONNECT.md#the-android-app) to use a passkey (tested in an emulator, not yet on a real phone). TVs and native apps use Jellyfin's own [Quick Connect](docs/QUICK-CONNECT.md): the screen shows a short code, and people approve it in a browser where they're already signed in. Nobody types a password with a remote.

### Passwords, until you're ready
Existing passwords keep working by default. Later, you can refuse them for the people you choose, or for everyone except your recovery administrator. Refuse them for everyone, with the login button added, and the login page becomes one column: **Sign in with Pocket ID**, Quick Connect and a small **Admin Login** link, which opens the password form in a window. You can reverse the setting at any time.

### A way back in
Your **recovery administrator** is a local Jellyfin account that is never linked to Pocket ID and can always use a password. The plugin won't refuse anyone's password until that account is ready.

### Your manual choices stick
The plugin sets library access once, when it creates an account. Limit a child to the kids' library and it stays that way. Administrator rights are managed only in Jellyfin.

### One page to run it
In Jellyfin's dashboard, open **Pocket ID**. The five tabs are **Overview**, **Connection**, **People**, **Sync** and **Passwords**. Overview summarizes warnings and links to the settings that need attention. Connection includes the connection test, and People shows linked accounts and anyone waiting for you.

### Familiar faces
Profile pictures come along from Pocket ID at sign-in. A picture set by hand in Jellyfin stays.

## What happens when...

Pocket ID syncs about five minutes after your last change, or at once when you click **Sync now**.

| When... | Jellyfin will... |
|---|---|
| You add someone to the group | Create an account with all libraries at the next sync, or when they sign in if that's sooner |
| You take them out of the group, or disable or delete them in Pocket ID | Sign them out, usually within seconds, and disable the account at the next sync |
| You put them back | Enable the same account again |
| You rename them in Pocket ID | Keep the link. Their Jellyfin name doesn't change |
| You disable their account in Jellyfin | Keep it disabled, whatever Pocket ID says |
| A new person's username is already taken by an unlinked account | Create nothing and take over nothing. They wait on the plugin's page until you decide |
| You remove someone's link on the plugin's page | Sign them out everywhere, on TVs too. The account stays |
| You delete a linked person's Jellyfin account while they're still in the group | Make them a new one at the next sync or sign-in |
| A linked Jellyfin **administrator** loses access | Sign them out, but leave the account enabled and warn you on the plugin's page |

## Good to know

- **The last few minutes.** Someone who just lost access can't sign in with Pocket ID any more. If their Jellyfin password is allowed, it works until the next sync.
- **Many people at once.** If about eight or more people lose access in one change, Pocket ID 3.4.0 doesn't tell Jellyfin about all of them right away. The rest are signed out at the next sync, so click **Sync now**.
- **A film that's already playing.** One that is open in direct play doesn't stop when someone loses access.
- **Administrators.** A linked administrator who loses access can still use a Jellyfin password, unless you refuse passwords for them or for everyone. Act on the warning.
- **Where it’s been tested.** The current lab runs on Apple silicon. An earlier build was piloted with Jellyfin 12.4 on Windows, with successful desktop Firefox and Android Chrome sign-in and playback alongside other plugins. The newer settings page has only been checked in Chromium in the lab. Safari and real TVs remain untested.

The setup guide has [the details and the other known limits](docs/SETUP.md#what-to-expect).

## Documentation

| Guide | What it's for |
|---|---|
| [Install and update](docs/INSTALL.md) | Getting the plugin into Jellyfin |
| [Set up](docs/SETUP.md) | Connecting Jellyfin and Pocket ID, known limits, fixing problems |
| [TVs and apps](docs/QUICK-CONNECT.md) | Signing in with Quick Connect |
| [Recovery](docs/RECOVERY.md) | Lockouts, backups, and Pocket ID being down |
| [Updating Jellyfin](docs/JELLYFIN-UPDATES.md) | Trying a new Jellyfin version before your main server gets it |
| [Uninstall](docs/UNINSTALL.md) | Removing the plugin without locking anyone out |
| [Architecture](docs/ARCHITECTURE.md) | How it works inside |
| [Releasing](docs/RELEASING.md) | For the maintainer |

See also the [changelog](CHANGELOG.md) and the [record of what was tested](docs/STATUS.md).

## Status and roadmap

- **Not in version 1:** SAML, other sign-in services, more than one group, library or administrator rights from groups, or changes to Jellyfin's own apps.

Want to know when it's released? Choose **Watch → Custom → Releases** at the top of this repository.

## FAQ

**What about the accounts I already have?**
You link them on the plugin's page, and they keep everything in them. Do it before you turn on syncing, or people in the group can end up with a second, empty account. Accounts of people who aren't in Pocket ID stay as they are.

**Do I need to know OIDC or SCIM?**
No. The [setup guide](docs/SETUP.md) says what to click and what to copy. You do need a running Pocket ID.

**What happens to someone's watch history if I remove them?**
It stays with their disabled account, and they get that same account back if you add them again.

**What if Pocket ID is down?**
Whoever is signed in stays signed in. New sign-ins need a Jellyfin password until it's back. Your recovery administrator always has one, and [Recovery](docs/RECOVERY.md#pocket-id-does-not-work) covers everyone else.

**Will it work with my TV?**
If its Jellyfin app offers Quick Connect, that's the way in. The plugin can't add a Pocket ID button to TV and native apps.

**Can I remove it again?**
Yes, and every account stays. Allow passwords first, as the [uninstall guide](docs/UNINSTALL.md) explains.

## Contributing

The most useful help right now is trying it on a test server and telling us what didn't fit. [Open an issue](https://github.com/Aulteran/jellyfin-plugin-pocketid/issues) and say what you expected to happen. Leave passwords, tokens and private server addresses out of issues and logs.

For code, please open an issue before you start. [The lab](docs/LAB.md) gives you a throwaway Jellyfin and Pocket ID to work with.

**Found a security problem?** Please don't open an issue. [SECURITY.md](SECURITY.md) says how to report it privately.

## Licence

The source code is [MIT licensed](LICENSE). Jellyfin's plugin packages are GPL-3.0-only, so the compiled plugin, the zip, is covered by the [GNU GPL version 3](licenses/GPL-3.0.txt). The libraries inside it are listed in the [third-party notices](THIRD-PARTY-NOTICES.md).

Jellyfin and Pocket ID are the names of their respective projects, used here only to say what this plugin connects.
