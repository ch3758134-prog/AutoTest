<#
AutoTest R1 Windows release gate; no CI and no synthetic hardware PASS.
Run from the latest pulled HOST directory:
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\verify-release.ps1
Logs: %LOCALAPPDATA%\AutoTest\logs\release-validation
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw 'This release gate must run on Windows with .NET 10 Desktop SDK.'
}
$root = $PSScriptRoot
$solution = Join-Path $root 'AutoTest.sln'
if (-not (Test-Path -LiteralPath $solution)) {
    throw "Missing AutoTest.sln in $root"
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'Install .NET SDK 10.0.400 or a later compatible 10.0 patch.'
}
# Respect the single configured log output root; never silently fall back.
$local = [Environment]::GetFolderPath('LocalApplicationData')
$configPath = Join-Path $local 'AutoTest\settings\data-storage.json'
$dataRoot = Join-Path $local 'AutoTest\records'
if (Test-Path -LiteralPath $configPath) {
    $setting = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace($setting.Directory)) {
        throw 'Invalid data-storage.json: Directory is empty.'
    }
    $dataRoot = [System.IO.Path]::GetFullPath(
        [Environment]::ExpandEnvironmentVariables($setting.Directory.Trim()))
}
$logDirectory = Join-Path $dataRoot 'logs\release-validation'
New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
$logPath = Join-Path $logDirectory ("R1-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.txt')
$transcriptStarted = $false
try {
    Start-Transcript -Path $logPath -ErrorAction Stop | Out-Null
    $transcriptStarted = $true
    Push-Location $root
    try {
        Write-Host 'AutoTest R1 / Whole-codebase consistency' -ForegroundColor Cyan
        & (Join-Path $root 'tools\Check-ProductConsistency.ps1')
        if ($LASTEXITCODE -ne 0) {
            throw "Full-source product consistency audit failed: $LASTEXITCODE"
        }

        Write-Host 'AutoTest R1 / SDK' -ForegroundColor Cyan
        & dotnet --version
        if ($LASTEXITCODE -ne 0) { throw "SDK selection failed. Check HOST/global.json." }

        Write-Host 'AutoTest R1 / Restore' -ForegroundColor Cyan
        & dotnet restore $solution
        if ($LASTEXITCODE -ne 0) { throw "NuGet restore failed: $LASTEXITCODE" }

        Write-Host 'AutoTest R1 / Release build' -ForegroundColor Cyan
        & dotnet build $solution -c Release --no-restore
        if ($LASTEXITCODE -ne 0) { throw "Release build failed: $LASTEXITCODE" }

        Write-Host 'AutoTest R1 / Automated tests' -ForegroundColor Cyan
        & dotnet test $solution -c Release --no-build
        if ($LASTEXITCODE -ne 0) { throw "Automated tests failed: $LASTEXITCODE" }

        $apps = @(
            'src\AutoTest.Desktop\bin\Release\net10.0-windows\AutoTest.Desktop.exe',
            'src\AutoTest.Production\bin\Release\net10.0-windows\AutoTest.Production.exe'
        )
        foreach ($relative in $apps) {
            $exe = Join-Path $root $relative
            if (-not (Test-Path -LiteralPath $exe)) {
                throw "Missing required Release application: $exe"
            }
            Write-Host ("EXE " + $exe)
            Write-Host ("SHA256 " + (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash)
        }

        Write-Host 'PASS: software build, automated tests and both Release EXEs.' -ForegroundColor Green
        Write-Host 'Physical USB/CAN, scanner, fixture, IGN, FLASH and ECU verification remain field tests.' -ForegroundColor Yellow
    }
    finally {
        Pop-Location
    }
}
finally {
    if ($transcriptStarted) { Stop-Transcript | Out-Null }
    Write-Host ("Verification log: " + $logPath)
}
