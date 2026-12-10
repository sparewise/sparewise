# Builds the installer, the portable zip and the npm package from current source.
#
# Written down because the artifacts went stale twice while features were being
# reported as shipped: what people download and what the repo contains are
# different claims, and rebuilding by hand is how they drift apart.
#
# Requires the Velopack CLI:  dotnet tool install -g vpk

[CmdletBinding()]
param(
    [string] $Version = "0.1.0",
    [string] $Configuration = "Release",
    # The GitHub repository releases are published to, used for in-app updates
    # and "Report a problem".
    [string] $UpdateRepository = "https://github.com/sparewise/sparewise"
)

$ErrorActionPreference = "Stop"

# Parts of the self-contained .NET runtime that nothing in Sparewise uses: XPS printing (ReachFramework,
# PresentationUI), the Visual Basic runtime, and the debugger and symbol libraries. About 8 MB. The Ribbon
# assembly stays: WPF-UI's theme dictionaries reference it, and the app crashed at start without it.
# The app is started afterwards by the smoke test below, so a wrong removal fails the build rather than the person.
function Remove-UnusedRuntimeFiles([string] $folder) {
    $unused = @("ReachFramework.dll", "PresentationUI.dll", "System.Printing.dll",
        "Microsoft.VisualBasic.dll", "Microsoft.VisualBasic.Core.dll", "Microsoft.VisualBasic.Forms.dll",
        "Microsoft.DiaSymReader.Native.amd64.dll", "Microsoft.DiaSymReader.Native.arm64.dll", "mscordbi.dll", "mscordaccore.dll")
    foreach ($name in $unused) { Remove-Item (Join-Path $folder $name) -Force -ErrorAction SilentlyContinue }
    Get-ChildItem $folder -Filter "mscordaccore_*.dll" | Remove-Item -Force
}
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root

