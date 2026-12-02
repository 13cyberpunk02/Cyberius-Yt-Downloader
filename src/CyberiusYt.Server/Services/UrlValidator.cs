using CyberiusYt.Server.Configuration;
using Microsoft.Extensions.Options;

namespace CyberiusYt.Server.Services;

/// <summary>
/// yt-dlp поддерживает больше тысячи сайтов, включая произвольные http-адреса.
/// Без белого списка любой желающий превращает ваш сервер в SSRF-прокси,
/// поэтому фильтруем хост до того, как ссылка дойдёт до процесса.
/// </summary>
public sealed class UrlValidator(IOptions<YtDlpOptions> options)
{
    private readonly YtDlpOptions _options = options.Value;
 
    public bool TryNormalize(string? raw, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;
 
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Вставьте ссылку на видео.";
            return false;
        }
 
        raw = raw.Trim();
 
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var parsed))
        {
            error = "Это не похоже на ссылку. Нужен полный адрес, начиная с https://";
            return false;
        }
 
        if (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)
        {
            error = "Поддерживаются только http и https.";
            return false;
        }
 
        if (_options.AllowedHosts.Length > 0)
        {
            if (!IsAllowedHost(parsed.Host))
            {
                error = $"Хост {parsed.Host} не разрешён. Можно качать с: {string.Join(", ", _options.AllowedHosts.Distinct())}";
                return false;
            }
        }

        // Ссылки вида ...&list=... уводят yt-dlp в плейлист целиком.
        // Мы всё равно передаём --no-playlist, но лучше убрать параметр заранее,
        // чтобы в интерфейсе показывался тот ролик, который человек ожидает.
        uri = StripNoiseParams(parsed);
        return true;
    }

    /// <summary>
    /// Точное совпадение или поддомен: "youtube.com" пропускает www./m./music.youtube.com.
    /// Проверяем именно по ".", чтобы evil-youtube.com не прошёл.
    /// </summary>
    private bool IsAllowedHost(string host)
    {
        host = host.TrimEnd('.').ToLowerInvariant();

        return _options.AllowedHosts.Any(allowed =>
        {
            var h = allowed.Trim().TrimEnd('.').ToLowerInvariant();
            return h.Length > 0 && (host == h || host.EndsWith("." + h, StringComparison.Ordinal));
        });
    }

    private static Uri StripNoiseParams(Uri uri)
    {
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (query.Count == 0)
            return uri;

        // YouTube: плейлисты и трекинг из кнопки «Поделиться».
        query.Remove("list");
        query.Remove("index");
        query.Remove("start_radio");
        query.Remove("pp");
        query.Remove("si");
        query.Remove("feature");

        // Instagram: трекинг из кнопки «Поделиться».
        query.Remove("igsh");
        query.Remove("igshid");
        query.Remove("utm_source");
        query.Remove("utm_medium");
 
        var builder = new UriBuilder(uri)
        {
            Query = query.Count > 0 ? query.ToString() : string.Empty
        };
 
        return builder.Uri;
    }
}
