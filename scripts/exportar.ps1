<#
.SYNOPSIS
  Exporta RadioEmblema desde Windows con Godot 4.8 .NET.
.DESCRIPTION
  Destinos: apk (por defecto), aab, windows, linux, todo.
  Requisitos: .NET SDK 10, plantillas de exportación 4.8 .NET y, para Android, el SDK y el JDK configurados en el
  editor (ver docs\GUIA_EXPORTACION.md). Para el AAB defina GODOT_ANDROID_KEYSTORE_RELEASE_PATH/_USER/_PASSWORD.
.EXAMPLE
  $env:GODOT = "C:\Godot\Godot_v4.8-stable_mono_win64.exe"; .\scripts\exportar.ps1 windows apk
#>
param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Destinos)
$ErrorActionPreference = 'Stop'

$Raiz = Split-Path -Parent $PSScriptRoot
$Godot = if ($env:GODOT) { $env:GODOT } else { 'godot' }
if (-not (Get-Command $Godot -ErrorAction SilentlyContinue)) { throw "No se encuentra Godot. Defina `$env:GODOT con la ruta de Godot 4.8 .NET (la versión *_console.exe muestra mejor los mensajes)." }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'No se encuentra el .NET SDK 10 (orden «dotnet»).' }
if (-not $Destinos -or $Destinos.Count -eq 0) { $Destinos = @('apk') }
if ($Destinos[0] -eq 'todo') { $Destinos = @('apk', 'windows', 'linux') }

$Presets = Join-Path $Raiz 'export_presets.cfg'
function Set-FormatoAndroid([int]$formato) {
  (Get-Content $Presets -Raw) -replace 'gradle_build/export_format=\d', "gradle_build/export_format=$formato" | Set-Content $Presets -NoNewline
}
function Exportar([string]$preset, [string]$modo, [string]$ruta, [string[]]$extra = @()) {
  New-Item -ItemType Directory -Force -Path (Split-Path -Parent (Join-Path $Raiz $ruta)) | Out-Null
  Write-Host "» Exportando $preset → $ruta"
  & $Godot --headless --path $Raiz @extra $modo $preset $ruta
  if (-not (Test-Path (Join-Path $Raiz $ruta))) { throw "La exportación de $preset no generó $ruta. Revise los mensajes anteriores." }
}

Push-Location $Raiz
try {
  Write-Host '» Compilando C#…'
  # La configuración Debug es la que carga el editor: sin ella no arranca el complemento de exportación
  # y el APK saldría sin el servicio de reproducción ni el puente USB.
  dotnet build RadioEmblema.sln -c Debug -v quiet -nologo
  dotnet build RadioEmblema.sln -c ExportRelease -v quiet -nologo
  if ($LASTEXITCODE -ne 0) { throw 'La compilación de C# falló.' }
  Write-Host '» Importando recursos…'
  & $Godot --headless --editor --quit | Out-Null

  foreach ($destino in $Destinos) {
    switch ($destino) {
      'apk'     { Set-FormatoAndroid 0; Exportar 'Android' '--export-debug' 'build/android/RadioEmblema-debug.apk' @('--install-android-build-template') }
      'aab'     {
        if (-not $env:GODOT_ANDROID_KEYSTORE_RELEASE_PATH) { throw 'Defina GODOT_ANDROID_KEYSTORE_RELEASE_PATH, _USER y _PASSWORD.' }
        Set-FormatoAndroid 1; try { Exportar 'Android' '--export-release' 'build/android/RadioEmblema.aab' } finally { Set-FormatoAndroid 0 }
      }
      'windows' { Exportar 'Windows' '--export-release' 'build/windows/RadioEmblema.exe' }
      'linux'   { Exportar 'Linux' '--export-release' 'build/linux/RadioEmblema.x86_64' }
      default   { throw "Destino desconocido: $destino (use apk, aab, windows, linux o todo)." }
    }
  }
  Write-Host "Listo. Resultados en $Raiz\build\"
}
finally { Pop-Location }
