using CyberiusYt.Server.Services;
using CyberiusYt.Shared;

namespace CyberiusYt.Server.Endpoints;

public static class ApiEndpoints
{
    /// <summary>499 Client Closed Request — константы для него в StatusCodes нет.</summary>
    private const int ClientClosedRequest = 499;
 
    public static IEndpointRouteBuilder MapApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");
 
        // Проверка живости для HEALTHCHECK в Dockerfile и для оркестратора.
        // Намеренно вне /api и без обращения к yt-dlp: отвечает на вопрос
        // «процесс жив и слушает порт», а не «внешние зависимости в порядке».
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
 
        // Предпросмотр: название, канал, обложка, максимальная высота кадра.
        // Нужен, чтобы не предлагать 1080p там, где его физически нет.
        api.MapPost("/probe", async (
            ProbeRequest request,
            UrlValidator validator,
            YtDlpRunner runner,
            CancellationToken ct) =>
        {
            if (!validator.TryNormalize(request.Url, out var uri, out var error) || uri is null)
                return Results.BadRequest(new ApiError(error!));
 
            try
            {
                var info = await runner.ProbeAsync(uri, ct);
                return Results.Ok(info);
            }
            catch (YtDlpException ex)
            {
                return Results.BadRequest(new ApiError(ex.Message));
            }
            catch (OperationCanceledException)
            {
                return Results.StatusCode(ClientClosedRequest);
            }
        });
 
        api.MapGet("/jobs", (JobStore store) => Results.Ok(store.All()));
 
        api.MapGet("/jobs/{id:guid}", (Guid id, JobStore store) =>
        {
            var job = store.Find(id);
            return job is null ? Results.NotFound() : Results.Ok(job);
        });
 
        // Ставим задачу в очередь и сразу отдаём её клиенту.
        // Скачивание идёт в фоне — держать HTTP-запрос открытым на всё время
        // нельзя: прокси и балансировщики рвут такие соединения по таймауту.
        api.MapPost("/jobs", async (
            StartDownloadRequest request,
            UrlValidator validator,
            JobStore store) =>
        {
            if (!validator.TryNormalize(request.Url, out var uri, out var error) || uri is null)
                return Results.BadRequest(new ApiError(error!));
 
            var job = new DownloadJob
            {
                Id = Guid.NewGuid(),
                Url = uri.ToString(),
                Quality = request.Quality,
                Status = JobStatus.Queued,
                CreatedAt = DateTimeOffset.UtcNow
            };
 
            await store.EnqueueAsync(job);
            return Results.Created($"/api/jobs/{job.Id}", job);
        });
 
        api.MapPost("/jobs/{id:guid}/cancel", (Guid id, JobStore store) =>
            store.Cancel(id)
                ? Results.NoContent()
                : Results.BadRequest(new ApiError("Задача уже завершена или не найдена.")));
 
        api.MapDelete("/jobs/{id:guid}", async (Guid id, JobStore store) =>
            await store.RemoveAsync(id) ? Results.NoContent() : Results.NotFound());
 
        // Отдача файла. enableRangeProcessing позволяет браузеру докачивать
        // после обрыва и перематывать, если файл открыли в плеере.
        api.MapGet("/jobs/{id:guid}/file", (Guid id, JobStore store) =>
        {
            var job = store.Find(id);
 
            if (job is null)
                return Results.NotFound();
 
            if (!job.CanDownload)
                return Results.BadRequest(new ApiError("Файл ещё не готов."));
 
            var path = Path.Combine(store.DirectoryFor(id), job.FileName!);
 
            if (!File.Exists(path))
                return Results.NotFound(new ApiError("Файл удалён по сроку хранения."));
 
            var contentType = GuessContentType(job.FileName!);
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, useAsync: true);
 
            return Results.File(stream, contentType, job.FileName, enableRangeProcessing: true);
        });
 
        return app;
    }
 
    private static string GuessContentType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".mp4" or ".m4v" => "video/mp4",
            ".webm" => "video/webm",
            ".mkv" => "video/x-matroska",
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".opus" => "audio/opus",
            _ => "application/octet-stream"
        };
}
