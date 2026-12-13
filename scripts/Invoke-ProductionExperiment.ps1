[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Cli,
    [Parameter(Mandatory)] [string] $Scenario,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [ValidateRange(1, 100)] [int] $Replications = 3,
    [ValidateRange(0, 2147483647)] [int] $PauseAt = 0,
    [switch] $VerifyIntegrated
)

$ErrorActionPreference = 'Stop'
$cliHash = (Get-FileHash -LiteralPath $Cli).Hash
$scenarioHash = (Get-FileHash -LiteralPath $Scenario).Hash
if ($VerifyIntegrated -and ($Replications -lt 2 -or !$PauseAt)) {
    throw 'Integrated verification requires two continuous runs and a resume run.'
}
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
Copy-Item -LiteralPath $Scenario -Destination "$OutputDirectory/scenario.yaml"
$runs = [Collections.Generic.List[object]]::new()
function Invoke-ExperimentStage([string] $Name, [string] $Command, [string[]] $Inputs) {
    $dir = "$OutputDirectory/$Name"
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $arguments = @($Command) + $Inputs + @('--report-dir', "$dir/raw")
    $arguments | ConvertTo-Json | Set-Content "$dir/arguments.json" -Encoding utf8
    & dotnet $Cli @arguments | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$Name failed with exit code $LASTEXITCODE" }
    $summary = Get-Content "$dir/raw/production-summary.json" -Raw | ConvertFrom-Json
    $audit = Get-Content "$dir/raw/invariants-report.json" -Raw | ConvertFrom-Json
    if (!$audit.passed -or !$summary.invariantsPassed -or $summary.status -cne 'completed') {
        throw "Unverified result in $Name"
    }
    $profile = Get-Content "$dir/raw/performance-baseline.json" -Raw | ConvertFrom-Json
    $reports = [ordered]@{}
    foreach ($file in Get-ChildItem "$dir/raw/*.json" -Exclude performance-baseline.json) {
        $reports[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    $journal = if ($Command -eq 'gate3b-replay') { $Inputs[0] } else { $Inputs[1] }
    $sha = (Get-FileHash -LiteralPath $journal).Hash
    $row = [ordered]@{
        stage = $Name
        journalSha256 = $sha
        journalBytes = $profile.journalBytes
        journalHash = $summary.journalHash
        stateHash = $summary.stateHash
        checkpointHash = $summary.checkpointHash
        commits = $summary.commitSequence
        lots = $summary.lotCount
        wafers = $summary.waferCount
        visits = $summary.visits.Count
        orders = $summary.orders.Count
        processing = $audit.observedProcessingCompletions
        auditPassed = $audit.passed
        reportHashes = $reports
        simulationMilliseconds = $profile.simulationWallMilliseconds
        replayAndAuditMilliseconds = $profile.replayAndAuditWallMilliseconds
        measurements = $profile.measurements
    }
    $row | ConvertTo-Json -Depth 15 | Set-Content "$dir/result.json" -Encoding utf8
    if ($runs.Count -and ($runs[0].journalSha256 -cne $sha -or
        ($runs[0].reportHashes | ConvertTo-Json) -cne ($reports | ConvertTo-Json))) {
        throw "Journal or canonical report mismatch at $Name"
    }
    $runs.Add($row)
    Write-Output "$Name validated $sha"
}

for ($index = 1; $index -le $Replications; $index++) {
    Invoke-ExperimentStage "run-$index" 'gate3b-run' @($Scenario, "$OutputDirectory/run-$index/events.jsonl")
}
Invoke-ExperimentStage 'replay' 'gate3b-replay' @("$OutputDirectory/run-1/events.jsonl")
if ($PauseAt) {
    $resume = "$OutputDirectory/resume"
    New-Item -ItemType Directory -Path $resume | Out-Null
    & dotnet $Cli gate3b-pause $Scenario "$resume/events.jsonl" --until $PauseAt "$resume/snapshot.json" |
        Set-Content "$resume/pause.json" -Encoding utf8
    if ($LASTEXITCODE -ne 0) { throw 'Pause failed' }
    Invoke-ExperimentStage 'resume' 'gate3b-resume' @($Scenario, "$resume/events.jsonl", "$resume/snapshot.json")
}
if ($VerifyIntegrated) {
    & "$PSScriptRoot/Verify-Gate3bIntegrated.ps1" -FirstJournal "$OutputDirectory/run-1/events.jsonl" `
        -SecondJournal "$OutputDirectory/run-2/events.jsonl" -FirstSummary "$OutputDirectory/run-1/raw/production-summary.json" `
        -SecondSummary "$OutputDirectory/run-2/raw/production-summary.json" -ReplaySummary "$OutputDirectory/replay/raw/production-summary.json" `
        -InvariantReport "$OutputDirectory/run-1/raw/invariants-report.json" |
        Set-Content "$OutputDirectory/integrated.json" -Encoding utf8
}
if ($cliHash -cne (Get-FileHash -LiteralPath $Cli).Hash -or $scenarioHash -cne (Get-FileHash -LiteralPath $Scenario).Hash) {
    throw 'CLI or scenario changed during verification'
}
$times = @($runs | Where-Object { $_.stage.StartsWith('run-') } | ForEach-Object { $_.measurements.totalMilliseconds } | Sort-Object)
$mid = [Math]::Floor($times.Count / 2)
[ordered]@{
    cliSha256 = $cliHash
    scenario = $Scenario
    scenarioSha256 = $scenarioHash
    replications = $Replications
    pauseAt = $PauseAt
    medianMilliseconds = ($times[$mid] + $times[$times.Count - $mid - 1]) / 2
    identicalJournalsAndReports = $true
} | ConvertTo-Json | Set-Content "$OutputDirectory/comparison.json" -Encoding utf8
