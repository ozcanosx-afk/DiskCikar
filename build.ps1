# Builds bin\DiskCikar.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
# No Visual Studio or .NET SDK needed.
$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw ".NET Framework 4.x C# compiler not found: $csc" }

$src = Join-Path $PSScriptRoot 'src\DiskCikar.cs'
$bin = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
$out = Join-Path $bin 'DiskCikar.exe'

$refs = 'System.Windows.Forms.dll', 'System.Drawing.dll', 'System.Management.dll', 'System.ServiceProcess.dll',
        'Microsoft.CSharp.dll', 'System.Core.dll', 'System.Xml.dll', 'System.Xml.Linq.dll' | ForEach-Object { "/r:$_" }

& $csc /nologo /target:winexe /platform:x64 /codepage:65001 /optimize+ "/out:$out" @refs $src
if ($LASTEXITCODE -ne 0) { throw "Build failed (csc exit code $LASTEXITCODE)." }
Write-Host "Built $out" -ForegroundColor Green
