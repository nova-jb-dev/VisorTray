param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipTests,
    [switch]$BuildInstaller,
    [switch]$Run
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$TestProject = Join-Path $RepoRoot "tests\VisorTray.Tests\VisorTray.Tests.csproj"
$AppProject = Join-Path $RepoRoot "src\VisorTray\VisorTray.csproj"
$PublishDir = Join-Path $RepoRoot "publish\win-x64"
$InstallerScript = Join-Path $RepoRoot "installer\VisorTray.iss"

Write-Host "==> VisorTray Local Build ($Configuration)" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host "`n[1/3] Running unit tests..." -ForegroundColor Yellow
    dotnet test $TestProject -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE."
    }
}

Write-Host "`n[2/3] Publishing self-contained single-file win-x64 executable..." -ForegroundColor Yellow
dotnet publish $AppProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o $PublishDir `
    --nologo

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$ExePath = Join-Path $PublishDir "VisorTray.exe"
if (-not (Test-Path $ExePath)) {
    throw "Expected output executable not found at $ExePath"
}

$ExeSizeMb = [Math]::Round((Get-Item $ExePath).Length / 1MB, 2)
Write-Host "    Published: $ExePath ($ExeSizeMb MB)" -ForegroundColor Green

if ($BuildInstaller) {
    Write-Host "`n[3/3] Building Inno Setup installer..." -ForegroundColor Yellow
    $isccCandidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:LocalAppData\Programs\Inno Setup 6\ISCC.exe"
    )
    $iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) {
        throw "Inno Setup 6 (ISCC.exe) not found. Install Inno Setup 6 or run without -BuildInstaller."
    }

    & $iscc $InstallerScript
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup build failed with exit code $LASTEXITCODE."
    }
    Write-Host "    Installer built in: $(Join-Path $RepoRoot 'publish\installer')" -ForegroundColor Green
}

Write-Host "`nBuild completed successfully." -ForegroundColor Cyan

if ($Run) {
    Write-Host "Launching $ExePath ..." -ForegroundColor Cyan
    Start-Process -FilePath $ExePath
}
