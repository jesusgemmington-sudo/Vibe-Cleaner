# Regenerates src\app.ico: a black tile with a cyan (#0099CC) outline and "V".
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\src\app.ico'
$sizes = 16, 24, 32, 48, 64, 128, 256
$images = foreach ($s in $sizes) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([Drawing.Color]::Transparent)
    $r = [Math]::Max(2, [int]($s * 0.18))
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $r * 2, $r * 2, 180, 90); $path.AddArc($s - $r * 2 - 1, 0, $r * 2, $r * 2, 270, 90)
    $path.AddArc($s - $r * 2 - 1, $s - $r * 2 - 1, $r * 2, $r * 2, 0, 90); $path.AddArc(0, $s - $r * 2 - 1, $r * 2, $r * 2, 90, 90)
    $path.CloseFigure()
    $cyan = [Drawing.Color]::FromArgb(0x00, 0x99, 0xCC)
    $g.FillPath([Drawing.Brushes]::Black, $path)
    $g.DrawPath((New-Object Drawing.Pen $cyan, ([Math]::Max(1.0, $s * 0.045))), $path)
    $font = New-Object Drawing.Font 'Segoe UI', ($s * 0.62), ([Drawing.FontStyle]::Bold), ([Drawing.GraphicsUnit]::Pixel)
    $fmt = New-Object Drawing.StringFormat; $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
    $g.DrawString('V', $font, (New-Object Drawing.SolidBrush $cyan), (New-Object Drawing.RectangleF 0, ($s * 0.04), $s, $s), $fmt)
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    if ($s -ge 256) {
        # Only the 256 px entry is PNG; that is the one size every Windows version reads as PNG.
        $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    } else {
        # Classic 32-bit DIB entry: header (height doubled), bottom-up BGRA pixels, then the AND mask.
        $bw = New-Object IO.BinaryWriter $ms
        $bw.Write([UInt32]40); $bw.Write([Int32]$s); $bw.Write([Int32]($s * 2))
        $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]0)
        $maskStride = [int]([Math]::Ceiling($s / 32.0) * 4)
        $bw.Write([UInt32]($s * $s * 4 + $maskStride * $s)); $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
        for ($y = $s - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $s; $x++) {
            $c = $bmp.GetPixel($x, $y); $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A) } }
        for ($y = $s - 1; $y -ge 0; $y--) {
            $row = New-Object byte[] $maskStride
            for ($x = 0; $x -lt $s; $x++) { if ($bmp.GetPixel($x, $y).A -eq 0) { $row[$x -shr 3] = $row[$x -shr 3] -bor (0x80 -shr ($x -band 7)) } }
            $bw.Write($row) }
        $bw.Flush()
    }
    $bmp.Dispose()
    , $ms.ToArray()
}
# ICO container: bitmap entries for the small sizes, PNG for 256.
$fs = [IO.File]::Create($out); $w = New-Object IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $images[$i]
    $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$d.Length); $w.Write([UInt32]$offset)
    $offset += $d.Length
}
foreach ($d in $images) { $w.Write($d) }
$w.Close()
"Wrote $out"
