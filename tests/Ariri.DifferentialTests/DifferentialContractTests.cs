using System.Text;
using System.Text.Json;
using Ariri.Api.Legacy;
using Xunit;
using Xunit.Abstractions;

namespace Ariri.DifferentialTests;

/// <summary>
/// Golden-master differential gate.
///
/// Both servers receive byte-identical request bodies. The reference server is the *unmodified*
/// upstream Tatakosan controller/model/signing source (commit 416c7c8) running against an in-memory
/// stand-in for Azure Table. Therefore any difference here is a real contract difference, not an
/// assumption about what the old code did.
///
/// Strict cases must match status, content-type and body byte-for-byte.
/// Documented-divergence cases are asserted structurally and printed, because the old strings are
/// produced by Azure Storage and cannot be reproduced by SQLite (see docs/KNOWN-DIFFERENCES.md).
/// </summary>
public sealed class DifferentialContractTests : IClassFixture<ReferenceFactory>, IClassFixture<AririSutFactory>
{
    private readonly ReferenceFactory _reference;
    private readonly AririSutFactory _ariri;
    private readonly ITestOutputHelper _output;

    private const string HashToken = "TATAKOSAN";

    public DifferentialContractTests(ReferenceFactory reference, AririSutFactory ariri, ITestOutputHelper output)
    {
        _reference = reference;
        _ariri = ariri;
        _output = output;
    }

    // ---------------------------------------------------------------- strict equality

    [Theory]
    [InlineData("GET", "/api/Op", null)]
    [InlineData("GET", "/api/Qu", null)]
    [InlineData("GET", "/api/Op/ClearPool?token=wrong", null)]
    [InlineData("GET", "/api/Op/Nope", null)]
    [InlineData("GET", "/api/Qu/Nope", null)]
    [InlineData("POST", "/api/Op/Update", "{}")]
    [InlineData("POST", "/api/Qu/GetFullData", "{}")]
    [InlineData("POST", "/api/Qu/IsDataExist", "{}")]
    [InlineData("POST", "/api/Op/Delete", "{}")]
    [InlineData("POST", "/api/Op/CreateTable", "{}")]
    [InlineData("POST", "/api/Qu/IsTableExisted", "{}")]
    public async Task ByteIdentical_WhenRequestIsRejectedOrTrivial(string method, string path, string? body)
    {
        var expected = await Transport.SendAsync(_reference.CreateApi(), method, path, body);
        var actual = await Transport.SendAsync(_ariri.CreateApi(), method, path, body);

        AssertSame(expected, actual, method + " " + path);
    }

    [Fact]
    public async Task ByteIdentical_ValidationMessagesAndShape()
    {
        var cases = new (string Path, string Body)[]
        {
            ("/api/Op/Update", """{"Id":"","Data":"d","Group":"g","Sign":"x"}"""),
            ("/api/Op/Update", """{"Id":null,"Data":null,"Group":null}"""),
            ("/api/Op/Update", """{"Id":"i","Data":"d"}"""),
            ("/api/Op/Delete", """{"Id":"i","Group":"g","Table":"","Sign":"x"}"""),
            ("/api/Op/Delete", """{"Id":"","Group":"g","Table":"t","Sign":"x"}"""),
            ("/api/Op/CreateTable", """{"Table":null,"Sign":"x"}"""),
            ("/api/Op/CreateTable", """{"Table":"","Sign":"x"}"""),
            ("/api/Qu/IsTableExisted", """{"Table":"","Sign":"x"}"""),
            ("/api/Qu/GetFullData", """{"Id":"","Group":"g","Sign":"x"}"""),
            ("/api/Qu/GetFullData", """{"Id":"i","Group":null,"Sign":"x"}"""),
            ("/api/Qu/IsDataExist", """{"Id":"","Group":"g","Sign":"x"}"""),
            ("/api/Op/Update", """{"Id":"i","Data":"d","Group":"g","Table":"t","Sign":"wrong"}"""),
            ("/api/Op/Delete", """{"Id":"i","Data":"d","Group":"g","Table":"t","Sign":"wrong"}"""),
            ("/api/Op/CreateTable", """{"Table":"t","Sign":"wrong"}"""),
            ("/api/Qu/IsTableExisted", """{"Table":"t","Sign":"wrong"}"""),
            ("/api/Qu/GetFullData", """{"Id":"i","Group":"g","Table":"t","Sign":"wrong"}"""),
            ("/api/Qu/IsDataExist", """{"Id":"i","Group":"g","Table":"t","Sign":"wrong"}"""),
        };

        foreach (var (path, body) in cases)
        {
            var expected = await Transport.SendAsync(_reference.CreateApi(), "POST", path, body);
            var actual = await Transport.SendAsync(_ariri.CreateApi(), "POST", path, body);
            AssertSame(expected, actual, $"POST {path} {body}");
        }
    }

