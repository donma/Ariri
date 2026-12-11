using System.Text.Json;
using Xunit;

namespace Ariri.ContractTests;

/// <summary>
/// Hard compatibility gate (spec section 10): every legacy route, verb, validation order, message,
/// response code and signature. These tests encode the original Tatakosan behaviour at commit
/// 416c7c8; they must never be relaxed to make a build pass.
/// </summary>
public sealed class LegacyContractTests : IClassFixture<AririFactory>
{
    private readonly AririFactory _factory;

    public LegacyContractTests(AririFactory factory)
    {
        _factory = factory;
    }

    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement;

    // ---------------------------------------------------------------- GET endpoints

    [Fact]
    public async Task OpGet_ReturnsExactLegacyText()
    {
        var client = _factory.CreateApi();
        var (status, body) = await LegacyClient.GetAsync(client, "/api/Op");

        Assert.Equal(200, status);
        Assert.Matches(@"^HELLO, I am Tatakosan Opetator,\d+$", body);
    }

    [Fact]
    public async Task QuGet_ReturnsExactLegacyText()
    {
        var client = _factory.CreateApi();
        var (status, body) = await LegacyClient.GetAsync(client, "/api/Qu");

        Assert.Equal(200, status);
        Assert.Matches(@"^HELLO, I am Tatakosan Query,\d+$", body);
    }

    [Fact]
    public async Task ClearPool_WrongToken_ReturnsTokenIsError()
    {
        var client = _factory.CreateApi();
        var (status, body) = await LegacyClient.GetAsync(client, "/api/Op/ClearPool?token=wrong");

        Assert.Equal(200, status);
        Assert.Equal("Token is Error", body);
    }

    [Fact]
    public async Task ClearPool_CorrectToken_ReturnsExactLegacyText()
    {
        var client = _factory.CreateApi();
        var (status, body) = await LegacyClient.GetAsync(client, "/api/Op/ClearPool?token=token");

        Assert.Equal(200, status);
        Assert.Matches(@"^HELLO, I am Tatakosan Opetator Clear Pool Already,\d+$", body);
    }

    // ---------------------------------------------------------------- CreateTable

    [Fact]
    public async Task CreateTable_Success_ReturnsLowercasedTableAndSign()
    {
        var client = _factory.CreateApi();
        const string table = "ContractCreateTable";
        var (status, body, _) = await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new
        {
            Table = table,
            Sign = LegacyClient.TableSign(table),
        });

