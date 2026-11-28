[CmdletBinding()]
param(
    [switch]$SkipRestore,
    [switch]$Performance,
    [switch]$Promote,
    [ValidateRange(30, 1800)][int]$SmokeTimeoutSeconds = 240,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../verification/architecture')
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'VerificationRules.ps1')
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $outputRoot.StartsWith($projectRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Verification output must stay inside this project.'
}
$runId = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$runRoot = Join-Path $outputRoot $runId
$publishRoot = Join-Path $runRoot 'publish'
$testRoot = Join-Path $runRoot 'tests'
$smokeRoot = Join-Path $runRoot 'ui'
$temporaryRoot = New-BuildScratch
foreach ($directory in @($runRoot, $testRoot, $smokeRoot, $temporaryRoot)) {
    [IO.Directory]::CreateDirectory($directory) | Out-Null
}
$summaryPath = Join-Path $runRoot 'summary.json'
$environmentNames = @(
    'TEMP', 'TMP', 'WORDZ_DATA_DIR', 'WORDZ_UI_SMOKE_DIR', 'WORDZ_UI_SMOKE_EXIT', 'WORDZ_UI_SMOKE_HEADLESS', 'WORDZ_AUDIT_PERFORMANCE',
    'CORPUSANALYSIS_DIAGNOSTICS_OFFLINE', 'CORPUSANALYSIS_EXPECT_PACKAGE_IDENTITY',
    'CORPUSANALYSIS_DIAGNOSTICS_SMOKE_DIR', 'CORPUSANALYSIS_LOCALIZATION_SMOKE_DIR', 'CORPUSANALYSIS_SENTRY_VERIFY_DIR'
)
$previousEnvironment = @{}
foreach ($name in $environmentNames) { $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$summary = [ordered]@{
    schemaVersion = 1; runId = $runId; startedUtc = [DateTimeOffset]::UtcNow.ToString('O'); completedUtc = $null
    success = $false; projectRoot = $projectRoot; configuration = 'Release'; runtimeIdentifier = 'win-x64'
    productVersion = $null; sdkVersion = $null; skipRestore = [bool]$SkipRestore
    performanceRequested = [bool]$Performance; publishDirectory = $publishRoot; promotedToDist = $false; promotedPath = $null
    tests = @(); ui = $null; performance = $null; dependencies = @(); sourceFiles = @(); artifacts = @(); error = $null
}

function Invoke-VerificationDotnet([string[]]$Arguments, [string]$LogName) {
    $logPath = Join-Path $runRoot $LogName
    Write-Host ('dotnet ' + ($Arguments -join ' '))
    & dotnet @Arguments 2>&1 | Tee-Object -FilePath $logPath | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed ($LASTEXITCODE). See $logPath" }
}

function Get-VerificationFile([string]$Path, [string]$RelativeTo, [switch]$BinaryVersion) {
    $file = Get-Item -LiteralPath $Path
    $record = [ordered]@{
        path = [IO.Path]::GetRelativePath($RelativeTo, $file.FullName).Replace('\', '/')
        bytes = $file.Length; sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    if ($BinaryVersion -and $file.Extension -in @('.exe', '.dll')) {
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName)
        $record.fileVersion = $version.FileVersion
        $record.productVersion = $version.ProductVersion
    }
    return $record
}

Push-Location $projectRoot
try {
    [Environment]::SetEnvironmentVariable('TEMP', $temporaryRoot, 'Process')
    [Environment]::SetEnvironmentVariable('TMP', $temporaryRoot, 'Process')
    [Environment]::SetEnvironmentVariable('WORDZ_DATA_DIR', (Join-Path $runRoot 'app-data'), 'Process')
    [Environment]::SetEnvironmentVariable('CORPUSANALYSIS_DIAGNOSTICS_OFFLINE', '1', 'Process')
    [Environment]::SetEnvironmentVariable('WORDZ_AUDIT_PERFORMANCE', $(if ($Performance) { '1' } else { $null }), 'Process')
    foreach ($name in @('WORDZ_UI_SMOKE_DIR', 'WORDZ_UI_SMOKE_EXIT', 'WORDZ_UI_SMOKE_HEADLESS', 'CORPUSANALYSIS_EXPECT_PACKAGE_IDENTITY', 'CORPUSANALYSIS_DIAGNOSTICS_SMOKE_DIR', 'CORPUSANALYSIS_LOCALIZATION_SMOKE_DIR', 'CORPUSANALYSIS_SENTRY_VERIFY_DIR')) {
        [Environment]::SetEnvironmentVariable($name, $null, 'Process')
    }
    [xml]$properties = Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props') -Raw
    $summary.productVersion = [string]$properties.Project.PropertyGroup.Version
    $summary.sdkVersion = (& dotnet --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'The pinned .NET SDK is unavailable.' }
    Invoke-VerificationDotnet -Arguments @('--info') -LogName 'dotnet-info.log'

    # Record all build inputs, including version/toolchain files omitted by older delivery manifests.
    $sourcePaths = @(
        foreach ($folder in @('src', 'tests', 'eng', 'packaging', 'tools', 'native')) {
            Get-ChildItem -LiteralPath (Join-Path $projectRoot $folder) -File -Recurse |
                Where-Object { $_.FullName -notmatch '[\\/](bin|obj|target)[\\/]' } | ForEach-Object FullName
        }
        foreach ($name in @('Directory.Build.props', 'global.json', 'WordZ.slnx', 'THIRD-PARTY-NOTICES.txt')) {
            Join-Path $projectRoot $name
        }
    ) | Sort-Object -Unique
    $summary.sourceFiles = @($sourcePaths | ForEach-Object { Get-VerificationFile -Path $_ -RelativeTo $projectRoot })

    $nativeTestLog = Join-Path $runRoot 'rust-tests.log'
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'BuildRustEngine.ps1') -Test 2>&1 | Tee-Object -FilePath $nativeTestLog | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Rust build or unit tests failed. See $nativeTestLog" }
    $summary.nativeTests = Get-VerificationFile -Path $nativeTestLog -RelativeTo $runRoot

    $suites = @(
        @{ name = 'core'; project = 'tests/WordZ.Core.Tests/WordZ.Core.Tests.csproj' },
        @{ name = 'diagnostics'; project = 'tests/WordZ.Diagnostics.Tests/WordZ.Diagnostics.Tests.csproj' },
        @{ name = 'application'; project = 'tests/WordZ.Application.Tests/WordZ.Application.Tests.csproj' }
    )
    foreach ($suite in $suites) {
        if (-not (Test-Path -LiteralPath $suite.project)) { throw "Missing test project: $($suite.project)" }
        if (-not $SkipRestore) {
            Invoke-VerificationDotnet -Arguments @('restore', $suite.project) -LogName ($suite.name + '-restore.log')
        }
        Invoke-VerificationDotnet -Arguments @(
            'test', $suite.project, '-c', 'Release', '--no-restore', '--disable-build-servers', '-m:1',
            '-p:UseSharedCompilation=false', '--logger', ('trx;LogFileName=' + $suite.name + '.trx'), '--results-directory', $testRoot
        ) -LogName ($suite.name + '-tests.log')
        $trxPath = Join-Path $testRoot ($suite.name + '.trx')
        [xml]$trx = Get-Content -LiteralPath $trxPath -Raw
        $counters = $trx.TestRun.ResultSummary.Counters
        if ($trx.TestRun.ResultSummary.outcome -ne 'Completed' -or [int]$counters.failed -ne 0 -or [int]$counters.passed -ne [int]$counters.executed -or [int]$counters.executed -eq 0) {
            throw "Test results are incomplete or unsuccessful: $trxPath"
        }
        $summary.tests += [ordered]@{
            name = $suite.name; project = $suite.project; total = [int]$counters.total; executed = [int]$counters.executed
            passed = [int]$counters.passed; failed = [int]$counters.failed; report = Get-VerificationFile -Path $trxPath -RelativeTo $runRoot
        }
    }

    # Publish only after every test suite passes, to a fresh directory outside all existing releases.
    $appProject = 'src/WordZ.App/WordZ.App.csproj'
    if (-not $SkipRestore) { Invoke-VerificationDotnet -Arguments @('restore', $appProject) -LogName 'app-restore.log' }
    Invoke-VerificationDotnet -Arguments @(
        'publish', $appProject, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--no-restore',
        '--disable-build-servers', '-m:1', '-p:UseSharedCompilation=false', '-p:PublishTrimmed=false', '-p:PublishSingleFile=false', '-o', $publishRoot
    ) -LogName 'publish.log'
    & (Join-Path $PSScriptRoot 'CollectLicenses.ps1') -OutputDirectory $publishRoot
    $executable = Join-Path $publishRoot 'FluentCorpusAnalysis.exe'
    foreach ($file in @('FluentCorpusAnalysis.exe', 'FluentCorpusAnalysis.dll', 'FluentCorpusAnalysis.pri', 'WordZ.Core.dll', 'WordZ.Application.dll', 'fluent_corpus_engine.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $publishRoot $file))) { throw "Missing publication file: $file" }
    }
    $publishedVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publishRoot 'FluentCorpusAnalysis.dll')).ProductVersion.Split('+')[0]
    if ($publishedVersion -ne $summary.productVersion) { throw 'Published application version does not match Directory.Build.props.' }

    [Environment]::SetEnvironmentVariable('WORDZ_DATA_DIR', (Join-Path $runRoot 'app-data'), 'Process')
    [Environment]::SetEnvironmentVariable('WORDZ_UI_SMOKE_DIR', $smokeRoot, 'Process')
    [Environment]::SetEnvironmentVariable('WORDZ_UI_SMOKE_EXIT', '1', 'Process')
    [Environment]::SetEnvironmentVariable('WORDZ_UI_SMOKE_HEADLESS', '1', 'Process')
    $smokeStartedUtc = [DateTimeOffset]::UtcNow
    # Launch directly so shell activation cannot stall before the smoke timeout starts.
    $startInfo = [Diagnostics.ProcessStartInfo]::new($executable)
    $startInfo.WorkingDirectory = $publishRoot
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $process = [Diagnostics.Process]::Start($startInfo)
    try {
        $deadline = [DateTimeOffset]::UtcNow.AddSeconds($SmokeTimeoutSeconds)
        while (-not $process.WaitForExit(1000)) {
            if ([DateTimeOffset]::UtcNow -ge $deadline) {
                $process.Kill($true)
                $process.WaitForExit()
                throw "UI verification exceeded $SmokeTimeoutSeconds seconds. See $smokeRoot"
            }
        }
        $exitCode = $process.ExitCode
        $uiReportPath = Join-Path $smokeRoot 'ui-smoke.json'
        $summary.ui = [ordered]@{ exitCode = $exitCode; startedUtc = $smokeStartedUtc.ToString('O'); success = $false; reportPath = $uiReportPath }
        $uiReport = Read-VerifiedUiReport -Path $uiReportPath -StartedUtc $smokeStartedUtc -ExitCode $exitCode
        $summary.ui = [ordered]@{
            exitCode = $exitCode; startedUtc = $smokeStartedUtc.ToString('O'); success = $uiReport.success; checks = @($uiReport.checks).Count
            successfulChecks = @($uiReport.checks | Where-Object success -eq $true).Count
            notificationFallbackChecks = @($uiReport.checks | Where-Object { $_.route -eq 'notification_registration' -and $_.fallback -eq $true }).Count
            report = Get-VerificationFile -Path $uiReportPath -RelativeTo $runRoot
            packageIdentityTested = $false
        }
        if ($Performance) {
            $resultPerformancePath = Join-Path $smokeRoot 'audit-results-performance.json'
            if (-not (Test-Path -LiteralPath $resultPerformancePath -PathType Leaf)) { throw 'The requested result-table performance report was not produced.' }
            $summary.ui.resultTablePerformance = Get-VerificationFile -Path $resultPerformancePath -RelativeTo $runRoot
        }
    }
    finally {
        if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }

    if ($Performance) {
        $benchProject = 'tools/WordZ.Bench/WordZ.Bench.csproj'
        if (-not $SkipRestore) { Invoke-VerificationDotnet -Arguments @('restore', $benchProject) -LogName 'performance-restore.log' }
        $performancePath = Join-Path $runRoot 'acceleration.json'
        Invoke-VerificationDotnet -Arguments @('run', '--project', $benchProject, '-c', 'Release', '--no-restore', '--', '--acceleration', '--output', $performancePath) -LogName 'performance.log'
        $performanceReport = Get-Content -LiteralPath $performancePath -Raw | ConvertFrom-Json
        if ($performanceReport.status -ne 'passed') { throw "Performance harness failed: $performancePath" }
        $summary.performance = Get-VerificationFile -Path $performancePath -RelativeTo $runRoot
    }

    foreach ($folder in @('src', 'tests', 'tools')) {
        foreach ($assetFile in Get-ChildItem -LiteralPath (Join-Path $projectRoot $folder) -Filter 'project.assets.json' -File -Recurse | Where-Object { $_.Directory.Name -eq 'obj' }) {
            $assets = Get-Content -LiteralPath $assetFile.FullName -Raw | ConvertFrom-Json -AsHashtable
            $summary.dependencies += [ordered]@{
                project = [IO.Path]::GetRelativePath($projectRoot, $assets.project.restore.projectPath).Replace('\', '/')
                assets = Get-VerificationFile -Path $assetFile.FullName -RelativeTo $projectRoot
                packages = @($assets.libraries.Keys | Where-Object { $assets.libraries[$_].type -eq 'package' } | Sort-Object | ForEach-Object {
                    @{ nameVersion = $_; sha512 = $assets.libraries[$_].sha512 }
                })
            }
        }
    }
    foreach ($inputFile in $summary.sourceFiles) {
        $current = Get-VerificationFile -Path (Join-Path $projectRoot $inputFile.path) -RelativeTo $projectRoot
        if ($current.sha256 -ne $inputFile.sha256) { throw "Source changed during verification: $($inputFile.path). Run verification again after edits finish." }
    }
    $summary.artifacts = @(Get-ChildItem -LiteralPath $publishRoot -File -Recurse | Sort-Object FullName | ForEach-Object {
        Get-VerificationFile -Path $_.FullName -RelativeTo $publishRoot -BinaryVersion
    })
    if ($Promote) {
        $promotedPath = Join-Path $projectRoot ('dist/FluentCorpusAnalysis-verified-' + $runId)
        if (Test-Path -LiteralPath $promotedPath) { throw "Promotion directory already exists: $promotedPath" }
        $readyPath = Join-Path $runRoot 'ready-for-promotion'
        Copy-Item -LiteralPath $publishRoot -Destination $readyPath -Recurse
        foreach ($artifact in $summary.artifacts) {
            $copyHash = (Get-FileHash -LiteralPath (Join-Path $readyPath $artifact.path) -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($copyHash -ne $artifact.sha256) { throw "Promoted file differs from the verified publication: $($artifact.path)" }
        }
        $distRoot = Join-Path $projectRoot 'dist'
        [IO.Directory]::CreateDirectory($distRoot) | Out-Null
        if (-not [IO.Path]::GetFullPath($readyPath).StartsWith($runRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
            -not [IO.Path]::GetFullPath($promotedPath).StartsWith($distRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Promotion paths must stay inside the verification run and project dist directories.'
        }
        Move-Item -LiteralPath $readyPath -Destination $promotedPath
        $summary.promotedToDist = $true
        $summary.promotedPath = $promotedPath
    }
    $summary.success = $true
}
catch {
    $summary.error = $_.Exception.ToString()
    $summary['failedBuildScratch'] = $temporaryRoot
    throw
}
finally {
    try {
        if ($summary.artifacts.Count -eq 0 -and (Test-Path -LiteralPath $publishRoot)) {
            $summary.artifacts = @(Get-ChildItem -LiteralPath $publishRoot -File -Recurse | Sort-Object FullName | ForEach-Object {
                Get-VerificationFile -Path $_.FullName -RelativeTo $publishRoot -BinaryVersion
            })
        }
        $summary.completedUtc = [DateTimeOffset]::UtcNow.ToString('O')
        [IO.File]::WriteAllText($summaryPath, ($summary | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
        Write-Host ('Verification summary: ' + $summaryPath)
    }
    finally {
        foreach ($name in $environmentNames) { [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name], 'Process') }
        Pop-Location
    }
}
Complete-BuildScratch $temporaryRoot
[pscustomobject]@{ Success = $summary.success; RunId = $runId; SummaryPath = $summaryPath; PublishDirectory = $publishRoot; PromotedPath = $summary.promotedPath }
