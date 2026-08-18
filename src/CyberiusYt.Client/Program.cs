using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using CyberiusYt.Client;
using CyberiusYt.Client.Services;
using Solly.UI;
using Solly.UI.Core;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var apiBaseUrl = builder.Configuration["ApiBaseUrl"];
var baseAddress = string.IsNullOrWhiteSpace(apiBaseUrl)
    ? builder.HostEnvironment.BaseAddress
    : apiBaseUrl;

builder.Services.AddSingleton(_ => new HttpClient { BaseAddress = new Uri(baseAddress) });
builder.Services.AddSingleton<DownloadApi>();
builder.Services.AddSingleton<JobHub>();
 
builder.Services.AddSollyUI(options =>
{
    options.Theme = "dark";
    options.Palette = SPalette.Violet;
});

await builder.Build().RunAsync();