    [Fact]
    public async Task ByteIdentical_SuccessfulCreateTableUpdateDeleteAndQueries()
    {
        const string table = "difftable";
        var create = $$"""{"Table":"{{table}}","Sign":"{{LegacyTransport.TableSign(table)}}"}""";

        var expectedCreate = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Op/CreateTable", create);
        var actualCreate = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Op/CreateTable", create);
        AssertSame(expectedCreate, actualCreate, "CreateTable");

        var update = $$"""
            {"Id":"ID-1","Data":"payload","Ext1":"e1","Ext2":"","Ext3":null,"Group":"Grp","Table":"{{table}}","Sign":"{{LegacyTransport.DataSign(table, "Grp", "ID-1")}}"}
            """;
        var expectedUpdate = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Op/Update", update);
        var actualUpdate = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Op/Update", update);
        AssertSame(expectedUpdate, actualUpdate, "Update");

        var get = $$"""
            {"Id":"ID-1","Group":"Grp","Table":"{{table}}","Sign":"{{LegacyTransport.DataSign(table, "Grp", "ID-1")}}"}
            """;
        var expectedGet = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Qu/GetFullData", get);
        var actualGet = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Qu/GetFullData", get);
        AssertSame(expectedGet, actualGet, "GetFullData");

        var tableExists = $$"""{"Table":"{{table}}","Sign":"{{LegacyTransport.TableSign(table)}}"}""";
        var expectedTable = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Qu/IsTableExisted", tableExists);
        var actualTable = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Qu/IsTableExisted", tableExists);
        AssertSame(expectedTable, actualTable, "IsTableExisted");

        var delete = $$"""
            {"Id":"ID-1","Group":"Grp","Table":"{{table}}","Sign":"{{LegacyTransport.DataSign(table, "Grp", "ID-1")}}"}
            """;
        var expectedDelete = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Op/Delete", delete);
        var actualDelete = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Op/Delete", delete);
        AssertSame(expectedDelete, actualDelete, "Delete");

        var expectedMiss = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Qu/GetFullData", get);
        var actualMiss = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Qu/GetFullData", get);
        AssertSame(expectedMiss, actualMiss, "GetFullData after delete (null content signature)");
    }

