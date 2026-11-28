[CmdletBinding()]
param(
    [ValidateSet('x86_64-pc-windows-msvc', 'x86_64-pc-windows-gnu')]
    [string]$Target,
    [switch]$Test
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$cargo = 'cargo'
$portable = Join-Path $root 'work/rust-tools/portable/bin'
if (-not $Target) {
    $Target = if (Test-Path -LiteralPath (Join-Path $portable 'cargo.exe')) { 'x86_64-pc-windows-gnu' } else { 'x86_64-pc-windows-msvc' }
}
if ($Target -eq 'x86_64-pc-windows-gnu' -and (Test-Path -LiteralPath (Join-Path $portable 'cargo.exe'))) {
    $env:PATH = $portable + [IO.Path]::PathSeparator + $env:PATH
    $env:CARGO_HOME = Join-Path $root 'work/rust-tools/cargo-home'
    $cargo = Join-Path $portable 'cargo.exe'
}
$arguments = @('--release', '--offline', '--locked', '--target', $Target,
    '--manifest-path', (Join-Path $root 'native/Cargo.toml'), '--target-dir', (Join-Path $root 'work/rust-build'))
if ($Test) {
    & rustc -vV
    & $cargo --version
    & $cargo test @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Rust engine tests failed.' }
}
& $cargo build @arguments
if ($LASTEXITCODE -ne 0) { throw 'Rust engine build failed.' }
$sysroot = (& rustc --print sysroot).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Unable to locate Rust standard library notices.' }
$notice = Join-Path $sysroot 'share/doc/rust/COPYRIGHT-library.html'
$output = Join-Path $root "work/rust-build/$Target/release"
Copy-Item -LiteralPath $notice -Destination (Join-Path $output 'COPYRIGHT-library.html') -Force
