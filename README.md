<div align="center">

<img src="Assets/logo.png" alt="CapeLand Launcher" width="110" />

# CapeLand Launcher

Кроссплатформенный лаунчер Minecraft на .NET 8 и Avalonia UI с изолированными сборками, экосистемой Modrinth (.mrpack), 3D-гардеробом и графикой на GPU-шейдерах.

<br />

[![.NET 8](https://img.shields.io/badge/.NET-8.0-1F2430?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia_UI-11.1-1F2430?style=for-the-badge)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Windows%20%7C%20Linux%20%7C%20macOS-1F2430?style=for-the-badge)](#-платформы)
[![Website](https://img.shields.io/badge/capeland.ru-090A0E?style=for-the-badge)](https://capeland.ru)

</div>

---

## ✦ Возможности

- **◈ Изолированные сборки** — поддержка `Vanilla`, `Fabric`, `Quilt`, `NeoForge` и `Forge` с автоматической фильтрацией неподдерживаемых версий (от ранней классики до новейших релизов и снапшотов). Моды, конфиги и миры хранятся строго внутри сборки, а библиотеки и ассеты вынесены в общий кэш `shared/`.
- **◈ .mrpack и Modrinth** — каталог сборок и модификаций, поиск и установка прямо из лаунчера. Поддержка импорта сборок по ссылке, Drag & Drop файлов `.mrpack` в окно приложения, а также экспорт своей сборки («Поделиться») с проверкой хэшей через API.
- **◈ 3D-гардероб и единый аккаунт** — собственный 3D-рендерер скинов на `SkiaSharp` (`Classic`/`Slim`, второй слой, плащи, процедурные анимации, слежение за курсором), интеграция с каталогом `capeland.ru`, примерка на лету и автоустановка скин-модов под версию сборки.
- **◈ Графика Liquid UI и темы** — кастомные SKSL-шейдеры (эффект Liquid Glass с преломлением и бликами за курсором, физика перетекания активной вкладки `LiquidTabPill`), проработанные светлая и тёмная монохромные темы, выбор пресетных иконок из `Assets/Icons/` и плавное масштабирование интерфейса.
- **◈ Совместимость и запуск** — бесшовный запуск любых версий Minecraft (с корректной передачей аргументов как для Java 8 на старых версиях, так и через `@argfile` на Java 9+), автоподбор и установка нужной версии Java (`Adoptium Temurin` / `Azul Zulu` для macOS ARM64), шифрование сессий `AES-GCM` и безопасная распаковка архивов (защита от ZipSlip/TarSlip).

---

## ▪ Стек

| Область | Технологии |
|:--|:--|
| Платформа | .NET 8 (`net8.0`), C# 12 |
| Интерфейс | Avalonia UI 11.1, Fluent Theme, Markdown.Avalonia |
| Архитектура | MVVM (`CommunityToolkit.Mvvm`), DI (`Microsoft.Extensions.DependencyInjection`) |
| Графика и шейдеры | SkiaSharp (`SKSurface`, `SKRuntimeEffect` SKSL, `ISkiaSharpApiLeaseFeature`) |
| Сеть и защита | `SocketsHttpHandler`, пул подключений, `AesGcm`, JWT, SHA-1 |

---

## ▲ Установка и запуск

Требования для сборки: [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) и Git.

```bash
git clone https://github.com/MazeFS/CapeLauncher.git
cd CapeLauncher
dotnet restore
dotnet run