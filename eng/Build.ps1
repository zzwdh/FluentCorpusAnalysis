[CmdletBinding()]
param([switch]$Test, [switch]$SkipRestore)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ($Test) {
    # The same gate covers all three suites and the real WinUI workflow before promotion.
    $verified = & (Join-Path $PSScriptRoot 'Verify.ps1') -SkipRestore:$SkipRestore -Promote
    Write-Output ('可运行目录：' + $verified.PromotedPath)
    Write-Output ('验证记录：' + $verified.SummaryPath)
    return
}
$runId = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$scratch = New-BuildScratch
$publishRoot = Join-Path $scratch 'publish'
$temporaryRoot = Join-Path $scratch 'temp'
$previousTemp = [Environment]::GetEnvironmentVariable('TEMP', 'Process')
$previousTmp = [Environment]::GetEnvironmentVariable('TMP', 'Process')
[IO.Directory]::CreateDirectory($temporaryRoot) | Out-Null
Push-Location $projectRoot
try {
    [Environment]::SetEnvironmentVariable('TEMP', $temporaryRoot, 'Process')
    [Environment]::SetEnvironmentVariable('TMP', $temporaryRoot, 'Process')
    if (-not $SkipRestore) {
        & dotnet restore './src/WordZ.App/WordZ.App.csproj'
        if ($LASTEXITCODE -ne 0) { throw '依赖还原失败。' }
    }
    & dotnet publish './src/WordZ.App/WordZ.App.csproj' -c Release -r win-x64 --self-contained true --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:PublishTrimmed=false -p:PublishSingleFile=false -o $publishRoot
    if ($LASTEXITCODE -ne 0) { throw '应用构建失败。' }
    & (Join-Path $PSScriptRoot 'CollectLicenses.ps1') -OutputDirectory $publishRoot
    foreach ($file in @('FluentCorpusAnalysis.exe', 'FluentCorpusAnalysis.dll', 'FluentCorpusAnalysis.pri', 'fluent_corpus_engine.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $publishRoot $file))) { throw "发布目录缺少文件：$file" }
    }
    $destination = Join-Path $projectRoot ('dist/FluentCorpusAnalysis-build-' + $runId)
    if (Test-Path -LiteralPath $destination) { throw '发布目录已存在。' }
    $workRoot = Join-Path $projectRoot 'work'
    $distRoot = Join-Path $projectRoot 'dist'
    [IO.Directory]::CreateDirectory($distRoot) | Out-Null
    if (-not [IO.Path]::GetFullPath($publishRoot).StartsWith($workRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        -not [IO.Path]::GetFullPath($destination).StartsWith($distRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw '发布路径必须位于当前项目。'
    }
    Move-Item -LiteralPath $publishRoot -Destination $destination
    Write-Output ('可运行目录：' + $destination)
    Write-Output '本次仅构建；完整验证请使用 ./eng/Build.ps1 -Test。'
}
finally {
    [Environment]::SetEnvironmentVariable('TEMP', $previousTemp, 'Process')
    [Environment]::SetEnvironmentVariable('TMP', $previousTmp, 'Process')
    Pop-Location
}
Complete-BuildScratch $scratch
