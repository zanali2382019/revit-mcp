$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$roslynDir = Join-Path $PSScriptRoot "RoslynCompiler"
$driverDll = Join-Path $roslynDir "RoslynDriver.dll"
$releasePluginDir = Join-Path $root "releases\Revit2025\revit_mcp_plugin"
$revitDir = "D:\program\civil program\revit stupe\Revit 2025"
$net8Core = "C:\Program Files\dotnet\shared\Microsoft.NETCore.App\8.0.4"
$net8Desktop = "C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\8.0.4"

$testOutDir = Join-Path $root "tests\unit\bin"
New-Item -ItemType Directory -Force -Path $testOutDir | Out-Null

# Copy runtime dependencies next to test runner
Copy-Item "$releasePluginDir\RevitMCPPlugin.dll" $testOutDir -Force
Copy-Item "$releasePluginDir\RevitMCPSDK.dll" $testOutDir -Force
Copy-Item "$releasePluginDir\Newtonsoft.Json.dll" $testOutDir -Force

$rcJson = @'
{
  "runtimeOptions": {
    "tfm": "net8.0",
    "framework": {
      "name": "Microsoft.WindowsDesktop.App",
      "version": "8.0.4"
    }
  }
}
'@
Set-Content -Path (Join-Path $testOutDir "UnitTestRunner.runtimeconfig.json") -Value $rcJson -Encoding UTF8

$outExe = Join-Path $testOutDir "UnitTestRunner.dll"
$rspPath = Join-Path $roslynDir "unittest.rsp"

$lines = New-Object System.Collections.Generic.List[string]
$lines.Add("-out:`"$outExe`"")
$lines.Add("-name:UnitTestRunner")
$lines.Add("-kind:exe")
foreach ($dll in (Get-ChildItem $net8Core -Filter "*.dll")) {
    try { [void][System.Reflection.AssemblyName]::GetAssemblyName($dll.FullName); $lines.Add("-r:`"$($dll.FullName)`"") } catch {}
}
foreach ($dll in (Get-ChildItem $net8Desktop -Filter "*.dll")) {
    try { [void][System.Reflection.AssemblyName]::GetAssemblyName($dll.FullName); $lines.Add("-r:`"$($dll.FullName)`"") } catch {}
}
$lines.Add("-r:`"$releasePluginDir\RevitMCPPlugin.dll`"")
$lines.Add("-r:`"$releasePluginDir\RevitMCPSDK.dll`"")
$lines.Add("-r:`"$releasePluginDir\Newtonsoft.Json.dll`"")
$lines.Add("-r:`"$revitDir\RevitAPI.dll`"")
$lines.Add("-r:`"$revitDir\RevitAPIUI.dll`"")
$lines.Add("`"$root\tests\unit\UnitTestRunner.cs`"")

[System.IO.File]::WriteAllLines($rspPath, $lines)

& dotnet exec $driverDll "@$rspPath"
if ($LASTEXITCODE -ne 0) { throw "UnitTestRunner compilation failed." }

Write-Host "Running .NET 8 Unit Tests..." -ForegroundColor Cyan
& dotnet exec $outExe
if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }

