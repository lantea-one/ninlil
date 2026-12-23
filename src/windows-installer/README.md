# Ninlil Windows installer

Build the unsigned x64 MSI on Windows using PowerShell 7 and the .NET SDK. Start with
the `binary-windows-amd64` artifact from one Actions run. It contains the standalone
executable and the exact runtime pack DLL embedded in it. Do not substitute a DLL from
another build.

## Build

Extract both files to `dist` at the repository root. Use the assembly version of the
executable. Review the [WiX 7 terms](https://docs.firegiant.com/wix/osmf/) before
passing `-AcceptEula`. The build installs the pinned WiX .NET tool and extensions in a
temporary directory and removes it when finished.

```powershell
.\src\windows-installer\build.ps1 -Source dist -AssemblyVersion 2026.12.23.2 -AcceptEula
```

The output is `dist\ninlil-windows-amd64.msi`. Windows Installer compares three version
fields, limited to 8, 8 and 16 bits. The first two bytes encode days since 2000-01-01.
The last field holds the release's daily increment. Install successively higher builds.
The upgrade code and component identities stay fixed so upgrades can retain the service
environment while replacing the binaries. The data directory belongs to the operator.
Removing the package leaves the database, keys and other state in place.

## Test an upgrade

Only run this on an elevated, disposable Windows runner without a Ninlil installation.
Use the previous release's MSI after checking its hash, or supply `-BuildUpgradeFixture`
to the build command when no MSI has shipped yet. The fixture packages the same payload
as version 1.0.0. It exercises MSI upgrade mechanics only. It cannot test application
migrations between different releases.

```powershell
.\.forgejo\scripts\windows-smoke.ps1 -Installer .\dist\ninlil-windows-amd64.msi -PreviousInstaller .\dist\previous.msi
```

The test defers startup, sets loopback listeners on free ports and leaves firewall
rules disabled. It checks service identity and status, HTTPS, DLL timestamps, binary
hashes, service settings and node identity. It uninstalls the MSI and checks the data
before deleting the test directory. It refuses to use existing service or data paths.

The workflow uploads only the tested MSI to the draft with its SHA-256 checksum.
The publish step runs [winget-manifest.sh](../../.forgejo/scripts/winget-manifest.sh)
with the release tag, the combined checksums and a temporary output directory. It attaches
the version, installer and locale YAML files to the release. The installer URL includes the
full tag, including the commit suffix. The WinGet package version uses the four numeric
release fields and the display version follows the MSI encoding above. Keep the upgrade
code and version conversion in sync when changing the installer.

See the [Windows guide](../../README.md#windows) for installation and removal.
