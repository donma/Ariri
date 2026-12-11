using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;

namespace Ariri.DifferentialTests;

/// <summary>Hosts the unmodified upstream Tatakosan controllers against the in-memory Azure shim.</summary>
public sealed class ReferenceFactory : WebApplicationFactory<Tatakosan.Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        builder.UseSetting("AllowedHosts", "*");
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        Tatakosan.ReferenceHost.Reset();
        return base.CreateHost(builder);
    }

    public HttpClient CreateApi() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("http://localhost"),
    });
}

/// <summary>Hosts the Ariri legacy surface against an isolated SQLite database.</summary>
public sealed class AririSutFactory : WebApplicationFactory<Program>
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ariri-diff", Guid.NewGuid().ToString("N"));

    public string DatabasePath => Path.Combine(_directory, "ariri.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_directory);
        builder.UseEnvironment("Production");
        builder.UseSetting("Storage:Path", DatabasePath);
        builder.UseSetting("Storage:CreateIfMissing", "true");
        builder.UseSetting("Storage:SingleProcessLock", "false");
        builder.UseSetting("Storage:QuickCheckOnStartup", "true");
        builder.UseSetting("Writer:BatchMaxDelayMs", "0");
        builder.UseSetting("Cache:Enabled", "true");
        builder.UseSetting("Cache:MaxMemoryMiB", "32");
        builder.UseSetting("Legacy:HashToken", "TATAKOSAN");
        builder.UseSetting("Legacy:ClearToken", "token");
        builder.UseSetting("Legacy:UseHttpsRedirection", "false");
    }

    public HttpClient CreateApi() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri("http://localhost"),
    });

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
            // Isolated temp directory; best effort.
        }
    }
}
