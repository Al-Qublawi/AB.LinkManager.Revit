<#
.SYNOPSIS
    Draws the AB Link Manager ribbon icon and product logo.

.DESCRIPTION
    Two model sheets (isometric diamonds) joined by a chain link, in the AB Adv Tools colours. Drawn at
    128 px and downsampled so the 16 and 32 px ribbon images stay crisp. Writes
    src\AB.LinkManager.Addin\Resources\Icons\links_*.png, assets\logo.png and installer\product.ico.

.EXAMPLE
    .\tools\make-icons.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repo   = Split-Path -Parent $PSScriptRoot
$icons  = Join-Path $repo 'src\AB.LinkManager.Addin\Resources\Icons'
$assets = Join-Path $repo 'assets'
New-Item -ItemType Directory -Force -Path $icons, $assets, (Join-Path $repo 'installer') | Out-Null

$navy   = [System.Drawing.Color]::FromArgb(23, 34, 48)
$accent = [System.Drawing.Color]::FromArgb(31, 111, 235)
$light  = [System.Drawing.Color]::FromArgb(150, 175, 205)

function Diamond([System.Drawing.Graphics] $g, [float] $cx, [float] $cy, [float] $w, [float] $h, $fill, $line, [float] $s) {
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($cx * $s), (($cy - $h) * $s))),
        (New-Object System.Drawing.PointF((($cx + $w) * $s), ($cy * $s))),
        (New-Object System.Drawing.PointF(($cx * $s), (($cy + $h) * $s))),
        (New-Object System.Drawing.PointF((($cx - $w) * $s), ($cy * $s))))
    $brush = New-Object System.Drawing.SolidBrush($fill)
    $pen = New-Object System.Drawing.Pen($line, (5 * $s))
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.FillPolygon($brush, $pts); $g.DrawPolygon($pen, $pts)
    $brush.Dispose(); $pen.Dispose()
}

function Link([System.Drawing.Graphics] $g, [float] $x, [float] $y, [float] $angle, $line, [float] $s) {
    # One chain link: a rounded rectangle outline, rotated.
    $state = $g.Save()
    $g.TranslateTransform(($x * $s), ($y * $s)); $g.RotateTransform($angle)
    $w = 40 * $s; $h = 20 * $s; $r = 20 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc((-$w / 2), (-$h / 2), $r, $r, 90, 180)
    $path.AddArc(($w / 2 - $r), (-$h / 2), $r, $r, 270, 180)
    $path.CloseFigure()
    $pen = New-Object System.Drawing.Pen($line, (9 * $s))
    $g.DrawPath($pen, $path)
    $pen.Dispose(); $path.Dispose()
    $g.Restore($state)
}

function Draw([System.Drawing.Graphics] $g, [float] $s, $line, $chain) {
    Diamond $g 40 46 34 22 $light $line $s     # the host model
    Diamond $g 88 84 34 22 $accent $line $s    # the linked model
    Link $g 54 74 -35 $chain $s
    Link $g 74 56 -35 $chain $s
}

function New-Image([int] $size, [float] $scale, [bool] $background) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $line = $navy; $chain = $navy
    if ($background) {
        $b = New-Object System.Drawing.SolidBrush($navy)
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $r = 48
        $path.AddArc(0, 0, $r, $r, 180, 90); $path.AddArc($size - $r, 0, $r, $r, 270, 90)
        $path.AddArc($size - $r, $size - $r, $r, $r, 0, 90); $path.AddArc(0, $size - $r, $r, $r, 90, 90); $path.CloseFigure()
        $g.FillPath($b, $path)
        $g.TranslateTransform(32, 32)
        $line = [System.Drawing.Color]::White; $chain = [System.Drawing.Color]::White
    }
    Draw $g $scale $line $chain
    $g.Dispose()
    return $bmp
}

$master = New-Image 128 1.0 $false
foreach ($size in 16, 32) {
    $out = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($out)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.DrawImage($master, 0, 0, $size, $size)
    $g.Dispose()
    $out.Save((Join-Path $icons "links_$size.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $out.Dispose()
}
$master.Save((Join-Path $assets 'icon_128.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$master.Dispose()

$logo = New-Image 256 1.5 $true
$logoPath = Join-Path $assets 'logo.png'
$logo.Save($logoPath, [System.Drawing.Imaging.ImageFormat]::Png)
$logo.Dispose()

& (Join-Path $repo 'shared\ABAdvTools\tools\make-product-icon.ps1') -Png $logoPath -Ico (Join-Path $repo 'installer\product.ico')
Write-Host '  Ribbon icons, assets\logo.png and installer\product.ico written.'
