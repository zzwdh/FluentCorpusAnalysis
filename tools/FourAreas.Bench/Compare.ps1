[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [string]$After,
    [Parameter(Mandatory)][string]$Output,
    [ValidateSet(5,7)][int]$Repetitions = 5,
    [string[]]$Cases = @('unique','partial','technical','unique-index-hot','plot-1','plot-2','plot-5','chinese-first','chinese-warm','lemma-first','lemma-warm','sqlite-write','sqlite-cold','sqlite-hot'),
    [switch]$SmokeBefore
)
$ErrorActionPreference = 'Stop'
if (!$SmokeBefore -and !$After) { throw 'Supply -After for a release comparison.' }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$beforePath = (Resolve-Path -LiteralPath $Before).Path
$stage = Join-Path $root ('work/four-areas-bench-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null
$env:TEMP = $stage
$env:TMP = $stage
$env:DOTNET_CLI_HOME = Join-Path $root 'work'
$env:NUGET_PACKAGES = Join-Path $root 'work/nuget'
$env:DOTNET_NOLOGO = '1'
$dotnet = Join-Path $root 'work/dotnet-sdk-11.0.100/dotnet.exe'
if (!(Test-Path $dotnet)) { $dotnet = 'dotnet' }
& $dotnet build (Join-Path $PSScriptRoot 'FourAreas.Bench.csproj') -c Release "-p:BaselinePublication=$beforePath" -p:NuGetAudit=false --disable-build-servers -m:1 -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Benchmark driver build failed' }
$driver = Join-Path $PSScriptRoot 'bin/Release/net11.0/FourAreas.Bench.dll'
$paths = [ordered]@{before = $beforePath}
if (!$SmokeBefore) { $paths['after'] = (Resolve-Path -LiteralPath $After).Path }
$outputPath = [IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputPath)) | Out-Null
$trialCount = if ($SmokeBefore) { 1 } else { $Repetitions }
$report = [ordered]@{
    status = 'running'; publications = $paths; repetitions = $trialCount; hashes = @{}
    technicalDocuments = @{}; scenarios = $Cases; samples = @(); summaries = @(); startedUtc = [DateTime]::UtcNow.ToString('o')
    scope = 'Wall-clock request time and process peak working set through completion, excluding result hash, source loading and disk replay. First-use cases perform no analysis warmup. Other cases warm on a separate document. Direct SQLite write starts after managed tokenization, database initialization and single-document warmup. SQLite cold includes index miss, tokenize, write and result projection. Hot cases pre-run the full target and verify an in-memory cache hit per document. Every persisted target is reread from a fresh instance with zero hot-cache budget and all token fields compared. Plot includes all matches and ten-bin statistics for every layer. No WinUI rendering or file import is timed.'
}
function Save-Report { [IO.File]::WriteAllText($outputPath, ($report | ConvertTo-Json -Depth 7)) }
foreach ($file in 'ANALYSIS.md','RESEARCH-STATISTICS.md','ARCHITECTURE.md','STORAGE-IO.md','NATIVE-ACCELERATION-2026-11-02.md','STATISTICS.md') {
    $report.technicalDocuments[$file] = (Get-FileHash -LiteralPath (Join-Path $root "docs/$file")).Hash
}
foreach ($label in $paths.Keys) {
    $dir = Join-Path $stage $label
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    Get-ChildItem -LiteralPath $paths[$label] | Copy-Item -Destination $dir -Recurse
    Copy-Item -LiteralPath $driver -Destination $dir
    $report.hashes[$label] = @{}
    foreach ($file in 'WordZ.Core.dll','WordZ.Application.dll','fluent_corpus_engine.dll','FourAreas.Bench.dll') {
        $report.hashes[$label][$file] = (Get-FileHash -LiteralPath (Join-Path $dir $file)).Hash
    }
}
if (!$SmokeBefore -and $report.hashes.before['FourAreas.Bench.dll'] -ne $report.hashes.after['FourAreas.Bench.dll']) { throw 'Driver differs' }
function Invoke-Sample([string]$arm, [string]$caseName, [int]$trial) {
    $target = if ($arm -eq 'beforeAuto') { 'before' } else { 'after' }
    $backend = switch ($arm) { 'afterManaged' {'Managed'} 'afterRust' {'Rust'} default {'Auto'} }
    $dir = Join-Path $stage $target
    $json = & $dotnet exec --runtimeconfig (Join-Path $dir 'FluentCorpusAnalysis.runtimeconfig.json') --depsfile (Join-Path $dir 'FluentCorpusAnalysis.deps.json') (Join-Path $dir 'FourAreas.Bench.dll') $caseName $backend $root
    if ($LASTEXITCODE) { throw "$arm $caseName trial $trial failed ($LASTEXITCODE)" }
    $sample = $json | ConvertFrom-Json
    if (!$sample.digest -or $sample.scenario -ne $caseName) { throw 'Invalid sample' }
    $sample | Add-Member arm $arm
    $sample | Add-Member trial $trial
    return $sample
}

Save-Report
try {
    foreach ($caseName in $Cases) {
        $arms = @('beforeAuto')
        if (!$SmokeBefore) {
            $arms += 'afterAuto'
            if ($caseName -eq 'unique') { $arms += 'afterManaged' }
            if ($caseName -eq 'sqlite-write') { $arms += 'afterManaged','afterRust' }
        }
        $index = [int][math]::Floor($trialCount/2)
        $samples = @()
        for ($i = 0; $i -lt $trialCount; $i++) {
            # Reverse the complete order on odd trials so release and backend effects are not run-order effects.
            $order = $arms.Clone()
            if ($i % 2) { [array]::Reverse($order) }
            foreach ($arm in $order) { $samples += Invoke-Sample $arm $caseName ($i+1) }
        }
        $report.samples += $samples
        if (@($samples.digest | Sort-Object -Unique).Count -ne 1 -or @($samples.sourceDigest | Sort-Object -Unique).Count -ne 1) { throw "Different inputs or ordered output fields for $caseName" }
        $row = [ordered]@{scenario=$caseName; bytes=$samples[0].bytes; rows=$samples[0].rows; persisted=$samples[0].persisted; digest=$samples[0].digest; arms=@{}}
        foreach ($arm in $arms) {
            $s = @($samples | Where-Object arm -eq $arm)
            $row.arms[$arm] = [ordered]@{ms=@($s.ms | Sort-Object)[$index]; peak=@($s.peak | Sort-Object)[$index]; managedAllocated=@($s.managedAllocated | Sort-Object)[$index]; minMs=($s.ms | Measure-Object -Minimum).Minimum; maxMs=($s.ms | Measure-Object -Maximum).Maximum}
        }
        if (!$SmokeBefore) { $row['reductionPercent'] = [math]::Round(100*(1-$row.arms.afterAuto.ms/$row.arms.beforeAuto.ms),2) }
        $report.summaries += $row
        Save-Report
        Write-Host ("{0} completed ({1} samples)" -f $caseName,$samples.Length)
    }
    $report.status = 'passed'
} catch {
    $report.status='failed'; $report['error']=$_.Exception.Message; throw
} finally { $report['completedUtc']=[DateTime]::UtcNow.ToString('o'); Save-Report }
