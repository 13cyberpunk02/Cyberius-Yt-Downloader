namespace CyberiusYt.Server.Configuration;

public sealed class YtDlpOptions
{
    public const string SectionName = "YtDlp";
 
    /// <summary>Путь к бинарнику yt-dlp. "yt-dlp" — если он лежит в PATH.</summary>
    public string ExecutablePath { get; set; } = "yt-dlp";
 
    /// <summary>Путь к ffmpeg. Пустая строка — yt-dlp ищет его сам в PATH.</summary>
    public string FfmpegPath { get; set; } = "";
 
    /// <summary>Корень, куда складываются папки задач. Каждая задача — своя подпапка по Guid.</summary>
    public string WorkRoot { get; set; } = "";
 
    /// <summary>Сколько скачиваний крутится параллельно.</summary>
    public int MaxConcurrentDownloads { get; set; } = 2;
 
    /// <summary>Потолок на одну задачу. yt-dlp прибивается по таймауту.</summary>
    public int DownloadTimeoutMinutes { get; set; } = 45;
 
    /// <summary>Таймаут на получение метаданных (`yt-dlp -J`).</summary>
    public int ProbeTimeoutSeconds { get; set; } = 60;
 
    /// <summary>Через сколько часов после завершения файлы задачи удаляются.</summary>
    public int RetentionHours { get; set; } = 6;
 
    /// <summary>Как часто крутится уборщик.</summary>
    public int CleanupIntervalMinutes { get; set; } = 15;
 
    /// <summary>
    /// JS-рантайм для челленджей YouTube в синтаксисе --js-runtimes: "deno",
    /// "node" или "deno:C:/tools/deno.exe". Пусто — yt-dlp ищет deno в PATH
    /// (node по умолчанию не используется, даже если установлен).
    /// </summary>
    public string JsRuntimes { get; set; } = "";

    /// <summary>
    /// Прокси для yt-dlp: "http://host:port", "socks5://user:pass@host:port".
    /// Нужен, если YouTube недоступен из сети сервера напрямую.
    /// </summary>
    public string Proxy { get; set; } = "";

    /// <summary>
    /// Маскировка TLS-рукопожатия под браузер (--impersonate), например "chrome".
    /// Нужна для обходчиков DPI вроде ByeDPI: они режут первый пакет соединения,
    /// и с коротким рукопожатием Python-клиента обход не срабатывает, а с
    /// браузерным — срабатывает. Требует сборку yt-dlp с curl_cffi (yt-dlp.exe
    /// и yt-dlp_linux её включают, Python-скрипт yt-dlp — нет).
    /// </summary>
    public string Impersonate { get; set; } = "";

    /// <summary>
    /// Хосты, с которых разрешено качать. Поддомены разрешаются автоматически:
    /// "youtube.com" пропускает и www.youtube.com, и m.youtube.com.
    /// Пустой список = разрешено всё (не делайте так на публичном сервере).
    /// </summary>
    public string[] AllowedHosts { get; set; } =
    [
        "youtube.com",
        "youtu.be",
        "instagram.com"
    ];
 
    /// <summary>Куки файлом в формате Netscape. Единственный вариант на сервере, где браузера нет.</summary>
    public string CookiesFile { get; set; } = "";
 
    /// <summary>
    /// Забирать куки прямо из браузера: "firefox", "chrome", "edge", "brave".
    /// Работает только там, где браузер реально установлен под тем же пользователем,
    /// от которого запущен процесс. Если задано и это, и CookiesFile — приоритет у файла.
    /// </summary>
    public string CookiesFromBrowser { get; set; } = "";
 
    /// <summary>
    /// Аварийный люк: любые дополнительные аргументы yt-dlp одной строкой каждый.
    /// Пригодится, когда YouTube в очередной раз что-то поменяет и обходной
    /// флаг понадобится раньше, чем правка кода.
    /// </summary>
    public string[] ExtraArguments { get; set; } = [];
 
    /// <summary>Ограничение скорости, напр. "5M". Пусто — без лимита.</summary>
    public string RateLimit { get; set; } = "";
 
    public string ResolveWorkRoot() =>
        string.IsNullOrWhiteSpace(WorkRoot)
            ? Path.Combine(Path.GetTempPath(), "ytdlp-jobs")
            : WorkRoot;
}
