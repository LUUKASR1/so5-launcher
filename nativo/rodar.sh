#!/bin/bash
# Abre o Star Ocean 5 no motor nativo, com saves e configuracao proprios (nativo/user, nativo/dados).
# Uso: bash rodar.sh [segundos] [opcoes do bb-probe]   (0 = sem limite)
N="$(cd "$(dirname "$0")" && pwd -W)"
G="$N/../CUSA03219/EP0082-CUSA03219_00-STAROCEAN5PS4000"
T="${1:-45}"; shift
L="$N/logs/$(date +%Y%m%d-%H%M%S)"
export PATH="$(cd "$N/ferramentas/msys64/clang64/bin" && pwd):$PATH"
export BB_GAME_PROFILE=none BB_FRAME_HOOKS=0 BB_FPS=30 BB_VBLANK_HZ=60 BB_DATA_DIR="$N/dados" BB_CONFIG="${CONFIG:-$N/dados/bbport.ini}"
export BB_COPY_GPU_BUFFERS=1 BB_GPU_WRITE_TWINS=1 BB_GPU_WRITE_TWINS_MAX=65536
export BB_PAD_FILE="$N/dados/controle.txt"
[ "$INGLES" ] || export BB_APP0_OVERLAY="$N/traducao/arquivos"
[ -z "$TRADUCAO" ] || BB_APP0_OVERLAY="$TRADUCAO"  # so nos testes: outro pacote de textos
[ "$TESTE" ] && export BB_TEST_MENU=1 BB_LUA_FILE="$N/dados/ordem.lua"
export BB_LIST_UNRESOLVED=1 BB_MEMORY_WATCH=10240 BB_HITCH_WATCH=${BB_HITCH_WATCH-100}
export BB_FRAME_LOG="$L.csv" BB_SHADER_GAME_DIR="$G"
[ -z "$VIGIAR_FILA" ] || declare -x BB_FRAME_QUEUE_WATCH=1  # so nos testes: quem escreve na fila de quadros
[ -n "$VIGIA" ] && export VIGIA_LOG="$L.vigia.txt"
cd "$N/dados"
$( [ "$T" -gt 0 ] && echo "timeout -k 2 $T" ) ${VIGIA:+"$N/ferramentas/vigia/vigia.exe"} "${EXE:-$N/motor/out/win/bb-probe.exe}" "${BOOT:-$N/out/boot-linked.bin}" --content-profile "$N/out/content.bin" \
  --app0 "$G" --user "${USUARIO:-$N/user}" --timeout 0 "$@" 2>&1 | cat > "$L.log"
echo "codigo=${PIPESTATUS[0]}"; echo "$L.log"
