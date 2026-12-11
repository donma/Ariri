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
/// Legacy query API. Route, verbs, DTOs, validation order, messages, codes and the Newtonsoft-based
/// signature algorithm are frozen by the compatibility contract (spec section 2).
///
/// Responses are signed with the same salt the request was verified with, so a client migrating during
/// a rotation overlap still gets a verifiable response.
/// </summary>
[Route("api/Qu")]
[ApiController]
public sealed class QueryController : ControllerBase
{
    private readonly IStorageEngine _storage;
    private readonly ILegacyReadCache _cache;
    private readonly ILegacySecretStore _secrets;
    private readonly ILogger<QueryController> _logger;

    public QueryController(
        IStorageEngine storage,
        ILegacyReadCache cache,
        ILegacySecretStore secrets,
        ILogger<QueryController> logger)
    {
        _storage = storage;
        _cache = cache;
        _secrets = secrets;
        _logger = logger;
    }

    [HttpGet]
    public Task<string> Get() => Task.FromResult("HELLO, I am Tatakosan Query," + _cache.Count);

    [HttpPost]
    [Route("IsTableExisted")]
    [ProducesResponseType(typeof(ResponseBodyBasic<bool>), 200)]
    public async Task<IActionResult> IsTableExisted([FromBody] RequestIsTableExist src)
    {
        if (string.IsNullOrEmpty(src.Table))
        {
            return Ok(Error("400", "TableName null"));
        }

        if (!LegacySign.TryVerifyTableSign(src.Sign, src.Table, _secrets, out var salt))
        {
            return Ok(Error("403", "Not Auth"));
        }

        var table = NormalizeTable(src.Table);
        try
        {
            // The legacy implementation probed by writing and deleting a reserved entity, which could
            // destroy real data. The new engine only reads kv_tables (documented safety fix).
            var exists = await _storage.TableExistsAsync(table, HttpContext.RequestAborted).ConfigureAwait(false);
            if (!exists)
            {
                throw new TableNotFoundException(table);
            }

            return Ok(new ResponseBodyBasic<bool>
            {
                Content = true,
                Code = "200",
                Status = "SUCCESS",
                Sign = LegacySign.BooleanContentPayload(true).ToMd5(salt),
            });
        }
        catch (Exception ex)
        {
            // Legacy: still HTTP 200 / Code 200 / Status SUCCESS, Content=false, and the error message.
            return Ok(new ResponseBodyBasic<bool>
            {
                Content = false,
                Code = "200",
                Status = "SUCCESS",
                Message = ex.Message,
                Sign = LegacySign.BooleanContentPayload(false).ToMd5(salt),
            });
        }
    }

    [HttpPost]
    [Route("GetFullData")]
    [ProducesResponseType(typeof(ResponseBodyBasic<ResponseDataInfo>), 200)]
    public async Task<IActionResult> GetFullData([FromBody] RequestQueryDataFull src)
    {
        if (string.IsNullOrEmpty(src.Table))
        {
            src.Table = "maindata";
        }

        if (string.IsNullOrEmpty(src.Id) || string.IsNullOrEmpty(src.Group))
        {
            return Ok(Error("400", "Group or Id  null"));
        }

        if (!LegacySign.TryVerifyDataSign(src.Sign, src.Table, src.Group, src.Id, _secrets, out var salt))
        {
            return Ok(Error("403", "Not Auth"));
        }

        var key = new ValueKey(NormalizeTable(src.Table), src.Group!, src.Id!);
        ResponseDataInfo? content = null;

        try
        {
            var record = await _cache.GetCachedAsync(key, HttpContext.RequestAborted).ConfigureAwait(false);
            content = record is null
                ? null
                : new ResponseDataInfo
                {
                    Id = key.Id,
                    Data = record.Data,
                    Ext1 = record.Ext1,
                    Ext2 = record.Ext2,
                    Ext3 = record.Ext3,
                    Group = key.Group,
                };
        }
        catch (Exception ex)
        {
            // The legacy implementation swallowed provider errors on this path and answered null.
            // Behaviour is preserved but the failure is now recorded.
            _logger.LogWarning("GetFullData storage failure for table {Table}: {Message}", key.Table, ex.Message);
            content = null;
        }

        return Ok(new ResponseBodyBasic<ResponseDataInfo>
        {
            Content = content,
            Code = "200",
            Status = "SUCCESS",
            Sign = LegacySign.SerializePayload(content).ToMd5(salt),
        });
    }

    [HttpPost]
    [Route("IsDataExist")]
    [ProducesResponseType(typeof(ResponseBodyBasic<ResponseDataExist>), 200)]
    public async Task<IActionResult> IsDataExist([FromBody] RequestIsDataExist src)
    {
        if (string.IsNullOrEmpty(src.Table))
        {
            src.Table = "maindata";
        }

        if (string.IsNullOrEmpty(src.Id) || string.IsNullOrEmpty(src.Group))
        {
            return Ok(Error("400", "Group or Id  null"));
        }

        if (!LegacySign.TryVerifyDataSign(src.Sign, src.Table, src.Group, src.Id, _secrets, out var salt))
        {
            return Ok(Error("403", "Not Auth"));
        }

        var key = new ValueKey(NormalizeTable(src.Table), src.Group!, src.Id!);

        try
        {
            var isInCache = await _cache.IsCachedAsync(key, HttpContext.RequestAborted).ConfigureAwait(false);
            // Must really check persistent storage; the cache flag never substitutes for this.
            var isInStorage = await _storage.ExistsAsync(key, HttpContext.RequestAborted).ConfigureAwait(false);

            var content = new ResponseDataExist { IsInCache = isInCache, IsInStorage = isInStorage };
            return Ok(new ResponseBodyBasic<ResponseDataExist>
            {
                Content = content,
                Code = "200",
                Status = "SUCCESS",
                Sign = LegacySign.SerializePayload(content).ToMd5(salt),
            });
        }
        catch (Exception ex)
        {
            return Ok(Error("500", ex.Message));
        }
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
