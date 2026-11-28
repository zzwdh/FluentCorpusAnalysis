[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [Parameter(Mandatory)][string]$After,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$beforePath = (Resolve-Path $Before).Path
$afterPath = (Resolve-Path $After).Path
$stage = Join-Path $root ('work/published-engine-bench-' + [guid]::NewGuid().ToString('N'))
$dotnet = Join-Path $root 'work/dotnet-sdk-11.0.100/dotnet.exe'
if (!(Test-Path $dotnet)) { $dotnet = 'dotnet' }
& $dotnet build (Join-Path $PSScriptRoot 'PublishedEngine.Bench.csproj') -c Release "-p:BaselinePublication=$beforePath" -p:NuGetAudit=false --disable-build-servers -m:1 -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Comparison driver build failed' }
$driver = Join-Path $PSScriptRoot 'bin/Release/net11.0/PublishedEngine.Bench.dll'
$report = [ordered]@{ before=$beforePath; after=$afterPath; hashes=@{}; samples=@(); repetitions=5; summaries=@() }
foreach ($pair in @(@('before',$beforePath),@('after',$afterPath))) {
    $dir = Join-Path $stage $pair[0]
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    Copy-Item -Path (Join-Path $pair[1] '*') -Destination $dir -Recurse
    Copy-Item -LiteralPath $driver -Destination $dir
    $report.hashes[$pair[0]] = @{}
    foreach ($name in 'WordZ.Core.dll','WordZ.Application.dll','fluent_corpus_engine.dll','PublishedEngine.Bench.dll') {
        $report.hashes[$pair[0]][$name] = (Get-FileHash (Join-Path $dir $name)).Hash
    }
}
$outputPath = [IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputPath)) | Out-Null
function Save { [IO.File]::WriteAllText($outputPath, ($report|ConvertTo-Json -Depth 8)) }
foreach ($op in 'frequency','ngram3','slots7','cluster','mixed-frequency') {
    $trials = @()
    for ($i=0; $i -lt 5; $i++) {
        $order = if ($i%2) {'after','before'} else {'before','after'}
        foreach ($tag in $order) {
            $dir=Join-Path $stage $tag
            $json = & $dotnet exec --runtimeconfig (Join-Path $dir 'FluentCorpusAnalysis.runtimeconfig.json') --depsfile (Join-Path $dir 'FluentCorpusAnalysis.deps.json') (Join-Path $dir 'PublishedEngine.Bench.dll') $op
            if ($LASTEXITCODE) { throw "Failed $tag $op" }
            $sample = $json | ConvertFrom-Json
            $sample | Add-Member release $tag
            $trials += $sample
        }
    }
    if ((@($trials.digest | Sort-Object -Unique)).Count -ne 1) { throw "Results differ for $op" }
    $row=[ordered]@{operation=$op;rows=$trials[0].rows;utf8Bytes=$trials[0].utf8Bytes}
    foreach ($tag in 'before','after') {
        $t=@($trials | Where-Object release -eq $tag)
        $row[$tag]=[ordered]@{ms=@($t.ms|Sort-Object)[2];peak=@($t.peakWorkingSet|Sort-Object)[2];allocated=@($t.allocated|Sort-Object)[2]}
    }
    $row['reductionPercent']=[math]::Round(100*(1-$row.after.ms/$row.before.ms),2)
    $report.summaries+= $row
    $report.samples+= $trials
    Save
}
$report.status='passed'
Save
