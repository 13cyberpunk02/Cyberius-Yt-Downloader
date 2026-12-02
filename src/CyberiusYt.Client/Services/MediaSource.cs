namespace CyberiusYt.Client.Services;

/// <summary>Откуда ссылка — для подписи на форме и в карточке задачи.</summary>
public enum MediaSourceKind
{
    Unknown,
    YouTube,
    Shorts,
    Instagram
}

public static class MediaSource
{
    public static MediaSourceKind Detect(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return MediaSourceKind.Unknown;

        var host = uri.Host.ToLowerInvariant();

        if (host == "instagram.com" || host.EndsWith(".instagram.com"))
            return MediaSourceKind.Instagram;

        if (host == "youtu.be" || host == "youtube.com" || host.EndsWith(".youtube.com"))
            return uri.AbsolutePath.StartsWith("/shorts/", StringComparison.OrdinalIgnoreCase)
                ? MediaSourceKind.Shorts
                : MediaSourceKind.YouTube;

        return MediaSourceKind.Unknown;
    }

    public static string DisplayName(this MediaSourceKind kind) => kind switch
    {
        MediaSourceKind.YouTube => "YouTube",
        MediaSourceKind.Shorts => "YouTube Shorts",
        MediaSourceKind.Instagram => "Instagram",
        _ => "Ссылка"
    };

    /// <summary>CSS-модификатор: у каждого источника свой цвет метки.</summary>
    public static string CssClass(this MediaSourceKind kind) => kind switch
    {
        MediaSourceKind.YouTube or MediaSourceKind.Shorts => "src--yt",
        MediaSourceKind.Instagram => "src--ig",
        _ => "src--other"
    };
}
