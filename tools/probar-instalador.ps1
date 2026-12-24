# Prueba el instalador de verdad: instala, revisa lo que deja en Windows, abre la app y lo quita todo. Al acabar no queda
# TeXSync en este usuario, aunque ya estuviera instalado: hay que volver a instalarlo. Los documentos no se tocan.
param([Parameter(Mandatory)] [string] $Installer)
$ErrorActionPreference = 'Stop'
$Installer = (Resolve-Path $Installer).Path
$folder = Join-Path $env:LOCALAPPDATA 'Programs/TeXSync'
$classes = 'HKCU:\Software\Classes'
$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TeXSync'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'TeXSync.lnk'

function Check([string] $what, [bool] $ok) {
    if (!$ok) { throw "FALLA: $what" }
    "bien   $what"
}

function Run([string] $program, [string[]] $arguments, [string] $from = $env:TEMP) {
    $process = Start-Process $program $arguments -WorkingDirectory $from -PassThru
    if (!$process.WaitForExit(120000)) { throw "$program no terminó." }
    $process.ExitCode
}

# Abre un programa y espera a que enseñe su ventana.
function Open([string] $program, [string[]] $arguments, [string] $what) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $process = if ($arguments) { Start-Process $program $arguments -PassThru } else { Start-Process $program -PassThru }
    while ($clock.Elapsed.TotalSeconds -lt 40 -and !$process.HasExited -and $process.MainWindowHandle -eq 0) { Start-Sleep -Milliseconds 50; $process.Refresh() }
    Check "$what abre su ventana ($($clock.ElapsedMilliseconds) ms)" (!$process.HasExited -and $process.MainWindowHandle -ne 0)
    Start-Sleep 5
    $process.Refresh()
    Check "$what sigue abierto, con $([int]($process.WorkingSet64 / 1MB)) MB de memoria" (!$process.HasExited)
    $process
}

$window = Open $Installer @() 'El instalador'
Stop-Process $window
$window.WaitForExit()

# La segunda vez, desde la propia carpeta de TeXSync: así lo abren la 0.1.0-preliminar.4 y las anteriores al actualizarse.
Check 'Instala' ((Run $Installer '--silencioso') -eq 0)
Check 'Vuelve a instalar encima, desde su carpeta' ((Run $Installer '--silencioso' $folder) -eq 0)
$program = Join-Path $folder 'TeXSync.exe'
Check 'La app está en su carpeta' (Test-Path $program)
Check 'No quedan carpetas a medias' (!(Test-Path "$folder.nuevo") -and !(Test-Path "$folder.anterior"))
$type = (Get-ItemProperty "$classes\.tsync").'(default)'
Check '.tsync es de TeXSync' ($type -eq 'TeXSync.Proyecto')
$command = (Get-ItemProperty "$classes\$type\shell\open\command").'(default)'
Check "Se abre con doble clic: $command" ($command -like "*$program*")
$icon = ((Get-ItemProperty "$classes\$type\DefaultIcon").'(default)' -split ',')[0].Trim('"')
Check "Su icono existe: $icon" (Test-Path $icon)
Check '.tex lo ofrece en «Abrir con»' ((Get-Item "$classes\.tex\OpenWithProgids").Property -contains 'TeXSync.Documento')
$target = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut).TargetPath
Check "Está en el menú Inicio y apunta a $target" ($target -eq $program)
$remove = (Get-ItemProperty $entry).UninstallString
Check "Sale en Aplicaciones instaladas: $((Get-ItemProperty $entry).DisplayVersion)" ($remove -like '*--desinstalar*')

$tex = Join-Path $env:TEMP 'prueba.tex'
Set-Content $tex "\documentclass{article}`n\begin{document}`nHola`n\end{document}"
$app = Open $program @("`"$tex`"") 'TeXSync'
Check 'Abierto no se deja quitar' ((Run $program @('--desinstalar', '--silencioso')) -eq 1)
Stop-Process $app
$app.WaitForExit()

Check 'Se quita' ((Run $program @('--desinstalar', '--silencioso')) -eq 0)
foreach ($second in 1..20) { if (Test-Path $folder) { Start-Sleep 1 } }
Check 'No queda su carpeta' (!(Test-Path $folder))
Check 'Ni su acceso directo' (!(Test-Path $shortcut))
Check 'Ni su entrada en Aplicaciones instaladas' (!(Test-Path $entry))
Check 'Ni sus tipos de archivo' (!(Test-Path "$classes\TeXSync.Proyecto") -and !(Test-Path "$classes\TeXSync.Documento"))
