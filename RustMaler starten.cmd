@echo off
rem Startet RustMaler direkt aus dem Quellcode, ohne EXE
cd /d "%~dp0"
start "" powershell -NoProfile -STA -WindowStyle Hidden -Command "Add-Type -Path (Get-Item *.cs).FullName -ReferencedAssemblies System.Core,System.Drawing,System.Windows.Forms; [void][RustMaler.Program]::Start((Get-Location).Path, [string[]]@())"
