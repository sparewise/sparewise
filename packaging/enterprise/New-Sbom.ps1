<#
.SYNOPSIS
    Writes a CycloneDX 1.5 JSON software bill of materials for Sparewise from the NuGet packages the
    projects reference, direct and transitive, as "dotnet list package --include-transitive" resolves them.

.DESCRIPTION
    No tool is installed: only the .NET SDK already on the machine is used. One component per package
    (deduplicated across projects), with purl pkg:nuget/<id>@<version>, plus the three Sparewise
    applications as the described components. The .NET runtime itself and Windows are not NuGet
    packages and are listed under "metadata.properties" instead.

.PARAMETER OutputPath
    Where to write the SBOM. Default: packaging\enterprise\sbom\sparewise.cdx.json

.PARAMETER Version
    The Sparewise version to record. Default: the newest git tag, else 0.0.0.

.EXAMPLE
    .\packaging\enterprise\New-Sbom.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputPath,
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '..\..')
if (-not $OutputPath) { $OutputPath = Join-Path $root 'packaging\enterprise\sbom\sparewise.cdx.json' }
if (-not $Version) {
    $tag = (& git -C $root describe --tags --abbrev=0 2>$null)
    $Version = if ($tag) { $tag.TrimStart('v') } else { '0.0.0' }
}

$projects = @(
    @{ Name = 'Sparewise.App'; Path = 'src\DevStorage.App\DevStorage.App.csproj'; Description = 'The Windows app (WPF) and notification-area monitor' },
    @{ Name = 'sparewise';     Path = 'src\DevStorage.Cli\DevStorage.Cli.csproj'; Description = 'The command line and MCP server (stdio)' },
    @{ Name = 'DevStorage.Core'; Path = 'src\DevStorage.Core\DevStorage.Core.csproj'; Description = 'The engine: scanning, verdicts, planning, undo window' },
    @{ Name = 'DevStorage.Data'; Path = 'src\DevStorage.Data\DevStorage.Data.csproj'; Description = 'Scan history (SQLite)' }
)

$packages = @{}
foreach ($p in $projects) {
    $full = Join-Path $root $p.Path
    Write-Verbose "dotnet list $($p.Path) package --include-transitive"
    $json = & dotnet list $full package --include-transitive --format json 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { throw "dotnet list package failed for $($p.Path): $json" }
    $start = $json.IndexOf('{')
    if ($start -lt 0) { throw "No JSON from dotnet list package for $($p.Path)" }
    $data = $json.Substring($start) | ConvertFrom-Json
    foreach ($proj in $data.projects) {
        foreach ($fw in $proj.frameworks) {
            foreach ($kind in 'topLevelPackages', 'transitivePackages') {
                if (-not ($fw.PSObject.Properties.Name -contains $kind)) { continue }
                foreach ($pkg in $fw.$kind) {
                    $key = "$($pkg.id)@$($pkg.resolvedVersion)"
                    if (-not $packages.ContainsKey($key)) {
                        $packages[$key] = @{ Id = $pkg.id; Version = $pkg.resolvedVersion; Direct = ($kind -eq 'topLevelPackages'); UsedBy = @() }
                    }
                    elseif ($kind -eq 'topLevelPackages') { $packages[$key].Direct = $true }
                    if ($packages[$key].UsedBy -notcontains $p.Name) { $packages[$key].UsedBy += $p.Name }
                }
            }
        }
    }
}

function New-Uuid { [guid]::NewGuid().ToString() }

$components = @()
foreach ($key in ($packages.Keys | Sort-Object)) {
    $pkg = $packages[$key]
    $components += [ordered]@{
        type       = 'library'
        'bom-ref'  = "pkg:nuget/$($pkg.Id)@$($pkg.Version)"
        name       = $pkg.Id
        version    = $pkg.Version
        purl       = "pkg:nuget/$($pkg.Id)@$($pkg.Version)"
        scope      = 'required'
        properties = @(
            [ordered]@{ name = 'sparewise:dependency'; value = $(if ($pkg.Direct) { 'direct' } else { 'transitive' }) },
            [ordered]@{ name = 'sparewise:used-by'; value = ($pkg.UsedBy -join ', ') }
        )
    }
}

$appComponents = @()
foreach ($p in $projects) {
    $appComponents += [ordered]@{
        type        = 'application'
        'bom-ref'   = "sparewise:$($p.Name)@$Version"
        name        = $p.Name
        version     = $Version
        description = $p.Description
        supplier    = [ordered]@{ name = 'Sparewise' }
    }
}

$dependencies = @()
foreach ($p in $projects) {
    $deps = @()
    foreach ($key in ($packages.Keys | Sort-Object)) {
        if ($packages[$key].UsedBy -contains $p.Name) { $deps += "pkg:nuget/$($packages[$key].Id)@$($packages[$key].Version)" }
    }
    $dependencies += [ordered]@{ ref = "sparewise:$($p.Name)@$Version"; dependsOn = $deps }
}

$sdk = (& dotnet --version 2>$null | Out-String).Trim()
$bom = [ordered]@{
    bomFormat    = 'CycloneDX'
    specVersion  = '1.5'
    serialNumber = "urn:uuid:$(New-Uuid)"
    version      = 1
    metadata     = [ordered]@{
        timestamp  = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
        tools      = @([ordered]@{ vendor = 'Sparewise'; name = 'New-Sbom.ps1'; version = '1.0' }, [ordered]@{ vendor = 'Microsoft'; name = 'dotnet list package'; version = $sdk })
        component  = [ordered]@{
            type        = 'application'
            'bom-ref'   = "sparewise:Sparewise@$Version"
            name        = 'Sparewise'
            version     = $Version
            description = 'Disk-space tool for developers and AI work on Windows: app, CLI and MCP server. GPL-3.0-or-later; nothing leaves the PC.'
            supplier    = [ordered]@{ name = 'Sparewise'; url = @('https://sparewise.app') }
            components  = $appComponents
        }
        properties = @(
            [ordered]@{ name = 'runtime'; value = '.NET 10 (self-contained in the installer, portable zip and npm package; the Store package uses the same)' },
            [ordered]@{ name = 'platform'; value = 'Windows 10 1809 or later, x64' },
            [ordered]@{ name = 'source'; value = 'dotnet list package --include-transitive over src/*.csproj' },
            [ordered]@{ name = 'note'; value = 'Installer: Velopack (listed as a package). Store package tooling (Windows SDK makeappx/signtool) is build-time only and not shipped.' }
        )
    }
    components   = $components
    dependencies = $dependencies
}

$dir = Split-Path -Parent $OutputPath
if (-not (Test-Path $dir)) { New-Item -ItemType Directory $dir | Out-Null }
$text = $bom | ConvertTo-Json -Depth 10
[IO.File]::WriteAllText($OutputPath, $text, (New-Object System.Text.UTF8Encoding($false)))
Write-Output "SBOM written to $OutputPath ($($components.Count) packages, Sparewise $Version)"
