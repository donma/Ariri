using Ariri.Api.ControlPlane;
using Ariri.Core.Admin;
using Ariri.Sqlite;
using Microsoft.AspNetCore.Mvc;

namespace Ariri.Api.Controllers;

public sealed record UpsertRowRequest(
    string? Table,
    string? Group,
    string? Id,
    string? Data,
    string? Ext1,
    string? Ext2,
    string? Ext3);

[Route("api/cp")]
[ApiController]
[ControlPlaneAuthorize]
public sealed class ControlPlaneDataController : ControllerBase
{
    private readonly ControlPlaneService _data;
    private readonly IAuditLog _audit;

    public ControlPlaneDataController(ControlPlaneService data, IAuditLog audit)
    {
        _data = data;
        _audit = audit;
    }

    // ---------------------------------------------------------------- tables

    [HttpGet("tables")]
    public IActionResult Tables() => Ok(new { tables = _data.ListTables() });

    // ---------------------------------------------------------------- rows

    [HttpGet("rows")]
    public async Task<IActionResult> Rows(
        [FromQuery] string table,
        [FromQuery] string? groupPrefix,
        [FromQuery] string? idPrefix,
        [FromQuery] int skip = 0,
        [FromQuery] int take = 50,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(table))
        {
            return BadRequest(new { error = "table_required" });
        }

        try
        {
            var (rows, total) = await _data.ListRowsAsync(table, groupPrefix, idPrefix, skip, take, cancellationToken)
                .ConfigureAwait(false);
            return Ok(new { rows, total, skip, take });
        }
        catch (Ariri.Core.Storage.TableNotFoundException)
        {
            return NotFound(new { error = "table_not_found" });
        }
    }

    [HttpGet("row")]
    public async Task<IActionResult> Row(
        [FromQuery] string table,
        [FromQuery] string group,
        [FromQuery] string id,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(table) || string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(id))
        {
            return BadRequest(new { error = "table_group_id_required" });
        }

        var record = await _data.ReadAsync(table, group, id, cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            return NotFound(new { error = "row_not_found" });
        }

        var isCached = await _data.IsCachedAsync(table, group, id, cancellationToken).ConfigureAwait(false);

        return Ok(new
        {
            table,
            group,
            id,
            data = record.Data,
            ext1 = record.Ext1,
            ext2 = record.Ext2,
            ext3 = record.Ext3,
            updatedAtUnixMs = record.UpdatedAtUnixMs,
            isCached,
        });
    }

    [HttpPost("row")]
    [ControlPlaneAuthorize(ControlPlaneScopes.Write)]
    public async Task<IActionResult> Upsert([FromBody] UpsertRowRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.Table) || string.IsNullOrEmpty(request.Group) || string.IsNullOrEmpty(request.Id))
        {
            return BadRequest(new { error = "table_group_id_required" });
        }

        // Legacy requires a non-empty Data value; the control plane keeps the same rule so admin-written
        // rows are indistinguishable from client-written rows.
        if (string.IsNullOrEmpty(request.Data))
        {
            return BadRequest(new { error = "data_required" });
        }

        var created = await _data.ReadAsync(request.Table, request.Group, request.Id, cancellationToken).ConfigureAwait(false) is null;

        try
        {
            await _data.UpsertAsync(
                request.Table,
                request.Group,
                request.Id,
                request.Data,
                request.Ext1,
                request.Ext2,
                request.Ext3,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _audit.Write(HttpContext.Actor(), created ? "cp.row.create" : "cp.row.update", "failed",
                request.Table, request.Group, request.Id, ex.Message, HttpContext.SourceIp());
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = "write_failed", message = ex.Message });
        }

        _audit.Write(HttpContext.Actor(), created ? "cp.row.create" : "cp.row.update", "success",
            request.Table, request.Group, request.Id, detail: $"dataLength={request.Data.Length}",
            sourceIp: HttpContext.SourceIp());

        return Ok(new { ok = true, created });
    }

    [HttpDelete("row")]
    [ControlPlaneAuthorize(ControlPlaneScopes.Write)]
    public async Task<IActionResult> Delete(
        [FromQuery] string table,
        [FromQuery] string group,
        [FromQuery] string id,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(table) || string.IsNullOrEmpty(group) || string.IsNullOrEmpty(id))
        {
            return BadRequest(new { error = "table_group_id_required" });
        }

        var existing = await _data.ReadAsync(table, group, id, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return NotFound(new { error = "row_not_found" });
        }

        try
        {
            await _data.DeleteAsync(table, group, id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _audit.Write(HttpContext.Actor(), "cp.row.delete", "failed", table, group, id, ex.Message, HttpContext.SourceIp());
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = "delete_failed", message = ex.Message });
        }

        _audit.Write(HttpContext.Actor(), "cp.row.delete", "success", table, group, id, sourceIp: HttpContext.SourceIp());
        return Ok(new { ok = true });
    }

    // ---------------------------------------------------------------- tables (create only)

    [HttpPost("table")]
    [ControlPlaneAuthorize(ControlPlaneScopes.Write)]
    public async Task<IActionResult> CreateTable([FromQuery] string name, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return BadRequest(new { error = "table_required" });
        }

        // Table names are normalised exactly like the legacy API so the same logical table is targeted.
        var normalized = name.ToLower();

        try
        {
            await _data.CreateTableAsync(normalized, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _audit.Write(HttpContext.Actor(), "cp.table.create", "failed", normalized, detail: ex.Message, sourceIp: HttpContext.SourceIp());
            return StatusCode(StatusCodes.Status500InternalServerError, new { error = "create_failed", message = ex.Message });
        }

        _audit.Write(HttpContext.Actor(), "cp.table.create", "success", normalized, sourceIp: HttpContext.SourceIp());
        return Ok(new { ok = true, table = normalized });
    }
}