    [Fact]
    public async Task ByteIdentical_MaindataFallbackAndSignOrder()
    {
        var cases = new (string Path, string Body)[]
        {
            // Update: sign is checked against the *raw* (empty) Table, then maindata is used.
            ("/api/Op/Update", $$"""{"Id":"m-a","Data":"v","Group":"g","Table":"","Sign":"{{LegacyTransport.DataSign(string.Empty, "g", "m-a")}}"}"""),
            ("/api/Op/Update", $$"""{"Id":"m-b","Data":"v","Group":"g","Sign":"{{LegacyTransport.DataSign(string.Empty, "g", "m-b")}}"}"""),
            // ...so a signature computed with "maindata" must be rejected.
            ("/api/Op/Update", $$"""{"Id":"m-c","Data":"v","Group":"g","Sign":"{{LegacyTransport.DataSign("maindata", "g", "m-c")}}"}"""),
            // GetFullData: the fallback happens *before* the sign check.
            ("/api/Qu/GetFullData", $$"""{"Id":"m-a","Group":"g","Sign":"{{LegacyTransport.DataSign("maindata", "g", "m-a")}}"}"""),
            ("/api/Qu/GetFullData", $$"""{"Id":"m-b","Group":"g","Table":"","Sign":"{{LegacyTransport.DataSign("maindata", "g", "m-b")}}"}"""),
            // Delete: an empty Table is a 400, so no fallback is reachable.
            ("/api/Op/Delete", $$"""{"Id":"m-a","Group":"g","Table":"","Sign":"{{LegacyTransport.DataSign(string.Empty, "g", "m-a")}}"}"""),
        };

        foreach (var (path, body) in cases)
        {
            var expected = await Transport.SendAsync(_reference.CreateApi(), "POST", path, body);
            var actual = await Transport.SendAsync(_ariri.CreateApi(), "POST", path, body);
            AssertSame(expected, actual, $"POST {path} {body}");
        }
    }

    [Fact]
    public async Task ByteIdentical_UnicodeAndEscapingRoundTrip()
    {
        const string table = "unitbl";
        var create = $$"""{"Table":"{{table}}","Sign":"{{LegacyTransport.TableSign(table)}}"}""";
        await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Op/CreateTable", create);
        await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Op/CreateTable", create);

        // Includes CJK, emoji (surrogate pair), backslash, quote, angle brackets, control char and tab.
        var data = "中文🎉 \\ \" <>& \t \u0001 end";
        var group = "群組Ä";
        var id = "IdΩ";

        var update = new StringBuilder()
            .Append("{\"Id\":").Append(JsonSerializer.Serialize(id))
            .Append(",\"Data\":").Append(JsonSerializer.Serialize(data))
            .Append(",\"Ext1\":").Append(JsonSerializer.Serialize("零"))
            .Append(",\"Group\":").Append(JsonSerializer.Serialize(group))
            .Append(",\"Table\":").Append(JsonSerializer.Serialize(table))
            .Append(",\"Sign\":").Append(JsonSerializer.Serialize(LegacyTransport.DataSign(table, group, id)))
            .Append('}')
            .ToString();

        var expectedUpdate = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Op/Update", update);
        var actualUpdate = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Op/Update", update);
        AssertSame(expectedUpdate, actualUpdate, "Update (unicode)");

        var get = new StringBuilder()
            .Append("{\"Id\":").Append(JsonSerializer.Serialize(id))
            .Append(",\"Group\":").Append(JsonSerializer.Serialize(group))
            .Append(",\"Table\":").Append(JsonSerializer.Serialize(table))
            .Append(",\"Sign\":").Append(JsonSerializer.Serialize(LegacyTransport.DataSign(table, group, id)))
            .Append('}')
            .ToString();

        var expectedGet = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Qu/GetFullData", get);
        var actualGet = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Qu/GetFullData", get);
        AssertSame(expectedGet, actualGet, "GetFullData (unicode)");

        // The round-tripped value inside the response must itself be byte-identical.
        var expectedData = JsonDocument.Parse(expectedGet.Body).RootElement.GetProperty("Content").GetProperty("Data").GetString();
        var actualData = JsonDocument.Parse(actualGet.Body).RootElement.GetProperty("Content").GetProperty("Data").GetString();
        Assert.Equal(expectedData, actualData);
    }

    [Fact]
    public async Task ByteIdentical_ClearPoolResponsesAndPoolCountSemantics()
    {
        var expected = await Transport.SendAsync(_reference.CreateApi(), "GET", "/api/Op/ClearPool?token=token");
        var actual = await Transport.SendAsync(_ariri.CreateApi(), "GET", "/api/Op/ClearPool?token=token");
        AssertSame(expected, actual, "ClearPool (both empty pools)");

        // After ClearPool both report the same count because both caches are empty.
        var expectedAfter = await Transport.SendAsync(_reference.CreateApi(), "GET", "/api/Op");
        var actualAfter = await Transport.SendAsync(_ariri.CreateApi(), "GET", "/api/Op");
        AssertSame(expectedAfter, actualAfter, "Op count after ClearPool");
    }

