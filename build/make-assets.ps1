# Draws Crew's tray icons, package logos and widget images into src\Crew.App\Assets.
# Re-run after changing the art. Requires Windows PowerShell 5.1 (System.Drawing).
# Small sizes (taskbar, tray, Start) use a solid rounded tile with a white mark so they stay readable.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot '..\src\Crew.App\Assets'
New-Item -ItemType Directory -Force (Join-Path $assets 'Widget') | Out-Null

$accent = [System.Drawing.Color]::FromArgb(255, 59, 130, 246)  # Crew blue (#3B82F6)
$warn   = [System.Drawing.Color]::FromArgb(255, 240, 164, 58)  # amber (#F0A43A)

function New-Mark([int]$size, [System.Drawing.Color]$color, [bool]$transparent = $true) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear($(if ($transparent) { [System.Drawing.Color]::Transparent } else { $color }))
    $fill = New-Object System.Drawing.SolidBrush $(if ($transparent) { $color } else { [System.Drawing.Color]::White })
    # Three heads in a row: a crew.
    $r = $size * 0.105
    $cy = $size * 0.36
    foreach ($cx in @(($size * 0.24), ($size * 0.5), ($size * 0.76))) {
        $g.FillEllipse($fill, $cx - $r, $cy - $r, 2 * $r, 2 * $r)
        $g.FillPie($fill, $cx - $r * 1.15, $cy + $r * 1.3, 2.3 * $r, 2.3 * $r, 180, 180)
    }
    $g.Dispose()
    return $bmp
}

# Rounded tile with a bold white crew mark: two people in front, one behind. Readable at 16 px.
function New-Tile([int]$size, [System.Drawing.Color]$color) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $radius = [Math]::Max(2, $size * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $radius; $m = $size - 1
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($m - $d, 0, $d, $d, 270, 90)
    $path.AddArc($m - $d, $m - $d, $d, $d, 0, 90); $path.AddArc(0, $m - $d, $d, $d, 90, 90); $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush $color), $path)
    $white = [System.Drawing.Brushes]::White
    $dim = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(150, 255, 255, 255))
    # back person (centre, smaller, semi-white), then two front people (left, right)
    $people = @(@(0.50, 0.33, 0.115, $dim), @(0.31, 0.43, 0.135, $white), @(0.69, 0.43, 0.135, $white))
    foreach ($p in $people) {
        $cx = $size * $p[0]; $cy = $size * $p[1]; $r = $size * $p[2]
        $g.FillEllipse($p[3], $cx - $r, $cy - $r, 2 * $r, 2 * $r)
        $g.FillPie($p[3], $cx - $r * 1.55, $cy + $r * 1.25, 3.1 * $r, 3.1 * $r, 180, 180)
    }
    $g.Dispose()
    return $bmp
}

# Brand icon: vivid diagonal gradient tile, a black inset square with a bold white "C" and three dots (the crew).
function New-Brand([int]$size, [bool]$warning = $false) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::Black), ([System.Drawing.Color]::White), 45.0
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend 3
    $blend.Colors = if ($warning) {
        @([System.Drawing.Color]::FromArgb(255, 255, 196, 0), [System.Drawing.Color]::FromArgb(255, 255, 122, 24), [System.Drawing.Color]::FromArgb(255, 230, 40, 60))
    } else {
        @([System.Drawing.Color]::FromArgb(255, 255, 61, 135), [System.Drawing.Color]::FromArgb(255, 255, 153, 28), [System.Drawing.Color]::FromArgb(255, 45, 125, 255))
    }
    $blend.Positions = @(0.0, 0.5, 1.0)
    $grad.InterpolationColors = $blend
    $radius = [Math]::Max(2, $size * 0.2)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $radius; $m = $size - 1
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($m - $d, 0, $d, $d, 270, 90)
    $path.AddArc($m - $d, $m - $d, $d, $d, 0, 90); $path.AddArc(0, $m - $d, $d, $d, 90, 90); $path.CloseFigure()
    $g.FillPath($grad, $path)

    # Three chevrons pointing up-right, stacked diagonally: the crew moving forward together
    # (a nod to Jira's arrows, not its logo). Front one solid white, the two behind fade.
    $w = [Math]::Max(1.6, $size * 0.105)          # stroke width
    $arm = $size * 0.30                            # chevron arm length
    $step = $size * 0.135                          # diagonal offset between chevrons
    $tipX = $size * 0.775; $tipY = $size * 0.225   # front chevron corner (group centred)
    $alphas = @(110, 170, 255)                     # back -> front
    for ($k = 2; $k -ge 0; $k--) {
        $ox = $tipX - $k * $step; $oy = $tipY + $k * $step
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb($alphas[2 - $k], 255, 255, 255)), $w
        $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
        $pts = [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF ($ox - $arm), $oy),
            (New-Object System.Drawing.PointF $ox, $oy),
            (New-Object System.Drawing.PointF $ox, ($oy + $arm)))
        $g.DrawLines($pen, $pts)
        $pen.Dispose()
    }    $g.Dispose()
    return $bmp
}

