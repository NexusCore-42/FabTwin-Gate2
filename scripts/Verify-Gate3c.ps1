[CmdletBinding()]
param([ValidateRange(1024,65535)][int]$Port=7319,[switch]$IncludeSix)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $out=Join-Path $root ("artifacts/gate3c/acceptance/"+[guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $out | Out-Null
    & "$PSScriptRoot/Start-FabTwin.ps1" -Port $Port
    $cli='src/FabTwin.Server/bin/Release/net10.0/FabTwin.Cli.dll'
    dotnet $cli gate3b-run scenarios/acceptance/gate3b_single_lot.yaml "$out/cli.jsonl" --report-dir "$out/cli" > "$out/cli.stdout"
    if ($LASTEXITCODE) {throw 'CLI baseline failed.'}
    node scripts/LiveChecks.mjs $Port "$out/api"
    if ($LASTEXITCODE) {throw 'Session checks failed.'}
    node scripts/Measure-Live.mjs $Port "$out/latency.json"
    if ($LASTEXITCODE) {throw 'Live notification checks failed.'}
    node frontend/scripts/live-network.mjs $Port "$out/network"
    if ($LASTEXITCODE) {throw 'Reconnect failed.'}
    node scripts/Compare-LiveEvidence.mjs $out "$out/network/browser.json"
    if ($LASTEXITCODE) {throw 'Journal, state or KPI mismatch.'}
    node frontend/scripts/live-browser.mjs $Port "$out/live"
    if ($LASTEXITCODE) {throw 'Live Studio browser checks failed.'}
    node frontend/scripts/browser-smoke.mjs --url "http://127.0.0.1:$Port/" --output "$out/archive"
    if ($LASTEXITCODE) {throw 'Archive browser checks failed.'}
    if ($IncludeSix) {
        node scripts/LiveChecks.mjs $Port "$out/production" six
        if ($LASTEXITCODE) {throw 'Six-lot manufacturing verification failed.'}
        $run = Get-Content "$out/production/six.json" -Raw | ConvertFrom-Json
        dotnet $cli gate3b-replay "artifacts/gate3c/sessions/$($run.id)/events.jsonl" --report-dir "$out/production/replay" > "$out/production/replay.stdout"
        if ($LASTEXITCODE) {throw 'Six-lot replay failed.'}
        node scripts/Compare-Six.mjs "$out/production"
        if ($LASTEXITCODE) {throw 'Six-lot replay mismatch.'}
    }
    Write-Output $out
} finally {Pop-Location }
