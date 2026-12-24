# Regenerate the clipboard credit after changing the wording or artwork.
# The mod uses pre-rendered pixels so it needs no desktop font or drawing API.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$scale = 4
$width = 360 * $scale
$height = 32 * $scale
$image = [Drawing.Bitmap]::new($width, $height, [Drawing.Imaging.PixelFormat]::Format32bppPArgb)
$canvas = [Drawing.Graphics]::FromImage($image)
$font = [Drawing.Font]::new('Segoe UI Semibold', 17, [Drawing.FontStyle]::Regular, [Drawing.GraphicsUnit]::Pixel)
$gold = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(255, 201, 88))
$ink = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(253, 246, 221))
try {
    $canvas.ScaleTransform($scale, $scale)
    $canvas.SmoothingMode = 'AntiAlias'
    $canvas.TextRenderingHint = 'AntiAlias'
    $canvas.Clear([Drawing.Color]::FromArgb(204, 0, 0, 0))
    $label = 'Made with: github.com/dillyg10/dillyrun'
    $style = [Drawing.StringFormat]::GenericTypographic
    $size = $canvas.MeasureString($label, $font, 1000, $style)
    if ($size.Width -gt 315) { throw 'The credit does not fit.' }
    $canvas.DrawString($label, $font, $ink, 38, (32 - $size.Height) / 2, $style)

    # Hammer head, face and handle.
    $canvas.TranslateTransform(21, 16)
    $canvas.RotateTransform(42)
    $canvas.FillRectangle($gold, -2, -3, 4, 15)
    $canvas.FillRectangle($gold, -8, -10, 4, 8)
    $canvas.FillRectangle($gold, -5, -9, 9, 6)
    $canvas.FillPolygon($gold, [Drawing.Point[]]@(
        [Drawing.Point]::new(2,-9), [Drawing.Point]::new(6,-9),
        [Drawing.Point]::new(10,-4), [Drawing.Point]::new(5,-5),
        [Drawing.Point]::new(2,-3)
    ))
    $canvas.Flush()
    $rect = [Drawing.Rectangle]::new(0, 0, $width, $height)
    $data = $image.LockBits($rect, 'ReadOnly', $image.PixelFormat)
    try {
        $bytes = [byte[]]::new($width * $height * 4)
        [Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
    } finally { $image.UnlockBits($data) }

    $file = [IO.File]::Create((Join-Path $PSScriptRoot 'ShareCredit.bgra.gz'))
    try {
        $gzip = [IO.Compression.GZipStream]::new($file, [IO.Compression.CompressionLevel]::Optimal)
        try { $gzip.Write($bytes, 0, $bytes.Length) } finally { $gzip.Dispose() }
    } finally { $file.Dispose() }
} finally {
    $font.Dispose()
    $gold.Dispose()
    $ink.Dispose()
    $canvas.Dispose()
    $image.Dispose()
}
