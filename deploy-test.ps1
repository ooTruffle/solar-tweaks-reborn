<#
  Builds the engine and launcher from this repository and copies the runnable files into a test
  folder (default: ..\solar-modern, next to the repository). This repository is the only source
  tree; the test folder is a runtime copy.

  The test folder's config.json, launcher settings, logs, cache and existing overrides are kept;
  override files that do not exist there yet are added. Use -ResetOverrides to replace overrides
  with this repository's copy. -NoBuild copies the current build outputs without rebuilding.

    powershell -ExecutionPolicy Bypass -File .\deploy-test.ps1 -JavaHome C:\path\to\jdk-17
#>
param(
    [string]$Target = (Join-Path (Split-Path $PSScriptRoot -Parent) 'solar-modern'),
    [string]$JavaHome = $env:JAVA_HOME,
    [switch]$NoBuild,
    [switch]$ResetOverrides
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$targetFull = [System.IO.Path]::GetFullPath($Target)
if ($targetFull.TrimEnd('\') -eq $root.TrimEnd('\')) { throw 'The test target cannot be the repository itself.' }
if (-not (Test-Path -LiteralPath $targetFull)) { New-Item -ItemType Directory -Force -Path $targetFull | Out-Null }

function Step($text) { Write-Host "== $text" -ForegroundColor Cyan }
function Copy-Replace($source, $destination) {
    if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
    Copy-Item -LiteralPath $source -Destination $destination -Recurse -Force
}

if (-not $NoBuild) {
    Step 'Engine'
    if (-not $JavaHome -or -not (Test-Path (Join-Path $JavaHome 'bin\javac.exe'))) {
        throw 'A JDK is needed for the engine: pass -JavaHome or set JAVA_HOME to a JDK 17+.'
    }
    Push-Location (Join-Path $root 'engine')
    try {
        $env:JAVA_HOME = $JavaHome
        & .\gradlew.bat -q :agent:shadowJar
        if ($LASTEXITCODE -ne 0) { throw 'The engine build failed.' }
    } finally { Pop-Location }

    Step 'Badlion engine'
    Push-Location (Join-Path $root 'badlion-engine')
    try {
        $env:JAVA_HOME = $JavaHome
        & .\gradlew.bat -q :agent:shadowJar --no-daemon
        if ($LASTEXITCODE -ne 0) { throw 'The Badlion engine build failed.' }
    } finally { Pop-Location }

    Step 'Launcher'
    & cmd /c (Join-Path $root 'launcher\build.cmd')
    if ($LASTEXITCODE -ne 0) { throw 'The launcher build failed.' }
}

$jar = Get-ChildItem (Join-Path $root 'engine\agent\build\libs') -Filter 'solar-engine-modern-*.jar' |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $jar) { throw 'The engine jar was not built.' }
$badlionJar = Get-ChildItem (Join-Path $root 'badlion-engine\agent\build\libs') -Filter 'Solar-Engine-Badlion-*.jar' |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $badlionJar) { throw 'The Badlion engine jar was not built.' }
if (-not (Test-Path (Join-Path $root 'launcher\solar-cli.exe'))) { throw 'The launcher was not built.' }

Step 'Runtime files'
Copy-Item -LiteralPath $jar.FullName -Destination (Join-Path $root 'solar-engine-modern.jar') -Force
Copy-Item -LiteralPath $jar.FullName -Destination (Join-Path $targetFull 'solar-engine-modern.jar') -Force
Copy-Item -LiteralPath $badlionJar.FullName -Destination (Join-Path $root 'solar-engine-badlion.jar') -Force
Copy-Item -LiteralPath $badlionJar.FullName -Destination (Join-Path $targetFull 'solar-engine-badlion.jar') -Force
foreach ($f in 'enable-solar.ps1', 'import-overlay.ps1', 'make-logo.ps1', 'verify.ps1', 'README.md') {
    Copy-Item -LiteralPath (Join-Path $root $f) -Destination (Join-Path $targetFull $f) -Force
}
Copy-Item -LiteralPath (Join-Path $root 'engine\LICENSE.md') -Destination (Join-Path $targetFull 'LICENSE.md') -Force
if (-not (Test-Path -LiteralPath (Join-Path $targetFull 'config-badlion.json'))) {
    Copy-Item -LiteralPath (Join-Path $root 'config-badlion.json') -Destination (Join-Path $targetFull 'config-badlion.json') -Force
}
Copy-Item -LiteralPath (Join-Path $root 'badlion-engine\LICENSE.md') -Destination (Join-Path $targetFull 'BADLION-ENGINE-LICENSE.md') -Force
Copy-Replace (Join-Path $root 'openbadlion-runtime') (Join-Path $targetFull 'openbadlion-runtime')
if (-not (Test-Path (Join-Path $targetFull 'config.json'))) {
    Copy-Item -LiteralPath (Join-Path $root 'config.json') -Destination (Join-Path $targetFull 'config.json') -Force
}
Copy-Replace (Join-Path $root 'branding') (Join-Path $targetFull 'branding')

Step 'Overrides'
if ($ResetOverrides) {
    Copy-Replace (Join-Path $root 'overrides') (Join-Path $targetFull 'overrides')
} else {
    $srcBase = Join-Path $root 'overrides'
    $dstBase = Join-Path $targetFull 'overrides'
    New-Item -ItemType Directory -Force -Path $dstBase | Out-Null
    Get-ChildItem $srcBase -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($srcBase.Length).TrimStart('\')
        $dest = Join-Path $dstBase $rel
        if (-not (Test-Path -LiteralPath $dest)) {
            New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
            Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
        }
    }
}

Step 'Launcher files'
$launcher = Join-Path $targetFull 'launcher'
New-Item -ItemType Directory -Force -Path $launcher | Out-Null
foreach ($f in 'SolarLauncher.exe', 'solar-cli.exe', 'solar-launcher.exe', 'Solar Launcher.cmd', 'README.md') {
    $p = Join-Path $root "launcher\$f"
    if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination (Join-Path $launcher $f) -Force }
}
Copy-Replace (Join-Path $root 'launcher\assets') (Join-Path $launcher 'assets')

Step 'Schema'
$schema = 'engine\agent\src\main\kotlin\com\solartweaks\engine\Configuration.kt'
$schemaDest = Join-Path $targetFull $schema
New-Item -ItemType Directory -Force -Path (Split-Path $schemaDest) | Out-Null
Copy-Item -LiteralPath (Join-Path $root $schema) -Destination $schemaDest -Force
$badlionSchema = 'badlion-engine\agent\src\main\kotlin\com\solartweaks\engine\Configuration.kt'
$badlionSchemaDest = Join-Path $targetFull $badlionSchema
New-Item -ItemType Directory -Force -Path (Split-Path $badlionSchemaDest) | Out-Null
Copy-Item -LiteralPath (Join-Path $root $badlionSchema) -Destination $badlionSchemaDest -Force

Step 'Prune duplicate sources'
foreach ($rel in 'src\solar-engine-src', 'launcher\src', 'launcher\ui', 'launcher\build.cmd') {
    $p = Join-Path $targetFull $rel
    if (Test-Path -LiteralPath $p) {
        Remove-Item -LiteralPath $p -Recurse -Force
        Write-Host "Removed $rel"
    }
}

Write-Host "Deployed to $targetFull" -ForegroundColor Green
