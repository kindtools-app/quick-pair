# The Quick Pair mark (open ring + tail ending in a dot), for icons and Store logos.
# Same shape as src\DeviceTray.App\Services\QuickPairGlyph.cs. Dot-source this file, then call Draw-QuickPairGlyph.
Add-Type -AssemblyName System.Drawing

# Draws the mark in white into the square ($x, $y, $size) of graphics $g. Small sizes: draw large and scale down.
function Draw-QuickPairGlyph($g, [float]$x, [float]$y, [float]$size) {
    $u = [Math]::Max(256, [int][Math]::Ceiling($size))   # never upscale: large art stays sharp
    $big = New-Object System.Drawing.Bitmap $u, $u
    $bg = [System.Drawing.Graphics]::FromImage($big)
    $bg.SmoothingMode = 'AntiAlias'; $bg.PixelOffsetMode = 'HighQuality'
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), (0.115 * $u)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $bg.DrawArc($pen, 0.13 * $u, 0.13 * $u, 0.66 * $u, 0.66 * $u, 60, 300)
    $bg.DrawLine($pen, 0.60 * $u, 0.60 * $u, 0.74 * $u, 0.74 * $u)
    $bg.FillEllipse([System.Drawing.Brushes]::White, 0.70 * $u, 0.70 * $u, 0.22 * $u, 0.22 * $u)
    $bg.Dispose(); $pen.Dispose()
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($big, $x, $y, $size, $size)
    $big.Dispose()
}
