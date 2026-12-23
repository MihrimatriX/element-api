# The full quality gate. Always runs: tracked-file hygiene, web lint/test/build, order-service
# build/check/test, all .NET builds, unit tests and npm audits. Heavier suites are opt-in:
#   -Integration  Docker-based .NET integration tests
#   -Live         checks against an already-running local stack (saga, scientific API, e2e, smoke, platform)
#   -Browser      Playwright browser tests
#   -Recovery     PostgreSQL backup/restore rehearsal
param(
    [string]$Configuration = 'Review',
    [switch]$Integration,
    [switch]$Live,
    [switch]$Browser,
    [switch]$Recovery,
    [string]$WebBase = 'http://localhost:6241'
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path

# Runs a native command and turns a non-zero exit code into a terminating error.
function Invoke-Checked([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed (exit $LASTEXITCODE)." }
}

# test-unit.ps1 and the live checks change these variables; restore them for the caller's shell.
$savedDotnet = $env:DOTNET_ROOT
$savedDotnetX64 = $env:DOTNET_ROOT_X64
$savedWebBase = $env:WEB_BASE
Push-Location $root
try {
    # Keep generated files and local secrets out of future commits.
    $trackedFiles = @(git ls-files)
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect tracked files.' }
    $generatedFiles = @($trackedFiles | Where-Object { $_ -match '/(bin|obj|dist|target|node_modules)/' -or $_ -match '(^|/)\.env$' })
    if ($generatedFiles.Count) { throw "$($generatedFiles.Count) generated or local environment files are tracked by Git." }

    Invoke-Checked npm @('--prefix', 'web-app', 'run', 'lint')
    Invoke-Checked npm @('--prefix', 'web-app', 'test')
    Invoke-Checked npm @('--prefix', 'web-app', 'run', 'build')
    Invoke-Checked npm @('--prefix', 'order-service', 'run', 'build')
    Invoke-Checked npm @('--prefix', 'order-service', 'run', 'check')
    Invoke-Checked npm @('--prefix', 'order-service', 'test')
    & ./deploy/scripts/build-all.ps1 -Configuration $Configuration
    & ./deploy/scripts/test-unit.ps1 -Configuration $Configuration
    if ($Browser) {
        Invoke-Checked npm @('--prefix', 'web-app', 'run', 'test:e2e')
        Invoke-Checked npm @('--prefix', 'web-app', 'run', 'test:e2e:auth')
    }
    # Audit what ships. Advisories in lint/build tooling have no in-range fix for months at a time
    # and would keep this gate red without anything being wrong with the deployed code.
    Invoke-Checked npm @('--prefix', 'web-app', 'audit', '--omit=dev')
    Invoke-Checked npm @('--prefix', 'order-service', 'audit', '--omit=dev')

    if ($Integration) {
        foreach ($project in 'Element.Services.IntegrationTests', 'Element.Compound.Tests') {
            Invoke-Checked dotnet @('test', "deploy/tests/$project", '-c', $Configuration, '--no-build', '--filter', 'Category=Integration', '--verbosity', 'minimal')
        }
    }
    if ($Live) {
        & ./deploy/scripts/test-saga.ps1
        Invoke-Checked node @('deploy/scripts/test-scientific-api.mjs')
        Invoke-Checked node @('deploy/scripts/test-e2e.mjs')
        Invoke-Checked pwsh @('-NoProfile', '-File', './deploy/scripts/test-smoke.ps1', '-WebBase', $WebBase)
        $env:WEB_BASE = $WebBase
        Invoke-Checked node @('deploy/scripts/test-platform.mjs')
        Invoke-Checked npm @('--prefix', 'web-app', 'run', 'test:e2e:live')
    }
    if ($Recovery) { Invoke-Checked node @('deploy/scripts/test-backup-restore.mjs') }
    Write-Host 'All selected checks passed. Integration and live checks run only when their switches are supplied.' -ForegroundColor Green
} finally {
    Pop-Location
    $env:DOTNET_ROOT = $savedDotnet
    $env:DOTNET_ROOT_X64 = $savedDotnetX64
    $env:WEB_BASE = $savedWebBase
}
