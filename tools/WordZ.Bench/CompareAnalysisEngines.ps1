[CmdletBinding()]
param(
    [string]$BenchDirectory = (Join-Path $PSScriptRoot 'bin/Release/net11.0'),
    [string]$Output = (Join-Path $PSScriptRoot '../../verification/rust-engine-wide/analysis.json'),
    [ValidateRange(1,30)][int]$Repetitions = 5
)
$ErrorActionPreference = 'Stop'
$localDotnet = Join-Path $PSScriptRoot '../../work/dotnet-sdk-11.0.100/dotnet.exe'
$dotnet = if (Test-Path $localDotnet) { (Get-Item $localDotnet).FullName } else { 'dotnet' }
$dll = Join-Path $BenchDirectory 'WordZ.Bench.dll'
$cases = [ordered]@{
    'english-1m' = @('tokenize','frequency','kwic-literal','kwic-regex','ngram7','open-slots','cluster','collocate-dense','collocate-rare','keyword','plot')
    'mixed-256k' = @('tokenize','frequency')
    'mixed-first' = @('tokenize')
    'lemma-first' = @('frequency')
    'lemma-warm' = @('frequency')
    'unique-64k' = @('frequency')
    'sqlite-cold' = @('frequency')
    'sqlite-hot' = @('frequency')
}
$report = [ordered]@{
    status = 'running'
    startedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    operatingSystem = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    repetitions = $Repetitions
    scope = 'Each timed call runs in a fresh x64 process. The mixed-first and lemma-first fixtures have no analysis warmup and measure first linguistic model use. All other fixtures run a 4 KiB warmup in the same language and with the same options. Four document workers are allowed. Time includes tokenization, API boundaries and all application result projection (tokenize measures returned tokens only). Plot also computes 10-bin dispersion statistics for each layer. SQLite cold times include first target index construction. SQLite hot repeats a complete previous request against the real in-memory token cache. Process peak working set includes warmup; the managed allocation metric excludes native allocations. File import, WinUI layout, actual painting and digest generation are excluded.'
    equality = 'SHA-256 over complete ordered JSON results. Each sample retains an exact numeric digest. For statistical keyword, collocate and plot projections only, the comparison digest rounds binary64 values to 11 significant digits. Repeated source documents are represented by ID, name and SHA-256 of full UTF-8 text.'
    hashes = [ordered]@{}
    samples = [Collections.Generic.List[object]]::new()
    summaries = [Collections.Generic.List[object]]::new()
}
foreach ($file in 'WordZ.Bench.dll','WordZ.Application.dll','WordZ.Core.dll','fluent_corpus_engine.dll') {
    $report.hashes[$file] = (Get-FileHash (Join-Path $BenchDirectory $file)).Hash
}
$outputPath = [IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputPath)) | Out-Null
function Save-Output { $report | ConvertTo-Json -Depth 7 | Set-Content -Encoding utf8 -LiteralPath $outputPath }
function Get-Distribution($samples, $metric) {
    $values = @($samples | ForEach-Object { [double]$_.$metric } | Sort-Object)
    $middle = [int][Math]::Floor($values.Count / 2)
    $median = if ($values.Count % 2) { $values[$middle] } else { ($values[$middle-1] + $values[$middle]) / 2 }
    return [ordered]@{median = $median; min = $values[0]; max = $values[-1]}
}
try {
    foreach ($fixture in $cases.Keys) {
        foreach ($operation in $cases[$fixture]) {
            $group = [Collections.Generic.List[object]]::new()
            for ($trial = 1; $trial -le $Repetitions; $trial++) {
                $order = if ($trial % 2) { 'Managed','Rust' } else { 'Rust','Managed' }
                foreach ($backend in $order) {
                    $sample = & $dotnet $dll --engine-wide-sample $operation $fixture $backend
                    if ($LASTEXITCODE) { throw "$operation/$fixture/$backend exited with code $LASTEXITCODE" }
                    $sample = $sample | ConvertFrom-Json
                    $sample | Add-Member trial $trial
                    $report.samples.Add($sample)
                    $group.Add($sample)
                    if ($sample.digest -ne $group[0].digest) { throw "Output mismatch for $operation/$fixture/$backend" }
                }
            }
            $summary = [ordered]@{fixture = $fixture; operation = $operation; rows = $group[0].rows; digest = $group[0].digest}
            $summary.exactNumericMatch = @($group.exactDigest | Select-Object -Unique).Count -eq 1
            foreach ($metric in 'elapsedMs','cpuMs','managedAllocatedBytes','processPeakWorkingSetBytes','processPeakPagedBytes') {
                $managed = Get-Distribution ($group | Where-Object backend -eq Managed) $metric
                $rust = Get-Distribution ($group | Where-Object backend -eq Rust) $metric
                $percent = if ($managed.median -gt 0) { [Math]::Round(100 * (1 - $rust.median / $managed.median), 2) }
                $summary[$metric] = [ordered]@{ managed = $managed; rust = $rust; reductionPercent = $percent }
            }
            $report.summaries.Add($summary)
            Save-Output
            Write-Host ("{0} {1}: {2:N2} -> {3:N2} ms ({4}%)" -f $fixture,$operation,$summary.elapsedMs.managed.median,$summary.elapsedMs.rust.median,$summary.elapsedMs.reductionPercent)
        }
    }
    $report.status = 'passed'
} catch {
    $report.status = 'failed'
    $report.error = $_.Exception.Message
    throw
} finally {
    $report.completedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    Save-Output
}
