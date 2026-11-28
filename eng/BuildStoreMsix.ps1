[CmdletBinding()]
param(
    [switch]$SkipPublish,
    [string]$PublishDirectory,
    [string]$IdentityFile = (Join-Path $PSScriptRoot '../packaging/store-identity.json'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/store'),
    [switch]$SkipRestore
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildScratch.ps1')
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$outputRoot = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $outputRoot.StartsWith($taskRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The package output must stay inside this project.'
}
[xml]$properties = Get-Content -LiteralPath (Join-Path $taskRoot 'Directory.Build.props') -Raw
$productVersion = [string]$properties.Project.PropertyGroup.Version
if ($productVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'Version must have three numeric components.' }
$packageVersion = $productVersion + '.0'
$identity = Get-Content -LiteralPath $IdentityFile -Raw | ConvertFrom-Json
if ($identity.Name -notmatch '^[A-Za-z0-9][A-Za-z0-9.-]{2,49}$' -or $identity.Publisher -notmatch '^CN=\S' -or [string]::IsNullOrWhiteSpace($identity.PublisherDisplayName)) {
    throw 'Provide the exact Package Name, Publisher and PublisherDisplayName from Partner Center.'
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
$publishRoot = $null
$stageRoot = New-BuildScratch
if ($SkipPublish) {
    if ([string]::IsNullOrWhiteSpace($PublishDirectory)) {
        throw '-SkipPublish requires -PublishDirectory. Pass the exact verified publication directory.'
    }
    $publishRoot = [IO.Path]::GetFullPath($PublishDirectory)
    if (-not $publishRoot.StartsWith($taskRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The publication directory must stay inside this project.'
    }
    if (-not (Test-Path -LiteralPath $publishRoot -PathType Container)) { throw 'The publication directory does not exist.' }
}
else {
    if (-not [string]::IsNullOrWhiteSpace($PublishDirectory)) { throw '-PublishDirectory requires -SkipPublish.' }
    # A fresh output prevents PreserveNewest from retaining older dependencies
    # when moving from a preview library to a stable release with older timestamps.
    $publishRoot=Join-Path $stageRoot 'publish'
    Push-Location $taskRoot
    try {
        [string[]]$restoreArgs = @()
        if ($SkipRestore) { $restoreArgs = @('--no-restore') }
        & dotnet publish './src/WordZ.App/WordZ.App.csproj' @restoreArgs -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:PublishTrimmed=false -p:PublishSingleFile=false -o $publishRoot
        if ($LASTEXITCODE -ne 0) { throw 'App publication failed.' }
    }
    finally { Pop-Location }
    & (Join-Path $PSScriptRoot 'CollectLicenses.ps1') -OutputDirectory $publishRoot
}
foreach ($file in @('FluentCorpusAnalysis.exe','FluentCorpusAnalysis.dll','FluentCorpusAnalysis.pri','WordZ.Core.dll','WordZ.Application.dll','fluent_corpus_engine.dll','coreclr.dll','Microsoft.ui.xaml.dll','Microsoft.WindowsAppRuntime.dll','Sentry.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $publishRoot $file))) { throw "Missing published runtime file: $file" }
}
$binaryVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publishRoot 'FluentCorpusAnalysis.dll')).ProductVersion.Split('+')[0]
if ($binaryVersion -ne $productVersion) { throw "Published version $binaryVersion differs from $productVersion." }
[xml]$coreProject=Get-Content -LiteralPath (Join-Path $taskRoot 'src/WordZ.Core/WordZ.Core.csproj') -Raw
$expectedSqliteVersion=($coreProject.Project.ItemGroup.PackageReference | Where-Object Include -eq 'Microsoft.Data.Sqlite').Version
$actualSqliteVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publishRoot 'Microsoft.Data.Sqlite.dll')).ProductVersion.Split('+')[0]
if ($actualSqliteVersion -ne $expectedSqliteVersion) { throw "Stale SQLite dependency: $actualSqliteVersion; expected $expectedSqliteVersion." }
$sdkRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
$sdkDirectory = Get-ChildItem -LiteralPath $sdkRoot -Directory | Where-Object { $_.Name -match '^10\.0\.\d+\.0$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'x64/makeappx.exe')) } | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $sdkDirectory) { throw 'A Windows SDK containing MakeAppx is required.' }
$makeappx = Join-Path $sdkDirectory.FullName 'x64/makeappx.exe'
$payloadRoot = Join-Path $stageRoot 'payload'
[IO.Directory]::CreateDirectory($payloadRoot) | Out-Null
[IO.Directory]::CreateDirectory($outputRoot) | Out-Null
Copy-Item -Path (Join-Path $publishRoot '*') -Destination $payloadRoot -Recurse -Force
# Symbols stay in the build output, rather than shipping source paths to customers.
Get-ChildItem -LiteralPath $payloadRoot -File -Recurse -Filter '*.pdb' | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
$template = Get-Content -LiteralPath (Join-Path $taskRoot 'packaging/AppxManifest.template.xml') -Raw
$manifest = $template.Replace('__IDENTITY_NAME__',[Security.SecurityElement]::Escape($identity.Name)).Replace('__PUBLISHER__',[Security.SecurityElement]::Escape($identity.Publisher)).Replace('__PUBLISHER_DISPLAY_NAME__',[Security.SecurityElement]::Escape($identity.PublisherDisplayName)).Replace('__VERSION__',$packageVersion)
if ($manifest.Contains('__')) { throw 'Unresolved manifest placeholder.' }
[IO.File]::WriteAllText((Join-Path $payloadRoot 'AppxManifest.xml'),$manifest,[Text.UTF8Encoding]::new($false))
foreach ($logo in @(@('Logo44.png',44),@('Logo50.png',50),@('Logo150.png',150))) {
    $bytes = [IO.File]::ReadAllBytes((Join-Path $payloadRoot ('Assets/' + $logo[0])))
    [Array]::Reverse($bytes,16,4); [Array]::Reverse($bytes,20,4)
    if ([BitConverter]::ToInt32($bytes,16) -ne $logo[1] -or [BitConverter]::ToInt32($bytes,20) -ne $logo[1]) { throw "Unexpected image dimensions for $($logo[0])." }
}
$packagePath = Join-Path $outputRoot ('FluentCorpusAnalysis_' + $packageVersion + '_x64.msix')
$packOutput = & $makeappx pack /d $payloadRoot /p $packagePath /h SHA256 /o 2>&1
$packExit = $LASTEXITCODE
[IO.File]::WriteAllLines((Join-Path $stageRoot 'makeappx.log'),[string[]]$packOutput)
if ($packExit -ne 0) { $packOutput | Select-Object -Last 20 | Write-Output; throw "MakeAppx failed ($packExit). See $stageRoot/makeappx.log" }
Copy-Item -LiteralPath (Join-Path $payloadRoot 'AppxManifest.xml') -Destination (Join-Path $outputRoot 'AppxManifest.xml') -Force
Copy-Item -LiteralPath (Join-Path $stageRoot 'makeappx.log') -Destination (Join-Path $outputRoot 'makeappx.log') -Force
foreach ($listing in Get-ChildItem -LiteralPath (Join-Path $taskRoot 'store') -File) { Copy-Item -LiteralPath $listing.FullName -Destination (Join-Path $outputRoot $listing.Name) -Force }
$verification = [ordered]@{
    product = 'FluentCorpusAnalysis'; productVersion = $productVersion; packageVersion = $packageVersion
    identityName = $identity.Name; publisher = $identity.Publisher; publisherDisplayName = $identity.PublisherDisplayName
    architecture = 'x64'; languages = @('zh-CN','en-US'); minWindowsVersion = '10.0.22000.0'
    packagePath = $packagePath; bytes = (Get-Item -LiteralPath $packagePath).Length
    makeAppxSemanticValidation = 'passed'; signing = 'unsigned-store-submission'
    storeAcceptance = 'not-submitted'; payloadDirectory = $null; makeAppxLog = (Join-Path $outputRoot 'makeappx.log')
}
[IO.File]::WriteAllText((Join-Path $outputRoot 'package-verification.json'),($verification | ConvertTo-Json -Depth 6))
Complete-BuildScratch $stageRoot
Write-Output ('MSIX: ' + $packagePath)
Write-Output ('Version: ' + $packageVersion + '; architecture: x64; size: ' + [Math]::Round($verification.bytes / 1MB,2) + ' MiB')
