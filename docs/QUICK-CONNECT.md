# TVs and apps: Quick Connect

Native and TV apps have no button for Pocket ID, and this plugin cannot add one. Use Quick Connect, which is part
of Jellyfin: the TV shows a code, and you confirm it in a browser where you are signed in.

## The Android app

The official Jellyfin Android app shows Jellyfin's web pages, so it has the login button, but it cannot use passkeys
itself. The plugin therefore lets you sign in in your phone's browser and come back to the app, without a code.

> Tested with the official Android app 2.7.3 and Chrome 133 in an Android 16 emulator with Jellyfin 12.4, signing in at
> Pocket ID with a one-time code. **The passkey prompt itself and a real phone are not tested in the app.** iOS is not
> tested.

1. Connect the app to Jellyfin's public address and press **Sign in with Pocket ID**.
2. Press **Continue in your browser** and sign in with your passkey.
3. The browser asks **Sign in the app?** Check that it shows the same number as the app. If the two are on different
   networks, you choose the number out of three.
4. Press **Sign in the app**. Switch back to the Jellyfin app with your phone's recent apps button or gesture. Do not
   use Back, which leads into Pocket ID's old pages. The app completes the sign-in when it comes to the front again. If
   Android has closed it meanwhile, start again.

You have five minutes. **Only approve if you have just started this yourself in your own app.** Whoever sent you such a
link would get into your account.

If it does not work, use Quick Connect: **Back to Jellyfin** on the app's page leads back to the login page.

If you sign out of Pocket ID in that browser, the app is signed out too. Jellyfin's device list shows this sign-in as
"Jellyfin Web", separate from the app's own entry.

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
