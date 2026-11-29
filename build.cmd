@echo off
chcp 65001 >nul
rem Публикует оба приложения в одну папку dist\ — Builder найдёт InstallerStub.exe рядом с собой.
setlocal
cd /d "%~dp0"

echo [1/2] Публикация InstallerStub (один .exe)...
dotnet publish InstallerStub\InstallerStub.csproj -c Release -o dist
if errorlevel 1 goto :error

echo [2/2] Публикация InstallerBuilder (один .exe)...
dotnet publish InstallerBuilder\InstallerBuilder.csproj -c Release -o dist
if errorlevel 1 goto :error

echo.
echo Готово. Запустите dist\InstallerBuilder.exe
exit /b 0

:error
echo.
echo Ошибка публикации. См. сообщения выше.
exit /b 1
