namespace TurfTime2.Services;

/// <summary>Downloads chat thumbnails and full photos once, then serves them from a local cache.</summary>
public interface IChatImageCache
{
    Task<string?> GetLocalPathAsync(string? objectPath, CancellationToken cancellationToken = default);
}
