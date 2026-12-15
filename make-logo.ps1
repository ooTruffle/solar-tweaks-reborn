<#
  Builds a logo replacement pack for the Solar Engine "assetOverrides" tweak.

  Writes resized copies of your image to every path Lunar loads its logo from, inside the
  overrides folder (default: .\overrides next to this script). Nothing in Lunar's own files
  is changed; delete the files (or run with -Remove) to get Lunar's logo back.

    powershell -ExecutionPolicy Bypass -File .\make-logo.ps1 -Image C:\path\my-logo.png
    powershell -ExecutionPolicy Bypass -File .\make-logo.ps1 -Image logo.png -Wordmark banner.png
    powershell -ExecutionPolicy Bypass -File .\make-logo.ps1 -Remove

  -Image     square-ish logo (PNG with transparency works best)
  -Wordmark  optional wide "logo + name" banner; without it Lunar's wide wordmark banners stay
  -KeepStars keep Lunar's twinkling stars over the animated main-menu logo
#>
param(
    [string]$Image,
    [string]$Wordmark,
    [string]$Overrides = (Join-Path $PSScriptRoot 'overrides'),
    [switch]$KeepStars,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$manifest = Join-Path $Overrides 'logo-files.txt'

if ($Remove) {
    if (Test-Path $manifest) {
        Get-Content $manifest | ForEach-Object { $f = Join-Path $Overrides $_; if (Test-Path $f) { Remove-Item $f } }
        Remove-Item $manifest
        Write-Host "Logo pack removed. Lunar's own logo is back next launch." -ForegroundColor Green
    } else { Write-Host "No logo pack found in $Overrides" }
    exit 0
}
if (-not $Image -or -not (Test-Path $Image)) { Write-Host "Give your logo with -Image <file>" -ForegroundColor Red; exit 1 }

$written = New-Object System.Collections.Generic.List[string]
function Save-Fit([System.Drawing.Image]$src, [int]$w, [int]$h, [string]$rel) {
    $out = Join-Path $Overrides $rel
    New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
    $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    if ($src) {
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $s = [Math]::Min($w / $src.Width, $h / $src.Height)
        $dw = [int][Math]::Round($src.Width * $s); $dh = [int][Math]::Round($src.Height * $s)
        $g.DrawImage($src, [int](($w - $dw) / 2), [int](($h - $dh) / 2), $dw, $dh)
    }
    $g.Dispose()
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $written.Add($rel)
}
function Save-Svg([System.Drawing.Image]$src, [string]$rel) {
    # Same viewBox as Lunar's own SVGs, with the image embedded as a PNG.
    $vw = 167.8; $vh = 152.86
    $tmp = [System.IO.Path]::GetTempFileName()
    $bmp = New-Object System.Drawing.Bitmap 336, 306, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::Transparent)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $s = [Math]::Min(336 / $src.Width, 306 / $src.Height)
    $dw = [int]($src.Width * $s); $dh = [int]($src.Height * $s)
    $g.DrawImage($src, [int]((336 - $dw) / 2), [int]((306 - $dh) / 2), $dw, $dh); $g.Dispose()
    $bmp.Save($tmp, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    $b64 = [Convert]::ToBase64String([System.IO.File]::ReadAllBytes($tmp)); Remove-Item $tmp
    $svg = "<svg xmlns=`"http://www.w3.org/2000/svg`" xmlns:xlink=`"http://www.w3.org/1999/xlink`" viewBox=`"0 0 $vw $vh`">" +
           "<image width=`"$vw`" height=`"$vh`" preserveAspectRatio=`"xMidYMid meet`" href=`"data:image/png;base64,$b64`" xlink:href=`"data:image/png;base64,$b64`"/></svg>"
    $out = Join-Path $Overrides $rel
    New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
    [System.IO.File]::WriteAllText($out, $svg, (New-Object System.Text.UTF8Encoding($false)))
    $written.Add($rel)
}

$logo = [System.Drawing.Image]::FromFile((Resolve-Path $Image))
$L = 'assets/lunar'

# Plain logo sizes
foreach ($s in @(@(16,16,'logo/logo-16x16.png'), @(24,24,'logo/logo-24x24.png'), @(32,32,'logo/logo-32x32.png'),
                 @(64,64,'logo/logo-64x64.png'), @(100,100,'logo/logo-100x100.png'), @(128,117,'logo/logo-128x117.png'),
                 @(256,256,'logo/logo-256x256.png'), @(22,22,'icons/assets/logo-22x22.png'))) {
    Save-Fit $logo $s[0] $s[1] "$L/$($s[2])"
}
# Animated main-menu logo: base image, holiday variants, star frames
Save-Fit $logo 128 117 "$L/animatedlogo/128/logo_128_no_stars.png"
Save-Fit $logo 64 59 "$L/animatedlogo/64/logo_64_no_stars.png"
Save-Fit $logo 256 234 "$L/animatedlogo/128/logo-anniversary-hat.png"
Save-Fit $logo 256 234 "$L/animatedlogo/128/logo-santa-hat.png"
if (-not $KeepStars) {
    1..8 | ForEach-Object {
        Save-Fit $null 128 117 "$L/animatedlogo/128/logo_128_star_$_.png"
        Save-Fit $null 64 59 "$L/animatedlogo/64/logo_64_star_$_.png"
    }
}
# SVG icons (main-menu logo button, large logo)
Save-Svg $logo "$L/icons/mainmenu/logo.svg"
Save-Svg $logo "$L/logo/logo-200x182.svg"

if ($Wordmark) {
    $wm = [System.Drawing.Image]::FromFile((Resolve-Path $Wordmark))
    foreach ($s in @(@(216,33,'logo-branding-215x33.png'), @(215,33,'logo-branding-light-215x33.png'),
                     @(430,66,'logo-branding-light-430x66.png'), @(300,60,'logo-branding-thick-300x60.png'),
                     @(440,88,'logo-branding-thick-440x88.png'), @(390,60,'logo-branding-thick-logo-390x60.png'))) {
        Save-Fit $wm $s[0] $s[1] "$L/logo/$($s[2])"
    }
    $wm.Dispose()
}
$logo.Dispose()

# Remember what we wrote, so -Remove only deletes our own files
$old = if (Test-Path $manifest) { Get-Content $manifest } else { @() }
($old + $written) | Sort-Object -Unique | Set-Content $manifest
Write-Host "Wrote $($written.Count) logo files to $Overrides" -ForegroundColor Green
Write-Host "Restart Lunar to see them (the assetOverrides tweak must be enabled in config.json)."
