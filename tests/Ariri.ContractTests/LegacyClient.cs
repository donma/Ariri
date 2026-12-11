using System.Text.Json;
using Ariri.Api.Legacy;

namespace Ariri.ContractTests;

/// <summary>Helpers that reproduce the legacy wire format independently of the implementation.</summary>
public static class LegacyClient
{
    // LegacySign.ToMd5 already appends "no2don"; do not add it again here.
    public static string Md5(string input) => input.ToMd5();

    public static string DataSign(string table, string group, string id, string hashToken = "TATAKOSAN") =>
        Md5(table + group + id + "," + hashToken);

    public static string TableSign(string table, string hashToken = "TATAKOSAN") =>
        Md5(table + "," + hashToken);

    public static async Task<(int Status, string Body, string ContentType)> PostAsync(
        HttpClient client,
        string path,
        object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(path, content);
        var body = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, body, response.Content.Headers.ContentType?.ToString() ?? string.Empty);
    }

    public static async Task<(int Status, string Body)> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}