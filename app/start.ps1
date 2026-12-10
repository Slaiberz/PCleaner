param([switch]$Admin, [int]$Port = 0, [string]$Token = "", [switch]$NoBrowser, [switch]$AutoClean)
# PCleaner – Startskript. Lädt den Motor (Engine.cs) und startet die App.

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$log = Join-Path (Split-Path -Parent $here) 'PCleaner-Fehler.log'

function Write-Log([string]$text) {
    try { "$(Get-Date)  $text" | Out-File $log -Append -Encoding utf8 } catch { }
}

function Import-Engine {
    $src = [IO.File]::ReadAllText((Join-Path $here 'Engine.cs'))
    Add-Type -TypeDefinition $src -Language CSharp
    # Bild-Werkzeuge sind optional: wenn sie nicht laden, fehlt nur "Ähnliche Bilder"
    try {
        $img = [IO.File]::ReadAllText((Join-Path $here 'ImageTools.cs'))
        Add-Type -TypeDefinition $img -ReferencedAssemblies 'System.Drawing' -Language CSharp
    }
    catch { Write-Log ("Bild-Werkzeuge nicht geladen: " + ($_ | Out-String)) }
}

# ------------------------------------------------------------ Automatik (läuft beim Windows-Start, nur wenn du sie eingeschaltet hast)
if ($AutoClean) {
    Start-Sleep -Seconds 90   # PC erst in Ruhe hochfahren lassen
    try { Import-Engine } catch { Write-Log ("Automatik: Motor nicht geladen: " + ($_ | Out-String)); exit 1 }
    $due = [PCleaner.Engine]::AutoDue()
    if ($due -eq 'clean') {
        try { [PCleaner.Engine]::AutoClean() } catch { Write-Log ("Automatik: " + ($_ | Out-String)) }
    }
    elseif ($due -eq 'remind') {
        Add-Type -AssemblyName System.Windows.Forms
        $answer = [System.Windows.Forms.MessageBox]::Show([PCleaner.Engine]::Msg('remind'), 'PCleaner', 'YesNo', 'Information')
        [PCleaner.Engine]::MarkAutoRun()
        if ($answer -eq 'Yes') {
            Start-Process powershell.exe -ArgumentList "-NoProfile -ExecutionPolicy Bypass -WindowStyle Minimized -File `"$($MyInvocation.MyCommand.Path)`""
            exit
        }
    }
    # Warnung, wenn eine Festplatte fast voll ist (nur wenn eingeschaltet)
    $warn = [PCleaner.Engine]::FullWarning()
    if ($warn) {
        Add-Type -AssemblyName System.Windows.Forms
        $text = [PCleaner.Engine]::Msg('warnHead') + "`n`n" + $warn + "`n" + [PCleaner.Engine]::Msg('warnAsk')
        $answer = [System.Windows.Forms.MessageBox]::Show($text, 'PCleaner', 'YesNo', 'Warning')
        if ($answer -eq 'Yes') {
            Start-Process powershell.exe -ArgumentList "-NoProfile -ExecutionPolicy Bypass -WindowStyle Minimized -File `"$($MyInvocation.MyCommand.Path)`""
        }
    }
    exit
}

try { $Host.UI.RawUI.WindowTitle = 'PCleaner (Fenster offen lassen)' } catch { }

function Get-FreePort {
    $l = New-Object System.Net.Sockets.TcpListener ([System.Net.IPAddress]::Loopback), 0
    $l.Start(); $p = $l.LocalEndpoint.Port; $l.Stop(); return $p
}

function Open-App([string]$url) {
    try { Start-Process 'msedge' -ArgumentList "--app=$url", '--window-size=1400,900' }
    catch { Start-Process $url }
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if ($Port -eq 0) { $Port = Get-FreePort }
if ($Token -eq '') { $Token = [guid]::NewGuid().ToString('N') }
$url = "http://localhost:$Port/"

# Mit Adminrechten: Motor als Admin starten, das Fenster aber normal öffnen
if ($Admin -and -not $isAdmin) {
    $argList = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Minimized -File `"$($MyInvocation.MyCommand.Path)`" -Port $Port -Token $Token -NoBrowser"
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList $argList }
    catch { Write-Host 'Start als Administrator wurde abgebrochen.'; Start-Sleep 3; exit }
    $ok = $false
    for ($i = 0; $i -lt 180; $i++) {
        try { $c = New-Object System.Net.Sockets.TcpClient; $c.Connect('127.0.0.1', $Port); $c.Close(); $ok = $true; break }
        catch { Start-Sleep -Milliseconds 500 }
    }
    if ($ok) { Open-App $url } else { Write-Host "Die App ist nicht gestartet. Details: $log"; Start-Sleep 15 }
    exit
}

Write-Host ''
Write-Host '  PCleaner startet ...' -ForegroundColor Cyan
Write-Host '  (Beim ersten Start kann das ein paar Sekunden dauern.)'
Write-Host ''

try { Import-Engine }
catch {
    $msg = $_ | Out-String
    Write-Log "Fehler beim Laden des Motors:`r`n$msg"
    Write-Host 'Fehler beim Starten der App:' -ForegroundColor Red
    Write-Host $msg
    Write-Host "Der Fehler steht auch in: $log"
    Read-Host 'Enter zum Schliessen'
    exit 1
}


try {
    [PCleaner.App]::Run($here, $Port, $Token, (-not $NoBrowser.IsPresent))
}
catch {
    $msg = $_ | Out-String
    Write-Log "Fehler:`r`n$msg"
    Write-Host 'Die App hat einen Fehler gemeldet:' -ForegroundColor Red
    Write-Host $msg
    Read-Host 'Enter zum Schliessen'
}
