# Prueba el instalador de verdad: instala, revisa lo que deja en Windows, abre la app y lo quita todo. Los documentos no se tocan.
# -Anterior es el instalador de la versión que ya está publicada: prueba también a actualizar desde ella y al acabar la deja puesta. Sin
# él no se prueba nada, porque este usuario se quedaría sin TeXSync.
# Quitar TeXSync borra su LaTeX pequeño con sus paquetes: se aparta antes de empezar. También se respaldan los ajustes, y la app de la prueba
# usa otra carpeta. Al final todo vuelve a su sitio, aunque la prueba falle o se corte: si se cierra la ventana lo hace otro proceso que
# espera escondido, y si se apaga el equipo, `-Devolver` o la prueba siguiente.
param([string] $Installer, [string] $Anterior, [switch] $Devolver, [int] $Espera)
$ErrorActionPreference = 'Stop'
if (!$Devolver) {
    if (!$Installer) { throw 'Falta el instalador que se prueba.' }
    if (!$Anterior) { throw 'Falta -Anterior, el instalador de la versión publicada: sin él, al acabar no quedaría TeXSync en este usuario.' }
    $Installer = (Resolve-Path $Installer).Path
    $Anterior = (Resolve-Path $Anterior).Path
    if ($Installer -eq $Anterior) { throw '-Anterior es el mismo instalador que se prueba. Tiene que ser el de la versión publicada.' }
}

$package = Join-Path (Split-Path $PSScriptRoot) 'artifacts/instalador/app'
$latex = Join-Path $env:LOCALAPPDATA 'TeXSync/latex/TinyTeX'
$aside = "$latex.apartado"
$settings = Join-Path $env:APPDATA 'TeXSync'
$backup = "$settings.respaldo" # Mientras existe, hay una prueba en marcha o cortada.
$data = Join-Path $env:TEMP 'texsync-prueba' # Lo que guarda la app de la prueba.
$tex = Join-Path $env:TEMP 'texsync-prueba.tex'
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'TeXSync.lnk'
$folder = Join-Path $env:LOCALAPPDATA 'Programs/TeXSync'
$classes = 'HKCU:\Software\Classes'
$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TeXSync'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'TeXSync.lnk'

function Check([string] $what, [bool] $ok) {
    if (!$ok) { throw "FALLA: $what" }
    Write-Host "bien   $what" # No sale por la tubería: se mezclaría con lo que devuelve quien la llama.
}

