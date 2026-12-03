@echo off
setlocal

set "ROOT=%~dp0"
set "PROJ=%ROOT%2Icon\2Icon.csproj"
set "OUT=%ROOT%release"

echo === 2Icon release: single-file + trimming ===
if exist "%OUT%" rmdir /s /q "%OUT%"

dotnet publish "%PROJ%" -c Release -r win-x64 --self-contained true ^
  -p:PublishProfile=FolderProfile ^
  -o "%OUT%"
if errorlevel 1 goto fail

del /q "%OUT%\*.pdb" 2>nul
echo.
echo Release: %OUT%
dir /b "%OUT%"
exit /b 0

:fail
echo.
echo Release build failed.
exit /b 1