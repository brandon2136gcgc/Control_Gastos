# Compila ControlGastos.exe con el compilador de .NET Framework (solo C# 5).
# Crea también Instalador-ControlGastos-VN.exe, que lleva dentro la app y ningún dato.
# Uso:  powershell -ExecutionPolicy Bypass -File Compilar.ps1 [-Salida carpeta]
param([string]$Salida = $PSScriptRoot)

$ErrorActionPreference = 'Stop'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$src = (Join-Path $PSScriptRoot 'ControlGastos.cs'), (Join-Path $PSScriptRoot 'Sync.cs')
$ico = Join-Path $PSScriptRoot 'ControlGastos.ico'
$exe = Join-Path $Salida 'ControlGastos.exe'
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll', '/r:System.Security.dll'

if (-not (Test-Path $ico)) {
    # El icono lo dibuja la propia app: se compila una vez sin icono para generarlo.
    $tmp = Join-Path $env:TEMP 'ControlGastos-icono.exe'
    & $csc /nologo /codepage:65001 /target:winexe /optimize+ $refs "/out:$tmp" $src
    if ($LASTEXITCODE -ne 0) { throw 'Error de compilación.' }
    Start-Process -FilePath $tmp -ArgumentList '/icono', "`"$ico`"" -Wait
    Remove-Item $tmp -Force
}

& $csc /nologo /codepage:65001 /target:winexe /optimize+ $refs "/win32icon:$ico" "/out:$exe" $src
if ($LASTEXITCODE -ne 0) { throw 'Error de compilación.' }
"Compilado: $exe"

# ---- Instalador
$n = ([Version](Get-Item $exe).VersionInfo.FileVersion).Major
$inst = Join-Path $Salida "Instalador-ControlGastos-V$n.exe"
$verCs = Join-Path $env:TEMP "ControlGastos-ver-$PID.cs"
[IO.File]::WriteAllText($verCs, "[assembly: System.Reflection.AssemblyFileVersion(`"$n.0`")]`nnamespace ControlGastosInstalador { static class Ver { public const string V = `"$n`"; } }")
& $csc /nologo /codepage:65001 /target:winexe /optimize+ $refs "/win32icon:$ico" "/resource:$exe,ControlGastos.exe" "/out:$inst" (Join-Path $PSScriptRoot 'Instalador.cs') $verCs
$ok = $LASTEXITCODE -eq 0
Remove-Item $verCs -Force
if (-not $ok) { throw 'Error al compilar el instalador.' }
"Instalador: $inst"
