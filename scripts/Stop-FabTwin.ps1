[CmdletBinding()]
param([ValidateRange(1024,65535)][int]$Port=7319)
$ErrorActionPreference='Stop'
$pidFile=Join-Path (Split-Path $PSScriptRoot -Parent) "artifacts/gate3c/service/$Port.pid"
$expected=[int](Get-Content -LiteralPath $pidFile)
$health=Invoke-RestMethod "http://127.0.0.1:$Port/api/health"
if ($health.service -ne 'FabTwin.Server' -or $health.pid -ne $expected) {throw 'Refusing to stop a different service.'}
Invoke-RestMethod "http://127.0.0.1:$Port/api/shutdown" -Method Post -ContentType application/json -Body (@{pid=$expected}|ConvertTo-Json)
Wait-Process -Id $expected -Timeout 20 -ErrorAction SilentlyContinue
if (Get-Process -Id $expected -ErrorAction SilentlyContinue) {throw 'Shutdown still pending.'}
