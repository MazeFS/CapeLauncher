@echo off
chcp 65001 > nul
title CapeLand Launcher Auto-Builder
echo =======================================================
echo Начинаем компиляцию лаунчера под все операционные системы...
echo =======================================================

:: 1. Полная очистка предыдущих локальных сборок
if exist build rd /s /q build
mkdir build

:: 2. Сборка для Windows (.exe)
echo [1/4] Компиляция для Windows (win-x64) ...
dotnet publish CapeLandLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o build/win-temp/
move /y "build\win-temp\CapeLandLauncher.exe" "build\CapeLandLauncher.exe" >nul
rd /s /q build\win-temp

:: 3. Сборка для macOS ARM64 (mac_arm64.zip)
echo [2/4] Компиляция и авто-упаковка для macOS ARM64 (osx-arm64)...
dotnet publish CapeLandLauncher.csproj -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o build/macos-arm64-temp/
powershell -Command "Compress-Archive -Path 'build/macos-arm64-temp/*' -DestinationPath 'build/mac_arm64.zip' -Force"
rd /s /q build\macos-arm64-temp

:: 4. Сборка для macOS x64 (mac_x64.zip)
echo [3/4] Компиляция и авто-упаковка для macOS x64 (osx-x64)...
dotnet publish CapeLandLauncher.csproj -c Release -r osx-x64 --self-contained true -p:PublishSingleFile=true -o build/macos-x64-temp/
powershell -Command "Compress-Archive -Path 'build/macos-x64-temp/*' -DestinationPath 'build/mac_x64.zip' -Force"
rd /s /q build\macos-x64-temp

:: 5. Сборка для Linux (capeland_linux_x64.zip)
echo [4/4] Компиляция и авто-упаковка для Linux (linux-x64)...
dotnet publish CapeLandLauncher.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o build/linux-temp/
powershell -Command "Compress-Archive -Path 'build/linux-temp/*' -DestinationPath 'build/capeland_linux_x64.zip' -Force"
rd /s /q build\linux-temp

echo.
echo =======================================================
echo Сборка завершена! Синхронизация истории с GitLab...
echo =======================================================

:: 🔄 СИНХРОНИЗАЦИЯ И ОТПРАВКА НА GITLAB

:: Настраиваем репозиторий если он не инициализирован
if not exist .git (
    git init >nul
    git remote add origin https://gitlab.com/MazeFS/capelauncher.git >nul 2>&1
    git branch -M main >nul
) else (
    git remote add origin https://gitlab.com/MazeFS/capelauncher.git >nul 2>&1
)

:: Скачиваем актуальную историю с GitLab и мягко объединяем с ней локальные файлы
git fetch origin main >nul 2>&1
git reset --mixed origin/main >nul 2>&1

:: Копируем свежие файлы в корень проекта для отправки
copy /y "build\CapeLandLauncher.exe" "." >nul
copy /y "build\mac_arm64.zip" "." >nul
copy /y "build\mac_x64.zip" "." >nul
copy /y "build\capeland_linux_x64.zip" "." >nul

:: Добавляем к коммиту строго только эти 4 бинарных файла
git add CapeLandLauncher.exe mac_arm64.zip mac_x64.zip capeland_linux_x64.zip

:: Делаем коммит авто-обновления
git commit -m "Auto-update compiled clients"

:: Безопасно пушим новые файлы на GitLab без конфликтов
git push origin main

:: 🧹 ОЧИСТКА КОМПЬЮТЕРА (Удаляем архивы Mac/Linux, оставляем только .exe)
echo.
echo Очистка локальных временных файлов...

if exist mac_arm64.zip del /f /q mac_arm64.zip
if exist mac_x64.zip del /f /q mac_x64.zip
if exist capeland_linux_x64.zip del /f /q capeland_linux_x64.zip

if exist build rd /s /q build

echo =======================================================
echo СБОРКА И ЗАГРУЗКА НА GITLAB ЗАВЕРШЕНЫ УСПЕШНО!
echo Все старые версии на GitLab заменены на новые.
echo На вашем ПК остался только чистый готовый файл 'CapeLandLauncher.exe'.
echo =======================================================
pause