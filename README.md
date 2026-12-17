# OpenChamber Agent Setup

Установщик `OpenChamber-Agent-Setup-1.2.3.exe` для Windows 10/11 (x64), который переносит текущие доработки агента OpenChamber на другой ПК или переустанавливает их после обновления.

## Установка

Скачайте `OpenChamber-Agent-Setup-1.2.3.exe` из раздела [Releases](../../releases/latest), запустите и выберите нужные компоненты. Установщик не требует прав администратора и ставит всё в профиль текущего пользователя. Файл не подписан сертификатом, поэтому SmartScreen может показать предупреждение «Неизвестный издатель».

## Что внутри установщика

- **Конфигурация агента**: `AGENTS.md` (русские правила, Claude-режим, бюджет токенов, модели, навыки), `opencode.json` (провайдеры, агенты, права, инструкции), команды, стили ответа, скрипты. Модели DeepSeek настроены на **V4.1 Flash 1214** с вариантами размышления: `high` для основной работы, плана, general и ревью; `max` для архитектуры и безопасности; `low` для чата, контроля, тестов, исследований и explore; `none` для документации, compaction и summary. Дорогой `deepseek/deepseek-v4-pro` по умолчанию не используется (он в 4,4 раза дороже на входе, в 3,3 раза на выходе и не принимает изображения). Если Ollama не обнаружена, локальные настройки (`providers.ollama`, агенты `local`/`free`/`worker`, плагин `mode-switch.js`, команды `free`/`normal`) исключаются.
- **Навыки и Claude-режим**: 506 навыков OpenCode с уже применённым скрытием 411 лишних, `skills-admin`, 7 навыков и команды `~/.claude`, навыки `~/.agents/skills`.
- **Темы**: Claude Dark и Claude Light с выбором в настройках OpenChamber.
- **Расширения OpenChamber**: `files-nav`, `deepseek-usage`, `openai-usage`, `xai-usage`, `openchamber-nvitop` с регистрацией в `extensions.json`.
- **CUA Driver**: упакованные бинарники `cua-driver.exe`, `cua-driver-uia.exe`, `cua-cursor-theme.exe` и навык `cua-driver`; установка в `%LOCALAPPDATA%\Programs\Cua\cua-driver\bin` и `%USERPROFILE%\.cua-driver\skills\cua-driver`, прописывание MCP-сервера `cua-driver` в `opencode.json` с путём под целевой профиль.
- **Русская локализация (OpenChamber 2.10.1+)**: комплект `ru-patch` (`reapply.js`, `watch-ru.js`, `autostart.js`, `ru-RU.js`, `ru-flavor.js`, команды install/uninstall), полный патч (словарь, список языков, подпись «Русский», определение локали, загрузчик `ru-flavor.js`, карта локалей), резервные копии `backup-auto\<бандл>\` и сторож автообновления `OpenChamber RU AutoPatch.vbs` → `watch-ru.js` в автозагрузке (нужен Node.js 18+).
- **Локальные модели Ollama**: только если Ollama обнаружена в целевом профиле (`%LOCALAPPDATA%\Programs\Ollama\ollama.exe`) или в PATH текущего пользователя; иначе компонент пропускается, автозагрузка и файлы не создаются.
- **Подключение провайдеров по API**: диалог ввода ключей DeepSeek, xAI, OpenAI. Каждый ключ проверяется HTTP-запросом к API провайдера, сохраняется в `opencode.db` (таблица `credential`, через встроенный `sqlite3.exe`) и в `opencode.json`; после подключения сразу применяется оптимизация моделей (DeepSeek V4.1 Flash 1214 с вариантами `high`/`max`/`low`/`none`, xAI Grok резерв, только OpenAI — `gpt-6-luna-flex`, мелкие задачи — локальная Ollama при наличии). Кнопка «Настроить позже» пропускает шаг.

API-ключи не встраиваются в exe и не попадают в журнал. История чатов, память и веса моделей в установщик не входят. Существующие `opencode.json`, `extensions.json`, `settings.json`, `preferences.json` и `config.json` расширений объединяются с текущими; перед изменением создаются резервные копии в `%USERPROFILE%\.config\openchamber\agent-installer-backup\<дата-время>\`.

## Изменения 1.2.3

- Исправлена ошибка установки CUA Driver на ПК, где `cua-driver.exe` уже запущен и файл занят процессом. Перед копированием установщик останавливает процессы CUA Driver, запущенные из целевого профиля (daemon, UIA, cursor-theme), и обновляет файлы.
- Если файл всё же остался занят: одинаковый файл считается уже актуальным, а при отличающейся версии установка не падает с ошибкой, а сохраняет существующую версию и выдаёт предупреждение с просьбой закрыть OpenChamber и повторить установку.
- Процессы CUA Driver из других профилей (например, при установке в тестовую песочницу) не затрагиваются.

## Изменения 1.2.2

- Оптимизация под новую **DeepSeek V4.1 Flash 1214**: 1M контекста, выход до 393k токенов, вход текст + изображения, кэш чтения $0.003 / 1M (в 50 раз дешевле входа), варианты размышления `none` / `low` / `high` / `max`.
- Варианты размышления назначены агентам явно (по умолчанию у модели было отключено мышление): `build`, `plan`, `general`, `normal`, `reviewer` — `#high`; `architect`, `security` — `#max`; `chat`, `control`, `tester`, `researcher`, `explore` — `#low`; `docs`, `compaction`, `summary` — `#none`.
- `deepseek/deepseek-v4-pro` больше не назначается агентам по умолчанию: 1214 дешевле, поддерживает изображения и размышления; Pro оставлен для ручного выбора.
- В `AGENTS.md` добавлены правила: изображения и скриншоты — на 1214, стабильный префикс инструкций для дешёвого кэша, точечное чтение вместо перечитывания контекста.
- Открытый код и плагин `mode-switch` переключения моделей учитывают вариант `#high`; `small_model` — локальная `ollama/qwen3-4b-local`; в `preferences.json` выставлен effort `high` для `deepseek/deepseek-flash`.
- Установщик при подключении DeepSeek сразу применяет эту карту моделей и вариантов.

