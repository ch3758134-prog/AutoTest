# AutoTest R1 - local Windows validation (no CI, no device simulation).
# Run in PowerShell from any folder. Does not open USB or execute an ECU test.
[CmdletBinding()]
param(
    [switch]$Publish,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$hostRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$src = Join-Path $hostRoot "src"
$test = Join-Path $hostRoot "tests\AutoTest.Desktop.Tests\AutoTest.Desktop.Tests.csproj"
$desktop = Join-Path $src "AutoTest.Desktop\AutoTest.Desktop.csproj"
$production = Join-Path $src "AutoTest.Production\AutoTest.Production.csproj"
$reportRoot = Join-Path $hostRoot "artifacts\professional-ui-check"
New-Item -ItemType Directory -Path $reportRoot -Force | Out-Null

function Invoke-Checked([string]$name, [string[]]$arguments) {
    $path = Join-Path $reportRoot "$name.log"
    Write-Host "[$name] $($arguments -join ' ')"
    & dotnet @arguments 2>&1 | Tee-Object -FilePath $path
    if ($LASTEXITCODE -ne 0) {
        throw "$name failed ($LASTEXITCODE). See $path."
    }
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -eq $dotnet) {
    throw "dotnet not found; install .NET 10 SDK on your Windows development machine."
}
$license = Join-Path $env:LOCALAPPDATA "AutoTest\syncfusion-license.txt"
if (-not $env:SYNCFUSION_LICENSE_KEY -and -not (Test-Path $license)) {
    Write-Warning ("Syncfusion Community key is not configured. Save it to " +
        $license + " or set SYNCFUSION_LICENSE_KEY locally; never commit it.")
}
try {
    Push-Location $hostRoot
    Invoke-Checked "sdk" @("--info")
    Invoke-Checked "restore" @("restore", "AutoTest.sln")
    Invoke-Checked "desktop" @("build", $desktop, "-c", $Configuration, "--no-restore")
    Invoke-Checked "production" @("build", $production, "-c", $Configuration, "--no-restore")
    Invoke-Checked "desktop-tests" @("test", $test, "-c", $Configuration, "--no-restore")
    if ($Publish) {
        Invoke-Checked "desktop-publish" @("publish", $desktop, "-c", $Configuration,
            "--no-restore", "-o", (Join-Path $reportRoot "desktop"))
        Invoke-Checked "production-publish" @("publish", $production, "-c", $Configuration,
            "--no-restore", "-o", (Join-Path $reportRoot "production"))
    }
    Write-Host "Local build and source tests completed. Physical USB/CAN/ECU/KEY" -ForegroundColor Green
    Write-Host "validation and GUI/DPI acceptance must still be performed on the real bench."
}
finally {
    Pop-Location
}
