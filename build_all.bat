@echo off
chcp 65001 > nul
title CapeLand Launcher Auto-Builder
echo =======================================================
echo Начинаем компиляцию лаунчера под все операционные системы...
echo =======================================================

if exist build rd /s /q build
mkdir build

echo [1/4] Компиляция для Windows (win-x64)...
dotnet publish CapeLandLauncher.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o build/win-temp/
move /y "build\win-temp\CapeLandLauncher.exe" "build\CapeLandLauncher.exe" >nul
rd /s /q build\win-temp

echo [2/4] Компиляция для macOS ARM64 (osx-arm64)...
dotnet publish CapeLandLauncher.csproj -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o build/macos-arm64-temp/
powershell -Command "Compress-Archive -Path 'build/macos-arm64-temp/*' -DestinationPath 'build/mac_arm64.zip' -Force"
rd /s /q build\macos-arm64-temp

echo [3/4] Компиляция для macOS x64 (osx-x64)...
dotnet publish CapeLandLauncher.csproj -c Release -r osx-x64 --self-contained true -p:PublishSingleFile=true -o build/macos-x64-temp/
powershell -Command "Compress-Archive -Path 'build/macos-x64-temp/*' -DestinationPath 'build/mac_x64.zip' -Force"
rd /s /q build\macos-x64-temp

echo [4/4] Компиляция для Linux (linux-x64)...
dotnet publish CapeLandLauncher.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o build/linux-temp/
powershell -Command "Compress-Archive -Path 'build/linux-temp/*' -DestinationPath 'build/capeland_linux_x64.zip' -Force"
rd /s /q build\linux-temp

echo.
echo =======================================================
echo Сборка завершена! Отправка бинарников на GitLab...
echo =======================================================

git clone --depth 1 --filter=blob:none --no-checkout https://gitlab.com/MazeFS/capelauncher.git build\gitlab_repo
if errorlevel 1 (
    echo Ошибка клонирования репозитория GitLab!
    pause
    exit /b 1
)

pushd build\gitlab_repo
git reset --mixed HEAD >nul
copy /y "..\CapeLandLauncher.exe" "." >nul
copy /y "..\mac_arm64.zip" "." >nul
copy /y "..\mac_x64.zip" "." >nul
copy /y "..\capeland_linux_x64.zip" "." >nul

git add -f CapeLandLauncher.exe mac_arm64.zip mac_x64.zip capeland_linux_x64.zip
git commit -m "Auto-update compiled clients"
git push origin main
popd

copy /y "build\CapeLandLauncher.exe" "." >nul
if exist build rd /s /q build

echo =======================================================
echo ГОТОВО! Исходники не затронуты, сборки ушли на GitLab.
echo В корне остался только 'CapeLandLauncher.exe'.
echo =======================================================
pause