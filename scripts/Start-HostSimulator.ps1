param([ValidateRange(1024,65535)][int]$HsmsPort=5000)
$ErrorActionPreference='Stop'
if (!(Get-Command py -ErrorAction SilentlyContinue)) {throw 'Install Python 3.10+ with the Windows py launcher.'}
py -3 -B "$PSScriptRoot/host_simulator.py" --port $HsmsPort
if ($LASTEXITCODE) {throw 'Host failed. Check the endpoint and port.'}
