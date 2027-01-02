using BookMapper.Api.Admin;
using BookMapper.Api.Data;
using BookMapper.Api.Endpoints;
using BookMapper.Api.Library;
using BookMapper.Api.Lookup;
using BookMapper.Api.Storage;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// Render (and most container hosts) tell the app which port to listen on.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

var connectionString = ConnectionStrings.Normalize(config.GetConnectionString("Default"));
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

builder.Services.AddAuthorization();
builder.Services
    .AddIdentityApiEndpoints<AppUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 8;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequireUppercase = false;
    })
    .AddEntityFrameworkStores<AppDbContext>();

// Bearer tokens suit both clients: the iOS app keeps them in the Keychain, the web app in local storage.
builder.Services.Configure<BearerTokenOptions>(IdentityConstants.BearerScheme, options =>
{
    options.BearerTokenExpiration = TimeSpan.FromHours(1);
    options.RefreshTokenExpiration = TimeSpan.FromDays(30);
});
builder.Services.AddDataProtection()
    .SetApplicationName("BookMapper")
    .PersistKeysToDbContext<AppDbContext>();

builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
    .AllowAnyHeader()
    .AllowAnyMethod()));

builder.Services.AddBookMapperRateLimits(config);
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<LibraryService>();
builder.Services.AddScoped<IStorageMeter, PostgresStorageMeter>();
builder.Services.AddScoped<StorageGuard>();
builder.Services.Configure<LookupOptions>(config.GetSection("Lookup"));
builder.Services.AddHttpClient<BookLookupService>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(15);
    // Open Library asks clients to identify themselves.
    http.DefaultRequestHeaders.UserAgent.ParseAdd("BookMapper/1.0");
});

// Hosts like Render and Azure terminate HTTPS at a proxy; trust its forwarded client IP and scheme.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseExceptionHandler(errors => errors.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, title) = error switch
    {
        LibraryLimitException e => (StatusCodes.Status422UnprocessableEntity, e.Message),
        LookupUnavailableException e => (StatusCodes.Status503ServiceUnavailable, e.Message),
        StorageFullException e => (StatusCodes.Status507InsufficientStorage, e.Message),
        _ => (StatusCodes.Status500InternalServerError, "Something went wrong."),
    };
    context.Response.StatusCode = status;
    await Results.Problem(title: title, statusCode: status).ExecuteAsync(context);
}));
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseDemoAccountGuard();
app.UseRateLimiter();
app.UseMiddleware<RegistrationGate>();

app.MapOpenApi();
app.MapBookMapperApi();

if (config.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    // Made up front so nobody can register its email with a password of their own.
    await DemoAccountEndpoints.EnsureExistsAsync(scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>());
}

// "accounts ..." runs a housekeeping command instead of the server. See Admin/AccountCommands.
if (args is [AccountCommands.Name, .. var commandArgs])
{
    using var scope = app.Services.CreateScope();
    return await AccountCommands.RunAsync(commandArgs, scope.ServiceProvider.GetRequiredService<AppDbContext>(), Console.Out);
}

await app.RunAsync();
return 0;

public partial class Program;
