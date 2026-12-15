<#
  Offline check: runs every class of your CURRENT Lunar install through the agent's
  transformers (same code the agent uses in-game) and bytecode-verifies the result.
  It never starts Lunar or Minecraft and never touches your account.

  Run it after every Lunar update:  powershell -ExecutionPolicy Bypass -File .\verify.ps1
  Use -AllCaches to also test every Genesis bake cache (older Lunar builds/profiles).
#>
param(
    [string]$Config = (Join-Path $PSScriptRoot 'config.json'),
    [switch]$AllCaches
)
$ErrorActionPreference = 'Stop'
$lc = Join-Path $env:USERPROFILE '.lunarclient'
$multiver = Join-Path $lc 'offline\multiver'
$agent = Join-Path $PSScriptRoot 'solar-engine-modern.jar'

# Any Java 17+ works; prefer one of Lunar's own bundled runtimes.
$java = Get-ChildItem (Join-Path $lc 'jre') -Recurse -Filter java.exe -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -match '\\zulu(1[7-9]|2\d)' } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $java) { $java = Get-Command java -ErrorAction Stop } else { $java = $java.FullName }

$targets = @((Join-Path $multiver 'lunar.jar'), (Join-Path $multiver 'genesis-0.1.0-SNAPSHOT-all.jar'))
$caches = Get-ChildItem (Join-Path $multiver 'cache') -Recurse -Filter bake.zip -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending
if ($AllCaches) { $targets += $caches.FullName } elseif ($caches) { $targets += $caches[0].FullName }

& $java -jar $agent $Config @targets
exit $LASTEXITCODE
