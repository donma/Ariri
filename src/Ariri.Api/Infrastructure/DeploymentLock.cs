using Microsoft.Extensions.Logging;

namespace Ariri.Api.Infrastructure;

/// <summary>
/// Single-process deployment lock. The engine is not designed for multiple writers, so a second
/// process pointed at the same data directory must fail fast instead of corrupting the cache/storage
/// pairing. The lock file lives next to the database and is released on graceful shutdown.
/// </summary>
public sealed class DeploymentLock : IDisposable
{
    private readonly FileStream _stream;
    private readonly ILogger _logger;

    private DeploymentLock(FileStream stream, string path, ILogger logger)
    {
        _stream = stream;
        Path = path;
        _logger = logger;
    }

    public string Path { get; }

    public static DeploymentLock Acquire(string databasePath, ILogger logger)
    {
        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(databasePath));
        if (string.IsNullOrEmpty(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }

        Directory.CreateDirectory(directory);
        var lockPath = System.IO.Path.Combine(directory, "ariri.lock");

        try
        {
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return new DeploymentLock(stream, lockPath, logger);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(
                $"Another Ariri process appears to hold the deployment lock '{lockPath}'. " +
                "Only a single process may serve a database (no multi-process cache sharing).", ex);
        }
    }

    public void Dispose()
    {
        try
        {
            _stream.Dispose();
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Failed to release the deployment lock {Path}.", Path);
        }
    }
}