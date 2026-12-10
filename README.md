<div align="center">

<img src="Assets/logo.png" alt="CapeLand Logo" width="110" />

# CapeLand Launcher

**Современный кроссплатформенный лаунчер для проекта [CapeLand](https://capeland.ru)**  
Быстрый запуск, встроенный 3D-просмотрщик скинов и плащей, модульная установка сборки и единый аккаунт.

[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Avalonia UI](https://img.shields.io/badge/Avalonia-11.1-8B44AC?style=for-the-badge)](https://avaloniaui.net/)
[![Platform](https://img.shields.io/badge/OS-Windows%20%7C%20Linux%20%7C%20macOS-1F2330?style=for-the-badge)](#сборка-и-запуск)
[![Website](https://img.shields.io/badge/Site-capeland.ru-FFFFFF?style=for-the-badge&labelColor=0D0F16)](https://capeland.ru)

</div>

---

## ✨ Возможности

- **Кроссплатформенность** — нативная работа на **Windows (x64)**, **Linux (x64)** и **macOS (x64 / Apple Silicon)** с автоматическим подбором нативных библиотек LWJGL и JRE Java.
- **3D-превью персонажа на SkiaSharp** — плавный рендер скина и плаща с интересными анимациями
- **Единый аккаунт `capeland.ru`** — вход по нику или email, локальное шифрование сессии, смена скина, плаща и описания профиля прямо из лаунчера.
- **Модульная сборка** — обязательное ядро + опциональные компоненты на выбор и точечная очистка любого компонента.
- **Живой статус сервера** — отображение текущего онлайна `mc.capeland.ru`.
- **Гибкая настройка** — выбор выделенной RAM, автозакрытие после старта и масштабирование интерфейса
- **Умное обновление** — автоматическая проверка версий сборки, новостей и автообновление клиента.

---

## 🛠️ Стек технологий

| Компонент | Технология |
| :--- | :--- |
| **Платформа** | .NET 8 (`net8.0`) |
| **UI-фреймворк** | Avalonia UI 11.1 (Fluent Theme + Markdown.Avalonia) |
| **Архитектура** | MVVM (`CommunityToolkit.Mvvm`) |
| **3D-рендер скинов** | SkiaSharp |
| **Безопасность** | AES-GCM шифрование локальной сессии, JWT Bearer Auth |
| **Запуск игры** | Кастомный `MinecraftLauncherService` + изоляция нативов и `@argfile` |

---

## 🚀 Сборка и запуск

### Требования
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)


## 📁 Структура проекта

```text
CapeLandLauncher/
├── Assets/            # Шрифты, иконки и фоновые изображения
├── Controls/          # Кастомный 3D-рендерер скина и плаща (Skin3DControl)
├── Services/          # Авторизация, менеджер загрузок/архивов, запуск Minecraft и пути ОС
├── ViewModels/        # Логика главного экрана, профиля, настроек и обновлений
└── Views/             # Окна Avalonia (MainWindow, SplashWindow)
```


<div align="center">
  <sub>Сделано для проекта <a href="https://capeland.ru">CapeLand</a> • Сервер: <code>mc.capeland.ru</code></sub>
</div>
