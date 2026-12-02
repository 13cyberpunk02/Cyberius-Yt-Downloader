using CyberiusYt.Server.Configuration;
using CyberiusYt.Shared;
using Microsoft.Extensions.Options;

namespace CyberiusYt.Server.Services;

/// <summary>
/// Разбирает очередь задач. Параллелизм задаётся MaxConcurrentDownloads —
/// без него десяток одновременных 4K-скачиваний забивает диск и канал.
/// </summary>
public sealed class DownloadWorker(
    JobStore store,
    YtDlpRunner runner,
    UrlValidator validator,
    IOptions<YtDlpOptions> options,
    ILogger<DownloadWorker> logger) : BackgroundService
{
    private readonly YtDlpOptions _options = options.Value;
 
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var version = await runner.TryGetVersionAsync(stoppingToken);
        if (version is null)
        {
            logger.LogError(
                "yt-dlp не найден по пути '{Path}'. Скачивания будут падать. " +
                "Укажите YtDlp:ExecutablePath в appsettings.json или положите бинарник в PATH.",
                _options.ExecutablePath);
        }
        else
        {
            logger.LogInformation("yt-dlp {Version}, параллельных загрузок: {Count}",
                version, _options.MaxConcurrentDownloads);
        }
 
        // Проверяем отдельно: без ffmpeg всё выглядит рабочим до самого конца,
        // а падает уже на склейке видео со звуком — с кодом возврата 1.
        var ffmpeg = await runner.TryGetFfmpegVersionAsync(stoppingToken);
        if (ffmpeg is null)
        {
            logger.LogError(
                "ffmpeg не найден{Location}. Всё выше 720p и режим 'только звук' работать не будут: " +
                "YouTube отдаёт видео и аудио раздельными дорожками, их нужно склеивать. " +
                "Установите ffmpeg или укажите папку с ним в YtDlp:FfmpegPath.",
                string.IsNullOrWhiteSpace(_options.FfmpegPath) ? " в PATH" : $" по пути '{_options.FfmpegPath}'");
        }
        else
        {
            logger.LogInformation("{Ffmpeg}", ffmpeg);
        }
 
        // YouTube отдаёт JS-челлендж, который yt-dlp решает внешним рантаймом.
        // Без него извлечение падает с кодом 1 ещё до начала скачивания,
        // и по сообщению это никак не похоже на проблему с окружением.
        var jsRuntime = await runner.TryFindJsRuntimeAsync(stoppingToken);
        if (jsRuntime is null)
        {
            logger.LogWarning(
                "Не найден deno{Location}. Ролики YouTube скачиваться не будут: " +
                "YouTube требует решения JS-челленджа. Поставьте deno в PATH или укажите путь " +
                "в YtDlp:JsRuntimes, например \"deno:C:/tools/deno.exe\".",
                string.IsNullOrWhiteSpace(_options.JsRuntimes) ? " в PATH" : $" ('{_options.JsRuntimes}')");
        }
        else
        {
            logger.LogInformation("JS-рантайм: {Runtime}", jsRuntime);
        }
 
        var workers = Enumerable
            .Range(0, Math.Max(1, _options.MaxConcurrentDownloads))
            .Select(index => RunLoopAsync(index, stoppingToken));
 
        await Task.WhenAll(workers);
    }
 
    private async Task RunLoopAsync(int workerIndex, CancellationToken stoppingToken)
    {
        await foreach (var jobId in store.Queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessAsync(jobId, stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Воркер {Index}: необработанная ошибка на задаче {JobId}", workerIndex, jobId);
            }
        }
    }
 
    private async Task ProcessAsync(Guid jobId, CancellationToken stoppingToken)
    {
        var job = store.Find(jobId);
        if (job is null)
            return;
 
        // Отмена возможна и до старта — тогда задача уже помечена, делать нечего.
        var jobToken = store.TokenFor(jobId);
        if (jobToken.IsCancellationRequested)
        {
            await MarkCancelledAsync(jobId);
            return;
        }
 
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, jobToken);
        var ct = linked.Token;
 
        if (!validator.TryNormalize(job.Url, out var uri, out var validationError) || uri is null)
        {
            await FailAsync(jobId, validationError ?? "Некорректная ссылка.");
            return;
        }
 
        var directory = store.DirectoryFor(jobId);
 
        try
        {
            // Метаданные могли уже приехать с клиента при предпросмотре.
            if (string.IsNullOrEmpty(job.Title))
            {
                await store.UpdateAsync(jobId, j => j.Status = JobStatus.FetchingInfo, force: true);
 
                var info = await runner.ProbeAsync(uri, ct);
                await store.UpdateAsync(jobId, j =>
                {
                    j.Title = info.Title;
                    j.ThumbnailUrl = info.ThumbnailUrl;
                }, force: true);
            }
 
            await store.UpdateAsync(jobId, j =>
            {
                j.Status = JobStatus.Downloading;
                j.Percent = 0;
            }, force: true);
 
            var path = await runner.DownloadAsync(
                uri,
                job.Quality,
                directory,
                // Колбэки вызываются из потока, который читает stdout процесса.
                // Блокировать его ожиданием SignalR нельзя — иначе пайп встанет
                // и прогресс начнёт отставать от реального скачивания.
                onProgress: snapshot => _ = store.UpdateAsync(jobId, j =>
                {
                    if (j.Status == JobStatus.Downloading)
                    {
                        j.Percent = snapshot.Percent;
                        j.Speed = snapshot.Speed;
                        j.Eta = snapshot.Eta;
                        j.TotalSize = snapshot.TotalSize;
                    }
                }),
                onPostProcessing: () => _ = store.UpdateAsync(jobId, j =>
                {
                    if (j.Status == JobStatus.Downloading)
                    {
                        j.Status = JobStatus.Processing;
                        j.Percent = 100;
                        j.Speed = null;
                        j.Eta = null;
                    }
                }, force: true),
                ct);
 
            var file = new FileInfo(path);
 
            await store.UpdateAsync(jobId, j =>
            {
                j.Status = JobStatus.Completed;
                j.Percent = 100;
                j.FileName = file.Name;
                j.FileSizeBytes = file.Length;
                j.Speed = null;
                j.Eta = null;
                j.FinishedAt = DateTimeOffset.UtcNow;
            }, force: true);
 
            logger.LogInformation("Задача {JobId} завершена: {File} ({Size} байт)", jobId, file.Name, file.Length);
        }
        catch (OperationCanceledException) when (jobToken.IsCancellationRequested)
        {
            store.DeleteDirectory(jobId);
            await MarkCancelledAsync(jobId);
        }
        catch (YtDlpException ex)
        {
            logger.LogWarning("Задача {JobId} не выполнена: {Message}", jobId, ex.Message);
            store.DeleteDirectory(jobId);
            await FailAsync(jobId, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Задача {JobId} упала", jobId);
            store.DeleteDirectory(jobId);
            await FailAsync(jobId, "Внутренняя ошибка сервера. Подробности в логах.");
        }
    }
 
    private Task MarkCancelledAsync(Guid jobId) =>
        store.UpdateAsync(jobId, j =>
        {
            j.Status = JobStatus.Cancelled;
            j.Speed = null;
            j.Eta = null;
            j.FinishedAt = DateTimeOffset.UtcNow;
        }, force: true);
 
    private Task FailAsync(Guid jobId, string error) =>
        store.UpdateAsync(jobId, j =>
        {
            j.Status = JobStatus.Failed;
            j.Error = error;
            j.Speed = null;
            j.Eta = null;
            j.FinishedAt = DateTimeOffset.UtcNow;
        }, force: true);
}
