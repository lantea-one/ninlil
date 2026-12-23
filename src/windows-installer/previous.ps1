# Fetch a published predecessor for the upgrade test, verifying SHA256SUMS before
# msiexec sees it. When no MSI has shipped, build.ps1 can make a lower-version fixture.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [uri] $Server,
    [Parameter(Mandatory)] [string] $Repository,
    [Parameter(Mandatory)] [version] $AssemblyVersion,
    [Parameter(Mandatory)] [string] $Destination
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($Server.Scheme -ne 'https') { throw 'A secure Forgejo URL is required.' }
$origin = $Server.AbsoluteUri.TrimEnd('/')
$name = 'ninlil-windows-amd64.msi'
for ($page = 1; ; $page++) {
    $releases = Invoke-RestMethod "$origin/api/v1/repos/$Repository/releases?limit=25&page=$page"
    if (-not $releases) { break }
    foreach ($release in $releases) {
        if ($release.draft -or $release.tag_name -notmatch '^v(\d+\.\d+\.\d+\.\d+)R') { continue }
        if ([version]$Matches[1] -ge $AssemblyVersion -or $release.assets.name -notcontains $name) { continue }
        $base = "$origin/$Repository/releases/download/" + [uri]::EscapeDataString($release.tag_name)
        $sums = (Invoke-WebRequest "$base/SHA256SUMS" -UseBasicParsing).Content
        if ($sums -is [byte[]]) { $sums = [Text.Encoding]::UTF8.GetString($sums) }
        if ($sums -notmatch '(?m)^([0-9a-f]{64}) [ *]ninlil-windows-amd64\.msi\r?$') {
            throw 'Missing previous MSI checksum.'
        }
        $expected = $Matches[1]
        Invoke-WebRequest "$base/$name" -UseBasicParsing -OutFile $Destination
        if ((Get-FileHash -LiteralPath $Destination).Hash -ne $expected) { throw 'Previous MSI checksum mismatch.' }
        Write-Host "Upgrade from $($release.tag_name)"
        return
    }
}
Write-Host 'No older MSI release. Use the first-release upgrade fixture.'
