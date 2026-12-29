# Making a release

How a version of Correspo gets to the people who use it.

## What a release consists of

`.\Build.ps1 -Installer` builds both processor types and puts this into `dist\release`:

| File | For whom |
|---|---|
| `CorrespoMail-win-arm64-Setup.exe`, `CorrespoMail-win-x64-Setup.exe` | People who install Correspo. No administrator is needed |
| `CorrespoMail-win-…-Portable.zip` | People who want a folder without installing |
| `CorrespoMail-<version>-win-…-full.nupkg`, `…-delta.nupkg` | Installed copies, which update themselves from them. The second holds only what changed |
| `releases.win-….json`, `assets.win-….json`, `RELEASES-win-…` | The list in which installed copies look for a newer version |

The setup program puts Correspo in `%LOCALAPPDATA%\CorrespoMail` and into the Start menu. It makes no icon on the desktop and pins nothing. Mail lies in `%LOCALAPPDATA%\Correspo`, a different folder. Updating and uninstalling never touch it.

The name `CorrespoMail` can't change after the first release: installed copies find their updates by it.

## Once, before the first release

1. Releases go to a public project on GitHub, because Correspo looks there without signing in.
2. Get the tool that makes the installer:

   ```powershell
   .\.tools\dotnet\dotnet.exe tool install vpk --version 1.2.161 --tool-path .tools\vpk
   ```

   Its version must be the same as that of the package `Velopack` in `Correspo.App.csproj`.

## Each release

1. Raise `Version` in `Directory.Build.props`. It has three parts, such as 1.0.1, and has to be higher than the last one.
2. Leave the last **published** release in `dist\release`, and move packages of versions that were never published somewhere else. The small updates are made from the difference to the newest one there. Without it everything still works, but every update is a full download of about 80 MB.
3. Run every check: `.\Verify.ps1` without `-Area`, best in the evening. The installer is only made from exactly the source that passed, so change nothing afterwards. Build, with the address of the project:

   ```powershell
   .\Build.ps1 -Installer -UpdateFeed https://github.com/anssariworks/correspo
   ```

   Without `-UpdateFeed`, Correspo never looks for updates, and Preferences, About says "Updates begin once Correspo is published." A copy that went out like this has to be replaced by hand.

4. Check the packages: `.\Smoke.ps1` and `.\SmokeUpdate.ps1`. The last one installs, updates and removes a test version under another name, and cleans up after itself.
5. On GitHub make a release with the version as its tag, such as `v1.0.1`, and upload the files of this version for **both** processor types, with the three lists of each. The older packages don't need to be uploaded again: somebody who skipped a version then fetches the full package. Leave "pre-release" off, because Correspo ignores those.
6. Install it on a PC once, and update an older installed copy.

A bad release is put right by a newer one. Correspo never goes back to a lower number by itself.

## How an installed copy updates

It looks at its start and once a day, unless that is switched off in Preferences, About. It fetches a newer version quietly and puts it in place at the next start, or at once after "Restart now". It never restarts by itself. A start through a mail link or a saved email opens at once and leaves the update for the next plain start.

If a package is damaged, the version that works stays and opens. A copy from a folder, such as `dist\Correspo-win-arm64`, never updates itself.

## What isn't protected without a signature

- **The way is safe.** Correspo asks only GitHub, only over https, and compares every package with the checksum in the list. A damaged or cut-off download is thrown away.
- **The source is not.** List and packages come from the same place. Whoever gets into the GitHub account could publish a false Correspo with a matching checksum, and every installed copy would take it. So protect that account with a passkey or two-step sign-in, and give nobody else the right to publish.
- **A signature alone wouldn't close this gap.** Correspo doesn't yet compare the signature of an update with its own. Once releases are signed, that check should be added.

## What people see without a signature

- Windows shows "Windows protected your PC" and an unknown publisher. They have to choose **More info**, **Run anyway**. Some companies block that.
- Windows learns to trust a file by how often it is downloaded. Without a signature this starts again at zero with every version.
- **Smart App Control**, which is on on some Windows 11 PCs, can block an unsigned program altogether, with no way past it. Then neither the setup program nor the folder will start.
- Updates that Correspo fetches itself don't bring the first warning back. Smart App Control still judges them.

A signature shows a name in place of "unknown publisher" and carries trust from one version to the next. The first warning can still appear for a while, also with the more expensive "EV" certificates.
