# Called by windows-smoke.ps1 on a dedicated, elevated Windows runner. Never take over
# an existing installation. Defer startup until only loopback listeners are configured.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Installer,
    [Parameter(Mandatory)] [string] $PreviousInstaller,
    [Parameter(Mandatory)] [string] $Work,
    [Parameter(Mandatory)] [int] $TimeoutSeconds
)
$ErrorActionPreference = 'Stop'
$serviceKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\Ninlil'
$eventKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\Ninlil.Web'
$settings = 'HKLM:\SOFTWARE\Lantea\Ninlil'
$program = Join-Path $env:ProgramFiles 'Ninlil'
$root = Join-Path $env:ProgramData 'Ninlil'
$data = Join-Path $root 'data'
$library = Join-Path $program 'msquic.dll'
$current = (Resolve-Path -LiteralPath $Installer).Path
$previous = (Resolve-Path -LiteralPath $PreviousInstaller).Path
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'The MSI smoke test needs an elevated administrator.'
}
foreach ($path in @($program, $root, $serviceKey, $settings, $eventKey)) {
    if (Test-Path -LiteralPath $path) { throw "Refusing to change an existing installation at $path" }
}

function Invoke-Installer([string] $Action, [string] $Path, [string] $Name) {
    $log = Join-Path $Work "$Name.log"
    $arguments = "$Action ""$Path"" /qn /norestart /L*v ""$log"""
    if ($Action -eq '/i') { $arguments += ' DEFERSTART=1 ADDLOCAL=Ninlil' }
    $result = Start-Process msiexec.exe -ArgumentList $arguments -PassThru -Wait
    if ($result.ExitCode) {
        Get-Content $log | Where-Object { $_ -match 'Error \d+|Return value 3' } | Select-Object -Last 8
        throw "MSI $Name failed ($($result.ExitCode))."
    }
}

$http = Get-FreePort $false
$https = Get-FreePort $false
$ports = @(
    "NINLIL_DNS_SERVER_PROTOCOL_PLAIN_PORT=$(Get-FreePort $true)",
    "NINLIL_DNS_SERVER_WEB_HTTP_PORT=$http",
    "NINLIL_DNS_SERVER_WEB_HTTPS_PORT=$https",
    'NINLIL_DNS_SERVER_PROTOCOL_PLAIN_LISTEN_ADDRESSES=127.0.0.1',
    'NINLIL_DNS_SERVER_WEB_LISTEN_ADDRESSES=127.0.0.1'
)
function Test-InstalledService([bool] $Upgrade) {
    $service = Get-CimInstance Win32_Service -Filter "Name='Ninlil'"
    if ($service.StartName -ne 'NT SERVICE\Ninlil' -or $service.State -ne 'Stopped' -or $service.StartMode -ne 'Auto') {
        throw 'Unexpected service identity, state or start mode.'
    }
    if (-not (Test-Path $eventKey)) { throw 'Missing event source.' }
    $environment = @((Get-ItemProperty $serviceKey).Environment)
    if ($environment -notcontains "NINLIL_DATA_DIRECTORY=$data\") { throw 'Unexpected service data path.' }
    if ($Upgrade) {
        foreach ($setting in $ports) {
            if ($environment -notcontains $setting) { throw 'Upgrade lost service settings.' }
        }
        $source = Split-Path -Parent $current
        foreach ($name in @('ninlil-windows-amd64.exe', 'msquic.dll')) {
            if ((Get-FileHash "$program\$name").Hash -ne (Get-FileHash "$source\$name").Hash) {
                throw "Upgrade installed the wrong $name."
            }
        }
    } else {
        Set-ItemProperty $serviceKey -Name Environment -Type MultiString -Value ([string[]]($environment + $ports))
    }
    $stamp = (Get-Item $library).LastWriteTimeUtc
    Start-Service Ninlil
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        if ((Get-Service Ninlil).Status -ne 'Running') { throw 'The installed service stopped.' }
        try {
            $health = Invoke-RestMethod "http://127.0.0.1:$http/status" -TimeoutSec 5
            if ($health.status -eq 'Healthy') { break }
        } catch {
            # The listener is not ready yet.
        }
        if ((Get-Date) -gt $deadline) { throw 'The installed service never became healthy.' }
        Start-Sleep 1
    } while ($true)
    if ([SmokeTls]::HttpsStatusLine($https) -notmatch '^HTTP/1\.[01] 200') { throw 'HTTPS status failed.' }
    if ((Get-Item $library).LastWriteTimeUtc -ne $stamp) { throw 'The service rewrote msquic.dll.' }
    Write-Host 'ok: installed service healthy, HTTPS answered and msquic.dll unchanged'
}

$nodeHash = $null
$installed = $null
$node = Join-Path $data 'cluster-node-id.txt'
try {
    Invoke-Installer /i $previous install
    $installed = $previous
    Test-InstalledService $false
    $nodeHash = (Get-FileHash $node).Hash
    Invoke-Installer /i $current upgrade
    $installed = $current
    Test-InstalledService $true
    if ((Get-FileHash $node).Hash -ne $nodeHash) { throw 'Upgrade changed the node identity.' }
} finally {
    if ($installed) {
        Invoke-Installer /x $installed uninstall
        foreach ($path in @($program, $serviceKey, $eventKey, $settings)) {
            if (Test-Path -LiteralPath $path) { throw "Uninstall left $path" }
        }
        if ($nodeHash -and (Get-FileHash $node).Hash -ne $nodeHash) { throw 'Uninstall changed the node identity.' }
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
Write-Host 'ok: MSI install, upgrade and uninstall preserved the node identity'