    [Fact]
    public async Task ByteIdentical_HttpShapeForWrongMethodAndMalformedJson()
    {
        var cases = new (string Method, string Path, string? Body, string ContentType)[]
        {
            ("GET", "/api/Op/Update", null, "application/json"),
            ("GET", "/api/Qu/GetFullData", null, "application/json"),
            ("PUT", "/api/Op/Update", "{}", "application/json"),
            ("POST", "/api/Op/Update", "{ not json", "application/json"),
            ("POST", "/api/Qu/GetFullData", "", "application/json"),
            ("POST", "/api/Op/Update", """{"Id":1,"Group":2,"Data":3}""", "application/json"),
            ("POST", "/api/Op/CreateTable", """{"Table":["x"],"Sign":"s"}""", "application/json"),
            ("POST", "/api/Qu/GetFullData", """{"Id":"a","Group":"b","Sign":"c"}""", "text/plain"),
        };

        foreach (var (method, path, body, contentType) in cases)
        {
            var expected = await Transport.SendAsync(_reference.CreateApi(), method, path, body, contentType);
            var actual = await Transport.SendAsync(_ariri.CreateApi(), method, path, body, contentType);

            // ProblemDetails includes a per-request traceId, which is random by design and therefore
            // not part of the contract. Everything else must match exactly.
            AssertSame(MaskTraceId(expected), MaskTraceId(actual), $"{method} {path} ct={contentType} body={body}");
        }
    }

    private static Captured MaskTraceId(Captured captured) => captured with
    {
        Body = System.Text.RegularExpressions.Regex.Replace(
            captured.Body,
            "\"traceId\":\"[^\"]*\"",
            "\"traceId\":\"<random>\""),
    };

    // ---------------------------------------------------------------- documented divergence

    [Fact]
    public async Task Divergence_NonexistentTableErrors_AreDocumented()
    {
        const string table = "ghosttable";
        var update = $$"""
            {"Id":"i","Data":"d","Group":"g","Table":"{{table}}","Sign":"{{LegacyTransport.DataSign(table, "g", "i")}}"}
            """;
        var get = $$"""{"Id":"i","Group":"g","Table":"{{table}}","Sign":"{{LegacyTransport.DataSign(table, "g", "i")}}"}""";
        var tableCheck = $$"""{"Table":"{{table}}","Sign":"{{LegacyTransport.TableSign(table)}}"}""";

        // Update on a missing table: both 500 + ERROR, message text differs (Azure vs SQLite).
        var expectedUpdate = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Op/Update", update);
        var actualUpdate = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Op/Update", update);
        Assert.Equal(expectedUpdate.Status, actualUpdate.Status);
        Assert.Equal("500", CodeOf(actualUpdate));
        Assert.Equal("ERROR", StatusOf(actualUpdate));
        _output.WriteLine($"Update missing table: ref='{MessageOf(expectedUpdate)}' sut='{MessageOf(actualUpdate)}'");

        // IsTableExisted on a missing table: both SUCCESS / 200 with Content=false.
        var expectedTable = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Qu/IsTableExisted", tableCheck);
        var actualTable = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Qu/IsTableExisted", tableCheck);
        Assert.Equal("200", CodeOf(expectedTable));
        Assert.Equal("200", CodeOf(actualTable));
        Assert.Equal("SUCCESS", StatusOf(expectedTable));
        Assert.Equal("SUCCESS", StatusOf(actualTable));
        Assert.False(BooleanContent(actualTable));
        Assert.Equal(
            SignOf(actualTable),
            LegacyTransport.BooleanSign(false));
        _output.WriteLine($"IsTableExisted missing: ref='{MessageOf(expectedTable)}' sut='{MessageOf(actualTable)}'");

        // IsDataExist on a missing table: the old code returns 500/ERROR, Ariri matches the code.
        var expectedGet = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Qu/IsDataExist", get);
        var actualGet = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Qu/IsDataExist", get);
        Assert.Equal(CodeOf(expectedGet), CodeOf(actualGet));
        _output.WriteLine($"IsDataExist missing: ref='{MessageOf(expectedGet)}' sut='{MessageOf(actualGet)}'");
    }

