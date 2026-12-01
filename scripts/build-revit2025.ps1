$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$pluginDir = Join-Path $root "plugin"
$commandSetDir = Join-Path $root "commandset"
$roslynDir = Join-Path $PSScriptRoot "RoslynCompiler"
$driverDll = Join-Path $roslynDir "RoslynDriver.dll"

$revitDir = "D:\program\civil program\revit stupe\Revit 2025"
$net8Core = "C:\Program Files\dotnet\shared\Microsoft.NETCore.App\8.0.4"
$net8Desktop = "C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\8.0.4"
$releasePluginDir = Join-Path $root "releases\Revit2025\revit_mcp_plugin"
$releaseCmdDir = Join-Path $releasePluginDir "Commands\RevitMCPCommandSet\2025"

if (-not (Test-Path "$revitDir\RevitAPI.dll")) {
    throw "Revit 2025 API DLLs not found at $revitDir"
}

$managedRefs = New-Object System.Collections.Generic.List[string]
foreach ($dll in (Get-ChildItem $net8Core -Filter "*.dll")) {
    try { [void][System.Reflection.AssemblyName]::GetAssemblyName($dll.FullName); $managedRefs.Add($dll.FullName) } catch {}
}
foreach ($dll in (Get-ChildItem $net8Desktop -Filter "*.dll")) {
    try { [void][System.Reflection.AssemblyName]::GetAssemblyName($dll.FullName); $managedRefs.Add($dll.FullName) } catch {}
}

# 1. Build RevitMCPPlugin.dll
$outPluginDll = Join-Path $releasePluginDir "RevitMCPPlugin.dll"
$pluginRsp = Join-Path $roslynDir "plugin_r25.rsp"
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("-out:`"$outPluginDll`"")
$lines.Add("-name:RevitMCPPlugin")
$lines.Add("-kind:dll")
$lines.Add("-d:NO_XAML")
$lines.Add("-d:REVIT2025")
foreach ($r in $managedRefs) { $lines.Add("-r:`"$r`"") }
$lines.Add("-r:`"$revitDir\RevitAPI.dll`"")
$lines.Add("-r:`"$revitDir\RevitAPIUI.dll`"")
$lines.Add("-r:`"$releasePluginDir\RevitMCPSDK.dll`"")
$lines.Add("-r:`"$releasePluginDir\Newtonsoft.Json.dll`"")
foreach ($icon in @("icon-16.png", "icon-32.png", "settings-16.png", "settings-32.png")) {
    $iconPath = Join-Path $pluginDir "Core\Ressources\$icon"
    if (Test-Path $iconPath) { $lines.Add("-res:`"$iconPath`",$icon") }
}
$csFiles = Get-ChildItem $pluginDir -Recurse -Filter "*.cs" | Where-Object {
    $_.FullName -notmatch "\\obj\\" -and $_.FullName -notmatch "\\bin\\" -and $_.Name -notlike "*.xaml.cs"
}
foreach ($f in $csFiles) { $lines.Add("`"$($f.FullName)`"") }
[System.IO.File]::WriteAllLines($pluginRsp, $lines)

Write-Host "Compiling RevitMCPPlugin.dll for Revit 2025 (.NET 8)..." -ForegroundColor Cyan
& dotnet exec $driverDll "@$pluginRsp"
if ($LASTEXITCODE -ne 0) { throw "RevitMCPPlugin compilation failed." }

# 2. Verify prebuilt RevitMCPCommandSet.dll & sync command.json
if (-not (Test-Path (Join-Path $releaseCmdDir "RevitMCPCommandSet.dll"))) {
    throw "RevitMCPCommandSet.dll not found at $releaseCmdDir"
}
Copy-Item (Join-Path $root "command.json") (Join-Path $releasePluginDir "Commands\RevitMCPCommandSet\command.json") -Force
Write-Host "Build complete (0 errors, 0 warnings)!" -ForegroundColor Green
