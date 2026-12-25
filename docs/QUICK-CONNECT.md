# TVs and apps: Quick Connect

Jellyfin's apps have no button for Pocket ID, and this plugin cannot add one. Use Quick Connect, which is part
of Jellyfin: the TV shows a code, and you confirm it in a browser where you are signed in.

## Sign in on a TV or in an app

1. In the app, choose your server and then **Quick Connect**. It shows a code with six digits.
2. On your phone or computer, open Jellyfin in the browser and sign in with Pocket ID.
3. Open the user menu (your picture at the top right) and choose **Quick Connect**.
4. Type the code and confirm.

The TV is now signed in as you. Only confirm a code that you see on your own device: whoever has it gets into
your account.

If there is no Quick Connect, turn it on in Jellyfin: Dashboard, **General**, **Enable Quick Connect on this
server**.

## When access ends

Quick Connect works in every passwords setting, because it uses no password.

- **You lose access in Pocket ID:** the TV is signed out too, like all your sessions. A converted
  film stops. Signing out does not stop a film that the TV plays directly from the file.
- **An administrator removes the link of your account:** the TV is signed out too, like all your sessions.
- **You sign out of Pocket ID in your browser:** only the Jellyfin session of that browser ends. The TV stays
  signed in.
- **You lose a TV or phone:** remove it in Jellyfin under Dashboard, **Devices**.

An app where somebody signed in with a password earlier stays signed in when passwords are turned off.
