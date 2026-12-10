# Builds the Microsoft Store package (MSIX) from current source.
#
# The Store signs the package when it is submitted, so no certificate is needed here. The defaults are
# the live listing's identity (Partner Center > Sparewise > Product identity, Store ID 9NHXHFH3CF1B),
# so a release needs only the version:
#
#   .\packaging\msix\build-store.ps1 -Version 0.3.29

[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Version,
    [string] $Identity = "YourPublisher.Sparewise",
    [string] $Publisher = "CN=00000000-0000-0000-0000-000000000000",
    [string] $PublisherName = "YourPublisher",
    # The Store title (a name reserved in Partner Center > Manage app names). Start shows "Sparewise".
    [string] $StoreName = "Sparewise: Disk & Cache Cleaner",
    [string[]] $Architectures = @("x64", "arm64"),
    [string] $Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..\..")
Push-Location $root
try {
    # MSIX versions have four parts and the last must be 0 for the Store.
    $parts = ($Version -split '[.+-]')[0..2] | ForEach-Object { [int]$_ }
    $msixVersion = "{0}.{1}.{2}.0" -f $parts[0], $parts[1], $parts[2]

    dotnet restore packaging/msix/SdkTools.csproj | Out-Null
    $makeappx = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools" -Recurse -Filter makeappx.exe |
        Where-Object FullName -match '\\x64\\' | Select-Object -Last 1
    if (-not $makeappx) { throw "makeappx.exe not found (Microsoft.Windows.SDK.BuildTools restore failed)" }

    $out = "build/store"
    Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $out -Force | Out-Null

    # Logos from the app icon, at the sizes the manifest names.
    # WPF's decoder reads the PNG-compressed 256 px frame that System.Drawing cannot.
    Add-Type -AssemblyName PresentationCore, WindowsBase
    $assets = Join-Path $out "Assets"
    New-Item -ItemType Directory $assets -Force | Out-Null
    $stream = [IO.File]::OpenRead((Join-Path $root "src/DevStorage.App/app.ico"))
    $decoder = New-Object System.Windows.Media.Imaging.IconBitmapDecoder $stream, ([System.Windows.Media.Imaging.BitmapCreateOptions]::None), ([System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
    $stream.Dispose()
    $source = $decoder.Frames | Sort-Object PixelWidth -Descending | Select-Object -First 1
    foreach ($logo in @(@("StoreLogo", 50), @("Square44x44Logo", 44), @("Square150x150Logo", 150))) {
        $scale = $logo[1] / $source.PixelWidth
        $scaled = New-Object System.Windows.Media.Imaging.TransformedBitmap $source, (New-Object System.Windows.Media.ScaleTransform $scale, $scale)
        $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
        $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($scaled))
        $file = [IO.File]::Create((Join-Path $assets "$($logo[0]).png")); $encoder.Save($file); $file.Dispose()
    }

    $packages = @()
    foreach ($arch in $Architectures) {
        $layout = Join-Path $out "layout-$arch"
        Write-Host "Publishing $arch..."
        dotnet publish src/DevStorage.App -c $Configuration -p:Version=$Version -p:StoreBuild=true -r "win-$arch" --self-contained true `
            -p:PublishReadyToRun=true -p:DebugType=none -o $layout
        if ($LASTEXITCODE -ne 0) { throw "app publish failed ($arch)" }
        dotnet publish src/DevStorage.Cli -c $Configuration -p:Version=$Version -r "win-$arch" --self-contained true `
            -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $layout
        if ($LASTEXITCODE -ne 0) { throw "cli publish failed ($arch)" }
        foreach ($exe in @("Sparewise.App.exe", "sparewise.exe")) { if (-not (Test-Path "$layout/$exe")) { throw "$layout is missing $exe" } }
        Copy-Item LICENSE "$layout/LICENSE.txt" -Force
        Copy-Item $assets "$layout/Assets" -Recurse -Force

        $manifest = (Get-Content packaging/msix/AppxManifest.template.xml -Raw).
            Replace("{IDENTITY}", $Identity).Replace("{PUBLISHER}", $Publisher).
            Replace("{PUBLISHER_NAME}", [Security.SecurityElement]::Escape($PublisherName)).
            Replace("{STORE_NAME}", [Security.SecurityElement]::Escape($StoreName)).
            Replace("{VERSION}", $msixVersion).Replace("{ARCH}", $arch)
        Set-Content "$layout/AppxManifest.xml" $manifest -Encoding utf8

        $msix = Join-Path $out "Sparewise-$msixVersion-$arch.msix"
        & $makeappx.FullName pack /o /h SHA256 /d $layout /p $msix | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($arch)" }
        $packages += $msix
    }

    # One upload for Partner Center covering both architectures.
    $bundle = Join-Path $out "Sparewise-$msixVersion.msixbundle"
    $bundleDir = Join-Path $out "bundle"
    New-Item -ItemType Directory $bundleDir -Force | Out-Null
    $packages | ForEach-Object { Copy-Item $_ $bundleDir }
    & $makeappx.FullName bundle /o /bv $msixVersion /d $bundleDir /p $bundle | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "makeappx bundle failed" }

    Write-Host ""
    foreach ($file in $packages + $bundle) {
        $item = Get-Item $file
        "{0,-44} {1,8:N1} MB" -f $item.Name, ($item.Length / 1MB)
    }
    if ($Identity -eq "Sparewise.Local") { Write-Host "Local identity: for trying out only. Pass -Identity, -Publisher and -PublisherName from Partner Center to submit." }
}
finally { Pop-Location }
