@echo off
rem Compila o launcher do port nativo. Uso: compilar.cmd PASTA-DE-SAIDA
setlocal
set "CSC=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe"
set "WPF=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
if "%~1"=="" (echo Informe a pasta de saida. & exit /b 1)
if not exist "%~1" mkdir "%~1"
"%CSC%" /nologo /langversion:latest /warnaserror+ /optimize+ /target:winexe /platform:x64 /out:"%~1\Star Ocean 5.exe" /win32icon:"%~dp0recursos\icone.ico" /win32manifest:"%~dp0src\app.manifest" /resource:"%~dp0src\Janela.xaml",Janela.xaml /resource:"%~dp0recursos\icone.ico",icone.ico /lib:"%WPF%" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:UIAutomationTypes.dll /r:UIAutomationProvider.dll /r:System.Xaml.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Management.dll "%~dp0src\Core.cs" "%~dp0src\Converter.cs" "%~dp0src\RecompAch.cs" "%~dp0src\App.cs"
