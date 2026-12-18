# Renders the five-blade fan icon into a multi-size .ico plus a preview PNG.
param(
  [string]$Out = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Fanito\Assets\fanito.ico'),
  [string]$Preview = (Join-Path $PSScriptRoot 'icon-preview.png')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$color = [System.Drawing.Color]::FromArgb(31, 36, 48)

# Same outline as FanGlyph.BladeData in the app, in unit coordinates around the hub: start point, then three Béziers (x,y pairs).
$blade = 0.167, -0.199, 0.20, -0.45, 0.30, -0.70, 0.50, -0.866, 0.704, -0.748, 0.860, -0.563, 0.94, -0.342, 0.60, -0.20, 0.42, -0.10, 0.26, 0

# Blade `index` rotated around the hub and scaled; returns a flat x,y list.
function Get-BladePoints([int]$index, [double]$scale) {
  $rad = [math]::PI * 72 * $index / 180
  $cos = [math]::Cos($rad)
  $sin = [math]::Sin($rad)
  $points = New-Object System.Collections.Generic.List[double]
  for ($k = 0; $k -lt $blade.Count; $k += 2) {
    $x = [double]$blade[$k] * $scale
    $y = [double]$blade[$k + 1] * $scale
    $points.Add($x * $cos - $y * $sin)
    $points.Add($x * $sin + $y * $cos)
  }
  return , $points
}

function Draw-Fan([System.Drawing.Graphics]$g, [int]$size, [System.Drawing.Color]$color, [double]$fill = 0.92) {
  $scale = $size / 2 * $fill
  $brush = New-Object System.Drawing.SolidBrush($color)
  $state = $g.Save()
  $g.TranslateTransform($size / 2, $size / 2)
  for ($i = 0; $i -lt 5; $i++) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p = Get-BladePoints $i $scale
    for ($k = 0; $k + 6 -lt $p.Count; $k += 6) {
      $path.AddBezier([single]$p[$k], [single]$p[$k + 1], [single]$p[$k + 2], [single]$p[$k + 3], [single]$p[$k + 4], [single]$p[$k + 5], [single]$p[$k + 6], [single]$p[$k + 7])
    }
    $path.CloseFigure()
    $g.FillPath($brush, $path)
    $path.Dispose()
  }
  $g.FillEllipse($brush, [single](-0.26 * $scale), [single](-0.26 * $scale), [single](0.52 * $scale), [single](0.52 * $scale))
  $g.Restore($state)
  $brush.Dispose()
}

# ICO entries up to 48px are stored as 32bpp DIBs so every consumer (GDI included) can load them.
function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
  $w = $bmp.Width; $h = $bmp.Height
  $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
  $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $stride = $data.Stride
  $pixels = New-Object byte[] ($stride * $h)
  [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
  $bmp.UnlockBits($data)
  $maskStride = [int][math]::Floor(($w + 31) / 32) * 4
  $ms = New-Object System.IO.MemoryStream
  $bw = New-Object System.IO.BinaryWriter($ms)
  $bw.Write([uint32]40); $bw.Write([int32]$w); $bw.Write([int32]($h * 2)); $bw.Write([uint16]1); $bw.Write([uint16]32)
  $bw.Write([uint32]0); $bw.Write([uint32]($w * $h * 4 + $maskStride * $h))
  $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
  for ($y = $h - 1; $y -ge 0; $y--) { $bw.Write($pixels, $y * $stride, $w * 4) }
  $bw.Write((New-Object byte[] ($maskStride * $h)))
  $bw.Flush()
  $bytes = $ms.ToArray()
  $bw.Dispose(); $ms.Dispose()
  return , $bytes
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$blobs = @()
foreach ($s in $sizes) {
  $bmp = New-Object System.Drawing.Bitmap($s, $s)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
  Draw-Fan $g $s $color
  $g.Dispose()
  if ($s -ge 64) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose()
  } else {
    $bytes = Get-DibBytes $bmp
  }
  $bmp.Dispose()
  $blobs += , $bytes
}

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Out) | Out-Null
$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $blob = $blobs[$i]
  $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$blob.Length); $bw.Write([uint32]$offset)
  $offset += $blob.Length
}
foreach ($blob in $blobs) { $bw.Write($blob) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

# Preview: every size on light and dark backgrounds.
$sheet = New-Object System.Drawing.Bitmap(560, 300)
$g = [System.Drawing.Graphics]::FromImage($sheet)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::FromArgb(247, 247, 250))
$darkBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(32, 32, 39))
$g.FillRectangle($darkBrush, 280, 0, 280, 300)
$darkColor = [System.Drawing.Color]::White

function Place([int]$x, [int]$y, [int]$s, $c) {
  $state = $g.Save()
  $g.TranslateTransform($x, $y)
  Draw-Fan $g $s $c
  $g.Restore($state)
}

Place 12 12 128 $color
Place 292 12 128 $darkColor
$x = 12
foreach ($s in 16, 20, 24, 32, 40, 48) { Place $x 170 $s $color; $x += $s + 10 }
$x = 292
foreach ($s in 16, 20, 24, 32, 40, 48) { Place $x 170 $s $darkColor; $x += $s + 10 }

$g.Dispose()
$sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
$sheet.Dispose()

Write-Host "wrote $Out ($((Get-Item $Out).Length) bytes) and $Preview"
