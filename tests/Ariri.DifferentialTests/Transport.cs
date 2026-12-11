using System.Text;

namespace Ariri.DifferentialTests;

/// <summary>
/// Minimal transport that sends the same bytes to both servers and returns the raw response bytes, so
/// differences are reported as concrete diffs instead of loose assertions.
/// </summary>
public static class Transport
{
    public static async Task<Captured> SendAsync(
        HttpClient client,
        string method,
        string path,
        string? body = null,
        string contentType = "application/json; charset=utf-8")
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        using var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsByteArrayAsync();
        var text = Encoding.UTF8.GetString(raw);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers)
        {
            headers[header.Key] = string.Join(",", header.Value);
        }

        foreach (var header in response.Content.Headers)
        {
            headers[header.Key] = string.Join(",", header.Value);
        }

        return new Captured(
            (int)response.StatusCode,
            text,
            headers,
            response.Content.Headers.ContentType?.ToString() ?? string.Empty);
    }
}

/// <summary>A recorded request/response pair, independent of the transport used to obtain it.</summary>
public sealed record Captured(int Status, string Body, IReadOnlyDictionary<string, string> Headers, string ContentType)
{
    public string Describe() => $"status={Status}; content-type={ContentType}; body={Body}";
}
