# Техническая документация LIMORA

Документ описывает внутреннее устройство, протоколы получения данных, локальное хранение, сборку, тестирование и CI/CD для **LIMORA v1.1.22**.

Пользовательская документация находится в [README.md](../README.md). Спецификация локального экспорта для DeckPulse — в [DECK_STATUS.md](DECK_STATUS.md).

## Стек и требования

- **Платформа**: Windows 11 x64.
- **Runtime / SDK**: .NET 10.0 (`net10.0-windows`), WPF + Windows Forms (`NotifyIcon` / `ContextMenuStrip`).
- **Публикация**: self-contained single-file `win-x64` (`dist\LIMORA.exe`).
- **Внешние источники данных**:
  - Официальный `codex.exe` (`codex app-server --stdio`).
  - Официальный `agy.exe` (`agy usage --json`).

## Структура репозитория

```text
LIMORA/
├── App.xaml(.cs)                        запуск, single-instance mutex, установка в AppData, watcher
├── Models/
│   ├── AppSettings.cs                   настройки, нормализация, выбор окон
│   ├── DisplayTitles.cs                 локализация режимов и форматов (RU / EN)
│   └── RateLimitModels.cs               LimitSource, LimitIcon, LimitWindow, LimitSnapshot, TargetWindowState
├── Services/
│   ├── Antigravity/
│   │   ├── AntigravityExecutableLocator.cs  поиск agy.exe
│   │   ├── AntigravityUsageParser.cs        разбор agy usage --json, сортировка окон, LimitIcon
│   │   └── AntigravityUsageProvider.cs      запуск agy usage --json с таймаутом 20 с
│   ├── Codex/
│   │   ├── CodexAppServerClient.cs          JSON-RPC транспорт поверх stdio
│   │   ├── CodexAppServerRateLimitProvider.cs жизненный цикл app-server и связь с DeckStatusExport
│   │   ├── CodexExecutableLocator.cs        поиск codex.exe
│   │   ├── DeckStatusExport.cs              атомарная запись deck-status.v1.json (только Codex)
│   │   └── RateLimitParser.cs               разбор rateLimits и rateLimitsByLimitId
│   ├── Settings/SettingsService.cs          сериализация settings.json и автозапуск HKCU
│   ├── Updates/UpdateService.cs             проверка релизов GitHub, загрузка с ретраями, SHA-256
│   ├── Windows/
│   │   ├── AppServices.cs                   координация окон, провайдеров, трея, истории, обновлений
│   │   ├── CodexWindowTracker.cs            WinEvent hooks для Codex Desktop и Antigravity
│   │   ├── LimoraMenuRenderer.cs            тема контекстного меню трея
│   │   ├── OverlayPositionCalculator.cs     расчёт координат, clamping, профили DPI/размера
│   │   └── TrayService.cs                   значок трея, динамический бейдж и меню
│   ├── HistoryAnalysis.cs                   статистика, сбросы и фильтрация по провайдеру
│   └── UsageHistory.cs                      дневные JSONL-файлы, прогноз и алерты по ключам
├── Infrastructure/
│   ├── LocalLogger.cs                       локальные JSONL-логи без секретов
│   └── WindowsNative.cs                     P/Invoke Win32 API
├── ViewModels/OverlayViewModel.cs           группировка по провайдерам, состояния, tooltip
└── Views/
    ├── IndicatorPanel.xaml(.cs)             общая панель с векторными иконками Codex/Gemini/Claude
    ├── OverlayWindow.xaml(.cs)              topmost click-through окно, DragMove, Ctrl+Alt+L
    ├── SettingsWindow.xaml(.cs)             окно настроек (Основные / Оформление и лимиты)
    ├── HistoryWindow.xaml(.cs)              окно истории расхода с вкладками Codex/Gemini/Claude
    ├── HistoryLimitCard.xaml(.cs)           карточки остатка и расхода цикла
    └── HistoryChart.cs                      интерактивный график (масштаб, панорамирование, сбросы)
Tests/                                       консольный набор поведенческих проверок (44 теста)
tools/SettingsPreview/                       утилита off-screen рендера окон WPF
build.ps1                                    Release-тесты и single-file publish win-x64
.github/workflows/ci.yml                     CI/CD: тесты, сборка и автопубликация релизов
```

## Получение лимитов

### Codex

