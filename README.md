<div align="center">

<img src="Assets/logo.png" alt="CapeLand Launcher" width="110" />

# CapeLand Launcher

Кроссплатформенный лаунчер Minecraft с изолированными сборками, Modrinth, 3D-гардеробом и красивым UI.

<br />

[![.NET 8](https://img.shields.io/badge/.NET-8.0-1F2430?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia_UI-11.1-1F2430?style=for-the-badge)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/Windows%20%7C%20Linux%20%7C%20macOS-1F2430?style=for-the-badge)](#-платформы)
[![Website](https://img.shields.io/badge/capeland.ru-090A0E?style=for-the-badge)](https://capeland.ru)

</div>

---

## ✦ Возможности

- **◈ Изолированные сборки** — поддержка `Vanilla`, `Fabric`, `Quilt`, `NeoForge` и `Forge` (от классики до свежих снапшотов). Моды, миры и конфиги разделены по профилям, а ассеты и библиотеки вынесены в общий кэш `shared/`.
- **◈ Встроенный Modrinth** — поиск модов, шейдеров и ресурс-паков прямо в профиле, автоматическая установка зависимостей, проверка SHA-1 и управление локальными `.jar`.
- **◈ 3D-гардероб и единый аккаунт** — собственный 3D-рендерер на `SkiaSharp` (`Classic`/`Slim`, второй слой, плащи, анимации, слежение за курсором), каталог скинов `capeland.ru` с лайками и мгновенной примеркой, а также автоустановка `capeland-skins` или `CustomSkinLoader` под любую версию игры.
- **◈UI и темы** — кастомные SKSL шейдеры, тёмная и светлая монохромные темы, масштабирование интерфейса.
- **◈ Надёжность и безопасность** — JWT-авторизация, шифрование локальной сессии (`AES-GCM`), защита от ZipSlip/TarSlip, автоподбор Java (`Adoptium` / `Azul Zulu`), зеркала загрузки и статистика миров.

---

## ▪ Стек

| Область | Технологии |
|:--|:--|
| Платформа | .NET 8 (`net8.0`), C# 12 |
| Интерфейс | Avalonia UI 11.1, Fluent Theme, Markdown.Avalonia |
| Архитектура | MVVM (`CommunityToolkit.Mvvm`), DI |
| Графика и шейдеры | SkiaSharp (`SKSurface`, `SKRuntimeEffect` SKSL) |
| Сеть и защита | `SocketsHttpHandler`, `AesGcm`, JWT, SHA-1 |

---

## ▲ Установка и запуск

```bash
git clone https://github.com/MazeFS/CapeLauncher.git
cd CapeLauncher
dotnet restore
dotnet run