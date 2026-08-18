using CyberiusYt.Server.Services;
using CyberiusYt.Shared;
using Microsoft.AspNetCore.SignalR;

namespace CyberiusYt.Server.Hubs;

/// <summary>
/// Канал обновлений. Сервер шлёт два события:
///   JobUpdated(DownloadJob) — создание и любое изменение задачи;
///   JobRemoved(Guid)        — задача удалена вручную или уборщиком.
///
/// Рассылка идёт всем подключённым: это персональный инструмент, задачи
/// не разделены по пользователям. При добавлении аутентификации сюда
/// встают группы по идентификатору пользователя.
/// </summary>
public sealed class DownloadHub(JobStore store) : Hub
{
    /// <summary>
    /// Клиент забирает актуальный список сразу после подключения — иначе
    /// при перезагрузке страницы прогресс уже идущих задач не будет виден
    /// до первого события.
    /// </summary>
    public IReadOnlyList<DownloadJob> GetSnapshot() => store.All();
}
