@echo off
rem Compila o motor (shadPS4 0.22.5 + patches) em port\build.
rem Uso: compilar.cmd [configurar]   "configurar" so executa a etapa do CMake.
setlocal
set "RAIZ=%~dp0"
set "VSBT=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools"
if not exist "%VSBT%\VC\Auxiliary\Build\vcvars64.bat" (
  echo Visual Studio Build Tools 2022 nao encontrado.
  exit /b 1
)
call "%VSBT%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
set "PATH=%VSBT%\VC\Tools\Llvm\x64\bin;%PATH%"

cmake -S "%RAIZ%engine" -B "%RAIZ%build" -G Ninja ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DCMAKE_C_COMPILER=clang-cl -DCMAKE_CXX_COMPILER=clang-cl || exit /b 1
if /i "%~1"=="configurar" exit /b 0

cmake --build "%RAIZ%build" --target shadps4 --parallel 10 -- -k 0 || exit /b 1
