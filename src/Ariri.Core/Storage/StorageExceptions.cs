namespace Ariri.Core.Storage;

/// <summary>
/// Base type for storage failures that are expected under normal operation. The message is safe to
/// surface through the legacy response (it never contains tokens or payloads) and is documented in
/// docs/KNOWN-DIFFERENCES.md because Azure's exact strings cannot be reproduced.
/// </summary>
public class StorageException : Exception
{
    public StorageException(string message) : base(message)
    {
    }

    public StorageException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>The logical table does not exist. Mirrors Azure Table's 404 TableNotFound.</summary>
public sealed class TableNotFoundException : StorageException
{
    public TableNotFoundException(string table)
        : base($"The table specified does not exist. [Table={table}]")
    {
        Table = table;
    }

    public string Table { get; }
}

/// <summary>SQLITE_FULL: the volume holding the database cannot accept more pages.</summary>
public sealed class StorageFullException : StorageException
{
    public StorageFullException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>SQLITE_READONLY / SQLITE_CANTOPEN / SQLITE_PERM.</summary>
public sealed class StorageUnavailableException : StorageException
{
    public StorageUnavailableException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>SQLITE_CORRUPT / SQLITE_NOTADB.</summary>
public sealed class StorageCorruptException : StorageException
{
    public StorageCorruptException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>SQLITE_BUSY / SQLITE_LOCKED after the bounded retry budget was exhausted.</summary>
public sealed class StorageBusyException : StorageException
{
    public StorageBusyException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>A value exceeds the configured (Azure-compatible) size cap.</summary>
public sealed class ValueTooLargeException : StorageException
{
    public ValueTooLargeException(string message) : base(message)
    {
    }
}
