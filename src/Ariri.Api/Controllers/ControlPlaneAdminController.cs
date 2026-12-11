using Ariri.Api.ControlPlane;
using Ariri.Core.Admin;
using Ariri.Core.Caching;
using Ariri.Sqlite;
using Microsoft.AspNetCore.Mvc;

namespace Ariri.Api.Controllers;

/// <summary>Cache inspection, audit retrieval and status for the control plane.</summary>
[Route("api/cp")]
[ApiController]
[ControlPlaneAuthorize(ControlPlaneScopes.Admin)]
public sealed class ControlPlaneAdminController : ControllerBase
{
    private readonly IAuditLog _audit;
    private readonly ControlPlaneService _data;

    public ControlPlaneAdminController(IAuditLog audit, ControlPlaneService data)
    {
        _audit = audit;
        _data = data;
    }

    // ---------------------------------------------------------------- cache

    [HttpGet("cache")]
    public IActionResult Cache([FromQuery] int skip = 0, [FromQuery] int take = 50, [FromQuery] string? table = null)
    {
        var inspector = _data.Cache;
        if (inspector is null)
        {
            return Ok(new
            {
                enabled = false,
                entries = Array.Empty<CacheEntryView>(),
                scanned = 0,
                count = 0,
                estimatedBytes = 0,
            });
        }

        var (entries, scanned) = inspector.List(skip, take, table);
        return Ok(new
        {
            enabled = inspector.Enabled,
            entries,
            scanned,
            count = inspector.Count,
            estimatedBytes = inspector.EstimatedBytes,
            metrics = inspector.Snapshot(),
        });
    }

    /// <summary>Drops a single entry from the mirror. The next read reloads from SQLite.</summary>
    [HttpDelete("cache")]
    public async Task<IActionResult> InvalidateCache(
        [FromQuery] string table,
        [FromQuery] string group,
        [FromQuery] string id,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(table) || string.IsNullOrEmpty(group) || string.IsNullOrEmpty(id))
        {
            return BadRequest(new { error = "table_group_id_required" });
        }

        var removed = await _data.InvalidateCacheEntryAsync(table, group, id, cancellationToken).ConfigureAwait(false);
        _audit.Write(
            HttpContext.Actor(),
            "cp.cache.invalidate",
            removed ? "success" : "not_found",
            table,
            group,
            id,
            sourceIp: HttpContext.SourceIp());

        return Ok(new { ok = true, removed });
    }

    /// <summary>Drops every entry for one table (equivalent to a scoped ClearPool).</summary>
    [HttpPost("cache/invalidate-table")]
    public async Task<IActionResult> InvalidateCacheTable([FromQuery] string table, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(table))
        {
            return BadRequest(new { error = "table_required" });
        }

        var removed = await _data.InvalidateCacheTableAsync(table, cancellationToken).ConfigureAwait(false);
        _audit.Write(
            HttpContext.Actor(),
            "cp.cache.invalidate_table",
            "success",
            table,
            detail: $"removed={removed}",
            sourceIp: HttpContext.SourceIp());

        return Ok(new { ok = true, removed });
    }

    // ---------------------------------------------------------------- audit

    [HttpGet("audit")]
    public IActionResult Audit(
        [FromQuery] int limit = 100,
        [FromQuery] long? beforeUnixMs = null,
        [FromQuery] string? action = null) =>
        Ok(new { entries = _audit.Query(limit, beforeUnixMs, action) });

    // ---------------------------------------------------------------- status

    [HttpGet("status")]
    public IActionResult Status()
    {
        var snapshot = _data.Cache?.Snapshot();
        return Ok(new
        {
            cache = snapshot,
            cacheCount = _data.CacheCount,
            serverTimeUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        });
    }
}