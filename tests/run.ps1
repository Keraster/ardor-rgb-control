$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$output = Join-Path ([System.IO.Path]::GetTempPath()) ('ardor-diagnostic-tests-' + [guid]::NewGuid().ToString('N') + '.exe')
$sources = @('ArdorRgbControl.cs', 'Diagnostic.cs', 'DiagnosticCli.cs', 'LegacyContract.cs', 'MonitorCenterForm.cs', 'Program.cs', 'Theme.cs', 'tests\DiagnosticTests.cs') | ForEach-Object { Join-Path $root $_ }
try {
    & $compiler /nologo /target:exe /platform:x64 /codepage:65001 /main:ArdorRgbControl.DiagnosticTests /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:$output $sources
    if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
    & $output
    if ($LASTEXITCODE -ne 0) { throw 'Diagnostic tests failed' }
} finally {
    if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output }
}
