# NMA2

[Русский](README.md) · [Releases](https://github.com/v2029944-ui/NMA2/releases) · [CI](https://github.com/v2029944-ui/NMA2/actions/workflows/nma2.yml)

NMA2 is an independent continuation of [Nexus Mods App](https://github.com/Nexus-Mods/NexusMods.App/tree/48284f38c2d91e53904b41093090fbaa8b5113ed). Its version numbers are independent of the original app's 0.21.1 release. See [NOTICE](NOTICE) for attribution and [LICENSE.md](LICENSE.md) for GPLv3 terms.

## Install and run

For NMA2 0.5.5 on Windows x64, choose `NMA2-0.5.5-win-x64-selfcontained.zip` from [Releases](https://github.com/v2029944-ui/NMA2/releases). The smaller framework-dependent ZIP requires .NET 10 x64. Extract to a new directory, start with `NMA2-Portable.cmd` and use an empty library for testing. [Linux x64](docs/nma2/Linux.md) is experimental.

- Startup now handles early window activation on Windows. Switching tabs keeps the version list at a stable height and drops late results from the previous profile.
- Search across names and versions together, for example `TweakXL 1.11.4`. Text and carets are vertically centered in single-line search fields.

- Review recovery after an interrupted deployment. If the files no longer match, NMA2 stops and preserves them.
- Review related mods and collection changes before updating. Inspect plugin order and change file priorities.
- MO2 and Vortex previews are read-only. Choose the sections of a support report and review the contents before export.
- [Back up and restore a library](docs/nma2/BACKUP.md) into a new directory. Linked NX archives require a separate match.
- LOOT is still a separate tool. Script extender diagnostics do not install executables. See [verification status and limitations](PROGRESS.md).

1. Choose the self-contained ZIP for Windows x64. The smaller framework-dependent ZIP requires the x64 .NET 10 runtime.
2. Compare `Get-FileHash -Algorithm SHA256 .\filename.zip` with the entry in the same release's `SHA256SUMS`. A checksum alone cannot establish the publisher's identity. For a signed release, verify the manifest using the publisher's independently obtained public key first.
3. Extract the whole archive into a writable folder outside the game. Run `NMA2.exe` for a normal installation or `NMA2-Portable.cmd` to keep local data beside the program.

Linux x64 builds require X11 or XWayland. Use an isolated test account. For persistent login, provide a D-Bus session, an unlocked Secret Service keyring and `secret-tool`. Session-only login works without a keyring. See the [Linux guide](docs/nma2/Linux.md) for the ZIP, AppImage and test commands.

## Use an existing library

- Close the original app. In NMA2, open the NMA import wizard from Home and start a preview. Review missing files, dependencies and profiles before confirming. The wizard reads the original database without running migrations. An older profile without priority information cannot be selected.
- Keep the original archives in place if you link them. The managers keep separate databases. Opening an NMA2 database in the original client is unverified.
- Use **Export snapshot** to save a snapshot's layout. A `.nma2profile` carries rules, ordering and disabled items. Import it against an ordinary profile with the same mods and versions. Review the changes before creating a copy. Keep a separate backup of mod files and saves.
- Local archives work without an account. Free Nexus downloads require confirmation on the website. Never include API keys, login tokens or private databases in a bug report.

## Back up a local library

Builds from this branch include [offline backup, verification and restore](docs/nma2/BACKUP.md#english). Close NMA2 first. Restore always requires a new destination. Keep linked NMA archives and additional archive locations separately.

## Contribute

Clone with `git clone --recurse-submodules https://github.com/v2029944-ui/NMA2.git`. Use .NET SDK 10.0.405, Rust 1.100.1 and PowerShell 7.2 or later. Follow the [Windows toolchain commands](CONTRIBUTING.md) or [Linux build instructions](docs/nma2/Linux.md).

Work on a separate branch. Include steps to reproduce, the change, test results and remaining limitations in your pull request. For an upstream fix, link the original issue and commit. Reproduce the problem in NMA2 using disposable profiles. Report sensitive issues through [SECURITY.md](SECURITY.md).

For translations, compare the localized resource file with the English file in the same folder. Keep keys, placeholders and links intact. Run `./scripts/Test-Nma2Resources.ps1` and `./scripts/Test-Nma2Translations.ps1`. Include the locale, keys and screens you reviewed. A screenshot using synthetic data helps reviewers spot clipped labels and ambiguous warnings.
