[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",

    [string]$Version = "",

    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

if ([System.Environment]::OSVersion.Platform -ne [System.PlatformID]::Win32NT) {
    throw "Run build-installer.ps1 on Windows. PBrowser uses WinUI 3 build tools that cannot run on Linux."
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "The .NET SDK (dotnet) was not found on PATH. Install the .NET 10 SDK from https://dotnet.microsoft.com/download."
}

$versionArgs = @()
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $versionArgs += "-p:Version=$Version"
}

if (-not $SkipTests) {
    Write-Host "Running Core tests..."
    & dotnet test "tests\PBrowser.Core.Tests\PBrowser.Core.Tests.csproj" --nologo -v:minimal
    if ($LASTEXITCODE -ne 0) { throw "Core tests failed." }
}

$publishDir = Join-Path $root "artifacts\publish\PBrowser"
$payloadDir = Join-Path $root "src\PBrowser.Setup\Payload"
$payloadZip = Join-Path $payloadDir "pbrowser.zip"
$setupOut = Join-Path $root "artifacts\setup"

foreach ($dir in @($publishDir, $setupOut)) {
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
}
New-Item -ItemType Directory -Force -Path $publishDir, $payloadDir, $setupOut | Out-Null

# Remove intermediate output so the apphost EXEs are created again with the
# current application icon (Assets\PBrowser.ico), even when this source folder
# was built before.
foreach ($objDir in @("src\PBrowser\obj", "src\PBrowser.Setup\obj")) {
    $fullObjDir = Join-Path $root $objDir
    if (Test-Path $fullObjDir) { Remove-Item -Recurse -Force $fullObjDir }
}

Write-Host "Publishing PBrowser ($Configuration, win-x64)..."
& dotnet publish "src\PBrowser\PBrowser.csproj" -c $Configuration -r win-x64 --self-contained true -p:Platform=x64 -p:DebugType=none -p:DebugSymbols=false @versionArgs -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "PBrowser publish failed." }
foreach ($requiredFile in @("PBrowser.exe", "PBrowser.dll", "PBrowser.runtimeconfig.json", "Microsoft.ui.xaml.dll", "Assets\PBrowser.ico")) {
    if (-not (Test-Path (Join-Path $publishDir $requiredFile))) { throw "PBrowser publish is incomplete: $requiredFile is missing." }
}
$iconInfo = Get-Item (Join-Path $publishDir "Assets\PBrowser.ico")
Write-Host "Payload includes the app icon: $($iconInfo.FullName) ($($iconInfo.Length) bytes)."
$appPri = Get-ChildItem -Path $publishDir -Filter "*.pri" -File | Where-Object { $_.Name -eq "PBrowser.pri" -or $_.Name -eq "resources.pri" }
if (-not $appPri) { throw "PBrowser publish is incomplete: PBrowser.pri (or resources.pri) is missing. The published app cannot start without this PRI file." }
Write-Host "Payload includes $($appPri[0].Name)."

try {
    Write-Host "Packing the installer payload..."
    if (Test-Path $payloadZip) { Remove-Item -Force $payloadZip }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($publishDir, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host "Publishing the Mica installer..."
    & dotnet publish "src\PBrowser.Setup\PBrowser.Setup.csproj" -c $Configuration -r win-x64 --self-contained true -p:Platform=x64 -p:DebugType=none -p:DebugSymbols=false @versionArgs -o $setupOut
    if ($LASTEXITCODE -ne 0) { throw "Installer publish failed." }

    $setupExe = Join-Path $setupOut "PBrowserSetup.exe"
    if (-not (Test-Path $setupExe)) { throw "PBrowserSetup.exe was not produced." }

    $artifactName = if ([string]::IsNullOrWhiteSpace($Version)) { "PBrowserSetup-win-x64.exe" } else { "PBrowserSetup-$Version-win-x64.exe" }
    $artifactPath = Join-Path $root ("artifacts\" + $artifactName)
    Copy-Item -Force $setupExe $artifactPath

    $hash = (Get-FileHash -Path $artifactPath -Algorithm SHA256).Hash
    $sizeMb = [math]::Round((Get-Item $artifactPath).Length / 1MB, 1)
    Write-Host ""
    Write-Host "Installer ready: $artifactPath"
    Write-Host "Size: $sizeMb MB"
    Write-Host "SHA256: $hash"
}
finally {
    if (Test-Path $payloadZip) { Remove-Item -Force $payloadZip }
    if (Test-Path $payloadDir) { Remove-Item -Recurse -Force $payloadDir }
}
