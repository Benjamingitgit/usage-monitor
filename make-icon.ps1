# Draws UsageMonitor.ico (16-256 px) and icon-preview.png. Run once; the .ico is committed and baked into the exe by build.ps1.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

function New-RoundPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
  $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = $r * 2
  $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
  $p.CloseFigure(); return $p
}

function Draw-Icon([int]$n) {
  $bmp = New-Object Drawing.Bitmap $n, $n, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([Drawing.Color]::Transparent)
  $k = $n / 256.0
  $small = $n -le 24
  # tile: deep slate with a soft vertical gradient and a faint top sheen
  $pad = [Math]::Max(0.5, 8 * $k)
  $tile = New-RoundPath $pad $pad ($n - 2 * $pad) ($n - 2 * $pad) (58 * $k)
  $bg = New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.RectangleF]::new(0, 0, $n, $n)), ([Drawing.Color]::FromArgb(255, 46, 49, 66)), ([Drawing.Color]::FromArgb(255, 20, 21, 29)), 90
  $g.FillPath($bg, $tile)
  if (-not $small) {
    $sheen = New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.RectangleF]::new(0, -1, $n, $n + 2)), ([Drawing.Color]::FromArgb(30, 255, 255, 255)), ([Drawing.Color]::FromArgb(0, 255, 255, 255)), 90
    $g.FillPath($sheen, $tile)
    $edge = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(40, 255, 255, 255)), ([Math]::Max(1, 2 * $k))
    $g.DrawPath($edge, $tile)
  }
  # usage ring: 270-degree track, 68% filled coral -> amber
  $stroke = if ($small) { 30 * $k } else { 22 * $k }
  $rad = if ($small) { 84 * $k } else { 78 * $k }
  $c = $n / 2.0
  $rr = [Drawing.RectangleF]::new($c - $rad, $c - $rad + 6 * $k, 2 * $rad, 2 * $rad)
  $track = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(48, 255, 255, 255)), $stroke
  $track.StartCap = 'Round'; $track.EndCap = 'Round'
  $g.DrawArc($track, $rr, 135, 270)
  $grad = New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.RectangleF]::new(0, 0, $n, $n)), ([Drawing.Color]::FromArgb(255, 240, 146, 108)), ([Drawing.Color]::FromArgb(255, 255, 200, 92)), 0
  $arc = New-Object Drawing.Pen $grad, $stroke
  $arc.StartCap = 'Round'; $arc.EndCap = 'Round'
  $g.DrawArc($arc, $rr, 135, 270 * 0.68)
  # lightning bolt in the middle
  $s = if ($small) { 1.25 } else { 1.0 }
  $pts = @(@(140, 64), @(92, 140), @(124, 140), @(112, 196), @(164, 114), @(132, 114), @(140, 64)) | ForEach-Object {
    [Drawing.PointF]::new(($c + ($_[0] - 128) * $s * $k), ($c + 6 * $k + ($_[1] - 130) * $s * $k)) }
  $bolt = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 246, 246, 250))
  $g.FillPolygon($bolt, [Drawing.PointF[]]$pts)
  $g.Dispose()
  return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
# 256 px is stored as PNG; smaller sizes as classic 32-bit DIBs, which every Windows and .NET reader understands
function Get-Dib($b) {
  $n = $b.Width; $ms = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ms
  $maskRow = [int]([Math]::Ceiling($n / 32.0) * 4)
  $w.Write([uint32]40); $w.Write([int32]$n); $w.Write([int32]($n * 2)); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]0); $w.Write([uint32]($n * $n * 4 + $maskRow * $n)); $w.Write([int32]0); $w.Write([int32]0); $w.Write([uint32]0); $w.Write([uint32]0)
  for ($y = $n - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $n; $x++) { $c = $b.GetPixel($x, $y); $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A) } }
  $w.Write((New-Object byte[] ($maskRow * $n)))
  $w.Flush(); return , $ms.ToArray()
}
$pngs = foreach ($n in $sizes) {
  $b = Draw-Icon $n
  if ($n -ge 256) { $ms = New-Object IO.MemoryStream; $b.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $bytes = $ms.ToArray(); $b.Save((Join-Path $here 'icon-preview.png'), [Drawing.Imaging.ImageFormat]::Png) }
  else { $bytes = Get-Dib $b }
  $b.Dispose(); , $bytes
}

# ICO container with PNG-compressed images
$out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $n = $sizes[$i]; $len = $pngs[$i].Length
  $w.Write([byte]($(if ($n -ge 256) { 0 } else { $n }))); $w.Write([byte]($(if ($n -ge 256) { 0 } else { $n })))
  $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$len); $w.Write([uint32]$offset); $offset += $len
}
foreach ($p in $pngs) { $w.Write([byte[]]$p) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $here 'UsageMonitor.ico'), $out.ToArray())
Write-Host "Wrote UsageMonitor.ico ($($sizes -join ', ') px)"
