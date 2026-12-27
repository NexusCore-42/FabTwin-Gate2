param([ValidateRange(1024,65535)][int]$HttpPort=7319,
      [ValidateRange(1024,65535)][int]$HsmsPort=5000,[switch]$WithHost)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    if ($HttpPort -eq $HsmsPort) {throw 'Choose distinct HTTP and HSMS ports.'}
    foreach ($port in @($HttpPort,$HsmsPort)) {
        $probe=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,$port)
        $probe.ExclusiveAddressUse=$true
        try {$probe.Start()} catch {throw "Port $port is unavailable. Choose another port."} finally {$probe.Stop()}
    }
    $local="$root/artifacts/gate3d2-r/sdk"
    if(Test-Path "$local/dotnet.exe") {$env:DOTNET_ROOT=$local;$env:Path="$local;"+$env:Path}
    Get-Command dotnet,npm.cmd -ErrorAction Stop | Out-Null
    if ($WithHost) {Get-Command py -ErrorAction Stop | Out-Null}
    if (!(Test-Path frontend/node_modules/.bin/vite.cmd)) {
        npm.cmd --prefix frontend ci
        if($LASTEXITCODE){throw 'Frontend install failed'}
    }
    npm.cmd --prefix frontend run build
    if($LASTEXITCODE){throw 'Frontend build failed'}
    dotnet build src/FabTwin.Server -c Release -m:1
    if($LASTEXITCODE){throw 'Server build failed'}
    New-Item -ItemType Directory -Force -Path 'artifacts/gate5a' | Out-Null
    $out="artifacts/gate5a/run-$([Guid]::NewGuid().ToString('N'))"
    Copy-Item src/FabTwin.Server/bin/Release/net10.0 $out -Recurse
    $url="http://127.0.0.1:$HttpPort"
    $server=Start-Process dotnet -ArgumentList @("$out/FabTwin.Server.dll",'--port',$HttpPort,'--root',"`"$root`"") -WindowStyle Hidden -PassThru -RedirectStandardOutput "$out/server.log" -RedirectStandardError "$out/server.err"
    try {
        $ready=$false
        for($i=0;$i -lt 150;$i++){
            if($server.HasExited){break}
            try { $health=Invoke-RestMethod "$url/api/health" -TimeoutSec 2
                if($health.pid -eq $server.Id){$ready=$true;break}
            } catch {Start-Sleep -Milliseconds 200}
        }
        if(!$ready){throw "Startup failed. Check $out/server.err"}
        $session=Invoke-RestMethod "$url/api/sessions" -Method Post -ContentType application/json -Body '{"scenarioId":"protocol"}'
        Invoke-RestMethod "$url/api/sessions/$($session.id)/protocol/start" -Method Post -ContentType application/json -Body (@{port=$HsmsPort}|ConvertTo-Json) | Out-Null
    } catch {
        if(!$server.HasExited){$server.Kill()}
        throw
    }
    Write-Host "Open $url/live#$($session.id)  > Communication"
    Write-Host "HSMS-SS passive 127.0.0.1:$HsmsPort / session 1 / etch-a"
    Write-Host "Host: pwsh -NoProfile -File scripts/Start-HostSimulator.ps1 -HsmsPort $HsmsPort"
    Write-Host "Stop: Invoke-RestMethod -Method Post '$url/api/shutdown' -ContentType application/json -Body '{`"pid`":$($server.Id)}'"
    if ($WithHost) { & "$PSScriptRoot/Start-HostSimulator.ps1" -HsmsPort $HsmsPort }
} finally {Pop-Location}
