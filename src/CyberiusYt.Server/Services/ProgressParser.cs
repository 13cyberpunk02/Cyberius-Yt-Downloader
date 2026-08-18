using System.Globalization;

namespace CyberiusYt.Server.Services;

public readonly record struct ProgressSnapshot(
    double Percent,
    string? Speed,
    string? Eta,
    string? TotalSize);
 
/// <summary>
/// Разбор строк, которые yt-dlp печатает по нашему --progress-template.
///
/// Шаблон задаётся в YtDlpRunner и выглядит так:
///     download:@P@%(progress._percent_str)s@%(progress._speed_str)s@%(progress._eta_str)s@%(progress._total_bytes_str)s
///
/// Маркер @P@ нужен, чтобы отличать прогресс от остального stdout —
/// yt-dlp пишет туда же служебные строки вида [youtube] Extracting URL.
/// </summary>
public static class ProgressParser
{
    public const string Marker = "@P@";
    private const char Separator = '@';
 
    public static bool TryParse(string? line, out ProgressSnapshot snapshot)
    {
        snapshot = default;
 
        if (string.IsNullOrWhiteSpace(line))
            return false;
 
        var index = line.IndexOf(Marker, StringComparison.Ordinal);
        if (index < 0)
            return false;
 
        var payload = line[(index + Marker.Length)..];
        var parts = payload.Split(Separator);
        if (parts.Length < 4)
            return false;
 
        // На HLS (m3u8, скачивание по фрагментам) точный размер неизвестен:
        // _total_bytes_str приходит как NA, а реальная оценка лежит в
        // _total_bytes_estimate_str. Именно так качаются бывшие трансляции.
        var total = Clean(parts[3]);
        if (total is null && parts.Length >= 5)
        {
            var estimate = Clean(parts[4]);
            if (estimate is not null)
                total = "~" + estimate;
        }
 
        snapshot = new ProgressSnapshot(
            ParsePercent(parts[0]),
            Clean(parts[1]),
            Clean(parts[2]),
            total);
 
        return true;
    }
 
    /// <summary>
    /// Признаки того, что yt-dlp перешёл к постобработке: склейка видео с аудио
    /// или перекодирование в mp3. Прогресса там нет, но статус показать стоит —
    /// на длинном ролике merge занимает десятки секунд, и без индикации
    /// кажется, что приложение зависло на 100%.
    /// </summary>
    public static bool IsPostProcessing(string? line) =>
        line is not null &&
        (line.Contains("[Merger]", StringComparison.Ordinal) ||
         line.Contains("[ExtractAudio]", StringComparison.Ordinal) ||
         line.Contains("[VideoConvertor]", StringComparison.Ordinal) ||
         line.Contains("[FixupM3u8]", StringComparison.Ordinal));
 
    private static double ParsePercent(string raw)
    {
        // Приходит как " 45.3%", иногда "NA" или "Unknown".
        var cleaned = raw.Trim().TrimEnd('%').Trim();
 
        // yt-dlp красит вывод ANSI-кодами, если ему кажется, что он в терминале.
        cleaned = StripAnsi(cleaned);
 
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, 0, 100)
            : -1;
    }
 
    private static string? Clean(string raw)
    {
        var value = StripAnsi(raw).Trim();
        return value is "" or "NA" or "Unknown" or "N/A" ? null : value;
    }
 
    private static string StripAnsi(string input)
    {
        if (!input.Contains('\u001b'))
            return input;
 
        Span<char> buffer = input.Length <= 128 ? stackalloc char[input.Length] : new char[input.Length];
        var written = 0;
        var inEscape = false;
 
        foreach (var ch in input)
        {
            if (inEscape)
            {
                if (char.IsLetter(ch))
                    inEscape = false;
                continue;
            }
 
            if (ch == '\u001b')
            {
                inEscape = true;
                continue;
            }
 
            buffer[written++] = ch;
        }
 
        return new string(buffer[..written]);
    }
}
