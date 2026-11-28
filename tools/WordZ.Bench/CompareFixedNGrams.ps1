[CmdletBinding()]
param(
    [string]$BenchDll = (Join-Path $PSScriptRoot 'bin/Release/net11.0/WordZ.Bench.dll'),
    [string]$Dotnet,
    [string]$Output = (Join-Path $PSScriptRoot '../../verification/rust-migration/fixed-ngrams.json'),
    [ValidateRange(2, 5)][int[]]$WindowSizes = @(3, 2, 4, 5),
    [ValidateRange(1, 20)][int]$Repetitions = 5,
    [ValidateSet('repeat-8m', 'unique-64k', 'mixed-256k', 'hot-256k', 'small')]
    [string[]]$Fixtures = @('repeat-8m', 'unique-64k', 'mixed-256k', 'hot-256k', 'small'),
    [ValidateSet('engine', 'projection')][string[]]$Routes = @('engine', 'projection')
)
$ErrorActionPreference = 'Stop'
if (-not $Dotnet) {
    $localDotnet = Join-Path $PSScriptRoot '../../work/dotnet-sdk-11.0.100/dotnet.exe'
    $Dotnet = if (Test-Path -LiteralPath $localDotnet) { (Resolve-Path -LiteralPath $localDotnet).Path } else { 'dotnet' }
}
$BenchDll = (Resolve-Path -LiteralPath $BenchDll).Path
$directory = Split-Path -Parent $BenchDll
$outputPath = [IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputPath)) | Out-Null
$samples = [Collections.Generic.List[object]]::new()
$summaries = [Collections.Generic.List[object]]::new()
$report = [ordered]@{
    status = 'running'
    startedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    os = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    repetitions = $Repetitions
    scope = 'Each sample uses one fresh process, four allowed document workers, an unmeasured warmup (32 KiB, or one short sentence for the small fixture), and one timed calculation. Projection includes engine computation and all application result rows. Fixture construction, warmup, hashing, SQLite hot-cache prefill, WinUI rendering and file import are excluded. Memory peaks are cumulative OS process peaks up to the end of the timed call; private before/after are snapshots. The managed allocation counter excludes Rust allocations.'
    binaryHashes = [ordered]@{}
    samples = $samples
    summaries = $summaries
}
foreach ($file in (Get-ChildItem -LiteralPath $directory -File -Filter '*.dll' | Where-Object { $_.Name -match 'WordZ|corpus' })) {
    $report.binaryHashes[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
}
function Save-Report { $report | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8 -LiteralPath $outputPath }
function Get-Median($records, [string]$metric) {
    $ordered = @($records | ForEach-Object { [double]$_.$metric } | Sort-Object)
    $middle = [int][math]::Floor($ordered.Count / 2)
    if ($ordered.Count % 2) { return $ordered[$middle] }
    return ($ordered[$middle - 1] + $ordered[$middle]) / 2
}
$cases = foreach ($n in $WindowSizes) {
    foreach ($fixture in $Fixtures) {
        if ($n -ne 3 -and -not $PSBoundParameters.ContainsKey('Fixtures') -and $fixture -notin 'repeat-8m', 'unique-64k') { continue }
        foreach ($route in $Routes) {
            if ($n -ne 3 -and -not $PSBoundParameters.ContainsKey('Routes') -and $route -ne 'projection') { continue }
            [pscustomobject]@{ n = $n; route = $route; fixture = $fixture }
        }
    }
}
try {
    foreach ($case in $cases) {
        $n = $case.n
        $route = $case.route
        $fixture = $case.fixture
        $group = [Collections.Generic.List[object]]::new()
        for ($i = 1; $i -le $Repetitions; $i++) {
            $order = if ($i % 2) { 'Managed', 'Rust' } else { 'Rust', 'Managed' }
            if ($fixture -eq 'small') { $order += 'Auto' }
            foreach ($backend in $order) {
                $json = & $Dotnet $BenchDll --fixed-ngram-sample $n $fixture $route $backend
                if ($LASTEXITCODE -ne 0) { throw "Failed N=$n $fixture $route $backend trial $i with exit $LASTEXITCODE." }
                $sample = $json | ConvertFrom-Json
                $sample | Add-Member repetition $i
                $samples.Add($sample)
                $group.Add($sample)
                if ($group[0].digest -ne $sample.digest) { throw "Different results for N=$n $fixture $route at $backend trial $i." }
            }
        }
        $managed = @($group | Where-Object backend -eq Managed)
        $rust = @($group | Where-Object backend -eq Rust)
        $automatic = @($group | Where-Object backend -eq Auto)
        $entry = [ordered]@{ n = $n; fixture = $fixture; route = $route; rows = $group[0].rows; occurrences = $group[0].occurrences; digest = $group[0].digest }
        foreach ($metric in 'elapsedMs', 'cpuMs', 'managedAllocatedBytes', 'processPeakWorkingSetBytes', 'processPeakPagedBytes') {
            $before = Get-Median $managed $metric
            $after = Get-Median $rust $metric
            $reduction = if ($before -gt 0) { [math]::Round(100 * (1 - $after / $before), 2) }
            $entry[$metric] = [ordered]@{
                managedMedian = $before; rustMedian = $after; reductionPercent = $reduction
                managedRange = @(($managed.$metric | Measure-Object -Minimum).Minimum, ($managed.$metric | Measure-Object -Maximum).Maximum)
                rustRange = @(($rust.$metric | Measure-Object -Minimum).Minimum, ($rust.$metric | Measure-Object -Maximum).Maximum)
            }
            if ($automatic.Count) { $entry[$metric].autoMedian = Get-Median $automatic $metric }
        }
        $summaries.Add($entry)
        Save-Report
        Write-Host ("N={0} {1} {2}: {3:N2} -> {4:N2} ms, {5:N2}% reduction, {6} rows" -f $n, $fixture, $route, $entry.elapsedMs.managedMedian, $entry.elapsedMs.rustMedian, $entry.elapsedMs.reductionPercent, $entry.rows)
    }
    $report.status = 'passed'
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    throw
} finally {
    $report.completedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    Save-Report
}
