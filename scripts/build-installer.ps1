# Builds SvitloWidget-Setup.exe  (one command; needs .NET 10 SDK, installs Inno Setup via winget if missing)
param([switch]$RunTests)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "dotnet not found. Install the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0"
}

function Find-Iscc {
    $c = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    foreach ($p in $c) { if (Test-Path $p) { return $p } }
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

$iscc = Find-Iscc
if (-not $iscc) {
    Write-Host "Inno Setup not found - installing via winget..."
    winget install --id JRSoftware.InnoSetup -e --silent --accept-package-agreements --accept-source-agreements
    $iscc = Find-Iscc
    if (-not $iscc) { throw "Inno Setup is still not found. Install it manually: https://jrsoftware.org/isdl.php" }
}

if ($RunTests) {
    Write-Host "Running tests..."
    dotnet test SvitloWidget.sln -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

$publishDir = Join-Path $root "artifacts\publish\win-x64"
Write-Host "Publishing SvitloWidget.exe..."
dotnet publish src\SvitloWidget.App\SvitloWidget.App.csproj -c Release -p:PublishProfile=win-x64 -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

Write-Host "Building installer..."
# Output goes to a plain local folder (not OneDrive / Cyrillic path) so the file cannot be touched while it is written.
$outDir = Join-Path $env:SystemDrive "SvitloWidget-out"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
Remove-Item (Join-Path $outDir "SvitloWidget-Setup.exe") -Force -ErrorAction SilentlyContinue
& $iscc "/O$outDir" "installer\SvitloWidget.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed." }

$setup = Join-Path $outDir "SvitloWidget-Setup.exe"
Unblock-File $setup -ErrorAction SilentlyContinue
"{0:N1} MB" -f ((Get-Item $setup).Length / 1MB) | Write-Host
Write-Host ""
Write-Host "DONE: $setup" -ForegroundColor Green
explorer.exe (Split-Path $setup)
