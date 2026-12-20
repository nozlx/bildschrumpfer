@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /win32icon:Bildschrumpfer.ico /out:Bildschrumpfer.exe *.cs
if errorlevel 1 (echo Fehler beim Bauen. & pause & exit /b 1)
echo Fertig: Bildschrumpfer.exe
