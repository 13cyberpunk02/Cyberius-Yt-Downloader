using System.Text.Json.Serialization;
using CyberiusYt.Server.Configuration;
using CyberiusYt.Server.Endpoints;
using CyberiusYt.Server.Hubs;
using CyberiusYt.Server.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<YtDlpOptions>(builder.Configuration.GetSection(YtDlpOptions.SectionName));
 
builder.Services.AddSingleton<UrlValidator>();
builder.Services.AddSingleton<YtDlpRunner>();
builder.Services.AddSingleton<JobStore>();
builder.Services.AddHostedService<DownloadWorker>();
builder.Services.AddHostedService<CleanupService>();
 
builder.Services.AddSignalR();

// enum'ы ездят строками, чтобы клиент и сервер не расходились при вставке
// нового значения в середину перечисления.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
 
const string ClientCorsPolicy = "client";
builder.Services.AddCors(options =>
{
    options.AddPolicy(ClientCorsPolicy, policy => policy
        .WithOrigins(
            builder.Configuration.GetSection("ClientOrigins").Get<string[]>()
            ?? ["https://localhost:6002", "http://localhost:6002"])
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials());
});

builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors(ClientCorsPolicy);
app.UseBlazorFrameworkFiles();
app.UseStaticFiles();


app.MapApi();
app.MapHub<DownloadHub>("/hubs/downloads");
app.MapFallbackToFile("index.html");

app.Run();