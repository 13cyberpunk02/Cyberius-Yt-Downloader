using System.Text;
using System.Text.Json;
using CyberiusYt.Server.Configuration;
using CyberiusYt.Shared;
using Microsoft.Extensions.Options;
using SolimusWrapper.Core;

namespace CyberiusYt.Server.Services;

/// <summary>
/// Единственное место во всём решении, которое знает про SolimusWrapper и про
/// синтаксис yt-dlp. Всё остальное работает через эти методы.
/// </summary>
public sealed class YtDlpRunner(
    IOptions<YtDlpOptions> options,
    ILogger<YtDlpRunner> logger)
{
    private readonly YtDlpOptions _options = options.Value;
 
    /// <summary>Читает метаданные ролика через `yt-dlp -J`, ничего не скачивая.</summary>
    public async Task<VideoInfo> ProbeAsync(Uri url, CancellationToken ct)
    {
        var args = new List<string>
        {
            "--dump-single-json",
            "--no-playlist",
            "--no-warnings",
            "--no-progress",
            "--no-color"
        };
 
        AddCommonArgs(args);
        args.Add(url.ToString());
 
        var stderr = new StringBuilder();
        string stdout;
 
        try
        {
            stdout = await Command.Run(_options.ExecutablePath)
                .WithArguments(args.ToArray())
                .WithStandardErrorPipe(PipeTarget.ToDelegate(line => stderr.AppendLine(line)))
                .WithTimeout(TimeSpan.FromSeconds(_options.ProbeTimeoutSeconds))
                .ExecuteAndReadOutputAsync(ct);
        }
        catch (Exception ex)
        {
            throw Translate(ex, stderr, ct, "Не удалось получить данные о ролике.");
        }
 
        if (string.IsNullOrWhiteSpace(stdout))
            throw new YtDlpException(Describe(stderr.ToString(), "yt-dlp не вернул данные о ролике."));
 
        return ParseInfo(stdout, stderr.ToString());
    }
 
    /// <summary>
    /// Скачивает ролик в <paramref name="targetDirectory"/> и возвращает путь к готовому файлу.
    /// Прогресс отдаётся через колбэк построчно, по мере вывода yt-dlp.
    /// </summary>
    public async Task<string> DownloadAsync(
        Uri url,
        QualityPreset quality,
        string targetDirectory,
        Action<ProgressSnapshot> onProgress,
        Action onPostProcessing,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetDirectory);
 
        var (format, sort) = BuildFormatSelector(quality);
 
        var args = new List<string>
        {
            // Без --newline yt-dlp перерисовывает строку прогресса через \r,
            // и построчный пайп не вызовется до самого конца скачивания.
            "--newline",
            "--no-color",
            "--no-playlist",
            "--no-warnings",
            "--progress",
            "--progress-template",
            $"download:{ProgressParser.Marker}%(progress._percent_str)s@%(progress._speed_str)s@%(progress._eta_str)s@%(progress._total_bytes_str)s@%(progress._total_bytes_estimate_str)s",
 
            "-f", format,
 
            "-P", targetDirectory,
            "-o", "%(title).120B.%(ext)s",
 
            "--no-mtime",
            "--restrict-filenames",

            // Пост-карусель в Instagram yt-dlp видит как плейлист и качает
            // каждый ролик отдельным файлом. Берём только первый —
            // на обычные одиночные ролики флаг не влияет.
            "--playlist-items", "1"
        };
 
        if (quality == QualityPreset.AudioMp3)
        {
            args.AddRange(["--extract-audio", "--audio-format", "mp3", "--audio-quality", "0"]);
        }
        else
        {
            args.AddRange(["--merge-output-format", "mp4"]);
        }
 
        if (!string.IsNullOrWhiteSpace(sort))
            args.AddRange(["-S", sort]);
 
        AddCommonArgs(args);
        args.Add(url.ToString());
 
        var stderr = new StringBuilder();
 
        void HandleLine(string line)
        {
            if (ProgressParser.TryParse(line, out var snapshot))
            {
                onProgress(snapshot);
                return;
            }
 
            if (ProgressParser.IsPostProcessing(line))
                onPostProcessing();
        }
 
        try
        {
            // ExecuteAsync у SolimusWrapper сам вызывает EnsureSuccess(), то есть
            // на ненулевом коде возврата бросает CommandExecutionException.
            // Проверять ExitCode после вызова бессмысленно — сюда мы уже не попадём.
            await Command.Run(_options.ExecutablePath)
                .WithArguments(args.ToArray())
                .WithStandardOutputPipe(PipeTarget.ToDelegate(HandleLine))
                .WithStandardErrorPipe(PipeTarget.ToDelegate(line =>
                {
                    stderr.AppendLine(line);
                    HandleLine(line);
                }))
                .WithTimeout(TimeSpan.FromMinutes(_options.DownloadTimeoutMinutes))
                .ExecuteAsync(ct);
        }
        catch (Exception ex)
        {
            throw Translate(ex, stderr, ct, "Скачивание не удалось.");
        }
 
        return FindResultFile(targetDirectory);
    }
 
    /// <summary>
    /// Превращает исключение враппера в осмысленное сообщение.
    /// Без этого наружу уходит голое "Command failed with exit code 1",
    /// а настоящая причина остаётся в stderr и теряется.
    /// </summary>
    private YtDlpException Translate(Exception ex, StringBuilder stderr, CancellationToken ct, string fallback)
    {
        var output = stderr.ToString();
 
        // Полный вывод — в логи: в интерфейс он не поместится,
        // но при разборе проблемы нужен целиком.
        if (!string.IsNullOrWhiteSpace(output))
            logger.LogDebug("stderr yt-dlp:\n{Output}", output);
 
        // Отмену наверх пробрасываем как отмену, иначе DownloadWorker
        // пометит задачу упавшей вместо отменённой.
        if (ct.IsCancellationRequested)
            throw new OperationCanceledException(ct);
 
        if (ex is FileNotFoundException or System.ComponentModel.Win32Exception)
        {
            return new YtDlpException(
                $"Не удалось запустить '{_options.ExecutablePath}'. " +
                "Проверьте YtDlp:ExecutablePath в appsettings.json.");
        }

        // По таймауту stderr обычно пуст: yt-dlp молча повторяет запросы
        // к сайту, до которого не может достучаться (--no-warnings глушит
        // сообщения о ретраях). Почти всегда это сетевая блокировка.
        if (ex is TimeoutException && Explain(output) is null)
        {
            return new YtDlpException(
                "yt-dlp не дождался ответа от сайта. Скорее всего, сайт недоступен из сети сервера — " +
                "задайте прокси в YtDlp:Proxy (например socks5://127.0.0.1:1080).");
        }

        return new YtDlpException(Describe(output, fallback));
    }
 
    /// <summary>Разовая проверка при старте: есть ли бинарник и какой он версии.</summary>
    public async Task<string?> TryGetVersionAsync(CancellationToken ct)
    {
        try
        {
            var output = await Command.Run(_options.ExecutablePath)
                .WithArguments("--version")
                .WithTimeout(TimeSpan.FromSeconds(15))
                .ExecuteAndReadOutputAsync(ct);
 
            return output.Trim();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось запустить yt-dlp по пути {Path}", _options.ExecutablePath);
            return null;
        }
    }
 
    /// <summary>
    /// Проверка ffmpeg. Отдельная, потому что его отсутствие проявляется
    /// не сразу: метаданные читаются, скачивание идёт, а падает всё
    /// на этапе склейки — с тем самым exit code 1.
    /// </summary>
    public async Task<string?> TryGetFfmpegVersionAsync(CancellationToken ct)
    {
        var executable = string.IsNullOrWhiteSpace(_options.FfmpegPath)
            ? "ffmpeg"
            : Path.Combine(_options.FfmpegPath, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
 
        try
        {
            var output = await Command.Run(executable)
                .WithArguments("-version")
                .WithTimeout(TimeSpan.FromSeconds(15))
                .ExecuteAndReadOutputAsync(ct);
 
            return output.Split('\n').FirstOrDefault()?.Trim();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "ffmpeg не запустился по пути {Path}", executable);
            return null;
        }
    }
 
    /// <summary>
    /// Ищет рантайм, которым yt-dlp решает JS-челленджи YouTube.
    /// Возвращает строку вида "deno 2.x" или null, если ничего не нашлось.
    /// </summary>
    public async Task<string?> TryFindJsRuntimeAsync(CancellationToken ct)
    {
        // Без --js-runtimes yt-dlp использует только deno из PATH, поэтому
        // найденный node ещё не значит, что челленджи будут решаться.
        string[] candidates = ["deno"];

        if (!string.IsNullOrWhiteSpace(_options.JsRuntimes))
        {
            // Формат "deno" или "deno:C:/path/deno.exe" — двоеточие после имени
            // отделяет путь; двоеточие диска (C:) идёт уже после него.
            var spec = _options.JsRuntimes.Trim();
            var separator = spec.IndexOf(':');
            candidates = [separator > 0 ? spec[(separator + 1)..] : spec];
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var output = await Command.Run(candidate)
                    .WithArguments("--version")
                    .WithTimeout(TimeSpan.FromSeconds(10))
                    .ExecuteAndReadOutputAsync(ct);
 
                var first = output.Split('\n').FirstOrDefault()?.Trim();
                if (!string.IsNullOrWhiteSpace(first))
                    return first;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "{Runtime} не запустился", candidate);
            }
        }
 
        return null;
    }
 
    private void AddCommonArgs(List<string> args)
    {
        if (!string.IsNullOrWhiteSpace(_options.FfmpegPath))
            args.AddRange(["--ffmpeg-location", _options.FfmpegPath]);
 
        // Файл важнее браузера: на сервере браузера нет, а конфиг может
        // приехать с машины разработчика, где стояло и то, и другое.
        if (!string.IsNullOrWhiteSpace(_options.CookiesFile) && File.Exists(_options.CookiesFile))
            args.AddRange(["--cookies", _options.CookiesFile]);
        else if (!string.IsNullOrWhiteSpace(_options.CookiesFromBrowser))
            args.AddRange(["--cookies-from-browser", _options.CookiesFromBrowser]);
 
        if (!string.IsNullOrWhiteSpace(_options.Proxy))
            args.AddRange(["--proxy", _options.Proxy]);

        if (!string.IsNullOrWhiteSpace(_options.Impersonate))
            args.AddRange(["--impersonate", _options.Impersonate]);

        if (!string.IsNullOrWhiteSpace(_options.JsRuntimes))
            args.AddRange(["--js-runtimes", _options.JsRuntimes]);

        if (!string.IsNullOrWhiteSpace(_options.RateLimit))
            args.AddRange(["--limit-rate", _options.RateLimit]);
 
        if (_options.ExtraArguments.Length > 0)
            args.AddRange(_options.ExtraArguments);
    }
 
    /// <summary>
    /// Возвращает пару «селектор формата — правило сортировки».
    ///
    /// Раньше здесь были жёсткие фильтры вида bestvideo[height&lt;=1080]+bestaudio.
    /// Они ломаются, когда player_client отдаёт урезанный набор форматов:
    /// подходящего просто нет, и yt-dlp падает с «Requested format is not
    /// available» вместо того, чтобы взять ближайший.
    ///
    /// Сортировка через -S работает иначе: селектор bv*+ba/b совпадает всегда,
    /// а -S res:720 лишь задаёт предпочтение. Если ролик доступен только
    /// в 480p, скачается 480p, а не ошибка.
    /// </summary>
    private static (string Format, string? Sort) BuildFormatSelector(QualityPreset quality) => quality switch
    {
        // ext:mp4:m4a — предпочитаем контейнеры, которые ffmpeg склеит без
        // перекодирования. Это предпочтение, а не требование.
        QualityPreset.Best => ("bv*+ba/b", "ext:mp4:m4a"),
        QualityPreset.P1080 => ("bv*+ba/b", "res:1080,ext:mp4:m4a"),
        QualityPreset.P720 => ("bv*+ba/b", "res:720,ext:mp4:m4a"),
        QualityPreset.P480 => ("bv*+ba/b", "res:480,ext:mp4:m4a"),
        QualityPreset.AudioMp3 => ("ba/b", "ext:m4a"),
        _ => ("bv*+ba/b", "ext:mp4:m4a")
    };
 
    private static VideoInfo ParseInfo(string json, string stderr)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new YtDlpException(Describe(stderr, "Не удалось разобрать ответ yt-dlp."));
        }
 
        using (document)
        {
            var root = document.RootElement;
 
            // Если ссылка всё-таки оказалась плейлистом, -J вернёт объект с entries.
            if (root.TryGetProperty("entries", out var entries) &&
                entries.ValueKind == JsonValueKind.Array &&
                entries.GetArrayLength() > 0)
            {
                root = entries[0];
            }
 
            var info = new VideoInfo
            {
                Id = GetString(root, "id") ?? "",
                Title = GetString(root, "title") ?? "Без названия",
                Uploader = GetString(root, "uploader") ?? GetString(root, "channel"),
                ThumbnailUrl = GetString(root, "thumbnail"),
                DurationSeconds = (int)(GetDouble(root, "duration") ?? 0),
                IsLive = root.TryGetProperty("is_live", out var live) &&
                         live.ValueKind == JsonValueKind.True
            };
 
            info.MaxHeight = ExtractMaxHeight(root);
            return info;
        }
    }
 
    private static int ExtractMaxHeight(JsonElement root)
    {
        var max = 0;
 
        if (root.TryGetProperty("formats", out var formats) && formats.ValueKind == JsonValueKind.Array)
        {
            foreach (var format in formats.EnumerateArray())
            {
                if (format.TryGetProperty("height", out var height) &&
                    height.ValueKind == JsonValueKind.Number &&
                    height.TryGetInt32(out var value))
                {
                    max = Math.Max(max, value);
                }
            }
        }
 
        if (max == 0 && root.TryGetProperty("height", out var single) &&
            single.ValueKind == JsonValueKind.Number && single.TryGetInt32(out var fallback))
        {
            max = fallback;
        }
 
        return max;
    }
 
    /// <summary>
    /// Угадывать итоговое имя файла бессмысленно: yt-dlp качает во временные
    /// .f137.mp4 / .f251.webm, потом склеивает их через ffmpeg и переименовывает.
    /// Надёжнее взять то, что реально осталось в папке задачи.
    /// </summary>
    private static string FindResultFile(string directory)
    {
        var candidates = Directory.EnumerateFiles(directory)
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                return !name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".temp", StringComparison.OrdinalIgnoreCase);
            })
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.Length)
            .ToList();
 
        if (candidates.Count == 0)
            throw new YtDlpException("Скачивание завершилось, но файл в папке задачи не найден.");
 
        return candidates[0].FullName;
    }
 
    /// <summary>
    /// Сообщения yt-dlp длинные и техничные. Вытаскиваем последнюю строку ERROR:
    /// — она обычно содержит суть («Video unavailable», «ffmpeg not found»).
    /// </summary>
    private static string Describe(string stderr, string fallback)
    {
        if (string.IsNullOrWhiteSpace(stderr))
            return fallback;
 
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
 
        var message =
            lines.LastOrDefault(line => line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
                ?.Substring("ERROR:".Length).Trim()
            ?? lines.LastOrDefault(line => line.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase))
            ?? lines.LastOrDefault();
 
        if (string.IsNullOrWhiteSpace(message))
            return fallback;

        var hint = Explain(stderr);
        if (hint is not null)
            return hint;

        return message.Length > 400 ? message[..400] + "…" : message;
    }

    /// <summary>
    /// Типовые ошибки, у которых сообщение yt-dlp ничего не говорит человеку
    /// без опыта. Возвращает понятное объяснение или null.
    /// </summary>
    private static string? Explain(string stderr)
    {
        bool Has(string text) => stderr.Contains(text, StringComparison.OrdinalIgnoreCase);

        if (Has("[Instagram]") &&
            (Has("empty media response") || Has("login required") || Has("rate-limit") ||
             Has("Requested content is not available") || Has("--cookies")))
        {
            return "Instagram не отдаёт этот ролик без входа в аккаунт. Нужны cookies Instagram: " +
                   "задайте YtDlp:CookiesFromBrowser (локально) или положите cookies.txt в YtDlp:CookiesFile (на сервере).";
        }

        if (Has("[Instagram]") && Has("No video formats found"))
            return "В этом посте Instagram нет видео — только фото.";

        if (Has("Sign in to confirm") || Has("not a bot"))
        {
            return "YouTube требует подтвердить, что вы не бот. Нужны cookies YouTube " +
                   "(YtDlp:CookiesFile или YtDlp:CookiesFromBrowser) или другой IP/прокси.";
        }

        if (Has("UNEXPECTED_EOF_WHILE_READING") || Has("Connection reset") ||
            Has("timed out") || Has("Unable to download webpage") || Has("getaddrinfo failed") ||
            Has("Failed to resolve"))
        {
            return "Сервер не может подключиться к сайту — похоже на блокировку на уровне сети. " +
                   "Задайте прокси в YtDlp:Proxy (например socks5://127.0.0.1:1080).";
        }

        if (Has("Private video") || Has("This video is private"))
            return "Видео приватное.";

        if (Has("Video unavailable") || Has("This video is not available"))
            return "Видео недоступно: удалено или заблокировано в регионе сервера.";

        if (Has("ffmpeg") && (Has("not found") || Has("not installed")))
            return "Не найден ffmpeg — он нужен для склейки видео со звуком и для MP3. Проверьте YtDlp:FfmpegPath.";

        if (Has("No supported JavaScript runtime") || Has("n challenge solving failed"))
        {
            return "yt-dlp не смог решить JS-челлендж YouTube: не найден deno. " +
                   "Установите deno или укажите путь в YtDlp:JsRuntimes (\"deno:C:/path/deno.exe\").";
        }

        return null;
    }
 
    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
 
    private static double? GetDouble(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;
}
 
public sealed class YtDlpException(string message) : Exception(message);