try {
    # The app is closed first: publishing over a running executable fails with a
    # file lock, which reads as a build error and is not one.
    Get-Process DevStorage.App -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1

    Remove-Item build -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item dist -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item npm/vendor -Recurse -Force -ErrorAction SilentlyContinue

    Write-Host "Publishing app and CLI..."

    # A directory publish for Velopack, which packages a folder rather than a
    # single file. ReadyToRun precompiles the app: measured first launch
    # 4.9 s -> 2.3 s on the developer machine.
    dotnet publish src/DevStorage.App -c $Configuration -p:Version=$Version -r win-x64 --self-contained true `
        -p:PublishReadyToRun=true -p:DebugType=none "-p:UpdateRepository=$UpdateRepository" -o build/publish
    if ($LASTEXITCODE -ne 0) { throw "app publish failed" }

    dotnet publish src/DevStorage.Cli -c $Configuration -p:Version=$Version -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
        -o build/publish
    if ($LASTEXITCODE -ne 0) { throw "cli publish failed" }
    Remove-UnusedRuntimeFiles build/publish

    Copy-Item packaging/READ-ME-FIRST.txt build/publish/ -Force
    Copy-Item LICENSE build/publish/LICENSE.txt -Force; Copy-Item THIRD-PARTY-NOTICES.md build/publish/THIRD-PARTY-NOTICES.md -Force

    # Both programs must be there: on Windows Sparewise.exe and sparewise.exe would be the same file.
    foreach ($exe in @("Sparewise.App.exe", "sparewise.exe")) { if (-not (Test-Path "build/publish/$exe")) { throw "build/publish is missing $exe" } }

    # Smoke test: the published app must start and stay up, with its own data folder so nothing of the
    # developer's is touched. A runtime file removed above that was needed would fail here, not at a person.
    Write-Host "Smoke test: starting the published app..."
    $smokeData = Join-Path ([IO.Path]::GetTempPath()) ("sparewise-smoke-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory $smokeData | Out-Null
    $env:DEVSTORAGE_DATA_DIR = $smokeData
    $env:DEVSTORAGE_FIRST_SCAN_SECONDS = "600"
    try {
        $smoke = Start-Process (Resolve-Path "build/publish/Sparewise.App.exe") -PassThru
        Start-Sleep -Seconds 8
        $alive = -not $smoke.HasExited
        if ($alive) { $smoke.CloseMainWindow() | Out-Null; Start-Sleep 2; if (-not $smoke.HasExited) { $smoke.Kill() } }
        if (-not $alive) { throw "the published app exited within 8 seconds (exit code $($smoke.ExitCode)); see $smokeData" }
        $cliOut = & build/publish/sparewise.exe status --json
        if ($LASTEXITCODE -ne 0) { throw "the published CLI did not run: $cliOut" }
    }
    finally {
        Remove-Item Env:DEVSTORAGE_DATA_DIR, Env:DEVSTORAGE_FIRST_SCAN_SECONDS -ErrorAction SilentlyContinue
        Remove-Item $smokeData -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host "Building installer..."

    # StartMenuRoot only. The default also drops a shortcut on the desktop, and
    # a tool whose pitch is that it does not take liberties with your machine
    # should not start by putting itself on your desktop.
    vpk pack --packId Sparewise --packVersion $Version --packDir build/publish `
        --mainExe Sparewise.App.exe --packTitle "Sparewise" `
        --packAuthors "Sparewise" --outputDir build/installer `
        --icon src/DevStorage.App/app.ico --shortcuts StartMenuRoot
    if ($LASTEXITCODE -ne 0) { throw "installer build failed" }

    Write-Host "Building the portable zip and npm package..."

    New-Item -ItemType Directory dist/Sparewise -Force | Out-Null

    dotnet publish src/DevStorage.App -c $Configuration -p:Version=$Version -r win-x64 --self-contained true `
        -p:PublishReadyToRun=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist/Sparewise
    if ($LASTEXITCODE -ne 0) { throw "portable app publish failed" }

    dotnet publish src/DevStorage.Cli -c $Configuration -p:Version=$Version -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
        -o dist/Sparewise
    if ($LASTEXITCODE -ne 0) { throw "portable cli publish failed" }

    dotnet publish src/DevStorage.Cli -c $Configuration -p:Version=$Version -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none `
        -o npm/vendor/win32-x64
    if ($LASTEXITCODE -ne 0) { throw "npm cli publish failed" }

    Remove-Item dist/Sparewise/*.pdb, npm/vendor/win32-x64/*.pdb -ErrorAction SilentlyContinue
    Copy-Item packaging/READ-ME-FIRST.txt dist/Sparewise/ -Force
    Copy-Item LICENSE dist/Sparewise/LICENSE.txt -Force; Copy-Item THIRD-PARTY-NOTICES.md dist/Sparewise/THIRD-PARTY-NOTICES.md -Force

    foreach ($exe in @("Sparewise.App.exe", "sparewise.exe")) { if (-not (Test-Path "dist/Sparewise/$exe")) { throw "dist/Sparewise is missing $exe" } }
    Compress-Archive -Path dist/Sparewise/* -DestinationPath dist/Sparewise-win-x64.zip `
        -CompressionLevel Optimal -Force

    # Windows on ARM laptops: a native build, so the app does not run under x64 emulation.
    # Built here but not run here (this machine is x64); check it on ARM hardware before release.
    Write-Host "Building the ARM64 portable zip and npm package..."
    New-Item -ItemType Directory dist/Sparewise-arm64 -Force | Out-Null
    dotnet publish src/DevStorage.App -c $Configuration -p:Version=$Version -r win-arm64 --self-contained true `
        -p:PublishReadyToRun=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=none -o dist/Sparewise-arm64
    if ($LASTEXITCODE -ne 0) { throw "arm64 app publish failed" }
    foreach ($out in @("dist/Sparewise-arm64", "npm/vendor/win32-arm64")) {
        dotnet publish src/DevStorage.Cli -c $Configuration -p:Version=$Version -r win-arm64 --self-contained true `
            -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $out
        if ($LASTEXITCODE -ne 0) { throw "arm64 cli publish failed" }
    }
    Remove-Item dist/Sparewise-arm64/*.pdb, npm/vendor/win32-arm64/*.pdb -ErrorAction SilentlyContinue
    Copy-Item packaging/READ-ME-FIRST.txt dist/Sparewise-arm64/ -Force
    Copy-Item LICENSE dist/Sparewise-arm64/LICENSE.txt -Force; Copy-Item THIRD-PARTY-NOTICES.md dist/Sparewise-arm64/THIRD-PARTY-NOTICES.md -Force
    Compress-Archive -Path dist/Sparewise-arm64/* -DestinationPath dist/Sparewise-win-arm64.zip `
        -CompressionLevel Optimal -Force

    Write-Host ""
    Write-Host "Artifacts:"

    foreach ($file in @(
        "build/installer/Sparewise-win-Setup.exe",
        "dist/Sparewise-win-x64.zip",
        "dist/Sparewise-win-arm64.zip")) {

        if (Test-Path $file) {
            $item = Get-Item $file
            "{0,-52} {1,8:N1} MB  {2}" -f $item.Name, ($item.Length / 1MB),
                (Get-FileHash $file -Algorithm SHA256).Hash.Substring(0, 16)
        }
    }

    Write-Host ""
    Write-Host "Neither is code-signed, so SmartScreen will warn on first run."
}
finally {
    Pop-Location
}