        Assert.Equal(200, status);
        var json = Parse(body);
        Assert.Equal("contractcreatetable", json.GetProperty("Content").GetString());
        Assert.Equal("SUCCESS", json.GetProperty("Status").GetString());
        Assert.Equal("200", json.GetProperty("Code").GetString());
        Assert.Equal(LegacyClient.Md5("contractcreatetable"), json.GetProperty("Sign").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("Message").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("TimeStamp").ValueKind);
    }

    [Fact]
    public async Task CreateTable_IsIdempotent()
    {
        var client = _factory.CreateApi();
        const string table = "ContractRepeat";

        var first = await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });
        var second = await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });

        Assert.Equal(200, first.Status);
        Assert.Equal(200, second.Status);
        Assert.Equal(Parse(first.Body).GetProperty("Code").GetString(), Parse(second.Body).GetProperty("Code").GetString());
    }

    [Fact]
    public async Task CreateTable_MissingTable_Returns400TableNameNull()
    {
        var client = _factory.CreateApi();
        var (status, body, _) = await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Sign = "x" });

        Assert.Equal(200, status);
        var json = Parse(body);
        Assert.Equal("400", json.GetProperty("Code").GetString());
        Assert.Equal("ERROR", json.GetProperty("Status").GetString());
        Assert.Equal("TableName null", json.GetProperty("Message").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("Content").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("Sign").ValueKind);
    }

    [Fact]
    public async Task CreateTable_WrongSign_Returns403NotAuth()
    {
        var client = _factory.CreateApi();
        var (status, body, _) = await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = "x", Sign = "deadbeef" });

        Assert.Equal(200, status);
        Assert.Equal("403", Parse(body).GetProperty("Code").GetString());
        Assert.Equal("Not Auth", Parse(body).GetProperty("Message").GetString());
    }

    [Fact]
    public async Task CreateTable_SignIsCaseSensitive()
    {
        var client = _factory.CreateApi();
        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new
        {
            Table = "CaseTable",
            Sign = LegacyClient.TableSign("CaseTable").ToUpperInvariant(),
        });

        Assert.Equal("403", Parse(body).GetProperty("Code").GetString());
    }

    // ---------------------------------------------------------------- Update

    [Fact]
    public async Task Update_Success_ReturnsUppercasedIdAndSign()
    {
        var client = _factory.CreateApi();
        const string table = "updateok";
        await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });

        var (status, body, _) = await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = "abc",
            Data = "hello",
            Ext1 = "e1",
            Group = "g1",
            Table = table,
            Sign = LegacyClient.DataSign(table, "g1", "abc"),
        });

        Assert.Equal(200, status);
        var json = Parse(body);
        Assert.Equal("ABC", json.GetProperty("Content").GetString());
        Assert.Equal("SUCCESS", json.GetProperty("Status").GetString());
        Assert.Equal("200", json.GetProperty("Code").GetString());
        Assert.Equal(LegacyClient.Md5("ABC"), json.GetProperty("Sign").GetString());
    }

    [Theory]
    [InlineData(null, "g", "d")]
    [InlineData("id", null, "d")]
    [InlineData("id", "g", null)]
    [InlineData("", "g", "d")]
    public async Task Update_MissingRequiredFields_Returns400BeforeSignCheck(string? id, string? group, string? data)
    {
        var client = _factory.CreateApi();
        var (status, body, _) = await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = id,
            Group = group,
            Data = data,
            Table = "whatever",
            Sign = "obviously-wrong",
        });

        Assert.Equal(200, status);
        var json = Parse(body);
        Assert.Equal("400", json.GetProperty("Code").GetString());
        Assert.Equal("Group , Id or Data null", json.GetProperty("Message").GetString());
    }

    [Fact]
    public async Task Update_EmptyTable_IsValidatedAgainstRawTableThenFallsBackToMaindata()
    {
        var client = _factory.CreateApi();

        // Sign computed with an empty table must be accepted (validation precedes the fallback)...
        var (_, accepted, _) = await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = "fallback1",
            Group = "g",
            Data = "d",
            Table = "",
            Sign = LegacyClient.DataSign(string.Empty, "g", "fallback1"),
        });
        Assert.Equal("200", Parse(accepted).GetProperty("Code").GetString());

        // ...and the value must land in "maindata".
        var (_, fetched, _) = await LegacyClient.PostAsync(client, "/api/Qu/GetFullData", new
        {
            Id = "fallback1",
            Group = "g",
            Sign = LegacyClient.DataSign("maindata", "g", "fallback1"),
        });
        Assert.Equal("fallback1", Parse(fetched).GetProperty("Content").GetProperty("Id").GetString());

        // A signature built with "maindata" while Table is empty must be rejected.
        var (_, rejected, _) = await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = "fallback2",
            Group = "g",
            Data = "d",
            Table = "",
            Sign = LegacyClient.DataSign("maindata", "g", "fallback2"),
        });
        Assert.Equal("403", Parse(rejected).GetProperty("Code").GetString());
    }

    [Fact]
    public async Task Update_NonexistentTable_Returns500AndDoesNotAutoCreate()
    {
        var client = _factory.CreateApi();
        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = "x",
            Group = "g",
            Data = "d",
            Table = "definitelymissing",
            Sign = LegacyClient.DataSign("definitelymissing", "g", "x"),
        });

        Assert.Equal("500", Parse(body).GetProperty("Code").GetString());

        // The table must still not exist.
        var (_, tableBody, _) = await LegacyClient.PostAsync(client, "/api/Qu/IsTableExisted", new
        {
            Table = "definitelymissing",
            Sign = LegacyClient.TableSign("definitelymissing"),
        });
        Assert.False(Parse(tableBody).GetProperty("Content").GetBoolean());
    }

    // ---------------------------------------------------------------- GetFullData

    [Fact]
    public async Task GetFullData_FieldOrderAndNullsMatchLegacyContract()
    {
        var client = _factory.CreateApi();
        const string table = "getfull";
        await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });
        await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = "id1",
            Group = "grp",
            Data = "payload",
            Table = table,
            Sign = LegacyClient.DataSign(table, "grp", "id1"),
        });

        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/GetFullData", new
        {
            Id = "id1",
            Group = "grp",
            Table = table,
            Sign = LegacyClient.DataSign(table, "grp", "id1"),
        });

        // Property order is part of the signed JSON; assert it explicitly.
        var json = Parse(body);
        var content = json.GetProperty("Content");
        var names = content.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(["Id", "Data", "Ext1", "Ext2", "Ext3", "Group"], names);
        Assert.Equal(JsonValueKind.Null, content.GetProperty("Ext1").ValueKind);

        var serialized = content.GetRawText();
        Assert.Equal(LegacyClient.Md5(serialized), json.GetProperty("Sign").GetString());
    }

    [Fact]
    public async Task GetFullData_MissingData_ReturnsSuccessWithNullContentAndNullSignature()
    {
        var client = _factory.CreateApi();
        var (status, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/GetFullData", new
        {
            Id = "nothere",
            Group = "g",
            Sign = LegacyClient.DataSign("maindata", "g", "nothere"),
        });

        Assert.Equal(200, status);
        var json = Parse(body);
        Assert.Equal("200", json.GetProperty("Code").GetString());
        Assert.Equal("SUCCESS", json.GetProperty("Status").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("Content").ValueKind);
        Assert.Equal(LegacyClient.Md5("null"), json.GetProperty("Sign").GetString());
    }

    [Fact]
    public async Task GetFullData_MissingGroupOrId_Returns400WithDoubleSpaceMessage()
    {
        var client = _factory.CreateApi();
        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/GetFullData", new
        {
            Id = "",
            Group = "g",
            Sign = "x",
        });

        Assert.Equal("Group or Id  null", Parse(body).GetProperty("Message").GetString());
    }

    [Fact]
    public async Task GetFullData_EmptyTableUsesMaindataBeforeSignCheck()
    {
        var client = _factory.CreateApi();

        // Sign computed with maindata must be accepted when Table is omitted/empty.
        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/GetFullData", new
        {
            Id = "zzz",
            Group = "g",
            Sign = LegacyClient.DataSign("maindata", "g", "zzz"),
        });

        Assert.Equal("200", Parse(body).GetProperty("Code").GetString());
    }

    // ---------------------------------------------------------------- Delete

    [Fact]
    public async Task Delete_EmptyTable_IsRejected()
    {
        var client = _factory.CreateApi();
        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Op/Delete", new
        {
            Id = "i",
            Group = "g",
            Table = "",
            Sign = "x",
        });

        var json = Parse(body);
        Assert.Equal("400", json.GetProperty("Code").GetString());
        Assert.Equal("Group , Id or Data null", json.GetProperty("Message").GetString());
    }

    [Fact]
    public async Task Delete_RemovesDataAndIsIdempotent()
    {
        var client = _factory.CreateApi();
        const string table = "deleteme";
        await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });
        await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = "d1",
            Group = "g",
            Data = "v",
            Table = table,
            Sign = LegacyClient.DataSign(table, "g", "d1"),
        });

        for (var i = 0; i < 2; i++)
        {
            var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Op/Delete", new
            {
                Id = "d1",
                Group = "g",
                Table = table,
                Sign = LegacyClient.DataSign(table, "g", "d1"),
            });
            Assert.Equal("200", Parse(body).GetProperty("Code").GetString());
        }

        var (_, existBody, _) = await LegacyClient.PostAsync(client, "/api/Qu/IsDataExist", new
        {
            Id = "d1",
            Group = "g",
            Table = table,
            Sign = LegacyClient.DataSign(table, "g", "d1"),
        });
        Assert.False(Parse(existBody).GetProperty("Content").GetProperty("IsInStorage").GetBoolean());
    }

    // ---------------------------------------------------------------- IsTableExisted

    [Fact]
    public async Task IsTableExisted_Success_ContentTrueAndQuotedTrueSignature()
    {
        var client = _factory.CreateApi();
        const string table = "existtable";
        await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });

        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/IsTableExisted", new
        {
            Table = table,
            Sign = LegacyClient.TableSign(table),
        });

        var json = Parse(body);
        Assert.True(json.GetProperty("Content").GetBoolean());
        Assert.Equal("200", json.GetProperty("Code").GetString());
        Assert.Equal("SUCCESS", json.GetProperty("Status").GetString());
        // Sign over the *string* "True", i.e. the bytes "True" quoted.
        Assert.Equal(LegacyClient.Md5("\"True\""), json.GetProperty("Sign").GetString());
        Assert.NotEqual(LegacyClient.Md5("true"), json.GetProperty("Sign").GetString());
    }

    [Fact]
    public async Task IsTableExisted_MissingTable_ContentFalseButSuccess()
    {
        var client = _factory.CreateApi();
        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/IsTableExisted", new
        {
            Table = "nosuchtable",
            Sign = LegacyClient.TableSign("nosuchtable"),
        });

        var json = Parse(body);
        Assert.False(json.GetProperty("Content").GetBoolean());
        Assert.Equal("200", json.GetProperty("Code").GetString());
        Assert.Equal("SUCCESS", json.GetProperty("Status").GetString());
        Assert.Equal(LegacyClient.Md5("\"False\""), json.GetProperty("Sign").GetString());
        Assert.False(string.IsNullOrEmpty(json.GetProperty("Message").GetString()));
    }

    // ---------------------------------------------------------------- IsDataExist

    [Fact]
    public async Task IsDataExist_ReportsStorageTruthfully()
    {
        var client = _factory.CreateApi();
        const string table = "existdata";
        await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });
        await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = "k",
            Group = "g",
            Data = "v",
            Table = table,
            Sign = LegacyClient.DataSign(table, "g", "k"),
        });

        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/IsDataExist", new
        {
            Id = "k",
            Group = "g",
            Table = table,
            Sign = LegacyClient.DataSign(table, "g", "k"),
        });

        var json = Parse(body);
        var content = json.GetProperty("Content");
        Assert.True(content.GetProperty("IsInStorage").GetBoolean());
        // Update publishes to L1, so a positive read is legitimately cached.
        Assert.True(content.GetProperty("IsInCache").GetBoolean());
        Assert.Equal(LegacyClient.Md5(content.GetRawText()), json.GetProperty("Sign").GetString());
    }

    [Fact]
    public async Task IsDataExist_MissingGroupOrId_Returns400()
    {
        var client = _factory.CreateApi();
        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/IsDataExist", new
        {
            Id = "",
            Group = "g",
            Sign = "x",
        });

        Assert.Equal("400", Parse(body).GetProperty("Code").GetString());
        Assert.Equal("Group or Id  null", Parse(body).GetProperty("Message").GetString());
    }

    // ---------------------------------------------------------------- culture / unicode

    [Fact]
    public async Task UnicodeAndControlCharacters_RoundTripByteExact()
    {
        var client = _factory.CreateApi();
        const string table = "unicodetable";
        await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });

        var data = "中文🎉 \0? \\ \" ' <>&\n\t";
        var group = "群組Ä";
        var id = "Id-Ω";

        var (_, updateBody, _) = await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = id,
            Group = group,
            Data = data,
            Ext1 = "零",
            Table = table,
            Sign = LegacyClient.DataSign(table, group, id),
        });
        Assert.Equal("200", Parse(updateBody).GetProperty("Code").GetString());

        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Qu/GetFullData", new
        {
            Id = id,
            Group = group,
            Table = table,
            Sign = LegacyClient.DataSign(table, group, id),
        });

        var content = Parse(body).GetProperty("Content");
        Assert.Equal(data, content.GetProperty("Data").GetString());
        Assert.Equal("零", content.GetProperty("Ext1").GetString());
        Assert.Equal(group, content.GetProperty("Group").GetString());
        Assert.Equal(id, content.GetProperty("Id").GetString());
    }

    [Fact]
    public async Task WhitespaceOnlyValues_AreAcceptedLikeLegacy()
    {
        var client = _factory.CreateApi();
        const string table = "spacetable";
        await LegacyClient.PostAsync(client, "/api/Op/CreateTable", new { Table = table, Sign = LegacyClient.TableSign(table) });

        // IsNullOrEmpty, never IsNullOrWhiteSpace.
        var (_, body, _) = await LegacyClient.PostAsync(client, "/api/Op/Update", new
        {
            Id = " ",
            Group = " ",
            Data = " ",
            Table = table,
            Sign = LegacyClient.DataSign(table, " ", " "),
        });

        Assert.Equal("200", Parse(body).GetProperty("Code").GetString());
    }

    // ---------------------------------------------------------------- HTTP shape

    [Fact]
    public async Task UnknownRoute_Returns404()
    {
        var client = _factory.CreateApi();
        var (status, _) = await LegacyClient.GetAsync(client, "/api/Op/Nope");
        Assert.Equal(404, status);
    }

    [Fact]
    public async Task WrongMethod_Returns405()
    {
        var client = _factory.CreateApi();
        var (status, _) = await LegacyClient.GetAsync(client, "/api/Op/Update");
        Assert.Equal(405, status);
    }

    [Fact]
    public async Task MalformedJson_ReturnsAutomatic400()
    {
        var client = _factory.CreateApi();
        using var content = new StringContent("{ not json", System.Text.Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/api/Op/Update", content);

        Assert.Equal(400, (int)response.StatusCode);
    }

    [Fact]
    public async Task RootPage_IsServed_AndSwaggerIsRemoved()
    {
        var client = _factory.CreateApi();
        var (rootStatus, rootBody) = await LegacyClient.GetAsync(client, "/");
        Assert.Equal(200, rootStatus);
        // Branding is Ariri; the leading letter is split into its own span like the original template.
        // (Only the cosmetic page changes; the legacy API text and signatures are unaffected.)
        Assert.Contains("riri", rootBody);
        Assert.Contains("ata", rootBody);
        Assert.DoesNotContain("atakosan", rootBody);

        // Swagger was removed at the operator's request; documenting happens at /cp/docs instead.
        // The root page must not link to it and no Swagger endpoint may be served.
        Assert.DoesNotContain("/swagger", rootBody);

        // The API entry points were removed from the splash page too: it now shows only the repository
        // link. The routes themselves still exist, they are just no longer advertised here.
        Assert.DoesNotContain("/api/Op", rootBody);
        Assert.DoesNotContain("/api/Qu", rootBody);

        // The repository link is a real hyperlink and carries the current year.
        Assert.Contains("github.com/donma", rootBody);
        Assert.Contains("DONMA 2026", rootBody);
        Assert.DoesNotContain("DONMA 2021", rootBody);

        var (swaggerUiStatus, _) = await LegacyClient.GetAsync(client, "/swagger/index.html");
        Assert.Equal(404, swaggerUiStatus);

        var (swaggerDocStatus, _) = await LegacyClient.GetAsync(client, "/swagger/v1/swagger.json");
        Assert.Equal(404, swaggerDocStatus);
    }

    [Fact]
    public async Task ControlPlane_IsServed_AndRequiresAuthentication()
    {
        var client = _factory.CreateApi();

        // No link to /cp on the home page: the control plane is deliberately undiscoverable.
        var (rootStatus, rootBody) = await LegacyClient.GetAsync(client, "/");
        Assert.Equal(200, rootStatus);
        Assert.DoesNotContain("/cp", rootBody);

        // The SPA and its assets are served from the same origin.
        var (pageStatus, pageBody) = await LegacyClient.GetAsync(client, "/cp/");
        Assert.Equal(200, pageStatus);
        Assert.Contains("Ariri", pageBody);

        // ...but every API call behind it is authenticated.
        var (meStatus, _) = await LegacyClient.GetAsync(client, "/api/cp/auth/me");
        Assert.Equal(401, meStatus);

        var (tablesStatus, _) = await LegacyClient.GetAsync(client, "/api/cp/tables");
        Assert.Equal(401, tablesStatus);
    }
}
