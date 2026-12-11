using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Ariri.ContractTests;

/// <summary>
/// Small client for <c>/api/cp</c> that behaves like a browser: it keeps the session cookie and echoes
/// the CSRF token on mutations. Deliberately independent of the SPA so the tests exercise the API, not
/// the JavaScript.
/// </summary>
public sealed class ControlPlaneClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public ControlPlaneClient(HttpClient http, bool ownsClient = false)
    {
        _http = http;
        _ownsClient = ownsClient;
    }

    public string? CsrfToken { get; private set; }

    public string? UserName { get; private set; }

    public bool MustChangePassword { get; private set; }

    public async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(
        string path,
        object? payload,
        bool csrf = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            // A POST without a body (e.g. overlap/close) must still be a well-formed JSON request.
            Content = JsonContent.Create(payload ?? new { }, options: _json),
        };

        if (csrf && CsrfToken is not null)
        {
            request.Headers.Add("X-Ariri-CSRF", CsrfToken);
        }

        using var response = await _http.SendAsync(request);
        return (response.StatusCode, await ReadJsonAsync(response));
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string path)
    {
        using var response = await _http.GetAsync(path);
        return (response.StatusCode, await ReadJsonAsync(response));
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> DeleteAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, path);
        if (CsrfToken is not null)
        {
            request.Headers.Add("X-Ariri-CSRF", CsrfToken);
        }

        using var response = await _http.SendAsync(request);
        return (response.StatusCode, await ReadJsonAsync(response));
    }

    public async Task<HttpStatusCode> LoginAsync(string userName = "admin", string password = "root")
    {
        var (status, body) = await PostAsync("/api/cp/auth/login", new { userName, password }, csrf: false);
        if (status == HttpStatusCode.OK)
        {
            Adopt(body);
        }

        return status;
    }

    /// <summary>Takes over the CSRF token and identity from a login or /me response.</summary>
    public void Adopt(JsonElement body)
    {
        CsrfToken = body.GetProperty("csrfToken").GetString();
        UserName = body.GetProperty("userName").GetString();
        MustChangePassword = body.GetProperty("mustChangePassword").GetBoolean();
    }

    /// <summary>Logs in and completes the forced password change, returning a usable session.</summary>
    public async Task LoginAndChangePasswordAsync(string newPassword = "NewPassw0rd!")
    {
        var status = await LoginAsync();
        if (status != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Login failed with {status}.");
        }

        if (!MustChangePassword)
        {
            return;
        }

        var (changed, body) = await PostAsync(
            "/api/cp/auth/password",
            new { currentPassword = "root", newPassword });
        if (changed != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Password change failed with {changed}: {body}");
        }

        // Refresh /me so MustChangePassword reflects the server's state.
        var (_, me) = await GetAsync("/api/cp/auth/me");
        Adopt(me);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Non-JSON bodies (plain text / HTML) are surfaced as a JSON string so tests can assert on them.
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(text));
            return document.RootElement.Clone();
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }
}