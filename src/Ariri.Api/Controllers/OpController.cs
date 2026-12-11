using Ariri.Api.Legacy;
using Ariri.Api.Models;
using Ariri.Core.Admin;
using Ariri.Core.Caching;
using Ariri.Core.Keys;
using Ariri.Core.Model;
using Ariri.Core.Storage;
using Microsoft.AspNetCore.Mvc;

namespace Ariri.Api.Controllers;

/// <summary>
/// Legacy write API. Route, verbs, DTOs, validation order, messages, codes and signature algorithm
/// are frozen by the compatibility contract (spec section 2). Do not "modernize" anything here.
///
/// The only permitted indirection is that the signing material comes from
/// <see cref="ILegacySecretStore"/> instead of a static field, so the control plane can rotate it at
/// runtime. The verification algorithm and payloads are unchanged, and a response is always signed
/// with the same salt the request was verified with.
/// </summary>
[Route("api/Op")]
[ApiController]
public sealed class OpController : ControllerBase
{
    private readonly IStorageEngine _storage;
    private readonly ILegacyReadCache _cache;
    private readonly ILegacySecretStore _secrets;

    public OpController(
        IStorageEngine storage,
        ILegacyReadCache cache,
        ILegacySecretStore secrets)
    {
        _storage = storage;
        _cache = cache;
        _secrets = secrets;
    }

    [HttpGet]
    public Task<string> Get() => Task.FromResult("HELLO, I am Tatakosan Opetator," + _cache.Count);

    [HttpGet]
    [Route("ClearPool")]
    public async Task<string> GetClear(string? token)
    {
        // Ordinal comparison, exactly like the legacy `!=`, but overlap-aware during a rotation.
        if (!LegacySign.VerifyClearToken(token, _secrets))
        {
            return "Token is Error";
        }

        await _cache.ClearAsync(HttpContext.RequestAborted).ConfigureAwait(false);

        return "HELLO, I am Tatakosan Opetator Clear Pool Already," + _cache.Count;
    }

    [HttpPost]
    [Route("Update")]
    [ProducesResponseType(typeof(ResponseBodyBasic<string>), 200)]
    public async Task<IActionResult> CreateDataPublic([FromBody] RequestUpdateData src)
    {
        if (string.IsNullOrEmpty(src.Id) || string.IsNullOrEmpty(src.Data) || string.IsNullOrEmpty(src.Group))
        {
            return Ok(Error("400", "Group , Id or Data null"));
        }

        // Signature is checked against the *raw* Table value, before the maindata fallback.
        if (!LegacySign.TryVerifyDataSign(src.Sign, src.Table, src.Group, src.Id, _secrets, out var salt))
        {
            return Ok(Error("403", "Not Auth"));
        }

        var table = string.IsNullOrEmpty(src.Table) ? "maindata" : src.Table;

        try
        {
            var key = new ValueKey(NormalizeTable(table), src.Group!, src.Id!);
            var value = new DataRecord(src.Data!, src.Ext1, src.Ext2, src.Ext3, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await _storage.UpsertAsync(key, value, HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Legacy: HTTP 200 with Code 500 and the exception message.
            return Ok(Error("500", ex.Message));
        }

        return Ok(Success(src.Id!, content => content.ToUpper(), salt));
    }

    [HttpPost]
    [Route("Delete")]
    [ProducesResponseType(typeof(ResponseBodyBasic<string>), 200)]
    public async Task<IActionResult> DeleteData([FromBody] RequestDeleteData src)
    {
        if (string.IsNullOrEmpty(src.Id) || string.IsNullOrEmpty(src.Table) || string.IsNullOrEmpty(src.Group))
        {
            return Ok(Error("400", "Group , Id or Data null"));
        }

        if (!LegacySign.TryVerifyDataSign(src.Sign, src.Table, src.Group, src.Id, _secrets, out var salt))
        {
            return Ok(Error("403", "Not Auth"));
        }

        try
        {
            var key = new ValueKey(NormalizeTable(src.Table), src.Group!, src.Id!);
            await _storage.DeleteAsync(key, HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Ok(Error("500", ex.Message));
        }

        return Ok(Success(src.Id!, content => content.ToUpper(), salt));
    }

    [HttpPost]
    [Route("CreateTable")]
    [ProducesResponseType(typeof(ResponseBodyBasic<string>), 200)]
    public async Task<IActionResult> CreateTable([FromBody] RequestCreateTable src)
    {
        if (string.IsNullOrEmpty(src.Table))
        {
            return Ok(Error("400", "TableName null"));
        }

        if (!LegacySign.TryVerifyTableSign(src.Sign, src.Table, _secrets, out var salt))
        {
            return Ok(Error("403", "Not Auth"));
        }

        try
        {
            await _storage.CreateTableAsync(NormalizeTable(src.Table), HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Ok(Error("500", ex.Message));
        }

        return Ok(Success(src.Table, content => content.ToLower(), salt));
    }

    /// <summary>
    /// Legacy success envelope: Content is the transformed id/table, Sign is MD5(Content) with the salt
    /// the request was verified with.
    /// </summary>
    private static ResponseBodyBasic<string> Success(string raw, Func<string, string> transform, string salt)
    {
        var content = transform(raw);
        return new ResponseBodyBasic<string>
        {
            Content = content,
            Code = "200",
            Status = "SUCCESS",
            Sign = content.ToMd5(salt),
        };
    }

    /// <summary>
    /// Legacy table normalisation is culture-sensitive <c>ToLower()</c>; the deployment culture must
    /// match the old site. Never replace this with ToLowerInvariant.
    /// </summary>
    private static string NormalizeTable(string table) => table.ToLower();

    private static ResponseBodyBasic<string> Error(string code, string message) => new()
    {
        Code = code,
        Status = "ERROR",
        Message = message,
    };
}
