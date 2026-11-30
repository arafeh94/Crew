# Draws Crew's tray icons, package logos and widget images into src\Crew.App\Assets.
# Re-run after changing the art. Requires Windows PowerShell 5.1 (System.Drawing).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot '..\src\Crew.App\Assets'
New-Item -ItemType Directory -Force (Join-Path $assets 'Widget') | Out-Null

$accent = [System.Drawing.Color]::FromArgb(255, 0, 103, 192)   # Windows blue
$warn   = [System.Drawing.Color]::FromArgb(255, 232, 145, 0)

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

function Save-Png($bmp, $name) { $bmp.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose() }

function Save-Ico([System.Drawing.Color]$color, $name) {
    # PNG-compressed multi-size .ico
    $sizes = 16, 24, 32, 48, 256
    $pngs = foreach ($s in $sizes) {
        $b = New-Mark $s $color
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

Save-Png (New-Mark 44 $accent) 'Square44x44Logo.png'
Save-Png (New-Mark 44 $accent) 'Square44x44Logo.targetsize-44_altform-unplated.png'
Save-Png (New-Mark 150 $accent $false) 'Square150x150Logo.png'
Save-Png (New-Mark 50 $accent $false) 'StoreLogo.png'
Save-Png (New-Mark 256 $accent) 'Widget\icon.png'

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
