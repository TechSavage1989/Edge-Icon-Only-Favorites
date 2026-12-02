# Edge Icon-Only Favorites

Sets every bookmark on a Microsoft Edge profile's favorites bar to Edge's own "Show icon only", or back to names, for one or all profiles. Backs up the Bookmarks file first.

Windows 10/11, .NET Framework 4.8 (built in). A single portable `EdgeIconOnlyFavorites.exe`, signed with Azure Artifact Signing.

## Download

Get `EdgeIconOnlyFavorites.exe` from [Releases](../../releases).

## Build

Install the .NET SDK (`winget install Microsoft.DotNet.SDK.8`), then run `src/build.bat`.

## Release

In GitHub: **Actions → Release → Run workflow**, enter a version such as `1.0.1`. The workflow builds, signs and publishes `EdgeIconOnlyFavorites.exe`.
