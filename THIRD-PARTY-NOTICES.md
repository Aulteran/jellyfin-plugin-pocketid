# Licences and third-party notices

## The package

The plugin package, the zip with the compiled plugin, is distributed under the **GNU General Public License,
version 3** ([licenses/GPL-3.0.txt](licenses/GPL-3.0.txt)), because the compiled plugin links to Jellyfin's
packages, which are GPL-3.0-only. It comes **without any warranty**, as sections 15 and 16 of that licence say.

The plugin's own source code is under the MIT licence, see [LICENSE](LICENSE).

## Source code

You can get the complete source code of everything in the package, free of charge:

- **The plugin**, with the scripts that build the package: <https://github.com/Aulteran/jellyfin-plugin-pocketid>.
  Each released version has a tag with its number, such as `v12.0.1`. `Jellyfin.Plugin.PocketId.dll` also names the
  exact commit in its product version, after the plus sign.
- **The libraries**: the addresses below lead to the exact source each was built from.
- **Jellyfin's packages** 12.0.0, which the plugin is compiled against and which are not in the package:
  <https://github.com/jellyfin/jellyfin/tree/6c073e19ddf604b2369c638716164fdab4c952dc>.

## Libraries in the package

They are not modified, and each keeps its own licence. When the build finds a DLL or a version that is not in this
table, it stops. Before you change a line here, read the licence and the notices of the new version.

| DLL | Version | Licence | Source |
|---|---|---|---|
| Duende.IdentityModel.dll | 8.1.0 | Apache-2.0 | <https://github.com/DuendeSoftware/foss/tree/47a77f2dbda08f418ec95af04fc75529768dc1e2> |
| Duende.IdentityModel.OidcClient.dll | 7.1.1 | Apache-2.0 | <https://github.com/DuendeSoftware/foss/tree/ab00474eb5311c3b4431b992e7296e779f5904aa> |
| Microsoft.Bcl.Cryptography.dll | 10.0.16 | MIT | <https://github.com/dotnet/dotnet/tree/70751fcf866e05a69b085a8d9e233b5da81aef80> |
| Microsoft.IdentityModel.Abstractions.dll | 8.26.0 | MIT | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/tree/c12c2c787769479031888f48b8101186299741bd> |
| Microsoft.IdentityModel.JsonWebTokens.dll | 8.26.0 | MIT | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/tree/c12c2c787769479031888f48b8101186299741bd> |
| Microsoft.IdentityModel.Logging.dll | 8.26.0 | MIT | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/tree/c12c2c787769479031888f48b8101186299741bd> |
| Microsoft.IdentityModel.Tokens.dll | 8.26.0 | MIT | <https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/tree/c12c2c787769479031888f48b8101186299741bd> |

### Duende.IdentityModel and Duende.IdentityModel.OidcClient

Copyright (c) Duende Software. All rights reserved. Licensed under the Apache License, Version 2.0:
[licenses/Apache-2.0.txt](licenses/Apache-2.0.txt). Neither the packages nor their source have a NOTICE file.

### Microsoft.Bcl.Cryptography

Copyright (c) .NET Foundation and Contributors. MIT licence:
[licenses/Microsoft.Bcl.Cryptography-LICENSE.txt](licenses/Microsoft.Bcl.Cryptography-LICENSE.txt). It comes with notices about
software from others: [licenses/Microsoft.Bcl.Cryptography-THIRD-PARTY-NOTICES.txt](licenses/Microsoft.Bcl.Cryptography-THIRD-PARTY-NOTICES.txt).

### Microsoft.IdentityModel.Abstractions, JsonWebTokens, Logging and Tokens

Copyright (c) Microsoft Corporation. MIT licence:
[licenses/Microsoft.IdentityModel-LICENSE.txt](licenses/Microsoft.IdentityModel-LICENSE.txt). Their source has notices about
software from others: [licenses/Microsoft.IdentityModel-ThirdPartyNotice.txt](licenses/Microsoft.IdentityModel-ThirdPartyNotice.txt).
