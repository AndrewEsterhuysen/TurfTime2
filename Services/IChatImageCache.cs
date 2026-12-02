namespace TurfTime2.Services;

/// <summary>Downloads chat thumbnails and full photos once, then serves them from a local cache.</summary>
public interface IChatImageCache
{
    Task<string?> GetLocalPathAsync(string? objectPath, CancellationToken cancellationToken = default);

    /// <summary>Returns a cached file path if one is already on disk; does not download.</summary>
    string? GetExistingPath(string? objectPath);

    /// <summary>Writes JPEG bytes into the cache for this Storage object path and returns the file path.</summary>
    string Put(string objectPath, byte[] jpeg);
}
