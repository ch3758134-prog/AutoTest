# Publish the two real applications to different Windows directories.
# This creates deployable artifacts; no separate project recipe/TEST is generated.
param([string]$OutputRoot = '')
$ErrorActionPreference = 'Stop'
$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$branch = (& git -C $root branch --show-current).Trim()
if ($LASTEXITCODE -ne 0 -or $branch -ne 'R1') {
    throw "Only R1 may be published. Current branch: $branch"
}
$running = @(
    Get-CimInstance Win32_Process -Filter "Name='AutoTest.Desktop.exe'" -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name='AutoTest.Production.exe'" -ErrorAction SilentlyContinue
)
if ($running.Count -gt 0) {
    throw "Close both applications safely before packaging; active station will not be terminated."
}
if (-not $OutputRoot) { $OutputRoot = Join-Path $root 'HOST\publish\R1' }
$OutputRoot = [System.IO.Path]::GetFullPath($OutputRoot)
$engineering = Join-Path $OutputRoot 'Engineering'
$production = Join-Path $OutputRoot 'Production'
foreach ($entry in @(
    @{ Name = 'Engineering'; Project = 'HOST\src\AutoTest.Desktop\AutoTest.Desktop.csproj'; Destination = $engineering },
    @{ Name = 'Production'; Project = 'HOST\src\AutoTest.Production\AutoTest.Production.csproj'; Destination = $production }
)) {
    Write-Host "Publishing $($entry.Name) separately..."
    & dotnet publish (Join-Path $root $entry.Project) -c Release -r win-x64 --self-contained false -o $entry.Destination
    if ($LASTEXITCODE -ne 0) { throw "$($entry.Name) publish failed; never deploy old output." }
}
if (-not (Test-Path (Join-Path $engineering 'AutoTest.Desktop.exe')) -or
    -not (Test-Path (Join-Path $production 'AutoTest.Production.exe'))) {
    throw "One of the two required executables is missing; publish is incomplete."
}
Write-Host "Two independent applications created:"
Write-Host "  Engineering: $engineering\AutoTest.Desktop.exe"
Write-Host "  Production:  $production\AutoTest.Production.exe"
Write-Host "One physical station is exclusively owned by the first AutoTest application started."
