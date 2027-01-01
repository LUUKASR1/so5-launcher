#!/bin/bash
# Compila nativo/motor (MSYS2 CLANG64 portatil). Uso: bash ferramentas/m.sh "bash compilar.sh"
set -e
cd "$(dirname "$0")/motor"; mkdir -p out
X="$(cygpath -m "$PWD/../../port/engine/externals/xbyak")"
# Os nomes dos arquivos-fonte que o programa guarda ficam sem o caminho deste PC.
W="$(cd .. && cygpath -m "$PWD")"; R="\"-fmacro-prefix-map=$W/motor/=\" \"-fmacro-prefix-map=$W/ferramentas/msys64/=\" \"-fmacro-prefix-map=${W%/*}/port/engine/=\""
if [ ! -f out/win/build.ninja ] || ! grep -qF -- "-fmacro-prefix-map=$W/motor/=" out/win/CMakeCache.txt; then
  cmake -S gpu -B out/win -G Ninja -DCMAKE_BUILD_TYPE=RelWithDebInfo -DBB_NET=OFF -DBB_LTO=OFF -DBB_PGO=off \
    -DCMAKE_C_COMPILER=clang -DCMAKE_CXX_COMPILER=clang++ -DCMAKE_C_FLAGS="$R" -DCMAKE_CXX_FLAGS="-isystem \"$X\" $R" > out/cmake.log 2>&1 || { tail -30 out/cmake.log; exit 1; }
fi
ninja -C out/win -j ${J:-12} -k 0 bb-probe > out/build.log 2>&1 || { grep -E 'error:|undefined|FAILED' out/build.log | head -40; exit 1; }
ls -la out/win/bb-probe.exe
