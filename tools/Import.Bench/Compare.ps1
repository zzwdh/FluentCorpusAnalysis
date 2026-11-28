[CmdletBinding()]
param([Parameter(Mandatory)][string]$Before,[Parameter(Mandatory)][string]$After,
      [Parameter(Mandatory)][string]$Output,[int]$Repetitions=5,[switch]$Positions)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$before=(Resolve-Path $Before).Path
$after=(Resolve-Path $After).Path
$stage=Join-Path $root ('work/import-bench-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null
$env:TEMP=$stage
$env:TMP=$stage
$env:DOTNET_CLI_HOME=Join-Path $root work
$dotnet=(Get-Command dotnet).Source
& $dotnet build (Join-Path $PSScriptRoot Import.Bench.csproj) -c Release "-p:Before=$before" -p:NuGetAudit=false -m:1 --disable-build-servers -p:UseSharedCompilation=false | Out-Host
if ($LASTEXITCODE) {throw 'Build failed'}
$driver=Join-Path $PSScriptRoot 'bin/Release/net11.0/Import.Bench.dll'
$stages=@{}
$report=[ordered]@{status='running';repetitions=$Repetitions;before=$before;after=$after;hashes=@{};samples=@();summaries=@()}
foreach ($arm in @('before','after')) {
    $dir=Join-Path $stage $arm
    $release=if ($arm -eq 'before') {$before} else {$after}
    Copy-Item -LiteralPath $release -Destination $dir -Recurse
    Copy-Item -LiteralPath $driver -Destination $dir
    $stages[$arm]=$dir
    $report.hashes[$arm]=@{}
    foreach ($name in 'WordZ.Core.dll','WordZ.Application.dll','fluent_corpus_engine.dll','Import.Bench.dll') {
        $report.hashes[$arm][$name]=(Get-FileHash -LiteralPath (Join-Path $dir $name)).Hash
    }
}
[Text.Encoding]::RegisterProvider([Text.CodePagesEncodingProvider]::Instance)
function New-Fixture([string]$name,[string]$verse,[Text.Encoding]$codec) {
    $file=Join-Path $stage $name
    $block=$codec.GetBytes($verse*1024)
    $stream=[IO.File]::Create($file)
    try { while ($stream.Length -lt 16MB) { $stream.Write($block) } } finally { $stream.Dispose() }
    return $file
}
$english=New-Fixture 'english.txt' 'Corpus readers compare vocabulary across independent texts. ' ([Text.UTF8Encoding]::new($false))
$chinese=New-Fixture 'chinese.txt' '语料研究者阅读不同文档，比较高频词与典型搭配。' ([Text.UTF8Encoding]::new($false))
$legacy=New-Fixture 'legacy.txt' '语料研究者阅读不同文档，比较高频词与典型搭配。' ([Text.Encoding]::GetEncoding('GB18030'))
$Output=[IO.Path]::GetFullPath($Output)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Output)) | Out-Null
function Save { [IO.File]::WriteAllText($Output, ($report|ConvertTo-Json -Depth 7)) }
$cases = if($Positions){'positions-build','positions-hot'}else{'decode-ascii','decode-utf8','decode-legacy','import','duplicate'}
foreach ($case in $cases) {
    $file=switch ($case) {'decode-ascii' {$english} 'decode-legacy' {$legacy} default {$chinese}}
    $trials=@()
    for($i=0;$i -lt $Repetitions;$i++){
        $order=if($i%2){'after','before'}else{'before','after'}
        foreach($arm in $order){
            $dir=$stages[$arm]
            $db=Join-Path $stage ([guid]::NewGuid().ToString('N')+'.db')
            $line=& $dotnet exec --runtimeconfig (Join-Path $dir FluentCorpusAnalysis.runtimeconfig.json) --depsfile (Join-Path $dir FluentCorpusAnalysis.deps.json) (Join-Path $dir Import.Bench.dll) $case $file $db
            if ($LASTEXITCODE) {throw "Sample failed $case $arm"}
            $sample=$line|ConvertFrom-Json
            $sample|Add-Member arm $arm
            $trials+=$sample
            # Only remove our own GUID-named fixture database after the process closes.
            Remove-Item -LiteralPath $db
        }
    }
    if (($trials.digest|Sort-Object -Unique).Count -ne 1){throw "Result mismatch in $case"}
    $inputBytes=if($Positions){$trials[0].bytes}else{(Get-Item $file).Length}
    $row=[ordered]@{case=$case;sourceBytes=$inputBytes;decodedUtf8Bytes=$trials[0].bytes;digest=$trials[0].digest}
    foreach ($arm in 'before','after'){
        $s=@($trials | Where-Object arm -eq $arm)
        $k=[int][Math]::Floor($s.Count/2)
        $row[$arm]=@{ms=@($s.ms|Sort-Object)[$k];peak=@($s.peak|Sort-Object)[$k];allocated=@($s.delta|Sort-Object)[$k]}
    }
    $report.samples+=$trials
    $report.summaries+=$row
    Save
}
$report.status='passed'
Save
