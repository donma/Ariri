using Ariri.Core.Keys;
using Ariri.Core.Model;
using Ariri.Core.Storage;
using Xunit;

namespace Ariri.IntegrationTests;

/// <summary>P2 acceptance: schema, CRUD, durability and failure semantics.</summary>
public sealed class StorageTests
{
    private static DataRecord Value(string data, string? ext1 = null) =>
        new(data, ext1, null, null, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    [Fact]
    public async Task CreateReadUpdateDelete_RoundTrips()
    {
        await using var harness = EngineHarness.Create();
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");

        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value("v1", "e1"), default);

        var stored = engine.Get(key);
        Assert.NotNull(stored);
        Assert.Equal("v1", stored!.Data);
        Assert.Equal("e1", stored.Ext1);
        Assert.Null(stored.Ext2);

        await engine.UpsertAsync(key, Value("v2"), default);
        Assert.Equal("v2", engine.Get(key)!.Data);

        await engine.DeleteAsync(key, default);
        Assert.Null(engine.Get(key));
        Assert.False(engine.Exists(key));
    }

    [Fact]
    public async Task Upsert_ReplacesAllExtColumns()
    {
        await using var harness = EngineHarness.Create();
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");

        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, new DataRecord("v", "a", "b", "c", 1), default);
        await engine.UpsertAsync(key, new DataRecord("v", null, null, null, 2), default);

