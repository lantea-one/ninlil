# Build the x64 service installer from the same publish as the standalone executable.
# Keep the tool and extension releases together and out of the machine-wide tool cache.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Source,
    [Parameter(Mandatory)] [version] $AssemblyVersion,
    [switch] $AcceptEula,
    [switch] $BuildUpgradeFixture
)
$ErrorActionPreference = 'Stop'
if (-not $AcceptEula) { throw 'Review https://docs.firegiant.com/wix/osmf/ before supplying -AcceptEula.' }
$sourcePath = (Resolve-Path -LiteralPath $Source).Path
foreach ($name in @('ninlil-windows-amd64.exe', 'msquic.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $sourcePath $name) -PathType Leaf)) { throw "Missing $name" }
}

# MSI compares three fields (8, 8 and 16 bits). Pack the UTC day into the first two
# without truncating the daily build number. Reserve 1.0.0 for the first upgrade probe.
$date = [datetime]::new($AssemblyVersion.Major, $AssemblyVersion.Minor, $AssemblyVersion.Build)
$day = ($date - [datetime]::new(2000, 1, 1)).Days
if ($day -lt 512 -or $day -gt 65535 -or $AssemblyVersion.Revision -lt 1 -or $AssemblyVersion.Revision -gt 65535) {
    throw "Cannot encode $AssemblyVersion as an MSI ProductVersion."
}
$version = "$($day -shr 8).$($day -band 255).$($AssemblyVersion.Revision)"
$work = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
Push-Location $work
try {
    $pin = '7.0.1'
    dotnet tool install wix --tool-path .\tools --version $pin
    if ($LASTEXITCODE) { throw 'Installing the WiX tool failed.' }
    $wix = Join-Path $work 'tools\wix.exe'
    & $wix extension add "WixToolset.Util.wixext/$pin" "WixToolset.Firewall.wixext/$pin" -acceptEula wix7
    if ($LASTEXITCODE) { throw 'Installing the WiX extensions failed.' }
    $builds = @{ 'ninlil-windows-amd64.msi' = $version }
    if ($BuildUpgradeFixture) { $builds['previous.msi'] = '1.0.0' }
    foreach ($file in $builds.Keys) {
        Write-Host "Building $file ($($builds[$file]))"
        & $wix build -acceptEula wix7 -arch x64 -wx -ext WixToolset.Util.wixext -ext WixToolset.Firewall.wixext -d "Version=$($builds[$file])" -d "Source=$sourcePath" -out $file (Join-Path $PSScriptRoot 'Ninlil.wxs')
        if ($LASTEXITCODE) { throw "Building $file failed." }
        Copy-Item -LiteralPath $file -Destination $sourcePath -Force
    }
} finally {
    Pop-Location
    Remove-Item -LiteralPath $work -Recurse -Force
}
