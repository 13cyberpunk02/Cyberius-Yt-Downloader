using System.Net.Http.Json;
using CyberiusYt.Shared;

namespace CyberiusYt.Client.Services;

/// <summary>Ошибка, которую уже можно показать человеку без перевода.</summary>
public sealed class ApiException(string message) : Exception(message);
 
public sealed class DownloadApi(HttpClient http)
{
    public async Task<DownloadJob> StartAsync(string url, QualityPreset quality, CancellationToken ct = default)
    {
        var request = new StartDownloadRequest { Url = url, Quality = quality };
        var response = await http.PostAsJsonAsync("api/jobs", request, ct);
        await EnsureOkAsync(response, ct);
 
        return await response.Content.ReadFromJsonAsync<DownloadJob>(ct)
               ?? throw new ApiException("Сервер вернул пустой ответ.");
    }
 
    public async Task<IReadOnlyList<DownloadJob>> ListAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<DownloadJob>>("api/jobs", ct) ?? [];
 
    public async Task CancelAsync(Guid id, CancellationToken ct = default)
    {
        var response = await http.PostAsync($"api/jobs/{id}/cancel", content: null, ct);
        await EnsureOkAsync(response, ct);
    }
 
    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var response = await http.DeleteAsync($"api/jobs/{id}", ct);
        await EnsureOkAsync(response, ct);
    }
 
    /// <summary>
    /// Ссылка на файл. Отдаём её обычным &lt;a download&gt;, а не через HttpClient:
    /// иначе гигабайтный ролик приедет в память браузера целиком, прежде чем
    /// попадёт на диск.
    /// </summary>
    public string FileUrl(Guid id) => new Uri(http.BaseAddress!, $"api/jobs/{id}/file").ToString();
 
    private static async Task EnsureOkAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;
 
        string? detail = null;
        try
        {
            detail = (await response.Content.ReadFromJsonAsync<ApiError>(ct))?.Detail;
        }
        catch
        {
            // Тело не в нашем формате — покажем общий текст ниже.
        }
 
        throw new ApiException(string.IsNullOrWhiteSpace(detail)
            ? $"Сервер ответил {(int)response.StatusCode}."
            : detail);
    }
}
