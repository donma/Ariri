using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ariri.Api.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Ariri.ContractTests;

/// <summary>
/// Boots the real API against an isolated temporary SQLite file. Every test class gets its own
/// database, so tests never share state and never touch a developer database.
/// </summary>
public sealed class AririFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "ariri-tests",
        Guid.NewGuid().ToString("N"));

    public string DatabasePath => Path.Combine(_directory, "ariri.db");

    public string ClearToken => "token";

    public string HashToken => "TATAKOSAN";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_directory);
        builder.UseEnvironment("Testing");
        builder.UseSetting("Storage:Path", DatabasePath);
        builder.UseSetting("Storage:CreateIfMissing", "true");
        builder.UseSetting("Storage:QuickCheckOnStartup", "true");
        builder.UseSetting("Storage:SingleProcessLock", "true");
        builder.UseSetting("Writer:BatchMaxDelayMs", "0");
        builder.UseSetting("Cache:Enabled", "true");
        builder.UseSetting("Cache:MaxMemoryMiB", "16");
        builder.UseSetting("Legacy:HashToken", HashToken);
        builder.UseSetting("Legacy:ClearToken", ClearToken);
        builder.UseSetting("Legacy:Enabled", "true");
    }

    public HttpClient CreateApi() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
    });

    public Task InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup; the temp folder is disposable.
        }
    }
}
