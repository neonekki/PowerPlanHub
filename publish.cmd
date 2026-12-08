@echo off
setlocal
cd /d "%~dp0"

if not exist "dist" mkdir "dist"

dotnet publish -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true ^
  -p:DebugType=none ^
  -p:GenerateDocumentationFile=false ^
  -o "dist"

if errorlevel 1 goto fail

echo.
echo   Built: %~dp0dist\PowerPlanHub.exe
echo   Single self-contained x64 file - no .NET runtime needed on the target PC.
goto :eof

:fail
echo.
echo   Publish failed.
exit /b 1
