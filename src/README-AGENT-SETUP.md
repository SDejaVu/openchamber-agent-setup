# Доработки агента OpenChamber

Установлено установщиком **OpenChamber Agent Setup 1.2.17**.

## Что установлено

| Компонент | Где лежит | Что внутри |
| --- | --- | --- |
| Конфигурация агента | `%USERPROFILE%\.config\opencode` | `AGENTS.md` (русские правила, Claude-режим, бюджет токенов, модели, навыки), `opencode.json` (провайдеры, агенты, права), команды, стили ответа, скрипты, интеграция с DeepSeek Harness: `/dsh`, навык `dsh-parallel`, раннер `scripts\dsh\` с путями под текущий профиль (сам DeepSeek Harness MASS AI нужно установить отдельно) |
| Навыки | `%USERPROFILE%\.config\opencode\skills`, `%USERPROFILE%\.claude\skills`, `%USERPROFILE%\.agents\skills` | каталог навыков с оптимизацией видимости (`skills-admin`: 411 скрыто, 102 видимы), 7 навыков Claude-режима, навыки `.agents` |
| Темы | `%USERPROFILE%\.config\openchamber\themes` | Claude Dark и Claude Light, выбраны в настройках OpenChamber |
| Расширения | `%USERPROFILE%\.config\openchamber\extensions` | `files-nav` (файловая панель), `deepseek-usage`, `openai-usage` 0.2.4 (расход OpenAI: Admin API по данным кабинета через прокси из окружения или системный прокси Windows + запасной расчёт по локальной базе OpenCode; при ошибке Admin API в карточке видна строка «Admin API» с HTTP-статусом и сокращённым текстом ответа OpenAI), `xai-usage`, `openchamber-nvitop` (монитор GPU) |
| CUA Driver | `%LOCALAPPDATA%\Programs\Cua\cua-driver\bin`, `%USERPROFILE%\.cua-driver\skills\cua-driver` | `cua-driver.exe`, `cua-driver-uia.exe`, `cua-cursor-theme.exe`, навык CUA; MCP-сервер `cua-driver` прописан в `opencode.json` с путём под текущий профиль |
| Русская локализация | `%USERPROFILE%\.config\openchamber\ru-patch` | `ru-RU.js` (12 454 ключа, все строки 2.12.0), `ru-flavor.js`, `reapply.js`, `native-ru.js`, `watch-ru.js`, `autostart.js`, команды установки/удаления; патч OpenChamber 2.10.1+ (проверено на 2.12.0: словарь, список языков, подпись «Русский», определение локали, загрузчик `ru-flavor.js`; в 2.12+ правится `store-*.js` и `penDragRelay-*.js`, в старых сборках — `katex.min-*.js`, `index-*.js` с картой локалей) и перевод нативного меню Electron в `resources\app.asar` (главное меню, трей, контекстные меню, диалоги; оригинал — в `backup-auto\app.asar\app.asar`) и сторож автообновления в автозагрузке |
| Локальные модели Ollama | `%USERPROFILE%\.config\opencode\ollama` | устанавливаются **только если Ollama обнаружена** на целевом профиле/ПК: `Modelfile.*`, лаунчеры, README, автозагрузка. Если Ollama не найдена, настройки локального ИИ (`providers.ollama`, агенты `local`/`free`/`worker`, `mode-switch`, команды `free`/`normal`) пропускаются |

## Подключение провайдеров по API

На шаге «Подключение провайдеров по API» можно ввести ключи DeepSeek, xAI и OpenAI. Каждый ключ сразу проверяется запросом к API провайдера; после подтверждения ключ сохраняется в хранилище OpenCode (`%USERPROFILE%\.local\share\opencode\opencode.db`, таблица `credential`) и в `opencode.json`, после чего применяется оптимизация расхода. Отдельное необязательное поле **OpenAI Admin API-ключ** (`sk-admin-…`, право `api.usage.read`) проверяется запросом к `GET /v1/organization/costs` и сохраняется в `%USERPROFILE%\.config\opencode\secrets\openai-admin-key`: расширение `openai-usage` берёт из него расход OpenAI по данным кабинета, а без ключа считает по локальной базе OpenCode. Если ключ указан, но отклонён/недоступен, установщик покажет ошибку и не станет сохранять неверный ключ, а в карточке появится строка «Admin API» с причиной. В тихом режиме ключ задаётся параметром `/openai-admin=<ключ>`. Admin-ключ, как и остальные ключи, не встраивается в exe и не пишется в журнал.

- DeepSeek V4.1 Flash 1214 — основная модель с вариантами размышления: `build`, `plan`, `general`, `normal`, `reviewer` — `deepseek/deepseek-flash#high`; `architect`, `security` — `#max`; `chat`, `control`, `tester`, `researcher`, `explore` — `#low`; `docs`, `compaction`, `summary` — `#none`. `deepseek/deepseek-v4-pro` по умолчанию не используется (дороже и без входа изображений);
- xAI — резерв `xai/grok-4.3`;
- если подключён только OpenAI — самые дешёвые модели `openai/gpt-6-luna-flex`;
- мелкие задачи — локальная `ollama/qwen3-4b-local`, если Ollama установлена, иначе самый дешёвый из подключённых провайдеров;
- выбранные модели и варианты прописываются в `opencode.json`, `settings.json` и `preferences.json` OpenChamber (включая `lastUsedEfforts` = `high` для `deepseek/deepseek-flash`);
- изображения и скриншоты обрабатывает 1214 (только у неё есть вход `image`); кэш чтения $0.003 / 1M позволяет держать длинный стабильный контекст без лишних сбросов.

