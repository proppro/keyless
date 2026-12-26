# Generate the Keyless desktop, web and documentation icons from the same artwork.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$root = Split-Path $PSScriptRoot -Parent
$assets = Join-Path $root 'src/Keyless.App/Assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$images = @()
# The shared mark is traced in the reference's 1024-unit coordinates.
$inkPath = 'M312 696 C309 580 304.5 477 310 373 C313 296 355 243 401 243 C437 243 460 273 458 321 C456 361 441 411 427.3 458.9 C473 435.5 515 424 555 430.7 C598 439 622 471 620 506 C618 548 575 583 512.8 595.3 C565 635 611 672 647 672 C670 672 686 659 699.5 629.7 C711 603 751 619 740.2 647 C720 693 686 716 647 716 C567 716 500 621 424 594.5 C398 584 411 547.5 436 552.5 C506 566 573 534 575.8 504.7 C578 457 488 462 406.5 525.5 C385 592 367.5 648 355.5 701 C349.4 726.4 312.5 722.4 312 696 Z M351.6 514.4 L368.5 499.4 C391 429 412.5 359 414.2 320 C415.4 297 410 287 401 287 C383.6 287 356.7 320 354 374 C351.9 420 351 470 351.6 514.4 Z'
$accents = 'M658 352 L692 294 M716 406 L770 378'
$svg = @"
<svg xmlns="http://www.w3.org/2000/svg" viewBox="132 132 760 760" width="256" height="256">
  <rect x="133.5" y="133.5" width="757" height="757" rx="181" fill="#fff" stroke="#eaeaec" stroke-width="3"/>
  <path d="$inkPath" fill="#111" fill-rule="evenodd"/>
  <path d="$accents" stroke="#111" stroke-width="34" stroke-linecap="round"/>
</svg>
"@
foreach ($relative in 'docs/images/logo-light.svg','docs/images/logo-dark.svg','src/Keyless.Web/static/icon.svg') {
    [IO.File]::WriteAllText((Join-Path $root $relative), $svg.Replace("`r`n", "`n") + "`n")
}

# Supersample the paths before producing all nine native Windows frames.
$visual = [Windows.Media.DrawingVisual]::new()
$dc = $visual.RenderOpen()
$dc.PushTransform([Windows.Media.ScaleTransform]::new(2, 2))
$dc.PushTransform([Windows.Media.TranslateTransform]::new(-132, -132))
$edge = [Windows.Media.Pen]::new([Windows.Media.Brush]'#EAEAEC', 3)
$dc.DrawRoundedRectangle([Windows.Media.Brushes]::White, $edge, [Windows.Rect]::new(133.5,133.5,757,757), 181, 181)
$ink = [Windows.Media.Brush]'#111111'
$dc.DrawGeometry($ink, $null, [Windows.Media.Geometry]::Parse($inkPath))
$pen = [Windows.Media.Pen]::new($ink, 34)
$pen.StartLineCap = $pen.EndLineCap = 'Round'
$dc.DrawGeometry($null, $pen, [Windows.Media.Geometry]::Parse($accents))
$dc.Pop()
$dc.Pop()
$dc.Close()
$master = [Windows.Media.Imaging.RenderTargetBitmap]::new(1520, 1520, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
$master.Render($visual)
foreach ($n in $sizes) {
    $scale = [Windows.Media.ScaleTransform]::new($n/1520, $n/1520)
    $bitmap = [Windows.Media.Imaging.TransformedBitmap]::new($master,$scale)
    if ($bitmap.PixelWidth -ne $n -or $bitmap.PixelHeight -ne $n) { throw "Wrong icon size: $n" }
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.MemoryStream]::new()
    try {
        $encoder.Save($stream)
        $images += ,$stream.ToArray()
    } finally { $stream.Dispose() }
}
[IO.File]::WriteAllBytes((Join-Path $root 'docs/images/logo.png'), $images[-1])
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
