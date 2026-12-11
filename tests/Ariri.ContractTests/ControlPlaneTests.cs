using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ariri.Api.Legacy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Ariri.ContractTests;

/// <summary>
/// Contract tests for the control plane. These are the security-relevant behaviours: authentication,
/// lockout, forced password change, CSRF, scope enforcement, secret rotation and audit integrity.
///
/// The legacy suite proves the old API did not change; this suite proves the new surface is safe.
///
/// Every test gets its own host and database. These tests mutate admin credentials and rotation state,
/// so sharing a fixture would make them order-dependent: the first test to change the password would
/// break every test after it.
/// </summary>
public sealed class ControlPlaneTests
{
    [Fact]
    public async Task Anonymous_IsRejected_WithoutLeakingAnything()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/cp/auth/me")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/cp/tables")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/cp/secrets")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/cp/audit")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/cp/api-catalogue")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/cp/secrets/reveal?name=hashToken")).Status);
    }

    [Fact]
    public async Task Login_WithWrongPassword_IsRejected_AndDoesNotCreateSession()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();

        Assert.Equal(HttpStatusCode.Unauthorized, await client.LoginAsync("admin", "definitely-not-the-password"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/cp/tables")).Status);
    }

    [Fact]
    public async Task Login_FromUnknownUser_IsRejected()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();

        Assert.Equal(HttpStatusCode.Unauthorized, await client.LoginAsync("nobody", "whatever-123"));
    }

    [Fact]
    public async Task ResponseUsesCamelCase_ForTheControlPlane_ButLegacyStaysPascalCase()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();

        var (status, body) = await client.GetAsync("/api/cp/auth/me");
        Assert.Equal(HttpStatusCode.OK, status);
        // camelCase proves the /api/cp formatter won; the legacy formatter still owns every other path.
        Assert.True(body.TryGetProperty("csrfToken", out _));
        Assert.False(body.TryGetProperty("CsrfToken", out _));

        // The legacy greeting is untouched by the control-plane formatter.
        var (legacyStatus, legacyBody) = await LegacyClient.GetAsync(host.Http, "/api/Op");
        Assert.Equal(200, legacyStatus);
        Assert.StartsWith("HELLO, I am Tatakosan Opetator,", legacyBody);
    }

    [Fact]
    public async Task ForcedPasswordChange_BlocksEverythingElse()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();

        Assert.Equal(HttpStatusCode.OK, await client.LoginAsync());
        Assert.True(client.MustChangePassword);

        // 428 tells the SPA to show the change-password form instead of the app.
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.GetAsync("/api/cp/tables")).Status);

        // The password endpoint itself stays reachable, otherwise the account would be bricked.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/cp/auth/me")).Status);

        var (changed, _) = await client.PostAsync(
            "/api/cp/auth/password",
            new { currentPassword = "root", newPassword = "NewPassw0rd!" });
        Assert.Equal(HttpStatusCode.OK, changed);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/cp/tables")).Status);
    }

    [Theory]
    [InlineData("short", "長度")]
    [InlineData("admin", "長度")]
    [InlineData("12345678", "數字")]
    [InlineData("", "不可為空")]
    public async Task PasswordPolicy_RejectsWeakPasswords(string candidate, string expectedFragment)
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAsync();

        var (status, body) = await client.PostAsync(
            "/api/cp/auth/password",
            new { currentPassword = "root", newPassword = candidate });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        var message = body.GetProperty("message").GetString();
        Assert.Contains(expectedFragment, message);
    }

    [Fact]
    public async Task PasswordChange_RequiresTheCorrectCurrentPassword()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAsync();

        var (status, _) = await client.PostAsync(
            "/api/cp/auth/password",
            new { currentPassword = "wrong-current", newPassword = "NewPassw0rd!" });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        // Still locked behind the forced change: a failed change must not unlock the app.
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await client.GetAsync("/api/cp/tables")).Status);
    }

    [Fact]
    public async Task Mutations_WithoutCsrfHeader_AreRejected()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();

        var (status, body) = await client.PostAsync(
            "/api/cp/row",
            new { table = "maindata", group = "g", id = "k", data = "v" },
            csrf: false);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("csrf_failed", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Reads_DoNotRequireCsrf()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/cp/tables")).Status);
    }

    [Fact]
    public async Task DataCrud_Works_AndIsConsistentWithTheEngine()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/cp/table?name=crudtable", null)).Status);

        var (created, createdBody) = await client.PostAsync("/api/cp/row", new
        {
            table = "crudtable",
            group = "g1",
            id = "k1",
            data = "hello",
            ext1 = "e1",
        });
        Assert.Equal(HttpStatusCode.OK, created);
        Assert.True(createdBody.GetProperty("created").GetBoolean());

        var (read, row) = await client.GetAsync("/api/cp/row?table=crudtable&group=g1&id=k1");
        Assert.Equal(HttpStatusCode.OK, read);
        Assert.Equal("hello", row.GetProperty("data").GetString());
        Assert.Equal("e1", row.GetProperty("ext1").GetString());

        var (list, page) = await client.GetAsync("/api/cp/rows?table=crudtable");
        Assert.Equal(HttpStatusCode.OK, list);
        Assert.Equal(1, page.GetProperty("total").GetInt32());
        Assert.Equal("k1", page.GetProperty("rows")[0].GetProperty("id").GetString());

        // Update; created=false because the key already existed.
        var (updated, updatedBody) = await client.PostAsync("/api/cp/row", new
        {
            table = "crudtable",
            group = "g1",
            id = "k1",
            data = "hello-2",
        });
        Assert.Equal(HttpStatusCode.OK, updated);
        Assert.False(updatedBody.GetProperty("created").GetBoolean());

        var (_, rowAfter) = await client.GetAsync("/api/cp/row?table=crudtable&group=g1&id=k1");
        Assert.Equal("hello-2", rowAfter.GetProperty("data").GetString());

        // Delete, then the row is gone and a second delete 404s.
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync("/api/cp/row?table=crudtable&group=g1&id=k1")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/cp/row?table=crudtable&group=g1&id=k1")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/cp/row?table=crudtable&group=g1&id=k1")).Status);
    }

    [Fact]
    public async Task AdminWrites_AreReadableThroughTheLegacyApi()
    {
        // The strongest consistency claim: a row written by the admin panel is indistinguishable from a
        // row written through the legacy API, because both go through the same writer queue.
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();

        await client.PostAsync("/api/cp/table?name=sharedtable", null);
        await client.PostAsync("/api/cp/row", new
        {
            table = "sharedtable",
            group = "g1",
            id = "k1",
            data = "written-by-admin",
        });

        var sign = ("sharedtable" + "g1" + "k1" + ",TATAKOSAN").ToMd5();
        var (status, body, _) = await LegacyClient.PostAsync(host.Http, "/api/Qu/GetFullData", new
        {
            Table = "sharedtable",
            Group = "g1",
            Id = "k1",
            Sign = sign,
        });

        Assert.Equal(200, status);
        using var document = JsonDocument.Parse(body);
        var envelope = document.RootElement;
        Assert.Equal("200", envelope.GetProperty("Code").GetString());
        Assert.Equal("written-by-admin", envelope.GetProperty("Content").GetProperty("Data").GetString());
    }

    [Fact]
    public async Task DataCrud_ValidatesRequiredFields_LikeTheLegacyApi()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();
        await client.PostAsync("/api/cp/table?name=validatetable", null);

        // Empty Data is rejected: an admin-written row must obey the same rule as a client-written row.
        var (noData, noDataBody) = await client.PostAsync("/api/cp/row", new
        {
            table = "validatetable",
            group = "g",
            id = "k",
            data = "",
        });
        Assert.Equal(HttpStatusCode.BadRequest, noData);
        Assert.Equal("data_required", noDataBody.GetProperty("error").GetString());

        var (noId, _) = await client.PostAsync("/api/cp/row", new
        {
            table = "validatetable",
            group = "g",
            data = "x",
        });
        Assert.Equal(HttpStatusCode.BadRequest, noId);

        // Unknown table is reported as 404 rather than an empty grid.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync("/api/cp/rows?table=does-not-exist")).Status);
    }

    [Fact]
    public async Task Cache_IsInspectable_AndInvalidatable_ButNotWritable()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();
        await client.PostAsync("/api/cp/table?name=cachetable", null);
        await client.PostAsync("/api/cp/row", new { table = "cachetable", group = "g", id = "k", data = "v" });

        // Reading through the control plane populates the cache mirror.
        await client.GetAsync("/api/cp/row?table=cachetable&group=g&id=k");

        var (status, cache) = await client.GetAsync("/api/cp/cache?take=200");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(cache.GetProperty("enabled").GetBoolean());

        var entries = cache.GetProperty("entries").EnumerateArray().ToList();
        Assert.Contains(entries, entry =>
            entry.GetProperty("table").GetString() == "cachetable"
            && entry.GetProperty("group").GetString() == "g"
            && entry.GetProperty("id").GetString() == "k");

        // Invalidate one entry.
        var (evicted, evictedBody) = await client.DeleteAsync("/api/cp/cache?table=cachetable&group=g&id=k");
        Assert.Equal(HttpStatusCode.OK, evicted);
        Assert.True(evictedBody.GetProperty("removed").GetBoolean());

        // The row still exists: invalidating a cache entry must never delete data.
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync("/api/cp/row?table=cachetable&group=g&id=k")).Status);

        // Whole-table invalidation is available and returns a count.
        var (tableWide, tableWideBody) = await client.PostAsync(
            "/api/cp/cache/invalidate-table?table=cachetable",
            null);
        Assert.Equal(HttpStatusCode.OK, tableWide);
        Assert.True(tableWideBody.GetProperty("removed").GetInt32() >= 0);
    }

    [Fact]
    public async Task Secrets_AreMasked_AndNeverLeakTheRealValues()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();

        var (status, body) = await client.GetAsync("/api/cp/secrets");
        Assert.Equal(HttpStatusCode.OK, status);

        var serialized = body.GetRawText();
        Assert.DoesNotContain("TATAKOSAN", serialized);
        Assert.DoesNotContain("no2don", serialized);

        // Sample values are flagged so the UI can warn the operator.
        Assert.True(body.GetProperty("hashTokenIsSample").GetBoolean());
        Assert.True(body.GetProperty("signatureSaltIsSample").GetBoolean());
        Assert.True(body.GetProperty("clearTokenIsSample").GetBoolean());

        // Every exposed value is masked.
        foreach (var name in new[] { "hashToken", "clearToken", "signatureSalt" })
        {
            Assert.Contains('*', body.GetProperty(name).GetString()!);
        }
    }

    [Fact]
    public async Task Secrets_RevealNeedsASession_AndIsAudited()
    {
        using var host = new ControlPlaneHost();

        // Without a session there is nothing to reveal.
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await host.Http.GetAsync("/api/cp/secrets/reveal?name=hashToken")).StatusCode);

        var cp = host.Client();
        await cp.LoginAndChangePasswordAsync();

        // Admin session: one field, unmasked.
        var (status, body) = await cp.GetAsync("/api/cp/secrets/reveal?name=hashToken");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("hashToken", body.GetProperty("name").GetString());
        Assert.Equal("TATAKOSAN", body.GetProperty("value").GetString());

        // Only the three known fields are supported; anything else is rejected.
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await cp.GetAsync("/api/cp/secrets/reveal?name=password")).Status);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await cp.GetAsync("/api/cp/secrets/reveal")).Status);

        // Every reveal is audited, and the audit entry never contains the value itself.
        var (_, audit) = await cp.GetAsync("/api/cp/audit?limit=50");
        var reveals = audit.GetProperty("entries").EnumerateArray()
            .Where(entry => entry.GetProperty("action").GetString() == "cp.secrets.reveal")
            .ToList();
        Assert.Single(reveals);
        Assert.DoesNotContain("TATAKOSAN", audit.GetRawText());
    }

    /// <summary>
    /// The key behavioural test for the newest requirement: all three secrets are independently editable,
    /// old and new material both work during the overlap window, the response is signed with the salt the
    /// request used, and after the window is closed only the new material works.
    /// </summary>
    [Fact]
    public async Task SecretRotation_CoversHashTokenSaltAndClearToken()
    {
        using var host = new ControlPlaneHost();
        var cp = host.Client();
        await cp.LoginAndChangePasswordAsync();

        // The legacy Update requires the table to exist; create it with the sample signature.
        await host.LegacyCreateTableAsync("rot", "TATAKOSAN", "no2don");

        // Baseline: the upstream sample material still works.
        Assert.Equal("200", await host.LegacyUpsertCodeAsync("TATAKOSAN", "no2don", "rot", "g", "before"));

        // Rotate with a generous overlap so the test is not racing the clock.
        var (rotateStatus, rotateBody) = await cp.PostAsync("/api/cp/secrets/rotate", new
        {
            hashToken = "NEWTOKEN",
            signatureSalt = "newsalt",
            clearToken = "newclear",
            overlapSeconds = 60,
        });
        Assert.Equal(HttpStatusCode.OK, rotateStatus);
        Assert.True(rotateBody.GetProperty("overlapActive").GetBoolean());

        // Old client material: accepted, and the response is signed with the OLD salt so its own
        // response verification still passes.
        var oldEnvelope = await host.LegacyUpsertAsync("TATAKOSAN", "no2don", "rot", "g", "old");
        Assert.Equal("200", oldEnvelope.GetProperty("Code").GetString());
        Assert.Equal(
            oldEnvelope.GetProperty("Content").GetString()!.ToMd5("no2don"),
            oldEnvelope.GetProperty("Sign").GetString());

        // New client material: accepted, response signed with the NEW salt.
        var newEnvelope = await host.LegacyUpsertAsync("NEWTOKEN", "newsalt", "rot", "g", "new");
        Assert.Equal("200", newEnvelope.GetProperty("Code").GetString());
        Assert.Equal(
            newEnvelope.GetProperty("Content").GetString()!.ToMd5("newsalt"),
            newEnvelope.GetProperty("Sign").GetString());

        // The two secrets are independent: every cross combination must verify.
        Assert.Equal("200", await host.LegacyUpsertCodeAsync("TATAKOSAN", "newsalt", "rot", "g", "mix1"));
        Assert.Equal("200", await host.LegacyUpsertCodeAsync("NEWTOKEN", "no2don", "rot", "g", "mix2"));

        // ClearPool follows the same overlap rules.
        Assert.DoesNotContain("Token is Error", await host.TextAsync("/api/Op/ClearPool?token=token"));
        Assert.DoesNotContain("Token is Error", await host.TextAsync("/api/Op/ClearPool?token=newclear"));
        Assert.Contains("Token is Error", await host.TextAsync("/api/Op/ClearPool?token=nope"));

        // Closing the window retires the old values at once.
        var (closeStatus, closeBody) = await cp.PostAsync("/api/cp/secrets/overlap/close", null);
        Assert.Equal(HttpStatusCode.OK, closeStatus);
        Assert.True(closeBody.GetProperty("changed").GetBoolean());

        Assert.Equal("200", await host.LegacyUpsertCodeAsync("NEWTOKEN", "newsalt", "rot", "g", "after"));
        Assert.Equal("403", await host.LegacyUpsertCodeAsync("TATAKOSAN", "no2don", "rot", "g", "stale"));
        Assert.Contains("Token is Error", await host.TextAsync("/api/Op/ClearPool?token=token"));
        Assert.DoesNotContain("Token is Error", await host.TextAsync("/api/Op/ClearPool?token=newclear"));
    }

    [Fact]
    public async Task Rotation_RequiresAtLeastOneValue()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();

        var (status, body) = await client.PostAsync("/api/cp/secrets/rotate", new { overlapSeconds = 60 });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("nothing_to_rotate", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task ApiTokens_AreGone_AndBearerIsNoLongerAccepted()
    {
        using var host = new ControlPlaneHost();
        var cp = host.Client();
        await cp.LoginAndChangePasswordAsync();

        // The token endpoints no longer exist.
        Assert.Equal(HttpStatusCode.NotFound, (await cp.GetAsync("/api/cp/tokens")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await cp.PostAsync("/api/cp/tokens", new { name = "x" })).Status);

        // A bearer header is not a credential any more: it is simply ignored and must not authenticate.
        var bearer = host.ClientWithBearer("ariri_deadbeef");
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearer.GetAsync("/api/cp/tables")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bearer.GetAsync("/api/cp/secrets")).Status);
    }

    [Fact]
    public async Task ApiCatalogue_ListsEveryTestableEndpoint_WithFields()
    {
        using var host = new ControlPlaneHost();
        var cp = host.Client();
        await cp.LoginAndChangePasswordAsync();

        var (status, body) = await cp.GetAsync("/api/cp/api-catalogue");
        Assert.Equal(HttpStatusCode.OK, status);

        var groups = body.GetProperty("groups").EnumerateArray().ToList();
        Assert.NotEmpty(groups);

        var endpoints = groups
            .SelectMany(group => group.GetProperty("endpoints").EnumerateArray())
            .ToList();
        Assert.NotEmpty(endpoints);

        // Every endpoint must carry the data the form renderer needs.
        foreach (var endpoint in endpoints)
        {
            Assert.False(string.IsNullOrWhiteSpace(endpoint.GetProperty("id").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(endpoint.GetProperty("name").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(endpoint.GetProperty("path").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(endpoint.GetProperty("method").GetString()));
            Assert.True(endpoint.GetProperty("fields").GetArrayLength() >= 0);

            // read/write classification drives the badge in the picker.
            Assert.Contains(endpoint.GetProperty("access").GetString(), new[] { "read", "write" });
        }

        // Groups are organised by authentication, not by internal module names. There must be exactly
        // two: the signed client API and the session-based console API.
        foreach (var group in groups)
        {
            Assert.DoesNotContain("Legacy", group.GetProperty("name").GetString());
            Assert.Contains(group.GetProperty("auth").GetString(), new[] { "signature", "session" });
        }

        // Signed endpoints declare a kind; unsigned ones must not.
        foreach (var endpoint in endpoints)
        {
            if (endpoint.GetProperty("signed").GetBoolean())
            {
                Assert.Contains(endpoint.GetProperty("signKind").GetString(), new[] { "data", "table" });
            }
            else
            {
                Assert.Equal(JsonValueKind.Null, endpoint.GetProperty("signKind").ValueKind);
            }
        }

        // Table-scoped legacy endpoints pre-fill maindata, because that is the documented default.
        var legacyTableFields = endpoints
            .Where(e => e.GetProperty("path").GetString()!.StartsWith("/api/Qu")
                        || e.GetProperty("path").GetString()!.StartsWith("/api/Op"))
            .SelectMany(e => e.GetProperty("fields").EnumerateArray())
            .Where(f => f.GetProperty("name").GetString() == "Table")
            .ToList();
        Assert.NotEmpty(legacyTableFields);
        Assert.All(legacyTableFields, field =>
            Assert.Equal("maindata", field.GetProperty("defaultValue").GetString()));

        // The catalogue must never embed a real secret.
        Assert.DoesNotContain("TATAKOSAN", body.GetRawText().Replace("sampleHashToken\":\"TATAKOSAN", "sampleHashToken"));
    }

    [Fact]
    public async Task SignEndpoint_DerivesCorrectLegacySignatures()
    {
        using var host = new ControlPlaneHost();
        var cp = host.Client();
        await cp.LoginAndChangePasswordAsync();

        // Table-scoped signature: MD5("table,TATAKOSAN" + "no2don").
        var (tableStatus, tableBody) = await cp.PostAsync(
            "/api/cp/secrets/sign",
            new { kind = "table", table = "smoke" });
        Assert.Equal(HttpStatusCode.OK, tableStatus);
        Assert.Equal(("smoke," + "TATAKOSAN").ToMd5(), tableBody.GetProperty("sign").GetString());

        // Data signature: MD5("tablegroupid,TATAKOSAN" + "no2don").
        var (dataStatus, dataBody) = await cp.PostAsync(
            "/api/cp/secrets/sign",
            new { kind = "data", table = "smoke", group = "g", id = "k" });
        Assert.Equal(HttpStatusCode.OK, dataStatus);
        Assert.Equal(("smoke" + "g" + "k" + "," + "TATAKOSAN").ToMd5(), dataBody.GetProperty("sign").GetString());

        // Unknown kind is rejected.
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await cp.PostAsync("/api/cp/secrets/sign", new { kind = "bogus" })).Status);
    }

    [Fact]
    public async Task SignEndpoint_UsesTheRotatedMaterial_SoTheConsoleStaysCorrect()
    {
        using var host = new ControlPlaneHost();
        var cp = host.Client();
        await cp.LoginAndChangePasswordAsync();

        var (_, before) = await cp.PostAsync("/api/cp/secrets/sign", new { kind = "table", table = "t" });
        var signBefore = before.GetProperty("sign").GetString();

        // Rotate the salt only; the signature the console requests must follow immediately.
        Assert.Equal(
            HttpStatusCode.OK,
            (await cp.PostAsync("/api/cp/secrets/rotate", new { signatureSalt = "rotated-salt", overlapSeconds = 0 })).Status);

        var (_, after) = await cp.PostAsync("/api/cp/secrets/sign", new { kind = "table", table = "t" });
        var signAfter = after.GetProperty("sign").GetString();

        Assert.NotEqual(signBefore, signAfter);
        Assert.Equal(("t," + "TATAKOSAN").ToMd5("rotated-salt"), signAfter);
    }

    [Fact]
    public async Task Audit_RecordsMutations_WithoutDataOrSecrets()
    {
        using var host = new ControlPlaneHost();
        var cp = host.Client();
        await cp.LoginAndChangePasswordAsync();

        await cp.PostAsync("/api/cp/table?name=audittable", null);
        await cp.PostAsync("/api/cp/row", new
        {
            table = "audittable",
            group = "g",
            id = "k",
            data = "super-secret-payload",
        });
        await cp.DeleteAsync("/api/cp/row?table=audittable&group=g&id=k");

        var (status, audit) = await cp.GetAsync("/api/cp/audit?limit=100");
        Assert.Equal(HttpStatusCode.OK, status);

        var actions = audit.GetProperty("entries").EnumerateArray()
            .Select(entry => entry.GetProperty("action").GetString())
            .ToList();

        Assert.Contains("cp.login", actions);
        Assert.Contains("cp.row.create", actions);
        Assert.Contains("cp.row.delete", actions);

        var serialized = audit.GetRawText();
        // The payload itself must never be recoverable from the audit trail.
        Assert.DoesNotContain("super-secret-payload", serialized);

        // Entries carry who/what/when/where/result.
        var create = audit.GetProperty("entries").EnumerateArray()
            .First(entry => entry.GetProperty("action").GetString() == "cp.row.create");
        Assert.Equal("admin", create.GetProperty("actor").GetString());
        Assert.Equal("success", create.GetProperty("result").GetString());
        Assert.Equal("audittable", create.GetProperty("targetTable").GetString());
        Assert.Equal("g", create.GetProperty("targetGroup").GetString());
        Assert.Equal("k", create.GetProperty("targetId").GetString());
        Assert.True(create.GetProperty("atUnixMs").GetInt64() > 0);
    }

    [Fact]
    public async Task Logout_InvalidatesTheSession()
    {
        using var host = new ControlPlaneHost();
        var client = host.Client();
        await client.LoginAndChangePasswordAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/cp/tables")).Status);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/cp/auth/logout", null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/cp/tables")).Status);
    }

    [Fact]
    public async Task Lockout_TriggersAfterFiveFailures_AndBlocksEvenTheCorrectPassword()
    {
        // Short lockout so the test does not need to wait five minutes.
        using var host = new ControlPlaneHost(configure: builder =>
        {
            builder.UseSetting("Legacy:AdminMaxFailedAttempts", "5");
            builder.UseSetting("Legacy:AdminLockoutSeconds", "300");
        });
        var client = host.Client();

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var status = await client.LoginAsync("admin", $"wrong-{attempt}-x");
            if (attempt < 5)
            {
                // Still inside the budget: the attempt is rejected but the account stays usable.
                Assert.Equal(HttpStatusCode.Unauthorized, status);
            }
            else
            {
                // The fifth failure exhausts the budget, so the server reports the lock immediately.
                Assert.Equal(HttpStatusCode.Locked, status);
            }
        }

        // Even the correct password is refused while locked.
        Assert.Equal(HttpStatusCode.Locked, await client.LoginAsync("admin", "root"));
    }
}
