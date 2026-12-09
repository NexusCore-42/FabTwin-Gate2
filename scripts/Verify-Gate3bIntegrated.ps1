[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $FirstJournal,
    [Parameter(Mandatory)] [string] $SecondJournal,
    [Parameter(Mandatory)] [string] $FirstSummary,
    [Parameter(Mandatory)] [string] $SecondSummary,
    [Parameter(Mandatory)] [string] $ReplaySummary,
    [Parameter(Mandatory)] [string] $InvariantReport
)

$ErrorActionPreference = 'Stop'

function Read-Report([string] $ReportPath) {
    Get-Content -LiteralPath $ReportPath -Raw | ConvertFrom-Json -AsHashtable
}

$first = Read-Report $FirstSummary
$second = Read-Report $SecondSummary
$replay = Read-Report $ReplaySummary
$invariants = Read-Report $InvariantReport
$firstHash = (Get-FileHash -LiteralPath $FirstJournal -Algorithm SHA256).Hash.ToLowerInvariant()
$secondHash = (Get-FileHash -LiteralPath $SecondJournal -Algorithm SHA256).Hash.ToLowerInvariant()
if ($firstHash -cne $secondHash -or !$invariants.passed -or !$replay.invariantsPassed) {
    throw 'The integrated journals differ or the invariant audit failed.'
}

foreach ($result in @($first, $second, $replay)) {
    if ($result.status -cne 'completed' -or $result.lotCount -ne 6 -or $result.carrierCount -ne 6 -or
        $result.waferCount -ne 150 -or $result.visits.Count -ne 72 -or $result.orders.Count -ne 144 -or
        $result.visits.Where({ $_.status -cne 'Completed' }).Count -ne 0 -or
        $result.orders.Where({ $_.status -cne 'Completed' }).Count -ne 0) {
        throw 'Integrated production did not complete all lots, visits, and orders at the required scale.'
    }

    foreach ($key in 'stateHash','checkpointHash','journalHash','commitSequence') {
        if ($result[$key] -cne $first[$key]) {
            throw "Integrated evidence differs at $key."
        }
    }
}

$visitIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$runIds = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$lotWafers = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($lot in $first.lots) {
    $lotId = $lot.definition.id
    $visits = @($first.visits.Where({ $_.lotId -ceq $lotId }) | Sort-Object -Property { $_.index })
    if ($lot.status -cne 'Completed' -or $visits.Count -ne 12 -or $lot.definition.wafers.Count -ne 25) {
        throw "Lot $lotId has incomplete route or material membership."
    }

    foreach ($wafer in $lot.definition.wafers) {
        if (!$lotWafers.Add($wafer.value)) { throw "Duplicate wafer $($wafer.value) across lots." }
    }

    $expectedWafers = $lot.definition.wafers.value | Sort-Object -CaseSensitive
    for ($index = 0; $index -lt $visits.Count; $index++) {
        $visit = $visits[$index]
        if ($visit.index -ne $index -or !$visitIds.Add($visit.id) -or
            $visit.completion.processedWafers.Count -ne 25 -or $visit.completion.processingRuns.Count -ne 25) {
            throw "Invalid route or processing evidence for $($visit.id)."
        }

        $processed = $visit.completion.processedWafers.value | Sort-Object -CaseSensitive
        if (Compare-Object -ReferenceObject $expectedWafers -DifferenceObject $processed -CaseSensitive) {
            throw "Processed wafers differ from the lot membership for $($visit.id)."
        }

        foreach ($run in $visit.completion.processingRuns) {
            if (!$runIds.Add($run)) { throw "Duplicate processing run $run." }
        }
    }
}

[ordered]@{
    scenario = 'scenarios/acceptance/gate3b_reentrant_fab.yaml'
    status = $first.status
    exitCode = 0
    independentRuns = 2
    bytesMatched = $true
    readOnlyReplayMatched = $true
    invariantsPassed = $invariants.passed
    journalSha256 = $firstHash
    journalBytes = (Get-Item -LiteralPath $FirstJournal).Length
    stateHash = $first.stateHash
    checkpointHash = $first.checkpointHash
    commitCount = $first.commitSequence
    uniqueVisitCount = $visitIds.Count
    uniqueWaferCount = $lotWafers.Count
    uniqueProcessingRunCount = $runIds.Count
    production = $replay.metrics.production
} | ConvertTo-Json -Depth 30
