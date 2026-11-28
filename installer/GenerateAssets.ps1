param(
    [string]$OutDir = (Join-Path $PSScriptRoot "assets")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path $OutDir)) {
    New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
}

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Render-KadrPressIconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = $size * 0.055
    $box = $size - ($pad * 2)
    $radius = $size * 0.22

    # Base rounded-square broadcast chassis (#161920 -> #1D232E)
    $bgPath = New-RoundedRectPath $pad $pad $box $box $radius
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new($pad, $pad),
        [System.Drawing.PointF]::new($pad + $box, $pad + $box),
        [System.Drawing.Color]::FromArgb(255, 29, 34, 43),
        [System.Drawing.Color]::FromArgb(255, 16, 19, 26)
    )
    $g.FillPath($bgBrush, $bgPath)

    # Outer hairline metallic border
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(95, 130, 165, 230), [Math]::Max(1.0, $size * 0.032))
    $g.DrawPath($borderPen, $bgPath)

    # Inner recessed frame well (#12151B)
    $wellPad = $size * 0.17
    $wellBox = $size - ($wellPad * 2)
    $wellPath = New-RoundedRectPath $wellPad $wellPad $wellBox $wellBox ($size * 0.12)
    $wellBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 14, 17, 23))
    $g.FillPath($wellBrush, $wellPath)

    # Cobalt-blue compression brackets (> | <) in #4F8BFF
    $cobalt = [System.Drawing.Color]::FromArgb(255, 79, 139, 255)
    $stroke = [Math]::Max(1.6, $size * 0.088)
    $pen = New-Object System.Drawing.Pen($cobalt, $stroke)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $cy = $size * 0.50
    $leftOuter = $size * 0.24
    $leftTip = $size * 0.40
    $rightOuter = $size * 0.76
    $rightTip = $size * 0.60
    $armY = $size * 0.16

    # Left chevron pushing inward (>)
    $leftPts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($leftOuter, $cy - $armY),
        [System.Drawing.PointF]::new($leftTip, $cy),
        [System.Drawing.PointF]::new($leftOuter, $cy + $armY)
    )
    $g.DrawLines($pen, $leftPts)

    # Right chevron pushing inward (<)
    $rightPts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($rightOuter, $cy - $armY),
        [System.Drawing.PointF]::new($rightTip, $cy),
        [System.Drawing.PointF]::new($rightOuter, $cy + $armY)
    )
    $g.DrawLines($pen, $rightPts)

    # Center compressed film-frame bar (#F1F4F9)
    $barW = [Math]::Max(2.0, $size * 0.075)
    $barH = $size * 0.42
    $barX = ($size - $barW) / 2.0
    $barY = ($size - $barH) / 2.0
    $barPath = New-RoundedRectPath $barX $barY $barW $barH ($barW * 0.45)
    $barBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 241, 244, 249))
    $g.FillPath($barBrush, $barPath)

    # Warm anodized brass tally dot (#D9A441) top-right inside chassis
    $dotSize = [Math]::Max(2.0, $size * 0.105)
    $dotX = $size * 0.72
    $dotY = $size * 0.21
    $dotBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 217, 164, 65))
    $g.FillEllipse($dotBrush, [float]$dotX, [float]$dotY, [float]$dotSize, [float]$dotSize)

    $dotBrush.Dispose()
    $barBrush.Dispose()
    $barPath.Dispose()
    $pen.Dispose()
    $wellBrush.Dispose()
    $wellPath.Dispose()
    $borderPen.Dispose()
    $bgBrush.Dispose()
    $bgPath.Dispose()
    $g.Dispose()
    return $bmp
}

function Write-MultiFrameIco([string]$icoPath, [int[]]$sizes) {
    $pngBlobs = @()
    foreach ($sz in $sizes) {
        $bmp = Render-KadrPressIconBitmap $sz
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        $pngBlobs += ,@{ Size = $sz; Bytes = $ms.ToArray() }
        $ms.Dispose()
    }

    $fs = [System.IO.File]::Create($icoPath)
    $bw = New-Object System.IO.BinaryWriter($fs)
    # ICONDIR header: reserved=0, type=1 (ICO), count
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$pngBlobs.Count)

    $offset = 6 + (16 * $pngBlobs.Count)
    foreach ($entry in $pngBlobs) {
        $sz = $entry.Size
        $dimByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
        $bw.Write($dimByte)        # Width
        $bw.Write($dimByte)        # Height
        $bw.Write([byte]0)         # ColorCount
        $bw.Write([byte]0)         # Reserved
        $bw.Write([uint16]1)       # Planes
        $bw.Write([uint16]32)      # BitCount
        $bw.Write([uint32]$entry.Bytes.Length)
        $bw.Write([uint32]$offset)
        $offset += $entry.Bytes.Length
    }

    foreach ($entry in $pngBlobs) {
        $bw.Write($entry.Bytes)
    }

    $bw.Flush()
    $bw.Dispose()
    $fs.Dispose()
}

# Generate multi-resolution ICO
$icoFile = Join-Path $OutDir "KadrPress.ico"
Write-MultiFrameIco -icoPath $icoFile -sizes @(16, 24, 32, 48, 256)

# Generate MSIX PNG assets
$pngTargets = @(
    @{ Name = "Square44x44Logo.png"; Size = 44 },
    @{ Name = "Square150x150Logo.png"; Size = 150 },
    @{ Name = "StoreLogo.png"; Size = 50 }
)

foreach ($t in $pngTargets) {
    $bmp = Render-KadrPressIconBitmap $t.Size
    $path = Join-Path $OutDir $t.Name
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

Get-ChildItem $OutDir | Select-Object Name, Length
