# Compila ControlGastos.exe con el compilador de .NET Framework (solo C# 5).
# Uso:  powershell -ExecutionPolicy Bypass -File Compilar.ps1 [-Salida carpeta]
param([string]$Salida = $PSScriptRoot)

$ErrorActionPreference = 'Stop'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$src = Join-Path $PSScriptRoot 'ControlGastos.cs'
$ico = Join-Path $PSScriptRoot 'ControlGastos.ico'
$exe = Join-Path $Salida 'ControlGastos.exe'
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll'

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