        var stored = engine.Get(key)!;
        // Documented: legacy uses InsertOrReplace, so omitted Ext values clear the columns.
        Assert.Null(stored.Ext1);
        Assert.Null(stored.Ext2);
        Assert.Null(stored.Ext3);
    }

    [Fact]
    public async Task MissingTable_UpdateThrowsTableNotFound_AndDoesNotCreateIt()
    {
        await using var harness = EngineHarness.Create();
        var engine = harness.Engine;

        await Assert.ThrowsAsync<TableNotFoundException>(
            () => engine.UpsertAsync(new ValueKey("ghost", "g", "i"), Value("v"), default));

        Assert.False(engine.TableExists("ghost"));
    }

    [Fact]
    public async Task CreateTable_IsIdempotent()
    {
        await using var harness = EngineHarness.Create();
        var engine = harness.Engine;

        await engine.CreateTableAsync("t", default);
        await engine.CreateTableAsync("t", default);

        Assert.True(engine.TableExists("t"));
        // Table names are ordinal: normalisation is the controller's job (legacy ToLower()).
        Assert.False(engine.TableExists("T"));
        Assert.False(engine.TableExists("u"));
    }

    [Fact]
    public async Task Delete_NonExistentKey_IsSuccessful()
    {
        await using var harness = EngineHarness.Create();
        var engine = harness.Engine;
        await engine.CreateTableAsync("t", default);

        await engine.DeleteAsync(new ValueKey("t", "g", "missing"), default);
        // No exception: legacy Azure delete of a missing entity is a no-op.
    }

    [Fact]
    public async Task Keys_AreCaseSensitiveAndOrdinal()
    {
        await using var harness = EngineHarness.Create();
        var engine = harness.Engine;
        await engine.CreateTableAsync("t", default);

        await engine.UpsertAsync(new ValueKey("t", "Group", "Id"), Value("upper"), default);
        await engine.UpsertAsync(new ValueKey("t", "group", "id"), Value("lower"), default);

        Assert.Equal("upper", engine.Get(new ValueKey("t", "Group", "Id"))!.Data);
        Assert.Equal("lower", engine.Get(new ValueKey("t", "group", "id"))!.Data);
    }

    [Fact]
    public async Task KeyParts_DoNotCollideAcrossSeparators()
    {
        await using var harness = EngineHarness.Create();
        var engine = harness.Engine;
        await engine.CreateTableAsync("t", default);

        // Legacy concatenation would collide these; the new composite key must not.
        await engine.UpsertAsync(new ValueKey("t", "a|b", "c"), Value("one"), default);
        await engine.UpsertAsync(new ValueKey("t", "a", "b|c"), Value("two"), default);

        Assert.Equal("one", engine.Get(new ValueKey("t", "a|b", "c"))!.Data);
        Assert.Equal("two", engine.Get(new ValueKey("t", "a", "b|c"))!.Data);
    }

    [Fact]
    public async Task LargeValues_AreStoredWithoutTruncation()
    {
        await using var harness = EngineHarness.Create();
        var engine = harness.Engine;
        await engine.CreateTableAsync("t", default);

        var payload = new string('x', 1024 * 1024);
        await engine.UpsertAsync(new ValueKey("t", "g", "big"), Value(payload), default);

        Assert.Equal(payload.Length, engine.Get(new ValueKey("t", "g", "big"))!.Data.Length);
    }

    [Fact]
    public async Task DataPersistsAcrossReopen()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ariri-it", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "ariri.db");
        var options = new Ariri.Sqlite.SqliteOptions { Path = path, ReaderCount = 1, Durability = "FULL" };
        Ariri.Sqlite.DatabaseBootstrap.CreateNew(path, options);

        var readers = new Ariri.Sqlite.ReaderPool(path, options);
        var writer = new Ariri.Sqlite.WriterQueue(path, options, new Ariri.Sqlite.WriterOptions { BatchMaxDelayMs = 0 }, NullWriteObserver.Instance);
        var engine = new Ariri.Sqlite.SqliteStorageEngine(readers, writer, null);

        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(new ValueKey("t", "g", "i"), Value("durable"), default);
        await engine.DisposeAsync();

        var readers2 = new Ariri.Sqlite.ReaderPool(path, options);
        var writer2 = new Ariri.Sqlite.WriterQueue(path, options, new Ariri.Sqlite.WriterOptions { BatchMaxDelayMs = 0 }, NullWriteObserver.Instance);
        var engine2 = new Ariri.Sqlite.SqliteStorageEngine(readers2, writer2, null);

        Assert.Equal("durable", engine2.Get(new ValueKey("t", "g", "i"))!.Data);
        await engine2.DisposeAsync();

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task WritesAreDurableAtCommitBeforeAcknowledgment()
    {
        await using var harness = EngineHarness.Create(writer: new Ariri.Sqlite.WriterOptions { BatchMaxDelayMs = 5, BatchMaxCount = 128 });
        var engine = harness.Engine;
        await engine.CreateTableAsync("t", default);

        var tasks = new List<Task>();
        for (var i = 0; i < 200; i++)
        {
            var id = "k" + i;
            tasks.Add(engine.UpsertAsync(new ValueKey("t", "g", id), Value("v" + i), default));
        }

        await Task.WhenAll(tasks);

        // Every acknowledged write must be immediately visible to an independent reader connection.
        for (var i = 0; i < 200; i++)
        {
            Assert.Equal("v" + i, engine.Get(new ValueKey("t", "g", "k" + i))!.Data);
        }
    }

    [Fact]
    public async Task Shutdown_FailsQueuedWorkInsteadOfReportingSuccess()
    {
        var harness = EngineHarness.Create();
        var engine = harness.Engine;
        await engine.CreateTableAsync("t", default);

        var pending = engine.UpsertAsync(new ValueKey("t", "g", "i"), Value("v"), default);
        await engine.DisposeAsync();

        // Either it committed before the drain (completed successfully and is on disk) or it was
        // rejected. It must never complete successfully without being durable.
        var completed = pending.IsCompletedSuccessfully;
        if (completed)
        {
            var options = new Ariri.Sqlite.SqliteOptions { Path = harness.DatabasePath, ReaderCount = 1 };
            var readers = new Ariri.Sqlite.ReaderPool(harness.DatabasePath, options);
            var writer = new Ariri.Sqlite.WriterQueue(harness.DatabasePath, options, new Ariri.Sqlite.WriterOptions { BatchMaxDelayMs = 0 }, NullWriteObserver.Instance);
            var reopened = new Ariri.Sqlite.SqliteStorageEngine(readers, writer, null);
            Assert.NotNull(reopened.Get(new ValueKey("t", "g", "i")));
            await reopened.DisposeAsync();
        }
        else
        {
            await Assert.ThrowsAnyAsync<Exception>(() => pending);
        }

        try
        {
            Directory.Delete(Path.GetDirectoryName(harness.DatabasePath)!, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
