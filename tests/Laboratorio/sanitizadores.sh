#!/usr/bin/env bash
# Fuzzing con AddressSanitizer y UndefinedBehaviorSanitizer del código con memoria nativa, y con aritmética comprobada
# (el equivalente de UBSan para enteros en C#) del resto de objetivos.
# Uso: sanitizadores.sh <segundos por objetivo>     Variables: TRABAJO (carpeta), PARALELO (procesos a la vez).
# Necesita lo mismo que fuzzing.sh (que prepara libfuzzer-dotnet y las semillas) y el ASan compartido de clang.
set -euo pipefail
AQUI="$(cd "$(dirname "$0")" && pwd)"
export SEGUNDOS="${1:?segundos por objetivo}"
export TRABAJO="${TRABAJO:-/tmp/radioemblema-fuzzing}"
PARALELO="${PARALELO:-$(nproc)}"
export SAN="$TRABAJO/sanitizadores"
ulimit -c 0
[ -x "$TRABAJO/libfuzzer-dotnet" ] || "$AQUI/fuzzing.sh" 1 texto
[ -d "$TRABAJO/corpus/mp4" ] || python3 "$AQUI/semillas.py" "$TRABAJO/corpus"
rm -rf "$SAN/nativo" "$SAN/comprobado"; mkdir -p "$SAN/nativo" "$SAN/comprobado" "$SAN/fallos" "$SAN/registros"

# 1. Sistema simulado: con ASan y UBSan, y sin ellos para la pasada con páginas de guarda.
AVISOS=(-g -O1 -fPIC -shared -fvisibility=hidden -Wall)
clang "${AVISOS[@]}" -shared-libasan -fsanitize=address,undefined -fno-sanitize-recover=undefined "$AQUI/nativo/falso_nativo.c" -o "$SAN/libfalso_asan.so"
clang "${AVISOS[@]}" "$AQUI/nativo/falso_nativo.c" -o "$SAN/libfalso_plano.so"
clang "${AVISOS[@]/-fvisibility=hidden/}" "$AQUI/nativo/guarda.c" -o "$SAN/libguarda.so" -ldl
dotnet publish "$AQUI/Laboratorio.csproj" -c Release -o "$SAN/nativo" --nologo -v q
sharpfuzz "$SAN/nativo/RadioEmblema.Nucleo.dll"
ASAN="$(clang --print-file-name=libclang_rt.asan-x86_64.so)"
# .NET usa SIGSEGV para sus propias excepciones, así que ASan no debe capturarla.
cat > "$SAN/asan.sh" <<FIN
#!/bin/sh
export FALSO_NATIVO="$SAN/libfalso_asan.so" UBSAN_OPTIONS=halt_on_error=1:print_stacktrace=1
export ASAN_OPTIONS=handle_segv=0:handle_sigbus=0:handle_abort=0:use_sigaltstack=0:detect_leaks=0:detect_odr_violation=0
export LD_PRELOAD="$ASAN"
exec "$SAN/nativo/Laboratorio" "\$@"
FIN
cat > "$SAN/guarda.sh" <<FIN
#!/bin/sh
export FALSO_NATIVO="$SAN/libfalso_plano.so" LD_PRELOAD="$SAN/libguarda.so"
exec "$SAN/nativo/Laboratorio" "\$@"
FIN
chmod +x "$SAN/asan.sh" "$SAN/guarda.sh"

# 2. Controles positivos: cada vigilancia debe detener un error cometido a propósito.
control() {
  if { "$SAN/$1.sh" control "$2" > "$SAN/registros/control-$2.log" 2>&1; } 2>/dev/null || ! grep -qE "$3" "$SAN/registros/control-$2.log"; then
    echo "control $2: NO DETECTADO"; return 1
  fi
  echo "control $2: detectado"
}
control asan asan-fuera heap-buffer-overflow
control asan asan-liberada heap-use-after-free
control asan asan-doble-free double-free
control asan ubsan-alineacion "misaligned address"
control asan ubsan-desbordamiento "signed integer overflow"
control guarda guarda-fuera AccessViolation
control guarda guarda-liberada AccessViolation
control guarda prestado-fuera AccessViolation

# 3. Mismo laboratorio con la aritmética entera comprobada: un desbordamiento no marcado como «unchecked» es un fallo.
# Se compila en una copia para no mezclarlo con la compilación normal.
mkdir -p "$SAN/comprobado/tests"
cp -r "$AQUI/../../src" "$AQUI/../../assets" "$AQUI/../../project.godot" "$SAN/comprobado/"
cp -r "$AQUI/../Nucleo" "$AQUI/../Laboratorio" "$SAN/comprobado/tests/"
rm -rf "$SAN/comprobado/tests/"*/bin "$SAN/comprobado/tests/"*/obj
dotnet publish "$SAN/comprobado/tests/Laboratorio/Laboratorio.csproj" -c Release -p:CheckForOverflowUnderflow=true -o "$SAN/comprobado/bin" --nologo -v q
for dll in RadioEmblema.Nucleo NLayer SharpJaad.AAC; do sharpfuzz "$SAN/comprobado/bin/$dll.dll"; done

uno() {
  destino="${1%%:*}"; objetivo="${1#*:}"
  corpus="$TRABAJO/corpus/$objetivo"; registro="$SAN/registros/$destino-$objetivo.log"
  mkdir -p "$corpus"
  case "$destino" in comprobado) programa="$SAN/comprobado/bin/Laboratorio";; *) programa="$SAN/$destino.sh";; esac
  "$TRABAJO/libfuzzer-dotnet" --target_path="$programa" --target_arg="fuzz:$objetivo" \
    -max_total_time="$SEGUNDOS" -timeout=5 -rss_limit_mb=4000 -max_len=16384 -print_final_stats=1 \
    -artifact_prefix="$SAN/fallos/$destino-$objetivo-" "$corpus" > "$registro" 2>&1 \
    && echo "$destino $objetivo: sin fallos ($(grep -oE 'executed_units: *[0-9]+' "$registro" | grep -oE '[0-9]+') entradas)" \
    || { echo "$destino $objetivo: FALLO (véase $registro)"; return 1; }
}
export -f uno
python3 - "$AQUI/corpus" "$TRABAJO/corpus" <<'FIN'
import pathlib, sys, zipfile
for z in pathlib.Path(sys.argv[1]).glob("*.zip"):
    zipfile.ZipFile(z).extractall(pathlib.Path(sys.argv[2]) / z.stem)
FIN
{
  for o in nat-usb nat-mediacodec nat-aaudio; do echo "asan:$o"; echo "guarda:$o"; done
  for o in mp4 ts ogg tramas-mp3 tramas-aac icy hls catalogo radiobrowser ajustes control rds dec-mp3 dec-aac texto; do echo "comprobado:$o"; done
} | xargs -P "$PARALELO" -I{} bash -c 'uno {}'
