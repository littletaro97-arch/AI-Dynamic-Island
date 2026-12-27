param(
    [Parameter(Mandatory=$true)][string]$InputDirectory,
    [Parameter(Mandatory=$true)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
function Median([double[]]$values) {
    $sorted = @($values | Sort-Object)
    if ($sorted.Count % 2) { return $sorted[[int][Math]::Floor($sorted.Count / 2)] }
    return ($sorted[$sorted.Count / 2 - 1] + $sorted[$sorted.Count / 2]) / 2
}
$codex = @()
foreach ($mode in 'unchanged','one-revised-item-per-poll') {
    $pair = @{}
    foreach ($build in 'baseline','optimized') {
        $values = @(Get-ChildItem -LiteralPath $InputDirectory -Filter "$build-codex-*.json" | ForEach-Object {
            (Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json).measurements | Where-Object { $_.mode -eq $mode }
        })
        if ($values.Count -ne 3) { throw "Expected three $build rounds" }
        $pair[$build] = [ordered]@{
            allocatedBytesPerPoll = Median @($values | ForEach-Object { $_.allocatedBytesPerPoll })
            millisecondsPerPoll = Median @($values | ForEach-Object { $_.millisecondsPerPoll })
            privateMiB = Median @($values | ForEach-Object { $_.privateMiB })
            gcCommittedMiB = Median @($values | ForEach-Object { $_.gcCommittedMiB })
        }
    }
    $codex += [ordered]@{ mode = $mode; rounds = 3; pollsPerRound = 40; fixtureRows = 128;
        baseline = $pair.baseline; optimized = $pair.optimized;
        allocationReductionPercent = 100 * (1 - $pair.optimized.allocatedBytesPerPoll / $pair.baseline.allocatedBytesPerPoll) }
}
$render = @(Get-ChildItem -LiteralPath $InputDirectory -Filter 'render-*.json' | ForEach-Object {
    $value = Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
    [ordered]@{ scenario = $value.scenario; software = $value.software; cpuPercentTotalCapacity = $value.cpuAverage;
        privateMiB = Median @($value.samples | ForEach-Object { $_.privateMiB }); dpi = $value.dpi;
        renderingEventIntervals = $value.renderIntervals; renderingEventP95Ms = $value.renderGapP95Ms;
        note = 'WPF rendering callbacks are not physical presented frames' }
})
$lifecycle = @()
foreach ($name in 'baseline-shadow-1','baseline-shadow-2','baseline-no-shadow-1','optimized-shadow-1','optimized-no-shadow-1','baseline-software-1','main-software-lifecycle','adaptive-lifecycle','hardware-gc-diagnostic') {
    $value = Get-Content -LiteralPath (Join-Path $InputDirectory "$name.json") -Raw | ConvertFrom-Json
    $lifecycle += [ordered]@{ scenario = $name; forcedGc = $value.forcedGc; dpi = $value.dpi;
        visibleCache = $value.visibleCache; hiddenCache = $value.hiddenCache; restoredCache = $value.restoredCache;
        windowHiddenCache = $value.windowHiddenCache; centerDriftDips = $value.centerDrift;
        samples = @($value.samples | ForEach-Object { [ordered]@{ stage = $_.stage; privateMiB = $_.privateMiB;
            heapMiB = $_.heapMiB; gcCommittedMiBAtLastGc = $_.gcCommittedMiB } }) }
}
$result = [ordered]@{ date = '2026-11-04'; configuration = 'Release'; runtime = '8.0.28'; units = 'MiB=1048576 bytes';
    desktopAcceptance = $false; productForcedGcAdded = $false; defaultRendererChanged = $false;
    codex = $codex; renderingTradeoff = $render; lifecycle = $lifecycle }
$parent = Split-Path -Parent ([IO.Path]::GetFullPath($OutputPath))
[IO.Directory]::CreateDirectory($parent) | Out-Null
$result | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $OutputPath -Encoding UTF8
Write-Output "Saved sanitized performance summary: $OutputPath"
