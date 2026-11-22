param([switch]$PrintPath)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
function Find-Application {
    $candidates = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'dist') -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $taskDirectory = $_.FullName
    foreach ($taskBaseName in @('FluentCorpusAnalysis', 'CorpusAnalysis.WinUI', 'WordZ')) {
        $taskDll = Join-Path $taskDirectory ($taskBaseName + '.dll')
        $taskExe = Join-Path $taskDirectory ($taskBaseName + '.exe')
        $taskPri = Join-Path $taskDirectory ($taskBaseName + '.pri')
        if ((Test-Path -LiteralPath $taskDll) -and (Test-Path -LiteralPath $taskExe) -and (Test-Path -LiteralPath $taskPri)) {
            $taskVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($taskDll).FileVersion
            $taskBrandPriority = switch ($taskBaseName) { 'FluentCorpusAnalysis' { 2 } 'CorpusAnalysis.WinUI' { 1 } default { 0 } }
            [pscustomobject]@{ Path = $taskExe; CurrentBrand = $taskBrandPriority; Version = [version]$taskVersion; Modified = (Get-Item -LiteralPath $taskDll).LastWriteTimeUtc }
        }
    }
    })
    return ($candidates | Sort-Object CurrentBrand, Version, Modified -Descending | Select-Object -First 1).Path
}
$application = Find-Application
if (-not $application) {
    & (Join-Path $PSScriptRoot 'Build.ps1')
    $application = Find-Application
    if (-not $application) { throw '构建完成后未找到完整可运行目录。' }
}
if ($PrintPath) { Write-Output $application; return }
Start-Process -FilePath $application -WorkingDirectory (Split-Path -Parent $application) -WindowStyle Hidden
