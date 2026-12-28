@echo off
rem Baut RustMaler.exe mit dem in Windows enthaltenen C#-Compiler
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /utf8output /codepage:65001 /target:winexe /optimize+ /out:"%~dp0RustMaler.exe" "%~dp0*.cs"
