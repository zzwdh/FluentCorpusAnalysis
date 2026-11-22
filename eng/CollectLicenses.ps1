[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$assetsFile = Join-Path $projectRoot 'src/WordZ.App/obj/project.assets.json'
$assets = Get-Content -LiteralPath $assetsFile -Raw | ConvertFrom-Json -AsHashtable
$licenseRoot = Join-Path $OutputDirectory 'Licenses'
[IO.Directory]::CreateDirectory($licenseRoot) | Out-Null
$manifest = [Collections.Generic.List[string]]::new()
$manifest.Add('FluentCorpusAnalysis dependency notice index')
foreach ($key in ($assets.libraries.Keys | Sort-Object)) {
    $library = $assets.libraries[$key]
    if ($library.type -ne 'package') { continue }
    $packagePath = $null
    foreach ($packageRoot in $assets.packageFolders.Keys) {
        $candidate = Join-Path $packageRoot $library.path
        if (Test-Path -LiteralPath $candidate) { $packagePath = $candidate; break }
    }
    $manifest.Add($key + ' https://www.nuget.org/packages/' + $key)
    if (-not $packagePath) { continue }
    $packageDirectory = Join-Path $licenseRoot ($key -replace '/', '-')
    $files = Get-ChildItem -LiteralPath $packagePath -File -Recurse -Depth 2 |
        Where-Object { $_.Name -match '(?i)^(license|licence|copying|third.?party|notice)' -and $_.Extension -in @('.txt','.md','.rtf','') }
    foreach ($file in $files) {
        [IO.Directory]::CreateDirectory($packageDirectory) | Out-Null
        $relativeName = [IO.Path]::GetRelativePath($packagePath, $file.FullName) -replace '[\\/]', '_'
        Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $packageDirectory $relativeName) -Force
    }
}
[IO.File]::WriteAllLines((Join-Path $licenseRoot 'DEPENDENCIES.txt'), $manifest)
$win2dLicenseDirectory = Join-Path $licenseRoot 'Microsoft.Graphics.Win2D'
[IO.Directory]::CreateDirectory($win2dLicenseDirectory) | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot 'packaging/Win2D-LICENSE.txt') -Destination (Join-Path $win2dLicenseDirectory 'LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'THIRD-PARTY-NOTICES.txt') -Destination (Join-Path $OutputDirectory 'FLUENTCORPUSANALYSIS-THIRD-PARTY-NOTICES.txt') -Force
$dotnetDirectory = Split-Path -Parent (Get-Command dotnet).Source
foreach ($notice in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
    $source = Join-Path $dotnetDirectory $notice
    if (Test-Path -LiteralPath $source) {
        $destination = Join-Path $licenseRoot 'Microsoft.NET'
        [IO.Directory]::CreateDirectory($destination) | Out-Null
        Copy-Item -LiteralPath $source -Destination (Join-Path $destination $notice) -Force
    }
}
$additional = @'
Microsoft.Data.Sqlite: Copyright (c) Microsoft Corporation. MIT License.
SQLite: public domain, with the bundled provider's applicable notices.
PdfPig 0.1.16: Apache License 2.0. Authors: UglyToad and contributors.
https://github.com/UglyToad/PdfPig
The Apache 2.0 license text is included in Microsoft.NET/ThirdPartyNotices.txt.
See each package's NuGet entry in DEPENDENCIES.txt for provenance and package license metadata.
'@
[IO.File]::WriteAllText((Join-Path $licenseRoot 'ADDITIONAL-NOTICES.txt'), $additional)
