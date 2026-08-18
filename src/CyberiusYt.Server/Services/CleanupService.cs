using CyberiusYt.Server.Configuration;
using Microsoft.Extensions.Options;

namespace CyberiusYt.Server.Services;

/// <summary>
/// Скачанные файлы никто не удаляет за нас. Без уборщика диск забивается
/// за пару дней активного использования, а после падения процесса на месте
/// остаются недокачанные .part-файлы.
/// </summary>
public sealed class CleanupService(
    JobStore store,
    IOptions<YtDlpOptions> options,
    ILogger<CleanupService> logger) : BackgroundService
{
    private readonly YtDlpOptions _options = options.Value;
 
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // При старте сносим всё, что осталось от прошлого запуска:
        // задачи живут в памяти, так что эти папки уже осиротели.
        PurgeOrphanDirectories();
 
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, _options.CleanupIntervalMinutes)));
 
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var threshold = DateTimeOffset.UtcNow.AddHours(-Math.Max(1, _options.RetentionHours));
 
                foreach (var job in store.FinishedBefore(threshold))
                {
                    await store.RemoveAsync(job.Id);
                    logger.LogInformation("Задача {JobId} удалена по сроку хранения", job.Id);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Ошибка при уборке");
            }
        }
    }
 
    private void PurgeOrphanDirectories()
    {
        var root = _options.ResolveWorkRoot();
 
        try
        {
            Directory.CreateDirectory(root);
 
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось очистить рабочую папку {Root}", root);
        }
    }
}
