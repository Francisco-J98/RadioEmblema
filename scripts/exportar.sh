#!/usr/bin/env bash
# Exporta RadioEmblema desde Linux (o macOS) con Godot 4.8 .NET.
#
# Uso:   GODOT=/ruta/Godot_v4.8-stable_mono_linux.x86_64 ./scripts/exportar.sh [destino...]
# Destinos: apk (por defecto), aab, windows, linux, todo
#
# Requisitos: .NET SDK 10, plantillas de exportación 4.8 .NET y, para Android, el SDK y el JDK configurados en el
# editor (ver docs/GUIA_EXPORTACION.md). Para el AAB defina GODOT_ANDROID_KEYSTORE_RELEASE_PATH/_USER/_PASSWORD.
set -euo pipefail

RAIZ="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
GODOT="${GODOT:-godot}"
command -v "$GODOT" >/dev/null 2>&1 || [ -x "$GODOT" ] || { echo "No se encuentra Godot. Defina GODOT con la ruta del ejecutable de Godot 4.8 .NET." >&2; exit 1; }
command -v dotnet >/dev/null 2>&1 || { echo "No se encuentra el .NET SDK 10 (orden «dotnet»)." >&2; exit 1; }

DESTINOS=("$@")
[ ${#DESTINOS[@]} -eq 0 ] && DESTINOS=(apk)
[ "${DESTINOS[0]}" = "todo" ] && DESTINOS=(apk windows linux)

cd "$RAIZ"
echo "» Compilando C#…"
# La configuración Debug es la que carga el editor: sin ella no arranca el complemento de exportación de
# addons/radioemblema y el APK saldría sin el servicio de reproducción ni el puente USB.
dotnet build RadioEmblema.sln -c Debug -v quiet -nologo
dotnet build RadioEmblema.sln -c ExportRelease -v quiet -nologo
echo "» Importando recursos…"
"$GODOT" --headless --editor --quit >/dev/null 2>&1 || true

exportar() { # preset, modo, ruta
  mkdir -p "$(dirname "$3")"
  echo "» Exportando $1 → $3"
  "$GODOT" --headless --path "$RAIZ" "$2" "$1" "$3"
  [ -f "$3" ] || { echo "La exportación de $1 no generó $3. Revise el registro anterior." >&2; exit 1; }
}

for destino in "${DESTINOS[@]}"; do
  case "$destino" in
    apk)
      sed -i.bak 's#^gradle_build/export_format=1#gradle_build/export_format=0#' export_presets.cfg && rm -f export_presets.cfg.bak
      mkdir -p build/android
      echo "» Exportando Android (APK de depuración)"
      "$GODOT" --headless --path "$RAIZ" --install-android-build-template --export-debug "Android" build/android/RadioEmblema-debug.apk
      [ -f build/android/RadioEmblema-debug.apk ] || { echo "No se generó el APK." >&2; exit 1; } ;;
    aab)
      [ -n "${GODOT_ANDROID_KEYSTORE_RELEASE_PATH:-}" ] || { echo "Defina GODOT_ANDROID_KEYSTORE_RELEASE_PATH, _USER y _PASSWORD." >&2; exit 1; }
      sed -i.bak 's#^gradle_build/export_format=0#gradle_build/export_format=1#' export_presets.cfg && rm -f export_presets.cfg.bak
      exportar "Android" --export-release build/android/RadioEmblema.aab
      sed -i.bak 's#^gradle_build/export_format=1#gradle_build/export_format=0#' export_presets.cfg && rm -f export_presets.cfg.bak ;;
    windows) exportar "Windows" --export-release build/windows/RadioEmblema.exe ;;
    linux)   exportar "Linux" --export-release build/linux/RadioEmblema.x86_64 ;;
    *) echo "Destino desconocido: $destino (use apk, aab, windows, linux o todo)." >&2; exit 2 ;;
  esac
done
echo "Listo. Resultados en $RAIZ/build/"
