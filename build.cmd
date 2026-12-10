@echo off
rem Builds PCleaner.exe from the source in the app folder (uses the C# compiler that ships with Windows)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0app\build.ps1"
