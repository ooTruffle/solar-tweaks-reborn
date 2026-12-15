<#
  Imports the assets of an overlay/resource pack into overrides\assets for the assetOverrides tweak.

  Only files that:
    - are under assets\ and exist in the current lunar.jar,
    - differ from Lunar's own copy of the same file,
    - are not under assets\lunar\lang\ (unless -IncludeLanguage)
  are written; existing overrides at those paths are replaced. A PNG whose size differs from
  Lunar's copy is fitted to Lunar's size. Broken/empty PNGs are skipped. Nothing outside the
  overrides folder is edited.

    powershell -ExecutionPolicy Bypass -File .\import-overlay.ps1 -Zip "C:\path\pack.zip"
    powershell -ExecutionPolicy Bypass -File .\import-overlay.ps1 -Zip ... -ListOnly
    powershell -ExecutionPolicy Bypass -File .\import-overlay.ps1 -Zip ... -IncludeLanguage
#>
param(
    [Parameter(Mandatory=$true)][string]$Zip,
    [string]$Overrides = (Join-Path $PSScriptRoot 'overrides'),
    [string]$LunarJar = (Join-Path $env:USERPROFILE '.lunarclient\offline\multiver\lunar.jar'),
    [switch]$IncludeLanguage,
    [switch]$ListOnly
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $Zip)) { throw "Pack not found: $Zip" }
if (-not (Test-Path -LiteralPath $LunarJar)) { throw "lunar.jar not found: $LunarJar (open the official launcher once)" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Drawing

$overridesFull = [System.IO.Path]::GetFullPath($Overrides)
$pack = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Zip))
$lunar = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $LunarJar))
$same = 0; $absent = 0; $language = 0; $written = 0
$resized = New-Object System.Collections.Generic.List[string]
$skipped = New-Object System.Collections.Generic.List[string]
$imported = New-Object System.Collections.Generic.List[string]

function Read-AllBytes([System.IO.Stream]$s) {
    $ms = New-Object System.IO.MemoryStream
    $s.CopyTo($ms)
    return ,$ms.ToArray()
}

function Open-Image([byte[]]$bytes, [System.IO.MemoryStream]$keep) {
    # The MemoryStream must stay alive for as long as the Image does.
    $keep.Write($bytes, 0, $bytes.Length)
    $keep.Position = 0
    return [System.Drawing.Image]::FromStream($keep)
}

function To-Argb([System.Drawing.Image]$img) {
    # Normalise to 32bpp ARGB so pixel comparisons do not depend on the PNG's encoding.
    $bmp = New-Object System.Drawing.Bitmap $img.Width, $img.Height, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImageUnscaled($img, 0, 0)
    $g.Dispose()
    return $bmp
}

function Get-Pixels([System.Drawing.Bitmap]$bmp) {
    $rect = New-Object System.Drawing.Rectangle 0, 0, $bmp.Width, $bmp.Height
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $bytes = New-Object 'System.Byte[]' ($data.Stride * $bmp.Height)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
        return ,$bytes
    } finally { $bmp.UnlockBits($data) }
}

function Test-Empty([System.Drawing.Bitmap]$bmp) {
    $bytes = Get-Pixels $bmp
    for ($i = 3; $i -lt $bytes.Length; $i += 4) { if ($bytes[$i] -ne 0) { return $false } }
    return $true
}

function Test-SamePixels([System.Drawing.Bitmap]$a, [System.Drawing.Bitmap]$b) {
    if ($a.Width -ne $b.Width -or $a.Height -ne $b.Height) { return $false }
    $pa = Get-Pixels $a
    $pb = Get-Pixels $b
    return [System.Linq.Enumerable]::SequenceEqual($pa, $pb)
}

function Save-Png([System.Drawing.Image]$img, [System.IO.MemoryStream]$out) {
    $img.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    return ,$out.ToArray()
}

