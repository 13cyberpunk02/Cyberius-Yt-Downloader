using CyberiusYt.Shared;
using Microsoft.AspNetCore.SignalR.Client;

namespace CyberiusYt.Client.Services;

/// <summary>
/// Держит подключение к серверу и локальную копию списка задач.
/// Регистрируется как Singleton: соединение одно на всё приложение,
/// переход между страницами его не рвёт.
/// </summary>
public sealed class JobHub(HttpClient http) : IAsyncDisposable
{
    private readonly Dictionary<Guid, DownloadJob> _jobs = [];
    private HubConnection? _connection;
    private Task? _starting;
 
    /// <summary>Срабатывает на любое изменение списка или состояния связи.</summary>
    public event Action? Changed;
 
    public bool IsConnected => _connection?.State == HubConnectionState.Connected;
 
    /// <summary>
    /// Текст последней ошибки подключения. Страницы показывают его баннером
    /// вместо того, чтобы падать: недоступный хаб — это повод сообщить
    /// человеку, а не уронить весь компонент.
    /// </summary>
    public string? ConnectionError { get; private set; }
 
    /// <summary>Адрес хаба — пригодится в сообщении об ошибке, чтобы было видно, куда стучались.</summary>
    public Uri HubUrl => new(http.BaseAddress!, "hubs/downloads");
 
    public IReadOnlyList<DownloadJob> Jobs =>
        _jobs.Values.OrderByDescending(job => job.CreatedAt).ToList();
 
    public IReadOnlyList<DownloadJob> Active =>
        Jobs.Where(job => job.IsActive).ToList();
 
    public Task EnsureConnectedAsync() => _starting ??= ConnectAsync();
 
    /// <summary>Повторная попытка после неудачи — по кнопке в интерфейсе.</summary>
    public Task RetryAsync()
    {
        _starting = null;
        ConnectionError = null;
        return EnsureConnectedAsync();
    }
 
    private async Task ConnectAsync()
    {
        try
        {
            _connection = new HubConnectionBuilder()
                .WithUrl(HubUrl)
                .WithAutomaticReconnect()
                .Build();
 
            _connection.On<DownloadJob>("JobUpdated", job =>
            {
                _jobs[job.Id] = job;
                Changed?.Invoke();
            });
 
            _connection.On<Guid>("JobRemoved", id =>
            {
                _jobs.Remove(id);
                Changed?.Invoke();
            });
 
            // Пока идёт переподключение, интерфейс должен показывать это честно.
            _connection.Reconnecting += _ =>
            {
                Changed?.Invoke();
                return Task.CompletedTask;
            };
 
            // После обрыва локальная копия могла отстать — забираем состояние заново.
            _connection.Reconnected += async _ => await LoadSnapshotAsync();
 
            _connection.Closed += error =>
            {
                ConnectionError = error?.Message;
                _starting = null;
                Changed?.Invoke();
                return Task.CompletedTask;
            };
 
            await _connection.StartAsync();
 
            ConnectionError = null;
            await LoadSnapshotAsync();
        }
        catch (Exception ex)
        {
            // Раньше исключение улетало из OnInitializedAsync и роняло страницу,
            // а закешированный _starting не давал повторить попытку.
            ConnectionError = ex.Message;
            _starting = null;
            Changed?.Invoke();
        }
    }
 
    private async Task LoadSnapshotAsync()
    {
        if (_connection is null)
            return;
 
        var snapshot = await _connection.InvokeAsync<List<DownloadJob>>("GetSnapshot");
 
        _jobs.Clear();
        foreach (var job in snapshot)
            _jobs[job.Id] = job;
 
        Changed?.Invoke();
    }
 
    /// <summary>
    /// Оптимистично кладём только что созданную задачу в список, не дожидаясь
    /// события от хаба — иначе после нажатия кнопки экран секунду выглядит так,
    /// будто ничего не произошло.
    /// </summary>
    public void Track(DownloadJob job)
    {
        _jobs[job.Id] = job;
        Changed?.Invoke();
    }
 
    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
            await _connection.DisposeAsync();
    }
}

