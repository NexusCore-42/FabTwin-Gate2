[CmdletBinding()]
param([ValidateRange(1024,65535)][int]$Port=7319,[switch]$SkipBuild)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$base="http://127.0.0.1:$Port"
$folder=Join-Path $root 'artifacts/gate3c/service'
New-Item $folder -ItemType Directory -Force | Out-Null
$pidFile=Join-Path $folder "$Port.pid"
function Read-FabHealth {
    try { Invoke-RestMethod "$base/api/health" -TimeoutSec 2 } catch { $null }
}
function Show-FabStatus {
    Write-Output "Live Studio   $base/live"
    Write-Output "Archive       $base/#/workspace"
    Write-Output "Logs          $folder"
}
if ((Read-FabHealth).service -eq 'FabTwin.Server') { Show-FabStatus; return }
Push-Location $root
try {
    Get-Command dotnet,node,npm.cmd | Out-Null
    if (!$SkipBuild) {
        if (!(Test-Path frontend/node_modules/.bin/vite.cmd)) {
            npm.cmd --prefix frontend ci
            if ($LASTEXITCODE) { throw 'Frontend dependencies could not be installed.' }
        }
        npm.cmd --prefix frontend run build
        if ($LASTEXITCODE) { throw 'Studio build failed.' }
        dotnet build src/FabTwin.Server -c Release -m:1
        if ($LASTEXITCODE) { throw 'Server build failed.' }
    }
    $dll=Join-Path $root 'src/FabTwin.Server/bin/Release/net11.0/FabTwin.Server.dll'
    if (!(Test-Path $dll) -or !(Test-Path frontend/dist/index.html)) {throw 'Build both components first.'}
    $log=Join-Path $folder ("$Port-"+[guid]::NewGuid().ToString('N'))
    $service=Start-Process dotnet -ArgumentList @('"{0}" --port {1}' -f $dll,$Port) -WorkingDirectory $root -WindowStyle Hidden -PassThru -RedirectStandardOutput "$log.log" -RedirectStandardError "$log.err"
    $end=(Get-Date).AddMinutes(2)
    do {
        Start-Sleep -Milliseconds 250
        if ($service.HasExited) { throw "Startup failed. Inspect $log.log and $log.err. Check TCP port $Port." }
        $health=Read-FabHealth
        if ($health.service -eq 'FabTwin.Server' -and $health.pid -eq $service.Id) {
            Set-Content $pidFile $service.Id
            Show-FabStatus
            return
        }
    } while ((Get-Date) -lt $end)
    throw "Service not ready. Inspect $log.log"
} finally { Pop-Location }
