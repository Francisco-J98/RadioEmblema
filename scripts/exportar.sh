#!/usr/bin/env bash
# Exporta RadioEmblema desde Linux (o macOS) con Godot 4.8 .NET.
#
# Uso:   GODOT=/ruta/Godot_v4.8-stable_mono_linux.x86_64 ./scripts/exportar.sh [destino...]
# Destinos: apk (por defecto), apk-pruebas, aab, windows, linux, todo
#
# Requisitos: .NET SDK 10, plantillas de exportación 4.8 .NET y, para Android, el SDK y el JDK configurados en el
# editor (ver docs/GUIA_EXPORTACION.md). El APK y el AAB se firman con la clave de publicación: defina
# GODOT_ANDROID_KEYSTORE_RELEASE_PATH/_USER/_PASSWORD. «apk-pruebas» usa la clave de depuración y no se debe repartir.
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

exigir_clave() {
  [ -n "${GODOT_ANDROID_KEYSTORE_RELEASE_PATH:-}" ] && [ -n "${GODOT_ANDROID_KEYSTORE_RELEASE_USER:-}" ] && [ -n "${GODOT_ANDROID_KEYSTORE_RELEASE_PASSWORD:-}" ] \
    || { echo "Defina GODOT_ANDROID_KEYSTORE_RELEASE_PATH, _USER y _PASSWORD (docs/GUIA_EXPORTACION.md, apartado 2.2)." >&2; exit 1; }
}

formato_android() { # 0 = APK, 1 = AAB
  sed -i.bak "s#^gradle_build/export_format=.*#gradle_build/export_format=$1#" export_presets.cfg && rm -f export_presets.cfg.bak
}

exportar() { # preset, modo, ruta, opciones previas
  mkdir -p "$(dirname "$3")"
  rm -f "$3" # Si la exportación falla no debe quedar el paquete anterior.
  echo "» Exportando $1 → $3"
  "$GODOT" --headless --path "$RAIZ" "${@:4}" "$2" "$1" "$3"
  [ -f "$3" ] || { echo "La exportación de $1 no generó $3. Revise el registro anterior." >&2; exit 1; }
}

for destino in "${DESTINOS[@]}"; do
  case "$destino" in
    apk)
      exigir_clave
      formato_android 0
      exportar "Android" --export-release build/android/RadioEmblema.apk --install-android-build-template ;;
    apk-pruebas)
      formato_android 0
      exportar "Android" --export-debug build/android/RadioEmblema-debug.apk --install-android-build-template ;;
    aab)
      exigir_clave
      formato_android 1
      exportar "Android" --export-release build/android/RadioEmblema.aab --install-android-build-template
      formato_android 0 ;;
    windows) exportar "Windows" --export-release build/windows/RadioEmblema.exe ;;
    linux)   exportar "Linux" --export-release build/linux/RadioEmblema.x86_64 ;;
    *) echo "Destino desconocido: $destino (use apk, apk-pruebas, aab, windows, linux o todo)." >&2; exit 2 ;;
  esac
done

# Huellas para comprobar los paquetes. Si se reparten comprimidos, calcule también la del ZIP o tar.gz.
(cd build && find . -type f \( -name '*.apk' -o -name '*.aab' -o -name '*.exe' -o -name '*.x86_64' -o -name '*.pck' \) | sort | while read -r f; do
  if command -v sha256sum >/dev/null 2>&1; then sha256sum "$f"; else shasum -a 256 "$f"; fi
done > SHA256SUMS.txt)
echo "Listo. Resultados en $RAIZ/build/"
