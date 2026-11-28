[CmdletBinding()]
param([Parameter(Mandatory)][string]$Before,[Parameter(Mandatory)][string]$After,[Parameter(Mandatory)][string]$Output,
    [ValidateRange(3,15)][int]$Repetitions=5, [switch]$Extended)
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$beforePath=(Resolve-Path $Before).Path
$afterPath=(Resolve-Path $After).Path
$stage=Join-Path $root ('work/research-batch-compare-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null
$env:TEMP=$stage
$env:TMP=$stage
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$dotnet=Join-Path $root 'work/dotnet-sdk-11.0.100/dotnet.exe'
if (!(Test-Path $dotnet)) {$dotnet='dotnet'}
& $dotnet build (Join-Path $PSScriptRoot 'ResearchBatch.Bench.csproj') -c Release "-p:BaselinePublication=$beforePath" -p:NuGetAudit=false --disable-build-servers -m:1 -p:UseSharedCompilation=false
if ($LASTEXITCODE) {throw 'Benchmark driver build failed'}
$result=[ordered]@{status='running';before=$beforePath;after=$afterPath;repetitions=$Repetitions;hashes=@{};samples=@();summaries=@()}
foreach ($release in 'before','after') {
    $path=if ($release -eq 'before') {$beforePath} else {$afterPath}
    $dir=Join-Path $stage $release
    Copy-Item -LiteralPath $beforePath -Destination $dir -Recurse
    foreach ($name in 'WordZ.Core.dll','fluent_corpus_engine.dll') {
        Copy-Item -LiteralPath (Join-Path $path $name) -Destination (Join-Path $dir $name) -Force
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bin/Release/net11.0/ResearchBatch.Bench.dll') -Destination $dir
    $result.hashes[$release]=@{}
    foreach ($name in 'WordZ.Core.dll','fluent_corpus_engine.dll','ResearchBatch.Bench.dll') {$result.hashes[$release][$name]=(Get-FileHash (Join-Path $dir $name)).Hash}
}
$outputPath=[IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputPath)) | Out-Null
function Save { [IO.File]::WriteAllText($outputPath,($result|ConvertTo-Json -Depth 7)) }
try{
    $cases = if ($Extended) { 'advanced-1','advanced-32','advanced-256','diverse-slots' } else { 'advanced','slots','keyword' }
    foreach ($name in $cases) {
        $samples=@()
        for($i=0;$i -lt $Repetitions;$i++) {
            $order=if ($i%2) {'after','before'} else {'before','after'}
            foreach ($arm in $order) {
                $dir=Join-Path $stage $arm
                $s=& $dotnet exec --runtimeconfig (Join-Path $dir 'FluentCorpusAnalysis.runtimeconfig.json') --depsfile (Join-Path $dir 'FluentCorpusAnalysis.deps.json') (Join-Path $dir 'ResearchBatch.Bench.dll') $name
                if ($LASTEXITCODE) {throw "$name $arm process failed"}
                $row=$s | ConvertFrom-Json
                $row|Add-Member arm $arm
                $row|Add-Member trial $i
                $samples+=$row
            }
        }
        if (@($samples.digest|Sort-Object -Unique).Count -ne 1) {throw "Different result for $name"}
        $summary=[ordered]@{scenario=$name;rows=$samples[0].rows;digest=$samples[0].digest}
        foreach ($arm in 'before','after') {
            $items=@($samples|Where-Object arm -eq $arm)
            $mid=[int][math]::Floor($items.Count/2)
            $summary[$arm]=@{ms=@($items.ms|Sort-Object)[$mid];peak=@($items.peak|Sort-Object)[$mid];allocated=@($items.allocated|Sort-Object)[$mid]}
        }
        $result.samples+=$samples
        $result.summaries+=$summary
        Save
    }
    $result.status='passed'
} catch {$result.status='failed';$result['error']=$_.Exception.Message;throw} finally {Save}
