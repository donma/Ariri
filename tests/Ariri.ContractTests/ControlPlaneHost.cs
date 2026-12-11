using System.Text.Json;
using Ariri.Api.Legacy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Ariri.ContractTests;

/// <summary>
/// One isolated host per test: its own temporary SQLite file, its own in-memory session table and its
/// own rotation state.
///
/// Sharing a fixture is not an option here. These tests change the admin password and rotate the legacy
/// secrets, both of which are global to a database, so a shared host would make the suite order-dependent.
/// </summary>
public sealed class ControlPlaneHost : IDisposable
{
    private readonly string _directory;
    private readonly WebApplicationFactory<Program> _factory;

    public ControlPlaneHost(Action<IWebHostBuilder>? configure = null)
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "ariri-cp-tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(_directory);
        var databasePath = Path.Combine(_directory, "ariri.db");

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Storage:Path", databasePath);
            builder.UseSetting("Storage:CreateIfMissing", "true");
            builder.UseSetting("Storage:SingleProcessLock", "true");
            builder.UseSetting("Writer:BatchMaxDelayMs", "0");
            builder.UseSetting("Cache:Enabled", "true");
            builder.UseSetting("Cache:MaxMemoryMiB", "16");
            builder.UseSetting("Legacy:Enabled", "true");
            builder.UseSetting("Legacy:HashToken", "TATAKOSAN");
            builder.UseSetting("Legacy:SignatureSalt", "no2don");
            builder.UseSetting("Legacy:ClearToken", "token");

            configure?.Invoke(builder);
        });

        // Force host construction now so configuration errors surface at the call site.
        _factory.CreateClient().Dispose();
        Http = CreateClient();
    }

    /// <summary>Raw client, used for the legacy protocol and for header-level assertions.</summary>
    public HttpClient Http { get; }

    /// <summary>A control-plane client that keeps its own cookie jar.</summary>
    public ControlPlaneClient Client() => new(CreateClient(), ownsClient: true);

    /// <summary>A control-plane client authenticating with a bearer token instead of a session.</summary>
    public ControlPlaneClient ClientWithBearer(string plaintext)
    {
        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", plaintext);
        return new ControlPlaneClient(http, ownsClient: true);
    }

    // ---------------------------------------------------------------- legacy helpers

    public async Task LegacyCreateTableAsync(string table, string hashToken, string salt)
    {
        var sign = (table + "," + hashToken).ToMd5(salt);
        var (_, body, _) = await LegacyClient.PostAsync(Http, "/api/Op/CreateTable", new
        {
            Table = table,
            Sign = sign,
        });

        using var document = JsonDocument.Parse(body);
        Assert.Equal("200", document.RootElement.GetProperty("Code").GetString());
    }

    public async Task<string> LegacyUpsertCodeAsync(
        string hashToken,
        string salt,
        string table,
        string group,
        string id)
    {
        var envelope = await LegacyUpsertAsync(hashToken, salt, table, group, id);
        return envelope.GetProperty("Code").GetString()!;
    }

    public async Task<JsonElement> LegacyUpsertAsync(
        string hashToken,
        string salt,
        string table,
        string group,
        string id)
    {
        var sign = (table + group + id + "," + hashToken).ToMd5(salt);
        var (_, body, _) = await LegacyClient.PostAsync(Http, "/api/Op/Update", new
        {
            Table = table,
            Group = group,
            Id = id,
            Data = "value",
            Sign = sign,
        });

        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    public async Task<string> TextAsync(string path)
    {
        var (_, body) = await LegacyClient.GetAsync(Http, path);
        return body;
    }

    private HttpClient CreateClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
    });

    public void Dispose()
    {
        Http.Dispose();
        _factory.Dispose();

        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort; the temp folder is disposable.
        }
    }
}