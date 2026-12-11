namespace Ariri.Core.Admin;

/// <summary>
/// One control-plane audit row. Deliberately has no column for a data payload or a secret value: the
/// trail records <em>what</em> was done to <em>which</em> key, never the contents.
/// </summary>
public sealed record AuditEntry(
    long AuditId,
    long AtUnixMs,
    string Actor,
    string Action,
    string? TargetTable,
    string? TargetGroup,
    string? TargetId,
    string? Detail,
    string Result,
    string? SourceIp);

/// <summary>Control-plane audit trail. Never records data payloads or secret values.</summary>
public interface IAuditLog
{
    void Write(
        string actor,
        string action,
        string result,
        string? targetTable = null,
        string? targetGroup = null,
        string? targetId = null,
        string? detail = null,
        string? sourceIp = null);

    IReadOnlyList<AuditEntry> Query(int limit, long? beforeUnixMs, string? action);
}