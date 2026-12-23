# Windows

Use the **x64 MSI** to run Ninlil as a Windows service. [WinGet](#install-with-winget)
installs the same MSI. For a console session or a service you manage yourself, use the
[standalone executable](#manual-setup-with-the-executable). Windows supports DNS, the REST
API and the admin console. DHCP, Router Advertisement and passive device presence require
Linux kernel interfaces.

Use an administrator PowerShell on x86-64 Windows. The defaults need UDP and TCP 53 and
TCP 80 and 443. If another service uses those ports, follow
[Choose ports before first start](#choose-ports-before-first-start).

## Install or upgrade the service

1. From a single [release](https://git.lantea.one/lantea-one/ninlil/releases), download
   `ninlil-windows-amd64.msi` and `SHA256SUMS` into an empty folder. Open PowerShell there.
   The MSI and executable are **unsigned**. SmartScreen may warn. Verify the download
   before accepting a prompt. Stop on a mismatch.

   ```powershell
   $file = 'ninlil-windows-amd64.msi'
   $hash = (Get-FileHash $file -Algorithm SHA256).Hash
   if ((Get-Content .\SHA256SUMS) -notcontains "$hash  $file") { throw "Check $file" }
   ```

2. Back up existing data and settings before upgrading. Run a newer MSI over an MSI
   installation. For a manually registered service, back up the data, stop the service
   and remove the old registration first. The MSI does not move the manual data folder.

   ```powershell
   $install = Start-Process msiexec.exe -Wait -PassThru -ArgumentList '/i ninlil-windows-amd64.msi /qn /norestart'
   if ($install.ExitCode) { throw "Windows Installer returned $($install.ExitCode)" }
   ```

3. Check the service after startup. Expect `Running` and `Healthy`. Open
   `http://localhost/` for the console.

   ```powershell
   Get-Service Ninlil
   (Invoke-RestMethod http://localhost/status).status
   ```

The service runs automatically as `NT SERVICE\Ninlil` with crash recovery and the
`Ninlil.Web` event source. The program and QUIC library live in `%ProgramFiles%\Ninlil`.
The service stores its data in `%ProgramData%\Ninlil\data`. For a new installation the
firewall stays unchanged unless you add `ADDLOCAL=Ninlil,Firewall` to the MSI arguments.
That option allows inbound DNS and web traffic on the default ports for this program.

To uninstall, use **Installed apps** or run the following with the installed version's MSI.

```powershell
$remove = Start-Process msiexec.exe -Wait -PassThru -ArgumentList '/x ninlil-windows-amd64.msi /qn /norestart'
if ($remove.ExitCode) { throw "Windows Installer returned $($remove.ExitCode)" }
```

Uninstall keeps the database and keys. To discard them, verify your backup and delete
`%ProgramData%\Ninlil\data` after the service has been removed.

## Install with WinGet

Use the manifests attached to the release. This works before a community catalog submission.
The manifests refer to that release's MSI, so a pre-release stops working when it expires.

1. Download `SHA256SUMS` and the three files below from the same release into an empty
   folder. Verify them, then put only those files in a new `winget` subfolder.

   ```powershell
   $files = 'Lantea.Ninlil.yaml', 'Lantea.Ninlil.installer.yaml', 'Lantea.Ninlil.locale.en-US.yaml'
   $sums = Get-Content .\SHA256SUMS -ErrorAction Stop
   foreach ($file in $files) {
       $hash = (Get-FileHash $file -Algorithm SHA256 -ErrorAction Stop).Hash
       if ($sums -notcontains "$hash  $file") { throw "Check $file" }
   }
   New-Item -ItemType Directory .\winget -ErrorAction Stop
   Copy-Item -LiteralPath $files -Destination .\winget -ErrorAction Stop
   winget validate --manifest .\winget
   ```

2. Continue only if validation succeeds. Check `winget --info` for `LocalManifestFiles`.
   If disabled, [WinGet requires an administrator to enable local manifests](https://learn.microsoft.com/en-us/windows/package-manager/winget/install)
   with `winget settings --enable LocalManifestFiles`. Follow your organization's policy.
   If you enabled it for this install, restore it afterwards with
   `winget settings --disable LocalManifestFiles` and check `winget --info` again.

   ```powershell
   winget install --manifest .\winget --silent
   ```

3. WinGet checks the MSI against the hash in the installer manifest. Check the service
   and status endpoint as in the MSI instructions. The same upgrade and uninstall steps apply.

**For release maintainers.** Submission is manual. Use a permanent public release with a
working MSI link. After validation and a test installation, place the three files under
`manifests/l/Lantea/Ninlil/<PackageVersion>/` in a fork of
[winget-pkgs](https://github.com/microsoft/winget-pkgs) and follow
[Microsoft's submission instructions](https://learn.microsoft.com/en-us/windows/package-manager/package/repository)
to open a pull request. Automated checks may hold the unsigned installer for review.

## Choose ports before first start

For an initial local test with occupied default ports, add `DEFERSTART=1` inside the MSI
install argument string or append `--custom "DEFERSTART=1"` to the WinGet install command.
Before restarting Windows or starting the service, configure free ports. This example keeps
the service on loopback and preserves existing settings such as `NINLIL_DATA_DIRECTORY`.

```powershell
$key = 'HKLM:\SYSTEM\CurrentControlSet\Services\Ninlil'
$settings = @{
    NINLIL_DNS_SERVER_PROTOCOL_PLAIN_LISTEN_ADDRESSES = '127.0.0.1'
    NINLIL_DNS_SERVER_PROTOCOL_PLAIN_PORT = '15553'
    NINLIL_DNS_SERVER_WEB_LISTEN_ADDRESSES = '127.0.0.1'
    NINLIL_DNS_SERVER_WEB_HTTP_PORT = '15080'
    NINLIL_DNS_SERVER_WEB_HTTPS_PORT = '15443'
}
$existing = (Get-ItemProperty $key -ErrorAction Stop).Environment
$values = @($existing | Where-Object { $_ -and !$settings.ContainsKey(($_ -split '=', 2)[0]) })
$values += $settings.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }
Set-ItemProperty $key -Name Environment -Type MultiString -Value ([string[]]$values) -ErrorAction Stop
Start-Service Ninlil
```

After startup, check `(Invoke-RestMethod http://127.0.0.1:15080/status).status` for
`Healthy`. For a LAN deployment choose the intended interfaces and [ports](../../reference/ports.md) and
limit firewall access to the clients that need it.

## Manual setup with the executable

Download `ninlil-windows-amd64.exe` and verify its SHA-256 using the same steps as for the
MSI, substituting the executable filename. Leave the Windows-managed service profile in
place when uninstalling. Deleting only the profile folder can prevent TLS on reinstall.

1. Use a new folder. Grant full access to SYSTEM and Administrators only, then copy the
   verified executable. If `C:\Ninlil` already exists, stop and check the existing installation.

    ```powershell
    New-Item -ItemType Directory C:\Ninlil -ErrorAction Stop
    icacls C:\Ninlil /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F"
    if ($LASTEXITCODE) { throw "Could not restrict the program directory" }
    Unblock-File .\ninlil-windows-amd64.exe
    Copy-Item .\ninlil-windows-amd64.exe C:\Ninlil\
    ```

2. Run `C:\Ninlil\ninlil-windows-amd64.exe` and open `http://localhost/`. Check that
   `C:\Ninlil\msquic.dll` exists, then press Ctrl+C. Keep the generated `data` directory.

At startup Ninlil installs its embedded `msquic.dll` if the file is missing or its SHA-256
differs. A matching file needs no write access. If placement fails, a warning names the folder.
QUIC stays off until restart and an enabled DNS-over-QUIC listener reports unhealthy in
`/status`. Other transports continue serving. To repair a read-only installation, use the
matching DLL from the staging procedure below.

## Steps: run it as a service

Use Windows PowerShell 5.1 as administrator. Skip this section for MSI and WinGet installations.

1. Create the data folder. If you already ran the executable from a console, keep that folder: it
   holds your database and keys.

    ```powershell
    New-Item -ItemType Directory -Force C:\Ninlil\data
    ```

2. Create the service. The space after each `=` is required by `sc.exe`:

    ```powershell
    sc.exe create Ninlil binPath= "C:\Ninlil\ninlil-windows-amd64.exe" start= auto DisplayName= "Ninlil DNS server"
    ```

3. Run it as a virtual service account instead of LocalSystem. It needs no password:

    ```powershell
    sc.exe config Ninlil obj= "NT SERVICE\Ninlil"
    icacls C:\Ninlil /grant "NT SERVICE\Ninlil:(OI)(CI)RX"
    icacls C:\Ninlil\data /grant "NT SERVICE\Ninlil:(OI)(CI)M"
    ```

4. Register the event source and set recovery in Windows PowerShell 5.1.

    ```powershell
    New-EventLog -LogName Application -Source Ninlil.Web
    sc.exe failure Ninlil reset= 86400 actions= restart/5000/restart/5000/restart/60000
    ```

5. Run `Start-Service Ninlil` for the default ports, or use the
   [custom port settings](#choose-ports-before-first-start) above.

## Check that it worked

```powershell
Get-Service Ninlil
Invoke-WebRequest http://localhost/status
```

`Get-Service` shows `Running` a few seconds after `Start-Service`, and the status call answers
`{"status":"Healthy",...}`.

## Behaviour worth knowing

- Keep the program folder outside any user profile (such as `C:\Ninlil` or
  `C:\ProgramData\Ninlil`): a service account cannot read the profile of the user who downloaded it.
- Service settings go in the service's environment. One `NAME=value` line per setting, as listed in
  the [environment variables](../../reference/environment-variables.md), then `Restart-Service Ninlil`.
- Ninlil writes warnings and errors to the Application event log under the source `Ninlil.Web`.
  When a start is refused, the newest entry whose message contains `Startup refused:` names the
  setting. See [Exit codes](../../reference/exit-codes.md).
- For a manual upgrade, verify the new executable and stop the service. Start the executable once
  in a separate writable folder as an administrator. Stop that process, copy the executable
  and its matching `msquic.dll` to the installation folder and restart the service.
  Keep the existing data directory. The service account needs no write access to the executable.

The README holds the rest: removing the service, the service account's key storage and how Ninlil
claims its ports. See
[Windows](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#windows) and
[Ports](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#ports).
