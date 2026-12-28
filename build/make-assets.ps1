# Draws Crew's tray icons, package logos and widget images into src\Crew.App\Assets.
# Re-run after changing the art. Requires Windows PowerShell 5.1 (System.Drawing).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$assets = Join-Path $PSScriptRoot '..\src\Crew.App\Assets'
New-Item -ItemType Directory -Force (Join-Path $assets 'Widget') | Out-Null

# The logo is build\icon\*.svg: crew.svg with its shadows, crew-flat.svg without them for the small sizes, where a
# shadow only blurs, and the same two for the tray's warning. Edge draws them, each size on its own, so none is a shrunk one.
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'Microsoft Edge draws the icons, and it was not found.' }
$page = [System.Drawing.ColorTranslator]::FromHtml('#1A1A1A')
$sizes = 16, 20, 24, 30, 32, 36, 40, 44, 48, 50, 60, 64, 72, 80, 96, 110, 150, 200, 256

# Every size of one logo on a sheet, 300 px apart; returns the sheet.
function New-Sheet([string]$name) {
    $work = Join-Path ([System.IO.Path]::GetTempPath()) ('crew-icons-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $work | Out-Null
    $html = '<body style="margin:0;background:transparent">'
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $file = Join-Path $PSScriptRoot ('icon\' + $name + $(if ($sizes[$i] -lt 48) { '-flat' } else { '' }) + '.svg')
        $html += "<img src='$(([uri]$file).AbsoluteUri)' style='position:absolute;left:$(300 * ($i % 5))px;top:$(300 * [Math]::Floor($i / 5))px;width:$($sizes[$i])px;height:$($sizes[$i])px'>"
    }
    [System.IO.File]::WriteAllText("$work\sheet.html", $html)
    $a = '--headless=new', '--disable-gpu', '--hide-scrollbars', '--force-device-scale-factor=1', '--default-background-color=00000000',
        '--window-size=1500,1200', "--user-data-dir=`"$work\edge`"", "--screenshot=`"$work\sheet.png`"", "`"$(([uri]"$work\sheet.html").AbsoluteUri)`""
    Start-Process $edge $a -Wait -WindowStyle Hidden
    $ms = New-Object System.IO.MemoryStream (, [System.IO.File]::ReadAllBytes("$work\sheet.png"))
    $sheet = New-Object System.Drawing.Bitmap $ms
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    return $sheet
}
$logo = New-Sheet 'crew'
$warning = New-Sheet 'crew-warning'

function New-Brand([int]$size, [bool]$warn = $false) {
    $i = [Array]::IndexOf($sizes, $size)
    if ($i -lt 0) { throw "Add $size to `$sizes" }
    $rect = New-Object System.Drawing.Rectangle (300 * ($i % 5)), (300 * [Math]::Floor($i / 5)), $size, $size
    return $(if ($warn) { $warning } else { $logo }).Clone($rect, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
}

function Save-Png($bmp, $name) { $bmp.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose() }

function Save-Ico([bool]$warn, $name) {
    # PNG-compressed multi-size .ico
    $icoSizes = 16, 20, 24, 32, 40, 48, 64, 256
    $pngs = foreach ($s in $icoSizes) {
        $b = New-Brand $s $warn
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
        , $ms.ToArray()
    }
    $out = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $out
    $w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$icoSizes.Count)
    $offset = 6 + 16 * $icoSizes.Count
    for ($i = 0; $i -lt $icoSizes.Count; $i++) {
        $s = $icoSizes[$i]; $len = $pngs[$i].Length
        $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$len); $w.Write([UInt32]$offset)
        $offset += $len
    }
    foreach ($p in $pngs) { $w.Write($p) }
    [System.IO.File]::WriteAllBytes((Join-Path $assets $name), $out.ToArray())
}

Save-Ico $false 'crew.ico'
Save-Ico $true 'crew-warning.ico'

Save-Png (New-Brand 44) 'Square44x44Logo.png'
# Taskbar / Start / tray pick the exact size they need from these:
foreach ($t in 16, 20, 24, 30, 32, 36, 40, 44, 48, 60, 64, 72, 80, 96, 256) {
    Save-Png (New-Brand $t) "Square44x44Logo.targetsize-${t}_altform-unplated.png"
    Save-Png (New-Brand $t) "Square44x44Logo.targetsize-${t}.png"
}
Save-Png (New-Brand 150) 'Square150x150Logo.png'
Save-Png (New-Brand 50) 'StoreLogo.png'
Save-Png (New-Brand 256) 'Widget\icon.png'

# Wide tile and splash: the logo centred on the page colour.
foreach ($spec in @(@('Wide310x150Logo.png', 310, 150, 110), @('SplashScreen.png', 620, 300, 200))) {
    $bmp = New-Object System.Drawing.Bitmap $spec[1], $spec[2]
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear($page)
    $m = New-Brand $spec[3]
    $g.DrawImage($m, [int](($spec[1] - $spec[3]) / 2), [int](($spec[2] - $spec[3]) / 2), $spec[3], $spec[3]); $m.Dispose(); $g.Dispose()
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
