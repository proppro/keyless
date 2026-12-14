# Rebuild the original Luozi application mark from four geometric strokes.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$assets = Join-Path $root 'src/Luozi.App/Assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @()
foreach ($n in $sizes) {
    $bitmap = [System.Drawing.Bitmap]::new($n, $n)
    $canvas = [System.Drawing.Graphics]::FromImage($bitmap)
    $canvas.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $canvas.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $canvas.ScaleTransform(($n/100),($n/100))
    $shape = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $shape.AddArc(1,1,46,46,180,90)
    $shape.AddArc(53,1,46,46,270,90)
    $shape.AddArc(53,53,46,46,0,90)
    $shape.AddArc(1,53,46,46,90,90)
    $shape.CloseFigure()
    $blue = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#2451D8'))
    $aqua = [System.Drawing.SolidBrush]::new([System.Drawing.ColorTranslator]::FromHtml('#91E8FF'))
    $canvas.FillPath($blue, $shape)
    $pen = [System.Drawing.Pen]::new([System.Drawing.Color]::White, 10)
    $pen.StartCap = $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $canvas.DrawLine($pen, 22, 44, 22, 57)
    $canvas.DrawLine($pen, 41, 25, 41, 75)
    $canvas.DrawLine($pen, 60, 36, 60, 63)
    $canvas.FillEllipse($aqua, 73, 54, 12, 12)
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $images += ,$stream.ToArray()
    foreach ($item in @($stream, $pen, $aqua, $blue, $shape, $canvas, $bitmap)) { $item.Dispose() }
}
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create((Join-Path $assets 'Luozi.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + (16 * $sizes.Count)
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $size = [byte]($sizes[$i] % 256)
        $writer.Write($size)
        $writer.Write($size)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image) }
} finally { $writer.Dispose() }
