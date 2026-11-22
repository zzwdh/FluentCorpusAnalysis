[CmdletBinding()]
param(
    [string]$SourceImage = (Join-Path $PSScriptRoot '../branding/LogoMaster.png'),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../src/WordZ.App/Assets')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$sourcePath = [IO.Path]::GetFullPath($SourceImage)
$assetPath = [IO.Path]::GetFullPath($OutputDirectory)
if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) { throw "Logo master not found: $sourcePath" }
[IO.Directory]::CreateDirectory($assetPath) | Out-Null
$source = [Drawing.Bitmap]::FromFile($sourcePath)

function Get-LogoPngBytes([int]$Size) {
    $bitmap = [Drawing.Bitmap]::new($Size, $Size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = $null
    $attributes = $null
    $stream = [IO.MemoryStream]::new()
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.Clear([Drawing.Color]::Transparent)
        $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
        $graphics.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
        $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $attributes = [Drawing.Imaging.ImageAttributes]::new()
        $attributes.SetWrapMode([Drawing.Drawing2D.WrapMode]::TileFlipXY)
        $graphics.DrawImage($source, [Drawing.Rectangle]::new(0, 0, $Size, $Size), 0, 0, $source.Width, $source.Height, [Drawing.GraphicsUnit]::Pixel, $attributes)
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    }
    finally {
        if ($attributes) { $attributes.Dispose() }
        if ($graphics) { $graphics.Dispose() }
        $bitmap.Dispose()
        $stream.Dispose()
    }
}

try {
    if ($source.Width -ne $source.Height) { throw 'The logo master must have a square canvas.' }

    # Keep the existing resource names used by the application and MSIX manifest.
    foreach ($size in @(44, 50, 150, 256)) {
        [IO.File]::WriteAllBytes((Join-Path $assetPath "Logo$size.png"), (Get-LogoPngBytes $size))
    }
    foreach ($baseSize in @(44, 50, 150)) {
        foreach ($scale in @(125, 150, 200, 400)) {
            $size = [int][Math]::Round($baseSize * $scale / 100.0, [MidpointRounding]::AwayFromZero)
            [IO.File]::WriteAllBytes((Join-Path $assetPath "Logo$baseSize.scale-$scale.png"), (Get-LogoPngBytes $size))
        }
    }

    # Shell selects default, dark unplated, or light unplated resources by context.
    $targetSizes = @(16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256)
    $targetImages = @{}
    foreach ($size in $targetSizes) {
        $png = Get-LogoPngBytes $size
        $targetImages[$size] = $png
        foreach ($suffix in @('', '_altform-unplated', '_altform-lightunplated')) {
            [IO.File]::WriteAllBytes((Join-Path $assetPath "Logo44.targetsize-${size}${suffix}.png"), $png)
        }
    }

    # PNG-compressed ICO frames preserve transparency at every shell/window size.
    $iconSizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
    $frames = @($iconSizes | ForEach-Object { ,$targetImages[$_] })
    $iconStream = [IO.File]::Create((Join-Path $assetPath 'WordZ.ico'))
    $writer = [IO.BinaryWriter]::new($iconStream)
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$iconSizes.Count)
        $offset = [uint32](6 + 16 * $iconSizes.Count)
        for ($index = 0; $index -lt $iconSizes.Count; $index++) {
            $dimension = if ($iconSizes[$index] -eq 256) { [byte]0 } else { [byte]$iconSizes[$index] }
            $writer.Write($dimension)
            $writer.Write($dimension)
            $writer.Write([byte]0)
            $writer.Write([byte]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$frames[$index].Length)
            $writer.Write($offset)
            $offset += [uint32]$frames[$index].Length
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
    }
    finally { $writer.Dispose() }
}
finally { $source.Dispose() }

Write-Output "Generated Fluent logo assets from $sourcePath into $assetPath"