    [Fact]
    public async Task Divergence_IsInCacheReflectsTheNewCacheStrategy()
    {
        const string table = "cachetbl";
        var create = $$"""{"Table":"{{table}}","Sign":"{{LegacyTransport.TableSign(table)}}"}""";
        await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Op/CreateTable", create);
        await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Op/CreateTable", create);

        var update = $$"""
            {"Id":"c1","Data":"v","Group":"g","Table":"{{table}}","Sign":"{{LegacyTransport.DataSign(table, "g", "c1")}}"}
            """;
        await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Op/Update", update);
        await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Op/Update", update);

        var exist = $$"""{"Id":"c1","Group":"g","Table":"{{table}}","Sign":"{{LegacyTransport.DataSign(table, "g", "c1")}}"}""";
        var expected = await Transport.SendAsync(_reference.CreateApi(), "POST", "/api/Qu/IsDataExist", exist);
        var actual = await Transport.SendAsync(_ariri.CreateApi(), "POST", "/api/Qu/IsDataExist", exist);

        // Both report the data as present in storage; IsInCache is honestly reported by each engine
        // and is explicitly not a compatibility guarantee (spec 2.3).
        Assert.True(BooleanProperty(expected, "IsInStorage"));
        Assert.True(BooleanProperty(actual, "IsInStorage"));
        Assert.Equal(SignOf(expected).Length, SignOf(actual).Length);
        _output.WriteLine($"IsDataExist cache flag: ref={BooleanProperty(expected, "IsInCache")} sut={BooleanProperty(actual, "IsInCache")}");
    }

    // ---------------------------------------------------------------- helpers

    private void AssertSame(Captured expected, Captured actual, string label)
    {
        if (expected.Body == actual.Body && expected.Status == actual.Status && expected.ContentType == actual.ContentType)
        {
            return;
        }

        _output.WriteLine($"[{label}]");
        _output.WriteLine($"  ref: {expected.Describe()}");
        _output.WriteLine($"  sut: {actual.Describe()}");
        _output.WriteLine($"  ref headers: {string.Join(", ", expected.Headers.Select(x => x.Key + "=" + x.Value))}");
        _output.WriteLine($"  sut headers: {string.Join(", ", actual.Headers.Select(x => x.Key + "=" + x.Value))}");

        Assert.Equal(expected.Status, actual.Status);
        Assert.Equal(expected.ContentType, actual.ContentType);
        Assert.Equal(expected.Body, actual.Body);
    }

    private static string? CodeOf(Captured captured) =>
        JsonDocument.Parse(captured.Body).RootElement.GetProperty("Code").GetString();

    private static string? StatusOf(Captured captured) =>
        JsonDocument.Parse(captured.Body).RootElement.GetProperty("Status").GetString();

    private static string? MessageOf(Captured captured)
    {
        var element = JsonDocument.Parse(captured.Body).RootElement.GetProperty("Message");
        return element.ValueKind == JsonValueKind.Null ? "<null>" : element.GetString();
    }

    private static bool BooleanContent(Captured captured) =>
        JsonDocument.Parse(captured.Body).RootElement.GetProperty("Content").GetBoolean();

    private static bool BooleanProperty(Captured captured, string name) =>
        JsonDocument.Parse(captured.Body).RootElement.GetProperty("Content").GetProperty(name).GetBoolean();

    private static string? SignOf(Captured captured)
    {
        var element = JsonDocument.Parse(captured.Body).RootElement.GetProperty("Sign");
        return element.ValueKind == JsonValueKind.Null ? null : element.GetString();
    }
}