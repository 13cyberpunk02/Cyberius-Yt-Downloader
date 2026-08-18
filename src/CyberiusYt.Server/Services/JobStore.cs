using System.Collections.Concurrent;
using System.Threading.Channels;
using CyberiusYt.Server.Configuration;
using CyberiusYt.Server.Hubs;
using CyberiusYt.Shared;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace CyberiusYt.Server.Services;

/// <summary>
/// Реестр задач + очередь на выполнение. Всё в памяти: при рестарте сервера
/// история теряется, файлы подчищает CleanupService. Для персонального
/// инструмента этого достаточно; под многопользовательский сценарий сюда
/// встаёт SQLite и привязка задач к пользователю.
/// </summary>
public sealed class JobStore(
    IHubContext<DownloadHub> hub,
    IOptions<YtDlpOptions> options,
    ILogger<JobStore> logger)
{
    private readonly ConcurrentDictionary<Guid, DownloadJob> _jobs = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _cancellations = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastNotified = new();
    private readonly Channel<Guid> _queue = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions
    {
        SingleReader = false,
        SingleWriter = false
    });
 
    private readonly YtDlpOptions _options = options.Value;
 
    /// <summary>Прогресс от yt-dlp сыплется десятками строк в секунду. Клиенту столько не нужно.</summary>
    private static readonly TimeSpan NotifyThrottle = TimeSpan.FromMilliseconds(400);
 
    public ChannelReader<Guid> Queue => _queue.Reader;
 
    public IReadOnlyList<DownloadJob> All() =>
        _jobs.Values.OrderByDescending(job => job.CreatedAt).ToList();
 
    public DownloadJob? Find(Guid id) => _jobs.GetValueOrDefault(id);
 
    public async Task<DownloadJob> EnqueueAsync(DownloadJob job)
    {
        _jobs[job.Id] = job;
        _cancellations[job.Id] = new CancellationTokenSource();
 
        await NotifyAsync(job, force: true);
        await _queue.Writer.WriteAsync(job.Id);
 
        return job;
    }
 
    public CancellationToken TokenFor(Guid id) =>
        _cancellations.TryGetValue(id, out var cts) ? cts.Token : CancellationToken.None;
 
    public bool Cancel(Guid id)
    {
        if (!_jobs.TryGetValue(id, out var job) || !job.IsActive)
            return false;
 
        if (!_cancellations.TryGetValue(id, out var cts))
            return false;
 
        cts.Cancel();
        return true;
    }
 
    /// <summary>Меняет задачу и рассылает обновление. force=true — обойти троттлинг.</summary>
    public async Task UpdateAsync(Guid id, Action<DownloadJob> mutate, bool force = false)
    {
        if (!_jobs.TryGetValue(id, out var job))
            return;
 
        lock (job)
        {
            mutate(job);
        }
 
        await NotifyAsync(job, force);
    }
 
    public async Task<bool> RemoveAsync(Guid id)
    {
        if (!_jobs.TryRemove(id, out var job))
            return false;
 
        if (_cancellations.TryRemove(id, out var cts))
        {
            if (job.IsActive)
                await cts.CancelAsync();
            cts.Dispose();
        }
 
        _lastNotified.TryRemove(id, out _);
        DeleteDirectory(id);
 
        await hub.Clients.All.SendAsync("JobRemoved", id);
        return true;
    }
 
    public string DirectoryFor(Guid id) =>
        Path.Combine(_options.ResolveWorkRoot(), id.ToString("N"));
 
    public void DeleteDirectory(Guid id)
    {
        var path = DirectoryFor(id);
        if (!Directory.Exists(path))
            return;
 
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось удалить папку задачи {Path}", path);
        }
    }
 
    /// <summary>Задачи, завершившиеся раньше указанного момента — кандидаты на уборку.</summary>
    public IReadOnlyList<DownloadJob> FinishedBefore(DateTimeOffset threshold) =>
    [
        .. _jobs.Values
            .Where(job => job is { IsActive: false, FinishedAt: not null } && job.FinishedAt < threshold)
    ];
 
    private async Task NotifyAsync(DownloadJob job, bool force)
    {
        if (!force)
        {
            var last = _lastNotified.GetValueOrDefault(job.Id);
            if (DateTimeOffset.UtcNow - last < NotifyThrottle)
                return;
        }
 
        _lastNotified[job.Id] = DateTimeOffset.UtcNow;
 
        try
        {
            await hub.Clients.All.SendAsync("JobUpdated", job);
        }
        catch (Exception ex)
        {
            // Отвалившийся SignalR не должен ронять скачивание.
            logger.LogDebug(ex, "Не удалось разослать обновление задачи {JobId}", job.Id);
        }
    }
}