Кнопка **«Настроить позже»** пропускает шаг: установщик не запрашивает и не сохраняет ключи (включая OpenAI Admin-ключ), существующие подключения не меняются.

## Что установщик не включает

- API-ключи (включая OpenAI Admin API-ключ) не встраиваются в exe: они вводятся на шаге подключения и сохраняются только локально на целевом ПК.
- Историю чатов, память, кэши и персональные настройки Windows.
- Веса локальных моделей Ollama (гигабайты GGUF). Файлы `Modelfile` и лаунчеры устанавливаются при наличии Ollama, модели нужно скачать отдельно.

## После установки

1. Полностью закройте и снова откройте OpenChamber (если она была запущена).
2. Если ключи API не вводились, нажмите «Настроить позже» при установке или добавьте ключи в OpenChamber позже; для подключения ключей (включая OpenAI Admin-ключ для точного расхода) просто запустите установщик повторно.
3. В настройках OpenChamber выберите **Внешний вид → Локализация → Язык → Русский**, если интерфейс остался английским.
4. Расширения появятся в списке расширений OpenChamber. `openchamber-nvitop` требует Python с `nvidia-ml-py` (`pip install nvidia-ml-py`).
4a. В OpenChamber 2.11.0 раздел **«Использование»** в правой панели по умолчанию свёрнут: в заголовке виден баланс только текущего провайдера (например, DeepSeek). Нажмите на строку **«Использование»**, чтобы раскрыть все провайдеры: **OpenAI · расход** (Admin API), **xAI · баланс** и DeepSeek. Состояние раскрытия запоминается приложением.
5. CUA Driver подключён как MCP-сервер `cua-driver` в `opencode.json` (`command`: `...\Cua\cua-driver\bin\cua-driver.exe mcp`).
6. Для локальных моделей Ollama (если она обнаружена): скачайте базовые модели (`ollama pull ...`) и создайте свои из `Modelfile.*` командой `ollama create <имя> -f <Modelfile>`.

## Резервные копии

Перед изменением существующих файлов установщик сохраняет их в
`%USERPROFILE%\.config\openchamber\agent-installer-backup\<дата-время>\`.
Резервные копии пропатченных файлов OpenChamber лежат в
`%USERPROFILE%\.config\openchamber\ru-patch\backup-auto\<версия-бандла>\`.
Сторож автообновления локализации ставится в автозагрузку как
`OpenChamber RU AutoPatch.vbs` → `watch-ru.js` (нужен Node.js 18+); он сам
переприменяет перевод после обновлений OpenChamber, журнал — `auto-apply.log`.

## Повторная установка и обновления OpenChamber

Установщик можно запускать повторно: конфигурация объединяется с текущей,
ключи API сохраняются, патч локализации идемпотентен. Принудительно переприменить
перевод можно командой `node "%USERPROFILE%\.config\openchamber\ru-patch\reapply.js"`
или повторным запуском установщика с компонентом «Русская локализация».
