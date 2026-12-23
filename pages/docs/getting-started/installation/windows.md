# Windows

The Windows executable is a console program that also runs as a Windows service. It is unsigned, so
Windows SmartScreen warns the first time you start it. The DNS server, REST API and admin console
work. DHCP, Router Advertisement and passive device presence need Linux kernel interfaces and are
unavailable.

## Before you start

1. A Windows x86-64 machine and an administrator PowerShell.
2. Free ports. The defaults use 53 (UDP and TCP), 80 and 443. To use others, see
   [Ports](../../reference/ports.md).
3. Download `ninlil-windows-amd64.msi` or `ninlil-windows-amd64.exe` and `SHA256SUMS` from the
   [releases page](https://git.lantea.one/lantea-one/ninlil/releases) (the addresses are built as in
   [Find the release tag](index.md#find-the-release-tag)). The executable includes the DNS-over-QUIC library.
4. Both downloads are unsigned. Before accepting a SmartScreen prompt, compare
   `(Get-FileHash .\ninlil-windows-amd64.msi).Hash` with the matching line in `SHA256SUMS`,
   ignoring case. Substitute the executable filename for a manual installation.

## Install the service with the MSI

Run the verified MSI from an administrator PowerShell.

```powershell
Start-Process msiexec.exe -Wait -ArgumentList '/i ninlil-windows-amd64.msi /qn /norestart'
Get-Service Ninlil
Invoke-RestMethod http://localhost/status
```

The service should report `Running` and the endpoint should report `Healthy` once startup
finishes. The installer places the executable and its QUIC library in `%ProgramFiles%\Ninlil`.
It runs the service as `NT SERVICE\Ninlil` and sets `NINLIL_DATA_DIRECTORY` to
`%ProgramData%\Ninlil\data`. A new installation leaves the firewall alone unless you add
`ADDLOCAL=Ninlil,Firewall` for DNS and the web ports. Use `DEFERSTART=1` if you need to
change service settings before starting it.

Install a newer MSI to upgrade. Removing Ninlil from Installed apps keeps the data and keys.
Back them up before an upgrade or deleting the data directory. The manual steps below
are for installations without an MSI.

## Steps: try it from a console

1. Unblock the verified executable and copy it to a folder writable only by administrators.

    ```powershell
    New-Item -ItemType Directory -Force C:\Ninlil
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

Run these in an administrator PowerShell.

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
    icacls C:\Ninlil\data /grant "NT SERVICE\Ninlil:(OI)(CI)M"
    ```

4. Register the event source for the log, let Windows restart the service after a crash, open the
   ports you use and start it:

    ```powershell
    New-EventLog -LogName Application -Source Ninlil.Web
    sc.exe failure Ninlil reset= 86400 actions= restart/5000/restart/5000/restart/60000
    New-NetFirewallRule -DisplayName "Ninlil DNS" -Direction Inbound -Protocol UDP -LocalPort 53 -Action Allow
    New-NetFirewallRule -DisplayName "Ninlil DNS (TCP)" -Direction Inbound -Protocol TCP -LocalPort 53 -Action Allow
    New-NetFirewallRule -DisplayName "Ninlil web" -Direction Inbound -Protocol TCP -LocalPort 80,443 -Action Allow
    Start-Service Ninlil
    ```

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
- For an upgrade, verify the new executable and stop the service. Start the executable once
  in a separate writable folder as an administrator. Stop that process, copy the executable
  and its matching `msquic.dll` to the installation folder and restart the service.
  Keep the existing data directory. The service account needs no write access to the executable.

The README holds the rest: removing the service, the service account's key storage and how Ninlil
claims its ports. See
[Windows](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#windows) and
[Ports](https://git.lantea.one/lantea-one/ninlil/src/branch/main/README.md#ports).
