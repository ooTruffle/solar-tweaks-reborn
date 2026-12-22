<#
  Builds dist\SolarTweaksRebornSetup-<version>.exe: the engine jar, the launcher, and everything they
  need at run time, packed into one per-user installer (installer\Installer.cs).

    powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -Version 1.0.0
    powershell -ExecutionPolicy Bypass -File .\installer\build-installer.ps1 -Version 1.0.0 -JavaHome C:\path\to\jdk-17

  Needs a JDK 17+ for the engine (JAVA_HOME or -JavaHome) and the .NET Framework 4 C# compiler that
  ships with Windows. Rust (cargo) is optional: without it the installer carries only the plain
  launcher window.
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$JavaHome = $env:JAVA_HOME
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'

function Step($text) { Write-Host "== $text" -ForegroundColor Cyan }

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3" }
if (-not $JavaHome -or -not (Test-Path (Join-Path $JavaHome 'bin\javac.exe'))) {
    throw "A JDK is needed for the engine: pass -JavaHome or set JAVA_HOME to a JDK 17+ (not a JRE)."
}

Step 'Engine'
Push-Location (Join-Path $root 'engine')
try {
    $env:JAVA_HOME = $JavaHome
    & .\gradlew.bat -q build -x test
    if ($LASTEXITCODE -ne 0) { throw "The engine build failed." }
} finally { Pop-Location }
$jar = Get-ChildItem (Join-Path $root 'engine\agent\build\libs') -Filter 'solar-engine-modern-*.jar' | Select-Object -First 1
if (-not $jar) { throw "The engine jar was not built." }

Step 'Badlion engine'
Push-Location (Join-Path $root 'badlion-engine')
try {
    $env:JAVA_HOME = $JavaHome
    & .\gradlew.bat -q :agent:shadowJar --no-daemon
    if ($LASTEXITCODE -ne 0) { throw "The Badlion engine build failed." }
} finally { Pop-Location }
$badlionJar = Get-ChildItem (Join-Path $root 'badlion-engine\agent\build\libs') -Filter 'Solar-Engine-Badlion-*.jar' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $badlionJar) { throw "The Badlion engine jar was not built." }

Step 'Launcher'
& cmd /c (Join-Path $root 'launcher\build.cmd')
if ($LASTEXITCODE -ne 0) { throw "The launcher build failed." }

Step 'Staging'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item $jar.FullName (Join-Path $stage 'solar-engine-modern.jar')
Copy-Item $badlionJar.FullName (Join-Path $stage 'solar-engine-badlion.jar')
foreach ($f in 'config.json', 'README.md', 'verify.ps1', 'make-logo.ps1', 'import-overlay.ps1', 'enable-solar.ps1') {
    Copy-Item (Join-Path $root $f) $stage
}
Copy-Item (Join-Path $root 'config-badlion.json') $stage
Copy-Item (Join-Path $root 'badlion-engine\LICENSE.md') (Join-Path $stage 'BADLION-ENGINE-LICENSE.md')
Copy-Item (Join-Path $root 'openbadlion-runtime') $stage -Recurse
Copy-Item (Join-Path $root 'engine\LICENSE.md') (Join-Path $stage 'LICENSE.md')
Copy-Item (Join-Path $root 'overrides') $stage -Recurse
Copy-Item (Join-Path $root 'branding') $stage -Recurse
# The launcher's settings editor reads the config layout from the engine source.
$schema = 'engine\agent\src\main\kotlin\com\solartweaks\engine\Configuration.kt'
New-Item -ItemType Directory -Force (Split-Path (Join-Path $stage $schema)) | Out-Null
Copy-Item (Join-Path $root $schema) (Join-Path $stage $schema)
$badlionSchema = 'badlion-engine\agent\src\main\kotlin\com\solartweaks\engine\Configuration.kt'
New-Item -ItemType Directory -Force (Split-Path (Join-Path $stage $badlionSchema)) | Out-Null
Copy-Item (Join-Path $root $badlionSchema) (Join-Path $stage $badlionSchema)
$l = Join-Path $stage 'launcher'
New-Item -ItemType Directory -Force $l | Out-Null
foreach ($f in 'SolarLauncher.exe', 'solar-cli.exe', 'solar-launcher.exe', 'README.md') {
    $p = Join-Path $root "launcher\$f"
    if (Test-Path $p) { Copy-Item $p $l }
}
Copy-Item (Join-Path $root 'launcher\assets') $l -Recurse

Step 'Payload'
$payload = Join-Path $dist 'payload.zip'
if (Test-Path $payload) { Remove-Item $payload -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Step 'Installer'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$info = Join-Path $dist 'AssemblyInfo.cs'
@"
using System.Reflection;
[assembly: AssemblyTitle("Solar Tweaks Reborn setup")]
[assembly: AssemblyProduct("Solar Tweaks Reborn")]
[assembly: AssemblyVersion("$Version.0")]
[assembly: AssemblyFileVersion("$Version.0")]
"@ | Set-Content -Encoding UTF8 $info
$out = Join-Path $dist "SolarTweaksRebornSetup-$Version.exe"
& $csc /nologo /optimize+ /target:winexe /platform:anycpu /codepage:65001 "/out:$out" `
    "/win32icon:$(Join-Path $root 'launcher\assets\solar.ico')" "/resource:$payload,payload.zip" "/resource:$(Join-Path $root 'branding\solar-logo-white.png'),logo.png" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:Microsoft.CSharp.dll `
    (Join-Path $PSScriptRoot 'Installer.cs') (Join-Path $PSScriptRoot 'SetupForm.cs') $info
if ($LASTEXITCODE -ne 0) { throw "The installer build failed." }
Write-Host "Built $out ($([math]::Round((Get-Item $out).Length / 1MB, 1)) MB)" -ForegroundColor Green
