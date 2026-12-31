@echo off
rem Compila e roda os testes da logica do launcher.
setlocal
set "CSC=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
set "OUT=%TEMP%\so5-launcher-testes"
if not exist "%OUT%" mkdir "%OUT%"
"%CSC%" /nologo /langversion:latest /warnaserror+ /out:"%OUT%\testes.exe" /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Management.dll /r:System.Xml.dll /r:System.Xml.Linq.dll "%~dp0src\Core.cs" "%~dp0src\Tests.cs" || exit /b 1
"%OUT%\testes.exe" "%OUT%" "%~dp0..\build\shadps4.exe"
