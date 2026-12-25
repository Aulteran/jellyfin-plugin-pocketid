<p align="center">
  <img src="docs/assets/banner.svg" width="100%" alt="Pocket ID for Jellyfin. One group. Everyone's in. Illustration of people gathering in a brightly lit doorway.">
</p>

<p align="center">
  <strong>Add someone to a group and they can watch. Take them out and they can't.<br>
  They sign in with a passkey, so new accounts need no Jellyfin password.</strong>
</p>

<!-- STATUS:START
When v1 ships, update: this block, the "With v1" table, the "What v1 is being built to do"
heading and its link in the menu, the "planned v1 behaviour" line, "Planned requirements",
the "Status and roadmap" table, and the FAQ (install, TV). -->
> [!IMPORTANT]
> **Under construction. There is nothing to install yet.**
> This page describes what version 1 is being built to do, not what works today.
<!-- STATUS:END -->

<p align="center">
  <a href="#why-youd-want-this">Why</a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#what-v1-is-being-built-to-do">Features</a> ·
  <a href="#what-happens-when">What happens when</a> ·
  <a href="#status-and-roadmap">Status</a> ·
  <a href="#faq">FAQ</a>
</p>

**Pocket ID for Jellyfin** is an unofficial, open-source plugin that connects two things you host yourself: [Jellyfin](https://jellyfin.org/), your media server, and [Pocket ID](https://pocket-id.org/), a sign-in service that uses passkeys. It is not affiliated with or endorsed by either project.

## Why you'd want this

You run Jellyfin for family and friends. So you also run the help desk.

| Today | With v1 |
|---|---|
| Create each account by hand | Add the person to one Pocket ID group |
| Invent a password and send it to them | They use a passkey: a fingerprint, a face or a device PIN |
| Reset the password they forgot | New accounts have no Jellyfin password to forget |
| Remember to shut off old accounts | Remove them from the group |

You decide who's in. The plugin does the account work.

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

## What v1 is being built to do

### One group is the guest list
Join the group and a Jellyfin account appears with access to every library. Leave it and the person is signed out everywhere, then their account is disabled.

### Passkeys in the browser, Quick Connect on the TV
In a web browser, people sign in through Pocket ID. On TVs and in apps, they use Jellyfin's own [Quick Connect](https://jellyfin.org/docs/general/server/quick-connect/): the screen shows a short code, and they approve it from a browser where they're already signed in. Nobody types a password with a remote.

### Passwords, until you're ready
Move at your own pace. Existing passwords keep working by default. Later, you can refuse them for selected people or for everyone except your recovery admin. The server enforces the choice, not just the login page, and you can reverse it.

### Accounts are never deleted
The plugin disables accounts. It never deletes them. Add someone back and the same account is enabled again.

### You can't lock yourself out by flipping a switch
You choose a **recovery admin**: one local Jellyfin administrator that is never linked to Pocket ID and can always use a password. The plugin won't refuse passwords for anyone until that account is chosen and ready.

### Your manual choices stick
The plugin sets library access once, when it creates an account. Limit a child to the kids' library and it stays that way. Admin rights are managed only in Jellyfin.

## What happens when...

This is the planned v1 behaviour.

| When... | Jellyfin will... |
|---|---|
| You add someone to the group | Create an account with all libraries. Pocket ID sends the change after about 5 minutes, or when you choose **Sync now** |
| They sign in before that sync | Create the account at sign-in, with the same rules |
| You remove them from the group, or delete them in Pocket ID | Sign them out everywhere, then disable the account. It is never deleted |
| You disable them in Pocket ID | Do the same as removal |
| You add them back or enable them again | Enable the same account |
| You rename them in Pocket ID | Keep the link. Their Jellyfin name doesn't change |
| You change their library access by hand | Keep your change |
| You disable their account in Jellyfin | Keep it disabled. A routine sync won't enable it |
| A new person's username matches an existing, unlinked account | Create nothing and take over nothing. It waits for you on the plugin's admin page |
| A linked Jellyfin **administrator** loses access | End their sessions and refuse Pocket ID sign-in, but leave the account enabled and warn you on the admin page |

> [!NOTE]
> Administrators are the one exception to "out means disabled". If one still has a working Jellyfin password, it keeps working until you act on the warning or refuse passwords.

## Planned requirements

| You'll need | Version |
|---|---|
| Jellyfin | 12.0 or newer |
| Pocket ID | Design checked against 3.4.0. A minimum version will be confirmed for release |

## Status and roadmap

<!-- ROADMAP: update the Status column as features ship -->
| Feature | Target | Status |
|---|---|---|
| Browser sign-in with Pocket ID | v1 | Planned |
| Accounts created, disabled and re-enabled from one group | v1 | Planned |
| Sign-out everywhere when access is removed | v1 | Planned |
| Password modes and recovery admin | v1 | Planned |
| Quick Connect for TVs and apps, using Jellyfin's built-in feature | v1 | Planned |
| Library limits set by hand are kept | v1 | Planned |
| Admin page for links, conflicts and warnings | v1 | Planned |
| Profile pictures copied from Pocket ID at sign-in, keeping any set by hand | v1 | Planned |
| First installable release | v1 | Not available yet |

**Not planned for v1:** SAML, other identity providers, library or admin rights based on groups, or changes to Jellyfin's native apps.

Want to know when it ships? Choose **Watch → Custom → Releases** at the top of this repository.

## FAQ

**Can I install it now?**
No. There is no release yet. Install steps will appear here when there is one.

**Do I need to know OIDC or SCIM?**
You won't need to know how they work. You will need a running Pocket ID and some initial setup to connect the two.

**What about the accounts I already have?**
The plugin won't take over an account because a username matches. Those cases wait on the admin page for you to decide.

**What happens to someone's watch history if I remove them?**
Their Jellyfin account is disabled, not deleted, and the same account comes back if you add them again.

**Will it work with my TV?**
The plan relies on Quick Connect, so the TV app needs to support it. The plugin doesn't change the apps themselves.

**Does it work with other sign-in services?**
No. Version 1 is for Pocket ID only.

## Contributing

The most useful help right now is telling us where the plan doesn't fit your setup. [Open an issue](https://github.com/Aulteran/jellyfin-plugin-pocketid/issues) and describe how you share Jellyfin and what you'd expect to happen.

For code, please open an issue before you start, as things are still moving. Leave passwords, tokens and private server addresses out of issues and logs.

## Licence

The source code is [MIT licensed](LICENSE). Jellyfin's plugin packages are GPL-3.0-only, so the compiled plugin is covered by the [GNU GPL version 3](https://choosealicense.com/licenses/gpl-3.0/).

Jellyfin and Pocket ID are the names of their respective projects, used here only to say what this plugin connects.
