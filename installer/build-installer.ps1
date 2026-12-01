param(
    [switch]$RebuildPlugin
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $scriptDir
$releasesDir = Join-Path $rootDir "releases"

if ($RebuildPlugin) {
    & powershell -ExecutionPolicy Bypass -File (Join-Path $rootDir "scripts\build-revit2025.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Revit 2025 plugin build failed." }
}

$stageResDir = Join-Path $scriptDir "obj_res"
if (Test-Path $stageResDir) { Remove-Item $stageResDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageResDir | Out-Null

$manifestLines = New-Object System.Collections.Generic.List[string]
$resArgs = New-Object System.Collections.Generic.List[string]

$versions = @("2024", "2025", "2026")
foreach ($ver in $versions) {
    $payloadRoot = Join-Path $releasesDir "Revit$ver\revit_mcp_plugin"
    if (-not (Test-Path $payloadRoot)) { continue }

    $files = Get-ChildItem $payloadRoot -Recurse -File | Where-Object {
        $_.Extension -ne ".pdb" -and
        $_.Name -notlike "RevitAPI*" -and
        $_.Name -ne "commandRegistry.json"
    }

    $idx = 0
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($payloadRoot.Length + 1)
        $resName = "payload_${ver}_${idx}.bin"
        $idx++

        $sha = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $manifestLines.Add("$ver|$resName|$rel|$sha")
        $resArgs.Add("/resource:$($f.FullName),$resName")
    }
}

if ($manifestLines.Count -eq 0) {
    throw "No plugin payloads found under $releasesDir"
}

$manifestPath = Join-Path $stageResDir "payload_manifest.txt"
[System.IO.File]::WriteAllLines($manifestPath, $manifestLines, [System.Text.Encoding]::UTF8)

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "C# compiler not found at $csc"
}

$outExe = Join-Path $releasesDir "RevitMCP-Setup.exe"
$win32Manifest = Join-Path $scriptDir "app.manifest"
$source = Join-Path $scriptDir "Program.cs"

$cscArgs = New-Object System.Collections.Generic.List[string]
$cscArgs.Add("/nologo")
$cscArgs.Add("/target:winexe")
$cscArgs.Add("/platform:x64")
$cscArgs.Add("/optimize+")
$cscArgs.Add("/out:$outExe")
$cscArgs.Add("/win32manifest:$win32Manifest")
$cscArgs.Add("/reference:System.dll")
$cscArgs.Add("/reference:System.Drawing.dll")
$cscArgs.Add("/reference:System.Windows.Forms.dll")
$cscArgs.Add("/resource:$manifestPath,payload_manifest.txt")
foreach ($r in $resArgs) { $cscArgs.Add($r) }
$cscArgs.Add($source)

Write-Host "Compiling standalone installer ($($manifestLines.Count) embedded payload files)..." -ForegroundColor Cyan
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Installer compilation failed with exit code $LASTEXITCODE"
}

Remove-Item $stageResDir -Recurse -Force -ErrorAction SilentlyContinue

$fi = Get-Item $outExe
$shaExe = (Get-FileHash -Path $outExe -Algorithm SHA256).Hash
Write-Host "Built standalone installer successfully!" -ForegroundColor Green
Write-Host "  Output : $outExe"
Write-Host "  Size   : $([math]::Round($fi.Length / 1MB, 2)) MB ($($fi.Length) bytes)"
Write-Host "  SHA-256: $shaExe"

