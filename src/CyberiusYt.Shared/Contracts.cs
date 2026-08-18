using System.Text.Json.Serialization;

namespace CyberiusYt.Shared;

/// <summary>Жизненный цикл задачи скачивания.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JobStatus>))]
public enum JobStatus
{
    Queued,
    FetchingInfo,
    Downloading,
    Processing,
    Completed,
    Failed,
    Cancelled
}

/// <summary>Пресеты качества. Маппятся в -f селектор на сервере.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QualityPreset>))]
public enum QualityPreset
{
    Best,
    P1080,
    P720,
    P480,
    AudioMp3
}

/// <summary>Метаданные ролика, полученные через `yt-dlp -J`.</summary>
public sealed class VideoInfo
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Uploader { get; set; }
    public string? ThumbnailUrl { get; set; }
    public int DurationSeconds { get; set; }
    public bool IsLive { get; set; }

    /// <summary>Максимальная доступная высота кадра — чтобы не предлагать 1080p там, где его нет.</summary>
    public int MaxHeight { get; set; }

    public string DurationText => DurationSeconds <= 0
        ? "—"
        : TimeSpan.FromSeconds(DurationSeconds).ToString(DurationSeconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
}

/// <summary>Задача скачивания. Один и тот же объект летит в SignalR и в REST.</summary>
public sealed class DownloadJob
{
    public Guid Id { get; set; }
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string? ThumbnailUrl { get; set; }
    public QualityPreset Quality { get; set; }
    public JobStatus Status { get; set; }

    /// <summary>0–100. -1, если yt-dlp не смог посчитать (например, поток без Content-Length).</summary>
    public double Percent { get; set; }

    public string? Speed { get; set; }
    public string? Eta { get; set; }
    public string? TotalSize { get; set; }

    public string? FileName { get; set; }
    public long FileSizeBytes { get; set; }
    public string? Error { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }

    public bool IsActive => Status is JobStatus.Queued or JobStatus.FetchingInfo
        or JobStatus.Downloading or JobStatus.Processing;

    public bool CanDownload => Status == JobStatus.Completed && !string.IsNullOrEmpty(FileName);
}

public sealed class StartDownloadRequest
{
    public string Url { get; set; } = "";
    public QualityPreset Quality { get; set; } = QualityPreset.Best;
}

public sealed class ProbeRequest
{
    public string Url { get; set; } = "";
}

/// <summary>Единый формат ошибки для всех эндпоинтов — клиент показывает Detail в тосте.</summary>
public sealed class ApiError
{
    public string Detail { get; set; } = "";

    public ApiError() { }
    public ApiError(string detail) => Detail = detail;
}

public static class QualityPresetExtensions
{
    public static string ToDisplayName(this QualityPreset preset) => preset switch
    {
        QualityPreset.Best => "Максимальное",
        QualityPreset.P1080 => "1080p",
        QualityPreset.P720 => "720p",
        QualityPreset.P480 => "480p",
        QualityPreset.AudioMp3 => "Только звук (MP3)",
        _ => preset.ToString()
    };

    /// <summary>Минимальная высота исходника, при которой пресет вообще имеет смысл показывать.</summary>
    public static int RequiredHeight(this QualityPreset preset) => preset switch
    {
        QualityPreset.P1080 => 1080,
        QualityPreset.P720 => 720,
        QualityPreset.P480 => 480,
        _ => 0
    };
}