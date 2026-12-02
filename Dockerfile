# --- сборка -----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Сначала только csproj: слой с restore переиспользуется, пока не менялись
# зависимости. Правка кода не приводит к повторному скачиванию пакетов.
COPY src/CyberiusYt.Shared/CyberiusYt.Shared.csproj src/CyberiusYt.Shared/
COPY src/CyberiusYt.Client/CyberiusYt.Client.csproj src/CyberiusYt.Client/
COPY src/CyberiusYt.Server/CyberiusYt.Server.csproj src/CyberiusYt.Server/
RUN dotnet restore src/CyberiusYt.Server/CyberiusYt.Server.csproj

COPY . .
RUN dotnet publish src/CyberiusYt.Server/CyberiusYt.Server.csproj -c Release -o /app --no-restore

# --- рантайм ----------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
ARG TARGETARCH
WORKDIR /app

# ffmpeg обязателен: без него yt-dlp не склеит раздельные видео- и аудиодорожки,
# то есть всё выше 720p и режим «только звук» работать не будут.
# curl остаётся в образе — им пользуется HEALTHCHECK.
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      ffmpeg python3 ca-certificates curl unzip \
 && rm -rf /var/lib/apt/lists/*

# yt-dlp ставим отдельным бинарником, а не из apt: в репозиториях Debian
# версия всегда устаревшая, а YouTube ломает извлечение по нескольку раз в месяц.
RUN curl -fsSL https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp \
      -o /usr/local/bin/yt-dlp \
 && chmod a+rx /usr/local/bin/yt-dlp \
 && yt-dlp --version

# Deno решает JS-челленджи YouTube. Без него часть роликов не извлекается
# вообще — падает с кодом 1 ещё до начала скачивания.
# Официальные сборки только под glibc, поэтому база Debian, а не Alpine.
RUN set -eux; \
    case "${TARGETARCH:-amd64}" in \
      amd64) DENO_TARGET=x86_64-unknown-linux-gnu ;; \
      arm64) DENO_TARGET=aarch64-unknown-linux-gnu ;; \
      *) echo "Deno не собирается под ${TARGETARCH}" >&2; exit 1 ;; \
    esac; \
    curl -fsSL "https://github.com/denoland/deno/releases/latest/download/deno-${DENO_TARGET}.zip" \
      -o /tmp/deno.zip; \
    unzip -q /tmp/deno.zip -d /usr/local/bin; \
    chmod a+rx /usr/local/bin/deno; \
    rm /tmp/deno.zip; \
    deno --version

COPY --from=build /app .

# Приложение запускает внешний процесс с пользовательским URL на входе.
# Делать это от root — лишний риск, поэтому работаем под непривилегированным
# пользователем из базового образа. Права на /data выставляем заранее:
# именованный том наследует владельца от каталога в образе.
RUN mkdir -p /data/jobs && chown -R $APP_UID:$APP_UID /data
USER $APP_UID

ENV YtDlp__ExecutablePath=/usr/local/bin/yt-dlp
ENV YtDlp__WorkRoot=/data/jobs

# Файл подхватится, только если вы его туда положите. Нет файла — ветка с куками
# в AddCommonArgs не сработает, приложение спокойно продолжит без них.
ENV YtDlp__CookiesFile=/data/cookies.txt

VOLUME ["/data"]

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
  CMD curl -fsS http://localhost:8080/health || exit 1

ENTRYPOINT ["dotnet", "CyberiusYt.Server.dll"]