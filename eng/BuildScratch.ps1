# Only runs created beneath this root and marked complete by a successful build are eligible.
function Get-BuildScratchRoot {
    $root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../work/build-scratch'))
    for ($parent = [IO.DirectoryInfo]::new($root); $null -ne $parent; $parent = $parent.Parent) {
        if ($parent.Exists -and ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Build scratch path crosses a link: $($parent.FullName)"
        }
    }
    return $root
}

function New-BuildScratch {
    $path = Join-Path (Get-BuildScratchRoot) ([guid]::NewGuid().ToString('N'))
    return [IO.Directory]::CreateDirectory($path).FullName
}

function Remove-CompletedBuildScratch([string]$Root, [string]$Id) {
    if ($Id -cnotmatch '^[0-9a-f]{32}$') { throw "Invalid scratch run ID: $Id" }
    $path = [IO.Path]::GetFullPath((Join-Path $Root $Id))
    if ([IO.Path]::GetDirectoryName($path) -ne (Get-BuildScratchRoot)) { throw "Unexpected scratch path: $path" }
    $marker = "$path.complete"
    if (![IO.File]::Exists($marker)) { return }
    try {
        # An exclusive marker handle serializes the build hook and the retry task.
        $lock = [IO.File]::Open($marker, 'Open', 'Read', 'None')
        try {
            if ([IO.Directory]::Exists($path)) {
                $run = Get-Item -LiteralPath $path -Force -ErrorAction Stop
                if (($run.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                    (Get-ChildItem -LiteralPath $path -Force -Recurse -Attributes ReparsePoint -ErrorAction Stop | Select-Object -First 1)) {
                    throw "Scratch contains a link: $path"
                }
                Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
            }
        }
        finally { $lock.Dispose() }
        [IO.File]::Delete($marker)
    }
    catch {
        if ([IO.File]::Exists($marker)) { Write-Warning "Build cleanup pending for $Id. $($_.Exception.Message)" }
    }
}

function Complete-BuildScratch([string]$Path) {
    $root = Get-BuildScratchRoot
    $full = [IO.Path]::GetFullPath($Path)
    $id = [IO.Path]::GetFileName($full)
    if ([IO.Path]::GetDirectoryName($full) -ne $root -or $id -cnotmatch '^[0-9a-f]{32}$') {
        throw "Not a build scratch directory: $full"
    }
    if (![IO.Directory]::Exists($full)) { return }
    $marker = "$full.complete"
    if (![IO.File]::Exists($marker)) {
        [IO.File]::Open($marker, 'CreateNew', 'Write', 'None').Dispose()
    }
    Remove-CompletedBuildScratch $root $id
}

function Invoke-PendingBuildCleanup {
    $root = Get-BuildScratchRoot
    if (![IO.Directory]::Exists($root)) { return }
    foreach ($marker in Get-ChildItem -LiteralPath $root -Filter '*.complete' -File -ErrorAction Stop) {
        if ($marker.BaseName -cmatch '^[0-9a-f]{32}$' -and !($marker.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-CompletedBuildScratch $root $marker.BaseName
        }
    }
}

if ($MyInvocation.InvocationName -ne '.') { Invoke-PendingBuildCleanup }
