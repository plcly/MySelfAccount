using Microsoft.AspNetCore.Http;
using SelfAccountAPI;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.UseUrls(ResolveUrls());
builder.WebHost.ConfigureKestrel(options =>
{
    // Valid limits from the protocol can produce a large JSON request:
    // 500 mutations * four 65,536-character ciphertext fields plus metadata.
    options.Limits.MaxRequestBodySize = 256L * 1024 * 1024;
});

var dataDirectory = ResolveDataDirectory(
    builder.Environment.ContentRootPath,
    builder.Configuration["Storage:DataDirectory"]);
Directory.CreateDirectory(dataDirectory);

var tokenResult = TokenLoader.LoadOrCreate(dataDirectory);
if (tokenResult.Generated)
{
    Console.WriteLine(
        $"Generated a new sync token at {tokenResult.FilePath}. Read that file to authenticate.");
}

var syncService = new SyncService(Path.Combine(dataDirectory, "sync.db"));
syncService.Initialize();

builder.Services.AddSingleton(syncService);
builder.Services.AddSingleton(new ApiToken(tokenResult.Token));

var app = builder.Build();

app.MapGet(
    "/api/health",
    () => Results.Json(
        new HealthResponse("ok", "SelfAccountAPI", 1),
        JsonDefaults.Options,
        contentType: "application/json; charset=utf-8"));
app.MapPost("/api/sync", SyncEndpoint.HandleAsync);

app.Run();

static string ResolveUrls()
{
    var selfAccountUrls = Environment.GetEnvironmentVariable("SELFACCOUNT_API_URLS");
    if (!string.IsNullOrWhiteSpace(selfAccountUrls))
    {
        return selfAccountUrls;
    }

    var aspNetCoreUrls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
    if (!string.IsNullOrWhiteSpace(aspNetCoreUrls))
    {
        return aspNetCoreUrls;
    }

    return "http://0.0.0.0:5185";
}

static string ResolveDataDirectory(string contentRootPath, string? configuredDirectory)
{
    var environmentDirectory = Environment.GetEnvironmentVariable("SELFACCOUNT_API_DATA_DIR");
    var selectedDirectory = !string.IsNullOrWhiteSpace(environmentDirectory)
        ? environmentDirectory
        : configuredDirectory;

    if (string.IsNullOrWhiteSpace(selectedDirectory))
    {
        selectedDirectory = "data";
    }

    return Path.GetFullPath(
        Path.IsPathRooted(selectedDirectory)
            ? selectedDirectory
            : Path.Combine(contentRootPath, selectedDirectory));
}
