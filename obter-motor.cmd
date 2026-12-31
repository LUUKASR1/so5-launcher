@echo off
rem Baixa o shadPS4 v0.22.5 em engine\ e aplica os patches deste projeto.
rem Uso: obter-motor.cmd [origem]   A origem padrao e o repositorio oficial.
setlocal
set "RAIZ=%~dp0"
set "COMMIT=ad65e12b89e810c250d5d22444b08947c7cc2f8d"
set "ORIGEM=%~1"
if "%ORIGEM%"=="" set "ORIGEM=https://github.com/shadps4-emu/shadPS4.git"
if exist "%RAIZ%engine" (
  echo A pasta engine ja existe. Renomeie ou apague antes de baixar de novo.
  exit /b 1
)
git clone -c core.autocrlf=false -c core.longpaths=true --no-checkout "%ORIGEM%" "%RAIZ%engine" || exit /b 1
git -C "%RAIZ%engine" checkout --quiet --detach %COMMIT% || exit /b 1
for %%P in ("%RAIZ%patches\*.patch") do (
  echo Aplicando %%~nxP
  git -C "%RAIZ%engine" apply "%%~fP" || exit /b 1
)
if /i "%~2"=="sem-dependencias" exit /b 0
git -C "%RAIZ%engine" submodule update --init --recursive --depth 1 --jobs 8 || exit /b 1
echo Pronto. Agora rode compilar.cmd
