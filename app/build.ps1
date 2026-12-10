# Baut PCleaner.exe aus dem Quelltext. Nutzt den C#-Compiler, der bei Windows schon dabei ist.
param([switch]$CI)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $here
$log  = Join-Path $root 'EXE-Bauen-Protokoll.txt'
$out  = Join-Path $root 'PCleaner.exe'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { "C#-Compiler nicht gefunden." | Out-File $log -Encoding utf8; Write-Host 'C#-Compiler nicht gefunden.' -ForegroundColor Red; if (-not $CI) { Read-Host 'Enter' }; exit 1 }

Write-Host ''
Write-Host '  PCleaner.exe wird gebaut ...' -ForegroundColor Cyan
Push-Location $here
try {
    $cargs = @('/nologo', '/target:winexe', '/optimize+', '/codepage:65001', "/out:$out",
        '/win32icon:assets\PCleaner.ico', '/resource:index.html,index.html',
        '/r:System.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
        'Program.cs', 'Engine.cs', 'ImageTools.cs')
    $result = & $csc @cargs 2>&1 | Out-String
    $code = $LASTEXITCODE
}
finally { Pop-Location }

"$(Get-Date)`r`nExitCode: $code`r`n$result" | Out-File $log -Encoding utf8
if ($code -eq 0 -and (Test-Path $out)) {
    Write-Host '  Fertig! PCleaner.exe liegt jetzt im PCleaner-Ordner.' -ForegroundColor Green
    if (-not $CI) { Start-Sleep 3 }
} else {
    Write-Host '  Das Bauen hat nicht geklappt. Details stehen in EXE-Bauen-Protokoll.txt' -ForegroundColor Red
    Write-Host $result
    if (-not $CI) { Read-Host 'Enter zum Schliessen' }
    exit 1
}
