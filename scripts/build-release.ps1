param(
    [switch]$BuildInstaller
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $root "src\SvitloWidget.App\SvitloWidget.App.csproj"
$publishDir = Join-Path $root "artifacts\publish\win-x64"

Write-Host "Running unit tests..."
dotnet test (Join-Path $root "SvitloWidget.sln") -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Publishing standalone single-file SvitloWidget.exe..."
dotnet publish $appProject `
    -c Release `
    -p:PublishProfile=win-x64 `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Published: $(Join-Path $publishDir 'SvitloWidget.exe')"

if ($BuildInstaller) {
    $issPath = Join-Path $root "installer\SvitloWidget.iss"
    $iscc = Get-Command iscc -ErrorAction SilentlyContinue
    if (-not $iscc) {
        $defaultIscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        if (Test-Path $defaultIscc) {
            $iscc = Get-Item $defaultIscc
        }
    }

    if (-not $iscc) {
        Write-Warning "Inno Setup (ISCC.exe) not found. Install Inno Setup 6 to build SvitloWidget-Setup.exe."
        exit 0
    }

    & $iscc $issPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