function Fit-Image([System.Drawing.Image]$src, [int]$w, [int]$h) {
    $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $s = [Math]::Min($w / $src.Width, $h / $src.Height)
    $dw = [int][Math]::Round($src.Width * $s); $dh = [int][Math]::Round($src.Height * $s)
    $g.DrawImage($src, [int](($w - $dw) / 2), [int](($h - $dh) / 2), $dw, $dh)
    $g.Dispose()
    return $bmp
}

try {
    foreach ($e in $pack.Entries) {
        if ($e.FullName.EndsWith('/') -or $e.FullName.EndsWith('\')) { continue }
        $path = $e.FullName.Replace('\', '/')
        if (-not $path.StartsWith('assets/')) { continue }
        if (-not $IncludeLanguage -and $path.StartsWith('assets/lunar/lang/')) { $language++; continue }
        $orig = $lunar.GetEntry($path)
        if ($null -eq $orig) { $absent++; continue }

        $ps = $e.Open(); [byte[]]$packBytes = Read-AllBytes $ps; $ps.Close()
        $os = $orig.Open(); [byte[]]$origBytes = Read-AllBytes $os; $os.Close()
        if ([System.Linq.Enumerable]::SequenceEqual($packBytes, $origBytes)) { $same++; continue }

        [byte[]]$result = $packBytes
        if ($path.ToLowerInvariant().EndsWith('.png')) {
            $packKeep = New-Object System.IO.MemoryStream
            $origKeep = New-Object System.IO.MemoryStream
            try {
                $src = Open-Image $packBytes $packKeep
                $dst = Open-Image $origBytes $origKeep
            } catch {
                $skipped.Add("$path (could not decode the PNG)")
                $packKeep.Dispose(); $origKeep.Dispose()
                continue
            }
            $srcNorm = To-Argb $src
            $dstNorm = To-Argb $dst
            try {
                if ($src.Width -ne $dst.Width -or $src.Height -ne $dst.Height) {
                    if (Test-Empty $srcNorm) {
                        $skipped.Add("$path (empty $($src.Width)x$($src.Height) image; left Lunar's)")
                        continue
                    }
                    $fit = Fit-Image $src $dst.Width $dst.Height
                    if (Test-SamePixels $fit $dstNorm) { $fit.Dispose(); $same++; continue }
                    $out = New-Object System.IO.MemoryStream
                    $result = Save-Png $fit $out
                    $out.Dispose(); $fit.Dispose()
                    $resized.Add("$path ($($src.Width)x$($src.Height) -> $($dst.Width)x$($dst.Height))")
                } elseif (Test-SamePixels $srcNorm $dstNorm) {
                    $same++
                    continue
                }
            } finally {
                $srcNorm.Dispose(); $dstNorm.Dispose()
                $src.Dispose(); $dst.Dispose(); $packKeep.Dispose(); $origKeep.Dispose()
            }
        }

        $written++
        $imported.Add($path)
        if ($ListOnly) { continue }
        $outPath = [System.IO.Path]::GetFullPath((Join-Path $overridesFull $path))
        if (-not $outPath.StartsWith($overridesFull + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to write outside the overrides folder: $path"
        }
        New-Item -ItemType Directory -Force -Path (Split-Path $outPath) | Out-Null
        [System.IO.File]::WriteAllBytes($outPath, $result)
    }
} finally {
    $lunar.Dispose()
    $pack.Dispose()
}

Write-Host ""
Write-Host "Overlay: $([System.IO.Path]::GetFileName($Zip))"
if ($ListOnly) { Write-Host "List only: nothing was written." }
else { Write-Host "Wrote $written file(s) to $overridesFull" }
Write-Host "Skipped: $same identical to Lunar, $absent not in the current lunar.jar, $language language file(s)"
if ($resized.Count -gt 0) {
    Write-Host "Resized to Lunar's dimensions:"
    $resized | ForEach-Object { Write-Host "  $_" }
}
if ($skipped.Count -gt 0) {
    Write-Host "Not imported:"
    $skipped | ForEach-Object { Write-Host "  $_" }
}
if ($ListOnly -and $imported.Count -gt 0) {
    Write-Host "Would write:"
    $imported | Sort-Object | ForEach-Object { Write-Host "  $_" }
}
