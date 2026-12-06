$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.x C# compiler not found' }
$destination = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
$executable = Join-Path $destination 'ArdorRgbControl.exe'
$sources = @('ArdorRgbControl.cs', 'Diagnostic.cs', 'DiagnosticCli.cs', 'LegacyContract.cs', 'MonitorCenterForm.cs', 'Program.cs', 'Theme.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$appIcon = Join-Path $PSScriptRoot 'zxc.ico'
& $compiler /win32icon:$appIcon /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:$executable $sources
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Output $executable


