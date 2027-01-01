using BookMapper.Web;
using BookMapper.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// The API lives on its own host; its address comes from wwwroot/appsettings*.json.
var apiBase = builder.Configuration["ApiBaseUrl"];
if (string.IsNullOrWhiteSpace(apiBase)) throw new InvalidOperationException("Set ApiBaseUrl in wwwroot/appsettings.json.");
var apiUri = new Uri(apiBase.TrimEnd('/') + "/");
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = apiUri });

builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<AuthenticationStateProvider>(sp => sp.GetRequiredService<AuthService>());
builder.Services.AddScoped<ApiClient>();

var host = builder.Build();

// The free API host sleeps when idle. Wake it now, while the visitor is still reading the page,
// so the first real request doesn't wait on a cold start. Failures don't matter here.
_ = new HttpClient { BaseAddress = apiUri }.GetAsync("health").ContinueWith(_ => { });

await host.RunAsync();