`CodexAppServerClient` запускает локальный процесс `codex app-server --stdio -c analytics.enabled=false` и работает по JSON-RPC:

- `account/rateLimits/read` — чтение текущих окон и лимитных групп.
- `account/rateLimits/updated` — уведомление для внеочередного повторного чтения.

Поиск `codex.exe` (`CodexExecutableLocator`): `%LOCALAPPDATA%\OpenAI\Codex\bin\*\codex.exe` → `ProgramFiles\WindowsApps\OpenAI.Codex_*\app\resources\codex.exe` → `PATH`.

`RateLimitParser` поддерживает стандартный объект `rateLimits` и `rateLimitsByLimitId`, вычисляя остаток как `clamp(100 - usedPercent, 0, 100)`. Окна 5 ч (`300` мин) и неделя (`>= 10000` мин) определяются по `windowDurationMins`.

### Antigravity (Gemini и Claude / GPT)

`AntigravityUsageProvider` вызывает официальный CLI `agy usage --json` с перенаправлением stdout/stderr, без окна консоли и с таймаутом 20 секунд (при таймауте/отмене дерево процессов завершается). Сырые ответы и stderr не пишутся в лог.

Поиск `agy.exe` (`AntigravityExecutableLocator`) повторяется на каждом опросе:

1. `%LOCALAPPDATA%\agy\bin\agy.exe`
2. `%LOCALAPPDATA%\agy\agy.exe`
3. `%LOCALAPPDATA%\Programs\antigravity\agy.exe` и `\resources\bin\agy.exe`
4. `%USERPROFILE%\.local\bin\agy.exe` и `\.agy\bin\agy.exe`
5. `PATH`

`AntigravityUsageParser`:

- Проверяет `status == "SUCCESS"` (если поле присутствует) и разбирает `command.data.groups[].buckets[]`.
- Преобразует `remaining_fraction` (`0..1`) в целые проценты с округлением `AwayFromZero`.
- Игнорирует пустые и фиктивные `reset_time` раньше `1971-01-01T00:00:00Z`.
- Присваивает `LimitIcon.Claude` группам с `Claude` / `GPT` (или id `claude*` / `3p-*`), иначе `LimitIcon.Gemini`.
- Сортирует окна внутри каждой группы по возрастанию длительности (5 ч перед неделей), чтобы порядок совпадал с Codex.
- Формирует ключи вида `antigravity/<bucket-id>/<minutes>`.

### Объединение и устаревание

- `LimitSnapshot.Combine(codex, antigravity)` объединяет окна и `Available` (приоритет метаданных — у Codex).
- При сбое одного провайдера его последние данные помечаются `IsStale = true` и отображаются серым цветом, не затрагивая свежие данные второго источника. Если устарели все показанные окна, включается общий режим `Stale` с отметкой времени.
- `AppServices` опрашивает Codex только при наличии окна Codex Desktop, а Antigravity — пока открыто окно Codex или Antigravity.

## Оверлей и отслеживание окон

- `CodexWindowTracker` использует WinEvent hooks (`EVENT_SYSTEM_FOREGROUND`, `SHOW`, `HIDE`, `DESTROY`, `LOCATIONCHANGE`, `MINIMIZESTART`, `MINIMIZEEND`) без частого опроса координат.
- Отслеживаются окна `ChatGPT.exe` (внутри `\OpenAI.Codex_`) и `Antigravity.exe` (внутри `\antigravity`). Если открыты оба приложения, панель следует за активным видимым окном.
- **Позиционирование**:
  - По умолчанию `AutomaticPosition = false`: поиск composer через UI Automation не запускается, `_composerTimer` остановлен, а координаты считаются строго относительно границ окна.
  - `AllowMove` (по умолчанию `false`) включает режим перетаскивания (снимается `WS_EX_TRANSPARENT`, подсвечивается рамка). На каждом отпускании мыши смещение сохраняется в `settings.json` в DIP и в `Profiles` (ключи для Antigravity имеют префикс `antigravity:`, чтобы не перезаписывать профили Codex).
  - При включённом `AutomaticPosition = true` поиск composer через UIA работает как раньше.
