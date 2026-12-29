# Draws the app icon (a "1" on a small deck of cards) and writes src\app.ico.
Add-Type -AssemblyName System.Drawing
function New-Round([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); return , $p
}
function New-Color($hex) { [Drawing.ColorTranslator]::FromHtml($hex) }
$sizes = 16, 20, 24, 32, 48, 64, 128, 256
$images = foreach ($s in $sizes) {
    $b = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($s / 256, $s / 256)
    $bg = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.PointF 0, 0), (New-Object Drawing.PointF 256, 256), (New-Color '#6A4BC4'), (New-Color '#35215F')
    $g.FillPath($bg, (New-Round 4 4 248 248 58))
    # Two cards peeking out behind the front one
    $g.FillPath((New-Object Drawing.SolidBrush (New-Color '#5FD0B5')), (New-Round 108 40 106 146 22))
    $g.FillPath((New-Object Drawing.SolidBrush (New-Color '#FFC65C')), (New-Round 80 54 106 152 22))
    $g.FillPath((New-Object Drawing.SolidBrush (New-Color '#FF7F57')), (New-Round 44 68 116 152 24))
    $one = New-Object Drawing.Drawing2D.GraphicsPath
    $one.AddPolygon([Drawing.PointF[]]@((New-Object Drawing.PointF 92, 98), (New-Object Drawing.PointF 118, 98), (New-Object Drawing.PointF 118, 192), (New-Object Drawing.PointF 94, 192), (New-Object Drawing.PointF 94, 128), (New-Object Drawing.PointF 74, 136), (New-Object Drawing.PointF 74, 114)))
    $g.FillPath([Drawing.Brushes]::White, $one)
    $g.Dispose(); $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    , $m.ToArray()
}
$out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = [byte]($sizes[$i] % 256)
    $w.Write($dim); $w.Write($dim); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset); $offset += $images[$i].Length
}
foreach ($d in $images) { $w.Write([byte[]]$d) }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'src\app.ico'), $out.ToArray())
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'src\logo.png'), $images[5])
