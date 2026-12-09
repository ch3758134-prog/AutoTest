<#
AutoTest R1 - Local Windows Release verification.
Does not connect USB, execute ECU tests, flash firmware or use CI.
Run from any PowerShell directory:
    powershell -ExecutionPolicy Bypass -File F:\AutoTest\Host\Host\verify-release.ps1
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$solution = Join-Path $root 'AutoTest.sln'
if (-not (Test-Path $solution)) {
    throw "Cannot locate AutoTest.sln in $root"
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'Install the .NET 10 Windows SDK before running Release verification.'
}
Push-Location $root
try {
    Write-Host "AutoTest R1 | Restore" -ForegroundColor Cyan
    & dotnet restore $solution
    if ($LASTEXITCODE -ne 0) { throw "Restore failed: $LASTEXITCODE" }

    Write-Host "AutoTest R1 | Build Release" -ForegroundColor Cyan
    & dotnet build $solution -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Release build failed: $LASTEXITCODE" }

    Write-Host "AutoTest R1 | Run software tests" -ForegroundColor Cyan
    & dotnet test $solution -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "Software tests failed: $LASTEXITCODE" }

    $executables = @(
        'src\AutoTest.Desktop\bin\Release\net10.0-windows\AutoTest.Desktop.exe',
        'src\AutoTest.Production\bin\Release\net10.0-windows\AutoTest.Production.exe'
    )
    foreach ($relative in $executables) {
        $path = Join-Path $root $relative
        if (-not (Test-Path $path)) { throw "Missing Release EXE: $path" }
        $hash = (Get-FileHash -Path $path -Algorithm SHA256).Hash
        Write-Host "$relative | SHA256=$hash"
    }
    Write-Host 'Software Release checks completed. Real USB, ECU, FLASH, fixture and UI still require on-site validation.' -ForegroundColor Green
}
finally { Pop-Location }