- В `OverlayViewModel`:
  - `Groups` объединяет подряд идущие окна с одинаковым `LimitIcon`, чтобы на панели отображалась только иконка провайдера без подписей (иконки `Codex`, `Gemini`, `Claude`).
  - `PanelLayout` поддерживает три компоновки: `OneRow` (в одну строку), `TwoRows` (`Stacked = true`, окна каждого провайдера столбцом без разрыва группы между строками) и `ThreeRows` (`ThreeRows = true`, `ShowRowDivider = true` — провайдер под провайдером в вертикальном стеке без вертикальных разделителей). Поле `TwoRows` в `settings.json` сохранено для обратной совместимости.
  - Названия лимитов отображаются только при `Expanded = true` (**Ctrl + Alt + L** на 8 секунд).

## История, прогноз и уведомления

- Наблюдения хранятся в `%LOCALAPPDATA%\LIMORA\history\YYYY-MM-DD.jsonl` (очистка файлов старше 30 дней по UTC). Запись происходит при изменении значения/сброса и раз в 5 минут при неизменном остатке.
- `HistoryAnalysis.MatchesProvider` и `SelectKey(..., provider)` разделяют серии `Codex`, `Gemini` и `Claude / GPT`.
- `UsageHistory` хранит предыдущее состояние отдельно по каждому ключу (`_previousWindows`), поэтому чередующиеся обновления Codex и Antigravity не сбивают алерты на порогах `20%`, `10%`, `5%`, `0%`, риск исчерпания и восстановление.
- Прогноз (`UsageHistory.Estimate`) использует средний темп расхода за последний час внутри одного цикла (минимум 10 минут наблюдений и 2 снижения, перерыв не более 10 минут).

## Локальные файлы и безопасность

Все данные находятся в `%LOCALAPPDATA%\LIMORA\`:

- `LIMORA.exe` — установленная копия (при первом запуске single-file версии создаётся ярлык на рабочем столе; при запуске более новой скачанной версии старая заменяется автоматически).
- `settings.json` — пользовательские настройки и профили позиций.
- `history\YYYY-MM-DD.jsonl` — локальная история наблюдений.
- `logs\limora-YYYY-MM-DD.jsonl` — диагностический журнал (без токенов, аккаунтов и сырого вывода RPC/CLI).
- `deck-status.v1.json` — локальный экспорт для DeckPulse (подробнее в [DECK_STATUS.md](DECK_STATUS.md)).
- `last-update-check` — отметка времени и состояния проверки обновлений.

Автообновление (`UpdateService`):

- Включено по умолчанию для новых установок (`AutoUpdate = true`).
- Проверка стабильного релиза на GitHub каждые 5 минут (после ошибки — через 15 минут; при блокировке файла — через 1 час).
- До 2 повторов при обрыве HTTP или статусах `408`, `429`, `5xx`.
- Перед установкой обязательна проверка размера и SHA-256.
- Автообновление откладывается, пока открыто окно настроек; оставление `AllowMove = true` обновления не блокирует.

Автозапуск использует только `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` и запускает фоновый процесс `--watcher`, который отслеживает появление Codex / Antigravity и завершает запущенный им экземпляр LIMORA после закрытия обоих окон.

## Сборка, тесты и CI/CD

### Локальная сборка (при необходимости)

```powershell
.\build.ps1
```

Скрипт запускает `Tests\LIMORA.Tests.csproj` (Release, 44 проверки) и публикует self-contained single-file бинарник в `dist\LIMORA.exe`.

> **Примечание**: `tools/SettingsPreview` требует подключения словаря `LIMORA/Views/LimoraTheme.xaml` при создании `SettingsWindow` вне полного приложения `App.xaml`.

### GitHub Actions (`.github/workflows/ci.yml`)

- На каждый `push` в `main`, `pull_request` и `workflow_dispatch` запускаются тесты и сборка Windows x64; готовый `LIMORA.exe` сохраняется в артефактах на 14 дней.
- При `push` в `main`, если `Version` в `LIMORA/LIMORA.csproj` (`major.minor.patch`) отличается от последнего опубликованного стабильного релиза:
  1. Workflow автоматически создаёт тег `v<Version>`.
  2. Публикует GitHub Release с `LIMORA.exe`.
  3. Удаляет предыдущие опубликованные релизы и старые стабильные version-теги (черновики не затрагиваются).
- Теги и релизы вручную не создаются.

## Ссылки

- Протокол Codex app-server: [openai/codex — app-server](https://github.com/openai/codex/blob/main/codex-rs/app-server/README.md)
- Документация Antigravity CLI: [antigravity.google/docs/cli/reference](https://antigravity.google/docs/cli/reference.md)
