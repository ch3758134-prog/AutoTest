# Build and launch ONLY the standalone production application on Windows.
# Never start an old EXE after a build failure or kill a running station.
param()
$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$project = Join-Path $root 'HOST\src\AutoTest.Production\AutoTest.Production.csproj'
$exe = Join-Path $root 'HOST\src\AutoTest.Production\bin\Release\net10.0-windows\AutoTest.Production.exe'

if (-not (Test-Path -LiteralPath $project)) {
    throw "Cannot find production project: $project"
}
$branch = (& git -C $root branch --show-current).Trim()
if ($LASTEXITCODE -ne 0 -or $branch -ne 'R1') {
    throw "This production launcher only supports R1. Current branch: $branch"
}

$running = @(
    Get-CimInstance Win32_Process -Filter "Name='AutoTest.Desktop.exe'" -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name='AutoTest.Production.exe'" -ErrorAction SilentlyContinue
)
if ($running.Count -gt 0) {
    $running | ForEach-Object { Write-Host "$($_.ProcessId): $($_.ExecutablePath)" }
    throw "Station is owned by another AutoTest process. Finish real output/fixture cleanup and exit normally; never force kill."
}

$head = (& git -C $root rev-parse --short=12 HEAD).Trim()
Write-Host "Building R1 PRODUCTION source HEAD: $head"
Push-Location $root
try {
    & dotnet build $project -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed: old production binaries will not be started."
    }
}
finally { Pop-Location }

if (-not (Test-Path -LiteralPath $exe)) {
    throw "Build completed but production executable is missing: $exe"
}
$file = Get-Item -LiteralPath $exe
Write-Host "Launching real standalone PRODUCTION executable:"
Write-Host "  $($file.FullName)"
Write-Host "  Git source: $head"
$started = Start-Process -FilePath $file.FullName -WorkingDirectory $file.DirectoryName -PassThru
Write-Host "  PID: $($started.Id)"
