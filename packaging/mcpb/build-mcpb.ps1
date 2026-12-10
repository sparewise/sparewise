# Builds sparewise-<version>.mcpb, the one-click Claude desktop extension: the release's command-line program
# (the MCP server, started as "sparewise.exe mcp") plus a manifest and icon, in one zip.
# Run after build-installer.ps1 has published dist/Sparewise. Usage: .\packaging\mcpb\build-mcpb.ps1 -Version 0.3.42
param([Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = "Stop"
$root = Resolve-Path "$PSScriptRoot/../.."
$cli = Join-Path $root "dist/Sparewise/sparewise.exe"
if (-not (Test-Path $cli)) { throw "dist/Sparewise/sparewise.exe is missing: run build-installer.ps1 first." }

$stage = Join-Path $root "build/mcpb"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force (Join-Path $stage "server") | Out-Null

# The manifest carries the release's version; everything else is as checked in.
$manifest = Get-Content (Join-Path $PSScriptRoot "manifest.json") -Raw | ConvertFrom-Json
$manifest.version = $Version
# Plain UTF-8 without a byte-order mark: JSON readers such as Node's reject one.
[System.IO.File]::WriteAllText((Join-Path $stage "manifest.json"), ($manifest | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding($false)))
Copy-Item (Join-Path $PSScriptRoot "icon.png") $stage
Copy-Item (Join-Path $root "LICENSE") (Join-Path $stage "LICENSE.txt")
Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.md") $stage
Copy-Item $cli (Join-Path $stage "server/sparewise.exe")

$out = Join-Path $root "build/github-release/sparewise-$Version.mcpb"
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
if (Test-Path $out) { Remove-Item $out }
# Entries written one by one with forward slashes: Windows PowerShell's Compress-Archive writes "server\sparewise.exe",
# which the zip format does not allow and other tools may not find.
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($out, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    Get-ChildItem $stage -Recurse -File | ForEach-Object {
        $entry = $_.FullName.Substring($stage.Length + 1).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $entry, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally { $archive.Dispose() }
"Built $out ($([math]::Round((Get-Item $out).Length / 1MB, 1)) MB)"
