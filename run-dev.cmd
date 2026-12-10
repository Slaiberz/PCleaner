@echo off
rem Runs PCleaner straight from the source without building an exe (for development)
start "PCleaner" /min powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0app\start.ps1"
