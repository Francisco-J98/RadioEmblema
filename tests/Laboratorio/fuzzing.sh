#!/usr/bin/env bash
# Fuzzing guiado por cobertura con SharpFuzz y libFuzzer.
# Uso: fuzzing.sh <segundos por objetivo> [objetivo…]     Variables: TRABAJO (carpeta), PARALELO (procesos a la vez).
# Necesita: .NET SDK 10, clang con libFuzzer, ffmpeg, python3 y «dotnet tool install -g SharpFuzz.CommandLine».
set -euo pipefail
AQUI="$(cd "$(dirname "$0")" && pwd)"
SEGUNDOS="${1:?segundos por objetivo}"; shift
TRABAJO="${TRABAJO:-/tmp/radioemblema-fuzzing}"
PARALELO="${PARALELO:-$(nproc)}"
mkdir -p "$TRABAJO/bin" "$TRABAJO/fallos" "$TRABAJO/registros"

if [ ! -x "$TRABAJO/libfuzzer-dotnet" ]; then
  curl -fsSL -o "$TRABAJO/libfuzzer-dotnet.cc" https://raw.githubusercontent.com/Metalnem/libfuzzer-dotnet/master/libfuzzer-dotnet.cc
  clang -O2 -fsanitize=fuzzer "$TRABAJO/libfuzzer-dotnet.cc" -o "$TRABAJO/libfuzzer-dotnet"
fi
rm -rf "$TRABAJO/bin"
dotnet publish "$AQUI/Laboratorio.csproj" -c Release -o "$TRABAJO/bin" --nologo -v q
for dll in RadioEmblema.Nucleo NLayer SharpJaad.AAC; do sharpfuzz "$TRABAJO/bin/$dll.dll"; done
python3 "$AQUI/semillas.py" "$TRABAJO/corpus"

OBJETIVOS=("$@")
[ ${#OBJETIVOS[@]} -gt 0 ] || OBJETIVOS=(mp4 ts ogg tramas-mp3 tramas-aac icy hls catalogo radiobrowser ajustes control rds dec-mp3 dec-aac texto)
uno() {
  # Corpus de regresión versionado, además del que se va descubriendo.
  mkdir -p "$TRABAJO/corpus/$1"
  [ ! -f "$AQUI/corpus/$1.zip" ] || python3 -m zipfile -e "$AQUI/corpus/$1.zip" "$TRABAJO/corpus/$1"
  "$TRABAJO/libfuzzer-dotnet" --target_path="$TRABAJO/bin/Laboratorio" --target_arg="fuzz:$1" \
    -max_total_time="$SEGUNDOS" -timeout=5 -rss_limit_mb=3000 -max_len=16384 -print_final_stats=1 \
    -artifact_prefix="$TRABAJO/fallos/$1-" "$TRABAJO/corpus/$1" > "$TRABAJO/registros/$1.log" 2>&1 \
    && echo "$1: sin fallos" || echo "$1: FALLO (véase registros/$1.log)"
  grep -E "cov: " "$TRABAJO/registros/$1.log" | tail -1
}
export -f uno; export AQUI TRABAJO SEGUNDOS
printf '%s\n' "${OBJETIVOS[@]}" | xargs -P "$PARALELO" -I{} bash -c 'uno {}'