function Save-Png($bmp, $name) { $bmp.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose() }

function Save-Ico([System.Drawing.Color]$color, $name) {
    # PNG-compressed multi-size .ico
    $sizes = 16, 24, 32, 48, 256
    $pngs = foreach ($s in $sizes) {
        $b = New-Brand $s ($color -eq $warn)
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
        , $ms.ToArray()
    }
    $out = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $out
    $w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]; $len = $pngs[$i].Length
        $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$len); $w.Write([UInt32]$offset)
        $offset += $len
    }
    foreach ($p in $pngs) { $w.Write($p) }
    [System.IO.File]::WriteAllBytes((Join-Path $assets $name), $out.ToArray())
}

Save-Ico $accent 'crew.ico'
Save-Ico $warn 'crew-warning.ico'

Save-Png (New-Brand 44) 'Square44x44Logo.png'
# Taskbar / Start / tray pick the exact size they need from these:
foreach ($t in 16, 20, 24, 30, 32, 36, 40, 44, 48, 60, 64, 72, 80, 96, 256) {
    Save-Png (New-Brand $t) "Square44x44Logo.targetsize-${t}_altform-unplated.png"
    Save-Png (New-Brand $t) "Square44x44Logo.targetsize-${t}.png"
}
Save-Png (New-Brand 150) 'Square150x150Logo.png'
Save-Png (New-Brand 50) 'StoreLogo.png'
Save-Png (New-Brand 256) 'Widget\icon.png'

# Wide tile and splash: mark centred on accent.
foreach ($spec in @(@('Wide310x150Logo.png', 310, 150), @('SplashScreen.png', 620, 300))) {
    $bmp = New-Object System.Drawing.Bitmap $spec[1], $spec[2]
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear($accent)
    $m = New-Mark $spec[2] $accent $false
    $g.DrawImage($m, ($spec[1] - $spec[2]) / 2, 0); $m.Dispose(); $g.Dispose()
    Save-Png $bmp $spec[0]
}

# Widget picker screenshot: a sketch of the medium card.
$bmp = New-Object System.Drawing.Bitmap 600, 300
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAlias'
$g.Clear([System.Drawing.Color]::FromArgb(255, 243, 243, 243))
$bold = New-Object System.Drawing.Font 'Segoe UI Semibold', 20
$reg = New-Object System.Drawing.Font 'Segoe UI', 18
$dark = [System.Drawing.Brushes]::Black
$grey = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 96, 96, 96))
$g.DrawString('Crew', $bold, $dark, 24, 16)
$rows = @(@('Sara', 'PROJ-123  Fix login redirect'), @('Fred', 'PROJ-118  Export to PDF'), @('Rita', 'Nothing in progress'))
$y = 70
foreach ($r in $rows) { $g.DrawString($r[0], $bold, $dark, 24, $y); $g.DrawString($r[1], $reg, $grey, 170, $y + 2); $y += 64 }
$g.Dispose()
Save-Png $bmp 'Widget\screenshot.png'

Write-Host "Assets written to $assets"
