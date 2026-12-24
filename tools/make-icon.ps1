# Draws the TinyWebView icon: src\TinyWebView.ico (16-256 px) and the MSIX logos in packaging\Assets.
# Usage: pwsh tools\make-icon.ps1 -OutIco src\TinyWebView.ico -AssetsDir packaging\Assets
param([string]$OutIco, [string]$AssetsDir, [string]$PreviewPng)
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Draw([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $s / 256.0

    # Background: rounded blue square
    $bg = RoundRect (8*$u) (8*$u) (240*$u) (240*$u) (48*$u)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 56, 140, 230)), ([System.Drawing.Color]::FromArgb(255, 24, 78, 160)), 90
    $g.FillPath($grad, $bg)

    # Page with a folded corner
    $px = 58*$u; $py = 36*$u; $pw = 140*$u; $ph = 184*$u; $f = 40*$u
    $page = New-Object System.Drawing.Drawing2D.GraphicsPath
    $page.AddLines([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF $px, $py),
        (New-Object System.Drawing.PointF ($px + $pw - $f), $py),
        (New-Object System.Drawing.PointF ($px + $pw), ($py + $f)),
        (New-Object System.Drawing.PointF ($px + $pw), ($py + $ph)),
        (New-Object System.Drawing.PointF $px, ($py + $ph))))
    $page.CloseFigure()
    if ($s -ge 32) {
        $shadow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(60, 0, 0, 30))
        $m = New-Object System.Drawing.Drawing2D.Matrix
        $m.Translate(4*$u, 6*$u)
        $sp = $page.Clone(); $sp.Transform($m)
        $g.FillPath($shadow, $sp)
    }
    $g.FillPath([System.Drawing.Brushes]::White, $page)
    $fold = New-Object System.Drawing.Drawing2D.GraphicsPath
    $fold.AddLines([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($px + $pw - $f), $py),
        (New-Object System.Drawing.PointF ($px + $pw - $f), ($py + $f)),
        (New-Object System.Drawing.PointF ($px + $pw), ($py + $f))))
    $fold.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 196, 216, 240))), $fold)

    $blue = [System.Drawing.Color]::FromArgb(255, 30, 96, 190)
    $gray = [System.Drawing.Color]::FromArgb(255, 180, 192, 208)

    # Text lines (only where they can be seen)
    if ($s -ge 48) {
        $lp = New-Object System.Drawing.Pen $gray, (10*$u)
        $lp.StartCap = 'Round'; $lp.EndCap = 'Round'
        $g.DrawLine($lp, ($px + 22*$u), ($py + 30*$u), ($px + 74*$u), ($py + 30*$u))
        $g.DrawLine($lp, ($px + 22*$u), ($py + 154*$u), ($px + 118*$u), ($py + 154*$u))
    }

    # </> mark
    $w = if ($s -le 16) { 26 } elseif ($s -le 32) { 20 } else { 15 }
    $pen = New-Object System.Drawing.Pen $blue, ($w*$u)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $cy = $py + 96*$u
    $g.DrawLines($pen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($px + 50*$u), ($cy - 30*$u)),
        (New-Object System.Drawing.PointF ($px + 20*$u), $cy),
        (New-Object System.Drawing.PointF ($px + 50*$u), ($cy + 30*$u))))
    $g.DrawLines($pen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($px + 90*$u), ($cy - 30*$u)),
        (New-Object System.Drawing.PointF ($px + 120*$u), $cy),
        (New-Object System.Drawing.PointF ($px + 90*$u), ($cy + 30*$u))))
    if ($s -ge 24) {
        $g.DrawLine($pen, ($px + 80*$u), ($cy - 36*$u), ($px + 60*$u), ($cy + 36*$u))
    }

    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $b = Draw $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256 -and $PreviewPng) { $b.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png) }
    $b.Dispose()
    ,$ms.ToArray()
}

if ($OutIco) {
$fs = [System.IO.File]::Create($OutIco)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $pngs[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $bw.Write($d) }
$bw.Close()
}

if ($AssetsDir) {
    foreach ($a in @(@{ Name = 'Square44x44Logo.png'; Size = 44 }, @{ Name = 'Square150x150Logo.png'; Size = 150 }, @{ Name = 'StoreLogo.png'; Size = 50 })) {
        $b = Draw $a.Size
        $b.Save((Join-Path $AssetsDir $a.Name), [System.Drawing.Imaging.ImageFormat]::Png)
        $b.Dispose()
    }
}