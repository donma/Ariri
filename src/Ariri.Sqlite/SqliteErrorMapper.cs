using Microsoft.Data.Sqlite;
using Ariri.Core.Storage;

namespace Ariri.Sqlite;

/// <summary>Maps provider-specific failures onto the documented storage exceptions.</summary>
internal static class SqliteErrorMapper
{
    public static Exception Map(SqliteException ex)
    {
        var message = ex.Message;

        return ex.SqliteErrorCode switch
        {
            5 => new StorageBusyException("The database file is locked. Please retry.", ex),      // SQLITE_BUSY
            6 => new StorageBusyException("A table in the database is locked. Please retry.", ex), // SQLITE_LOCKED
            8 => new StorageUnavailableException("Attempt to write a readonly database.", ex),     // SQLITE_READONLY
            11 => new StorageCorruptException("The database disk image is malformed.", ex),         // SQLITE_CORRUPT
            13 => new StorageFullException("The database or disk is full.", ex),                    // SQLITE_FULL
            14 => new StorageUnavailableException("Unable to open the database file.", ex),         // SQLITE_CANTOPEN
            26 => new StorageCorruptException("The database file is not a database.", ex),          // SQLITE_NOTADB
            _ => new StorageException("The storage operation failed.", ex),
        };
    }

    /// <summary>True for errors that are worth a bounded retry.</summary>
    public static bool IsTransient(SqliteException ex) => ex.SqliteErrorCode is 5 or 6;
}
