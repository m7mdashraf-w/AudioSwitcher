<#
  Builds AudioSwitcher.exe with the C# compiler that ships with Windows.
  No SDK, no NuGet, no internet: csc.exe is part of the .NET Framework that
  every Windows 10 and 11 machine already has.

  Usage:  powershell -ExecutionPolicy Bypass -File .\build.ps1
#>

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path $csc)) {
    throw 'csc.exe was not found. This needs the .NET Framework 4.x that ships with Windows.'
}

$source = Join-Path $root 'src\AudioSwitcher.cs'
$output = Join-Path $root 'AudioSwitcher.exe'

& $csc /nologo /target:winexe /optimize+ /platform:anycpu `
    "/out:$output" `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    $source

if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }

$info = Get-Item $output
'Built {0} ({1:N0} bytes)' -f $info.FullName, $info.Length
