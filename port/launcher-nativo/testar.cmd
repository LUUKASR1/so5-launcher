@echo off
rem Compila e roda os testes da logica do launcher nativo.
setlocal
set "CSC=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
set "OUT=%TEMP%\so5-nativo-testes"
if not exist "%OUT%" mkdir "%OUT%"
"%CSC%" /nologo /langversion:latest /warnaserror+ /out:"%OUT%\motor-falso.exe" "%~dp0src\MotorFalso.cs" || exit /b 1
"%CSC%" /nologo /langversion:latest /warnaserror+ /out:"%OUT%\testes.exe" /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Management.dll "%~dp0src\Core.cs" "%~dp0src\Converter.cs" "%~dp0src\RecompAch.cs" "%~dp0src\Tests.cs" || exit /b 1
"%OUT%\testes.exe" "%OUT%" "%OUT%\motor-falso.exe" "%~dp0..\..\nativo\rodar.sh"
