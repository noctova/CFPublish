# brand/cfpublish.svg ile aynı çizimden uygulama simgesini (ICO) ve PNG logoyu üretir.
Add-Type -AssemblyName PresentationCore, WindowsBase
$root = Split-Path $PSScriptRoot
function New-LogoPng([int]$size) {
    $brush = { param($hex) New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($hex)) }
    $pen = { param($hex, $w) $p = New-Object Windows.Media.Pen (& $brush $hex), $w; $p.StartLineCap = $p.EndLineCap = 'Round'; $p.LineJoin = 'Round'; $p }
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 64), ($size / 64)))
    $dc.DrawRoundedRectangle((& $brush '#0E4F4A'), $null, (New-Object Windows.Rect 0, 0, 64, 64), 15, 15)
    # Küçük boylarda çizgiler okunur kalsın diye biraz kalınlaşır.
    $extra = if ($size -le 24) { 1.2 } else { 0 }
    $dc.DrawGeometry($null, (& $pen '#F3F1E7' (6.5 + $extra)), [Windows.Media.Geometry]::Parse('M43.75,37.45 A15,15 0 1 1 26.55,20.25'))
    $dc.DrawGeometry($null, (& $pen '#FFC83D' (6 + $extra)), [Windows.Media.Geometry]::Parse('M29.5,34.5 L49.5,14.5 M37.5,14.5 H49.5 V26.5'))
    $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object IO.MemoryStream; $enc.Save($ms); , $ms.ToArray()
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @($sizes | ForEach-Object { , (New-LogoPng $_) })
$out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $b = [byte]($sizes[$i] % 256)
    $w.Write($b); $w.Write($b); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
$pngs | ForEach-Object { $w.Write([byte[]]$_) }
[IO.File]::WriteAllBytes("$root\src\CFPublish\Assets\cfpublish.ico", $out.ToArray())
[IO.File]::WriteAllBytes("$root\brand\cfpublish-512.png", (New-LogoPng 512))
[IO.File]::WriteAllBytes("$root\brand\cfpublish-16.png", (New-LogoPng 16))
