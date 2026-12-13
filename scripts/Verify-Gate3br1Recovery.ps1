[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Cli,
    [Parameter(Mandatory)] [string] $Journal,
    [Parameter(Mandatory)] [string] $OnlineDirectory,
    [Parameter(Mandatory)] [string] $ReplayDirectory
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $ReplayDirectory) { throw 'Use a fresh replay directory.' }
& dotnet $Cli gate3b-replay $Journal --report-dir $ReplayDirectory | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Concurrent replay failed with exit $LASTEXITCODE" }
foreach ($file in 'production-summary.json','invariants-report.json','wafer-summary.json','route-history.json','lot-history.json','dispatch-decisions.json') {
    if ((Get-FileHash -LiteralPath "$OnlineDirectory/$file").Hash -cne (Get-FileHash -LiteralPath "$ReplayDirectory/$file").Hash) {
        throw "Online and replay evidence differ for $file"
    }
}
$summary = Get-Content -LiteralPath "$ReplayDirectory/production-summary.json" -Raw | ConvertFrom-Json
$audit = Get-Content -LiteralPath "$ReplayDirectory/invariants-report.json" -Raw | ConvertFrom-Json
if (!$audit.passed -or !$summary.invariantsPassed -or $summary.status -cne 'completed' -or
    $summary.lotCount -ne 6 -or $summary.waferCount -ne 150 -or $summary.carrierCount -ne 6 -or
    $summary.orders.Count -ne 144 -or $summary.visits.Count -ne 72 -or
    $audit.observedProcessingStarts -ne 1800 -or $audit.observedProcessingCompletions -ne 1800 -or
    $audit.observedSettlements -ne 72) { throw 'Incomplete or duplicate six-lot work' }
$checks = @{}
$starts = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($line in [IO.File]::ReadLines((Resolve-Path -LiteralPath $Journal).Path)) {
    if (!$line.Contains('"HostJobReconciliation"') -and !$line.Contains('"HostRequestSent"')) { continue }
    foreach ($fact in ($line | ConvertFrom-Json).payload.record.facts) {
        if ($fact.type -ceq 'HostJobReconciliation' -and $fact.payload.decision -ceq 'Reconciled') {
            $checks[$fact.payload.originalId] = $fact.payload.purpose
        }
        if ($fact.type -ceq 'HostRequestSent' -and $fact.payload.request.requestId.EndsWith('/StartingJob') -and
            $fact.payload.request.requestId.StartsWith('host/') -and !$starts.Add($fact.payload.request.requestId)) {
            throw 'Repeated start request'
        }
    }
}
if ($starts.Count -ne 72 -or $checks['host/visit/8/lot-a001/1/0/1/StartingJob'] -cne 'ConfirmJobCompletion' -or
    $checks['host/visit/8/lot-a002/1/0/1/StartingJob'] -cne 'ConfirmJobStart') {
    throw 'Missing independent start or completion reconciliation'
}
[ordered]@{
    verified = $true
    starts = $starts.Count
    confirmations = $checks
    journalSha256 = (Get-FileHash -LiteralPath $Journal).Hash
    stateHash = $summary.stateHash
    settlements = $audit.observedSettlements
    processingCompletions = $audit.observedProcessingCompletions
} | ConvertTo-Json
