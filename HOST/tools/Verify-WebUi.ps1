param(
    [ValidateSet('Setup','Quick','Full')][string]$Scope = 'Quick',
    [string]$Area = 'UX2'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$hostRoot = Join-Path $root 'HOST'
$web = Join-Path $hostRoot 'web'
$previousHostRoot = $env:AUTOTEST_HOST_ROOT
$env:AUTOTEST_HOST_ROOT = $hostRoot
$log = Join-Path ([IO.Path]::GetTempPath()) ('AutoTest-WebUi-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($log) | Out-Null
$script:step = 0
function Invoke-VerificationCommand {
    param([string]$Directory, [string]$Executable, [string[]]$Arguments)
    $script:step++
    $file = Join-Path $log ('{0:D2}-{1}.log' -f $script:step, $Executable)
    Write-Host "Running $Executable $($Arguments -join ' ')"
    Push-Location $Directory
    try {
        & $Executable @Arguments 2>&1 | Tee-Object -FilePath $file
        $code = $LASTEXITCODE
        if ($code -ne 0) { throw "$Executable exited with $code. Log: $file" }
    } finally { Pop-Location }
}
try {
    Invoke-VerificationCommand $root git @('status','--short')
    Invoke-VerificationCommand $root git @('rev-parse','HEAD')
    Invoke-VerificationCommand $web node @('--version')
    Invoke-VerificationCommand $web npm @('--version')
    Invoke-VerificationCommand $hostRoot dotnet @('--version')
    if ($Scope -in @('Setup','Full')) {
        Invoke-VerificationCommand $web npm @('ci')
        if (-not $env:AUTOTEST_HEADLESS_CHROMIUM) {
            Invoke-VerificationCommand $web npm @('exec','--offline','--','playwright','install','chromium')
        }
        Invoke-VerificationCommand $hostRoot dotnet @('restore','AutoTest.sln')
        Invoke-VerificationCommand $hostRoot dotnet @('restore','tests/AutoTest.UiDriver/AutoTest.UiDriver.csproj')
    }
    Invoke-VerificationCommand $web npm @('run','typecheck')
    Invoke-VerificationCommand $web npm @('run','test:unit')
    Invoke-VerificationCommand $web npm @('run','build')
    if ($Scope -eq 'Setup') {
        Invoke-VerificationCommand $hostRoot dotnet @('build','tests/AutoTest.UiDriver/AutoTest.UiDriver.csproj','-c','Release')
    } elseif ($Scope -eq 'Quick') {
        Invoke-VerificationCommand $web npm @('run','test:e2e','--','--grep',"$Area|contract|layout")
        Invoke-VerificationCommand $hostRoot dotnet @('build','src/AutoTest.Desktop/AutoTest.Desktop.csproj','-c','Release','--artifacts-path',(Join-Path $log 'build'))
    } else {
        Invoke-VerificationCommand $web npm @('run','test:e2e')
        Invoke-VerificationCommand $web npm @('run','test:perf')
        Invoke-VerificationCommand $hostRoot dotnet @('build','AutoTest.sln','-c','Release','--artifacts-path',(Join-Path $log 'build'))
        Invoke-VerificationCommand $hostRoot dotnet @('test','AutoTest.sln','-c','Release','--no-build','--no-restore','--artifacts-path',(Join-Path $log 'build'))
    }
    Write-Host "Verification completed. Logs: $log"
} catch {
    Write-Error $_ -ErrorAction Continue
    Write-Host "Verification failed. Logs: $log"
    exit 1
} finally {
    $env:AUTOTEST_HOST_ROOT = $previousHostRoot
}
