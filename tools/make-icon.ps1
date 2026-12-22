# Turns assets\icon-source.png into src\Orbit.Desktop\Assets\app.ico (16-256 px, PNG-compressed entries).
# Drops the faint specks the image generator left around the artwork, crops to the artwork and keeps it square.
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\assets\icon-source.png'),
    [string]$Out = (Join-Path $PSScriptRoot '..\src\Orbit.Desktop\Assets\app.ico')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$src = [System.Drawing.Bitmap]::FromFile((Resolve-Path $Source))
$w = $src.Width; $h = $src.Height
$clean = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)

# Copy pixels, clearing low-alpha noise, and find the bounding box of the solid artwork.
$rect = New-Object System.Drawing.Rectangle 0, 0, $w, $h
$sd = $src.LockBits($rect, 'ReadOnly', [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$bytes = New-Object byte[] ($sd.Stride * $h)
[Runtime.InteropServices.Marshal]::Copy($sd.Scan0, $bytes, 0, $bytes.Length)
$src.UnlockBits($sd)
$minX = $w; $minY = $h; $maxX = 0; $maxY = 0
for ($y = 0; $y -lt $h; $y++) {
    $row = $y * $sd.Stride
    for ($x = 0; $x -lt $w; $x++) {
        $i = $row + $x * 4
        $a = $bytes[$i + 3]
        if ($a -lt 90) { $bytes[$i] = 0; $bytes[$i + 1] = 0; $bytes[$i + 2] = 0; $bytes[$i + 3] = 0; continue }
        if ($a -ge 200) {
            if ($x -lt $minX) { $minX = $x }; if ($x -gt $maxX) { $maxX = $x }
            if ($y -lt $minY) { $minY = $y }; if ($y -gt $maxY) { $maxY = $y }
        }
    }
}
$cd = $clean.LockBits($rect, 'WriteOnly', [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
[Runtime.InteropServices.Marshal]::Copy($bytes, 0, $cd.Scan0, $bytes.Length)
$clean.UnlockBits($cd)

# Square crop around the artwork with a small margin.
$side = [Math]::Max($maxX - $minX, $maxY - $minY)
$side = [int]($side * 1.04)
$cx = ($minX + $maxX) / 2; $cy = ($minY + $maxY) / 2
$crop = New-Object System.Drawing.RectangleF ([float]($cx - $side / 2)), ([float]($cy - $side / 2)), ([float]$side), ([float]$side)

$sizes = 256, 64, 48, 40, 32, 24, 20, 16
$pngs = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.CompositingQuality = 'HighQuality'
    $g.SmoothingMode = 'HighQuality'
    $g.DrawImage($clean, (New-Object System.Drawing.RectangleF 0, 0, $s, $s), $crop, 'Pixel')
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $bmp.Save((Join-Path $PSScriptRoot '..\assets\app-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    , $ms.ToArray()
}

# ICO container: header, directory, PNG payloads.
$fs = [IO.File]::Create($Out)
$bw = New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $pngs[$i]
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $bw.Write($d) }
$bw.Dispose()
$src.Dispose(); $clean.Dispose()
Write-Host "Wrote $Out"