function Run([string] $program, [string[]] $arguments, [string] $from = $env:TEMP) {
    $process = Start-Process $program $arguments -WorkingDirectory $from -PassThru
    $null = $process.Handle # Si no se pide antes de que acabe, no se sabe con qué código terminó.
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

# Solo una prueba a la vez. Windows suelta el archivo aunque el proceso se corte; `$null` si lo tiene otra.
function Lock {
    try { [IO.File]::Open((Join-Path $env:TEMP 'texsync-prueba.candado'), 'OpenOrCreate', 'ReadWrite', 'None') } catch [IO.IOException] { $null }
}

# Deja el equipo como estaba. Cada cosa por su lado: que falle una no impide las demás.
function Restore {
    $steps = [ordered]@{
        'Vuelve el LaTeX de TeXSync' = {
            if (Test-Path $aside) {
                if (Test-Path $latex) { Remove-Item $latex -Recurse -Force } # Lo bajó la app de la prueba: el de antes está apartado.
                Rename-Item $aside $latex
            }
        }
        'Vuelven los ajustes' = {
            if (Test-Path "$backup/ajustes") {
                if (Test-Path "$settings.prueba") { Remove-Item "$settings.prueba" -Recurse -Force }
                if (Test-Path $settings) { Rename-Item $settings "$settings.prueba" }
                Move-Item "$backup/ajustes" $settings
                if (Test-Path "$settings.prueba") { Remove-Item "$settings.prueba" -Recurse -Force }
            }
        }
        'Queda puesta la versión anterior' = {
            if ($Anterior) {
                $code = Run $Anterior '--silencioso'
                if ($code -ne 0) { throw "terminó con $code. Ábrelo con doble clic: $Anterior" }
                if ((Test-Path "$backup/escritorio") -and (Test-Path $shortcut)) { Copy-Item $shortcut $desktop }
            }
        }
        'No quedan restos de la prueba' = {
            foreach ($rest in $data, $tex) { if (Test-Path $rest) { Remove-Item $rest -Recurse -Force } }
            if (!(Test-Path $aside) -and !(Test-Path "$backup/ajustes") -and (Test-Path $backup)) { Remove-Item $backup -Recurse -Force }
        }
    }
    foreach ($step in $steps.GetEnumerator()) {
        try { & $step.Value; Write-Host "bien   $($step.Key)" } catch { Write-Host "FALLA: $($step.Key): $_" }
    }
}

# Lo que dejó una prueba anterior si se apagó el equipo. Desde entonces se pudo usar TeXSync: lo que haya ahora no se pisa.
function Recover {
    if (Test-Path $aside) {
        if (Test-Path $latex) { throw "Hay un LaTeX apartado de otra prueba en $aside, y otro en su sitio. Mira cuál de los dos vale antes de seguir." }
        Rename-Item $aside $latex
        Write-Host 'Se devolvió el LaTeX que apartó una prueba cortada.'
    }

    if (Test-Path "$backup/ajustes") {
        if (Test-Path $settings) {
            $kept = "$settings.respaldo-$(Get-Date -Format yyyyMMdd-HHmmss)"
            Move-Item "$backup/ajustes" $kept
            Write-Host "Hay ajustes más nuevos que los que respaldó una prueba cortada. Los de entonces quedan en $kept"
        }
        else {
            Move-Item "$backup/ajustes" $settings
            Write-Host 'Se devolvieron los ajustes que respaldó una prueba cortada.'
        }
    }

    if (Test-Path $backup) { Remove-Item $backup -Recurse -Force }
}

if ($Devolver) {
    if ($Espera) {
        # El que espera escondido. Si la prueba acaba bien, no queda nada que devolver.
        Wait-Process -Id $Espera -ErrorAction Ignore
        $lock = Lock
        if (!$lock -or !(Test-Path $backup)) { return } # Sin candado, otra prueba ha empezado ya y lo devolvió ella.

        # Lo que la prueba dejó en marcha: la app con el documento de prueba se cierra, y a quitar TeXSync se le deja acabar.
        Get-Process TeXSync -ErrorAction Ignore | Where-Object CommandLine -Like '*texsync-prueba.tex*' | Stop-Process -Force
        Get-Process TeXSync -ErrorAction Ignore | Where-Object CommandLine -Like '*--desinstalar*' | Wait-Process -Timeout 120 -ErrorAction Ignore
        Start-Sleep 3
        Restore
        return
    }

    $lock = Lock
    if (!$lock) { throw 'Hay otra prueba en marcha. Espera a que acabe.' }
    Recover
    return
}

if (Get-Process TeXSync -ErrorAction Ignore) { throw 'TeXSync está abierto. Guarda lo pendiente y ciérralo antes de probar.' }
$lock = Lock
if (!$lock) { throw 'Hay otra prueba en marcha, o se está devolviendo lo de una cortada. Espera a que acabe.' }

Recover
$null = New-Item $backup -ItemType Directory
if (Test-Path $desktop) { $null = New-Item "$backup/escritorio" }
if (Test-Path $settings) {
    Copy-Item $settings "$backup/a-medias" -Recurse
    Rename-Item "$backup/a-medias" 'ajustes' # Con su nombre solo si está entero.
}

$env:TEXSYNC_DATOS = $data

try {
    $guard = Start-Process (Get-Command pwsh).Source @('-NoProfile', '-File', "`"$PSCommandPath`"", '-Devolver', '-Espera', $PID, '-Anterior', "`"$Anterior`"") -WorkingDirectory $env:TEMP -PassThru -WindowStyle Hidden
    Start-Sleep 2
    Check 'Otro proceso espera para devolverlo todo si esto se corta' (!$guard.HasExited)
    if (Test-Path $latex) { Rename-Item $latex $aside }

    $window = Open $Installer @() 'El instalador'
    Stop-Process $window
    $window.WaitForExit()

    Check 'Instala la versión anterior' ((Run $Anterior '--silencioso') -eq 0)

    # La segunda vez, desde la propia carpeta de TeXSync: así lo abren la 0.1.0-preliminar.4 y las anteriores al actualizarse.
    Check 'Instala' ((Run $Installer '--silencioso') -eq 0)
    Check 'Vuelve a instalar encima, desde su carpeta' ((Run $Installer '--silencioso' $folder) -eq 0)
    $program = Join-Path $folder 'TeXSync.exe'
    Check 'La app está en su carpeta' (Test-Path $program)
    Check 'No quedan carpetas a medias' (!(Test-Path "$folder.nuevo") -and !(Test-Path "$folder.anterior"))
    if (Test-Path $package) {
        # Lo instalado es justo lo que trae el paquete: ni falta nada ni quedan restos de la versión anterior.
        $names = { param($from) Get-ChildItem $from -Recurse -File | ForEach-Object { [IO.Path]::GetRelativePath($from, $_.FullName) } | Where-Object { $_ -ne 'texsync-instalado.txt' } | Sort-Object }
        $extra = Compare-Object @(& $names $package) @(& $names $folder)
        Check "Están los archivos del paquete y ninguno más $($extra.InputObject -join ', ')" (!$extra)
    }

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

    Set-Content $tex "\documentclass{article}`n\begin{document}`nHola`n\end{document}"
    $app = Open $program @("`"$tex`"") 'TeXSync'
    Check 'Guarda lo suyo en la carpeta de la prueba' (Test-Path "$data/recientes.txt")
    Check 'Abierto no se deja quitar' ((Run $program @('--desinstalar', '--silencioso')) -eq 1)
    Stop-Process $app
    $app.WaitForExit()

    Check 'Se quita' ((Run $program @('--desinstalar', '--silencioso')) -eq 0)
    foreach ($second in 1..20) { if (Test-Path $folder) { Start-Sleep 1 } }
    Check 'No queda su carpeta' (!(Test-Path $folder))
    Check 'Ni su acceso directo' (!(Test-Path $shortcut))
    Check 'Ni su entrada en Aplicaciones instaladas' (!(Test-Path $entry))
    Check 'Ni sus tipos de archivo' (!(Test-Path "$classes\TeXSync.Proyecto") -and !(Test-Path "$classes\TeXSync.Documento"))
}
finally {
    Restore
}
