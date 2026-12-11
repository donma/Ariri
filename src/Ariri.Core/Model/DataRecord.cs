namespace Ariri.Core.Model;

/// <summary>
/// Immutable stored value. The instance handed to readers is never mutated; a cache hit returns the
/// same immutable instance, so no per-read defensive copy is required and no reader can observe a
/// torn value.
/// </summary>
public sealed class DataRecord
{
    public DataRecord(string data, string? ext1, string? ext2, string? ext3, long updatedAtUnixMs)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        Ext1 = ext1;
        Ext2 = ext2;
        Ext3 = ext3;
        UpdatedAtUnixMs = updatedAtUnixMs;
    }

    public string Data { get; }

    public string? Ext1 { get; }

    public string? Ext2 { get; }

    public string? Ext3 { get; }

    /// <summary>Internal UTC Unix milliseconds. Never exposed by the legacy DTOs.</summary>
    public long UpdatedAtUnixMs { get; }

    public int TotalChars =>
        Data.Length + (Ext1?.Length ?? 0) + (Ext2?.Length ?? 0) + (Ext3?.Length ?? 0);
}
