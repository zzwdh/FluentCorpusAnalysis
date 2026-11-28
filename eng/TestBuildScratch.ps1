[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'

function Assert-ScratchCase([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}

# Run the real helper in a disposable project so pending markers belonging to
# actual builds are never inspected or removed by these tests.
$workRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../work'))
$fixture = Join-Path $workRoot ('scratch-policy-test-' + [guid]::NewGuid().ToString('N'))
$fixtureEng = [IO.Directory]::CreateDirectory((Join-Path $fixture 'eng')).FullName
$fixtureHelper = Join-Path $fixtureEng 'BuildScratch.ps1'
$junction = $null
try {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'BuildScratch.ps1') -Destination $fixtureHelper
    . $fixtureHelper
    $root = Get-BuildScratchRoot
    Assert-ScratchCase ($root -eq [IO.Path]::GetFullPath((Join-Path $fixture 'work/build-scratch'))) 'Fixture did not isolate the scratch root.'
    $active = New-BuildScratch
    $completed = New-BuildScratch
    [IO.File]::WriteAllText((Join-Path $active 'partial.txt'), 'ongoing')
    [IO.File]::WriteAllText((Join-Path $completed 'payload.txt'), 'completed')
    Invoke-PendingBuildCleanup
    Assert-ScratchCase ([IO.Directory]::Exists($completed)) 'An unmarked run was deleted.'
    Complete-BuildScratch -Path $completed
    Assert-ScratchCase (!([IO.Directory]::Exists($completed)) -and !([IO.File]::Exists("$completed.complete"))) 'Completed work was retained.'
    Assert-ScratchCase ([IO.File]::Exists((Join-Path $active 'partial.txt'))) 'Completing another run deleted active work.'

    $pending = New-BuildScratch
    $busyFile = Join-Path $pending 'in-use.txt'
    $busy = [IO.File]::Open($busyFile, 'CreateNew', 'Write', 'None')
    try {
        Complete-BuildScratch -Path $pending
        Assert-ScratchCase ([IO.File]::Exists($busyFile) -and [IO.File]::Exists("$pending.complete")) 'Locked scratch was not queued for retry.'
    }
    finally { $busy.Dispose() }
    Invoke-PendingBuildCleanup
    Invoke-PendingBuildCleanup
    Assert-ScratchCase (!([IO.Directory]::Exists($pending)) -and !([IO.File]::Exists("$pending.complete"))) 'Retry did not finish a previously locked run.'

    $outside = [IO.Directory]::CreateDirectory((Join-Path $fixture ([guid]::NewGuid().ToString('N')))).FullName
    $sentinel = Join-Path $outside 'keep.txt'
    [IO.File]::WriteAllText($sentinel, 'protected')
    $unknown = [IO.Directory]::CreateDirectory((Join-Path $root 'not-a-run')).FullName
    [IO.File]::WriteAllText("$unknown.complete", '')
    foreach ($invalid in @($root, $outside, $unknown)) {
        $rejected = $false
        try { Complete-BuildScratch -Path $invalid }
        catch { $rejected = $true }
        Assert-ScratchCase $rejected "Accepted an out-of-scope target: $invalid"
    }
    Invoke-PendingBuildCleanup
    Assert-ScratchCase ([IO.Directory]::Exists($unknown) -and [IO.File]::Exists($sentinel)) 'Cleanup crossed a scope boundary.'

    $linked = New-BuildScratch
    $junction = Join-Path $linked 'linked'
    New-Item -ItemType Junction -Path $junction -Target $outside | Out-Null
    Complete-BuildScratch -Path $linked
    Assert-ScratchCase ([IO.Directory]::Exists($junction) -and [IO.File]::Exists($sentinel)) 'Cleanup followed or removed a junction.'
    [IO.Directory]::Delete($junction, $false)
    $junction = $null
    Invoke-PendingBuildCleanup
    Assert-ScratchCase (!([IO.Directory]::Exists($linked)) -and [IO.File]::Exists($sentinel) -and [IO.Directory]::Exists($active)) 'Retry after junction removal affected other files.'
    Write-Output 'Build scratch cleanup regression checks passed.'
}
finally {
    if ($junction -and [IO.Directory]::Exists($junction)) { [IO.Directory]::Delete($junction, $false) }
    $resolved = (Get-Item -LiteralPath $fixture -Force).FullName
    if ([IO.Path]::GetDirectoryName($resolved) -ne $workRoot -or [IO.Path]::GetFileName($resolved) -cnotmatch '^scratch-policy-test-[0-9a-f]{32}$') {
        throw "Refusing to remove unexpected fixture: $resolved"
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
