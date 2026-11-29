param(
    [string]$OutDir = (Join-Path $PSScriptRoot "assets"),
    [string]$PreviewSheetPath = ""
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

    $pad = $size * 0.05
    $box = $size - ($pad * 2)
    $radius = $size * 0.25

    # Vibrant Material You diagonal squircle gradient (#4869FF -> #9C48E8)
    $bgPath = New-RoundedRectPath $pad $pad $box $box $radius
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new($pad, $pad),
        [System.Drawing.PointF]::new($pad + $box, $pad + $box),
        [System.Drawing.Color]::FromArgb(255, 72, 105, 255),
        [System.Drawing.Color]::FromArgb(255, 168, 74, 232)
    )
    $g.FillPath($bgBrush, $bgPath)

    # Subtle top-left inner sheen for depth
    $g.SetClip($bgPath)
    $sheenBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new($pad, $pad),
        [System.Drawing.PointF]::new($pad, $pad + $box * 0.55),
        [System.Drawing.Color]::FromArgb(56, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(0, 255, 255, 255)
    )
    $g.FillRectangle($sheenBrush, [float]$pad, [float]$pad, [float]$box, [float]($box * 0.55))
    $g.ResetClip()

    # Crisp subtle glass rim
    $rimPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(72, 255, 255, 255), [Math]::Max(1.0, $size * 0.025))
    $g.DrawPath($rimPen, $bgPath)

    # Bold, clean rounded white Play triangle slightly upper-left
    $playCx = $size * 0.44
    $playCy = $size * 0.47
    $playR = $size * 0.23
    $playPts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($playCx - $playR * 0.62, $playCy - $playR * 0.85),
        [System.Drawing.PointF]::new($playCx + $playR * 0.96, $playCy),
        [System.Drawing.PointF]::new($playCx - $playR * 0.62, $playCy + $playR * 0.85)
    )
    $playPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $playPath.AddPolygon($playPts)

    $white = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)
    $playBrush = New-Object System.Drawing.SolidBrush($white)
    $roundJoinPen = New-Object System.Drawing.Pen($white, [Math]::Max(1.5, $size * 0.075))
    $roundJoinPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.FillPath($playBrush, $playPath)
    $g.DrawPath($roundJoinPen, $playPath)

    # Bottom-right circular Mint-Emerald Compress Badge (#43E8B0 -> #1EC78F)
    $badgeD = $size * 0.43
    $badgeX = $size - $pad - $badgeD + ($size * 0.015)
    $badgeY = $size - $pad - $badgeD + ($size * 0.015)

    # Subtle dark indigo cutout halo so badge pops cleanly
    $haloPad = [Math]::Max(1.2, $size * 0.04)
    $haloBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 28, 22, 66))
    $g.FillEllipse($haloBrush, [float]($badgeX - $haloPad), [float]($badgeY - $haloPad), [float]($badgeD + $haloPad * 2), [float]($badgeD + $haloPad * 2))

    $badgeBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new($badgeX, $badgeY),
        [System.Drawing.PointF]::new($badgeX + $badgeD, $badgeY + $badgeD),
        [System.Drawing.Color]::FromArgb(255, 78, 240, 184),
        [System.Drawing.Color]::FromArgb(255, 26, 198, 140)
    )
    $g.FillEllipse($badgeBrush, [float]$badgeX, [float]$badgeY, [float]$badgeD, [float]$badgeD)

    # Crisp dark-indigo downward compression arrow inside badge
    $bx = $badgeX + ($badgeD * 0.50)
    $by = $badgeY + ($badgeD * 0.50)
    $arrowStroke = [Math]::Max(1.4, $badgeD * 0.145)
    $arrowPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 20, 18, 56), $arrowStroke)
    $arrowPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $arrowPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $arrowPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $topY = $by - ($badgeD * 0.23)
    $tipY = $by + ($badgeD * 0.14)
    $wingX = $badgeD * 0.18
    $wingY = $by - ($badgeD * 0.02)
    $g.DrawLine($arrowPen, [float]$bx, [float]$topY, [float]$bx, [float]$tipY)
    $g.DrawLines($arrowPen, [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new($bx - $wingX, $wingY),
        [System.Drawing.PointF]::new($bx, $tipY),
        [System.Drawing.PointF]::new($bx + $wingX, $wingY)
    ))
    $baseLineY = $by + ($badgeD * 0.25)
    $g.DrawLine($arrowPen, [float]($bx - $wingX * 0.95), [float]$baseLineY, [float]($bx + $wingX * 0.95), [float]$baseLineY)

    $arrowPen.Dispose()
    $badgeBrush.Dispose()
    $haloBrush.Dispose()
    $roundJoinPen.Dispose()
    $playBrush.Dispose()
    $playPath.Dispose()
    $rimPen.Dispose()
    $sheenBrush.Dispose()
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
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$pngBlobs.Count)

    $offset = 6 + (16 * $pngBlobs.Count)
    foreach ($entry in $pngBlobs) {
        $sz = $entry.Size
        $dimByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
        $bw.Write($dimByte)
        $bw.Write($dimByte)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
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

$icoFile = Join-Path $OutDir "KadrPress.ico"
Write-MultiFrameIco -icoPath $icoFile -sizes @(16, 24, 32, 48, 64, 256)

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

if ($PreviewSheetPath) {
    $sheet = New-Object System.Drawing.Bitmap(760, 340, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $sg = [System.Drawing.Graphics]::FromImage($sheet)
    $sg.Clear([System.Drawing.Color]::FromArgb(255, 22, 23, 30))
    $lightBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 242, 244, 248))
    $sg.FillRectangle($lightBrush, 380, 0, 380, 340)

    foreach ($panelX in @(24, 404)) {
        $b256 = Render-KadrPressIconBitmap 256
        $b64 = Render-KadrPressIconBitmap 64
        $b32 = Render-KadrPressIconBitmap 32
        $b16 = Render-KadrPressIconBitmap 16
        $sg.DrawImage($b256, $panelX, 42, 200, 200)
        $sg.DrawImage($b64, $panelX + 220, 48, 64, 64)
        $sg.DrawImage($b32, $panelX + 220, 134, 32, 32)
        $sg.DrawImage($b16, $panelX + 220, 186, 16, 16)
        $b256.Dispose(); $b64.Dispose(); $b32.Dispose(); $b16.Dispose()
    }
    $lightBrush.Dispose()
    $sg.Dispose()
    $sheet.Save($PreviewSheetPath, [System.Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose()
}

Get-ChildItem $OutDir | Select-Object Name, Length
