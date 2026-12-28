@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install_virtual_audio.ps1"
if errorlevel 1 pause