## Изменения 1.2.1

- Исправлен задвоенный расход OpenAI: у расширения `openai-usage` убран `statusSection` из `package.json`. В карточке «Сессия» остаётся одна нативная карточка квоты «OpenAI · расход» (баланс, сегодня / 7 / 30 дней) и панель расширения; второй свёрнутый блок «OpenAI · расход» больше не рисуется.

## Сборка

Требуется Windows PowerShell 5.1, встроенный .NET Framework 4.8 (`csc.exe`) и локально установленный `sqlite3.exe` (для упаковки в установщик), без интернета:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

Пакет собирается из живых настроек текущего пользователя (`%USERPROFILE%\.config\opencode`, `%USERPROFILE%\.config\openchamber`, `%USERPROFILE%\.claude`, `%USERPROFILE%\.agents`, `%USERPROFILE%\.cua-driver`) и соседнего репозитория `openchamber-ru` (путь можно переопределить переменной `OPENCHAMBER_RU_DIR`). Также нужны установленный CUA Driver, `sqlite3.exe` в `PATH` и установленная OpenChamber для эталонных файлов русификации. При сборке выполняется проверка, что значения API-ключей не попали в пакет.

Результат: `dist\OpenChamber-Agent-Setup-1.2.3.exe` и `dist\SHA256SUMS.txt`.

## Проверка

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\test.ps1
```

Тест запускает установщик в беззвучном режиме в песочнице (`%LOCALAPPDATA%\Temp\opencode\oc-agent-setup-test`): чистая установка без Ollama, CUA Driver, патч локализации 2.10.1 и сторож, слияние с существующими настройками, идемпотентность, частичные установки, условная установка Ollama, подключение провайдеров через локальный mock API (валидные и невалидный ключ, запись в `opencode.db`, оптимизация моделей).

## Параметры командной строки

- `/silent` — без интерфейса;
- `/components=config,skills,themes,extensions,cua,ru,ollama` — выбрать компоненты;
- `/root=<папка>` — другой профиль пользователя (для тестов);
- `/app=<папка>` — папка OpenChamber;
- `/log=<файл>` — журнал в тихом режиме;
- `/deepseek=<ключ>`, `/xai=<ключ>`, `/openai=<ключ>` — ключи для тихого подключения (проверяются запросом к API);
- `/skip-api` — пропустить подключение провайдеров (аналог «Настроить позже»).

## Исходники

- `src\Installer.cs` — WinForms-установщик (C# 5, .NET Framework 4.8);
- `src\extensions-meta.json` — метаданные регистрации расширений;
- `src\README-AGENT-SETUP.md` — памятка, которая копируется в профиль;
- `build.ps1` — сборка payload и exe;
- `test.ps1` — автоматические проверки.
