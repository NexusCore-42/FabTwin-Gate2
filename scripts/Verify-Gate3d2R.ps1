[CmdletBinding()]
param([ValidateRange(1024,65535)][int]$Port=17460,[string]$OutputDirectory,
    [switch]$IncludeBrowser,[switch]$IncludeSix,[switch]$IncludeHistory,[switch]$IncludePerformance)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
if(!$OutputDirectory){$OutputDirectory=Join-Path $root 'artifacts/gate3d2-r/independent'}
$oldCandidate=$env:FABTWIN_CANDIDATE
try {
    & "$PSScriptRoot/Verify-Gate3dR.ps1" -Port $Port -OutputDirectory $OutputDirectory -ClusterReview -IncludeLongRun `
        -IncludeBrowser:$IncludeBrowser -IncludeSix:$IncludeSix -IncludeHistory:$IncludeHistory -IncludePerformance:$IncludePerformance
    if($LASTEXITCODE){exit $LASTEXITCODE}
} finally {
    $env:FABTWIN_CANDIDATE=$oldCandidate
}
