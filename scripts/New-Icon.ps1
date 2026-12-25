# Render the Keyless closing quotes and insertion caret at native Windows icon sizes.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$root = Split-Path $PSScriptRoot -Parent
$assets = Join-Path $root 'src/Keyless.App/Assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @()
$quote = [Windows.Media.Geometry]::Parse('M86,109 H137 Q141,109 141,113 V167 C141,199 121,224 86,232 Q82,233 82,229 V212 Q82,209 86,208 C103,202 111,189 111,172 H86 Q82,172 82,168 V113 Q82,109 86,109 Z')
$paper = [Windows.Media.LinearGradientBrush]::new([Windows.Media.Color]'#FAF7EE', [Windows.Media.Color]'#F2EDE1', 74)
$edge = [Windows.Media.Pen]::new([Windows.Media.Brush]'#DFDBD1', 3)
$ink = [Windows.Media.Brush]'#202020'
foreach ($n in $sizes) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $dc = $visual.RenderOpen()
    $dc.PushTransform([Windows.Media.ScaleTransform]::new($n/340, $n/340))
    $dc.DrawRoundedRectangle($paper, $edge, [Windows.Rect]::new(2,2,336,336), 82, 82)
    $dc.DrawGeometry($ink, $null, $quote)
    $dc.PushTransform([Windows.Media.TranslateTransform]::new(77, 0))
    $dc.DrawGeometry($ink, $null, $quote)
    $dc.Pop()
    # Keep the narrow cursor legible even at 16 px.
    $width = [Math]::Max(10.5, 340.0/$n)
    $left = [Math]::Round(249.5*$n/340)*340/$n
    $dc.DrawRoundedRectangle($ink, $null, [Windows.Rect]::new($left,108,$width,124), $width/2, $width/2)
    $dc.Pop()
    $dc.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($n, $n, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    try {
        $encoder.Save($stream)
        $images += ,$stream.ToArray()
    } finally { $stream.Dispose() }
}
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create((Join-Path $assets 'Keyless.ico')))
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
