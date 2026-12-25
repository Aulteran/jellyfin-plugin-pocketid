# Security

## Report a problem privately

Please do not describe a security problem in a public issue. Report it privately to the maintainer:

1. Open this repository's **Security** tab on GitHub.
2. Click **Report a vulnerability** and describe the problem. Only you and the maintainer can read it.

It helps to say which versions of the plugin, Jellyfin and Pocket ID you use, what you did and what happened. **Leave out**
passwords, tokens, client secrets, the addresses of your servers and other people's names.

This is a small project that people work on in their free time, so an answer can take some days. There is no reward.

## Which versions get fixes

The newest released version, and no older one. So update before you report, if you can. As long as nothing is released, that
is the newest state of the branch `main`.

Test with a supported Jellyfin and Pocket ID, too: old versions of these can have problems of their own. The
[changelog](CHANGELOG.md) says which versions the plugin was tested with.

## What belongs here

Anything that lets somebody get into an account, keep access they should have lost, get at a secret, or do what only an
administrator may do, because of **this plugin**. Problems in [Jellyfin](https://github.com/jellyfin/jellyfin/security) or
[Pocket ID](https://github.com/pocket-id/pocket-id/security) themselves belong to those projects.

The [known limits](docs/SETUP.md#what-to-expect) are written down already. If one is worse than it says there, please report it.
