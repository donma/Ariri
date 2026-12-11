using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Ariri.LoadTests;

/// <summary>
/// Real API host on an isolated SQLite database. The load tests go through the real HTTP pipeline
/// (routing, model binding, controllers, writer queue, cache), so the measured numbers reflect the
/// product rather than a synthetic shortcut.
/// </summary>
public sealed class LoadFactory : WebApplicationFactory<Program>
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ariri-load", Guid.NewGuid().ToString("N"));

    public string DatabasePath => Path.Combine(_directory, "ariri.db");

    public bool CacheEnabled { get; init; } = true;

    public int ReaderCount { get; init; } = 4;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_directory);
        builder.UseEnvironment("Production");
        builder.UseSetting("Storage:Path", DatabasePath);
        builder.UseSetting("Storage:CreateIfMissing", "true");
        builder.UseSetting("Storage:SingleProcessLock", "false");
        builder.UseSetting("Storage:QuickCheckOnStartup", "false");
        builder.UseSetting("Storage:ReaderCount", ReaderCount.ToString());
        builder.UseSetting("Writer:BatchMaxDelayMs", "2");
        builder.UseSetting("Cache:Enabled", CacheEnabled ? "true" : "false");
        builder.UseSetting("Cache:MaxMemoryMiB", "64");
        builder.UseSetting("Legacy:HashToken", Wire.HashToken);
        builder.UseSetting("Legacy:ClearToken", "token");
    }

    public HttpClient CreateApi() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("http://localhost"),
    });

    public async Task SeedAsync(string table, IEnumerable<(string Group, string Id, string Data)> rows)
    {
        using var client = CreateApi();
        using (var create = await client.PostAsync("/api/Op/CreateTable", Wire.Json(Wire.CreateTable(table))))
        {
            await create.Content.ReadAsStringAsync();
        }

        foreach (var (group, id, data) in rows)
        {
            using var response = await client.PostAsync("/api/Op/Update", Wire.Json(Wire.Update(table, group, id, data)));
            await response.Content.ReadAsStringAsync();
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}