# Quick static gate: web-app ESLint plus the order-service type-check (tests included).
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $root
npm --prefix web-app run lint
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm --prefix order-service run check
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host 'lint gate OK (web eslint + order type-check).' -ForegroundColor Green
