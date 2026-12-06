# AGENTS.md — шпаргалка для ИИ-агентов (RelayBox)

## 1. Суть и стек

**RelayBox** — WPF-оболочка для Windows, управляющая двумя сторонними движками:

- **ProxiFyre** (`./core/ProxiFyre.exe`) — SOCKS5-проксирование отдельных приложений по имени процесса (без TUN-адаптера). Конфиг: `./core/app-config.json`.
- **Zapret** (`./zapret/`, `winws2.exe` + батники стратегий) — обход DPI-блокировок.

Стек: **C# / .NET 8 / WPF / WPF-UI 4.3 (lepoco)**, `net8.0-windows`, ссылка на WinForms (трей). Собираемый файл: `RelayBox.exe` (AssemblyName=RelayBox). Папка проекта на диске называется `ProxiGUI` — не переименовывать.

## 2. Карта файлов

| Файл | Назначение |
|---|---|
| `ProxiGUI.csproj` | Проект: net8.0-windows, WPF-UI, ApplicationIcon=app.ico, иконки трея, lang/*.json как Content |
| `app.manifest` | `requireAdministrator` — запуск только от администратора |
| `App.xaml(.cs)` | Мьютекс `RelayBox_SingleInstance`, аргумент `--tray` (тихий старт), создание пустых `core/` и `zapret/`, глобальные обработчики исключений, ShutdownChild обоих движков при выходе, StartupUpdateChecker |
| `MainWindow.xaml(.cs)` | FluentWindow + DialogHost + SnackbarPresenter; левое меню: Главная → ProxiFyre (apps/pf-settings) → Zapret (zp-strategies/zp-settings) → футер (app-settings, help); публичный `NavigateTo(tag)`; статический `MainWindow.Toast(...)` — всплывающие уведомления (потокобезопасно) |
| `Views/OverviewView` | Пульт «Главная»: «Запустить всё», карточки ProxiFyre и Zapret со статусами и предупреждениями (драйвер/ядро отсутствуют → кнопка «Исправить») |
| `Views/MainView` | «Приложения»: список правил ProxiFyre (имя процесса, тумблер, удаление), добавление из запущенных / по .exe |
| `Views/SettingsView` | «Параметры» ProxiFyre: подключение, сеть, TLS, обновление ядра, логи, секция драйвера ndisrd |
| `Views/AppSettingsView` | Общие «Настройки»: язык, проверка обновлений, автозапуск (Windows / ProxiFyre / Zapret) |
| `Views/ZapretMainView` | «Стратегии» Zapret: поиск, избранное (звёздочки), старт/стоп, тесты, скачивание сборки; клик по результату — ContentDialog с разбором по адресам; во время прогона кнопка «Проверить все» становится «Остановить» (прерывание через CancellationToken). Строки — Border (не Card); `IsInsideButton()` защищает клик по строке от кнопки «Тест» |
| `Views/ZapretSettingsView` | «Параметры» Zapret: Game Filter, IPSet (3 режима), контрольные адреса теста (тумблеры YouTube/Discord + список доп. адресов), обновление сборки |
| `Views/HelpView` | Справка |
| `ProcessPickerWindow` | Окно выбора из запущенных процессов (с иконками) |
| `Services/ProxifierService` | Start/Stop/Restart ProxiFyre (CreateNoWindow, UseShellExecute=false), KillByPath, привязка к Job Object |
| `Services/ZapretService` | Парсер батников стратегий, запуск winws2, `EnsureUserLists()` (создаёт ipset-exclude-user.txt / list-general-user.txt / list-exclude-user.txt как service.bat), `KillStrayWinws2` (`sc stop zapret` + kill), `StopWinDivertDriver` (только `sc stop`, БЕЗ delete — удаление службы при живом драйвере вешает WinDivert до перезагрузки), LastOutput (последние 30 строк вывода) |
| `Services/ZapretTestService` | Singleton `Instance`; тест стратегий: цели парсит из `zapret\utils\targets.txt` (формат `Name = "url"` / `PING:ip`, есть встроенный дубль), обязательные YouTube/Discord (тумблеры в настройках) задают вердикт, остальные + свои адреса — только справка; ICMP-пинг для ping-целей; `TestStrategyAsync(strategy, token)` поддерживает прерывание (отменённый curl убивается) |
| `Services/ZapretUpdateService` | Скачивание/обновление сборки zapret-discord-youtube с GitHub |
| `Services/UpdateService` | Обновление ядра ProxiFyre с GitHub (User-Agent: RelayBox) |
| `Services/DriverService` | Драйвер ndisrd (wiresock/ndisapi): статус через службу + ndisrd.sys, установка msi x64 через `msiexec /passive`, временный файл в %TEMP% (try/finally) |
| `Services/StartupUpdateChecker` | Фоновая проверка обновлений всех компонентов при старте + ContentDialog «Обновить/Позже» |
| `Services/JobObjectService` | Windows Job Object, `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` — дочерние процессы умирают вместе с RelayBox |
| `Services/SettingsService` | `proxigui-settings.json`: ZapretStrategy, ZapretFavorites, CheckUpdatesOnStartup, версии движков и пр. |
| `Services/ConfigService` | Чтение/запись `./core/app-config.json` (сохраняет формат файла) |
| `Services/AutorunService` | Задача планировщика «RelayBox» (наивысшие права, без UAC), аргумент `--tray` |
| `Services/ProxyMonitorService` | Проверка доступности SOCKS5-endpoint раз в 3 с |
| `Services/GuiState`, `NLogConfigService` | Состояние UI между вкладками; генерация NLog.config (ротация 1 МБ × 5) |
| `lang/ru.json`, `lang/en.json` | ВСЕ строки интерфейса; доступ через `Loc.T(key)` |
| `build-release.ps1` | Чистый релиз: publish single-file self-contained → `release\RelayBox\` (exe + lang/ + пустые core/, zapret/) → ZIP. Только ASCII в скрипте (PowerShell 5.1 ломает кириллицу); пустые папки добавляются через ZipArchive вручную |

## 3. Ключевые архитектурные правила (не ломать!)

1. **Только администратор**: `app.manifest` → `requireAdministrator`. Тестировать — только запуском от админа.
2. **Сборка**: `dotnet build -c Release` или `powershell -NoProfile -ExecutionPolicy Bypass -File build-release.ps1`. Внимание: в **MSYS/Git Bash** dotnet не находит MSBuild, т.к. MSYS не пробрасывает переменные `ProgramFiles*` — запускать через cmd-обёртку, выставляющую окружение (см. `dotnet-env.cmd`), либо собирать из обычного cmd/PowerShell.
3. **Дочерние процессы** (ProxiFyre.exe, winws2.exe) всегда привязываются к **Job Object (KILL_ON_JOB_CLOSE)** через JobObjectService + принудительно гасятся в `App.OnExit`. Перед запуском Zapret обязателен `KillStrayWinws2()` (конфликт «A copy of winws2 is already running»).
4. **Локализация**: любые новые строки UI добавлять в **оба** файла `lang/ru.json` и `lang/en.json` с одинаковым ключом; в коде — только `Loc.T("Key")`, никаких хардкодных строк.
5. **Парсер батников Zapret**: пустые строки внутри `^`-продолжений пропускать, не обрывать блок; префиксы `^`/`*` в списках доменов срезать перед использованием в URL.
6. **Конфиг ProxiFyre**: сохранять исходный формат `./core/app-config.json`; по умолчанию `logLevel: "Error"`, оба протокола (TCP+UDP) в каждом правиле.
7. **Автономность чистого релиза**: программа обязана работать при пустых/отсутствующих `core/` и `zapret/` — создаёт папки и предлагает скачать движки/драйвер кнопками в UI.
