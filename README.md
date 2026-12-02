# Cyberius YT Downloader

Самохостируемый веб-сервис для скачивания видео и аудио с **YouTube**, **YouTube Shorts** и **Instagram Reels**.
Вставляете ссылку, выбираете качество — сервер скачивает ролик через [yt-dlp](https://github.com/yt-dlp/yt-dlp),
собирает файл через ffmpeg и отдаёт его в браузер. Прогресс обновляется в реальном времени.

## Возможности

- Видео в **MP4**: максимальное качество, 1080p, 720p, 480p.
- Только звук в **MP3**.
- Поддерживаемые ссылки:
  - `youtube.com/watch?v=…`, `youtu.be/…`, `m.youtube.com`, `music.youtube.com`
  - `youtube.com/shorts/…`
  - `instagram.com/reel/…`, `instagram.com/p/…`
- Очередь задач с ограничением параллельных загрузок.
- Живой прогресс (скорость, оставшееся время, размер) через SignalR.
- Отмена задач, автоматическая очистка старых файлов.
- Белый список хостов — сервер не превращается в открытый прокси.
- Понятные сообщения об ошибках (нужен вход в Instagram, сайт заблокирован, нет ffmpeg и т. д.).

## Стек

| Часть | Технологии |
|---|---|
| Сервер | ASP.NET Core (.NET 11), Minimal API, SignalR |
| Клиент | Blazor WebAssembly, [SollyUI](https://www.nuget.org/packages/SollyUI) |
| Скачивание | yt-dlp + ffmpeg + deno (решение JS-челленджей YouTube) |
| Запуск процессов | [SolimusWrapper](https://www.nuget.org/packages/SolimusWrapper) |

## Структура

```
src/
  CyberiusYt.Server/   ASP.NET Core: API, SignalR-хаб, очередь, запуск yt-dlp; раздаёт клиент
  CyberiusYt.Client/   Blazor WebAssembly интерфейс
  CyberiusYt.Shared/   Общие контракты (задачи, статусы, пресеты качества)
Dockerfile             Образ с yt-dlp, ffmpeg и deno
compose.yaml           Запуск через Docker Compose
```

## Быстрый старт в Docker

```bash
docker compose up -d --build
```

Откройте http://localhost:8080.

Порт опубликован только на `127.0.0.1`: в приложении нет аутентификации.
Для доступа извне ставьте его за reverse proxy с авторизацией и TLS.

Образ при сборке скачивает последние версии yt-dlp и deno. YouTube регулярно ломает извлечение,
поэтому образ стоит периодически пересобирать: `docker compose build --no-cache`.

## Локальный запуск (Windows)

Нужны .NET SDK 11 и бинарники в папке `tools/` в корне репозитория (в git не хранятся):

| Файл | Откуда |
|---|---|
| `tools/yt-dlp.exe` | https://github.com/yt-dlp/yt-dlp/releases/latest |
| `tools/ffmpeg.exe` | https://www.gyan.dev/ffmpeg/builds/ (essentials) |
| `tools/deno.exe` | https://github.com/denoland/deno/releases/latest |

Пути к ним заданы в `src/CyberiusYt.Server/appsettings.Development.json` — поправьте под себя.

```bash
dotnet run --project src/CyberiusYt.Server --launch-profile https
```

Интерфейс откроется на https://localhost:6001 (сервер сам раздаёт Blazor-клиент).

Обновить yt-dlp: `tools/yt-dlp.exe -U`, deno: `tools/deno.exe upgrade`.

## Настройки

Все параметры — в секции `YtDlp` файла `appsettings.json`. В Docker задаются переменными окружения
с двойным подчёркиванием: `YtDlp__Proxy`, `YtDlp__AllowedHosts__0` и т. д.

| Параметр | По умолчанию | Описание |
|---|---|---|
| `ExecutablePath` | `yt-dlp` | Путь к yt-dlp |
| `FfmpegPath` | — | Папка с ffmpeg; пусто — ищется в PATH |
| `JsRuntimes` | — | Значение для `--js-runtimes`: `deno` или `deno:C:/path/deno.exe`. Пусто — deno из PATH |
| `Proxy` | — | Прокси для yt-dlp: `http://host:port`, `socks5://user:pass@host:port` |
| `CookiesFile` | — | Файл cookies в формате Netscape |
| `CookiesFromBrowser` | — | Брать cookies из браузера: `firefox`, `chrome`, `edge`, `brave` |
| `AllowedHosts` | `youtube.com`, `youtu.be`, `instagram.com` | Разрешённые хосты; поддомены пропускаются автоматически |
| `MaxConcurrentDownloads` | `2` | Сколько загрузок идёт параллельно |
| `DownloadTimeoutMinutes` | `45` | Таймаут одной загрузки |
| `ProbeTimeoutSeconds` | `60` | Таймаут получения метаданных |
| `RetentionHours` | `6` | Через сколько часов удалять готовые файлы |
| `CleanupIntervalMinutes` | `15` | Как часто запускается очистка |
| `RateLimit` | — | Ограничение скорости, например `5M` |
| `WorkRoot` | временная папка | Куда складываются файлы задач |
| `ExtraArguments` | — | Любые дополнительные аргументы yt-dlp |

## Cookies и доступ

**Instagram** почти всегда отдаёт ролики только залогиненным пользователям.
**YouTube** с IP датацентров часто просит подтвердить, что вы не бот. В обоих случаях нужны cookies:

- **Локально** — войдите на сайт в браузере и укажите `"CookiesFromBrowser": "firefox"`.
- **В Docker** — выгрузите cookies в формате Netscape (например, расширением *Get cookies.txt LOCALLY*)
  и положите файл в том `/data` как `/data/cookies.txt`. В одном файле могут быть cookies и YouTube, и Instagram.

Используйте отдельный аккаунт: при частых скачиваниях сайты могут его ограничить.

## Если YouTube недоступен

Если в сети сервера YouTube заблокирован, загрузки зависают и падают с сообщением
«сайт недоступен из сети сервера». Укажите прокси:

```json
"YtDlp": { "Proxy": "socks5://127.0.0.1:1080" }
```

или в `compose.yaml`:

```yaml
YtDlp__Proxy: "socks5://host:port"
```

## API

| Метод | Путь | Описание |
|---|---|---|
| `POST` | `/api/probe` | Метаданные ролика `{ "url": "…" }` |
| `GET` | `/api/jobs` | Список задач |
| `POST` | `/api/jobs` | Создать задачу `{ "url": "…", "quality": "Best \| P1080 \| P720 \| P480 \| AudioMp3" }` |
| `GET` | `/api/jobs/{id}` | Задача по id |
| `POST` | `/api/jobs/{id}/cancel` | Отменить |
| `DELETE` | `/api/jobs/{id}` | Удалить задачу и файл |
| `GET` | `/api/jobs/{id}/file` | Скачать готовый файл |
| `GET` | `/health` | Проверка живости |

SignalR-хаб `/hubs/downloads` шлёт события `JobUpdated(job)` и `JobRemoved(id)`.

## Ограничения

- Задачи хранятся в памяти: после перезапуска история пропадает, файлы удаляются.
- Нет аутентификации и разделения задач по пользователям.
- Скачивайте только тот контент, на который у вас есть права.
