@echo off
chcp 65001 >nul
start "" "%~dp0GenshinPaceCleaner.exe" --cleanup-only
