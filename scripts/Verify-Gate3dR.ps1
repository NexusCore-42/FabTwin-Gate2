[CmdletBinding()]
param([ValidateRange(1024,65535)][int]$Port=7461,[string]$OutputDirectory,
    [switch]$IncludeBrowser,[switch]$IncludeSix,[switch]$IncludePerformance,[switch]$IncludeLongRun,[switch]$IncludeHistory,[switch]$SkipBuild,[switch]$ClusterReview)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$OutputDirectory){$OutputDirectory=Join-Path $root 'artifacts/gate3d-r1'}
$out=(New-Item -ItemType Directory -Path (Join-Path $OutputDirectory ([guid]::NewGuid().ToString('N')))).FullName
Write-Host $out
$base="http://127.0.0.1:$Port/api"
$server=$null
$started=[DateTime]::UtcNow.ToString('o')
$results=[ordered]@{}
$exits=[ordered]@{}
foreach($key in 'manifest','review','chamber','e10','admission','cluster','crossTool','boundaries','integrity','recovery','interlocks','classification','history','historySix','terminal','layouts','isolation','restore','backend','frontend','tests','node','service','faults','invariants','replay','live','browserAB','browserBA','interior','geometry','language','network','performance','full','six','replaySix','compareSix','shutdown'){
    $results[$key]='NOT RUN'
}
function Invoke-Verification([string]$name,[scriptblock]$step) {
    $results[$name]='FAIL'
    "$([DateTime]::UtcNow.ToString('o')) $name started"|Add-Content "$out/progress.log"
    Write-Host $name
    $global:LASTEXITCODE=0
    try { & $step *> "$out/$name.log" } finally { $exits[$name]=$LASTEXITCODE }
    if ($LASTEXITCODE -ne 0) {throw "$name exited $LASTEXITCODE"}
    $results[$name]='PASS'
    "$([DateTime]::UtcNow.ToString('o')) $name PASS"|Add-Content "$out/progress.log"
}
$failed=$false
Push-Location $root
try {
    $cli='src/FabTwin.Server/bin/Release/net10.0/FabTwin.Cli.dll'
    $dll='src/FabTwin.Server/bin/Release/net10.0/FabTwin.Server.dll'
    $results.service='BLOCKED'
    if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains $Port) {throw "Port $Port occupied"}
    if($ClusterReview){
        $env:FABTWIN_CANDIDATE='Gate 3D.2-R RC01'
        git status -uall --short > "$out/git-status.txt"
        dotnet --info > "$out/environment.txt"
        node --version >> "$out/environment.txt"
        npm.cmd --version >> "$out/environment.txt"
        node scripts/CandidateR1.mjs "$out/pre-build.json" . . source
        if($LASTEXITCODE){throw 'Missing sources'}
    }
    if(!$SkipBuild){
        Invoke-Verification restore {dotnet restore FabTwin.sln}
        Invoke-Verification backend {dotnet build FabTwin.sln -c Release --no-restore -m:1}
        Invoke-Verification frontend {npm.cmd --prefix frontend run build}
    }
    Invoke-Verification manifest {node scripts/CandidateR1.mjs "$out/candidate-manifest.json"}
    Invoke-Verification tests {dotnet test FabTwin.sln -c Release --no-build -m:1 --logger "trx;LogFileName=results.trx" --results-directory $out}
    $counts=([xml](Get-Content "$out/results.trx" -Raw)).TestRun.ResultSummary.Counters
    if(!$counts -or [int]$counts.total -le 0 -or $counts.total -ne $counts.passed){
        $results.tests='FAIL'
        throw 'Incomplete backend test run'
    }
    if($ClusterReview){
        Invoke-Verification review {
            $cases=([xml](Get-Content "$out/results.trx" -Raw)).TestRun.Results.UnitTestResult
            $matrix=[ordered]@{}
            foreach($name in 'GateAudit','ChamberAudit','FaultPreservesCustodyUntilVerifiedAndRestoresExactly','StageInvariants','TransferTopology','RecoveryConsistency','LastBlockerResumesOnlyOnce','DurationBoundary'){
                $hits=@($cases|Where-Object {$_.testName.Contains(".$name(") -or $_.testName.EndsWith(".$name")})
                $matrix[$name]=$hits.Count
                if(!$hits.Count -or @($hits|Where-Object outcome -ne 'Passed').Count){throw "Missing or failed test $name"}
            }
            if($matrix.GateAudit -ne 10 -or $matrix.ChamberAudit -ne 9 -or $matrix.FaultPreservesCustodyUntilVerifiedAndRestoresExactly -ne 9){throw 'Incomplete original matrix'}
            $matrix|ConvertTo-Json > "$out/matrix.json"
            if((Get-Content "$out/pre-build.json" -Raw|ConvertFrom-Json).sourceHash -ne (Get-Content "$out/candidate-manifest.json" -Raw|ConvertFrom-Json).sourceHash){throw 'Build changed source'}
        }
    }
    Invoke-Verification chamber {dotnet test tests/FabTwin.Tests -c Release --no-build -m:1 --filter FullyQualifiedName~ChamberRecoveryTests}
    Invoke-Verification e10 {dotnet test tests/FabTwin.Tests -c Release --no-build -m:1 --filter "FullyQualifiedName~HostBoundaryTests|FullyQualifiedName~LiveOperationsTests|FullyQualifiedName~FleetReadinessTests"}
    Invoke-Verification node {npm.cmd --prefix frontend test}
    $server=Start-Process dotnet -ArgumentList @($dll,'--port',$Port,'--root',('"' + $root + '"')) -WorkingDirectory $root -PassThru -WindowStyle Hidden -RedirectStandardOutput "$out/server.log" -RedirectStandardError "$out/server.err"
    $health=$null
    for($i=0;$i -lt 80 -and !$server.HasExited;$i++){
        try {$health=Invoke-RestMethod -NoProxy "$base/health" -TimeoutSec 2;break} catch {Start-Sleep -Milliseconds 250}
    }
    if(!$health -or $health.pid -ne $server.Id -or $health.service -ne 'FabTwin.Server' -or
        $health.apiRevision -ne '3d-r1.2' -or !$health.buildId){throw 'Invalid process or API build'}
    $health|ConvertTo-Json > "$out/service.json"
    $results.service='PASS'
    Invoke-Verification recovery {node scripts/RecoveryR1.mjs $Port $out}
    Invoke-Verification admission {node scripts/AdmissionRC02.mjs $Port $out}
    Invoke-Verification interlocks {node scripts/InterlocksR1.mjs $Port $out}
    Invoke-Verification classification {node scripts/ProductionR1.mjs $Port $out}
    if($IncludeHistory){
        $small=(Get-Content "$out/entries.json" -Raw|ConvertFrom-Json)[0].run
        Invoke-Verification history {node scripts/HistoryR1.mjs $Port "$out/small" $small}
    }
    Invoke-Verification faults {node scripts/FaultChecks.mjs $Port $out}
    if($IncludeHistory){Invoke-Verification boundaries {node scripts/BoundariesRC02.mjs $Port $out}}
    Invoke-Verification invariants {node scripts/Check-EquipmentEvidence.mjs $Port "$out/evidence"}
    Invoke-Verification replay {node scripts/Verify-Gate3d.mjs $Port}
    Invoke-Verification live {node scripts/LiveChecks.mjs $Port "$out/live"}
    if($IncludeBrowser){
        Invoke-Verification cluster {node frontend/scripts/cluster.mjs $Port "$out/cluster"}
        Invoke-Verification crossTool {node frontend/scripts/cross-tool.mjs $Port "$out/cross"}
        Invoke-Verification isolation {node frontend/scripts/scene-isolation.mjs $Port "$out/isolation"}
        Invoke-Verification layouts {node frontend/scripts/live-browser.mjs $Port "$out/layouts"}
        Invoke-Verification browserAB {node frontend/scripts/fault-center.mjs $Port "$out/AB" AB}
        Invoke-Verification browserBA {node frontend/scripts/fault-center.mjs $Port "$out/BA" BA}
        Invoke-Verification interior {node frontend/scripts/gate3d.mjs $Port "$out/interior"}
        Invoke-Verification geometry {node frontend/scripts/tool-interior.mjs $Port}
        Invoke-Verification language {node frontend/scripts/live-language.mjs $Port}
        Invoke-Verification network {node frontend/scripts/live-network.mjs $Port "$out/network"}
    }
    if($IncludePerformance){Invoke-Verification performance {node scripts/Measure-Gate3dR.mjs "$out/perf"}}
    if($IncludeLongRun){
        Invoke-Verification full {
            dotnet $cli gate3b-run scenarios/acceptance/gate3dr_full_foup.yaml "$out/full.jsonl" --report-dir "$out/full"
            if($LASTEXITCODE){throw 'Full FOUP run failed'}
            $full=Get-Content "$out/full/production-summary.json" -Raw|ConvertFrom-Json
            if(!$full.invariantsPassed -or $full.metrics.production.completedWaferCount -ne 25 -or
                $full.metrics.production.linkedProcessingRunCount -ne 25){throw 'Full FOUP evidence mismatch'}
        }
    }
    if($IncludeSix){
        Invoke-Verification six {node scripts/LiveChecks.mjs $Port "$out/long" six}
        $id=(Get-Content "$out/long/six.json" -Raw|ConvertFrom-Json).id
        Invoke-Verification terminal {node scripts/Inspect-Six.mjs $Port $id "$out/long"}
        Invoke-Verification replaySix {dotnet $cli gate3b-replay "artifacts/gate3c/sessions/$id/events.jsonl" --report-dir "$out/long/replay"}
        if($IncludeHistory -and (!$ClusterReview -or $IncludePerformance)){Invoke-Verification historySix {node scripts/HistoryR1.mjs $Port "$out/history-six" $id six}}
        Invoke-Verification compareSix {node scripts/Compare-Six.mjs "$out/long"}
    }
    Invoke-Verification integrity {
        node scripts/CandidateR1.mjs "$out/end-manifest.json"
        $before=Get-Content "$out/candidate-manifest.json" -Raw|ConvertFrom-Json -AsHashtable
        $after=Get-Content "$out/end-manifest.json" -Raw|ConvertFrom-Json -AsHashtable
        foreach($key in 'sourceHash','backend','frontend'){
            if(($before[$key]|ConvertTo-Json -Compress) -ne ($after[$key]|ConvertTo-Json -Compress)){throw "Candidate changed: $key"}
        }
    }
} catch {
    $failed=$true
    $_|Out-String > "$out/error.txt"
    Write-Warning "$_"
} finally {
    if($server -and !$server.HasExited){
        try {
            $results.shutdown='FAIL'
            $current=Invoke-RestMethod -NoProxy "$base/health" -TimeoutSec 3
            if($current.pid -ne $server.Id -or $server.HasExited){throw 'Unexpected service identity'}
            Invoke-RestMethod -NoProxy "$base/shutdown" -Method Post -ContentType application/json -Body (@{pid=$server.Id}|ConvertTo-Json) |Out-Null
            if(!$server.WaitForExit(15000)){throw 'Shutdown timeout'}
            $results.shutdown='PASS'
        } catch {$failed=$true;Write-Warning "$_"}
    }
    Pop-Location
    if($ClusterReview -and $results.integrity -ne 'PASS'){
        node scripts/CandidateR1.mjs "$out/exit-manifest.json" . . source
    }
    @{started=$started;ended=[DateTime]::UtcNow.ToString('o');arguments=$PSBoundParameters;gate='Independent review required';port=$Port;failed=$failed;checks=$results;exitCodes=$exits;directory=$out}|ConvertTo-Json -Depth 4|Set-Content "$out/summary.json" -Encoding utf8
}
if($failed){exit 1}
