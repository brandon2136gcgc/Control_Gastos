# Publica en GitHub la versión que indica AssemblyFileVersion en ControlGastos.cs ("2.0" = V2).
# Antes de ejecutarlo: subir ese número y describir los cambios en README.md bajo "### V2".
param(
    [Parameter(Mandatory = $true)][string]$Nota,
    [string]$Coautor = ''
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$git = (Get-Command git -ErrorAction SilentlyContinue).Source
if (-not $git) { $git = 'C:\Program Files\Git\cmd\git.exe' }
function Invoke-Git { & $git @args; if ($LASTEXITCODE -ne 0) { throw "Falló: git $($args -join ' ')" } }

$cs = [IO.File]::ReadAllText("$PSScriptRoot\ControlGastos.cs")
if ($cs -notmatch 'AssemblyFileVersion\("(\d+)\.0"\)') { throw 'AssemblyFileVersion debe tener la forma "N.0".' }
$v = "V$($Matches[1])"
if ([IO.File]::ReadAllText("$PSScriptRoot\README.md") -notmatch "(?m)^### $v\s*$") { throw "Falta la sección '### $v' en README.md." }
if (Invoke-Git ls-remote --tags origin "refs/tags/$v") { throw "$v ya está publicada; sube el número de versión." }

# Se compila aparte: si la app está abierta, ControlGastos.exe está bloqueado.
$build = Join-Path $env:TEMP "ControlGastos-build-$PID"
New-Item -ItemType Directory -Force $build, "$PSScriptRoot\versiones" | Out-Null
& "$PSScriptRoot\Compilar.ps1" -Salida $build
Copy-Item "$build\ControlGastos.exe" "$PSScriptRoot\versiones\ControlGastos-$v.exe" -Force
# version.txt es lo que consultan las apps instaladas para actualizarse solas.
$sha = (Get-FileHash "$PSScriptRoot\versiones\ControlGastos-$v.exe" -Algorithm SHA256).Hash
[IO.File]::WriteAllText("$PSScriptRoot\version.txt", "version=$($v.Substring(1))`nfile=versiones/ControlGastos-$v.exe`nsha256=$sha`n", (New-Object Text.UTF8Encoding($false)))
try { Copy-Item "$build\ControlGastos.exe" "$PSScriptRoot\ControlGastos.exe" -Force }
catch { "AVISO: la app está abierta; ControlGastos.exe local se actualizará solo." }
Remove-Item $build -Recurse -Force

$msg = "${v}: $Nota"
if ($Coautor) { $msg += "`n`nCo-Authored-By: $Coautor" }
$tmp = [IO.Path]::GetTempFileName()
[IO.File]::WriteAllText($tmp, $msg, (New-Object Text.UTF8Encoding($false)))
Invoke-Git add -A
Invoke-Git status --short
Invoke-Git commit -q -F $tmp
Remove-Item $tmp
Invoke-Git tag $v
Invoke-Git push -q --atomic origin main "refs/tags/$v"

# comprobar que de verdad llegó
$local = Invoke-Git rev-parse HEAD
$remoto = Invoke-Git ls-remote origin refs/heads/main "refs/tags/$v"
if (@($remoto | Where-Object { $_ -like "$local*" }).Count -ne 2) { throw 'El push no quedó completo en GitHub.' }
"$v publicada y verificada en GitHub ($($local.Substring(0, 7)))"
