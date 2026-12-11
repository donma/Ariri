using Ariri.Core.Keys;
using Ariri.Core.Model;
using Ariri.Sqlite;

namespace Ariri.IntegrationTests;

/// <summary>Blocking convenience wrappers for tests only. Production code never blocks the thread pool.</summary>
public static class EngineTestExtensions
{
    public static DataRecord? Get(this SqliteStorageEngine engine, ValueKey key) =>
        engine.ReadAsync(key, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public static bool Exists(this SqliteStorageEngine engine, ValueKey key) =>
        engine.ExistsAsync(key, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public static bool TableExists(this SqliteStorageEngine engine, string table) =>
        engine.TableExistsAsync(table, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public static bool IsCached(this SqliteStorageEngine engine, ValueKey key) =>
        engine.IsCachedAsync(key, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public static void Clear(this SqliteStorageEngine engine) =>
        engine.ClearAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
}