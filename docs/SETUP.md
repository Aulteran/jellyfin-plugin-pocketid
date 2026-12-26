# Setting it up

This guide connects one Jellyfin server to one Pocket ID. It takes about half an hour. Do the steps in this
order.

> This plugin is unofficial. [Back up](RECOVERY.md#back-up) Jellyfin before you begin, and try it on a test server first
> if you can.

**The idea.** In Pocket ID you have a group, for example "Family". Whoever is in it gets a Jellyfin account and
signs in with Pocket ID. Whoever leaves it is signed out, and their Jellyfin account is disabled. The plugin
never deletes an account.

## Before you begin

You need:

- **Jellyfin 12.0 or later.** The plugin was tested with 12.0 and 12.4.
- **Pocket ID 3.4.0 or later**, and an administrator account there. The names of buttons below are from 3.4.0.
- **HTTPS addresses for both**, for example `https://jellyfin.example.com` and `https://id.example.com`. Plain
  HTTP works only for `localhost`.
- **Both servers can reach each other** at these addresses. Jellyfin asks Pocket ID about sign-ins, and Pocket
  ID tells Jellyfin about people.
- **The plugin**, installed in Jellyfin. See [Installing and updating](INSTALL.md).

## 1. Choose a recovery administrator

This is your way in when Pocket ID does not work. Use an account that nobody uses every day:

1. In Jellyfin, open Dashboard, **Users**, and add a user, for example `recovery`.
2. Give it a **long random password**, and keep that where you can find it without Jellyfin and Pocket ID.
3. On the user's page, turn on **Allow this user to manage the server** and save. Leave **Failed login tries
   before user is locked out** at -1. With a limit, anybody who knows the name could lock this account. Also leave
   **Allow remote connections to this server** on, unless you only need this account at home, and add no access
   schedule. The plugin's page warns you if one of these could keep you out.
4. Sign in with it once, to see that it works.

It must never be linked to Pocket ID. The plugin refuses that.

## 2. Prepare Pocket ID

1. **Turn on SCIM.** Open **Configuration**, **Features**, and turn on **SCIM provisioning**. Without this, the
   **SCIM** tab in step 6 is missing.
2. **Make a group.** Open **Groups**, **Add group**. Type a friendly name, for example `Family`. Pocket ID fills
   in the name, `family`. Write down the **name**.
3. **Add the people** who may use Jellyfin, on the group's **Members** tab. Add yourself too, if you want to
   sign in with Pocket ID.
4. **Add a client.** Open **Clients**, **Add client**. Call it `Jellyfin`, leave the type at **Confidential**,
   and leave the callback URL empty for now. Pocket ID now shows a **client secret**, and only until you leave
   the page. Copy it right away.
5. **Restrict the client.** On the client's page, open **Access**, choose **Selected groups**, then **Allow
   groups**, and allow **exactly the group from above** and no other. Pocket ID sends Jellyfin only the people
   and groups that are allowed here.

## 3. Fill in the settings in Jellyfin

Open the Dashboard. In the menu on the left, under Plugins, choose **Pocket ID**. The
page has five tabs. **Overview** shows these steps, how far you are, and what needs your attention. Open the
**Connection** tab and fill in **Settings**:

| Field | Enter |
|---|---|
| Jellyfin's public address | What people type to open Jellyfin, for example `https://jellyfin.example.com` |
| Pocket ID's address | For example `https://id.example.com`. On the client's page it is called **Issuer** |
| Client ID | From the client's page |
| Client secret | From step 2 |
| Group name | The group's **name**, such as `family`, not its friendly name |
| Group ID | Leave it empty for now |
| Recovery administrator | The account from step 1 |

Click **Test the connection**, and then **Save settings**. The test does not check the client ID and secret. The
first sign-in does.

## 4. Give Pocket ID the addresses

The **Connection** tab now shows three addresses under **Addresses for Pocket ID**. On the client's page in
Pocket ID, under **General**:

1. Under **Redirects**, enter the **Callback URL** and click **Add**.
2. Under **Security**, turn on **PKCE**. The plugin uses it, so nothing without it needs to be accepted.
3. Open **Advanced** and enter the **Back-channel logout URL**.
4. Leave **Requires pushed authorization requests** off. The plugin does not use them, and signing in would
   fail.
5. **Save**. Leave everything else as it is.

You need the SCIM endpoint in step 6.

## 5. Link the accounts that people already have

**Do this before step 6.** If somebody already has a Jellyfin account, link it now. Otherwise they get a second,
empty account. If the two usernames are the same, they get nothing and have to wait for you, because the plugin
never takes over an account by its name.

1. In Pocket ID, open **Users** and then the person. The **user ID** is the last part of the page's address.
2. On the plugin's page, open the **People** tab. Under **Link an account**, choose the Jellyfin account, paste
   the user ID and click **Link**.

Look twice: whoever you link gets that account with everything in it. Accounts of people who are not in Pocket
ID stay as they are.

## 6. Turn on syncing (SCIM)

**This is a required part.** Syncing creates the accounts, and it is what disables an account when somebody
leaves the group. Signing people out also works without it, but not always: see [What to
expect](#what-to-expect).

1. On the plugin's page, open the **Sync** tab and click **Create the token**. It is shown only now.
2. On the client's page in Pocket ID, open **SCIM**. Enter the **SCIM endpoint**, which is on the plugin's
   **Connection** tab, and the token. Leave **Sync groups** on and **Skip certificate verification** off. Click
   **Enable provisioning**.
3. Click **Sync now**. This first sync only tells Jellyfin about your group.
4. Load the plugin's page again and open the **Sync** tab. Under **Groups that Pocket ID has sent**, find your
   group, click **Use this group** and confirm.
5. In Pocket ID, click **Sync now** once more. Now the accounts are created. After this Pocket ID syncs by
   itself: five minutes after your last change, and once an hour.

Step 4 is needed because syncing sends the group's ID and not its name. **Until you choose the group, syncing
gives nobody access.**

Use each token for **one** Pocket ID client only. Two clients with the same token would undo each other's work.

## 7. Try it

1. On the plugin's **Overview** tab, look at **Needs your attention**. If somebody waits, open the **People**
   tab and link an account to them or give them another username. Until then Pocket ID reports each sync as failed,
   although everybody else is dealt with.
2. On the **Connection** tab, under **Button on the login page**, click **Add the button**. It goes in front of the text that you may have
   there, which stays.
3. Open Jellyfin in a private browser window, click **Sign in with Pocket ID**, and sign in as somebody from the
   group. The first time, Pocket ID asks whether Jellyfin may use the account.
4. Take that person out of the group in Pocket ID and click **Sync now** on the client's **SCIM** tab. In
   Jellyfin they are signed out and their account is disabled. A page that is still open may just stop loading, and
   shows the login page after it is reloaded. Put them back and sync again: the same account is enabled again.

A new account can see all libraries. Change that on the user's page in Jellyfin. The plugin keeps your changes.

In the official Android app and the official iPhone and iPad app, the same button leads through the phone's browser, so
that passkeys work: see [The Android and iPhone apps](QUICK-CONNECT.md#the-android-and-iphone-apps). For this:

- Connect the app to the public address from the settings.
- If there is a reverse proxy in front of Jellyfin, enter its address under Dashboard, **Networking**, **Known proxies**.
  Without that, Jellyfin sees every request as coming from the proxy, and the plugin cannot tell that somebody approves
  from another network than the app's.

For TVs and native apps, see [Quick Connect](QUICK-CONNECT.md).

## 8. Turn off passwords, if you want to

You can leave this as it is. If you want people to use only Pocket ID, wait until everybody has signed in with
it once. Then, on the **Passwords** tab, choose who may still use a password. The page lists the accounts
that are not linked, other administrators too: they will not be able to sign in at all. The recovery
administrator can always use a password.

This signs nobody out. Sessions that are open stay open.

When passwords are refused for everyone and the login button is added, the login page shows one column: **Sign in with
Pocket ID**, Quick Connect and a small **Admin Login** link. Admin Login opens the password form in a window, with
**Forgot Password** below it. A click outside the window or **Back to sign in** closes it. Browsers without CSS `:has()`
and nesting, and web clients that the styles do not fit, get Jellyfin's normal form. The server enforces the password
setting whatever the page shows.

## What to expect

| In Pocket ID you | In Jellyfin |
|---|---|
| add somebody to the group | They get an account at the next sync, or when they sign in if that is earlier |
| take somebody out of the group, disable or delete them | They are signed out, usually within seconds. The account is disabled at the next sync |
| put them back | The same account is enabled again |
| rename somebody | The Jellyfin username stays, and so does the link |
| change somebody's picture | It appears after their next sign-in with Pocket ID |

The next sync is five minutes after your last change in Pocket ID, or at once if you click **Sync now**.

| When | Jellyfin |
|---|---|
| a new person's username is taken by an account that is not linked | creates nothing and takes over nothing. They wait on the plugin's page until you decide |
| you remove somebody's link on the plugin's page | signs them out everywhere, on TVs too. The account stays |
| you delete the Jellyfin account of a linked person who is still in the group | makes a new one at the next sync or sign-in |

Each person is linked by their permanent Pocket ID user ID, never by name or email. So a rename does not break the
link, and a matching username does not give anybody somebody else's account. An account keeps what is in it, such as what
was watched, also while it is disabled. Administrator rights are managed only in Jellyfin.

**What the plugin does not do:** SAML, other sign-in services, more than one group, library or administrator rights
from groups, or changes to Jellyfin's own apps.

Pocket ID has a picture for everybody: people who have not chosen one get their initials. A picture that somebody
sets in Jellyfin stays, and one that they delete there stays away until they change it in Pocket ID.

Five limits you should know:

- **Many people at once.** If about eight people or more lose access in one change, Pocket ID 3.4.0 does not
  tell Jellyfin about all of them at once. The others are signed out at the next sync. Click **Sync now** after
  such a change.
- **Passwords until the next sync.** Somebody who has just lost access cannot sign in with Pocket ID any more.
  If their Jellyfin password is allowed, they can use that until the next sync disables the account.
- **Jellyfin administrators.** A linked administrator who loses access is signed out but not disabled, so that
  you cannot lock yourself out. The plugin's page shows a warning. Until you act, they can still use a password
  if it is allowed.
- **A film that is already playing.** One that is open in direct play does not stop when somebody loses access.
- **API keys.** The keys under Dashboard, **API Keys**, belong to the server and not to a person, and each can do everything
  that an administrator can. Whoever made or saw one can go on using it after they have lost access or are no longer an
  administrator, until somebody deletes the key. When an administrator leaves, delete the keys they may know, and make
  new ones for the apps that need one.

An account that you disabled by hand in Jellyfin stays disabled, whatever Pocket ID says.

## If something does not work

| You see | Try |
|---|---|
| "Pocket ID is not available" | **Test the connection** on the plugin's **Connection** tab. Jellyfin's server must reach Pocket ID at its public address |
| "Jellyfin could not confirm the answer from Pocket ID" | The client ID or secret is wrong. Make a new secret under **Credentials** and save it in the settings. Also check both servers' clocks |
| Pocket ID says "You're not allowed to access this service" | The person is not in the group, or the group is not allowed under **Access** |
| "Your Pocket ID account does not have access to Jellyfin" | **Group name** is wrong. It needs the group's name, not its friendly name |
| Pocket ID says that the callback URL is wrong | Copy the callback URL again. It must be exactly the same |
| "Wrong address" or "Please start again" | Open Jellyfin at the public address from the settings, not at an IP address |
| "An administrator has to help" | The username is taken. See **People waiting for you** on the **People** tab |
| Pocket ID says "SCIM sync failed" | See the last problem on the plugin's **Sync** tab |
| Nobody gets an account | No group is chosen on the **Sync** tab, or it is another one |

If you cannot get in at all, see [Recovery](RECOVERY.md).
