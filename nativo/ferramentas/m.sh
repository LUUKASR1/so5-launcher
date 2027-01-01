#!/bin/bash
# m.sh "comando": roda um comando no ambiente CLANG64 portatil, a partir da pasta nativo
N="$(cd "$(dirname "$0")/.." && pwd -W)"
export MSYSTEM=CLANG64 MSYS2_PATH_TYPE=strict SO5_NATIVO="$N"
exec "$N/ferramentas/msys64/usr/bin/bash.exe" -lc "export MSYSTEM=CLANG64 PATH='/clang64/bin:/usr/bin:/c/Program Files/Git/cmd'; cd \"\$(cygpath -u '$N')\"; $1"
