[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    $out=Join-Path $root ("artifacts/gate3c/acceptance/"+[guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $out | Out-Null
    dotnet test FabTwin.sln -m:1 --results-directory $out --logger 'trx;LogFileName=backend.trx'
    if($LASTEXITCODE) {throw 'Backend regression failed.'}
    npm.cmd --prefix frontend test | Tee-Object -FilePath (Join-Path $out 'node.log')
    if($LASTEXITCODE) {throw 'Frontend regression failed.'}
    Write-Output $out
} finally {Pop-Location}
