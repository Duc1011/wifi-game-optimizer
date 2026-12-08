param([string]$OutputPath = (Join-Path (Split-Path $PSScriptRoot) 'assets\app.ico'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$dir = Split-Path $OutputPath
New-Item -ItemType Directory -Path $dir -Force | Out-Null

$sizes = @(16, 32, 48, 256)
$frames = New-Object System.Collections.Generic.List[byte[]]

foreach ($sz in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $sz, $sz, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]($sz * 0.06)
    $rect = New-Object System.Drawing.RectangleF $pad, $pad, ($sz - 2 * $pad), ($sz - 2 * $pad)
    $radius = [float]($sz * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $radius * 2
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $bgBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 16, 25, 42))
    $g.FillPath($bgBrush, $path)
    $borderPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 45, 70, 108)), ([float][Math]::Max(1.0, $sz * 0.045))
    $g.DrawPath($borderPen, $path)

    # Wi-Fi signal arcs (cyan) centered toward bottom-middle
    $cx = [float]($sz * 0.50)
    $cy = [float]($sz * 0.72)
    $arcPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 112, 211, 255)), ([float][Math]::Max(1.5, $sz * 0.085))
    $arcPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $arcPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    foreach ($factor in @(0.42, 0.27)) {
        $r = [float]($sz * $factor)
        $g.DrawArc($arcPen, ($cx - $r), ($cy - $r), ($r * 2), ($r * 2), 225, 90)
    }

    # Emerald core node dot
    $dotR = [float][Math]::Max(1.8, $sz * 0.085)
    $dotBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 90, 226, 173))
    $g.FillEllipse($dotBrush, ($cx - $dotR), ($cy - $dotR), ($dotR * 2), ($dotR * 2))

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $frames.Add($ms.ToArray())

    $ms.Dispose(); $dotBrush.Dispose(); $arcPen.Dispose(); $borderPen.Dispose(); $bgBrush.Dispose(); $path.Dispose(); $g.Dispose(); $bmp.Dispose()
}

$fs = [System.IO.File]::Create($OutputPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$frames.Count)

$offset = 6 + 16 * $frames.Count
for ($i = 0; $i -lt $frames.Count; $i++) {
    $sz = $sizes[$i]
    $data = $frames[$i]
    $bw.Write([byte]$(if ($sz -ge 256) { 0 } else { $sz }))
    $bw.Write([byte]$(if ($sz -ge 256) { 0 } else { $sz }))
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length)
    $bw.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($data in $frames) { $bw.Write($data) }
$bw.Flush()
$bw.Dispose()
$fs.Dispose()
Write-Output "Generated icon: $OutputPath"
