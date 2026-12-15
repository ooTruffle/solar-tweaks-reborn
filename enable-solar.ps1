# Adds (or removes, with -Remove) the Solar Engine agent to the Lunar launcher's JVM arguments.
# Run it with the Lunar launcher fully closed (also quit it from the system tray).
param([switch]$Remove)

$cfg = Join-Path $env:USERPROFILE '.lunarclient\settings\launcher.json'
# The Lunar launcher splits its JVM arguments on spaces, so a folder such as
# "...\Programs\Solar Tweaks Reborn" is passed by its Windows short name (no spaces).
$here = $PSScriptRoot
if ($here -match '\s') {
    try { $here = (New-Object -ComObject Scripting.FileSystemObject).GetFolder($PSScriptRoot).ShortPath } catch { }
}
if ($here -match '\s') {
    Write-Host "This folder's path has spaces and the drive has no short names for it:" -ForegroundColor Red
    Write-Host "  $PSScriptRoot"
    Write-Host "Move it to a folder without spaces, then run this again."
    exit 1
}
$here = $here -replace '\\', '/'
$agent = "-javaagent:$here/solar-engine-modern.jar=$here/config.json"

$running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -like '*lunar*' -and $_.ProcessName -notlike 'java*' }
if ($running) {
    Write-Host "The Lunar launcher is still running:" -ForegroundColor Red
    $running | ForEach-Object { Write-Host "  $($_.ProcessName) ($($_.Id))" }
    Write-Host "Quit it (including from the system tray), then run this again."
    exit 1
}
if (-not (Test-Path $cfg)) { Write-Host "Not found: $cfg" -ForegroundColor Red; exit 1 }

$backup = "$cfg.bak-$(Get-Date -Format yyyyMMdd-HHmmss)"
Copy-Item $cfg $backup
$json = Get-Content $cfg -Raw | ConvertFrom-Json

$current = ''
if ($json.settings.PSObject.Properties.Name -contains 'jvmArgs') { $current = [string]$json.settings.jvmArgs }
$parts = @($current -split '\s+' | Where-Object { $_ -and $_ -notlike '-javaagent:*solar-engine*' })
if (-not $Remove) { $parts += $agent }
$new = ($parts -join ' ').Trim()

if ($json.settings.PSObject.Properties.Name -contains 'jvmArgs') { $json.settings.jvmArgs = $new }
else { $json.settings | Add-Member -NotePropertyName jvmArgs -NotePropertyValue $new }

$text = $json | ConvertTo-Json -Depth 50
[System.IO.File]::WriteAllText($cfg, $text, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Backup saved: $backup"
if ($Remove) { Write-Host "Solar Engine removed. JVM arguments now: '$new'" -ForegroundColor Green }
else { Write-Host "Solar Engine added. JVM arguments now: '$new'" -ForegroundColor Green }
Write-Host "Start the Lunar launcher and play as normal."
